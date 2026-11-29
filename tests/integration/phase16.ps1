# Phase 16 integration test. The model is not changed or saved.
# - Default: output_dir, SKP export (the Tekla selection is changed; it must be empty at the start, see the last line of the output).
# - -Dwg: also exports PF.13 / PF.10 with DWG/DXF settings files. Tekla's Document manager and export window open and close.
#   Writes 2 test settings files into the TEST model folder and deletes them again.
# Everything is written to one new folder in exportDir, deleted at the end (-Keep keeps it). settings.json is not touched.
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\..\src\TeklaMcp\bin\Release\net48\TeklaMcp.exe'),
    [string]$ExpectModelPath = 'C:\TeklaStructuresModels\SSMC_Tekla',
    [switch]$Dwg,
    [switch]$Keep
)
$ErrorActionPreference = 'Stop'
$psi = New-Object Diagnostics.ProcessStartInfo (Resolve-Path $Exe).Path
$psi.UseShellExecute = $false; $psi.RedirectStandardInput = $true; $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
$psi.StandardOutputEncoding = New-Object Text.UTF8Encoding($false)
$p = [Diagnostics.Process]::Start($psi); $null = $p.StandardError.ReadToEndAsync()
$in = New-Object IO.StreamWriter($p.StandardInput.BaseStream, (New-Object Text.UTF8Encoding($false))); $in.NewLine = "`n"; $in.AutoFlush = $true
$script:id = 0; $fail = New-Object Collections.Generic.List[string]
function Rpc($method, $params) {
    $script:id++; $in.WriteLine((@{ jsonrpc = '2.0'; id = $script:id; method = $method; params = $params } | ConvertTo-Json -Depth 30 -Compress))
    while ($true) { $m = $p.StandardOutput.ReadLine() | ConvertFrom-Json; if ($m.id -eq $script:id) { return $m } }
}
function Tool($name, $arguments, [string]$ExpectError) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $r = (Rpc 'tools/call' @{ name = $name; arguments = $arguments }).result
    $script:ms = $sw.ElapsedMilliseconds
    $text = ($r.content[0].text -split "`n")[0]
    Write-Host ("{0,-22} {1,6} ms  {2}" -f $name, $script:ms, $text)
    if ($ExpectError) { if (-not $r.isError -or $text -notlike "*$ExpectError*") { $fail.Add("$name should fail with '$ExpectError': $text") } }
    elseif ($r.isError) { $fail.Add("$name failed: $($r.content[0].text)") }
    return $r.structuredContent
}
function Check($what, $actual, $expected) {
    if ("$actual" -eq "$expected") { "  ok   $what = $actual" } else { $fail.Add("$what = $actual, expected $expected"); "  FAIL $what = $actual, expected $expected" }
}
# Sends the same call several times without waiting: exactly one may succeed (found 2026-11-30: parallel data exports replaced each other's file)
function Test-SameTime($name, $arguments, $count = 4) {
    $ids = @(1..$count | ForEach-Object { $script:id++; $script:id })
    $in.Write((($ids | ForEach-Object { @{ jsonrpc = '2.0'; id = $_; method = 'tools/call'; params = @{ name = $name; arguments = $arguments } } | ConvertTo-Json -Depth 30 -Compress }) -join "`n") + "`n")
    $results = @()
    while ($results.Count -lt $count) { $m = $p.StandardOutput.ReadLine() | ConvertFrom-Json; if ($ids -contains $m.id) { $results += $m.result } }
    $refused = @($results | Where-Object { $_.isError -and $_.content[0].text -match 'already exists|already running' }).Count
    Check "parallel $name $($arguments.format): succeeded / refused" "$(@($results | Where-Object { -not $_.isError }).Count) / $refused" "1 / $($count - 1)"
}
# A second server (as Claude Desktop and Claude Code use): both get the same SKP call, exactly one may run
function Test-TwoServers($arguments) {
    $q = [Diagnostics.Process]::Start($psi); $null = $q.StandardError.ReadToEndAsync()
    $qin = New-Object IO.StreamWriter($q.StandardInput.BaseStream, (New-Object Text.UTF8Encoding($false))); $qin.NewLine = "`n"; $qin.AutoFlush = $true
    try {
        $qin.WriteLine('{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"phase16-second","version":"1"}}}')
        $null = $q.StandardOutput.ReadLine()
        $qin.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
        $qin.WriteLine('{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"tekla_status","arguments":{}}}')   # starts its worker
        $null = $q.StandardOutput.ReadLine()
        $script:id++
        $in.WriteLine((@{ jsonrpc = '2.0'; id = $script:id; method = 'tools/call'; params = @{ name = 'tekla_export_skp'; arguments = $arguments } } | ConvertTo-Json -Depth 30 -Compress))
        $qin.WriteLine((@{ jsonrpc = '2.0'; id = 3; method = 'tools/call'; params = @{ name = 'tekla_export_skp'; arguments = $arguments } } | ConvertTo-Json -Depth 30 -Compress))
        do { $m1 = $p.StandardOutput.ReadLine() | ConvertFrom-Json } until ($m1.id -eq $script:id)
        do { $m2 = $q.StandardOutput.ReadLine() | ConvertFrom-Json } until ($m2.id -eq 3)
        $both = @($m1.result, $m2.result)
        $both | ForEach-Object { Write-Host ("  two servers: " + ($_.content[0].text -split "`n")[0]) }
        Check 'two servers: succeeded / already running' "$(@($both | Where-Object { -not $_.isError }).Count) / $(@($both | Where-Object { $_.isError -and $_.content[0].text -match 'already_running' }).Count)" '1 / 1'
    }
    finally { $qin.Close(); if (-not $q.WaitForExit(5000)) { $q.Kill() } }
}
function Plane { (Tool 'tekla_get_workplane' @{}).is_global }

