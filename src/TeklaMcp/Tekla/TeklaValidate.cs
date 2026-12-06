using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using TSM = Tekla.Structures.Model;

namespace TeklaMcp.Tekla
{
    /// <summary>Phase 4 (read-only): model validation (numbering / assemblies) and clash check.</summary>
    internal sealed class TeklaValidate
    {
        private readonly TeklaSession _session;
        public TeklaValidate(TeklaSession session) { _session = session; }

        /// <summary>
        /// args: worker filter (default all parts), offset, limit, checks (marks, rebar, overlaps; default all), expected_cast_unit_type,
        /// length_tolerance_mm, min_overlap_mm3, wait_seconds (time limit for the overlap check). Numbering and assemblies are always checked.
        /// </summary>
        public JObject Validate(JObject a)
        {
            var m = _session.RequireModel();
            var clock = Stopwatch.StartNew();
            var checks = a["checks"]?.Values<string>().ToList() ?? new List<string> { "marks", "rebar", "overlaps" };
            string expected = (string)a["expected_cast_unit_type"];
            double tolerance = (double?)a["length_tolerance_mm"] ?? 1;
            return TeklaQuery.InGlobal(m, () =>
            {
                int offset = (int?)a["offset"] ?? 0, limit = (int?)a["limit"] ?? 50;
                var parts = TeklaQuery.Filtered(m, a).Where(x => x.obj is TSM.Part).ToList();
                var counts = new JObject { ["numbering_not_up_to_date"] = 0, ["no_assembly_mark"] = 0, ["no_part_mark"] = 0 };
                var issues = new List<JObject>();
                var materialTypes = TeklaQuery.BulkStrings(m, parts, "MATERIAL_TYPE");
                var concreteTypes = new JObject { ["cast_in_place"] = 0, ["precast"] = 0 };
                if (expected != null) counts["cast_unit_type_differs"] = 0;
                bool needNumbering = false;
                for (int i = 0; i < parts.Count; i++)
                {
                    var (row, o) = parts[i];
                    var found = new JArray();
                    if (!TSM.Operations.Operation.IsNumberingUpToDate(o)) found.Add("numbering_not_up_to_date");
                    if (Unnumbered((string)row["assembly_pos"])) found.Add("no_assembly_mark");
                    if (Unnumbered((string)row["part_pos"])) found.Add("no_part_mark");
                    if (found.Count > 0) needNumbering = true;
                    if (materialTypes[i] == "CONCRETE")
                    {
                        string type = (string)row["cast_unit_type"];
                        concreteTypes[type] = (int)concreteTypes[type] + 1;
                        if (expected != null && type != expected) found.Add("cast_unit_type_differs");
                    }
                    if (found.Count == 0) continue;
                    foreach (var f in found) counts[(string)f] = (int)counts[(string)f] + 1;
                    row["issues"] = found;
                    issues.Add(row);
                }

                // Model-wide: assemblies that lost their main part.
                var emptyAsm = new JArray();
                foreach (var asm in TeklaQuery.Each(m.GetModelObjectSelector().GetAllObjectsWithType(new[] { typeof(TSM.Assembly) })).OfType<TSM.Assembly>())
                    if (asm.GetMainPart() == null) emptyAsm.Add(TeklaQuery.Brief(asm));
                counts["assemblies_without_main_part"] = emptyAsm.Count;

                bool upToDate = TSM.Operations.Operation.IsNumberingUpToDateAll();
                var r = new JObject
                {
                    ["numbering_up_to_date_all"] = upToDate,
                    ["checked_parts"] = parts.Count,
                    ["counts"] = counts,
                    ["total_issues"] = issues.Count,
                    ["offset"] = offset,
                    ["items"] = new JArray(issues.Skip(offset).Take(limit)),
                    ["assemblies_without_main_part"] = new JArray(emptyAsm.Take(50)),
                    ["concrete_parts_by_cast_unit_type"] = concreteTypes,
                    ["checks"] = new JArray(checks)
                };
                if (expected != null) r["expected_cast_unit_type"] = expected;

                if (checks.Contains("marks"))
                {
                    var lengths = TeklaQuery.BulkDoubles(m, parts, "LENGTH");
                    var conflicts = RcChecks.MarkConflicts(parts.Select((x, i) => new RcChecks.MarkedObject
                    {
                        Mark = (string)x.row["part_pos"], Guid = (string)x.row["guid"], Length = lengths[i] ?? 0,
                        Key = x.row["report_profile"] + ", " + x.row["material"]
                    }), tolerance, Unnumbered);
                    counts["part_mark_conflicts"] = conflicts.Count;
                    r["part_mark_conflicts"] = new JArray(conflicts.Take(50));
                }

                if (checks.Contains("rebar"))
                {
                    var bars = TeklaRc.BarsOf(parts).Select(b => (row: b.part, obj: b.bar)).ToList();
                    string[] Get(string prop) => TeklaQuery.BulkStrings(m, bars, prop);
                    string[] mark = Get("REBAR_POS"), grade = Get("GRADE"), size = Get("SIZE"), shape = Get("SHAPE");
                    var lengths = TeklaQuery.BulkDoubles(m, bars, "LENGTH");
                    var unmarked = Enumerable.Range(0, bars.Count).Where(i => Unnumbered(mark[i])).ToList();
                    var conflicts = RcChecks.MarkConflicts(bars.Select((x, i) => new RcChecks.MarkedObject
                    {
                        Mark = mark[i], Guid = x.obj.Identifier.GUID.ToString(), Length = lengths[i] ?? 0,
                        Key = grade[i] + ", " + size[i] + ", shape " + shape[i]
                    }), tolerance, Unnumbered);
                    r["checked_rebar"] = bars.Count;
                    counts["rebar_without_mark"] = unmarked.Count;
                    counts["rebar_mark_conflicts"] = conflicts.Count;
                    r["rebar_without_mark"] = new JArray(unmarked.Take(50).Select(i => new JObject
                    {
                        ["guid"] = bars[i].obj.Identifier.GUID.ToString(), ["mark"] = mark[i], ["size"] = size[i], ["part_guid"] = bars[i].row["guid"]?.DeepClone()
                    }));
                    r["rebar_mark_conflicts"] = new JArray(conflicts.Take(50));
                    if (unmarked.Count > 0) needNumbering = true;
                }

                if (checks.Contains("overlaps"))
                {
                    var overlaps = TeklaRc.Overlaps(parts, (double?)a["min_overlap_mm3"] ?? TeklaRc.DefaultMinOverlap, clock, Math.Max(5, (int?)a["wait_seconds"] ?? 55));
                    counts["overlapping_pairs"] = (int)overlaps["pair_count"];
                    counts["same_position_pairs"] = (int)overlaps["same_position_count"];
                    var pairs = (JArray)overlaps["pairs"];
                    overlaps["pairs"] = new JArray(pairs.Skip(offset).Take(limit));
                    r["overlaps"] = overlaps;
                }

                if (!upToDate || needNumbering)
                    r["advice"] = "Numbering is not up to date: run numbering in Tekla before creating assembly or single-part drawings or reports that use marks.";
                return r;
            });
        }

