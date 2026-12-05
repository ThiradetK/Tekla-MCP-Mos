using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using T3D = Tekla.Structures.Geometry3d;
using TSD = Tekla.Structures.Drawing;
using TSM = Tekla.Structures.Model;

namespace TeklaMcp.Tekla
{
    /// <summary>
    /// Phase 14: drawing views, objects, marks, dimensions, arrange. Spike S14b (Probe21) measured the real effects:
    /// - every write runs with the drawing open (opened without showing it, closed with save); closed, PlaceViews did nothing;
    /// - Mark.MoveObjectRelative returns true but moves nothing, so marks move with InsertionPoint + Modify;
    /// - CreateDimensionSet ignores the distance, so Distance is set again after the insert;
    /// - GetRelatedObjects returns marks of ALL views, so marks are matched to the view with IsSameDatabaseObject.
    /// Drawing objects have no public identifier: object_id = view + kind + position. Ambiguous ids and marks for which
    /// Tekla returns no position (insertion (0,0) and an empty box) are never changed or deleted.
    /// </summary>
    internal sealed partial class TeklaDrawing
    {
        public const int MaxDrawingObjects = 200;
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // ================= read =================

        /// <summary>READ: views and their objects. args: drawing_id, view_key, types[], offset, limit</summary>
        public JObject Objects(JObject a)
        {
            var m = _session.RequireModel();
            var dh = Handler();
            var d = Find(dh, (string)a["drawing_id"]);
            var src = Active(dh) is TSD.Drawing act && Id(act) == Id(d) ? act : d;
            var types = a["types"]?.Values<string>().ToList();
            int offset = (int?)a["offset"] ?? 0, limit = (int?)a["limit"] ?? 100;
            var views = new JArray(); var rows = new List<JObject>();
            foreach (var v in Views(src))
            {
                if (a["view_key"] != null && ViewKey(v) != (string)a["view_key"]) continue;
                views.Add(ViewRow(v));
                var objs = ViewObjects(v); var inView = MarksOf(objs);
                foreach (var (o, key) in objs)
                {
                    string kind = ObjKind(o);
                    if (types != null && types.Count > 0 && !types.Contains(kind)) continue;
                    rows.Add(ObjRow(m, o, key, kind, inView));
                }
            }
            var layout = PageLayout(dh, d, offset);
            ApplyFrames(views, layout);
            return new JObject
            {
                ["drawing"] = Row(d, Active(dh)), ["views"] = views, ["layout"] = layout, ["total"] = rows.Count, ["offset"] = offset,
                ["items"] = new JArray(rows.Skip(offset).Take(limit)),
                ["note"] = "object_id = view key + kind + position; it changes when the object or its view moves. Rebar rows: model_guid is the rebar set (or group / bar) found through the model bars the object shows (model_objects); several rebar objects can belong to one set. Marks with empty = true show nothing and are not counted in marks."
            };
        }

        /// <summary>READ: per view, parts/rebar without marks, objects with several marks, marks showing "(?)". args: drawing_id, require[] (part, rebar)</summary>
        public JObject CheckMarks(JObject a)
        {
            var m = _session.RequireModel();
            var dh = Handler();
            var d = Find(dh, (string)a["drawing_id"]);
            var src = Active(dh) is TSD.Drawing act && Id(act) == Id(d) ? act : d;
            var require = a["require"]?.Values<string>().ToList() ?? new List<string> { "part", "rebar" };
            var result = new JArray(); int missing = 0, multi = 0, unknown = 0, onlyEmpty = 0, emptyMarks = 0, spacingDiffers = 0, unmarkedSets = 0;
            foreach (var v in Views(src))
            {
                var unmarked = new JArray(); var doubled = new JArray(); var q = new JArray(); var emptyOnly = new JArray(); var spacing = new JArray();
                var sets = new Dictionary<string, bool>();   // rebar set (or group / bar) GUID -> has a mark in this view
                int checkedObjs = 0;
                var objs = ViewObjects(v); var inView = MarksOf(objs);
                foreach (var (o, key) in objs)
                {
                    string kind = ObjKind(o);
                    if (kind == "mark")
                    {
                        if (inView.Any(y => y.empty && y.m.IsSameDatabaseObject(o))) { emptyMarks++; continue; }
                        string text = MarkText((TSD.Mark)o);
                        if (text.Contains("(?)")) q.Add(new JObject { ["object_id"] = key, ["mark_text"] = text });
                        if (MarkSpacing(m, (TSD.Mark)o, text) is JObject sp) { sp.AddFirst(new JProperty("mark_text", text)); sp.AddFirst(new JProperty("object_id", key)); spacing.Add(sp); }
                        continue;
                    }
                    if (!require.Contains(kind)) continue;
                    checkedObjs++;
                    var row = ObjRow(m, o, key, kind, inView); int marks = (int)row["marks"];
                    if (marks == 0) (row["empty_marks"] != null ? emptyOnly : unmarked).Add(row); else if (marks > 1) doubled.Add(row);
                    if (kind == "rebar" && (string)row["model_guid"] is string g) sets[g] = (sets.TryGetValue(g, out bool had) && had) || marks > 0;
                }
                missing += unmarked.Count; multi += doubled.Count; unknown += q.Count; onlyEmpty += emptyOnly.Count; spacingDiffers += spacing.Count; unmarkedSets += sets.Count(x => !x.Value);
                result.Add(new JObject
                {
                    ["view_key"] = ViewKey(v), ["checked_objects"] = checkedObjs, ["without_mark"] = unmarked, ["only_empty_marks"] = emptyOnly, ["several_marks"] = doubled, ["marks_with_unknown_number"] = q,
                    ["marked_sets"] = new JArray(sets.Where(x => x.Value).Select(x => x.Key)), ["unmarked_sets"] = new JArray(sets.Where(x => !x.Value).Select(x => x.Key)), ["spacing_differs"] = spacing
                });
            }
            var ids = dh.GetModelObjectIdentifiers(d);
            return new JObject
            {
                ["drawing"] = Row(d, Active(dh)), ["require"] = new JArray(require),
                ["counts"] = new JObject { ["without_mark"] = missing, ["only_empty_marks"] = onlyEmpty, ["several_marks"] = multi, ["marks_with_unknown_number"] = unknown, ["empty_marks"] = emptyMarks, ["unmarked_sets"] = unmarkedSets, ["spacing_differs"] = spacingDiffers, ["model_objects_in_drawing"] = ids.Count },
                ["views"] = result,
                ["note"] = "Mark text is read only when Tekla returns it (marks Tekla created itself often read empty), so marks_with_unknown_number may be incomplete. " +
                           "Empty marks (no content and no position, e.g. MOS-None of REBAR_sequence on bars of earlier steps) show nothing and do not count as marks: objects that have only such marks are listed under only_empty_marks, not without_mark. " +
                           "marked_sets / unmarked_sets: rebar sets (or groups / single bars) shown in the view, by model GUID; a set counts as marked when one of its rebar objects has a mark. " +
                           "spacing_differs: marks whose \"@ n\" differs by more than 1 mm from the spacing of the bars they mark (e.g. MOS shows the target spacing CC_TARGET, Tekla spreads the bars evenly)."
            };
        }

        // ================= views =================

