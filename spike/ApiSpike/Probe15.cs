// Phase 9 spike S9 (+ S10 survey). WRITES to the model: creates MCP_S9 test objects at x >= 100 m, then deletes them.
// Questions: does a RebarSet take cover from the part; are child bars there right after Insert / CommitChanges;
// do standard shapes work; do modifiers / additions insert; what do selectors return (double counting).
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Tekla.Structures.Catalogs;
using Tekla.Structures.Geometry3d;
using Tekla.Structures.Model;
using TSM = Tekla.Structures.Model;

internal static class Probe15
{
    private static TextWriter o;
    private static readonly List<object> Made = new List<object>(); // object: field types load when Main is JIT-compiled, before the resolver

    /// <summary>Follow-up: leg surfaces, stirrup shape variants, explicit spacing offsets.</summary>
    public static int Followup(TextWriter w)
    {
        o = w;
        var m = new TSM.Model();
        if (!m.GetConnectionStatus()) { o.WriteLine("Not connected"); return 1; }
        var rebar = PickRebar();
        try
        {
            var beam = Part(new Beam(new Point(100000, 0, 0), new Point(106000, 0, 0)), "500*300", "C40", "MCP_S9_BEAM");
            m.CommitChanges();
            var b = new Box(beam);
            var sets = new List<RebarSet>();
            // E: bottom bars, explicit spacing: start/end offset 0 EXACT, exact spacing 50.
            var e = Set(rebar, beam, "MCP_S9_E", 1, new[] { b.Face('z', false) }, b.P(b.Mx, b.Y0, b.Z0), b.P(b.Mx, b.Y1, b.Z0), 50, false, 0,
                gl => { gl.Spacing.StartOffset = 0; gl.Spacing.EndOffset = 0; gl.Spacing.StartOffsetType = RebarSpacing.OffsetEnum.EXACT; gl.Spacing.EndOffsetType = RebarSpacing.OffsetEnum.EXACT; gl.Spacing.Zones[0].SpacingType = RebarSpacingZone.SpacingEnum.EXACT; });
            sets.Add(e);
            // Stirrup variants, guideline along the beam on the bottom face.
            sets.Add(Set(rebar, beam, "MCP_S9_V1_open", 1, new[] { b.Face('z', false), b.Face('y', true), b.Face('z', true), b.Face('y', false) }, b.P(b.X0, b.My, b.Z0), b.P(b.X1, b.My, b.Z0), 1000, false));
            sets.Add(Set(rebar, beam, "MCP_S9_V2_U", 1, new[] { b.Face('y', false), b.Face('z', false), b.Face('y', true) }, b.P(b.X0, b.My, b.Z0), b.P(b.X1, b.My, b.Z0), 1000, false));
            var rev = new[] { b.Face('z', false), b.Face('y', true), b.Face('z', true), b.Face('y', false) };
            rev[2].Reversed = true; rev[3].Reversed = true;
            sets.Add(Set(rebar, beam, "MCP_S9_V3_rev34", 1, rev, b.P(b.X0, b.My, b.Z0), b.P(b.X1, b.My, b.Z0), 1000, true));
            var allRev = new[] { b.Face('z', false), b.Face('y', true), b.Face('z', true), b.Face('y', false) };
            foreach (var f in allRev) f.Reversed = true;
            sets.Add(Set(rebar, beam, "MCP_S9_V4_revall", 1, allRev, b.P(b.X0, b.My, b.Z0), b.P(b.X1, b.My, b.Z0), 1000, true));
            m.CommitChanges();
            foreach (var s in sets)
            {
                var r = (RebarSet)Reselect(m, s);
                var ce = r.GetReinforcements(); var lines = new List<string>();
                while (ce.MoveNext())
                {
                    var bar = (Reinforcement)ce.Current;
                    foreach (RebarGeometry g in bar.GetRebarGeometries(true))
                        lines.Add(string.Join(" ", g.Shape.Points.Cast<Point>().Select(p => "(" + p.X.ToString("0") + "," + p.Y.ToString("0") + "," + p.Z.ToString("0") + ")")) + " d=" + g.Diameter.ToString("0.#"));
                    if (lines.Count == 1) o.WriteLine("   " + s.RebarProperties.Name + " bar father=" + (bar.Father?.Identifier.GUID.ToString() ?? "null") + " class=" + bar.Class);
                }
                o.WriteLine(s.RebarProperties.Name + ": bars=" + lines.Count + (s.RebarProperties.Name.StartsWith("MCP_S9_E") ? "\n     " + string.Join("\n     ", lines) : " first=" + lines.FirstOrDefault()));
                int ls = 0; var le = r.GetRebarLegSurfaces(); while (le.MoveNext()) { ls++; var f = (RebarLegSurfaceObject)le.Current; o.WriteLine("   leg surface layer=" + f.LayerNumber + " offsetType=" + f.OffsetType + " offset=" + f.Offset + " additional=" + f.AdditionalOffset); }
                int ls2 = 0; var le2 = s.GetRebarLegSurfaces(); while (le2.MoveNext()) ls2++;
                o.WriteLine("   leg surfaces: reselected=" + ls + " original=" + ls2 + " legfaces=" + r.LegFaces.Count + " guidelines=" + r.Guidelines.Count +
                    " spacing start=" + r.Guidelines[0].Spacing.StartOffset + "/" + r.Guidelines[0].Spacing.StartOffsetType + " end=" + r.Guidelines[0].Spacing.EndOffset + " addoff=" + r.LegFaces[0].AdditonalOffset);
            }
            o.WriteLine("typeof(RebarLegSurfaceObject) in model=" + Count(m.GetModelObjectSelector().GetAllObjectsWithType(new[] { typeof(RebarLegSurfaceObject) })));
        }
        catch (Exception ex) { o.WriteLine("ERROR " + ex); }
        finally { Cleanup(m); }
        return 0;
    }

