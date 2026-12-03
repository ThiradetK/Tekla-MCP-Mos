# Phase 19 integration test: footing U bars (C1), concrete covers for rebar sets (C2), column size_x/size_y (C3), rebar name warning (C4).
# Without -Apply only reads, previews and refusals run (nothing changes); they use part PartGuid (F2 footing 1000 x 1500 x 800).
# -Apply WRITES into the open model copy: test footing MCP_P19_FOOTING (column 1000 x 1500, z -500..300) at x 100000..101000, footing rebar
# (4 sets + 8 modifiers) and cover UDAs on it, then deletes the footing with everything on it. Never run it on SSMC_Tekla.
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\..\src\TeklaMcp\bin\Release\net48\TeklaMcp.exe'),
    [string]$ExpectModelPath = 'C:\TeklaStructuresModels\Rebar-from-MCP',
    [string]$PartGuid = '99f6f585-daf5-4e4c-a080-70142830bc8e',   # F2 footing (any concrete part works: previews only)
    [switch]$Apply,
    [switch]$Keep   # with -Apply: leave the test footing and its rebar in the model; the next -Apply run deletes it first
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
    Write-Host ("{0,-32} {1,-8} {2,6} ms  {3}" -f $name, $arguments.mode, $sw.ElapsedMilliseconds, ($r.result.content[0].text -split "`n")[0])
    return $r.result
}
function Check($cond, $label) { if ($cond) { "  ok: $label" } else { $fail.Add($label) } }
function Preview($name, $arguments) { $a = @{} + $arguments; $a.mode = 'preview'; $r = Tool $name $a; foreach ($w in $r.structuredContent.warnings) { Write-Host "  warning: $w" }; return $r }
# apply after preview; $expectOk = $false when the read-back is expected to fail (returns the result either way)
function Do-Apply($name, $arguments, $label, [bool]$expectOk = $true) {
    $pv = Preview $name $arguments
    if ($pv.isError) { $fail.Add("$label preview: $($pv.content[0].text)"); return $null }
    $a = @{} + $arguments; $a.mode = 'apply'; $a.confirm_token = $pv.structuredContent.confirm_token
    $ap = Tool $name $a
    if ($ap.isError) { $fail.Add("$label apply: $($ap.content[0].text)"); return $null }
    $ok = [bool]$ap.structuredContent.verification.ok
    Write-Host ("  verification ok=$ok " + (($ap.structuredContent.verification.mismatches) -join '; '))
    if ($ok -ne $expectOk) { $fail.Add("$label verification ok=$ok, expected $expectOk") }
    return $ap.structuredContent
}
function With($h, $extra) { $c = @{} + $h; foreach ($k in $extra.Keys) { $c[$k] = $extra[$k] }; return $c }
function Box($x0, $x1, $y0, $y1, $z) { @(@($x0, $y0, $z), @($x1, $y0, $z), @($x1, $y1, $z), @($x0, $y1, $z)) }
function Zone($s, $type) { ,@(@{ spacing_mm = $s; spacing_type = $type; length = 100; length_type = 'relative' }) }


$null = Rpc 'initialize' @{ protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{ name = 'phase19'; version = '1' } }
$st = Tool 'tekla_status' @{}
if ($st.structuredContent.model.path -ne $ExpectModelPath) { "ABORT: open model is $($st.structuredContent.model.path), expected $ExpectModelPath"; $in.Close(); exit 3 }
$fr = @{ grade = 'SD40'; size = '20'; cover_mm = 50; outer_direction = 'x'; spacing_mm = 175; hook_radius_mm = 60; modifier_inset_mm = 100 }

