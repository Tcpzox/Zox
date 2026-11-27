# DESIGN.md — target UI, transcribed from the reference screenshots

Authoritative description of the layout Zox is modelling. Read before
touching anything under `src/Zox.App/`.

Source: two Voidstrap 1.1.2.6 screenshots (`voidstrap-home.png`,
`voidstrap-main.png`).

---

## Per-screen redesign tracker

The app works; it is now being made to look and feel like the thing, **one screen at a
time**, with features added during each pass rather than only restyling. Work is ordered and
scoped in `PHASES.md` → *Phase 10*. Log each pass here.

**How to work a screen:** pick one row, redesign it, add the features in its column, then
update this row and `RELEASE_NOTES.md`. Do not start the next screen until the current one
has been seen on a real monitor — three separate defects (nav doing nothing, the skin never
loading, the titlebar never rendering) were invisible to the build, the tests and the code,
and only showed up when a person looked.

| # | Screen | Pass | Redesign | Features landed | Verified by eye |
|---|---|---|---|---|---|
| 0 | Launcher hub (baseline) | ☑ | ☑ | ☐ | ☑ |
| 10.1 | Deployment (**new**) | ☐ | ☐ | ☐ | ☐ |
| 10.2 | Launcher hub | ☐ | ☐ | ☐ | ☐ |
| 10.3 | Manager shell — content panel rebuilt (in progress) | ☑* | ☑ | ☐ | ☑* |
| 10.4 | Home | ☐ | ☐ | ☐ | ☐ |
| 10.5 | FastFlags | ☐ | ☐ | ☐ | ☐ |
| 10.6 | Flag Editor | ☐ | ☐ | ☐ | ☐ |
| 10.7 | Presets | ☐ | ☐ | ☐ | ☐ |
| 10.8 | Settings | ☐ | ☐ | ☐ | ☐ |
| 10.9 | About | ☐ | ☐ | ☐ | ☐ |

### Findings log

Defects and surprises found while working a screen, recorded instead of quietly
fixed. Sourced from the running app, not from reading the code.

#### 2026-10-03 — Owner pass: auto-inject, and an editor that could not edit

**The "Inject automatically" setting had nothing behind it.** `RobloxWatcher`
exists in `Zox.Core/Injection`, fully written, with 11 unit tests around it —
and the application never constructed one. The only references in the whole
solution were in the test file. So the setting saved, displayed, did nothing,
and could never do anything: nothing was watching for Roblox starting. Two
reasons it survived so long: every test around it passed, because the tests
drive `Poll()` directly, and the log had no line to miss — there was no code
path that could have written one.

**And the page that *did* inject was throwing its engine away.** `FastFlagsPage`
built its own `InjectionService` and disposed it in `Unloaded`. Navigating to
Settings and back left a disposed `WriteEngine` and `ProcessMemory` underneath
the page, so **injection did nothing on every visit after the first** — and
`OnLoaded` cheerfully called `Attach()` on the corpse. Both classes now live
behind `InjectionHost`: one watcher and one engine per process, serialised
through a gate because `InjectionService` is explicitly not thread-safe and
auto-inject can fire while someone is clicking Inject.

**Settings that save but do not apply.** The write engine's delay/verify flags
are copied in rather than polled, and auto-inject has to reach the watcher, so
changing either one did nothing until restart. `App.SettingsChanged` now fires
on every successful save and the host re-pushes.

**The status chip was a snapshot.** It asked the OS once per navigation and
never again, so it read "Roblox not running" while Roblox was running. It is
driven by the watcher now, marshalled to the UI thread.

**Rounding the sidebar fill.** `NavigationViewItem`'s fill is a `Border` named
`MainBorder` whose radius comes from a `StaticResource`, which resolves inside
WPF-UI's own theme dictionary ahead of anything the app declares — measured:
overriding `ControlCornerRadius` app-wide changed nothing at all (band stayed
exactly 12..207 on every row). Setting the border's radius directly, addressed
by the name its template gives it, does work: edges now walk 16→13→12 down
the left and 203→206→207 down the right.

#### 2026-10-03 — Owner pass: scrollbars, spin buttons, settings that did not save

Five reports in one pass, from using the app rather than reading it.

