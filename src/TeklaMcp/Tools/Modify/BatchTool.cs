using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using TeklaMcp.Tekla;
using S = TeklaMcp.Core.SchemaBuilder;

namespace TeklaMcp.Tools.Modify
{
    /// <summary>
    /// Phase 7b (decision D15): several model write steps under ONE preview and ONE confirm_token.
    /// Steps reuse the single write tools (same schema, catalog checks, read-back). A later step may use GUIDs created by an earlier
    /// step: "{{stepN.guid}}" (first affected GUID) or "{{stepN.guids[K]}}" (0-based). Such steps can only be argument-checked in
    /// the preview. Apply runs the steps in order and stops at the first error or read-back mismatch; done steps stay (no undo).
    /// </summary>
    internal sealed class BatchTool : IWriteTool, IConditionalDestructive
    {
        public const int MaxSteps = 100;

        // Steps whose "affected" GUIDs are NEW objects. Not tekla_create_assembly / tekla_add_to_assembly: their affected list is the
        // existing assembly and parts, so a reference would reach objects the preview never showed (code review 2026-11-28).
        internal static readonly HashSet<string> CreatingTools = new HashSet<string>
        {
            "tekla_create_beam", "tekla_create_column", "tekla_create_plate", "tekla_create_bolts", "tekla_create_weld",
            "tekla_create_rebar", "tekla_create_rebar_end_detail", "tekla_create_rebar_splitter", "tekla_create_rebar_property_modifier",
            "tekla_create_rebar_set_addition", "tekla_create_rebar_mesh", "tekla_create_rebar_splice", "tekla_create_polybeam", "tekla_create_cut", "tekla_create_fitting", "tekla_create_edge_chamfer", "tekla_create_component", "tekla_create_grid", "tekla_copy_objects"
        };

        // Speed-up report item 3: steps whose result names a NEW drawing ({{stepN.drawing_id}} = its first affected id) or view ({{stepN.view_key}}).
        internal static readonly HashSet<string> DrawingCreatingTools = new HashSet<string> { "tekla_create_drawing", "tekla_create_sequence_drawing" };
        internal const string ViewCreatingTool = "tekla_create_drawing_view";
        // view_key = type@origin, so these steps can change the key of any view in their drawing
        private static readonly HashSet<string> ViewMovingTools = new HashSet<string> { "tekla_arrange_drawing", "tekla_modify_drawing_view" };
        // drawing steps that change existing drawing objects (not only add new ones)
        private static readonly HashSet<string> DrawingModifyingTools = new HashSet<string> { "tekla_modify_drawing_view", "tekla_modify_drawing_objects", "tekla_arrange_drawing" };

        // Steps that act on the objects listed in "guids".
        private static readonly HashSet<string> ActOnGuids = new HashSet<string>
        { "tekla_modify_objects", "tekla_move_objects", "tekla_copy_objects", "tekla_transform_objects", "tekla_delete_objects" };
        private static readonly Regex Ref = new Regex(@"^\{\{step(\d+)\.(guid|guids\[(\d+)\]|drawing_id|view_key)\}\}$", RegexOptions.Compiled);
        private readonly Dictionary<string, IWriteTool> _tools;
        private readonly IReadTool _clash;

        public BatchTool(IEnumerable<IWriteTool> stepTools, IReadTool clash = null)
        {
            _tools = stepTools.ToDictionary(t => t.Name, StringComparer.Ordinal);
            _clash = clash;
            InputSchema = S.ForWrite(new JObject
            {
                ["steps"] = S.Array(S.Object(new JObject
                {
                    ["tool"] = S.String("Write tool to run in this step.", _tools.Keys.OrderBy(k => k)),
                    // Free-form here: each step's args are validated against that step tool's own schema.
                    ["args"] = new JObject { ["type"] = "object", ["description"] = "Arguments of the step tool, without mode/confirm_token." }
                }, "tool", "args"), "1-" + MaxSteps + " steps, run in order. args are that tool's arguments without mode/confirm_token. " +
                    "A GUID argument may be \"{{stepN.guid}}\" or \"{{stepN.guids[K]}}\" to use what step N (1-based, earlier) created; " +
                    "a drawing_id \"{{stepN.drawing_id}}\" (step N created a drawing), a view key \"{{stepN.view_key}}\" (step N created a view)."),
                ["detail"] = S.Boolean("Preview only: true returns every step's full preview and every planned object. Default false: a short summary " +
                    "(objects to create counted by tool, type and name; every object to delete is still listed)."),
                ["clash_check_after"] = S.Boolean("After a successful apply, run Tekla's clash check on the objects the batch created or changed, the parts their rebar is in and all rebar of those parts " +
                    "(tekla_clash_check with include_rebar, with_father_parts and with_neighbour_parts; at most " + TeklaText.MaxClashBars + " bars). The result is added as clash_check; it does not undo anything. Default false.")
            }, "steps");
        }

