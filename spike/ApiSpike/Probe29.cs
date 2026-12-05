// Spike S23 (2026-12-05, report D-02, D-03, D-04, D-06, D-07): drawing view coordinate systems, section depth and rebar, cast unit
// coordinate system setting, views in a GA drawing. WRITES drawings only (model copy only); every test drawing and file is deleted again.
//   views <partGuid> [keep]  cast unit drawing "standard" of the part: front + top view 1:25, sections from both with the cut line in both
//                            orders, and a vertical cut ±100 with view settings (none) / step_6 / MOS_marks. Per view: ViewCoordinateSystem,
//                            look direction (−Z of the view system), RestrictionBox; per rebar object: model bars and how many lie inside the
//                            restriction box; per mark: related drawing objects and the rebar set behind them.
//   cs <partGuid>            dv.coord_sys 0..7: temp <model>\attributes\MCP_S23_cs<N>.cud (copy of standard.cud with front + top views, no 3D)
//                            → drawing → view systems of the front and top views
//   ga <partGuid>            GA drawing: new View(sheet, plan system, display system, box, "standard").Insert() and Create3dView with a system
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Tekla.Structures.Geometry3d;
using TSD = Tekla.Structures.Drawing;
using TSM = Tekla.Structures.Model;

internal static class Probe29
{
    private static TextWriter o;

    public static int Run(TextWriter w, string[] a)
    {
        o = w; var m = new TSM.Model(); var dh = new TSD.DrawingHandler();
        if (!m.GetConnectionStatus() || !dh.GetConnectionStatus()) { o.WriteLine("Not connected"); return 1; }
        var info = m.GetInfo();
        o.WriteLine("model " + info.ModelPath);
        if (info.ModelPath.IndexOf("SSMC_Tekla", StringComparison.OrdinalIgnoreCase) >= 0 || info.ModelPath.IndexOf("RC-MCP", StringComparison.OrdinalIgnoreCase) >= 0) { o.WriteLine("refused: read-only model"); return 2; }
        if (dh.IsAnyDrawingOpen()) { o.WriteLine("A drawing is open in Tekla; close it first."); return 2; }
        TSM.Beam temp = null;
        if (a[1] == "newbeam")   // temp horizontal beam along x at x >= 100 m, deleted at the end
        {
            temp = new TSM.Beam(new Point(100000, 0, 0), new Point(104000, 0, 0)) { Name = "MCP_S23_BEAM", Material = { MaterialString = "C40" }, Profile = { ProfileString = "500*300" }, CastUnitType = TSM.Part.CastUnitTypeEnum.CAST_IN_PLACE };
            temp.Class = "3";
            o.WriteLine("temp beam insert=" + temp.Insert() + " commit=" + m.CommitChanges());
            a[1] = temp.Identifier.GUID.ToString();
        }
        try { return Run2(m, dh, info, a); }
        finally { if (temp != null) o.WriteLine("temp beam delete=" + temp.Delete() + " commit=" + m.CommitChanges()); }
    }

    private static int Run2(TSM.Model m, TSD.DrawingHandler dh, TSM.ModelInfo info, string[] a)
    {
        var part = m.SelectModelObject(new Tekla.Structures.Identifier(new Guid(a[1]))) as TSM.Part;
        if (part == null) { o.WriteLine("part not found"); return 3; }
        var sb = part.GetSolid();
        o.WriteLine("part " + part.Name + " " + part.Profile.ProfileString + " solid " + P3(sb.MinimumPoint) + ".." + P3(sb.MaximumPoint) + " start " + P3(((TSM.Beam)part).StartPoint) + " end " + P3(((TSM.Beam)part).EndPoint));
        switch (a[0])
        {
            case "views": return Views(m, dh, part, a.Contains("keep"));
            case "cs": return Cs(m, dh, part, info.ModelPath, a.Skip(2).Select(int.Parse).DefaultIfEmpty(-1).ToArray());
            case "ga": return Ga(m, dh, part, false);
            case "cuview": return Ga(m, dh, part, true);
        }
        o.WriteLine("modes: views | cs | ga"); return 1;
    }

