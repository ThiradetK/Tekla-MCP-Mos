using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using T3D = Tekla.Structures.Geometry3d;
using TSD = Tekla.Structures.Drawing;
using TSM = Tekla.Structures.Model;

namespace TeklaMcp.Tekla
{
    /// <summary>
    /// Phase 5: drawings and numbering. Drawings have no public GUID in the Open API, so they are referenced by
    /// drawing_id = "type|mark|creation time (yyyyMMddHHmmss)" and resolved by enumerating the drawing list.
    /// Write actions follow TeklaWrite: preview validates and describes; apply performs, commits and reads back.
    /// </summary>
    internal sealed partial class TeklaDrawing
    {
        public const int MaxDrawings = 200;
        private readonly TeklaSession _session;
        public TeklaDrawing(TeklaSession session) { _session = session; }

        // ================= read =================

        /// <summary>args: types[], mark, name (wildcards), up_to_date, issued, offset, limit</summary>
        public JObject List(JObject a)
        {
            var dh = Handler();
            var active = Active(dh);
            var types = a["types"]?.Values<string>().ToList();
            int offset = (int?)a["offset"] ?? 0, limit = (int?)a["limit"] ?? 50;
            var rows = new List<JObject>();
            foreach (var d in All(dh))
            {
                var row = Row(d, active);
                if (types != null && types.Count > 0 && !types.Contains((string)row["type"])) continue;
                if (a["mark"] != null && !Wildcard.IsMatch((string)row["mark"], (string)a["mark"])) continue;
                if (a["name"] != null && !Wildcard.IsMatch((string)row["name"], (string)a["name"])) continue;
                if (a["up_to_date"] != null && (bool)row["up_to_date"] != (bool)a["up_to_date"]) continue;
                if (a["issued"] != null && (bool)row["issued"] != (bool)a["issued"]) continue;
                rows.Add(row);
            }
            return new JObject
            {
                ["total"] = rows.Count, ["offset"] = offset, ["any_drawing_open"] = active != null,
                ["items"] = new JArray(rows.Skip(offset).Take(limit))
            };
        }

        /// <summary>args: drawing_id, offset, limit (model objects page)</summary>
        public JObject Get(JObject a)
        {
            var m = _session.RequireModel();
            var dh = Handler();
            var d = Find(dh, (string)a["drawing_id"]);
            int offset = (int?)a["offset"] ?? 0, limit = (int?)a["limit"] ?? 50;
            var row = Row(d, Active(dh));
            var ids = dh.GetModelObjectIdentifiers(d);
            row["model_object_count"] = ids.Count;
            row["model_objects"] = new JArray(ids.Skip(offset).Take(limit).Select(id => m.SelectModelObject(id)).Where(o => o != null).Select(TeklaQuery.Brief));
            row["offset"] = offset;
            try
            {
                var views = new JArray(Views(Current(dh, d)).Select(ViewRow));
                var layout = PageLayout(dh, d, offset);
                ApplyFrames(views, layout);
                row["views"] = views; row["layout"] = layout;
            }
            catch (Exception ex) { row["views_error"] = ex.GetBaseException().Message; }
            return row;
        }

        /// <summary>args: drawing_id, show (default true). Opens the drawing in Tekla (nothing is saved). show=false opens it without showing it:
        /// a drawing session for the drawing write tools, which work in the open drawing and leave it open (report P-02).</summary>
        public JObject Open(JObject a)
        {
            var dh = Handler();
            var d = Find(dh, (string)a["drawing_id"]);
            bool show = (bool?)a["show"] ?? true, ok;
            if (!show && Active(dh) is TSD.Drawing act && Id(act) != Id(d)) throw Invalid("Another drawing is open in Tekla (" + Id(act) + "). Close it first (tekla_close_drawing).");
            try { ok = dh.SetActiveDrawing(d, show); }
            catch (TSD.CannotPerformOperationDrawingNotUpToDateException) { throw Invalid("The drawing is not up to date; update it first (tekla_update_drawings)."); }
            if (!ok) throw new TeklaException("tekla_error", "Tekla could not open the drawing.");
            var row = Row(d, Active(dh));
            row["shown"] = show;
            if (!show) row["session"] = "Open without being shown. The drawing write tools now work in it and leave it open; end with tekla_close_drawing save=true (save=false drops the changes).";
            return row;
        }

        // ================= write =================

