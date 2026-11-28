using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using T3D = Tekla.Structures.Geometry3d;
using TSM = Tekla.Structures.Model;
using W = TeklaMcp.Tekla.TeklaWrite;

namespace TeklaMcp.Tekla
{
    /// <summary>
    /// Rebar sets (Phase 9): create a set, its modifiers and additions, and read their details.
    /// Spike S9 (2026-11-28): the child bars exist only after CommitChanges. Leg face OffsetType FROM_LEGFACE_BAR_EDGE puts the bar edge
    /// on the face, and AdditonalOffset then equals the cover. The Offset value reads back 0 and is ignored.
    /// Cover is the caller's value. It is measured from the bar geometry after apply, corrected once through AdditonalOffset, and checked.
    /// </summary>
    internal sealed class TeklaRebar
    {
        public const double CoverTol = 1.0; // mm, measured cover vs requested
        private const double Tol = 0.5;     // mm, geometry read-back
        public const int MaxLegFaces = 20, MaxGuidelines = 10, MaxZones = 20;

        private readonly TeklaSession _session;
        private readonly TeklaQuery _query;
        public TeklaRebar(TeklaSession session, TeklaQuery query) { _session = session; _query = query; }

        private sealed class Face { public List<T3D.Point> Pts; public double Cover; public bool Reversed; }

        // ================= create set =================

        public JObject CreateSet(TSM.Model m, JObject p, bool apply)
        {
            var father = W.Part(m, (string)p["father_part_guid"], "father_part_guid");
            var cat = Catalog((string)p["grade"], (string)p["size"]);
            var faces = Faces(p["leg_faces"], "leg_faces");
            var guides = Guidelines(p["guidelines"]);
            int layer = (int?)p["layer_order_number"] ?? 1;
            if (layer < 1) throw W.Invalid("layer_order_number must be 1 or more.");
            var planned = new JObject
            {
                ["type"] = "RebarSet", ["father_part_guid"] = W.Guid(father),
                ["grade"] = (string)cat["grade"], ["size"] = (string)cat["size"], ["name"] = (string)p["name"] ?? "", ["class"] = (int?)p["class"] ?? 1,
                ["bend_radius_mm"] = (double)cat["bend_radius_mm"], ["layer_order_number"] = layer, ["close_shape"] = (bool?)p["close_shape"] ?? false,
                ["leg_faces"] = FacesJson(faces), ["guidelines"] = guides,
                ["note"] = "Bar count and cover are measured from the generated bars after apply."
            };
            string what = "rebar set " + cat["grade"] + " " + cat["size"] + " with " + faces.Count + " leg face(s)";
            if (!apply) return W.Preview("Create " + what + " in part " + W.Guid(father) + ".", planned);

            var s = new TSM.RebarSet { LayerOrderNumber = layer, CloseShape = (bool)planned["close_shape"], FatherPart = father };
            s.RebarProperties.Name = (string)planned["name"]; s.RebarProperties.Grade = (string)planned["grade"]; s.RebarProperties.Size = (string)planned["size"];
            s.RebarProperties.Class = (int)planned["class"]; s.RebarProperties.BendingRadius = (double)planned["bend_radius_mm"];
            foreach (var f in faces) s.LegFaces.Add(LegFace(f));
            foreach (JObject g in guides) s.Guidelines.Add(Guideline(g));
            if (!s.Insert()) throw new TeklaException("insert_failed", "Tekla refused to insert the rebar set.");
            m.CommitChanges();
            var mism = new JArray();
            var covers = FixCover(m, s, s, o => ((TSM.RebarSet)o).LegFaces, faces, mism);
            s.Select();
            var row = SetJson(s, false, 0);
            row["cover_check"] = covers;
            row["notes"] = Notes(planned, row);
            Match(SetView(planned), row, "", mism);
            if ((int)row["bars"]["number_of_bars"] == 0) mism.Add("the set has no bars after apply");
            return W.Applied("Created " + what + ", " + row["bars"]["number_of_bars"] + " bar(s).", new TSM.ModelObject[] { s }, new JArray(row), mism);
        }

        // ================= modifiers =================

        /// <summary>kind: end_detail | splitter | property</summary>
        public JObject CreateModifier(TSM.Model m, JObject p, bool apply, string kind)
        {
            var set = Set(m, p);
            var curve = W.Points(p, "curve_mm", 2, 99);
            var bars = W.Enum<TSM.BaseRebarModifier.BarsAffectedEnum>((string)p["bars_affected"] ?? "all_bars", "bars_affected");
            var planned = new JObject
            {
                ["type"] = kind == "end_detail" ? "RebarEndDetailModifier" : kind == "splitter" ? "RebarSplitter" : "RebarPropertyModifier",
                ["rebar_set_guid"] = W.Guid(set), ["curve_mm"] = new JArray(curve.Select(TeklaQuery.P)), ["bars_affected"] = bars.ToString().ToLowerInvariant()
            };
            if (p["first_affected_bar"] != null) planned["first_affected_bar"] = (int)p["first_affected_bar"];

            TSM.BaseRebarModifier mod;
            switch (kind)
            {
                case "end_detail": mod = EndDetail(p, planned); break;
                case "splitter": mod = Splitter(p, planned); break;
                case "property": mod = PropertyModifier(p, planned, set); break;
                default: throw new TeklaException("unknown_action", "Unknown rebar modifier: " + kind);
            }
            string what = kind == "end_detail" ? "rebar end detail modifier" : kind == "splitter" ? "rebar splitter" : "rebar property modifier";
            if (!apply) return W.Preview("Create " + what + " on rebar set " + W.Guid(set) + ".", planned);

            mod.Father = set; mod.BarsAffected = bars;
            if (planned["first_affected_bar"] != null) mod.FirstAffectedBar = (int)planned["first_affected_bar"];
            foreach (var pt in curve) mod.Curve.AddContourPoint(new TSM.ContourPoint(pt, null));
            if (!mod.Insert()) throw new TeklaException("insert_failed", "Tekla refused to insert the " + what + ".");
            m.CommitChanges();
            mod.Select(); set.Select();
            var row = ModifierJson(mod);
            row["set_bars_after"] = Bars(set);
            var mism = new JArray();
            var view = (JObject)planned.DeepClone(); view.Remove("type");
            Match(view, row, "", mism);
            if ((int)row["set_bars_after"]["number_of_bars"] == 0) mism.Add("the rebar set has no bars after apply");
            return W.Applied("Created " + what + ".", new TSM.ModelObject[] { mod }, new JArray(row), mism);
        }

