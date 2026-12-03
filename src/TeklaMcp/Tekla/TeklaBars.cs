using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using T3D = Tekla.Structures.Geometry3d;
using TSM = Tekla.Structures.Model;

namespace TeklaMcp.Tekla
{
    /// <summary>
    /// Phase 11: single rebar / rebar group with hooks, offsets, exclude, spacing type and numbering; read-back compares every input.
    /// Hook, cover, spacing and offset values come only from the caller (no standard values in code).
    /// </summary>
    internal sealed partial class TeklaWrite
    {
        private static readonly string[] GroupSpacingTypes = { "target_space", "exact_spacings", "exact_space_flex_at_start", "exact_space_flex_at_end", "exact_space_flex_at_both", "exact_space_flex_at_middle" };

        private JObject CreateBars(TSM.Model m, JObject p, bool apply, string kind)
        {
            bool group = kind == "group";
            var father = Part(m, (string)p["father_part_guid"], "father_part_guid");
            var pts = Points(p, "points_mm", 2, 99);
            var cat = _rebar.Catalog((string)p["grade"], (string)p["size"], (string)p["usage"]);
            var planned = new JObject
            {
                ["type"] = group ? "RebarGroup" : "SingleRebar", ["father_part_guid"] = Guid(father),
                ["grade"] = (string)cat["grade"], ["size"] = (string)cat["size"], ["name"] = (string)p["name"] ?? "", ["class"] = (int?)p["class"] ?? 1,
                ["points_mm"] = new JArray(pts.Select(TeklaQuery.P))
            };
            T3D.Point gs = null, ge = null; List<double> spacings = null; string spacingType = null;
            if (group)
            {
                gs = Point(p, "start_mm"); ge = Point(p, "end_mm");
                if (Dist(gs, ge) < 1) throw Invalid("start_mm and end_mm must differ.");
                spacingType = ((string)p["spacing_type"] ?? "target_space").Trim().ToLowerInvariant();
                if (!GroupSpacingTypes.Contains(spacingType)) throw Invalid("spacing_type must be one of " + string.Join(", ", GroupSpacingTypes) + ".");
                spacings = p["spacings_mm"] != null ? Doubles(p, "spacings_mm") : p["spacing_mm"] != null ? new List<double> { Positive(p, "spacing_mm") } : null;
                if (spacings == null || spacings.Count == 0 || spacings.Any(s => s <= 0)) throw Invalid("give spacing_mm or spacings_mm (positive, mm).");
                planned["start_mm"] = TeklaQuery.P(gs); planned["end_mm"] = TeklaQuery.P(ge);
                planned["spacing_type"] = spacingType; planned["spacings_mm"] = new JArray(spacings);
                if (p["exclude_type"] != null) planned["exclude_type"] = Choice((string)p["exclude_type"], "exclude_type", "none", "first", "last", "both");
                foreach (var k in new[] { "start_from_plane_offset_mm", "end_from_plane_offset_mm" }) if (p[k] != null) planned[k] = (double)p[k];
            }
            else foreach (var k in new[] { "spacing_mm", "spacings_mm", "spacing_type", "exclude_type", "start_mm", "end_mm", "start_from_plane_offset_mm", "end_from_plane_offset_mm" })
                    if (p[k] != null) throw Invalid(k + " applies to kind=group only.");
            foreach (var end in new[] { "start", "end" })
            {
                if (p[end + "_hook"] != null) planned[end + "_hook"] = HookJson(p[end + "_hook"], end + "_hook");
                if (p[end + "_offset"] is JObject off)
                    planned[end + "_offset"] = new JObject
                    {
                        ["type"] = Choice((string)off["type"], end + "_offset.type", "cover_thickness", "leg_length"),
                        ["value_mm"] = (double?)off["value_mm"] ?? throw Invalid(end + "_offset.value_mm is required.")
                    };
            }
            if (p["on_plane_offsets_mm"] != null)
            {
                var ops = Doubles(p, "on_plane_offsets_mm");
                if (ops.Count < 1 || ops.Count > 99) throw Invalid("on_plane_offsets_mm must contain 1-99 values (mm).");
                planned["on_plane_offsets_mm"] = new JArray(ops);
            }
            if (p["from_plane_offset_mm"] != null) planned["from_plane_offset_mm"] = (double)p["from_plane_offset_mm"];
            if (p["numbering_series"] != null) planned["numbering_series"] = Series(p["numbering_series"], "numbering_series");
            if (p["uda"] is JArray uda) planned["uda"] = uda.DeepClone();
            if (group && spacingType == "target_space" && spacings.Count == 1) planned["bar_count_estimate"] = (int)Math.Floor(Dist(gs, ge) / spacings[0]) + 1;
            string what = (group ? "rebar group" + (planned["bar_count_estimate"] != null ? " (~" + planned["bar_count_estimate"] + " bars)" : "") : "single rebar") + " " + cat["grade"] + " " + cat["size"];
            if (!apply)
            {
                var pv = Preview("Create " + what + " in part " + Guid(father) + ".", planned);
                if (RebarNames.Warning((string)p["name"]) is string nameWarning) ((JArray)pv["warnings"]).Add(nameWarning);
                return pv;
            }

            var polygon = new TSM.Polygon();
            foreach (var pt in pts) polygon.Points.Add(pt);
            TSM.Reinforcement r;
            if (group)
            {
                var g = new TSM.RebarGroup { StartPoint = gs, EndPoint = ge, Size = (string)planned["size"] };
                g.SpacingType = (TSM.BaseRebarGroup.RebarGroupSpacingTypeEnum)System.Enum.Parse(typeof(TSM.BaseRebarGroup.RebarGroupSpacingTypeEnum), "SPACING_TYPE_" + spacingType.ToUpperInvariant());
                g.Polygons.Add(polygon); foreach (var s in spacings) g.Spacings.Add(s);
                if (planned["exclude_type"] != null) g.ExcludeType = Enum<TSM.BaseRebarGroup.ExcludeTypeEnum>("EXCLUDE_TYPE_" + planned["exclude_type"], "exclude_type");
                if (planned["start_from_plane_offset_mm"] != null) g.StartFromPlaneOffset = (double)planned["start_from_plane_offset_mm"];
                if (planned["end_from_plane_offset_mm"] != null) g.EndFromPlaneOffset = (double)planned["end_from_plane_offset_mm"];
                if (planned["start_hook"] != null) g.StartHook = Hook((JObject)planned["start_hook"]);
                if (planned["end_hook"] != null) g.EndHook = Hook((JObject)planned["end_hook"]);
                r = g;
            }
            else
            {
                var sr = new TSM.SingleRebar { Polygon = polygon, Size = (string)planned["size"] };
                if (planned["start_hook"] != null) sr.StartHook = Hook((JObject)planned["start_hook"]);
                if (planned["end_hook"] != null) sr.EndHook = Hook((JObject)planned["end_hook"]);
                r = sr;
            }
            r.Father = father; r.Grade = (string)planned["grade"]; r.Name = (string)planned["name"]; r.Class = (int)planned["class"];
            // shortcut: 0 mm = bars on the polygon line, as before Phase 11; the caller gives on_plane_offsets_mm for cover.
            r.OnPlaneOffsets = planned["on_plane_offsets_mm"] != null ? new ArrayList(planned["on_plane_offsets_mm"].Values<double>().ToList()) : new ArrayList { 0.0 };
            r.RadiusValues = new ArrayList { (double)cat["bend_radius_mm"] }; // RebarGroup.Insert throws "Required information missing - RadiusValues" without it
            if (planned["from_plane_offset_mm"] != null) r.FromPlaneOffset = (double)planned["from_plane_offset_mm"];
            foreach (var end in new[] { "start", "end" })
                if (planned[end + "_offset"] is JObject off)
                {
                    var t = (string)off["type"] == "leg_length" ? TSM.Reinforcement.RebarOffsetTypeEnum.OFFSET_TYPE_LEG_LENGTH : TSM.Reinforcement.RebarOffsetTypeEnum.OFFSET_TYPE_COVER_THICKNESS;
                    if (end == "start") { r.StartPointOffsetType = t; r.StartPointOffsetValue = (double)off["value_mm"]; }
                    else { r.EndPointOffsetType = t; r.EndPointOffsetValue = (double)off["value_mm"]; }
                }
            if (planned["numbering_series"] is JObject ns) r.NumberingSeries = new TSM.NumberingSeries((string)ns["prefix"], (int)ns["start_number"]);
            if (!r.Insert()) throw new TeklaException("insert_failed", "Tekla refused to insert the rebar.");
            if (planned["uda"] is JArray udas) { foreach (var u in udas.OfType<JObject>()) SetUda(r, u); r.Modify(); }
            return Created(m, r, planned, "Created " + what + ".", (row, mism) =>
            {
                var actual = BarJson(r);
                foreach (var x in actual.Properties()) row[x.Name] = x.Value;
                var view = (JObject)planned.DeepClone();
                foreach (var k in new[] { "type", "bar_count_estimate", "uda" }) view.Remove(k);
                TeklaRebar.Match(view, actual, "", mism);
                if (planned["uda"] is JArray ud)
                    foreach (var u in ud.OfType<JObject>())
                        if (!SameText(UserValue(r, (string)u["name"]), (string)u["value"])) mism.Add("uda " + u["name"] + " read back '" + UserValue(r, (string)u["name"]) + "'");
                if (r.GetNumberOfRebars() == 0) mism.Add("Tekla generated no bars");
            });
        }

