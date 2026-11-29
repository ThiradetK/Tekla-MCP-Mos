// Spike S15 (Phase 15).
//   probe22 read  : READ-ONLY. Formwork areas (report properties vs solid faces), rebar schedule fields, marks, floor data.
//   probe22 clash : WRITES. Clash check with rebar and bolts on MCP_TEST_S15 objects at x >= 200 m; they are deleted at the end. Never saves.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Tekla.Structures.Geometry3d;
using Tekla.Structures.Model;
using Identifier = Tekla.Structures.Identifier;
using TSM = Tekla.Structures.Model;

internal static partial class Probe22
{
    private static TextWriter o;

    public static int Run(TextWriter w, string mode)
    {
        o = w;
        var m = new TSM.Model();
        if (!m.GetConnectionStatus()) { o.WriteLine("Not connected"); return 1; }
        if (m.GetInfo().ModelName != "SSMC_Tekla.db1") { o.WriteLine("Open model is " + m.GetInfo().ModelName + ", not the test model SSMC_Tekla. Stopped."); return 1; }
        var wp = m.GetWorkPlaneHandler(); var old = wp.GetCurrentTransformationPlane();
        wp.SetCurrentTransformationPlane(new TransformationPlane());
        try
        {
            if (mode == "read") return Read(m);
            if (mode == "clash") return Clash(m);
            if (mode == "overlap") return Overlap(m);   // S15b, Probe22b.cs
            if (mode == "clash2") return Clash2(m);
            if (mode == "sets") return FootingSets(m);   // read-only
            if (mode == "deselect") { bool ok = new TSM.UI.ModelObjectSelector().Select(new ArrayList()); o.WriteLine("selection cleared: " + ok); return ok ? 0 : 1; }   // UI selection only
            o.WriteLine("mode must be read, clash, overlap or clash2"); return 2;
        }
        finally { wp.SetCurrentTransformationPlane(old); }
    }

    // ================= A. read-only =================

    private sealed class Row
    {
        public Part P; public double Top, Bottom, Side, FTop, FBottom, FSide, Area; public bool Skew, Slope, Holes;
        public double FArea => FTop + FBottom + FSide;
    }

    private static bool Off(double a, double b) => double.IsNaN(a) || Math.Abs(a - b) > Math.Max(1000, 0.001 * Math.Abs(b));   // 0.001 m2 or 0.1 %