        private JObject CreateView(JObject p, bool apply)
        {
            var dh = Handler();
            var d = Find(dh, (string)p["drawing_id"]);
            RefuseOtherOpen(dh, d);
            if (d.UpToDateStatus != TSD.DrawingUpToDateStatus.DrawingIsUpToDate) throw Invalid("The drawing is not up to date (" + d.UpToDateStatus + "); update it first (tekla_update_drawings).");
            string kind = ((string)p["kind"] ?? "").ToLowerInvariant();
            var kinds = new[] { "front", "top", "back", "bottom", "3d", "section", "detail", "model" };
            if (!kinds.Contains(kind)) throw Invalid("kind must be one of " + string.Join(", ", kinds) + ".");
            // report D-07: apply failed with "This command does not work for GA drawings" (top, 3d) and left the GA open
            if (d is TSD.GADrawing && kind != "section" && kind != "detail" && kind != "model")
                throw Invalid("Tekla cannot create a " + kind + " view in a GA drawing (it refuses with \"This command does not work for GA drawings\"); use kind \"model\" (look_direction_model + a model box, e.g. a plan at a level). Section and detail views from a GA view are not tested.");
            var ins = Pt2(p, "insertion_point_mm");
            var planned = new JObject { ["drawing_id"] = Id(d), ["kind"] = kind, ["insertion_point_mm"] = P2(ins) };
            if (p["scale"] != null) planned["scale"] = Positive((double?)p["scale"], "scale");
            if (p["view_attributes"] != null) planned["view_attributes"] = (string)p["view_attributes"];
            if (kind == "section" || kind == "detail")
            {
                var from = ViewByKey(d, (string)p["from_view_key"] ?? throw Invalid("from_view_key is required for " + kind + " (tekla_get_drawing_objects lists view keys)."));
                if (from.ViewType == TSD.View.ViewTypes._3DView) throw Invalid("Section and detail views cannot be created from a 3D view (Tekla refuses it); use a front, top or section view.");
                planned["from_view_key"] = ViewKey(from);
                if (kind == "section")
                {
                    if (p["start_model_mm"] != null || p["end_model_mm"] != null)
                    {
                        if (p["start_mm"] != null || p["end_mm"] != null) throw Invalid("give start_mm/end_mm (view coordinates) or start_model_mm/end_model_mm (model coordinates), not both.");
                        var toView = T3D.MatrixFactory.ToCoordinateSystem(from.DisplayCoordinateSystem);
                        planned["start_model_mm"] = P3(Pt3(p, "start_model_mm")); planned["end_model_mm"] = P3(Pt3(p, "end_model_mm"));
                        planned["start_mm"] = P2(toView.Transform(Pt3(p, "start_model_mm"))); planned["end_mm"] = P2(toView.Transform(Pt3(p, "end_model_mm")));
                    }
                    else { planned["start_mm"] = P2(Pt2(p, "start_mm")); planned["end_mm"] = P2(Pt2(p, "end_mm")); }
                    T3D.Point s = Pt2(planned, "start_mm"), e = Pt2(planned, "end_mm");
                    if (TeklaWrite.Dist(s, e) < 1) throw Invalid("The section cut line has no length in the from_view (start and end coincide in its coordinates).");
                    var fcs = from.DisplayCoordinateSystem;
                    var look = ViewMath.SectionLook(D3(fcs.AxisX), D3(fcs.AxisY), s.X, s.Y, e.X, e.Y);
                    // report D-03: the look direction follows start -> end; with look_direction_model the server picks the order
                    if (p["look_direction_model"] != null)
                    {
                        var want = Dir3(p, "look_direction_model"); double k = ViewMath.Dot(look, want);
                        if (Math.Abs(k) < 0.99) throw Invalid("A section along this cut line looks along " + J3(look).ToString(Newtonsoft.Json.Formatting.None) + " or the opposite (perpendicular to the cut line, in the from_view's plane), not along look_direction_model " + J3(want).ToString(Newtonsoft.Json.Formatting.None) + ".");
                        if (k < 0)
                        {
                            foreach (var (a, b) in new[] { ("start_mm", "end_mm"), ("start_model_mm", "end_model_mm") })
                                if (planned[a] != null) { var t = planned[a]; planned[a] = planned[b]; planned[b] = t; }
                            look = new[] { -look[0], -look[1], -look[2] }; planned["cut_line_reversed"] = true;
                        }
                    }
                    planned["look_direction_model"] = J3(look);
                    planned["depth_up_mm"] = NonNegative((double?)p["depth_up_mm"], "depth_up_mm"); planned["depth_down_mm"] = NonNegative((double?)p["depth_down_mm"], "depth_down_mm");
                }
                else { planned["center_mm"] = P2(Pt2(p, "center_mm")); planned["boundary_mm"] = P2(Pt2(p, "boundary_mm")); planned["label_mm"] = P2(Pt2(p, "label_mm")); }
            }
            double[][] axes = null, box = null; double[] origin = null;
            if (kind == "model")
            {
                // report D-06/D-07, spike S23: new View(sheet, system, system, box).Insert() works in GA and cast unit drawings and survives save + reopen
                var look = Dir3(p, "look_direction_model");
                axes = ViewMath.Axes(look, p["up_direction_model"] != null ? Dir3(p, "up_direction_model") : ViewMath.DefaultUp(look)) ?? throw Invalid("up_direction_model must not be parallel to look_direction_model.");
                T3D.Point lo = Pt3(p, "box_min_model_mm"), hi = Pt3(p, "box_max_model_mm");
                if (hi.X - lo.X < 1 || hi.Y - lo.Y < 1 || hi.Z - lo.Z < 1) throw Invalid("box_max_model_mm must be larger than box_min_model_mm in x, y and z (mm).");
                origin = new[] { (lo.X + hi.X) / 2, (lo.Y + hi.Y) / 2, (lo.Z + hi.Z) / 2 };
                box = ViewMath.BoxInView(new[] { lo.X, lo.Y, lo.Z }, new[] { hi.X, hi.Y, hi.Z }, origin, axes[0], axes[1]);
                planned["look_direction_model"] = J3(look); planned["up_direction_model"] = J3(axes[1]); planned["view_x_axis_model"] = J3(axes[0]);
                planned["box_min_model_mm"] = P3(lo); planned["box_max_model_mm"] = P3(hi);
            }
            else if (kind != "section" && (p["look_direction_model"] != null || p["box_min_model_mm"] != null)) throw Invalid("look_direction_model is for section and model views, box_min/max_model_mm for model views.");
            var preview = Preview("Create a " + kind + " view in drawing " + Id(d) + " at sheet [" + ins.X + ", " + ins.Y + "] mm" +
                (planned["look_direction_model"] != null ? ", looking along " + planned["look_direction_model"].ToString(Newtonsoft.Json.Formatting.None) + " (model)" : "") + ".", planned);
            if (planned["view_attributes"] != null && ViewSettingsWarning(_session.RequireModel(), (string)planned["view_attributes"], kind == "section" || kind == "model") is string vw) ((JArray)preview["warnings"]).Add(vw);
            NoteOpen(preview, dh);
            if (!apply) return preview;

            string id = Id(d);
            var beforeKeys = new HashSet<string>(Views(d).Select(ViewKey));
            var mism = new JArray(); string newKey = null;
            var layout = Edit(dh, d, mism, ad =>
            {
                // Tekla may change the Point objects it is given, so the ones used for the comparison are never passed in
                var at = Pt2(p, "insertion_point_mm");
                var va = new TSD.View.ViewAttributes();
                TSD.View v = null; bool ok;
                switch (kind)
                {
                    case "front": ok = TSD.View.CreateFrontView(ad, at, va, out v); break;
                    case "top": ok = TSD.View.CreateTopView(ad, at, va, out v); break;
                    case "back": ok = TSD.View.CreateBackView(ad, at, va, out v); break;
                    case "bottom": ok = TSD.View.CreateBottomView(ad, at, va, out v); break;
                    case "3d": ok = TSD.View.Create3dView(ad, at, va, out v); break;
                    case "section":
                        ok = TSD.View.CreateSectionView(ViewByKey(ad, (string)planned["from_view_key"]), Pt2(planned, "start_mm"), Pt2(planned, "end_mm"), at,
                            (double)planned["depth_up_mm"], (double)planned["depth_down_mm"], va, new TSD.SectionMarkBase.SectionMarkAttributes(), out v, out TSD.SectionMark _);
                        break;
                    case "model":
                        Func<T3D.CoordinateSystem> cs = () => new T3D.CoordinateSystem(new T3D.Point(origin[0], origin[1], origin[2]), new T3D.Vector(axes[0][0], axes[0][1], axes[0][2]), new T3D.Vector(axes[1][0], axes[1][1], axes[1][2]));
                        v = new TSD.View(ad.GetSheet(), cs(), cs(), new T3D.AABB(new T3D.Point(box[0][0], box[0][1], box[0][2]), new T3D.Point(box[1][0], box[1][1], box[1][2])));
                        ok = v.Insert() && ad.CommitChanges() && v.Select();
                        break;
                    default:
                        ok = TSD.View.CreateDetailView(ViewByKey(ad, (string)planned["from_view_key"]), Pt2(planned, "center_mm"), Pt2(planned, "boundary_mm"), Pt2(planned, "label_mm"), at,
                            va, new TSD.DetailMark.DetailMarkAttributes(), out v, out TSD.DetailMark _);
                        break;
                }
                if (!ok || v == null) throw new TeklaException("insert_failed", "Tekla refused to create the " + kind + " view.");
                // spike S17: settings given at creation skip the view filter and object level settings; loading them into the view applies them
                if (planned["view_attributes"] != null)
                {
                    LoadViewSettings(v, (string)planned["view_attributes"]);
                    if (!ad.CommitChanges() || !v.Select()) throw new TeklaException("modify_failed", "Could not read the new view back after loading its settings.");
                }
                if (!SetView(ad, v, (double?)planned["scale"], Pt2(p, "insertion_point_mm"))) throw new TeklaException("insert_failed", "View.Modify returned false for the new view.");
            }, layout: true);
            var d2 = After(dh, id);
            var added = Views(d2).Where(v => !beforeKeys.Contains(ViewKey(v))).ToList();
            if (added.Count != 1) mism.Add("expected 1 new view, found " + added.Count);
            else
            {
                newKey = ViewKey(added[0]);
                if (TeklaWrite.Dist(added[0].Origin, ins) > 0.5) mism.Add("view origin read back " + P2(added[0].Origin).ToString(Newtonsoft.Json.Formatting.None));
                string type = added[0].ViewType.ToString().TrimStart('_');
                if (!type.StartsWith(kind, StringComparison.OrdinalIgnoreCase)) mism.Add("view type read back " + type);
                if (planned["scale"] != null && Math.Abs(added[0].Attributes.Scale - (double)planned["scale"]) > 1e-6) mism.Add("scale read back 1:" + added[0].Attributes.Scale);
                if (planned["look_direction_model"] is JArray want && ViewMath.Dot(Look(added[0]), want.Values<double>().ToArray()) < 0.99) mism.Add("look direction read back " + J3(Look(added[0])).ToString(Newtonsoft.Json.Formatting.None));
                if (kind == "section" && Depths(added[0]) is JObject dep && (Math.Abs((double)dep["depth_up_mm"] - (double)planned["depth_up_mm"]) > 1 || Math.Abs((double)dep["depth_down_mm"] - (double)planned["depth_down_mm"]) > 1))
                    mism.Add("depth read back up " + dep["depth_up_mm"] + " / down " + dep["depth_down_mm"] + " mm");
            }
            var r = Applied("Created a " + kind + " view" + (newKey != null ? " " + newKey : "") + ".", new[] { id }, new JArray(added.Select(ViewRow)), mism);
            r["view_key"] = newKey;
            r["not_read_back"] = new JArray("view filter and object level settings (only their effect: rebar_shown)", "section line position", "detail points");
            if (kind == "section") r["note"] = "The section view lists every rebar set of the drawing as a whole, also sets without a bar within depth_up_mm / depth_down_mm (spike S23).";
            return WithLayout(r, layout);
        }

        private JObject ModifyViews(JObject p, bool apply)
        {
            var dh = Handler();
            var d = Find(dh, (string)p["drawing_id"]);
            RefuseOtherOpen(dh, d);
            var src = Current(dh, d);
            var keys = (p["view_keys"] as JArray)?.Values<string>().Distinct().ToList() ?? new List<string>();
            if (keys.Count == 0 || keys.Count > 50) throw Invalid("view_keys must contain 1-50 view keys.");
            var views = keys.Select(k => ViewByKey(src, k)).ToList();
            bool delete = (bool?)p["delete"] ?? false;
            var set = p["set"] as JObject;
            if (!delete && (set == null || !set.Properties().Any())) throw Invalid("give set (origin_mm, move_mm, scale, view_attributes) or delete=true.");
            if (delete && set != null && set.Properties().Any()) throw Invalid("give either set or delete=true, not both.");
            if (set != null && set["origin_mm"] != null && set["move_mm"] != null) throw Invalid("give origin_mm or move_mm, not both.");
            if (set != null && set["origin_mm"] != null && views.Count > 1) throw Invalid("origin_mm moves one view; use move_mm for several views.");
            var changes = new JArray(views.Select(v =>
            {
                var c = new JObject { ["view_key"] = ViewKey(v) };
                if (delete) { c["delete"] = true; return c; }
                if (set["origin_mm"] != null) c["origin_mm"] = new JObject { ["from"] = P2(v.Origin), ["to"] = P2(Pt2(set, "origin_mm")) };
                if (set["move_mm"] != null) { var mv = Pt2(set, "move_mm"); c["origin_mm"] = new JObject { ["from"] = P2(v.Origin), ["to"] = P2(new T3D.Point(v.Origin.X + mv.X, v.Origin.Y + mv.Y, 0)) }; }
                if (set["scale"] != null) c["scale"] = new JObject { ["from"] = v.Attributes.Scale, ["to"] = Positive((double?)set["scale"], "scale") };
                if (set["view_attributes"] != null) c["view_attributes"] = new JObject { ["to"] = (string)set["view_attributes"] ?? throw Invalid("view_attributes must be a view settings name."), ["rebar_shown_before"] = RebarShown(v) };
                return c;
            }));
            var preview = Preview((delete ? "DELETE " : "Modify ") + views.Count + " view(s) in drawing " + Id(d) + (delete ? " with everything in them. This cannot be undone." : "."), new JObject { ["changes"] = changes });
            preview["objects"] = new JArray(views.Select(v => { var r = ViewRow(v); if (delete) r["deleted_with_view"] = new JArray(ViewObjects(v).Select(x => x.key)); return r; }));
            // deleting a detail view also removed its detail mark in the front view (apply test); the API does not link a mark to its view
            var symbols = delete ? Symbols(src).Where(k => !keys.Any(x => k.StartsWith(x + "/"))).ToList() : new List<string>();
            if (delete) preview["marks_in_other_views_may_be_deleted"] = new JArray(symbols);
            if (set?["view_attributes"] != null && ViewSettingsWarning(_session.RequireModel(), (string)set["view_attributes"], views.Any(v => v.ViewType == TSD.View.ViewTypes.SectionView || v.ViewType == TSD.View.ViewTypes.ModelView)) is string vw) ((JArray)preview["warnings"]).Add(vw);
            NoteOpen(preview, dh);
            if (!apply) return preview;

            string id = Id(d); var mism = new JArray();
            var layout = Edit(dh, d, mism, ed =>
            {
                foreach (var c in changes.OfType<JObject>())
                {
                    var v = ViewByKey(ed, (string)c["view_key"]);
                    if (delete) { if (!v.Delete()) mism.Add((string)c["view_key"] + ": Delete returned false"); continue; }
                    // without origin_mm/move_mm the origin stays where it was before any change: loading view settings or a scale change alone would move it
                    var to = c["origin_mm"] != null ? Pt2((JObject)c["origin_mm"], "to") : new T3D.Point(v.Origin.X, v.Origin.Y, 0);
                    // view settings first: loading them also sets their scale, which a requested scale then replaces
                    if (c["view_attributes"] != null) { LoadViewSettings(v, (string)c["view_attributes"]["to"]); if (!ed.CommitChanges() || !v.Select()) mism.Add((string)c["view_key"] + ": not read back after loading view settings"); }
                    if (!SetView(ed, v, (double?)c["scale"]?["to"], to)) mism.Add((string)c["view_key"] + ": Modify returned false");
                }
            }, layout: true);
            var d2 = After(dh, id); var now = Views(d2).ToList(); var rows = new JArray();
            foreach (var c in changes.OfType<JObject>())
            {
                if (delete) { if (now.Any(v => ViewKey(v) == (string)c["view_key"])) mism.Add((string)c["view_key"] + " still exists after delete"); continue; }
                var to = c["origin_mm"] != null ? Pt2((JObject)c["origin_mm"], "to") : null;
                string key = to != null ? ((string)c["view_key"]).Split('@')[0] + "@" + R(to.X) + "," + R(to.Y) : (string)c["view_key"];
                var v = now.FirstOrDefault(x => ViewKey(x) == key);
                if (v == null) { mism.Add("view " + key + " not found after apply (Tekla may have placed it elsewhere): views now " + string.Join(", ", now.Select(ViewKey))); continue; }
                rows.Add(ViewRow(v));
                if (c["scale"] != null && Math.Abs(v.Attributes.Scale - (double)c["scale"]["to"]) > 1e-6) mism.Add(key + " scale read back 1:" + v.Attributes.Scale);
            }
            var result = Applied((delete ? "Deleted " : "Modified ") + views.Count + " view(s).", new[] { id }, rows, mism);
            if (delete) { var left = new HashSet<string>(Symbols(d2)); result["deleted_marks_in_other_views"] = new JArray(symbols.Where(k => !left.Contains(k))); }
            return WithLayout(result, layout);
        }

