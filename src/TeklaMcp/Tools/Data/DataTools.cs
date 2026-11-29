using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using TeklaMcp.Tekla;
using S = TeklaMcp.Core.SchemaBuilder;

namespace TeklaMcp.Tools.Data
{
    /// <summary>Phase 2 data tools (PLAN §4 "Data"): quantity summary, export, Tekla report.</summary>
    internal static class DataTools
    {
        public static IEnumerable<ITool> Create(TeklaWorker w, Settings settings)
        {
            yield return new QuantityTool(w, settings);
            yield return new ExportTool(w, settings);
            yield return new WorkerTool(w, "tekla_run_report", "Run Tekla report",
                "Run a Tekla report template (e.g. \"Part List\", \"Material List\", \"Part List.xls\") for the whole model or the current selection. " +
                "The file is written to the model's Reports folder or to output_dir (never overwrites); text output is previewed. An unknown template name returns the list of available templates.",
                S.Object(new JObject
                {
                    ["template"] = S.String("Report template name without .rpt."),
                    ["file_name"] = S.String("Output file name (no folders). Default: <template>_<timestamp>.xsr"),
                    ["output_dir"] = S.String(TableExport.OutputDirText + " Default: the model's Reports folder."),
                    ["selected"] = S.Boolean("true = only selected objects. Default false (all)."),
                    ["title1"] = S.String("Report title 1"), ["title2"] = S.String("Report title 2"), ["title3"] = S.String("Report title 3")
                }, "template"),
                "run_report", a => ReportArgs(settings, a),
                r => (bool)r["exists"] ? "Report written: " + r["path"] + (r["line_count"] != null ? " (" + r["line_count"] + " lines)" : "") : "Tekla did not create the report file (" + r["path"] + ").");
        }

        internal static JObject ReportArgs(Settings settings, JObject a)
        {
            if (string.IsNullOrWhiteSpace((string)a["output_dir"])) return a;
            try { return ObjectFilter.Merge(a, new JObject { ["output_dir"] = TableExport.ResolveDir(settings, (string)a["output_dir"]) }); }
            catch (ArgumentException ex) { throw new TeklaException("invalid_file", ex.Message); }
        }

        /// <summary>Rows with quantities for the filter (no paging).</summary>
        internal static List<JObject> Rows(TeklaWorker w, JObject args)
        {
            var q = ObjectFilter.Merge(ObjectFilter.ToWorker(args), new JObject { ["include_quantities"] = true });
            return ((JArray)w.Call("query", q)["items"]).OfType<JObject>().ToList();
        }

        internal static JObject QueryEcho(JObject args)
        {
            var e = new JObject();
            foreach (var k in new[] { "types", "profile", "material", "name", "class", "phase", "uda", "selection", "bbox" })
                if (args[k] != null) e[k] = args[k].DeepClone();
            return e;
        }
    }

    internal sealed class QuantityTool : IReadTool
    {
        private const int MaxGroups = 500;
        private readonly TeklaWorker _w;
        private readonly Settings _settings;
        public QuantityTool(TeklaWorker w, Settings settings) { _w = w; _settings = settings; }

        private static readonly string[] Faces = { "top", "bottom", "side" };

        public string Name => "tekla_quantity_summary";
        public string Title => "Quantity summary";
        public string Description =>
            "Sum quantities of filtered objects grouped by chosen fields: object_count, bar_count (rebar), total_length_mm, total_weight_kg, total_area_mm2, total_volume_mm3, plus a grand total. " +
            "Values come from Tekla report properties WEIGHT, LENGTH, AREA, VOLUME. Default: all parts grouped by report_profile and material, " +
            "which matches Tekla's Material List report (report_profile = Tekla PROFILE report property, e.g. \"250x500\"; profile = the entered profile, e.g. \"500*250\"). " +
            "For reinforcement use types [\"rebar\"] (profile = bar size, material = grade). " +
            "rc_quantities=true adds, for parts: concrete_volume_mm3, formwork_top/bottom/side_mm2 (global directions, full faces: contact with other parts is NOT deducted), " +
            "rebar_weight_kg and rebar_bar_count of the rebar in the parts, and concrete_overlaps (volume counted more than once; NOT deducted). " +
            "Formwork on skewed, sloped or opened faces has not been checked. floors groups parts by the level of their top.";
        public ToolLevel Level => ToolLevel.Read;
        public JObject InputSchema => S.Object(ObjectFilter.Merge(ObjectFilter.Properties(), new JObject
        {
            ["group_by"] = S.Array(S.String("Group field", Quantity.GroupFields), "Fields to group by. Default [\"report_profile\",\"material\"]. \"floor\" needs floors."),
            ["rc_quantities"] = S.Boolean("Add concrete volume, formwork, rebar and concrete overlaps. Default false."),
            ["formwork_faces"] = S.Array(S.String("Face", Faces), "Formwork faces to add up as formwork_selected_mm2 (needs rc_quantities). Which faces need formwork is your choice."),
            ["floors"] = S.Array(S.Object(new JObject
            {
                ["name"] = S.String("Floor name."), ["min_mm"] = S.Number("Lowest top level, global z in mm (included)."), ["max_mm"] = S.Number("Highest top level, global z in mm (not included).")
            }, "name", "min_mm", "max_mm"), "Floors for group_by \"floor\": a part belongs to the floor with min_mm <= top of the part < max_mm. Ranges must not overlap; other parts are \"" + RcChecks.NoFloor + "\".")
        }));

