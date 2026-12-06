using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using T3D = Tekla.Structures.Geometry3d;
using TSM = Tekla.Structures.Model;

namespace TeklaMcp.Tekla
{
    /// <summary>
    /// Phase 10: part numbering/cast unit/pour fields, polybeam, geometry modify, rotate/mirror, project info.
    /// D17: a new concrete part gets CastUnitType CAST_IN_PLACE unless the caller gives cast_unit_type (new Beam() reads back PRECAST).
    /// </summary>
    internal sealed partial class TeklaWrite
    {
        /// <summary>Keys of PartExtras in planned/read-back JSON.</summary>
        internal static readonly string[] ExtraKeys = { "cast_unit_type", "part_number", "assembly_number", "pour_phase", "phase", "start_offset_mm", "end_offset_mm" };

        /// <summary>Normalized part extras from the request. create: apply the D17 default for concrete.</summary>
        private JObject PartExtras(TSM.Model m, JObject p, string material, bool create, bool offsetsAllowed)
        {
            var x = new JObject();
            if (p["cast_unit_type"] != null) x["cast_unit_type"] = CastUnit((string)p["cast_unit_type"]);
            else if (create && material != null && IsConcrete(material)) x["cast_unit_type"] = "cast_in_place";
            foreach (var k in new[] { "part_number", "assembly_number" })
                if (p[k] != null) x[k] = Series(p[k], k);
            if (p["pour_phase"] != null) x["pour_phase"] = NonNegativeInt(p, "pour_phase");
            if (p["phase"] != null)
            {
                int n = NonNegativeInt(p, "phase");
                if (!m.GetPhases().Cast<TSM.Phase>().Any(ph => ph.PhaseNumber == n)) throw Invalid("phase " + n + " does not exist in the model.");
                x["phase"] = n;
            }
            foreach (var k in new[] { "start_offset_mm", "end_offset_mm" })
                if (p[k] != null)
                {
                    if (!offsetsAllowed) throw Invalid(k + " applies to beams and columns only.");
                    x[k] = TeklaQuery.P(Point(p, k));
                }
            return x;
        }

        private bool IsConcrete(string material) => _query.IsConcrete(material);

        private static string CastUnit(string v)
        {
            string s = (v ?? "").Trim().ToLowerInvariant();
            return s == "precast" || s == "cast_in_place" ? s : throw Invalid("cast_unit_type must be precast or cast_in_place.");
        }

        private static JObject Series(JToken t, string field)
        {
            if (!(t is JObject o) || o["prefix"] == null || o["start_number"] == null) throw Invalid(field + " must be { prefix, start_number }.");
            int n = (int)o["start_number"];
            if (n < 0) throw Invalid(field + ".start_number must be 0 or more.");
            return new JObject { ["prefix"] = (string)o["prefix"], ["start_number"] = n };
        }

        private static int NonNegativeInt(JObject p, string field)
        {
            int? v = (int?)p[field];
            if (v == null || v < 0) throw Invalid(field + " must be an integer 0 or more.");
            return v.Value;
        }

        /// <summary>Sets the extras on a part (phase is set separately with SetPhase).</summary>
        private static void ApplyExtras(TSM.Part part, JObject x)
        {
            if (x == null) return;
            if (x["cast_unit_type"] != null) part.CastUnitType = (string)x["cast_unit_type"] == "precast" ? TSM.Part.CastUnitTypeEnum.PRECAST : TSM.Part.CastUnitTypeEnum.CAST_IN_PLACE;
            if (x["part_number"] is JObject pn) part.PartNumber = new TSM.NumberingSeries((string)pn["prefix"], (int)pn["start_number"]);
            if (x["assembly_number"] is JObject an) part.AssemblyNumber = new TSM.NumberingSeries((string)an["prefix"], (int)an["start_number"]);
            if (x["pour_phase"] != null) part.PourPhase = (int)x["pour_phase"];
            if (part is TSM.Beam b)
            {
                if (x["start_offset_mm"] != null) { var v = TeklaQuery.Pt(x["start_offset_mm"]); b.StartPointOffset = new TSM.Offset { Dx = v.X, Dy = v.Y, Dz = v.Z }; }
                if (x["end_offset_mm"] != null) { var v = TeklaQuery.Pt(x["end_offset_mm"]); b.EndPointOffset = new TSM.Offset { Dx = v.X, Dy = v.Y, Dz = v.Z }; }
            }
        }

        private static void SetPhase(TSM.ModelObject o, JObject x)
        {
            if (x?["phase"] != null && !o.SetPhase(new TSM.Phase((int)x["phase"]))) throw new TeklaException("modify_failed", "SetPhase(" + x["phase"] + ") failed for " + Guid(o));
        }

