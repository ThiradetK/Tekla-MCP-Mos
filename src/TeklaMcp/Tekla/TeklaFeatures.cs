using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using T3D = Tekla.Structures.Geometry3d;
using TSM = Tekla.Structures.Model;

namespace TeklaMcp.Tekla
{
    /// <summary>Phase 12: cuts (part or plane), fittings, edge chamfers, part features, remove from assembly.</summary>
    internal sealed partial class TeklaWrite
    {
        // ================= cut =================

        /// <summary>
        /// cut_type part: a temporary operative part (class BooleanPart.BooleanOperativeClassName) cuts the father, then is deleted (Tekla example).
        /// cut_type plane: CutPlane. Read-back: the feature is on the father and the father's volume went down.
        /// </summary>
        private JObject CreateCut(TSM.Model m, JObject p, bool apply)
        {
            var father = Part(m, (string)p["father_part_guid"], "father_part_guid");
            string type = Choice((string)p["cut_type"], "cut_type", "part", "plane");
            var planned = new JObject { ["type"] = type == "part" ? "BooleanPart" : "CutPlane", ["father_part_guid"] = Guid(father), ["cut_type"] = type };
            T3D.Point s = null, e = null; List<T3D.Point> contour = null; string profile = null;
            if (type == "part")
            {
                profile = Profile((string)p["profile"] ?? throw Invalid("profile is required for cut_type part (the cutter shape, e.g. \"300*300\" or \"PL200\")."));
                planned["profile"] = profile;
                if (p["contour_mm"] != null) { contour = Points(p, "contour_mm", 3, 99); planned["contour_mm"] = new JArray(contour.Select(TeklaQuery.P)); }
                else
                {
                    s = Point(p, "start_mm"); e = Point(p, "end_mm");
                    if (Dist(s, e) < 1) throw Invalid("start_mm and end_mm must differ.");
                    planned["start_mm"] = TeklaQuery.P(s); planned["end_mm"] = TeklaQuery.P(e);
                }
                if (p["position"] is JObject pos) planned["position"] = PositionJson(ParsePosition(pos, new TSM.Position()));
            }
            else planned["plane"] = PlaneJson(p);
            double before = Volume(father);
            planned["father_volume_mm3_before"] = Math.Round(before, 1);
            string what = (type == "part" ? "part cut " + profile : "plane cut") + " on " + Guid(father);
            if (!apply) return Preview("Create " + what + ".", planned);

            TSM.ModelObject feature;
            if (type == "part")
            {
                TSM.Part op;
                if (contour != null) { var cp = new TSM.ContourPlate(); foreach (var pt in contour) cp.AddContourPoint(new TSM.ContourPoint(pt, null)); op = cp; }
                else op = new TSM.Beam { StartPoint = s, EndPoint = e };
                op.Profile.ProfileString = profile; op.Material.MaterialString = father.Material.MaterialString; op.Name = "MCP_CUTTER";
                op.Class = TSM.BooleanPart.BooleanOperativeClassName;
                if (planned["position"] != null) op.Position = ParsePosition((JObject)p["position"], op.Position);
                if (!op.Insert()) throw new TeklaException("insert_failed", "Tekla refused to insert the cutter part.");
                var bp = new TSM.BooleanPart { Father = father, Type = TSM.BooleanPart.BooleanTypeEnum.BOOLEAN_CUT };
                bp.SetOperativePart(op);
                bool ok = bp.Insert();
                op.Delete();   // the boolean keeps its own copy of the operative part
                if (!ok) { m.CommitChanges(); throw new TeklaException("insert_failed", "Tekla refused to insert the part cut."); }
                feature = bp;
            }
            else
            {
                var cpl = new TSM.CutPlane { Father = father, Plane = Plane(planned["plane"]) };
                if (!cpl.Insert()) throw new TeklaException("insert_failed", "Tekla refused to insert the plane cut.");
                feature = cpl;
            }
            return Feature(m, father, feature, planned, before, "Created " + what + ".", mustShrink: true);
        }