        /// <summary>Hook JSON from the request. Tekla keeps its own dimensions for standard shapes (spike S9), so dimensions need custom_hook.</summary>
        internal static JObject HookJson(JToken t, string field)
        {
            var h = t as JObject ?? throw Invalid(field + " must be { shape, angle_deg, radius_mm, length_mm }.");
            string shape = Choice((string)h["shape"], field + ".shape", "no_hook", "hook_90_degrees", "hook_135_degrees", "hook_180_degrees", "custom_hook");
            var j = new JObject { ["shape"] = shape };
            bool dims = h["angle_deg"] != null || h["radius_mm"] != null || h["length_mm"] != null;
            if (shape != "custom_hook" && dims) throw Invalid(field + ": Tekla uses its own hook dimensions for " + shape + ". To give angle_deg, radius_mm or length_mm use shape custom_hook.");
            if (shape == "custom_hook")
            {
                if (h["angle_deg"] == null || h["radius_mm"] == null || h["length_mm"] == null) throw Invalid(field + ": custom_hook needs angle_deg, radius_mm and length_mm.");
                j["angle_deg"] = (double)h["angle_deg"]; j["radius_mm"] = (double)h["radius_mm"]; j["length_mm"] = (double)h["length_mm"];
                if ((double)j["radius_mm"] <= 0 || (double)j["length_mm"] <= 0) throw Invalid(field + ": radius_mm and length_mm must be positive.");
            }
            return j;
        }