        private TSM.BaseRebarModifier EndDetail(JObject p, JObject planned)
        {
            var hook = p["hook"] as JObject; var crank = p["cranking"] as JObject; var thread = p["threading"] as JObject;
            if (hook == null && crank == null && thread == null) throw W.Invalid("Give hook, cranking or threading.");
            if (hook != null && crank != null) throw W.Invalid("hook and cranking cannot be in one end detail modifier.");
            var ed = new TSM.RebarEndDetailModifier();
            if (hook != null)
            {
                var shape = W.Enum<TSM.RebarHookData.RebarHookShapeEnum>(Req(hook, "shape", "hook"), "hook.shape");
                var h = new JObject { ["shape"] = shape.ToString().ToLowerInvariant() };
                // Apply test 2026-11-28: standard shapes keep Tekla's own dimensions (90 deg: radius 24, length 125 for size 12); only custom_hook keeps the given values.
                if (shape != TSM.RebarHookData.RebarHookShapeEnum.CUSTOM_HOOK && (hook["angle_deg"] != null || hook["radius_mm"] != null || hook["length_mm"] != null))
                    throw W.Invalid("Tekla uses its own hook dimensions for " + h["shape"] + ". To give angle_deg, radius_mm or length_mm use shape custom_hook.");
                if (shape == TSM.RebarHookData.RebarHookShapeEnum.CUSTOM_HOOK && (hook["angle_deg"] == null || hook["radius_mm"] == null || hook["length_mm"] == null))
                    throw W.Invalid("custom_hook needs angle_deg, radius_mm and length_mm.");
                ed.RebarHook.Shape = shape; ed.EndType = TSM.RebarEndDetailModifier.EndTypeEnum.HOOK;
                if (hook["angle_deg"] != null) { ed.RebarHook.Angle = (double)hook["angle_deg"]; h["angle_deg"] = (double)hook["angle_deg"]; }
                if (hook["radius_mm"] != null) { ed.RebarHook.Radius = Pos(hook, "radius_mm", "hook"); h["radius_mm"] = (double)hook["radius_mm"]; }
                if (hook["length_mm"] != null) { ed.RebarHook.Length = Pos(hook, "length_mm", "hook"); h["length_mm"] = (double)hook["length_mm"]; }
                planned["hook"] = h;
            }
            if (crank != null)
            {
                var c = new JObject();
                string t = Req(crank, "cranking_type", "cranking");
                ed.RebarCranking.CrankingType = W.Enum<TSM.RebarCrankingNullable.EndCrankingTypeEnum>(t + "_cranking", "cranking.cranking_type");
                c["cranking_type"] = t.ToLowerInvariant();
                ed.EndType = TSM.RebarEndDetailModifier.EndTypeEnum.CRANKING;
                if (crank["cranked_length_type"] != null) { ed.RebarCranking.CrankedLengthType = W.Enum<TSM.RebarCranking.CrankedLengthTypeEnum>((string)crank["cranked_length_type"], "cranking.cranked_length_type"); c["cranked_length_type"] = ((string)crank["cranked_length_type"]).ToLowerInvariant(); }
                if (crank["cranked_distance_mm"] != null) { ed.RebarCranking.CrankedDistance = (double)crank["cranked_distance_mm"]; c["cranked_distance_mm"] = (double)crank["cranked_distance_mm"]; }
                if (crank["cranked_offset_mm"] != null) { ed.RebarCranking.CrankedOffset = (double)crank["cranked_offset_mm"]; c["cranked_offset_mm"] = (double)crank["cranked_offset_mm"]; }
                if (crank["cranked_ratio"] != null) { ed.RebarCranking.CrankedRatio = (double)crank["cranked_ratio"]; c["cranked_ratio"] = (double)crank["cranked_ratio"]; }
                if (crank["crank_straight_length_mm"] != null) { ed.RebarCranking.CrankStraightLength = (double)crank["crank_straight_length_mm"]; c["crank_straight_length_mm"] = (double)crank["crank_straight_length_mm"]; }
                if (crank["crank_rotation_deg"] != null) { ed.RebarCranking.CrankRotation = (double)crank["crank_rotation_deg"]; c["crank_rotation_deg"] = (double)crank["crank_rotation_deg"]; }
                planned["cranking"] = c;
            }
            if (thread != null)
            {
                var th = new JObject { ["threading_type"] = Req(thread, "threading_type", "threading") };
                ed.RebarThreading.ThreadingType = (string)th["threading_type"];
                if (thread["length_mm"] != null) { ed.RebarThreading.Length = Pos(thread, "length_mm", "threading"); th["length_mm"] = (double)thread["length_mm"]; }
                if (thread["extra_fabrication_length_mm"] != null) { ed.RebarThreading.ExtraFabricationLength = (double)thread["extra_fabrication_length_mm"]; th["extra_fabrication_length_mm"] = (double)thread["extra_fabrication_length_mm"]; }
                planned["threading"] = th;
            }
            return ed;
        }

        private static TSM.BaseRebarModifier Splitter(JObject p, JObject planned)
        {
            var sp = new TSM.RebarSplitter();
            string type = (string)p["split_type"] ?? throw W.Invalid("split_type is required (lapping or cranking).");
            sp.SplitType = W.Enum<TSM.RebarSplitter.SplitTypeEnum>(type, "split_type");
            planned["split_type"] = type.ToLowerInvariant();
            if (sp.SplitType == TSM.RebarSplitter.SplitTypeEnum.LAPPING)
            {
                var lap = p["lapping"] as JObject ?? throw W.Invalid("lapping is required when split_type is lapping.");
                var l = new JObject { ["lapping_type"] = Req(lap, "lapping_type", "lapping").ToLowerInvariant() };
                sp.Lapping.LappingType = W.Enum<TSM.RebarLapping.LappingTypeEnum>(l["lapping_type"] + "_lapping", "lapping.lapping_type");
                if (lap["lap_length_mm"] != null) { sp.Lapping.LapLength = Pos(lap, "lap_length_mm", "lapping"); l["lap_length_mm"] = (double)lap["lap_length_mm"]; }
                if (lap["lap_side"] != null) { sp.Lapping.LapSide = W.Enum<TSM.RebarLapping.LapSideEnum>("lap_" + lap["lap_side"], "lapping.lap_side"); l["lap_side"] = ((string)lap["lap_side"]).ToLowerInvariant(); }
                if (lap["lap_placement"] != null) { sp.Lapping.LapPlacement = W.Enum<TSM.RebarLapping.LapPlacementEnum>((string)lap["lap_placement"], "lapping.lap_placement"); l["lap_placement"] = ((string)lap["lap_placement"]).ToLowerInvariant(); }
                planned["lapping"] = l;
            }
            else
            {
                var crank = p["cranking"] as JObject ?? throw W.Invalid("cranking is required when split_type is cranking.");
                var c = new JObject { ["cranking_type"] = Req(crank, "cranking_type", "cranking").ToLowerInvariant() };
                sp.Cranking.CrankingType = W.Enum<TSM.RebarCranking.CrankingTypeEnum>(c["cranking_type"] + "_cranking", "cranking.cranking_type");
                if (crank["crank_side"] != null) { sp.Cranking.CrankSide = W.Enum<TSM.RebarCranking.CrankSideEnum>("crank_" + crank["crank_side"], "cranking.crank_side"); c["crank_side"] = ((string)crank["crank_side"]).ToLowerInvariant(); }
                if (crank["cranked_length_type"] != null) { sp.Cranking.CrankedLengthType = W.Enum<TSM.RebarCranking.CrankedLengthTypeEnum>((string)crank["cranked_length_type"], "cranking.cranked_length_type"); c["cranked_length_type"] = ((string)crank["cranked_length_type"]).ToLowerInvariant(); }
                if (crank["cranked_distance_mm"] != null) { sp.Cranking.CrankedDistance = (double)crank["cranked_distance_mm"]; c["cranked_distance_mm"] = (double)crank["cranked_distance_mm"]; }
                if (crank["cranked_offset_mm"] != null) { sp.Cranking.CrankedOffset = (double)crank["cranked_offset_mm"]; c["cranked_offset_mm"] = (double)crank["cranked_offset_mm"]; }
                if (crank["cranked_ratio"] != null) { sp.Cranking.CrankedRatio = (double)crank["cranked_ratio"]; c["cranked_ratio"] = (double)crank["cranked_ratio"]; }
                if (crank["crank_straight_length_mm"] != null) { sp.Cranking.CrankStraightLength = (double)crank["crank_straight_length_mm"]; c["crank_straight_length_mm"] = (double)crank["crank_straight_length_mm"]; }
                if (crank["crank_rotation_deg"] != null) { sp.Cranking.CrankRotation = (double)crank["crank_rotation_deg"]; c["crank_rotation_deg"] = (double)crank["crank_rotation_deg"]; }
                planned["cranking"] = c;
            }
            if (p["split_offset_mm"] != null) { sp.SplitOffset = (double)p["split_offset_mm"]; planned["split_offset_mm"] = (double)p["split_offset_mm"]; }
            if (p["stagger_type"] != null) { sp.StaggerType = W.Enum<TSM.RebarSplitter.StaggerTypeEnum>((string)p["stagger_type"], "stagger_type"); planned["stagger_type"] = ((string)p["stagger_type"]).ToLowerInvariant(); }
            if (p["stagger_offset_mm"] != null) { sp.StaggerOffset = (double)p["stagger_offset_mm"]; planned["stagger_offset_mm"] = (double)p["stagger_offset_mm"]; }
            return sp;
        }

