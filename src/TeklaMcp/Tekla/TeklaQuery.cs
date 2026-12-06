using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using T3D = Tekla.Structures.Geometry3d;
using TSM = Tekla.Structures.Model;

namespace TeklaMcp.Tekla
{
    /// <summary>
    /// Read-only Tekla queries for the worker process. Coordinates are returned in the GLOBAL system
    /// (the work plane is switched to global during each query and restored afterwards).
    /// Units: mm, kg, mm2, mm3 (values as the Open API returns them; verified in Phase 2 probe).
    /// </summary>
    internal sealed class TeklaQuery
    {
        private readonly TeklaSession _session;
        public TeklaQuery(TeklaSession session) { _session = session; }

        private static readonly Dictionary<string, Type> TypeMap = new Dictionary<string, Type>
        {
            ["part"] = typeof(TSM.Part), ["beam"] = typeof(TSM.Beam), ["polybeam"] = typeof(TSM.PolyBeam),
            ["contour_plate"] = typeof(TSM.ContourPlate), ["bolt"] = typeof(TSM.BoltGroup), ["weld"] = typeof(TSM.BaseWeld),
            ["rebar"] = typeof(TSM.Reinforcement), ["rebar_set"] = typeof(TSM.RebarSet), ["assembly"] = typeof(TSM.Assembly),
            ["component"] = typeof(TSM.BaseComponent), ["grid"] = typeof(TSM.Grid), ["grid_plane"] = typeof(TSM.GridPlane),
        };

        // ---------- ops ----------

        /// <summary>args: types[], filter{}, selection, bbox{min,max}, offset, limit (null = all), include_quantities, top_level, rc, wait_seconds (rc: time limit for the overlap check)</summary>
        public JObject Query(JObject a)
        {
            var m = _session.RequireModel();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            return InGlobal(m, () =>
            {
                bool qty = (bool?)a["include_quantities"] ?? false;
                int offset = (int?)a["offset"] ?? 0;
                int? limit = (int?)a["limit"];
                var filter = a["filter"] as JObject ?? new JObject();
                int total = 0;
                var page = new List<(JObject row, TSM.ModelObject obj)>();
                foreach (var o in Enumerate(m, a))
                {
                    var row = Brief(o);
                    if (!Matches(o, row, filter)) continue;
                    total++;
                    if (total <= offset || (limit.HasValue && page.Count >= limit.Value)) continue;
                    page.Add((row, o));
                }
                if (qty) AddQuantitiesBulk(m, page);
                foreach (var (row, o) in page.Where(p => p.obj is TSM.RebarSet || p.obj is TSM.Reinforcement))   // report 0.4.5 item 4
                    if (TeklaWrite.Box(o) is var b && b != null) row["bounding_box_mm"] = new JObject { ["min"] = P(b.Value.min), ["max"] = P(b.Value.max) };
                if ((bool?)a["top_level"] ?? false)
                {
                    var parts = page.Where(p => p.obj is TSM.Part).ToList();
                    var tops = BulkDoubles(m, parts, "TOP_LEVEL_GLOBAL_UNFORMATTED");
                    for (int i = 0; i < parts.Count; i++)
                        parts[i].row["top_mm"] = tops[i] ?? throw new TeklaException("tekla_error", "Tekla gives no top level for part " + parts[i].row["guid"] + ".");
                }
                var result = new JObject { ["total"] = total, ["offset"] = offset };
                if ((bool?)a["rc"] ?? false)
                {
                    var concrete = TeklaRc.AddQuantities(m, page, out int withoutFormwork);
                    result["concrete_parts"] = concrete.Count;
                    result["concrete_parts_without_formwork"] = withoutFormwork;
                    var overlaps = TeklaRc.Overlaps(concrete, TeklaRc.DefaultMinOverlap, clock, Math.Max(5, (int?)a["wait_seconds"] ?? 55));
                    overlaps.Remove("pairs");
                    result["concrete_overlaps"] = overlaps;
                }
                result["items"] = new JArray(page.Select(p => p.row));
                return result;
            });
        }

        /// <summary>args: guids[], report_properties[]</summary>
        public JObject Get(JObject a)
        {
            var m = _session.RequireModel();
            return InGlobal(m, () =>
            {
                var (found, missing) = Fetch(m, a["guids"]);
                var names = a["report_properties"]?.Values<string>().ToList() ?? new List<string>();
                var clock = System.Diagnostics.Stopwatch.StartNew();   // from_bars stops after TeklaText.MaxFromBarsSeconds
                var items = new JArray();
                foreach (var o in found)
                {
                    var row = Brief(o);
                    AddQuantities(o, row);
                    AddGeometry(o, row);
                    var uda = new Hashtable();
                    if (o.GetAllUserProperties(ref uda) && uda.Count > 0)
                        row["user_properties"] = new JObject(uda.Keys.Cast<object>().OrderBy(k => k.ToString()).Select(k => new JProperty(k.ToString(), JToken.FromObject(uda[k] ?? ""))));
                    if (names.Count > 0) { var rv = ReportValues(o, names); row["report_properties"] = rv; if (FromBars(o, rv, clock) is JObject fb) row["report_properties_from_bars"] = fb; }
                    items.Add(row);
                }
                return new JObject { ["items"] = items, ["not_found"] = new JArray(missing) };
            });
        }

