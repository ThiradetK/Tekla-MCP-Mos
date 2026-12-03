// Spike S19 (Phase 19, C2): part UDAs of "Concrete covers for rebar sets" (objects_rebar_set.inp: __CovThickCoordSys option,
// __CovThickTop/Bottom/Sides/Front/Back/Start/End distances) and their effect on rebar sets.
//   run2 [keep] WRITES: same test beam; distinct values in every __CovThick* field, then coord 0/1/2/3: which field moves the bars
//   read        read-only: every __Cov* UDA on the concrete parts of the open model (int / double / string tables)
//   run [keep]  WRITES: test part MCP_S19_BEAM (1000 x 1500 x 800) at x 100000..101000 with two bottom rebar sets:
//               S1 leg face FROM_CONCRETE_COVER (offset 0), S2 FROM_LEGFACE_BAR_EDGE + AdditonalOffset 50.
//               Measures the bottom cover of both sets, then sets the part UDAs (global: coord 1, bottom 70; then local: coord 2, ...)
//               with SetUserProperty + Modify + CommitChanges and measures again (sets not touched). Deletes everything unless keep.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Tekla.Structures.Geometry3d;
using TSM = Tekla.Structures.Model;

internal static class Probe26
{
    private static TextWriter o;
    private static readonly string[] Keys = { "__CovThickCoordSys", "__CovThickTop", "__CovThickBottom", "__CovThickSides", "__CovThickFront", "__CovThickBack", "__CovThickStart", "__CovThickEnd" };