        public string Name => "tekla_batch_execute";
        public string Title => "Batch of model changes";
        public string Description =>
            "Run up to " + MaxSteps + " write steps (model: create beam/column/plate/bolts/weld/rebar/grid, assemblies, modify, move, copy, delete; " +
            "drawings: create drawing / sequence drawing, add views, move/scale views or load view settings (not delete), dimensions, marks, modify drawing objects, arrange) " +
            "in ONE call (a batch with a delete step needs a preview and confirm_token). Later steps can use what earlier steps created via \"{{stepN.guid}}\" / \"{{stepN.guids[K]}}\", \"{{stepN.drawing_id}}\" and \"{{stepN.view_key}}\" " +
            "(e.g. a sequence drawing, a front view, a section from it and its dimensions in one call: give the section cut and dimension points in model coordinates; " +
            "a view key changes when its view moves, so \"{{stepN.view_key}}\" is refused after an arrange or modify view step of the same drawing; " +
            "dimensions and marks may use \"{{stepN.view_key}}\" of a view the batch adds to an EXISTING drawing, with the same drawing_id as that view step); " +
            "such steps are only argument-checked in the preview (marked deferred). Apply runs the steps in order and STOPS at the first error or " +
            "read-back mismatch; completed steps stay (no undo). The preview lists every step and every object to be deleted." +
            WriteTools.OneStep + " With a delete step it instead" + WriteTools.TwoStep;
        public ToolLevel Level => ToolLevel.Destructive;
        public JObject InputSchema { get; }

        public bool Destroys(JObject args) =>
            args["steps"] is JArray steps && steps.Any(s => (string)(s as JObject)?["tool"] == "tekla_delete_objects");

        // ================= preview =================

        public ToolResult Preview(JObject args)
        {
            var steps = Steps(args, out var error);
            if (error != null) return error;

            var rows = new JArray();
            var objects = new JArray();
            var warnings = new JArray();
            int deferred = 0, plannedObjects = 0;
            for (int i = 0; i < steps.Count; i++)
            {
                var (toolName, stepArgs) = steps[i];
                var tool = _tools[toolName];
                var row = new JObject { ["step"] = i + 1, ["tool"] = toolName };
                var refs = Refs(stepArgs).ToList();
                if (refs.Count > 0)
                {
                    // References are checked here; the step's own preview (catalog, geometry) runs at apply time.
                    deferred++;
                    row["deferred"] = true;
                    row["references"] = new JArray(refs.Select(r => r.text));
                    row["args"] = stepArgs.DeepClone();
                    row["summary"] = "Deferred: uses objects created by step(s) " + string.Join(", ", refs.Select(r => r.step).Distinct()) + "; checked when applied.";
                    if (toolName == "tekla_delete_objects")
                        // Every target is an object this batch creates (enforced in Steps): list each one with the step that creates it.
                        foreach (var r in refs)
                            objects.Add(new JObject
                            {
                                ["step"] = i + 1, ["tool"] = toolName, ["delete"] = r.text, ["created_by_step"] = r.step,
                                ["created_by"] = rows[r.step - 1]["summary"]?.DeepClone()
                            });
                    else objects.Add(new JObject { ["step"] = i + 1, ["tool"] = toolName, ["summary"] = (string)row["summary"] });
                }
                else
                {
                    ToolResult p;
                    try { p = tool.Preview(stepArgs); }
                    catch (TeklaException ex) { return StepFail(i, toolName, ex.Code, ex.Message, rows); }
                    if (p.IsError) return StepFail(i, toolName, (string)p.Data["error"]?["code"] ?? "invalid_arguments", (string)p.Data["error"]?["message"] ?? p.Summary, rows);
                    row["summary"] = p.Summary;
                    row["preview"] = p.Data;
                    if (p.Data["objects"] is JArray objs)
                    {
                        plannedObjects += objs.Count;
                        foreach (var o in objs) { var c = (JObject)o.DeepClone(); c["step"] = i + 1; c["tool"] = toolName; objects.Add(c); }
                    }
                    else
                    {
                        plannedObjects++;
                        var one = new JObject { ["step"] = i + 1, ["tool"] = toolName, ["summary"] = p.Summary };
                        foreach (var k in new[] { "type", "name" }) if (p.Data[k] is JValue v && v.Type == JTokenType.String) one[k] = v.DeepClone();   // single-object previews keep these at the top
                        objects.Add(one);
                    }
                    if (p.Data["warnings"] is JArray w) foreach (var x in w) warnings.Add("step " + (i + 1) + ": " + x);
                }
                rows.Add(row);
            }
            if (plannedObjects + deferred > TeklaWrite.SaveWarningCount)
                warnings.Add("This batch touches many objects. The Open API has no undo: save the model first (tekla_save_model).");
            warnings.Add("If a step fails during apply, the batch stops; steps already applied are NOT undone.");
            var data = (bool?)args["detail"] == true
                ? new JObject { ["applied"] = false, ["step_count"] = steps.Count, ["deferred_steps"] = deferred, ["steps"] = rows, ["objects"] = objects, ["warnings"] = warnings }
                : Summary(steps.Count, deferred, rows, objects, warnings);
            return ToolResult.Ok("Batch of " + steps.Count + " step(s): " + (steps.Count - deferred) + " previewed, " + deferred + " deferred (use earlier steps' objects).", data);
        }