    // ---------------- views (D-03, D-04, D-02) ----------------
    private static int Views(TSM.Model m, TSD.DrawingHandler dh, TSM.Part part, bool keep)
    {
        var d = new TSD.CastUnitDrawing(part.GetAssembly().Identifier, "standard");
        if (!d.Insert()) { o.WriteLine("drawing insert failed"); return 4; }
        var created = d.CreationDate; o.WriteLine("drawing " + d.Mark);
        try
        {
            Ok("open hidden", dh.SetActiveDrawing(d, false));
            var ad = dh.GetActiveDrawing();
            Ok("front", TSD.View.CreateFrontView(ad, new Point(60, 220, 0), new TSD.View.ViewAttributes(), out TSD.View front));
            Ok("top", TSD.View.CreateTopView(ad, new Point(60, 80, 0), new TSD.View.ViewAttributes(), out TSD.View top));
            foreach (var v in new[] { front, top }) { v.Attributes.Scale = 25; v.Modify(); }
            Ok("commit", ad.CommitChanges()); front.Select(); top.Select();
            Show("front", front); Show("top", top);
            var bmin = part.GetSolid().MinimumPoint; var bmax = part.GetSolid().MaximumPoint;
            double cx = (bmin.X + bmax.X) / 2, cy = (bmin.Y + bmax.Y) / 2, cz = (bmin.Z + bmax.Z) / 2;
            var cuts = new List<(string label, TSD.View from, Point s, Point e, double up, double down, string attr)>
            {
                ("S1 front horiz x+", front, new Point(bmin.X - 200, cy, cz), new Point(bmax.X + 200, cy, cz), 100, 100, null),
                ("S2 front horiz x-", front, new Point(bmax.X + 200, cy, cz), new Point(bmin.X - 200, cy, cz), 100, 100, null),
                ("S3 top along y+", top, new Point(cx, bmin.Y - 200, cz), new Point(cx, bmax.Y + 200, cz), 100, 100, null),
                ("S4 top along y-", top, new Point(cx, bmax.Y + 200, cz), new Point(cx, bmin.Y - 200, cz), 100, 100, null),
                ("S5 front vert z-", front, new Point(cx, cy, bmax.Z + 200), new Point(cx, cy, bmin.Z - 200), 100, 100, null),
                ("S6 front vert z- step_6", front, new Point(cx, cy, bmax.Z + 200), new Point(cx, cy, bmin.Z - 200), 100, 100, "step_6"),
                ("S7 front vert z- MOS_marks", front, new Point(cx, cy, bmax.Z + 200), new Point(cx, cy, bmin.Z - 200), 100, 100, "MOS_marks"),
                ("S8 front vert z- depth 20/300", front, new Point(cx, cy, bmax.Z + 200), new Point(cx, cy, bmin.Z - 200), 20, 300, null),
            };
            double x = 150;
            foreach (var c in cuts)
            {
                var toView = MatrixFactory.ToCoordinateSystem(c.from.DisplayCoordinateSystem);
                Point s = toView.Transform(c.s), e = toView.Transform(c.e); s.Z = 0; e.Z = 0;
                var va = c.attr == null ? new TSD.View.ViewAttributes() : new TSD.View.ViewAttributes(c.attr);
                bool ok = TSD.View.CreateSectionView(c.from, s, e, new Point(x, 150, 0), c.up, c.down, va, new TSD.SectionMarkBase.SectionMarkAttributes(), out TSD.View sv, out TSD.SectionMark sm);
                x += 30;
                o.WriteLine("== " + c.label + ": model " + P3(c.s) + " -> " + P3(c.e) + " = view " + P3(s) + " -> " + P3(e) + " up " + c.up + " down " + c.down + " created=" + ok);
                if (!ok || sv == null) continue;
                if (c.attr != null) { sv.Attributes.LoadAttributes(c.attr); }
                sv.Attributes.Scale = 25; sv.Modify(); ad.CommitChanges(); sv.Select();
                Show(c.label, sv);
                Rebar(m, sv);
                if (c.attr == "MOS_marks") Marks(m, sv);
            }
            Ok("close(save)", dh.CloseActiveDrawing(true));
        }
        catch (Exception ex) { o.WriteLine("ERROR " + ex); }
        finally { Cleanup(dh, created, keep); }
        return 0;
    }

