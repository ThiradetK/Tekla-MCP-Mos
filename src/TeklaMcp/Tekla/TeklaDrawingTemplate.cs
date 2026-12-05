using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using T3D = Tekla.Structures.Geometry3d;
using TSD = Tekla.Structures.Drawing;
using TSM = Tekla.Structures.Model;

namespace TeklaMcp.Tekla
{
    /// <summary>
    /// Phase 17: drawing templates (T2), full view settings (T3) and rebar sequence drawings (T4).
    /// Spike S17 (Probe24): View.Create*View(..., new ViewAttributes(name)) does NOT apply the view filter and object level
    /// settings of the .vi file; LoadAttributes(name) + Modify on the existing view does, and it survives save + reopen.
    /// </summary>
    internal sealed partial class TeklaDrawing
    {
        // ================= T2: deploy =================

        private JObject DeployTemplate(TSM.Model m, JObject p, bool apply)
        {
            string root = DrawingTemplate.Root, dir;
            try { dir = DrawingTemplate.Folder(root, (string)p["template"]); }
            catch (ArgumentException ex) { throw Invalid(ex.Message); }
            string modelDir = m.GetInfo().ModelPath;
            var plan = DrawingTemplate.Plan(dir, modelDir);
            JArray Rows(IEnumerable<DrawingTemplate.Item> items) => new JArray(items.Select(i => new JObject { ["file"] = i.Path, ["action"] = i.Action, ["bytes"] = i.Bytes }));
            int copy = plan.Count(i => i.Action == "copy"), same = plan.Count(i => i.Action == "skip_same"), diff = plan.Count(i => i.Action == "skip_different");
            var preview = Preview("Deploy drawing template '" + Path.GetFileName(dir) + "' into " + modelDir + ": copy " + copy + " file(s), skip " + same + " identical and " + diff +
                                  " different existing file(s) (existing files are never overwritten).",
                                  new JObject { ["template"] = Path.GetFileName(dir), ["model_folder"] = modelDir, ["files"] = Rows(plan) });
            var warn = (JArray)preview["warnings"];
            if (diff > 0) warn.Add("The model has its own version of " + diff + " file(s) (" + string.Join(", ", plan.Where(i => i.Action == "skip_different").Select(i => i.Path).Take(10)) +
                                   "); they are kept, so drawings that use those names use the model's settings.");
            if (copy > 0) warn.Add(ReloadNote);
            if (!apply) return preview;

            var problems = DrawingTemplate.Copy(dir, modelDir, plan);
            var after = DrawingTemplate.Plan(dir, modelDir);
            var mism = new JArray(problems);
            foreach (var i in plan.Where(x => x.Action == "copy"))
                if (after.FirstOrDefault(a => a.Path == i.Path)?.Action != "skip_same") mism.Add(i.Path + " is not in the model with the template content after apply");
            var r = Applied("Copied " + (copy - problems.Count) + " of " + copy + " file(s) of template '" + Path.GetFileName(dir) + "'; skipped " + (same + diff) + " existing file(s).",
                            new string[0], Rows(after), mism);
            r["copied"] = new JArray(plan.Where(i => i.Action == "copy").Select(i => i.Path));
            r["skipped_different"] = new JArray(plan.Where(i => i.Action == "skip_different").Select(i => i.Path));
            r["reopen_required"] = copy - problems.Count > 0;
            if (copy - problems.Count > 0) { r["reload"] = ReloadNote; r["summary"] = (string)r["summary"] + " Reopen the model before making drawings with these settings."; }
            return r;
        }

        private const string ReloadNote = "Reopen the model (save it, close and open it again) before making drawings with these settings: Tekla does not use all settings files copied into a model that is open " +
                                          "(2026-12-04: a sequence drawing made right after a deploy showed every bar red; after a reopen the same files gave blue + red).";

        // ================= T3: full view settings =================

        /// <summary>Loads a view settings file into an existing view (filter and object level settings included) and modifies it.</summary>
        private static void LoadViewSettings(TSD.View v, string name)
        {
            if (!v.Attributes.LoadAttributes(name)) throw new TeklaException("modify_failed", "Tekla could not load view settings '" + name + "'.");
            if (!v.Modify()) throw new TeklaException("modify_failed", "View.Modify returned false after loading view settings '" + name + "'.");
        }

