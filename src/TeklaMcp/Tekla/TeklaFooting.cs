using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using T3D = Tekla.Structures.Geometry3d;
using TSM = Tekla.Structures.Model;
using W = TeklaMcp.Tekla.TeklaWrite;

namespace TeklaMcp.Tekla
{
    /// <summary>C1 (Phase 19): footing U bars = 4 rebar sets (CreateSet) + 8 end detail modifiers (CreateModifier). Geometry in Core/FootingRebar.</summary>
    internal sealed partial class TeklaRebar
    {
        public const int MaxFootings = 50;

        /// <summary>Speed-up report item 4: father_part_guids = the same footing rebar in several footings, all checked before anything is created.</summary>
        public JObject CreateFooting(TSM.Model m, JObject p, bool apply)
        {
            if (p["father_part_guids"] == null) return Footing(m, p, apply);
            if (p["father_part_guid"] != null) throw W.Invalid("give father_part_guid or father_part_guids, not both.");
            var guids = (p["father_part_guids"] as JArray)?.Values<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList() ?? new List<string>();
            if (guids.Count == 0 || guids.Count > MaxFootings) throw W.Invalid("father_part_guids must contain 1-" + MaxFootings + " part GUIDs.");
            JObject One(string g) { var q = (JObject)p.DeepClone(); q.Remove("father_part_guids"); q["father_part_guid"] = g; return q; }
            var previews = guids.Select(g =>
            {
                try { return Footing(m, One(g), false); }
                catch (TeklaException e) when (e.Code == "invalid_arguments") { throw W.Invalid("footing " + g + ": " + e.Message + " Nothing was created."); }
            }).ToList();
            var warnings = new JArray(previews.SelectMany((x, i) => ((JArray)x["warnings"]).Select(w => (w: (string)w, g: guids[i])))
                .GroupBy(x => x.w).Select(x => x.Key + (x.Count() == guids.Count ? " (all footings)" : " (footing(s) " + string.Join(", ", x.Select(y => y.g)) + ")")));
            if (!apply)
            {
                var footings = new JArray(previews.Select(x => { var f = (JObject)x.DeepClone(); f.Remove("summary"); f.Remove("applied"); f.Remove("warnings"); return f; }));
                var pv = W.Preview("Create footing U bars in " + guids.Count + " footing(s): " + guids.Count * 4 + " rebar sets and " + guids.Count * 8 + " end detail modifiers.",
                                   new JObject { ["father_part_guids"] = new JArray(guids), ["footings"] = footings });
                foreach (var w in warnings) ((JArray)pv["warnings"]).Add(w);
                return pv;
            }

            var created = new JArray(); var objects = new JArray(); var mism = new JArray(); var done = new JArray(); string stopped = null;
            foreach (var g in guids)
            {
                JObject r;
                try { r = Footing(m, One(g), true); }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    stopped = g + ": " + e.Message; mism.Add("footing " + stopped);
                    done.Add(new JObject { ["father_part_guid"] = g, ["created"] = 0, ["ok"] = false }); break;
                }
                foreach (var a in (JArray)r["affected"]) created.Add(a);
                foreach (var o in ((JArray)r["objects"]).OfType<JObject>()) { o["father_part_guid"] = g; objects.Add(o); }
                var bad = (JArray)r["verification"]["mismatches"];
                foreach (var x in bad) mism.Add("footing " + g + ": " + x);
                done.Add(new JObject { ["father_part_guid"] = g, ["created"] = ((JArray)r["affected"]).Count, ["ok"] = bad.Count == 0 });
                // a footing with a mismatch stops the rest: they would get the same rebar
                if (bad.Count > 0) { stopped = g + " (read-back mismatch)"; break; }
            }
            var notDone = new JArray(guids.Skip(done.Count));
            return new JObject
            {
                ["summary"] = (stopped == null ? "Created footing U bars in " + done.Count + " footing(s)." : "STOPPED at footing " + stopped + "; " + done.Count + " footing(s) tried, " + notDone.Count + " not done, " + created.Count + " object(s) created.") +
                              (mism.Count == 0 ? " Read-back matches the request." : " READ-BACK MISMATCH: " + mism.Count + " issue(s)."),
                ["applied"] = true, ["affected"] = created, ["objects"] = objects, ["warnings"] = warnings, ["footings"] = done, ["not_done"] = notDone,
                ["verification"] = new JObject { ["ok"] = mism.Count == 0, ["mismatches"] = mism }
            };
        }

