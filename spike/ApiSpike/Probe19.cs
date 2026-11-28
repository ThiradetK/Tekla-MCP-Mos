// Spike S13b (Phase 13 follow-up): plugin XML attribute names via GetAttribute, Component with input points,
// Seam insert, and finding the components attached to a part. WRITES: MCP_S13B objects at x >= 140 m, deleted at the end.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Tekla.Structures.Catalogs;
using Tekla.Structures.Geometry3d;
using Tekla.Structures.Model;
using TSM = Tekla.Structures.Model;

internal static class Probe19
{
    private static TextWriter o;
    private static readonly List<TSM.ModelObject> Made = new List<TSM.ModelObject>();

    public static int Run(TextWriter w)
    {
        o = w;
        var m = new TSM.Model();
        if (!m.GetConnectionStatus()) { o.WriteLine("Not connected"); return 1; }

        o.WriteLine("=== 1. plugin attributes (existing MeshBars, read only)");
        var mb = Each(m.GetModelObjectSelector().GetAllObjectsWithType(ModelObject.ModelObjectEnum.COMPONENT)).OfType<TSM.Component>().FirstOrDefault(c => c.Name == "MeshBars");
        var xml = XDocument.Load(@"C:\Program Files\Tekla Structures\2026.0\bin\Env\Common\System\standard.MeshBars.MeshBarsForm.xml");
        if (mb != null)
        {
            int found = 0, total = 0;
            foreach (var e in xml.Root.Elements())
            {
                total++;
                string s = null; double d = 0; int i = 0;
                bool fs = mb.GetAttribute(e.Name.LocalName, ref s), fd = mb.GetAttribute(e.Name.LocalName, ref d), fi = mb.GetAttribute(e.Name.LocalName, ref i);
                if (fs || fd || fi) found++;
                if (total <= 8) o.WriteLine("  " + e.Name.LocalName + " xml=" + (e.HasElements ? e.Elements().First().Name.LocalName + ":" + e.Elements().First().Value : e.Value) + " str=" + (fs ? s : "-") + " dbl=" + (fd ? d.ToString() : "-") + " int=" + (fi ? i.ToString() : "-"));
            }
            o.WriteLine("  found " + found + " of " + total + " XML names; inputs: " + Describe(mb.GetComponentInput()));
        }

        try
        {
            o.WriteLine("=== 2. Component with input points (S98, S45)");
            var items = new List<ComponentItem>(); var en = new CatalogHandler().GetComponentItems();
            while (en.MoveNext()) items.Add((ComponentItem)en.Current);
            foreach (var num in new[] { 1000098, 1000045 })
            {
                var it = items.FirstOrDefault(x => x.Number == num);
                var ci = new ComponentInput(); ci.AddTwoInputPositions(new Point(140000, 0, 0), new Point(146000, 0, 0));
                var c = new TSM.Component(ci) { Name = it?.Name ?? "", Number = num };
                o.WriteLine("  " + it?.UIName + " name='" + it?.Name + "' load=" + c.LoadAttributesFromFile("standard"));
                bool ins = false; try { ins = c.Insert(); } catch (Exception ex) { o.WriteLine("  insert threw " + ex.Message); }
                if (ins) Made.Add(c);
                m.CommitChanges();
                o.WriteLine("  insert=" + ins + (ins ? " children=" + Describe(c.GetChildren()) + " input=" + Describe(c.GetComponentInput()) : ""));
            }

            o.WriteLine("=== 3. seams");
            var p1 = Plate("MCP_S13B_P1", 150000, 0); var p2 = Plate("MCP_S13B_P2", 151000, 0);
            m.CommitChanges();
            foreach (var it in items.Where(x => x.UIName.IndexOf("seam", StringComparison.OrdinalIgnoreCase) >= 0 || x.Name.IndexOf("Seam", StringComparison.Ordinal) >= 0))
            {
                var s = new Seam { Name = it.Name, Number = it.Number };
                s.LoadAttributesFromFile("standard");
                s.SetPrimaryObject(p1); s.SetSecondaryObject(p2); s.SetInputPositions(new Point(151000, 0, 0), new Point(151000, 1000, 0));
                bool ins = false; string err = "";
                try { ins = s.Insert(); } catch (Exception ex) { err = " threw " + ex.Message; }
                if (ins) Made.Add(s);
                m.CommitChanges();
                o.WriteLine("  " + it.UIName + " (" + it.Type + ", " + it.Number + "): insert=" + ins + err + (ins ? " status=" + s.Status + " children=" + Describe(s.GetChildren()) : ""));
            }

            o.WriteLine("=== 4. components attached to a part");
            var col = new Beam(new Point(160000, 0, 0), new Point(160000, 0, 4000)) { Name = "MCP_S13B_COL", Class = "2" }; col.Profile.ProfileString = "WF400X200X8X13"; col.Material.MaterialString = "SS400"; Track(col);
            var beam = new Beam(new Point(160000, 0, 3500), new Point(165000, 0, 3500)) { Name = "MCP_S13B_BEAM", Class = "3" }; beam.Profile.ProfileString = "WF400X200X8X13"; beam.Material.MaterialString = "SS400"; Track(beam);
            m.CommitChanges();
            var cn = new Connection { Name = "End plate", Number = 144 }; cn.LoadAttributesFromFile("standard"); cn.SetPrimaryObject(col); cn.SetSecondaryObject(beam); if (cn.Insert()) Made.Add(cn);
            var dt = new Detail { Name = "Base plate", Number = 1004 }; dt.LoadAttributesFromFile("standard"); dt.SetPrimaryObject(col); dt.SetReferencePoint(new Point(160000, 0, 0)); if (dt.Insert()) Made.Add(dt);
            m.CommitChanges();
            var box = beam.GetSolid();
            var near = Each(m.GetModelObjectSelector().GetObjectsByBoundingBox(box.MinimumPoint, box.MaximumPoint)).OfType<BaseComponent>().ToList();
            o.WriteLine("  bbox of beam -> components: " + string.Join(", ", near.Select(c => c.GetType().Name + " " + c.Number)));
            var cbox = col.GetSolid();
            var nearCol = Each(m.GetModelObjectSelector().GetObjectsByBoundingBox(cbox.MinimumPoint, cbox.MaximumPoint)).OfType<BaseComponent>().ToList();
            o.WriteLine("  bbox of column -> components: " + string.Join(", ", nearCol.Select(c => c.GetType().Name + " " + c.Number)));
            var all = Each(m.GetModelObjectSelector().GetAllObjectsWithType(ModelObject.ModelObjectEnum.CONNECTION)).Count();
            var allD = Each(m.GetModelObjectSelector().GetAllObjectsWithType(ModelObject.ModelObjectEnum.DETAIL)).Count();
            o.WriteLine("  all connections in model=" + all + " details=" + allD);
            var fc = Each(beam.GetChildren()).Count();
            o.WriteLine("  beam.GetChildren()=" + fc + " beam.GetFatherComponent()=" + (beam.GetFatherComponent()?.Number.ToString() ?? "null"));
            o.WriteLine("  delete beam -> connection after: ");
            string cg = cn.Identifier.GUID.ToString(); beam.Delete(); Made.Remove(beam); m.CommitChanges();
            var after = m.SelectModelObject(new Tekla.Structures.Identifier(new Guid(cg))) as Connection;
            o.WriteLine("    connection " + (after == null ? "deleted with the beam" : "still exists, status=" + after.Status + " children=" + Describe(after.GetChildren())));
            if (after == null) Made.Remove(cn);
        }
        catch (Exception ex) { o.WriteLine("ERROR " + ex); }
        finally
        {
            for (int i = Made.Count - 1; i >= 0; i--) { try { Made[i].Delete(); } catch { } }
            m.CommitChanges();
            var left = m.GetModelObjectSelector().GetObjectsByBoundingBox(new Point(139000, -2000, -1000), new Point(167000, 3000, 6000));
            int n = 0; var types = new List<string>();
            while (left.MoveNext()) if (left.Current is Part || left.Current is BoltGroup || left.Current is BaseWeld || left.Current is BaseComponent) { n++; types.Add(left.Current.GetType().Name); }
            o.WriteLine("cleanup: objects left in test area=" + n + " " + string.Join(",", types));
        }
        return 0;
    }