        private TSM.BaseRebarModifier PropertyModifier(JObject p, JObject planned, TSM.RebarSet set)
        {
            var props = p["properties"] as JObject;
            if (props == null || !props.Properties().Any()) throw W.Invalid("properties must contain at least one of name, grade, size, class.");
            var pm = new TSM.RebarPropertyModifier();
            var j = new JObject();
            if (props["grade"] != null || props["size"] != null)
            {
                var cat = Catalog((string)props["grade"] ?? set.RebarProperties.Grade, (string)props["size"] ?? set.RebarProperties.Size);
                if (props["grade"] != null) { pm.RebarProperties.Grade = (string)cat["grade"]; j["grade"] = (string)cat["grade"]; }
                if (props["size"] != null) { pm.RebarProperties.Size = (string)cat["size"]; pm.RebarProperties.BendingRadius = (double)cat["bend_radius_mm"]; j["size"] = (string)cat["size"]; }
            }
            if (props["name"] != null) { pm.RebarProperties.Name = (string)props["name"]; j["name"] = (string)props["name"]; }
            if (props["class"] != null) { pm.RebarProperties.Class = (int)props["class"]; j["class"] = (int)props["class"]; }
            planned["properties"] = j;
            if (p["grouping_type"] != null) { pm.GroupingType = W.Enum<TSM.RebarPropertyModifier.GroupingTypeEnum>((string)p["grouping_type"], "grouping_type"); planned["grouping_type"] = ((string)p["grouping_type"]).ToLowerInvariant(); }
            return pm;
        }

        // ================= set addition =================

        public JObject CreateAddition(TSM.Model m, JObject p, bool apply)
        {
            var set = Set(m, p);
            var faces = Faces(p["leg_faces"], "leg_faces");
            var planned = new JObject { ["type"] = "RebarSetAddition", ["rebar_set_guid"] = W.Guid(set), ["leg_faces"] = FacesJson(faces) };
            if (!apply) return W.Preview("Add " + faces.Count + " leg face(s) to rebar set " + W.Guid(set) + ".", planned);

            var a = new TSM.RebarSetAddition { Father = set };
            foreach (var f in faces) a.LegFaces.Add(LegFace(f));
            if (!a.Insert()) throw new TeklaException("insert_failed", "Tekla refused to insert the rebar set addition.");
            m.CommitChanges();
            var mism = new JArray();
            // Apply test 2026-11-28: Modify() of an addition gives wrong covers, so its cover is measured and reported, not corrected.
            var covers = FixCover(m, a, set, o => ((TSM.RebarSetAddition)o).LegFaces, faces, mism, correct: false);
            a.Select(); set.Select();
            var row = new JObject
            {
                ["guid"] = W.Guid(a), ["id"] = a.Identifier.ID, ["type"] = "RebarSetAddition", ["rebar_set_guid"] = W.Guid(set),
                ["leg_faces"] = LegFacesJson(a.LegFaces), ["cover_check"] = covers, ["set_bars_after"] = Bars(set)
            };
            var view = StripCover((JArray)planned["leg_faces"]); foreach (JObject f in view) f.Remove("reversed");
            Match(new JObject { ["leg_faces"] = view }, row, "", mism);
            row["notes"] = new JArray("Tekla reads an addition back without its rebar set (Father); rebar_set_guid is the requested set.");
            return W.Applied("Added " + faces.Count + " leg face(s) to the rebar set.", new TSM.ModelObject[] { a }, new JArray(row), mism);
        }

        // ================= details (READ) =================

        /// <summary>args: guid, include_bar_geometry, bar_limit</summary>
        public JObject Details(JObject a)
        {
            var m = _session.RequireModel();
            return TeklaQuery.InGlobal(m, () =>
            {
                var o = W.Single(m, (string)a["guid"], "guid");
                bool geo = (bool?)a["include_bar_geometry"] ?? false;
                int limit = (int?)a["bar_limit"] ?? 50;
                switch (o)
                {
                    case TSM.RebarSet s: return SetJson(s, geo, limit);
                    case TSM.BaseRebarModifier mod: var r = ModifierJson(mod); if (mod.Father != null) r["set_bars"] = Bars(mod.Father); return r;
                    case TSM.RebarSetAddition ad:
                        return new JObject { ["guid"] = W.Guid(ad), ["id"] = ad.Identifier.ID, ["type"] = "RebarSetAddition", ["rebar_set_guid"] = ad.Father == null ? null : W.Guid(ad.Father), ["leg_faces"] = LegFacesJson(ad.LegFaces) };
                    case TSM.Reinforcement re:
                        var row = TeklaQuery.Brief(re); TeklaQuery.AddQuantities(re, row);
                        var owner = (re as TSM.SingleRebar)?.GetRebarSet();
                        if (owner != null) row["rebar_set_guid"] = W.Guid(owner);
                        row["bar_geometry"] = Geometry(new[] { re }, limit);
                        return row;
                    default: throw W.Invalid("guid must be a rebar set, rebar modifier, rebar set addition or rebar (got " + o.GetType().Name + ").");
                }
            });
        }

