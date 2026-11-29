// Spike S14 (Phase 14): which drawing operations work with the drawing closed vs open, and do the results survive
// close(save) + reopen. WRITES: creates one cast unit drawing of an existing numbered concrete part with rebar, then deletes it.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Tekla.Structures.Geometry3d;
using TSD = Tekla.Structures.Drawing;
using TSM = Tekla.Structures.Model;

internal static class Probe20
{
    private static TextWriter o;

    public static int Run(TextWriter w)
    {
        o = w;
        var m = new TSM.Model();
        var dh = new TSD.DrawingHandler();
        if (!m.GetConnectionStatus() || !dh.GetConnectionStatus()) { o.WriteLine("Not connected"); return 1; }
        if (dh.IsAnyDrawingOpen()) { o.WriteLine("A drawing is open in Tekla; close it first."); return 2; }

        TSM.Part part = null;
        var en = m.GetModelObjectSelector().GetAllObjectsWithType(TSM.ModelObject.ModelObjectEnum.BEAM);
        while (en.MoveNext())
            if (en.Current is TSM.Part p && p.Material.MaterialString.StartsWith("C") && p.GetReinforcements().GetSize() > 0 && TSM.Operations.Operation.IsNumberingUpToDate(p)) { part = p; break; }
        if (part == null) { o.WriteLine("no numbered concrete beam with rebar"); return 3; }
        o.WriteLine("part " + part.Identifier.GUID + " " + part.Name + " " + part.Profile.ProfileString + " rebar objects=" + part.GetReinforcements().GetSize());

        var d = new TSD.CastUnitDrawing(part.GetAssembly().Identifier, "standard");
        o.WriteLine("insert drawing=" + d.Insert() + " mark=" + d.Mark);
        try
        {
            o.WriteLine("=== A. drawing closed");
            Dump(d, "closed");
            var view = FirstView(d);
            Try("closed: move view", () => { view.Origin = new Point(view.Origin.X + 10, view.Origin.Y, 0); return view.Modify(); });
            Try("closed: scale view 1:30", () => { view.Attributes.Scale = 30; return view.Modify(); });
            Try("closed: add mark", () => AddMark(view));
            Try("closed: add dimension", () => AddDim(view));
            Try("closed: add text", () => new TSD.Text(view, new Point(0, 0, 0), "MCP_S14_CLOSED").Insert());
            Try("closed: create 3d view", () => TSD.View.Create3dView(d, new Point(300, 100, 0), new TSD.View.ViewAttributes(), out TSD.View v3));
            Try("closed: PlaceViews", () => d.PlaceViews());
            Try("closed: set UDA", () => d.SetUserProperty("MCP_S14", "closed") && d.Modify());
            Try("closed: CommitChanges", () => d.CommitChanges());
            Dump(d, "closed after writes");

            o.WriteLine("=== B. drawing open");
            o.WriteLine("open=" + dh.SetActiveDrawing(d, false));
            var ad = dh.GetActiveDrawing();
            view = FirstView(ad);
            var o0 = view.Origin; double s0 = view.Attributes.Scale;
            Try("open: move view", () => { view.Origin = new Point(view.Origin.X + 10, view.Origin.Y, 0); return view.Modify(); });
            Try("open: scale view 1:30", () => { view.Attributes.Scale = 30; return view.Modify(); });
            Try("open: add mark", () => AddMark(view));
            Try("open: add dimension", () => AddDim(view));
            Try("open: add text", () => new TSD.Text(view, new Point(0, 0, 0), "MCP_S14_OPEN").Insert());
            Try("open: create 3d view", () => TSD.View.Create3dView(ad, new Point(300, 100, 0), new TSD.View.ViewAttributes(), out TSD.View v3));
            Try("open: section view", () =>
            {
                var b = view.RestrictionBox;
                double mx = (b.MinPoint.X + b.MaxPoint.X) / 2;
                return TSD.View.CreateSectionView(view, new Point(mx, b.MaxPoint.Y + 100, 0), new Point(mx, b.MinPoint.Y - 100, 0), new Point(400, 300, 0), 200, 200,
                    new TSD.View.ViewAttributes(), new TSD.SectionMarkBase.SectionMarkAttributes(), out TSD.View sv, out TSD.SectionMark sm);
            });
            Try("open: PlaceViews", () => ad.PlaceViews());
            Try("open: set UDA", () => ad.SetUserProperty("MCP_S14", "open") && ad.Modify());
            Try("open: CommitChanges", () => ad.CommitChanges());
            view.Select();
            o.WriteLine("  view origin " + o0 + " -> " + view.Origin + ", scale " + s0 + " -> " + view.Attributes.Scale);
            Dump(ad, "open after writes");
            Try("open: delete first text", () => { var t = Each(ad.GetSheet().GetAllObjects(typeof(TSD.Text))).OfType<TSD.Text>().FirstOrDefault(x => x.TextString.StartsWith("MCP_S14")); return t != null && t.Delete(); });
            o.WriteLine("close(save)=" + dh.CloseActiveDrawing(true));

            o.WriteLine("=== C. after close(save): closed read, then reopen");
            var d2 = Find(dh, d.Mark);
            Dump(d2, "closed after save");
            string uda = null; d2.GetUserProperty("MCP_S14", ref uda); o.WriteLine("  UDA MCP_S14=" + uda);
            o.WriteLine("reopen=" + dh.SetActiveDrawing(d2, false));
            Dump(dh.GetActiveDrawing(), "reopened");
            dh.CloseActiveDrawing(false);
        }
        catch (Exception ex) { o.WriteLine("ERROR " + ex); }
        finally
        {
            if (dh.IsAnyDrawingOpen()) dh.CloseActiveDrawing(false);
            var d3 = Find(dh, d.Mark);
            o.WriteLine("delete drawing=" + (d3 != null && d3.Delete()) + " still listed=" + (Find(dh, d.Mark) != null));
        }
        return 0;
    }

