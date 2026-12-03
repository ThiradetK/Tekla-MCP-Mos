# Phase 20 integration test (D1 b + c, D2). The model is not changed or saved.
# - tekla_capture_model_view: needs Tekla with at least one model view open (not minimised). Reads the window only.
# - --pdf-to-png: renders spike\PdfSpike\test.pdf in a child process.
# - -DrawingId <id>: also exports that drawing as PNG (Tekla's Document manager and print dialog open briefly). No drawing may be open.
# Everything is written to one new folder in exportDir, deleted at the end (-Keep keeps it). settings.json is not touched.
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\..\src\TeklaMcp\bin\Release\net48\TeklaMcp.exe'),
    [string]$DrawingId,
    [switch]$Keep
)
$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path $Exe).Path
$psi = New-Object Diagnostics.ProcessStartInfo $exe
$psi.UseShellExecute = $false; $psi.RedirectStandardInput = $true; $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
$psi.StandardOutputEncoding = New-Object Text.UTF8Encoding($false)
$p = [Diagnostics.Process]::Start($psi); $null = $p.StandardError.ReadToEndAsync()
$in = New-Object IO.StreamWriter($p.StandardInput.BaseStream, (New-Object Text.UTF8Encoding($false))); $in.NewLine = "`n"; $in.AutoFlush = $true
$script:id = 0; $fail = New-Object Collections.Generic.List[string]
function Rpc($method, $params) {
    $script:id++; $in.WriteLine((@{ jsonrpc = '2.0'; id = $script:id; method = $method; params = $params } | ConvertTo-Json -Depth 30 -Compress))
    while ($true) { $m = $p.StandardOutput.ReadLine() | ConvertFrom-Json; if ($m.id -eq $script:id) { return $m } }
}
function Tool($name, $arguments, [string]$ExpectError) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $script:last = (Rpc 'tools/call' @{ name = $name; arguments = $arguments }).result
    $text = ($script:last.content[0].text -split "`n")[0]
    Write-Host ("{0,-26} {1,6} ms  {2}" -f $name, $sw.ElapsedMilliseconds, $text)
    if ($ExpectError) { if (-not $script:last.isError -or $text -notlike "*$ExpectError*") { $fail.Add("$name should fail with '$ExpectError': $text") } }
    elseif ($script:last.isError) { $fail.Add("$name failed: $($script:last.content[0].text)") }
    return $script:last.structuredContent
}
function Check($what, $actual, $expected) {
    if ("$actual" -eq "$expected") { "  ok   $what = $actual" } else { $fail.Add("$what = $actual, expected $expected"); "  FAIL $what = $actual, expected $expected" }
}
function IsPng([byte[]]$b) { $b.Length -gt 8 -and $b[0] -eq 0x89 -and $b[1] -eq 0x50 -and $b[2] -eq 0x4E -and $b[3] -eq 0x47 }
function Images { @($script:last.content | Where-Object { $_.type -eq 'image' }) }