        public ToolResult Execute(JObject args)
        {
            var groupBy = args["group_by"]?.Values<string>().ToList() ?? new List<string>();
            if (groupBy.Count == 0) groupBy = new List<string> { "report_profile", "material" };
            bool rc = (bool?)args["rc_quantities"] ?? false;
            var faces = args["formwork_faces"]?.Values<string>().Distinct().ToList();
            if (faces != null && !rc) return ToolResult.Fail("invalid_arguments", "formwork_faces needs rc_quantities=true.");
            if (groupBy.Contains("floor") != (args["floors"] != null)) return ToolResult.Fail("invalid_arguments", "Use floors together with group_by \"floor\".");
            List<RcChecks.Floor> floors = null;
            try { if (args["floors"] is JArray fa) floors = RcChecks.ParseFloors(fa); }
            catch (ArgumentException ex) { return ToolResult.Fail("invalid_arguments", ex.Message); }

            var answer = _w.Call("query", ObjectFilter.Merge(ObjectFilter.ToWorker(args), new JObject
            {
                ["include_quantities"] = true, ["rc"] = rc, ["top_level"] = floors != null, ["wait_seconds"] = Math.Max(5, _settings.TeklaTimeoutSeconds - 5)
            }));
            var rows = ((JArray)answer["items"]).OfType<JObject>().ToList();
            foreach (var row in rows)
            {
                if (floors != null) row["floor"] = RcChecks.FloorOf((double?)row["top_mm"], floors);
                if (faces != null) row["formwork_selected_mm2"] = faces.Sum(f => (double?)row["formwork_" + f + "_mm2"] ?? 0);
            }
            var s = Quantity.Summarize(rows, groupBy, rc ? Quantity.RcFields.Where(f => faces != null || f != "formwork_selected_mm2").ToList() : null);
            if (rc)
            {
                foreach (var k in new[] { "concrete_parts", "concrete_parts_without_formwork", "concrete_overlaps" }) s[k] = answer[k];
                s["rc_notes"] = new JArray(
                    "Formwork is the full face area of each concrete part; faces in contact with other parts are not deducted.",
                    "concrete_overlaps is not deducted from any volume. It covers the concrete parts in this query only; where three parts overlap, sum_of_pair_overlaps_mm3 counts that volume more than once.");
                if (faces != null) s["formwork_faces"] = new JArray(faces);
            }
            var groups = (JArray)s["groups"];
            s["group_count"] = groups.Count;
            if (groups.Count > MaxGroups)
            {
                s["groups"] = new JArray(groups.Take(MaxGroups));
                s["note"] = "Only the first " + MaxGroups + " groups are shown; use tekla_export_data for the full list.";
            }
            s["query"] = DataTools.QueryEcho(args);
            var t = (JObject)s["total"];
            return ToolResult.Ok("Total " + t["object_count"] + " object(s) in " + groups.Count + " group(s): weight " + t["total_weight_kg"] + " kg, length " + t["total_length_mm"] + " mm.", s);
        }
    }

    internal sealed class ExportTool : IReadTool
    {
        private readonly TeklaWorker _w;
        private readonly Settings _settings;
        public ExportTool(TeklaWorker w, Settings settings) { _w = w; _settings = settings; }

        private static readonly string[] Kinds = { "part_list", "assembly_list", "material_list", "boq", "rebar_schedule", "drawing_list" };
        private static readonly string[] DrawingColumns = { "drawing_id", "type", "mark", "name", "title1", "title2", "title3", "up_to_date_status", "up_to_date", "issued", "issued_but_modified", "ready_for_issue", "locked", "frozen", "created", "modified", "sheet_width_mm", "sheet_height_mm" };
        private static readonly string[] PartColumns = { "guid", "id", "type", "assembly_pos", "part_pos", "name", "profile", "report_profile", "material", "class", "phase", "length_mm", "weight_kg", "area_mm2", "volume_mm3", "number_of_bars" };
        private static readonly string[] AssemblyColumns = { "guid", "id", "assembly_pos", "name", "material", "phase", "main_part_guid", "length_mm", "weight_kg", "area_mm2", "volume_mm3" };
        private static readonly string[] SumColumns = { "object_count", "bar_count", "total_length_mm", "total_weight_kg", "total_area_mm2", "total_volume_mm3" };

