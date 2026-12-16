// Pixquill - a small screenshot tool: Ctrl+Shift+X -> drag an area / click a window -> editor.
// Build: D:\Apps\Pixquill\Build.ps1 (uses the .NET Framework csc.exe that ships with Windows, C# 5).
// Commands:  Pixquill.exe              start in the tray (second copy does nothing)
//            Pixquill.exe capture      start a capture (in the running copy if there is one)
//            Pixquill.exe edit <file>  open an image in the editor   (Pixquill.exe <file> works too)
//            Pixquill.exe quit         close the running copy
//            Pixquill.exe selftest <dir>   render test pictures into <dir> without showing anything
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("Pixquill")]
[assembly: System.Reflection.AssemblyProduct("Pixquill")]
[assembly: System.Reflection.AssemblyCompany("Pierce Productions")]
[assembly: System.Reflection.AssemblyCopyright("Copyright (c) 2026 Pierce Productions. MIT licence.")]
[assembly: System.Reflection.AssemblyVersion("0.9.3.0")]
[assembly: System.Reflection.AssemblyFileVersion("0.9.3.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("0.9.3 Beta")]

namespace Pixquill
{
    static class Native
    {
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);
        [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int pid);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        public delegate bool EnumWindowsProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr l);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] public static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int v, int size);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);
        [DllImport("user32.dll")] public static extern bool SetWindowDisplayAffinity(IntPtr h, uint aff);
        [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] public static extern void mouse_event(uint flags, int dx, int dy, int data, UIntPtr extra);
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] public static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    }

    // ------------------------------------------------------------------ shared helpers
    static class App
    {
        // Grid lines every 50 pixels of the picture, stronger every 100, starting at area's corner. Only
        // drawn on screen, never into a capture. zoom = the scale already set on g.
        public static void DrawGrid(Graphics g, Rectangle area, Rectangle part, float zoom)
        {
            const int step = 50;
            var old = g.SmoothingMode; g.SmoothingMode = SmoothingMode.None;
            using (var thin = new Pen(Color.FromArgb(90, 90, 150, 210), 1f / zoom))
            using (var strong = new Pen(Color.FromArgb(170, 60, 140, 220), 1f / zoom))
            {
                for (int pass = 0; pass < 2; pass++)
                {
                    var pen = pass == 0 ? thin : strong;
                    if (pass == 0 && step * zoom < 8) continue;   // zoomed far out: only the 100s
                    for (int x = area.X + step; x < area.Right; x += step)
                        if (((x - area.X) % 100 == 0) == (pass == 1) && x >= part.X - 1 && x <= part.Right) g.DrawLine(pen, x, part.Y, x, part.Bottom);
                    for (int y = area.Y + step; y < area.Bottom; y += step)
                        if (((y - area.Y) % 100 == 0) == (pass == 1) && y >= part.Y - 1 && y <= part.Bottom) g.DrawLine(pen, part.X, y, part.Right, y);
                }
            }
            g.SmoothingMode = old;
        }

        public const string VersionLabel = "0.9.3 Beta";   // shown to people; AssemblyVersion is 0.9.3.0
        public static string SaveRoot { get { return Settings.Current.SaveFolder; } }
        public static string AppDir = Path.GetDirectoryName(Application.ExecutablePath);
        public static string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pixquill");
        public static Color Accent = Color.FromArgb(0, 168, 255);
        public static Icon AppIcon, TrayIcon;
        public static bool FirstRun;
        public static float Scale = 1f;

        public static void Init()
        {
            try { Directory.CreateDirectory(DataDir); } catch { }
            FirstRun = !File.Exists(Path.Combine(DataDir, "settings.json"));
            Settings.Load();
            try { using (var g = Graphics.FromHwnd(IntPtr.Zero)) Scale = Math.Max(1f, g.DpiX / 96f); } catch { }
            try
            {
                using (var s = typeof(App).Assembly.GetManifestResourceStream("Pixquill.ico"))
                    if (s != null)
                    {
                        AppIcon = new Icon(s);   // all sizes; Windows picks the one it needs
                        TrayIcon = new Icon(AppIcon, SystemInformation.SmallIconSize);
                    }
            }
            catch (Exception ex) { Log("icon: " + ex.Message); }
            if (AppIcon == null) try { AppIcon = Icon.FromHandle(Logo(32).GetHicon()); } catch { }
            if (TrayIcon == null) TrayIcon = AppIcon;
        }

        // ---- pictures built into the exe (Art\app\*.png, cut from the Gemini art by Tools\Cut-Art.ps1)
        static Dictionary<string, Bitmap> art = new Dictionary<string, Bitmap>();
        public static Bitmap Art(string name)
        {
            Bitmap b;
            lock (art)
            {
                if (art.TryGetValue(name, out b)) return b;
                try
                {
                    using (var s = typeof(App).Assembly.GetManifestResourceStream("Pixquill.art." + name + ".png"))
                        if (s != null) using (var tmp = new Bitmap(s)) b = new Bitmap(tmp);
                }
                catch { b = null; }
                art[name] = b;
                return b;
            }
        }

        // An art icon shrunk to px logical pixels (times the screen scale); null when it isn't built in.
        static Dictionary<string, Bitmap> icons = new Dictionary<string, Bitmap>();
        public static Bitmap Icon16(string name, int px)
        {
            string key = name + "@" + px;
            Bitmap b;
            lock (icons)
            {
                if (icons.TryGetValue(key, out b)) return b == null ? null : new Bitmap(b);   // a copy: menus may dispose theirs
                var src = Art(name);
                if (src != null)
                {
                    int s = (int)Math.Round(px * Scale);
                    b = new Bitmap(s, s, PixelFormat.Format32bppArgb);
                    using (var g = Graphics.FromImage(b))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawImage(src, 0, 0, s, s);
                    }
                }
                icons[key] = b;
                return b == null ? null : new Bitmap(b);
            }
        }

        // Turn on the picture column of a dark menu and give named items their art icon.
        public static void MenuIcons(ToolStripDropDown m, params string[] textAndIcon)
        {
            bool any = false;
            for (int i = 0; i + 1 < textAndIcon.Length; i += 2)
                foreach (ToolStripItem it in m.Items)
                    if (it.Text != null && it.Text.StartsWith(textAndIcon[i], StringComparison.Ordinal))
                    {
                        Bitmap b = null;
                        foreach (var n in textAndIcon[i + 1].Split('|')) if ((b = Icon16(n, 16)) != null) break;   // first one that's built in
                        if (b != null) { it.Image = b; it.ImageScaling = ToolStripItemImageScaling.None; any = true; }
                        break;
                    }
            if (any)
            {
                var dd = m as ToolStripDropDownMenu;
                if (dd != null) dd.ShowImageMargin = true;
                m.ImageScalingSize = new Size((int)Math.Round(16 * Scale), (int)Math.Round(16 * Scale));
            }
        }

        public static void Log(string s)
        {
            try { File.AppendAllText(Path.Combine(AppDir, "pixquill.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + s + Environment.NewLine); } catch { }
        }

        public static string NewPath()
        {
            DateTime n = DateTime.Now;
            string dir = Path.Combine(SaveRoot, n.ToString("yyyy-MM"));
            Directory.CreateDirectory(dir);
            string name = "Pixquill " + n.ToString("yyyy-MM-dd HH.mm.ss");
            string ext = Settings.Current.Format == "jpg" ? ".jpg" : ".png";
            string p = Path.Combine(dir, name + ext);
            int i = 2;
            while (File.Exists(p)) { p = Path.Combine(dir, name + " (" + i + ")" + ext); i++; }
            return p;
        }

        public static void Save(Bitmap b, string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".jpg" || ext == ".jpeg")
            {
                using (var flat = new Bitmap(b.Width, b.Height, PixelFormat.Format24bppRgb))
                {
                    using (var g = Graphics.FromImage(flat)) { g.Clear(Color.White); g.DrawImage(b, 0, 0, b.Width, b.Height); }
                    var enc = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
                    var ps = new EncoderParameters(1);
                    ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 92L);
                    flat.Save(path, enc, ps);
                }
            }
            else b.Save(path, ImageFormat.Png);
        }

        // Load into memory so the file isn't locked (we may write over it later).
        public static Bitmap Load(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var img = Image.FromStream(fs))
            {
                var b = new Bitmap(img.Width, img.Height, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(b)) g.DrawImage(img, 0, 0, img.Width, img.Height);
                return b;
            }
        }

        // Put several pictures into one, side by side (tops lined up) or one under another, on white with even gaps.
        public static Bitmap Combine(List<string> paths, bool across)
        {
            var pics = new List<Bitmap>();
            try
            {
                foreach (var p in paths) pics.Add(Load(p));
                int gap = 16;
                int w = across ? pics.Sum(b => b.Width) + gap * (pics.Count + 1) : pics.Max(b => b.Width) + gap * 2;
                int h = across ? pics.Max(b => b.Height) + gap * 2 : pics.Sum(b => b.Height) + gap * (pics.Count + 1);
                var o = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(o))
                {
                    g.Clear(Color.White);
                    int x = gap, y = gap;
                    foreach (var b in pics)
                    {
                        g.DrawImage(b, x, y, b.Width, b.Height);
                        using (var pen = new Pen(Color.FromArgb(40, 0, 0, 0))) g.DrawRectangle(pen, x - 1, y - 1, b.Width + 1, b.Height + 1);
                        if (across) x += b.Width + gap; else y += b.Height + gap;
                    }
                }
                return o;
            }
            finally { foreach (var b in pics) b.Dispose(); }
        }

        public static bool CopyImage(Bitmap b)
        {
            try
            {
                var data = new DataObject();
                var opaque = new Bitmap(b.Width, b.Height, PixelFormat.Format24bppRgb);
                using (var g = Graphics.FromImage(opaque)) { g.Clear(Color.White); g.DrawImage(b, 0, 0, b.Width, b.Height); }
                data.SetData(DataFormats.Bitmap, true, opaque);
                var ms = new MemoryStream();
                b.Save(ms, ImageFormat.Png);
                data.SetData("PNG", false, ms);
                for (int i = 0; i < 6; i++)
                {
                    try { Clipboard.SetDataObject(data, true); return true; }
                    catch (ExternalException) { Thread.Sleep(80); }
                }
            }
            catch (Exception ex) { Log("clipboard: " + ex.Message); }
            return false;
        }

        public static bool CopyText(string t)
        {
            if (string.IsNullOrEmpty(t)) return false;
            for (int i = 0; i < 6; i++)
            {
                try { Clipboard.SetText(t); return true; }
                catch (ExternalException) { Thread.Sleep(80); }
            }
            return false;
        }

        // OCR a picture, copy the text, show it. Used by the editor and by text-capture mode.
        public static async void ReadText(Bitmap b, Rectangle near, bool disposeAfter, Action<string> status)
        {
            try
            {
                string text = await Ocr.Read(b);
                CopyText(text);
                if (status != null) status(string.IsNullOrWhiteSpace(text) ? "No text found" : "Text copied to clipboard");
                new TextForm(text, near).Show();
            }
            catch (Exception ex)
            {
                Log("ocr: " + ex);
                if (status != null) status("Couldn't read text");
                MessageBox.Show("Couldn't read text from the picture.\n\n" + ex.Message, "Pixquill");
            }
            finally { if (disposeAfter) b.Dispose(); }
        }

        public static Bitmap GrabVirtual(out Rectangle virt)
        {
            virt = SystemInformation.VirtualScreen;
            var bmp = new Bitmap(virt.Width, virt.Height, PixelFormat.Format32bppPArgb);
            IntPtr screen = Native.GetDC(IntPtr.Zero);
            try
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    IntPtr hdc = g.GetHdc();
                    // SRCCOPY | CAPTUREBLT so layered (see-through) windows like the launcher bar are included
                    Native.BitBlt(hdc, 0, 0, virt.Width, virt.Height, screen, virt.Left, virt.Top, 0x00CC0020 | 0x40000000);
                    g.ReleaseHdc(hdc);
                }
            }
            finally { Native.ReleaseDC(IntPtr.Zero, screen); }
            return bmp;
        }

        // Top-level windows, front to back, in screen coordinates.
        public static List<Rectangle> VisibleWindows(Rectangle virt)
        {
            var list = new List<Rectangle>();
            var sb = new StringBuilder(256);
            Native.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                try
                {
                    if (!Native.IsWindowVisible(h) || Native.IsIconic(h)) return true;
                    int ex = Native.GetWindowLong(h, -20);
                    if ((ex & 0x20) != 0) return true;                       // click-through overlays
                    int cloaked;
                    if (Native.DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
                    sb.Length = 0; Native.GetClassName(h, sb, 256);
                    string cls = sb.ToString();
                    if (cls == "Progman" || cls == "WorkerW") return true;
                    if (Native.GetWindowTextLength(h) == 0 && cls != "#32768" && cls != "Shell_TrayWnd") return true;
                    Native.RECT r;
                    if (Native.DwmGetWindowAttribute(h, 9, out r, 16) != 0) Native.GetWindowRect(h, out r);
                    var rc = Rectangle.FromLTRB(r.L, r.T, r.R, r.B);
                    rc.Intersect(virt);
                    if (rc.Width >= 8 && rc.Height >= 8) list.Add(rc);
                }
                catch { }
                return true;
            }, IntPtr.Zero);
            return list;
        }

        public static void ShowInFolder(string path)
        {
            try
            {
                if (path != null && File.Exists(path)) Process.Start("explorer.exe", "/select,\"" + path + "\"");
                else { Directory.CreateDirectory(SaveRoot); Process.Start("explorer.exe", "\"" + SaveRoot + "\""); }
            }
            catch (Exception ex) { Log("folder: " + ex.Message); }
        }

        public static GraphicsPath RoundRect(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // Blue rounded tile with white capture corners.
        public static Bitmap Logo(int size)
        {
            var b = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            var pic = Art(size <= 24 ? "tray-24" : "logo-256");
            if (pic != null)
            {
                using (var g = Graphics.FromImage(b)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.DrawImage(pic, 0, 0, size, size); }
                return b;
            }
            using (var g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float s = size / 32f;
                using (var path = RoundRect(new RectangleF(1 * s, 1 * s, 30 * s, 30 * s), 7 * s))
                using (var br = new LinearGradientBrush(new PointF(0, 0), new PointF(size, size), Color.FromArgb(0, 150, 255), Color.FromArgb(0, 96, 200)))
                    g.FillPath(br, path);
                using (var p = new Pen(Color.White, 3f * s))
                {
                    p.StartCap = LineCap.Round; p.EndCap = LineCap.Round; p.LineJoin = LineJoin.Round;
                    float a = 8 * s, z = 24 * s, l = 6 * s;
                    g.DrawLines(p, new[] { new PointF(a, a + l), new PointF(a, a), new PointF(a + l, a) });
                    g.DrawLines(p, new[] { new PointF(z - l, a), new PointF(z, a), new PointF(z, a + l) });
                    g.DrawLines(p, new[] { new PointF(z, z - l), new PointF(z, z), new PointF(z - l, z) });
                    g.DrawLines(p, new[] { new PointF(a + l, z), new PointF(a, z), new PointF(a, z - l) });
                }
                using (var br = new SolidBrush(Color.FromArgb(255, 214, 0)))
                    g.FillEllipse(br, 13.5f * s, 13.5f * s, 5 * s, 5 * s);
            }
            return b;
        }

        public static void SaveIco(Bitmap b, string path)
        {
            using (var ms = new MemoryStream())
            {
                b.Save(ms, ImageFormat.Png);
                byte[] png = ms.ToArray();
                using (var w = new BinaryWriter(File.Create(path)))
                {
                    w.Write((short)0); w.Write((short)1); w.Write((short)1);
                    w.Write((byte)(b.Width >= 256 ? 0 : b.Width)); w.Write((byte)(b.Height >= 256 ? 0 : b.Height));
                    w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
                    w.Write(png.Length); w.Write(22); w.Write(png);
                }
            }
        }
    }

    // ------------------------------------------------------------------ text recognition (Windows' built-in OCR)
    static class Ocr
    {
        public static async System.Threading.Tasks.Task<string> Read(Bitmap b)
        {
            var r = await Run(b);
            return string.Join(Environment.NewLine, r.Key.Lines.Select(l => l.Text));
        }

        // Where each line of text is, in picture pixels.
        public static async System.Threading.Tasks.Task<List<RectangleF>> LineBoxes(Bitmap b)
        {
            var r = await Run(b);
            float s = r.Value;
            var list = new List<RectangleF>();
            foreach (var line in r.Key.Lines)
            {
                RectangleF box = RectangleF.Empty;
                foreach (var w in line.Words)
                {
                    var wr = new RectangleF((float)(w.BoundingRect.X / s), (float)(w.BoundingRect.Y / s), (float)(w.BoundingRect.Width / s), (float)(w.BoundingRect.Height / s));
                    box = box.IsEmpty ? wr : RectangleF.Union(box, wr);
                }
                if (!box.IsEmpty) list.Add(box);
            }
            return list;
        }

        // Every line as its words, each with where it is (picture pixels).
        public static async System.Threading.Tasks.Task<List<List<KeyValuePair<string, RectangleF>>>> Words(Bitmap b)
        {
            var r = await Run(b);
            float s = r.Value;
            var lines = new List<List<KeyValuePair<string, RectangleF>>>();
            foreach (var line in r.Key.Lines)
                lines.Add(line.Words.Select(w => new KeyValuePair<string, RectangleF>(w.Text,
                    new RectangleF((float)(w.BoundingRect.X / s), (float)(w.BoundingRect.Y / s), (float)(w.BoundingRect.Width / s), (float)(w.BoundingRect.Height / s)))).ToList());
            return lines;
        }

        static async System.Threading.Tasks.Task<KeyValuePair<global::Windows.Media.Ocr.OcrResult, float>> Run(Bitmap b)
        {
            var engine = global::Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages();
            if (engine == null) throw new InvalidOperationException("Windows has no text-recognition language installed.");
            int max = (int)global::Windows.Media.Ocr.OcrEngine.MaxImageDimension;
            // small text reads much better enlarged
            float s = (b.Width < 1600 && b.Height < 1600) ? 2f : 1f;
            s = Math.Min(s, Math.Min((float)max / b.Width, (float)max / b.Height));
            byte[] png;
            using (var src = new Bitmap(Math.Max(1, (int)(b.Width * s)), Math.Max(1, (int)(b.Height * s)), PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(src))
                {
                    g.Clear(Color.White);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(b, 0, 0, src.Width, src.Height);
                }
                using (var ms = new MemoryStream()) { src.Save(ms, ImageFormat.Png); png = ms.ToArray(); }
            }
            var stream = new global::Windows.Storage.Streams.InMemoryRandomAccessStream();
            var w = new global::Windows.Storage.Streams.DataWriter(stream);
            w.WriteBytes(png);
            await Wait<uint>(w.StoreAsync());
            await Wait(w.FlushAsync());
            w.DetachStream();
            stream.Seek(0);
            var dec = await Wait(global::Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream));
            var sbmp = await Wait(dec.GetSoftwareBitmapAsync(global::Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, global::Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied));
            var result = await Wait(engine.RecognizeAsync(sbmp));
            return new KeyValuePair<global::Windows.Media.Ocr.OcrResult, float>(result, s);
        }

        // Our own bridge from WinRT async calls to Task (the framework's GetAwaiter helper
        // doesn't line up with the split .winmd files this builds against).
        static System.Threading.Tasks.Task<T> Wait<T>(global::Windows.Foundation.IAsyncOperation<T> op)
        {
            var tcs = new System.Threading.Tasks.TaskCompletionSource<T>();
            op.Completed = (o, status) =>
            {
                if (status == global::Windows.Foundation.AsyncStatus.Completed) tcs.TrySetResult(o.GetResults());
                else if (status == global::Windows.Foundation.AsyncStatus.Error) tcs.TrySetException(o.ErrorCode);
                else tcs.TrySetCanceled();
            };
            return tcs.Task;
        }
    }

    // Shows recognised text; it's already on the clipboard, the box lets you check or trim it.
    class TextForm : Form
    {
        TextBox box; Label note;
        public TextForm(string text, Rectangle near)
        {
            Text = "Pixquill – copied text"; Icon = App.AppIcon;
            BackColor = Color.FromArgb(24, 24, 27); ForeColor = Color.FromArgb(230, 230, 235);
            Font = new Font("Segoe UI", 10f); KeyPreview = true;
            StartPosition = FormStartPosition.Manual;
            MinimumSize = new Size(360, 220);
            box = new TextBox
            {
                Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
                BackColor = Color.FromArgb(36, 36, 40), ForeColor = Color.FromArgb(235, 235, 240), Font = new Font("Segoe UI", 11f),
                Text = text
            };
            var pad = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 12, 12, 6), BackColor = BackColor };
            pad.Controls.Add(box);
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(12, 6, 12, 10), BackColor = BackColor };
            note = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.FromArgb(120, 200, 140) };
            int lines = string.IsNullOrWhiteSpace(text) ? 0 : text.Split('\n').Length;
            note.Text = lines == 0 ? "No text found in that area." : "Copied " + lines + (lines == 1 ? " line" : " lines") + " to the clipboard. Edit below and press Copy again if needed.";
            if (lines == 0) note.ForeColor = Color.FromArgb(240, 170, 90);
            var copy = MakeButton("Copy", delegate { CopyBox(); });
            var close = MakeButton("Close", delegate { Close(); });
            bottom.Controls.Add(note); bottom.Controls.Add(copy); bottom.Controls.Add(close);
            Controls.Add(pad); Controls.Add(bottom);

            var wa = Screen.FromRectangle(near).WorkingArea;
            var sz = TextRenderer.MeasureText(text.Length > 0 ? text : "M", box.Font);
            int w = Math.Max(460, Math.Min(900, sz.Width + 80)), h = Math.Max(240, Math.Min(640, sz.Height + 120));
            int x = near.X + (near.Width - w) / 2, y = near.Y + (near.Height - h) / 2;
            x = Math.Max(wa.X, Math.Min(wa.Right - w, x)); y = Math.Max(wa.Y, Math.Min(wa.Bottom - h, y));
            Bounds = new Rectangle(x, y, w, h);
        }

        Button MakeButton(string t, EventHandler click)
        {
            var b = new Button { Text = t, Dock = DockStyle.Right, Width = 88, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(58, 58, 66), ForeColor = Color.White };
            b.FlatAppearance.BorderColor = Color.FromArgb(80, 80, 88);
            b.Click += click;
            return b;
        }

        void CopyBox()
        {
            string t = box.SelectionLength > 0 ? box.SelectedText : box.Text;
            if (App.CopyText(t)) { note.Text = "Copied" + (box.SelectionLength > 0 ? " the selected text" : "") + "."; note.ForeColor = Color.FromArgb(120, 200, 140); }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int on = 1;
            try { Native.DwmSetWindowAttribute(Handle, 20, ref on, 4); } catch { }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            TopMost = true; Activate(); TopMost = false;
            box.SelectionStart = 0; box.SelectionLength = 0; box.Focus();
        }

        protected override bool ProcessCmdKey(ref Message m, Keys k)
        {
            if (k == Keys.Escape) { Close(); return true; }
            return base.ProcessCmdKey(ref m, k);
        }
    }

    // ------------------------------------------------------------------ scrolling capture
    // Joins frames of the same screen area while it scrolls (either direction). Rows that stay put
    // at the top/bottom between frames (sticky headers, footers, browser bars) are kept once; the
    // moving middle is matched row-by-row against the previous frame to find how far it moved.
    class Stitcher
    {
        public enum Step { Moved, Same, Lost }
        public readonly int W, H, MaxHeight;
        public int LastShift, LastBand;
        List<int[]> rows = new List<int[]>();   // the joined picture so far, one array per row
        int validEnd, pos, lastHi;
        bool paired;
        int[] prev, last;
        ulong[] hp; bool[] up;

        public Stitcher(int w, int h)
        {
            W = w; H = h;
            MaxHeight = Math.Max(h, Math.Min(60000, 200000000 / Math.Max(1, w)));
        }

        public int Total { get { return paired ? validEnd + (H - lastHi) : H; } }

        void Hashes(int[] f, out ulong[] hs, out bool[] uni)
        {
            hs = new ulong[H]; uni = new bool[H];
            for (int y = 0; y < H; y++)
            {
                ulong h = 14695981039346656037UL;
                int o = y * W, p0 = f[o];
                bool u = true;
                for (int x = 0; x < W; x++)
                {
                    int v = f[o + x];
                    if (v != p0) u = false;
                    h = (h ^ (uint)v) * 1099511628211UL;
                }
                hs[y] = h; uni[y] = u;
            }
        }

        int[] Row(int[] f, int y) { var r = new int[W]; Array.Copy(f, y * W, r, 0, W); return r; }

        public void First(int[] f)
        {
            prev = last = f;
            Hashes(f, out hp, out up);
            for (int y = 0; y < H; y++) rows.Add(Row(f, y));
            validEnd = H; pos = 0;
        }

        public Step Add(int[] f)
        {
            ulong[] hn; bool[] un;
            Hashes(f, out hn, out un);
            int top = 0;
            while (top < H && hn[top] == hp[top]) top++;
            if (top == H) return Step.Same;
            int bot = 0;
            while (bot < H - top && hn[H - 1 - bot] == hp[H - 1 - bot]) bot++;
            int lo = top, hi = H - bot, band = hi - lo;

            // try shifts nearest-first in both directions; keep the best clean match
            int bestD = 0, bestScore = int.MinValue;
            for (int k = 1; k < 2 * (band - 8); k++)
            {
                int d = (k + 1) / 2 * (k % 2 == 1 ? 1 : -1);
                int iStart = Math.Max(lo, lo - d), iEnd = Math.Min(hi, hi - d);
                int overlap = iEnd - iStart;
                if (overlap < 8) continue;
                int match = 0, miss = 0, budget = overlap / 6 + 4;
                for (int i = iStart; i < iEnd; i++)
                {
                    if (hn[i] == hp[i + d]) { if (!un[i]) match++; }
                    else if (++miss > budget) break;
                }
                if (miss > budget || match < 8 || miss > (match + miss) / 8) continue;
                int score = match - 4 * miss;
                if (score > bestScore) { bestScore = score; bestD = d; }
            }
            if (bestD == 0) return Step.Lost;

            if (!paired)
            {
                // first real move tells us where the sticky footer starts: drop it from the picture
                if (hi < rows.Count) rows.RemoveRange(hi, rows.Count - hi);
                validEnd = rows.Count; paired = true;
            }
            pos += bestD;
            for (int i = lo; i < hi; i++)
            {
                int c = pos + i;
                if (c < validEnd) continue;            // already have it (or it's above where we started)
                if (c != rows.Count || rows.Count >= MaxHeight) break;
                rows.Add(Row(f, i));
            }
            validEnd = rows.Count;
            lastHi = hi;
            prev = last = f; hp = hn; up = un;
            LastShift = bestD; LastBand = band;
            return Step.Moved;
        }

        public bool Full { get { return rows.Count >= MaxHeight; } }

        public Bitmap Result()
        {
            int footer = paired ? H - lastHi : 0;
            int total = validEnd + footer;
            var b = new Bitmap(W, total, PixelFormat.Format32bppArgb);
            var data = b.LockBits(new Rectangle(0, 0, W, total), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < validEnd; y++)
                    Marshal.Copy(rows[y], 0, new IntPtr(data.Scan0.ToInt64() + (long)y * data.Stride), W);
                for (int y = 0; y < footer; y++)
                    Marshal.Copy(last, (lastHi + y) * W, new IntPtr(data.Scan0.ToInt64() + (long)(validEnd + y) * data.Stride), W);
            }
            finally { b.UnlockBits(data); }
            return b;
        }

        // Small picture of everything joined so far, fitted into pw x ph (nearest-pixel sampling).
        public Bitmap Preview(int pw, int ph)
        {
            int total = Math.Max(1, validEnd);
            float s = Math.Min((float)pw / W, (float)ph / total);
            int w = Math.Max(1, (int)(W * s)), h = Math.Max(1, (int)(total * s));
            var b = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            var data = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                var line = new int[w];
                for (int y = 0; y < h; y++)
                {
                    var src = rows[Math.Min(validEnd - 1, (int)(y / s))];
                    for (int x = 0; x < w; x++) line[x] = src[Math.Min(W - 1, (int)(x / s))];
                    Marshal.Copy(line, 0, new IntPtr(data.Scan0.ToInt64() + (long)y * data.Stride), w);
                }
            }
            finally { b.UnlockBits(data); }
            return b;
        }

        public static int[] Pixels(Bitmap b)
        {
            var data = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var px = new int[b.Width * b.Height];
            try
            {
                for (int y = 0; y < b.Height; y++)
                    Marshal.Copy(new IntPtr(data.Scan0.ToInt64() + (long)y * data.Stride), px, y * b.Width, b.Width);
            }
            finally { b.UnlockBits(data); }
            return px;
        }

        public static int[] Grab(Rectangle r)
        {
            using (var b = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppArgb))
            {
                IntPtr screen = Native.GetDC(IntPtr.Zero);
                try
                {
                    using (var g = Graphics.FromImage(b))
                    {
                        IntPtr hdc = g.GetHdc();
                        Native.BitBlt(hdc, 0, 0, r.Width, r.Height, screen, r.X, r.Y, 0x00CC0020);
                        g.ReleaseHdc(hdc);
                    }
                }
                finally { Native.ReleaseDC(IntPtr.Zero, screen); }
                return Pixels(b);
            }
        }

        public static bool Equal(int[] a, int[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
    }

    // Base for the little helper windows shown during a scrolling capture: never take focus,
    // stay on top, and are left out of screenshots.
    class FloatWindow : Form
    {
        protected bool ClickThrough;
        public FloatWindow()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
            StartPosition = FormStartPosition.Manual; BackColor = Color.FromArgb(28, 28, 32);
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x80 | 0x8;               // no-activate, tool window, topmost
                if (ClickThrough) cp.ExStyle |= 0x20 | 0x80000;      // transparent to the mouse, layered
                return cp;
            }
        }
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { Native.SetWindowDisplayAffinity(Handle, 0x11); } catch { }
        }
    }

    // Coloured outline just outside the area being captured.
    class AreaFrame : FloatWindow
    {
        public AreaFrame(Rectangle area, Color c)
        {
            ClickThrough = true;
            var r = area; r.Inflate(3, 3);
            Bounds = r;
            BackColor = c;
            var reg = new Region(new Rectangle(0, 0, r.Width, r.Height));
            reg.Exclude(new Rectangle(3, 3, area.Width, area.Height));
            Region = reg;
        }
    }

    // The bar under the area: message, Done, Cancel.
    class ScrollBarWindow : FloatWindow
    {
        Label text;
        public Action OnDone, OnCancel;
        public ScrollBarWindow(Rectangle area, bool manual)
        {
            Font = new Font("Segoe UI", 10f);
            Padding = new Padding(10, 6, 6, 6);
            text = new Label { Dock = DockStyle.Fill, ForeColor = Color.White, TextAlign = ContentAlignment.MiddleLeft };
            Controls.Add(text);
            var cancel = Btn("Cancel", Color.FromArgb(58, 58, 66));
            cancel.Click += delegate { if (OnCancel != null) OnCancel(); };
            Controls.Add(cancel);
            if (manual)
            {
                var done = Btn("✔  Done", Color.FromArgb(0, 120, 212));
                done.Click += delegate { if (OnDone != null) OnDone(); };
                Controls.Add(done);
            }
            else
            {
                var stop = Btn("Stop here", Color.FromArgb(0, 120, 212));
                stop.Click += delegate { if (OnDone != null) OnDone(); };
                Controls.Add(stop);
            }
            var mon = Screen.FromRectangle(area).Bounds;
            int w = Math.Min(Math.Max(area.Width, 560), 720), h = 44;
            int x = Math.Max(mon.X, Math.Min(mon.Right - w, area.X + (area.Width - w) / 2));
            int y = area.Bottom + 10 + h <= mon.Bottom ? area.Bottom + 10 : area.Y - h - 10 >= mon.Y ? area.Y - h - 10 : mon.Bottom - h - 50;
            Bounds = new Rectangle(x, y, w, h);
        }
        Button Btn(string t, Color c)
        {
            var b = new Button { Text = t, Dock = DockStyle.Right, Width = t.Length > 8 ? 104 : 88, FlatStyle = FlatStyle.Flat, BackColor = c, ForeColor = Color.White, Margin = new Padding(4) };
            b.FlatAppearance.BorderColor = Color.FromArgb(28, 28, 32);
            b.FlatAppearance.BorderSize = 3;
            return b;
        }
        public void Say(string s, bool warn)
        {
            text.Text = s;
            text.ForeColor = warn ? Color.FromArgb(255, 190, 90) : Color.White;
        }
    }

    // Live preview of the joined picture, beside the area.
    class ScrollPreview : FloatWindow
    {
        Bitmap img;
        public static ScrollPreview For(Rectangle area)
        {
            var mon = Screen.FromRectangle(area).WorkingArea;
            int w = 190, h = Math.Min(area.Height, mon.Height - 20);
            int x;
            if (area.Right + 14 + w <= mon.Right) x = area.Right + 14;
            else if (area.X - 14 - w >= mon.X) x = area.X - 14 - w;
            else return null;                                   // no room beside it
            var p = new ScrollPreview();
            p.Bounds = new Rectangle(x, Math.Max(mon.Y, area.Y), w, h);
            return p;
        }
        public ScrollPreview()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }
        public void Set(Bitmap b) { if (img != null) img.Dispose(); img = b; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            TextRenderer.DrawText(g, "Preview", new Font("Segoe UI", 8.5f), new Rectangle(0, 2, Width, 18), Color.FromArgb(170, 170, 178), TextFormatFlags.HorizontalCenter);
            if (img != null) g.DrawImageUnscaled(img, (Width - img.Width) / 2, 22);
            using (var p = new Pen(Color.FromArgb(70, 70, 78))) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        }
        protected override void Dispose(bool disposing) { if (disposing && img != null) img.Dispose(); base.Dispose(disposing); }
    }

    // A scrolling capture in progress. Manual: you scroll, it watches and joins, Done finishes.
    // Auto: it scrolls the window to the top, then down to the end by itself.
    class ScrollSession
    {
        public static ScrollSession Current;
        public static bool Running { get { return Current != null; } }

        Rectangle area; bool manual;
        Stitcher st;
        int[] lastGrab, lastUsed;
        System.Windows.Forms.Timer timer;
        AreaFrame frame; ScrollBarWindow bar; ScrollPreview preview;
        Action<Bitmap, string> done;
        bool finished, warned;
        Point park, oldCursor;

        public ScrollSession(Rectangle area, bool manual, Point park, Action<Bitmap, string> done)
        {
            this.area = area; this.manual = manual; this.park = park; this.done = done;
        }

        public async void Start()
        {
            Current = this;
            try
            {
                frame = new AreaFrame(area, manual ? Color.FromArgb(255, 140, 0) : Color.FromArgb(0, 168, 255));
                bar = new ScrollBarWindow(area, manual);
                bar.OnDone = () => Finish(true);
                bar.OnCancel = () => Finish(false);
                preview = ScrollPreview.For(area);
                frame.Show(); bar.Show(); if (preview != null) preview.Show();
                await System.Threading.Tasks.Task.Delay(150);
                if (manual)
                {
                    bar.Say("Scroll now with the mouse wheel or scroll bar – click Done when you've got it all.", false);
                    st = new Stitcher(area.Width, area.Height);
                    lastGrab = lastUsed = Stitcher.Grab(area);
                    st.First(lastUsed);
                    UpdatePreview();
                    timer = new System.Windows.Forms.Timer { Interval = 110 };
                    timer.Tick += delegate { Tick(); };
                    timer.Start();
                }
                else await AutoRun();
            }
            catch (Exception ex) { App.Log("scroll: " + ex); Finish(st != null); }
        }

        static bool EscDown() { return (Native.GetAsyncKeyState(0x1B) & 0x8000) != 0; }

        void Tick()
        {
            if (finished) return;
            if (EscDown()) { Finish(false); return; }
            var g = Stitcher.Grab(area);
            if (!Stitcher.Equal(g, lastGrab)) { lastGrab = g; return; }   // still moving: wait for it to settle
            if (Stitcher.Equal(g, lastUsed)) return;                        // nothing new
            var r = st.Add(g);
            lastUsed = g;
            if (r == Stitcher.Step.Moved)
            {
                warned = false;
                bar.Say("Got " + st.Total.ToString("N0") + " px – keep scrolling, or click Done.", false);
                UpdatePreview();
                if (st.Full) { bar.Say("That's as tall as a capture can be – click Done.", true); }
            }
            else if (r == Stitcher.Step.Lost && !warned)
            {
                warned = true;
                bar.Say("That jumped too far to line up – scroll back up a little, then go slower.", true);
            }
        }

        void UpdatePreview()
        {
            if (preview == null || st == null) return;
            preview.Set(st.Preview(preview.Width - 12, preview.Height - 28));
        }

        // Snagit-style arrow: go to the top, then scroll down to the end by ourselves.
        async System.Threading.Tasks.Task AutoRun()
        {
            oldCursor = Cursor.Position;
            Native.SetCursorPos(park.X, park.Y);
            bar.Say("Going to the top…  (Esc or move the mouse to stop)", false);
            await System.Threading.Tasks.Task.Delay(120);
            int[] f = await Settled();
            for (int i = 0; i < 40 && !finished; i++)
            {
                if (Interrupted()) { Finish(false); return; }
                Native.mouse_event(0x0800, 0, 0, 120 * 15, UIntPtr.Zero);
                await System.Threading.Tasks.Task.Delay(60);
                var g = await Settled();
                if (Stitcher.Equal(g, f)) break;
                f = g;
            }
            if (finished) return;
            st = new Stitcher(area.Width, area.Height);
            st.First(f);
            UpdatePreview();
            int notches = 2, same = 0;
            string note = "reached the end";
            while (!finished)
            {
                if (Interrupted()) { note = "stopped early"; break; }
                if (st.Full) { note = "reached the size limit"; break; }
                Native.mouse_event(0x0800, 0, 0, -120 * notches, UIntPtr.Zero);
                await System.Threading.Tasks.Task.Delay(90);
                var g = await Settled();
                var r = st.Add(g);
                if (r == Stitcher.Step.Same) { if (++same >= 3) break; continue; }
                same = 0;
                if (r == Stitcher.Step.Lost) { note = "the page changed too much to line up, so it stopped there"; break; }
                float perNotch = Math.Max(1f, Math.Abs(st.LastShift) / (float)notches);
                notches = Math.Max(1, Math.Min(10, (int)(st.LastBand * 0.6f / perNotch)));
                bar.Say("Scrolling…  " + st.Total.ToString("N0") + " px   (Esc or move the mouse to stop)", false);
                UpdatePreview();
            }
            lastNote = note;
            Finish(true);
        }
        string lastNote;

        bool Interrupted()
        {
            var c = Cursor.Position;
            return EscDown() || Math.Abs(c.X - park.X) + Math.Abs(c.Y - park.Y) > 6;
        }

        async System.Threading.Tasks.Task<int[]> Settled()
        {
            int[] a = Stitcher.Grab(area);
            for (int i = 0; i < 10; i++)
            {
                await System.Threading.Tasks.Task.Delay(80);
                int[] b = Stitcher.Grab(area);
                if (Stitcher.Equal(a, b)) return b;
                a = b;
            }
            return a;
        }

        void Finish(bool keep)
        {
            if (finished) return;
            finished = true;
            if (timer != null) { timer.Stop(); timer.Dispose(); }
            if (!manual) { try { Cursor.Position = oldCursor; } catch { } }
            if (frame != null) frame.Close();
            if (bar != null) bar.Close();
            if (preview != null) preview.Close();
            Current = null;
            if (keep && st != null)
            {
                try { done(st.Result(), manual ? "scrolled by hand" : (lastNote ?? "stopped")); }
                catch (Exception ex) { App.Log("scroll result: " + ex); }
            }
        }
    }

    // ------------------------------------------------------------------ pinned picture (always on top)
    class PinForm : Form
    {
        public static List<PinForm> All = new List<PinForm>();
        Bitmap img; string path;
        float scale = 1f;
        Point dragFrom; bool dragging, hovering;
        static readonly Color Border = Color.FromArgb(0, 168, 255);

        // place: where the picture's top-left pixel should sit on screen (null = centre on the cursor's screen)
        public PinForm(Bitmap image, string filePath, Point? place)
        {
            img = image; path = filePath;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
            StartPosition = FormStartPosition.Manual; KeyPreview = true; Text = "Pixquill pin";
            Icon = App.AppIcon; Cursor = Cursors.SizeAll;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            var wa = Screen.FromPoint(place.HasValue ? place.Value : Cursor.Position).WorkingArea;
            scale = Math.Min(1f, Math.Min(wa.Width * 0.8f / img.Width, wa.Height * 0.8f / img.Height));
            var sz = Scaled();
            Point loc = place.HasValue && scale == 1f
                ? new Point(place.Value.X - 1, place.Value.Y - 1)
                : new Point(wa.X + (wa.Width - sz.Width) / 2, wa.Y + (wa.Height - sz.Height) / 2);
            Bounds = new Rectangle(loc, sz);
            ContextMenuStrip = BuildMenu();
            All.Add(this);
        }

        Size Scaled() { return new Size((int)Math.Round(img.Width * scale) + 2, (int)Math.Round(img.Height * scale) + 2); }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ClassStyle |= 0x20000;   // drop shadow
                cp.ExStyle |= 0x80;         // tool window: not in Alt+Tab
                return cp;
            }
        }

        ContextMenuStrip BuildMenu()
        {
            var m = new ContextMenuStrip { Renderer = new DarkRenderer(), ShowImageMargin = false, Font = new Font("Segoe UI", 9.5f) };
            m.Items.Add(new ToolStripMenuItem("Copy", null, delegate { App.CopyImage(img); }) { ShortcutKeyDisplayString = "Ctrl+C" });
            m.Items.Add(new ToolStripMenuItem("Copy text", null, delegate { App.ReadText((Bitmap)img.Clone(), Bounds, true, null); }));

            m.Items.Add(new ToolStripMenuItem("Edit", null, delegate { Edit(); }) { ShortcutKeyDisplayString = "Double-click" });
            m.Items.Add(new ToolStripMenuItem("Save as…", null, delegate { SaveAs(); }));
            m.Items.Add(new ToolStripSeparator());
            var op = new ToolStripMenuItem("See-through");
            op.DropDown = new ToolStripDropDownMenu { Renderer = new DarkRenderer(), ShowImageMargin = false };
            foreach (int pct in new[] { 100, 85, 70, 50, 30 })
            {
                int p = pct;
                op.DropDownItems.Add(new ToolStripMenuItem(p == 100 ? "Solid" : p + "%", null, delegate { Opacity = p / 100.0; }));
            }
            m.Items.Add(op);
            m.Items.Add(new ToolStripMenuItem("Actual size", null, delegate { SetScale(1f, new Point(Width / 2, Height / 2)); }) { ShortcutKeyDisplayString = "Ctrl+0" });
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(new ToolStripMenuItem("Close", null, delegate { Close(); }) { ShortcutKeyDisplayString = "Esc" });
            m.Items.Add(new ToolStripMenuItem("Close all pins", null, delegate { CloseAll(); }));
            App.MenuIcons(m, "Copy text", "tool-copytext", "Copy", "tool-copy", "Save as", "menu-saveas", "Edit", "more-edit|tool-arrow",
                "See-through", "more-seethrough", "Actual size", "more-actualsize", "Close all pins", "more-closepins");
            return m;
        }

        public static void CloseAll() { foreach (var p in All.ToList()) p.Close(); }

        void SetScale(float s, Point anchor)
        {
            s = Math.Max(0.1f, Math.Min(4f, s));
            // keep the point under the mouse still while zooming
            float fx = (anchor.X - 1) / (img.Width * scale), fy = (anchor.Y - 1) / (img.Height * scale);
            scale = s;
            var sz = Scaled();
            var screenAnchor = PointToScreen(anchor);
            Bounds = new Rectangle(screenAnchor.X - 1 - (int)(fx * img.Width * scale), screenAnchor.Y - 1 - (int)(fy * img.Height * scale), sz.Width, sz.Height);
            Invalidate();
        }

        Rectangle CloseBox() { return new Rectangle(Width - 26, 4, 22, 22); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.InterpolationMode = scale == 1f ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(img, new Rectangle(1, 1, Width - 2, Height - 2));
            g.PixelOffsetMode = PixelOffsetMode.Default;
            using (var p = new Pen(Border, 1f)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            if (hovering && Width > 60 && Height > 40)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var r = CloseBox();
                using (var b = new SolidBrush(Color.FromArgb(200, 20, 20, 24))) g.FillEllipse(b, r);
                using (var p = new Pen(Color.White, 1.8f))
                {
                    g.DrawLine(p, r.X + 7, r.Y + 7, r.Right - 7, r.Bottom - 7);
                    g.DrawLine(p, r.Right - 7, r.Y + 7, r.X + 7, r.Bottom - 7);
                }
            }
        }

        protected override void OnMouseEnter(EventArgs e) { hovering = true; Invalidate(CloseBox()); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovering = false; Invalidate(CloseBox()); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                if (hovering && CloseBox().Contains(e.Location)) { Close(); return; }
                dragging = true; dragFrom = e.Location;
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging) Location = new Point(Location.X + e.X - dragFrom.X, Location.Y + e.Y - dragFrom.Y);
            else Cursor = hovering && CloseBox().Contains(e.Location) ? Cursors.Hand : Cursors.SizeAll;
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e) { dragging = false; base.OnMouseUp(e); }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && !CloseBox().Contains(e.Location)) Edit();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if ((ModifierKeys & Keys.Control) != 0)
                Opacity = Math.Max(0.2, Math.Min(1.0, Opacity + (e.Delta > 0 ? 0.1 : -0.1)));
            else
                SetScale(scale * (e.Delta > 0 ? 1.1f : 1 / 1.1f), e.Location);
        }

        protected override bool ProcessCmdKey(ref Message m, Keys k)
        {
            if (k == Keys.Escape) { Close(); return true; }
            if (k == (Keys.Control | Keys.C)) { App.CopyImage(img); return true; }
            if (k == (Keys.Control | Keys.D0)) { SetScale(1f, new Point(Width / 2, Height / 2)); return true; }
            int dx = 0, dy = 0, st = (k & Keys.Shift) != 0 ? 10 : 1;
            var key = k & ~Keys.Shift;
            if (key == Keys.Left) dx = -st; else if (key == Keys.Right) dx = st; else if (key == Keys.Up) dy = -st; else if (key == Keys.Down) dy = st;
            if (dx != 0 || dy != 0) { Location = new Point(Location.X + dx, Location.Y + dy); return true; }
            return base.ProcessCmdKey(ref m, k);
        }

        void Edit()
        {
            try
            {
                if (path == null || !File.Exists(path)) { path = App.NewPath(); App.Save(img, path); }
                var ed = new Editor((Bitmap)img.Clone(), path, Bounds, "Opened from a pin");
                ed.Show();
            }
            catch (Exception ex) { App.Log("pin edit: " + ex); }
        }

        void SaveAs()
        {
            using (var d = new SaveFileDialog { Filter = "PNG image|*.png|JPEG image|*.jpg", FileName = path != null ? Path.GetFileNameWithoutExtension(path) : "Pixquill pin", InitialDirectory = App.SaveRoot })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try { App.Save(img, d.FileName); if (path == null) path = d.FileName; }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, "Pixquill"); }
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            All.Remove(this);
            img.Dispose();
            base.OnFormClosed(e);
        }
    }

    // ------------------------------------------------------------------ library: every capture, searchable by the words in it
    static class Library
    {
        class Entry { public long Ticks; public string Text; }
        static Dictionary<string, Entry> index = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        static Queue<string> queue = new Queue<string>();
        static bool loaded, running;
        public static event Action Updated;
        static string IndexPath { get { return Path.Combine(App.DataDir, "text-index.tsv"); } }

        static void Load()
        {
            if (loaded) return;
            loaded = true;
            try
            {
                if (File.Exists(IndexPath))
                    foreach (var line in File.ReadAllLines(IndexPath, Encoding.UTF8))
                    {
                        var p = line.Split('\t');
                        long t;
                        if (p.Length < 3 || !long.TryParse(p[1], out t)) continue;
                        index[p[0]] = new Entry { Ticks = t, Text = p[2].Replace("\\n", "\n") };
                    }
            }
            catch (Exception ex) { App.Log("index load: " + ex.Message); }
        }

        static void Save()
        {
            try
            {
                var sb = new StringBuilder();
                foreach (var kv in index)
                    sb.Append(kv.Key).Append('\t').Append(kv.Value.Ticks).Append('\t')
                      .Append((kv.Value.Text ?? "").Replace("\t", " ").Replace("\r", "").Replace("\n", "\\n")).Append('\n');
                File.WriteAllText(IndexPath, sb.ToString(), Encoding.UTF8);
            }
            catch (Exception ex) { App.Log("index save: " + ex.Message); }
        }

        public static string TextFor(string path) { Load(); Entry e; return index.TryGetValue(path, out e) ? e.Text : null; }

        // A short title made from the words in a capture: the most "sentence-like" of its first lines.
        static Dictionary<string, KeyValuePair<int, string>> titles = new Dictionary<string, KeyValuePair<int, string>>(StringComparer.OrdinalIgnoreCase);
        public static string TitleFor(string path)
        {
            string text = TextFor(path);
            if (string.IsNullOrWhiteSpace(text)) return null;
            int key = text.GetHashCode();
            KeyValuePair<int, string> c;
            if (titles.TryGetValue(path, out c) && c.Key == key) return c.Value;
            string best = null; double bestScore = 0;
            var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Take(14).ToList();
            for (int i = 0; i < lines.Count; i++)
            {
                string l = System.Text.RegularExpressions.Regex.Replace(lines[i], @"\s+'(?=[a-z])", "'");   // OCR's "You 're" -> "You're"
                int letters = l.Count(char.IsLetter), digits = l.Count(char.IsDigit);
                var all = l.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                int words = all.Count(RealWord);
                // game maps and icons read as gibberish: need at least two real-looking words, and mostly real ones
                if (letters < 4 || words < 2 || words * 2 < all.Length || l.Length > 90) continue;
                double score = Math.Min(letters, 40) + (words >= 3 ? 6 : 0) - digits * 0.8 - i * 2.5;
                if (l.Length > 60) score -= 10;
                if (score > bestScore) { bestScore = score; best = l; }
            }
            if (best != null)
            {
                best = best.Trim('|', '-', '•', '*', ':', ' ', '.');
                if (best.Length > 42) best = best.Substring(0, 40).TrimEnd() + "…";
                if (best.Length < 3) best = null;
            }
            titles[path] = new KeyValuePair<int, string>(key, best);
            return best;
        }

        // A plain word: 2+ letters (a-z only, plus ' and -), no odd capitals in the middle ("dAucti"), not one stray letter.
        static bool RealWord(string w)
        {
            w = w.Trim('.', ',', ':', ';', '!', '?', '(', ')', '"', '“', '”', '’');
            if (w.Length < 2) return false;
            if (w.Length == 2 && !(char.IsUpper(w[0]) || w.All(char.IsLower))) return false;
            for (int i = 0; i < w.Length; i++)
            {
                char c = w[i];
                if (c == '\'' || c == '-') continue;
                if (c > 127 || !char.IsLetter(c)) return false;
                if (i > 0 && char.IsUpper(c) && char.IsLower(w[i - 1])) return false;
            }
            return true;
        }
        public static int Pending { get { return queue.Count + (running ? 1 : 0); } }

        public static List<FileInfo> Files()
        {
            if (!Directory.Exists(App.SaveRoot)) return new List<FileInfo>();
            return new DirectoryInfo(App.SaveRoot).EnumerateFiles("*.*", SearchOption.AllDirectories)
                .Where(f => { var x = f.Extension.ToLowerInvariant(); return x == ".png" || x == ".jpg" || x == ".jpeg"; })
                .OrderByDescending(f => f.LastWriteTime).ToList();
        }

        // a capture was saved or edited: (re)read its words
        public static void Changed(string path)
        {
            Load();
            if (path != null && !queue.Contains(path)) queue.Enqueue(path);
            Pump();
        }

        // catch up on anything not read yet (runs quietly in the background)
        public static void IndexAll()
        {
            Load();
            foreach (var f in Files())
            {
                Entry e;
                if ((!index.TryGetValue(f.FullName, out e) || e.Ticks != f.LastWriteTimeUtc.Ticks) && !queue.Contains(f.FullName)) queue.Enqueue(f.FullName);
            }
            foreach (var gone in index.Keys.Where(k => !File.Exists(k)).ToList()) index.Remove(gone);
            Pump();
        }

        static async void Pump()
        {
            if (running) return;
            running = true;
            int count = 0;
            try
            {
                while (queue.Count > 0)
                {
                    string p = queue.Dequeue();
                    long ticks = 0;
                    try
                    {
                        if (!File.Exists(p)) { index.Remove(p); continue; }
                        ticks = File.GetLastWriteTimeUtc(p).Ticks;
                        string text;
                        using (var b = App.Load(p)) text = await Ocr.Read(b);
                        index[p] = new Entry { Ticks = ticks, Text = text };
                    }
                    catch (Exception ex) { App.Log("index " + p + ": " + ex.Message); index[p] = new Entry { Ticks = ticks, Text = "" }; }
                    if (++count % 10 == 0) { Save(); if (Updated != null) Updated(); }
                    await System.Threading.Tasks.Task.Delay(150);
                }
            }
            finally
            {
                running = false;
                if (count > 0) { Save(); if (Updated != null) Updated(); }
            }
        }
    }

    class LibraryForm : Form
    {
        static LibraryForm instance;
        public static Action<string> OpenEditor;
        TextBox search; Label stat; ListView list; ImageList images; ArtPanel empty;
        List<FileInfo> files;
        Dictionary<string, ListViewItem> items = new Dictionary<string, ListViewItem>(StringComparer.OrdinalIgnoreCase);
        System.Windows.Forms.Timer debounce;
        volatile bool closed;
        Action onIndex;

        public static LibraryForm ForTest() { return new LibraryForm(); }
        public void SearchForTest(string q) { search.Text = q; debounce.Stop(); Fill(); }

        public static void Open()
        {
            if (instance == null || instance.IsDisposed) { instance = new LibraryForm(); instance.Show(); }
            else { if (instance.WindowState == FormWindowState.Minimized) instance.WindowState = FormWindowState.Normal; instance.Activate(); }
        }

        LibraryForm()
        {
            Text = "Pixquill \u2013 library"; Icon = App.AppIcon;
            BackColor = Color.FromArgb(24, 24, 27); ForeColor = Color.FromArgb(230, 230, 235);
            Font = new Font("Segoe UI", 9.5f); KeyPreview = true;
            StartPosition = FormStartPosition.Manual;
            var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            int w = Math.Min(1180, wa.Width - 40), h = Math.Min(800, wa.Height - 40);
            Bounds = new Rectangle(wa.X + (wa.Width - w) / 2, wa.Y + (wa.Height - h) / 2, w, h);

            var top = new Panel { Dock = DockStyle.Top, Height = 54, Padding = new Padding(14, 12, 14, 8) };
            search = new TextBox { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 12f), BackColor = Color.FromArgb(40, 40, 46), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
            stat = new Label { Dock = DockStyle.Right, Width = 360, TextAlign = ContentAlignment.MiddleRight, ForeColor = Color.FromArgb(160, 160, 168) };
            top.Controls.Add(search); top.Controls.Add(stat);
            images = new ImageList { ImageSize = new Size(208, 128), ColorDepth = ColorDepth.Depth32Bit };
            list = new ListView
            {
                Dock = DockStyle.Fill, View = View.LargeIcon, LargeImageList = images, MultiSelect = false, ShowItemToolTips = true,
                BackColor = Color.FromArgb(24, 24, 27), ForeColor = Color.FromArgb(220, 220, 226), BorderStyle = BorderStyle.None
            };
            list.DoubleClick += delegate { OpenSelected(); };
            list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) OpenSelected(); else if (e.KeyCode == Keys.Delete) RecycleSelected(); };
            list.ContextMenuStrip = BuildMenu();
            empty = new ArtPanel("library-empty") { Dock = DockStyle.Fill, Visible = false };
            Controls.Add(list); Controls.Add(empty); Controls.Add(top);

            debounce = new System.Windows.Forms.Timer { Interval = 250 };
            debounce.Tick += delegate { debounce.Stop(); Fill(); };
            search.TextChanged += delegate { debounce.Stop(); debounce.Start(); };
            search.KeyDown += (s, e) => { if (e.KeyCode == Keys.Down && list.Items.Count > 0) { list.Focus(); list.Items[0].Selected = true; e.Handled = true; } else if (e.KeyCode == Keys.Enter && list.Items.Count > 0) { list.Items[0].Selected = true; OpenSelected(); e.SuppressKeyPress = true; } };

            onIndex = () => { if (!IsDisposed) BeginInvoke((Action)(() => { if (search.Text.Trim().Length > 0) Fill(); else UpdateStat(); })); };
            Library.Updated += onIndex;
            files = Library.Files();
            Fill();
            Library.IndexAll();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int on = 1;
            try { Native.DwmSetWindowAttribute(Handle, 20, ref on, 4); } catch { }
            try { Native.SendMessage(search.Handle, 0x1501, new IntPtr(1), "Search the words in your screenshots, file names or dates\u2026"); } catch { }
        }

        protected override void OnShown(EventArgs e) { base.OnShown(e); search.Focus(); LoadThumbs(); }

        ContextMenuStrip BuildMenu()
        {
            var m = new ContextMenuStrip { Renderer = new DarkRenderer(), ShowImageMargin = false, Font = new Font("Segoe UI", 9.5f) };
            m.Items.Add(new ToolStripMenuItem("Open in editor", null, delegate { OpenSelected(); }) { Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) });
            m.Items.Add(new ToolStripMenuItem("Pin to screen", null, delegate { var p = Sel(); if (p != null) new PinForm(App.Load(p), p, null).Show(); }));
            m.Items.Add(new ToolStripMenuItem("Copy picture", null, delegate { var p = Sel(); if (p != null) using (var b = App.Load(p)) App.CopyImage(b); }));
            m.Items.Add(new ToolStripMenuItem("Copy its text", null, delegate { var p = Sel(); if (p != null) App.ReadText(App.Load(p), Bounds, true, null); }));

            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(new ToolStripMenuItem("Show in folder", null, delegate { App.ShowInFolder(Sel()); }));
            m.Items.Add(new ToolStripMenuItem("Move to Recycle Bin", null, delegate { RecycleSelected(); }) { ShortcutKeyDisplayString = "Del" });
            App.MenuIcons(m, "Open in editor", "more-edit|tool-arrow", "Pin to screen", "menu-pinpicture", "Copy picture", "tool-copy", "Copy its text", "tool-copytext",
                "Show in folder", "menu-showfolder", "Move to Recycle", "menu-recycle");
            return m;
        }

        string Sel() { return list.SelectedItems.Count > 0 ? (string)list.SelectedItems[0].Tag : null; }

        void OpenSelected() { var p = Sel(); if (p != null && OpenEditor != null) OpenEditor(p); }

        void RecycleSelected()
        {
            var p = Sel(); if (p == null) return;
            try
            {
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(p, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                files.RemoveAll(f => f.FullName.Equals(p, StringComparison.OrdinalIgnoreCase));
                Fill();
            }
            catch (Exception ex) { App.Log("recycle: " + ex.Message); }
        }

        static string ItemLabel(FileInfo f)
        {
            string t = Library.TitleFor(f.FullName);
            return (t != null ? t + "\n" : "") + f.LastWriteTime.ToString("ddd d MMM yyyy, h:mm tt");
        }

        void Fill()
        {
            var terms = search.Text.ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            list.BeginUpdate();
            list.Items.Clear(); items.Clear();
            foreach (var f in files)
            {
                string text = Library.TextFor(f.FullName) ?? "";
                if (terms.Length > 0)
                {
                    string hay = (f.Name + " " + f.LastWriteTime.ToString("dddd d MMMM yyyy h:mm tt") + " " + text).ToLowerInvariant();
                    if (!terms.All(t => hay.Contains(t))) continue;
                }
                var it = new ListViewItem(ItemLabel(f)) { Tag = f.FullName };
                if (images.Images.ContainsKey(f.FullName)) it.ImageKey = f.FullName;
                string tip = text.Replace("\n", "  ").Trim();
                it.ToolTipText = Path.GetFileName(f.FullName) + (tip.Length > 0 ? "\n" + (tip.Length > 240 ? tip.Substring(0, 240) + "\u2026" : tip) : "");
                list.Items.Add(it); items[f.FullName] = it;
            }
            list.EndUpdate();
            UpdateStat();
        }

        void UpdateStat()
        {
            int pending = Library.Pending;
            bool none = list.Items.Count == 0;
            if (none)
            {
                if (files.Count == 0) empty.SetText("No captures yet", "Press " + Settings.Current.Hotkey + " to take your first one. Everything you capture shows up here, and you can search the words in it.");
                else empty.SetText("Nothing matches “" + search.Text.Trim() + "”", "Try fewer words, part of a word, or a date like “Dec” or “Monday”.");
            }
            if (empty.Visible != none) { empty.Visible = none; list.Visible = !none; }
            stat.Text = list.Items.Count + (search.Text.Trim().Length > 0 ? " of " + files.Count : "") + " captures" + (pending > 0 ? "   \u00b7   reading text in " + pending + " more\u2026" : "");
        }

        void LoadThumbs()
        {
            var todo = files.ToList();
            var t = new Thread(() =>
            {
                foreach (var f in todo)
                {
                    if (closed) return;
                    try
                    {
                        Bitmap th;
                        using (var b = App.Load(f.FullName)) th = Thumb(b, images.ImageSize);
                        string key = f.FullName;
                        BeginInvoke((Action)(() =>
                        {
                            if (IsDisposed) { th.Dispose(); return; }
                            images.Images.Add(key, th); th.Dispose();
                            ListViewItem it;
                            if (items.TryGetValue(key, out it)) it.ImageKey = key;
                        }));
                    }
                    catch { }
                }
            });
            t.IsBackground = true; t.Priority = ThreadPriority.BelowNormal;
            t.Start();
        }

        // letterboxed thumbnail; very tall pictures show their top part
        static Bitmap Thumb(Bitmap b, Size box)
        {
            var t = new Bitmap(box.Width, box.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(t))
            {
                g.Clear(Color.FromArgb(36, 36, 40));
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                float s = Math.Min((float)box.Width / b.Width, (float)box.Height / b.Height);
                var src = new Rectangle(0, 0, b.Width, b.Height);
                if (b.Height > b.Width * 2) { s = (float)box.Width / b.Width; src.Height = (int)(box.Height / s); }
                int w = (int)(src.Width * s), h = (int)(src.Height * s);
                g.DrawImage(b, new Rectangle((box.Width - w) / 2, (box.Height - h) / 2, w, h), src, GraphicsUnit.Pixel);
            }
            return t;
        }

        protected override bool ProcessCmdKey(ref Message m, Keys k)
        {
            if (k == Keys.Escape) { if (search.Text.Length > 0) search.Clear(); else Close(); return true; }
            if (k == (Keys.Control | Keys.F)) { search.Focus(); search.SelectAll(); return true; }
            return base.ProcessCmdKey(ref m, k);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            closed = true;
            Library.Updated -= onIndex;
            base.OnFormClosed(e);
        }
    }

    // ------------------------------------------------------------------ dark menus / toolbars
    class DarkColors : ProfessionalColorTable
    {
        static Color Bg = Color.FromArgb(36, 36, 40), Hover = Color.FromArgb(58, 58, 66), Down = Color.FromArgb(0, 110, 190), Line = Color.FromArgb(60, 60, 66);
        public override Color ToolStripGradientBegin { get { return Bg; } }
        public override Color ToolStripGradientMiddle { get { return Bg; } }
        public override Color ToolStripGradientEnd { get { return Bg; } }
        public override Color ToolStripBorder { get { return Bg; } }
        public override Color ToolStripDropDownBackground { get { return Bg; } }
        public override Color ImageMarginGradientBegin { get { return Bg; } }
        public override Color ImageMarginGradientMiddle { get { return Bg; } }
        public override Color ImageMarginGradientEnd { get { return Bg; } }
        public override Color MenuBorder { get { return Line; } }
        public override Color MenuItemBorder { get { return Hover; } }
        public override Color MenuItemSelected { get { return Hover; } }
        public override Color MenuItemSelectedGradientBegin { get { return Hover; } }
        public override Color MenuItemSelectedGradientEnd { get { return Hover; } }
        public override Color MenuItemPressedGradientBegin { get { return Hover; } }
        public override Color MenuItemPressedGradientEnd { get { return Hover; } }
        public override Color ButtonSelectedHighlight { get { return Hover; } }
        public override Color ButtonSelectedBorder { get { return Hover; } }
        public override Color ButtonSelectedGradientBegin { get { return Hover; } }
        public override Color ButtonSelectedGradientMiddle { get { return Hover; } }
        public override Color ButtonSelectedGradientEnd { get { return Hover; } }
        public override Color ButtonPressedBorder { get { return Down; } }
        public override Color ButtonPressedGradientBegin { get { return Down; } }
        public override Color ButtonPressedGradientMiddle { get { return Down; } }
        public override Color ButtonPressedGradientEnd { get { return Down; } }
        // chosen tool/colour/size: a deep blue box with a bright edge, so the blue icon inside stays readable
        static Color Chosen = Color.FromArgb(10, 52, 88), ChosenEdge = Color.FromArgb(0, 140, 230);
        public override Color ButtonCheckedHighlight { get { return Chosen; } }
        public override Color ButtonCheckedHighlightBorder { get { return ChosenEdge; } }
        public override Color ButtonCheckedGradientBegin { get { return Chosen; } }
        public override Color ButtonCheckedGradientMiddle { get { return Chosen; } }
        public override Color ButtonCheckedGradientEnd { get { return Chosen; } }
        public override Color CheckBackground { get { return Down; } }
        public override Color CheckSelectedBackground { get { return Down; } }
        public override Color CheckPressedBackground { get { return Down; } }
        public override Color SeparatorDark { get { return Line; } }
        public override Color SeparatorLight { get { return Line; } }
        public override Color StatusStripGradientBegin { get { return Bg; } }
        public override Color StatusStripGradientEnd { get { return Bg; } }
    }

    // A built-in picture centred in the space, with a title and a line of text under it (empty states, waiting).
    class ArtPanel : Panel
    {
        Bitmap art; string title = "", body = "";
        Font titleFont = new Font("Segoe UI Semibold", 13f), bodyFont = new Font("Segoe UI", 10f);
        public bool HasArt { get { return art != null; } }

        public ArtPanel(string artName)
        {
            DoubleBuffered = true; ResizeRedraw = true;
            var src = App.Art(artName);
            BackColor = src != null ? Color.FromArgb(255, src.GetPixel(2, 2)) : Color.FromArgb(24, 24, 27);
            if (src != null) art = Feather(src);
        }

        // Fade the picture's edges out so its own background melts into the panel.
        static Bitmap Feather(Bitmap src)
        {
            var b = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(b)) g.DrawImage(src, 0, 0, src.Width, src.Height);
            var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            var px = new int[b.Width * b.Height];
            Marshal.Copy(d.Scan0, px, 0, px.Length);
            float edge = Math.Min(b.Width, b.Height) * 0.22f;
            for (int y = 0; y < b.Height; y++)
                for (int x = 0; x < b.Width; x++)
                {
                    float t = Math.Min(Math.Min(x, b.Width - 1 - x), Math.Min(y, b.Height - 1 - y)) / edge;
                    if (t >= 1) continue;
                    t = t * t * (3 - 2 * t);
                    int i = y * b.Width + x, a = (int)(((px[i] >> 24) & 255) * t);
                    px[i] = (a << 24) | (px[i] & 0xFFFFFF);
                }
            Marshal.Copy(px, 0, d.Scan0, px.Length);
            b.UnlockBits(d);
            return b;
        }

        public void SetText(string t, string b) { title = t; body = b; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            int textW = Math.Min(ClientSize.Width - 40, (int)(520 * App.Scale));
            var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
            var ts = TextRenderer.MeasureText(g, title, titleFont, new Size(textW, 1000), flags);
            var bs = TextRenderer.MeasureText(g, body, bodyFont, new Size(textW, 1000), flags);
            int textH = ts.Height + 6 + bs.Height;
            int w = 0, h = 0;
            if (art != null)
            {
                float s = Math.Min(Math.Min(App.Scale * 0.8f, ClientSize.Width * 0.8f / art.Width), Math.Max(0f, (ClientSize.Height - textH - 40) * 0.95f / art.Height));
                w = (int)(art.Width * s); h = (int)(art.Height * s);
            }
            int y = Math.Max(10, (ClientSize.Height - h - textH) / 2);
            if (w > 20 && h > 20) g.DrawImage(art, new Rectangle((ClientSize.Width - w) / 2, y, w, h));
            y += h;
            TextRenderer.DrawText(g, title, titleFont, new Rectangle((ClientSize.Width - textW) / 2, y, textW, ts.Height), Color.FromArgb(235, 235, 240), flags);
            TextRenderer.DrawText(g, body, bodyFont, new Rectangle((ClientSize.Width - textW) / 2, y + ts.Height + 6, textW, bs.Height), Color.FromArgb(160, 160, 168), flags);
        }
    }

    // ------------------------------------------------------------------ finding private details in recognised text
    // Dates, phone numbers, emails, SSNs, long ID numbers, and whatever follows labels like "MRN:" or "DOB".
    // It's a helper, not a guarantee: names, addresses and anything unusual still need a human look.
    static class Privacy
    {
        static readonly System.Text.RegularExpressions.Regex[] Patterns = new[]
        {
            @"[\w.+-]+@[\w-]+(\.[\w-]+)+",                                                   // email
            @"\b\d{3}-\d{2}-\d{4}\b",                                                         // SSN
            @"(\+?1[\s.-]?)?\(?\b\d{3}\)?[\s.-]?\d{3}[\s.-]?\d{4}\b",                          // phone
            @"\b\d{1,2}[/.-]\d{1,2}[/.-]\d{2,4}\b",                                           // 1/2/1980
            @"\b\d{4}-\d{1,2}-\d{1,2}\b",                                                     // 1980-01-02
            @"\b(Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Sept|Oct|Nov|Dec)[a-z]*\.?\s+\d{1,2},?\s+\d{4}\b",   // Jan 2, 1980
            @"\b\d{1,2}\s+(Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Sept|Oct|Nov|Dec)[a-z]*\.?\s+\d{4}\b",     // 2 Jan 1980
            @"\b[A-Z]{0,3}\d[\d-]{5,}\d\b",                                                   // long numbers / IDs (7+ characters)
        }.Select(p => new System.Text.RegularExpressions.Regex(p, System.Text.RegularExpressions.RegexOptions.IgnoreCase)).ToArray();

        // a label, then up to 4 following words are blurred too
        static readonly System.Text.RegularExpressions.Regex Label = new System.Text.RegularExpressions.Regex(
            @"^(MRN|DOB|D\.O\.B\.?|SSN|CSN|HAR|FIN|Acct|Account|Acct#|Member|Policy|Subscriber|Patient|Pt|Name|Address|Addr|Phone|Ph|Tel|Mobile|Cell|Email|E-mail|Birth|Born|ID|Insurance)[:#.]?$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        public static List<Rectangle> Find(List<List<KeyValuePair<string, RectangleF>>> lines)
        {
            var boxes = new List<Rectangle>();
            foreach (var words in lines)
            {
                if (words.Count == 0) continue;
                // the line as text, remembering where each word starts and ends
                var sb = new StringBuilder(); var spans = new List<int[]>();
                foreach (var w in words) { if (sb.Length > 0) sb.Append(' '); spans.Add(new[] { sb.Length, sb.Length + w.Key.Length }); sb.Append(w.Key); }
                string text = sb.ToString();
                var hit = new bool[words.Count];
                foreach (var re in Patterns)
                    foreach (System.Text.RegularExpressions.Match m in re.Matches(text))
                        for (int i = 0; i < words.Count; i++)
                            if (spans[i][0] < m.Index + m.Length && spans[i][1] > m.Index) hit[i] = true;
                for (int i = 0; i < words.Count; i++)
                {
                    string w = words[i].Key.Trim();
                    bool label = Label.IsMatch(w) || (i + 1 < words.Count && Label.IsMatch(w + " " + words[i + 1].Key) );
                    if (!label) continue;
                    for (int j = i + 1; j < words.Count && j <= i + 4; j++) { if (Label.IsMatch(words[j].Key.Trim())) break; hit[j] = true; }
                }
                // join neighbouring hit words into one box
                RectangleF cur = RectangleF.Empty;
                for (int i = 0; i <= words.Count; i++)
                {
                    if (i < words.Count && hit[i]) { cur = cur.IsEmpty ? words[i].Value : RectangleF.Union(cur, words[i].Value); continue; }
                    if (!cur.IsEmpty) { var r = Rectangle.Round(cur); r.Inflate(4, 3); boxes.Add(r); cur = RectangleF.Empty; }
                }
            }
            return boxes;
        }

        // for selftest: the matcher on plain lines with made-up word boxes
        public static int CountIn(string line)
        {
            var words = line.Split(' ').Select((w, i) => new KeyValuePair<string, RectangleF>(w, new RectangleF(i * 50, 0, 40, 10))).ToList();
            return Find(new List<List<KeyValuePair<string, RectangleF>>> { words }).Count;
        }
    }

    // ------------------------------------------------------------------ deleting with Undo
    // Deleted captures wait in %LOCALAPPDATA%\Pixquill\deleted for a few seconds so Undo can put them back;
    // then each is moved back to where it was and sent to the Recycle Bin (so "Restore" there works too).
    static class Trash
    {
        class Batch { public List<KeyValuePair<string, string>> Items = new List<KeyValuePair<string, string>>(); public System.Windows.Forms.Timer T; }
        static Dictionary<int, Batch> batches = new Dictionary<int, Batch>();
        static int nextId;
        public const int UndoSeconds = 12;
        static string Dir { get { return Path.Combine(App.DataDir, "deleted"); } }

        // Returns a batch id for Undo (0 when nothing was deleted).
        public static int Delete(IEnumerable<string> paths)
        {
            var b = new Batch();
            int i = 0;
            foreach (var p in paths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (!File.Exists(p)) continue;
                    Directory.CreateDirectory(Dir);
                    string dest = Path.Combine(Dir, DateTime.Now.Ticks + "_" + (i++) + "_" + Path.GetFileName(p));
                    File.Move(p, dest);
                    b.Items.Add(new KeyValuePair<string, string>(p, dest));
                }
                catch (Exception ex) { App.Log("delete " + p + ": " + ex.Message); }
            }
            if (b.Items.Count == 0) return 0;
            int id = ++nextId;
            b.T = new System.Windows.Forms.Timer { Interval = UndoSeconds * 1000 };
            b.T.Tick += delegate { Flush(id); };
            b.T.Start();
            batches[id] = b;
            return id;
        }

        // Put a batch back; returns how many came back.
        public static int Undo(int id)
        {
            Batch b;
            if (!batches.TryGetValue(id, out b)) return 0;
            b.T.Stop(); b.T.Dispose(); batches.Remove(id);
            int n = 0;
            foreach (var kv in b.Items)
                try { if (File.Exists(kv.Value) && !File.Exists(kv.Key)) { File.Move(kv.Value, kv.Key); n++; Library.Changed(kv.Key); } }
                catch (Exception ex) { App.Log("undo delete: " + ex.Message); }
            return n;
        }

        static void Flush(int id)
        {
            Batch b;
            if (!batches.TryGetValue(id, out b)) return;
            b.T.Stop(); b.T.Dispose(); batches.Remove(id);
            foreach (var kv in b.Items)
            {
                try
                {
                    string p = kv.Value;
                    if (!File.Exists(p)) continue;
                    if (!File.Exists(kv.Key)) { File.Move(p, kv.Key); p = kv.Key; }
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(p, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                }
                catch (Exception ex) { App.Log("recycle: " + ex.Message); }
            }
        }

        // On exit (and at start, for anything left by a crash) everything waiting goes to the Recycle Bin.
        public static void FlushAll()
        {
            foreach (var id in batches.Keys.ToList()) Flush(id);
            try
            {
                if (Directory.Exists(Dir))
                    foreach (var f in Directory.GetFiles(Dir))
                        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(f, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            }
            catch (Exception ex) { App.Log("recycle leftovers: " + ex.Message); }
        }
    }

    // ------------------------------------------------------------------ starred captures (starred.txt, one path per line)
    static class Starred
    {
        static HashSet<string> set;
        static string FilePath { get { return Path.Combine(App.DataDir, "starred.txt"); } }
        static void Load()
        {
            if (set != null) return;
            set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try { if (File.Exists(FilePath)) foreach (var l in File.ReadAllLines(FilePath, Encoding.UTF8)) if (l.Trim().Length > 0) set.Add(l.Trim()); }
            catch (Exception ex) { App.Log("starred: " + ex.Message); }
        }
        public static bool Has(string p) { Load(); return p != null && set.Contains(p); }
        public static void Toggle(string p)
        {
            Load();
            if (!set.Remove(p)) set.Add(p);
            try { File.WriteAllLines(FilePath, set.Where(File.Exists).ToArray(), Encoding.UTF8); } catch (Exception ex) { App.Log("starred save: " + ex.Message); }
        }
    }

    // ------------------------------------------------------------------ the editor's "Recent" strip
    // Thumbnails of the newest captures under day headings (starred ones on top), with a word search.
    // Click to edit, Ctrl/Shift-click to pick several, drag out as files, Delete while pointing to delete
    // (with Undo), click the star to keep one at the top, hover for a bigger look, right-click for more.
    class RecentPanel : Panel
    {
        public const int Count = 40, SearchMax = 100;
        public Action<string> Pick, OpenNew, BeforeUse;
        public Action<List<string>, int> Deleted;     // paths, Trash batch id
        public Action<string, int> Combined;          // new picture, how many went in
        public Action HideStrip;
        RecentList list; TextBox search; HeadBar head;
        System.Windows.Forms.Timer debounce;
        volatile bool closed;

        public string Current { get { return list.Current; } set { list.Current = value; list.Invalidate(); } }
        public string HotPath { get { return list.HotPath; } }
        public bool SearchFocused { get { return search.Focused; } }

        public RecentPanel()
        {
            BackColor = Color.FromArgb(30, 30, 34);
            Width = (int)(196 * App.Scale);
            Padding = new Padding(1, 0, 0, 0);   // room for the dividing line

            list = new RecentList(this) { Dock = DockStyle.Fill };
            var box = new Panel { Dock = DockStyle.Top, Height = (int)(34 * App.Scale), Padding = new Padding((int)(10 * App.Scale), (int)(2 * App.Scale), (int)(10 * App.Scale), (int)(6 * App.Scale)), BackColor = BackColor };
            search = new TextBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle, BackColor = Color.FromArgb(44, 44, 50), ForeColor = Color.White, Font = new Font("Segoe UI", 9.5f) };
            box.Controls.Add(search);
            head = new HeadBar { Dock = DockStyle.Top, Height = (int)(34 * App.Scale), BackColor = BackColor };
            head.CloseClicked = () => { if (HideStrip != null) HideStrip(); };
            Controls.Add(list); Controls.Add(box); Controls.Add(head);

            debounce = new System.Windows.Forms.Timer { Interval = 250 };
            debounce.Tick += delegate { debounce.Stop(); Reload(true); };
            search.TextChanged += delegate { debounce.Stop(); debounce.Start(); };
            search.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape) { if (search.Text.Length > 0) search.Clear(); else list.Focus(); e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Enter) { var first = list.FirstPath; if (first != null && Pick != null) Pick(first); e.SuppressKeyPress = true; }
            };
            Library.Updated += OnLibrary;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { Native.SendMessage(search.Handle, 0x1501, new IntPtr(1), "Search words or dates…"); } catch { }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var p = new Pen(Color.FromArgb(50, 50, 56))) e.Graphics.DrawLine(p, 0, 0, 0, ClientSize.Height);
        }

        public void ClearSearch() { search.Clear(); }
        public void SearchForTest(string q) { search.Text = q; debounce.Stop(); Reload(true); }
        public void SelectForTest(int n) { list.SelectFirst(n); }
        public bool ClearSelection() { return list.ClearSelection(); }
        public void HidePreview() { list.HidePreview(); }

        // the capture before (-1, newer) or after (+1, older) the given one, in the strip's order
        public string Neighbor(string path, int dir) { return list.Neighbor(path, dir); }
        public void EnsureVisible(string path) { list.EnsureVisible(path); }

        void OnLibrary() { try { if (!closed && IsHandleCreated) BeginInvoke((Action)(() => { Reload(false); list.Invalidate(); })); } catch { } }   // new words may mean new titles

        public void Reload() { Reload(false); }

        // Look at the save folder (and the word index when searching); only redraws when the list really changed.
        public void Reload(bool force)
        {
            List<FileInfo> stars, rest;
            try
            {
                var all = Library.Files();
                var terms = search.Text.ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                Func<FileInfo, bool> match = f =>
                {
                    if (terms.Length == 0) return true;
                    string hay = (f.Name + " " + f.LastWriteTime.ToString("dddd d MMMM yyyy h:mm tt") + " " + (Library.TextFor(f.FullName) ?? "")).ToLowerInvariant();
                    return terms.All(t => hay.Contains(t));
                };
                stars = all.Where(f => Starred.Has(f.FullName) && match(f)).ToList();
                rest = all.Where(f => !Starred.Has(f.FullName) && match(f)).Take(terms.Length == 0 ? Count : SearchMax).ToList();
            }
            catch { stars = new List<FileInfo>(); rest = new List<FileInfo>(); }
            list.SetFiles(stars, rest, search.Text.Trim().Length > 0, force);
        }

        // Delete captures (they can be brought back with Undo for a few seconds, then go to the Recycle Bin).
        public void Delete(List<string> paths)
        {
            if (paths == null || paths.Count == 0) return;
            list.HidePreview();
            int id = Trash.Delete(paths);
            foreach (var p in paths) list.Forget(p);
            list.ClearSelection();
            if (id != 0 && Deleted != null) Deleted(paths, id);
            Reload(true);
        }

        public void DeleteHot() { var h = list.HotPath; if (h != null) Delete(list.TargetsFor(h)); }

        protected override void Dispose(bool disposing)
        {
            closed = true;
            Library.Updated -= OnLibrary;
            if (disposing) debounce.Dispose();
            base.Dispose(disposing);
        }

        // ---- the "Recent  ×" line at the top
        class HeadBar : Panel
        {
            public Action CloseClicked;
            Font f = new Font("Segoe UI Semibold", 9.5f);
            Rectangle x;
            public HeadBar() { DoubleBuffered = true; ResizeRedraw = true; }
            protected override void OnPaint(PaintEventArgs e)
            {
                int pad = (int)(10 * App.Scale), cs = (int)(22 * App.Scale);
                TextRenderer.DrawText(e.Graphics, "Recent", f, new Rectangle(pad, 0, Width, Height), Color.FromArgb(225, 225, 230), TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
                x = new Rectangle(Width - cs - pad / 2, (Height - cs) / 2, cs, cs);
                TextRenderer.DrawText(e.Graphics, "×", f, x, Color.FromArgb(170, 170, 178), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); Cursor = x.Contains(e.Location) ? Cursors.Hand : Cursors.Default; }
            protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (e.Button == MouseButtons.Left && x.Contains(e.Location) && CloseClicked != null) CloseClicked(); }
        }

        // ---- the bigger look shown beside the strip while hovering a thumbnail
        class PreviewForm : Form
        {
            Bitmap pic;
            public PreviewForm()
            {
                FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
                BackColor = Color.FromArgb(20, 20, 24); DoubleBuffered = true;
            }
            protected override bool ShowWithoutActivation { get { return true; } }
            protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x80 | 0x8 | 0x08000000; cp.ClassStyle |= 0x20000; return cp; } }   // tool, topmost, no-activate; shadow
            public void ShowPic(Bitmap b, Rectangle nearScreen)
            {
                if (pic != null) pic.Dispose();
                pic = b;
                int pad = 4;
                var wa = Screen.FromRectangle(nearScreen).WorkingArea;
                int w = b.Width + pad * 2, h = b.Height + pad * 2;
                int x = nearScreen.Left - w - 8, y = nearScreen.Top + nearScreen.Height / 2 - h / 2;
                if (x < wa.Left) x = nearScreen.Right + 8;
                y = Math.Max(wa.Top + 4, Math.Min(y, wa.Bottom - h - 4));
                Bounds = new Rectangle(x, y, w, h);
                if (!Visible) Show();
                Invalidate();
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                if (pic != null) e.Graphics.DrawImage(pic, 4, 4, pic.Width, pic.Height);
                using (var p = new Pen(Color.FromArgb(0, 150, 255))) e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            }
            protected override void Dispose(bool disposing) { if (disposing && pic != null) pic.Dispose(); base.Dispose(disposing); }
        }

        // ---- the scrolling list of headings and thumbnails
        class RecentList : Panel
        {
            class Row { public string Header; public FileInfo File; public string Group; public int Y, H; }
            RecentPanel owner;
            List<Row> rows = new List<Row>();
            string signature = "";
            bool searching;
            public string Current;
            HashSet<string> sel = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string anchor;
            int hot = -1, down = -1; Point downAt; bool dragged;
            Font labelFont = new Font("Segoe UI", 8.5f), headFont = new Font("Segoe UI Semibold", 8.5f), titleFont = new Font("Segoe UI Semibold", 8.5f);
            ContextMenuStrip menu; string menuPath; List<string> menuTargets = new List<string>();
            ToolStripMenuItem miCopy, miDelete, miStar, miCombine;
            ToolTip tip = new ToolTip();
            System.Windows.Forms.Timer hoverTimer;
            PreviewForm preview; string previewPath;
            static Dictionary<string, KeyValuePair<long, Bitmap>> thumbs = new Dictionary<string, KeyValuePair<long, Bitmap>>(StringComparer.OrdinalIgnoreCase);
            static readonly object loadLock = new object();

            int Pad { get { return (int)(10 * App.Scale); } }
            int ThumbW { get { return Math.Max(40, ClientSize.Width - Pad * 2); } }
            int ThumbH { get { return (int)(ThumbW * 0.62f); } }
            int ItemH { get { return ThumbH + (int)(42 * App.Scale); } }   // thumbnail, title line, time line
            int HeadH { get { return (int)(24 * App.Scale); } }
            int StarSize { get { return (int)(20 * App.Scale); } }

            public string HotPath { get { return hot >= 0 && hot < rows.Count && rows[hot].File != null && ClientRectangle.Contains(PointToClient(Cursor.Position)) ? rows[hot].File.FullName : null; } }
            public string FirstPath { get { var r = rows.FirstOrDefault(x => x.File != null); return r == null ? null : r.File.FullName; } }
            List<string> Order { get { return rows.Where(r => r.File != null).Select(r => r.File.FullName).ToList(); } }

            public RecentList(RecentPanel o)
            {
                owner = o;
                DoubleBuffered = true; ResizeRedraw = true; AutoScroll = true;
                BackColor = o.BackColor;
                menu = new ContextMenuStrip { Renderer = new DarkRenderer(), ShowImageMargin = false, Font = new Font("Segoe UI", 9.5f) };
                menu.Items.Add(new ToolStripMenuItem("Edit here", null, delegate { if (menuPath != null && owner.Pick != null) owner.Pick(menuPath); }) { Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) });
                menu.Items.Add(new ToolStripMenuItem("Open in a new window", null, delegate { if (menuPath != null && owner.OpenNew != null) owner.OpenNew(menuPath); }));
                menu.Items.Add(new ToolStripMenuItem("Pin to screen", null, delegate { if (menuPath != null) { Use(menuPath); new PinForm(App.Load(menuPath), menuPath, null).Show(); } }));
                miCopy = new ToolStripMenuItem("Copy picture", null, delegate { CopyTargets(); });
                menu.Items.Add(miCopy);
                miStar = new ToolStripMenuItem("Star", null, delegate { if (menuPath != null) { Starred.Toggle(menuPath); owner.Reload(true); } });
                menu.Items.Add(miStar);
                miCombine = new ToolStripMenuItem("Combine into one picture");
                miCombine.DropDown = new ToolStripDropDownMenu { Renderer = new DarkRenderer(), ShowImageMargin = false };
                miCombine.DropDownItems.Add(new ToolStripMenuItem("Side by side", null, delegate { CombineTargets(true); }));
                miCombine.DropDownItems.Add(new ToolStripMenuItem("One under another", null, delegate { CombineTargets(false); }));
                menu.Items.Add(miCombine);
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add(new ToolStripMenuItem("Show in folder", null, delegate { Use(menuPath); App.ShowInFolder(menuPath); }));
                menu.Items.Add(new ToolStripMenuItem("Open the library", null, delegate { LibraryForm.Open(); }));
                menu.Items.Add(new ToolStripSeparator());
                miDelete = new ToolStripMenuItem("Delete", null, delegate { owner.Delete(menuTargets); }) { ShortcutKeyDisplayString = "Del" };
                menu.Items.Add(miDelete);
                App.MenuIcons(menu, "Edit here", "more-edit", "Open in a new", "menu-showfolder", "Pin to screen", "menu-pinpicture", "Copy", "tool-copy",
                    "Show in folder", "menu-showfolder", "Open the library", "menu-library", "Delete", "menu-recycle");
                hoverTimer = new System.Windows.Forms.Timer { Interval = 550 };
                hoverTimer.Tick += delegate { hoverTimer.Stop(); StartPreview(); };
            }

            void Use(string p) { if (p != null && owner.BeforeUse != null) owner.BeforeUse(p); }   // lets the editor save marks on that picture first

            // the clicked capture, or every picked one when it is one of them
            public List<string> TargetsFor(string path)
            {
                if (path != null && sel.Contains(path) && sel.Count > 1) return Order.Where(p => sel.Contains(p)).ToList();
                return path == null ? new List<string>() : new List<string> { path };
            }

            // Combine the picked captures (oldest first, so steps read in order) into a new capture and open it.
            void CombineTargets(bool across)
            {
                if (menuTargets.Count < 2) return;
                foreach (var p in menuTargets) Use(p);
                try
                {
                    var order = menuTargets.Select(p => new FileInfo(p)).OrderBy(f => f.LastWriteTime).Select(f => f.FullName).ToList();
                    string path = App.NewPath();
                    using (var b = App.Combine(order, across)) { App.Save(b, path); App.CopyImage(b); }
                    Library.Changed(path);
                    ClearSelection();
                    owner.Reload(true);
                    if (owner.Combined != null) owner.Combined(path, order.Count);
                }
                catch (Exception ex) { App.Log("combine: " + ex); }
            }

            void CopyTargets()
            {
                if (menuTargets.Count == 0) return;
                foreach (var p in menuTargets) Use(p);
                try
                {
                    if (menuTargets.Count == 1) using (var b = App.Load(menuTargets[0])) App.CopyImage(b);
                    else { var fl = new System.Collections.Specialized.StringCollection(); fl.AddRange(menuTargets.ToArray()); Clipboard.SetFileDropList(fl); }
                }
                catch (Exception ex) { App.Log("copy: " + ex.Message); }
            }

            public void SetFiles(List<FileInfo> stars, List<FileInfo> rest, bool isSearch, bool force)
            {
                var sb = new StringBuilder(isSearch ? "s|" : "|");
                foreach (var f in stars) sb.Append('*').Append(f.FullName).Append(f.LastWriteTimeUtc.Ticks);
                foreach (var f in rest) sb.Append('|').Append(f.FullName).Append(f.LastWriteTimeUtc.Ticks);
                string sig = sb.ToString();
                if (!force && sig == signature) return;
                signature = sig; searching = isSearch;
                hot = -1; HidePreview();
                var keep = new HashSet<string>(stars.Concat(rest).Select(f => f.FullName), StringComparer.OrdinalIgnoreCase);
                sel.RemoveWhere(p => !keep.Contains(p));
                BuildRows(stars, rest);
                if (force) AutoScrollPosition = Point.Empty;
                Invalidate();
                LoadThumbs(stars.Concat(rest).ToList());
            }

            List<FileInfo> lastStars = new List<FileInfo>(), lastRest = new List<FileInfo>();

            void BuildRows(List<FileInfo> stars, List<FileInfo> rest)
            {
                lastStars = stars; lastRest = rest;
                rows.Clear();
                int y = (int)(2 * App.Scale);
                if (stars.Count > 0)
                {
                    rows.Add(new Row { Header = "Starred", Y = y, H = HeadH }); y += HeadH;
                    foreach (var f in stars) { rows.Add(new Row { File = f, Group = "Starred", Y = y, H = ItemH }); y += ItemH; }
                }
                string last = null;
                foreach (var f in rest)
                {
                    string g = Group(f.LastWriteTime);
                    if (g != last) { rows.Add(new Row { Header = g, Y = y, H = HeadH }); y += HeadH; last = g; }
                    rows.Add(new Row { File = f, Group = g, Y = y, H = ItemH }); y += ItemH;
                }
                AutoScrollMinSize = new Size(0, y + Pad);
            }

            protected override void OnResize(EventArgs e) { base.OnResize(e); if (rows.Count > 0) BuildRows(lastStars, lastRest); }

            public void Forget(string path)
            {
                lock (thumbs) { KeyValuePair<long, Bitmap> t; if (thumbs.TryGetValue(path, out t)) { if (t.Value != null) t.Value.Dispose(); thumbs.Remove(path); } }
                sel.Remove(path);
            }

            public bool ClearSelection() { if (sel.Count == 0) return false; sel.Clear(); Invalidate(); return true; }
            public void SelectFirst(int n) { sel.Clear(); foreach (var p in Order.Take(n)) sel.Add(p); Invalidate(); }

            public string Neighbor(string path, int dir)
            {
                var o = Order;
                if (o.Count == 0) return null;
                int i = o.FindIndex(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
                if (i < 0) return dir > 0 ? o[0] : null;
                int j = i + dir;
                return j >= 0 && j < o.Count ? o[j] : null;
            }

            public void EnsureVisible(string path)
            {
                var r = rows.FirstOrDefault(x => x.File != null && string.Equals(x.File.FullName, path, StringComparison.OrdinalIgnoreCase));
                if (r == null) return;
                int top = r.Y + AutoScrollPosition.Y;
                if (top < 0 || top + r.H > ClientSize.Height) AutoScrollPosition = new Point(0, Math.Max(0, r.Y - HeadH - Pad));
                Invalidate();
            }

            static string Group(DateTime t)
            {
                var today = DateTime.Now.Date; var d = t.Date;
                var weekStart = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));   // Monday
                if (d == today) return "Today";
                if (d == today.AddDays(-1)) return "Yesterday";
                if (d >= weekStart) return "This week";
                if (d >= weekStart.AddDays(-7)) return "Last week";
                return t.ToString("MMMM yyyy");
            }

            static string Label(DateTime t, string group)
            {
                if (group == "Today" || group == "Yesterday") return t.ToString("h:mm tt");
                if (group == "This week" || group == "Last week") return t.ToString("dddd h:mm tt");
                return t.ToString("ddd d MMM, h:mm tt");
            }

            void LoadThumbs(List<FileInfo> list)
            {
                var todo = list.Where(f => { lock (thumbs) { KeyValuePair<long, Bitmap> t; return !thumbs.TryGetValue(f.FullName, out t) || t.Key != f.LastWriteTimeUtc.Ticks; } }).ToList();
                if (todo.Count == 0) return;
                int w = ThumbW, h = ThumbH;
                var th = new Thread(() =>
                {
                    lock (loadLock)
                        foreach (var f in todo)
                        {
                            if (owner.closed) return;
                            try
                            {
                                Bitmap t;
                                using (var b = App.Load(f.FullName)) t = Fit(b, w, h, true);
                                lock (thumbs)
                                {
                                    KeyValuePair<long, Bitmap> old;
                                    if (thumbs.TryGetValue(f.FullName, out old) && old.Value != null) old.Value.Dispose();
                                    thumbs[f.FullName] = new KeyValuePair<long, Bitmap>(f.LastWriteTimeUtc.Ticks, t);
                                }
                                if (!owner.closed && IsHandleCreated) BeginInvoke((Action)Invalidate);
                            }
                            catch { }
                        }
                });
                th.IsBackground = true; th.Priority = ThreadPriority.BelowNormal; th.Start();
            }

            // Shrink into w x h. box=true: a fixed box with a backdrop; otherwise just the picture's own shape.
            // Very tall pictures (scrolling captures) show their top part.
            static Bitmap Fit(Bitmap b, int w, int h, bool box)
            {
                float s = Math.Min(1f, Math.Min((float)w / b.Width, (float)h / b.Height));
                var src = new Rectangle(0, 0, b.Width, b.Height);
                if (b.Height > b.Width * 1.6f) { s = Math.Min(1f, (float)w / b.Width); src.Height = Math.Min(b.Height, (int)(h / s)); }
                int dw = Math.Max(1, (int)(src.Width * s)), dh = Math.Max(1, (int)(src.Height * s));
                var t = new Bitmap(box ? w : dw, box ? h : dh, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(t))
                {
                    g.Clear(Color.FromArgb(44, 44, 50));
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(b, new Rectangle((t.Width - dw) / 2, (t.Height - dh) / 2, dw, dh), src, GraphicsUnit.Pixel);
                }
                return t;
            }

            Rectangle ThumbRect(Row r) { return new Rectangle(Pad, r.Y + AutoScrollPosition.Y, ThumbW, ThumbH); }
            Rectangle StarRect(Row r) { var t = ThumbRect(r); int s = StarSize; return new Rectangle(t.Right - s - 3, t.Top + 3, s, s); }

            int HitTest(Point p)
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    if (rows[i].File == null) continue;
                    var r = ThumbRect(rows[i]); r.Height = rows[i].H - 4;
                    if (r.Contains(p)) return i;
                }
                return -1;
            }

            static void DrawStar(Graphics g, Rectangle r, bool on, bool hover)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var bg = new SolidBrush(Color.FromArgb(150, 20, 20, 24))) g.FillEllipse(bg, r);
                var inner = r; inner.Inflate(-r.Width / 6, -r.Height / 6);
                using (var path = Draw.Outline(Tool.Star, inner))
                {
                    if (on) using (var b = new SolidBrush(Color.FromArgb(255, 214, 0))) g.FillPath(b, path);
                    else using (var p = new Pen(Color.FromArgb(hover ? 255 : 170, 235, 235, 240), 1.4f * App.Scale)) g.DrawPath(p, path);
                }
                g.SmoothingMode = SmoothingMode.Default;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(BackColor);
                for (int i = 0; i < rows.Count; i++)
                {
                    var row = rows[i];
                    int top = row.Y + AutoScrollPosition.Y;
                    if (top + row.H < 0 || top > ClientSize.Height) continue;
                    if (row.Header != null)
                    {
                        var hc = row.Header == "Starred" ? Color.FromArgb(240, 200, 60) : Color.FromArgb(130, 170, 210);
                        TextRenderer.DrawText(g, row.Header.ToUpperInvariant(), headFont, new Rectangle(Pad, top, ThumbW, row.H), hc, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                        continue;
                    }
                    string p = row.File.FullName;
                    var r = ThumbRect(row);
                    Bitmap t = null;
                    lock (thumbs) { KeyValuePair<long, Bitmap> kv; if (thumbs.TryGetValue(p, out kv)) t = kv.Value; }
                    if (t != null) g.DrawImage(t, r);
                    else using (var b = new SolidBrush(Color.FromArgb(44, 44, 50))) g.FillRectangle(b, r);
                    bool cur = Current != null && string.Equals(Current, p, StringComparison.OrdinalIgnoreCase);
                    bool picked = sel.Contains(p);
                    if (picked)
                    {
                        using (var b = new SolidBrush(Color.FromArgb(70, 0, 150, 255))) g.FillRectangle(b, r);
                        int cs = (int)(18 * App.Scale);
                        var c = new Rectangle(r.X + 4, r.Y + 4, cs, cs);
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        using (var b = new SolidBrush(Color.FromArgb(0, 140, 230))) g.FillEllipse(b, c);
                        using (var pen = new Pen(Color.White, 2f * App.Scale) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            g.DrawLines(pen, new[] { new PointF(c.X + cs * 0.27f, c.Y + cs * 0.52f), new PointF(c.X + cs * 0.44f, c.Y + cs * 0.7f), new PointF(c.X + cs * 0.75f, c.Y + cs * 0.33f) });
                        g.SmoothingMode = SmoothingMode.Default;
                    }
                    if (cur || i == hot || picked)
                        using (var pen = new Pen(cur || picked ? Color.FromArgb(0, 150, 255) : Color.FromArgb(120, 120, 130), cur ? 3f : picked ? 2f : 1.5f))
                        { var rr = r; rr.Inflate(1, 1); g.DrawRectangle(pen, rr); }
                    bool starred = Starred.Has(p);
                    if (starred || i == hot) DrawStar(g, StarRect(row), starred, i == hot);
                    string title = Library.TitleFor(p);
                    int lh = (int)(16 * App.Scale);
                    var lineFlags = TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
                    if (title != null)
                    {
                        TextRenderer.DrawText(g, title, titleFont, new Rectangle(r.X, r.Bottom + 3, r.Width, lh), cur ? Color.FromArgb(150, 215, 255) : Color.FromArgb(225, 225, 230), lineFlags);
                        TextRenderer.DrawText(g, Label(row.File.LastWriteTime, row.Group), labelFont, new Rectangle(r.X, r.Bottom + 3 + lh, r.Width, lh), Color.FromArgb(140, 140, 150), lineFlags);
                    }
                    else
                        TextRenderer.DrawText(g, Label(row.File.LastWriteTime, row.Group), labelFont, new Rectangle(r.X, r.Bottom + 3, r.Width, lh),
                            cur ? Color.FromArgb(120, 200, 255) : Color.FromArgb(160, 160, 168), lineFlags);
                }
                if (rows.Count == 0)
                    TextRenderer.DrawText(g, searching ? "Nothing matches. Try fewer words, or a day like “Monday”." : "Your captures will show up here.",
                        labelFont, new Rectangle(Pad, Pad, ThumbW, 80), Color.FromArgb(150, 150, 158), TextFormatFlags.WordBreak | TextFormatFlags.HorizontalCenter);
                if (sel.Count > 1)
                {
                    var bar = new Rectangle(0, ClientSize.Height - (int)(26 * App.Scale), ClientSize.Width, (int)(26 * App.Scale));
                    using (var b = new SolidBrush(Color.FromArgb(0, 90, 160))) g.FillRectangle(b, bar);
                    TextRenderer.DrawText(g, sel.Count + " picked  ·  drag, Del, or Esc to clear", labelFont, bar, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                }
            }

            protected override void OnScroll(ScrollEventArgs se) { base.OnScroll(se); HidePreview(); Invalidate(); }
            protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); HidePreview(); Invalidate(); }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                HidePreview(); hoverTimer.Stop();
                down = HitTest(e.Location); downAt = e.Location; dragged = false;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (e.Button == MouseButtons.Left && down >= 0 && !dragged)
                {
                    var ds = SystemInformation.DragSize;
                    if (Math.Abs(e.X - downAt.X) > ds.Width || Math.Abs(e.Y - downAt.Y) > ds.Height)
                    {
                        dragged = true;
                        var paths = TargetsFor(rows[down].File.FullName);
                        foreach (var p in paths) Use(p);   // marks on the picture being edited are saved first, so the file has them
                        var data = new DataObject();
                        data.SetData(DataFormats.FileDrop, paths.ToArray());
                        try { DoDragDrop(data, DragDropEffects.Copy); } catch (Exception ex) { App.Log("drag: " + ex.Message); }
                        down = -1;
                        return;
                    }
                }
                int h = HitTest(e.Location);
                bool onStar = h >= 0 && StarRect(rows[h]).Contains(e.Location);
                Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
                if (h != hot)
                {
                    hot = h; Invalidate();
                    HidePreview(); hoverTimer.Stop();
                    if (h >= 0 && e.Button == MouseButtons.None) hoverTimer.Start();
                    tip.SetToolTip(this, h >= 0 ? rows[h].File.Name + "\nClick: edit  ·  Ctrl/Shift-click: pick several  ·  drag out to share  ·  Del: delete  ·  ☆: star" : null);
                }
                else if (onStar) Cursor = Cursors.Hand;
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                hoverTimer.Stop(); HidePreview();
                if (hot != -1) { hot = -1; Invalidate(); }
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                int i = HitTest(e.Location);
                if (e.Button == MouseButtons.Left && !dragged && i >= 0 && i == down)
                {
                    string p = rows[i].File.FullName;
                    if (StarRect(rows[i]).Contains(e.Location)) { Starred.Toggle(p); owner.Reload(true); }
                    else if ((ModifierKeys & Keys.Control) != 0) { if (!sel.Remove(p)) sel.Add(p); anchor = p; Invalidate(); }
                    else if ((ModifierKeys & Keys.Shift) != 0)
                    {
                        var o = Order;
                        int a = o.FindIndex(x => string.Equals(x, anchor ?? Current, StringComparison.OrdinalIgnoreCase)), b = o.IndexOf(p);
                        if (a < 0) a = b;
                        sel.Clear();
                        for (int k = Math.Min(a, b); k <= Math.Max(a, b); k++) sel.Add(o[k]);
                        Invalidate();
                    }
                    else { sel.Clear(); anchor = p; Invalidate(); if (owner.Pick != null) owner.Pick(p); }
                }
                else if (e.Button == MouseButtons.Right && i >= 0)
                {
                    menuPath = rows[i].File.FullName;
                    menuTargets = TargetsFor(menuPath);
                    int n = menuTargets.Count;
                    miCopy.Text = n > 1 ? "Copy " + n + " files" : "Copy picture";
                    miDelete.Text = n > 1 ? "Delete " + n + " captures" : "Delete";
                    miStar.Text = Starred.Has(menuPath) ? "Unstar" : "Star (keep at the top)";
                    miCombine.Visible = n > 1;
                    miCombine.Text = "Combine " + n + " into one picture";
                    menu.Show(this, e.Location);
                }
                down = -1;
            }

            // ---- bigger look on hover
            void StartPreview()
            {
                if (hot < 0 || hot >= rows.Count || rows[hot].File == null || MouseButtons != MouseButtons.None) return;
                string p = rows[hot].File.FullName;
                previewPath = p;
                int maxW = (int)(520 * App.Scale), maxH = (int)(380 * App.Scale);
                var th = new Thread(() =>
                {
                    try
                    {
                        Bitmap pic;
                        using (var b = App.Load(p)) pic = Fit(b, maxW, maxH, false);
                        BeginInvoke((Action)(() =>
                        {
                            if (owner.closed || previewPath != p || HotPath != p) { pic.Dispose(); return; }
                            if (preview == null || preview.IsDisposed) preview = new PreviewForm();
                            var r = RectangleToScreen(ThumbRect(rows[hot]));
                            preview.ShowPic(pic, r);
                        }));
                    }
                    catch { }
                });
                th.IsBackground = true; th.Start();
            }

            public void HidePreview()
            {
                previewPath = null;
                if (preview != null && !preview.IsDisposed && preview.Visible) preview.Hide();
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) { menu.Dispose(); tip.Dispose(); hoverTimer.Dispose(); if (preview != null) preview.Dispose(); }
                base.Dispose(disposing);
            }
        }
    }

    // ------------------------------------------------------------------ F1: every shortcut on one sheet
    class ShortcutsForm : Form
    {
        static readonly string[][] Groups = {
            new[] { "Tools",
                "V|Select / move / resize", "A|Arrow", "Shift+A|Curved arrow", "D|Pen", "E|Eraser", "R|Box", "O|Oval", "S|Star", "L|Line", "F|Filled shapes on/off",
                "K|Callout bubble", "T|Text", "N|Numbered steps", "P|Stamp (✔ ✘ ⚠ ★ ? i NEW)", "H|Highlighter",
                "M|Magnifier callout", "G|Spotlight", "B|Blur an area", "Shift+B|Blur all text", "Ctrl+Shift+B|Blur private details", "C|Crop",
                "1 – 8|Pick a colour", "Shift (while drawing)|Squares, circles, 45° lines" },
            new[] { "View",
                "+  /  −|Zoom in / out (Ctrl too)", "Ctrl+mouse wheel|Zoom toward the pointer", "Ctrl+1|Actual size (100%)", "Ctrl+0|Fit in the window",
                "Space+drag|Move around", "Middle-drag|Move around", "Ctrl+G|Show / hide the grid", "F9|Show / hide Recent", "Alt+↑ / Alt+↓|Newer / older capture",
                "F1|This sheet" },
            new[] { "Picture",
                "Ctrl+Z / Ctrl+Y|Undo / redo", "Delete|Remove the selected shape", "Arrow keys|Nudge it (Shift: 10 px)", "Ctrl+C|Copy",
                "Ctrl+Shift+C|Copy the text", "Ctrl+P|Pin on top", "Ctrl+R|Rotate right (Shift: left)", "Ctrl+Shift+S|Resize picture or canvas", "Ctrl+S|Save a copy as…", "Ctrl+Enter|Save, copy, close",
                "Esc|Step back (closes last)", "Recent: Del|Delete (with Undo)", "Recent: Ctrl/Shift-click|Pick several" },
            new[] { "Capturing (after the hotkey)",
                "Drag|An area", "Click|A window", "Space|The whole screen", "R|The last area again", "T|Copy text instead",
                "P|Pin instead", "S|Scroll by hand", "V|Record a video or GIF", "X|Crosshair on / off", "G|Grid on / off", "Esc|Cancel" },
        };

        public static void Open(Form owner)
        {
            var f = Application.OpenForms.OfType<ShortcutsForm>().FirstOrDefault();
            if (f != null) { f.Close(); return; }   // F1 again closes it
            new ShortcutsForm(owner).Show(owner);
        }
        public static ShortcutsForm ForTest() { return new ShortcutsForm(null); }

        Font head = new Font("Segoe UI Semibold", 11f), key = new Font("Segoe UI Semibold", 9.5f), text = new Font("Segoe UI", 9.5f), title = new Font("Segoe UI Semibold", 14f);

        ShortcutsForm(Form owner)
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; KeyPreview = true;
            BackColor = Color.FromArgb(28, 28, 32); DoubleBuffered = true;
            int colW = (int)(330 * App.Scale), rowH = (int)(23 * App.Scale), pad = (int)(22 * App.Scale);
            int rows = Math.Max(Groups[0].Length, Groups[1].Length + Groups[2].Length + 1);
            int h = pad * 2 + (int)(40 * App.Scale) + (rows + 1) * rowH;
            int w = pad * 2 + colW * 3;
            var wa = owner != null ? Screen.FromControl(owner).WorkingArea : Screen.PrimaryScreen.WorkingArea;
            var c = owner != null ? new Point(owner.Left + owner.Width / 2, owner.Top + owner.Height / 2) : new Point(wa.X + wa.Width / 2, wa.Y + wa.Height / 2);
            Bounds = new Rectangle(Math.Max(wa.X, c.X - w / 2), Math.Max(wa.Y, c.Y - h / 2), Math.Min(w, wa.Width), Math.Min(h, wa.Height));
            KeyDown += delegate { Close(); };
            MouseDown += delegate { Close(); };
            Deactivate += delegate { Close(); };
        }

        protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ClassStyle |= 0x20000; return cp; } }   // drop shadow

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int colW = (int)(330 * App.Scale), rowH = (int)(23 * App.Scale), pad = (int)(22 * App.Scale), keyW = (int)(130 * App.Scale);
            using (var p = new Pen(Color.FromArgb(0, 140, 230))) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            TextRenderer.DrawText(g, "Pixquill keyboard shortcuts", title, new Point(pad, pad - 4), Color.White);
            TextRenderer.DrawText(g, "any key or click closes this", text, new Rectangle(0, pad, Width - pad, rowH), Color.FromArgb(140, 140, 150), TextFormatFlags.Right);
            int top = pad + (int)(40 * App.Scale);
            // column 1: tools; column 2: view then picture; column 3: capturing
            DrawGroup(g, Groups[0], pad, top, keyW, colW, rowH);
            int y2 = DrawGroup(g, Groups[1], pad + colW, top, keyW, colW, rowH);
            DrawGroup(g, Groups[2], pad + colW, y2 + rowH / 2, keyW, colW, rowH);
            DrawGroup(g, Groups[3], pad + colW * 2, top, keyW, colW, rowH);
        }

        int DrawGroup(Graphics g, string[] grp, int x, int y, int keyW, int colW, int rowH)
        {
            TextRenderer.DrawText(g, grp[0].ToUpperInvariant(), head, new Point(x, y), Color.FromArgb(120, 190, 255));
            y += rowH + 2;
            foreach (var line in grp.Skip(1))
            {
                var parts = line.Split('|');
                TextRenderer.DrawText(g, parts[0], key, new Rectangle(x, y, keyW - 8, rowH), Color.FromArgb(255, 214, 90), TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, parts[1], text, new Rectangle(x + keyW, y, colW - keyW - 10, rowH), Color.FromArgb(225, 225, 230), TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                y += rowH;
            }
            return y;
        }
    }

    // ------------------------------------------------------------------ welcome / about
    // ------------------------------------------------------------------ practice: a made-up picture plus a checklist that ticks itself
    static class Practice
    {
        public static Editor Open()
        {
            var scr = Screen.FromPoint(Cursor.Position).Bounds;
            var ed = new Editor(Picture(), Path.Combine(Path.GetTempPath(), "Pixquill practice.png"), scr,
                "Practice picture  ·  nothing here is saved") { NoSave = true };
            ed.Text = "Pixquill – practice";
            ed.AttachPractice(new PracticePanel());
            ed.Show();
            return ed;
        }

        // A made-up order screen with things worth pointing at, boxing and hiding.
        public static Bitmap Picture()
        {
            var b = new Bitmap(900, 560, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(b))
            using (var title = new Font("Segoe UI Semibold", 15f))
            using (var label = new Font("Segoe UI", 13f))
            using (var value = new Font("Segoe UI Semibold", 14f))
            using (var big = new Font("Segoe UI Semibold", 22f))
            using (var line = new Pen(Color.FromArgb(222, 226, 232)))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                g.Clear(Color.FromArgb(236, 239, 244));
                var win = new Rectangle(36, 28, 828, 504);
                using (var sh = new SolidBrush(Color.FromArgb(30, 0, 0, 0))) g.FillRectangle(sh, win.X + 3, win.Y + 5, win.Width, win.Height);
                g.FillRectangle(Brushes.White, win); g.DrawRectangle(line, win);
                using (var tb = new SolidBrush(Color.FromArgb(28, 48, 84))) g.FillRectangle(tb, win.X, win.Y, win.Width, 46);
                TextRenderer.DrawText(g, "Maple Street Supply  –  Order details", title, new Point(win.X + 18, win.Y + 12), Color.White);
                var dim = Color.FromArgb(96, 104, 118); var ink = Color.FromArgb(28, 32, 40);
                int x = win.X + 28, y = win.Y + 72;
                TextRenderer.DrawText(g, "Order number", label, new Point(x, y), dim);
                TextRenderer.DrawText(g, "48213", big, new Point(x, y + 18), ink);
                y += 74;
                string[,] rows = { { "Customer", "Sam Rivera" }, { "Phone", "(555) 014-2297" }, { "Email", "sam.rivera@example.com" }, { "Status", "Ships Friday" } };
                for (int i = 0; i < rows.GetLength(0); i++)
                {
                    TextRenderer.DrawText(g, rows[i, 0], label, new Point(x, y), dim);
                    TextRenderer.DrawText(g, rows[i, 1], value, new Point(x + 110, y - 2), i == 3 ? Color.FromArgb(22, 128, 60) : ink);
                    g.DrawLine(line, x, y + 34, x + 360, y + 34);
                    y += 50;
                }
                TextRenderer.DrawText(g, "Notes", label, new Point(x, y + 6), dim);
                using (var nb = new Pen(Color.FromArgb(200, 206, 214)) { DashStyle = DashStyle.Dash }) g.DrawRectangle(nb, x, y + 28, 360, 70);
                // items
                var box = new Rectangle(win.X + 430, win.Y + 72, 370, 250);
                using (var fb = new SolidBrush(Color.FromArgb(247, 248, 251))) g.FillRectangle(fb, box);
                g.DrawRectangle(line, box);
                TextRenderer.DrawText(g, "Items", value, new Point(box.X + 16, box.Y + 12), ink);
                string[,] items = { { "Paper towels, case of 12", "2", "$38.00" }, { "Hand soap refill, 1 gal", "3", "$41.85" }, { "Nitrile gloves, box of 100", "4", "$47.96" } };
                int iy = box.Y + 50;
                for (int i = 0; i < items.GetLength(0); i++)
                {
                    TextRenderer.DrawText(g, items[i, 0], label, new Point(box.X + 16, iy), ink);
                    TextRenderer.DrawText(g, "× " + items[i, 1], label, new Point(box.X + 236, iy), dim);
                    TextRenderer.DrawText(g, items[i, 2], label, new Rectangle(box.X + 270, iy, 84, 22), ink, TextFormatFlags.Right);
                    iy += 40;
                }
                g.DrawLine(line, box.X + 16, iy, box.Right - 16, iy);
                TextRenderer.DrawText(g, "Total", value, new Point(box.X + 16, iy + 14), ink);
                TextRenderer.DrawText(g, "$127.81", value, new Rectangle(box.X + 250, iy + 14, 104, 26), ink, TextFormatFlags.Right);
                // buttons
                var cancel = new Rectangle(win.Right - 252, win.Bottom - 64, 106, 40);
                var save = new Rectangle(win.Right - 134, win.Bottom - 64, 106, 40);
                using (var cb = new SolidBrush(Color.FromArgb(232, 235, 240))) g.FillRectangle(cb, cancel);
                using (var sb = new SolidBrush(Color.FromArgb(214, 48, 49))) g.FillRectangle(sb, save);
                TextRenderer.DrawText(g, "Cancel", value, cancel, ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                TextRenderer.DrawText(g, "Save", value, save, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            return b;
        }
    }

    // The checklist beside the practice picture. Steps can be done in any order; once ticked they stay ticked.
    class PracticePanel : Control
    {
        class Step { public string Title, How; public Func<Doc, PracticePanel, bool> Test; public bool Ticked; }
        public bool Undid, Redid;
        readonly List<Step> steps = new List<Step>();
        readonly Font head = new Font("Segoe UI Semibold", 13f), bold = new Font("Segoe UI Semibold", 10f), body = new Font("Segoe UI", 9.25f);
        Rectangle closeRect;

        public PracticePanel()
        {
            Dock = DockStyle.Left; Width = (int)(292 * App.Scale);
            BackColor = Color.FromArgb(32, 32, 37); ForeColor = Color.White;
            DoubleBuffered = true; Cursor = Cursors.Default;
            Add("Point with an arrow", "Press A and drag to the red Save button.", (d, p) => d.Shapes.Any(s => s.Kind == Tool.Arrow));
            Add("Draw a box", "Press R and drag around the order number.", (d, p) => d.Shapes.Any(s => s.Kind == Tool.Box));
            Add("Number the steps", "Press N and click three places.", (d, p) => d.Shapes.Count(s => s.Kind == Tool.Step) >= 3);
            Add("Write a note", "Press T, click in Notes and type. Enter ends it.", (d, p) => d.Shapes.Any(s => s.Kind == Tool.Text && !string.IsNullOrEmpty(s.Text)));
            Add("Hide private details", "Press B and drag over the phone number.", (d, p) => d.Shapes.Any(s => s.Kind == Tool.Blur));
            Add("Highlight", "Press H and drag across \"Ships Friday\".", (d, p) => d.Shapes.Any(s => s.Kind == Tool.Highlight));
            Add("Bend the arrow", "Press V, click your arrow, drag the dot in its middle.", (d, p) => d.Shapes.Any(s => (s.Kind == Tool.Arrow || s.Kind == Tool.Line) && s.Bent));
            Add("Undo and redo", "Ctrl+Z takes back the last mark, Ctrl+Y brings it back.", (d, p) => p.Undid && p.Redid);
        }

        void Add(string t, string h, Func<Doc, PracticePanel, bool> test) { steps.Add(new Step { Title = t, How = h, Test = test }); }

        public int DoneCount { get { return steps.Count(s => s.Ticked); } }
        public bool AllDone { get { return steps.All(s => s.Ticked); } }

        public void Check(Doc d)
        {
            bool changed = false;
            foreach (var s in steps)
                if (!s.Ticked && s.Test(d, this)) { s.Ticked = true; changed = true; }
            if (changed) Invalidate();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (closeRect.Contains(e.Location)) { var ed = FindForm() as Editor; Visible = false; if (ed != null) ed.Practice = null; }
        }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); Cursor = closeRect.Contains(e.Location) ? Cursors.Hand : Cursors.Default; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            float k = App.Scale; int pad = (int)(16 * k), w = Width - pad * 2, y = (int)(14 * k);
            TextRenderer.DrawText(g, "Practice", head, new Point(pad, y), Color.White);
            closeRect = new Rectangle(Width - (int)(34 * k), y, (int)(22 * k), (int)(22 * k));
            using (var p = new Pen(Color.FromArgb(150, 150, 160), 1.6f * k))
            {
                int c = (int)(6 * k);
                g.DrawLine(p, closeRect.X + c, closeRect.Y + c, closeRect.Right - c, closeRect.Bottom - c);
                g.DrawLine(p, closeRect.Right - c, closeRect.Y + c, closeRect.X + c, closeRect.Bottom - c);
            }
            y += head.Height + (int)(4 * k);
            string sub = AllDone
                ? "All done! Ctrl+C copies the picture, Ctrl+P pins it and F1 lists every shortcut. Close this window when you're ready."
                : DoneCount + " of " + steps.Count + " done  ·  any order  ·  each one ticks itself";
            var subColor = AllDone ? Color.FromArgb(120, 220, 150) : Color.FromArgb(160, 160, 170);
            var sz = TextRenderer.MeasureText(g, sub, body, new Size(w, 1000), TextFormatFlags.WordBreak);
            TextRenderer.DrawText(g, sub, body, new Rectangle(pad, y, w, sz.Height), subColor, TextFormatFlags.WordBreak);
            y += sz.Height + (int)(14 * k);
            int dot = (int)(18 * k), tx = pad + dot + (int)(10 * k), tw = Width - tx - pad;
            Step current = steps.FirstOrDefault(s => !s.Ticked);
            foreach (var s in steps)
            {
                var r = new Rectangle(pad, y + (int)(1 * k), dot, dot);
                if (s.Ticked)
                {
                    using (var br = new SolidBrush(Color.FromArgb(46, 160, 90))) g.FillEllipse(br, r);
                    using (var p = new Pen(Color.White, 2f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                        g.DrawLines(p, new[] { new PointF(r.X + r.Width * 0.27f, r.Y + r.Height * 0.52f), new PointF(r.X + r.Width * 0.45f, r.Y + r.Height * 0.7f), new PointF(r.X + r.Width * 0.75f, r.Y + r.Height * 0.32f) });
                }
                else using (var p = new Pen(s == current ? Color.FromArgb(0, 150, 230) : Color.FromArgb(90, 90, 100), 2f * k)) g.DrawEllipse(p, r);
                var tc = s.Ticked ? Color.FromArgb(150, 150, 158) : s == current ? Color.White : Color.FromArgb(215, 215, 222);
                TextRenderer.DrawText(g, s.Title, bold, new Point(tx, y), tc);
                y += bold.Height + (int)(2 * k);
                if (!s.Ticked)   // done steps shrink to their title so the list always fits
                {
                    var hs = TextRenderer.MeasureText(g, s.How, body, new Size(tw, 1000), TextFormatFlags.WordBreak);
                    TextRenderer.DrawText(g, s.How, body, new Rectangle(tx, y, tw, hs.Height), Color.FromArgb(170, 170, 180), TextFormatFlags.WordBreak);
                    y += hs.Height;
                }
                y += (int)(9 * k);
            }
        }
    }

    class WelcomeForm : Form
    {
        public static Action CaptureNow;
        static WelcomeForm instance;

        public static void Open()
        {
            if (instance == null || instance.IsDisposed) { instance = new WelcomeForm(); instance.Show(); }
            else instance.Activate();
        }
        public static WelcomeForm ForTest() { return new WelcomeForm(); }

        WelcomeForm()
        {
            Text = "Welcome to Pixquill"; Icon = App.AppIcon;
            BackColor = Color.FromArgb(24, 24, 27); ForeColor = Color.FromArgb(230, 230, 235);
            Font = new Font("Segoe UI", 10f);
            FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen; KeyPreview = true;
            int W = (int)(640 * App.Scale);
            var banner = App.Art("welcome");
            int bh = banner != null ? W * banner.Height / banner.Width : 0;
            if (banner != null) Controls.Add(new PictureBox { Image = banner, SizeMode = PictureBoxSizeMode.Zoom, Bounds = new Rectangle(0, 0, W, bh), BackColor = Color.FromArgb(255, banner.GetPixel(banner.Width / 2, 2)) });
            int pad = (int)(24 * App.Scale), y = bh + pad;
            var title = new Label { Text = "Welcome to the Pixquill beta", Font = new Font("Segoe UI Semibold", 15f), AutoSize = true, Location = new Point(pad, y), ForeColor = Color.White };
            Controls.Add(title);
            y += title.PreferredHeight + (int)(8 * App.Scale);
            string[] lines = {
                "Press " + Settings.Current.Hotkey + " anywhere to capture: drag an area, click a window, or press Space for the whole screen.",
                "Mark it up with arrows, boxes, numbered steps, callouts and blur, copy the words out of it, or pin it on top of everything.",
                "Pixquill lives in the tray by the clock. Click its icon to capture; right-click it for the library, settings and more.",
                "This is a beta: things may change and you may find bugs. Keep your own copy of anything important." };
            foreach (var s in lines)
            {
                var l = new Label { Text = "•  " + s, AutoSize = false, Font = Font, Location = new Point(pad, y), Width = W - pad * 2, ForeColor = Color.FromArgb(200, 200, 208) };
                l.Height = TextRenderer.MeasureText(l.Text, l.Font, new Size(l.Width, 1000), TextFormatFlags.WordBreak).Height + 2;
                Controls.Add(l); y += l.Height + (int)(6 * App.Scale);
            }
            y += (int)(10 * App.Scale);
            int gap = (int)(10 * App.Scale), bw = (W - pad * 2 - gap * 2) / 3, bhgt = (int)(36 * App.Scale);
            var go = new Button { Text = "Take a screenshot", FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(0, 120, 212), ForeColor = Color.White, Bounds = new Rectangle(pad, y, bw, bhgt) };
            var practice = new Button { Text = "Practice (2 minutes)", FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(46, 120, 76), ForeColor = Color.White, Bounds = new Rectangle(pad + bw + gap, y, bw, bhgt) };
            var close = new Button { Text = "Close", FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(50, 50, 56), ForeColor = Color.White, Bounds = new Rectangle(pad + (bw + gap) * 2, y, bw, bhgt) };
            go.FlatAppearance.BorderSize = 0; practice.FlatAppearance.BorderSize = 0; close.FlatAppearance.BorderSize = 0;
            go.Click += delegate { Close(); if (CaptureNow != null) CaptureNow(); };
            practice.Click += delegate { Close(); Practice.Open(); };
            close.Click += delegate { Close(); };
            Controls.Add(go); Controls.Add(practice); Controls.Add(close);
            AcceptButton = go; CancelButton = close;
            y += bhgt + (int)(12 * App.Scale);
            var ver = new Label { Text = "Version " + App.VersionLabel + "  ·  free (MIT)  ·  Practice is also in the tray menu", AutoSize = true, Font = new Font("Segoe UI", 8.5f), ForeColor = Color.FromArgb(120, 120, 128), Location = new Point(pad, y) };
            Controls.Add(ver);
            // maker's mark: the Pierce Productions wordmark, bottom right, level with the version line
            var maker = App.Art("pierce-word");
            if (maker != null)
            {
                int mh = (int)(20 * App.Scale), mw = maker.Width * mh / maker.Height;
                var mp = new PictureBox { Image = maker, SizeMode = PictureBoxSizeMode.Zoom, BackColor = BackColor,
                    Bounds = new Rectangle(W - pad - mw, y + ver.PreferredHeight - mh + (int)(2 * App.Scale), mw, mh) };
                new ToolTip().SetToolTip(mp, "Made by Pierce Productions");
                Controls.Add(mp);
            }
            ClientSize = new Size(W, y + ver.PreferredHeight + pad);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int on = 1;
            try { Native.DwmSetWindowAttribute(Handle, 20, ref on, 4); } catch { }
        }
    }

    // ------------------------------------------------------------------ the little "snap!" burst after a save-only capture
    class FlashForm : Form
    {
        [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref Point pos, ref Size size, IntPtr src, ref Point srcPos, int key, ref Blend blend, int flags);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct Blend { public byte Op, Flags, Alpha, Format; }

        Bitmap art; Point center; int side; DateTime start;
        System.Windows.Forms.Timer timer;
        const double Ms = 520;

        public static void Flash(Rectangle screenRect)
        {
            var a = App.Art("flash");
            if (a == null) return;
            try { new FlashForm(a, new Point(screenRect.X + screenRect.Width / 2, screenRect.Y + screenRect.Height / 2)).Show(); }
            catch (Exception ex) { App.Log("flash: " + ex.Message); }
        }

        FlashForm(Bitmap a, Point c)
        {
            art = a; center = c; side = (int)(170 * App.Scale);
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(c.X - side / 2, c.Y - side / 2, side, side);
            timer = new System.Windows.Forms.Timer { Interval = 15 };
            timer.Tick += delegate { Frame(); };
        }

        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= 0x80000 | 0x20 | 0x80 | 0x8 | 0x08000000; return cp; }   // layered, click-through, tool, topmost, no-activate
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override void OnShown(EventArgs e) { base.OnShown(e); start = DateTime.Now; Frame(); timer.Start(); }

        // Draws one frame of the burst: grows quickly, then fades.
        public static Bitmap Render(Bitmap art, int side, double p)
        {
            double grow = 1 - Math.Pow(1 - Math.Min(1, p / 0.45), 3);
            float s = (float)(0.55 + 0.45 * grow);
            var b = new Bitmap(side, side, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                int w = (int)(side * s);
                g.DrawImage(art, new Rectangle((side - w) / 2, (side - w) / 2, w, w));
            }
            return b;
        }

        void Frame()
        {
            double p = (DateTime.Now - start).TotalMilliseconds / Ms;
            if (p >= 1) { timer.Stop(); Close(); return; }
            double alpha = p < 0.35 ? 1 : 1 - (p - 0.35) / 0.65;
            using (var b = Render(art, side, p))
            {
                IntPtr screen = Native.GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen), hb = b.GetHbitmap(Color.FromArgb(0)), old = SelectObject(mem, hb);
                try
                {
                    var pos = Location; var size = new Size(side, side); var zero = Point.Empty;
                    var bl = new Blend { Op = 0, Flags = 0, Alpha = (byte)Math.Max(0, Math.Min(255, alpha * 255)), Format = 1 };
                    UpdateLayeredWindow(Handle, screen, ref pos, ref size, mem, ref zero, 0, ref bl, 2);
                }
                finally { SelectObject(mem, old); DeleteObject(hb); DeleteDC(mem); Native.ReleaseDC(IntPtr.Zero, screen); }
            }
        }

        protected override void Dispose(bool disposing) { if (disposing && timer != null) timer.Dispose(); base.Dispose(disposing); }
    }

    class DarkRenderer : ToolStripProfessionalRenderer
    {
        public DarkRenderer() : base(new DarkColors()) { RoundedEdges = false; }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Color.FromArgb(230, 230, 235) : Color.FromArgb(120, 120, 125);
            base.OnRenderItemText(e);
        }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Color.FromArgb(200, 200, 205);
            base.OnRenderArrow(e);
        }
    }

    // ------------------------------------------------------------------ capture overlay
    class Overlay : Form
    {
        Bitmap shot, dim;
        Rectangle virt;
        List<Rectangle> wins;
        Point mouse = new Point(-10000, -10000), downAt;
        bool down, moved;
        Rectangle sel, hover, hintMon;
        public Rectangle Result = Rectangle.Empty;   // in shot (client) coordinates
        Font small = new Font("Segoe UI", 9f), labelFont = new Font("Segoe UI Semibold", 9.5f), hintFont = new Font("Segoe UI", 11f);
        public bool TextMode, PinMode, ScrollMode, AutoScrollPage, VideoMode;
        public bool Crosshair = Settings.Current.Crosshair, Grid = Settings.Current.CaptureGrid;
        public Rectangle LastArea = Rectangle.Empty;   // the last capture's area, in this picture's coordinates (R takes it again)
        string Hint
        {
            get
            {
                if (VideoMode) return "RECORD:  drag the area to record   ·   Click a window   ·   Space: whole screen   ·   V: back to picture   ·   Esc: cancel";
                if (ScrollMode) return "SCROLL BY HAND:  drag over the part that scrolls (or click a window), then scroll it yourself and click Done   ·   S: back   ·   Esc: cancel";
                if (TextMode) return "COPY TEXT:  drag over the text you want   \u00b7   Click a window   \u00b7   T: back to picture   \u00b7   Esc: cancel";
                if (PinMode) return "PIN:  drag the area to keep on top   \u00b7   Click a window   \u00b7   P: back to picture   \u00b7   Esc: cancel";
                return "Drag an area   \u00b7   Click a window   \u00b7   \u2193 on a window: whole scrolling page   \u00b7   Space: screen   \u00b7   T: text   \u00b7   P: pin   \u00b7   S: scroll by hand   \u00b7   V: video   \u00b7   R: last area again   \u00b7   X: crosshair   \u00b7   G: grid   \u00b7   Esc";
            }
        }
        Size hintSize;
        const int MagSrc = 15, MagZoom = 8;

        public Overlay(Bitmap shot, Rectangle virt, List<Rectangle> winsScreen, bool textMode)
        {
            this.shot = shot; this.virt = virt; TextMode = textMode;
            wins = new List<Rectangle>();
            foreach (var w in winsScreen) { var r = w; r.Offset(-virt.X, -virt.Y); wins.Add(r); }
            dim = new Bitmap(shot.Width, shot.Height, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(dim))
            {
                g.DrawImageUnscaled(shot, 0, 0);
                using (var b = new SolidBrush(Color.FromArgb(125, 0, 0, 0))) g.FillRectangle(b, 0, 0, dim.Width, dim.Height);
            }
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = virt;
            TopMost = true; ShowInTaskbar = false; KeyPreview = true;
            Cursor = Cursors.Cross; Text = "Pixquill capture";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
            var cur = Cursor.Position;
            hintMon = ToClient(Screen.FromPoint(cur).Bounds);
            MeasureHint();
            mouse = new Point(cur.X - virt.X, cur.Y - virt.Y);
            hover = WindowAt(mouse);
        }

        Rectangle ToClient(Rectangle screen) { screen.Offset(-virt.X, -virt.Y); return screen; }
        Rectangle MonitorAt(Point client) { return ToClient(Screen.FromPoint(new Point(client.X + virt.X, client.Y + virt.Y)).Bounds); }

        Rectangle WindowAt(Point p)
        {
            foreach (var r in wins) if (r.Contains(p)) return r;
            return MonitorAt(p);
        }

        Rectangle Highlight() { return down && moved ? sel : (down ? Rectangle.Empty : hover); }

        static Rectangle Span(Point a, Point b)
        {
            return Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X) + 1, Math.Max(a.Y, b.Y) + 1);
        }

        Rectangle LabelRect(Rectangle hi)
        {
            int w = 132, h = 24;
            int y = hi.Y - h - 6;
            if (y < MonitorAt(hi.Location).Y + 2) y = hi.Y + 6;
            return new Rectangle(hi.X, y, w, h);
        }

        Rectangle MagRect()
        {
            int size = MagSrc * MagZoom + 2, h = size + 24;
            var mon = MonitorAt(mouse);
            int x = mouse.X + 22, y = mouse.Y + 22;
            if (x + size > mon.Right) x = mouse.X - 22 - size;
            if (y + h > mon.Bottom) y = mouse.Y - 22 - h;
            return new Rectangle(x, y, size, h);
        }

        // smaller letters when the bar is wider than the monitor (small or scaled-up laptop screens)
        void MeasureHint()
        {
            for (float pt = 11f; ; pt -= 0.5f)
            {
                hintFont.Dispose(); hintFont = new Font("Segoe UI", pt);
                hintSize = TextRenderer.MeasureText(Hint, hintFont);
                if (hintSize.Width + 60 <= hintMon.Width || pt <= 7f) return;
            }
        }

        Rectangle HintRect()
        {
            int w = hintSize.Width + 36, h = hintSize.Height + 18;
            return new Rectangle(hintMon.X + (hintMon.Width - w) / 2, hintMon.Y + 28, w, h);
        }

        static IEnumerable<Rectangle> Edges(Rectangle r)
        {
            if (r.IsEmpty) yield break;
            r.Inflate(4, 4);
            yield return new Rectangle(r.X, r.Y, r.Width, 8);
            yield return new Rectangle(r.X, r.Bottom - 8, r.Width, 8);
            yield return new Rectangle(r.X, r.Y, 8, r.Height);
            yield return new Rectangle(r.Right - 8, r.Y, 8, r.Height);
        }

        void Refresh(Rectangle oldHi, Rectangle newHi, List<Rectangle> oldDecor)
        {
            var dirty = new List<Rectangle>(oldDecor);
            if (oldHi != newHi)
            {
                Rectangle a = oldHi, b = newHi;
                a.Inflate(4, 4); b.Inflate(4, 4);
                using (var reg = new Region(a))
                {
                    if (oldHi.IsEmpty) reg.MakeEmpty();
                    if (!newHi.IsEmpty) reg.Xor(b);
                    using (var m = new Matrix())
                        foreach (var rf in reg.GetRegionScans(m)) dirty.Add(Rectangle.Round(rf));
                }
                dirty.AddRange(Edges(oldHi));
                dirty.AddRange(Edges(newHi));
                if (!oldHi.IsEmpty) dirty.Add(LabelRect(oldHi));
            }
            dirty.AddRange(Decor());
            foreach (var r in dirty) { if (r.Width > 0 && r.Height > 0) Invalidate(r); }
            Update();
        }

        // the crosshair: across and down the monitor the pointer is on
        IEnumerable<Rectangle> CrossStrips(Point p)
        {
            if (p.X <= -10000) yield break;
            var mon = MonitorAt(p);
            yield return new Rectangle(mon.X, p.Y - 1, mon.Width, 3);
            yield return new Rectangle(p.X - 1, mon.Y, 3, mon.Height);
        }

        void PaintCrosshair(Graphics g)
        {
            var old = g.SmoothingMode; g.SmoothingMode = SmoothingMode.None;
            // a light line with a dark edge shows on any background
            using (var edge = new SolidBrush(Color.FromArgb(150, 0, 0, 0)))
            using (var line = new SolidBrush(Color.FromArgb(235, 255, 255, 255)))
            {
                foreach (var r in CrossStrips(mouse)) g.FillRectangle(edge, r);
                foreach (var r in CrossStrips(mouse)) g.FillRectangle(line, r.Height == 3 ? new Rectangle(r.X, r.Y + 1, r.Width, 1) : new Rectangle(r.X + 1, r.Y, 1, r.Height));
            }
            g.SmoothingMode = old;
        }

        void PaintGrid(Graphics g, Rectangle clip)
        {
            foreach (var scr in Screen.AllScreens)
            {
                var mon = ToClient(scr.Bounds);
                var part = Rectangle.Intersect(mon, clip);
                if (part.Width > 0 && part.Height > 0) App.DrawGrid(g, mon, part, 1f);
            }
        }

        List<Rectangle> Decor()
        {
            var l = new List<Rectangle>();
            var hi = Highlight();
            if (!hi.IsEmpty) { l.AddRange(Edges(hi)); l.Add(LabelRect(hi)); }
            var m = MagRect(); m.Inflate(2, 2); l.Add(m);
            l.Add(HintRect());
            // makes each mouse move redraw the whole monitor: about 7 ms at 2560 x 1440, quicker than strip by strip
            if (Crosshair) l.AddRange(CrossStrips(mouse));
            var a = ArrowRect(); if (!a.IsEmpty) { a.Inflate(4, 4); l.Add(a); }
            return l;
        }

        // Snagit-style scroll arrow at the bottom of the window under the mouse
        Rectangle ArrowRect()
        {
            if (down || TextMode || PinMode || VideoMode || !wins.Contains(hover) || hover.Height < 180 || hover.Width < 240) return Rectangle.Empty;
            return new Rectangle(hover.X + hover.Width / 2 - 95, hover.Bottom - 58, 190, 40);
        }

        public void Simulate(Point p, Point? dragFrom)
        {
            mouse = p;
            if (dragFrom.HasValue) { down = true; moved = true; downAt = dragFrom.Value; sel = Span(downAt, p); }
            else { down = false; moved = false; hover = WindowAt(p); }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Activate();
            Native.SetForegroundWindow(Handle);
        }

        protected override void OnPaint(PaintEventArgs e) { PaintScene(e.Graphics, e.ClipRectangle); }

        public void PaintScene(Graphics g, Rectangle clip)
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(dim, clip, clip, GraphicsUnit.Pixel);
            var hi = Highlight();
            if (!hi.IsEmpty)
            {
                var r = Rectangle.Intersect(hi, clip);
                if (r.Width > 0 && r.Height > 0) g.DrawImage(shot, r, r, GraphicsUnit.Pixel);
            }
            g.CompositingMode = CompositingMode.SourceOver;
            g.PixelOffsetMode = PixelOffsetMode.Default;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            if (Grid) PaintGrid(g, clip);
            if (!hi.IsEmpty)
            {
                using (var p = new Pen(App.Accent, 2f)) g.DrawRectangle(p, hi.X - 1, hi.Y - 1, hi.Width + 1, hi.Height + 1);
            }
            if (Crosshair) PaintCrosshair(g);
            if (!hi.IsEmpty)
            {
                var lr = LabelRect(hi);
                using (var path = App.RoundRect(lr, 5))
                using (var b = new SolidBrush(Color.FromArgb(230, 20, 20, 24))) g.FillPath(b, path);
                TextRenderer.DrawText(g, hi.Width + " \u00d7 " + hi.Height, labelFont, lr, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }

            var ar = ArrowRect();
            if (!ar.IsEmpty)
            {
                bool over = ar.Contains(mouse);
                using (var path = App.RoundRect(ar, 20))
                {
                    using (var b = new SolidBrush(over ? Color.FromArgb(255, 30, 160, 255) : Color.FromArgb(240, 0, 120, 212))) g.FillPath(b, path);
                    using (var p = new Pen(Color.White, 1.5f)) g.DrawPath(p, path);
                }
                TextRenderer.DrawText(g, "↓  Scrolling capture", labelFont, ar, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }

            if (!down)
            {
                var hr = HintRect();
                using (var path = App.RoundRect(hr, 10))
                using (var b = new SolidBrush(VideoMode ? Color.FromArgb(240, 170, 30, 30) : TextMode ? Color.FromArgb(240, 0, 90, 160) : ScrollMode ? Color.FromArgb(240, 20, 120, 70) : PinMode ? Color.FromArgb(240, 120, 40, 160) : Color.FromArgb(235, 24, 24, 28))) g.FillPath(b, path);
                TextRenderer.DrawText(g, Hint, hintFont, hr, Color.FromArgb(235, 235, 240), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }

            // magnifier
            var mr = MagRect();
            int size = MagSrc * MagZoom;
            var inner = new Rectangle(mr.X + 1, mr.Y + 1, size, size);
            using (var b = new SolidBrush(Color.FromArgb(24, 24, 28))) g.FillRectangle(b, mr);
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.SmoothingMode = SmoothingMode.None;
            g.DrawImage(shot, inner, new Rectangle(mouse.X - MagSrc / 2, mouse.Y - MagSrc / 2, MagSrc, MagSrc), GraphicsUnit.Pixel);
            g.PixelOffsetMode = PixelOffsetMode.Default;
            int c = MagSrc / 2 * MagZoom;
            using (var b = new SolidBrush(Color.FromArgb(70, App.Accent)))
            {
                g.FillRectangle(b, inner.X, inner.Y + c, inner.Width, MagZoom);
                g.FillRectangle(b, inner.X + c, inner.Y, MagZoom, inner.Height);
            }
            using (var p = new Pen(Color.White, 1f)) g.DrawRectangle(p, inner.X + c, inner.Y + c, MagZoom - 1, MagZoom - 1);
            using (var p = new Pen(App.Accent, 1f)) g.DrawRectangle(p, mr.X, mr.Y, mr.Width - 1, mr.Height - 1);
            string info = (mouse.X + virt.X) + ", " + (mouse.Y + virt.Y);
            if (mouse.X >= 0 && mouse.Y >= 0 && mouse.X < shot.Width && mouse.Y < shot.Height)
            {
                var px = shot.GetPixel(mouse.X, mouse.Y);
                info += "   #" + px.R.ToString("X2") + px.G.ToString("X2") + px.B.ToString("X2");
            }
            TextRenderer.DrawText(g, info, small, new Rectangle(mr.X, inner.Bottom, mr.Width, mr.Bottom - inner.Bottom), Color.FromArgb(220, 220, 225), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right) { DialogResult = DialogResult.Cancel; return; }
            if (e.Button != MouseButtons.Left) return;
            if (ArrowRect().Contains(e.Location)) { ScrollMode = true; AutoScrollPage = true; Finish(hover); return; }
            var oldHi = Highlight(); var oldDecor = Decor();
            down = true; moved = false; downAt = e.Location; mouse = e.Location;
            Refresh(oldHi, Highlight(), oldDecor);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (e.Location == mouse) return;
            var oldHi = Highlight(); var oldDecor = Decor();
            mouse = e.Location;
            if (down)
            {
                if (!moved && (Math.Abs(e.X - downAt.X) > 3 || Math.Abs(e.Y - downAt.Y) > 3)) moved = true;
                if (moved) sel = Span(downAt, e.Location);
            }
            else hover = WindowAt(e.Location);
            Cursor = ArrowRect().Contains(e.Location) ? Cursors.Hand : Cursors.Cross;
            Refresh(oldHi, Highlight(), oldDecor);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || !down) return;
            if (moved && sel.Width >= 3 && sel.Height >= 3) Finish(sel);
            else if (moved) { var o = Highlight(); var od = Decor(); down = false; hover = WindowAt(mouse); Refresh(o, Highlight(), od); }
            else Finish(hover);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; return; }
            if (e.KeyCode == Keys.Space) { Finish(MonitorAt(mouse)); return; }
            if (e.KeyCode == Keys.Enter && !down) { Finish(hover); return; }
            if (e.KeyCode == Keys.R && !down && !LastArea.IsEmpty) { Finish(LastArea); return; }
            if (e.KeyCode == Keys.X) { Crosshair = !Crosshair; Settings.Current.Crosshair = Crosshair; Settings.Current.Save(); Invalidate(); return; }
            if (e.KeyCode == Keys.G) { Grid = !Grid; Settings.Current.CaptureGrid = Grid; Settings.Current.Save(); Invalidate(); return; }
            if (e.KeyCode == Keys.T || e.KeyCode == Keys.P || e.KeyCode == Keys.S || e.KeyCode == Keys.V)
            {
                Invalidate(HintRect());
                var oldArrow = ArrowRect(); if (!oldArrow.IsEmpty) { oldArrow.Inflate(4, 4); Invalidate(oldArrow); }
                bool t = e.KeyCode == Keys.T && !TextMode, p = e.KeyCode == Keys.P && !PinMode, s = e.KeyCode == Keys.S && !ScrollMode, v = e.KeyCode == Keys.V && !VideoMode;
                TextMode = t; PinMode = p; ScrollMode = s; VideoMode = v;
                MeasureHint();
                Invalidate(HintRect()); Update();
                return;
            }
            int dx = 0, dy = 0, step = e.Shift ? 10 : 1;
            if (e.KeyCode == Keys.Left) dx = -step; else if (e.KeyCode == Keys.Right) dx = step;
            else if (e.KeyCode == Keys.Up) dy = -step; else if (e.KeyCode == Keys.Down) dy = step;
            if (dx != 0 || dy != 0) { var p = Cursor.Position; Cursor.Position = new Point(p.X + dx, p.Y + dy); e.Handled = true; }
        }

        void Finish(Rectangle r)
        {
            r.Intersect(new Rectangle(0, 0, shot.Width, shot.Height));
            if (r.Width < 1 || r.Height < 1) { DialogResult = DialogResult.Cancel; return; }
            Result = r;
            DialogResult = DialogResult.OK;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { dim.Dispose(); small.Dispose(); labelFont.Dispose(); hintFont.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // ------------------------------------------------------------------ annotations
    // new tools go at the end (CurvedArrow only draws: what it makes is an Arrow with Bent set)
    enum Tool { Arrow, Box, Highlight, Text, Step, Blur, Crop, Ellipse, Star, Line, Select, Callout, Magnifier, Spotlight, Stamp, Pen, Eraser, CurvedArrow }

    class Shape
    {
        public Tool Kind; public Color Color; public int Size; public bool Filled;
        public Point A, B, C;          // A/B: the dragged corners (or arrow ends); C: callout tail tip / magnifier lens centre / bend point of a bent arrow or line
        public string Text; public int Num; public float Zoom;
        public Point[] Pts;            // pen: the stroke (A/B is its bounding box); replaced, never changed in place
        public bool Bent;              // arrow / line: curved through C
        public Bitmap Cache; public Rectangle CacheRect;
        public Shape Copy() { return (Shape)MemberwiseClone(); }
    }

    class Doc
    {
        public Bitmap Base; public List<Shape> Shapes = new List<Shape>();
        public Effects Fx = Effects.None;   // replaced (never changed in place), so undo keeps the old one
        public Doc Clone() { var d = new Doc(); d.Base = Base; d.Shapes = new List<Shape>(Shapes); d.Fx = Fx; return d; }
    }

    // ------------------------------------------------------------------ finishing touches added when saving / copying
    class Effects
    {
        public static readonly Effects None = new Effects();
        public int Border;                       // 0 none, 1 thin, 2 thick
        public Color BorderColor = Color.FromArgb(60, 60, 64);
        public bool Shadow, Round, Torn;
        public int MaxWidth;                     // 0 full size, >0 shrink to at most this many pixels wide, -50 half size
        public bool Any { get { return Border > 0 || Shadow || Round || Torn || MaxWidth != 0; } }
        public bool Looks { get { return Border > 0 || Round || Torn; } }   // changes what the canvas preview shows
        public Effects With(Action<Effects> change) { var e = (Effects)MemberwiseClone(); change(e); return e; }

        public int BorderWidth { get { return Border == 1 ? 3 : Border == 2 ? 8 : 0; } }
        const int Radius = 16, ShadowPad = 26, ShadowDrop = 8;

        // The picture's outline: a rectangle, with rounded corners and/or a torn bottom edge.
        public GraphicsPath Outline(RectangleF r)
        {
            var p = new GraphicsPath();
            float d = Round ? Math.Min(Radius * 2, Math.Min(r.Width, r.Height) / 2) : 0;
            if (d > 0) p.AddArc(r.X, r.Y, d, d, 180, 90); else p.AddLine(r.X, r.Y, r.X, r.Y);
            if (d > 0) p.AddArc(r.Right - d, r.Y, d, d, 270, 90); else p.AddLine(r.Right, r.Y, r.Right, r.Y);
            if (Torn)
            {
                // jagged paper edge, the same every time for the same size
                var rnd = new Random((int)r.Width * 31 + (int)r.Height);
                float amp = Math.Max(4, Math.Min(12, r.Height / 30)), step = Math.Max(8, amp * 1.6f);
                p.AddLine(r.Right, r.Y + d / 2, r.Right, r.Bottom - amp);
                for (float x = r.Right; x > r.X; x -= step)
                    p.AddLine(x, r.Bottom - (float)rnd.NextDouble() * amp * 1.4f - amp * 0.2f, Math.Max(r.X, x - step), r.Bottom - (float)rnd.NextDouble() * amp * 1.4f - amp * 0.2f);
                p.AddLine(r.X, r.Bottom - amp, r.X, r.Y + d / 2);
            }
            else
            {
                if (d > 0) p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); else p.AddLine(r.Right, r.Bottom, r.Right, r.Bottom);
                if (d > 0) p.AddArc(r.X, r.Bottom - d, d, d, 90, 90); else p.AddLine(r.X, r.Bottom, r.X, r.Bottom);
            }
            p.CloseFigure();
            return p;
        }

        public Bitmap Apply(Bitmap src)
        {
            if (!Any) return src;
            if (!(Border > 0 || Shadow || Round || Torn)) return Shrink(src);
            var framed = Frame(src);
            var small = Shrink(framed);
            if (small != framed) framed.Dispose();
            return small;
        }

        // smaller copy for email/chat; returns src itself when no shrinking is needed
        Bitmap Shrink(Bitmap src)
        {
            int w = MaxWidth < 0 ? src.Width * -MaxWidth / 100 : MaxWidth > 0 ? Math.Min(src.Width, MaxWidth) : src.Width;
            if (w <= 0 || w >= src.Width) return src;
            int h = Math.Max(1, (int)Math.Round((double)src.Height * w / src.Width));
            var o = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(o))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.CompositingMode = CompositingMode.SourceCopy;
                using (var ia = new ImageAttributes()) { ia.SetWrapMode(WrapMode.TileFlipXY); g.DrawImage(src, new Rectangle(0, 0, w, h), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, ia); }
            }
            return o;
        }

        Bitmap Frame(Bitmap src)
        {
            int pad = Shadow ? ShadowPad : 0;
            var o = new Bitmap(src.Width + pad * 2, src.Height + pad * 2 + (Shadow ? ShadowDrop : 0), PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(o))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var area = new RectangleF(pad, pad, src.Width, src.Height);
                using (var path = Outline(area))
                {
                    if (Shadow)
                    {
                        // soft shadow: draw it small, then blow it up (that blurs it)
                        int k = 6;
                        using (var small = new Bitmap(Math.Max(1, o.Width / k), Math.Max(1, o.Height / k), PixelFormat.Format32bppArgb))
                        {
                            using (var sg = Graphics.FromImage(small))
                            using (var sp = Outline(new RectangleF(area.X / k, (area.Y + ShadowDrop) / k, area.Width / k, area.Height / k)))
                            using (var sb = new SolidBrush(Color.FromArgb(120, 0, 0, 0)))
                            { sg.SmoothingMode = SmoothingMode.AntiAlias; sg.FillPath(sb, sp); }
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawImage(small, new Rectangle(0, 0, o.Width, o.Height));
                        }
                    }
                    using (var tb = new TextureBrush(src, WrapMode.Clamp))
                    {
                        tb.TranslateTransform(pad, pad);
                        g.FillPath(tb, path);
                    }
                    if (Border > 0)
                    {
                        float bw = BorderWidth;
                        var inner = area; inner.Inflate(-bw / 2, -bw / 2);
                        using (var bp = Outline(inner))
                        using (var pen = new Pen(BorderColor, bw) { LineJoin = LineJoin.Round })
                            g.DrawPath(pen, bp);
                    }
                }
            }
            return o;
        }
    }

    static class Draw
    {
        public static readonly float[] Widths = { 3f, 5f, 8f };
        public static readonly float[] FontSizes = { 18f, 26f, 40f };
        public static readonly int[] StepSizes = { 26, 34, 46 };
        public static readonly float[] Zooms = { 2f, 2.5f, 3f };
        static readonly Color Shadow = Color.FromArgb(70, 0, 0, 0);

        public static Rectangle Norm(Point a, Point b)
        {
            return Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
        }

        public static bool Light(Color c) { return 0.299 * c.R + 0.587 * c.G + 0.114 * c.B > 165; }

        public static Bitmap Flatten(Doc d) { return Flatten(d, true); }

        public static Bitmap Flatten(Doc d, bool withEffects)
        {
            var b = new Bitmap(d.Base.Width, d.Base.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(b))
            {
                g.DrawImage(d.Base, 0, 0, d.Base.Width, d.Base.Height);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                Render(g, d, null);
            }
            if (!withEffects || d.Fx == null || !d.Fx.Any) return b;
            var fx = d.Fx.Apply(b);
            if (!ReferenceEquals(fx, b)) b.Dispose();   // Apply hands back the same picture when there was nothing to shrink
            return fx;
        }

        // Draw every shape (plus one being drawn). Blurs go first, then the spotlight dimming, then the rest.
        public static void Render(Graphics g, Doc d, Shape extra)
        {
            var all = new List<Shape>(d.Shapes);
            if (extra != null && extra.Kind != Tool.Crop) all.Add(extra);
            foreach (var s in all) if (s.Kind == Tool.Blur) Shape(g, d.Base, s);
            var spots = all.Where(s => s.Kind == Tool.Spotlight && Norm(s.A, s.B).Width > 4 && Norm(s.A, s.B).Height > 4).ToList();
            if (spots.Count > 0)
            {
                using (var reg = new Region(new Rectangle(0, 0, d.Base.Width, d.Base.Height)))
                {
                    foreach (var s in spots) using (var p = Rounded(Norm(s.A, s.B), 10)) reg.Exclude(p);
                    using (var b = new SolidBrush(Color.FromArgb(160, 0, 0, 0))) g.FillRegion(b, reg);
                }
            }
            foreach (var s in all) if (s.Kind != Tool.Blur && s.Kind != Tool.Spotlight) Shape(g, d.Base, s);
        }

        public static GraphicsPath Rounded(RectangleF r, float rad)
        {
            rad = Math.Min(rad, Math.Min(r.Width, r.Height) / 2f);
            if (rad < 1f) { var p = new GraphicsPath(); p.AddRectangle(r); return p; }
            return App.RoundRect(r, rad);
        }

        static void FillWithShadow(Graphics g, GraphicsPath path, Color c)
        {
            using (var m = new Matrix()) using (var sh = (GraphicsPath)path.Clone())
            {
                m.Translate(2, 2); sh.Transform(m);
                using (var b = new SolidBrush(Shadow)) g.FillPath(b, sh);
            }
            using (var b = new SolidBrush(c)) g.FillPath(b, path);
        }

        public static GraphicsPath TextPath(Shape s)
        {
            var path = new GraphicsPath();
            if (string.IsNullOrEmpty(s.Text)) return path;
            using (var fam = new FontFamily("Segoe UI"))
                path.AddString(s.Text, fam, (int)FontStyle.Bold, FontSizes[s.Size], new Point(s.A.X + 4, s.A.Y + 4), StringFormat.GenericTypographic);
            return path;
        }

        // Callout: rounded bubble on rectangle r with a tail pointing at tip. Two figures: body, tail.
        public static GraphicsPath[] CalloutPaths(Rectangle r, Point tip)
        {
            var body = Rounded(r, Math.Min(16f, r.Height / 3f));
            var tail = new GraphicsPath();
            if (!r.Contains(tip))
            {
                float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
                float dx = tip.X - cx, dy = tip.Y - cy;
                bool vertical = Math.Abs(dy) / Math.Max(1f, r.Height) >= Math.Abs(dx) / Math.Max(1f, r.Width);
                float bw = Math.Max(8f, Math.Min(30f, (vertical ? r.Width : r.Height) * 0.3f));
                PointF b1, b2;
                if (vertical)
                {
                    float y = dy > 0 ? r.Bottom - 2 : r.Y + 2;
                    float x = Math.Max(r.X + 10 + bw / 2, Math.Min(r.Right - 10 - bw / 2, tip.X));
                    b1 = new PointF(x - bw / 2, y); b2 = new PointF(x + bw / 2, y);
                }
                else
                {
                    float x = dx > 0 ? r.Right - 2 : r.X + 2;
                    float y = Math.Max(r.Y + 8 + bw / 2, Math.Min(r.Bottom - 8 - bw / 2, tip.Y));
                    b1 = new PointF(x, y - bw / 2); b2 = new PointF(x, y + bw / 2);
                }
                tail.AddPolygon(new[] { b1, (PointF)tip, b2 });
            }
            return new[] { body, tail };
        }

        public static RectangleF LensRect(Shape s)
        {
            var r = Norm(s.A, s.B);
            float z = s.Zoom > 0 ? s.Zoom : 2f;
            float rad = Math.Max(r.Width, r.Height) * z / 2f;
            return new RectangleF(s.C.X - rad, s.C.Y - rad, rad * 2, rad * 2);
        }

        public static void Shape(Graphics g, Bitmap bas, Shape s)
        {
            var r = Norm(s.A, s.B);
            float w = Widths[s.Size];
            switch (s.Kind)
            {
                case Tool.Arrow:
                    if (Math.Abs(s.A.X - s.B.X) + Math.Abs(s.A.Y - s.B.Y) < 4) return;
                    using (var cap = new AdjustableArrowCap(3.2f, 3.4f, true))
                    using (var sp = new Pen(Shadow, w))
                    using (var p = new Pen(s.Color, w))
                    {
                        sp.StartCap = LineCap.Round; p.StartCap = LineCap.Round;
                        sp.CustomEndCap = cap; p.CustomEndCap = cap;
                        StrokeLine(g, sp, p, s);
                    }
                    break;
                case Tool.Pen:
                    if (s.Pts == null || s.Pts.Length == 0) return;
                    using (var sp = new Pen(Shadow, w) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    using (var p = new Pen(s.Color, w) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    {
                        if (s.Pts.Length == 1)
                        {
                            using (var b = new SolidBrush(s.Color)) g.FillEllipse(b, s.Pts[0].X - w / 2, s.Pts[0].Y - w / 2, w, w);
                            break;
                        }
                        var state = g.Save();
                        g.TranslateTransform(2, 2);
                        StrokePen(g, sp, s.Pts);
                        g.Restore(state);
                        StrokePen(g, p, s.Pts);
                    }
                    break;
                case Tool.Box:
                case Tool.Ellipse:
                case Tool.Star:
                    if (r.Width < 2 || r.Height < 2) return;
                    using (var path = Outline(s.Kind, r))
                    {
                        if (s.Filled) FillWithShadow(g, path, s.Color);
                        else
                        {
                            using (var sp = new Pen(Shadow, w))
                            using (var p = new Pen(s.Color, w))
                            {
                                sp.LineJoin = LineJoin.Round; p.LineJoin = LineJoin.Round;
                                using (var m = new Matrix()) using (var sh = (GraphicsPath)path.Clone())
                                {
                                    m.Translate(2, 2); sh.Transform(m);
                                    g.DrawPath(sp, sh);
                                }
                                g.DrawPath(p, path);
                            }
                        }
                    }
                    break;
                case Tool.Stamp:
                    Stamps.Draw(g, s.Text ?? "check", r, true);
                    break;
                case Tool.Line:
                    if (Math.Abs(s.A.X - s.B.X) + Math.Abs(s.A.Y - s.B.Y) < 4) return;
                    using (var sp = new Pen(Shadow, w))
                    using (var p = new Pen(s.Color, w))
                    {
                        sp.StartCap = sp.EndCap = LineCap.Round; p.StartCap = p.EndCap = LineCap.Round;
                        StrokeLine(g, sp, p, s);
                    }
                    break;
                case Tool.Highlight:
                    using (var b = new SolidBrush(Color.FromArgb(100, s.Color))) g.FillRectangle(b, r);
                    break;
                case Tool.Blur:
                    if (s.Cache != null)
                    {
                        var im = g.InterpolationMode;
                        g.InterpolationMode = InterpolationMode.NearestNeighbor;
                        g.DrawImage(s.Cache, s.CacheRect);
                        g.InterpolationMode = im;
                    }
                    else
                        using (var p = new Pen(Color.White, 1.5f)) { p.DashStyle = DashStyle.Dash; g.DrawRectangle(p, r); }
                    break;
                case Tool.Spotlight:
                    break;   // drawn as one layer in Render
                case Tool.Step:
                    {
                        int d = StepSizes[s.Size];
                        var rc = new Rectangle(s.A.X - d / 2, s.A.Y - d / 2, d, d);
                        using (var b = new SolidBrush(Shadow)) g.FillEllipse(b, rc.X + 2, rc.Y + 2, d, d);
                        using (var b = new SolidBrush(s.Color)) g.FillEllipse(b, rc);
                        using (var p = new Pen(Light(s.Color) ? Color.FromArgb(40, 40, 40) : Color.White, 2f)) g.DrawEllipse(p, rc);
                        using (var f = new Font("Segoe UI", d * 0.5f, FontStyle.Bold, GraphicsUnit.Pixel))
                        using (var b = new SolidBrush(Light(s.Color) ? Color.FromArgb(30, 30, 30) : Color.White))
                        using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                            g.DrawString(s.Num.ToString(), f, b, new RectangleF(rc.X, rc.Y + 1, d, d), sf);
                    }
                    break;
                case Tool.Text:
                    if (string.IsNullOrEmpty(s.Text)) return;
                    using (var path = TextPath(s))
                    {
                        float fs = FontSizes[s.Size];
                        using (var p = new Pen(Light(s.Color) ? Color.FromArgb(220, 25, 25, 25) : Color.White, Math.Max(3f, fs / 5f)))
                        {
                            p.LineJoin = LineJoin.Round;
                            g.DrawPath(p, path);
                        }
                        using (var b = new SolidBrush(s.Color)) g.FillPath(b, path);
                    }
                    break;
                case Tool.Callout:
                    if (r.Width < 12 || r.Height < 12) return;
                    {
                        var paths = CalloutPaths(r, s.C);
                        FillWithShadow(g, paths[1], s.Color);
                        FillWithShadow(g, paths[0], s.Color);
                        paths[0].Dispose(); paths[1].Dispose();
                        if (!string.IsNullOrEmpty(s.Text))
                            using (var f = new Font("Segoe UI Semibold", FontSizes[s.Size] * 0.75f, GraphicsUnit.Pixel))
                            using (var b = new SolidBrush(Light(s.Color) ? Color.FromArgb(25, 25, 25) : Color.White))
                            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                            {
                                var inner = RectangleF.Inflate(r, -10, -8);
                                g.DrawString(s.Text, f, b, inner, sf);
                            }
                    }
                    break;
                case Tool.Magnifier:
                    if (r.Width < 4 || r.Height < 4) return;
                    {
                        var lens = LensRect(s);
                        float bw = Math.Max(2f, w * 0.7f);
                        // connector, kept out of the source box
                        var state = g.Save();
                        g.SetClip(r, CombineMode.Exclude);
                        using (var p = new Pen(s.Color, Math.Max(1.5f, w / 2.5f)))
                            g.DrawLine(p, r.X + r.Width / 2f, r.Y + r.Height / 2f, s.C.X, s.C.Y);
                        g.Restore(state);
                        using (var lp = new GraphicsPath())
                        {
                            lp.AddEllipse(lens);
                            using (var b = new SolidBrush(Shadow)) g.FillEllipse(b, lens.X + 3, lens.Y + 3, lens.Width, lens.Height);
                            state = g.Save();
                            g.SetClip(lp, CombineMode.Intersect);
                            float side = Math.Max(r.Width, r.Height);
                            var src = new RectangleF(r.X + r.Width / 2f - side / 2, r.Y + r.Height / 2f - side / 2, side, side);
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.FillEllipse(Brushes.White, lens);
                            g.DrawImage(bas, lens, src, GraphicsUnit.Pixel);
                            g.Restore(state);
                        }
                        using (var p = new Pen(s.Color, w)) g.DrawEllipse(p, lens);
                        using (var p = new Pen(s.Color, bw)) g.DrawRectangle(p, r);
                    }
                    break;
            }
        }

        // ---- curved arrows / lines and pen strokes
        // A bent arrow passes through C halfway along; as a Bezier: A, two control points, B.
        public static PointF[] CurvePts(Shape s)
        {
            float qx = 2 * s.C.X - (s.A.X + s.B.X) / 2f, qy = 2 * s.C.Y - (s.A.Y + s.B.Y) / 2f;   // the quadratic control point
            return new[] {
                (PointF)s.A,
                new PointF(s.A.X + (qx - s.A.X) * 2 / 3f, s.A.Y + (qy - s.A.Y) * 2 / 3f),
                new PointF(s.B.X + (qx - s.B.X) * 2 / 3f, s.B.Y + (qy - s.B.Y) * 2 / 3f),
                (PointF)s.B };
        }

        // the line as points (a bent one flattened into short pieces)
        public static PointF[] LinePts(Shape s)
        {
            if (!s.Bent) return new[] { (PointF)s.A, (PointF)s.B };
            var c = CurvePts(s);
            var l = new PointF[25];
            for (int i = 0; i <= 24; i++)
            {
                float t = i / 24f, u = 1 - t;
                l[i] = new PointF(u * u * u * c[0].X + 3 * u * u * t * c[1].X + 3 * u * t * t * c[2].X + t * t * t * c[3].X,
                                  u * u * u * c[0].Y + 3 * u * u * t * c[1].Y + 3 * u * t * t * c[2].Y + t * t * t * c[3].Y);
            }
            return l;
        }

        static void StrokeLine(Graphics g, Pen shadow, Pen pen, Shape s)
        {
            if (s.Bent)
            {
                var c = CurvePts(s);
                var state = g.Save(); g.TranslateTransform(2, 2);
                g.DrawBezier(shadow, c[0], c[1], c[2], c[3]);
                g.Restore(state);
                g.DrawBezier(pen, c[0], c[1], c[2], c[3]);
            }
            else
            {
                g.DrawLine(shadow, s.A.X + 2, s.A.Y + 2, s.B.X + 2, s.B.Y + 2);
                g.DrawLine(pen, s.A, s.B);
            }
        }

        static void StrokePen(Graphics g, Pen p, Point[] pts)
        {
            if (pts.Length >= 3) g.DrawCurve(p, pts, 0.4f); else g.DrawLines(p, pts);
        }

        // Where a curved arrow's bend goes while it's being drawn: a quarter of its length off to the left.
        public static Point AutoBend(Point a, Point b)
        {
            float dx = b.X - a.X, dy = b.Y - a.Y, len = (float)Math.Sqrt(dx * dx + dy * dy);
            if (len < 1) return a;
            float k = 0.22f;
            return new Point((int)Math.Round((a.X + b.X) / 2f + dy * k), (int)Math.Round((a.Y + b.Y) / 2f - dx * k));
        }

        // Move a shape by dx, dy from where o was (o is the original, s the copy being changed).
        public static void Offset(Shape s, Shape o, int dx, int dy)
        {
            s.A = new Point(o.A.X + dx, o.A.Y + dy);
            s.B = new Point(o.B.X + dx, o.B.Y + dy);
            s.C = new Point(o.C.X + dx, o.C.Y + dy);
            if (o.Pts != null) s.Pts = o.Pts.Select(p => new Point(p.X + dx, p.Y + dy)).ToArray();
        }

        // Pen stroke points -> the shape's box (A/B)
        public static void FitPenBox(Shape s)
        {
            if (s.Pts == null || s.Pts.Length == 0) return;
            s.A = new Point(s.Pts.Min(p => p.X), s.Pts.Min(p => p.Y));
            s.B = new Point(s.Pts.Max(p => p.X), s.Pts.Max(p => p.Y));
        }

        // ---- selecting and adjusting shapes
        public static RectangleF Bounds(Shape s)
        {
            var r = (RectangleF)Norm(s.A, s.B);
            float w = Widths[s.Size];
            switch (s.Kind)
            {
                case Tool.Arrow:
                case Tool.Line:
                    if (s.Bent)
                    {
                        var lp = LinePts(s);
                        float x0 = lp.Min(p => p.X), y0 = lp.Min(p => p.Y);
                        r = new RectangleF(x0, y0, lp.Max(p => p.X) - x0, lp.Max(p => p.Y) - y0);
                    }
                    r.Inflate(w * 2, w * 2); return r;
                case Tool.Pen:
                    r.Inflate(w, w); return r;
                case Tool.Step:
                    { int d = StepSizes[s.Size]; return new RectangleF(s.A.X - d / 2, s.A.Y - d / 2, d, d); }
                case Tool.Text:
                    using (var p = TextPath(s)) { var b = p.GetBounds(); b.Inflate(4, 4); return b; }
                case Tool.Callout:
                    return RectangleF.Union(r, new RectangleF(s.C.X - 2, s.C.Y - 2, 4, 4));
                case Tool.Magnifier:
                    return RectangleF.Union(r, LensRect(s));
                default:
                    r.Inflate(w / 2, w / 2); return r;
            }
        }

        static float SegDist(PointF p, PointF a, PointF b)
        {
            float dx = b.X - a.X, dy = b.Y - a.Y, len = dx * dx + dy * dy;
            float t = len == 0 ? 0 : Math.Max(0, Math.Min(1, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len));
            float x = a.X + t * dx - p.X, y = a.Y + t * dy - p.Y;
            return (float)Math.Sqrt(x * x + y * y);
        }

        static bool NearEdge(RectangleF r, PointF p, float tol)
        {
            var o = RectangleF.Inflate(r, tol, tol); var i = RectangleF.Inflate(r, -tol, -tol);
            return o.Contains(p) && (i.Width <= 0 || i.Height <= 0 || !i.Contains(p));
        }

        // body = the inside counts too (Select tool); otherwise only edges of "area" shapes do,
        // so you can still draw on top of a highlight or spotlight.
        public static bool Hit(Shape s, PointF p, float tol, bool body)
        {
            var r = (RectangleF)Norm(s.A, s.B);
            float w = Widths[s.Size];
            switch (s.Kind)
            {
                case Tool.Arrow:
                case Tool.Line:
                case Tool.Pen:
                    {
                        PointF[] l = s.Kind == Tool.Pen ? (s.Pts ?? new Point[0]).Select(q => (PointF)q).ToArray() : LinePts(s);
                        if (l.Length == 1) return SegDist(p, l[0], l[0]) <= w / 2 + tol;
                        for (int i = 1; i < l.Length; i++) if (SegDist(p, l[i - 1], l[i]) <= w / 2 + tol) return true;
                        return false;
                    }
                case Tool.Box:
                case Tool.Ellipse:
                case Tool.Star:
                    using (var path = Outline(s.Kind, Rectangle.Round(r)))
                    {
                        if ((s.Filled || body) && path.IsVisible(p)) return true;
                        using (var pen = new Pen(Color.Black, w + tol * 2)) return path.IsOutlineVisible(p, pen);
                    }
                case Tool.Highlight:
                case Tool.Spotlight:
                    return body ? RectangleF.Inflate(r, tol, tol).Contains(p) : NearEdge(r, p, tol);
                case Tool.Blur:
                    return RectangleF.Inflate(r, tol, tol).Contains(p);
                case Tool.Callout:
                    {
                        var paths = CalloutPaths(Rectangle.Round(r), s.C);
                        bool hit = paths[0].IsVisible(p) || paths[1].IsVisible(p) || Math.Abs(p.X - s.C.X) + Math.Abs(p.Y - s.C.Y) < tol * 2;
                        paths[0].Dispose(); paths[1].Dispose();
                        return hit;
                    }
                case Tool.Magnifier:
                    {
                        var lens = LensRect(s);
                        float cx = lens.X + lens.Width / 2, cy = lens.Y + lens.Height / 2, rad = lens.Width / 2;
                        if ((p.X - cx) * (p.X - cx) + (p.Y - cy) * (p.Y - cy) <= (rad + tol) * (rad + tol)) return true;
                        return body ? RectangleF.Inflate(r, tol, tol).Contains(p) : NearEdge(r, p, tol + w / 2);
                    }
                default:
                    return Bounds(s).Contains(p);
            }
        }

        // Grab handles: 0/1 arrow ends, 10-13 corners, 20 callout tail, 21 the bend of an arrow or line.
        public static List<KeyValuePair<int, PointF>> Handles(Shape s)
        {
            var l = new List<KeyValuePair<int, PointF>>();
            var r = Norm(s.A, s.B);
            switch (s.Kind)
            {
                case Tool.Arrow:
                case Tool.Line:
                    l.Add(new KeyValuePair<int, PointF>(0, s.A)); l.Add(new KeyValuePair<int, PointF>(1, s.B));
                    l.Add(new KeyValuePair<int, PointF>(21, s.Bent ? (PointF)s.C : new PointF((s.A.X + s.B.X) / 2f, (s.A.Y + s.B.Y) / 2f)));
                    break;
                case Tool.Text:
                case Tool.Step:
                    break;
                default:
                    l.Add(new KeyValuePair<int, PointF>(10, new PointF(r.Left, r.Top)));
                    l.Add(new KeyValuePair<int, PointF>(11, new PointF(r.Right, r.Top)));
                    l.Add(new KeyValuePair<int, PointF>(12, new PointF(r.Right, r.Bottom)));
                    l.Add(new KeyValuePair<int, PointF>(13, new PointF(r.Left, r.Bottom)));
                    if (s.Kind == Tool.Callout) l.Add(new KeyValuePair<int, PointF>(20, s.C));
                    break;
            }
            return l;
        }

        // Apply a handle drag (handle h moved to p) to s, starting from the original o.
        public static void DragHandle(Shape s, Shape o, int h, Point p)
        {
            var r = Norm(o.A, o.B);
            switch (h)
            {
                case 0: s.A = p; break;
                case 1: s.B = p; break;
                case 10: s.A = new Point(r.Right, r.Bottom); s.B = p; break;
                case 11: s.A = new Point(r.Left, r.Bottom); s.B = p; break;
                case 12: s.A = new Point(r.Left, r.Top); s.B = p; break;
                case 13: s.A = new Point(r.Right, r.Top); s.B = p; break;
                case 20: s.C = p; break;
                case 21:
                    // drag the middle to bend it; back onto the straight line straightens it again
                    s.C = p;
                    s.Bent = SegDist(p, o.A, o.B) > 4;
                    break;
            }
            if (s.Kind == Tool.Pen && o.Pts != null && h >= 10 && h <= 13)
            {
                // stretch the stroke into the new box
                var nr = Norm(s.A, s.B);
                float sx = r.Width == 0 ? 1 : (float)nr.Width / r.Width, sy = r.Height == 0 ? 1 : (float)nr.Height / r.Height;
                s.Pts = o.Pts.Select(q => new Point(nr.X + (int)Math.Round((q.X - r.X) * sx), nr.Y + (int)Math.Round((q.Y - r.Y) * sy))).ToArray();
            }
        }

        // Outline of a box, oval or 5-point star filling rectangle r.
        public static GraphicsPath Outline(Tool kind, Rectangle r)
        {
            var path = new GraphicsPath();
            if (kind == Tool.Ellipse) path.AddEllipse(r);
            else if (kind == Tool.Star)
            {
                var pts = new PointF[10];
                float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
                // a regular star is a little shorter than wide; stretch it to fill the box
                float rx = r.Width / 2f / 0.951f, ry = r.Height / 2f / 0.905f, oy = r.Height / 2f * 0.105f;
                for (int i = 0; i < 10; i++)
                {
                    double a = -Math.PI / 2 + i * Math.PI / 5;
                    float k = i % 2 == 0 ? 1f : 0.42f;
                    pts[i] = new PointF(cx + (float)Math.Cos(a) * rx * k, cy + oy + (float)Math.Sin(a) * ry * k);
                }
                path.AddPolygon(pts);
            }
            else path.AddRectangle(r);
            return path;
        }

        public static void MakeBlur(Bitmap src, Shape s)
        {
            s.Cache = null;
            var r = Norm(s.A, s.B);
            r.Intersect(new Rectangle(0, 0, src.Width, src.Height));
            if (r.Width < 2 || r.Height < 2) return;
            int block = Math.Max(8, Math.Min(r.Width, r.Height) / 4);
            block = Math.Min(block, 24);
            int sw = Math.Max(1, (r.Width + block - 1) / block), sh = Math.Max(1, (r.Height + block - 1) / block);
            using (var small = new Bitmap(sw, sh))
            {
                using (var g = Graphics.FromImage(small))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.DrawImage(src, new Rectangle(0, 0, sw, sh), r, GraphicsUnit.Pixel);
                }
                var outb = new Bitmap(r.Width, r.Height);
                using (var g = Graphics.FromImage(outb))
                {
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(small, new Rectangle(0, 0, sw * block, sh * block));
                }
                s.Cache = outb; s.CacheRect = r;
            }
        }
    }

    // ------------------------------------------------------------------ stamps: ready-made stickers (Tool.Stamp, kind in Shape.Text)
    static class Stamps
    {
        public static readonly string[] Kinds = { "check", "cross", "warn", "star", "question", "info", "new" };
        public static readonly string[] Names = { "Tick", "Cross", "Warning", "Star", "Question", "Info", "NEW" };
        public static readonly int[] Sizes = { 40, 56, 80 };

        // a stamp's box when dropped with a click at p (NEW is wider than tall)
        public static Rectangle Box(string kind, Point p, int size)
        {
            int h = Sizes[Math.Max(0, Math.Min(2, size))], w = kind == "new" ? (int)(h * 1.9f) : h;
            return new Rectangle(p.X - w / 2, p.Y - h / 2, w, h);
        }

        public static void Draw(Graphics g, string kind, RectangleF r, bool shadow)
        {
            if (r.Width < 4 || r.Height < 4) return;
            var sm = g.SmoothingMode; g.SmoothingMode = SmoothingMode.AntiAlias;
            float d = Math.Min(r.Width, r.Height);
            var sq = new RectangleF(r.X + (r.Width - d) / 2, r.Y + (r.Height - d) / 2, d, d);
            float lw = Math.Max(2f, d * 0.12f);
            using (var white = new Pen(Color.White, lw) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                switch (kind)
                {
                    case "check":
                        Disc(g, sq, Color.FromArgb(67, 160, 71), shadow);
                        g.DrawLines(white, new[] { P(sq, 0.27f, 0.52f), P(sq, 0.44f, 0.69f), P(sq, 0.74f, 0.34f) });
                        break;
                    case "cross":
                        Disc(g, sq, Color.FromArgb(229, 57, 53), shadow);
                        g.DrawLine(white, P(sq, 0.32f, 0.32f), P(sq, 0.68f, 0.68f));
                        g.DrawLine(white, P(sq, 0.68f, 0.32f), P(sq, 0.32f, 0.68f));
                        break;
                    case "warn":
                        using (var tri = new GraphicsPath())
                        {
                            tri.AddPolygon(new[] { P(sq, 0.5f, 0.06f), P(sq, 0.96f, 0.9f), P(sq, 0.04f, 0.9f) });
                            using (var edge = new Pen(Color.FromArgb(253, 190, 0), d * 0.08f) { LineJoin = LineJoin.Round })
                            {
                                if (shadow) using (var m = new Matrix()) using (var sh = (GraphicsPath)tri.Clone()) using (var sp = new Pen(Color.FromArgb(70, 0, 0, 0), d * 0.08f) { LineJoin = LineJoin.Round }) using (var sb = new SolidBrush(Color.FromArgb(70, 0, 0, 0)))
                                { m.Translate(2, 2); sh.Transform(m); g.FillPath(sb, sh); g.DrawPath(sp, sh); }
                                using (var b = new SolidBrush(Color.FromArgb(253, 190, 0))) g.FillPath(b, tri);
                                g.DrawPath(edge, tri);
                            }
                            using (var ink = new Pen(Color.FromArgb(40, 40, 40), lw * 0.9f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            {
                                g.DrawLine(ink, P(sq, 0.5f, 0.36f), P(sq, 0.5f, 0.6f));
                                using (var b = new SolidBrush(Color.FromArgb(40, 40, 40))) { var c = P(sq, 0.5f, 0.75f); float rr = lw * 0.55f; g.FillEllipse(b, c.X - rr, c.Y - rr, rr * 2, rr * 2); }
                            }
                        }
                        break;
                    case "star":
                        using (var path = global::Pixquill.Draw.Outline(Tool.Star, Rectangle.Round(sq)))
                        {
                            if (shadow) using (var m = new Matrix()) using (var sh = (GraphicsPath)path.Clone()) using (var sb = new SolidBrush(Color.FromArgb(70, 0, 0, 0))) { m.Translate(2, 2); sh.Transform(m); g.FillPath(sb, sh); }
                            using (var b = new SolidBrush(Color.FromArgb(255, 205, 0))) g.FillPath(b, path);
                            using (var p = new Pen(Color.FromArgb(214, 150, 0), Math.Max(1.5f, d * 0.04f)) { LineJoin = LineJoin.Round }) g.DrawPath(p, path);
                        }
                        break;
                    case "question":
                    case "info":
                        Disc(g, sq, Color.FromArgb(30, 136, 229), shadow);
                        Letter(g, kind == "info" ? "i" : "?", sq, Color.White);
                        break;
                    case "new":
                        using (var path = App.RoundRect(r, Math.Min(r.Height * 0.28f, 18)))
                        {
                            if (shadow) using (var m = new Matrix()) using (var sh = (GraphicsPath)path.Clone()) using (var sb = new SolidBrush(Color.FromArgb(70, 0, 0, 0))) { m.Translate(2, 2); sh.Transform(m); g.FillPath(sb, sh); }
                            using (var b = new SolidBrush(Color.FromArgb(229, 57, 53))) g.FillPath(b, path);
                            Letter(g, "NEW", r, Color.White);
                        }
                        break;
                }
            }
            g.SmoothingMode = sm;
        }

        static PointF P(RectangleF r, float x, float y) { return new PointF(r.X + r.Width * x, r.Y + r.Height * y); }

        static void Disc(Graphics g, RectangleF r, Color c, bool shadow)
        {
            if (shadow) using (var sb = new SolidBrush(Color.FromArgb(70, 0, 0, 0))) g.FillEllipse(sb, r.X + 2, r.Y + 2, r.Width, r.Height);
            using (var b = new SolidBrush(c)) g.FillEllipse(b, r);
            using (var p = new Pen(Color.FromArgb(90, 255, 255, 255), Math.Max(1f, r.Width * 0.04f))) g.DrawEllipse(p, r.X + r.Width * 0.06f, r.Y + r.Height * 0.06f, r.Width * 0.88f, r.Height * 0.88f);
        }

        // centred bold letters that fill the box nicely
        static void Letter(Graphics g, string t, RectangleF r, Color c)
        {
            using (var fam = new FontFamily("Segoe UI"))
            using (var path = new GraphicsPath())
            {
                path.AddString(t, fam, (int)FontStyle.Bold, 100, PointF.Empty, StringFormat.GenericTypographic);
                var b = path.GetBounds();
                if (b.Width < 1 || b.Height < 1) return;
                float s = Math.Min(r.Width * (t.Length > 1 ? 0.72f : 0.5f) / b.Width, r.Height * 0.56f / b.Height);
                using (var m = new Matrix())
                {
                    m.Translate(r.X + r.Width / 2, r.Y + r.Height / 2);
                    m.Scale(s, s);
                    m.Translate(-(b.X + b.Width / 2), -(b.Y + b.Height / 2));
                    path.Transform(m);
                }
                using (var br = new SolidBrush(c)) g.FillPath(br, path);
            }
        }

        public static Bitmap Icon(string kind, int px)
        {
            var b = new Bitmap(px, px, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(b))
            {
                var r = kind == "new" ? new RectangleF(0.5f, px * 0.24f, px - 1, px * 0.52f) : new RectangleF(1, 1, px - 2, px - 2);
                Draw(g, kind, r, false);
            }
            return b;
        }
    }

    class Canvas : Control
    {
        public Editor Ed;
        public Canvas() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true); }
        protected override void OnPaint(PaintEventArgs e) { Ed.PaintCanvas(e.Graphics); }
        protected override void OnMouseDown(MouseEventArgs e) { Ed.CanvasDown(e); }
        protected override void OnMouseMove(MouseEventArgs e) { Ed.CanvasMove(e); }
        protected override void OnMouseUp(MouseEventArgs e) { Ed.CanvasUp(e); }
        protected override void OnMouseDoubleClick(MouseEventArgs e) { Ed.CanvasDouble(e); }
    }

    class ScrollPanel : Panel
    {
        public Action<int> CtrlWheel;
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if ((ModifierKeys & Keys.Control) != 0 && CtrlWheel != null) { CtrlWheel(e.Delta); return; }
            base.OnMouseWheel(e);
        }
        // WinForms scrolls the focused picture's top-left corner into view whenever it gets focus,
        // which threw away the zoom position (and jumped when clicking back into the editor). Stay put.
        protected override Point ScrollToControl(Control activeControl) { return DisplayRectangle.Location; }
    }

    // ------------------------------------------------------------------ editor window
    class Editor : Form
    {
        Doc doc;
        Stack<Doc> undo = new Stack<Doc>(), redo = new Stack<Doc>();
        Tool tool = Tool.Arrow;
        Color color;
        int size = 1;
        float zoom = 1f;
        bool fitMode = true;
        Shape drawing;
        // selection / dragging an existing shape
        Shape selected, dragOrig;
        int dragHandle = -2;            // -2 none, -1 moving, else handle id
        Point dragStart;
        Doc editUndo;
        bool dragChanged;
        TextBox textBox; Point textAt; Shape textShape;
        string filePath;
        bool dirty;
        public bool NoSave;
        public PracticePanel Practice;   // the practice checklist, when this editor is the practice picture
        RecentPanel recent;
        ToolStripMenuItem recentItem;
        ToolStripStatusLabel undoLink;
        ToolStripDropDownButton zoomPct;
        ToolStripButton stampBtn;
        ToolStripMenuItem namesItem;
        string stampKind = "check";
        Rectangle near;
        ScrollPanel scroll; Canvas canvas; ToolStrip bar; StatusStrip status;
        ToolStripStatusLabel info, msg;
        Dictionary<Tool, ToolStripButton> toolButtons = new Dictionary<Tool, ToolStripButton>();
        List<ToolStripButton> colorButtons = new List<ToolStripButton>(), sizeButtons = new List<ToolStripButton>();
        ToolStripButton undoBtn, redoBtn, fillBtn;
        bool filled;
        public static readonly Color[] Palette = {
            Color.FromArgb(229, 57, 53), Color.FromArgb(251, 140, 0), Color.FromArgb(253, 216, 53), Color.FromArgb(67, 160, 71),
            Color.FromArgb(30, 136, 229), Color.FromArgb(142, 36, 170), Color.FromArgb(33, 33, 33), Color.White };
        static readonly string[] ColorNames = { "Red", "Orange", "Yellow", "Green", "Blue", "Purple", "Black", "White" };

        public Editor(Bitmap img, string path, Rectangle nearScreen, string firstMessage)
        {
            doc = new Doc(); doc.Base = img;
            filePath = path; near = nearScreen; color = Palette[0];
            Icon = App.AppIcon;
            BackColor = Color.FromArgb(24, 24, 27);
            KeyPreview = true;
            StartPosition = FormStartPosition.Manual;
            Font = new Font("Segoe UI", 9.5f);
            MinimumSize = new Size(560, 300);

            bar = BuildBar();
            ApplyToolNames();
            status = new StatusStrip { Renderer = new DarkRenderer(), SizingGrip = true };
            info = new ToolStripStatusLabel { ForeColor = Color.FromArgb(200, 200, 205) };
            msg = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleRight, ForeColor = Color.FromArgb(120, 200, 140) };
            undoLink = new ToolStripStatusLabel("Undo") { IsLink = true, Visible = false, LinkColor = Color.FromArgb(90, 190, 255), ActiveLinkColor = Color.White, Font = new Font("Segoe UI Semibold", 9.5f) };
            undoLink.Click += delegate { UndoDelete(); };
            status.Items.Add(info); status.Items.Add(msg); status.Items.Add(undoLink);
            // view zoom: only changes how big you see it, never the picture
            var zf = new Font("Segoe UI Semibold", 10.5f);
            var zOut = new ToolStripStatusLabel("−") { Font = zf, ToolTipText = "Zoom out (Ctrl+− or Ctrl+mouse wheel)", Padding = new Padding(6, 0, 6, 0) };
            var zIn = new ToolStripStatusLabel("+") { Font = zf, ToolTipText = "Zoom in (Ctrl++ or Ctrl+mouse wheel)", Padding = new Padding(6, 0, 6, 0) };
            zoomPct = new ToolStripDropDownButton("100%") { ToolTipText = "Zoom level – pick one", ShowDropDownArrow = true };
            zoomPct.DropDown = new ToolStripDropDownMenu { Renderer = new DarkRenderer(), ShowImageMargin = false };
            foreach (int pc in new[] { 25, 50, 75, 100, 150, 200, 300, 400 })
            {
                int z = pc;
                zoomPct.DropDownItems.Add(new ToolStripMenuItem(z + "%", null, delegate { SetZoom(z / 100f); }) { ShortcutKeyDisplayString = z == 100 ? "Ctrl+1" : null });
            }
            zoomPct.DropDownItems.Add(new ToolStripSeparator());
            zoomPct.DropDownItems.Add(new ToolStripMenuItem("Fit in window", null, delegate { FitNow(); }) { ShortcutKeyDisplayString = "Ctrl+0" });
            var zFit = new ToolStripStatusLabel("Fit") { ToolTipText = "Fit the whole picture in the window (Ctrl+0)", Padding = new Padding(6, 0, 4, 0) };
            zOut.Click += delegate { ZoomBy(1 / 1.25f); };
            zIn.Click += delegate { ZoomBy(1.25f); };
            zFit.Click += delegate { FitNow(); };
            foreach (var l in new[] { zOut, zIn, zFit }) { l.ForeColor = Color.FromArgb(220, 220, 228); var ll = l; l.MouseEnter += delegate { ll.ForeColor = Color.FromArgb(90, 190, 255); }; l.MouseLeave += delegate { ll.ForeColor = Color.FromArgb(220, 220, 228); }; }
            status.Items.Add(zOut); status.Items.Add(zoomPct); status.Items.Add(zIn); status.Items.Add(zFit);

            scroll = new ScrollPanel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.FromArgb(24, 24, 27) };
            scroll.CtrlWheel = delta => SetZoom(zoom * (delta > 0 ? 1.15f : 1 / 1.15f), scroll.PointToClient(Cursor.Position));   // toward the pointer
            canvas = new Canvas { Ed = this, Cursor = Cursors.Cross };
            scroll.Controls.Add(canvas);
            scroll.Resize += delegate { if (fitMode) FitZoom(); LayoutCanvas(); };

            recent = new RecentPanel { Dock = DockStyle.Right, Visible = Settings.Current.ShowRecent, Current = filePath };
            recent.Pick = p => SwitchTo(p);
            recent.OpenNew = p => { try { new Editor(App.Load(p), p, Bounds, "Opened " + Path.GetFileName(p)).Show(); } catch (Exception ex) { App.Log("open: " + ex.Message); } };
            recent.HideStrip = () => ShowRecent(false);
            recent.BeforeUse = p => { if (string.Equals(p, filePath, StringComparison.OrdinalIgnoreCase)) SaveNow(false); };
            recent.Deleted = (ps, id) => OnDeleted(ps, id);
            recent.Combined = (p, n) => { SwitchTo(p); recent.EnsureVisible(p); msg.Text = "Combined " + n + " captures into one  ·  copied  ·  saved"; };

            Controls.Add(scroll);
            Controls.Add(recent);
            Controls.Add(bar);
            Controls.Add(status);

            PlaceWindow();
            UpdateUi();
            msg.Text = firstMessage;
        }

        // ---- toolbar
        ToolStrip BuildBar()
        {
            int ip = (int)Math.Round(IconPx * App.Scale);
            var t = new ToolStrip { Renderer = new DarkRenderer(), GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(6, 4, 6, 4), ImageScalingSize = new Size(ip, ip), Font = new Font("Segoe UI", 9.5f) };
            AddIconTool(t, Tool.Select, "Select (V) – click a shape to move it, drag its handles to resize, Delete removes it. Any tool can grab shapes too.");
            AddIconTool(t, Tool.Arrow, "Arrow (A)  ·  hold Shift to snap to 45°  ·  drag the middle handle of any arrow to bend it");
            AddIconTool(t, Tool.CurvedArrow, "Curved arrow (Shift+A)  ·  drag the middle handle to change the bend");
            AddIconTool(t, Tool.Box, "Box (R)  ·  hold Shift for a square");
            AddIconTool(t, Tool.Ellipse, "Oval (O)  ·  hold Shift for a circle");
            AddIconTool(t, Tool.Star, "Star (S)  ·  hold Shift for an even star");
            AddIconTool(t, Tool.Line, "Line (L)  ·  hold Shift to snap to 45°");
            var fillPic = ToolIcon(Tool.Box, true);
            fillBtn = new ToolStripButton { DisplayStyle = ToolStripItemDisplayStyle.Image, Image = fillPic, ToolTipText = "Filled boxes, ovals and stars (F)" };
            toolPics[fillBtn] = new[] { fillPic, Tint(fillPic) };
            fillBtn.Click += delegate { filled = !filled; ApplyToSelected(s => { if (s.Kind == Tool.Box || s.Kind == Tool.Ellipse || s.Kind == Tool.Star) s.Filled = filled; }); UpdateUi(); };
            t.Items.Add(fillBtn);
            t.Items.Add(new ToolStripSeparator());
            AddIconTool(t, Tool.Callout, "Callout bubble (K) – drag the bubble, type, Enter. Drag the tail's handle to point it.");
            AddIconTool(t, Tool.Text, "Text (T) – click, type, Enter to finish, Shift+Enter for a new line. Double-click text to change it.");
            AddIconTool(t, Tool.Step, "Numbered steps (N) – click to drop 1, 2, 3…");
            // stamps: the button drops the current stamp, the small arrow picks which one
            int sp = (int)Math.Round(IconPx * App.Scale);
            stampBtn = new ToolStripButton { DisplayStyle = ToolStripItemDisplayStyle.Image, Image = Stamps.Icon(stampKind, sp), ToolTipText = "Stamp (P) – click to drop a tick, cross, warning, star… Pick which with the arrow; drag its corners to resize." };
            stampBtn.Click += delegate { SetTool(Tool.Stamp); };
            toolButtons[Tool.Stamp] = stampBtn; t.Items.Add(stampBtn);
            var stampPick = new ToolStripDropDownButton { DisplayStyle = ToolStripItemDisplayStyle.None, ShowDropDownArrow = true, ToolTipText = "Pick a stamp", AutoSize = false, Width = (int)(12 * App.Scale) };
            stampPick.DropDown = new ToolStripDropDownMenu { Renderer = new DarkRenderer(), ShowImageMargin = true, ImageScalingSize = new Size(sp + 6, sp + 6) };
            for (int i = 0; i < Stamps.Kinds.Length; i++)
            {
                string k = Stamps.Kinds[i];
                stampPick.DropDownItems.Add(new ToolStripMenuItem(Stamps.Names[i], Stamps.Icon(k, sp + 6), delegate
                {
                    stampKind = k; stampBtn.Image = Stamps.Icon(k, sp); SetTool(Tool.Stamp);
                    msg.Text = "Click where the " + Stamps.Names[Array.IndexOf(Stamps.Kinds, k)].ToLower() + " stamp should go";
                }));
            }
            t.Items.Add(stampPick);
            AddIconTool(t, Tool.Highlight, "Highlighter (H)");
            AddIconTool(t, Tool.Pen, "Pen (D) – draw freehand. Drag its corners afterwards to stretch it.");
            AddIconTool(t, Tool.Eraser, "Eraser (E) – rub over marks to remove them (pen strokes, arrows, boxes…). The picture itself isn't changed.");
            AddIconTool(t, Tool.Magnifier, "Magnifier callout (M) – adds a zoomed-in circle to the picture: drag over a small area and the circle appears beside it. (To zoom your view, use − / + at the bottom right, or Ctrl+mouse wheel.)");
            AddIconTool(t, Tool.Spotlight, "Spotlight (G) – drag an area to keep bright; everything else dims.");
            AddIconTool(t, Tool.Blur, "Blur (B) – pixelate an area");
            var blurText = new ToolStripSplitButton("Blur text", App.Icon16("tool-blurtext", IconPx)) { ToolTipText = "Find every bit of text and pixelate it (Shift+B). The arrow: blur only private details (Ctrl+Shift+B). Click a blurred box and press Delete to un-blur it." };
            blurText.ButtonClick += delegate { BlurAllText(); };
            blurText.DropDown = new ToolStripDropDownMenu { Renderer = new DarkRenderer(), ShowImageMargin = false };
            blurText.DropDownItems.Add(new ToolStripMenuItem("Blur all text", null, delegate { BlurAllText(); }) { ShortcutKeyDisplayString = "Shift+B" });
            blurText.DropDownItems.Add(new ToolStripMenuItem("Blur private details only", null, delegate { BlurPrivate(); }) { ShortcutKeyDisplayString = "Ctrl+Shift+B", ToolTipText = "Dates, phone numbers, emails, ID numbers and what follows labels like MRN: or DOB. Check names and addresses yourself." });
            t.Items.Add(blurText);
            AddIconTool(t, Tool.Crop, "Crop (C)");
            t.Items.Add(BuildEffectsMenu());
            t.Items.Add(BuildImageMenu());
            t.Items.Add(new ToolStripSeparator());
            for (int i = 0; i < Palette.Length; i++)
            {
                var c = Palette[i];
                var b = new ToolStripButton { DisplayStyle = ToolStripItemDisplayStyle.Image, Image = Swatch(c), ImageScaling = ToolStripItemImageScaling.None, ToolTipText = ColorNames[i] + " (" + (i + 1) + ")", Tag = c };
                b.Click += delegate { SetColor(c); };
                colorButtons.Add(b); t.Items.Add(b);
            }
            t.Items.Add(new ToolStripSeparator());
            string[] sizeNames = { "Thin", "Medium", "Thick" };
            for (int i = 0; i < 3; i++)
            {
                int k = i;
                var b = new ToolStripButton { DisplayStyle = ToolStripItemDisplayStyle.Image, Image = SizeIcon(i), ImageScaling = ToolStripItemImageScaling.None, ToolTipText = sizeNames[i] + " lines and text" };
                b.Click += delegate { SetSize(k); };
                sizeButtons.Add(b); t.Items.Add(b);
            }
            t.Items.Add(new ToolStripSeparator());
            var undoArt = App.Icon16("tool-undo", IconPx); var redoArt = App.Icon16("tool-redo", IconPx);
            undoBtn = new ToolStripButton(undoArt != null ? "" : "↶", undoArt, delegate { Undo(); }) { ToolTipText = "Undo (Ctrl+Z)" };
            redoBtn = new ToolStripButton(redoArt != null ? "" : "↷", redoArt, delegate { Redo(); }) { ToolTipText = "Redo (Ctrl+Y)" };
            t.Items.Add(undoBtn); t.Items.Add(redoBtn);

            var doneArt = App.Icon16("tool-done", IconPx);
            var done = new ToolStripButton(doneArt != null ? "Done" : "✔  Done", doneArt, delegate { SaveNow(); Close(); }) { Alignment = ToolStripItemAlignment.Right, ToolTipText = "Save, copy to clipboard and close (Ctrl+Enter)" };
            t.Items.Add(done);
            var more = new ToolStripDropDownButton("More", App.Icon16("tool-more", IconPx)) { Alignment = ToolStripItemAlignment.Right };
            more.DropDown = new ToolStripDropDownMenu { Renderer = new DarkRenderer(), ShowImageMargin = false };
            more.DropDownItems.Add(new ToolStripMenuItem("Save a copy as…", null, delegate { SaveAs(); }) { ShortcutKeyDisplayString = "Ctrl+S" });
            more.DropDownItems.Add(new ToolStripMenuItem("Show in folder", null, delegate { App.ShowInFolder(filePath); }));
            more.DropDownItems.Add(new ToolStripMenuItem("Open the library", null, delegate { LibraryForm.Open(); }));
            recentItem = new ToolStripMenuItem("Show recent captures", null, delegate { ShowRecent(!recent.Visible); }) { Checked = Settings.Current.ShowRecent, ShortcutKeyDisplayString = "F9" };
            more.DropDownItems.Add(recentItem);
            namesItem = new ToolStripMenuItem("Show tool names", null, delegate { ShowToolNames(!Settings.Current.ShowToolNames); }) { Checked = Settings.Current.ShowToolNames };
            more.DropDownItems.Add(namesItem);
            gridItem = new ToolStripMenuItem("Show grid", null, delegate { ShowGrid(!Settings.Current.EditorGrid); }) { Checked = Settings.Current.EditorGrid, ShortcutKeyDisplayString = "Ctrl+G" };
            more.DropDownItems.Add(gridItem);
            more.DropDownOpening += delegate { gridItem.Checked = Settings.Current.EditorGrid; };   // another editor may have changed it
            more.DropDownItems.Add(new ToolStripMenuItem("Keyboard shortcuts", null, delegate { ShortcutsForm.Open(this); }) { ShortcutKeyDisplayString = "F1" });
            App.MenuIcons(more.DropDown, "Save a copy", "menu-saveas", "Show in folder", "menu-showfolder", "Open the library", "menu-library", "Show recent", "more-recent", "Keyboard shortcuts", "menu-settings");
            t.Items.Add(more);
            t.Items.Add(new ToolStripButton("Pin", App.Icon16("tool-pin", IconPx), delegate { PinNow(); }) { Alignment = ToolStripItemAlignment.Right, ToolTipText = "Keep this picture floating on top of everything, then close the editor (Ctrl+P)" });
            t.Items.Add(new ToolStripButton("Copy", App.Icon16("tool-copy", IconPx), delegate { CopyNow(); }) { Alignment = ToolStripItemAlignment.Right, ToolTipText = "Copy to clipboard (Ctrl+C)" });
            t.Items.Add(new ToolStripButton("Copy text", App.Icon16("tool-copytext", IconPx), delegate { CopyTextNow(); }) { Alignment = ToolStripItemAlignment.Right, ToolTipText = "Read the words in the picture and copy them (Ctrl+Shift+C)" });

            return t;
        }

        // "Effects" drop-down: border, shadow, rounded corners, torn edge. They show on the canvas (except the
        // shadow) and are added to the picture when it's saved, copied or pinned.
        ToolStripDropDownButton effectsBtn;
        ToolStripDropDownButton BuildEffectsMenu()
        {
            effectsBtn = new ToolStripDropDownButton("Effects") { ToolTipText = "Border, shadow, rounded corners, torn edge – added when you save or copy" };
            var dd = new ToolStripDropDownMenu { Renderer = new DarkRenderer(), ShowImageMargin = false, ShowCheckMargin = true };
            effectsBtn.DropDown = dd;
            var none = new ToolStripMenuItem("No border", null, delegate { SetFx(f => f.Border = 0); });
            var thin = new ToolStripMenuItem("Thin border", null, delegate { SetFx(f => { f.Border = 1; f.BorderColor = BorderInk(); }); });
            var thick = new ToolStripMenuItem("Thick border", null, delegate { SetFx(f => { f.Border = 2; f.BorderColor = BorderInk(); }); });
            var shadow = new ToolStripMenuItem("Drop shadow", null, delegate { SetFx(f => f.Shadow = !f.Shadow); });
            var round = new ToolStripMenuItem("Rounded corners", null, delegate { SetFx(f => f.Round = !f.Round); });
            var torn = new ToolStripMenuItem("Torn bottom edge", null, delegate { SetFx(f => f.Torn = !f.Torn); });
            var off = new ToolStripMenuItem("Turn all off", null, delegate { SetFx(f => { f.Border = 0; f.Shadow = f.Round = f.Torn = false; f.MaxWidth = 0; }); });
            // size when saved / copied (handy for email and chat)
            var sizes = new[] { 0, 1600, 1200, 800, -50 };
            var sizeNames = new[] { "Full size", "At most 1600 px wide", "At most 1200 px wide", "At most 800 px wide", "Half size" };
            var sizeItems = new List<ToolStripMenuItem>();
            for (int i = 0; i < sizes.Length; i++)
            {
                int mw = sizes[i];
                sizeItems.Add(new ToolStripMenuItem(sizeNames[i], null, delegate { SetFx(f => f.MaxWidth = mw); }));
            }
            var sizeHead = new ToolStripMenuItem("Size when saved or copied:") { Enabled = false };
            dd.Items.AddRange(new ToolStripItem[] { none, thin, thick, new ToolStripSeparator(), shadow, round, torn, new ToolStripSeparator(), sizeHead });
            dd.Items.AddRange(sizeItems.ToArray());
            dd.Items.AddRange(new ToolStripItem[] { new ToolStripSeparator(), off, new ToolStripMenuItem("The border uses the colour picked on the toolbar") { Enabled = false } });
            dd.Opening += delegate
            {
                var fx = doc.Fx;
                none.Checked = fx.Border == 0; thin.Checked = fx.Border == 1; thick.Checked = fx.Border == 2;
                shadow.Checked = fx.Shadow; round.Checked = fx.Round; torn.Checked = fx.Torn; off.Enabled = fx.Any;
                for (int i = 0; i < sizes.Length; i++) sizeItems[i].Checked = fx.MaxWidth == sizes[i];
            };
            return effectsBtn;
        }

        // "Image" drop-down: rotate, flip, resize. These change the picture itself, so the marks are drawn into it first.
        ToolStripDropDownButton BuildImageMenu()
        {
            var b = new ToolStripDropDownButton("Image") { ToolTipText = "Rotate, flip or resize the picture" };
            var dd = new ToolStripDropDownMenu { Renderer = new DarkRenderer(), ShowImageMargin = false };
            b.DropDown = dd;
            dd.Items.Add(new ToolStripMenuItem("Rotate right", null, delegate { ImageOp("Rotated right", x => { x.RotateFlip(RotateFlipType.Rotate90FlipNone); return x; }); }) { ShortcutKeyDisplayString = "Ctrl+R" });
            dd.Items.Add(new ToolStripMenuItem("Rotate left", null, delegate { ImageOp("Rotated left", x => { x.RotateFlip(RotateFlipType.Rotate270FlipNone); return x; }); }) { ShortcutKeyDisplayString = "Ctrl+Shift+R" });
            dd.Items.Add(new ToolStripMenuItem("Flip left to right", null, delegate { ImageOp("Flipped left to right", x => { x.RotateFlip(RotateFlipType.RotateNoneFlipX); return x; }); }));
            dd.Items.Add(new ToolStripMenuItem("Flip upside down", null, delegate { ImageOp("Flipped upside down", x => { x.RotateFlip(RotateFlipType.RotateNoneFlipY); return x; }); }));
            dd.Items.Add(new ToolStripSeparator());
            dd.Items.Add(new ToolStripMenuItem("Resize picture or canvas…", null, delegate { ResizeDialog(); }) { ShortcutKeyDisplayString = "Ctrl+Shift+S" });
            dd.Items.Add(new ToolStripSeparator());
            dd.Items.Add(new ToolStripMenuItem("These draw your marks into the picture (Undo still works)") { Enabled = false });
            App.MenuIcons(dd, "Rotate right", "v12-rotateright", "Rotate left", "v12-rotateleft", "Flip left to right", "v12-flip",
                "Flip upside down", "v12-flip", "Resize picture", "v12-resize");
            foreach (ToolStripItem it in dd.Items)
                if (it.Text == "Flip upside down" && it.Image != null) it.Image.RotateFlip(RotateFlipType.Rotate90FlipNone);   // mirror line across
            var pic = App.Icon16("v12-rotateright", IconPx);
            if (pic != null) { b.Image = pic; b.ImageScaling = ToolStripItemImageScaling.None; b.DisplayStyle = ToolStripItemDisplayStyle.ImageAndText; }
            return b;
        }

        // Replace the picture with op(flattened picture). Effects stay on; marks become part of the picture.
        void ImageOp(string done, Func<Bitmap, Bitmap> op)
        {
            CommitText();
            Bitmap flat = Draw.Flatten(doc, false), result;
            try { result = op(flat); }
            catch (Exception ex) { flat.Dispose(); msg.Text = "Couldn't do that: " + ex.Message; return; }
            if (result == null) { flat.Dispose(); return; }
            if (!ReferenceEquals(result, flat)) flat.Dispose();
            Push();
            var d = new Doc { Base = result, Fx = doc.Fx };
            doc = d;
            selected = null; drawing = null;
            fitMode = true; FitZoom(); LayoutCanvas();
            Changed();
            msg.Text = done + "  ·  " + result.Width + " × " + result.Height + " px";
        }

        void ResizeDialog()
        {
            CommitText();
            using (var f = new ResizeForm(doc.Base.Size))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                var want = f.Result; bool canvasMode = f.CanvasMode; Color fill = f.Fill;
                if (want == doc.Base.Size) return;
                ImageOp(canvasMode ? "Canvas changed" : "Resized", src => canvasMode ? ResizeForm.CanvasTo(src, want, fill) : ResizeForm.ScaleTo(src, want));
            }
        }

        // black/white picks look odd as a frame; use a soft dark grey for black
        Color BorderInk() { return color.ToArgb() == Palette[6].ToArgb() ? Color.FromArgb(60, 60, 64) : color; }

        void SetFx(Action<Effects> change)
        {
            CommitText();
            Push();
            doc.Fx = doc.Fx.With(change);
            Changed();
            if (doc.Fx.Any) msg.Text = "Effects are added when you save, copy or pin" + (doc.Fx.Shadow || doc.Fx.MaxWidth != 0 ? " (the shadow and size only show there)" : "");
        }

        // ---- tool names under the icons (More > Show tool names)
        static readonly Dictionary<Tool, string> ToolNames = new Dictionary<Tool, string> {
            { Tool.Select, "Select" }, { Tool.Arrow, "Arrow" }, { Tool.Box, "Box" }, { Tool.Ellipse, "Oval" }, { Tool.Star, "Star" }, { Tool.Line, "Line" },
            { Tool.Callout, "Callout" }, { Tool.Text, "Text" }, { Tool.Step, "Steps" }, { Tool.Stamp, "Stamp" }, { Tool.Highlight, "Highlight" },
            { Tool.Magnifier, "Magnify" }, { Tool.Spotlight, "Spotlight" }, { Tool.Blur, "Blur" }, { Tool.Crop, "Crop" },
            { Tool.CurvedArrow, "Curve" }, { Tool.Pen, "Pen" }, { Tool.Eraser, "Eraser" } };
        Font nameFont = new Font("Segoe UI", 7.5f);

        void ShowToolNames(bool on)
        {
            Settings.Current.ShowToolNames = on; Settings.Current.Save();
            if (namesItem != null) namesItem.Checked = on;
            ApplyToolNames();
        }

        ToolStripMenuItem gridItem;
        void ShowGrid(bool on)
        {
            Settings.Current.EditorGrid = on; Settings.Current.Save();
            foreach (var ed in Application.OpenForms.OfType<Editor>()) ed.canvas.Invalidate();
            msg.Text = on ? "Grid on: lines every 50 pixels, not saved in the picture" : "Grid off";
        }

        void ApplyToolNames()
        {
            bool on = Settings.Current.ShowToolNames;
            bar.SuspendLayout();
            foreach (var kv in toolButtons)
            {
                string n; if (!ToolNames.TryGetValue(kv.Key, out n)) continue;
                var b = kv.Value;
                b.Text = on ? n : ""; b.Font = nameFont;
                b.DisplayStyle = on ? ToolStripItemDisplayStyle.ImageAndText : ToolStripItemDisplayStyle.Image;
                b.TextImageRelation = TextImageRelation.ImageAboveText;
            }
            if (fillBtn != null) { fillBtn.Text = on ? "Fill" : ""; fillBtn.Font = nameFont; fillBtn.DisplayStyle = on ? ToolStripItemDisplayStyle.ImageAndText : ToolStripItemDisplayStyle.Image; fillBtn.TextImageRelation = TextImageRelation.ImageAboveText; }
            bar.ResumeLayout(); bar.PerformLayout();
        }

        const int IconPx = 18;
        static readonly Dictionary<Tool, string> ToolArt = new Dictionary<Tool, string> {
            { Tool.Select, "select" }, { Tool.Arrow, "arrow" }, { Tool.Box, "box" }, { Tool.Ellipse, "oval" }, { Tool.Star, "star" }, { Tool.Line, "line" },
            { Tool.Callout, "callout" }, { Tool.Text, "text" }, { Tool.Step, "step" }, { Tool.Highlight, "highlight" }, { Tool.Magnifier, "magnifier" },
            { Tool.Spotlight, "spotlight" }, { Tool.Blur, "blur" }, { Tool.Crop, "crop" } };
        static readonly Dictionary<Tool, string> V12Art = new Dictionary<Tool, string> { { Tool.Pen, "pen" }, { Tool.Eraser, "eraser" }, { Tool.CurvedArrow, "curvedarrow" } };

        void AddIconTool(ToolStrip t, Tool k, string tip)
        {
            var pic = ToolIcon(k, false);
            var b = new ToolStripButton { DisplayStyle = ToolStripItemDisplayStyle.Image, Image = pic, ToolTipText = tip };
            b.Click += delegate { SetTool(k); };
            toolButtons[k] = b; t.Items.Add(b);
            toolPics[b] = new[] { pic, Tint(pic) };
        }

        // normal and "chosen" (blue) picture for each tool button
        Dictionary<ToolStripButton, Bitmap[]> toolPics = new Dictionary<ToolStripButton, Bitmap[]>();
        static readonly Color ChosenInk = Color.FromArgb(77, 182, 255);

        // Recolour the white/grey lines of an icon to the accent blue; coloured accents (yellow, blue) stay as they are.
        static Bitmap Tint(Bitmap src)
        {
            var b = new Bitmap(src);
            var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            var px = new int[b.Width * b.Height];
            Marshal.Copy(d.Scan0, px, 0, px.Length);
            for (int i = 0; i < px.Length; i++)
            {
                int a = (px[i] >> 24) & 255; if (a == 0) continue;
                int r = (px[i] >> 16) & 255, g = (px[i] >> 8) & 255, bl = px[i] & 255;
                int mx = Math.Max(r, Math.Max(g, bl)), mn = Math.Min(r, Math.Min(g, bl));
                if (mx - mn > 60) continue;                 // already coloured
                float k = mx / 255f;                        // keep light/dark shading
                px[i] = (a << 24) | ((int)(ChosenInk.R * k) << 16) | ((int)(ChosenInk.G * k) << 8) | (int)(ChosenInk.B * k);
            }
            Marshal.Copy(px, 0, d.Scan0, px.Length);
            b.UnlockBits(d);
            return b;
        }

        // 16px toolbar pictures, drawn here so they match.
        static Bitmap ToolIcon(Tool k, bool fill)
        {
            string name;
            if (k == Tool.Magnifier && !fill) return MagnifierIcon((int)Math.Round(IconPx * App.Scale));   // not a zoom glass: it adds a callout
            var pic = fill ? App.Icon16("tool-fill", IconPx)
                : k == Tool.Spotlight && App.Art("more-spotlight") != null ? App.Icon16("more-spotlight", IconPx)   // the clearer redo, once it exists
                : V12Art.TryGetValue(k, out name) && App.Art("v12-" + name) != null ? App.Icon16("v12-" + name, IconPx)   // 1.2 tools
                : ToolArt.TryGetValue(k, out name) ? App.Icon16("tool-" + name, IconPx) : null;
            if (pic != null) return pic;
            var b = new Bitmap(16, 16);
            using (var g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var ink = Color.FromArgb(230, 230, 235);
                using (var br = new SolidBrush(ink))
                using (var p = new Pen(ink, 1.6f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    switch (k)
                    {
                        case Tool.Select:
                            g.FillPolygon(br, new[] { new PointF(3, 1), new PointF(3, 13), new PointF(6, 10), new PointF(8.5f, 15), new PointF(10.5f, 14), new PointF(8, 9.2f), new PointF(12, 9.2f) });
                            break;
                        case Tool.Arrow:
                            using (var cap = new AdjustableArrowCap(3, 3, true)) { p.CustomEndCap = cap; g.DrawLine(p, 2, 14, 13, 3); }
                            break;
                        case Tool.Line: g.DrawLine(p, 2, 14, 14, 2); break;
                        case Tool.CurvedArrow:
                            using (var cap = new AdjustableArrowCap(3, 3, true)) { p.CustomEndCap = cap; g.DrawBezier(p, 2, 14, 2, 4, 9, 2.5f, 14, 5); }
                            break;
                        case Tool.Pen:
                            g.DrawBezier(p, 1.5f, 12, 4, 5, 7, 15, 9.5f, 9);
                            using (var tip = new Pen(ink, 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Triangle }) g.DrawLine(tip, 15, 1.5f, 10.6f, 6);
                            g.DrawLine(p, 10.6f, 6, 9.5f, 8.2f);
                            break;
                        case Tool.Eraser:
                            using (var m = new Matrix())
                            {
                                m.RotateAt(-35, new PointF(8, 8)); g.Transform = m;
                                using (var pb = new SolidBrush(Color.FromArgb(240, 120, 140))) g.FillRectangle(pb, 1.5f, 5, 7, 6);
                                g.DrawRectangle(p, 1.5f, 5, 13, 6);
                                g.ResetTransform();
                            }
                            g.DrawLine(p, 3, 15, 14, 15);
                            break;
                        case Tool.Callout:
                            using (var path = Draw.CalloutPaths(new Rectangle(1, 1, 14, 10), new Point(4, 15))[0]) g.DrawPath(p, path);
                            g.DrawLine(p, 4, 10.5f, 4, 15); g.DrawLine(p, 4, 15, 8, 10.5f);
                            break;
                        case Tool.Text:
                            using (var f = new Font("Segoe UI", 13f, FontStyle.Bold, GraphicsUnit.Pixel)) TextRenderer.DrawText(g, "T", f, new Rectangle(0, 0, 16, 16), ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                            break;
                        case Tool.Step:
                            g.FillEllipse(br, 1, 1, 14, 14);
                            using (var f = new Font("Segoe UI", 10f, FontStyle.Bold, GraphicsUnit.Pixel)) TextRenderer.DrawText(g, "1", f, new Rectangle(0, 0, 16, 16), Color.FromArgb(36, 36, 40), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                            break;
                        case Tool.Highlight:
                            using (var hb = new SolidBrush(Color.FromArgb(200, 253, 216, 53))) g.FillRectangle(hb, 1, 5, 14, 7);
                            g.DrawLine(p, 3, 8.5f, 13, 8.5f);
                            break;
                        case Tool.Magnifier:
                            g.DrawEllipse(p, 1.5f, 1.5f, 9, 9);
                            using (var hp = new Pen(ink, 2.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(hp, 10, 10, 14.5f, 14.5f);
                            break;
                        case Tool.Spotlight:
                            using (var db = new SolidBrush(Color.FromArgb(150, 150, 150, 160))) g.FillRectangle(db, 0, 2, 16, 12);
                            using (var lb = new SolidBrush(Color.White)) g.FillEllipse(lb, 4, 4, 8, 8);
                            break;
                        case Tool.Blur:
                            for (int y = 0; y < 4; y++) for (int x = 0; x < 4; x++)
                                using (var cb = new SolidBrush((x + y) % 2 == 0 ? ink : Color.FromArgb(110, 110, 118))) g.FillRectangle(cb, x * 4, y * 4, 4, 4);
                            break;
                        case Tool.Crop:
                            g.DrawLines(p, new[] { new PointF(4, 1), new PointF(4, 12), new PointF(15, 12) });
                            g.DrawLines(p, new[] { new PointF(1, 4), new PointF(12, 4), new PointF(12, 15) });
                            break;
                        default:
                            using (var path = Draw.Outline(k, k == Tool.Box ? new Rectangle(2, 3, 12, 10) : new Rectangle(1, 1, 14, 14)))
                            {
                                if (fill) g.FillPath(br, path); else g.DrawPath(p, path);
                            }
                            break;
                    }
                }
            }
            return b;
        }

        // The magnifier tool's picture: a small box joined to a big circle (what it actually draws).
        static Bitmap MagnifierIcon(int px)
        {
            var b = new Bitmap(px, px, PixelFormat.Format32bppArgb);
            float s = px / 18f;
            using (var g = Graphics.FromImage(b))
            using (var pen = new Pen(Color.FromArgb(235, 235, 240), 1.6f * s) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var acc = new Pen(Color.FromArgb(255, 214, 0), 1.6f * s))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.DrawRectangle(acc, 1.5f * s, 11f * s, 4.5f * s, 4.5f * s);            // the small area
                g.DrawLine(pen, 6f * s, 11f * s, 8.6f * s, 8.8f * s);                     // joined to
                g.DrawEllipse(pen, 7.5f * s, 1.2f * s, 9.3f * s, 9.3f * s);               // the zoomed circle
                g.DrawRectangle(pen, 10.6f * s, 4.3f * s, 3f * s, 3f * s);               // with the area big inside
            }
            return b;
        }

        static Bitmap Swatch(Color c)
        {
            var b = new Bitmap(16, 16);
            using (var g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var br = new SolidBrush(c)) g.FillEllipse(br, 1, 1, 14, 14);
                using (var p = new Pen(Color.FromArgb(120, 255, 255, 255), 1f)) g.DrawEllipse(p, 1, 1, 14, 14);
            }
            return b;
        }

        static Bitmap SizeIcon(int i)
        {
            var b = new Bitmap(16, 16);
            using (var g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var p = new Pen(Color.FromArgb(230, 230, 235), new[] { 1.5f, 3f, 5f }[i])) { p.StartCap = LineCap.Round; p.EndCap = LineCap.Round; g.DrawLine(p, 3, 8, 13, 8); }
            }
            return b;
        }

        void SetTool(Tool k)
        {
            CommitText();
            tool = k;
            if (k == Tool.Crop) selected = null;
            UpdateUi(); canvas.Invalidate();
        }

        void SetColor(Color c) { color = c; ApplyToSelected(s => s.Color = c); UpdateUi(); }

        void SetSize(int k)
        {
            size = k;
            ApplyToSelected(s => { s.Size = k; if (s.Kind == Tool.Magnifier) s.Zoom = Draw.Zooms[k]; });
            UpdateUi();
        }

        // Change the selected shape (as a new copy, so undo keeps the old one).
        void ApplyToSelected(Action<Shape> change)
        {
            if (selected == null) return;
            int i = doc.Shapes.IndexOf(selected);
            if (i < 0) { selected = null; return; }
            Push();
            var c = selected.Copy();
            change(c);
            doc.Shapes[i] = c; selected = c;
            Changed();
        }

        void UpdateUi()
        {
            foreach (var kv in toolButtons)
            {
                bool on = kv.Key == tool;
                kv.Value.Checked = on;
                Bitmap[] pics;
                if (toolPics.TryGetValue(kv.Value, out pics) && kv.Value.Image != pics[on ? 1 : 0]) kv.Value.Image = pics[on ? 1 : 0];
            }
            Bitmap[] fp;
            if (fillBtn != null && toolPics.TryGetValue(fillBtn, out fp) && fillBtn.Image != fp[filled ? 1 : 0]) fillBtn.Image = fp[filled ? 1 : 0];
            foreach (var b in colorButtons) b.Checked = (Color)b.Tag == color;
            for (int i = 0; i < sizeButtons.Count; i++) sizeButtons[i].Checked = i == size;
            undoBtn.Enabled = undo.Count > 0; redoBtn.Enabled = redo.Count > 0;
            fillBtn.Checked = filled;
            if (effectsBtn != null) { effectsBtn.Text = doc.Fx.Any ? "Effects •" : "Effects"; effectsBtn.ForeColor = doc.Fx.Any ? Color.FromArgb(90, 190, 255) : Color.Empty; }
            canvas.Cursor = tool == Tool.Text ? Cursors.IBeam : tool == Tool.Select ? Cursors.Default : Cursors.Cross;
            Text = "Pixquill – " + Path.GetFileName(filePath) + (dirty ? " •" : "");
            info.Text = doc.Base.Width + " × " + doc.Base.Height + " px";
            if (zoomPct != null) zoomPct.Text = Math.Round(zoom * 100) + "%" + (fitMode ? " (fit)" : "");
        }

        // ---- layout
        void PlaceWindow()
        {
            var wa = Screen.FromRectangle(near).WorkingArea;
            int chromeW = 40 + (recent != null && recent.Visible ? recent.Width : 0), chromeH = 130;
            float availW = wa.Width * 0.9f - chromeW, availH = wa.Height * 0.9f - chromeH;
            zoom = FitFor(availW, availH);
            int w = Math.Max(1240, (int)(doc.Base.Width * zoom) + chromeW);
            int h = Math.Max(420, (int)(doc.Base.Height * zoom) + chromeH);
            w = Math.Min(w, wa.Width); h = Math.Min(h, wa.Height);
            Bounds = new Rectangle(wa.X + (wa.Width - w) / 2, wa.Y + (wa.Height - h) / 2, w, h);
            LayoutCanvas();
        }

        void FitZoom()
        {
            var cs = scroll.ClientSize;
            if (cs.Width < 50 || cs.Height < 50) return;
            zoom = FitFor(cs.Width - 24f - SystemInformation.VerticalScrollBarWidth, cs.Height - 24f);
            UpdateUi();
        }

        // Tall pictures (scrolling captures) fit by width and scroll; others fit entirely.
        float FitFor(float w, float h)
        {
            float all = Math.Min(w / doc.Base.Width, h / doc.Base.Height);
            float byWidth = w / doc.Base.Width;
            bool tall = doc.Base.Height > doc.Base.Width * 1.5f && doc.Base.Height * all < h * 0.6f;
            return Math.Min(1f, tall ? byWidth : all);
        }

        // Change the view zoom, keeping whatever is in the middle of the window in the middle.
        void SetZoom(float z) { var cs = scroll.ClientSize; SetZoom(z, new Point(cs.Width / 2, cs.Height / 2)); }

        // ...keeping the picture point under "anchor" (a spot in the scroll area, e.g. the mouse) where it is.
        void SetZoom(float z, Point anchor)
        {
            var cs = scroll.ClientSize;
            float cx = (anchor.X - canvas.Left) / zoom, cy = (anchor.Y - canvas.Top) / zoom;
            fitMode = false;
            zoom = Math.Max(0.1f, Math.Min(8f, z));
            LayoutCanvas();
            var want = new Point((int)(12 + cx * zoom - anchor.X), (int)(12 + cy * zoom - anchor.Y));
            scroll.AutoScrollPosition = want;
            LayoutCanvas(); UpdateUi(); canvas.Invalidate();
        }

        void ZoomBy(float f)
        {
            // step through tidy levels (…, 50%, 63%, 80%, 100%, 125%, …) so you can always land back on 100%
            float next = zoom * f;
            if ((zoom < 1f && next > 1f) || (zoom > 1f && next < 1f)) next = 1f;
            SetZoom(next);
        }

        void FitNow() { fitMode = true; FitZoom(); LayoutCanvas(); UpdateUi(); canvas.Invalidate(); }

        void LayoutCanvas()
        {
            var sz = new Size((int)Math.Ceiling(doc.Base.Width * zoom), (int)Math.Ceiling(doc.Base.Height * zoom));
            canvas.Size = sz;
            var cs = scroll.ClientSize;
            int x = Math.Max(12, (cs.Width - sz.Width) / 2), y = Math.Max(12, (cs.Height - sz.Height) / 2);
            canvas.Location = new Point(x + scroll.AutoScrollPosition.X, y + scroll.AutoScrollPosition.Y);
            scroll.AutoScrollMinSize = new Size(sz.Width + 24, sz.Height + 24);
            canvas.Invalidate();
        }

        // ---- painting
        public void PaintCanvas(Graphics g)
        {
            g.InterpolationMode = zoom < 1f ? InterpolationMode.HighQualityBilinear : InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.ScaleTransform(zoom, zoom);
            g.DrawImage(doc.Base, new Rectangle(0, 0, doc.Base.Width, doc.Base.Height));
            g.PixelOffsetMode = PixelOffsetMode.Default;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            Draw.Render(g, doc, drawing);
            if (doc.Fx.Looks)
            {
                // preview: corners / torn edge cut away, border drawn (the shadow only shows in the saved picture)
                var area = new RectangleF(0, 0, doc.Base.Width, doc.Base.Height);
                using (var path = doc.Fx.Outline(area))
                using (var reg = new Region(area))
                using (var bg = new SolidBrush(scroll.BackColor))
                { reg.Exclude(path); g.FillRegion(bg, reg); }
                if (doc.Fx.Border > 0)
                {
                    float bw = doc.Fx.BorderWidth; var inner = area; inner.Inflate(-bw / 2, -bw / 2);
                    using (var bp = doc.Fx.Outline(inner)) using (var pen = new Pen(doc.Fx.BorderColor, bw) { LineJoin = LineJoin.Round }) g.DrawPath(pen, bp);
                }
            }
            if (Settings.Current.EditorGrid)
            {
                var all = new Rectangle(0, 0, doc.Base.Width, doc.Base.Height);
                App.DrawGrid(g, all, all, zoom);
            }
            if (drawing != null && (drawing.Kind == Tool.Crop || drawing.Kind == Tool.Spotlight))
            {
                var r = Draw.Norm(drawing.A, drawing.B);
                if (drawing.Kind == Tool.Crop)
                    using (var reg = new Region(new Rectangle(0, 0, doc.Base.Width, doc.Base.Height)))
                    using (var b = new SolidBrush(Color.FromArgb(140, 0, 0, 0)))
                    {
                        reg.Exclude(r);
                        g.FillRegion(b, reg);
                    }
                using (var p = new Pen(Color.White, 1.5f / zoom)) { p.DashStyle = DashStyle.Dash; g.DrawRectangle(p, r); }
            }
            if (selected != null && doc.Shapes.Contains(selected) && textShape != selected)
            {
                var bnd = Draw.Bounds(selected);
                bnd.Inflate(4 / zoom, 4 / zoom);
                using (var p = new Pen(App.Accent, 1.2f / zoom)) { p.DashStyle = DashStyle.Dash; g.DrawRectangle(p, bnd.X, bnd.Y, bnd.Width, bnd.Height); }
                float hs = 9 / zoom;
                foreach (var h in Draw.Handles(selected))
                {
                    var hr = new RectangleF(h.Value.X - hs / 2, h.Value.Y - hs / 2, hs, hs);
                    g.FillRectangle(Brushes.White, hr);
                    using (var p = new Pen(App.Accent, 1.5f / zoom)) g.DrawRectangle(p, hr.X, hr.Y, hr.Width, hr.Height);
                }
            }
        }

        Point ToImg(Point p)
        {
            return new Point((int)Math.Floor(p.X / zoom), (int)Math.Floor(p.Y / zoom));
        }

        Point Clamp(Point p)
        {
            return new Point(Math.Max(0, Math.Min(doc.Base.Width - 1, p.X)), Math.Max(0, Math.Min(doc.Base.Height - 1, p.Y)));
        }

        int HandleAt(Shape s, Point p)
        {
            float tol = 8 / zoom;
            foreach (var h in Draw.Handles(s))
                if (Math.Abs(h.Value.X - p.X) <= tol && Math.Abs(h.Value.Y - p.Y) <= tol) return h.Key;
            return -1;
        }

        Shape ShapeAt(Point p)
        {
            float tol = 6 / zoom;
            bool body = tool == Tool.Select;
            for (int i = doc.Shapes.Count - 1; i >= 0; i--)
                if (Draw.Hit(doc.Shapes[i], p, tol, body)) return doc.Shapes[i];
            return null;
        }

        // ---- mouse
        // ---- moving around: hold Space and drag, or drag with the middle button
        bool spaceHeld, panning; Point panFrom, panScroll;

        bool Typing { get { return (textBox != null && textBox.Focused) || (recent != null && recent.SearchFocused); } }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space && !Typing)
            {
                if (!spaceHeld) { spaceHeld = true; if (!panning) canvas.Cursor = Cursors.Hand; }
                e.Handled = true; e.SuppressKeyPress = true; return;
            }
            base.OnKeyDown(e);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space && spaceHeld) { spaceHeld = false; if (!panning) UpdateUi(); e.Handled = true; return; }
            base.OnKeyUp(e);
        }

        public void CanvasDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && spaceHeld))
            {
                panning = true; panFrom = Cursor.Position;
                panScroll = new Point(-scroll.AutoScrollPosition.X, -scroll.AutoScrollPosition.Y);
                canvas.Cursor = Cursors.SizeAll;
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            if (textBox != null) { CommitText(); return; }
            canvas.Focus();
            var raw = ToImg(e.Location);
            var p = Clamp(raw);
            if (tool == Tool.Eraser)
            {
                // rub out every mark the pointer passes over (one undo step for the whole drag)
                erasing = true; eraseUndo = doc.Clone(); erased = 0;
                if (selected != null) { selected = null; canvas.Invalidate(); }
                EraseAt(raw);
                return;
            }
            if (tool != Tool.Crop && tool != Tool.Pen)
            {
                // grab a handle of the selected shape, or any shape under the mouse
                if (selected != null && doc.Shapes.Contains(selected))
                {
                    int h = HandleAt(selected, raw);
                    if (h >= 0) { BeginDrag(selected, h, raw); return; }
                }
                var hit = ShapeAt(raw);
                if (hit != null) { selected = hit; BeginDrag(hit, -1, raw); canvas.Invalidate(); return; }
            }
            if (selected != null) { selected = null; canvas.Invalidate(); }
            if (tool == Tool.Select) return;
            if (tool == Tool.Text) { StartText(p, null); return; }
            if (tool == Tool.Stamp)
            {
                // a click drops the chosen stamp; drag its corners afterwards to resize
                Push();
                var box = Stamps.Box(stampKind, p, size);
                var stp = new Shape { Kind = Tool.Stamp, Color = color, Size = size, Text = stampKind, A = box.Location, B = new Point(box.Right, box.Bottom) };
                doc.Shapes.Add(stp); selected = stp;
                Changed();
                return;
            }
            if (tool == Tool.Step)
            {
                Push();
                int n = doc.Shapes.Count(s => s.Kind == Tool.Step) + 1;
                var st = new Shape { Kind = Tool.Step, Color = color, Size = size, A = p, B = p, Num = n };
                doc.Shapes.Add(st); selected = st;
                Changed();
                return;
            }
            if (tool == Tool.Pen)
            {
                drawing = new Shape { Kind = Tool.Pen, Color = color, Size = size, A = p, B = p, Pts = new[] { p } };
                penPts = new List<Point> { p };
                return;
            }
            if (tool == Tool.CurvedArrow)
            {
                drawing = new Shape { Kind = Tool.Arrow, Bent = true, Color = color, Size = size, A = p, B = p, C = p };
                return;
            }
            drawing = new Shape { Kind = tool, Color = color, Size = size, A = p, B = p, Filled = filled, Zoom = Draw.Zooms[size] };
        }

        // ---- pen and eraser
        List<Point> penPts;
        bool erasing; Doc eraseUndo; int erased;

        void EraseAt(Point p)
        {
            float tol = Math.Max(6f, 10 / zoom);
            bool any = false;
            for (int i = doc.Shapes.Count - 1; i >= 0; i--)
                if (Draw.Hit(doc.Shapes[i], p, tol, true)) { doc.Shapes.RemoveAt(i); erased++; any = true; }
            if (any) canvas.Invalidate();
        }

        void BeginDrag(Shape s, int handle, Point at)
        {
            editUndo = doc.Clone();
            int i = doc.Shapes.IndexOf(s);
            dragOrig = s;
            var c = s.Copy();
            doc.Shapes[i] = c; selected = c;
            dragHandle = handle; dragStart = at; dragChanged = false;
        }

        public void CanvasMove(MouseEventArgs e)
        {
            if (panning)
            {
                var now = Cursor.Position;
                scroll.AutoScrollPosition = new Point(panScroll.X - (now.X - panFrom.X), panScroll.Y - (now.Y - panFrom.Y));
                return;
            }
            if (spaceHeld) return;
            var p = ToImg(e.Location);
            if (dragHandle != -2 && selected != null)
            {
                if (dragHandle == -1)
                {
                    int dx = p.X - dragStart.X, dy = p.Y - dragStart.Y;
                    if (!dragChanged && Math.Abs(dx) + Math.Abs(dy) < 2) return;
                    Draw.Offset(selected, dragOrig, dx, dy);
                }
                else Draw.DragHandle(selected, dragOrig, dragHandle, p);
                if (selected.Kind == Tool.Blur) selected.Cache = null;
                dragChanged = true;
                canvas.Invalidate();
                return;
            }
            if (erasing) { EraseAt(p); return; }
            if (drawing != null && drawing.Kind == Tool.Pen)
            {
                var q = Clamp(p);
                var last = penPts[penPts.Count - 1];
                if (Math.Abs(q.X - last.X) + Math.Abs(q.Y - last.Y) < 2) return;   // skip jitter; keeps the curve smooth
                penPts.Add(q);
                drawing.Pts = penPts.ToArray();
                Draw.FitPenBox(drawing);
                canvas.Invalidate();
                return;
            }
            if (drawing == null)
            {
                // hover feedback
                if (e.Button == MouseButtons.None && tool != Tool.Crop)
                {
                    Cursor c = tool == Tool.Text ? Cursors.IBeam : tool == Tool.Select ? Cursors.Default : Cursors.Cross;
                    if (selected != null && HandleAt(selected, p) >= 0) c = Cursors.SizeNWSE;
                    else if (ShapeAt(p) != null) c = Cursors.SizeAll;
                    if (canvas.Cursor != c) canvas.Cursor = c;
                }
                return;
            }
            if ((ModifierKeys & Keys.Shift) != 0)
            {
                int dx = p.X - drawing.A.X, dy = p.Y - drawing.A.Y;
                if (drawing.Kind == Tool.Arrow || drawing.Kind == Tool.Line)
                {
                    // snap to the nearest 45 degrees
                    double ang = Math.Round(Math.Atan2(dy, dx) / (Math.PI / 4)) * (Math.PI / 4);
                    double len = Math.Sqrt(dx * dx + dy * dy);
                    p = new Point(drawing.A.X + (int)Math.Round(Math.Cos(ang) * len), drawing.A.Y + (int)Math.Round(Math.Sin(ang) * len));
                }
                else if (drawing.Kind != Tool.Highlight && drawing.Kind != Tool.Blur)
                {
                    // square / circle / even star
                    int d = Math.Max(Math.Abs(dx), Math.Abs(dy));
                    if (drawing.Kind == Tool.Star)
                        p = new Point(drawing.A.X + Math.Sign(dx == 0 ? 1 : dx) * d, drawing.A.Y + Math.Sign(dy == 0 ? 1 : dy) * (int)Math.Round(d * 0.951));
                    else
                        p = new Point(drawing.A.X + Math.Sign(dx == 0 ? 1 : dx) * d, drawing.A.Y + Math.Sign(dy == 0 ? 1 : dy) * d);
                }
            }
            drawing.B = drawing.Kind == Tool.Arrow || drawing.Kind == Tool.Line ? p : Clamp(p);
            if (drawing.Bent) drawing.C = Draw.AutoBend(drawing.A, drawing.B);
            if (drawing.Kind == Tool.Magnifier) drawing.C = LensSpot(drawing);
            if (drawing.Kind == Tool.Callout) drawing.C = TailSpot(drawing);
            canvas.Invalidate();
        }

        // where a new magnifier's lens goes: beside the area, inside the picture if possible
        Point LensSpot(Shape s)
        {
            var r = Draw.Norm(s.A, s.B);
            float rad = Math.Max(r.Width, r.Height) * (s.Zoom > 0 ? s.Zoom : 2f) / 2f;
            int gap = 24;
            int x = (int)(r.Right + gap + rad);
            if (x + rad > doc.Base.Width) x = (int)(r.X - gap - rad);
            if (x - rad < 0) x = (int)Math.Min(doc.Base.Width - rad, Math.Max(rad, r.X + r.Width / 2f));
            int y = (int)Math.Max(rad, Math.Min(doc.Base.Height - rad, r.Y + r.Height / 2f));
            return new Point(x, y);
        }

        Point TailSpot(Shape s)
        {
            var r = Draw.Norm(s.A, s.B);
            int y = r.Bottom + Math.Max(30, r.Height / 2);
            if (y > doc.Base.Height - 4) y = r.Y - Math.Max(30, r.Height / 2);
            return new Point(r.X + r.Width / 4, y);
        }

        public void CanvasUp(MouseEventArgs e)
        {
            if (panning && (e.Button == MouseButtons.Middle || e.Button == MouseButtons.Left))
            {
                panning = false;
                if (spaceHeld) canvas.Cursor = Cursors.Hand; else UpdateUi();
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            if (dragHandle != -2)
            {
                dragHandle = -2;
                if (dragChanged && selected != null)
                {
                    if (selected.Kind == Tool.Blur) Draw.MakeBlur(doc.Base, selected);
                    undo.Push(editUndo); redo.Clear();
                    Changed();
                }
                editUndo = null;
                return;
            }
            if (erasing)
            {
                erasing = false;
                if (erased > 0) { undo.Push(eraseUndo); redo.Clear(); Changed(); msg.Text = "Erased " + erased + " mark" + (erased == 1 ? "" : "s") + "  ·  Ctrl+Z brings them back"; }
                eraseUndo = null;
                return;
            }
            if (drawing == null) return;
            var s = drawing; drawing = null;
            if (s.Kind == Tool.Pen)
            {
                // a stroke (or a dot from a plain click); not selected, so the next stroke starts straight away
                s.Pts = penPts.ToArray(); penPts = null;
                Draw.FitPenBox(s);
                Push(); doc.Shapes.Add(s); Changed();
                return;
            }
            var r = Draw.Norm(s.A, s.B);
            bool big = s.Kind == Tool.Arrow || s.Kind == Tool.Line ? Math.Abs(s.A.X - s.B.X) + Math.Abs(s.A.Y - s.B.Y) >= 6 : r.Width >= 3 && r.Height >= 3;
            if (s.Kind == Tool.Callout && !big)
            {
                // a plain click drops a ready-sized bubble
                s.B = Clamp(new Point(s.A.X + 220, s.A.Y + 70)); s.C = TailSpot(s);
                r = Draw.Norm(s.A, s.B); big = true;
            }
            if (!big) { canvas.Invalidate(); return; }
            if (s.Kind == Tool.Crop) { Crop(r); return; }
            if (s.Kind == Tool.Blur) Draw.MakeBlur(doc.Base, s);
            Push();
            doc.Shapes.Add(s);
            selected = s;
            Changed();
            if (s.Kind == Tool.Callout) StartText(s.A, s);
            if (s.Kind == Tool.Magnifier)
            {
                // one magnifier at a time: go back to Select so the next click doesn't add another
                SetTool(Tool.Select); selected = s; canvas.Invalidate();
                msg.Text = "Magnifier added – drag the circle to move it, Delete removes it. Press M for another.";
            }
        }

        public void CanvasDouble(MouseEventArgs e)
        {
            var p = ToImg(e.Location);
            var s = ShapeAt(p);
            if (s != null && (s.Kind == Tool.Text || s.Kind == Tool.Callout)) StartText(s.A, s);
        }

        void Crop(Rectangle r)
        {
            r = Rectangle.FromLTRB(r.Left, r.Top, r.Right + 1, r.Bottom + 1);
            r.Intersect(new Rectangle(0, 0, doc.Base.Width, doc.Base.Height));
            if (r.Width < 2 || r.Height < 2) return;
            Push();
            using (var flat = Draw.Flatten(doc, false))
            {
                var d = new Doc();
                d.Base = flat.Clone(r, PixelFormat.Format32bppArgb);
                d.Fx = doc.Fx;   // effects stay on, applied to the cropped picture
                doc = d;
            }
            selected = null;
            fitMode = true; FitZoom(); LayoutCanvas();
            SetTool(Tool.Arrow);
            Changed();
        }

        // ---- text (new text, or changing the words of a text shape / callout)
        void StartText(Point p, Shape existing)
        {
            textAt = p; textShape = existing;
            int sz = existing != null ? existing.Size : size;
            Color col = existing != null ? existing.Color : color;
            bool callout = existing != null && existing.Kind == Tool.Callout;
            float fs = (callout ? Draw.FontSizes[sz] * 0.75f : Draw.FontSizes[sz]) * zoom;
            textBox = new TextBox
            {
                Multiline = true, BorderStyle = BorderStyle.FixedSingle, AcceptsReturn = false, WordWrap = callout,
                Font = new Font(callout ? "Segoe UI Semibold" : "Segoe UI", Math.Max(6f, fs), callout ? FontStyle.Regular : FontStyle.Bold, GraphicsUnit.Pixel),
                ForeColor = callout ? (Draw.Light(col) ? Color.FromArgb(25, 25, 25) : Color.White) : col,
                BackColor = callout ? col : (Draw.Light(col) ? Color.FromArgb(45, 45, 50) : Color.White),
                Text = existing != null && existing.Text != null ? existing.Text.Replace("\n", "\r\n") : ""
            };
            if (callout)
            {
                var r = Draw.Norm(existing.A, existing.B);
                textBox.Location = new Point((int)((r.X + 8) * zoom), (int)((r.Y + 8) * zoom));
                textBox.Size = new Size(Math.Max(60, (int)((r.Width - 16) * zoom)), Math.Max(24, (int)((r.Height - 16) * zoom)));
                textBox.TextAlign = HorizontalAlignment.Center;
            }
            else
            {
                textBox.Location = new Point((int)(p.X * zoom), (int)(p.Y * zoom));
                textBox.Size = new Size((int)(fs * 8) + 20, (int)(fs * 1.5f) + 8);
                textBox.TextChanged += delegate
                {
                    var tb = textBox; if (tb == null) return;
                    var m = TextRenderer.MeasureText(tb.Text + "MM", tb.Font);
                    tb.Size = new Size(Math.Max(tb.Width, m.Width + 12), Math.Max((int)(tb.Font.Size * 1.5f) + 8, m.Height + 10));
                };
            }
            textBox.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter && !e.Shift) { e.SuppressKeyPress = true; CommitText(); }
                else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; CancelText(); }
            };
            textBox.Leave += delegate { CommitText(); };
            canvas.Controls.Add(textBox);
            textBox.Focus();
            textBox.SelectAll();
            canvas.Invalidate();
        }

        void CommitText()
        {
            var tb = textBox;
            if (tb == null) return;
            textBox = null;
            var existing = textShape; textShape = null;
            string txt = tb.Text.TrimEnd().Replace("\r\n", "\n");
            canvas.Controls.Remove(tb); tb.Dispose();
            if (existing != null)
            {
                int i = doc.Shapes.IndexOf(existing);
                if (i >= 0 && txt != (existing.Text ?? ""))
                {
                    if (txt.Length == 0 && existing.Kind == Tool.Text) { Push(); doc.Shapes.RemoveAt(i); selected = null; }
                    else { Push(); var c = existing.Copy(); c.Text = txt; doc.Shapes[i] = c; selected = c; }
                    Changed();
                }
                canvas.Invalidate();
            }
            else if (txt.Length > 0)
            {
                Push();
                var s = new Shape { Kind = Tool.Text, Color = color, Size = size, A = textAt, B = textAt, Text = txt };
                doc.Shapes.Add(s); selected = s;
                Changed();
            }
            canvas.Focus();
        }

        void CancelText()
        {
            var tb = textBox; if (tb == null) return;
            textBox = null; textShape = null; canvas.Controls.Remove(tb); tb.Dispose(); canvas.Focus(); canvas.Invalidate();
        }

        // ---- blur every bit of text found by Windows' text recognition
        async void BlurAllText()
        {
            CommitText();
            msg.Text = "Finding text…";
            try
            {
                var lines = await Ocr.LineBoxes(doc.Base);
                if (IsDisposed) return;
                if (lines.Count == 0) { msg.Text = "No text found to blur"; return; }
                Push();
                foreach (var lr in lines)
                {
                    var r = Rectangle.Round(lr); r.Inflate(3, 3);
                    var s = new Shape { Kind = Tool.Blur, Color = color, Size = size, A = r.Location, B = new Point(r.Right, r.Bottom) };
                    Draw.MakeBlur(doc.Base, s);
                    doc.Shapes.Add(s);
                }
                selected = null;
                Changed();
                msg.Text = "Blurred " + lines.Count + " line" + (lines.Count == 1 ? "" : "s") + " of text – click a blurred box and press Delete to un-blur it";
            }
            catch (Exception ex) { App.Log("blur text: " + ex); msg.Text = "Couldn't read the text"; }
        }

        // ---- blur only private-looking details (dates, phone numbers, emails, ID numbers, labelled fields)
        async void BlurPrivate()
        {
            CommitText();
            msg.Text = "Looking for private details…";
            try
            {
                var lines = await Ocr.Words(doc.Base);
                if (IsDisposed) return;
                var boxes = Privacy.Find(lines);
                if (boxes.Count == 0) { msg.Text = "Found no dates, numbers or emails to blur – still check names and addresses yourself"; return; }
                Push();
                foreach (var r in boxes)
                {
                    var rr = Rectangle.Intersect(r, new Rectangle(0, 0, doc.Base.Width, doc.Base.Height));
                    if (rr.Width < 2 || rr.Height < 2) continue;
                    var s = new Shape { Kind = Tool.Blur, Color = color, Size = size, A = rr.Location, B = new Point(rr.Right, rr.Bottom) };
                    Draw.MakeBlur(doc.Base, s);
                    doc.Shapes.Add(s);
                }
                selected = null;
                Changed();
                msg.Text = "Blurred " + boxes.Count + " private-looking bit" + (boxes.Count == 1 ? "" : "s") + " – check names and addresses yourself; click a box + Delete to un-blur";
            }
            catch (Exception ex) { App.Log("blur private: " + ex); msg.Text = "Couldn't read the text"; }
        }

        // ---- undo / state
        void Push() { undo.Push(doc.Clone()); redo.Clear(); }

        void Changed()
        {
            dirty = true; msg.Text = "";
            canvas.Invalidate(); UpdateUi();
            if (Practice != null) Practice.Check(doc);
        }

        void Undo()
        {
            CommitText();
            if (undo.Count == 0) return;
            if (Practice != null) Practice.Undid = true;
            redo.Push(doc); doc = undo.Pop();
            AfterSwap();
        }

        void Redo()
        {
            if (redo.Count == 0) return;
            if (Practice != null && Practice.Undid) Practice.Redid = true;
            undo.Push(doc); doc = redo.Pop();
            AfterSwap();
        }

        void AfterSwap()
        {
            dirty = true; selected = null;
            if (fitMode) FitZoom();
            LayoutCanvas(); UpdateUi(); canvas.Invalidate();
            if (Practice != null) Practice.Check(doc);
        }

        void DeleteSelected()
        {
            if (selected != null && doc.Shapes.Contains(selected)) { Push(); doc.Shapes.Remove(selected); selected = null; Changed(); }
            else if (doc.Shapes.Count > 0) { Push(); doc.Shapes.RemoveAt(doc.Shapes.Count - 1); Changed(); }
        }

        // ---- output
        void CopyNow()
        {
            CommitText();
            using (var b = Draw.Flatten(doc)) msg.Text = App.CopyImage(b) ? "Copied to clipboard" : "Couldn't reach the clipboard - try again";
        }

        void PinNow()
        {
            CommitText();
            SaveNow();
            var b = Draw.Flatten(doc);
            // back where it was captured if it's still the same size, otherwise centred
            Point? at = near.Size == b.Size ? (Point?)near.Location : null;
            new PinForm(b, NoSave ? null : filePath, at).Show();
            Close();
        }

        void CopyTextNow()
        {
            CommitText();
            msg.Text = "Reading text…";
            var b = Draw.Flatten(doc);
            App.ReadText(b, Bounds, true, s => { if (!IsDisposed) msg.Text = s; });
        }

        // ---- recent strip
        void ShowRecent(bool on)
        {
            recent.Visible = on;
            if (recentItem != null) recentItem.Checked = on;
            if (on) recent.Reload();
            Settings.Current.ShowRecent = on; Settings.Current.Save();
        }

        // Edit another capture in this window: marks on the current one are saved first (not copied).
        void SwitchTo(string path)
        {
            if (string.Equals(path, filePath, StringComparison.OrdinalIgnoreCase)) return;
            Bitmap b;
            try { b = App.Load(path); }
            catch (Exception ex) { msg.Text = "Couldn't open " + Path.GetFileName(path) + ": " + ex.Message; return; }
            bool had = dirty && !NoSave;
            SaveNow(false);
            doc = new Doc(); doc.Base = b;
            filePath = path;
            undo.Clear(); redo.Clear();
            selected = null; drawing = null; dirty = false;
            fitMode = true; FitZoom(); LayoutCanvas();
            recent.Current = path; recent.Invalidate();
            UpdateUi(); canvas.Invalidate(); canvas.Focus();
            msg.Text = (had ? "Saved your marks  ·  " : "") + "Opened " + Path.GetFileName(path);
        }

        // Captures were deleted from the strip. If the one open here is among them, move on to the newest
        // remaining capture (or close when there's none) without saving it back. Undo shows for a few seconds.
        int undoId; string undoReopen;
        System.Windows.Forms.Timer undoTimer;

        void OnDeleted(List<string> paths, int id)
        {
            undoReopen = null;
            if (paths.Any(p => string.Equals(p, filePath, StringComparison.OrdinalIgnoreCase)))
            {
                undoReopen = filePath;
                dirty = false; CommitText(); dirty = false;
                var next = Library.Files().FirstOrDefault();
                if (next == null) { NoSave = true; Close(); return; }
                SwitchTo(next.FullName);
            }
            msg.Text = paths.Count == 1 ? "Deleted " + Path.GetFileName(paths[0]) : "Deleted " + paths.Count + " captures";
            undoId = id;
            undoLink.Visible = true;
            if (undoTimer == null) { undoTimer = new System.Windows.Forms.Timer(); undoTimer.Tick += delegate { undoTimer.Stop(); undoLink.Visible = false; undoId = 0; }; }
            undoTimer.Stop(); undoTimer.Interval = (Trash.UndoSeconds - 1) * 1000; undoTimer.Start();
        }

        void UndoDelete()
        {
            if (undoId == 0) return;
            int n = Trash.Undo(undoId);
            undoId = 0; undoLink.Visible = false; if (undoTimer != null) undoTimer.Stop();
            recent.Reload(true);
            if (undoReopen != null && File.Exists(undoReopen)) SwitchTo(undoReopen);
            msg.Text = n == 1 ? "Brought it back" : "Brought back " + n + " captures";
        }

        // Alt+Up / Alt+Down: the newer / older capture, in the strip's order (the save folder's when it's hidden).
        void Step(int dir)
        {
            string p = recent.Visible ? recent.Neighbor(filePath, dir) : null;
            if (p == null && !recent.Visible)
            {
                var all = Library.Files().Select(f => f.FullName).ToList();
                int i = all.FindIndex(x => string.Equals(x, filePath, StringComparison.OrdinalIgnoreCase));
                int j = i < 0 ? (dir > 0 ? 0 : -1) : i + dir;
                if (j >= 0 && j < all.Count) p = all[j];
            }
            if (p == null) { msg.Text = dir < 0 ? "This is the newest capture" : "This is the oldest capture"; return; }
            SwitchTo(p);
            if (recent.Visible) recent.EnsureVisible(p);
        }

        public void SaveNow() { SaveNow(true); }

        public void SaveNow(bool copy)
        {
            CommitText();
            if (!dirty || NoSave) return;
            try
            {
                using (var b = Draw.Flatten(doc))
                {
                    App.Save(b, filePath);
                    if (copy) App.CopyImage(b);
                }
                dirty = false; UpdateUi();
                msg.Text = copy ? "Saved and copied" : "Saved";
                Library.Changed(filePath);
            }
            catch (Exception ex) { App.Log("save: " + ex); MessageBox.Show(this, "Couldn't save " + filePath + "\n\n" + ex.Message, "Pixquill"); }
        }

        void SaveAs()
        {
            CommitText();
            using (var d = new SaveFileDialog { Filter = "PNG image|*.png|JPEG image|*.jpg", FileName = Path.GetFileNameWithoutExtension(filePath), InitialDirectory = Path.GetDirectoryName(filePath) })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    using (var b = Draw.Flatten(doc)) App.Save(b, d.FileName);
                    msg.Text = "Saved a copy: " + Path.GetFileName(d.FileName);
                }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, "Pixquill"); }
            }
        }

        // ---- keys
        protected override bool ProcessCmdKey(ref Message m, Keys keyData)
        {
            if (textBox != null && textBox.Focused) return base.ProcessCmdKey(ref m, keyData);
            if (recent != null && recent.SearchFocused && keyData != Keys.F9 && keyData != (Keys.Control | Keys.W) && keyData != (Keys.Control | Keys.Enter))
                return base.ProcessCmdKey(ref m, keyData);   // typing in the Recent search box: letters aren't tool keys
            switch (keyData)
            {
                case Keys.Control | Keys.Z: Undo(); return true;
                case Keys.Control | Keys.Y:
                case Keys.Control | Keys.Shift | Keys.Z: Redo(); return true;
                case Keys.Control | Keys.C: CopyNow(); return true;
                case Keys.Control | Keys.Shift | Keys.C: CopyTextNow(); return true;
                case Keys.Control | Keys.P: PinNow(); return true;

                case Keys.Control | Keys.S: SaveAs(); return true;
                case Keys.Control | Keys.Enter: SaveNow(); Close(); return true;
                case Keys.Control | Keys.W: Close(); return true;
                case Keys.F9: ShowRecent(!recent.Visible); return true;
                case Keys.Alt | Keys.Up: case Keys.Control | Keys.PageUp: Step(-1); return true;
                case Keys.Alt | Keys.Down: case Keys.Control | Keys.PageDown: Step(1); return true;
                case Keys.Escape:
                    if (recent.ClearSelection()) return true;          // un-pick thumbnails first
                    if (drawing != null) { drawing = null; canvas.Invalidate(); return true; }
                    if (selected != null) { selected = null; canvas.Invalidate(); return true; }
                    if (tool != Tool.Arrow && tool != Tool.Select) { SetTool(Tool.Arrow); msg.Text = "Back to the arrow tool – press Esc again to close"; return true; }
                    Close();
                    return true;
                case Keys.Control | Keys.D0: case Keys.Control | Keys.NumPad0: FitNow(); return true;
                case Keys.Control | Keys.D1: case Keys.Control | Keys.NumPad1: SetZoom(1f); return true;
                case Keys.Control | Keys.Oemplus: case Keys.Control | Keys.Add: case Keys.Oemplus: case Keys.Add: ZoomBy(1.25f); return true;
                case Keys.Control | Keys.OemMinus: case Keys.Control | Keys.Subtract: case Keys.OemMinus: case Keys.Subtract: ZoomBy(1 / 1.25f); return true;
                case Keys.V: SetTool(Tool.Select); return true;
                case Keys.A: SetTool(Tool.Arrow); return true;
                case Keys.Shift | Keys.A: SetTool(Tool.CurvedArrow); return true;
                case Keys.D: SetTool(Tool.Pen); return true;
                case Keys.E: SetTool(Tool.Eraser); return true;
                case Keys.Control | Keys.R: ImageOp("Rotated right", x => { x.RotateFlip(RotateFlipType.Rotate90FlipNone); return x; }); return true;
                case Keys.Control | Keys.Shift | Keys.R: ImageOp("Rotated left", x => { x.RotateFlip(RotateFlipType.Rotate270FlipNone); return x; }); return true;
                case Keys.Control | Keys.Shift | Keys.S: ResizeDialog(); return true;
                case Keys.R: SetTool(Tool.Box); return true;
                case Keys.O: SetTool(Tool.Ellipse); return true;
                case Keys.S: SetTool(Tool.Star); return true;
                case Keys.L: SetTool(Tool.Line); return true;
                case Keys.F: filled = !filled; ApplyToSelected(s => { if (s.Kind == Tool.Box || s.Kind == Tool.Ellipse || s.Kind == Tool.Star) s.Filled = filled; }); UpdateUi(); return true;
                case Keys.K: SetTool(Tool.Callout); return true;
                case Keys.H: SetTool(Tool.Highlight); return true;
                case Keys.T: SetTool(Tool.Text); return true;
                case Keys.N: SetTool(Tool.Step); return true;
                case Keys.M: SetTool(Tool.Magnifier); return true;
                case Keys.P: SetTool(Tool.Stamp); return true;
                case Keys.F1: ShortcutsForm.Open(this); return true;
                case Keys.G: SetTool(Tool.Spotlight); return true;
                case Keys.Control | Keys.G: ShowGrid(!Settings.Current.EditorGrid); return true;
                case Keys.B: SetTool(Tool.Blur); return true;
                case Keys.Shift | Keys.B: BlurAllText(); return true;
                case Keys.Control | Keys.Shift | Keys.B: BlurPrivate(); return true;
                case Keys.C: SetTool(Tool.Crop); return true;
                case Keys.Delete:
                    if (recent != null && recent.Visible && recent.HotPath != null) { recent.DeleteHot(); return true; }   // pointing at a thumbnail (or the picked ones)
                    DeleteSelected(); return true;
                case Keys.Back:
                    DeleteSelected(); return true;
                case Keys.Left: case Keys.Right: case Keys.Up: case Keys.Down:
                case Keys.Shift | Keys.Left: case Keys.Shift | Keys.Right: case Keys.Shift | Keys.Up: case Keys.Shift | Keys.Down:
                    if (selected != null)
                    {
                        int st = (keyData & Keys.Shift) != 0 ? 10 : 1;
                        var k = keyData & ~Keys.Shift;
                        int dx = k == Keys.Left ? -st : k == Keys.Right ? st : 0, dy = k == Keys.Up ? -st : k == Keys.Down ? st : 0;
                        ApplyToSelected(s => { Draw.Offset(s, s, dx, dy); if (s.Kind == Tool.Blur) Draw.MakeBlur(doc.Base, s); });
                        return true;
                    }
                    break;
            }
            if (keyData >= Keys.D1 && keyData <= Keys.D8) { SetColor(Palette[keyData - Keys.D1]); return true; }
            return base.ProcessCmdKey(ref m, keyData);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int on = 1;
            try { Native.DwmSetWindowAttribute(Handle, 20, ref on, 4); } catch { }   // dark title bar
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            TopMost = true; Activate(); TopMost = false;
            canvas.Focus();
            if (recent.Visible) recent.Reload();
        }

        // new captures may have been saved while another window was in front
        protected override void OnActivated(EventArgs e) { base.OnActivated(e); if (recent != null && recent.Visible) recent.Reload(); }
        protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); if (recent != null) recent.HidePreview(); }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            SaveNow();
            base.OnFormClosing(e);
        }

        // used by selftest
        public void SwitchForTest(string path) { SwitchTo(path); }
        public void RecentSearchForTest(string q) { recent.SearchForTest(q); }
        public void RecentPickForTest(int n) { recent.SelectForTest(n); }
        public void StepForTest(int dir) { Step(dir); }
        public void ZoomForTest(float z) { if (z <= 0) FitNow(); else SetZoom(z); }
        public void NamesForTest(bool on) { bool was = Settings.Current.ShowToolNames; Settings.Current.ShowToolNames = on; ApplyToolNames(); Settings.Current.ShowToolNames = was; }

        public void AddTestShapes()
        {
            int w = doc.Base.Width, h = doc.Base.Height;
            for (int i = 0; i < Stamps.Kinds.Length; i++)
            {
                var sb = Stamps.Box(Stamps.Kinds[i], new Point(w / 12 + i * 64 + (i == 6 ? 20 : 0), h - 60), 1);
                doc.Shapes.Add(new Shape { Kind = Tool.Stamp, Text = Stamps.Kinds[i], Size = 1, A = sb.Location, B = new Point(sb.Right, sb.Bottom) });
            }
            doc.Shapes.Add(new Shape { Kind = Tool.Spotlight, Color = color, Size = 1, A = new Point(w / 2 - 20, h / 3 - 30), B = new Point(w * 3 / 4 + 20, h / 2 + 30) });
            doc.Shapes.Add(new Shape { Kind = Tool.Highlight, Color = Palette[2], Size = 1, A = new Point(w / 10, h / 10), B = new Point(w / 2, h / 10 + 40) });
            doc.Shapes.Add(new Shape { Kind = Tool.Box, Color = Palette[0], Size = 1, A = new Point(w / 2, h / 3), B = new Point(w * 3 / 4, h / 2) });
            doc.Shapes.Add(new Shape { Kind = Tool.Arrow, Color = Palette[0], Size = 1, A = new Point(w / 5, h * 3 / 4), B = new Point(w / 2 - 10, h / 2 - 10) });
            var bl = new Shape { Kind = Tool.Blur, Color = color, Size = 1, A = new Point(w * 3 / 5, h * 3 / 5), B = new Point(w * 4 / 5, h * 4 / 5) };
            Draw.MakeBlur(doc.Base, bl); doc.Shapes.Add(bl);
            for (int i = 0; i < 3; i++) doc.Shapes.Add(new Shape { Kind = Tool.Step, Color = Palette[4], Size = 1, A = new Point(w / 8 + i * 60, h / 3), Num = i + 1 });
            doc.Shapes.Add(new Shape { Kind = Tool.Text, Color = Palette[2], Size = 2, A = new Point(w / 8, h * 2 / 3), Text = "Yellow text" });
            doc.Shapes.Add(new Shape { Kind = Tool.Star, Color = Palette[2], Size = 1, Filled = true, A = new Point(w / 2 + 40, h / 12), B = new Point(w / 2 + 140, h / 12 + 95) });
            var call = new Shape { Kind = Tool.Callout, Color = Palette[4], Size = 1, A = new Point(w / 10, h / 2 - 40), B = new Point(w / 10 + 240, h / 2 + 40), C = new Point(w / 10 + 60, h / 2 + 130), Text = "This is a callout bubble with wrapped words" };
            doc.Shapes.Add(call);
            var mag = new Shape { Kind = Tool.Magnifier, Color = Palette[1], Size = 1, Zoom = 2.5f, A = new Point(w * 3 / 4 + 30, h / 8), B = new Point(w * 3 / 4 + 90, h / 8 + 40) };
            mag.C = LensSpot(mag);
            doc.Shapes.Add(mag);
            selected = call;
            dirty = true; UpdateUi(); canvas.Invalidate();
        }

        public Bitmap FlattenForTest() { return Draw.Flatten(doc); }

        // used by rectest: the pen, curved arrows, the eraser and rotate
        public void AddNewToolShapesForTest()
        {
            int w = doc.Base.Width, h = doc.Base.Height;
            var pts = new List<Point>();
            for (int i = 0; i <= 60; i++) pts.Add(new Point(w / 10 + i * 5, h / 5 + (int)(Math.Sin(i / 6.0) * 30)));
            var pen = new Shape { Kind = Tool.Pen, Color = Palette[0], Size = 1, Pts = pts.ToArray() }; Draw.FitPenBox(pen); doc.Shapes.Add(pen);
            var a = new Shape { Kind = Tool.Arrow, Color = Palette[4], Size = 1, Bent = true, A = new Point(w / 8, h * 4 / 5), B = new Point(w / 2, h / 2) };
            a.C = Draw.AutoBend(a.A, a.B); doc.Shapes.Add(a);
            var l = new Shape { Kind = Tool.Line, Color = Palette[3], Size = 2, Bent = true, A = new Point(w * 3 / 5, h * 4 / 5), B = new Point(w * 9 / 10, h * 4 / 5), C = new Point(w * 3 / 4, h * 3 / 5) };
            doc.Shapes.Add(l);
            doc.Shapes.Add(new Shape { Kind = Tool.Arrow, Color = Palette[1], Size = 2, A = new Point(w * 3 / 5, h / 5), B = new Point(w * 9 / 10, h / 3) });
            selected = a;
            dirty = true; UpdateUi(); canvas.Invalidate();
        }
        public int ShapeCountForTest { get { return doc.Shapes.Count; } }
        public Size SizeForTest { get { return doc.Base.Size; } }
        public bool HitForTest(Point p) { return ShapeAt(p) != null; }
        public void EraseForTest(Point p)
        {
            erasing = true; eraseUndo = doc.Clone(); erased = 0;
            EraseAt(p);
            CanvasUp(new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
        }
        public ToolStripDropDown ImageMenuForTest() { return BuildImageMenu().DropDown; }
        public void RotateForTest() { ImageOp("Rotated right", x => { x.RotateFlip(RotateFlipType.Rotate90FlipNone); return x; }); }
        public void ResizeForTest(Size s, bool canvasMode) { ImageOp("Resized", src => canvasMode ? ResizeForm.CanvasTo(src, s, Color.White) : ResizeForm.ScaleTo(src, s)); }
        public void UndoForTest() { Undo(); }
        public void RedoForTest() { Redo(); }
        public void HideRecentForTest() { recent.Visible = false; }
        public void AddShapeForTest(Shape s) { Push(); doc.Shapes.Add(s); Changed(); }
        public void AttachPractice(PracticePanel p)
        {
            Practice = p; recent.Visible = false;
            Controls.Add(p); Controls.SetChildIndex(p, 1);   // docked after the toolbar, before the picture
            p.Check(doc);
        }
    }

    // ------------------------------------------------------------------ countdown (delayed capture, and 3-2-1 before recording)
    // Left out of screenshots and recordings like the other float windows. Click it to cancel.
    class Countdown : FloatWindow
    {
        int left, total; System.Windows.Forms.Timer timer; Action done, cancelled;
        Font big = new Font("Segoe UI Semibold", 54f, GraphicsUnit.Pixel), small = new Font("Segoe UI", 11f, GraphicsUnit.Pixel);
        string caption;

        public static Countdown Run(Rectangle near, int seconds, string caption, Action done, Action cancelled)
        {
            var c = new Countdown { left = seconds, total = seconds, done = done, cancelled = cancelled, caption = caption };
            int s = (int)(150 * App.Scale);
            c.Bounds = new Rectangle(near.X + (near.Width - s) / 2, near.Y + (near.Height - s) / 2, s, s);
            using (var p = App.RoundRect(new Rectangle(0, 0, s, s), 22 * App.Scale)) c.Region = new Region(p);
            c.Cursor = Cursors.Hand;
            c.Show();
            c.timer = new System.Windows.Forms.Timer { Interval = 1000 };
            c.timer.Tick += delegate { c.Step(); };
            c.timer.Start();
            return c;
        }

        Countdown()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = Color.FromArgb(24, 24, 28);
        }

        void Step()
        {
            left--;
            if (left > 0) { Invalidate(); return; }
            timer.Stop(); Close();
            Application.DoEvents();
            Thread.Sleep(60);   // let it leave the screen first
            if (done != null) done();
        }

        protected override void OnMouseDown(MouseEventArgs e) { timer.Stop(); Close(); if (cancelled != null) cancelled(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using (var p = new Pen(App.Accent, 3f * App.Scale)) g.DrawArc(p, 14 * App.Scale, 10 * App.Scale, Width - 28 * App.Scale, Width - 28 * App.Scale, -90, 360f * left / Math.Max(1, total));
            TextRenderer.DrawText(g, left.ToString(), big, new Rectangle(0, -(int)(8 * App.Scale), Width, Height), Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, caption + "  ·  click to cancel", small, new Rectangle(0, Height - (int)(30 * App.Scale), Width, (int)(22 * App.Scale)), Color.FromArgb(170, 170, 180), TextFormatFlags.HorizontalCenter);
        }

        protected override void Dispose(bool disposing) { if (disposing) { big.Dispose(); small.Dispose(); if (timer != null) timer.Dispose(); } base.Dispose(disposing); }
    }

    // ------------------------------------------------------------------ screen recording (MP4 / GIF), built in
    // Nothing to download: Media Foundation (the video engine that is part of Windows) does the work. The screen is
    // copied with BitBlt, Windows' own H.264 and AAC encoders write the MP4, the microphone comes through Media
    // Foundation too, and GIFs are made by Pixquill's own encoder (GifWriter) from the frames Windows decodes.
    [ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFAttributes
    {
        void GetItem(); void GetItemType(); void CompareItem(); void Compare();
        [PreserveSig] int GetUINT32([MarshalAs(UnmanagedType.LPStruct)] Guid key, out int v);
        [PreserveSig] int GetUINT64([MarshalAs(UnmanagedType.LPStruct)] Guid key, out long v);
        void GetDouble();
        [PreserveSig] int GetGUID([MarshalAs(UnmanagedType.LPStruct)] Guid key, out Guid v);
        void GetStringLength(); void GetString();
        [PreserveSig] int GetAllocatedString([MarshalAs(UnmanagedType.LPStruct)] Guid key, [MarshalAs(UnmanagedType.LPWStr)] out string s, out int len);
        [PreserveSig] int GetBlobSize([MarshalAs(UnmanagedType.LPStruct)] Guid key, out int size);
        [PreserveSig] int GetBlob([MarshalAs(UnmanagedType.LPStruct)] Guid key, IntPtr buf, int size, out int written);
        void GetAllocatedBlob(); void GetUnknown(); void SetItem(); void DeleteItem(); void DeleteAllItems();
        void SetUINT32([MarshalAs(UnmanagedType.LPStruct)] Guid key, int v);
        void SetUINT64([MarshalAs(UnmanagedType.LPStruct)] Guid key, long v);
        void SetDouble();
        void SetGUID([MarshalAs(UnmanagedType.LPStruct)] Guid key, [MarshalAs(UnmanagedType.LPStruct)] Guid v);
        void SetString(); void SetBlob(); void SetUnknown(); void LockStore(); void UnlockStore(); void GetCount(); void GetItemByIndex(); void CopyAllItems();
    }

    // The interfaces below start with IMFAttributes' 30 slots (placeholders here; cast to IMFAttributes to use them).
    [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFMediaType
    {
        void a00(); void a01(); void a02(); void a03(); void a04(); void a05(); void a06(); void a07(); void a08(); void a09();
        void a10(); void a11(); void a12(); void a13(); void a14(); void a15(); void a16(); void a17(); void a18(); void a19();
        void a20(); void a21(); void a22(); void a23(); void a24(); void a25(); void a26(); void a27(); void a28(); void a29();
        void GetMajorType(); void IsCompressedFormat(); void IsEqual(); void GetRepresentation(); void FreeRepresentation();
    }

    [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFSample
    {
        void a00(); void a01(); void a02(); void a03(); void a04(); void a05(); void a06(); void a07(); void a08(); void a09();
        void a10(); void a11(); void a12(); void a13(); void a14(); void a15(); void a16(); void a17(); void a18(); void a19();
        void a20(); void a21(); void a22(); void a23(); void a24(); void a25(); void a26(); void a27(); void a28(); void a29();
        void GetSampleFlags(); void SetSampleFlags();
        void GetSampleTime(out long t);
        void SetSampleTime(long t);
        void GetSampleDuration(out long t);
        void SetSampleDuration(long t);
        void GetBufferCount(); void GetBufferByIndex();
        void ConvertToContiguousBuffer(out IMFMediaBuffer b);
        void AddBuffer(IMFMediaBuffer b);
        void RemoveBufferByIndex(); void RemoveAllBuffers(); void GetTotalLength(); void CopyToBuffer();
    }

    [ComImport, Guid("045FA593-8799-42b8-BC8D-8968C6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFMediaBuffer
    {
        void Lock(out IntPtr buf, out int max, out int cur);
        void Unlock();
        void GetCurrentLength(out int len);
        void SetCurrentLength(int len);
        void GetMaxLength(out int len);
    }

    [ComImport, Guid("3137f1cd-fe5e-4805-a5d8-fb477448cb3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFSinkWriter
    {
        void AddStream(IMFMediaType target, out int index);
        void SetInputMediaType(int index, IMFMediaType input, IMFAttributes encodingParams);
        void BeginWriting();
        void WriteSample(int index, IMFSample s);
        void SendStreamTick(int index, long t);
        void PlaceMarker(); void NotifyEndOfSegment(); void Flush();
        void Finish();   // IMFSinkWriter::Finalize (renamed: C# reserves Finalize)
        void GetServiceForStream(); void GetStatistics();
    }

    [ComImport, Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFSourceReader
    {
        void GetStreamSelection();
        void SetStreamSelection(int stream, bool selected);
        void GetNativeMediaType(int stream, int index, out IMFMediaType t);
        void GetCurrentMediaType(int stream, out IMFMediaType t);
        void SetCurrentMediaType(int stream, IntPtr reserved, IMFMediaType t);
        void SetCurrentPosition();
        void ReadSample(int stream, int flags, out int actualStream, out int streamFlags, out long time, out IMFSample s);
        void Flush(); void GetServiceForStream(); void GetPresentationAttribute();
    }

    [ComImport, Guid("7FEE9E9A-4A89-47a6-899C-B6A53A70FB67"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFActivate
    {
        void a00(); void a01(); void a02(); void a03(); void a04(); void a05(); void a06(); void a07(); void a08(); void a09();
        void a10(); void a11(); void a12(); void a13(); void a14(); void a15(); void a16(); void a17(); void a18(); void a19();
        void a20(); void a21(); void a22(); void a23(); void a24(); void a25(); void a26(); void a27(); void a28(); void a29();
        void ActivateObject([MarshalAs(UnmanagedType.LPStruct)] Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        void ShutdownObject(); void DetachObject();
    }

    [ComImport, Guid("279a808d-aec7-40c8-9c6b-a6b492c78a66"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFMediaSource
    {
        void GetEvent(); void BeginGetEvent(); void EndGetEvent(); void QueueEvent();
        void GetCharacteristics(); void CreatePresentationDescriptor(); void Start(); void Stop(); void Pause();
        void Shutdown();
    }

    static class Mf
    {
        public static readonly Guid MT_MAJOR_TYPE = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        public static readonly Guid MT_SUBTYPE = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        public static readonly Guid MT_AVG_BITRATE = new Guid("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
        public static readonly Guid MT_INTERLACE_MODE = new Guid("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
        public static readonly Guid MT_FRAME_SIZE = new Guid("1652c33d-d6b2-4012-b834-72030849a37d");
        public static readonly Guid MT_FRAME_RATE = new Guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
        public static readonly Guid MT_PIXEL_ASPECT_RATIO = new Guid("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
        public static readonly Guid MT_DEFAULT_STRIDE = new Guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
        public static readonly Guid MT_MPEG2_PROFILE = new Guid("ad76a80b-2d5c-4e0b-b375-64e520137036");
        public static readonly Guid MT_MINIMUM_DISPLAY_APERTURE = new Guid("d7388766-18fe-48c6-a177-ee894867c8c4");
        public static readonly Guid MT_AUDIO_NUM_CHANNELS = new Guid("37e48bf5-645e-4c5b-89de-ada9e29b696a");
        public static readonly Guid MT_AUDIO_SAMPLES_PER_SECOND = new Guid("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
        public static readonly Guid MT_AUDIO_BITS_PER_SAMPLE = new Guid("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
        public static readonly Guid MT_AUDIO_AVG_BYTES_PER_SECOND = new Guid("1aab75c8-cfef-451c-ab95-ac034b8e1731");
        public static readonly Guid MT_AUDIO_BLOCK_ALIGNMENT = new Guid("322de230-9eeb-43bd-ab7a-ff412251541d");
        public static readonly Guid MediaType_Video = new Guid("73646976-0000-0010-8000-00AA00389B71");
        public static readonly Guid MediaType_Audio = new Guid("73647561-0000-0010-8000-00AA00389B71");
        public static readonly Guid VideoFormat_H264 = new Guid("34363248-0000-0010-8000-00AA00389B71");
        public static readonly Guid VideoFormat_RGB32 = new Guid("00000016-0000-0010-8000-00AA00389B71");
        public static readonly Guid AudioFormat_AAC = new Guid("00001610-0000-0010-8000-00AA00389B71");
        public static readonly Guid AudioFormat_PCM = new Guid("00000001-0000-0010-8000-00AA00389B71");
        public static readonly Guid DEVSOURCE_SOURCE_TYPE = new Guid("c60ac5fe-252a-478f-a0ef-bc8fa5f7cad3");
        public static readonly Guid DEVSOURCE_AUDCAP = new Guid("14dd9a1c-7cff-41be-b1b9-ba1ac6ecb571");
        public static readonly Guid DEVSOURCE_FRIENDLY_NAME = new Guid("60d0e559-52f8-4fa2-bbce-acdb34a8ec01");
        public static readonly Guid READWRITE_ENABLE_HARDWARE_TRANSFORMS = new Guid("a634a91c-822b-41b9-a494-4de4643612b0");
        public static readonly Guid SOURCE_READER_ENABLE_VIDEO_PROCESSING = new Guid("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");
        public static readonly Guid IID_IMFMediaSource = new Guid("279a808d-aec7-40c8-9c6b-a6b492c78a66");
        public const int FIRST_VIDEO = unchecked((int)0xFFFFFFFC), FIRST_AUDIO = unchecked((int)0xFFFFFFFD), ALL_STREAMS = unchecked((int)0xFFFFFFFE);
        public const int READERF_ERROR = 0x1, READERF_ENDOFSTREAM = 0x2;

        [DllImport("mfplat.dll", PreserveSig = false)] static extern void MFStartup(int version, int flags);
        [DllImport("mfplat.dll", PreserveSig = false)] public static extern void MFCreateMediaType(out IMFMediaType t);
        [DllImport("mfplat.dll", PreserveSig = false)] public static extern void MFCreateAttributes(out IMFAttributes a, int size);
        [DllImport("mfplat.dll", PreserveSig = false)] public static extern void MFCreateSample(out IMFSample s);
        [DllImport("mfplat.dll", PreserveSig = false)] public static extern void MFCreateMemoryBuffer(int max, out IMFMediaBuffer b);
        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode, PreserveSig = false)] public static extern void MFCreateSinkWriterFromURL(string url, IntPtr byteStream, IMFAttributes attrs, out IMFSinkWriter w);
        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode, PreserveSig = false)] public static extern void MFCreateSourceReaderFromURL(string url, IMFAttributes attrs, out IMFSourceReader r);
        [DllImport("mfreadwrite.dll", PreserveSig = false)] public static extern void MFCreateSourceReaderFromMediaSource(IMFMediaSource src, IMFAttributes attrs, out IMFSourceReader r);
        [DllImport("mf.dll", PreserveSig = false)] static extern void MFEnumDeviceSources(IMFAttributes attrs, out IntPtr activates, out int count);
        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")] public static extern void Copy(IntPtr dst, IntPtr src, IntPtr len);

        static bool started; static readonly object startLock = new object();
        public static void Init() { lock (startLock) { if (!started) { MFStartup(0x00020070, 0); started = true; } } }

        public static IMFAttributes A(object o) { return (IMFAttributes)o; }
        public static void Release(object o) { try { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); } catch { } }
        public static long Pair(int hi, int lo) { return ((long)hi << 32) | (uint)lo; }

        public static IMFMediaType NewType(Guid major, Guid sub)
        {
            IMFMediaType t; MFCreateMediaType(out t);
            A(t).SetGUID(MT_MAJOR_TYPE, major); A(t).SetGUID(MT_SUBTYPE, sub);
            return t;
        }

        // Microphones Windows knows about: (friendly name, activation object). Release the objects when done.
        public static List<KeyValuePair<string, IMFActivate>> AudioDevices()
        {
            Init();
            var list = new List<KeyValuePair<string, IMFActivate>>();
            IMFAttributes at; MFCreateAttributes(out at, 1);
            at.SetGUID(DEVSOURCE_SOURCE_TYPE, DEVSOURCE_AUDCAP);
            IntPtr arr; int n;
            MFEnumDeviceSources(at, out arr, out n);
            Release(at);
            for (int i = 0; i < n; i++)
            {
                IntPtr p = Marshal.ReadIntPtr(arr, i * IntPtr.Size);
                var act = (IMFActivate)Marshal.GetObjectForIUnknown(p);
                Marshal.Release(p);
                string name; int len;
                if (A(act).GetAllocatedString(DEVSOURCE_FRIENDLY_NAME, out name, out len) != 0) name = "Microphone " + (i + 1);
                list.Add(new KeyValuePair<string, IMFActivate>(name, act));
            }
            if (arr != IntPtr.Zero) Marshal.FreeCoTaskMem(arr);
            return list;
        }
    }

    // Shared helpers for recordings: microphone names, file names, GIFs and preview pictures.
    static class Rec
    {
        public static List<string> Mics()
        {
            var l = new List<string>();
            try { foreach (var d in Mf.AudioDevices()) { l.Add(d.Key); Mf.Release(d.Value); } }
            catch (Exception ex) { App.Log("mics: " + ex.Message); }
            return l;
        }

        public static string NewPath(string ext)
        {
            DateTime n = DateTime.Now;
            string dir = Path.Combine(App.SaveRoot, n.ToString("yyyy-MM"));
            Directory.CreateDirectory(dir);
            string name = "Pixquill " + n.ToString("yyyy-MM-dd HH.mm.ss");
            string p = Path.Combine(dir, name + ext);
            for (int i = 2; File.Exists(p); i++) p = Path.Combine(dir, name + " (" + i + ")" + ext);
            return p;
        }

        // MP4 -> GIF: at most 15 frames a second and 960 px wide, like before.
        public static bool MakeGif(string video, string gif, out string err)
        {
            err = null;
            string tmp = gif + ".part";
            try
            {
                using (var gw = new GifWriter(tmp))
                {
                    long last = long.MinValue; const long step = 10000000L / 15 - 20000;   // a little slack for timing jitter
                    VideoFrames.Read(video, (frame, t) =>
                    {
                        if (last != long.MinValue && t - last < step) return true;
                        last = t;
                        int w = frame.Width, h = frame.Height;
                        if (w > 960) { h = (int)Math.Round(h * 960.0 / w); w = 960; }
                        if (w == frame.Width) gw.Add(frame, t);
                        else using (var s = new Bitmap(w, h, PixelFormat.Format32bppRgb))
                            {
                                using (var g = Graphics.FromImage(s)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.DrawImage(frame, 0, 0, w, h); }
                                gw.Add(s, t);
                            }
                        return true;
                    });
                    if (gw.Frames == 0) { err = "no frames in the video"; return false; }
                }
                if (File.Exists(gif)) File.Delete(gif);
                File.Move(tmp, gif);
                return true;
            }
            catch (Exception ex) { err = ex.Message; App.Log("gif: " + ex); try { File.Delete(tmp); } catch { } return false; }
        }

        // A preview picture (the first frame), at most 480 wide.
        public static Bitmap Thumb(string media)
        {
            try
            {
                Bitmap first = null;
                if (media.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)) using (var g = new Bitmap(media)) first = new Bitmap(g);
                else VideoFrames.Read(media, (f, t) => { first = new Bitmap(f); return false; });
                if (first == null || first.Width <= 480) return first;
                var s = new Bitmap(480, Math.Max(1, first.Height * 480 / first.Width));
                using (var g = Graphics.FromImage(s)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(first, 0, 0, s.Width, s.Height); }
                first.Dispose();
                return s;
            }
            catch (Exception ex) { App.Log("thumb: " + ex.Message); return null; }
        }
    }

    // Writes an MP4: H.264 video from 32-bit top-down frames, optionally AAC sound from 16-bit PCM samples.
    class Mp4Writer : IDisposable
    {
        IMFSinkWriter w; int vs = -1, aStream = -1; readonly int width, height; readonly long frameTicks;
        readonly object gate = new object(); bool begun, finished;

        Mp4Writer(int width, int height, int fps) { this.width = width; this.height = height; frameTicks = 10000000L / fps; }

        // Opens the file and starts writing (audioRate 0 = no sound). Tries a graphics-card encoder first, then Windows' own.
        public static Mp4Writer Create(string path, int width, int height, int fps, int bitrate, int audioRate, int audioChannels)
        {
            Mf.Init();
            Exception first = null;
            foreach (bool hw in new[] { true, false })
            {
                var m = new Mp4Writer(width, height, fps);
                try
                {
                    m.Open(path, fps, bitrate, hw);
                    if (audioRate > 0) m.AddAudio(audioRate, audioChannels);
                    m.Begin();
                    return m;
                }
                catch (Exception ex) { if (first == null) first = ex; m.Dispose(); try { File.Delete(path); } catch { } }
            }
            throw new Exception("Windows couldn't start the video encoder (" + first.Message + ")", first);
        }

        void Open(string path, int fps, int bitrate, bool hw)
        {
            IMFAttributes at; Mf.MFCreateAttributes(out at, 1);
            at.SetUINT32(Mf.READWRITE_ENABLE_HARDWARE_TRANSFORMS, hw ? 1 : 0);
            Mf.MFCreateSinkWriterFromURL(path, IntPtr.Zero, at, out w);
            Mf.Release(at);
            var outT = Mf.NewType(Mf.MediaType_Video, Mf.VideoFormat_H264);
            Mf.A(outT).SetUINT32(Mf.MT_AVG_BITRATE, bitrate);
            Mf.A(outT).SetUINT32(Mf.MT_INTERLACE_MODE, 2);   // progressive
            Mf.A(outT).SetUINT64(Mf.MT_FRAME_SIZE, Mf.Pair(width, height));
            Mf.A(outT).SetUINT64(Mf.MT_FRAME_RATE, Mf.Pair(fps, 1));
            Mf.A(outT).SetUINT64(Mf.MT_PIXEL_ASPECT_RATIO, Mf.Pair(1, 1));
            Mf.A(outT).SetUINT32(Mf.MT_MPEG2_PROFILE, 77);   // H.264 Main: plays everywhere
            w.AddStream(outT, out vs);
            Mf.Release(outT);
            var inT = Mf.NewType(Mf.MediaType_Video, Mf.VideoFormat_RGB32);
            Mf.A(inT).SetUINT32(Mf.MT_INTERLACE_MODE, 2);
            Mf.A(inT).SetUINT64(Mf.MT_FRAME_SIZE, Mf.Pair(width, height));
            Mf.A(inT).SetUINT64(Mf.MT_FRAME_RATE, Mf.Pair(fps, 1));
            Mf.A(inT).SetUINT64(Mf.MT_PIXEL_ASPECT_RATIO, Mf.Pair(1, 1));
            Mf.A(inT).SetUINT32(Mf.MT_DEFAULT_STRIDE, width * 4);   // positive = top-down rows
            w.SetInputMediaType(vs, inT, null);
            Mf.Release(inT);
        }

        void AddAudio(int rate, int channels)
        {
            var aac = Mf.NewType(Mf.MediaType_Audio, Mf.AudioFormat_AAC);
            Mf.A(aac).SetUINT32(Mf.MT_AUDIO_BITS_PER_SAMPLE, 16);
            Mf.A(aac).SetUINT32(Mf.MT_AUDIO_SAMPLES_PER_SECOND, rate);
            Mf.A(aac).SetUINT32(Mf.MT_AUDIO_NUM_CHANNELS, channels);
            Mf.A(aac).SetUINT32(Mf.MT_AUDIO_AVG_BYTES_PER_SECOND, 20000);   // 160 kbit/s
            w.AddStream(aac, out aStream);
            Mf.Release(aac);
            var pcm = PcmType(rate, channels);
            w.SetInputMediaType(aStream, pcm, null);
            Mf.Release(pcm);
        }

        public static IMFMediaType PcmType(int rate, int channels)
        {
            var pcm = Mf.NewType(Mf.MediaType_Audio, Mf.AudioFormat_PCM);
            Mf.A(pcm).SetUINT32(Mf.MT_AUDIO_BITS_PER_SAMPLE, 16);
            Mf.A(pcm).SetUINT32(Mf.MT_AUDIO_SAMPLES_PER_SECOND, rate);
            Mf.A(pcm).SetUINT32(Mf.MT_AUDIO_NUM_CHANNELS, channels);
            Mf.A(pcm).SetUINT32(Mf.MT_AUDIO_BLOCK_ALIGNMENT, channels * 2);
            Mf.A(pcm).SetUINT32(Mf.MT_AUDIO_AVG_BYTES_PER_SECOND, rate * channels * 2);
            return pcm;
        }

        void Begin() { w.BeginWriting(); begun = true; }

        // bits: width*height 32-bit pixels, top row first; time in 100 ns units
        public void WriteFrame(IntPtr bits, long time)
        {
            int len = width * height * 4;
            IMFMediaBuffer buf; Mf.MFCreateMemoryBuffer(len, out buf);
            IMFSample s = null;
            try
            {
                IntPtr p; int max, cur;
                buf.Lock(out p, out max, out cur);
                Mf.Copy(p, bits, (IntPtr)len);
                buf.Unlock();
                buf.SetCurrentLength(len);
                Mf.MFCreateSample(out s);
                s.AddBuffer(buf);
                s.SetSampleTime(time);
                s.SetSampleDuration(frameTicks);
                lock (gate) w.WriteSample(vs, s);
            }
            finally { Mf.Release(s); Mf.Release(buf); }
        }

        public void WriteFrame(Bitmap b, long time)
        {
            var d = b.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try { WriteFrame(d.Scan0, time); } finally { b.UnlockBits(d); }
        }

        public void WriteAudio(IMFSample s) { lock (gate) w.WriteSample(aStream, s); }

        public void Finish()
        {
            lock (gate)
            {
                if (finished) return; finished = true;
                if (begun) w.Finish();
            }
        }

        public void Dispose() { Mf.Release(w); w = null; }
    }

    // Records an area of the screen (and the microphone) to an MP4 on two background threads.
    class ScreenRecorder
    {
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bi, int usage, out IntPtr bits, IntPtr section, int offset);
        [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CURSORINFO ci);
        [DllImport("user32.dll")] static extern bool GetIconInfo(IntPtr icon, out ICONINFO ii);
        [DllImport("user32.dll")] static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int w, int h, int step, IntPtr brush, int flags);
        [DllImport("winmm.dll")] static extern int timeBeginPeriod(int ms);
        [DllImport("winmm.dll")] static extern int timeEndPeriod(int ms);
        [StructLayout(LayoutKind.Sequential)] struct BITMAPINFOHEADER { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }
        [StructLayout(LayoutKind.Sequential)] struct CURSORINFO { public int cbSize, flags; public IntPtr hCursor; public int x, y; }
        [StructLayout(LayoutKind.Sequential)] struct ICONINFO { public bool fIcon; public int xHotspot, yHotspot; public IntPtr hbmMask, hbmColor; }

        readonly Rectangle area; readonly int fps; readonly bool cursor; readonly string path, micName; readonly int bitrate;
        Thread videoThread, audioThread; volatile bool stopping;
        Mp4Writer writer; IMFSourceReader micReader; IMFMediaSource micSource;
        readonly Stopwatch clock = new Stopwatch();
        readonly ManualResetEvent ready = new ManualResetEvent(false);
        public string Error, AudioNote;
        public int Frames;
        public Action Failed;   // called on a background thread if recording stops by itself

        public ScreenRecorder(Rectangle area, int fps, bool cursor, string micName, string path, int bitrate)
        {
            this.area = area; this.fps = fps; this.cursor = cursor; this.micName = micName ?? ""; this.path = path; this.bitrate = bitrate;
        }

        // Starts recording; throws if Windows can't set it up. Returns once the first frame is being taken.
        public void Start()
        {
            videoThread = new Thread(VideoLoop) { IsBackground = true, Name = "Pixquill record", Priority = ThreadPriority.AboveNormal };
            videoThread.SetApartmentState(ApartmentState.MTA);
            videoThread.Start();
            ready.WaitOne(20000);
            if (Error != null) { videoThread.Join(5000); throw new Exception(Error); }
        }

        int micRate, micChannels;   // 0 = no sound
        void OpenMic()
        {
            IMFActivate pick = null;
            var devs = Mf.AudioDevices();
            foreach (var d in devs) if (pick == null && d.Key == micName) pick = d.Value; else Mf.Release(d.Value);
            if (pick == null) { AudioNote = "the microphone \"" + micName + "\" wasn't found"; return; }
            try
            {
                object o; pick.ActivateObject(Mf.IID_IMFMediaSource, out o);
                micSource = (IMFMediaSource)o;
                Mf.MFCreateSourceReaderFromMediaSource(micSource, null, out micReader);
                IMFMediaType native; micReader.GetNativeMediaType(Mf.FIRST_AUDIO, 0, out native);
                int rate, ch;
                if (Mf.A(native).GetUINT32(Mf.MT_AUDIO_SAMPLES_PER_SECOND, out rate) != 0) rate = 48000;
                if (Mf.A(native).GetUINT32(Mf.MT_AUDIO_NUM_CHANNELS, out ch) != 0) ch = 2;
                Mf.Release(native);
                ch = Math.Max(1, Math.Min(2, ch));
                Exception last = null;
                foreach (int r in new[] { rate == 44100 ? 44100 : 48000, 48000, 44100 })   // the AAC encoder takes 44.1 or 48 kHz
                {
                    try
                    {
                        var pcm = Mp4Writer.PcmType(r, ch);
                        micReader.SetCurrentMediaType(Mf.FIRST_AUDIO, IntPtr.Zero, pcm);
                        Mf.Release(pcm);
                        micRate = r; micChannels = ch;
                        last = null; break;
                    }
                    catch (Exception ex) { last = ex; }
                }
                if (last != null) throw last;
            }
            catch (Exception ex)
            {
                AudioNote = "the microphone couldn't be used (" + ex.Message + ")";
                App.Log("record mic: " + ex);
                CloseMic();
            }
            finally { Mf.Release(pick); }
        }

        void CloseMic()
        {
            Mf.Release(micReader); micReader = null;
            if (micSource != null) { try { micSource.Shutdown(); } catch { } Mf.Release(micSource); micSource = null; }
        }

        void VideoLoop()
        {
            IntPtr screen = IntPtr.Zero, mem = IntPtr.Zero, dib = IntPtr.Zero, old = IntPtr.Zero, bits;
            int w = area.Width, h = area.Height;
            var hotspots = new Dictionary<IntPtr, Point>();
            timeBeginPeriod(1);
            try
            {
                try
                {
                    if (micName.Length > 0) OpenMic();
                    try { writer = Mp4Writer.Create(path, w, h, fps, bitrate, micRate, micChannels); }
                    catch (Exception ex)
                    {
                        if (micRate == 0) throw;
                        App.Log("record with sound failed, trying without: " + ex.Message);   // keep the video even if the sound can't be encoded
                        AudioNote = "the sound couldn't be saved (" + ex.Message + ")"; CloseMic(); micRate = 0;
                        writer = Mp4Writer.Create(path, w, h, fps, bitrate, 0, 0);
                    }
                    screen = Native.GetDC(IntPtr.Zero);
                    mem = CreateCompatibleDC(screen);
                    var bi = new BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
                    dib = CreateDIBSection(mem, ref bi, 0, out bits, IntPtr.Zero, 0);
                    if (dib == IntPtr.Zero) throw new Exception("not enough memory for a " + w + " × " + h + " picture");
                    old = SelectObject(mem, dib);
                }
                catch (Exception ex) { Error = ex.Message; App.Log("record setup: " + ex); CloseMic(); return; }
                finally { ready.Set(); }

                clock.Start();
                if (micReader != null) { audioThread = new Thread(AudioLoop) { IsBackground = true, Name = "Pixquill mic" }; audioThread.Start(); }
                long frameTicks = 10000000L / fps; long n = 0;
                while (!stopping)
                {
                    long now = clock.Elapsed.Ticks, due = n * frameTicks;
                    if (now < due) { Thread.Sleep((int)Math.Max(1, (due - now) / 10000)); continue; }
                    if (now - due > frameTicks * 2) n = now / frameTicks;   // fell behind: skip frames, keep the timing right
                    Native.BitBlt(mem, 0, 0, w, h, screen, area.X, area.Y, 0x00CC0020 | 0x40000000);
                    if (cursor) DrawCursor(mem, hotspots);
                    writer.WriteFrame(bits, n * frameTicks);
                    Frames++; n++;
                }
            }
            catch (Exception ex)
            {
                Error = ex.Message; App.Log("record: " + ex);
                stopping = true;
                if (Failed != null) try { Failed(); } catch { }
            }
            finally
            {
                stopping = true;
                if (audioThread != null) audioThread.Join(3000);
                try { if (writer != null && Error == null) writer.Finish(); }
                catch (Exception ex) { Error = "couldn't finish the file (" + ex.Message + ")"; App.Log("record finish: " + ex); }
                if (writer != null) writer.Dispose();
                CloseMic();
                if (old != IntPtr.Zero) SelectObject(mem, old);
                if (dib != IntPtr.Zero) DeleteObject(dib);
                if (mem != IntPtr.Zero) DeleteDC(mem);
                if (screen != IntPtr.Zero) Native.ReleaseDC(IntPtr.Zero, screen);
                timeEndPeriod(1);
            }
        }

        void DrawCursor(IntPtr dc, Dictionary<IntPtr, Point> hotspots)
        {
            var ci = new CURSORINFO { cbSize = Marshal.SizeOf(typeof(CURSORINFO)) };
            if (!GetCursorInfo(ref ci) || (ci.flags & 1) == 0 || ci.hCursor == IntPtr.Zero) return;
            Point hot;
            if (!hotspots.TryGetValue(ci.hCursor, out hot))
            {
                ICONINFO ii;
                if (GetIconInfo(ci.hCursor, out ii))
                {
                    hot = new Point(ii.xHotspot, ii.yHotspot);
                    if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
                    if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
                }
                hotspots[ci.hCursor] = hot;
            }
            DrawIconEx(dc, ci.x - hot.X - area.X, ci.y - hot.Y - area.Y, ci.hCursor, 0, 0, 0, IntPtr.Zero, 3);
        }

        void AudioLoop()
        {
            long first = -1, offset = 0;
            try
            {
                while (!stopping)
                {
                    int idx, flags; long ts; IMFSample s;
                    micReader.ReadSample(Mf.FIRST_AUDIO, 0, out idx, out flags, out ts, out s);
                    if ((flags & (Mf.READERF_ERROR | Mf.READERF_ENDOFSTREAM)) != 0) { Mf.Release(s); break; }
                    if (s == null) continue;
                    try
                    {
                        long dur; s.GetSampleDuration(out dur);
                        if (first < 0) { first = ts; offset = Math.Max(0, clock.Elapsed.Ticks - dur); }
                        s.SetSampleTime(ts - first + offset);
                        writer.WriteAudio(s);
                    }
                    finally { Mf.Release(s); }
                }
            }
            catch (Exception ex) { if (!stopping) { AudioNote = "the microphone stopped (" + ex.Message + ")"; App.Log("record mic loop: " + ex); } }
        }

        public TimeSpan Elapsed { get { return clock.Elapsed; } }

        // Stops and finishes the file (waits up to 20 s). Error is set if something went wrong.
        public void Stop()
        {
            stopping = true;
            if (videoThread != null && !videoThread.Join(20000)) Error = Error ?? "the recording didn't finish in time";
        }
    }

    // Reads the frames of a video file as 32-bit pictures (top row first) through Windows' decoders.
    static class VideoFrames
    {
        // onFrame(picture, time in 100 ns) returns false to stop. The picture is reused: copy it to keep it.
        public static void Read(string path, Func<Bitmap, long, bool> onFrame)
        {
            Mf.Init();
            IMFAttributes at; Mf.MFCreateAttributes(out at, 1);
            at.SetUINT32(Mf.SOURCE_READER_ENABLE_VIDEO_PROCESSING, 1);   // lets Windows turn the video into RGB
            IMFSourceReader r; Mf.MFCreateSourceReaderFromURL(path, at, out r);
            Mf.Release(at);
            Bitmap pic = null;
            try
            {
                r.SetStreamSelection(Mf.ALL_STREAMS, false);
                r.SetStreamSelection(Mf.FIRST_VIDEO, true);
                var want = Mf.NewType(Mf.MediaType_Video, Mf.VideoFormat_RGB32);
                r.SetCurrentMediaType(Mf.FIRST_VIDEO, IntPtr.Zero, want);
                Mf.Release(want);
                int w = 0, h = 0, stride = 0, cropX = 0, cropY = 0, cropW = 0, cropH = 0;
                Action readType = () =>
                {
                    IMFMediaType cur; r.GetCurrentMediaType(Mf.FIRST_VIDEO, out cur);
                    long size; Mf.A(cur).GetUINT64(Mf.MT_FRAME_SIZE, out size);
                    w = (int)(size >> 32); h = (int)(size & 0xFFFFFFFF);
                    int st; stride = Mf.A(cur).GetUINT32(Mf.MT_DEFAULT_STRIDE, out st) == 0 ? st : w * 4;
                    cropX = 0; cropY = 0; cropW = w; cropH = h;
                    var blob = new byte[16]; int got; IntPtr raw = Marshal.AllocHGlobal(16); int hr;
                    try { hr = Mf.A(cur).GetBlob(Mf.MT_MINIMUM_DISPLAY_APERTURE, raw, 16, out got); if (hr == 0) Marshal.Copy(raw, blob, 0, 16); }
                    finally { Marshal.FreeHGlobal(raw); }
                    if (hr == 0 && got >= 16)
                    {
                        int ax = BitConverter.ToInt16(blob, 2), ay = BitConverter.ToInt16(blob, 6), aw = BitConverter.ToInt32(blob, 8), ah = BitConverter.ToInt32(blob, 12);
                        if (aw > 0 && ah > 0 && ax + aw <= w && ay + ah <= h) { cropX = ax; cropY = ay; cropW = aw; cropH = ah; }
                    }
                    Mf.Release(cur);
                    if (pic != null) pic.Dispose();
                    pic = new Bitmap(cropW, cropH, PixelFormat.Format32bppRgb);
                };
                readType();
                while (true)
                {
                    int idx, flags; long ts; IMFSample s;
                    r.ReadSample(Mf.FIRST_VIDEO, 0, out idx, out flags, out ts, out s);
                    if ((flags & 0x20) != 0) readType();   // the format changed
                    if ((flags & (Mf.READERF_ERROR | Mf.READERF_ENDOFSTREAM)) != 0) { Mf.Release(s); break; }
                    if (s == null) continue;
                    IMFMediaBuffer buf = null;
                    try
                    {
                        s.ConvertToContiguousBuffer(out buf);
                        IntPtr p; int max, cur;
                        buf.Lock(out p, out max, out cur);
                        try
                        {
                            int abs = Math.Abs(stride);
                            if (cur < abs * h) continue;
                            var d = pic.LockBits(new Rectangle(0, 0, cropW, cropH), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                            for (int y = 0; y < cropH; y++)
                            {
                                int srcRow = stride > 0 ? y + cropY : h - 1 - (y + cropY);
                                Mf.Copy(d.Scan0 + y * d.Stride, p + srcRow * abs + cropX * 4, (IntPtr)(cropW * 4));
                            }
                            pic.UnlockBits(d);
                        }
                        finally { buf.Unlock(); }
                    }
                    finally { Mf.Release(buf); Mf.Release(s); }
                    if (!onFrame(pic, ts)) break;
                }
            }
            finally { Mf.Release(r); if (pic != null) pic.Dispose(); }
        }
    }

    // A small animated-GIF encoder: a 255-colour palette per frame (median cut), only the changed part of each frame
    // is stored (the rest is see-through, so the previous frame shows), and frames that didn't change are merged.
    class GifWriter : IDisposable
    {
        readonly Stream fs; int width, height; int[] prev; public int Frames;
        byte[] pending; long pendingTime = -1; bool first = true;
        long lastTime; int csWritten;   // centiseconds written so far, to keep the timing exact
        long lastAdd;   // time of the latest frame given, changed or not

        public GifWriter(string path) { fs = new FileStream(path, FileMode.Create, FileAccess.Write); }

        public void Add(Bitmap frame, long time)
        {
            lastAdd = time;
            int w = frame.Width, h = frame.Height;
            var px = new int[w * h];
            var d = frame.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            for (int y = 0; y < h; y++) Marshal.Copy(d.Scan0 + y * d.Stride, px, y * w, w);
            frame.UnlockBits(d);
            if (first)
            {
                width = w; height = h; first = false;
                var head = new List<byte>();
                head.AddRange(Encoding.ASCII.GetBytes("GIF89a"));
                head.AddRange(BitConverter.GetBytes((ushort)w)); head.AddRange(BitConverter.GetBytes((ushort)h));
                head.Add(0x70); head.Add(0); head.Add(0);   // no global palette
                head.AddRange(new byte[] { 0x21, 0xFF, 11 }); head.AddRange(Encoding.ASCII.GetBytes("NETSCAPE2.0"));
                head.AddRange(new byte[] { 3, 1, 0, 0, 0 });   // loop forever
                fs.Write(head.ToArray(), 0, head.Count);
            }
            if (w != width || h != height) return;
            // the part that changed since the last stored frame
            int x0 = 0, y0 = 0, x1 = w - 1, y1 = h - 1;
            if (prev != null)
            {
                x0 = w; y0 = h; x1 = -1; y1 = -1;
                for (int y = 0; y < h; y++)
                {
                    int row = y * w;
                    for (int x = 0; x < w; x++)
                        if (((px[row + x] ^ prev[row + x]) & 0xFFFFFF) != 0)
                        { if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; y1 = y; }
                }
                if (x1 < 0) return;   // nothing changed: the previous frame just stays up longer
            }
            Flush(time);
            pending = EncodeFrame(px, w, x0, y0, x1 - x0 + 1, y1 - y0 + 1, prev);
            pendingTime = time;
            prev = px;
            Frames++;
        }

        // writes the waiting frame now that we know how long it shows
        void Flush(long until)
        {
            if (pending == null) return;
            if (csWritten == 0 && lastTime == 0) lastTime = pendingTime;
            long totalCs = (until - lastTime) / 100000;   // since the first frame
            int cs = (int)Math.Max(2, totalCs - csWritten);
            csWritten += cs;
            pending[4] = (byte)(cs & 0xFF); pending[5] = (byte)(cs >> 8);
            fs.Write(pending, 0, pending.Length);
            pending = null;
        }

        static byte[] EncodeFrame(int[] px, int stride, int fx, int fy, int fw, int fh, int[] prev)
        {
            // colour histogram on 5 bits per channel, with exact sums so palette colours are true averages
            var count = new int[32768]; var sr = new long[32768]; var sg = new long[32768]; var sb = new long[32768];
            for (int y = fy; y < fy + fh; y++)
                for (int x = fx; x < fx + fw; x++)
                {
                    int i = y * stride + x, c = px[i];
                    if (prev != null && ((c ^ prev[i]) & 0xFFFFFF) == 0) continue;
                    int r = (c >> 16) & 255, g = (c >> 8) & 255, b = c & 255, k = ((r >> 3) << 10) | ((g >> 3) << 5) | (b >> 3);
                    count[k]++; sr[k] += r; sg[k] += g; sb[k] += b;
                }
            var pal = MedianCut(count, sr, sg, sb, 255);
            // nearest palette entry for each used histogram cell
            var map = new byte[32768];
            for (int k = 0; k < 32768; k++)
            {
                if (count[k] == 0) continue;
                int r = (int)(sr[k] / count[k]), g = (int)(sg[k] / count[k]), b = (int)(sb[k] / count[k]), best = 0, bd = int.MaxValue;
                for (int p = 0; p < pal.Count; p++)
                {
                    int c = pal[p], dr = ((c >> 16) & 255) - r, dg = ((c >> 8) & 255) - g, db = (c & 255) - b;
                    int dd = dr * dr * 3 + dg * dg * 4 + db * db * 2;
                    if (dd < bd) { bd = dd; best = p; }
                }
                map[k] = (byte)best;
            }
            var idx = new byte[fw * fh]; int o = 0;
            for (int y = fy; y < fy + fh; y++)
                for (int x = fx; x < fx + fw; x++, o++)
                {
                    int i = y * stride + x, c = px[i];
                    if (prev != null && ((c ^ prev[i]) & 0xFFFFFF) == 0) { idx[o] = 255; continue; }   // see-through: unchanged
                    idx[o] = map[(((c >> 19) & 31) << 10) | (((c >> 11) & 31) << 5) | ((c >> 3) & 31)];
                }
            var ms = new MemoryStream();
            ms.Write(new byte[] { 0x21, 0xF9, 4, (byte)((1 << 2) | 1), 0, 0, 255, 0 }, 0, 8);   // keep previous, index 255 see-through; delay filled in later
            ms.WriteByte(0x2C);
            foreach (int v in new[] { fx, fy, fw, fh }) { ms.WriteByte((byte)(v & 255)); ms.WriteByte((byte)(v >> 8)); }
            ms.WriteByte(0x87);   // local palette of 256 entries
            for (int p = 0; p < 256; p++)
            {
                int c = p < pal.Count ? pal[p] : 0;
                ms.WriteByte((byte)((c >> 16) & 255)); ms.WriteByte((byte)((c >> 8) & 255)); ms.WriteByte((byte)(c & 255));
            }
            Lzw(idx, ms);
            return ms.ToArray();
        }

        // median cut over the histogram cells: split the box with the most pixels × widest range until there are n
        static List<int> MedianCut(int[] count, long[] sr, long[] sg, long[] sb, int n)
        {
            var cells = new List<int>();
            for (int k = 0; k < 32768; k++) if (count[k] > 0) cells.Add(k);
            var boxes = new List<List<int>> { cells };
            while (boxes.Count < n)
            {
                int bi = -1; long bestScore = 0; int bestAxis = 0;
                for (int i = 0; i < boxes.Count; i++)
                {
                    var bx = boxes[i]; if (bx.Count < 2) continue;
                    int[] lo = { 31, 31, 31 }, hi = { 0, 0, 0 }; long pixels = 0;
                    foreach (int k in bx)
                    {
                        int r = k >> 10, g = (k >> 5) & 31, b = k & 31;
                        if (r < lo[0]) lo[0] = r; if (r > hi[0]) hi[0] = r;
                        if (g < lo[1]) lo[1] = g; if (g > hi[1]) hi[1] = g;
                        if (b < lo[2]) lo[2] = b; if (b > hi[2]) hi[2] = b;
                        pixels += count[k];
                    }
                    int axis = 0, range = hi[0] - lo[0];
                    if (hi[1] - lo[1] > range) { axis = 1; range = hi[1] - lo[1]; }
                    if (hi[2] - lo[2] > range) { axis = 2; range = hi[2] - lo[2]; }
                    long score = (long)Math.Sqrt(pixels) * (range + 1);
                    if (range > 0 && score > bestScore) { bestScore = score; bi = i; bestAxis = axis; }
                }
                if (bi < 0) break;
                var box = boxes[bi]; int sh = bestAxis == 0 ? 10 : bestAxis == 1 ? 5 : 0;
                box.Sort((a, b) => ((a >> sh) & 31).CompareTo((b >> sh) & 31));
                long total = 0; foreach (int k in box) total += count[k];
                long run = 0; int cut = 1;
                for (int i = 0; i < box.Count - 1; i++) { run += count[box[i]]; if (run * 2 >= total) { cut = i + 1; break; } cut = i + 1; }
                // don't split between two cells with the same value on the axis
                while (cut < box.Count && cut > 0 && ((box[cut] >> sh) & 31) == ((box[cut - 1] >> sh) & 31)) cut++;
                if (cut >= box.Count) { cut = box.Count - 1; while (cut > 0 && ((box[cut] >> sh) & 31) == ((box[cut - 1] >> sh) & 31)) cut--; }
                if (cut <= 0) break;
                boxes[bi] = box.GetRange(0, cut);
                boxes.Add(box.GetRange(cut, box.Count - cut));
            }
            var pal = new List<int>();
            foreach (var bx in boxes)
            {
                long c = 0, r = 0, g = 0, b = 0;
                foreach (int k in bx) { c += count[k]; r += sr[k]; g += sg[k]; b += sb[k]; }
                if (c > 0) pal.Add((int)(r / c) << 16 | (int)(g / c) << 8 | (int)(b / c));
            }
            if (pal.Count == 0) pal.Add(0);
            return pal;
        }

        // GIF's LZW compression (variable-length codes up to 12 bits), written in 255-byte blocks
        static int[] table = new int[4096 * 256];
        static void Lzw(byte[] data, Stream outS)
        {
            outS.WriteByte(8);
            var block = new byte[256]; int blen = 0; int acc = 0, accBits = 0;
            int bits = 9, clear = 256, eoi = 257, next = 258;
            var used = new List<int>();
            Action<int> emit = code =>
            {
                acc |= code << accBits; accBits += bits;
                while (accBits >= 8)
                {
                    block[++blen] = (byte)(acc & 255); acc >>= 8; accBits -= 8;
                    if (blen == 255) { block[0] = 255; outS.Write(block, 0, 256); blen = 0; }
                }
            };
            for (int i = 0; i < table.Length; i++) table[i] = -1;
            emit(clear);
            int cur = -1;
            foreach (byte k in data)
            {
                if (cur < 0) { cur = k; continue; }
                int key = (cur << 8) | k;
                int found = table[key];
                if (found >= 0) { cur = found; continue; }
                emit(cur);
                if (next > (1 << bits) - 1 && bits < 12) bits++;
                if (next < 4096) { table[key] = next++; used.Add(key); }
                else
                {
                    emit(clear);
                    foreach (int u in used) table[u] = -1;
                    used.Clear(); next = 258; bits = 9;
                }
                cur = k;
            }
            if (cur >= 0) emit(cur);
            if (next > (1 << bits) - 1 && bits < 12) bits++;
            emit(eoi);
            if (accBits > 0) { block[++blen] = (byte)(acc & 255); if (blen == 255) { block[0] = 255; outS.Write(block, 0, 256); blen = 0; } }
            if (blen > 0) { block[0] = (byte)blen; outS.Write(block, 0, blen + 1); }
            outS.WriteByte(0);
        }

        public void Dispose()
        {
            if (!first)
            {
                Flush(Math.Max(lastAdd, pendingTime) + 10000000L / 15);   // the last picture stays up until the video ends
                fs.WriteByte(0x3B);
            }
            fs.Dispose();
        }
    }

    // The bar under the area being recorded: options before, timer and Stop during.
    class RecordBar : FloatWindow
    {
        Label text;
        Button record, stop, cancel, format, mic, cursor;
        public Action OnRecord, OnStop, OnCancel;
        public RecordBar(Rectangle area)
        {
            Font = new Font("Segoe UI", 10f);
            Padding = new Padding(10, 6, 6, 6);
            text = new Label { Dock = DockStyle.Fill, ForeColor = Color.White, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
            Controls.Add(text);
            cancel = Btn("Cancel", Color.FromArgb(58, 58, 66), 84); cancel.Click += delegate { if (OnCancel != null) OnCancel(); };
            stop = Btn("■  Stop", Color.FromArgb(200, 40, 40), 96, "v12-stop"); stop.Click += delegate { if (OnStop != null) OnStop(); }; stop.Visible = false;
            record = Btn("●  Record", Color.FromArgb(58, 58, 66), 104, "v12-record"); record.FlatAppearance.BorderColor = Color.FromArgb(200, 40, 40); record.FlatAppearance.BorderSize = 2;   // dark so the red dot shows
            record.Click += delegate { if (OnRecord != null) OnRecord(); };
            cursor = Btn("", Color.FromArgb(46, 46, 54), 150, "v12-clicks"); cursor.Click += delegate { Settings.Current.RecordCursor = !Settings.Current.RecordCursor; Settings.Current.Save(); Labels(); };
            mic = Btn("", Color.FromArgb(46, 46, 54), 146, "v12-mic"); mic.Click += delegate { PickMic(); };
            format = Btn("", Color.FromArgb(46, 46, 54), 78); format.Click += delegate { Settings.Current.RecordFormat = Settings.Current.RecordFormat == "gif" ? "mp4" : "gif"; Settings.Current.Save(); Labels(); };
            // docked right: the last added sits furthest left
            foreach (var b in new[] { cancel, stop, record, cursor, mic, format }) Controls.Add(b);
            Labels();
            var mon = Screen.FromRectangle(area).Bounds;
            int w = Math.Min(Math.Max(area.Width, 860), mon.Width - 20), h = 46;
            int x = Math.Max(mon.X + 4, Math.Min(mon.Right - w - 4, area.X + (area.Width - w) / 2));
            int y = area.Bottom + 10 + h <= mon.Bottom ? area.Bottom + 10 : area.Y - h - 10 >= mon.Y ? area.Y - h - 10 : mon.Bottom - h - 50;
            Bounds = new Rectangle(x, y, w, h);
        }

        Button Btn(string t, Color c, int w, string icon = null)
        {
            var b = new Button { Text = t, Dock = DockStyle.Right, Width = (int)(w * App.Scale), FlatStyle = FlatStyle.Flat, BackColor = c, ForeColor = Color.White, Margin = new Padding(4) };
            b.FlatAppearance.BorderColor = Color.FromArgb(28, 28, 32);
            b.FlatAppearance.BorderSize = 3;
            var pic = icon == null ? null : App.Icon16(icon, 18);
            if (pic != null)
            {
                b.Image = pic; b.ImageAlign = ContentAlignment.MiddleLeft; b.TextImageRelation = TextImageRelation.ImageBeforeText;
                b.Text = t.TrimStart('■', '●', ' ');   // the art replaces the text symbol
            }
            return b;
        }

        void Labels()
        {
            bool gif = Settings.Current.RecordFormat == "gif";
            format.Text = gif ? "GIF ▾" : "MP4 ▾";
            mic.Text = gif ? "No sound in GIF" : string.IsNullOrEmpty(Settings.Current.RecordMic) ? "Mic: off ▾" : "Mic: on ▾";
            mic.Enabled = !gif;
            cursor.Text = Settings.Current.RecordCursor ? "Pointer: shown" : "Pointer: hidden";
        }

        void PickMic()
        {
            var m = new ContextMenuStrip { Renderer = new DarkRenderer(), ShowImageMargin = false, ShowCheckMargin = true };
            m.Items.Add(new ToolStripMenuItem("No microphone", null, delegate { Settings.Current.RecordMic = ""; Settings.Current.Save(); Labels(); }) { Checked = string.IsNullOrEmpty(Settings.Current.RecordMic) });
            var list = Rec.Mics();
            foreach (var n in list)
            {
                string name = n;
                m.Items.Add(new ToolStripMenuItem(name, null, delegate { Settings.Current.RecordMic = name; Settings.Current.Save(); Labels(); }) { Checked = name == Settings.Current.RecordMic });
            }
            if (list.Count == 0) m.Items.Add(new ToolStripMenuItem("(no microphones found)") { Enabled = false });
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(new ToolStripMenuItem("Sound playing on the PC can't be recorded yet") { Enabled = false });
            m.Show(mic, new Point(0, mic.Height));
        }

        public void Recording()
        {
            record.Visible = format.Visible = mic.Visible = cursor.Visible = false;
            stop.Visible = true;
        }

        public void Busy(string s)
        {
            record.Visible = format.Visible = mic.Visible = cursor.Visible = stop.Visible = false;
            cancel.Visible = false;
            Say(s, false);
        }

        public void Say(string s, bool warn)
        {
            text.Text = s;
            text.ForeColor = warn ? Color.FromArgb(255, 190, 90) : Color.White;
        }
    }

    // One recording: pick options, 3-2-1, record until Stop (or the capture hotkey), then save.
    class RecordSession
    {
        public static RecordSession Current;
        public bool IsRecording { get { return rec != null && !stopping; } }

        Rectangle area;
        AreaFrame frame; RecordBar bar; Countdown count;
        ScreenRecorder rec; string outPath, tmpPath; bool gif, stopping, cancelled;
        DateTime started; System.Windows.Forms.Timer tick;

        public static void Begin(Rectangle screenArea)
        {
            if (Current != null) return;
            // H.264 wants even sizes
            var a = new Rectangle(screenArea.X, screenArea.Y, screenArea.Width & ~1, screenArea.Height & ~1);
            if (a.Width < 16 || a.Height < 16) return;
            Current = new RecordSession { area = a };
            Current.Setup();
        }

        void Setup()
        {
            frame = new AreaFrame(area, App.Accent); frame.Show();
            bar = new RecordBar(area);
            bar.OnRecord = () => CountIn();
            bar.OnStop = () => Stop(false);
            bar.OnCancel = () => Stop(true);
            bar.Say(area.Width + " × " + area.Height + "  ·  choose, then Record", false);
            bar.Show();
        }

        void CountIn()
        {
            bar.Busy("Get ready…");
            count = Countdown.Run(area, 3, "Recording", () => { count = null; StartRecording(); }, () => { count = null; Stop(true); });
        }

        // MP4s: about 0.12 bits per pixel per frame, within 1.5–16 Mbit/s. A GIF is made from a sharper MP4 afterwards.
        public static int Bitrate(Rectangle area, int fps, bool forGif)
        {
            double b = area.Width * (double)area.Height * fps * (forGif ? 0.3 : 0.12);
            return (int)Math.Max(1500000, Math.Min(forGif ? 24000000 : 16000000, b));
        }

        void StartRecording()
        {
            gif = Settings.Current.RecordFormat == "gif";
            outPath = Rec.NewPath(gif ? ".gif" : ".mp4");
            tmpPath = gif ? Path.Combine(App.DataDir, "rec-temp.mp4") : outPath;
            string micName = gif ? "" : Settings.Current.RecordMic ?? "";
            int fps = gif ? 15 : Math.Max(5, Math.Min(60, Settings.Current.RecordFps <= 0 ? 30 : Settings.Current.RecordFps));
            try
            {
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
                rec = new ScreenRecorder(area, fps, Settings.Current.RecordCursor, micName, tmpPath, Bitrate(area, fps, gif));
                rec.Failed = () => { try { bar.BeginInvoke((Action)Ended); } catch { } };
                rec.Start();
                App.Log("record start " + area + (micName.Length > 0 ? " mic" : "") + (gif ? " gif" : "") + (rec.AudioNote != null ? " (" + rec.AudioNote + ")" : ""));
            }
            catch (Exception ex) { App.Log("record: " + ex); rec = null; Fail("Couldn't start recording: " + ex.Message); return; }
            started = DateTime.Now;
            frame.BackColor = Color.FromArgb(230, 40, 40);
            bar.Recording();
            tick = new System.Windows.Forms.Timer { Interval = 250 };
            tick.Tick += delegate { Tick(); };
            tick.Start();
            Tick();
        }

        void Tick()
        {
            var t = DateTime.Now - started;
            bool blink = t.Milliseconds < 500;
            bar.Say((blink ? "●" : "○") + "  " + ((int)t.TotalMinutes).ToString("00") + ":" + t.Seconds.ToString("00") + "   Recording " + (gif ? "a GIF" : "") +
                (rec != null && rec.AudioNote != null ? "  ·  no sound: " + rec.AudioNote : "") +
                "  ·  " + Settings.Current.Hotkey + " or Stop to finish", rec != null && rec.AudioNote != null);
        }

        // the recorder stopped by itself while recording: something went wrong (out of disk space, the encoder failed…)
        void Ended()
        {
            if (stopping || cancelled || rec == null) return;
            string why = rec.Error ?? "unknown error";
            App.Log("record ended early: " + why);
            rec = null;
            Fail("Recording stopped: " + why);
        }

        bool failed;
        void Fail(string s)
        {
            failed = true;
            if (tick != null) tick.Stop();
            if (frame != null) { frame.Close(); frame = null; }
            s = s.Length > 160 ? s.Substring(0, 160) + "…" : s;
            bar.Busy(s);
            bar.Say(s, true);
            var t = new System.Windows.Forms.Timer { Interval = 8000 };
            t.Tick += delegate { t.Stop(); t.Dispose(); CloseAll(); };
            t.Start();
            bar.Cursor = Cursors.Hand; bar.Click += delegate { CloseAll(); };
        }

        // the capture hotkey while recording stops it; while choosing options it starts it
        public void Hotkey()
        {
            if (failed || stopping) return;
            if (rec != null) Stop(false);
            else if (count == null) CountIn();
        }

        public void Stop(bool cancel)
        {
            if (stopping) return;
            cancelled = cancel;
            if (count != null) { var c = count; count = null; c.Close(); }
            if (rec == null) { CloseAll(); return; }   // not started yet
            stopping = true;
            if (tick != null) tick.Stop();
            frame.Close(); frame = null;
            bar.Busy(cancel ? "Cancelling…" : "Saving…");
            var r = rec;
            System.Threading.Tasks.Task.Run(() => r.Stop()).ContinueWith(_ => { try { bar.BeginInvoke((Action)AfterStop); } catch { } });
        }

        void AfterStop()
        {
            if (cancelled)
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                App.Log("record cancelled");
                CloseAll(); return;
            }
            string note = rec.AudioNote;
            if (rec.Error != null || !File.Exists(tmpPath) || new FileInfo(tmpPath).Length == 0)
            {
                string why = rec.Error ?? "the file is empty";
                App.Log("record: nothing saved. " + why);
                stopping = false; rec = null; cancelled = false;
                Fail("Nothing was saved: " + why);
                return;
            }
            App.Log("record frames " + rec.Frames);
            if (!gif) { Done(outPath, note); return; }
            bar.Busy("Making the GIF…");
            string err = null; bool ok = false;
            System.Threading.Tasks.Task.Run(() => { ok = Rec.MakeGif(tmpPath, outPath, out err); }).ContinueWith(_ =>
            {
                try
                {
                    bar.BeginInvoke((Action)(() =>
                    {
                        try { File.Delete(tmpPath); } catch { }
                        if (ok) Done(outPath, null);
                        else { App.Log("gif: " + err); stopping = false; rec = null; Fail("Couldn't make the GIF: " + err); }
                    }));
                }
                catch { }
            });
        }

        void Done(string path, string note)
        {
            App.Log("record saved " + path + " " + new FileInfo(path).Length + " bytes, " + Math.Round((DateTime.Now - started).TotalSeconds) + " s");
            var near = area;
            CloseAll();
            new RecordDoneForm(path, near, note == null ? null : "No sound: " + note).Show();
        }

        void CloseAll()
        {
            if (tick != null) { tick.Stop(); tick.Dispose(); tick = null; }
            if (count != null) { count.Close(); count = null; }
            if (frame != null) { frame.Close(); frame = null; }
            if (bar != null) { bar.Close(); bar = null; }
            if (Current == this) Current = null;
        }
    }

    // After a recording: a first-frame preview and what to do with the file.
    class RecordDoneForm : Form
    {
        string path; Bitmap thumb; PictureBox pic; Label info; Button gifBtn;
        public RecordDoneForm(string path, Rectangle near, string note = null)
        {
            this.path = path;
            Text = "Pixquill – recording saved"; Icon = App.AppIcon;
            BackColor = Color.FromArgb(24, 24, 27); ForeColor = Color.FromArgb(230, 230, 235);
            Font = new Font("Segoe UI", 10f); FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = true;
            AutoScaleMode = AutoScaleMode.Dpi; AutoScaleDimensions = new SizeF(96f, 96f);
            ClientSize = new Size(560, 446);
            StartPosition = FormStartPosition.Manual;
            var wa = Screen.FromRectangle(near).WorkingArea;
            Location = new Point(wa.X + (wa.Width - Width) / 2, wa.Y + (wa.Height - Height) / 2);
            pic = new PictureBox { Left = 20, Top = 16, Width = 520, Height = 292, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.FromArgb(14, 14, 16), Cursor = Cursors.Hand };
            pic.Click += delegate { Play(); };
            Controls.Add(pic);
            info = new Label { Left = 20, Top = 314, Width = 520, Height = 64, ForeColor = Color.FromArgb(200, 200, 208) };
            Controls.Add(info);
            int x = 20, y = 390;
            Add("▶  Play", ref x, y, 96).Click += delegate { Play(); };
            Add("Show in folder", ref x, y, 120).Click += delegate { App.ShowInFolder(this.path); };
            Add("Copy file", ref x, y, 92).Click += delegate { CopyFile(); };
            if (path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) { gifBtn = Add("Make a GIF", ref x, y, 104); gifBtn.Click += delegate { MakeGif(); }; }
            var del = Add("Delete", ref x, y, 70); del.ForeColor = Color.FromArgb(255, 150, 150);
            del.Click += delegate
            {
                try { Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(this.path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin); Close(); }
                catch (Exception ex) { info.Text = "Couldn't delete: " + ex.Message; }
            };
            ShowInfo(note);
            System.Threading.Tasks.Task.Run(() => Rec.Thumb(path)).ContinueWith(t =>
            {
                try { BeginInvoke((Action)(() => { if (IsDisposed) { if (t.Result != null) t.Result.Dispose(); return; } thumb = t.Result; pic.Image = thumb; })); } catch { }
            });
        }

        Button Add(string t, ref int x, int y, int w)
        {
            var b = new Button { Text = t, Left = x, Top = y, Width = w, Height = 34, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(58, 58, 66), ForeColor = Color.White };
            b.FlatAppearance.BorderColor = Color.FromArgb(80, 80, 88);
            Controls.Add(b); x += w + 6; return b;
        }

        void ShowInfo(string extra)
        {
            long len = 0; try { len = new FileInfo(path).Length; } catch { }
            string size = len > 1 << 20 ? (len / 1048576.0).ToString("0.0") + " MB" : Math.Max(1, len / 1024) + " KB";
            info.Text = Path.GetFileName(path) + "  ·  " + size + "\r\n" + (extra ?? "Saved in " + Path.GetDirectoryName(path));
        }

        void Play() { try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch (Exception ex) { info.Text = ex.Message; } }

        void CopyFile()
        {
            try
            {
                var files = new System.Collections.Specialized.StringCollection(); files.Add(path);
                Clipboard.SetFileDropList(files);
                ShowInfo("Copied – paste it into a chat, an email or a folder");
            }
            catch (Exception ex) { info.Text = "Couldn't reach the clipboard: " + ex.Message; }
        }

        void MakeGif()
        {
            gifBtn.Enabled = false; ShowInfo("Making the GIF…");
            string src = path, gif = Path.ChangeExtension(path, ".gif"), err = null; bool ok = false;
            System.Threading.Tasks.Task.Run(() => { ok = Rec.MakeGif(src, gif, out err); }).ContinueWith(_ =>
            {
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (IsDisposed) return;
                        if (!ok) { gifBtn.Enabled = true; ShowInfo("Couldn't make the GIF: " + err); return; }
                        long len = new FileInfo(gif).Length;
                        path = gif; gifBtn.Visible = false;
                        ShowInfo("GIF made (the MP4 is kept too)  ·  " + (len > 1 << 20 ? (len / 1048576.0).ToString("0.0") + " MB" : len / 1024 + " KB"));
                    }));
                }
                catch { }
            });
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int on = 1;
            try { Native.DwmSetWindowAttribute(Handle, 20, ref on, 4); } catch { }
        }

        protected override void OnShown(EventArgs e) { base.OnShown(e); TopMost = true; Activate(); TopMost = false; }

        protected override void Dispose(bool disposing) { if (disposing && thumb != null) thumb.Dispose(); base.Dispose(disposing); }
    }

    // ------------------------------------------------------------------ Image > Resize picture or canvas
    class ResizeForm : Form
    {
        public Size Result; public bool CanvasMode; public Color Fill = Color.White;
        Size orig; NumericUpDown wBox, hBox, pct; CheckBox keep; RadioButton rScale, rCanvas; ComboBox fillBox; bool busy;

        public ResizeForm(Size original)
        {
            orig = original; Result = original;
            Text = "Resize"; Icon = App.AppIcon;
            BackColor = Color.FromArgb(24, 24, 27); ForeColor = Color.FromArgb(230, 230, 235);
            Font = new Font("Segoe UI", 10f); FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent; AutoScaleMode = AutoScaleMode.Dpi; AutoScaleDimensions = new SizeF(96f, 96f);
            ClientSize = new Size(420, 300);
            rScale = new RadioButton { Text = "Resize the picture (stretch or shrink it)", Left = 18, Top = 14, Width = 390, Checked = true, ForeColor = ForeColor };
            rCanvas = new RadioButton { Text = "Change the canvas (add or trim space around it)", Left = 18, Top = 40, Width = 390, ForeColor = ForeColor };
            Controls.Add(rScale); Controls.Add(rCanvas);
            Controls.Add(new Label { Text = "Now " + orig.Width + " × " + orig.Height + " px", Left = 18, Top = 74, Width = 380, ForeColor = Color.FromArgb(150, 150, 158) });
            Controls.Add(new Label { Text = "Width", Left = 18, Top = 106, Width = 70 });
            wBox = Num(96, 103, orig.Width);
            Controls.Add(new Label { Text = "Height", Left = 210, Top = 106, Width = 60 });
            hBox = Num(276, 103, orig.Height);
            Controls.Add(new Label { Text = "Percent", Left = 18, Top = 142, Width = 70 });
            pct = Num(96, 139, 100); pct.Maximum = 1000;
            keep = new CheckBox { Text = "Keep the proportions", Left = 210, Top = 140, Width = 200, Checked = true, ForeColor = ForeColor };
            Controls.Add(keep);
            Controls.Add(new Label { Text = "New space", Left = 18, Top = 180, Width = 76 });
            fillBox = new ComboBox { Left = 96, Top = 177, Width = 160, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Color.FromArgb(40, 40, 46), ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Enabled = false };
            fillBox.Items.AddRange(new object[] { "White", "Black", "See-through" });
            fillBox.SelectedIndex = 0;
            Controls.Add(fillBox);
            Controls.Add(new Label { Text = "(kept centred)", Left = 262, Top = 180, Width = 150, ForeColor = Color.FromArgb(150, 150, 158) });
            rCanvas.CheckedChanged += delegate { fillBox.Enabled = rCanvas.Checked; keep.Checked = !rCanvas.Checked; };
            wBox.ValueChanged += delegate { Sync(wBox); };
            hBox.ValueChanged += delegate { Sync(hBox); };
            pct.ValueChanged += delegate { Sync(pct); };
            var ok = Btn("OK", 214, 250); ok.BackColor = Color.FromArgb(0, 120, 212);
            var cancel = Btn("Cancel", 314, 250);
            ok.Click += delegate
            {
                Result = new Size((int)wBox.Value, (int)hBox.Value); CanvasMode = rCanvas.Checked;
                Fill = fillBox.SelectedIndex == 1 ? Color.Black : fillBox.SelectedIndex == 2 ? Color.Transparent : Color.White;
                DialogResult = DialogResult.OK;
            };
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; };
            AcceptButton = ok; CancelButton = cancel;
        }

        NumericUpDown Num(int x, int y, int v)
        {
            var n = new NumericUpDown { Left = x, Top = y, Width = 96, Minimum = 1, Maximum = 20000, Value = v, BackColor = Color.FromArgb(40, 40, 46), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
            Controls.Add(n); return n;
        }
        Button Btn(string t, int x, int y)
        {
            var b = new Button { Text = t, Left = x, Top = y, Width = 92, Height = 32, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(58, 58, 66), ForeColor = Color.White };
            b.FlatAppearance.BorderColor = Color.FromArgb(80, 80, 88);
            Controls.Add(b); return b;
        }

        static decimal Fit(NumericUpDown n, double v) { return Math.Max(n.Minimum, Math.Min(n.Maximum, (decimal)Math.Max(1, Math.Round(v)))); }

        void Sync(NumericUpDown from)
        {
            if (busy) return; busy = true;
            try
            {
                if (from == pct)
                {
                    double k = (double)pct.Value / 100;
                    wBox.Value = Fit(wBox, orig.Width * k); hBox.Value = Fit(hBox, orig.Height * k);
                }
                else if (keep.Checked)
                {
                    if (from == wBox) hBox.Value = Fit(hBox, (double)wBox.Value * orig.Height / orig.Width);
                    else wBox.Value = Fit(wBox, (double)hBox.Value * orig.Width / orig.Height);
                    pct.Value = Fit(pct, (double)wBox.Value * 100 / orig.Width);
                }
            }
            finally { busy = false; }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int on = 1;
            try { Native.DwmSetWindowAttribute(Handle, 20, ref on, 4); } catch { }
        }

        public static Bitmap ScaleTo(Bitmap src, Size to)
        {
            var o = new Bitmap(to.Width, to.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(o))
            using (var ia = new ImageAttributes())
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.CompositingMode = CompositingMode.SourceCopy;
                ia.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(src, new Rectangle(0, 0, to.Width, to.Height), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, ia);
            }
            return o;
        }

        // the picture centred on a canvas of the new size (cut off at the edges if it's smaller)
        public static Bitmap CanvasTo(Bitmap src, Size to, Color fill)
        {
            var o = new Bitmap(to.Width, to.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(o))
            {
                g.Clear(fill);
                g.DrawImage(src, new Rectangle((to.Width - src.Width) / 2, (to.Height - src.Height) / 2, src.Width, src.Height));
            }
            return o;
        }
    }

    // ------------------------------------------------------------------ settings
    class Settings
    {
        public string SaveFolder;
        public string Hotkey = "Ctrl+Shift+X";
        public string LastArea = "";        // "x,y,w,h" on screen: the last area captured, for "capture the same area again"
        public bool OpenEditor = true;
        public string Format = "png";

        public bool ShowRecent = true;      // the editor's "Recent" strip of thumbnails on the right
        public bool Crosshair = true;       // capture screen: lines across the screen through the pointer (X)
        public bool CaptureGrid = false;    // capture screen: grid (G)
        public bool EditorGrid = false;     // editor: grid over the picture, never saved into it (Ctrl+G)
        public bool ShowToolNames = false;  // short names under the editor's tool icons
        // screen recording
        public string RecordFormat = "mp4"; // "mp4" or "gif"
        public string RecordMic = "";       // microphone name as Windows shows it; "" = no sound
        public bool RecordCursor = true;    // show the mouse pointer in recordings
        public int RecordFps = 30;
        public int Delay = 5;               // seconds for "Capture after a delay"

        public static Settings Current = new Settings();
        static string FilePath { get { return Path.Combine(App.DataDir, "settings.json"); } }
        public static string DefaultFolder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Pixquill"); } }

        public static void Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    Current = new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(FilePath, Encoding.UTF8)) ?? new Settings();
            }
            catch (Exception ex) { App.Log("settings: " + ex.Message); Current = new Settings(); }
            if (string.IsNullOrWhiteSpace(Current.SaveFolder)) Current.SaveFolder = DefaultFolder;
            if (Current.Format != "jpg") Current.Format = "png";
            uint m, k;
            if (!ParseHotkey(Current.Hotkey, out m, out k)) Current.Hotkey = "Ctrl+Shift+X";
        }

        public void Save()
        {
            try { File.WriteAllText(FilePath, new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(this), Encoding.UTF8); }
            catch (Exception ex) { App.Log("settings save: " + ex.Message); }
        }

        // "Ctrl+Shift+X" -> RegisterHotKey modifiers + virtual key
        public static bool ParseHotkey(string s, out uint mods, out uint vk)
        {
            mods = 0; vk = 0;
            if (string.IsNullOrWhiteSpace(s)) return false;
            foreach (var part in s.Split('+').Select(p => p.Trim()))
            {
                switch (part.ToLowerInvariant())
                {
                    case "ctrl": case "control": mods |= 0x2; break;
                    case "alt": mods |= 0x1; break;
                    case "shift": mods |= 0x4; break;
                    case "win": mods |= 0x8; break;
                    default:
                        Keys key;
                        if (!Enum.TryParse(part, true, out key)) return false;
                        vk = (uint)key; break;
                }
            }
            return vk != 0 && (mods != 0 || (vk >= (uint)Keys.F1 && vk <= (uint)Keys.F24) || vk == (uint)Keys.PrintScreen);
        }

        public static string HotkeyText(Keys k)
        {
            var key = k & Keys.KeyCode;
            if (key == Keys.ControlKey || key == Keys.ShiftKey || key == Keys.Menu || key == Keys.LWin || key == Keys.RWin || key == Keys.None) return null;
            var parts = new List<string>();
            if ((k & Keys.Control) != 0) parts.Add("Ctrl");
            if ((k & Keys.Alt) != 0) parts.Add("Alt");
            if ((k & Keys.Shift) != 0) parts.Add("Shift");
            parts.Add(key.ToString());
            return string.Join("+", parts);
        }
    }

    class SettingsForm : Form
    {
        TextBox folder, hotkey; ComboBox format; CheckBox openEditor, startup;
        public Func<string, bool> ApplyHotkey;     // returns false if another app has that key
        public Func<bool> IsStartup; public Action<bool> SetStartup;

        public SettingsForm()
        {
            var s = Settings.Current;
            Text = "Pixquill – settings"; Icon = App.AppIcon;
            BackColor = Color.FromArgb(24, 24, 27); ForeColor = Color.FromArgb(230, 230, 235);
            Font = new Font("Segoe UI", 10f); FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen; ClientSize = new Size(620, 340); KeyPreview = true;
            int y = 18;
            Controls.Add(Lbl("Save captures in", 18, y));
            folder = Box(s.SaveFolder, 190, y - 3, 320);
            var browse = Btn("Browse…", 520, y - 4, 82);
            browse.Click += delegate
            {
                using (var d = new FolderBrowserDialog { SelectedPath = folder.Text, Description = "Where should captures be saved?" })
                    if (d.ShowDialog(this) == DialogResult.OK) folder.Text = d.SelectedPath;
            };
            y += 48;
            Controls.Add(Lbl("Capture hotkey", 18, y));
            hotkey = Box(s.Hotkey, 190, y - 3, 200);
            hotkey.ReadOnly = true; hotkey.Cursor = Cursors.Hand;
            hotkey.KeyDown += (o, e) => { e.SuppressKeyPress = true; var t = Settings.HotkeyText(e.KeyData); if (t != null) hotkey.Text = t; };
            Controls.Add(Lbl("click it, then press keys", 400, y, 200, Color.FromArgb(150, 150, 158)));
            y += 48;
            Controls.Add(Lbl("Save as", 18, y));
            format = new ComboBox { Left = 190, Top = y - 4, Width = 200, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Color.FromArgb(40, 40, 46), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
            format.Items.Add("PNG (sharp, larger files)"); format.Items.Add("JPG (smaller files)");
            format.SelectedIndex = s.Format == "jpg" ? 1 : 0;
            Controls.Add(format);
            y += 48;
            openEditor = Chk("Open the editor after each capture (otherwise just save and copy)", 18, y, s.OpenEditor); y += 36;
            startup = Chk("Start with Windows", 18, y, false); y += 36;

            var save = Btn("Save", 410, 292, 92); save.BackColor = Color.FromArgb(0, 120, 212);
            var cancel = Btn("Cancel", 510, 292, 92);
            save.Click += delegate { SaveAll(); };
            cancel.Click += delegate { Close(); };
            AcceptButton = save; CancelButton = cancel;
        }

        protected override void OnLoad(EventArgs e) { base.OnLoad(e); if (IsStartup != null) startup.Checked = IsStartup(); }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int on = 1;
            try { Native.DwmSetWindowAttribute(Handle, 20, ref on, 4); } catch { }
        }

        Label Lbl(string t, int x, int y, int w = 170, Color? c = null, int h = 24)
        {
            return new Label { Text = t, Left = x, Top = y, Width = w, Height = h, ForeColor = c ?? ForeColor };
        }
        TextBox Box(string t, int x, int y, int w)
        {
            var b = new TextBox { Text = t, Left = x, Top = y, Width = w, BackColor = Color.FromArgb(40, 40, 46), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
            Controls.Add(b); return b;
        }
        Button Btn(string t, int x, int y, int w)
        {
            var b = new Button { Text = t, Left = x, Top = y, Width = w, Height = 32, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(58, 58, 66), ForeColor = Color.White };
            b.FlatAppearance.BorderColor = Color.FromArgb(80, 80, 88);
            Controls.Add(b); return b;
        }
        CheckBox Chk(string t, int x, int y, bool on)
        {
            var c = new CheckBox { Text = t, Left = x, Top = y, Width = 580, Height = 26, Checked = on, ForeColor = ForeColor };
            Controls.Add(c); return c;
        }

        void SaveAll()
        {
            var s = Settings.Current;
            string f = folder.Text.Trim();
            try { Directory.CreateDirectory(f); }
            catch (Exception ex) { MessageBox.Show(this, "Can't use that folder:\n\n" + ex.Message, "Pixquill"); return; }
            uint m, k;
            if (!Settings.ParseHotkey(hotkey.Text, out m, out k)) { MessageBox.Show(this, "Pick a hotkey with Ctrl, Alt or Shift (or an F key).", "Pixquill"); return; }
            if (hotkey.Text != s.Hotkey && ApplyHotkey != null && !ApplyHotkey(hotkey.Text))
            {
                MessageBox.Show(this, hotkey.Text + " is already used by another app. Pick a different one.", "Pixquill");
                return;
            }
            s.SaveFolder = f; s.Hotkey = hotkey.Text;
            s.Format = format.SelectedIndex == 1 ? "jpg" : "png";
            s.OpenEditor = openEditor.Checked;
            s.Save();
            if (SetStartup != null) SetStartup(startup.Checked);
            Close();
        }
    }

    // ------------------------------------------------------------------ hotkey + tray
    class HotkeyWindow : NativeWindow
    {
        public Action Pressed;
        public HotkeyWindow() { CreateHandle(new CreateParams()); }
        public bool Register(string text)
        {
            uint m, k;
            if (!Settings.ParseHotkey(text, out m, out k)) return false;
            Unregister();
            return Native.RegisterHotKey(Handle, 1, m | 0x4000, k);
        }
        public void Unregister() { Native.UnregisterHotKey(Handle, 1); }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0312 && Pressed != null) Pressed();
            base.WndProc(ref m);
        }
    }

    class TrayApp : ApplicationContext
    {
        NotifyIcon icon;
        HotkeyWindow hk;
        Control invoker;
        bool busy;
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "Pixquill";

        bool ApplyHotkey(string text)
        {
            if (hk.Register(text)) { icon.Text = "Pixquill Beta  (" + text + ")"; return true; }
            hk.Register(Settings.Current.Hotkey);
            return false;
        }

        void OpenSettings()
        {
            var f = Application.OpenForms.OfType<SettingsForm>().FirstOrDefault();
            if (f != null) { f.Activate(); return; }
            f = new SettingsForm { ApplyHotkey = ApplyHotkey, IsStartup = IsStartup, SetStartup = SetStartup };
            f.Show();
        }

        public TrayApp(string cmd, string arg)
        {
            invoker = new Control(); invoker.CreateControl();
            var unused = invoker.Handle;
            hk = new HotkeyWindow();
            hk.Pressed = () => invoker.BeginInvoke((Action)(() => HotkeyOrClick()));
            bool ok = hk.Register(Settings.Current.Hotkey);

            icon = new NotifyIcon { Icon = App.TrayIcon, Text = "Pixquill Beta  (" + Settings.Current.Hotkey + ")", Visible = true, ContextMenuStrip = BuildMenu() };
            icon.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) invoker.BeginInvoke((Action)(() => HotkeyOrClick())); };
            if (!ok)
            {
                App.Log("hotkey " + Settings.Current.Hotkey + " is taken by another app");
                icon.ShowBalloonTip(6000, "Pixquill", Settings.Current.Hotkey + " is already used by another app, so it won't start a capture. Click this tray icon, or pick another key in Settings.", ToolTipIcon.Warning);
            }

            StartListener();
            Trash.FlushAll();   // anything left waiting by a crash
            LibraryForm.OpenEditor = OpenFile;
            // read the words in older captures quietly, a little after start-up
            var idx = new System.Windows.Forms.Timer { Interval = 20000 };
            idx.Tick += delegate { idx.Stop(); idx.Dispose(); Library.IndexAll(); };
            idx.Start();
            WelcomeForm.CaptureNow = () => invoker.BeginInvoke((Action)(() => Capture()));
            if (App.FirstRun)
            {
                Settings.Current.Save();   // so the welcome shows only once
                if (cmd != "capture" && cmd != "text") invoker.BeginInvoke((Action)(() => WelcomeForm.Open()));
            }
            if (cmd == "capture") invoker.BeginInvoke((Action)(() => Capture()));
            else if (cmd == "record") invoker.BeginInvoke((Action)(() => Record()));
            else if (cmd == "text") invoker.BeginInvoke((Action)(() => Capture(true)));
            else if (cmd == "edit") invoker.BeginInvoke((Action)(() => OpenFile(arg)));
        }

        void StartListener()
        {
            var evCap = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\PixquillTool.Capture");
            var evOpen = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\PixquillTool.Open");
            var evQuit = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\PixquillTool.Quit");
            var evText = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\PixquillTool.Text");
            var evAgain = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\PixquillTool.Again");
            var evRecord = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\PixquillTool.Record");
            var t = new Thread(() =>
            {
                var hs = new WaitHandle[] { evCap, evOpen, evQuit, evText, evAgain, evRecord };
                while (true)
                {
                    int i = WaitHandle.WaitAny(hs);
                    try
                    {
                        if (i == 0) invoker.BeginInvoke((Action)(() => Capture()));
                        else if (i == 1)
                        {
                            string f = Path.Combine(App.DataDir, "open.txt");
                            string p = File.Exists(f) ? File.ReadAllText(f).Trim() : "";
                            invoker.BeginInvoke((Action)(() => OpenFile(p)));
                        }
                        else if (i == 3) invoker.BeginInvoke((Action)(() => Capture(true)));
                        else if (i == 4) invoker.BeginInvoke((Action)(() => CaptureAgain()));
                        else if (i == 5) invoker.BeginInvoke((Action)(() => { if (RecordSession.Current != null) RecordSession.Current.Hotkey(); else Record(); }));
                        else { invoker.BeginInvoke((Action)ExitApp); return; }
                    }
                    catch (Exception ex) { App.Log("listener: " + ex.Message); }
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        ContextMenuStrip BuildMenu()
        {
            var m = new ContextMenuStrip { Renderer = new DarkRenderer(), ShowImageMargin = false, Font = new Font("Segoe UI", 9.5f) };
            var cap = new ToolStripMenuItem("Capture", null, delegate { Capture(); }) { ShortcutKeyDisplayString = "Ctrl+Shift+X", Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) };
            m.Items.Add(cap);
            m.Items.Add(new ToolStripMenuItem("Library \u2013 search all captures", null, delegate { LibraryForm.Open(); }));
            m.Items.Add(new ToolStripMenuItem("Copy text from screen", null, delegate { Capture(true); }) { ShortcutKeyDisplayString = "Ctrl+Shift+X, T" });
            m.Items.Add(new ToolStripMenuItem("Pin an area to the screen", null, delegate { Capture(false, true); }) { ShortcutKeyDisplayString = "Ctrl+Shift+X, P" });
            m.Items.Add(new ToolStripMenuItem("Scrolling capture (scroll by hand)", null, delegate { Capture(false, false, true); }) { ShortcutKeyDisplayString = "Ctrl+Shift+X, S" });
            m.Items.Add(new ToolStripMenuItem("Capture the last area again", null, delegate { CaptureAgain(); }) { ShortcutKeyDisplayString = "Ctrl+Shift+X, R" });
            m.Items.Add(new ToolStripMenuItem("Record the screen (MP4 or GIF)", null, delegate { Record(); }) { ShortcutKeyDisplayString = "Ctrl+Shift+X, V" });
            var delay = new ToolStripMenuItem("Capture after a delay");
            delay.DropDown = new ToolStripDropDownMenu { Renderer = new DarkRenderer(), ShowImageMargin = false, ShowCheckMargin = true };
            foreach (int sec in new[] { 3, 5, 10, 15, 30 })
            {
                int n = sec;
                var it = new ToolStripMenuItem(n + " seconds", null, delegate { Settings.Current.Delay = n; Settings.Current.Save(); Delayed(n); });
                delay.DropDownItems.Add(it);
            }
            delay.DropDownOpening += delegate { foreach (ToolStripMenuItem it in delay.DropDownItems) it.Checked = it.Text == Settings.Current.Delay + " seconds"; };
            m.Items.Add(delay);
            var closePins = new ToolStripMenuItem("Close all pins", null, delegate { PinForm.CloseAll(); });
            m.Opening += delegate { closePins.Enabled = PinForm.All.Count > 0; closePins.Text = PinForm.All.Count > 0 ? "Close all pins (" + PinForm.All.Count + ")" : "Close all pins"; };
            m.Items.Add(closePins);
            m.Items.Add(new ToolStripSeparator());
            var recent = new ToolStripMenuItem("Recent");
            recent.DropDown = new ToolStripDropDownMenu { Renderer = new DarkRenderer(), ShowImageMargin = false };
            recent.DropDownItems.Add("(none yet)");
            recent.DropDownOpening += delegate { FillRecent(recent); };
            m.Items.Add(recent);
            m.Items.Add(new ToolStripMenuItem("Open screenshots folder", null, delegate { App.ShowInFolder(null); }));
            m.Items.Add(new ToolStripMenuItem("Open an image\u2026", null, delegate { PickFile(); }));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(new ToolStripMenuItem("Settings\u2026", null, delegate { OpenSettings(); }));
            var start = new ToolStripMenuItem("Start with Windows");
            start.Click += delegate { SetStartup(!IsStartup()); };
            m.Opening += delegate { start.Checked = IsStartup(); };
            m.Items.Add(start);
            m.Items.Add(new ToolStripMenuItem("Practice the editor", null, delegate { Practice.Open(); }));
            m.Items.Add(new ToolStripMenuItem("About Pixquill", null, delegate { WelcomeForm.Open(); }));
            m.Items.Add(new ToolStripMenuItem("Exit", null, delegate { ExitApp(); }));
            App.MenuIcons(m, "Capture", "menu-capture", "Library", "menu-library", "Copy text from screen", "menu-capturetext", "Pin an area", "menu-pinpicture",
                "Open screenshots folder", "menu-folder", "Open an image", "menu-showfolder", "Settings", "menu-settings", "Exit", "menu-quit",
                "Scrolling capture", "more-scroll", "Capture after a delay", "more-timer", "Capture the last area", "menu-capture", "Close all pins", "more-closepins", "Recent", "more-recent",
                "Record the screen", "v12-video", "Practice the editor", "more-edit");
            return m;
        }

        void FillRecent(ToolStripMenuItem recent)
        {
            recent.DropDownItems.Clear();
            try
            {
                var files = Directory.Exists(App.SaveRoot)
                    ? new DirectoryInfo(App.SaveRoot).EnumerateFiles("*.*", SearchOption.AllDirectories)
                        .Where(f => f.Extension.Equals(".png", StringComparison.OrdinalIgnoreCase) || f.Extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(f => f.LastWriteTime).Take(12).ToList()
                    : new List<FileInfo>();
                foreach (var f in files)
                {
                    string path = f.FullName;
                    var it = new ToolStripMenuItem(f.LastWriteTime.ToString("ddd d MMM  h:mm tt") + "   " + Path.GetFileNameWithoutExtension(f.Name), null, delegate { OpenFile(path); });
                    try { using (var b = App.Load(path)) it.Image = Thumb(b); } catch { }
                    recent.DropDownItems.Add(it);
                }
                if (files.Count == 0) recent.DropDownItems.Add(new ToolStripMenuItem("(none yet)") { Enabled = false });
                else ((ToolStripDropDownMenu)recent.DropDown).ShowImageMargin = true;
            }
            catch (Exception ex) { App.Log("recent: " + ex.Message); }
        }

        static Bitmap Thumb(Bitmap b)
        {
            int h = 40, w = Math.Max(1, Math.Min(90, b.Width * h / Math.Max(1, b.Height)));
            var t = new Bitmap(w, h);
            using (var g = Graphics.FromImage(t)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(b, 0, 0, w, h); }
            return t;
        }

        // A countdown in the middle of the screen the pointer is on (open a menu meanwhile), then the capture screen.
        Countdown delayCount;
        void Delayed(int seconds)
        {
            if (delayCount != null && !delayCount.IsDisposed) delayCount.Close();
            var mon = Screen.FromPoint(Cursor.Position).Bounds;
            delayCount = Countdown.Run(new Rectangle(mon.Right - 220, mon.Bottom - 260, 200, 200), seconds, "Capture",
                () => { delayCount = null; Capture(); }, () => { delayCount = null; });
        }

        // The capture hotkey and tray click: while a recording is set up or running they belong to it.
        void HotkeyOrClick()
        {
            if (RecordSession.Current != null) { RecordSession.Current.Hotkey(); return; }
            Capture();
        }

        public void Record() { Capture(false, false, false, true); }

        void PickFile()
        {
            using (var d = new OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif", InitialDirectory = App.SaveRoot })
                if (d.ShowDialog() == DialogResult.OK) OpenFile(d.FileName);
        }

        void OpenFile(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
                var b = App.Load(path);
                var ed = new Editor(b, path, Screen.FromPoint(Cursor.Position).Bounds, "Opened " + Path.GetFileName(path));
                ed.Show();
            }
            catch (Exception ex) { App.Log("open: " + ex); }
        }

        // ---- the same area again
        static Rectangle LastArea()
        {
            try
            {
                var p = (Settings.Current.LastArea ?? "").Split(',').Select(int.Parse).ToArray();
                if (p.Length == 4 && p[2] > 0 && p[3] > 0) return new Rectangle(p[0], p[1], p[2], p[3]);
            }
            catch { }
            return Rectangle.Empty;
        }

        static void RememberArea(Rectangle r)
        {
            Settings.Current.LastArea = r.X + "," + r.Y + "," + r.Width + "," + r.Height;
            Settings.Current.Save();
        }

        // Save, copy and open (or just flash) a finished capture.
        void SaveCapture(Bitmap cut, Rectangle screenRect)
        {
            if (Settings.Current.OpenEditor) CloseOldEditors(); else UnparkEditors();
            string path = App.NewPath();
            App.Save(cut, path);
            Library.Changed(path);
            bool copied = App.CopyImage(cut);
            if (!Settings.Current.OpenEditor)
            {
                FlashForm.Flash(screenRect);
                icon.ShowBalloonTip(2500, "Saved" + (copied ? " and copied" : ""), path, ToolTipIcon.None);
                cut.Dispose();
                return;
            }
            new Editor(cut, path, screenRect, (copied ? "Copied to clipboard  ·  " : "") + "Saved " + path).Show();
        }

        // Editors that were open when a new capture started. They are hidden so they don't end up
        // in the frozen screen; a finished capture closes them (marks saved), a cancelled one brings them back.
        List<Editor> parked;

        static List<Editor> OpenEditors()
        {
            var l = new List<Editor>();
            foreach (Form f in Application.OpenForms) { var ed = f as Editor; if (ed != null && !ed.IsDisposed) l.Add(ed); }
            return l;
        }

        void ParkEditors()
        {
            parked = OpenEditors().Where(e => e.Visible).ToList();
            if (parked.Count == 0) return;
            foreach (var ed in parked) ed.Hide();
            Application.DoEvents();
            Thread.Sleep(180); // let the windows actually leave the screen before it is grabbed
        }

        void UnparkEditors()
        {
            if (parked == null) return;
            foreach (var ed in parked) if (!ed.IsDisposed) ed.Show();
            parked = null;
        }

        // Call before the new capture is copied: closing saves each old editor's marks without touching the clipboard.
        void CloseOldEditors()
        {
            var all = OpenEditors();
            if (parked != null) foreach (var ed in parked) if (!ed.IsDisposed && !all.Contains(ed)) all.Add(ed);
            parked = null;
            foreach (var ed in all)
            {
                try { ed.SaveNow(false); ed.Close(); }
                catch (Exception ex) { App.Log("close old editor: " + ex.Message); }
            }
        }

        // Capture exactly the last area again, with no dragging (falls back to a normal capture the first time).
        public void CaptureAgain()
        {
            var area = LastArea();
            if (area.IsEmpty) { Capture(); return; }
            if (busy || ScrollSession.Running) return;
            busy = true;
            try
            {
                ParkEditors();
                Rectangle virt;
                using (Bitmap shot = App.GrabVirtual(out virt))
                {
                    var r = area; r.Offset(-virt.X, -virt.Y);
                    r.Intersect(new Rectangle(0, 0, shot.Width, shot.Height));
                    if (r.Width < 1 || r.Height < 1) { UnparkEditors(); busy = false; Capture(); return; }
                    var cut = shot.Clone(r, PixelFormat.Format32bppArgb);
                    var screenRect = r; screenRect.Offset(virt.Location);
                    SaveCapture(cut, screenRect);
                }
            }
            catch (Exception ex) { App.Log("capture again: " + ex); }
            finally { busy = false; UnparkEditors(); }
        }

        public void Capture() { Capture(false, false, false); }
        public void Capture(bool textMode) { Capture(textMode, false, false); }
        public void Capture(bool textMode, bool pinMode) { Capture(textMode, pinMode, false); }

        public void Capture(bool textMode, bool pinMode, bool scrollMode) { Capture(textMode, pinMode, scrollMode, false); }

        public void Capture(bool textMode, bool pinMode, bool scrollMode, bool videoMode)
        {
            if (busy || ScrollSession.Running || RecordSession.Current != null) return;
            bool autoScroll = false;
            busy = true;
            try
            {
                ParkEditors();
                Rectangle virt;
                Bitmap shot = App.GrabVirtual(out virt);
                var wins = App.VisibleWindows(virt);
                Rectangle res;
                using (var ov = new Overlay(shot, virt, wins, textMode))
                {
                    ov.PinMode = pinMode; ov.ScrollMode = scrollMode; ov.VideoMode = videoMode;
                    var last = LastArea(); if (!last.IsEmpty) { last.Offset(-virt.X, -virt.Y); ov.LastArea = last; }
                    if (ov.ShowDialog() != DialogResult.OK) { shot.Dispose(); return; }
                    res = ov.Result;
                    textMode = ov.TextMode;
                    pinMode = ov.PinMode;
                    scrollMode = ov.ScrollMode;
                    autoScroll = ov.AutoScrollPage;
                    videoMode = ov.VideoMode;
                }
                if (videoMode)
                {
                    // record the live screen in that area (the frozen picture was only for choosing it)
                    shot.Dispose();
                    var area = res; area.Offset(virt.Location);
                    UnparkEditors();
                    RecordSession.Begin(area);
                    return;
                }
                if (scrollMode)
                {
                    shot.Dispose();
                    CloseOldEditors();
                    var area = res; area.Offset(virt.Location);
                    var park = new Point(area.X + area.Width / 2, area.Y + area.Height / 2);
                    new ScrollSession(area, !autoScroll, park, (bmp, note) =>
                    {
                        string p = App.NewPath();
                        App.Save(bmp, p);
                        Library.Changed(p);
                        bool ok = App.CopyImage(bmp);
                        string m = "Scrolling capture " + bmp.Width + " × " + bmp.Height.ToString("N0") + " px (" + note + ")  ·  " + (ok ? "Copied  ·  " : "") + "Saved";
                        new Editor(bmp, p, area, m).Show();
                    }).Start();
                    return;
                }
                Bitmap cut = shot.Clone(res, PixelFormat.Format32bppArgb);
                shot.Dispose();
                { var la = res; la.Offset(virt.Location); RememberArea(la); }
                if (pinMode)
                {
                    // pin only: float it exactly where it was, nothing saved until you ask
                    new PinForm(cut, null, new Point(res.X + virt.X, res.Y + virt.Y)).Show();
                    return;
                }
                if (textMode)
                {
                    // text only: nothing saved, the words go to the clipboard
                    var near = res; near.Offset(virt.Location);
                    App.ReadText(cut, near, true, null);
                    return;
                }
                var screenRect = res; screenRect.Offset(virt.Location);
                SaveCapture(cut, screenRect);
            }
            catch (Exception ex) { App.Log("capture: " + ex); }
            finally { busy = false; UnparkEditors(); }
        }

        static bool IsStartup()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(RunName) != null;
        }

        static void SetStartup(bool on)
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
            {
                if (on) k.SetValue(RunName, "\"" + Application.ExecutablePath + "\"");
                else if (k.GetValue(RunName) != null) k.DeleteValue(RunName);
            }
        }

        void ExitApp()
        {
            App.Log("exit (tray Exit or the quit command)");
            try { hk.Unregister(); } catch { }
            Trash.FlushAll();   // deletes still waiting for Undo go to the Recycle Bin now
            icon.Visible = false;
            foreach (var f in Application.OpenForms.Cast<Form>().ToList()) f.Close();
            ExitThread();
        }
    }

    // ------------------------------------------------------------------ entry
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            try { if (!Native.SetProcessDpiAwarenessContext(new IntPtr(-4))) Native.SetProcessDPIAware(); }
            catch { try { Native.SetProcessDPIAware(); } catch { } }
            App.Init();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string cmd = args.Length > 0 ? args[0].ToLowerInvariant().TrimStart('-', '/') : "";
            string arg = args.Length > 1 ? args[1] : "";
            if (cmd != "" && cmd != "capture" && cmd != "text" && cmd != "edit" && cmd != "quit" && cmd != "again" && cmd != "record" && cmd != "rectest" && cmd != "practicetest" && cmd != "manualshots" && cmd != "selftest" && cmd != "makeicon" && cmd != "ocrtest" && File.Exists(args[0]))
            { arg = args[0]; cmd = "edit"; }

            if (cmd == "selftest") { SelfTest(arg); return; }
            if (cmd == "rectest") { RecTest(arg); return; }
            if (cmd == "practicetest") { PracticeTest(arg); return; }
            if (cmd == "manualshots") { ManualShots(arg); return; }
            if (cmd == "stitchtest") { StitchTest(arg); return; }
            if (cmd == "ocrtest")
            {
                // Pixquill.exe ocrtest <image> <out.txt>
                string outPath = args.Length > 2 ? args[2] : arg + ".txt";
                try { using (var b = App.Load(arg)) File.WriteAllText(outPath, Ocr.Read(b).Result); }
                catch (Exception ex) { File.WriteAllText(outPath, "ERROR " + ex); }
                return;
            }
            if (cmd == "makeicon")
            {
                using (var b = App.Logo(256)) { App.SaveIco(b, Path.Combine(arg, "Pixquill.ico")); b.Save(Path.Combine(arg, "pixquill.png"), ImageFormat.Png); }
                return;
            }

            bool first;
            var mutex = new Mutex(true, @"Local\PixquillTool.Single", out first);
            if (!first)
            {
                Native.AllowSetForegroundWindow(-1);
                string name = cmd == "capture" ? "Capture" : cmd == "again" ? "Again" : cmd == "record" ? "Record" : cmd == "text" ? "Text" : cmd == "edit" ? "Open" : cmd == "quit" ? "Quit" : null;
                if (name == "Open") File.WriteAllText(Path.Combine(App.DataDir, "open.txt"), Path.GetFullPath(arg));
                if (name != null)
                    using (var ev = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\PixquillTool." + name)) ev.Set();
                return;
            }
            if (cmd == "quit") return;

            Application.ThreadException += (s, e) => App.Log("error: " + e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => App.Log("fatal: " + e.ExceptionObject);
            // a start with no matching "exit" line means the process was killed from outside
            App.Log("start pid " + System.Diagnostics.Process.GetCurrentProcess().Id + (cmd != "" ? " (" + cmd + ")" : ""));
            Application.Run(new TrayApp(cmd, arg));
            GC.KeepAlive(mutex);
        }

        // Records 3 s of a corner of the main screen with the built-in recorder, checks the video matches the
        // screen, makes a GIF, and draws the new windows and editor tools offscreen. Nothing shows on screen.
        // Pictures for the PDF manual. Everything is drawn on the made-up practice screen, never the real desktop or library.
        static void ManualShots(string dir)
        {
            Directory.CreateDirectory(dir);
            Action<Control, string> snap = (c, name) =>
            {
                using (var b = new Bitmap(c.Width, c.Height)) { c.DrawToBitmap(b, new Rectangle(0, 0, c.Width, c.Height)); b.Save(Path.Combine(dir, name + ".png"), ImageFormat.Png); }
            };
            Action<double> pump = secs => { var until = DateTime.Now.AddSeconds(secs); while (DateTime.Now < until) { Application.DoEvents(); Thread.Sleep(30); } };
            var pic = Practice.Picture();

            // a made-up desktop with the order screen as a window, for the capture screen
            var virt = new Rectangle(0, 0, 1600, 900);
            var win = new Rectangle(340, 150, pic.Width, pic.Height);
            using (var desk = new Bitmap(virt.Width, virt.Height, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(desk))
                {
                    using (var br = new LinearGradientBrush(virt, Color.FromArgb(28, 62, 110), Color.FromArgb(12, 24, 48), 60f)) g.FillRectangle(br, virt);
                    using (var tb = new SolidBrush(Color.FromArgb(230, 20, 22, 28))) g.FillRectangle(tb, 0, virt.Height - 48, virt.Width, 48);
                    g.DrawImage(pic, win);
                }
                var cur = new Point(win.X + 420, win.Y + 300);
                using (var ov = new Overlay(desk, virt, new List<Rectangle> { win }, false))
                {
                    ov.Crosshair = true;
                    foreach (var mode in new[] { "hover", "drag", "grid", "text", "video" })
                    {
                        ov.Grid = mode == "grid";
                        if (mode == "hover") ov.Simulate(cur, null);
                        else if (mode == "drag" || mode == "grid") ov.Simulate(new Point(win.X + 860, win.Y + 520), new Point(win.X + 420, win.Y + 60));
                        else if (mode == "text") { ov.TextMode = true; ov.Simulate(new Point(win.X + 830, win.Y + 410), new Point(win.X + 450, win.Y + 80)); }
                        else { ov.TextMode = false; ov.VideoMode = true; ov.Simulate(new Point(win.X + 860, win.Y + 520), new Point(win.X + 20, win.Y + 20)); }
                        using (var b = new Bitmap(desk.Width, desk.Height, PixelFormat.Format32bppPArgb))
                        {
                            using (var g = Graphics.FromImage(b)) ov.PaintScene(g, new Rectangle(0, 0, b.Width, b.Height));
                            b.Save(Path.Combine(dir, "capture-" + mode + ".png"), ImageFormat.Png);
                        }
                    }
                }
            }

            // the editor with a few marks
            var ed = new Editor((Bitmap)pic.Clone(), Path.Combine(dir, "order-48213.png"), Screen.PrimaryScreen.Bounds, "Copied to clipboard  ·  Saved order-48213.png") { NoSave = true };
            Settings.Current.EditorGrid = false;
            ed.HideRecentForTest();
            ed.Location = new Point(-30000, -30000); ed.Size = new Size(1240, 720); ed.Show(); pump(0.3);
            var red = Editor.Palette[0]; var blue = Editor.Palette[4];
            ed.AddShapeForTest(new Shape { Kind = Tool.Box, Color = red, Size = 1, A = new Point(54, 92), B = new Point(190, 156) });
            ed.AddShapeForTest(new Shape { Kind = Tool.Arrow, Color = red, Size = 1, A = new Point(560, 400), B = new Point(738, 476), C = new Point(690, 395), Bent = true });
            for (int i = 0; i < 3; i++) ed.AddShapeForTest(new Shape { Kind = Tool.Step, Color = blue, Size = 1, Num = i + 1, A = new Point(444, 186 + i * 50), B = new Point(444, 186 + i * 50) });
            var blur = new Shape { Kind = Tool.Blur, Size = 1, A = new Point(168, 226), B = new Point(336, 258) };
            Draw.MakeBlur(pic, blur); ed.AddShapeForTest(blur);
            ed.AddShapeForTest(new Shape { Kind = Tool.Highlight, Color = Editor.Palette[2], Size = 1, A = new Point(168, 324), B = new Point(304, 352) });
            ed.AddShapeForTest(new Shape { Kind = Tool.Text, Color = red, Size = 1, Text = "Call before 5pm", A = new Point(76, 418), B = new Point(76, 418) });
            pump(0.3);
            snap(ed, "editor");
            ed.NamesForTest(true); pump(0.2);
            using (var b = new Bitmap(ed.Width, ed.Height))
            {
                ed.DrawToBitmap(b, new Rectangle(0, 0, ed.Width, ed.Height));
                using (var top = b.Clone(new Rectangle(0, 0, b.Width, (int)(120 * App.Scale)), PixelFormat.Format32bppArgb)) top.Save(Path.Combine(dir, "toolbar-names.png"), ImageFormat.Png);
            }
            ed.NamesForTest(false);
            Settings.Current.EditorGrid = true; ed.Refresh(); pump(0.2); snap(ed, "editor-grid"); Settings.Current.EditorGrid = false;   // not saved: this run only
            var imenu = ed.ImageMenuForTest(); imenu.Show(new Point(40, 40)); pump(0.25);
            using (var b = new Bitmap(imenu.Width, imenu.Height)) { using (var g = Graphics.FromImage(b)) g.CopyFromScreen(imenu.Bounds.Location, Point.Empty, imenu.Size); b.Save(Path.Combine(dir, "image-menu.png"), ImageFormat.Png); }
            imenu.Close();
            var flat = ed.FlattenForTest();
            ed.Close();
            flat.Save(Path.Combine(dir, "marked.png"), ImageFormat.Png);

            // pin, effects, blur all text
            var pin = new PinForm((Bitmap)flat.Clone(), null, new Point(-30000, -30000)); pin.Show(); pump(0.2); snap(pin, "pin"); pin.Close();
            using (var small = new Bitmap(pic, pic.Width / 2, pic.Height / 2))
            {
                var fd = new Doc { Base = small };
                fd.Fx = Effects.None.With(f => { f.Border = 1; f.BorderColor = red; f.Shadow = true; f.Round = true; });
                using (var o = Draw.Flatten(fd)) o.Save(Path.Combine(dir, "fx-round-shadow.png"), ImageFormat.Png);
                fd.Fx = Effects.None.With(f => { f.Border = 2; f.Torn = true; f.Shadow = true; });
                using (var o = Draw.Flatten(fd)) o.Save(Path.Combine(dir, "fx-torn.png"), ImageFormat.Png);
            }
            {
                var plain = (Bitmap)pic.Clone();
                var boxes = System.Threading.Tasks.Task.Run(() => Ocr.LineBoxes(plain)).Result;
                var bd = new Doc { Base = plain };
                foreach (var lr in boxes)
                {
                    var r = Rectangle.Round(lr); r.Inflate(3, 3);
                    var s = new Shape { Kind = Tool.Blur, Size = 1, A = r.Location, B = new Point(r.Right, r.Bottom) };
                    Draw.MakeBlur(plain, s); bd.Shapes.Add(s);
                }
                using (var f = Draw.Flatten(bd)) f.Save(Path.Combine(dir, "blur-all-text.png"), ImageFormat.Png);
            }

            // practice, welcome, settings, shortcuts
            var ped = new Editor((Bitmap)pic.Clone(), Path.Combine(dir, "practice.png"), Screen.PrimaryScreen.Bounds, "Practice picture  ·  nothing here is saved") { NoSave = true };
            ped.AttachPractice(new PracticePanel()); ped.Location = new Point(-30000, -30000); ped.Show(); pump(0.3); snap(ped, "practice"); ped.Close();
            var w = WelcomeForm.ForTest(); w.Location = new Point(-30000, -30000); w.Show(); pump(0.2); snap(w, "welcome"); w.Close();
            var sf = new SettingsForm { IsStartup = () => true }; sf.StartPosition = FormStartPosition.Manual; sf.Location = new Point(-29000, -29000); sf.Show(); pump(0.2); snap(sf, "settings"); sf.Close();
            var keys = ShortcutsForm.ForTest(); keys.StartPosition = FormStartPosition.Manual; keys.Location = new Point(-29000, -29000); keys.Show(); pump(0.2); snap(keys, "shortcuts"); keys.Close();
            var rf = new ResizeForm(pic.Size) { StartPosition = FormStartPosition.Manual, Location = new Point(-30000, -30000) }; rf.Show(); pump(0.2); snap(rf, "resize"); rf.Close();

            // recording: the bar, the countdown, and the done window for a short made-up video
            var bar = new RecordBar(new Rectangle(0, 0, 1000, 600));
            bar.Show(); bar.Location = new Point(-30000, -30000); bar.Say("900 × 560  ·  choose, then Record", false); pump(0.1); snap(bar, "record-bar");
            bar.Recording(); bar.Say("●  00:07   Recording  ·  Ctrl+Shift+X or Stop to finish", false); pump(0.1); snap(bar, "record-bar-recording"); bar.Close();
            var cd = Countdown.Run(new Rectangle(-30000, -30000, 300, 300), 3, "Recording", null, null); pump(0.1); snap(cd, "countdown"); cd.Close();
            {
                string vids = Path.Combine(dir, "Videos"); Directory.CreateDirectory(vids);
                string mp4 = Path.Combine(vids, "order-walkthrough.mp4");
                try { StillVideo(flat, mp4, 2); } catch (Exception ex) { App.Log("manualshots video: " + ex.Message); }
                if (File.Exists(mp4))
                {
                    var done = new RecordDoneForm(mp4, new Rectangle(-30000, -30000, 800, 600)) { StartPosition = FormStartPosition.Manual };
                    done.Show(); done.Location = new Point(-30000, -30000); pump(2.5); snap(done, "record-done"); done.Close();
                }
            }
            File.WriteAllText(Path.Combine(dir, "manualshots.txt"), string.Join("\r\n", Directory.GetFiles(dir, "*.png").Select(Path.GetFileName)));
        }

        // Practice picture + checklist: pictures of the start and the finish, and which steps ticked.
        static void PracticeTest(string dir)
        {
            Directory.CreateDirectory(dir);
            var log = new StringBuilder();
            var ed = new Editor(Practice.Picture(), Path.Combine(dir, "practice.png"), Screen.PrimaryScreen.Bounds, "Practice picture  ·  nothing here is saved") { NoSave = true };
            var panel = new PracticePanel();
            ed.AttachPractice(panel);
            ed.Location = new Point(-30000, -30000); ed.Show(); Application.DoEvents();
            using (var b = new Bitmap(ed.Width, ed.Height)) { ed.DrawToBitmap(b, new Rectangle(0, 0, ed.Width, ed.Height)); b.Save(Path.Combine(dir, "practice-start.png"), ImageFormat.Png); }
            var red = Editor.Palette[0];
            ed.AddShapeForTest(new Shape { Kind = Tool.Arrow, Color = red, Size = 1, A = new Point(560, 420), B = new Point(760, 470) });
            log.AppendLine("after arrow: " + panel.DoneCount);
            ed.AddShapeForTest(new Shape { Kind = Tool.Box, Color = red, Size = 1, A = new Point(56, 96), B = new Point(170, 140) });
            for (int i = 1; i <= 3; i++) ed.AddShapeForTest(new Shape { Kind = Tool.Step, Color = Editor.Palette[4], Size = 1, Num = i, A = new Point(40 + i * 120, 300), B = new Point(40 + i * 120, 300) });
            ed.AddShapeForTest(new Shape { Kind = Tool.Text, Color = red, Size = 1, Text = "Call before 5pm", A = new Point(72, 395), B = new Point(72, 395) });
            ed.AddShapeForTest(new Shape { Kind = Tool.Blur, Color = red, Size = 1, A = new Point(170, 194), B = new Point(320, 222) });
            ed.AddShapeForTest(new Shape { Kind = Tool.Highlight, Color = Editor.Palette[2], Size = 1, A = new Point(170, 296), B = new Point(290, 318) });
            log.AppendLine("before bend: " + panel.DoneCount);
            ed.AddShapeForTest(new Shape { Kind = Tool.Arrow, Color = red, Size = 1, A = new Point(500, 400), B = new Point(760, 470), C = new Point(600, 380), Bent = true });
            ed.UndoForTest(); log.AppendLine("after undo: " + panel.DoneCount + ", all " + panel.AllDone);
            ed.RedoForTest(); Application.DoEvents();
            log.AppendLine("after redo: " + panel.DoneCount + ", all " + panel.AllDone);
            using (var b = new Bitmap(ed.Width, ed.Height)) { ed.DrawToBitmap(b, new Rectangle(0, 0, ed.Width, ed.Height)); b.Save(Path.Combine(dir, "practice-done.png"), ImageFormat.Png); }
            ed.Close();
            var w = WelcomeForm.ForTest(); w.Location = new Point(-30000, -30000); w.Show(); Application.DoEvents();
            using (var b = new Bitmap(w.Width, w.Height)) { w.DrawToBitmap(b, new Rectangle(0, 0, w.Width, w.Height)); b.Save(Path.Combine(dir, "welcome.png"), ImageFormat.Png); }
            w.Close();
            File.WriteAllText(Path.Combine(dir, "practicetest.txt"), log.ToString());
        }

        // A short MP4 of one still picture (for the guide pictures of the "recording saved" window).
        static void StillVideo(Bitmap pic, string path, int seconds)
        {
            int w = pic.Width & ~1, h = pic.Height & ~1;
            using (var b = new Bitmap(w, h, PixelFormat.Format32bppRgb))
            {
                using (var g = Graphics.FromImage(b)) g.DrawImage(pic, 0, 0, pic.Width, pic.Height);
                var m = Mp4Writer.Create(path, w, h, 15, 2000000, 0, 0);
                try { for (int i = 0; i < seconds * 15; i++) m.WriteFrame(b, i * 10000000L / 15); m.Finish(); }
                finally { m.Dispose(); }
            }
        }

        static void RecTest(string dir)
        {
            Directory.CreateDirectory(dir);
            var log = new StringBuilder();
            Action<string> L = s => { log.AppendLine(s); File.AppendAllText(Path.Combine(dir, "rectest-live.txt"), s + Environment.NewLine); };
            L("mics: " + string.Join(" | ", Rec.Mics()));
            {
                var prim = Screen.PrimaryScreen.Bounds;
                var area = new Rectangle(prim.X + 101, prim.Y + 81, 641 & ~1, 361 & ~1);
                string mp4 = Path.Combine(dir, "rec.mp4");
                var rec = new ScreenRecorder(area, 30, true, "", mp4, RecordSession.Bitrate(area, 30, false));
                var t0 = DateTime.Now;
                rec.Start();
                L("started in " + (DateTime.Now - t0).TotalMilliseconds.ToString("0") + " ms");
                Thread.Sleep(3000);
                Rectangle virt;
                using (var shot = App.GrabVirtual(out virt))
                {
                    var r = area; r.Offset(-virt.X, -virt.Y);
                    using (var c = shot.Clone(r, PixelFormat.Format32bppArgb)) c.Save(Path.Combine(dir, "ref.png"), ImageFormat.Png);
                }
                Thread.Sleep(300);
                t0 = DateTime.Now; rec.Stop();
                L("stopped in " + (DateTime.Now - t0).TotalMilliseconds.ToString("0") + " ms, frames " + rec.Frames + ", error " + (rec.Error ?? "none"));
                L("mp4: " + (File.Exists(mp4) ? new FileInfo(mp4).Length + " bytes" : "MISSING"));
                // compare a frame with the screen, lined up and shifted by 2 px (the lined-up one must be clearly smaller)
                Action<string, string> compare = (label, png) =>
                {
                    if (!File.Exists(png)) { L(label + ": no picture"); return; }
                    using (var a = new Bitmap(Path.Combine(dir, "ref.png"))) using (var b = new Bitmap(png))
                    {
                        if (a.Size != b.Size) { L(label + ": " + b.Width + "x" + b.Height + " vs screen " + a.Width + "x" + a.Height); return; }
                        Func<int, int, double> diff = (sx, sy) =>
                        {
                            double sum = 0; int n = 0;
                            for (int y = 4; y < a.Height - 4; y += 3)
                                for (int x = 4; x < a.Width - 4; x += 3)
                                {
                                    var ca = a.GetPixel(x, y); var cb = b.GetPixel(x + sx, y + sy);
                                    sum += Math.Abs(ca.R - cb.R) + Math.Abs(ca.G - cb.G) + Math.Abs(ca.B - cb.B); n++;
                                }
                            return sum / n / 3;
                        };
                        using (var flip = (Bitmap)b.Clone())
                        {
                            flip.RotateFlip(RotateFlipType.RotateNoneFlipY);
                            double up = 0; int m = 0;
                            for (int y = 4; y < a.Height - 4; y += 3) for (int x = 4; x < a.Width - 4; x += 3) { var ca = a.GetPixel(x, y); var cb = flip.GetPixel(x, y); up += Math.Abs(ca.R - cb.R) + Math.Abs(ca.G - cb.G) + Math.Abs(ca.B - cb.B); m++; }
                            L(label + ": mean diff lined up " + diff(0, 0).ToString("0.0") + ", shifted 2 px " + diff(2, 0).ToString("0.0") + ", upside down " + (up / m / 3).ToString("0.0"));
                        }
                    }
                };
                string last = Path.Combine(dir, "last.png");
                int count = 0; long lastT = 0;
                VideoFrames.Read(mp4, (fr, ts) => { count++; lastT = ts; fr.Save(last, ImageFormat.Png); return true; });
                L("read back " + count + " frames, last at " + (lastT / 10000) + " ms");
                compare("last frame (Windows decoder)", last);
                // an independent check with ffmpeg, only if this PC happens to have it (Pixquill itself never uses it)
                string ff = "";
                foreach (var pd in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
                    try { if (ff == "" && pd.Trim().Length > 0 && File.Exists(Path.Combine(pd.Trim(), "ffmpeg.exe"))) ff = Path.Combine(pd.Trim(), "ffmpeg.exe"); } catch { }
                Func<string, string> runFf = a2 =>
                {
                    try
                    {
                        var si = new ProcessStartInfo(ff, a2) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
                        using (var p = Process.Start(si)) { var e = p.StandardError.ReadToEndAsync(); p.StandardOutput.ReadToEnd(); p.WaitForExit(20000); return e.Result; }
                    }
                    catch (Exception ex) { return "ERROR " + ex.Message; }
                };
                if (File.Exists(ff))
                {
                    foreach (var line in runFf("-hide_banner -i \"" + mp4 + "\"").Split('\n')) if (line.Contains("Duration") || line.Contains("Stream")) L("  ffmpeg says: " + line.Trim());
                    string lastFf = Path.Combine(dir, "last-ffmpeg.png");
                    runFf("-hide_banner -loglevel error -y -sseof -0.4 -i \"" + mp4 + "\" -update 1 -frames:v 1 \"" + lastFf + "\"");
                    compare("last frame (ffmpeg)", lastFf);
                }
                else L("ffmpeg not on this PC: skipped the independent check");

                string gifErr; string gif = Path.Combine(dir, "rec.gif");
                t0 = DateTime.Now;
                bool ok = Rec.MakeGif(mp4, gif, out gifErr);
                L("gif: " + ok + " " + (ok ? new FileInfo(gif).Length + " bytes in " + (DateTime.Now - t0).TotalSeconds.ToString("0.0") + " s" : gifErr));
                if (ok)
                    using (var g = new Bitmap(gif))
                    {
                        var dim = new System.Drawing.Imaging.FrameDimension(g.FrameDimensionsList[0]);
                        int nf = g.GetFrameCount(dim);
                        var delays = g.GetPropertyItem(0x5100).Value; int totalCs = 0;
                        for (int i = 0; i < nf; i++) totalCs += BitConverter.ToInt32(delays, i * 4);
                        g.SelectActiveFrame(dim, nf - 1);
                        using (var lastG = new Bitmap(g)) lastG.Save(Path.Combine(dir, "gif-last.png"), ImageFormat.Png);
                        L("gif frames " + nf + ", plays " + (totalCs / 100.0).ToString("0.00") + " s");
                        compare("gif last frame", Path.Combine(dir, "gif-last.png"));
                    }
                using (var th = Rec.Thumb(mp4)) { L("thumb: " + (th == null ? "none" : th.Width + "x" + th.Height)); if (th != null) th.Save(Path.Combine(dir, "thumb.png"), ImageFormat.Png); }

                // the microphone: 2 s with the chosen (or first) microphone, then only the file details are kept
                var mics = Rec.Mics();
                string mic = !string.IsNullOrEmpty(Settings.Current.RecordMic) && mics.Contains(Settings.Current.RecordMic) ? Settings.Current.RecordMic : mics.Count > 0 ? mics[0] : null;
                if (mic != null)
                {
                    string m4 = Path.Combine(dir, "rec-mic.mp4");
                    var rm = new ScreenRecorder(new Rectangle(area.X, area.Y, 320, 240), 30, false, mic, m4, 2000000);
                    rm.Start(); Thread.Sleep(2000); rm.Stop();
                    L("mic \"" + mic + "\": " + (rm.AudioNote ?? "sound on") + ", error " + (rm.Error ?? "none") + ", " + (File.Exists(m4) ? new FileInfo(m4).Length + " bytes" : "MISSING"));
                    if (File.Exists(ff)) foreach (var line in runFf("-hide_banner -i \"" + m4 + "\"").Split('\n')) if (line.Contains("Duration") || line.Contains("Stream")) L("  ffmpeg says: " + line.Trim());
                    try { File.Delete(m4); } catch { }   // don't keep a recording of the room
                }
                else L("no microphone to test");

                var done = new RecordDoneForm(mp4, new Rectangle(-30000, -30000, 800, 600)) { StartPosition = FormStartPosition.Manual };
                done.Show(); done.Location = new Point(-30000, -30000);
                var until = DateTime.Now.AddSeconds(3);
                while (DateTime.Now < until) { Application.DoEvents(); Thread.Sleep(30); }
                using (var b = new Bitmap(done.Width, done.Height)) { done.DrawToBitmap(b, new Rectangle(0, 0, done.Width, done.Height)); b.Save(Path.Combine(dir, "done.png"), ImageFormat.Png); }
                done.Close();
            }
            var bar = new RecordBar(new Rectangle(0, 0, 1000, 600));
            bar.Show(); bar.Location = new Point(-30000, -30000); bar.Say("1280 × 720  ·  choose, then Record", false); Application.DoEvents();
            using (var b = new Bitmap(bar.Width, bar.Height)) { bar.DrawToBitmap(b, new Rectangle(0, 0, bar.Width, bar.Height)); b.Save(Path.Combine(dir, "bar-setup.png"), ImageFormat.Png); }
            bar.Recording(); bar.Say("●  00:07   Recording  ·  Ctrl+Shift+X or Stop to finish", false); Application.DoEvents();
            using (var b = new Bitmap(bar.Width, bar.Height)) { bar.DrawToBitmap(b, new Rectangle(0, 0, bar.Width, bar.Height)); b.Save(Path.Combine(dir, "bar-recording.png"), ImageFormat.Png); }
            bar.Close();
            var cd = Countdown.Run(new Rectangle(-30000, -30000, 300, 300), 30, "Capture", null, null);
            Application.DoEvents();
            using (var b = new Bitmap(cd.Width, cd.Height)) { cd.DrawToBitmap(b, new Rectangle(0, 0, cd.Width, cd.Height)); b.Save(Path.Combine(dir, "countdown.png"), ImageFormat.Png); }
            cd.Close();
            var rf = new ResizeForm(new Size(1100, 650)) { StartPosition = FormStartPosition.Manual, Location = new Point(-30000, -30000) };
            rf.Show(); Application.DoEvents();
            using (var b = new Bitmap(rf.Width, rf.Height)) { rf.DrawToBitmap(b, new Rectangle(0, 0, rf.Width, rf.Height)); b.Save(Path.Combine(dir, "resize.png"), ImageFormat.Png); }
            rf.Close();

            // editor: pen, curved arrows, eraser, rotate, resize
            Bitmap pic = new Bitmap(900, 560, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(pic)) { g.Clear(Color.FromArgb(245, 245, 248)); using (var f = new Font("Segoe UI", 28f)) g.DrawString("Pixquill new tools test", f, Brushes.DimGray, 40, 240); }
            var ed = new Editor(pic, Path.Combine(dir, "tools-test.png"), Screen.PrimaryScreen.Bounds, "rectest") { NoSave = true };
            ed.Location = new Point(-30000, -30000); ed.Show(); Application.DoEvents();
            ed.AddNewToolShapesForTest(); Application.DoEvents();
            using (var b = new Bitmap(ed.Width, ed.Height)) { ed.DrawToBitmap(b, new Rectangle(0, 0, ed.Width, ed.Height)); b.Save(Path.Combine(dir, "editor-tools.png"), ImageFormat.Png); }
            using (var f = ed.FlattenForTest()) f.Save(Path.Combine(dir, "tools-flat.png"), ImageFormat.Png);
            var imenu = ed.ImageMenuForTest(); imenu.Show(new Point(40, 40)); Application.DoEvents(); System.Threading.Thread.Sleep(200); Application.DoEvents();
            using (var b = new Bitmap(imenu.Width, imenu.Height)) { using (var g = Graphics.FromImage(b)) g.CopyFromScreen(imenu.Bounds.Location, Point.Empty, imenu.Size); b.Save(Path.Combine(dir, "image-menu.png"), ImageFormat.Png); }
            imenu.Close();
            int before = ed.ShapeCountForTest;
            L("hit on the pen stroke: " + ed.HitForTest(new Point(90 + 30 * 5, 112 + (int)(Math.Sin(5.0) * 30))) + ", hit on empty space: " + ed.HitForTest(new Point(880, 540)));
            ed.EraseForTest(new Point(90 + 30 * 5, 112 + (int)(Math.Sin(5.0) * 30)));
            L("eraser on the pen stroke: shapes " + before + " -> " + ed.ShapeCountForTest);
            ed.UndoForTest(); L("undo erase: " + ed.ShapeCountForTest);
            ed.RotateForTest(); L("rotate right: " + ed.SizeForTest + ", shapes " + ed.ShapeCountForTest);
            using (var f = ed.FlattenForTest()) f.Save(Path.Combine(dir, "tools-rotated.png"), ImageFormat.Png);
            ed.ResizeForTest(new Size(280, 450), false); L("resize: " + ed.SizeForTest);
            ed.ResizeForTest(new Size(400, 500), true); L("canvas: " + ed.SizeForTest);
            using (var f = ed.FlattenForTest()) f.Save(Path.Combine(dir, "tools-canvas.png"), ImageFormat.Png);
            ed.UndoForTest(); ed.UndoForTest(); ed.UndoForTest(); L("three undos: " + ed.SizeForTest + ", shapes " + ed.ShapeCountForTest);
            ed.Close();
            File.WriteAllText(Path.Combine(dir, "rectest.txt"), log.ToString());
        }

        // Fake page scrolled behind a sticky header/footer; checks the joined picture is exact.
        static void StitchTest(string dir)
        {
            Directory.CreateDirectory(dir);
            var log = new StringBuilder();
            var rnd = new Random(7);
            int W = 500, pageH = 4200, view = 600;
            foreach (int header in new[] { 0, 60 })
            {
                int footer = header == 0 ? 0 : 40;
                var page = new int[W * pageH];
                for (int y = 0; y < pageH; y++)
                {
                    bool blank = (y / 18) % 3 == 2 || (y > 1500 && y < 1700);   // gaps and one big empty stretch
                    for (int x = 0; x < W; x++)
                        page[y * W + x] = blank ? unchecked((int)0xFFFFFFFF) : (x < 30 || x > W - 30) ? unchecked((int)0xFFFFFFFF) : unchecked((int)0xFF000000) | rnd.Next(0x1000000);
                }
                Func<int, int[]> frame = s =>
                {
                    int H = header + view + footer;
                    var f = new int[W * H];
                    for (int y = 0; y < H; y++)
                        for (int x = 0; x < W; x++)
                            f[y * W + x] = y < header ? unchecked((int)0xFF203040) : y >= header + view ? unchecked((int)0xFF405060) : page[(s + y - header) * W + x];
                    return f;
                };
                var st = new Stitcher(W, header + view + footer);
                int pos = 0, maxPos = pageH - view;
                st.First(frame(0));
                // by hand: down, back up, a jump too far (must report Lost and recover), then on to the end
                int[] script = { 240, 600, 480, 300, 700, 2400, 1050 };
                int[] steps = { 240, 360, 120, 500, 333, 410, 77, 450 };
                int k = 0, si = 0; string outcome = "";
                while (true)
                {
                    int next = si < script.Length ? script[si++] : Math.Min(maxPos, pos + steps[k++ % steps.Length]);
                    var r = st.Add(frame(next));
                    if (next == 2400) { if (r != Stitcher.Step.Lost) { outcome = "jump not caught"; break; } continue; }
                    if (r == Stitcher.Step.Same) { outcome = "end"; break; }
                    if (r == Stitcher.Step.Lost) { outcome = "LOST at " + next; break; }
                    if (st.LastShift != next - pos) { outcome = "WRONG shift " + st.LastShift + " expected " + (next - pos); break; }
                    pos = next;
                }
                using (var b = st.Result())
                {
                    int expH = header + pageH + footer;
                    var px = Stitcher.Pixels(b);
                    int bad = 0;
                    if (b.Height == expH)
                        for (int y = 0; y < expH; y++)
                            for (int x = 0; x < W; x++)
                            {
                                int want = y < header ? unchecked((int)0xFF203040) : y >= header + pageH ? unchecked((int)0xFF405060) : page[(y - header) * W + x];
                                if (px[y * W + x] != want) bad++;
                            }
                    log.AppendLine("header " + header + ": " + outcome + ", height " + b.Height + " (expected " + expH + "), wrong pixels " + (b.Height == expH ? bad.ToString() : "n/a"));
                    if (header > 0) b.Save(Path.Combine(dir, "stitch.png"), ImageFormat.Png);
                }
            }
            File.WriteAllText(Path.Combine(dir, "stitch.txt"), log.ToString());
        }

        static void SelfTest(string dir)
        {
            Directory.CreateDirectory(dir);
            Rectangle virt;
            using (Bitmap shot = App.GrabVirtual(out virt))
            {
                var wins = App.VisibleWindows(virt);
                File.WriteAllText(Path.Combine(dir, "windows.txt"), "virtual " + virt + "\r\n" + string.Join("\r\n", wins.Select(w => w.ToString())));
                var prim = Screen.PrimaryScreen.Bounds;
                var cur = new Point(prim.X - virt.X + prim.Width / 2, prim.Y - virt.Y + prim.Height / 2);
                using (var ov = new Overlay(shot, virt, wins, false))
                {
                    foreach (var mode in new[] { "hover", "drag", "text" })
                    {
                        if (mode == "text") { ov.TextMode = true; ov.Simulate(cur, null); }
                        else if (mode == "hover") ov.Simulate(cur, null);
                        else ov.Simulate(new Point(cur.X + 300, cur.Y + 200), new Point(cur.X - 400, cur.Y - 250));
                        using (var b = new Bitmap(shot.Width, shot.Height, PixelFormat.Format32bppPArgb))
                        {
                            using (var g = Graphics.FromImage(b)) ov.PaintScene(g, new Rectangle(0, 0, b.Width, b.Height));
                            var mon = new Rectangle(prim.X - virt.X, prim.Y - virt.Y, prim.Width, prim.Height);
                            using (var crop = b.Clone(mon, PixelFormat.Format32bppArgb))
                            using (var half = new Bitmap(crop, crop.Width / 2, crop.Height / 2)) half.Save(Path.Combine(dir, "overlay-" + mode + ".png"), ImageFormat.Png);
                        }
                    }
                }
                var cut = shot.Clone(new Rectangle(prim.X - virt.X + 200, prim.Y - virt.Y + 150, 1100, 650), PixelFormat.Format32bppArgb);
                var ed = new Editor(cut, Path.Combine(dir, "editor-test.png"), prim, "Copied to clipboard  \u00b7  Saved D:\\Screenshots\\example.png");
                ed.NoSave = true;
                ed.Location = new Point(-30000, -30000);
                ed.Show();
                Application.DoEvents();
                ed.AddTestShapes();
                var wait = DateTime.Now.AddSeconds(4);   // let the Recent thumbnails load
                while (DateTime.Now < wait) { Application.DoEvents(); Thread.Sleep(30); }
                using (var b = new Bitmap(ed.Width, ed.Height)) { ed.DrawToBitmap(b, new Rectangle(0, 0, ed.Width, ed.Height)); b.Save(Path.Combine(dir, "editor-window.png"), ImageFormat.Png); }
                var firstRecent = Library.Files().FirstOrDefault();
                if (firstRecent != null)
                {
                    var ed2 = new Editor((Bitmap)cut.Clone(), Path.Combine(dir, "editor-test2.png"), prim, "switch test") { NoSave = true, Location = new Point(-30000, -30000) };
                    ed2.Show(); Application.DoEvents();
                    ed2.SwitchForTest(firstRecent.FullName);
                    wait = DateTime.Now.AddSeconds(1);
                    while (DateTime.Now < wait) { Application.DoEvents(); Thread.Sleep(30); }
                    using (var b = new Bitmap(ed2.Width, ed2.Height)) { ed2.DrawToBitmap(b, new Rectangle(0, 0, ed2.Width, ed2.Height)); b.Save(Path.Combine(dir, "editor-switched.png"), ImageFormat.Png); }
                    // pick two, step to the next older capture, then search
                    ed2.RecentPickForTest(2);
                    ed2.StepForTest(1);
                    wait = DateTime.Now.AddSeconds(1);
                    while (DateTime.Now < wait) { Application.DoEvents(); Thread.Sleep(30); }
                    using (var b = new Bitmap(ed2.Width, ed2.Height)) { ed2.DrawToBitmap(b, new Rectangle(0, 0, ed2.Width, ed2.Height)); b.Save(Path.Combine(dir, "editor-picked-step.png"), ImageFormat.Png); }
                    ed2.ZoomForTest(2f);
                    Application.DoEvents();
                    using (var b = new Bitmap(ed2.Width, ed2.Height)) { ed2.DrawToBitmap(b, new Rectangle(0, 0, ed2.Width, ed2.Height)); b.Save(Path.Combine(dir, "editor-zoom200.png"), ImageFormat.Png); }
                    ed2.ZoomForTest(0);
                    ed2.NamesForTest(true);
                    Application.DoEvents();
                    using (var b = new Bitmap(ed2.Width, ed2.Height)) { ed2.DrawToBitmap(b, new Rectangle(0, 0, ed2.Width, ed2.Height)); b.Save(Path.Combine(dir, "editor-names.png"), ImageFormat.Png); }
                    ed2.NamesForTest(false);
                    Application.DoEvents();
                    ed2.RecentSearchForTest("the");
                    wait = DateTime.Now.AddSeconds(2);
                    while (DateTime.Now < wait) { Application.DoEvents(); Thread.Sleep(30); }
                    using (var b = new Bitmap(ed2.Width, ed2.Height)) { ed2.DrawToBitmap(b, new Rectangle(0, 0, ed2.Width, ed2.Height)); b.Save(Path.Combine(dir, "editor-search.png"), ImageFormat.Png); }
                    ed2.Close();
                }
                var flat = ed.FlattenForTest();
                flat.Save(Path.Combine(dir, "editor-flat.png"), ImageFormat.Png);
                ed.Close();
                var pin = new PinForm((Bitmap)flat.Clone(), null, new Point(-30000, -30000));
                pin.Show(); Application.DoEvents();
                using (var b = new Bitmap(pin.Width, pin.Height)) { pin.DrawToBitmap(b, new Rectangle(0, 0, pin.Width, pin.Height)); b.Save(Path.Combine(dir, "pin.png"), ImageFormat.Png); }
                File.WriteAllText(Path.Combine(dir, "pin.txt"), "pin bounds " + pin.Bounds + " pins open " + PinForm.All.Count);
                pin.Close();

                // blur-all-text on the same picture
                var plain = (Bitmap)cut.Clone();
                var boxes = System.Threading.Tasks.Task.Run(() => Ocr.LineBoxes(plain)).Result;
                var bd = new Doc { Base = plain };
                foreach (var lr in boxes)
                {
                    var r = Rectangle.Round(lr); r.Inflate(3, 3);
                    var s = new Shape { Kind = Tool.Blur, Size = 1, A = r.Location, B = new Point(r.Right, r.Bottom) };
                    Draw.MakeBlur(plain, s); bd.Shapes.Add(s);
                }
                using (var f = Draw.Flatten(bd)) f.Save(Path.Combine(dir, "blurtext.png"), ImageFormat.Png);
                File.AppendAllText(Path.Combine(dir, "pin.txt"), "\r\ntext lines blurred: " + boxes.Count);

                // library window
                var lib = LibraryForm.ForTest();
                lib.Location = new Point(-29000, -29000);
                lib.Show();
                var until = DateTime.Now.AddSeconds(4);
                while (DateTime.Now < until) { Application.DoEvents(); Thread.Sleep(30); }
                using (var b = new Bitmap(lib.Width, lib.Height)) { lib.DrawToBitmap(b, new Rectangle(0, 0, lib.Width, lib.Height)); b.Save(Path.Combine(dir, "library.png"), ImageFormat.Png); }
                lib.SearchForTest("zzqqxx nothing");
                Application.DoEvents();
                using (var b = new Bitmap(lib.Width, lib.Height)) { lib.DrawToBitmap(b, new Rectangle(0, 0, lib.Width, lib.Height)); b.Save(Path.Combine(dir, "library-empty.png"), ImageFormat.Png); }
                lib.Close();

                // delete + Undo on a throwaway file
                {
                    string tf = Path.Combine(dir, "trash-test.png");
                    using (var tb = new Bitmap(20, 20)) tb.Save(tf, ImageFormat.Png);
                    int tid = Trash.Delete(new[] { tf });
                    bool gone = !File.Exists(tf);
                    int back = Trash.Undo(tid);
                    File.AppendAllText(Path.Combine(dir, "pin.txt"), "\r\ntrash: deleted " + gone + ", undo brought back " + back + ", file there " + File.Exists(tf));
                    File.Delete(tf);
                }

                // titles, combine, effects, private-detail finder
                {
                    var log = new StringBuilder("\r\n--- titles");
                    var recentFiles = Library.Files().Take(10).ToList();
                    foreach (var f in recentFiles) log.Append("\r\n  " + f.Name + "  ->  " + (Library.TitleFor(f.FullName) ?? "(none)"));
                    if (recentFiles.Count >= 2)
                    {
                        var two = recentFiles.Take(3).Select(f => f.FullName).ToList();
                        using (var c = App.Combine(two, true)) { c.Save(Path.Combine(dir, "combine-across.png"), ImageFormat.Png); log.Append("\r\ncombine across " + c.Width + "x" + c.Height); }
                        using (var c = App.Combine(two, false)) { c.Save(Path.Combine(dir, "combine-down.png"), ImageFormat.Png); log.Append("\r\ncombine down " + c.Width + "x" + c.Height); }
                    }
                    using (var small = new Bitmap(cut, cut.Width / 2, cut.Height / 2))
                    {
                        var fd = new Doc { Base = small };
                        fd.Fx = Effects.None.With(f => { f.Border = 1; f.BorderColor = Color.FromArgb(229, 57, 53); f.Shadow = true; f.Round = true; });
                        using (var o = Draw.Flatten(fd)) o.Save(Path.Combine(dir, "fx-round-shadow.png"), ImageFormat.Png);
                        fd.Fx = Effects.None.With(f => { f.Border = 2; f.Torn = true; f.Shadow = true; });
                        using (var o = Draw.Flatten(fd)) o.Save(Path.Combine(dir, "fx-torn.png"), ImageFormat.Png);
                        fd.Fx = Effects.None.With(f => f.MaxWidth = 300);
                        using (var o = Draw.Flatten(fd)) File.AppendAllText(Path.Combine(dir, "pin.txt"), "\r\nshrink to 300: " + small.Width + " -> " + o.Width + "x" + o.Height);
                        fd.Fx = Effects.None.With(f => f.MaxWidth = -50);
                        using (var o = Draw.Flatten(fd)) File.AppendAllText(Path.Combine(dir, "pin.txt"), "\r\nhalf size: " + small.Width + " -> " + o.Width + "x" + o.Height);
                        fd.Fx = Effects.None.With(f => f.MaxWidth = 5000);
                        using (var o = Draw.Flatten(fd)) File.AppendAllText(Path.Combine(dir, "pin.txt"), "\r\nmax 5000 (no change): " + small.Width + " -> " + o.Width + "x" + o.Height);
                    }
                    log.Append("\r\n--- private finder (expected count in brackets)");
                    foreach (var kv in new[] {
                        new KeyValuePair<string, int>("DOB: 03/14/1985 Sex: F", 1),
                        new KeyValuePair<string, int>("Call (555) 123-4567 or email jane.doe@example.com", 2),
                        new KeyValuePair<string, int>("MRN 00123456 Room 4B", 1),
                        new KeyValuePair<string, int>("SSN 123-45-6789", 1),
                        new KeyValuePair<string, int>("Born Jan 5, 1980 in Ohio", 1),
                        new KeyValuePair<string, int>("You're doing that too fast", 0),
                        new KeyValuePair<string, int>("Gold 13 60 Silver 99", 0) })
                        log.Append("\r\n  [" + kv.Value + "] " + Privacy.CountIn(kv.Key) + "  " + kv.Key);
                    File.AppendAllText(Path.Combine(dir, "pin.txt"), log.ToString());
                }

                // F1 sheet
                var keysForm = ShortcutsForm.ForTest();
                keysForm.Location = new Point(-26000, -26000); keysForm.Show(); Application.DoEvents();
                using (var b = new Bitmap(keysForm.Width, keysForm.Height)) { keysForm.DrawToBitmap(b, new Rectangle(0, 0, keysForm.Width, keysForm.Height)); b.Save(Path.Combine(dir, "shortcuts.png"), ImageFormat.Png); }
                keysForm.Close();

                // welcome window, flash frames
                var wf = WelcomeForm.ForTest();
                wf.StartPosition = FormStartPosition.Manual; wf.Location = new Point(-28000, -28000);
                wf.Show(); Application.DoEvents();
                using (var b = new Bitmap(wf.Width, wf.Height)) { wf.DrawToBitmap(b, new Rectangle(0, 0, wf.Width, wf.Height)); b.Save(Path.Combine(dir, "welcome.png"), ImageFormat.Png); }
                wf.Close();
                var fa = App.Art("flash");
                if (fa != null)
                    using (var strip = new Bitmap(170 * 5, 170))
                    {
                        using (var g = Graphics.FromImage(strip))
                        {
                            g.Clear(Color.FromArgb(60, 60, 66));
                            for (int i = 0; i < 5; i++) using (var fr = FlashForm.Render(fa, 170, i / 4.0 * 0.6)) g.DrawImage(fr, i * 170, 0);
                        }
                        strip.Save(Path.Combine(dir, "flash.png"), ImageFormat.Png);
                    }

                // settings window
                var sf = new SettingsForm { IsStartup = () => true };
                sf.StartPosition = FormStartPosition.Manual; sf.Location = new Point(-29000, -29000);
                sf.Show(); Application.DoEvents();
                using (var b = new Bitmap(sf.Width, sf.Height)) { sf.DrawToBitmap(b, new Rectangle(0, 0, sf.Width, sf.Height)); b.Save(Path.Combine(dir, "settings.png"), ImageFormat.Png); }
                sf.Close();
                uint hm, hk;
                File.AppendAllText(Path.Combine(dir, "pin.txt"), "\r\nhotkey parse Ctrl+Shift+X: " + Settings.ParseHotkey("Ctrl+Shift+X", out hm, out hk) + " mods=" + hm + " vk=" + hk +
                    "; Alt+F9: " + Settings.ParseHotkey("Alt+F9", out hm, out hk) + "; just X: " + Settings.ParseHotkey("X", out hm, out hk) +
                    "\r\nsettings: folder=" + Settings.Current.SaveFolder + " format=" + Settings.Current.Format);

                // scrolling bar + preview, drawn offscreen
                var area = new Rectangle(-29000, -29000, 900, 700);
                var bar = new ScrollBarWindow(area, true);
                bar.Show(); bar.Say("Got 3,412 px – keep scrolling, or click Done.", false); Application.DoEvents();
                using (var b = new Bitmap(bar.Width, bar.Height)) { bar.DrawToBitmap(b, new Rectangle(0, 0, bar.Width, bar.Height)); b.Save(Path.Combine(dir, "scroll-bar.png"), ImageFormat.Png); }
                bar.Close();
                var st = new Stitcher(flat.Width, flat.Height);
                st.First(Stitcher.Pixels(flat));
                var pv = new ScrollPreview { Bounds = new Rectangle(-29000, -29000, 190, 700) };
                pv.Show(); pv.Set(st.Preview(178, 672)); Application.DoEvents();
                using (var b = new Bitmap(pv.Width, pv.Height)) { pv.DrawToBitmap(b, new Rectangle(0, 0, pv.Width, pv.Height)); b.Save(Path.Combine(dir, "scroll-preview.png"), ImageFormat.Png); }
                pv.Close();
            }
        }
    }
}