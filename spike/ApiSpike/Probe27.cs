// Spike S21 (2026-12-04, speed-up report items 2 and 5, empty marks, open/close cost).
//   run <partGuid> [keep]   WRITES (model copy only): cast unit drawing "standard" of the part's cast unit with 3D views
//                           step_1 / step_2 (settings loaded), a front view 1:15 and a section view from it. Then:
//     A view size closed vs open (Width, Height, FrameOrigin, GetAxisAlignedBoundingBox, RestrictionBox)
//     B SetActiveDrawing / CloseActiveDrawing times
//     C every mark: content element count, text, position (empty marks of MOS-None)
//     D rebar objects: type, GetModelIdentifiers count; distance of each auto mark leader point to its bars
//       transformed with View.DisplayCoordinateSystem (checks the transform)
//     E a mark for every unmarked rebar object of the front and section views (leader on a bar point inside the
//       view's RestrictionBox), read back
//   The drawing is deleted unless keep.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Tekla.Structures.Geometry3d;
using TSD = Tekla.Structures.Drawing;
using TSM = Tekla.Structures.Model;

internal static class Probe27
{
    private static TextWriter o;
    private static TSM.Model m;

    public static int Run(TextWriter w, string[] a)
    {
        o = w; m = new TSM.Model(); var dh = new TSD.DrawingHandler();
        if (!m.GetConnectionStatus() || !dh.GetConnectionStatus()) { o.WriteLine("Not connected"); return 1; }
        var info = m.GetInfo();
        o.WriteLine("model " + info.ModelPath);
        if (info.ModelPath.IndexOf("SSMC_Tekla", StringComparison.OrdinalIgnoreCase) >= 0) { o.WriteLine("refused: SSMC_Tekla is read-only"); return 2; }
        if (dh.IsAnyDrawingOpen()) { o.WriteLine("A drawing is open in Tekla; close it first."); return 2; }
        var part = m.SelectModelObject(new Tekla.Structures.Identifier(new Guid(a[1]))) as TSM.Part;
        if (part == null) { o.WriteLine("part not found"); return 3; }
        bool keep = a.Contains("keep");
        var d = new TSD.CastUnitDrawing(part.GetAssembly().Identifier, "standard");
        bool ins = d.Insert();
        o.WriteLine("insert drawing=" + ins + " mark=" + d.Mark);
        if (!ins) return 4;
        var created = d.CreationDate;
        try
        {
            T("open (build)", () => dh.SetActiveDrawing(d, false));
            var ad = dh.GetActiveDrawing();
            var old = Views(ad).ToList();
            TSD.View.Create3dView(ad, new Point(70, 215, 0), new TSD.View.ViewAttributes(), out TSD.View v1);
            Ok("v1 step_1", v1.Attributes.LoadAttributes("step_1") && v1.Modify());
            TSD.View.Create3dView(ad, new Point(205, 215, 0), new TSD.View.ViewAttributes(), out TSD.View v2);
            Ok("v2 step_2", v2.Attributes.LoadAttributes("step_2") && v2.Modify());
            Ok("front", TSD.View.CreateFrontView(ad, new Point(80, 80, 0), new TSD.View.ViewAttributes(), out TSD.View front));
            front.Attributes.Scale = 15; Ok("front scale", front.Modify());
            ad.CommitChanges(); front.Select();
            var rb = front.RestrictionBox;
            o.WriteLine("  front restriction " + P(rb.MinPoint) + " .. " + P(rb.MaxPoint));
            double xm = (rb.MinPoint.X + rb.MaxPoint.X) / 2;
            Ok("section", TSD.View.CreateSectionView(front, new Point(xm, rb.MaxPoint.Y + 200, 0), new Point(xm, rb.MinPoint.Y - 200, 0), new Point(260, 80, 0), 600, 600,
                new TSD.View.ViewAttributes(), new TSD.SectionMarkBase.SectionMarkAttributes(), out TSD.View sec, out TSD.SectionMark _));
            foreach (var v in old) Ok("delete default view " + v.ViewType, v.Delete());
            Ok("commit", ad.CommitChanges());
            T("close(save) (build)", () => dh.CloseActiveDrawing(true));

            var dc = ByCreated(dh, created);
            Dump(dc, "A closed");
            T("open", () => dh.SetActiveDrawing(dc, false));
            ad = dh.GetActiveDrawing();
            Dump(ad, "A open");
            foreach (var v in Views(ad).Where(x => x.ViewType == TSD.View.ViewTypes.FrontView || x.ViewType == TSD.View.ViewTypes.SectionView).ToList())
                MarkAll(v);
            Ok("commit marks", ad.CommitChanges());
            Dump(ad, "E open after marks");
            T("close(save)", () => dh.CloseActiveDrawing(true));
            Dump(ByCreated(dh, created), "E closed after marks");
            for (int i = 0; i < 3; i++)
            {
                var di = ByCreated(dh, created);
                T("B open #" + (i + 1), () => dh.SetActiveDrawing(di, false));
                T("B close(save) #" + (i + 1), () => dh.CloseActiveDrawing(true));
            }
        }
        catch (Exception ex) { o.WriteLine("ERROR " + ex); }
        finally
        {
            if (dh.IsAnyDrawingOpen()) dh.CloseActiveDrawing(false);
            var d3 = ByCreated(dh, created);
            if (keep) o.WriteLine("kept drawing mark=" + d3?.Mark + " created=" + created.ToString("yyyyMMddHHmmss"));
            else o.WriteLine("delete drawing=" + (d3 != null && d3.Delete()) + " still listed=" + (ByCreated(dh, created) != null));
        }
        return 0;
    }