    /// <summary>Leg face Offset/OffsetType: does FROM_LEGFACE_BAR_EDGE give the exact cover?</summary>
    public static int Offsets(TextWriter w)
    {
        o = w;
        var m = new TSM.Model();
        var rebar = PickRebar();
        try
        {
            var beam = Part(new Beam(new Point(100000, 0, 0), new Point(106000, 0, 0)), "500*300", "C40", "MCP_S9_BEAM");
            m.CommitChanges();
            var b = new Box(beam);
            var cases = new[] { (RebarLegFace.OffsetTypeEnum.FROM_LEGFACE_BAR_EDGE, 40.0), (RebarLegFace.OffsetTypeEnum.FROM_LEGFACE_BAR_CENTER, 40.0), (RebarLegFace.OffsetTypeEnum.FROM_CONCRETE_COVER, 40.0), (RebarLegFace.OffsetTypeEnum.FROM_LEGFACE_BAR_EDGE, 0.0) };
            var sets = new List<(RebarSet, string)>();
            foreach (var (t, off) in cases)
            {
                var f = b.Face('z', false); f.OffsetType = t; f.Offset = off;
                var s = Set(rebar, beam, "MCP_S9_OFF_" + t + "_" + off, 1, new[] { f }, b.P(b.Mx, b.Y0, b.Z0), b.P(b.Mx, b.Y1, b.Z0), 100, false);
                sets.Add((s, t + " " + off));
            }
            // stirrup with all faces FROM_LEGFACE_BAR_EDGE 40
            var faces = new[] { b.Face('z', false), b.Face('y', true), b.Face('z', true), b.Face('y', false) };
            foreach (var f in faces) { f.OffsetType = RebarLegFace.OffsetTypeEnum.FROM_LEGFACE_BAR_EDGE; f.Offset = 40; }
            sets.Add((Set(rebar, beam, "MCP_S9_OFF_STIRRUP", 1, faces, b.P(b.X0, b.My, b.Z0), b.P(b.X1, b.My, b.Z0), 1000, false), "stirrup edge 40"));
            m.CommitChanges();
            foreach (var (s, label) in sets)
            {
                var r = (RebarSet)Reselect(m, s); var e = r.GetReinforcements(); string first = ""; int n = 0;
                while (e.MoveNext()) { n++; if (n == 1) foreach (RebarGeometry g in ((Reinforcement)e.Current).GetRebarGeometries(false)) first = string.Join(" ", g.Shape.Points.Cast<Point>().Select(p => "(" + p.X.ToString("0") + "," + p.Y.ToString("0") + "," + p.Z.ToString("0") + ")")) + " d=" + g.Diameter; }
                o.WriteLine(label + ": bars=" + n + " readback offset=" + r.LegFaces[0].Offset + "/" + r.LegFaces[0].OffsetType + " first=" + first);
            }
        }
        catch (Exception ex) { o.WriteLine("ERROR " + ex); }
        finally { Cleanup(m); }
        return 0;
    }

