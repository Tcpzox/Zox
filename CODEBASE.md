# Zox — Codebase Map

Read this file first. It tells you what every file contains so you don't
have to re-explore the project. Keep it updated when adding/moving files.

**Toasts, opt-in, 2026-11-24 (owner: "add toast that replaces old one if there a new, with a X to close it and auto close in 3seconds, match the style", then "just put it in setting if someone want they can turn it on").**

**They ship OFF.** `ZoxSettings.ToastsEnabled` (default `false`) is checked once in
`ToastHost.Show`, which every call site goes through, so the wiring is all still there and
the Settings toggle (Settings → Motion → Notifications, next to Animations) is the only
thing that makes one appear. The toast repeats what the page status line already says, and
a card over the Flag Manager table is taste, not a fix - so it is not decided for anyone.
`NavProbe --toast-shot` asserts BOTH states: `Show()` draws nothing while the setting is
off, then opts in the way the toggle writes it, renders at 0.4 s and pumps 3.2 s to prove
the auto-close.

`ToastHost` (`src/Zox.App/ToastHost.xaml(.cs)`) is one overlay per window, not a second
window: the card is a `SurfaceOverlay` (`#17171A`) panel with a `CardBorderHover` hairline,
the same 8px `Radius3` as a card, a tone dot (green / amber / red / grey), the message and a
24px `ZoxRowIconButton` carrying `Dismiss16`. Three rules make it behave like one toast
rather than a queue:

1. **A new message replaces the one on screen.** `Present` swaps the text and restarts the
   three-second `DispatcherTimer`; the entrance animation only runs when the card was
   hidden, so a burst of results does not blink the same card in and out.
2. **Nothing stale can hide a newer toast.** A `_generation` counter is bumped on every
   show/dismiss; the timer tick and the `Motion.Exit` completion both check it before
   collapsing the card.
3. **Hosts register themselves.** `ToastHost.Show(...)` picks the visible host in the ACTIVE
   window, falling back to the most recently loaded one, so a page never needs to know which
   window is up - the manager and the hub both just call `ToastHost.Show(text, ToastKind.Ok)`.

The manager pins it bottom-right above the command bar (`Margin 0,0,20,76`); the hub pins it
top-right (`0,56,16,0`) because its footer already holds the launch buttons and status line.
Tone comes from `StatusSuccess/Warning/ErrorBrush` and `TextTertiary` for neutral info.
Every wired action still writes its full detail to the page status line - the toast is the
glanceable copy, and it is wired to the actions whose result is worth glancing at: inject /
per-row inject / undo / verify / update offsets (through `RunBusy`, which now RETURNS its
summary string so the caller can pick the tone), copy, import, merge, paste, export, clear,
add flag, write launch file, remove row, blacklist row, the editor's commit + refresh, preset
save/load/delete/Vanta import, blacklist remove/copy, shell save + save-and-launch, and the
hub's quick-inject / launch / donate failures.

`Motion.Exit` only attaches its `BlurEffect` when `blurRadius > 0` now; a toast asked for a
plain fade and a zero-radius effect would still have forced the whole card onto the software
render path during the animation. `NavProbe --toast-shot <png>` shows the real shell, calls
`ToastHost.Show`, renders at 0.4s and then pumps 3.2s and asserts `IsShowing == false` - the
auto-close is a `DispatcherTimer`, so no screenshot or build could prove it otherwise.

**Motion was dead on this machine, and the rail/table got the 10/10 pass, 2026-11-24.**

1. **Every animation was being skipped.** `Motion.Enabled` was
   `App.Settings.AnimationsEnabled && SystemParameters.ClientAreaAnimation`. Windows'
   "Animation effects" is off here (measured: `ClientAreaAnimation=False`, and it is off on
   most gaming PCs), so the whole motion system returned early while the Settings toggle still
   said on. The app's own switch is now the only authority - it is the user's explicit choice
   for Zox. `NavProbe` grew a `CheckMotion` that shows a throwaway off-screen window, runs the
   real `Enter`, and fails unless the element is mid-animation (`animated=True`, opacity 0,
   blur attached). That is the assertion that would have caught this: a skipped animation and
   a finished one produce the same screenshot. A second check, `CheckPageTransition`, shows the
   shell and switches pages; `MainWindow.Navigate` only calls `Frame.Navigate` from
   `Motion.Exit`'s `Completed`, so with animations live for the first time this proves the
   callback actually fires instead of leaving navigation stuck on the old page.
2. **Rail redesign:** wordmark moved from the centred title bar to the top-left, rows are
   32px, the active fill is `#17171A`, and the rail cascades in item by item
   (`EnterStaggered`, 22ms step) instead of fading as one block. Group captions and a rail-foot
   build id were tried and removed on the owner's instruction - the rail is a plain list again,
   with the same tagless-item guard in `MainWindow` (harmless, and it keeps `NavigationViewItemHeader`
   and any future caption out of the click wiring).
