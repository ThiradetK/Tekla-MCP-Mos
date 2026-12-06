# Report "รายงานถึงผู้พัฒนา Tekla MCP ข้อที่ควรแก้ (0.4.5)", items 1-5, against the acceptance criteria of the report:
#  1 leg face offset_type from_concrete_cover: cover follows the part covers (25 without them, then 30, then 40), bar count unchanged
#  2 open 4-face stirrup + 135° hooks (end details): every leg at the requested cover ±1 before and after the hooks (AdditonalOffset not over-corrected); main bars at cover + stirrup d and centred in the bends: 0 clashes
#  3 tekla_get_rebar_details with guids (items + not_found)
#  4 tekla_find_objects father_part_guids, father_guid and bounding_box_mm on rebar set rows
#  5 tekla_clash_check summary.by_pair / same_father, summary_only, auto_split (one round here: the model copy has far fewer than 1000 bars; the packing is unit-tested)
# WRITES into the open model copy: two test beams at x 104..110 m (MCP_R045_*, deleted again with their rebar). Never run it on SSMC_Tekla.
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\..\src\TeklaMcp\bin\Release\net48\TeklaMcp.exe'),
    [string]$ExpectModelPath = 'C:\TeklaStructuresModels\Rebar-from-MCP',
    [string]$StirrupGrade = 'SR24', [string]$StirrupSize = '6',
    [string]$MainGrade = 'SD40', [string]$MainSize = '16',
    [switch]$Keep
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
function J($o) { $s = $o | ConvertTo-Json -Depth 8 -Compress; if ($s.Length -gt 1200) { $s.Substring(0, 1200) + '...' } else { $s } }
function Near($a, $b, $tol = 1) { $null -ne $a -and [math]::Abs([double]$a - [double]$b) -le $tol }

$null = Rpc 'initialize' @{ protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{ name = 'report045'; version = '1' } }
$in.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
$st = Tool 'tekla_status' @{}
"  server $($st.structuredContent.server.version) at $Exe"
if ($st.structuredContent.model.path -ne $ExpectModelPath) { "ABORT: open model is $($st.structuredContent.model.path), expected $ExpectModelPath"; $in.Close(); exit 3 }
$box = @{ min = @(103500, -1500, -1500); max = @(110500, 1500, 1500) }
if ((Tool 'tekla_find_objects' @{ bbox = $box; types = @('part', 'rebar_set', 'rebar') }).structuredContent.total) { 'ABORT: objects in the test box'; $in.Close(); exit 3 }

# 200 x 500 beams (profile 500*200: z -500..0, y -100..100 below the reference line, as in report-fixes2)
$y0 = -100; $y1 = 100; $z0 = -500; $z1 = 0
function Faces($x0, $x1) {
    @{ bottom = @(@($x0, $y0, $z0), @($x1, $y0, $z0), @($x1, $y1, $z0), @($x0, $y1, $z0)); top = @(@($x0, $y0, $z1), @($x1, $y0, $z1), @($x1, $y1, $z1), @($x0, $y1, $z1))
       sideP = @(@($x0, $y1, $z0), @($x1, $y1, $z0), @($x1, $y1, $z1), @($x0, $y1, $z1)); sideN = @(@($x0, $y0, $z0), @($x1, $y0, $z0), @($x1, $y0, $z1), @($x0, $y0, $z1)) }
}
function Stirrup($beam, $x0, $x1, $faceArgs, $name) {
    $f = Faces $x0 $x1; $i = 0
    $legs = foreach ($k in 'bottom', 'sideP', 'top', 'sideN') { $l = @{ contour_mm = $f[$k] } + $faceArgs[$i]; $i++; $l }
    Do-Apply 'tekla_create_rebar' @{ father_part_guid = $beam; grade = $StirrupGrade; size = $StirrupSize; name = $name; close_shape = $false; leg_faces = @($legs)
                                     guidelines = @(@{ curve_mm = @(@($x0, 0, $z0), @($x1, 0, $z0)); start_offset_mm = 50; end_offset_mm = 50; zones = @(@{ spacing_mm = 150; spacing_type = 'target'; length = 100; length_type = 'relative' }) }) } $name
}
# 135° hooks on both free ends: the bottom leg starts at the y0 side, the last leg (sideN) ends at the z0 side; each curve runs along the beam 30 mm inside the leg end
function Hooks($set, $x0, $x1, $c, $d, $r) {
    $hook = @{ shape = 'custom_hook'; angle_deg = 135; radius_mm = $r; length_mm = 75 }
    $a = Do-Apply 'tekla_create_rebar_end_detail' @{ rebar_set_guid = $set; hook = $hook; curve_mm = @(@($x0, ($y0 + $c + $d / 2 + 30), ($z0 + $c + $d / 2)), @($x1, ($y0 + $c + $d / 2 + 30), ($z0 + $c + $d / 2))) } 'hook at the bottom leg end'
    $b = Do-Apply 'tekla_create_rebar_end_detail' @{ rebar_set_guid = $set; hook = $hook; curve_mm = @(@($x0, ($y0 + $c + $d / 2), ($z0 + $c + $d / 2 + 30)), @($x1, ($y0 + $c + $d / 2), ($z0 + $c + $d / 2 + 30))) } 'hook at the last leg end'
    return @($a, $b)
}
function LegCovers($set) { @((Tool 'tekla_get_rebar_details' @{ guid = $set }).structuredContent.leg_faces | ForEach-Object { $_.measured_cover_mm }) }