    /// <summary>Phase 9 apply-test failures: read-back of layer/zones, hook values, set addition.</summary>
    public static int Readback(TextWriter w)
    {
        o = w;
        var m = new TSM.Model();
        var rebar = PickRebar();
        try
        {
            var beam = Part(new Beam(new Point(100000, 0, 0), new Point(106000, 0, 0)), "500*300", "C40", "MCP_S9_BEAM");
            m.CommitChanges();
            var b = new Box(beam);
            var f = b.Face('z', false); f.OffsetType = RebarLegFace.OffsetTypeEnum.FROM_LEGFACE_BAR_EDGE; f.AdditonalOffset = 40;
            var s = Set(rebar, beam, "MCP_S9_RB", 2, new[] { f }, b.P(103000, b.Y0, b.Z0), b.P(103000, b.Y1, b.Z0), 50, false, 40,
                gl => { gl.Spacing.StartOffset = 0; gl.Spacing.EndOffset = 0; gl.Spacing.Zones[0].SpacingType = RebarSpacingZone.SpacingEnum.EXACT; });
            m.CommitChanges();
            o.WriteLine("in-memory after insert: layer=" + s.LayerOrderNumber + " zones=" + s.Guidelines[0].Spacing.Zones.Count);
            var r1 = new RebarSet(); r1.Identifier = s.Identifier; o.WriteLine("new+Select ok=" + r1.Select() + " layer=" + r1.LayerOrderNumber + " guidelines=" + r1.Guidelines.Count + " zones=" + (r1.Guidelines.Count > 0 ? r1.Guidelines[0].Spacing.Zones.Count : -1) + " inherit=" + (r1.Guidelines.Count > 0 ? r1.Guidelines[0].Spacing.InheritFromPrimary.ToString() : "") + " legface layer=" + r1.LegFaces[0].LayerOrderNumber + " offType=" + r1.LegFaces[0].OffsetType + " add=" + r1.LegFaces[0].AdditonalOffset);
            var r2 = (RebarSet)m.SelectModelObject(s.Identifier); o.WriteLine("SelectModelObject layer=" + r2.LayerOrderNumber + " zones=" + (r2.Guidelines.Count > 0 ? r2.Guidelines[0].Spacing.Zones.Count : -1));
            double lay = 0; string ls = ""; int li = 0;
            o.WriteLine("report LAYER? dbl=" + r2.GetReportProperty("LAYER_ORDER_NUMBER", ref li) + " " + li);
            Children(r2, "bars ");

            // hooks: standard 90 with values vs custom 90
            foreach (var shape in new[] { RebarHookData.RebarHookShapeEnum.HOOK_90_DEGREES })
            {
                var hk = new RebarEndDetailModifier { Father = s };
                hk.Curve.AddContourPoint(new ContourPoint(b.P(shape == RebarHookData.RebarHookShapeEnum.CUSTOM_HOOK ? b.X1 - 1 : b.X0 + 1, b.Y0, b.Z0), null));
                hk.Curve.AddContourPoint(new ContourPoint(b.P(shape == RebarHookData.RebarHookShapeEnum.CUSTOM_HOOK ? b.X1 - 1 : b.X0 + 1, b.Y1, b.Z0), null));
                hk.EndType = RebarEndDetailModifier.EndTypeEnum.HOOK;
                hk.RebarHook.Shape = shape; hk.RebarHook.Angle = 90; hk.RebarHook.Radius = 30; hk.RebarHook.Length = 150;
                o.WriteLine(shape + " insert=" + Track(hk, hk.Insert()));
                m.CommitChanges(); hk.Select();
                o.WriteLine("   read back shape=" + hk.RebarHook.Shape + " angle=" + hk.RebarHook.Angle + " radius=" + hk.RebarHook.Radius + " length=" + hk.RebarHook.Length);
            }
            Children((RebarSet)Reselect(m, s), "bars after hooks ");

            // addition
            var side = b.Face('x', true); side.OffsetType = RebarLegFace.OffsetTypeEnum.FROM_LEGFACE_BAR_EDGE; side.AdditonalOffset = 40;
            var add = new RebarSetAddition { Father = s }; add.LegFaces.Add(side);
            o.WriteLine("addition insert=" + Track(add, add.Insert()));
            m.CommitChanges();
            var ra = new RebarSetAddition(); ra.Identifier = add.Identifier; bool sel = ra.Select();
            o.WriteLine("addition Select=" + sel + " father=" + (ra.Father?.Identifier.GUID.ToString() ?? "null") + " faces=" + ra.LegFaces.Count + (ra.LegFaces.Count > 0 ? " offType=" + ra.LegFaces[0].OffsetType + " add=" + ra.LegFaces[0].AdditonalOffset + " pts=" + ra.LegFaces[0].Contour.ContourPoints.Count : ""));
            var rs = (RebarSet)Reselect(m, s); var e = rs.GetReinforcements(); double maxY = double.MinValue;
            while (e.MoveNext()) foreach (RebarGeometry g in ((Reinforcement)e.Current).GetRebarGeometries(false)) foreach (Point p in g.Shape.Points) maxY = Math.Max(maxY, p.X);
            o.WriteLine("max bar centre x=" + maxY + " -> cover to x=106000: " + (106000 - maxY - 7));
            var en = rs.GetRebarSetAdditions(); while (en.MoveNext()) { var x = (RebarSetAddition)en.Current; o.WriteLine("via set: father=" + (x.Father?.Identifier.GUID.ToString() ?? "null") + " faces=" + x.LegFaces.Count + (x.LegFaces.Count > 0 ? " add=" + x.LegFaces[0].AdditonalOffset + " offType=" + x.LegFaces[0].OffsetType : "")); }
            ra.Father = s; if (ra.LegFaces.Count > 0) ra.LegFaces[0].AdditonalOffset = 60;
            o.WriteLine("addition Modify with Father set=" + ra.Modify());
            m.CommitChanges();
            rs = (RebarSet)Reselect(m, s); e = rs.GetReinforcements(); maxY = double.MinValue;
            while (e.MoveNext()) foreach (RebarGeometry g in ((Reinforcement)e.Current).GetRebarGeometries(false)) foreach (Point p in g.Shape.Points) maxY = Math.Max(maxY, p.X);
            o.WriteLine("after modify 60: cover to x=106000: " + (106000 - maxY - 7));
        }
        catch (Exception ex) { o.WriteLine("ERROR " + ex); }
        finally { Cleanup(m); }
        return 0;
    }

