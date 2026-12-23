using System;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using TeklaMcp.Tekla;
using S = TeklaMcp.Core.SchemaBuilder;

namespace TeklaMcp.Tools.Modify
{
    /// <summary>WRITE/DESTRUCTIVE tool backed by the worker "write" op. The SafetyGate calls Preview or Apply.</summary>
    internal sealed class WorkerWriteTool : IWriteTool, IConditionalDestructive
    {
        private readonly TeklaWorker _worker;
        private readonly string _action;
        private readonly Func<JObject, JObject> _map;
        private readonly Func<JObject, TimeSpan?> _timeout;
        private readonly Func<JObject, bool> _destroys;

        /// <param name="timeout">Time limit for one call from its arguments (null = the settings timeout), for tools whose work grows with the request.</param>
        public WorkerWriteTool(TeklaWorker worker, string name, string title, string description, ToolLevel level,
                               JObject properties, string[] required, string action, Func<JObject, JObject> map = null, Func<JObject, TimeSpan?> timeout = null,
                               Func<JObject, bool> destroys = null)
        {
            _destroys = destroys;
            _worker = worker; Name = name; Title = title; Level = level; _action = action; _map = map ?? (a => a); _timeout = timeout ?? (a => null);
            Description = description + (level != ToolLevel.Destructive ? WriteTools.OneStep
                : (destroys == null ? " Deleting" : " Applies at once unless it deletes; a delete") + WriteTools.TwoStep + " The preview lists every object that will be deleted.");
            InputSchema = S.ForWrite(properties, required);
        }

        public string Name { get; }
        public string Title { get; }
        public string Description { get; }
        public ToolLevel Level { get; }
        public JObject InputSchema { get; }

        public bool Destroys(JObject args) => _destroys == null || _destroys(args);

        public ToolResult Preview(JObject args) => Run(args, "preview");
        public ToolResult Apply(JObject args) => Run(args, "apply");

        private ToolResult Run(JObject args, string mode)
        {
            var p = (JObject)args.DeepClone();
            p.Remove(S.ModeProperty); p.Remove(S.TokenProperty);
            var req = new JObject { ["action"] = _action, ["mode"] = mode, ["params"] = _map(p) };
            // A model-changing call must never be re-sent automatically after a worker restart.
            JObject r = _worker.Call("write", req, retryOnReset: mode != "apply", timeout: _timeout(p));
            return ToolResult.Ok((string)r["summary"] ?? _action, r);
        }
    }

    /// <summary>Phase 3 tools (PLAN §4 "Create" / "Modify" + tekla_save_model).</summary>
    internal static class WriteTools
    {
        /// <summary>Tools allowed as steps of tekla_batch_execute (D15: model write tools; not work plane or save).</summary>
        public static readonly string[] BatchStepNames =
        {
            "tekla_create_beam", "tekla_create_column", "tekla_create_plate", "tekla_create_bolts", "tekla_create_weld", "tekla_create_rebar",
            "tekla_create_rebar_end_detail", "tekla_create_rebar_splitter", "tekla_create_rebar_property_modifier", "tekla_create_rebar_set_addition",
            "tekla_create_rebar_mesh", "tekla_create_rebar_splice", "tekla_create_polybeam", "tekla_create_cut", "tekla_create_fitting", "tekla_create_edge_chamfer", "tekla_remove_from_assembly", "tekla_create_component", "tekla_transform_objects", "tekla_create_grid", "tekla_create_assembly", "tekla_add_to_assembly", "tekla_modify_objects", "tekla_move_objects",
            "tekla_copy_objects", "tekla_delete_objects"
        };

        public static IEnumerable<IWriteTool> BatchSteps(IEnumerable<ITool> tools) => tools.OfType<IWriteTool>().Where(t => BatchStepNames.Contains(t.Name));

        public const string OneStep = " Applies in one call (omit mode); mode=\"preview\" is an optional dry run. " +
                                      "Objects are committed and read back; 'verification' reports any mismatch. Global coordinates in mm; there is no undo.";

        public const string TwoStep = " takes two calls: the first returns the planned change and a confirm_token (nothing changes); show it to the user, " +
                                      "then call again with identical arguments, mode=\"apply\" and the confirm_token ONLY after the user explicitly approves. " +
                                      "Global coordinates in mm; there is no undo.";

        private static JObject Pt(string d) => S.Array(S.Number("mm"), d + " [x, y, z] in global mm.");
        private static JObject Guids(string d) => S.Array(S.String("GUID"), d);

        private static JObject Position() => S.Object(new JObject
        {
            ["plane"] = S.String("On-plane position.", new[] { "middle", "left", "right" }),
            ["plane_offset_mm"] = S.Number("On-plane offset, mm."),
            ["rotation"] = S.String("Rotation.", new[] { "front", "top", "back", "below" }),
            ["rotation_offset_deg"] = S.Number("Rotation offset, degrees."),
            ["depth"] = S.String("Depth position.", new[] { "middle", "front", "behind" }),
            ["depth_offset_mm"] = S.Number("Depth offset, mm.")
        });

        private static JObject Uda() => S.Array(S.Object(new JObject
        {
            ["name"] = S.String("User-defined attribute name."),
            ["value"] = S.String("Value as text."),
            ["type"] = S.String("Value type. Default string.", new[] { "string", "double", "integer" })
        }, "name", "value"), "User-defined attributes to set.");

        private static JObject Points(string d) => S.Array(S.Array(S.Number("mm"), "[x, y, z]"), d);

        private static JObject ComponentAttributes(string d) => S.Array(S.Object(new JObject
        {
            ["name"] = S.String("Attribute name as in the attribute file (e.g. \"tpl1\")."),
            ["value"] = S.String("Value as text."),
            ["type"] = S.String("Value type. Default: the type in the attribute file.", new[] { "string", "double", "integer" })
        }, "name", "value"), d);