        /// <summary>Worker "write" op for drawing_* and numbering actions. args: action, mode, params</summary>
        public JObject Write(JObject a)
        {
            string action = (string)a["action"];
            bool apply = (string)a["mode"] == "apply";
            var p = a["params"] as JObject ?? new JObject();
            var m = _session.RequireModel();
            switch (action)
            {
                case "numbering": return Numbering(m, p, apply);
                case "drawing_create": return Create(m, p, apply);
                case "drawing_update": return Update(p, apply);
                case "drawing_issue": return Issue(p, apply);
                case "drawing_modify": return ModifyDrawings(p, apply);
                case "drawing_delete": return DeleteDrawings(p, apply);
                case "drawing_close": return Close(p, apply);
                case "drawing_add_text": return AddText(p, apply);
                case "drawing_view_create": return CreateView(p, apply);
                case "drawing_view_modify": return ModifyViews(p, apply);
                case "drawing_dimensions_add": return AddDimensions(p, apply);
                case "drawing_marks_add": return AddMarks(m, p, apply);
                case "drawing_objects_modify": return ModifyObjects(p, apply);
                case "drawing_objects_delete": return DeleteObjects(p, apply);
                case "drawing_arrange": return Arrange(p, apply);
                case "drawing_template_deploy": return DeployTemplate(m, p, apply);
                case "drawing_sequence_create": return SequenceDrawing(m, p, apply);
                default: throw new TeklaException("unknown_action", "Unknown drawing action: " + action);
            }
        }

        private JObject Create(TSM.Model m, JObject p, bool apply)
        {
            string kind = (string)p["kind"];
            string attributes = string.IsNullOrWhiteSpace((string)p["attributes"]) ? "standard" : ((string)p["attributes"]).Trim();
            var planned = new JObject { ["kind"] = kind, ["attributes"] = attributes };
            var udas = Udas(p["uda"] as JArray);
            if (udas.Count > 0) planned["uda"] = p["uda"].DeepClone();
            var parts = new List<TSM.Part>();
            if (kind == "ga")
            {
                string name = (string)p["name"];
                if (string.IsNullOrWhiteSpace(name)) throw Invalid("name is required for a GA drawing.");
                planned["name"] = name;
            }
            else if (kind == "assembly" || kind == "single_part" || kind == "cast_unit")
            {
                // one drawing per part (Phase 14: several per call); part_guid kept for single calls
                var guids = (p["part_guids"] as JArray)?.Values<string>().Distinct().ToList() ?? new List<string>();
                if (p["part_guid"] != null) guids.Insert(0, (string)p["part_guid"]);
                if (guids.Count == 0 || guids.Count > MaxDrawings) throw Invalid("part_guid or part_guids (1-" + MaxDrawings + ") is required for " + kind + " drawings.");
                var (found, missing) = TeklaQuery.Fetch(m, new JArray(guids.Distinct()));
                if (missing.Count > 0) throw Invalid("Parts not found: " + string.Join(", ", missing.Take(10)));
                var notParts = found.Where(x => !(x is TSM.Part)).Select(Guid).ToList();
                if (notParts.Count > 0) throw Invalid("Not parts: " + string.Join(", ", notParts.Take(10)));
                parts = found.Cast<TSM.Part>().ToList();
                var unnumbered = parts.Where(x => !TSM.Operations.Operation.IsNumberingUpToDate(x)).Select(Guid).ToList();
                if (unnumbered.Count > 0) throw Invalid("Numbering is not up to date for " + string.Join(", ", unnumbered.Take(10)) + " (marks show \"(?)\"). Run tekla_run_numbering first.");
                planned["parts"] = new JArray(parts.Select(TeklaQuery.Brief));
            }
            else throw Invalid("kind must be ga, assembly, single_part or cast_unit.");

            int count = kind == "ga" ? 1 : parts.Count;
            string what = count + " " + kind + " drawing(s) (" + attributes + ")" + (kind == "ga" ? " '" + planned["name"] + "'" : "");
            // T5: drawings of the same kind and mark that already exist (Tekla refuses some of these without a reason)
            var dhP = Handler();
            var existing = parts.ToDictionary(x => Guid(x), x => Existing(dhP, kind, x));
            if (existing.Values.Any(l => l.Count > 0))
                planned["existing_drawings"] = new JObject(existing.Where(kv => kv.Value.Count > 0).Select(kv => new JProperty(kv.Key, new JArray(kv.Value.Select(x => Row(x, null))))));
            var preview = Preview("Create " + what + ".", planned);
            foreach (var kv in existing.Where(kv => kv.Value.Count > 0)) ((JArray)preview["warnings"]).Add(kv.Key + ": " + ExistingNote(kv.Value));
            if (count > 1 && (bool?)p["open"] == true) ((JArray)preview["warnings"]).Add("open applies to a single drawing only; it is ignored.");
            if (!apply) return preview;

            var dh = Handler();
            var before = new HashSet<string>(All(dh).Select(Id));
            var mism = new JArray();
            var inserted = new List<(TSD.Drawing d, string guid)>();
            if (kind == "ga") inserted.Add((new TSD.GADrawing((string)planned["name"], attributes), null));
            else foreach (var part in parts)
            {
                var asm = part.GetAssembly();
                inserted.Add((kind == "assembly" ? new TSD.AssemblyDrawing(asm.Identifier, attributes)
                           : kind == "single_part" ? (TSD.Drawing)new TSD.SinglePartDrawing(part.Identifier, attributes)
                           : new TSD.CastUnitDrawing(asm.Identifier, attributes), Guid(part)));
            }
            int ok = 0;
            foreach (var (d, pg) in inserted)
            {
                if (!d.Insert())
                {
                    var ex = pg != null && existing.TryGetValue(pg, out var l) ? l : new List<TSD.Drawing>();
                    mism.Add("Tekla refused to create the drawing" + (pg != null ? " of " + pg : "") + " without giving a reason. " +
                             (ex.Count > 0 ? "Possible cause (a guess): " + ExistingNote(ex) : "Check the attributes file name '" + attributes + "'."));
                    continue;
                }
                ok++;
                if (udas.Count > 0) { foreach (var u in udas) SetDrawingUda(d, u.name, u.type, u.value); if (!d.Modify()) mism.Add("Drawing.Modify (UDA) returned false"); d.CommitChanges(); }
            }
            if (ok == 0) throw new TeklaException("insert_failed", string.Join(" ", mism.Values<string>()));
            var created = All(dh).Where(x => !before.Contains(Id(x))).ToList();
            if (created.Count != ok) mism.Add("expected " + ok + " new drawing(s) in the drawing list, found " + created.Count);
            foreach (var c in created)
            {
                if (Kind(c) != kind) mism.Add(Id(c) + " type is " + Kind(c));
                foreach (var u in udas) { string got = DrawingUda(c, u.name); if (!string.Equals(got, u.value, StringComparison.Ordinal) && !(double.TryParse(got, NumberStyles.Float, CultureInfo.InvariantCulture, out var g) && double.TryParse(u.value, NumberStyles.Float, CultureInfo.InvariantCulture, out var w) && Math.Abs(g - w) < 1e-6)) mism.Add(Id(c) + " uda " + u.name + " read back '" + got + "'"); }
            }
            if ((bool?)p["open"] == true && created.Count == 1) dh.SetActiveDrawing(created[0], true);
            var active = Active(dh);
            return Applied("Created " + created.Count + " " + kind + " drawing(s).", created.Select(Id), new JArray(created.Select(x => { var r = Row(x, active); if (udas.Count > 0) r["uda"] = new JObject(udas.Select(u => new JProperty(u.name, DrawingUda(x, u.name)))); return r; })), mism);
        }