    /// <summary>Is RebarSet.Modify after Select safe (Select returns no zones / layer)?</summary>
    public static int ModifySafe(TextWriter w)
    {
        o = w;
        var m = new TSM.Model();
        var rebar = PickRebar();
        try
        {
            var beam = Part(new Beam(new Point(100000, 0, 0), new Point(106000, 0, 0)), "500*300", "C40", "MCP_S9_BEAM");
            m.CommitChanges();
            var b = new Box(beam);
            var f = b.Face('z', false); f.OffsetType = RebarLegFace.OffsetTypeEnum.FROM_LEGFACE_BAR_EDGE;
            var s = Set(rebar, beam, "MCP_S9_MS", 1, new[] { f }, b.P(103000, b.Y0, b.Z0), b.P(103000, b.Y1, b.Z0), 30, false, 40,
                gl => { gl.Spacing.StartOffset = 0; gl.Spacing.EndOffset = 0; gl.Spacing.Zones[0].SpacingType = RebarSpacingZone.SpacingEnum.EXACT; });
            m.CommitChanges();
            Children((RebarSet)Reselect(m, s), "initial ");
            var r = (RebarSet)Reselect(m, s); r.RebarProperties.Name = "MCP_S9_MS2"; o.WriteLine("modify name=" + r.Modify()); m.CommitChanges();
            Children((RebarSet)Reselect(m, s), "after name modify ");
            r = (RebarSet)Reselect(m, s); r.LegFaces[0].AdditonalOffset = 60; o.WriteLine("modify offset=" + r.Modify()); m.CommitChanges();
            Children((RebarSet)Reselect(m, s), "after offset modify ");
            r = (RebarSet)Reselect(m, s); o.WriteLine("zones now=" + (r.Guidelines.Count > 0 ? r.Guidelines[0].Spacing.Zones.Count : -1));
        }
        catch (Exception ex) { o.WriteLine("ERROR " + ex); }
        finally { Cleanup(m); }
        return 0;
    }

