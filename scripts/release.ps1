# Zox release build: publish -> (optional) sign -> hash.
#
# Usage:
#   pwsh scripts/release.ps1                    # unsigned local release (no cert needed)
#   pwsh scripts/release.ps1 -Sign              # official release: publish + sign + verify + hashes
#                                               # (dist/ gets the SIGNED exe + SHA256SUMS.txt)
#   pwsh scripts/release.ps1 -NoObfuscate       # skip obfuscation (quick dev artifact)
#   pwsh scripts/release.ps1 -SkipSetup         # skip building the installer
#
# Every release is OBFUSCATED by default (scripts/obfuscate.ps1, Obfuscar):
# private members renamed and strings hidden in both Zox assemblies before
# the single-file bundle is built, so a decompiled release does not read like
# the source. Use -NoObfuscate only for throwaway local builds.
#
# Signing env vars (see sign-release.ps1): ZOX_SIGN_CERT, ZOX_SIGN_CERT_PASSWORD,
# ZOX_SIGN_THUMBPRINT, ZOX_TIMESTAMP_URL. Never committed.

[CmdletBinding()]
param(
    [switch]$Sign,
    [switch]$NoObfuscate,
    [switch]$SkipSetup,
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

    # ---- obfuscation: bin first, then REBUNDLE ---------------------------
    # A single-file publish embeds the DLLs at bundle time, so obfuscating
    # after publish would only rewrite loose files nobody loads. Obfuscating
    # before publish would be lost entirely: `dotnet publish` RECOMPILES from
    # source into obj/ and the obfuscated bin output never reaches the
    # bundle. So: the publish above laid the assemblies in bin/, we swap the
    # obfuscated ones over them, and the --no-build publish below rebuilds
    # the bundle FROM the already-built output — same CLI behaviour the
    # Obfuscar issue-tracker worked out for exactly this layout.
    #
    # Skippable with -NoObfuscate for a quick unsigned dev artifact; it is
    # part of every real release.
    if (-not $NoObfuscate) {
        Write-Host ""
        Write-Host "Obfuscating (Obfuscar)..."
        & (Join-Path $PSScriptRoot "obfuscate.ps1") -BinDir $binDir

        Write-Host "Rebundling single-file exe from obfuscated output..."
        $rebundleArgs = @(
            "publish", "src/Zox.App/Zox.App.csproj",
            "-c", "Release", "-r", "win-x64",
            "-p:PublishSingleFile=true",
            "-p:PublishTrimmed=false",
            "-p:SelfContained=$selfContainedValue",
            "-p:IncludeNativeLibrariesForSelfExtract=true",
            "-p:EnableCompressionInSingleFile=$compression",
            "--no-build"
        )
        if ($Version) { $rebundleArgs += @("-p:Version=$Version") }
        dotnet @rebundleArgs
        if ($LASTEXITCODE -ne 0) {
            Write-Error "Rebundle publish failed (exit $LASTEXITCODE)."
        }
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
    # Built LAST and WITHOUT obfuscation (it shares no code with the app —
    # see installer/Zox.Setup.csproj — so there is nothing to protect and no
    # reason to risk it).
    #
    # ONE FILE, with the app inside it. Two things changed here and both were
    # bugs the owner could see:
    #
    #   1. It targets .NET Framework 4.8, so it RUNS on a machine with no
    #      .NET 8 — which is the entire job of an installer. The net8 build
    #      had to be self-contained (~70 MB) to manage that, and 70 MB is not
    #      an installer the owner is willing to ship. net48 is preinstalled
    #      on Windows 10 1809+ and 11.
    #   2. The app is EMBEDDED, not a payload/ folder beside it. A friend who
    #      was sent only Zox-Setup.exe used to get "Zox.exe was not found"
    #      and a dead Install button. One file cannot lose its second file.
    if (-not $SkipSetup) {
        Write-Host ""
        Write-Host "Building the installer (net48, obfuscated app embedded)..."

        # The payload is the just-published app: the obfuscated bundle when
        # one was made, which is what landed in dist/. A -SelfContained
        # release puts a 75 MB app in $exe, and wrapping THAT would ship an
        # 88 MB installer — so a standalone release reuses the small
        # framework-dependent dist/Zox.exe it already has.
        # ABSOLUTE, always. The csproj embeds this with
        # <EmbeddedResource Include="$(ZoxPayload)" Condition="Exists(...)" />,
        # and MSBuild resolves a relative path against the INSTALLER's folder,
        # not the repo root. A relative value there is not an error — Exists()
        # is simply false, the resource is never embedded, and the build stays
        # green while the installer ships with no app in it. Resolve-Path is
        # the difference between a working installer and a 5 MB decoy.
        $payloadExe = (Resolve-Path -LiteralPath $exe).Path
        if ($SelfContained) {
            $distExe = Join-Path $distDir "Zox.exe"
            if (Test-Path $distExe) {
                $payloadExe = (Resolve-Path -LiteralPath $distExe).Path
            }
            else {
                Write-Warning "No framework-dependent dist/Zox.exe to embed - run without -SelfContained first. Skipping the installer."
                $payloadExe = $null
            }
        }

        if ($payloadExe) {
            # The property is passed as ONE token with the variable inside the
            # quotes. `-p:ZoxPayload="$payloadExe"` looks equivalent and is not:
            # PowerShell hands the quotes through, MSBuild sees a path with
            # quotes in it, Exists() fails, and the resource is silently never
            # embedded. That shipped a 5.4 MB installer with no app inside it —
            # the size guard below is what turns that silence into an error.
            dotnet publish installer/Zox.Setup.csproj `
                -c Release `
                "-p:ZoxPayload=$payloadExe" `
                @extraArgs
            if ($LASTEXITCODE -ne 0) {
                Write-Error "Installer publish failed (exit $LASTEXITCODE)."
            }

            $setupOut = "installer/bin/Release/net48/publish"
            $distSetup = Join-Path $distDir "Zox-Setup.exe"

            Copy-Item (Join-Path $setupOut "Zox.Setup.exe") $distSetup -Force

            $setupMb = [math]::Round((Get-Item $distSetup).Length / 1MB, 1)
            $appMb = [math]::Round((Get-Item $payloadExe).Length / 1MB, 1)

            # PROVE the app is inside it. An installer that builds fine and
            # installs nothing is the exact failure this whole step exists to
            # prevent, and it is invisible in the build log — a missing
            # EmbeddedResource is not a warning.
            $setupBytes = (Get-Item $distSetup).Length
            $payloadBytes = (Get-Item $payloadExe).Length
            if ($setupBytes -lt ($payloadBytes + 1MB)) {
                Write-Error @"
Zox-Setup.exe is $setupMb MB, which cannot contain a $appMb MB Zox.exe.
The embedded payload did not make it in. Do not ship that file.
"@
            }

            Write-Host "Zox-Setup.exe ($setupMb MB, carries Zox.exe $appMb MB) copied to: $distSetup"
            Write-Host "(one file - hand it over as-is, no folder and no payload to lose)"

            # dist/payload/ was how the OLD installer found the app. Nothing
            # reads it now, so say so rather than leaving a stale 7 MB copy
            # looking load-bearing.
            $stalePayload = Join-Path $distDir "payload"
            if (Test-Path $stalePayload) {
                Write-Host "Note: $stalePayload is no longer used - the payload lives inside Zox-Setup.exe now."
            }
        }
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