        /// <summary>In one Modify Tekla scales about the frame centre and ignores the origin (apply test), so scale is set first and the origin after it.</summary>
        private static bool SetView(TSD.Drawing d, TSD.View v, double? scale, T3D.Point origin)
        {
            if (scale != null)
            {
                v.Attributes.Scale = scale.Value;
                if (!v.Modify() || !d.CommitChanges() || !v.Select()) return false;
            }
            v.Origin = origin;
            return v.Modify();
        }

        // ================= dimensions, marks =================

        private JObject AddDimensions(JObject p, bool apply)
        {
            var dh = Handler();
            var d = Find(dh, (string)p["drawing_id"]);
            RefuseOtherOpen(dh, d);
            var v = ViewByKey(Current(dh, d), (string)p["view_key"] ?? throw Invalid("view_key is required."));
            if (p["points_mm"] != null && p["points_model_mm"] != null) throw Invalid("give points_mm (view coordinates) or points_model_mm (model coordinates), not both.");
            var toView = T3D.MatrixFactory.ToCoordinateSystem(v.DisplayCoordinateSystem);
            // model points are converted to view coordinates (spike S21: bars converted this way lie on Tekla's own leader points)
            var pts = p["points_model_mm"] is JArray mp ? mp.Select((x, i) => { var q = toView.Transform(Pt3(x as JArray, "points_model_mm[" + i + "]")); return new T3D.Point(Math.Round(q.X, 1), Math.Round(q.Y, 1), 0); }).ToList()
                : (p["points_mm"] as JArray)?.Select((x, i) => Pt2(x as JArray, "points_mm[" + i + "]")).ToList() ?? throw Invalid("points_mm ([[x, y], ...] in view coordinates) or points_model_mm ([[x, y, z], ...] model mm) is required.");
            if (pts.Count < 2 || pts.Count > 50) throw Invalid("points_mm must contain 2-50 points.");
            if (p["direction"] != null && p["direction_model"] != null) throw Invalid("give direction (view) or direction_model (model), not both.");
            T3D.Point dir;
            if (p["direction_model"] != null)
            {
                // a model vector into the view: difference of two transformed points (the transform also moves points)
                T3D.Point a0 = toView.Transform(new T3D.Point(0, 0, 0)), a1 = toView.Transform(Pt3(p, "direction_model"));
                dir = new T3D.Point(Math.Round(a1.X - a0.X, 6), Math.Round(a1.Y - a0.Y, 6), 0);
                if (Math.Abs(dir.X) + Math.Abs(dir.Y) < 1e-6 * (Math.Abs(a1.Z - a0.Z) + 1)) throw Invalid("direction_model points along the view depth, so it has no direction in view " + ViewKey(v) + ".");
            }
            else dir = p["direction"] != null ? Pt2(p, "direction") : throw Invalid("direction ([x, y] in view coordinates) or direction_model ([x, y, z] model vector) is required.");
            if (Math.Abs(dir.X) + Math.Abs(dir.Y) < 1e-9) throw Invalid("direction must not be zero.");
            // Tekla refuses ("Object Modifying failed") when the dimension line runs along its own up direction (Phase 21 test: footing front view on its side)
            if (pts.Count >= 2)
            {
                double lx = pts[pts.Count - 1].X - pts[0].X, ly = pts[pts.Count - 1].Y - pts[0].Y, len = Math.Sqrt(lx * lx + ly * ly), dl = Math.Sqrt(dir.X * dir.X + dir.Y * dir.Y);
                if (len > 1e-6 && Math.Abs(lx * dir.Y - ly * dir.X) < 1e-3 * len * dl)
                    throw Invalid("The direction is parallel to the dimension points in view " + ViewKey(v) + " (points from [" + R(pts[0].X) + ", " + R(pts[0].Y) + "] to [" + R(pts[pts.Count - 1].X) + ", " + R(pts[pts.Count - 1].Y) + "]); give a direction across them" +
                                  (p["points_model_mm"] != null ? " (direction_model takes a model vector)." : "."));
            }
            double dist = NonNegative((double?)p["distance_mm"], "distance_mm");
            var planned = new JObject { ["drawing_id"] = Id(d), ["view_key"] = ViewKey(v), ["points_mm"] = new JArray(pts.Select(P2)), ["direction"] = P2(dir), ["distance_mm"] = dist };
            if (p["points_model_mm"] != null) planned["points_model_mm"] = p["points_model_mm"].DeepClone();
            if (p["direction_model"] != null) planned["direction_model"] = p["direction_model"].DeepClone();
            if (p["attributes"] != null) planned["attributes"] = (string)p["attributes"];
            var preview = Preview("Add a dimension line with " + pts.Count + " points to view " + ViewKey(v) + ".", planned);
            NoteOpen(preview, dh);
            if (!apply) return preview;

            string id = Id(d); var mism = new JArray();
            var before = ViewObjects(v).Where(x => x.o is TSD.StraightDimensionSet).Select(x => LineKey((TSD.StraightDimensionSet)x.o)).ToList();
            Edit(dh, d, mism, ed =>
            {
                var pl = new TSD.PointList(); foreach (var q in pts) pl.Add(new T3D.Point(q.X, q.Y, 0));
                var h = new TSD.StraightDimensionSetHandler();
                var set = planned["attributes"] != null
                    ? h.CreateDimensionSet(ViewByKey(ed, (string)planned["view_key"]), pl, new T3D.Vector(dir.X, dir.Y, 0), dist, new TSD.StraightDimensionSet.StraightDimensionSetAttributes((string)planned["attributes"]))
                    : h.CreateDimensionSet(ViewByKey(ed, (string)planned["view_key"]), pl, new T3D.Vector(dir.X, dir.Y, 0), dist);
                if (set == null) throw new TeklaException("insert_failed", "Tekla refused to create the dimension line.");
                // CreateDimensionSet ignores the distance (spike S14b): commit, reselect and set it
                ed.CommitChanges(); set.Select();
                set.Distance = dist;
                if (!set.Modify()) throw new TeklaException("insert_failed", "StraightDimensionSet.Modify (distance) returned false.");
            });
            var v2 = ViewByKey(After(dh, id), (string)planned["view_key"]);
            var lines = ViewObjects(v2).Where(x => x.o is TSD.StraightDimensionSet).ToList();
            var added = NewIndexes(before, lines.Select(x => LineKey((TSD.StraightDimensionSet)x.o))).Select(i => lines[i]).ToList();
            if (added.Count != 1) mism.Add("expected 1 new dimension line in the view, found " + added.Count);
            else
            {
                var ds = (TSD.StraightDimensionSet)added[0].o;
                if (Math.Abs(ds.Distance - dist) > 0.5) mism.Add("distance_mm read back " + ds.Distance);
                var segs = Each(ds.GetObjects()).OfType<TSD.StraightDimension>().ToList();
                if (segs.Count != pts.Count - 1) mism.Add("expected " + (pts.Count - 1) + " segment(s), read back " + segs.Count);
                var ends = segs.SelectMany(x => new[] { x.StartPoint, x.EndPoint }).ToList();
                foreach (var q in pts) if (!ends.Any(e => TeklaWrite.Dist(e, q) < 0.5)) mism.Add("point " + P2(q).ToString(Newtonsoft.Json.Formatting.None) + " is not in the dimension line after apply");
                var up = dir.X * dir.X + dir.Y * dir.Y;
                foreach (var x in segs) if ((x.UpDirection.X * dir.X + x.UpDirection.Y * dir.Y) / Math.Sqrt(up * (x.UpDirection.X * x.UpDirection.X + x.UpDirection.Y * x.UpDirection.Y)) < 0.999) mism.Add("direction read back [" + R(x.UpDirection.X) + ", " + R(x.UpDirection.Y) + "]");
            }
            var r = Applied("Added a dimension line.", new[] { id }, new JArray(added.Select(x => ObjRow(null, x.o, x.key, "dimension"))), mism);
            return r;
        }