    public static int Run(TextWriter w)
    {
        o = w;
        var m = new TSM.Model();
        if (!m.GetConnectionStatus()) { o.WriteLine("Not connected"); return 1; }
        string material = Survey(m);
        var rebar = PickRebar();
        o.WriteLine("material=" + material + " rebar grade=" + rebar.Grade + " size=" + rebar.Size + " bend_radius=" + rebar.BendRadius);
        try
        {
            var beam = Part(new Beam(new Point(100000, 0, 0), new Point(106000, 0, 0)), "500*300", material, "MCP_S9_BEAM");
            var col = Part(new Beam(new Point(110000, 0, 0), new Point(110000, 0, 3000)), "400*400", material, "MCP_S9_COL");
            m.CommitChanges();
            o.WriteLine("beam CastUnitType after insert (not set) = " + Reread(m, beam).CastUnitType + "; col = " + Reread(m, col).CastUnitType);
            Box b = new Box(beam), c = new Box(col);
            o.WriteLine("beam box " + b + " ; col box " + c);

            // A: bottom bars, 1 leg face (bottom), guideline across width.
            var a = Set(rebar, beam, "MCP_S9_A", 1, new[] { b.Face('z', false) }, b.P(b.Mx, b.Y0, b.Z0), b.P(b.Mx, b.Y1, b.Z0), 100, false);
            // A2: same, AdditonalOffset 10 on the leg face, to see what changes.
            var a2 = Set(rebar, beam, "MCP_S9_A2", 1, new[] { b.Face('z', true) }, b.P(b.Mx, b.Y0, b.Z1), b.P(b.Mx, b.Y1, b.Z1), 100, false, 10);
            // B: stirrups, 4 leg faces around, guideline along the beam on the bottom face. FatherPart not set.
            var bs = Set(rebar, null, "MCP_S9_B", 1, new[] { b.Face('z', false), b.Face('y', true), b.Face('z', true), b.Face('y', false) },
                b.P(b.X0, b.My, b.Z0), b.P(b.X1, b.My, b.Z0), 200, true);
            // C: mesh-like, 2 layers on the top face, perpendicular guidelines.
            var c1 = Set(rebar, beam, "MCP_S9_C1", 1, new[] { b.Face('z', true) }, b.P(b.X0, b.My, b.Z1), b.P(b.X1, b.My, b.Z1), 200, false);
            var c2 = Set(rebar, beam, "MCP_S9_C2", 2, new[] { b.Face('z', true) }, b.P(b.Mx, b.Y0, b.Z1), b.P(b.Mx, b.Y1, b.Z1), 100, false);
            // D: column verticals, 1 set per face (east face only) + one set with 4 faces and a closed guideline around.
            var d1 = Set(rebar, col, "MCP_S9_D1", 1, new[] { c.Face('x', true) }, c.P(c.X1, c.Y0, c.Mz), c.P(c.X1, c.Y1, c.Mz), 100, false);
            var d4 = Set(rebar, col, "MCP_S9_D4", 1, new[] { c.Face('x', true), c.Face('y', true), c.Face('x', false), c.Face('y', false) },
                c.P(c.X0, c.Y0, c.Z0), c.P(c.X0, c.Y0, c.Z1), 150, true);

            o.WriteLine("--- before CommitChanges");
            foreach (var s in new[] { a, a2, bs, c1, c2, d1, d4 }) Children(s, "pre ");
            m.CommitChanges();
            o.WriteLine("--- after CommitChanges (reselected)");
            foreach (var s in new[] { a, a2, bs, c1, c2, d1, d4 }) Children((RebarSet)Reselect(m, s), "post ");
            Surfaces(Reselect(m, a) as RebarSet); Surfaces(Reselect(m, a2) as RebarSet);
            o.WriteLine("B FatherPart after insert (not set) = " + (((RebarSet)Reselect(m, bs)).FatherPart?.Identifier.GUID.ToString() ?? "null"));

            // Modifiers on A (bars run along x on the bottom face).
            var hook = new RebarEndDetailModifier { Father = a };
            hook.Curve.AddContourPoint(new ContourPoint(b.P(b.X0 + 1, b.Y0, b.Z0), null)); hook.Curve.AddContourPoint(new ContourPoint(b.P(b.X0 + 1, b.Y1, b.Z0), null));
            hook.RebarHook.Shape = RebarHookData.RebarHookShapeEnum.HOOK_90_DEGREES; hook.RebarHook.Angle = 90; hook.RebarHook.Radius = rebar.BendRadius; hook.RebarHook.Length = 200;
            o.WriteLine("end detail insert=" + Track(hook, hook.Insert()));
            var split = new RebarSplitter { Father = a, SplitType = RebarSplitter.SplitTypeEnum.LAPPING, BarsAffected = BaseRebarModifier.BarsAffectedEnum.ALL_BARS };
            split.Curve.AddContourPoint(new ContourPoint(b.P(b.Mx, b.Y0, b.Z0), null)); split.Curve.AddContourPoint(new ContourPoint(b.P(b.Mx, b.Y1, b.Z0), null));
            split.Lapping.LappingType = RebarLapping.LappingTypeEnum.CUSTOM_LAPPING; split.Lapping.LapLength = 500;
            split.Lapping.LapSide = RebarLapping.LapSideEnum.LAP_MIDDLE; split.Lapping.LapPlacement = RebarLapping.LapPlacementEnum.ON_LEG_FACE;
            o.WriteLine("splitter insert=" + Track(split, split.Insert()));
            var prop = new RebarPropertyModifier { Father = a, BarsAffected = BaseRebarModifier.BarsAffectedEnum.EVERY_SECOND_BAR };
            prop.Curve.AddContourPoint(new ContourPoint(b.P(b.X0 + 500, b.Y0, b.Z0), null)); prop.Curve.AddContourPoint(new ContourPoint(b.P(b.X0 + 500, b.Y1, b.Z0), null));
            prop.RebarProperties.Name = "MCP_S9_MOD";
            o.WriteLine("property modifier insert=" + Track(prop, prop.Insert()));
            var add = new RebarSetAddition { Father = a };
            add.LegFaces.Add(b.Face('y', true));
            o.WriteLine("set addition insert=" + Track(add, add.Insert()));
            m.CommitChanges();
            var ar = (RebarSet)Reselect(m, a);
            o.WriteLine("A modifiers=" + Count(ar.GetRebarModifiers()) + " additions=" + Count(ar.GetRebarSetAdditions()));
            var me = ar.GetRebarModifiers(); while (me.MoveNext()) o.WriteLine("   modifier " + me.Current.GetType().Name + " " + me.Current.Identifier.GUID);
            Children(ar, "A after modifiers ");

            // What do selectors return in the test area (double counting check)?
            var en = m.GetModelObjectSelector().GetObjectsByBoundingBox(new Point(99000, -2000, -2000), new Point(112000, 2000, 5000));
            var types = new Dictionary<string, int>(); int bars = 0;
            while (en.MoveNext()) { string t = en.Current.GetType().Name; types[t] = (types.TryGetValue(t, out int n) ? n : 0) + 1; if (en.Current is Reinforcement r && !(en.Current is RebarSet)) bars += r.GetNumberOfRebars(); }
            o.WriteLine("bbox selector types: " + string.Join(", ", types.Select(kv => kv.Key + "=" + kv.Value)) + " ; bars in Reinforcement objects=" + bars);
            var re = m.GetModelObjectSelector().GetAllObjectsWithType(new[] { typeof(Reinforcement) }); int rs = 0, rc = 0;
            while (re.MoveNext()) { if (re.Current is Reinforcement r && ((r as SingleRebar)?.GetRebarSet() != null || Owner(r) != null)) rs++; rc++; }
            o.WriteLine("typeof(Reinforcement) total in model=" + rc + " (of which owned by a set=" + rs + ")");
            var setsAll = m.GetModelObjectSelector().GetAllObjectsWithType(new[] { typeof(RebarSet) });
            o.WriteLine("typeof(RebarSet) in model=" + Count(setsAll));
            double wt = 0; o.WriteLine("A report WEIGHT_TOTAL ok=" + ar.GetReportProperty("WEIGHT_TOTAL", ref wt) + " value=" + wt);
        }
        catch (Exception ex) { o.WriteLine("ERROR " + ex); }
        finally { Cleanup(m); }
        return 0;
    }

