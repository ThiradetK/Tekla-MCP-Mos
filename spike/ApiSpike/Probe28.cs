// Spike S22 (2026-12-05, report D-01): why new Mark(rebar).Attributes.LoadAttributes("MOS") returns false while MOS.rm is in the model,
// and whether real MOS reinforcement marks can be made through the API.
//   run <partGuid> [keep]   WRITES (model copy only): cast unit drawing "standard" of the part's cast unit with a front view 1:25, and a test
//                           file <model>\attributes\MCP_S22.note (a byte copy of MOS.rm), deleted again at the end. Then:
//     A  new Mark(rebar).Attributes.LoadAttributes(name) for standard / TickTag (only a .note file) / MOS / MOS-None / MCP_S22 / an unknown
//        name, before and after the .note copy exists
//     B  new Mark.MarkAttributes(rebar, name) for the same names: throws or content count
//     C  every mark of the front view: type, IsAssociativeNote, content count, text, related rebar
//     D  Tekla's own rebar marks (IsAssociativeNote false): Select, Attributes.LoadAttributes("MOS"), Modify, read back
//     E  an API mark per loadable name (standard, MCP_S22): IsAssociativeNote, content, text after insert + commit
//     F  the marks again after close(save) + reopen
//   The drawing is deleted unless keep.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Tekla.Structures.Geometry3d;
using TSD = Tekla.Structures.Drawing;
using TSM = Tekla.Structures.Model;

internal static class Probe28
{
    private static TextWriter o;

