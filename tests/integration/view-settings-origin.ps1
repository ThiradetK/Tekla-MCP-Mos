# Item 6 of the speed-up report (2026-12-04): loading view settings into an existing view without origin_mm must keep the view
# where it was. WRITES into the open model copy: creates a cast unit drawing of PartGuid with an extra front view at 1:25,
# loads ViewSettings into every view
# (one call per view), checks each origin, then deletes the drawing. Never run it on SSMC_Tekla.
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\..\src\TeklaMcp\bin\Release\net48\TeklaMcp.exe'),
    [string]$ExpectModelPath = 'C:\TeklaStructuresModels\Rebar-from-MCP',
    [string]$PartGuid = '99f6f585-daf5-4e4c-a080-70142830bc8e',
    [string]$ViewSettings = 'step_2'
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
    $r = Rpc 'tools/call' @{ name = $name; arguments = $arguments }
    Write-Host ("{0,-28} {1,-8} {2}" -f $name, $arguments.mode, ($r.result.content[0].text -split "`n")[0])
    return $r.result
}
function Do-Apply($name, $arguments) {
    $a = @{} + $arguments; $a.mode = 'preview'
    $pv = Tool $name $a
    if ($pv.isError) { throw "$name preview: $($pv.content[0].text)" }
    $a.mode = 'apply'; $a.confirm_token = $pv.structuredContent.confirm_token
    $ap = Tool $name $a
    if ($ap.isError) { throw "$name apply: $($ap.content[0].text)" }
    return $ap.structuredContent
}

$null = Rpc 'initialize' @{ protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{ name = 'view-origin-test'; version = '1' } }
$in.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
$st = Tool 'tekla_status' @{}
"  server $($st.structuredContent.server.version) at $Exe"
if ($st.structuredContent.model.path -ne $ExpectModelPath) { "ABORT: open model is $($st.structuredContent.model.path)"; $in.Close(); exit 3 }
$before = @((Tool 'tekla_list_drawings' @{}).structuredContent.items | ForEach-Object drawing_id)
$did = $null
try {
    $c = Do-Apply 'tekla_create_drawing' @{ kind = 'cast_unit'; part_guid = $PartGuid }
    $did = @((Tool 'tekla_list_drawings' @{}).structuredContent.items | Where-Object { $before -notcontains $_.drawing_id })[0].drawing_id
    if (-not $did) { throw 'new drawing not found' }
    "  drawing $did"
    # a view at another scale than the settings file (step_2: 1:10), so loading the settings changes its scale
    $null = Do-Apply 'tekla_create_drawing_view' @{ drawing_id = $did; kind = 'front'; insertion_point_mm = @(120, 150); scale = 25 }
    $views = @((Tool 'tekla_get_drawing_objects' @{ drawing_id = $did; types = @('part'); limit = 1 }).structuredContent.views)
    foreach ($v in $views) {
        $m = Do-Apply 'tekla_modify_drawing_view' @{ drawing_id = $did; view_keys = @($v.view_key); set = @{ view_attributes = $ViewSettings } }
        $row = @($m.objects)[0]
        "  $($v.view_key) 1:$($v.scale) -> $($row.view_key) 1:$($row.scale) ok=$($m.verification.ok) $(($m.verification.mismatches) -join '; ')"
        if (-not $m.verification.ok) { $fail.Add("$($v.view_key): " + (($m.verification.mismatches) -join '; ')) }
        elseif ($row.view_key -ne $v.view_key) { $fail.Add("$($v.view_key) moved to $($row.view_key)") }
        $after = @((Tool 'tekla_get_drawing_objects' @{ drawing_id = $did; types = @('part'); limit = 1 }).structuredContent.views) | Where-Object view_key -eq $v.view_key
        if (-not $after) { $fail.Add("$($v.view_key) not found by a separate read") }
    }
}
catch { $fail.Add($_.ToString()) }
finally {
    if ($did) { $null = Do-Apply 'tekla_delete_drawings' @{ drawing_ids = @($did) } }
    $left = @((Tool 'tekla_list_drawings' @{}).structuredContent.items | Where-Object { $before -notcontains $_.drawing_id })
    "  test drawings left: $($left.Count)"
    if ($left.Count) { $fail.Add("test drawing left: $($left.drawing_id -join ', ')") }
    $in.Close(); $null = $p.WaitForExit(30000)
}
if ($fail.Count) { 'FAILED:'; $fail | ForEach-Object { "  $_" }; exit 1 }
'VIEW SETTINGS ORIGIN TEST PASSED'