    private static void Dump(TSD.Drawing d, string label)
    {
        o.WriteLine("[" + label + "] sheet " + d.Layout.SheetSize.Width + " x " + d.Layout.SheetSize.Height);
        foreach (var v in Views(d))
        {
            string box;
            try { var b = v.GetAxisAlignedBoundingBox(); box = b == null ? "null" : P(b.LowerLeft) + " .. " + P(b.UpperRight) + " (" + R(b.Width) + " x " + R(b.Height) + ")"; }
            catch (Exception ex) { box = "threw " + ex.GetBaseException().Message; }
            string restr;
            try { var r = v.RestrictionBox; restr = r == null ? "null" : P(r.MinPoint) + " .. " + P(r.MaxPoint); } catch (Exception ex) { restr = "threw " + ex.GetBaseException().Message; }
            o.WriteLine("  view " + v.ViewType + " '" + v.Name + "' 1:" + v.Attributes.Scale + " origin " + P(v.Origin) + " W x H " + R(v.Width) + " x " + R(v.Height) +
                        " frameOrigin " + P(v.FrameOrigin) + " fixed=" + v.Attributes.FixedViewPlacing);
            o.WriteLine("    aabb " + box + " | restriction " + restr);
            var objs = Each(v.GetAllObjects()).ToList();
            var marks = objs.OfType<TSD.MarkBase>().ToList();
            Point[] Bars(TSD.ReinforcementBase r) => Ids(r).SelectMany(id => BarPoints(v, id)).ToArray();
            foreach (var r in objs.OfType<TSD.ReinforcementBase>())
            {
                int n = Each(r.GetRelatedObjects()).OfType<TSD.MarkBase>().Count(x => marks.Any(y => y.IsSameDatabaseObject(x)));
                o.WriteLine("    rebar " + r.GetType().Name + " modelIds=" + Ids(r).Count + " marksInView=" + n);
            }
            foreach (var mk in marks.OfType<TSD.Mark>())
            {
                try { mk.Select(); } catch { }
                int content = -1; try { content = mk.Attributes.Content.Count; } catch { }
                var lp = (mk.Placing as TSD.LeaderLinePlacing)?.StartPoint;
                var rel = Each(mk.GetRelatedObjects()).OfType<TSD.ReinforcementBase>().ToList();
                string dist = "";
                if (lp != null && rel.Count > 0)
                {
                    var pts = rel.SelectMany(Bars).ToList();
                    if (pts.Count > 1) dist = " leader-to-bars " + R(MinDist(lp, pts)) + " mm";
                }
                var bb = mk.GetAxisAlignedBoundingBox();
                o.WriteLine("    mark content=" + content + " text='" + Text(mk) + "' at " + P(mk.InsertionPoint) + " box " + (bb == null ? "null" : R(bb.Width) + "x" + R(bb.Height)) +
                            " leader " + (lp == null ? "-" : P(lp)) + " related rebar=" + rel.Count + dist);
            }
        }
    }

