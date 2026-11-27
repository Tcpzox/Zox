# Obfuscate the release binaries with Obfuscar.
#
# Usage:
#   pwsh scripts/obfuscate.ps1 -BinDir src/Zox.App/bin/Release/net8.0-windows/win-x64
#
# What it does:
#   1. Installs the Obfuscar.GlobalTool local tool into tools/ (once).
#   2. Generates an obfuscar.xml with ABSOLUTE paths (Obfuscar rejects
#      relative ones), pointing at both Zox assemblies.
#   3. Runs it, copies the obfuscated assemblies back over the build output,
#      and keeps Mapping.txt in artifacts/obfuscation/ so a crash log from a
#      friend's machine can be de-obfuscated by the owner.
#
# WHY THIS SHAPE (learned the hard way, see PHASES.md gotchas):
#   * Zox.Core KEEPS its public API (KeepPublicApi=true). System.Text.Json
#     serialises FlagEntry/ClientVersion/etc. by PROPERTY NAME at runtime —
#     renaming those properties would silently corrupt every flags.json,
#     preset and offset cache the app writes. The names must survive.
#   * Zox.App KEEPS its public API too, for the BAML trap: the compiled XAML
#     inside the assembly references page/window/event-handler types BY NAME.
#     Obfuscar skips "many" WPF classes, but the FAQ itself warns the ILSpy
#     BAML library does not catch all of them, and one miss is a
#     XamlParseException at window load while the build stays green.
#     So the App assembly gets: private-member renaming (class members, not
#     type names) + string encryption + control-flow optimisation. The
#     decompiled source the friend made reads far less like the original.
#   * Strings are hidden on BOTH assemblies: they are most of what a
#     decompiler makes readable, and HideStrings does not touch any name.
#
# Returns 0 on success; release.ps1 treats anything else as fatal.

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$BinDir,

    # Where Mapping.txt lands. Keep beside the repo, out of git.
    [string]$MapDir = "artifacts/obfuscation"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path $PSScriptRoot -Parent
