# Cuts the Gemini art in Art\originals into the pictures Pixquill embeds (Art\app\*.png) and rebuilds Pixquill.ico.
# Run it again after replacing an original, then run Build.ps1.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$src = Join-Path $root 'Art\originals'
$out = Join-Path $root 'Art\app'
New-Item -ItemType Directory -Force $out | Out-Null
Add-Type -AssemblyName System.Drawing

Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
public static class PqArt
{
    static int[] Px(Bitmap b) {
        var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var a = new int[b.Width * b.Height];
        System.Runtime.InteropServices.Marshal.Copy(d.Scan0, a, 0, a.Length);
        b.UnlockBits(d); return a;
    }
    static Bitmap FromPx(int[] a, int w, int h) {
        var b = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        System.Runtime.InteropServices.Marshal.Copy(a, 0, d.Scan0, a.Length);
        b.UnlockBits(d); return b;
    }
    // Turn art drawn on a flat dark background into a transparent picture ("un-blend" from the background colour).
    public static Bitmap Unblend(Bitmap b, Color bg) {
        var p = Px(b); var o = new int[p.Length];
        int[] bc = { bg.R, bg.G, bg.B };
        for (int i = 0; i < p.Length; i++) {
            int[] c = { (p[i] >> 16) & 255, (p[i] >> 8) & 255, p[i] & 255 };
            double a = 0;
            for (int k = 0; k < 3; k++) {
                double d = c[k] - bc[k];
                double r = d >= 0 ? d / Math.Max(1, 255 - bc[k]) : -d / Math.Max(1, bc[k]);
                if (r > a) a = r;
            }
            // ignore faint noise and soft background shading
            a = (a - 0.06) / 0.94; if (a <= 0) { o[i] = 0; continue; } if (a > 1) a = 1;
            int[] f = new int[3];
            for (int k = 0; k < 3; k++) f[k] = (int)Math.Max(0, Math.Min(255, Math.Round(bc[k] + (c[k] - bc[k]) / a)));
            o[i] = ((int)Math.Round(a * 255) << 24) | (f[0] << 16) | (f[1] << 8) | f[2];
        }
        return FromPx(o, b.Width, b.Height);
    }
    // Bounding box of pixels whose alpha is above min.
    public static Rectangle Bounds(Bitmap b, int min) {
        var p = Px(b); int x0 = b.Width, y0 = b.Height, x1 = -1, y1 = -1;
        for (int y = 0; y < b.Height; y++) for (int x = 0; x < b.Width; x++)
            if (((p[y * b.Width + x] >> 24) & 255) > min) { if (x < x0) x0 = x; if (y < y0) y0 = y; if (x > x1) x1 = x; if (y > y1) y1 = y; }
        return x1 < 0 ? Rectangle.Empty : Rectangle.FromLTRB(x0, y0, x1 + 1, y1 + 1);
    }
    // Square crop around r (padded), scaled to size x size, centred, transparent around.
    public static Bitmap Square(Bitmap b, Rectangle r, double pad, int size) {
        int side = (int)Math.Ceiling(Math.Max(r.Width, r.Height) * (1 + 2 * pad));
        var c = new Bitmap(side, side, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(c)) {
            g.Clear(Color.Transparent);
            g.DrawImage(b, new Rectangle((side - r.Width) / 2, (side - r.Height) / 2, r.Width, r.Height), r, GraphicsUnit.Pixel);
        }
        var o = Resize(c, size, size); c.Dispose(); return o;
    }
    public static Bitmap Resize(Image b, int w, int h) {
        // shrink in halves first so thin lines stay smooth
        Image cur = b; bool own = false;
        while (cur.Width / 2 >= w && cur.Height / 2 >= h) {
            var half = Draw(cur, cur.Width / 2, cur.Height / 2);
            if (own) cur.Dispose(); cur = half; own = true;
        }
        var o = Draw(cur, w, h); if (own) cur.Dispose(); return o;
    }
    static Bitmap Draw(Image b, int w, int h) {
        var o = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(o)) {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.CompositingMode = CompositingMode.SourceCopy;
            using (var ia = new ImageAttributes()) { ia.SetWrapMode(WrapMode.TileFlipXY); g.DrawImage(b, new Rectangle(0, 0, w, h), 0, 0, b.Width, b.Height, GraphicsUnit.Pixel, ia); }
        }
        return o;
    }
    // Cut a grid sheet (cols x rows) of icons on a dark background into named transparent icons.
    public static void Sheet(string file, int cols, int rows, string[] names, string outDir, int size) {
        using (var b = (Bitmap)Image.FromFile(file)) {
            Color bg = b.GetPixel(4, 4);
            using (var t = Unblend(b, bg)) {
                double cw = (double)b.Width / cols, ch = (double)b.Height / rows;
                for (int i = 0; i < names.Length; i++) {
                    var cell = Rectangle.Round(new RectangleF((float)((i % cols) * cw), (float)((i / cols) * ch), (float)cw, (float)ch));
                    using (var part = t.Clone(cell, PixelFormat.Format32bppArgb)) {
                        var r = Bounds(part, 60);
                        if (r.IsEmpty) throw new Exception("empty cell " + names[i]);
                        using (var s = Square(part, r, 0.06, size)) s.Save(Path.Combine(outDir, names[i] + ".png"), ImageFormat.Png);
                    }
                }
            }
        }
    }
    public static void SaveIco(List<Bitmap> imgs, string path) {
        using (var fs = new FileStream(path, FileMode.Create))
        using (var w = new BinaryWriter(fs)) {
            var pngs = new List<byte[]>();
            foreach (var b in imgs) using (var ms = new MemoryStream()) { b.Save(ms, ImageFormat.Png); pngs.Add(ms.ToArray()); }
            w.Write((short)0); w.Write((short)1); w.Write((short)imgs.Count);
            int off = 6 + 16 * imgs.Count;
            for (int i = 0; i < imgs.Count; i++) {
                w.Write((byte)(imgs[i].Width >= 256 ? 0 : imgs[i].Width)); w.Write((byte)(imgs[i].Height >= 256 ? 0 : imgs[i].Height));
                w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
                w.Write(pngs[i].Length); w.Write(off); off += pngs[i].Length;
            }
            foreach (var p in pngs) w.Write(p);
        }
    }
}
'@