        private JObject CreateFitting(TSM.Model m, JObject p, bool apply)
        {
            var father = Part(m, (string)p["father_part_guid"], "father_part_guid");
            var planned = new JObject { ["type"] = "Fitting", ["father_part_guid"] = Guid(father), ["plane"] = PlaneJson(p) };
            double before = Volume(father);
            planned["father_volume_mm3_before"] = Math.Round(before, 1);
            if (!apply) return Preview("Create a fitting on " + Guid(father) + " (the part end is extended or shortened to the plane).", planned);
            var f = new TSM.Fitting { Father = father, Plane = Plane(planned["plane"]) };
            if (!f.Insert()) throw new TeklaException("insert_failed", "Tekla refused to insert the fitting.");
            return Feature(m, father, f, planned, before, "Created a fitting.", mustShrink: false);
        }

        private JObject CreateEdgeChamfer(TSM.Model m, JObject p, bool apply)
        {
            var father = Part(m, (string)p["father_part_guid"], "father_part_guid");
            var a = Point(p, "first_end_mm"); var b = Point(p, "second_end_mm");
            if (Dist(a, b) < 1) throw Invalid("first_end_mm and second_end_mm must differ.");
            var c = p["chamfer"] as JObject ?? throw Invalid("chamfer is required ({ type, x_mm, y_mm }).");
            var planned = new JObject
            {
                ["type"] = "EdgeChamfer", ["father_part_guid"] = Guid(father), ["first_end_mm"] = TeklaQuery.P(a), ["second_end_mm"] = TeklaQuery.P(b),
                ["chamfer"] = new JObject
                {
                    ["type"] = Choice((string)c["type"], "chamfer.type", "line", "rounding", "arc", "arc_point", "square", "square_parallel", "line_and_arc"),
                    ["x_mm"] = (double?)c["x_mm"] ?? throw Invalid("chamfer.x_mm is required."),
                    ["y_mm"] = (double?)c["y_mm"] ?? throw Invalid("chamfer.y_mm is required.")
                },
                ["first_end_type"] = Choice((string)p["first_end_type"] ?? "full", "first_end_type", "full", "straight", "bevelled"),
                ["second_end_type"] = Choice((string)p["second_end_type"] ?? "full", "second_end_type", "full", "straight", "bevelled")
            };
            foreach (var k in new[] { "first", "second" })
                if ((string)planned[k + "_end_type"] == "bevelled") planned[k + "_bevel_mm"] = (double?)p[k + "_bevel_mm"] ?? throw Invalid(k + "_bevel_mm is required when " + k + "_end_type is bevelled.");
            if (p["name"] != null) planned["name"] = (string)p["name"];
            double before = Volume(father);
            planned["father_volume_mm3_before"] = Math.Round(before, 1);
            if (!apply) return Preview("Create an edge chamfer on " + Guid(father) + ".", planned);
            var ec = new TSM.EdgeChamfer(a, b) { Father = father };
            ec.Chamfer.Type = Enum<TSM.Chamfer.ChamferTypeEnum>("CHAMFER_" + planned["chamfer"]["type"], "chamfer.type");
            ec.Chamfer.X = (double)planned["chamfer"]["x_mm"]; ec.Chamfer.Y = (double)planned["chamfer"]["y_mm"];
            ec.FirstChamferEndType = Enum<TSM.EdgeChamfer.ChamferEndTypeEnum>((string)planned["first_end_type"], "first_end_type");
            ec.SecondChamferEndType = Enum<TSM.EdgeChamfer.ChamferEndTypeEnum>((string)planned["second_end_type"], "second_end_type");
            if (planned["first_bevel_mm"] != null) ec.FirstBevelDimension = (double)planned["first_bevel_mm"];
            if (planned["second_bevel_mm"] != null) ec.SecondBevelDimension = (double)planned["second_bevel_mm"];
            if (planned["name"] != null) ec.Name = (string)planned["name"];
            if (!ec.Insert()) throw new TeklaException("insert_failed", "Tekla refused to insert the edge chamfer.");
            return Feature(m, father, ec, planned, before, "Created an edge chamfer.", mustShrink: true);
        }

