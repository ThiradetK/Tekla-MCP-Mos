# Phase 14 integration test (preview only; nothing changes): drawing objects, mark check, and refusals of the
# view / dimension / mark / object / arrange tools on an existing cast unit drawing of SSMC_Tekla.
# The apply steps are run through the MCP tools with the user's permission (see the phase report).
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\..\src\TeklaMcp\bin\Release\net48\TeklaMcp.exe'),
    [string]$ExpectModelPath = 'C:\TeklaStructuresModels\SSMC_Tekla',
    [string]$Mark = '*'   # drawing mark filter
)
$ErrorActionPreference = 'Stop'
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
function Expect-Refused($name, $arguments, $label) {
    $r = Tool $name $arguments
    if (-not $r.isError) { $fail.Add("$label was accepted") } else { "  $label -> refused: $($r.structuredContent.error.message)" }
}

function Expect-Preview($name, $arguments, $label) {
    # a valid request must pass the safety gate too (a DESTRUCTIVE preview needs its object list)
    $r = Tool $name (@{ mode = 'preview' } + $arguments)
    if ($r.isError -or -not $r.structuredContent.confirm_token) { $fail.Add("$label preview: $($r.content[0].text)") } else { "  $label -> preview ok" }
}

$null = Rpc 'initialize' @{ protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{ name = 'phase14-test'; version = '1' } }
$in.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
$st = Tool 'tekla_status' @{}
if ($st.structuredContent.model.path -ne $ExpectModelPath) { "ABORT: open model is $($st.structuredContent.model.path)"; $in.Close(); exit 3 }