        /// <summary>
        /// B5: short preview. Objects to create are counted by tool / type / name; objects to delete stay listed one by one (safety rule),
        /// with their identifying fields only. detail:true gives the full preview.
        /// </summary>
        internal static JObject Summary(int stepCount, int deferred, JArray rows, JArray objects, JArray warnings)
        {
            var counts = new SortedDictionary<string, (string tool, string type, string name, int n)>(StringComparer.Ordinal);
            var deletes = new JArray();
            foreach (JObject o in objects)
            {
                string tool = (string)o["tool"];
                if (tool == "tekla_delete_objects")
                {
                    var d = new JObject { ["action"] = "delete" };
                    foreach (var k in new[] { "step", "guid", "id", "type", "name", "profile", "delete", "created_by_step" })
                        if (o[k] != null) d[k] = o[k].DeepClone();
                    if (d.Count <= 2) { d = (JObject)o.DeepClone(); d["action"] = "delete"; }   // unknown row layout: keep it whole rather than lose what is deleted
                    deletes.Add(d);
                    continue;
                }
                string type = (string)o["type"] ?? "", name = (string)o["name"] ?? "";
                string key = tool + "|" + type + "|" + name;
                counts[key] = counts.TryGetValue(key, out var c) ? (tool, type, name, c.n + 1) : (tool, type, name, 1);
            }
            // objects that may go with a deleted part (bolts, welds, rebar, cuts, components): listed too, identifying fields only
            var attached = new JArray();
            foreach (JObject r in rows)
                if ((string)r["tool"] == "tekla_delete_objects" && r["preview"]?["attached_objects_may_be_deleted"] is JArray att)
                    foreach (JObject o in att)
                    {
                        var d = new JObject { ["step"] = r["step"] };
                        foreach (var k in new[] { "guid", "type", "name" }) if (o[k] != null) d[k] = o[k].DeepClone();
                        attached.Add(d);
                    }
            return new JObject
            {
                ["applied"] = false, ["step_count"] = stepCount, ["deferred_steps"] = deferred, ["detail"] = false,
                ["attached_objects_may_be_deleted"] = attached,
                ["steps"] = new JArray(rows.Select(r => new JObject { ["step"] = r["step"], ["tool"] = r["tool"], ["summary"] = r["summary"], ["deferred"] = r["deferred"] ?? false })),
                // the safety gate needs "objects" in a destructive preview: one row per tool/type/name to create (with count), every delete one by one
                ["objects"] = new JArray(counts.Values.Select(c => (JToken)new JObject { ["action"] = "create", ["tool"] = c.tool, ["type"] = c.type, ["name"] = c.name, ["count"] = c.n }).Concat(deletes)),
                ["delete_count"] = deletes.Count,
                ["warnings"] = warnings,
                ["note"] = "Short preview. Call again with detail:true for every step's full preview (the confirm_token is the same only if detail is the same in apply)."
            };
        }

        // ================= apply =================