        /// <summary>Read-back JSON of the extras (same keys as PartExtras).</summary>
        internal static JObject PartFields(TSM.Part p)
        {
            var r = new JObject
            {
                ["cast_unit_type"] = p.CastUnitType == TSM.Part.CastUnitTypeEnum.PRECAST ? "precast" : "cast_in_place",
                ["part_number"] = new JObject { ["prefix"] = p.PartNumber?.Prefix, ["start_number"] = p.PartNumber?.StartNumber },
                ["assembly_number"] = new JObject { ["prefix"] = p.AssemblyNumber?.Prefix, ["start_number"] = p.AssemblyNumber?.StartNumber },
                ["pour_phase"] = p.PourPhase
            };
            if (p.GetPhase(out TSM.Phase ph)) r["phase"] = ph.PhaseNumber;
            if (p is TSM.Beam b)
            {
                r["start_offset_mm"] = new JArray(Math.Round(b.StartPointOffset.Dx, 3), Math.Round(b.StartPointOffset.Dy, 3), Math.Round(b.StartPointOffset.Dz, 3));
                r["end_offset_mm"] = new JArray(Math.Round(b.EndPointOffset.Dx, 3), Math.Round(b.EndPointOffset.Dy, 3), Math.Round(b.EndPointOffset.Dz, 3));
            }
            return r;
        }

        private static JObject ExtrasOf(JObject planned)
        {
            var v = new JObject();
            foreach (var k in ExtraKeys) if (planned[k] != null) v[k] = planned[k].DeepClone();
            return v;
        }

        // ================= polybeam =================

        /// <summary>contour_points [{ point_mm, chamfer? }] for polybeams and plates (Phase 12: plate chamfers).</summary>
        private static List<(T3D.Point pt, TSM.Chamfer ch, JObject json)> ContourPoints(JToken t, int min)
        {
            if (!(t is JArray cps) || cps.Count < min || cps.Count > 99) throw Invalid("contour_points must contain " + min + "-99 points.");
            var pts = new List<(T3D.Point pt, TSM.Chamfer ch, JObject json)>();
            for (int i = 0; i < cps.Count; i++)
            {
                var cp = cps[i] as JObject ?? throw Invalid("contour_points[" + i + "] must be { point_mm, chamfer }.");
                var pt = Point(cp, "point_mm");
                var j = new JObject { ["point_mm"] = TeklaQuery.P(pt) };
                TSM.Chamfer ch = null;
                if (cp["chamfer"] is JObject c)
                {
                    var type = Enum<TSM.Chamfer.ChamferTypeEnum>("CHAMFER_" + ((string)c["type"] ?? throw Invalid("contour_points[" + i + "].chamfer.type is required.")), "chamfer.type");
                    ch = new TSM.Chamfer { Type = type };
                    var cj = new JObject { ["type"] = type.ToString().Replace("CHAMFER_", "").ToLowerInvariant() };
                    if (c["x_mm"] != null) { ch.X = (double)c["x_mm"]; cj["x_mm"] = ch.X; }
                    if (c["y_mm"] != null) { ch.Y = (double)c["y_mm"]; cj["y_mm"] = ch.Y; }
                    if (c["dz1_mm"] != null) { ch.DZ1 = (double)c["dz1_mm"]; cj["dz1_mm"] = ch.DZ1; }
                    if (c["dz2_mm"] != null) { ch.DZ2 = (double)c["dz2_mm"]; cj["dz2_mm"] = ch.DZ2; }
                    j["chamfer"] = cj;
                }
                pts.Add((pt, ch, j));
            }
            return pts;
        }

        /// <summary>Read-back of contour points with chamfers (same keys as contour_points).</summary>
        private static JArray ContourJson(TSM.Contour c) => new JArray(c.ContourPoints.OfType<TSM.ContourPoint>().Select(cp => new JObject
        {
            ["point_mm"] = TeklaQuery.P(cp),
            ["chamfer"] = new JObject
            {
                ["type"] = (cp.Chamfer?.Type ?? TSM.Chamfer.ChamferTypeEnum.CHAMFER_NONE).ToString().Replace("CHAMFER_", "").ToLowerInvariant(),
                ["x_mm"] = cp.Chamfer?.X ?? 0, ["y_mm"] = cp.Chamfer?.Y ?? 0, ["dz1_mm"] = cp.Chamfer?.DZ1 ?? 0, ["dz2_mm"] = cp.Chamfer?.DZ2 ?? 0
            }
        }));