# ---- C1 preview on F2 (1000 x 1500 x 800) ----
$pv = Preview 'tekla_create_footing_rebar' ($fr + @{ father_part_guid = $PartGuid })
$lay = @{}; foreach ($x in $pv.structuredContent.layers) { $lay[$x.layer] = $x }
Check ($lay.Count -eq 4) "C1 preview has 4 layers"
Check ($lay.bottom_outer.hook_length_mm -eq 618 -and $lay.bottom_inner.hook_length_mm -eq 596 -and $lay.top_outer.hook_length_mm -eq 618 -and $lay.top_inner.hook_length_mm -eq 596) "C1 hook lengths 618/596/618/596 (got $($lay.bottom_outer.hook_length_mm)/$($lay.bottom_inner.hook_length_mm)/$($lay.top_outer.hook_length_mm)/$($lay.top_inner.hook_length_mm))"
Check ($lay.bottom_outer.bar_direction -eq 'x' -and $lay.bottom_inner.cover_mm -eq 72) "C1 outer x, inner cover c + d = 72"
Check ($lay.bottom_outer.spacing_prediction[0].bars -eq 9 -and $lay.bottom_inner.spacing_prediction[0].bars -eq 6) "C1 predicted bars 9 (1378 @175) and 6 (878 @175) (got $($lay.bottom_outer.spacing_prediction[0].bars)/$($lay.bottom_inner.spacing_prediction[0].bars))"
Check ((@($pv.structuredContent.warnings) -match 'lie in the same vertical lines').Count -eq 2) "C1 warns that top and bottom legs overlap (x and y)"
Check ((@($pv.structuredContent.warnings) -match 'differs from the catalog bend radius').Count -eq 1) "C1 warns R 60 <> catalog radius (shape 99)"
$r = Preview 'tekla_create_footing_rebar' (With $fr @{ father_part_guid = $PartGuid; modifier_inset_mm = 500 })
Check ($r.isError -and $r.structuredContent.error.message -like '*leaves no bar*') "C1 refuses an inset longer than half the bar"

# ---- C2 preview on F2 ----
$pv = Preview 'tekla_set_rebar_set_covers' @{ part_guids = @($PartGuid); coordinate_system = 'local'; bottom_mm = 75; start_mm = 50 }
Check (-not $pv.isError -and $pv.structuredContent.parts.Count -eq 1 -and $pv.structuredContent.parts[0].to.coordinate_system -eq 'local (1)') "C2 preview lists the part with coordinate_system local (1)"
"  current covers: " + ($pv.structuredContent.parts[0].from | ConvertTo-Json -Compress) + ", rebar objects " + $pv.structuredContent.parts[0].rebar_objects
$r = Preview 'tekla_set_rebar_set_covers' @{ part_guids = @($PartGuid); coordinate_system = 'global'; front_mm = 50 }
Check ($r.isError -and $r.structuredContent.error.message -like '*front_mm is not used*') "C2 refuses front_mm with global"

# ---- C3 previews ----
$col = @{ base_mm = @(100500, 0, -500); height_mm = 800; size_x_mm = 1000; size_y_mm = 1500; material = 'C40'; name = 'MCP_P19_FOOTING'; class = '8' }
$pv = Preview 'tekla_create_column' $col
Check ($pv.structuredContent.profile -eq '1000*1500' -and $pv.structuredContent.position.plane -eq 'middle' -and $pv.structuredContent.position.depth -eq 'middle') "C3 profile 1000*1500, position middle/middle (got $($pv.structuredContent.profile) $($pv.structuredContent.position | ConvertTo-Json -Compress))"
$r = Preview 'tekla_create_column' ($col + @{ profile = '1000*1500' })
Check ($r.isError -and $r.structuredContent.error.message -like '*not both*') "C3 refuses sizes with profile"
$r = Preview 'tekla_create_column' (With $col @{ top_mm = @(100600, 0, 300) })
Check ($r.isError -and $r.structuredContent.error.message -like '*vertical*') "C3 refuses a sloped column with sizes"
$r = Preview 'tekla_create_column' (With $col @{ material = 'SS400' })
Check ($r.isError -and $r.structuredContent.error.message -like '*concrete*') "C3 refuses sizes for steel"
$r = Preview 'tekla_create_column' @{ base_mm = @(100500, 0, -500); height_mm = 800; material = 'C40' }
Check ($r.isError -and $r.structuredContent.error.message -like '*profile is required*') "C3 refuses no profile and no sizes"

# ---- C4 ----
$pv = Preview 'tekla_create_rebar' @{ father_part_guid = $PartGuid; grade = 'SD40'; size = '20'; name = 'DB20'; leg_faces = @(@{ contour_mm = (Box 0 1000 0 1000 0); cover_mm = 50 }); guidelines = @(@{ curve_mm = @(@(0, 0, 0), @(0, 1000, 0)); start_offset_mm = 61; end_offset_mm = 61; zones = (Zone 175 'target') }) }
Check ((@($pv.structuredContent.warnings) -match "name 'DB20' contains digits").Count -eq 1) "C4 warns on a name with digits"
$pv = Preview 'tekla_create_rebar' @{ father_part_guid = $PartGuid; grade = 'SD40'; size = '20'; leg_faces = @(@{ contour_mm = (Box 0 1000 0 1000 0); cover_mm = 50 }); guidelines = @(@{ curve_mm = @(@(0, 0, 0), @(0, 1000, 0)); start_offset_mm = 61; end_offset_mm = 61; zones = (Zone 175 'target') }) }
"  name without the argument: '$($pv.structuredContent.name)' (from settings.json rebarNameByGradePrefix if the user set it)"