$root = $null; $testFiles = New-Object Collections.Generic.List[string]; $started = $false
try {
    $null = Rpc 'initialize' @{ protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{ name = 'phase16-test'; version = '1' } }
    $in.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
    $st = Tool 'tekla_status' @{}
    if ($st.model.path -ne $ExpectModelPath) { "ABORT: open model is $($st.model.path)"; exit 3 }
    if ((Tool 'tekla_get_selection' @{ limit = 1 }).total -ne 0) { 'ABORT: objects are selected in Tekla; clear the selection first'; exit 3 }
    Check 'tools' @((Rpc 'tools/list' @{}).result.tools).Count 74
    $exports = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'TeklaMcp\exports'
    $new = Join-Path $exports ('p16_' + (Get-Date -Format 'yyyyMMdd_HHmmss'))
    if (Test-Path $new) { "ABORT: $new exists"; exit 3 }
    $root = $new; $started = $true

    '--- output_dir'
    $d = Tool 'tekla_export_data' @{ kind = 'drawing_list'; format = 'csv'; file_name = 'drawings'; output_dir = "$root\data" }
    Check 'data path' $d.path "$root\data\drawings.csv"
    $null = Tool 'tekla_export_data' @{ kind = 'drawing_list'; format = 'csv'; file_name = 'drawings'; output_dir = "$root\data" } -ExpectError 'already exists'
    $null = Tool 'tekla_export_data' @{ kind = 'drawing_list'; format = 'csv'; file_name = 'x'; output_dir = "$root\..\..\..\.." } -ExpectError 'not allowed'
    $null = Tool 'tekla_export_data' @{ kind = 'drawing_list'; format = 'csv'; file_name = 'x'; output_dir = 'sub' } -ExpectError 'absolute path'
    $rep = Tool 'tekla_run_report' @{ template = 'Part List'; file_name = 'parts.xsr'; output_dir = "$root\report" }
    Check 'report path' $rep.path "$root\report\parts.xsr"; Check 'report exists' (Test-Path "$root\report\parts.xsr") True
    $null = Tool 'tekla_run_report' @{ template = 'Part List'; file_name = 'parts.xsr'; output_dir = "$root\report" } -ExpectError 'already exists'
    $null = Tool 'tekla_run_report' @{ template = 'Part List'; file_name = 'x.xsr'; output_dir = 'C:\Windows\Temp' } -ExpectError 'not allowed'
    $nc = Tool 'tekla_export_nc' @{ folder_name = 't'; settings = 'DSTV for Profile'; output_dir = $root }
    Check 'nc folder' $nc.folder "$root\nc_t"
    $f1 = '53bc5660-c7fb-4265-af7c-55e51cd2ddff'
    $null = Tool 'tekla_export_skp' @{ file_name = 'x'; selection = $true; output_dir = $root } -ExpectError 'Nothing is selected'
    $null = Tool 'tekla_select_objects' @{ guids = @($f1) }

    '--- same name at the same time'
    foreach ($format in 'csv', 'json', 'xlsx') { Test-SameTime 'tekla_export_data' @{ kind = 'drawing_list'; format = $format; file_name = 'same'; output_dir = "$root\parallel" } }
    Test-SameTime 'tekla_run_report' @{ template = 'Part List'; file_name = 'same.xsr'; output_dir = "$root\parallel" }
    Test-SameTime 'tekla_export_nc' @{ folder_name = 'same'; settings = 'DSTV for Profile'; output_dir = "$root\parallel" }
    Test-SameTime 'tekla_export_ifc' @{ file_name = 'same'; selection = $true; output_dir = "$root\parallel" }
    Test-SameTime 'tekla_export_skp' @{ file_name = 'same'; selection = $true; output_dir = "$root\parallel" }

    '--- IFC'
    $ifc = Tool 'tekla_export_ifc' @{ file_name = 'f1'; selection = $true; output_dir = $root }
    Check 'ifc file' $ifc.ifc_file "$root\ifc_f1\f1.ifc"

    $null = Tool 'tekla_export_ifc' @{ file_name = 'view'; selection = $true; version = 'ifc2x3'; view = 'design_transfer'; output_dir = $root } -ExpectError 'For ifc2x3'
    Check 'no folder after the refused view' (Test-Path "$root\ifc_view") False
    $ifc = Tool 'tekla_export_ifc' @{ file_name = 'view'; selection = $true; version = 'ifc2x3'; output_dir = $root }
    Check 'same name works' $ifc.ifc_file "$root\ifc_view\view.ifc"

    '--- SKP'
    $s = Tool 'tekla_export_skp' @{ file_name = 'f1_rebar.skp'; selection = $true; rebar = $true; output_dir = $root }
    Check 'skp file' $s.skp_file "$root\skp_f1_rebar\f1_rebar.skp"
    Check 'ok' $s.ok True; Check 'rebar sets added' $s.rebar_added_to_selection 7; Check 'bars' $s.bars 40
    Check 'parts expected' $s.verification.parts_expected 1; Check 'rebar objects expected' $s.verification.rebar_objects_expected 40
    $sel = Tool 'tekla_get_selection' @{ limit = 5 }
    Check 'selection restored' "$($sel.total) $($sel.items[0].guid)" "1 $f1"
    Check 'work plane global' (Plane) True
    Check 'restore problems' @($s.restore_problems).Count 0
    $null = Tool 'tekla_export_skp' @{ file_name = 'f1_rebar'; selection = $true; output_dir = $root } -ExpectError 'already exists'

    Test-TwoServers @{ file_name = 'two'; selection = $true; rebar = $true; output_dir = $root }
    $sel = Tool 'tekla_get_selection' @{ limit = 5 }
    Check 'selection after two servers' "$($sel.total) $($sel.items[0].guid)" "1 $f1"

    # stands in for Tekla's open export window: only the process name matters
    $fake = Join-Path $root 'ExportSketchUp.exe'
    Copy-Item "$env:SystemRoot\System32\PING.EXE" $fake
    $w = Start-Process $fake -ArgumentList '-n', '60', '127.0.0.1' -WindowStyle Hidden -PassThru
    try { $null = Tool 'tekla_export_skp' @{ file_name = 'window'; selection = $true; output_dir = $root } -ExpectError 'export window is open' }
    finally { Stop-Process -Id $w.Id -Force; $null = $w.WaitForExit(5000) }

    # selected assemblies (cast units): the cast unit of this F1, and the assembly that also contains the pedestal
    foreach ($x in @(@('cast_unit', '51d99c4b-8545-455e-a7f1-da4009e8cac7', 1), @('with_subassemblies', 'f38fd83c-3cc9-4553-b12b-b2d79f721c09', 2))) {
        $null = Tool 'tekla_select_objects' @{ guids = @($x[1]) }
        $sel = Tool 'tekla_get_selection' @{ limit = 5 }
        Check "$($x[0]): selected type" "$($sel.total) $($sel.items[0].type)" '1 Assembly'
        $s = Tool 'tekla_export_skp' @{ file_name = $x[0]; selection = $true; rebar = $true; output_dir = $root }
        Check "$($x[0]): parts expected" $s.verification.parts_expected $x[2]
        Check "$($x[0]): rebar objects expected (at least 40)" ($s.verification.rebar_objects_expected -ge 40) True
        "  $($x[0]): $($s.verification.rebar_objects_expected) rebar objects, $($s.bars) bars, $($s.rebar_added_to_selection) sets added"
        Check "$($x[0]): ok" $s.ok True
        $sel = Tool 'tekla_get_selection' @{ limit = 5 }
        Check "$($x[0]): selection restored" "$($sel.total) $($sel.items[0].guid)" "1 $($x[1])"
    }
    $null = Tool 'tekla_select_objects' @{ guids = @($f1) }
    $thai = [string][char]0x0E10 + [char]0x0E32 + [char]0x0E19 + ' F1.v2'   # Thai name with a space and a dot
    $t = Tool 'tekla_export_skp' @{ file_name = $thai; selection = $true; output_dir = "$root\$thai" }
    Check 'Thai path' (Test-Path -LiteralPath "$root\$thai\skp_$thai\$thai.skp") True; Check 'ok' $t.ok True; Check 'no rebar expected' $t.verification.rebar_objects_expected 0

    $g = (Tool 'tekla_find_objects' @{ types = @('rebar'); name = 'BOTTOM_BAR'; class = '13'; limit = 1; include_quantities = $true }).items[0]
    "  rebar group $($g.guid): $($g.number_of_bars) bars"
    $null = Tool 'tekla_select_objects' @{ guids = @($g.guid) }
    $s = Tool 'tekla_export_skp' @{ file_name = 'group'; selection = $true; rebar = $true; output_dir = $root }
    Check 'rebar group: objects' $s.verification.rebar_objects_expected 1; Check 'rebar group: bars' $s.bars $g.number_of_bars; Check 'ok' $s.ok True

    $p1 = @((Tool 'tekla_find_objects' @{ name = 'P1'; limit = 112 }).items.guid)
    $null = Tool 'tekla_select_objects' @{ guids = $p1 }
    $null = Tool 'tekla_export_skp' @{ file_name = 'p1_112'; selection = $true; rebar = $true; output_dir = $root } -ExpectError 'More than 1000 bars'
    Check 'nothing written' (Test-Path "$root\skp_p1_112") False
    $null = Tool 'tekla_select_objects' @{ guids = $p1[0..109] }
    $s = Tool 'tekla_export_skp' @{ file_name = 'p1_110'; selection = $true; rebar = $true; output_dir = $root }
    "  $($s.bars) bars: export $($s.elapsed_ms) ms, whole call $script:ms ms, $($s.skp_size_bytes) bytes"
    Check 'ok' $s.ok True; Check 'parts expected' $s.verification.parts_expected 110; Check 'bars near the limit' ($s.bars -gt 900 -and $s.bars -le 1000) True
    Check 'selection restored' (Tool 'tekla_get_selection' @{ limit = 1 }).total 110

    $a = Tool 'tekla_export_skp' @{ file_name = 'all'; output_dir = $root }
    Check 'all: ok' $a.ok True; Check 'all: parts' $a.verification.parts_expected 765
    $null = Tool 'tekla_export_skp' @{ file_name = 'all_rebar'; rebar = $true; output_dir = $root } -ExpectError 'More than 1000 bars'
    Check 'selection after all' (Tool 'tekla_get_selection' @{ limit = 1 }).total 110
    Check 'work plane global' (Plane) True

    if ($Dwg) {
        '--- DWG/DXF settings'
        $drawings = (Tool 'tekla_list_drawings' @{}).items
        $pf13 = ($drawings | Where-Object mark -eq '[PF.13 - 1]').drawing_id; $pf10 = ($drawings | Where-Object mark -eq '[PF.10 - 1]').drawing_id
        $std = 'C:\ProgramData\Trimble\Tekla Structures\2026.0\Environments\se_asia\General\drawing_settings\Standard.dwgsetting'
        $xml = [IO.File]::ReadAllText($std)
        # the same name in two folders: the model folder must win over <model>\attributes
        foreach ($x in @(@($ExpectModelPath, 'ROOT_'), @("$ExpectModelPath\attributes", 'ATTR_'))) {
            $file = Join-Path $x[0] 'P16_MCP_TEST.dwgsetting'
            if (Test-Path $file) { throw "Test file exists: $file" }
            $testFiles.Add($file)
            [IO.File]::WriteAllText($file, $xml.Replace('FilePrefix=""', "FilePrefix=`"$($x[1])`"").Replace('FileSuffix=""', 'FileSuffix="_S"').Replace('vAC24', 'vAC27'), (New-Object Text.UTF8Encoding($true)))
        }
        $null = Tool 'tekla_export_drawings' @{ folder_name = 'pdf'; drawing_ids = @($pf13); settings = 'Standard'; output_dir = $root } -ExpectError 'only for dwg and dxf'
        $null = Tool 'tekla_export_drawings' @{ folder_name = 'none'; drawing_ids = @($pf13); format = 'dwg'; settings = 'NoSuchName'; output_dir = $root } -ExpectError 'P16_MCP_TEST'
        Check 'unknown name is refused quickly' ($script:ms -lt 10000) True; Check 'nothing written' (Test-Path "$root\drawings_none") False
        $e = Tool 'tekla_export_drawings' @{ folder_name = 'test'; drawing_ids = @($pf13, $pf10); format = 'dwg'; settings = 'p16_mcp_test'; output_dir = $root }
        Check 'checked version in the result' ((@($e.drawings.file_version) | Sort-Object -Unique) -join ',') 'AC1027'
        "  $($e.settings_check)"
        Check 'two drawings ok' $e.ok True; Check 'settings' $e.settings 'P16_MCP_TEST'
        Check 'files' ((@($e.drawings.file) | Sort-Object) -join ' | ') 'ROOT_PF10 - 1 - standard_S.dwg | ROOT_PF13 - 1 - standard_S.dwg'
        foreach ($f in Get-ChildItem "$root\drawings_test" -Filter *.dwg) { Check "version of $($f.Name)" ([Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($f.FullName), 0, 6)) 'AC1027' }
        $e = Tool 'tekla_export_drawings' @{ folder_name = 'standard'; drawing_ids = @($pf13); format = 'dxf'; settings = 'Standard'; output_dir = $root }   # last: the window remembers Standard
        Check 'standard version' $e.drawings[0].file_version 'AC1024'
        Check 'standard: limits are stated' ($e.settings_check -like '*NOT checked: layer rules*') True
        Check 'standard ok' $e.ok True; Check 'file' $e.drawings[0].file 'PF13 - 1 - standard.dxf'
        $after = Tool 'tekla_list_drawings' @{}
        Check 'drawings unchanged' (($after.items | ForEach-Object { "$($_.drawing_id) $($_.modified)" }) -join ';') (($drawings | ForEach-Object { "$($_.drawing_id) $($_.modified)" }) -join ';')
        Check 'drawing open' $after.any_drawing_open False
    }
    Check 'parts in the model' (Tool 'tekla_find_objects' @{ limit = 1 }).total 765
}
finally {
    foreach ($f in $testFiles) { if (Test-Path $f) { Remove-Item -LiteralPath $f -Confirm:$false } }
    $in.Close(); if (-not $p.WaitForExit(5000)) { $p.Kill() }
    if ($root -and -not $Keep -and (Test-Path $root)) { Remove-Item -LiteralPath $root -Recurse -Force -Confirm:$false }
    if ($Keep) { "kept: $root" }
    if ($started) { 'NOTE: test objects can still be selected in Tekla. Clear the selection (spike: probe22 deselect).' }
}
if ($fail.Count -eq 0) { 'PHASE 16 TEST PASSED'; exit 0 }
'PHASE 16 TEST FAILED'; $fail | ForEach-Object { "  - $_" }; exit 1
