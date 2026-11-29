using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using Tekla.Structures.Solid;
using T3D = Tekla.Structures.Geometry3d;
using TSM = Tekla.Structures.Model;

namespace TeklaMcp.Tekla
{
    /// <summary>
    /// Phase 15 (read-only): reinforced concrete quantities, overlapping parts, rebar schedule. Facts from spikes S15 and S15b (2026-11-29):
    /// - A part's AREA_FORM_* follows the part's own axes (wrong for slabs and footings); AREA_PGZ/NGZ and AREA_PGX/NGX/PGY/NGY match the solid faces.
    /// - Tekla's clash check does not report overlapping parts that are both cast-in-place with the same material, so overlaps come from solids.
    /// - Solid.MinimumPoint/MaximumPoint are slow: read them once per part.
    /// </summary>
    internal sealed class TeklaRc
    {
        private readonly TeklaSession _session;
        public TeklaRc(TeklaSession session) { _session = session; }

        /// <summary>1 cm3: smaller overlaps are ignored unless the caller gives another value.</summary>
        internal const double DefaultMinOverlap = 1000;

        // ================= quantities =================

        private static readonly string[] SideProps = { "AREA_PGX", "AREA_NGX", "AREA_PGY", "AREA_NGY" };

        /// <summary>Adds concrete volume, formwork faces and rebar (bars of the part) to part rows. Returns the concrete parts.</summary>
        internal static List<(JObject row, TSM.ModelObject obj)> AddQuantities(TSM.Model m, List<(JObject row, TSM.ModelObject obj)> items, out int withoutFormwork)
        {
            var parts = items.Where(x => x.obj is TSM.Part).ToList();
            var types = TeklaQuery.BulkStrings(m, parts, "MATERIAL_TYPE");
            var concrete = parts.Where((x, i) => types[i] == "CONCRETE").ToList();
            var top = TeklaQuery.BulkDoubles(m, concrete, "AREA_PGZ");
            var bottom = TeklaQuery.BulkDoubles(m, concrete, "AREA_NGZ");
            var sides = SideProps.Select(p => TeklaQuery.BulkDoubles(m, concrete, p)).ToList();
            withoutFormwork = 0;
            for (int i = 0; i < concrete.Count; i++)
            {
                var row = concrete[i].row;
                row["concrete_volume_mm3"] = row["volume_mm3"]?.DeepClone();
                if (top[i] == null || bottom[i] == null || sides.Any(s => s[i] == null)) { withoutFormwork++; continue; }
                row["formwork_top_mm2"] = Math.Round(top[i].Value, 1);
                row["formwork_bottom_mm2"] = Math.Round(bottom[i].Value, 1);
                row["formwork_side_mm2"] = Math.Round(sides.Sum(s => s[i].Value), 1);
            }

            var bars = BarsOf(parts);
            var weights = TeklaQuery.BulkDoubles(m, bars.Select(b => (b.part, b.bar)).ToList(), "WEIGHT_TOTAL");
            for (int i = 0; i < bars.Count; i++)
            {
                var row = bars[i].part;
                row["rebar_bar_count"] = ((long?)row["rebar_bar_count"] ?? 0) + ((TSM.Reinforcement)bars[i].bar).GetNumberOfRebars();
                row["rebar_weight_kg"] = ((double?)row["rebar_weight_kg"] ?? 0) + (weights[i] ?? 0);
            }
            return concrete;
        }

        /// <summary>Reinforcement of the parts (bars of rebar sets included), each object once, with the row of its part.</summary>
        internal static List<(JObject part, TSM.ModelObject bar)> BarsOf(IEnumerable<(JObject row, TSM.ModelObject obj)> parts)
        {
            var seen = new HashSet<Guid>(); var list = new List<(JObject, TSM.ModelObject)>();
            foreach (var (row, obj) in parts)
                if (obj is TSM.Part p)
                    foreach (var r in TeklaQuery.Each(p.GetReinforcements()))
                        if (r is TSM.Reinforcement && seen.Add(r.Identifier.GUID)) list.Add((row, r));
            return list;
        }

