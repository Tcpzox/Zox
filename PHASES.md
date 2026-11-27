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

39. **A `RenderTransform` left on a page makes `TranslatePoint` lie.** `Motion.Enter`
    animates by setting a live `RenderTransform` on the page element. Anything
    measured with `TranslatePoint` during or after that is in a *transformed*
    space, while `Margin` is applied in *untransformed* layout space. The
    tutorial's highlight boxes drifted by tens of pixels and no amount of
    arithmetic fixed it. The fix was to stop measuring: every highlightable
    mock item now owns its own ghost `Border` and cursor `Path` as Grid
    siblings, so "point at this" is a `Visibility` change and there is nothing
    to keep in sync. Also: `Loaded` never fires for a page shown by an
    off-screen capture harness, so anything built there must be built in the
    constructor.
40. **A default of `""` is not the same as "not declared".** `CommandRevert`
    defaulted to `""` while `IsAction` tested `CommandRevert is null`, so every
    one-way command in the tweak set — flush DNS, Winsock reset, TCP/IP reset,
    the community tweak script — silently claimed to have an undo. The page
    drew a *switch* for them, and unchecking reported "there is nothing to put
    back" forever. A default that is wrong about the majority of entries is
    worse than no default; it now defaults to `null`.
41. **Grid children added in code have no column unless you set one.** The
    tweaks page built each row's title and its switch into a two-column Grid
    but never called `Grid.SetColumn`, so both landed in column 0 and every
    switch drew on top of its own title. `StackPanel` hides this; `Grid`
    does not.

### Exit
- [ ] Every screen above has been redesigned **and** had its feature column worked through
- [ ] Each new feature has a Core unit test — no UI-only features
- [ ] `reference/DESIGN.md` tracker updated per pass
- [ ] `RELEASE_NOTES.md` updated per pass
- **Exit:** the app looks like the reference on every screen, and does noticeably more than it
  did at 0.1.0.

---

## Phase — installer, uninstaller, source protection (2026-10-06)

**Goal:** the thing the old build never had — a real installer that looks like
the app — plus obfuscation so a decompiled release does not read like the
source. Both verified by execution, not by build success.

### Built
- **`installer/Zox.Setup.csproj`** — standalone WPF app (WPF-UI 3.0.5), NO
  ProjectReference to the app: the installer shares zero code with the thing
  it installs, so obfuscating the app can never break it. Same brand
  dictionaries (copied, documented as copies), same hero wordmark, one violet
  pill. Detects .NET 8 Desktop Runtime (registry `InstalledVersions\x64\8.0`,
  then `dotnet --list-runtimes` parsing), offers the official download +
  Recheck when missing. Installs to `%LOCALAPPDATA%\Zox\app` — the `app`
  subfolder is load-bearing (see below). Start Menu + Desktop shortcuts and a
  HKCU Add/Remove Programs entry via WScript.Shell. `/uninstall` flag (or
  auto-detected existing install) turns the same window into the uninstaller:
  **keep settings (default)** removes only `app` + shortcuts + ARP; **delete
  everything** removes the whole `%LOCALAPPDATA%\Zox` root.
  `--selftest` constructs the window off-screen and verifies both render
  paths + the runtime probe; runs against the SHIPPED exe.
- **`scripts/obfuscate.ps1` + release.ps1 wiring** — Obfuscar 2.2.50 as a
  local tool in `tools/obfuscar/` (gitignored), one pass over Zox.Core.dll +
  Zox.dll: KeepPublicApi (BAML + System.Text.Json resolve by name), private
  rename, HideStrings, OptimizeMethods. `Mapping.txt` lands in
  `artifacts/obfuscation/` (gitignored — it is the de-obfuscation key).
