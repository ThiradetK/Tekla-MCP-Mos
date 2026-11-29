// Spike S16 (Phase 16). Modes: "bbox" = read-only bounding box of all parts (compare with the SKP file);
// "dwg" = part B: does AID_SettingName load a .dwgsetting file? Exports PF.13 to DXF with "Standard" and with a test file.
// "dwg" WRITES: one test file in <model>\attributes (deleted at the end), one temporary macro (deleted), and new export folders. The model is not changed.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using TSD = Tekla.Structures.Drawing;
using TSM = Tekla.Structures.Model;

internal static class Probe23
{
    private const string TestName = "S16_MCP_TEST";
    private const string ExportTitle = "Export drawings as DWG/DXF/DGN";
    private static TextWriter o;

    public static int Run(TextWriter w, string mode)
    {
        o = w;
        var m = new TSM.Model();
        if (!m.GetConnectionStatus()) { o.WriteLine("Not connected"); return 1; }
        string model = m.GetInfo().ModelPath;
        if (!model.EndsWith("SSMC_Tekla", StringComparison.OrdinalIgnoreCase)) { o.WriteLine("Wrong model: " + model); return 3; }
        if (mode == "bbox") return Bbox(Each(m.GetModelObjectSelector().GetAllObjectsWithType(new[] { typeof(TSM.Part) })));
        if (mode == "dwg") return Dwg(model);
        if (File.Exists(mode)) return Bbox(File.ReadAllLines(mode).Select(g => m.SelectModelObject(new Tekla.Structures.Identifier(new Guid(g)))));
        o.WriteLine("mode: bbox | dwg | file with one object GUID per line (bounding box of those objects)"); return 2;
    }

    private static IEnumerable<TSM.ModelObject> Each(TSM.ModelObjectEnumerator e) { while (e.MoveNext()) yield return e.Current; }

    private static int Bbox(IEnumerable<TSM.ModelObject> objects)
    {
        double[] lo = { 1e18, 1e18, 1e18 }, hi = { -1e18, -1e18, -1e18 }; int n = 0;
        foreach (var x in objects)
        {
            var s = x is TSM.Part p ? p.GetSolid() : ((TSM.Reinforcement)x).GetSolid(); var a = s.MinimumPoint; var b = s.MaximumPoint; n++;
            lo[0] = Math.Min(lo[0], a.X); lo[1] = Math.Min(lo[1], a.Y); lo[2] = Math.Min(lo[2], a.Z);
            hi[0] = Math.Max(hi[0], b.X); hi[1] = Math.Max(hi[1], b.Y); hi[2] = Math.Max(hi[2], b.Z);
        }
        o.WriteLine(n + " objects, min " + string.Join(",", lo.Select(v => v.ToString("0.#"))) + "  max " + string.Join(",", hi.Select(v => v.ToString("0.#"))));
        return 0;
    }