        public const int MaxCheckBars = 5000;

        /// <summary>
        /// READ check of bars against their part's solid (Phase 11): cover below min_cover_mm (caller's value), bars crossing the part surface,
        /// bars outside the part, invalid geometry. args: guids (parts, rebar sets, rebars), min_cover_mm, issues_only, offset, limit.
        /// </summary>
        public JObject Check(JObject a)
        {
            var m = _session.RequireModel();
            return TeklaQuery.InGlobal(m, () =>
            {
                double? minCover = (double?)a["min_cover_mm"];
                if (minCover == null || minCover < 0) throw W.Invalid("min_cover_mm is required (mm, 0 or more).");
                bool issuesOnly = (bool?)a["issues_only"] ?? true;
                bool extensionsAreIssues = (bool?)a["extensions_are_issues"] ?? false;
                int offset = (int?)a["offset"] ?? 0, limit = (int?)a["limit"] ?? 100;
                var (found, missing) = TeklaQuery.Fetch(m, a["guids"]);
                if (missing.Count > 0) throw W.Invalid("Objects not found: " + string.Join(", ", missing.Take(20)));
                var bars = new List<(TSM.Reinforcement bar, TSM.Part part, TSM.RebarSet set)>();
                var seen = new HashSet<Guid>();
                void Add(TSM.Reinforcement r, TSM.Part part, TSM.RebarSet set) { if (seen.Add(r.Identifier.GUID)) bars.Add((r, part, set)); }
                foreach (var o in found)
                    switch (o)
                    {
                        case TSM.Part p: foreach (var r in TeklaQuery.Each(p.GetReinforcements()).OfType<TSM.Reinforcement>()) Add(r, p, (r as TSM.SingleRebar)?.GetRebarSet()); break;
                        case TSM.RebarSet s: foreach (var r in Children(s)) Add(r, s.FatherPart, s); break;
                        case TSM.Reinforcement r: Add(r, r.Father as TSM.Part, (r as TSM.SingleRebar)?.GetRebarSet()); break;
                        default: throw W.Invalid("guids must be parts, rebar sets or rebars (got " + o.GetType().Name + ").");
                    }
                if (bars.Count > MaxCheckBars) throw W.Invalid(bars.Count + " rebar objects to check; the limit is " + MaxCheckBars + ". Check fewer parts per call.");

                var faces = new Dictionary<Guid, (TSM.Solid solid, IList<IList<double[]>> faces, IList<double[]> normals, IList<IList<IList<double[]>>> holes)>();
                var rows = new List<JObject>();
                int belowCover = 0, crossing = 0, outside = 0, invalid = 0, noPart = 0, extending = 0;
                var others = new Dictionary<Guid, TSM.Solid>();
                foreach (var (bar, part, set) in bars)
                {
                    var row = new JObject { ["guid"] = W.Guid(bar), ["type"] = bar.GetType().Name, ["name"] = bar.Name, ["size"] = W.RebarSize(bar), ["number_of_bars"] = bar.GetNumberOfRebars() };
                    if (set != null) row["rebar_set_guid"] = W.Guid(set);
                    var issues = new JArray();
                    bool valid = bar.IsGeometryValid();
                    if (!valid) { issues.Add("invalid_geometry"); invalid++; }
                    if (part == null) { issues.Add("no_father_part"); noPart++; row["issues"] = issues; rows.Add(row); continue; }
                    row["part_guid"] = W.Guid(part);
                    if (!faces.TryGetValue(part.Identifier.GUID, out var pf)) { var so = part.GetSolid(); var sf = SolidFaces(so); faces[part.Identifier.GUID] = pf = (so, sf.faces, sf.normals, sf.holes); }
                    double? cover = null; bool cross = false; var outsidePts = new List<T3D.Point>();
                    foreach (TSM.RebarGeometry g in bar.GetRebarGeometries(false))
                    {
                        var line = g.Shape.Points.Cast<T3D.Point>().Select(q => new[] { q.X, q.Y, q.Z }).ToList();
                        var c = RebarMath.CoverToFaces(line, g.Diameter, pf.faces, 50, pf.normals, pf.holes);
                        if (c != null && (cover == null || c < cover)) cover = c;
                        var pts = g.Shape.Points.Cast<T3D.Point>().ToList();
                        for (int i = 0; i + 1 < pts.Count && !cross; i++)
                            cross = pf.solid.Intersect(new T3D.LineSegment(pts[i], pts[i + 1])).Cast<T3D.Point>().Any(x => Distance(x, pts[i]) > 1 && Distance(x, pts[i + 1]) > 1);
                        foreach (var q in RebarMath.Sample(line, 200)) { var tp = new T3D.Point(q[0], q[1], q[2]); if (!Inside(pf.solid, tp)) outsidePts.Add(tp); }
                    }
                    // Bars that leave the part on purpose (starter bars, laps) continue inside another part: report them apart from real issues.
                    var into = new HashSet<string>(); int orphan = 0;
                    foreach (var q in outsidePts) { var host = PartAt(m, q, part, others); if (host != null) into.Add(host); else orphan++; }
                    if (into.Count > 0) row["extends_into_parts"] = new JArray(into);
                    if (outsidePts.Count > 0) row["points_outside_part"] = outsidePts.Count;
                    bool explained = outsidePts.Count > 0 && orphan == 0;
                    if (explained && !extensionsAreIssues) { extending++; cross = false; }
                    bool outsideBar = extensionsAreIssues ? outsidePts.Count > 0 : orphan > 0;
                    if (orphan > 0) row["points_outside_all_parts"] = orphan;
                    row["min_cover_mm"] = cover == null ? null : (JToken)Math.Round(cover.Value, 1);
                    if (cover != null && cover < minCover - 0.05) { issues.Add("cover_below_min"); belowCover++; }
                    if (cross) { issues.Add("crosses_part_surface"); crossing++; }
                    if (outsideBar) { issues.Add("outside_part"); outside++; }
                    row["issues"] = issues;
                    if (!issuesOnly || issues.Count > 0) rows.Add(row);
                }
                return new JObject
                {
                    ["checked_rebar_objects"] = bars.Count, ["min_cover_mm"] = minCover,
                    ["issue_counts"] = new JObject { ["cover_below_min"] = belowCover, ["crosses_part_surface"] = crossing, ["outside_part"] = outside, ["invalid_geometry"] = invalid, ["no_father_part"] = noPart },
                    ["extending_into_other_parts"] = extending, ["extensions_are_issues"] = extensionsAreIssues,
                    ["total"] = rows.Count, ["offset"] = offset, ["items"] = new JArray(rows.Skip(offset).Take(limit)),
                    ["method"] = "Cover = smallest distance from the bar centre line (sampled every 50 mm, inside the part only) to a face of the part solid it projects onto, minus the bar radius. Openings (inner face loops) are not counted as surface. A bar whose outside points (sampled every 200 mm) all lie inside other parts (starter bars, laps) is listed in extends_into_parts and is not an issue unless extensions_are_issues is true; outside_part = points outside every part."
                };
            });
        }