        /// <summary>
        /// Drawings of this kind whose mark is the part's position. The drawing mark has "prefix.serial" ("[A.1 - 1]") while
        /// ASSEMBLY_POS reads "A1" (apply test 2026-12-03), so both forms are compared. Read on the part.
        /// </summary>
        private static List<TSD.Drawing> Existing(TSD.DrawingHandler dh, string kind, TSM.Part part)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // a single-part drawing of a steel beam was marked "[A.3]" (the assembly position), so single parts also compare the assembly position
            foreach (var k in kind == "single_part" ? new[] { "PART", "ASSEMBLY" } : new[] { "ASSEMBLY" })
            {
                string pos = "", prefix = ""; int serial = 0;
                if (part.GetReportProperty(k + "_POS", ref pos) && !string.IsNullOrWhiteSpace(pos)) names.Add(pos.Trim());
                if (part.GetReportProperty(k + "_PREFIX", ref prefix) && part.GetReportProperty(k + "_SERIAL_NUMBER", ref serial) && serial > 0) names.Add((prefix ?? "").Trim() + "." + serial);
            }
            if (names.Count == 0) return new List<TSD.Drawing>();
            return All(dh).Where(d => Kind(d) == kind && names.Contains(MarkPosition(d.Mark))).ToList();
        }

        /// <summary>"[PF.13 - 1]" -> "PF.13" (position without the sheet number).</summary>
        internal static string MarkPosition(string mark)
        {
            string s = (mark ?? "").Trim().TrimStart('[').TrimEnd(']').Trim();
            int i = s.LastIndexOf(" - ", StringComparison.Ordinal);
            return (i >= 0 ? s.Substring(0, i) : s).Trim();
        }

