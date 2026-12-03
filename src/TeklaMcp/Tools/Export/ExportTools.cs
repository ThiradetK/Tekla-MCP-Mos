using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using TeklaMcp.Tekla;
using S = TeklaMcp.Core.SchemaBuilder;

namespace TeklaMcp.Tools.Export
{
    /// <summary>Export that only writes files into a new folder under exportDir or output_dir (READ level, like tekla_export_data).</summary>
    internal sealed class FolderExportTool : IReadTool
    {
        private readonly TeklaWorker _worker;
        private readonly Settings _settings;
        private readonly string _op, _nameArg, _prefix;
        private readonly Func<JObject, string> _summary;
        private readonly Func<JObject, TimeSpan?> _timeout;
        private readonly string _extension, _timeoutText;
        private readonly string _runningText;
        private int _active;
        /// <summary>Optional: worker arguments from the tool arguments, and a step after the worker (Phase 20: drawings to PNG).</summary>
        public Func<JObject, JObject> MapArgs { get; set; }
        public Func<JObject, JObject, ToolResult> After { get; set; }

        public FolderExportTool(TeklaWorker worker, Settings settings, string name, string title, string description, JObject schema,
                                string op, string nameArg, string prefix, Func<JObject, string> summary, Func<JObject, TimeSpan?> timeout = null,
                                string extension = ".ifc", string runningText = null, string timeoutText = null)
        {
            _worker = worker; _settings = settings; Name = name; Title = title; Description = description; InputSchema = schema;
            _op = op; _nameArg = nameArg; _prefix = prefix; _summary = summary; _timeout = timeout ?? (a => null);
            _extension = extension; _runningText = runningText; _timeoutText = timeoutText;
        }

        public string Name { get; }
        public string Title { get; }
        public string Description { get; }
        public ToolLevel Level => ToolLevel.Read;
        public JObject InputSchema { get; }

        public ToolResult Execute(JObject args)
        {
            if (_runningText == null) return Export(args);
            // One call at a time: _active covers a call that is waiting for its answer, IsBusy one that already returned still_running.
            if (Interlocked.CompareExchange(ref _active, 1, 0) != 0) return ToolResult.Fail("already_running", _runningText);
            try { return _worker != null && _worker.IsBusy(_op) ? ToolResult.Fail("already_running", _runningText) : Export(args); }
            finally { Interlocked.Exchange(ref _active, 0); }
        }

        private ToolResult Export(JObject args)
        {
            string name = TableExport.TrimExtension((string)args[_nameArg], _extension);   // the worker uses the same rule for the file name
            string folder;
            // ResolveFolder validates the user's name as given (no folders, no ".."); the prefix is added afterwards.
            try { TableExport.ValidateName(name); folder = TableExport.ResolveFolder(TableExport.ResolveDir(_settings, (string)args["output_dir"]), _prefix + name); }
            catch (ArgumentException ex) { return ToolResult.Fail("invalid_arguments", ex.Message); }
            var w = MapArgs != null ? MapArgs(args) : (JObject)args.DeepClone();
            w["folder"] = folder;
            JObject r;
            try { r = _worker.Call(_op, w, timeout: _timeout(args)); }
            catch (TeklaException ex) when (ex.Code == "tekla_timeout" && _timeoutText != null) { return ToolResult.Fail("still_running", _timeoutText + " Output folder: " + folder); }
            return After != null ? After(args, r) : ToolResult.Ok(_summary(r), r);
        }
    }

    /// <summary>Phase 20 D1 (b): PNG of a Tekla model view as it is on screen (WindowCapture; no Tekla API, runs in the server).</summary>
    internal sealed class CaptureViewTool : IReadTool
    {
        private readonly Settings _settings;
        public CaptureViewTool(Settings settings) { _settings = settings; }

        public string Name => "tekla_capture_model_view";
        public string Title => "Capture a model view as PNG";
        public string Description =>
            "Take a PNG picture of an open Tekla model view exactly as it is on screen (the user's zoom, view direction and visible objects) and return it as an image. " +
            "No Open API exists for this: the server captures the view window (Windows PrintWindow). The Tekla window must not be minimised; nothing in Tekla or the model changes. " +
            "view_name picks one of the open views; without it the only view or the active one is used. With folder_name the PNG is also saved in a new folder \"capture_<name>\".";
        public ToolLevel Level => ToolLevel.Read;
        public JObject InputSchema => S.Object(new JObject
        {
            ["view_name"] = S.String("Name of an open model view as shown in its title, e.g. \"View 1 - 3d\". Default: the only or the active view."),
            ["folder_name"] = S.String("Optional: also save the PNG in a new folder \"capture_<name>\" in output_dir or the export folder."),
            ["output_dir"] = S.String(TableExport.OutputDirText + " Default: exportDir.")
        });

