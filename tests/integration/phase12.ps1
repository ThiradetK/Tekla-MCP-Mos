# Phase 12 integration test: part cut, plane cut, fitting, edge chamfer, part features, plate chamfers,
# cast unit assembly + remove from assembly, feature delete preview, and check_rebar on a slab with an opening.
# Default: preview only (the model is not changed) + refusal checks.
# -Apply:  creates MCP_TEST_F* objects at x >= 100000 mm, checks read-back, then deletes everything it created.
#          Run -Apply only with the user's explicit permission.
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
    Write-Host ("{0,-28} {1,-8} {2,6} ms  {3}" -f $name, $arguments.mode, $sw.ElapsedMilliseconds, ($r.result.content[0].text -split "`n")[0])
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
    if (-not $ap.structuredContent.verification.ok) { $msg = ($ap.structuredContent.verification.mismatches) -join '; '; $fail.Add("$label read-back: $msg"); "  MISMATCH: $msg" }
    return $ap.structuredContent
}
function Vol($r) { if ($r.objects) { "volume $($r.objects[0].father_volume_mm3_before) -> $($r.objects[0].father_volume_mm3_after) mm3" } }
$area = @{ min = @(99000, -2000, -2000); max = @(125000, 5000, 5000) }

$null = Rpc 'initialize' @{ protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{ name = 'phase12-test'; version = '1' } }
$in.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
$st = Tool 'tekla_status' @{}
if ($st.structuredContent.model.path -ne $ExpectModelPath) { "ABORT: open model is $($st.structuredContent.model.path)"; $in.Close(); exit 3 }
"MODE: " + $(if ($Apply) { 'APPLY (MCP_TEST_F* objects created and deleted)' } else { 'PREVIEW ONLY' })

"--- preview / refusals"
$host1 = (Tool 'tekla_find_objects' @{ material = 'C40'; limit = 1 }).structuredContent.items[0]
$pv = Tool 'tekla_create_cut' @{ mode = 'preview'; father_part_guid = $host1.guid; cut_type = 'plane'; plane_origin_mm = @(0, 0, 0); plane_axis_x = @(0, 1, 0); plane_axis_y = @(0, 0, 1) }
if ($pv.isError) { $fail.Add("plane cut preview: $($pv.content[0].text)") } else { "  plane cut preview: volume before $($pv.structuredContent.father_volume_mm3_before) mm3" }
Expect-Refused 'tekla_create_cut' @{ mode = 'preview'; father_part_guid = $host1.guid; cut_type = 'part'; start_mm = @(0, 0, 0); end_mm = @(1000, 0, 0) } 'part cut without profile'
Expect-Refused 'tekla_create_fitting' @{ mode = 'preview'; father_part_guid = $host1.guid; plane_origin_mm = @(0, 0, 0); plane_axis_x = @(0, 1, 0); plane_axis_y = @(0, 2, 0) } 'fitting with parallel axes'
Expect-Refused 'tekla_remove_from_assembly' @{ mode = 'preview'; part_guids = @($host1.guid) } 'remove a main part from its assembly'
$ft = Tool 'tekla_get_part_features' @{ guid = $host1.guid }
if ($ft.isError) { $fail.Add("part features: $($ft.content[0].text)") } else { "  existing part features: $($ft.structuredContent.total), volume $($ft.structuredContent.volume_mm3) mm3" }

