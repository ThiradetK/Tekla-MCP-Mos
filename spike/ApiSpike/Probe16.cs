// Phase 11 spike S11. WRITES to the model: creates MCP_S11 test objects at x >= 100 m, then deletes them.
// Questions: what RebarMesh needs to insert (rectangular + polygon, catalog vs custom); RebarSplice between two groups;
// standard vs custom hooks on a single rebar; read-back of offsets/exclude/numbering on a group.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Tekla.Structures.Catalogs;
using Tekla.Structures.Geometry3d;
using Tekla.Structures.Model;
using TSM = Tekla.Structures.Model;

internal static class Probe16
{
    private static TextWriter o;
    private static readonly List<object> Made = new List<object>();

    public static int Run(TextWriter w)
    {
        o = w;
        var m = new TSM.Model();
        if (!m.GetConnectionStatus()) { o.WriteLine("Not connected"); return 1; }
        var mi = new CatalogHandler().GetMeshItems(); MeshItem mesh0 = null; int meshCount = 0;
        while (mi.MoveNext()) { meshCount++; if (mesh0 == null) mesh0 = (MeshItem)mi.Current; }
        o.WriteLine("mesh catalog items=" + meshCount + (mesh0 == null ? "" : " first: name=" + mesh0.Name + " grade=" + mesh0.Grade + " dL=" + mesh0.DiameterLongitudinal + " sL=" + mesh0.DistanceLongitudinal + " dC=" + mesh0.DiameterCross + " sC=" + mesh0.DistanceCross + " L=" + mesh0.Length + " W=" + mesh0.Width));
        try
        {
            // slab 6000 x 3000 x 200 at x 100000..106000, y 0..3000, z -200..0
            var slab = new ContourPlate();
            foreach (var p in new[] { new Point(100000, 0, 0), new Point(106000, 0, 0), new Point(106000, 3000, 0), new Point(100000, 3000, 0) }) slab.AddContourPoint(new ContourPoint(p, null));
            slab.Profile.ProfileString = "PL200"; slab.Material.MaterialString = "C40"; slab.Name = "MCP_S11_SLAB"; slab.Class = "3";
            o.WriteLine("slab insert=" + Track(slab, slab.Insert())); m.CommitChanges();
            var bs = slab.GetSolid(); o.WriteLine("slab box " + bs.MinimumPoint + " .. " + bs.MaximumPoint);
            double zTop = bs.MaximumPoint.Z, zBot = bs.MinimumPoint.Z;

            // mesh A: polygon mesh, custom bars
            var a = new RebarMesh { Father = slab, MeshType = RebarMesh.RebarMeshTypeEnum.POLYGON_MESH, Grade = "H", Name = "MCP_S11_MESH_POLY", Class = 4 };
            var poly = new Polygon();
            foreach (var p in new[] { new Point(100000, 0, zBot), new Point(106000, 0, zBot), new Point(106000, 3000, zBot), new Point(100000, 3000, zBot) }) poly.Points.Add(p);
            a.Polygon = poly; a.StartPoint = new Point(100000, 0, zBot); a.EndPoint = new Point(106000, 0, zBot);
            a.LongitudinalSize = "12"; a.CrossSize = "12";
            a.LongitudinalSpacingMethod = RebarMesh.RebarMeshSpacingMethodEnum.SPACING_TYPE_SAME_DISTANCE;
            a.LongitudinalDistances = new ArrayList { 200.0 }; a.CrossDistances = new ArrayList { 250.0 };
            a.CrossBarLocation = RebarMesh.RebarMeshCrossBarLocationEnum.LOCATION_TYPE_ABOVE;
            a.OnPlaneOffsets = new ArrayList { 40.0 }; a.FromPlaneOffset = 40;
            a.RadiusValues = new ArrayList { 24.0 };
            Fill(a, 6000, 3000);
            foreach (var (cat, grade, size) in new[] { ("A13", "R", "13"), ("USER_DEFINED", "H", "12"), ("", "R", "13") })
            {
                var v = new RebarMesh { Father = slab, MeshType = RebarMesh.RebarMeshTypeEnum.POLYGON_MESH, Grade = grade, Name = "MCP_S11_MESH_V", Class = 4, CatalogName = cat };
                var pv = new Polygon(); foreach (var q in new[] { new Point(100000, 0, zBot), new Point(106000, 0, zBot), new Point(106000, 3000, zBot), new Point(100000, 3000, zBot) }) pv.Points.Add(q);
                v.Polygon = pv; v.StartPoint = new Point(100000, 0, zBot); v.EndPoint = new Point(106000, 0, zBot);
                v.LongitudinalSize = size; v.CrossSize = size; v.LongitudinalSpacingMethod = RebarMesh.RebarMeshSpacingMethodEnum.SPACING_TYPE_SAME_DISTANCE;
                v.LongitudinalDistances = new ArrayList { 200.0 }; v.CrossDistances = new ArrayList { 250.0 }; v.CrossBarLocation = RebarMesh.RebarMeshCrossBarLocationEnum.LOCATION_TYPE_ABOVE;
                v.OnPlaneOffsets = new ArrayList { 40.0 }; v.FromPlaneOffset = 40; v.RadiusValues = new ArrayList { 24.0 };
                Fill(v, 0, 0);
                bool iv = false; string err = ""; try { iv = v.Insert(); } catch (Exception ex) { err = ex.Message; }
                o.WriteLine("polygon mesh variant cat='" + cat + "' grade=" + grade + " size=" + size + " insert=" + Track(v, iv) + " " + err);
                if (iv) { m.CommitChanges(); Dump(m, v); }
            }
            bool ia = false; try { ia = a.Insert(); } catch (Exception ex) { o.WriteLine("mesh A insert threw: " + ex.Message); }
            o.WriteLine("mesh A (polygon, custom) insert=" + Track(a, ia));
            m.CommitChanges();
            if (ia) Dump(m, a);

            // mesh B: rectangular from catalog name
            if (mesh0 != null)
            {
                var b = new RebarMesh { Father = slab, MeshType = RebarMesh.RebarMeshTypeEnum.RECTANGULAR_MESH, CatalogName = mesh0.Name, Grade = mesh0.Grade, Name = "MCP_S11_MESH_CAT", Class = 4 };
                b.StartPoint = new Point(100000, 0, zTop); b.EndPoint = new Point(106000, 0, zTop);
                var pb = new Polygon(); foreach (var p in new[] { new Point(100000, 0, zTop), new Point(106000, 0, zTop), new Point(106000, 3000, zTop), new Point(100000, 3000, zTop) }) pb.Points.Add(p);
                b.Polygon = pb;
                b.OnPlaneOffsets = new ArrayList { 40.0 }; b.FromPlaneOffset = 40; b.RadiusValues = new ArrayList { 24.0 };
                b.LongitudinalSize = mesh0.DiameterLongitudinal; b.CrossSize = mesh0.DiameterCross;
                b.LongitudinalSpacingMethod = RebarMesh.RebarMeshSpacingMethodEnum.SPACING_TYPE_SAME_DISTANCE;
                b.LongitudinalDistances = new ArrayList { double.Parse(mesh0.DistanceLongitudinal) }; b.CrossDistances = new ArrayList { double.Parse(mesh0.DistanceCross) };
                b.CrossBarLocation = RebarMesh.RebarMeshCrossBarLocationEnum.LOCATION_TYPE_ABOVE;
                Fill(b, 6000, 2400);
                bool ib = false; try { ib = b.Insert(); } catch (Exception ex) { o.WriteLine("mesh B insert threw: " + ex.Message); }
                o.WriteLine("mesh B (rectangular, catalog " + mesh0.Name + ") insert=" + Track(b, ib));
                m.CommitChanges();
                if (ib) Dump(m, b);
            }

            // beam + 2 groups end to end, splice
            var beam = new Beam(new Point(110000, 0, 0), new Point(118000, 0, 0)) { Name = "MCP_S11_BEAM" };
            beam.Profile.ProfileString = "500*300"; beam.Material.MaterialString = "C40"; beam.Class = "3";
            o.WriteLine("beam insert=" + Track(beam, beam.Insert())); m.CommitChanges();
            var g1 = Group(beam, 110050, 114000, "MCP_S11_G1"); var g2 = Group(beam, 114000, 117950, "MCP_S11_G2");
            m.CommitChanges();
            o.WriteLine("g1 bars=" + g1.GetNumberOfRebars() + " g2 bars=" + g2.GetNumberOfRebars());
            var sp = new RebarSplice(g1, g2) { Type = RebarSplice.RebarSpliceTypeEnum.SPLICE_TYPE_LAP_BOTH, LapLength = 500, Offset = 0, BarPositions = RebarSplice.RebarSpliceBarPositionsEnum.SPLICE_BAR_PARALLEL };
            bool isp = false; try { isp = sp.Insert(); } catch (Exception ex) { o.WriteLine("splice threw: " + ex.Message); }
            o.WriteLine("splice insert=" + Track(sp, isp));
            m.CommitChanges();
            if (isp) { sp.Select(); o.WriteLine("   splice read back type=" + sp.Type + " lap=" + sp.LapLength + " offset=" + sp.Offset + " clearance=" + sp.Clearance + " pos=" + sp.BarPositions + " g1=" + sp.RebarGroup1?.Identifier.GUID + " g2=" + sp.RebarGroup2?.Identifier.GUID); }
            g1.Select(); g2.Select();
            o.WriteLine("after splice: g1 end " + Line(g1) + " | g2 start " + Line(g2));

            // hooks on single rebar: standard with dims vs custom
            foreach (var shape in new[] { RebarHookData.RebarHookShapeEnum.HOOK_90_DEGREES, RebarHookData.RebarHookShapeEnum.CUSTOM_HOOK })
            {
                var sr = new SingleRebar { Father = beam, Size = "12", Grade = "H", Name = "MCP_S11_SR_" + shape, Class = 7 };
                sr.Polygon.Points.Add(new Point(110100, -100, -440)); sr.Polygon.Points.Add(new Point(117900, -100, -440));
                sr.OnPlaneOffsets = new ArrayList { 0.0 }; sr.RadiusValues = new ArrayList { 24.0 };
                sr.StartHook = new RebarHookData { Shape = shape, Angle = 90, Radius = 30, Length = 150 };
                sr.EndPointOffsetType = Reinforcement.RebarOffsetTypeEnum.OFFSET_TYPE_COVER_THICKNESS; sr.EndPointOffsetValue = 35;
                sr.NumberingSeries = new NumberingSeries("SR", 3);
                o.WriteLine(shape + " single insert=" + Track(sr, sr.Insert()));
                m.CommitChanges(); sr.Select();
                o.WriteLine("   hook read back shape=" + sr.StartHook.Shape + " angle=" + sr.StartHook.Angle + " r=" + sr.StartHook.Radius + " L=" + sr.StartHook.Length + " | endOff=" + sr.EndPointOffsetType + " " + sr.EndPointOffsetValue + " | numbering=" + sr.NumberingSeries?.Prefix + sr.NumberingSeries?.StartNumber + " | geom " + Line(sr));
            }
            g1.Select(); o.WriteLine("g1 read back: exclude=" + g1.ExcludeType + " spacing=" + g1.SpacingType + " spacings=" + string.Join(",", g1.Spacings.Cast<object>()) + " onplane=" + string.Join(",", g1.OnPlaneOffsets.Cast<object>()) + " fromplane=" + g1.FromPlaneOffset + " startFP=" + g1.StartFromPlaneOffset);
        }
        catch (Exception ex) { o.WriteLine("ERROR " + ex); }
        finally { Cleanup(m); }
        return 0;
    }

