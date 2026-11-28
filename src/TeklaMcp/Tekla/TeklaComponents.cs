using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using T3D = Tekla.Structures.Geometry3d;
using TSM = Tekla.Structures.Model;

namespace TeklaMcp.Tekla
{
    /// <summary>Phase 13: components (connections, details), attribute files, component attributes in modify.</summary>
    internal sealed partial class TeklaWrite
    {
        internal static string StatusOf(TSM.BaseComponent c) =>
            c is TSM.Connection x ? x.Status.ToString() : c is TSM.Detail d ? d.Status.ToString() : c is TSM.Seam s ? s.Status.ToString() : null;

        // ================= create =================

        /// <summary>
        /// kind connection (primary + secondaries), detail (primary + reference point), seam (primary + secondary + 2 input points)
        /// or component (input points and/or input objects). The attribute file comes from the caller.
        /// Spike S13: Insert throws for missing input, returns false for unknown numbers, and returns true with STATUS_ERROR (0 children)
        /// when the component cannot solve the geometry; such a component is deleted again and reported as a failure.
        /// Spike S13b: Component S98 with 2 input points works; no catalog item could be inserted as a working seam in SE_Asia.
        /// </summary>
        private JObject CreateComponent(TSM.Model m, JObject p, bool apply)
        {
            string kind = Choice((string)p["kind"], "kind", "connection", "detail", "seam", "component");
            int number = (int?)p["number"] ?? throw Invalid("number is required (tekla_list_catalog kind=component).");
            string reqName = (string)p["name"];
            // plugins share numbers (-100000, -200000): pick them by component_name; the catalog has no seam type, so a seam may be any item
            var item = _query.CatalogRows("component").FirstOrDefault(r => (int)r["number"] == number
                           && (kind == "seam" || (string)r["type"] == kind)
                           && (number > 0 || SameText((string)r["component_name"], reqName)))
                       ?? throw Invalid("No " + kind + " with number " + number + (number <= 0 ? " and name '" + reqName + "' (plugins need name = component_name)" : "") + " in the component catalog. Use tekla_list_catalog kind=component.");
            string file = ((string)p["attributes_file"] ?? throw Invalid("attributes_file is required (one of " + string.Join(", ", item["attribute_files"].Values<string>()) + ").")).Trim();
            var attrs = AttributeEntries(m, (string)item["attribute_file_extension"], file, out string path);
            var sets = ComponentAttributes(p["attributes"] as JArray, attrs);

            var planned = new JObject
            {
                ["type"] = kind == "connection" ? "Connection" : kind == "detail" ? "Detail" : kind == "seam" ? "Seam" : "Component",
                ["number"] = number, ["catalog_name"] = item["name"],
                // system items have an empty catalog Name; use the UI name without " (144)"
                ["name"] = reqName ?? (string.IsNullOrEmpty((string)item["component_name"]) ? ((string)item["name"]).Replace(" (" + number + ")", "") : (string)item["component_name"]),
                ["attributes_file"] = file, ["attributes_file_path"] = path
            };
            TSM.ModelObject primary = null;
            if (kind != "component") { primary = Single(m, (string)p["primary_guid"], "primary_guid"); planned["primary_guid"] = Guid(primary); }
            List<TSM.ModelObject> secondaries = new List<TSM.ModelObject>(), inputObjects = new List<TSM.ModelObject>();
            T3D.Point refPoint = null; List<T3D.Point> inputPoints = null;
            if (kind == "connection" || kind == "seam")
            {
                var (found, missing) = TeklaQuery.Fetch(m, p["secondary_guids"] as JArray ?? throw Invalid("secondary_guids is required for a " + kind + "."));
                if (missing.Count > 0) throw Invalid("secondary_guids: objects not found: " + string.Join(", ", missing));
                if (found.Count == 0) throw Invalid("secondary_guids must contain at least one part.");
                if (kind == "seam" && found.Count != 1) throw Invalid("a seam takes exactly one secondary part.");
                if (found.Any(o => Guid(o) == Guid(primary))) throw Invalid("a secondary must differ from the primary.");
                secondaries = found;
                planned["secondary_guids"] = new JArray(found.Select(Guid));
            }
            if (kind == "detail") { refPoint = Point(p, "reference_point_mm"); planned["reference_point_mm"] = TeklaQuery.P(refPoint); }
            if (kind == "seam" || kind == "component")
            {
                if (p["input_points_mm"] != null) inputPoints = Points(p, "input_points_mm", kind == "seam" ? 2 : 1, kind == "seam" ? 2 : 99);
                else if (kind == "seam") throw Invalid("a seam needs input_points_mm (2 points along the seam).");
                if (kind == "component" && p["input_object_guids"] is JArray io)
                {
                    var (found, missing) = TeklaQuery.Fetch(m, io);
                    if (missing.Count > 0) throw Invalid("input_object_guids: objects not found: " + string.Join(", ", missing));
                    inputObjects = found;
                    planned["input_object_guids"] = new JArray(found.Select(Guid));
                }
                if (kind == "component" && inputPoints == null && inputObjects.Count == 0) throw Invalid("a component needs input_points_mm and/or input_object_guids (the inputs its dialog asks for, in order).");
                if (inputPoints != null) planned["input_points_mm"] = new JArray(inputPoints.Select(TeklaQuery.P));
            }
            if (sets.Count > 0) planned["attributes"] = new JArray(sets.Select(s => new JObject { ["name"] = s.name, ["type"] = s.type, ["value"] = s.value }));
            string what = item["name"] + " " + kind + (primary != null ? " on " + Guid(primary) : "") + (secondaries.Count > 0 ? " + " + secondaries.Count + " secondary part(s)" : "");
            var preview = Preview("Create " + what + " with attributes '" + file + "'.", planned);
            if (kind == "seam") ((JArray)preview["warnings"]).Add("Seams are not verified on this machine: no SE_Asia catalog item could be inserted as a working seam (spike S13b). A seam Tekla cannot solve is deleted again after apply.");
            if (!apply) return preview;

            TSM.BaseComponent c;
            switch (kind)
            {
                case "connection": c = new TSM.Connection(); break;
                case "detail": c = new TSM.Detail(); break;
                case "seam": c = new TSM.Seam(); break;
                default:
                    var ci = new TSM.ComponentInput();
                    if (inputPoints != null)
                    {
                        if (inputPoints.Count == 1) ci.AddOneInputPosition(inputPoints[0]);
                        else if (inputPoints.Count == 2) ci.AddTwoInputPositions(inputPoints[0], inputPoints[1]);
                        else { var poly = new TSM.Polygon(); foreach (var pt in inputPoints) poly.Points.Add(pt); ci.AddInputPolygon(poly); }
                    }
                    foreach (var x in inputObjects) ci.AddInputObject(x);
                    c = new TSM.Component(ci); break;
            }
            c.Name = (string)planned["name"]; c.Number = number;
            if (!c.LoadAttributesFromFile(file)) throw new TeklaException("insert_failed", "Tekla could not load attributes '" + file + "'.");
            foreach (var s in sets) SetAttribute(c, s.name, s.type, s.value);
            switch (c)
            {
                case TSM.Connection cn:
                    cn.SetPrimaryObject(primary);
                    if (secondaries.Count == 1) cn.SetSecondaryObject(secondaries[0]); else cn.SetSecondaryObjects(new ArrayList(secondaries));
                    break;
                case TSM.Detail dt: dt.SetPrimaryObject(primary); dt.SetReferencePoint(refPoint); break;
                case TSM.Seam sm: sm.SetPrimaryObject(primary); sm.SetSecondaryObject(secondaries[0]); sm.SetInputPositions(inputPoints[0], inputPoints[1]); break;
            }
            bool ok;
            try { ok = c.Insert(); }
            catch (ArgumentException ex) { throw new TeklaException("insert_failed", "Tekla refused the component input: " + ex.Message); }
            if (!ok) throw new TeklaException("insert_failed", "Tekla refused to insert " + what + " (wrong input for this component, or the same component already joins these parts).");
            m.CommitChanges();
            c.Select();
            string status = StatusOf(c);   // null for a Component (no status in the API): judged by its children
            int children = TeklaQuery.Each(c.GetChildren()).Count();
            if ((status != null && status != "STATUS_OK") || children == 0)
            {
                string guid = Guid(c);
                c.Delete(); m.CommitChanges();
                throw new TeklaException("insert_failed", "The component was inserted but could not be solved (status " + (status ?? "n/a") + ", " + children + " child objects); it was deleted again (" + guid + "). Check the inputs and the attributes.");
            }
            var row = ComponentJson(c, null, 0, 0);
            if (sets.Count > 0) row["attributes"] = new JObject(sets.Select(s => new JProperty(s.name, ReadAny(c, s.name, s.type, out JToken v, out _) ? v : null)));
            var mism = new JArray();
            if ((int)row["number"] != number) mism.Add("number read back " + row["number"]);
            if (primary != null && (string)row["primary_guid"] != Guid(primary)) mism.Add("primary read back " + row["primary_guid"]);
            if (kind == "connection")
            {
                var got = new HashSet<string>(row["secondary_guids"].Values<string>(), StringComparer.OrdinalIgnoreCase);
                foreach (var g in planned["secondary_guids"].Values<string>()) if (!got.Contains(g)) mism.Add("secondary " + g + " is not in the connection after apply");
            }
            if (kind == "detail" && Dist(TeklaQuery.Pt(row["reference_point_mm"]), refPoint) > Tol) mism.Add("reference_point_mm read back " + row["reference_point_mm"].ToString(Newtonsoft.Json.Formatting.None));
            if (kind == "component" && inputPoints != null)
            {
                var gotPts = row["input_points_mm"]?.Select(TeklaQuery.Pt).ToList() ?? new List<T3D.Point>();
                if (gotPts.Count != inputPoints.Count || inputPoints.Where((pt, i) => Dist(pt, gotPts[i]) > Tol).Any())
                    mism.Add("input_points_mm read back " + (row["input_points_mm"]?.ToString(Newtonsoft.Json.Formatting.None) ?? "none"));
            }
            foreach (var s in sets) CompareAttribute(c, s.name, s.type, s.value, "attribute " + s.name, mism);
            return Applied("Created " + what + " (" + children + " child objects).", new[] { c }, new JArray(row), mism);
        }

