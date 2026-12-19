# Zox release signing script (Authenticode + RFC 3161 timestamping).
#
# Requirements:
#   - Windows SDK signtool on PATH (or set SIGNTOOL env var)
#   - A real Authenticode certificate. THIS SCRIPT CONTAINS NO CREDENTIALS.
#
# Certificate sources (set what matches your setup):
#   ZOX_SIGN_CERT            path to .pfx file            (file-based flow)
#   ZOX_SIGN_CERT_PASSWORD   password for the .pfx        (file-based flow)
#   ZOX_SIGN_THUMBPRINT      cert thumbprint in a cert store (store-based flow)
#   ZOX_SIGN_STORE           store name, default "My" (CurrentUser)
#   ZOX_TIMESTAMP_URL        RFC 3161 timestamp server
#                            (default: http://timestamp.digicert.com)
#
# Nothing here prints or logs secret values.

[CmdletBinding()]
param(
    [string]$PublishDir = "src/Zox.App/bin/Release/net8.0-windows/win-x64/publish",
    # Explicit files to sign. When set, PublishDir is ignored.
    [string[]]$Files = @(),
    # Optional path for the SHA-256 manifest. Written only when set.
    [string]$ManifestPath = ""
)

$ErrorActionPreference = "Stop"

# --- locate signtool -------------------------------------------------------
$signtool = $env:SIGNTOOL
if (-not $signtool) {
    $candidates = @(
        (Get-Command signtool.exe -ErrorAction SilentlyContinue)?.Source
    ) + @(
        Get-ChildItem "C:\Program Files (x86)\Windows Kits\10\bin" -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match "x64" } |
            Sort-Object FullName -Descending |
            Select-Object -First 1 -ExpandProperty FullName
    )
    $signtool = $candidates | Where-Object { $_ } | Select-Object -First 1
}
if (-not $signtool) {
    Write-Error "signtool.exe not found. Install the Windows SDK or set `$env:SIGNTOOL."
}

# --- certificate configuration (never hardcoded) ---------------------------
$certPath     = $env:ZOX_SIGN_CERT
$certPassword = $env:ZOX_SIGN_CERT_PASSWORD
$thumbprint   = $env:ZOX_SIGN_THUMBPRINT
$storeName    = if ($env:ZOX_SIGN_STORE) { $env:ZOX_SIGN_STORE } else { "My" }
$timestampUrl = if ($env:ZOX_TIMESTAMP_URL) { $env:ZOX_TIMESTAMP_URL } else { "http://timestamp.digicert.com" }

if (-not $certPath -and -not $thumbprint) {
    Write-Error @"
No certificate configured.
Set ZOX_SIGN_CERT + ZOX_SIGN_CERT_PASSWORD (pfx flow) or
ZOX_SIGN_THUMBPRINT (certificate store flow).
Never commit these values - use CI secrets or your local environment.
"@
}

# --- locate artifacts ------------------------------------------------------
if ($Files.Count -gt 0) {
    $targets = @()
    foreach ($f in $Files) {
        if (-not (Test-Path -LiteralPath $f)) {
            Write-Error "File to sign not found: $f"
        }
        $targets += Get-Item -LiteralPath $f
    }
}
else {
    if (-not (Test-Path $PublishDir)) {
        Write-Error "Publish dir not found: $PublishDir — run scripts/release.ps1 first."
    }

    # Everything we distribute that is PE-executable gets signed.
    $targets = @(
        Get-ChildItem $PublishDir -Filter *.exe -File
    ) | Where-Object { $_ -is [System.IO.FileInfo] }
}

if (-not $targets -or $targets.Count -eq 0) {
    Write-Error "No .exe files found to sign."
}

Write-Host "Signing $($targets.Count) executable(s)"

# --- sign ------------------------------------------------------------------
foreach ($exe in $targets) {
    $args = @("sign", "/fd", "SHA256", "/td", "SHA256", "/tr", $timestampUrl)

    if ($certPath) {
        $args += @("/f", $certPath)
        if ($certPassword) {
            $args += @("/p", $certPassword)
        }
    }
    else {
        $args += @("/sha1", $thumbprint, "/s", $storeName)
    }

    $args += $exe.FullName

    Write-Host "  signing $($exe.Name)"
    & $signtool @args
    if ($LASTEXITCODE -ne 0) {
        Write-Error "Signing FAILED for $($exe.Name) (signtool exit $LASTEXITCODE). Release aborted."
    }
}

# --- verify ----------------------------------------------------------------
Write-Host "Verifying signatures + timestamp..."
foreach ($exe in $targets) {
    & $signtool @("verify", "/pa", "/all", $exe.FullName)
    if ($LASTEXITCODE -ne 0) {
        Write-Error "Signature VERIFICATION failed for $($exe.Name). Release aborted."
    }
}
Write-Host "All signatures verified."

# --- sha256 manifest -------------------------------------------------------
if ($ManifestPath) {
    $hashLines = foreach ($exe in $targets) {
        $h = (Get-FileHash $exe.FullName -Algorithm SHA256).Hash
        "$h  $($exe.Name)"
    }
    $hashLines | Set-Content $ManifestPath -Encoding ascii
    Write-Host "SHA-256 manifest written: $ManifestPath"
    Get-Content $ManifestPath
}
