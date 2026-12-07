// LitePDF: paragraph detection and reflow. Edits to a paragraph rewrap its lines and push the content below it.
using System;
using System.Collections.Generic;
using System.Text;

namespace LitePDF
{
    public sealed class PdfLine
    {
        public List<PdfRun> Runs = new List<PdfRun>();
        public float L, B, R, T, Base, Size;
        internal string Text = "";
        internal List<string> Words = new List<string>();
        internal List<PdfRun> WordRun = new List<PdfRun>();
        internal bool SoftHyphen;
    }

    public sealed class PdfPara
    {
        public int Page;
        public List<PdfLine> Lines = new List<PdfLine>();
        public float L, B, R, T, Leading, Size;
        public bool Justified;
        public string Text = "";
        internal float BodyL;
        // Words as shown to the user (line break hyphens rejoined), with where each one starts.
        internal List<string> Words = new List<string>();
        internal List<int> WordLine = new List<int>();
        internal List<int> WordIdx = new List<int>();
    }

    public sealed partial class PdfDoc
    {
        readonly Dictionary<int, List<PdfPara>> paraCache = new Dictionary<int, List<PdfPara>>();

        static string[] SplitWords(string s)
        {
            return s.Split(new char[] { ' ', '\t', '\r', '\n', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        }

        public List<PdfPara> Paragraphs(int page)
        {
            List<PdfPara> paras;
            if (paraCache.TryGetValue(page, out paras)) return paras;
            paras = new List<PdfPara>();

            // 1. Lines: runs that share a baseline and sit next to each other.
            List<PdfRun> cand = new List<PdfRun>();
            foreach (PdfRun r in Runs(page))
                if (r.Kind == Native.OBJ_TEXT && !r.Hidden && r.Horizontal && r.Text.Trim().Length > 0) cand.Add(r);
            cand.Sort(delegate(PdfRun a, PdfRun b) { return a.L.CompareTo(b.L); });
            List<PdfLine> lines = new List<PdfLine>();
            foreach (PdfRun r in cand)
            {
                PdfLine best = null; float bestGap = float.MaxValue;
                foreach (PdfLine ln in lines)
                {
                    float tol = 0.45f * Math.Max(ln.Size, r.Size);
                    if (Math.Abs(ln.Base - r.M.f) > tol) continue;
                    float gap = r.L - ln.R;
                    if (gap > 1.2f * ln.Size || gap < -0.5f * ln.Size) continue;
                    if (Math.Abs(gap) < bestGap) { best = ln; bestGap = Math.Abs(gap); }
                }
                if (best == null)
                {
                    best = new PdfLine();
                    best.L = r.L; best.R = r.R; best.B = r.B; best.T = r.T; best.Base = r.M.f; best.Size = r.Size;
                    lines.Add(best);
                }
                else
                {
                    if (r.Size > best.Size * 1.15f) { best.Base = r.M.f; best.Size = r.Size; }
                    best.L = Math.Min(best.L, r.L); best.R = Math.Max(best.R, r.R); best.B = Math.Min(best.B, r.B); best.T = Math.Max(best.T, r.T);
                }
                best.Runs.Add(r);
            }
            foreach (PdfLine ln in lines)
            {
                StringBuilder sb = new StringBuilder();
                List<int> owner = new List<int>();
                for (int i = 0; i < ln.Runs.Count; i++)
                {
                    PdfRun r = ln.Runs[i];
                    if (i > 0 && r.L - ln.Runs[i - 1].R > 0.15f * ln.Size && sb.Length > 0 && sb[sb.Length - 1] != ' ' && !r.Text.StartsWith(" "))
                    { sb.Append(' '); owner.Add(i); }
                    foreach (char c in r.Text) { sb.Append(c); owner.Add(i); }
                }
                ln.Text = sb.ToString();
                int pos = 0;
                while (pos < ln.Text.Length)
                {
                    while (pos < ln.Text.Length && char.IsWhiteSpace(ln.Text[pos])) pos++;
                    if (pos >= ln.Text.Length) break;
                    int start = pos;
                    while (pos < ln.Text.Length && !char.IsWhiteSpace(ln.Text[pos])) pos++;
                    ln.Words.Add(ln.Text.Substring(start, pos - start));
                    ln.WordRun.Add(ln.Runs[owner[start]]);
                }
                ln.SoftHyphen = ln.Runs[ln.Runs.Count - 1].SoftHyphen;
            }
            lines.RemoveAll(delegate(PdfLine ln) { return ln.Words.Count == 0; });

            // 2. Paragraphs: lines stacked with steady spacing in one column.
            lines.Sort(delegate(PdfLine a, PdfLine b) { int c = b.Base.CompareTo(a.Base); return c != 0 ? c : a.L.CompareTo(b.L); });
            foreach (PdfLine ln in lines)
            {
                PdfPara home = null;
                for (int i = paras.Count - 1; i >= 0 && home == null; i--)
                {
                    PdfPara p = paras[i];
                    PdfLine last = p.Lines[p.Lines.Count - 1];
                    float dy = last.Base - ln.Base;
                    if (dy < 0.5f * p.Size || dy > 1.75f * p.Size) continue;
                    if (last.Words.Count < 3) continue;          // short stacked lines are table cells or labels, not prose
                    if (Math.Abs(ln.Size - p.Size) > 0.08f * p.Size) continue;
                    float overlap = Math.Min(ln.R, p.R) - Math.Max(ln.L, p.L);
                    if (overlap < 0.5f * Math.Min(ln.R - ln.L, p.R - p.L)) continue;
                    if (p.Lines.Count > 1 && Math.Abs(dy - p.Leading) > 0.15f * p.Size) continue;
                    if (p.Lines.Count == 1) { if (ln.L < last.L - 3f * p.Size || ln.L > last.L + 3f * p.Size) continue; }
                    else if (Math.Abs(ln.L - p.BodyL) > 0.6f * p.Size) continue;
                    // If this line's first word would have fit at the end of the previous line, that line ended on purpose.
                    float firstW = (ln.R - ln.L) * ln.Words[0].Length / Math.Max(1, ln.Text.Length);
                    float maxR = Math.Max(p.R, ln.R);
                    if (last.R + 0.3f * p.Size + firstW < maxR - 0.3f * p.Size) continue;
                    home = p;
                    p.Leading = p.Lines.Count == 1 ? dy : (p.Leading * (p.Lines.Count - 1) + dy) / p.Lines.Count;
                    p.BodyL = p.Lines.Count == 1 ? ln.L : Math.Min(p.BodyL, ln.L);
                }
                if (home == null)
                {
                    home = new PdfPara();
                    home.Page = page; home.Size = ln.Size; home.L = ln.L; home.R = ln.R; home.B = ln.B; home.T = ln.T; home.BodyL = ln.L;
                    paras.Add(home);
                }
                home.Lines.Add(ln);
                home.L = Math.Min(home.L, ln.L); home.R = Math.Max(home.R, ln.R); home.B = Math.Min(home.B, ln.B); home.T = Math.Max(home.T, ln.T);
            }
            foreach (PdfPara p in paras)
            {
                bool just = p.Lines.Count >= 3;
                for (int k = 0; k < p.Lines.Count - 1 && just; k++)
                    if (p.Lines[k].R < p.R - 0.6f * p.Size) just = false;
                p.Justified = just;
                for (int k = 0; k < p.Lines.Count; k++)
                {
                    PdfLine ln = p.Lines[k];
                    for (int w = 0; w < ln.Words.Count; w++)
                    {
                        if (k > 0 && w == 0 && p.Lines[k - 1].SoftHyphen && p.Words.Count > 0)
                        {
                            string head = p.Words[p.Words.Count - 1];
                            if (head.EndsWith("-")) head = head.Substring(0, head.Length - 1);
                            p.Words[p.Words.Count - 1] = head + ln.Words[w];
                            continue;
                        }
                        p.Words.Add(ln.Words[w]); p.WordLine.Add(k); p.WordIdx.Add(w);
                    }
                }
                p.Text = string.Join(" ", p.Words.ToArray());
            }
            paraCache[page] = paras;
            return paras;
        }

        /// <summary>The paragraph a text run belongs to, or null.</summary>
        public PdfPara ParagraphOf(PdfRun run)
        {
            if (run == null || !Live(run)) return null;
            foreach (PdfPara p in Paragraphs(run.Page))
                foreach (PdfLine ln in p.Lines)
                    if (ln.Runs.Contains(run)) return p;
            return null;
        }

        sealed class Placed { public IntPtr Obj; public string Word; public PdfRun Style; public float InkL, InkW, X, BaseOffset; public FS_MATRIX M; }

        // Creates one word as its own page object in the given style and measures its ink.
        Placed MakeWord(IntPtr pg, PdfRun style, string word)
        {
            bool spaceOk;
            IntPtr o = IntPtr.Zero;
            if (FontCanShow(style, word, out spaceOk))
            {
                o = Native.FPDFPageObj_CreateTextObj(doc, style.Font, style.TfSize);
                if (o != IntPtr.Zero) Native.FPDFText_SetText(o, word);
            }
            if (o == IntPtr.Zero) o = NewTextObject(FontFinder.ForPdfFont(style.FontName), FontFinder.StandardName(style.FontName), style.TfSize, word);
            if (o == IntPtr.Zero) return null;
            Placed p = new Placed();
            p.Obj = o; p.Word = word; p.Style = style;
            p.M = style.M; p.M.e = 0; p.M.f = 0;
            Native.FPDFPageObj_SetMatrix(o, ref p.M);
            Native.FPDFPageObj_SetFillColor(o, style.CR, style.CG, style.CB, style.CA);
            Native.FPDFPage_InsertObject(pg, o);
            float l, b, r, t;
            if (Native.FPDFPageObj_GetBounds(o, out l, out b, out r, out t) != 0 && r > l) { p.InkL = l; p.InkW = r - l; }
            else { p.InkL = 0; p.InkW = 0.5f * style.Size * word.Length; }
            return p;
        }

        readonly Dictionary<string, float> spaceCache = new Dictionary<string, float>();

        float SpaceWidth(IntPtr pg, PdfRun style, string sample)
        {
            string key = style.Font + "/" + style.TfSize + "/" + style.M.a;
            float w;
            if (spaceCache.TryGetValue(key, out w)) return w;
            w = 0.3f * style.Size;
            bool embedded = Native.FPDFFont_GetIsEmbedded(style.Font) == 1;
            if (!embedded || Known(style, ' ', false))
            {
                string c = sample.Substring(0, 1);
                Placed one = MakeWord(pg, style, c), two = MakeWord(pg, style, c + " " + c);
                if (one != null && two != null)
                {
                    float sp = two.InkW - 2 * one.InkW;
                    if (sp > 0.12f * style.Size && sp < 0.9f * style.Size) w = sp;
                }
                foreach (Placed p in new Placed[] { one, two })
                    if (p != null && Native.FPDFPage_RemoveObject(pg, p.Obj) != 0) Native.FPDFPageObj_Destroy(p.Obj);
            }
            spaceCache[key] = w;
            return w;
        }

        /// <summary>Replaces the text of a paragraph, rewraps it from the first changed line, and moves what follows.</summary>
        public void EditParagraph(PdfPara para, string newText, out string note)
        {
            note = "";
            RequireLive(para.Lines[0].Runs[0]);
            string[] nw = SplitWords(newText);
            List<string> ow = para.Words;
            if (nw.Length == ow.Count)
            {
                bool same = true;
                for (int i = 0; i < nw.Length && same; i++) same = nw[i] == ow[i];
                if (same) return;
            }
            PushUndo();
            spaceCache.Clear();
            IntPtr pg = Page(para.Page);
            int page = para.Page;
            float size = para.Size;
            float leading = para.Leading > 0 ? para.Leading : 1.2f * size;
            int oldLines = para.Lines.Count;
            HashSet<IntPtr> own = new HashSet<IntPtr>();
            foreach (PdfLine ln in para.Lines) foreach (PdfRun r in ln.Runs) foreach (IntPtr o in r.Objs) own.Add(o);

            // Common words at both ends keep their place in the style map.
            int pre = 0;
            while (pre < ow.Count && pre < nw.Length && ow[pre] == nw[pre]) pre++;
            int suf = 0;
            while (suf < ow.Count - pre && suf < nw.Length - pre && ow[ow.Count - 1 - suf] == nw[nw.Length - 1 - suf]) suf++;
            int oldMid = ow.Count - pre - suf;

            int k0, n0;
            if (nw.Length == 0) { k0 = 0; n0 = 0; }
            else
            {
                k0 = para.WordLine[Math.Min(pre, ow.Count - 1)];
                n0 = 0;
                while (n0 < ow.Count && para.WordLine[n0] < k0) n0++;
            }

            // Tokens to lay out: the tail of a hyphenated word that started on the line above, then the new words.
            List<string> tokens = new List<string>();
            List<PdfRun> styles = new List<PdfRun>();
            List<int> newIndex = new List<int>();
            if (nw.Length > 0 && k0 > 0 && para.Lines[k0 - 1].SoftHyphen && para.Lines[k0].Words.Count > 0)
            { tokens.Add(para.Lines[k0].Words[0]); styles.Add(para.Lines[k0].WordRun[0]); newIndex.Add(-1); }
            for (int i = n0; i < nw.Length; i++)
            {
                int q;
                if (i < pre) q = i;
                else if (i >= nw.Length - suf) q = ow.Count - (nw.Length - i);
                else if (oldMid > 0) q = pre + Math.Min(i - pre, oldMid - 1);
                else q = pre > 0 ? pre - 1 : 0;
                q = Math.Max(0, Math.Min(ow.Count - 1, q));
                tokens.Add(nw[i]);
                styles.Add(para.Lines[para.WordLine[q]].WordRun[para.WordIdx[q]]);
                newIndex.Add(i);
            }
            Dictionary<PdfRun, float> lineBase = new Dictionary<PdfRun, float>();
            foreach (PdfLine ln in para.Lines) foreach (PdfRun r in ln.Runs) lineBase[r] = ln.Base;

            // Layout.
            float limitR = oldLines > 1 ? para.R : float.MaxValue;
            List<List<Placed>> laid = new List<List<Placed>>();
            List<Placed> made = new List<Placed>();
            int keepFrom = oldLines, k = k0;
            float x = 0;
            List<Placed> cur = null;
            bool resynced = false;
            for (int t = 0; t < tokens.Count; t++)
            {
                Placed p = MakeWord(pg, styles[t], tokens[t]);
                if (p == null) continue;
                made.Add(p);
                float sp = SpaceWidth(pg, styles[t], tokens[t]);
                if (cur == null) { cur = new List<Placed>(); laid.Add(cur); x = LineLeft(para, k); }
                else if (cur.Count > 0 && x + sp + p.InkW > limitR + 0.02f * size)
                {
                    // A new line starts. If this word used to start a later line, everything from there on can stay as it is.
                    k++;
                    int i = newIndex[t];
                    if (i >= nw.Length - suf && i >= 0)
                    {
                        int q = ow.Count - (nw.Length - i);
                        if (para.WordIdx[q] == 0 && para.WordLine[q] > k0)
                        {
                            keepFrom = para.WordLine[q]; resynced = true;
                            made.Remove(p);
                            if (Native.FPDFPage_RemoveObject(pg, p.Obj) != 0) Native.FPDFPageObj_Destroy(p.Obj);
                            break;
                        }
                    }
                    cur = new List<Placed>(); laid.Add(cur); x = LineLeft(para, k);
                }
                p.X = cur.Count > 0 ? x + sp : x;
                float baseOfStyle;
                p.BaseOffset = lineBase.TryGetValue(styles[t], out baseOfStyle) ? styles[t].M.f - baseOfStyle : 0;
                x = p.X + p.InkW;
                cur.Add(p);
            }
            int newLineCount = k0 + laid.Count;                 // lines up to the end of the relaid part
            int deltaLines = newLineCount - keepFrom;           // how far the kept lines and the content below must move
            float dy = -deltaLines * leading;

            // Justify and position.
            for (int li = 0; li < laid.Count; li++)
            {
                List<Placed> row = laid[li];
                bool lastOfPara = li == laid.Count - 1 && !resynced;
                if (para.Justified && !lastOfPara && row.Count > 1)
                {
                    float extra = limitR - (row[row.Count - 1].X + row[row.Count - 1].InkW);
                    if (extra > 0 && extra < 0.5f * (limitR - row[0].X))
                        for (int i = 1; i < row.Count; i++) row[i].X += extra * i / (row.Count - 1);
                }
                float baseline = LineBase(para, k0 + li, leading);
                foreach (Placed p in row)
                {
                    p.M.e = p.X - p.InkL; p.M.f = baseline + p.BaseOffset;
                    Native.FPDFPageObj_SetMatrix(p.Obj, ref p.M);
                }
            }

            // Collect what sits below the paragraph in the same column before anything is removed.
            List<IntPtr> below = new List<IntPtr>();
            bool overflow = false;
            if (deltaLines != 0)
            {
                HashSet<IntPtr> mine = new HashSet<IntPtr>(own);
                foreach (Placed p in made) mine.Add(p.Obj);
                float pad = Math.Max(size, 0.05f * (para.R - para.L));
                float pageH = Sizes[page].Height;
                int n = Native.FPDFPage_CountObjects(pg);
                for (int i = 0; i < n; i++)
                {
                    IntPtr o = Native.FPDFPage_GetObject(pg, i);
                    if (mine.Contains(o)) continue;
                    float l, b, r, t;
                    if (Native.FPDFPageObj_GetBounds(o, out l, out b, out r, out t) == 0) continue;
                    if (t > para.B + 0.3f * size || l < para.L - pad || r > para.R + pad) continue;
                    if (t < 0.07f * pageH) continue;             // leave footers and page numbers alone
                    below.Add(o);
                    if (b + dy < 0.03f * pageH) overflow = true;
                }
            }

            DropTextPage(page);
            for (int li = k0; li < keepFrom; li++)
                foreach (PdfRun r in para.Lines[li].Runs)
                    foreach (IntPtr o in r.Objs)
                        if (Native.FPDFPage_RemoveObject(pg, o) != 0) Native.FPDFPageObj_Destroy(o);
            if (deltaLines != 0)
            {
                for (int li = keepFrom; li < oldLines; li++)
                    foreach (PdfRun r in para.Lines[li].Runs)
                        foreach (IntPtr o in r.Objs) Native.FPDFPageObj_Transform(o, 1, 0, 0, 1, 0, dy);
                foreach (IntPtr o in below) Native.FPDFPageObj_Transform(o, 1, 0, 0, 1, 0, dy);
            }

            // Words that did not survive the trip through the original font get an installed font instead.
            int swapped = 0;
            if (made.Count > 0)
            {
                IntPtr tp = TextPage(page);
                List<Placed> bad = new List<Placed>();
                foreach (Placed p in made) if (Squash(ObjText(p.Obj, tp)) != Squash(p.Word)) bad.Add(p);
                DropTextPage(page);
                foreach (Placed p in bad)
                {
                    IntPtr o = NewTextObject(FontFinder.ForPdfFont(p.Style.FontName), FontFinder.StandardName(p.Style.FontName), p.Style.TfSize, p.Word);
                    if (o == IntPtr.Zero) continue;
                    Native.FPDFPageObj_SetMatrix(o, ref p.M);
                    Native.FPDFPageObj_SetFillColor(o, p.Style.CR, p.Style.CG, p.Style.CB, p.Style.CA);
                    Native.FPDFPage_InsertObject(pg, o);
                    if (Native.FPDFPage_RemoveObject(pg, p.Obj) != 0) Native.FPDFPageObj_Destroy(p.Obj);
                    swapped++;
                }
            }
            Touch(page);

            List<string> notes = new List<string>();
            if (deltaLines > 0) notes.Add("Paragraph grew by " + deltaLines + (deltaLines == 1 ? " line" : " lines") + (below.Count > 0 ? ", content below moved down" : ""));
            else if (deltaLines < 0) notes.Add("Paragraph shrank by " + (-deltaLines) + (deltaLines == -1 ? " line" : " lines") + (below.Count > 0 ? ", content below moved up" : ""));
            else notes.Add("Paragraph rewrapped");
            if (swapped > 0) notes.Add(swapped + (swapped == 1 ? " word uses" : " words use") + " an installed font because the embedded one lacks the letters");
            if (overflow) notes.Add("WARNING: content now reaches the bottom of the page");
            note = string.Join(". ", notes.ToArray()) + ".";
        }

        static float LineLeft(PdfPara para, int k)
        {
            if (k < para.Lines.Count) return para.Lines[k].L;
            return para.Lines.Count > 1 ? para.BodyL : para.Lines[0].L;
        }

        static float LineBase(PdfPara para, int k, float leading)
        {
            int last = para.Lines.Count - 1;
            if (k <= last) return para.Lines[k].Base;
            return para.Lines[last].Base - (k - last) * leading;
        }
    }
}