    /// <summary>Follow-up: front/section/detail views, rebar marks, mark -> model id, persistence counts, closed delete.</summary>
    public static int Followup(TextWriter w)
    {
        o = w;
        var m = new TSM.Model(); var dh = new TSD.DrawingHandler();
        if (dh.IsAnyDrawingOpen()) { o.WriteLine("A drawing is open in Tekla; close it first."); return 2; }
        var part = (TSM.Part)m.SelectModelObject(new Tekla.Structures.Identifier(new Guid("1504a1b5-f346-4d99-bd51-840c6a34298c")));
        var d = new TSD.CastUnitDrawing(part.GetAssembly().Identifier, "standard");
        o.WriteLine("insert=" + d.Insert() + " created=" + d.CreationDate.ToString("yyyyMMddHHmmss"));
        var created = d.CreationDate;
        try
        {
            o.WriteLine("open=" + dh.SetActiveDrawing(d, false));
            var ad = dh.GetActiveDrawing();
            TSD.View front = null;
            Try("front view", () => TSD.View.CreateFrontView(ad, new Point(200, 150, 0), new TSD.View.ViewAttributes(), out front));
            if (front != null)
            {
                var b = front.RestrictionBox;
                o.WriteLine("  front box " + b.MinPoint + " .. " + b.MaxPoint + " scale 1:" + front.Attributes.Scale);
                double mx = (b.MinPoint.X + b.MaxPoint.X) / 2;
                Try("section from front", () => TSD.View.CreateSectionView(front, new Point(mx, b.MaxPoint.Y + 50, 0), new Point(mx, b.MinPoint.Y - 50, 0), new Point(350, 150, 0), 100, 100,
                    new TSD.View.ViewAttributes(), new TSD.SectionMarkBase.SectionMarkAttributes(), out TSD.View sv, out TSD.SectionMark sm));
                Try("detail from front", () => TSD.View.CreateDetailView(front, new Point(b.MinPoint.X + 200, (b.MinPoint.Y + b.MaxPoint.Y) / 2, 0), new Point(b.MinPoint.X + 500, (b.MinPoint.Y + b.MaxPoint.Y) / 2, 0),
                    new Point(b.MinPoint.X + 600, b.MaxPoint.Y + 200, 0), new Point(350, 60, 0), new TSD.View.ViewAttributes(), new TSD.DetailMark.DetailMarkAttributes(), out TSD.View dv, out TSD.DetailMark dm));
                var p0 = Each(front.GetModelObjects()).OfType<TSD.Part>().FirstOrDefault();
                o.WriteLine("  part drawing object model id=" + p0?.ModelIdentifier.ID + " guid=" + p0?.ModelIdentifier.GUID + " -> " + (p0 == null ? "" : m.SelectModelObject(p0.ModelIdentifier)?.GetType().Name + " " + (m.SelectModelObject(p0.ModelIdentifier) as TSM.Part)?.Name));
                Try("part mark", () => new TSD.Mark(p0).Insert());
                var rb = Each(front.GetModelObjects()).OfType<TSD.ReinforcementBase>().ToList();
                o.WriteLine("  reinforcement objects in front: " + string.Join(", ", rb.GroupBy(x => x.GetType().Name).Select(g => g.Key + "=" + g.Count())) + " ids: " + string.Join(",", rb.Take(3).Select(x => x.ModelIdentifier.ID + "->" + m.SelectModelObject(x.ModelIdentifier)?.GetType().Name)));
                if (rb.Count > 0)
                {
                    Try("rebar Mark", () => { var mk = new TSD.Mark(rb[0]); bool ok = mk.Insert(); if (ok) { mk.Select(); o.WriteLine("    rebar mark content: " + Content(mk)); } return ok; });
                }
                var bb = front.RestrictionBox;
                Try("dimension in front", () => new TSD.StraightDimensionSetHandler().CreateDimensionSet(front, new TSD.PointList { new Point(bb.MinPoint.X, bb.MinPoint.Y, 0), new Point(bb.MaxPoint.X, bb.MinPoint.Y, 0) }, new Vector(0, -1, 0), 100) != null);
                Try("text in front", () => new TSD.Text(front, new Point(0, 0, 0), "MCP_S14_F").Insert());
                ad.CommitChanges();
                Counts(ad, "open, after writes");
                var mk1 = Each(ad.GetSheet().GetAllObjects(typeof(TSD.Mark))).OfType<TSD.Mark>().FirstOrDefault();
                if (mk1 != null) o.WriteLine("  mark related ids: " + string.Join(",", Each(mk1.GetRelatedObjects()).OfType<TSD.ModelObject>().Select(x => x.GetType().Name + ":" + x.ModelIdentifier.ID)));
            }
            o.WriteLine("close(save)=" + dh.CloseActiveDrawing(true));
            var d2 = ByCreated(dh, created);
            o.WriteLine("found after close=" + (d2 != null));
            Counts(d2, "closed after save");
            var t = Each(d2.GetSheet().GetAllObjects(typeof(TSD.Text))).OfType<TSD.Text>().FirstOrDefault(x => x.TextString == "MCP_S14_F");
            Try("closed: delete text", () => t != null && t.Delete());
            var ds = Each(d2.GetSheet().GetAllObjects(typeof(TSD.StraightDimensionSet))).OfType<TSD.StraightDimensionSet>().FirstOrDefault();
            Try("closed: modify dimension distance", () => { ds.Distance = 300; return ds.Modify(); });
            var mk2 = Each(d2.GetSheet().GetAllObjects(typeof(TSD.Mark))).OfType<TSD.Mark>().FirstOrDefault();
            Try("closed: move mark", () => { mk2.InsertionPoint = new Point(mk2.InsertionPoint.X + 20, mk2.InsertionPoint.Y, 0); return mk2.Modify(); });
            Try("closed: delete mark", () => { var x = Each(d2.GetSheet().GetAllObjects(typeof(TSD.Mark))).OfType<TSD.Mark>().Skip(1).FirstOrDefault(); return x != null && x.Delete(); });
            Try("closed: CommitChanges", () => d2.CommitChanges());
            Counts(d2, "closed after closed edits");
            o.WriteLine("reopen=" + dh.SetActiveDrawing(d2, false));
            Counts(dh.GetActiveDrawing(), "reopened");
            var ds2 = Each(dh.GetActiveDrawing().GetSheet().GetAllObjects(typeof(TSD.StraightDimensionSet))).OfType<TSD.StraightDimensionSet>().FirstOrDefault();
            o.WriteLine("  dimension distance after reopen=" + ds2?.Distance);
            dh.CloseActiveDrawing(false);
        }
        catch (Exception ex) { o.WriteLine("ERROR " + ex); }
        finally
        {
            if (dh.IsAnyDrawingOpen()) dh.CloseActiveDrawing(false);
            var d3 = ByCreated(dh, created);
            o.WriteLine("delete drawing=" + (d3 != null && d3.Delete()) + " still listed=" + (ByCreated(dh, created) != null));
        }
        return 0;
    }

