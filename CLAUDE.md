# CLAUDE.md — Tekla Structures MCP Server

Read `PLAN.md` before any work. It is the approved architecture and phase plan.

## Project

MCP server (`TeklaMcp.exe`) that connects Claude Desktop and Claude Code to Tekla Structures 2026 through the Tekla Open API. Delivered with a Windows `.exe` installer so others can install it.

- Language/runtime: C#, .NET Framework 4.8, x64 console app
- Tekla Open API: NuGet `Tekla.Structures*` 2026.0.3 (compile-time only, `Private=false`)
- Runtime Tekla DLLs: resolved from the local Tekla Structures 2026 installation (AssemblyResolve). Do not ship Trimble DLLs.
- Transport: MCP over stdio (JSON-RPC 2.0)
- Installer: Inno Setup 6, per-user install, no admin
- Tekla environment: SE_Asia (South-East Asia; no separate Thailand environment exists)

## Current status (handoff)

- Phase 0 done (2026-11-25). Results in `PLAN.md` §7.
- Phase 1 approved (2026-11-25): MCP stdio server, worker process, safety gate, audit log, `tekla_status`.
- Phase 2 built (2026-11-25): 12 read-only query/data tools; `tests\integration\phase2.ps1` passes; quantities match Tekla Material List. Approved.
- Phase 3 built (2026-11-26): 15 two-step write tools (28 tools total); `tests\integration\phase3.ps1 -Apply` passes on SSMC_Tekla (creates MCP_TEST* at x ≥ 100 m, deletes them). Approved 2026-11-26.
- Phase 7a built (2026-11-26): `--register|--unregister desktop|code|all`, `--readonly on|off`, `--doctor`; `installer\TeklaMcp.iss` → `build.ps1 -Installer` → `dist\TeklaMcp-Setup-<ver>.exe`. Silent install/uninstall tested (Desktop + Code entries added/removed, other servers kept). User tested the wizard install: passed (2026-11-26).
- Phase 8 built (2026-11-26): `docs\README.th.md`, `docs\TOOLS.md` (generated from tools/list), `docs\SAFETY.md`, `tests\CHECKLIST.md`; automated checklist A1–A5, A7 pass. Approved 2026-11-26; pushed to GitHub. Round 1 complete.
- Round 2 approved 2026-11-26: Phase 4 → 5 → 6 → 7b, each ends with report + approval. Decisions D8–D12 in `PLAN.md` §8.
- Phase 4 built (2026-11-26): `tekla_validate_model`, `tekla_clash_check` (30 tools); `tests\integration\phase4.ps1` read-only and `-Apply` (known clash on 2 test beams, run with permission 2026-11-26) pass. Approved 2026-11-26.
- Phase 5 built (2026-11-26): 11 drawing/numbering tools (41 total); `tests\integration\phase5.ps1` read-only and `-Apply` (without numbering, permission 2026-11-26) pass; `tests\integration\phase5-extra.ps1` (user asked 2026-11-26) passes: real numbering run (87 parts numbered, macro removed), assembly + single-part drawings of a test steel beam, text survives save + reopen (checked with spike probe6). SSMC_Tekla is now fully numbered (not saved). Full numbering tested (`numbering-full.ps1`). Approved 2026-11-26.
- Phase 6 in progress (2026-11-26): `tekla_export_ifc` (2x3/4/4.3) and `tekla_export_nc` built (43 tools); `tests\integration\phase6.ps1` files-only and `-Apply` (NC with steel test parts, permission 2026-11-26) pass. `tekla_export_drawings` (PDF/DWG/DXF via WPF macro, 44 tools) passes in `phase6.ps1` (2 PDFs, DWG, DXF, correct drawings, no dialogs left). Extra tests (user asked): GA [1] PDF (1.6 MB, 48 s), 5 drawings in one call (70 s), filtered Document manager category → wrong file deleted + error, then fixed by resetting the category in the macro. With screen access: sorted list and multidrawing tested → row order is not predictable, so the tool now guesses a row, identifies each file by `Drawing.GetPlotFileName(false)`, keeps files of requested drawings, deletes others and retries (max 10 rows per drawing); multidrawing + GA + 2 CU exported correctly; 5 drawings with shuffled order correct in 65 s. Approved 2026-11-26.
- Phase 7b built (2026-11-26): `tekla_batch_execute` (45 tools; D15: model write tools, `{{stepN.guid}}` refs, stop on first failure, ≤100 steps, DESTRUCTIVE level, one audit entry). 90 unit tests; `tests\integration\phase7b.ps1` preview and `-Apply` (permission 2026-11-26: 9-step batch with refs applied in 0.9 s and deleted its own objects; failing batch stopped at step 2, step 1 kept) pass. Approved 2026-11-26. Round 2 complete; pushed to GitHub.
- Round 3 plan approved 2026-11-28 (`PLAN.md` §10, D16–D18): Phase 9 → 16, MCP tools only, each phase ends with report + approval; ask before push. D17: new RC parts default `CastUnitType = CAST_IN_PLACE`. D18: drawing revision dropped (no public API). Phase 9 spike S9 (RebarSet) has apply permission on SSMC_Tekla at x ≥ 100 m.
- Phase 9 built (2026-11-28): `tekla_create_rebar` defaults to `kind=set` (leg faces + guidelines, cover measured from the bars and corrected), `tekla_create_rebar_end_detail`, `_splitter`, `_property_modifier`, `_set_addition`, `tekla_get_rebar_details` (50 tools). Modify/move/copy/delete and bbox/selection find know sets. 102 unit tests; `tests\integration\phase9.ps1` preview and `-Apply` (permission 2026-11-28) pass. Approved 2026-11-28.
- Phase 10 built (2026-11-28): part fields `cast_unit_type` (D17 default for concrete), `part_number`/`assembly_number`, `pour_phase`, `phase`, beam offsets in create + modify; `tekla_create_polybeam`, geometry/grid modify, `tekla_transform_objects` (rotate/mirror, copy), `tekla_get_project_info`/`tekla_set_project_info` (54 tools). 105 unit tests; `tests\integration\phase10.ps1` preview and `-Apply` (permission 2026-11-28; info2 changed and restored) pass. Approved 2026-11-28.
- Phase 11 built (2026-11-28): single/group hooks, offsets, on/from-plane offsets, exclude, spacing type, numbering, uda with full read-back; `tekla_create_rebar_mesh`, `tekla_create_rebar_splice`, `tekla_check_rebar`, `tekla_list_catalog kind=mesh` (57 tools). Fixes asked 2026-11-28: openings in check_rebar cover, rectangular mesh fit warning, bars extending into other parts listed apart (`extensions_are_issues`). 111 unit tests; spike S11 (`Probe16`) and `tests\integration\phase11.ps1` preview and `-Apply` (permission 2026-11-28) pass. Approved 2026-11-29.
- Phase 12 built (2026-11-29): `tekla_create_cut` (part/plane), `tekla_create_fitting`, `tekla_create_edge_chamfer`, `tekla_get_part_features`, `tekla_remove_from_assembly`, plate corner chamfers (`contour_points`) in create + modify, delete preview lists features (62 tools). 112 unit tests; `tests\integration\phase12.ps1` preview passes; apply test run step by step through the MCP tools (permission 2026-11-29) and checked on the Tekla screen; plane-cut origin check fixed after the run and rechecked (read-back ok); skewed fitting and straight/bevelled chamfer ends tested. Approved 2026-11-29.
- Phase 13 built (2026-11-29): spike S13 (`Probe18`); `tekla_list_catalog kind=component`, `tekla_create_component` (connection/detail, attribute file + overrides, status/children check, unsolvable component deleted again), `tekla_get_component`, modify of component attributes, bolt groups and welds, delete preview lists component children (64 tools). 114 unit tests; `tests\integration\phase13.ps1` preview passes; apply test run step by step through the MCP tools (permission 2026-11-29): 144 with tpl1 20 → PLT20, modify 25 → PLT25, 1004 (44 children), unsolvable 144 → error + deleted, bolt M20→M16/tol 3/washers, weld 6→8 bevel site, batch column+beam+144 with step refs; cleanup verified. Follow-up (user asked 2026-11-29, spike S13b `Probe19`): `kind=component` (input points/objects; S98 with 2 points → 11 children, input points read back), `kind=seam` (not verified: no SE_Asia item works as a seam; the test seam failed with STATUS_ERROR and was deleted again), plugin XML attribute files (MeshBars: 145 of 162 values read), delete preview of a part lists its components (beam with 144 → connection + children; the connection is deleted with the beam). 115 unit tests. Approved 2026-11-29.
- Phase 14 built (2026-11-29), approved 2026-11-29: spikes S14 (`Probe20`) and S14b (`Probe21`); 9 new tools: `tekla_get_drawing_objects`, `tekla_check_drawing_marks`, `tekla_create_drawing_view`, `tekla_modify_drawing_view`, `tekla_add_drawing_dimensions`, `tekla_add_drawing_marks` (one mark per call), `tekla_modify_drawing_objects`, `tekla_delete_drawing_objects`, `tekla_arrange_drawing`; `tekla_create_drawing` makes several drawings, create/modify drawings set UDAs (73 tools). User decision: these write tools open the drawing themselves without showing it and close it with save. 119 unit tests; `phase14.ps1` is preview only. Apply tests 1 and 2 (through MCP) found wrong results, some reported as OK; test 3 passed for everything it covered; the dimension id test passed but found a wrong read-back, and a move check was added later; test 4 passed for both fixes (details and limits in the drawing pitfalls below).
- Scope of first round: Phase 0–3 + installer (7a) + docs (8). Round 2: Phase 4–7b.
- Build: `powershell -ExecutionPolicy Bypass -File build.ps1 [-Smoke] [-Installer]` (restore → build → unit tests → optional stdio smoke test → optional installer).