        private JObject CreatePolybeam(TSM.Model m, JObject p, bool apply)
        {
            var pts = ContourPoints(p["contour_points"], 2);
            var type0 = Enum<TSM.PolyBeam.PolyBeamTypeEnum>((string)p["polybeam_type"] ?? "beam", "polybeam_type");
            var attrs = PartAttributes(m, p, create: true, offsetsAllowed: false);
            var planned = PlannedPart(attrs);
            planned["type"] = "PolyBeam"; planned["polybeam_type"] = type0.ToString().ToLowerInvariant();
            planned["contour_points"] = new JArray(pts.Select(x => x.json));
            string what = "polybeam " + attrs.Profile + " " + attrs.Material + " with " + pts.Count + " points";
            if (!apply) return Preview("Create 1 " + what + ".", planned);

            var pb = new TSM.PolyBeam(type0);
            foreach (var (pt, ch, _) in pts) pb.AddContourPoint(new TSM.ContourPoint(pt, ch ?? new TSM.Chamfer()));
            ApplyPartAttributes(pb, attrs);
            if (!pb.Insert()) throw new TeklaException("insert_failed", "Tekla refused to insert the polybeam.");
            return Created(m, pb, planned, "Created " + what + ".", (row, mism) =>
            {
                var actual = ContourJson(pb.Contour);
                row["contour_points"] = actual;
                TeklaRebar.Match(planned["contour_points"], actual, "contour_points", mism);
                if (pb.Type != type0) mism.Add("polybeam_type read back " + pb.Type);
            });
        }

        // ================= geometry modify =================

        /// <summary>Modify fields added in Phase 10; adds from/to entries or an unsupported reason.</summary>
        private void ExtraChanges(TSM.Model m, TSM.ModelObject o, JObject set, JObject fields, List<string> unsupported)
        {
            if (set["phase"] != null) fields["phase"] = ChangeJ(o.GetPhase(out TSM.Phase ph) ? (JToken)ph.PhaseNumber : null, PartExtras(m, new JObject { ["phase"] = set["phase"] }, null, false, false)["phase"]);
            var partOnly = new[] { "cast_unit_type", "part_number", "assembly_number", "pour_phase", "start_offset_mm", "end_offset_mm", "start_mm", "end_mm", "contour_mm", "contour_points" };
            if (!(o is TSM.Part part))
            {
                var bad = partOnly.Where(k => set[k] != null).ToList();
                if (bad.Count > 0) unsupported.Add(Guid(o) + ": " + string.Join("/", bad) + " apply to parts only");
                return;
            }
            var x = PartExtras(m, set, null, false, part is TSM.Beam);
            var now = PartFields(part);
            foreach (var k in new[] { "cast_unit_type", "part_number", "assembly_number", "pour_phase", "start_offset_mm", "end_offset_mm" })
                if (x[k] != null) fields[k] = ChangeJ(now[k], x[k]);
            if (set["start_mm"] != null || set["end_mm"] != null)
            {
                if (!(part is TSM.Beam b)) { unsupported.Add(Guid(o) + ": start_mm/end_mm apply to beams and columns only"); return; }
                var s = set["start_mm"] != null ? Point(set, "start_mm") : b.StartPoint; var e = set["end_mm"] != null ? Point(set, "end_mm") : b.EndPoint;
                if (Dist(s, e) < 1) throw Invalid("start_mm and end_mm must differ by at least 1 mm.");
                if (set["start_mm"] != null) fields["start_mm"] = ChangeJ(TeklaQuery.P(b.StartPoint), TeklaQuery.P(s));
                if (set["end_mm"] != null) fields["end_mm"] = ChangeJ(TeklaQuery.P(b.EndPoint), TeklaQuery.P(e));
            }
            if (set["contour_mm"] != null)
            {
                var c = ContourOf(part);
                if (c == null) { unsupported.Add(Guid(o) + ": contour_mm applies to plates and polybeams only"); return; }
                var pts = Points(set, "contour_mm", part is TSM.PolyBeam ? 2 : 3, 99);
                fields["contour_mm"] = ChangeJ(new JArray(c.ContourPoints.OfType<T3D.Point>().Select(TeklaQuery.P)), new JArray(pts.Select(TeklaQuery.P)));
            }
            if (set["contour_points"] != null)
            {
                if (set["contour_mm"] != null) throw Invalid("give contour_mm or contour_points, not both.");
                var c = ContourOf(part);
                if (c == null) { unsupported.Add(Guid(o) + ": contour_points applies to plates and polybeams only"); return; }
                var cps = ContourPoints(set["contour_points"], part is TSM.PolyBeam ? 2 : 3);
                fields["contour_points"] = ChangeJ(ContourJson(c), new JArray(cps.Select(x => x.json)));
            }
        }

        private static TSM.Contour ContourOf(TSM.Part p) => p is TSM.ContourPlate cp ? cp.Contour : p is TSM.PolyBeam pb ? pb.Contour : null;