    /// <summary>Are drawing object hash codes stable across enumerations, open/closed and reopen?</summary>
    public static int Hashes(TextWriter w)
    {
        o = w;
        var m = new TSM.Model(); var dh = new TSD.DrawingHandler();
        if (dh.IsAnyDrawingOpen()) { o.WriteLine("A drawing is open"); return 2; }
        var part = (TSM.Part)m.SelectModelObject(new Tekla.Structures.Identifier(new Guid("1504a1b5-f346-4d99-bd51-840c6a34298c")));
        var d = new TSD.CastUnitDrawing(part.GetAssembly().Identifier, "standard"); d.Insert(); var created = d.CreationDate;
        try
        {
            dh.SetActiveDrawing(d, false); var ad = dh.GetActiveDrawing();
            TSD.View.CreateFrontView(ad, new Point(200, 150, 0), new TSD.View.ViewAttributes(), out TSD.View front);
            new TSD.Text(front, new Point(0, 0, 0), "MCP_H").Insert();
            new TSD.Mark(Each(front.GetModelObjects()).OfType<TSD.Part>().First()).Insert();
            ad.CommitChanges();
            string Sig(TSD.Drawing x) => string.Join(" ", Each(x.GetSheet().GetAllObjects()).Where(q => q is TSD.View || q is TSD.Text || q is TSD.Mark || q is TSD.StraightDimensionSet).Select(q => q.GetType().Name[0] + ":" + q.GetHashCode()).OrderBy(s => s));
            string a1 = Sig(ad), a2 = Sig(ad);
            o.WriteLine("open enum1: " + a1); o.WriteLine("open same twice: " + (a1 == a2));
            dh.CloseActiveDrawing(true);
            var d2 = ByCreated(dh, created); string c1 = Sig(d2);
            o.WriteLine("closed: " + c1); o.WriteLine("closed == open: " + (c1 == a1));
            dh.SetActiveDrawing(d2, false); string r1 = Sig(dh.GetActiveDrawing());
            o.WriteLine("reopened == open: " + (r1 == a1));
            var t = Each(dh.GetActiveDrawing().GetSheet().GetAllObjects(typeof(TSD.Text))).First();
            var t2 = Each(dh.GetActiveDrawing().GetSheet().GetAllObjects(typeof(TSD.Text))).First();
            o.WriteLine("Equals across enumerations: " + t.Equals(t2));
            dh.CloseActiveDrawing(false);
        }
        catch (Exception ex) { o.WriteLine("ERROR " + ex); }
        finally { if (dh.IsAnyDrawingOpen()) dh.CloseActiveDrawing(false); var d3 = ByCreated(dh, created); o.WriteLine("deleted=" + (d3 != null && d3.Delete())); }
        return 0;
    }

