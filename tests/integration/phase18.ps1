# Phase 18 integration test: rebar geometry check (A1), actual diameter + shape codes (A2), target spacing prediction (B1),
# end_cover (B2), stirrup bend warning (B3), custom hook / end detail checks (B4), short batch preview (B5).
# Without -Apply only reads, previews and refusals run (nothing changes); they use part PartGuid (F1).
# -Apply WRITES into the open model copy: test beam MCP_P18_BEAM (1000 x 1500 x 800, like spike S18) at x 100000..101000,
# rebar sets and end detail modifiers on it, then deletes the beam with everything on it. Never run it on SSMC_Tekla.
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\..\src\TeklaMcp\bin\Release\net48\TeklaMcp.exe'),
    [string]$ExpectModelPath = 'C:\TeklaStructuresModels\Rebar-from-MCP',
    [string]$PartGuid = '99f6f585-daf5-4e4c-a080-70142830bc8e',   # F2 footing (any concrete part works: previews only)
    [switch]$Apply,
    [switch]$Keep   # with -Apply: leave the test beam and its rebar in the model (to look at it); the next -Apply run deletes it first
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
function Box($x0, $x1, $y0, $y1, $z) { @(@($x0, $y0, $z), @($x1, $y0, $z), @($x1, $y1, $z), @($x0, $y1, $z)) }
function Zone($s, $type) { ,@(@{ spacing_mm = $s; spacing_type = $type; length = 100; length_type = 'relative' }) }

$null = Rpc 'initialize' @{ protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{ name = 'phase18'; version = '1' } }
$st = Tool 'tekla_status' @{}
if ($st.structuredContent.model.path -ne $ExpectModelPath) { "ABORT: open model is $($st.structuredContent.model.path), expected $ExpectModelPath"; $in.Close(); exit 3 }

# ---- A2: catalog actual diameter ----
$cat = Tool 'tekla_list_catalog' @{ kind = 'rebar'; limit = 1000 }
$sd = @{}; foreach ($r in ($cat.structuredContent.items | Where-Object grade -eq 'SD40')) { $sd[$r.size] = $r.actual_diameter_mm }
Check ($sd['12'] -eq 14 -and $sd['20'] -eq 22 -and $sd['25'] -eq 29) "catalog actual diameter SD40 12/20/25 = 14/22/29 (got $($sd['12'])/$($sd['20'])/$($sd['25']))"

# ---- previews on F1 (nothing changes) ----
$f1 = (Tool 'tekla_get_objects' @{ guids = @($PartGuid) }).structuredContent.items[0]
"  part: $($f1.name) $($f1.profile) start $($f1.start_mm -join ',') end $($f1.end_mm -join ',')"
$g1 = @{ curve_mm = @(@(0, 0, 0), @(0, 1014.4, 0)); start_offset_mm = 61; end_offset_mm = 61; zones = (Zone 175 'target') }
$pv = Preview 'tekla_create_rebar' @{ father_part_guid = $PartGuid; grade = 'SD40'; size = '20'; leg_faces = @(@{ contour_mm = (Box 0 1000 0 1014.4 0); cover_mm = 50 }); guidelines = @($g1) }
$pr = $pv.structuredContent.spacing_prediction[0]
Check ($pr.bars -eq 6 -and [math]::Abs($pr.spacing_mm - 178.5) -lt 0.1) "B1 prediction 892.4 mm @175 target -> 6 bars @178.5 (got $($pr.bars) @$($pr.spacing_mm))"
Check ((@($pv.structuredContent.warnings) -match 'target spacing').Count -eq 1) "B1 warning when the real spacing is larger"
Check ($pv.structuredContent.actual_diameter_mm -eq 22) "A2 preview actual_diameter_mm 22"
Check ($pv.structuredContent.bend_radius_mm -eq 40 -and $pv.structuredContent.bend_radius_usage -eq 'tie/stirrup') "default bend radius = tie/stirrup row (got $($pv.structuredContent.bend_radius_mm) $($pv.structuredContent.bend_radius_usage))"
# B3: 4-face stirrup in a 200 x 800 section, cover 50, DB20 (R 240): W = 200 - 100 - 22 = 78 < 2R + d = 502
$y0 = -100; $y1 = 100
$faces = @(
    @{ contour_mm = @(@(0, $y0, -800), @(1000, $y0, -800), @(1000, $y1, -800), @(0, $y1, -800)); cover_mm = 50 },
    @{ contour_mm = @(@(0, $y1, -800), @(1000, $y1, -800), @(1000, $y1, 0), @(0, $y1, 0)); cover_mm = 50 },
    @{ contour_mm = @(@(0, $y0, 0), @(1000, $y0, 0), @(1000, $y1, 0), @(0, $y1, 0)); cover_mm = 50 },
    @{ contour_mm = @(@(0, $y0, -800), @(1000, $y0, -800), @(1000, $y0, 0), @(0, $y0, 0)); cover_mm = 50 })