    public static int Run(TextWriter w, string[] a)
    {
        o = w;
        var m = new TSM.Model();
        if (!m.GetConnectionStatus()) { o.WriteLine("Not connected"); return 1; }
        var info = m.GetInfo();
        o.WriteLine("model " + info.ModelName + " | " + info.ModelPath);
        if (a[0] == "read") return Read(m);
        if (info.ModelPath.IndexOf("SSMC_Tekla", StringComparison.OrdinalIgnoreCase) >= 0) { o.WriteLine("refused: SSMC_Tekla is read-only"); return 2; }
        bool keep = a.Contains("keep");
        var made = new List<object>();
        try
        {
            var beam = new TSM.Beam(new Point(100000, 0, 0), new Point(101000, 0, 0));
            beam.Profile.ProfileString = "800*1500"; beam.Material.MaterialString = "C40"; beam.Name = "MCP_S19_BEAM"; beam.Class = "3";
            beam.CastUnitType = TSM.Part.CastUnitTypeEnum.CAST_IN_PLACE;
            if (!beam.Insert()) throw new Exception("beam insert failed");
            made.Add(beam); m.CommitChanges();
            Uda(beam, "new beam");
            if (a[0] == "run2")
            {
                // distinct values per field, then each coord value: which field drives the bottom, the x ends (beam axis) and the y sides
                var r1 = Set(m, beam, TSM.RebarLegFace.OffsetTypeEnum.FROM_CONCRETE_COVER, 0, "S19_1"); made.Insert(0, r1);
                var r3 = SideSet(m, beam); made.Insert(0, r3);
                foreach (var kv in new[] { ("__CovThickTop", 61.0), ("__CovThickBottom", 71.0), ("__CovThickSides", 55.0), ("__CovThickFront", 41.0), ("__CovThickBack", 42.0), ("__CovThickStart", 43.0), ("__CovThickEnd", 44.0) })
                    beam.SetUserProperty(kv.Item1, kv.Item2);
                foreach (int c in new[] { 0, 1, 2, 3 })
                {
                    Try("coord=" + c, () => beam.SetUserProperty("__CovThickCoordSys", c) && beam.Modify());
                    m.CommitChanges();
                    Measure(m, "coord " + c + " (top 61, bottom 71, sides 55, front 41, back 42, start 43, end 44)", r1, r3);
                }
                return 0;
            }
            var s1 = Set(m, beam, TSM.RebarLegFace.OffsetTypeEnum.FROM_CONCRETE_COVER, 0, "S19_1"); made.Insert(0, s1);
            var s2 = Set(m, beam, TSM.RebarLegFace.OffsetTypeEnum.FROM_LEGFACE_BAR_EDGE, 50, "S19_2"); made.Insert(0, s2);
            Measure(m, "before UDAs", s1, s2);

            Try("SetUserProperty coord=1 (int)", () => beam.SetUserProperty("__CovThickCoordSys", 1));
            Try("SetUserProperty bottom=70.0 (double)", () => beam.SetUserProperty("__CovThickBottom", 70.0));
            Try("SetUserProperty top=60.0, sides=55.0", () => beam.SetUserProperty("__CovThickTop", 60.0) && beam.SetUserProperty("__CovThickSides", 55.0));
            Try("beam.Modify", () => beam.Modify());
            m.CommitChanges();
            Uda(beam, "after global 1 / bottom 70 / top 60 / sides 55");
            Measure(m, "after global UDAs (sets untouched)", s1, s2);
            Try("s1.Modify (no change)", () => { s1.Select(); return s1.Modify(); });
            m.CommitChanges();
            Measure(m, "after s1.Modify", s1, s2);

            Try("SetUserProperty coord=2, bottom=80, start=90, end=100", () => beam.SetUserProperty("__CovThickCoordSys", 2) && beam.SetUserProperty("__CovThickBottom", 80.0) && beam.SetUserProperty("__CovThickStart", 90.0) && beam.SetUserProperty("__CovThickEnd", 100.0));
            Try("beam.Modify", () => beam.Modify());
            m.CommitChanges();
            Uda(beam, "after local 2 / bottom 80 / start 90 / end 100");
            Measure(m, "after local UDAs", s1, s2);
            Try("SetUserProperty coord=0 (reset)", () => beam.SetUserProperty("__CovThickCoordSys", 0) && beam.Modify());
            m.CommitChanges();
            Uda(beam, "after coord 0");
            Measure(m, "after coord 0", s1, s2);
        }
        catch (Exception ex) { o.WriteLine("ERROR " + ex); }
        finally
        {
            if (keep) o.WriteLine("keep: test objects left in the model");
            else
            {
                foreach (var x in made) { var mo = (TSM.ModelObject)x; try { mo.Select(); o.WriteLine("delete " + mo.GetType().Name + "=" + mo.Delete()); } catch (Exception ex) { o.WriteLine("delete failed " + ex.Message); } }
                m.CommitChanges();
                var left = m.GetModelObjectSelector().GetObjectsByBoundingBox(new Point(99900, -900, -900), new Point(101100, 900, 100));
                int n = 0; while (left.MoveNext()) n++;
                o.WriteLine("objects left in the test box: " + n);
            }
        }
        return 0;
    }

    private static int Read(TSM.Model m)
    {
        var e = m.GetModelObjectSelector().GetAllObjectsWithType(TSM.ModelObject.ModelObjectEnum.BEAM);
        int parts = 0, withUda = 0;
        while (e.MoveNext())
        {
            if (!(e.Current is TSM.Part p) || !p.Material.MaterialString.StartsWith("C")) continue;
            parts++;
            var all = All(p);
            if (all.Count == 0) continue;
            withUda++;
            o.WriteLine(p.Name + " " + p.Profile.ProfileString + " " + p.Identifier.GUID + ": " + string.Join(", ", all));
        }
        o.WriteLine("concrete beams/columns: " + parts + ", with __Cov* UDAs: " + withUda);
        var rs = m.GetModelObjectSelector().GetAllObjectsWithType(new[] { typeof(TSM.RebarSet) });
        var types = new Dictionary<string, int>();
        while (rs.MoveNext()) foreach (var lf in ((TSM.RebarSet)rs.Current).LegFaces) { string k = lf.OffsetType.ToString(); types[k] = types.TryGetValue(k, out var c) ? c + 1 : 1; }
        o.WriteLine("leg face offset types of existing sets: " + string.Join(", ", types.Select(kv => kv.Key + "=" + kv.Value)));
        return 0;
    }