        private static TSM.RebarHookData Hook(JObject j)
        {
            var h = new TSM.RebarHookData { Shape = Enum<TSM.RebarHookData.RebarHookShapeEnum>((string)j["shape"], "hook.shape") };
            if (j["angle_deg"] != null) { h.Angle = (double)j["angle_deg"]; h.Radius = (double)j["radius_mm"]; h.Length = (double)j["length_mm"]; }
            return h;
        }

        private static JObject HookRead(TSM.RebarHookData h) => h == null ? null : new JObject
        {
            ["shape"] = h.Shape.ToString().ToLowerInvariant(), ["angle_deg"] = Math.Round(h.Angle, 3), ["radius_mm"] = Math.Round(h.Radius, 3), ["length_mm"] = Math.Round(h.Length, 3)
        };

        /// <summary>Read-back JSON of a single rebar / rebar group (same keys as the create request).</summary>
        internal static JObject BarJson(TSM.Reinforcement r)
        {
            var j = new JObject
            {
                ["grade"] = r.Grade, ["size"] = RebarSize(r), ["name"] = r.Name, ["class"] = r.Class,
                ["father_part_guid"] = r.Father == null ? null : Guid(r.Father),
                ["from_plane_offset_mm"] = Math.Round(r.FromPlaneOffset, 3),
                ["on_plane_offsets_mm"] = new JArray((r.OnPlaneOffsets ?? new ArrayList()).Cast<object>().Select(Convert.ToDouble).Select(v => Math.Round(v, 3))),
                ["start_offset"] = new JObject { ["type"] = r.StartPointOffsetType == TSM.Reinforcement.RebarOffsetTypeEnum.OFFSET_TYPE_LEG_LENGTH ? "leg_length" : "cover_thickness", ["value_mm"] = Math.Round(r.StartPointOffsetValue, 3) },
                ["end_offset"] = new JObject { ["type"] = r.EndPointOffsetType == TSM.Reinforcement.RebarOffsetTypeEnum.OFFSET_TYPE_LEG_LENGTH ? "leg_length" : "cover_thickness", ["value_mm"] = Math.Round(r.EndPointOffsetValue, 3) },
                ["numbering_series"] = new JObject { ["prefix"] = r.NumberingSeries?.Prefix, ["start_number"] = r.NumberingSeries?.StartNumber },
                ["number_of_bars"] = r.GetNumberOfRebars()
            };
            switch (r)
            {
                case TSM.SingleRebar s:
                    j["points_mm"] = new JArray(s.Polygon.Points.Cast<T3D.Point>().Select(TeklaQuery.P));
                    j["start_hook"] = HookRead(s.StartHook); j["end_hook"] = HookRead(s.EndHook);
                    break;
                case TSM.RebarGroup g:
                    j["points_mm"] = g.Polygons.Count > 0 ? new JArray(((TSM.Polygon)g.Polygons[0]).Points.Cast<T3D.Point>().Select(TeklaQuery.P)) : new JArray();
                    j["start_mm"] = TeklaQuery.P(g.StartPoint); j["end_mm"] = TeklaQuery.P(g.EndPoint);
                    j["spacing_type"] = g.SpacingType.ToString().Replace("SPACING_TYPE_", "").ToLowerInvariant();
                    j["spacings_mm"] = new JArray(g.Spacings.Cast<object>().Select(Convert.ToDouble).Select(v => Math.Round(v, 3)));
                    j["exclude_type"] = g.ExcludeType.ToString().Replace("EXCLUDE_TYPE_", "").ToLowerInvariant();
                    j["start_from_plane_offset_mm"] = Math.Round(g.StartFromPlaneOffset, 3); j["end_from_plane_offset_mm"] = Math.Round(g.EndFromPlaneOffset, 3);
                    j["start_hook"] = HookRead(g.StartHook); j["end_hook"] = HookRead(g.EndHook);
                    break;
            }
            return j;
        }

