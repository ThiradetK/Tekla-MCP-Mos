# Report D-01 (spike S22, 2026-12-05): reinforcement marks with MOS content from view settings MOS_marks (template REBAR_sequence).
# WRITES into the open model copy: deploys the template (copies only files the model does not have, e.g. MOS_marks.vi; never overwrites),
# makes a cast unit drawing of PartGuid with a front view 1:25 and a section 1:25, loads MOS_marks into both views with scale 25,
# exports a PNG (left in Documents\TeklaMcp\exports) and deletes the drawing. Never run it on SSMC_Tekla.
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\..\src\TeklaMcp\bin\Release\net48\TeklaMcp.exe'),
    [string]$ExpectModelPath = 'C:\TeklaStructuresModels\Rebar-from-MCP',
    [string]$PartGuid = '99f6f585-daf5-4e4c-a080-70142830bc8e'   # F1 1000 x 1500 x 800 at (6000, 0), z -500..300; 4 rebar sets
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
function Do-Apply($name, $arguments, $label) {
    $a = @{} + $arguments; $a.mode = 'preview'
    $pv = Tool $name $a
    if ($pv.isError) { $fail.Add("$label preview: $($pv.content[0].text)"); return $null }
    $a.mode = 'apply'; $a.confirm_token = $pv.structuredContent.confirm_token
    $ap = Tool $name $a
    if ($ap.isError) { $fail.Add("$label apply: $($ap.content[0].text)"); return $null }
    if ($ap.structuredContent.verification -and -not $ap.structuredContent.verification.ok) { $fail.Add("$label read-back: " + (($ap.structuredContent.verification.mismatches) -join '; ')) }
    return $ap.structuredContent
}
function MarksOf($did, $vk) { @((Tool 'tekla_get_drawing_objects' @{ drawing_id = $did; view_key = $vk; types = @('mark'); limit = 500 }).structuredContent.items) }

$null = Rpc 'initialize' @{ protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{ name = 'mos-marks'; version = '1' } }
$in.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
$st = Tool 'tekla_status' @{}
if ($st.structuredContent.model.path -ne $ExpectModelPath) { "ABORT: open model is $($st.structuredContent.model.path), expected $ExpectModelPath"; $in.Close(); exit 3 }
if ((Tool 'tekla_list_drawings' @{ types = @('cast_unit') }).structuredContent.total) { 'ABORT: the model already has cast unit drawings (Tekla refuses a second drawing of F1)'; $in.Close(); exit 3 }

$dp = Tool 'tekla_deploy_drawing_template' @{ mode = 'preview'; template = 'REBAR_sequence' }
$rows = @($dp.structuredContent.files)
"  deploy plan: " + (($rows | Group-Object action | ForEach-Object { "$($_.Name)=$($_.Count)" }) -join ', ')
$mosRow = $rows | Where-Object { $_.file -like '*MOS_marks.vi' }
Check ($rows.Count -eq 59 -and $mosRow) "deploy lists 59 files including MOS_marks.vi ($($mosRow.action))"
if (@($rows | Where-Object action -eq 'skip_different').Count) { "  warning: skip_different: " + (($rows | Where-Object action -eq 'skip_different').file -join ', ') }
if ($mosRow.action -eq 'copy') { $null = Do-Apply 'tekla_deploy_drawing_template' @{ template = 'REBAR_sequence' } 'deploy' }

$did = $null
try {
    $did = (Do-Apply 'tekla_create_drawing' @{ kind = 'cast_unit'; part_guid = $PartGuid } 'cast unit drawing').affected[0]
    $fv = Do-Apply 'tekla_create_drawing_view' @{ drawing_id = $did; kind = 'front'; insertion_point_mm = @(110, 150); scale = 25 } 'front view'
    $fk = @($fv.objects)[0].view_key
    $before = MarksOf $did $fk
    "  front view marks before: $($before.Count), with text $(@($before | Where-Object { $_.mark_text }).Count)"
    $sv = Do-Apply 'tekla_create_drawing_view' @{ drawing_id = $did; kind = 'section'; from_view_key = $fk; insertion_point_mm = @(300, 150); scale = 25
                                                   start_model_mm = @(6000, 0, 500); end_model_mm = @(6000, 0, -700); depth_up_mm = 600; depth_down_mm = 600; view_attributes = 'MOS_marks' } 'section with MOS_marks'
    $sk = @($sv.objects)[0].view_key
    Check (@($sv.objects)[0].scale -eq 25) "section created with MOS_marks keeps scale 25 (got $(@($sv.objects)[0].scale))"

    $mv = Do-Apply 'tekla_modify_drawing_view' @{ drawing_id = $did; view_keys = @($fk); set = @{ view_attributes = 'MOS_marks'; scale = 25 } } 'front view: MOS_marks + scale 25'
    $row = @($mv.objects)[0]
    Check ($row.view_key -eq $fk -and $row.scale -eq 25) "front view kept its origin and scale ($($row.view_key) 1:$($row.scale))"

    $c = (Tool 'tekla_check_drawing_marks' @{ drawing_id = $did }).structuredContent
    foreach ($v in $c.views) { "  check $($v.view_key): checked $($v.checked_objects), without mark $(@($v.without_mark).Count), only empty $(@($v.only_empty_marks).Count), several $(@($v.several_marks).Count)" }
    foreach ($vk in $fk, $sk) {
        $mk = MarksOf $did $vk
        "  $vk marks: " + (($mk | ForEach-Object { "'$($_.mark_text)' at [$($_.point_mm -join ', ')] known=$($_.position_known)" }) -join ' | ')
        $cv = $c.views | Where-Object view_key -eq $vk
        Check ($mk.Count -gt 0 -and @($mk | Where-Object { -not $_.mark_text }).Count -eq 0) "$vk`: $($mk.Count) mark(s), all with text"
        $noMark = @($cv.without_mark | Where-Object type -ne 'part')   # the F1 part has no part mark in these views
        Check ($cv -and $noMark.Count -eq 0 -and @($cv.only_empty_marks).Count -eq 0) "$vk`: every rebar object has a mark with text (without mark: $(($cv.without_mark | ForEach-Object type) -join ', '))"
        Check (@($mk | Where-Object { $_.mark_text -notmatch 'mm @ .* mm' }).Count -eq 0) "$vk`: mark text has the MOS form 'n - name d mm @ cc mm'"
    }
    $x = Tool 'tekla_export_drawings' @{ folder_name = ('mos_marks_' + (Get-Date -Format 'yyyyMMdd_HHmmss')); drawing_ids = @($did); format = 'png'; image_width_px = 2000; include_images = $false }
    "  export: " + ($x.structuredContent | ConvertTo-Json -Depth 4 -Compress).Substring(0, [Math]::Min(600, ($x.structuredContent | ConvertTo-Json -Depth 4 -Compress).Length))
}
catch { $fail.Add("stopped: $_") }
finally {
    if ($did) { $null = Do-Apply 'tekla_delete_drawings' @{ drawing_ids = @($did) } 'cleanup drawing' }
    $n = (Tool 'tekla_list_drawings' @{}).structuredContent.total
    Check ($n -eq 0) "cleanup: $n drawing(s) left"
    $in.Close(); $null = $p.WaitForExit(30000)
}
if ($fail.Count) { "FAILED ($($fail.Count)):"; $fail | ForEach-Object { "  - $_" }; exit 1 }
'MOS MARKS TEST PASSED'
