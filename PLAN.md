# Zox — Project Plan

A modern Roblox launcher + FastFlag manager (Bloxstrap-style), brand: **Zox**.
Built in C# / .NET 8 + WPF (WPF-UI / lepoco) — same stack as Bloxstrap, which is
what produces the Voidstrap-like screenshot layout natively (FluentWindow,
NavigationView sidebar, card panels, toggles).

The existing Python injector (`../vanta_injector.py`) stays untouched as a
working reference; its engine logic is ported to C#.

---

## Stack

| Layer      | Choice |
|------------|--------|
| Runtime    | .NET 8 (net8.0-windows) |
| UI         | WPF + WPF-UI (lepoco) Fluent controls, CommunityToolkit.Mvvm |
| Icons      | Lucide (ISC license), bundled SVG/XAML, accent-recolored at runtime |
| Font       | Inter (OFL), bundled; Segoe UI Variable fallback |
| Build      | `dotnet publish` single-file self-contained exe, custom icon + version info |
| Admin      | app.manifest `requireAdministrator` (memory writes need it) |

## Solution layout

```
zox/
  src/Zox.App        WPF app
    LauncherWindow   first window: two big options (see Launcher hub)
    MainWindow       FluentWindow + NavigationView + bottom action bar
    Pages/           Home · FastFlags · FlagEditor · Presets · Settings · About
                     (Deployment is built in Core and has NO page yet — Phase 10.1)
    Assets/          icons, fonts, theme, default skin
  src/Zox.Core       UI-free class library
    Memory/          P/Invoke engine port of vanta_injector.py:
                     OpenProcess, Read/WriteProcessMemory, VirtualProtectEx
                     fallback, write-queue thread, read-back verify,
                     retry/backoff, restore-on-fail, re-assert sweeper,
                     safe value-buffer builder (pointer/garbage guards)
    Offsets/         3-source offset fetch + merge, last-good cache,
                     manual import (JSON/HPP/TXT), fuzzy resolution
    Flags/           prefix table, type inference, official flag list fetch,
                     preset store, Vanta importer
    Deployment/      Bloxstrap-style Roblox installer/updater (see below)
    Injection/       orchestrator + Roblox auto-inject watcher
    Launch/          bootstrapper discovery + launch
    Storage/         %LOCALAPPDATA%\Zox settings/presets/cache
  tests/Zox.Core.Tests   308 tests (8 live, opt-in)
  tools/                 dev diagnostics, not shipped: NavProbe + fresh-launch verifier
```

## Features

### 1. Launcher hub (first window)
Two options, as specified:
- **Launch Roblox** — starts Roblox from the selected source.
- **Open Manager** — full FastFlag manager app.

Bootstrapper sources are scanned and cached from `%LOCALAPPDATA%`:
- Default Roblox (`%LOCALAPPDATA%\Roblox\Versions\*\RobloxPlayerBeta.exe`)
- Voidstrap, Frostap, Bloxstrap folders (their custom version/layout dirs — on this
  machine Voidstrap uses `RblxVersions`, confirmed 2026-10-02, not `Versions`)
- Custom path picker

Selected source persisted; re-scan button in Settings.

### 2. Roblox auto-install / update (Bloxstrap mechanics, ported)
Flow verified against Bloxstrap's public wiki ("A deep dive on how the Roblox
bootstrapper works"):
1. `GET https://clientsettingscdn.roblox.com/v2/client-version/WindowsPlayer`
   → `clientVersionUpload` GUID; compare with installed `Versions\` dirs.
2. If changed: download `{guid}-rbxPkgManifest.txt` from
   `https://setup.rbxcdn.com/` (redundancy: `setup-ak.rbxcdn.com`,
   `setup-cfly.rbxcdn.com`, `roblox-setup.cachefly.net`, S3 origin).
3. Manifest is **plain text**, not binary. A `v0` header, then 4-line records:
   `package name` / `MD5 signature` / `packed bytes` / `uncompressed bytes`.
   *(An earlier draft of this file had the field order wrong — MD5 is second.)*
   Packages download from `{guid}-{filename}` and are verified against the MD5
   before being moved into the cache, which is keyed by the signature.
4. Only packages present in the package→directory map are extracted; the rest
   are skipped with a warning, matching Bloxstrap.
4. WebView2RuntimeInstaller.zip only extracted if WebView2 runtime missing.
5. Launch `RobloxPlayerBeta.exe --app` (or `roblox-player:` URI for direct
   game joins later).

