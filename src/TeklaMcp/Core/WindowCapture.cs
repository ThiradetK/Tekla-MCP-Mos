using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace TeklaMcp.Core
{
    /// <summary>
    /// Phase 20 D1 (b): PNG of a Tekla model view window with PrintWindow (spike S20: includes the 3D content, about 40 ms).
    /// Win32 only, no Tekla API: runs in the server process. The image shows the view as it is on screen (the user's zoom and view).
    /// </summary>
    internal static class WindowCapture
    {
        public sealed class View { public IntPtr Frame; public string Name; }

        private const string ViewFrameClass = "AfxFrameOrView140";   // Tekla 2026 model view frame (spike S20)
        private const uint PwRenderFullContent = 2;

        /// <summary>Main window of the running Tekla Structures, or throws with a reason.</summary>
        public static IntPtr TeklaWindow()
        {
            var p = Process.GetProcessesByName("TeklaStructures").FirstOrDefault(x => x.MainWindowHandle != IntPtr.Zero)
                    ?? throw new InvalidOperationException("Tekla Structures is not running (no TeklaStructures window).");
            if (IsIconic(p.MainWindowHandle)) throw new InvalidOperationException("The Tekla window is minimised; restore it first (a minimised window cannot be captured).");
            return p.MainWindowHandle;
        }

        /// <summary>Open model views (visible view frames) of the Tekla window.</summary>
        public static List<View> Views(IntPtr main)
        {
            var list = new List<View>();
            EnumChildWindows(main, (h, l) =>
            {
                if (IsWindowVisible(h) && ClassName(h) == ViewFrameClass) list.Add(new View { Frame = h, Name = Text(h) });
                return true;
            }, IntPtr.Zero);
            return list;
        }

        /// <summary>The view to capture: by name, else the only view, else the one named in the main window title (the active view).</summary>
        public static View Pick(IntPtr main, List<View> views, string name)
        {
            if (views.Count == 0) throw new InvalidOperationException("No open model view found in the Tekla window.");
            if (!string.IsNullOrEmpty(name))
                return views.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase))
                       ?? throw new ArgumentException("No open view named \"" + name + "\". Open views: " + string.Join(", ", views.Select(v => v.Name)) + ".");
            if (views.Count == 1) return views[0];
            string title = Text(main);
            return views.Where(v => v.Name.Length > 0 && title.EndsWith(" - " + v.Name, StringComparison.Ordinal)).OrderByDescending(v => v.Name.Length).FirstOrDefault()
                   ?? throw new ArgumentException("Several views are open and the active one is not known; give view_name. Open views: " + string.Join(", ", views.Select(v => v.Name)) + ".");
        }

        /// <summary>PNG bytes of the view's drawing area (the largest child of the frame; the frame itself if it has none).</summary>
        public static byte[] CapturePng(View v, out int width, out int height)
        {
            IntPtr target = v.Frame; long best = 0;
            EnumChildWindows(v.Frame, (h, l) =>
            {
                if (IsWindowVisible(h) && GetWindowRect(h, out var r)) { long a = (long)(r.R - r.L) * (r.B - r.T); if (a > best) { best = a; target = h; } }
                return true;
            }, IntPtr.Zero);
            if (!GetWindowRect(target, out var rc)) throw new InvalidOperationException("Cannot read the view window size.");
            width = rc.R - rc.L; height = rc.B - rc.T;
            if (width < 10 || height < 10) throw new InvalidOperationException("The view window is too small to capture (" + width + " x " + height + ").");
            using (var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb))
            {
                bool ok;
                using (var g = Graphics.FromImage(bmp)) { var dc = g.GetHdc(); try { ok = PrintWindow(target, dc, PwRenderFullContent); } finally { g.ReleaseHdc(dc); } }
                if (!ok) throw new InvalidOperationException("PrintWindow failed for view \"" + v.Name + "\".");
                using (var ms = new MemoryStream()) { bmp.Save(ms, ImageFormat.Png); return ms.ToArray(); }
            }
        }

        private static string ClassName(IntPtr h) { var s = new StringBuilder(256); GetClassName(h, s, s.Capacity); return s.ToString(); }
        private static string Text(IntPtr h) { var s = new StringBuilder(512); GetWindowText(h, s, s.Capacity); return s.ToString(); }

        private delegate bool EnumProc(IntPtr h, IntPtr l);
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr h, EnumProc f, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    }
}