        internal static string ExistingNote(IEnumerable<TSD.Drawing> list) => ExistingNote(list.Select(d => (Id(d), d.UpToDateStatus.ToString())));

        internal static string ExistingNote(IEnumerable<(string id, string status)> list)
        {
            var l = list.ToList();
            bool cloned = l.Any(x => x.status.StartsWith("DrawingWasCloned", StringComparison.Ordinal));
            return "a drawing of the same kind and mark already exists (" + string.Join(", ", l.Select(x => x.id + " " + x.status)) + ")" +
                   (cloned ? "; it was cloned" : "") + ". In tests (2026-12-03) Tekla refused a second cast unit, assembly and single-part drawing of the same object while the first one existed; it gives no reason, so this is not certain.";
        }

        private static List<(string name, string type, string value)> Udas(JArray list)
        {
            var r = new List<(string, string, string)>();
            if (list == null) return r;
            foreach (var u in list.OfType<JObject>())
            {
                string name = (string)u["name"], value = (string)u["value"], type = (string)u["type"] ?? "string";
                if (string.IsNullOrWhiteSpace(name) || value == null) throw Invalid("uda items need name and value.");
                if (type != "string" && type != "double" && type != "integer") throw Invalid("uda type must be string, double or integer.");
                if (type == "double" && !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) throw Invalid("uda " + name + ": '" + value + "' is not a number.");
                if (type == "integer" && !int.TryParse(value, out _)) throw Invalid("uda " + name + ": '" + value + "' is not an integer.");
                r.Add((name, type, value));
            }
            return r;
        }

        private static void SetDrawingUda(TSD.Drawing d, string name, string type, string value)
        {
            bool ok = type == "double" ? d.SetUserProperty(name, double.Parse(value, CultureInfo.InvariantCulture))
                    : type == "integer" ? d.SetUserProperty(name, int.Parse(value)) : d.SetUserProperty(name, value);
            if (!ok) throw new TeklaException("modify_failed", "SetUserProperty failed for drawing UDA '" + name + "'.");
        }

        private static string DrawingUda(TSD.Drawing d, string name)
        {
            string s = null; if (d.GetUserProperty(name, ref s) && !string.IsNullOrEmpty(s)) return s;
            double x = 0; if (d.GetUserProperty(name, ref x) && x != 0) return x.ToString("R", CultureInfo.InvariantCulture);
            int i = 0; if (d.GetUserProperty(name, ref i) && i != 0) return i.ToString();
            return "";
        }

        private JObject Update(JObject p, bool apply)
        {
            var dh = Handler();
            var (list, active) = Targets(dh, p);
            RefuseActive(list, active, "update");
            var preview = Preview("Update " + list.Count + " drawing(s).", new JObject());
            preview["objects"] = new JArray(list.Select(d => Row(d, active)));
            if (!apply) return preview;
            var mism = new JArray();
            var ids = list.Select(Id).ToList();
            var failed = new HashSet<string>();
            foreach (var d in list)
            {
                try { if (!dh.UpdateDrawing(d)) { failed.Add(Id(d)); mism.Add(Id(d) + ": UpdateDrawing returned false"); } }
                catch (TSD.CannotPerformOperationNumberingNotUpToDate) { failed.Add(Id(d)); mism.Add(Id(d) + ": numbering is not up to date (run tekla_run_numbering)"); }
            }
            var after = ReadBack(dh, ids, mism);
            foreach (var r in after.Where(r => !(bool)r["up_to_date"])) mism.Add(r["drawing_id"] + " is still " + r["up_to_date_status"]);
            // One drawing can add several mismatch lines, so count drawings, not lines (code review 2026-11-28).
            int updated = after.Count(r => (bool)r["up_to_date"] && !failed.Contains((string)r["drawing_id"]));
            return Applied("Updated " + updated + " of " + list.Count + " drawing(s).", ids, new JArray(after), mism);
        }

        private JObject Issue(JObject p, bool apply)
        {
            var dh = Handler();
            var (list, active) = Targets(dh, p);
            bool issue = (bool?)p["issue"] ?? true;
            var preview = Preview((issue ? "Issue " : "Unissue ") + list.Count + " drawing(s).", new JObject { ["issue"] = issue });
            preview["objects"] = new JArray(list.Select(d => Row(d, active)));
            if (!apply) return preview;
            var mism = new JArray();
            var ids = list.Select(Id).ToList();
            foreach (var d in list)
                if (!(issue ? dh.IssueDrawing(d) : dh.UnissueDrawing(d))) mism.Add(Id(d) + ": " + (issue ? "IssueDrawing" : "UnissueDrawing") + " returned false");
            var after = ReadBack(dh, ids, mism);
            foreach (var r in after.Where(r => (bool)r["issued"] != issue)) mism.Add(r["drawing_id"] + " issued=" + r["issued"]);
            return Applied((issue ? "Issued " : "Unissued ") + list.Count + " drawing(s).", ids, new JArray(after), mism);
        }

