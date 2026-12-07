// LitePDF: main window.
using System;
using System.Drawing;
using System.Drawing.Printing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LitePDF
{
    static class Program
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main(string[] args)
        {
            try { if (Environment.OSVersion.Platform == PlatformID.Win32NT) SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e)
            {
                MessageBox.Show(e.Exception.Message, "LitePDF", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            };
            Application.Run(new MainForm(args.Length > 0 ? args[0] : null));
        }
    }

    sealed class DarkColors : ProfessionalColorTable
    {
        static readonly Color Bar = Color.FromArgb(45, 45, 48), Hot = Color.FromArgb(70, 70, 76), Down = Color.FromArgb(0, 122, 80), Line = Color.FromArgb(70, 70, 74);
        public override Color ToolStripGradientBegin { get { return Bar; } }
        public override Color ToolStripGradientMiddle { get { return Bar; } }
        public override Color ToolStripGradientEnd { get { return Bar; } }
        public override Color ToolStripBorder { get { return Bar; } }
        public override Color StatusStripGradientBegin { get { return Bar; } }
        public override Color StatusStripGradientEnd { get { return Bar; } }
        public override Color ButtonSelectedHighlight { get { return Hot; } }
        public override Color ButtonSelectedGradientBegin { get { return Hot; } }
        public override Color ButtonSelectedGradientMiddle { get { return Hot; } }
        public override Color ButtonSelectedGradientEnd { get { return Hot; } }
        public override Color ButtonSelectedBorder { get { return Line; } }
        public override Color ButtonPressedGradientBegin { get { return Down; } }
        public override Color ButtonPressedGradientMiddle { get { return Down; } }
        public override Color ButtonPressedGradientEnd { get { return Down; } }
        public override Color ButtonCheckedGradientBegin { get { return Down; } }
        public override Color ButtonCheckedGradientMiddle { get { return Down; } }
        public override Color ButtonCheckedGradientEnd { get { return Down; } }
        public override Color ButtonCheckedHighlight { get { return Down; } }
        public override Color SeparatorDark { get { return Line; } }
        public override Color SeparatorLight { get { return Bar; } }
        public override Color GripDark { get { return Bar; } }
        public override Color GripLight { get { return Bar; } }
        public override Color OverflowButtonGradientBegin { get { return Bar; } }
        public override Color OverflowButtonGradientMiddle { get { return Bar; } }
        public override Color OverflowButtonGradientEnd { get { return Bar; } }
    }

    public sealed class MainForm : Form
    {
        static readonly Color Fore = Color.FromArgb(232, 232, 236), Field = Color.FromArgb(30, 30, 32);

        PdfDoc doc;
        readonly PageView view = new PageView();
        readonly ToolStrip barMain = new ToolStrip(), barEdit = new ToolStrip();
        readonly StatusStrip status = new StatusStrip();
        readonly ToolStripStatusLabel lblStatus = new ToolStripStatusLabel(), lblInfo = new ToolStripStatusLabel();
        ToolStripTextBox txtPage, txtFind;
        ToolStripLabel lblPages;
        ToolStripComboBox cmbZoom, cmbFont, cmbSize;
        ToolStripButton btnSelect, btnEdit, btnAdd, btnBold, btnItalic, btnColor, btnSave, btnUndo, btnCase, btnReflow;
        bool syncing;

        public MainForm(string startFile)
        {
            Text = "LitePDF";
            StartPosition = FormStartPosition.WindowsDefaultBounds;
            MinimumSize = new Size(640, 400);
            BackColor = Color.FromArgb(45, 45, 48);
            AllowDrop = true;
            KeyPreview = true;
            try { Icon = MakeIcon(); } catch { }

            ToolStripProfessionalRenderer renderer = new ToolStripProfessionalRenderer(new DarkColors());
            renderer.RoundedEdges = false;
            BuildMainBar(); BuildEditBar();
            foreach (ToolStrip ts in new ToolStrip[] { barMain, barEdit, status })
            {
                ts.Renderer = renderer; ts.GripStyle = ToolStripGripStyle.Hidden; ts.BackColor = Color.FromArgb(45, 45, 48); ts.ForeColor = Fore;
                ts.Padding = new Padding(6, 2, 6, 2);
                foreach (ToolStripItem it in ts.Items) Style(it);
            }
            status.SizingGrip = true;
            lblStatus.Spring = true; lblStatus.TextAlign = ContentAlignment.MiddleLeft; lblStatus.Text = "Ready";
            status.Items.Add(lblStatus); status.Items.Add(lblInfo);
            Style(lblStatus); Style(lblInfo);

            view.Dock = DockStyle.Fill;
            Controls.Add(view);
            Controls.Add(barEdit);
            Controls.Add(barMain);
            Controls.Add(status);

            view.PageChanged += delegate { UpdatePageBox(); };
            view.ZoomChanged += delegate { UpdateZoomBox(); };
            view.Modified += delegate { UpdateTitle(); };
            view.SelectionChanged += delegate { SyncSelection(); };
            view.Status += delegate(string s) { lblStatus.Text = s; };
            DragEnter += delegate(object s, DragEventArgs e) { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            DragDrop += delegate(object s, DragEventArgs e)
            {
                string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null && files.Length > 0 && ConfirmDiscard()) OpenFile(files[0]);
            };
            UpdateTitle(); UpdateZoomBox(); UpdatePageBox();
            if (startFile != null) Shown += delegate { OpenFile(startFile); };
        }

        static Icon MakeIcon()
        {
            using (Bitmap b = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(b))
                using (Font f = new Font("Arial", 9f, FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    g.Clear(Color.Transparent);
                    g.FillRectangle(new SolidBrush(Color.FromArgb(34, 34, 38)), 4, 1, 24, 30);
                    g.FillRectangle(new SolidBrush(Color.FromArgb(0, 200, 120)), 4, 20, 24, 11);
                    g.DrawString("PDF", f, Brushes.White, 5, 20);
                }
                return Icon.FromHandle(b.GetHicon());
            }
        }

        void Style(ToolStripItem it)
        {
            it.ForeColor = Fore;
            ToolStripTextBox tb = it as ToolStripTextBox;
            if (tb != null) { tb.BackColor = Field; tb.ForeColor = Fore; tb.BorderStyle = BorderStyle.FixedSingle; }
            ToolStripComboBox cb = it as ToolStripComboBox;
            if (cb != null) { cb.BackColor = Field; cb.ForeColor = Fore; cb.FlatStyle = FlatStyle.Flat; }
        }

        ToolStripButton Button(ToolStrip bar, string text, string tip, EventHandler click)
        {
            ToolStripButton b = new ToolStripButton(text);
            b.DisplayStyle = ToolStripItemDisplayStyle.Text;
            b.ToolTipText = tip;
            b.Margin = new Padding(1, 1, 1, 1);
            b.Padding = new Padding(4, 2, 4, 2);
            if (click != null) b.Click += click;
            bar.Items.Add(b);
            return b;
        }

        void BuildMainBar()
        {
            Button(barMain, "Open", "Open a PDF (Ctrl+O)", delegate { OpenDialog(); });
            btnSave = Button(barMain, "Save", "Save (Ctrl+S)", delegate { Save(false); });
            Button(barMain, "Save As", "Save a copy under a new name (Ctrl+Shift+S)", delegate { Save(true); });
            Button(barMain, "Print", "Print (Ctrl+P)", delegate { Print(); });
            barMain.Items.Add(new ToolStripSeparator());
            Button(barMain, "<", "Previous page", delegate { view.GoToPage(view.CurrentPage - 1); });
            txtPage = new ToolStripTextBox(); txtPage.AutoSize = false; txtPage.Size = new Size(48, 23); txtPage.TextBoxTextAlign = HorizontalAlignment.Center;
            txtPage.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                int p;
                if (int.TryParse(txtPage.Text.Trim(), out p)) view.GoToPage(p - 1);
                UpdatePageBox(); view.Focus();
            };
            barMain.Items.Add(txtPage);
            lblPages = new ToolStripLabel("of 0"); barMain.Items.Add(lblPages);
            Button(barMain, ">", "Next page", delegate { view.GoToPage(view.CurrentPage + 1); });
            barMain.Items.Add(new ToolStripSeparator());
            Button(barMain, "Zoom Out", "Zoom out (Ctrl+Minus or Ctrl+Wheel)", delegate { view.ZoomStep(-1); });
            cmbZoom = new ToolStripComboBox(); cmbZoom.AutoSize = false; cmbZoom.Width = 96;
            cmbZoom.Items.AddRange(new object[] { "Fit Width", "Fit Page", "50%", "75%", "100%", "125%", "150%", "200%", "300%", "400%" });
            cmbZoom.SelectedIndexChanged += delegate { if (!syncing) { ApplyZoomText(); view.Focus(); } };
            cmbZoom.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ApplyZoomText(); view.Focus(); } };
            barMain.Items.Add(cmbZoom);
            Button(barMain, "Zoom In", "Zoom in (Ctrl+Plus or Ctrl+Wheel)", delegate { view.ZoomStep(1); });
            barMain.Items.Add(new ToolStripSeparator());
            barMain.Items.Add(new ToolStripLabel("Find"));
            txtFind = new ToolStripTextBox(); txtFind.AutoSize = false; txtFind.Size = new Size(170, 23);
            txtFind.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Find(!e.Shift); }
                else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; view.ClearHit(); view.Focus(); }
            };
            barMain.Items.Add(txtFind);
            Button(barMain, "Prev", "Previous match (Shift+F3)", delegate { Find(false); });
            Button(barMain, "Next", "Next match (F3)", delegate { Find(true); });
            btnCase = Button(barMain, "Aa", "Match case", null);
            btnCase.CheckOnClick = true;
            barMain.Items.Add(new ToolStripSeparator());
            Button(barMain, "OCR", "Recognize the text on scanned pages so it can be searched, copied and edited", delegate { Ocr(); });
        }

        void BuildEditBar()
        {
            btnSelect = Button(barEdit, "Select", "Read and select text to copy", delegate { SetTool(Tool.Select); });
            btnEdit = Button(barEdit, "Edit Text", "Click a line to select it, double click to change its text, drag to move it, Delete removes it", delegate { SetTool(Tool.Edit); });
            btnAdd = Button(barEdit, "Add Text", "Click anywhere on a page to type new text", delegate { SetTool(Tool.AddText); });
            btnSelect.Checked = true;
            btnReflow = Button(barEdit, "Reflow", "On: double clicking text edits the whole paragraph, rewraps it, and moves the content below. Off: one line at a time, nothing else moves.", null);
            btnReflow.CheckOnClick = true; btnReflow.Checked = true;
            btnReflow.CheckedChanged += delegate { view.Reflow = btnReflow.Checked; lblStatus.Text = btnReflow.Checked ? "Reflow on: paragraphs rewrap when edited." : "Reflow off: edits stay on their own line."; };
            barEdit.Items.Add(new ToolStripSeparator());
            cmbFont = new ToolStripComboBox(); cmbFont.AutoSize = false; cmbFont.Width = 150; cmbFont.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbFont.Items.AddRange(new object[] { "Arial", "Times New Roman", "Courier New", "Calibri", "Segoe UI", "Verdana", "Tahoma", "Georgia", "Consolas" });
            cmbFont.SelectedIndex = 0;
            cmbFont.ToolTipText = "Font for new text and for retyped scanned lines";
            cmbFont.SelectedIndexChanged += delegate { view.AddFamily = (string)cmbFont.SelectedItem; };
            barEdit.Items.Add(cmbFont);
            cmbSize = new ToolStripComboBox(); cmbSize.AutoSize = false; cmbSize.Width = 60;
            cmbSize.Items.AddRange(new object[] { "8", "9", "10", "11", "12", "14", "16", "18", "20", "24", "28", "36", "48", "72" });
            cmbSize.Text = "12";
            cmbSize.ToolTipText = "Size in points. Applies to new text and to the selected line.";
            cmbSize.SelectedIndexChanged += delegate { if (!syncing) ApplySize(); };
            cmbSize.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ApplySize(); view.Focus(); } };
            barEdit.Items.Add(cmbSize);
            btnBold = Button(barEdit, "B", "Bold (new text)", null); btnBold.CheckOnClick = true; btnBold.Font = new Font(barEdit.Font, FontStyle.Bold);
            btnBold.CheckedChanged += delegate { view.AddBold = btnBold.Checked; };
            btnItalic = Button(barEdit, "I", "Italic (new text)", null); btnItalic.CheckOnClick = true; btnItalic.Font = new Font(barEdit.Font, FontStyle.Italic);
            btnItalic.CheckedChanged += delegate { view.AddItalic = btnItalic.Checked; };
            btnColor = Button(barEdit, "Color", "Text color. Applies to new text and to the selected line.", delegate { PickColor(); });
            btnColor.DisplayStyle = ToolStripItemDisplayStyle.ImageAndText;
            SetSwatch(Color.Black);
            barEdit.Items.Add(new ToolStripSeparator());
            Button(barEdit, "Delete", "Delete the selected text or image (Del)", delegate { view.DeleteSelected(); });
            btnUndo = Button(barEdit, "Undo", "Undo the last change (Ctrl+Z)", delegate { Undo(); });
            barEdit.Items.Add(new ToolStripSeparator());
            Button(barEdit, "Rotate Page", "Rotate the current page a quarter turn clockwise", delegate { PageOp(true); });
            Button(barEdit, "Delete Page", "Remove the current page from the document", delegate { PageOp(false); });

        }

        void SetSwatch(Color c)
        {
            Bitmap b = new Bitmap(16, 16);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.Clear(c);
                g.DrawRectangle(Pens.Gray, 0, 0, 15, 15);
            }
            Image old = btnColor.Image;
            btnColor.Image = b;
            if (old != null) old.Dispose();
        }

        // ---------------------------------------------------------------- state sync

        void UpdateTitle()
        {
            string name = doc != null ? Path.GetFileName(doc.FilePath) : null;
            Text = name == null ? "LitePDF" : "LitePDF: " + name + (doc.Dirty ? " *" : "");
            btnSave.Enabled = doc != null;
            btnUndo.Enabled = doc != null && doc.CanUndo;
        }

        void UpdatePageBox()
        {
            int n = doc != null ? doc.PageCount : 0;
            txtPage.Text = n == 0 ? "" : (view.CurrentPage + 1).ToString();
            lblPages.Text = "of " + n;
            if (doc != null && n > 0)
            {
                SizeF s = doc.Sizes[Math.Min(view.CurrentPage, n - 1)];
                lblInfo.Text = string.Format(CultureInfo.InvariantCulture, "{0:0.##} x {1:0.##} in", s.Width / 72f, s.Height / 72f);
            }
            else lblInfo.Text = "";
        }

        void UpdateZoomBox()
        {
            syncing = true;
            try
            {
                string pct = ((int)Math.Round(view.Zoom * 100)) + "%";
                cmbZoom.Text = view.ZoomMode == ZoomMode.FitWidth ? "Fit Width" : view.ZoomMode == ZoomMode.FitPage ? "Fit Page" : pct;
                cmbZoom.ToolTipText = "Zoom: " + pct;
            }
            finally { syncing = false; }
        }

        void ApplyZoomText()
        {
            string t = (cmbZoom.Text ?? "").Trim().ToLowerInvariant();
            if (t.StartsWith("fit w")) view.SetZoomMode(ZoomMode.FitWidth);
            else if (t.StartsWith("fit p")) view.SetZoomMode(ZoomMode.FitPage);
            else
            {
                float v;
                if (float.TryParse(t.TrimEnd('%', ' '), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v >= 10 && v <= 800) view.SetZoom(v / 100f);
                else UpdateZoomBox();
            }
        }

        void SetTool(Tool t)
        {
            if (doc == null && t != Tool.Select) { lblStatus.Text = "Open a PDF first."; t = Tool.Select; }
            view.Tool = t;
            btnSelect.Checked = t == Tool.Select; btnEdit.Checked = t == Tool.Edit; btnAdd.Checked = t == Tool.AddText;
            if (t == Tool.Edit) lblStatus.Text = "Edit Text: click selects, double click edits, drag moves, Del deletes, arrow keys nudge.";
            else if (t == Tool.AddText) lblStatus.Text = "Add Text: click where the new text should start.";
            else lblStatus.Text = "Select: drag over text, then Ctrl+C to copy.";
            view.Focus();
        }

        void SyncSelection()
        {
            PdfRun run = view.SelectedRun;
            UpdateTitle();
            if (run == null || run.Kind != Native.OBJ_TEXT) return;
            syncing = true;
            try { cmbSize.Text = (Math.Round(run.Size * 2) / 2).ToString(CultureInfo.InvariantCulture); }
            finally { syncing = false; }
            lblStatus.Text = "Selected text in " + (run.FontName.Length > 0 ? run.FontName : "unknown font") + ". Double click or press Enter to edit.";
        }

        void ApplySize()
        {
            float v;
            if (!float.TryParse((cmbSize.Text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) || v < 1 || v > 800) return;
            view.AddSize = v;
            view.ApplySize(v);
            UpdateTitle();
        }

        void PickColor()
        {
            using (ColorDialog dlg = new ColorDialog())
            {
                dlg.Color = view.AddColor; dlg.FullOpen = true;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                view.AddColor = dlg.Color;
                SetSwatch(dlg.Color);
                view.ApplyColor(dlg.Color);
                UpdateTitle();
            }
        }

        // ---------------------------------------------------------------- file actions

        bool ConfirmDiscard()
        {
            view.CommitEditor();
            if (doc == null || !doc.Dirty) return true;
            DialogResult r = MessageBox.Show(this, "Save changes to " + Path.GetFileName(doc.FilePath) + "?", "LitePDF", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r == DialogResult.Cancel) return false;
            if (r == DialogResult.Yes) return Save(false);
            return true;
        }

        void OpenDialog()
        {
            if (!ConfirmDiscard()) return;
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Filter = "PDF files (*.pdf)|*.pdf|All files (*.*)|*.*";
                if (dlg.ShowDialog(this) == DialogResult.OK) OpenFile(dlg.FileName);
            }
        }

        public void OpenFile(string path)
        {
            PdfDoc d = null;
            string pw = null;
            while (d == null)
            {
                try { d = PdfDoc.Open(path, pw); }
                catch (PdfPasswordException)
                {
                    pw = AskPassword(Path.GetFileName(path), pw != null);
                    if (pw == null) return;
                }
                catch (DllNotFoundException)
                {
                    MessageBox.Show(this, "pdfium.dll was not found. It has to sit in the same folder as LitePDF.exe.", "LitePDF", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, ex.Message, "LitePDF", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
            PdfDoc old = doc;
            doc = d;
            view.SetDocument(doc);
            if (old != null) old.Dispose();
            UpdateTitle(); UpdatePageBox(); UpdateZoomBox();
            lblStatus.Text = "Opened " + Path.GetFileName(path) + ", " + doc.PageCount + (doc.PageCount == 1 ? " page" : " pages");
            view.Focus();
        }

        string AskPassword(string file, bool retry)
        {
            using (Form f = new Form())
            {
                f.Text = "Password"; f.FormBorderStyle = FormBorderStyle.FixedDialog; f.StartPosition = FormStartPosition.CenterParent;
                f.MinimizeBox = false; f.MaximizeBox = false; f.ShowInTaskbar = false; f.ClientSize = new Size(360, 120);
                Label l = new Label(); l.Text = (retry ? "That password did not work. " : "") + file + " is protected. Enter its password:";
                l.SetBounds(12, 10, 336, 36);
                TextBox t = new TextBox(); t.UseSystemPasswordChar = true; t.SetBounds(12, 48, 336, 24);
                Button ok = new Button(); ok.Text = "Open"; ok.DialogResult = DialogResult.OK; ok.SetBounds(192, 82, 75, 28);
                Button no = new Button(); no.Text = "Cancel"; no.DialogResult = DialogResult.Cancel; no.SetBounds(273, 82, 75, 28);
                f.Controls.AddRange(new Control[] { l, t, ok, no });
                f.AcceptButton = ok; f.CancelButton = no;
                return f.ShowDialog(this) == DialogResult.OK ? t.Text : null;
            }
        }

        bool Save(bool saveAs)
        {
            if (doc == null) return false;
            view.CommitEditor();
            string path = doc.FilePath;
            if (saveAs)
            {
                using (SaveFileDialog dlg = new SaveFileDialog())
                {
                    dlg.Filter = "PDF files (*.pdf)|*.pdf";
                    dlg.FileName = Path.GetFileNameWithoutExtension(path) + " edited.pdf";
                    dlg.InitialDirectory = Path.GetDirectoryName(path);
                    if (dlg.ShowDialog(this) != DialogResult.OK) return false;
                    path = dlg.FileName;
                }
            }
            try
            {
                doc.Save(path);
                UpdateTitle();
                lblStatus.Text = "Saved " + Path.GetFileName(path);
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not save: " + ex.Message + "\n\nIf the file is open in another program, use Save As.", "LitePDF", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        void Undo()
        {
            if (doc == null) return;
            if (view.FormActive) view.EndForm();
            else if (view.IsEditing) { view.CancelEditor(); return; }
            if (!doc.CanUndo) { lblStatus.Text = "Nothing to undo."; return; }
            try { doc.Undo(); view.Reload(); lblStatus.Text = "Undone."; }
            catch (Exception ex) { lblStatus.Text = "Undo failed: " + ex.Message; }
            UpdateTitle(); UpdatePageBox();
        }

        void PageOp(bool rotate)
        {
            if (doc == null || doc.PageCount == 0) return;
            view.CommitEditor();
            int p = view.CurrentPage;
            try
            {
                if (rotate) doc.RotatePage(p, 1);
                else
                {
                    if (doc.PageCount <= 1) { lblStatus.Text = "A document needs at least one page."; return; }
                    if (MessageBox.Show(this, "Delete page " + (p + 1) + "?", "LitePDF", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
                    doc.DeletePage(p);
                }
                view.Reload();
                lblStatus.Text = rotate ? "Page rotated." : "Page deleted.";
            }
            catch (Exception ex) { lblStatus.Text = "Page change failed: " + ex.Message; }
            UpdateTitle(); UpdatePageBox();
        }

        void Ocr()
        {
            if (doc == null || doc.PageCount == 0) { lblStatus.Text = "Open a PDF first."; return; }
            view.CommitEditor();
            int current = view.CurrentPage;
            DialogResult choice = DialogResult.Yes;
            if (doc.PageCount > 1)
            {
                choice = MessageBox.Show(this, "Recognize text on page " + (current + 1) + " only?\n\nYes: this page\nNo: every page that has no text of its own",
                    "LitePDF", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (choice == DialogResult.Cancel) return;
            }
            Cursor old = Cursor;
            Cursor = Cursors.WaitCursor;
            int pages = 0, lines = 0;
            string engine = "";
            try
            {
                for (int p = 0; p < doc.PageCount; p++)
                {
                    if (choice == DialogResult.Yes && p != current) continue;
                    if (choice == DialogResult.No && doc.HasVisibleText(p)) continue;
                    lblStatus.Text = "Recognizing text on page " + (p + 1) + " of " + doc.PageCount + "...";
                    status.Refresh();
                    lines += doc.OcrPage(p, out engine);
                    pages++;
                }
                lblStatus.Text = pages == 0 ? "Every page already has text. Nothing to recognize."
                    : "Recognized " + lines + " lines on " + pages + (pages == 1 ? " page" : " pages") + " with " + engine + ". Find, copy and Edit Text now work there.";
            }
            catch (Exception ex)
            {
                lblStatus.Text = "Text recognition stopped.";
                MessageBox.Show(this, ex.Message, "LitePDF", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { Cursor = old; }
            view.Reload();
            UpdateTitle(); UpdatePageBox();
        }

        void Find(bool forward)
        {
            if (doc == null) return;
            string what = txtFind.Text;
            if (string.IsNullOrEmpty(what)) { txtFind.Focus(); return; }
            int page = view.HitPage >= 0 ? view.HitPage : view.CurrentPage;
            int index = view.HitPage >= 0 ? view.HitIndex : -1;
            int count;
            if (doc.Find(what, forward, btnCase.Checked, ref page, ref index, out count))
            {
                view.ShowHit(page, index, count);
                lblStatus.Text = "Found on page " + (page + 1);
            }
            else { view.ClearHit(); lblStatus.Text = "No match for \"" + what + "\""; }
        }

        void Print()
        {
            if (doc == null || doc.PageCount == 0) return;
            view.CommitEditor();
            using (PrintDialog dlg = new PrintDialog())
            using (PrintDocument pd = new PrintDocument())
            {
                int n = doc.PageCount;
                pd.DocumentName = Path.GetFileName(doc.FilePath);
                pd.PrinterSettings.MinimumPage = 1; pd.PrinterSettings.MaximumPage = n;
                pd.PrinterSettings.FromPage = 1; pd.PrinterSettings.ToPage = n;
                dlg.Document = pd; dlg.AllowSomePages = true; dlg.UseEXDialog = true;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                int first = 0, last = n - 1;
                if (pd.PrinterSettings.PrintRange == PrintRange.SomePages)
                {
                    first = Math.Max(0, pd.PrinterSettings.FromPage - 1);
                    last = Math.Min(n - 1, pd.PrinterSettings.ToPage - 1);
                }
                int cur = first;
                pd.QueryPageSettings += delegate(object s, QueryPageSettingsEventArgs e)
                {
                    if (cur <= last) e.PageSettings.Landscape = doc.Sizes[cur].Width > doc.Sizes[cur].Height;
                };
                pd.PrintPage += delegate(object s, PrintPageEventArgs e)
                {
                    SizeF sz = doc.Sizes[cur];
                    RectangleF b = e.PageBounds;                                   // hundredths of an inch
                    float k = Math.Min(b.Width / (sz.Width / 72f * 100f), b.Height / (sz.Height / 72f * 100f));
                    float w = sz.Width / 72f * 100f * k, h = sz.Height / 72f * 100f * k;
                    float res = Math.Min(300f, Math.Max(150f, e.Graphics.DpiX));
                    int pxW = Math.Max(1, (int)(w / 100f * res)), pxH = Math.Max(1, (int)(h / 100f * res));
                    using (Bitmap bmp = doc.Render(cur, pxW, pxH, new Rectangle(0, 0, pxW, pxH), true))
                    {
                        float x = (b.Width - w) / 2 - e.PageSettings.HardMarginX, y = (b.Height - h) / 2 - e.PageSettings.HardMarginY;
                        e.Graphics.DrawImage(bmp, x, y, w, h);
                    }
                    cur++;
                    e.HasMorePages = cur <= last;
                };
                try { pd.Print(); lblStatus.Text = "Sent to printer."; }
                catch (Exception ex) { MessageBox.Show(this, "Printing failed: " + ex.Message, "LitePDF", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            }
        }

        // ---------------------------------------------------------------- window plumbing

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            bool typing = view.IsEditing || txtFind.Focused || txtPage.Focused || cmbZoom.Focused || cmbSize.Focused;
            switch (keyData)
            {
                case Keys.Control | Keys.O: OpenDialog(); return true;
                case Keys.Control | Keys.S: Save(false); return true;
                case Keys.Control | Keys.Shift | Keys.S: Save(true); return true;
                case Keys.Control | Keys.P: Print(); return true;
                case Keys.Control | Keys.F: txtFind.Focus(); txtFind.SelectAll(); return true;
                case Keys.F3: Find(true); return true;
                case Keys.Shift | Keys.F3: Find(false); return true;
                case Keys.Control | Keys.Oemplus: case Keys.Control | Keys.Add: view.ZoomStep(1); return true;
                case Keys.Control | Keys.OemMinus: case Keys.Control | Keys.Subtract: view.ZoomStep(-1); return true;
                case Keys.Control | Keys.D0: case Keys.Control | Keys.NumPad0: view.SetZoomMode(ZoomMode.FitWidth); return true;
                case Keys.Control | Keys.D1: view.SetZoom(1f); return true;
                case Keys.Control | Keys.Z: if (!typing) { Undo(); return true; } break;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!ConfirmDiscard()) e.Cancel = true;
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            if (doc != null) doc.Dispose();
        }
    }
}