        private JObject AddMarks(TSM.Model m, JObject p, bool apply)
        {
            var dh = Handler();
            var d = Find(dh, (string)p["drawing_id"]);
            RefuseOtherOpen(dh, d);
            var v = ViewByKey(Current(dh, d), (string)p["view_key"] ?? throw Invalid("view_key is required."));
            var guids = new HashSet<string>(p["part_guids"]?.Values<string>() ?? new string[0], StringComparer.OrdinalIgnoreCase);
            bool unmarkedParts = (bool?)p["unmarked_parts"] ?? false, unmarkedRebar = (bool?)p["unmarked_rebar"] ?? false, withEmpty = (bool?)p["mark_empty_marked"] ?? false;
            if (guids.Count == 0 && !unmarkedParts && !unmarkedRebar) throw Invalid("give part_guids, unmarked_parts=true and/or unmarked_rebar=true.");
            var shown = new HashSet<string>(ViewObjects(v).Where(x => x.o is TSD.Part).Select(x => ObjRow(m, x.o, x.key, "part")["model_guid"]?.ToString() ?? ""), StringComparer.OrdinalIgnoreCase);
            var notInView = guids.Where(g => !shown.Contains(g)).ToList();
            if (notInView.Count > 0) throw Invalid("Parts not shown in view " + ViewKey(v) + ": " + string.Join(", ", notInView.Take(10)));
            bool auto = p["insertion_point_mm"] == null && p["leader_point_mm"] == null;
            if (!auto && (p["insertion_point_mm"] == null || p["leader_point_mm"] == null)) throw Invalid("give insertion_point_mm and leader_point_mm together (one mark), or leave both out (rebar: a mark next to each rebar object).");
            string side = (string)p["mark_side"] ?? "right";
            if (side != "right" && side != "left") throw Invalid("mark_side must be \"right\" or \"left\".");
            double gap = p["mark_gap_mm"] != null ? Positive((double?)p["mark_gap_mm"], "mark_gap_mm") : 5;
            var hidden = new List<JObject>();
            var targets = Targets(m, v, guids, unmarkedParts, unmarkedRebar, hidden, withEmpty);
            string onlyEmpty = hidden.Count > 0 ? hidden.Count + " object(s) have only empty marks (no text: MOS-None of earlier steps, or Tekla's default rebar marks of a front view) and are left as they are; mark_empty_marked=true marks them too" : null;
            if (targets.Count == 0) throw Invalid("Nothing to mark in view " + ViewKey(v) + " (every requested object already has a mark" + (onlyEmpty != null ? "; " + onlyEmpty : "") + ").");
            List<Placed> plan;
            if (!auto)
            {
                if (targets.Count > 1) throw Invalid(targets.Count + " objects match, but the given points are for one mark: select exactly one object (part_guids with one part), or leave out insertion_point_mm and leader_point_mm to place a mark next to each rebar object.");
                plan = new List<Placed> { new Placed { Row = targets[0], Sig = "", Leader = Pt2(p, "leader_point_mm"), Ins = Pt2(p, "insertion_point_mm") } };
            }
            else
            {
                if (targets.Any(t => (string)t["type"] != "rebar")) throw Invalid("Without insertion_point_mm and leader_point_mm only rebar is marked (the leader starts on a bar); parts need both points, one part per call.");
                if (targets.Count > MaxMarks) throw Invalid(targets.Count + " rebar objects without a mark; at most " + MaxMarks + " per call.");
                plan = Place(m, v, targets, ViewObjects(v).ToDictionary(x => x.key, x => x.o));
            }
            var placedPlan = plan.Where(x => x.Leader != null).ToList();
            if (placedPlan.Count == 0) throw Invalid("No bar of the " + targets.Count + " rebar object(s) without a mark lies inside view " + ViewKey(v) + "'s extent, so there is no point for a leader line. Give insertion_point_mm and leader_point_mm.");
            var planned = new JObject
            {
                ["drawing_id"] = Id(d), ["view_key"] = ViewKey(v),
                ["marks"] = new JArray(placedPlan.Select(x => new JObject { ["object_id"] = x.Row["object_id"], ["type"] = x.Row["type"], ["model_guid"] = x.Row["model_guid"], ["leader_point_mm"] = P2(x.Leader), ["insertion_point_mm"] = x.Ins == null ? JValue.CreateNull() : (JToken)P2(x.Ins) }))
            };
            if (auto) { planned["mark_side"] = side; planned["mark_gap_mm"] = gap; }
            if (p["attributes"] != null) planned["attributes"] = (string)p["attributes"];
            // the first object apply would mark, found again in the opened drawing (enumeration order differs between closed and open)
            string attrUnchecked = planned["attributes"] == null ? null : CheckMarkAttributes(dh, d, (string)planned["attributes"], (string)placedPlan[0].Row["type"], ad =>
            {
                var av = ViewByKey(ad, ViewKey(v));
                var t = Targets(m, av, guids, unmarkedParts, unmarkedRebar, new List<JObject>(), withEmpty);
                return t.Count == 0 ? null : ViewObjects(av).First(x => x.key == (string)t[0]["object_id"]).o;
            });
            var preview = Preview("Add " + placedPlan.Count + " mark(s) in view " + ViewKey(v) + " of drawing " + Id(d) + ".", planned);
            var warn = (JArray)preview["warnings"];
            if (attrUnchecked != null) warn.Add(attrUnchecked);
            var notPlaced = plan.Where(x => x.Leader == null).ToList();
            if (notPlaced.Count > 0) { warn.Add(notPlaced.Count + " rebar object(s) without a mark have no bar inside the view's extent and get no mark."); preview["not_placed"] = new JArray(notPlaced.Select(x => x.Row)); }
            if (onlyEmpty != null) { warn.Add(onlyEmpty + "."); preview["only_empty_marks"] = new JArray(hidden); }
            if (auto) warn.Add("Tekla gives a mark's size only after insert, so insertion_point_mm is null here: on apply the marks are inserted, then moved into a column on the " + side +
                " of the view's frame (everything the view draws: parts, dimensions, section symbols, marks), mark_gap_mm (paper mm) from it and from each other, top to bottom in the order of their leader points.");
            NoteOpen(preview, dh);
            if (!apply) return preview;

            // Rebar set objects have no id or position, and enumeration order differs between the closed and the open drawing, so the targets are
            // found again (same rule) in the opened drawing and matched to the plan by the model bars they show.
            string id = Id(d), key = ViewKey(v); var mism = new JArray(); int inserted = 0, unsized = 0; var overlaps = new List<string>(); var crossings = new List<string>(); string noOverlapCheck = null;
            var layout = Edit(dh, d, mism, ad =>
            {
                var av = ViewByKey(ad, key);
                var objs = ViewObjects(av).ToDictionary(x => x.key, x => x.o);
                var now = Targets(m, av, guids, unmarkedParts, unmarkedRebar, new List<JObject>(), withEmpty);
                var todo = new List<(TSD.DrawingObject o, Placed x)>();
                const string changed = "The objects without a mark changed since the preview ({0}). Nothing was changed; run the preview again.";
                if (!auto)
                {
                    if (now.Count != 1) throw Invalid(string.Format(changed, now.Count + " match now"));
                    todo.Add((objs[(string)now[0]["object_id"]], plan[0]));
                }
                else
                {
                    var bySig = plan.GroupBy(x => x.Sig).ToDictionary(g => g.Key, g => new Queue<Placed>(g));
                    foreach (var t in now)
                    {
                        var o = objs[(string)t["object_id"]];
                        if (!bySig.TryGetValue(Sig(RebarModel(m, (TSD.ReinforcementBase)o).ids), out var q) || q.Count == 0) throw Invalid(string.Format(changed, t["object_id"] + " is new"));
                        var x = q.Dequeue();
                        if (x.Leader != null) todo.Add((o, x));
                    }
                    if (bySig.Values.Any(q => q.Count > 0)) throw Invalid(string.Format(changed, "fewer objects without a mark now"));
                }
                double g = gap * av.Attributes.Scale, lo = 0, hi = 0;
                if (auto) (lo, hi) = ContentX(av, todo.Select(t => t.x.Leader));
                var made = new List<(TSD.Mark mk, Placed x)>();
                foreach (var (o, x) in todo)
                {
                    var mk = new TSD.Mark((TSD.ModelObject)o);
                    if (planned["attributes"] != null && !mk.Attributes.LoadAttributes((string)planned["attributes"])) throw Invalid("Mark attributes '" + planned["attributes"] + "' could not be loaded. Nothing was changed.");
                    // auto: a first position beside the content; the column below moves it once the size is known
                    if (x.Ins == null) x.Ins = new T3D.Point(Math.Round(side == "right" ? hi + g : lo - g, 1), x.Leader.Y, 0);
                    // Tekla may change the Point objects it is given, so the planned ones are never passed in
                    mk.Placing = new TSD.LeaderLinePlacing(new T3D.Point(x.Leader.X, x.Leader.Y, 0)); mk.InsertionPoint = new T3D.Point(x.Ins.X, x.Ins.Y, 0);
                    if (!mk.Insert()) throw new TeklaException("insert_failed", "Mark.Insert returned false for " + x.Row["object_id"] + ". The drawing was closed without saving (if it is open in Tekla, check it).");
                    inserted++; made.Add((mk, x));
                }
                if (!auto) return;
                // Tekla gives a mark's size only after insert + commit (Phase 21: a mark with a bending shape is about 53 x 30 paper mm; the box is centred on the insertion point)
                if (!ad.CommitChanges()) throw new TeklaException("commit_failed", "CommitChanges returned false after inserting the marks. The drawing was closed without saving (if it is open in Tekla, check it).");
                var sized = made.OrderByDescending(z => z.x.Leader.Y).ThenBy(z => z.x.Sig, StringComparer.Ordinal)
                    .Select(z => { z.mk.Select(); var b = z.mk.GetAxisAlignedBoundingBox(); return (z.mk, z.x, w: b?.Width ?? 0, h: b?.Height ?? 0); }).ToList();
                unsized = sized.Count(z => z.w <= 0 || z.h <= 0);
                var at = DrawingLayout.Column(sized.Select(z => (z.x.Leader.Y, z.w, z.h)).ToList(), side == "right", lo, hi, g);
                // leader from its start to the near edge of the mark box (the box is centred on the insertion point)
                crossings.AddRange(DrawingLayout.Crossings(sized.Select((z, i) => ("the mark at [" + R(at[i].x) + ", " + R(at[i].y) + "]",
                    z.x.Leader.X, z.x.Leader.Y, at[i].x + (side == "right" ? -z.w / 2 : z.w / 2), at[i].y)).ToList()));
                for (int i = 0; i < sized.Count; i++)
                {
                    var (mk, x, _, _) = sized[i];
                    x.Ins = new T3D.Point(Math.Round(at[i].x, 1), Math.Round(at[i].y, 1), 0);
                    mk.InsertionPoint = new T3D.Point(x.Ins.X, x.Ins.Y, 0);
                    if (!mk.Modify()) throw new TeklaException("modify_failed", "Moving the new mark of " + x.Row["object_id"] + " into the column failed. The drawing was closed without saving (if it is open in Tekla, check it).");
                }
                if (made.Count > 1 && !ad.CommitChanges()) noOverlapCheck = "The overlap check of the new marks did not run (CommitChanges returned false before it): check the marks.";
                else if (made.Count > 1)
                {
                    var boxes = new List<DrawingLayout.Frame>();
                    foreach (var (mk, x) in made)
                    {
                        mk.Select(); var b = mk.GetAxisAlignedBoundingBox();
                        if (b != null && b.Width > 0) boxes.Add(new DrawingLayout.Frame("at [" + R(x.Ins.X) + ", " + R(x.Ins.Y) + "]", b.LowerLeft.X, b.LowerLeft.Y, b.UpperRight.X, b.UpperRight.Y));
                    }
                    overlaps.AddRange(DrawingLayout.Overlaps(boxes, "marks"));
                }
            }, layout: auto);
            var v2 = ViewByKey(After(dh, id), key);
            var skip = new HashSet<string>(notPlaced.Select(x => x.Sig));
            var v2objs = ViewObjects(v2);
            var lookup = v2objs.ToDictionary(x => x.key, x => x.o);
            foreach (var t in Targets(m, v2, guids, unmarkedParts, unmarkedRebar, new List<JObject>(), withEmpty))
                if (!(auto && skip.Contains(Sig(RebarModel(m, (TSD.ReinforcementBase)lookup[(string)t["object_id"]]).ids)))) mism.Add(t["object_id"] + " has no mark after apply");
            var rows = new JArray();
            foreach (var x in placedPlan)
            {
                var at = v2objs.Where(y => y.o is TSD.Mark mk && TeklaWrite.Dist(mk.InsertionPoint, x.Ins) < 0.5).ToList();
                if (at.Count != 1) { mism.Add("expected 1 mark at " + P2(x.Ins).ToString(Newtonsoft.Json.Formatting.None) + ", found " + at.Count); continue; }
                rows.Add(ObjRow(m, at[0].o, at[0].key, "mark"));
                var got = (((TSD.Mark)at[0].o).Placing as TSD.LeaderLinePlacing)?.StartPoint;
                if (got == null || TeklaWrite.Dist(got, x.Leader) > 0.5) mism.Add("the mark at " + P2(x.Ins).ToString(Newtonsoft.Json.Formatting.None) + " was added, but its leader start read back " + (got == null ? "no leader line" : P2(got).ToString(Newtonsoft.Json.Formatting.None)));
            }
            if (inserted != placedPlan.Count) mism.Add("planned " + placedPlan.Count + " mark(s), inserted " + inserted);
            var result = Applied("Inserted " + inserted + " mark(s) in view " + key + (auto ? ", in a column on the " + side + " of the view's frame" : "") + "." +
                (overlaps.Count > 0 ? " " + overlaps.Count + " pair(s) of the new marks overlap (see warnings); move them with tekla_modify_drawing_objects." : "") +
                (crossings.Count > 0 ? " " + crossings.Count + " pair(s) of leader lines cross (see warnings)." : ""), new[] { id }, rows, mism);
            var warnings = new JArray(overlaps.Select(x => x + " Mark boxes are in view coordinates (mm at the view scale).").Concat(crossings));
            if (noOverlapCheck != null) warnings.Add(noOverlapCheck);
            if (unsized > 0) warnings.Add(unsized + " new mark(s) read no size from Tekla and were placed as if they had none: check them.");
            result["warnings"] = warnings;
            // the column can reach past the view's frame, onto other views or off the sheet
            return auto ? WithLayout(result, layout) : result;
        }