        /// <summary>args: guids[], names[]</summary>
        public JObject ReportProperties(JObject a)
        {
            var m = _session.RequireModel();
            var (found, missing) = Fetch(m, a["guids"]);
            var names = a["names"].Values<string>().ToList();
            var items = new JArray(found.Select(o => new JObject
            {
                ["guid"] = o.Identifier.GUID.ToString(), ["id"] = o.Identifier.ID, ["type"] = o.GetType().Name,
                ["values"] = ReportValues(o, names)
            }));
            var clock = System.Diagnostics.Stopwatch.StartNew();   // from_bars stops after TeklaText.MaxFromBarsSeconds
            foreach (var (o, row) in found.Zip(items.OfType<JObject>(), (o, row) => (o, row))) if (FromBars(o, (JObject)row["values"], clock) is JObject fb) row["from_bars"] = fb;
            return new JObject { ["items"] = items, ["not_found"] = new JArray(missing) };
        }

        /// <summary>args: guids[] — changes the selection in the Tekla UI only.</summary>
        public JObject Select(JObject a)
        {
            var m = _session.RequireModel();
            var (found, missing) = Fetch(m, a["guids"]);
            bool ok = new TSM.UI.ModelObjectSelector().Select(new ArrayList(found));
            return new JObject { ["selected"] = ok ? found.Count : 0, ["select_ok"] = ok, ["not_found"] = new JArray(missing) };
        }

        /// <summary>args: guid (assembly, part or rebar)</summary>
        public JObject Assembly(JObject a)
        {
            var m = _session.RequireModel();
            return InGlobal(m, () =>
            {
                var (found, missing) = Fetch(m, new JArray(a["guid"]));
                if (found.Count == 0) throw new TeklaException("not_found", "Object not found: " + a["guid"]);
                var o = found[0];
                TSM.Assembly asm = o as TSM.Assembly ?? (o as TSM.Part)?.GetAssembly() ?? (o as TSM.Reinforcement)?.GetAssembly();
                if (asm == null) throw new TeklaException("no_assembly", "Object has no assembly: " + o.GetType().Name);

                var main = asm.GetMainPart() as TSM.ModelObject;
                var parts = new List<TSM.Part>();
                if (main is TSM.Part mp) parts.Add(mp);
                var secondaries = new JArray();
                foreach (var s in asm.GetSecondaries().OfType<TSM.ModelObject>())
                {
                    var row = Brief(s); AddQuantities(s, row); secondaries.Add(row);
                    if (s is TSM.Part sp) parts.Add(sp);
                }
                var bolts = new Dictionary<Guid, JObject>(); var welds = new Dictionary<Guid, JObject>();
                int rebarCount = 0; double rebarKg = 0;
                foreach (var p in parts)
                {
                    foreach (var b in Each(p.GetBolts())) if (!bolts.ContainsKey(b.Identifier.GUID)) bolts[b.Identifier.GUID] = Brief(b);
                    foreach (var w in Each(p.GetWelds())) if (!welds.ContainsKey(w.Identifier.GUID)) welds[w.Identifier.GUID] = Brief(w);
                    foreach (var r in Each(p.GetReinforcements())) { rebarCount++; double kg = 0; if (r.GetReportProperty("WEIGHT_TOTAL", ref kg)) rebarKg += kg; }
                }
                var asmRow = Brief(asm); AddQuantities(asm, asmRow);
                JObject mainRow = null; if (main != null) { mainRow = Brief(main); AddQuantities(main, mainRow); }
                return new JObject
                {
                    ["assembly"] = asmRow,
                    ["main_part"] = mainRow,
                    ["secondaries"] = secondaries,
                    ["sub_assemblies"] = new JArray(asm.GetSubAssemblies().OfType<TSM.ModelObject>().Select(Brief)),
                    ["bolts"] = new JArray(bolts.Values),
                    ["welds"] = new JArray(welds.Values),
                    ["reinforcement"] = new JObject { ["object_count"] = rebarCount, ["total_weight_kg"] = Math.Round(rebarKg, 3) }
                };
            });
        }

        public JObject Grids(JObject a)
        {
            var m = _session.RequireModel();
            return InGlobal(m, () =>
            {
                var sel = m.GetModelObjectSelector();
                var planes = Each(sel.GetAllObjectsWithType(new[] { typeof(TSM.GridPlane) })).OfType<TSM.GridPlane>().ToList();
                var grids = new JArray();
                foreach (var g in Each(sel.GetAllObjectsWithType(new[] { typeof(TSM.Grid) })).OfType<TSM.Grid>())
                {
                    var row = Brief(g);
                    row["planes"] = new JArray(planes.Where(p => p.Parent != null && p.Parent.Identifier.GUID == g.Identifier.GUID)
                        .Select(PlaneRow)
                        .OrderBy(p => (string)p["axis"]).ThenBy(p => (double?)p["coordinate_mm"] ?? 0));
                    grids.Add(row);
                }
                return new JObject { ["grids"] = grids };
            });
        }

        public JObject Workplane(JObject a)
        {
            var m = _session.RequireModel();
            var mx = m.GetWorkPlaneHandler().GetCurrentTransformationPlane().TransformationMatrixToGlobal;
            JArray Row(int r) => new JArray(R(mx[r, 0]), R(mx[r, 1]), R(mx[r, 2]));
            bool global = true;
            for (int r = 0; r < 4; r++) for (int c = 0; c < 3; c++) if (Math.Abs(mx[r, c] - (r == c ? 1 : 0)) > 1e-9) global = false;
            return new JObject
            {
                ["is_global"] = global,
                ["origin_mm"] = Row(3), ["axis_x"] = Row(0), ["axis_y"] = Row(1), ["axis_z"] = Row(2),
                ["note"] = "Work plane expressed in global coordinates (origin in mm, axes as unit vectors). Other tekla_* tools always use global coordinates."
            };
        }

