# Zox UI Redesign Specification

## Overview
Complete visual overhaul addressing spacing inconsistencies, visual bugs, and design polish across all windows and pages.

---

## 1. Spacing System (8px Base Unit)

| Token | Value | Usage |
|-------|-------|-------|
| `--space-1` | 4px | Micro gaps, icon-text gaps |
| `--space-2` | 8px | Base unit, standard gaps |
| `--space-3` | 12px | Medium gaps, component padding |
| `--space-4` | 16px | Section gaps, card padding |
| `--space-5` | 24px | Large section gaps |
| `--space-6` | 32px | Page margins, major sections |
| `--space-7` | 48px | Hero areas, window padding |
| `--space-8` | 64px | Launcher hero, major breathing room |

**Standard Page Margin**: `--space-6` (32px) all sides — replaces inconsistent 40/32/40/40

**Card Padding**: `--space-4` (16px) — replaces various 14/16/18 values

**Component Gap**: `--space-3` (12px) — replaces 8/10/14/16 inconsistencies

---

## 2. Typography Scale (Cascadia Mono for code, Segoe UI Variable for UI)

| Role | Font | Size | Weight | Line Height | Alpha |
|------|------|------|--------|-------------|-------|
| Page Heading | Segoe UI Variable | 28 | 600 | 1.2 | 100% |
| Page Subtitle | Segoe UI Variable | 14 | 400 | 1.5 | 64% |
| Section Heading | Segoe UI Variable | 15 | 600 | 1.3 | 100% |
| Body | Segoe UI Variable | 13.5 | 400 | 1.5 | 82% |
| Body Small | Segoe UI Variable | 12 | 400 | 1.5 | 64% |
| Caption | Segoe UI Variable | 11 | 400 | 1.4 | 46% |
| Mono Body | Cascadia Mono | 12.5 | 400 | 1.5 | 82% |
| Mono Small | Cascadia Mono | 11 | 400 | 1.4 | 64% |
| Status Pill | Segoe UI Variable | 10.5 | 600 | 1.2 | 100% |
| Button | Segoe UI Variable | 13 | 500 | 1 | 100% |

**Alpha Tokens** (replaces hardcoded brushes):
- `TextPrimary` = `#FFFFFF` (100%)
- `TextSecondary` = `rgba(255,255,255,0.82)`
- `TextTertiary` = `rgba(255,255,255,0.64)`
- `TextQuaternary` = `rgba(255,255,255,0.46)`

---

## 3. Color System

### Brand
- Primary: `#6C5CE7` (violet)
- PrimaryHover: `#5A4BD8`
- PrimaryPressed: `#4A3CC7`
- PrimaryLight: `rgba(108,92,231,0.12)`
- PrimaryBorder: `rgba(108,92,231,0.3)`

### Glass Layers (4-layer stack)
1. **Base**: `rgba(12,12,16,0.85)` — `ZoxGlassBase`
2. **Film**: `LinearGradientBrush` 135° `rgba(255,255,255,0.03)` → `rgba(255,255,255,0)` — `ZoxGlassFilm`
3. **Vignette**: `RadialGradientBrush` center `rgba(255,255,255,0.04)` → edge `rgba(0,0,0,0)` — `ZoxGlassVignette`
4. **Highlight**: `LinearGradientBrush` top `rgba(255,255,255,0.06)` → bottom `rgba(255,255,255,0)` — `ZoxGlassHighlight`
5. **Shadow**: `DropShadowEffect` 0,4,24, `rgba(0,0,0,0.35)` — `ZoxGlassShadow`

### Semantic Surfaces
- `SurfaceBase` = Glass composite (all 4 layers)
- `SurfaceElevated` = Glass + stronger shadow (0,8,32, 0.4)
- `SurfaceOverlay` = Glass + `rgba(0,0,0,0.4)` scrim
- `SurfaceCard` = Glass with 1px border `rgba(255,255,255,0.06)`

### Status Colors (WCAG AA on dark)
- Success: `#10B981` (bg `rgba(16,185,129,0.15)`, fg `#10B981`)
- Warning: `#F59E0B` (bg `rgba(245,158,11,0.15)`, fg `#F59E0B`)
- Error: `#EF4444` (bg `rgba(239,68,68,0.15)`, fg `#EF4444`)
- Info: `#3B82F6` (bg `rgba(59,130,246,0.15)`, fg `#3B82F6`)
- Pending: `#6C5CE7` (bg `rgba(108,92,231,0.15)`, fg `#6C5CE7`)
- Neutral: `#94A3B8` (bg `rgba(148,163,184,0.15)`, fg `#94A3B8`)

---

## 4. Corner Radius System