        private void ApplyExtraChanges(TSM.ModelObject o, JObject fields)
        {
            if (o is TSM.Part part)
            {
                var x = new JObject();
                foreach (var k in new[] { "cast_unit_type", "part_number", "assembly_number", "pour_phase", "start_offset_mm", "end_offset_mm" })
                    if (fields[k] != null) x[k] = fields[k]["to"];
                ApplyExtras(part, x);
                if (part is TSM.Beam b)
                {
                    if (fields["start_mm"] != null) b.StartPoint = TeklaQuery.Pt(fields["start_mm"]["to"]);
                    if (fields["end_mm"] != null) b.EndPoint = TeklaQuery.Pt(fields["end_mm"]["to"]);
                }
                if (fields["contour_mm"] != null)
                {
                    // shortcut: a new contour drops existing chamfers; pass them through when chamfer editing is needed.
                    var c = new TSM.Contour();
                    foreach (var pt in fields["contour_mm"]["to"]) c.AddContourPoint(new TSM.ContourPoint(TeklaQuery.Pt(pt), null));
                    if (part is TSM.ContourPlate cp) cp.Contour = c; else if (part is TSM.PolyBeam pb) pb.Contour = c;
                }
                if (fields["contour_points"] != null)
                {
                    var c = new TSM.Contour();
                    foreach (var (pt, ch, _) in ContourPoints(fields["contour_points"]["to"], 2)) c.AddContourPoint(new TSM.ContourPoint(pt, ch ?? new TSM.Chamfer()));
                    if (part is TSM.ContourPlate cp) cp.Contour = c; else if (part is TSM.PolyBeam pb) pb.Contour = c;
                }
            }
            if (fields["phase"] != null) SetPhase(o, new JObject { ["phase"] = fields["phase"]["to"] });
        }

        /// <summary>Read-back value of a Phase 10 field, or null for other fields.</summary>
        private static JToken ExtraField(TSM.ModelObject o, string name)
        {
            if (name == "phase") return o.GetPhase(out TSM.Phase ph) ? (JToken)ph.PhaseNumber : null;
            if (!(o is TSM.Part p)) return null;
            switch (name)
            {
                case "start_mm": return (p as TSM.Beam) == null ? null : TeklaQuery.P(((TSM.Beam)p).StartPoint);
                case "end_mm": return (p as TSM.Beam) == null ? null : TeklaQuery.P(((TSM.Beam)p).EndPoint);
                case "contour_mm": var c = ContourOf(p); return c == null ? null : new JArray(c.ContourPoints.OfType<T3D.Point>().Select(TeklaQuery.P));
                case "contour_points": var cc = ContourOf(p); return cc == null ? null : ContourJson(cc);
                default: return ExtraKeys.Contains(name) ? PartFields(p)[name] : null;
            }
        }

        private static readonly string[] GridKeys = { "coordinate_x", "coordinate_y", "coordinate_z", "label_x", "label_y", "label_z" };

        private static string GridValue(TSM.Grid g, string k) =>
            k == "coordinate_x" ? g.CoordinateX : k == "coordinate_y" ? g.CoordinateY : k == "coordinate_z" ? g.CoordinateZ : k == "label_x" ? g.LabelX : k == "label_y" ? g.LabelY : g.LabelZ;

        private static void SetGridValue(TSM.Grid g, string k, string v)
        {
            switch (k)
            {
                case "coordinate_x": g.CoordinateX = v; break; case "coordinate_y": g.CoordinateY = v; break; case "coordinate_z": g.CoordinateZ = v; break;
                case "label_x": g.LabelX = v; break; case "label_y": g.LabelY = v; break; default: g.LabelZ = v; break;
            }
        }

        private static JObject ChangeJ(JToken from, JToken to) => new JObject { ["from"] = from?.DeepClone(), ["to"] = to?.DeepClone() };

        // ================= rotate / mirror =================