try {
    # ---------- item 2: stirrup with leg faces from the bar edge, cover 30, then hooks ----------
    $xa0 = 104000; $xa1 = 106000
    $beamA = (Do-Apply 'tekla_create_beam' @{ start_mm = @($xa0, 0, 0); end_mm = @($xa1, 0, 0); profile = '500*200'; material = 'C40'; name = 'MCP_R045_A' } 'beam A').affected[0]
    $sa = Stirrup $beamA $xa0 $xa1 @(@{ cover_mm = 30 }, @{ cover_mm = 30 }, @{ cover_mm = 30 }, @{ cover_mm = 30 }) 'R045_STIRRUP_A'
    $setA = @($sa.objects)[0].guid
    $d = [double]@($sa.objects)[0].actual_diameter_mm; $r = [double]@($sa.objects)[0].bend_radius_mm
    "  stirrup A d $d R $r, cover_check $(J (@($sa.objects)[0].cover_check))"
    # main bars on the bottom at cover 30 + stirrup d (report: 30 + 8 = 38), bar ends 40 from the beam ends (Tekla's own end cover is 25)
    $fa = Faces $xa0 $xa1; $mc = 30 + $d
    $main = Do-Apply 'tekla_create_rebar' @{ father_part_guid = $beamA; grade = $MainGrade; size = $MainSize; name = 'R045_MAIN_A'; usage = 'main'; leg_faces = @(@{ contour_mm = $fa.bottom; cover_mm = $mc }); end_cover = @{ start_mm = 40; end_mm = 40 }
                                            guidelines = @(@{ curve_mm = @(@(($xa0 + 1000), $y0, $z0), @(($xa0 + 1000), $y1, $z0)); start_offset_mm = (30 + $d + 15); end_offset_mm = (30 + $d + 15); zones = @(@{ spacing_mm = 50; spacing_type = 'target'; length = 100; length_type = 'relative' }) }) } 'main bars A'
    $mainA = @($main.objects)[0].guid
    $cl0 = (Tool 'tekla_clash_check' @{ guids = @($beamA); include_rebar = $true }).structuredContent
    # report 0.4.5: main bars at cover 30 + stirrup d. Before the fix the open-end legs sat at 34 (over-corrected) and these bars clashed with them
    Check ($cl0.clash_count -eq 0) "item 2: main bars at cover 30 + d with the stirrup (no hooks): 0 clashes (got $($cl0.clash_count) $(J $cl0.summary.by_pair))"
    # corner bars centred in the bend: centre = bend centre, R - rb clear of both legs and the bend (needs R > rb; a bar touching the bend is a clash)
    $rb = [double]@($main.objects)[0].actual_diameter_mm / 2
    Check ($r -gt $rb) "item 2: stirrup bend R $r > main bar radius $rb (corner bar fits in the bend)"
    $c2 = 30 + $d + $r   # centre distance from the beam face
    $null = Do-Apply 'tekla_delete_objects' @{ guids = @($mainA) } 'delete main bars A'
    $main1 = Do-Apply 'tekla_create_rebar' @{ father_part_guid = $beamA; grade = $MainGrade; size = $MainSize; name = 'R045_MAIN_A1'; usage = 'main'; leg_faces = @(@{ contour_mm = $fa.bottom; cover_mm = [math]::Round($c2 - $rb, 2) }); end_cover = @{ start_mm = 40; end_mm = 40 }
                                             guidelines = @(@{ curve_mm = @(@(($xa0 + 1000), $y0, $z0), @(($xa0 + 1000), $y1, $z0)); start_offset_mm = [math]::Round($c2, 2); end_offset_mm = [math]::Round($c2, 2); zones = @(@{ spacing_mm = 50; spacing_type = 'target'; length = 100; length_type = 'relative' }) }) } 'main bars A in the bends'
    $mainA = @($main1.objects)[0].guid
    $cl1 = (Tool 'tekla_clash_check' @{ guids = @($beamA); include_rebar = $true }).structuredContent
    "  clash A with corner bars in the bends, no hooks (cover $([math]::Round($c2 - $rb, 2)), side offset $([math]::Round($c2, 2))): $($cl1.clash_count)"
    $before = LegCovers $setA
    "  leg covers before the hooks: $($before -join ', ')"
    $addA = @((Tool 'tekla_get_rebar_details' @{ guid = $setA }).structuredContent.leg_faces | ForEach-Object { $_.additional_offset_mm })
    Check (@($addA | Where-Object { [math]::Abs($_ - 30) -gt 0.2 }).Count -eq 0) "item 2: AdditonalOffset 30 on every leg face (no over-correction of the open ends; got $($addA -join ', '))"
    $h = Hooks $setA $xa0 $xa1 30 $d $r
    foreach ($x in $h | Where-Object { $_ }) { "  leg_cover_check: $(J @($x.objects)[0].leg_cover_check)" }
    $after = LegCovers $setA
    "  leg covers after the hooks: $($after -join ', ')"
    Check (@($before | Where-Object { -not (Near $_ 30) }).Count -eq 0 -and $before.Count -eq 4) "item 2: all 4 legs at 30 ±1 before the hooks (got $($before -join ', '))"
    Check (@($after | Where-Object { -not (Near $_ 30) }).Count -eq 0 -and $after.Count -eq 4) "item 2: all 4 legs of the hooked stirrup at 30 ±1 (got $($after -join ', '))"
    $moved = @($h | Where-Object { $_ } | ForEach-Object { @($_.objects)[0].leg_cover_check } | Where-Object { [math]::Abs([double]$_.cover_after_modifier_mm - [double]$_.cover_before_mm) -gt 0.2 })
    Check ($moved.Count -eq 0) "item 2: the end details move no leg (got $($moved.Count))"
    "  legs moved by the end details before the correction: $(J ($moved | ForEach-Object { @{ face = $_.leg_face; before = $_.cover_before_mm; after = $_.cover_after_modifier_mm } }))"
    $cl = (Tool 'tekla_clash_check' @{ guids = @($beamA); include_rebar = $true }).structuredContent
    "  clash A with corner bars in the bends, after the hooks: $($cl.clash_count)"
    Check ($cl1.clash_count -eq 0) "item 2: main bars set into the stirrup bends (no hooks): 0 clashes (got $($cl1.clash_count))"
    Check ($cl.clash_count -eq 0) "item 2: main bars set into the bends of the hooked stirrup: 0 clashes (got $($cl.clash_count))"


    # ---------- item 1: stirrup with leg faces from the concrete cover ----------
    $xb0 = 107000; $xb1 = 109000
    $beamB = (Do-Apply 'tekla_create_beam' @{ start_mm = @($xb0, 0, 0); end_mm = @($xb1, 0, 0); profile = '500*200'; material = 'C40'; name = 'MCP_R045_B' } 'beam B').affected[0]
    $cc = @{ offset_type = 'from_concrete_cover' }
    $pv = Preview 'tekla_create_rebar' @{ father_part_guid = $beamB; grade = $StirrupGrade; size = $StirrupSize; close_shape = $false
        leg_faces = @(foreach ($k in 'bottom', 'sideP', 'top', 'sideN') { @{ contour_mm = (Faces $xb0 $xb1)[$k]; offset_type = 'from_concrete_cover' } })
        guidelines = @(@{ curve_mm = @(@($xb0, 0, $z0), @($xb1, 0, $z0)); start_offset_mm = 50; end_offset_mm = 50; zones = @(@{ spacing_mm = 150; spacing_type = 'target'; length = 100; length_type = 'relative' }) }) }
    $exp = @($pv.structuredContent.leg_faces | ForEach-Object { $_.expected_cover_mm })
    "  preview expected covers without part covers: $($exp -join ', ') ($(@($pv.structuredContent.leg_faces)[0].expected_from))"
    Check ($exp.Count -eq 4 -and @($exp | Where-Object { $_ -ne 25 }).Count -eq 0) "item 1: preview predicts 25 (Tekla's own) on every face without part covers"
    $null = Do-Apply 'tekla_set_rebar_set_covers' @{ part_guids = @($beamB); coordinate_system = 'global'; top_mm = 30; bottom_mm = 30; sides_mm = 30 } 'covers 30'
    $sb = Stirrup $beamB $xb0 $xb1 @($cc, $cc, $cc, $cc) 'R045_STIRRUP_B'
    $setB = @($sb.objects)[0].guid
    "  stirrup B cover_check $(J (@($sb.objects)[0].cover_check))"
    $c30 = LegCovers $setB
    Check (@($c30 | Where-Object { -not (Near $_ 30) }).Count -eq 0 -and $c30.Count -eq 4) "item 1: from_concrete_cover legs at the part covers 30 before the hooks (read-back checked by Do-Apply) (got $($c30 -join ', '))"
    $hb = Hooks $setB $xb0 $xb1 30 $d $r
    foreach ($x in $hb | Where-Object { $_ }) { "  B leg_cover_check: $(J @($x.objects)[0].leg_cover_check)" }
    $c30h = LegCovers $setB
    Check (@($c30h | Where-Object { -not (Near $_ 30) }).Count -eq 0) "item 1+2: from_concrete_cover legs at 30 ±1 after the hooks (got $($c30h -join ', '))"
    $n30 = (Tool 'tekla_get_rebar_details' @{ guid = $setB }).structuredContent.bars.number_of_bars
    $null = Do-Apply 'tekla_set_rebar_set_covers' @{ part_guids = @($beamB); coordinate_system = 'global'; top_mm = 40; bottom_mm = 40; sides_mm = 40 } 'covers 40'
    $c40 = LegCovers $setB
    $n40 = (Tool 'tekla_get_rebar_details' @{ guid = $setB }).structuredContent.bars.number_of_bars
    Check (@($c40 | Where-Object { -not (Near $_ 40) }).Count -eq 0) "item 1: covers 30 -> 40 moves every leg to 40 ±1 (got $($c40 -join ', '))"
    Check ($n30 -eq $n40 -and $n30 -gt 0) "item 1: bar count unchanged ($n30 -> $n40)"
    $ad = Preview 'tekla_create_rebar' @{ father_part_guid = $beamB; grade = $StirrupGrade; size = $StirrupSize; leg_faces = @(@{ contour_mm = (Faces $xb0 $xb1).bottom; offset_type = 'from_concrete_cover'; additional_offset_mm = 5 })
        guidelines = @(@{ curve_mm = @(@($xb0, 0, $z0), @($xb1, 0, $z0)); start_offset_mm = 50; end_offset_mm = 50; zones = @(@{ spacing_mm = 150; spacing_type = 'target'; length = 100; length_type = 'relative' }) }) }
    Check ((@($ad.structuredContent.leg_faces)[0].expected_cover_mm) -eq 45) "item 1: preview with covers 40 + additional 5 predicts 45 (got $(@($ad.structuredContent.leg_faces)[0].expected_cover_mm))"
    $bad = Preview 'tekla_create_rebar' @{ father_part_guid = $beamB; grade = $StirrupGrade; size = $StirrupSize; leg_faces = @(@{ contour_mm = (Faces $xb0 $xb1).bottom; additional_offset_mm = 5 }); guidelines = @(@{ curve_mm = @(@($xb0, 0, $z0), @($xb1, 0, $z0)); start_offset_mm = 50; end_offset_mm = 50; zones = @(@{ spacing_mm = 150; spacing_type = 'target'; length = 100; length_type = 'relative' }) }) }
    Check ($bad.isError) "item 1: from_legface_bar_edge without cover_mm is refused ($($bad.content[0].text))"

    # ---------- item 3: several guids ----------
    $bogus = '11111111-2222-3333-4444-555555555555'
    $dt = (Tool 'tekla_get_rebar_details' @{ guids = @($setA, $setB, $mainA, $beamA, $bogus) }).structuredContent
    "  details: $(@($dt.items).Count) items, not_found $(J $dt.not_found), error rows $(@($dt.items | Where-Object { $_.error }).Count)"
    Check (@($dt.items).Count -eq 4 -and @($dt.not_found).Count -eq 1 -and @($dt.items | Where-Object { $_.error }).Count -eq 1) "item 3: 5 guids -> 3 sets + 1 error row (beam) + 1 not_found"

    # ---------- item 4: rebar sets of one part ----------
    $fo = (Tool 'tekla_find_objects' @{ father_part_guids = @($beamA) }).structuredContent
    "  find by father A: $(J ($fo.items | ForEach-Object { @{ guid = $_.guid; type = $_.type; father = $_.father_guid; box = $_.bounding_box_mm } }))"
    Check ($fo.total -eq 2 -and @($fo.items | Where-Object { $_.father_guid -ne $beamA -or -not $_.bounding_box_mm }).Count -eq 0) "item 4: father_part_guids [A] -> only A's 2 sets, each with father_guid A and bounding_box_mm"
    $fr = (Tool 'tekla_find_objects' @{ father_part_guids = @($beamA); types = @('rebar') }).structuredContent
    Check ($fr.total -gt 0 -and @($fr.items | Where-Object { $_.father_guid -ne $beamA }).Count -eq 0) "item 4: types rebar -> bars of A only ($($fr.total))"
    $both = (Tool 'tekla_find_objects' @{ father_part_guids = @($beamA); bbox = $box }); Check ($both.isError) "item 4: father_part_guids with bbox is refused"
    Check ((Tool 'tekla_get_rebar_details' @{ guid = $setA }).structuredContent.father_part_guid -eq $beamA) "item 4: details father_part_guid = A"

    # ---------- item 5: summary ----------
    $s5 = (Tool 'tekla_clash_check' @{ guids = @($beamA, $beamB); include_rebar = $true; summary_only = $true }).structuredContent
    "  summary_only: count $($s5.clash_count) summary $(J $s5.summary)"
    Check ($null -eq $s5.items -and $null -ne $s5.summary) "item 5: summary_only returns the summary without items"
    $a5 = (Tool 'tekla_clash_check' @{ guids = @($beamA, $beamB); include_rebar = $true; auto_split = $true }).structuredContent
    "  auto_split: $(J $a5.auto_split)"
    Check ($a5.auto_split.rounds -eq 1 -and $a5.auto_split.rounds_run -eq 1 -and $a5.finished) "item 5: auto_split with few bars runs one round"
    $x5 = Tool 'tekla_clash_check' @{ guids = @($beamA); auto_split = $true; with_neighbour_parts = $true }; Check ($x5.isError) "item 5: auto_split with with_neighbour_parts is refused"
    # a known clash: main bars of A moved into the stirrups would need a modify; instead a crossing test bar set through B's stirrups
    $cross = Do-Apply 'tekla_create_rebar' @{ father_part_guid = $beamB; grade = $MainGrade; size = $MainSize; name = 'R045_CROSS'; usage = 'main'; leg_faces = @(@{ contour_mm = (Faces $xb0 $xb1).bottom; cover_mm = 30 })
                                             guidelines = @(@{ curve_mm = @(@(($xb0 + 1000), $y0, $z0), @(($xb0 + 1000), $y1, $z0)); start_offset_mm = 60; end_offset_mm = 60; zones = @(@{ spacing_mm = 80; spacing_type = 'exact'; length = 100; length_type = 'relative' }) }) } 'bars through the stirrups'
    $c5 = (Tool 'tekla_clash_check' @{ guids = @($beamB); include_rebar = $true }).structuredContent
    "  clash B: $($c5.clash_count) summary $(J $c5.summary)"
    Check ($c5.clash_count -gt 0 -and $c5.summary.same_father -eq $c5.clash_count -and @($c5.summary.by_pair)[0].count -eq $c5.clash_count) "item 5: bars at cover 30 clash with the stirrups: every clash same_father, one by_pair group"
}
catch { $fail.Add("stopped: $_ $($_.ScriptStackTrace)") }
finally {
    if (-not $Keep) {
        $left = @((Tool 'tekla_find_objects' @{ bbox = $box; types = @('part') }).structuredContent.items | ForEach-Object guid)
        if ($left.Count) { $null = Do-Apply 'tekla_delete_objects' @{ guids = $left } 'cleanup parts' }
        $n = (Tool 'tekla_find_objects' @{ bbox = $box; types = @('part', 'rebar_set', 'rebar') }).structuredContent.total
        Check ($n -eq 0) "cleanup: $n object(s) left in the test box"
    }
    $in.Close(); $null = $p.WaitForExit(30000)
}
if ($fail.Count) { "FAILED ($($fail.Count)):"; $fail | ForEach-Object { "  - $_" }; exit 1 }
'REPORT 0.4.5 TEST PASSED'