        public const int MaxMarks = 100;

        /// <summary>
        /// Loads the mark attributes as apply does, so a file Tekla cannot load is refused in the preview and not halfway through a batch (report D-13:
        /// three dimension steps were applied before the mark step failed). Tekla loads them only in an open drawing (closed: "Unsupported type!
        /// UNKNOWN"), so a closed drawing is opened without being shown and closed without saving. Returns a warning when there was nothing to try it on.
        /// </summary>
        private static string CheckMarkAttributes(TSD.DrawingHandler dh, TSD.Drawing d, string name, string type, Func<TSD.Drawing, TSD.DrawingObject> first)
        {
            bool? Load(TSD.Drawing ad) => first(ad) is TSD.ModelObject o ? new TSD.Mark(o).Attributes.LoadAttributes(name) : (bool?)null;
            bool? loaded; string still = null;
            if (Active(dh) is TSD.Drawing act) loaded = Load(act);
            else { var ad = OpenHidden(dh, d); try { loaded = Load(ad); } finally { still = CloseChecked(dh, false); } }
            if (still != null) throw new TeklaException("tekla_error", "The drawing was opened without being shown to check mark attributes '" + name + "'. " + still);
            if (loaded == false) throw Invalid("Mark attributes '" + name + "' could not be loaded for a " + type + " mark (Tekla's LoadAttributes returned false in the opened drawing), so apply would fail. Nothing was changed.");
            return loaded == null ? "Mark attributes '" + name + "' were not checked: the opened drawing showed no object to mark (it changed since it was read?)." : null;
        }

        private sealed class Placed { public JObject Row; public string Sig; public T3D.Point Leader, Ins; }

        /// <summary>
        /// Speed-up report item 2 (spike S21): the leader starts on the middle bar point inside the view's restriction box (model bars in display
        /// coordinates; Tekla's own rebar marks start 0 mm from such points). Leader is null when no bar point is inside the view. The mark
        /// position (Ins) is set on apply, when Tekla gives the mark sizes (DrawingLayout.Column).
        /// </summary>
        private static List<Placed> Place(TSM.Model m, TSD.View v, List<JObject> targets, Dictionary<string, TSD.DrawingObject> objs)
        {
            var box = v.RestrictionBox;
            var toView = T3D.MatrixFactory.ToCoordinateSystem(v.DisplayCoordinateSystem);
            return targets.Select(t =>
            {
                var ids = RebarModel(m, (TSD.ReinforcementBase)objs[(string)t["object_id"]]).ids;
                var pts = ids.SelectMany(i => BarPoints(m, toView, i)).Where(q => box.IsInside(q)).ToList();
                return new Placed { Row = t, Sig = Sig(ids), Leader = pts.Count == 0 ? null : new T3D.Point(Math.Round(pts[pts.Count / 2].X, 1), Math.Round(pts[pts.Count / 2].Y, 1), 0) };
            }).ToList();
        }

        /// <summary>
        /// X range (view mm) of everything the open view draws, from its frame (sheet mm): parts, dimension lines, section symbols, marks, texts.
        /// sheet = Origin + view / scale (Phase 21: the frame lies about 5 paper mm outside the content). Leader points if the frame reads empty.
        /// </summary>
        private static (double lo, double hi) ContentX(TSD.View v, IEnumerable<T3D.Point> leaders)
        {
            var f = v.GetAxisAlignedBoundingBox(); double s = v.Attributes.Scale;
            if (f != null && f.Width > 0) return ((f.LowerLeft.X - v.Origin.X) * s, (f.UpperRight.X - v.Origin.X) * s);
            var xs = leaders.Select(q => q.X).ToList();
            return (xs.Min(), xs.Max());
        }

        /// <summary>Bar points (hooks included, each segment in 10 steps) in the view's display coordinates.</summary>
        private static IEnumerable<T3D.Point> BarPoints(TSM.Model m, T3D.Matrix toView, global::Tekla.Structures.Identifier id)
        {
            if (!(m.SelectModelObject(id) is TSM.Reinforcement bar)) yield break;
            foreach (TSM.RebarGeometry g in bar.GetRebarGeometries(true))
            {
                var p = g.Shape.Points.Cast<T3D.Point>().ToList();
                for (int i = 0; i + 1 < p.Count; i++)
                    for (int j = 0; j < 10; j++)
                    {
                        double t = j / 10.0;
                        yield return toView.Transform(new T3D.Point(p[i].X + (p[i + 1].X - p[i].X) * t, p[i].Y + (p[i + 1].Y - p[i].Y) * t, p[i].Z + (p[i + 1].Z - p[i].Z) * t));
                    }
                if (p.Count > 0) yield return toView.Transform(p[p.Count - 1]);
            }
        }

        /// <summary>
        /// Model objects behind a rebar drawing object (spike S21: a rebar set object gives its bars through GetModelIdentifiers, with the drawing
        /// closed or open) and the object that owns them: the rebar set of generated bars, else the group or bar itself.
        /// </summary>
        private static (List<global::Tekla.Structures.Identifier> ids, TSM.ModelObject owner) RebarModel(TSM.Model m, TSD.ReinforcementBase r)
        {
            var ids = new List<global::Tekla.Structures.Identifier>();
            if (r is TSD.ReinforcementSetGroup sg) { try { ids = sg.GetModelIdentifiers() ?? ids; } catch (Exception ex) when (!(ex is OutOfMemoryException)) { } }
            else if (((TSD.ModelObject)r).ModelIdentifier.ID != 0) ids.Add(((TSD.ModelObject)r).ModelIdentifier);
            var first = ids.Count > 0 ? m.SelectModelObject(ids[0]) : null;
            return (ids, (first as TSM.SingleRebar)?.GetRebarSet() ?? first);
        }

        private static string Sig(List<global::Tekla.Structures.Identifier> ids) => string.Join(",", ids.Select(i => i.ID).OrderBy(i => i));

        /// <summary>Parts/rebar to mark: requested and without a visible mark. Objects whose marks are all empty go to hidden (left alone: no duplicate marks).</summary>
        private List<JObject> Targets(TSM.Model m, TSD.View v, HashSet<string> guids, bool unmarkedParts, bool unmarkedRebar, List<JObject> hidden, bool withEmpty = false)
        {
            var list = new List<JObject>();
            var objs = ViewObjects(v); var inView = MarksOf(objs);
            foreach (var (o, key) in objs)
            {
                string kind = ObjKind(o);
                if (kind != "part" && kind != "rebar") continue;
                if (!((kind == "part" && (unmarkedParts || guids.Contains(PartGuid(m, o)))) || (kind == "rebar" && unmarkedRebar))) continue;
                var row = ObjRow(m, o, key, kind, inView);
                // only objects without a mark: a requested part that already has one is skipped (no duplicate marks)
                if ((int)row["marks"] > 0) continue;
                if (row["empty_marks"] != null && !withEmpty) hidden.Add(row); else list.Add(row);
            }
            return list;
        }

        private static string PartGuid(TSM.Model m, TSD.DrawingObject o) =>
            o is TSD.ModelObject mo && mo.ModelIdentifier.ID != 0 ? m.SelectModelObject(mo.ModelIdentifier)?.Identifier.GUID.ToString() ?? "" : "";

        // ================= objects =================

        private static readonly string[] EditableKinds = { "mark", "mark_set", "dimension", "text" };

        private JObject ModifyObjects(JObject p, bool apply)
        {
            var dh = Handler();
            var d = Find(dh, (string)p["drawing_id"]);
            RefuseOtherOpen(dh, d);
            var set = p["set"] as JObject ?? throw Invalid("set is required (move_mm, distance_mm, text).");
            var bad = set.Properties().Select(x => x.Name).Where(n => n != "move_mm" && n != "distance_mm" && n != "text").ToList();
            if (bad.Count > 0 || !set.Properties().Any()) throw Invalid("set may contain move_mm (marks, texts), distance_mm (dimensions) and text (texts).");
            var objs = ObjectsByIds(Current(dh, d), p);
            var changes = new JArray();
            foreach (var (o, key, kind) in objs)
            {
                var c = new JObject { ["object_id"] = key, ["type"] = kind };
                if (set["move_mm"] != null)
                {
                    var mv = Pt2(set, "move_mm");
                    var at = o is TSD.Mark mk ? mk.InsertionPoint : o is TSD.Text tx ? tx.InsertionPoint : throw Invalid(key + ": move_mm applies to marks and texts.");
                    c["point_mm"] = new JObject { ["from"] = P2(at), ["to"] = P2(new T3D.Point(at.X + mv.X, at.Y + mv.Y, 0)) };
                }
                if (set["distance_mm"] != null) c["distance_mm"] = o is TSD.StraightDimensionSet ds ? new JObject { ["from"] = Math.Round(ds.Distance, 2), ["to"] = (double)set["distance_mm"] } : throw Invalid(key + ": distance_mm applies to dimension lines.");
                if (set["text"] != null) c["text"] = o is TSD.Text t ? new JObject { ["from"] = t.TextString, ["to"] = (string)set["text"] } : throw Invalid(key + ": text applies to texts.");
                changes.Add(c);
            }
            // the read-back finds a moved object by its new id, so that id must be free
            var beforeKeys = AllObjects(Current(dh, d)).Select(x => x.key).ToList();
            var taken = MoveConflict(beforeKeys, changes.OfType<JObject>().Where(c => c["point_mm"] != null).Select(MovedKey));
            if (taken != null) throw Invalid("The move ends at " + taken + ", which is already used by an object or by another move in this call, so the result could not be checked. Use another move_mm.");
            var preview = Preview("Modify " + objs.Count + " drawing object(s) in " + Id(d) + ".", new JObject { ["changes"] = changes });
            NoteOpen(preview, dh);
            if (!apply) return preview;

            string id = Id(d); var mism = new JArray();
            Edit(dh, d, mism, ed =>
            {
                var cur = ObjectsByIds(ed, p);
                for (int i = 0; i < cur.Count; i++)
                {
                    var (o, key, _) = cur[i]; var c = (JObject)changes[i];
                    if (c["point_mm"] != null) { var to = Pt2((JObject)c["point_mm"], "to"); if (o is TSD.Mark mk) mk.InsertionPoint = to; else ((TSD.Text)o).InsertionPoint = to; }
                    if (c["distance_mm"] != null) ((TSD.StraightDimensionSet)o).Distance = (double)c["distance_mm"]["to"];
                    if (c["text"] != null) ((TSD.Text)o).TextString = (string)c["text"]["to"];
                    if (!o.Modify()) mism.Add(key + ": Modify returned false");
                }
            });
            // read back by the new position-based id
            var d2 = After(dh, id); var rows = new JArray();
            var after = AllObjects(d2).ToList();
            var fresh = NewIndexes(beforeKeys, after.Select(x => x.key)).Select(i => after[i].key).ToList();
            var plannedMoves = new HashSet<string>(changes.OfType<JObject>().Where(c => c["point_mm"] != null).Select(MovedKey));
            foreach (var c in changes.OfType<JObject>())
            {
                string key = c["point_mm"] != null ? MovedKey(c) : (string)c["object_id"];
                var hit = after.Where(x => x.key == key).ToList();
                if (hit.Count != 1)
                {
                    string moved = c["point_mm"] != null ? MovedElsewhere(key, fresh, plannedMoves) : null;
                    mism.Add(key + " not found after apply" + (moved != null ? "; Tekla placed it at " + moved + " (its id now)" : ""));
                    if (moved != null) { var o2 = after.First(x => x.key == moved).o; rows.Add(ObjRow(null, o2, moved, ObjKind(o2))); }
                    continue;
                }
                var o = hit[0].o; rows.Add(ObjRow(null, o, key, ObjKind(o)));
                if (c["distance_mm"] != null && Math.Abs(((TSD.StraightDimensionSet)o).Distance - (double)c["distance_mm"]["to"]) > 0.5) mism.Add(key + " distance read back " + ((TSD.StraightDimensionSet)o).Distance);
                if (c["text"] != null && ((TSD.Text)o).TextString != (string)c["text"]["to"]) mism.Add(key + " text read back '" + ((TSD.Text)o).TextString + "'");
            }
            return Applied("Modified " + objs.Count + " drawing object(s).", new[] { id }, rows, mism);
        }

