# Zox — Codebase Map

Read this file first. It tells you what every file contains so you don't
have to re-explore the project. Keep it updated when adding/moving files.

**Last updated:** after Phase 9 (packaging) and the screenshot-review fixes. Status: Phases
0–9 done, Phase 10 (screen-by-screen redesign + feature growth) starting.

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
| 2 Memory engine port (Native/ProcessMemory/ValueBuffer/WriteEngine) | ✅ **verified live** against a real Roblox |
| 3 Offset manager port | ✅ |
| 4 Deployment (Bloxstrap install/update mechanics) | ✅ engine **verified live** — but **has no UI at all**, see Phase 10 |
| 5 Launcher hub (bootstrapper scan + three action cards + skin) | ✅ |
| 6 Main shell (sidebar, titlebar, theme, fonts, icons) | ✅ nav fixed (gotcha 20), titlebar fixed (gotcha 30) |
| 7 FastFlags UI (table, inject flow, flag browser, watcher) | ✅ built, never clicked through |
| 8 Presets/Settings/Vanta migration/About | ✅ built, never clicked through |
| 9 Packaging (publish, icon, version info, signing, release notes) | ✅ both artifacts verified to run from a fresh path |
| 10 Screen-by-screen redesign + feature growth | ☐ next |

**What is still unproven:** the UI has never been walked end to end by a person — Presets
save/load/delete, Flag Editor search/add, Vanta import, Settings save. Not one of those
paths has been exercised. Every page was built to a spec and unit-tested at the Core level.
Three separate defects were invisible to build, tests and code review and only appeared when
a human looked at a screen, so assume more are waiting.