        /// <summary>args: kind (profile|material|bolt|rebar), filter, offset, limit</summary>
        public JObject Catalog(JObject a)
        {
            _session.RequireModel();
            string kind = (string)a["kind"], filter = (string)a["filter"];
            int offset = (int?)a["offset"] ?? 0, limit = (int?)a["limit"] ?? 100;
            var rows = CatalogRows(kind);
            var matched = rows.Where(r => Wildcard.IsMatch((string)r["name"], filter)).ToList();
            return new JObject
            {
                ["kind"] = kind, ["total"] = matched.Count, ["offset"] = offset,
                ["items"] = new JArray(matched.Skip(offset).Take(limit).Select(r => r.DeepClone()))
            };
        }

        // shortcut: catalog lists are cached for the life of this worker (a Tekla restart replaces the worker); catalog edits made in Tekla meanwhile are not seen.
        private readonly Dictionary<string, List<JObject>> _catalogCache = new Dictionary<string, List<JObject>>();

        private List<string> _parametricPrefixes;

        /// <summary>Parametric profile prefixes from the catalog ("" = plain numeric, e.g. "500*250"). Cached like CatalogRows.</summary>
        internal List<string> ParametricPrefixes()
        {
            if (_parametricPrefixes != null) return _parametricPrefixes;
            var list = new List<string>();
            var pe = new global::Tekla.Structures.Catalogs.CatalogHandler().GetParametricProfileItems();
            while (pe.MoveNext()) if (pe.Current is global::Tekla.Structures.Catalogs.ParametricProfileItem pp) list.Add(pp.ProfilePrefix ?? "");
            return _parametricPrefixes = list.Distinct().ToList();
        }

        /// <summary>Folders Tekla searches for attribute files: model attributes, then XS_PROJECT, XS_FIRM, XS_SYSTEM.</summary>
        internal static List<string> AttributeDirs(TSM.Model m)
        {
            var dirs = new List<string> { Path.Combine(m.GetInfo().ModelPath, "attributes") };
            foreach (var opt in new[] { "XS_PROJECT", "XS_FIRM", "XS_SYSTEM" })
            {
                string v = null;
                global::Tekla.Structures.TeklaStructuresSettings.GetAdvancedOption(opt, ref v);
                if (!string.IsNullOrEmpty(v)) dirs.AddRange(v.Split(';').Select(d => d.Trim()).Where(d => d.Length > 0));
            }
            return dirs;
        }

        internal bool IsConcrete(string material) =>
            CatalogRows("material").Any(r => string.Equals((string)r["name"], material, StringComparison.OrdinalIgnoreCase) && (string)r["material_type"] == "MATERIAL_CONCRETE");