    private static RebarSet Owner(Reinforcement r) { try { return (r.GetFatherComponent() as object) as RebarSet; } catch { return null; } }

    private static string Survey(TSM.Model m)
    {
        var en = m.GetModelObjectSelector().GetAllObjectsWithType(new[] { typeof(TSM.Part) });
        var stats = new Dictionary<string, int>(); string concrete = null;
        while (en.MoveNext())
        {
            var p = (TSM.Part)en.Current; string mt = "";
            p.GetReportProperty("MATERIAL_TYPE", ref mt);
            string k = mt + "|" + p.Material.MaterialString + "|" + p.CastUnitType;
            stats[k] = (stats.TryGetValue(k, out int n) ? n : 0) + 1;
            if (concrete == null && mt == "CONCRETE") concrete = p.Material.MaterialString;
        }
        o.WriteLine("S10 survey (material_type|material|CastUnitType=count): " + string.Join(", ", stats.Select(kv => kv.Key + "=" + kv.Value)));
        if (concrete == null) throw new Exception("no concrete part in model to copy the material from");
        return concrete;
    }

    private static RebarItem PickRebar()
    {
        var e = new CatalogHandler().GetRebarItems(); RebarItem first = null;
        while (e.MoveNext()) { var r = (RebarItem)e.Current; if (first == null) first = r; if (r.Size == "12" || r.Size == "DB12") return r; }
        return first;
    }

