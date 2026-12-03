# Phase 19 extra tests (user asked 2026-12-03): part covers (C2) on a footing with footing rebar (C1), and local/global covers on a beam along +y.
# WRITES into the open model copy at x 100000..103000 (MCP_P19_FOOTING, MCP_P19_BEAM) and deletes them; -Keep leaves the footing for a screen check.
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\..\src\TeklaMcp\bin\Release\net48\TeklaMcp.exe'),
    [string]$ExpectModelPath = 'C:\TeklaStructuresModels\Rebar-from-MCP',
    [string]$PartGuid = '99f6f585-daf5-4e4c-a080-70142830bc8e',   # F2 footing (any concrete part works: previews only)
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



$null = Rpc 'initialize' @{ protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{ name = 'phase19-extra'; version = '1' } }
$st = Tool 'tekla_status' @{}
if ($st.structuredContent.model.path -ne $ExpectModelPath) { "ABORT: open model is $($st.structuredContent.model.path), expected $ExpectModelPath"; $in.Close(); exit 3 }
# bar extents of a rebar set: min/max of every bar point, global mm
function Extent($guid) {
    $det = (Tool 'tekla_get_rebar_details' @{ guid = $guid; include_bar_geometry = $true; bar_limit = 50 }).structuredContent
    $pts = @($det.bar_geometry | ForEach-Object { $_.points_mm }) 
    $e = [ordered]@{}
    foreach ($i in 0, 1, 2) { $v = @($pts | ForEach-Object { [double]$_[$i] }) | Measure-Object -Minimum -Maximum; $e[[string]"xyz"[$i]] = @([math]::Round($v.Minimum, 1), [math]::Round($v.Maximum, 1)) }
    return $e
}
function Show($label, $e) { "  {0,-28} x {1,8} .. {2,8}  y {3,8} .. {4,8}  z {5,8} .. {6,8}" -f $label, $e.x[0], $e.x[1], $e.y[0], $e.y[1], $e.z[0], $e.z[1] }
$box = @{ min = @(99900, -900, -600); max = @(103100, 900, 400) }
foreach ($n in 'MCP_P19_FOOTING', 'MCP_P19_BEAM', 'MCP_P19_F3', 'MCP_P19_D', 'MCP_P19_E') {
    $old = @((Tool 'tekla_find_objects' @{ bbox = $box; name = $n }).structuredContent.items | ForEach-Object { $_.guid })
    if ($old.Count) { Write-Host "  deleting $($old.Count) $n left by an earlier run"; $null = Do-Apply 'tekla_delete_objects' @{ guids = $old } "old $n" }
}
$other = (Tool 'tekla_find_objects' @{ bbox = $box }).structuredContent.total
if ($other) { $fail.Add("$other other object(s) in the test box: stopped"); $in.Close(); $fail; exit 1 }

# ---- A: footing rebar, then part covers (global) on the same part ----
$col = @{ base_mm = @(100500, 0, -500); height_mm = 800; size_x_mm = 1000; size_y_mm = 1500; material = 'C40'; name = 'MCP_P19_FOOTING'; class = '8' }
$fg = (Do-Apply 'tekla_create_column' $col 'footing').affected[0]
$c1 = Do-Apply 'tekla_create_footing_rebar' @{ father_part_guid = $fg; grade = 'SD40'; size = '20'; cover_mm = 50; outer_direction = 'x'; spacing_mm = 175; hook_radius_mm = 60; modifier_inset_mm = 100 } 'footing rebar'
$sets = @($c1.objects | Where-Object { $_.type -eq 'RebarSet' })
$before = @{}; foreach ($s in $sets) { $before[$s.layer] = Extent $s.guid; Show "$($s.layer) before" $before[$s.layer] }
$cv = Do-Apply 'tekla_set_rebar_set_covers' @{ part_guids = @($fg); coordinate_system = 'global'; top_mm = 61; bottom_mm = 71; sides_mm = 55 } 'covers on the footing'
foreach ($w in $cv.warnings) { "  apply warning: $w" }
$counts = @($cv.objects[0].rebar_sets | ForEach-Object { "$($_.bars_before)->$($_.bars_after)" } | Sort-Object) -join ' '
Check ($counts -eq '6->4 6->4 9->7 9->7') "C2 reports edge bars dropped by sides 55: $counts"
foreach ($s in $sets) {
    $a = Extent $s.guid; Show "$($s.layer) after covers" $a
    $same = ($a | ConvertTo-Json -Compress) -eq ($before[$s.layer] | ConvertTo-Json -Compress)
    "    unchanged: $same"
}
$chk = (Tool 'tekla_check_rebar' @{ guids = @($fg); min_cover_mm = 50 }).structuredContent
"  check_rebar after covers: " + ($chk | ConvertTo-Json -Depth 3 -Compress).Substring(0, [math]::Min(600, ($chk | ConvertTo-Json -Depth 3 -Compress).Length))