        // ================= mesh =================

        /// <summary>
        /// Spike S11 (2026-11-28): Insert needs every attribute (overhangs, start/end offsets, hooks, Length/Width) and a non-empty CatalogName:
        /// a mesh catalog name, or "USER_DEFINED" for bars given by the caller.
        /// </summary>
        private JObject CreateMesh(TSM.Model m, JObject p, bool apply)
        {
            var father = Part(m, (string)p["father_part_guid"], "father_part_guid");
            string meshType = Choice((string)p["mesh_type"], "mesh_type", "rectangular", "polygon");
            var start = Point(p, "start_mm"); var end = Point(p, "end_mm");
            if (Dist(start, end) < 1) throw Invalid("start_mm and end_mm must differ (they give the longitudinal direction).");
            var planned = new JObject
            {
                ["type"] = "RebarMesh", ["father_part_guid"] = Guid(father), ["mesh_type"] = meshType,
                ["start_mm"] = TeklaQuery.P(start), ["end_mm"] = TeklaQuery.P(end),
                ["name"] = (string)p["name"] ?? "", ["class"] = (int?)p["class"] ?? 1,
                ["cross_bar_location"] = Choice((string)p["cross_bar_location"], "cross_bar_location", "above", "below")
            };
            if (p["catalog_name"] != null)
            {
                var item = _query.CatalogRows("mesh").FirstOrDefault(r => string.Equals((string)r["name"], (string)p["catalog_name"], StringComparison.OrdinalIgnoreCase))
                           ?? throw Invalid("Mesh '" + p["catalog_name"] + "' is not in the mesh catalog. Use tekla_list_catalog kind=mesh.");
                foreach (var k in new[] { "grade", "longitudinal_size", "cross_size", "longitudinal_spacing_mm", "cross_spacing_mm" })
                    if (p[k] != null) throw Invalid(k + " comes from the mesh catalog when catalog_name is given.");
                planned["catalog_name"] = (string)item["name"]; planned["grade"] = (string)item["grade"];
                planned["longitudinal_size"] = (string)item["longitudinal_size"]; planned["cross_size"] = (string)item["cross_size"];
                planned["longitudinal_spacing_mm"] = new JArray(double.Parse((string)item["longitudinal_spacing_mm"], System.Globalization.CultureInfo.InvariantCulture));
                planned["cross_spacing_mm"] = new JArray(double.Parse((string)item["cross_spacing_mm"], System.Globalization.CultureInfo.InvariantCulture));
            }
            else
            {
                planned["catalog_name"] = "USER_DEFINED";
                string grade = (string)p["grade"] ?? throw Invalid("grade is required without catalog_name.");
                planned["grade"] = (string)_rebar.Catalog(grade, (string)p["longitudinal_size"] ?? throw Invalid("longitudinal_size is required without catalog_name."))["grade"];
                planned["longitudinal_size"] = (string)_rebar.Catalog(grade, (string)p["longitudinal_size"])["size"];
                planned["cross_size"] = (string)_rebar.Catalog(grade, (string)p["cross_size"] ?? throw Invalid("cross_size is required without catalog_name."))["size"];
                foreach (var k in new[] { "longitudinal_spacing_mm", "cross_spacing_mm" })
                {
                    var v = p[k] is JArray ? Doubles(p, k) : p[k] != null ? new List<double> { (double)p[k] } : null;
                    if (v == null || v.Count == 0 || v.Any(x => x <= 0)) throw Invalid(k + " is required without catalog_name (mm, or a list of mm for varying distances).");
                    planned[k] = new JArray(v);
                }
            }
            bool varying = ((JArray)planned["longitudinal_spacing_mm"]).Count > 1 || ((JArray)planned["cross_spacing_mm"]).Count > 1;
            planned["spacing_method"] = varying ? "multiple_varying_distances" : "same_distance";
            if (meshType == "polygon") planned["polygon_mm"] = new JArray(Points(p, "polygon_mm", 3, 99).Select(TeklaQuery.P));
            else { planned["length_mm"] = Positive(p, "length_mm"); planned["width_mm"] = Positive(p, "width_mm"); }
            foreach (var k in new[] { "left_overhang_longitudinal_mm", "right_overhang_longitudinal_mm", "left_overhang_cross_mm", "right_overhang_cross_mm", "from_plane_offset_mm" })
                planned[k] = (double?)p[k] ?? throw Invalid(k + " is required (mm).");
            var ops = Doubles(p, "on_plane_offsets_mm");
            if (ops.Count < 1) throw Invalid("on_plane_offsets_mm is required (cover, mm).");
            planned["on_plane_offsets_mm"] = new JArray(ops);
            foreach (var e in new[] { "start", "end" })
            {
                var off = p[e + "_offset"] as JObject ?? throw Invalid(e + "_offset is required ({ type, value_mm }).");
                planned[e + "_offset"] = new JObject { ["type"] = Choice((string)off["type"], e + "_offset.type", "cover_thickness", "leg_length"), ["value_mm"] = (double?)off["value_mm"] ?? throw Invalid(e + "_offset.value_mm is required.") };
                planned[e + "_hook"] = p[e + "_hook"] != null ? HookJson(p[e + "_hook"], e + "_hook") : new JObject { ["shape"] = "no_hook" };
            }
            planned["cut_by_father_part_cuts"] = (bool?)p["cut_by_father_part_cuts"] ?? false;
            // Mesh grades (e.g. "R" in the SE_Asia mesh catalog) may not be in the rebar catalog: then the caller gives the bend radius.
            var bendRow = _query.CatalogRows("rebar").FirstOrDefault(r => string.Equals((string)r["grade"], (string)planned["grade"], StringComparison.OrdinalIgnoreCase) && string.Equals((string)r["size"], (string)planned["longitudinal_size"], StringComparison.OrdinalIgnoreCase));
            if (p["bend_radius_mm"] != null) planned["bend_radius_mm"] = Positive(p, "bend_radius_mm");
            else if (bendRow != null) planned["bend_radius_mm"] = (double)bendRow["bend_radius_mm"];
            else throw Invalid("Rebar " + planned["grade"] + " " + planned["longitudinal_size"] + " is not in the rebar catalog, so its bend radius is unknown: give bend_radius_mm.");
            if (p["numbering_series"] != null) planned["numbering_series"] = Series(p["numbering_series"], "numbering_series");
            string what = meshType + " mesh " + planned["catalog_name"] + " " + planned["grade"] + " " + planned["longitudinal_size"] + "/" + planned["cross_size"];
            if (!apply)
            {
                var pv = Preview("Create " + what + " in part " + Guid(father) + ".", planned);
                if (meshType == "rectangular") foreach (var wmsg in RectangleFit(father, start, end, (double)planned["length_mm"], (double)planned["width_mm"], ops[0])) ((JArray)pv["warnings"]).Add(wmsg);
                return pv;
            }

            var x = new TSM.RebarMesh
            {
                Father = father, MeshType = meshType == "polygon" ? TSM.RebarMesh.RebarMeshTypeEnum.POLYGON_MESH : TSM.RebarMesh.RebarMeshTypeEnum.RECTANGULAR_MESH,
                CatalogName = (string)planned["catalog_name"], Grade = (string)planned["grade"], Name = (string)planned["name"], Class = (int)planned["class"],
                StartPoint = start, EndPoint = end, LongitudinalSize = (string)planned["longitudinal_size"], CrossSize = (string)planned["cross_size"],
                LongitudinalSpacingMethod = varying ? TSM.RebarMesh.RebarMeshSpacingMethodEnum.SPACING_TYPE_MULTIPLE_VARYING_DISTANCES : TSM.RebarMesh.RebarMeshSpacingMethodEnum.SPACING_TYPE_SAME_DISTANCE,
                LongitudinalDistances = new ArrayList(planned["longitudinal_spacing_mm"].Values<double>().ToList()),
                CrossDistances = new ArrayList(planned["cross_spacing_mm"].Values<double>().ToList()),
                CrossBarLocation = (string)planned["cross_bar_location"] == "above" ? TSM.RebarMesh.RebarMeshCrossBarLocationEnum.LOCATION_TYPE_ABOVE : TSM.RebarMesh.RebarMeshCrossBarLocationEnum.LOCATION_TYPE_BELOW,
                LeftOverhangLongitudinal = (double)planned["left_overhang_longitudinal_mm"], RightOverhangLongitudinal = (double)planned["right_overhang_longitudinal_mm"],
                LeftOverhangCross = (double)planned["left_overhang_cross_mm"], RightOverhangCross = (double)planned["right_overhang_cross_mm"],
                FromPlaneOffset = (double)planned["from_plane_offset_mm"], OnPlaneOffsets = new ArrayList(ops),
                CutByFatherPartCuts = (bool)planned["cut_by_father_part_cuts"],
                StartHook = Hook((JObject)planned["start_hook"]), EndHook = Hook((JObject)planned["end_hook"])
            };
            if (meshType == "polygon") { var poly = new TSM.Polygon(); foreach (var pt in planned["polygon_mm"]) poly.Points.Add(TeklaQuery.Pt(pt)); x.Polygon = poly; }
            else { x.Length = (double)planned["length_mm"]; x.Width = (double)planned["width_mm"]; }
            foreach (var e in new[] { "start", "end" })
            {
                var off = (JObject)planned[e + "_offset"];
                var t = (string)off["type"] == "leg_length" ? TSM.Reinforcement.RebarOffsetTypeEnum.OFFSET_TYPE_LEG_LENGTH : TSM.Reinforcement.RebarOffsetTypeEnum.OFFSET_TYPE_COVER_THICKNESS;
                if (e == "start") { x.StartPointOffsetType = t; x.StartPointOffsetValue = (double)off["value_mm"]; } else { x.EndPointOffsetType = t; x.EndPointOffsetValue = (double)off["value_mm"]; }
            }
            if (planned["numbering_series"] is JObject ns) { x.NumberingSeries.Prefix = (string)ns["prefix"]; x.NumberingSeries.StartNumber = (int)ns["start_number"]; }
            x.RadiusValues = new ArrayList { (double)planned["bend_radius_mm"] };
            bool ok;
            try { ok = x.Insert(); } catch (Exception ex) { throw new TeklaException("insert_failed", "Tekla refused to insert the mesh: " + ex.Message); }
            if (!ok) throw new TeklaException("insert_failed", "Tekla refused to insert the mesh.");
            return Created(m, x, planned, "Created " + what + ".", (row, mism) =>
            {
                var actual = MeshJson(x);
                foreach (var kv in actual.Properties()) row[kv.Name] = kv.Value;
                var view = (JObject)planned.DeepClone();
                // Apply test 2026-11-28: Select() returns no StartPoint/EndPoint for a mesh; Tekla trims the polygon to the cover. Both are checked through the bars below.
                foreach (var k in new[] { "type", "polygon_mm", "bend_radius_mm", "start_mm", "end_mm" }) view.Remove(k);
                row["notes"] = new JArray("start_mm/end_mm are not returned by the Open API for a mesh and were not compared; bar count and position inside the part were checked."); // Tekla trims the polygon to the cover; checked by bars below
                TeklaRebar.Match(view, actual, "", mism);
                if (x.GetNumberOfRebars() == 0) mism.Add("Tekla generated no bars");
                int outside = TeklaRebar.BarsOutside(father, x);
                row["bars_outside_part"] = outside;
                if (outside > 0) mism.Add(outside + " bar(s) lie outside the father part (check start/end points, from_plane_offset_mm and on_plane_offsets_mm)");
            });
        }

