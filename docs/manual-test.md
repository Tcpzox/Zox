# Manual test checklist

Automated gates already cover the core engine (`dotnet test Zox.slnx`), resource
keys and real windows (`tools/NavProbe`), and every manager page + dropdown +
binding (`tools/UiSmoke`). Run those first; this list is the human pass for the
things that need a real desktop, a real Roblox install or the shipped exe.

Use a scratch copy of `%LOCALAPPDATA%\Zox` if you care about your real flags
and presets, and never test memory writes on an account you care about.

## 1. Shipped exe launch (required before every release)

- [ ] `pwsh scripts/release.ps1` completes and leaves a fresh `dist/Zox.exe`.
- [ ] Launch `dist/Zox.exe` (accept the UAC prompt).
- [ ] Window appears with title `Zox`, `MainWindowHandle` non-zero, responds.
- [ ] `%LOCALAPPDATA%\Zox\logs\<today>.log` contains `launcher: hub shown` and
      no `[Error]` line after launch.
- [ ] Hub shows the detected Roblox source and `Launch Roblox` is enabled
      (or `Install Roblox` when no install exists).
- [ ] Open Manager, go to Logs, confirm the button row renders without clipping
      (including **Copy diagnostics**).

## 2. Manager pages (live window)

- [ ] Welcome animation plays once; turning **Settings → Motion** off makes
      later page changes instant.
- [ ] Click every sidebar item in order:
      Overview, Flag Manager, Fast Flags, Offsets, Blacklist, Presets,
      Community, Listfix, Tweaks, Unfair, Logs, Test, Updates, Settings,
      About. Every page renders, no blank frame, no stuck animation. The old
      Device tab is gone; its report is inside **Copy diagnostics**.
- [ ] Settings: both **Zox** and **Roblox** tabs switch and stay switched.
- [ ] Every dropdown opens with a click, shows its list, closes on Escape,
      and the chosen value is still shown after leaving and returning to the
      page (see the list in §6 of `TODO.md`).
- [ ] Window resize / maximise / restore keeps the sidebar and page usable.
- [ ] Mini mode opens from the bottom bar, stays responsive, and the tray
      icon menu can return to the manager or exit.

## 3. Diagnostics and support bundle

- [ ] Logs → **Copy diagnostics**: paste into a scratch note. It contains
      `Zox support bundle`, app version, Roblox running state + client build,
      flag offsets (count, source, table build), struct offsets (count, table
      build, fresh/not-fresh note), the device section (Windows, CPU, RAM, GPU,
      Roblox, Zox), and the log tail. No username or file paths appear.
- [ ] Test → **Copy bundle** produces the same bundle with the same device
      section as Logs → **Copy diagnostics**.
- [ ] Logs → **Copy all** copies only the lines shown by the active filter.
- [ ] Logs → **Clear log** asks for confirmation, empties the view and today's
      file, and new log lines keep appearing afterwards.

## 4. Flags, presets, offsets (with Roblox running, scratch account)

- [ ] Fresh install with no offset cache: Offsets page shows the freshness
      banner if the table is missing or stale for the installed client.
- [ ] **Update Offsets** fetches a table; the banner disappears when the table
      matches the installed client build.
- [ ] Inject a harmless known flag (e.g. `DFIntConnectionMTUSize`): row goes
      OK, the value sticks in-game, **Undo** restores the original bytes, and
      the re-assert sweeper does not re-apply it afterwards.
- [ ] Re-inject after editing one flag value: Undo still restores the game's
      original bytes for every flag from the earlier run.
- [ ] Edit a string flag: Verify reports it OK while the live string equals the
      written value and Reverted once the game changes it (including a longer
      string that merely starts with your value).
- [ ] Save a preset, load it with Replace and with Merge, delete it.
- [ ] Export a preset, import it as new (name collision gets ` (2)`), confirm
      import never overwrites an existing preset.
- [ ] Blacklist a flag: it is skipped on inject with a visible reason; clearing
      the blacklist makes it injectable again.

## 5. Installer and updater

- [ ] Run `Zox-Setup.zip` → `Zox-Setup.exe` on a clean profile: installs,
      creates shortcuts and an Apps & Features entry, launches.
- [ ] Run the installed uninstaller with default "keep my data": app removed,
      `%LOCALAPPDATA%\Zox` data kept. Reinstall works.
- [ ] Run uninstall with "remove everything": data gone.
- [ ] `Zox-Setup.exe --install` completes headless and writes
      `setup-result.txt`; `--uninstall` removes the app headless.
- [ ] Updates page finds a newer release when one exists and reports the
      current version correctly when not.

## 6. Tweaks (use a VM or note every change)

- [ ] Applying a single tweak reports the state Windows reads back.
- [ ] Undo restores the previous value (or deletes the value when Windows'
      default is its absence).
- [ ] Toggling a category pack switches its member rows and the pack shows
      partial when only some members are on.
