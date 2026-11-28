# Phase 11 integration test: single/group extras (hooks, offsets, exclude, spacing type, numbering), rebar mesh, splice, tekla_check_rebar.
# Default: preview only (the model is not changed) + refusal checks + a read-only check_rebar on an existing part.
# -Apply:  creates MCP_TEST_M* objects at x >= 100000 mm, checks read-back, then deletes everything it created.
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
    if (-not $ap.structuredContent.verification.ok) { $msg = ($ap.structuredContent.verification.mismatches) -join '; '; $fail.Add("$label read-back: " + $msg); "  MISMATCH: $msg" }
    return $ap.structuredContent
}
$area = @{ min = @(99000, -2000, -2000); max = @(125000, 5000, 5000) }

$null = Rpc 'initialize' @{ protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{ name = 'phase11-test'; version = '1' } }
$in.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
$st = Tool 'tekla_status' @{}
if ($st.structuredContent.model.path -ne $ExpectModelPath) { "ABORT: open model is $($st.structuredContent.model.path)"; $in.Close(); exit 3 }
"MODE: " + $(if ($Apply) { 'APPLY (MCP_TEST_M* objects created and deleted)' } else { 'PREVIEW ONLY' })

"--- preview / refusals"
$host1 = (Tool 'tekla_find_objects' @{ material = 'C40'; limit = 1 }).structuredContent.items[0]
$single = @{ kind = 'single'; father_part_guid = $host1.guid; grade = $Grade; size = $Size; points_mm = @(@(0, 0, 0), @(1000, 0, 0)) }
Expect-Refused 'tekla_create_rebar' (@{ mode = 'preview'; start_hook = @{ shape = 'hook_90_degrees'; length_mm = 150 } } + $single) 'standard hook with a length'
Expect-Refused 'tekla_create_rebar' (@{ mode = 'preview'; start_hook = @{ shape = 'custom_hook'; angle_deg = 90 } } + $single) 'custom hook without radius/length'
Expect-Refused 'tekla_create_rebar' (@{ mode = 'preview'; exclude_type = 'first' } + $single) 'exclude_type on a single rebar'
$pv = Tool 'tekla_create_rebar' (@{ mode = 'preview'; start_hook = @{ shape = 'custom_hook'; angle_deg = 90; radius_mm = 30; length_mm = 150 }; end_offset = @{ type = 'cover_thickness'; value_mm = 35 } } + $single)
if ($pv.isError) { $fail.Add("single preview with hook/offset: $($pv.content[0].text)") } else { '  single with custom hook + end offset previews' }
Expect-Refused 'tekla_create_rebar_mesh' @{ mode = 'preview'; father_part_guid = $host1.guid; mesh_type = 'polygon'; catalog_name = 'NO_SUCH_MESH'; start_mm = @(0, 0, 0); end_mm = @(1000, 0, 0); cross_bar_location = 'above'
    left_overhang_longitudinal_mm = 0; right_overhang_longitudinal_mm = 0; left_overhang_cross_mm = 0; right_overhang_cross_mm = 0; on_plane_offsets_mm = @(40); from_plane_offset_mm = 40
    start_offset = @{ type = 'cover_thickness'; value_mm = 40 }; end_offset = @{ type = 'cover_thickness'; value_mm = 40 }; polygon_mm = @(@(0, 0, 0), @(1000, 0, 0), @(1000, 1000, 0)) } 'mesh with an unknown catalog name'
$meshCat = Tool 'tekla_list_catalog' @{ kind = 'mesh'; limit = 3 }
"  mesh catalog: $($meshCat.structuredContent.total) items, first $($meshCat.structuredContent.items[0].name) ($($meshCat.structuredContent.items[0].grade) $($meshCat.structuredContent.items[0].longitudinal_size)@$($meshCat.structuredContent.items[0].longitudinal_spacing_mm))"
$chk = Tool 'tekla_check_rebar' @{ guids = @($host1.guid); min_cover_mm = 25; issues_only = $false; limit = 3 }
if ($chk.isError) { $fail.Add("check_rebar read-only: $($chk.content[0].text)") } else { "  check existing part: $($chk.structuredContent.checked_rebar_objects) rebar objects; extending into other parts $($chk.structuredContent.extending_into_other_parts); issues " + (($chk.structuredContent.issue_counts.PSObject.Properties | ForEach-Object { "$($_.Name)=$($_.Value)" }) -join ', ') }
$chk2 = Tool 'tekla_check_rebar' @{ guids = @($host1.guid); min_cover_mm = 25; extensions_are_issues = $true; limit = 3 }
"  same with extensions_are_issues: issues " + (($chk2.structuredContent.issue_counts.PSObject.Properties | ForEach-Object { "$($_.Name)=$($_.Value)" }) -join ', ')
if ($chk.structuredContent.extending_into_other_parts -gt 0 -and $chk.structuredContent.issue_counts.crosses_part_surface -ge $chk2.structuredContent.issue_counts.crosses_part_surface) { $fail.Add('starter bars are still counted as crossing issues') }