    private static T Part<T>(T p, string profile, string material, string name) where T : TSM.Part
    {
        p.Profile.ProfileString = profile; p.Material.MaterialString = material; p.Name = name; p.Class = "3";
        if (!p.Insert()) throw new Exception("insert " + name + " failed");
        Made.Add(p); return p;
    }

    private static RebarSet Set(RebarItem r, TSM.Part father, string name, int layer, RebarLegFace[] faces, Point g0, Point g1, double spacing, bool close, double addOffset = 0, Action<RebarGuideline> tweak = null)
    {
        var s = new RebarSet { LayerOrderNumber = layer, CloseShape = close };
        if (father != null) s.FatherPart = father;
        s.RebarProperties.Name = name; s.RebarProperties.Grade = r.Grade; s.RebarProperties.Size = r.Size; s.RebarProperties.Class = 7; s.RebarProperties.BendingRadius = r.BendRadius;
        foreach (var f in faces) { f.AdditonalOffset = addOffset; s.LegFaces.Add(f); }
        var gl = new RebarGuideline();
        gl.Curve.AddContourPoint(new ContourPoint(g0, null)); gl.Curve.AddContourPoint(new ContourPoint(g1, null));
        gl.Spacing.InheritFromPrimary = false;
        gl.Spacing.Zones.Add(new RebarSpacingZone { Spacing = spacing, SpacingType = RebarSpacingZone.SpacingEnum.TARGET, Length = 100, LengthType = RebarSpacingZone.LengthEnum.RELATIVE });
        tweak?.Invoke(gl);
        s.Guidelines.Add(gl);
        bool ok = s.Insert();
        o.WriteLine(name + " insert=" + ok + " guid=" + s.Identifier.GUID);
        if (ok) Made.Add(s);
        return s;
    }

    private static bool Track(TSM.ModelObject mo, bool ok) { if (ok) Made.Add(mo); return ok; }

