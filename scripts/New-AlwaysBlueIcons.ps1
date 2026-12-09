<#
    .SYNOPSIS
        Builds AlwaysBlue's icon set from the master artwork: a transparent PNG for the app's views and a
        multi-size .ico for the exe, the window and the taskbar.

    .DESCRIPTION
        The master (src\AlwaysBlue.GUI\Assets\source\alwaysblue-master.png) is the logo on a black background.
        This script removes the background (flood fill from the border, then un-blends the anti-aliased
        edge from black so the outline has no dark fringe), crops to the logo with a small margin, and
        writes:
          Assets\alwaysblue.png     512 x 512, transparent (splash, title bar, Home, About)
          Assets\alwaysblue.ico     16, 20, 24, 32, 40, 48, 64, 96, 128 (32-bit BMP) and 256 (PNG)
        Each size is reduced in halving steps with high-quality bicubic filtering on premultiplied
        alpha, so the small sizes keep their shape instead of aliasing.

        Windows PowerShell 5.1 (System.Drawing). Run again whenever the master changes.

    .EXAMPLE
        powershell -NoProfile -File scripts\New-AlwaysBlueIcons.ps1
#>
[CmdletBinding()]
param (
    [string] $Master,
    [string] $OutDir,
    [int] $BackgroundThreshold = 28,
    [double] $Margin = 0.03
)

$ErrorActionPreference = "Stop"
# Windows PowerShell leaves $PSScriptRoot empty in parameter defaults, so the defaults are resolved here.
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $Master) { $Master = Join-Path $scriptDir "..\src\AlwaysBlue.GUI\Assets\source\alwaysblue-master.png" }
if (-not $OutDir) { $OutDir = Join-Path $scriptDir "..\src\AlwaysBlue.GUI\Assets" }
Add-Type -AssemblyName System.Drawing

Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

public static class AbIcon
{
    // Black background -> transparent. Background = pixels reachable from the border whose brightest
    // channel is at or below the threshold. The edge band (non-background pixels touching it) is a blend
    // of the logo colour and black: alpha = brightness / brightness of the nearest solid logo pixel,
    // colour = that solid pixel's colour.
    public static Bitmap Cutout(Bitmap src, int threshold)
    {
        int w = src.Width, h = src.Height;
        var px = Read(src);
        var bg = new bool[w * h];
        var q = new Queue<int>();
        Action<int> seed = i => { if (!bg[i] && Max(px[i]) <= threshold) { bg[i] = true; q.Enqueue(i); } };
        for (int x = 0; x < w; x++) { seed(x); seed((h - 1) * w + x); }
        for (int y = 0; y < h; y++) { seed(y * w); seed(y * w + w - 1); }
        while (q.Count > 0)
        {
            int i = q.Dequeue(), x = i % w, y = i / w;
            if (x > 0) seed(i - 1); if (x < w - 1) seed(i + 1);
            if (y > 0) seed(i - w); if (y < h - 1) seed(i + w);
        }

        var band = new bool[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                if (bg[i]) continue;
                for (int dy = -2; dy <= 2 && !band[i]; dy++)
                    for (int dx = -2; dx <= 2; dx++)
                    {
                        int xx = x + dx, yy = y + dy;
                        if (xx < 0 || yy < 0 || xx >= w || yy >= h) continue;
                        if (bg[yy * w + xx]) { band[i] = true; break; }
                    }
            }

        var outPx = new int[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                if (bg[i]) { outPx[i] = 0; continue; }
                int p = px[i];
                if (!band[i]) { outPx[i] = p | unchecked((int)0xFF000000); continue; }
                // The brightest solid neighbour within 4 px stands for the colour this edge pixel blends with.
                int best = -1, bestMax = 0;
                for (int dy = -4; dy <= 4; dy++)
                    for (int dx = -4; dx <= 4; dx++)
                    {
                        int xx = x + dx, yy = y + dy;
                        if (xx < 0 || yy < 0 || xx >= w || yy >= h) continue;
                        int j = yy * w + xx;
                        if (bg[j] || band[j]) continue;
                        int m = Max(px[j]);
                        if (m > bestMax) { bestMax = m; best = px[j]; }
                    }
                if (best < 0) { best = p; bestMax = Math.Max(1, Max(p)); }
                double a = Math.Min(1.0, Max(p) / (double)bestMax);
                int alpha = (int)Math.Round(a * 255);
                outPx[i] = (alpha << 24) | (best & 0xFFFFFF);
            }
        return Write(outPx, w, h);
    }

