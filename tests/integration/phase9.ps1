# Phase 9 integration test: rebar sets, modifiers, additions, details, and set-aware modify/move/copy/delete/find/batch.
# Default: preview only (the model is not changed) + refusal checks, using an existing concrete part.
# -Apply:  creates MCP_TEST_R* objects at x >= 100000 mm, checks read-back and cover, then deletes everything it created.
#          Run -Apply only with the user's explicit permission.
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\..\src\TeklaMcp\bin\Release\net48\TeklaMcp.exe'),
    [string]$ExpectModelPath = 'C:\TeklaStructuresModels\SSMC_Tekla',
    [string]$Grade = 'H', [string]$Size = '12',
    [switch]$Apply
)
$ErrorActionPreference = 'Stop'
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
    Write-Host ("{0,-38} {1,-8} {2,6} ms  {3}" -f $name, $arguments.mode, $sw.ElapsedMilliseconds, ($r.result.content[0].text -split "`n")[0])
    return $r.result
}
function Expect-Refused($name, $arguments, $label) {
    $r = Tool $name $arguments
    if (-not $r.isError) { $fail.Add("$label was accepted") } else { "  $label -> refused: $($r.structuredContent.error.message)" }
}
# preview + apply; records a failure when the apply errors or read-back mismatches
function Do-Apply($name, $arguments, $label) {
    $a = @{} + $arguments; $a.mode = 'preview'
    $pv = Tool $name $a
    if ($pv.isError) { $fail.Add("$label preview: $($pv.content[0].text)"); return $null }
    $a.mode = 'apply'; $a.confirm_token = $pv.structuredContent.confirm_token
    $ap = Tool $name $a
    if ($ap.isError) { $fail.Add("$label apply: $($ap.content[0].text)"); return $ap.structuredContent }
    if (-not $ap.structuredContent.verification.ok) { $fail.Add("$label read-back: " + (($ap.structuredContent.verification.mismatches) -join '; ')) }
    return $ap.structuredContent
}
function Face($pts, $cover) { @{ contour_mm = $pts; cover_mm = $cover } }
function Guide($a, $b, $spacing, $type, $off) { @{ curve_mm = @($a, $b); start_offset_mm = $off; end_offset_mm = $off; zones = @(@{ spacing_mm = $spacing; spacing_type = $type; length = 100; length_type = 'relative' }) } }

$null = Rpc 'initialize' @{ protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{ name = 'phase9-test'; version = '1' } }
$in.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
$st = Tool 'tekla_status' @{}
if ($st.structuredContent.model.path -ne $ExpectModelPath) { "ABORT: open model is $($st.structuredContent.model.path)"; $in.Close(); exit 3 }
"MODE: " + $(if ($Apply) { 'APPLY (MCP_TEST_R* objects created and deleted)' } else { 'PREVIEW ONLY' })

# Beam 500*300 from x 100000..106000: y -150..150, z -500..0 (Tekla default position, spike S9).
$x0 = 100000; $x1 = 106000; $y0 = -150; $y1 = 150; $z0 = -500; $z1 = 0
$bottom = @(@($x0, $y0, $z0), @($x1, $y0, $z0), @($x1, $y1, $z0), @($x0, $y1, $z0))
$top    = @(@($x0, $y0, $z1), @($x1, $y0, $z1), @($x1, $y1, $z1), @($x0, $y1, $z1))
$sideP  = @(@($x0, $y1, $z0), @($x1, $y1, $z0), @($x1, $y1, $z1), @($x0, $y1, $z1))
$sideN  = @(@($x0, $y0, $z0), @($x1, $y0, $z0), @($x1, $y0, $z1), @($x0, $y0, $z1))
$endX1  = @(@($x1, $y0, $z0), @($x1, $y1, $z0), @($x1, $y1, $z1), @($x1, $y0, $z1))