        public ToolResult Apply(JObject args)
        {
            // Deferred steps have no preview, so their warnings are only in their apply results.
            var warnings = new List<string>();
            var result = RunSteps(args, warnings);
            if (warnings.Count > 0) result.Data["warnings"] = new JArray(warnings.Distinct());
            return result;
        }

        private ToolResult RunSteps(JObject args, List<string> warnings)
        {
            var steps = Steps(args, out var error);
            if (error != null) return error;

            var done = new JArray();
            var created = new List<JArray>();          // affected GUIDs per step (index = step - 1)
            var results = new List<JObject>();         // result data per step, for {{stepN.view_key}}
            var affected = new JArray();
            for (int i = 0; i < steps.Count; i++)
            {
                var (toolName, rawArgs) = steps[i];
                JObject stepArgs;
                try { stepArgs = (JObject)Resolve(rawArgs, created, results); }
                catch (ArgumentException ex) { return Stopped(i, toolName, "reference_error", ex.Message, done, affected, steps.Count); }

                ToolResult r;
                try { r = _tools[toolName].Apply(stepArgs); }
                catch (TeklaException ex) { return Stopped(i, toolName, ex.Code, ex.Message, done, affected, steps.Count); }
                if (r.Data["warnings"] is JArray stepWarnings) warnings.AddRange(stepWarnings.Select(w => "step " + (i + 1) + ": " + w));
                if (r.IsError) return Stopped(i, toolName, (string)r.Data["error"]?["code"] ?? "tekla_error", (string)r.Data["error"]?["message"] ?? r.Summary, done, affected, steps.Count);

                var stepAffected = r.Data["affected"] as JArray ?? new JArray();
                created.Add(stepAffected); results.Add(r.Data);
                foreach (var g in stepAffected) affected.Add(g.DeepClone());
                done.Add(new JObject
                {
                    ["step"] = i + 1, ["tool"] = toolName, ["summary"] = r.Summary, ["affected"] = stepAffected.DeepClone(),
                    ["verification"] = r.Data["verification"]?.DeepClone()
                });
                if (r.Data["verification"] is JObject v && (bool?)v["ok"] == false)
                    return Stopped(i, toolName, "verification_failed", "Read-back mismatch: " + string.Join("; ", (v["mismatches"] as JArray ?? new JArray()).Values<string>()), done, affected, steps.Count, includeLast: true);
            }
            var data = new JObject
            {
                ["applied"] = true, ["completed_steps"] = steps.Count, ["step_count"] = steps.Count, ["steps"] = done, ["affected"] = affected,
                ["verification"] = new JObject { ["ok"] = true, ["mismatches"] = new JArray() }
            };
            string clash = (bool?)args["clash_check_after"] == true ? ClashAfter(steps, created, data) : "";
            return ToolResult.Ok("Batch applied: " + steps.Count + " of " + steps.Count + " step(s); every read-back matches." + clash, data);
        }

        /// <summary>Report M-11: clash check of the model objects the batch created or changed (not deleted ones, not drawings), with their parts and those parts' rebar.</summary>
        private string ClashAfter(List<(string tool, JObject args)> steps, List<JArray> created, JObject data)
        {
            var deleted = new HashSet<string>(steps.Select((s, i) => (s, i)).Where(x => x.s.tool == "tekla_delete_objects").SelectMany(x => created[x.i].Values<string>()), StringComparer.OrdinalIgnoreCase);
            var guids = new JArray(steps.Select((s, i) => (s, i)).Where(x => x.s.tool != "tekla_delete_objects").SelectMany(x => created[x.i].Values<string>())
                .Where(g => Guid.TryParse(g, out _) && !deleted.Contains(g)).Distinct(StringComparer.OrdinalIgnoreCase));
            if (_clash == null || guids.Count == 0) { data["clash_check"] = new JObject { ["skipped"] = _clash == null ? "no clash check tool" : "the batch created or changed no model objects" }; return ""; }
            ToolResult r;
            try { r = _clash.Execute(new JObject { ["guids"] = guids, ["include_rebar"] = true, ["with_father_parts"] = true, ["with_neighbour_parts"] = true }); }
            catch (TeklaException ex) { r = ToolResult.Fail(ex.Code, ex.Message); }
            data["clash_check"] = r.Data.DeepClone();
            return " Clash check: " + r.Summary;
        }

        // ================= helpers =================