$pv = Preview 'tekla_create_rebar' @{ father_part_guid = $PartGuid; grade = 'SD40'; size = '20'; leg_faces = $faces; guidelines = @(@{ curve_mm = @(@(0, $y0, -800), @(1000, $y0, -800)); start_offset_mm = 50; end_offset_mm = 50; zones = (Zone 200 'exact') }) }
Check ((@($pv.structuredContent.warnings) -match 'leg face 0: straight width').Count -eq 1) "B3 warning W < 2R + d for the bottom leg"
$r = Preview 'tekla_create_rebar' @{ father_part_guid = $PartGuid; grade = 'SD40'; size = '20'; leg_faces = $faces; guidelines = @($g1); end_cover = @{ start_mm = 50; end_mm = 50 } }
Check ($r.isError -and $r.structuredContent.error.message -like '*exactly 1 leg face*') "B2 end_cover refused with 4 leg faces"
# B5: short and full batch preview (step 2 and 3 are deferred)
$steps = @(
    @{ tool = 'tekla_create_beam'; args = @{ start_mm = @(100000, 0, 0); end_mm = @(101000, 0, 0); profile = '800*1500'; material = 'C40'; name = 'MCP_P18_BATCH' } },
    @{ tool = 'tekla_create_rebar'; args = @{ father_part_guid = '{{step1.guid}}'; grade = 'SD40'; size = '20'; leg_faces = @(@{ contour_mm = (Box 100000 101000 (-750) 750 (-800)); cover_mm = 50 }); guidelines = @(@{ curve_mm = @(@(100000, -750, -800), @(100000, 750, -800)); start_offset_mm = 61; end_offset_mm = 61; zones = (Zone 175 'target') }) } },
    @{ tool = 'tekla_delete_objects'; args = @{ guids = @('{{step1.guid}}') } })
$short = Preview 'tekla_batch_execute' @{ steps = $steps }
$full = Preview 'tekla_batch_execute' @{ steps = $steps; detail = $true }
$lenS = ($short.structuredContent | ConvertTo-Json -Depth 40 -Compress).Length; $lenF = ($full.structuredContent | ConvertTo-Json -Depth 40 -Compress).Length
"  batch preview size: short $lenS, detail $lenF characters"
Check ((@($short.structuredContent.objects | Where-Object action -eq 'delete')).Count -eq 1 -and $short.structuredContent.objects[0].count -ge 1) "B5 short preview counts creates and lists the delete"
Check ($null -ne $full.structuredContent.steps[0].preview -and $null -eq $short.structuredContent.steps[0].preview) "B5 detail:true has the step previews, the default has not"