3. **The Flag Manager table now fits its card at the 940px minimum window.** Its column minimums
   alone summed to 846px inside ~648px of space, so Offset and the row-action column were
   clipped off the right edge (the owner's own screenshot showed it). Widths are now 40 / 2*
   (min 150) / * (min 104) / 60 / 96 / 78 / 104 and this grid alone uses 12px gutters (header
   and cells) instead of 16, with the in-cell editor carrying the same 12. The actions column
   has zero cell padding so its three 32px buttons fit in 104.
4. **`NavProbe --manager-live` captured AFTER its column-resize test**, which drags the Flag
   column 40px wider on purpose. Every review PNG therefore showed the table overflowing the
   card even when the shipped layout was fine. Capture now happens before the drag.
5. **Design polish:** card edges raised to 10% white (7% was invisible on some panels) with a
   hover state on `ZoxCard`; dividers at 7%; inputs share one near-black `SurfaceInput`
   (`#0C0C0E`) with an accent selection brush; scrollbars thinned to 8px; the hub got a larger
   wordmark and a longer, more legible stagger.

**Theme repair + Overview tab, 2026-11-24 (owner: "white bar in header row", "2 lines in the value box", "about and donate below version").**

1. **`ZoxTheme.xaml` had been spliced.** The `DataGridColumnHeader` template (both resize
   grippers) had been pasted OVER the `ZoxFocusRing` style, which left the ring as a
   `ControlTemplate TargetType="DataGridColumnHeader"` inside a Control style and left the
   header template truncated (`</Thumb>` and a stray `</Grid>` after `</ControlTemplate>`).
   Build and tests stayed green because BAML compiles; the header silently fell back to the
   stock WPF template, whose gripper/separator renders as a bright vertical bar in every
   table header. Both blocks are restored by hand: ring = bare `ControlTemplate` with a 1px
   accent Border, header = Grid > Border > ContentPresenter + TWO transparent 8px
   `PART_Left/RightHeaderGripper` thumbs, plus one bottom hairline. `NavProbe` prints
   `resize: 'Flag' 273 -> 313 PASS`, so the grips are really wired.
2. **In-cell value editors drew a second line.** `ZoxCellEditor` zeroed `BorderThickness`
   but still inherited a template with a Border, and the value column read as a field with
   its own underline a couple of pixels above the row rule. It now has its own Border-less
   template (just `PART_ContentHost`), so nothing can draw a second line.
3. **Hub: About/Donate moved out of the title strip** and into a centred row directly under
   the version line. Pinned next to the caption buttons they read as window chrome; as
   28px ghost buttons centred under `Version 0.1.0` they read as content.
4. **New Overview page** (`Pages/OverviewPage.xaml(.cs)`) is the landing page and the first
   rail entry: four stat cards (Roblox install/version/status, Zox version + auto-inject +
   appearance, flag + blacklist + preset counts, offset entries + source) and the last six
   `EventSink` lines, live-subscribed, with `View all -> Logs`. It is read-only and re-reads
   real stores on Refresh/Loaded. `MainWindow.Navigate` gained `"Overview"` and the default
   landing changed from FastFlags to Overview.
5. **Pure-black refinement:** `SurfaceCard` is now `#000000` (panels are canvas + hairline,
   not a grey step), secondary buttons are transparent with a hairline (fill only on hover),
   and the ComboBox field dropped from `#1E1E21` to `#0C0C0E` so it stops reading as a grey
   chip. Table headers carry exactly one rule, under the labels.

**Text rendering + font weights, 2026-11-24 (owner review: "every text is weirdly blocky
and many icons too").** Two independent causes, both silent:

1. **Every window forced `TextOptions.TextFormattingMode="Display"`.** That is GDI-style
   glyph snapping: stems and icon-font outlines are rounded to whole pixels, so 11–13px
   Inter (and the mono captions) rendered jagged and heavy at 100% scale. All three windows
   now use `TextFormattingMode="Ideal"` + `TextRenderingMode="ClearType"`; the dialogs got
   the same pair so every surface matches. ClearType, not Grayscale: at fractional DPI (the
   owner runs 200%) grayscale AA made the UI read thin and soft, which was reported as "still
   not rendering properly". Do not re-add Display mode for "crispness" — it is the blockiness.
2. **The embedded Inter Medium/SemiBold files were never exposed as weights.** All three TTFs
   carried `fsSelection` REGULAR and `nameID1` of `Inter Medium`/`Inter SemiBold`, so WPF saw
   one Regular face, silently mapped Medium→Regular and SemiBold→synthetic Bold, and every
   heading/button read clunkier than the design. The fonts now share legacy family `Inter` with
   subfamilies Regular/Medium/SemiBold and weight classes 400/500/600. `NavProbe.CheckFonts`
   now asserts Medium AND SemiBold are present, not merely that *a* face resolves — the old
   check passed while the weights were substituted.

`NavProbe` captures also apply the window's inherited FontFamily/TextOptions to the detached
`Window.Content` before rendering (`ApplyWindowTextDefaults`). Without that the screenshots
fell back to the system font and default hinting, which made a text-rendering change look
identical in before/after while the shipped app rendered differently.

**Alignment pass, 2026-11-24 (owner: "the dot next to ready is too down", "the header items
are off center", "spacing in items is not proper").** Three fixed causes:

1. **Status dots were 6px `Ellipse`s centred in the line box.** At 200% scaling the box centre
   and the glyph optical centre differ by a device pixel, so the dot sat low. Every status dot
   (hub, mini mode, Flag Manager status column) is now a `•` **Run inside the same TextBlock as
   its label**, so the font places it on the shared baseline at any DPI. Never put a status
   dot in a separate shape: the baseline is the only alignment that survives scaling.
2. **The Flag Manager toolbar was indented 12px.** The first `ZoxButtonGhost` carries its own
   `Padding="12,0"`, so "Copy flags" started 12px right of the "Flag Manager" heading and the
   table below. The `WrapPanel` now has `Margin="-12,0,0,0"`; do the same on any row whose first
   control is a ghost button.
3. **Two bits of the hub read as rendering glitches.** The 40px hairline under the version was
   removed (it looked like a stray underline), and the raw `version-…` GUID is now shown as a
   bare build id after a single `·`. Hub status text is one TextBlock of runs (`SetStatus` in
   `LauncherWindow.xaml.cs`) — writing `StatusText.Text` would delete the dot.
4. **WPF-UI's `FluentWindow` style sets `MinWidth=460 MinHeight=320`.** Any window or dialog
   smaller than that is silently inflated at `Show()` — the 372x200 mini window opened at
   460x320 with a third of its body empty, and dialogs lost their intended proportions. Set
   `MinWidth`/`MinHeight` locally on every window that wants to be smaller (mini mode does, with
   its exact size; dialogs set a width and `MinHeight="0"`). Off-screen `Measure` does not
   apply the floor, so only a SHOWN window reveals it — `NavProbe --hub-live`, `--compact-live`
   and `--dialog-live` show real windows off-screen and print the size they actually get.
5. **WPF-UI's caption buttons are 44x30 and top-align inside the titlebar.** In a 48px strip
   their centres sat at y=15 while centred row content sat at y=24 — the owner's "header items
   are off center". Both windows now give the `ui:TitleBar` `Height="30" VerticalAlignment="Center"`,
   putting captions and row content on the same centre line. The plain off-screen render cannot
   see this: caption buttons are only built once the window has an HWND. The 48 is not just
   padding - the template header is an opaque 48px band, so a compact window that leaves the bar
   at its default height loses the top of its content block behind it (the mini wordmark read as
   "clipped" while the block's measured box still fitted the row). `NavProbe --compact-live`
   now asserts every child of the block sits between the bar and the bottom edge.
6. **A `Path` with `Stretch="None"` + centre alignment is offset by its geometry bounds.** WPF
   sizes the element to the geometry's bounds and still draws the geometry from the element's
   top-left, so the 16px checkbox tick landed down-and-right, touching the border. Author the
   geometry in the box's own coordinates (`M4,8.3 L6.8,11.1 L12,5.7` for a 16px box) and let the
   path fill the grid (`HorizontalAlignment="Stretch"`) — never centre a `Stretch=None` path.
7. **Fixed-height dialogs clip silently.** Add Flag at `Height="320"` cut off the bottom of its
   Value field and let the button bar overlay it. Use `SizeToContent="Height"` + `MinHeight="0"`
   for content dialogs, and prove it with `NavProbe --dialog-live <Name>`, which fails when any
   element's bottom edge passes the dialog's own height. Narrow grid columns also need a
   `HeaderStyle` with `Padding="0"`: the 40px checkbox column's select-all box was squeezed into
   8px of a 16px control and rendered sliced (extends gotcha 49).
8. **A `ListBoxItem` template must not put `Opacity` on the Border that hosts the
   `ContentPresenter`.** The Presets row did, to tint its selected/hover background, so a
   selected preset rendered its name and all three buttons at 12% and looked disabled. Tint
   gets its own layer (`Grid` > `Border x:Name="Tint"` + `ContentPresenter`). The tint is also
   inset (`Margin="6,2,6,2"`) with an 8px bottom margin on the `ListBox`: full-bleed, it squared
   off the card's rounded corners and read as a band across the card rather than a selected row.
9. **The vertical band after the sidebar had two causes.** (a) The rail plate was `SurfaceBase`
   while the page sat on the runtime fill, and (b) the navigation template's content starts at
   x=218 (pane 208 + a 10px inset) and paints a ~40% black film there, so that strip showed the
   film instead of the page fill. `RailSurface` is now 218 wide and `UpdateContentFill` gives it
   the same brush as `ContentPanel`. Do not make it clear in image mode: the plate sits ABOVE the
   artwork, so the same brush composites identically on both sides of the pane edge.
10. **A placeholder under a transparent TextBox must hide on FOCUS, not just on text.** The
   search box and the Fast Flag composer both showed the caret blinking through the first
   letters of the hint. Both now test `Text.Length == 0 && !IsKeyboardFocusWithin` and refresh
   on GotFocus/LostFocus.
11. **Toolbar actions need a visible edge.** Eight borderless ghost buttons read as plain text;
   `ZoxButtonOutline` (ghost + hairline) is the toolbar variant. With a border, the button box
   marks the left margin, so the old `Margin="-12,0,0,0"` alignment hack is gone.
12. **Table gutters and column balance.** All DataGrids carry `Margin="8,1,0,0"` so rows do not
   start flush against the card edge. Flag Manager columns are Flag `3*` (Min 240), Value `*`
   (Min 170), Type 70, Status 120, Offset 76 - the offset needed far less room than the name.
13. **The rail seam is a 2px border because the 1px one is painted over.** `RailSurface` carries
   `BorderThickness="0,0,2,0"` in `CardBorderHover`; the pane's content starts at x=218, hiding
   the inner pixel, so a 1px right border and even a bright red one rendered invisibly. Draw the
   seam 2px wide and expect exactly one visible column (x=216 at 1180 wide).
14. **The Blacklist card sizes to its rows, and the row actions are always visible.** The page
   row is `Auto` (not `*`), so the card hugs the table instead of stretching to the footer, and
   the per-row Copy / Remove buttons are a plain horizontal `StackPanel` - `ZoxRowActions` is
   hover-only and read as missing buttons. Widening a star column needs a SHOWN window:
   `NavProbe --manager-live <page> [png]` prints `ActualWidth` per column, because the off-screen
   `--manager-shot` measured the star column at 30px and clipped the flag name to `D...`.

15. **Image mode was dimmed twice, which is why 100% looked like pure black.** The artwork image
   sat under `ZoxImageScrim` (40% black) AND the content panel / rail / pane carried a #E6
   (90%) fill: 1.0 x 0.6 x 0.1 ≈ 6% of the picture. Those three plates are now CLEAR in image
   mode (SurfaceBase only in pure mode), so `ZoxImageScrim` is the single dimmer and the manager
   shows the artwork at the same strength as the hub. The opacity slider now actually controls
   what you see; at 100% the violet artwork is unmistakable and cards stay legible on top.
16. **The stock `DataGridCell` template ignores `Padding`.** The theme set `Padding="16,0"` on
   the implicit cell style, but WPF's default template never reads it, so the gutter existed
   only in the header (whose custom template does bind Padding): header labels sat 16px right of
   their column content and the first column's flags hugged the card edge. The style now carries
   its own Border + ContentPresenter template with `Padding="{TemplateBinding Padding}"`, which
   lines every column up with its header and gives the tables a real left inset. That template
   also HONOURS `VerticalContentAlignment`/`HorizontalContentAlignment`, and a cell defaults to
   Top/Left - so the style must set Center/Left itself or rows render glued to the top edge, and
   a centred column (the Flag Manager select column) needs `HorizontalContentAlignment=Center`
   in its own CellStyle or its boxes sit 8px left of the select-all box.
17. **A preset row is not a control.** It was a `ListBox` item whose hover/selection tint painted
   a slab across the card, promising a click that did nothing. The list is an `ItemsControl` in a
   `ScrollViewer` now: no hover, no selection, no row states - the row's three buttons are the only
   affordances, and they share one style (filled / ghost / outline side by side read as three
   kinds of control). Do not give it a `ListBoxItem` template again.
18. **A custom `DataGridColumnHeader` template kills column resizing unless it keeps the grips.**
   `DataGridColumnHeader` finds `PART_LeftHeaderGripper` / `PART_RightHeaderGripper` by NAME in its
   template and wires `DragDelta` to the column; the themed template had neither, so
   `CanUserResizeColumns` was on and dragging still did nothing. Both thumbs are back (8px,
   `SizeWE`, transparent). `NavProbe --manager-live <page>` raises a real `DragDelta` and prints
   `resize: 'Flag' 273 -> 313 PASS`, because a screenshot cannot show this.
19. **An in-cell editor must be text, not a field.** The Flag Manager's value `TextBox` inherited
   the WPF-UI field template, which draws its own accent underline on focus: editing a value put a
   second line under the row's rule. `ZoxCellEditor` (based on `ZoxTextBox`, transparent, no
   border, `Height=Auto`) replaces it in both the cell and editing templates.

**Last updated:** 2026-11-24 — Image mode shows the artwork at the strength you set (one scrim
instead of three stacked dimmers); DataGrid cells honour their 16px gutter, so Flag Manager,
Fast Flags and Blacklist content lines up with its header and clears the card edge; preset rows
hover as a neutral inset row and their three buttons share one style. Mini mode grew to 372x200 and pins its title bar to 30px (the
48px template header was covering the wordmark and pushing the button past the window edge);
PresetList's selected/hover tint is inset so it no longer squares off the card's corners.
Previously: sidebar seam border, blacklist card that hugs its row with permanently visible row
actions.

**Previous:** 2026-11-23 — Flag blacklist added (Blacklist tab + per-row skip; skipped
by manual, quick and auto-inject). Precision Dark v2.0 theme applied (pure black, white primary
action, one blue), plus pure/image appearance modes with opacity and blur. `ZoxTheme.xaml` is now
the supplied token set; the violet theme is gone. Status: Phases 0–10 done. `dist/Zox.exe` was
released and launched; `MainWindowHandle` non-zero, log line `launcher: hub shown`.

**Bug sweep, 2026-11-23.** Four defects found by looking for the repo's oldest failure mode
("built, tested, never called") rather than by reading the diff:

1. **Three Settings switches did nothing.** `RobloxPriority`, `DisableRobloxCrashHandler` and
   `DisableBackgroundWindow` were read and written by `SettingsPage` and by nothing else:
   `RobloxPriorityApplier` and `RobloxHousekeeper` existed in Core (the priority one even had
   tests) and no caller ever constructed them. All three now apply in one place —
   `InjectionHost.ApplyLaunchTuning()`, called on the watcher's rising edge and again after every
   inject — so the hub, the manager, mini mode and a hand-started Roblox all get the same treatment.
2. **`RobloxHousekeeper.HideBackgroundWindows` called the KILL delegate** with a `RobloxPlayerBeta`
   pid: there was no hide action at all, so the "hide the background window" switch would have
   ended the player's game the first time it was used. `WindowScanner.Hide` (ShowWindow/SW_HIDE)
   is now its own action and killing is unreachable from that path; `RobloxHousekeeperTests` pins
   that the game pid is only ever hidden. Nothing had hit it because nothing called the class.
3. **Image mode went blank after mini mode.** `Skin.Release()` nulls the decoded artwork and no
   path re-decoded it; `MainWindow` now calls `Skin.Load` when it is reopened in image mode with
   nothing cached, which is what `Release()`'s own comment already promised.
4. **`InjectionHost.Offsets` used `??=` without the lock `Service` takes.** Two threads could build
   two managers, and a refresh landing in the loser never reached the engine. Both getters now take
   the same (reentrant) `Sync` lock.

Also: the hub's window icon was still painted brand-violet (`#6C5CE7`) from the replaced palette —
now neutral, since the icon is the one bit of chrome that never follows the theme.

**"Merged source gets stuck", 2026-11-23.** `All sources (merged)` is ten URLs, and
`OffsetSource.FetchAsync` fetched them **one at a time**, two attempts each with a 10 s timeout —
so one unreachable host held the UI on "Updating offsets…" for up to ~3.5 minutes. Sources now run
concurrently (`MaxConcurrent`, 6), each still retried, and every table keeps its list index so the
merge is byte-identical to the serial one (ties still break by URL order). Measured on this machine:
2.8 s vs 7.0 s for all ten URLs healthy, and worst case is two waves of one timeout instead of ten.
`OffsetManager.FetchAsync` also takes a single-flight gate: Update Offsets and Refresh now are two
buttons, and a second click used to start a second fetch racing the first on `Resolver`, so neither
seemed to finish. The second caller now gets "a refresh is already running", and Settings disables
its button while one runs.

**Grey-film fix + Inter, 2026-11-23 (owner review: "1/10 — why is there this grey").** The grey
was real: `ContentPanel` was transparent (#00000000) so WPF-UI's NavigationView content background
(#4C3A3A3A) showed through, and the window-scope overrides to Transparent do NOT reach that
template. The panel is now opaque `SurfaceBase` in the default appearance and ~90% black over the
artwork in image mode (`MainWindow.UpdateContentFill`, driven by `Skin.Changed`) — pure mode is
pure black, and image mode still shows the picture faintly. The sidebar got its OWN item template
(`MainWindow` NavigationView.Resources): the stock one draws a white 1px outline around the
selected row plus a blue indicator, and neither is reachable by overriding brushes. The footer now
holds every action in one right-hand group (status alone on the left) and the shell reads as one
black canvas with hairlines. The table checkbox is a monochrome 16px square (white fill + dark
tick when checked) instead of a 20px blue one; borders dropped to `#12FFFFFF` / `#2F2F35`;
dropdown selection is a tonal row, not a blue wash; the danger button is a quiet outline that goes
red on hover. **Inter is now embedded** (`Assets/Fonts/Inter-{Regular,Medium,SemiBold}.ttf`, SIL
OFL, `Resource` in the csproj) and named by the assembly-qualified pack URI in the `ZoxFontUi`
key — `NavProbe` now asserts the family resolves (a wrong URI falls back silently). The launcher
hub is one vertically centred stack at 520x440 (the `*` spacer was what punched a hole through
the middle), and the Value column aligns with its header via cell padding 0 + field padding 16.

**Monochrome pass, 2026-11-23 (owner review: "4/10, not at that level").** Blue is gone from
anything decorative — the nav indicator bar, the hub hero rule, the toggle track, the preset empty
state and the Flag Editor tick are all white/grey now. Blue survives only for focus rings and inline
links, which is the Precision Dark rule this was drifting from. Panels dropped to `#0A0A0B` with a
hairline (`SurfaceCard`), the page heading went 24 → 20px, section labels 12 → 11px, table headers
lost their fill and row selection is a neutral `#1A1A1D`. The status column is a 6px dot plus a mono
label instead of a filled chip. The hub's transparent 380x180 `HeroGlow` ellipse was deleted: it drew
nothing but still reserved 180px of height, which is where the dead space above the wordmark came
from. Mini mode was rebuilt at 372x200 (wordmark + mono label, one state line, one full-width
button) and the manager's command bar lost its `Channel` label and its duplicate `Close`, with Mini
mode moved next to the status so nothing gets clipped at the right edge. `tools/NavProbe
--manager-shot` now seeds the 8 sample flags and raises the page's `Loaded`, so a review render
actually shows a populated table.

**Conformance pass, 2026-11-23 (after the Vercel-flavoured review).** The shell is now ONE black
canvas: the rail and the command bar are `SurfaceBase` with a hairline between regions instead of
`SurfaceRail` bands. One white primary per window — the shell bar's `Save and launch` is a
secondary and `Save` is a ghost, so the page's own primary (Inject Flags / Save preset) is the only
filled button. The Flag Manager toolbar is ghost buttons rather than eight outlined ones. Status
tones are read from the theme (`StatusSuccessBrush` etc.) instead of the private GitHub palette that
used to live in `FlagRow.StatusPalette`, and the dialogs no longer ask for Inter/SF Pro Display
(they now use `Segoe UI Variable Text` like every window). The hub is 520x500 and its status line
lives inside the footer block: as a sixth grid row it overflowed the page margin (bottom 452 of
460), which is why it read as text pressed against the window edge.

Appearance model: `ZoxSettings.AppearanceMode` (`"pure"` default, or `"image"`),
`BackgroundOpacity` 0..1 and `BackgroundBlur` 0..40 px. `Skin` decodes nothing in pure mode;
in image mode both windows draw the artwork under `ZoxImageScrim` / `ZoxSplashScrim`.
`NavProbe --shot/--manager-shot` take `--no-art` for pure mode and `--image`/`--bring-into-view`
for reviewing the image-only Settings controls.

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
| 10 Screen-by-screen redesign + feature growth | ✅ redesign applied; startup fixed 2026-11-22 (gotcha 39) |

**What is still unproven:** the UI has never been walked end to end by a person — Presets
save/load/delete, Flag Editor search/add, Vanta import, Settings save. Not one of those
paths has been exercised. Every page was built to a spec and unit-tested at the Core level.
Three separate defects were invisible to build, tests and code review and only appeared when
a human looked at a screen, so assume more are waiting.

Build/test: `dotnet build Zox.slnx` / `dotnet test Zox.slnx` (497 unit tests green, 8 live skipped = 505).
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
│   │                      pages use resolves, and the launcher hub fits its OWN fixed size
│   │                      (read from the window, not a literal; wordmark, card row, source
│   │                      row and status row all inside it) and
│   │                      spends only ONE accent family within budget. Exits non-zero on
│   │                      regression. A guard proven to fire: recolour the hero rule green
│   │                      and it fails naming the element path.
│   │                      dotnet run --project tools/NavProbe
│   │                      dotnet run --project tools/NavProbe -- --shot out.png
│   │                         # renders the hub to a PNG without showing it. The only way to
│   │                         # SEE the first screen: the manifest demands elevation, so the
│   │                         # live window cannot be screenshotted.
│   │                      dotnet run --project tools/NavProbe -- --manager-live <page> [png]
│   │                         # shows the shell off-screen first, so DataGrid star columns,
│   │                         # SizeToContent/window-floor and template measure pass are real.
│   │                         # Loads the shipped artwork like the real ctor does; add
│   │                         # --image for 100%/no-blur image mode; it also
│   │                         # raises a DragDelta to prove column resizing works.
│   └── verify-fresh-launch.ps1   copies a published exe to a throwaway dir, launches it, and
│                          reads %LOCALAPPDATA%\Zox\logs to prove it starts clean. The only
│                          way to check a release without a screen.
│
├── src/Zox.Core/          UI-free engine library (all the ported logic lives here)
│   ├── Storage/
│   │   ├── AppPaths.cs        %LOCALAPPDATA%\Zox layout (settings/flags/blacklist/presets/cache/logs);
│   │   │                      SetRootForTests() redirects everything in unit tests
│   │   ├── ZoxSettings.cs     settings model, defaults ported from v3.1 (bool size, VPEX,
│   │   │                      delays, re-assert, fuzzy…) + launcher fields + appearance
│   │   │                      (AppearanceMode pure/image, BackgroundOpacity, BackgroundBlur);
│   │   │                      Normalize() clamps and repairs closed vocabularies
│   │   ├── SettingsStore.cs   JSON load/save; atomic (tmp+move); corrupt/partial file → defaults
│   │   └── BackgroundResolver.cs  which skin to show, UI-free so it is testable: a chosen
│   │                      file → absolute path, anything missing/blank/malformed → the
│   │                      packaged pack:// URI; opacity clamped 0..1 and blur 0..40 with
│   │                      NaN/Infinity guarded (Opacity and BlurEffect both reject them and
│   │                      Math.Clamp passes them through). ResolveMode is a closed vocabulary
│   │                      (unknown → "pure"). Relative paths anchor to AppPaths, not the CWD.
│   │                      Takes an optional `root` so tests need not touch AppPaths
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
│   │   ├── InjectionService.cs  the orchestrator: blacklist filter → attach → resolve →
│   │   │                      ValueBuffer guard → write, per-flag status, undo snapshot,
│   │   │                      Verify All. The guard runs BEFORE any write, always; a
│   │   │                      blacklisted name is marked Skipped before attaching.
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
│       ├── BlacklistStore.cs   skip list (blacklist.json, atomic, case-insensitive):
│       │                       Add/Remove/Contains/Names. InjectionService consults it
│       │                       through a predicate, so blacklisted names are never written
│       │                       by manual, quick or auto-inject; Skipped is a visible status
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
│   ├── App.xaml           merges WPF-UI Dark themes + ZoxBrand + ZoxTheme. NO StartupUri:
│   │                      a XAML fault there cannot be reported or exited (gotcha 39)
│   ├── App.xaml.cs        startup is one guarded StartupCore(): crash handlers → dirs →
│   │                      file logger → settings → Skin.Load → SnapTap → InjectionHost
│   │                      → cleaner → base.OnStartup → create+show LauncherWindow. Any
│   │                      exception logs, shows a MessageBox with the log path, and
│   │                      Shutdown(1) — never a process with no window. Static App.Log
│   │                      (EventSink) + App.Settings; daily log in logs/
│   ├── Assets/
│   │   ├── Branding/ZoxBrand.xaml  GENERATED StreamGeometry resources (ZoxFaviconGeometry,
│   │                      ZoxWordmarkGeometry) — runtime-recolorable Path fills, no raster copies
│   │                      ZoxTheme.xaml sits alongside (see Pages entry below)
│   ├── Pages/                  every page is a UserControl reached by tag through
│   │                          MainWindow.Navigate(); tags live in MainWindow.xaml
││       ├── FastFlagsPage.xaml(.cs) Flag Manager: the flag table + inject/verify/undo flow;
│       │                          per-row Copy / Blacklist / Remove actions
│       ├── BlacklistPage.xaml(.cs) Blacklist tab: every skipped flag, with per-row Copy and
│       │                          Remove (removal resets the flag to Pending); empty state
│   │   ├── FlagEditorPage.xaml(.cs) Fast Flags: official-tracker search + add (capped 500 rows;
│   │   │                          23k binds too slowly). Merges, never replaces
│   │   ├── PresetsPage.xaml(.cs)  save/load (Replace vs Merge)/delete presets + Vanta import
│   │   ├── SettingsPage.xaml(.cs) engine toggles, delays, re-assert, source, skin strength,
│   │   │                          cleaner, FPS uncap; binds to live App.Settings
│   │   ├── TweaksPage.xaml(.cs)   hard-coded, reversible Windows tweaks (Zox.Core.Tweaks)
│   │   ├── DevicePage.xaml(.cs)   privacy-safe device report (no usernames/paths/serials)
│   │   ├── LogsPage.xaml(.cs)     live EventSink history + today's log file, filtered
│   │   ├── AboutPage.xaml(.cs)    version, runtime, data folder, credits
│   │   ├── PlaceholderPage.xaml(.cs) fallback for an unknown tag; still routed
│   │   └── FlagRow.cs             row view model for the flag tables
│   ├── Assets/
│   │   └── Backgrounds/default.png   the skin background, EMBEDDED as a WPF Resource
│   │                      (not Content) so it survives a single-file publish. Loaded via
│   │                      pack://application:,,,/Assets/Backgrounds/default.png
│   ├── Skin.cs                  app-layer appearance: Mode/Opacity/Blur from settings,
│   │                      Bind(Image, scale) per window (applies the BlurEffect to the
│   │                      artwork only, detaches it at zero radius), Changed event so a new
│   │                      choice restyles every open window. Pure mode decodes nothing and
│   │                      collapses the image; SetCustom(path) persists a user-picked image
│   │                      (the browse/pick UI lives on the Settings page). Every failure
│   │                      path degrades to "no picture", never to a window that won't open
│   ├── ToastHost.xaml(.cs)      the toast: one card, one message at a time, X to dismiss,
│   │                      3s DispatcherTimer auto-close guarded by a generation counter.
│   │                      Static Show(text, ToastKind) targets the visible host in the
│   │                      active window; a new message replaces the old one and restarts
│   │                      the clock. Lives bottom-right in the manager, top-right on the hub
│   ├── Motion.cs                the one entrance animation, shared by every window
│   │                      and page: BlurEffect radius 14 -> 0 while the element
│   │                      fades up and rises, CubicEase EaseOut, 560 ms. The effect
│   │                      is DETACHED on completion — leaving a zero-radius
│   │                      BlurEffect attached keeps the subtree on the software
│   │                      render path forever. EnterStaggered() for cascades
│   ├── InjectionHost.cs        process-wide RobloxWatcher + the ONE InjectionService,
│   │                      shared by auto-inject / manual / quick-inject behind a
│   │                      semaphore gate; started in App.OnStartup, stopped in OnExit
│   ├── SnapTapService.cs       low-level keyboard hook on its own message-pumping
│   │                      thread; hook re-installed per launch (hooks die with the
│   │                      process); Apply() is idempotent
│   ├── WorkingSet.cs           GC compact + SetProcessWorkingSetSize after mini mode
│   └── DwmCorner.cs            rounds all four corners via DWM; cosmetic only, never
│                      gates startup (Windows 10 returns an ignored error)
│   ├── Assets/Branding/ZoxTheme.xaml  the design system, merged AFTER WPF-UI so it wins.
│   │                          Precision Dark v2.0: pure black canvas (#000000), Surface1..4
│   │                          (#101012/#161618/#1E1E21/#28282C), hairlines, one blue accent
│   │                          (#6AA6FF / #2563EB), white primary action (#F4F4F5 with a
│   │                          near-black label), Geist fallback type ladder, radii 6/8/12/16,
│   │                          buttons (primary/secondary/ghost/danger/icon), inputs, ComboBox,
│   │                          RadioButton, cards, checkbox, progress, tooltip, scrollbar.
│   │                          No resting shadows or gradient UI fills. Every key is resolved
│   │                          at XAML LOAD — see gotcha 39 before adding one
│   └── Windows/
│       ├── LauncherWindow.xaml(.cs)  the hub: FIXED 640x560 (ResizeMode=NoResize),
│       │                      mica backdrop, explicit drag strip + titlebar (minimise/
│       │                      close only). Optional artwork (pure mode hides it; image
│       │                      mode shows it at the configured opacity/blur under a scrim).
│       │                      Hero block (neutral wordmark, version,
│       │                      animated accent rule), white "Launch Roblox" primary,│   │                      ghost links (Flag Manager / Settings / Quick inject),
│       │                      source ComboBox + Rescan + Browse, status line with the
│       │                      build GUID in quiet ink. Motion.Enter/EnterStaggered on
│       │                      load. Hands off to the single MainWindow.Instance
│       │                      (ShowPage) and closes itself; every path that leaves the
│       │                      hub shows the next window BEFORE Close so the app is
│       │                      never window-less (ShutdownMode is OnLastWindowClose).
│       └── MainWindow.xaml(.cs)     Phase 6 shell: NavigationView sidebar + TitleBar +
│                              bottom action bar. NavigationView 3.0.5 has NO Content
│                              property — content goes in ContentOverlay (gotcha 17).
│                              Nav is driven by per-item Click handlers in OnLoaded,
│                              NOT SelectionChanged (gotcha 20). ShowPage(string) +
│                              static Instance let the hub raise it on a page.
│                              Sidebar exposes nine pages: Flag Manager, Fast Flags,
│                              Blacklist, Presets, Tweaks, Device, Logs, Settings, About. Home was
│                              removed and Offset Table stays in Settings > Offsets. Keep
│                              the rail and the ShowPage map in sync. In image mode a
│                              blurred SkinImage + ZoxImageScrim sit behind the shell;
│                              ZoxContentFill is transparent so the gutters show it, while
│                              the rail, cards and bottom bar stay opaque.
│       ├── CompactWindow.xaml(.cs) 372x200 mini mode from the bottom bar, Launch or
│       │                          Quick inject; no skin, no nav, working-set trims
│       └── AddFlagDialog, ConfirmDialog, ExportFlagsDialog, PasteFlagsDialog,
│                              ValueInputDialog — themed FluentWindow dialogs; each
│                              declares ZoxDialogRadius locally and uses ZoxButton* /
│                              ZoxRadioButton from ZoxTheme.xaml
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
    ├── Logging/           EventSinkTests (delivery, bounded history, Clear/republish,
    │                      subscriber-exception isolation, 8-thread publish integrity, unsubscribe)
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
    startup.    `NavProbe --manager-shot x.png [page]` renders the shell off-screen
    for pixel checks (it has no HWND, so DataGrid star columns and any
    template that measures on a real size can be wrong - use
    `NavProbe --manager-live <page> [png]`, which `Show()`s the window
    off-screen and prints per-column `ActualWidth`) — a live capture is impossible from a non-elevated session
    (gotcha 34 cuts both ways: the app CAN run, the shell CANNOT be screenshotted
    by an unelevated tool).

39. **A missing `StaticResource` in the STARTUP window is a process with NO WINDOW**, not
    a crash you can see. The redesign's `ZoxButtonBase` template derived its hover fill
    through `HoverBackgroundConverter`, which was never defined anywhere. Every window
    that used `ZoxButtonPrimary`/`ZoxButtonGhost` died at load with
    `XamlParseException ... Cannot find resource named 'HoverBackgroundConverter'`
    (earlier builds hit the same class of bug on `ZoxSplashScrim`). Because
    `App.xaml` used `StartupUri`, the throw happened inside `Application.DoStartup`;
    `DispatcherUnhandledException` swallowed it (that handler exists so a RUNNING app
    survives a bad page), no window was ever shown, and WPF's default `OnLastWindowClose`
    never fires with zero windows. Result: `Zox.exe` sat in Task Manager forever with no
    UI. Fixes, all three needed: (a) the button hover is now a white-wash `Border`
    overlay (`HoverOverlay`) that needs no converter and does not wash a filled primary
    button grey; (b) the also-missing `ZoxRadioButton` style (ExportFlagsDialog) is now
    defined; (c) `StartupUri` is gone — `App.OnStartup` creates/shows the hub inside a
    try/catch that logs, shows a MessageBox naming the log, and calls `Shutdown(1)`.
    **After any XAML edit, diff used `StaticResource` keys against `x:Key` definitions**
    and check the startup path for missing keys before shipping. A launch is proven only
    by `Get-Process Zox | Select MainWindowHandle` being non-zero AND
    `launcher: hub shown` in the log; a running PID alone proves nothing.

40. **An ItemsControl with inline items AND an ItemsSource assignment throws during
    `Loaded`.** `MainWindow`'s `ChannelCombo` declared one
    `<ComboBoxItem Content="Roblox" />` in XAML while `LoadChannels()` assigned
    `ItemsSource`; opening the manager threw `InvalidOperationException: Items collection
    must be empty before using ItemsSource`. Gotcha 24's handler kept the process alive,
    so it read as an error dialog rather than a crash — and the navigation still completed
    behind it. Remove the inline item: the list is data, not markup. DataGrid *columns*
    are not items, so a DataGrid with columns plus an ItemsSource is fine. Rule: every
    `ItemsSource =` target must have no XAML children.

41. **A `Color` fed from a `Brush` resource throws only when the style is first applied.**
    `Color="{StaticResource TextSecondary}"` (TextSecondary is a `SolidColorBrush`) built
    with 0 warnings, passed NavProbe's key audit and all tests, and shipped; it then threw
    `XamlParseException: '#D1FFFFFF' is not a valid value for property 'Color'` the moment
    the first `ToggleSwitch` laid out, breaking Settings and Tweaks. Resource keys resolve
    lazily, so a type mismatch is invisible until that control appears. Match the property
    type (use a `Color` key or a literal `#AARRGGBB`). `NavProbe --shot out.png` and
    `--manager-shot out.png Tweaks|Settings|FastFlags` render the real pages off-screen and
    catch this class of bug; those flags were documented but never dispatched until now.

42. **`ZoxCard` is a zero-padding surface now.** It is a tonal fill plus one hairline;
    each card's rows own their 20px inset. Do not put a bare table or text directly in a
    card without a padded child, and do not re-add a global card padding — it double-insets
    Settings/Tweaks (whose rows already have 20px) and breaks the flush DataGrid cards.
    `MainWindow` binds `Skin` again (2026-11-23) now that the appearance is an explicit
    pure/image choice; the rail, cards and bottom bar stay opaque so text never sits on
    the artwork.

43. **An opaque TextBox background hides its separate hint TextBlock.** FastFlags, the
    flag composer, the search field and preset naming draw the hint as a sibling *behind*
    the TextBox; when `ZoxTextBox` became a solid fill the hints vanished, and making the
    fill transparent again is what restores them. The value field starts with Text="true",
    so its hint must also start Collapsed. Use `Background="Transparent"` only on fields
    that have a hint; settings inputs keep the solid fill.

44. **Pure black is the default, and an opaque content fill silently defeats image mode.**
    `Skin.Load` collapses the artwork in pure mode and decodes nothing, so no window can
    end up with a blank layer. In image mode the manager's content field must stay
    translucent (`ZoxContentFill` is `#00000000`) with `SkinImage` + `ZoxImageScrim` behind
    the shell; set an opaque `SurfaceBase` on `ContentPanel` and the image is there but
    invisible — which reads as "image mode does nothing". Blur is applied to the Image's
    own `Effect` and detached at radius 0 (an attached zero-radius blur keeps the subtree
    on the software render path). `BackgroundBlur` must guard NaN/Infinity like opacity.

45. **Do not put `Padding` on the `ZoxTextBox` template's Border.** `TextBox` already
    applies its own `Padding` inside `PART_ContentHost`, so binding the same `Padding`
    onto the surrounding Border applied the inset twice: with `Height=36` the single
    line was clipped to a sliver and every field looked empty (the value box, both
    search boxes, every settings input). The Border in the template must stay
    padding-free; leave sizing to the TextBox's own `Padding`.

46. **Size icons by their native glyph, not by shrinking a 20px one.** A `SymbolIcon`
    with `FontSize="14"` renders a 20px design blurry and lopsided next to 13px text.
    Wpf.Ui 3.0.5 ships 16px variants of the icons used in buttons and links (`Info16`,
    `Heart16`, `Add16`, `DocumentCopy16`, `Dismiss16`, `Shield16`,
    `ArrowMinimize16`, `Settings16`, `Rocket16`): use the 16 glyph with `FontSize="16"`.

47. **Do not hand-draw a `ComboBox` ControlTemplate.** Round 2 replaced the WPF-UI
    template with a Zox-owned one (flat field, drawn chevron, card popup). It built,
    and an off-screen render showed the popup's children laid out, but in the running
    app the dropdown never opened on click — the coerced `IsDropDownOpen`, mouse
    capture and focus rules live in `ComboBox` and only the library template wires all
    of them. Theme the keys the library template already reads instead:
    `ComboBoxBackground(…PointerOver/Focused/Disabled)`, `ComboBoxForeground(Disabled)`,
    `ComboBoxDropDownBackground`, `ComboBoxDropDownBorderBrush`,
    `ComboBoxDropDownGlyphForeground`, `ComboBoxItemForeground(Selected)`,
    `ComboBoxItemBackgroundSelected`, `ComboBoxItemPillFillBrush` (all verified in
    Wpf.Ui 3.0.5). A render cannot prove a popup opens; only a click can.

48. **Efficiency mode is process-wide Win32 state, like the priority class.**
    `SetProcessInformation(..., ProcessPowerThrottling, ...)` with
    `PROCESS_POWER_THROTTLING_EXECUTION_SPEED` is what Task Manager calls "Efficiency
    mode"; mini mode sets it on load and clears it (`StateMask = 0`) on close. It needs
    Windows 10 1709+, and older systems refuse it — log the refusal, never throw, or a
    supported machine loses the mini window for a performance hint.

49. **A grid's cell gutter must match its header gutter, and narrow columns must
    opt out.** `DataGridCell`/`DataGridColumnHeader` both pad 16px horizontally, so
    header labels and cell content start on one line; any inline `TextBox` inside a
    cell must then have `Padding="0,…"` or its text lands ~10px right of the header.
    That gutter does not fit a fixed 44px checkbox column, so that column carries its
    own `CellStyle` with `Padding="0"` instead of loosening the global one.

## Commands cheat-sheet

```powershell
dotnet build zox/Zox.slnx            # build
dotnet test zox/Zox.slnx             # 531 tests total (523 run, 8 live skipped)
pwsh -c '$env:ZOX_LIVE_ROBLOX=1; dotnet test zox/Zox.slnx --filter "FullyQualifiedName~Live"'  # needs Roblox running
pwsh zox/scripts/dev.ps1             # build + test + launch + follow the log (start here)
pwsh zox/scripts/release.ps1         # → zox/dist/Zox.exe (7.2 MB, needs .NET 8 Desktop Runtime)
pwsh zox/scripts/release.ps1 -SelfContained   # → zox/dist/Zox-standalone.exe (72 MB, no .NET needed)
pwsh -NoProfile -File zox/tools/verify-fresh-launch.ps1   # published exe starts clean from a fresh dir
python zox/branding/convert.py       # regenerate icon + geometry from master SVGs
dotnet run --project zox/tools/NavProbe  # load the real windows off-screen and assert the chrome
dotnet run --project zox/tools/NavProbe -- --shot zox/reference/shots/hub.png  # the first screen as a PNG
dotnet run --project zox/tools/NavProbe -- --manager-shot out.png Settings       # a real manager page
dotnet run --project zox/tools/NavProbe -- --compact-shot out.png               # the mini window
dotnet run --project zox/tools/NavProbe -- --toast-shot out.png                  # a toast at 0.4s + asserts its 3s auto-close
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