    /// <summary>Read-only: which calls throw on the objects of a closed drawing?</summary>
    public static int ClosedCalls(TextWriter w)
    {
        o = w;
        var dh = new TSD.DrawingHandler();
        if (dh.IsAnyDrawingOpen()) { o.WriteLine("A drawing is open"); return 2; }
        var e = dh.GetDrawings(); TSD.Drawing d = null;
        while (e.MoveNext()) if (e.Current is TSD.CastUnitDrawing) { d = e.Current; break; }
        o.WriteLine("drawing " + d?.Mark);
        var fails = new Dictionary<string, int>(); var oks = new Dictionary<string, int>();
        void T(string what, Action a) { try { a(); oks[what] = oks.TryGetValue(what, out var n) ? n + 1 : 1; } catch (Exception ex) { string k = what + " -> " + ex.GetBaseException().Message; fails[k] = fails.TryGetValue(k, out var n) ? n + 1 : 1; } }
        foreach (var v in Each(d.GetSheet().GetAllViews()).OfType<TSD.View>())
            foreach (var x in Each(v.GetAllObjects()))
            {
                string t = x.GetType().Name;
                T(t + ".GetView", () => x.GetView());
                if (x is TSD.ModelObject mo) { T(t + ".GetRelatedObjects", () => Each(mo.GetRelatedObjects()).Count()); T(t + ".ModelIdentifier", () => { var id = mo.ModelIdentifier.ID; }); }
                if (x is TSD.Mark mk) { T("Mark.Select", () => mk.Select()); T("Mark.Content", () => { foreach (var c in mk.Attributes.Content) { } }); T("Mark.GetRelatedObjects", () => Each(mk.GetRelatedObjects()).Count()); T("Mark.InsertionPoint", () => { var p = mk.InsertionPoint; }); }
                if (x is TSD.StraightDimensionSet ds) T("Dim.GetObjects", () => Each(ds.GetObjects()).Count());
            }
        foreach (var k in oks) o.WriteLine("  ok   " + k.Key + " x" + k.Value);
        foreach (var k in fails) o.WriteLine("  FAIL " + k.Key + " x" + k.Value);
        return 0;
    }

    private static TSD.Drawing ByCreated(TSD.DrawingHandler dh, DateTime created)
    {
        var e = dh.GetDrawings();
        while (e.MoveNext()) if (e.Current is TSD.CastUnitDrawing && Math.Abs((e.Current.CreationDate - created).TotalSeconds) < 1) return e.Current;
        return null;
    }

