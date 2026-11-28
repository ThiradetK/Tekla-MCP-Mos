# Tools

Generated from the server's `tools/list` (TeklaMcp 0.1.0, 54 tools). Units: mm, kg, degrees; coordinates are global.

Every WRITE / DESTRUCTIVE tool also takes `mode` (`"preview"` | `"apply"`, required) and `confirm_token` (required for apply). See [SAFETY.md](SAFETY.md).

## Session

| Tool | Level | What it does | Parameters (* = required) |
|---|---|---|---|
| `tekla_status` | READ | Check the connection to Tekla Structures 2026: whether Tekla is running, program version, environment, the open model (name, path, current phase), units (mm, kg, degree), and whether this server is read-only. Call this first if other tools report connection errors. Read-only; does not change the model. | - |
| `tekla_get_project_info` | READ | Project information of the open model (name, project_number, builder, object, address, designer, description, dates, info1/2, location, town, region, country, postal code/box) and its user-defined string attributes. | - |
| `tekla_set_project_info` | WRITE | Change the model's project information (Project properties) and its user-defined attributes. The preview shows from -> to. | `name`, `project_number`, `builder`, `object`, `address`, `designer`, `description`, `start_date`, `end_date`, `info1`, `info2`, `location`, `town`, `region`, `country`, `postal_code`, `postal_box`, `uda` |
| `tekla_save_model` | WRITE | Save the open Tekla model (recommended before large changes; the Open API has no undo). | `comment` |
| `tekla_set_workplane` | WRITE | Set Tekla's current work plane (affects the Tekla UI only; tekla_* tools always use global coordinates). global=true restores the global plane. | `global`, `origin_mm`, `axis_x`, `axis_y` |
| `tekla_get_workplane` | READ | Current Tekla work plane (origin in mm and unit axes, expressed in global coordinates) and whether it is the global plane. | - |

## Query

| Tool | Level | What it does | Parameters (* = required) |
|---|---|---|---|
| `tekla_find_objects` | READ | Find objects in the open Tekla model by type, profile, material, name, class, phase, user attribute, bounding box or current selection. Returns a page of brief rows (guid, id, type, name, profile, material, class, phase, positions) plus the total match count. Set include_quantities for weight_kg, length_mm, area_mm2, volume_mm3 per object (slower). Coordinates are global, in mm. | `types`, `profile`, `material`, `name`, `class`, `phase`, `uda`, `selection`, `bbox`, `offset`, `limit`, `include_quantities` |
| `tekla_get_objects` | READ | Full details for objects by GUID: brief fields, quantities (weight_kg, length_mm, area_mm2, volume_mm3), geometry (beam start/end, plate contour, bolt positions, bounding box), all user-defined attributes, and optional report properties. Coordinates are global, in mm. | `guids`*, `report_properties` |
| `tekla_get_report_properties` | READ | Read any Tekla report properties for objects by GUID (e.g. WEIGHT kg, WEIGHT_GROSS kg, LENGTH mm, AREA mm2, VOLUME mm3, PROFILE, MATERIAL, PART_POS, ASSEMBLY_POS). Each value is returned as number or text as Tekla provides it; null when the property is not available for that object. | `guids`*, `names`* |
| `tekla_get_selection` | READ | List the objects currently selected in the Tekla model view (brief rows, paged). Coordinates are global, in mm. | `offset`, `limit`, `include_quantities` |
| `tekla_select_objects` | READ | Select objects by GUID in the Tekla model view (replaces the current selection). Changes only the UI selection, not the model. | `guids`* |
| `tekla_get_assembly` | READ | Assembly of a part, rebar or assembly GUID: the assembly, its main part, secondary parts (with quantities), sub-assemblies, bolts, welds, and the count/weight of reinforcement in its parts. Coordinates are global, in mm. | `guid`* |
| `tekla_list_grids` | READ | List grids with their raw coordinate/label strings and every grid plane (label, axis x/y/z, coordinate_mm along that axis). Coordinates are global, in mm. | - |
| `tekla_list_catalog` | READ | List profiles, materials, bolts or rebar sizes available in the current Tekla environment (SE_Asia), with wildcard name filter and paging. Use it to check a profile/material name before creating objects. | `kind`*, `filter`, `offset`, `limit` |

