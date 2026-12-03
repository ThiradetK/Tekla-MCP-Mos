using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Windows.Data.Pdf;
using Windows.Foundation;
using Windows.Storage;

// usage: PdfSpike <in.pdf> <outDir> [widthPx]
// No Windows SDK on this machine (no unified Windows.winmd), so System.Runtime.WindowsRuntime (await/AsStream) cannot be used:
// WinRT async calls are waited for by polling IAsyncInfo.Status.
internal static class Program
{
    private static int Main(string[] a)
    {
        try
        {
            if (a[0] == "window") Capture.Run(a[1]); else Run(a[0], a[1], a.Length > 2 ? uint.Parse(a[2]) : 0);
            GC.Collect(); GC.WaitForPendingFinalizers();   // release the WinRT objects before the runtime shuts down
            Console.WriteLine("released");
            Console.Out.Flush();
            // atidxx64.dll (AMD Direct3D driver, used by the PDF renderer) crashes when it unloads at normal process exit:
            // end without DLL unload. All files are written and flushed above.
            TerminateProcess(GetCurrentProcess(), 0);
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr h, uint code);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();

    private static void Wait(IAsyncInfo op)
    {
        var sw = Stopwatch.StartNew();
        while (op.Status == AsyncStatus.Started) { if (sw.ElapsedMilliseconds > 60000) throw new TimeoutException(); Thread.Sleep(5); }
        if (op.Status != AsyncStatus.Completed) throw new Exception("WinRT call " + op.Status + ": " + op.ErrorCode);
    }
    private static T Get<T>(IAsyncOperation<T> op) { Wait(op); return op.GetResults(); }

    private static int Be(byte[] b, int o) => (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3];

    private static void Run(string pdf, string outDir, uint width)
    {
        var sw = Stopwatch.StartNew();
        Directory.CreateDirectory(outDir);
        var file = Get(StorageFile.GetFileFromPathAsync(Path.GetFullPath(pdf)));
        var doc = Get(PdfDocument.LoadFromFileAsync(file));
        var folder = Get(StorageFolder.GetFolderFromPathAsync(Path.GetFullPath(outDir)));
        Console.WriteLine("pages " + doc.PageCount + ", load " + sw.ElapsedMilliseconds + " ms, thread " + Thread.CurrentThread.GetApartmentState());
        for (uint i = 0; i < doc.PageCount; i++)
        {
            sw.Restart();
            var page = doc.GetPage(i);
            var png = Get(folder.CreateFileAsync("page" + (i + 1) + ".png", CreationCollisionOption.FailIfExists));
            var stream = Get(png.OpenAsync(FileAccessMode.ReadWrite));
            var opt = new PdfPageRenderOptions();   // PNG is the default encoder
            if (width > 0) opt.DestinationWidth = width;
            Wait(page.RenderToStreamAsync(stream, opt));
            Get(stream.FlushAsync());
            stream.Dispose(); page.Dispose();
            var hdr = File.ReadAllBytes(png.Path);   // PNG IHDR: width at 16, height at 20 (big endian)
            Console.WriteLine("page " + (i + 1) + ": " + Be(hdr, 16) + " x " + Be(hdr, 20) + " px, " + hdr.Length + " bytes, " + sw.ElapsedMilliseconds + " ms");
        }
    }
}