        /// <summary>GUID of a part other than "father" whose solid contains p, or null.</summary>
        private static string PartAt(TSM.Model m, T3D.Point p, TSM.Part father, Dictionary<Guid, TSM.Solid> cache)
        {
            var en = m.GetModelObjectSelector().GetObjectsByBoundingBox(new T3D.Point(p.X - 1, p.Y - 1, p.Z - 1), new T3D.Point(p.X + 1, p.Y + 1, p.Z + 1));
            foreach (var part in TeklaQuery.Each(en).OfType<TSM.Part>())
            {
                if (part.Identifier.GUID == father.Identifier.GUID) continue;
                if (!cache.TryGetValue(part.Identifier.GUID, out var s)) cache[part.Identifier.GUID] = s = part.GetSolid();
                if (Inside(s, p)) return part.Identifier.GUID.ToString();
            }
            return null;
        }

        /// <summary>Every solid face: outer loop, inner loops (openings) and outward normal, global mm.</summary>
        internal static (IList<IList<double[]>> faces, IList<double[]> normals, IList<IList<IList<double[]>>> holes) SolidFaces(TSM.Solid s)
        {
            var list = new List<IList<double[]>>(); var normals = new List<double[]>(); var holes = new List<IList<IList<double[]>>>();
            var fe = s.GetFaceEnumerator();
            while (fe.MoveNext())
            {
                var nv = fe.Current.Normal;
                var le = fe.Current.GetLoopEnumerator();
                var loops = new List<IList<double[]>>();
                while (le.MoveNext())
                {
                    var ve = le.Current.GetVertexEnumerator(); var pts = new List<double[]>();
                    while (ve.MoveNext()) pts.Add(new[] { ve.Current.X, ve.Current.Y, ve.Current.Z });
                    if (pts.Count >= 3) loops.Add(pts);
                }
                if (loops.Count == 0) continue;
                list.Add(loops[0]); normals.Add(new[] { nv.X, nv.Y, nv.Z }); holes.Add(loops.Skip(1).ToList());   // Tekla: first loop = outer boundary
            }
            return (list, normals, holes);
        }

        /// <summary>Number of bars (geometries) of r with a vertex outside the part solid.</summary>
        internal static int BarsOutside(TSM.Part part, TSM.Reinforcement r)
        {
            var solid = part.GetSolid(); int n = 0;
            foreach (TSM.RebarGeometry g in r.GetRebarGeometries(false))
                if (g.Shape.Points.Cast<T3D.Point>().Any(q => !Inside(solid, q))) n++;
            return n;
        }

        /// <summary>Ray parity test: odd number of surface crossings from p to a far point = inside.</summary>
        private static bool Inside(TSM.Solid s, T3D.Point p)
        {
            var far = new T3D.Point(p.X + 1e7, p.Y + 1234.5, p.Z + 567.8);
            var hits = s.Intersect(new T3D.LineSegment(p, far)).Cast<T3D.Point>().ToList();
            var distinct = new List<T3D.Point>();
            foreach (var h in hits) if (!distinct.Any(d => Distance(d, h) < 0.5)) distinct.Add(h);
            return distinct.Count % 2 == 1;
        }

        private static double Distance(T3D.Point a, T3D.Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) + (a.Z - b.Z) * (a.Z - b.Z));

        internal JObject SetJson(TSM.RebarSet s, bool geometry, int limit)
        {
            var bars = Children(s);
            var lines = BarLines(bars);
            var faces = LegFacesJson(s.LegFaces);
            for (int i = 0; i < s.LegFaces.Count; i++)
            {
                var c = RebarMath.Cover(Pts(s.LegFaces[i].Contour), lines);
                faces[i]["measured_cover_mm"] = c == null ? null : (JToken)Math.Round(c.Value, 1);
            }
            var r = new JObject
            {
                ["guid"] = W.Guid(s), ["id"] = s.Identifier.ID, ["type"] = "RebarSet",
                ["name"] = s.RebarProperties.Name, ["grade"] = s.RebarProperties.Grade, ["size"] = s.RebarProperties.Size, ["class"] = s.RebarProperties.Class,
                ["bend_radius_mm"] = R(s.RebarProperties.BendingRadius), ["layer_order_number"] = s.LayerOrderNumber, ["close_shape"] = s.CloseShape,
                ["frozen_state"] = s.FrozenState.ToString().ToLowerInvariant(), ["father_part_guid"] = s.FatherPart == null ? null : W.Guid(s.FatherPart),
                ["leg_faces"] = faces,
                ["guidelines"] = new JArray(s.Guidelines.Select(GuidelineJson)),
                ["not_read_back"] = new JArray(NotReadBack),
                ["bars"] = Bars(bars),
                ["modifiers"] = new JArray(TeklaQuery.Each(s.GetRebarModifiers()).OfType<TSM.BaseRebarModifier>().Select(ModifierJson)),
                ["additions"] = new JArray(TeklaQuery.Each(s.GetRebarSetAdditions()).OfType<TSM.RebarSetAddition>()
                    .Select(ad => new JObject { ["guid"] = W.Guid(ad), ["id"] = ad.Identifier.ID, ["leg_faces"] = LegFacesJson(ad.LegFaces) }))
            };
            if (geometry) r["bar_geometry"] = Geometry(bars, limit);
            return r;
        }

