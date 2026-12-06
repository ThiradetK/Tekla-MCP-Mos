using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using TeklaMcp.Tekla;
using S = TeklaMcp.Core.SchemaBuilder;

namespace TeklaMcp.Tools.Query
{
    /// <summary>Phase 2 read-only query tools (PLAN §4 "Query").</summary>
    internal static class QueryTools
    {
        private const string Global = " Coordinates are global, in mm.";

        public static IEnumerable<ITool> Create(TeklaWorker w)
        {
            JObject Paging(int max) => new JObject
            {
                ["offset"] = S.Integer("Items to skip (paging). Default 0.", 0),
                ["limit"] = S.Integer("Max items to return, 1-" + max + ". Default 50.", 1, max)
            };

            yield return new WorkerTool(w, "tekla_find_objects", "Find model objects",
                "Find objects in the open Tekla model by type, profile, material, name, class, phase, user attribute, bounding box or current selection. " +
                "Returns a page of brief rows (guid, id, type, name, profile, material, class, phase, positions) plus the total match count. " +
                "Set include_quantities for weight_kg, length_mm, area_mm2, volume_mm3 per object (slower). Rebar and rebar set rows have father_guid (the part they are in) and bounding_box_mm." + Global,
                S.Object(ObjectFilter.Merge(ObjectFilter.Properties(), ObjectFilter.Merge(Paging(500), new JObject
                {
                    ["include_quantities"] = S.Boolean("Add weight_kg, length_mm, area_mm2, volume_mm3 (and number_of_bars for rebar)."),
                    ["father_part_guids"] = S.Array(S.String("GUID"), "Only the rebar of these parts (1-100): their bars and the rebar sets of those bars; types default [\"rebar_set\"]; add \"rebar\" for the bars. Not with selection or bbox.")
                }))),
                "query",
                a =>
                {
                    var r = ObjectFilter.Merge(ObjectFilter.ToWorker(a), new JObject
                    {
                        ["offset"] = (int?)a["offset"] ?? 0, ["limit"] = (int?)a["limit"] ?? 50,
                        ["include_quantities"] = (bool?)a["include_quantities"] ?? false
                    });
                    if (a["father_part_guids"] != null) { Count(a["father_part_guids"], 1, 100, "father_part_guids"); r["father_part_guids"] = a["father_part_guids"].DeepClone(); }
                    return r;
                },
                r => "Found " + r["total"] + " object(s); returned " + ((JArray)r["items"]).Count + " from offset " + r["offset"] + ".");

            yield return new WorkerTool(w, "tekla_get_objects", "Get object details",
                "Full details for objects by GUID: brief fields, quantities (weight_kg, length_mm, area_mm2, volume_mm3), geometry " +
                "(beam start/end, plate contour, bolt positions, bounding box), all user-defined attributes, and optional report properties." + Global,
                S.Object(new JObject
                {
                    ["guids"] = S.Array(S.String("GUID"), "Object GUIDs (1-100)."),
                    ["report_properties"] = S.Array(S.String("Report property name"), "Extra Tekla report properties to read, e.g. [\"PART_POS\",\"WEIGHT_GROSS\"].")
                }, "guids"),
                "get",
                a => { Count(a["guids"], 1, 100, "guids"); return a; },
                r => "Returned " + ((JArray)r["items"]).Count + " object(s)" + NotFound(r) + ".");

            yield return new WorkerTool(w, "tekla_get_selection", "Get selected objects",
                "List the objects currently selected in the Tekla model view (brief rows, paged)." + Global,
                S.Object(ObjectFilter.Merge(Paging(500), new JObject
                {
                    ["include_quantities"] = S.Boolean("Add weight_kg, length_mm, area_mm2, volume_mm3.")
                })),
                "query",
                a => new JObject
                {
                    ["selection"] = true, ["filter"] = new JObject(),
                    ["offset"] = (int?)a["offset"] ?? 0, ["limit"] = (int?)a["limit"] ?? 50,
                    ["include_quantities"] = (bool?)a["include_quantities"] ?? false
                },
                r => r["total"] + " object(s) selected; returned " + ((JArray)r["items"]).Count + ".");

            yield return new WorkerTool(w, "tekla_select_objects", "Select objects in Tekla",
                "Select objects by GUID in the Tekla model view (replaces the current selection). Changes only the UI selection, not the model.",
                S.Object(new JObject { ["guids"] = S.Array(S.String("GUID"), "Object GUIDs to select (1-1000).") }, "guids"),
                "select",
                a => { Count(a["guids"], 1, 1000, "guids"); return a; },
                r => "Selected " + r["selected"] + " object(s)" + NotFound(r) + ".");

            yield return new WorkerTool(w, "tekla_get_assembly", "Get assembly",
                "Assembly of a part, rebar or assembly GUID: the assembly, its main part, secondary parts (with quantities), sub-assemblies, bolts, welds, " +
                "and the count/weight of reinforcement in its parts." + Global,
                S.Object(new JObject { ["guid"] = S.String("GUID of an assembly, part or rebar.") }, "guid"),
                "assembly", null,
                r => "Assembly " + (r["assembly"]?["assembly_pos"] ?? r["assembly"]?["name"]) + ": main part + " + ((JArray)r["secondaries"]).Count +
                     " secondary part(s), " + ((JArray)r["bolts"]).Count + " bolt group(s), " + ((JArray)r["welds"]).Count + " weld(s).");

            yield return new WorkerTool(w, "tekla_list_grids", "List grids",
                "List grids with their raw coordinate/label strings and every grid plane (label, axis x/y/z, coordinate_mm along that axis)." + Global,
                S.Object(), "grids", null,
                r => ((JArray)r["grids"]).Count + " grid(s), " + r["grids"].Sum(g => ((JArray)g["planes"]).Count) + " grid plane(s).");

            yield return new WorkerTool(w, "tekla_get_workplane", "Get current work plane",
                "Current Tekla work plane (origin in mm and unit axes, expressed in global coordinates) and whether it is the global plane.",
                S.Object(), "workplane", null,
                r => (bool)r["is_global"] ? "Work plane is global." : "Work plane is local; origin " + r["origin_mm"].ToString(Newtonsoft.Json.Formatting.None) + " mm.");

            yield return new WorkerTool(w, "tekla_get_report_properties", "Read report properties",
                "Read any Tekla report properties for objects by GUID (e.g. WEIGHT kg, WEIGHT_GROSS kg, LENGTH mm, AREA mm2, VOLUME mm3, PROFILE, MATERIAL, PART_POS, ASSEMBLY_POS). " +
                "Each value is returned as number or text as Tekla provides it; null when the property is not available for that object. " +
                "A rebar set gives null for many properties (e.g. COG_Z): from_bars then has them from its bars (numbers: bars, min, max, mean, sum; texts: their values); COG_X/Y/Z, which the bars do not have either, are computed from the bar centre lines (computed_mm). from_bars stops after " + TeklaText.MaxFromBarsSeconds + " s in one call; the sets after that get from_bars.skipped.",
                S.Object(new JObject
                {
                    ["guids"] = S.Array(S.String("GUID"), "Object GUIDs (1-500)."),
                    ["names"] = S.Array(S.String("Report property name"), "Property names (1-30).")
                }, "guids", "names"),
                "report_properties",
                a => { Count(a["guids"], 1, 500, "guids"); Count(a["names"], 1, 30, "names"); return a; },
                r => "Read properties for " + ((JArray)r["items"]).Count + " object(s)" + NotFound(r) + ".");

            yield return new WorkerTool(w, "tekla_get_rebar_details", "Get rebar details",
                "Details of a rebar set (properties, leg faces with measured cover, guidelines and spacing, modifiers, additions, totals of the generated bars), " +
                "a rebar modifier, a rebar set addition, or a single rebar / rebar group (quantities, owning set, bar geometry). " +
                "Set include_bar_geometry for bar polylines (paged by bar_limit). Give guid (one object) or guids (1-100: items + not_found; an object of another type gets an error row)." + Global,
                S.Object(new JObject
                {
                    ["guid"] = S.String("GUID of a rebar set, rebar modifier, rebar set addition or rebar."),
                    ["guids"] = S.Array(S.String("GUID"), "Several GUIDs (1-100) instead of guid."),
                    ["include_bar_geometry"] = S.Boolean("Add bar polylines (points_mm, diameter_mm) for a set. Default false."),
                    ["bar_limit"] = S.Integer("Max bar polylines per object, 1-500. Default 50.", 1, 500)
                }),
                "rebar_details",
                a =>
                {
                    if ((a["guid"] == null) == (a["guids"] == null)) throw new TeklaException("invalid_arguments", "Give guid or guids (not both).");
                    if (a["guids"] != null) Count(a["guids"], 1, 100, "guids");
                    return a;
                },
                r => r["items"] is JArray items ? "Returned " + items.Count + " rebar object(s)" + NotFound(r) + "."
                   : r["type"] + " " + r["guid"] + (r["bars"] != null ? ": " + r["bars"]["number_of_bars"] + " bar(s), " + r["bars"]["weight_kg"] + " kg." : "."));

            yield return new WorkerTool(w, "tekla_check_rebar", "Check reinforcement",
                "Check bars of parts, rebar sets or rebars against their part's solid: cover below min_cover_mm (your value), bars crossing the part surface, bars outside the part, " +
                "invalid geometry. Cover = smallest distance from the bar centre line to a part face minus the bar radius (openings in faces are not surface). Bars continuing into other parts are listed separately. Max " + TeklaRebar.MaxCheckBars + " rebar objects per call." + Global,
                S.Object(ObjectFilter.Merge(new JObject
                {
                    ["guids"] = S.Array(S.String("GUID"), "Parts, rebar sets or rebars (1-500)."),
                    ["min_cover_mm"] = S.Number("Minimum cover to check against, mm.", 0),
                    ["min_cover_top_mm"] = S.Number("Minimum cover to the top faces of the part (outward normal z > 0.7), mm; instead of min_cover_mm there. With any min_cover_<direction>_mm each bar gets cover_by_direction_mm (top, bottom, side) and below_min_at.", 0),
                    ["min_cover_bottom_mm"] = S.Number("Minimum cover to the bottom faces (normal z < -0.7), mm.", 0),
                    ["min_cover_side_mm"] = S.Number("Minimum cover to the other (side and end) faces, mm.", 0),
                    ["issues_only"] = S.Boolean("Return only bars with issues. Default true."),
                    ["extensions_are_issues"] = S.Boolean("Default false: a bar that continues into another part (starter bar, lap) is listed in extends_into_parts, not as an issue. true = report it as crosses_part_surface / outside_part.")
                }, Paging(500)), "guids", "min_cover_mm"),
                "check_rebar",
                a => { Count(a["guids"], 1, 500, "guids"); return a; },
                r => "Checked " + r["checked_rebar_objects"] + " rebar object(s): " + string.Join(", ", ((JObject)r["issue_counts"]).Properties().Select(x => x.Value + " " + x.Name)) + ".");

            yield return new WorkerTool(w, "tekla_get_part_features", "Get part features",
                "Cuts (part and plane), fittings, edge chamfers and weld preps on a part, its volume, and its contour points with corner chamfers (plates, polybeams)." + Global,
                S.Object(ObjectFilter.Merge(new JObject { ["guid"] = S.String("Part GUID.") }, Paging(500)), "guid"),
                "part_features", null,
                r => r["total"] + " feature(s) on " + r["part"]["guid"] + "; volume " + r["volume_mm3"] + " mm3.");

            yield return new WorkerTool(w, "tekla_get_component", "Get component",
                "A component (connection, detail, seam, custom component): number, status, primary/secondary parts or reference point, child objects (paged) " +
                "and the attribute values that are set. The Open API cannot list attribute names, so names come from an attribute file (default standard)." + Global,
                S.Object(ObjectFilter.Merge(new JObject
                {
                    ["guid"] = S.String("Component GUID."),
                    ["attributes_file"] = S.String("Attribute file whose names are read (without extension). Default standard.")
                }, Paging(500)), "guid"),
                "component", null,
                r => r["kind"] + " " + r["number"] + " (" + r["catalog_name"] + "): status " + r["status"] + ", " + r["children_total"] + " child object(s).");

            yield return new WorkerTool(w, "tekla_get_project_info", "Get project information",
                "Project information of the open model (name, project_number, builder, object, address, designer, description, dates, info1/2, location, town, region, country, postal code/box) and its user-defined string attributes.",
                S.Object(), "project_info", null,
                r => "Project " + r["name"] + " (" + r["project_number"] + ").");

            yield return new WorkerTool(w, "tekla_list_catalog", "List catalog items",
                "List profiles, materials, bolts or rebar sizes available in the current Tekla environment (SE_Asia), with wildcard name filter and paging. " +
                "Use it to check a profile/material name before creating objects.",
                S.Object(ObjectFilter.Merge(new JObject
                {
                    ["kind"] = S.String("Catalog to list (mesh = rebar mesh catalog; component = connections, details, components with number, type and attribute files).", new[] { "profile", "material", "bolt", "rebar", "mesh", "component" }),
                    ["filter"] = S.String("Name filter with * and ? wildcards (e.g. \"WF400*\", \"SS*\").")
                }, Paging(1000)), "kind"),
                "catalog",
                a => new JObject { ["kind"] = a["kind"], ["filter"] = a["filter"], ["offset"] = (int?)a["offset"] ?? 0, ["limit"] = (int?)a["limit"] ?? 50 },
                r => r["total"] + " " + r["kind"] + " item(s) match; returned " + ((JArray)r["items"]).Count + ".");
        }

        internal static void Count(JToken arr, int min, int max, string name)
        {
            int n = (arr as JArray)?.Count ?? 0;
            if (n < min || n > max) throw new TeklaException("invalid_arguments", name + " must contain " + min + "-" + max + " items (got " + n + ").");
        }

        private static string NotFound(JObject r) => ((JArray)r["not_found"]).Count > 0 ? "; not found: " + ObjectFilter.Guids(r["not_found"]) : "";
    }
}