### 3. FastFlag manager (port of vanta_injector.py feature set)
- Flag table: status per flag (OK / REVERTED / REJECTED / UNSAFE / NO OFFSET)
- Import / Merge JSON + drag-drop, official Roblox flag browser with search
- Inline value edit + auto-inject, Edit & Inject dialog
- Inject All / Selected, Re-inject, Verify All, Undo (pre-inject snapshot)
- Re-assert sweeper (interval + forever mode), VPEX bypass, verify writes,
  bool size 1/4, write/proxy delays, batch logging
- Presets (save/load/delete), overrides
- Offset manager UI: update / import / cached count, fuzzy-rescue toggle
- Roblox watcher: attach, PID display, auto-inject on detection

### 4. UI layout (screenshot-matching)
- Custom dark titlebar: logo, back/forward, page title, search, version badge,
  min/max/close
- Left sidebar (collapsible): Core → Home, FastFlags, Flag Editor, Presets;
  Configuration → Settings; About
- Card-based content panels: title + description + toggle rows
- Bottom action bar: Roblox status chip · Save and Launch · Save · Close
- Dark theme, accent color, Inter font, Lucide icons

### 5. Data
- `%LOCALAPPDATA%\Zox` — settings.json, flags.json, presets/, offset cache,
  official flag cache
- One-time import of existing Vanta data (`%LOCALAPPDATA%\Vanta`) if present

## Milestones

| #  | Deliverable |
|----|-------------|
| M0 | Solution scaffold + Zox.Core: memory engine + value guards ported, unit-tested, admin manifest. Prereq check: .NET 8 SDK installed |
| M1 | Launcher hub window + bootstrapper scan/cache (Roblox/Voidstrap/Frostap/custom) + Launch |
| M2 | Main shell: NavigationView sidebar, titlebar, theme, Inter + Lucide, Home page |
| M3 | FastFlags page: table, import/merge, inject + progress + live statuses |
| M4 | Deployment: version check → download/extract → auto-update + auto-inject watcher |
| M5 | Flag Editor / Presets / Settings pages, Vanta data import, polish |
| M6 | `dotnet publish` single-file exe (icon + version info) — ✅ done |
| M7 | Screen-by-screen redesign + feature growth — **next**, scoped in `PHASES.md` Phase 10 |

## What the plan asked for vs what shipped

Kept honest, because the gap between this list and the app is the interesting part.

**Shipped as specified:** the injection engine, offset manager with fuzzy rescue, presets,
settings, Vanta migration, both windows, packaging.

**Shipped but never clicked through by anyone:** the whole UI. Presets save/load/delete,
Flag Editor search/add, Settings save, Vanta import. Built to spec, unit-tested at the Core
level, and unexercised end to end.

**Built and verified but unreachable:** the Roblox install/update engine. `RobloxInstaller`,
`VersionCheck`, `PackageManifest`, `CdnClient` and `PackageMap` were verified against a real
218 MB install and are referenced nowhere in `src/Zox.App` — no page, no button, no sidebar
entry. First item in Phase 10.

**Not built:** drag-drop onto the flag table, inline single-flag edit, Edit & Inject dialog,
overrides as a distinct concept, channel support. All scheduled per screen in Phase 10.

## Open items
- ~~Exact package→directory table~~ — RESOLVED 2026-10-02, but NOT the way the plan
  assumed. Bloxstrap's own map is a single entry (`{"RobloxApp.zip": ""}`) and is
  wrong: RobloxApp.zip holds only 4 files and no content/shaders/ssl. The real map
  was derived from an actual install by opening the cached package zips and matching
  them against the extracted tree. See `Deployment/PackageMap.cs` and CODEBASE.md
  gotcha 11.
- ~~No install has ever been run by this code~~ — **RESOLVED 2026-10-02.** A full install ran
  for real: 22 packages, 218 MB, MD5-verified, all expected paths asserted against
  `PackageMap`. It also has no UI (see above).
- ~~The Phase 2 memory engine has never written to a live Roblox process~~ — **RESOLVED
  2026-10-02.** Attached to a real `RobloxPlayerBeta` and injected 5 DFInt MTU flags (5/5 OK,
  confirmed in-game), then exercised the re-assert sweeper and verify mode.
- The UI has still never been walked end to end by a person. This is the largest remaining
  risk in the project.
- Channel support (ZFeatureHarmony etc.) — scheduled for the launcher-hub pass, Phase 10.