    /// <summary>A mark for every rebar object of the view without a mark; leader on a bar point inside the view's restriction box.</summary>
    private static void MarkAll(TSD.View v)
    {
        var objs = Each(v.GetAllObjects()).ToList();
        var marks = objs.OfType<TSD.MarkBase>().ToList();
        var rb = v.RestrictionBox;
        int k = 0;
        foreach (var r in objs.OfType<TSD.ReinforcementBase>())
        {
            int n = Each(r.GetRelatedObjects()).OfType<TSD.MarkBase>().Count(x => marks.Any(y => y.IsSameDatabaseObject(x)));
            if (n > 0) continue;
            var pts = Ids(r).SelectMany(id => BarPoints(v, id)).ToList();
            var inside = pts.Where(q => q.X >= rb.MinPoint.X - 1 && q.X <= rb.MaxPoint.X + 1 && q.Y >= rb.MinPoint.Y - 1 && q.Y <= rb.MaxPoint.Y + 1 && q.Z >= rb.MinPoint.Z - 1 && q.Z <= rb.MaxPoint.Z + 1).ToList();
            o.WriteLine("  E " + v.ViewType + " rebar " + r.GetType().Name + " points=" + pts.Count + " inside=" + inside.Count);
            if (inside.Count == 0) continue;
            var lp = inside[inside.Count / 2];
            var mk = new TSD.Mark((TSD.ModelObject)r);
            double s = v.Attributes.Scale;
            mk.Placing = new TSD.LeaderLinePlacing(new Point(lp.X, lp.Y, 0));
            mk.InsertionPoint = new Point(lp.X + 15 * s, lp.Y + 10 * s + k * 8 * s, 0);
            bool ok = false; string err = "";
            try { ok = mk.Insert(); } catch (Exception ex) { err = " threw " + ex.GetBaseException().Message; }
            o.WriteLine("    insert=" + ok + err + " leader " + P(lp) + " at " + P(mk.InsertionPoint));
            k++;
        }
    }

    private static List<Tekla.Structures.Identifier> Ids(TSD.ReinforcementBase r)
    {
        if (r is TSD.ReinforcementSetGroup sg) { try { return sg.GetModelIdentifiers() ?? new List<Tekla.Structures.Identifier>(); } catch { return new List<Tekla.Structures.Identifier>(); } }
        var id = ((TSD.ModelObject)r).ModelIdentifier;
        return id.ID == 0 ? new List<Tekla.Structures.Identifier>() : new List<Tekla.Structures.Identifier> { id };
    }

    /// <summary>Bar points (with hooks, segments split in 10) in the view's display coordinates.</summary>
    private static IEnumerable<Point> BarPoints(TSD.View v, Tekla.Structures.Identifier id)
    {
        var bar = m.SelectModelObject(id) as TSM.Reinforcement;
        if (bar == null) yield break;
        var toView = MatrixFactory.ToCoordinateSystem(v.DisplayCoordinateSystem);
        foreach (TSM.RebarGeometry g in bar.GetRebarGeometries(true))
        {
            var p = g.Shape.Points.Cast<Point>().ToList();
            for (int i = 0; i + 1 < p.Count; i++)
                for (int j = 0; j < 10; j++)
                {
                    double t = j / 10.0;
                    yield return toView.Transform(new Point(p[i].X + (p[i + 1].X - p[i].X) * t, p[i].Y + (p[i + 1].Y - p[i].Y) * t, p[i].Z + (p[i + 1].Z - p[i].Z) * t));
                }
            if (p.Count > 0) yield return toView.Transform(p[p.Count - 1]);
        }
    }

    private static double MinDist(Point a, List<Point> pts) => pts.Min(q => Math.Sqrt((q.X - a.X) * (q.X - a.X) + (q.Y - a.Y) * (q.Y - a.Y)));

    private static string Text(TSD.Mark mk)
    {
        var parts = new List<string>();
        foreach (var e in mk.Attributes.Content)
            if (e is TSD.PropertyElement pe && !string.IsNullOrEmpty(pe.Value)) parts.Add(pe.Value);
            else if (e is TSD.TextElement te && !string.IsNullOrEmpty(te.Value)) parts.Add(te.Value);
        return string.Join(" ", parts);
    }

    private static void T(string label, Func<bool> f)
    {
        var sw = Stopwatch.StartNew(); bool r = f();
        o.WriteLine("  " + label + "=" + r + " in " + sw.ElapsedMilliseconds + " ms");
    }

    private static void Ok(string label, bool r) => o.WriteLine("  " + label + "=" + r);
    private static string P(Point p) => p == null ? "null" : "(" + R(p.X) + "," + R(p.Y) + (Math.Abs(p.Z) > 0.05 ? "," + R(p.Z) : "") + ")";
    private static string R(double x) => Math.Round(x, 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
    private static IEnumerable<TSD.View> Views(TSD.Drawing d) => Each(d.GetSheet().GetAllViews()).OfType<TSD.View>();

    private static TSD.Drawing ByCreated(TSD.DrawingHandler dh, DateTime created)
    {
        var e = dh.GetDrawings();
        while (e.MoveNext()) if (e.Current is TSD.CastUnitDrawing && Math.Abs((e.Current.CreationDate - created).TotalSeconds) < 1) return e.Current;
        return null;
    }

    private static IEnumerable<TSD.DrawingObject> Each(TSD.DrawingObjectEnumerator e) { while (e.MoveNext()) if (e.Current != null) yield return e.Current; }
}
