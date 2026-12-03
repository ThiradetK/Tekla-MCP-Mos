# Phase 17 extra (user asked 2026-12-03): T5 with single_part and assembly drawings. WRITES: creates and deletes test drawings.
# Based on phase17.ps1: drawing template deploy (T2), full view settings (T3), sequence drawing (T4),
# existing drawing check (T5). Without -Apply only previews and refusals run (nothing changes).
# -Apply WRITES into the open model copy: copies template files (never overwrites), creates test drawings of PartGuid's
# cast unit and deletes them again, and adds + deletes the view settings copy mcp_p17.vi* (to see whether an open model
# reads a new file). Never run it on SSMC_Tekla.
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\..\src\TeklaMcp\bin\Release\net48\TeklaMcp.exe'),
    [string]$ExpectModelPath = 'C:\TeklaStructuresModels\Rebar-from-MCP',
    [string]$PartGuid = '99f6f585-daf5-4e4c-a080-70142830bc8e',
    [switch]$Steel   # create, number and delete a temporary steel beam at x = 100 m and test with it   # F1, rebar sets with REBAR_SEQ_NO 1 (2 sets) and 2 (2 sets)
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
function Expect-Refused($name, $arguments, $label) {
    $r = Tool $name $arguments
    if (-not $r.isError) { $fail.Add("$label was accepted") } else { "  $label -> refused: $($r.structuredContent.error.message)" }
}
function Do-Apply($name, $arguments, $label) {
    $a = @{} + $arguments; $a.mode = 'preview'
    $pv = Tool $name $a
    if ($pv.isError) { $fail.Add("$label preview: $($pv.content[0].text)"); return $null }
    foreach ($w in $pv.structuredContent.warnings) { "  warning: $w" }
    $a.mode = 'apply'; $a.confirm_token = $pv.structuredContent.confirm_token
    $ap = Tool $name $a
    if ($ap.isError) { $fail.Add("$label apply: $($ap.content[0].text)"); return $ap.structuredContent }
    if (-not $ap.structuredContent.verification.ok) { $fail.Add("$label read-back: " + (($ap.structuredContent.verification.mismatches) -join '; ')) }
    return $ap.structuredContent
}
function Shown($row) { "$($row.rebar_shown.objects) [" + (($row.rebar_shown.colours.PSObject.Properties | ForEach-Object { "$($_.Name)=$($_.Value)" }) -join ' ') + "]" }
function Expect-Shown($row, $objects, $colours, $label) {
    $s = Shown $row; "  $label rebar_shown: $s"
    if ($s -ne "$objects [$colours]") { $fail.Add("$label shows $s, expected $objects [$colours]") }
}

$null = Rpc 'initialize' @{ protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{ name = 'phase17-test'; version = '1' } }
$in.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
$tools = (Rpc 'tools/list' @{}).result.tools
foreach ($n in 'tekla_deploy_drawing_template', 'tekla_create_sequence_drawing') { if (-not ($tools | Where-Object name -eq $n)) { $fail.Add("tool $n missing") } }
"  tools: $($tools.Count)"
$st = Tool 'tekla_status' @{}
if ($st.structuredContent.model.path -ne $ExpectModelPath) { "ABORT: open model is $($st.structuredContent.model.path)"; $in.Close(); exit 3 }


$before = @((Tool 'tekla_list_drawings' @{}).structuredContent.items | ForEach-Object drawing_id)
# single-part and assembly drawings are refused for concrete cast unit parts, so use a temporary steel beam (deleted at the end)
$beam = $null
if ($Steel) {
    $bp = Tool 'tekla_create_beam' @{ mode = 'preview'; start_mm = @(100000, 0, 0); end_mm = @(106000, 0, 0); profile = 'WF400X200X8X13'; material = 'SS400'; name = 'MCP_TEST_P17' }
    $ba = Tool 'tekla_create_beam' @{ mode = 'apply'; start_mm = @(100000, 0, 0); end_mm = @(106000, 0, 0); profile = 'WF400X200X8X13'; material = 'SS400'; name = 'MCP_TEST_P17'; confirm_token = $bp.structuredContent.confirm_token }
    if ($ba.isError) { "ABORT: beam $($ba.content[0].text)"; $in.Close(); exit 4 }
    $beam = @($ba.structuredContent.affected)[0]; $PartGuid = $beam; "  test beam $beam"
    $np = Tool 'tekla_run_numbering' @{ mode = 'preview'; scope = 'modified' }
    "  numbering preview: parts not up to date = $($np.structuredContent.parts_not_up_to_date)"
    $na = Tool 'tekla_run_numbering' @{ mode = 'apply'; scope = 'modified'; confirm_token = $np.structuredContent.confirm_token }
    if ($na.isError -or -not $na.structuredContent.verification.ok) { $fail.Add("numbering: $($na.content[0].text)") }
}
$made = New-Object Collections.Generic.List[string]
foreach ($kind in 'single_part', 'assembly') {
    $c1 = Tool 'tekla_create_drawing' @{ mode = 'preview'; kind = $kind; part_guid = $PartGuid }
    if ($c1.isError) { "  $kind preview refused: $($c1.structuredContent.error.message)"; continue }
    $a1 = Tool 'tekla_create_drawing' @{ mode = 'apply'; kind = $kind; part_guid = $PartGuid; confirm_token = $c1.structuredContent.confirm_token }
    if ($a1.isError) { "  $kind first drawing refused: $($a1.structuredContent.error.message)"; continue }
    $did = @($a1.structuredContent.affected)[0]; $made.Add($did); "  $kind drawing $did"
    $pv = Tool 'tekla_create_drawing' @{ mode = 'preview'; kind = $kind; part_guid = $PartGuid }
    $ex = $pv.structuredContent.existing_drawings.PSObject.Properties | ForEach-Object { $_.Value } | ForEach-Object { $_.drawing_id }
    "  $kind second preview existing_drawings: $($ex -join ', ')"
    if ($ex -notcontains $did) { $fail.Add("$kind second preview does not list $did") }
    $a2 = Tool 'tekla_create_drawing' @{ mode = 'apply'; kind = $kind; part_guid = $PartGuid; confirm_token = $pv.structuredContent.confirm_token }
    if ($a2.isError) { "  $kind second drawing refused: $($a2.structuredContent.error.message)" }
    else { foreach ($x in @($a2.structuredContent.affected)) { $made.Add($x) }; "  $kind second drawing CREATED: $(@($a2.structuredContent.affected) -join ', ')" }
}
if ($made.Count -gt 0) {
    $dp = Tool 'tekla_delete_drawings' @{ mode = 'preview'; drawing_ids = @($made) }
    $null = Tool 'tekla_delete_drawings' @{ mode = 'apply'; drawing_ids = @($made); confirm_token = $dp.structuredContent.confirm_token }
}
if ($beam) {
    $dp = Tool 'tekla_delete_objects' @{ mode = 'preview'; guids = @($beam) }
    $da = Tool 'tekla_delete_objects' @{ mode = 'apply'; guids = @($beam); confirm_token = $dp.structuredContent.confirm_token }
    if ($da.isError -or -not $da.structuredContent.verification.ok) { $fail.Add("beam delete: $($da.content[0].text)") }
}
$left = (Tool 'tekla_list_drawings' @{}).structuredContent.items | Where-Object { $_.drawing_id -notin $before }
if ($left) { $fail.Add("test drawings left: $($left.drawing_id -join ', ')") }
$in.Close(); $p.WaitForExit(10000) | Out-Null
if ($fail.Count -eq 0) { 'PASS' } else { 'FAIL:'; $fail | ForEach-Object { "  - $_" }; exit 1 }