    private static int Dwg(string model)
    {
        var dh = new TSD.DrawingHandler();
        if (!dh.GetConnectionStatus() || dh.IsAnyDrawingOpen()) { o.WriteLine("Drawing API not available, or a drawing is open"); return 2; }
        int tekla = Process.GetProcessesByName("TeklaStructures").Single().Id;
        if (Find(tekla, ExportTitle).Count > 0) { o.WriteLine("The export window is already open; close it first"); return 2; }
        bool docman = Find(tekla, "Document manager").Count > 0;
        string std = @"C:\ProgramData\Trimble\Tekla Structures\2026.0\Environments\se_asia\General\drawing_settings\Standard.dwgsetting";
        string attributes = Path.Combine(model, "attributes"), test = Path.Combine(attributes, TestName + ".dwgsetting");
        if (!Directory.Exists(attributes) || File.Exists(test)) { o.WriteLine("No attributes folder, or the test file already exists: " + test); return 2; }
        string y = File.ReadAllText(std).Replace("FilePrefix=\"\"", "FilePrefix=\"S16P_\"").Replace("FileSuffix=\"\"", "FileSuffix=\"_S16S\"")
            .Replace("vAC24", "vAC27").Replace("LayerName=\"0\"", "LayerName=\"S16LAYER\"");
        if (new[] { "S16P_", "_S16S", "vAC27", "S16LAYER" }.Any(k => !y.Contains(k))) { o.WriteLine("Standard.dwgsetting has an unexpected format"); return 2; }

        var all = new List<TSD.Drawing>(); var en = dh.GetDrawings(); while (en.MoveNext()) all.Add(en.Current);
        int row = all.FindIndex(d => d.Mark == "[PF.13 - 1]");
        o.WriteLine("drawings: " + string.Join(" | ", all.Select((d, i) => i + " " + d.Mark + " plot='" + d.GetPlotFileName(false) + "'")));
        o.WriteLine("row used: " + row + " (a guess; the file name shows which drawing was exported); Document manager was open: " + docman);
        if (row < 0) return 2;
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "TeklaMcp", "exports", "s16_dwg_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        bool made = false;
        try
        {
            using (var f = new FileStream(test, FileMode.CreateNew)) { made = true; var b = new UTF8Encoding(true).GetBytes(y); f.Write(b, 0, b.Length); }
            bool ok = One(tekla, root, "1_standard", row, "Standard", false)
                   && One(tekla, root, "2_test_one_macro", row, TestName, false)
                   && One(tekla, root, "3_test_two_macros", row, TestName, true)
                   && One(tekla, root, "4_standard_again", row, "Standard", true);   // last run, so the window remembers Standard
            o.WriteLine("all macro steps ok: " + ok);
        }
        finally
        {
            foreach (var h in Find(tekla, ExportTitle)) Close(h);
            if (!docman) foreach (var h in Find(tekla, "Document manager")) Close(h);
            if (made) File.Delete(test);
            o.WriteLine("test settings file left: " + File.Exists(test));
        }
        o.WriteLine("folder: " + root);
        return 0;
    }

    private static bool One(int tekla, string root, string name, int row, string setting, bool two)
    {
        string dir = Path.Combine(root, name); Directory.CreateDirectory(dir);
        var sw = Stopwatch.StartNew();
        string open = "T(\"document manager\", () => wpf.InvokeCommand(\"CommandRepository\", \"Drawing.DrawingList\"));\n" +
            "var dm = wpf.View(\"DocumentManager.MainWindow\");\n" +
            "T(\"category\", () => dm.Find(\"AID_DOCMAN_CategoryList\").As.Selector.Select(2));\n" +
            "T(\"clear search\", () => dm.Find(\"AID_DOCMAN_SearchBox\").As.TextBox.SetText(\"\"));\n" +
            "System.Threading.Thread.Sleep(1500);\n" +
            "T(\"row\", () => dm.Find(\"AID_DOCMAN_DataGridControl\").As.DataGrid.NewSelection.With(" + row + ").Invoke());\n" +
            "T(\"export\", () => dm.Find(\"AID_DOCMAN_ButtonExportDocument\").As.Button.Invoke());\n";
        string view = "var ev = wpf.View(\"DrawingExport.UIFeature.MainContentView\");\n";
        string choose = "T(\"setting " + setting + "\", () => ev.Find(\"AID_SettingName\").As.Selector.Select(\"" + setting + "\"));\n";
        string export = "T(\"folder\", () => ev.Find(\"AID_DwgExport_OutputDirectoryTextBox\").As.TextBox.SetText(\"" + Esc(dir) + "\"));\n" +
            "T(\"type\", () => ev.Find(\"AID_DwgExport_FileTypesComboBox\").As.Selector.Select(\"DXF\"));\n" +
            "T(\"no open folder\", () => ev.Find(\"AID_DwgExport_OpenFolderWhenDoneCheckbox\").As.ToggleButton.SetIsChecked(false));\n" +
            "T(\"export button\", () => ev.Find(\"AID_DwgExport_ExportButton\").As.Button.Invoke());\n";
        var log = new List<string>();
        if (two)
        {
            log.AddRange(Macro(open + view + choose));
            if (!log.Any(l => l.Contains("FAIL"))) { Thread.Sleep(2000); log.AddRange(Macro(view + export)); }
        }
        else log.AddRange(Macro(open + view + choose + "System.Threading.Thread.Sleep(2000);\n" + export));
        bool ok = !log.Any(l => l.Contains("FAIL"));
        long last = -1; var wait = Stopwatch.StartNew();
        while (ok && wait.Elapsed < TimeSpan.FromSeconds(60))
        {
            long size = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
            if (size > 0 && size == last) break;
            last = size; Thread.Sleep(1500);
        }
        foreach (var h in Find(tekla, ExportTitle)) Close(h);
        o.WriteLine("=== " + name + " (" + sw.Elapsed.TotalSeconds.ToString("0.0") + " s): " + string.Join("; ", log.Select(l => l.Trim())));
        foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
        {
            string t = Encoding.ASCII.GetString(File.ReadAllBytes(f));
            var v = Regex.Match(t, @"\$ACADVER\s+1\s+(AC\d+)");
            o.WriteLine("  file '" + Path.GetFileName(f) + "' " + new FileInfo(f).Length + " bytes, version " +
                (v.Success ? v.Groups[1].Value : "header " + t.Substring(0, Math.Min(6, t.Length))) + ", S16LAYER " + Regex.Matches(t, "S16LAYER").Count + " times");
        }
        return ok;
    }