function Open-Png($name) { [System.Drawing.Bitmap][System.Drawing.Image]::FromFile((Join-Path $src $name)) }

# toolbar icons (6 x 4) and menu icons (5 x 2), kept at 64 px; the app shrinks them to the screen's size
$tools = 'select','arrow','box','oval','star','line','fill','callout','text','step','highlight','magnifier',
         'spotlight','blur','blurtext','crop','undo','redo','askai','copytext','copy','pin','more','done'
[PqArt]::Sheet((Join-Path $src 'pixquill-tools.png'), 6, 4, [string[]]($tools | % { "tool-$_" }), $out, 64)
$menu = 'capture','capturetext','library','settings','folder','pinpicture','saveas','showfolder','recycle','quit'
[PqArt]::Sheet((Join-Path $src 'pixquill-menu.png'), 5, 2, [string[]]($menu | % { "menu-$_" }), $out, 64)

# second icon sheet (4 x 2), only once Gemini has made it
$more = Join-Path $src 'pixquill-icons2.png'
if (Test-Path $more) {
    $names = 'scroll','timer','closepins','edit','seethrough','actualsize','spotlight','recent'
    [PqArt]::Sheet($more, 4, 2, [string[]]($names | % { "more-$_" }), $out, 64)
}

# 1.2 icons (three 2 x 2 sheets from Gemini): pen and image tools, image menu, recording
$v12 = @{ 'gemini-v12-draw.jpg' = 'pen','curvedarrow','rotateright','rotateleft'
          'gemini-v12-image.jpg' = 'eraser','flip','resize','video'
          'gemini-v12-record.jpg' = 'record','stop','mic','clicks' }
foreach ($f in $v12.Keys) {
    $p = Join-Path $src $f
    if (Test-Path $p) { [PqArt]::Sheet($p, 2, 2, [string[]]($v12[$f] | % { "v12-$_" }), $out, 64) }
}

# logo (big sizes) and tray version (small sizes)
$logo = Open-Png 'pixquill-logo.png'; $lr = [PqArt]::Bounds($logo, 200)
$tray = Open-Png 'pixquill-tray.png'; $tr = [PqArt]::Bounds($tray, 200)
$ico = New-Object System.Collections.Generic.List[System.Drawing.Bitmap]
foreach ($s in 16, 20, 24) { $b = [PqArt]::Square($tray, $tr, 0.0, $s); $ico.Add($b); $b.Save((Join-Path $out "tray-$s.png")) }
foreach ($s in 32, 40, 48, 64, 128, 256) { $b = [PqArt]::Square($logo, $lr, 0.02, $s); $ico.Add($b); if ($s -ge 32) { $b.Save((Join-Path $out "logo-$s.png")) } }
$icoPath = Join-Path $root 'Pixquill.ico'
if ((Test-Path $icoPath) -and -not (Test-Path "$icoPath.drawn")) { Copy-Item $icoPath "$icoPath.drawn" }
[PqArt]::SaveIco($ico, $icoPath)
$ico | % { $_.Dispose() }
# the launcher-style 256 png next to the exe
Copy-Item (Join-Path $out 'logo-256.png') (Join-Path $root 'pixquill.png') -Force
$logo.Dispose(); $tray.Dispose()

# pictures used as they are (shrunk where they are bigger than needed)
foreach ($p in @(@('pixquill-library-empty.png', 'library-empty.png', 800),
                 @('pixquill-welcome.png', 'welcome.png', 1200), @('pixquill-flash.png', 'flash.png', 240))) {
    $b = Open-Png $p[0]; $w = [Math]::Min($b.Width, $p[2]); $h = [int]($b.Height * $w / $b.Width)
    $r = [PqArt]::Resize($b, $w, $h); $r.Save((Join-Path $out $p[1])); $r.Dispose(); $b.Dispose()
}
Copy-Item (Join-Path $src 'pixquill-readme-banner.png') (Join-Path $root 'Art\readme-banner.png') -Force
"cut $((Get-ChildItem $out).Count) pictures into $out; Pixquill.ico rebuilt"