        // ================= overlaps =================

        private sealed class Body
        {
            public JObject Row; public TSM.Solid Solid; public T3D.Point Min, Max; public double Volume;
        }

        /// <summary>Overlapping part pairs from solids. Stops when the clock passes maxSeconds (complete = false).</summary>
        internal static JObject Overlaps(List<(JObject row, TSM.ModelObject obj)> parts, double minVolume, Stopwatch clock, int maxSeconds)
        {
            var bodies = new List<Body>(); var failed = new JArray(); int failedCount = 0; bool complete = true;
            void Fail(string what) { if (failedCount++ < 20) failed.Add(what); }
            bool Late() => clock.Elapsed.TotalSeconds > maxSeconds;

            foreach (var (row, obj) in parts)
            {
                if (!(obj is TSM.Part p)) continue;
                if (Late()) { complete = false; break; }
                TSM.Solid s = null;
                try { s = p.GetSolid(); } catch (Exception ex) { Log.Warn("overlap: GetSolid " + row["guid"] + ": " + ex.Message); }
                if (s == null) { Fail((string)row["guid"] + ": no solid"); continue; }
                bodies.Add(new Body { Row = row, Solid = s, Min = s.MinimumPoint, Max = s.MaximumPoint, Volume = Volume(s.GetFaceEnumerator(), s.MinimumPoint) });
            }
            bodies = bodies.OrderBy(b => b.Min.X).ToList();   // sweep along x: no need to look past a body's max x

            var pairs = new List<JObject>(); int checkedPairs = 0;
            for (int i = 0; i < bodies.Count && complete; i++)
                for (int j = i + 1; j < bodies.Count && bodies[j].Min.X < bodies[i].Max.X; j++)
                {
                    Body a = bodies[i], b = bodies[j];
                    double box = BoxOverlap(a, b);
                    if (box < minVolume) continue;
                    if (Late()) { complete = false; break; }
                    checkedPairs++;
                    if (a.Volume > b.Volume) { var t = a; a = b; b = t; }   // cut the smaller part
                    bool same = SamePlace(a, b);
                    double? v = null;
                    try
                    {
                        double left = 0; int shells = 0;
                        var e = a.Solid.GetCutPart(b.Solid);   // returns what is LEFT of a
                        while (e.MoveNext()) if (e.Current is Shell s) { shells++; left += Volume(s.GetFaceEnumerator(), a.Min); }
                        v = RcChecks.OverlapVolume(a.Volume, left, shells, box, Inside(a, b));
                    }
                    catch (Exception ex) { Log.Warn("overlap: " + a.Row["guid"] + " x " + b.Row["guid"] + ": " + ex.Message); }
                    if (v == null) Fail(a.Row["guid"] + " x " + b.Row["guid"] + ": the solid cut gave no usable result");
                    if (!same && !(v >= minVolume)) continue;
                    pairs.Add(new JObject
                    {
                        ["object1"] = Short(a.Row), ["object2"] = Short(b.Row),
                        ["overlap_volume_mm3"] = v == null ? null : (JToken)Math.Round(v.Value, 1), ["same_position"] = same
                    });
                }

            pairs = pairs.OrderByDescending(p => (bool)p["same_position"]).ThenByDescending(p => (double?)p["overlap_volume_mm3"] ?? 0).ToList();
            var byName = pairs.GroupBy(p => string.Join(" x ", new[] { (string)p["object1"]["name"], (string)p["object2"]["name"] }.OrderBy(n => n, StringComparer.Ordinal)));
            return new JObject
            {
                ["complete"] = complete,
                ["checked_parts"] = bodies.Count,
                ["checked_pairs"] = checkedPairs,
                ["pair_count"] = pairs.Count,
                ["same_position_count"] = pairs.Count(p => (bool)p["same_position"]),
                ["sum_of_pair_overlaps_mm3"] = Math.Round(pairs.Sum(p => (double?)p["overlap_volume_mm3"] ?? 0), 1),
                ["min_overlap_mm3"] = minVolume,
                ["by_name"] = new JArray(byName.OrderByDescending(g => g.Count()).Take(50).Select(g => new JObject
                {
                    ["names"] = g.Key, ["pair_count"] = g.Count(), ["overlap_volume_mm3"] = Math.Round(g.Sum(p => (double?)p["overlap_volume_mm3"] ?? 0), 1)
                })),
                ["failed_count"] = failedCount,
                ["failed"] = failed,
                ["pairs"] = new JArray(pairs)
            };
        }