        // ================= read =================

        /// <summary>READ: component, its parts, children and attribute values. args: guid, attributes_file (names to read; default standard), offset, limit (children).</summary>
        public JObject ComponentDetails(JObject a)
        {
            var m = _session.RequireModel();
            return TeklaQuery.InGlobal(m, () =>
            {
                var c = Single(m, (string)a["guid"], "guid") as TSM.BaseComponent ?? throw Invalid("guid must be a component (connection, detail, seam or custom component).");
                string file = (string)a["attributes_file"] ?? "standard";
                var item = _query.CatalogRows("component").FirstOrDefault(r => (int)r["number"] == c.Number && (c.Number > 0 || SameText((string)r["component_name"], c.Name)));
                Dictionary<string, AttributeFile.Entry> attrs = null; string path = null, note = null;
                if (item == null) note = "component " + c.Number + " is not in the catalog; attribute values not read";
                else
                {
                    try { attrs = AttributeEntries(m, (string)item["attribute_file_extension"], file, out path); }
                    catch (TeklaException ex) { note = ex.Message + " Attribute values not read."; }
                    if (attrs != null && attrs.Count == 0) { attrs = null; note = "No attribute names could be read from " + Path.GetFileName(path) + "; attribute values not read."; }
                }
                var r = ComponentJson(c, attrs, (int?)a["offset"] ?? 0, (int?)a["limit"] ?? 100);
                if (item != null) r["catalog_name"] = item["name"];
                r["attributes_file"] = path;
                if (note != null) r["note"] = note;
                return r;
            });
        }