"--- preview / refusals (existing concrete part, nothing changes)"
$host1 = (Tool 'tekla_find_objects' @{ material = 'C40'; limit = 1 }).structuredContent.items[0]
$bars = @{ father_part_guid = $host1.guid; grade = $Grade; size = $Size; leg_faces = @(Face $bottom 40); guidelines = @(Guide @(103000, $y0, $z0) @(103000, $y1, $z0) 50 'exact' 0) }
$pv = Tool 'tekla_create_rebar' (@{ mode = 'preview' } + $bars)
if ($pv.isError -or $pv.structuredContent.type -ne 'RebarSet') { $fail.Add('set preview without kind failed or is not a RebarSet') } else { '  no kind -> RebarSet preview' }
$old = Tool 'tekla_create_rebar' @{ mode = 'preview'; kind = 'group'; father_part_guid = $host1.guid; grade = $Grade; size = $Size; points_mm = @(@(0, 0, 0), @(1000, 0, 0)); start_mm = @(0, 0, 0); end_mm = @(0, 1000, 0); spacing_mm = 200 }
if ($old.isError -or $old.structuredContent.type -ne 'RebarGroup') { $fail.Add('kind=group preview no longer works') } else { '  kind=group still previews a RebarGroup' }
$noCover = @{ mode = 'preview' } + $bars; $noCover.leg_faces = @(@{ contour_mm = $bottom })
Expect-Refused 'tekla_create_rebar' $noCover 'leg face without cover_mm'
$bent = @{ mode = 'preview' } + $bars; $bent.leg_faces = @(Face @(@($x0, $y0, $z0), @($x1, $y0, $z0), @($x1, $y1, -480), @($x0, $y1, $z0)) 40)
Expect-Refused 'tekla_create_rebar' $bent 'non-flat leg face'
$noOff = @{ mode = 'preview' } + $bars; $noOff.guidelines = @(@{ curve_mm = @(@(0, 0, 0), @(0, 1, 0)); zones = @(@{ spacing_mm = 50; spacing_type = 'exact'; length = 100; length_type = 'relative' }) })
Expect-Refused 'tekla_create_rebar' $noOff 'guideline without start/end offsets'
Expect-Refused 'tekla_create_rebar_end_detail' @{ mode = 'preview'; rebar_set_guid = $host1.guid; curve_mm = @(@(0, 0, 0), @(0, 1, 0)); hook = @{ shape = 'hook_90_degrees' } } 'modifier on a part (not a set)'
$anySet = (Tool 'tekla_find_objects' @{ types = @('rebar_set'); limit = 1 }).structuredContent.items[0]
if ($anySet) {
    $det = Tool 'tekla_get_rebar_details' @{ guid = $anySet.guid }
    if ($det.isError) { $fail.Add("details of an existing set: $($det.content[0].text)") } else { "  existing set: $($det.structuredContent.bars.number_of_bars) bars, $($det.structuredContent.leg_faces.Count) leg faces, covers " + (($det.structuredContent.leg_faces | ForEach-Object { $_.measured_cover_mm }) -join '/') }
    $child = (Tool 'tekla_find_objects' @{ types = @('rebar'); bbox = @{ min = @(-1e7, -1e7, -1e7); max = @(1e7, 1e7, 1e7) }; limit = 1 }).structuredContent
    "  bbox find types=rebar over the whole model: $($child.total) bar object(s) (sets expanded)"
}

