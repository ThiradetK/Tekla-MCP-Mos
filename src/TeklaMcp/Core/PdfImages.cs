using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace TeklaMcp.Core
{
    /// <summary>
    /// Phase 20 D1 (c): PDF pages to PNG with Windows.Data.Pdf (WinRT, part of Windows 10/11; spike S20).
    /// Runs in a child process "TeklaMcp.exe --pdf-to-png &lt;folder&gt; &lt;width&gt;" because the Direct3D driver the renderer uses
    /// (atidxx64.dll on the test machine) crashes when it unloads at process exit; the child ends with TerminateProcess after writing.
    /// </summary>
    internal static class PdfImages
    {
        public const string Switch = "--pdf-to-png";

        /// <summary>PNG name for a page: "&lt;pdf name&gt;.png" for a one-page PDF, else "&lt;pdf name&gt;_p&lt;n&gt;.png".</summary>
        public static string PngName(string pdfFile, uint page, uint pages) =>
            Path.GetFileNameWithoutExtension(pdfFile) + (pages == 1 ? "" : "_p" + (page + 1)) + ".png";

        /// <summary>Server/worker side: converts every PDF in the folder in a child process; returns the PNG files written.</summary>
        public static List<string> ConvertFolder(string exe, string folder, int widthPx, TimeSpan timeout)
        {
            var before = new HashSet<string>(Directory.GetFiles(folder, "*.png"), StringComparer.OrdinalIgnoreCase);
            var psi = new ProcessStartInfo(exe, Switch + " \"" + folder.TrimEnd('\\') + "\" " + widthPx)
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using (var p = Process.Start(psi))
            {
                var err = p.StandardError.ReadToEndAsync(); var outp = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit((int)timeout.TotalMilliseconds)) { try { p.Kill(); } catch { } throw new TimeoutException("PDF to PNG did not finish in " + timeout.TotalSeconds + " s."); }
                p.WaitForExit();
                if (p.ExitCode != 0) throw new InvalidOperationException("PDF to PNG failed (exit " + p.ExitCode + "): " + (err.Result + " " + outp.Result).Trim());
            }
            return Directory.GetFiles(folder, "*.png").Where(f => !before.Contains(f)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>Child process entry. Never returns normally: ends with TerminateProcess (see class comment).</summary>
        public static int ChildMain(string folder, string width)
        {
            int code = 0;
            try
            {
                uint w = uint.Parse(width);
                foreach (var pdf in Directory.GetFiles(folder, "*.pdf").OrderBy(f => f, StringComparer.OrdinalIgnoreCase)) Render(pdf, folder, w);
                GC.Collect(); GC.WaitForPendingFinalizers();
            }
            catch (Exception e) { Console.Error.WriteLine(e.GetType().Name + ": " + e.Message); code = 1; }
            Console.Error.Flush(); Console.Out.Flush();
            TerminateProcess(GetCurrentProcess(), (uint)code);
            return code;
        }

        // WinRT types only in this method (and below): the server never JITs it.
        // No Windows SDK is needed: the winmd files come from C:\Windows\System32\WinMetadata, and async calls are waited for by polling (no System.Runtime.WindowsRuntime).
        private static void Render(string pdf, string folder, uint width)
        {
            var file = Get(Windows.Storage.StorageFile.GetFileFromPathAsync(Path.GetFullPath(pdf)));
            var doc = Get(Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file));
            var dir = Get(Windows.Storage.StorageFolder.GetFolderFromPathAsync(Path.GetFullPath(folder)));
            for (uint i = 0; i < doc.PageCount; i++)
            {
                var page = doc.GetPage(i);
                var png = Get(dir.CreateFileAsync(PngName(pdf, i, doc.PageCount), Windows.Storage.CreationCollisionOption.FailIfExists));
                var stream = Get(png.OpenAsync(Windows.Storage.FileAccessMode.ReadWrite));
                var opt = new Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = width };   // PNG is the default encoder
                Wait(page.RenderToStreamAsync(stream, opt));
                Get(stream.FlushAsync());
                stream.Dispose(); page.Dispose();
            }
        }

        private static void Wait(Windows.Foundation.IAsyncInfo op)
        {
            var sw = Stopwatch.StartNew();
            while (op.Status == Windows.Foundation.AsyncStatus.Started) { if (sw.Elapsed.TotalSeconds > 120) throw new TimeoutException("WinRT call timed out."); Thread.Sleep(5); }
            if (op.Status != Windows.Foundation.AsyncStatus.Completed) throw new InvalidOperationException("WinRT call " + op.Status + ": " + op.ErrorCode?.Message);
        }

        private static T Get<T>(Windows.Foundation.IAsyncOperation<T> op) { Wait(op); return op.GetResults(); }

        [DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr h, uint code);
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    }
}