| Token | Value | Usage |
|-------|-------|-------|
| `--radius-1` | 4px | Small inputs, badges |
| `--radius-2` | 8px | Buttons, pills, cards (default) |
| `--radius-3` | 12px | Elevated cards, dropdowns |
| `--radius-4` | 16px | Window content panels (main) |
| `--radius-5` | 24px | Launcher hero card |
| `--radius-full` | 999px | Pills, avatar, fully rounded |

**Standard Card**: `--radius-2` (8px)
**Content Panel**: `--radius-4` (16px) — MainWindow floating panel
**Launcher Card**: `--radius-5` (24px)

---

## 5. Elevation / Shadow System

| Level | Shadow | Usage |
|-------|--------|-------|
| 0 | None | Flat elements |
| 1 | `0 1px 3px rgba(0,0,0,0.12), 0 1px 2px rgba(0,0,0,0.08)` | Cards, inline elements |
| 2 | `0 4px 12px rgba(0,0,0,0.15), 0 2px 4px rgba(0,0,0,0.1)` | Elevated cards, dropdowns |
| 3 | `0 8px 24px rgba(0,0,0,0.2), 0 4px 8px rgba(0,0,0,0.15)` | Modals, tooltips, floating panels |
| 4 | `0 16px 48px rgba(0,0,0,0.25), 0 8px 16px rgba(0,0,0,0.2)` | Launcher hero, major overlays |

---

## 6. Component Specifications

### Buttons
- **Primary**: Brand bg, white text, `--radius-2`, `--space-4` horizontal / `--space-2` vertical padding
- **Secondary**: Glass surface, `--radius-2`, subtle border `rgba(255,255,255,0.08)`
- **Ghost**: Transparent, `--radius-2`, text only, hover shows glass
- **Danger**: Error bg, white text, `--radius-2`
- **Icon Button**: 36×36, `--radius-2`, invisible until hover (ZoxRowIconButton pattern)
- **Focus Ring**: 2px `Primary` at `--radius-2` + 2px offset

### Inputs
- **TextBox**: Glass bg, `--radius-2`, 1px border `rgba(255,255,255,0.08)`, focus border `Primary`, padding `--space-3` `--space-4`
- **Search Box**: Same + leading icon, hint text at `TextTertiary`
- **NumberBox**: Same, monospace font
- **ComboBox**: Same, dropdown at elevation 3

### DataGrid
- **Row Height**: 40px (was 34)
- **Header Height**: 36px
- **Header Font**: 12.5, SemiBold, `TextSecondary`
- **Cell Font**: 12.5, `TextPrimary` (mono for code columns)
- **Grid Lines**: Horizontal only, `rgba(255,255,255,0.04)`, 1px
- **Row Hover**: `rgba(255,255,255,0.03)` full row
- **Row Selected**: `PrimaryLight` bg, `PrimaryBorder` left accent 3px
- **Status Pill**: `--radius-full`, 8px horizontal / 2px vertical padding

### Cards
- **ZoxCard**: Glass composite, `--radius-2`, 1px border `rgba(255,255,255,0.06)`, elevation 1
- **ZoxCardElevated**: Glass composite, `--radius-3`, elevation 2
- **Padding**: `--space-4` (16px) standard

### Status Chips / Pills
- **Size**: Auto width, 24px height
- **Radius**: `--radius-full`
- **Icon**: 12×12, 4px gap
- **Font**: 10.5, SemiBold

---

## 7. Motion Refinements

### Durations (from settings, defaults)
- **Fast**: 120ms (micro interactions: hover, focus, press)
- **Normal**: 200ms (standard transitions: panel slide, fade)
- **Slow**: 320ms (page entrance, major reveals)

### Easing
- **Standard**: `CubicEase Out` (entrances, reveals)
- **Emphasized**: `CubicEase InOut` (page transitions)
- **Decelerate**: `CubicEase Out` (exits)

### Stagger
- **Page cascade**: 40ms step (was 55ms)
- **List items**: 30ms step
- **Max stagger**: 240ms total

### Blur Radius
- **Page entrance**: 16px (was 12)
- **Page exit**: 10px (was 8)
- **Card entrance**: 8px

### Rise Distance
- **Page entrance**: 16px (was 14)
- **Card entrance**: 8px

---

## 8. Window Specifications

### LauncherWindow (640×560 — the implemented composition needs ~555px; see NavProbe)
- **Background**: Full-window glass (all 4 layers + shadow level 4)
- **Hero Card**: 520×280, `--radius-5`, elevation 4, centered
- **Lockup**: Wordmark 32px, icon 40×40, 12px gap
- **Version**: 12px, `TextTertiary`, 8px below lockup
- **Accent Rule**: 48px wide, 2px, `Primary`, animated reveal
- **Primary CTA**: 200×44, Primary, "Launch Roblox"
- **Secondary Links**: Ghost buttons, 12px gap
- **Footer**: Source picker, 13px, `TextSecondary`