    private static int Read(TSM.Model m)
    {
        var sw = Stopwatch.StartNew();
        var parts = All<Part>(m).ToList();
        o.WriteLine("=== A1. formwork: parts " + parts.Count + " (" + sw.ElapsedMilliseconds + " ms)");
        sw.Restart();
        var names = new[] { "AREA", "AREA_PGX", "AREA_NGX", "AREA_PGY", "AREA_NGY", "AREA_PGZ", "AREA_NGZ" };
        var prop = parts.ToDictionary(p => p.Identifier.ID, p => names.ToDictionary(n => n, n => D(p, n)));
        o.WriteLine("7 properties for every part: " + sw.ElapsedMilliseconds + " ms; missing values: " + prop.Values.Sum(v => v.Values.Count(double.IsNaN)));

        sw.Restart();
        var rows = new Dictionary<int, Row>();
        foreach (var p in parts)
        {
            var v = prop[p.Identifier.ID];
            var r = new Row { P = p, Top = v["AREA_PGZ"], Bottom = v["AREA_NGZ"], Side = v["AREA_PGX"] + v["AREA_NGX"] + v["AREA_PGY"] + v["AREA_NGY"], Area = v["AREA"] };
            var fe = p.GetSolid().GetFaceEnumerator();
            while (fe.MoveNext())
            {
                var n = fe.Current.Normal; double len = Math.Sqrt(n.X * n.X + n.Y * n.Y + n.Z * n.Z);
                if (len < 1e-9) continue;
                double nx = n.X / len, ny = n.Y / len, nz = n.Z / len, area = 0; int loops = 0;
                var le = fe.Current.GetLoopEnumerator();
                while (le.MoveNext())
                {
                    double a = Math.Abs(LoopArea(le.Current, nx, ny, nz));
                    area += loops == 0 ? a : -a;   // first loop = outer boundary
                    loops++;
                }
                if (loops > 1) r.Holes = true;
                if (Math.Abs(nz) > 0.01 && Math.Abs(nz) < 0.99) r.Slope = true;
                else if (Math.Abs(nz) <= 0.01 && Math.Min(Math.Abs(nx), Math.Abs(ny)) > 0.01) r.Skew = true;
                if (nz > 0.7071) r.FTop += area; else if (nz < -0.7071) r.FBottom += area; else r.FSide += area;
            }
            rows[p.Identifier.ID] = r;
        }
        o.WriteLine("solid faces for every part: " + sw.ElapsedMilliseconds + " ms");
        o.WriteLine("parts with skewed vertical faces: " + rows.Values.Count(r => r.Skew) + ", sloped faces: " + rows.Values.Count(r => r.Slope) + ", faces with inner loops: " + rows.Values.Count(r => r.Holes));
        o.WriteLine("name | count | report top/bottom/side m2 | faces top/bottom/side m2 | AREA report/faces m2");
        foreach (var g in rows.Values.GroupBy(r => r.P.Name).OrderBy(g => g.Key))
            o.WriteLine("  " + g.Key + " | " + g.Count() + " | " + M2(g.Sum(r => r.Top)) + " / " + M2(g.Sum(r => r.Bottom)) + " / " + M2(g.Sum(r => r.Side)) +
                        " | " + M2(g.Sum(r => r.FTop)) + " / " + M2(g.Sum(r => r.FBottom)) + " / " + M2(g.Sum(r => r.FSide)) + " | " + M2(g.Sum(r => r.Area)) + " / " + M2(g.Sum(r => r.FArea)));
        var bad = rows.Values.Where(r => Off(r.Top, r.FTop) || Off(r.Bottom, r.FBottom) || Off(r.Side, r.FSide)).ToList();
        o.WriteLine("parts where report and faces differ: " + bad.Count + " (skewed " + bad.Count(r => r.Skew) + ", sloped " + bad.Count(r => r.Slope) + ", holes " + bad.Count(r => r.Holes) + ")");
        foreach (var r in bad.Take(8)) o.WriteLine("  " + Describe(r));
        o.WriteLine("samples with skewed faces:");
        foreach (var r in rows.Values.Where(r => r.Skew).Take(3)) o.WriteLine("  " + Describe(r));

        o.WriteLine("=== A2. cast units");
        sw.Restart();
        var units = parts.Select(p => new { p, a = p.GetAssembly() }).Where(x => x.a != null).GroupBy(x => x.a.Identifier.ID).ToList();
        int unitDiff = 0;
        foreach (var g in units)
        {
            var p = g.First().p; var mine = g.Select(x => rows[x.p.Identifier.ID]).ToList();
            double t = D(p, "CAST_UNIT.AREA_FORM_TOP_GLOBAL"), b = D(p, "CAST_UNIT.AREA_FORM_BOTTOM_GLOBAL"), s = D(p, "CAST_UNIT.AREA_FORM_SIDE_GLOBAL");
            if (!Off(t, mine.Sum(r => r.Top)) && !Off(b, mine.Sum(r => r.Bottom)) && !Off(s, mine.Sum(r => r.Side))) continue;
            if (unitDiff++ < 5) o.WriteLine("  differs: " + p.Name + " parts=" + g.Count() + " cast unit " + M2(t) + "/" + M2(b) + "/" + M2(s) + " part sum " + M2(mine.Sum(r => r.Top)) + "/" + M2(mine.Sum(r => r.Bottom)) + "/" + M2(mine.Sum(r => r.Side)));
        }
        o.WriteLine("assemblies/cast units: " + units.Count + ", with more than one part: " + units.Count(g => g.Count() > 1) + ", cast unit <> part sum: " + unitDiff + " (" + sw.ElapsedMilliseconds + " ms)");

        o.WriteLine("=== A3. same place, marks, cast unit type");
        var boxes = parts.Select(p => { var s = p.GetSolid(); return p.Profile.ProfileString + "|" + R(s.MinimumPoint) + "|" + R(s.MaximumPoint); });
        o.WriteLine("groups of parts with the same profile and bounding box (1 mm): " + boxes.GroupBy(x => x).Count(g => g.Count() > 1));
        o.WriteLine("part marks used by different profile/material/length: " + parts.GroupBy(p => S(p, "PART_POS")).Count(g => g.Select(p => S(p, "PROFILE") + "|" + p.Material.MaterialString + "|" + Math.Round(D(p, "LENGTH"))).Distinct().Count() > 1));
        o.WriteLine("MATERIAL_TYPE / CastUnitType: " + string.Join(", ", parts.GroupBy(p => S(p, "MATERIAL_TYPE") + "/" + p.CastUnitType).Select(g => g.Key + "=" + g.Count())));

        o.WriteLine("=== A4. floors");
        foreach (var n in new[] { "LBS_FLOOR", "LBS_BUILDING", "STOREY", "ASSEMBLY.LBS_FLOOR", "CAST_UNIT.LBS_FLOOR" })
            o.WriteLine("  " + n + ": parts with a value " + parts.Count(p => !string.IsNullOrEmpty(S(p, n))));
        var defs = All<HierarchicDefinition>(m).ToList(); var hos = All<HierarchicObject>(m).ToList();
        o.WriteLine("  hierarchic definitions: " + defs.Count + " (" + string.Join(", ", defs.Select(d => d.Name + ":" + d.HierarchyType).Take(8)) + "), objects: " + hos.Count + " (" + string.Join(", ", hos.Select(h => h.Name).Take(8)) + ")");
        foreach (var g in parts.GroupBy(p => p.Name + " top " + D(p, "TOP_LEVEL_UNFORMATTED") + " bottom " + D(p, "BOTTOM_LEVEL_UNFORMATTED")).OrderBy(g => g.Key).Take(40)) o.WriteLine("  " + g.Key + " : " + g.Count());

        o.WriteLine("=== A5. rebar schedule fields");
        sw.Restart();
        var bars = All<Reinforcement>(m).ToList();
        o.WriteLine("bars: " + bars.Count + " (" + string.Join(", ", bars.GroupBy(b => b.GetType().Name).Select(g => g.Key + "=" + g.Count())) + ") " + sw.ElapsedMilliseconds + " ms");
        var str = new[] { "REBAR_POS", "SHAPE", "SHAPE_INTERNAL", "GRADE", "SIZE", "DIM_R_ALL", "PART.PART_POS", "PART.GUID", "CAST_UNIT_POS" };
        var dbl = new[] { "LENGTH", "WEIGHT", "WEIGHT_TOTAL", "DIM_A", "DIM_B", "DIM_C", "DIM_D", "DIM_E", "DIM_F", "DIM_G", "DIM_H1", "DIM_H2", "DIM_I", "DIM_J", "DIM_K1", "DIM_K2", "DIM_O", "DIM_R", "DIM_TD", "DIM_X", "DIM_Y" };
        var ints = new[] { "NUMBER" };
        var dims = dbl.Where(n => n.StartsWith("DIM_")).ToList();
        sw.Restart();
        var data = new List<KeyValuePair<Reinforcement, Hashtable>>();
        foreach (var b in bars)
        {
            var h = new Hashtable();
            b.GetAllReportProperties(new ArrayList(str), new ArrayList(dbl), new ArrayList(ints), ref h);
            data.Add(new KeyValuePair<Reinforcement, Hashtable>(b, h));
        }
        o.WriteLine("GetAllReportProperties (" + (str.Length + dbl.Length + ints.Length) + " names) for every bar: " + sw.ElapsedMilliseconds + " ms");
        foreach (var n in str.Concat(dbl).Concat(ints).Where(n => !n.StartsWith("DIM_")))
            o.WriteLine("  " + n + ": present " + data.Count(x => x.Value.ContainsKey(n)) + ", empty or \"?\" " + data.Count(x => x.Value.ContainsKey(n) && (Text(x.Value, n).Trim() == "" || Text(x.Value, n).Contains("?"))));
        foreach (var g in data.GroupBy(x => Text(x.Value, "SHAPE")).OrderByDescending(g => g.Count()))
            o.WriteLine("  shape '" + g.Key + "': " + g.Count() + " bars, " + string.Join(" ", dims.Where(n => g.Any(x => x.Value.ContainsKey(n))).Select(n => n + "=" + g.Count(x => x.Value.ContainsKey(n)) + "(" + Text(g.First(x => x.Value.ContainsKey(n)).Value, n) + ")")));

        // the same values through single calls: does the bulk call return defaults for missing values?
        int diff = 0;
        foreach (var x in data.Take(300))
            foreach (var n in dbl)
            {
                double v = D(x.Key, n); bool has = x.Value.ContainsKey(n);
                if (has != double.IsNaN(v) && (!has || Math.Abs(Convert.ToDouble(x.Value[n]) - v) <= 0.01)) continue;
                if (diff++ < 5) o.WriteLine("  bulk <> single: " + n + " bulk=" + (has ? Text(x.Value, n) : "none") + " single=" + v);
            }
        o.WriteLine("  bulk <> single values in the first 300 bars: " + diff);
        o.WriteLine("  NUMBER <> GetNumberOfRebars: " + data.Count(x => x.Value.ContainsKey("NUMBER") && Convert.ToInt32(x.Value["NUMBER"]) != x.Key.GetNumberOfRebars()));
        o.WriteLine("  bars without Father: " + bars.Count(b => b.Father == null));
        var marks = data.GroupBy(x => Text(x.Value, "REBAR_POS")).ToList();
        var mixed = marks.Where(g => g.Select(x => Sig(x.Value)).Distinct().Count() > 1).ToList();
        o.WriteLine("  rebar marks: " + marks.Count + ", marks with different grade/size/shape/length: " + mixed.Count);
        foreach (var g in mixed.Take(6)) o.WriteLine("    mark '" + g.Key + "': " + string.Join(" ; ", g.GroupBy(x => Sig(x.Value)).Take(4).Select(x => x.Key + " x" + x.Count())));
        o.WriteLine("  total WEIGHT_TOTAL: " + Math.Round(data.Sum(x => Convert.ToDouble(x.Value["WEIGHT_TOTAL"] ?? 0.0)), 3) + " kg");
        return 0;
    }