        /// <summary>Warning when a view settings file is not in the model's attributes folder (Tekla may still find it in project/firm/system folders).</summary>
        /// <param name="boxed">the settings go into a section or model view (report D-04: size_mode 1 replaces their depth)</param>
        private static string ViewSettingsWarning(TSM.Model m, string name, bool boxed = false)
        {
            string file = Path.Combine(m.GetInfo().ModelPath, "attributes", name + ".vi");
            if (!File.Exists(file)) return "View settings '" + name + ".vi' is not in the model's attributes folder; Tekla uses it only if it is in a project, firm or system folder.";
            return boxed && ViewMath.SizeMode(File.ReadAllText(file, System.Text.Encoding.GetEncoding(28591))) == 1
                ? "View settings '" + name + "' have size_mode 1 (view size from the parts): Tekla then sizes the view to the whole part, so the requested depth is lost and the API cannot set it back " +
                  "(Rebar-from-MCP 2026-12-05: step_6 gave depth 500.5 / 300.5 instead of 100 / 100; a copy with size_mode 0 kept 100 / 100). Use settings with size_mode 0 (e.g. MOS_marks)."
                : null;
        }

        /// <summary>Rebar drawing objects of a view and their line colours: the only read-back of a view filter and object level settings.</summary>
        internal static JObject RebarShown(TSD.View v)
        {
            var colours = new Dictionary<string, int>(); int n = 0;
            foreach (var r in Each(v.GetModelObjects()).OfType<TSD.ReinforcementBase>()) { n++; Count(colours, Colour(r)); }
            return new JObject { ["objects"] = n, ["colours"] = Sorted(colours) };
        }

        private static string Colour(TSD.ReinforcementBase r)
        {
            try { return r.Attributes.VisibleLines.TrueColor.DrawingColorEnum.ToString(); }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return "unreadable: " + ex.GetBaseException().Message; }
        }

