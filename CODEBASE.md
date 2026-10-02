# Zox — Codebase Map

Read this file first. It tells you what every file contains so you don't
have to re-explore the project. Keep it updated when adding/moving files.

**Last updated:** after Phase 7. Status: Phases 0–7 built.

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
| 3 Offset manager port | ✅ |
| 4 Deployment (Bloxstrap install/update mechanics) | ✅ |
| 5 Launcher hub (bootstrapper scan + two option cards) | ✅ |
| 6 Main shell (sidebar, titlebar, theme, fonts, icons) | ✅ built, unseen |
| 6 Main shell (sidebar, titlebar, theme, fonts, icons) | todo |
| 7 FastFlags UI (table, inject flow, flag browser, watcher) | ✅ built, unrun |
| 8 Presets/Settings/Vanta migration/About | todo |
| 9 Packaging (publish script exists; installer polish) | todo |

Build/test: `dotnet build Zox.slnx` / `dotnet test Zox.slnx` (207 tests green, 6 live skipped).
Live: `ZOX_LIVE_ROBLOX=1 dotnet test --filter "FullyQualifiedName~Live"` — writes to a
running RobloxPlayerBeta and downloads a full install into temp. Start Roblox first.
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
│   ├── Injection/
│   │   ├── InjectionService.cs  the orchestrator: attach → resolve → ValueBuffer guard →
│   │   │                      write, per-flag status, undo snapshot, Verify All.
│   │   │                      The guard runs BEFORE any write, always.
│   │   └── RobloxWatcher.cs    transition-only polling (not every tick), auto-inject fires
│   │                          only on the not-running→running edge, never while Roblox
│   │                          stays up — that is the re-assert sweeper's job
│   ├── Launch/
│   │   └── BootstrapperScanner.cs  finds Roblox installs: official "Versions", Voidstrap
│   │                              "RblxVersions" (VERIFIED), Bloxstrap/Frostap "Library\
│   │                              Versions" (assumed — re-derive if you have one). Newest
│   │                              folder first; running-process check compares image paths;
│   │                              Resolve() falls back to the first install so Launch is
│   │                              never dead because settings point somewhere stale
│   ├── Deployment/
│   │   ├── VersionCheck.cs    clientsettingscdn /v2/client-version/WindowsPlayer → version GUID.
│   │   │                      Non-JSON 200s become InvalidDataException, not a raw JsonException
│   │   ├── PackageManifest.cs rbxPkgManifest parser. VERIFIED LIVE: it is PLAIN TEXT v0
│   │   │                      (name / MD5 / packed / uncompressed), NOT binary. The test file
│   │   │                      carries a manifest captured from the CDN verbatim
│   │   ├── PackageMap.cs      package→directory table, DERIVED EMPIRICALLY from a real
│   │   │                      Voidstrap install (see gotcha 11). Unmapped packages are
│   │   │                      SKIPPED; IntentionallySkipped documents why for the two
│   │   │                      packages that deliberately aren't extracted
│   │   ├── CdnClient.cs       5 mirrors in order, {guid}-{name} package URLs, MD5 verify before
│   │   │                      promoting to cache, .part temp, reuses the stock bootstrapper's
│   │   │                      signature-keyed cache instead of re-downloading
│   │   └── RobloxInstaller.cs %LOCALAPPDATA%\Roblox\Versions\<guid> + Downloads (both layout
│                              names CONFIRMED on disk), VersionsDirName is overridable so
│                              the Phase 5 scanner can target Voidstrap's "RblxVersions";
│                              install/cleanup/launch("--app"), WebView2 conditional via
│                              EdgeUpdate registry keys, ExtractVerified() blocks zip-slip
│   ├── Offsets/
│   │   ├── OffsetManager.cs   facade the UI talks to: FetchAsync(force) / ImportFile / ImportText /
│   │   │                      MergeFile / MergeText / ResolveFuzzy / HasOffset. Port of the whole
│   │   │                      v3.1 OffsetManager class. Offline rule: a failed fetch NEVER clears a
│   │   │                      good table, it returns "last-good cache"
│   │   ├── OffsetParser.cs   HPP regex + JSON (string=hex, number=decimal) + file/text import.
│   │   │                      Every parse registers BOTH the full name and its CleanPrefix alias
│   │   ├── OffsetCache.cs     last-good cache/offset_cache.json. Atomic (tmp+move), per-entry
│   │   │                      resilience, lowercase on-disk schema (gotcha 8)
│   │   ├── OffsetResolver.cs  exact → case-insensitive → re-prefixed → unique-substring ladder.
│   │   │                      Immutable snapshot swapped atomically (no torn reads from the UI)
│   │   └── OffsetSource.cs    the 3 remote HPP tables: 2 attempts each, UNION merge, later source
│   │                          wins. HttpClient injected so it is testable offline
│   └── Flags/
│       ├── FlagTypes.cs       prefix table (FFlag/DFFlag/FInt/…), CleanPrefix, InferType
│       ├── FlagEntry.cs        one flag + FlagStatus enum + FlagStatusText (the v3.1
│       │                       vocabulary: OK/REJECTED/REVERTED/UNSAFE/NO OFFSET). Status
│       │                       and Offset are [JsonIgnore] — transient, never persisted
│       ├── FlagsImporter.cs    parses BOTH shapes: {"FFlag":"true"} and our own
│       │                       [{"name":..,"value":..,"type":..}]; FlagStore (flags.json,
│       │                       atomic) with Import (replace) vs Merge (add/update, and a
│       │                       changed value resets status to Pending so it re-injects)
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
│   │                      ZoxTheme.xaml sits alongside (see Pages entry below)
│   ├── Pages/
│   │   ├── HomePage.xaml(.cs)      live dashboard: Roblox install/running state, offset
│   │   │                          table freshness, engine settings, quick actions. All
│   │   │                          scanning runs off the UI thread
│   │   └── PlaceholderPage.xaml(.cs)  one stub serving the four Phase 7-8 destinations
│   ├── Assets/Branding/ZoxTheme.xaml  violet accent overriding WPF-UI (merged AFTER the
│   │                          WPF-UI dictionaries in App.xaml so it wins) + ZoxCard,
│   │                          ZoxDivider, heading and row styles
│   └── Windows/
│       ├── LauncherWindow.xaml(.cs)  the hub: TitleBar with branding glyphs, source ComboBox
│       │                      + Rescan + Browse, two option cards (Launch Roblox / Open
│       │                      Manager), launches with --app, persists LaunchSource to
│       │                      settings.json. CardStyle is defined locally — gotcha 13
│       └── MainWindow.xaml(.cs)     Phase 6 shell: NavigationView sidebar + TitleBar +
│                              bottom action bar. NavigationView 3.0.5 has NO Content
│                              property — content goes in ContentOverlay (gotcha 17)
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
    ├── Live/                opt-in tests (ZOX_LIVE_ROBLOX=1) against a real RobloxPlayerBeta.
    │                      LiveFactAttribute skips them otherwise. Verified 2026-10-02:
    │                      module attach + MZ header, 5 DFInt flag injections, re-assert
    │                      sweeper, VerifyWrites mode. THEY WRITE TO A REAL GAME PROCESS
    │                      LiveInstallTests additionally downloads and installs the whole
    │                      218 MB package set into a throwaway temp root and asserts the
    │                      resulting tree against PackageMap (20 installed, 2 skipped)
    ├── Injection/            FlagsImporterTests (both JSON shapes), FlagStoreTests (round-trip,
    │                      merge semantics, transient status not persisted), RobloxWatcherTests
    │                      (transitions only, auto-inject once per start),
    │                      InjectionStatusLadderTests (closed Roblox => REJECTED, flags stay
    │                      Pending — a closed game says nothing about the offset table)
    ├── Live/              LiveInjectionServiceTests — inject→verify→undo against real Roblox
    ├── Launch/              BootstrapperScannerTests (all four launcher layouts, RblxVersions,
    │                      newest-first ordering, custom path, stale-selection fallback)
    ├── Deployment/         PackageManifestTests (fixture captured from the LIVE CDN, version
    │                      rejection, launcher sentinel, truncated records, >Int32 sizes),
    │                      PackageMapTests, VersionCheckTests, CdnClientTests + RobloxInstallerTests
    │                      (FakeHttpHandler: mirror fallback, MD5 reject, cache reuse, zip-slip)
    ├── Offsets/           OffsetParserTests (HPP decl forms, JSON hex-vs-decimal quirk, ignored
    │                      lines, file-by-extension), OffsetResolverTests (every ladder rung,
    │                      value-dedup substring, ambiguity refusal, zero-offset rule),
    │                      OffsetCacheTests (round-trip, lowercase schema, corrupt/partial files,
    │                      atomic tmp), OffsetSourceTests + OffsetManagerTests (FakeHttpHandler:
    │                      union merge, retry, last-good-cache fallback, import/merge)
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
8. **Cache JSON key casing.** System.Text.Json defaults to the C# property
   name (PascalCase). `offset_cache.json` MUST stay lowercase
   (`metadata`/`offsets`) so Phase 8 can import Vanta's cache verbatim —
   hence the explicit `[JsonPropertyName]`. A test asserts the raw file text.