if ($Apply) {
    # objects left by an earlier run are deleted first (only parts named MCP_P18_BEAM in the test box), with preview + apply like every write
    $box = @{ min = @(99900, -900, -900); max = @(101100, 900, 100) }
    $old = @((Tool 'tekla_find_objects' @{ bbox = $box; name = 'MCP_P18_BEAM' }).structuredContent.items | ForEach-Object { $_.guid })
    if ($old.Count) { Write-Host "  deleting $($old.Count) beam(s) left by an earlier run"; $null = Do-Apply 'tekla_delete_objects' @{ guids = $old } 'old test beams' }
    $other = (Tool 'tekla_find_objects' @{ bbox = $box }).structuredContent.total
    if ($other) { $fail.Add("$other other object(s) in the test box: stopped"); $in.Close(); $fail; exit 1 }
    $beam = Do-Apply 'tekla_create_beam' @{ start_mm = @(100000, 0, 0); end_mm = @(101000, 0, 0); profile = '800*1500'; material = 'C40'; name = 'MCP_P18_BEAM'; class = '3' } 'beam'
    $bg = $beam.affected[0]; "  beam $bg"
    $bottom = Box 100000 101000 (-750) 750 (-800)
    $gl = @{ curve_mm = @(@(100000, -750, -800), @(100000, 750, -800)); start_offset_mm = 61; end_offset_mm = 61; zones = (Zone 175 'target') }
    $base = @{ father_part_guid = $bg; grade = 'SD40'; size = '20'; guidelines = @($gl) }
    # A: no end_cover -> Tekla's 25 mm tips, below the 50 mm cover -> ok:false (A1)
    $a = Do-Apply 'tekla_create_rebar' ($base + @{ name = 'P18_A'; leg_faces = @(@{ contour_mm = $bottom; cover_mm = 50 }) }) 'set A (no end_cover)' $false
    $gc = $a.objects[0].geometry_check
    "  A: min cover $($gc.measured_min_cover_mm) at $($gc.at_mm -join ',') normal $($gc.face_normal -join ',')"
    Check ([math]::Abs($gc.measured_min_cover_mm - 25) -lt 1) "A1 set without end_cover: tip cover 25 reported"
    Check ($a.objects[0].bars.number_of_bars -eq 9) "B1 1378 mm @175 target -> 9 bars (got $($a.objects[0].bars.number_of_bars))"
    # B: end_cover 50 at both straight ends -> ok
    $b = Do-Apply 'tekla_create_rebar' ($base + @{ name = 'P18_B'; leg_faces = @(@{ contour_mm = $bottom; cover_mm = 50 }); end_cover = @{ start_mm = 50; end_mm = 50 } }) 'set B (end_cover 50)'
    Check ([math]::Abs($b.objects[0].geometry_check.measured_min_cover_mm - 50) -lt 1) "B2 end_cover 50: min cover $($b.objects[0].geometry_check.measured_min_cover_mm)"
    # B4: end detail curve beyond the bar ends (tips at x 100050) -> changes no bar -> ok:false
    $sb = $b.affected[0]
    $null = Do-Apply 'tekla_create_rebar_end_detail' @{ rebar_set_guid = $sb; curve_mm = @(@(100020, -800, -739), @(100020, 800, -739)); hook = @{ shape = 'hook_90_degrees' } } 'end detail outside the bars' $false
    # C: hook legs at both ends, custom hook R = catalog 240 -> shape 21, leg cover 50
    $c = Do-Apply 'tekla_create_rebar' ($base + @{ name = 'P18_C'; leg_faces = @(@{ contour_mm = $bottom; cover_mm = 50 }); end_cover = @{ start_mm = 50; end_mm = 50; start_type = 'hook_leg'; end_type = 'hook_leg' } }) 'set C (hook_leg)'
    $sc = $c.affected[0]
    foreach ($x in 100061, 100939) {
        $m = Do-Apply 'tekla_create_rebar_end_detail' @{ rebar_set_guid = $sc; curve_mm = @(@($x, -800, -739), @($x, 800, -739)); hook = @{ shape = 'custom_hook'; angle_deg = 90; radius_mm = 40; length_mm = 300 } } "custom hook at x $x"
    }
    $codes = ($m.objects[0].set_bars_after.shape_codes | ConvertTo-Json -Compress)
    Check ($m.objects[0].set_bars_after.shape_codes.'21' -eq 9) "B4 custom hook R 40 (= set radius, tie/stirrup row) on both ends -> shape 21 x 9 (got $codes)"
    Check ([math]::Abs($m.objects[0].geometry_check.measured_min_cover_mm - 50) -lt 1) "A1 hooked bars: min cover $($m.objects[0].geometry_check.measured_min_cover_mm)"
    $det = (Tool 'tekla_get_rebar_details' @{ guid = $sc; include_bar_geometry = $true; bar_limit = 2 }).structuredContent
    Check ($det.actual_diameter_mm -eq 22 -and $det.bar_geometry[0].shape_code -eq '21') "A2 details: actual 22, bar shape 21"
    "  hooked bar points (set C): " + (($det.bar_geometry[0].points_mm | ForEach-Object { '(' + ($_ -join ',') + ')' }) -join ' ')
    if ($Keep) { "  KEPT: beam $bg, sets A $($a.affected[0]) B $sb C $sc" } else {
    # cleanup: the beam with its sets and modifiers
    $del = Preview 'tekla_delete_objects' @{ guids = @($bg) }
    "  delete preview: $($del.structuredContent.objects.Count) object(s), attached $($del.structuredContent.attached_objects_may_be_deleted.Count)"
    $null = Do-Apply 'tekla_delete_objects' @{ guids = @($bg) } 'cleanup'
    $left = (Tool 'tekla_find_objects' @{ bbox = @{ min = @(99900, -900, -900); max = @(101100, 900, 100) } }).structuredContent.total
    Check ($left -eq 0) "cleanup: $left object(s) left in the test box"
    }
}
$in.Close(); $p.WaitForExit(10000) | Out-Null
if ($fail.Count) { "FAILED ($($fail.Count)):"; $fail | ForEach-Object { "  - $_" }; exit 1 } else { 'PHASE 18 TEST PASSED' + $(if ($Apply) { ' (with -Apply)' } else { ' (preview only)' }) }