        // Tekla shows "(?)" in marks whose numbering is not up to date.
        internal static bool Unnumbered(string mark) => string.IsNullOrWhiteSpace(mark) || mark.Contains("?");

        /// <summary>
        /// args: guids or worker filter (default all parts), include_rebar, include_bolts (those of the checked parts), min_distance_mm, wait_seconds, offset, limit.
        /// Tekla clash-checks the objects selected in the model view, so the selection is replaced for the run and restored afterwards.
        /// </summary>
        public JObject Clash(JObject a)
        {
            var m = _session.RequireModel();
            var clock = Stopwatch.StartNew();
            return TeklaQuery.InGlobal(m, () =>
            {
                List<TSM.ModelObject> objs;
                if (a["guids"] is JArray g && g.Count > 0)
                {
                    var (found, missing) = TeklaQuery.Fetch(m, g);
                    if (missing.Count > 0) throw new TeklaException("invalid_arguments", "Objects not found: " + string.Join(", ", missing.Take(20)));
                    objs = found;
                }
                else objs = TeklaQuery.Filtered(m, a).Select(x => x.obj).ToList();
                var skipped = new JObject();
                if ((bool?)a["with_father_parts"] == true)
                {
                    // report M-11 (batch clash check): new rebar is checked against the part it is in; modifiers and other non-solid objects are left out
                    foreach (var grp in objs.Where(o => !IsSolid(o)).GroupBy(o => o.GetType().Name)) skipped[grp.Key] = grp.Count();
                    objs = objs.Where(IsSolid).ToList();
                    foreach (var f in objs.Select(TeklaQuery.FatherOf).Where(x => x != null).ToList())
                        if (!objs.Any(o => o.Identifier.GUID == f.Identifier.GUID)) objs.Add(f);
                }
                if (objs.Count == 0) throw new TeklaException("invalid_arguments", "No objects to check.");
                // Phase 15 test 2026-11-29: with too many bars the time limit does not help. Tekla keeps computing with the API blocked
                // (the slab alone, 10106 bars in a few sets, > 60 s), so the number of bars is limited before Tekla is asked.
                bool autoSplit = (bool?)a["auto_split"] ?? false;
                if (autoSplit && (bool?)a["with_neighbour_parts"] == true) throw new TeklaException("invalid_arguments", "auto_split cannot be combined with with_neighbour_parts (the rounds are grouped by touching parts already).");
                List<List<TSM.ModelObject>> rounds = null; JObject split = null;
                int bars;
                if (autoSplit) (rounds, bars, split) = Split(objs, (bool?)a["include_rebar"] ?? false, (bool?)a["include_bolts"] ?? false, TeklaText.MaxClashBars);
                else bars = AddChildren(objs, (bool?)a["include_rebar"] ?? false, (bool?)a["include_bolts"] ?? false, TeklaText.MaxClashBars,
                    "More than " + TeklaText.MaxClashBars + " bars to check (all bars of each rebar set count). Tekla can stop responding for minutes; nothing was started. " +
                    "Check fewer parts at a time (filter, bbox or guids), or set auto_split to check them in rounds. Rebar in a single part above the limit cannot be checked here.");
                // report M-11: Tekla checks only the selected objects against each other, so a batch's new objects need the parts around them.
                // With include_rebar the rebar in those boxes is added too (review 2026-12-06: a beam through a footing's bars was not reported); it counts against the bar limit.
                int neighbours = 0, neighbourRebar = 0;
                if ((bool?)a["with_neighbour_parts"] == true)
                {
                    bool withRebar = (bool?)a["include_rebar"] ?? false;
                    var seen = new HashSet<Guid>(objs.Select(o => o.Identifier.GUID));
                    foreach (var pt in objs.OfType<TSM.Part>().ToList())
                    {
                        var s = pt.GetSolid();
                        foreach (var n in TeklaQuery.Each(m.GetModelObjectSelector().GetObjectsByBoundingBox(s.MinimumPoint, s.MaximumPoint)))
                        {
                            var o = n is TSM.Part ? n : withRebar && (n is TSM.Reinforcement || n is TSM.RebarSet) ? (n as TSM.SingleRebar)?.GetRebarSet() ?? n : null;
                            if (o == null || !seen.Add(o.Identifier.GUID)) continue;
                            objs.Add(o);
                            if (o is TSM.Part) { neighbours++; continue; }
                            neighbourRebar++;
                            foreach (var bar in o is TSM.RebarSet set ? TeklaQuery.Each(set.GetReinforcements()).OfType<TSM.Reinforcement>() : new[] { (TSM.Reinforcement)o })
                                if ((bars += bar.GetNumberOfRebars()) > TeklaText.MaxClashBars)
                                    throw new TeklaException("invalid_arguments", "More than " + TeklaText.MaxClashBars + " bars to check with the rebar around the checked parts (all bars of each rebar set count). " +
                                        "Tekla can stop responding for minutes; nothing was started. Check fewer parts, or without with_neighbour_parts or include_rebar.");
                        }
                    }
                }
                if (rounds == null) rounds = new List<List<TSM.ModelObject>> { objs };
                var all = rounds.SelectMany(x => x).ToList();
                var checkedTypes = new JObject();
                foreach (var grp in all.GroupBy(o => o is TSM.Part ? "part" : o is TSM.RebarSet ? "rebar_set" : o is TSM.Reinforcement ? "rebar" : o is TSM.BoltGroup ? "bolt" : "other")) checkedTypes[grp.Key] = grp.Count();

                double minDistance = (double?)a["min_distance_mm"] ?? 0;
                int wait = Math.Max(5, (int?)a["wait_seconds"] ?? 55);
                int offset = (int?)a["offset"] ?? 0, limit = (int?)a["limit"] ?? 100;
                bool summaryOnly = (bool?)a["summary_only"] ?? false;

                var ui = new TSM.UI.ModelObjectSelector();
                var before = new ArrayList(TeklaQuery.Each(ui.GetSelectedObjects()).ToList());
                var list = new List<TSM.ClashCheckData>(); var keys = new HashSet<string>();
                int reported = 0, roundsRun = 0; bool finished = true;
                try
                {
                    foreach (var round in rounds)
                    {
                        double left = wait - clock.Elapsed.TotalSeconds;   // collecting the objects and earlier rounds took part of the time
                        if (roundsRun > 0 && left < 5) { finished = false; break; }
                        var got = RunRound(m, ui, round, minDistance, Math.Max(5, left), out bool done, out int n);
                        roundsRun++; reported += Math.Max(0, n);
                        // a pair in two rounds (a rebar set reached from two parts) is reported once
                        foreach (var c in got) if (keys.Add(TypeName(c.Type) + "|" + string.Join("|", new[] { c.Object1?.Identifier.ID ?? 0, c.Object2?.Identifier.ID ?? 0 }.OrderBy(x => x)))) list.Add(c);
                        if (!done) { finished = false; break; }
                    }
                }
                finally { ui.Select(before); }

                var rows = list.Select(c => ClashRow(m, c)).ToList();
                var byType = new JObject();
                foreach (var grp in list.GroupBy(c => TypeName(c.Type))) byType[grp.Key] = grp.Count();
                var r = new JObject
                {
                    ["checked_objects"] = all.Select(o => o.Identifier.GUID).Distinct().Count(),
                    ["checked_by_type"] = checkedTypes,
                    ["checked_bars"] = bars,
                    ["not_reported_by_tekla"] = new JArray(TeklaText.ClashGaps),
                    ["finished"] = finished,
                    ["clash_count"] = list.Count,
                    ["reported_by_tekla"] = reported,
                    ["min_distance_mm"] = minDistance,
                    ["by_type"] = byType,
                    ["summary"] = Summary(rows),
                    ["offset"] = offset
                };
                if (!summaryOnly) r["items"] = new JArray(rows.Skip(offset).Take(limit));
                if (split != null) { split["rounds_run"] = roundsRun; r["auto_split"] = split; }
                if (skipped.Count > 0) r["skipped_types"] = skipped;
                if ((bool?)a["with_neighbour_parts"] == true) { r["neighbour_parts_added"] = neighbours; if ((bool?)a["include_rebar"] == true) r["neighbour_rebar_added"] = neighbourRebar; }
                if (!finished) r["warning"] = "Clash check did not finish within " + wait + " s (" + roundsRun + " of " + rounds.Count + " round(s) run) and was stopped; results are partial. Check fewer objects or raise teklaTimeoutSeconds.";
                return r;
            });
        }

