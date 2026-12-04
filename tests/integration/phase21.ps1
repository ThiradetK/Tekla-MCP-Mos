# Phase 21 integration test (speed-up report `รายงานปรับ Tekla MCP ให้ทำงานเร็วขึ้น.md`): view sizes + layout warnings (item 5),
# marks on every unmarked rebar object (item 2), empty marks, sequence colour check, footing rebar in several footings (item 4),
# drawing steps in tekla_batch_execute (items 3 + 1). Without -Apply only reads, previews and refusals run (nothing changes).
# -Apply WRITES into the open model copy: one batch makes a sequence drawing of PartGuid's cast unit with a front view, a section,
# dimensions and section marks (deleted again at the end unless -Keep), and two test footings MCP_P21_FOOTING at x 100.5 / 103.5 m get
# footing rebar in one call (deleted again). Never run it on SSMC_Tekla.
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\..\src\TeklaMcp\bin\Release\net48\TeklaMcp.exe'),
    [string]$ExpectModelPath = 'C:\TeklaStructuresModels\Rebar-from-MCP',
    [string]$PartGuid = '99f6f585-daf5-4e4c-a080-70142830bc8e',   # F1 1000 x 1500 x 800 at (6000, 0), z -500..300; rebar sets REBAR_SEQ_NO 1, 1, 2, 2
    [switch]$Apply,
    [switch]$Keep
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
function Expect-Refused($name, $arguments, $like, $label) {
    $r = Tool $name $arguments
    Check ($r.isError -and "$($r.structuredContent.error.message)" -like $like) "$label refused ($($r.structuredContent.error.message))"
}
function Do-Apply($name, $arguments, $label) {
    $a = @{} + $arguments; $a.mode = 'preview'
    $pv = Tool $name $a
    if ($pv.isError) { $fail.Add("$label preview: $($pv.content[0].text)"); return $null }
    foreach ($w in $pv.structuredContent.warnings) { "  warning: $w" }
    $a.mode = 'apply'; $a.confirm_token = $pv.structuredContent.confirm_token
    $ap = Tool $name $a
    if ($ap.isError) { $fail.Add("$label apply: $($ap.content[0].text)"); return $ap.structuredContent }
    if ($ap.structuredContent.verification -and -not $ap.structuredContent.verification.ok) { $fail.Add("$label read-back: " + (($ap.structuredContent.verification.mismatches) -join '; ')) }
    return $ap.structuredContent
}
function Layout($l) { "sizes_from: $($l.sizes_from); sheet $($l.sheet_mm -join ' x '); warnings: $(@($l.warnings).Count)" + (($l.warnings | ForEach-Object { "`n    - $_" }) -join '') }

$null = Rpc 'initialize' @{ protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{ name = 'phase21-test'; version = '1' } }
$in.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
$tools = (Rpc 'tools/list' @{}).result.tools
"  tools: $($tools.Count)"
$batchTools = ($tools | Where-Object name -eq 'tekla_batch_execute').inputSchema.properties.steps.items.properties.tool.enum
foreach ($n in 'tekla_create_sequence_drawing', 'tekla_create_drawing_view', 'tekla_add_drawing_dimensions', 'tekla_add_drawing_marks') { Check ($batchTools -contains $n) "batch accepts $n" }
Check (-not ($batchTools -contains 'tekla_delete_drawing_objects')) "batch does not accept tekla_delete_drawing_objects"
$st = Tool 'tekla_status' @{}
if ($st.structuredContent.model.path -ne $ExpectModelPath) { "ABORT: open model is $($st.structuredContent.model.path)"; $in.Close(); exit 3 }

