// Spike S14b (Phase 14): measures real effects, not return values. Mark position and identity, mark <-> object links per view,
// dimension distance, view placement and PlaceViews; before commit, after close(save), and after reopen.
// WRITES: one new cast unit drawing of B27. Deletes only that drawing.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Tekla.Structures.Geometry3d;
using TSD = Tekla.Structures.Drawing;
using TSM = Tekla.Structures.Model;

internal static class Probe21
{
    private static TextWriter o;

    public static int Run(TextWriter w)
    {
        o = w;
        var m = new TSM.Model(); var dh = new TSD.DrawingHandler();
        if (!m.GetConnectionStatus() || !dh.GetConnectionStatus()) { o.WriteLine("Not connected"); return 1; }
        if (!m.GetInfo().ModelPath.EndsWith("SSMC_Tekla", StringComparison.OrdinalIgnoreCase)) { o.WriteLine("Wrong model: " + m.GetInfo().ModelPath); return 3; }
        if (dh.IsAnyDrawingOpen()) { o.WriteLine("A drawing is open in Tekla; close it first."); return 2; }
        var before = Ids(dh);
        var part = (TSM.Part)m.SelectModelObject(new Tekla.Structures.Identifier(new Guid("1504a1b5-f346-4d99-bd51-840c6a34298c")));
        var d = new TSD.CastUnitDrawing(part.GetAssembly().Identifier, "standard");
        o.WriteLine("insert=" + d.Insert());
        var mine = Ids(dh).Except(before).ToList();
        if (mine.Count != 1) { o.WriteLine("expected 1 new drawing, found " + mine.Count + ": " + string.Join(", ", mine) + " -> stopping, nothing deleted"); return 4; }
        string id = mine[0];
        try
        {
            dh.SetActiveDrawing(Get(dh, id), false);
            var ad = dh.GetActiveDrawing();
            Act("front view at (200,150)", () => TSD.View.CreateFrontView(ad, new Point(200, 150, 0), new TSD.View.ViewAttributes { Scale = 25 }, out TSD.View _));
            var front = Front(ad);
            Act("section view at (350,150)", () => TSD.View.CreateSectionView(front, new Point(5800, 300, 0), new Point(5800, -300, 0), new Point(350, 150, 0), 100, 100,
                new TSD.View.ViewAttributes(), new TSD.SectionMarkBase.SectionMarkAttributes(), out TSD.View _, out TSD.SectionMark _));
            Act("part mark in front view", () => new TSD.Mark(Each(front.GetModelObjects()).OfType<TSD.Part>().First()).Insert());
            ad.CommitChanges();

            o.WriteLine("=== 1. marks per view");
            Marks(ad);

            o.WriteLine("=== 2. object -> marks, and which of them are really in the same view");
            foreach (var v in Views(ad))
            {
                var inView = Each(v.GetAllObjects()).OfType<TSD.MarkBase>().ToList();
                foreach (var x in Each(v.GetModelObjects()).OfType<TSD.ModelObject>())
                {
                    var rel = Each(x.GetRelatedObjects()).ToList();
                    var relMarks = rel.OfType<TSD.MarkBase>().ToList();
                    int same = relMarks.Count(r => inView.Any(i => i.IsSameDatabaseObject(r)));
                    int back = inView.OfType<TSD.Mark>().Count(mk => Each(mk.GetRelatedObjects()).Any(r => r.IsSameDatabaseObject(x)));
                    o.WriteLine("  " + v.ViewType + " " + x.GetType().Name + ": related=[" + string.Join(",", rel.GroupBy(r => r.GetType().Name).Select(g => g.Key + "x" + g.Count())) +
                                "] MarkBase=" + relMarks.Count + ", same db object in this view=" + same + ", marks in view pointing back=" + back +
                                ", views of related marks=" + string.Join("/", relMarks.Select(r => Safe(() => (r.GetView() as TSD.View)?.ViewType.ToString() ?? "sheet"))));
                }
            }
            var two = Each(front.GetAllObjects()).OfType<TSD.Mark>().ToList(); var again = Each(front.GetAllObjects()).OfType<TSD.Mark>().ToList();
            o.WriteLine("  IsSameDatabaseObject across enumerations (each mark must match exactly 1): " + string.Join(",", two.Select(a => again.Count(b => a.IsSameDatabaseObject(b)))));

            o.WriteLine("=== 3. move marks");
            MoveTest(front, "MoveObjectRelative(300,200)", mk => mk.MoveObjectRelative(new Vector(300, 200, 0)));
            MoveTest(front, "InsertionPoint += (300,200) + Modify", mk => { mk.InsertionPoint = new Point(mk.InsertionPoint.X + 300, mk.InsertionPoint.Y + 200, 0); return mk.Modify(); });
            ad.CommitChanges();

            o.WriteLine("=== 4. dimension distance (front view 1:25, points at y=-250)");
            foreach (var t in new[] { (dir: -1, dist: 100.0), (dir: -1, dist: 10.0), (dir: 1, dist: 100.0) })
            {
                var ds = new TSD.StraightDimensionSetHandler().CreateDimensionSet(front, new TSD.PointList { new Point(0, -250, 0), new Point(11631, -250, 0) }, new Vector(0, t.dir, 0), t.dist,
                    new TSD.StraightDimensionSet.StraightDimensionSetAttributes("standard"));
                if (ds == null) { o.WriteLine("  dir " + t.dir + " dist " + t.dist + " -> null"); continue; }
                double d0 = ds.Distance; string p0 = ds.Attributes.Placing.Placing.ToString();
                ad.CommitChanges(); ds.Select();
                o.WriteLine("  dir " + t.dir + " dist " + t.dist + ": right after=" + d0 + " placing=" + p0 + ", after commit+Select=" + ds.Distance);
                ds.Distance = t.dist; bool mod = ds.Modify(); ad.CommitChanges(); ds.Select();
                o.WriteLine("    set Distance=" + t.dist + " Modify=" + mod + " -> " + ds.Distance + "; segments " + string.Join("; ", Each(ds.GetObjects()).OfType<TSD.StraightDimension>().Select(s => "dist=" + s.Distance + " up=" + s.UpDirection)));
            }

            o.WriteLine("=== 5. view placement and PlaceViews (sheet " + ad.Layout.SheetSize.Width + "x" + ad.Layout.SheetSize.Height + ")");
            Places(ad, "start");
            Act("PlaceViews", () => ad.PlaceViews()); ad.CommitChanges(); Places(ad, "after PlaceViews + commit");
            Act("front Origin=(60,100) + Modify", () => { var f = Front(ad); f.Origin = new Point(60, 100, 0); return f.Modify(); }); ad.CommitChanges(); Places(ad, "after setting Origin");
            Act("all views FixedViewPlacing=false", () => Views(ad).ToList().All(v => { v.Attributes.FixedViewPlacing = false; return v.Modify(); })); ad.CommitChanges();
            Act("PlaceViews again", () => ad.PlaceViews()); ad.CommitChanges(); Places(ad, "after FixedViewPlacing=false + PlaceViews");
            Act("move the front view off the sheet to (900,900)", () => { var f = Front(ad); f.Origin = new Point(900, 900, 0); return f.Modify(); }); ad.CommitChanges();
            Act("PlaceViews from off-sheet", () => ad.PlaceViews()); ad.CommitChanges(); Places(ad, "after off-sheet + PlaceViews");

            o.WriteLine("=== 6. close(save) -> closed");
            o.WriteLine("close=" + dh.CloseActiveDrawing(true));
            var cd = Get(dh, id);
            Places(cd, "closed"); Marks(cd); Dims(cd);
            var cf = Front(cd);
            MoveTest(cf, "CLOSED MoveObjectRelative(-300,0)", mk => mk.MoveObjectRelative(new Vector(-300, 0, 0)));
            Act("CLOSED front Origin=(70,110)", () => { cf.Origin = new Point(70, 110, 0); return cf.Modify(); });
            cd.CommitChanges();
            Places(cd, "closed after edits");

            o.WriteLine("=== 7. reopened");
            dh.SetActiveDrawing(Get(dh, id), false); ad = dh.GetActiveDrawing();
            Places(ad, "reopened"); Marks(ad); Dims(ad);
        }
        catch (Exception ex) { o.WriteLine("ERROR " + ex); }
        finally
        {
            try { if (dh.IsAnyDrawingOpen()) dh.CloseActiveDrawing(false); } catch (Exception ex) { o.WriteLine("close failed: " + ex.Message); }
            var t = Get(dh, id);
            o.WriteLine("delete " + id + "=" + (t != null && t.Delete()));
            var after = Ids(dh);
            o.WriteLine("drawing list same as before the spike=" + (after.SetEquals(before)) + " (" + after.Count + " drawings)");
        }
        return 0;
    }