    private static string Describe(Row r) => r.P.Name + " " + r.P.Identifier.GUID + " report " + M2(r.Top) + "/" + M2(r.Bottom) + "/" + M2(r.Side) + " faces " + M2(r.FTop) + "/" + M2(r.FBottom) + "/" + M2(r.FSide) +
        " AREA " + M2(r.Area) + "/" + M2(r.FArea) + " skew=" + r.Skew + " slope=" + r.Slope + " holes=" + r.Holes;
    private static string Text(Hashtable h, string n) => Convert.ToString(h[n]) ?? "";
    private static string Sig(Hashtable h) => Text(h, "GRADE") + "|" + Text(h, "SIZE") + "|" + Text(h, "SHAPE") + "|" + Math.Round(Convert.ToDouble(h["LENGTH"] ?? 0.0));

    private static double LoopArea(Tekla.Structures.Solid.Loop loop, double nx, double ny, double nz)
    {
        var ve = loop.GetVertexEnumerator(); var p = new List<Point>();
        while (ve.MoveNext()) p.Add(new Point(ve.Current.X, ve.Current.Y, ve.Current.Z));
        double sx = 0, sy = 0, sz = 0;
        for (int i = 1; i + 1 < p.Count; i++)
        {
            double ax = p[i].X - p[0].X, ay = p[i].Y - p[0].Y, az = p[i].Z - p[0].Z, bx = p[i + 1].X - p[0].X, by = p[i + 1].Y - p[0].Y, bz = p[i + 1].Z - p[0].Z;
            sx += ay * bz - az * by; sy += az * bx - ax * bz; sz += ax * by - ay * bx;
        }
        return (sx * nx + sy * ny + sz * nz) / 2;
    }