    private static void Fill(RebarMesh x, double length, double width)
    {
        x.LeftOverhangCross = 0; x.LeftOverhangLongitudinal = 0; x.RightOverhangCross = 0; x.RightOverhangLongitudinal = 0;
        x.NumberingSeries.Prefix = "MS"; x.NumberingSeries.StartNumber = 1;
        x.StartPointOffsetType = Reinforcement.RebarOffsetTypeEnum.OFFSET_TYPE_COVER_THICKNESS; x.StartPointOffsetValue = 40;
        x.EndPointOffsetType = Reinforcement.RebarOffsetTypeEnum.OFFSET_TYPE_COVER_THICKNESS; x.EndPointOffsetValue = 40;
        x.CutByFatherPartCuts = false; x.Length = length; x.Width = width;
        x.StartHook = new RebarHookData { Shape = RebarHookData.RebarHookShapeEnum.NO_HOOK };
        x.EndHook = new RebarHookData { Shape = RebarHookData.RebarHookShapeEnum.NO_HOOK };
    }

    private static RebarGroup Group(Part father, double x0, double x1, string name)
    {
        var g = new RebarGroup { Father = father, Size = "12", Grade = "H", Name = name, Class = 7, StartPoint = new Point(x0, -100, -450), EndPoint = new Point(x0, 100, -450) };
        var poly = new Polygon(); poly.Points.Add(new Point(x0, -100, -450)); poly.Points.Add(new Point(x1, -100, -450));
        g.Polygons.Add(poly); g.Spacings.Add(100.0); g.SpacingType = BaseRebarGroup.RebarGroupSpacingTypeEnum.SPACING_TYPE_TARGET_SPACE;
        g.ExcludeType = BaseRebarGroup.ExcludeTypeEnum.EXCLUDE_TYPE_NONE;
        g.OnPlaneOffsets = new ArrayList { 0.0 }; g.RadiusValues = new ArrayList { 24.0 };
        o.WriteLine(name + " insert=" + Track(g, g.Insert()));
        return g;
    }

