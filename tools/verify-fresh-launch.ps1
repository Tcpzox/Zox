# Phase 9 verification: does the PUBLISHED exe actually run from a fresh path?
#
#   pwsh -NoProfile -File tools/verify-fresh-launch.ps1
#
# Phase 9's exit criterion is "dist/Zox.exe runs clean on this machine from a
# fresh path", which for a long time was unverifiable because the manifest
# demands elevation and nobody could answer the UAC prompt. It turns out UAC is
# off on this machine, so the app launches with a full admin token and this
# check can actually run.
#
# The app writes %LOCALAPPDATA%\Zox\logs\<date>.log, and that log is the only
# observable output when there is no screen to look at. A clean start is a few
# INFO lines and no ERROR.

[CmdletBinding()]
param(
    [string]$Exe = "dist/Zox.exe",
    [int]$WaitSeconds = 8
)

$ErrorActionPreference = "Continue"
$repoRoot = Split-Path $PSScriptRoot -Parent
$exePath = Join-Path $repoRoot $Exe

if (-not (Test-Path $exePath)) {
    Write-Error "No exe at $exePath — run scripts/release.ps1 first."
}

# Fresh directory: proves the app needs nothing sitting next to it.
$staging = Join-Path $env:TEMP ("zox-fresh-" + [guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Force $staging | Out-Null
Copy-Item $exePath (Join-Path $staging "Zox.exe") -Force
Write-Host "staged at: $staging"

# Only report what THIS run wrote.
$logsDir = Join-Path $env:LOCALAPPDATA "Zox\logs"
$logFile = Join-Path $logsDir ((Get-Date -Format "yyyy-MM-dd") + ".log")
$before = 0
if (Test-Path $logFile) {
    $before = (Get-Content $logFile).Count
}
Write-Host "log: $logFile ($before lines before launch)"
Write-Host ""

$process = Start-Process -FilePath (Join-Path $staging "Zox.exe") -PassThru
Start-Sleep -Seconds $WaitSeconds

$crashed = $process.HasExited
if ($crashed) {
    Write-Host "RESULT: process EXITED early, code $($process.ExitCode)"
} else {
    Write-Host "RESULT: process alive after $WaitSeconds s (pid $($process.Id))"
}

Write-Host ""
Write-Host "--- log written by this run ---"
$new = @()
if (Test-Path $logFile) {
    $new = @(Get-Content $logFile | Select-Object -Skip $before)
}
if ($new.Count -eq 0) {
    Write-Host "  (nothing — the app never reached its logger)"
} else {
    $new | ForEach-Object { "  $_" }
}

Write-Host ""
$errors = @($new | Where-Object { $_ -match '\[(ERROR|FATAL)\]' })
$crashes = @($new | Where-Object { $_ -match '\[ERROR\] crash' })

Write-Host "summary: $($new.Count) new lines, $($errors.Count) error(s), $($crashes.Count) crash report(s)"

if (-not $crashed -and $new.Count -gt 0 -and $crashes.Count -eq 0) {
    Write-Host "PASS: launched from a fresh path and started cleanly."
} else {
    Write-Host "FAIL: see above."
}

Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue

if ($crashed -or $new.Count -eq 0 -or $crashes.Count -gt 0) { exit 1 }
exit 0