    private static void Counts(TSD.Drawing d, string label)
    {
        var all = Each(d.GetSheet().GetAllObjects()).ToList();
        var views = all.OfType<TSD.View>().ToList();
        o.WriteLine("  [" + label + "] views: " + string.Join(", ", views.Select(v => v.ViewType + " 1:" + v.Attributes.Scale)) + " | " + string.Join(", ", all.GroupBy(x => x.GetType().Name).Where(g => g.Key != "View").Select(g => g.Key + "=" + g.Count())));
        foreach (var mk in all.OfType<TSD.Mark>().Take(4)) o.WriteLine("    mark '" + Content(mk) + "'");
    }

    private static bool AddMark(TSD.View view)
    {
        var mo = Each(view.GetModelObjects()).OfType<TSD.Part>().FirstOrDefault();
        if (mo == null) { o.WriteLine("    no part in view"); return false; }
        var mk = new TSD.Mark(mo);
        bool ok = mk.Insert();
        if (ok) o.WriteLine("    mark content: " + Content(mk));
        return ok;
    }

    private static bool AddDim(TSD.View view)
    {
        var b = view.RestrictionBox;
        var pts = new TSD.PointList { new Point(b.MinPoint.X, b.MinPoint.Y, 0), new Point(b.MaxPoint.X, b.MinPoint.Y, 0) };
        var ds = new TSD.StraightDimensionSetHandler().CreateDimensionSet(view, pts, new Vector(0, -1, 0), 200);
        return ds != null;
    }

    private static void Dump(TSD.Drawing d, string label)
    {
        try
        {
            var views = Each(d.GetSheet().GetAllViews()).OfType<TSD.View>().ToList();
            o.WriteLine("  [" + label + "] views=" + views.Count + " (" + string.Join(", ", views.Select(v => v.ViewType + " 1:" + v.Attributes.Scale + " @" + Math.Round(v.Origin.X) + "," + Math.Round(v.Origin.Y))) + ")");
            var all = Each(d.GetSheet().GetAllObjects()).ToList();
            o.WriteLine("    sheet objects by type: " + string.Join(", ", all.GroupBy(x => x.GetType().Name).Select(g => g.Key + "=" + g.Count())));
            var marks = all.OfType<TSD.Mark>().Take(3).ToList();
            foreach (var mk in marks)
            {
                var rel = Each(mk.GetRelatedObjects()).OfType<TSD.ModelObject>().Select(x => x.GetType().Name + ":" + x.ModelIdentifier.GUID).FirstOrDefault();
                o.WriteLine("    mark '" + Content(mk) + "' related=" + rel);
            }
            var rb = all.OfType<TSD.ReinforcementBase>().FirstOrDefault();
            if (rb != null) o.WriteLine("    reinforcement drawing object " + rb.GetType().Name + " model=" + rb.ModelIdentifier.GUID + " related marks=" + Each(rb.GetRelatedObjects()).Count(x => x is TSD.MarkBase));
        }
        catch (Exception ex) { o.WriteLine("  [" + label + "] read failed: " + ex.GetBaseException().Message); }
    }

    private static string Content(TSD.Mark mk)
    {
        var parts = new List<string>();
        foreach (var e in mk.Attributes.Content)
        {
            if (e is TSD.PropertyElement pe) parts.Add(pe.Name + "=" + pe.Value);
            else if (e is TSD.TextElement te) parts.Add("'" + te.Value + "'");
            else parts.Add(e.GetType().Name);
        }
        return string.Join(" ", parts);
    }

    private static TSD.View FirstView(TSD.Drawing d) => Each(d.GetSheet().GetAllViews()).OfType<TSD.View>().First();

    private static TSD.Drawing Find(TSD.DrawingHandler dh, string mark)
    {
        var e = dh.GetDrawings();
        while (e.MoveNext()) if (e.Current.Mark == mark && e.Current is TSD.CastUnitDrawing) return e.Current;
        return null;
    }

    private static void Try(string label, Func<bool> f)
    {
        try { o.WriteLine("  " + label + ": " + f()); }
        catch (Exception ex) { o.WriteLine("  " + label + ": threw " + ex.GetType().Name + ": " + ex.GetBaseException().Message); }
    }

    private static IEnumerable<TSD.DrawingObject> Each(TSD.DrawingObjectEnumerator e) { while (e.MoveNext()) yield return e.Current; }
}