        /// <summary>
        /// Apply test 2026-11-28: a rectangular mesh starts at start_mm + the on-plane cover and is not trimmed, so Length/Width must leave the cover at the far edges.
        /// Warns when length (along start->end) or width does not fit the part extent minus the cover on both sides.
        /// </summary>
        private static IEnumerable<string> RectangleFit(TSM.Part part, T3D.Point start, T3D.Point end, double length, double width, double cover)
        {
            var verts = TeklaRebar.SolidFaces(part.GetSolid()).faces.SelectMany(f => f).ToList();
            if (verts.Count == 0) yield break;
            double dl = Dist(start, end); var d = new[] { (end.X - start.X) / dl, (end.Y - start.Y) / dl, (end.Z - start.Z) / dl };
            double T(double[] v, double[] axis) => (v[0] - start.X) * axis[0] + (v[1] - start.Y) * axis[1] + (v[2] - start.Z) * axis[2];
            double tMax = verts.Max(v => T(v, d));
            if (cover + length > tMax - cover + 0.5)
                yield return "length_mm " + length + " does not fit: the part ends " + Math.Round(tMax, 1) + " mm from start_mm along start->end; with " + cover + " mm cover at both ends the mesh length can be at most " + Math.Round(tMax - 2 * cover, 1) + " mm (Tekla does not trim a rectangular mesh).";
            // width side is not given by the API: check against the largest half-extent across the direction (no false warnings)
            var h = Math.Abs(d[2]) < 0.99 ? new[] { -d[1], d[0], 0.0 } : new[] { 1.0, 0, 0 };
            double hl = Math.Sqrt(h[0] * h[0] + h[1] * h[1] + h[2] * h[2]); h = h.Select(c => c / hl).ToArray();
            var vax = new[] { d[1] * h[2] - d[2] * h[1], d[2] * h[0] - d[0] * h[2], d[0] * h[1] - d[1] * h[0] };
            double half = new[] { verts.Max(v => T(v, h)), -verts.Min(v => T(v, h)), verts.Max(v => T(v, vax)), -verts.Min(v => T(v, vax)) }.Max();
            if (cover + width > half - cover + 0.5)
                yield return "width_mm " + width + " does not fit: the part extends at most " + Math.Round(half, 1) + " mm to the side of start_mm; with " + cover + " mm cover on both sides the mesh width can be at most " + Math.Round(half - 2 * cover, 1) + " mm.";
        }