        /// <summary>Parses and checks the steps: tool allowed, args valid for that tool, references point to earlier steps.</summary>
        private List<(string tool, JObject args)> Steps(JObject args, out ToolResult error)
        {
            error = null;
            var list = new List<(string, JObject)>();
            var arr = args["steps"] as JArray;
            if (arr == null || arr.Count == 0 || arr.Count > MaxSteps) { error = ToolResult.Fail("invalid_arguments", "steps must contain 1-" + MaxSteps + " items."); return list; }
            for (int i = 0; i < arr.Count; i++)
            {
                var s = arr[i] as JObject;
                string name = (string)s?["tool"];
                if (name == null || !_tools.TryGetValue(name, out var tool)) { error = ToolResult.Fail("invalid_arguments", "step " + (i + 1) + ": tool '" + name + "' is not allowed in a batch."); return list; }
                var stepArgs = s["args"] as JObject ?? new JObject();
                if (stepArgs[S.ModeProperty] != null || stepArgs[S.TokenProperty] != null) { error = ToolResult.Fail("invalid_arguments", "step " + (i + 1) + ": do not put mode/confirm_token in step args."); return list; }
                var check = (JObject)stepArgs.DeepClone(); check[S.ModeProperty] = "preview";
                var errs = SchemaValidator.Validate(check, tool.InputSchema);
                if (errs.Count > 0) { error = ToolResult.Fail("invalid_arguments", "step " + (i + 1) + " (" + name + "): " + string.Join("; ", errs)); return list; }
                if (name == "tekla_modify_drawing_view" && (bool?)stepArgs["delete"] == true) { error = ToolResult.Fail("invalid_arguments", "step " + (i + 1) + ": deleting drawing views is not allowed in a batch (call tekla_modify_drawing_view on its own)."); return list; }
                List<(string text, int step, int index, string kind)> refs;
                try { refs = Refs(stepArgs).ToList(); }
                catch (ArgumentException ex) { error = ToolResult.Fail("invalid_arguments", "step " + (i + 1) + ": " + ex.Message); return list; }
                foreach (var r in refs)
                {
                    if (r.step < 1 || r.step > i)
                    {
                        error = ToolResult.Fail("invalid_arguments", "step " + (i + 1) + ": " + r.text + (i == 0 ? " - the first step cannot use references." : " must refer to an earlier step (1-" + i + ")."));
                        return list;
                    }
                    string src = (string)((JObject)arr[r.step - 1])["tool"];
                    string what = r.kind == "drawing_id" ? (DrawingCreatingTools.Contains(src) ? null : "which creates no drawing")
                        : r.kind == "view_key" ? (src == ViewCreatingTool ? null : "which creates no view")
                        : CreatingTools.Contains(src) ? null : "which creates no new objects";
                    if (what == null && r.kind == "drawing_id" && arr[r.step - 1]["args"]?["part_guids"] is JArray pg && pg.Count > 1)
                        what = "which makes " + pg.Count + " drawings (the reference would name only the first one); make the drawing you need in its own step";
                    // report P-03: a view_key only exists in the drawing its step made it in (raw compare: a literal id or the same {{stepN.drawing_id}})
                    if (what == null && r.kind == "view_key" && (string)stepArgs["drawing_id"] != (string)arr[r.step - 1]["args"]?["drawing_id"])
                        what = "which creates the view in drawing " + arr[r.step - 1]["args"]?["drawing_id"] + ", not in this step's drawing " + stepArgs["drawing_id"];
                    if (what == null && r.kind == "view_key")
                        for (int k = r.step; k < i; k++)
                            if (ViewMovingTools.Contains((string)arr[k]["tool"]) && (string)arr[k]["args"]?["drawing_id"] == (string)arr[r.step - 1]["args"]?["drawing_id"])
                                what = "but step " + (k + 1) + " (" + arr[k]["tool"] + ") may move views of that drawing first, which changes the key; put step " + (k + 1) + " after this step, or use the view key it returns in a separate call";
                    if (what != null) { error = ToolResult.Fail("invalid_arguments", "step " + (i + 1) + ": " + r.text + " refers to step " + r.step + " (" + src + "), " + what + "."); return list; }
                }
                // A deferred step gets no preview of its own, so it must not also act on existing objects.
                if (refs.Count > 0 && ActOnGuids.Contains(name) && stepArgs["guids"] is JArray targets &&
                    targets.Any(g => !(g.Type == JTokenType.String && Ref.IsMatch((string)g))))
                {
                    error = ToolResult.Fail("invalid_arguments", "step " + (i + 1) + " (" + name + "): guids mixes references with existing objects. " +
                                            "Put the existing objects in a separate step so they get a full preview.");
                    return list;
                }
                // The same for drawings: a deferred step that changes drawing objects must act on a drawing or views this batch makes.
                if (refs.Count > 0 && DrawingModifyingTools.Contains(name) && !IsRef(stepArgs["drawing_id"]) &&
                    !(name == "tekla_modify_drawing_view" && stepArgs["view_keys"] is JArray keys && keys.Count > 0 && keys.All(IsRef)))
                {
                    error = ToolResult.Fail("invalid_arguments", "step " + (i + 1) + " (" + name + "): this step uses references, so it gets no preview of its own, but it changes an existing drawing (" +
                                            stepArgs["drawing_id"] + "). Give drawing_id as {{stepN.drawing_id}}" + (name == "tekla_modify_drawing_view" ? " or only {{stepN.view_key}} view keys" : "") +
                                            ", or put changes to existing drawings in a separate step so they get a full preview.");
                    return list;
                }
                list.Add((name, stepArgs));
            }
            return list;
        }