if ($Apply) {
    "--- apply"
    $beam = Do-Apply 'tekla_create_beam' @{ start_mm = @($x0, 0, 0); end_mm = @($x1, 0, 0); profile = '500*300'; material = 'C40'; name = 'MCP_TEST_R_BEAM' } 'beam'
    $bg = $beam.affected[0]
    $a = Do-Apply 'tekla_create_rebar' @{ father_part_guid = $bg; grade = $Grade; size = $Size; name = 'MCP_TEST_R_A'; leg_faces = @(Face $bottom 40); guidelines = @(Guide @(103000, $y0, $z0) @(103000, $y1, $z0) 50 'exact' 0) } 'set A (bottom bars, cover 40)'
    $ag = $a.affected[0]
    "  set A: $($a.objects[0].bars.number_of_bars) bars, cover check " + (($a.objects[0].cover_check | ForEach-Object { "$($_.requested_cover_mm)->$($_.measured_cover_mm) (add $($_.additional_offset_mm))" }) -join ', ')
    $b = Do-Apply 'tekla_create_rebar' @{ father_part_guid = $bg; grade = $Grade; size = $Size; name = 'MCP_TEST_R_B'; leg_faces = @((Face $bottom 30), (Face $sideP 30), (Face $top 30), (Face $sideN 30)); guidelines = @(Guide @($x0, 0, $z0) @($x1, 0, $z0) 200 'target' 50) } 'set B (stirrups, cover 30)'
    "  set B: $($b.objects[0].bars.number_of_bars) bars, cover check " + (($b.objects[0].cover_check | ForEach-Object { "$($_.requested_cover_mm)->$($_.measured_cover_mm)" }) -join ', ')
    $ed = Do-Apply 'tekla_create_rebar_end_detail' @{ rebar_set_guid = $ag; curve_mm = @(@(($x0 + 1), $y0, $z0), @(($x0 + 1), $y1, $z0)); hook = @{ shape = 'custom_hook'; angle_deg = 90; radius_mm = 30; length_mm = 150 } } 'end detail (custom hook)'
    Expect-Refused 'tekla_create_rebar_end_detail' @{ mode = 'preview'; rebar_set_guid = $ag; curve_mm = @(@(($x0 + 1), $y0, $z0), @(($x0 + 1), $y1, $z0)); hook = @{ shape = 'hook_90_degrees'; length_mm = 150 } } 'standard hook with a length'
    $sp = Do-Apply 'tekla_create_rebar_splitter' @{ rebar_set_guid = $ag; curve_mm = @(@(103000, $y0, $z0), @(103000, $y1, $z0)); split_type = 'lapping'; lapping = @{ lapping_type = 'custom'; lap_length_mm = 500; lap_side = 'middle'; lap_placement = 'on_leg_face' } } 'splitter (lap 500)'
    "  bars after splitter: $($sp.objects[0].set_bars_after.bar_objects) objects"
    $pm = Do-Apply 'tekla_create_rebar_property_modifier' @{ rebar_set_guid = $ag; curve_mm = @(@(100500, $y0, $z0), @(100500, $y1, $z0)); bars_affected = 'every_second_bar'; properties = @{ name = 'MCP_TEST_R_MOD' } } 'property modifier'
    $ad = Do-Apply 'tekla_create_rebar_set_addition' @{ rebar_set_guid = $ag; leg_faces = @(Face $endX1 40) } 'set addition (end face x1, cover 40)'
    $det = (Tool 'tekla_get_rebar_details' @{ guid = $ag; include_bar_geometry = $true; bar_limit = 3 }).structuredContent
    "  details A: $($det.bars.number_of_bars) bars, $($det.modifiers.Count) modifiers, $($det.additions.Count) additions, geometry rows $($det.bar_geometry.Count)"
    if ($det.modifiers.Count -ne 3 -or $det.additions.Count -ne 1) { $fail.Add("details: expected 3 modifiers and 1 addition") }
    $null = Do-Apply 'tekla_modify_objects' @{ guids = @($ag); set = @{ name = 'MCP_TEST_R_A2'; class = '9' } } 'modify set name/class'
    $childGuid = $det.bar_geometry[0].bar_guid
    Expect-Refused 'tekla_modify_objects' @{ mode = 'preview'; guids = @($childGuid); set = @{ name = 'x' } } 'modify of a bar generated by a set'
    Expect-Refused 'tekla_delete_objects' @{ mode = 'preview'; guids = @($childGuid) } 'delete of a bar generated by a set'
    $found = (Tool 'tekla_find_objects' @{ types = @('rebar'); bbox = @{ min = @(99000, -1000, -1000); max = @(107000, 1000, 1000) }; include_quantities = $true; limit = 500 }).structuredContent
    $kg = ($found.items | Measure-Object weight_kg -Sum).Sum
    "  bbox find rebar in test area: $($found.total) bar object(s), $([math]::Round($kg,2)) kg"
    if ($found.total -lt 1) { $fail.Add('bbox find did not return the bars of the sets') }
    $mv = Do-Apply 'tekla_move_objects' @{ guids = @($b.affected[0]); vector_mm = @(0, 0, 10) } 'move set B by 10 mm up'
    $cp = Do-Apply 'tekla_copy_objects' @{ guids = @($b.affected[0]); vector_mm = @(0, 0, -10) } 'copy set B'
    "  copy created: $(@($cp.affected) -join ', ') type $($cp.objects[0].type)"
    $dp = Tool 'tekla_delete_objects' @{ mode = 'preview'; guids = @($bg) }
    $deps = @($dp.structuredContent.attached_objects_may_be_deleted)
    "  delete beam preview lists $($deps.Count) attached object(s): " + (($deps | Group-Object type | ForEach-Object { "$($_.Name)=$($_.Count)" }) -join ', ')
    if (-not ($deps | Where-Object type -eq 'RebarSet')) { $fail.Add('delete preview of the beam does not list its rebar sets') }
    $del = Tool 'tekla_delete_objects' @{ mode = 'apply'; guids = @($bg); confirm_token = $dp.structuredContent.confirm_token }
    "  deleted; attached remaining $($del.structuredContent.attached_objects_remaining)"
    $rest = (Tool 'tekla_find_objects' @{ types = @('part', 'rebar', 'rebar_set'); bbox = @{ min = @(99000, -1000, -1000); max = @(107000, 1000, 1000) }; limit = 50 }).structuredContent
    if ($rest.total -gt 0) {
        "  left after deleting the beam: " + (($rest.items | Group-Object type | ForEach-Object { "$($_.Name)=$($_.Count)" }) -join ', ')
        $sets = @($rest.items | Where-Object type -eq 'RebarSet' | ForEach-Object guid)
        if ($sets.Count) { $null = Do-Apply 'tekla_delete_objects' @{ guids = $sets } 'delete left-over sets' }
    }

    "--- apply (batch with references)"
    $steps = @(
        @{ tool = 'tekla_create_beam'; args = @{ start_mm = @($x0, 0, 0); end_mm = @($x1, 0, 0); profile = '500*300'; material = 'C40'; name = 'MCP_TEST_R_BATCH' } },
        @{ tool = 'tekla_create_rebar'; args = @{ father_part_guid = '{{step1.guid}}'; grade = $Grade; size = $Size; name = 'MCP_TEST_R_BATCHSET'; leg_faces = @(Face $bottom 35); guidelines = @(Guide @(103000, $y0, $z0) @(103000, $y1, $z0) 100 'target' 0) } },
        @{ tool = 'tekla_create_rebar_end_detail'; args = @{ rebar_set_guid = '{{step2.guid}}'; curve_mm = @(@(($x1 - 1), $y0, $z0), @(($x1 - 1), $y1, $z0)); hook = @{ shape = 'hook_90_degrees' } } },
        @{ tool = 'tekla_delete_objects'; args = @{ guids = @('{{step1.guid}}', '{{step2.guid}}') } }
    )
    $bp = Tool 'tekla_batch_execute' @{ mode = 'preview'; steps = $steps }
    if ($bp.isError) { $fail.Add("batch preview: $($bp.content[0].text)") }
    else {
        $ba = Tool 'tekla_batch_execute' @{ mode = 'apply'; steps = $steps; confirm_token = $bp.structuredContent.confirm_token }
        if ($ba.isError) { $fail.Add("batch apply: $($ba.content[0].text)") }
        $ba.structuredContent.steps | ForEach-Object { "   $($_.step) $($_.tool): $($_.summary)" }
    }
    $final = (Tool 'tekla_find_objects' @{ types = @('part', 'rebar', 'rebar_set'); bbox = @{ min = @(99000, -1000, -1000); max = @(107000, 1000, 1000) }; limit = 50 }).structuredContent
    if ($final.total -ne 0) { $fail.Add("$($final.total) object(s) left in the test area") } else { '  cleanup check: test area is empty' }
}

$in.Close(); $null = $p.WaitForExit(10000)
""
if ($fail.Count) { "FAILED ($($fail.Count)):"; $fail | ForEach-Object { "  - $_" }; exit 1 }
"PHASE 9 " + $(if ($Apply) { 'APPLY' } else { 'PREVIEW' }) + " TEST PASSED"