    private static void Show(string label, TSD.View v)
    {
        var cs = v.ViewCoordinateSystem; var ds = v.DisplayCoordinateSystem; var z = Vector.Cross(cs.AxisX, cs.AxisY); z.Normalize();
        var dz = Vector.Cross(ds.AxisX, ds.AxisY); dz.Normalize();
        o.WriteLine("  [" + label + "] " + v.ViewType + " 1:" + v.Attributes.Scale + " origin " + P3(v.Origin));
        o.WriteLine("    view cs: origin " + P3(cs.Origin) + " X " + V(cs.AxisX) + " Y " + V(cs.AxisY) + " Z " + V(z) + " => look " + V(new Vector(-z.X, -z.Y, -z.Z)));
        o.WriteLine("    display cs: origin " + P3(ds.Origin) + " X " + V(ds.AxisX) + " Y " + V(ds.AxisY) + " Z " + V(dz));
        var rb = v.RestrictionBox; o.WriteLine("    restriction box " + P3(rb.MinPoint) + ".." + P3(rb.MaxPoint));
    }

    private static void Rebar(TSM.Model m, TSD.View v)
    {
        var toView = MatrixFactory.ToCoordinateSystem(v.ViewCoordinateSystem); var rb = v.RestrictionBox;
        foreach (var r in Each(v.GetAllObjects()).OfType<TSD.ReinforcementBase>())
        {
            var ids = r is TSD.ReinforcementSetGroup sg ? sg.GetModelIdentifiers() : new List<Tekla.Structures.Identifier> { ((TSD.ModelObject)r).ModelIdentifier };
            int inside = 0, total = 0; string set = null;
            foreach (var id in ids)
            {
                var bar = m.SelectModelObject(id) as TSM.Reinforcement; if (bar == null) continue; total++;
                if (set == null) set = ((bar as TSM.SingleRebar)?.GetRebarSet()?.Identifier.GUID.ToString() ?? bar.Identifier.GUID.ToString()).Substring(0, 8);
                bool any = false;
                foreach (TSM.RebarGeometry g in bar.GetRebarGeometries(true))
                    foreach (Point q in g.Shape.Points) { var p = toView.Transform(q); if (p.Z >= rb.MinPoint.Z - 0.5 && p.Z <= rb.MaxPoint.Z + 0.5) any = true; }
                if (any) inside++;
            }
            o.WriteLine("    rebar " + r.GetType().Name + " set " + set + ": model bars " + total + ", with a point inside the box depth " + inside);
        }
    }

    private static void Marks(TSM.Model m, TSD.View v)
    {
        foreach (var mk in Each(v.GetAllObjects()).OfType<TSD.Mark>())
        {
            var rel = Each(mk.GetRelatedObjects()).ToList();
            string sets = string.Join(",", rel.OfType<TSD.ReinforcementSetGroup>().Select(sg =>
            {
                var ids = sg.GetModelIdentifiers(); var b = ids.Count > 0 ? m.SelectModelObject(ids[0]) as TSM.SingleRebar : null;
                return (b?.GetRebarSet()?.Identifier.GUID.ToString() ?? "?").Substring(0, 8);
            }));
            o.WriteLine("    mark at " + P3(mk.InsertionPoint) + " related: " + string.Join(", ", rel.GroupBy(x => x.GetType().Name).Select(g => g.Key + " " + g.Count())) + " -> sets " + sets);
        }
    }