$dl = (Tool 'tekla_list_drawings' @{ types = @('cast_unit'); mark = $Mark; limit = 1 }).structuredContent
if ($dl.total -eq 0) { $fail.Add('no cast unit drawing in the model') } else {
    $did = $dl.items[0].drawing_id
    $ob = Tool 'tekla_get_drawing_objects' @{ drawing_id = $did; limit = 500 }
    if ($ob.isError) { $fail.Add("drawing objects: $($ob.content[0].text)") } else {
        $o = $ob.structuredContent
        "  $did : views " + (($o.views | ForEach-Object { "$($_.view_key) 1:$($_.scale)" }) -join ', ')
        "  objects by type: " + (($o.items | Group-Object type | ForEach-Object { "$($_.Name)=$($_.Count)" }) -join ', ')
        $part = $o.items | Where-Object { $_.type -eq 'part' } | Select-Object -First 1
        if ($part -and -not $part.model_guid) { $fail.Add('part drawing object without model_guid') }
        $view = $o.views[0].view_key
        $ck = Tool 'tekla_check_drawing_marks' @{ drawing_id = $did }
        if ($ck.isError) { $fail.Add("check marks: $($ck.content[0].text)") } else { "  check: " + ($ck.structuredContent.counts | ConvertTo-Json -Compress) }
        Expect-Refused 'tekla_create_drawing_view' @{ mode = 'preview'; drawing_id = $did; kind = 'front'; insertion_point_mm = @(100, 100); scale = -5 } 'negative scale'
        Expect-Refused 'tekla_create_drawing_view' @{ mode = 'preview'; drawing_id = $did; kind = 'section'; insertion_point_mm = @(100, 100); from_view_key = 'NoSuchView@0,0'; start_mm = @(0, 0); end_mm = @(0, 100); depth_up_mm = 100; depth_down_mm = 100 } 'unknown view key'
        $v3d = $o.views | Where-Object { $_.view_type -eq '3DView' } | Select-Object -First 1
        if ($v3d) { Expect-Refused 'tekla_create_drawing_view' @{ mode = 'preview'; drawing_id = $did; kind = 'section'; insertion_point_mm = @(100, 100); from_view_key = $v3d.view_key; start_mm = @(0, 0); end_mm = @(0, 100); depth_up_mm = 100; depth_down_mm = 100 } 'section from a 3D view' }
        Expect-Refused 'tekla_modify_drawing_view' @{ mode = 'preview'; drawing_id = $did; view_keys = @($view) } 'view modify without set or delete'
        Expect-Refused 'tekla_add_drawing_dimensions' @{ mode = 'preview'; drawing_id = $did; view_key = $view; points_mm = @(,@(0, 0)); direction = @(0, -1); distance_mm = 100 } 'dimension with one point'
        Expect-Refused 'tekla_add_drawing_marks' @{ mode = 'preview'; drawing_id = $did; view_key = $view; insertion_point_mm = @(0, 0); leader_point_mm = @(0, 0) } 'marks without targets'
        if ($part) { Expect-Refused 'tekla_delete_drawing_objects' @{ mode = 'preview'; drawing_id = $did; object_ids = @($part.object_id) } 'delete a part drawing object' }
        # marks: counted per view, so no object can have more marks than its view has
        foreach ($v in $o.views) {
            $inView = @($o.items | Where-Object { $_.object_id.StartsWith($v.view_key + '/') })
            $n = @($inView | Where-Object { $_.type -in 'mark', 'mark_set' }).Count
            foreach ($x in $inView | Where-Object { $_.type -in 'part', 'rebar' }) { if ($x.marks -gt $n) { $fail.Add("$($x.object_id) reports $($x.marks) marks, its view has $n") } }
        }
        "  marks: " + @($o.items | Where-Object { $_.type -eq 'mark' }).Count + ", position known: " + @($o.items | Where-Object { $_.type -eq 'mark' -and $_.position_known }).Count + ", unique id: " + @($o.items | Where-Object { $_.type -eq 'mark' } | Group-Object { $_.object_id -replace '#.*$', '' } | Where-Object Count -eq 1).Count
        $unknown = $o.items | Where-Object { $_.type -eq 'mark' -and -not $_.position_known } | Select-Object -First 1
        if ($unknown) { Expect-Refused 'tekla_delete_drawing_objects' @{ mode = 'preview'; drawing_id = $did; object_ids = @($unknown.object_id) } 'delete a mark without a known position' }
        $dup = $o.items | Where-Object { $_.type -eq 'mark' -and $_.object_id -match '#' } | Select-Object -First 1
        if ($dup) {
            Expect-Refused 'tekla_delete_drawing_objects' @{ mode = 'preview'; drawing_id = $did; object_ids = @($dup.object_id) } 'delete by an id with #n'
            Expect-Refused 'tekla_delete_drawing_objects' @{ mode = 'preview'; drawing_id = $did; object_ids = @($dup.object_id -replace '#.*$', '') } 'delete by the first of several equal ids'
        }
        $dim = $o.items | Where-Object { $_.type -eq 'dimension' -and $_.object_id -notmatch '#' } | Select-Object -First 1
        if ($dim) {
            Expect-Refused 'tekla_modify_drawing_objects' @{ mode = 'preview'; drawing_id = $did; object_ids = @($dim.object_id); set = @{ text = 'x' } } 'text on a dimension'
            Expect-Preview 'tekla_modify_drawing_objects' @{ drawing_id = $did; object_ids = @($dim.object_id); set = @{ distance_mm = 100 } } 'dimension distance'
            Expect-Preview 'tekla_delete_drawing_objects' @{ drawing_id = $did; object_ids = @($dim.object_id) } 'delete dimension'
        }
        Expect-Preview 'tekla_create_drawing_view' @{ drawing_id = $did; kind = 'front'; insertion_point_mm = @(60, 100); scale = 25 } 'front view'
        Expect-Preview 'tekla_modify_drawing_view' @{ drawing_id = $did; view_keys = @($view); set = @{ move_mm = @(10, 0); scale = 20 } } 'move and scale view'
        Expect-Preview 'tekla_modify_drawing_view' @{ drawing_id = $did; view_keys = @($view); delete = $true } 'delete view'
        Expect-Preview 'tekla_add_drawing_dimensions' @{ drawing_id = $did; view_key = $view; points_mm = @(@(0, 0), @(1000, 0)); direction = @(0, -1); distance_mm = 100 } 'dimension'
        Expect-Preview 'tekla_arrange_drawing' @{ drawing_id = $did } 'arrange'
    }
}
$in.Close(); $null = $p.WaitForExit(10000)
""
if ($fail.Count) { "FAILED ($($fail.Count)):"; $fail | ForEach-Object { "  - $_" }; exit 1 }
"PHASE 14 PREVIEW TEST PASSED"