        private JObject Transform(TSM.Model m, JObject p, bool apply)
        {
            var objs = Targets(m, p);
            string op = (string)p["operation"];
            bool copy = (bool?)p["copy"] ?? false;
            Func<double[], double[]> f; string what; JObject planned;
            T3D.Point origin = null; double[] axis = null; double angle; double mx = 0, my = 0;
            if (op == "rotate")
            {
                origin = Point(p, "axis_point_mm"); var d = Point(p, "axis_direction");
                axis = new[] { d.X, d.Y, d.Z };
                if (Math.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z) < 1e-9) throw Invalid("axis_direction must not be zero.");
                angle = (double?)p["angle_deg"] ?? throw Invalid("angle_deg is required.");
                if (Math.Abs(angle) < 1e-6) throw Invalid("angle_deg must not be 0.");
                var o0 = new[] { origin.X, origin.Y, origin.Z }; var ax = axis; var an = angle;
                f = q => Transform3.Rotate(q, o0, ax, an);
                what = "Rotate " + objs.Count + " object(s) by " + angle + " deg about the axis through " + TeklaQuery.P(origin).ToString(Newtonsoft.Json.Formatting.None) + " direction [" + d.X + ", " + d.Y + ", " + d.Z + "]";
                planned = new JObject { ["operation"] = "rotate", ["axis_point_mm"] = TeklaQuery.P(origin), ["axis_direction"] = new JArray(d.X, d.Y, d.Z), ["angle_deg"] = angle };
            }
            else if (op == "mirror")
            {
                if (!(p["mirror_point_mm"] is JArray mp) || mp.Count < 2) throw Invalid("mirror_point_mm must be [x, y] (or [x, y, z]) in mm.");
                mx = (double)mp[0]; my = (double)mp[1];
                angle = (double?)p["angle_deg"] ?? throw Invalid("angle_deg (mirror line angle to the global X axis) is required.");
                double x0 = mx, y0 = my, an = angle;
                f = q => Transform3.Mirror(q, x0, y0, an);
                what = "Mirror " + objs.Count + " object(s) in the vertical plane through the line at (" + mx + ", " + my + ") with angle " + angle + " deg to global X";
                planned = new JObject { ["operation"] = "mirror", ["mirror_point_mm"] = new JArray(mx, my), ["angle_deg"] = angle };
            }
            else throw Invalid("operation must be rotate or mirror.");
            planned["copy"] = copy;
            var expected = new Dictionary<string, List<double[]>>();
            foreach (var o in objs) { var g = GeomPoints(o); if (g != null) expected[Guid(o)] = g.Select(f).ToList(); }
            planned["expected_geometry_mm"] = new JObject(expected.Select(kv => new JProperty(kv.Key, new JArray(kv.Value.Select(q => new JArray(q.Select(v => Math.Round(v, 1))))))));
            var notChecked = objs.Where(o => !expected.ContainsKey(Guid(o))).Select(o => Guid(o) + " (" + o.GetType().Name + ")").ToList();
            var preview = Preview(what + (copy ? " as copies" : "") + ".", planned);
            if (notChecked.Count > 0) ((JArray)preview["warnings"]).Add("Geometry is not checked after apply for: " + string.Join(", ", notChecked.Take(10)));
            preview["objects"] = new JArray(objs.Select(TeklaQuery.Brief));
            Warn(preview, objs.Count);
            if (!apply) return preview;

            var mism = new JArray(); var results = new List<(TSM.ModelObject src, TSM.ModelObject obj)>();
            foreach (var o in objs)
            {
                if (op == "rotate")
                {
                    var cs1 = new T3D.CoordinateSystem(origin, new T3D.Vector(1, 0, 0), new T3D.Vector(0, 1, 0));
                    var rx = Transform3.RotateVector(new[] { 1.0, 0, 0 }, axis, angle); var ry = Transform3.RotateVector(new[] { 0.0, 1, 0 }, axis, angle);
                    var cs2 = new T3D.CoordinateSystem(origin, new T3D.Vector(rx[0], rx[1], rx[2]), new T3D.Vector(ry[0], ry[1], ry[2]));
                    if (copy) { var c = TSM.Operations.Operation.CopyObject(o, cs1, cs2); if (c == null) mism.Add("copy of " + Guid(o) + " failed"); else results.Add((o, c)); }
                    else if (TSM.Operations.Operation.MoveObject(o, cs1, cs2)) results.Add((o, o)); else mism.Add("rotate failed for " + Guid(o));
                }
                else
                {
                    double rad = angle * Math.PI / 180;
                    if (copy) { var c = TSM.Operations.Operation.CopyObjectMirror(o, mx, my, rad); if (c == null) mism.Add("mirror copy of " + Guid(o) + " failed"); else results.Add((o, c)); }
                    else if (TSM.Operations.Operation.MoveObjectMirror(o, mx, my, rad)) results.Add((o, o)); else mism.Add("mirror failed for " + Guid(o));
                }
            }
            m.CommitChanges();
            var rows = new JArray();
            foreach (var (src, obj) in results)
            {
                obj.Select();
                var row = TeklaQuery.Brief(obj);
                if (copy) row["copied_from_guid"] = Guid(src);
                rows.Add(row);
                if (expected.TryGetValue(Guid(src), out var want))
                {
                    var got = GeomPoints(obj);
                    // Tekla may reverse the point order of a mirrored contour: compare as point sets.
                    var miss = want.Where(w => got == null || !got.Any(g => Math.Sqrt(Math.Pow(g[0] - w[0], 2) + Math.Pow(g[1] - w[1], 2) + Math.Pow(g[2] - w[2], 2)) <= 1)).ToList();
                    if (miss.Count > 0) mism.Add(Guid(obj) + ": " + miss.Count + " point(s) not where expected, e.g. [" + string.Join(", ", miss[0].Select(v => Math.Round(v, 1))) + "]");
                }
            }
            var affected = copy ? results.Select(r => r.obj) : objs;
            return Applied((op == "rotate" ? "Rotated " : "Mirrored ") + results.Count + " of " + objs.Count + " object(s)" + (copy ? " as new copies" : "") + ".", affected, rows, mism);
        }

