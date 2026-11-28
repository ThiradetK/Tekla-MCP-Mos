// Phase 11 follow-up: is WEIGHT_TOTAL of a rebar mesh reliable (single vs bulk, before vs after commit)?
// WRITES to the model: creates MCP_S11W test objects at x >= 100 m, then deletes them.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Tekla.Structures.Catalogs;
using Tekla.Structures.Geometry3d;
using Tekla.Structures.Model;
using TSM = Tekla.Structures.Model;

internal static class Probe17
{
    private static TextWriter o;
    private static readonly List<object> Made = new List<object>();

    public static int Run(TextWriter w)
    {
        o = w;
        var m = new TSM.Model();
        if (!m.GetConnectionStatus()) { o.WriteLine("Not connected"); return 1; }
        var kgm = new Dictionary<string, double>();
        var re = new CatalogHandler().GetRebarItems();
        while (re.MoveNext()) { var r = (RebarItem)re.Current; if (!kgm.ContainsKey(r.Grade + " " + r.Size)) kgm[r.Grade + " " + r.Size] = r.WeightPerLenght; }
        o.WriteLine("catalog kg/m: H 12=" + Get(kgm, "H 12") + " H 13=" + Get(kgm, "H 13") + " any 13=" + kgm.Where(k => k.Key.EndsWith(" 13")).Select(k => k.Value).FirstOrDefault());
        try
        {
            var slab = new ContourPlate();
            foreach (var p in new[] { new Point(110000, 0, 0), new Point(116000, 0, 0), new Point(116000, 3000, 0), new Point(110000, 3000, 0) }) slab.AddContourPoint(new ContourPoint(p, null));
            slab.Profile.ProfileString = "PL200"; slab.Material.MaterialString = "C40"; slab.Name = "MCP_S11W_SLAB"; slab.Class = "3";
            Track(slab, slab.Insert()); m.CommitChanges();

            var a = Mesh(slab, RebarMesh.RebarMeshTypeEnum.POLYGON_MESH, "USER_DEFINED", "H", "12", "12", 200, 250, "MCP_S11W_USER");
            Report(m, a, "user mesh after Insert (no commit)", kgm);
            var b = Mesh(slab, RebarMesh.RebarMeshTypeEnum.POLYGON_MESH, "A13", "R", "13", "13", 200, 200, "MCP_S11W_CAT");
            Report(m, b, "catalog mesh after Insert (no commit)", kgm);
            Report(m, a, "user mesh (no commit, after 2nd insert)", kgm);
            m.CommitChanges();
            Report(m, a, "user mesh after CommitChanges", kgm);
            Report(m, b, "catalog mesh after CommitChanges", kgm);
            Report(m, (RebarMesh)m.SelectModelObject(a.Identifier), "user mesh reselected", kgm);
            Report(m, (RebarMesh)m.SelectModelObject(b.Identifier), "catalog mesh reselected", kgm);
            var ids = new List<Tekla.Structures.Identifier> { a.Identifier, b.Identifier };
            var bulk = m.GetReportPropertyDouble(ids, "WEIGHT_TOTAL");
            o.WriteLine("bulk WEIGHT_TOTAL [user, catalog]: count=" + (bulk?.Count ?? -1) + " values=" + (bulk == null ? "null" : string.Join(", ", bulk.Cast<object>())));
            var bulkA = m.GetReportPropertyDouble(new List<Tekla.Structures.Identifier> { a.Identifier }, "WEIGHT_TOTAL");
            o.WriteLine("bulk WEIGHT_TOTAL [user only]: " + (bulkA == null ? "null" : string.Join(", ", bulkA.Cast<object>())));
            var bulkB = m.GetReportPropertyDouble(new List<Tekla.Structures.Identifier> { b.Identifier }, "WEIGHT_TOTAL");
            o.WriteLine("bulk WEIGHT_TOTAL [catalog only]: " + (bulkB == null ? "null" : string.Join(", ", bulkB.Cast<object>())));
        }
        catch (Exception ex) { o.WriteLine("ERROR " + ex); }
        finally
        {
            for (int i = Made.Count - 1; i >= 0; i--) { try { ((TSM.ModelObject)Made[i]).Delete(); } catch { } }
            m.CommitChanges();
            var en = m.GetModelObjectSelector().GetObjectsByBoundingBox(new Point(109000, -1000, -1000), new Point(117000, 4000, 1000));
            int left = 0; while (en.MoveNext()) if (en.Current is Part || en.Current is Reinforcement) left++;
            o.WriteLine("cleanup: parts/rebar left in test area=" + left);
        }
        return 0;
    }