    private static List<string> Macro(string body)
    {
        string dirs = ""; Tekla.Structures.TeklaStructuresSettings.GetAdvancedOption("XS_MACRO_DIRECTORY", ref dirs);
        string folder = dirs.Split(';').Select(d => d.Trim()).Where(d => d.StartsWith(@"C:\ProgramData", StringComparison.OrdinalIgnoreCase))
            .Select(d => Path.Combine(d, "modeling")).First(Directory.Exists);
        string file = "TeklaMcp_Export.cs";   // same fixed name as the tool (Tekla caches compiled macros by file name)
        string path = Path.Combine(folder, file), log = Path.Combine(Path.GetTempPath(), "s16_" + Guid.NewGuid().ToString("N") + ".log");
        if (File.Exists(path)) return new List<string> { " FAIL macro file already exists: " + path };
        File.WriteAllText(path, "#pragma reference \"Tekla.Macros.Wpf.Runtime\"\n#pragma reference \"Tekla.Macros.Runtime\"\nnamespace UserMacros { public sealed class Macro {\n" +
            "static string L = \"" + Esc(log) + "\";\nstatic void W(string s) { System.IO.File.AppendAllText(L, s + System.Environment.NewLine); }\nsealed class Stop : System.Exception { }\n" +
            "static void T(string label, System.Action a) { try { a(); W(\"OK \" + label); } catch (System.Exception ex) { W(\" FAIL \" + label + \": \" + ex.Message.Replace(System.Environment.NewLine, \" \")); throw new Stop(); } }\n" +
            "[Tekla.Macros.Runtime.MacroEntryPointAttribute()] public static void Run(Tekla.Macros.Runtime.IMacroRuntime runtime) {\nvar wpf = runtime.Get<Tekla.Macros.Wpf.Runtime.IWpfMacroHost>();\n" +
            "try {\n" + body + "} catch (Stop) { } finally { W(\"END\"); }\n} } }\n");
        try
        {
            if (!TSM.Operations.Operation.RunMacro(file)) return new List<string> { " FAIL macro did not start" };
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < TimeSpan.FromSeconds(90) && !(File.Exists(log) && File.ReadAllText(log).Contains("END"))) Thread.Sleep(250);
            var lines = File.Exists(log) ? File.ReadAllLines(log).ToList() : new List<string> { " FAIL no macro log" };
            if (!lines.Contains("END")) lines.Add(" FAIL macro did not finish within 90 s");
            return lines;
        }
        finally { try { File.Delete(path); } catch { } try { File.Delete(log); } catch { } }
    }

    private static string Esc(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr p);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    private delegate bool EnumProc(IntPtr h, IntPtr p);

    private static List<IntPtr> Find(int pid, string title)
    {
        var list = new List<IntPtr>();
        EnumWindows((h, p) =>
        {
            GetWindowThreadProcessId(h, out uint wp);
            if (wp != pid || !IsWindowVisible(h)) return true;
            var sb = new StringBuilder(256); GetWindowText(h, sb, 256);
            if (sb.ToString() == title) list.Add(h);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private static void Close(IntPtr h) { PostMessage(h, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero); Thread.Sleep(500); }
}