# ---- B: local covers on a beam along +y (start y -500, end y 500) ----
$bm = Do-Apply 'tekla_create_beam' @{ start_mm = @(102500, -500, 0); end_mm = @(102500, 500, 0); profile = '400*600'; material = 'C40'; name = 'MCP_P19_BEAM'; class = '3' } 'beam along y'
$bg = $bm.affected[0]
$bb = (Tool 'tekla_get_objects' @{ guids = @($bg) }).structuredContent.items[0].bounding_box_mm
"  beam box min $($bb.min -join ',') max $($bb.max -join ',')"
$x0 = $bb.min[0]; $x1 = $bb.max[0]; $zb = $bb.min[2]
$set = Do-Apply 'tekla_create_rebar' @{ father_part_guid = $bg; grade = 'SD40'; size = '20'; name = 'P19_Y';
    leg_faces = @(@{ contour_mm = @(@($x0, -500, $zb), @($x1, -500, $zb), @($x1, 500, $zb), @($x0, 500, $zb)); cover_mm = 50 });
    guidelines = @(@{ curve_mm = @(@($x0, 0, $zb), @($x1, 0, $zb)); start_offset_mm = 61; end_offset_mm = 61; zones = (Zone 100 'target') }) } 'straight set along y' $false
$sg = $set.affected[0]
$e0 = Extent $sg; Show 'no covers' $e0
Check ([math]::Abs($e0.y[0] + 475) -lt 1 -and [math]::Abs($e0.y[1] - 475) -lt 1) "default tips 25 from the y ends (y $($e0.y -join '..'))"
$null = Do-Apply 'tekla_set_rebar_set_covers' @{ part_guids = @($bg); coordinate_system = 'local'; start_mm = 43; end_mm = 44 } 'local start/end'
$e1 = Extent $sg; Show 'local start 43 end 44' $e1
Check ([math]::Abs($e1.y[0] + 457) -lt 1 -and [math]::Abs($e1.y[1] - 456) -lt 1) "local: start tip 43 at y -500, end tip 44 at y 500 (y $($e1.y -join '..'))"
$null = Do-Apply 'tekla_set_rebar_set_covers' @{ part_guids = @($bg); coordinate_system = 'global'; sides_mm = 55 } 'global sides'
$e2 = Extent $sg; Show 'global sides 55' $e2
Check ([math]::Abs($e2.y[0] + 445) -lt 1 -and [math]::Abs($e2.y[1] - 445) -lt 1) "global: both tips 55 (y $($e2.y -join '..'))"
Check ([math]::Abs($e2.z[0] - ($zb + 61)) -lt 1) "leg face cover 50 kept (bar centre z $($e2.z[0]), expected $($zb + 61))"


