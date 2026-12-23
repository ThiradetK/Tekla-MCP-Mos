using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using TeklaMcp.Tekla;
using TeklaMcp.Tools.Modify;
using S = TeklaMcp.Core.SchemaBuilder;

namespace TeklaMcp.Tools.Drawing
{
    /// <summary>Phase 5 tools: drawings (PLAN §4 "Drawing") and numbering (decision D10).</summary>
    internal static class DrawingTools
    {
        private const string IdNote = " Drawings are referenced by drawing_id from tekla_list_drawings (\"type|mark|created\"; the Open API has no drawing GUID).";
        private static readonly string[] Kinds = { "ga", "assembly", "single_part", "cast_unit", "multi" };

        private static JObject Ids(string d) => S.Array(S.String("drawing_id"), d + " (1-" + TeklaDrawing.MaxDrawings + ", from tekla_list_drawings).");
        private static JObject P2(string d) => S.Array(S.Number("mm"), d + " [x, y] in mm.");
        private static JObject Uda() => S.Array(S.Object(new JObject
        {
            ["name"] = S.String("Drawing user-defined attribute name."), ["value"] = S.String("Value as text."),
            ["type"] = S.String("Value type. Default string.", new[] { "string", "double", "integer" })
        }, "name", "value"), "Drawing user-defined attributes to set.");
        private const string OpenNote = " Tekla needs the drawing open for this: the tool opens it without showing it and closes it with save (refused while another drawing is open).";
        private const string LayoutNote = " The result's layout gives each view's frame on the sheet and warns about views off the sheet or overlapping (tables of the drawing layout are not in the Open API, so a view over a table is not found).";
        private const string ObjNote = " object_id / view_key come from tekla_get_drawing_objects (they are built from positions and change when an object or view moves).";

        /// <summary>Drawing tools allowed as steps of tekla_batch_execute (speed-up report item 3; deleting views, objects and drawings stays outside).</summary>
        public static readonly string[] BatchStepNames =
        {
            "tekla_create_drawing", "tekla_create_sequence_drawing", "tekla_create_drawing_view", "tekla_modify_drawing_view",
            "tekla_add_drawing_dimensions", "tekla_add_drawing_marks", "tekla_modify_drawing_objects", "tekla_arrange_drawing"
        };

        public static IEnumerable<IWriteTool> BatchSteps(IEnumerable<ITool> tools) => tools.OfType<IWriteTool>().Where(t => BatchStepNames.Contains(t.Name));