## Decisions

| # | Topic | Status |
|---|---|---|
| D2 | MCP layer | Approved: hand-written JSON-RPC on Newtonsoft.Json 13.0.4 (same version as Tekla bin) |
| D5 | Test model | `C:\TeklaStructuresModels\SSMC_Tekla` (user-given test model) |
| D6 | Environment | Approved: SE_Asia |
| D7 | Tool text language | Approved: English |

## Working rules

1. Follow only what the user asked. Propose extras as options; do not implement them unasked.
2. Do not guess. If an API, path, or requirement is unclear, verify (reflection on the DLL, Tekla docs at developer.tekla.com) or ask the user.
3. Never invent Tekla API members. Confirm each one against the 2026.0.3 assemblies before use.
4. If a planned API does not exist or fails, report it with alternatives. Do not silently switch approach.
5. End each phase with: build passes → test against the model copy → report results → wait for approval.
6. Keep answers short and factual. Separate "what the user asked" from "what Claude proposes".
7. Git: commit before starting each new phase. After the last phase of a round is approved (round 1: Phase 8; round 2: Phase 7b), push to `https://github.com/ThiradetK/Tekla-MCP-Mos.git`. No other pushes. Stage explicit paths; the user's own `skills/` folder is not part of the commits.

## Tekla model safety (mandatory)

