# Drawing template REBAR_sequence

Cast unit drawing that shows the rebar placing sequence: one 3D view per placing step. Bars placed in the current
step are red, bars placed in earlier steps are blue, and later bars are hidden. The source is the `SSMC_Tekla` model
(sample drawings [PF.13 - 1] and [PF.10 - 1]). Install the files into the open model with
`tekla_deploy_drawing_template` (template `REBAR_sequence`), then create drawings with `tekla_create_sequence_drawing`.

## How the steps work

- Every bar (rebar set, group or single bar) has the user-defined attribute `REBAR_SEQ_NO` = its placing step
  (integer, set by the modeller; it is not a running number, and `REBAR_SEQ_POS` is a different attribute).
- View filter `step_N` (`step_N.vi.filter`, also `step_N.vf`): reinforcing bars with `REBAR_SEQ_NO <= N`.
- Object level settings `Step-N` (`Step-N.vclassif`, copied into `step_N.vi.copt`): rules are tried in order and the
  first match wins: filter `step_k` (k < N) → `Rebar-Blue`, filter `step_N` → `Rebar-Red`; reinforcement marks
  of `step_(N−1)` → `MOS-None` (no mark), then of `step_N` → `MOS`. The filters are `<=`, so without the
  `MOS-None` row the bars of earlier steps got `MOS` marks too (found 2026-12-04; added then, together with removing
  a 0x02 byte before `MOS` that left the mark settings cell empty in Tekla's dialog).
- View settings `step_N.vi`: 3D view rotated X 30°, Y −60°, scale 1:10, `vfilter.in_file "step_N"`.

**The Open API does not load the filter and object level settings when a view is created with a view settings name**
(spike S17, 2026-12-03): `View.CreateFrontView(..., new ViewAttributes("step_1"))` showed all bars in blue.
Loading the settings into the existing view does: `view.Attributes.LoadAttributes("step_N")` and `view.Modify()`
(the tools do this). The result stays after the drawing is saved and opened again.

## Files

| File | Content |
|---|---|
| `attributes/standard.cud`, `standard.cud.more` | Cast unit drawing settings: layout `REBAR_sequence`, autoscale 1:10–1:40, one 3D view with `step_6`. Tekla reports this file as an old format (`Incorrect aDrawingViews string`) and converts it on first use: it writes `new_standard*.vi/.dim/.cudcd` and `DrawingAttributesConverter_ErrorLog.txt` into the model. Those files are not part of the template. The six step views listed in `aDrawingViews` are not created. |
| `attributes/standard.vi`, `standard.vi.copt`, `standard.vi.filter` | Default view settings of the drawing. |
| `attributes/REBAR_sequence.lay`, `Rebar.lay` | Layouts (binary). `REBAR_sequence` is A3 410 x 287 with the REBAR BENDING SCHEDULE table in the upper right. |
| `attributes/step_1..6.vi` | View settings per step (3D rotation, scale, filter name). |
| `attributes/step_1..6.vi.filter`, `step_1..6.vf` | View filter `REBAR_SEQ_NO <= N`. |
| `attributes/step_1..6.vi.copt` | Object level settings of the view settings `step_N`. |
| `attributes/step_1.vnf` | Neighbour part filter of step 1. |
| `attributes/Step-1..6.vclassif`, `.vclassif.copt` | Object level settings `Step-N` (see above). |
| `attributes/e3.vclassif`, `.vclassif.copt` | Another object level settings file from the source model. |
| `attributes/Rebar-Red.vr`, `Rebar-Blue.vr`, `Rebar-Gray.vr`, `CIP_No_Rebar.vr` | Reinforcement display settings (line colours 160 / 162 / ...). |
| `attributes/MOS.rm`, `MOS.vrm` | Reinforcement mark settings ("(position in a circle) number - name diameter mm @ cc target mm"). |
| `attributes/MOS-None.vrm` | `MOS.vrm` with empty mark content (`ContentString2 ""`, like Tekla's `NoMarks.vrm`): no mark on bars of earlier steps. |
| `attributes/MOS.PdfPrintOptions.xml` | PDF print settings `MOS`. |
| `attributes/PaperSizesForDrawings.dat` | Paper sizes. This file applies to every drawing of the model. |
| `templates/CU_rebar_bending_schedule_Claude.tpl` | Rebar bending schedule table used by the layout. |

The layout also uses templates of the Tekla environment: `drawing_title_cu` and `company_info` exist in SE_Asia;
`company_logo` and `rebar_schedule` exist only in other environments; `rebar_bending_shape_codes` was not found on the
test machine. Those parts of the sheet stay empty where the template is missing.

## Limits

- **Reopen the model after a deploy.** Tekla does not use newly copied settings files in a model that is already
  open: a sequence drawing made right after a deploy showed every bar red; after the model was reopened the same files
  gave blue + red (2026-12-04).

- `tekla_deploy_drawing_template` never overwrites a file. A model that already has `standard.cud`, `standard.vi`,
  `PaperSizesForDrawings.dat` and so on keeps its own files; the tool lists them as skipped. Drawings then use the
  model's own `standard` settings: pass another drawing settings name to `tekla_create_sequence_drawing`.
- The colours are read back through the API as Tekla drawing colours (red / blue), not as the colour numbers 160 / 162.