        /// <summary>Component row: kind, status, parts, children (paged), and the attributes that are set (Tekla returns false for attributes left at default).</summary>
        private static JObject ComponentJson(TSM.BaseComponent c, Dictionary<string, AttributeFile.Entry> attrs, int offset, int limit)
        {
            var r = TeklaQuery.Brief(c);
            switch (c)
            {
                case TSM.Connection cn:
                    r["kind"] = "connection"; r["primary_guid"] = cn.GetPrimaryObject() is TSM.ModelObject p1 ? Guid(p1) : null;
                    r["secondary_guids"] = new JArray(cn.GetSecondaryObjects().OfType<TSM.ModelObject>().Select(Guid)); r["code"] = cn.Code; r["class"] = cn.Class;
                    break;
                case TSM.Detail dt:
                    r["kind"] = "detail"; r["primary_guid"] = dt.GetPrimaryObject() is TSM.ModelObject p2 ? Guid(p2) : null;
                    r["reference_point_mm"] = TeklaQuery.P(dt.GetReferencePoint()); r["code"] = dt.Code; r["class"] = dt.Class;
                    break;
                case TSM.Seam sm:
                    r["kind"] = "seam"; r["primary_guid"] = sm.GetPrimaryObject() is TSM.ModelObject p3 ? Guid(p3) : null;
                    r["secondary_guids"] = new JArray(sm.GetSecondaryObjects().OfType<TSM.ModelObject>().Select(Guid)); r["code"] = sm.Code; r["class"] = sm.Class;
                    break;
                case TSM.Component cp:
                    r["kind"] = "component";
                    var pts = new JArray(); var objs = new JArray();
                    foreach (TSM.InputItem it in cp.GetComponentInput() ?? new TSM.ComponentInput())
                    {
                        var d = it.GetData();
                        foreach (var x in d is IEnumerable e && !(d is string) ? e.Cast<object>() : new[] { d })
                        {
                            if (x is T3D.Point pt) pts.Add(TeklaQuery.P(pt));
                            else if (x is TSM.Polygon pg) foreach (T3D.Point q in pg.Points) pts.Add(TeklaQuery.P(q));
                            else if (x is TSM.ModelObject mo) objs.Add(Guid(mo));
                        }
                    }
                    if (pts.Count > 0) r["input_points_mm"] = pts;
                    if (objs.Count > 0) r["input_object_guids"] = objs;
                    break;
                default: r["kind"] = "component"; break;
            }
            var kids = TeklaQuery.Each(c.GetChildren()).ToList();
            r["children_total"] = kids.Count;
            r["children_by_type"] = new JObject(kids.GroupBy(k => k.GetType().Name).Select(g => new JProperty(g.Key, g.Count())));
            // control points have no GUID; they are counted but not listed
            if (limit > 0) { r["children_offset"] = offset; r["children"] = new JArray(kids.Where(k => !(k is TSM.ControlPoint)).Skip(offset).Take(limit).Select(TeklaQuery.Brief)); }
            if (attrs != null)
            {
                var set = new JObject();
                foreach (var e in attrs.Values)
                    if (ReadAny(c, e.Name, e.Type, out JToken v, out _)) set[e.Name] = v;
                r["attributes"] = set;
                r["attributes_note"] = "Only attributes that are set are listed; the others use the component's defaults (" + set.Count + " of " + attrs.Count + " names in the file).";
            }
            return r;
        }