    /// <summary>READ-ONLY: which parts own the bars of the rebar sets found in one footing.</summary>
    private static int FootingSets(TSM.Model m)
    {
        var f = (Part)m.SelectModelObject(new Identifier("53bc5660-c7fb-4265-af7c-55e51cd2ddff"));
        var own = new List<Reinforcement>(); var e = f.GetReinforcements(); while (e.MoveNext()) if (e.Current is Reinforcement r) own.Add(r);
        o.WriteLine("footing " + f.Name + ": " + own.Count + " reinforcement objects, " + own.Sum(r => r.GetNumberOfRebars()) + " bars");
        var all = new List<Reinforcement>();
        foreach (var set in own.OfType<SingleRebar>().Select(b => b.GetRebarSet()).Where(x => x != null).GroupBy(x => x.Identifier.ID).Select(g => g.First()))
        {
            var kids = new List<Reinforcement>(); var k = set.GetReinforcements(); while (k.MoveNext()) if (k.Current is Reinforcement r) kids.Add(r);
            all.AddRange(kids);
            o.WriteLine("  set " + set.Identifier.ID + ": " + kids.Count + " objects, " + kids.Sum(r => r.GetNumberOfRebars()) + " bars; by part: " +
                string.Join(", ", kids.GroupBy(r => (r.Father as Part)?.Name + " " + r.Father?.Identifier.ID + " (" + r.GetType().Name + ")").Select(g => g.Key + "=" + g.Sum(r => r.GetNumberOfRebars()))));
        }
        o.WriteLine("all sets: " + all.Sum(r => r.GetNumberOfRebars()) + " bars, in this footing " + all.Where(r => r.Father?.Identifier.ID == f.Identifier.ID).Sum(r => r.GetNumberOfRebars()) +
            ", in other parts " + all.Where(r => r.Father?.Identifier.ID != f.Identifier.ID).Sum(r => r.GetNumberOfRebars()));
        return 0;
    }

