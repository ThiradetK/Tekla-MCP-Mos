using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

// S20 (b): capture Tekla windows with PrintWindow (works while covered by other windows? minimised?). usage: PdfSpike window <outDir>
internal static class Capture
{
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, EnumProc f, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }

    public static void Run(string outDir)
    {
        System.IO.Directory.CreateDirectory(outDir);
        var p = Process.GetProcessesByName("TeklaStructures").First();
        IntPtr main = p.MainWindowHandle;
        Console.WriteLine("main window '" + p.MainWindowTitle + "' iconic " + IsIconic(main));
        Shot(main, System.IO.Path.Combine(outDir, "main_flag2.png"), 2);
        Shot(main, System.IO.Path.Combine(outDir, "main_flag0.png"), 0);
        // child windows: list the big ones (model views)
        var kids = new List<(IntPtr h, string cls, string text, int w, int hgt)>();
        EnumChildWindows(main, (h, l) =>
        {
            var c = new StringBuilder(256); GetClassName(h, c, 256); var t = new StringBuilder(256); GetWindowText(h, t, 256);
            GetWindowRect(h, out var r);
            if (IsWindowVisible(h) && r.R - r.L > 300 && r.B - r.T > 200) kids.Add((h, c.ToString(), t.ToString(), r.R - r.L, r.B - r.T));
            return true;
        }, IntPtr.Zero);
        foreach (var k in kids) Console.WriteLine("  child " + k.h + " class '" + k.cls + "' text '" + k.text + "' " + k.w + "x" + k.hgt);
        int i = 0;
        foreach (var k in kids.Where(k => k.text.Length > 0).Take(6)) Shot(k.h, System.IO.Path.Combine(outDir, "child" + (++i) + ".png"), 2);
    }

    static void Shot(IntPtr h, string file, uint flags)
    {
        GetWindowRect(h, out var r);
        int w = r.R - r.L, hg = r.B - r.T;
        var sw = Stopwatch.StartNew();
        using (var bmp = new Bitmap(w, hg, PixelFormat.Format32bppArgb))
        {
            bool ok;
            using (var g = Graphics.FromImage(bmp)) { var dc = g.GetHdc(); ok = PrintWindow(h, dc, flags); g.ReleaseHdc(dc); }
            bmp.Save(file, ImageFormat.Png);
            // share of near-black pixels: a black image means the 3D view did not render
            int black = 0, n = 0;
            for (int y = 0; y < hg; y += 7) for (int x = 0; x < w; x += 7) { var c = bmp.GetPixel(x, y); n++; if (c.R < 10 && c.G < 10 && c.B < 10) black++; }
            Console.WriteLine(System.IO.Path.GetFileName(file) + ": PrintWindow " + ok + ", " + w + "x" + hg + ", " + sw.ElapsedMilliseconds + " ms, black " + (100 * black / Math.Max(1, n)) + " %");
        }
    }
}