    private static void MoveTest(TSD.View v, string label, Func<TSD.Mark, bool> move)
    {
        var mk = Each(v.GetAllObjects()).OfType<TSD.Mark>().FirstOrDefault(x => Each(x.GetRelatedObjects()).Any(r => r is TSD.Part));
        if (mk == null) { o.WriteLine("  " + label + ": no part mark"); return; }
        string b0 = Pos(mk); string r;
        try { r = move(mk).ToString(); } catch (Exception ex) { r = "threw " + ex.GetBaseException().Message; }
        Safe(() => mk.GetDrawing().CommitChanges().ToString());
        var again = Each(v.GetAllObjects()).OfType<TSD.Mark>().FirstOrDefault(x => x.IsSameDatabaseObject(mk));
        o.WriteLine("  " + label + ": returned " + r + "\n    before " + b0 + "\n    after  " + (again == null ? "NOT FOUND" : Pos(again)));
    }

    private static string Pos(TSD.Mark mk)
    {
        string placing = Safe(() => { var p = mk.Placing; return p is TSD.LeaderLinePlacing l ? "LeaderLine start " + l.StartPoint : p?.GetType().Name ?? "null"; });
        string box = Safe(() => { var b = mk.GetAxisAlignedBoundingBox(); return "box centre " + b.GetCenterPoint() + " size " + Math.Round(b.Width, 1) + "x" + Math.Round(b.Height, 1); });
        return "insertion " + mk.InsertionPoint + " | " + placing + " | " + box;
    }