## Data / reports

| Tool | Level | What it does | Parameters (* = required) |
|---|---|---|---|
| `tekla_quantity_summary` | READ | Sum quantities of filtered objects grouped by chosen fields: object_count, bar_count (rebar), total_length_mm, total_weight_kg, total_area_mm2, total_volume_mm3, plus a grand total. Values come from Tekla report properties WEIGHT, LENGTH, AREA, VOLUME. Default: all parts grouped by report_profile and material, which matches Tekla's Material List report (report_profile = Tekla PROFILE report property, e.g. "250x500"; profile = the entered profile, e.g. "500*250"). For reinforcement use types ["rebar"] (profile = bar size, material = grade). | `types`, `profile`, `material`, `name`, `class`, `phase`, `uda`, `selection`, `bbox`, `group_by` |
| `tekla_export_data` | READ | Export a part list, assembly list, material list (grouped by material) or BOQ (grouped by report_profile + material, as in Tekla's Material List) of filtered objects to CSV, XLSX or JSON. Files go to the export folder (settings.json exportDir, default Documents\TeklaMcp\exports); an existing file is never overwritten. Units: mm, kg, mm2, mm3. Creates a file only; the model is not changed. | `types`, `profile`, `material`, `name`, `class`, `phase`, `uda`, `selection`, `bbox`, `kind`*, `format`*, `file_name`* |
| `tekla_run_report` | READ | Run a Tekla report template (e.g. "Part List", "Material List", "Part List.xls") for the whole model or the current selection. The file is written to the model's Reports folder (never overwrites); text output is previewed. An unknown template name returns the list of available templates. | `template`*, `file_name`, `selected`, `title1`, `title2`, `title3` |

## Create

| Tool | Level | What it does | Parameters (* = required) |
|---|---|---|---|
| `tekla_create_beam` | WRITE | Create a beam between two points. | `profile`*, `material`*, `name`, `class`, `finish`, `position`, `uda`, `cast_unit_type`, `part_number`, `assembly_number`, `pour_phase`, `phase`, `start_offset_mm`, `end_offset_mm`, `start_mm`*, `end_mm`* |
| `tekla_create_column` | WRITE | Create a column from a base point up to a top point (or base + height_mm along global Z). | `profile`*, `material`*, `name`, `class`, `finish`, `position`, `uda`, `cast_unit_type`, `part_number`, `assembly_number`, `pour_phase`, `phase`, `start_offset_mm`, `end_offset_mm`, `base_mm`*, `top_mm`, `height_mm` |
| `tekla_create_plate` | WRITE | Create a contour plate from 3+ corner points; profile gives the thickness (e.g. "PL20"). | `profile`*, `material`*, `name`, `class`, `finish`, `position`, `uda`, `cast_unit_type`, `part_number`, `assembly_number`, `pour_phase`, `phase`, `contour_mm`* |
| `tekla_create_polybeam` | WRITE | Create a polybeam (continuous beam along a polyline) from 2-99 contour points; each point may carry a chamfer (line, rounding, arc, ...). polybeam_type: beam (default), column, panel, strip_footing. | `profile`*, `material`*, `name`, `class`, `finish`, `position`, `uda`, `cast_unit_type`, `part_number`, `assembly_number`, `pour_phase`, `phase`, `contour_points`*, `polybeam_type` |
| `tekla_create_bolts` | WRITE | Create a bolt group connecting parts. kind=array: dist_x_mm/dist_y_mm are spacings (Tekla bolt array); xy_list: one x/y pair per bolt; circle: number_of_bolts + diameter_mm. Bolt standard and size are checked against the bolt catalog. Defaults: bolt and nut on, washers off, holes in all parts. | `kind`*, `part_to_bolt_to_guid`*, `part_to_be_bolted_guid`, `first_point_mm`*, `second_point_mm`*, `bolt_standard`*, `bolt_size_mm`*, `dist_x_mm`, `dist_y_mm`, `number_of_bolts`, `diameter_mm`, `tolerance_mm`, `bolt`, `nut`, `washers` |
| `tekla_create_weld` | WRITE | Create a weld between a main part and a secondary part. Weld types: fillet, bevel_groove_single_v_butt, square_groove_square_butt, plug, ... (Tekla WeldTypeEnum names without WELD_TYPE_). | `main_part_guid`*, `secondary_part_guid`*, `size_above_mm`*, `type_above`, `size_below_mm`, `type_below`, `shop_weld` |
| `tekla_create_rebar` | WRITE | Create reinforcement in a concrete part. kind=set (default): a Tekla rebar set from leg_faces + guidelines; Tekla generates the bars on commit, and the cover of each leg face is measured from the bars and corrected to cover_mm. Bar ends stop at Tekla's own end cover (not set by this tool). kind=single / group: points_mm is the bar shape polygon; a group is distributed from start_mm to end_mm at target spacing_mm. Grade + size are checked against the rebar catalog. Cover, spacing, offsets and hooks come only from the caller. | `kind`, `leg_faces`, `guidelines`, `layer_order_number`, `close_shape`, `father_part_guid`*, `points_mm`, `grade`*, `size`*, `name`, `class`, `start_mm`, `end_mm`, `spacing_mm` |
| `tekla_create_grid` | WRITE | Create a grid. Coordinates use Tekla grid syntax (first value absolute, then spacings, n*spacing allowed), e.g. coordinate_x "0 4*6000", label_x "A B C D E". | `coordinate_x`*, `coordinate_y`*, `coordinate_z`*, `label_x`*, `label_y`*, `label_z`*, `origin_mm`, `name` |
| `tekla_create_assembly` | WRITE | Build an assembly: the main part's assembly receives the given parts as secondaries (optionally renamed). | `main_part_guid`*, `secondary_part_guids`*, `name` |
| `tekla_add_to_assembly` | WRITE | Add parts as secondaries to an existing assembly (given by the assembly GUID or any part in it). | `target_guid`*, `part_guids`* |

## Rebar

| Tool | Level | What it does | Parameters (* = required) |
|---|---|---|---|
| `tekla_create_rebar_end_detail` | WRITE | Add an end detail modifier (hook, cranking or threading) to the bar ends of a rebar set that the curve crosses. Standard hook shapes use Tekla's own dimensions; give angle/radius/length with custom_hook. Values not given are left to Tekla. | `rebar_set_guid`*, `curve_mm`*, `bars_affected`, `first_affected_bar`, `hook`, `cranking`, `threading` |
| `tekla_create_rebar_splitter` | WRITE | Split the bars of a rebar set where the curve crosses them, with a lap or a crank. | `rebar_set_guid`*, `curve_mm`*, `bars_affected`, `first_affected_bar`, `split_type`*, `lapping`, `cranking`, `split_offset_mm`, `stagger_type`, `stagger_offset_mm` |
| `tekla_create_rebar_property_modifier` | WRITE | Change name, grade, size or class of the bars of a rebar set that the curve crosses. Grade + size are checked against the rebar catalog. | `rebar_set_guid`*, `curve_mm`*, `bars_affected`, `first_affected_bar`, `properties`*, `grouping_type` |
| `tekla_create_rebar_set_addition` | WRITE | Add leg faces to an existing rebar set: extra bar legs at the bar ends (a face across the bar ends, not parallel to the bars). Each face's cover is measured after apply and reported (not corrected: Tekla modifies additions wrongly). | `rebar_set_guid`*, `leg_faces`* |
| `tekla_get_rebar_details` | READ | Details of a rebar set (properties, leg faces with measured cover, guidelines and spacing, modifiers, additions, totals of the generated bars), a rebar modifier, a rebar set addition, or a single rebar / rebar group (quantities, owning set, bar geometry). Set include_bar_geometry for bar polylines (paged by bar_limit). Coordinates are global, in mm. | `guid`*, `include_bar_geometry`, `bar_limit` |

## Validation

| Tool | Level | What it does | Parameters (* = required) |
|---|---|---|---|
| `tekla_validate_model` | READ | Check numbering and assemblies of filtered parts (default: all parts): parts whose numbering is not up to date, parts without an assembly mark or part mark (Tekla shows "(?)"), and model-wide assemblies without a main part. Returns counts and a page of the parts with issues. Read-only; does not run numbering. | `types`, `profile`, `material`, `name`, `class`, `phase`, `uda`, `selection`, `bbox`, `offset`, `limit` |
| `tekla_clash_check` | READ | Run Tekla's clash check between native parts of the given objects (guids, or a filter; default: all parts). Returns each clash with type (clash, cutthrough, isinside, exactmatch, mindistance, ...) and both objects (no clash size: the API does not provide it). min_distance_mm > 0 also reports objects closer than that distance. Tekla checks the objects selected in the model view, so the selection is replaced during the run and restored afterwards. The model is not changed. The run is stopped after 55 s (settings.json teklaTimeoutSeconds - 5); then results are partial. | `types`, `profile`, `material`, `name`, `class`, `phase`, `uda`, `selection`, `bbox`, `offset`, `limit`, `guids`, `min_distance_mm` |

## Drawing

| Tool | Level | What it does | Parameters (* = required) |
|---|---|---|---|
| `tekla_list_drawings` | READ | List drawings in the open model (drawing list): drawing_id, type (ga, assembly, single_part, cast_unit, multi), mark, name, titles, up-to-date status, issued/locked/frozen flags, whether it is open, dates and sheet size in mm. Filters: types, mark/name wildcards, up_to_date, issued. Drawings are referenced by drawing_id from tekla_list_drawings ("type\|mark\|created"; the Open API has no drawing GUID). | `offset`, `limit`, `types`, `mark`, `name`, `up_to_date`, `issued` |
| `tekla_get_drawing` | READ | Details of one drawing: list fields, its views (name, type, scale, size in mm) and the model objects it shows (brief rows, paged). Drawings are referenced by drawing_id from tekla_list_drawings ("type\|mark\|created"; the Open API has no drawing GUID). | `offset`, `limit`, `drawing_id`* |
| `tekla_open_drawing` | READ | Open a drawing in the Tekla drawing editor (UI only; nothing is saved or changed). Needed before tekla_add_drawing_text. Close it with tekla_close_drawing. Drawings are referenced by drawing_id from tekla_list_drawings ("type\|mark\|created"; the Open API has no drawing GUID). | `drawing_id`* |
| `tekla_create_drawing` | WRITE | Create a drawing with a drawing attributes file (default "standard"). kind=ga needs name; assembly, single_part and cast_unit need part_guid (the part's assembly / the part / its cast unit) and up-to-date numbering. Optionally open it in the editor. | `kind`*, `part_guid`, `name`, `attributes`, `open` |
| `tekla_modify_drawings` | WRITE | Change drawing name and titles. The preview shows from -> to for every drawing. | `drawing_ids`*, `set`* |
| `tekla_add_drawing_text` | WRITE | Add a text annotation to the sheet of the drawing that is open in the editor, at point_mm [x, y] in sheet coordinates (mm from the sheet's lower-left corner). Save it by closing the drawing with save=true. | `drawing_id`*, `text`*, `point_mm`* |
| `tekla_close_drawing` | WRITE | Close the drawing editor. save=true (default) saves the open drawing; save=false discards its unsaved changes. | `save` |
| `tekla_update_drawings` | WRITE | Update drawings (same as Update in the drawing list). The drawings must not be open, and numbering must be up to date. | `drawing_ids`* |
| `tekla_issue_drawings` | WRITE | Issue (issue=true, default) or unissue (issue=false) drawings. | `drawing_ids`*, `issue` |
| `tekla_delete_drawings` | DESTRUCTIVE | Delete drawings (max 200). An open drawing cannot be deleted. | `drawing_ids`* |
| `tekla_run_numbering` | WRITE | Run Tekla numbering with the model's numbering settings. scope=modified (default) numbers new and changed objects; scope=full renumbers everything (existing marks may change). Needed before assembly, single-part and cast-unit drawings. The Open API has no numbering call, so this runs Tekla's numbering command through a temporary macro file in the XS_MACRO_DIRECTORY modeling folder (deleted afterwards). | `scope` |

## Export

| Tool | Level | What it does | Parameters (* = required) |
|---|---|---|---|
| `tekla_export_ifc` | READ | Export the model (or the objects selected in Tekla) to IFC 2x3, IFC4 or IFC4.3 with Tekla's IFC export: global or work-plane coordinates, layers by name, colors by class, optional bolts/welds/rebars/grids/assemblies. Tekla also writes a .htm summary and a .partReport next to the .ifc. Output goes to a new folder in the export folder (settings.json exportDir, default Documents\TeklaMcp\exports); an existing folder is never overwritten. The model is not changed. | `file_name`*, `version`, `view`, `selection`, `base_point`, `bolts`, `welds`, `rebars`, `grids`, `assemblies` |
| `tekla_export_nc` | READ | Create NC files (DSTV) for steel parts of the model or of the objects selected in Tekla, with an NC settings file of the environment (SE_Asia: "DSTV for Profile", "DSTV for Plate", "DSTV for Angle"; an unknown name returns the list). Numbering must be up to date. Output goes to a new folder in the export folder (settings.json exportDir, default Documents\TeklaMcp\exports); an existing folder is never overwritten. The model is not changed. | `folder_name`*, `settings`*, `selection` |
| `tekla_export_drawings` | READ | Export drawings to PDF, DWG or DXF (1-5 per call, by drawing_id from tekla_list_drawings). The Open API cannot do this in Tekla 2026, so the server drives Tekla's own Document manager > Print / Export with a temporary macro (5-10 s per drawing, over 30 s for a large GA sheet; Tekla's Document manager and dialogs open briefly, and they remember the folder and options used). Each file is identified by the drawing's plot file name (Tekla's naming); the Document manager row order is not predictable, so wrong rows are retried and their files deleted; the Educational license adds a watermark to PDFs. No drawing may be open in the editor. Output goes to a new folder in the export folder (settings.json exportDir, default Documents\TeklaMcp\exports); an existing folder is never overwritten. The model is not changed. | `folder_name`*, `drawing_ids`*, `format` |

## Modify

| Tool | Level | What it does | Parameters (* = required) |
|---|---|---|---|
| `tekla_modify_objects` | WRITE | Change attributes of objects by GUID (max 500). Parts: profile, material, name, class, finish, position, cast_unit_type, part/assembly numbering, pour_phase, beam start/end points and offsets, plate/polybeam contour. Grids: coordinates and labels. Any object: phase, uda. Rebar and rebar sets: size, grade, name, class (bars generated by a set are refused: change the set or add a property modifier). Any object: uda. The preview shows from -> to for every object. | `guids`*, `set`* |
| `tekla_move_objects` | WRITE | Move objects by a vector (global mm). Max 500 objects. | `guids`*, `vector_mm`* |
| `tekla_copy_objects` | WRITE | Copy objects by a vector (global mm); count > 1 makes repeated copies at 1x, 2x, ... the vector. Returns the new GUIDs. | `guids`*, `vector_mm`*, `count` |
| `tekla_transform_objects` | WRITE | Rotate objects about an axis (axis_point_mm + axis_direction, angle_deg, right-hand rule) or mirror them in the vertical plane through a line in the global XY plane (mirror_point_mm + angle_deg of the line to global X). copy=true keeps the originals and creates transformed copies. Beam ends and plate/polybeam contours are checked after apply. | `guids`*, `operation`*, `axis_point_mm`, `axis_direction`, `mirror_point_mm`, `angle_deg`*, `copy` |
| `tekla_delete_objects` | DESTRUCTIVE | Delete objects by GUID (max 500). Bolts, welds, rebar and rebar sets (with their bars, modifiers and additions) attached to deleted parts or sets may be deleted too; the preview lists them. Bars generated by a set cannot be deleted alone. | `guids`* |
| `tekla_batch_execute` | DESTRUCTIVE | Run up to 100 model write steps (create beam/column/plate/bolts/weld/rebar/grid, assemblies, modify, move, copy, delete) with ONE preview and ONE confirm_token. Later steps can use objects created by earlier steps via "{{stepN.guid}}" / "{{stepN.guids[K]}}"; such steps are only argument-checked in the preview (marked deferred). Apply runs the steps in order and STOPS at the first error or read-back mismatch; completed steps stay (no undo). Treated as DESTRUCTIVE: the preview lists every step and every object to be deleted. | `steps`* |