    public static int Run(TextWriter w, string[] a)
    {
        if (a.Length > 0 && a[0] == "view") return View(w, a);
        o = w; var m = new TSM.Model(); var dh = new TSD.DrawingHandler();
        if (!m.GetConnectionStatus() || !dh.GetConnectionStatus()) { o.WriteLine("Not connected"); return 1; }
        var info = m.GetInfo();
        o.WriteLine("model " + info.ModelPath);
        if (info.ModelPath.IndexOf("SSMC_Tekla", StringComparison.OrdinalIgnoreCase) >= 0) { o.WriteLine("refused: SSMC_Tekla is read-only"); return 2; }
        if (dh.IsAnyDrawingOpen()) { o.WriteLine("A drawing is open in Tekla; close it first."); return 2; }
        var part = m.SelectModelObject(new Tekla.Structures.Identifier(new Guid(a[1]))) as TSM.Part;
        if (part == null) { o.WriteLine("part not found"); return 3; }
        string attr = Path.Combine(info.ModelPath, "attributes"), note = Path.Combine(attr, "MCP_S22.note");
        if (File.Exists(note)) { o.WriteLine("MCP_S22.note exists already: stopped"); return 2; }
        if (!File.Exists(Path.Combine(attr, "MOS.rm"))) { o.WriteLine("MOS.rm not in the model attributes: stopped"); return 2; }
        bool keep = a.Contains("keep"), copied = false;
        var d = new TSD.CastUnitDrawing(part.GetAssembly().Identifier, "standard");
        bool ins = d.Insert();
        o.WriteLine("insert drawing=" + ins + " mark=" + d.Mark);
        if (!ins) return 4;
        var created = d.CreationDate;
        string[] names = { "standard", "TickTag", "MOS", "MOS-None", "MCP_S22", "MCP_no_such_xyz" };
        try
        {
            Ok("open", dh.SetActiveDrawing(d, false));
            var ad = dh.GetActiveDrawing();
            Ok("front", TSD.View.CreateFrontView(ad, new Point(120, 150, 0), new TSD.View.ViewAttributes(), out TSD.View front));
            front.Attributes.Scale = 25; Ok("front scale", front.Modify());
            Ok("commit", ad.CommitChanges()); front.Select();
            var rebar = Each(front.GetAllObjects()).OfType<TSD.ReinforcementBase>().Cast<TSD.ModelObject>().ToList();
            o.WriteLine("front view: " + rebar.Count + " rebar object(s)");
            Marks(front, "C front view as Tekla made it");
            if (rebar.Count == 0) return 5;
            var r0 = rebar[0];

            Load("A before the .note copy", r0, names);
            File.Copy(Path.Combine(attr, "MOS.rm"), note); copied = true;
            Load("A after the .note copy", r0, names);

            foreach (var n in names)
            {
                try { var ma = new TSD.Mark.MarkAttributes(r0, n); o.WriteLine("  B ctor " + n + ": content=" + ma.Content.Count + " text='" + Text(ma) + "'"); }
                catch (Exception ex) { o.WriteLine("  B ctor " + n + ": threw " + ex.GetType().Name + " " + ex.GetBaseException().Message); }
            }

            foreach (var mk in Each(front.GetAllObjects()).OfType<TSD.Mark>().Where(x => !x.IsAssociativeNote).Take(3).ToList())
            {
                mk.Select();
                o.WriteLine("  D mark at " + P(mk.InsertionPoint) + " before: content=" + mk.Attributes.Content.Count + " text='" + Text(mk.Attributes) + "'");
                bool l = false; string err = "";
                try { l = mk.Attributes.LoadAttributes("MOS"); } catch (Exception ex) { err = " threw " + ex.GetBaseException().Message; }
                o.WriteLine("    load MOS=" + l + err + " content=" + mk.Attributes.Content.Count + " text='" + Text(mk.Attributes) + "'");
                if (l) Ok("    modify", mk.Modify());
            }
            Ok("commit D", ad.CommitChanges());
            Marks(front, "D after loading MOS into Tekla's marks");

            int k = 0;
            foreach (var n in new[] { "standard", "MCP_S22" })
            {
                var mk = new TSD.Mark(r0);
                bool l = mk.Attributes.LoadAttributes(n);
                if (!l) { o.WriteLine("  E " + n + ": not loadable, no mark"); continue; }
                mk.Placing = new TSD.LeaderLinePlacing(new Point(0, 0, 0)); mk.InsertionPoint = new Point(1500, -1000 - 1000 * k++, 0);
                bool ok = false; string err = "";
                try { ok = mk.Insert(); } catch (Exception ex) { err = " threw " + ex.GetBaseException().Message; }
                o.WriteLine("  E insert with " + n + "=" + ok + err);
            }
            Ok("commit E", ad.CommitChanges());
            Marks(front, "E after the API marks");
            Ok("close(save)", dh.CloseActiveDrawing(true));

            var dc = ByCreated(dh, created);
            Ok("reopen", dh.SetActiveDrawing(dc, false));
            ad = dh.GetActiveDrawing();
            foreach (var v in Each(ad.GetSheet().GetAllViews()).OfType<TSD.View>().Where(x => x.ViewType == TSD.View.ViewTypes.FrontView)) Marks(v, "F after close(save) + reopen");
            Ok("close", dh.CloseActiveDrawing(false));
        }
        catch (Exception ex) { o.WriteLine("ERROR " + ex); }
        finally
        {
            if (dh.IsAnyDrawingOpen()) dh.CloseActiveDrawing(false);
            if (copied) { try { File.Delete(note); o.WriteLine("deleted MCP_S22.note=" + !File.Exists(note)); } catch (Exception ex) { o.WriteLine("could not delete MCP_S22.note: " + ex.Message); } }
            var d3 = ByCreated(dh, created);
            if (keep) o.WriteLine("kept drawing mark=" + d3?.Mark + " created=" + created.ToString("yyyyMMddHHmmss"));
            else o.WriteLine("delete drawing=" + (d3 != null && d3.Delete()) + " still listed=" + (ByCreated(dh, created) != null));
        }
        return 0;
    }

