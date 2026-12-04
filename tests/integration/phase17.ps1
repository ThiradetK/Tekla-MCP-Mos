# Phase 17 integration test: drawing template deploy (T2), full view settings (T3), sequence drawing (T4),
# existing drawing check (T5). Without -Apply only previews and refusals run (nothing changes).
# -Apply WRITES into the open model copy: copies template files (never overwrites), creates test drawings of PartGuid's
# cast unit and deletes them again, and adds + deletes the view settings copy mcp_p17.vi* (to see whether an open model
# reads a new file). Never run it on SSMC_Tekla.
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\..\src\TeklaMcp\bin\Release\net48\TeklaMcp.exe'),
    [string]$ExpectModelPath = 'C:\TeklaStructuresModels\Rebar-from-MCP',
    [string]$PartGuid = '99f6f585-daf5-4e4c-a080-70142830bc8e',   # F1, rebar sets with REBAR_SEQ_NO 1 (2 sets) and 2 (2 sets)
    [switch]$Apply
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

# ---------- previews and refusals (no change) ----------
$dp = Tool 'tekla_deploy_drawing_template' @{ mode = 'preview'; template = 'REBAR_sequence' }
if ($dp.isError) { $fail.Add("deploy preview: $($dp.content[0].text)") } else {
    "  deploy plan: " + (($dp.structuredContent.files | Group-Object action | ForEach-Object { "$($_.Name)=$($_.Count)" }) -join ', ')
    if ($dp.structuredContent.files.Count -ne 56) { $fail.Add("deploy preview lists $($dp.structuredContent.files.Count) files, expected 56") }
}
Expect-Refused 'tekla_deploy_drawing_template' @{ mode = 'preview'; template = '..\x' } 'template name with a path'
Expect-Refused 'tekla_deploy_drawing_template' @{ mode = 'preview'; template = 'NoSuchTemplate' } 'unknown template'
Expect-Refused 'tekla_create_sequence_drawing' @{ mode = 'preview'; part_guid = $PartGuid; view_attributes_prefix = 'no_such_' } 'missing view settings files'
Expect-Refused 'tekla_create_sequence_drawing' @{ mode = 'preview'; part_guid = $PartGuid; steps = @(1, 2); positions_mm = @(,@(100, 100)) } 'positions count'
$sp = Tool 'tekla_create_sequence_drawing' @{ mode = 'preview'; part_guid = $PartGuid }
if ($sp.isError) { $fail.Add("sequence preview: $($sp.content[0].text)") } else {
    "  sequence steps: " + (($sp.structuredContent.steps | ForEach-Object { "$($_.view_settings) (model rebar objects <= step: $($_.model_rebar_objects_with_seq_up_to_step))" }) -join ', ')
    if (($sp.structuredContent.steps | ForEach-Object step) -join ',' -ne '1,2') { $fail.Add('default steps are not 1,2') }
}

