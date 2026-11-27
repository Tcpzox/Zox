# AGENTS.md — Zox

Project-local instructions for coding agents. The canonical repo map, status and
gotchas live in **`CODEBASE.md`**; read it first (plus `memory/MEMORY.md` and the
relevant `memory/*.md` note). The repo is indexed under `graft/` — prefer
`graft ask "<question>" --source` over blind grepping when the CLI is available.

Stack: .NET 8 WPF (`Zox.App`) + UI-free engine library (`Zox.Core`), WPF-UI 3.0.5,
xunit. Assembly name is `Zox`.

## Project-local skills

Installed in `.agents/skills/` for THIS repo only — do not copy them to a global
skills folder. Load one by name with the `skill` tool when the task matches.

| Task | Skill |
|---|---|
| Any Zox task: build, ship, WPF traps, launch proof | `zox` |
| Review a diff/branch/PR against repo standards and the spec | `code-review` |
| Final self-review before calling work complete | `requesting-code-review` |
| Hard bug, regression, "it doesn't work and I don't know why" | `diagnosing-bugs` |
| Ambiguous/intermittent failure needing evidence-ranked hypotheses | `investigate-first` |
| Small fix that must not disturb surrounding behavior | `surgical-patch` |
| Restructure/extract/move code without behavior change | `safe-refactor` |
| Prove existing work meets acceptance and stop | `verify-and-stop` |
| Build or fix behavior test-first | `tdd` |
| Judge what a change can break beyond the diff | `blast-radius` |
| A repeated agent mistake that should become impossible | `correct` |
| Design/improve module interfaces, seams, testability | `codebase-design` |
| New feature/slice with overbuilding risk | `lean-build` |
| Smallest change that fully solves it; anti-overengineering | `ponytail` |
| Root-cause debugging | `principle-fix-root-causes` |
| Verify the real artifact, not a proxy | `principle-prove-it-works` |
| Tests assert observable behavior, not internals | `principle-test-behavior-not-implementation` |
| Delete/stub first, then add | `principle-subtract-before-you-add` |
| Types/signatures that make illegal states unrepresentable | `principle-type-system-discipline` |
| Hard-to-trace code, hidden state, one-caller wrappers | `principle-minimize-reader-load` |
| Repo is indexed by graft | `graft` |

Skills are guidance, not a licence to expand scope. `CODEBASE.md` and the existing
repo conventions win on conflicts.

## Non-negotiable checks (repo rules)

1. **XAML keys:** every `StaticResource` must exist. A missing key kills the window
   at load with a green build; run the audit in the `zox` skill and `NavProbe`.
   Never reintroduce `StartupUri`.
2. **Build + tests:** `dotnet build Zox.slnx` clean; `dotnet test Zox.slnx` green
   (496 pass / 8 live skipped as of 2026-11-22 — assert a non-zero total).
3. **Ship proof:** `pwsh scripts/release.ps1`, then launch `dist/Zox.exe` and verify
   `MainWindowHandle` is non-zero, title `Zox`, and the log shows `launcher: hub shown`
   with no `[Error]` after launch. A running PID alone is not proof.
4. **Leave a fresh `dist/Zox.exe`.** The owner tests the exe, never a build output.
5. `.ps1` files run with `pwsh` 7, not `powershell.exe`.
6. Do not modify `branding/*.svg`; regenerate the icon with `python branding/convert.py`.
7. Keep `Zox.Core` free of WPF references.

## Data and logs

- Runtime data: `%LOCALAPPDATA%\Zox\` (`settings.json`, `flags.json`, `presets/`,
  `cache/`, `logs/YYYY-MM-DD.log`).
- The app is elevated (`requireAdministrator`). Unelevated `Stop-Process` fails;
  close it with an elevated `taskkill`.
