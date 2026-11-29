// Spike S15b (Phase 15): why the clash check misses overlapping cast-in-place concrete, and overlap volume from solids.
//   probe22 overlap : READ-ONLY. Overlap volume = V(A) - V(A.GetCutPart(B)) for all part pairs of the model.
//   probe22 clash2  : WRITES. Clash matrix (cast unit type, material) on MCP_TEST_S15B objects at x >= 200 m; deleted at the end. Never saves.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Tekla.Structures.Geometry3d;
using Tekla.Structures.Model;
using Tekla.Structures.Solid;
using Identifier = Tekla.Structures.Identifier;
using Solid = Tekla.Structures.Model.Solid;
using TSM = Tekla.Structures.Model;

internal static partial class Probe22
{
    // ================= overlap from solids =================

    /// <summary>Volume inside the faces (divergence theorem); coordinates relative to "at" to keep the numbers small.</summary>
    private static double Volume(FaceEnumerator fe, Point at)
    {
        double v = 0;
        while (fe.MoveNext())
        {
            var n = fe.Current.Normal; double len = Math.Sqrt(n.X * n.X + n.Y * n.Y + n.Z * n.Z);
            if (len < 1e-9) continue;
            double nx = n.X / len, ny = n.Y / len, nz = n.Z / len, area = 0, h = 0; int loops = 0;
            var le = fe.Current.GetLoopEnumerator();
            while (le.MoveNext())
            {
                if (loops == 0)
                {
                    var ve = le.Current.GetVertexEnumerator();
                    if (ve.MoveNext()) h = (ve.Current.X - at.X) * nx + (ve.Current.Y - at.Y) * ny + (ve.Current.Z - at.Z) * nz;
                }
                double a = Math.Abs(LoopArea(le.Current, nx, ny, nz));
                area += loops++ == 0 ? a : -a;
            }
            v += area * h / 3;
        }
        return v;
    }

    private static double CutOverlap(Solid a, Solid b, out int shells)
    {
        shells = 0; double rest = 0;
        var e = a.GetCutPart(b);
        while (e.MoveNext())
            if (e.Current is Shell s) { shells++; rest += Volume(s.GetFaceEnumerator(), a.MinimumPoint); }
        return Volume(a.GetFaceEnumerator(), a.MinimumPoint) - rest;
    }

    private static double BoxOverlap(Point p, Point q, Point r, Point s)
    {
        double Side(double a0, double a1, double b0, double b1) => Math.Max(0, Math.Min(a1, b1) - Math.Max(a0, b0));
        return Side(p.X, q.X, r.X, s.X) * Side(p.Y, q.Y, r.Y, s.Y) * Side(p.Z, q.Z, r.Z, s.Z);
    }

