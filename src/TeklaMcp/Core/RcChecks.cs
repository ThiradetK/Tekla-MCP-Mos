using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TeklaMcp.Core
{
    /// <summary>Phase 15 calculations without Tekla types: mark conflicts, floors by level, overlap volume check.</summary>
    internal static class RcChecks
    {
        internal sealed class MarkedObject
        {
            public string Mark, Guid;
            /// <summary>Everything except the length that must be equal for one mark (profile/material or grade/size/shape).</summary>
            public string Key;
            public double Length;
        }

        /// <summary>Marks used by objects that differ in Key, or in length by more than the tolerance. Objects without a mark are ignored.</summary>
        public static List<JObject> MarkConflicts(IEnumerable<MarkedObject> objects, double lengthTolerance, Func<string, bool> unmarked)
        {
            var result = new List<JObject>();
            foreach (var g in objects.Where(x => !unmarked(x.Mark)).GroupBy(x => x.Mark, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (g.Select(x => x.Key).Distinct().Count() == 1 && g.Max(x => x.Length) - g.Min(x => x.Length) <= lengthTolerance) continue;
                result.Add(new JObject
                {
                    ["mark"] = g.Key,
                    ["object_count"] = g.Count(),
                    ["variants"] = new JArray(g.GroupBy(x => x.Key + "\u001f" + Math.Round(x.Length)).Take(10).Select(v => new JObject
                    {
                        ["properties"] = v.First().Key, ["length_mm"] = Math.Round(v.First().Length, 1), ["count"] = v.Count(), ["sample_guid"] = v.First().Guid
                    }))
                });
            }
            return result;
        }

        internal sealed class Floor { public string Name; public double Min, Max; }

        public const string NoFloor = "(no floor)", NotAPart = "(not a part)";

        /// <summary>Reads [{name, min_mm, max_mm}]. Throws ArgumentException for empty/duplicate names, min >= max and overlapping ranges.</summary>
        public static List<Floor> ParseFloors(JArray floors)
        {
            var list = floors.OfType<JObject>().Select(f => new Floor { Name = ((string)f["name"] ?? "").Trim(), Min = (double)f["min_mm"], Max = (double)f["max_mm"] }).ToList();
            if (list.Count == 0) throw new ArgumentException("floors is empty.");
            foreach (var f in list)
            {
                if (f.Name.Length == 0) throw new ArgumentException("Every floor needs a name.");
                if (f.Min >= f.Max) throw new ArgumentException("Floor '" + f.Name + "': min_mm must be less than max_mm.");
            }
            if (list.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != list.Count) throw new ArgumentException("Floor names must be different.");
            var sorted = list.OrderBy(f => f.Min).ToList();
            for (int i = 1; i < sorted.Count; i++)
                if (sorted[i].Min < sorted[i - 1].Max) throw new ArgumentException("Floors '" + sorted[i - 1].Name + "' and '" + sorted[i].Name + "' overlap.");
            return list;
        }

        /// <summary>Floor with min &lt;= top &lt; max. The level is rounded to 0.1 mm first, so 2999.9999 counts as 3000.</summary>
        public static string FloorOf(double? topMm, IEnumerable<Floor> floors)
        {
            if (topMm == null) return NotAPart;
            double top = Math.Round(topMm.Value, 1);
            return floors.FirstOrDefault(f => f.Min <= top && top < f.Max)?.Name ?? NoFloor;
        }

        /// <summary>
        /// Overlap volume of A with B from V(A) and the volume left after cutting A with B. Null = the solid cut cannot be trusted:
        /// nothing is left although A is not inside B's bounding box, or the overlap is negative or larger than the bounding box overlap.
        /// </summary>
        public static double? OverlapVolume(double volumeA, double left, int shells, double boxOverlap, bool aInsideBoxOfB)
        {
            if (shells == 0 && !aInsideBoxOfB) return null;
            double v = volumeA - left, tolerance = Math.Max(1000, 0.001 * volumeA);
            if (double.IsNaN(v) || v < -tolerance || v > boxOverlap + tolerance) return null;
            return Math.Max(0, v);
        }
    }
}