        /// <summary>Commit, read the feature back from the father's booleans, compare, and report the father's volume change.</summary>
        private JObject Feature(TSM.Model m, TSM.Part father, TSM.ModelObject feature, JObject planned, double before, string summary, bool mustShrink)
        {
            m.CommitChanges();
            father.Select();
            var mism = new JArray();
            var onFather = TeklaQuery.Each(father.GetBooleans()).FirstOrDefault(x => x.Identifier.GUID == feature.Identifier.GUID);
            if (onFather == null) mism.Add("the feature is not in the father part's booleans after apply");
            feature.Select();
            var row = FeatureJson(feature);
            double after = Volume(father);
            row["father_volume_mm3_before"] = Math.Round(before, 1); row["father_volume_mm3_after"] = Math.Round(after, 1);
            var view = (JObject)planned.DeepClone();
            foreach (var k in new[] { "type", "cut_type", "father_volume_mm3_before", "profile", "contour_mm", "start_mm", "end_mm", "position", "plane" }) view.Remove(k);
            TeklaRebar.Match(view, row, "", mism);
            if (planned["plane"] is JObject want)
            {
                // unit axes: the 0.5 tolerance of Match is mm, so compare directions by angle
                var got = row["plane"] as JObject;
                if (got == null) mism.Add("plane: not read back");
                else
                {
                    // Tekla moves the origin within the plane (to a part corner), so check it lies on the requested plane
                    var a = want["axis_x"].Values<double>().ToArray(); var b = want["axis_y"].Values<double>().ToArray();
                    var o1 = want["origin_mm"].Values<double>().ToArray(); var o2 = got["origin_mm"].Values<double>().ToArray();
                    var n = new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };
                    double nl = Math.Sqrt(n[0] * n[0] + n[1] * n[1] + n[2] * n[2]);
                    double off = ((o2[0] - o1[0]) * n[0] + (o2[1] - o1[1]) * n[1] + (o2[2] - o1[2]) * n[2]) / nl;
                    if (Math.Abs(off) > 0.5) mism.Add("plane.origin_mm: read back " + got["origin_mm"].ToString(Newtonsoft.Json.Formatting.None) + " is " + Math.Round(off, 1) + " mm off the requested plane");
                    foreach (var ax in new[] { "axis_x", "axis_y" })
                    {
                        var u = want[ax].Values<double>().ToArray(); var v = got[ax].Values<double>().ToArray();
                        if (u[0] * v[0] + u[1] * v[1] + u[2] * v[2] < 0.99999) mism.Add("plane." + ax + ": expected " + want[ax].ToString(Newtonsoft.Json.Formatting.None) + ", read back " + got[ax].ToString(Newtonsoft.Json.Formatting.None));
                    }
                }
            }
            if (mustShrink && !(after < before - 1)) mism.Add("the father part volume did not go down (" + Math.Round(before) + " -> " + Math.Round(after) + " mm3): the feature may not touch the part");
            if (planned["profile"] != null && row["operative_part"] is JObject op)
                foreach (var k in new[] { "profile", "start_mm", "end_mm", "contour_mm" })
                    if (planned[k] != null) TeklaRebar.Match(planned[k], op[k], "operative_part." + k, mism);
            return Applied(summary, new[] { feature }, new JArray(row), mism);
        }