        /// <summary>
        /// Adds the rebar and/or bolts of the parts in the list and returns the number of bars (tooMany = error above maxBars). Bars of a rebar set are added
        /// as their set: both give the same clashes (spike S15), and Tekla then checks all bars of the set, also those in other parts.
        /// </summary>
        internal static int AddChildren(List<TSM.ModelObject> objs, bool rebar, bool bolts, int maxBars, string tooMany)
        {
            var seen = new HashSet<Guid>(objs.Select(o => o.Identifier.GUID));
            int bars = 0;
            void Count(TSM.ModelObject o)
            {
                var found = o is TSM.RebarSet set ? TeklaQuery.Each(set.GetReinforcements()).OfType<TSM.Reinforcement>() : new[] { o }.OfType<TSM.Reinforcement>();
                foreach (var r in found)
                    if ((bars += r.GetNumberOfRebars()) > maxBars) throw new TeklaException("invalid_arguments", tooMany);
            }
            void Add(TSM.ModelObject o) { if (o != null && seen.Add(o.Identifier.GUID)) { objs.Add(o); Count(o); } }

            foreach (var o in objs) Count(o);   // rebar chosen by guids or types counts too
            foreach (var p in objs.OfType<TSM.Part>().ToList())
            {
                if (rebar) foreach (var b in TeklaQuery.Each(p.GetReinforcements())) Add((b as TSM.SingleRebar)?.GetRebarSet() ?? b);
                if (bolts) foreach (var b in TeklaQuery.Each(p.GetBolts())) Add(b);
            }
            return bars;
        }

