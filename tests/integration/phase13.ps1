# Phase 13 integration test: component catalog, create/get component (connection + detail), unsolvable component,
# component attributes / bolt / weld modify, delete preview with component children, batch with {{stepN.guid}}.
# Default: preview only (the model is not changed) + refusal checks.
# -Apply:  creates MCP_TEST_C* objects at x >= 120000 mm, checks read-back, then deletes everything it created.
#          Run -Apply only with the user's explicit permission.
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\..\src\TeklaMcp\bin\Release\net48\TeklaMcp.exe'),
    [string]$ExpectModelPath = 'C:\TeklaStructuresModels\SSMC_Tekla',
    [switch]$Apply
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
    Write-Host ("{0,-28} {1,-8} {2,6} ms  {3}" -f $name, $arguments.mode, $sw.ElapsedMilliseconds, ($r.result.content[0].text -split "`n")[0])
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
    $a.mode = 'apply'; $a.confirm_token = $pv.structuredContent.confirm_token
    $ap = Tool $name $a
    if ($ap.isError) { $fail.Add("$label apply: $($ap.content[0].text)"); return $ap.structuredContent }
    if (-not $ap.structuredContent.verification.ok) { $msg = ($ap.structuredContent.verification.mismatches) -join '; '; $fail.Add("$label read-back: $msg"); "  MISMATCH: $msg" }
    return $ap.structuredContent
}
function With($a, $b) { $c = @{} + $a; foreach ($k in $b.Keys) { $c[$k] = $b[$k] }; return $c }
$area = @{ min = @(119000, -2000, -1000); max = @(131000, 5000, 6000) }
$steel = @{ profile = 'WF400X200X8X13'; material = 'SS400' }

$null = Rpc 'initialize' @{ protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{ name = 'phase13-test'; version = '1' } }
$in.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
$st = Tool 'tekla_status' @{}
if ($st.structuredContent.model.path -ne $ExpectModelPath) { "ABORT: open model is $($st.structuredContent.model.path)"; $in.Close(); exit 3 }
"MODE: " + $(if ($Apply) { 'APPLY (MCP_TEST_C* objects created and deleted)' } else { 'PREVIEW ONLY' })

"--- catalog / preview / refusals"
$cat = (Tool 'tekla_list_catalog' @{ kind = 'component'; filter = '*(144)'; limit = 5 }).structuredContent
$row = $cat.items | Where-Object { $_.number -eq 144 } | Select-Object -First 1
if (-not $row -or $row.type -ne 'connection' -or ($row.attribute_files -notcontains 'standard')) { $fail.Add("catalog row for 144 missing or without standard file: $($row | ConvertTo-Json -Compress)") } else { "  catalog: $($row.name) type=$($row.type) files=$($row.attribute_files -join ',')" }
$col0 = (Tool 'tekla_find_objects' @{ material = 'C40'; limit = 2 }).structuredContent.items   # preview checks only; no geometry is solved
if ($col0.Count -lt 2) { $fail.Add('need 2 parts for the preview refusal checks') } else {
    $base = @{ mode = 'preview'; kind = 'connection'; number = 144; attributes_file = 'standard'; primary_guid = $col0[0].guid; secondary_guids = @($col0[1].guid) }
    $pv = Tool 'tekla_create_component' $base
    if ($pv.isError) { $fail.Add("component preview: $($pv.content[0].text)") } else { "  preview path: $($pv.structuredContent.attributes_file_path)" }
    Expect-Refused 'tekla_create_component' (With $base @{ number = 987654 }) 'unknown component number'
    Expect-Refused 'tekla_create_component' (With $base @{ attributes_file = 'no_such_file_xyz' }) 'missing attribute file'
    Expect-Refused 'tekla_create_component' (With $base @{ attributes = @(@{ name = 'no_such_attr'; value = '1' }) }) 'attribute not in the file'
    Expect-Refused 'tekla_create_component' (With $base @{ attributes = @(@{ name = 'tpl1'; value = 'abc' }) }) 'attribute value of the wrong type'
    $nosec = @{} + $base; $nosec.Remove('secondary_guids'); Expect-Refused 'tekla_create_component' $nosec 'connection without secondaries'
    Expect-Refused 'tekla_create_component' (With $base @{ kind = 'detail'; reference_point_mm = @(0, 0, 0) }) '144 as a detail (it is a connection)'
    Expect-Refused 'tekla_create_component' @{ mode = 'preview'; kind = 'component'; number = 1000098; attributes_file = 'standard' } 'component without inputs'
    Expect-Refused 'tekla_create_component' (With $base @{ kind = 'seam'; input_points_mm = @(,@(0, 0, 0)) }) 'seam with one input point'
    Expect-Refused 'tekla_create_component' @{ mode = 'preview'; kind = 'component'; number = -100000; attributes_file = 'standard'; input_points_mm = @(,@(0, 0, 0)) } 'plugin number without name'
}
$comp0 = (Tool 'tekla_find_objects' @{ types = @('component'); limit = 1 }).structuredContent.items
if ($comp0.Count -gt 0) { $g = Tool 'tekla_get_component' @{ guid = $comp0[0].guid; limit = 3 }; if ($g.isError) { $fail.Add("get_component: $($g.content[0].text)") } else { "  existing component: $($g.structuredContent.catalog_name), children $($g.structuredContent.children_total), attributes read: $(($g.structuredContent.attributes | Get-Member -MemberType NoteProperty).Count), note: $($g.structuredContent.note)" } }

