# Zox — Phase Plan

Build order. One phase at a time; each phase ends with a green build and a
short manual test before moving on. `PLAN.md` holds the architecture this
refers to.

## Device check (2026-10-01)

| Requirement | Status |
|---|---|
| .NET SDK | ✅ 10.0.112 (can build net8.0-windows; ref packs via NuGet) |
| WindowsDesktop runtime | ✅ 8.0.31 (app runs without self-contained deploy) |
| Git | ✅ 2.55.0 |
| winget | ✅ 1.29.380 (fallback installer source) |
| OS | Windows (win32) — WPF OK |

Decision: target **net8.0-windows** (matches Bloxstrap; runtime already present).

## Ground rules
- Every phase: `dotnet build` clean, no warnings-as-errors violations, run/test what's testable.
- Zox.Core stays UI-free and Win32-P/Invoke-only via a thin `Native` layer — no WPF references.
- Admin: `app.manifest` with `requireAdministrator`. Dev runs will UAC-prompt each time — expected.
- No Roblox on this machine assumption: all pure logic (parsers, buffers, resolvers) gets unit tests; memory-write paths get a manual checklist for when Roblox is available.

---

## Phase 0 — Scaffold
**Goal:** empty solution that builds and runs.
- [ ] `zox/src/Zox.App` (WPF, net8.0-windows) + `zox/src/Zox.Core` (classlib) + `zox/tests/Zox.Core.Tests` (xunit)
- [ ] NuGet: `WPF-UI`, `CommunityToolkit.Mvvm` (App); app.manifest (requireAdministrator) + icon placeholder
- [ ] `.gitignore` (VS/dotnet), solution file, initial git commit
- **Exit:** `dotnet build` green; empty WPF window launches elevated.

## Phase 1 — Core foundation ✅
**Goal:** settings + storage + logging.
- [x] `Storage/AppPaths` → `%LOCALAPPDATA%\Zox` layout (settings.json, flags.json, presets/, cache/)
- [x] `Storage/SettingsStore` — JSON settings (defaults: port of v3.1 DEFAULT_SETTINGS)
- [x] `Logging/EventSink` — thread-safe log event bus the UI can subscribe to
- **Exit:** unit tests for settings round-trip + defaults. (17/17 tests passing)

## Phase 2 — Memory engine port (from vanta_injector.py) ✅
**Goal:** the proven write engine in C#.
- [x] `Memory/NativeMethods` — OpenProcess, Read/WriteProcessMemory, VirtualProtectEx, toolhelp snapshots
- [x] `Memory/ProcessMemory` — attach, base/module resolve + re-verify, read/write/vpex, alive check (port of `Memory` class)
- [x] `Flags/ValueBuffer` — safe buffer builder + type inference + prefix table (port of `build_value_buffer`, `infer_type`, `clean_prefix`)
- [x] `Memory/WriteEngine` — serial queue thread, verify + retry/backoff, restore-on-fail, re-assert sweeper (port of `ProxyEngine`)
- **Exit:** 58/58 tests (ValueBuffer guards, type inference, engine paths via scripted fake).
  ✅ **Live checklist DONE 2026-10-02** — attached to a real RobloxPlayerBeta, injected 5 DFInt
  MTU flags (5/5 OK, user-confirmed in-game), exercised the re-assert sweeper and VerifyWrites
  mode against a live process. This uncovered a fatal P/Invoke bug (CharSet.Unicode missing on
  PROCESSENTRY32W/MODULEENTRY32W) that had made process discovery return nothing; every fake
  test had passed regardless. Live tests are kept behind `ZOX_LIVE_ROBLOX=1`.

## Phase 3 — Offset manager port ✅
**Goal:** offsets fetch/merge/cache/import/fuzzy.
- [x] `Offsets/OffsetSource` — 3 remote sources, retry, merge union
- [x] `Offsets/OffsetCache` — last-good JSON cache (atomic, lowercase schema for Vanta interop)
- [x] `Offsets/OffsetParser` — HPP regex + JSON import (file/clipboard)
- [x] `Offsets/OffsetResolver` — exact → case-insensitive → prefix variants → unique substring (fuzzy)
- [x] `Offsets/OffsetManager` — facade: fetch/force/import/merge/resolve, keeps last-good cache when offline
- **Exit:** 126/126 tests. Parsing, cache, every fuzzy rung, and the fetch/merge/retry paths are
  covered via a scriptable `FakeHttpHandler` (no network in tests). Not yet exercised against the
  live sources or a real Roblox client.

## Phase 4 — Deployment (Bloxstrap mechanics) ✅
**Goal:** install/update Roblox like a bootstrapper.
- [x] `Deployment/VersionCheck` — clientsettingscdn v2 WindowsPlayer → clientVersionUpload GUID
- [x] `Deployment/PackageManifest` — rbxPkgManifest **text** v0 parser (name/MD5/packed/size)
- [x] `Deployment/CdnClient` — 5 mirrors, `{guid}-{name}` package URLs, MD5 verify, cache reuse
- [x] `Deployment/PackageMap` — full table derived empirically from a real install (Bloxstrap's
      own one-entry map is wrong; see CODEBASE.md gotcha 11)