        private static void Count(Dictionary<string, int> d, string k) => d[k] = d.TryGetValue(k, out int n) ? n + 1 : 1;
        private static JObject Sorted(Dictionary<string, int> d) => new JObject(d.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => new JProperty(x.Key, x.Value)));

        /// <summary>Line colours of a view's rebar objects by the REBAR_SEQ_NO of their model rebar (0 = not set or no model link).</summary>
        private static SortedDictionary<int, Dictionary<string, int>> RebarBySeq(TSM.Model m, TSD.View v)
        {
            var r = new SortedDictionary<int, Dictionary<string, int>>();
            foreach (var o in Each(v.GetModelObjects()).OfType<TSD.ReinforcementBase>())
            {
                int seq = 0; RebarModel(m, o).owner?.GetUserProperty("REBAR_SEQ_NO", ref seq);
                if (!r.TryGetValue(seq, out var c)) r[seq] = c = new Dictionary<string, int>();
                Count(c, Colour(o));
            }
            return r;
        }

        /// <summary>
        /// Problems of a step view: rebar of later steps shown, or a colour shared by the current step and earlier steps (the template gives them
        /// different colours; 2026-12-04 a deploy into the open model gave every bar the same colour until the model was reopened). No colour is fixed here.
        /// </summary>
        internal static List<string> StepProblems(string view, int step, IDictionary<int, Dictionary<string, int>> bySeq)
        {
            var p = new List<string>();
            int later = bySeq.Where(kv => kv.Key > step).Sum(kv => kv.Value.Values.Sum());
            if (later > 0) p.Add("view " + view + " shows " + later + " rebar object(s) of later steps (view filter not applied?)");
            var cur = bySeq.TryGetValue(step, out var c) ? c.Keys : Enumerable.Empty<string>();
            var shared = cur.Intersect(bySeq.Where(kv => kv.Key >= 1 && kv.Key < step).SelectMany(kv => kv.Value.Keys)).OrderBy(x => x, StringComparer.Ordinal).ToList();
            if (shared.Count > 0) p.Add("view " + view + ": step " + step + " and earlier steps share the colour " + string.Join(", ", shared) +
                                        " (object level settings not applied as in the template; after a template deploy into the open model, reopen the model and make the drawing again)");
            return p;
        }

        // ================= T4: sequence drawing =================

        private JObject SequenceDrawing(TSM.Model m, JObject p, bool apply)
        {
            string guid = (string)p["part_guid"] ?? throw Invalid("part_guid is required.");
            var (found, missing) = TeklaQuery.Fetch(m, new JArray(guid));
            if (missing.Count > 0 || !(found[0] is TSM.Part part)) throw Invalid("Part not found: " + guid);
            if (!TSM.Operations.Operation.IsNumberingUpToDate(part)) throw Invalid("Numbering is not up to date for " + guid + " (marks show \"(?)\"). Run tekla_run_numbering first.");
            string attributes = string.IsNullOrWhiteSpace((string)p["drawing_attributes"]) ? "standard" : ((string)p["drawing_attributes"]).Trim();
            string prefix = (string)p["view_attributes_prefix"] ?? "step_";
            var asm = part.GetAssembly();
            var bySeq = SequenceNumbers(asm);
            var steps = (p["steps"] as JArray)?.Values<int>().Distinct().OrderBy(x => x).ToList() ?? bySeq.Keys.Where(k => k > 0).OrderBy(k => k).ToList();
            if (steps.Count == 0) throw Invalid("No step to draw: the cast unit's rebar has no REBAR_SEQ_NO > 0, and steps was not given.");
            if (steps.Count > 12 || steps.Any(s => s < 1)) throw Invalid("steps must be 1-12 positive step numbers.");
            var names = steps.Select(s => prefix + s).ToList();
            string attrDir = Path.Combine(m.GetInfo().ModelPath, "attributes");
            var noFile = names.Where(n => !File.Exists(Path.Combine(attrDir, n + ".vi"))).ToList();
            if (noFile.Count > 0) throw Invalid("View settings not in the model's attributes folder: " + string.Join(", ", noFile.Select(n => n + ".vi")) + ". Deploy the template first (tekla_deploy_drawing_template).");
            double? scale = p["scale"] != null ? Positive((double?)p["scale"], "scale") : (double?)null;
            var pos = p["positions_mm"] as JArray;
            if (pos != null && pos.Count != steps.Count) throw Invalid("positions_mm needs one [x, y] per step (" + steps.Count + ").");

            var existing = Existing(Handler(), "cast_unit", part);
            if (existing.Count > 0) throw Invalid("This cast unit already has a cast unit drawing, and Tekla refuses a second one: " + ExistingNote(existing) + " Delete or use the existing drawing.");
            var planned = new JObject
            {
                ["part"] = TeklaQuery.Brief(part), ["drawing_attributes"] = attributes,
                ["steps"] = new JArray(steps.Select((s, i) => new JObject
                {
                    ["step"] = s, ["view_settings"] = names[i],
                    ["model_rebar_objects_with_seq_up_to_step"] = bySeq.Where(kv => kv.Key >= 1 && kv.Key <= s).Sum(kv => kv.Value)
                }))
            };
            if (scale != null) planned["scale"] = scale;
            var preview = Preview("Create a cast unit drawing (" + attributes + ") of " + guid + " with one 3D view per step (" + string.Join(", ", names) + "); the views the drawing settings create are replaced.", planned);
            var warn = (JArray)preview["warnings"];
            if (bySeq.ContainsKey(0)) warn.Add(bySeq[0] + " rebar object(s) of the cast unit have no REBAR_SEQ_NO; the step filters hide them.");
            warn.Add("Section views and dimensions are not added; use tekla_create_drawing_view (kind=section from a front view) and tekla_add_drawing_dimensions.");
            if (!apply) return preview;

            var dh = Handler();
            if (Active(dh) != null) throw Invalid("A drawing is open in Tekla (" + Id(Active(dh)) + "). Close it first (tekla_close_drawing).");
            var before = new HashSet<string>(All(dh).Select(Id));
            var d = new TSD.CastUnitDrawing(asm.Identifier, attributes);
            if (!d.Insert()) throw new TeklaException("insert_failed", "Tekla refused to create the drawing (no reason given). " + (existing.Count > 0 ? "Possible cause (a guess): " + ExistingNote(existing) : "Check the drawing settings name '" + attributes + "'."));
            var created = All(dh).Where(x => !before.Contains(Id(x))).ToList();
            if (created.Count != 1) throw new TeklaException("insert_failed", "Expected 1 new drawing in the drawing list, found " + created.Count + ".");
            string id = Id(created[0]);
            var mism = new JArray(); var removed = new JArray();
            var layout = Edit(dh, created[0], mism, ad =>
            {
                var old = Views(ad).ToList();
                var sheet = ad.Layout.SheetSize;
                int cols = Math.Min(3, steps.Count), rows = (steps.Count + cols - 1) / cols;
                for (int i = 0; i < steps.Count; i++)
                {
                    // default: a grid over the sheet (row 1 at the top); tekla_arrange_drawing can place them again
                    var at = pos != null ? Pt2(pos[i] as JArray, "positions_mm[" + i + "]")
                        : new T3D.Point(sheet.Width * (i % cols + 0.5) / cols, sheet.Height * (rows - i / cols - 0.5) / rows, 0);
                    if (!TSD.View.Create3dView(ad, new T3D.Point(at.X, at.Y, 0), new TSD.View.ViewAttributes(), out TSD.View v) || v == null)
                        throw new TeklaException("insert_failed", "Tekla refused to create the 3D view of step " + steps[i] + ".");
                    LoadViewSettings(v, names[i]);
                    if (!ad.CommitChanges() || !v.Select()) throw new TeklaException("modify_failed", "Could not read the 3D view of step " + steps[i] + " back.");
                    if (!SetView(ad, v, scale, new T3D.Point(at.X, at.Y, 0))) mism.Add("step " + steps[i] + ": View.Modify (scale/origin) returned false");
                    if (string.IsNullOrEmpty(v.Name) || v.Name != names[i]) { v.Name = names[i]; if (!v.Modify()) mism.Add("step " + steps[i] + ": view name not set"); }
                }
                foreach (var v in old) { removed.Add(ViewRow(v)); if (!v.Delete()) mism.Add("default view " + ViewKey(v) + ": Delete returned false"); }
            }, layout: true);
            var d2 = After(dh, id);
            var views = Views(d2).ToList();
            var rowsOut = new JArray();
            for (int i = 0; i < steps.Count; i++)
            {
                var v = views.FirstOrDefault(x => x.Name == names[i]);
                if (v == null) { mism.Add("view " + names[i] + " not found after apply"); continue; }
                var row = ViewRow(v); row["step"] = steps[i]; rowsOut.Add(row);
                int shown = (int)row["rebar_shown"]["objects"], expected = bySeq.Where(kv => kv.Key >= 1 && kv.Key <= steps[i]).Sum(kv => kv.Value);
                if (expected > 0 && shown == 0) mism.Add("view " + names[i] + " shows no rebar although " + expected + " rebar object(s) have REBAR_SEQ_NO <= " + steps[i] + " (filter not applied?)");
                var shownBySeq = RebarBySeq(m, v);
                row["rebar_by_step"] = new JObject(shownBySeq.Select(kv => new JProperty(kv.Key.ToString(Inv), Sorted(kv.Value))));
                foreach (var x in StepProblems(names[i], steps[i], shownBySeq)) mism.Add(x);
                if (scale != null && Math.Abs(v.Attributes.Scale - scale.Value) > 1e-6) mism.Add("view " + names[i] + " scale read back 1:" + v.Attributes.Scale);
            }
            if (views.Count != steps.Count) mism.Add("the drawing has " + views.Count + " view(s), expected " + steps.Count);
            var r = Applied("Created sequence drawing " + id + " with " + rowsOut.Count + " step view(s).", new[] { id }, rowsOut, mism);
            r["drawing"] = Row(d2, Active(dh));
            r["removed_default_views"] = removed;
            r["note"] = "rebar_shown counts rebar drawing objects (a rebar set can be one object) and their line colours; rebar_by_step splits them by the REBAR_SEQ_NO of their model rebar. " +
                        "The filter and object level settings themselves cannot be read through the API; the check is: no later steps shown, and the current step does not share a colour with earlier steps.";
            return WithLayout(r, layout);
        }

        /// <summary>Rebar objects (sets, groups, single bars; not the bars generated by sets) of the cast unit by REBAR_SEQ_NO (0 = not set).</summary>
        private static Dictionary<int, int> SequenceNumbers(TSM.Assembly asm)
        {
            var parts = new List<TSM.Part> { asm.GetMainPart() as TSM.Part };
            parts.AddRange(asm.GetSecondaries().OfType<TSM.Part>());
            var r = new Dictionary<int, int>();
            var seen = new HashSet<Guid>();
            foreach (var part in parts.Where(x => x != null))
            {
                var e = part.GetReinforcements();
                while (e.MoveNext())
                {
                    var o = e.Current;
                    if (o == null || !seen.Add(o.Identifier.GUID)) continue;
                    int n = 0; o.GetUserProperty("REBAR_SEQ_NO", ref n);
                    r[n] = r.TryGetValue(n, out int c) ? c + 1 : 1;
                }
            }
            return r;
        }
    }
}
