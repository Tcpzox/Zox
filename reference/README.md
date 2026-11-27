# Reference — UI design sources

Visual references the Zox UI is modelled on.

## Files

| File | What it is |
|---|---|
| `DESIGN.md` | Written spec **and the per-screen redesign tracker**. **Read this first.** Two kinds of content: the *spec* sections (*Window Z — Zox main screen*, the owner's own mockup, authoritative for the launcher hub; *Window A / Window B*, transcribed from the Voidstrap screenshots, still the model for the manager shell) and a *Per-screen redesign tracker* table recording progress through Phase 10. |
| `voidstrap-home.png` | Voidstrap launch window: logo, version, grid of action cards. |
| `voidstrap-main.png` | Voidstrap main window: sidebar, titlebar, card rows, bottom action bar. |

> The two PNGs still need to be added by hand. They were pasted into a chat
> session, not uploaded as files, so they could not be written to disk
> automatically. Drop them in beside this README — `DESIGN.md` already
> describes everything in them, so nothing is lost if you don't.

## Precedence

When the sections disagree, **Window Z wins for the launcher hub** and
**Window B wins for the manager shell**. The Zox mockup was drawn later and
deliberately simplifies: no maximise button, no card grid, three action cards
instead of Voidstrap's mixed grid.

## The document is alive

`DESIGN.md` is not a frozen spec. The app is being redesigned **one screen at a time** in
Phase 10, and each pass adds features as well as restyling — a screen being rebuilt anyway
should pick up what it is missing rather than only changing colour. The tracker at the top
of `DESIGN.md` records which screens have been passed.

So when you redesign a screen:

- **Update the spec sections** if the target itself changed, and say so in the spec. Do not
  quietly edit the spec to match whatever got built.
- **Tick the tracker's row** — pass, redesign, features landed, verified by eye. All four,
  or it isn't done.
- **Log non-visual discoveries** rather than fixing them silently. That is how the
  deployment engine turned out to be fully built, live-verified, and completely unreachable
  from the UI. It took reading the code to find, and it would have taken a comment to keep
  from being forgotten again.
- Feature scope per screen lives in `PHASES.md` → *Phase 10*.

## Why this exists

Phases 0–5 of Zox were driven almost entirely by `PLAN.md`, `PHASES.md` and
`CODEBASE.md`. Those describe *what* to build but not *what it should look
like*, and "match the screenshot" was repeated in the plan without the
screenshot ever being available to the agent doing the work.

That gap produced a real cost. Phase 5's launcher window was built to the
written spec and nobody — including the agent — could tell it was wrong
until a human looked at it. Earlier still, the wrong `PackageDirectoryMap`
was copied from Bloxstrap's source while the correct answer sat on disk,
because nothing pointed at the disk.

`DESIGN.md` exists to close that gap: an agent starting Phase 6 should read
it first and have a concrete target in mind.

## Note on colour

The reference uses a blue accent. Zox's brand is violet (`#6C5CE7`, from
`branding/favicon.svg`), so the accent stays violet. Layout, spacing,
hierarchy and component shapes follow the reference; only the hue differs.