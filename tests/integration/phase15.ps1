# Phase 15 integration test (read-only on the model). Compares the tools with the spike S15 / S15b numbers for SSMC_Tekla.
# The Tekla selection is replaced during clash checks and restored. Export files made here are deleted at the end.
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\..\src\TeklaMcp\bin\Release\net48\TeklaMcp.exe'),
    [string]$ExpectModelPath = 'C:\TeklaStructuresModels\SSMC_Tekla'
)
$ErrorActionPreference = 'Stop'
$psi = New-Object Diagnostics.ProcessStartInfo (Resolve-Path $Exe).Path
$psi.UseShellExecute = $false; $psi.RedirectStandardInput = $true; $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
$psi.StandardOutputEncoding = New-Object Text.UTF8Encoding($false)
$p = [Diagnostics.Process]::Start($psi); $null = $p.StandardError.ReadToEndAsync()
$in = New-Object IO.StreamWriter($p.StandardInput.BaseStream, (New-Object Text.UTF8Encoding($false))); $in.NewLine = "`n"; $in.AutoFlush = $true
$script:id = 0; $fail = New-Object Collections.Generic.List[string]; $files = New-Object Collections.Generic.List[string]
function Rpc($method, $params) {
    $script:id++; $in.WriteLine((@{ jsonrpc = '2.0'; id = $script:id; method = $method; params = $params } | ConvertTo-Json -Depth 30 -Compress))
    while ($true) { $m = $p.StandardOutput.ReadLine() | ConvertFrom-Json; if ($m.id -eq $script:id) { return $m } }
}
function Tool($name, $arguments, [switch]$ExpectError) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $r = (Rpc 'tools/call' @{ name = $name; arguments = $arguments }).result
    Write-Host ("{0,-24} {1,6} ms  {2}" -f $name, $sw.ElapsedMilliseconds, ($r.content[0].text -split "`n")[0])
    if ([bool]$r.isError -ne [bool]$ExpectError) { $fail.Add("$name $($arguments | ConvertTo-Json -Compress -Depth 5): isError=$($r.isError) $($r.content[0].text)") }
    return $r.structuredContent
}
function Check($what, $actual, $expected, $tolerance = 0) {
    $ok = if ($tolerance -gt 0) { [Math]::Abs([double]$actual - [double]$expected) -le $tolerance } else { "$actual" -eq "$expected" }
    if ($ok) { "  ok   $what = $actual" } else { $fail.Add("$what = $actual, expected $expected"); "  FAIL $what = $actual, expected $expected" }
}