    // ================= B. clash =================

    private static readonly List<KeyValuePair<TSM.ModelObject, Guid>> Made = new List<KeyValuePair<TSM.ModelObject, Guid>>();
    private static readonly Dictionary<int, string> Labels = new Dictionary<int, string>();

    private static int Clash(TSM.Model m)
    {
        var near = m.GetModelObjectSelector().GetObjectsByBoundingBox(new Point(199000, -5000, -5000), new Point(215000, 5000, 5000));
        if (near.MoveNext()) { o.WriteLine("The test area x 199-215 m is not empty. Stopped, nothing was changed."); return 1; }
        if (All<Part>(m).Any(p => p.Name.StartsWith("MCP_TEST"))) { o.WriteLine("MCP_TEST parts already exist. Stopped, nothing was changed."); return 1; }
        if (new Tekla.Structures.Drawing.DrawingHandler().GetActiveDrawing() != null) { o.WriteLine("A drawing is open. Stopped, nothing was changed."); return 1; }
        int parts0 = All<Part>(m).Count(), bars0 = All<Reinforcement>(m).Count(), bolts0 = All<BoltGroup>(m).Count();
        o.WriteLine("before: parts " + parts0 + ", bars " + bars0 + ", bolt groups " + bolts0);
        try
        {
            var p1 = Concrete("P1", new Point(200000, 0, 0), new Point(204000, 0, 0));
            var p2 = Concrete("P2", new Point(200000, 1000, 0), new Point(204000, 1000, 0));     // parallel to P1, no contact
            var p3 = Concrete("P3", new Point(203000, -500, 0), new Point(203000, 500, 0));      // crosses P1 (control)
            var r1 = Bar("R1", p1, new Point(201000, -50, 0), new Point(201000, 1050, 0));       // belongs to P1, ends inside P2
            var r2 = Bar("R2", p2, new Point(200500, 500, 0), new Point(201500, 500, 0));        // crosses R1 between the beams
            m.CommitChanges();

            var s1 = Plate("S1", 0); var s2 = Plate("S2", 20);                                   // z -10..10 and 10..30, touching
            var bolt = new BoltArray { PartToBoltTo = s1, PartToBeBolted = s2, FirstPosition = new Point(210100, 0, 0), SecondPosition = new Point(210300, 0, 0), BoltStandard = "8.8XOX", BoltSize = 20, Tolerance = 2, CutLength = 100, Bolt = true, Nut1 = true, Hole1 = true, Hole2 = true };
            bolt.AddBoltDistX(0); bolt.AddBoltDistY(0);
            Add("BOLT", bolt, bolt.Insert());
            m.CommitChanges();
            bool through = false;
            foreach (Position.RotationEnum rot in Enum.GetValues(typeof(Position.RotationEnum)))
            {
                bolt.Select(); bolt.Position.Rotation = rot; bolt.Modify(); m.CommitChanges(); bolt.Select();
                var bs = bolt.GetSolid();
                through = bs != null && bs.MinimumPoint.Z < -14 && bs.MaximumPoint.Z > 34;
                o.WriteLine("bolt rotation " + rot + ": solid " + (bs == null ? "null" : R(bs.MinimumPoint) + " .. " + R(bs.MaximumPoint)) + " (plates z -10..30), through and > 4 mm out on both sides: " + through);
                if (through) break;
            }
            if (!through) o.WriteLine("NO rotation puts the bolt through the plates: the bolt results below prove nothing.");
            var s3 = Plate("S3", 43);                                                            // z 33..53: only the bolt end is in it
            m.CommitChanges();
            foreach (var p in new Part[] { p1, p2, p3, s1, s2, s3 }) { var s = p.GetSolid(); o.WriteLine("  " + p.Name + " " + R(s.MinimumPoint) + " .. " + R(s.MaximumPoint)); }
            foreach (var r in new[] { r1, r2 }) { var s = r.GetSolid(); o.WriteLine("  " + r.Name + " " + R(s.MinimumPoint) + " .. " + R(s.MaximumPoint)); }

            RunClash(m, "control P1+P3 (expect a clash)", p1, p3);
            RunClash(m, "P1+P2, no bars (expect 0)", p1, p2);
            RunClash(m, "P1+P2+R1 (R1 ends inside P2)", p1, p2, r1);
            RunClash(m, "P2+R1", p2, r1);
            RunClash(m, "R1+R2 (bars cross)", r1, r2);
            RunClash(m, "P1+P2+R1+R2", p1, p2, r1, r2);
            RunClash(m, "S1+S2+S3, no bolt (expect 0)", s1, s2, s3);
            RunClash(m, "S1+S2+S3+BOLT (bolt end is in S3)", s1, s2, s3, bolt);
            RunClash(m, "S3+BOLT", s3, bolt);

            // bars generated by rebar sets in the model (selection and clash check only)
            var footing = All<Part>(m).FirstOrDefault(p => p.Name == "F1");
            if (footing != null)
            {
                var kids = new List<TSM.ModelObject>(); var e = footing.GetReinforcements(); while (e.MoveNext()) kids.Add((TSM.ModelObject)e.Current);
                var sets = kids.OfType<SingleRebar>().Select(b => b.GetRebarSet()).Where(s => s != null).GroupBy(s => s.Identifier.ID).Select(g => (TSM.ModelObject)g.First()).ToList();
                o.WriteLine("footing " + footing.Identifier.GUID + ": " + kids.Count + " children (" + string.Join(", ", kids.GroupBy(k => k.GetType().Name).Select(g => g.Key + "=" + g.Count())) + "), " + sets.Count + " rebar sets");
                RunClash(m, "F1 + its children", new TSM.ModelObject[] { footing }.Concat(kids).ToArray());
                RunClash(m, "F1 + its rebar sets", new TSM.ModelObject[] { footing }.Concat(sets).ToArray());
            }
        }
        catch (Exception ex) { o.WriteLine("ERROR " + ex); }
        finally
        {
            o.WriteLine("=== cleanup");
            for (int i = Made.Count - 1; i >= 0; i--) { try { Made[i].Key.Delete(); } catch (Exception ex) { o.WriteLine("  delete " + Made[i].Value + " threw " + ex.Message); } }
            m.CommitChanges();
            int left = Made.Count(x => m.SelectModelObject(new Identifier(x.Value)) != null);
            int parts1 = All<Part>(m).Count(), bars1 = All<Reinforcement>(m).Count(), bolts1 = All<BoltGroup>(m).Count();
            o.WriteLine("made " + Made.Count + ", still in the model " + left + "; after: parts " + parts1 + ", bars " + bars1 + ", bolt groups " + bolts1 +
                        (left == 0 && parts0 == parts1 && bars0 == bars1 && bolts0 == bolts1 ? " -> CLEAN" : " -> NOT CLEAN"));
        }
        return 0;
    }

