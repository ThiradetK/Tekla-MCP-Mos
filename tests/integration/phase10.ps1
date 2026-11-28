# Phase 10 integration test: part fields (cast unit, numbering, pour, phase, offsets), polybeam, geometry/grid modify,
# rotate/mirror, project info.
# Default: preview only (the model is not changed) + refusal checks + project info read.
# -Apply:  creates MCP_TEST_P* objects at x >= 100000 mm and a test grid, changes and restores project info2,
#          then deletes everything it created. Run -Apply only with the user's explicit permission.
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\..\src\TeklaMcp\bin\Release\net48\TeklaMcp.exe'),
    [string]$ExpectModelPath = 'C:\TeklaStructuresModels\SSMC_Tekla',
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
    Write-Host ("{0,-26} {1,-8} {2,6} ms  {3}" -f $name, $arguments.mode, $sw.ElapsedMilliseconds, ($r.result.content[0].text -split "`n")[0])
    return $r.result
}
function Expect-Refused($name, $arguments, $label) {
    $r = Tool $name $arguments
    if (-not $r.isError) { $fail.Add("$label was accepted") } else { "  $label -> refused: $($r.structuredContent.error.message)" }
}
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

$null = Rpc 'initialize' @{ protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{ name = 'phase10-test'; version = '1' } }
$in.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
$st = Tool 'tekla_status' @{}
if ($st.structuredContent.model.path -ne $ExpectModelPath) { "ABORT: open model is $($st.structuredContent.model.path)"; $in.Close(); exit 3 }
"MODE: " + $(if ($Apply) { 'APPLY (MCP_TEST_P* objects and a test grid created and deleted; project info2 changed and restored)' } else { 'PREVIEW ONLY' })

"--- preview / refusals"
$rc = Tool 'tekla_create_beam' @{ mode = 'preview'; start_mm = @(100000, 0, 0); end_mm = @(106000, 0, 0); profile = '500*300'; material = 'C40' }
if ($rc.structuredContent.cast_unit_type -ne 'cast_in_place') { $fail.Add("concrete beam preview cast_unit_type is '$($rc.structuredContent.cast_unit_type)', expected cast_in_place (D17)") } else { '  concrete beam -> cast_in_place by default' }
$sc = Tool 'tekla_create_beam' @{ mode = 'preview'; start_mm = @(100000, 0, 0); end_mm = @(106000, 0, 0); profile = 'WF400X200X8X13'; material = 'SS400' }
if ($sc.structuredContent.cast_unit_type) { $fail.Add('steel beam preview sets cast_unit_type') } else { '  steel beam -> cast_unit_type not set' }
Expect-Refused 'tekla_create_beam' @{ mode = 'preview'; start_mm = @(0, 0, 0); end_mm = @(1000, 0, 0); profile = '500*300'; material = 'C40'; phase = 9999 } 'phase that does not exist'
Expect-Refused 'tekla_create_plate' @{ mode = 'preview'; contour_mm = @(@(0, 0, 0), @(1000, 0, 0), @(1000, 1000, 0)); profile = 'PL200'; material = 'C40'; start_offset_mm = @(0, 0, 10) } 'offsets on a plate'
Expect-Refused 'tekla_transform_objects' @{ mode = 'preview'; guids = @($st.structuredContent.model.path); operation = 'rotate'; axis_point_mm = @(0, 0, 0); axis_direction = @(0, 0, 0); angle_deg = 90 } 'rotate with a bad guid / zero axis'
$pi = Tool 'tekla_get_project_info' @{}
if ($pi.isError) { $fail.Add("get_project_info: $($pi.content[0].text)") } else { "  project: name='$($pi.structuredContent.name)' number='$($pi.structuredContent.project_number)' info2='$($pi.structuredContent.info2)'" }
$spv = Tool 'tekla_set_project_info' @{ mode = 'preview'; info2 = 'MCP_TEST' }
if ($spv.isError) { $fail.Add("set_project_info preview: $($spv.content[0].text)") } else { "  set_project_info preview: info2 '$($spv.structuredContent.changes.info2.from)' -> 'MCP_TEST'" }