    private static void Marks(TSD.Drawing d)
    {
        foreach (var v in Views(d))
            foreach (var mk in Each(v.GetAllObjects()).OfType<TSD.Mark>())
                o.WriteLine("  " + v.ViewType + " mark -> " + string.Join(",", Each(mk.GetRelatedObjects()).OfType<TSD.ModelObject>().Select(x => x.GetType().Name + ":" + x.ModelIdentifier.ID)) + " | " + Pos(mk));
    }

    private static void Dims(TSD.Drawing d)
    {
        foreach (var v in Views(d)) foreach (var ds in Each(v.GetAllObjects()).OfType<TSD.StraightDimensionSet>()) o.WriteLine("  " + v.ViewType + " dimension distance=" + ds.Distance);
    }

    private static void Places(TSD.Drawing d, string label)
    {
        foreach (var v in Views(d))
            o.WriteLine("  [" + label + "] " + v.ViewType + " 1:" + v.Attributes.Scale + " origin " + v.Origin + " frame " + v.FrameOrigin + " size " + Math.Round(v.Width, 1) + "x" + Math.Round(v.Height, 1) + " fixed=" + v.Attributes.FixedViewPlacing);
    }

    private static HashSet<string> Ids(TSD.DrawingHandler dh)
    {
        var s = new HashSet<string>(); var e = dh.GetDrawings();
        while (e.MoveNext()) s.Add(Key(e.Current));
        return s;
    }

    private static TSD.Drawing Get(TSD.DrawingHandler dh, string id)
    {
        var e = dh.GetDrawings();
        while (e.MoveNext()) if (Key(e.Current) == id) return e.Current;
        return null;
    }

    private static string Key(TSD.Drawing d) => d.GetType().Name + "|" + d.Mark + "|" + d.CreationDate.ToString("yyyyMMddHHmmss");
    private static List<TSD.View> Views(TSD.Drawing d) => Each(d.GetSheet().GetAllViews()).OfType<TSD.View>().ToList();
    private static TSD.View Front(TSD.Drawing d) => Views(d).First(v => v.ViewType == TSD.View.ViewTypes.FrontView);

    private static string Safe(Func<string> f) { try { return f(); } catch (Exception ex) { return "threw " + ex.GetBaseException().Message; } }
    private static void Act(string label, Func<bool> f) { o.WriteLine("  " + label + ": " + Safe(() => f().ToString())); }
    private static IEnumerable<TSD.DrawingObject> Each(TSD.DrawingObjectEnumerator e) { while (e.MoveNext()) if (e.Current != null) yield return e.Current; }
}