    /// <summary>
    /// view <partGuid> [keep]: G1 MCP_S22.vi = the model's standard.vi with its vrm.* lines (view rebar mark settings) from step_2.vi (MOS);
    /// G2 MCP_S22p.vi = the same with every *_en flag 0 except vrm.*_en (only the rebar mark settings enabled). Each is loaded into a
    /// new front view at 1:25 (LoadAttributes + Modify); Tekla's own marks are read before, after, and after close(save) + reopen.
    /// Both files are deleted at the end.
    /// </summary>
    private static int View(TextWriter w, string[] a)
    {
        o = w; var m = new TSM.Model(); var dh = new TSD.DrawingHandler();
        if (!m.GetConnectionStatus() || !dh.GetConnectionStatus()) { o.WriteLine("Not connected"); return 1; }
        var info = m.GetInfo();
        o.WriteLine("model " + info.ModelPath);
        if (info.ModelPath.IndexOf("SSMC_Tekla", StringComparison.OrdinalIgnoreCase) >= 0) { o.WriteLine("refused: SSMC_Tekla is read-only"); return 2; }
        if (dh.IsAnyDrawingOpen()) { o.WriteLine("A drawing is open in Tekla; close it first."); return 2; }
        var part = m.SelectModelObject(new Tekla.Structures.Identifier(new Guid(a[1]))) as TSM.Part;
        if (part == null) { o.WriteLine("part not found"); return 3; }
        string attr = Path.Combine(info.ModelPath, "attributes"), f1 = Path.Combine(attr, "MCP_S22.vi"), f2 = Path.Combine(attr, "MCP_S22p.vi");
        if (File.Exists(f1) || File.Exists(f2)) { o.WriteLine("MCP_S22*.vi exists already: stopped"); return 2; }
        var std = File.ReadAllLines(Path.Combine(attr, "standard.vi"), System.Text.Encoding.GetEncoding(28591));
        var step = File.ReadAllLines(Path.Combine(attr, "step_2.vi"), System.Text.Encoding.GetEncoding(28591)).Where(x => x.StartsWith("vrm.")).ToDictionary(x => x.Split(' ')[0], x => x);
        int replaced = 0;
        var g1 = std.Select(x => { var k = x.Split(' ')[0]; if (x.StartsWith("vrm.") && step.TryGetValue(k, out var y)) { if (y != x) replaced++; return y; } return x; }).ToList();
        bool all = a.Contains("all");
        if (all) g1 = g1.Select(x => x.StartsWith("vrm.in_all_views ") ? "vrm.in_all_views 1" : x).ToList();
        var g2 = g1.Select(x => { var k = x.Split(' ')[0]; return k.EndsWith("_en") && !k.StartsWith("vrm.") ? k + " 0" : x; }).ToList();
        o.WriteLine("standard.vi " + std.Length + " lines, vrm lines changed " + replaced + ", _en flags set to 0 in G2: " + g2.Zip(g1, (x, y) => x != y).Count(z => z));
        bool keep = a.Contains("keep");
        var d = new TSD.CastUnitDrawing(part.GetAssembly().Identifier, "standard");
        bool ins = d.Insert();
        o.WriteLine("insert drawing=" + ins + " mark=" + d.Mark);
        if (!ins) return 4;
        var created = d.CreationDate;
        try
        {
            File.WriteAllLines(f1, g1, System.Text.Encoding.GetEncoding(28591)); File.WriteAllLines(f2, g2, System.Text.Encoding.GetEncoding(28591));
            Ok("open", dh.SetActiveDrawing(d, false));
            var ad = dh.GetActiveDrawing();
            // all: vrm.in_all_views 1 and the same file in both views (G3)
            var views = new List<(string file, Point at)> { ("MCP_S22", new Point(120, 150, 0)), (all ? "MCP_S22" : "MCP_S22p", new Point(300, 150, 0)) };
            foreach (var (file, at) in views)
            {
                Ok("front for " + file, TSD.View.CreateFrontView(ad, at, new TSD.View.ViewAttributes(), out TSD.View v));
                v.Attributes.Scale = 25; Ok("  scale 25", v.Modify()); Ok("  commit", ad.CommitChanges()); v.Select();
                Marks(v, "G " + file + " before: 1:" + v.Attributes.Scale);
                Ok("  load " + file, v.Attributes.LoadAttributes(file)); Ok("  modify", v.Modify()); Ok("  commit", ad.CommitChanges()); v.Select();
                Marks(v, "G " + file + " after: 1:" + v.Attributes.Scale + " origin " + P(v.Origin));
            }
            Ok("close(save)", dh.CloseActiveDrawing(true));
            Ok("reopen", dh.SetActiveDrawing(ByCreated(dh, created), false));
            ad = dh.GetActiveDrawing();
            foreach (var v in Each(ad.GetSheet().GetAllViews()).OfType<TSD.View>().Where(x => x.ViewType == TSD.View.ViewTypes.FrontView)) Marks(v, "G after close(save) + reopen: front at " + P(v.Origin) + " 1:" + v.Attributes.Scale);
            Ok("close", dh.CloseActiveDrawing(false));
        }
        catch (Exception ex) { o.WriteLine("ERROR " + ex); }
        finally
        {
            if (dh.IsAnyDrawingOpen()) dh.CloseActiveDrawing(false);
            foreach (var f in new[] { f1, f2 }) { try { File.Delete(f); } catch (Exception ex) { o.WriteLine("could not delete " + f + ": " + ex.Message); } }
            o.WriteLine("test .vi files left: " + new[] { f1, f2 }.Count(File.Exists));
            var d3 = ByCreated(dh, created);
            if (keep) o.WriteLine("kept drawing mark=" + d3?.Mark + " created=" + created.ToString("yyyyMMddHHmmss"));
            else o.WriteLine("delete drawing=" + (d3 != null && d3.Delete()) + " still listed=" + (ByCreated(dh, created) != null));
        }
        return 0;
    }