if ($Apply) {
    "--- apply"
    $beam = Do-Apply 'tekla_create_beam' @{ start_mm = @(100000, 0, 0); end_mm = @(106000, 0, 0); profile = '500*300'; material = 'C40'; name = 'MCP_TEST_P_BEAM'
        part_number = @{ prefix = 'MB'; start_number = 1 }; assembly_number = @{ prefix = 'MA'; start_number = 10 }; pour_phase = 2; phase = 1
        start_offset_mm = @(50, 0, 0); end_offset_mm = @(-50, 0, 0) } 'concrete beam with part fields'
    $bg = $beam.affected[0]; "  beam: cast_unit_type=$($beam.objects[0].cast_unit_type) pour_phase=$($beam.objects[0].pour_phase) part_number=$($beam.objects[0].part_number.prefix)$($beam.objects[0].part_number.start_number)"
    $col = Do-Apply 'tekla_create_column' @{ base_mm = @(110000, 0, 0); height_mm = 3000; profile = 'WF400X200X8X13'; material = 'SS400'; name = 'MCP_TEST_P_COL'; cast_unit_type = 'precast' } 'steel column (cast_unit_type given)'
    $pb = Do-Apply 'tekla_create_polybeam' @{ profile = '400*300'; material = 'C40'; name = 'MCP_TEST_P_POLY'; contour_points = @(
        @{ point_mm = @(100000, 3000, 0) }, @{ point_mm = @(103000, 3000, 0); chamfer = @{ type = 'rounding'; x_mm = 500 } }, @{ point_mm = @(103000, 6000, 0) }) } 'polybeam with a rounded corner'
    $pl = Do-Apply 'tekla_create_plate' @{ contour_mm = @(@(107000, 0, 0), @(108000, 0, 0), @(108000, 1000, 0), @(107000, 1000, 0)); profile = 'PL200'; material = 'C40'; name = 'MCP_TEST_P_PLATE'; pour_phase = 1 } 'concrete plate'
    $null = Do-Apply 'tekla_modify_objects' @{ guids = @($bg); set = @{ start_mm = @(100000, 0, 100); end_mm = @(105000, 0, 100); cast_unit_type = 'precast'; pour_phase = 3; part_number = @{ prefix = 'MB2'; start_number = 5 }; end_offset_mm = @(0, 0, 0) } } 'modify beam geometry + fields'
    $null = Do-Apply 'tekla_modify_objects' @{ guids = @($pl.affected[0]); set = @{ contour_mm = @(@(107000, 0, 0), @(108500, 0, 0), @(108500, 1500, 0), @(107000, 1500, 0)) } } 'modify plate contour'
    $grid = Do-Apply 'tekla_create_grid' @{ coordinate_x = '100000 6000'; coordinate_y = '0 6000'; coordinate_z = '0 3000'; label_x = 'MX1 MX2'; label_y = 'MY1 MY2'; label_z = '+0 +3000'; name = 'MCP_TEST_P_GRID' } 'test grid'
    $null = Do-Apply 'tekla_modify_objects' @{ guids = @($grid.affected[0]); set = @{ coordinate_x = '100000 7000'; label_x = 'MXA MXB' } } 'modify grid coordinates + labels'
    $rot = Do-Apply 'tekla_transform_objects' @{ guids = @($bg); operation = 'rotate'; axis_point_mm = @(100000, 0, 0); axis_direction = @(0, 0, 1); angle_deg = 90 } 'rotate beam 90 deg about Z'
    $mir = Do-Apply 'tekla_transform_objects' @{ guids = @($pl.affected[0]); operation = 'mirror'; mirror_point_mm = @(100000, -1000); angle_deg = 0; copy = $true } 'mirror copy of plate'
    $rpc = Do-Apply 'tekla_transform_objects' @{ guids = @($pb.affected[0]); operation = 'rotate'; axis_point_mm = @(103000, 3000, 0); axis_direction = @(0, 0, 1); angle_deg = -45; copy = $true } 'rotated copy of polybeam'
    "  mirror copy: $(@($mir.affected) -join ', '); rotated copy: $(@($rpc.affected) -join ', ')"

    "--- project info (change and restore)"
    $orig = (Tool 'tekla_get_project_info' @{}).structuredContent.info2
    $null = Do-Apply 'tekla_set_project_info' @{ info2 = 'MCP_TEST' } 'set project info2'
    $back = Do-Apply 'tekla_set_project_info' @{ info2 = $orig } 'restore project info2'
    if ((Tool 'tekla_get_project_info' @{}).structuredContent.info2 -ne $orig) { $fail.Add('project info2 not restored') } else { "  info2 restored to '$orig'" }

    "--- batch with references"
    $steps = @(
        @{ tool = 'tekla_create_polybeam'; args = @{ profile = '400*300'; material = 'C40'; name = 'MCP_TEST_P_BPOLY'; contour_points = @(@{ point_mm = @(112000, 0, 0) }, @{ point_mm = @(115000, 0, 0) }, @{ point_mm = @(115000, 3000, 0) }) } },
        @{ tool = 'tekla_transform_objects'; args = @{ guids = @('{{step1.guid}}'); operation = 'mirror'; mirror_point_mm = @(112000, 0); angle_deg = 90 } },
        @{ tool = 'tekla_delete_objects'; args = @{ guids = @('{{step1.guid}}') } }
    )
    $bp = Tool 'tekla_batch_execute' @{ mode = 'preview'; steps = $steps }
    if ($bp.isError) { $fail.Add("batch preview: $($bp.content[0].text)") }
    else {
        $ba = Tool 'tekla_batch_execute' @{ mode = 'apply'; steps = $steps; confirm_token = $bp.structuredContent.confirm_token }
        if ($ba.isError) { $fail.Add("batch apply: $($ba.content[0].text)") }
        $ba.structuredContent.steps | ForEach-Object { "   $($_.step) $($_.tool): $($_.summary)" }
    }

    "--- cleanup"
    $made = @($bg, $col.affected[0], $pb.affected[0], $pl.affected[0]) + @($mir.affected) + @($rpc.affected) | Where-Object { $_ }
    $null = Do-Apply 'tekla_delete_objects' @{ guids = $made } 'delete test parts'
    $null = Do-Apply 'tekla_delete_objects' @{ guids = @($grid.affected[0]) } 'delete test grid'
    $left = (Tool 'tekla_find_objects' @{ name = 'MCP_TEST_P*'; types = @('part', 'grid'); limit = 20 }).structuredContent
    if ($left.total -ne 0) { $fail.Add("$($left.total) MCP_TEST_P object(s) left") } else { '  cleanup check: no MCP_TEST_P objects left' }
}

$in.Close(); $null = $p.WaitForExit(10000)
""
if ($fail.Count) { "FAILED ($($fail.Count)):"; $fail | ForEach-Object { "  - $_" }; exit 1 }
"PHASE 10 " + $(if ($Apply) { 'APPLY' } else { 'PREVIEW' }) + " TEST PASSED"