- release.ps1 order: publish → obfuscate bin → **swap Core into Zox.Core's
  own bin** (the rebundle resolves the ProjectReference from there) →
  `--no-build` rebundle → sign → dist. Installer builds last, self-contained
  with `IncludeNativeLibrariesForSelfExtract=true` (without it the shipped
  exe died on window creation: `DllNotFoundException` at `HookWindowProc` —
  WPF's native libraries were not embedded).

### Gotchas
42. **The install dir must NOT be the app's data root.** `AppPaths.Root` is
    `%LOCALAPPDATA%\Zox` with settings.json/flags.json directly in it. an
    installer that puts Zox.exe beside those files turns "keep my settings"
    into file-by-file triage of the user's data. Install to `Zox\app`;
    "keep" deletes one subtree, "delete all" deletes the root, never a mix.
43. **Obfuscar skip rules are SIG-scoped.** `<SkipMethod type=... name=...>`
    is silently IGNORED; the real syntax is
    `<SkipMethod sig="method:Ns.Type::Member" />` nested in the Module. The
    ignored-attribute version shipped a build the NavProbe harness could not
    steer (it reflects on the private `MainWindow.GoToPage` by name).
44. **Obfuscar needs the WPF framework spelled out.** Without
    `<AssemblySearchPath>` pointing at
    `C:\Program Files\dotnet\shared\Microsoft.WindowsDesktop.App\8.x` it
    dies on `Unable to resolve dependency: PresentationFramework`.
45. **Single-file publish recompiles from obj/, so obfuscating bin before
    publish is a no-op and after publish only rewrites loose files nobody
    loads.** The working order is publish → swap obfuscated into bin (+
    Core's bin and both obj dirs) → `dotnet publish --no-build` rebundle.
46. **A self-contained single-file WPF exe without
    `IncludeNativeLibrariesForSelfExtract=true` builds green and crashes on
    first window creation** (`DllNotFoundException` from
    `SetWindowLongPtrWndProc`) — wpfgfx/PresentationNative/D3DCompiler were
    left as loose files a single file does not have.
47. **A DataGridCell template with `Padding` in its Border** (cell padding in
    the shared theme attempt) re-introduces the ±2px column jitter the
    WPF-UI template already solved — leave cell chrome to WPF-UI's implicit
    style and style only the pieces the owner called out.

### Exit
- [x] `pwsh scripts/release.ps1` end-to-end: obfuscated Zox.exe (7.4 MB) +
      Zox-Setup.exe (70 MB, self-contained) + payload/, exit 0
- [x] Obfuscated smoke test: NavProbe run against the OBFUSCATED DLLs —
      MainWindow constructs, 6/6 PASS (resources, chrome, hub layout,
      accent budget), FastFlags page navigates and captures (BAML +
      DataGrid live under obfuscation)
- [x] `Zox-Setup.exe --selftest` PASS from dist/ (payload found, runtime
      probe correct, both render paths)
- [x] 467 tests, 0 failed, 8 skipped; build 0 warnings
- **Not verified here:** a real `Install` click (it writes the real ARP key
  and copies into the real %LOCALAPPDATA% — needs the owner's go-ahead);
  screenshots of the new grids/hover states (standing rule: ASK).

## Phase — owner review pass: installer, Snap Tap, injection, fake functions (2026-10-08)

**Trigger:** the owner's friend — a machine with no .NET 8 — clicked Install and
nothing happened, and the same friend's machine reported "328 attempted ·
0 OK" with nothing injecting. Plus: Snap Tap did not work, the priority combo
did not change anything, and the installer was 70 MB.

### What was actually wrong (each one measured, not guessed)

1. **The installer needed a second file.** `FindPayloadDir()` looked for
   `Zox.exe` beside the exe or in `.\payload`, so a downloaded `Zox-Setup.exe`
   alone set a red status line and installed nothing. Measured by running the
   shipped exe in an empty folder: `payload found : NO`.
2. **70 MB was structural, not a setting.** A net8 installer that must run
   before .NET 8 exists has to be self-contained, and a self-contained WPF app
   is ~70 MB with compression. No flag fixes that; the TARGET has to change.
3. **Nothing ever fetched an offset table.** `FetchAsync` had exactly two
   callers, both on a button. The owner's machine has a 14,639-entry cache; a
   fresh install has none, every flag resolves to `NoOffset`, and the status
   line said "N attempted · 0 OK" — which is the friend's exact screenshot.
4. **Snap Tap was a switch that changed no input.** Three independent reasons:
   `ShouldSuppress(key, alreadyHeld: false)` was called with a literal `false`
   so the suppressing branch was unreachable; there was no `WM_KEYUP` handler,
   so the held-key set only ever grew; and nothing ever called `SendInput` —
   cancelling a key the game already holds cannot be done by filtering events.
5. **Priority had one push point.** `RobloxPriorityApplier.Apply` was called
   only from the Roblox rising edge, so changing the combo while the game was
   up did nothing until the next launch.
6. **Two settings and one whole feature were decorative.** `BatchSize`,
   `WriteDelayMs` and everything behind `CacheCleaner.PruneZoxData` (the age
   combo and the three cache/logs toggles) were saved and reloaded and read by
   nobody. A grep for each settings property's readers outside the settings
   plumbing is what found them.

### Built

- [x] Installer retargeted to **net48** (reference assemblies via
      `Microsoft.NETFramework.ReferenceAssemblies`, no Developer Pack needed)
      so it runs with no .NET 8 — 12.8 MB single file, app embedded.
- [x] `Payload.cs`: embedded-resource extractor with size-keyed reuse,
      sidecar fallbacks, a net48 executable-path helper, and an
      `AssemblyResolve` handler that loads WPF-UI out of the exe.
- [x] Runtime auto-install: downloads Microsoft's web installer
      (`aka.ms/dotnet/8.0/...`), runs `/install /quiet /norestart`, rechecks,
      falls back to the download page, accepts 8-or-newer.
- [x] In-window sheet for the uninstall question and the crash report — no
      `MessageBox` left in the installer or the app.
- [x] `--install` / `--uninstall` headless switches that call the button's own
      methods, so a release can be verified without a click.
- [x] `Zox.Core/Input/SnapTapPolicy` (pure, tested) + `SnapTapService` as a
      SendInput hook on its own message-pumping thread.
- [x] Auto-fetch of offsets when the table is empty (start-up and pre-inject),
      `InjectionOutcome.Describe` for the reason-bearing status line, the
      reference injector's module-size stale guard, and an already-set skip.
- [x] Priority applied on settings change as well as on Roblox appearing.
- [x] Batch/Write wired as the inject loop's cadence; the cleaner scheduled
      once per launch with the offset table explicitly protected.

### Gotchas hit

42. **A net8 installer cannot fix a machine that has no net8.** The one job is
    to run before the runtime does. Either carry the runtime (70 MB) or target
    the framework that is already there (.NET Framework 4.8). There is no third
    option that keeps the Fluent WPF window.
43. **An MSBuild property is resolved against the PROJECT's folder, not the
    repo root.** `-p:ZoxPayload=src/.../Zox.exe` made `Exists()` false, the
    `EmbeddedResource` silently vanished, and the build stayed green while
    shipping a 5.4 MB installer with no app inside. `Resolve-Path` plus a
    size assertion in the release script is what makes that failure loud.
44. **net48 is the only way to keep a Fluent WPF window small AND runnable
    before .NET 8 exists.** The reference-assemblies NuGet package removes the
    Developer Pack requirement, but net48's BCL is a smaller world:
    `Environment.ProcessPath` and `Path.GetRelativePath` do not exist (both
    needed helpers), and its reference assemblies carry no nullability
    annotations — so `string.IsNullOrEmpty` guards no longer tell the compiler
    anything, and the null-state checks have to be length patterns
    (`path is { Length: > 0 }`) instead.
45. **A stale `%TEMP%`-adjacent staging flag is a cleanup bug.** The "unpack
    once" path set the "we wrote it" flag only on the write branch, so a
    second install left 7.4 MB in `%LOCALAPPDATA%\Zox-Setup` forever — found
    by running install → uninstall → `ls`.
46. **`AppContext.BaseDirectory` for a single-file app is the EXE's folder**
    (not the extraction temp dir), so the payload lookup was never the problem
    — the missing second file was.

### Exit
- [x] 490 tests pass (8 live skipped), 0 warnings
- [x] NavProbe full check passes (resource keys + hub layout + accent budget)
- [x] `dist/Zox.exe` 7.4 MB, `dist/Zox-Setup.exe` 12.8 MB, both rebuilt by
      `pwsh scripts/release.ps1` after the last edit
- [x] Installer verified on the shipped artifact, alone in an empty folder:
      `--selftest` PASS, `--install` → app + shortcuts + ARP entry,
      `--uninstall` → all removed, data kept
- **Not verified here:** live injection into a running Roblox, the Snap Tap
  hook against real key presses, and the priority change against a live
  client — all three need the owner present. The log lines to look for are in
  the notes above (`snaptap: on · A D, W S`, `offsets: automatic fetch — …`,
  `launch: Set N Roblox process(es)…`).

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

---

## Owner review pass (2026-10-04)

Nine items, driven entirely by clicking the app. What follows is what each one
actually turned out to be — several were not what they looked like.

- [x] **Hub stayed open behind the manager.** `LauncherWindow.OpenManager`
      showed the manager and returned. It now closes the hub. Safe against a
      premature shutdown because the manager is visible *first* and App.xaml
      sets no `ShutdownMode`, so WPF's `OnLastWindowClose` keeps the process
      alive on the manager.
- [x] **Home's heading had a stray `+`** and the quick actions were three
      full-width boxes in a `UniformGrid` — a 16px glyph and one word spread
      across 900px of panel. Now a fixed-width row of cards, icon and label on
      one line. Fixed width is the load-bearing part: it is what stops the
      cards stretching apart whatever the window is doing.
- [x] **Two pages both called "Flag Editor".** Renamed to Flag Editor (the
      list you manage) and Add new flag (the composer). Tags deliberately did
      NOT change — navigation, NavProbe and the pages key off tags.
- [x] **The `✓` column header became a real toggle** (a checkbox over the
      tick column), and All/None/Invert became an All/New switch, where New
      means "not injected yet" (`Status == Pending`).
- [x] **The flag table could not be edited, could not remove one flag, and
      injected everything when nothing was ticked.** Values are editable in
      place, each row has Remove, and `TargetFlags()` returns the ticked rows
      with no fallback to all.
- [x] **Destructive actions confirm**: Clear, Import and replace-paste, each
      naming the number of flags at stake.
- [x] **Paste dialog redesigned** into a `FluentWindow` on the app's own
      tokens, with a live preview of the parse result.
- [x] **Channel picker was disabled** with one hardcoded item. Now filled from
      `BootstrapperScanner.Scan()` and persisted to `App.Settings.LaunchSource`.
- [x] **Offsets: two of the three sources were dead.** Measured 2026-10-04 —
      `AxoIsAxo/roblox-fflags` and `luau/UniversalOffsetDumper` both 404 on
      `main`. Replaced with imtheo.lol (JSON first so its `Dumped At` stamp is
      what dates the dump, HPP as fallback) and
      `NtReadVirtualMemory/Roblox-Offsets-Website`. Counts: imtheo 14,636,
      NtRead 14,341, **union 15,244**, ~600 shared flags disagreeing because
      they are different Roblox builds.

### Two bugs this surfaced, both worth writing down

1. **The flag list existed three times in memory.** `FastFlagsPage`,
   `FlagEditorPage` and `MainWindow.SaveFlags` each built their own
   `FlagStore`. A flag added on one page was written to disk but never appeared
   on the other, and Save called `store.Load()` — re-reading the file over the
   top of the user's unsaved edits and writing *that* back. Now one
   `FlagStore.Shared`, saved on every mutation.
2. **The value-edit rule lived in the wrong layer.** Re-inferring the type and
   re-arming the flag on a value change was written on `FlagRow`, in the App
   project, where no test can reach it. Moved to `FlagEntry.SetValue` where it
   is a rule about a flag rather than about a table row, and tested.

### Found again at the final pass — the sharing fix had two loose ends

Both were introduced BY the fix above, which is the part worth remembering:
sharing one store only helps if nothing re-reads the file underneath it.

- **`_flags.Load()` in a page's `Loaded` became a data-loss bug.** Both
  `FlagEditorPage` and `PresetsPage` called `Load()` "so the list would be
  current". On a private store that was harmless. On the shared one it re-read
  `flags.json` over the live list, so navigating to Presets and back could
  discard a value you had typed and not yet saved. Removed from both; the
  shared store is loaded once and saved on every mutation, so it is current by
  construction.
- **`PresetsPage` was still on its own store, and "Load (replace)" had no
  confirmation.** So loading a preset there wrote the whole list back through
  a stale copy — wiping edits made on the flag pages — and replacing the user's
  list silently, which is exactly what item 5 asked to stop. Moved to
  `FlagStore.Shared` and given the same Yes/No-with-a-count confirm the other
  replace paths got.
  `InjectionHost.AutoInjectAsync` still reads its own store from disk on
  purpose: it never saves, so it cannot clobber anything.

### The "+" heading, decided rather than left half-done

Item 2 named the `+` on Home. Removing it there alone would have left three
heading conventions in one app (`Flag Editor`, `+ Presets`, `+ Settings`), so
it is gone from every page — including the placeholder titles — and the theme
comment that documented it as the reference convention now says why it was
wrong.

### Gotchas hit (the numbered list above)

35. **`Headers?.Last` is not a thing.** `HttpContentHeaders` has
    `LastModified`; `Last` resolves to the LINQ `Enumerable.Last()` extension
    through `IEnumerable<KeyValuePair<...>>`, and `Headers?.Last` then fails to
    compile with *"method group cannot be made nullable"* — a genuinely opaque
    error for a typo. Cost two build cycles once.
36. **A raw string literal cannot end with `"`.** `"""{"FFlagFoo": "true"""` is
    a lexing error, not a string; use escaped `"{\"FFlagFoo\": \"true\"` in
    `[InlineData]`. Same class of trap as JSON braces at the start of a XAML
    attribute value, which XAML reads as a markup extension (`{}{...}` escapes
    it — the paste dialog hit this).
37. **Off-screen captures need the page's own `Loaded` raised.** WPF raises
    `Loaded` when an element joins a tree under a *shown* window, so NavProbe's
    unshown window left every page's `Loaded` unrun and the flag table captured
    as an empty grid — which reads as a data bug, not a harness bug.
38. **`await` does not return you to the UI thread unless there is a
    SynchronizationContext.** The paste dialog's preview read `TextBox.Text` on
    a pool thread and mutated controls after the await; fine in the app, fatal
    in any host without one. Snapshot on the UI thread, parse off it, hop back
    through `Dispatcher.InvokeAsync` explicitly.

### Exit
- [x] 451 tests pass (8 live skipped), 0 warnings
- [x] Every changed screen re-verified by rendering the real window
      (`tools/NavProbe`, now with `--paste-shot` for the dialog)
- [x] `dist/Zox.exe` rebuilt after the last edit, not before it
- **Not verified here:** live injection still needs a running Roblox and an
  elevated process, exactly as before.

---

## Phase — injection fixed at the root, offset sources you choose

The owner reported injection broken and suspected offset merging. The log
confirmed it and the fix went deeper than the symptom.

- [x] **Root cause found in the app's own log**: `offsets: 2 source(s)
      merged · 15,249 entries · 13,733 disagreeing key(s) taken from the
      newer dump` — two dumps of two DIFFERENT Roblox builds merged into one
      table, the winner picked by HTTP `Last-Modified`. A table answering for
      two builds is wrong for both; flags wrote to addresses that meant
      something else on the client's build and read back UNSAFE/REVERTED.
- [x] **Version-aware merge replaces Last-Modified.** Tables whose dump
      version matches the client (from `BootstrapperScanner` →
      `VersionGuid`) win outright; foreign-build tables may only FILL keys the
      client's dumps don't cover and can never overwrite a client-defined key.
      The owner's install is `version-02c37bc51a384b8f`, which matches the
      imtheo dump exactly — the NtRead dump at the time was a different build.
- [x] **Second bug live-verified on the way**: imtheo's JSON nests the real
      flag table two levels down (`FFlagOffsets.FFlags`); the parser scanned
      one level, read ZERO flags from JSON, and silently fell back to the HPP
      copy — which is what lost the version stamp and enabled the bad merge.
      `OffsetParser.FindTable` now walks known container keys (depth 2) and
      `FindVersion` reads the dump's version stamp from JSON or HPP comments.
- [x] **Settings → Offsets: source picker.** imtheo / NtRead / all (default)
      / custom URL, plus a "Match my Roblox version" toggle (default on) and
      a detail line showing the current table's size, source, dump date and
      whether it matches the client. Persisted in `ZoxSettings`.
- [x] **Fuzzy-offset setting honored.** `ZoxSettings.FuzzyOffsets` existed
      and the engine ignored it; `InjectionService` now resolves strictly
      when it is off (vanta_injector parity).
- [x] **Copy flags** (from vanta_injector.py's copy feature): toolbar
      "Copy flags" copies the SHOWN flags — the filter box is the picker — and
      every row has a per-row copy. Same `{name, value, type}` array the
      exports write, so clipboard → Import/Merge/Paste round-trips.
- [x] **One Export button with a choice** (owner request, second pass):
      Export… opens a dialog — full list / passed only / failed only, each
      with a live count and an empty-"passed" warning — instead of the toolbar
      carrying one button per flavour. `FlagExportKind.Full` added; `Select`
      and `Count` handle it, file name `zox-flags-full.json`.
- [x] **CTT is copy-only, not run-from-Zox** (owner request: running it from
      Tweaks got Zox flagged as a virus). `TweakDefinition.CopyCommandOnly`
      added; the row's button copies the command and the row text says how to
      run it (elevated terminal, paste, Enter). `TweakApplier` refuses to
      execute copy-only commands even when asked directly — two layers, so
      "the button doesn't do it" and "it cannot be made to do it" are
      different guarantees. Tested at both layers.
- [x] **Tutorial page is screenshots of the real app** (six steps via
      `--element-shot`, regenerated by `scripts/tutorial-shots.ps1`), not a
      hand-drawn mock with drifting highlight boxes.
- [x] **Home/Flag Editor share one OffsetManager** (`InjectionHost.Offsets`);
      Home used to build its own, racing the cache and ignoring the source
      choice. A failed fetch keeps existing statuses instead of wiping them.

### Gotchas hit

39. **Merging offset tables across builds is not a merge, it is a coin flip
    with extra steps.** Any two tables that disagree are tables of different
    builds unless proven otherwise; "fresher wins" assumes freshness is
    meaningful across builds, which it is not.
40. **Clipboard writes can throw `COMException` while another process holds
    the clipboard open** — retry briefly rather than telling the user copy
    failed for a reason they cannot fix.
41. **A launcher that pipes a remote script into PowerShell is wearing a sign
    that says "flag me".** The AV signature Zox picked up was not wrong about
    the behaviour — it was Zox's behaviour. Commands that fetch-and-execute
    belong to the user's terminal, not the app's process tree; the app's job
    is to hand over the text.

### Exit
- [x] 467 tests pass (8 live skipped), 0 warnings — including 12 new
      `OffsetVersionMergeTests` covering the version rule, foreign-fill and
      the nested-container parser, plus copy-only CTT coverage at both the
      set and applier layers
- [x] NavProbe full check passes; changed screens captured off-screen
      (UAC blocked a live launch — unattended prompt times out — so the
      off-screen capture remains the sanctioned visual path)
- [x] `dist/Zox.exe` rebuilt after the last edit, not before it
- **Not verified here:** live injection against a running Roblox (needs the
  owner present; `ZOX_LIVE_ROBLOX=1` tests exist and stay skipped).

## Phase — the light background window, quick-inject, a Logs tab

The owner's wave-3 list, with the stated main goal first: make Zox light
enough to sit on a low-end PC while Roblox runs.

- [x] **Compact background window** (`Windows/CompactWindow.xaml`): after a
      successful launch — from the hub's Launch or the manager's Save and
      Launch — the heavy shell closes and a small wordmark window takes over:
      the hint line, a live status dot ("Roblox running · managing (pid …)" /
      "Waiting for Roblox"), and a Settings button that brings the manager
      back. Deliberately minimal: no NavigationView, no DataGrid, no skin
      image, no Mica (backdrop None), no animated entrance. Management keeps
      running because `InjectionHost` is process-wide; the window only proves
      it. Closing it exits the app (OnLastWindowClose), and the hint says to
      leave it in the background.
- [x] **Close button fixed.** Root-caused by reading Wpf.Ui 3.0.5's IL:
      `TitleBar.CloseWindow` does `if (ForceShutdown) UiApplication.Current
      .Shutdown(); else _currentWindow.Close();`, where `_currentWindow` is
      captured in `TitleBar.OnLoaded` via `Window.GetWindow(this)`. In Zox that
      capture went stale across the hub→manager handoff, so the manager's ✕
      called Close() on a dead window — the app's DispatcherUnhandledException
      handler swallowed the NullReferenceException and the window just sat
      there. The fix handles the TitleBar's `CloseClicked` event (raised
      BEFORE the library's call, per `OnTemplateButtonClick`'s IL) and closes
      our own window by name. Same wiring in CompactWindow.
- [x] **Quick-inject (vanta parity):** double-click a row or press Enter in
      its value box → that ONE flag injects immediately, overriding the ticks
      for that one write. Enter rides `PreviewKeyDown` (a TextBox consumes
      plain Enter before it bubbles); the gesture goes through the shared
      gate, so it cannot race the auto-injector.
- [x] **Row icons:** 8px gap between copy and remove (column 72→82), both
      resting white, hover lighting only the hovered button (each button's own
      `IsMouseOver` trigger on its own border — the theme styles were already
      per-button; the screenshots' "both light up" was the zero-gap pair).
- [x] **Logs tab** (`Pages/LogsPage`): live view over the EventSink history
      with today's log file as the fallback after a restart; filter — All /
      Flag injection / Errors / Debug — driven by a new `LogsFilter` setting,
      editable on the Settings page's LOGS section AND on the page itself
      (one stored value, both places agree). Copy all + Open folder. Tail
      follow only when the reader is at the bottom; the box self-caps so a
      chatty sweeper can't grow an unbounded buffer.
- [x] **Five new tweaks:** multimedia timer resolution (ClockRefreshInterval,
      reverts to the stock 156), suggested apps/tips off (ContentDelivery
      Manager + CloudContent), advertising ID off, Narrator quick-start off,
      Explorer IconsOnly for snappier folders on low-end machines. All HKCU,
      all reversible in the existing shape, none of the banned knobs.
- [x] **Watcher idle stretch:** when Roblox is NOT running the poll sleeps
      3× its interval — the process snapshot is the app's main recurring CPU
      cost, and nobody launches Roblox between two ticks of a 2-second clock
      (auto-inject still fires well under 4s after the client appears).

### Gotchas hit

42. **A library's caption buttons are its own window's business.** WPF-UI's
    TitleBar does not close "the window" — it closes `_currentWindow`, a
    field captured when the TitleBar itself loaded. Any app that swaps
    windows (launcher → manager) inherits whatever that capture points at.
    Read the IL before concluding a click handler is "fine in the template";
    ours now handles `CloseClicked` first and closes by name.
43. **`ForceShutdown` is the escape hatch nobody tells you about.**
    `CloseWindow` checks it first; had we set it, every close would have
    shut the whole process down — worth knowing before copying it into a
    window that is meant to stay in the background.
44. **`Window.GetWindow` is not authoritative at design time.** NavProbe's
    off-screen Loaded raise drives `TitleBar.OnLoaded` too; the capture path
    must tolerate a null hosting window there or the probe crashes in a
    place no user ever runs.

### Exit
- [x] 490 tests pass (8 live skipped), 0 warnings
- [x] NavProbe full check passes; Logs page, Settings LOGS section and the
      FastFlags grid captured off-screen (`artifacts/wave3-*.png`)
- [x] Tutorial PNGs regenerated (embedded resources) before the release build
- [x] `dist/Zox.exe` rebuilt after the last edit, not before it
- **Not verified here:** a live click on the manager's ✕ (needs the owner
  present with the window on screen — UAC blocks the unattended path), and
  live quick-inject against a running Roblox (`ZOX_LIVE_ROBLOX=1` tests stay
  skipped).

## Phase — mini mode you can reach, a Device tab, real memory numbers

The owner's follow-ups: reach mini mode from anywhere, explain and shrink its
memory, add a shareable Device tab, and put quick-inject on the hub.

- [x] **Mini mode button in the manager** (bottom bar, next to Save): the
      handoff that previously only existed on a launch is now a first-class
      action — `HandOffToMini()` releases the skin, shows the compact window,
      then closes the shell.
- [x] **Hub Quick inject**: writes the SAVED flag list into the running
      client from the hub itself (the game-opened-first case), through the
      shared gate, and hands off to mini mode on success. Refuses honestly
      with no flags or no Roblox.
- [x] **Skin released on handoff.** `Skin.Background` is a static frozen
      WriteableBitmap — one whole decoded frame (8 MB at 1080p, 33 MB at 4K)
      held for the process life even with no window bound to it. Mini mode
      calls `Skin.Release()`; reopening the manager calls `Skin.Load()` again.
      This was most of the "70 MB instead of 50" the owner measured.
- [x] **Working-set trim**: `WorkingSet.Trim()` — GC.Collect compacting,
      then `SetProcessWorkingSetSize(-1,-1)` on an idle dispatcher pass after
      the compact window settles. This is the honest floor for a WPF process;
      the owner's "under 1 MB" is not achievable for .NET 8 WPF and the
      release notes say so plainly.
- [x] **Device tab** (`Pages/DevicePage`): Windows (ProductName +
      DisplayVersion + build.UBR), CPU (CentralProcessor\0 + threads), RAM
      (GlobalMemoryStatusEx), GPUs (display-class registry keys, software
      adapters skipped), the scanned Roblox client and its build, Zox's own
      version. Copy report = clipboard text WITHOUT usernames, paths,
      serials or MACs — the sensitivity boundary is the design, not an
      accident. Reads on demand on a background thread; nothing runs while
      the page is not open.
- [x] **Hub layout**: the links row is Launch / Flag Editor / Settings /
      Quick inject — NavProbe's hub check re-passes with the fourth link in.

### Gotchas hit

45. **`await` does not return you to the UI thread — again, from the other
    side.** The Device page's reload continuation touched controls from a
    pool thread in NavProbe's context (no SynchronizationContext at raise
    time). Marshalling is now explicit (`Dispatcher.InvokeAsync`), per the
    standing gotcha #38, not per hope.
46. **`ImageSource` has no `PixelWidth`.** Only `BitmapSource` does — the
    skin's `ImageSource?` needs a pattern-match before measuring. The
    compiler catches it; a cast-free log line is nicer than an ugly one.

### Exit
- [x] 490 tests pass (8 live skipped), 0 warnings
- [x] NavProbe full check passes (hub re-measured with the fourth link);
      Device page captured off-screen (`artifacts/wave4-device.png`)
- [x] `dist/Zox.exe` rebuilt after the last edit, not before it
- **Not verified here:** the actual post-trim Task Manager number on the
  owner's machine (needs a live run), and the Device page's real values on a
  machine that is not this dev box — both are one-double-click checks.