        public static IEnumerable<ITool> Create(TeklaWorker w)
        {
            JObject Paging(int max, int def) => new JObject
            {
                ["offset"] = S.Integer("Items to skip (paging). Default 0.", 0),
                ["limit"] = S.Integer("Max items to return, 1-" + max + ". Default " + def + ".", 1, max)
            };

            // ---------- READ ----------
            yield return new WorkerTool(w, "tekla_list_drawings", "List drawings",
                "List drawings in the open model (drawing list): drawing_id, type (ga, assembly, single_part, cast_unit, multi), mark, name, titles, " +
                "up-to-date status, issued/locked/frozen flags, whether it is open, dates and sheet size in mm. Filters: types, mark/name wildcards, up_to_date, issued." + IdNote,
                S.Object(ObjectFilter.Merge(Paging(500, 50), new JObject
                {
                    ["types"] = S.Array(S.String("Drawing type", Kinds), "Drawing types to include. Default all."),
                    ["mark"] = S.String("Mark filter with * and ? wildcards, e.g. \"[PF.1*\"."),
                    ["name"] = S.String("Name filter with wildcards."),
                    ["up_to_date"] = S.Boolean("true = only up-to-date drawings, false = only out-of-date ones."),
                    ["issued"] = S.Boolean("true = only issued drawings, false = only not issued.")
                })),
                "drawings", null,
                r => "Found " + r["total"] + " drawing(s); returned " + ((JArray)r["items"]).Count + " from offset " + r["offset"] + "." + ((bool)r["any_drawing_open"] ? " A drawing is open in Tekla." : ""));

            yield return new WorkerTool(w, "tekla_get_drawing", "Get drawing details",
                "Details of one drawing: list fields, its views (view_key, name, type, scale, size and frame on the sheet in mm), layout warnings (views off the sheet or overlapping) and the model objects it shows (brief rows, paged). " +
                "View sizes need the drawing open: a closed drawing is opened without being shown and closed without saving (first page only, offset 0)." + IdNote,
                S.Object(ObjectFilter.Merge(Paging(500, 50), new JObject { ["drawing_id"] = S.String("drawing_id from tekla_list_drawings.") }), "drawing_id"),
                "drawing_get", null,
                r => "Drawing " + r["drawing_id"] + ": " + r["model_object_count"] + " model object(s), " + ((r["views"] as JArray)?.Count.ToString() ?? "?") + " view(s), " + r["up_to_date_status"] + ".");

            yield return new WorkerTool(w, "tekla_open_drawing", "Open drawing",
                "Open a drawing in the Tekla drawing editor (nothing is saved or changed). Needed before tekla_add_drawing_text. " +
                "show=false opens it without showing it: a drawing session, in which the drawing write tools (views, dimensions, marks, objects, arrange) work in the open drawing " +
                "instead of opening and closing it on every call. Close it with tekla_close_drawing (save=true keeps the changes)." + IdNote,
                S.Object(new JObject { ["drawing_id"] = S.String("drawing_id from tekla_list_drawings."), ["show"] = S.Boolean("false = open without showing it (drawing session). Default true.") }, "drawing_id"),
                "drawing_open", null,
                r => "Opened drawing " + r["drawing_id"] + ".");

            yield return new WorkerTool(w, "tekla_get_drawing_objects", "Get drawing objects",
                "Views of a drawing (view_key, type, scale, origin, extent_mm = the view's model extent in view coordinates, frame_mm on the sheet) and their objects: parts (with model GUID and part position), " +
                "rebar (model GUID of the rebar set / group / bar), marks (text when Tekla returns it, related model ids), dimension lines, texts, section/detail/level/weld marks, bolts. " +
                "layout gives the sheet size and warns about views off the sheet or overlapping; view sizes need the drawing open, so a closed drawing is opened without being shown and closed without saving (first page only, offset 0). " +
                "Filter by view_key and types; paged." + IdNote,
                S.Object(ObjectFilter.Merge(Paging(500, 100), new JObject
                {
                    ["drawing_id"] = S.String("drawing_id from tekla_list_drawings."),
                    ["view_key"] = S.String("Only this view (from an earlier call)."),
                    ["types"] = S.Array(S.String("Object type", new[] { "part", "rebar", "mark", "mark_set", "dimension", "text", "section_mark", "detail_mark", "level_mark", "weld_mark", "bolt" }), "Object types to include. Default all.")
                }), "drawing_id"),
                "drawing_objects", null,
                r => ((JArray)r["views"]).Count + " view(s), " + r["total"] + " object(s); returned " + ((JArray)r["items"]).Count + ".");

            yield return new WorkerTool(w, "tekla_check_drawing_marks", "Check drawing marks",
                "Per view: parts and rebar shown without a mark, objects with several marks, marks showing \"(?)\" (unknown number), and the number of model objects in the drawing. " +
                "Empty marks (no content and no position, e.g. MOS-None of REBAR_sequence) do not count: objects with only such marks are listed apart (only_empty_marks). " +
                "require selects the object types that must have a mark (default part and rebar). Mark text is only checked when Tekla returns it. " +
                "Per view also marked_sets / unmarked_sets (rebar set GUIDs) and spacing_differs (marks whose \"@ n\" differs from the real bar spacing, e.g. MOS shows the target spacing)." + IdNote,
                S.Object(new JObject
                {
                    ["drawing_id"] = S.String("drawing_id from tekla_list_drawings."),
                    ["require"] = S.Array(S.String("Object type", new[] { "part", "rebar", "bolt" }), "Object types that must have a mark. Default [part, rebar].")
                }, "drawing_id"),
                "drawing_marks_check", null,
                r => "Without mark: " + r["counts"]["without_mark"] + ", several marks: " + r["counts"]["several_marks"] + ", \"(?)\": " + r["counts"]["marks_with_unknown_number"] + ".");

            // ---------- WRITE ----------
            yield return new WorkerWriteTool(w, "tekla_run_numbering", "Run numbering",
                "Run Tekla numbering with the model's numbering settings. scope=modified (default) numbers new and changed objects; scope=full renumbers everything " +
                "(existing marks may change). Needed before assembly, single-part and cast-unit drawings. The Open API has no numbering call, so this runs Tekla's " +
                "numbering command through a temporary macro file in the XS_MACRO_DIRECTORY modeling folder (deleted afterwards).", ToolLevel.Write,
                new JObject { ["scope"] = S.String("modified (default) or full.", new[] { "modified", "full" }) },
                new string[0], "numbering");

            yield return new WorkerWriteTool(w, "tekla_create_drawing", "Create drawing",
                "Create drawings with a drawing attributes file (default \"standard\"). kind=ga needs name; assembly, single_part and cast_unit need part_guid or part_guids " +
                "(one drawing per part: the part's assembly / the part / its cast unit) and up-to-date numbering. Optional drawing UDAs. Optionally open a single new drawing in the editor. " +
                "The preview lists existing drawings of the same kind and mark with their status (e.g. DrawingWasCloned); when Tekla refuses a drawing it gives no reason, and the result names such a drawing as the possible cause.", ToolLevel.Write,
                new JObject
                {
                    ["kind"] = S.String("Drawing type.", new[] { "ga", "assembly", "single_part", "cast_unit" }),
                    ["part_guid"] = S.String("Part GUID (assembly, single_part, cast_unit)."),
                    ["part_guids"] = S.Array(S.String("GUID"), "Several parts: one drawing each (1-" + TeklaDrawing.MaxDrawings + ")."),
                    ["name"] = S.String("GA drawing name (ga)."),
                    ["attributes"] = S.String("Drawing attributes file name without extension. Default \"standard\"."),
                    ["uda"] = Uda(),
                    ["open"] = S.Boolean("Open the new drawing in the editor after creating it (single drawing only). Default false.")
                },
                new[] { "kind" }, "drawing_create");

            yield return new WorkerWriteTool(w, "tekla_update_drawings", "Update drawings",
                "Update drawings (same as Update in the drawing list). The drawings must not be open, and numbering must be up to date.", ToolLevel.Write,
                new JObject { ["drawing_ids"] = Ids("Drawings to update") }, new[] { "drawing_ids" }, "drawing_update");

            yield return new WorkerWriteTool(w, "tekla_issue_drawings", "Issue drawings",
                "Issue (issue=true, default) or unissue (issue=false) drawings.", ToolLevel.Write,
                new JObject { ["drawing_ids"] = Ids("Drawings to issue or unissue"), ["issue"] = S.Boolean("true = issue (default), false = unissue.") },
                new[] { "drawing_ids" }, "drawing_issue");

            yield return new WorkerWriteTool(w, "tekla_modify_drawings", "Modify drawing properties",
                "Change drawing name, titles and user-defined attributes. The preview shows from -> to for every drawing.", ToolLevel.Write,
                new JObject
                {
                    ["drawing_ids"] = Ids("Drawings to change"),
                    ["set"] = S.Object(new JObject
                    {
                        ["name"] = S.String("Drawing name."), ["title1"] = S.String("Title 1."), ["title2"] = S.String("Title 2."), ["title3"] = S.String("Title 3."), ["uda"] = Uda()
                    })
                },
                new[] { "drawing_ids", "set" }, "drawing_modify");

            yield return new WorkerWriteTool(w, "tekla_create_drawing_view", "Create drawing view",
                "Add a view to a drawing: front, top, back, bottom, 3d (of the drawing's objects; Tekla takes their directions from the drawing's coordinate system, so a footing modelled as a vertical beam gets sideways front/top views), " +
                "section (cut line start_mm -> end_mm in from_view coordinates, depth up/down), detail (center, boundary point and label point in from_view coordinates) " +
                "or model (any direction: look_direction_model + a model box, e.g. a plan [0, 0, -1] or an elevation [0, 1, 0]; works in GA and cast unit drawings). " +
                "A section looks perpendicular to its cut line: give look_direction_model (e.g. [0, 0, -1] = plan looking down) and the server orders start/end; the preview shows the look direction. " +
                "Every view row gives look_direction_model, sections also depth_up_mm (in the look direction) and depth_down_mm (toward the viewer), all read back. " +
                "Section and detail need a non-3D from_view. Optional scale and view settings file: it is loaded into the new view " +
                "with its view filter and object level settings (settings with size_mode 1, e.g. the 3D view settings step_N, size a section or model view to the whole part and its depth is lost; the preview warns, MOS_marks keeps the depth); the result shows rebar_shown (rebar objects and their colours), the only read-back of those settings." + OpenNote + LayoutNote + ObjNote, ToolLevel.Write,
                new JObject
                {
                    ["drawing_id"] = S.String("drawing_id from tekla_list_drawings."),
                    ["kind"] = S.String("View kind.", new[] { "front", "top", "back", "bottom", "3d", "section", "detail", "model" }),
                    ["insertion_point_mm"] = P2("View origin on the sheet (not the frame corner or centre),"),
                    ["scale"] = S.Number("Scale denominator (e.g. 20 for 1:20). Default from the view attributes."),
                    ["view_attributes"] = S.String("View settings file name (.vi, e.g. \"step_2\"), loaded with its view filter and object level settings. A scale given here replaces the file's scale. Default: Tekla's default view settings."),
                    ["from_view_key"] = S.String("section/detail: view to cut from."),
                    ["start_mm"] = P2("section: cut line start in from_view coordinates,"), ["end_mm"] = P2("section: cut line end,"),
                    ["start_model_mm"] = S.Array(S.Number("mm"), "section: cut line start as a MODEL point [x, y, z] (global mm), instead of start_mm; converted with the from_view's coordinate system (usable before the view exists, e.g. in a batch)."),
                    ["end_model_mm"] = S.Array(S.Number("mm"), "section: cut line end as a model point [x, y, z], instead of end_mm."),
                    ["depth_up_mm"] = S.Number("section: view depth in the look direction (behind the cut), mm."), ["depth_down_mm"] = S.Number("section: view depth toward the viewer, mm."),
                    ["look_direction_model"] = S.Array(S.Number("-"), "section/model: direction the view looks, model [x, y, z] (e.g. [0, 0, -1] = plan looking down). Section: must be perpendicular to the cut line in the from_view's plane; the server swaps start/end when needed. Model: required."),
                    ["up_direction_model"] = S.Array(S.Number("-"), "model: model direction shown upwards on the sheet. Default [0, 0, 1], or [0, 1, 0] for a view looking (almost) vertically."),
                    ["box_min_model_mm"] = S.Array(S.Number("mm"), "model: minimum corner [x, y, z] of the model box the view shows (global mm)."),
                    ["box_max_model_mm"] = S.Array(S.Number("mm"), "model: maximum corner [x, y, z] of the model box."),
                    ["center_mm"] = P2("detail: center in from_view coordinates,"), ["boundary_mm"] = P2("detail: a point on the detail boundary,"), ["label_mm"] = P2("detail: label position,")
                }, new[] { "drawing_id", "kind", "insertion_point_mm" }, "drawing_view_create");

            yield return new WorkerWriteTool(w, "tekla_modify_drawing_view", "Modify or delete drawing views",
                "Move views (origin_mm for one view, move_mm for several), change their scale, load view settings (view_attributes, with view filter and object level settings), or delete them (delete=true; the view's objects go with it, and so can its section/detail mark in another view: the preview lists the candidates). Without origin_mm/move_mm the view origin stays." + OpenNote + LayoutNote + ObjNote, ToolLevel.Destructive,
                new JObject
                {
                    ["drawing_id"] = S.String("drawing_id from tekla_list_drawings."),
                    ["view_keys"] = S.Array(S.String("view_key"), "Views to change (1-50)."),
                    ["set"] = S.Object(new JObject { ["origin_mm"] = P2("New view origin on the sheet,"), ["move_mm"] = P2("Move by"), ["scale"] = S.Number("New scale denominator."),
                        ["view_attributes"] = S.String("View settings file name (.vi) to load into the views, with view filter and object level settings. Loaded before scale. " +
                            "\"MOS_marks\" (template REBAR_sequence) = standard + reinforcement marks with MOS content: Tekla puts its own marks on every rebar object of the view; its scale is 1:20, so give scale to keep yours.") }),
                    ["delete"] = S.Boolean("true = delete the views.")
                }, new[] { "drawing_id", "view_keys" }, "drawing_view_modify", destroys: a => (bool?)a["delete"] == true);

            yield return new WorkerWriteTool(w, "tekla_deploy_drawing_template", "Deploy drawing template",
                "Copy a drawing template shipped with this server (e.g. REBAR_sequence: view, filter, object level, layout and table files) into the attributes and templates folders " +
                "of the open model. Existing files are never overwritten: the preview lists every file as copy, skip_same (identical file already there) or skip_different " +
                "(the model keeps its own version, so drawings using that name keep the model's settings).", ToolLevel.Write,
                new JObject { ["template"] = S.String("Template name, e.g. \"REBAR_sequence\".") },
                new[] { "template" }, "drawing_template_deploy");

            yield return new WorkerWriteTool(w, "tekla_create_sequence_drawing", "Create rebar sequence drawing",
                "Create a cast unit drawing of the part's cast unit with one 3D view per rebar placing step: each view loads view settings <view_attributes_prefix><step> " +
                "(template REBAR_sequence: filter REBAR_SEQ_NO <= step, current step red, earlier steps blue). Steps default to the REBAR_SEQ_NO values of the cast unit's rebar. " +
                "The views created by the drawing settings are replaced. Views are placed on a grid over the sheet unless positions_mm is given. " +
                "Section views and dimensions are not added (use tekla_create_drawing_view and tekla_add_drawing_dimensions). Needs up-to-date numbering and the view settings files in the model " +
                "(tekla_deploy_drawing_template). The preview lists existing drawings of the same mark.", ToolLevel.Write,
                new JObject
                {
                    ["part_guid"] = S.String("A part of the cast unit."),
                    ["drawing_attributes"] = S.String("Cast unit drawing settings name. Default \"standard\"."),
                    ["steps"] = S.Array(S.Integer("Step (REBAR_SEQ_NO)", 1), "Steps to draw (1-12). Default: the REBAR_SEQ_NO values > 0 of the cast unit's rebar."),
                    ["view_attributes_prefix"] = S.String("View settings name before the step number. Default \"step_\"."),
                    ["scale"] = S.Number("Scale denominator of every step view (e.g. 20). Default: the view settings' scale."),
                    ["positions_mm"] = S.Array(S.Array(S.Number("mm"), "[x, y]"), "View origins on the sheet, one per step. Default: a grid over the sheet.")
                }, new[] { "part_guid" }, "drawing_sequence_create");

            yield return new WorkerWriteTool(w, "tekla_add_drawing_dimensions", "Add drawing dimensions",
                "Add a straight dimension line through points_mm (view coordinates) in a view; direction gives the side the line is drawn on, distance_mm its offset. " +
                "Optional dimension attributes file." + OpenNote + ObjNote, ToolLevel.Write,
                new JObject
                {
                    ["drawing_id"] = S.String("drawing_id from tekla_list_drawings."), ["view_key"] = S.String("View to dimension."),
                    ["points_mm"] = S.Array(S.Array(S.Number("mm"), "[x, y]"), "Points to dimension (2-50), view coordinates."),
                    ["points_model_mm"] = S.Array(S.Array(S.Number("mm"), "[x, y, z]"), "Instead of points_mm: MODEL points [x, y, z] (global mm), converted with the view's coordinate system (usable before the view exists, e.g. in a batch)."),
                    ["direction"] = P2("Up direction of the dimension line in view coordinates, e.g. [0, -1] below:"),
                    ["direction_model"] = S.Array(S.Number("mm"), "Instead of direction: the up direction as a MODEL vector [x, y, z], e.g. [0, 0, -1] = below in model terms (a view may show the part turned)."),
                    ["distance_mm"] = S.Number("Distance of the dimension line from the points, mm."),
                    ["attributes"] = S.String("Dimension attributes file name. Default: Tekla's default.")
                }, new[] { "drawing_id", "view_key", "distance_mm" }, "drawing_dimensions_add");

            yield return new WorkerWriteTool(w, "tekla_add_drawing_marks", "Add drawing marks",
                "Add marks in a view to objects without a mark. unmarked_rebar=true without points marks EVERY rebar object of the view that has no mark (up to " + TeklaDrawing.MaxMarks + "): " +
                "each leader starts on one of its bars inside the view (listed in the preview); on apply the marks are inserted, then moved into a column beside the view's frame (mark_side), mark_gap_mm apart, top to bottom in the order of their leaders. " +
                "With insertion_point_mm and leader_point_mm (view coordinates) exactly one object must match: one part (part_guids), or the only unmarked part / rebar object. " +
                "Objects whose marks are all empty (no text, e.g. MOS-None of earlier steps in REBAR_sequence views) are left alone unless mark_empty_marked=true. Optional associative note settings (attributes). " +
                "Marks added through the Open API are associative notes, not Tekla's reinforcement marks; for reinforcement marks with MOS content load view settings " +
                "MOS_marks (template REBAR_sequence) into the view with tekla_modify_drawing_view." + OpenNote + ObjNote, ToolLevel.Write,
                new JObject
                {
                    ["drawing_id"] = S.String("drawing_id from tekla_list_drawings."), ["view_key"] = S.String("View to mark in."),
                    ["insertion_point_mm"] = P2("Mark position in view coordinates (one mark; give leader_point_mm too),"), ["leader_point_mm"] = P2("Leader line start point (on the object) in view coordinates; if Tekla uses another point, it is reported,"),
                    ["part_guids"] = S.Array(S.String("GUID"), "The part to mark (must be shown in the view)."),
                    ["unmarked_parts"] = S.Boolean("Mark the part in the view without a mark (one part; give the points)."),
                    ["unmarked_rebar"] = S.Boolean("Mark the rebar objects in the view without a mark: all of them when no points are given, else the only one."),
                    ["mark_side"] = S.String("Without points: \"right\" (default) or \"left\": the side of the view's frame (everything the view draws: parts, dimensions, section symbols, marks) where the column of new marks goes."),
                    ["mark_gap_mm"] = S.Number("Without points: gap between the view's frame and the column and between the marks, paper mm. Default 5. Overlapping new marks and views (also off the sheet) are reported as warnings."),
                    ["mark_empty_marked"] = S.Boolean("Also mark objects whose marks are all empty (no text): Tekla's default rebar marks of a front view, or MOS-None of earlier steps in REBAR_sequence views. Default false."),
                    ["attributes"] = S.String("Associative note settings file name without extension: Tekla loads <name>.note, not a reinforcement mark file (.rm), so \"MOS\" fails unless MOS.note exists. Checked in the preview. Default: Tekla's default for the object.")
                }, new[] { "drawing_id", "view_key" }, "drawing_marks_add");

            yield return new WorkerWriteTool(w, "tekla_modify_drawing_objects", "Modify drawing objects",
                "Move marks and texts (move_mm), change dimension line distance (distance_mm) or text (text). Ambiguous ids and marks with position_known = false are refused." + OpenNote + ObjNote, ToolLevel.Write,
                new JObject
                {
                    ["drawing_id"] = S.String("drawing_id from tekla_list_drawings."),
                    ["object_ids"] = S.Array(S.String("object_id"), "Marks, dimension lines or texts (1-" + TeklaDrawing.MaxDrawingObjects + ")."),
                    ["set"] = S.Object(new JObject { ["move_mm"] = P2("Move marks/texts by"), ["distance_mm"] = S.Number("New dimension line distance, mm."), ["text"] = S.String("New text.") })
                }, new[] { "drawing_id", "object_ids", "set" }, "drawing_objects_modify");

            yield return new WorkerWriteTool(w, "tekla_delete_drawing_objects", "Delete drawing objects",
                "Delete marks, dimension lines or texts from a drawing. The preview lists every object. Ambiguous ids and marks with position_known = false are refused." + OpenNote + ObjNote, ToolLevel.Destructive,
                new JObject
                {
                    ["drawing_id"] = S.String("drawing_id from tekla_list_drawings."),
                    ["object_ids"] = S.Array(S.String("object_id"), "Marks, dimension lines or texts (1-" + TeklaDrawing.MaxDrawingObjects + ").")
                }, new[] { "drawing_id", "object_ids" }, "drawing_objects_delete");

            yield return new WorkerWriteTool(w, "tekla_arrange_drawing", "Arrange drawing",
                "Place the views automatically (place_views, default true) and/or load a layout attributes file (layout_attributes, e.g. a .lay prepared in Tekla). Tekla may also change view scales (reported as a mismatch). Views with fixed_placing are not moved; views that end up off the sheet are reported as a mismatch." + OpenNote + LayoutNote + IdNote, ToolLevel.Write,
                new JObject
                {
                    ["drawing_id"] = S.String("drawing_id from tekla_list_drawings."),
                    ["place_views"] = S.Boolean("Place the views automatically. Default true."),
                    ["layout_attributes"] = S.String("Layout attributes file name to load.")
                }, new[] { "drawing_id" }, "drawing_arrange");

            yield return new WorkerWriteTool(w, "tekla_add_drawing_text", "Add text to drawing",
                "Add a text annotation to the sheet of the drawing that is open in the editor, at point_mm [x, y] in sheet coordinates (mm from the sheet's lower-left corner). " +
                "Save it by closing the drawing with save=true.", ToolLevel.Write,
                new JObject
                {
                    ["drawing_id"] = S.String("drawing_id of the open drawing."),
                    ["text"] = S.String("Text to add."),
                    ["point_mm"] = S.Array(S.Number("mm"), "[x, y] on the sheet in mm.")
                },
                new[] { "drawing_id", "text", "point_mm" }, "drawing_add_text");

            yield return new WorkerWriteTool(w, "tekla_close_drawing", "Close drawing",
                "Close the drawing editor. save=true (default) saves the open drawing; save=false discards its unsaved changes, which counts as deleting them.", ToolLevel.Destructive,
                new JObject { ["save"] = S.Boolean("Save before closing. Default true.") }, new string[0], "drawing_close",
                destroys: a => (bool?)a["save"] == false);

            yield return new WorkerWriteTool(w, "tekla_delete_drawings", "Delete drawings",
                "Delete drawings (max " + TeklaDrawing.MaxDrawings + "). An open drawing cannot be deleted.", ToolLevel.Destructive,
                new JObject { ["drawing_ids"] = Ids("Drawings to delete") }, new[] { "drawing_ids" }, "drawing_delete");
        }
    }
}