    // Crops to the visible pixels and centres them on a square canvas with the given margin.
    public static Bitmap CropSquare(Bitmap src, double margin)
    {
        int w = src.Width, h = src.Height, minX = w, minY = h, maxX = -1, maxY = -1;
        var px = Read(src);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (((px[y * w + x] >> 24) & 0xFF) > 8) { minX = Math.Min(minX, x); minY = Math.Min(minY, y); maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y); }
        int cw = maxX - minX + 1, ch = maxY - minY + 1;
        int side = (int)Math.Ceiling(Math.Max(cw, ch) * (1 + 2 * margin));
        var dst = new Bitmap(side, side, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(dst))
        {
            g.Clear(Color.Transparent);
            g.DrawImage(src, new Rectangle((side - cw) / 2, (side - ch) / 2, cw, ch), new Rectangle(minX, minY, cw, ch), GraphicsUnit.Pixel);
        }
        return dst;
    }

    // Halving steps, then one final step, all on premultiplied alpha (no dark halo on the transparent edge).
    public static Bitmap Resize(Bitmap src, int size)
    {
        Bitmap cur = src;
        bool owned = false;
        while (cur.Width / 2 >= size * 2 || (cur.Width / 2 >= size && cur.Width / 2 != size && cur.Width > size * 2))
        {
            var next = Step(cur, cur.Width / 2);
            if (owned) cur.Dispose();
            cur = next; owned = true;
        }
        var result = Step(cur, size);
        if (owned) cur.Dispose();
        return result;
    }

    private static Bitmap Step(Bitmap src, int size)
    {
        var dst = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(dst))
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using (var wrap = new ImageAttributes())
            {
                wrap.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(src, new Rectangle(0, 0, size, size), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, wrap);
            }
        }
        var straight = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(straight)) { g.CompositingMode = CompositingMode.SourceCopy; g.DrawImage(dst, 0, 0, size, size); }
        dst.Dispose();
        return straight;
    }

    public static byte[] Png(Bitmap b) { using (var ms = new MemoryStream()) { b.Save(ms, ImageFormat.Png); return ms.ToArray(); } }

    // A 32-bit DIB icon entry: BITMAPINFOHEADER (height doubled for the AND mask), BGRA bottom-up, then the 1-bit AND mask.
    public static byte[] Dib(Bitmap b)
    {
        int s = b.Width;
        var px = Read(b);
        using (var ms = new MemoryStream())
        using (var bw = new BinaryWriter(ms))
        {
            int maskStride = ((s + 31) / 32) * 4;
            bw.Write(40); bw.Write(s); bw.Write(s * 2); bw.Write((short)1); bw.Write((short)32);
            bw.Write(0); bw.Write(s * s * 4 + maskStride * s); bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0);
            for (int y = s - 1; y >= 0; y--)
                for (int x = 0; x < s; x++) bw.Write(px[y * s + x]);
            for (int y = s - 1; y >= 0; y--)
            {
                var row = new byte[maskStride];
                for (int x = 0; x < s; x++)
                    if (((px[y * s + x] >> 24) & 0xFF) == 0) row[x / 8] |= (byte)(0x80 >> (x % 8));
                bw.Write(row);
            }
            return ms.ToArray();
        }
    }

    public static void WriteIco(string path, int[] sizes, Bitmap master)
    {
        var images = new List<byte[]>();
        foreach (var s in sizes) using (var b = Resize(master, s)) images.Add(s >= 256 ? Png(b) : Dib(b));
        using (var fs = File.Create(path))
        using (var bw = new BinaryWriter(fs))
        {
            bw.Write((short)0); bw.Write((short)1); bw.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                int s = sizes[i];
                bw.Write((byte)(s >= 256 ? 0 : s)); bw.Write((byte)(s >= 256 ? 0 : s));
                bw.Write((byte)0); bw.Write((byte)0); bw.Write((short)1); bw.Write((short)32);
                bw.Write(images[i].Length); bw.Write(offset);
                offset += images[i].Length;
            }
            foreach (var img in images) bw.Write(img);
        }
    }

    private static int Max(int argb) { return Math.Max((argb >> 16) & 0xFF, Math.Max((argb >> 8) & 0xFF, argb & 0xFF)); }

    private static int[] Read(Bitmap b)
    {
        var r = new Rectangle(0, 0, b.Width, b.Height);
        var d = b.LockBits(r, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var px = new int[b.Width * b.Height];
        for (int y = 0; y < b.Height; y++) Marshal.Copy(d.Scan0 + y * d.Stride, px, y * b.Width, b.Width);
        b.UnlockBits(d);
        return px;
    }

    private static Bitmap Write(int[] px, int w, int h)
    {
        var b = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        for (int y = 0; y < h; y++) Marshal.Copy(px, y * w, d.Scan0 + y * d.Stride, w);
        b.UnlockBits(d);
        return b;
    }
}
"@

$Master = (Resolve-Path -LiteralPath $Master).Path
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null
$src = [System.Drawing.Bitmap]::FromFile($Master)
try {
    $cut = [AbIcon]::Cutout($src, $BackgroundThreshold)
    $square = [AbIcon]::CropSquare($cut, $Margin)
    $cut.Dispose()

    $png = [AbIcon]::Resize($square, 512)
    $png.Save((Join-Path $OutDir "alwaysblue.png"), [System.Drawing.Imaging.ImageFormat]::Png)
    $png.Dispose()

    [AbIcon]::WriteIco((Join-Path $OutDir "alwaysblue.ico"), [int[]]@(16, 20, 24, 32, 40, 48, 64, 96, 128, 256), $square)
    $square.Dispose()
}
finally { $src.Dispose() }

Get-Item (Join-Path $OutDir "alwaysblue.png"), (Join-Path $OutDir "alwaysblue.ico") | Select-Object Name, Length
