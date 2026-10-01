# Zox release build: publish -> (optional) sign -> hash.
#
# Usage:
#   pwsh scripts/release.ps1                    # unsigned local release (no cert needed)
#   pwsh scripts/release.ps1 -Sign              # official release: publish + sign + verify + hashes
#
# Signing env vars (see sign-release.ps1): ZOX_SIGN_CERT, ZOX_SIGN_CERT_PASSWORD,
# ZOX_SIGN_THUMBPRINT, ZOX_TIMESTAMP_URL. Never committed.

[CmdletBinding()]
param(
    [switch]$Sign,
    [string]$Version = ""
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path $PSScriptRoot -Parent
Push-Location $repoRoot
try {
    $extraArgs = @()
    if ($Version) { $extraArgs += @("-p:Version=$Version") }

    Write-Host "Publishing Zox (win-x64, self-contained single-file)..."
    dotnet publish src/Zox.App/Zox.App.csproj `
        -c Release -r win-x64 `
        --self-contained true `
        -p:PublishSingleFile=true `
        -p:PublishTrimmed=false `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        @extraArgs
    if ($LASTEXITCODE -ne 0) {
        Write-Error "dotnet publish failed (exit $LASTEXITCODE)."
    }

    $publishDir = "src/Zox.App/bin/Release/net8.0-windows/win-x64/publish"
    $exe = Join-Path $publishDir "Zox.exe"
    if (-not (Test-Path $exe)) {
        Write-Error "Publish succeeded but Zox.exe not found at $exe"
    }

    # Copy to an easy-to-find dist/ folder at the repo root
    $distDir = Join-Path $repoRoot "dist"
    New-Item -ItemType Directory -Force -Path $distDir | Out-Null
    Copy-Item $exe (Join-Path $distDir "Zox.exe") -Force
    $distExe = Join-Path $distDir "Zox.exe"

    $sizeMb = [math]::Round((Get-Item $distExe).Length / 1MB, 1)
    Write-Host ""
    Write-Host "Zox.exe ($sizeMb MB) copied to: $distExe"
    Write-Host "(also at: $exe)"

    if ($Sign) {
        Write-Host "Signing release..."
        & (Join-Path $PSScriptRoot "sign-release.ps1") -PublishDir $publishDir
        if ($LASTEXITCODE -ne 0) {
            Write-Error "Signing stage failed."
        }
    }
    else {
        Write-Host "Unsigned build complete (development release)."
        Write-Host "For an official signed release: pwsh scripts/release.ps1 -Sign"
    }
}
finally {
    Pop-Location
}