    private static List<string> All(TSM.ModelObject p)
    {
        var r = new List<string>();
        var ints = new Hashtable(); var dbls = new Hashtable(); var all = new Hashtable();
        p.GetIntegerUserProperties(ref ints); p.GetDoubleUserProperties(ref dbls); p.GetAllUserProperties(ref all);
        foreach (DictionaryEntry kv in ints) if (((string)kv.Key).StartsWith("__Cov")) r.Add("int " + kv.Key + "=" + kv.Value);
        foreach (DictionaryEntry kv in dbls) if (((string)kv.Key).StartsWith("__Cov")) r.Add("dbl " + kv.Key + "=" + kv.Value);
        foreach (DictionaryEntry kv in all) if (((string)kv.Key).StartsWith("__Cov")) r.Add("all " + kv.Key + "=" + kv.Value + " (" + kv.Value?.GetType().Name + ")");
        return r;
    }

    private static void Uda(TSM.Part p, string label)
    {
        var r = All(p);
        int ci = int.MinValue; double d = double.NaN; string s = null;
        bool okI = p.GetUserProperty("__CovThickCoordSys", ref ci); bool okD = p.GetUserProperty("__CovThickBottom", ref d); bool okS = p.GetUserProperty("__CovThickCoordSys", ref s);
        o.WriteLine("  [" + label + "] UDAs: " + (r.Count == 0 ? "none" : string.Join(", ", r)) + " | GetUserProperty coord int " + okI + "=" + ci + ", bottom double " + okD + "=" + d + ", coord string " + okS + "=" + s);
    }

    private static TSM.RebarSet Set(TSM.Model m, TSM.Part beam, TSM.RebarLegFace.OffsetTypeEnum type, double add, string name)
    {
        var s = new TSM.RebarSet { LayerOrderNumber = 1, FatherPart = beam };
        s.RebarProperties.Name = name; s.RebarProperties.Grade = "SD40"; s.RebarProperties.Size = "20"; s.RebarProperties.Class = 1; s.RebarProperties.BendingRadius = 40;
        var lf = new TSM.RebarLegFace { OffsetType = type, AdditonalOffset = add };
        foreach (var p in new[] { new Point(100000, -750, -800), new Point(101000, -750, -800), new Point(101000, 750, -800), new Point(100000, 750, -800) }) lf.Contour.AddContourPoint(new TSM.ContourPoint(p, null));
        s.LegFaces.Add(lf);
        var g = new TSM.RebarGuideline();
        g.Curve.AddContourPoint(new TSM.ContourPoint(new Point(100000, -750, -800), null)); g.Curve.AddContourPoint(new TSM.ContourPoint(new Point(100000, 750, -800), null));
        g.Spacing.InheritFromPrimary = false; g.Spacing.StartOffset = 100; g.Spacing.EndOffset = 100;
        g.Spacing.StartOffsetType = TSM.RebarSpacing.OffsetEnum.EXACT; g.Spacing.EndOffsetType = TSM.RebarSpacing.OffsetEnum.EXACT;
        g.Spacing.Zones.Add(new TSM.RebarSpacingZone { Spacing = 300, SpacingType = TSM.RebarSpacingZone.SpacingEnum.EXACT, Length = 100, LengthType = TSM.RebarSpacingZone.LengthEnum.RELATIVE });
        s.Guidelines.Add(g);
        o.WriteLine("insert " + name + " (" + type + ", add " + add + ") = " + s.Insert());
        m.CommitChanges();
        return s;
    }

