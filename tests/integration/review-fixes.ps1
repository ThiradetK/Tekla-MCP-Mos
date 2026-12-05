# Code review fixes of 2026-12-06 that report-fixes2.ps1 does not cover:
#  - from_bars per-call time limit (20 s) (tekla_get_report_properties on every rebar set of the model, read only)
#  - pedestal warning for a column set into a footing (FootingRebar.StandsOnTop), and footing rebar under it (leg face flip)
#  - two marks moved in one tekla_modify_drawing_objects call (MovedElsewhere with the planned ids of all moves)
# The save-failure path of CloseChecked cannot be triggered from the API (Tekla saves or refuses without a hook) and is not tested.
# WRITES into the open model copy: test parts at x 101..103 m (MCP_RV_*, deleted again) and a cast unit drawing of PartGuid (deleted again).
# Never run it on SSMC_Tekla, except with -ReadOnly (only the from_bars part: reads report properties, changes nothing).
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\..\src\TeklaMcp\bin\Release\net48\TeklaMcp.exe'),
    [string]$ExpectModelPath = 'C:\TeklaStructuresModels\Rebar-from-MCP',
    [string]$PartGuid = '99f6f585-daf5-4e4c-a080-70142830bc8e',  # F1 with 4 rebar sets
    [switch]$ReadOnly   # from_bars only, on any model (e.g. -ExpectModelPath C:TeklaStructuresModelsSSMC_Tekla)
)
$ErrorActionPreference = 'Stop'
if (-not $ReadOnly -and $ExpectModelPath -like '*SSMC_Tekla*') { 'ABORT: SSMC_Tekla is read-only'; exit 3 }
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
function J($o) { $s = $o | ConvertTo-Json -Depth 8 -Compress; if ($s.Length -gt 900) { $s.Substring(0, 900) + '...' } else { $s } }

$null = Rpc 'initialize' @{ protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{ name = 'review-fixes'; version = '1' } }
$in.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
$st = Tool 'tekla_status' @{}
"  server $($st.structuredContent.server.version) at $Exe"
if ($st.structuredContent.model.path -ne $ExpectModelPath) { "ABORT: open model is $($st.structuredContent.model.path), expected $ExpectModelPath"; $in.Close(); exit 3 }
$box = @{ min = @(100500, -1500, -1000); max = @(106500, 5000, 2000) }
if (-not $ReadOnly -and (Tool 'tekla_find_objects' @{ bbox = $box; types = @('part', 'rebar_set', 'rebar') }).structuredContent.total) { 'ABORT: objects in the test box'; $in.Close(); exit 3 }
if (-not $ReadOnly -and (Tool 'tekla_list_drawings' @{}).structuredContent.total) { 'ABORT: the model already has drawings'; $in.Close(); exit 3 }