        internal static JObject MeshJson(TSM.RebarMesh x)
        {
            var j = new JObject
            {
                ["mesh_type"] = x.MeshType == TSM.RebarMesh.RebarMeshTypeEnum.POLYGON_MESH ? "polygon" : x.MeshType == TSM.RebarMesh.RebarMeshTypeEnum.RECTANGULAR_MESH ? "rectangular" : x.MeshType.ToString().ToLowerInvariant(),
                ["catalog_name"] = x.CatalogName, ["grade"] = x.Grade, ["name"] = x.Name, ["class"] = x.Class, ["father_part_guid"] = x.Father == null ? null : Guid(x.Father),
                ["start_mm"] = TeklaQuery.P(x.StartPoint), ["end_mm"] = TeklaQuery.P(x.EndPoint),
                ["longitudinal_size"] = x.LongitudinalSize, ["cross_size"] = x.CrossSize,
                ["longitudinal_spacing_mm"] = new JArray(x.LongitudinalDistances.Cast<object>().Select(Convert.ToDouble)),
                ["cross_spacing_mm"] = new JArray(x.CrossDistances.Cast<object>().Select(Convert.ToDouble)),
                ["spacing_method"] = x.LongitudinalSpacingMethod == TSM.RebarMesh.RebarMeshSpacingMethodEnum.SPACING_TYPE_MULTIPLE_VARYING_DISTANCES ? "multiple_varying_distances" : "same_distance",
                ["cross_bar_location"] = x.CrossBarLocation == TSM.RebarMesh.RebarMeshCrossBarLocationEnum.LOCATION_TYPE_BELOW ? "below" : "above",
                ["left_overhang_longitudinal_mm"] = x.LeftOverhangLongitudinal, ["right_overhang_longitudinal_mm"] = x.RightOverhangLongitudinal,
                ["left_overhang_cross_mm"] = x.LeftOverhangCross, ["right_overhang_cross_mm"] = x.RightOverhangCross,
                ["from_plane_offset_mm"] = x.FromPlaneOffset, ["on_plane_offsets_mm"] = new JArray(x.OnPlaneOffsets.Cast<object>().Select(Convert.ToDouble)),
                ["start_offset"] = new JObject { ["type"] = x.StartPointOffsetType == TSM.Reinforcement.RebarOffsetTypeEnum.OFFSET_TYPE_LEG_LENGTH ? "leg_length" : "cover_thickness", ["value_mm"] = x.StartPointOffsetValue },
                ["end_offset"] = new JObject { ["type"] = x.EndPointOffsetType == TSM.Reinforcement.RebarOffsetTypeEnum.OFFSET_TYPE_LEG_LENGTH ? "leg_length" : "cover_thickness", ["value_mm"] = x.EndPointOffsetValue },
                ["start_hook"] = HookRead(x.StartHook), ["end_hook"] = HookRead(x.EndHook), ["cut_by_father_part_cuts"] = x.CutByFatherPartCuts,
                ["numbering_series"] = new JObject { ["prefix"] = x.NumberingSeries?.Prefix, ["start_number"] = x.NumberingSeries?.StartNumber },
                ["number_of_bars"] = x.GetNumberOfRebars(),
                ["polygon_mm"] = x.Polygon == null ? null : new JArray(x.Polygon.Points.Cast<T3D.Point>().Select(TeklaQuery.P))
            };
            if (x.MeshType == TSM.RebarMesh.RebarMeshTypeEnum.RECTANGULAR_MESH) { j["length_mm"] = x.Length; j["width_mm"] = x.Width; }
            return j;
        }

