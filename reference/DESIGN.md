# DESIGN.md — target UI, transcribed from the reference screenshots

Authoritative description of the layout Zox is modelling. Read before
touching anything under `src/Zox.App/`.

Source: two Voidstrap 1.1.2.6 screenshots (`voidstrap-home.png`,
`voidstrap-main.png`).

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
- **Zox's equivalent** is the two-card launcher (Launch Roblox / Open
  Manager). Do not copy Voidstrap's card grid — Zox's two cards are a
  deliberate simplification.

---

## Window B — main shell (Phase 6)

### B1. Titlebar, full width, ~48px

```
[logo ▾]  ‹  ›      H O M E   L I B R A R Y   N E W S        🔍  🔔   – ⛶ ✕
```

- Far left: logo + dropdown chevron (channel picker lives behind it).
- Back / forward chevrons.
- Centre-left: section tabs, uppercase, letter-spaced.
- Far right: search glyph, notification bell, then the window controls
  (minimise, maximise, close).

### B2. Sidebar, left, ~245px, full height below titlebar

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

- Hamburger at top-left toggles the pane.
- **Two group headers only**: `Core` and `Configuration`. Items are flat
  within a group — no nesting, no submenus.
- Every item has an icon + label, left-aligned, comfortable row height
  (~44px).
- Selected item: subtle filled background + accent left indicator.

Zox's groups: **Core** → Home · FastFlags · Flag Editor · Presets;
**Configuration** → Settings · About.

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

### B4. Bottom action bar, full width, ~56px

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
| Corner radius | 8px cards, 10–12px large panels |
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