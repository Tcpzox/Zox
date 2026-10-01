# Zox — Codebase Map

Read this file first. It tells you what every file contains so you don't
have to re-explore the project. Keep it updated when adding/moving files.

**Last updated:** after Phase 2 (commit f06e8a2). Status: Phases 0–2 done.

---

## What Zox is

A Windows launcher + FastFlag manager for Roblox (Bloxstrap-style), brand
"Zox". Two windows: a launcher hub (Launch Roblox / Open Manager) and a
manager with sidebar navigation. Port of a proven Python injector
(`../vanta_injector.py`, PyQt6, called "v3.1" below) to C#/.NET 8 WPF,
plus Bloxstrap-style Roblox install/update mechanics.

- Roblox FFlags are memory-patched at runtime (admin rights required).
- User said Roblox confirmed this is allowed (Bloxstrap precedent).
- Design reference: Voidstrap screenshot (dark, sidebar, card panels).

## Where things stand (phase → state)

| Phase | State |
|---|---|
| 0 Scaffold (WPF-UI, admin manifest, FluentWindow stub) | ✅ |
| 1 Core foundation (AppPaths, SettingsStore, EventSink) | ✅ |
| 2 Memory engine port (Native/ProcessMemory/ValueBuffer/WriteEngine) | ✅ |
| 3 Offset manager port | next |
| 4 Deployment (Bloxstrap install/update mechanics) | todo |
| 5 Launcher hub (bootstrapper scan + two option cards) | todo |
| 6 Main shell (sidebar, titlebar, theme, fonts, icons) | todo |
| 7 FastFlags UI (table, inject flow, flag browser, watcher) | todo |
| 8 Presets/Settings/Vanta migration/About | todo |
| 9 Packaging (publish script exists; installer polish) | todo |

Build/test: `dotnet build Zox.slnx` / `dotnet test Zox.slnx` (58 tests green).
Release exe: `pwsh scripts/release.ps1` → `zox/dist/Zox.exe` (~5.8 MB,
framework-dependent; `-SelfContained` switch embeds the runtime).

## Stack decisions (do not relitigate)

- **net8.0-windows**, WPF + **WPF-UI 3.0.5 from NuGet** (lepoco). NOT a fork —
  Bloxstrap vendors a source copy; we decided NuGet is enough unless we hit
  a wall, then vendoring is a mechanical swap.
- CommunityToolkit.Mvvm for MVVM. Lucide = UI icons only. Inter font planned.
- .NET 10 SDK on this machine defaults to self-contained when a RID is set;
  `SelfContained=false` is **pinned in Zox.App.csproj** — don't remove.
- Zox.Core is UI-free (no WPF references) so it stays unit-testable.

## File map

