// LitePDF: text recognition for scanned pages, and editing of scanned lines by covering and retyping them.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace LitePDF
{
    public sealed class OcrLine
    {
        public string Text = "";
        public float X, Y, W, H;    // pixels in the image that was recognized
    }

    /// <summary>Runs an OCR engine over an image file. Windows' built in recognizer comes first, Tesseract second.</summary>
    public static class OcrEngine
    {
        const string WindowsScript = @"
param([string]$Path)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
Add-Type -AssemblyName System.Runtime.WindowsRuntime
function Load($name) {
    foreach ($lib in 'Windows.Foundation', 'Windows.Storage', 'Windows.Storage.Streams', 'Windows.Graphics', 'Windows.Media') {
        try { $null = [Type]::GetType($name + ', ' + $lib + ', ContentType=WindowsRuntime', $true); return } catch { }
    }
    throw ('Windows type not available: ' + $name)
}
Load 'Windows.Storage.StorageFile'
Load 'Windows.Storage.FileAccessMode'
Load 'Windows.Storage.Streams.IRandomAccessStream'
Load 'Windows.Graphics.Imaging.BitmapDecoder'
Load 'Windows.Graphics.Imaging.SoftwareBitmap'
Load 'Windows.Media.Ocr.OcrEngine'
Load 'Windows.Media.Ocr.OcrResult'
$asTask = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
function Await($op, $type) {
    $task = $asTask.MakeGenericMethod($type).Invoke($null, @($op))
    $task.Wait(-1) | Out-Null
    $task.Result
}
$file = Await ([Windows.Storage.StorageFile]::GetFileFromPathAsync($Path)) ([Windows.Storage.StorageFile])
$stream = Await ($file.OpenAsync([Windows.Storage.FileAccessMode]::Read)) ([Windows.Storage.Streams.IRandomAccessStream])
$decoder = Await ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream)) ([Windows.Graphics.Imaging.BitmapDecoder])
$bitmap = Await ($decoder.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
$engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages()
if ($null -eq $engine) { throw 'No OCR language is installed in Windows.' }
$result = Await ($engine.RecognizeAsync($bitmap)) ([Windows.Media.Ocr.OcrResult])
$inv = [System.Globalization.CultureInfo]::InvariantCulture
foreach ($line in $result.Lines) {
    foreach ($w in $line.Words) {
        $r = $w.BoundingRect
        [Console]::WriteLine(('W' + [char]9 + $r.X.ToString($inv) + [char]9 + $r.Y.ToString($inv) + [char]9 + $r.Width.ToString($inv) + [char]9 + $r.Height.ToString($inv) + [char]9 + $w.Text))
    }
    [Console]::WriteLine('L')
}
[Console]::WriteLine('DONE')
";

        static bool IsWindows { get { return Environment.OSVersion.Platform == PlatformID.Win32NT; } }

        static string Run(string exe, string args, out string err, int timeoutMs)
        {
            err = "";
            ProcessStartInfo si = new ProcessStartInfo(exe, args);
            si.UseShellExecute = false; si.CreateNoWindow = true;
            si.RedirectStandardOutput = true; si.RedirectStandardError = true;
            si.StandardOutputEncoding = Encoding.UTF8;
            using (Process p = Process.Start(si))
            {
                StringBuilder errors = new StringBuilder();
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) errors.AppendLine(e.Data); };
                p.BeginErrorReadLine();
                string output = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } err = "The recognizer took too long."; return null; }
                err = errors.ToString().Trim();
                return output;
            }
        }

        static OcrLine Finish(List<float[]> boxes, List<string> words)
        {
            if (words.Count == 0) return null;
            float l = float.MaxValue, t = float.MaxValue, r = float.MinValue, b = float.MinValue;
            foreach (float[] q in boxes) { l = Math.Min(l, q[0]); t = Math.Min(t, q[1]); r = Math.Max(r, q[0] + q[2]); b = Math.Max(b, q[1] + q[3]); }
            OcrLine line = new OcrLine();
            line.Text = string.Join(" ", words.ToArray());
            line.X = l; line.Y = t; line.W = r - l; line.H = b - t;
            return line;
        }

        static List<OcrLine> WindowsOcr(string image, out string error)
        {
            error = "";
            string script = Path.Combine(Path.GetTempPath(), "litepdf_ocr.ps1");
            try
            {
                File.WriteAllText(script, WindowsScript, new UTF8Encoding(true));
                string ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
                if (!File.Exists(ps)) ps = "powershell.exe";
                string err;
                string output = Run(ps, "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + script + "\" \"" + image + "\"", out err, 180000);
                if (output == null || output.IndexOf("DONE", StringComparison.Ordinal) < 0) { error = err.Length > 0 ? err : "Windows OCR gave no result."; return null; }
                List<OcrLine> lines = new List<OcrLine>();
                List<float[]> boxes = new List<float[]>(); List<string> words = new List<string>();
                foreach (string raw in output.Split('\n'))
                {
                    string s = raw.TrimEnd('\r');
                    if (s == "L") { OcrLine ln = Finish(boxes, words); if (ln != null) lines.Add(ln); boxes.Clear(); words.Clear(); continue; }
                    string[] f = s.Split('\t');
                    if (f.Length < 6 || f[0] != "W") continue;
                    float x, y, w, h;
                    if (!float.TryParse(f[1], NumberStyles.Float, CultureInfo.InvariantCulture, out x) || !float.TryParse(f[2], NumberStyles.Float, CultureInfo.InvariantCulture, out y)
                        || !float.TryParse(f[3], NumberStyles.Float, CultureInfo.InvariantCulture, out w) || !float.TryParse(f[4], NumberStyles.Float, CultureInfo.InvariantCulture, out h)) continue;
                    boxes.Add(new float[] { x, y, w, h }); words.Add(f[5]);
                }
                return lines;
            }
            catch (Exception ex) { error = ex.Message; return null; }
        }

        public static string FindTesseract()
        {
            List<string> places = new List<string>();
            string exe = IsWindows ? "tesseract.exe" : "tesseract";
            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
                if (dir.Trim().Length > 0) places.Add(Path.Combine(dir.Trim(), exe));
            if (IsWindows)
            {
                foreach (string v in new string[] { "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432" })
                {
                    string root = Environment.GetEnvironmentVariable(v);
                    if (!string.IsNullOrEmpty(root)) places.Add(Path.Combine(root, @"Tesseract-OCR\tesseract.exe"));
                }
                string local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
                if (!string.IsNullOrEmpty(local)) { places.Add(Path.Combine(local, @"Programs\Tesseract-OCR\tesseract.exe")); places.Add(Path.Combine(local, @"Tesseract-OCR\tesseract.exe")); }
            }
            foreach (string p in places) { try { if (File.Exists(p)) return p; } catch { } }
            return null;
        }

        static List<OcrLine> TesseractOcr(string exe, string image, out string error)
        {
            error = "";
            try
            {
                string err;
                string output = Run(exe, "\"" + image + "\" stdout --psm 3 tsv", out err, 300000);
                if (output == null || output.IndexOf("level", StringComparison.Ordinal) < 0) { error = err.Length > 0 ? err : "Tesseract gave no result."; return null; }
                List<OcrLine> lines = new List<OcrLine>();
                List<float[]> boxes = new List<float[]>(); List<string> words = new List<string>();
                string key = null;
                foreach (string raw in output.Split('\n'))
                {
                    string[] f = raw.TrimEnd('\r').Split('\t');
                    if (f.Length < 12 || f[0] != "5") continue;
                    string text = f[11].Trim();
                    if (text.Length == 0) continue;
                    string k = f[2] + "/" + f[3] + "/" + f[4];
                    if (k != key) { OcrLine ln = Finish(boxes, words); if (ln != null) lines.Add(ln); boxes.Clear(); words.Clear(); key = k; }
                    float x, y, w, h;
                    if (!float.TryParse(f[6], NumberStyles.Float, CultureInfo.InvariantCulture, out x) || !float.TryParse(f[7], NumberStyles.Float, CultureInfo.InvariantCulture, out y)
                        || !float.TryParse(f[8], NumberStyles.Float, CultureInfo.InvariantCulture, out w) || !float.TryParse(f[9], NumberStyles.Float, CultureInfo.InvariantCulture, out h)) continue;
                    boxes.Add(new float[] { x, y, w, h }); words.Add(text);
                }
                OcrLine tail = Finish(boxes, words);
                if (tail != null) lines.Add(tail);
                return lines;
            }
            catch (Exception ex) { error = ex.Message; return null; }
        }

        /// <summary>Returns recognized lines, or null with an explanation when no engine could run.</summary>
        public static List<OcrLine> Recognize(string image, out string engine, out string error)
        {
            engine = ""; error = "";
            string winError = "";
            if (IsWindows && Environment.GetEnvironmentVariable("LITEPDF_OCR") != "tesseract")
            {
                List<OcrLine> r = WindowsOcr(image, out winError);
                if (r != null) { engine = "Windows OCR"; return r; }
            }
            string tess = FindTesseract();
            if (tess != null)
            {
                string tessError;
                List<OcrLine> r = TesseractOcr(tess, image, out tessError);
                if (r != null) { engine = "Tesseract"; return r; }
                error = "Tesseract failed: " + tessError;
                return null;
            }
            error = (winError.Length > 0 ? "Windows OCR failed: " + winError + "\n\n" : "")
                + "Tesseract is not installed. It can be added with:\n\nwinget install UB-Mannheim.TesseractOCR";
            return null;
        }
    }

    public sealed partial class PdfDoc
    {
        /// <summary>Font family used when scanned text is retyped.</summary>
        public string ScanFamily = "Arial";

        /// <summary>True when the page has visible text of its own, so it is not a bare scan.</summary>
        public bool HasVisibleText(int page)
        {
            foreach (PdfRun r in Runs(page)) if (r.Kind == Native.OBJ_TEXT && !r.Hidden) return true;
            return false;
        }

        /// <summary>Recognizes the text on a page and lays it over the page as an invisible, searchable layer. Returns the line count.</summary>
        public int OcrPage(int page, out string engine)
        {
            float k = 300f / 72f;
            float longest = Math.Max(Sizes[page].Width, Sizes[page].Height) * k;
            if (longest > 4200) k *= 4200 / longest;
            int w = Math.Max(1, (int)(Sizes[page].Width * k)), h = Math.Max(1, (int)(Sizes[page].Height * k));
            string png = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "litepdf_ocr_" + Guid.NewGuid().ToString("N") + ".png");
            List<OcrLine> lines;
            try
            {
                using (Bitmap bmp = Render(page, w, h, new Rectangle(0, 0, w, h), false)) bmp.Save(png, ImageFormat.Png);
                string error;
                lines = OcrEngine.Recognize(png, out engine, out error);
                if (lines == null) throw new Exception(error);
            }
            finally { try { File.Delete(png); } catch { } }

            PushUndo();
            IntPtr pg = Page(page);
            // A fresh pass replaces any earlier invisible layer.
            List<IntPtr> old = new List<IntPtr>();
            foreach (PdfRun r in Runs(page)) if (r.Kind == Native.OBJ_TEXT && r.Hidden) old.AddRange(r.Objs);
            DropTextPage(page);
            foreach (IntPtr o in old) if (Native.FPDFPage_RemoveObject(pg, o) != 0) Native.FPDFPageObj_Destroy(o);

            string fontPath = FontFinder.ForFamily(ScanFamily, false, false);
            int added = 0;
            foreach (OcrLine ln in lines)
            {
                string text = ln.Text.Trim();
                if (text.Length == 0 || ln.W < 2 || ln.H < 2) continue;
                PointF bl = DeviceToPage(page, w, h, (int)ln.X, (int)(ln.Y + ln.H));
                PointF br = DeviceToPage(page, w, h, (int)(ln.X + ln.W), (int)(ln.Y + ln.H));
                float len = (float)Math.Sqrt((br.X - bl.X) * (br.X - bl.X) + (br.Y - bl.Y) * (br.Y - bl.Y));
                if (len < 1) continue;
                float ux = (br.X - bl.X) / len, uy = (br.Y - bl.Y) / len;
                IntPtr o = NewTextObject(fontPath, "Helvetica", 10, text);
                if (o == IntPtr.Zero) continue;
                Native.FPDFPage_InsertObject(pg, o);
                float l, b, r, t;
                if (Native.FPDFPageObj_GetBounds(o, out l, out b, out r, out t) == 0 || r - l < 0.01f)
                {
                    if (Native.FPDFPage_RemoveObject(pg, o) != 0) Native.FPDFPageObj_Destroy(o);
                    continue;
                }
                // Stretch the invisible text so its box matches the recognized line in both directions.
                PointF tl = DeviceToPage(page, w, h, (int)ln.X, (int)ln.Y);
                float tall = (float)Math.Sqrt((tl.X - bl.X) * (tl.X - bl.X) + (tl.Y - bl.Y) * (tl.Y - bl.Y));
                float s = len / (r - l);
                float sy = (t - b > 0.01f && tall > 0.5f) ? tall / (t - b) : s;
                FS_MATRIX m = new FS_MATRIX();
                m.a = ux * s; m.b = uy * s; m.c = -uy * sy; m.d = ux * sy;
                m.e = bl.X - (m.a * l + m.c * b); m.f = bl.Y - (m.b * l + m.d * b);
                Native.FPDFPageObj_SetMatrix(o, ref m);
                Native.FPDFTextObj_SetTextRenderMode(o, 3);
                added++;
            }
            Touch(page);
            return added;
        }

        // Finds the paper color and the ink color around a run by looking at the rendered page.
        void SampleColors(PdfRun run, out Color paper, out Color ink)
        {
            paper = Color.White; ink = Color.Black;
            int page = run.Page;
            int fw = Math.Max(1, (int)(Sizes[page].Width * 2)), fh = Math.Max(1, (int)(Sizes[page].Height * 2));
            float pad = 0.2f * (run.T - run.B);
            Rectangle rc = RectToDevice(page, fw, fh, run.L - pad, run.B - pad, run.R + pad, run.T + pad);
            rc.Intersect(new Rectangle(0, 0, fw, fh));
            if (rc.Width < 2 || rc.Height < 2) return;
            byte[] px;
            using (Bitmap bmp = Render(page, fw, fh, rc, false))
            {
                BitmapData bd = bmp.LockBits(new Rectangle(0, 0, rc.Width, rc.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                px = new byte[bd.Stride * rc.Height];
                Marshal.Copy(bd.Scan0, px, 0, px.Length);
                int stride = bd.Stride;
                bmp.UnlockBits(bd);
                int[] count = new int[4096];
                for (int y = 0; y < rc.Height; y++)
                    for (int x = 0; x < rc.Width; x++)
                    {
                        int i = y * stride + x * 4;
                        count[(px[i + 2] >> 4) << 8 | (px[i + 1] >> 4) << 4 | (px[i] >> 4)]++;
                    }
                int top = 0;
                for (int i = 1; i < 4096; i++) if (count[i] > count[top]) top = i;
                long sr = 0, sg = 0, sb = 0, n = 0;
                for (int y = 0; y < rc.Height; y++)
                    for (int x = 0; x < rc.Width; x++)
                    {
                        int i = y * stride + x * 4;
                        if (((px[i + 2] >> 4) << 8 | (px[i + 1] >> 4) << 4 | (px[i] >> 4)) != top) continue;
                        sr += px[i + 2]; sg += px[i + 1]; sb += px[i]; n++;
                    }
                if (n == 0) return;
                paper = Color.FromArgb((int)(sr / n), (int)(sg / n), (int)(sb / n));
                int pl = (paper.R * 30 + paper.G * 59 + paper.B * 11) / 100;
                int maxDiff = 0;
                for (int y = 0; y < rc.Height; y++)
                    for (int x = 0; x < rc.Width; x++)
                    {
                        int i = y * stride + x * 4;
                        int d = Math.Abs((px[i + 2] * 30 + px[i + 1] * 59 + px[i] * 11) / 100 - pl);
                        if (d > maxDiff) maxDiff = d;
                    }
                if (maxDiff < 40) { ink = pl > 128 ? Color.Black : Color.White; return; }
                sr = sg = sb = n = 0;
                for (int y = 0; y < rc.Height; y++)
                    for (int x = 0; x < rc.Width; x++)
                    {
                        int i = y * stride + x * 4;
                        int d = Math.Abs((px[i + 2] * 30 + px[i + 1] * 59 + px[i] * 11) / 100 - pl);
                        if (d < maxDiff * 0.7) continue;
                        sr += px[i + 2]; sg += px[i + 1]; sb += px[i]; n++;
                    }
                if (n > 0) ink = Color.FromArgb((int)(sr / n), (int)(sg / n), (int)(sb / n));
            }
        }

        // A scanned line cannot be changed in place: paint over it in the paper color and type the new text on top.
        IntPtr RetypeScanned(PdfRun run, string text, out string note)
        {
            note = "";
            if (!run.Horizontal) throw new InvalidOperationException("Rotated scanned text cannot be retyped yet.");
            text = text.Trim();
            Color paper, ink;
            SampleColors(run, out paper, out ink);
            PushUndo();
            IntPtr pg = Page(run.Page);
            DropTextPage(run.Page);
            float hgt = run.T - run.B, px = 0.12f * hgt, py = 0.18f * hgt;
            IntPtr cover = Native.FPDFPageObj_CreateNewRect(run.L - px, run.B - py, (run.R - run.L) + 2 * px, hgt + 2 * py);
            if (cover != IntPtr.Zero)
            {
                Native.FPDFPageObj_SetFillColor(cover, paper.R, paper.G, paper.B, 255);
                Native.FPDFPath_SetDrawMode(cover, 1, 0);
                Native.FPDFPage_InsertObject(pg, cover);
            }
            IntPtr result = IntPtr.Zero;
            string fontPath = FontFinder.ForFamily(ScanFamily, false, false);
            if (text.Length > 0)
            {
                // Size the font so the old wording would fill the old line exactly, then set the new wording at that size.
                IntPtr o = NewTextObject(fontPath, "Helvetica", 10, run.Text.Trim().Length > 0 ? run.Text.Trim() : text);
                if (o != IntPtr.Zero)
                {
                    Native.FPDFPage_InsertObject(pg, o);
                    float l, b, r, t;
                    float s = hgt / 10f, ox = 0, oy = 0;
                    if (Native.FPDFPageObj_GetBounds(o, out l, out b, out r, out t) != 0 && r - l > 0.01f)
                    {
                        // Match the height of the scanned letters, but never run much wider than the old line.
                        float sw = (run.R - run.L) / (r - l);
                        float sh = t - b > 0.01f ? hgt / (t - b) : sw;
                        s = Math.Min(sh, sw * 1.2f); ox = l; oy = b;
                    }
                    Native.FPDFText_SetText(o, text);
                    FS_MATRIX m = new FS_MATRIX();
                    m.a = s; m.d = s; m.e = run.L - ox * s; m.f = run.B - oy * s;
                    Native.FPDFPageObj_SetMatrix(o, ref m);
                    Native.FPDFPageObj_SetFillColor(o, ink.R, ink.G, ink.B, 255);
                    result = o;
                }
            }
            foreach (IntPtr o in run.Objs) if (Native.FPDFPage_RemoveObject(pg, o) != 0) Native.FPDFPageObj_Destroy(o);
            Touch(run.Page);
            note = text.Length > 0
                ? "Scanned line covered and retyped in " + (fontPath != null ? System.IO.Path.GetFileNameWithoutExtension(fontPath) : "Helvetica") + ". Pick another font in the toolbar before editing if it does not match."
                : "Scanned line covered.";
            return result;
        }
    }
}
