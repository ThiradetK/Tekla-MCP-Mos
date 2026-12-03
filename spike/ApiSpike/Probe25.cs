// Spike S18 (Phase 18): what Tekla actually generates for rebar sets, so previews can predict it.
//   read          read-only: catalog nominal/actual diameters (A2), the rebar properties of one existing set
//   run [keep]    WRITES: test part MCP_S18_BEAM (1000 x 1500 x 800, like footing F1) at x >= 100 m, rebar sets on it:
//                 B1 target spacing: bar count / spacing for several spans
//                 B2 bar end position for leg face contours inset 0/25/50/c+d/2 from the part end, straight and hooked
//                 B4 SHAPE / DIM_A..C of straight, U (custom hook, standard hook, 3 leg faces) and L bars
//                 then deletes everything it made unless keep. Refuses SSMC_Tekla.
//   run2 [keep]   WRITES: B1 spans just above 5 x 175 (sizes 20, 12); hooks with the modifier line at the bar end; custom hook R = set R
//   run3 [keep]   WRITES: B1 boundary for s = 100 / 175 / 300 and 3 / 5 / 8 spaces
// Results 2026-12-03 (Rebar-from-MCP, all test objects deleted): PLAN.md §11.2.2.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Tekla.Structures.Catalogs;
using Tekla.Structures.Geometry3d;
using TSM = Tekla.Structures.Model;

internal static class Probe25
{
    private static TextWriter o;
    private static readonly List<object> Made = new List<object>(); // object: Tekla field types break Main's JIT

    public static int Run(TextWriter w, string[] a)
    {
        o = w;
        var m = new TSM.Model();
        if (!m.GetConnectionStatus()) { o.WriteLine("Not connected"); return 1; }
        var info = m.GetInfo();
        o.WriteLine("model " + info.ModelName + " | " + info.ModelPath);
        var props = ExistingSet(m);
        if (a[0] == "read") { Catalog(props); return 0; }
        if (info.ModelPath.IndexOf("SSMC_Tekla", StringComparison.OrdinalIgnoreCase) >= 0) { o.WriteLine("refused: SSMC_Tekla is read-only"); return 2; }
        if (props == null) { o.WriteLine("no rebar set in the model to copy grade/size from"); return 3; }
        bool keep = a.Contains("keep");
        try
        {
            var beam = new TSM.Beam(new Point(100000, 0, 0), new Point(101000, 0, 0));
            beam.Profile.ProfileString = "800*1500"; beam.Material.MaterialString = "C40"; beam.Name = "MCP_S18_BEAM"; beam.Class = "3";
            beam.CastUnitType = TSM.Part.CastUnitTypeEnum.CAST_IN_PLACE;
            if (!beam.Insert()) throw new Exception("beam insert failed");
            Made.Add(beam); m.CommitChanges();
            var b = new Box(beam);
            o.WriteLine("beam box " + b + " grade=" + props.Grade + " size=" + props.Size + " R=" + props.BendingRadius);
            if (a[0] == "run2") Run2(m, b, beam, props);
            else if (a[0] == "run3") Run3(m, b, beam, props);
            else { B1(m, b, beam, props); B2B4(m, b, beam, props); }
        }
        catch (Exception ex) { o.WriteLine("ERROR " + ex); }
        finally { if (!keep) Cleanup(m); else o.WriteLine("keep: test objects left in the model"); }
        return 0;
    }

    private static TSM.RebarProperties ExistingSet(TSM.Model m)
    {
        var e = m.GetModelObjectSelector().GetAllObjectsWithType(new[] { typeof(TSM.RebarSet) });
        while (e.MoveNext()) { var s = (TSM.RebarSet)e.Current; o.WriteLine("existing set " + s.Identifier.GUID + " " + s.RebarProperties.Grade + " " + s.RebarProperties.Size + " R=" + s.RebarProperties.BendingRadius); return s.RebarProperties; }
        return null;
    }

    private static void Catalog(TSM.RebarProperties props)
    {
        var e = new CatalogHandler().GetRebarItems(); var seen = new HashSet<string>();
        while (e.MoveNext())
        {
            var r = (RebarItem)e.Current;
            if (props != null && r.Grade != props.Grade) continue;
            if (!seen.Add(r.Grade + "|" + r.Size)) continue;
            o.WriteLine("catalog " + r.Grade + " size=" + r.Size + " nominal=" + r.NominalDiameter + " actual=" + r.ActualDiameter + " bend=" + r.BendRadius + " usage=" + r.Usage);
        }
    }