    /// <summary>Set on the y = -750 side face (vertical bars), FROM_CONCRETE_COVER: its distance to that face shows the side cover.</summary>
    private static TSM.RebarSet SideSet(TSM.Model m, TSM.Part beam)
    {
        var s = new TSM.RebarSet { LayerOrderNumber = 1, FatherPart = beam };
        s.RebarProperties.Name = "S19_SIDE"; s.RebarProperties.Grade = "SD40"; s.RebarProperties.Size = "20"; s.RebarProperties.Class = 1; s.RebarProperties.BendingRadius = 40;
        var lf = new TSM.RebarLegFace { OffsetType = TSM.RebarLegFace.OffsetTypeEnum.FROM_CONCRETE_COVER, AdditonalOffset = 0 };
        foreach (var p in new[] { new Point(100000, -750, -800), new Point(101000, -750, -800), new Point(101000, -750, 0), new Point(100000, -750, 0) }) lf.Contour.AddContourPoint(new TSM.ContourPoint(p, null));
        s.LegFaces.Add(lf);
        var g = new TSM.RebarGuideline();
        g.Curve.AddContourPoint(new TSM.ContourPoint(new Point(100000, -750, -400), null)); g.Curve.AddContourPoint(new TSM.ContourPoint(new Point(101000, -750, -400), null));
        g.Spacing.InheritFromPrimary = false; g.Spacing.StartOffset = 100; g.Spacing.EndOffset = 100;
        g.Spacing.StartOffsetType = TSM.RebarSpacing.OffsetEnum.EXACT; g.Spacing.EndOffsetType = TSM.RebarSpacing.OffsetEnum.EXACT;
        g.Spacing.Zones.Add(new TSM.RebarSpacingZone { Spacing = 400, SpacingType = TSM.RebarSpacingZone.SpacingEnum.EXACT, Length = 100, LengthType = TSM.RebarSpacingZone.LengthEnum.RELATIVE });
        s.Guidelines.Add(g);
        o.WriteLine("insert S19_SIDE = " + s.Insert());
        m.CommitChanges();
        return s;
    }

    /// <summary>Bottom cover (lowest bar centre − (−800) − r) and end cover (bar tip to x faces) of each set.</summary>
    private static void Measure(TSM.Model m, string label, params TSM.RebarSet[] sets)
    {
        o.WriteLine("  [" + label + "]");
        foreach (var s0 in sets)
        {
            var s = (TSM.RebarSet)m.SelectModelObject(s0.Identifier);
            double zMin = double.MaxValue, xMin = double.MaxValue, xMax = double.MinValue, d = 0; int n = 0;
            var e = s.GetReinforcements();
            while (e.MoveNext())
                foreach (TSM.RebarGeometry g in ((TSM.Reinforcement)e.Current).GetRebarGeometries(true))
                {
                    n++; d = g.Diameter;
                    foreach (Point p in g.Shape.Points) { zMin = Math.Min(zMin, p.Z); xMin = Math.Min(xMin, p.X); xMax = Math.Max(xMax, p.X); }
                }
            double yMin = double.MaxValue, zMax = double.MinValue;
            var e2 = s.GetReinforcements();
            while (e2.MoveNext()) foreach (TSM.RebarGeometry g in ((TSM.Reinforcement)e2.Current).GetRebarGeometries(true)) foreach (Point p in g.Shape.Points) { yMin = Math.Min(yMin, p.Y); zMax = Math.Max(zMax, p.Z); }
            o.WriteLine("    " + s.RebarProperties.Name + ": y-side cover " + Math.Round(yMin + 750 - d / 2, 1) + ", top tip " + Math.Round(-zMax, 1));
            o.WriteLine("    " + s.RebarProperties.Name + ": bars " + n + ", bottom cover " + Math.Round(zMin + 800 - d / 2, 1) + ", tips x " + Math.Round(xMin - 100000, 1) + " / " + Math.Round(101000 - xMax, 1)
                        + ", leg face " + string.Join(" ", s.LegFaces.Select(f => f.OffsetType + " add " + f.AdditonalOffset)));
        }
    }

    private static void Try(string label, Func<bool> f)
    {
        try { o.WriteLine("  " + label + ": " + f()); }
        catch (Exception ex) { o.WriteLine("  " + label + ": threw " + ex.GetType().Name + ": " + ex.GetBaseException().Message); }
    }
}
