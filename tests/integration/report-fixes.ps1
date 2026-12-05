# Fixes from the Tekla MCP 0.4.2 test report (`Tekla MCP report.md`, 2026-12-04): M-01 (uda on rebar sets), M-06 (bbox mode inside),
# M-08 (not-found text), D-07 (GA views), D-08 / D-09 (layout read inside the edit, no drawing left open, the right drawing read),
# D-10 (moved mark found again), D-13 (mark attributes checked in the preview).
# WRITES into the open model copy: a test footing MCP_RF_FOOTING at x 100.5 m with one rebar set (deleted again), a cast unit drawing of
# PartGuid with a front view and marks, and a GA drawing (both deleted again). Never run it on SSMC_Tekla.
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
function Preview($name, $arguments) { $a = @{} + $arguments; $a.mode = 'preview'; Tool $name $a }
function Apply-Token($name, $arguments, $pv) { $a = @{} + $arguments; $a.mode = 'apply'; $a.confirm_token = $pv.structuredContent.confirm_token; Tool $name $a }
function Do-Apply($name, $arguments, $label) {
    $pv = Preview $name $arguments
    if ($pv.isError) { $fail.Add("$label preview: $($pv.content[0].text)"); return $null }
    $ap = Apply-Token $name $arguments $pv
    if ($ap.isError) { $fail.Add("$label apply: $($ap.content[0].text)"); return $null }
    if ($ap.structuredContent.verification -and -not $ap.structuredContent.verification.ok) { $fail.Add("$label read-back: " + (($ap.structuredContent.verification.mismatches) -join '; ')) }
    return $ap.structuredContent
}
function NoneOpen($label) {
    $open = @((Tool 'tekla_list_drawings' @{}).structuredContent.items | Where-Object is_open)
    Check ($open.Count -eq 0) "$label`: no drawing open ($(($open.drawing_id) -join ', '))"
}

$null = Rpc 'initialize' @{ protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{ name = 'report-fixes'; version = '1' } }
$in.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
$st = Tool 'tekla_status' @{}
"  server $($st.structuredContent.server.version) at $Exe"
if ($st.structuredContent.model.path -ne $ExpectModelPath) { "ABORT: open model is $($st.structuredContent.model.path), expected $ExpectModelPath"; $in.Close(); exit 3 }
NoneOpen 'start'
$box = @{ min = @(99900, -900, -600); max = @(101100, 900, 400) }
if ((Tool 'tekla_find_objects' @{ bbox = $box; types = @('part', 'rebar_set', 'rebar') }).structuredContent.total) { 'ABORT: objects in the test box'; $in.Close(); exit 3 }
$before = @((Tool 'tekla_list_drawings' @{}).structuredContent.items | ForEach-Object drawing_id)
if ((Tool 'tekla_list_drawings' @{ types = @('cast_unit') }).structuredContent.total) { 'ABORT: the model already has cast unit drawings (Tekla refuses a second drawing of F1)'; $in.Close(); exit 3 }