    private static void Children(RebarSet s, string tag)
    {
        if (s == null) { o.WriteLine(tag + "set missing"); return; }
        var e = s.GetReinforcements(); int objs = 0, bars = 0; string first = "";
        while (e.MoveNext())
        {
            var r = (Reinforcement)e.Current; objs++; bars += r.GetNumberOfRebars();
            if (objs == 1)
            {
                var gs = r.GetRebarGeometries(true);
                var g = gs.Count > 0 ? (RebarGeometry)gs[0] : null;
                first = r.GetType().Name + " name=" + r.Name + " size=" + (r as SingleRebar)?.Size + (r as RebarGroup)?.Size + " geoms=" + gs.Count +
                        (g == null ? "" : " pts=" + string.Join(" ", g.Shape.Points.Cast<Point>().Select(p => "(" + p.X.ToString("0") + "," + p.Y.ToString("0") + "," + p.Z.ToString("0") + ")")));
            }
        }
        o.WriteLine(tag + s.RebarProperties.Name + ": child objects=" + objs + " bars=" + bars + " frozen=" + s.FrozenState + " | first: " + first);
    }

    private static void Surfaces(RebarSet s)
    {
        var e = s.GetRebarLegSurfaces();
        while (e.MoveNext()) { var f = (RebarLegSurfaceObject)e.Current; o.WriteLine("   " + s.RebarProperties.Name + " leg surface layer=" + f.LayerNumber + " offsetType=" + f.OffsetType + " offset=" + f.Offset + " additional=" + f.AdditionalOffset); }
    }

    private static int Count(ModelObjectEnumerator e) { int n = 0; while (e.MoveNext()) n++; return n; }
    private static TSM.Part Reread(TSM.Model m, TSM.Part p) => (TSM.Part)m.SelectModelObject(p.Identifier);
    private static TSM.ModelObject Reselect(TSM.Model m, TSM.ModelObject x) => m.SelectModelObject(x.Identifier);

    private static void Cleanup(TSM.Model m)
    {
        for (int i = Made.Count - 1; i >= 0; i--) { try { ((TSM.ModelObject)Made[i]).Delete(); } catch { } }
        m.CommitChanges();
        var en = m.GetModelObjectSelector().GetObjectsByBoundingBox(new Point(99000, -2000, -2000), new Point(112000, 2000, 5000));
        int left = 0; while (en.MoveNext()) { left++; o.WriteLine("LEFT " + en.Current.GetType().Name + " " + en.Current.Identifier.GUID); }
        o.WriteLine("cleanup: objects left in test area=" + left);
    }

    private sealed class Box
    {
        public double X0, X1, Y0, Y1, Z0, Z1;
        public Box(TSM.Part p) { var s = p.GetSolid(); X0 = s.MinimumPoint.X; Y0 = s.MinimumPoint.Y; Z0 = s.MinimumPoint.Z; X1 = s.MaximumPoint.X; Y1 = s.MaximumPoint.Y; Z1 = s.MaximumPoint.Z; }
        public double Mx => (X0 + X1) / 2; public double My => (Y0 + Y1) / 2; public double Mz => (Z0 + Z1) / 2;
        public Point P(double x, double y, double z) => new Point(x, y, z);
        public override string ToString() => $"x {X0:0}..{X1:0} y {Y0:0}..{Y1:0} z {Z0:0}..{Z1:0}";
        /// <summary>Leg face on one side of the box: axis + max (true) or min (false).</summary>
        public RebarLegFace Face(char axis, bool max)
        {
            var f = new RebarLegFace(); Point[] pts;
            if (axis == 'z') { double z = max ? Z1 : Z0; pts = new[] { P(X0, Y0, z), P(X1, Y0, z), P(X1, Y1, z), P(X0, Y1, z) }; }
            else if (axis == 'y') { double y = max ? Y1 : Y0; pts = new[] { P(X0, y, Z0), P(X1, y, Z0), P(X1, y, Z1), P(X0, y, Z1) }; }
            else { double x = max ? X1 : X0; pts = new[] { P(x, Y0, Z0), P(x, Y1, Z0), P(x, Y1, Z1), P(x, Y0, Z1) }; }
            foreach (var p in pts) f.Contour.AddContourPoint(new ContourPoint(p, null));
            return f;
        }
    }
}