        /// <summary>Report M-02: parts standing on the footing's top face (pedestal, column). Tekla can put a top set on the wrong side of its leg face there.</summary>
        private static IEnumerable<string> OnTop(TSM.Model m, TSM.Part father, FootingRebar.Box b)
        {
            var en = m.GetModelObjectSelector().GetObjectsByBoundingBox(new T3D.Point(b.X0 + 1, b.Y0 + 1, b.Zt - 1), new T3D.Point(b.X1 - 1, b.Y1 - 1, b.Zt + 1));
            var names = new List<string>();
            foreach (var part in TeklaQuery.Each(en).OfType<TSM.Part>())
            {
                if (part.Identifier.GUID == father.Identifier.GUID) continue;
                var s = part.GetSolid();
                if (!FootingRebar.StandsOnTop(s.MinimumPoint.Z, s.MaximumPoint.Z, b.Zt) || s.MaximumPoint.X <= b.X0 || s.MinimumPoint.X >= b.X1 || s.MaximumPoint.Y <= b.Y0 || s.MinimumPoint.Y >= b.Y1) continue;
                names.Add(part.Name + " " + part.Identifier.GUID);
            }
            if (names.Count > 0)
                yield return "part(s) standing on or set into the top face: " + string.Join(", ", names) + ". With a part on the top face Tekla put one top set on the outer side of its leg face (above the footing; Rebar-from-MCP 2026-12-05). " +
                             "Apply checks every set and flips the leg face side when no bar is inside the footing. Starter bars of the pedestal are not created.";
        }