if ($Apply) {
    $made = New-Object Collections.Generic.List[string]
    try {
        "--- apply: connection 144 + attributes"
        $col = Do-Apply 'tekla_create_column' (@{ base_mm = @(120000, 0, 0); height_mm = 4000; name = 'MCP_TEST_C_COL' } + $steel) 'column'
        $cg = $col.affected[0]; $made.Add($cg)
        $bm = Do-Apply 'tekla_create_beam' (@{ start_mm = @(120000, 0, 3500); end_mm = @(125000, 0, 3500); name = 'MCP_TEST_C_BEAM' } + $steel) 'beam'
        $bg = $bm.affected[0]; $made.Add($bg)
        $cn = Do-Apply 'tekla_create_component' @{ kind = 'connection'; number = 144; attributes_file = 'standard'; primary_guid = $cg; secondary_guids = @($bg); attributes = @(@{ name = 'tpl1'; value = '20' }) } 'end plate 144 (tpl1 20)'
        $cng = $cn.affected[0]
        "  children: " + ($cn.objects[0].children_by_type | ConvertTo-Json -Compress)
        $gc = (Tool 'tekla_get_component' @{ guid = $cng; limit = 50 }).structuredContent
        $plate = $gc.children | Where-Object { $_.profile -like 'PLT20*' -or $_.profile -like 'PL20*' }
        if (-not $plate) { $fail.Add("no 20 mm plate among the connection children: " + (($gc.children | ForEach-Object { $_.profile }) -join ',')) } else { "  end plate child: $($plate[0].profile); attributes set: $(($gc.attributes | Get-Member -MemberType NoteProperty).Count)" }
        $null = Do-Apply 'tekla_modify_objects' @{ guids = @($cng); set = @{ attributes = @(@{ name = 'tpl1'; value = '25' }) } } 'modify connection tpl1 25'
        $gc2 = (Tool 'tekla_get_component' @{ guid = $cng; limit = 50 }).structuredContent
        if (-not ($gc2.children | Where-Object { $_.profile -like 'PLT25*' -or $_.profile -like 'PL25*' })) { $fail.Add('end plate did not become 25 mm after modify') } else { '  end plate is 25 mm after modify' }
        $dp = Tool 'tekla_delete_objects' @{ mode = 'preview'; guids = @($cng) }
        "  delete connection preview lists: " + (($dp.structuredContent.attached_objects_may_be_deleted | Group-Object type | ForEach-Object { "$($_.Name)=$($_.Count)" }) -join ', ')
        if (@($dp.structuredContent.attached_objects_may_be_deleted).Count -lt 3) { $fail.Add('delete preview of the connection does not list its children') }

        "--- apply: detail 1004, unsolvable connection"
        $dt = Do-Apply 'tekla_create_component' @{ kind = 'detail'; number = 1004; attributes_file = 'standard'; primary_guid = $cg; reference_point_mm = @(120000, 0, 0) } 'base plate 1004'
        $far = Do-Apply 'tekla_create_beam' (@{ start_mm = @(120000, 3000, 3500); end_mm = @(125000, 3000, 3500); name = 'MCP_TEST_C_FAR' } + $steel) 'far beam'
        $fg = $far.affected[0]; $made.Add($fg)
        $bad = @{ kind = 'connection'; number = 144; attributes_file = 'standard'; primary_guid = $cg; secondary_guids = @($fg) }
        $pv = Tool 'tekla_create_component' (@{ mode = 'preview' } + $bad)
        $ap = Tool 'tekla_create_component' (@{ mode = 'apply'; confirm_token = $pv.structuredContent.confirm_token } + $bad)
        if (-not $ap.isError) { $fail.Add('unsolvable connection was reported as success') } else { "  unsolvable connection -> $($ap.structuredContent.error.message)" }

        "--- apply: bolt and weld modify"
        $pl = Do-Apply 'tekla_create_plate' @{ contour_mm = @(@(126000, 0, 0), @(126300, 0, 0), @(126300, 300, 0), @(126000, 300, 0)); profile = 'PL20'; material = 'SS400'; name = 'MCP_TEST_C_PL' } 'plate'
        $pg = $pl.affected[0]; $made.Add($pg)
        $pl2 = Do-Apply 'tekla_create_plate' @{ contour_mm = @(@(126000, 0, 20), @(126300, 0, 20), @(126300, 300, 20), @(126000, 300, 20)); profile = 'PL20'; material = 'SS400'; name = 'MCP_TEST_C_PL2' } 'plate 2'
        $pg2 = $pl2.affected[0]; $made.Add($pg2)
        $bolts = Do-Apply 'tekla_create_bolts' @{ kind = 'array'; part_to_bolt_to_guid = $pg; part_to_be_bolted_guid = $pg2; first_point_mm = @(126050, 150, 20); second_point_mm = @(126250, 150, 20); bolt_standard = '8.8XOX'; bolt_size_mm = 20; dist_x_mm = @(100); dist_y_mm = @(0) } 'bolt group'
        $null = Do-Apply 'tekla_modify_objects' @{ guids = @($bolts.affected[0]); set = @{ bolt_size_mm = 16; tolerance_mm = 3; washers = $true } } 'modify bolts M16, tolerance 3, washers'
        Expect-Refused 'tekla_modify_objects' @{ mode = 'preview'; guids = @($bolts.affected[0]); set = @{ bolt_size_mm = 7 } } 'bolt size not in catalog'
        $weld = Do-Apply 'tekla_create_weld' @{ main_part_guid = $pg; secondary_part_guid = $pg2; size_above_mm = 6 } 'weld'
        $null = Do-Apply 'tekla_modify_objects' @{ guids = @($weld.affected[0]); set = @{ size_above_mm = 8; type_above = 'bevel_groove_single_v_butt'; shop_weld = $false } } 'modify weld 8 mm, bevel, site'
        Expect-Refused 'tekla_modify_objects' @{ mode = 'preview'; guids = @($weld.affected[0]); set = @{ bolt_size_mm = 20 } } 'bolt field on a weld'

        "--- apply: batch with {{stepN.guid}}"
        $steps = @(
            @{ tool = 'tekla_create_column'; args = (@{ base_mm = @(128000, 0, 0); height_mm = 4000; name = 'MCP_TEST_C_BCOL' } + $steel) },
            @{ tool = 'tekla_create_beam'; args = (@{ start_mm = @(128000, 0, 3500); end_mm = @(130000, 0, 3500); name = 'MCP_TEST_C_BBEAM' } + $steel) },
            @{ tool = 'tekla_create_component'; args = @{ kind = 'connection'; number = 144; attributes_file = 'standard'; primary_guid = '{{step1.guid}}'; secondary_guids = @('{{step2.guid}}') } }
        )
        $b = Do-Apply 'tekla_batch_execute' @{ steps = $steps } 'batch column + beam + 144'
        if ($b) { foreach ($s in $b.steps) { foreach ($g in @($s.affected)) { if ($s.tool -ne 'tekla_create_component') { $made.Add($g) } } } }
    } finally {
        "--- cleanup"
        if ($made.Count) { $null = Do-Apply 'tekla_delete_objects' @{ guids = @($made) } 'delete test parts (with components, bolts, welds)' }
        $left = (Tool 'tekla_find_objects' @{ types = @('part', 'bolt', 'weld', 'component'); bbox = $area; limit = 50 }).structuredContent
        if ($left.total -ne 0) { $fail.Add("$($left.total) object(s) left in the test area: " + (($left.items | ForEach-Object { "$($_.type) $($_.guid)" }) -join ', ')) } else { '  cleanup check: nothing left in the test area' }
    }
}

$in.Close(); $null = $p.WaitForExit(10000)
""
if ($fail.Count) { "FAILED ($($fail.Count)):"; $fail | ForEach-Object { "  - $_" }; exit 1 }
"PHASE 13 " + $(if ($Apply) { 'APPLY' } else { 'PREVIEW' }) + " TEST PASSED"