        /// <summary>Leg faces of a rebar set or addition. Cover is the caller's value (no standard values in code).</summary>
        private static JObject LegFaces() => S.Array(S.Object(new JObject
        {
            ["contour_mm"] = Points("Flat polygon (3-99 points, global mm) on the concrete surface the bar legs follow."),
            ["cover_mm"] = S.Number("Cover from this face to the bar surface, mm. from_legface_bar_edge (default): required; measured from the generated bars after apply and corrected. " +
                                    "from_concrete_cover: optional check value only (default: the predicted cover).", 0),
            ["offset_type"] = S.String("from_legface_bar_edge (default): the leg sits at cover_mm and keeps it. from_concrete_cover: the leg follows the part's concrete covers " +
                                       "(tekla_set_rebar_set_covers) + additional_offset_mm, as Tekla's dialog does; a later change of the part covers moves it. Preview predicts the cover for global part covers " +
                                       "(top / bottom / sides; Tekla's own 25 mm without them); local covers are not predicted.", new[] { "from_legface_bar_edge", "from_concrete_cover" }),
            ["additional_offset_mm"] = S.Number("from_concrete_cover only: added to the part cover, mm. Default 0."),
            ["reversed"] = S.Boolean("Reverse the face side (Tekla RebarLegFace.Reversed). Default false.")
        }, "contour_mm"), "Leg faces (1-" + TeklaRebar.MaxLegFaces + "), in bar order. A closed stirrup is 4 faces around the section with close_shape false.");

        private static JObject Guidelines() => S.Array(S.Object(new JObject
        {
            ["curve_mm"] = Points("Line along which the bars are distributed (2-99 points, global mm)."),
            ["start_offset_mm"] = S.Number("Offset of the first bar from the start of the guideline, mm."),
            ["end_offset_mm"] = S.Number("Offset of the last bar from the end of the guideline, mm."),
            ["start_offset_type"] = S.String("Default exact.", new[] { "exact", "minimum" }),
            ["end_offset_type"] = S.String("Default exact.", new[] { "exact", "minimum" }),
            ["zones"] = S.Array(S.Object(new JObject
            {
                ["spacing_mm"] = S.Number("Bar spacing, mm.", 0.1),
                ["spacing_type"] = S.String("exact or target spacing.", new[] { "exact", "target" }),
                ["length"] = S.Number("Zone length: mm (absolute) or percent of the guideline (relative).", 0.001),
                ["length_type"] = S.String("absolute (mm) or relative (%).", new[] { "absolute", "relative" }),
                ["number_of_spaces"] = S.Integer("Number of spaces in the zone (optional).", 1),
                ["number_of_spaces_type"] = S.String("Required with number_of_spaces.", new[] { "exact", "target" })
            }, "spacing_mm", "spacing_type", "length", "length_type"), "Spacing zones (1-" + TeklaRebar.MaxZones + ") along the guideline.")
        }, "curve_mm", "start_offset_mm", "end_offset_mm", "zones"), "Guidelines (1-" + TeklaRebar.MaxGuidelines + ").");

        private static JObject ModifierBase(JObject extra)
        {
            var p = new JObject
            {
                ["rebar_set_guid"] = S.String("Rebar set GUID."),
                ["curve_mm"] = Points("Modifier line (2-99 points, global mm). Bars it crosses are affected."),
                ["bars_affected"] = S.String("Default all_bars.", new[] { "all_bars", "every_second_bar", "every_third_bar", "every_fourth_bar" }),
                ["first_affected_bar"] = S.Integer("First affected bar (Tekla FirstAffectedBar).", 0)
            };
            foreach (var x in extra.Properties()) p[x.Name] = x.Value;
            return p;
        }

        internal static JObject HookSchema(string d) => S.Object(new JObject
        {
            ["shape"] = S.String("Hook shape. Standard shapes use Tekla's own dimensions.", new[] { "no_hook", "hook_90_degrees", "hook_135_degrees", "hook_180_degrees", "custom_hook" }),
            ["angle_deg"] = S.Number("custom_hook only: angle, degrees."), ["radius_mm"] = S.Number("custom_hook only: bend radius, mm.", 0.1), ["length_mm"] = S.Number("custom_hook only: straight length, mm.", 0.1)
        }, "shape");

        private static JObject EndOffset(string d) => S.Object(new JObject
        {
            ["type"] = S.String("cover_thickness or leg_length.", new[] { "cover_thickness", "leg_length" }), ["value_mm"] = S.Number("Value, mm.")
        }, "type", "value_mm");

        private static JObject Cranking(bool splitter)
        {
            var p = new JObject
            {
                ["cranking_type"] = S.String("Cranking type.", new[] { "custom", "standard" }),
                ["cranked_length_type"] = S.String("How the cranked length is given.", new[] { "diagonal_ratio", "diagonal_distance", "horizontal_ratio", "horizontal_distance" }),
                ["cranked_distance_mm"] = S.Number("Cranked distance, mm."), ["cranked_offset_mm"] = S.Number("Cranked offset, mm."),
                ["cranked_ratio"] = S.Number("Cranked ratio."), ["crank_straight_length_mm"] = S.Number("Straight length, mm."), ["crank_rotation_deg"] = S.Number("Rotation, degrees.")
            };
            if (splitter) p["crank_side"] = S.String("Crank side.", new[] { "left", "right" });
            return S.Object(p, "cranking_type");
        }

        private static JObject Merge(JObject a, JObject b) { var r = (JObject)a.DeepClone(); foreach (var x in b.Properties()) r[x.Name] = x.Value.DeepClone(); return r; }

        private static JObject ContourPoints(string d) => S.Array(S.Object(new JObject
        {
            ["point_mm"] = Pt("Point"),
            ["chamfer"] = S.Object(new JObject
            {
                ["type"] = S.String("Chamfer type.", new[] { "none", "line", "rounding", "arc", "arc_point", "square", "square_parallel", "line_and_arc" }),
                ["x_mm"] = S.Number("Chamfer dimension, mm."), ["y_mm"] = S.Number("Second dimension, mm."),
                ["dz1_mm"] = S.Number("DZ1, mm."), ["dz2_mm"] = S.Number("DZ2, mm.")
            }, "type")
        }, "point_mm"), d);

        private static JObject PlaneProps(JObject extra)
        {
            var p = new JObject
            {
                ["father_part_guid"] = S.String("Part GUID."),
                ["plane_origin_mm"] = Pt("Point on the plane"), ["plane_axis_x"] = Pt("First direction in the plane"), ["plane_axis_y"] = Pt("Second direction in the plane")
            };
            foreach (var x in extra.Properties()) p[x.Name] = x.Value;
            return p;
        }

        private static JObject Series(string d) => S.Object(new JObject { ["prefix"] = S.String("Numbering prefix."), ["start_number"] = S.Integer("Start number.", 0) }, "prefix", "start_number");

        /// <summary>Phase 10 part fields (create and modify).</summary>
        private static JObject PartExtras(bool offsets)
        {
            var p = new JObject
            {
                ["cast_unit_type"] = S.String("Cast unit type. Default for a new concrete part: cast_in_place (D17); not set for other materials.", new[] { "precast", "cast_in_place" }),
                ["part_number"] = Series("Part numbering series."), ["assembly_number"] = Series("Assembly numbering series."),
                ["pour_phase"] = S.Integer("Pour phase (concrete).", 0),
                ["phase"] = S.Integer("Model phase number (must exist in the model).", 0)
            };
            if (offsets) { p["start_offset_mm"] = Pt("Start point offset Dx, Dy, Dz"); p["end_offset_mm"] = Pt("End point offset Dx, Dy, Dz"); }
            return p;
        }