        /// <summary>JSON of a boolean feature (cut part, cut plane, fitting, edge chamfer) with its father.</summary>
        internal static JObject FeatureJson(TSM.ModelObject f)
        {
            var r = new JObject { ["guid"] = Guid(f), ["id"] = f.Identifier.ID, ["type"] = f.GetType().Name };
            if (f is TSM.Boolean b && b.Father != null) r["father_part_guid"] = Guid(b.Father);
            switch (f)
            {
                case TSM.BooleanPart bp:
                    r["boolean_type"] = bp.Type.ToString().Replace("BOOLEAN_", "").ToLowerInvariant();
                    if (bp.OperativePart is TSM.Part op)
                    {
                        var o = new JObject { ["type"] = op.GetType().Name, ["profile"] = op.Profile.ProfileString };
                        if (op is TSM.Beam ob) { o["start_mm"] = TeklaQuery.P(ob.StartPoint); o["end_mm"] = TeklaQuery.P(ob.EndPoint); }
                        if (op is TSM.ContourPlate oc) o["contour_mm"] = new JArray(oc.Contour.ContourPoints.OfType<T3D.Point>().Select(TeklaQuery.P));
                        r["operative_part"] = o;
                    }
                    break;
                case TSM.CutPlane cp: r["plane"] = PlaneRead(cp.Plane); break;
                case TSM.Fitting ft: r["plane"] = PlaneRead(ft.Plane); break;
                case TSM.EdgeChamfer ec:
                    r["first_end_mm"] = TeklaQuery.P(ec.FirstEnd); r["second_end_mm"] = TeklaQuery.P(ec.SecondEnd);
                    r["chamfer"] = new JObject { ["type"] = ec.Chamfer.Type.ToString().Replace("CHAMFER_", "").ToLowerInvariant(), ["x_mm"] = ec.Chamfer.X, ["y_mm"] = ec.Chamfer.Y };
                    r["first_end_type"] = ec.FirstChamferEndType.ToString().ToLowerInvariant(); r["second_end_type"] = ec.SecondChamferEndType.ToString().ToLowerInvariant();
                    r["first_bevel_mm"] = ec.FirstBevelDimension; r["second_bevel_mm"] = ec.SecondBevelDimension; r["name"] = ec.Name;
                    break;
            }
            return r;
        }

        /// <summary>READ: booleans of a part (cuts, plane cuts, fittings, edge chamfers, weld preps) and contour chamfers. args: guid, offset, limit.</summary>
        public JObject PartFeatures(JObject a)
        {
            var m = _session.RequireModel();
            return TeklaQuery.InGlobal(m, () =>
            {
                var part = Part(m, (string)a["guid"], "guid");
                int offset = (int?)a["offset"] ?? 0, limit = (int?)a["limit"] ?? 100;
                var all = TeklaQuery.Each(part.GetBooleans()).Select(FeatureJson).ToList();
                var r = new JObject
                {
                    ["part"] = TeklaQuery.Brief(part), ["volume_mm3"] = Math.Round(Volume(part), 1),
                    ["total"] = all.Count, ["offset"] = offset, ["features"] = new JArray(all.Skip(offset).Take(limit))
                };
                var c = ContourOf(part);
                if (c != null) r["contour_points"] = ContourJson(c);
                return r;
            });
        }

        // ================= remove from assembly =================

        private JObject RemoveFromAssembly(TSM.Model m, JObject p, bool apply)
        {
            var (found, missing) = TeklaQuery.Fetch(m, p["part_guids"] ?? throw Invalid("part_guids is required."));
            if (missing.Count > 0) throw Invalid("Objects not found: " + string.Join(", ", missing.Take(20)));
            if (found.Count == 0 || found.Count > MaxObjects) throw Invalid("part_guids must contain 1-" + MaxObjects + " parts.");
            var rows = new JArray(); var refused = new List<string>();
            foreach (var o in found)
            {
                if (!(o is TSM.Part pt)) { refused.Add(Guid(o) + " is not a part"); continue; }
                var asm = pt.GetAssembly();
                var main = asm?.GetMainPart() as TSM.ModelObject;
                if (asm == null || main == null || Guid(main) == Guid(pt)) { refused.Add(Guid(pt) + " is the main part of its assembly (or has none); only secondaries can be removed"); continue; }
                // Tekla docs: connecting workshop welds and bolts must be deleted before removing steel parts.
                var shop = TeklaQuery.Each(pt.GetWelds()).OfType<TSM.BaseWeld>().Where(w => w.ShopWeld).Select(Guid)
                    .Concat(TeklaQuery.Each(pt.GetBolts()).OfType<TSM.BoltGroup>().Where(bg => bg.BoltType == TSM.BoltGroup.BoltTypeEnum.BOLT_TYPE_WORKSHOP).Select(Guid)).ToList();
                if (shop.Count > 0) { refused.Add(Guid(pt) + " has workshop welds/bolts (" + string.Join(", ", shop.Take(5)) + "); delete them first"); continue; }
                var row = TeklaQuery.Brief(pt); row["assembly_guid"] = Guid(asm); row["assembly_main_part_guid"] = Guid(main);
                rows.Add(row);
            }
            if (refused.Count > 0) throw Invalid("Cannot remove: " + string.Join("; ", refused.Take(10)));
            var preview = Preview("Remove " + rows.Count + " part(s) from their assemblies (each becomes its own assembly).", new JObject { ["parts"] = rows });
            preview["objects"] = rows.DeepClone();
            if (!apply) return preview;

            var mism = new JArray();
            foreach (var pt in found.OfType<TSM.Part>())
            {
                var asm = pt.GetAssembly();
                if (!asm.Remove(pt)) mism.Add("Assembly.Remove returned false for " + Guid(pt));
                else if (!asm.Modify()) mism.Add("Assembly.Modify failed for " + Guid(asm));
            }
            m.CommitChanges();
            var after = new JArray();
            foreach (var pt in found.OfType<TSM.Part>())
            {
                pt.Select();
                var asm = pt.GetAssembly(); var main = asm?.GetMainPart() as TSM.ModelObject;
                var row = TeklaQuery.Brief(pt); row["assembly_guid"] = asm == null ? null : Guid(asm); row["assembly_main_part_guid"] = main == null ? null : Guid(main);
                after.Add(row);
                var oldMain = (string)rows.First(r => (string)r["guid"] == Guid(pt))["assembly_main_part_guid"];
                if (main != null && Guid(main) == oldMain) mism.Add(Guid(pt) + " is still in the assembly of " + oldMain);
            }
            return Applied("Removed " + found.Count + " part(s) from their assemblies.", found, after, mism);
        }