if ($Apply) {
    $bg = $null; $sg = $null
    try {
    "--- apply: beam bars"
    $beam = Do-Apply 'tekla_create_beam' @{ start_mm = @(100000, 0, 0); end_mm = @(106000, 0, 0); profile = '500*300'; material = 'C40'; name = 'MCP_TEST_M_BEAM' } 'beam'
    $bg = $beam.affected[0]
    $sr = Do-Apply 'tekla_create_rebar' @{ kind = 'single'; father_part_guid = $bg; grade = $Grade; size = $Size; name = 'MCP_TEST_M_SR'; points_mm = @(@(100100, -100, -440), @(105900, -100, -440))
        start_hook = @{ shape = 'custom_hook'; angle_deg = 90; radius_mm = 30; length_mm = 150 }; end_hook = @{ shape = 'hook_90_degrees' }
        end_offset = @{ type = 'cover_thickness'; value_mm = 35 }; on_plane_offsets_mm = @(0); numbering_series = @{ prefix = 'SR'; start_number = 3 } } 'single rebar with hooks/offset/numbering'
    $gr = Do-Apply 'tekla_create_rebar' @{ kind = 'group'; father_part_guid = $bg; grade = $Grade; size = $Size; name = 'MCP_TEST_M_GRP'; points_mm = @(@(100050, -100, -450), @(105950, -100, -450))
        start_mm = @(100050, -100, -450); end_mm = @(100050, 100, -450); spacing_type = 'exact_spacings'; spacings_mm = @(100, 100); exclude_type = 'first'
        start_from_plane_offset_mm = 0; end_from_plane_offset_mm = 0; start_hook = @{ shape = 'hook_90_degrees' } } 'group exact spacings, exclude first'
    "  group: $($gr.objects[0].number_of_bars) bars (3 positions, first excluded)"
    $g1 = Do-Apply 'tekla_create_rebar' @{ kind = 'group'; father_part_guid = $bg; grade = $Grade; size = $Size; name = 'MCP_TEST_M_G1'; points_mm = @(@(100050, -100, -60), @(103000, -100, -60)); start_mm = @(100050, -100, -60); end_mm = @(100050, 100, -60); spacing_mm = 100 } 'group 1 (top, left half)'
    $g2 = Do-Apply 'tekla_create_rebar' @{ kind = 'group'; father_part_guid = $bg; grade = $Grade; size = $Size; name = 'MCP_TEST_M_G2'; points_mm = @(@(103000, -100, -60), @(105950, -100, -60)); start_mm = @(103000, -100, -60); end_mm = @(103000, 100, -60); spacing_mm = 100 } 'group 2 (top, right half)'
    $sp = Do-Apply 'tekla_create_rebar_splice' @{ rebar1_guid = $g1.affected[0]; rebar2_guid = $g2.affected[0]; type = 'lap_both'; lap_length_mm = 500; offset_mm = 0; bar_positions = 'parallel' } 'splice lap 500'
    if ($sp.objects) { "  splice: g1 end $($sp.objects[0].rebar1_before_mm[1] -join ',') -> $($sp.objects[0].rebar1_after_mm[1] -join ','); g2 start $($sp.objects[0].rebar2_before_mm[0] -join ',') -> $($sp.objects[0].rebar2_after_mm[0] -join ',')" }
    $ck = Tool 'tekla_check_rebar' @{ guids = @($bg); min_cover_mm = 30; issues_only = $false; limit = 20 }
    "  check beam (min 30): $($ck.structuredContent.checked_rebar_objects) objects; " + (($ck.structuredContent.items | ForEach-Object { "$($_.name)=$($_.min_cover_mm)mm[$($_.issues -join '/')]" }) -join ', ')
    $cs = ($ck.structuredContent.items | Where-Object name -eq 'MCP_TEST_M_GRP')
    if ($cs -and [math]::Abs($cs.min_cover_mm - 43) -gt 3) { "  note: group cover measured $($cs.min_cover_mm) mm (bars 50 mm from the bottom face minus radius)" }

    "--- apply: slab meshes"
    $slab = Do-Apply 'tekla_create_plate' @{ contour_mm = @(@(110000, 0, 0), @(116000, 0, 0), @(116000, 3000, 0), @(110000, 3000, 0)); profile = 'PL200'; material = 'C40'; name = 'MCP_TEST_M_SLAB' } 'slab'
    $sg = $slab.affected[0]
    $zb = -100
    $common = @{ father_part_guid = $sg; start_mm = @(110000, 0, $zb); end_mm = @(116000, 0, $zb); cross_bar_location = 'above'
        left_overhang_longitudinal_mm = 0; right_overhang_longitudinal_mm = 0; left_overhang_cross_mm = 0; right_overhang_cross_mm = 0
        on_plane_offsets_mm = @(40); from_plane_offset_mm = 40; start_offset = @{ type = 'cover_thickness'; value_mm = 40 }; end_offset = @{ type = 'cover_thickness'; value_mm = 40 } }
    $m1 = Do-Apply 'tekla_create_rebar_mesh' (@{ mesh_type = 'polygon'; name = 'MCP_TEST_M_MESH1'; grade = $Grade; longitudinal_size = $Size; cross_size = $Size; longitudinal_spacing_mm = @(200); cross_spacing_mm = @(250)
        polygon_mm = @(@(110000, 0, $zb), @(116000, 0, $zb), @(116000, 3000, $zb), @(110000, 3000, $zb)) } + $common) 'user-defined polygon mesh (bottom)'
    if ($m1.objects) {
        $q1 = (Tool 'tekla_get_objects' @{ guids = @($m1.affected[0]) }).structuredContent.items[0]
        "  mesh 1 quantity (Tekla WEIGHT_TOTAL): $($q1.weight_kg) kg"
        if (-not ($q1.weight_kg -gt 0)) { $fail.Add('user-defined mesh weight is still 0') }
    }
    $fit = Tool 'tekla_create_rebar_mesh' (@{ mode = 'preview'; mesh_type = 'rectangular'; name = 'x'; catalog_name = $meshCat.structuredContent.items[0].name; length_mm = 6000; width_mm = 2400; bend_radius_mm = 26 } + $common)
    if (-not ($fit.structuredContent.warnings | Where-Object { $_ -like 'length_mm*does not fit*' })) { $fail.Add('no fit warning for a 6000 mm rectangular mesh on a 6000 mm slab') } else { "  fit warning: $($fit.structuredContent.warnings[0])" }
    if ($m1.objects) { "  mesh 1: $($m1.objects[0].number_of_bars) bars, outside part $($m1.objects[0].bars_outside_part)" }
    $cat = $meshCat.structuredContent.items[0].name
    $m2 = Do-Apply 'tekla_create_rebar_mesh' (@{ mesh_type = 'rectangular'; name = 'MCP_TEST_M_MESH2'; catalog_name = $cat; length_mm = 5900; width_mm = 2400; bend_radius_mm = 26 } + $common) "catalog rectangular mesh $cat (bottom)"
    if ($m2.objects) { "  mesh 2: $($m2.objects[0].number_of_bars) bars, outside part $($m2.objects[0].bars_outside_part)" }
    $cks = Tool 'tekla_check_rebar' @{ guids = @($sg); min_cover_mm = 30; issues_only = $false; limit = 5 }
    "  check slab (min 30): " + (($cks.structuredContent.items | ForEach-Object { "$($_.name)=$($_.min_cover_mm)mm[$($_.issues -join '/')]" }) -join ', ')
    $kg = (Tool 'tekla_find_objects' @{ types = @('rebar'); bbox = $area; include_quantities = $true; limit = 100 }).structuredContent
    "  quantities in test area: $($kg.total) rebar objects, " + [math]::Round((($kg.items | Measure-Object weight_kg -Sum).Sum), 2) + " kg (meshes: " + (($kg.items | Where-Object type -eq 'RebarMesh' | ForEach-Object { "$($_.weight_kg) kg" }) -join ', ') + ")"

    } finally {
    "--- cleanup"
    $null = Do-Apply 'tekla_delete_objects' @{ guids = @(@($bg, $sg) | Where-Object { $_ }) } 'delete beam + slab (with their rebar)'
    $left = (Tool 'tekla_find_objects' @{ types = @('part', 'rebar', 'rebar_set'); bbox = $area; limit = 50 }).structuredContent
    if ($left.total -ne 0) { $fail.Add("$($left.total) object(s) left in the test area") } else { '  cleanup check: no parts or rebar left in the test area' }
    }
}

$in.Close(); $null = $p.WaitForExit(10000)
""
if ($fail.Count) { "FAILED ($($fail.Count)):"; $fail | ForEach-Object { "  - $_" }; exit 1 }
"PHASE 11 " + $(if ($Apply) { 'APPLY' } else { 'PREVIEW' }) + " TEST PASSED"