        private static bool IsRef(JToken t) => t != null && t.Type == JTokenType.String && Ref.IsMatch((string)t);

        /// <summary>References in step args; kind = guid, drawing_id or view_key.</summary>
        internal static IEnumerable<(string text, int step, int index, string kind)> Refs(JToken t)
        {
            if (t is JValue v && v.Type == JTokenType.String)
            {
                var m = Ref.Match((string)v);
                if (m.Success) yield return ((string)v, int.Parse(m.Groups[1].Value), m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0,
                                             m.Groups[2].Value.StartsWith("guid", StringComparison.Ordinal) ? "guid" : m.Groups[2].Value);
                else if (((string)v).Contains("{{")) throw new ArgumentException("Bad reference '" + v + "': use {{stepN.guid}}, {{stepN.guids[K]}}, {{stepN.drawing_id}} or {{stepN.view_key}}.");
            }
            else foreach (var c in t.Children()) foreach (var r in Refs(c)) yield return r;
        }

        /// <summary>Replaces every reference with what the referenced step created: GUID or drawing id (affected), view key (result "view_key").</summary>
        internal static JToken Resolve(JToken t, IList<JArray> created, IList<JObject> results = null)
        {
            if (t is JValue v && v.Type == JTokenType.String)
            {
                var m = Ref.Match((string)v);
                if (!m.Success) return v.DeepClone();
                int step = int.Parse(m.Groups[1].Value), k = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0;
                if (step < 1 || step > created.Count) throw new ArgumentException((string)v + ": step " + step + " has not run.");
                if (m.Groups[2].Value == "view_key")
                    return new JValue((string)results?[step - 1]?["view_key"] ?? throw new ArgumentException((string)v + ": step " + step + " returned no view_key."));
                var g = created[step - 1];
                if (k >= g.Count) throw new ArgumentException((string)v + ": step " + step + " created " + g.Count + " object(s).");
                return new JValue((string)g[k]);
            }
            if (t is JArray a) return new JArray(a.Select(x => Resolve(x, created, results)));
            if (t is JObject o) { var r = new JObject(); foreach (var p in o.Properties()) r[p.Name] = Resolve(p.Value, created, results); return r; }
            return t.DeepClone();
        }

        private static ToolResult StepFail(int i, string tool, string code, string message, JArray rows) =>
            ToolResult.Fail(code, "step " + (i + 1) + " (" + tool + "): " + message + " Nothing was changed.", new JObject { ["previewed_steps"] = rows });

        private static ToolResult Stopped(int i, string tool, string code, string message, JArray done, JArray affected, int total, bool includeLast = false)
        {
            int completed = done.Count;
            var r = ToolResult.Fail(code, "Batch STOPPED at step " + (i + 1) + " (" + tool + "): " + message + " " + (includeLast ? completed - 1 : completed) +
                                          " earlier step(s) were applied and are NOT undone" + (includeLast ? "; step " + (i + 1) + " was applied but its read-back differs" : "") + ".",
                new JObject { ["completed_steps"] = completed, ["step_count"] = total, ["steps"] = done });
            r.Data["applied"] = completed > 0;
            r.Data["completed_steps"] = completed;
            r.Data["step_count"] = total;
            r.Data["affected"] = affected;
            r.Data["steps"] = done;
            return r;
        }
    }
}