        /// <summary>Id of a mark or text after its planned move.</summary>
        internal static string MovedKey(JObject change)
        {
            string key = (string)change["object_id"]; var to = (JArray)change["point_mm"]["to"];
            return key.Substring(0, key.LastIndexOf('@') + 1) + R((double)to[0]) + "," + R((double)to[1]);
        }

        /// <summary>The one new id with the view and kind of a moved object that is not at its planned id (Tekla placed it elsewhere, report D-10), else null.
        /// Planned ids of all moves in the call are left out: another object that landed where planned is not this one.</summary>
        internal static string MovedElsewhere(string plannedKey, IEnumerable<string> newKeys, ICollection<string> plannedKeys)
        {
            string prefix = plannedKey.Substring(0, plannedKey.LastIndexOf('@') + 1);
            var hit = newKeys.Where(k => k != plannedKey && !plannedKeys.Contains(k) && k.StartsWith(prefix, StringComparison.Ordinal)).Distinct().ToList();
            return hit.Count == 1 ? hit[0] : null;
        }

        /// <summary>The first target id that already exists or is used twice, else null.</summary>
        internal static string MoveConflict(IEnumerable<string> existing, IEnumerable<string> targets)
        {
            var used = new HashSet<string>(existing);
            return targets.FirstOrDefault(t => !used.Add(t));
        }

        private JObject DeleteObjects(JObject p, bool apply)
        {
            var dh = Handler();
            var d = Find(dh, (string)p["drawing_id"]);
            RefuseOtherOpen(dh, d);
            var objs = ObjectsByIds(Current(dh, d), p);
            var preview = Preview("DELETE " + objs.Count + " drawing object(s) from " + Id(d) + ". This cannot be undone.", new JObject());
            preview["objects"] = new JArray(objs.Select(x => ObjRow(null, x.o, x.key, x.kind)));
            NoteOpen(preview, dh);
            if (!apply) return preview;
            string id = Id(d); var mism = new JArray();
            Edit(dh, d, mism, ed => { foreach (var (o, key, _) in ObjectsByIds(ed, p)) if (!o.Delete()) mism.Add(key + ": Delete returned false"); });
            var left = new HashSet<string>(AllObjects(After(dh, id)).Select(x => x.key));
            foreach (var (_, key, _) in objs) if (left.Contains(key)) mism.Add(key + " still exists after delete");
            return Applied("Deleted " + objs.Count + " drawing object(s).", new[] { id }, new JArray(), mism);
        }

        private JObject Arrange(JObject p, bool apply)
        {
            var dh = Handler();
            var d = Find(dh, (string)p["drawing_id"]);
            RefuseOtherOpen(dh, d);
            bool place = (bool?)p["place_views"] ?? true;
            string layout = (string)p["layout_attributes"];
            if (!place && layout == null) throw Invalid("give place_views=true and/or layout_attributes.");
            var planned = new JObject { ["drawing_id"] = Id(d), ["place_views"] = place, ["views_before"] = new JArray(Views(Current(dh, d)).Select(ViewRow)) };
            if (layout != null) planned["layout_attributes"] = layout;
            var preview = Preview((layout != null ? "Load layout attributes '" + layout + "'" + (place ? " and " : "") : "") + (place ? "place the views automatically" : "") + " in drawing " + Id(d) + ".", planned);
            if (place) ((JArray)preview["warnings"]).Add("Placing the views can also change view scales and can leave views off the sheet; both are reported after apply.");
            NoteOpen(preview, dh);
            if (!apply) return preview;
            string id = Id(d); var mism = new JArray(); var changes = new JArray();
            var lay = Edit(dh, d, mism, ed =>
            {
                if (layout != null) { if (!ed.Layout.LoadAttributes(layout)) mism.Add("Layout.LoadAttributes('" + layout + "') returned false (check the file name)"); if (!ed.Modify()) mism.Add("Drawing.Modify returned false"); }
                var start = Views(ed).Select(v => (v, key: ViewKey(v), scale: v.Attributes.Scale)).ToList();
                if (place && !ed.PlaceViews()) mism.Add("PlaceViews returned false");
                // view sizes are readable only while the drawing is open
                ed.CommitChanges();
                var sheet = ed.Layout.SheetSize;
                foreach (var v in Views(ed))
                {
                    v.Select();
                    var was = start.Where(b => b.v.IsSameDatabaseObject(v)).ToList();
                    if (was.Count != 1) mism.Add(ViewKey(v) + " could not be matched to a view before the change");
                    else
                    {
                        bool rescaled = Math.Abs(was[0].scale - v.Attributes.Scale) > 1e-6;
                        if (rescaled || was[0].key != ViewKey(v))
                            changes.Add(new JObject { ["view_key"] = new JObject { ["from"] = was[0].key, ["to"] = ViewKey(v) }, ["scale"] = new JObject { ["from"] = was[0].scale, ["to"] = v.Attributes.Scale } });
                        if (rescaled) mism.Add(ViewKey(v) + ": Tekla also changed the scale from 1:" + was[0].scale.ToString(Inv) + " to 1:" + v.Attributes.Scale.ToString(Inv));
                    }
                    double x = v.Origin.X + v.FrameOrigin.X, y = v.Origin.Y + v.FrameOrigin.Y;
                    if (x < -0.5 || y < -0.5 || x + v.Width > sheet.Width + 0.5 || y + v.Height > sheet.Height + 0.5)
                        mism.Add(ViewKey(v) + " is not completely on the sheet (" + R(sheet.Width) + " x " + R(sheet.Height) + " mm): frame " + R(x) + "," + R(y) + " to " + R(x + v.Width) + "," + R(y + v.Height));
                }
            }, layout: true);
            var d2 = After(dh, id);
            var r = Applied("Arranged drawing " + id + ".", new[] { id }, new JArray(Views(d2).Select(ViewRow)), mism);
            r["drawing"] = Row(d2, Active(dh));
            r["changed_views"] = changes;
            r["note"] = "Tekla does not move views with fixed_placing = true.";
            return WithLayout(r, lay);
        }

        // ================= helpers =================

        /// <summary>
        /// Run an edit in the opened drawing: opened without showing it, committed and closed with save; any exception closes it without saving.
        /// If the user has this drawing open, the edit is made there and it stays open (not saved).
        /// layout = true: returns the layout, read before the drawing is closed (a second open only for the layout left drawings open, report D-08).
        /// A drawing Tekla keeps open after the close is a mismatch (or part of the error), not "closed".
        /// </summary>
        private static JObject Edit(TSD.DrawingHandler dh, TSD.Drawing d, JArray mism, Action<TSD.Drawing> f, bool layout = false)
        {
            RefuseOtherOpen(dh, d);
            var act = Active(dh);
            if (act != null)
            {
                f(act);
                if (!act.CommitChanges()) throw new TeklaException("modify_failed", "Drawing.CommitChanges returned false; check the open drawing before you save it.");
                return layout ? Layout(dh, d) : null;
            }
            var ad = OpenHidden(dh, d);
            JObject l = null;
            try
            {
                f(ad);
                if (!ad.CommitChanges()) throw new TeklaException("modify_failed", "Drawing.CommitChanges returned false; the drawing was closed without saving.");
                if (layout) { l = Layout(dh, d); if (l["frames"] != null) l["sizes_from"] = "the drawing opened without being shown for this change, read after the change"; }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException) && !TeklaText.IsConnectionLost(ex))
            {
                string still = CloseChecked(dh, false);
                if (still == null) throw;
                throw new TeklaException(ex is TeklaException te ? te.Code : "tekla_error", (ex is TeklaException ? ex.Message : ex.GetBaseException().Message) + " " + still, ex);
            }
            if (CloseChecked(dh, true) is string left) { mism.Add(left); if (l != null && dh.IsAnyDrawingOpen()) l["left_open"] = true; }
            return l;
        }

        /// <summary>Opens d without showing it. Refuses when Tekla then has another drawing active (report D-09: view sizes of another drawing were read once).</summary>
        private static TSD.Drawing OpenHidden(TSD.DrawingHandler dh, TSD.Drawing d)
        {
            bool opened;
            try { opened = dh.SetActiveDrawing(d, false); }
            catch (TSD.CannotPerformOperationDrawingNotUpToDateException) { throw Invalid("The drawing is not up to date; update it first (tekla_update_drawings)."); }
            if (!opened) throw new TeklaException("tekla_error", "Tekla could not open the drawing.");
            var ad = dh.GetActiveDrawing();
            if (ad != null && Id(ad) == Id(d)) return ad;
            // not closed here: it may be a drawing the user opened
            throw new TeklaException("tekla_error", "Tekla made " + (ad == null ? "no drawing" : "drawing " + Id(ad)) + " active instead of " + Id(d) + ". Nothing was changed; check tekla_list_drawings and close an open drawing with tekla_close_drawing.");
        }

        /// <summary>Closes the active drawing. Null when no drawing is open afterwards (and a save was reported), else a message for the result (report D-08).</summary>
        private static string CloseChecked(TSD.DrawingHandler dh, bool save)
        {
            bool ret = dh.CloseActiveDrawing(save);
            if (!dh.IsAnyDrawingOpen())
                return ret || !save ? null : "Tekla closed the drawing, but CloseActiveDrawing(save) returned false, so the change may not be saved; check the drawing in Tekla.";
            return "Tekla still has drawing " + (Active(dh) is TSD.Drawing a ? Id(a) : "?") + " open after the tool closed it " + (save ? "with save" : "without saving") +
                   " (CloseActiveDrawing returned " + (ret ? "true" : "false") + "); check it and close it with tekla_close_drawing.";
        }

        /// <summary>The drawing to read back from: the open one if the user has it open, else the saved one.</summary>
        private static TSD.Drawing After(TSD.DrawingHandler dh, string id) => Current(dh, Find(dh, id));

        private static void RefuseOtherOpen(TSD.DrawingHandler dh, TSD.Drawing d)
        {
            var act = Active(dh);
            if (act != null && Id(act) != Id(d)) throw Invalid("Another drawing is open in Tekla (" + Id(act) + "). Close it first (tekla_close_drawing); the tool opens the drawing it needs itself.");
        }

