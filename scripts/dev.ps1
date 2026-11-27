# Zox dev loop: build -> (test) -> run -> tail the log, in one command.
#
# Usage:
#   pwsh scripts/dev.ps1                  # clean, build, launch, follow the log
#   pwsh scripts/dev.ps1 -SkipTests       # skip the unit tests
#   pwsh scripts/dev.ps1 -NoBuild         # reuse the existing build
#   pwsh scripts/dev.ps1 -NoClean         # incremental build (faster loop)
#   pwsh scripts/dev.ps1 -SelfContained   # slow: publishes dist/Zox-standalone.exe, then
#                                         # runs THAT (needs no .NET 8 Desktop Runtime)
#
# Ctrl+C stops following the log; it does NOT kill Zox. Close the window
# (or use Stop-Zox below) when you are done.
#
# The log is the only way to see what Zox is doing without looking at it, so
# this script always prints the path up front and tails it after launch.

[CmdletBinding()]
param(
    [switch]$SkipTests,
    [switch]$NoBuild,
    [switch]$NoClean,
    [switch]$SelfContained
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path $PSScriptRoot -Parent
Push-Location $repoRoot
try {
    $solution = "Zox.slnx"
    # The standalone path publishes Zox.App in Release; everything else is Debug.
    $testConfig = if ($SelfContained) { "Release" } else { "Debug" }

    # ------------------------------------------------------------ build
    if (-not $NoBuild) {
        if (-not $NoClean) {
            Write-Host "Cleaning stale XAML markup caches (they poison MC3072 / MC6024)..."
            foreach ($p in @("src/Zox.App", "src/Zox.Core", "tests/Zox.Core.Tests")) {
                $obj = Join-Path $repoRoot "$p/obj"
                if (Test-Path $obj) { Remove-Item $obj -Recurse -Force }
            }
        }

        if ($SelfContained) {
            # This used to point at bin/Release/.../publish/Zox.exe, which
            # nothing in dev.ps1 ever produced - building here only ever made a
            # Debug exe, so on a fresh clone -SelfContained always died at
            # "Zox.exe not found ... build first". release.ps1 is the script
            # that actually publishes, so hand off to it instead of guessing.
            Write-Host "Publishing standalone build (scripts/release.ps1 -SelfContained)..."
            & (Join-Path $PSScriptRoot "release.ps1") -SelfContained
        }
        else {
            Write-Host "Building Zox (Debug)..."
            # The SOLUTION, not just Zox.App. Building the app on its own never
            # restores tests/Zox.Core.Tests, and the "--no-build" test run below
            # then found no test project, ran ZERO tests and exited 0 - so
            # "Running tests..." scrolled past, the loop looked green, and
            # nothing had been tested. See CODEBASE.md gotcha 35.
            dotnet build $solution -c Debug
        }
        if ($LASTEXITCODE -ne 0) { Write-Error "Build failed (exit $LASTEXITCODE)." }
    }

    # ------------------------------------------------------------ test
    if (-not $SkipTests) {
        Write-Host "Running tests..."
        # --no-build is only honest when the step above genuinely built the test
        # project. The standalone path publishes in Release and never touches
        # tests, so it has to build them here.
        $testArgs = @("test", $solution, "-c", $testConfig)
        if (-not $SelfContained) { $testArgs += "--no-build" }

        # Capture stdout only - NOT "2>&1". This script runs with
        # $ErrorActionPreference = "Stop", and under that preference redirecting
        # a native command's stderr turns the first stderr line into a
        # terminating NativeCommandError. stderr stays on the console, where a
        # real failure is readable anyway.
        $testOutput = (& dotnet @testArgs | Out-String)
        Write-Host $testOutput.TrimEnd()

        if ($LASTEXITCODE -ne 0) { Write-Error "Tests failed (exit $LASTEXITCODE)." }

        # Belt and braces. `dotnet test --no-build` against a project that was
        # never built prints NOTHING and exits 0, so a passing exit code is not
        # proof that any test ran. A green summary must never be able to mean
        # "zero tests".
        $total = [regex]::Match($testOutput, 'Total:\s*(\d+)')
        if (-not $total.Success -or [int]$total.Groups[1].Value -le 0) {
            Write-Error @"
dotnet test ran NO tests (see the output above).
The test project was most likely never built - this is the silent no-op that
used to make dev.ps1 report a green run without testing anything.
"@
        }
    }

    # ------------------------------------------------------------ run
    # -SelfContained runs the artifact release.ps1 just produced, so what you
    # launch is exactly what ships.
    $exe = if ($SelfContained) {
        "dist/Zox-standalone.exe"
    }
    else {
        "src/Zox.App/bin/Debug/net8.0-windows/Zox.exe"
    }
    $exe = Join-Path $repoRoot $exe

    if (-not (Test-Path $exe)) {
        $how = if ($SelfContained) { "publish first (drop -NoBuild)" } else { "build first (drop -NoBuild)" }
        Write-Error "$exe not found - $how."
    }

    # The log file for TODAY, resolved before launch so it is on screen even
    # if the app dies on startup.
    $logDir = Join-Path $env:LOCALAPPDATA "Zox/logs"
    $logFile = Join-Path $logDir ("{0}.log" -f (Get-Date -Format "yyyy-MM-dd"))
    Write-Host ""
    Write-Host "Log: $logFile"
    Write-Host "Launching Zox (a UAC prompt is expected - the app manifest asks for elevation)..."

    Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe -Parent) | Out-Null

    if (-not (Test-Path $logFile)) {
        # AppPaths creates it on first write; give the process a moment.
        Start-Sleep -Milliseconds 800
    }

    Write-Host "--- following log, Ctrl+C to stop ---"
    if (Test-Path $logFile) {
        Get-Content $logFile -Wait -Tail 25
    }
    else {
        Write-Warning "Log file $logFile does not exist yet - the app may have failed to start."
    }
}
finally {
    Pop-Location
}