Build/test: `dotnet build Zox.slnx` / `dotnet test Zox.slnx` (308 tests green, 8 live skipped).
Live: `ZOX_LIVE_ROBLOX=1 dotnet test --filter "FullyQualifiedName~Live"` — writes to a
running RobloxPlayerBeta and downloads a full install into temp. Start Roblox first.
Release: `pwsh scripts/release.ps1` → `zox/dist/Zox.exe` (7.2 MB, framework-dependent) or
`-SelfContained` → `zox/dist/Zox-standalone.exe` (72 MB, embeds the runtime).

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
├── RELEASE_NOTES.md       what the current build does + what is NOT verified yet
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
│   ├── dev.ps1            clean → build (the SOLUTION, so the tests really build) → test →
│   │                      launch → tail today's log. The normal dev loop. It aborts if the
│   │                      test run executed 0 tests rather than reporting a green lie.
│   ├── release.ps1        fail fast (in ~2 s) if dist/<name> is locked → publish →
│   │                      with -Sign: sign + verify + SHA256SUMS.txt, BEFORE the copy →
│   │                      copy to dist/, print path + version.
│   │                      default → dist/Zox.exe (7.2 MB, needs .NET 8)
│   │                      -SelfContained → dist/Zox-standalone.exe (72 MB, embeds runtime)
│   │                      and deliberately does NOT overwrite dist/Zox.exe.
│   └── sign-release.ps1   signtool SHA-256 + RFC 3161 timestamp + verify + SHA256SUMS.txt.
│                          Credentials ONLY via env vars (ZOX_SIGN_CERT/_PASSWORD or
│                          ZOX_SIGN_THUMBPRINT, ZOX_TIMESTAMP_URL). Fails closed, no secrets committed.
│
├── tools/                 DEV DIAGNOSTICS — not part of Zox.slnx, never shipped
│   ├── NavProbe/          loads the REAL windows off-screen (ProjectReference → Zox.App),
│   │                      merges the same dictionaries as App.xaml, lays them out and asserts:
│   │                      caption buttons exist and have size, a draggable titlebar exists,
│   │                      GridView headers are dark-on-light-legible, every resource key the
│   │                      pages use resolves, and the launcher hub fits its fixed 640x400
│   │                      (wordmark, card row, source row and status row all inside it) and
│   │                      spends only ONE accent family within budget. Exits non-zero on
│   │                      regression. A guard proven to fire: recolour the hero rule green
│   │                      and it fails naming the element path.
│   │                      dotnet run --project tools/NavProbe
│   │                      dotnet run --project tools/NavProbe -- --shot out.png
│   │                         # renders the hub to a PNG without showing it. The only way to
│   │                         # SEE the first screen: the manifest demands elevation, so the
│   │                         # live window cannot be screenshotted.
│   └── verify-fresh-launch.ps1   copies a published exe to a throwaway dir, launches it, and
│                          reads %LOCALAPPDATA%\Zox\logs to prove it starts clean. The only
│                          way to check a release without a screen.
│
├── src/Zox.Core/          UI-free engine library (all the ported logic lives here)
│   ├── Storage/
│   │   ├── AppPaths.cs        %LOCALAPPDATA%\Zox layout (settings/flags/presets/cache/logs);
│   │   │                      SetRootForTests() redirects everything in unit tests
│   │   ├── ZoxSettings.cs     settings model, defaults ported from v3.1 (bool size, VPEX,
│   │   │                      delays, re-assert, fuzzy…) + launcher fields; Normalize() clamps
│   │   ├── SettingsStore.cs   JSON load/save; atomic (tmp+move); corrupt/partial file → defaults
│   │   └── BackgroundResolver.cs  which skin to show, UI-free so it is testable: a chosen
│   │                      file → absolute path, anything missing/blank/malformed → the
│   │                      packaged pack:// URI; opacity clamped 0..1 with NaN/Infinity
│   │                      guarded (UIElement.Opacity throws on both and Math.Clamp passes
│   │                      them straight through). Relative paths anchor to AppPaths, not
│   │                      the CWD. Takes an optional `root` so tests need not touch the
│   │                      AppPaths singleton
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
│       ├── PresetStore.cs      named flag sets, one JSON file per preset. Written in the
│       │                       PLAIN OBJECT shape (not our array shape) so a preset moves
│       │                       between Zox and the Python injector unchanged. IsValidName
│       │                       refuses anything that could escape the presets folder —
│       │                       a preset name is a file path, straight from a text box
│       ├── OfficialFlagStore.cs  the community FFlag tracker the Python tool used
│       │                       (MaximumADHD/Roblox-FFlag-Tracker, VERIFIED LIVE: HTTP 200,
│       │                       23,311 scalar entries). Parse() handles both shapes the
│       │                       tracker serves — bare object when downloaded, {ts, flags}
│       │                       in our cache — and drops nested objects as metadata. A
│       │                       failed refresh keeps the last-good cache, like OffsetManager
│       └── VantaImporter.cs    one-time migration from %LOCALAPPDATA%\Vanta: flags,
│                               presets, offset cache, official cache, settings (snake_case).
│                               Every step optional and individually reported. Validates
│                               before overwriting, so a corrupt source never clobbers a
│                               good cache. Fixture shapes came from a REAL Vanta install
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
│   ├── App.xaml.cs        startup: InstallCrashHandlers → ensure dirs → attach file logger
│   │                      FIRST → load settings → Skin.Load(settings) → base.OnStartup
│   │                      LAST; static App.Log (EventSink) + App.Settings; daily log
│   │                      file in logs/. InstallCrashHandlers traps Dispatcher,
│   │                      background and unobserved-task faults so one bad page
│   │                      cannot kill the process (gotcha 24)
│   ├── Assets/
│   │   ├── AppIcon.ico    placeholder (old vanta icon; to be replaced/removed)
│   │   └── Branding/ZoxBrand.xaml  GENERATED StreamGeometry resources (ZoxFaviconGeometry,
│   │                      ZoxWordmarkGeometry) — runtime-recolorable Path fills, no raster copies
│   │                      ZoxTheme.xaml sits alongside (see Pages entry below)
│   ├── Pages/
│   │   ├── HomePage.xaml(.cs)      live dashboard: Roblox install/running state, offset
│   │   │                          table freshness, engine settings, quick actions. All
│   │   │                          scanning runs off the UI thread
│   │   ├── PlaceholderPage.xaml(.cs)  no longer routed to; kept for future destinations
│   │   ├── PresetsPage.xaml(.cs)      Phase 8: save current flags as a preset, load back
│   │                          as Replace or Merge (separate buttons on purpose — loading
│   │                          is destructive and silently merging would be worse), delete,
│   │                          plus the one-time Vanta import
│   │   └── FlagEditorPage.xaml(.cs)   Phase 8: search the official tracker list, add
│   │                          selected/all matches (capped at 500 rows; 23k in a ListView
│   │                          binds too slowly). Merges into the working list, never
│   │                          replaces it. A failed refresh keeps the cached list
│   │   ├── SettingsPage.xaml(.cs)    Phase 8: engine toggles + delays, re-assert,
│   │                          launch source picker, background picker + strength
│   │                          (live preview). Binds to the live App.Settings
│   │                          instance; writes on Save except the strength slider
│   │   └── AboutPage.xaml(.cs)       Phase 8: version, runtime, data folder, credits,
│   │                          buttons to open the data and logs folders
│   ├── Assets/
│   │   └── Backgrounds/default.png   the skin background, EMBEDDED as a WPF Resource
│   │                      (not Content) so it survives a single-file publish. Loaded via
│   │                      pack://application:,,,/Assets/Backgrounds/default.png
│   ├── Skin.cs                  app-layer skin: loads the background, applies the dimmed
│   │                      opacity, Bind(Image, scale) per window, Changed event so a new
│   │                      choice restyles every open window. SetCustom(path) persists a
│   │                      user-picked image (the browse/pick UI now lives on the
│   │                      Settings page). Every failure path degrades to "no picture",
│   │                      never to a window that won't open
│   ├── Motion.cs                the one entrance animation, shared by every window
│   │                      and page: BlurEffect radius 14 -> 0 while the element
│   │                      fades up and rises, CubicEase EaseOut, 560 ms. The effect
│   │                      is DETACHED on completion — leaving a zero-radius
│   │                      BlurEffect attached keeps the subtree on the software
│   │                      render path forever. EnterStaggered() for cascades
│   ├── Assets/Branding/ZoxTheme.xaml  violet accent overriding WPF-UI (merged AFTER the
│   │                          WPF-UI dictionaries in App.xaml so it wins) + ZoxCard,
│   │                          ZoxDivider, heading and row styles
│   └── Windows/
│       ├── LauncherWindow.xaml(.cs)  the hub, per reference/DESIGN.md "Window Z":
│       │                      FIXED 640x400 (ResizeMode=NoResize), TitleBar with
│       │                      minimise + close ONLY, and an explicit drag strip so
│       │                      the window can still be moved. Font stack
│       │                      SF Pro Display → Segoe UI Variable Display → Segoe UI
│       │                      (SF Pro is referenced, never bundled — it is not
│       │                      redistributable; the comma list is WPF's fallback).
│       │                      Centred ZOX wordmark + real version, About/Donate as
│       │                      plain links (two-column Grids, NOT StackPanels, or the
│       │                      icon and label drift apart), three 60px action cards
│       │                      (Launch / FastFlags / Settings) each with a 36px violet
│       │                      icon chip and a trailing ChevronRight16, plus a quiet
│       │                      source ComboBox + Rescan + Browse row underneath.
│       │                      CardHitStyle REPLACES the WPF-UI template: the stock one
│       │                      hovers to light BLUE and whitens the label. Custom
│       │                      template = violet wash + brighter hairline, 150ms in /
│       │                      200ms out; the chevron nudge is in code-behind because
│       │                      content is outside the template's XAML namescope.
│       │                      Raises the single MainWindow.Instance on a page
│       │                      (ShowPage) instead of stacking a window per click.
│       │                      DonateUrl is an empty TODO until a real link exists
│       └── MainWindow.xaml(.cs)     Phase 6 shell: NavigationView sidebar + TitleBar +
│                              bottom action bar. NavigationView 3.0.5 has NO Content
│                              property — content goes in ContentOverlay (gotcha 17).
│                              Nav is driven by per-item Click handlers in OnLoaded,
│                              NOT SelectionChanged (gotcha 20). ShowPage(string) +
│                              static Instance let the hub raise it on a page.
│
└── tests/Zox.Core.Tests/  xunit; Core internals visible via InternalsVisibleTo
    ├── SanityTests.cs
    ├── Storage/           BackgroundResolverTests (missing/blank/malformed path → packaged
    │                      artwork, relative paths anchored to the data folder, opacity
    │                      clamped with NaN/Infinity guarded, round-trip through settings)
    ├── Flags/             PresetStoreTests (round-trip, the object shape Vanta reads, name
    │                      sanitisation incl. a real traversal attempt, corrupt files,
    │                      dedupe, atomic tmp), OfficialFlagStoreTests (both tracker shapes,
    │                      nested-value filtering, and 404/empty/transport failures all
    │                      keeping the last-good cache), VantaImporterTests (full import,
    │                      partial install, a corrupt offset cache NOT clobbering a good
    │                      one, settings mapping incl. Python 0/1 booleans + Normalize)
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
20. **A `NavigationViewItem` with only `TargetPageTag` silently swallows every
    click.** This is why the sidebar and the Home quick actions "did nothing"
    for several phases while the build was green and the log was empty.
    WPF-UI 3.0.5, `NavigationViewItem.OnClick`:

    ```csharp
    protected override void OnClick()
    {
        if (NavigationView.GetNavigationParent(this) is not { } navigationView) return;
        if (TargetPageType is not null)
            navigationView.OnNavigationViewItemClick(this);   // <-- the only path
        base.OnClick();
    }
    ```

    No `TargetPageType` → no activation, no navigation, no event. Worse,
    `NavigationView.SelectionChanged` is raised from exactly one place,
    inside WPF-UI's own `NavigateInternal`, so it can NEVER fire for tag-only
    items — a handler wired in XAML is dead code that looks correct. Wire each
    item's `ButtonBase.Click` yourself and call the frame navigation directly
    (see `MainWindow.OnLoaded` / `GoToPage`). Same rule for `NavigationViewItem.IsActive`:
    set it explicitly, since nothing else will.
21. **`MC3072` / `MC6024` on a window whose root element looks perfectly fine
    means the CODE-BEHIND failed to compile.** The markup compiler reports
    "x:Class does not exist" / "requires a x:Class attribute" at line 1 when the
    partial class named by `x:Class` was never produced — i.e. a CS error
    upstream. Read past the MC error and fix the CS error; do not start editing
    the XAML root. (Seen on `LauncherWindow` when the new code-behind referenced
    a `VersionText` the old XAML did not define.)
22. **Log every navigation decision.** `Frame.Navigate` returns `false` on a bad
    pack URI instead of throwing, and a page that throws in `InitializeComponent`
    is indistinguishable from "the click did nothing" on screen. Both are now
    caught and written to `%LOCALAPPDATA%\Zox\logs\`.
23. **A pack URI names the ASSEMBLY, and ours is `Zox`, not `Zox.App`.** The csproj
    sets `<AssemblyName>Zox</AssemblyName>`, so `pack://application:,,,/Zox.App;component/...`
    throws `FileNotFoundException: Could not load file or assembly 'Zox.App'` from
    deep inside WPF's navigation stack. **Every card except Launch crashed the app
    with an empty log** — the exception only reached the Windows Event Log, not
    ours. `MainWindow.PageUri` now reads the name off the loaded assembly so a
    rename can never reintroduce it. When a WPF page "does nothing" or the app
    vanishes, check Event Viewer > Application > `.NET Runtime` (id 1026); our own
    log will NOT have it.
24. **An unhandled UI exception kills a WPF process by default.** `App.InstallCrashHandlers`
    now catches Dispatcher/background/unobserved-task faults, writes them to our log,
    shows the user a MessageBox naming the log path, and keeps running. Reporting
    itself is wrapped in try/catch — a reporter that can throw is worse than none.
25. **`BitmapImage.Freeze()` can throw "This Freezable cannot be frozen."** It did,
    for the skin background built from a resource `StreamSource`, and the catch in
    `Skin.TryLoad` turned it into a warning — so the background silently never
    appeared on any launch. Load via `UriSource` (which handles `pack://` and
    `file://` alike) and treat `Freeze()` as best-effort. A `catch` that swallows a
    non-fatal error can hide a fully broken feature; log the consequence.
26. **`ExtendsContentIntoTitleBar` does not give you a reliable drag region.** The
    hub window could not be moved at all. Fixed with an explicit transparent
    `Border` drag strip in the titlebar's empty cell, with the `ui:TitleBar` in its
    own column so its buttons are never covered. The manager window had the same
    problem for a different reason — see #30.
27. **`Frame.CurrentSource` is RELATIVE for pack URIs.** The obvious
    "don't re-navigate to the page we're already on" guard,
    `ContentFrame.CurrentSource?.AbsoluteUri == page.AbsoluteUri`, throws
    `InvalidOperationException("This operation is not supported for a relative
    URI")` the moment it is evaluated — and because `?.` does not save you from a
    property that throws rather than returning null, it took the whole process
    down. It only fired on the SECOND click of an already-open page, which is why
    "Settings is broken" looked intermittent. Compare `_currentTag` instead.
28. **A `catch` that swallows a non-fatal error can hide a completely broken
    feature.** `Skin.TryLoad` caught `Freezable cannot be frozen` and logged a
    warning, so the background silently never appeared on any launch — and a
    warning in a log nobody reads is indistinguishable from a cosmetic problem.
    Ask "is this feature actually working?" not just "did it throw".
29. **A `RenderTransform` is not in the visual tree.** `VisualTreeHelper` searches
    cannot find it; reach it through the element (`element.RenderTransform`).
    Related: a `Style` resource shares ONE brush instance across every element
    that uses it, so animating that brush's `Color` animates all of them at once.
    The card chips get their own `SolidColorBrush` instances in `OnLoad` for this
    reason.
30. **`NavigationView.TitleBar` is silently DISCARDED by WPF-UI 3.0.5.** Assigning
    a `TitleBar` to it compiles, runs, and does nothing: the NavigationView
    template has no slot for it. The manager window shipped for several phases
    with no minimize/maximize/close and no drag region, which reads on screen as
    a styling bug rather than a missing control. A property that accepts a value
    and ignores it is worse than one that throws. Put the `ui:TitleBar` in the
    WINDOW's own grid (row 0, full width) with the `NavigationView` in row 1, and
    do not set `NavigationView.TitleBar` at all. Verify with
    `dotnet run --project tools/NavProbe`, which loads the real `MainWindow`
    off-screen and asserts `PART_MinimizeButton` / `PART_MaximizeButton` /
    `PART_CloseButton` have real size. See also #23: the same harness is the only
    reason this was caught by measurement instead of by eye.
31. **WPF-UI themes `DataGrid` but NOT `GridViewColumnHeader`.** The Flag Editor's
    `ListView`+`GridView` therefore kept the legacy light Aero header — a
    near-white bar under near-white text on the dark theme. The default template
    binds its fill from `Background`, so an implicit style in `ZoxTheme.xaml`
    setting `Background="Transparent"` plus a light `Foreground` fixes it. The
    two table controls in this app look identical from the outside and are not
    themed identically underneath.
32. **A missing `DynamicResource` key does not throw — it renders nothing.**
    Invisible controls and "dead" buttons in this codebase have all come from
    this. When adding markup, check the key resolves (`NavProbe` asserts the
    set the pages depend on) instead of trusting that it looks like a real
    WPF-UI name. Related: `ui:TextBox` in 3.0.5 has **no `Watermark`**, so every
    search box layers a `TextBlock` underneath and hides it on `TextChanged`.
33. **A PowerShell `-switch` that changes nothing upstream is a silent no-op.**
    `release.ps1 -SelfContained` set the compression flag but never passed
    `-p:SelfContained=true`, so it always built a framework-dependent bundle
    and then failed on NETSDK1176 — a documented, advertised release variant
    that had never once worked. A flag you flip should change the build. Also:
    the SDK derives Explorer's `OriginalFilename` from `$(AssemblyName)`, so
    it says `Zox.dll` on a `Zox.exe`; there is no MSBuild property for it, and
    adding one is silently ignored. `<Company Condition="...">` is likewise
    dead — the SDK already defaults `Company` to `$(AssemblyName)` before the
    project body runs. Verify version info against the built exe, not the csproj.
34. **"Needs elevation" is not the same as "cannot be launched".** This was
    recorded for phases as a blocker: the manifest demands administrator, so
    the app could not be run here to check anything. UAC turns out to be off on
    this machine, so the app runs with a full admin token. `tools/verify-fresh-launch.ps1`
    copies a published exe to a throwaway directory, launches it, and reads
    `%LOCALAPPDATA%\Zox\logs` — with no screen involved, that verifies "starts
    clean from a fresh path" for real. Reach for the log before declaring
    something unverifiable.
35. **A test step that runs zero tests still exits 0.** `scripts/dev.ps1`
    deleted every `obj/`, built **only** `src/Zox.App/Zox.App.csproj`, then ran
    `dotnet test Zox.slnx --no-build`. Building the app alone never restores
    `tests/Zox.Core.Tests`, so `--no-build` matched no test project, printed
    **nothing at all** and exited 0. "Running tests..." scrolled past and the
    loop looked green while not one test had been checked — the same species of
    lie as #33, but pointed at the safety net instead of the artifact.
    `--no-build` is only honest when the same script just built the *solution*:
    dev.ps1 now builds `Zox.slnx` and refuses to pass unless the output contains
    a non-zero `Total:`. Same script, same class of bug: `-SelfContained`
    pointed at a Release publish that dev.ps1 itself never produced, so on a
    fresh tree it always died at "build first" — it now hands off to
    `release.ps1 -SelfContained`.
36. **`release.ps1 -Sign` shipped an unsigned exe.** The copy into `dist/` ran
    first and the signer then rewrote only the copy inside `bin/`, so the file
    people were handed was the unsigned one. Signing now runs *before* the
    copy, and `SHA256SUMS.txt` travels with the exe into `dist/`. Two smaller
    traps in the same script: a `$LASTEXITCODE` check after invoking a **`.ps1`**
    proves nothing (it still holds the last *native* exit code — `dotnet
    publish`'s 0), and a `-Sign` run that failed still clobbered the existing
    `dist/Zox.exe`. The script now also dies in ~2 s instead of ~2 min when
    `dist/Zox.exe` is still running and locked. Related encoding trap: these
    `.ps1` files have no BOM, and `powershell.exe` reads BOM-less files as ANSI,
    so ONE em dash (bytes `E2 80 94`) makes `powershell.exe -File release.ps1`
    fail to parse with "the string is missing the terminator". `release.ps1` is
    ASCII-only now; run these scripts with `pwsh` (7), not `powershell`.

37. **Two things that only bite a *host* process.** (a) `SymbolIcon` does **not**
    derive from `Control` in WPF-UI 3.0.5, so any code matching
    `case Control { Foreground: ... }` silently skips every icon — which is how
    `NavProbe`'s colour guard missed the primary action's violet glyph, the exact
    brush it existed to watch. Look up a property on the element's *type*, not
    from an assumed base class. (b) `BackgroundResolver.DefaultPackUri` is
    `pack://application:,,,/Assets/...` with **no assembly qualifier**, so it
    resolves against whichever assembly is the *application*: correct in Zox,
    but inside a host like NavProbe it fails, `Skin` leaves `Background` null and
    the window collapses to a flat black rectangle. A capture tool that looks
    "too dark" is this, not a design problem — feed the artwork through `Skin` as
    a real file instead (see `ExtractShippedArtwork`).

38. **The manager shell's content surface is WPF-UI's, not ours — until the
    window overrides say otherwise.** `LeftNavigationViewTemplate` paints the
    content area itself: a `Border` with `CornerRadius="8,0,0,0"`, a 1px top+left
    stroke, and both brushes as `DynamicResource` (`NavigationViewContentBackground`
    = `#4C3A3A3A`, `NavigationViewContentGridBorderBrush` = `#19000000` in dark).
    That is where the "only two nice corners" look came from. Both keys resolve
    inside the window, so window-scope `Resources` overrides to `Transparent`
    silence the template border (verified in the DLL: only the NavigationView
    templates use these keys) — and `MainWindow`'s `ContentPanel` Border then
    draws the real surface: `ZoxContentFill`, a `ZoxSurfaceEdge` hairline, radius
    18, margins on all four sides. Related WPF trap: `Border.ClipToBounds` clips
    to a RECTANGLE and ignores corner radii, so page scrollbars/hover fills poke
    past a rounded panel — `MainWindow.OnContentPanelSizeChanged` keeps a
    rounded `RectangleGeometry` clip on the `Frame`. And a chromeless window's
    own corners need `DwmCorner.SetRound` (DWM rounds only the top pair by
    default); it is a cosmetic no-op where unsupported and must never gate
    startup. `NavProbe --manager-shot x.png [page]` renders the shell off-screen
    for pixel checks — a live capture is impossible from a non-elevated session
    (gotcha 34 cuts both ways: the app CAN run, the shell CANNOT be screenshotted
    by an unelevated tool).

## Commands cheat-sheet

```powershell
dotnet build zox/Zox.slnx            # build
dotnet test zox/Zox.slnx             # 308 tests (8 live skipped)
pwsh -c '$env:ZOX_LIVE_ROBLOX=1; dotnet test zox/Zox.slnx --filter "FullyQualifiedName~Live"'  # needs Roblox running
pwsh zox/scripts/dev.ps1             # build + test + launch + follow the log (start here)
pwsh zox/scripts/release.ps1         # → zox/dist/Zox.exe (7.2 MB, needs .NET 8 Desktop Runtime)
pwsh zox/scripts/release.ps1 -SelfContained   # → zox/dist/Zox-standalone.exe (72 MB, no .NET needed)
pwsh -NoProfile -File zox/tools/verify-fresh-launch.ps1   # published exe starts clean from a fresh dir
python zox/branding/convert.py       # regenerate icon + geometry from master SVGs
dotnet run --project zox/tools/NavProbe  # load the real windows off-screen and assert the chrome
dotnet run --project zox/tools/NavProbe -- --shot zox/reference/shots/hub.png  # the first screen as a PNG
```

There is no `build.ps1`, although the phase plan once asked for one:
`scripts/release.ps1` does publish (+ optional signing) and `scripts/dev.ps1`
does clean → build → test → run → tail the log. A third script that only
reordered those two would be a third thing to keep in sync.

### Probing WPF-UI without a screen

`tools/NavProbe` answers layout questions about WPF-UI controls that no amount
of code reading settles. It constructs the real windows (referencing `Zox.App`
directly, so it cannot drift from the shipped XAML), merges the same resource
dictionaries as `App.xaml`, lays them out off-screen and prints measurements.
It needs neither elevation nor Roblox.

Useful when a control "does nothing": it shows whether the template was applied
at all, what size each part actually got, and whether a `DynamicResource` key
resolved. Gotchas 30, 31 and 32 all came out of it.

The app itself can also just be launched here — see gotcha 34 and
`tools/verify-fresh-launch.ps1`. Between the two, most of what used to need a
human in front of the screen can be checked mechanically.