# ---------- previews and refusals (no change) ----------
$fr = @{ grade = 'SD40'; size = '20'; cover_mm = 50; outer_direction = 'x'; spacing_mm = 175; hook_radius_mm = 40; modifier_inset_mm = 100 }
$pv = Tool 'tekla_create_footing_rebar' ($fr + @{ mode = 'preview'; father_part_guids = @($PartGuid, $PartGuid.ToUpper()) })
Check (-not $pv.isError -and @($pv.structuredContent.footings).Count -eq 1) "item 4: a GUID given twice (other case) counts once ($(@($pv.structuredContent.footings).Count) footing(s))"
Expect-Refused 'tekla_create_footing_rebar' ($fr + @{ mode = 'preview'; father_part_guid = $PartGuid; father_part_guids = @($PartGuid) }) '*not both*' 'item 4: father_part_guid with father_part_guids'
Expect-Refused 'tekla_create_footing_rebar' ($fr + @{ mode = 'preview'; father_part_guids = @() }) '*1-50*' 'item 4: empty father_part_guids'
Expect-Refused 'tekla_create_footing_rebar' ($fr + @{ mode = 'preview'; father_part_guids = @($PartGuid, '00000000-0000-0000-0000-000000000001') }) '*footing 00000000-0000-0000-0000-000000000001*Nothing was created*' 'item 4: one unknown footing'
$dp = Tool 'tekla_deploy_drawing_template' @{ mode = 'preview'; template = 'REBAR_sequence' }
$copy = @($dp.structuredContent.files | Where-Object action -eq 'copy').Count
Check ((@($dp.structuredContent.warnings) -match 'Reopen the model').Count -eq [int]($copy -gt 0)) "deploy preview: reopen warning only when files are copied ($copy to copy)"