9. Ported quirks in the offset layer that look like bugs but are deliberate:
   string values parse as HEX (so `"255"` means 0x255), offset 0 counts as
   unresolved (it's the module base), and the substring rescue dedupes by
   VALUE not key. Don't "fix" them without changing the tests too.
10. **Verify Roblox/Bloxstrap behaviour against the live endpoints, not memory.**
    Three things were wrong in the original plan and were caught only by
    actually hitting the network: the manifest is text not binary, its field
    order is name/MD5/packed/size, and packages download from `{guid}-{name}`
    — `/<signature>` returns 403. PLAN.md's descriptions were corrected.
11. **PackageMap was derived from a real install, not from Bloxstrap.** Bloxstrap's
    own map declares a single entry `{"RobloxApp.zip": ""}`; copying that is
    WRONG. Verified on disk: RobloxApp.zip contains only 4 files (exe, dll,
    crash handler, copyright) and no content/, shaders/ or ssl/, so that map
    yields an unplayable client. Every row was derived by opening the cached
    zips in %LOCALAPPDATA%\Voidstrap\Downloads and matching entries against the
    extracted tree. There is a row-per-package test guarding this — if someone
    "simplifies" it back, tests fail. Re-derive from a fresh install if Roblox
    reshuffles.
12. **Don't assume "no Roblox on this machine" from a shallow scan.** An early
    scan checked only %LOCALAPPDATA%\Roblox\Versions and program dirs, missed
    Voidstrap entirely, and produced a false "cannot test live" conclusion —
    which then led to trusting a reference implementation over disk evidence.
    Roblox IS installed at %LOCALAPPDATA%\Voidstrap\RblxVersions\<guid>\.
    Also note: no install has been run BY THIS CODE yet, and the Phase 2 memory
    engine has still never touched a real process.
13. **A missing StaticResource crashes the window at LOAD, and the build stays
    green.** Phase 5 referenced `CardBorderFillStyle`, which does not exist in
    WPF-UI 3.0.5 — the app would have died on startup with no compiler warning.
    WPF-UI exposes brushes (CardBackgroundFillColorDefaultBrush,
    CardStrokeColorDefaultBrush, AccentFill…, TextFill…) but few named *Styles*.
    When adding XAML, verify each StaticResource key exists in the assembly
    rather than trusting the build. (`strings` is NOT available in this shell —
    use python to scan the DLL for UTF-16/ASCII keys.)
14. **`[StructLayout]` needs `CharSet = CharSet.Unicode` or toolhelp silently
    returns NOTHING.** Without it the `ByValTStr` fields marshal as ANSI (1
    byte/char), making PROCESSENTRY32W 304 bytes instead of 568 on x64, and
    Process32FirstW fails with ERROR_NO_MORE_FILES (24). Every Phase 2 test
    passed for weeks while process discovery was completely broken, because
    the fakes bypass NativeMethods entirely. Found 2026-10-02 by the live
    Roblox test. If you add a Win32 struct with a string array, check
    `Marshal.SizeOf` against the documented size.
15. **Live tests are opt-in.** `ZOX_LIVE_ROBLOX=1` gates
    `tests/Zox.Core.Tests/Live/*`; plain `dotnet test` skips them (207 passed /
    6 skipped). Two of them WRITE to a real Roblox process and one DOWNLOADS +
    installs ~218 MB into a throwaway temp dir — your real install is never
    touched, but don't run them blind.
16. **Roblox packages contain POSIX ABSOLUTE directory entries** — the real
    content-avatar.zip has "/", "/abilities/", "/animations/", … Leading "/"
    becomes a leading "\" on Windows, where Path.Combine(target, "\") is
    ROOTED and discards the target entirely. Strip leading separators BEFORE
    combining, then still validate against the root. Found by the live install
    test; the hand-built unit-test zips were all clean and never hit it.
18. **A closed Roblox must NOT mark flags NO OFFSET.** InjectionService rejects the
    whole run and leaves every flag Pending. A test asserts this, because the
    obvious-looking alternative sends users hunting a nonexistent problem.
19. **WPF projects lack implicit `System.IO`** (gotcha 5 again — it keeps biting).
    `File`/`Path` need `using System.IO;` explicitly in the App project.
17. **Verify WPF-UI's API by reflection, not from memory.** Two Phase 6
    assumptions were both wrong: `NavigationViewItemHeader` has `Text`, not
    `Content`; and `NavigationView` has no `Content` property at all — content
    goes in `ContentOverlay`. Symbol names also carry size suffixes (`Home20`,
    not `Home`). Reflect before writing XAML:
    `pwsh -c "[Reflection.Assembly]::LoadFrom('<Wpf.Ui.dll>').GetType('Wpf.Ui.Controls.X').GetProperties()"`.
    Compile errors catch the wrong names; only a missing StaticResource escapes
    them, and that one kills the window at load.

## Commands cheat-sheet

```powershell
dotnet build zox/Zox.slnx            # build
dotnet test zox/Zox.slnx             # 236 tests (8 live skipped)
pwsh -c '$env:ZOX_LIVE_ROBLOX=1; dotnet test zox/Zox.slnx --filter "FullyQualifiedName~Live"'  # needs Roblox running
pwsh zox/scripts/release.ps1         # → zox/dist/Zox.exe (5.8 MB, needs .NET 8 Desktop Runtime)
pwsh zox/scripts/release.ps1 -SelfContained   # ~70 MB zero-dependency variant
python zox/branding/convert.py       # regenerate icon + geometry from master SVGs
```