    private static Beam Concrete(string label, Point a, Point b)
    {
        var p = new Beam(a, b) { Name = "MCP_TEST_S15_" + label, Class = "3", CastUnitType = Part.CastUnitTypeEnum.CAST_IN_PLACE };
        p.Profile.ProfileString = "300*300"; p.Material.MaterialString = "C40";
        p.Position.Depth = Position.DepthEnum.MIDDLE; p.Position.Plane = Position.PlaneEnum.MIDDLE;
        return Add(label, p, p.Insert());
    }

    private static ContourPlate Plate(string label, double z)
    {
        var p = new ContourPlate { Name = "MCP_TEST_S15_" + label, Class = "4" };
        foreach (var q in new[] { new Point(210000, -100, z), new Point(210400, -100, z), new Point(210400, 100, z), new Point(210000, 100, z) }) p.AddContourPoint(new ContourPoint(q, null));
        p.Profile.ProfileString = "PL20"; p.Material.MaterialString = "SS400"; p.Position.Depth = Position.DepthEnum.MIDDLE;
        return Add(label, p, p.Insert());
    }

    private static SingleRebar Bar(string label, Part father, Point a, Point b)
    {
        var r = new SingleRebar { Father = father, Size = "12", Grade = "H", Name = "MCP_TEST_S15_" + label, Class = 7 };
        r.Polygon.Points.Add(a); r.Polygon.Points.Add(b);
        r.OnPlaneOffsets = new ArrayList { 0.0 }; r.RadiusValues = new ArrayList { 24.0 };
        return Add(label, r, r.Insert());
    }