- Test only on a **copy** of the model. Never open or modify the original.
- Every create/modify/delete tool uses two steps: `mode: "preview"` returns changes + `confirm_token`; `mode: "apply"` requires that token.
- After apply: `CommitChanges()`, read the objects back from the model, compare with the request, report the result.
- Never call apply on the user's behalf without explicit permission in the conversation.
- Delete requires the full object list in the preview.
- Write an audit log entry for every write.
- The Open API has no undo. Recommend saving the model before large changes.

## Code rules

- stdout carries MCP messages only. Logs go to file (`%LOCALAPPDATA%\TeklaMcp\logs\`) and stderr.
- All Tekla API calls run in the `TeklaMcp.exe --worker` child process, one at a time on its single thread. The server process never loads Tekla. The server replaces the worker when it reports `reset` (Tekla not reachable or connection stale) and retries once; write tools must pass `retryOnReset: false`.
- Units: mm, kg, degrees. Label units in every field.
- Reference objects by GUID; include ID as secondary info.
- Query tools must support limit/paging.
- Tool names start with `tekla_`.

## Machine notes

- Project folder: `D:\0_Project\MCP\Tekla` (git repo, branch `main`)
- Tekla Structures 2026 SP6.1 (Educational version): `C:\Program Files\Tekla Structures\2026.0\bin`. `Tekla.Structures.dll` is in `bin\Net48Runtime\`. Found via registry `HKLM\SOFTWARE\Trimble\Tekla Structures\2026.0\setup` (MainDir + TSVersionDir).
- .NET SDK 10.0.404 and Inno Setup 6.7.3 (`%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe`) installed. User NuGet config has no sources → repo `nuget.config` points to nuget.org.
- Claude Desktop is the MS Store build. The config it actually loads: `%LOCALAPPDATA%\Claude-Data\claude_pzs8sxrjxfjjc\claude_desktop_config.json`. The copies under `%APPDATA%\Claude\` and `Packages\Claude_pzs8sxrjxfjjc\LocalCache\Roaming\Claude\` are not read.
- Claude Code: `tekla` registered with `claude mcp add -s local` (this project only).
- Ask before installing anything.

## Tekla API pitfalls (found in Phase 0–1)

- The API writes "Connection failed …" to stdout when Tekla is not running → `Program.cs` keeps the raw stdout for MCP and sends `Console.Out` to stderr.
- `TeklaStructuresInfo` / `TeklaStructuresSettings` static constructors fail permanently if Tekla is not running → call `Model.GetConnectionStatus()` first.
- The API's remoting connection is process-wide static state that never resets: a process that first ran while Tekla was closed never connects, and after a Tekla restart every call fails with "Cannot find remote object". Hence the worker process (tested 2026-11-25: both cases recover).
- `TeklaStructuresSettings.GetAdvancedOption` returns `true` even for unknown names.
- No API for the environment name → derived from `XS_SYSTEM` paths.
- `ProfileItem` has no name; use `CatalogHandler.GetLibraryProfileItems()` → `LibraryProfileItem.ProfileName`.
- `ModelHandler.IsModelOpen` and `Operation.SaveModel` do not exist; save is `ModelHandler.Save(comment, user)`.
- Report property units: WEIGHT kg, LENGTH mm, AREA mm², VOLUME mm³.
- Rebar groups: `WEIGHT`/`LENGTH` are for ONE bar; use `WEIGHT_TOTAL` and LENGTH × `GetNumberOfRebars()`. `NUMBER` is not the bar count.
- Rebar sets: query `typeof(Reinforcement)` to get the generated bars (enum `REBARGROUP` misses them).
- Tekla reports group by the `PROFILE` report property (e.g. "250x500"), not `Profile.ProfileString` ("500*250") → field `report_profile`.
- `Model.GetReportPropertyDouble(ids, prop)` silently drops objects without the property → check the count, fall back per object.
- `RebarGroup.Insert` throws "Required information missing - RadiusValues" if `RadiusValues` is empty → set it from the catalog `RebarItem.BendRadius`. `Insert` also returns false (no message) when `Class` is not set.
- `Assembly.Add` + `Modify` return true but do nothing for a part that is a secondary of another assembly (e.g. shop-welded, the weld tool's default) → the assembly tool refuses such parts in preview.
- `Delete()` returns false for bolts/welds/rebar already removed with their parent part → judge deletes by read-back.
- Clash check works from the external worker: `Events.ClashDetected` / `ClashCheckDone` + `Register()`. It checks the objects selected in the model view (`UI.ModelObjectSelector.Select`), so save and restore the user's selection. SSMC_Tekla has 0 clashes (no intersecting part pairs).
- Clash events carry objects with only the identifier (Name reads "BEAM") → `Model.SelectModelObject(id)` before reading fields. `ClashCheckData.Overlap` = 0 and `GetIntersectionBoundingBoxes` returns an empty list for two crossing beams → no clash size is reported.
- `ModelObject.Delete()` clears the object's Identifier (GUID becomes all zeros) → take GUIDs before deleting.
- Numbering: only `Operation.IsNumberingUpToDate(All)`; no API runs numbering. Unnumbered marks show "(?)" in ASSEMBLY_POS / PART_POS. `tekla_run_numbering` writes a temporary macro using commands from Tekla's shipped macros: `akit.Callback("acmd_partnumbers_all", "" | "full", "main_frame")` (+ `PushButton("warning_ok", "full_numbering_ok")` for full).
- Proof that numbering ran: Tekla rewrites `<model>\logs\numberingresults.log` (full run shows "Diagnose & Repair Numbering: All"; written even when nothing needs numbering). `tekla_run_numbering` waits for it and returns the counts. Full numbering on an already numbered SSMC_Tekla changed 0 marks; drawings stayed up to date (`tests\integration\numbering-full.ps1 [-Scope modified]`).
- `XS_MACRO_DIRECTORY` = `C:\ProgramData\...\environments\common\macros` (writable) ; `...\bin\Env\Common\Macros\` (not writable). `Operation.RunMacro("file.cs")` runs from `<dir>\modeling`; `IsMacroRunning()` is false right after start, so poll the result.
- Drawings have no public GUID/Identifier → `drawing_id` = type|mark|CreationDate. `UpdateDrawing` and `Delete` refuse the open drawing; `SetActiveDrawing` throws if not up to date.
- IFC: `CreateIFC4ExportFromAll/Selected` with `IFCExportVersionEnum.IFC2x3` still writes `FILE_SCHEMA(('IFC4'))` → use `CreateIFC2x3Export` for 2x3. IFC43 writes `IFC4X3_ADD2`. Tekla also writes `<name>.htm`, `<name>.partReport` and a shared `ifc4export.js` → each export gets its own new folder. SSMC full IFC4 ≈ 1.6 MB in 4–11 s.
- NC: settings names are per environment (SE_Asia: "DSTV for Profile/Plate/Angle" `.ncfs` in XS_SYSTEM; default env uses "DSTV for profiles/plates"). `CreateNCFilesFromAll` returns false (no exception) for an unknown name; true with 0 files when there are no steel parts.
- PDF: `DrawingHandler.PrintDrawing(d, DPMPrinterAttributes{OutputType=PDF}, file)` returns true and DPMPrinterCommand.exe logs a clean run (`%LOCALAPPDATA%\Trimble\Tekla Structures\2026.0\Logs\DPMPrinter-*.log`, `printActive:true`), but no file is written — with or without the drawing open, both overloads, short path (tested 2026-11-26, Educational license).
  The API path launches `DPMPrinterCommand.exe`, which exits in ~4 s without loading settings. Printing from the UI (Document manager → right-click → Print → "Use one printer" → PDF file → Print) works in-process: writes `<model>\Plotfiles\Combined.pdf` (Educational watermark) and creates `attributes\<user>_PdfPrintOptions.xml`. The API call still fails after that file exists.
- NC: `CreateNCFiles*(settings, folder)` appends the file name to the folder string without a separator → pass a trailing `\` (files are named by part mark, e.g. `A6.nc1`).
- DWG/DXF: no API (print output types are Printer/PDF/Plot/Image) and no shipped macro exports drawings to DWG.
- Drawing PDF/DWG/DXF works with a WPF macro (`#pragma reference "Tekla.Macros.Wpf.Runtime"`, entry `Run(IMacroRuntime)`, `runtime.Get<IWpfMacroHost>()`) run by `Operation.RunMacro` — no window focus needed. Automation IDs come from `bin\Features\DocumentManagerFeature.dll`, `DPMPrinterFeature.dll`, `DrawingExport.UIFeature.dll` (UTF-16 strings `AID_*`). Views: `DocumentManager.MainWindow`, `DPMPrinterFeature.DPMPrinterViewWindow`, `DrawingExport.UIFeature.MainContentView` (not `DrawingDWGExport.MainWindow`). Command `wpf.InvokeCommand("CommandRepository", "Drawing.DrawingList")` opens the Document manager.
- Macro WPF pitfalls: `Find` is lazy; a wrong view/ID fails only at the action, after a 60 s timeout. Document manager search `SetText` does not filter until Enter; `DataGrid.NewSelection.With(string)` times out → select by row index (= `GetDrawings()` order) and verify the output file name starts with the mark. File type combo: `As.Selector.Select("DXF")` (`ComboBox.SetText` times out). Category list: `AID_DOCMAN_CategoryList` `As.Selector.Select(0)` = All documents, `Select(2)` = All drawings (select by name times out). Row order is NOT predictable (differs from `GetDrawings`, changes when drawings are added; multidrawings last; a user sort persists in `<model>\DocumentManagerDataGridSettings_<user>.xml`, written when the Document manager closes) → identify output by `Drawing.GetPlotFileName(false)` (exact file name, e.g. "PF13 - 1 - standard", GA "1 - Standard - Rev ", multidrawing "101 - Rev "). `AID_DOCMAN_ButtonSelectDrawings` is a toggle filter (state unreadable) — do not use. Search applies only on a real Enter (`KeyGesture("Enter")` has no binding; `InputTarget.Keyboard` does nothing). A failed step must stop the macro: each missing control costs 60 s on Tekla's main thread and blocks the worker. Tekla caches compiled macros by file name in `%LOCALAPPDATA%\Trimble\Tekla Structures\2026.0\Cache\MacroCacheFolder` → use fixed macro file names. Large GA PDF needs > 30 s → wait for the file per drawing (150 s). `MultiDrawing` has no public constructor (UI only). `AppActivate`/focus is refused by Windows while the user is active → prefer macros + `WM_CLOSE` over computer-use clicks. Print dialog closes with `View(...).As.Window.Close()`; the export window does not → `WM_CLOSE` to the "Export drawings as DWG/DXF/DGN" window. Macros run in `Tekla.Technology.Scripting.Sandbox`.
- Rebar sets (spike S9, `spike/ApiSpike/Probe15.cs`, 2026-11-28):
  - `Insert` returns true, but the child bars (`SingleRebar`, Father = part, Class from the set) exist only after `CommitChanges`. Reselect the set to read them.
  - Size "12" has a real diameter of 14 mm. The bars sit 25 mm (bar surface) from the leg face and from the face ends. This 25 mm is Tekla's default, not the part's cover. `RebarLegFace.AdditonalOffset` adds to it.
  - `GetRebarLegSurfaces()` is always empty (0 `RebarLegSurfaceObject` in SSMC_Tekla, which has 1751 sets).
  - Default spacing offsets drop bars (2 bars across 300 mm at 100 mm). Set `StartOffset`/`EndOffset` + types explicitly.
  - `FatherPart` stays null if not set.
  - Stirrup = 4 leg faces, `CloseShape=false` (5-point loop). `CloseShape=true` with the same faces gives a 3-point bar.
  - All three modifiers and `RebarSetAddition` insert. A splitter splits the child bars (2 → 4).
  - The bbox selector returns `RebarSet`, not its children; `typeof(Reinforcement)` returns the children and not the set → no double count.
  - `RebarSet` has no `WEIGHT_TOTAL` report property.
  - `RebarLegFace.Offset` is ignored (reads back 0), but `OffsetType` is honoured: with `FROM_LEGFACE_BAR_EDGE`, `AdditonalOffset` = cover exactly (no hidden 25 mm).
  - `Select()` does not return `LayerOrderNumber` (0) or the spacing zones (empty list), but `Modify()` after `Select()` keeps the spacing and applies the offset change.
  - Tekla flips `Reversed` on some leg faces of a 4-face stirrup (cover still right).
  - Standard hook shapes keep Tekla's own dimensions (90°: radius 24, length 125 for size 12). Only `CUSTOM_HOOK` keeps the given angle/radius/length.
  - `RebarSetAddition`: works only with a face across the bar ends (a face parallel to the bars adds nothing). It reads back with `Father` = null, and `Modify()` gives wrong covers (40 → 60 produced 18) → measure only, never correct.
  - A probe class with Tekla types in a field or generic constraint breaks `Main`'s JIT (FileNotFound before the resolver) → call it through a `NoInlining` wrapper.
- Rotate = `Operation.MoveObject/CopyObject(o, CS(p, X, Y), CS(p, R·X, R·Y))`; mirror = `MoveObjectMirror/CopyObjectMirror(o, x, y, radians)` in the current work plane (tools run in global). Both verified by beam ends / contour points (2026-11-28).
- `TeklaWrite` statics with Tekla types (e.g. delegate tables) break tool listing in the server process → schema data (field names) lives in `TeklaText`.
- Rebar mesh (spike S11 + apply test): `Insert` needs every attribute (4 overhangs, start/end offsets, hooks, Length/Width, NumberingSeries) and a non-empty `CatalogName` (a mesh catalog name or "USER_DEFINED"), else "required info missing". `Select()` returns `StartPoint`/`EndPoint` = null. A rectangular mesh is not trimmed to the cover (Length 6000 on a 6000 slab with 40 cover → 12 bars outside). SE_Asia mesh grade "R" is not in the rebar catalog (bend radius from the caller). Mesh `WEIGHT_TOTAL` (probe17, 2026-11-28): correct when the mesh grade + size is in the rebar catalog (USER_DEFINED H 12: 141.085 kg = 158.88 m x 0.888 kg/m, single and bulk, before and after commit); 0 when it is not (catalog mesh A13, grade R 13) → user decision: report Tekla's value as is.
- `RebarSplice(lap_both, parallel)` moves group 2 sideways by about one bar diameter (y −100 → −86) and laps both groups by LapLength/2 each.
- Single rebar / group hooks behave like rebar sets: standard shapes keep Tekla's dimensions; `CUSTOM_HOOK` keeps the given values.
- Rebar check: bars that continue into another part (footing starter bars) cross the surface → measure cover only at points inside the part, against faces parallel to each segment, plus both bar ends against all faces.
- `new Beam()` without `CastUnitType` reads back PRECAST (SSMC_Tekla: 742 CIP, 23 precast concrete parts).
- `CutPlane` reads back with its origin moved within the plane (to a part corner: 105800,0,0 → 105800,−150,−500) → compare the plane by normal distance, not by point. `Fitting` keeps its origin. A new `Beam` without position sits below its reference line (z −500..0 for 500*300); a new contour plate likewise.
- `EdgeChamfer` with end type FULL chamfers the whole edge, not only between the two points (2000 mm request → 5900 mm chamfer). STRAIGHT keeps exactly the two points (450 mm² × 2000 mm); BEVELLED with 100 mm bevels tapers the ends (0.84 of straight). A skewed fitting (45° in plan) cuts the end as expected (volume matches hand calculation).
- `computer-use open_application("Tekla Structures 2026")` starts a SECOND Tekla (setup dialog) when the running one is not frontmost → ask the user to bring the model window forward instead.
- Claude Desktop cannot be driven by computer use (its own window is refused); the Code tab shares Claude Desktop's MCP config, so testing "through Claude Desktop" = calling the tekla MCP tools from this session.
- Components (spike S13, `Probe18`, 2026-11-29): catalog has 887 items (394 connections, 394 components, 69 details, 19 custom parts, 11 drawing plugins); system items have empty `Name`, the name is in `UIName` ("End plate (144)"). SE_Asia has only `standard.<ext>` attribute files (`environments\se_asia\General\component_attribute_files`); XS_PROJECT/XS_FIRM empty. An attribute file lists every attribute as `joint_attributes.<name> <value>` (quoted = string, decimal point = double, else int; −2147483648 = default) → the only way to list attribute names.
  - `Insert` of connection 144 (column + beam, `standard`) → children exist right away, before `CommitChanges` (Fitting, 4 ControlPoint, plate, 3 welds, bolt array); status STATUS_OK. Detail 1004 + reference point → 44 children.
  - `GetAttribute` returns false for attributes still at default (196 of 419 found); after `SetAttribute("tpl1", 25.0)` + `Modify` it reads 25 and the plate becomes PLT25.
  - Bad input: no secondary → `Insert` throws ArgumentException "Required information missing"; unknown number or secondary = primary → false (STATUS_UNKNOWN); a geometry the component cannot solve → true with STATUS_ERROR and 0 children (stays in the model); a second 144 on the same pair without attributes → false. `LoadAttributesFromFile("no_such_file")` returns true → check the file exists yourself.
  - Plugin components (e.g. MeshBars, number −100000) keep attributes in XML files (`standard.MeshBars.MeshBarsForm.xml`): one element per attribute, distances in `<Millimeters>`. `GetAttribute` works with these names, but the XML value type is only a hint (BottDiaSec is `8` in the file, reads back as the string "16") → read with every type. Plugins share numbers (−100000/−200000): match them by `ComponentItem.Name`. Component children include `ControlPoint`s with an all-zero GUID.
  - Spike S13b: `Component(ComponentInput)` with `AddTwoInputPositions` works for S98 (11 children; `GetComponentInput` returns 1 item of 2 points); S45 refuses those inputs. The catalog has no SEAM type; every "seam" item failed as `Seam` (false, or "Automatic seam recognition" with STATUS_ERROR). `GetObjectsByBoundingBox` around a part returns its connections/details; deleting a connection's secondary part deletes the connection.
- Drawings (spike S14, `Probe20`, 2026-11-29; cast unit drawing of B27 with `standard` → one 3D view only):
  - Drawing CLOSED: reading views/objects works; view move/scale, dimensions, text, mark move/delete, dimension distance, text delete, `PlaceViews`, drawing UDA all return true and persist after reopen. `new Mark(part).Insert()` throws "Unsupported type! UNKNOWN" and `Create3dView` returns false → marks and new views need the drawing OPEN (`SetActiveDrawing(d, false)` works without showing it), then `CloseActiveDrawing(true)`.
  - Open: front, section (from a front view; from a 3D view throws `CannotCreateSectionViewFrom3dView`), detail and 3D views, part marks and rebar marks insert. Rebar mark content: quantity, shape, position, diameter, length, cc.
  - Drawing `Part.ModelIdentifier` has ID but GUID = 0 → `Model.SelectModelObject(ModelIdentifier)` resolves it. Rebar set objects (`ReinforcementSetGroup`) have ID 0 → no model link. Mark content often reads empty unless the mark was just inserted (not yet resolved). Drawing objects have no public identifier.
  - `DrawingHandler` lookup by `Mark` after close(save) failed once in the probe; lookup by type + creation date works.
  - First apply test (2026-11-29) FAILED; the spike S14 lines above checked only return values for mark move and `PlaceViews`. Spike S14b (`Probe21`) measured the effects (open, after close(save), reopened):
    - `GetRelatedObjects()` returns marks of ALL views → count only marks of the same view with `IsSameDatabaseObject` (matches exactly one across enumerations). Hash codes change on every enumeration; `GetView()` throws while the drawing is closed.
    - `Mark.Insert` puts the mark and its leader start at the view's (0,0) unless `InsertionPoint` and `LeaderLinePlacing` are set (setting both before `Insert` is NOT tested yet). In the new test drawing, marks Tekla placed itself read (0,0) with an empty box (no usable position); on PF.10 and PF.13 all 13 marks have real positions although the box is empty while closed.
    - `MoveObjectRelative` returns true but moves nothing (open or closed). `InsertionPoint` + `Modify` (open) moves the mark and persists.
    - `CreateDimensionSet` ignores the distance (±250 with "standard" attributes, −6250 without, placing Free). Commit, `Select`, set `Distance`, `Modify` → exact, persists.
    - `PlaceViews` works only with the drawing open. It skips views with `FixedViewPlacing` = true (section views) and can place views off the sheet (3D view at x = 492 on a 410 mm sheet).
    - The view insertion point is not the origin (front view at x = 200 → origin −32.6). Setting `Origin` + `Modify` is exact and persists. Width/Height read 0 while closed.
  - Second apply test (2026-11-29, through MCP on a new B27 drawing, deleted afterwards; results compared with the request by a separate read):
    - Correct: origin-only view move; section and detail views without a scale; part mark with `InsertionPoint` + `LeaderLinePlacing` set before `Insert`; mark move and delete; dimension distance 100 → 300; per-view mark counts (front 3, section 0, 3D 1); refusal of duplicate ids, "#2" ids, marks without a position and several mark targets; `PlaceViews` moved 3 views and the off-sheet section view was reported.
    - Wrong: scale + origin in one `Modify` → Tekla scales about the frame centre and ignores the origin (asked x = 20, got −125.4, later −146.2). View create reported this as OK: the `Point` passed to Tekla was also used for the comparison, so it was probably changed by Tekla (where is not proven). Never compare with an object that was given to Tekla.
    - Rebar mark: added at the requested insertion point, but the leader start differed (value not seen yet).
    - Side effects that were not shown: `PlaceViews` changed the 3D view scale 1:15 → 1:20; deleting a detail view also deleted its `DetailMark` in the front view.
  - Third apply test (2026-11-29, build 11:50:50, new B27 and B19 drawings made in one call, both deleted; results compared with the request by a separate read): create and modify with scale + origin together, scale only (origin stays), section/detail/top/back/bottom/3D views with a scale, part mark with insertion + leader points, 3-point dimension at 150, per-view mark counts, `PlaceViews` moves and the 3D scale change 1:15 → 1:20, detail mark deleted with its view (listed in the preview, then reported).
    - Rebar mark: Tekla ignores the requested leader start and uses its own point ((50,100) → (13,−167)); the tool reports this as a mismatch.
    - `DetailMark.CenterPoint` reads in sheet mm, not view mm (200 at 1:40 reads 5), so it is only used as an id.
    - Tekla does not return dimension segments in a fixed order. After this test the dimension id was changed to all points, sorted.
  - Dimension id test (2026-11-29, build 11:58:00, new B19 drawing, deleted afterwards; checked by separate reads): line A (0, 1000, 2645) and line B (1000, 2645) got different ids although Tekla returned A's 1000-2645 segment first; ids stayed the same over repeated reads while the object order changed (A's segment order did not change during the test, so that case is unit-tested only); A 150 → 450 left B at 300; deleting B left A complete; a second line with A's points → edit and delete refused, with and without `#2`.
    - Bug found: adding that second line (600) was correct, but the tool reported "distance_mm read back 450". `#n` follows Tekla's changing object order, so the tool read line A instead of the new line. It now pairs the lines before and after by points, distance and direction (`NewIndexes`; unit test; apply test 4). Never use `#n` to find a new object.
    - Found by reading the code: `tekla_modify_drawing_objects` reads a moved mark or text back by its new position id, so it could read another object with that id and report OK. The preview now refuses a move whose new id already exists or is used twice in the call (`MoveConflict`; unit test; through MCP on PF.10, preview only: a move onto another mark refused, a normal move accepted; apply test 4).
  - Fourth apply test (2026-11-29, build 13:27:16 through MCP with a restarted worker, new B19 drawing, deleted afterwards; checked by separate reads): line at 450, then the same points at 600 (Tekla returned the 600 line first again) → read back 600; an exact duplicate at 450 → ok (two lines at 450, one at 600); part mark added at (1500,600) and moved to (1700,500), leader start and the other objects unchanged; move [0,0] refused. Not tested: moving a text, several moves to one id (unit test only), and a move onto another mark (preview on PF.10 only). Not checked on the Tekla screen.
  - Limits: rebar objects in one view cannot be told apart (a rebar mark needs exactly one unmarked rebar object); marks Tekla placed itself without a position cannot be edited. Not verified: text edit (no text in a view to test), layout file, section depths, detail area, view attributes, mark checks against the screen (PF.13: 33, PF.10: 32 without a mark, counted per view).
- Building while Claude Desktop/Code run the dev server fails (exe locked): stop `TeklaMcp` processes first, or rename the exe and build.
- Test a new build without restarting Claude (tested 2026-11-29): rename the exe, build, then stop only the idle `--worker` child of the running dev server (check its command line and parent, and that no drawing is open). The next call starts a worker from the new exe. This works only when the running server already uses the dev path, and only for worker code (`src/TeklaMcp/Tekla`, not `TeklaWorker.cs`). New tools, schema changes, and changes to the safety gate or other server code still need a Claude restart.