        private static readonly string[] Editable = { "name", "title1", "title2", "title3" };

        private JObject ModifyDrawings(JObject p, bool apply)
        {
            var dh = Handler();
            var (list, active) = Targets(dh, p);
            var set = p["set"] as JObject ?? throw Invalid("set is required.");
            var bad = set.Properties().Select(x => x.Name).Where(n => !Editable.Contains(n) && n != "uda").ToList();
            if (bad.Count > 0 || set.Count == 0) throw Invalid("set may contain only " + string.Join(", ", Editable) + ", uda" + (bad.Count > 0 ? " (got " + string.Join(", ", bad) + ")" : "") + ".");
            var udas = Udas(set["uda"] as JArray);
            var fields = set.Properties().Where(x => x.Name != "uda").ToList();
            var changes = new JArray(list.Select(d =>
            {
                var c = new JObject { ["drawing_id"] = Id(d) };
                foreach (var f in fields) c[f.Name] = new JObject { ["from"] = Get(d, f.Name), ["to"] = (string)f.Value };
                foreach (var u in udas) c["uda." + u.name] = new JObject { ["from"] = DrawingUda(d, u.name), ["to"] = u.value };
                return c;
            }));
            var preview = Preview("Modify " + list.Count + " drawing(s): " + string.Join(", ", set.Properties().Select(x => x.Name)) + ".", new JObject { ["changes"] = changes });
            if (!apply) return preview;
            var mism = new JArray();
            var ids = list.Select(Id).ToList();
            foreach (var d in list)
            {
                foreach (var f in fields) Set(d, f.Name, (string)f.Value);
                foreach (var u in udas) SetDrawingUda(d, u.name, u.type, u.value);
                if (!d.Modify()) mism.Add(Id(d) + ": Modify returned false");
                d.CommitChanges();
            }
            // Name/titles are not part of drawing_id, so read back by id.
            var after = ReadBack(dh, ids, mism);
            var all = All(dh).ToList();
            foreach (var r in after)
            {
                foreach (var f in fields)
                    if (!string.Equals(((string)r[f.Name] ?? "").Trim(), ((string)f.Value ?? "").Trim(), StringComparison.Ordinal)) mism.Add(r["drawing_id"] + " " + f.Name + " read back '" + r[f.Name] + "'");
                var dd = all.First(x => Id(x) == (string)r["drawing_id"]);
                foreach (var u in udas)
                {
                    string got = DrawingUda(dd, u.name); r["uda." + u.name] = got;
                    bool same = got == u.value || (double.TryParse(got, NumberStyles.Float, CultureInfo.InvariantCulture, out var g) && double.TryParse(u.value, NumberStyles.Float, CultureInfo.InvariantCulture, out var w) && Math.Abs(g - w) < 1e-6);
                    if (!same) mism.Add(r["drawing_id"] + " uda " + u.name + " read back '" + got + "'");
                }
            }
            return Applied("Modified " + list.Count + " drawing(s).", ids, new JArray(after), mism);
        }

        private JObject DeleteDrawings(JObject p, bool apply)
        {
            var dh = Handler();
            var (list, active) = Targets(dh, p);
            RefuseActive(list, active, "delete");
            var preview = Preview("DELETE " + list.Count + " drawing(s). This cannot be undone.", new JObject());
            preview["objects"] = new JArray(list.Select(d => Row(d, active)));
            if (!apply) return preview;
            var ids = list.Select(Id).ToList();
            var mism = new JArray();
            foreach (var d in list) if (!d.Delete()) mism.Add(Id(d) + ": Delete returned false");
            var left = new HashSet<string>(All(dh).Select(Id));
            foreach (var id in ids.Where(left.Contains)) mism.Add(id + " still exists after delete");
            return Applied("Deleted " + ids.Count(i => !left.Contains(i)) + " of " + ids.Count + " drawing(s).", ids, new JArray(), mism);
        }