        internal static JObject ModifierJson(TSM.BaseRebarModifier x)
        {
            var r = new JObject
            {
                ["guid"] = W.Guid(x), ["id"] = x.Identifier.ID, ["type"] = x.GetType().Name, ["rebar_set_guid"] = x.Father == null ? null : W.Guid(x.Father),
                ["curve_mm"] = new JArray(Pts3(x.Curve).Select(TeklaQuery.P)), ["bars_affected"] = x.BarsAffected.ToString().ToLowerInvariant(),
                ["first_affected_bar"] = x.FirstAffectedBar
            };
            switch (x)
            {
                case TSM.RebarEndDetailModifier ed:
                    if (ed.EndType.HasValue) r["end_type"] = ed.EndType.Value.ToString().ToLowerInvariant();
                    if (ed.RebarHook?.Shape != null)
                        r["hook"] = new JObject { ["shape"] = ed.RebarHook.Shape.Value.ToString().ToLowerInvariant(), ["angle_deg"] = N(ed.RebarHook.Angle), ["radius_mm"] = N(ed.RebarHook.Radius), ["length_mm"] = N(ed.RebarHook.Length) };
                    if (ed.RebarCranking?.CrankingType != null && ed.RebarCranking.CrankingType != TSM.RebarCrankingNullable.EndCrankingTypeEnum.NO_CRANKING)
                        r["cranking"] = new JObject
                        {
                            ["cranking_type"] = ed.RebarCranking.CrankingType.Value.ToString().Replace("_CRANKING", "").ToLowerInvariant(),
                            ["cranked_length_type"] = ed.RebarCranking.CrankedLengthType?.ToString().ToLowerInvariant(), ["cranked_distance_mm"] = N(ed.RebarCranking.CrankedDistance),
                            ["cranked_offset_mm"] = N(ed.RebarCranking.CrankedOffset), ["cranked_ratio"] = N(ed.RebarCranking.CrankedRatio),
                            ["crank_straight_length_mm"] = N(ed.RebarCranking.CrankStraightLength), ["crank_rotation_deg"] = N(ed.RebarCranking.CrankRotation)
                        };
                    if (!string.IsNullOrEmpty(ed.RebarThreading?.ThreadingType))
                        r["threading"] = new JObject { ["threading_type"] = ed.RebarThreading.ThreadingType, ["length_mm"] = N(ed.RebarThreading.Length), ["extra_fabrication_length_mm"] = N(ed.RebarThreading.ExtraFabricationLength) };
                    break;
                case TSM.RebarSplitter sp:
                    r["split_type"] = sp.SplitType.ToString().ToLowerInvariant(); r["split_offset_mm"] = R(sp.SplitOffset);
                    r["stagger_type"] = sp.StaggerType.ToString().ToLowerInvariant(); r["stagger_offset_mm"] = R(sp.StaggerOffset);
                    if (sp.Lapping != null)
                        r["lapping"] = new JObject
                        {
                            ["lapping_type"] = sp.Lapping.LappingType.ToString().Replace("_LAPPING", "").ToLowerInvariant(), ["lap_length_mm"] = R(sp.Lapping.LapLength),
                            ["lap_side"] = sp.Lapping.LapSide.ToString().Replace("LAP_", "").ToLowerInvariant(), ["lap_placement"] = sp.Lapping.LapPlacement.ToString().ToLowerInvariant()
                        };
                    if (sp.Cranking != null)
                        r["cranking"] = new JObject
                        {
                            ["cranking_type"] = sp.Cranking.CrankingType.ToString().Replace("_CRANKING", "").ToLowerInvariant(), ["crank_side"] = sp.Cranking.CrankSide.ToString().Replace("CRANK_", "").ToLowerInvariant(),
                            ["cranked_length_type"] = sp.Cranking.CrankedLengthType.ToString().ToLowerInvariant(), ["cranked_distance_mm"] = R(sp.Cranking.CrankedDistance),
                            ["cranked_offset_mm"] = R(sp.Cranking.CrankedOffset), ["cranked_ratio"] = R(sp.Cranking.CrankedRatio),
                            ["crank_straight_length_mm"] = R(sp.Cranking.CrankStraightLength), ["crank_rotation_deg"] = R(sp.Cranking.CrankRotation)
                        };
                    break;
                case TSM.RebarPropertyModifier pm:
                    r["properties"] = new JObject { ["name"] = pm.RebarProperties?.Name, ["grade"] = pm.RebarProperties?.Grade, ["size"] = pm.RebarProperties?.Size, ["class"] = pm.RebarProperties?.Class };
                    if (pm.GroupingType.HasValue) r["grouping_type"] = pm.GroupingType.Value.ToString().ToLowerInvariant();
                    break;
            }
            return r;
        }

        // ================= cover =================

        /// <summary>
        /// Measure the cover of every requested leg face from the generated bars. Correct AdditonalOffset once when a face is off, then measure again.
        /// owner: the set or addition holding the faces; set: the set whose bars are measured.
        /// </summary>
        private static JArray FixCover(TSM.Model m, TSM.ModelObject owner, TSM.RebarSet set, Func<TSM.ModelObject, List<TSM.RebarLegFace>> legs, List<Face> req, JArray mism, bool correct = true)
        {
            double?[] measured = new double?[req.Count];
            List<TSM.RebarLegFace> lf = null;
            for (int pass = 0; pass < 2; pass++)
            {
                owner.Select(); set.Select();
                var lines = BarLines(Children(set));
                lf = legs(owner);
                if (lines.Count == 0) { mism.Add("Tekla generated no bars after CommitChanges; check the leg faces and guidelines."); break; }
                if (lf.Count != req.Count) { mism.Add("leg face count: expected " + req.Count + ", read back " + lf.Count); break; }
                for (int i = 0; i < req.Count; i++) measured[i] = RebarMath.Cover(Arr(req[i].Pts), lines);
                if (pass == 1 || !correct) break;
                bool changed = false;
                for (int i = 0; i < req.Count; i++)
                    if (measured[i] != null && Math.Abs(measured[i].Value - req[i].Cover) > 0.2) { lf[i].AdditonalOffset += req[i].Cover - measured[i].Value; changed = true; }
                if (!changed) break;
                if (!owner.Modify()) { mism.Add("Modify() returned false while correcting the cover"); break; }
                m.CommitChanges();
            }
            var report = new JArray();
            for (int i = 0; i < req.Count; i++)
            {
                report.Add(new JObject
                {
                    ["leg_face"] = i, ["requested_cover_mm"] = req[i].Cover, ["measured_cover_mm"] = measured[i] == null ? null : (JToken)Math.Round(measured[i].Value, 1),
                    ["additional_offset_mm"] = lf != null && i < lf.Count ? (JToken)R(lf[i].AdditonalOffset) : null
                });
                if (measured[i] == null) mism.Add("leg face " + i + ": no bar found to measure the cover");
                else if (Math.Abs(measured[i].Value - req[i].Cover) > CoverTol) mism.Add("leg face " + i + ": cover " + Math.Round(measured[i].Value, 1) + " mm, requested " + req[i].Cover + " mm");
            }
            return report;
        }

        // ================= parsing =================

        private static List<Face> Faces(JToken t, string field)
        {
            if (!(t is JArray arr) || arr.Count < 1 || arr.Count > MaxLegFaces) throw W.Invalid(field + " must contain 1-" + MaxLegFaces + " leg faces.");
            var list = new List<Face>();
            for (int i = 0; i < arr.Count; i++)
            {
                var f = arr[i] as JObject ?? throw W.Invalid(field + "[" + i + "] must be an object.");
                var pts = W.Points(f, "contour_mm", 3, 99);
                if (RebarMath.MaxOffPlane(Arr(pts)) > Tol) throw W.Invalid(field + "[" + i + "].contour_mm must be a flat polygon (all points in one plane).");
                double? cover = (double?)f["cover_mm"];
                if (cover == null || cover < 0) throw W.Invalid(field + "[" + i + "].cover_mm is required (mm from the leg face to the bar surface, 0 or more).");
                list.Add(new Face { Pts = pts, Cover = cover.Value, Reversed = (bool?)f["reversed"] ?? false });
            }
            return list;
        }

        private static JArray FacesJson(List<Face> faces) =>
            new JArray(faces.Select(f => new JObject { ["contour_mm"] = new JArray(f.Pts.Select(TeklaQuery.P)), ["cover_mm"] = f.Cover, ["reversed"] = f.Reversed }));

