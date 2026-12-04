using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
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
            return new JObject
            {
                ["drawing"] = Row(d, Active(dh)), ["views"] = views, ["total"] = rows.Count, ["offset"] = offset,
                ["items"] = new JArray(rows.Skip(offset).Take(limit)),
                ["note"] = "object_id = view key + kind + position; it changes when the object or its view moves. Rebar set objects have no model link in the drawing API (model_guid null)."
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
            var result = new JArray(); int missing = 0, multi = 0, unknown = 0;
            foreach (var v in Views(src))
            {
                var unmarked = new JArray(); var doubled = new JArray(); var q = new JArray();
                int checkedObjs = 0;
                var objs = ViewObjects(v); var inView = MarksOf(objs);
                foreach (var (o, key) in objs)
                {
                    string kind = ObjKind(o);
                    if (kind == "mark")
                    {
                        string text = MarkText((TSD.Mark)o);
                        if (text.Contains("(?)")) q.Add(new JObject { ["object_id"] = key, ["mark_text"] = text });
                        continue;
                    }
                    if (!require.Contains(kind)) continue;
                    checkedObjs++;
                    var row = ObjRow(m, o, key, kind, inView); int marks = (int)row["marks"];
                    if (marks == 0) unmarked.Add(row); else if (marks > 1) doubled.Add(row);
                }
                missing += unmarked.Count; multi += doubled.Count; unknown += q.Count;
                result.Add(new JObject { ["view_key"] = ViewKey(v), ["checked_objects"] = checkedObjs, ["without_mark"] = unmarked, ["several_marks"] = doubled, ["marks_with_unknown_number"] = q });
            }
            var ids = dh.GetModelObjectIdentifiers(d);
            return new JObject
            {
                ["drawing"] = Row(d, Active(dh)), ["require"] = new JArray(require),
                ["counts"] = new JObject { ["without_mark"] = missing, ["several_marks"] = multi, ["marks_with_unknown_number"] = unknown, ["model_objects_in_drawing"] = ids.Count },
                ["views"] = result,
                ["note"] = "Mark text is read only when Tekla returns it (marks Tekla created itself often read empty), so marks_with_unknown_number may be incomplete."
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
            var kinds = new[] { "front", "top", "back", "bottom", "3d", "section", "detail" };
            if (!kinds.Contains(kind)) throw Invalid("kind must be one of " + string.Join(", ", kinds) + ".");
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
                    planned["start_mm"] = P2(Pt2(p, "start_mm")); planned["end_mm"] = P2(Pt2(p, "end_mm"));
                    planned["depth_up_mm"] = NonNegative((double?)p["depth_up_mm"], "depth_up_mm"); planned["depth_down_mm"] = NonNegative((double?)p["depth_down_mm"], "depth_down_mm");
                }
                else { planned["center_mm"] = P2(Pt2(p, "center_mm")); planned["boundary_mm"] = P2(Pt2(p, "boundary_mm")); planned["label_mm"] = P2(Pt2(p, "label_mm")); }
            }
            var preview = Preview("Create a " + kind + " view in drawing " + Id(d) + " at sheet [" + ins.X + ", " + ins.Y + "] mm.", planned);
            if (planned["view_attributes"] != null && ViewSettingsWarning(_session.RequireModel(), (string)planned["view_attributes"]) is string vw) ((JArray)preview["warnings"]).Add(vw);
            NoteOpen(preview, dh);
            if (!apply) return preview;

            string id = Id(d);
            var beforeKeys = new HashSet<string>(Views(d).Select(ViewKey));
            var mism = new JArray(); string newKey = null;
            Edit(dh, d, ad =>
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
            });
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
            }
            var r = Applied("Created a " + kind + " view" + (newKey != null ? " " + newKey : "") + ".", new[] { id }, new JArray(added.Select(ViewRow)), mism);
            r["view_key"] = newKey;
            r["not_read_back"] = new JArray("view filter and object level settings (only their effect: rebar_shown)", "section line and depths", "detail points");
            return r;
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
            if (set?["view_attributes"] != null && ViewSettingsWarning(_session.RequireModel(), (string)set["view_attributes"]) is string vw) ((JArray)preview["warnings"]).Add(vw);
            NoteOpen(preview, dh);
            if (!apply) return preview;

            string id = Id(d); var mism = new JArray();
            Edit(dh, d, ed =>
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
            });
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
            return result;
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
            var pts = (p["points_mm"] as JArray)?.Select((x, i) => Pt2(x as JArray, "points_mm[" + i + "]")).ToList() ?? throw Invalid("points_mm is required ([[x, y], ...] in view coordinates, mm).");
            if (pts.Count < 2 || pts.Count > 50) throw Invalid("points_mm must contain 2-50 points.");
            var dir = Pt2(p, "direction");
            if (Math.Abs(dir.X) + Math.Abs(dir.Y) < 1e-9) throw Invalid("direction must not be zero.");
            double dist = NonNegative((double?)p["distance_mm"], "distance_mm");
            var planned = new JObject { ["drawing_id"] = Id(d), ["view_key"] = ViewKey(v), ["points_mm"] = new JArray(pts.Select(P2)), ["direction"] = P2(dir), ["distance_mm"] = dist };
            if (p["attributes"] != null) planned["attributes"] = (string)p["attributes"];
            var preview = Preview("Add a dimension line with " + pts.Count + " points to view " + ViewKey(v) + ".", planned);
            NoteOpen(preview, dh);
            if (!apply) return preview;

            string id = Id(d); var mism = new JArray();
            var before = ViewObjects(v).Where(x => x.o is TSD.StraightDimensionSet).Select(x => LineKey((TSD.StraightDimensionSet)x.o)).ToList();
            Edit(dh, d, ed =>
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
            bool unmarkedParts = (bool?)p["unmarked_parts"] ?? false, unmarkedRebar = (bool?)p["unmarked_rebar"] ?? false;
            if (guids.Count == 0 && !unmarkedParts && !unmarkedRebar) throw Invalid("give part_guids, unmarked_parts=true and/or unmarked_rebar=true.");
            var shown = new HashSet<string>(ViewObjects(v).Where(x => x.o is TSD.Part).Select(x => ObjRow(m, x.o, x.key, "part")["model_guid"]?.ToString() ?? ""), StringComparer.OrdinalIgnoreCase);
            var notInView = guids.Where(g => !shown.Contains(g)).ToList();
            if (notInView.Count > 0) throw Invalid("Parts not shown in view " + ViewKey(v) + ": " + string.Join(", ", notInView.Take(10)));
            var ins = Pt2(p, "insertion_point_mm"); var leader = Pt2(p, "leader_point_mm");
            var targets = Targets(m, v, guids, unmarkedParts, unmarkedRebar);
            if (targets.Count == 0) throw Invalid("Nothing to mark in view " + ViewKey(v) + " (every requested object already has a mark).");
            // Mark.Insert puts every mark at the view origin, and rebar objects cannot be told apart, so only one object per call
            if (targets.Count > 1) throw Invalid(targets.Count + " objects match, but a mark needs its own position: select exactly one (part_guids with one part). Rebar can be marked only when the view has a single unmarked rebar object, because the API cannot tell them apart.");
            var planned = new JObject { ["drawing_id"] = Id(d), ["view_key"] = ViewKey(v), ["insertion_point_mm"] = P2(ins), ["leader_point_mm"] = P2(leader), ["targets"] = new JArray(targets) };
            if (p["attributes"] != null) planned["attributes"] = (string)p["attributes"];
            var preview = Preview("Add " + targets.Count + " mark(s) in view " + ViewKey(v) + " of drawing " + Id(d) + ".", planned);
            NoteOpen(preview, dh);
            if (!apply) return preview;

            // Rebar set objects have no id or position, and enumeration order differs between the closed and the open drawing,
            // so the targets are chosen again (same rule) in the opened drawing.
            string id = Id(d); var mism = new JArray(); int inserted = 0;
            Edit(dh, d, ad =>
            {
                var av = ViewByKey(ad, (string)planned["view_key"]);
                var objs = ViewObjects(av).ToDictionary(x => x.key, x => x.o);
                var now = Targets(m, av, guids, unmarkedParts, unmarkedRebar);
                if (now.Count != 1) throw Invalid("The objects without a mark changed since the preview (" + now.Count + " match now). Nothing was changed; run the preview again.");
                foreach (var t in now)
                {
                    var mk = new TSD.Mark((TSD.ModelObject)objs[(string)t["object_id"]]);
                    if (planned["attributes"] != null && !mk.Attributes.LoadAttributes((string)planned["attributes"])) throw Invalid("Mark attributes '" + planned["attributes"] + "' could not be loaded. Nothing was changed.");
                    mk.Placing = new TSD.LeaderLinePlacing(Pt2(p, "leader_point_mm")); mk.InsertionPoint = Pt2(p, "insertion_point_mm");
                    if (!mk.Insert()) throw new TeklaException("insert_failed", "Mark.Insert returned false for " + t["object_id"] + ". Nothing was changed.");
                    inserted++;
                }
            });
            var v2 = ViewByKey(After(dh, id), (string)planned["view_key"]);
            var still = Targets(m, v2, guids, unmarkedParts, unmarkedRebar);
            foreach (var t in still) mism.Add(t["object_id"] + " has no mark after apply");
            var placed = ViewObjects(v2).Where(x => x.o is TSD.Mark mk && TeklaWrite.Dist(mk.InsertionPoint, ins) < 0.5).ToList();
            if (placed.Count != 1) mism.Add("expected 1 mark at the requested insertion point, found " + placed.Count);
            else
            {
                var got = (((TSD.Mark)placed[0].o).Placing as TSD.LeaderLinePlacing)?.StartPoint;
                if (got == null || TeklaWrite.Dist(got, leader) > 0.5) mism.Add("the mark was added, but leader_point_mm read back " + (got == null ? "no leader line" : P2(got).ToString(Newtonsoft.Json.Formatting.None)));
            }
            if (inserted != targets.Count) mism.Add("planned " + targets.Count + " mark(s), inserted " + inserted);
            var rows = new JArray(placed.Select(x => ObjRow(m, x.o, x.key, "mark")));
            return Applied("Inserted " + inserted + " mark(s) in view " + planned["view_key"] + ".", new[] { id }, rows, mism);
        }

        private List<JObject> Targets(TSM.Model m, TSD.View v, HashSet<string> guids, bool unmarkedParts, bool unmarkedRebar)
        {
            var list = new List<JObject>();
            var objs = ViewObjects(v); var inView = MarksOf(objs);
            foreach (var (o, key) in objs)
            {
                string kind = ObjKind(o);
                if (kind != "part" && kind != "rebar") continue;
                var row = ObjRow(m, o, key, kind, inView);
                // only objects without a mark: a requested part that already has one is skipped (no duplicate marks)
                if ((int)row["marks"] > 0) continue;
                if ((kind == "part" && (unmarkedParts || guids.Contains((string)row["model_guid"] ?? ""))) || (kind == "rebar" && unmarkedRebar)) list.Add(row);
            }
            return list;
        }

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
            var taken = MoveConflict(AllObjects(Current(dh, d)).Select(x => x.key), changes.OfType<JObject>().Where(c => c["point_mm"] != null).Select(MovedKey));
            if (taken != null) throw Invalid("The move ends at " + taken + ", which is already used by an object or by another move in this call, so the result could not be checked. Use another move_mm.");
            var preview = Preview("Modify " + objs.Count + " drawing object(s) in " + Id(d) + ".", new JObject { ["changes"] = changes });
            NoteOpen(preview, dh);
            if (!apply) return preview;

            string id = Id(d); var mism = new JArray();
            Edit(dh, d, ed =>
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
            foreach (var c in changes.OfType<JObject>())
            {
                string key = c["point_mm"] != null ? MovedKey(c) : (string)c["object_id"];
                var hit = AllObjects(d2).Where(x => x.key == key).ToList();
                if (hit.Count != 1) { mism.Add(key + " not found after apply"); continue; }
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
            Edit(dh, d, ed => { foreach (var (o, key, _) in ObjectsByIds(ed, p)) if (!o.Delete()) mism.Add(key + ": Delete returned false"); });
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
            Edit(dh, d, ed =>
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
            });
            var d2 = After(dh, id);
            var r = Applied("Arranged drawing " + id + ".", new[] { id }, new JArray(Views(d2).Select(ViewRow)), mism);
            r["drawing"] = Row(d2, Active(dh));
            r["changed_views"] = changes;
            r["note"] = "Tekla does not move views with fixed_placing = true.";
            return r;
        }

        // ================= helpers =================

        /// <summary>
        /// Run an edit in the opened drawing: opened without showing it, committed and closed with save; any exception closes it without saving.
        /// If the user has this drawing open, the edit is made there and it stays open (not saved).
        /// </summary>
        private static void Edit(TSD.DrawingHandler dh, TSD.Drawing d, Action<TSD.Drawing> f)
        {
            RefuseOtherOpen(dh, d);
            var act = Active(dh);
            if (act != null)
            {
                f(act);
                if (!act.CommitChanges()) throw new TeklaException("modify_failed", "Drawing.CommitChanges returned false; check the open drawing before you save it.");
                return;
            }
            bool opened;
            try { opened = dh.SetActiveDrawing(d, false); }
            catch (TSD.CannotPerformOperationDrawingNotUpToDateException) { throw Invalid("The drawing is not up to date; update it first (tekla_update_drawings)."); }
            if (!opened) throw new TeklaException("tekla_error", "Tekla could not open the drawing.");
            bool ok = false;
            try
            {
                var ad = dh.GetActiveDrawing();
                f(ad);
                if (!ad.CommitChanges()) throw new TeklaException("modify_failed", "Drawing.CommitChanges returned false; the drawing was closed without saving.");
                ok = true;
            }
            finally
            {
                bool closed = dh.CloseActiveDrawing(ok);
                if (ok && !closed) throw new TeklaException("modify_failed", "Tekla did not close and save the drawing (CloseActiveDrawing returned false). Check it in Tekla.");
            }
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

        private static JObject ViewRow(TSD.View v) => new JObject
        {
            ["view_key"] = ViewKey(v), ["view_type"] = v.ViewType.ToString().TrimStart('_'), ["name"] = v.Name, ["scale"] = v.Attributes.Scale, ["fixed_placing"] = v.Attributes.FixedViewPlacing,
            ["origin_mm"] = P2(v.Origin), ["width_mm"] = Math.Round(v.Width, 1), ["height_mm"] = Math.Round(v.Height, 1),
            ["rebar_shown"] = RebarShown(v)
        };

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

        /// <summary>Marks of one view. An object's related marks include those of other views, so they are matched against this list.</summary>
        private static List<TSD.MarkBase> MarksOf(List<(TSD.DrawingObject o, string key)> objs) => objs.Select(x => x.o).OfType<TSD.MarkBase>().ToList();

        /// <summary>false for marks Tekla placed itself: insertion (0,0) and an empty bounding box.</summary>
        private static bool HasPosition(TSD.MarkBase mb)
        {
            if (Math.Abs(mb.InsertionPoint.X) > 0.05 || Math.Abs(mb.InsertionPoint.Y) > 0.05) return true;
            var b = mb.GetAxisAlignedBoundingBox();
            return b != null && (b.Width > 0.01 || b.Height > 0.01);
        }

        private static JObject ObjRow(TSM.Model m, TSD.DrawingObject o, string key, string kind, List<TSD.MarkBase> inView = null)
        {
            var r = new JObject { ["object_id"] = key, ["type"] = kind };
            switch (o)
            {
                case TSD.ModelObject mo:
                    r["model_id"] = mo.ModelIdentifier.ID == 0 ? null : (JToken)mo.ModelIdentifier.ID;
                    var mobj = m != null && mo.ModelIdentifier.ID != 0 ? m.SelectModelObject(mo.ModelIdentifier) : null;
                    r["model_guid"] = mobj?.Identifier.GUID.ToString();
                    if (mobj != null) { var b = TeklaQuery.Brief(mobj); r["name"] = b["name"]; r["profile"] = b["profile"]; r["part_pos"] = b["part_pos"]; }
                    if (inView != null) r["marks"] = Each(mo.GetRelatedObjects()).OfType<TSD.MarkBase>().Count(x => inView.Any(y => y.IsSameDatabaseObject(x)));
                    break;
                case TSD.Mark mk:
                    r["point_mm"] = P2(mk.InsertionPoint); r["position_known"] = HasPosition(mk); r["mark_text"] = MarkText(mk);
                    if (mk.Placing is TSD.LeaderLinePlacing ll) r["leader_point_mm"] = P2(ll.StartPoint);
                    r["related_model_ids"] = new JArray(Each(mk.GetRelatedObjects()).OfType<TSD.ModelObject>().Select(x => x.ModelIdentifier.ID).Where(x => x != 0));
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
        private static T3D.Point Pt2(JArray a, string field)
        {
            if (a == null || a.Count < 2 || a.Count > 3 || a.Any(x => x.Type != JTokenType.Integer && x.Type != JTokenType.Float)) throw Invalid(field + " must be [x, y] in mm.");
            return new T3D.Point((double)a[0], (double)a[1], 0);
        }
        private static JArray P2(T3D.Point p) => new JArray(Math.Round(p.X, 1), Math.Round(p.Y, 1));
        private static double Positive(double? v, string f) => v > 0 ? v.Value : throw Invalid(f + " must be a positive number.");
        private static double NonNegative(double? v, string f) => v >= 0 ? v.Value : throw Invalid(f + " is required (mm, 0 or more).");
        private static bool SameGuid(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }
}