if ($Apply) {
    if ((Tool 'tekla_list_drawings' @{ types = @('cast_unit') }).structuredContent.total) { $fail.Add('the model already has cast unit drawings: stopped (the test needs a cast unit without a drawing)'); $in.Close(); $fail; exit 1 }
    $did = $null
    try {
        # ---------- items 3 + 1: one batch = sequence drawing, front view, section, dimensions, section marks ----------
        $steps = @(
            @{ tool = 'tekla_create_sequence_drawing'; args = @{ part_guid = $PartGuid; scale = 20; positions_mm = @(@(70, 215), @(205, 215)) } },
            @{ tool = 'tekla_create_drawing_view'; args = @{ drawing_id = '{{step1.drawing_id}}'; kind = 'front'; insertion_point_mm = @(80, 80); scale = 15 } },
            @{ tool = 'tekla_create_drawing_view'; args = @{ drawing_id = '{{step1.drawing_id}}'; kind = 'section'; from_view_key = '{{step2.view_key}}'; insertion_point_mm = @(260, 80)
                                                         start_model_mm = @(6000, 0, 500); end_model_mm = @(6000, 0, -700); depth_up_mm = 600; depth_down_mm = 600 } },
            @{ tool = 'tekla_add_drawing_dimensions'; args = @{ drawing_id = '{{step1.drawing_id}}'; view_key = '{{step2.view_key}}'; points_model_mm = @(@(5500, -750, -500), @(6500, 750, -500)); direction_model = @(0, 0, -1); distance_mm = 150 } },
            @{ tool = 'tekla_add_drawing_dimensions'; args = @{ drawing_id = '{{step1.drawing_id}}'; view_key = '{{step2.view_key}}'; points_model_mm = @(@(5500, -750, -500), @(5500, -750, 300)); direction_model = @(-1, 0, 0); distance_mm = 150 } },
            @{ tool = 'tekla_add_drawing_marks'; args = @{ drawing_id = '{{step1.drawing_id}}'; view_key = '{{step3.view_key}}'; unmarked_rebar = $true } }
        )
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $b = Do-Apply 'tekla_batch_execute' @{ steps = $steps } 'batch sequence + front + section + dimensions + marks'
        "  batch took $($sw.ElapsedMilliseconds) ms (preview + apply)"
        foreach ($s in $b.steps) { "  step $($s.step) $($s.tool): $($s.summary)" }
        $o6 = (Tool 'tekla_get_drawing_objects' @{ drawing_id = (@($b.steps)[0].affected[0]); types = @('mark'); view_key = 'SectionView@260,80' }).structuredContent
        foreach ($mk in $o6.items) { "  section mark at [$($mk.point_mm -join ', ')] leader [$($mk.leader_point_mm -join ', ')] '$($mk.mark_text)'" }
        Check ($b.completed_steps -eq 6) "batch completed 6 of 6 steps (got $($b.completed_steps))"
        $did = @($b.steps)[0].affected[0]
        if (-not $did) { $did = (Tool 'tekla_list_drawings' @{ types = @('cast_unit') }).structuredContent.items[0].drawing_id }
        "  drawing $did"

        # ---------- item 5 ----------
        $o = (Tool 'tekla_get_drawing_objects' @{ drawing_id = $did; types = @('rebar', 'mark'); limit = 500 }).structuredContent
        "  layout: " + (Layout $o.layout)
        foreach ($v in $o.views) { "  view $($v.view_key) 1:$($v.scale) $($v.width_mm) x $($v.height_mm) frame [$($v.frame_mm -join ', ')] extent x [$($v.extent_mm.x -join ', ')] y [$($v.extent_mm.y -join ', ')] rebar $($v.rebar_shown.objects)" }
        Check (@($o.views | Where-Object { -not ($_.width_mm -gt 0) }).Count -eq 0) "item 5: every view has a real width (closed drawing opened for reading)"
        Check ($o.layout.sheet_mm.Count -eq 2) "item 5: layout has the sheet size"
        $g = (Tool 'tekla_get_drawing' @{ drawing_id = $did }).structuredContent
        Check (@($g.views | Where-Object { $_.width_mm -gt 0 }).Count -eq @($g.views).Count -and $g.layout) "item 5: tekla_get_drawing views have sizes and layout"
        $rebarRows = @($o.items | Where-Object type -eq 'rebar')
        Check (@($rebarRows | Where-Object { -not $_.model_guid }).Count -eq 0) "item 2: every rebar row has a model_guid ($($rebarRows.Count) rows)"
        Check (@($o.items | Where-Object { $_.type -eq 'mark' -and $_.empty }).Count -gt 0) "empty marks are flagged ($(@($o.items | Where-Object { $_.type -eq 'mark' -and $_.empty }).Count))"

        # ---------- sequence colours (step 1 of the batch) ----------
        $c = (Tool 'tekla_check_drawing_marks' @{ drawing_id = $did }).structuredContent
        "  check marks counts: $($c.counts | ConvertTo-Json -Compress)"
        foreach ($v in $c.views) { "  $($v.view_key): checked $($v.checked_objects), without mark $(@($v.without_mark).Count), only empty $(@($v.only_empty_marks).Count), several $(@($v.several_marks).Count)" }
        $sec = $c.views | Where-Object { $_.view_key -like 'Section*' }
        Check ($sec -and @($sec.without_mark | Where-Object type -eq 'rebar').Count -eq 0) "item 2: the section view has no rebar without a mark after the batch"
        Check ($c.counts.only_empty_marks -ge 2) "empty marks: step_2 view's earlier-step bars are only_empty_marks, not marked (got $($c.counts.only_empty_marks))"

        # ---------- item 2 on its own: front view ----------
        $front = ($o.views | Where-Object view_type -eq 'FrontView').view_key
        # Tekla's own rebar marks of a front view are empty (no text): left alone by default, marked with mark_empty_marked
        Expect-Refused 'tekla_add_drawing_marks' @{ mode = 'preview'; drawing_id = $did; view_key = $front; unmarked_rebar = $true } '*only empty marks*' 'front view: rebar with only empty marks left alone'
        $m = Do-Apply 'tekla_add_drawing_marks' @{ drawing_id = $did; view_key = $front; unmarked_rebar = $true; mark_empty_marked = $true; mark_side = 'right'; mark_gap_mm = 5 } 'item 2: front view marks (mark_empty_marked)'
        if ($m) { "  $($m.summary)"; foreach ($w in $m.warnings) { "  warning: $w" } }
        $c2 = (Tool 'tekla_check_drawing_marks' @{ drawing_id = $did }).structuredContent
        $fv = $c2.views | Where-Object { $_.view_key -eq $front }
        Check ($m.objects.Count -eq 4 -and @($fv.only_empty_marks).Count -eq 0 -and @($fv.without_mark | Where-Object type -eq 'rebar').Count -eq 0) "item 2: front view: 4 marks added, no rebar without a visible mark (got $($m.objects.Count))"
        Expect-Refused 'tekla_add_drawing_dimensions' @{ mode = 'preview'; drawing_id = $did; view_key = $front; points_model_mm = @(@(5500, -750, -500), @(6500, 750, -500)); direction = @(0, -1); distance_mm = 150 } '*parallel*' 'dimension direction along its points'
        Expect-Refused 'tekla_add_drawing_marks' @{ mode = 'preview'; drawing_id = $did; view_key = $front; unmarked_rebar = $true; insertion_point_mm = @(1, 1) } '*together*' 'marks: only one of the two points'

        # ---------- modify view: layout in the result ----------
        $mv = Do-Apply 'tekla_modify_drawing_view' @{ drawing_id = $did; view_keys = @($front); set = @{ move_mm = @(0, 5) } } 'move front view'
        if ($mv) { "  modify view layout: " + (Layout $mv.layout); Check ($mv.layout.frames) "modify view result has layout frames" }

        # ---------- picture for an eye check ----------
        $root = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'TeklaMcp\exports'
        $x = Tool 'tekla_export_drawings' @{ folder_name = ('phase21_' + (Get-Date -Format 'yyyyMMdd_HHmmss')); drawing_ids = @($did); format = 'png'; image_width_px = 2000; include_images = $false }
        "  png: $($x.structuredContent.png_files -join ', ')$($x.structuredContent.error.message)"
    }
    finally {
        if ($did -and -not $Keep) { $null = Do-Apply 'tekla_delete_drawings' @{ drawing_ids = @($did) } 'cleanup drawing' }
        elseif ($did) { "  kept drawing $did" }
    }

    # ---------- item 4: two footings in one call ----------
    $box = @{ min = @(99900, -900, -600); max = @(104100, 900, 400) }
    $old = @((Tool 'tekla_find_objects' @{ bbox = $box; name = 'MCP_P21_FOOTING' }).structuredContent.items | ForEach-Object { $_.guid })
    if ($old.Count) { $null = Do-Apply 'tekla_delete_objects' @{ guids = $old } 'old test footings' }
    if ((Tool 'tekla_find_objects' @{ bbox = $box }).structuredContent.total) { $fail.Add('other objects in the test box: item 4 skipped') }
    else {
        $fg = @()
        try {
            foreach ($x0 in 100500, 103500) {
                $c3 = Do-Apply 'tekla_create_column' @{ base_mm = @($x0, 0, -500); height_mm = 800; size_x_mm = 1000; size_y_mm = 1500; material = 'C40'; name = 'MCP_P21_FOOTING' } "footing at x $x0"
                if ($c3) { $fg += $c3.affected[0] }
            }
            $sw = [Diagnostics.Stopwatch]::StartNew()
            $r = Do-Apply 'tekla_create_footing_rebar' ($fr + @{ father_part_guids = $fg }) 'item 4: footing rebar in 2 footings'
            "  took $($sw.ElapsedMilliseconds) ms: $($r.summary)"
            Check ($r.affected.Count -eq 24 -and @($r.footings | Where-Object ok).Count -eq 2 -and @($r.not_done | Where-Object { $_ }).Count -eq 0) "item 4: 2 footings x 12 objects (got $($r.affected.Count), footings ok $(@($r.footings | Where-Object ok).Count))"
            Check (@($r.objects | Where-Object { -not $_.father_part_guid }).Count -eq 0) "item 4: every object row names its footing"
        }
        finally { if ($fg.Count) { $null = Do-Apply 'tekla_delete_objects' @{ guids = $fg } 'cleanup footings' } }
        $left = (Tool 'tekla_find_objects' @{ bbox = $box }).structuredContent.total
        Check ($left -eq 0) "cleanup: $left object(s) left in the test box"
    }
    $n = (Tool 'tekla_list_drawings' @{ types = @('cast_unit') }).structuredContent.total
    if (-not $Keep) { Check ($n -eq 0) "cleanup: $n cast unit drawing(s) left" }
}

$in.Close(); $p.WaitForExit(10000) | Out-Null
if ($fail.Count) { "FAILED ($($fail.Count)):"; $fail | ForEach-Object { "  - $_" }; exit 1 } else { 'PASSED' }