        private static void NoteOpen(JObject preview, TSD.DrawingHandler dh) =>
            ((JArray)preview["warnings"]).Add(Active(dh) == null
                ? "Tekla needs the drawing open for this: it is opened without being shown and closed with save after apply."
                : "The drawing is open in Tekla: the change is made there and committed; save it yourself (tekla_close_drawing save=true).");

        private static TSD.Drawing Current(TSD.DrawingHandler dh, TSD.Drawing d) => Active(dh) is TSD.Drawing act && Id(act) == Id(d) ? act : d;

        private static IEnumerable<TSD.View> Views(TSD.Drawing d) => Each(d.GetSheet().GetAllViews()).OfType<TSD.View>();

        internal static string R(double v) => Math.Round(v, 1).ToString("0.#", Inv);
        /// <summary>Distinct points in a fixed order ("?" when there are none).</summary>
        internal static string PointsKey(IEnumerable<(double X, double Y)> points)
        {
            var p = points.Select(q => (X: Math.Round(q.X, 1), Y: Math.Round(q.Y, 1))).Distinct().OrderBy(q => q.X).ThenBy(q => q.Y).ToList();
            return p.Count == 0 ? "?" : string.Join(";", p.Select(q => R(q.X) + "," + R(q.Y)));
        }

        /// <summary>Indexes in "after" left over when each "before" key is paired with one equal key. "#n" ids cannot be used: they follow Tekla's changing order.</summary>
        internal static List<int> NewIndexes(IEnumerable<string> before, IEnumerable<string> after)
        {
            var left = before.ToList();
            return after.Select((k, i) => (k, i)).Where(x => !left.Remove(x.k)).Select(x => x.i).ToList();
        }

        private static string LineKey(TSD.StraightDimensionSet ds)
        {
            var up = Each(ds.GetObjects()).OfType<TSD.StraightDimension>().FirstOrDefault()?.UpDirection;
            return Where(ds) + "|" + R(ds.Distance) + "|" + (up == null ? "?" : Math.Round(up.X, 3).ToString(Inv) + "," + Math.Round(up.Y, 3).ToString(Inv));
        }

        internal static string ViewKey(TSD.View v) => v.ViewType.ToString().TrimStart('_') + "@" + R(v.Origin.X) + "," + R(v.Origin.Y);

        private static TSD.View ViewByKey(TSD.Drawing d, string key)
        {
            var all = Views(d).ToList();
            var hit = all.Where(v => ViewKey(v) == key).ToList();
            if (hit.Count == 0) throw Invalid("View '" + key + "' not found. Views: " + string.Join(", ", all.Select(ViewKey)));
            if (hit.Count > 1) throw Invalid("View key '" + key + "' matches " + hit.Count + " views; move one of them first.");
            return hit[0];
        }

        /// <summary>A view row. Width/height read 0 while the drawing is closed (spike S21) → null here; ApplyFrames fills them from Layout.</summary>
        private static JObject ViewRow(TSD.View v)
        {
            var r = new JObject
            {
                ["view_key"] = ViewKey(v), ["view_type"] = v.ViewType.ToString().TrimStart('_'), ["name"] = v.Name, ["scale"] = v.Attributes.Scale, ["fixed_placing"] = v.Attributes.FixedViewPlacing,
                ["origin_mm"] = P2(v.Origin), ["width_mm"] = v.Width > 0 ? (JToken)Math.Round(v.Width, 1) : null, ["height_mm"] = v.Height > 0 ? (JToken)Math.Round(v.Height, 1) : null,
                ["rebar_shown"] = RebarShown(v)
            };
            // report D-03: where the view looks (model) and, for sections, the depths read back
            try { r["look_direction_model"] = J3(Look(v)); } catch (Exception ex) when (!(ex is OutOfMemoryException)) { }
            if (v.ViewType == TSD.View.ViewTypes.SectionView && Depths(v) is JObject dep) r.Merge(dep);
            // the view's model extent in view coordinates (readable closed too): where sections and dimensions can go
            try { var x = v.RestrictionBox; r["extent_mm"] = new JObject { ["x"] = new JArray(Math.Round(x.MinPoint.X, 1), Math.Round(x.MaxPoint.X, 1)), ["y"] = new JArray(Math.Round(x.MinPoint.Y, 1), Math.Round(x.MaxPoint.Y, 1)) }; } catch { }
            return r;
        }

