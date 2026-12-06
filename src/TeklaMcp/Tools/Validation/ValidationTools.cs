using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using TeklaMcp.Tekla;
using S = TeklaMcp.Core.SchemaBuilder;

namespace TeklaMcp.Tools.Validation
{
    /// <summary>Phase 4 read-only validation tools (PLAN §4 "Validation", decision D11).</summary>
    internal static class ValidationTools
    {
        public static IEnumerable<ITool> Create(TeklaWorker w, Settings settings)
        {
            JObject Paging(int max, int def) => new JObject
            {
                ["offset"] = S.Integer("Items to skip (paging). Default 0.", 0),
                ["limit"] = S.Integer("Max items to return, 1-" + max + ". Default " + def + ".", 1, max)
            };

            int wait = System.Math.Max(5, settings.TeklaTimeoutSeconds - 5);
            yield return new WorkerTool(w, "tekla_validate_model", "Validate marks, overlaps and assemblies",
                "Check numbering and assemblies of filtered parts (default: all parts): parts whose numbering is not up to date, " +
                "parts without an assembly mark or part mark (Tekla shows \"(?)\"), and model-wide assemblies without a main part. " +
                "Returns counts and a page of the parts with issues. Read-only; does not run numbering. Extra checks on the same parts (checks, default all): " +
                "marks = part marks used by parts with a different profile, material or length; rebar = rebar of the parts without a mark, and rebar marks used by bars with a different grade, size, shape or length " +
                "(bending dimensions are not compared; slowest check); overlaps = overlapping part pairs with their volume, calculated from the solids, also for cast-in-place parts that the clash check does not report " +
                "(same_position = same profile, bounding box and volume; only pairs within the filtered parts; overlaps.complete = false when the time limit of " + wait + " s was reached). " +
                "Curved, sloped or opened parts have not been checked. expected_cast_unit_type reports concrete parts with another cast unit type.",
                S.Object(ObjectFilter.Merge(ObjectFilter.Properties(), ObjectFilter.Merge(Paging(500, 50), new JObject
                {
                    ["checks"] = S.Array(S.String("Check", new[] { "marks", "rebar", "overlaps" }), "Extra checks to run. Default all; [] = only numbering, assemblies and cast unit type."),
                    ["expected_cast_unit_type"] = S.String("Cast unit type the filtered concrete parts should have. Default: not checked.", new[] { "cast_in_place", "precast" }),
                    ["length_tolerance_mm"] = S.Number("Allowed length difference within one mark, mm. Default 1.", 0),
                    ["min_overlap_mm3"] = S.Number("Ignore overlaps smaller than this volume in mm3. Default 1000 (1 cm3).", 1)
                }))),
                "validate",
                a =>
                {
                    var r = ObjectFilter.Merge(ObjectFilter.ToWorker(a), new JObject { ["offset"] = (int?)a["offset"] ?? 0, ["limit"] = (int?)a["limit"] ?? 50, ["wait_seconds"] = wait });
                    foreach (var k in new[] { "checks", "expected_cast_unit_type", "length_tolerance_mm", "min_overlap_mm3" }) if (a[k] != null) r[k] = a[k].DeepClone();
                    return r;
                },
                r => "Checked " + r["checked_parts"] + " part(s): " + r["total_issues"] + " with issues (numbering not up to date " + r["counts"]["numbering_not_up_to_date"] +
                     ", no assembly mark " + r["counts"]["no_assembly_mark"] + ", no part mark " + r["counts"]["no_part_mark"] +
                     "); assemblies without main part: " + r["counts"]["assemblies_without_main_part"] + ". Numbering up to date: " + ((bool)r["numbering_up_to_date_all"] ? "yes" : "no") + "." + ExtraCounts(r));

            yield return new WorkerTool(w, "tekla_clash_check", "Clash check",
                "Run Tekla's clash check between the given objects (guids, or a filter; default: all parts). include_rebar / include_bolts add the rebar and bolts of those parts " +
                "(rebar set bars are reported as their rebar set; more than " + TeklaText.MaxClashBars + " bars in one call, counting all bars of each set, are refused, because Tekla can stop responding for minutes). NOT reported by Tekla: overlapping parts that are both cast-in-place with the same material " +
                "(seen with pour management on; use tekla_validate_model overlaps), and rebar that enters a concrete part other than its own. So 0 clashes does not prove that nothing overlaps. " +
                "Returns each clash with type (clash, cutthrough, isinside, exactmatch, mindistance, ...), both objects and same_father (both in one part; no clash size: the API does not provide it), " +
                "and summary.by_pair: clash counts per pair of object type/class/name (e.g. main bars x stirrups of the same part). " +
                "min_distance_mm > 0 also reports objects closer than that distance. Tekla checks the objects selected in the model view, " +
                "so the selection is replaced during the run and restored afterwards. The model is not changed. The run is stopped after " + wait +
                " s (settings.json teklaTimeoutSeconds - 5); then results are partial.",
                S.Object(ObjectFilter.Merge(ObjectFilter.Properties(), ObjectFilter.Merge(Paging(500, 100), new JObject
                {
                    ["guids"] = S.Array(S.String("GUID"), "Objects to check (instead of a filter)."),
                    ["include_rebar"] = S.Boolean("Also check the rebar of the parts. Default false."),
                    ["include_bolts"] = S.Boolean("Also check the bolts of the parts. Default false."),
                    ["with_father_parts"] = S.Boolean("Also check the parts the given rebar is in (with include_rebar: all their rebar too); objects that are not parts, rebar or bolts (e.g. rebar modifiers) are left out. Default false."),
                    ["with_neighbour_parts"] = S.Boolean("Also check the parts whose bounding box touches a checked part (Tekla checks only the selected objects against each other). With include_rebar, the rebar whose box touches a checked part is added too and counts against the bar limit; bolts are not added. Default false."),
                    ["min_distance_mm"] = S.Number("Minimum clearance in mm; 0 = report only real clashes. Default 0.", 0),
                    ["auto_split"] = S.Boolean("Above " + TeklaText.MaxClashBars + " bars, check in rounds of at most " + TeklaText.MaxClashBars + " bars instead of refusing: one part with its rebar and bolts per unit, touching parts in the same round where they fit; " +
                                               "auto_split.pairs_not_checked_together lists touching parts that landed in different rounds. Rounds stop at the time limit (finished false). Not with with_neighbour_parts. Default false."),
                    ["summary_only"] = S.Boolean("Return only the counts and summary (by_pair), without items. Default false.")
                }))),
                "clash",
                a =>
                {
                    var r = ObjectFilter.Merge(ObjectFilter.ToWorker(a), new JObject
                    {
                        ["offset"] = (int?)a["offset"] ?? 0, ["limit"] = (int?)a["limit"] ?? 100,
                        ["min_distance_mm"] = (double?)a["min_distance_mm"] ?? 0, ["wait_seconds"] = wait,
                        ["include_rebar"] = (bool?)a["include_rebar"] ?? false, ["include_bolts"] = (bool?)a["include_bolts"] ?? false,
                        ["with_father_parts"] = (bool?)a["with_father_parts"] ?? false, ["with_neighbour_parts"] = (bool?)a["with_neighbour_parts"] ?? false,
                        ["auto_split"] = (bool?)a["auto_split"] ?? false, ["summary_only"] = (bool?)a["summary_only"] ?? false
                    });
                    if (a["guids"] != null) r["guids"] = a["guids"].DeepClone();
                    return r;
                },
                r => "Clash check of " + r["checked_objects"] + " object(s)" + (r["auto_split"] != null ? " in " + r["auto_split"]["rounds_run"] + " of " + r["auto_split"]["rounds"] + " round(s)" : "") + ": " + r["clash_count"] + " clash(es)" +
                     ((bool)r["finished"] ? "." : " (STOPPED: time limit, results partial).") + " Some overlaps are never reported by Tekla (see not_reported_by_tekla).");
        }

        private static string ExtraCounts(JObject r)
        {
            string s = "";
            foreach (var (key, label) in new[] { ("part_mark_conflicts", "part mark conflicts"), ("rebar_without_mark", "rebar without a mark"), ("rebar_mark_conflicts", "rebar mark conflicts"),
                                                 ("overlapping_pairs", "overlapping pairs"), ("same_position_pairs", "pairs at the same position"), ("cast_unit_type_differs", "concrete parts with another cast unit type") })
                if (r["counts"][key] != null) s += " " + label + ": " + r["counts"][key] + ".";
            if ((bool?)r["overlaps"]?["complete"] == false) s += " OVERLAP CHECK NOT COMPLETE (time limit).";
            if ((int?)r["overlaps"]?["failed_count"] > 0) s += " Overlap check failed for " + r["overlaps"]["failed_count"] + " part(s)/pair(s).";
            return s;
        }
    }
}