if ($Apply) {
    $box = @{ min = @(99900, -900, -600); max = @(101100, 900, 400) }
    $old = @((Tool 'tekla_find_objects' @{ bbox = $box; name = 'MCP_P19_FOOTING' }).structuredContent.items | ForEach-Object { $_.guid })
    if ($old.Count) { Write-Host "  deleting $($old.Count) footing(s) left by an earlier run"; $null = Do-Apply 'tekla_delete_objects' @{ guids = $old } 'old test footings' }
    $other = (Tool 'tekla_find_objects' @{ bbox = $box }).structuredContent.total
    if ($other) { $fail.Add("$other other object(s) in the test box: stopped"); $in.Close(); $fail; exit 1 }
    # C3: column 1000 x 1500 centred on (100500, 0), z -500..300 (= F1 moved to x 100 m)
    $c3 = Do-Apply 'tekla_create_column' $col 'C3 column with sizes'
    $fg = $c3.affected[0]; "  footing $fg solid $($c3.objects[0].solid_size_mm -join ' x ')"
    Check ((@($c3.objects[0].solid_size_mm | ForEach-Object { [double]$_ }) -join ',') -eq '1000,1500,800') "C3 solid 1000 x 1500 x 800"
    # C1: 4 sets + 8 modifiers
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $c1 = Do-Apply 'tekla_create_footing_rebar' ($fr + @{ father_part_guid = $fg }) 'C1 footing rebar'
    "  C1 apply took $($sw.ElapsedMilliseconds) ms, $($c1.affected.Count) object(s)"
    Check ($c1.affected.Count -eq 12) "C1 created 4 sets + 8 modifiers (got $($c1.affected.Count))"
    foreach ($o in $c1.objects) { if ($o.geometry_check) { "  $($o.layer) $($o.type): min cover $($o.geometry_check.measured_min_cover_mm) bars $($o.bars.number_of_bars)$($o.set_bars_after.number_of_bars) shapes $($o.set_bars_after.shape_codes | ConvertTo-Json -Compress)" } }
    $sets = @($c1.objects | Where-Object { $_.type -eq 'RebarSet' })
    foreach ($s in $sets) {
        $det = (Tool 'tekla_get_rebar_details' @{ guid = $s.guid; include_bar_geometry = $true; bar_limit = 1 }).structuredContent
        $zs = @($det.bar_geometry[0].points_mm | ForEach-Object { $_[2] }); $zmin = ($zs | Measure-Object -Minimum).Minimum; $zmax = ($zs | Measure-Object -Maximum).Maximum
        "  $($s.layer): bar z $zmin .. $zmax, shape $($det.bar_geometry[0].shape_code)"
        if ($s.layer -like 'bottom*') { Check ([math]::Abs($zmax - 250) -lt 1) "$($s.layer) hook tip z = Zt - c = 250 (got $zmax)" } else { Check ([math]::Abs($zmin + 450) -lt 1) "$($s.layer) hook tip z = Zb + c = -450 (got $zmin)" }
    }
    # C2: local covers on the test footing, read back
    $c2 = Do-Apply 'tekla_set_rebar_set_covers' @{ part_guids = @($fg); coordinate_system = 'local'; top_mm = 61; bottom_mm = 71; start_mm = 43 } 'C2 covers'
    "  C2 read back: " + ($c2.objects[0].covers | ConvertTo-Json -Compress)
    if ($Keep) { "  KEPT: footing $fg" } else {
    $null = Do-Apply 'tekla_delete_objects' @{ guids = @($fg) } 'cleanup'
    $left = (Tool 'tekla_find_objects' @{ bbox = $box }).structuredContent.total
    Check ($left -eq 0) "cleanup: $left object(s) left in the test box"
    }
}
$in.Close(); $p.WaitForExit(10000) | Out-Null
if ($fail.Count) { "FAILED ($($fail.Count)):"; $fail | ForEach-Object { "  - $_" }; exit 1 } else { 'PHASE 19 TEST PASSED' + $(if ($Apply) { ' (with -Apply)' } else { ' (preview only)' }) }