    private static void Load(string label, TSD.ModelObject r, string[] names)
    {
        foreach (var n in names)
        {
            var mk = new TSD.Mark(r);
            string res;
            try { bool l = mk.Attributes.LoadAttributes(n); res = l + " content=" + mk.Attributes.Content.Count + " text='" + Text(mk.Attributes) + "'"; }
            catch (Exception ex) { res = "threw " + ex.GetBaseException().Message; }
            o.WriteLine("  " + label + ": LoadAttributes(" + n + ")=" + res);
        }
    }

    private static void Marks(TSD.View v, string label)
    {
        v.Select();
        var objs = Each(v.GetAllObjects()).ToList();
        o.WriteLine("[" + label + "] " + objs.OfType<TSD.MarkBase>().Count() + " mark(s); types " + string.Join(", ", objs.GroupBy(x => x.GetType().Name).Select(g => g.Key + " " + g.Count())));
        foreach (var mk in objs.OfType<TSD.MarkBase>())
        {
            try { mk.Select(); } catch { }
            string content = "?", text = "";
            if (mk is TSD.Mark mm) { try { content = mm.Attributes.Content.Count.ToString(); text = Text(mm.Attributes); } catch (Exception ex) { content = "threw " + ex.GetBaseException().Message; } }
            int rel = Each(mk.GetRelatedObjects()).OfType<TSD.ReinforcementBase>().Count();
            o.WriteLine("    " + mk.GetType().Name + " note=" + mk.IsAssociativeNote + " at " + P(mk.InsertionPoint) + " content=" + content + " text='" + text + "' related rebar=" + rel);
        }
    }

    private static string Text(TSD.Mark.MarkAttributes ma)
    {
        var parts = new List<string>();
        foreach (var e in ma.Content)
            if (e is TSD.PropertyElement pe) parts.Add(string.IsNullOrEmpty(pe.Value) ? "{" + pe.Name + "}" : pe.Value);
            else if (e is TSD.TextElement te) parts.Add(te.Value);
            else parts.Add("<" + e.GetType().Name + ">");
        return string.Join(" ", parts);
    }

    private static void Ok(string label, bool r) => o.WriteLine("  " + label + "=" + r);
    private static string P(Point p) => p == null ? "null" : "(" + Math.Round(p.X, 1) + "," + Math.Round(p.Y, 1) + ")";

    private static TSD.Drawing ByCreated(TSD.DrawingHandler dh, DateTime created)
    {
        var e = dh.GetDrawings();
        while (e.MoveNext()) if (e.Current is TSD.CastUnitDrawing && Math.Abs((e.Current.CreationDate - created).TotalSeconds) < 1) return e.Current;
        return null;
    }

    private static IEnumerable<TSD.DrawingObject> Each(TSD.DrawingObjectEnumerator e) { while (e.MoveNext()) if (e.Current != null) yield return e.Current; }
}