        private JObject Close(JObject p, bool apply)
        {
            var dh = Handler();
            var active = Active(dh) ?? throw Invalid("No drawing is open.");
            bool save = (bool?)p["save"] ?? true;
            var preview = Preview("Close the open drawing " + Id(active) + (save ? " and save it." : " WITHOUT saving (unsaved changes are lost)."), new JObject { ["save"] = save, ["drawing"] = Row(active, active) });
            // The gate refuses a destructive preview without "objects".
            // shortcut: the token covers the arguments, not the drawing; pass the drawing_id if users switch drawings between preview and apply.
            preview["objects"] = new JArray(Row(active, active));
            if (!apply) return preview;
            string id = Id(active);
            var mism = new JArray();
            if (!dh.CloseActiveDrawing(save)) mism.Add("CloseActiveDrawing returned false");
            if (dh.IsAnyDrawingOpen()) mism.Add("a drawing is still open after close");
            return Applied("Closed drawing " + id + (save ? " (saved)." : " (not saved)."), new[] { id }, new JArray(), mism);
        }

        private JObject AddText(JObject p, bool apply)
        {
            var dh = Handler();
            var active = Active(dh) ?? throw Invalid("No drawing is open. Open it first with tekla_open_drawing.");
            string id = (string)p["drawing_id"];
            if (!string.Equals(Id(active), id, StringComparison.Ordinal)) throw Invalid("Drawing " + id + " is not the open drawing (" + Id(active) + "). Open it first with tekla_open_drawing.");
            string text = (string)p["text"];
            if (string.IsNullOrEmpty(text)) throw Invalid("text is required.");
            var pt = p["point_mm"] as JArray;
            if (pt == null || pt.Count != 2) throw Invalid("point_mm must be [x, y] in sheet mm (origin at the lower-left corner of the sheet).");
            var planned = new JObject { ["drawing_id"] = id, ["text"] = text, ["point_mm"] = pt.DeepClone() };
            if (!apply) return Preview("Add text \"" + text + "\" to the open drawing at [" + pt[0] + ", " + pt[1] + "] mm.", planned);
            var t = new TSD.Text(active.GetSheet(), new T3D.Point((double)pt[0], (double)pt[1], 0), text);
            var mism = new JArray();
            if (!t.Insert()) mism.Add("Text.Insert returned false");
            active.CommitChanges();
            if (!t.Select() || t.TextString != text) mism.Add("text read back '" + t.TextString + "'");
            var r = Applied("Added text to drawing " + id + ". Close the drawing with save=true (tekla_close_drawing) to keep it.", new[] { id }, new JArray(), mism);
            return r;
        }

        // ================= numbering =================

        private JObject Numbering(TSM.Model m, JObject p, bool apply)
        {
            string scope = (string)p["scope"] ?? "modified";
            if (scope != "modified" && scope != "full") throw Invalid("scope must be modified or full.");
            var parts = TeklaQuery.Filtered(m, new JObject()).Select(x => x.obj).OfType<TSM.Part>().ToList();
            int notUpToDate = parts.Count(x => !TSM.Operations.Operation.IsNumberingUpToDate(x));
            string macroDir = WritableMacroDir();
            var planned = new JObject
            {
                ["scope"] = scope, ["parts"] = parts.Count, ["parts_not_up_to_date"] = notUpToDate,
                ["numbering_up_to_date_all"] = TSM.Operations.Operation.IsNumberingUpToDateAll(),
                ["macro_folder"] = macroDir
            };
            var preview = Preview((scope == "full" ? "Run FULL numbering (all parts are renumbered; existing marks may change)" : "Number modified objects (" + notUpToDate + " part(s) not up to date)") +
                                  " with Tekla's numbering settings.", planned);
            if (scope == "full") ((JArray)preview["warnings"]).Add("Full numbering can change marks of every part and assembly, and drawings may need updating. Save the model first (tekla_save_model).");
            if (!apply) return preview;

            // No Open API runs numbering (D10): run Tekla's own commands through a temporary macro.
            // Commands taken from Tekla's shipped macros: CleanUpNumberingBeforeCreatingDrawings.cs ("") and Diagnose and Repair Model.cs ("full").
            string file = "TeklaMcp_Numbering.cs";   // fixed name: Tekla caches compiled macros by file name
            string path = Path.Combine(macroDir, file);
            string body = scope == "full"
                ? "akit.Callback(\"acmd_partnumbers_all\", \"full\", \"main_frame\"); akit.PushButton(\"warning_ok\", \"full_numbering_ok\");"
                : "akit.Callback(\"acmd_partnumbers_all\", \"\", \"main_frame\");";
            File.WriteAllText(path, "namespace Tekla.Technology.Akit.UserScript { public class Script { public static void Run(Tekla.Technology.Akit.IScript akit) { " + body + " } } }");
            var mism = new JArray();
            // Proof that Tekla ran numbering: it rewrites <model>\logs\numberingresults.log (checked 2026-11-26; IsMacroRunning() is
            // false right after RunMacro, and IsNumberingUpToDateAll() is already true when nothing needs numbering).
            string log = Path.Combine(m.GetInfo().ModelPath, "logs", "numberingresults.log");
            DateTime started = DateTime.Now.AddSeconds(-1);
            bool ran = false;
            try
            {
                if (!TSM.Operations.Operation.RunMacro(file)) throw new TeklaException("tekla_error", "Tekla could not start the numbering macro.");
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (sw.Elapsed < TimeSpan.FromSeconds(45))
                {
                    ran = File.Exists(log) && File.GetLastWriteTime(log) >= started && FinishedLog(log);
                    if (ran && !TSM.Operations.Operation.IsMacroRunning()) break;
                    Thread.Sleep(250);
                }
            }
            finally { try { File.Delete(path); } catch { } }
            int after = parts.Count(x => !TSM.Operations.Operation.IsNumberingUpToDate(x));
            bool all = TSM.Operations.Operation.IsNumberingUpToDateAll();
            if (!ran) mism.Add("Tekla's numbering log (" + log + ") was not written within 45 s: numbering may not have run (a Tekla dialog may be waiting)");
            if (!all) mism.Add("numbering is not up to date after the run");
            if (after > 0) mism.Add(after + " part(s) still not up to date");
            var summary = ran ? File.ReadAllLines(log).Where(l => l.StartsWith("Numbering ") || l.Contains("Numbering:")).Select(l => l.Replace("NUMBERING_HISTORY ", "").Trim()).ToList() : new List<string>();
            var r = Applied("Numbering (" + scope + ") " + (ran ? "ran" : "NOT CONFIRMED") + ": " + (notUpToDate - after) + " previously unnumbered part(s) now numbered; up to date: " + (all ? "yes" : "no") +
                            (summary.Count > 0 ? "; Tekla log: " + string.Join("; ", summary) : "") + ".", new string[0], new JArray(), mism);
            r["numbering_up_to_date_all"] = all; r["parts_not_up_to_date"] = after; r["tekla_numbering_log"] = new JArray(summary);
            return r;
        }