    // ---------- B1: target spacing ----------
    private static void B1(TSM.Model m, Box b, TSM.Beam beam, TSM.RebarProperties p)
    {
        // Spans between the guideline offsets for s = 175: whole, quarter, half, three quarter, and the user's 878 / 1378 cases.
        double s = 175;
        var spans = new[] { 875.0, 878, 918.75, 945, 962.5, 980, 1006.25, 1050, 1137.5, 1312.5, 1378 };
        var sets = new List<(TSM.RebarSet set, double span)>();
        foreach (var span in spans)
        {
            double off = (b.Y1 - b.Y0 - span) / 2;
            var f = b.Face('z', false); f.AdditonalOffset = 50;
            sets.Add((Set(p, beam, "MCP_S18_B1_" + span, new[] { f }, b.P(b.Mx, b.Y0, b.Z0), b.P(b.Mx, b.Y1, b.Z0),
                gl => { gl.Spacing.StartOffset = off; gl.Spacing.EndOffset = off; gl.Spacing.StartOffsetType = TSM.RebarSpacing.OffsetEnum.EXACT; gl.Spacing.EndOffsetType = TSM.RebarSpacing.OffsetEnum.EXACT;
                        gl.Spacing.Zones.Add(new TSM.RebarSpacingZone { Spacing = s, SpacingType = TSM.RebarSpacingZone.SpacingEnum.TARGET, Length = 100, LengthType = TSM.RebarSpacingZone.LengthEnum.RELATIVE }); }), span));
        }
        m.CommitChanges();
        foreach (var (set, span) in sets)
        {
            var ys = Lines(m, set).Select(l => l.Average(q => q.Y)).OrderBy(y => y).ToList();
            if (ys.Count == 0) { o.WriteLine("B1 span " + span + ": no bars"); continue; }
            var gaps = ys.Zip(ys.Skip(1), (x, y) => y - x).ToList();
            o.WriteLine("B1 span " + span + " (" + (span / s).ToString("0.###") + " x 175): bars=" + ys.Count + " first=" + (ys[0] - b.Y0).ToString("0.##") + " last=" + (b.Y1 - ys.Last()).ToString("0.##") +
                " measured span=" + (ys.Last() - ys[0]).ToString("0.##") + " spacing=" + string.Join("/", gaps.Select(g => g.ToString("0.##")).Distinct()));
        }
    }