        private static JObject Short(JObject row)
        {
            var r = new JObject();
            foreach (var k in new[] { "guid", "name", "profile", "material", "part_pos", "cast_unit_type" }) r[k] = row[k]?.DeepClone();
            return r;
        }

        private static double BoxOverlap(Body a, Body b)
        {
            double Side(double a0, double a1, double b0, double b1) => Math.Max(0, Math.Min(a1, b1) - Math.Max(a0, b0));
            return Side(a.Min.X, a.Max.X, b.Min.X, b.Max.X) * Side(a.Min.Y, a.Max.Y, b.Min.Y, b.Max.Y) * Side(a.Min.Z, a.Max.Z, b.Min.Z, b.Max.Z);
        }

        private static bool Inside(Body a, Body b) =>
            a.Min.X >= b.Min.X - 1 && a.Min.Y >= b.Min.Y - 1 && a.Min.Z >= b.Min.Z - 1 && a.Max.X <= b.Max.X + 1 && a.Max.Y <= b.Max.Y + 1 && a.Max.Z <= b.Max.Z + 1;

        /// <summary>Same profile, bounding box (1 mm) and volume (0.1 %).</summary>
        private static bool SamePlace(Body a, Body b) =>
            (string)a.Row["profile"] == (string)b.Row["profile"] && Inside(a, b) && Inside(b, a) && Math.Abs(a.Volume - b.Volume) <= 0.001 * b.Volume;

        /// <summary>Volume inside the faces (divergence theorem). Coordinates are taken relative to "at" to keep the numbers small.</summary>
        private static double Volume(FaceEnumerator faces, T3D.Point at)
        {
            double v = 0;
            while (faces.MoveNext())
            {
                var n = faces.Current.Normal; double len = Math.Sqrt(n.X * n.X + n.Y * n.Y + n.Z * n.Z);
                if (len < 1e-9) continue;
                double nx = n.X / len, ny = n.Y / len, nz = n.Z / len, area = 0, height = 0; bool outer = true;
                var loops = faces.Current.GetLoopEnumerator();
                while (loops.MoveNext())
                {
                    var p = new List<T3D.Point>(); var ve = loops.Current.GetVertexEnumerator();
                    while (ve.MoveNext()) p.Add(new T3D.Point(ve.Current.X - at.X, ve.Current.Y - at.Y, ve.Current.Z - at.Z));
                    if (p.Count < 3) continue;
                    double sx = 0, sy = 0, sz = 0;
                    for (int i = 1; i + 1 < p.Count; i++)
                    {
                        double ax = p[i].X - p[0].X, ay = p[i].Y - p[0].Y, az = p[i].Z - p[0].Z, bx = p[i + 1].X - p[0].X, by = p[i + 1].Y - p[0].Y, bz = p[i + 1].Z - p[0].Z;
                        sx += ay * bz - az * by; sy += az * bx - ax * bz; sz += ax * by - ay * bx;
                    }
                    double loopArea = Math.Abs(sx * nx + sy * ny + sz * nz) / 2;
                    if (outer) { area = loopArea; height = p[0].X * nx + p[0].Y * ny + p[0].Z * nz; outer = false; }   // first loop = outer boundary
                    else area -= loopArea;
                }
                v += area * height / 3;
            }
            return v;
        }

        // ================= rebar schedule =================

        private static readonly string[] Dims = { "DIM_A", "DIM_B", "DIM_C", "DIM_D", "DIM_E", "DIM_F", "DIM_G", "DIM_H1", "DIM_H2", "DIM_I", "DIM_J", "DIM_K1", "DIM_K2", "DIM_O", "DIM_R", "DIM_TD", "DIM_X", "DIM_Y" };