        public ToolResult Execute(JObject args)
        {
            WindowCapture.View view; byte[] png; int w, h; List<WindowCapture.View> views;
            string folder = null;
            try
            {
                if (args["folder_name"] != null)
                {
                    string name = ((string)args["folder_name"]).Trim();
                    TableExport.ValidateName(name);
                    folder = TableExport.ResolveFolder(TableExport.ResolveDir(_settings, (string)args["output_dir"]), "capture_" + name);
                }
                var main = WindowCapture.TeklaWindow();
                views = WindowCapture.Views(main);
                view = WindowCapture.Pick(main, views, (string)args["view_name"]);
                png = WindowCapture.CapturePng(view, out w, out h);
            }
            catch (ArgumentException ex) { return ToolResult.Fail("invalid_arguments", ex.Message); }
            catch (InvalidOperationException ex) { return ToolResult.Fail("capture_failed", ex.Message); }
            var data = new JObject
            {
                ["view_name"] = view.Name, ["width_px"] = w, ["height_px"] = h, ["png_bytes"] = png.Length,
                ["open_views"] = new JArray(views.Select(v => v.Name)),
                ["note"] = "The picture shows the view as it is on screen; zoom and view settings are the user's."
            };
            if (folder != null)
            {
                Directory.CreateDirectory(folder);
                string file = Path.Combine(folder, TableExport.SafeFileName(view.Name) + ".png");
                using (var fs = new FileStream(file, FileMode.CreateNew)) fs.Write(png, 0, png.Length);
                data["file"] = file;
            }
            var r = ToolResult.Ok("Captured view \"" + view.Name + "\" (" + w + " x " + h + " px)" + (folder != null ? ", saved to " + data["file"] : "") + ".", data);
            r.Images.Add(Convert.ToBase64String(png));
            return r;
        }
    }

    /// <summary>Phase 6 tools (PLAN §4 "Export"). PDF and DWG/DXF are not included yet: blocked, see CLAUDE.md "Tekla API pitfalls".</summary>
    internal static class ExportTools
    {
        private const string Folder = " Output goes to a new folder in output_dir or the export folder (settings.json exportDir, default Documents\\TeklaMcp\\exports); an existing folder is never overwritten. The model is not changed.";

        private const int SkpTimeoutSeconds = 300;

        private static JObject OutputDir() => S.String(TableExport.OutputDirText + " Default: exportDir.");

        internal static string SkpSummary(JObject r)
        {
            var v = (JObject)r["verification"];
            string check = !(bool)v["checked"] ? "WARNING: the file content was NOT checked (" + v["reason"] + ")."
                : (bool)v["complete"] ? "Found all " + v["parts_expected"] + " part(s) and " + v["rebar_objects_expected"] + " rebar object(s); shapes and other object types were not checked."
                : "WARNING: " + v["parts_missing"] + " of " + v["parts_expected"] + " part(s) and " + v["rebar_objects_missing"] + " of " + v["rebar_objects_expected"] + " rebar object(s) are missing from the file.";
            string restore = r["restore_problems"] is JArray p && p.Count > 0 ? " WARNING: " + string.Join(" ", p.Values<string>()) : "";
            return "SKP exported: " + r["skp_file"] + " (" + r["skp_size_bytes"] + " bytes, " + r["elapsed_ms"] + " ms). " + check + restore;
        }