    // ---------- B2 + B4: bar ends and shape codes ----------
    private static void B2B4(TSM.Model m, Box b, TSM.Beam beam, TSM.RebarProperties p)
    {
        double d = Actual(p);
        var cases = new List<(TSM.RebarSet set, string label)>();
        // Bars along x on the bottom face; one guideline across y with 2 bars.
        Action<TSM.RebarGuideline> two = gl => { gl.Spacing.StartOffset = 300; gl.Spacing.EndOffset = 300; gl.Spacing.StartOffsetType = TSM.RebarSpacing.OffsetEnum.EXACT; gl.Spacing.EndOffsetType = TSM.RebarSpacing.OffsetEnum.EXACT;
            gl.Spacing.Zones.Add(new TSM.RebarSpacingZone { Spacing = 900, SpacingType = TSM.RebarSpacingZone.SpacingEnum.EXACT, Length = 100, LengthType = TSM.RebarSpacingZone.LengthEnum.RELATIVE }); };
        foreach (var inset in new[] { 0, 25, 50, 50 + d / 2 })
        {
            var f = Bottom(b, inset); f.AdditonalOffset = 50;
            cases.Add((Set(p, beam, "MCP_S18_B2_straight_" + inset.ToString("0.#"), new[] { f }, b.P(b.Mx, b.Y0, b.Z0), b.P(b.Mx, b.Y1, b.Z0), two), "straight, contour inset " + inset.ToString("0.#")));
        }
        foreach (var inset in new[] { 0, 25, 50 + d / 2 })
        {
            var f = Bottom(b, inset); f.AdditonalOffset = 50;
            var s = Set(p, beam, "MCP_S18_B2_custom90_" + inset.ToString("0.#"), new[] { f }, b.P(b.Mx, b.Y0, b.Z0), b.P(b.Mx, b.Y1, b.Z0), two);
            Hook(s, b, true, TSM.RebarHookData.RebarHookShapeEnum.CUSTOM_HOOK, 60, 300); Hook(s, b, false, TSM.RebarHookData.RebarHookShapeEnum.CUSTOM_HOOK, 60, 300);
            cases.Add((s, "U custom_hook 90 R60 L300 both ends, contour inset " + inset.ToString("0.#")));
        }
        {
            var f = Bottom(b, 0); f.AdditonalOffset = 50;
            var s = Set(p, beam, "MCP_S18_B4_std90", new[] { f }, b.P(b.Mx, b.Y0, b.Z0), b.P(b.Mx, b.Y1, b.Z0), two);
            Hook(s, b, true, TSM.RebarHookData.RebarHookShapeEnum.HOOK_90_DEGREES, 0, 0); Hook(s, b, false, TSM.RebarHookData.RebarHookShapeEnum.HOOK_90_DEGREES, 0, 0);
            cases.Add((s, "U hook_90_degrees both ends, contour inset 0"));
        }
        {
            var f = Bottom(b, 0); f.AdditonalOffset = 50;
            var s = Set(p, beam, "MCP_S18_B4_L", new[] { f }, b.P(b.Mx, b.Y0, b.Z0), b.P(b.Mx, b.Y1, b.Z0), two);
            Hook(s, b, true, TSM.RebarHookData.RebarHookShapeEnum.CUSTOM_HOOK, 60, 300);
            cases.Add((s, "L custom_hook 90 at x0 only, contour inset 0"));
        }
        {
            // U from 3 leg faces: end face x0, bottom, end face x1 (legs up to 300 mm above the bottom).
            var f0 = End(b, false, 300); var fb = Bottom(b, 0); var f1 = End(b, true, 300);
            foreach (var f in new[] { f0, fb, f1 }) f.AdditonalOffset = 50;
            cases.Add((Set(p, beam, "MCP_S18_B4_U3", new[] { f0, fb, f1 }, b.P(b.Mx, b.Y0, b.Z0), b.P(b.Mx, b.Y1, b.Z0), two), "U from 3 leg faces (ends 300 high)"));
        }
        m.CommitChanges();
        o.WriteLine("actual diameter used for covers: " + d);
        foreach (var (set, label) in cases)
        {
            var r = (TSM.RebarSet)m.SelectModelObject(set.Identifier);
            var bars = Children(r);
            if (bars.Count == 0) { o.WriteLine("B2/B4 " + label + ": no bars"); continue; }
            var bar = bars[0];
            var pts = Points(bar);
            double minX = pts.Min(q => q.X), maxX = pts.Max(q => q.X), maxZ = pts.Max(q => q.Z), minZ = pts.Min(q => q.Z);
            string shape = ""; double da = 0, db = 0, dc = 0; double gd = 0;
            bar.GetReportProperty("SHAPE", ref shape); bar.GetReportProperty("DIM_A", ref da); bar.GetReportProperty("DIM_B", ref db); bar.GetReportProperty("DIM_C", ref dc);
            foreach (TSM.RebarGeometry g in bar.GetRebarGeometries(true)) { gd = g.Diameter; break; }
            o.WriteLine("B2/B4 " + label + ": bars=" + bars.Sum(x => x.GetNumberOfRebars()) + " shape=" + shape + " A=" + da.ToString("0.#") + " B=" + db.ToString("0.#") + " C=" + dc.ToString("0.#") + " geomD=" + gd +
                " | end x0: centre " + (minX - b.X0).ToString("0.##") + " surface " + (minX - b.X0 - d / 2).ToString("0.##") +
                " | end x1: centre " + (b.X1 - maxX).ToString("0.##") + " surface " + (b.X1 - maxX - d / 2).ToString("0.##") +
                " | bottom cover " + (minZ - b.Z0 - d / 2).ToString("0.##") + " top of bar " + (maxZ - b.Z0).ToString("0.##"));
            o.WriteLine("    points: " + string.Join(" ", pts.Select(q => "(" + (q.X - b.X0).ToString("0.#") + "," + (q.Z - b.Z0).ToString("0.#") + ")")));
        }
    }