        private static JObject PartProps(JObject extra, bool offsets = false)
        {
            var p = new JObject
            {
                ["profile"] = S.String("Profile from the catalog (e.g. \"WF400X200X8X13\") or parametric (e.g. \"500*250\", \"PL20\"). Checked against the SE_Asia catalog."),
                ["material"] = S.String("Material from the catalog (e.g. \"SS400\", \"C40\")."),
                ["name"] = S.String("Part name."),
                ["class"] = S.String("Class number as text (e.g. \"3\")."),
                ["finish"] = S.String("Finish."),
                ["position"] = Position(),
                ["uda"] = Uda()
            };
            foreach (var x in PartExtras(offsets).Properties()) p[x.Name] = x.Value;
            foreach (var x in extra.Properties()) p[x.Name] = x.Value;
            return p;
        }

        public static IEnumerable<ITool> Create(TeklaWorker w, Settings settings = null)
        {
            yield return new WorkerWriteTool(w, "tekla_create_beam", "Create beam",
                "Create a beam between two points.", ToolLevel.Write,
                PartProps(new JObject { ["start_mm"] = Pt("Start point"), ["end_mm"] = Pt("End point") }, offsets: true),
                new[] { "start_mm", "end_mm", "profile", "material" }, "create_beam");

            yield return new WorkerWriteTool(w, "tekla_create_column", "Create column",
                "Create a column from a base point up to a top point (or base + height_mm along global Z). Give profile, or for a vertical rectangular concrete column " +
                "size_x_mm + size_y_mm (sizes along global X and Y, centred on the base point; the tool sets profile and position and checks the solid).", ToolLevel.Write,
                PartProps(new JObject
                {
                    ["base_mm"] = Pt("Base point"), ["top_mm"] = Pt("Top point"), ["height_mm"] = S.Number("Height along +Z, mm (used when top_mm is not given).", 1),
                    ["size_x_mm"] = S.Number("Concrete column size along global X, mm (with size_y_mm, instead of profile and position).", 1),
                    ["size_y_mm"] = S.Number("Concrete column size along global Y, mm (with size_x_mm).", 1)
                }, offsets: true),
                new[] { "base_mm", "material" }, "create_column");

            yield return new WorkerWriteTool(w, "tekla_create_plate", "Create contour plate",
                "Create a contour plate from 3+ corner points (contour_mm, or contour_points with corner chamfers); profile gives the thickness (e.g. \"PL20\").", ToolLevel.Write,
                PartProps(new JObject
                {
                    ["contour_mm"] = S.Array(S.Array(S.Number("mm"), "[x, y, z]"), "Contour points (3-99), global mm."),
                    ["contour_points"] = ContourPoints("Instead of contour_mm: contour points with corner chamfers (3-99).")
                }),
                new[] { "profile", "material" }, "create_plate");

            yield return new WorkerWriteTool(w, "tekla_create_polybeam", "Create polybeam",
                "Create a polybeam (continuous beam along a polyline) from 2-99 contour points; each point may carry a chamfer (line, rounding, arc, ...). " +
                "polybeam_type: beam (default), column, panel, strip_footing.", ToolLevel.Write,
                PartProps(new JObject
                {
                    ["contour_points"] = ContourPoints("Contour points (2-99), global mm."),
                    ["polybeam_type"] = S.String("Default beam.", new[] { "beam", "column", "panel", "strip_footing" })
                }),
                new[] { "contour_points", "profile", "material" }, "create_polybeam");

            yield return new WorkerWriteTool(w, "tekla_create_bolts", "Create bolt group",
                "Create a bolt group connecting parts. kind=array: dist_x_mm/dist_y_mm are spacings (Tekla bolt array); xy_list: one x/y pair per bolt; " +
                "circle: number_of_bolts + diameter_mm. Bolt standard and size are checked against the bolt catalog. Defaults: bolt and nut on, washers off, holes in all parts.",
                ToolLevel.Write, new JObject
                {
                    ["kind"] = S.String("Bolt group type.", new[] { "array", "xy_list", "circle" }),
                    ["part_to_bolt_to_guid"] = S.String("Main part GUID."),
                    ["part_to_be_bolted_guid"] = S.String("Secondary part GUID (default: same as part_to_bolt_to)."),
                    ["first_point_mm"] = Pt("Bolt group first point"), ["second_point_mm"] = Pt("Bolt group second point (direction)"),
                    ["bolt_standard"] = S.String("Bolt standard, e.g. \"8.8XOX\", \"A325N\"."),
                    ["bolt_size_mm"] = S.Number("Bolt diameter, mm (e.g. 20).", 1),
                    ["dist_x_mm"] = S.Array(S.Number("mm"), "array: spacings along the group axis; xy_list: x of each bolt."),
                    ["dist_y_mm"] = S.Array(S.Number("mm"), "array: spacings across; xy_list: y of each bolt."),
                    ["number_of_bolts"] = S.Integer("circle: number of bolts.", 1),
                    ["diameter_mm"] = S.Number("circle: bolt circle diameter, mm.", 1),
                    ["tolerance_mm"] = S.Number("Hole tolerance, mm (Tekla default if omitted).", 0),
                    ["bolt"] = S.Boolean("Create bolt. Default true."), ["nut"] = S.Boolean("Nut. Default true."), ["washers"] = S.Boolean("Washers. Default false.")
                },
                new[] { "kind", "part_to_bolt_to_guid", "first_point_mm", "second_point_mm", "bolt_standard", "bolt_size_mm" }, "create_bolts");

            yield return new WorkerWriteTool(w, "tekla_create_weld", "Create weld",
                "Create a weld between a main part and a secondary part. Weld types: fillet, bevel_groove_single_v_butt, square_groove_square_butt, plug, ... (Tekla WeldTypeEnum names without WELD_TYPE_).",
                ToolLevel.Write, new JObject
                {
                    ["main_part_guid"] = S.String("Main part GUID."), ["secondary_part_guid"] = S.String("Secondary part GUID."),
                    ["size_above_mm"] = S.Number("Weld size above the line, mm.", 0.1), ["type_above"] = S.String("Weld type above. Default fillet."),
                    ["size_below_mm"] = S.Number("Weld size below the line, mm.", 0.1), ["type_below"] = S.String("Weld type below. Default fillet."),
                    ["shop_weld"] = S.Boolean("Shop weld (true) or site weld (false). Default true.")
                },
                new[] { "main_part_guid", "secondary_part_guid", "size_above_mm" }, "create_weld");

            yield return new WorkerWriteTool(w, "tekla_create_rebar", "Create reinforcement",
                "Create reinforcement in a concrete part. kind=set (default): a Tekla rebar set from leg_faces + guidelines; Tekla generates the bars on commit, " +
                "and the cover of each leg face is measured from the bars and corrected to cover_mm (leg faces with offset_type from_concrete_cover follow the part covers instead and are only measured). Bar ends stop at Tekla's own end cover unless end_cover is given (1 leg face). " +
                "After apply every bar is checked against the part solid: signed cover below the requested cover (leg faces, end_cover) or points outside every part = verification ok:false. " +
                "The preview predicts the bar count of a target spacing zone, warns when the real spacing is larger, and warns when stirrup bends do not fit (W < 2R + d). " +
                "kind=single / group: points_mm is the bar shape polygon; a group is distributed from start_mm to end_mm at target spacing_mm. " +
                "Grade + size are checked against the rebar catalog. Cover, spacing, offsets and hooks come only from the caller.",
                ToolLevel.Write, new JObject
                {
                    ["kind"] = S.String("set (default), single or group.", new[] { "set", "single", "group" }),
                    ["leg_faces"] = LegFaces(), ["guidelines"] = Guidelines(),
                    ["layer_order_number"] = S.Integer("set: layer order (1 = outermost). Default 1.", 1),
                    ["close_shape"] = S.Boolean("set: Tekla CloseShape. Default false (spike S9: true breaks a 4-face stirrup)."),
                    ["end_cover"] = S.Object(new JObject
                    {
                        ["start_mm"] = S.Number("Cover at the bar start (the end at the first contour point), mm.", 0),
                        ["end_mm"] = S.Number("Cover at the other bar end, mm.", 0),
                        ["start_type"] = S.String("bar_end (default): cover to the straight bar tip; hook_leg: cover to the surface of a hook leg added later at this end (contour edge = surface − cover − d/2).", new[] { "bar_end", "hook_leg" }),
                        ["end_type"] = S.String("Same as start_type for the other end.", new[] { "bar_end", "hook_leg" })
                    }, "start_mm", "end_mm"),
                    ["father_part_guid"] = S.String("Concrete part GUID that holds the rebar."),
                    ["points_mm"] = S.Array(S.Array(S.Number("mm"), "[x, y, z]"), "single/group: bar shape points (2-99), global mm."),
                    ["grade"] = S.String("Rebar grade, e.g. \"SD40\"."), ["size"] = S.String("Rebar size, e.g. \"16\"."),
                    ["name"] = S.String("Rebar name. Default: from settings.json rebarNameByGradePrefix (the user's grade prefix → name map), else empty. A name with digits gets a warning."), ["class"] = S.Integer("Class number.", 0),
                    ["usage"] = S.String("Catalog row for the bend radius: tie_stirrup (default) or main (e.g. SD40 20: R 40 / R 240).", new[] { "tie_stirrup", "main" }),
                    ["start_mm"] = Pt("group: distribution start point"), ["end_mm"] = Pt("group: distribution end point"),
                    ["spacing_mm"] = S.Number("group: spacing, mm.", 1),
                    ["spacings_mm"] = S.Array(S.Number("mm"), "group: several spacings (e.g. exact_spacings)."),
                    ["spacing_type"] = S.String("group: default target_space.", new[] { "target_space", "exact_spacings", "exact_space_flex_at_start", "exact_space_flex_at_end", "exact_space_flex_at_both", "exact_space_flex_at_middle" }),
                    ["exclude_type"] = S.String("group: bars left out.", new[] { "none", "first", "last", "both" }),
                    ["start_from_plane_offset_mm"] = S.Number("group: from-plane offset at the start, mm."), ["end_from_plane_offset_mm"] = S.Number("group: from-plane offset at the end, mm."),
                    ["start_hook"] = HookSchema("single/group: start hook"), ["end_hook"] = HookSchema("single/group: end hook"),
                    ["start_offset"] = EndOffset("single/group: start offset"), ["end_offset"] = EndOffset("single/group: end offset"),
                    ["on_plane_offsets_mm"] = S.Array(S.Number("mm"), "single/group: on-plane offsets (cover per polygon leg), mm. Default [0]."),
                    ["from_plane_offset_mm"] = S.Number("single/group: from-plane offset, mm."),
                    ["numbering_series"] = Series("single/group: numbering series."), ["uda"] = Uda()
                },
                new[] { "father_part_guid", "grade", "size" }, "create_rebar", a => RebarNames.Apply(a, settings?.RebarNameByGradePrefix));

            yield return new WorkerWriteTool(w, "tekla_create_footing_rebar", "Create footing U bars",
                "Create U bars in a box-shaped concrete footing (faces square to the global axes): bottom and top mats, 2 layers each = 4 rebar sets + 8 end detail modifiers (custom_hook +90° at both bar ends). " +
                "Outer layer cover = cover_mm, inner layer = cover_mm + d (actual diameter); outer_direction gives the bar direction of the outer layers. " +
                "Leg face on the bottom/top surface, contour along the bars = surface ± (c + d/2), across = the full part; guideline from surface + (c + d/2) to surface − (c + d/2), offsets 0. " +
                "Hook lengths: bottom = (Zt − c) − (z + R + d/2), top = (z − R − d/2) − (Zb + c), z = layer centre. The preview lists the expected clashes (top and bottom legs in the same lines, bends on edge bars). " +
                "Cover, R, spacing, modifier inset and outer direction come only from the caller. Apply stops at the first failed step and lists what was created; every bar is checked for cover ≥ cover_mm. " +
                "father_part_guids gives several footings with the same rebar in one call (1-" + TeklaRebar.MaxFootings + "): every footing is checked before anything is created, they are done in order, " +
                "and apply stops at the first footing with a failed step or a read-back mismatch (the footings after it are listed as not done).",
                ToolLevel.Write, new JObject
                {
                    ["father_part_guid"] = S.String("Concrete footing GUID (box-shaped, faces square to the global axes; other materials are refused). Give this or father_part_guids."),
                    ["father_part_guids"] = S.Array(S.String("GUID"), "Several footings, same rebar in each (1-" + TeklaRebar.MaxFootings + "); not with father_part_guid."),
                    ["grade"] = S.String("Rebar grade, e.g. \"SD40\"."), ["size"] = S.String("Rebar size, e.g. \"20\"."),
                    ["usage"] = S.String("Catalog row for the set bend radius: tie_stirrup (default) or main.", new[] { "tie_stirrup", "main" }),
                    ["cover_mm"] = S.Number("Cover c, mm (outer layers c, inner layers c + d; hook leg ends c).", 0),
                    ["outer_direction"] = S.String("Bar direction of the outer layers (bottom and top).", new[] { "x", "y" }),
                    ["spacing_mm"] = S.Number("Bar spacing, mm.", 1),
                    ["spacing_type"] = S.String("Default target (Tekla: n = ceil(L/s − 0.1)).", new[] { "target", "exact" }),
                    ["hook_radius_mm"] = S.Number("Hook bend radius R, mm. The catalog radius gives shape 21; another radius gives shape 99 (spike S18).", 0.1),
                    ["modifier_inset_mm"] = S.Number("Distance of each end detail modifier line from the bar end, mm (on the surface plane).", 0.1),
                    ["min_hook_length_mm"] = S.Number("Optional: preview warns when a layer's hook leg (straight part after the bend) is shorter than this, mm. No default (the value comes from the caller's standard).", 0.1),
                    ["name"] = S.String("Rebar name. Default: from settings.json rebarNameByGradePrefix, else empty."), ["class"] = S.Integer("Class number.", 0)
                },
                new[] { "grade", "size", "cover_mm", "outer_direction", "spacing_mm", "hook_radius_mm", "modifier_inset_mm" }, "create_footing_rebar",
                a => RebarNames.Apply(a, settings?.RebarNameByGradePrefix),
                // one footing took 1.9 s (Phase 19); the settings timeout is kept for a few footings
                a => a["father_part_guids"] is JArray g && g.Count > 5 ? TimeSpan.FromSeconds(30 + 6 * g.Count) : (TimeSpan?)null);

            yield return new WorkerWriteTool(w, "tekla_create_rebar_mesh", "Create rebar mesh",
                "Create a reinforcement mesh in a concrete part. catalog_name = a mesh from the mesh catalog (tekla_list_catalog kind=mesh; grade, sizes and spacings come from it), " +
                "or give grade, longitudinal_size, cross_size, longitudinal_spacing_mm, cross_spacing_mm for a user-defined mesh. start_mm -> end_mm is the longitudinal direction. " +
                "Cover, offsets, overhangs and hooks come only from the caller. After apply the bars are checked to lie inside the part.",
                ToolLevel.Write, new JObject
                {
                    ["father_part_guid"] = S.String("Concrete part GUID."),
                    ["mesh_type"] = S.String("Mesh shape.", new[] { "rectangular", "polygon" }),
                    ["catalog_name"] = S.String("Mesh catalog name (e.g. \"A13\"). Omit for a user-defined mesh."),
                    ["grade"] = S.String("User-defined mesh: grade."), ["longitudinal_size"] = S.String("User-defined: longitudinal bar size."), ["cross_size"] = S.String("User-defined: cross bar size."),
                    ["longitudinal_spacing_mm"] = S.Array(S.Number("mm"), "User-defined: longitudinal spacing(s), mm."), ["cross_spacing_mm"] = S.Array(S.Number("mm"), "User-defined: cross spacing(s), mm."),
                    ["polygon_mm"] = S.Array(S.Array(S.Number("mm"), "[x, y, z]"), "polygon: mesh outline (3-99 points, global mm)."),
                    ["length_mm"] = S.Number("rectangular: length, mm.", 1), ["width_mm"] = S.Number("rectangular: width, mm.", 1),
                    ["start_mm"] = Pt("Longitudinal direction start"), ["end_mm"] = Pt("Longitudinal direction end"),
                    ["cross_bar_location"] = S.String("Cross bars above or below the longitudinal bars.", new[] { "above", "below" }),
                    ["left_overhang_longitudinal_mm"] = S.Number("mm"), ["right_overhang_longitudinal_mm"] = S.Number("mm"),
                    ["left_overhang_cross_mm"] = S.Number("mm"), ["right_overhang_cross_mm"] = S.Number("mm"),
                    ["on_plane_offsets_mm"] = S.Array(S.Number("mm"), "On-plane offsets (edge cover), mm."),
                    ["from_plane_offset_mm"] = S.Number("Offset from the part surface, mm (sign gives the side)."),
                    ["start_offset"] = EndOffset("start offset"), ["end_offset"] = EndOffset("end offset"),
                    ["start_hook"] = HookSchema("start hook (default no_hook)"), ["end_hook"] = HookSchema("end hook (default no_hook)"),
                    ["cut_by_father_part_cuts"] = S.Boolean("Default false."),
                    ["bend_radius_mm"] = S.Number("Bend radius, mm. Default: from the rebar catalog for the mesh grade + longitudinal size; required when that is not in the rebar catalog.", 0.1),
                    ["name"] = S.String("Name."), ["class"] = S.Integer("Class.", 0), ["numbering_series"] = Series("Numbering series.")
                },
                new[] { "father_part_guid", "mesh_type", "start_mm", "end_mm", "cross_bar_location", "left_overhang_longitudinal_mm", "right_overhang_longitudinal_mm",
                        "left_overhang_cross_mm", "right_overhang_cross_mm", "on_plane_offsets_mm", "from_plane_offset_mm", "start_offset", "end_offset" }, "create_rebar_mesh");

            yield return new WorkerWriteTool(w, "tekla_create_rebar_splice", "Create rebar splice",
                "Splice two rebar groups or single rebars (lap, muff or weld). Tekla extends or shortens the bars; the result shows both rebars before and after.",
                ToolLevel.Write, new JObject
                {
                    ["rebar1_guid"] = S.String("First rebar group / single rebar."), ["rebar2_guid"] = S.String("Second rebar group / single rebar."),
                    ["type"] = S.String("Splice type.", new[] { "lap_right", "lap_left", "lap_both", "muff", "weld" }),
                    ["lap_length_mm"] = S.Number("Lap length, mm (lap types).", 0.1), ["offset_mm"] = S.Number("Splice offset, mm."),
                    ["clearance_mm"] = S.Number("Clearance, mm."), ["bar_positions"] = S.String("Bar positions.", new[] { "on_top", "parallel" })
                },
                new[] { "rebar1_guid", "rebar2_guid", "type", "offset_mm", "bar_positions" }, "create_rebar_splice");

            yield return new WorkerWriteTool(w, "tekla_create_rebar_end_detail", "Create rebar end detail modifier",
                "Add an end detail modifier (hook, cranking or threading) to the bar ends of a rebar set that the curve crosses. Standard hook shapes use Tekla's own dimensions; give angle/radius/length with custom_hook. Values not given are left to Tekla. Apply measures the cover of every leg face before and after (leg_cover_check): a from_legface_bar_edge face that moved (not seen since the cover measurement fix: 135° hooks on an open stirrup move no leg) is set back to its cover before the modifier when bars_affected is all_bars; otherwise the move is a mismatch.",
                ToolLevel.Write, ModifierBase(new JObject
                {
                    ["hook"] = S.Object(new JObject
                    {
                        ["shape"] = S.String("Hook shape.", new[] { "no_hook", "hook_90_degrees", "hook_135_degrees", "hook_180_degrees", "custom_hook" }),
                        ["angle_deg"] = S.Number("custom_hook only: hook angle, degrees."), ["radius_mm"] = S.Number("custom_hook only: bend radius, mm.", 0.1), ["length_mm"] = S.Number("custom_hook only: hook straight length, mm.", 0.1)
                    }, "shape"),
                    ["cranking"] = Cranking(false),
                    ["threading"] = S.Object(new JObject
                    {
                        ["threading_type"] = S.String("Threading type name."), ["length_mm"] = S.Number("Thread length, mm.", 0.1), ["extra_fabrication_length_mm"] = S.Number("Extra fabrication length, mm.")
                    }, "threading_type")
                }), new[] { "rebar_set_guid", "curve_mm" }, "create_rebar_end_detail");

            yield return new WorkerWriteTool(w, "tekla_create_rebar_splitter", "Create rebar splitter",
                "Split the bars of a rebar set where the curve crosses them, with a lap or a crank.", ToolLevel.Write,
                ModifierBase(new JObject
                {
                    ["split_type"] = S.String("Split with a lap or a crank.", new[] { "lapping", "cranking" }),
                    ["lapping"] = S.Object(new JObject
                    {
                        ["lapping_type"] = S.String("Lapping type.", new[] { "custom", "standard" }), ["lap_length_mm"] = S.Number("Lap length, mm.", 0.1),
                        ["lap_side"] = S.String("Lap side.", new[] { "left", "right", "middle" }), ["lap_placement"] = S.String("Lap placement.", new[] { "on_leg_face", "perpendicular_to_leg_face" })
                    }, "lapping_type"),
                    ["cranking"] = Cranking(true),
                    ["split_offset_mm"] = S.Number("Split offset, mm."),
                    ["stagger_type"] = S.String("Stagger.", new[] { "no_stagger", "stagger_left", "stagger_right", "stagger_middle" }),
                    ["stagger_offset_mm"] = S.Number("Stagger offset, mm.")
                }), new[] { "rebar_set_guid", "curve_mm", "split_type" }, "create_rebar_splitter");

            yield return new WorkerWriteTool(w, "tekla_create_rebar_property_modifier", "Create rebar property modifier",
                "Change name, grade, size or class of the bars of a rebar set that the curve crosses. Grade + size are checked against the rebar catalog.", ToolLevel.Write,
                ModifierBase(new JObject
                {
                    ["properties"] = S.Object(new JObject { ["name"] = S.String("Bar name."), ["grade"] = S.String("Grade."), ["size"] = S.String("Size."), ["class"] = S.Integer("Class.", 0) }),
                    ["grouping_type"] = S.String("Grouping.", new[] { "automatic", "manual", "no_grouping" })
                }), new[] { "rebar_set_guid", "curve_mm", "properties" }, "create_rebar_property_modifier");

            yield return new WorkerWriteTool(w, "tekla_create_rebar_set_addition", "Create rebar set addition",
                "Add leg faces to an existing rebar set: extra bar legs at the bar ends (a face across the bar ends, not parallel to the bars). Each face's cover is measured after apply and reported (not corrected: Tekla modifies additions wrongly).", ToolLevel.Write,
                new JObject { ["rebar_set_guid"] = S.String("Rebar set GUID."), ["leg_faces"] = LegFaces() },
                new[] { "rebar_set_guid", "leg_faces" }, "create_rebar_set_addition");

            yield return new WorkerWriteTool(w, "tekla_create_grid", "Create grid",
                "Create a grid. Coordinates use Tekla grid syntax (first value absolute, then spacings, n*spacing allowed), e.g. coordinate_x \"0 4*6000\", label_x \"A B C D E\".",
                ToolLevel.Write, new JObject
                {
                    ["coordinate_x"] = S.String("X coordinates, mm, Tekla syntax."), ["coordinate_y"] = S.String("Y coordinates, mm."), ["coordinate_z"] = S.String("Z levels, mm."),
                    ["label_x"] = S.String("X labels, space separated."), ["label_y"] = S.String("Y labels."), ["label_z"] = S.String("Z labels."),
                    ["origin_mm"] = Pt("Grid origin (default 0,0,0)"), ["name"] = S.String("Grid name.")
                },
                new[] { "coordinate_x", "coordinate_y", "coordinate_z", "label_x", "label_y", "label_z" }, "create_grid");

            yield return new WorkerWriteTool(w, "tekla_create_assembly", "Create assembly",
                "Build an assembly: the main part's assembly receives the given parts as secondaries (optionally renamed).", ToolLevel.Write,
                new JObject { ["main_part_guid"] = S.String("Main part GUID."), ["secondary_part_guids"] = Guids("Parts to add as secondaries."), ["name"] = S.String("Assembly name.") },
                new[] { "main_part_guid", "secondary_part_guids" }, "assemble",
                p =>
                {
                    var r = new JObject { ["target_guid"] = p["main_part_guid"], ["part_guids"] = p["secondary_part_guids"] };
                    if (p["name"] != null && p["name"].Type != JTokenType.Null) r["name"] = p["name"];
                    return r;
                });

            yield return new WorkerWriteTool(w, "tekla_add_to_assembly", "Add parts to assembly",
                "Add parts as secondaries to an existing assembly (given by the assembly GUID or any part in it).", ToolLevel.Write,
                new JObject { ["target_guid"] = S.String("Assembly GUID or a part of that assembly."), ["part_guids"] = Guids("Parts to add.") },
                new[] { "target_guid", "part_guids" }, "assemble");

            yield return new WorkerWriteTool(w, "tekla_modify_objects", "Modify objects",
                "Change attributes of objects by GUID (max " + TeklaWrite.MaxObjects + "). Parts: profile, material, name, class, finish, position, cast_unit_type, part/assembly numbering, pour_phase, " +
                "beam start/end points and offsets, plate/polybeam contour. Grids: coordinates and labels. Bolt groups: standard, size, tolerance, bolt/nut/washers. " +
                "Welds: sizes, types, shop/site. Components: attributes (status must stay OK). Any object: phase, uda. Rebar and rebar sets: size, grade, name, class " +
                "(bars generated by a set are refused: change the set or add a property modifier). Any object: uda. " +
                "The preview shows from -> to for every object.",
                ToolLevel.Write, new JObject
                {
                    ["guids"] = Guids("Objects to modify."),
                    ["set"] = S.Object(Merge(new JObject
                    {
                        ["profile"] = S.String("New profile (parts)."), ["material"] = S.String("New material (parts)."),
                        ["name"] = S.String("New name."), ["class"] = S.String("New class as text."), ["finish"] = S.String("New finish (parts)."),
                        ["position"] = Position(), ["size"] = S.String("New rebar size."), ["grade"] = S.String("New rebar grade."), ["uda"] = Uda(),
                        ["start_mm"] = Pt("New beam/column start point"), ["end_mm"] = Pt("New beam/column end point"),
                        ["contour_mm"] = S.Array(S.Array(S.Number("mm"), "[x, y, z]"), "New plate/polybeam contour (drops existing chamfers)."),
                        ["contour_points"] = ContourPoints("New plate/polybeam contour with corner chamfers."),
                        ["coordinate_x"] = S.String("Grid X coordinates."), ["coordinate_y"] = S.String("Grid Y coordinates."), ["coordinate_z"] = S.String("Grid Z levels."),
                        ["label_x"] = S.String("Grid X labels."), ["label_y"] = S.String("Grid Y labels."), ["label_z"] = S.String("Grid Z labels."),
                        ["bolt_standard"] = S.String("Bolt groups: new bolt standard (checked with the size against the bolt catalog)."), ["bolt_size_mm"] = S.Number("Bolt groups: new bolt diameter, mm."),
                        ["tolerance_mm"] = S.Number("Bolt groups: hole tolerance, mm."), ["bolt"] = S.Boolean("Bolt groups: bolt on/off."), ["nut"] = S.Boolean("Bolt groups: nut on/off."), ["washers"] = S.Boolean("Bolt groups: washers on/off."),
                        ["size_above_mm"] = S.Number("Welds: size above the line, mm."), ["size_below_mm"] = S.Number("Welds: size below the line, mm."),
                        ["type_above"] = S.String("Welds: type above (fillet, bevel_groove_single_v_butt, ...)."), ["type_below"] = S.String("Welds: type below."), ["shop_weld"] = S.Boolean("Welds: shop (true) or site (false)."),
                        ["attributes"] = ComponentAttributes("Components: attributes to set (names from the component's attribute file)."),
                        ["attributes_file"] = S.String("Components: attribute file that lists the names/types for 'attributes'. Default standard.")
                    }, PartExtras(true)))
                },
                new[] { "guids", "set" }, "modify");

            yield return new WorkerWriteTool(w, "tekla_move_objects", "Move objects",
                "Move objects by a vector (global mm). Max " + TeklaWrite.MaxObjects + " objects.", ToolLevel.Write,
                new JObject { ["guids"] = Guids("Objects to move."), ["vector_mm"] = Pt("Move vector") },
                new[] { "guids", "vector_mm" }, "move");

            yield return new WorkerWriteTool(w, "tekla_copy_objects", "Copy objects",
                "Copy objects by a vector (global mm); count > 1 makes repeated copies at 1x, 2x, ... the vector. Returns the new GUIDs.", ToolLevel.Write,
                new JObject { ["guids"] = Guids("Objects to copy."), ["vector_mm"] = Pt("Copy vector"), ["count"] = S.Integer("Number of copies (1-20). Default 1.", 1, 20) },
                new[] { "guids", "vector_mm" }, "copy");

            yield return new WorkerWriteTool(w, "tekla_create_cut", "Create cut",
                "Cut a part. cut_type=part: a cutter of profile (beam from start_mm to end_mm, or plate from contour_mm) removes its volume (Tekla boolean cut; the temporary cutter part is deleted). " +
                "cut_type=plane: cut the part with a plane (cannot lengthen the part). After apply the part volume must go down.", ToolLevel.Write,
                PlaneProps(new JObject
                {
                    ["cut_type"] = S.String("part or plane.", new[] { "part", "plane" }),
                    ["profile"] = S.String("part: cutter profile (e.g. \"300*300\", \"PL200\")."),
                    ["start_mm"] = Pt("part: beam cutter start"), ["end_mm"] = Pt("part: beam cutter end"),
                    ["contour_mm"] = S.Array(S.Array(S.Number("mm"), "[x, y, z]"), "part: plate cutter outline (3-99 points)."),
                    ["position"] = Position()
                }), new[] { "father_part_guid", "cut_type" }, "create_cut");

            yield return new WorkerWriteTool(w, "tekla_create_fitting", "Create fitting",
                "Fit a part end to a plane (the end is extended or shortened to the plane).", ToolLevel.Write,
                PlaneProps(new JObject()), new[] { "father_part_guid", "plane_origin_mm", "plane_axis_x", "plane_axis_y" }, "create_fitting");

            yield return new WorkerWriteTool(w, "tekla_create_edge_chamfer", "Create edge chamfer",
                "Chamfer a part edge between two points on the edge. Chamfer size and end types come from the caller.", ToolLevel.Write,
                new JObject
                {
                    ["father_part_guid"] = S.String("Part GUID."),
                    ["first_end_mm"] = Pt("Edge point 1"), ["second_end_mm"] = Pt("Edge point 2"),
                    ["chamfer"] = S.Object(new JObject
                    {
                        ["type"] = S.String("Chamfer type.", new[] { "line", "rounding", "arc", "arc_point", "square", "square_parallel", "line_and_arc" }),
                        ["x_mm"] = S.Number("Chamfer dimension, mm."), ["y_mm"] = S.Number("Second dimension, mm.")
                    }, "type", "x_mm", "y_mm"),
                    ["first_end_type"] = S.String("Default full.", new[] { "full", "straight", "bevelled" }), ["second_end_type"] = S.String("Default full.", new[] { "full", "straight", "bevelled" }),
                    ["first_bevel_mm"] = S.Number("Bevel at end 1, mm (bevelled)."), ["second_bevel_mm"] = S.Number("Bevel at end 2, mm (bevelled)."),
                    ["name"] = S.String("Name.")
                }, new[] { "father_part_guid", "first_end_mm", "second_end_mm", "chamfer" }, "create_edge_chamfer");

            yield return new WorkerWriteTool(w, "tekla_remove_from_assembly", "Remove parts from assembly",
                "Remove secondary parts from their assemblies (each becomes its own assembly). Refused for main parts and for parts with workshop welds or bolts (delete those first).", ToolLevel.Write,
                new JObject { ["part_guids"] = Guids("Secondary parts to remove.") }, new[] { "part_guids" }, "remove_from_assembly");

            yield return new WorkerWriteTool(w, "tekla_create_component", "Create component",
                "Insert a Tekla component by catalog number with an attribute file and optional attribute overrides (names from the attribute file, joint or plugin XML; " +
                "tekla_list_catalog kind=component lists numbers and files). kind connection: primary + secondary parts; detail: primary + reference point; " +
                "seam: primary + 1 secondary + 2 input points (not verified: no SE_Asia seam could be inserted in tests); component: input points and/or input objects in the order its dialog asks. " +
                "Plugins share numbers (-100000/-200000): give name = component_name. After apply the component must have status OK and child objects; " +
                "a component Tekla cannot solve is deleted again and reported as an error.", ToolLevel.Write,
                new JObject
                {
                    ["kind"] = S.String("connection, detail, seam or component.", new[] { "connection", "detail", "seam", "component" }),
                    ["number"] = S.Integer("Component number from the catalog (e.g. 144 End plate, 1004 Base plate, 1000098 Tapered beam S98)."),
                    ["attributes_file"] = S.String("Attribute file name without extension (e.g. \"standard\")."),
                    ["attributes"] = ComponentAttributes("Attribute overrides applied after the file."),
                    ["primary_guid"] = S.String("connection/detail/seam: primary part GUID."),
                    ["secondary_guids"] = Guids("connection: secondary parts (1 or more); seam: exactly 1."),
                    ["reference_point_mm"] = Pt("detail: reference point"),
                    ["input_points_mm"] = Points("seam: 2 points along the seam; component: 1 point, 2 points, or 3+ points (polygon)."),
                    ["input_object_guids"] = Guids("component: input objects (after the points)."),
                    ["name"] = S.String("Component name. Default: the catalog name. Required for plugins (number <= 0): the catalog component_name.")
                }, new[] { "kind", "number", "attributes_file" }, "create_component");

            yield return new WorkerWriteTool(w, "tekla_transform_objects", "Rotate or mirror objects",
                "Rotate objects about an axis (axis_point_mm + axis_direction, angle_deg, right-hand rule) or mirror them in the vertical plane through a line in the global XY plane " +
                "(mirror_point_mm + angle_deg of the line to global X). copy=true keeps the originals and creates transformed copies. Beam ends and plate/polybeam contours are checked after apply.",
                ToolLevel.Write, new JObject
                {
                    ["guids"] = Guids("Objects to transform."),
                    ["operation"] = S.String("rotate or mirror.", new[] { "rotate", "mirror" }),
                    ["axis_point_mm"] = Pt("rotate: point on the axis"), ["axis_direction"] = Pt("rotate: axis direction (e.g. [0,0,1])"),
                    ["mirror_point_mm"] = S.Array(S.Number("mm"), "mirror: point [x, y] on the mirror line, global mm."),
                    ["angle_deg"] = S.Number("rotate: rotation angle; mirror: mirror line angle to global X, degrees."),
                    ["copy"] = S.Boolean("true = create transformed copies. Default false (move).")
                },
                new[] { "guids", "operation", "angle_deg" }, "transform");

            yield return new WorkerWriteTool(w, "tekla_set_project_info", "Set project information",
                "Change the model's project information (Project properties) and its user-defined attributes. The preview shows from -> to.", ToolLevel.Write,
                new JObject(TeklaText.ProjectFields.Select(n => new JProperty(n, S.String("Project " + n.Replace('_', ' ') + ".")))) { ["uda"] = Uda() },
                new string[0], "set_project_info");

            yield return new WorkerWriteTool(w, "tekla_set_rebar_set_covers", "Set concrete covers for rebar sets",
                "Set the part UDAs of Tekla's \"Concrete covers for rebar sets\" (__CovThick*). Rebar sets of these parts update at once: leg faces with offset type " +
                "from_concrete_cover take the covers, and bar ends follow them for every offset type. global: top, bottom, sides (sides = every vertical face); " +
                "local (part axes): top, bottom, front, back, start, end. Values come from the caller; fields not given stay as they are. Concrete parts only.", ToolLevel.Write,
                new JObject
                {
                    ["part_guids"] = Guids("Concrete parts (max " + TeklaWrite.MaxObjects + ")."),
                    ["coordinate_system"] = S.String("Cover coordinate system.", new[] { "global", "local" }),
                    ["top_mm"] = S.Number("Top cover, mm."), ["bottom_mm"] = S.Number("Bottom cover, mm."),
                    ["sides_mm"] = S.Number("Side cover, mm (global only)."),
                    ["front_mm"] = S.Number("Front cover, mm (local only)."), ["back_mm"] = S.Number("Back cover, mm (local only)."),
                    ["start_mm"] = S.Number("Start-end cover, mm (local only)."), ["end_mm"] = S.Number("End cover, mm (local only).")
                }, new[] { "part_guids", "coordinate_system" }, "set_rebar_set_covers");

            yield return new WorkerWriteTool(w, "tekla_delete_objects", "Delete objects",
                "Delete objects by GUID (max " + TeklaWrite.MaxObjects + "). Bolts, welds, rebar and rebar sets (with their bars, modifiers and additions) attached to deleted parts or sets, and the child objects of deleted components, may be deleted too; the preview lists them. Bars generated by a set cannot be deleted alone.", ToolLevel.Destructive,
                new JObject { ["guids"] = Guids("Objects to delete.") },
                new[] { "guids" }, "delete");

            yield return new WorkerWriteTool(w, "tekla_set_workplane", "Set work plane",
                "Set Tekla's current work plane (affects the Tekla UI only; tekla_* tools always use global coordinates). global=true restores the global plane.", ToolLevel.Write,
                new JObject { ["global"] = S.Boolean("true = global work plane."), ["origin_mm"] = Pt("Work plane origin"), ["axis_x"] = Pt("X axis direction"), ["axis_y"] = Pt("Y axis direction (perpendicular to X)") },
                new string[0], "set_workplane");

            yield return new WorkerWriteTool(w, "tekla_save_model", "Save model",
                "Save the open Tekla model (recommended before large changes; the Open API has no undo).", ToolLevel.Write,
                new JObject { ["comment"] = S.String("Save comment.") },
                new string[0], "save");
        }
    }
}