        /// <summary>Points that define a part's geometry (beam start/end, plate/polybeam contour); null when not checked.</summary>
        private static List<double[]> GeomPoints(TSM.ModelObject o)
        {
            switch (o)
            {
                case TSM.Beam b: return new List<double[]> { new[] { b.StartPoint.X, b.StartPoint.Y, b.StartPoint.Z }, new[] { b.EndPoint.X, b.EndPoint.Y, b.EndPoint.Z } };
                case TSM.Part p when ContourOf(p) != null: return ContourOf(p).ContourPoints.OfType<T3D.Point>().Select(q => new[] { q.X, q.Y, q.Z }).ToList();
                default: return null;
            }
        }

        // ================= project info =================

        private static readonly (string key, Func<TSM.ProjectInfo, string> get, Action<TSM.ProjectInfo, string> set)[] ProjectFields =
        {
            ("name", i => i.Name, (i, v) => i.Name = v), ("project_number", i => i.ProjectNumber, (i, v) => i.ProjectNumber = v),
            ("builder", i => i.Builder, (i, v) => i.Builder = v), ("object", i => i.Object, (i, v) => i.Object = v),
            ("address", i => i.Address, (i, v) => i.Address = v), ("designer", i => i.Designer, (i, v) => i.Designer = v),
            ("description", i => i.Description, (i, v) => i.Description = v), ("start_date", i => i.StartDate, (i, v) => i.StartDate = v),
            ("end_date", i => i.EndDate, (i, v) => i.EndDate = v), ("info1", i => i.Info1, (i, v) => i.Info1 = v), ("info2", i => i.Info2, (i, v) => i.Info2 = v),
            ("location", i => i.Location, (i, v) => i.Location = v), ("town", i => i.Town, (i, v) => i.Town = v), ("region", i => i.Region, (i, v) => i.Region = v),
            ("country", i => i.Country, (i, v) => i.Country = v), ("postal_code", i => i.PostalCode, (i, v) => i.PostalCode = v), ("postal_box", i => i.PostalBox, (i, v) => i.PostalBox = v)
        };

        // Field names for the tool schema live in TeklaText.ProjectFields (no Tekla types, so the server process can read them).

        /// <summary>READ: project information and its user-defined string attributes.</summary>
        public JObject ProjectInfo(JObject a)
        {
            var info = _session.RequireModel().GetProjectInfo();
            var r = new JObject();
            foreach (var (key, get, _) in ProjectFields) r[key] = get(info) ?? "";
            var h = new Hashtable();
            if (info.GetStringUserProperties(ref h) && h.Count > 0)
                r["user_properties"] = new JObject(h.Keys.Cast<object>().OrderBy(k => k.ToString()).Select(k => new JProperty(k.ToString(), (h[k] ?? "").ToString())));
            return r;
        }

        private JObject SetProjectInfo(TSM.Model m, JObject p, bool apply)
        {
            var info = m.GetProjectInfo();
            var changes = new JObject();
            foreach (var (key, get, _) in ProjectFields) if (p[key] != null) changes[key] = Change(get(info), (string)p[key]);
            var udas = p["uda"] as JArray ?? new JArray();
            foreach (var u in udas.OfType<JObject>())
            {
                string name = (string)u["name"] ?? throw Invalid("uda[].name is required.");
                string cur = ""; info.GetUserProperty(name, ref cur);
                changes["uda." + name] = Change(cur, (string)u["value"]);
            }
            if (!changes.Properties().Any()) throw Invalid("Give at least one project field or uda.");
            var preview = Preview("Change project information: " + string.Join(", ", changes.Properties().Select(x => x.Name)) + ".", new JObject { ["changes"] = changes });
            if (!apply) return preview;

            foreach (var (key, _, set) in ProjectFields) if (p[key] != null) set(info, (string)p[key]);
            foreach (var u in udas.OfType<JObject>())
            {
                string name = (string)u["name"], value = (string)u["value"], type = (string)u["type"] ?? "string";
                bool ok = type == "double" ? info.SetUserProperty(name, double.Parse(value, System.Globalization.CultureInfo.InvariantCulture))
                        : type == "integer" ? info.SetUserProperty(name, int.Parse(value)) : info.SetUserProperty(name, value);
                if (!ok) throw new TeklaException("modify_failed", "SetUserProperty failed for project attribute '" + name + "'.");
            }
            var mism = new JArray();
            if (!info.Modify()) mism.Add("ProjectInfo.Modify() returned false");
            m.CommitChanges();
            var after = m.GetProjectInfo();
            foreach (var (key, get, _) in ProjectFields)
                if (p[key] != null && !SameText(get(after), (string)p[key])) mism.Add(key + ": expected '" + p[key] + "', read back '" + get(after) + "'");
            foreach (var u in udas.OfType<JObject>())
            {
                string name = (string)u["name"], s = null; double d = 0; int i = 0;
                string got = after.GetUserProperty(name, ref s) && !string.IsNullOrEmpty(s) ? s
                           : after.GetUserProperty(name, ref d) && d != 0 ? d.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
                           : after.GetUserProperty(name, ref i) && i != 0 ? i.ToString() : "";
                if (!SameText(got, (string)u["value"])) mism.Add("uda " + name + ": expected '" + u["value"] + "', read back '" + got + "'");
            }
            return new JObject
            {
                ["summary"] = "Project information changed." + (mism.Count == 0 ? " Read-back matches the request." : " READ-BACK MISMATCH: " + mism.Count + " issue(s)."),
                ["applied"] = true, ["affected"] = new JArray(), ["changes"] = changes, ["project_info"] = ProjectInfo(new JObject()),
                ["verification"] = new JObject { ["ok"] = mism.Count == 0, ["mismatches"] = mism }
            };
        }
            // ================= Phase 19 C2: concrete covers for rebar sets (part UDAs) =================