    // ---------- run2: follow-up after run 1 ----------
    // B1: is the rule "allowed excess" or "span minus bar diameter"? Spans just above 5 x 175, sizes 20 (d 22) and 12 (d 14).
    // B2/B4: hook modifier line at the real bar end; custom hook radius = set radius; U from 3 leg faces with reversed ends.
    private static void Run2(TSM.Model m, Box b, TSM.Beam beam, TSM.RebarProperties p20)
    {
        var p12 = new TSM.RebarProperties { Grade = p20.Grade, Size = "12", BendingRadius = 144 };
        var b1 = new List<(TSM.RebarSet set, double span, string size)>();
        foreach (var (p, spans) in new[] { (p20, new[] { 876.0, 880, 885, 890, 893, 896, 897, 898, 900, 910 }), (p12, new[] { 880.0, 885, 888, 889, 890, 892 }) })
            foreach (var span in spans)
            {
                double off = (b.Y1 - b.Y0 - span) / 2;
                var f = b.Face('z', false); f.AdditonalOffset = 50;
                b1.Add((Set(p, beam, "MCP_S18_R2_B1_" + p.Size + "_" + span, new[] { f }, b.P(b.Mx, b.Y0, b.Z0), b.P(b.Mx, b.Y1, b.Z0),
                    gl => { gl.Spacing.StartOffset = off; gl.Spacing.EndOffset = off; gl.Spacing.StartOffsetType = TSM.RebarSpacing.OffsetEnum.EXACT; gl.Spacing.EndOffsetType = TSM.RebarSpacing.OffsetEnum.EXACT;
                            gl.Spacing.Zones.Add(new TSM.RebarSpacingZone { Spacing = 175, SpacingType = TSM.RebarSpacingZone.SpacingEnum.TARGET, Length = 100, LengthType = TSM.RebarSpacingZone.LengthEnum.RELATIVE }); }), span, p.Size));
            }
        double d = Actual(p20);
        Action<TSM.RebarGuideline> two = gl => { gl.Spacing.StartOffset = 300; gl.Spacing.EndOffset = 300; gl.Spacing.StartOffsetType = TSM.RebarSpacing.OffsetEnum.EXACT; gl.Spacing.EndOffsetType = TSM.RebarSpacing.OffsetEnum.EXACT;
            gl.Spacing.Zones.Add(new TSM.RebarSpacingZone { Spacing = 900, SpacingType = TSM.RebarSpacingZone.SpacingEnum.EXACT, Length = 100, LengthType = TSM.RebarSpacingZone.LengthEnum.RELATIVE }); };
        var cases = new List<(TSM.RebarSet set, string label)>();
        TSM.RebarSet U(string name, TSM.RebarProperties p, double inset, double hookAt, TSM.RebarHookData.RebarHookShapeEnum shape, double r, double len)
        {
            var f = Bottom(b, inset); f.AdditonalOffset = 50;
            var s = Set(p, beam, name, new[] { f }, b.P(b.Mx, b.Y0, b.Z0), b.P(b.Mx, b.Y1, b.Z0), two);
            HookAt(s, b, b.X0 + hookAt, shape, r, len); HookAt(s, b, b.X1 - hookAt, shape, r, len);
            return s;
        }
        var cust = TSM.RebarHookData.RebarHookShapeEnum.CUSTOM_HOOK; var std = TSM.RebarHookData.RebarHookShapeEnum.HOOK_90_DEGREES;
        cases.Add((U("MCP_S18_R2_c60_in25", p20, 25, 25, cust, 60, 300), "U custom R60 L300, inset 25, modifier at x=25"));
        cases.Add((U("MCP_S18_R2_c60_in61", p20, 50 + d / 2, 50 + d / 2, cust, 60, 300), "U custom R60 L300, inset 61, modifier at x=61"));
        cases.Add((U("MCP_S18_R2_c60_in61_near", p20, 50 + d / 2, 50 + d / 2 + 100, cust, 60, 300), "U custom R60 L300, inset 61, modifier at x=161 (100 from end)"));
        cases.Add((U("MCP_S18_R2_c240_in0", p20, 0, 1, cust, 240, 300), "U custom R240 (= set R) L300, inset 0"));
        var p60 = new TSM.RebarProperties { Grade = p20.Grade, Size = p20.Size, BendingRadius = 60 };
        cases.Add((U("MCP_S18_R2_c60_setR60", p60, 0, 1, cust, 60, 300), "U custom R60 L300 with set R60, inset 0"));
        cases.Add((U("MCP_S18_R2_std_in61", p20, 50 + d / 2, 50 + d / 2, std, 0, 0), "U hook_90_degrees, inset 61, modifier at x=61"));
        {
            var f0 = End(b, false, 300); var fb = Bottom(b, 0); var f1 = End(b, true, 300);
            foreach (var f in new[] { f0, fb, f1 }) f.AdditonalOffset = 50;
            f0.Reversed = true; f1.Reversed = true;
            cases.Add((Set(p20, beam, "MCP_S18_R2_U3rev", new[] { f0, fb, f1 }, b.P(b.Mx, b.Y0, b.Z0), b.P(b.Mx, b.Y1, b.Z0), two), "U from 3 leg faces, end faces reversed"));
            var g0 = End(b, false, 300); var gb = Bottom(b, 0); var g1 = End(b, true, 300);
            foreach (var f in new[] { g0, gb, g1 }) f.AdditonalOffset = 50;
            cases.Add((Set(p20, beam, "MCP_S18_R2_U3order", new[] { gb, g0, g1 }, b.P(b.Mx, b.Y0, b.Z0), b.P(b.Mx, b.Y1, b.Z0), two), "U from 3 leg faces, bottom first"));
        }
        m.CommitChanges();
        foreach (var (set, span, size) in b1)
        {
            var ys = Lines(m, set).Select(l => l.Average(q => q.Y)).OrderBy(y => y).ToList();
            if (ys.Count == 0) { o.WriteLine("B1 size " + size + " span " + span + ": no bars"); continue; }
            var gaps = ys.Zip(ys.Skip(1), (x, y) => y - x).ToList();
            o.WriteLine("B1 size " + size + " span " + span + " (" + (span / 175).ToString("0.####") + "): bars=" + ys.Count + " spaces=" + (ys.Count - 1) + " spacing=" + string.Join("/", gaps.Select(g => g.ToString("0.##")).Distinct()));
        }
        foreach (var (set, label) in cases) Report(m, b, set, label, d);
    }

