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
    internal sealed partial class TeklaRebar
    {
        public const double CoverTol = 1.0; // mm, measured cover vs requested
        private const double Tol = 0.5;     // mm, geometry read-back
        public const int MaxLegFaces = 20, MaxGuidelines = 10, MaxZones = 20;

        private readonly TeklaSession _session;
        private readonly TeklaQuery _query;
        public TeklaRebar(TeklaSession session, TeklaQuery query) { _session = session; _query = query; }

        /// <summary>Cover: requested (from_legface_bar_edge) or the caller's check value (from_concrete_cover, optional). FromPart faces follow the part covers + Additional;
        /// Expected = predicted cover from the part covers (null when it cannot be predicted). Want = the value checked after apply.</summary>
        private sealed class Face
        {
            public List<T3D.Point> Pts; public double? Cover; public bool Reversed; public bool FromPart; public double Additional; public double? Expected; public string ExpectedFrom;
            public double? Want => Cover ?? Expected;
        }

        /// <summary>
        /// Report 0.4.5 item 1: predicted cover of a from_concrete_cover leg face = part cover UDA + additional offset (spike S19: without the UDA Tekla used 25).
        /// shortcut: global covers only (top / bottom by the face's height in the part, sides for vertical faces); local covers are not predicted, give cover_mm to check them.
        /// </summary>
        private static void PredictFromPart(TSM.Part father, Face f)
        {
            int cs = 0;
            if (father.GetUserProperty(RebarCovers.CoordUda, ref cs) && cs != 0) { f.ExpectedFrom = "not predicted: the part uses local covers"; return; }
            var pts = Arr(f.Pts); var n = RebarMath.Normal(pts);
            if (n == null) return;
            string field;
            if (Math.Abs(n[2]) > 0.7)
            {
                var s = father.GetSolid();
                field = pts.Average(q => q[2]) > (s.MinimumPoint.Z + s.MaximumPoint.Z) / 2 ? "top" : "bottom";
            }
            else if (Math.Abs(n[2]) < 0.3) field = "sides";
            else { f.ExpectedFrom = "not predicted: sloped leg face"; return; }
            double v = 0;
            bool set = father.GetUserProperty(RebarCovers.Uda(field), ref v) && v > 0;
            f.Expected = (set ? v : 25) + f.Additional;
            f.ExpectedFrom = set ? "part cover " + field + " " + v + " mm (" + RebarCovers.Uda(field) + ") + additional_offset_mm " + f.Additional
                                 : "no " + RebarCovers.Uda(field) + " on the part: Tekla's own 25 mm (spike S19) + additional_offset_mm " + f.Additional;
        }

        // ================= create set =================

        public JObject CreateSet(TSM.Model m, JObject p, bool apply)
        {
            var father = W.Part(m, (string)p["father_part_guid"], "father_part_guid");
            var cat = Catalog((string)p["grade"], (string)p["size"], (string)p["usage"]);
            var faces = Faces(p["leg_faces"], "leg_faces");
            foreach (var f in faces.Where(x => x.FromPart)) PredictFromPart(father, f);
            var guides = Guidelines(p["guidelines"]);
            int layer = (int?)p["layer_order_number"] ?? 1;
            if (layer < 1) throw W.Invalid("layer_order_number must be 1 or more.");
            double d = (double)cat["actual_diameter_mm"], radius = (double)cat["bend_radius_mm"];
            bool close = (bool?)p["close_shape"] ?? false;
            var endCover = EndCover(father, faces, guides, p["end_cover"] as JObject, d);
            var warnings = new JArray();
            if (RebarNames.Warning((string)p["name"]) is string nameWarning) warnings.Add(nameWarning);
            var prediction = SpacingPrediction(guides, warnings);
            if (faces.Any(f => f.Want == null))
                warnings.Add("leg face(s) " + string.Join(", ", faces.Select((f, i) => (f, i)).Where(x => x.f.Want == null).Select(x => x.i)) + ": from_concrete_cover without cover_mm and the cover cannot be predicted (" +
                             faces.First(f => f.Want == null).ExpectedFrom + "); their cover is only measured and reported after apply, and the bend width check is skipped.");
            else foreach (var (face, width) in RebarMath.LegWidths(faces.Select(f => Arr(f.Pts)).ToList(), faces.Select(f => f.Want.Value).ToList(), d, close || faces.Count >= 4))
                if (width < 2 * radius + d)
                    warnings.Add("leg face " + face + ": straight width between the bends W = " + Math.Round(width, 1) + " mm (neighbour faces − covers − d) is less than 2R + d = " +
                                 Math.Round(2 * radius + d, 1) + " mm (R " + radius + " = bend radius of the " + cat["usage"] + " catalog row, d " + d + " = actual diameter); the bends do not fit.");
            var planned = new JObject
            {
                ["type"] = "RebarSet", ["father_part_guid"] = W.Guid(father),
                ["grade"] = (string)cat["grade"], ["size"] = (string)cat["size"], ["name"] = (string)p["name"] ?? "", ["class"] = (int?)p["class"] ?? 1,
                ["bend_radius_mm"] = radius, ["bend_radius_usage"] = (string)cat["usage"], ["actual_diameter_mm"] = d, ["layer_order_number"] = layer, ["close_shape"] = close,
                ["leg_faces"] = FacesJson(faces), ["guidelines"] = guides,
                ["note"] = "Bar count and cover are measured from the generated bars after apply."
            };
            if (endCover != null) planned["end_cover"] = endCover;
            // report M-01: the schema offered uda, but sets ignored it without a word
            if (p["uda"] is JArray uda) { foreach (var u in uda.OfType<JObject>()) W.UdaValue(u); planned["uda"] = uda.DeepClone(); }
            planned["spacing_prediction"] = prediction;
            foreach (var w in SameSets(father, faces, (string)cat["size"])) warnings.Add(w);
            string what = "rebar set " + cat["grade"] + " " + cat["size"] + " with " + faces.Count + " leg face(s)";
            if (!apply)
            {
                var pv = W.Preview("Create " + what + " in part " + W.Guid(father) + ".", planned);
                foreach (var w in warnings) ((JArray)pv["warnings"]).Add(w);
                return pv;
            }

            var s = new TSM.RebarSet { LayerOrderNumber = layer, CloseShape = (bool)planned["close_shape"], FatherPart = father };
            s.RebarProperties.Name = (string)planned["name"]; s.RebarProperties.Grade = (string)planned["grade"]; s.RebarProperties.Size = (string)planned["size"];
            s.RebarProperties.Class = (int)planned["class"]; s.RebarProperties.BendingRadius = (double)planned["bend_radius_mm"];
            foreach (var f in faces) s.LegFaces.Add(LegFace(f));
            foreach (JObject g in guides) s.Guidelines.Add(Guideline(g));
            if (!s.Insert()) throw new TeklaException("insert_failed", "Tekla refused to insert the rebar set.");
            bool udaModified = true;
            if (planned["uda"] is JArray udas) { foreach (var u in udas.OfType<JObject>()) W.SetUda(s, u); udaModified = s.Modify(); }
            m.CommitChanges();
            var mism = new JArray();
            if (!udaModified) mism.Add("RebarSet.Modify after setting uda returned false");
            // Report M-02 (Rebar-from-MCP 2026-12-05): with a pedestal on the footing's top face Tekla put one top set on the outer side of its leg face
            // (bars at z 361 above the top at 300, hooks up). When no bar point is inside the father part, flip every leg face once and keep it if that helps.
            if (NoBarInside(s, father))
            {
                s.Select(); foreach (var lf in s.LegFaces) lf.Reversed = !lf.Reversed;
                bool flipped = s.Modify(); m.CommitChanges(); s.Select();
                if (flipped && !NoBarInside(s, father)) warnings.Add("Tekla placed the bars on the outer side of the leg face(s), outside the part (seen with a part standing on the face); the leg face side was flipped (reversed) once and the bars are now inside.");
                else { foreach (var lf in s.LegFaces) lf.Reversed = !lf.Reversed; s.Modify(); m.CommitChanges(); warnings.Add("no bar point is inside the father part, and flipping the leg face side did not help, so it was set back; check that the father part is right (the geometry check reports bars outside every part)."); }
            }
            var covers = FixCover(m, s, s, o => ((TSM.RebarSet)o).LegFaces, faces, mism);
            s.Select();
            var row = SetJson(s, false, 0);
            row["cover_check"] = covers;
            row["notes"] = Notes(planned, row);
            Match(SetView(planned), row, "", mism);
            if (planned["uda"] is JArray ud)
                foreach (var u in ud.OfType<JObject>())
                    if (!W.SameText(W.UserValue(s, (string)u["name"]), (string)u["value"])) mism.Add("uda " + u["name"] + " read back '" + W.UserValue(s, (string)u["name"]) + "'");
            int bars = (int)row["bars"]["number_of_bars"];
            if (bars == 0) mism.Add("the set has no bars after apply");
            if (guides.Count == 1 && prediction[0]["bars"] != null && (int)prediction[0]["bars"] != bars)
                mism.Add("bar count " + bars + ", predicted " + prediction[0]["bars"] + " (target spacing rule, PLAN 11.2.2)");
            double required = faces.Where(f => f.Want != null).Select(f => f.Want.Value).DefaultIfEmpty(0).Min();
            if (endCover != null) required = Math.Min(required, Math.Min((double)endCover["start_mm"], (double)endCover["end_mm"]));
            if (p["_required_cover_mm"] != null) required = (double)p["_required_cover_mm"];   // internal (not in the schema): set by tekla_create_footing_rebar
            row["geometry_check"] = VerifyBars(m, s, required, endCover == null && p["_required_cover_mm"] == null, mism);
            if (warnings.Count > 0) row["warnings"] = warnings;
            return W.Applied("Created " + what + ", " + row["bars"]["number_of_bars"] + " bar(s).", new TSM.ModelObject[] { s }, new JArray(row), mism);
        }

        /// <summary>Report M-10 (64 left-over objects after trial and error): existing rebar sets of the part that already have every planned leg face (same polygon, any point order).</summary>
        private static List<string> SameSets(TSM.Part father, List<Face> faces, string size)
        {
            var list = new List<string>();
            var sets = TeklaQuery.Each(father.GetReinforcements()).OfType<TSM.SingleRebar>().Select(b => b.GetRebarSet()).Where(s => s != null).GroupBy(s => s.Identifier.GUID).Select(g => g.First());
            foreach (var s in sets)
            {
                s.Select();
                var theirs = s.LegFaces.Select(f => Pts(f.Contour)).ToList();
                if (faces.All(f => theirs.Any(t => RebarMath.SamePolygon(Arr(f.Pts), t, 1))))
                    list.Add("rebar set " + W.Guid(s) + " (size " + s.RebarProperties.Size + ", " + theirs.Count + " leg face(s)) in this part already has all these leg faces" +
                             (s.RebarProperties.Size == size ? " and the same size: the new set would repeat it (delete or modify that set instead?)." : "."));
            }
            return list;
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
            var warnings = new JArray();
            if (planned["hook"]?["shape"]?.ToString() == "custom_hook")
            {
                double setR = set.RebarProperties.BendingRadius;
                if (Math.Abs((double)planned["hook"]["radius_mm"] - setR) > 0.01)
                    warnings.Add("custom_hook radius " + planned["hook"]["radius_mm"] + " mm differs from the set's bend radius " + Math.Round(setR, 1) + " mm (" + set.RebarProperties.Grade + " " + set.RebarProperties.Size +
                                 "). Spike S18: custom hooks on both bar ends with another radius give shape 99 (DIM_A/B/C empty in schedules); with the set's radius (or hook_90_degrees) Tekla gives shape 21, one hooked end gives 12.");
            }
            if (kind == "end_detail") warnings.Add("The curve must cross the bars (at the bar end or inside it); a curve beyond the bar ends inserts but changes no bar (spike S18). Apply checks this.");
            if (!apply)
            {
                var pv = W.Preview("Create " + what + " on rebar set " + W.Guid(set) + ".", planned);
                foreach (var w in warnings) ((JArray)pv["warnings"]).Add(w);
                return pv;
            }

            var before = kind == "end_detail" ? Signature(BarLines(Children(set), true)) : null;
            var legBefore = kind == "end_detail" ? LegCovers(set) : null;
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
            if (before != null && before == Signature(BarLines(Children(set), true)))
                mism.Add("the end detail modifier changed no bar: its curve does not cross the bars (put it at the bar ends or inside them)");
            if (legBefore != null) { row["leg_cover_check"] = KeepLegCovers(m, set, legBefore, bars == TSM.BaseRebarModifier.BarsAffectedEnum.ALL_BARS, mism); row["set_bars_after"] = Bars(set); }
            if (row["set_bars_after"]["shape_codes"]?["99"] != null)
                row["warnings"] = new JArray("Bars with shape 99 after this modifier: schedules show no DIM_A/B/C for them (see the custom_hook radius note).");
            // Reference cover: the smallest leg face offset (= the cover, FROM_LEGFACE_BAR_EDGE), as created and corrected by tekla_create_rebar.
            var offs = set.LegFaces.Where(f => f.OffsetType == TSM.RebarLegFace.OffsetTypeEnum.FROM_LEGFACE_BAR_EDGE).Select(f => f.AdditonalOffset).ToList();
            if (p["_required_cover_mm"] != null) row["geometry_check"] = VerifyBars(m, set, (double)p["_required_cover_mm"], false, mism);   // internal: footing rebar
            else if (offs.Count > 0) row["geometry_check"] = VerifyBars(m, set, offs.Min(), true, mism);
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
            if (TeklaQuery.FatherOf(set) is TSM.Part father) foreach (var f in faces.Where(x => x.FromPart)) PredictFromPart(father, f);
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

        /// <summary>args: guid or guids (report 0.4.5 item 3: items + not_found, like tekla_get_objects), include_bar_geometry, bar_limit (per object)</summary>
        public JObject Details(JObject a)
        {
            var m = _session.RequireModel();
            bool geo = (bool?)a["include_bar_geometry"] ?? false;
            int limit = (int?)a["bar_limit"] ?? 50;
            return TeklaQuery.InGlobal(m, () =>
            {
                if (a["guids"] == null) return DetailsOf(W.Single(m, (string)a["guid"], "guid"), geo, limit);
                var (found, missing) = TeklaQuery.Fetch(m, a["guids"]);
                var items = new JArray();
                foreach (var o in found)
                    try { items.Add(DetailsOf(o, geo, limit)); }
                    catch (TeklaException e) { items.Add(new JObject { ["guid"] = W.Guid(o), ["type"] = o.GetType().Name, ["error"] = e.Message }); }
                return new JObject { ["items"] = items, ["not_found"] = new JArray(missing) };
            });
        }

        private JObject DetailsOf(TSM.ModelObject o, bool geo, int limit)
        {
            {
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
                        row["shape_code"] = Shape(re);
                        row["actual_diameter_mm"] = ActualDiameter(re.Grade, W.RebarSize(re));
                        row["bar_geometry"] = Geometry(new[] { re }, limit);
                        return row;
                    default: throw W.Invalid("guid must be a rebar set, rebar modifier, rebar set addition or rebar (got " + o.GetType().Name + ").");
                }
            }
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
                // report M-04: different covers on purpose (e.g. bottom 75, sides 50) are checked per face direction
                var byDir = new Dictionary<string, double>();
                foreach (var dir in new[] { "top", "bottom", "side" })
                    if (a["min_cover_" + dir + "_mm"] is JToken t && t.Type != JTokenType.Null)
                        byDir[dir] = (double)t >= 0 ? (double)t : throw W.Invalid("min_cover_" + dir + "_mm must be 0 or more (mm).");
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

                var faces = new Dictionary<Guid, PartSolid>();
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
                    if (!faces.TryGetValue(part.Identifier.GUID, out var pf)) faces[part.Identifier.GUID] = pf = Load(part);
                    var meas = Measure(m, bar, part, pf, others, true);
                    double? cover = meas.Cover; bool cross = meas.Cross; int orphan = meas.Orphan;
                    // Bars that leave the part on purpose (starter bars, laps) continue inside another part: report them apart from real issues.
                    if (meas.Into.Count > 0) row["extends_into_parts"] = new JArray(meas.Into);
                    if (meas.Outside > 0) row["points_outside_part"] = meas.Outside;
                    bool explained = meas.Outside > 0 && orphan == 0;
                    if (explained && !extensionsAreIssues) { extending++; cross = false; }
                    bool outsideBar = extensionsAreIssues ? meas.Outside > 0 : orphan > 0;
                    if (orphan > 0) row["points_outside_all_parts"] = orphan;
                    row["min_cover_mm"] = cover == null ? null : (JToken)Math.Round(cover.Value, 1);
                    if (byDir.Count == 0) { if (cover != null && cover < minCover - 0.05) { issues.Add("cover_below_min"); belowCover++; } }
                    else
                    {
                        var covers = DirCovers(bar, pf); var below = new JArray();
                        row["cover_by_direction_mm"] = new JObject(covers.Select(x => new JProperty(x.Key, x.Value == null ? null : (JToken)Math.Round(x.Value.Value, 1))));
                        foreach (var x in covers) if (x.Value != null && x.Value < (byDir.TryGetValue(x.Key, out double req) ? req : minCover.Value) - 0.05) below.Add(x.Key);
                        if (below.Count > 0) { issues.Add("cover_below_min"); row["below_min_at"] = below; belowCover++; }
                    }
                    if (cross) { issues.Add("crosses_part_surface"); crossing++; }
                    if (outsideBar) { issues.Add("outside_part"); outside++; }
                    row["issues"] = issues;
                    if (!issuesOnly || issues.Count > 0) rows.Add(row);
                }
                return new JObject
                {
                    ["checked_rebar_objects"] = bars.Count, ["min_cover_mm"] = minCover,
                    ["min_cover_by_direction_mm"] = byDir.Count == 0 ? null : new JObject(byDir.Select(x => new JProperty(x.Key, x.Value))),
                    ["issue_counts"] = new JObject { ["cover_below_min"] = belowCover, ["crosses_part_surface"] = crossing, ["outside_part"] = outside, ["invalid_geometry"] = invalid, ["no_father_part"] = noPart },
                    ["extending_into_other_parts"] = extending, ["extensions_are_issues"] = extensionsAreIssues,
                    ["total"] = rows.Count, ["offset"] = offset, ["items"] = new JArray(rows.Skip(offset).Take(limit)),
                    ["method"] = "Cover = smallest distance from the bar centre line (sampled every 50 mm, inside the part only) to a face of the part solid it projects onto, minus the bar radius (a straight bar tip counts its tip distance to the face across it, spike S18). Openings (inner face loops) are not counted as surface. A bar whose outside points (sampled every 200 mm) all lie inside other parts (starter bars, laps) is listed in extends_into_parts and is not an issue unless extensions_are_issues is true; outside_part = points outside every part."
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
            foreach (TSM.RebarGeometry g in r.GetRebarGeometries(true))   // true = with hooks (the parameter is withHooks)
                if (g.Shape.Points.Cast<T3D.Point>().Any(q => !Inside(solid, q))) n++;
            return n;
        }

        /// <summary>Ray parity test: odd number of surface crossings from p to a far point = inside.</summary>
        /// <summary>True when the set has bars and none of their sampled points (with hooks, every 200 mm) is inside the father part.</summary>
        private static bool NoBarInside(TSM.RebarSet s, TSM.Part father)
        {
            var lines = BarLines(Children(s), true);
            if (lines.Count == 0) return false;
            var solid = father.GetSolid();
            return !lines.Any(l => RebarMath.Sample(l.pts, 200).Any(q => Inside(solid, new T3D.Point(q[0], q[1], q[2]))));
        }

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
                ["bend_radius_mm"] = R(s.RebarProperties.BendingRadius), ["actual_diameter_mm"] = ActualDiameter(s.RebarProperties.Grade, s.RebarProperties.Size), ["layer_order_number"] = s.LayerOrderNumber, ["close_shape"] = s.CloseShape,
                ["frozen_state"] = s.FrozenState.ToString().ToLowerInvariant(), ["father_part_guid"] = TeklaQuery.FatherOf(s) is TSM.Part fp ? W.Guid(fp) : null,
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

        // ================= Phase 18: end cover, spacing prediction, geometry check =================

        /// <summary>
        /// B2: moves the leg face contour ends so the bar ends get the requested end cover (spike S18: a straight tip sits at the contour edge,
        /// a hook leg's centre sits at the edge). Returns the planned end_cover JSON, or null when not asked. Changes faces[0].Pts.
        /// </summary>
        private static JObject EndCover(TSM.Part father, List<Face> faces, JArray guides, JObject ec, double d)
        {
            if (ec == null) return null;
            // shortcut: one leg face only (straight bars, hooks from end detail modifiers); multi-face sets need a contour per face, add when asked.
            if (faces.Count != 1) throw W.Invalid("end_cover works with exactly 1 leg face (straight bars, hooks added by tekla_create_rebar_end_detail).");
            double? s = (double?)ec["start_mm"], e = (double?)ec["end_mm"];
            if (s == null || e == null || s < 0 || e < 0) throw W.Invalid("end_cover.start_mm and end_cover.end_mm are required (mm, 0 or more).");
            string st = Choice((string)ec["start_type"] ?? "bar_end", "end_cover.start_type", "bar_end", "hook_leg");
            string et = Choice((string)ec["end_type"] ?? "bar_end", "end_cover.end_type", "bar_end", "hook_leg");
            var pts = Arr(faces[0].Pts);
            var curve = ((JArray)guides[0]["curve_mm"]).Select(q => new[] { (double)q[0], (double)q[1], (double)q[2] }).ToList();
            var g = RebarMath.Unit(new[] { curve.Last()[0] - curve[0][0], curve.Last()[1] - curve[0][1], curve.Last()[2] - curve[0][2] });
            var u = g == null ? null : RebarMath.Unit(RebarMath.Cross(RebarMath.Normal(pts), g));
            if (u == null) throw W.Invalid("end_cover: the guideline must not be perpendicular to the leg face.");
            var t = pts.Select(q => Dot(q, u)).ToList();
            if (Math.Abs(t[0] - t.Max()) < Math.Abs(t[0] - t.Min())) u = u.Select(x => -x).ToArray();   // start = the end at the first contour point
            var verts = SolidFaces(father.GetSolid()).faces.SelectMany(f => f).Select(q => Dot(q, u)).ToList();
            if (verts.Count == 0) throw W.Invalid("end_cover: the father part has no solid.");
            double tMin = verts.Min() + s.Value + (st == "hook_leg" ? d / 2 : 0), tMax = verts.Max() - e.Value - (et == "hook_leg" ? d / 2 : 0);
            if (tMax - tMin < 1) throw W.Invalid("end_cover leaves no bar length in the part.");
            faces[0].Pts = RebarMath.TrimAlong(pts, u, tMin, tMax).Select(q => new T3D.Point(q[0], q[1], q[2])).ToList();
            return new JObject
            {
                ["start_mm"] = s.Value, ["start_type"] = st, ["end_mm"] = e.Value, ["end_type"] = et, ["bar_direction"] = new JArray(u.Select(x => Math.Round(x, 4))),
                ["method"] = "The leg face contour ends are moved to the part surface − cover (bar_end: straight tip) or − (cover + d/2) (hook_leg: hook leg centre), d = actual diameter " + d +
                             " mm, along the bar direction (start = the end at the first contour point). shortcut: part ends square to the bars."
            };
        }

        private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];

        /// <summary>
        /// B1: predicted bars per guideline for one target-spacing zone over 100 % with exact offsets (spike S18). Other layouts are not predicted.
        /// Adds a warning when the real spacing is larger than the requested one. No Tekla types (unit-tested).
        /// </summary>
        internal static JArray SpacingPrediction(JArray guides, JArray warnings)
        {
            var r = new JArray();
            for (int i = 0; i < guides.Count; i++)
            {
                var g = (JObject)guides[i]; var zones = (JArray)g["zones"]; var z = (JObject)zones[0];
                // shortcut: one relative 100 % target zone with exact offsets; other layouts were not measured in spike S18.
                if (zones.Count != 1 || (string)z["spacing_type"] != "target" || (string)z["length_type"] != "relative" || Math.Abs((double)z["length"] - 100) > 0.001 ||
                    z["number_of_spaces"] != null || (string)g["start_offset_type"] != "exact" || (string)g["end_offset_type"] != "exact")
                { r.Add(new JObject { ["guideline"] = i, ["predicted"] = false, ["reason"] = "only one target zone over 100 % (relative) with exact offsets is predicted" }); continue; }
                var curve = ((JArray)g["curve_mm"]).Select(q => new[] { (double)q[0], (double)q[1], (double)q[2] }).ToList();
                double span = RebarMath.Length(curve) - (double)g["start_offset_mm"] - (double)g["end_offset_mm"], s = (double)z["spacing_mm"];
                if (span <= 0) { r.Add(new JObject { ["guideline"] = i, ["predicted"] = false, ["reason"] = "the offsets are longer than the guideline" }); continue; }
                int n = RebarMath.TargetSpaces(span, s);
                double real = span / n;
                r.Add(new JObject { ["guideline"] = i, ["span_mm"] = Math.Round(span, 1), ["spaces"] = n, ["bars"] = n + 1, ["spacing_mm"] = Math.Round(real, 1) });
                if (real > s + 0.05)
                    warnings.Add("guideline " + i + ": target spacing " + s + " mm over " + Math.Round(span, 1) + " mm gives " + n + " spaces of " + Math.Round(real, 1) +
                                 " mm, more than requested (Tekla adds a space only when span/s has a fraction of 0.1 or more). Use spacing_type exact or a smaller spacing.");
            }
            return r;
        }

        /// <summary>Text of all bar points (rounded to 0.1 mm): equal before and after = no bar changed.</summary>
        private static string Signature(List<(IList<double[]> pts, double diameter)> lines) =>
            string.Join("|", lines.Select(l => string.Join(";", l.pts.Select(q => Math.Round(q[0], 1) + "," + Math.Round(q[1], 1) + "," + Math.Round(q[2], 1)))));

        private sealed class PartSolid { public TSM.Solid Solid; public IList<IList<double[]>> Faces; public IList<double[]> Normals; public IList<IList<IList<double[]>>> Holes; }

        private static PartSolid Load(TSM.Part p) { var so = p.GetSolid(); var sf = SolidFaces(so); return new PartSolid { Solid = so, Faces = sf.faces, Normals = sf.normals, Holes = sf.holes }; }

        private sealed class BarMeasure { public double? Cover; public double[] At; public double[] Normal; public bool Cross; public int Outside; public HashSet<string> Into = new HashSet<string>(); public int Orphan; }

        /// <summary>Report M-04: smallest cover of one rebar object to the top, bottom and side faces of its part (FaceDirection of the outward normals).</summary>
        private static Dictionary<string, double?> DirCovers(TSM.Reinforcement bar, PartSolid pf)
        {
            var r = new Dictionary<string, double?> { ["top"] = null, ["bottom"] = null, ["side"] = null };
            foreach (TSM.RebarGeometry g in bar.GetRebarGeometries(true))
            {
                var line = g.Shape.Points.Cast<T3D.Point>().Select(q => new[] { q.X, q.Y, q.Z }).ToList();
                foreach (var dir in r.Keys.ToList())
                {
                    var c = RebarMath.CoverDetail(line, g.Diameter, pf.Faces, 50, pf.Normals, pf.Holes, i => RebarMath.FaceDirection(pf.Normals[i]) == dir).cover;
                    if (c != null && (r[dir] == null || c < r[dir])) r[dir] = c;
                }
            }
            return r;
        }

        /// <summary>Signed cover (inside the part only), surface crossings and points outside the part / every part of one rebar object.</summary>
        private static BarMeasure Measure(TSM.Model m, TSM.Reinforcement bar, TSM.Part part, PartSolid pf, Dictionary<Guid, TSM.Solid> others, bool crossing)
        {
            var r = new BarMeasure(); var outside = new List<T3D.Point>();
            foreach (TSM.RebarGeometry g in bar.GetRebarGeometries(true))   // withHooks: hook legs are checked too (phase 18 apply test)
            {
                var line = g.Shape.Points.Cast<T3D.Point>().Select(q => new[] { q.X, q.Y, q.Z }).ToList();
                var c = RebarMath.CoverDetail(line, g.Diameter, pf.Faces, 50, pf.Normals, pf.Holes);
                if (c.cover != null && (r.Cover == null || c.cover < r.Cover)) { r.Cover = c.cover; r.At = c.at; r.Normal = pf.Normals[c.face]; }
                var pts = g.Shape.Points.Cast<T3D.Point>().ToList();
                for (int i = 0; crossing && i + 1 < pts.Count && !r.Cross; i++)
                    r.Cross = pf.Solid.Intersect(new T3D.LineSegment(pts[i], pts[i + 1])).Cast<T3D.Point>().Any(x => Distance(x, pts[i]) > 1 && Distance(x, pts[i + 1]) > 1);
                foreach (var q in RebarMath.Sample(line, 200)) { var tp = new T3D.Point(q[0], q[1], q[2]); if (!Inside(pf.Solid, tp)) outside.Add(tp); }
            }
            r.Outside = outside.Count;
            foreach (var q in outside) { var host = PartAt(m, q, part, others); if (host != null) r.Into.Add(host); else r.Orphan++; }
            return r;
        }

        /// <summary>
        /// A1: checks the set's bars against the father part solid after apply. Cover below 'required' (− CoverTol) or points outside every part = mismatch.
        /// Points inside other parts (starter bars, laps) are reported, not counted as errors.
        /// </summary>
        private static JObject VerifyBars(TSM.Model m, TSM.RebarSet set, double required, bool endHint, JArray mism)
        {
            var part = set.FatherPart;
            if (part == null) { mism.Add("geometry check: the rebar set has no father part"); return null; }
            var pf = Load(part); var others = new Dictionary<Guid, TSM.Solid>();
            BarMeasure worst = null; int below = 0, outside = 0, orphan = 0; var into = new HashSet<string>(); var bars = Children(set);
            foreach (var b in bars)
            {
                var r = Measure(m, b, part, pf, others, false);
                if (r.Cover != null && (worst == null || r.Cover < worst.Cover)) worst = r;
                if (r.Cover != null && r.Cover < required - CoverTol) below++;
                outside += r.Outside; orphan += r.Orphan; into.UnionWith(r.Into);
            }
            var j = new JObject
            {
                ["required_min_cover_mm"] = required, ["measured_min_cover_mm"] = worst == null ? null : (JToken)Math.Round(worst.Cover.Value, 1),
                ["at_mm"] = worst?.At == null ? null : new JArray(worst.At.Select(x => Math.Round(x, 1))),
                ["face_normal"] = worst?.Normal == null ? null : new JArray(worst.Normal.Select(x => Math.Round(x, 3))),
                ["bar_objects_below_cover"] = below, ["points_outside_part"] = outside, ["points_outside_all_parts"] = orphan, ["extends_into_parts"] = new JArray(into),
                ["method"] = "Signed cover of every bar to the father part solid (outward face normals; sampled every 50 mm, inside the part only): sides and hook legs = distance − bar radius, straight bar tips = tip distance to the face across the bar. Points outside are sampled every 200 mm."
            };
            if (worst != null && worst.Cover < required - CoverTol)
                mism.Add("cover " + Math.Round(worst.Cover.Value, 1) + " mm at [" + string.Join(", ", worst.At.Select(x => Math.Round(x, 1))) + "] (face normal [" + string.Join(", ", worst.Normal.Select(x => Math.Round(x, 2))) +
                         "]) is below the required " + required + " mm in " + below + " of " + bars.Count + " bar object(s)" + (endHint ? "; at bar ends use end_cover" : ""));
            if (orphan > 0) mism.Add(orphan + " sampled bar point(s) lie outside the father part and every other part");
            return j;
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
                for (int i = 0; i < req.Count; i++)   // from_concrete_cover faces follow the part covers: measured, never corrected
                    if (!req[i].FromPart && measured[i] != null && Math.Abs(measured[i].Value - req[i].Cover.Value) > 0.2) { lf[i].AdditonalOffset += req[i].Cover.Value - measured[i].Value; changed = true; }
                if (!changed) break;
                if (!owner.Modify()) { mism.Add("Modify() returned false while correcting the cover"); break; }
                m.CommitChanges();
            }
            var report = new JArray();
            for (int i = 0; i < req.Count; i++)
            {
                var row = new JObject
                {
                    ["leg_face"] = i, ["requested_cover_mm"] = req[i].Want, ["measured_cover_mm"] = measured[i] == null ? null : (JToken)Math.Round(measured[i].Value, 1),
                    ["additional_offset_mm"] = lf != null && i < lf.Count ? (JToken)R(lf[i].AdditonalOffset) : null
                };
                if (req[i].FromPart) { row["offset_type"] = "from_concrete_cover"; row["requested_from"] = req[i].Cover != null ? "cover_mm (check value)" : req[i].ExpectedFrom; }
                report.Add(row);
                if (measured[i] == null) mism.Add("leg face " + i + ": no bar found to measure the cover");
                else if (req[i].Want != null && Math.Abs(measured[i].Value - req[i].Want.Value) > CoverTol) mism.Add("leg face " + i + ": cover " + Math.Round(measured[i].Value, 1) + " mm, " + (req[i].FromPart ? "expected " : "requested ") + req[i].Want + " mm");
            }
            return report;
        }

        /// <summary>Cover of every leg face of the set, measured from its bars without hooks (null = no bar).</summary>
        private static double?[] LegCovers(TSM.RebarSet set)
        {
            var lines = BarLines(Children(set));
            return set.LegFaces.Select(f => RebarMath.Cover(Pts(f.Contour), lines)).ToArray();
        }

        /// <summary>
        /// Leg covers before and after an end detail (report 0.4.5 item 2). The 4-5.5 mm came from the cover measurement: the straight tip of the next
        /// open leg counted for this face, so create_rebar over-corrected AdditonalOffset (fixed in RebarMath.Cover; Rebar-from-MCP 2026-12-06: the legs do
        /// not move with 135° hooks). Kept as a check: from_legface_bar_edge faces that moved are corrected once (only when all bars are affected).
        /// </summary>
        private static JArray KeepLegCovers(TSM.Model m, TSM.RebarSet set, double?[] before, bool allBars, JArray mism)
        {
            set.Select();
            var after = LegCovers(set);
            bool changed = false;
            for (int i = 0; i < before.Length && i < after.Length && i < set.LegFaces.Count; i++)
                if (allBars && set.LegFaces[i].OffsetType == TSM.RebarLegFace.OffsetTypeEnum.FROM_LEGFACE_BAR_EDGE && before[i] != null && after[i] != null && Math.Abs(after[i].Value - before[i].Value) > 0.2)
                { set.LegFaces[i].AdditonalOffset += before[i].Value - after[i].Value; changed = true; }
            if (changed) { if (!set.Modify()) mism.Add("Modify() of the rebar set returned false while keeping the leg covers"); m.CommitChanges(); set.Select(); }
            var now = changed ? LegCovers(set) : after;
            var r = new JArray();
            for (int i = 0; i < before.Length && i < now.Length; i++)
            {
                bool fromPart = i < set.LegFaces.Count && set.LegFaces[i].OffsetType == TSM.RebarLegFace.OffsetTypeEnum.FROM_CONCRETE_COVER;
                r.Add(new JObject
                {
                    ["leg_face"] = i, ["offset_type"] = i < set.LegFaces.Count ? set.LegFaces[i].OffsetType.ToString().ToLowerInvariant() : null,
                    ["cover_before_mm"] = Round1(before[i]), ["cover_after_modifier_mm"] = Round1(after[i]), ["cover_now_mm"] = Round1(now[i]),
                    ["additional_offset_mm"] = i < set.LegFaces.Count ? (JToken)R(set.LegFaces[i].AdditonalOffset) : null
                });
                // from_concrete_cover faces follow the part covers: only reported here
                if (!fromPart && before[i] != null && now[i] != null && Math.Abs(now[i].Value - before[i].Value) > CoverTol)
                    mism.Add("leg face " + i + ": cover " + Round1(now[i]) + " mm after the end detail, " + Round1(before[i]) + " mm before" +
                             (!allBars ? " (bars_affected is not all_bars, so the leg face was not corrected: it would move the other bars)" : ""));
            }
            return r;
        }

        private static JToken Round1(double? v) => v == null ? null : (JToken)Math.Round(v.Value, 1);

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
                bool fromPart = Choice((string)f["offset_type"] ?? "from_legface_bar_edge", field + "[" + i + "].offset_type", "from_legface_bar_edge", "from_concrete_cover") == "from_concrete_cover";
                if (cover < 0) throw W.Invalid(field + "[" + i + "].cover_mm must be 0 or more (mm).");
                if (!fromPart && cover == null) throw W.Invalid(field + "[" + i + "].cover_mm is required with offset_type from_legface_bar_edge (mm from the leg face to the bar surface, 0 or more).");
                if (!fromPart && f["additional_offset_mm"] != null) throw W.Invalid(field + "[" + i + "].additional_offset_mm is used only with offset_type from_concrete_cover (from_legface_bar_edge places the bar at cover_mm).");
                list.Add(new Face { Pts = pts, Cover = cover, Reversed = (bool?)f["reversed"] ?? false, FromPart = fromPart, Additional = (double?)f["additional_offset_mm"] ?? 0 });
            }
            return list;
        }

        private static JArray FacesJson(List<Face> faces) => new JArray(faces.Select(f =>
        {
            var j = new JObject { ["contour_mm"] = new JArray(f.Pts.Select(TeklaQuery.P)), ["cover_mm"] = f.Cover, ["reversed"] = f.Reversed };
            if (!f.FromPart) return j;
            j["offset_type"] = "from_concrete_cover"; j["additional_offset_mm"] = f.Additional;
            j["expected_cover_mm"] = f.Expected; j["expected_from"] = f.ExpectedFrom;
            return j;
        }));

        private static JArray StripCover(JArray faces) => new JArray(faces.Select(f => { var c = (JObject)f.DeepClone(); c.Remove("cover_mm"); c.Remove("expected_cover_mm"); c.Remove("expected_from"); return c; }));

        /// <summary>Fields Select() does not return (Phase 9 apply test 2026-11-28): checked through the generated bars instead.</summary>
        public static readonly string[] NotReadBack = { "layer_order_number", "guidelines[].zones" };

        private static JObject SetView(JObject planned)
        {
            var v = (JObject)planned.DeepClone();
            foreach (var k in new[] { "type", "note", "layer_order_number", "end_cover", "spacing_prediction", "bend_radius_usage", "uda" }) v.Remove(k);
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
            var lf = f.FromPart
                ? new TSM.RebarLegFace { Reversed = f.Reversed, OffsetType = TSM.RebarLegFace.OffsetTypeEnum.FROM_CONCRETE_COVER, AdditonalOffset = f.Additional }
                : new TSM.RebarLegFace { Reversed = f.Reversed, OffsetType = TSM.RebarLegFace.OffsetTypeEnum.FROM_LEGFACE_BAR_EDGE, AdditonalOffset = f.Cover.Value };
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

        /// <summary>Report M-07: centre of the bars of a set, with hooks (Tekla gives no COG for rebar sets or their bars).</summary>
        internal static double[] SetCentroid(TSM.RebarSet s) => RebarMath.Centroid(BarLines(Children(s), true).Select(x => x.pts));

        private static List<(IList<double[]> pts, double diameter)> BarLines(IEnumerable<TSM.Reinforcement> bars, bool withHooks = false)
        {
            var list = new List<(IList<double[]>, double)>();
            foreach (var b in bars)
                foreach (TSM.RebarGeometry g in b.GetRebarGeometries(withHooks))
                    list.Add((g.Shape.Points.Cast<T3D.Point>().Select(p => new[] { p.X, p.Y, p.Z }).ToList(), g.Diameter));
            return list;
        }

        private static JObject Bars(TSM.RebarSet s) => Bars(Children(s));

        /// <summary>Totals of the generated bars (the set itself has no quantities).</summary>
        private static JObject Bars(List<TSM.Reinforcement> bars)
        {
            int n = 0; double kg = 0, mm = 0; var shapes = new SortedDictionary<string, int>();
            foreach (var b in bars)
            {
                var row = new JObject(); TeklaQuery.AddQuantities(b, row);
                n += (int?)row["number_of_bars"] ?? 0; kg += (double?)row["weight_kg"] ?? 0; mm += (double?)row["length_mm"] ?? 0;
                string sc = Shape(b) ?? "none"; shapes[sc] = shapes.TryGetValue(sc, out var c) ? c + 1 : 1;
            }
            return new JObject
            {
                ["bar_objects"] = bars.Count, ["number_of_bars"] = n, ["weight_kg"] = Math.Round(kg, 3), ["length_mm"] = Math.Round(mm, 1),
                ["shape_codes"] = new JObject(shapes.Select(kv => new JProperty(kv.Key, kv.Value)))   // bar objects per Tekla SHAPE report property
            };
        }

        private static JArray Geometry(IEnumerable<TSM.Reinforcement> bars, int limit)
        {
            var r = new JArray();
            foreach (var b in bars)
            {
                string shape = Shape(b);
                foreach (TSM.RebarGeometry g in b.GetRebarGeometries(true))
                {
                    if (r.Count >= limit) return r;
                    r.Add(new JObject { ["bar_guid"] = W.Guid(b), ["shape_code"] = shape, ["diameter_mm"] = R(g.Diameter), ["points_mm"] = new JArray(g.Shape.Points.Cast<T3D.Point>().Select(TeklaQuery.P)) });
                }
            }
            return r;
        }

        /// <summary>Tekla's shape code (report property SHAPE, e.g. "00", "21", "99"), or null.</summary>
        private static string Shape(TSM.Reinforcement b) { string s = ""; return b.GetReportProperty("SHAPE", ref s) && s.Length > 0 ? s : null; }

        private JToken ActualDiameter(string grade, string size)
        {
            var row = _query.CatalogRows("rebar").FirstOrDefault(r => string.Equals((string)r["grade"], grade, StringComparison.OrdinalIgnoreCase) && string.Equals((string)r["size"], size, StringComparison.OrdinalIgnoreCase));
            return row?["actual_diameter_mm"];
        }

        // ================= helpers =================

        private TSM.RebarSet Set(TSM.Model m, JObject p) =>
            W.Single(m, (string)p["rebar_set_guid"], "rebar_set_guid") as TSM.RebarSet ?? throw W.Invalid("rebar_set_guid must be a rebar set.");

        /// <summary>
        /// Catalog row of grade + size. A grade/size can have one row per usage (SE_Asia: main R 12d, tie/stirrup R 2d); user decision 2026-12-03:
        /// the tie/stirrup row is the default, usage "main" picks the main row. Falls back to the first row when the usage has none.
        /// </summary>
        internal JObject Catalog(string grade, string size, string usage = null)
        {
            string want = Choice(usage ?? "tie_stirrup", "usage", "main", "tie_stirrup") == "main" ? "main" : "tie/stirrup";
            var rows = _query.CatalogRows("rebar").Where(r => string.Equals((string)r["grade"], grade, StringComparison.OrdinalIgnoreCase) && string.Equals((string)r["size"], size, StringComparison.OrdinalIgnoreCase)).ToList();
            var cat = rows.FirstOrDefault(r => string.Equals(((string)r["usage"] ?? "").Trim(), want, StringComparison.OrdinalIgnoreCase)) ?? rows.FirstOrDefault();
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