if ($Apply) {
    $made = New-Object Collections.Generic.List[string]
    try {
        "--- apply: beam features"
        $beam = Do-Apply 'tekla_create_beam' @{ start_mm = @(100000, 0, 0); end_mm = @(106000, 0, 0); profile = '500*300'; material = 'C40'; name = 'MCP_TEST_F_BEAM' } 'beam'
        $bg = $beam.affected[0]; $made.Add($bg)
        $c1 = Do-Apply 'tekla_create_cut' @{ father_part_guid = $bg; cut_type = 'part'; profile = '200*200'; start_mm = @(103000, -300, -250); end_mm = @(103000, 300, -250) } 'part cut (200x200 hole across the beam)'
        "  part cut: $(Vol $c1)"
        $c2 = Do-Apply 'tekla_create_cut' @{ father_part_guid = $bg; cut_type = 'plane'; plane_origin_mm = @(105800, 0, 0); plane_axis_x = @(0, 1, 0); plane_axis_y = @(0, 0, 1) } 'plane cut at x 105800'
        "  plane cut: $(Vol $c2)"
        $f1 = Do-Apply 'tekla_create_fitting' @{ father_part_guid = $bg; plane_origin_mm = @(99900, 0, 0); plane_axis_x = @(0, 1, 0); plane_axis_y = @(0, 0, 1) } 'fitting at x 99900'
        "  fitting: $(Vol $f1)"
        $ec = Do-Apply 'tekla_create_edge_chamfer' @{ father_part_guid = $bg; first_end_mm = @(100500, -150, -500); second_end_mm = @(102500, -150, -500); chamfer = @{ type = 'line'; x_mm = 30; y_mm = 30 } } 'edge chamfer 30x30'
        "  edge chamfer: $(Vol $ec)"
        $fe = (Tool 'tekla_get_part_features' @{ guid = $bg }).structuredContent
        "  features on beam: " + (($fe.features | ForEach-Object { $_.type }) -join ', ')
        if ($fe.total -ne 4) { $fail.Add("expected 4 features on the beam, got $($fe.total)") }
        $dpb = Tool 'tekla_delete_objects' @{ mode = 'preview'; guids = @($bg) }
        $deps = @($dpb.structuredContent.attached_objects_may_be_deleted)
        "  delete beam preview lists: " + (($deps | Group-Object type | ForEach-Object { "$($_.Name)=$($_.Count)" }) -join ', ')
        if (($deps | Where-Object { $_.type -in 'BooleanPart', 'CutPlane', 'Fitting', 'EdgeChamfer' }).Count -ne 4) { $fail.Add('delete preview of the beam does not list its 4 features') }
        $ecg = $ec.affected[0]
        $dpf = Tool 'tekla_delete_objects' @{ mode = 'preview'; guids = @($ecg) }
        if ($dpf.structuredContent.objects[0].father_part_guid -ne $bg) { $fail.Add('feature delete preview does not show the father part') } else { "  delete chamfer preview shows father part $bg" }
        $null = Tool 'tekla_delete_objects' @{ mode = 'apply'; guids = @($ecg); confirm_token = $dpf.structuredContent.confirm_token }
        $fe2 = (Tool 'tekla_get_part_features' @{ guid = $bg }).structuredContent
        if ($fe2.total -ne 3) { $fail.Add("after deleting the chamfer expected 3 features, got $($fe2.total)") } else { "  chamfer deleted: 3 features left, volume $($fe2.volume_mm3) mm3" }

        "--- apply: plate chamfers, cast unit"
        $pl = Do-Apply 'tekla_create_plate' @{ profile = 'PL200'; material = 'C40'; name = 'MCP_TEST_F_PLATE'; contour_points = @(
            @{ point_mm = @(108000, 0, 0); chamfer = @{ type = 'rounding'; x_mm = 200 } }, @{ point_mm = @(110000, 0, 0) }, @{ point_mm = @(110000, 1500, 0); chamfer = @{ type = 'line'; x_mm = 150; y_mm = 150 } }, @{ point_mm = @(108000, 1500, 0) }) } 'plate with corner chamfers'
        $pg = $pl.affected[0]; $made.Add($pg)
        $null = Do-Apply 'tekla_modify_objects' @{ guids = @($pg); set = @{ contour_points = @(@{ point_mm = @(108000, 0, 0) }, @{ point_mm = @(110000, 0, 0); chamfer = @{ type = 'line'; x_mm = 100; y_mm = 100 } }, @{ point_mm = @(110000, 1500, 0) }, @{ point_mm = @(108000, 1500, 0) }) } } 'modify plate contour + chamfer'
        $asm = Do-Apply 'tekla_create_assembly' @{ main_part_guid = $bg; secondary_part_guids = @($pg); name = 'MCP_TEST_F_CU' } 'cast unit assembly (beam + plate)'
        $ra = Do-Apply 'tekla_remove_from_assembly' @{ part_guids = @($pg) } 'remove plate from the cast unit'

        "--- apply: slab opening + check_rebar"
        $slab = Do-Apply 'tekla_create_plate' @{ contour_mm = @(@(112000, 0, 0), @(118000, 0, 0), @(118000, 3000, 0), @(112000, 3000, 0)); profile = 'PL200'; material = 'C40'; name = 'MCP_TEST_F_SLAB' } 'slab'
        $sg = $slab.affected[0]; $made.Add($sg)
        $mesh = Do-Apply 'tekla_create_rebar_mesh' @{ father_part_guid = $sg; mesh_type = 'polygon'; name = 'MCP_TEST_F_MESH'; grade = 'H'; longitudinal_size = '12'; cross_size = '12'; longitudinal_spacing_mm = @(200); cross_spacing_mm = @(250)
            polygon_mm = @(@(112000, 0, -100), @(118000, 0, -100), @(118000, 3000, -100), @(112000, 3000, -100)); start_mm = @(112000, 0, -100); end_mm = @(118000, 0, -100); cross_bar_location = 'above'
            left_overhang_longitudinal_mm = 0; right_overhang_longitudinal_mm = 0; left_overhang_cross_mm = 0; right_overhang_cross_mm = 0; on_plane_offsets_mm = @(40); from_plane_offset_mm = 40
            start_offset = @{ type = 'cover_thickness'; value_mm = 40 }; end_offset = @{ type = 'cover_thickness'; value_mm = 40 }; cut_by_father_part_cuts = $true } 'slab mesh (cut by part cuts)'
        $op = Do-Apply 'tekla_create_cut' @{ father_part_guid = $sg; cut_type = 'part'; profile = 'PL400'; contour_mm = @(@(114500, 1000, 0), @(115500, 1000, 0), @(115500, 2000, 0), @(114500, 2000, 0)) } 'slab opening 1000x1000'
        "  opening: $(Vol $op)"
        $ck = Tool 'tekla_check_rebar' @{ guids = @($sg); min_cover_mm = 30; issues_only = $false; limit = 5 }
        "  check slab with opening (min 30): " + (($ck.structuredContent.items | ForEach-Object { "$($_.name)=$($_.min_cover_mm)mm[$($_.issues -join '/')] outside=$($_.points_outside_all_parts)" }) -join ', ')
    } finally {
        "--- cleanup"
        if ($made.Count) { $null = Do-Apply 'tekla_delete_objects' @{ guids = @($made) } 'delete test parts (with features and rebar)' }
        $left = (Tool 'tekla_find_objects' @{ types = @('part', 'rebar'); bbox = $area; limit = 50 }).structuredContent
        if ($left.total -ne 0) { $fail.Add("$($left.total) object(s) left in the test area") } else { '  cleanup check: no parts or rebar left in the test area' }
    }
}

$in.Close(); $null = $p.WaitForExit(10000)
""
if ($fail.Count) { "FAILED ($($fail.Count)):"; $fail | ForEach-Object { "  - $_" }; exit 1 }
"PHASE 12 " + $(if ($Apply) { 'APPLY' } else { 'PREVIEW' }) + " TEST PASSED"