    // B1 rule: "fraction of a space <= 0.1" vs "excess per space <= 3.5 mm": they differ for other space counts and spacings.
    private static void Run3(TSM.Model m, Box b, TSM.Beam beam, TSM.RebarProperties p)
    {
        var list = new List<(TSM.RebarSet set, double span, double s)>();
        foreach (var (s, spans) in new[] { (175.0, new[] { 892.4, 892.5, 892.6, 1415, 1420, 1425 }), (100.0, new[] { 508.0, 509, 510, 511, 512, 805, 812, 815 }), (300.0, new[] { 928.0, 932, 935 }) })
            foreach (var span in spans)
            {
                double off = (b.Y1 - b.Y0 - span) / 2; double sp = s;
                var f = b.Face('z', false); f.AdditonalOffset = 50;
                list.Add((Set(p, beam, "MCP_S18_R3_" + s + "_" + span, new[] { f }, b.P(b.Mx, b.Y0, b.Z0), b.P(b.Mx, b.Y1, b.Z0),
                    gl => { gl.Spacing.StartOffset = off; gl.Spacing.EndOffset = off; gl.Spacing.StartOffsetType = TSM.RebarSpacing.OffsetEnum.EXACT; gl.Spacing.EndOffsetType = TSM.RebarSpacing.OffsetEnum.EXACT;
                            gl.Spacing.Zones.Add(new TSM.RebarSpacingZone { Spacing = sp, SpacingType = TSM.RebarSpacingZone.SpacingEnum.TARGET, Length = 100, LengthType = TSM.RebarSpacingZone.LengthEnum.RELATIVE }); }), span, s));
            }
        m.CommitChanges();
        foreach (var (set, span, s) in list)
        {
            var ys = Lines(m, set).Select(l => l.Average(q => q.Y)).OrderBy(y => y).ToList();
            var gaps = ys.Zip(ys.Skip(1), (x, y) => y - x).ToList();
            o.WriteLine("B1 s=" + s + " span " + span + " (" + (span / s).ToString("0.####") + "): spaces=" + (ys.Count - 1) + " spacing=" + string.Join("/", gaps.Select(g => g.ToString("0.###")).Distinct()));
        }
    }

