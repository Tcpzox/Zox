# Zox — release notes

Zox is a Windows launcher and FastFlag manager for Roblox. It finds your
existing Roblox install, lets you edit the game's FastFlags, and injects them
into the running client by writing to its memory.

Not affiliated with Roblox Corporation.

---

## Unreleased — auto-inject, flag editor, sidebar polish

**Inject automatically works now.** It previously had no code behind it at all:
the `RobloxWatcher` that would notice Roblox starting was never created by the
app, so the setting saved and did nothing. There is now one watcher and one
injection engine for the whole process. Two related fixes came with it — the
FastFlags page was disposing its engine every time you navigated away, so
injection silently died after the first visit; and the "Roblox running" chip
was a one-off probe that never updated.

**Flag Editor rebuilt around adding a flag.** You could not create one before,
anywhere in the app: the page could only hand you flags that already existed in
the community tracker, at their default values, by selecting rows and then
finding a button. It now opens with a composer — name, value, type inferred
from the value with an override — that accepts any flag at all, Enter to add,
and keeps your cursor in the name box for the next one. Below it, the tracker
became a table with a per-row Add button and an editable value, a tick for
"already in yours", and a bulk-add that only appears once you have actually
searched for something.

**Sidebar hover and selection are rounded** (7px), and the entries stay put.

## Unreleased — manager pass

Interface and correctness pass over the manager shell, driven by what the
owner hit while using it.

**Settings now save themselves.** Every control writes through ~500 ms after
you change it (number boxes wait for focus to leave, so a half-typed number
never reaches the engine), and every button labelled "Save" now writes both
`settings.json` and `flags.json`. Previously there were three different Save
buttons and only one of them saved the thing you had just edited — which is
why a setting could look applied and then be gone after a restart.

**Page transitions.** Changing pages blurs the old page out and resolves the
new one back into focus, rather than the new page simply fading up. Both
halves are driven by one setting pair under **Settings → Motion**: *Animations*
(off = instant swaps) and *Transition time* (80–3000 ms, default 560).

**Titlebar.** The favicon glyph and the literal text "ZOX" are gone from the
left edge; the Zox wordmark now sits centred on the window.

**Sidebar.** The hamburger is gone. It looked like a stray line at the top of
the rail, it cost a row, and clicking it collapsed the pane and animated every
icon sideways. The rail is fixed at 212px (was 240), the redundant
"Configuration" header is gone, and the selected item is now an inset card
rather than a band running edge to edge.

**Value boxes.** The spin arrows are hidden on every number box — they ate
half the field. The box shows the default, or whatever you type.

**Scrollbar breathing room.** Content no longer touches the scrollbar on any
page; there is ~17px of clear gap between the last column or card and the
scrollbar track.

**Developer note.** `tools/NavProbe` now pumps the dispatcher before capturing
a page, so page screenshots actually contain the page.

---

## 0.1.0 — first runnable build

Windows x64. Requires the free [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0),
or use the standalone build, which bundles the runtime and needs nothing installed.

| Artifact | Size | Needs .NET? |
|---|---|---|
| `dist/Zox.exe` | ~7 MB | yes — .NET 8 Desktop Runtime |
| `dist/Zox-standalone.exe` | ~72 MB | no |

Both were published, launched from a fresh directory, and started clean
(`tools/verify-fresh-launch.ps1`).

### What's in it

**Launcher hub** — finds Roblox installs (Roblox, Voidstrap, Bloxstrap,
Frostap) plus any running client, newest first. Launch, or open the manager.
The selected source is remembered between runs.

**FastFlags** — the flag table with per-flag status. Import / Merge / Paste /
Clear, select all / none / invert, and Inject with live progress. Undo
restores what was written; Verify All re-reads every value and reports drift;
Update Offsets refreshes the offset table.

**Injection engine** — a C# port of a working Python injector. Exact offset →
case-insensitive → prefix variants → unique substring ("fuzzy") rescue, so a
Roblox rebuild does not break every flag. Bool size, inter-write delays and
re-assert are configurable, and writes are verified after they land.

**Flag Editor** — searches the community FFlag tracker (23k+ flags) and adds
the ones you want to your working list.

**Presets** — save the current list under a name, load it back as **Replace**
or **Merge**, delete, and one-time import of existing Python-injector data
(flags, presets, offsets, settings).

**Settings** — engine toggles, bool size, write delays, re-assert, launch
source, and a background skin with an adjustable strength.

**Deployment** — install/update Roblox itself, following the approach
Bloxstrap uses. This path has been run for real end to end: 22 packages,
218 MB, MD5-verified, all expected paths present.

### Known limitations

Honest list, because most of this build was verified by unit tests and by
reading logs rather than by a person using the finished interface.

- **Overrides are not a separate concept.** The Python injector keeps
  `overrides.json` separate from `flags.json`; Zox treats overrides as just
  flags, so they are saved together.
- **Only the stable Roblox channel** is supported. The channel selector is
  visible but disabled rather than pretending to work.
- **No drag-and-drop onto the flag table**, and no inline single-flag edit.
- **Needs elevation.** Memory writes to the Roblox process require it, so the
  exe carries a `requireAdministrator` manifest and Windows will prompt.
- **Explorer's "Original filename" says `Zox.dll`.** The .NET SDK derives that
  field from the assembly name and exposes no way to override it. Cosmetic.

### Not yet verified by a person

- The violet accent, the skin, and the entrance animations — checked in code
  and by measuring the real controls, not on screen.
- The full Phase 8 flow end to end: browse a flag, add it, save a preset, load
  it back, then import from the Python injector.

## In progress — Phase 10, one screen at a time

**Manager shell — the seamless content panel.** The content area used to be drawn
by WPF-UI's own template as a panel with a rounded top-left corner only ("two
nice corners") and hard edges flush to the window chrome. It is now one floating
rounded panel — all four corners arc, it floats with breathing room on every
side, the skin shows around it — while keeping the exact surface tone the app
already had. Both windows are rounded by DWM as well. Verified by measuring
captured frames of the real window (`NavProbe --manager-shot`), not by eye alone.

## Roadmap — 0.2.0 and beyond

The app works; it is now being redesigned **one screen at a time**, adding features to each
screen as it is rebuilt rather than only restyling. Scope and order live in `PHASES.md`
(Phase 10); progress is tracked in `reference/DESIGN.md`.

Headline for the next version:

- **A Deployment screen.** The Roblox install/update engine is already built and was
  verified against a real 218 MB install — but it has **no UI at all**, so nothing in this
  release can reach it. That is the first item.
- Drag-and-drop onto the flag table, inline single-flag edit, Edit & Inject.
- Overrides as a distinct concept, matching how the Python injector stores them.
- Channel support, and the remaining polish per screen.

Every feature lands Core → unit test → UI, and every release adds a line to this file.

### Verifying a build yourself

```powershell
dotnet test Zox.slnx                                    # 308 tests (8 live skipped)
pwsh -NoProfile -File tools/verify-fresh-launch.ps1     # published exe starts clean
dotnet run --project tools/NavProbe                     # window chrome + theme resources
```

Live Roblox tests are opt-in and need the game running:

```powershell
pwsh -c '$env:ZOX_LIVE_ROBLOX=1; dotnet test Zox.slnx --filter "FullyQualifiedName~Live"'
```