### MainWindow (1180×760)
- **Background**: Solid `rgba(12,12,16,0.95)` (no glass - content panels are glass)
- **Sidebar**: 280px, `SurfaceOverlay`, border-right `rgba(255,255,255,0.04)`
- **Nav Items**: 44px height, `--space-4` horizontal, 8px vertical gap, `--radius-2`
- **Active Nav**: `PrimaryLight` bg, `PrimaryBorder` left 3px, `Primary` text
- **Content Panel**: Floating, `--radius-4`, margin `--space-5` (24px), elevation 3, glass
- **TitleBar**: 48px, integrated into content panel top
- **Bottom Bar**: 64px, `SurfaceCard`, `--radius-4` bottom only, elevation 1

### CompactWindow (480×320)
- **Background**: Glass level 3
- **Content**: Single column, condensed spacing (`--space-3`)

---

## 9. Page Layout Standards

### Standard Page Structure
```xml
<Grid Margin="32">
  <Grid.RowDefinitions>
    <RowDefinition Height="Auto" />  <!-- Heading -->
    <RowDefinition Height="Auto" />  <!-- Subtitle -->
    <RowDefinition Height="Auto" />  <!-- Toolbar -->
    <RowDefinition Height="*" />     <!-- Content -->
    <RowDefinition Height="Auto" />  <!-- Actions -->
  </Grid.RowDefinitions>
</Grid>
```

### Heading Block (Row 0-1)
- **Heading**: PageHeading style, margin-bottom 4px
- **Subtitle**: PageSubtitle style, margin-bottom 0

### Toolbar (Row 2)
- **Margin-top**: 20px
- **WrapPanel** with 12px horizontal / 8px vertical gaps
- **Search Box**: 240px width (was 200)

### Content (Row 3)
- **Margin-top**: 16px
- **Card**: ZoxCard wrapping DataGrid or content

### Actions (Row 4)
- **Margin-top**: 16px
- **Status left**, **Actions right** (12px gap)
- **Primary Action**: Primary button, 140px min-width

---

## 10. Implementation Priority

### Phase 1: Foundation (ZoxTheme.xaml)
- [ ] Define all design tokens as resources
- [ ] Update glass recipe with refined layers
- [ ] Create typography styles with alpha tokens
- [ ] Define button, input, card, DataGrid styles
- [ ] Create status pill templates
- [ ] Define corner radius, shadow, spacing resources

### Phase 2: Windows
- [ ] LauncherWindow.xaml — hero card, spacing, glass
- [ ] MainWindow.xaml — sidebar, content panel, bottom bar
- [ ] CompactWindow — if exists

### Phase 3: Pages (in order)
- [ ] HomePage — status cards, quick actions
- [ ] FastFlagsPage — table, toolbar, actions
- [ ] FlagEditorPage — composer, results
- [ ] SettingsPage — sections, controls
- [ ] PresetsPage — save/list/import
- [ ] OffsetTablePage — table, toolbar
- [ ] AboutPage — version, credits
- [ ] LogsPage — live viewer
- [ ] DevicePage — info report
- [ ] TweaksPage — switches
- [ ] PlaceholderPage — stub

### Phase 4: Polish
- [ ] Motion refinements in Motion.cs
- [ ] Focus states, keyboard navigation
- [ ] High contrast / accessibility check
- [ ] Animation performance (remove zero-radius BlurEffect properly)

---

## 11. Visual Bug Fixes Checklist

- [ ] Inconsistent page margins (40/32/40/40 → 32 all sides)
- [ ] Inconsistent card padding (14/16/18 → 16)
- [ ] Inconsistent toolbar gaps (8/10/14/16 → 12)
- [ ] DataGrid row height too tight (34 → 40)
- [ ] Status pill radius not fully rounded
- [ ] Header text too small / low contrast
- [ ] Search hint alignment off-center
- [ ] Button padding inconsistent
- [ ] Focus rings missing on custom controls
- [ ] Hover states missing on interactive elements
- [ ] Empty state icon size / spacing
- [ ] Progress bar height / styling
- [ ] Scrollbar styling (thin, glass thumb)
- [ ] Tooltip styling (glass, elevation 3)
- [ ] Context menu styling
- [ ] Window drag region clarity
- [ ] Sidebar active indicator alignment
- [ ] Bottom bar action alignment
- [ ] Launcher hero vertical centering
- [ ] Version text baseline alignment
- [ ] Accent rule animation timing
- [ ] Page transition blur flicker
- [ ] Double-click injection feedback