try {
    $null = Rpc 'initialize' @{ protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{ name = 'phase15-test'; version = '1' } }
    $in.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
    $st = Tool 'tekla_status' @{}
    if ($st.model.path -ne $ExpectModelPath) { "ABORT: open model is $($st.model.path)"; exit 3 }

    "--- validate: all checks"
    $v = Tool 'tekla_validate_model' @{ limit = 500 }
    Check 'checked parts' $v.checked_parts 765
    Check 'checked rebar' $v.checked_rebar 11049
    Check 'rebar without a mark' $v.counts.rebar_without_mark 0
    Check 'rebar mark conflicts' $v.counts.rebar_mark_conflicts 0
    Check 'part mark conflicts' $v.counts.part_mark_conflicts 0
    Check 'cast in place parts' $v.concrete_parts_by_cast_unit_type.cast_in_place 742
    Check 'precast parts' $v.concrete_parts_by_cast_unit_type.precast 23
    Check 'overlap check complete' $v.overlaps.complete True
    Check 'overlap check failures' $v.overlaps.failed_count 0
    Check 'overlapping pairs' $v.overlaps.pair_count 165
    Check 'same position pairs' $v.overlaps.same_position_count 0
    Check 'overlap volume mm3' $v.overlaps.sum_of_pair_overlaps_mm3 21088190000 10000
    $b19 = $v.overlaps.pairs | Where-Object { $_.object1.guid -eq 'a7797763-5013-43c2-8c1b-cfaf792ff13a' -or $_.object2.guid -eq 'a7797763-5013-43c2-8c1b-cfaf792ff13a' }
    Check 'B19 x SLAB pairs' @($b19).Count 1
    Check 'B19 x SLAB mm3 (2645 x 250 x 200)' @($b19)[0].overlap_volume_mm3 132250000 1000

    "--- validate: options"
    $n = Tool 'tekla_validate_model' @{ checks = @(); expected_cast_unit_type = 'cast_in_place'; limit = 500 }
    Check 'cast unit type differs' $n.counts.cast_unit_type_differs 23
    Check 'listed issues' @($n.items | Where-Object { $_.issues -contains 'cast_unit_type_differs' }).Count 23
    Check 'overlaps not run' ($null -eq $n.overlaps) True
    Check 'rebar not run' ($null -eq $n.checked_rebar) True
    $big = Tool 'tekla_validate_model' @{ checks = @('overlaps'); min_overlap_mm3 = 100000000; limit = 5 }
    Check 'page size of the pairs' @($big.overlaps.pairs).Count 5
    Check 'smallest listed overlap >= 0.1 m3' (@($big.overlaps.pairs | Where-Object { $_.overlap_volume_mm3 -lt 100000000 }).Count) 0

    "--- clash check"
    $c = Tool 'tekla_clash_check' @{ name = 'F1'; include_rebar = $true; include_bolts = $true; limit = 5 }
    Check 'F1 parts' $c.checked_by_type.part 23
    "  rebar sets $($c.checked_by_type.rebar_set), bars $($c.checked_by_type.rebar), clashes $($c.clash_count)"
    Check 'gaps listed' @($c.not_reported_by_tekla).Count 2
    $one = Tool 'tekla_clash_check' @{ guids = @('53bc5660-c7fb-4265-af7c-55e51cd2ddff'); include_rebar = $true }
    Check 'one footing: rebar sets' $one.checked_by_type.rebar_set 7
    Check 'one footing: clashes (spike)' $one.clash_count 8
    Check 'one footing: bars (28 in F1 + 12 of the same sets in the pedestal)' $one.checked_bars 40
    $plain = Tool 'tekla_clash_check' @{ guids = @('53bc5660-c7fb-4265-af7c-55e51cd2ddff') }
    Check 'one footing without rebar: objects' $plain.checked_objects 1
    # must be refused before Tekla starts: on 2026-11-29 this call made Tekla compute for minutes with the API blocked
    $null = Tool 'tekla_clash_check' @{ include_rebar = $true; limit = 1 } -ExpectError
    $null = Tool 'tekla_clash_check' @{ name = 'SLAB'; include_rebar = $true; limit = 1 } -ExpectError   # one part, 10106 bars in a few sets
    $null = Tool 'tekla_clash_check' @{ types = @('rebar_set'); limit = 1 } -ExpectError                 # rebar chosen without include_rebar
    Check 'selection after the refusals' (Tool 'tekla_get_selection' @{ limit = 1 }).total 0

    "--- quantity"
    $floors = @(@{ name = 'Foundation'; min_mm = -5000; max_mm = -500 }, @{ name = 'Ground'; min_mm = -500; max_mm = 100 })
    $q = Tool 'tekla_quantity_summary' @{ group_by = @('floor', 'name'); floors = $floors; rc_quantities = $true; formwork_faces = @('bottom', 'side') }
    Check 'concrete parts' $q.concrete_parts 765
    Check 'parts without formwork' $q.concrete_parts_without_formwork 0
    Check 'concrete volume mm3' $q.total.concrete_volume_mm3 1138121078313.3 100
    Check 'rebar weight kg' $q.total.rebar_weight_kg 189248.043 0.05
    Check 'overlap pairs' $q.concrete_overlaps.pair_count 165
    function Find-Row($f, $n) { $q.groups | Where-Object { $_.floor -eq $f -and $_.name -eq $n } }
    $slab = Find-Row 'Ground' 'SLAB'
    Check 'slab top mm2' $slab.formwork_top_mm2 4529385640.5 100000
    Check 'slab side mm2' $slab.formwork_side_mm2 56022000 1000
    Check 'slab bottom + side mm2' $slab.formwork_selected_mm2 4585407640.5 100000
    Check 'F2 on Foundation' (Find-Row 'Foundation' 'F2').object_count 59
    Check 'F2 side mm2' (Find-Row 'Foundation' 'F2').formwork_side_mm2 212400000 1000
    Check 'C1 on Ground' (Find-Row 'Ground' 'C1').object_count 59
    Check 'parts without a floor' @($q.groups | Where-Object { $_.floor -eq '(no floor)' }).Count 0
    $old = Tool 'tekla_quantity_summary' @{}
    Check 'default result has no RC fields' ($null -eq $old.total.concrete_volume_mm3) True
    $null = Tool 'tekla_quantity_summary' @{ formwork_faces = @('side') } -ExpectError
    $null = Tool 'tekla_quantity_summary' @{ group_by = @('floor') } -ExpectError

    "--- export"
    $stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
    $e = Tool 'tekla_export_data' @{ kind = 'rebar_schedule'; format = 'json'; file_name = "p15_schedule_$stamp" }
    $files.Add($e.path)
    $doc = Get-Content $e.path -Raw -Encoding UTF8 | ConvertFrom-Json
    Check 'schedule source bars' $e.source_object_count 11049
    Check 'schedule rows = row_count' @($doc.rows).Count $e.row_count
    Check 'schedule weight kg' (($doc.rows | Measure-Object total_weight_kg -Sum).Sum) 189248.043 0.5
    Check 'schedule rebar marks' @($doc.rows.rebar_mark | Sort-Object -Unique).Count 64
    $s11 = $doc.rows | Where-Object { $_.shape -eq '11' -and $_.dim_a_mm -eq 200 -and $_.dim_b_mm -eq 1375 } | Select-Object -First 1
    Check 'shape 11 row with dims 200/1375 found' ($null -ne $s11) True
    Check 'shape 99 rows without dims or note' @($doc.rows | Where-Object { $_.shape -eq '99' -and ($_.dim_a_mm -or $_.note -notlike '*no bending dimensions*') }).Count 0
    "  rows $($e.row_count); columns: $($e.columns -join ', ')"
    $x = Tool 'tekla_export_data' @{ kind = 'rebar_schedule'; format = 'xlsx'; file_name = "p15_schedule_$stamp"; profile = '16' }
    $files.Add($x.path)
    Check 'size 16 bars' $x.source_object_count 5095
    $d = Tool 'tekla_export_data' @{ kind = 'drawing_list'; format = 'csv'; file_name = "p15_drawings_$stamp" }
    $files.Add($d.path)
    $csv = @(Import-Csv $d.path)
    $list = Tool 'tekla_list_drawings' @{ limit = 500 }
    Check 'drawing rows' $csv.Count $list.total
    Check 'sheet size filled' @($csv | Where-Object { -not $_.sheet_width_mm -or -not $_.sheet_height_mm }).Count 0
    $null = Tool 'tekla_export_data' @{ kind = 'drawing_list'; format = 'csv'; file_name = "p15_x_$stamp"; name = 'A*' } -ExpectError
}
finally {
    foreach ($f in $files) { if ($f -and (Test-Path $f)) { Remove-Item $f -Confirm:$false } }
    $in.Close(); if (-not $p.WaitForExit(5000)) { $p.Kill() }
}
if ($fail.Count -eq 0) { 'PHASE 15 READ-ONLY TEST PASSED'; exit 0 }
'PHASE 15 TEST FAILED'; $fail | ForEach-Object { "  - $_" }; exit 1