    private static void Report(TSM.Model m, Box b, TSM.RebarSet set, string label, double d)
    {
        var r = (TSM.RebarSet)m.SelectModelObject(set.Identifier);
        var bars = Children(r);
        if (bars.Count == 0) { o.WriteLine("B2/B4 " + label + ": no bars"); return; }
        var bar = bars[0]; var pts = Points(bar);
        string shape = ""; double da = 0, db = 0, dc = 0;
        bar.GetReportProperty("SHAPE", ref shape); bar.GetReportProperty("DIM_A", ref da); bar.GetReportProperty("DIM_B", ref db); bar.GetReportProperty("DIM_C", ref dc);
        o.WriteLine("B2/B4 " + label + ": shape=" + shape + " A=" + da.ToString("0.#") + " B=" + db.ToString("0.#") + " C=" + dc.ToString("0.#") +
            " | x0 end surface " + (pts.Min(q => q.X) - b.X0 - d / 2).ToString("0.##") + " | top of bar " + (pts.Max(q => q.Z) - b.Z0).ToString("0.##"));
        o.WriteLine("    points: " + string.Join(" ", pts.Select(q => "(" + (q.X - b.X0).ToString("0.#") + "," + (q.Z - b.Z0).ToString("0.#") + ")")));
    }

    private static void HookAt(TSM.RebarSet s, Box b, double x, TSM.RebarHookData.RebarHookShapeEnum shape, double radius, double length)
    {
        var hk = new TSM.RebarEndDetailModifier { Father = s, EndType = TSM.RebarEndDetailModifier.EndTypeEnum.HOOK };
        hk.Curve.AddContourPoint(new TSM.ContourPoint(b.P(x, b.Y0, b.Z0), null)); hk.Curve.AddContourPoint(new TSM.ContourPoint(b.P(x, b.Y1, b.Z0), null));
        hk.RebarHook.Shape = shape;
        if (shape == TSM.RebarHookData.RebarHookShapeEnum.CUSTOM_HOOK) { hk.RebarHook.Angle = 90; hk.RebarHook.Radius = radius; hk.RebarHook.Length = length; }
        bool ok = hk.Insert(); if (ok) Made.Add(hk);
        if (!ok) o.WriteLine("   hook at x=" + (x - b.X0) + " insert=false");
    }

    private static double Actual(TSM.RebarProperties p)
    {
        var e = new CatalogHandler().GetRebarItems();
        while (e.MoveNext()) { var r = (RebarItem)e.Current; if (r.Grade == p.Grade && r.Size == p.Size) return r.ActualDiameter; }
        throw new Exception("grade/size not in catalog");
    }

    private static void Hook(TSM.RebarSet s, Box b, bool atX0, TSM.RebarHookData.RebarHookShapeEnum shape, double radius, double length)
    {
        var hk = new TSM.RebarEndDetailModifier { Father = s, EndType = TSM.RebarEndDetailModifier.EndTypeEnum.HOOK };
        double x = atX0 ? b.X0 + 1 : b.X1 - 1;
        hk.Curve.AddContourPoint(new TSM.ContourPoint(b.P(x, b.Y0, b.Z0), null)); hk.Curve.AddContourPoint(new TSM.ContourPoint(b.P(x, b.Y1, b.Z0), null));
        hk.RebarHook.Shape = shape;
        if (shape == TSM.RebarHookData.RebarHookShapeEnum.CUSTOM_HOOK) { hk.RebarHook.Angle = 90; hk.RebarHook.Radius = radius; hk.RebarHook.Length = length; }
        bool ok = hk.Insert(); if (ok) Made.Add(hk);
        o.WriteLine("   hook " + shape + " at " + (atX0 ? "x0" : "x1") + " insert=" + ok);
    }

    private static TSM.RebarLegFace Bottom(Box b, double inset)
    {
        var f = new TSM.RebarLegFace { OffsetType = TSM.RebarLegFace.OffsetTypeEnum.FROM_LEGFACE_BAR_EDGE };
        foreach (var q in new[] { b.P(b.X0 + inset, b.Y0, b.Z0), b.P(b.X1 - inset, b.Y0, b.Z0), b.P(b.X1 - inset, b.Y1, b.Z0), b.P(b.X0 + inset, b.Y1, b.Z0) })
            f.Contour.AddContourPoint(new TSM.ContourPoint(q, null));
        return f;
    }