    // ---------------- cs (D-06) ----------------
    private static int Cs(TSM.Model m, TSD.DrawingHandler dh, TSM.Part part, string modelPath, int[] only)
    {
        string attr = Path.Combine(modelPath, "attributes"), src = Path.Combine(attr, "standard.cud");
        if (!File.Exists(src)) { o.WriteLine("no standard.cud in the model"); return 2; }
        var enc = Encoding.GetEncoding(28591);
        var lines = File.ReadAllLines(src, enc);
        foreach (int n in only[0] < 0 ? Enumerable.Range(0, 8).ToArray() : only)
        {
            string name = "MCP_S23_cs" + n, file = Path.Combine(attr, name + ".cud");
            if (File.Exists(file)) { o.WriteLine(file + " exists: stopped"); return 2; }
            var outl = lines.Select(l =>
                l.StartsWith("dv.coord_sys ") ? "dv.coord_sys " + n :
                l.StartsWith("dv.cre_front_view ") ? "dv.cre_front_view 2" :
                l.StartsWith("dv.cre_top_view ") ? "dv.cre_top_view 2" :
                l.StartsWith("dv.cre_end_views ") ? "dv.cre_end_views 2" :
                l.StartsWith("dv.Create3dView ") ? "dv.Create3dView 0" : l).ToArray();
            File.WriteAllLines(file, outl, enc);
            DateTime created = DateTime.MinValue;
            try
            {
                var d = new TSD.CastUnitDrawing(part.GetAssembly().Identifier, name);
                bool ins = d.Insert(); created = d.CreationDate;
                o.WriteLine("== coord_sys " + n + ": insert=" + ins);
                if (!ins) continue;
                bool op = false; try { op = dh.SetActiveDrawing(d, false); } catch (Exception ex) { o.WriteLine("  open failed: " + ex.GetBaseException().Message + " -> reading the closed drawing"); }
                var ad = op ? dh.GetActiveDrawing() : d;
                foreach (var v in Each(ad.GetSheet().GetAllViews()).OfType<TSD.View>()) Show("cs" + n, v);
                dh.CloseActiveDrawing(false);
            }
            catch (Exception ex) { o.WriteLine("ERROR " + ex.GetBaseException().Message); }
            finally
            {
                if (dh.IsAnyDrawingOpen()) dh.CloseActiveDrawing(false);
                if (created != DateTime.MinValue) Cleanup(dh, created, false);
                try { File.Delete(file); } catch (Exception ex) { o.WriteLine("could not delete " + file + ": " + ex.Message); }
            }
        }
        o.WriteLine("temp cud files left: " + Directory.GetFiles(attr, "MCP_S23_cs*").Length);
        return 0;
    }

