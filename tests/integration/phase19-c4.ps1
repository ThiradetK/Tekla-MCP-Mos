# Phase 19 C4 test (user asked 2026-12-03): rebarNameByGradePrefix read from a real %LOCALAPPDATA%\TeklaMcp\settings.json.
# Creates that file ONLY if it does not exist, and deletes it at the end. WRITES a test footing MCP_P19_C4 at x 102500 into the open model copy and deletes it.
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\..\src\TeklaMcp\bin\Release\net48\TeklaMcp.exe'),
    [string]$ExpectModelPath = 'C:\TeklaStructuresModels\Rebar-from-MCP',
    [string]$PartGuid = '99f6f585-daf5-4e4c-a080-70142830bc8e',   # F2 footing (any concrete part works: previews only)
    [switch]$Unused
)
$ErrorActionPreference = 'Stop'
if ($ExpectModelPath -like '*SSMC_Tekla*') { 'ABORT: SSMC_Tekla is read-only'; exit 3 }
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



# bar extents of a rebar set: min/max of every bar point, global mm
function Extent($guid) {
    $det = (Tool 'tekla_get_rebar_details' @{ guid = $guid; include_bar_geometry = $true; bar_limit = 50 }).structuredContent
    $pts = @($det.bar_geometry | ForEach-Object { $_.points_mm }) 
    $e = [ordered]@{}
    foreach ($i in 0, 1, 2) { $v = @($pts | ForEach-Object { [double]$_[$i] }) | Measure-Object -Minimum -Maximum; $e[[string]"xyz"[$i]] = @([math]::Round($v.Minimum, 1), [math]::Round($v.Maximum, 1)) }
    return $e
}
function Show($label, $e) { "  {0,-28} x {1,8} .. {2,8}  y {3,8} .. {4,8}  z {5,8} .. {6,8}" -f $label, $e.x[0], $e.x[1], $e.y[0], $e.y[1], $e.z[0], $e.z[1] }
$sf = Join-Path $env:LOCALAPPDATA 'TeklaMcp\settings.json'
if (Test-Path $sf) { "ABORT: $sf exists (the user's file); not touched"; exit 3 }
[IO.File]::WriteAllText($sf, '{"rebarNameByGradePrefix": {"SD": "DB", "SR": "RB"}}', (New-Object Text.UTF8Encoding($false)))
try {
$psi = New-Object Diagnostics.ProcessStartInfo (Resolve-Path $Exe).Path
$psi.UseShellExecute = $false; $psi.RedirectStandardInput = $true; $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
$psi.StandardOutputEncoding = New-Object Text.UTF8Encoding($false)
$p = [Diagnostics.Process]::Start($psi); $null = $p.StandardError.ReadToEndAsync()
$in = New-Object IO.StreamWriter($p.StandardInput.BaseStream, (New-Object Text.UTF8Encoding($false))); $in.NewLine = "`n"; $in.AutoFlush = $true
$null = Rpc 'initialize' @{ protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{ name = 'phase19-c4'; version = '1' } }
$st = Tool 'tekla_status' @{}
if ($st.structuredContent.model.path -ne $ExpectModelPath) { throw "open model is $($st.structuredContent.model.path), expected $ExpectModelPath" }
$box = @{ min = @(101900, -900, -600); max = @(103100, 900, 400) }
$old = @((Tool 'tekla_find_objects' @{ bbox = $box; name = 'MCP_P19_C4' }).structuredContent.items | ForEach-Object { $_.guid })
if ($old.Count) { $null = Do-Apply 'tekla_delete_objects' @{ guids = $old } 'old MCP_P19_C4' }
if ((Tool 'tekla_find_objects' @{ bbox = $box }).structuredContent.total) { throw 'other objects in the test box' }
$set = @{ father_part_guid = $PartGuid; grade = 'SD40'; size = '20';
    leg_faces = @(@{ contour_mm = @(@(5500, -750, -500), @(6500, -750, -500), @(6500, 750, -500), @(5500, 750, -500)); cover_mm = 50 });
    guidelines = @(@{ curve_mm = @(@(6000, -750, -500), @(6000, 750, -500)); start_offset_mm = 61; end_offset_mm = 61; zones = (Zone 175 'target') }) }
$r = Preview 'tekla_create_rebar' $set
if ($r.isError) { throw "preview failed: $($r.content[0].text)" }
Check ($r.structuredContent.name -eq 'DB') "create_rebar SD40 without name -> planned name '$($r.structuredContent.name)'"
$r = Preview 'tekla_create_rebar' (With $set @{ name = 'MINE' })
Check ($r.structuredContent.name -eq 'MINE') "create_rebar with name MINE keeps it ('$($r.structuredContent.name)')"
$r = Preview 'tekla_create_rebar' (With $set @{ name = '' })
"  FINDING name '' (empty string): planned name '$($r.structuredContent.name)' (isError $($r.isError))"
$sr = @((Tool 'tekla_list_catalog' @{ kind = 'rebar'; limit = 500 }).structuredContent.items | Where-Object { $_.grade -like 'SR*' } | Select-Object -First 1)
if ($sr.Count) {
    $r = Preview 'tekla_create_rebar' (With $set @{ grade = $sr[0].grade; size = $sr[0].size })
    Check ($r.structuredContent.name -eq 'RB') "create_rebar $($sr[0].grade) $($sr[0].size) without name -> '$($r.structuredContent.name)'"
} else { '  SKIP: no SR grade in the rebar catalog' }
$fg = (Do-Apply 'tekla_create_column' @{ base_mm = @(102500, 0, -500); height_mm = 800; size_x_mm = 1000; size_y_mm = 1500; material = 'C40'; name = 'MCP_P19_C4'; class = '8' } 'C4 footing').affected[0]
$c1 = Do-Apply 'tekla_create_footing_rebar' @{ father_part_guid = $fg; grade = 'SD40'; size = '20'; cover_mm = 50; outer_direction = 'x'; spacing_mm = 175; hook_radius_mm = 40; modifier_inset_mm = 100 } 'footing rebar without name'
$n = 0; foreach ($o in @($c1.objects | Where-Object { $_.type -eq 'RebarSet' })) { $j = (Tool 'tekla_get_rebar_details' @{ guid = $o.guid }).structuredContent | ConvertTo-Json -Depth 8 -Compress; if ($j -like '*"name":"DB"*') { $n++ } }
Check ($n -eq 4) "footing rebar without name -> name DB on $n of 4 sets"
$null = Do-Apply 'tekla_delete_objects' @{ guids = @($fg) } 'cleanup C4'
Check (((Tool 'tekla_find_objects' @{ bbox = $box }).structuredContent.total) -eq 0) 'cleanup: test box empty'
$in.Close(); $p.WaitForExit(10000) | Out-Null
} finally {
    Remove-Item $sf -ErrorAction SilentlyContinue
    "  settings.json removed: $(-not (Test-Path $sf))"
}
if ($fail.Count) { "FAILED ($($fail.Count)):"; $fail | ForEach-Object { "  - $_" }; exit 1 } else { 'PHASE 19 C4 PASSED' }
