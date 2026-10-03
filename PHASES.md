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
- **Finish every task with a fresh `dist/Zox.exe`** — `pwsh scripts/release.ps1`.
  The owner tests by double-clicking that file, never by running a script and
  then launching a build: a green `dotnet build` proves the code compiles, not
  that what they run is the code that was just written. A task is not done
  until the exe they double-click contains it. If the release script refuses
  because `dist/Zox.exe` is still running, that is the app being left open —
  close it and re-run, do not skip the step. This is also the reason every
  finding is recorded with how it was measured: the next person must be able
  to re-derive it from the shipped exe.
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
**Goal:** the first window the user sees. **Redesigned 2026-10-02** to the owner's own
mockup — see `reference/DESIGN.md` "Window Z".
- [x] `Launch/BootstrapperScanner` — Roblox + Voidstrap/Bloxstrap/Frostap discovery, newest-first,
      custom path, running-process detection. 16 tests, incl. the verified Voidstrap layout
- [x] `LauncherWindow` — three full-tile action cards (Launch / FastFlags / Settings), source
      dropdown, Rescan + Browse, selection persisted to settings.json
- [x] `MainWindow` stub — gives the FastFlags/Settings cards somewhere honest to go until Phase 6
- **Exit:** ✅ **Verified by hand 2026-10-02.** Both cards render, the scanner finds
  `Voidstrap · version-02c37bc51a384b8f`, and both buttons work (launched Roblox, opened the
  manager stub). The manual run also caught a startup-ordering bug: `base.OnStartup(e)` displays
  the window, so it was firing `Loaded` before the file logger was subscribed and those lines
  were lost. Fixed by doing init before `base.OnStartup(e)`.
  **Fixed again 2026-10-02 (human pass on a real screen):** three real defects the
  build and the tests could never have caught. (1) **Every card except Launch crashed
  the app** — the pack URI said `Zox.App;component`, but `AssemblyName` is `Zox`, so
  `FileNotFoundException` came out of WPF's navigation stack and went only to the
  Windows Event Log. (2) **The skin background never appeared** — `BitmapImage.Freeze()`
  threw "This Freezable cannot be frozen" and the catch turned it into a warning, so
  the image failed on every launch. (3) **The window could not be moved at all** —
  `ExtendsContentIntoTitleBar` gave no reliable drag region; now an explicit strip.
  Also: resized to Voidstrap's footprint (660x430), and the cards got a custom
  ControlTemplate because WPF-UI's hover is light BLUE and whitens the label.
  `App.InstallCrashHandlers` now means a future UI fault logs + reports instead of
  killing the process.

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
  **Fixed 2026-10-02 (found by a human pass):** the sidebar tabs and the Home quick actions did
  nothing at all, silently. Cause: WPF-UI's `NavigationViewItem.OnClick` only acts when
  `TargetPageType` is set, and `SelectionChanged` is raised only from inside WPF-UI's own
  `NavigateInternal` — so tag-only items can never navigate and can never raise it (CODEBASE.md
  gotcha 20). Now each item's `Click` is wired in `MainWindow.OnLoaded`, `IsActive` is set
  explicitly, and every navigation is logged. Still known-open: the violet accent override did
  not win against WPF-UI's own dictionary (fixed later by overriding `SystemAccentColor*`),
  and the `NavigationView.TitleBar` did not render at all — see gotcha 30, both resolved.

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
- [x] `Pages/FlagEditorPage` — official flag browser (fetch + cache + search + add)
      *(delivered in Phase 8)*
- [ ] drag-drop onto the table; inline single-flag edit
- **Exit:** 236 tests green (8 live skipped). **NOT yet run against Roblox** — needs a human
  pass: start Roblox, Import, Inject, check statuses. Live test available:
  `ZOX_LIVE_ROBLOX=1 dotnet test --filter "FullyQualifiedName~LiveInjection"`.
  Behaviour note: with Roblox closed the run is REJECTED and flags stay Pending rather than
  being marked NO OFFSET — a closed game says nothing about the offset table.

