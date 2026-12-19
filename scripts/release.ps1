# Zox release build: publish -> (optional) sign -> hash.
#
# Usage:
#   pwsh scripts/release.ps1                    # unsigned local release (no cert needed)
#   pwsh scripts/release.ps1 -Sign              # official release: publish + sign + verify + hashes
#                                               # (dist/ gets the SIGNED exe + SHA256SUMS.txt)
#   pwsh scripts/release.ps1 -SkipSetup         # skip building the installer
#
# Signing env vars (see sign-release.ps1): ZOX_SIGN_CERT, ZOX_SIGN_CERT_PASSWORD,
# ZOX_SIGN_THUMBPRINT, ZOX_TIMESTAMP_URL. Never committed.

[CmdletBinding()]
param(
    [switch]$Sign,
    [switch]$SkipSetup,
    [string]$Version = "",
    # Self-contained bundles the whole .NET runtime (~70 MB exe, runs on a
    # machine with no .NET installed). It is written to dist/Zox-standalone.exe
    # and deliberately does NOT overwrite dist/Zox.exe, which is the build
    # people actually run day to day.
    #
    # Default: framework-dependent, ~7 MB, needs the free
    # .NET 8 Desktop Runtime on the target machine.
    [switch]$SelfContained
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path $PSScriptRoot -Parent
Push-Location $repoRoot
try {
    $extraArgs = @()
    if ($Version) { $extraArgs += @("-p:Version=$Version") }

    # Kill any running Zox processes before starting the build
    # This ensures a clean build and avoids file lock issues
    $running = Get-Process -Name "Zox" -ErrorAction SilentlyContinue
    if ($running) {
        Write-Host "Killing running Zox processes (PID $($running.Id -join ', '))..."
        $running | Stop-Process -Force
        Start-Sleep -Milliseconds 500
    }

    if ($SelfContained) {
        Write-Host "Publishing Zox (win-x64, SELF-CONTAINED single-file)..."
    }
    else {
        Write-Host "Publishing Zox (win-x64, framework-dependent single-file)..."
    }

    # Where this build lands in dist/. The standalone variant gets its own name
    # so a 70 MB artifact can never quietly replace the 7 MB build people run
    # every day.
    $distDir = Join-Path $repoRoot "dist"
    $distName = if ($SelfContained) { "Zox-standalone.exe" } else { "Zox.exe" }
    $distExe = Join-Path $distDir $distName

    # Fail BEFORE the publish, not after. Publishing takes a minute or two and
    # the overwhelmingly common failure is that the exe we are about to
    # overwrite is still running (Windows locks a running image). Finding that
    # out at the Copy-Item at the very end throws away the whole build.
    # Note: -KillRunning handles this at the start now, so we just check the lock.
    if (Test-Path $distExe) {
        try {
            $probe = [System.IO.File]::Open($distExe, "Open", "ReadWrite", "None")
            $probe.Close()
        }
        catch {
            Write-Error @"
$distExe is locked and cannot be replaced.
Close the Zox window (or the launcher hub) and run this again.
Use -KillRunning to forcefully terminate running processes.
"@
        }
    }

    # Single-file compression is only legal for a self-contained bundle
    # (NETSDK1176). Both of the flags below had to be passed together: the
    # script used to set only the compression flag, so "-SelfContained"
    # produced a framework-dependent build and then failed. It is a -p: global
    # property, so it beats the csproj's <SelfContained>false</SelfContained>.
    $compression = if ($SelfContained) { "true" } else { "false" }
    $selfContainedValue = if ($SelfContained) { "true" } else { "false" }

    dotnet publish src/Zox.App/Zox.App.csproj `
        -c Release -r win-x64 `
        -p:PublishSingleFile=true `
        -p:PublishTrimmed=false `
        -p:SelfContained=$selfContainedValue `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=$compression `
        @extraArgs
    if ($LASTEXITCODE -ne 0) {
        Write-Error "dotnet publish failed (exit $LASTEXITCODE)."
    }

    $binDir = "src/Zox.App/bin/Release/net8.0-windows/win-x64"
    $publishDir = Join-Path $binDir "publish"
    $exe = Join-Path $publishDir "Zox.exe"
    if (-not (Test-Path $exe)) {
        Write-Error "Publish succeeded but Zox.exe not found at $exe"
    }

    if ($Sign -and -not $SelfContained) {
        # sign-release.ps1 signs every .exe in the publish directory and writes
        # SHA256SUMS.txt beside it, so dist/ can be filled from an artifact that
        # is already signed. Doing it the other way round shipped an UNSIGNED
        # dist/Zox.exe from a "-Sign" release: the copy happened first and the
        # signer only rewrote the copy inside bin/.
        #
        # Deliberately no $LASTEXITCODE check: this is a .ps1, not a native exe,
        # so $LASTEXITCODE would still hold dotnet publish's 0 and the check
        # could only ever be theatre. sign-release.ps1 fails closed instead
        # (Write-Error under $ErrorActionPreference = "Stop").
        & (Join-Path $PSScriptRoot "sign-release.ps1") -PublishDir $publishDir
    }

    # Copy to an easy-to-find dist/ folder at the repo root.
    New-Item -ItemType Directory -Force -Path $distDir | Out-Null
    try {
        Copy-Item $exe $distExe -Force
    }
    catch {
        # By far the most common cause: the previous build is still open. Say so
        # plainly instead of dumping a Copy-Item stack trace at the user.
        # Note: -KillRunning handles this at the start now.
        Write-Error @"
Could not update $distExe - file is locked.
Close the Zox window (or the launcher hub) and run this again.
Use -KillRunning to forcefully terminate running processes.
"@
    }

    $sizeMb = [math]::Round((Get-Item $distExe).Length / 1MB, 1)
    $version = (Get-Item $distExe).VersionInfo.FileVersion
    Write-Host ""
    Write-Host "$distName ($sizeMb MB, version $version) copied to: $distExe"
    Write-Host "(also at: $exe)"
    if ($SelfContained) {
        Write-Host "dist/Zox.exe was left untouched - this is the standalone variant."
    }

    # ---- the installer ----------------------------------------------------
    # Built LAST and separately: it shares no code with the app (see
    # installer/Zox.Setup.csproj).
    #
    # IT TARGETS .NET FRAMEWORK 4.8, so it RUNS on a machine with no .NET 8 —
    # which is the entire job of an installer. net48 is preinstalled on
    # Windows 10 1809+ and 11.
    #
    # IT DOES NOT EMBED Zox.exe. An exe hidden inside another exe and written
    # to disk looks like a dropper to antivirus (it caused a Trojan warning on
    # Zox-Setup.exe). The installer downloads Zox.exe from this version's
    # GitHub release and checks its SHA-256 against the release's
    # SHA256SUMS.txt, so the install needs an internet connection. A dev build
    # with a sidecar Zox.exe next to the installer still works without one.
    if (-not $SkipSetup) {
        Write-Host ""
        Write-Host "Building the installer (net48 downloader)..."

        dotnet publish installer/Zox.Setup.csproj `
            -c Release `
            @extraArgs
        if ($LASTEXITCODE -ne 0) {
            Write-Error "Installer publish failed (exit $LASTEXITCODE)."
        }

        $setupOut = "installer/bin/Release/net48/publish"
        $distSetup = Join-Path $distDir "Zox-Setup.exe"

        Copy-Item (Join-Path $setupOut "Zox.Setup.exe") $distSetup -Force

        $setupMb = [math]::Round((Get-Item $distSetup).Length / 1MB, 1)
        Write-Host "Zox-Setup.exe ($setupMb MB, downloads $distName from GitHub) copied to: $distSetup"

        # The installer itself needs its own signature.
        if ($Sign) {
            Write-Host "Signing dist/Zox-Setup.exe..."
            & (Join-Path $PSScriptRoot "sign-release.ps1") -Files @($distSetup)
        }

        # dist/payload/ was how the OLD installer found the app. Nothing
        # reads it now, so say so rather than leaving a stale copy looking
        # load-bearing.
        $stalePayload = Join-Path $distDir "payload"
        if (Test-Path $stalePayload) {
            Write-Host "Note: $stalePayload is no longer used - the installer downloads the app from GitHub now."
        }
    }

    if ($Sign) {
        # A standalone build is signed here, after it is copied to dist/, so
        # the file people download is the one with the signature.
        if ($SelfContained) {
            Write-Host "Signing dist/$distName..."
            & (Join-Path $PSScriptRoot "sign-release.ps1") -Files @($distExe)
        }

        # One manifest over everything in dist/, so a dispatch run (which skips
        # the workflow Checksums step) still ships a complete hash list.
        $distExecutables = Get-ChildItem $distDir -Filter *.exe -File
        $distManifest = Join-Path $distDir "SHA256SUMS.txt"
        $distExecutables | ForEach-Object {
            "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower())  $($_.Name)"
        } | Set-Content $distManifest -Encoding ascii
        Write-Host "SHA256SUMS.txt written to: $distManifest"
        Write-Host "Signed release complete: $distExe"
    }
    else {
        Write-Host "Unsigned build complete (development release): $distExe"
        Write-Host "For an official signed release: pwsh scripts/release.ps1 -Sign"
    }
}
finally {
    Pop-Location
}