- [x] `Deployment/RobloxInstaller` — install/cleanup/launch, WebView2 conditional, zip-slip guard
- **Exit:** ✅ **LIVE INSTALL DONE 2026-10-02.** 207 unit tests + 8 live tests. The end-to-end
  install ran for real: fetched the manifest (22 packages), downloaded 218 MB with MD5
  verification, extracted 20 packages, skipped 2, and asserted all 22 expected paths against
  PackageMap — the tree matches. Installed into a throwaway temp root; the user's real
  Voidstrap install was not touched. This surfaced a genuine bug: Roblox packages contain
  POSIX absolute directory entries ("/", "/abilities/") which are ROOTED on Windows.

## Phase 5 — Launcher hub ✅
**Goal:** the first window the user sees.
- [x] `Launch/BootstrapperScanner` — Roblox + Voidstrap/Bloxstrap/Frostap discovery, newest-first,
      custom path, running-process detection. 16 tests, incl. the verified Voidstrap layout
- [x] `LauncherWindow` — two option cards (Launch Roblox / Open Manager), source dropdown,
      Rescan + Browse, selection persisted to settings.json
- [x] `MainWindow` stub — gives "Open Manager" somewhere honest to go until Phase 6
- **Exit:** ✅ **Verified by hand 2026-10-02.** Both cards render, the scanner finds
  `Voidstrap · version-02c37bc51a384b8f`, and both buttons work (launched Roblox, opened the
  manager stub). The manual run also caught a startup-ordering bug: `base.OnStartup(e)` displays
  the window, so it was firing `Loaded` before the file logger was subscribed and those lines
  were lost. Fixed by doing init before `base.OnStartup(e)`.

## Phase 6 — Main shell ✅ (built, not yet seen)
**Goal:** the screenshot layout. Design reference: `reference/DESIGN.md`.
- [x] `MainWindow` — NavigationView sidebar (Core / Configuration groups), TitleBar, bottom
      action bar (status chip, channel, Save and Launch / Save / Close)
- [x] `Assets/Branding/ZoxTheme.xaml` — violet accent overriding WPF-UI, card/row/heading styles
- [x] `Pages/HomePage` — live dashboard: Roblox install + running state, offset table freshness,
      engine settings summary, quick actions. Work runs off the UI thread
- [x] `Pages/PlaceholderPage` — one stub serving the four Phase 7–8 destinations
- **Exit:** build clean, 207 tests green, every StaticResource key audited against WPF-UI.
  **Not visually verified** — the window has not been displayed, so layout, the violet accent
  and sidebar behaviour are all unconfirmed. Inter font + Lucide icons deferred (Segoe Fluent
  glyphs used instead); revisit in Phase 9.

## Phase 7 — FastFlags pages ✅ (built, not yet run)
**Goal:** full injector UI.
- [x] `Flags/FlagEntry` + `FlagStatus` — model + the v3.1 status vocabulary
- [x] `Flags/FlagsImporter` + `FlagStore` — parse object AND array JSON; flags.json,
      import (replace) vs merge (add/update, marks changed flags Pending)
- [x] `Injection/InjectionService` — attach → resolve → ValueBuffer guard → write, with
      per-flag status, undo snapshot, Verify All. The guard runs BEFORE any write
- [x] `Injection/RobloxWatcher` — transition-only polling, auto-inject on the starting edge
- [x] `Pages/FastFlagsPage` — table (select/value/type/status/offset), search, All/None/Invert,
      Import/Merge/Paste/Clear, Inject/Undo/Verify All/Update Offsets, progress + live statuses
- [x] `Windows/PasteFlagsDialog` — plain WPF, no theme dependency, so it can't fail to open
- [ ] `Pages/FlagEditorPage` — official flag browser (fetch + cache + search + add)
- [ ] drag-drop onto the table; inline single-flag edit
- **Exit:** 236 tests green (8 live skipped). **NOT yet run against Roblox** — needs a human
  pass: start Roblox, Import, Inject, check statuses. Live test available:
  `ZOX_LIVE_ROBLOX=1 dotnet test --filter "FullyQualifiedName~LiveInjection"`.
  Behaviour note: with Roblox closed the run is REJECTED and flags stay Pending rather than
  being marked NO OFFSET — a closed game says nothing about the offset table.

## Phase 8 — Presets, Settings, migration, polish
**Goal:** parity with v3.1 + extras.
- [ ] Presets page (save/load/delete), overrides management
- [ ] Settings page — all engine toggles/delays, launch source picker, re-scan
- [ ] Vanta data import (one-time: flags, presets, offset cache from %LOCALAPPDATA%\Vanta)
- [ ] About page (version, licenses: WPF-UI, Lucide, Inter, Bloxstrap port attribution)
- **Exit:** feature parity checklist vs vanta_injector.py ticked off.

## Phase 9 — Packaging
**Goal:** distributable exe.
- [ ] `dotnet publish` single-file self-contained, win-x64, compression
- [ ] Icon (.ico generated for Zox), version info (AssemblyName Zox, FileVersion, Product)
- [ ] Release notes + build script (`build.ps1`)
- **Exit:** `dist/Zox.exe` runs clean on this machine from a fresh path.