# ---- C: F3 size (1000 x 1800), outer y, exact spacing, R = catalog radius (40) -> shape 21 ----
$f3 = (Do-Apply 'tekla_create_column' @{ base_mm = @(102500, 0, -500); height_mm = 800; size_x_mm = 1000; size_y_mm = 1800; material = 'C40'; name = 'MCP_P19_F3'; class = '8' } 'F3-size footing').affected[0]
$c3 = Do-Apply 'tekla_create_footing_rebar' @{ father_part_guid = $f3; grade = 'SD40'; size = '20'; cover_mm = 50; outer_direction = 'y'; spacing_mm = 175; spacing_type = 'exact'; hook_radius_mm = 40; modifier_inset_mm = 100 } 'F3 footing rebar'
foreach ($o in @($c3.objects | Where-Object { $_.type -eq 'RebarEndDetailModifier' })) { "  $($o.layer): bars $($o.set_bars_after.number_of_bars) shapes $($o.set_bars_after.shape_codes | ConvertTo-Json -Compress) min cover $($o.geometry_check.measured_min_cover_mm)" }
$last = @{}; foreach ($o in @($c3.objects | Where-Object { $_.type -eq 'RebarEndDetailModifier' })) { $last[$o.layer] = $o }
Check ($last.Count -eq 4 -and @($last.Values | Where-Object { $_.set_bars_after.shape_codes.'21' -eq $_.set_bars_after.number_of_bars }).Count -eq 4) "R 40 (= catalog) on both ends -> shape 21 for every bar of all 4 layers"
$f3sets = @{}; foreach ($o in @($c3.objects | Where-Object { $_.type -eq 'RebarSet' })) { $f3sets[$o.layer] = $o }
"  exact 175 bar counts (the apply compares each with its spacing_prediction): " + (($last.Keys | Sort-Object | ForEach-Object { "$_ $($last[$_].set_bars_after.number_of_bars)" }) -join ', ')
$eo = Extent $f3sets.bottom_outer.guid; Show 'F3 bottom_outer (y)' $eo
Check ([math]::Abs($eo.y[0] + 839) -lt 1 -and [math]::Abs($eo.y[1] - 839) -lt 1 -and [math]::Abs($eo.z[1] - 250) -lt 1) "outer runs along y, hook legs at y +-839 (900 - 61), tips z 250"
$r = Preview 'tekla_create_footing_rebar' @{ father_part_guid = $bg; grade = 'SD40'; size = '20'; cover_mm = 50; outer_direction = 'x'; spacing_mm = 175; hook_radius_mm = 40; modifier_inset_mm = 100 }
"  beam along y as father: " + $(if ($r.isError) { $r.structuredContent.error.message } else { 'accepted (box-shaped, axis-aligned)' })
$null = Do-Apply 'tekla_delete_objects' @{ guids = @($f3) } 'cleanup F3'
$null = Do-Apply 'tekla_delete_objects' @{ guids = @($bg) } 'cleanup beam'

# ---- D: refusals and end_cover with part covers (round 3, 2026-12-03) ----
function Refused($name, $arguments, $like, $label) {
    $r = Preview $name $arguments
    $msg = if ($r.isError) { ($r.content[0].text -split "`n")[0] } else { '' }
    Check ($r.isError -and $msg -like $like) "$label refused ($msg)"
}
Refused 'tekla_create_column' @{ base_mm = @(102500, 0, -500); height_mm = 800; size_x_mm = 1000; size_y_mm = 1500; profile = '1000*1500'; material = 'C40' } '*profile*' 'C3 sizes + profile'
Refused 'tekla_create_column' @{ base_mm = @(102500, 0, -500); height_mm = 800; size_x_mm = 300; size_y_mm = 300; material = 'SS400' } '*concrete*' 'C3 sizes with steel'
Refused 'tekla_create_column' @{ base_mm = @(102500, 0, -500); height_mm = 800; size_x_mm = 300; material = 'C40' } '*size*' 'C3 only size_x'
$rot = (Do-Apply 'tekla_create_column' @{ base_mm = @(102500, 0, -500); height_mm = 800; size_x_mm = 1000; size_y_mm = 1500; material = 'C40'; name = 'MCP_P19_D'; class = '8' } 'footing to rotate').affected[0]
$null = Do-Apply 'tekla_transform_objects' @{ guids = @($rot); operation = 'rotate'; axis_point_mm = @(102500, 0, 0); axis_direction = @(0, 0, 1); angle_deg = 30 } 'rotate 30 deg'
$fr = @{ father_part_guid = $rot; grade = 'SD40'; size = '20'; cover_mm = 50; outer_direction = 'x'; spacing_mm = 175; hook_radius_mm = 40; modifier_inset_mm = 100 }
Refused 'tekla_create_footing_rebar' $fr '*box*' 'C1 on a footing rotated 30 deg'
Refused 'tekla_create_footing_rebar' (With $fr @{ cover_mm = 380; father_part_guid = $fg }) '*hook length*' 'C1 cover 380 on 800 deep (inner hook -44)'
Refused 'tekla_create_footing_rebar' (With $fr @{ outer_direction = 'z' }) '*outer_direction*' 'C1 outer_direction z'
$st = (Do-Apply 'tekla_create_beam' @{ start_mm = @(101500, -500, 0); end_mm = @(101500, 500, 0); profile = 'PL600*1000'; material = 'SS400'; name = 'MCP_P19_D'; class = '2' } 'steel beam').affected[0]
Refused 'tekla_set_rebar_set_covers' @{ part_guids = @($st); coordinate_system = 'global'; top_mm = 40 } '*concrete*' 'C2 on a steel beam'
Refused 'tekla_set_rebar_set_covers' @{ part_guids = @($rot); coordinate_system = 'local'; sides_mm = 40 } '*sides_mm is not used*' 'C2 sides with local'
Refused 'tekla_create_footing_rebar' (With $fr @{ father_part_guid = $st }) '*concrete*' 'C1 on a steel box'
$r = Preview 'tekla_create_footing_rebar' (With $fr @{ father_part_guid = $fg; cover_mm = 350; min_hook_length_mm = 100 })
$short = @($r.structuredContent.warnings | Where-Object { $_ -like 'Hook leg of *' })
Check (-not $r.isError -and $short.Count -eq 4) "C1 cover 350 + R 40 with min_hook_length_mm 100: 4 short hook warnings ($($short -join ' | '))"
# end_cover 70 on a beam along +y, then local start/end covers on the part: which one wins at the bar tips?
$bm2 = (Do-Apply 'tekla_create_beam' @{ start_mm = @(100500, -500, 300); end_mm = @(100500, 500, 300); profile = '400*600'; material = 'C40'; name = 'MCP_P19_D'; class = '3' } 'beam for end_cover').affected[0]
$b2 = (Tool 'tekla_get_objects' @{ guids = @($bm2) }).structuredContent.items[0].bounding_box_mm
$x0 = $b2.min[0]; $x1 = $b2.max[0]; $zb = $b2.min[2]
$ec = Do-Apply 'tekla_create_rebar' @{ father_part_guid = $bm2; grade = 'SD40'; size = '20';
    leg_faces = @(@{ contour_mm = @(@($x0, -500, $zb), @($x1, -500, $zb), @($x1, 500, $zb), @($x0, 500, $zb)); cover_mm = 50 });
    guidelines = @(@{ curve_mm = @(@($x0, 0, $zb), @($x1, 0, $zb)); start_offset_mm = 61; end_offset_mm = 61; zones = (Zone 100 'target') });
    end_cover = @{ start_mm = 70; end_mm = 70 } } 'set with end_cover 70'