        public string Name => "tekla_export_data";
        public string Title => "Export data to file";
        public string Description =>
            "Export a part list, assembly list, material list (grouped by material) or BOQ (grouped by report_profile + material, as in Tekla's Material List) of filtered objects to CSV, XLSX or JSON. " +
            "rebar_schedule: one row per rebar mark, grade, size, shape, bar length and father part mark, with Tekla's bending dimensions (dim_a_mm, ...), number of bars, lengths, weight and father part (part_mark, part_name, part_count); " +
            "the filter applies to the rebar (types is ignored), and shapes without dimensions (e.g. 99) are left empty with a note. drawing_list: all drawings (no object filter). " +
            "Files go to output_dir or the export folder (settings.json exportDir, default Documents\\TeklaMcp\\exports); an existing file is never overwritten. " +
            "Units: mm, kg, mm2, mm3. Creates a file only; the model is not changed.";
        public ToolLevel Level => ToolLevel.Read;
        public JObject InputSchema => S.Object(ObjectFilter.Merge(ObjectFilter.Properties(), new JObject
        {
            ["kind"] = S.String("What to export.", Kinds),
            ["format"] = S.String("File format.", TableExport.Formats),
            ["file_name"] = S.String("File name without folders; extension is added if missing."),
            ["output_dir"] = S.String(TableExport.OutputDirText + " Default: exportDir.")
        }), "kind", "format", "file_name");

        public ToolResult Execute(JObject args)
        {
            string kind = (string)args["kind"], format = (string)args["format"];
            string path;
            try { path = TableExport.ResolvePath(TableExport.ResolveDir(_settings, (string)args["output_dir"]), (string)args["file_name"], format); }
            catch (ArgumentException ex) { return ToolResult.Fail("invalid_file", ex.Message); }

            if (kind == "drawing_list")
            {
                if (DataTools.QueryEcho(args).Count > 0) return ToolResult.Fail("invalid_arguments", "drawing_list does not use object filters.");
                var drawings = ((JArray)_w.Call("drawings", new JObject { ["limit"] = int.MaxValue })["items"]).OfType<JObject>().ToList();
                foreach (var d in drawings)
                    if (d["sheet_size_mm"] is JArray size && size.Count == 2) { d["sheet_width_mm"] = size[0].DeepClone(); d["sheet_height_mm"] = size[1].DeepClone(); }
                return Save(path, kind, format, args, DrawingColumns, drawings, drawings.Count);
            }
            if (kind == "rebar_schedule")
            {
                args = ObjectFilter.Merge(args, new JObject { ["types"] = new JArray("rebar") });
                var r = _w.Call("rebar_schedule", ObjectFilter.ToWorker(args));
                return Save(path, kind, format, args, r["columns"].Values<string>().ToList(), ((JArray)r["rows"]).OfType<JObject>().ToList(), (int)r["bar_objects"]);
            }
            if (kind == "assembly_list") args = ObjectFilter.Merge(args, new JObject { ["types"] = new JArray("assembly") });
            var rows = DataTools.Rows(_w, args);
            IList<string> columns; IList<JObject> table;
            switch (kind)
            {
                case "part_list": columns = PartColumns; table = rows; break;
                case "assembly_list": columns = AssemblyColumns; table = rows; break;
                case "material_list": columns = new[] { "material" }.Concat(SumColumns).ToList(); table = Groups(rows, "material"); break;
                default: columns = new[] { "report_profile", "material" }.Concat(SumColumns).ToList(); table = Groups(rows, "report_profile", "material"); break;
            }
            return Save(path, kind, format, args, columns, table, rows.Count);
        }

        private static ToolResult Save(string path, string kind, string format, JObject args, IList<string> columns, IList<JObject> table, int sourceCount)
        {
            var meta = new JObject
            {
                ["kind"] = kind, ["created"] = DateTimeOffset.Now.ToString("o"), ["query"] = DataTools.QueryEcho(args),
                ["units"] = new JObject { ["length"] = "mm", ["weight"] = "kg", ["area"] = "mm2", ["volume"] = "mm3" }
            };
            try { TableExport.Write(path, format, columns, table, meta); }
            catch (ArgumentException ex) { return ToolResult.Fail("invalid_file", ex.Message); }
            return ToolResult.Ok("Exported " + table.Count + " row(s) to " + path, new JObject
            {
                ["path"] = path, ["kind"] = kind, ["format"] = format, ["row_count"] = table.Count, ["source_object_count"] = sourceCount, ["columns"] = new JArray(columns)
            });
        }

        private static IList<JObject> Groups(List<JObject> rows, params string[] by) =>
            ((JArray)Quantity.Summarize(rows, by)["groups"]).OfType<JObject>().ToList();
    }
}
