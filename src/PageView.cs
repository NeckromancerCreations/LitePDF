// LitePDF: scrolling page view with text selection, search highlight and on page editing.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LitePDF
{
    public enum Tool { Select, Edit, AddText }
    public enum ZoomMode { Custom, FitWidth, FitPage }

    public sealed class PageView : ScrollableControl
    {
        sealed class Tile { public Bitmap Bmp; public Rectangle Region; }

        const int Gap = 12;
        const long FullPageLimit = 12L * 1000 * 1000;   // pixels; larger pages are rendered by visible region
        static readonly Color Accent = Color.FromArgb(0, 200, 120);

        PdfDoc doc;
        float zoom = 1f, dpi = 96f;
        ZoomMode mode = ZoomMode.FitWidth;
        int[] pw = new int[0], ph = new int[0], py = new int[0];
        int contentW, contentH, currentPage;
        bool inLayout;
        readonly Dictionary<int, Tile> tiles = new Dictionary<int, Tile>();
        Tool tool = Tool.Select;

        int selPage = -1, selA = -1, selB = -1; bool selecting;
        int hitPage = -1, hitIndex = -1, hitCount;
        PdfRun hover, selected; bool dragging, moved; Point dragStart, dragNow;
        TextBox editor; PdfRun editRun; PdfPara editPara; int addPage; PointF addPoint; bool editorClosing;
        bool formDown; int lastFormPaint;

        /// <summary>When on, double clicking text edits its whole paragraph and rewraps it.</summary>
        public bool Reflow = true;

        public string AddFamily = "Arial";
        public bool AddBold, AddItalic;
        public float AddSize = 12f;
        public Color AddColor = Color.Black;

        public event EventHandler PageChanged;
        public event EventHandler Modified;
        public event EventHandler SelectionChanged;
        public event EventHandler ZoomChanged;
        public event Action<string> Status;

        public PageView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            AutoScroll = true;
            BackColor = Color.FromArgb(38, 38, 42);
            TabStop = true;
            try { using (Graphics g = CreateGraphics()) dpi = g.DpiX; } catch { }
        }

        float PxPerPoint { get { return zoom * dpi / 72f; } }
        public float Zoom { get { return zoom; } }
        public ZoomMode ZoomMode { get { return mode; } }
        public int CurrentPage { get { return currentPage; } }
        public bool IsEditing { get { return editor != null || FormActive; } }
        public bool FormActive { get { return doc != null && doc.FormFocusPage >= 0; } }

        static int Mods() { return ((ModifierKeys & Keys.Shift) != 0 ? 1 : 0) | ((ModifierKeys & Keys.Control) != 0 ? 2 : 0) | ((ModifierKeys & Keys.Alt) != 0 ? 4 : 0); }

        void RefreshForm(int page)
        {
            if (page >= 0) DropTile(page);
            lastFormPaint = Environment.TickCount;
            Invalidate();
            if (Modified != null) Modified(this, EventArgs.Empty);
        }

        /// <summary>Commits whatever is being typed into a form field.</summary>
        public void EndForm()
        {
            if (!FormActive) return;
            int p = doc.FormFocusPage;
            doc.FormKillFocus();
            formDown = false;
            RefreshForm(p);
        }

        /// <summary>Call after the content of one page changed outside the view, for example after text recognition.</summary>
        public void RefreshPage(int page)
        {
            DropTile(page);
            hover = null; selected = null;
            if (selPage == page) { selPage = -1; selA = selB = -1; }
            if (hitPage == page) { hitPage = -1; hitCount = 0; }
            Invalidate();
        }
        public PdfRun SelectedRun { get { return tool == Tool.Edit ? selected : null; } }
        void Say(string s) { if (Status != null) Status(s); }

        int cursorKind;
        void UseCursor(int kind)
        {
            if (kind == cursorKind) return;
            cursorKind = kind;
            try { Cursor = kind == 1 ? Cursors.IBeam : kind == 2 ? Cursors.SizeAll : kind == 3 ? Cursors.Cross : kind == 4 ? Cursors.Hand : Cursors.Default; } catch { }
        }

        public Tool Tool
        {
            get { return tool; }
            set
            {
                CommitEditor();
                tool = value; hover = null; selected = null; dragging = false;
                UseCursor(tool == Tool.AddText ? 3 : 0);
                if (SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
                Invalidate();
            }
        }

        // ---------------------------------------------------------------- document and layout

        public void SetDocument(PdfDoc d)
        {
            CancelEditor();
            doc = d;
            ResetState();
            AutoScrollPosition = new Point(0, 0);
            currentPage = 0;
            DoLayout(false);
            Invalidate();
            if (PageChanged != null) PageChanged(this, EventArgs.Empty);
        }

        /// <summary>Call after the document changed underneath the view (undo, page rotate or delete).</summary>
        public void Reload()
        {
            CancelEditor();
            ResetState();
            if (doc != null && currentPage >= doc.PageCount) currentPage = Math.Max(0, doc.PageCount - 1);
            DoLayout(true);
            Invalidate();
            if (PageChanged != null) PageChanged(this, EventArgs.Empty);
            if (SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
        }

        void ResetState()
        {
            ClearTiles();
            selPage = -1; selA = selB = -1; selecting = false;
            hitPage = -1; hover = null; selected = null; dragging = false;
        }

        void ClearTiles()
        {
            foreach (Tile t in tiles.Values) t.Bmp.Dispose();
            tiles.Clear();
        }

        void DropTile(int page)
        {
            Tile t;
            if (tiles.TryGetValue(page, out t)) { t.Bmp.Dispose(); tiles.Remove(page); }
        }

        void DoLayout(bool keepPosition)
        {
            if (inLayout) return;
            inLayout = true;
            try
            {
                if (doc == null || doc.PageCount == 0)
                {
                    pw = ph = py = new int[0]; contentW = contentH = 0;
                    AutoScrollMinSize = Size.Empty;
                    return;
                }
                int anchor = Math.Min(currentPage, doc.PageCount - 1);
                float frac = 0;
                if (keepPosition && anchor < py.Length && ph[anchor] > 0) frac = (-AutoScrollPosition.Y - py[anchor]) / (float)ph[anchor];

                int n = doc.PageCount;
                float maxW = 1;
                for (int i = 0; i < n; i++) maxW = Math.Max(maxW, doc.Sizes[i].Width);
                float availW = Math.Max(100, Width - 2 * Gap - SystemInformation.VerticalScrollBarWidth - 4);
                float availH = Math.Max(100, Height - 2 * Gap - 4);
                float old = zoom;
                if (mode == ZoomMode.FitWidth) zoom = availW / (maxW * dpi / 72f);
                else if (mode == ZoomMode.FitPage)
                    zoom = Math.Min(availW / (doc.Sizes[anchor].Width * dpi / 72f), availH / (doc.Sizes[anchor].Height * dpi / 72f));
                zoom = Math.Max(0.1f, Math.Min(8f, zoom));
                if (Math.Abs(old - zoom) > 0.0001f) ClearTiles();

                pw = new int[n]; ph = new int[n]; py = new int[n];
                int y = Gap, widest = 0;
                for (int i = 0; i < n; i++)
                {
                    pw[i] = Math.Max(1, (int)Math.Round(doc.Sizes[i].Width * PxPerPoint));
                    ph[i] = Math.Max(1, (int)Math.Round(doc.Sizes[i].Height * PxPerPoint));
                    py[i] = y; y += ph[i] + Gap;
                    widest = Math.Max(widest, pw[i]);
                }
                contentW = widest + 2 * Gap; contentH = y;
                AutoScrollMinSize = new Size(contentW, contentH);
                if (keepPosition)
                    AutoScrollPosition = new Point(-AutoScrollPosition.X, Math.Max(0, py[anchor] + (int)(frac * ph[anchor])));
                if (Math.Abs(old - zoom) > 0.0001f && ZoomChanged != null) ZoomChanged(this, EventArgs.Empty);
            }
            finally { inLayout = false; }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (mode != ZoomMode.Custom) DoLayout(true);
            Invalidate();
        }

        Rectangle PageRect(int i)
        {
            int x = (Math.Max(ClientSize.Width, contentW) - pw[i]) / 2;
            return new Rectangle(x + AutoScrollPosition.X, py[i] + AutoScrollPosition.Y, pw[i], ph[i]);
        }

        int PageAt(Point p, out Point local)
        {
            for (int i = 0; i < pw.Length; i++)
            {
                Rectangle r = PageRect(i);
                if (r.Bottom < p.Y) continue;
                if (r.Top > p.Y) break;
                if (r.Contains(p)) { local = new Point(p.X - r.X, p.Y - r.Y); return i; }
            }
            local = Point.Empty;
            return -1;
        }

        PointF ToPage(int page, Point client)
        {
            Rectangle r = PageRect(page);
            return doc.DeviceToPage(page, pw[page], ph[page], client.X - r.X, client.Y - r.Y);
        }

        Rectangle RunRect(PdfRun run)
        {
            Rectangle r = PageRect(run.Page);
            Rectangle d = doc.RectToDevice(run.Page, pw[run.Page], ph[run.Page], run.L, run.B, run.R, run.T);
            d.Offset(r.X, r.Y);
            return d;
        }

        // ---------------------------------------------------------------- zoom and navigation

        public void SetZoom(float z)
        {
            CommitEditor();
            mode = ZoomMode.Custom;
            z = Math.Max(0.1f, Math.Min(8f, z));
            if (Math.Abs(z - zoom) > 0.0001f) { zoom = z; ClearTiles(); }
            DoLayout(true);
            Invalidate();
            if (ZoomChanged != null) ZoomChanged(this, EventArgs.Empty);
        }

        public void SetZoomMode(ZoomMode m)
        {
            CommitEditor();
            mode = m;
            DoLayout(true);
            Invalidate();
            if (ZoomChanged != null) ZoomChanged(this, EventArgs.Empty);
        }

        public void ZoomStep(int dir)
        {
            float[] stops = { 0.1f, 0.25f, 0.33f, 0.5f, 0.67f, 0.75f, 0.9f, 1f, 1.1f, 1.25f, 1.5f, 1.75f, 2f, 2.5f, 3f, 4f, 5f, 6f, 8f };
            float z = zoom;
            if (dir > 0) { foreach (float s in stops) if (s > zoom + 0.005f) { z = s; break; } }
            else { for (int i = stops.Length - 1; i >= 0; i--) if (stops[i] < zoom - 0.005f) { z = stops[i]; break; } }
            SetZoom(z);
        }

        public void GoToPage(int page)
        {
            if (doc == null || py.Length == 0) return;
            page = Math.Max(0, Math.Min(py.Length - 1, page));
            AutoScrollPosition = new Point(-AutoScrollPosition.X, py[page] - Gap / 2);
            Invalidate();
            UpdateCurrentPage();
        }

        void ScrollBy(int dx, int dy)
        {
            AutoScrollPosition = new Point(-AutoScrollPosition.X + dx, -AutoScrollPosition.Y + dy);
            Invalidate();
            UpdateCurrentPage();
        }

        void UpdateCurrentPage()
        {
            if (py.Length == 0) return;
            int probe = -AutoScrollPosition.Y + ClientSize.Height / 3;
            int p = 0;
            for (int i = 0; i < py.Length; i++) { if (py[i] <= probe) p = i; else break; }
            if (p != currentPage)
            {
                currentPage = p;
                if (PageChanged != null) PageChanged(this, EventArgs.Empty);
            }
        }

        protected override void OnScroll(ScrollEventArgs se)
        {
            base.OnScroll(se);
            Invalidate();
            UpdateCurrentPage();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if ((ModifierKeys & Keys.Control) != 0) { ZoomStep(e.Delta > 0 ? 1 : -1); return; }
            int step = (int)(e.Delta / 120f * 96 * dpi / 96f);
            if ((ModifierKeys & Keys.Shift) != 0) ScrollBy(-step, 0); else ScrollBy(0, -step);
        }

        // ---------------------------------------------------------------- painting

        protected override void OnPaintBackground(PaintEventArgs e) { }

        Tile GetTile(int i, Rectangle need)
        {
            Tile t;
            tiles.TryGetValue(i, out t);
            if (t != null && t.Region.Contains(need)) return t;
            Rectangle full = new Rectangle(0, 0, pw[i], ph[i]);
            Rectangle want = full;
            if ((long)pw[i] * ph[i] > FullPageLimit)
            {
                want = need;
                want.Inflate(ClientSize.Width / 4, ClientSize.Height / 4);
                want.Intersect(full);
            }
            if (t != null) { t.Bmp.Dispose(); tiles.Remove(i); }
            t = new Tile();
            t.Region = want;
            t.Bmp = doc.Render(i, pw[i], ph[i], want, false);
            tiles[i] = t;
            return t;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            if (doc == null || pw.Length == 0)
            {
                using (Font f = new Font("Segoe UI", 12f))
                using (Brush b = new SolidBrush(Color.FromArgb(150, 150, 155)))
                {
                    StringFormat sf = new StringFormat();
                    sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center;
                    g.DrawString("Open a PDF with Ctrl+O, or drop one here", f, b, ClientRectangle, sf);
                }
                return;
            }
            int first = -1, last = -1;
            Rectangle client = ClientRectangle;
            for (int i = 0; i < pw.Length; i++)
            {
                Rectangle r = PageRect(i);
                if (r.Bottom < 0) continue;
                if (r.Top > client.Height) break;
                if (first < 0) first = i;
                last = i;
                Rectangle vis = Rectangle.Intersect(r, client);
                if (vis.Width <= 0 || vis.Height <= 0) continue;
                Rectangle need = new Rectangle(vis.X - r.X, vis.Y - r.Y, vis.Width, vis.Height);
                try
                {
                    Tile t = GetTile(i, need);
                    g.DrawImageUnscaled(t.Bmp, r.X + t.Region.X, r.Y + t.Region.Y);
                }
                catch (Exception ex)
                {
                    g.FillRectangle(Brushes.White, r);
                    g.DrawString("Page could not be rendered: " + ex.Message, Font, Brushes.Firebrick, r.X + 10, r.Y + 10);
                }
                using (Pen p = new Pen(Color.FromArgb(20, 20, 22))) g.DrawRectangle(p, r.X - 1, r.Y - 1, r.Width + 1, r.Height + 1);
                try { PaintOverlays(g, i, r); } catch { }
            }
            if (first >= 0)
            {
                List<int> drop = new List<int>();
                foreach (int k in tiles.Keys) if (k < first - 1 || k > last + 1) drop.Add(k);
                foreach (int k in drop) DropTile(k);
            }
            UpdateCurrentPage();
        }

        void FillRects(Graphics g, int page, Rectangle pageRect, int start, int count, Color color)
        {
            using (Brush b = new SolidBrush(color))
                foreach (double[] q in doc.GetRects(page, start, count))
                {
                    Rectangle d = doc.RectToDevice(page, pw[page], ph[page], q[0], q[1], q[2], q[3]);
                    d.Offset(pageRect.X, pageRect.Y);
                    g.FillRectangle(b, d);
                }
        }

        void PaintOverlays(Graphics g, int page, Rectangle r)
        {
            if (hitPage == page && hitCount > 0) FillRects(g, page, r, hitIndex, hitCount, Color.FromArgb(110, 255, 170, 0));
            if (selPage == page && selA >= 0 && selB >= 0)
                FillRects(g, page, r, Math.Min(selA, selB), Math.Abs(selA - selB) + 1, Color.FromArgb(90, 40, 120, 255));
            if (tool != Tool.Edit) return;
            using (Pen faint = new Pen(Color.FromArgb(70, Accent)))
            using (Pen img = new Pen(Color.FromArgb(70, 90, 140, 255)))
            using (Pen hot = new Pen(Color.FromArgb(200, Accent)))
            using (Pen sel = new Pen(Accent, 2f))
            using (Pen scan = new Pen(Color.FromArgb(120, 255, 150, 0)))
            {
                img.DashStyle = DashStyle.Dash; scan.DashStyle = DashStyle.Dot;
                foreach (PdfRun run in doc.Runs(page))
                {
                    Rectangle d = RunRect(run);
                    d.Inflate(2, 2);
                    bool isSel = selected != null && run.Objs[0] == selected.Objs[0];
                    bool isHot = hover != null && run.Objs[0] == hover.Objs[0];
                    g.DrawRectangle(isSel ? sel : isHot ? hot : run.Kind != Native.OBJ_TEXT ? img : run.Hidden ? scan : faint, d);
                    if (isSel && dragging && moved)
                    {
                        d.Offset(dragNow.X - dragStart.X, dragNow.Y - dragStart.Y);
                        using (Pen ghost = new Pen(Accent)) { ghost.DashStyle = DashStyle.Dash; g.DrawRectangle(ghost, d); }
                    }
                }
            }
        }

        // ---------------------------------------------------------------- mouse

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (editor != null) CommitEditor();
            Focus();
            if (doc == null || e.Button != MouseButtons.Left) return;
            Point local;
            int page = PageAt(e.Location, out local);
            if (tool == Tool.Select)
            {
                if (page >= 0 && doc.HasForm)
                {
                    PointF fp = ToPage(page, e.Location);
                    bool onField = doc.FormFieldAt(page, fp.X, fp.Y) >= 0;
                    if (onField || doc.FormFocusPage == page)
                    {
                        bool taken = doc.FormMouse(page, 1, fp.X, fp.Y, Mods());
                        if (taken || onField)
                        {
                            formDown = true; selPage = -1; selA = selB = -1; selecting = false;
                            RefreshForm(page);
                            Say("Filling the form. Tab moves to the next field, Esc leaves the field.");
                            return;
                        }
                    }
                }
                EndForm();
                selPage = page; selA = selB = -1; selecting = page >= 0;
                if (page >= 0)
                {
                    PointF pt = ToPage(page, e.Location);
                    selA = doc.CharIndexAt(page, pt.X, pt.Y, 8f);
                }
                Invalidate();
            }
            else if (tool == Tool.Edit)
            {
                PdfRun run = null;
                if (page >= 0) { PointF pt = ToPage(page, e.Location); run = doc.HitTest(page, pt.X, pt.Y); }
                selected = run;
                dragging = run != null; moved = false; dragStart = dragNow = e.Location;
                if (SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
                Invalidate();
            }
            else if (tool == Tool.AddText && page >= 0)
            {
                BeginAdd(page, ToPage(page, e.Location), e.Location);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (doc == null) return;
            if (tool == Tool.Select && formDown && FormActive)
            {
                // Dragging inside a field selects text there.
                int fpPage = doc.FormFocusPage;
                PointF fp = ToPage(fpPage, e.Location);
                doc.FormMouse(fpPage, 0, fp.X, fp.Y, Mods());
                if (Environment.TickCount - lastFormPaint > 60) RefreshForm(fpPage);
                return;
            }
            if (tool == Tool.Select)
            {
                if (selecting && selPage >= 0)
                {
                    PointF pt = ToPage(selPage, e.Location);
                    int idx = doc.CharIndexAt(selPage, pt.X, pt.Y, 12f);
                    if (idx >= 0)
                    {
                        if (selA < 0) selA = idx; else if (idx != selB) { selB = idx; Invalidate(); }
                    }
                }
                else
                {
                    Point local;
                    int page = PageAt(e.Location, out local);
                    bool overText = false, overField = false;
                    if (page >= 0)
                    {
                        PointF pt = ToPage(page, e.Location);
                        overField = doc.HasForm && doc.FormFieldAt(page, pt.X, pt.Y) >= 0;
                        overText = !overField && doc.CharIndexAt(page, pt.X, pt.Y, 3f) >= 0;
                    }
                    UseCursor(overField ? 4 : overText ? 1 : 0);
                }
            }
            else if (tool == Tool.Edit)
            {
                if (dragging)
                {
                    dragNow = e.Location;
                    if (Math.Abs(dragNow.X - dragStart.X) + Math.Abs(dragNow.Y - dragStart.Y) > 5) moved = true;
                    if (moved) Invalidate();
                    return;
                }
                Point local;
                int page = PageAt(e.Location, out local);
                PdfRun run = null;
                if (page >= 0) { PointF pt = ToPage(page, e.Location); run = doc.HitTest(page, pt.X, pt.Y); }
                bool changed = (run == null) != (hover == null) || (run != null && hover != null && run.Objs[0] != hover.Objs[0]);
                hover = run;
                UseCursor(run != null ? 2 : 0);
                if (changed) Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (doc == null) return;
            if (formDown)
            {
                formDown = false;
                if (FormActive)
                {
                    int fpPage = doc.FormFocusPage;
                    PointF fp = ToPage(fpPage, e.Location);
                    doc.FormMouse(fpPage, 2, fp.X, fp.Y, Mods());
                    RefreshForm(fpPage);
                }
                return;
            }
            if (tool == Tool.Select && selecting)
            {
                selecting = false;
                if (selA >= 0 && selB >= 0) Say((Math.Abs(selA - selB) + 1) + " characters selected. Ctrl+C copies them.");
            }
            else if (tool == Tool.Edit && dragging)
            {
                dragging = false;
                if (moved && selected != null)
                {
                    try
                    {
                        PointF a = ToPage(selected.Page, dragStart), b = ToPage(selected.Page, e.Location);
                        IntPtr key = selected.Objs[0];
                        int page = selected.Page;
                        doc.Move(selected, b.X - a.X, b.Y - a.Y);
                        AfterEdit(page, key);
                        Say("Moved. Ctrl+Z undoes it.");
                    }
                    catch (Exception ex) { Say("Move failed: " + ex.Message); }
                }
                moved = false;
                Invalidate();
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (doc == null || e.Button != MouseButtons.Left) return;
            Point local;
            int page = PageAt(e.Location, out local);
            if (page < 0) return;
            PointF pt = ToPage(page, e.Location);
            if (tool == Tool.Edit)
            {
                dragging = false; moved = false;
                PdfRun run = doc.HitTest(page, pt.X, pt.Y);
                if (run != null && run.Kind == Native.OBJ_TEXT) BeginEdit(run);
            }
            else if (tool == Tool.Select)
            {
                if (FormActive && doc.FormFocusPage == page) { doc.FormMouse(page, 3, pt.X, pt.Y, Mods()); RefreshForm(page); return; }
                int idx = doc.CharIndexAt(page, pt.X, pt.Y, 4f);
                if (idx < 0) return;
                int n = doc.CharCount(page);
                string all = doc.GetText(page, 0, n);
                if (idx >= all.Length) return;
                int a = idx, b = idx;
                while (a > 0 && char.IsLetterOrDigit(all[a - 1])) a--;
                while (b < all.Length - 1 && char.IsLetterOrDigit(all[b + 1])) b++;
                selPage = page; selA = a; selB = b; selecting = false;
                Invalidate();
            }
        }

        // ---------------------------------------------------------------- keyboard

        protected override bool IsInputKey(Keys keyData)
        {
            switch (keyData & Keys.KeyCode)
            {
                case Keys.Up: case Keys.Down: case Keys.Left: case Keys.Right: case Keys.Enter: case Keys.Escape:
                    return true;
                case Keys.Tab:
                    if (FormActive) return true;
                    break;
            }
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (doc == null) return;
            if (FormActive)
            {
                int fpPage = doc.FormFocusPage;
                try
                {
                    if (e.KeyCode == Keys.Escape) { EndForm(); e.Handled = true; return; }
                    if (e.Control && !e.Alt)
                    {
                        if (e.KeyCode == Keys.A) doc.FormSelectAll();
                        else if (e.KeyCode == Keys.C || e.KeyCode == Keys.X)
                        {
                            string sel = doc.FormSelectedText();
                            if (sel.Length > 0) Clipboard.SetText(sel);
                            if (e.KeyCode == Keys.X) doc.FormReplaceSelection("");
                        }
                        else if (e.KeyCode == Keys.V) { if (Clipboard.ContainsText()) doc.FormReplaceSelection(Clipboard.GetText()); }
                        else if (e.KeyCode == Keys.Z) doc.FormUndoTyping();
                        else doc.FormKey((int)e.KeyCode, Mods(), true);
                        e.SuppressKeyPress = true;
                    }
                    else doc.FormKey((int)e.KeyCode, Mods(), true);
                }
                catch (Exception ex) { Say("Form input failed: " + ex.Message); }
                RefreshForm(doc.FormFocusPage >= 0 ? doc.FormFocusPage : fpPage);
                e.Handled = true;
                return;
            }
            bool ctrl = e.Control;
            if (ctrl && e.KeyCode == Keys.C) { CopySelection(); e.Handled = true; return; }
            if (ctrl && e.KeyCode == Keys.A && tool == Tool.Select)
            {
                int n = doc.CharCount(currentPage);
                if (n > 0) { selPage = currentPage; selA = 0; selB = n - 1; Invalidate(); Say("All text on page " + (currentPage + 1) + " selected."); }
                e.Handled = true; return;
            }
            if (tool == Tool.Edit && selected != null)
            {
                int nx = 0, ny = 0, amt = e.Shift ? 10 : 1;
                switch (e.KeyCode)
                {
                    case Keys.Delete: DeleteSelected(); e.Handled = true; return;
                    case Keys.Enter: case Keys.F2: if (selected.Kind == Native.OBJ_TEXT) BeginEdit(selected); e.Handled = true; return;
                    case Keys.Escape: selected = null; Invalidate(); if (SelectionChanged != null) SelectionChanged(this, EventArgs.Empty); e.Handled = true; return;
                    case Keys.Left: nx = -amt; break;
                    case Keys.Right: nx = amt; break;
                    case Keys.Up: ny = amt; break;
                    case Keys.Down: ny = -amt; break;
                }
                if (nx != 0 || ny != 0)
                {
                    IntPtr key = selected.Objs[0]; int page = selected.Page;
                    try { doc.Move(selected, nx, ny); AfterEdit(page, key); } catch (Exception ex) { Say("Move failed: " + ex.Message); }
                    e.Handled = true; return;
                }
            }
            int line = (int)(60 * dpi / 96f);
            switch (e.KeyCode)
            {
                case Keys.Down: ScrollBy(0, line); break;
                case Keys.Up: ScrollBy(0, -line); break;
                case Keys.Left: ScrollBy(-line, 0); break;
                case Keys.Right: ScrollBy(line, 0); break;
                case Keys.PageDown: case Keys.Space: ScrollBy(0, (int)(ClientSize.Height * 0.9)); break;
                case Keys.PageUp: ScrollBy(0, -(int)(ClientSize.Height * 0.9)); break;
                case Keys.Home: GoToPage(0); break;
                case Keys.End: GoToPage(py.Length - 1); break;
            }
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (!FormActive) return;
            char c = e.KeyChar;
            if (c >= 32 || c == 8 || c == 13) { doc.FormChar(c, 0); RefreshForm(doc.FormFocusPage); }
            e.Handled = true;
        }

        public void CopySelection()
        {
            if (doc == null || selPage < 0 || selA < 0 || selB < 0) return;
            string s = doc.GetText(selPage, Math.Min(selA, selB), Math.Abs(selA - selB) + 1);
            if (s.Length == 0) return;
            try { Clipboard.SetText(s); Say("Copied " + s.Length + " characters."); } catch { Say("The clipboard is busy. Try again."); }
        }

        // ---------------------------------------------------------------- search

        public void ShowHit(int page, int index, int count)
        {
            hitPage = page; hitIndex = index; hitCount = count;
            List<double[]> rects = doc.GetRects(page, index, count);
            if (rects.Count > 0)
            {
                double[] q = rects[0];
                Rectangle d = doc.RectToDevice(page, pw[page], ph[page], q[0], q[1], q[2], q[3]);
                int docY = py[page] + d.Y;
                int top = -AutoScrollPosition.Y;
                if (docY < top + 20 || docY + d.Height > top + ClientSize.Height - 20)
                    AutoScrollPosition = new Point(-AutoScrollPosition.X, Math.Max(0, docY - ClientSize.Height / 3));
            }
            else GoToPage(page);
            Invalidate();
            UpdateCurrentPage();
        }

        public void ClearHit() { hitPage = -1; hitCount = 0; Invalidate(); }
        public int HitPage { get { return hitPage; } }
        public int HitIndex { get { return hitIndex; } }

        // ---------------------------------------------------------------- editing

        void AfterEdit(int page, IntPtr keep)
        {
            DropTile(page);
            hover = null;
            selected = doc.RunOf(page, keep);
            if (selPage == page) { selPage = -1; selA = selB = -1; }
            if (hitPage == page) { hitPage = -1; hitCount = 0; }
            Invalidate();
            if (Modified != null) Modified(this, EventArgs.Empty);
            if (SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
        }

        public void DeleteSelected()
        {
            if (doc == null || tool != Tool.Edit || selected == null) return;
            int page = selected.Page;
            try { doc.ScanFamily = AddFamily; doc.Delete(selected); AfterEdit(page, IntPtr.Zero); Say("Deleted. Ctrl+Z undoes it."); }
            catch (Exception ex) { Say("Delete failed: " + ex.Message); }
        }

        public void ApplyColor(Color c)
        {
            if (doc == null || tool != Tool.Edit || selected == null || selected.Kind != Native.OBJ_TEXT) return;
            IntPtr key = selected.Objs[0]; int page = selected.Page;
            try { doc.SetColor(selected, c); AfterEdit(page, key); } catch (Exception ex) { Say("Color change failed: " + ex.Message); }
        }

        public void ApplySize(float size)
        {
            if (doc == null || tool != Tool.Edit || selected == null || selected.Kind != Native.OBJ_TEXT) return;
            if (Math.Abs(selected.Size - size) < 0.05f) return;
            IntPtr key = selected.Objs[0]; int page = selected.Page;
            try { doc.SetSize(selected, size); AfterEdit(page, key); } catch (Exception ex) { Say("Size change failed: " + ex.Message); }
        }

        static string ScreenFamily(string pdfFont)
        {
            string n = (pdfFont ?? "").ToLowerInvariant();
            if (n.Contains("courier") || n.Contains("mono") || n.Contains("consol")) return "Courier New";
            if (!n.Contains("sans") && (n.Contains("times") || n.Contains("serif") || n.Contains("roman") || n.Contains("georgia") || n.Contains("cambria") || n.Contains("garamond"))) return "Times New Roman";
            return "Arial";
        }

        void BeginEdit(PdfRun run)
        {
            CommitEditor();
            editRun = null; editPara = null; selected = run;
            float px = Math.Max(9f, run.Size * PxPerPoint);
            PdfPara para = Reflow && !run.Hidden ? doc.ParagraphOf(run) : null;
            if (para != null && (para.Lines.Count > 1 || para.Lines[0].Runs.Count > 1))
            {
                editPara = para;
                Rectangle pr = PageRect(para.Page);
                Rectangle d = doc.RectToDevice(para.Page, pw[para.Page], ph[para.Page], para.L, para.B, para.R, para.T);
                d.Offset(pr.X, pr.Y);
                px = Math.Max(9f, para.Size * PxPerPoint);
                int lineH = (int)(px * 1.3f);
                ShowEditor(new Point(d.X - 4, d.Y - 4), Math.Max(d.Width + 12, 260), para.Text, px, ScreenFamily(run.FontName), Math.Max(d.Height + lineH * 2, lineH * 3));
                Say("Editing the paragraph. It rewraps when you press Enter. Esc cancels.");
                return;
            }
            editRun = run;
            Rectangle rr = RunRect(run);
            ShowEditor(new Point(rr.X - 3, rr.Y - 3), Math.Max(rr.Width + 80, 180), run.Text, px, ScreenFamily(run.FontName), 0);
            Say(run.Hidden ? "Retyping a scanned line. Enter applies, Esc cancels." : "Editing text. Enter applies, Esc cancels.");
        }

        void BeginAdd(int page, PointF pagePoint, Point client)
        {
            CommitEditor();
            editRun = null; editPara = null; addPage = page; addPoint = pagePoint;
            float px = Math.Max(9f, AddSize * PxPerPoint);
            ShowEditor(new Point(client.X - 3, client.Y - (int)(px * 1.05f) - 3), 260, "", px, AddFamily, 0);
            Say("Type the new text. Enter places it, Esc cancels.");
        }

        void ShowEditor(Point at, int width, string text, float pixelSize, string family, int multilineHeight)
        {
            TextBox tb = new TextBox();
            bool multi = multilineHeight > 0;
            if (multi) { tb.Multiline = true; tb.WordWrap = true; tb.AcceptsReturn = false; tb.ScrollBars = ScrollBars.Vertical; }
            tb.BorderStyle = BorderStyle.FixedSingle;
            tb.BackColor = Color.FromArgb(255, 252, 214);
            tb.ForeColor = Color.Black;
            try { tb.Font = new Font(family, pixelSize * 0.92f, GraphicsUnit.Pixel); } catch { }
            tb.Text = text;
            tb.Location = new Point(Math.Max(0, at.X), Math.Max(0, at.Y));
            tb.Width = Math.Max(120, Math.Min(width, Math.Max(120, ClientSize.Width - tb.Left - 4)));
            if (multi) tb.Height = Math.Max(60, Math.Min(multilineHeight, Math.Max(60, ClientSize.Height - tb.Top - 4)));
            tb.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; CommitEditor(); Focus(); }
                else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; CancelEditor(); Focus(); }
                else if (e.Control && e.KeyCode == Keys.A) { e.SuppressKeyPress = true; tb.SelectAll(); }
            };
            tb.LostFocus += delegate { CommitEditor(); };
            tb.TextChanged += delegate
            {
                if (multi) return;
                int want = TextRenderer.MeasureText(tb.Text + "MM", tb.Font).Width;
                int max = Math.Max(120, ClientSize.Width - tb.Left - 4);
                if (want > tb.Width) tb.Width = Math.Min(want, max);
            };
            editor = tb;
            Controls.Add(tb);
            if (multi)
            {
                // Set the size again once the box is on screen; some WinForms builds measure wrapping from the first size only.
                Size want = tb.Size;
                tb.WordWrap = false; tb.Size = want; tb.WordWrap = true;
                tb.Text = text;
            }
            tb.Focus();
            tb.SelectionStart = tb.Text.Length;
            Invalidate();
        }

        TextBox TakeEditor()
        {
            TextBox tb = editor;
            editor = null;
            if (tb == null) return null;
            Controls.Remove(tb);
            if (IsHandleCreated) BeginInvoke((MethodInvoker)delegate { tb.Dispose(); }); else tb.Dispose();
            return tb;
        }

        public void CancelEditor()
        {
            if (editor == null || editorClosing) return;
            editorClosing = true;
            try { TakeEditor(); editRun = null; editPara = null; Say("Edit cancelled."); Invalidate(); }
            finally { editorClosing = false; }
        }

        public void CommitEditor()
        {
            EndForm();
            if (editor == null || editorClosing) return;
            editorClosing = true;
            try
            {
                string text = editor.Text;
                TakeEditor();
                if (editPara != null)
                {
                    PdfPara para = editPara; editPara = null;
                    string note;
                    doc.EditParagraph(para, text, out note);
                    if (note.Length > 0) { AfterEdit(para.Page, IntPtr.Zero); Say(note + " Ctrl+Z undoes it."); }
                    else Invalidate();
                }
                else if (editRun != null)
                {
                    PdfRun run = editRun; editRun = null;
                    if (text == run.Text) { Invalidate(); return; }
                    string note;
                    doc.ScanFamily = AddFamily;
                    IntPtr o = doc.EditText(run, text, out note);
                    AfterEdit(run.Page, o);
                    Say(note.Length > 0 ? note : "Text updated. Ctrl+Z undoes it.");
                }
                else
                {
                    IntPtr o = doc.AddText(addPage, addPoint.X, addPoint.Y, text, AddFamily, AddBold, AddItalic, AddSize, AddColor);
                    if (o != IntPtr.Zero) { AfterEdit(addPage, o); Say("Text added. Ctrl+Z undoes it."); }
                    else Invalidate();
                }
            }
            catch (Exception ex) { Say("Edit failed: " + ex.Message); }
            finally { editorClosing = false; editRun = null; editPara = null; }
        }
    }
}
