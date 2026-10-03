# Zox release build: publish -> (optional) sign -> hash.
#
# Usage:
#   pwsh scripts/release.ps1                    # unsigned local release (no cert needed)
#   pwsh scripts/release.ps1 -Sign              # official release: publish + sign + verify + hashes
#                                               # (dist/ gets the SIGNED exe + SHA256SUMS.txt)
#
# Signing env vars (see sign-release.ps1): ZOX_SIGN_CERT, ZOX_SIGN_CERT_PASSWORD,
# ZOX_SIGN_THUMBPRINT, ZOX_TIMESTAMP_URL. Never committed.

[CmdletBinding()]
param(
    [switch]$Sign,
    [string]$Version = "",
    # Self-contained bundles the whole .NET runtime (~70 MB exe, runs on a
    # machine with no .NET installed). It is written to dist/Zox-standalone.exe
    # and deliberately does NOT overwrite dist/Zox.exe, which is the build
    # people actually run day to day.
    #
    # Default (like Bloxstrap): framework-dependent, ~7 MB, needs the free
    # .NET 8 Desktop Runtime on the target machine.
    [switch]$SelfContained
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path $PSScriptRoot -Parent
Push-Location $repoRoot
try {
    $extraArgs = @()
    if ($Version) { $extraArgs += @("-p:Version=$Version") }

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
    if (Test-Path $distExe) {
        try {
            $probe = [System.IO.File]::Open($distExe, "Open", "ReadWrite", "None")
            $probe.Close()
        }
        catch {
            $running = Get-Process -Name "Zox" -ErrorAction SilentlyContinue
            $who = if ($running) { "Zox is still running (PID $($running.Id -join ', '))." }
                   else { "Another program is holding the file open." }
            Write-Error @"
$distExe is locked and cannot be replaced.
$who Close the Zox window (or the launcher hub) and run this again.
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

    $publishDir = "src/Zox.App/bin/Release/net8.0-windows/win-x64/publish"
    $exe = Join-Path $publishDir "Zox.exe"
    if (-not (Test-Path $exe)) {
        Write-Error "Publish succeeded but Zox.exe not found at $exe"
    }

    if ($Sign) {
        Write-Host "Signing release (in place, before it is copied to dist/)..."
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
        $running = Get-Process -Name "Zox" -ErrorAction SilentlyContinue
        if ($running) {
            Write-Error @"
Could not update $distExe because Zox is still running (PID $($running.Id -join ', ')).
Close the Zox window (or the launcher hub) and run this again.
"@
        }
        throw
    }

    $sizeMb = [math]::Round((Get-Item $distExe).Length / 1MB, 1)
    $version = (Get-Item $distExe).VersionInfo.FileVersion
    Write-Host ""
    Write-Host "$distName ($sizeMb MB, version $version) copied to: $distExe"
    Write-Host "(also at: $exe)"
    if ($SelfContained) {
        Write-Host "dist/Zox.exe was left untouched - this is the standalone variant."
    }

    if ($Sign) {
        # The SHA-256 manifest the signer wrote travels with the binary, so the
        # folder people actually hand out can be verified without digging into
        # bin/ (and without a second hand-maintained hash step).
        $manifest = Join-Path $publishDir "SHA256SUMS.txt"
        if (Test-Path $manifest) {
            $distManifest = Join-Path $distDir "SHA256SUMS.txt"
            Copy-Item $manifest $distManifest -Force
            Write-Host "SHA256SUMS.txt copied to: $distManifest"
        }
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