    private static int Overlap(TSM.Model m)
    {
        var sw = Stopwatch.StartNew();
        var parts = All<Part>(m).Select(p => new { p, s = p.GetSolid(), v = D(p, "VOLUME") }).Select(x => new { x.p, x.s, x.v, lo = x.s.MinimumPoint, hi = x.s.MaximumPoint }).ToList();
        o.WriteLine("parts " + parts.Count + " with solids: " + sw.ElapsedMilliseconds + " ms");
        var calc = parts.ToDictionary(x => x.p.Identifier.ID, x => Volume(x.s.GetFaceEnumerator(), x.s.MinimumPoint));
        o.WriteLine("volume from faces <> VOLUME property (> 0.1 %): " + parts.Count(x => Math.Abs(calc[x.p.Identifier.ID] - x.v) > 0.001 * x.v));
        bool Box(Solid s, double v) { Point a = s.MinimumPoint, b = s.MaximumPoint; double box = (b.X - a.X) * (b.Y - a.Y) * (b.Z - a.Z); return Math.Abs(box - v) <= 0.001 * box; }
        var isBox = parts.ToDictionary(x => x.p.Identifier.ID, x => Box(x.s, x.v));
        o.WriteLine("parts that fill their bounding box (box overlap is exact for them): " + isBox.Values.Count(b => b));

        sw.Restart();
        int pairs = 0, errors = 0, wrong = 0, boxPairs = 0; var cutTime = new Stopwatch();
        var rows = new List<KeyValuePair<string, double>>();
        for (int i = 0; i < parts.Count; i++)
            for (int j = i + 1; j < parts.Count; j++)
            {
                var a = parts[i]; var b = parts[j];
                double box = BoxOverlap(a.lo, a.hi, b.lo, b.hi);
                if (box < 1000) continue;   // 1 cm3
                pairs++;
                if (a.v > b.v) { var t = a; a = b; b = t; }   // cut the smaller part
                try
                {
                    cutTime.Start(); double cut = CutOverlap(a.s, b.s, out int shells); cutTime.Stop();
                    bool exact = isBox[a.p.Identifier.ID] && isBox[b.p.Identifier.ID];
                    if (exact) { boxPairs++; if (Math.Abs(cut - box) > Math.Max(1000, 0.001 * box) && wrong++ < 5) o.WriteLine("  cut <> box: " + a.p.Name + " x " + b.p.Name + " cut " + M3(cut) + " box " + M3(box) + " shells " + shells); }
                    if (cut > 1000) rows.Add(new KeyValuePair<string, double>(string.Join(" x ", new[] { a.p.Name, b.p.Name }.OrderBy(n => n)) + " (" + string.Join("/", new[] { a.p.CastUnitType.ToString(), b.p.CastUnitType.ToString() }.OrderBy(n => n)) + ")", cut));
                    if (a.p.Identifier.GUID == new Guid("a7797763-5013-43c2-8c1b-cfaf792ff13a") && b.p.Name == "SLAB")
                        o.WriteLine("  B19 x SLAB: cut " + M3(cut) + " m3, expected 0.13225 m3 (2645 x 250 x 200), shells " + shells);
                }
                catch (Exception ex) { if (errors++ < 5) o.WriteLine("  " + a.p.Name + " x " + b.p.Name + " threw " + ex.GetBaseException().Message); }
            }
        o.WriteLine("pairs whose bounding boxes overlap: " + pairs + " (" + sw.ElapsedMilliseconds + " ms, of this solid cuts " + cutTime.ElapsedMilliseconds + " ms), errors " + errors + "; both boxes: " + boxPairs + ", of these cut <> box: " + wrong);
        o.WriteLine("pairs with overlap > 0.000001 m3: " + rows.Count + ", sum of pair overlaps " + M3(rows.Sum(r => r.Value)) + " m3 (total part volume " + M3(parts.Sum(x => x.v)) + " m3)");
        foreach (var g in rows.GroupBy(r => r.Key).OrderByDescending(g => g.Sum(r => r.Value))) o.WriteLine("  " + g.Key + ": " + g.Count() + " pairs, " + M3(g.Sum(r => r.Value)) + " m3");
        return 0;
    }

    // ================= clash matrix =================

    private const bool Cip = true, Pre = false;

    private static Beam Make(string label, Point a, Point b, string material, bool cip)
    {
        var p = new Beam(a, b) { Name = "MCP_TEST_S15B_" + label, Class = "3", CastUnitType = cip ? Part.CastUnitTypeEnum.CAST_IN_PLACE : Part.CastUnitTypeEnum.PRECAST };
        p.Profile.ProfileString = "300*300"; p.Material.MaterialString = material;
        p.Position.Depth = Position.DepthEnum.MIDDLE; p.Position.Plane = Position.PlaneEnum.MIDDLE;
        return Add(label, p, p.Insert());
    }