$foot = $null; $cu = $null; $ga = $null
try {
    # ---------- M-01: uda on a rebar set; M-06: bbox mode; ----------
    $foot = (Do-Apply 'tekla_create_column' @{ base_mm = @(100500, 0, -500); height_mm = 800; size_x_mm = 1000; size_y_mm = 1500; material = 'C40'; name = 'MCP_RF_FOOTING' } 'footing').affected[0]
    $set = @{ father_part_guid = $foot; grade = 'SD40'; size = '20'; name = 'RF_UDA'; end_cover = @{ start_mm = 50; end_mm = 50 }
              leg_faces = @(@{ contour_mm = @(@(100000, -750, -500), @(101000, -750, -500), @(101000, 750, -500), @(100000, 750, -500)); cover_mm = 50 })
              guidelines = @(@{ curve_mm = @(@(100000, -750, -500), @(100000, 750, -500)); start_offset_mm = 61; end_offset_mm = 61; zones = @(@{ spacing_mm = 175; spacing_type = 'target'; length = 100; length_type = 'relative' }) }) }
    $r = Preview 'tekla_create_rebar' ($set + @{ uda = @(@{ name = 'REBAR_SEQ_NO'; value = 'three'; type = 'integer' }) })
    Check ($r.isError -and $r.structuredContent.error.code -eq 'invalid_arguments') "M-01: a bad integer uda is refused in the preview ($($r.structuredContent.error.message))"
    $s = Do-Apply 'tekla_create_rebar' ($set + @{ uda = @(@{ name = 'REBAR_SEQ_NO'; value = '3'; type = 'integer' }) }) 'M-01 set with uda'
    Check ($s -and $s.verification.ok) "M-01: set applied, read-back ok ($($s.summary))"
    $sg = $s.affected | Select-Object -First 1
    $f = (Tool 'tekla_find_objects' @{ bbox = $box; types = @('rebar_set'); uda = @(@{ name = 'REBAR_SEQ_NO'; value = '3' }) }).structuredContent
    Check ($f.total -eq 1) "M-01: separate read finds 1 set with REBAR_SEQ_NO 3 (found $($f.total))"
    $bars = (Tool 'tekla_find_objects' @{ bbox = $box; types = @('rebar'); uda = @(@{ name = 'REBAR_SEQ_NO'; value = '3' }) }).structuredContent.total
    $all = (Tool 'tekla_find_objects' @{ bbox = $box; types = @('rebar') }).structuredContent.total
    "  info: $bars of $all bar(s) of the set read REBAR_SEQ_NO 3"
    $rp = (Tool 'tekla_get_report_properties' @{ guids = @($sg); names = @('REBAR_SEQ_NO') }).structuredContent
    "  info: report property REBAR_SEQ_NO of the set: $($rp | ConvertTo-Json -Depth 6 -Compress)"

    $tight = @{ min = @(99990, -760, -510); max = @(101010, 760, 310) }
    $half = @{ min = @(99900, -900, -600); max = @(100500, 900, 400) }
    $n1 = (Tool 'tekla_find_objects' @{ bbox = ($tight + @{ mode = 'inside' }); types = @('part', 'rebar_set') }).structuredContent.total
    $n2 = (Tool 'tekla_find_objects' @{ bbox = ($half + @{ mode = 'inside' }); types = @('part', 'rebar_set') }).structuredContent.total
    $n3 = (Tool 'tekla_find_objects' @{ bbox = $half; types = @('part', 'rebar_set') }).structuredContent.total
    Check ($n1 -eq 2 -and $n2 -eq 0 -and $n3 -eq 2) "M-06: inside the footing box 2, inside half the footing 0, intersects half 2 (got $n1, $n2, $n3)"

    # ---------- drawings: D-07, D-08, D-09, D-10, D-13 ----------
    $cu = (Do-Apply 'tekla_create_drawing' @{ kind = 'cast_unit'; part_guid = $PartGuid } 'cast unit drawing').affected[0]
    $ga = (Do-Apply 'tekla_create_drawing' @{ kind = 'ga'; name = 'MCP_RF_GA' } 'GA drawing').affected[0]
    "  drawings: $cu, $ga"
    NoneOpen 'after create'
    $r = Preview 'tekla_create_drawing_view' @{ drawing_id = $ga; kind = 'top'; insertion_point_mm = @(120, 160); scale = 50 }
    Check ($r.isError -and "$($r.structuredContent.error.message)" -like '*GA drawing*') "D-07: top view in a GA refused in the preview"

    $v = Do-Apply 'tekla_create_drawing_view' @{ drawing_id = $cu; kind = 'front'; insertion_point_mm = @(120, 150); scale = 25 } 'front view'
    $fk = @($v.objects)[0].view_key
    $l = $v.layout
    Check ($l.sizes_from -like '*for this change*' -and $l.drawing_read -eq $cu -and $l.frames.$fk) "D-08: layout read inside the edit ($($l.sizes_from); drawing_read $($l.drawing_read); frame of $fk $($l.frames.$fk -join ', '))"
    NoneOpen 'after create view'
    foreach ($i in 1..2) {
        foreach ($d in $cu, $ga) {
            $g = (Tool 'tekla_get_drawing' @{ drawing_id = $d }).structuredContent
            Check ($g.layout.drawing_read -eq $d) "D-09: get_drawing $d read its own layout (drawing_read $($g.layout.drawing_read))"
            if ($d -eq $cu -and $i -eq 1) {
                $sep = $g.layout.frames.$fk
                $diff = if ($sep) { ((0..3) | ForEach-Object { [math]::Abs([double]$sep[$_] - [double]$l.frames.$fk[$_]) } | Measure-Object -Maximum).Maximum } else { 999 }
                Check ($diff -lt 1) "D-09: frame of $fk from the edit equals a separate read (max diff $diff mm; $($sep -join ', '))"
            }
        }
    }
    NoneOpen 'after reads'

    $marks = @{ drawing_id = $cu; view_key = $fk; unmarked_rebar = $true; mark_empty_marked = $true }
    $r = Preview 'tekla_add_drawing_marks' ($marks + @{ attributes = 'MCP_NO_SUCH_MARK' })
    Check ($r.isError -and "$($r.structuredContent.error.message)" -like '*LoadAttributes returned false*') "D-13: unknown mark attributes refused in the preview ($($r.structuredContent.error.message))"
    $r = Preview 'tekla_add_drawing_marks' ($marks + @{ attributes = 'MOS' })
    "  info: MOS preview in this model: isError=$($r.isError) $($r.structuredContent.error.message)"
    NoneOpen 'after mark previews'
    $mk = Do-Apply 'tekla_add_drawing_marks' ($marks + @{ attributes = 'standard' }) 'D-13: marks with standard'
    Check ($mk -and $mk.verification.ok -and @($mk.objects).Count -gt 0) "D-13: marks with 'standard' applied ($($mk.summary))"
    "  layout after marks: $($mk.layout.sizes_from)"
    NoneOpen 'after marks'

    if ($mk -and @($mk.objects).Count) {
        $mid = @($mk.objects)[0].object_id
        $mv = @{ drawing_id = $cu; object_ids = @($mid); set = @{ move_mm = @(-1900, 0) } }
        $pv = Preview 'tekla_modify_drawing_objects' $mv
        $ap = if (-not $pv.isError) { Apply-Token 'tekla_modify_drawing_objects' $mv $pv } else { $pv }
        $sc = $ap.structuredContent
        "  D-10 move of $mid by [-1900, 0]: ok=$($sc.verification.ok) $(($sc.verification.mismatches) -join '; ')"
        $newKey = if ($sc.verification.ok) { @($sc.objects)[0].object_id } else { [regex]::Match((($sc.verification.mismatches) -join ' '), 'placed it at (\S+?) \(').Groups[1].Value }
        $o = (Tool 'tekla_get_drawing_objects' @{ drawing_id = $cu; view_key = $fk; types = @('mark'); limit = 500 }).structuredContent
        Check (-not $ap.isError -and $newKey -and @($o.items | Where-Object object_id -eq $newKey).Count -eq 1) "D-10: the moved mark is where the result says ($newKey)"
        NoneOpen 'after move'
    }

    $before2 = (Tool 'tekla_get_drawing' @{ drawing_id = $cu }).structuredContent.views | Where-Object view_key -eq $fk
    $vs = @{ drawing_id = $cu; view_keys = @($fk); set = @{ view_attributes = 'MCP_NO_SUCH_SETTINGS' } }
    $pv = Preview 'tekla_modify_drawing_view' $vs
    if ($pv.isError) { "  info: missing view settings refused in the preview: $($pv.structuredContent.error.message)" }
    else {
        $ap = Apply-Token 'tekla_modify_drawing_view' $vs $pv
        "  D-08 error path: isError=$($ap.isError) $($ap.structuredContent.error.message) $($ap.structuredContent.summary)"
        NoneOpen 'after the failed view settings load'
        $after2 = (Tool 'tekla_get_drawing' @{ drawing_id = $cu }).structuredContent.views | Where-Object view_key -eq $fk
        if ($ap.isError) { Check ($after2 -and $after2.scale -eq $before2.scale) "D-08: the view is unchanged after the failed edit (scale $($before2.scale) -> $($after2.scale))" }
        else { "  info: Tekla loaded the missing settings without an error (scale $($before2.scale) -> $($after2.scale)); the error path was not reached" }
    }
}
catch { $fail.Add("stopped: $_") }
finally {
    $dl = @($cu, $ga | Where-Object { $_ })
    if ($dl.Count) { $null = Do-Apply 'tekla_delete_drawings' @{ drawing_ids = $dl } 'cleanup drawings' }
    if ($foot) {
        $null = Do-Apply 'tekla_delete_objects' @{ guids = @($foot) } 'cleanup footing'
        $r = Preview 'tekla_delete_objects' @{ guids = @($foot) }
        Check ($r.isError -and "$($r.structuredContent.error.message)" -like '*deleted already, or a wrong GUID*') "M-08: deleted GUID message ($($r.structuredContent.error.message))"
    }
    $left = (Tool 'tekla_find_objects' @{ bbox = $box; types = @('part', 'rebar_set', 'rebar') }).structuredContent.total
    Check ($left -eq 0) "cleanup: $left object(s) left in the test box"
    $now = @((Tool 'tekla_list_drawings' @{}).structuredContent.items | ForEach-Object drawing_id)
    Check (-not (Compare-Object $before $now)) "cleanup: drawings as before ($($now.Count))"
    NoneOpen 'end'
    $in.Close(); $null = $p.WaitForExit(30000)
}
if ($fail.Count) { "FAILED ($($fail.Count)):"; $fail | ForEach-Object { "  - $_" }; exit 1 }
'REPORT FIXES TEST PASSED'