        public static IEnumerable<ITool> Create(TeklaWorker w, Settings settings)
        {
            yield return new FolderExportTool(w, settings, "tekla_export_ifc", "Export IFC",
                "Export the model (or the objects selected in Tekla) to IFC 2x3, IFC4 or IFC4.3 with Tekla's IFC export: global or work-plane coordinates, " +
                "layers by name, colors by class, optional bolts/welds/rebars/grids/assemblies. Tekla also writes a .htm summary and a .partReport next to the .ifc." + Folder,
                S.Object(new JObject
                {
                    ["file_name"] = S.String("IFC file name without folders, e.g. \"tower_a\" (.ifc added). Also used as the folder name \"ifc_<name>\"."),
                    ["output_dir"] = OutputDir(),
                    ["version"] = S.String("IFC version. Default ifc4.", new[] { "ifc2x3", "ifc4", "ifc43" }),
                    ["view"] = S.String("Export view type. Default reference. ifc2x3 supports reference (Coordination View 2.0) and steel_fabrication.", new[] { "reference", "design_transfer", "precast", "bridge", "steel_fabrication" }),
                    ["selection"] = S.Boolean("true = only objects selected in Tekla. Default false (all)."),
                    ["base_point"] = S.String("Coordinates. Default global.", new[] { "global", "work_plane" }),
                    ["bolts"] = S.Boolean("Include bolts. Default true."),
                    ["welds"] = S.Boolean("Include welds. Default false."),
                    ["rebars"] = S.Boolean("Include reinforcement. Default true."),
                    ["grids"] = S.Boolean("Include grids. Default true."),
                    ["assemblies"] = S.Boolean("Include assemblies (IFC4/4.3). Default true.")
                }, "file_name"),
                "export_ifc", "file_name", "ifc_",
                r => "IFC exported: " + r["ifc_file"] + " (" + r["ifc_size_bytes"] + " bytes, " + r["elapsed_ms"] + " ms).");

            yield return new FolderExportTool(w, settings, "tekla_export_nc", "Export NC (DSTV)",
                "Create NC files (DSTV) for steel parts of the model or of the objects selected in Tekla, with an NC settings file of the environment " +
                "(SE_Asia: \"DSTV for Profile\", \"DSTV for Plate\", \"DSTV for Angle\"; an unknown name returns the list). Numbering must be up to date." + Folder,
                S.Object(new JObject
                {
                    ["folder_name"] = S.String("Output folder name without path, e.g. \"tower_a\" (created as \"nc_<name>\")."),
                    ["output_dir"] = OutputDir(),
                    ["settings"] = S.String("NC settings name, e.g. \"DSTV for Profile\"."),
                    ["selection"] = S.Boolean("true = only parts selected in Tekla. Default false (all).")
                }, "folder_name", "settings"),
                "export_nc", "folder_name", "nc_",
                r => "NC files created with '" + r["settings"] + "': " + r["file_count"] + " file(s) in " + r["folder"] + "." + (r["note"] != null ? " " + r["note"] : ""));

            yield return new FolderExportTool(w, settings, "tekla_export_skp", "Export SketchUp (SKP)",
                "Export the model (or the objects selected in Tekla) to a SketchUp .skp file. There is no Open API for this: the server runs Tekla's own ExportSketchUp.exe " +
                "with an undocumented command line (it asks for SketchUp 2021 format), then reads the file back and reports missing parts and rebar. " +
                "With selection=true only the selected objects are exported (with the parts in selected assemblies, cast units and components): rebar=true adds the rebar of these parts (all bars of each rebar set, also those in other parts) " +
                "to the Tekla selection during the export and restores the selection afterwards; bolts, welds, surface treatments and pour objects are exported only if they are selected too. " +
                "More than " + TeklaText.MaxSkpBars + " bars are refused. The exporter is never stopped: after " + SkpTimeoutSeconds + " s the tool returns still_running, or tekla_busy if the export could not start (then it will not run later)." + Folder,
                S.Object(new JObject
                {
                    ["file_name"] = S.String("SKP file name without folders, e.g. \"tower_a\" (.skp added). Also used as the folder name \"skp_<name>\"."),
                    ["output_dir"] = OutputDir(),
                    ["selection"] = S.Boolean("true = only objects selected in Tekla. Default false (all)."),
                    ["rebar"] = S.Boolean("Include rebar (at most " + TeklaText.MaxSkpBars + " bars). Default false."),
                    ["bolts"] = S.Boolean("Include bolts. Default true."),
                    ["welds"] = S.Boolean("Include welds. Default true."),
                    ["surface_treatments"] = S.Boolean("Include surface treatments. Default true."),
                    ["pour_objects"] = S.Boolean("Include pour objects. Default false.")
                }, "file_name"),
                "export_skp", "file_name", "skp_", SkpSummary,
                a => TimeSpan.FromSeconds(SkpTimeoutSeconds), ".skp", TeklaText.SkpRunning,
                "The SketchUp export did not end within " + SkpTimeoutSeconds + " s and was not stopped; Tekla or ExportSketchUp.exe may still be working. Do not start it again and keep Claude open: " +
                "the Tekla selection and work plane are restored when it ends. The file will not be checked.");

            yield return new CaptureViewTool(settings);

            var drawings = new FolderExportTool(w, settings, "tekla_export_drawings", "Export drawings (PDF/DWG/DXF/PNG)",
                "Export drawings to PDF, DWG, DXF or PNG (1-" + TeklaDrawingExport.MaxDrawings + " per call, by drawing_id from tekla_list_drawings). " +
                "The Open API cannot do this in Tekla 2026, so the server drives Tekla's own Document manager > Print / Export with a temporary macro " +
                "(5-10 s per drawing, over 30 s for a large GA sheet; Tekla's Document manager and dialogs open briefly, and they remember the folder and options used). " +
                "Each file is identified by the drawing's plot file name (Tekla's naming); the Document manager row order is not predictable, so wrong rows are retried and their files deleted; the Educational license adds a watermark to PDFs. No drawing may be open in the editor." + Folder,
                S.Object(new JObject
                {
                    ["folder_name"] = S.String("Output folder name without path, e.g. \"issue_01\" (created as \"drawings_<name>\")."),
                    ["output_dir"] = OutputDir(),
                    ["drawing_ids"] = S.Array(S.String("drawing_id"), "Drawings to export (1-" + TeklaDrawingExport.MaxDrawings + ")."),
                    ["format"] = S.String("pdf (default), dwg, dxf or png (PDF first, then each page as PNG with Windows' PDF renderer; the PDF is kept).", new[] { "pdf", "dwg", "dxf", "png" }),
                    ["image_width_px"] = S.Integer("png: image width in pixels, " + MinPngWidth + "-" + MaxPngWidth + ". Default " + DefaultPngWidth + ".", MinPngWidth, MaxPngWidth),
                    ["include_images"] = S.Boolean("png: also return the PNGs as images in the result (at most " + MaxImages + ", each up to " + MaxImageBytes / 1000000.0 + " MB). Default true."),
                    ["settings"] = S.String("DWG/DXF settings file name (*.dwgsetting, e.g. \"Standard\"; an unknown name returns the list). Not for pdf. Its file name prefix and suffix are kept, and the file version is checked; layer rules and other options cannot be checked. " +
                        "Without it Tekla's last used settings apply, and if those have a prefix or suffix the files cannot be identified, so give a name.")
                }, "folder_name", "drawing_ids"),
                "export_drawings", "folder_name", "drawings_",
                DrawingSummary,
                a => TimeSpan.FromSeconds(Math.Min(1800, 300 * Math.Max(1, (a["drawing_ids"] as JArray)?.Count ?? 1))));
            drawings.MapArgs = a =>
            {
                var m = (JObject)a.DeepClone();
                m.Remove("image_width_px"); m.Remove("include_images");
                if ((string)a["format"] == "png") m["format"] = "pdf";
                else if (a["image_width_px"] != null || a["include_images"] != null) throw new TeklaException("invalid_arguments", "image_width_px and include_images are only for format png.");
                return m;
            };
            drawings.After = (a, r) => (string)a["format"] == "png" ? DrawingPngs(a, r) : ToolResult.Ok(DrawingSummary(r), r);   // the PNGs are returned to the client as images
            yield return drawings;
        }