        private JObject Footing(TSM.Model m, JObject p, bool apply)
        {
            var father = W.Part(m, (string)p["father_part_guid"], "father_part_guid");
            if (!_query.IsConcrete(father.Material.MaterialString)) throw W.Invalid("father_part_guid must be a concrete part (material " + father.Material.MaterialString + ").");
            var cat = Catalog((string)p["grade"], (string)p["size"], (string)p["usage"]);
            double d = (double)cat["actual_diameter_mm"], catR = (double)cat["bend_radius_mm"];
            double c = (double?)p["cover_mm"] is double cv && cv >= 0 ? cv : throw W.Invalid("cover_mm is required (mm, 0 or more).");
            double radius = Pos(p, "hook_radius_mm", "params"), inset = Pos(p, "modifier_inset_mm", "params"), spacing = Pos(p, "spacing_mm", "params");
            string spacingType = Choice((string)p["spacing_type"] ?? "target", "spacing_type", "exact", "target");
            string dir = Choice((string)p["outer_direction"], "outer_direction", "x", "y");

            var sf = SolidFaces(father.GetSolid());
            // shortcut: axis-aligned boxes only (footings as modelled in Rebar-from-MCP); rotated or stepped footings need their own contours.
            if (sf.faces.Count != 6 || sf.holes.Any(h => h.Count > 0) || sf.normals.Any(n => n.Count(v => Math.Abs(v) > 0.9999) != 1))
                throw W.Invalid("father_part_guid must be a box-shaped part with faces square to the global axes (found " + sf.faces.Count + " faces).");
            var v = sf.faces.SelectMany(f => f).ToList();
            var box = new FootingRebar.Box { X0 = v.Min(q => q[0]), X1 = v.Max(q => q[0]), Y0 = v.Min(q => q[1]), Y1 = v.Max(q => q[1]), Zb = v.Min(q => q[2]), Zt = v.Max(q => q[2]) };
            List<FootingRebar.Layer> layers;
            try { layers = FootingRebar.Plan(box, c, d, radius, dir, inset); } catch (ArgumentException e) { throw W.Invalid(e.Message); }

            var warnings = new JArray(FootingRebar.Warnings(box, layers, c, d, radius));
            foreach (var w in OnTop(m, father, box)) warnings.Add(w);
            if (p["min_hook_length_mm"] != null) foreach (var w in FootingRebar.ShortHooks(layers, Pos(p, "min_hook_length_mm", "params"))) warnings.Add(w);
            if (Math.Abs(radius - catR) > 0.01)
                warnings.Add("hook_radius_mm " + radius + " differs from the catalog bend radius " + catR + " mm (" + cat["usage"] + " row of " + cat["grade"] + " " + cat["size"] +
                             "). Spike S18: hooks on both ends with another radius give shape 99 (no DIM_A/B/C in schedules); the catalog radius gives shape 21.");
            var steps = new List<(FootingRebar.Layer layer, JObject set, JObject[] mods)>();
            foreach (var l in layers)
            {
                var sp = new JObject
                {
                    ["father_part_guid"] = W.Guid(father), ["grade"] = p["grade"], ["size"] = p["size"], ["usage"] = p["usage"], ["name"] = p["name"], ["class"] = p["class"],
                    ["leg_faces"] = new JArray(new JObject { ["contour_mm"] = FootingRebar.P(l.Contour), ["cover_mm"] = l.Cover }),
                    ["guidelines"] = new JArray(new JObject
                    {
                        ["curve_mm"] = FootingRebar.P(l.Guideline), ["start_offset_mm"] = 0, ["end_offset_mm"] = 0,
                        ["zones"] = new JArray(new JObject { ["spacing_mm"] = spacing, ["spacing_type"] = spacingType, ["length"] = 100, ["length_type"] = "relative" })
                    }),
                    ["_required_cover_mm"] = c
                };
                var hook = new JObject { ["shape"] = "custom_hook", ["angle_deg"] = 90, ["radius_mm"] = radius, ["length_mm"] = Math.Round(l.HookLength, 3) };
                var mods = l.Modifiers.Select(cu => new JObject { ["curve_mm"] = FootingRebar.P(cu), ["hook"] = hook.DeepClone(), ["_required_cover_mm"] = c }).ToArray();
                steps.Add((l, sp, mods));
            }

            var rows = new JArray();
            foreach (var (l, sp, mods) in steps)
            {
                var pv = CreateSet(m, sp, false);
                foreach (var w in (JArray)pv["warnings"]) if (!warnings.Any(x => (string)x == (string)w)) warnings.Add(w);
                rows.Add(new JObject
                {
                    ["layer"] = l.Name, ["bar_direction"] = l.Direction, ["cover_mm"] = l.Cover, ["centre_z_mm"] = Math.Round(l.CentreZ, 1), ["hook_length_mm"] = Math.Round(l.HookLength, 1),
                    ["leg_faces"] = pv["leg_faces"], ["guidelines"] = pv["guidelines"], ["spacing_prediction"] = pv["spacing_prediction"],
                    ["end_detail_modifiers"] = new JArray(mods.Select(x => new JObject { ["curve_mm"] = x["curve_mm"], ["hook"] = x["hook"] }))
                });
            }
            var planned = new JObject
            {
                ["type"] = "footing U bars (4 RebarSet + 8 RebarEndDetailModifier)", ["father_part_guid"] = W.Guid(father),
                ["part_box_mm"] = new JObject { ["x"] = new JArray(box.X0, box.X1), ["y"] = new JArray(box.Y0, box.Y1), ["z"] = new JArray(box.Zb, box.Zt) },
                ["grade"] = cat["grade"], ["size"] = cat["size"], ["actual_diameter_mm"] = d, ["set_bend_radius_mm"] = catR, ["hook_radius_mm"] = radius,
                ["cover_mm"] = c, ["outer_direction"] = dir, ["modifier_inset_mm"] = inset, ["layers"] = rows,
                ["method"] = "Outer layer cover c, inner c + d. Leg face on the bottom/top surface; contour along the bars = surface ± (c + d/2), across = the full part. Guideline from surface + (c + d/2) " +
                             "to surface − (c + d/2), offsets 0. custom_hook +90° with radius R at both ends; modifier lines on the surface plane, modifier_inset_mm from the bar ends. Hook length bottom = (Zt − c) − (z + R + d/2), " +
                             "top = (z − R − d/2) − (Zb + c), z = layer centre, d = actual diameter. After apply every bar is checked for cover ≥ c."
            };
            string what = "footing U bars " + cat["grade"] + " " + cat["size"] + " (4 rebar sets, 8 end detail modifiers)";
            if (!apply)
            {
                var pv = W.Preview("Create " + what + " in part " + W.Guid(father) + ".", planned);
                foreach (var w in warnings) ((JArray)pv["warnings"]).Add(w);
                return pv;
            }

            var created = new JArray(); var objects = new JArray(); var mism = new JArray(); string stopped = null;
            foreach (var (l, sp, mods) in steps)
            {
                string at = l.Name;
                try
                {
                    var r = CreateSet(m, sp, true);
                    string guid = (string)r["affected"][0]; created.Add(guid);
                    var row = (JObject)r["objects"][0]; row["layer"] = l.Name; objects.Add(row);
                    foreach (var x in (JArray)r["verification"]["mismatches"]) mism.Add(l.Name + " set: " + x);
                    for (int i = 0; i < mods.Length; i++)
                    {
                        at = l.Name + " modifier " + (i + 1);
                        mods[i]["rebar_set_guid"] = guid;
                        var rm = CreateModifier(m, mods[i], true, "end_detail");
                        created.Add(rm["affected"][0]);
                        var mrow = (JObject)rm["objects"][0]; mrow["layer"] = l.Name; objects.Add(mrow);
                        foreach (var x in (JArray)rm["verification"]["mismatches"]) mism.Add(at + ": " + x);
                    }
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    stopped = at + ": " + e.Message;
                    mism.Add("stopped at " + stopped + ". Objects created before this step stay in the model (listed in affected).");
                    break;
                }
            }
            return new JObject
            {
                ["summary"] = (stopped == null ? "Created " + what + "." : "STOPPED at " + stopped + "; " + created.Count + " object(s) were created.") +
                              (mism.Count == 0 ? " Read-back matches the request." : " READ-BACK MISMATCH: " + mism.Count + " issue(s)."),
                ["applied"] = true, ["affected"] = created, ["objects"] = objects, ["warnings"] = warnings,
                ["verification"] = new JObject { ["ok"] = mism.Count == 0, ["mismatches"] = mism }
            };
        }
    }
}