        private static JArray StripCover(JArray faces) => new JArray(faces.Select(f => { var c = (JObject)f.DeepClone(); c.Remove("cover_mm"); return c; }));

        /// <summary>Fields Select() does not return (Phase 9 apply test 2026-11-28): checked through the generated bars instead.</summary>
        public static readonly string[] NotReadBack = { "layer_order_number", "guidelines[].zones" };

        private static JObject SetView(JObject planned)
        {
            var v = (JObject)planned.DeepClone();
            foreach (var k in new[] { "type", "note", "layer_order_number" }) v.Remove(k);
            v["leg_faces"] = StripCover((JArray)planned["leg_faces"]);
            foreach (JObject f in v["leg_faces"]) f.Remove("reversed");   // Tekla re-orients faces; reported as a note
            foreach (JObject g in v["guidelines"]) g.Remove("zones");
            return v;
        }

        private static JArray Notes(JObject planned, JObject row)
        {
            var notes = new JArray("Not returned by the Open API, not compared: " + string.Join(", ", NotReadBack) + ". The bar count and cover are checked from the generated bars.");
            var want = (JArray)planned["leg_faces"]; var got = (JArray)row["leg_faces"];
            for (int i = 0; i < want.Count && i < got.Count; i++)
                if ((bool)want[i]["reversed"] != (bool)got[i]["reversed"]) notes.Add("Tekla set leg face " + i + " reversed=" + got[i]["reversed"] + " to orient the faces.");
            return notes;
        }

        /// <summary>Normalized guideline JSON (same keys as the read-back). No Tekla types here, so it is unit-testable.</summary>
        internal static JArray Guidelines(JToken t)
        {
            if (!(t is JArray arr) || arr.Count < 1 || arr.Count > MaxGuidelines) throw new TeklaException("invalid_arguments", "guidelines must contain 1-" + MaxGuidelines + " guidelines.");
            var list = new JArray();
            for (int i = 0; i < arr.Count; i++)
            {
                string at = "guidelines[" + i + "]";
                var g = arr[i] as JObject ?? throw W.Invalid(at + " must be an object.");
                var j = new JObject { ["curve_mm"] = PointsJson(g, "curve_mm", 2, 99, at) };
                foreach (var end in new[] { "start", "end" })
                {
                    double? off = (double?)g[end + "_offset_mm"];
                    if (off == null) throw W.Invalid(at + "." + end + "_offset_mm is required (mm).");
                    j[end + "_offset_mm"] = off.Value;
                    string type = (string)g[end + "_offset_type"] ?? "exact";
                    j[end + "_offset_type"] = Choice(type, at + "." + end + "_offset_type", "exact", "minimum");
                }
                if (!(g["zones"] is JArray zs) || zs.Count < 1 || zs.Count > MaxZones) throw W.Invalid(at + ".zones must contain 1-" + MaxZones + " spacing zones.");
                var zones = new JArray();
                for (int k = 0; k < zs.Count; k++)
                {
                    string zat = at + ".zones[" + k + "]";
                    var z = zs[k] as JObject ?? throw W.Invalid(zat + " must be an object.");
                    var zj = new JObject
                    {
                        ["spacing_mm"] = Pos(z, "spacing_mm", zat),
                        ["spacing_type"] = Choice(Req(z, "spacing_type", zat), zat + ".spacing_type", "exact", "target"),
                        ["length"] = Pos(z, "length", zat),
                        ["length_type"] = Choice(Req(z, "length_type", zat), zat + ".length_type", "absolute", "relative")
                    };
                    if (z["number_of_spaces"] != null)
                    {
                        int n = (int)z["number_of_spaces"];
                        if (n < 1) throw W.Invalid(zat + ".number_of_spaces must be 1 or more.");
                        zj["number_of_spaces"] = n;
                        zj["number_of_spaces_type"] = Choice(Req(z, "number_of_spaces_type", zat), zat + ".number_of_spaces_type", "exact", "target");
                    }
                    zones.Add(zj);
                }
                j["zones"] = zones;
                list.Add(j);
            }
            return list;
        }

        private static TSM.RebarLegFace LegFace(Face f)
        {
            var lf = new TSM.RebarLegFace { Reversed = f.Reversed, OffsetType = TSM.RebarLegFace.OffsetTypeEnum.FROM_LEGFACE_BAR_EDGE, AdditonalOffset = f.Cover };
            foreach (var pt in f.Pts) lf.Contour.AddContourPoint(new TSM.ContourPoint(pt, null));
            return lf;
        }

        private static TSM.RebarGuideline Guideline(JObject g)
        {
            var gl = new TSM.RebarGuideline();
            foreach (var pt in g["curve_mm"]) gl.Curve.AddContourPoint(new TSM.ContourPoint(TeklaQuery.Pt(pt), null));
            gl.Spacing.InheritFromPrimary = false;
            gl.Spacing.StartOffset = (double)g["start_offset_mm"]; gl.Spacing.EndOffset = (double)g["end_offset_mm"];
            gl.Spacing.StartOffsetType = W.Enum<TSM.RebarSpacing.OffsetEnum>((string)g["start_offset_type"], "start_offset_type");
            gl.Spacing.EndOffsetType = W.Enum<TSM.RebarSpacing.OffsetEnum>((string)g["end_offset_type"], "end_offset_type");
            foreach (JObject z in g["zones"])
            {
                var zone = new TSM.RebarSpacingZone
                {
                    Spacing = (double)z["spacing_mm"], SpacingType = W.Enum<TSM.RebarSpacingZone.SpacingEnum>((string)z["spacing_type"], "spacing_type"),
                    Length = (double)z["length"], LengthType = W.Enum<TSM.RebarSpacingZone.LengthEnum>((string)z["length_type"], "length_type")
                };
                if (z["number_of_spaces"] != null)
                {
                    zone.NumberOfSpaces = (int)z["number_of_spaces"];
                    zone.NumberOfSpacesType = W.Enum<TSM.RebarSpacingZone.SpacingEnum>((string)z["number_of_spaces_type"], "number_of_spaces_type");
                }
                gl.Spacing.Zones.Add(zone);
            }
            return gl;
        }

        private static JObject GuidelineJson(TSM.RebarGuideline g) => new JObject
        {
            ["curve_mm"] = new JArray(Pts3(g.Curve).Select(TeklaQuery.P)),
            ["start_offset_mm"] = R(g.Spacing.StartOffset), ["start_offset_type"] = g.Spacing.StartOffsetType.ToString().ToLowerInvariant(),
            ["end_offset_mm"] = R(g.Spacing.EndOffset), ["end_offset_type"] = g.Spacing.EndOffsetType.ToString().ToLowerInvariant(),
            ["zones"] = new JArray(g.Spacing.Zones.Select(z => new JObject
            {
                ["spacing_mm"] = R(z.Spacing), ["spacing_type"] = z.SpacingType.ToString().ToLowerInvariant(),
                ["length"] = R(z.Length), ["length_type"] = z.LengthType.ToString().ToLowerInvariant(),
                ["number_of_spaces"] = z.NumberOfSpaces, ["number_of_spaces_type"] = z.NumberOfSpacesType.ToString().ToLowerInvariant()
            }))
        };