Push-Location $repoRoot
try {
    $BinDir = (Resolve-Path $BinDir).Path

    # ---- 1. the tool ----------------------------------------------------
    $toolDir = Join-Path $repoRoot "tools/obfuscar"
    $obfuscar = Join-Path $toolDir "obfuscar.console.exe"
    if (-not (Test-Path $obfuscar)) {
        Write-Host "Installing Obfuscar.GlobalTool (local tool, first run only)..."
        New-Item -ItemType Directory -Force -Path $toolDir | Out-Null
        # Pinned: 2.2.x is the Mono.Cecil line with the long WPF track record;
        # 3.0 betas hard-require absolute paths and change skip behaviour.
        dotnet tool install Obfuscar.GlobalTool --tool-path $toolDir --version 2.2.50
        if ($LASTEXITCODE -ne 0) { Write-Error "dotnet tool install Obfuscar failed." }
    }

    # ---- 2. the config --------------------------------------------------
    # Absolute paths everywhere: Obfuscar 3.x REJECTS relative ones and 2.x
    # resolves them against the process CWD, which is not the repo root when
    # another script calls this one.
    $inPath  = $BinDir -replace '\\', '/'
    $outPath = Join-Path $BinDir "obfuscated" 
    $outPath = ($outPath -replace '\\', '/')
    if (Test-Path $outPath) { Remove-Item $outPath -Recurse -Force }

    # Obfuscar resolves dependencies through Mono.Cecil and knows NOTHING
    # about the runtime pack: without a hint it dies on the first WPF base
    # class ("Unable to resolve dependency: PresentationFramework"). Point it
    # at the installed WindowsDesktop.App 8.x shared framework (highest
    # version wins) and at the bin dir itself for the NuGet assemblies
    # (WPF-UI, CommunityToolkit) that sit beside the app output.
    $desktopDir = Get-ChildItem "C:\Program Files\dotnet\shared\Microsoft.WindowsDesktop.App" `
        -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -like "10.*" -or $_.Name -like "9.*" -or $_.Name -like "8.*" } |
        Sort-Object { [version]$_.Name } -Descending |
        Select-Object -First 1
    if ($null -eq $desktopDir) {
        Write-Error "No Microsoft.WindowsDesktop.App (8.x/9.x/10.x) found in Program Files\dotnet - cannot give Obfuscar a framework path."
    }
    $frameworkPath = $desktopDir.FullName -replace '\\', '/'

    $config = Join-Path $env:TEMP "zox-obfuscar.xml"
    @"
<?xml version="1.0"?>
<Obfuscator>
  <Var name="InPath" value="$inPath" />
  <Var name="OutPath" value="$outPath" />
  <Var name="KeepPublicApi" value="true" />
  <Var name="HidePrivateApi" value="true" />
  <Var name="RenameProperties" value="false" />
  <Var name="RenameEvents" value="false" />
  <Var name="RenameFields" value="true" />
  <Var name="UseUnicodeNames" value="false" />
  <Var name="HideStrings" value="true" />
  <Var name="OptimizeMethods" value="true" />
  <Var name="SuppressIldasm" value="true" />

  <AssemblySearchPath path="$frameworkPath" />
  <AssemblySearchPath path="$inPath" />

  <!-- The NavProbe smoke test navigates the manager window by reflecting
       on GoToPage BY NAME (ShowPage is public, so KeepPublicApi already
       spares it; GoToPage is private and would be renamed). Obfuscar's skip
       rules are SIG-scoped — "type=/name=" attributes are silently ignored,
       which is exactly how the first pass shipped a build the harness could
       not steer. Format: sig="method:Namespace.Type::Member". -->
  <Module file="$inPath/Zox.Core.dll">
    <SkipMethod sig="method:Zox.App.Windows.MainWindow::GoToPage" />
  </Module>
  <Module file="$inPath/Zox.dll">
    <SkipMethod sig="method:Zox.App.Windows.MainWindow::GoToPage" />
  </Module>
</Obfuscator>
"@ | Out-File -FilePath $config -Encoding UTF8

    # ---- 3. run + swap --------------------------------------------------
    Write-Host "Obfuscating Zox.Core.dll + Zox.dll..."
    & $obfuscar $config
    if ($LASTEXITCODE -ne 0) { Write-Error "Obfuscar failed (exit $LASTEXITCODE)." }

    # Copy back over EVERY path a later step might resolve the assemblies
    # from. The rebundle in release.ps1 (`dotnet publish --no-build`) takes
    # the app's own Zox.dll from Zox.App's win-x64 bin ($(TargetPath)), but
    # it resolves the ProjectReference Zox.Core.dll from ZOX.CORE'S OWN BIN
    # (GetTargetPath on the referenced project) — overwriting only the App
    # bin would ship an obfuscated Zox.dll wrapped around an UNobfuscated
    # Zox.Core.dll. Timestamps drive the up-to-date copy checks, and the
    # swapped files are newer than everything else, so every copy that
    # follows picks the obfuscated side.
    $swaps = @(
        (Join-Path $BinDir "Zox.dll"),
        (Join-Path $BinDir "Zox.Core.dll"),
        (Join-Path $repoRoot "src/Zox.Core/bin/Release/net8.0-windows/Zox.Core.dll"),
        (Join-Path $repoRoot "src/Zox.App/obj/Release/net8.0-windows/win-x64/Zox.dll"),
        (Join-Path $repoRoot "src/Zox.App/obj/Release/net8.0-windows/win-x64/Zox.Core.dll"),
        (Join-Path $repoRoot "src/Zox.Core/obj/Release/net8.0-windows/Zox.Core.dll")
    )
    foreach ($target in $swaps) {
        if (Test-Path $target) {
            $name = Split-Path $target -Leaf
            Copy-Item (Join-Path $outPath $name) $target -Force
        }
    }

    # The rename map, BEFORE the staging folder dies. Without it the owner
    # cannot read an obfuscated crash log; with it,
    # artifacts/obfuscation/Mapping.txt decodes every renamed symbol.
    $mapDir = Join-Path $repoRoot $MapDir
    New-Item -ItemType Directory -Force -Path $mapDir | Out-Null
    $mapOut = Join-Path $mapDir "Mapping.txt"
    if (Test-Path (Join-Path $outPath "Mapping.txt")) {
        Move-Item (Join-Path $outPath "Mapping.txt") $mapOut -Force
    }

    Remove-Item $outPath -Recurse -Force

    Write-Host "Obfuscated assemblies written over $BinDir"
    if (Test-Path $mapOut) { Write-Host "Symbol map: $mapOut" }
}
finally {
    Pop-Location
}
