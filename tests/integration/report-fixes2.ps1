# Fixes from the Tekla MCP 0.4.2 test report, second part (2026-12-05): D-03 (section look direction), D-04 (depth kept with MOS_marks, size_mode 1 warning),
# D-06 / D-07 (model view by look direction, also in GA), D-16 (general / general_vertical .cud), D-02 / D-15 (marked sets, spacing check),
# P-02 (open_drawing show=false), M-02 (pedestal on a footing: set flipped to the inner side of its leg face), M-03 (sets with fixed leg faces in the covers preview),
# M-05 (4-face stirrup covers), M-07 (COG_Z from the bars), M-04 (cover per direction), M-10 (same set warning), M-11 (batch clash_check_after),
# M-12 (copy pairs).
# WRITES into the open model copy: deploys REBAR_sequence (copies only missing files, never overwrites), test parts at x 101..106 m
# (MCP_RF2_*, deleted again), a cast unit drawing of PartGuid and a GA drawing (deleted again); a PNG is left in Documents\TeklaMcp\exports.
# Never run it on SSMC_Tekla.
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\..\src\TeklaMcp\bin\Release\net48\TeklaMcp.exe'),
    [string]$ExpectModelPath = 'C:\TeklaStructuresModels\Rebar-from-MCP',
    [string]$PartGuid = '99f6f585-daf5-4e4c-a080-70142830bc8e'   # F1 1000 x 1500 x 800 at (6000, 0), z -500..300; 4 rebar sets
)
$ErrorActionPreference = 'Stop'
if ($ExpectModelPath -like '*SSMC_Tekla*') { 'ABORT: SSMC_Tekla is read-only'; exit 3 }
$psi = New-Object Diagnostics.ProcessStartInfo (Resolve-Path $Exe).Path
$psi.UseShellExecute = $false; $psi.RedirectStandardInput = $true; $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
$psi.StandardOutputEncoding = New-Object Text.UTF8Encoding($false)
$p = [Diagnostics.Process]::Start($psi); $null = $p.StandardError.ReadToEndAsync()
$in = New-Object IO.StreamWriter($p.StandardInput.BaseStream, (New-Object Text.UTF8Encoding($false))); $in.NewLine = "`n"; $in.AutoFlush = $true
$script:id = 0; $fail = New-Object Collections.Generic.List[string]
function Rpc($method, $params) {
    $script:id++; $in.WriteLine((@{ jsonrpc = '2.0'; id = $script:id; method = $method; params = $params } | ConvertTo-Json -Depth 40 -Compress))
    while ($true) { $m = $p.StandardOutput.ReadLine() | ConvertFrom-Json; if ($m.id -eq $script:id) { return $m } }
}
function Tool($name, $arguments) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $r = Rpc 'tools/call' @{ name = $name; arguments = $arguments }
    Write-Host ("{0,-30} {1,-8} {2,6} ms  {3}" -f $name, $arguments.mode, $sw.ElapsedMilliseconds, ($r.result.content[0].text -split "`n")[0])
    return $r.result
}
function Check($cond, $label) { if ($cond) { "  ok: $label" } else { $fail.Add($label); "  FAIL: $label" } }
function Preview($name, $arguments) { $a = @{} + $arguments; $a.mode = 'preview'; Tool $name $a }
function Do-Apply($name, $arguments, $label) {
    $pv = Preview $name $arguments
    if ($pv.isError) { $fail.Add("$label preview: $($pv.content[0].text)"); return $null }
    $a = @{} + $arguments; $a.mode = 'apply'; $a.confirm_token = $pv.structuredContent.confirm_token
    $ap = Tool $name $a
    if ($ap.isError) { $fail.Add("$label apply: $($ap.content[0].text)"); return $null }
    if ($ap.structuredContent.verification -and -not $ap.structuredContent.verification.ok) { $fail.Add("$label read-back: " + (($ap.structuredContent.verification.mismatches) -join '; ')) }
    return $ap.structuredContent
}
function J($o) { $s = $o | ConvertTo-Json -Depth 8 -Compress; if ($s.Length -gt 900) { $s.Substring(0, 900) + '...' } else { $s } }
function Near($a, $b) { [Math]::Abs($a - $b) -lt 0.01 }
function Views($did) { @((Tool 'tekla_get_drawing' @{ drawing_id = $did }).structuredContent.views) }

