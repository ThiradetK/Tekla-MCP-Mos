# 0.4.7: create/modify tools apply in one call; only calls that delete need preview + confirm_token.
# Default:   previews and refusals only (nothing is created, changed or deleted).
# -Apply:    WRITES into the open model copy: test objects MCP_047_* at x 120000..133000 and one GA drawing MCP_047_GA; all deleted again.
#            Does not save the model, run numbering or touch other objects/drawings. Run it only with the user's permission.
# -Settings: also tests confirmWrites and readOnly with a real %LOCALAPPDATA%\TeklaMcp\settings.json. Refused when that file exists;
#            each file lives only until the test server has started and is removed in finally. Needs -Apply.
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\..\src\TeklaMcp\bin\Release\net48\TeklaMcp.exe'),
    [string]$ExpectModelPath = 'C:\TeklaStructuresModels\Rebar-from-MCP',
    [switch]$Apply,
    [switch]$Settings
)
$ErrorActionPreference = 'Stop'
if ($ExpectModelPath -like '*SSMC_Tekla*') { 'ABORT: SSMC_Tekla is read-only'; exit 3 }
$sf = Join-Path $env:LOCALAPPDATA 'TeklaMcp\settings.json'
if ($Settings -and -not $Apply) { 'ABORT: -Settings needs -Apply'; exit 3 }
if ($Settings -and (Test-Path $sf)) { "ABORT: $sf exists (the user's file); not touched"; exit 3 }
$fail = New-Object Collections.Generic.List[string]; $script:id = 0; $script:p = $null; $script:in = $null

function Rpc($method, $params) {
    $script:id++; $script:in.WriteLine((@{ jsonrpc = '2.0'; id = $script:id; method = $method; params = $params } | ConvertTo-Json -Depth 40 -Compress))
    while ($true) {
        $line = $script:p.StandardOutput.ReadLine(); if ($null -eq $line) { throw 'server closed its output' }
        $m = $line | ConvertFrom-Json; if ($m.id -eq $script:id) { return $m }
    }
}
function Start-Server {
    $psi = New-Object Diagnostics.ProcessStartInfo (Resolve-Path $Exe).Path
    $psi.UseShellExecute = $false; $psi.RedirectStandardInput = $true; $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = New-Object Text.UTF8Encoding($false)
    $script:p = [Diagnostics.Process]::Start($psi); $null = $script:p.StandardError.ReadToEndAsync()
    $script:in = New-Object IO.StreamWriter($script:p.StandardInput.BaseStream, (New-Object Text.UTF8Encoding($false))); $script:in.NewLine = "`n"; $script:in.AutoFlush = $true
    $null = Rpc 'initialize' @{ protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{ name = 'confirm-047'; version = '1' } }
    $script:in.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
}
function Stop-Server { if ($script:p) { $script:in.Close(); $null = $script:p.WaitForExit(30000); $script:p = $null } }
function Tool($name, $arguments) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $r = Rpc 'tools/call' @{ name = $name; arguments = $arguments }
    if ($r.error) { throw "$name : $($r.error.message)" }
    Write-Host ("{0,-28} {1,-8} {2,6} ms  {3}" -f $name, $arguments.mode, $sw.ElapsedMilliseconds, ($r.result.content[0].text -split "`n")[0])
    return $r.result
}
function With($h, $extra) { $c = @{} + $h; foreach ($k in $extra.Keys) { $c[$k] = $extra[$k] }; return $c }
function S($tool, $stepArgs) { @{ tool = $tool; args = $stepArgs } }
function Check($cond, $label) { if ($cond) { Write-Host "  ok: $label" } else { $fail.Add($label); Write-Host "  FAIL: $label" } }
function Code($r) { if ($r.isError) { [string]$r.structuredContent.error.code } else { '' } }
function Refused($r, $code, $label) { Check ((Code $r) -eq $code) "$label -> $code (got '$(Code $r)')" }
function Applied($r, $label) { Check (-not $r.isError -and $r.structuredContent.applied -and $r.structuredContent.verification.ok -and -not $r.structuredContent.confirm_token) "$label applied in one call, read-back ok" }
function Planned($r, $label) { Check (-not $r.isError -and -not $r.structuredContent.applied -and $r.structuredContent.confirm_token) "$label -> preview + token, not applied" }
function Mine($name = 'MCP_047_*') { @((Tool 'tekla_find_objects' @{ name = $name; types = @('part', 'rebar_set'); limit = 200 }).structuredContent.items) }
function Drawings { @((Tool 'tekla_list_drawings' @{ limit = 500 }).structuredContent.items) }
function Views($did) { @((Tool 'tekla_get_drawing_objects' @{ drawing_id = $did; types = @('part'); limit = 1 }).structuredContent.views | ForEach-Object view_key) }
# two-step delete of our own objects only
function Remove-Mine($name, $arguments) {
    $pv = Tool $name (With $arguments @{ mode = 'preview' })
    if ($pv.isError) { $fail.Add("cleanup $name preview: $($pv.content[0].text)"); return }
    $r = Tool $name (With $arguments @{ mode = 'apply'; confirm_token = $pv.structuredContent.confirm_token })
    if ($r.isError -or -not $r.structuredContent.verification.ok) { $fail.Add("cleanup $name : $($r.content[0].text)") }
}
$auditFile = Join-Path $env:LOCALAPPDATA "TeklaMcp\logs\audit-$(Get-Date -Format yyyyMM).jsonl"
$auditStart = if (Test-Path $auditFile) { @(Get-Content $auditFile -Encoding UTF8).Count } else { 0 }
# audit entries of this run whose raw line contains $needle (other Claude sessions write to the same file)
function Audit($tool, $outcome, $needle, $reason = $null) {
    if (-not (Test-Path $auditFile)) { return 0 }
    @(Get-Content $auditFile -Encoding UTF8 | Select-Object -Skip $auditStart | Where-Object { $_.Contains($needle) } | ForEach-Object { $_ | ConvertFrom-Json } |
        Where-Object { $_.tool -eq $tool -and $_.outcome -eq $outcome -and (-not $reason -or $_.reason -eq $reason) }).Count
}