    private static TSM.RebarLegFace End(Box b, bool atX1, double height)
    {
        var f = new TSM.RebarLegFace { OffsetType = TSM.RebarLegFace.OffsetTypeEnum.FROM_LEGFACE_BAR_EDGE };
        double x = atX1 ? b.X1 : b.X0;
        foreach (var q in new[] { b.P(x, b.Y0, b.Z0), b.P(x, b.Y1, b.Z0), b.P(x, b.Y1, b.Z0 + height), b.P(x, b.Y0, b.Z0 + height) })
            f.Contour.AddContourPoint(new TSM.ContourPoint(q, null));
        return f;
    }

    private static TSM.RebarSet Set(TSM.RebarProperties p, TSM.Part father, string name, TSM.RebarLegFace[] faces, Point g0, Point g1, Action<TSM.RebarGuideline> spacing)
    {
        var s = new TSM.RebarSet { LayerOrderNumber = 1, FatherPart = father };
        s.RebarProperties.Name = name; s.RebarProperties.Grade = p.Grade; s.RebarProperties.Size = p.Size; s.RebarProperties.Class = 7; s.RebarProperties.BendingRadius = p.BendingRadius;
        foreach (var f in faces) s.LegFaces.Add(f);
        var gl = new TSM.RebarGuideline();
        gl.Curve.AddContourPoint(new TSM.ContourPoint(g0, null)); gl.Curve.AddContourPoint(new TSM.ContourPoint(g1, null));
        gl.Spacing.InheritFromPrimary = false;
        spacing(gl);
        s.Guidelines.Add(gl);
        bool ok = s.Insert();
        o.WriteLine(name + " insert=" + ok);
        if (ok) Made.Add(s);
        return s;
    }

    private static List<TSM.Reinforcement> Children(TSM.RebarSet s)
    {
        var list = new List<TSM.Reinforcement>(); var e = s.GetReinforcements();
        while (e.MoveNext()) if (e.Current is TSM.Reinforcement r) list.Add(r);
        return list;
    }

    private static List<Point> Points(TSM.Reinforcement r)
    {
        var pts = new List<Point>();
        foreach (TSM.RebarGeometry g in r.GetRebarGeometries(true)) { foreach (Point q in g.Shape.Points) pts.Add(q); break; }
        return pts;
    }

    private static List<List<Point>> Lines(TSM.Model m, TSM.RebarSet s)
    {
        var r = (TSM.RebarSet)m.SelectModelObject(s.Identifier); var lines = new List<List<Point>>();
        foreach (var bar in Children(r)) foreach (TSM.RebarGeometry g in bar.GetRebarGeometries(true)) lines.Add(g.Shape.Points.Cast<Point>().ToList());
        return lines;
    }

    private static void Cleanup(TSM.Model m)
    {
        for (int i = Made.Count - 1; i >= 0; i--) { try { ((TSM.ModelObject)Made[i]).Delete(); } catch { } }
        m.CommitChanges();
        var en = m.GetModelObjectSelector().GetObjectsByBoundingBox(new Point(99000, -2000, -2000), new Point(102000, 2000, 2000));
        int left = 0; while (en.MoveNext()) { left++; o.WriteLine("LEFT " + en.Current.GetType().Name + " " + en.Current.Identifier.GUID); }
        o.WriteLine("cleanup: objects left in test area=" + left);
    }

    private sealed class Box
    {
        public double X0, X1, Y0, Y1, Z0, Z1;
        public Box(TSM.Part p) { var s = p.GetSolid(); X0 = s.MinimumPoint.X; Y0 = s.MinimumPoint.Y; Z0 = s.MinimumPoint.Z; X1 = s.MaximumPoint.X; Y1 = s.MaximumPoint.Y; Z1 = s.MaximumPoint.Z; }
        public double Mx => (X0 + X1) / 2;
        public Point P(double x, double y, double z) => new Point(x, y, z);
        public override string ToString() => $"x {X0:0}..{X1:0} y {Y0:0}..{Y1:0} z {Z0:0}..{Z1:0}";
        public TSM.RebarLegFace Face(char axis, bool max)
        {
            var f = new TSM.RebarLegFace { OffsetType = TSM.RebarLegFace.OffsetTypeEnum.FROM_LEGFACE_BAR_EDGE };
            double z = max ? Z1 : Z0;
            foreach (var q in new[] { P(X0, Y0, z), P(X1, Y0, z), P(X1, Y1, z), P(X0, Y1, z) }) f.Contour.AddContourPoint(new TSM.ContourPoint(q, null));
            return f;
        }
    }
}