        // ================= attributes =================

        /// <summary>Attribute names and types from the attribute file (LoadAttributesFromFile returns true even for a missing file, so look it up here).</summary>
        private static Dictionary<string, AttributeFile.Entry> AttributeEntries(TSM.Model m, string ext, string file, out string path)
        {
            if (string.IsNullOrWhiteSpace(file) || file.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw Invalid("attributes_file must be a plain attribute file name without extension (e.g. \"standard\").");
            if (string.IsNullOrEmpty(ext)) throw Invalid("This component has no attribute file extension in the catalog.");
            path = TeklaQuery.AttributeDirs(m).Select(d => Path.Combine(d, file + "." + ext)).FirstOrDefault(File.Exists)
                   ?? throw Invalid("Attribute file '" + file + "." + ext + "' was not found in the model attributes folder or XS_PROJECT/XS_FIRM/XS_SYSTEM. Use tekla_list_catalog kind=component for the available files.");
            return AttributeFile.ParseAny(File.ReadAllText(path));   // joint attribute file (text) or plugin attribute file (XML)
        }

        /// <summary>Validate attribute overrides: names must be in the attribute file; type defaults to the file's type.</summary>
        private static List<(string name, string type, JToken value)> ComponentAttributes(JArray list, Dictionary<string, AttributeFile.Entry> attrs)
        {
            var r = new List<(string, string, JToken)>();
            if (list == null) return r;
            foreach (var j in list.OfType<JObject>())
            {
                string name = (string)j["name"] ?? throw Invalid("attributes[].name is required.");
                string type = (string)j["type"];
                if (attrs != null && attrs.TryGetValue(name, out var e)) { name = e.Name; type = type ?? e.Type; }
                else if (attrs != null) throw Invalid("Attribute '" + name + "' is not in the attribute file. Use tekla_get_component to see names, or check the file.");
                if (type == null) throw Invalid("attributes[" + name + "].type is required (string, double or integer): the component's attribute file was not found.");
                type = Choice(type, "attributes[].type", "string", "double", "integer");
                var v = j["value"] ?? throw Invalid("attributes[" + name + "].value is required.");
                try
                {
                    if (type == "double") v = double.Parse(v.ToString(), CultureInfo.InvariantCulture);
                    else if (type == "integer") v = int.Parse(v.ToString(), CultureInfo.InvariantCulture);
                    else v = v.ToString();
                }
                catch (FormatException) { throw Invalid("attributes[" + name + "].value '" + v + "' is not a valid " + type + "."); }
                r.Add((name, type, v));
            }
            return r;
        }

        private static void SetAttribute(TSM.BaseComponent c, string name, string type, JToken v)
        {
            if (type == "double") c.SetAttribute(name, (double)v);
            else if (type == "integer") c.SetAttribute(name, (int)v);
            else c.SetAttribute(name, (string)v);
        }

        private static bool ReadAttribute(TSM.BaseComponent c, string name, string type, out JToken v)
        {
            v = null;
            if (type == "double") { double d = 0; if (!c.GetAttribute(name, ref d)) return false; v = Math.Round(d, 6); }
            else if (type == "integer") { int i = 0; if (!c.GetAttribute(name, ref i)) return false; v = i; }
            else { string s = null; if (!c.GetAttribute(name, ref s)) return false; v = s; }
            return true;
        }

        /// <summary>Read with the hinted type first, then the others (plugin XML types are hints only, spike S13b).</summary>
        private static bool ReadAny(TSM.BaseComponent c, string name, string hint, out JToken v, out string type)
        {
            foreach (var t in new[] { hint, "double", "integer", "string" }.Where(x => x != null).Distinct())
                if (ReadAttribute(c, name, t, out v)) { type = t; return true; }
            v = null; type = null; return false;
        }

        private static void CompareAttribute(TSM.BaseComponent c, string name, string type, JToken want, string label, JArray mism)
        {
            if (!ReadAny(c, name, type, out JToken got, out _)) { mism.Add(label + ": not set after apply"); return; }
            TeklaRebar.Match(want, got, label, mism);
        }

        /// <summary>Modify: component attribute changes ("attribute.&lt;name&gt;"); names/types from the component's standard attribute file when no type is given.</summary>
        private void ComponentChanges(TSM.Model m, TSM.BaseComponent c, JObject set, JObject fields)
        {
            if (!(set["attributes"] is JArray list)) return;
            var item = _query.CatalogRows("component").FirstOrDefault(r => (int)r["number"] == c.Number && (c.Number > 0 || SameText((string)r["component_name"], c.Name)));
            Dictionary<string, AttributeFile.Entry> attrs = null;
            if (item != null) { try { attrs = AttributeEntries(m, (string)item["attribute_file_extension"], (string)set["attributes_file"] ?? "standard", out _); } catch (TeklaException) { if (set["attributes_file"] != null) throw; } }
            var given = list.OfType<JObject>().Where(j => j["type"] != null).Select(j => (string)j["name"]).ToList();
            foreach (var s in ComponentAttributes(list, attrs))
            {
                // without a caller type, use the type the component actually stores (file types are hints for plugins)
                bool has = ReadAny(c, s.name, s.type, out JToken now, out string actual);
                var val = s.value; var type = s.type;
                if (has && actual != type && !given.Contains(s.name, StringComparer.OrdinalIgnoreCase))
                {
                    type = actual;
                    val = ComponentAttributes(new JArray(new JObject { ["name"] = s.name, ["type"] = type, ["value"] = s.value.ToString() }), null)[0].value;
                }
                fields["attribute." + s.name] = new JObject { ["from"] = now, ["to"] = val, ["type"] = type };
            }
        }

        private static void ApplyComponentChanges(TSM.ModelObject o, JObject fields)
        {
            if (!(o is TSM.BaseComponent c)) return;
            foreach (var f in fields.Properties().Where(x => x.Name.StartsWith("attribute.")))
                SetAttribute(c, f.Name.Substring(10), (string)f.Value["type"], f.Value["to"]);
        }

        /// <summary>
        /// Components whose primary, secondary or input object is the part (spike S13b: the bounding box selector returns them,
        /// and deleting a connection's secondary part deletes the connection).
        /// </summary>
        internal static IEnumerable<TSM.BaseComponent> LinkedComponents(TSM.Model m, TSM.Part part)
        {
            var box = part.GetSolid();
            if (box == null) yield break;
            string g = Guid(part);
            foreach (var c in TeklaQuery.Each(m.GetModelObjectSelector().GetObjectsByBoundingBox(box.MinimumPoint, box.MaximumPoint)).OfType<TSM.BaseComponent>())
            {
                IEnumerable<object> parts;
                switch (c)
                {
                    case TSM.Connection cn: parts = new object[] { cn.GetPrimaryObject() }.Concat(cn.GetSecondaryObjects().Cast<object>()); break;
                    case TSM.Detail dt: parts = new object[] { dt.GetPrimaryObject() }; break;
                    case TSM.Seam sm: parts = new object[] { sm.GetPrimaryObject() }.Concat(sm.GetSecondaryObjects().Cast<object>()); break;
                    case TSM.Component cp:
                        parts = (cp.GetComponentInput() ?? new TSM.ComponentInput()).Cast<TSM.InputItem>()
                            .SelectMany(it => it.GetData() is IEnumerable e && !(it.GetData() is string) ? e.Cast<object>() : new[] { it.GetData() });
                        break;
                    default: continue;
                }
                if (parts.OfType<TSM.ModelObject>().Any(x => Guid(x) == g)) yield return c;
            }
        }

        // ================= bolts and welds in modify =================

        private static readonly string[] BoltKeys = { "bolt_standard", "bolt_size_mm", "tolerance_mm", "bolt", "nut", "washers" };
        private static readonly string[] WeldKeys = { "size_above_mm", "size_below_mm", "type_above", "type_below", "shop_weld" };

        private void BoltWeldChanges(TSM.ModelObject o, JObject set, JObject fields, List<string> unsupported)
        {
            if (o is TSM.BoltGroup bg)
            {
                if (set["bolt_standard"] != null || set["bolt_size_mm"] != null)
                {
                    string std = (string)set["bolt_standard"] ?? bg.BoltStandard; double size = (double?)set["bolt_size_mm"] ?? bg.BoltSize;
                    var hit = _query.CatalogRows("bolt").FirstOrDefault(r => string.Equals((string)r["standard"], std, StringComparison.OrdinalIgnoreCase) && Math.Abs((double)r["size_mm"] - size) < 0.01)
                              ?? throw Invalid("Bolt " + std + " M" + size + " is not in the bolt catalog. Use tekla_list_catalog kind=bolt.");
                    if (set["bolt_standard"] != null) fields["bolt_standard"] = ChangeJ(bg.BoltStandard, (string)hit["standard"]);
                    if (set["bolt_size_mm"] != null) fields["bolt_size_mm"] = ChangeJ(bg.BoltSize, size);
                }
                if (set["tolerance_mm"] != null) fields["tolerance_mm"] = ChangeJ(bg.Tolerance, (double)set["tolerance_mm"]);
                if (set["bolt"] != null) fields["bolt"] = ChangeJ(bg.Bolt, (bool)set["bolt"]);
                if (set["nut"] != null) fields["nut"] = ChangeJ(bg.Nut1, (bool)set["nut"]);
                if (set["washers"] != null) fields["washers"] = ChangeJ(bg.Washer1, (bool)set["washers"]);
            }
            else if (!(o is TSM.BaseWeld || o is TSM.BaseComponent) && BoltKeys.Any(k => set[k] != null)) unsupported.Add(Guid(o) + ": " + string.Join("/", BoltKeys.Where(k => set[k] != null)) + " apply to bolt groups only");
            if (o is TSM.BaseWeld w)
            {
                if (set["size_above_mm"] != null) fields["size_above_mm"] = ChangeJ(w.SizeAbove, Positive(set, "size_above_mm"));
                if (set["size_below_mm"] != null) fields["size_below_mm"] = ChangeJ(w.SizeBelow, (double)set["size_below_mm"]);
                if (set["type_above"] != null) fields["type_above"] = ChangeJ(w.TypeAbove.ToString(), WeldType((string)set["type_above"]).ToString());
                if (set["type_below"] != null) fields["type_below"] = ChangeJ(w.TypeBelow.ToString(), WeldType((string)set["type_below"]).ToString());
                if (set["shop_weld"] != null) fields["shop_weld"] = ChangeJ(w.ShopWeld, (bool)set["shop_weld"]);
            }
            else if (!(o is TSM.BoltGroup || o is TSM.BaseComponent) && WeldKeys.Any(k => set[k] != null)) unsupported.Add(Guid(o) + ": " + string.Join("/", WeldKeys.Where(k => set[k] != null)) + " apply to welds only");
            if (!(o is TSM.BaseComponent) && (set["attributes"] != null || set["attributes_file"] != null)) unsupported.Add(Guid(o) + ": attributes apply to components only");
        }

        private static void ApplyBoltWeldChanges(TSM.ModelObject o, JObject f)
        {
            if (o is TSM.BoltGroup bg)
            {
                if (f["bolt_standard"] != null) bg.BoltStandard = (string)f["bolt_standard"]["to"];
                if (f["bolt_size_mm"] != null) bg.BoltSize = (double)f["bolt_size_mm"]["to"];
                if (f["tolerance_mm"] != null) bg.Tolerance = (double)f["tolerance_mm"]["to"];
                if (f["bolt"] != null) bg.Bolt = (bool)f["bolt"]["to"];
                if (f["nut"] != null) bg.Nut1 = (bool)f["nut"]["to"];
                if (f["washers"] != null) bg.Washer1 = bg.Washer2 = bg.Washer3 = (bool)f["washers"]["to"];
            }
            if (o is TSM.BaseWeld w)
            {
                if (f["size_above_mm"] != null) w.SizeAbove = (double)f["size_above_mm"]["to"];
                if (f["size_below_mm"] != null) w.SizeBelow = (double)f["size_below_mm"]["to"];
                if (f["type_above"] != null) w.TypeAbove = WeldType((string)f["type_above"]["to"]);
                if (f["type_below"] != null) w.TypeBelow = WeldType((string)f["type_below"]["to"]);
                if (f["shop_weld"] != null) w.ShopWeld = (bool)f["shop_weld"]["to"];
            }
        }

        /// <summary>Read-back of a bolt/weld/component modify field, or null for other fields.</summary>
        private static JToken BoltWeldField(TSM.ModelObject o, string name, JToken change)
        {
            if (o is TSM.BoltGroup bg)
                switch (name)
                {
                    case "bolt_standard": return bg.BoltStandard;
                    case "bolt_size_mm": return bg.BoltSize;
                    case "tolerance_mm": return bg.Tolerance;
                    case "bolt": return bg.Bolt;
                    case "nut": return bg.Nut1;
                    case "washers": return bg.Washer1;
                }
            if (o is TSM.BaseWeld w)
                switch (name)
                {
                    case "size_above_mm": return w.SizeAbove;
                    case "size_below_mm": return w.SizeBelow;
                    case "type_above": return w.TypeAbove.ToString();
                    case "type_below": return w.TypeBelow.ToString();
                    case "shop_weld": return w.ShopWeld;
                }
            if (o is TSM.BaseComponent c && name.StartsWith("attribute."))
                return ReadAttribute(c, name.Substring(10), (string)change["type"], out JToken v) ? v : "(not set)";
            return null;
        }
    }
}