```
zox/
├── CODEBASE.md            ← this file
├── PLAN.md                architecture + feature spec (launcher hub, deployment flow)
├── PHASES.md              phase plan with acceptance criteria (source of truth for progress)
├── Zox.slnx               solution (new XML sln format; not .sln)
├── .gitignore             bin/obj/publish/dist + *.pfx (certs must never commit)
│
├── branding/              CANONICAL LOGO ASSETS — never modify the SVGs
│   ├── favicon.svg        master mark (single Z glyph; viewBox 1158x1295 — TALLER than wide)
│   ├── wordmark.svg       master wordmark "ZOX"
│   ├── zox.ico            GENERATED exe icon (16/32/48/64/128 BMP-DIB + 256 PNG). Regenerate, don't hand-edit
│   └── convert.py         SVG → geometry XAML + ICO. Self-verifying (aborts on empty render,
│                          height-fits the tall glyph, pauses on error). Needs Chrome headless.
│                          Run: python branding/convert.py
│
├── scripts/
│   ├── release.ps1        publish (framework-dependent single-file) → copies to dist/, prints path.
│   │                      -Sign runs the signer; -SelfContained embeds runtime
│   └── sign-release.ps1   signtool SHA-256 + RFC 3161 timestamp + verify + SHA256SUMS.txt.
│                          Credentials ONLY via env vars (ZOX_SIGN_CERT/_PASSWORD or
│                          ZOX_SIGN_THUMBPRINT, ZOX_TIMESTAMP_URL). Fails closed, no secrets committed.
│
├── src/Zox.Core/          UI-free engine library (all the ported logic lives here)
│   ├── Storage/
│   │   ├── AppPaths.cs        %LOCALAPPDATA%\Zox layout (settings/flags/presets/cache/logs);
│   │   │                      SetRootForTests() redirects everything in unit tests
│   │   ├── ZoxSettings.cs     settings model, defaults ported from v3.1 (bool size, VPEX,
│   │   │                      delays, re-assert, fuzzy…) + launcher fields; Normalize() clamps
│   │   └── SettingsStore.cs   JSON load/save; atomic (tmp+move); corrupt/partial file → defaults
│   ├── Logging/
│   │   ├── LogEvent.cs        LogLevel enum + LogEvent record
│   │   └── EventSink.cs       thread-safe log bus; ring buffer for late subscribers;
│   │                          subscriber exceptions never break publishers
│   ├── Memory/
│   │   ├── NativeMethods.cs   internal P/Invoke (kernel32): toolhelp process/module snapshots,
│   │   │                      OpenProcess, Read/WriteProcessMemory, VirtualProtectEx, exit code
│   │   ├── ProcessMemory.cs   ProcessLocator.FindPid() + ProcessMemory class: Attach(pid) with
│   │   │                      HOT-UPDATE GUARD (re-verifies module base every attach — stale
│   │   │                      base would corrupt memory), Read/Write/WriteWithProtection(VPEX
│   │   │                      fallback)/IsAlive/Dispose. Read/Write/IsAlive are virtual for fakes.
│   │   └── WriteEngine.cs     port of ProxyEngine: WriteJob + serial worker thread (probe → write
│   │                          → VPEX fallback → read-back verify → retry/backoff → restore-on-
│   │                          total-fail) + re-assert sweeper thread (5 tries/30 s or forever).
│   │                          Post-dispose submits are Rejected, never pending. SubmitAndWaitAsync
│   │                          for await; Clear(keepReassert:true) default matters.
│   └── Flags/
│       ├── FlagTypes.cs       prefix table (FFlag/DFFlag/FInt/…), CleanPrefix, InferType
│       └── ValueBuffer.cs     SAFETY-CRITICAL: Build() refuses unsafe writes (upper-32 probe
│                              zero = pointer guard; per-type plausibility: bool 0/1/-1,
│                              int ±1M current & ±2^31 target, float NaN/huge guard, string ≤255B
│                              +NUL). ExpectedBytes() = same shapes WITHOUT guards (verify path).
│
├── src/Zox.App/           WPF application
│   ├── Zox.App.csproj     version metadata single-source (Version property; override -p:Version),
│   │                      ApplicationIcon → branding/zox.ico, SelfContained=false PINNED
│   ├── app.manifest       requireAdministrator; dpiAware (SMI/2005) + dpiAwareness (SMI/2016) —
│   │                      the namespace split caused a launch-blocking SxS bug once, don't merge them
│   ├── App.xaml           merges WPF-UI Dark themes + Assets/Branding/ZoxBrand.xaml; StartupUri LauncherWindow
│   ├── App.xaml.cs        startup: ensure dirs → attach file logger FIRST → load settings;
│   │                      static App.Log (EventSink) + App.Settings; daily log file in logs/
│   ├── Assets/
│   │   ├── AppIcon.ico    placeholder (old vanta icon; to be replaced/removed)
│   │   └── Branding/ZoxBrand.xaml  GENERATED StreamGeometry resources (ZoxFaviconGeometry,
│   │                      ZoxWordmarkGeometry) — runtime-recolorable Path fills, no raster copies
│   └── Windows/
│       └── LauncherWindow.xaml(.cs)  stub FluentWindow (Mica, dark): titlebar shows favicon
│                          glyph + wordmark from geometry; window icon drawn violet from
│                          geometry. Phase 5 turns this into the two-option launcher hub.
│
└── tests/Zox.Core.Tests/  xunit; Core internals visible via InternalsVisibleTo
    ├── SanityTests.cs
    ├── Storage/           SettingsStoreTests (round-trip, defaults, corrupt/partial JSON,
    │                      normalize, atomic tmp, missing dir), AppPathsTests (layout nesting)
    ├── Logging/           EventSinkTests (delivery, bounded history, subscriber-exception
    │                      isolation, 8-thread publish integrity, unsubscribe)
    ├── Flags/             ValueBufferTests (FakeMemory/NullMemory fakes: pointer guard, bool
    │                      char-vs-int sizing, garbage-current rejection, hex ints, string cap,
    │                      ExpectedBytes guard-free), FlagTypesTests
    └── Memory/            WriteEngineTests (ScriptedMemory fake: auto-revert simulates Roblox
                           fighting back, FailNextPlainWrites simulates protection; covers ok/
                           already-set skip/VPEX fallback/reverted/restore/queue-clear/re-assert/
                           post-dispose rejection)
```

## Data on disk (runtime)

- `%LOCALAPPDATA%\Zox\` — settings.json, flags.json, overrides.json, presets/,
  cache/, logs/YYYY-MM-DD.log (created on app start)
- The foreign-files mystery was resolved 2026-10-02: the folder came from the
  user's OTHER Zox-named project; they OK'd deletion and it was wiped. Sibling
  folders Zoxa / com.zox.app / zox_finalv2 belong to that other project and
  were intentionally left untouched.

## Gotchas learned the hard way (don't re-trip)

1. **Manifest namespaces:** dpiAware=SMI/2005, dpiAwareness=SMI/2016. Mixing
   them up → "side-by-side configuration is incorrect", exe won't start.
2. **ICO format:** Windows only honors PNG entries at 256×256; 16–128 must be
   BMP/DIB. Chrome screenshots raced SVG loading once → all-transparent icon;
   convert.py now pixel-verifies and height-fits the tall Z glyph.
3. **.NET 10 SDK + RID:** silently self-contained; the CLI --self-contained
   flag wasn't honored → 70 MB exe. Property is pinned in the csproj.
4. **Framework-dependent publish can't use EnableCompressionInSingleFile**
   (NETSDK1176) — release.ps1 sets it conditionally.
5. WPF projects lack some implicit usings (System.IO) — add explicitly.
6. ProcessMemory.Read/Write/WriteWithProtection/IsAlive are virtual ON PURPOSE
   (test fakes). Keep them virtual.
7. Tests rely on EventSink history bounds and SettingsStore atomicity — change
   behavior, change tests in the same commit.

## Commands cheat-sheet

```powershell
dotnet build zox/Zox.slnx            # build
dotnet test zox/Zox.slnx             # 58 tests
pwsh zox/scripts/release.ps1         # → zox/dist/Zox.exe (5.8 MB, needs .NET 8 Desktop Runtime)
pwsh zox/scripts/release.ps1 -SelfContained   # ~70 MB zero-dependency variant
python zox/branding/convert.py       # regenerate icon + geometry from master SVGs
```