        /// <summary>Section depths from the restriction box (spike S23: z = [−depth_up, depth_down]; depth_up lies in the look direction, behind the cut).</summary>
        private static JObject Depths(TSD.View v)
        {
            try { var b = v.RestrictionBox; return new JObject { ["depth_up_mm"] = Math.Round(-b.MinPoint.Z, 1), ["depth_down_mm"] = Math.Round(b.MaxPoint.Z, 1) }; }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return null; }
        }

        /// <summary>Sheet frames from Layout into view rows (by view_key).</summary>
        private static void ApplyFrames(JArray rows, JObject layout)
        {
            if (rows == null || !(layout?["frames"] is JObject frames)) return;
            foreach (var r in rows.OfType<JObject>())
                if (r["view_key"] != null && frames[(string)r["view_key"]] is JArray f)
                {
                    r["width_mm"] = Math.Round((double)f[2] - (double)f[0], 1); r["height_mm"] = Math.Round((double)f[3] - (double)f[1], 1); r["frame_mm"] = f.DeepClone();
                }
        }

        // ================= item 5: view frames =================

        /// <summary>
        /// View frames on the sheet and layout warnings. Spike S21: Width/Height/bounding box read 0 while the drawing is closed, so a
        /// closed drawing is opened without being shown (about 0.2 s) and closed WITHOUT saving; the user's open drawing is read as it is.
        /// </summary>
        private static JObject Layout(TSD.DrawingHandler dh, TSD.Drawing d)
        {
            // a layout that cannot be read must not fail the read or write tool that asked for it
            try { return ReadLayout(dh, d); }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return new JObject { ["sizes_from"] = "unavailable: " + ex.GetBaseException().Message }; }
        }

        /// <summary>Read tools: only the first page (offset 0) opens a closed drawing to read the layout, so paging does not open it again and again.</summary>
        private static JObject PageLayout(TSD.DrawingHandler dh, TSD.Drawing d, int offset) =>
            offset == 0 ? Layout(dh, d) : new JObject { ["sizes_from"] = "not read on later pages (offset > 0): the first page (offset 0) has the view sizes and layout" };

        private static JObject ReadLayout(TSD.DrawingHandler dh, TSD.Drawing d)
        {
            var r = new JObject();
            var act = Active(dh);
            List<DrawingLayout.Frame> frames; TSD.Drawing src;
            if (act != null && Id(act) != Id(d)) { r["sizes_from"] = "unavailable: another drawing is open in Tekla (" + Id(act) + ")"; return r; }
            if (act != null) { src = act; frames = Frames(act); r["sizes_from"] = "the drawing open in Tekla"; }
            else
            {
                src = OpenHidden(dh, d);
                string still;
                try { frames = Frames(src); }
                finally { still = CloseChecked(dh, false); }
                r["sizes_from"] = still == null ? "drawing opened without being shown and closed without saving" : "drawing opened without being shown. " + still;
                if (still != null) r["left_open"] = true;
            }
            r["drawing_read"] = Id(src);
            var sheet = src.Layout.SheetSize;
            r["sheet_mm"] = new JArray(Math.Round(sheet.Width, 1), Math.Round(sheet.Height, 1));
            r["frames"] = new JObject(frames.Select(f => new JProperty(f.Key, new JArray(Math.Round(f.X0, 1), Math.Round(f.Y0, 1), Math.Round(f.X1, 1), Math.Round(f.Y1, 1)))));
            r["warnings"] = new JArray(DrawingLayout.Warnings(sheet.Width, sheet.Height, frames));
            r["note"] = "Frames are [x0, y0, x1, y1] on the sheet, mm. Tables of the drawing layout (e.g. a bending schedule) are not in the Open API, so a view that covers one is not detected.";
            return r;
        }

        private static List<DrawingLayout.Frame> Frames(TSD.Drawing d) => Views(d).Select(v => (v, b: v.GetAxisAlignedBoundingBox())).Where(x => x.b != null)
            .Select(x => new DrawingLayout.Frame(ViewKey(x.v), x.b.LowerLeft.X, x.b.LowerLeft.Y, x.b.UpperRight.X, x.b.UpperRight.Y)).ToList();

        /// <summary>Adds the layout Edit read (layout: true) to a write result; warnings are named in the summary.</summary>
        private static JObject WithLayout(JObject r, JObject l)
        {
            l = l ?? new JObject { ["sizes_from"] = "unavailable" };
            r["layout"] = l;
            ApplyFrames(r["objects"] as JArray, l);
            int n = (l["warnings"] as JArray)?.Count ?? 0;
            if (n > 0) r["summary"] = (string)r["summary"] + " Layout: " + n + " warning(s) (views off the sheet or overlapping), see layout.warnings.";
            return r;
        }

        internal static string ObjKind(TSD.DrawingObject o) =>
            o is TSD.Part ? "part" : o is TSD.ReinforcementBase ? "rebar" : o is TSD.Mark ? "mark" : o is TSD.MarkSet ? "mark_set" :
            o is TSD.StraightDimensionSet ? "dimension" : o is TSD.Text ? "text" : o is TSD.SectionMark ? "section_mark" : o is TSD.DetailMark ? "detail_mark" :
            o is TSD.LevelMark ? "level_mark" : o is TSD.WeldMark ? "weld_mark" : o is TSD.Bolt ? "bolt" : null;

        /// <summary>Objects of one view with position-based ids; duplicates get "#2", "#3".</summary>
        private static List<(TSD.DrawingObject o, string key)> ViewObjects(TSD.View v)
        {
            string vk = ViewKey(v);
            var list = new List<(TSD.DrawingObject, string)>(); var seen = new Dictionary<string, int>();
            foreach (var o in Each(v.GetAllObjects()))
            {
                string kind = ObjKind(o);
                if (kind == null) continue;   // GetView() throws "Unsupported type" while the drawing is closed, so no nesting check
                string key = vk + "/" + kind + "@" + Where(o);
                seen[key] = seen.TryGetValue(key, out int n) ? n + 1 : 1;
                list.Add((o, seen[key] == 1 ? key : key + "#" + seen[key]));
            }
            return list;
        }

        private static List<string> Symbols(TSD.Drawing d) => AllObjects(d).Where(x => x.o is TSD.SectionMark || x.o is TSD.DetailMark).Select(x => x.key).ToList();

        private static IEnumerable<(TSD.DrawingObject o, string key)> AllObjects(TSD.Drawing d) => Views(d).SelectMany(ViewObjects);

        private static string Where(TSD.DrawingObject o)
        {
            switch (o)
            {
                case TSD.ModelObject mo when mo.ModelIdentifier.ID != 0: return "id" + mo.ModelIdentifier.ID;
                case TSD.Mark mk when Each(mk.GetRelatedObjects()).OfType<TSD.ModelObject>().FirstOrDefault(x => x.ModelIdentifier.ID != 0) is TSD.ModelObject rel:
                    return "id" + rel.ModelIdentifier.ID + "@" + R(mk.InsertionPoint.X) + "," + R(mk.InsertionPoint.Y);
                case TSD.MarkBase mb: return R(mb.InsertionPoint.X) + "," + R(mb.InsertionPoint.Y);
                case TSD.Text t: return R(t.InsertionPoint.X) + "," + R(t.InsertionPoint.Y);
                case TSD.StraightDimensionSet ds:
                    // Tekla does not return the segments in a fixed order, so the id uses all points, sorted
                    return PointsKey(Each(ds.GetObjects()).OfType<TSD.StraightDimension>().SelectMany(x => new[] { x.StartPoint, x.EndPoint }).Select(x => (x.X, x.Y)));
                case TSD.SectionMark sm: return R(sm.LeftPoint.X) + "," + R(sm.LeftPoint.Y) + "-" + R(sm.RightPoint.X) + "," + R(sm.RightPoint.Y);
                case TSD.DetailMark dm: return R(dm.CenterPoint.X) + "," + R(dm.CenterPoint.Y);
                default: return "n";   // rebar sets have no model id and no position: numbered "#n" in enumeration order
            }
        }

        /// <summary>Marks of one view with EmptyMark. An object's related marks include those of other views, so they are matched against this list.</summary>
        private static List<(TSD.MarkBase m, bool empty)> MarksOf(List<(TSD.DrawingObject o, string key)> objs) => objs.Select(x => x.o).OfType<TSD.MarkBase>().Select(x => (x, EmptyMark(x))).ToList();

        /// <summary>
        /// A mark with no content and no position shows nothing (spike S21: the MOS-None marks of REBAR_sequence on bars of earlier steps, and Tekla's
        /// default rebar marks of a front view; marks with text had 15 content elements), so it does not count as a mark.
        /// </summary>
        private static bool EmptyMark(TSD.MarkBase mb)
        {
            if (!(mb is TSD.Mark mk) || HasPosition(mk)) return false;
            try { mk.Select(); } catch (Exception ex) when (!(ex is OutOfMemoryException)) { }
            return mk.Attributes.Content.Count == 0;
        }

        /// <summary>false for marks Tekla placed itself: insertion (0,0) and an empty bounding box.</summary>
        private static bool HasPosition(TSD.MarkBase mb)
        {
            if (Math.Abs(mb.InsertionPoint.X) > 0.05 || Math.Abs(mb.InsertionPoint.Y) > 0.05) return true;
            var b = mb.GetAxisAlignedBoundingBox();
            return b != null && (b.Width > 0.01 || b.Height > 0.01);
        }

        private static JObject ObjRow(TSM.Model m, TSD.DrawingObject o, string key, string kind, List<(TSD.MarkBase m, bool empty)> inView = null)
        {
            var r = new JObject { ["object_id"] = key, ["type"] = kind };
            switch (o)
            {
                case TSD.ModelObject mo:
                    r["model_id"] = mo.ModelIdentifier.ID == 0 ? null : (JToken)mo.ModelIdentifier.ID;
                    var mobj = m != null && mo.ModelIdentifier.ID != 0 ? m.SelectModelObject(mo.ModelIdentifier) : null;
                    r["model_guid"] = mobj?.Identifier.GUID.ToString();
                    if (mobj != null) { var b = TeklaQuery.Brief(mobj); r["name"] = b["name"]; r["profile"] = b["profile"]; r["part_pos"] = b["part_pos"]; }
                    if (o is TSD.ReinforcementBase rb && m != null)
                    {
                        var (ids, owner) = RebarModel(m, rb);
                        r["model_guid"] = owner?.Identifier.GUID.ToString(); r["model_objects"] = ids.Count;
                        if (owner != null) r["name"] = TeklaQuery.Brief(owner)["name"];
                    }
                    if (inView != null)
                    {
                        var mine = Each(mo.GetRelatedObjects()).OfType<TSD.MarkBase>().Select(x => inView.FirstOrDefault(y => y.m.IsSameDatabaseObject(x))).Where(y => y.m != null).ToList();
                        r["marks"] = mine.Count(y => !y.empty);
                        if (mine.Any(y => y.empty)) r["empty_marks"] = mine.Count(y => y.empty);
                    }
                    break;
                case TSD.Mark mk:
                    r["point_mm"] = P2(mk.InsertionPoint); r["position_known"] = HasPosition(mk); r["mark_text"] = MarkText(mk);
                    if (EmptyMark(mk)) r["empty"] = true;
                    if (mk.Placing is TSD.LeaderLinePlacing ll) r["leader_point_mm"] = P2(ll.StartPoint);
                    r["related_model_ids"] = new JArray(Each(mk.GetRelatedObjects()).OfType<TSD.ModelObject>().Select(x => x.ModelIdentifier.ID).Where(x => x != 0));
                    // report D-02, spike S23: a reinforcement mark relates to the drawing rebar object; its bars lead to the rebar set (as model_guid of rebar rows)
                    if (m != null) r["rebar_model_guids"] = new JArray(Each(mk.GetRelatedObjects()).OfType<TSD.ReinforcementBase>().Select(x => RebarModel(m, x).owner?.Identifier.GUID.ToString()).Where(x => x != null).Distinct());
                    break;
                case TSD.MarkBase mb: r["point_mm"] = P2(mb.InsertionPoint); break;
                case TSD.Text t: r["point_mm"] = P2(t.InsertionPoint); r["text"] = t.TextString; break;
                case TSD.StraightDimensionSet ds:
                    r["distance_mm"] = Math.Round(ds.Distance, 2);
                    r["segments_mm"] = new JArray(Each(ds.GetObjects()).OfType<TSD.StraightDimension>().Select(x => new JArray(P2(x.StartPoint), P2(x.EndPoint))));
                    break;
                case TSD.SectionMark sm: r["start_mm"] = P2(sm.LeftPoint); r["end_mm"] = P2(sm.RightPoint); break;
            }
            return r;
        }

        /// <summary>Report D-15: the "@ n" spacing in a mark text against the bars of the rebar objects the mark relates to (centre point per bar); null when they agree within 1 mm or cannot be compared.</summary>
        private static JObject MarkSpacing(TSM.Model m, TSD.Mark mk, string text)
        {
            var hit = System.Text.RegularExpressions.Regex.Match(text ?? "", @"@\s*(\d+(?:\.\d+)?)");
            if (!hit.Success) return null;
            double said = double.Parse(hit.Groups[1].Value, Inv);
            var centres = new List<double[]>(); var seen = new HashSet<int>();
            // review 2026-12-06: the same model bar can come through several related drawing objects (0.4.3: 17 centres for 9 bars), so each id counts once
            foreach (var rb in Each(mk.GetRelatedObjects()).OfType<TSD.ReinforcementBase>())
                foreach (var id in RebarModel(m, rb).ids)
                    if (seen.Add(id.ID) && m.SelectModelObject(id) is TSM.Reinforcement bar)
                        foreach (TSM.RebarGeometry g in bar.GetRebarGeometries(false))
                        {
                            var pts = g.Shape.Points.Cast<T3D.Point>().ToList();
                            if (pts.Count > 0) centres.Add(new[] { pts.Average(x => x.X), pts.Average(x => x.Y), pts.Average(x => x.Z) });
                        }
            var s = RebarMath.Spacings(centres);
            if (s.Count == 0 || s.All(x => Math.Abs(x - said) <= 1)) return null;
            return new JObject { ["mark_spacing_mm"] = said, ["actual_spacing_mm"] = new JObject { ["min"] = Math.Round(s.Min(), 1), ["max"] = Math.Round(s.Max(), 1) }, ["bars"] = centres.Count, ["bar_positions"] = s.Count + 1 };
        }

        private static string MarkText(TSD.Mark mk)
        {
            try { mk.Select(); } catch { }
            var parts = new List<string>();
            foreach (var e in mk.Attributes.Content)
                if (e is TSD.PropertyElement pe && !string.IsNullOrEmpty(pe.Value)) parts.Add(pe.Value);
                else if (e is TSD.TextElement te && !string.IsNullOrEmpty(te.Value)) parts.Add(te.Value);
            return string.Join(" ", parts);
        }

        private static List<(TSD.DrawingObject o, string key, string kind)> ObjectsByIds(TSD.Drawing d, JObject p)
        {
            var ids = (p["object_ids"] as JArray)?.Values<string>().Distinct().ToList() ?? new List<string>();
            if (ids.Count == 0 || ids.Count > MaxDrawingObjects) throw Invalid("object_ids must contain 1-" + MaxDrawingObjects + " ids from tekla_get_drawing_objects.");
            var all = AllObjects(d).ToList();
            var r = new List<(TSD.DrawingObject, string, string)>();
            foreach (var id in ids)
            {
                var hit = all.Where(x => x.key == id).ToList();
                if (hit.Count == 0) throw Invalid("Drawing object not found: " + id + " (ids change when an object or its view moves; read them again with tekla_get_drawing_objects).");
                string kind = ObjKind(hit[0].o);
                // "#n" follows the enumeration order, which changes between reads: such an id can point to another object (apply test 2026-11-29)
                if (id.Contains("#") || id.EndsWith("@?") || all.Any(x => x.key == id + "#2")) throw Invalid(id + " is ambiguous (several objects have the same position); it cannot be changed or deleted.");
                if (hit[0].o is TSD.MarkBase mb && !HasPosition(mb))
                    throw Invalid(id + ": Tekla returns no position for this mark, so it cannot be identified safely; it cannot be changed or deleted.");
                if (!EditableKinds.Contains(kind)) throw Invalid(id + ": only marks, dimension lines and texts can be changed or deleted here (" + kind + ").");
                r.Add((hit[0].o, id, kind));
            }
            return r;
        }

        private static IEnumerable<TSD.DrawingObject> Each(TSD.DrawingObjectEnumerator e) { while (e.MoveNext()) if (e.Current != null) yield return e.Current; }

        private static T3D.Point Pt2(JObject p, string field) => Pt2(p[field] as JArray, field);
        private static T3D.Point Pt3(JObject p, string field) => Pt3(p[field] as JArray, field);
        private static T3D.Point Pt3(JArray a, string field)
        {
            if (a == null || a.Count != 3 || a.Any(x => x.Type != JTokenType.Integer && x.Type != JTokenType.Float)) throw Invalid(field + " must be a model point [x, y, z] in mm.");
            return new T3D.Point((double)a[0], (double)a[1], (double)a[2]);
        }
        private static JArray P3(T3D.Point p) => new JArray(Math.Round(p.X, 1), Math.Round(p.Y, 1), Math.Round(p.Z, 1));
        private static T3D.Point Pt2(JArray a, string field)
        {
            if (a == null || a.Count < 2 || a.Count > 3 || a.Any(x => x.Type != JTokenType.Integer && x.Type != JTokenType.Float)) throw Invalid(field + " must be [x, y] in mm.");
            return new T3D.Point((double)a[0], (double)a[1], 0);
        }
        private static JArray P2(T3D.Point p) => new JArray(Math.Round(p.X, 1), Math.Round(p.Y, 1));
        private static double[] D3(T3D.Vector v) => new[] { v.X, v.Y, v.Z };
        private static JArray J3(double[] v) => new JArray(Math.Round(v[0], 3), Math.Round(v[1], 3), Math.Round(v[2], 3));
        private static double[] Dir3(JObject p, string field) { var q = Pt3(p, field); return RebarMath.Unit(new[] { q.X, q.Y, q.Z }) ?? throw Invalid(field + " must not be [0, 0, 0]."); }
        /// <summary>Look direction of a view in model coordinates: −Z of its view coordinate system (spike S23).</summary>
        private static double[] Look(TSD.View v) { var cs = v.ViewCoordinateSystem; var z = RebarMath.Unit(RebarMath.Cross(D3(cs.AxisX), D3(cs.AxisY))); return new[] { -z[0], -z[1], -z[2] }; }
        private static double Positive(double? v, string f) => v > 0 ? v.Value : throw Invalid(f + " must be a positive number.");
        private static double NonNegative(double? v, string f) => v >= 0 ? v.Value : throw Invalid(f + " is required (mm, 0 or more).");
        private static bool SameGuid(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }
}