    private static ContourPlate Plate(string name, double x, double y)
    {
        var p = new ContourPlate { Name = name, Class = "4" };
        foreach (var pt in new[] { new Point(x, y, 0), new Point(x + 1000, y, 0), new Point(x + 1000, y + 1000, 0), new Point(x, y + 1000, 0) }) p.AddContourPoint(new ContourPoint(pt, null));
        p.Profile.ProfileString = "PL20"; p.Material.MaterialString = "SS400"; Track(p); return p;
    }

    private static void Track(TSM.Part p) { if (p.Insert()) Made.Add(p); else o.WriteLine("  insert failed: " + p.Name); }

    private static IEnumerable<ModelObject> Each(ModelObjectEnumerator e) { while (e.MoveNext()) yield return e.Current; }

    private static string Describe(ModelObjectEnumerator e)
    {
        var t = new List<string>(); while (e.MoveNext()) t.Add(e.Current.GetType().Name);
        return t.Count + " [" + string.Join(", ", t.GroupBy(x => x).Select(g => g.Key + "x" + g.Count())) + "]";
    }

    private static string Describe(ComponentInput ci)
    {
        if (ci == null) return "null";
        var t = new List<string>(); foreach (var x in ci) t.Add(x.GetType().Name);
        return t.Count + " [" + string.Join(", ", t) + "]";
    }
}