    private static string Get(Dictionary<string, double> d, string k) => d.TryGetValue(k, out var v) ? v.ToString() : "n/a";

    private static RebarMesh Mesh(Part father, RebarMesh.RebarMeshTypeEnum type, string cat, string grade, string ls, string cs, double sl, double sc, string name)
    {
        double zb = father.GetSolid().MinimumPoint.Z;
        var x = new RebarMesh { Father = father, MeshType = type, CatalogName = cat, Grade = grade, Name = name, Class = 4 };
        var poly = new Polygon(); foreach (var p in new[] { new Point(110000, 0, zb), new Point(116000, 0, zb), new Point(116000, 3000, zb), new Point(110000, 3000, zb) }) poly.Points.Add(p);
        x.Polygon = poly; x.StartPoint = new Point(110000, 0, zb); x.EndPoint = new Point(116000, 0, zb);
        x.LongitudinalSize = ls; x.CrossSize = cs; x.LongitudinalSpacingMethod = RebarMesh.RebarMeshSpacingMethodEnum.SPACING_TYPE_SAME_DISTANCE;
        x.LongitudinalDistances = new ArrayList { sl }; x.CrossDistances = new ArrayList { sc }; x.CrossBarLocation = RebarMesh.RebarMeshCrossBarLocationEnum.LOCATION_TYPE_ABOVE;
        x.OnPlaneOffsets = new ArrayList { 40.0 }; x.FromPlaneOffset = 40; x.RadiusValues = new ArrayList { 26.0 };
        x.LeftOverhangCross = 0; x.LeftOverhangLongitudinal = 0; x.RightOverhangCross = 0; x.RightOverhangLongitudinal = 0;
        x.NumberingSeries.Prefix = "MW"; x.NumberingSeries.StartNumber = 1;
        x.StartPointOffsetType = Reinforcement.RebarOffsetTypeEnum.OFFSET_TYPE_COVER_THICKNESS; x.StartPointOffsetValue = 40;
        x.EndPointOffsetType = Reinforcement.RebarOffsetTypeEnum.OFFSET_TYPE_COVER_THICKNESS; x.EndPointOffsetValue = 40;
        x.CutByFatherPartCuts = false; x.Length = 5900; x.Width = 2400;
        x.StartHook = new RebarHookData { Shape = RebarHookData.RebarHookShapeEnum.NO_HOOK }; x.EndHook = new RebarHookData { Shape = RebarHookData.RebarHookShapeEnum.NO_HOOK };
        o.WriteLine(name + " insert=" + Track(x, x.Insert()) + " guid=" + x.Identifier.GUID);
        return x;
    }

    private static void Report(TSM.Model m, RebarMesh x, string label, Dictionary<string, double> kgm)
    {
        double wt = 0, w = 0, len = 0, lt = 0, wn = 0; int n = 0;
        bool okWt = x.GetReportProperty("WEIGHT_TOTAL", ref wt), okW = x.GetReportProperty("WEIGHT", ref w), okL = x.GetReportProperty("LENGTH", ref len), okLt = x.GetReportProperty("LENGTH_TOTAL", ref lt), okN = x.GetReportProperty("NUMBER", ref n), okWn = x.GetReportProperty("WEIGHT_NET", ref wn);
        double mm = 0; int bars = 0;
        foreach (RebarGeometry g in x.GetRebarGeometries(false)) { bars++; var pts = g.Shape.Points.Cast<Point>().ToList(); for (int i = 0; i + 1 < pts.Count; i++) mm += Distance.PointToPoint(pts[i], pts[i + 1]); }
        double k = kgm.TryGetValue(x.Grade + " " + x.LongitudinalSize, out var v) ? v : kgm.Where(e => e.Key.EndsWith(" " + x.LongitudinalSize)).Select(e => e.Value).FirstOrDefault();
        o.WriteLine(label + ": WEIGHT_TOTAL=" + (okWt ? wt.ToString() : "n/a") + " WEIGHT=" + (okW ? w.ToString() : "n/a") + " WEIGHT_NET=" + (okWn ? wn.ToString() : "n/a") + " LENGTH=" + (okL ? len.ToString() : "n/a") + " LENGTH_TOTAL=" + (okLt ? lt.ToString() : "n/a") + " NUMBER=" + (okN ? n.ToString() : "n/a") +
                    " | bars=" + bars + " total length=" + Math.Round(mm) + " mm x " + k + " kg/m = " + Math.Round(mm / 1000 * k, 2) + " kg");
    }

    private static bool Track(object mo, bool ok) { if (ok) Made.Add(mo); return ok; }
}