    private static int Clash2(TSM.Model m)
    {
        var near = m.GetModelObjectSelector().GetObjectsByBoundingBox(new Point(199000, -5000, -5000), new Point(250000, 5000, 5000));
        if (near.MoveNext()) { o.WriteLine("The test area x 199-250 m is not empty. Stopped, nothing was changed."); return 1; }
        if (All<Part>(m).Any(p => p.Name.StartsWith("MCP_TEST"))) { o.WriteLine("MCP_TEST parts already exist. Stopped, nothing was changed."); return 1; }
        if (new Tekla.Structures.Drawing.DrawingHandler().GetActiveDrawing() != null) { o.WriteLine("A drawing is open. Stopped, nothing was changed."); return 1; }
        int parts0 = All<Part>(m).Count(), bars0 = All<Reinforcement>(m).Count();
        o.WriteLine("before: parts " + parts0 + ", bars " + bars0);
        try
        {
            o.WriteLine("=== 1. crossing beams 300x300, overlap 300 x 300 x (300 - dz) mm");
            var cases = new[]
            {
                new { n = "CIP C40 x CIP C40", m1 = "C40", c1 = Cip, m2 = "C40", c2 = Cip, dz = 0.0 },
                new { n = "CIP C40 x CIP C40, 100 mm higher", m1 = "C40", c1 = Cip, m2 = "C40", c2 = Cip, dz = 100.0 },
                new { n = "CIP C40 x CIP C30", m1 = "C40", c1 = Cip, m2 = "C30", c2 = Cip, dz = 0.0 },
                new { n = "PRE C40 x PRE C40", m1 = "C40", c1 = Pre, m2 = "C40", c2 = Pre, dz = 0.0 },
                new { n = "PRE C40 x PRE C30", m1 = "C40", c1 = Pre, m2 = "C30", c2 = Pre, dz = 0.0 },
                new { n = "CIP C40 x PRE C40", m1 = "C40", c1 = Cip, m2 = "C40", c2 = Pre, dz = 0.0 },
                new { n = "CIP C40 x steel", m1 = "C40", c1 = Cip, m2 = "SS400", c2 = Pre, dz = 0.0 },
                new { n = "steel x steel (control)", m1 = "SS400", c1 = Pre, m2 = "SS400", c2 = Pre, dz = 0.0 },
            };
            for (int i = 0; i < cases.Length; i++)
            {
                var k = cases[i]; double x = 200000 + i * 3000;
                var a = Make("A" + i, new Point(x, 0, 0), new Point(x + 2000, 0, 0), k.m1, k.c1);
                var b = Make("B" + i, new Point(x + 1000, -500, k.dz), new Point(x + 1000, 500, k.dz), k.m2, k.c2);
                m.CommitChanges(); a.Select(); b.Select();
                double cut = CutOverlap(a.GetSolid(), b.GetSolid(), out int shells);
                o.WriteLine(k.n + ": read back " + a.Material.MaterialString + "/" + a.CastUnitType + " x " + b.Material.MaterialString + "/" + b.CastUnitType +
                            "; solid overlap " + M3(cut) + " m3 (expected " + M3(300 * 300 * (300 - k.dz)) + "), shells " + shells);
                RunClash(m, k.n, a, b);
                if (i == 0) { PlainRun = true; try { RunClash(m, k.n + " with RunClashCheck()", a, b); } finally { PlainRun = false; } }
            }

            o.WriteLine("=== 2. bars of P against another part Q (P y -150..150, Q y 850..1150)");
            var bars = new[]
            {
                new { n = "CIP P, CIP Q", mq = "C40", cp = Cip, cq = Cip },
                new { n = "PRE P, PRE Q", mq = "C40", cp = Pre, cq = Pre },
                new { n = "CIP P, steel Q", mq = "SS400", cp = Cip, cq = Pre },
            };
            for (int i = 0; i < bars.Length; i++)
            {
                var k = bars[i]; double x = 226000 + i * 3000;
                var p = Make("P" + i, new Point(x, 0, 0), new Point(x + 2000, 0, 0), "C40", k.cp);
                var q = Make("Q" + i, new Point(x, 1000, 0), new Point(x + 2000, 1000, 0), k.mq, k.cq);
                var end = Bar("END" + i, p, new Point(x + 500, -50, 0), new Point(x + 500, 1050, 0));
                var thru = Bar("THRU" + i, p, new Point(x + 1000, -50, 0), new Point(x + 1000, 1300, 0));
                var inside = Bar("INSIDE" + i, p, new Point(x + 1500, 900, 0), new Point(x + 1500, 1100, 0));
                m.CommitChanges();
                o.WriteLine(k.n + ": P x Q solid overlap " + M3(CutOverlap(p.GetSolid(), q.GetSolid(), out _)) + " m3 (expected 0)");
                RunClash(m, k.n + ", Q + bar that ends in Q", q, end);
                RunClash(m, k.n + ", Q + bar through Q", q, thru);
                RunClash(m, k.n + ", Q + bar fully inside Q", q, inside);
                RunClash(m, k.n + ", P + Q + all 3 bars", p, q, end, thru, inside);
            }
        }
        catch (Exception ex) { o.WriteLine("ERROR " + ex); }
        finally
        {
            o.WriteLine("=== cleanup");
            for (int i = Made.Count - 1; i >= 0; i--) { try { Made[i].Key.Delete(); } catch (Exception ex) { o.WriteLine("  delete " + Made[i].Value + " threw " + ex.Message); } }
            m.CommitChanges();
            int left = Made.Count(x => m.SelectModelObject(new Identifier(x.Value)) != null);
            int parts1 = All<Part>(m).Count(), bars1 = All<Reinforcement>(m).Count();
            o.WriteLine("made " + Made.Count + ", still in the model " + left + "; after: parts " + parts1 + ", bars " + bars1 + (left == 0 && parts0 == parts1 && bars0 == bars1 ? " -> CLEAN" : " -> NOT CLEAN"));
        }
        return 0;
    }

    private static string M3(double mm3) => Math.Round(mm3 / 1e9, 6).ToString();
}