**1. "Settings aren't saving" — three buttons all called Save.** The log
showed `settings: saved` at 15:17, and loading that file back proves it wrote
correctly. But the owner's edits at 15:23 never reached disk, because nothing
was pending: settings were written **only** on an explicit Save, and this app
has three of them (the Settings page header, the shell's bottom bar, Presets).
Whoever changed a toggle had a one-in-three chance of hitting the right one.
Now every control writes through on its own — debounced 500 ms, on focus loss
for number boxes so a half-typed number never reaches the engine — and
**every** Save button writes both `settings.json` and `flags.json`. There is no
longer a wrong button to press.

**2. `ScrollViewer.Padding` is honoured, but the scrollbar is an OVERLAY.**
The complaint was content touching the scrollbar. Measured: padding moves the
content edge exactly 1:1 (1110 → 1130 for 20px), and the thumb sits at
x=1122–1125 *regardless*. So the visible gap is `padding − 8`, not
`padding`. Settings/Presets went 8 → 26 (17px clear), FastFlags' DataGrid
uses `Padding="0,0,18,0"`, which DataGrid honours for its column area. About
and Home already clear it via their 26/34px margins.

**3. NumberBox spin buttons.** `SpinButtonPlacementMode="Hidden"` on all
seven. The ˆ˅ arrows ate half the box, and they are a lie anyway: they
imply stepping is the primary interaction when typing is.

**4. `tools/NavProbe` could not see page content.** `Frame.Navigate` to a pack
URI naming a non-entry assembly defers the content load to the dispatcher, so
every page shot came back with an empty content area — which is why "the
page looks blank" went uninvestigated for so long. Added a
`Dispatcher.PushFrame` pump at idle priority. Page shots now render.

**5. The caption buttons "disappeared" — they never paint off-screen.**
Worth recording because it cost an hour: `PART_Minimize/Maximize/Close` are
present, `Visible`, opacity 1 and correctly positioned (x=1048/1092/1136) in
*every* build, but their `Content` is null because the glyph comes from a
template trigger that needs an activated window. An off-screen
`RenderTargetBitmap` will never show them. The structural check is the only
honest test here — do not trust the screenshot, and do not go hunting.

#### 2026-10-03 — Screen 10.3, manager shell, the seamless content panel

The owner's ask, with a mock: the content area should be **all** seamless — one
floating rounded panel — instead of what it shipped as, which had "only 2 nice
corners".

**Where the two nice corners came from.** Not our XAML. WPF-UI 3.0.5's
`LeftNavigationViewTemplate` paints the content area itself as a `Border` with
`CornerRadius="8,0,0,0"` (top-left ONLY), a 1px top+left stroke, and both fills
resolved as `DynamicResource` (`NavigationViewContentBackground`,
`NavigationViewContentGridBorderBrush`). Measured in the dark theme dictionary:
`#4C3A3A3A` (a 30% film) and `#19000000`. So the app's entire content surface —
every page — sits inside a shape the app never drew and cannot restyle without
going through that template.

**The fix is three moves, and each one is a rule for next time:**

1. **Kill the template's paint at window scope.** Both keys are DynamicResource
   lookups resolved inside the window, so `MainWindow.Resources` overriding them
   to `Transparent` silences the template border without replacing the template.
   (Checked in the DLL first: only the NavigationView templates reference these
   keys — no popup or dialog depends on them.)
2. **Draw the real panel.** `ContentPanel` — a `Border` with `ZoxContentFill`
   (the exact `#4C3A3A3A` the content area always had, promoted to a token), a
   15% white hairline (`ZoxSurfaceEdge`, the same material the hub cards use),
   radius 18 (`ZoxRadiusLarge`), and margins on all four sides (10/8/14/14):
   nothing flush, no edge to fight. The film tone is deliberately unchanged —
   this pass changed the SHAPE of the content surface, not its colour.
3. **Round-clip the page content.** WPF's `ClipToBounds` is rectangular and has
   no idea the panel has 18px radii, so page scrollbars and row-hover fills
   would have painted straight past the corners. A `SizeChanged` handler keeps a
   `RectangleGeometry` clip on the `Frame`, inset 1px for the hairline.

**Both windows are now rounded by DWM too.** `LauncherWindow` had a call to a
`DwmCorner.SetRound` helper that did not exist anywhere — an unfinished edit that
had left the whole solution RED (CS0103) before this pass started. The helper is
now written (`DwmWA_WINDOW_CORNER_PREFERENCE` = ROUND, errors ignored — cosmetic
on Windows 10, where it simply does nothing) and the manager calls it as well;
the system only rounds a chromeless window's top pair by itself, which is the
window-level twin of the same "two nice corners" defect.

**How it was verified — pixels, not hope.** `NavProbe` grew a
`--manager-shot <png> [page]` mode (the off-screen capture pattern already used
for the hub, navigating through the real `GoToPage` by reflection). Measured on
the rendered frames:

- top edge y=57 across the panel, rising to 73 at the left end and 72 at the
  right end — **both** top corners arc over ~16px (r≈18);
- bottom edge y=683 mid-panel, rising to 667 / 668 at the ends — **both** bottom
  corners arc too;
- 14px gap to the right window edge, 10px past the sidebar, ~8px under the
  titlebar, ~14px above the action bar — floating on all four sides;
- panel interior luma 23–24 (the same film the screen always had), the gutters
  around it darker, and an A/B run with `--no-art` proves the artwork is behind
  all of it (1814/1890 gutter pixels differ with vs. without the skin).

308 tests green. Still open from the 10.3 row: global search, command palette,
collapse-state memory, the real section header — the redesign column is not the
feature column.

#### 2026-10-02 — Screen 0, launcher hub, baseline pass

Captured the running window with `tools/capture-window.ps1` and measured the PNG
with `tools/inspect-shot.py` (both new — see "Screenshot review tooling" below).

**The UI has already been walked end to end by a person.** `CODEBASE.md`, `PLAN.md`
and `RELEASE_NOTES.md` all state that no one has ever clicked through the app, and
call it the largest remaining risk. The log for today contradicts that: every page
was navigated to, the Vanta import was run twice (306 flags, 1 preset), and
FastFlags was opened five times.

```
16:37:12 nav -> Presets        16:38:05 nav -> About
16:37:20 vanta: import - Imported 306 flags and 1 preset(s).
16:37:46 nav -> FastFlags      16:38:50 nav -> FastFlags
16:38:56 nav -> FastFlags      16:38:54 nav -> FlagEditor
```

Those three documents are wrong on the point they make most loudly. **Fix them before
the next session reads them and plans around a risk that no longer exists.** What is
still true is narrower: the visual side (accent, skin, animations) had not been seen
on a monitor until this pass.

**The accent is fine, and looks broken if you only count pixels.** The violet family
is 0.49% of the window, which reads as "missing" on a first pass. It is not: the
strongest violet present is exactly `#9C8CFF`, the specified icon colour, and it is
present in the About/Donate links, the icon chip fills and the 1px card borders. A
"percentage of pixels that look like the accent" is not a useful health check for a
theme built on hairlines and small icons — check for the exact spec value instead.

**`DESIGN.md` contradicts itself on card height.** The card table says "Inside each
62px-tall card"; numbered item 5 of the same section says "~92px tall, 14px gutter".
The build implements 62px. Per the rules above, the spec gets corrected to say which
line is authoritative rather than the pixels being bent to match.

**Gutter and card padding are off spec.** Measured 33px gutter where 14px is
specified, and ~40px of content inset where 24px is specified. Cards are 167px wide
at x=36, x=236, x=436, with 36px margins. Cheap to correct once the height question
above is settled, since all three numbers are in the same block of XAML.

**What is genuinely correct on this screen**, measured not assumed: window is exactly
640×400; card fill gradient runs `#23232B` → `#1A1A20` at exactly the specified
values; the violet 1px border is a single row at y=252 spanning all three cards;
cards are equal width; margins are symmetric at 36px; the label is vertically centred
to within 1px; and the skin background loads (6206 distinct colours, so it is a real
image and not a flat fill — gotcha 25 stayed fixed).

**One card measures brighter than the other two**, consistent with the pointer being
parked over it and the hover wash firing. That is the hover state working, but it
means a capture is not the resting state unless the pointer is moved away first. Any
future capture intended to compare against the design should park the cursor.

#### Screenshot review tooling

- `tools/capture-window.ps1` — captures a live Zox window to
  `reference/shots/`. Tries `PrintWindow` first (captures an occluded window) and
  falls back to `CopyFromScreen`, because `PrintWindow` returns **false** on this
  app's hardware-accelerated WPF surface and hands back a flat 1.1 KB bitmap of a
  640×400 window that reviews as "the screen is empty". It now treats a sub-8KB file
  as a failed capture and retries, because a blank capture is worse than no capture.
- `tools/inspect-shot.py` — pure-stdlib PNG decoder and measurement pass (no PIL and
  no numpy on this machine). Reports palette spread, exact accent hits, luminance
  range, and per-band edge energy, which is what tells you whether a control rendered
  at all. It has already earned its place: it is what proved the accent was fine.

#### 2026-10-02 — Screen 0, four rejected passes, and the reason

The owner asked for "minimal, elegant, Apple, premium" and then rejected the result
as "not premium at all" and "AI slop". Four passes went in. What follows is the
part worth keeping, because the failure was a method failure, not a taste failure.

| pass | what shipped | verdict |
|---|---|---|
| 0 | three cards, 1px violet outline, tinted icon chip, trailing chevron | "the 3 buttons and source — I don't really like the design" |
| 1 | one full-width hero + two quiet tiles; materials instead of outlines | "3 cards you made looks ugly too… icons ugly and too small" |
| 2 | three equal cards, bare outline glyph above the label, 88 to 104px | "still bad… still ugly and buggy" |
| 3 | the same three cards + saturated violet tile + drop shadow on card AND tile | "the arrow now more ugly. the icons are more ugly. why are you creating ai slop" |

**Every pass added a layer while leaving the three-box structure untouched.** Outlines,
then hierarchy, then tiles, then a shadow stacked on a gradient. Decoration on an
unchanged structure is not design, and a glow on a glow on a gradient is exactly what
reads as generated. Pass 4 stops adding: one rounded container holding all three
actions, split by hairline dividers, nothing else. No shadows, no tiles, no
gradients, no chevron, no trailing arrow.

**A black drop shadow on a near-black background does not read as depth, it reads as
a smudge.** Pass 3 added `ZoxCardShadow` (blur 18, depth 4, 45% black) *and* a violet
glow on the tile inside it. Two effects over a dark skin produced a muddy halo, not
elevation. Depth on a dark UI comes from an edge and a fill step, not from a shadow.

**Hierarchy does not need a second shape.** Pass 1 made Launch physically larger to
say "this is the primary action". Colour says it: violet glyph for the primary, soft
near-white for the rest, all the same size. One less shape on screen.

**Four real bugs came out of this, all invisible to build, tests and code review:**

1. **A menu clipped the wordmark.** The picker was an in-flow panel; opening it grew
   the bottom row, starved the centre row, and sheared the top off "ZOX". Fixed by
   making it a `Popup`, which does not participate in layout. `NavProbe` now asserts
   the wordmark does not move when the picker opens, and names the in-flow failure
   mode explicitly so a revert says why.
2. **`Placement="Top"` left-aligns, it does not centre.** A 480px picker anchored to
   the small "Change" button ran ~195px past the right edge of a 640px window and
   sat on top of the Settings card. Anchoring to the full-width footer row and giving
   the popup a transparent grid of that exact width keeps it inside, with the visible
   panel centred in it.
3. **A 5% white film is not a menu.** The picker reused the card surface token and
   the Settings label showed straight through the open menu. Anything that floats
   over other controls needs its own near-opaque fill (`ZoxMenuFill`). Large panels
   want a film; floating surfaces want a fill. Different jobs, different tokens.
4. **An icon's em box and a text line box do not share a vertical centre.** The
   "Change" chevron floated above its label as a `SymbolIcon` at two sizes, and a
   hand-drawn stroked `Path` then read as a scratch on the glass. Both attempts were
   working around a problem that did not need solving: "Change" plus the menu
   appearing is already the feedback a disclosure triangle was providing. It is gone.

**Process note, recorded because it cost real time.** Three of the four passes were
re-deriving the whole component from measurements and screenshots instead of asking
one question: what specifically about the cards is wrong? Each round produced a
plausible, defensible, fully-measured design that the owner rejected on sight. The
screenshot loop is good at finding bugs (all four above came from it) and bad at
settling taste. For taste, one clear question beats four measured guesses.

#### 2026-10-02 — Screen 0, launcher hub, monochrome rebuild

5. **WPF has no desaturation.** Not "it is awkward", not "it needs a package": the
   type does not exist. `ColorMatrixEffect` is a WinRT type, so naming it in XAML is
   a build error (`MC3074`); `ColorMatrix` is absent from `PresentationCore`; and
   `BitmapSource.Apply` is Silverlight-only. All three were checked against the .NET
   WindowsDesktop reference assembly, not against memory — the first attempt at this
   was written from a half-remembered WinUI recipe and it did not compile. `Image.Effect`
   takes a GPU `ShaderEffect`, which cannot be authored without shipping a compiled
   `.ps`. The skin is therefore desaturated **once, in code, to the decoded pixels**
   (`Skin.Desaturate`): a luma-preserving blend toward Rec.709 grey, keeping 12% of
   the original chroma, over a straight Bgra32 buffer. Two million pixels, single-digit
   milliseconds, once per skin load — and it logs what it did, because a pass that
   quietly no-ops is indistinguishable from the bug that hid the artwork last time.
6. **"Monochrome" is a one-word instruction that no compiler enforces.** Nothing stops
   someone adding one accent-coloured status pill six weeks from now, and nothing
   catches it but a person looking at a screen. `NavProbe` now walks the built visual
   tree of the hub and measures the chroma (max channel minus min channel) of every
   brush that will actually be drawn. Threshold is 15/255, not 0, because the
   reference's own greys are not neutral: `#C8C8CE`, `#5A5A62`, pill fill `#F4F4F6` are
   all a few points blue, and that is what makes them read as ink rather than as dead
   flat `#808080`. A real accent sits an order of magnitude above the line. The check
   was verified to fail by recolouring the wordmark violet, then reverted — a guard
   that has never been seen to fire is not a guard.

#### Screenshot review tooling

- `tools/capture-window.ps1` — captures a live Zox window to `reference/shots/`.
  `PrintWindow` returns **false** on this app's hardware-accelerated WPF surface and
  hands back a flat 1.1 KB bitmap of a 640x400 window that reviews as "the screen is
  empty", so it falls back to `CopyFromScreen` and treats a sub-8KB file as failure.
  Two further guards exist because this machine refused the foreground lock:
  `SetForegroundWindow` can be silently denied, and `CopyFromScreen` then copies
  whatever is on top — it once captured a *different window* which measured as a
  perfectly plausible 288 KB PNG. The tool now verifies `GetForegroundWindow`, refuses
  to write rather than lie, and checks mean luma against the 8–90 a Zox window
  produces.
- `tools/inspect-shot.py` — pure-stdlib PNG decoder and measurement pass (no PIL and
  no numpy on this machine). Palette spread, exact accent hits, luminance range,
  per-band edge energy. It proved the accent was fine when the violet looked missing,
  and it is how the 186x88 proportion was identified as the reason the cards read as
  empty. Neither tool settles taste; both settle fact.

#### 2026-10-03 — Screen 0, pass 6: the structure changed, and the accent came back

Pass 5 was judged "just okay, not great". Six passes in, the useful thing is
*why* it kept reading that way, and it is the same reason as pass 0: **a big logo
with three empty boxes under it.** Measured, not argued:

| | pass 5 (as shipped) | pass 6 (now) |
|---|---|---|
| pure `#000000` | **78.0%** of the window | 54.2% |
| card fill | one flat `#1C1C1E` (11.6% of pixels) | two-stop `#23232B` → `#1A1A20` |
| chromatic pixels | **0 — "NO VIOLET ANYWHERE"** | 180, all `#9C8CFF` |
| mean luma | 10.5 | 19.0 |
| distinct colours | 876 | 5152 |

Three quarters of the window was empty black; the three actions were centred
text with nothing else in them; `Browse…` was truncated in the footer; and the
picker's own label carried a 24-character GUID. `inspect-shot.py` reporting the
accent as "not resolved" is the sentence that mattered — **the monochrome rebuild
threw away the one thing this design uses to say which button is the primary.**

**The correction.** `NavProbe`'s guard was rewritten from `CheckMonochrome` into
`CheckAccentDiscipline`. Monochrome enforced the wrong invariant. The lesson
recorded in pass 0 above says *"Colour says it: violet glyph for the primary,
soft near-white for the rest"* — and the build that followed it shipped with no
colour at all, which is precisely why hierarchy had to be carried by three
identical empty boxes. The requirement was never "zero chroma", it was "the
accent means something". The guard now fails on the two ways that actually
breaks: **a tinted brush that is not the brand accent**, and **more accent sites
than the budget** (7 drawn today, budget 10). It was verified to fire — the hero
rule and the status dot were recoloured green, it returned
`FAIL: 2 tinted brush(es) that are not the brand accent` naming both by element
path — then reverted.

Two holes had to be closed before that guard could be trusted:

1. **It missed the brush it exists to protect.** `Control { Foreground }` does
   not match WPF-UI's `SymbolIcon`, which does not derive from `Control` in
   3.0.5 — so the primary action's violet glyph was invisible to the scan. It
   now looks Foreground up on the element's *type* rather than assuming a base
   class. A guard that silently misses its subject is worse than none, because
   it reports PASS.
2. **It counted brushes that are never drawn.** The walk flagged
   `ComboBox>Border.AccentBorder` at `#FF3DABFF`. Checked against the captured
   pixels: **0 occurrences** of that colour in the frame. It is a WPF-UI template
   part that never renders at rest, and its colour is computed at runtime rather
   than stored — neither `3DABFF` as text nor `FF AB FF 3D` as bytes exist in
   `Wpf.Ui.dll`, so no XAML override can reach it. Visibility and accumulated
   Opacity now travel down the walk, and such brushes are reported separately as
   "not drawn at rest" instead of failing the build over a brush no pixel shows.

**What changed structurally** (pass 0's lesson: decoration on an unchanged
structure is not design):

- **Cards 54px flat text → 80px, icon + label + one line saying what it does**,
  left-aligned, gradient fill with a 1px lit top edge. The line is not filler: a
  first screen that only reads "FastFlags" makes the viewer guess what the
  product is for, and this screen has to explain Zox in a screenshot.
- **Hierarchy is colour only** — `PlayCircle20` in `#9C8CFF`, the other two
  glyphs near-white. Same size, same shape, per the pass-0 rule.
- **Hero lock-up**: wordmark, version, and a 34×2 accent rule that draws itself
  outward on open (`Motion.RevealAcross`), over one monochrome radial light. No
  drop shadow — pass 0 already established that a black shadow on near-black is
  a smudge.
- **Footer**: hairline-separated; `Rescan`/`Browse` carry a `MinWidth` so nothing
  truncates; the version GUID moved out of the picker's label into the status
  line's quiet detail ink.
- **Type**: two grey steps became a four-level white-alpha ladder (100/82/64/46%)
  — the spacing between the levels is most of what makes small text read
  expensive.

**Deliberate deviations, recorded rather than hidden:**

- Card height is **80px**. The spec contradicts itself (62 in the card table,
  ~92 in numbered item 5) and this pass does not adjudicate it; the height is
  what icon + label + description + padding needs.
- Chevron, icon chip and the violet wordmark glow all stay out (passes 0–3
  rejected them; nothing here re-adds them).
- About/Donate glyphs stay **grey**, where the mockup draws them violet: on a
  640px window, violet in the top corner competes with the primary action's
  glyph. One-line change if wanted.

**Capture tooling:** `NavProbe --shot <path>` renders the hub off-screen to a
PNG. The live window still cannot be photographed (the manifest demands
elevation), and the window never enters layout, so this is now the way to see
the first screen. It had one bug worth recording: `Skin` resolves its default
pack URI against the *application* assembly, which inside the probe is NavProbe,
so the artwork silently failed to decode and the image collapsed — an early
capture came out 54% pure black where the live window has none. The probe
extracts the artwork from `Zox.g.resources` and feeds it through Skin's real
resolver instead, so resolution, fallback and the desaturation pass all still
run.

### Rules for this document

- The specs below stay the **target**; the tracker records **progress**. Do not rewrite a
  spec to match what got built — if the spec was wrong, say so in the spec.
- A feature belongs on a screen, not in a bin. "Add it later" means it needs a row here.
- Anything discovered while redesigning that is not visual (a bug, a missing feature, a
  misleading label) gets logged rather than quietly fixed — the same class of surprise as
  the deployment engine having no UI at all.

---

## Window A — launch / home (already built in Phase 5)

Centred single column.

```
        ┌──────────────────────────────┐
        │            [logo]            │
        │          Voidstrap           │
        │        Version 1.1.2.6       │
        │                              │
        │  ⓘ About Voidstrap           │
        │  ♡ Donate                    │
        └──────────────────────────────┘

   ┌────────────────────────────┐ ┌──────────────┐
   │  (gamepad)  Launch Roblox  › │ │ ⚙ Settings   │
   └────────────────────────────┘ └──────────────┘
   ┌──────────────────────────────────────────┐
   │  </>  GitHub      Releases, source, issues › │
   └──────────────────────────────────────────┘
```

- Left: logo + wordmark + version, then two text links.
- Right: full-width primary action card with a trailing chevron; a
  half-width pair beneath; another full-width card.
- **Zox's equivalent is Window Z below**, which supersedes this sketch. Do not
  copy Voidstrap's card grid — Zox's row of three action cards is a
  deliberate simplification.

---

## Window Z — Zox main screen (authoritative for the launcher hub)

Hand-drawn by the Zox owner. **This is the current target for Window A** and
overrides the Voidstrap sketch above wherever the two disagree.

```
┌─────────────────────────────────────────────────────────┐
│                                                  –   ✕  │   minimise + close only
│                                                         │
│                        Z O X                            │   large wordmark
│                                                         │
│                   Version 0.0.1                         │   secondary text
│                                                         │
│        ⓘ About              ♡ Donate                     │   violet icon + label
│                                                         │
│   ┌────────────────────────┐ ┌────────────────────────┐  │
│   │ ▣  Launch              │ │ ⚙  FastFlags           │  │
│   └────────────────────────┘ └────────────────────────┘  │
│   ┌────────────────────────┐                             │
│   │ ⚙  Settings           │                             │
│   └────────────────────────┘                             │
└─────────────────────────────────────────────────────────┘
```

Layout, top to bottom:

### Sizing

| | Width | Height |
|---|---|---|
| Default | 640 | 400 |
| Minimum | 640 | 400 |
| Resizable | **no** — `ResizeMode="NoResize"` |

Voidstrap's launcher is roughly **575x250** on a 1080p screen. Zox is close to
that on purpose — this is a launcher you glance at, not a settings window. It
is **fixed size**: a launcher you can drag to be arbitrarily huge stops being a
launcher, and the layout is tuned rather than fluid. It still **drags** from its
titlebar strip, which is a separate transparent hit area — `ExtendsContentIntoTitleBar`
alone does not give you a usable caption region.

### Typography

```
SF Pro Display  →  Segoe UI Variable Display  →  Segoe UI
```

SF Pro Display is the Apple face the design was drawn against. It is **not
bundled** — it is not redistributable — so it is used only where already
installed, and WPF falls down the comma-separated family list. Segoe UI Variable
Display ships with Windows 11, so the middle stop is always good.

Sizes: card label **17px / 22 line height**, version 12.5px, links 13.5px,
source row 11.5px, status 10.5px.

### Entry animation

The window assembles itself on open rather than appearing at once: every block
starts invisible and 14px low, then cascades top to bottom over ~420ms with a
`CubicEase` EaseOut.

| Element | Delay |
|---|---|
| Wordmark | 0 ms |
| Version | 60 ms |
| About / Donate | 110 ms |
| Launch / FastFlags / Settings cards | 170 / 210 / 250 ms |
| Source row | 320 ms |
| Status line | 370 ms |

Delays are absolute `BeginTime` offsets rather than chained `BeginStoryboard`
calls, so one animation going wrong cannot stall the rest of the cascade.

### The action cards

> **Corrected 2026-10-03 (pass 6).** Three lines below were wrong or dead, so
> they are corrected here rather than bent to fit the build:
>
> - **Height is 80px**, not 62 (the table) or ~92 (numbered item 5) — that
>   contradiction stands unresolved, but the build needs icon + label +
>   description + 16px padding.
> - **There is no chip, no chevron and no wordmark glow.** Passes 1 and 3
>   rejected them; nothing has re-added them. Each card is
>   `SymbolIcon` + label + a one-line description, left-aligned.
> - **Label is 14.5px SemiBold with a 10.5px description under it**, not 17px
>   alone: a card that only says "FastFlags" leaves the viewer guessing.
> - The template is named `HubCardStyle`, not `CardHitStyle`.
>
> What is still exactly right: the `#23232B` → `#1A1A20` gradient, the 1px
> white-at-9% inner top edge, `PlayCircle20` / `Flag24` / `Settings20`, and the
> rule that hierarchy is carried by colour — the primary glyph is `#9C8CFF`, the
> others are near-white, all three the same size.

Cards do **not** use WPF-UI's button template. Its hover is a light BLUE wash —
the stock accent — and it repaints the label white, which reads as broken against
a violet skin. `CardHitStyle` supplies its own `ControlTemplate`.

Inside each 62px-tall card:

| Part | Treatment |
|---|---|
| Card fill | vertical gradient `#23232B` → `#1A1A20` — a flat fill reads as a box |
| Inner sheen | 1px white at 9% along the top inner edge — the "lit from above" cue |
| Icon chip | 38×38, radius 12, fill `#1F6C5CE7`, hairline `#336C5CE7` |
| Icon | 20px, `#9C8CFF`, centred in the chip |
| Label | 17px, near-white, 11px gap after the chip |
| Chevron | `ChevronRight16`, secondary text colour, right-aligned |

Icons: Launch = **`PlayCircle20`** (a play control, not a generic window glyph),
FastFlags = `Flag24`, Settings = `Settings20`.

| State | Card fill | Border | Chip fill | Chip scale | Chevron |
|---|---|---|---|---|---|
| Rest | gradient | violet at 42% | `#1F6C5CE7` | 1.00 | x = 0 |
| Hover | + wash `#2E6C5CE7` | full violet `#9C8CFF` | `#406C5CE7` | 1.08 | x = +4 |
| Disabled | 40% opacity | — | — | — | — |

Chip hairline goes `#336C5CE7` → `#739C8CFF` on hover too. The wordmark carries a
30px violet `DropShadowEffect` glow at 50% — small, cheap, and most of what
separates "a white logo" from "a logo".

Motion:

- Hover **in**: 150 ms, `QuadraticEase` EaseOut
- Hover **out**: 200 ms, `QuadraticEase` EaseInOut — slower on the way out reads
  as deliberate rather than twitchy
- Chip and chevron animate from **code-behind** (`OnCardMouseEnter`,
  `AnimateChip`), not from the template's storyboard: a templated control's
  content lives outside the template's XAML namescope, so `Storyboard.TargetName`
  cannot reach it. Two traps live here: each chip needs its **own**
  `SolidColorBrush` instances (the style shares one, and animating a shared
  brush lights all three cards at once), and a `RenderTransform` is **not** in
  the visual tree so it must be reached via the element, never by a
  `VisualTreeHelper` search.

### About / Donate

Plain text links, no pill and no resting fill, so the pair sits on one optical
line. Icon `Info20` / `Heart20` at 15px, label 14px. Each is a two-column
**Grid**, and both children carry the **same explicit `Height="18"`** — the icon
is a Control with its own baseline and the label is not, so a horizontal
StackPanel aligns their boxes rather than their text and the pair drifts apart.
Hover adds a `#2E6C5CE7` wash.

### Verifying a symbol name

Every icon name above was checked against the enum rather than trusted:

```powershell
pwsh -c "[Enum]::GetNames([Reflection.Assembly]::LoadFrom(
  "$env:USERPROFILE\.nuget\packages\wpf-ui\3.0.5\lib\net8.0-windows7.0\Wpf.Ui.dll"
).GetType('Wpf.Ui.Controls.SymbolRegular'))"
```

An unknown `SymbolRegular` member is a hard `XamlParseException` at window load
while the build stays green. Grepping the DLL's strings is not reliable — the
`…20` names are stored with length-prefix bytes that break a text scan, so
`Home20` looks absent even though it exists.

1. **Titlebar — minimise and close only.** No maximise button, no title text,
   no logo. Set `ShowMaximize="False"` on `ui:TitleBar`.
2. **Centred wordmark block.** The ZOX wordmark path at roughly 300×103,
   centred, in primary text colour.
3. **Version line.** `Version 0.0.1` — the real assembly version, in
   secondary text, ~15px.
4. **Link row.** About and Donate side by side, each a violet icon plus a
   violet label, transparent background. Donate opens an external URL;
   About opens the manager window's About page.
5. **Action cards along the bottom.** Large bordered tiles, equal width,
   ~92px tall, 14px gutter. Each is `icon + label` left-aligned with 24px
   padding, icon and label at the same optical size (~30px).

Card treatment:

| Aspect | Value |
|---|---|
| Fill | one step lighter than the window, `CardBackgroundFillColorDefaultBrush` |
| Border | 1px violet `#6C5CE7` at ~55% opacity |
| Corner radius | 16px |
| Icon / label | violet `#6C5CE7` icon, near-white label |
| Hit area | the whole tile |

### Skin / background layer

Behind all of the above sits a background image, in three stacked layers:

1. **The artwork** — `assets/backgrounds/default.png`, `UniformToFill` across
   the whole client area.
2. **A black scrim** — the launcher hub uses `#59000000` (~35%), the manager
   shell `#8C000000` (~55%). Without it, bright artwork kills text contrast.
3. **The content** — wordmark, links, cards.

The shipped artwork is **too bright at full strength**, so it is never shown at
full strength. It is drawn at `ZoxSettings.BackgroundOpacity` (default **0.35**)
on the hub, and at **0.45× that** (≈0.16) on the manager shell, which is dense
with small text.

Rules:

- The background is decoration. It never sits above a card, a label or a table.
- Text contrast wins over artwork, always. If a future skin needs more dimming,
  raise the scrim, not the image opacity alone.
- Users can supply their own image (Phase 8 adds the browse/pick UI). The
  artwork ships **embedded in the assembly**, not as a loose file, because a
  single-file publish has no `Assets/` folder to load from.
- A background that fails to load falls back to the shipped artwork, then to a
  flat window. It must never stop a window opening.

### Card set

Three cards, left to right:

| Card | Icon | Action |
|---|---|---|
| **Launch** | `WindowNew20` | start the selected Roblox install |
| **FastFlags** | `Flag24` | open the manager window on the FastFlags page |
| **Settings** | `Settings20` | open the manager window on the Settings page |

The mockup shows two cards (Launch, Settings). Zox keeps **three** —
FastFlags needs a top-level entry because it is the app's main job — so the
row is a deliberate, documented deviation rather than drift.

### What sits below the cards

> **Corrected 2026-10-03 (pass 6).** Built as a **footer**, not a loose row: a
> 1px hairline at 15% white separates content from chrome, then `Source` label +
> star-sized picker + `Rescan` + `Browse` (each with `MinWidth` 72 — that is what
> fixes the truncated `Browse…`), then the status line beneath it.
>
> The status line is **two parts**: state in body ink with a 6px accent dot
> (`Ready` / `Roblox is already running` / `No install found`), then the build
> detail stepped down in quiet ink. The version GUID used to live in the
> **picker's label**, which made the first control anyone reads look like a debug
> field; it is still there because a support request starts with it, just no
> longer where it was competing with the install name.

The mockup has nothing there, but Zox still needs an install picker. It goes
**under the card row**, quiet and compact, and must not push the wordmark
block off-centre:

- `Source` label, install dropdown, `Rescan`, `Browse...`
- One line of status text (chosen executable path, or why nothing was found)

### Icon safety

`SymbolIcon` with a name that is not a `SymbolRegular` member is a hard
`XamlParseException` **at window load** while the build stays green — the
same failure mode as a missing `StaticResource`. The window therefore uses
only symbol names already proven to parse in this app: `WindowNew20`,
`Flag24`, `Settings20`, `Info12`, `Heart12`. Verify a new name against the
assembly before adding it:

```bash
grep -ao "Settings24" ~/.nuget/packages/wpf-ui/3.0.5/lib/net8.0-windows7.0/Wpf.Ui.dll | head
```

---

## Window B — main shell (Phase 6)

### B1. Titlebar, full width, ~48px

```
                  ZOX(wordmark)                    – ⛶ ✕
```

- **Centre: the Zox wordmark**, as geometry, ~14px tall.
- Far right: the window controls (minimise, maximise, close).

> **Corrected 2026-10-03 (owner review).** The reference screenshot shows a
> logo + channel chevron on the left, back/forward chevrons and uppercase
> letter-spaced section tabs. None of it shipped: the chevron was a control
> that did nothing, the tabs were decorative text pretending to be tabs (the
> sidebar already navigates), and the logo was the *favicon* glyph with the
> literal word "ZOX" set beside it — an icon squashed up against its own
> name, hard against the window edge. What is there now is one wordmark,
> centred on the window, drawn as real geometry.
>
> Measured, not assumed: `TitleBar.Header` is content-sized and inset 32px,
> so a path centred inside it lands at x=622 on a 1180 window. Laid out on
> the window's grid instead it measures dead centre at x=590. The wordmark is
> therefore a SIBLING of the TitleBar, `IsHitTestVisible="False"` so clicks
> still reach the bar and drag the window.

### B2. Sidebar, left, ~212px, full height below titlebar

```
  ☰
  Core
  ⌂  Home
  ⚡  Integrations
  ⤓  Deployment
  ◑  Appearance

  Configuration
  ⚙  FastFlag Settings
  ✎  FastFlag Editor
  ⛁  Mods
  ⧉  Extensions
  ⇩  Manager
  ⚙  Settings
  ⓘ  About
```

- **No hamburger.** The pane is a fixed-width rail and never collapses.
- Items are flat — no nesting, no submenus, no group headers.
- Every item has an icon + label, left-aligned, comfortable row height
  (~40px), inset ~12px from the pane edge.
- Selected item: subtle filled background + accent left indicator.

Zox's items: Home · FastFlags · Flag Editor · Presets · Settings · About.

> **Corrected 2026-10-03 (owner review).** Three changes, all from the owner
> calling the sidebar ugly and the hamburger buggy:
>
> 1. **The hamburger is gone.** `IsPaneToggleVisible="False"`. It read as a
>    stray line at the top of the rail, and clicking it collapsed the pane to
>    an icon strip and then animated every icon sideways as the width
>    changed — the "icons moving" the owner reported. It also cost a whole
>    row of a rail that has nothing to spare.
> 2. **240 → 212px.** Still comfortable for "Flag Editor" (measured: the
>    longest label ends ~x=165 of 212).
> 3. **The `Configuration` header is gone.** It only ever labelled the two
>    items below it, and with no collapse it had no reason to exist —
>    worse, it was the thing that got clipped into an unreadable "Config"
>    every time the pane collapsed, which is what the `IsPaneOpen` handler
>    and its `Visibility` toggle existed to paper over. That handler is gone
>    with it.
>
> Items are inset 7px from the pane edge so the selected item's highlight is
> a card floating in the rail rather than a full-bleed band running into both
> window edges.

### B3. Content area

```
+ Integrations                                          [🔍 Search…] [1.1.2.6 ✕]
Configure additional functionality to go alongside Roblox.

┌────────────┬─────────┬────────┬────────┐
│  Activity  │ Discord │ Roblox │ Custom │
└────────────┴─────────┴────────┴────────┘
┌────────────────────────────────────────────────────────────┐
│  Enable activity tracking                          (  ◯  )  │
│  Allows … to detect what Roblox game you're playing.        │
├────────────────────────────────────────────────────────────┤
│  Server location                                   ( ◯ ─ )  │
│  When in-game, you'll be able to see where your server is.  │
└────────────────────────────────────────────────────────────┘
```

- Page heading is large and prefixed with a `+` glyph; a one-line
  description sits beneath in secondary text.
- Top-right: a search box and a version pill (text + ✕).
- Optional tab row under the heading, left-aligned.
- **The card-row pattern is the signature of this design.** Each row:
  - Title, with an optional `ⓘ` help glyph after it
  - Description underneath, secondary colour, ~12px
  - A control (usually a pill toggle) right-aligned, vertically centred
  - Rows sit in one container, separated by hairlines; some are
    individually raised cards with ~8px radius.

### B4. Bottom action bar, ~56px

> **Corrected 2026-10-03 (owner review).** The bar is no longer full width.
> It shipped flush — no margins, square corners, one top-only hairline —
> under a floating rounded content panel, and the owner called it out as not
> matching the rest of the style. It is now the same object as the content
> panel: `ZoxContentFill` fill, `ZoxSurfaceEdge` 15% hairline, radius 18
> (`ZoxRadiusLarge`), margins 10/0/14/14 so the panel's own 14px bottom
> margin is the gap. "Full width" described the Voidstrap screenshot, which
> has no floating panel above its bar; Zox does, so the two must match.

```
( ◯ ) Test mode                    Roblox ▾   [Save and Launch] [Save] [Close]
```

- Left: an optional toggle + label (test mode).
- Right: channel dropdown, then actions. **One primary** ("Save and
  Launch", filled accent), the rest neutral.
- This bar is where apply/close live — not in the titlebar.

---

## Visual language

| Aspect | Value |
|---|---|
| Background | near-black, ~`#1B1B1B` |
| Card fill | one step lighter, ~`#262626` |
| Hairlines | `~#333`, 1px |
| Corner radius | 8px rows, 16px launcher-hub action cards |
| Card padding | 20–24px |
| Primary text | near-white |
| Secondary text | ~60% opacity |
| Accent | **violet `#6C5CE7`** (Zox brand; reference uses blue) |
| Primary button | filled accent, white text |
| Secondary button | surface fill + hairline border |
| Toggle | pill; off = grey track, on = accent |

Typography: Segoe UI Variable / Inter. Headings semibold, generous
letter-spacing on the uppercase titlebar tabs.

---

## What the screenshots do NOT tell you

Things you still have to decide yourself — don't invent them from the image:

- Which controls each page actually binds to
- Whether a row is a setting, a link, or an action
- Any behaviour, validation, or persistence

Those come from `PLAN.md` / `PHASES.md` and from what the engine in
`Zox.Core` actually supports.