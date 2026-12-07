// LitePDF: document engine. Rendering, search, text selection and content editing on top of PDFium.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace LitePDF
{
    public class PdfPasswordException : Exception
    {
        public PdfPasswordException() : base("This PDF needs a password.") { }
    }

    /// <summary>One editable unit on a page: a line fragment of text (one or more merged text objects) or an image.</summary>
    public sealed class PdfRun
    {
        public int Page;
        public int Kind;                       // Native.OBJ_TEXT or Native.OBJ_IMAGE
        public List<IntPtr> Objs = new List<IntPtr>();
        public float L, B, R, T;               // bounds in page points
        public string Text = "";
        public IntPtr Font;
        public string FontName = "";
        public float TfSize;                   // raw font size operand
        public float Size;                     // effective size in points
        public bool Hidden;                    // invisible text, such as an OCR layer over a scan
        internal bool SoftHyphen;              // the run ends with a line break hyphen
        internal uint CR, CG, CB, CA = 255;    // fill color
        internal FS_MATRIX M;
        internal bool Horizontal;
        public bool Contains(float x, float y, float pad)
        {
            return x >= L - pad && x <= R + pad && y >= B - pad && y <= T + pad;
        }
    }

    public sealed partial class PdfDoc : IDisposable
    {
        static bool inited;
        IntPtr doc, mem, form, formInfo;
        long memSize;
        string password;
        readonly Dictionary<int, IntPtr> pages = new Dictionary<int, IntPtr>();
        readonly Dictionary<int, IntPtr> textPages = new Dictionary<int, IntPtr>();
        readonly Dictionary<int, List<PdfRun>> runCache = new Dictionary<int, List<PdfRun>>();
        readonly Dictionary<int, Dictionary<IntPtr, HashSet<char>>> charsets = new Dictionary<int, Dictionary<IntPtr, HashSet<char>>>();
        readonly Dictionary<IntPtr, HashSet<char>> docCharsets = new Dictionary<IntPtr, HashSet<char>>();
        readonly HashSet<int> scannedPages = new HashSet<int>();
        readonly Dictionary<string, IntPtr> loadedFonts = new Dictionary<string, IntPtr>();
        sealed class Snapshot { public byte[] Data; public string File; public long Length; }
        readonly List<Snapshot> undo = new List<Snapshot>();

        public string FilePath;
        public bool Dirty;
        public SizeF[] Sizes = new SizeF[0];

        public int PageCount { get { return Sizes.Length; } }
        public bool CanUndo { get { return undo.Count > 0; } }

        public static PdfDoc Open(string path, string password)
        {
            if (!inited) { Native.FPDF_InitLibrary(); inited = true; }
            PdfDoc d = new PdfDoc();
            d.password = password;
            d.Load(File.ReadAllBytes(path));
            d.FilePath = path;
            return d;
        }

        void Load(byte[] data)
        {
            IntPtr m = Marshal.AllocHGlobal(Math.Max(1, data.Length));
            Marshal.Copy(data, 0, m, data.Length);
            IntPtr d = Native.FPDF_LoadMemDocument64(m, (UIntPtr)(ulong)data.Length, password);
            if (d == IntPtr.Zero)
            {
                uint err = Native.FPDF_GetLastError();
                Marshal.FreeHGlobal(m);
                if (err == Native.ERR_PASSWORD) throw new PdfPasswordException();
                throw new Exception("This file could not be opened as a PDF (PDFium error " + err + ").");
            }
            CloseNative();
            doc = d; mem = m; memSize = data.Length;
            if (Native.FPDF_GetFormType(doc) != 0)
            {
                formInfo = Marshal.AllocHGlobal(2048);
                for (int i = 0; i < 2048; i += 8) Marshal.WriteInt64(formInfo, i, 0);
                Marshal.WriteInt32(formInfo, 0, 2);
                form = Native.FPDFDOC_InitFormFillEnvironment(doc, formInfo);
            }
            ReadSizes();
        }

        void ReadSizes()
        {
            int n = Native.FPDF_GetPageCount(doc);
            Sizes = new SizeF[n];
            for (int i = 0; i < n; i++)
            {
                FS_SIZEF s;
                if (Native.FPDF_GetPageSizeByIndexF(doc, i, out s) == 0 || s.width <= 0 || s.height <= 0) { s.width = 612; s.height = 792; }
                Sizes[i] = new SizeF(s.width, s.height);
            }
        }

        void ClosePages()
        {
            foreach (IntPtr tp in textPages.Values) Native.FPDFText_ClosePage(tp);
            textPages.Clear();
            foreach (IntPtr p in pages.Values)
            {
                if (form != IntPtr.Zero) Native.FORM_OnBeforeClosePage(p, form);
                Native.FPDF_ClosePage(p);
            }
            pages.Clear();
            runCache.Clear();
            paraCache.Clear();
            charsets.Clear();
            formFocusPage = -1;
        }

        void CloseNative()
        {
            ClosePages();
            loadedFonts.Clear();
            docCharsets.Clear();
            scannedPages.Clear();
            if (form != IntPtr.Zero) { Native.FPDFDOC_ExitFormFillEnvironment(form); form = IntPtr.Zero; }
            if (doc != IntPtr.Zero) { Native.FPDF_CloseDocument(doc); doc = IntPtr.Zero; }
            if (formInfo != IntPtr.Zero) { Marshal.FreeHGlobal(formInfo); formInfo = IntPtr.Zero; }
            if (mem != IntPtr.Zero) { Marshal.FreeHGlobal(mem); mem = IntPtr.Zero; }
        }

        public void Dispose() { CloseNative(); ClearUndo(); Sizes = new SizeF[0]; }

        IntPtr Page(int i)
        {
            IntPtr p;
            if (pages.TryGetValue(i, out p)) return p;
            p = Native.FPDF_LoadPage(doc, i);
            if (p == IntPtr.Zero) throw new Exception("Page " + (i + 1) + " could not be loaded.");
            if (form != IntPtr.Zero) Native.FORM_OnAfterLoadPage(p, form);
            pages[i] = p;
            if (pages.Count > 64) TrimPages(i);
            return p;
        }

        // Keep the number of open page handles bounded on very long documents.
        void TrimPages(int keep)
        {
            List<int> far = new List<int>();
            foreach (int k in pages.Keys) if (Math.Abs(k - keep) > 8) far.Add(k);
            foreach (int k in far)
            {
                DropTextPage(k);
                runCache.Remove(k); paraCache.Remove(k); charsets.Remove(k);
                if (formFocusPage == k) FormKillFocus();
                if (form != IntPtr.Zero) Native.FORM_OnBeforeClosePage(pages[k], form);
                Native.FPDF_ClosePage(pages[k]);
                pages.Remove(k);
            }
        }

        IntPtr TextPage(int i)
        {
            IntPtr tp;
            if (textPages.TryGetValue(i, out tp)) return tp;
            tp = Native.FPDFText_LoadPage(Page(i));
            textPages[i] = tp;
            return tp;
        }

        void DropTextPage(int i)
        {
            IntPtr tp;
            if (textPages.TryGetValue(i, out tp)) { Native.FPDFText_ClosePage(tp); textPages.Remove(i); }
        }

        // ---------------------------------------------------------------- rendering

        /// <summary>Renders a region of a page. fullW and fullH are the pixel size of the whole page at the wanted zoom.</summary>
        public Bitmap Render(int index, int fullW, int fullH, Rectangle region, bool printing)
        {
            Bitmap bmp = new Bitmap(region.Width, region.Height, PixelFormat.Format32bppArgb);
            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, region.Width, region.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                IntPtr fb = Native.FPDFBitmap_CreateEx(region.Width, region.Height, Native.BITMAP_BGRA, bd.Scan0, bd.Stride);
                Native.FPDFBitmap_FillRect(fb, 0, 0, region.Width, region.Height, 0xFFFFFFFF);
                int flags = Native.FPDF_ANNOT | (printing ? Native.FPDF_PRINTING : 0);
                IntPtr pg = Page(index);
                Native.FPDF_RenderPageBitmap(fb, pg, -region.X, -region.Y, fullW, fullH, 0, flags);
                if (form != IntPtr.Zero) Native.FPDF_FFLDraw(form, fb, pg, -region.X, -region.Y, fullW, fullH, 0, flags);
                Native.FPDFBitmap_Destroy(fb);
            }
            finally { bmp.UnlockBits(bd); }
            return bmp;
        }

        public PointF DeviceToPage(int index, int fullW, int fullH, int dx, int dy)
        {
            double x, y;
            Native.FPDF_DeviceToPage(Page(index), 0, 0, fullW, fullH, 0, dx, dy, out x, out y);
            return new PointF((float)x, (float)y);
        }

        public Point PageToDevice(int index, int fullW, int fullH, double px, double py)
        {
            int x, y;
            Native.FPDF_PageToDevice(Page(index), 0, 0, fullW, fullH, 0, px, py, out x, out y);
            return new Point(x, y);
        }

        /// <summary>Maps a page space rectangle (any two opposite corners) to device pixels.</summary>
        public Rectangle RectToDevice(int index, int fullW, int fullH, double x1, double y1, double x2, double y2)
        {
            Point a = PageToDevice(index, fullW, fullH, x1, y1);
            Point b = PageToDevice(index, fullW, fullH, x2, y2);
            return Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
        }

        // ---------------------------------------------------------------- text reading

        public int CharCount(int page) { return Native.FPDFText_CountChars(TextPage(page)); }

        public int CharIndexAt(int page, float x, float y, float tol)
        {
            return Native.FPDFText_GetCharIndexAtPos(TextPage(page), x, y, tol, tol);
        }

        public string GetText(int page, int start, int count)
        {
            if (count <= 0) return "";
            byte[] buf = new byte[(count + 1) * 2];
            int n = Native.FPDFText_GetText(TextPage(page), start, count, buf);
            if (n <= 1) return "";
            return Encoding.Unicode.GetString(buf, 0, (n - 1) * 2);
        }

        /// <summary>Rectangles (left, top, right, bottom in page points) covering a character range.</summary>
        public List<double[]> GetRects(int page, int start, int count)
        {
            List<double[]> list = new List<double[]>();
            IntPtr tp = TextPage(page);
            int n = Native.FPDFText_CountRects(tp, start, count);
            for (int i = 0; i < n; i++)
            {
                double l, t, r, b;
                if (Native.FPDFText_GetRect(tp, i, out l, out t, out r, out b) != 0) list.Add(new double[] { l, t, r, b });
            }
            return list;
        }

        /// <summary>Finds the next or previous match. page and index describe the current hit (index -1 means none yet).</summary>
        public bool Find(string what, bool forward, bool matchCase, ref int page, ref int index, out int count)
        {
            count = 0;
            int n = PageCount;
            if (n == 0 || string.IsNullOrEmpty(what)) return false;
            uint flags = matchCase ? 1u : 0u;
            for (int step = 0; step <= n; step++)
            {
                int p = ((page + (forward ? step : -step)) % n + n) % n;
                IntPtr tp = TextPage(p);
                int start;
                if (step == 0)
                {
                    if (forward) start = index + 1;
                    else { if (index < 0) start = -1; else if (index == 0) continue; else start = index - 1; }
                }
                else start = forward ? 0 : -1;
                IntPtr h = Native.FPDFText_FindStart(tp, what, flags, start);
                if (h == IntPtr.Zero) continue;
                bool hit = (forward ? Native.FPDFText_FindNext(h) : Native.FPDFText_FindPrev(h)) != 0;
                int hi = 0, hc = 0;
                if (hit) { hi = Native.FPDFText_GetSchResultIndex(h); hc = Native.FPDFText_GetSchCount(h); }
                Native.FPDFText_FindClose(h);
                if (hit)
                {
                    // Backward search on the starting page must land before the current hit.
                    if (step == 0 && !forward && index >= 0 && hi >= index) continue;
                    page = p; index = hi; count = hc;
                    return true;
                }
            }
            return false;
        }

        // ---------------------------------------------------------------- editable runs

        // PDFium marks an end of line hyphen with U+0002; the raw form keeps that marker.
        static string ObjTextRaw(IntPtr obj, IntPtr tp)
        {
            uint n = Native.FPDFTextObj_GetText(obj, tp, null, 0);
            if (n <= 2) return "";
            byte[] buf = new byte[n];
            Native.FPDFTextObj_GetText(obj, tp, buf, n);
            return Encoding.Unicode.GetString(buf, 0, (int)n - 2).Replace("\0", "");
        }

        static string ObjText(IntPtr obj, IntPtr tp) { return ObjTextRaw(obj, tp).Replace('\u0002', '-'); }

        static string FontName(IntPtr font)
        {
            if (font == IntPtr.Zero) return "";
            byte[] buf = new byte[256];
            int n = (int)Native.FPDFFont_GetBaseFontName(font, buf, (UIntPtr)buf.Length).ToUInt64();
            if (n <= 1) return "";
            n = Math.Min(n, buf.Length) - 1;
            return Encoding.UTF8.GetString(buf, 0, n).TrimEnd('\0');
        }

        public List<PdfRun> Runs(int page)
        {
            List<PdfRun> list;
            if (runCache.TryGetValue(page, out list)) return list;
            list = new List<PdfRun>();
            IntPtr pg = Page(page);
            IntPtr tp = TextPage(page);
            int n = Native.FPDFPage_CountObjects(pg);
            PdfRun cur = null;
            for (int k = 0; k < n; k++)
            {
                IntPtr o = Native.FPDFPage_GetObject(pg, k);
                int type = Native.FPDFPageObj_GetType(o);
                float l, b, r, t;
                if (type == Native.OBJ_IMAGE)
                {
                    cur = null;
                    if (Native.FPDFPageObj_GetBounds(o, out l, out b, out r, out t) == 0) continue;
                    PdfRun img = new PdfRun();
                    img.Page = page; img.Kind = type; img.Objs.Add(o);
                    img.L = l; img.B = b; img.R = r; img.T = t;
                    list.Add(img);
                    continue;
                }
                if (type != Native.OBJ_TEXT) continue;
                bool hidden = Native.FPDFTextObj_GetTextRenderMode(o) == 3;   // invisible text (OCR layers)
                string raw = ObjTextRaw(o, tp);
                bool soft = raw.EndsWith("\u0002");
                string text = raw.Replace('\u0002', '-');
                bool blank = text.Trim().Length == 0;
                bool hasBounds = Native.FPDFPageObj_GetBounds(o, out l, out b, out r, out t) != 0;
                IntPtr font = Native.FPDFTextObj_GetFont(o);
                float tf;
                if (Native.FPDFTextObj_GetFontSize(o, out tf) == 0) tf = 12;
                FS_MATRIX m;
                if (Native.FPDFPageObj_GetMatrix(o, out m) == 0) { m = new FS_MATRIX(); m.a = 1; m.d = 1; }
                float eff = tf * (float)Math.Sqrt(m.c * m.c + m.d * m.d);
                if (eff <= 0) eff = Math.Abs(tf);
                bool horiz = Math.Abs(m.b) < 1e-4 && Math.Abs(m.c) < 1e-4 && m.a > 0 && m.d > 0;

                bool sameLine = cur != null && horiz && cur.Horizontal && cur.Font == font && cur.Hidden == hidden
                    && Math.Abs(cur.TfSize - tf) < 0.01f && Math.Abs(cur.M.a - m.a) < 1e-3 && Math.Abs(cur.M.d - m.d) < 1e-3
                    && Math.Abs(cur.M.f - m.f) < 0.05f * eff;
                if (sameLine && blank)
                {
                    if (text.Length > 0 && !cur.Text.EndsWith(" ")) cur.Text += " ";
                    cur.Objs.Add(o);
                    continue;
                }
                if (blank || !hasBounds) continue;
                if (sameLine && l >= cur.R - 0.3f * eff && l - cur.R < 0.6f * eff)
                {
                    if (l - cur.R > 0.15f * eff && !cur.Text.EndsWith(" ") && !text.StartsWith(" ")) cur.Text += " ";
                    cur.Text += text;
                    cur.SoftHyphen = soft;
                    cur.Objs.Add(o);
                    cur.L = Math.Min(cur.L, l); cur.B = Math.Min(cur.B, b); cur.R = Math.Max(cur.R, r); cur.T = Math.Max(cur.T, t);
                    continue;
                }
                cur = new PdfRun();
                cur.Page = page; cur.Kind = type; cur.Objs.Add(o);
                cur.L = l; cur.B = b; cur.R = r; cur.T = t;
                cur.Text = text; cur.Font = font; cur.FontName = FontName(font);
                cur.TfSize = tf; cur.Size = eff; cur.M = m; cur.Horizontal = horiz;
                cur.Hidden = hidden; cur.SoftHyphen = soft;
                Native.FPDFPageObj_GetFillColor(o, out cur.CR, out cur.CG, out cur.CB, out cur.CA);
                list.Add(cur);
            }
            foreach (PdfRun run in list) run.Text = run.Text.TrimEnd('\r', '\n');
            runCache[page] = list;
            return list;
        }

        public PdfRun HitTest(int page, float x, float y)
        {
            PdfRun best = null;
            float bestArea = float.MaxValue;
            foreach (PdfRun r in Runs(page))
            {
                if (!r.Contains(x, y, 1.5f)) continue;
                float area = (r.R - r.L) * (r.T - r.B);
                // Text wins over an image lying underneath it.
                if (best != null && best.Kind == Native.OBJ_TEXT && r.Kind != Native.OBJ_TEXT) continue;
                if (best == null || (r.Kind == Native.OBJ_TEXT && best.Kind != Native.OBJ_TEXT) || area < bestArea) { best = r; bestArea = area; }
            }
            return best;
        }

        public PdfRun RunOf(int page, IntPtr obj)
        {
            if (obj == IntPtr.Zero) return null;
            foreach (PdfRun r in Runs(page)) if (r.Objs.Contains(obj)) return r;
            return null;
        }

        // Characters each font really draws on this page (generated spaces excluded).
        Dictionary<IntPtr, HashSet<char>> Charsets(int page)
        {
            Dictionary<IntPtr, HashSet<char>> map;
            if (charsets.TryGetValue(page, out map)) return map;
            map = ReadCharsets(TextPage(page));
            charsets[page] = map;
            return map;
        }

        static Dictionary<IntPtr, HashSet<char>> ReadCharsets(IntPtr tp)
        {
            Dictionary<IntPtr, HashSet<char>> map = new Dictionary<IntPtr, HashSet<char>>();
            int n = Native.FPDFText_CountChars(tp);
            IntPtr lastObj = IntPtr.Zero; HashSet<char> lastSet = null;
            for (int i = 0; i < n; i++)
            {
                if (Native.FPDFText_IsGenerated(tp, i) == 1) continue;
                IntPtr o = Native.FPDFText_GetTextObject(tp, i);
                if (o == IntPtr.Zero) continue;
                if (o != lastObj)
                {
                    lastObj = o;
                    IntPtr f = Native.FPDFTextObj_GetFont(o);
                    if (!map.TryGetValue(f, out lastSet)) { lastSet = new HashSet<char>(); map[f] = lastSet; }
                }
                uint u = Native.FPDFText_GetUnicode(tp, i);
                if (u > 0 && u < 0xFFFF) lastSet.Add((char)u);
            }
            return map;
        }

        // Collects the characters drawn by each font on nearby pages, so an edit can keep an embedded font more often.
        void ScanNearbyPages(int around)
        {
            const int MaxScan = 40;
            int scanned = 0;
            for (int d = 1; d < PageCount && scanned < MaxScan; d++)
            {
                foreach (int p in new int[] { around - d, around + d })
                {
                    if (p < 0 || p >= PageCount || scannedPages.Contains(p)) continue;
                    scannedPages.Add(p); scanned++;
                    Dictionary<IntPtr, HashSet<char>> map = null;
                    if (pages.ContainsKey(p)) map = Charsets(p);
                    else
                    {
                        IntPtr pg = Native.FPDF_LoadPage(doc, p);
                        if (pg == IntPtr.Zero) continue;
                        IntPtr tp = Native.FPDFText_LoadPage(pg);
                        if (tp != IntPtr.Zero) { map = ReadCharsets(tp); Native.FPDFText_ClosePage(tp); }
                        Native.FPDF_ClosePage(pg);
                    }
                    if (map == null) continue;
                    foreach (KeyValuePair<IntPtr, HashSet<char>> kv in map)
                    {
                        HashSet<char> all;
                        if (!docCharsets.TryGetValue(kv.Key, out all)) { all = new HashSet<char>(); docCharsets[kv.Key] = all; }
                        all.UnionWith(kv.Value);
                    }
                }
            }
        }

        bool Live(PdfRun run)
        {
            List<PdfRun> list;
            return run != null && runCache.TryGetValue(run.Page, out list) && list.Contains(run);
        }

        void RequireLive(PdfRun run)
        {
            if (!Live(run)) throw new InvalidOperationException("That selection is out of date. Click the item again.");
        }

        bool Known(PdfRun run, char c, bool searchDoc)
        {
            HashSet<char> set;
            if (Charsets(run.Page).TryGetValue(run.Font, out set) && set.Contains(c)) return true;
            if (!searchDoc) return false;
            ScanNearbyPages(run.Page);
            return docCharsets.TryGetValue(run.Font, out set) && set.Contains(c);
        }

        /// <summary>True when the run's own font can draw every letter of text. spaceOk tells whether it also has a real space glyph.</summary>
        bool FontCanShow(PdfRun run, string text, out bool spaceOk)
        {
            spaceOk = true;
            if (run.Font == IntPtr.Zero) return false;
            if (Native.FPDFFont_GetIsEmbedded(run.Font) != 1) return true;   // system font, verified after the write
            foreach (char c in text)
                if (!char.IsWhiteSpace(c) && !Known(run, c, true)) return false;
            spaceOk = Known(run, ' ', false);
            return true;
        }

        static string Squash(string s)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in s) if (!char.IsWhiteSpace(c) && !char.IsControl(c)) sb.Append(c);
            return sb.ToString();
        }

        void Touch(int page)
        {
            DropTextPage(page);
            Native.FPDFPage_GenerateContent(Page(page));
            runCache.Remove(page);
            paraCache.Remove(page);
            charsets.Remove(page);
            Dirty = true;
        }

        IntPtr LoadFont(string path)
        {
            if (path == null) return IntPtr.Zero;
            IntPtr f;
            if (loadedFonts.TryGetValue(path, out f)) return f;
            try
            {
                byte[] data = File.ReadAllBytes(path);
                f = Native.FPDFText_LoadFont(doc, data, (uint)data.Length, Native.FONT_TRUETYPE, 1);
            }
            catch { f = IntPtr.Zero; }
            loadedFonts[path] = f;
            return f;
        }

        IntPtr NewTextObject(string fontPath, string stdFont, float size, string text)
        {
            IntPtr font = LoadFont(fontPath);
            IntPtr o = font != IntPtr.Zero ? Native.FPDFPageObj_CreateTextObj(doc, font, size) : Native.FPDFPageObj_NewTextObj(doc, stdFont, size);
            if (o != IntPtr.Zero) Native.FPDFText_SetText(o, text);
            return o;
        }

        // ---------------------------------------------------------------- editing

        static int IndexOf(IntPtr pg, IntPtr obj)
        {
            int n = Native.FPDFPage_CountObjects(pg);
            for (int i = 0; i < n; i++) if (Native.FPDFPage_GetObject(pg, i) == obj) return i;
            return -1;
        }

        static void InsertAt(IntPtr pg, IntPtr obj, int index)
        {
            if (index < 0 || Native.FPDFPage_InsertObjectAtIndex(pg, obj, (UIntPtr)(uint)index) == 0) Native.FPDFPage_InsertObject(pg, obj);
        }

        /// <summary>Replaces the text of a run. Returns the page object that now holds it (Zero if the run was removed).</summary>
        public IntPtr EditText(PdfRun run, string text, out string note)
        {
            note = "";
            text = text.Replace("\r", "").Replace("\n", " ");
            RequireLive(run);
            if (run.Kind != Native.OBJ_TEXT || text == run.Text) return run.Objs[0];
            if (text.Trim().Length == 0) { Delete(run); note = "Text removed."; return IntPtr.Zero; }
            if (run.Hidden) return RetypeScanned(run, text, out note);
            PushUndo();
            IntPtr pg = Page(run.Page);
            IntPtr first = run.Objs[0];
            bool spaceOk;
            bool inPlace = FontCanShow(run, text, out spaceOk);
            DropTextPage(run.Page);
            for (int i = 1; i < run.Objs.Count; i++)
                if (Native.FPDFPage_RemoveObject(pg, run.Objs[i]) != 0) Native.FPDFPageObj_Destroy(run.Objs[i]);
            if (inPlace && (spaceOk || text.Trim().IndexOf(' ') < 0))
            {
                Native.FPDFText_SetText(first, spaceOk ? text : text.Trim());
                string back = ObjText(first, TextPage(run.Page));
                DropTextPage(run.Page);
                if (Squash(back) != Squash(text)) inPlace = false;
            }
            else if (inPlace && run.Horizontal)
            {
                // The font has no space glyph (common in typeset documents): place each word as its own object.
                List<IntPtr> made = new List<IntPtr>();
                List<string> wordsMade = new List<string>();
                uint cr = 0, cg = 0, cb = 0, ca = 255;
                Native.FPDFPageObj_GetFillColor(first, out cr, out cg, out cb, out ca);
                float gap = 0.27f * run.Size, cursor = 0, l, b, r, t;
                int firstIndex = IndexOf(pg, first);
                bool firstDone = false;
                string firstWord = "";
                foreach (string w in text.Trim().Split(' '))
                {
                    if (w.Length == 0) { cursor += gap; continue; }
                    if (!firstDone)
                    {
                        Native.FPDFText_SetText(first, w);
                        firstWord = w; firstDone = true;
                        if (Native.FPDFPageObj_GetBounds(first, out l, out b, out r, out t) == 0) { inPlace = false; break; }
                        cursor = r + gap;
                        continue;
                    }
                    IntPtr o = Native.FPDFPageObj_CreateTextObj(doc, run.Font, run.TfSize);
                    if (o == IntPtr.Zero) { inPlace = false; break; }
                    Native.FPDFText_SetText(o, w);
                    FS_MATRIX m = run.M;
                    Native.FPDFPageObj_SetMatrix(o, ref m);
                    Native.FPDFPageObj_SetFillColor(o, cr, cg, cb, ca);
                    InsertAt(pg, o, firstIndex < 0 ? -1 : firstIndex + 1 + made.Count);
                    made.Add(o); wordsMade.Add(w);
                    if (Native.FPDFPageObj_GetBounds(o, out l, out b, out r, out t) == 0 || r <= l) { inPlace = false; break; }
                    Native.FPDFPageObj_Transform(o, 1, 0, 0, 1, cursor - l, 0);
                    cursor += (r - l) + gap;
                }
                if (inPlace)
                {
                    IntPtr tp = TextPage(run.Page);
                    if (Squash(ObjText(first, tp)) != Squash(firstWord)) inPlace = false;
                    for (int i = 0; inPlace && i < made.Count; i++)
                        if (Squash(ObjText(made[i], tp)) != Squash(wordsMade[i])) inPlace = false;
                    DropTextPage(run.Page);
                }
                if (!inPlace)
                    foreach (IntPtr o in made)
                        if (Native.FPDFPage_RemoveObject(pg, o) != 0) Native.FPDFPageObj_Destroy(o);
            }
            else inPlace = false;
            IntPtr result = first;
            if (!inPlace)
            {
                string path = FontFinder.ForPdfFont(run.FontName);
                FS_MATRIX m = run.M;
                uint r = 0, g = 0, b = 0, a = 255;
                Native.FPDFPageObj_GetFillColor(first, out r, out g, out b, out a);
                IntPtr o = NewTextObject(path, FontFinder.StandardName(run.FontName), run.TfSize, text);
                if (o != IntPtr.Zero)
                {
                    Native.FPDFPageObj_SetMatrix(o, ref m);
                    Native.FPDFPageObj_SetFillColor(o, r, g, b, a);
                    InsertAt(pg, o, IndexOf(pg, first));   // keep the original stacking order
                    if (Native.FPDFPage_RemoveObject(pg, first) != 0) Native.FPDFPageObj_Destroy(first);
                    result = o;
                    note = "Font switched to " + (path != null ? System.IO.Path.GetFileNameWithoutExtension(path) : FontFinder.StandardName(run.FontName))
                        + " because the embedded font does not contain every character needed.";
                }
                else
                {
                    Native.FPDFText_SetText(first, text);
                    note = "Warning: some characters may not display with the original font.";
                }
            }
            Touch(run.Page);
            return result;
        }

        public void Delete(PdfRun run)
        {
            RequireLive(run);
            if (run.Hidden) { string n; RetypeScanned(run, "", out n); return; }
            PushUndo();
            IntPtr pg = Page(run.Page);
            DropTextPage(run.Page);
            foreach (IntPtr o in run.Objs)
                if (Native.FPDFPage_RemoveObject(pg, o) != 0) Native.FPDFPageObj_Destroy(o);
            Touch(run.Page);
        }

        public void Move(PdfRun run, float dx, float dy)
        {
            RequireLive(run);
            if (run.Hidden) throw new InvalidOperationException("Scanned text cannot be moved. Double click it to retype it, or press Del to cover it.");
            PushUndo();
            DropTextPage(run.Page);
            foreach (IntPtr o in run.Objs) Native.FPDFPageObj_Transform(o, 1, 0, 0, 1, dx, dy);
            Touch(run.Page);
        }

        public void SetColor(PdfRun run, Color c)
        {
            if (run.Kind != Native.OBJ_TEXT || run.Hidden) return;
            RequireLive(run);
            PushUndo();
            DropTextPage(run.Page);
            foreach (IntPtr o in run.Objs) Native.FPDFPageObj_SetFillColor(o, c.R, c.G, c.B, 255);
            Touch(run.Page);
        }

        /// <summary>Changes the effective size of a text run to newSize points, anchored at its start.</summary>
        public void SetSize(PdfRun run, float newSize)
        {
            if (run.Kind != Native.OBJ_TEXT || run.Hidden || run.Size <= 0 || newSize <= 0) return;
            float k = newSize / run.Size;
            if (Math.Abs(k - 1) < 0.001f) return;
            RequireLive(run);
            PushUndo();
            DropTextPage(run.Page);
            float ax = run.M.e, ay = run.M.f;
            foreach (IntPtr o in run.Objs)
            {
                FS_MATRIX m;
                if (Native.FPDFPageObj_GetMatrix(o, out m) == 0) continue;
                m.a *= k; m.b *= k; m.c *= k; m.d *= k;
                m.e = ax + (m.e - ax) * k; m.f = ay + (m.f - ay) * k;
                Native.FPDFPageObj_SetMatrix(o, ref m);
            }
            Touch(run.Page);
        }

        /// <summary>Adds a new line of text with its baseline starting at (x, y) in page points.</summary>
        public IntPtr AddText(int page, float x, float y, string text, string family, bool bold, bool italic, float size, Color color)
        {
            text = text.Replace("\r", "").Replace("\n", " ");
            if (text.Trim().Length == 0) return IntPtr.Zero;
            PushUndo();
            IntPtr pg = Page(page);
            DropTextPage(page);
            string path = FontFinder.ForFamily(family, bold, italic);
            IntPtr o = NewTextObject(path, FontFinder.StandardName(family + (bold ? "-Bold" : "") + (italic ? "-Italic" : "")), size, text);
            if (o == IntPtr.Zero) return IntPtr.Zero;
            double ang = Native.FPDFPage_GetRotation(pg) * Math.PI / 2;   // keep new text upright on rotated pages
            FS_MATRIX m = new FS_MATRIX();
            m.a = (float)Math.Cos(ang); m.b = (float)Math.Sin(ang); m.c = -(float)Math.Sin(ang); m.d = (float)Math.Cos(ang);
            m.e = x; m.f = y;
            Native.FPDFPageObj_SetMatrix(o, ref m);
            Native.FPDFPageObj_SetFillColor(o, color.R, color.G, color.B, 255);
            Native.FPDFPage_InsertObject(pg, o);
            Touch(page);
            return o;
        }

        public void RotatePage(int page, int quarterTurns)
        {
            PushUndo();
            IntPtr pg = Page(page);
            Native.FPDFPage_SetRotation(pg, ((Native.FPDFPage_GetRotation(pg) + quarterTurns) % 4 + 4) % 4);
            Touch(page);
            ReadSizes();
        }

        public void DeletePage(int page)
        {
            if (PageCount <= 1) return;
            PushUndo();
            ClosePages();
            Native.FPDFPage_Delete(doc, page);
            ReadSizes();
            Dirty = true;
        }

        // ---------------------------------------------------------------- saving and undo

        byte[] Serialize(uint flags)
        {
            FormKillFocus();
            MemoryStream ms = new MemoryStream();
            byte[] tmp = new byte[65536];
            WriteBlockDelegate del = delegate(IntPtr self, IntPtr data, uint size)
            {
                if (tmp.Length < size) tmp = new byte[size];
                Marshal.Copy(data, tmp, 0, (int)size);
                ms.Write(tmp, 0, (int)size);
                return 1;
            };
            FPDF_FILEWRITE fw = new FPDF_FILEWRITE();
            fw.version = 1;
            fw.WriteBlock = Marshal.GetFunctionPointerForDelegate(del);
            int ok = Native.FPDF_SaveAsCopy(doc, ref fw, flags);
            GC.KeepAlive(del);
            if (ok == 0) throw new Exception("PDFium could not write the document.");
            return ms.ToArray();
        }

        void DropSnapshot(Snapshot sn)
        {
            if (sn.File != null) try { File.Delete(sn.File); } catch { }
        }

        void ClearUndo()
        {
            foreach (Snapshot sn in undo) DropSnapshot(sn);
            undo.Clear();
        }

        // Every change is preceded by a full snapshot. Small ones stay in memory, large ones go to temp files.
        void PushUndo()
        {
            if (memSize > 1024L * 1024 * 1024) { ClearUndo(); return; }
            try
            {
                byte[] data = Serialize(0);
                Snapshot sn = new Snapshot();
                sn.Length = data.Length;
                if (data.Length > 16 * 1024 * 1024)
                {
                    sn.File = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "litepdf_undo_" + Guid.NewGuid().ToString("N") + ".tmp");
                    File.WriteAllBytes(sn.File, data);
                }
                else sn.Data = data;
                undo.Add(sn);
            }
            catch { ClearUndo(); return; }
            long ram = 0, disk = 0;
            foreach (Snapshot sn in undo) { if (sn.File != null) disk += sn.Length; else ram += sn.Length; }
            while (undo.Count > 1 && (undo.Count > 25 || ram > 200L * 1024 * 1024 || disk > 4096L * 1024 * 1024))
            {
                if (undo[0].File != null) disk -= undo[0].Length; else ram -= undo[0].Length;
                DropSnapshot(undo[0]);
                undo.RemoveAt(0);
            }
        }

        public bool Undo()
        {
            if (undo.Count == 0) return false;
            Snapshot sn = undo[undo.Count - 1];
            undo.RemoveAt(undo.Count - 1);
            byte[] data = sn.Data ?? File.ReadAllBytes(sn.File);
            DropSnapshot(sn);
            Load(data);
            Dirty = true;
            return true;
        }

        public void Save(string path)
        {
            byte[] data = Serialize(Native.SAVE_NO_INCREMENTAL | Native.SAVE_SUBSET_NEW_FONTS);
            string tmp = path + ".litepdf.tmp";
            File.WriteAllBytes(tmp, data);
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
            FilePath = path;
            Dirty = false;
        }
    }

    /// <summary>Finds installed TrueType files to stand in for fonts whose embedded subset cannot show new characters.</summary>
    internal static class FontFinder
    {
        static Dictionary<string, string> index;

        static string Norm(string s)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in s.ToLowerInvariant()) if (char.IsLetterOrDigit(c)) sb.Append(c);
            return sb.ToString();
        }

        static void AddDir(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) return;
                foreach (string f in Directory.GetFiles(dir, "*.ttf", SearchOption.AllDirectories))
                {
                    string k = Norm(Path.GetFileNameWithoutExtension(f));
                    if (!index.ContainsKey(k)) index[k] = f;
                }
            }
            catch { }
        }

        static void AddRegistry(Microsoft.Win32.RegistryKey root, string fontsDir)
        {
            try
            {
                using (Microsoft.Win32.RegistryKey key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts"))
                {
                    if (key == null) return;
                    foreach (string name in key.GetValueNames())
                    {
                        string file = key.GetValue(name) as string;
                        if (file == null || !file.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)) continue;
                        if (!Path.IsPathRooted(file)) file = Path.Combine(fontsDir, file);
                        string n = Regex.Replace(name, @"\s*\(.*\)\s*$", "");
                        string k = Norm(n);
                        if (k.EndsWith("regular")) k = k.Substring(0, k.Length - 7);
                        if (k.Length > 0 && File.Exists(file)) index[k] = file;
                    }
                }
            }
            catch { }
        }

        static void Build()
        {
            if (index != null) return;
            index = new Dictionary<string, string>();
            string win = Environment.GetEnvironmentVariable("WINDIR");
            if (!string.IsNullOrEmpty(win))
            {
                string dir = Path.Combine(win, "Fonts");
                AddRegistry(Microsoft.Win32.Registry.LocalMachine, dir);
                AddRegistry(Microsoft.Win32.Registry.CurrentUser, dir);
                AddDir(dir);
            }
            else
            {
                AddDir("/usr/share/fonts");
                AddDir("/Library/Fonts");
            }
        }

        static string Lookup(params string[] keys)
        {
            Build();
            foreach (string k in keys)
            {
                string f;
                if (k != null && index.TryGetValue(k, out f)) return f;
            }
            return null;
        }

        static bool IsBold(string n) { return Regex.IsMatch(n, "bold|black|heavy|demi|medi(?!um)", RegexOptions.IgnoreCase); }
        static bool IsItalic(string n) { return Regex.IsMatch(n, "ital|obli", RegexOptions.IgnoreCase); }
        static bool IsMono(string n) { return Regex.IsMatch(n, "courier|mono|consol|typewriter|fixed", RegexOptions.IgnoreCase); }
        static bool IsSerif(string n)
        {
            if (Regex.IsMatch(n, "sans", RegexOptions.IgnoreCase)) return false;
            return Regex.IsMatch(n, "times|serif|georgia|garamond|minion|roman|cambria|book|palatino|century|cmr|nimbusrom|baskerville|didot|caslon", RegexOptions.IgnoreCase);
        }

        static string Generic(string name)
        {
            bool b = IsBold(name), i = IsItalic(name);
            string style = b && i ? "bi" : b ? "bd" : i ? "i" : "";
            string dj = b && i ? "boldoblique" : b ? "bold" : i ? "oblique" : "";
            if (IsMono(name)) return Lookup("cour" + style, "couriernew" + (b ? "bold" : "") + (i ? "italic" : ""), "dejavusansmono" + dj, "dejavusansmono");
            if (IsSerif(name)) return Lookup("times" + style, "timesnewroman" + (b ? "bold" : "") + (i ? "italic" : ""), "dejavuserif" + (b && i ? "bolditalic" : b ? "bold" : i ? "italic" : ""), "dejavuserif");
            return Lookup("arial" + style, "arial" + (b ? "bold" : "") + (i ? "italic" : ""), "dejavusans" + dj, "dejavusans");
        }

        /// <summary>Best installed match for a font name taken from a PDF, such as ABCDEF+Calibri-Bold.</summary>
        public static string ForPdfFont(string pdfName)
        {
            string s = Regex.Replace(pdfName ?? "", @"^[A-Z]{6}\+", "");
            s = Regex.Replace(s, @"(PSMT|PS|MT)(?=$|[-,])", "");
            s = Regex.Replace(s, @"MT$", "");
            string k = Norm(s);
            if (k.EndsWith("regular")) k = k.Substring(0, k.Length - 7);
            string f = Lookup(k);
            return f ?? Generic(pdfName ?? "");
        }

        public static string ForFamily(string family, bool bold, bool italic)
        {
            string k = Norm(family);
            string f = Lookup(k + (bold ? "bold" : "") + (italic ? "italic" : ""), k + (bold ? "bold" : "") + (italic ? "oblique" : ""));
            if (f != null) return f;
            return Generic(family + (bold ? " Bold" : "") + (italic ? " Italic" : ""));
        }

        /// <summary>Name of a base 14 font, used only when no TrueType file can be loaded.</summary>
        public static string StandardName(string name)
        {
            name = name ?? "";
            bool b = IsBold(name), i = IsItalic(name);
            if (IsMono(name)) return "Courier" + (b && i ? "-BoldOblique" : b ? "-Bold" : i ? "-Oblique" : "");
            if (IsSerif(name)) return "Times-" + (b && i ? "BoldItalic" : b ? "Bold" : i ? "Italic" : "Roman");
            return "Helvetica" + (b && i ? "-BoldOblique" : b ? "-Bold" : i ? "-Oblique" : "");
        }
    }
}