    private static T Add<T>(string label, T obj, bool inserted) where T : TSM.ModelObject
    {
        if (!inserted) throw new Exception("Insert returned false for " + label);
        Made.Add(new KeyValuePair<TSM.ModelObject, Guid>(obj, obj.Identifier.GUID)); Labels[obj.Identifier.ID] = label;
        return obj;
    }

    private static bool PlainRun;   // true = RunClashCheck() without options

    private static void RunClash(TSM.Model m, string title, params TSM.ModelObject[] objs)
    {
        var ui = new TSM.UI.ModelObjectSelector();
        var before = new ArrayList(); var se = ui.GetSelectedObjects(); while (se.MoveNext()) before.Add(se.Current);
        var found = new List<ClashCheckData>(); int reported = -1;
        var done = new ManualResetEventSlim(false);
        var ev = new TSM.Events();
        ev.ClashDetected += d => { lock (found) found.Add(d); };
        ev.ClashCheckDone += n => { reported = n; done.Set(); };
        ev.Register();
        var sw = Stopwatch.StartNew(); bool selected = false, started = false, finished = false; int inView = 0;
        try
        {
            selected = ui.Select(new ArrayList(objs));
            var now = ui.GetSelectedObjects(); while (now.MoveNext()) inView++;
            started = PlainRun ? m.GetClashCheckHandler().RunClashCheck() : m.GetClashCheckHandler().RunClashCheckWithOptions(false, false, 0.0, true);
            finished = started && done.Wait(TimeSpan.FromSeconds(60));
            if (started && !finished) m.GetClashCheckHandler().StopClashCheck();
        }
        finally { ev.UnRegister(); ui.Select(before); }
        List<ClashCheckData> list; lock (found) list = found.ToList();
        o.WriteLine("--- " + title + ": select=" + selected + " (" + inView + " of " + objs.Length + " selected) started=" + started + " finished=" + finished + " clashes=" + list.Count + " reported=" + reported + " " + sw.ElapsedMilliseconds + " ms");
        foreach (var c in list.Take(6)) o.WriteLine("      " + c.Type + ": " + Who(m, c.Object1) + " x " + Who(m, c.Object2));
        if (list.Count > 6) o.WriteLine("      pairs by type: " + string.Join(", ", list.GroupBy(c => Kind(m, c.Object1) + " x " + Kind(m, c.Object2)).Select(g => g.Key + "=" + g.Count())));
    }

    private static string Kind(TSM.Model m, TSM.ModelObject x) => x == null ? "null" : m.SelectModelObject(x.Identifier)?.GetType().Name ?? "event:" + x.GetType().Name;
    private static string Who(TSM.Model m, TSM.ModelObject x) => x == null ? "null" : Kind(m, x) + " " + (Labels.TryGetValue(x.Identifier.ID, out var l) ? l : "id " + x.Identifier.ID);

    private static IEnumerable<T> All<T>(TSM.Model m) where T : TSM.ModelObject
    {
        var e = m.GetModelObjectSelector().GetAllObjectsWithType(new[] { typeof(T) });
        while (e.MoveNext()) if (e.Current is T t) yield return t;
    }

    private static double D(TSM.ModelObject x, string n) { double v = 0; return x.GetReportProperty(n, ref v) ? v : double.NaN; }
    private static string S(TSM.ModelObject x, string n) { string v = ""; return x.GetReportProperty(n, ref v) ? v : ""; }
    private static string M2(double mm2) => Math.Round(mm2 / 1e6, 3).ToString();
    private static string R(Point p) => Math.Round(p.X) + "," + Math.Round(p.Y) + "," + Math.Round(p.Z);
}