        internal const int MinPngWidth = 200, MaxPngWidth = 8000, DefaultPngWidth = 2000, MaxImages = 5;
        // shortcut: fixed cap below the 5 MB image limit of the Claude API; larger PNGs are only saved, not returned. Raise it if clients accept more.
        internal const int MaxImageBytes = 3750000;

        internal static string DrawingSummary(JObject r) =>
            "Exported " + ((JArray)r["drawings"]).Count + " drawing(s) to " + ((string)r["format"]).ToUpperInvariant() + ": " + r["file_count"] + " file(s) in " + r["folder"] +
            ((bool)r["ok"] ? "." : ". WARNING: " + r["warning"]) + (r["settings_check"] != null ? " " + r["settings_check"] : "");

        /// <summary>format png: the worker wrote PDFs; convert them in a child process (PdfImages) and attach the PNGs.</summary>
        private static ToolResult DrawingPngs(JObject a, JObject r)
        {
            int width = (int?)a["image_width_px"] ?? DefaultPngWidth;
            string folder = (string)r["folder"];
            List<string> pngs;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try { pngs = PdfImages.ConvertFolder(System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName, folder, width, TimeSpan.FromSeconds(120)); }
            catch (Exception ex) when (ex is InvalidOperationException || ex is TimeoutException)
            {
                r["png_error"] = ex.Message;
                return ToolResult.Ok(DrawingSummary(r) + " PNG conversion FAILED: " + ex.Message + " The PDFs are kept.", r);
            }
            r["format"] = "png";
            r["png_files"] = new JArray(pngs.Select(f => new JObject { ["file"] = f, ["bytes"] = new FileInfo(f).Length }));
            r["png_width_px"] = width; r["png_ms"] = sw.ElapsedMilliseconds;
            var result = ToolResult.Ok("Exported " + ((JArray)r["drawings"]).Count + " drawing(s) to PDF and " + pngs.Count + " PNG page(s) (" + width + " px wide) in " + folder +
                                       ((bool)r["ok"] ? "." : ". WARNING: " + r["warning"]), r);
            if ((bool?)a["include_images"] ?? true)
            {
                var skipped = new JArray();
                foreach (var f in pngs)
                {
                    var bytes = File.ReadAllBytes(f);
                    if (result.Images.Count >= MaxImages || bytes.Length > MaxImageBytes) { skipped.Add(Path.GetFileName(f)); continue; }
                    result.Images.Add(Convert.ToBase64String(bytes));
                }
                r["images_returned"] = result.Images.Count;
                if (skipped.Count > 0) r["images_not_returned"] = skipped;
            }
            return result;
        }
    }
}