$cu = $null; $made = New-Object Collections.Generic.List[string]
try {
    # ---------- from_bars limit (read only): every rebar set of the model, 500 per call ----------
    $total = (Tool 'tekla_find_objects' @{ types = @('rebar_set'); limit = 1 }).structuredContent.total
    "  rebar sets in the model: $total"
    $anySkipped = 0; $allRead = 0
    for ($off = 0; $off -lt $total; $off += 500) {
        $guids = @((Tool 'tekla_find_objects' @{ types = @('rebar_set'); limit = 500; offset = $off }).structuredContent.items | ForEach-Object guid)
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $r = Tool 'tekla_get_report_properties' @{ guids = $guids; names = @('COG_Z', 'WEIGHT_TOTAL') }
        $ms = $sw.ElapsedMilliseconds
        if ($r.isError) { $fail.Add("report properties at offset ${off}: $($r.content[0].text)"); continue }
        $fb = @($r.structuredContent.items | Where-Object { $_.from_bars })
        $skipped = @($fb | Where-Object { $_.from_bars.skipped }); $read = @($fb | Where-Object { -not $_.from_bars.skipped })
        $bars = ($read | ForEach-Object { if ($_.from_bars.WEIGHT_TOTAL) { [int]$_.from_bars.WEIGHT_TOTAL.bars } else { 0 } } | Measure-Object -Sum).Sum
        "  offset ${off}: $($guids.Count) sets, from_bars read $($read.Count), skipped $($skipped.Count), bars read $bars, $ms ms"
        if ($skipped.Count) { "    first skipped: $($skipped[0].from_bars.skipped)" }
        Check ($ms -lt 40000) "offset ${off}: the call ends well within the 60 s time limit (from_bars stops after 20 s)"
        Check (@($read | Where-Object { $null -ne $_.from_bars.COG_Z.computed_mm }).Count -eq $read.Count) "offset ${off}: every read set has a computed COG_Z"
        Check ($read.Count + $skipped.Count -eq $guids.Count) "offset ${off}: every set has from_bars (read or skipped)"
        $anySkipped += $skipped.Count; $allRead += $read.Count
        if ($skipped.Count -and -not $objDone) {
            # tekla_get_objects (other call site, 1-100 guids): the skipped sets first
            $og = @(@($skipped | ForEach-Object guid) + @($read | ForEach-Object guid) | Select-Object -First 100)
            $sw = [Diagnostics.Stopwatch]::StartNew()
            $o = (Tool 'tekla_get_objects' @{ guids = $og; report_properties = @('COG_Z', 'WEIGHT_TOTAL') }).structuredContent
            $ob = @($o.items | Where-Object { $_.report_properties_from_bars })
            $oskip = @($ob | Where-Object { $_.report_properties_from_bars.skipped })
            $obars = (@($ob | Where-Object { -not $_.report_properties_from_bars.skipped }) | ForEach-Object { if ($_.report_properties_from_bars.WEIGHT_TOTAL) { [int]$_.report_properties_from_bars.WEIGHT_TOTAL.bars } else { 0 } } | Measure-Object -Sum).Sum
            "  get_objects on $($og.Count) sets: from_bars $($ob.Count), skipped $($oskip.Count), bars read $obars, $($sw.ElapsedMilliseconds) ms"
            Check ($sw.ElapsedMilliseconds -lt 40000) "get_objects: the call ends well within the 60 s time limit"
            $objDone = $true
        }
    }
    "  all calls: $allRead set(s) read, $anySkipped skipped"
    if ($ReadOnly) { Check ($total -lt 500 -or $anySkipped -gt 0) "the 20 s limit was reached at least once (model has $total sets)" }

    if (-not $ReadOnly) {

    # ---------- column set into a footing ----------
    $foot = (Do-Apply 'tekla_create_column' @{ base_mm = @(101500, 0, -500); height_mm = 800; size_x_mm = 1000; size_y_mm = 1500; material = 'C40'; name = 'MCP_RV_FOOTING' } 'footing').affected[0]; $made.Add($foot)
    $col = (Do-Apply 'tekla_create_column' @{ base_mm = @(101500, 0, 0); height_mm = 1500; size_x_mm = 400; size_y_mm = 400; material = 'C40'; name = 'MCP_RV_EMBEDDED' } 'column set 300 mm into the footing').affected[0]; $made.Add($col)
    $fr = @{ father_part_guid = $foot; grade = 'SD40'; size = '20'; cover_mm = 50; outer_direction = 'x'; spacing_mm = 200; hook_radius_mm = 40; modifier_inset_mm = 100 }
    $pv = Preview 'tekla_create_footing_rebar' $fr
    Check (@($pv.structuredContent.warnings | Where-Object { $_ -like '*standing on or set into the top face*' -and $_ -like "*$col*" }).Count -eq 1) "footing preview warns about the column set into it"
    $fa = Do-Apply 'tekla_create_footing_rebar' $fr 'footing rebar with an embedded column'
    if ($fa) {
        $txt = $fa | ConvertTo-Json -Depth 30 -Compress
        "  flipped: $($txt -match 'side was flipped'); flip did not help: $($txt -match 'did not help')"
        "  geometry_check: $(J (@($fa.objects) | ForEach-Object { $_.geometry_check }))"
    }

    # ---------- two marks moved in one call ----------
    $cu = (Do-Apply 'tekla_create_drawing' @{ kind = 'cast_unit'; part_guid = $PartGuid; attributes = 'general_vertical' } 'cast unit drawing').affected[0]
    $marks = @((Tool 'tekla_get_drawing_objects' @{ drawing_id = $cu; types = @('mark'); limit = 100 }).structuredContent.items | Where-Object { $_.object_id -notmatch '@0,0$' -and -not $_.empty })
    $byView = $marks | Group-Object { $_.object_id.Split('/')[0] } | Where-Object Count -ge 2 | Select-Object -First 1
    if (-not $byView) { $fail.Add('no view with 2 marks') }
    else {
        $two = @($byView.Group | Select-Object -First 2 | ForEach-Object object_id)
        "  moving $($two -join ' and ') by [15, 0]"
        $mv = Do-Apply 'tekla_modify_drawing_objects' @{ drawing_id = $cu; object_ids = $two; set = @{ move_mm = @(15, 0) } } 'move 2 marks'
        if ($mv) {
            "  rows: $(J @($mv.objects | ForEach-Object object_id))"
            Check ($mv.verification.ok -and @($mv.objects).Count -eq 2) "both moved marks read back at their new ids"
            $now = @((Tool 'tekla_get_drawing_objects' @{ drawing_id = $cu; types = @('mark'); limit = 100 }).structuredContent.items | ForEach-Object object_id)
            Check (@($two | Where-Object { $now -contains $_ }).Count -eq 0) "the old ids are gone"
        }
    }
    }
}
catch { $fail.Add("stopped: $_ $($_.ScriptStackTrace)") }
finally {
    if (-not $ReadOnly) {
    if ($cu) { $null = Do-Apply 'tekla_delete_drawings' @{ drawing_ids = @($cu) } "cleanup drawing $cu" }
    $left = @((Tool 'tekla_find_objects' @{ bbox = $box; types = @('part') }).structuredContent.items | ForEach-Object guid)
    if ($left.Count) { $null = Do-Apply 'tekla_delete_objects' @{ guids = $left } 'cleanup parts' }
    Check (-not (Tool 'tekla_find_objects' @{ bbox = $box; types = @('part', 'rebar_set', 'rebar') }).structuredContent.total) "cleanup: 0 object(s) left in the test box"
    Check (-not (Tool 'tekla_list_drawings' @{}).structuredContent.total) "cleanup: 0 drawing(s) left"
    }
    $in.Close(); $p.WaitForExit(15000) | Out-Null
}
if ($fail.Count) { "FAILED ($($fail.Count)):"; $fail | ForEach-Object { "  - $_" }; exit 1 }
'REVIEW FIXES TEST PASSED'