$root = $null
try {
    $null = Rpc 'initialize' @{ protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{ name = 'phase20-test'; version = '1' } }
    $in.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
    Check 'tools' @((Rpc 'tools/list' @{}).result.tools).Count 79
    $exports = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'TeklaMcp\exports'
    $root = Join-Path $exports ('p20_' + (Get-Date -Format 'yyyyMMdd_HHmmss'))
    if (Test-Path $root) { "ABORT: $root exists"; $root = $null; exit 3 }
    $null = New-Item -ItemType Directory $root

    # --- D1 b + D2: model view capture ---
    $c = Tool 'tekla_capture_model_view' @{}
    $img = @(Images)
    Check 'capture: image items' $img.Count 1
    Check 'capture: image mimeType' $img[0].mimeType 'image/png'
    $bytes = [Convert]::FromBase64String($img[0].data)
    Check 'capture: PNG header' (IsPng $bytes) True
    Check 'capture: png_bytes = image size' $c.png_bytes $bytes.Length
    Add-Type -AssemblyName System.Drawing
    $bmp = [Drawing.Image]::FromStream((New-Object IO.MemoryStream(,$bytes)))
    Check 'capture: image size = width_px x height_px' "$($bmp.Width) x $($bmp.Height)" "$($c.width_px) x $($c.height_px)"
    $bmp.Dispose()
    $c2 = Tool 'tekla_capture_model_view' @{ view_name = $c.view_name; folder_name = 'v'; output_dir = $root }
    Check 'capture: saved file exists' (Test-Path -LiteralPath $c2.file) True
    Check 'capture: saved file size' (Get-Item -LiteralPath $c2.file).Length $c2.png_bytes
    $null = Tool 'tekla_capture_model_view' @{ view_name = $c.view_name; folder_name = 'v'; output_dir = $root } 'already exists'
    $null = Tool 'tekla_capture_model_view' @{ view_name = 'no such view 123' } 'No open view named'
    $null = Tool 'tekla_capture_model_view' @{ folder_name = 'x'; output_dir = 'C:\Windows' } 'output_dir is not allowed'

    # --- D1 c: PDF to PNG in a child process ---
    $pdfDir = Join-Path $root 'pdf'; $null = New-Item -ItemType Directory $pdfDir
    Copy-Item (Join-Path $PSScriptRoot '..\..\spike\PdfSpike\test.pdf') $pdfDir
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $q = Start-Process $exe -ArgumentList '--pdf-to-png', "`"$pdfDir`"", 1200 -NoNewWindow -Wait -PassThru
    Write-Host ("--pdf-to-png               {0,6} ms  exit {1}" -f $sw.ElapsedMilliseconds, $q.ExitCode)
    Check 'pdf-to-png: exit code' $q.ExitCode 0
    $pngs = @(Get-ChildItem $pdfDir -Filter *.png)
    Check 'pdf-to-png: files' $pngs.Count 1
    if ($pngs.Count -ge 1) {
        $b = [IO.File]::ReadAllBytes($pngs[0].FullName); Check 'pdf-to-png: PNG header' (IsPng $b) True
        $bmp = [Drawing.Image]::FromFile($pngs[0].FullName); Check 'pdf-to-png: width' $bmp.Width 1200; $bmp.Dispose()
    }
    $hash = (Get-FileHash $pngs[0].FullName).Hash
    $q = Start-Process $exe -ArgumentList '--pdf-to-png', "`"$pdfDir`"", 1200 -NoNewWindow -Wait -PassThru -RedirectStandardError (Join-Path $root 'err.txt')
    Check 'pdf-to-png again: refused (file exists), exit' $q.ExitCode 1
    Check 'pdf-to-png again: png unchanged' (Get-FileHash $pngs[0].FullName).Hash $hash

    # --- export_drawings: png-only arguments are refused for other formats (before Tekla is called) ---
    $null = Tool 'tekla_export_drawings' @{ folder_name = 'x'; output_dir = $root; drawing_ids = @('x'); format = 'dwg'; image_width_px = 1000 } 'only for format png'

    # --- optional: a real drawing as PNG ---
    if ($DrawingId) {
        $d = Tool 'tekla_export_drawings' @{ folder_name = 'png'; output_dir = $root; drawing_ids = @($DrawingId); format = 'png'; image_width_px = 1600 }
        Check 'drawing png: format' $d.format 'png'
        Check 'drawing png: pdf files' $d.file_count 1
        Check 'drawing png: png files' @($d.png_files).Count 1
        Check 'drawing png: images returned' @(Images).Count 1
        if (@($d.png_files).Count -ge 1) { $bmp = [Drawing.Image]::FromFile($d.png_files[0].file); Check 'drawing png: width' $bmp.Width 1600; $bmp.Dispose() }
        Write-Host "  png_ms $($d.png_ms)  files: $(@($d.png_files | ForEach-Object { $_.file }) -join ', ')"
    }
}
finally {
    $in.Close(); if (-not $p.WaitForExit(5000)) { $p.Kill() }
    if ($root -and -not $Keep) { Remove-Item -LiteralPath $root -Recurse -Force }
    elseif ($root) { "kept: $root" }
}
if ($fail.Count) { "FAILED ($($fail.Count)):"; $fail | ForEach-Object { "  $_" }; exit 1 } else { 'PHASE 20 TEST PASSED' }