        // Tekla writes the results log in steps; the run is complete when the last-step line is present.
        private static bool FinishedLog(string log)
        {
            try
            {
                using (var fs = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs))
                {
                    string text = sr.ReadToEnd();
                    return text.Contains("Assembly numbering done") || text.Contains("Part numbering done");
                }
            }
            catch (IOException) { return false; }
        }

        internal static string WritableMacroDir()
        {
            string dirs = "";
            global::Tekla.Structures.TeklaStructuresSettings.GetAdvancedOption("XS_MACRO_DIRECTORY", ref dirs);
            foreach (var d in (dirs ?? "").Split(';').Select(s => s.Trim()).Where(s => s.Length > 0))
            {
                string modeling = Path.Combine(d, "modeling");
                try
                {
                    if (!Directory.Exists(modeling)) continue;
                    string t = Path.Combine(modeling, "_teklamcp_write_test.tmp");
                    File.WriteAllText(t, ""); File.Delete(t);
                    return modeling;
                }
                catch { }
            }
            throw new TeklaException("tekla_error", "No writable 'modeling' folder in XS_MACRO_DIRECTORY (" + dirs + "); numbering needs one for a temporary macro.");
        }

        // ================= helpers =================

        private TSD.DrawingHandler Handler()
        {
            _session.RequireModel();
            var dh = new TSD.DrawingHandler();
            if (!dh.GetConnectionStatus()) throw new TeklaException("not_connected", "The Tekla drawing API is not available.");
            return dh;
        }

        private static IEnumerable<TSD.Drawing> All(TSD.DrawingHandler dh)
        {
            var en = dh.GetDrawings();
            while (en.MoveNext()) if (en.Current != null) yield return en.Current;
        }

        private static TSD.Drawing Active(TSD.DrawingHandler dh) => dh.IsAnyDrawingOpen() ? dh.GetActiveDrawing() : null;

        internal static string Kind(TSD.Drawing d) =>
            d is TSD.GADrawing ? "ga" : d is TSD.AssemblyDrawing ? "assembly" : d is TSD.SinglePartDrawing ? "single_part" :
            d is TSD.CastUnitDrawing ? "cast_unit" : d is TSD.MultiDrawing ? "multi" : d.GetType().Name;

        internal static string Id(string kind, string mark, DateTime created) => kind + "|" + (mark ?? "") + "|" + created.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        private static string Id(TSD.Drawing d) => Id(Kind(d), d.Mark, d.CreationDate);

        private static TSD.Drawing Find(TSD.DrawingHandler dh, string id)
        {
            if (string.IsNullOrWhiteSpace(id)) throw Invalid("drawing_id is required (from tekla_list_drawings).");
            return All(dh).FirstOrDefault(d => Id(d) == id) ?? throw Invalid("Drawing not found: " + id + ". Use tekla_list_drawings.");
        }

        private static (List<TSD.Drawing> list, TSD.Drawing active) Targets(TSD.DrawingHandler dh, JObject p)
        {
            var ids = (p["drawing_ids"] as JArray)?.Values<string>().Distinct().ToList() ?? new List<string>();
            if (ids.Count == 0 || ids.Count > MaxDrawings) throw Invalid("drawing_ids must contain 1-" + MaxDrawings + " items.");
            var all = All(dh).ToList();
            var missing = ids.Where(i => !all.Any(d => Id(d) == i)).ToList();
            if (missing.Count > 0) throw Invalid("Drawings not found: " + string.Join(", ", missing.Take(20)) + ". Use tekla_list_drawings.");
            return (all.Where(d => ids.Contains(Id(d))).ToList(), Active(dh));
        }

        private static void RefuseActive(List<TSD.Drawing> list, TSD.Drawing active, string verb)
        {
            if (active != null && list.Any(d => Id(d) == Id(active)))
                throw Invalid("Cannot " + verb + " the drawing that is open in Tekla (" + Id(active) + "). Close it first (tekla_close_drawing).");
        }

        private static List<JObject> ReadBack(TSD.DrawingHandler dh, List<string> ids, JArray mism)
        {
            var active = Active(dh);
            var all = All(dh).ToList();
            var rows = new List<JObject>();
            foreach (var id in ids)
            {
                var d = all.FirstOrDefault(x => Id(x) == id);
                if (d == null) mism.Add(id + " not found after apply"); else rows.Add(Row(d, active));
            }
            return rows;
        }

        private static string Get(TSD.Drawing d, string f) => f == "name" ? d.Name : f == "title1" ? d.Title1 : f == "title2" ? d.Title2 : d.Title3;
        private static void Set(TSD.Drawing d, string f, string v)
        {
            switch (f) { case "name": d.Name = v; break; case "title1": d.Title1 = v; break; case "title2": d.Title2 = v; break; default: d.Title3 = v; break; }
        }

        internal static JObject Row(TSD.Drawing d, TSD.Drawing active)
        {
            var r = new JObject
            {
                ["drawing_id"] = Id(d), ["type"] = Kind(d), ["mark"] = d.Mark, ["name"] = d.Name,
                ["title1"] = d.Title1, ["title2"] = d.Title2, ["title3"] = d.Title3,
                ["up_to_date_status"] = d.UpToDateStatus.ToString(),
                ["up_to_date"] = d.UpToDateStatus == TSD.DrawingUpToDateStatus.DrawingIsUpToDate,
                ["issued"] = d.IsIssued, ["issued_but_modified"] = d.IsIssuedButModified, ["ready_for_issue"] = d.IsReadyForIssue,
                ["locked"] = d.IsLocked, ["frozen"] = d.IsFrozen,
                ["is_open"] = active != null && Id(active) == Id(d),
                ["created"] = d.CreationDate.ToString("s"), ["modified"] = d.ModificationDate.ToString("s")
            };
            if (d.IsIssued) r["issued_date"] = d.IssuingDate.ToString("s");
            try { var s = d.Layout.SheetSize; r["sheet_size_mm"] = new JArray(Math.Round(s.Width, 1), Math.Round(s.Height, 1)); } catch { }
            return r;
        }

        private static string Guid(TSM.ModelObject o) => o.Identifier.GUID.ToString();
        private static TeklaException Invalid(string msg) => new TeklaException("invalid_arguments", msg);

        private static JObject Preview(string summary, JObject planned)
        {
            var r = new JObject { ["summary"] = summary, ["applied"] = false, ["warnings"] = new JArray() };
            foreach (var x in planned.Properties()) r[x.Name] = x.Value;
            return r;
        }

        private static JObject Applied(string summary, IEnumerable<string> affected, JArray objects, JArray mism) => new JObject
        {
            ["summary"] = summary + (mism.Count > 0 ? " READ-BACK MISMATCH: " + mism.Count + " issue(s)." : " Read-back matches the request."),
            ["applied"] = true, ["affected"] = new JArray(affected), ["objects"] = objects,
            ["verification"] = new JObject { ["ok"] = mism.Count == 0, ["mismatches"] = mism }
        };
    }
}