        private static JObject CoverValues(TSM.ModelObject o)
        {
            var r = new JObject();
            int cs = 0; r["coordinate_system"] = o.GetUserProperty(RebarCovers.CoordUda, ref cs) ? RebarCovers.CoordName(cs) + " (" + cs + ")" : null;
            foreach (var f in RebarCovers.Fields) { double d = 0; r[f + "_mm"] = o.GetUserProperty(RebarCovers.Uda(f), ref d) ? (JToken)d : null; }
            return r;
        }

        /// <summary>Bars per rebar set of a part (generated bars point to their set).</summary>
        private static Dictionary<string, int> SetBarCounts(TSM.Part pt) =>
            TeklaQuery.Each(pt.GetReinforcements()).OfType<TSM.SingleRebar>().Select(b => b.GetRebarSet()).Where(x => x != null)
                      .GroupBy(Guid).ToDictionary(g => g.Key, g => g.Count());

        /// <summary>Report M-03: rebar sets of a part with leg faces whose offset type is not FROM_CONCRETE_COVER; the part cover UDAs do not move those faces.</summary>
        private static JArray FixedLegFaces(TSM.Part pt)
        {
            var r = new JArray();
            foreach (var s in TeklaQuery.Each(pt.GetReinforcements()).OfType<TSM.SingleRebar>().Select(b => b.GetRebarSet()).Where(x => x != null).GroupBy(Guid).Select(g => g.First()))
            {
                if (!s.Select()) continue;
                var faces = new JArray(s.LegFaces.Select((f, i) => (f, i)).Where(x => x.f.OffsetType != TSM.RebarLegFace.OffsetTypeEnum.FROM_CONCRETE_COVER)
                                     .Select(x => new JObject { ["index"] = x.i, ["offset_type"] = x.f.OffsetType.ToString().ToLowerInvariant(), ["additional_offset_mm"] = x.f.AdditonalOffset }));
                if (faces.Count > 0) r.Add(new JObject { ["guid"] = Guid(s), ["leg_faces"] = faces });
            }
            return r;
        }