        private static JArray LegFacesJson(List<TSM.RebarLegFace> faces) => new JArray(faces.Select(f => new JObject
        {
            ["contour_mm"] = new JArray(Pts3(f.Contour).Select(TeklaQuery.P)), ["reversed"] = f.Reversed,
            ["offset_type"] = f.OffsetType.ToString().ToLowerInvariant(), ["additional_offset_mm"] = R(f.AdditonalOffset)
        }));

        // ================= bars =================

        private static List<TSM.Reinforcement> Children(TSM.RebarSet s) => TeklaQuery.Each(s.GetReinforcements()).OfType<TSM.Reinforcement>().ToList();

        private static List<(IList<double[]> pts, double diameter)> BarLines(IEnumerable<TSM.Reinforcement> bars)
        {
            var list = new List<(IList<double[]>, double)>();
            foreach (var b in bars)
                foreach (TSM.RebarGeometry g in b.GetRebarGeometries(false))
                    list.Add((g.Shape.Points.Cast<T3D.Point>().Select(p => new[] { p.X, p.Y, p.Z }).ToList(), g.Diameter));
            return list;
        }

        private static JObject Bars(TSM.RebarSet s) => Bars(Children(s));

        /// <summary>Totals of the generated bars (the set itself has no quantities).</summary>
        private static JObject Bars(List<TSM.Reinforcement> bars)
        {
            int n = 0; double kg = 0, mm = 0;
            foreach (var b in bars)
            {
                var row = new JObject(); TeklaQuery.AddQuantities(b, row);
                n += (int?)row["number_of_bars"] ?? 0; kg += (double?)row["weight_kg"] ?? 0; mm += (double?)row["length_mm"] ?? 0;
            }
            return new JObject { ["bar_objects"] = bars.Count, ["number_of_bars"] = n, ["weight_kg"] = Math.Round(kg, 3), ["length_mm"] = Math.Round(mm, 1) };
        }

        private static JArray Geometry(IEnumerable<TSM.Reinforcement> bars, int limit)
        {
            var r = new JArray();
            foreach (var b in bars)
                foreach (TSM.RebarGeometry g in b.GetRebarGeometries(true))
                {
                    if (r.Count >= limit) return r;
                    r.Add(new JObject { ["bar_guid"] = W.Guid(b), ["diameter_mm"] = R(g.Diameter), ["points_mm"] = new JArray(g.Shape.Points.Cast<T3D.Point>().Select(TeklaQuery.P)) });
                }
            return r;
        }

        // ================= helpers =================

        private TSM.RebarSet Set(TSM.Model m, JObject p) =>
            W.Single(m, (string)p["rebar_set_guid"], "rebar_set_guid") as TSM.RebarSet ?? throw W.Invalid("rebar_set_guid must be a rebar set.");

        internal JObject Catalog(string grade, string size)
        {
            var cat = _query.CatalogRows("rebar").FirstOrDefault(r => string.Equals((string)r["grade"], grade, StringComparison.OrdinalIgnoreCase) && string.Equals((string)r["size"], size, StringComparison.OrdinalIgnoreCase));
            return cat ?? throw W.Invalid("Rebar " + grade + " " + size + " is not in the rebar catalog. Use tekla_list_catalog kind=rebar.");
        }

        /// <summary>Compares every value in 'expected' with 'actual' (numbers within 0.5 mm; text case-insensitive). Keys missing from expected are not checked.</summary>
        internal static void Match(JToken expected, JToken actual, string path, JArray mism)
        {
            switch (expected)
            {
                case JObject eo:
                    foreach (var p in eo.Properties()) Match(p.Value, actual?[p.Name], path.Length == 0 ? p.Name : path + "." + p.Name, mism);
                    return;
                case JArray ea:
                    if (!(actual is JArray aa) || aa.Count != ea.Count) { mism.Add(path + ": expected " + ea.Count + " item(s), read back " + ((actual as JArray)?.Count.ToString() ?? "none")); return; }
                    for (int i = 0; i < ea.Count; i++) Match(ea[i], aa[i], path + "[" + i + "]", mism);
                    return;
                default:
                    if (expected.Type == JTokenType.Null) return;
                    bool ok = expected.Type == JTokenType.Integer || expected.Type == JTokenType.Float
                        ? actual != null && (actual.Type == JTokenType.Integer || actual.Type == JTokenType.Float) && Math.Abs((double)expected - (double)actual) <= Tol
                        : W.SameText(expected.ToString(), actual?.ToString());
                    if (!ok) mism.Add(path + ": expected " + expected.ToString(Newtonsoft.Json.Formatting.None) + ", read back " + (actual?.ToString(Newtonsoft.Json.Formatting.None) ?? "null"));
                    return;
            }
        }

        private static string Req(JObject o, string key, string at) =>
            (string)o[key] is string s && s.Trim().Length > 0 ? s.Trim() : throw W.Invalid(at + "." + key + " is required.");

        private static double Pos(JObject o, string key, string at)
        {
            double? v = (double?)o[key];
            if (v == null || v <= 0) throw W.Invalid(at + "." + key + " must be a positive number.");
            return v.Value;
        }

        private static string Choice(string value, string field, params string[] allowed)
        {
            string v = (value ?? "").Trim().ToLowerInvariant();
            return allowed.Contains(v) ? v : throw new TeklaException("invalid_arguments", field + " must be one of " + string.Join(", ", allowed));
        }

        private static JArray PointsJson(JObject o, string field, int min, int max, string at)
        {
            if (!(o[field] is JArray a) || a.Count < min || a.Count > max) throw new TeklaException("invalid_arguments", at + "." + field + " must contain " + min + "-" + max + " points [x, y, z] (mm).");
            foreach (var q in a)
                if (!(q is JArray xyz) || xyz.Count != 3 || xyz.Any(x => x.Type != JTokenType.Integer && x.Type != JTokenType.Float))
                    throw new TeklaException("invalid_arguments", at + "." + field + " points must be [x, y, z] in mm.");
            return new JArray(a.Select(q => new JArray(q.Select(x => Math.Round((double)x, 3)))));
        }

        private static List<T3D.Point> Pts3(TSM.Contour c) => c.ContourPoints.Cast<T3D.Point>().ToList();
        private static IList<double[]> Pts(TSM.Contour c) => Arr(Pts3(c));
        private static IList<double[]> Arr(List<T3D.Point> pts) => pts.Select(p => new[] { p.X, p.Y, p.Z }).ToList();
        private static double R(double v) => Math.Round(v, 3);
        private static JToken N(double? v) => v.HasValue ? (JToken)Math.Round(v.Value, 3) : null;
    }
}