        /// <summary>One Tekla clash check of the given objects (they are selected for it; the caller restores the selection).</summary>
        private static List<TSM.ClashCheckData> RunRound(TSM.Model m, TSM.UI.ModelObjectSelector ui, List<TSM.ModelObject> objs, double minDistance, double seconds, out bool finished, out int reported)
        {
            var clashes = new List<TSM.ClashCheckData>();
            int n = -1;
            var done = new ManualResetEventSlim(false);
            var events = new TSM.Events();
            events.ClashDetected += d => { lock (clashes) clashes.Add(d); };
            events.ClashCheckDone += k => { n = k; done.Set(); };
            events.Register();
            try
            {
                if (!ui.Select(new ArrayList(objs))) throw new TeklaException("tekla_error", "Tekla refused to select the objects for the clash check.");
                if (!m.GetClashCheckHandler().RunClashCheckWithOptions(false, false, minDistance, true))
                    throw new TeklaException("tekla_error", "Tekla refused to start the clash check.");
                finished = done.Wait(TimeSpan.FromSeconds(seconds));
                if (!finished) m.GetClashCheckHandler().StopClashCheck();
            }
            finally { events.UnRegister(); }
            reported = n;
            lock (clashes) return clashes.ToList();
        }

        /// <summary>
        /// Report 0.4.5 item 5 (auto_split): one unit per part (the part, its rebar as sets, its bolts) and per other given object, packed into rounds of at most maxBars
        /// with touching parts kept together where possible (ClashRounds.Pack). Touching part pairs in different rounds are listed: their objects were not checked against each other.
        /// </summary>
        private static (List<List<TSM.ModelObject>> rounds, int bars, JObject info) Split(List<TSM.ModelObject> objs, bool rebar, bool bolts, int maxBars)
        {
            var seen = new HashSet<Guid>();
            var units = new List<(List<TSM.ModelObject> objs, int bars, TSM.Part part)>();
            int BarsOf(TSM.ModelObject o) => (o is TSM.RebarSet set ? TeklaQuery.Each(set.GetReinforcements()).OfType<TSM.Reinforcement>() : new[] { o }.OfType<TSM.Reinforcement>()).Sum(x => x.GetNumberOfRebars());
            foreach (var p in objs.OfType<TSM.Part>())
            {
                if (!seen.Add(p.Identifier.GUID)) continue;
                var u = new List<TSM.ModelObject> { p };
                if (rebar) foreach (var b in TeklaQuery.Each(p.GetReinforcements())) { var o = (b as TSM.SingleRebar)?.GetRebarSet() ?? b; if (seen.Add(o.Identifier.GUID)) u.Add(o); }
                if (bolts) foreach (var b in TeklaQuery.Each(p.GetBolts())) if (seen.Add(b.Identifier.GUID)) u.Add(b);
                units.Add((u, u.Sum(BarsOf), p));
            }
            foreach (var o in objs.Where(o => !(o is TSM.Part))) if (seen.Add(o.Identifier.GUID)) units.Add((new List<TSM.ModelObject> { o }, BarsOf(o), null));
            var big = units.Where(u => u.bars > maxBars).ToList();
            if (big.Count > 0) throw new TeklaException("invalid_arguments", big.Count + " part(s) or object(s) alone have more than " + maxBars + " bars (e.g. " + big[0].objs[0].Identifier.GUID + ": " + big[0].bars +
                " bars); Tekla can stop responding for minutes, so they cannot be checked here. Nothing was started.");
            var boxes = units.Select(u => u.part == null ? null : TeklaWrite.Box(u.part)).ToList();
            const double tol = 1;   // mm: parts that only touch count as touching
            var touching = new List<(int, int)>();
            for (int i = 0; i < units.Count; i++)
                for (int j = i + 1; j < units.Count; j++)
                {
                    var a = boxes[i]; var b = boxes[j];
                    if (a != null && b != null && a.Value.min.X <= b.Value.max.X + tol && b.Value.min.X <= a.Value.max.X + tol && a.Value.min.Y <= b.Value.max.Y + tol &&
                        b.Value.min.Y <= a.Value.max.Y + tol && a.Value.min.Z <= b.Value.max.Z + tol && b.Value.min.Z <= a.Value.max.Z + tol) touching.Add((i, j));
                }
            var round = ClashRounds.Pack(units.Select(u => u.bars).ToList(), touching, maxBars);
            int count = round.Length == 0 ? 0 : round.Max() + 1;
            var rounds = Enumerable.Range(0, count).Select(k => units.Where((u, i) => round[i] == k).SelectMany(u => u.objs).ToList()).ToList();
            var apart = touching.Where(t => round[t.Item1] != round[t.Item2]).ToList();
            var info = new JObject
            {
                ["rounds"] = count,
                ["bars_per_round"] = new JArray(Enumerable.Range(0, count).Select(k => units.Where((u, i) => round[i] == k).Sum(u => u.bars))),
                ["touching_pairs_in_different_rounds"] = apart.Count,
                ["pairs_not_checked_together"] = new JArray(apart.Take(50).Select(t => new JArray(units[t.Item1].part.Identifier.GUID.ToString(), units[t.Item2].part.Identifier.GUID.ToString()))),
                ["method"] = "One unit per part (with its rebar sets and bolts); units are packed into rounds of at most " + maxBars + " bars in breadth-first order over touching bounding boxes (1 mm), so touching parts share a round where they fit. " +
                             "Objects of touching parts in different rounds were not checked against each other (pairs_not_checked_together, first 50): check those pairs with guids."
            };
            return (rounds, units.Sum(u => u.bars), info);
        }