$null = Rpc 'initialize' @{ protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{ name = 'report-fixes2'; version = '1' } }
$in.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
$st = Tool 'tekla_status' @{}
"  server $($st.structuredContent.server.version) at $Exe"
if ($st.structuredContent.model.path -ne $ExpectModelPath) { "ABORT: open model is $($st.structuredContent.model.path), expected $ExpectModelPath"; $in.Close(); exit 3 }
$box = @{ min = @(100500, -1500, -1000); max = @(106500, 5000, 2000) }
if ((Tool 'tekla_find_objects' @{ bbox = $box; types = @('part', 'rebar_set', 'rebar') }).structuredContent.total) { 'ABORT: objects in the test box'; $in.Close(); exit 3 }
if ((Tool 'tekla_list_drawings' @{}).structuredContent.total) { 'ABORT: the model already has drawings'; $in.Close(); exit 3 }

$cu = $null; $ga = $null; $made = New-Object Collections.Generic.List[string]
try {
    # ---------- D-16: deploy (general.cud, general_vertical.cud) ----------
    $rows = @((Tool 'tekla_deploy_drawing_template' @{ mode = 'preview'; template = 'REBAR_sequence' }).structuredContent.files)
    "  deploy plan: " + (($rows | Group-Object action | ForEach-Object { "$($_.Name)=$($_.Count)" }) -join ', ')
    Check ($rows.Count -eq 59 -and ($rows | Where-Object { $_.file -like '*general_vertical.cud' })) "deploy lists 59 files with general_vertical.cud"
    if (@($rows | Where-Object action -eq 'copy').Count) { $dep = Do-Apply 'tekla_deploy_drawing_template' @{ template = 'REBAR_sequence' } 'deploy'; "  deploy: reopen_required=$($dep.reopen_required)" }

    # ---------- D-16 / D-06: cast unit drawing with general_vertical ----------
    $cu = (Do-Apply 'tekla_create_drawing' @{ kind = 'cast_unit'; part_guid = $PartGuid; attributes = 'general_vertical' } 'cast unit drawing general_vertical').affected[0]
    $vs = Views $cu
    "  general_vertical views: " + (($vs | ForEach-Object { "$($_.view_key) $($_.view_type) look [$($_.look_direction_model -join ',')]" }) -join ' | ')
    Check (@($vs | Where-Object { $_.view_type -match '3d|ThreeD' -or ($_.view_key -match '3d') }).Count -eq 0) "general_vertical: no 3D view"
    $front = $vs | Where-Object { $_.look_direction_model -and (Near ([double]$_.look_direction_model[2]) 0) } | Select-Object -First 1

    # ---------- D-06: model plan view ----------
    $mv = Do-Apply 'tekla_create_drawing_view' @{ drawing_id = $cu; kind = 'model'; insertion_point_mm = @(330, 220); scale = 25; look_direction_model = @(0, 0, -1)
                                                  box_min_model_mm = @(5500, -750, -500); box_max_model_mm = @(6500, 750, 300) } 'model plan view'
    $row = @($mv.objects)[0]
    Check ($row -and (Near ([double]$row.look_direction_model[2]) -1)) "model view looks down (look [$($row.look_direction_model -join ',')])"

    # ---------- D-03 / D-04: section that looks down, step_6 settings keep the depth ----------
    if ($front) {
        $sv = Do-Apply 'tekla_create_drawing_view' @{ drawing_id = $cu; kind = 'section'; from_view_key = $front.view_key; insertion_point_mm = @(330, 80); scale = 25
                                                      start_model_mm = @(5300, 0, 0); end_model_mm = @(6700, 0, 0); depth_up_mm = 100; depth_down_mm = 100
                                                      look_direction_model = @(0, 0, -1); view_attributes = 'MOS_marks' } 'section looking down with MOS_marks'
        $s = @($sv.objects)[0]
        "  section: look [$($s.look_direction_model -join ',')], depth up $($s.depth_up_mm) down $($s.depth_down_mm), cut_line_reversed $($sv.cut_line_reversed)"
        Check ($s -and (Near ([double]$s.look_direction_model[2]) -1) -and (Near $s.depth_up_mm 100) -and (Near $s.depth_down_mm 100)) "section looks down and keeps depth 100/100"
        $s6 = Preview 'tekla_create_drawing_view' @{ drawing_id = $cu; kind = 'section'; from_view_key = $front.view_key; insertion_point_mm = @(330, 80); start_model_mm = @(5300, 0, 0); end_model_mm = @(6700, 0, 0); depth_up_mm = 100; depth_down_mm = 100; view_attributes = 'step_6' }
        Check (@($s6.structuredContent.warnings | Where-Object { $_ -like '*size_mode 1*' }).Count -eq 1) "section preview with step_6 warns about size_mode 1"
    } else { $fail.Add('general_vertical: no horizontal-looking view to cut a section from') }

    # ---------- D-02 / D-15: marked sets and spacing ----------
    $c = (Tool 'tekla_check_drawing_marks' @{ drawing_id = $cu }).structuredContent
    foreach ($v in $c.views) { "  marks $($v.view_key): marked_sets $(@($v.marked_sets).Count), unmarked_sets $(@($v.unmarked_sets).Count), spacing_differs $(@($v.spacing_differs).Count) $(J $v.spacing_differs)" }
    Check ($null -ne ($c.views | Where-Object { $null -ne $_.marked_sets -or $null -ne $_.unmarked_sets })) "check_drawing_marks lists marked/unmarked sets"
    $sd = @($c.views | ForEach-Object { @($_.spacing_differs) } | Where-Object { $_ })
    Check (@($sd | Where-Object { $_.actual_spacing_mm.min -le 1 -or $_.bars -gt 9 }).Count -eq 0) "spacing_differs: no zero spacing, at most 9 bars per F1 set ($(@($sd).Count) rows; 0.4.3 MCP test had min 0 and 17 bars)"

    # ---------- P-02: open without showing, close with save ----------
    $o = Tool 'tekla_open_drawing' @{ drawing_id = $cu; show = $false }
    Check (-not $o.isError -and $o.structuredContent.shown -eq $false) "open_drawing show=false ($($o.content[0].text -split "`n" | Select-Object -First 1))"
    $null = Do-Apply 'tekla_close_drawing' @{ save = $true } 'close drawing (save)'
    Check (@((Tool 'tekla_list_drawings' @{}).structuredContent.items | Where-Object is_open).Count -eq 0) "no drawing open after close"

    $x = Tool 'tekla_export_drawings' @{ folder_name = ('report_fixes2_' + (Get-Date -Format 'yyyyMMdd_HHmmss')); drawing_ids = @($cu); format = 'png'; image_width_px = 2000; include_images = $false }
    "  export: $(J $x.structuredContent.files)"

    # ---------- D-07: GA with a model plan view ----------
    $ga = (Do-Apply 'tekla_create_drawing' @{ kind = 'ga'; name = 'MCP_RF2_GA' } 'GA drawing').affected[0]
    $gv = Do-Apply 'tekla_create_drawing_view' @{ drawing_id = $ga; kind = 'model'; insertion_point_mm = @(200, 150); scale = 50; look_direction_model = @(0, 0, -1)
                                                  box_min_model_mm = @(5000, -1000, -600); box_max_model_mm = @(7000, 1000, 400) } 'GA model plan view'
    Check ($gv -and (Near ([double]@($gv.objects)[0].look_direction_model[2]) -1)) "GA model view looks down"

    # ---------- M-07 / M-04: COG_Z from bars, cover per direction on F1 ----------
    $sets = @((Tool 'tekla_find_objects' @{ bbox = @{ min = @(5490, -760, -510); max = @(6510, 760, 310) }; types = @('rebar_set') }).structuredContent.items)
    $rp = (Tool 'tekla_get_report_properties' @{ guids = @($sets[0].guid); names = @('COG_Z') }).structuredContent
    "  COG_Z of set $($sets[0].guid): $(J $rp)"
    Check ($null -ne @($rp.items)[0].from_bars.COG_Z.computed_mm) "COG_Z of a rebar set is computed from its bars"
    $cr = (Tool 'tekla_check_rebar' @{ guids = @($PartGuid); min_cover_mm = 50; min_cover_top_mm = 50; min_cover_bottom_mm = 50; min_cover_side_mm = 50 }).structuredContent
    "  check_rebar F1 by direction: $(J $cr.min_cover_by_direction_mm)"
    Check ($null -ne $cr.min_cover_by_direction_mm) "check_rebar reports cover by direction"

    # ---------- M-02: pedestal on a footing ----------
    $foot = (Do-Apply 'tekla_create_column' @{ base_mm = @(101500, 0, -500); height_mm = 800; size_x_mm = 1000; size_y_mm = 1500; material = 'C40'; name = 'MCP_RF2_FOOTING' } 'footing').affected[0]; $made.Add($foot)
    $ped = (Do-Apply 'tekla_create_column' @{ base_mm = @(101500, 0, 300); height_mm = 1000; size_x_mm = 400; size_y_mm = 400; material = 'C40'; name = 'MCP_RF2_PEDESTAL' } 'pedestal').affected[0]; $made.Add($ped)
    $fr = @{ father_part_guid = $foot; grade = 'SD40'; size = '20'; cover_mm = 50; outer_direction = 'x'; spacing_mm = 200; hook_radius_mm = 40; modifier_inset_mm = 100 }
    $pv = Preview 'tekla_create_footing_rebar' $fr
    Check (@($pv.structuredContent.warnings | Where-Object { $_ -like '*standing on or set into the top face*' -and $_ -like "*$ped*" }).Count -eq 1) "footing preview warns about the pedestal"
    $fa = Do-Apply 'tekla_create_footing_rebar' $fr 'footing rebar under a pedestal'
    if ($fa) { "  footing warnings: $(J $fa.warnings)"; Check (($fa | ConvertTo-Json -Depth 30 -Compress) -match 'side was flipped') "a set on the outer side of its leg face was flipped" }

    # ---------- M-10: same set again ----------
    $setRows = @((Tool 'tekla_find_objects' @{ bbox = @{ min = @(100990, -760, -510); max = @(102010, 760, 310) }; types = @('rebar_set') }).structuredContent.items)
    $d0 = (Tool 'tekla_get_rebar_details' @{ guid = $setRows[0].guid }).structuredContent
    if ($d0.items) { $d0 = @($d0.items)[0] }
    $lf = @($d0.leg_faces)[0]
    $dup = Preview 'tekla_create_rebar' @{ father_part_guid = $foot; grade = 'SD40'; size = '20'; leg_faces = @(@{ contour_mm = $lf.contour_mm; cover_mm = 50 })
                                         guidelines = @(@{ curve_mm = @(@($d0.guidelines)[0].curve_mm); start_offset_mm = 0; end_offset_mm = 0; zones = @(@{ spacing_mm = 200; spacing_type = 'target'; length = 100; length_type = 'relative' }) }) }
    "  duplicate preview warnings: $(J $dup.structuredContent.warnings)"
    Check (@($dup.structuredContent.warnings | Where-Object { $_ -match 'same' }).Count -ge 1) "create_rebar preview warns about the same set"

    # ---------- M-03: covers preview lists sets with fixed leg faces ----------
    $cv = Preview 'tekla_set_rebar_set_covers' @{ part_guids = @($foot); coordinate_system = 'global'; sides_mm = 55 }
    $fixed = @($cv.structuredContent.planned.parts)[0].rebar_sets_with_fixed_leg_faces
    if (-not $fixed) { $fixed = @($cv.structuredContent.parts)[0].rebar_sets_with_fixed_leg_faces }
    "  covers preview fixed sets: $(@($fixed).Count) $(J $fixed)"
    Check (@($fixed).Count -eq 4 -and @($cv.structuredContent.warnings | Where-Object { $_ -like '*do NOT move*' }).Count -eq 1) "covers preview lists the 4 footing sets as fixed"

    # ---------- M-05: 4-face stirrup ----------
    $x0 = 103500; $x1 = 105500; $y0 = -150; $y1 = 150; $z0 = -500; $z1 = 0
    $beam = (Do-Apply 'tekla_create_beam' @{ start_mm = @($x0, 0, 0); end_mm = @($x1, 0, 0); profile = '500*300'; material = 'C40'; name = 'MCP_RF2_BEAM' } 'beam').affected[0]; $made.Add($beam)
    $bottom = @(@($x0, $y0, $z0), @($x1, $y0, $z0), @($x1, $y1, $z0), @($x0, $y1, $z0)); $top = @(@($x0, $y0, $z1), @($x1, $y0, $z1), @($x1, $y1, $z1), @($x0, $y1, $z1))
    $sideP = @(@($x0, $y1, $z0), @($x1, $y1, $z0), @($x1, $y1, $z1), @($x0, $y1, $z1)); $sideN = @(@($x0, $y0, $z0), @($x1, $y0, $z0), @($x1, $y0, $z1), @($x0, $y0, $z1))
    $st4 = Do-Apply 'tekla_create_rebar' @{ father_part_guid = $beam; grade = 'SD40'; size = '10'; name = 'RF2_STIRRUP'; close_shape = $false
                                            leg_faces = @(@{ contour_mm = $bottom; cover_mm = 40 }, @{ contour_mm = $sideP; cover_mm = 40 }, @{ contour_mm = $top; cover_mm = 40 }, @{ contour_mm = $sideN; cover_mm = 40 })
                                            guidelines = @(@{ curve_mm = @(@($x0, 0, $z0), @($x1, 0, $z0)); start_offset_mm = 50; end_offset_mm = 50; zones = @(@{ spacing_mm = 200; spacing_type = 'target'; length = 100; length_type = 'relative' }) }) } 'stirrup 4 faces cover 40'
    if ($st4) { "  stirrup cover_check: $(J (@($st4.objects)[0].cover_check))"; "  stirrup geometry_check: $(J $st4.geometry_check)" }
    $sc = (Tool 'tekla_check_rebar' @{ guids = @($beam); min_cover_mm = 40 }).structuredContent
    "  stirrup check_rebar: min by direction $(J $sc.min_cover_by_direction_mm), issues $(@($sc.items | Where-Object { $_.issues }).Count)"

    # ---------- M-11: batch with clash_check_after (short preview names type / name of single-object creates) ----------
    $bp = @((Preview 'tekla_batch_execute' @{ steps = @(@{ tool = 'tekla_create_column'; args = @{ base_mm = @(101500, 0, -500); height_mm = 800; size_x_mm = 1000; size_y_mm = 1500; material = 'C40'; name = 'MCP_RF2_X' } }) }).structuredContent.objects)
    Check ($bp.Count -eq 1 -and $bp[0].type -and $bp[0].name -eq 'MCP_RF2_X') "batch short preview shows type and name of a create step ($(J $bp))"
    $bt = Do-Apply 'tekla_batch_execute' @{ clash_check_after = $true; steps = @(@{ tool = 'tekla_create_beam'; args = @{ start_mm = @(101000, 0, 0); end_mm = @(102000, 0, 0); profile = '300*300'; material = 'C30'; name = 'MCP_RF2_CLASH' } }) } 'batch with clash check'
    if ($bt) { $made.Add(@($bt.steps)[0].affected[0]); "  batch clash_check: $(J $bt.clash_check)"; Check ($bt.clash_check.clash_count -ge 1 -and $bt.clash_check.neighbour_parts_added -ge 1) "batch clash check finds the C30 beam crossing the C40 footing ($($bt.clash_check.clash_count) clash(es), $($bt.clash_check.neighbour_parts_added) neighbour part(s))" }

    # ---------- M-12: copy pairs ----------
    $cp = Do-Apply 'tekla_copy_objects' @{ guids = @($foot); vector_mm = @(0, 3000, 0) } 'copy footing'
    if ($cp) {
        foreach ($g in @($cp.affected)) { $made.Add($g) }
        "  copies: $(J $cp.copies)"
        Check (@($cp.copies).Count -eq 1 -and @($cp.copies)[0].source_guid -eq $foot) "copy returns the source/copy pair"
    }
}
catch { $fail.Add("stopped: $_ $($_.ScriptStackTrace)") }
finally {
    foreach ($d in @($cu, $ga) | Where-Object { $_ }) { $null = Do-Apply 'tekla_delete_drawings' @{ drawing_ids = @($d) } "cleanup drawing $d" }
    $left = @((Tool 'tekla_find_objects' @{ bbox = $box; types = @('part') }).structuredContent.items | ForEach-Object guid)
    if ($left.Count) { $null = Do-Apply 'tekla_delete_objects' @{ guids = $left } 'cleanup parts' }
    $n = (Tool 'tekla_find_objects' @{ bbox = $box; types = @('part', 'rebar_set', 'rebar') }).structuredContent.total
    Check ($n -eq 0) "cleanup: $n object(s) left in the test box"
    $nd = (Tool 'tekla_list_drawings' @{}).structuredContent.total
    Check ($nd -eq 0) "cleanup: $nd drawing(s) left"
    $in.Close(); $null = $p.WaitForExit(30000)
}
if ($fail.Count) { "FAILED ($($fail.Count)):"; $fail | ForEach-Object { "  - $_" }; exit 1 }
'REPORT FIXES 2 TEST PASSED'