        internal List<JObject> CatalogRows(string kind)
        {
            if (_catalogCache.TryGetValue(kind ?? "", out var cached)) return cached;
            var cat = new global::Tekla.Structures.Catalogs.CatalogHandler();
            if (!cat.GetConnectionStatus()) throw new TeklaException("not_connected", "Catalog is not available.");
            var rows = new List<JObject>();
            switch (kind)
            {
                case "profile":
                    var pe = cat.GetLibraryProfileItems();
                    while (pe.MoveNext()) if (pe.Current is global::Tekla.Structures.Catalogs.LibraryProfileItem lp)
                        rows.Add(new JObject { ["name"] = lp.ProfileName, ["profile_type"] = lp.ProfileItemType.ToString() });
                    break;
                case "material":
                    var me = cat.GetMaterialItems();
                    while (me.MoveNext()) rows.Add(new JObject
                    {
                        ["name"] = me.Current.MaterialName, ["material_type"] = me.Current.Type.ToString(),
                        ["profile_density_kg_m3"] = me.Current.ProfileDensity, ["plate_density_kg_m3"] = me.Current.PlateDensity
                    });
                    break;
                case "bolt":
                    var be = cat.GetBoltItems();
                    while (be.MoveNext()) rows.Add(new JObject
                    {
                        ["name"] = be.Current.Standard + " M" + be.Current.Size, ["standard"] = be.Current.Standard, ["size_mm"] = be.Current.Size,
                        ["lengths_mm"] = new JArray(be.Current.Lengths ?? new List<double>())
                    });
                    break;
                case "rebar":
                    var re = cat.GetRebarItems();
                    while (re.MoveNext()) rows.Add(new JObject
                    {
                        ["name"] = re.Current.Grade + " " + re.Current.Size, ["grade"] = re.Current.Grade, ["size"] = re.Current.Size, ["usage"] = re.Current.Usage,
                        ["nominal_diameter_mm"] = re.Current.NominalDiameter, ["actual_diameter_mm"] = re.Current.ActualDiameter, ["bend_radius_mm"] = re.Current.BendRadius, ["weight_kg_m"] = re.Current.WeightPerLenght, ["area_mm2"] = re.Current.CrossSectionArea
                    });
                    break;
                case "mesh":
                    var mi = cat.GetMeshItems();
                    while (mi.MoveNext()) rows.Add(new JObject
                    {
                        ["name"] = mi.Current.Name, ["grade"] = mi.Current.Grade,
                        ["longitudinal_size"] = mi.Current.DiameterLongitudinal, ["longitudinal_spacing_mm"] = mi.Current.DistanceLongitudinal,
                        ["cross_size"] = mi.Current.DiameterCross, ["cross_spacing_mm"] = mi.Current.DistanceCross,
                        ["length_mm"] = mi.Current.Length, ["width_mm"] = mi.Current.Width,
                        ["left_overhang_longitudinal_mm"] = mi.Current.LeftOverhangLongitudinal, ["right_overhang_longitudinal_mm"] = mi.Current.RightOverhangLongitudinal,
                        ["left_overhang_cross_mm"] = mi.Current.LeftOverhangCross, ["right_overhang_cross_mm"] = mi.Current.RightOverhangCross
                    });
                    break;
                case "component":
                    // system items have an empty Name; the name is in UIName ("End plate (144)")
                    var files = AttributeDirs(_session.RequireModel()).Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d))
                        .GroupBy(f => Path.GetExtension(f).TrimStart('.'), StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.Select(Path.GetFileNameWithoutExtension).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList(), StringComparer.OrdinalIgnoreCase);
                    var ce = cat.GetComponentItems();
                    while (ce.MoveNext())
                    {
                        var ci = (global::Tekla.Structures.Catalogs.ComponentItem)ce.Current;
                        string ext = ci.AttributeFileExtension ?? "";
                        rows.Add(new JObject
                        {
                            ["name"] = string.IsNullOrEmpty(ci.UIName) ? ci.Name : ci.UIName, ["component_name"] = ci.Name, ["number"] = ci.Number,
                            ["type"] = ci.Type.ToString().ToLowerInvariant(), ["attribute_file_extension"] = ext,
                            ["attribute_files"] = new JArray(files.TryGetValue(ext, out var fl) ? fl : new List<string>())
                        });
                    }
                    break;
                default: throw new TeklaException("invalid_kind", "kind must be profile, material, bolt, rebar, mesh or component.");
            }
            _catalogCache[kind] = rows;
            return rows;
        }

        /// <summary>args: template, file_name, output_dir (checked by the server), selected, title1..3. Default folder: the model's Reports folder; never overwrites.</summary>
        public JObject RunReport(JObject a)
        {
            var m = _session.RequireModel();
            string template = ((string)a["template"] ?? "").Trim();
            if (template.EndsWith(".rpt", StringComparison.OrdinalIgnoreCase)) template = template.Substring(0, template.Length - 4);
            var available = ReportTemplates(m);
            if (!available.Contains(template, StringComparer.OrdinalIgnoreCase))
                throw new TeklaException("unknown_template", "Report template not found: '" + template + "'. Available: " + string.Join(", ", available));

            string outputDir = (string)a["output_dir"];
            string reportsDir = string.IsNullOrWhiteSpace(outputDir) ? Path.Combine(m.GetInfo().ModelPath, "Reports") : outputDir;
            string defaultExt = template.EndsWith(".xls", StringComparison.OrdinalIgnoreCase) ? "" : ".xsr";
            string name = (string)a["file_name"];
            if (string.IsNullOrWhiteSpace(name)) name = template + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + defaultExt;
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name != Path.GetFileName(name))
                throw new TeklaException("invalid_file_name", "file_name must be a plain file name without folders.");
            string path = Path.Combine(reportsDir, name);
            if (File.Exists(path)) throw new TeklaException("file_exists", "File already exists (not overwritten): " + path);

            if (!string.IsNullOrWhiteSpace(outputDir)) Directory.CreateDirectory(reportsDir);
            bool selected = (bool?)a["selected"] ?? false;
            string t1 = (string)a["title1"] ?? "", t2 = (string)a["title2"] ?? "", t3 = (string)a["title3"] ?? "";
            bool ok = selected
                ? TSM.Operations.Operation.CreateReportFromSelected(template, path, t1, t2, t3)
                : TSM.Operations.Operation.CreateReportFromAll(template, path, t1, t2, t3);
            var r = new JObject { ["template"] = template, ["scope"] = selected ? "selected" : "all", ["create_ok"] = ok, ["path"] = path, ["exists"] = File.Exists(path) };
            if (File.Exists(path))
            {
                var info = new FileInfo(path); r["size_bytes"] = info.Length;
                var bytes = File.ReadAllBytes(path);
                bool text = !bytes.Take(4096).Contains((byte)0);
                if (text)
                {
                    var lines = File.ReadAllLines(path);
                    r["line_count"] = lines.Length;
                    r["preview"] = string.Join("\n", lines.Take(80));
                }
            }
            return r;
        }

        // ---------- helpers ----------

        internal static T InGlobal<T>(TSM.Model m, Func<T> f)
        {
            var h = m.GetWorkPlaneHandler();
            var current = h.GetCurrentTransformationPlane();
            h.SetCurrentTransformationPlane(new TSM.TransformationPlane());
            try { return f(); }
            finally { h.SetCurrentTransformationPlane(current); }
        }

        internal static IEnumerable<TSM.ModelObject> Each(TSM.ModelObjectEnumerator en)
        {
            if (en == null) yield break;
            while (en.MoveNext()) if (en.Current != null) yield return en.Current;
        }

        /// <summary>Objects matching the worker filter args (types/selection/bbox/filter) with their brief rows.</summary>
        internal static List<(JObject row, TSM.ModelObject obj)> Filtered(TSM.Model m, JObject a)
        {
            var filter = a["filter"] as JObject ?? new JObject();
            var list = new List<(JObject, TSM.ModelObject)>();
            foreach (var o in Enumerate(m, a)) { var row = Brief(o); if (Matches(o, row, filter)) list.Add((row, o)); }
            return list;
        }

        private static IEnumerable<TSM.ModelObject> Enumerate(TSM.Model m, JObject a)
        {
            var names = a["types"]?.Values<string>().ToList() ?? new List<string>();
            bool selection = (bool?)a["selection"] ?? false;
            if (names.Count == 0 && !selection) names.Add(a["father_part_guids"] is JArray fa && fa.Count > 0 ? "rebar_set" : "part");
            var types = names.Select(n => TypeMap.TryGetValue(n, out var t) ? t : throw new TeklaException("invalid_type", "Unknown object type: " + n)).ToArray();

            IEnumerable<TSM.ModelObject> source;
            var fathers = a["father_part_guids"] as JArray;
            if (fathers != null && fathers.Count > 0) source = ChildrenOf(m, fathers, selection || a["bbox"] != null);
            else if (selection) source = Each(new TSM.UI.ModelObjectSelector().GetSelectedObjects());
            else if (a["bbox"] is JObject bb) source = Each(m.GetModelObjectSelector().GetObjectsByBoundingBox(Pt(bb["min"]), Pt(bb["max"])));
            else source = Each(m.GetModelObjectSelector().GetAllObjectsWithType(types));

            bool checkType = selection || a["bbox"] is JObject || fathers?.Count > 0;
            // Spike S9: bbox/selection return the RebarSet, not its bars; "rebar" must still include the generated bars.
            bool expandSets = checkType && types.Contains(typeof(TSM.Reinforcement));
            // report M-06: Tekla's box selection also returns objects that only touch the box
            var inside = !selection && a["bbox"] is JObject ib && (string)ib["mode"] == "inside" ? (lo: Pt(ib["min"]), hi: Pt(ib["max"])) : ((T3D.Point lo, T3D.Point hi)?)null;
            var seen = new HashSet<Guid>();
            foreach (var o in source)
            {
                if (expandSets && o is TSM.RebarSet rs)
                    foreach (var bar in Each(rs.GetReinforcements())) if ((inside == null || Within(bar, inside.Value)) && seen.Add(bar.Identifier.GUID)) yield return bar;
                if ((!checkType || types.Length == 0 || types.Any(t => t.IsInstanceOfType(o))) && (inside == null || Within(o, inside.Value)) && seen.Add(o.Identifier.GUID)) yield return o;
            }
        }

        /// <summary>Report 0.4.5 item 4: the rebar objects of the given parts and the rebar sets of their bars (a set can also hold bars in other parts).</summary>
        private static IEnumerable<TSM.ModelObject> ChildrenOf(TSM.Model m, JArray guids, bool withOtherSource)
        {
            if (withOtherSource) throw new TeklaException("invalid_arguments", "father_part_guids cannot be combined with selection or bbox.");
            var (found, missing) = Fetch(m, guids);
            if (missing.Count > 0) throw new TeklaException("invalid_arguments", "Objects not found: " + string.Join(", ", missing.Take(20)));
            var notParts = found.Where(o => !(o is TSM.Part)).Select(o => o.Identifier.GUID.ToString()).ToList();
            if (notParts.Count > 0) throw new TeklaException("invalid_arguments", "father_part_guids must be parts: " + string.Join(", ", notParts.Take(20)));
            var list = new List<TSM.ModelObject>();
            foreach (var p in found.Cast<TSM.Part>())
                foreach (var r in Each(p.GetReinforcements()))
                {
                    if ((r as TSM.SingleRebar)?.GetRebarSet() is TSM.RebarSet set) list.Add(set);
                    list.Add(r);
                }
            return list;
        }

        private static bool Within(TSM.ModelObject o, (T3D.Point lo, T3D.Point hi) box)
        {
            var b = TeklaWrite.Box(o);
            const double tol = 0.5;
            return b != null && b.Value.min.X >= box.lo.X - tol && b.Value.min.Y >= box.lo.Y - tol && b.Value.min.Z >= box.lo.Z - tol &&
                   b.Value.max.X <= box.hi.X + tol && b.Value.max.Y <= box.hi.Y + tol && b.Value.max.Z <= box.hi.Z + tol;
        }

        private static bool Matches(TSM.ModelObject o, JObject row, JObject f)
        {
            foreach (var key in new[] { "profile", "material", "name", "class" })
                if (f[key] != null && !Wildcard.IsMatch((string)row[key], (string)f[key])) return false;
            if (f["phase"] != null && (int?)row["phase"] != (int)f["phase"]) return false;
            if (f["uda"] is JArray udas)
                foreach (var u in udas.OfType<JObject>())
                    if (!Wildcard.IsMatch(UserValue(o, (string)u["name"]), (string)u["value"])) return false;
            return true;
        }

        private static string UserValue(TSM.ModelObject o, string name)
        {
            string s = null; if (o.GetUserProperty(name, ref s) && !string.IsNullOrEmpty(s)) return s;
            double d = 0; if (o.GetUserProperty(name, ref d) && d != 0) return d.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            int i = 0; if (o.GetUserProperty(name, ref i) && i != 0) return i.ToString();
            return "";
        }

        internal static (List<TSM.ModelObject> found, List<string> missing) Fetch(TSM.Model m, JToken guids)
        {
            var wanted = guids.Values<string>().Select(g => g.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var got = m.FetchModelObjects(wanted, true).Where(o => o != null).ToList();
            var gotSet = new HashSet<string>(got.Select(o => o.Identifier.GUID.ToString()), StringComparer.OrdinalIgnoreCase);
            return (got, wanted.Where(g => !gotSet.Contains(g)).ToList());
        }

        private static JObject ReportValues(TSM.ModelObject o, IEnumerable<string> names)
        {
            var v = new JObject();
            foreach (var n in names)
            {
                double d = 0; int i = 0; string s = null;
                if (o.GetReportProperty(n, ref d)) v[n] = d;
                else if (o.GetReportProperty(n, ref i)) v[n] = i;
                else if (o.GetReportProperty(n, ref s)) v[n] = s;
                else v[n] = null;
            }
            return v;
        }

        /// <summary>Report M-07: a rebar set gives no value for many report properties (COG_Z read null); those are read from its bars:
        /// numbers as min / max / mean / sum over the bars, texts as their distinct values. Null when nothing is missing or o is no rebar set.</summary>
        /// <param name="clock">started with the call; sets are skipped once it passes TeklaText.MaxFromBarsSeconds (SSMC_Tekla 2026-12-06: 500 sets with 4162 bars took 33 s for 2 properties, so a bar count limit would not keep the call within the time limit).</param>
        private static JObject FromBars(TSM.ModelObject o, JObject values, System.Diagnostics.Stopwatch clock)
        {
            var missing = values.Properties().Where(p => p.Value.Type == JTokenType.Null).Select(p => p.Name).ToList();
            if (!(o is TSM.RebarSet set) || missing.Count == 0) return null;
            if (clock.Elapsed.TotalSeconds > TeklaText.MaxFromBarsSeconds) return new JObject { ["skipped"] = "not read: this call already took " + Math.Round(clock.Elapsed.TotalSeconds) + " s (from_bars stops after " + TeklaText.MaxFromBarsSeconds + " s so the call ends within the time limit); ask for fewer objects" };
            var children = Each(set.GetReinforcements()).OfType<TSM.Reinforcement>().ToList();
            var bars = children.Select(b => ReportValues(b, missing)).ToList();
            double[] centroid = null; bool centroidRead = false;
            var r = new JObject();
            foreach (var n in missing)
            {
                var vals = bars.Select(b => b[n]).Where(x => x.Type != JTokenType.Null).ToList();
                int axis = Array.IndexOf(new[] { "COG_X", "COG_Y", "COG_Z" }, n.ToUpperInvariant());
                if (vals.Count == 0 && axis >= 0)   // the bars have no COG either (Rebar-from-MCP, 2026-12-05): computed from their centre lines
                {
                    if (!centroidRead) { centroid = TeklaRebar.SetCentroid(set); centroidRead = true; }
                    var c = centroid;
                    if (c != null) r[n] = new JObject { ["computed_mm"] = Math.Round(c[axis], 1), ["method"] = "length-weighted centre of the bar centre lines with hooks (bends as corners); Tekla gives no COG for rebar sets or their bars" };
                    continue;
                }
                if (vals.Count == 0) continue;
                if (vals.All(x => x.Type == JTokenType.Float || x.Type == JTokenType.Integer))
                {
                    var ds = vals.Select(x => (double)x).ToList();
                    r[n] = new JObject { ["bars"] = ds.Count, ["min"] = ds.Min(), ["max"] = ds.Max(), ["mean"] = Math.Round(ds.Average(), 3), ["sum"] = Math.Round(ds.Sum(), 3) };
                }
                else r[n] = new JObject { ["bars"] = vals.Count, ["values"] = new JArray(vals.Select(x => (string)x).Distinct().Take(20)) };
            }
            return r.Count > 0 ? r : null;
        }

        /// <summary>The part a rebar object is in. A set through its first bar: sets made in the Tekla UI read FatherPart = null (report 0.4.5 item 4, spike S9).</summary>
        internal static TSM.Part FatherOf(TSM.ModelObject o)
        {
            if (o is TSM.RebarSet s) o = (TSM.ModelObject)s.FatherPart ?? Each(s.GetReinforcements()).OfType<TSM.Reinforcement>().FirstOrDefault();
            return o as TSM.Part ?? (o as TSM.Reinforcement)?.Father as TSM.Part;
        }

        internal static JObject Brief(TSM.ModelObject o)
        {
            var r = new JObject { ["guid"] = o.Identifier.GUID.ToString(), ["id"] = o.Identifier.ID, ["type"] = o.GetType().Name };
            if (o.GetPhase(out TSM.Phase ph)) r["phase"] = ph.PhaseNumber;
            switch (o)
            {
                case TSM.Part p:
                    r["name"] = p.Name; r["profile"] = p.Profile.ProfileString; r["material"] = p.Material.MaterialString; r["class"] = p.Class;
                    // Tekla reports group by the PROFILE report property, which can differ from the entered profile (e.g. "800*800" -> "800x200").
                    r["report_profile"] = Str(o, "PROFILE") ?? p.Profile.ProfileString;
                    r["assembly_pos"] = Str(o, "ASSEMBLY_POS"); r["part_pos"] = Str(o, "PART_POS");
                    r["cast_unit_type"] = p.CastUnitType == TSM.Part.CastUnitTypeEnum.PRECAST ? "precast" : "cast_in_place";
                    if (p is TSM.Beam b) { r["start_mm"] = P(b.StartPoint); r["end_mm"] = P(b.EndPoint); }
                    break;
                case TSM.Reinforcement re:
                    r["name"] = re.Name; r["material"] = re.Grade; r["profile"] = Str(o, "SIZE"); r["report_profile"] = r["profile"]; r["class"] = re.Class.ToString();
                    r["note"] = "rebar: profile = bar size, material = grade";
                    if (re.Father != null) r["father_guid"] = re.Father.Identifier.GUID.ToString();
                    break;
                case TSM.RebarSet rs:
                    r["name"] = rs.RebarProperties?.Name; r["material"] = rs.RebarProperties?.Grade; r["profile"] = rs.RebarProperties?.Size;
                    r["class"] = rs.RebarProperties?.Class.ToString();
                    if ((rs.FatherPart ?? FatherOf(rs)) is TSM.Part fp) r["father_guid"] = fp.Identifier.GUID.ToString();
                    break;
                case TSM.BoltGroup bg:
                    r["name"] = bg.BoltStandard + " M" + bg.BoltSize; r["profile"] = "M" + bg.BoltSize; r["material"] = bg.BoltStandard;
                    r["bolt_standard"] = bg.BoltStandard; r["bolt_size_mm"] = bg.BoltSize; r["bolt_count"] = bg.BoltPositions?.Count ?? 0;
                    if (bg.PartToBoltTo != null) r["part_to_bolt_to_guid"] = bg.PartToBoltTo.Identifier.GUID.ToString();
                    if (bg.PartToBeBolted != null) r["part_to_be_bolted_guid"] = bg.PartToBeBolted.Identifier.GUID.ToString();
                    break;
                case TSM.BaseWeld w:
                    r["size_above_mm"] = w.SizeAbove; r["type_above"] = w.TypeAbove.ToString(); r["shop_weld"] = w.ShopWeld;
                    if (w.MainObject != null) r["main_object_guid"] = w.MainObject.Identifier.GUID.ToString();
                    if (w.SecondaryObject != null) r["secondary_object_guid"] = w.SecondaryObject.Identifier.GUID.ToString();
                    break;
                case TSM.Assembly asm:
                    r["name"] = asm.Name; r["assembly_pos"] = Str(o, "ASSEMBLY_POS");
                    if (asm.GetMainPart() is TSM.ModelObject main) r["main_part_guid"] = main.Identifier.GUID.ToString();
                    break;
                case TSM.Boolean bo:
                    if (bo.Father != null) r["father_part_guid"] = bo.Father.Identifier.GUID.ToString();
                    break;
                case TSM.BaseComponent c:
                    r["name"] = c.Name; r["number"] = c.Number;
                    if (TeklaWrite.StatusOf(c) is string st) r["status"] = st;
                    break;
                case TSM.Grid g:
                    r["coordinate_x"] = g.CoordinateX; r["coordinate_y"] = g.CoordinateY; r["coordinate_z"] = g.CoordinateZ;
                    r["label_x"] = g.LabelX; r["label_y"] = g.LabelY; r["label_z"] = g.LabelZ;
                    break;
                case TSM.GridPlane gp:
                    foreach (var p in PlaneRow(gp).Properties()) r[p.Name] = p.Value;
                    break;
            }
            return r;
        }

        private static readonly (string prop, string field, int digits)[] QtyProps =
            { ("WEIGHT", "weight_kg", 4), ("LENGTH", "length_mm", 2), ("AREA", "area_mm2", 1), ("VOLUME", "volume_mm3", 1) };

        /// <summary>
        /// Quantities for many objects with one bulk Open API call per property (Model.GetReportPropertyDouble).
        /// The bulk call silently drops objects that lack the property (Phase 2 probe), so a chunk whose result
        /// count differs from its input count falls back to per-object calls.
        /// </summary>
        private static readonly string[] RebarProps = { "WEIGHT_TOTAL", "WEIGHT", "LENGTH", "LENGTH_MAX", "LENGTH_MIN" };

        internal static void AddQuantitiesBulk(TSM.Model m, List<(JObject row, TSM.ModelObject obj)> items)
        {
            var rebars = items.Where(p => p.obj is TSM.Reinforcement).ToList();
            var others = items.Where(p => !(p.obj is TSM.Reinforcement)).ToList();
            foreach (var (prop, field, digits) in QtyProps)
            {
                var values = BulkDoubles(m, others, prop);
                for (int i = 0; i < others.Count; i++) if (values[i].HasValue) others[i].row[field] = Math.Round(values[i].Value, digits);
            }
            var rv = RebarProps.ToDictionary(p => p, p => BulkDoubles(m, rebars, p));
            for (int i = 0; i < rebars.Count; i++)
                SetRebar(rebars[i].row, (TSM.Reinforcement)rebars[i].obj, k => rv[k][i] ?? 0);
        }

        /// <summary>
        /// One Model.GetReportPropertyDouble call per 2000 objects. That bulk call silently drops objects lacking the
        /// property (Phase 2 probe), so a chunk whose result count differs falls back to per-object calls (null = missing).
        /// </summary>
        internal static double?[] BulkDoubles(TSM.Model m, List<(JObject row, TSM.ModelObject obj)> items, string prop)
        {
            var result = new double?[items.Count];
            const int chunk = 2000;
            for (int start = 0; start < items.Count; start += chunk)
            {
                var part = items.Skip(start).Take(chunk).ToList();
                var values = m.GetReportPropertyDouble(part.Select(p => p.obj.Identifier).ToList(), prop);
                for (int i = 0; i < part.Count; i++)
                {
                    if (values != null && values.Count == part.Count) result[start + i] = values[i];
                    else { double v = 0; if (part[i].obj.GetReportProperty(prop, ref v)) result[start + i] = v; }
                }
            }
            return result;
        }

        /// <summary>Like BulkDoubles, for text properties ("" = missing).</summary>
        internal static string[] BulkStrings(TSM.Model m, List<(JObject row, TSM.ModelObject obj)> items, string prop)
        {
            var result = new string[items.Count];
            const int chunk = 2000;
            for (int start = 0; start < items.Count; start += chunk)
            {
                var part = items.Skip(start).Take(chunk).ToList();
                var values = m.GetReportPropertyStr(part.Select(p => p.obj.Identifier).ToList(), prop);
                for (int i = 0; i < part.Count; i++)
                    result[start + i] = (values != null && values.Count == part.Count ? values[i] : Str(part[i].obj, prop)) ?? "";
            }
            return result;
        }

        internal static void AddQuantities(TSM.ModelObject o, JObject r)
        {
            if (o is TSM.Reinforcement re)
            {
                SetRebar(r, re, k => { double v = 0; o.GetReportProperty(k, ref v); return v; });
                return;
            }
            foreach (var (prop, field, digits) in QtyProps)
            {
                double v = 0; if (o.GetReportProperty(prop, ref v)) r[field] = Math.Round(v, digits);
            }
        }

        /// <summary>Rebar quantities: weight = WEIGHT_TOTAL (whole group), length = total of all bars, bar_length_mm = one bar.</summary>
        private static void SetRebar(JObject r, TSM.Reinforcement re, Func<string, double> prop)
        {
            int bars = re.GetNumberOfRebars();
            double length = prop("LENGTH");
            r["number_of_bars"] = bars;
            r["bar_length_mm"] = Math.Round(length, 2);
            r["weight_kg"] = Math.Round(prop("WEIGHT_TOTAL"), 4);
            r["length_mm"] = Math.Round(TeklaText.RebarTotalLength(length, prop("LENGTH_MAX"), prop("LENGTH_MIN"), prop("WEIGHT"), prop("WEIGHT_TOTAL"), bars), 2);
        }

        private static void AddGeometry(TSM.ModelObject o, JObject r)
        {
            TSM.Solid solid = null;
            switch (o)
            {
                case TSM.ContourPlate cp: r["contour_mm"] = new JArray(cp.Contour.ContourPoints.OfType<T3D.Point>().Select(P)); solid = cp.GetSolid(); break;
                case TSM.PolyBeam pb: r["contour_mm"] = new JArray(pb.Contour.ContourPoints.OfType<T3D.Point>().Select(P)); solid = pb.GetSolid(); break;
                case TSM.Part p: solid = p.GetSolid(); break;
                case TSM.Reinforcement re: solid = re.GetSolid(); break;
                case TSM.BoltGroup bg: r["bolt_positions_mm"] = new JArray(bg.BoltPositions.OfType<T3D.Point>().Select(P)); solid = bg.GetSolid(); break;
            }
            if (solid != null) r["bounding_box_mm"] = new JObject { ["min"] = P(solid.MinimumPoint), ["max"] = P(solid.MaximumPoint) };
        }

        private static JObject PlaneRow(TSM.GridPlane gp)
        {
            var o = gp.Plane.Origin; var ax = gp.Plane.AxisX; var ay = gp.Plane.AxisY;
            var (axis, coord) = TeklaText.PlaneAxis(o.X, o.Y, o.Z, ax.X, ax.Y, ax.Z, ay.X, ay.Y, ay.Z);
            return new JObject { ["label"] = gp.Label, ["axis"] = axis, ["coordinate_mm"] = coord == null ? null : (JToken)R(coord.Value), ["origin_mm"] = P(o) };
        }

        private static List<string> ReportTemplates(TSM.Model m)
        {
            var dirs = new List<string> { m.GetInfo().ModelPath };
            foreach (var opt in new[] { "XS_TEMPLATE_DIRECTORY", "XS_TEMPLATE_DIRECTORY_SYSTEM" })
            {
                string v = null; global::Tekla.Structures.TeklaStructuresSettings.GetAdvancedOption(opt, ref v);
                if (!string.IsNullOrEmpty(v)) dirs.AddRange(v.Split(';').Where(d => d.Trim().Length > 0));
            }
            return dirs.Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, "*.rpt"))
                       .Select(Path.GetFileNameWithoutExtension).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n).ToList();
        }

        private static string Str(TSM.ModelObject o, string name) { string s = null; return o.GetReportProperty(name, ref s) ? s : null; }
        private static double R(double v) => Math.Round(v, 3);
        internal static JArray P(T3D.Point p) => p == null ? null : new JArray(R(p.X), R(p.Y), R(p.Z));
        internal static T3D.Point Pt(JToken t) { var a = t.Values<double>().ToArray(); return new T3D.Point(a[0], a[1], a[2]); }
    }
}