$beam = @{ start_mm = @(120000, 0, 0); end_mm = @(126000, 0, 0); profile = 'WF400X200X8X13'; material = 'SS400'; class = '7' }
function Beam($name, $y) { With $beam @{ name = $name; start_mm = @(120000, $y, 0); end_mm = @(126000, $y, 0) } }
$nobody = '00000000-0000-0000-0000-000000000001'
$did = $null; $beforeDrawings = @(); $started = $false

try {
    Start-Server
    $st = Tool 'tekla_status' @{}
    "  server $($st.structuredContent.server.version) at $Exe"
    if ($st.structuredContent.model.path -ne $ExpectModelPath) { "ABORT: open model is $($st.structuredContent.model.path), expected $ExpectModelPath"; Stop-Server; exit 3 }
    if (@(Mine).Count) { 'ABORT: MCP_047_* objects already exist (left by an earlier run?); check and delete them first'; Stop-Server; exit 3 }
    if ((Tool 'tekla_find_objects' @{ bbox = @{ min = @(119000, -2000, -2000); max = @(133000, 12000, 2000) }; limit = 1 }).structuredContent.total) { 'ABORT: other objects in the test box'; Stop-Server; exit 3 }
    $beforeDrawings = @(Drawings)
    if (@($beforeDrawings | Where-Object { $_.name -like 'MCP_047_*' }).Count) { 'ABORT: an MCP_047_* drawing already exists'; Stop-Server; exit 3 }
    "MODE: " + $(if ($Apply) { 'APPLY' } else { 'PREVIEW ONLY' })

    '--- A. nothing may change'
    $tools = @((Rpc 'tools/list' @{}).result.tools)
    Check (@($tools | Where-Object { $_.inputSchema.required -contains 'mode' }).Count -eq 0) 'A1 no tool requires mode'
    $pv = Tool 'tekla_create_beam' (With (Beam 'MCP_047_DRY' 0) @{ mode = 'preview' })
    Planned $pv 'A2 create beam mode=preview'
    Check ($pv.structuredContent.next_step -like 'Dry run only*') 'A2 next_step says dry run'
    Refused (Tool 'tekla_delete_objects' @{ mode = 'apply'; guids = @($nobody) }) 'confirm_token_missing' 'A3 delete mode=apply without token'
    Refused (Tool 'tekla_create_beam' (With (Beam 'MCP_047_BADTOKEN' 0) @{ mode = 'apply'; confirm_token = 'ct_wrong' })) 'confirm_token_unknown' 'A4 create with a wrong token'
    Refused (Tool 'tekla_batch_execute' @{ steps = @((S 'tekla_modify_drawing_view' @{ drawing_id = 'x'; view_keys = @('x'); delete = $true })) }) 'invalid_arguments' 'A5 batch step that deletes a view'
    Check (@(Mine).Count -eq 0) 'A6 no MCP_047_* object exists after previews and refusals'

    if ($Apply) {
        $started = $true
        '--- B. create / modify in one call'
        $r = Tool 'tekla_create_beam' (Beam 'MCP_047_A' 0); Applied $r 'B1 create beam (no mode)'; $a = [string]$r.structuredContent.affected[0]
        $r = Tool 'tekla_create_beam' (With (Beam 'MCP_047_B' 1000) @{ mode = 'apply' }); Applied $r 'B2 create beam mode=apply without token'; $b = [string]$r.structuredContent.affected[0]
        $r = Tool 'tekla_modify_objects' @{ guids = @($a); set = @{ class = '9' } }; Applied $r 'B3 modify class'
        Check ([string]@(Mine 'MCP_047_A')[0].class -eq '9') 'B3 separate read: class 9'
        $null = Tool 'tekla_modify_objects' @{ mode = 'preview'; guids = @($a); set = @{ class = '11' } }
        Check ([string]@(Mine 'MCP_047_A')[0].class -eq '9') 'B4 modify mode=preview changes nothing (class still 9)'
        $r = Tool 'tekla_create_beam' (With (Beam 'MCP_047_BADPROF' 2000) @{ profile = 'NO_SUCH_PROFILE' })
        Check ($r.isError -and @(Mine 'MCP_047_BADPROF').Count -eq 0) "B5 bad profile in one call -> error '$(Code $r)', nothing created"
        Check (@(Mine).Count -eq 2) 'B6 exactly 2 test objects (no call ran twice)'

        '--- C. delete needs two calls'
        $r = Tool 'tekla_delete_objects' @{ guids = @($b) }; Planned $r 'C1 delete without mode'
        Check (@($r.structuredContent.objects).Count -eq 1 -and $r.structuredContent.objects[0].guid -eq $b) 'C1 the preview lists exactly beam B'
        $tok = $r.structuredContent.confirm_token
        Refused (Tool 'tekla_delete_objects' @{ mode = 'apply'; guids = @($b) }) 'confirm_token_missing' 'C2 apply without token'
        Refused (Tool 'tekla_delete_objects' @{ mode = 'apply'; guids = @($a, $b); confirm_token = $tok }) 'confirm_token_arguments_changed' 'C3 apply with other guids'
        Check (@(Mine).Count -eq 2) 'C4 both beams still exist'
        $r = Tool 'tekla_delete_objects' @{ mode = 'apply'; guids = @($b); confirm_token = $tok }
        Check (-not $r.isError -and $r.structuredContent.verification.ok -and @(Mine 'MCP_047_B').Count -eq 0 -and @(Mine 'MCP_047_A').Count -eq 1) 'C5 apply with token deletes B only'
        Refused (Tool 'tekla_delete_objects' @{ mode = 'apply'; guids = @($b); confirm_token = $tok }) 'confirm_token_unknown' 'C6 the token works once'

        '--- D. batch'
        $r = Tool 'tekla_batch_execute' @{ steps = @((S 'tekla_create_beam' (Beam 'MCP_047_C' 3000)), (S 'tekla_modify_objects' @{ guids = @('{{step1.guid}}'); set = @{ class = '5' } })) }
        Applied $r 'D1 batch without delete'
        Check ($r.structuredContent.completed_steps -eq 2 -and [string]@(Mine 'MCP_047_C')[0].class -eq '5') 'D1 2 steps done, class 5'
        Check (@($r.structuredContent.warnings | Where-Object { $_ -like 'If a step fails*' }).Count -eq 1) 'D2 the preview-only warning is in the one-call result once'
        $r = Tool 'tekla_batch_execute' @{ steps = @((S 'tekla_create_beam' (Beam 'MCP_047_E1' 4000)), (S 'tekla_create_beam' (With (Beam 'MCP_047_E2' 5000) @{ profile = 'NO_SUCH_PROFILE' }))) }
        Check ($r.isError -and @(Mine 'MCP_047_E*').Count -eq 0) 'D3 batch with a bad step 2: refused before step 1 runs'
        $r = Tool 'tekla_batch_execute' @{ steps = @((S 'tekla_create_beam' (Beam 'MCP_047_F' 6000)), (S 'tekla_modify_objects' @{ guids = @('{{step1.guid}}'); set = @{ profile = 'NO_SUCH_PROFILE' } })) }
        Check ($r.isError -and $r.structuredContent.completed_steps -eq 1 -and @($r.structuredContent.affected).Count -eq 1 -and @(Mine 'MCP_047_F').Count -eq 1) 'D4 deferred step 2 fails: error, completed_steps 1, beam F kept and reported'
        $steps = @((S 'tekla_create_beam' (Beam 'MCP_047_G' 7000)), (S 'tekla_delete_objects' @{ guids = @('{{step1.guid}}') }))
        $r = Tool 'tekla_batch_execute' @{ steps = $steps }; Planned $r 'D5 batch with a delete step'
        Check ($r.structuredContent.delete_count -eq 1 -and @(Mine 'MCP_047_G').Count -eq 0) 'D5 delete_count 1, nothing created'
        $tok = $r.structuredContent.confirm_token
        Refused (Tool 'tekla_batch_execute' @{ mode = 'apply'; steps = $steps }) 'confirm_token_missing' 'D6 apply without token'
        Refused (Tool 'tekla_delete_objects' @{ mode = 'apply'; guids = @($a); confirm_token = $tok }) 'confirm_token_wrong_tool' 'D7 batch token used for tekla_delete_objects'
        $r = Tool 'tekla_batch_execute' @{ mode = 'apply'; steps = $steps; confirm_token = $tok }
        Check (-not $r.isError -and $r.structuredContent.completed_steps -eq 2 -and @(Mine 'MCP_047_G').Count -eq 0) 'D8 apply with token: 2 steps, G created and deleted'

        '--- E. warnings and attached objects (footing + rebar)'
        $r = Tool 'tekla_create_column' @{ base_mm = @(131000, 0, -500); height_mm = 800; size_x_mm = 1000; size_y_mm = 1500; material = 'C40'; name = 'MCP_047_FOOTING'; class = '8' }
        Applied $r 'E1 footing'; $foot = [string]$r.structuredContent.affected[0]
        $r = Tool 'tekla_create_footing_rebar' @{ father_part_guid = $foot; grade = 'SD40'; size = '20'; cover_mm = 50; outer_direction = 'x'; spacing_mm = 175; hook_radius_mm = 40; modifier_inset_mm = 100; name = 'MCP_047_DB20' }
        Applied $r 'E2 footing rebar'
        Check (@($r.structuredContent.warnings | Where-Object { $_ -like '*contains digits*' }).Count -eq 1) 'E2 the name warning is in the result exactly once (preview + apply not doubled)'
        Check (@($r.structuredContent.affected).Count -eq 12) 'E2 12 objects (4 sets + 8 end details), not 24'
        $r = Tool 'tekla_delete_objects' @{ guids = @($foot) }; Planned $r 'E3 delete the footing'
        Check (@($r.structuredContent.attached_objects_may_be_deleted | Where-Object type -eq 'RebarSet').Count -eq 4) 'E3 the preview lists its 4 rebar sets'

        '--- F. drawing view: move in one call, delete in two'
        $r = Tool 'tekla_create_drawing' @{ kind = 'ga'; name = 'MCP_047_GA' }; Applied $r 'F1 GA drawing'; $did = [string]$r.structuredContent.affected[0]
        if ($did) {
            $r = Tool 'tekla_create_drawing_view' @{ drawing_id = $did; kind = 'model'; insertion_point_mm = @(200, 150); scale = 50; look_direction_model = @(0, 0, -1); box_min_model_mm = @(130000, -1000, -600); box_max_model_mm = @(132000, 1000, 400) }
            Applied $r 'F2 model view'; $key = [string]$r.structuredContent.view_key
            $r = Tool 'tekla_modify_drawing_view' @{ drawing_id = $did; view_keys = @($key); set = @{ move_mm = @(10, 0) } }; Applied $r 'F3 move view'
            $new = [string]@($r.structuredContent.objects)[0].view_key; $now = @(Views $did)
            Check ($new -ne $key -and $now -contains $new -and $now -notcontains $key) "F3 separate read: view moved ($key -> $new)"
            $r = Tool 'tekla_modify_drawing_view' @{ drawing_id = $did; view_keys = @($new); delete = $true }; Planned $r 'F4 delete view without mode'
            $tok = $r.structuredContent.confirm_token
            Refused (Tool 'tekla_modify_drawing_view' @{ mode = 'apply'; drawing_id = $did; view_keys = @($new); delete = $true }) 'confirm_token_missing' 'F5 delete view without token'
            Check (@(Views $did) -contains $new) 'F5 the view still exists'
            $r = Tool 'tekla_modify_drawing_view' @{ mode = 'apply'; drawing_id = $did; view_keys = @($new); delete = $true; confirm_token = $tok }
            Check (-not $r.isError -and $r.structuredContent.verification.ok -and @(Views $did) -notcontains $new) 'F6 delete view with token'
            $r = Tool 'tekla_delete_drawings' @{ drawing_ids = @($did) }; Planned $r 'F7 delete drawing without mode'
        }

        '--- G. audit log'
        Check ((Audit 'tekla_create_beam' 'applied' 'MCP_047_A') -eq 1) 'G1 one-call create: 1 applied entry'
        Check ((Audit 'tekla_create_beam' 'applied' 'MCP_047_DRY') -eq 0) 'G2 dry run: no entry'
        Check ((Audit 'tekla_create_beam' 'refused' 'MCP_047_BADTOKEN' 'token_unknown') -eq 1) 'G3 wrong token: 1 refused entry'
        Check ((Audit 'tekla_delete_objects' 'refused' $b 'token_missing') -eq 1 -and (Audit 'tekla_delete_objects' 'refused' $b 'token_argumentschanged') -eq 1 -and (Audit 'tekla_delete_objects' 'refused' $b 'token_unknown') -eq 1) 'G4 the 3 refused deletes of B are logged'
        Check ((Audit 'tekla_delete_objects' 'applied' $b) -eq 1) 'G5 delete of B: 1 applied entry'
        Check ((Audit 'tekla_batch_execute' 'applied' 'MCP_047_C') -eq 1 -and (Audit 'tekla_batch_execute' 'failed' 'MCP_047_F') -eq 1) 'G6 batch: 1 entry per call (applied / failed)'
        Check ((Audit 'tekla_create_beam' 'refused' 'MCP_047_BADPROF') -eq 1) 'G7 one-call create refused by its own preview (bad profile): 1 refused entry'
    }

    if ($Settings) {
        '--- H. settings.json (temporary file)'
        foreach ($name in 'confirmWrites', 'readOnly') {
            Stop-Server
            if (Test-Path $sf) { throw "$sf appeared during the test; not touched" }
            try { [IO.File]::WriteAllText($sf, "{""$name"": true}", (New-Object Text.UTF8Encoding($false))); Start-Server }   # settings are read once, at start
            finally { Remove-Item $sf -ErrorAction SilentlyContinue; Check (-not (Test-Path $sf)) "H settings.json ($name) removed" }
            $label = "MCP_047_$($name.ToUpperInvariant())"
            $r = Tool 'tekla_create_beam' (Beam $label 9000)
            if ($name -eq 'readOnly') {
                Refused $r 'read_only' 'H readOnly: create without mode'
                Refused (Tool 'tekla_delete_objects' @{ guids = @($nobody) }) 'read_only' 'H readOnly: delete preview'
                Check ((Audit 'tekla_create_beam' 'refused' $label 'read_only') -eq 1) 'H readOnly: the refused one-call create is logged'
            } else {
                Planned $r 'H confirmWrites: create without mode'
                Refused (Tool 'tekla_create_beam' (With (Beam $label 9000) @{ mode = 'apply' })) 'confirm_token_missing' 'H confirmWrites: create mode=apply without token'
            }
            Check (@(Mine $label).Count -eq 0) "H $name : nothing created"
        }
        Stop-Server; Start-Server
    }
}
catch { $fail.Add("script stopped: $_") ; Write-Host "  STOPPED: $_ $($_.ScriptStackTrace)" }
finally {
    if ($started) {
        '--- cleanup (own objects only)'
        try {
            # a server started with readOnly could not delete, so always clean up with a fresh one (settings.json is gone by now)
            Stop-Server; Start-Server
            if ((Tool 'tekla_status' @{}).structuredContent.model.path -ne $ExpectModelPath) { throw 'another model is open now: MCP_047_* objects were NOT cleaned up' }
            $dr = @(Drawings | Where-Object { $_.name -like 'MCP_047_*' -and @($beforeDrawings.drawing_id) -notcontains $_.drawing_id })
            if ($dr.Count) { Remove-Mine 'tekla_delete_drawings' @{ drawing_ids = @($dr.drawing_id) } }
            $parts = @((Tool 'tekla_find_objects' @{ name = 'MCP_047_*'; types = @('part'); limit = 200 }).structuredContent.items)   # their rebar goes with them
            if ($parts.Count) { Remove-Mine 'tekla_delete_objects' @{ guids = @($parts.guid) } }
            Check (@(Mine).Count -eq 0) 'Z1 no MCP_047_* objects left'
            $after = @(Drawings)
            Check ((@($after.drawing_id | Sort-Object) -join '|') -eq (@($beforeDrawings.drawing_id | Sort-Object) -join '|')) 'Z2 the drawing list is as before'
        } catch { $fail.Add("cleanup: $_"); Write-Host "  CLEANUP FAILED: $_" }
    }
    Stop-Server
}
''
if ($fail.Count) { "FAILED ($($fail.Count)):"; $fail | ForEach-Object { "  - $_" }; exit 1 }
'CONFIRM 0.4.7 ' + $(if ($Apply) { 'APPLY' } else { 'PREVIEW' }) + ' TEST PASSED'