        /// <summary>args: worker filter (types = rebar). One row per mark, properties, bar length and father part mark.</summary>
        public JObject Schedule(JObject a)
        {
            var m = _session.RequireModel();
            return TeklaQuery.InGlobal(m, () =>
            {
                var bars = TeklaQuery.Filtered(m, a).Where(x => x.obj is TSM.Reinforcement).ToList();
                TeklaQuery.AddQuantitiesBulk(m, bars);
                string[] Get(string prop) => TeklaQuery.BulkStrings(m, bars, prop);
                string[] mark = Get("REBAR_POS"), shape = Get("SHAPE"), partPos = Get("PART.PART_POS"), partName = Get("PART.NAME");

                var rows = new List<JObject>();
                var dims = new Dictionary<string, JObject>();   // one read per mark, properties and length: 31 properties on every bar took 32 s
                foreach (var g in Enumerable.Range(0, bars.Count).GroupBy(i => string.Join("\u001f", Type(i), partPos[i], partName[i])))
                {
                    int first = g.First(); string type = Type(first);
                    if (!dims.TryGetValue(type, out var d)) dims[type] = d = ReadDims(bars[first].obj);
                    double? one = (double?)bars[first].row["bar_length_mm"];
                    double lengths = g.Sum(i => (double?)bars[i].row["length_mm"] ?? 0); long count = g.Sum(i => (long?)bars[i].row["number_of_bars"] ?? 0);
                    var notes = new List<string>();
                    if (d.Count == 0) notes.Add("Tekla gives no bending dimensions for this shape.");
                    if (one != null && Math.Abs(lengths - one.Value * count) > 1) notes.Add("Bars differ in length; bar_length_mm and the dimensions are Tekla's single values.");
                    var row = new JObject
                    {
                        ["rebar_mark"] = mark[first], ["grade"] = bars[first].row["material"]?.DeepClone(), ["size"] = bars[first].row["profile"]?.DeepClone(), ["shape"] = shape[first],
                        ["number_of_bars"] = count, ["bar_length_mm"] = one, ["total_length_mm"] = Math.Round(lengths, 1),
                        ["total_weight_kg"] = Math.Round(g.Sum(i => (double?)bars[i].row["weight_kg"] ?? 0), 4),
                        ["part_mark"] = partPos[first], ["part_name"] = partName[first],
                        ["part_count"] = g.Select(i => (string)bars[i].row["father_guid"]).Where(x => x != null).Distinct().Count(),
                        ["note"] = string.Join(" ", notes)
                    };
                    foreach (var x in d.Properties()) row[x.Name] = x.Value.DeepClone();
                    rows.Add(row);
                }
                string Type(int i) => string.Join("\u001f", mark[i], (string)bars[i].row["material"], (string)bars[i].row["profile"], shape[i], Math.Round((double?)bars[i].row["bar_length_mm"] ?? 0, 1));

                var used = Dims.Select(x => x.ToLowerInvariant() + "_mm").Where(n => rows.Any(r => r[n] != null)).ToList();
                return new JObject
                {
                    ["bar_objects"] = bars.Count,
                    ["columns"] = new JArray(new[] { "rebar_mark", "grade", "size", "shape" }.Concat(used).Concat(new[] { "number_of_bars", "bar_length_mm", "total_length_mm", "total_weight_kg", "part_mark", "part_name", "part_count", "note" })),
                    ["rows"] = new JArray(rows.OrderBy(r => (string)r["part_mark"], StringComparer.OrdinalIgnoreCase).ThenBy(r => (string)r["rebar_mark"], StringComparer.OrdinalIgnoreCase))
                };
            });
        }

        private static JObject ReadDims(TSM.ModelObject bar)
        {
            var d = new JObject();
            foreach (var n in Dims) { double v = 0; if (bar.GetReportProperty(n, ref v)) d[n.ToLowerInvariant() + "_mm"] = Math.Round(v, 1); }
            return d;
        }
    }
}