    private static string Line(Reinforcement r)
    {
        var gs = r.GetRebarGeometries(true);
        if (gs.Count == 0) return "no geometry";
        var g = (RebarGeometry)gs[0];
        return gs.Count + " bar(s), first: " + string.Join(" ", g.Shape.Points.Cast<Point>().Select(p => "(" + p.X.ToString("0") + "," + p.Y.ToString("0") + "," + p.Z.ToString("0") + ")"));
    }

    private static void Dump(TSM.Model m, RebarMesh x)
    {
        x.Select();
        o.WriteLine("   read back: type=" + x.MeshType + " cat=" + x.CatalogName + " grade=" + x.Grade + " L=" + x.LongitudinalSize + "@" + string.Join(",", x.LongitudinalDistances.Cast<object>()) +
                    " C=" + x.CrossSize + "@" + string.Join(",", x.CrossDistances.Cast<object>()) + " method=" + x.LongitudinalSpacingMethod + " cross=" + x.CrossBarLocation +
                    " len=" + x.Length + " width=" + x.Width + " overhangs=" + x.LeftOverhangLongitudinal + "/" + x.RightOverhangLongitudinal + "/" + x.LeftOverhangCross + "/" + x.RightOverhangCross +
                    " onplane=" + string.Join(",", x.OnPlaneOffsets.Cast<object>()) + " fromplane=" + x.FromPlaneOffset + " polygon pts=" + x.Polygon?.Points.Count);
        o.WriteLine("   bars=" + x.GetNumberOfRebars() + " geometries=" + x.GetRebarGeometries(false).Count + " valid=" + x.IsGeometryValid() + " | " + Line(x));
        double w = 0; o.WriteLine("   WEIGHT_TOTAL ok=" + x.GetReportProperty("WEIGHT_TOTAL", ref w) + " " + w);
    }

    private static bool Track(object mo, bool ok) { if (ok) Made.Add(mo); return ok; }

    private static void Cleanup(TSM.Model m)
    {
        for (int i = Made.Count - 1; i >= 0; i--) { try { ((TSM.ModelObject)Made[i]).Delete(); } catch { } }
        m.CommitChanges();
        var en = m.GetModelObjectSelector().GetObjectsByBoundingBox(new Point(99000, -2000, -2000), new Point(119000, 5000, 5000));
        int left = 0; while (en.MoveNext()) { left++; o.WriteLine("LEFT " + en.Current.GetType().Name + " " + en.Current.Identifier.GUID); }
        o.WriteLine("cleanup: objects left in test area=" + left);
    }
}


