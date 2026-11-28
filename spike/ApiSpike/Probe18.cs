// Spike S13 (Phase 13): component catalog + attribute files, Insert result with bad input, children after commit,
// GetAttribute with names taken from an attribute file. WRITES: MCP_S13 test objects at x >= 120 m, deleted at the end.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Tekla.Structures;
using Tekla.Structures.Catalogs;
using Tekla.Structures.Geometry3d;
using Tekla.Structures.Model;
using TSM = Tekla.Structures.Model;

internal static class Probe18
{
    private static TextWriter o;
    private static readonly List<TSM.ModelObject> Made = new List<TSM.ModelObject>();

    public static int Run(TextWriter w)
    {
        o = w;
        var m = new TSM.Model();
        if (!m.GetConnectionStatus()) { o.WriteLine("Not connected"); return 1; }

        o.WriteLine("=== 1. component catalog");
        var items = new List<ComponentItem>();
        var en = new CatalogHandler().GetComponentItems();
        while (en.MoveNext()) items.Add((ComponentItem)en.Current);
        o.WriteLine("items: " + items.Count + " | " + string.Join(", ", items.GroupBy(i => i.Type).Select(g => g.Key + "=" + g.Count())));
        foreach (var n in new[] { 144, 146, 184, 1004, 1014, 1042, 29, 11, 44, 49, 141, 186 })
            foreach (var i in items.Where(x => x.Number == n)) o.WriteLine("  " + i.Number + " name='" + i.Name + "' ui='" + i.UIName + "' type=" + i.Type + " ext='" + i.AttributeFileExtension + "'");
        o.WriteLine("  plugins (number -1/0) sample: " + string.Join(" | ", items.Where(x => x.Number <= 0).Take(8).Select(x => x.Name + "(" + x.Type + ",ext=" + x.AttributeFileExtension + ")")));

        o.WriteLine("=== 2. attribute file search path");
        var dirs = new List<string> { Path.Combine(m.GetInfo().ModelPath, "attributes") };
        foreach (var opt in new[] { "XS_PROJECT", "XS_FIRM", "XS_SYSTEM" })
        {
            string v = null; TeklaStructuresSettings.GetAdvancedOption(opt, ref v);
            o.WriteLine("  " + opt + " = " + v);
            if (!string.IsNullOrEmpty(v)) dirs.AddRange(v.Split(';').Where(d => d.Trim().Length > 0).Select(d => d.Trim()));
        }
        foreach (var ext in new[] { "j144", "j1004", "j146" })
        {
            var files = dirs.Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, "*." + ext)).ToList();
            o.WriteLine("  *." + ext + ": " + files.Count + " -> " + string.Join(", ", files.Select(Path.GetFileName).Distinct().Take(15)));
        }
        string attrFile = dirs.Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, "*.j144")).FirstOrDefault();

        try
        {
            o.WriteLine("=== 3. connection 144 column-beam");
            var col = new Beam(new Point(120000, 0, 0), new Point(120000, 0, 4000)) { Name = "MCP_S13_COL", Class = "2" };
            col.Profile.ProfileString = "WF400X200X8X13"; col.Material.MaterialString = "SS400";
            Track(col, col.Insert());
            var beam = new Beam(new Point(120000, 0, 3500), new Point(125000, 0, 3500)) { Name = "MCP_S13_BEAM", Class = "3" };
            beam.Profile.ProfileString = "WF400X200X8X13"; beam.Material.MaterialString = "SS400";
            Track(beam, beam.Insert());
            m.CommitChanges();

            var c = new Connection { Name = "End plate", Number = 144 };
            o.WriteLine("  LoadAttributesFromFile(standard) = " + c.LoadAttributesFromFile("standard"));
            o.WriteLine("  SetPrimary=" + c.SetPrimaryObject(col) + " SetSecondary=" + c.SetSecondaryObject(beam));
            bool ins = c.Insert(); Track(c, ins);
            o.WriteLine("  Insert=" + ins + " status(before commit)=" + c.Status + " children(before commit)=" + Count(c.GetChildren()));
            m.CommitChanges();
            var c2 = (Connection)m.SelectModelObject(c.Identifier);
            o.WriteLine("  after commit: status=" + c2.Status + " code='" + c2.Code + "' class=" + c2.Class + " name='" + c2.Name + "' number=" + c2.Number + " primary=" + (c2.GetPrimaryObject()?.Identifier.GUID) + " secondaries=" + c2.GetSecondaryObjects().Count);
            o.WriteLine("  children: " + Describe(c2.GetChildren()));
            o.WriteLine("  beam bolts=" + Count(beam.GetBolts()) + " welds=" + Count(beam.GetWelds()) + " beam father component=" + (beam.GetFatherComponent()?.Name ?? "null"));

            if (attrFile != null)
            {
                o.WriteLine("  attributes from " + attrFile + " read through GetAttribute:");
                int shown = 0, ok = 0, total = 0;
                foreach (var line in File.ReadAllLines(attrFile))
                {
                    var mm = System.Text.RegularExpressions.Regex.Match(line, @"^joint_attributes\.(\S+)\s+(.*)$");
                    if (!mm.Success) continue;
                    total++;
                    string name = mm.Groups[1].Value, raw = mm.Groups[2].Value.Trim();
                    string kind = raw.StartsWith("\"") ? "string" : raw.Contains(".") ? "double" : "int";
                    string got = Read(c2, name, kind, out bool found);
                    if (found) ok++;
                    if (shown < 25 && (name.StartsWith("tpl") || name.StartsWith("bolt") || name == "mat" || name == "weld" || name.StartsWith("lbd") || name.StartsWith("nb") || name.StartsWith("prof")))
                    { o.WriteLine("    " + name + " [" + kind + "] file=" + raw + " model=" + got + " found=" + found); shown++; }
                }
                o.WriteLine("  GetAttribute found " + ok + " of " + total + " names in the file");
            }

            o.WriteLine("=== 4. SetAttribute + Modify");
            double t0 = 0; bool hadT = c2.GetAttribute("tpl1", ref t0);
            c2.SetAttribute("tpl1", 25.0);
            bool mod = c2.Modify(); m.CommitChanges();
            var c3 = (Connection)m.SelectModelObject(c.Identifier); double t1 = 0; c3.GetAttribute("tpl1", ref t1);
            o.WriteLine("  tpl1 before=" + t0 + " (found " + hadT + ") Modify=" + mod + " after=" + t1 + " status=" + c3.Status + " children=" + Describe(c3.GetChildren()));

            o.WriteLine("=== 5. bad input");
            var b1 = new Connection { Name = "End plate", Number = 144 }; b1.SetPrimaryObject(col);
            Try("no secondary", b1);
            var b2 = new Connection { Name = "NoSuchComponent", Number = 987654 }; b2.SetPrimaryObject(col); b2.SetSecondaryObject(beam);
            Try("unknown number", b2);
            var b3 = new Connection { Name = "End plate", Number = 144 }; b3.SetPrimaryObject(col); b3.SetSecondaryObject(col);
            Try("secondary = primary", b3);
            var far = new Beam(new Point(120000, 3000, 3500), new Point(125000, 3000, 3500)) { Name = "MCP_S13_FAR", Class = "3" };
            far.Profile.ProfileString = "WF400X200X8X13"; far.Material.MaterialString = "SS400"; Track(far, far.Insert());
            var b5 = new Connection { Name = "End plate", Number = 144 }; b5.LoadAttributesFromFile("standard"); b5.SetPrimaryObject(col); b5.SetSecondaryObject(far);
            Try("secondary 3 m away (geometry cannot work)", b5);
            var b6 = new Connection { Name = "End plate", Number = 144 }; b6.SetPrimaryObject(col); b6.SetSecondaryObject(beam);
            Try("no attributes loaded (defaults)", b6);
            var b4 = new Connection { Name = "End plate", Number = 144 };
            o.WriteLine("  LoadAttributesFromFile(no_such_file) = " + b4.LoadAttributesFromFile("no_such_file_xyz"));
            m.CommitChanges();
            foreach (var b in new BaseComponent[] { b1, b2, b3, b5, b6 }.Where(x => Made.Contains(x)))
            {
                var s = (Connection)m.SelectModelObject(b.Identifier);
                o.WriteLine("  inserted " + b.Number + " (" + b.Identifier.GUID + "): status after commit=" + s?.Status + " children=" + (s == null ? "-" : Describe(s.GetChildren())));
            }

            o.WriteLine("=== 6. detail 1004 (base plate) on the column");
            var it1004 = items.FirstOrDefault(x => x.Number == 1004);
            if (it1004 != null && it1004.Type == ComponentItem.ComponentTypeEnum.DETAIL)
            {
                var d = new Detail { Name = it1004.Name, Number = 1004 };
                o.WriteLine("  Load(standard)=" + d.LoadAttributesFromFile("standard") + " SetPrimary=" + d.SetPrimaryObject(col) + " SetRef=" + d.SetReferencePoint(new Point(120000, 0, 0)));
                bool di = d.Insert(); Track(d, di); m.CommitChanges();
                var d2 = di ? (Detail)m.SelectModelObject(d.Identifier) : null;
                o.WriteLine("  Insert=" + di + " status=" + d2?.Status + " ref=" + d2?.GetReferencePoint() + " children=" + (d2 == null ? "-" : Describe(d2.GetChildren())));
            }
            else o.WriteLine("  1004 type = " + it1004?.Type);
        }
        catch (Exception ex) { o.WriteLine("ERROR " + ex); }
        finally
        {
            for (int i = Made.Count - 1; i >= 0; i--) { try { Made[i].Delete(); } catch { } }
            m.CommitChanges();
            var left = m.GetModelObjectSelector().GetObjectsByBoundingBox(new Point(119000, -1000, -1000), new Point(126000, 1000, 5000));
            int n = 0; var types = new List<string>();
            while (left.MoveNext()) if (left.Current is Part || left.Current is BoltGroup || left.Current is BaseWeld || left.Current is BaseComponent) { n++; types.Add(left.Current.GetType().Name); }
            o.WriteLine("cleanup: objects left in test area=" + n + " " + string.Join(",", types));
        }
        return 0;
    }

    private static string Read(BaseComponent c, string name, string kind, out bool found)
    {
        if (kind == "string") { string s = null; found = c.GetAttribute(name, ref s); return "\"" + s + "\""; }
        if (kind == "double") { double d = 0; found = c.GetAttribute(name, ref d); return d.ToString(); }
        int i = 0; found = c.GetAttribute(name, ref i); return i.ToString();
    }

    private static void Try(string label, Connection c)
    {
        try { bool r = c.Insert(); Track(c, r); o.WriteLine("  " + label + ": Insert=" + r + " status=" + c.Status + " children(before commit)=" + (r ? Describe(c.GetChildren()) : "-")); }
        catch (Exception ex) { o.WriteLine("  " + label + ": Insert threw " + ex.GetType().Name + ": " + ex.Message); }
    }

    private static int Count(ModelObjectEnumerator e) { int n = 0; while (e.MoveNext()) n++; return n; }

    private static string Describe(ModelObjectEnumerator e)
    {
        var t = new List<string>(); while (e.MoveNext()) t.Add(e.Current.GetType().Name + (e.Current is Part p ? "(" + p.Profile.ProfileString + ")" : ""));
        return t.Count + " [" + string.Join(", ", t.GroupBy(x => x).Select(g => g.Key + "x" + g.Count())) + "]";
    }

    private static void Track(TSM.ModelObject mo, bool ok) { if (ok) Made.Add(mo); }
}