        // ================= helpers =================

        private static double Volume(TSM.Part p) { double v = 0; p.GetReportProperty("VOLUME", ref v); return v; }

        private static JObject PlaneJson(JObject p)
        {
            var o = Point(p, "plane_origin_mm"); var x = Point(p, "plane_axis_x"); var y = Point(p, "plane_axis_y");
            double lx = Math.Sqrt(x.X * x.X + x.Y * x.Y + x.Z * x.Z), ly = Math.Sqrt(y.X * y.X + y.Y * y.Y + y.Z * y.Z);
            if (lx < 1e-9 || ly < 1e-9) throw Invalid("plane_axis_x and plane_axis_y must not be zero.");
            double dot = (x.X * y.X + x.Y * y.Y + x.Z * y.Z) / (lx * ly);
            if (Math.Abs(dot) > 0.999) throw Invalid("plane_axis_x and plane_axis_y must not be parallel.");
            return new JObject { ["origin_mm"] = TeklaQuery.P(o), ["axis_x"] = new JArray(x.X / lx, x.Y / lx, x.Z / lx), ["axis_y"] = new JArray(y.X / ly, y.Y / ly, y.Z / ly) };
        }

        private static TSM.Plane Plane(JToken j)
        {
            var o = TeklaQuery.Pt(j["origin_mm"]); var x = TeklaQuery.Pt(j["axis_x"]); var y = TeklaQuery.Pt(j["axis_y"]);
            return new TSM.Plane { Origin = o, AxisX = new T3D.Vector(x.X * 1000, x.Y * 1000, x.Z * 1000), AxisY = new T3D.Vector(y.X * 1000, y.Y * 1000, y.Z * 1000) };
        }

        /// <summary>Plane read-back with unit axes (Tekla stores the given vectors).</summary>
        private static JObject PlaneRead(TSM.Plane pl)
        {
            double lx = pl.AxisX.GetLength(), ly = pl.AxisY.GetLength();
            return new JObject
            {
                ["origin_mm"] = TeklaQuery.P(pl.Origin),
                ["axis_x"] = new JArray(Math.Round(pl.AxisX.X / lx, 6), Math.Round(pl.AxisX.Y / lx, 6), Math.Round(pl.AxisX.Z / lx, 6)),
                ["axis_y"] = new JArray(Math.Round(pl.AxisY.X / ly, 6), Math.Round(pl.AxisY.Y / ly, 6), Math.Round(pl.AxisY.Z / ly, 6))
            };
        }
    }
}