$e = Extent $ec.affected[0]; Show 'end_cover 70' $e
Check ([math]::Abs($e.y[0] + 430) -lt 1 -and [math]::Abs($e.y[1] - 430) -lt 1) "end_cover 70: tips at y +-430 (y $($e.y -join '..'))"
$null = Do-Apply 'tekla_set_rebar_set_covers' @{ part_guids = @($bm2); coordinate_system = 'local'; start_mm = 43; end_mm = 44 } 'local start/end on end_cover set'
$e = Extent $ec.affected[0]; Show 'end_cover 70 + local 43/44' $e
"  FINDING end_cover + part covers: tips y $($e.y -join '..') (-430..430 = end_cover kept, -457..456 = part covers won)"
$chk = (Tool 'tekla_check_rebar' @{ guids = @($bm2); min_cover_mm = 40 }).structuredContent
"  check_rebar: total issues $($chk.total)"
$null = Do-Apply 'tekla_delete_objects' @{ guids = @($rot, $st, $bm2) } 'cleanup D'

# ---- E: name/class, several parts, coordinate switch, batch (round 4, 2026-12-03) ----
$e1 = (Do-Apply 'tekla_create_column' @{ base_mm = @(102500, 0, -500); height_mm = 800; size_x_mm = 1000; size_y_mm = 1500; material = 'C40'; name = 'MCP_P19_E'; class = '8' } 'footing E1').affected[0]
$fe = @{ father_part_guid = $e1; grade = 'SD40'; size = '20'; cover_mm = 50; outer_direction = 'x'; spacing_mm = 175; hook_radius_mm = 40; modifier_inset_mm = 100; name = 'DB20'; class = 5 }
$pv = Preview 'tekla_create_footing_rebar' $fe
Check (@($pv.structuredContent.warnings | Where-Object { $_ -like "*'DB20' contains digits*" }).Count -ge 1) "C1 warns about the digits in name DB20"
$ce = Do-Apply 'tekla_create_footing_rebar' $fe 'footing rebar E1 with name + class'
$named = 0
foreach ($o in @($ce.objects | Where-Object { $_.type -eq 'RebarSet' })) {
    $j = (Tool 'tekla_get_rebar_details' @{ guid = $o.guid }).structuredContent | ConvertTo-Json -Depth 8 -Compress
    if ($j -like '*"name":"DB20"*' -and $j -like '*"class":5*') { $named++ }
}
Check ($named -eq 4) "C1 name DB20 and class 5 read back on $named of 4 sets"
# C2 on 2 parts (one with rebar, one without), with a duplicate GUID in the list
$e2 = (Do-Apply 'tekla_create_column' @{ base_mm = @(101300, 0, -500); height_mm = 800; size_x_mm = 600; size_y_mm = 600; material = 'C40'; name = 'MCP_P19_E'; class = '8' } 'footing E2 (no rebar)').affected[0]
$cv2 = Do-Apply 'tekla_set_rebar_set_covers' @{ part_guids = @($e1, $e2, $e1); coordinate_system = 'global'; top_mm = 50; bottom_mm = 50 } 'covers on 2 parts + duplicate'
Check (@($cv2.objects).Count -eq 2) "C2 duplicate GUID counted once ($(@($cv2.objects).Count) rows)"
$ok2 = @($cv2.objects | Where-Object { $_.covers.top_mm -eq 50 -and $_.covers.bottom_mm -eq 50 -and $_.covers.coordinate_system -like 'global*' }).Count
Check ($ok2 -eq 2) "C2 top/bottom 50 global read back on both parts ($ok2)"
$cnt = @($cv2.objects | Where-Object { $_.guid -eq $e1 })[0].rebar_sets | ForEach-Object { "$($_.bars_before)->$($_.bars_after)" }
Check (@($cnt | Where-Object { $_ -notmatch '^(\d+)->\1$' }).Count -eq 0) "C2 top/bottom 50 = leg face cover: no bar count change ($($cnt -join ' '))"
# switch to local: the global values stay in the UDAs; what does the read-back show?
$cv3 = Do-Apply 'tekla_set_rebar_set_covers' @{ part_guids = @($e2); coordinate_system = 'local'; front_mm = 40 } 'switch E2 to local'
"  FINDING after global top/bottom 50 then local front 40: " + ($cv3.objects[0].covers | ConvertTo-Json -Compress)
Check ($cv3.objects[0].covers.coordinate_system -like 'local*' -and $cv3.objects[0].covers.front_mm -eq 40) "C2 local front 40 read back"
# mixed concrete + steel list, and an unknown GUID
$stE = (Do-Apply 'tekla_create_beam' @{ start_mm = @(101500, -500, 0); end_mm = @(101500, 500, 0); profile = 'PL600*1000'; material = 'SS400'; name = 'MCP_P19_E'; class = '2' } 'steel part E').affected[0]
Refused 'tekla_set_rebar_set_covers' @{ part_guids = @($e1, $stE); coordinate_system = 'global'; top_mm = 40 } "*Not concrete parts: $stE*" 'C2 mixed list (concrete + steel)'
Refused 'tekla_set_rebar_set_covers' @{ part_guids = @('00000000-0000-0000-0000-00000000abcd'); coordinate_system = 'global'; top_mm = 40 } '*not found*' 'C2 unknown GUID'
Refused 'tekla_create_footing_rebar' (With $fe @{ father_part_guid = '00000000-0000-0000-0000-00000000abcd' }) '*' 'C1 unknown GUID'
# C1/C2 are not batch steps; C3 sizes inside a batch
$bs = @(@{ tool = 'tekla_create_footing_rebar'; args = $fe })
$r = Tool 'tekla_batch_execute' @{ mode = 'preview'; steps = $bs }
Check ($r.isError) "batch refuses tekla_create_footing_rebar ($((($r.content[0].text) -split "`n")[0]))"
$bs = @(@{ tool = 'tekla_create_column'; args = @{ base_mm = @(102500, 1500, -500); height_mm = 800; size_x_mm = 400; size_y_mm = 700; material = 'C40'; name = 'MCP_P19_E' } })
$r = Tool 'tekla_batch_execute' @{ mode = 'preview'; steps = $bs }
"  FINDING batch with a C3 column: " + $(if ($r.isError) { ($r.content[0].text -split "`n")[0] } else { 'preview ok (' + $r.structuredContent.steps[0].summary + ')' })
$null = Do-Apply 'tekla_delete_objects' @{ guids = @($e1, $e2, $stE) } 'cleanup E'
if ($Keep) { "  KEPT: footing $fg (look at it in Tekla; the next run deletes it)" } else {
    $null = Do-Apply 'tekla_delete_objects' @{ guids = @($fg) } 'cleanup footing'
    $left = (Tool 'tekla_find_objects' @{ bbox = $box }).structuredContent.total
    Check ($left -eq 0) "cleanup: $left object(s) left in the test box"
}
$in.Close(); $p.WaitForExit(10000) | Out-Null
if ($fail.Count) { "FAILED ($($fail.Count)):"; $fail | ForEach-Object { "  - $_" }; exit 1 } else { 'PHASE 19 EXTRA PASSED' }