    // ---------------- ga (D-07) ----------------
    private static int Ga(TSM.Model m, TSD.DrawingHandler dh, TSM.Part part, bool castUnit)
    {
        TSD.Drawing d = castUnit ? (TSD.Drawing)new TSD.CastUnitDrawing(part.GetAssembly().Identifier, "standard") : new TSD.GADrawing("MCP_S23_GA", "standard");
        var dt = castUnit ? typeof(TSD.CastUnitDrawing) : typeof(TSD.GADrawing);
        bool ins = d.Insert(); var created = d.CreationDate;
        o.WriteLine("GA insert=" + ins + " name=" + d.Name);
        if (!ins) return 4;
        try
        {
            Ok("open hidden", dh.SetActiveDrawing(d, false));
            var ad = dh.GetActiveDrawing();
            o.WriteLine("views before: " + Each(ad.GetSheet().GetAllViews()).Count());
            var bmin = part.GetSolid().MinimumPoint; var bmax = part.GetSolid().MaximumPoint;
            var c = new Point((bmin.X + bmax.X) / 2, (bmin.Y + bmax.Y) / 2, bmax.Z);
            var plan = new CoordinateSystem(c, new Vector(1, 0, 0), new Vector(0, 1, 0));
            var box = new AABB(new Point(-1500, -1500, -2000), new Point(1500, 1500, 500));
            var v = new TSD.View(ad.GetSheet(), plan, plan, box, "standard");
            bool vi = false; string err = "";
            try { vi = v.Insert(); } catch (Exception ex) { err = " threw " + ex.GetBaseException().Message; }
            o.WriteLine("new View(plan).Insert=" + vi + err);
            ad.CommitChanges();
            if (vi) { v.Select(); Show("plan", v); Rebar(m, v); }
            var el = new CoordinateSystem(new Point(c.X, bmin.Y, c.Z), new Vector(1, 0, 0), new Vector(0, 0, 1));
            var ev = new TSD.View(ad.GetSheet(), el, el, new AABB(new Point(-1500, -1500, -3000), new Point(1500, 1500, 0)), "standard");
            bool ei = false; try { ei = ev.Insert(); } catch (Exception ex) { o.WriteLine("elevation threw " + ex.GetBaseException().Message); }
            o.WriteLine("new View(elevation).Insert=" + ei); ad.CommitChanges();
            if (ei) { ev.Origin = new Point(200, 150, 0); ev.Modify(); ad.CommitChanges(); ev.Select(); Show("elevation", ev); Rebar(m, ev); }
            bool v3 = false; err = "";
            try
            {
                var e3 = new CoordinateSystem(c, new Vector(1, 1, 0), new Vector(-1, 1, 2));
                v3 = TSD.View.Create3dView(ad, e3, e3, box, new Point(300, 150, 0), new TSD.View.ViewAttributes(), out TSD.View v3d);
                if (v3) { ad.CommitChanges(); v3d.Select(); Show("GA 3d", v3d); }
            }
            catch (Exception ex) { err = " threw " + ex.GetBaseException().Message; }
            o.WriteLine("Create3dView(system)=" + v3 + err);
            o.WriteLine("views after: " + Each(ad.GetSheet().GetAllViews()).Count());
            Ok("close(save)", dh.CloseActiveDrawing(true));
            Ok("reopen", dh.SetActiveDrawing(ByCreated(dh, created, dt), false));
            o.WriteLine("views after reopen: " + Each(dh.GetActiveDrawing().GetSheet().GetAllViews()).Count());
            dh.CloseActiveDrawing(false);
        }
        catch (Exception ex) { o.WriteLine("ERROR " + ex); }
        finally
        {
            if (dh.IsAnyDrawingOpen()) dh.CloseActiveDrawing(false);
            var g = ByCreated(dh, created, dt);
            o.WriteLine("delete GA=" + (g != null && g.Delete()) + " still listed=" + (ByCreated(dh, created, dt) != null));
        }
        return 0;
    }

    private static void Cleanup(TSD.DrawingHandler dh, DateTime created, bool keep)
    {
        if (dh.IsAnyDrawingOpen()) dh.CloseActiveDrawing(false);
        var d = ByCreated(dh, created, typeof(TSD.CastUnitDrawing));
        if (keep) o.WriteLine("kept drawing " + d?.Mark + " created " + created.ToString("yyyyMMddHHmmss"));
        else o.WriteLine("delete drawing=" + (d != null && d.Delete()) + " still listed=" + (ByCreated(dh, created, typeof(TSD.CastUnitDrawing)) != null));
    }

    private static TSD.Drawing ByCreated(TSD.DrawingHandler dh, DateTime created, Type t)
    {
        var e = dh.GetDrawings();
        while (e.MoveNext()) if (t.IsInstanceOfType(e.Current) && Math.Abs((e.Current.CreationDate - created).TotalSeconds) < 1) return e.Current;
        return null;
    }

    private static void Ok(string label, bool r) => o.WriteLine("  " + label + "=" + r);
    private static string P3(Point p) => p == null ? "null" : "(" + Math.Round(p.X, 1) + "," + Math.Round(p.Y, 1) + "," + Math.Round(p.Z, 1) + ")";
    private static string V(Vector v) => "(" + Math.Round(v.X, 3) + "," + Math.Round(v.Y, 3) + "," + Math.Round(v.Z, 3) + ")";
    private static IEnumerable<TSD.DrawingObject> Each(TSD.DrawingObjectEnumerator e) { while (e.MoveNext()) if (e.Current != null) yield return e.Current; }
}
