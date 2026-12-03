// Spike S17 (Phase 17): does the Open API apply a view's filter and object level settings (classifier) when a view
// gets a .vi file? Measured by the rebar drawing objects in the view (count = filter) and their line colour index
// (Rebar-Red 160 / Rebar-Blue 162 = classifier). Also T5: drawing up-to-date status.
//   read                     read-only: model, template files, drawings + status, rebar count by REBAR_SEQ_NO
//   a <partGuid> [keep]      WRITES: cast unit drawing "standard", front view with step_3, then LoadAttributes step_1
//                            + Modify, close(save)/reopen, then per-object Rebar-Red; deletes the drawing unless keep
//   b <partGuid> <cud> [keep] WRITES: cast unit drawing with the given .cud (e.g. one that uses step_6); deletes unless keep
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Tekla.Structures.Geometry3d;
using TSD = Tekla.Structures.Drawing;
using TSM = Tekla.Structures.Model;

internal static class Probe24
{
    private static TextWriter o;

    public static int Run(TextWriter w, string[] a)
    {
        o = w;
        var m = new TSM.Model(); var dh = new TSD.DrawingHandler();
        if (!m.GetConnectionStatus() || !dh.GetConnectionStatus()) { o.WriteLine("Not connected"); return 1; }
        var info = m.GetInfo();
        o.WriteLine("model " + info.ModelName + " | " + info.ModelPath);
        if (info.ModelPath.IndexOf("SSMC_Tekla", StringComparison.OrdinalIgnoreCase) >= 0 && a[0] != "read") { o.WriteLine("refused: SSMC_Tekla is read-only"); return 2; }
        if (a[0] == "read") return Read(m, dh, info.ModelPath);
        if (dh.IsAnyDrawingOpen()) { o.WriteLine("A drawing is open in Tekla; close it first."); return 2; }
        var part = m.SelectModelObject(new Tekla.Structures.Identifier(new Guid(a[1]))) as TSM.Part;
        if (part == null) { o.WriteLine("part not found"); return 3; }
        bool keep = a.Contains("keep");
        string cud = a[0] == "b" ? a[2] : "standard";
        var d = new TSD.CastUnitDrawing(part.GetAssembly().Identifier, cud);
        o.WriteLine("insert drawing (" + cud + ")=" + d.Insert() + " mark=" + d.Mark);
        var created = d.CreationDate;
        try
        {
            if (a[0] == "b") { Measure(ByCreated(dh, created), "b: as created (closed)"); return 0; }

            o.WriteLine("open=" + dh.SetActiveDrawing(d, false));
            var ad = dh.GetActiveDrawing();
            Measure(ad, "a0: as created");
            TSD.View front = null;
            string s1 = a.Length > 2 && a[2] != "keep" ? a[2] : "step_2", s2 = a.Length > 3 && a[3] != "keep" ? a[3] : "step_1";
            Try("A1: CreateFrontView with ViewAttributes(" + s1 + ")", () => TSD.View.CreateFrontView(ad, new Point(200, 150, 0), new TSD.View.ViewAttributes(s1), out front));
            ad.CommitChanges();
            Measure(ad, "A1: new front view " + s1);
            if (front != null)
            {
                Try("A2: LoadAttributes(" + s2 + ") + Modify", () => front.Attributes.LoadAttributes(s2) && front.Modify());
                ad.CommitChanges();
                Measure(ad, "A2: front view after " + s2);
            }
            o.WriteLine("close(save)=" + dh.CloseActiveDrawing(true));
            var d2 = ByCreated(dh, created);
            Measure(d2, "A3: closed after save");
            o.WriteLine("reopen=" + dh.SetActiveDrawing(d2, false));
            ad = dh.GetActiveDrawing();
            Measure(ad, "A3: reopened");
            // D (fallback for colour only): per-object reinforcement attributes
            var rb = Views(ad).SelectMany(v => Each(v.GetModelObjects()).OfType<TSD.ReinforcementBase>()).ToList();
            int ok = 0, fail = 0;
            foreach (var r in rb) { try { if (r.Attributes.LoadAttributes("Rebar-Red") && r.Modify()) ok++; else fail++; } catch { fail++; } }
            o.WriteLine("  D: per-object LoadAttributes(\"Rebar-Red\") + Modify ok=" + ok + " fail=" + fail);
            ad.CommitChanges();
            Measure(ad, "D: after per-object Rebar-Red");
            dh.CloseActiveDrawing(true);
            Measure(ByCreated(dh, created), "D: closed after save");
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

    private static int Read(TSM.Model m, TSD.DrawingHandler dh, string modelPath)
    {
        string attr = Path.Combine(modelPath, "attributes");
        var want = new[] { "step_1.vi", "step_3.vi", "step_3.vi.copt", "step_3.vi.filter", "step_3.vf", "Step-3.vclassif", "Rebar-Red.vr", "Rebar-Blue.vr", "standard.cud", "REBAR_sequence.lay" };
        o.WriteLine("template files: " + string.Join(", ", want.Select(f => f + "=" + File.Exists(Path.Combine(attr, f)))));
        var e = dh.GetDrawings();
        while (e.MoveNext())
        {
            var d = e.Current;
            o.WriteLine("drawing " + d.GetType().Name + " mark=" + d.Mark + " name=" + d.Name + " status=" + d.UpToDateStatus + " created=" + d.CreationDate.ToString("yyyyMMddHHmmss"));
        }
        var seq = new Dictionary<string, int>();
        var re = m.GetModelObjectSelector().GetAllObjectsWithType(new[] { typeof(TSM.Reinforcement), typeof(TSM.RebarSet) });
        while (re.MoveNext())
        {
            int n = int.MinValue; re.Current.GetUserProperty("REBAR_SEQ_NO", ref n);
            string k = re.Current.GetType().Name + " seq=" + (n == int.MinValue ? "none" : n.ToString());
            seq[k] = seq.TryGetValue(k, out var c) ? c + 1 : 1;
        }
        foreach (var kv in seq.OrderBy(x => x.Key)) o.WriteLine("  " + kv.Key + ": " + kv.Value);
        var pe = m.GetModelObjectSelector().GetAllObjectsWithType(TSM.ModelObject.ModelObjectEnum.BEAM);
        while (pe.MoveNext())
            if (pe.Current is TSM.Part p && p.GetReinforcements().GetSize() > 0)
                o.WriteLine("  part " + p.Identifier.GUID + " " + p.Name + " " + p.Profile.ProfileString + " rebar objects=" + p.GetReinforcements().GetSize());
        return 0;
    }

    private static void Measure(TSD.Drawing d, string label)
    {
        if (d == null) { o.WriteLine("  [" + label + "] drawing not found"); return; }
        o.WriteLine("  [" + label + "] status=" + d.UpToDateStatus);
        foreach (var v in Views(d))
        {
            var rb = Each(v.GetModelObjects()).OfType<TSD.ReinforcementBase>().ToList();
            string colours = string.Join(" ", rb.GroupBy(r => { try { var c = r.Attributes.VisibleLines.TrueColor; return c.DrawingColorEnum + "/" + c.RGBColor.Name + "/" + r.Attributes.VisibleLines.Color; } catch (Exception ex) { return "err:" + ex.GetBaseException().Message; } })
                .Select(g => "c" + g.Key + "x" + g.Count()));
            o.WriteLine("    view " + v.ViewType + " name=" + v.Name + " 1:" + v.Attributes.Scale + " rebar objects=" + rb.Count + " (" + string.Join(", ", rb.GroupBy(r => r.GetType().Name).Select(g => g.Key + "=" + g.Count())) + ") colours: " + colours
                + " parts=" + Each(v.GetModelObjects()).OfType<TSD.Part>().Count());
        }
    }

    private static IEnumerable<TSD.View> Views(TSD.Drawing d) => Each(d.GetSheet().GetAllViews()).OfType<TSD.View>();

    private static TSD.Drawing ByCreated(TSD.DrawingHandler dh, DateTime created)
    {
        var e = dh.GetDrawings();
        while (e.MoveNext()) if (e.Current is TSD.CastUnitDrawing && Math.Abs((e.Current.CreationDate - created).TotalSeconds) < 1) return e.Current;
        return null;
    }

    private static void Try(string label, Func<bool> f)
    {
        try { o.WriteLine("  " + label + ": " + f()); }
        catch (Exception ex) { o.WriteLine("  " + label + ": threw " + ex.GetType().Name + ": " + ex.GetBaseException().Message); }
    }

    private static IEnumerable<TSD.DrawingObject> Each(TSD.DrawingObjectEnumerator e) { while (e.MoveNext()) yield return e.Current; }
}
