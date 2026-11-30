# Zox

**A Windows launcher and FastFlag manager for Roblox.**

[![Latest release](https://img.shields.io/github/v/release/Tcpzox/Zox?sort=semver)](https://github.com/Tcpzox/Zox/releases/latest)
[![License: source-available](https://img.shields.io/badge/license-source--available-lightgrey.svg)](LICENSE)
![Platform: Windows x64](https://img.shields.io/badge/platform-Windows%20x64-555)
[Official Youtube](https://www.youtube.com/@tcpzox) This Github is the only and official Download Page.

Zox finds the Roblox installs already on your PC, gives you a real editor for
FastFlags, and injects them into the running client. It ships as a launcher hub,
a full manager window, and a small background window that stays out of the way
while you play.


![Zox — Your Flags. Your Rules](docs/screenshots/hero.jpg)

## What it does

- **Launcher hub** — finds the Roblox installs on your machine, whether the
official client or one laid down by another launcher, remembers which one you
picked, and launches the newest one.
- **Flag Manager** — edit, tick, inject, undo and verify FastFlags with a live
  per-flag status, plus a blacklist for flags you never want written.
- **Fast Flags** — search the community FFlag tracker (23k+ flags) and add the
  ones you want, or type a flag name and value yourself.
- **Presets** — save a flag list under a name and load it back as replace or
  merge. One-time import from a Python injector is included.
- **Offsets** — import or fetch offset tables, with fuzzy resolution so a Roblox
  rebuild does not break every flag at once.
- **Auto-inject** — a background watcher writes your flags the moment Roblox
  starts, and the re-assert sweeper keeps them applied.
- **Tweaks** — a small set of reversible Windows tweaks, each with its own undo.
- **Logs and Device** — a live log view and a privacy-safe machine report you can
  paste into a support thread.
- **Updates** — checks GitHub once at launch and installs a newer release in
  place, or leaves it to a single **Update to X** press.

### Screenshots

| Launcher hub | Overview |
|---|---|
| <img src="docs/screenshots/launcher.png" alt="Zox launcher hub"> | <img src="docs/screenshots/overview.png" alt="Overview page"> |

| Flag Manager | Settings |
|---|---|
| <img src="docs/screenshots/flag-manager.png" alt="Flag Manager"> | <img src="docs/screenshots/settings.png" alt="Settings"> |

| Tweaks | Mini mode |
|---|---|
| <img src="docs/screenshots/tweaks.png" alt="Tweaks"> | <img src="docs/screenshots/mini-mode.png" alt="Mini mode"> |

## Download

Grab the newest build from the [**Releases**](https://github.com/Tcpzox/Zox/releases/latest)
page. All three files are the same app — pick one:

| File | Size | Needs .NET? | Use it when |
|---|---|---|---|
| `Zox-Setup.exe` | ~13 MB | no | You just want it installed. One file, carries the app, adds Start Menu and desktop shortcuts and an uninstall entry. |
| `Zox.exe` | ~8 MB | .NET 8 Desktop Runtime (or newer) | You prefer a portable exe with no installer. |
| `Zox-standalone.exe` | ~75 MB | no | Portable, and the target machine has no .NET at all. |

`SHA256SUMS.txt` travels with every release so you can verify what you downloaded:

```powershell
Get-FileHash .\Zox.exe -Algorithm SHA256
```

Windows will ask for administrator rights on launch. Zox needs them to write into
the Roblox process's memory; there is no way to inject without elevation.

## Build from source

Requires Windows, the .NET SDK (10 for `Zox.slnx`, plus the .NET 8 runtime) and
PowerShell 7.

```powershell
git clone https://github.com/Tcpzox/Zox.git
cd Zox
dotnet test Zox.slnx

# framework-dependent app + one-file installer -> dist/
pwsh scripts/release.ps1

# self-contained portable exe -> dist/Zox-standalone.exe
pwsh scripts/release.ps1 -SelfContained -SkipSetup
```

The installer targets .NET Framework 4.8 on purpose: it has to run on a machine
that has no .NET 8 yet, which is the whole job of an installer.

## Releasing

Tag a commit and push the tag. `.github/workflows/release.yml` runs the tests,
builds all three artifacts on a Windows runner, writes `SHA256SUMS.txt`, and
creates the GitHub Release with them attached.

```powershell
git tag v0.1.1
git push origin v0.1.1
```

Artifacts are unsigned; `pwsh scripts/release.ps1 -Sign` adds an Authenticode
signature and `SHA256SUMS.txt` when a certificate is configured through the
`ZOX_SIGN_*` environment variables. No certificate is ever committed.

## Layout

```
src/Zox.App     WPF application (launcher hub, manager shell, pages)
src/Zox.Core    UI-free engine: memory writes, offsets, flags, deployment
installer       one-file installer/uninstaller (net48, embeds the app)
tests           xunit tests for Zox.Core
tools           NavProbe and other developer diagnostics, never shipped
branding        logo assets and the icon generator
docs            screenshots used by this README
```

## Data and privacy

Everything Zox knows lives in `%LOCALAPPDATA%\Zox\` — `settings.json`,
`flags.json`, `blacklist.json`, `presets/`, `cache/` and `logs/`. There is no
account, no telemetry and no analytics. The only network calls are Roblox's own
CDN (install/update), the offset tables, the community FFlag tracker, and
GitHub's public releases API for the Updates page.

## Status

Early days — this is `0.1.x`. The engine is unit-tested and has been verified
against a real Roblox client; some manager flows have been built and tested at
the Core level but not yet walked end to end by a person. See
[`RELEASE_NOTES.md`](RELEASE_NOTES.md) for what is proven and what is not.

## License

**Source-available, not open source.** [Read the full terms](LICENSE).

You may read the code, learn from it, and build and run Zox for your own
personal use. You may **not** copy it into another project, redistribute or
rebrand it, sell it or build a paid product on it, de-obfuscate or reverse
engineer a release binary, or feed the code to an AI tool to reconstruct it.

Anything you build that is derived from Zox must carry credit:

> Built on Zox by Tcpzox — https://github.com/Tcpzox/Zox

Want to do something these terms do not allow? Open an issue and ask.

Parts of the engine are MIT-licensed ports; their notices are in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Disclaimer

Zox is **not affiliated with, endorsed by or supported by Roblox Corporation**.

It modifies the running Roblox client by writing FastFlags into its memory.
That is a client modification and may be treated as a violation of the
[Roblox Terms of Use](https://en.help.roblox.com/hc/en-us/articles/115004647846).
Roblox can change its client at any time, which can break injection or make a
value behave differently than expected. **Use it at your own risk, on your own
account.** Zox's author accepts no liability for banned accounts, lost data or any
other damage — see the license.
