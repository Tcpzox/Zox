<div align="center">

# ZOX

**Your flags. Your rules.**

A Windows launcher and FastFlag manager for Roblox.

[![Latest release](https://img.shields.io/github/v/release/Tcpzox/Zox?sort=semver&style=flat-square&label=release&color=555)](https://github.com/Tcpzox/Zox/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/Tcpzox/Zox/total?style=flat-square&color=555)](https://github.com/Tcpzox/Zox/releases)
[![Platform: Windows x64](https://img.shields.io/badge/platform-Windows%20x64-555?style=flat-square)](https://github.com/Tcpzox/Zox/releases/latest)
[![License: Source-available](https://img.shields.io/badge/license-source--available-555?style=flat-square)](LICENSE)

**[Download ZOX (Zox-Setup.zip)](https://github.com/Tcpzox/Zox/releases/latest/download/Zox-Setup.zip)** &nbsp;·&nbsp; [Standalone — no .NET needed](https://github.com/Tcpzox/Zox/releases/latest/download/Zox-standalone.exe) &nbsp;·&nbsp; [All releases](https://github.com/Tcpzox/Zox/releases/latest) &nbsp;·&nbsp; [What's new](RELEASE_NOTES.md) &nbsp;·&nbsp; [YouTube](https://www.youtube.com/@tcpzox)

<br>

<img src="docs/screenshots/hero.jpg" alt="ZOX — Your flags. Your rules." width="100%">

</div>

## Overview

ZOX brings Roblox launching, FastFlag management and client configuration together in one Windows application. It works with existing Roblox installations, including those managed by third-party launchers.

Use the launcher to start Roblox, the full manager to configure and verify your FastFlags, or Mini Mode to keep ZOX running in the background with minimal distraction.

## Features

| Feature | Description |
| :--- | :--- |
| **Launcher Hub** | Detect existing Roblox installations, remember your preferred client and launch the newest version of that installation. |
| **Flag Manager** | Edit, enable, apply, undo and verify FastFlags with live, per-flag status. Preview / dry-run diff before writing, with changed, same, unsafe, missing-offset, collision and blacklisted states. Blacklist flags you never want applied. |
| **Write methods** | Selectable memory write path: Auto, NtWriteVirtualMemory, WriteProcessMemory, VirtualProtectEx, NtProtectVirtualMemory, direct syscall, or indirect syscall through ntdll's own `syscall; ret` gadget. Auto tries NtWrite, then indirect syscall, then NtProtect + NtWrite, then VirtualProtectEx. |
| **Panic restore** | Global panic key (F10 by default, rebindable) restores every injected flag, pauses re-assert, switches off every Unfair feature, and unfreezes the client in one press. |
| **FastFlag Library** | Explore 23,000+ flags from the community tracker or define your own flag names and values. |
| **Presets** | Save and organize configurations. Load presets by replacing or merging your current flag list. Includes one-time import from a Python injector. |
| **Offsets** | Import or fetch offset tables, with fuzzy resolution designed to improve resilience across Roblox client updates. |
| **Auto-inject** | Automatically apply configured flags when Roblox starts, with background re-assertion to keep them applied. |
| **Windows Tweaks** | Apply a selection of reversible system adjustments, each with its own undo action. |
| **Mini Mode** | Keep ZOX running in a compact background window while you play. |
| **Diagnostics** | View live logs and copy a support bundle containing the privacy-conscious device report (Windows, CPU, RAM, GPU, Roblox client), offsets and log tail. The **Test** page adds a first-run health check, a harmless live write-method test (writes the same bytes back), an injection doctor showing address, page protection, guards, table freshness and the last write path, and its own bundle copy. |
| **Support with ad** | Optional support link in About and Donate that can be used once every 24 hours, with a countdown timer after each click. |
| **Built-in Updates** | Check for new releases on startup and update directly from the application. |

## Screenshots

<table>
  <tr>
    <td width="50%"><img src="docs/screenshots/launcher.png" alt="ZOX Launcher Hub" width="100%"><br><sub><b>Launcher Hub</b></sub></td>
    <td width="50%"><img src="docs/screenshots/overview.png" alt="ZOX Overview" width="100%"><br><sub><b>Overview</b></sub></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/flag-manager.png" alt="ZOX Flag Manager" width="100%"><br><sub><b>Flag Manager</b></sub></td>
    <td><img src="docs/screenshots/settings.png" alt="ZOX Settings" width="100%"><br><sub><b>Settings</b></sub></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/tweaks.png" alt="ZOX Windows Tweaks" width="100%"><br><sub><b>Windows Tweaks</b></sub></td>
    <td><img src="docs/screenshots/mini-mode.png" alt="ZOX Mini Mode" width="100%"><br><sub><b>Mini Mode</b></sub></td>
  </tr>
</table>

## Download

**Recommended:** download [`Zox-Setup.zip`](https://github.com/Tcpzox/Zox/releases/latest/download/Zox-Setup.zip), extract it, and run `Zox-Setup.exe`. It installs ZOX with shortcuts and an uninstall entry. All three distributions contain the same application; pick another only if you have a reason to.

| Distribution | Approx. size | Runtime | Use it when |
| :--- | ---: | :--- | :--- |
| **`Zox-Setup.zip`** | 6.3 MB | Installer checks for .NET 8 Desktop Runtime | **Default.** Extract the zip and run `Zox-Setup.exe` — installs ZOX with shortcuts and an uninstall entry. |
| `Zox-standalone.exe` | 75.7 MB | Self-contained (no .NET install needed) | You don't have (or don't want to install) the .NET 8 Desktop Runtime, or you want a single portable exe. |
| `Zox.exe` | 8.8 MB | .NET 8 Desktop Runtime | Portable use on a PC that already has the required runtime. |

[All releases and their SHA-256 checksums](https://github.com/Tcpzox/Zox/releases/latest) live on GitHub. A winget manifest for `Tcpzox.Zox` is kept in [`packaging/winget`](packaging/winget) for `winget install Tcpzox.Zox` once accepted into the community repository.

**Requirements:** Windows x64 and administrator privileges. ZOX requests elevation because it writes FastFlags into the Roblox process's memory.

Release binaries are currently distributed unsigned, so Windows may show an "unknown publisher" SmartScreen prompt. Each release includes `SHA256SUMS.txt` for integrity verification and a GitHub build attestation; see [docs/signing.md](docs/signing.md) for the zero-cost signing routes and status. To verify a downloaded file, compare its SHA-256 hash with the corresponding entry in that file:

```powershell
Get-FileHash .\Zox.exe -Algorithm SHA256
```

> [!IMPORTANT]
> This GitHub repository is the **only official download source** for ZOX. Avoid third-party mirrors and unofficial builds. ZOX modifies the Roblox client; review the [disclaimer](#disclaimer) before use.
> Zox also does not collect any data. NOT a single byte of information leave your device.

## Privacy & local data

ZOX does not require an account and does not include telemetry or analytics.

Application data is stored locally in `%LOCALAPPDATA%\Zox\`.

| Data | Location |
| :--- | :--- |
| Application preferences | `settings.json` |
| FastFlag configuration | `flags.json` |
| Blocked flags | `blacklist.json` |
| Saved presets | `presets/` |
| Cached resources | `cache/` |
| Diagnostic logs | `logs/` |

Network access is limited to Roblox's CDN for installation and updates, offset table sources, the community FastFlag tracker, and GitHub's public releases API.

## Development status

ZOX is currently in early development (`0.1.x`). The core engine is covered by unit tests and has been verified against a live Roblox client. Some manager workflows have been tested at the core level but have not yet undergone full manual end-to-end validation.

See [RELEASE_NOTES.md](RELEASE_NOTES.md) for release changes, verified functionality and known limitations.

## Development

<details>
<summary><b>Build from source</b></summary>

<br>

**Prerequisites**

- Windows
- .NET 10 SDK for `Zox.slnx`
- .NET 8 runtime
- PowerShell 7

Clone the repository and run the tests:

```powershell
git clone https://github.com/Tcpzox/Zox.git
cd Zox
dotnet test Zox.slnx
```

Build the framework-dependent application and installer:

```powershell
pwsh scripts/release.ps1
```

Build the self-contained portable executable:

```powershell
pwsh scripts/release.ps1 -SelfContained -SkipSetup
```

Build artifacts are written to `dist/`.

Run the UI probes before opening a pull request (CI runs both on every push and PR):

```powershell
dotnet run --project tools/NavProbe   # resource keys, real windows, contrast, transitions
dotnet run --project tools/UiSmoke    # every page loads, every dropdown opens/selects, no binding errors
```

`docs/manual-test.md` is the short human checklist for things a test machine without Roblox cannot cover.

The installer deliberately targets .NET Framework 4.8 so it can run on systems that do not already have .NET 8 installed. It ships in `Zox-Setup.zip` beside `Zox.exe` and its own DLLs: it never embeds or downloads the app, and when the runtime is missing it opens Microsoft's official download page.

</details>

<details>
<summary><b>Project structure</b></summary>

<br>

```text
Zox/
├── src/
│   ├── Zox.App     WPF application and interface
│   └── Zox.Core    UI-independent engine, flags, offsets and deployment
├── installer       .NET Framework 4.8 installer and uninstaller
├── tests           xUnit tests for Zox.Core
├── tools           Developer diagnostics, not included in releases
├── branding        Logo assets and icon generator
└── docs            Documentation and screenshots
```

</details>

<details>
<summary><b>Release process</b></summary>

<br>

GitHub Actions handles release builds through `.github/workflows/release.yml`. Pushing a version tag triggers the Windows build pipeline, runs tests, packages all three distributions, generates `SHA256SUMS.txt` and publishes the release.

```powershell
git tag v0.1.1
git push origin v0.1.1
```

For signed builds, configure the `ZOX_SIGN_*` environment variables with a signing certificate and run:

```powershell
pwsh scripts/release.ps1 -Sign
```

This enables Authenticode signing and generates the SHA-256 manifest. Signing certificates must never be committed to the repository.

</details>

## License

ZOX is **source-available, not open source**. The source is available for inspection, learning, and building and running ZOX for personal use, subject to the [LICENSE](LICENSE).

The license restricts copying the code into other projects, redistribution, rebranding, commercial use, de-obfuscation or reverse engineering of release binaries, and using AI tools to reconstruct the code.

Permitted derivative work must retain the following attribution:

> Built on Zox by Tcpzox — https://github.com/Tcpzox/Zox

For permissions beyond the license, [open an issue](https://github.com/Tcpzox/Zox/issues). MIT-licensed components and their respective notices are documented in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Disclaimer

ZOX is an independent third-party application. It is not affiliated with, endorsed by, or supported by Roblox Corporation.

ZOX modifies the running Roblox client by writing FastFlags into its memory. This may violate the [Roblox Terms of Use](https://en.help.roblox.com/hc/en-us/articles/115004647846). Roblox client updates may also affect compatibility, injection behavior or flag functionality.

**Use ZOX at your own risk and on your own account.** The author accepts no liability for account restrictions, lost data or other damages, as described in the license.

---

<div align="center">
  <sub>Developed by <a href="https://github.com/Tcpzox">Tcpzox</a> · Your flags. Your rules.</sub>
</div>