        private static JObject Summary(List<JObject> rows) => new JObject
        {
            ["same_father"] = rows.Count(x => (bool?)x["same_father"] == true),
            ["different_father"] = rows.Count(x => (bool?)x["same_father"] == false),
            ["by_pair"] = ClashRounds.ByPair(rows)
        };

        private static bool IsSolid(TSM.ModelObject o) => o is TSM.Part || o is TSM.Reinforcement || o is TSM.RebarSet || o is TSM.BoltGroup;


        private static JObject ClashRow(TSM.Model m, TSM.ClashCheckData c)
        {
            // Event objects carry only the identifier (name read back as the default "BEAM"): load them before reading fields.
            var o1 = c.Object1 == null ? null : m.SelectModelObject(c.Object1.Identifier);
            var o2 = c.Object2 == null ? null : m.SelectModelObject(c.Object2.Identifier);
            // Tested 2026-11-26 on two crossing beams: Overlap = 0 and GetIntersectionBoundingBoxes returns an empty list,
            // so no clash size is reported; tekla_overlap is Tekla's raw value (no documented unit).
            var f1 = o1 == null ? null : TeklaQuery.FatherOf(o1); var f2 = o2 == null ? null : TeklaQuery.FatherOf(o2);
            return new JObject
            {
                ["type"] = TypeName(c.Type),
                ["tekla_overlap"] = c.Overlap,
                ["object1"] = o1 == null ? null : TeklaQuery.Brief(o1),
                ["object2"] = o2 == null ? null : TeklaQuery.Brief(o2),
                ["same_father"] = f1 == null || f2 == null ? null : (JToken)(f1.Identifier.GUID == f2.Identifier.GUID)   // report 0.4.5 item 5: both in one part (e.g. main bars x stirrups)
            };
        }

        private static string TypeName(TSM.ClashCheckData.ClashTypeEnum t) => t.ToString().Replace("CLASH_TYPE_", "").ToLowerInvariant();
    }
}

