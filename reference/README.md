# Reference — UI design sources

Visual references the Zox UI is modelled on.

## Files

| File | What it is |
|---|---|
| `DESIGN.md` | Written spec transcribed from the two Voidstrap screenshots. **Read this** — it is the authoritative description of the target layout. |
| `voidstrap-home.png` | Voidstrap launch window: logo, version, grid of action cards. |
| `voidstrap-main.png` | Voidstrap main window: sidebar, titlebar, card rows, bottom action bar. |

> The two PNGs still need to be added by hand. They were pasted into a chat
> session, not uploaded as files, so they could not be written to disk
> automatically. Drop them in beside this README — `DESIGN.md` already
> describes everything in them, so nothing is lost if you don't.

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