if ($Apply) {
    $made = New-Object Collections.Generic.List[string]
    $before = @((Tool 'tekla_list_drawings' @{ types = @('cast_unit') }).structuredContent.items | ForEach-Object drawing_id)
    # T2
    $d = Do-Apply 'tekla_deploy_drawing_template' @{ template = 'REBAR_sequence' } 'deploy'
    if ($d) { "  copied: $($d.copied -join ', ')"; "  kept (different): $($d.skipped_different -join ', ')" }
    $d2 = Tool 'tekla_deploy_drawing_template' @{ mode = 'preview'; template = 'REBAR_sequence' }
    if ($d2.structuredContent.files | Where-Object action -eq 'copy') { $fail.Add('second deploy preview still has files to copy') }

    # T5: first drawing, then the same cast unit again
    $c1 = Do-Apply 'tekla_create_drawing' @{ kind = 'cast_unit'; part_guid = $PartGuid } 'create drawing'
    if ($c1) { $did = @($c1.affected)[0]; $made.Add($did); "  drawing $did" }
    $pv = Tool 'tekla_create_drawing' @{ mode = 'preview'; kind = 'cast_unit'; part_guid = $PartGuid }
    $ex = $pv.structuredContent.existing_drawings.PSObject.Properties | ForEach-Object { $_.Value } | ForEach-Object { $_.drawing_id }
    "  second preview existing_drawings: $($ex -join ', '); warnings: $($pv.structuredContent.warnings -join ' | ')"
    if ($ex -notcontains $did) { $fail.Add('second create preview does not list the first drawing') }
    $c2 = Tool 'tekla_create_drawing' @{ mode = 'apply'; kind = 'cast_unit'; part_guid = $PartGuid; confirm_token = $pv.structuredContent.confirm_token }
    if ($c2.isError) { "  second drawing of the same cast unit refused: $($c2.structuredContent.error.message)" }
    else { foreach ($x in $c2.structuredContent.affected) { $made.Add($x) }; "  second drawing of the same cast unit created: $($c2.structuredContent.affected -join ', ')" }

    if ($did) {
        # T3: create with step_1, then load step_2
        $v = Do-Apply 'tekla_create_drawing_view' @{ drawing_id = $did; kind = '3d'; insertion_point_mm = @(300, 200); view_attributes = 'step_1' } 'view step_1'
        if ($v) {
            Expect-Shown $v.objects[0] 2 'Red=2' 'step_1 view'
            $m = Do-Apply 'tekla_modify_drawing_view' @{ drawing_id = $did; view_keys = @($v.view_key); set = @{ view_attributes = 'step_2' } } 'load step_2'
            if ($m) { Expect-Shown $m.objects[0] 4 'Blue=2 Red=2' 'step_2 loaded' }
            # does the open model read a view settings file added now? (copy of step_1 under a new name)
            $attr = Join-Path $ExpectModelPath 'attributes'
            $copies = foreach ($ext in '.vi', '.vi.copt', '.vi.filter') { $t = Join-Path $attr "mcp_p17$ext"; if (Test-Path $t) { throw "$t exists" }; Copy-Item (Join-Path $attr "step_1$ext") $t; $t }
            try {
                $m2 = Do-Apply 'tekla_modify_drawing_view' @{ drawing_id = $did; view_keys = @($v.view_key); set = @{ view_attributes = 'mcp_p17' } } 'load new file mcp_p17'
                if ($m2) { Expect-Shown $m2.objects[0] 2 'Red=2' 'mcp_p17 (new file, model open)' }
            } finally { $copies | Remove-Item }
        }
    }

    # T4: refused while the cast unit has a drawing; created after the test drawings are deleted
    if ($did) { Expect-Refused 'tekla_create_sequence_drawing' @{ mode = 'preview'; part_guid = $PartGuid } 'sequence drawing while a drawing exists' }
    if ($made.Count -gt 0) { $null = Do-Apply 'tekla_delete_drawings' @{ drawing_ids = @($made) } 'delete test drawings'; $made.Clear() }
    $s = Do-Apply 'tekla_create_sequence_drawing' @{ part_guid = $PartGuid; scale = 15 } 'sequence drawing'
    if ($s -and $s.affected) {
        $made.Add(@($s.affected)[0])
        "  sequence drawing $(@($s.affected)[0]); removed default views: $(($s.removed_default_views | ForEach-Object view_key) -join ', ')"
        foreach ($row in $s.objects) { "  step $($row.step): $($row.view_key) 1:$($row.scale) name=$($row.name)" }
        Expect-Shown ($s.objects | Where-Object step -eq 1) 2 'Red=2' 'sequence step 1'
        Expect-Shown ($s.objects | Where-Object step -eq 2) 4 'Blue=2 Red=2' 'sequence step 2'
    }

    if ($made.Count -gt 0) { $null = Do-Apply 'tekla_delete_drawings' @{ drawing_ids = @($made) } 'delete test drawings' }
    $left = (Tool 'tekla_list_drawings' @{ types = @('cast_unit') }).structuredContent.items | Where-Object { $_.drawing_id -notin $before }
    if ($left) { $fail.Add("test drawings left: $($left.drawing_id -join ', ')") }
}

$in.Close(); $p.WaitForExit(10000) | Out-Null
if ($fail.Count -eq 0) { 'PASS' } else { 'FAIL:'; $fail | ForEach-Object { "  - $_" }; exit 1 }