        // ================= splice =================

        private JObject CreateSplice(TSM.Model m, JObject p, bool apply)
        {
            TSM.Reinforcement Bar(string field) => Single(m, (string)p[field], field) as TSM.Reinforcement is TSM.Reinforcement r && (r is TSM.RebarGroup || r is TSM.SingleRebar) && !(r is TSM.SingleRebar s && s.GetRebarSet() != null)
                ? r : throw Invalid(field + " must be a rebar group or single rebar (not a bar generated by a rebar set).");
            var r1 = Bar("rebar1_guid"); var r2 = Bar("rebar2_guid");
            if (Guid(r1) == Guid(r2)) throw Invalid("rebar1_guid and rebar2_guid must differ.");
            string type = Choice((string)p["type"], "type", "lap_right", "lap_left", "lap_both", "muff", "weld");
            var planned = new JObject
            {
                ["type"] = type, ["rebar1_guid"] = Guid(r1), ["rebar2_guid"] = Guid(r2),
                ["offset_mm"] = (double?)p["offset_mm"] ?? throw Invalid("offset_mm is required (mm)."),
                ["bar_positions"] = Choice((string)p["bar_positions"], "bar_positions", "on_top", "parallel")
            };
            if (type.StartsWith("lap")) planned["lap_length_mm"] = Positive(p, "lap_length_mm");
            else if (p["lap_length_mm"] != null) throw Invalid("lap_length_mm applies to lap splices only.");
            if (p["clearance_mm"] != null) planned["clearance_mm"] = (double)p["clearance_mm"];
            var before = new JObject { ["rebar1_mm"] = BarLine(r1), ["rebar2_mm"] = BarLine(r2) };
            string what = type.Replace('_', ' ') + " splice between " + Guid(r1) + " and " + Guid(r2);
            var preview = Preview("Create " + what + ". Tekla extends or shortens the bars of both rebars.", planned);
            preview["objects"] = new JArray(TeklaQuery.Brief(r1), TeklaQuery.Brief(r2));
            if (!apply) return preview;

            var sp = new TSM.RebarSplice
            {
                RebarGroup1 = r1, RebarGroup2 = r2, Offset = (double)planned["offset_mm"],
                Type = Enum<TSM.RebarSplice.RebarSpliceTypeEnum>("SPLICE_TYPE_" + type, "type"),
                BarPositions = (string)planned["bar_positions"] == "on_top" ? TSM.RebarSplice.RebarSpliceBarPositionsEnum.SPLICE_BAR_ON_TOP : TSM.RebarSplice.RebarSpliceBarPositionsEnum.SPLICE_BAR_PARALLEL
            };
            if (planned["lap_length_mm"] != null) sp.LapLength = (double)planned["lap_length_mm"];
            if (planned["clearance_mm"] != null) sp.Clearance = (double)planned["clearance_mm"];
            if (!sp.Insert()) throw new TeklaException("insert_failed", "Tekla refused to insert the splice.");
            m.CommitChanges();
            sp.Select(); r1.Select(); r2.Select();
            var actual = new JObject
            {
                ["guid"] = Guid(sp), ["id"] = sp.Identifier.ID, ["type"] = sp.Type.ToString().Replace("SPLICE_TYPE_", "").ToLowerInvariant(),
                ["rebar1_guid"] = sp.RebarGroup1 == null ? null : Guid(sp.RebarGroup1), ["rebar2_guid"] = sp.RebarGroup2 == null ? null : Guid(sp.RebarGroup2),
                ["lap_length_mm"] = sp.LapLength, ["offset_mm"] = sp.Offset, ["clearance_mm"] = sp.Clearance,
                ["bar_positions"] = sp.BarPositions == TSM.RebarSplice.RebarSpliceBarPositionsEnum.SPLICE_BAR_ON_TOP ? "on_top" : "parallel",
                ["rebar1_before_mm"] = before["rebar1_mm"], ["rebar1_after_mm"] = BarLine(r1), ["rebar2_before_mm"] = before["rebar2_mm"], ["rebar2_after_mm"] = BarLine(r2)
            };
            var mism = new JArray();
            TeklaRebar.Match(planned, actual, "", mism);
            return Applied("Created " + what + ".", new TSM.ModelObject[] { sp }, new JArray(actual), mism);
        }

        /// <summary>First bar polyline of a rebar (to show how a splice changed it).</summary>
        private static JArray BarLine(TSM.Reinforcement r)
        {
            var gs = r.GetRebarGeometries(false);
            return gs.Count == 0 ? new JArray() : new JArray(((TSM.RebarGeometry)gs[0]).Shape.Points.Cast<T3D.Point>().Select(TeklaQuery.P));
        }

        private static string Choice(string value, string field, params string[] allowed)
        {
            string v = (value ?? "").Trim().ToLowerInvariant();
            return allowed.Contains(v) ? v : throw Invalid(field + " must be one of " + string.Join(", ", allowed) + ".");
        }
    }
}