        private JObject SetRebarSetCovers(TSM.Model m, JObject p, bool apply)
        {
            (string cs, Dictionary<string, double> covers) req;
            try { req = RebarCovers.Parse(p); } catch (ArgumentException e) { throw Invalid(e.Message); }
            var (found, missing) = TeklaQuery.Fetch(m, p["part_guids"] ?? throw Invalid("part_guids is required."));
            if (missing.Count > 0) throw Invalid("Objects not found: " + string.Join(", ", missing.Take(20)));
            if (found.Count == 0 || found.Count > MaxObjects) throw Invalid("part_guids must contain 1-" + MaxObjects + " parts.");
            var bad = found.Where(o => !(o is TSM.Part pt) || !IsConcrete(pt.Material.MaterialString)).Select(Guid).ToList();
            if (bad.Count > 0) throw Invalid("Not concrete parts: " + string.Join(", ", bad.Take(20)));
            var to = new JObject { ["coordinate_system"] = req.cs + " (" + RebarCovers.CoordValue(req.cs) + ")" };
            foreach (var kv in req.covers) to[kv.Key + "_mm"] = kv.Value;
            var rows = new JArray(); int bars = 0, fixedCount = 0;
            foreach (var pt in found.OfType<TSM.Part>())
            {
                var row = TeklaQuery.Brief(pt);
                row["from"] = CoverValues(pt); row["to"] = to.DeepClone();
                int n = TeklaQuery.Each(pt.GetReinforcements()).Count(); row["rebar_objects"] = n; bars += n;
                row["rebar_set_bars"] = JObject.FromObject(SetBarCounts(pt));
                var fixedSets = FixedLegFaces(pt); row["rebar_sets_with_fixed_leg_faces"] = fixedSets; fixedCount += fixedSets.Count;
                rows.Add(row);
            }
            var pv = Preview("Set concrete covers for rebar sets on " + rows.Count + " part(s): " + req.cs + ", " +
                             string.Join(", ", req.covers.Select(kv => kv.Key + " " + kv.Value + " mm")) + ".", new JObject { ["parts"] = rows });
            var w = (JArray)pv["warnings"];
            w.Add("Rebar sets of these parts update at once (spike S19): leg faces with offset type from_concrete_cover take these covers; bar ends follow them for every offset type. " + bars + " rebar object(s) belong to these parts.");
            if (fixedCount > 0) w.Add(fixedCount + " rebar set(s) have leg faces placed from the leg face (offset type from_legface_bar_edge / _center, the default of tekla_create_rebar) or from the previous layer: those faces do NOT move to the new covers (Phase 19 test: leg face cover 50 kept); only the bar ends follow. See rebar_sets_with_fixed_leg_faces per part. To use the part covers, recreate the set with leg_faces[].offset_type from_concrete_cover (tekla_create_rebar) or change its leg faces in Tekla.");
            if (req.cs == "global") w.Add("Global: sides_mm applies to all vertical faces, also the bar ends along the part.");
            w.Add("Tekla drops bars whose centre would be closer to a face than its cover + d/2 (Phase 19 test: sides 55 on a footing whose edge bars were 61 mm from the side faces " +
                  "removed those edge bars, 9 → 7 and 6 → 4 bars). Apply reports the bar count of every rebar set before and after.");
            Warn(pv, rows.Count);
            if (!apply) return pv;

            var mism = new JArray(); var objs = new JArray();
            var countsBefore = found.OfType<TSM.Part>().ToDictionary(Guid, SetBarCounts);
            foreach (var pt in found.OfType<TSM.Part>())
            {
                if (!pt.SetUserProperty(RebarCovers.CoordUda, RebarCovers.CoordValue(req.cs))) mism.Add(Guid(pt) + ": SetUserProperty " + RebarCovers.CoordUda + " returned false");
                foreach (var kv in req.covers)
                    if (!pt.SetUserProperty(RebarCovers.Uda(kv.Key), kv.Value)) mism.Add(Guid(pt) + ": SetUserProperty " + RebarCovers.Uda(kv.Key) + " returned false");
                if (!pt.Modify()) mism.Add(Guid(pt) + ": Modify() returned false");
            }
            m.CommitChanges();
            var changed = new List<string>();
            foreach (var pt in found.OfType<TSM.Part>())
            {
                pt.Select();
                var row = TeklaQuery.Brief(pt); var now = CoverValues(pt); row["covers"] = now; objs.Add(row);
                var after = SetBarCounts(pt); var sets = new JArray();
                foreach (var g in countsBefore[Guid(pt)].Keys.Union(after.Keys))
                {
                    int b0 = countsBefore[Guid(pt)].TryGetValue(g, out var x0) ? x0 : 0, b1 = after.TryGetValue(g, out var x1) ? x1 : 0;
                    sets.Add(new JObject { ["guid"] = g, ["bars_before"] = b0, ["bars_after"] = b1 });
                    if (b0 != b1) changed.Add("rebar set " + g + " of part " + Guid(pt) + ": " + b0 + " → " + b1 + " bars");
                }
                row["rebar_sets"] = sets;
                if ((string)now["coordinate_system"] != (string)to["coordinate_system"]) mism.Add(Guid(pt) + ": coordinate_system read back " + (now["coordinate_system"] ?? "null"));
                foreach (var kv in req.covers)
                {
                    var got = (double?)now[kv.Key + "_mm"];
                    if (got == null || Math.Abs(got.Value - kv.Value) > 0.01) mism.Add(Guid(pt) + ": " + kv.Key + "_mm read back " + (got?.ToString() ?? "null"));
                }
            }
            var res = Applied("Set concrete covers for rebar sets on " + objs.Count + " part(s)." + (changed.Count > 0 ? " " + changed.Count + " rebar set(s) changed their bar count (see warnings)." : ""), found, objs, mism);
            res["warnings"] = new JArray(changed.Select(x => "Tekla changed the bars: " + x + "."));
            return res;
        }
    }
}