## Phase 8 — Presets, Settings, migration, polish ✅ (built, not yet run)
**Goal:** parity with v3.1 + extras.
- [x] `Pages/SettingsPage` — engine toggles (verify, VPEX, fuzzy, auto-inject), bool size,
      write delays, re-assert group, launch source picker with re-scan + Browse. Binds to the
      live `App.Settings`; writes through on a 500 ms debounce so no Save press is needed
      (the strength control still previews live rather than persisting)
- [x] Background picker — **Choose...** copies the image into `%LOCALAPPDATA%\Zox\skins\`
      so the skin outlives the original file; **Use default** reverts
- [x] Background strength control — live preview, 0–100%, maps to `BackgroundOpacity`
- [x] `Pages/AboutPage` — version, runtime, data folder, credits/licences, open data + logs
- [x] `Motion.cs` — shared blur-to-sharp entrance, used by the hub, the shell and every page
- [x] `Flags/PresetStore` — one JSON file per preset, written in the plain object shape the
      Python injector reads so presets move both ways. `IsValidName` refuses any name that
      could escape the presets folder (a preset name is a file path)
- [x] `Pages/PresetsPage` — save current flags, load back as **Replace** or **Merge** (kept
      separate on purpose), delete, plus the Vanta import button
- [x] `Flags/OfficialFlagStore` — the community FFlag tracker the Python tool used
      (MaximumADHD/Roblox-FFlag-Tracker, verified live: HTTP 200, 23,311 scalar entries).
      Handles both shapes it serves (bare object live, `{ts, flags}` cached) and keeps the
      last-good cache when a refresh fails
- [x] `Pages/FlagEditorPage` — search 23k flags, add selected or all matches, capped at 500
      rows per view. Merges into the working list, never replaces it
- [x] `Flags/VantaImporter` — one-time migration from `%LOCALAPPDATA%\Vanta`: flags, presets,
      offset cache, official-flag cache and settings. Every step optional and individually
      reported; a corrupt source file never overwrites a good cache
- **Exit:** 308 tests (8 live skipped), 0 warnings. Shapes were read off a REAL Vanta install
  and the tracker URL was checked live, not guessed. **Not yet run end to end** — needs a human
  pass: browse a flag, add it, save a preset, load it back, then Import from Vanta.
- [ ] Overrides as a distinct concept (the Python tool keeps `overrides.json` separately from
      `flags.json`; Zox treats overrides as just flags today)
- **Exit:** feature parity checklist vs vanta_injector.py ticked off.

## Phase 9 — Packaging ✅
**Goal:** distributable exe.
- [x] `dotnet publish` single-file, win-x64. Two artifacts: `dist/Zox.exe` (7.2 MB,
      framework-dependent, needs .NET 8 Desktop Runtime — the default, like Bloxstrap) and
      `dist/Zox-standalone.exe` (72 MB, self-contained + compressed, needs nothing). The
      standalone build writes to its own filename so a 72 MB artifact can never quietly
      replace the 7 MB one people run daily
- [x] Icon (generated from `branding/favicon.svg` by `branding/convert.py`) and version info
      (`Product`, `AssemblyTitle` → File description, `FileVersion`, `Copyright`, `Company`)
- [x] `RELEASE_NOTES.md` — what the build does, both artifacts, and an explicit list of what
      is *not* yet verified
- [x] Build script: `scripts/release.ps1` supersedes the planned `build.ps1`;
      `scripts/sign-release.ps1` handles Authenticode + timestamping + SHA-256 manifest
- **Exit:** ✅ **VERIFIED 2026-10-02.** `tools/verify-fresh-launch.ps1` copies each published
  exe to a throwaway directory, launches it, and reads `%LOCALAPPDATA%\Zox\logs`. Both
  artifacts started clean — data folder resolved, Voidstrap install found, hub shown, zero
  errors. The manager window was also seen opening and navigating
  (`nav -> Settings` / `frame -> SettingsPage`) from the published standalone build.
- **Fixed 2026-10-02 (found by actually running the release script):**
  - **`-SelfContained` had never worked.** It set the compression flag but never passed
    `-p:SelfContained=true`, so it always built a framework-dependent bundle and then failed
    on NETSDK1176. A documented release variant that produced nothing.
  - **`Company` was dead config.** `<Company Condition="'$(Company)' == ''"></Company>` never
    fired, because the SDK already defaults `Company` to `$(AssemblyName)`.
  - **`OriginalFilename` says `Zox.dll`.** The SDK derives it from the assembly name, not the
    exe name, and exposes no property to override it (one was tried and silently ignored).
    Cosmetic; documented rather than faked.
- **Fixed 2026-10-03 (found by auditing the scripts, not by using them):**
  - **`dev.ps1` never actually ran the unit tests.** It built only `Zox.App` and then ran
    `dotnet test --no-build`, which matched no test project, printed nothing and exited 0 —
    so a green "Running tests..." line meant *zero* tests. It now builds `Zox.slnx` and
    aborts unless the output reports a non-zero `Total:`.
  - **`dev.ps1 -SelfContained` was broken on a clean tree.** It pointed at a Release publish
    that `dev.ps1` itself never produced, so it always died at "build first". It now delegates
    to `release.ps1 -SelfContained` and launches `dist/Zox-standalone.exe`.
  - **`release.ps1 -Sign` produced an unsigned `dist/Zox.exe`** — the copy ran before the
    signer, which only rewrote the copy inside `bin/`. Signing now happens before the copy,
    and the SHA-256 manifest travels with the exe into `dist/`.
  - **`release.ps1` now fails in ~2 s instead of ~2 min** when `dist/Zox.exe` is still running
    and locked, instead of building everything and dying at the final `Copy-Item`.
- **No `build.ps1` was written, deliberately** — `release.ps1` (publish + sign) and
  `dev.ps1` (clean → build → test → run → tail log) already cover it, and a third script
  that only reorders those two is a third thing to keep in sync.
- **Still needs a human:** the violet accent, the skin and the entrance animations, and the
  full Phase 8 flow end to end.

## Phase 10 — Screen-by-screen redesign & feature growth
**Goal:** the app *works*. Now make it look and feel like the thing, one screen at a time —
and grow the feature set while we are in there.

**How this phase runs.** One screen per pass, logged in `reference/DESIGN.md`.

- **Redesign and features travel together.** A pass that only changes colour is wasted work.
  If a screen is being rebuilt anyway, add what it is missing.
- **Every feature goes Core → test → UI.** Logic lands in `Zox.Core` with a unit test before
  any XAML touches it, so the feature is testable without a screen. Then wire the UI, then add
  a line to `RELEASE_NOTES.md`.
- **Do not batch screens.** One pass per screen keeps the diff reviewable and stops a
  half-finished redesign leaking into the next one.
- **A pass is not done when the pixels move** — it is done when the screen has been looked at
  on a real monitor and the features added to it actually work.
- **Record the outcome** in the DESIGN.md tracker, and tick the boxes below.

### Biggest gap found while planning this phase

> **The entire Roblox install/update engine has no UI.** `RobloxInstaller`,
> `VersionCheck`, `PackageManifest`, `CdnClient` and `PackageMap` exist in `Zox.Core`, were
> verified against a real 218 MB install, and are referenced **nowhere in `src/Zox.App`**.
> There is no sidebar entry, no page, no button. It is the most valuable thing in the
> codebase and a user cannot reach it.

That is a Phase 4–5 feature that was built and verified and then never surfaced. It goes
first: a worked engine with no door is worth more than another screen's colours.

### Per-screen passes

| # | Screen | File | Redesign | Features to add |
|---|---|---|---|---|
| 10.1 | **Deployment** (new) | `Pages/DeploymentPage` | new | Install / update Roblox from the verified engine: version check, package list with progress, MD5 + size per package, cancel, "repair" a broken install, launch when done |
| 10.2 | Launcher hub | `LauncherWindow` | polish | Channel support (FeatureHarmony), jump-to-place / recent games, surface the deployment page, remember window size if resizing is allowed |
| 10.3 | Manager shell | `MainWindow` | polish | Global search across flags + presets, command palette, collapse-state memory, real section header instead of a label |
| 10.4 | Home | `HomePage` | polish | Wire the quick actions to be useful, surface deploy/update state, show offset-cache freshness at a glance |
| 10.5 | FastFlags | `FastFlagsPage` | polish | **Drag-drop onto the table**, **inline single-flag edit**, Edit & Inject, filter by type/status, export to clipboard, multi-select ranges |
| 10.6 | Flag Editor | `FlagEditorPage` | polish | Pin/favourite flags, preview which are already yours before adding, bulk add with dedupe count, show default vs your value |
| 10.7 | Presets | `PresetsPage` | polish | **Overrides as a distinct concept** (`overrides.json` separate from `flags.json`, as the Python tool does), rename, duplicate, export/import preset file |
| 10.8 | Settings | `SettingsPage` | polish | Named engine profiles, import/export settings, the test-mode toggle the reference's bottom bar implies |
| 10.9 | About | `AboutPage` | polish | Licence list, links, "what am I running" build stamp |

### Exit
- [ ] Every screen above has been redesigned **and** had its feature column worked through
- [ ] Each new feature has a Core unit test — no UI-only features
- [ ] `reference/DESIGN.md` tracker updated per pass
- [ ] `RELEASE_NOTES.md` updated per pass
- **Exit:** the app looks like the reference on every screen, and does noticeably more than it
  did at 0.1.0.

---

## Screenshot review pass

Fixes found by reading the rendered app rather than the code. Two were
structural, three were cosmetic, and the important part is *how* they were
found: the first one could not be fixed from a screenshot at all.

- [x] **Manager window had no window chrome and could not be dragged.** No
      minimize/maximize/close anywhere. Root cause: `NavigationView.TitleBar`
      is accepted and then silently discarded — WPF-UI 3.0.5's NavigationView
      template has no slot for it. Moved the `ui:TitleBar` into the window's
      own grid, full width, above the NavigationView. Verified by measuring the
      real window (see `tools/NavProbe`), not by eye.
- [x] **Manager window was not draggable** even where the chrome existed. Wired
      an explicit `PreviewMouseLeftButtonDown` → `DragMove()` on the titlebar,
      ignoring presses that started on something interactive.
- [x] **Titlebar header was decorative, not functional.** It held
      `HOME / FASTFLAGS / ABOUT` TextBlocks that were never clickable — and had
      never even rendered, because of the bug above. Removed; the sidebar
      already navigates.
- [x] **Flag Editor column header was unreadable** — a near-white bar under
      near-white text. WPF-UI themes `DataGrid` but not
      `GridViewColumnHeader`. Implicit style in `ZoxTheme.xaml`.
- [x] **Collapsed nav pane clipped its header** to "Config". Headers are now
      hidden entirely when the pane collapses.
- [x] **About led with the logo** while every other page leads with its
      heading. Wordmark moved to a footer signature.
- [x] **Three input boxes looked like blank rectangles** — WPF-UI's `TextBox`
      has no `Watermark`. Each now layers a hint `TextBlock` that clears on
      first keystroke (FastFlags filter, Flag Editor search, Preset name).
- **Exit:** 308 tests pass (8 live skipped), 0 warnings, `dist/Zox.exe`
  rebuilt. **Still needs a human pass** for the visual side: the accent recolour, the skin and
  the entrance animations are verified in code and by measuring the real controls
  (`tools/NavProbe`), not on screen. The claim that the app could not be launched here at all
  was wrong — UAC is off on this machine; see Phase 9 and gotcha 34.
