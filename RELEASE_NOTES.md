# Zox — release notes

Zox is a Windows launcher and FastFlag manager for Roblox. It finds your
existing Roblox install, lets you edit the game's FastFlags, and injects them
into the running client by writing to its memory.

Not affiliated with Roblox Corporation.

---


## 0.1.15 - Unfair batch: triggerbot, ESP extras, network controls, presets and Quick Launch

Everything saves immediately and reads live. Launch profiles, click teleport
and an overlay HUD are not in this build.

**Combat.**
- **Triggerbot** (F2, hold or toggle): clicks the left mouse button when
  another player is inside a small circle around the cursor. Reuses the
  aimbot's external player read and projection, clicks through `SendInput`
  with a 50-1000 ms cooldown (120 ms default) and a 0-100 px radius (6 px
  default). Polls at 50 Hz when nobody is under the cursor so idle CPU stays
  flat.
- **Target filters**: comma-separated name fragments to ignore and a maximum
  distance in studs, shared by the aimbot and triggerbot. Bound count and
  token length are capped, and the parsed list is cached by the raw setting.
- **Priority target**: the player list overlay marks one player; aimbot and
  triggerbot prefer that player while they are visible and in range. Clears
  when the player leaves or ESP turns off.

**ESP.**
- Tracer origin toggle: bottom or centre of the client.
- Colour rule: accent, white, by health or by distance (unknown values fall
  back to accent).
- Corner **radar** with a 50-500 stud range (default 150), rotated by camera
  yaw, dots clamped to the edge, same colour rule as the boxes.
- **Object labels**: workspace parts matching a comma-separated name filter,
  nearest 64 only. The tree walk runs at most every 1.5 s, stops at 700 nodes
  and caches at most 400 candidates; an empty filter skips the walk entirely.
- **Player list**: a clickable, no-activate panel beside the client showing
  the 12 nearest players with distance and health. Clicking a row sets the
  priority target; clicking it again clears it. It shares the single ESP
  frame, so it costs no extra memory reads.
- Team check is not included - the active offset table has no reliable team
  reference.

**Network.**
- **Character desync** now has a hotkey (F4 default) with hold/toggle mode.
  With no key bound, armed means holding immediately, same as before.
- **Fake lag**: delays every outbound Roblox UDP datagram by 50-500 ms
  (default 150) through the same WinDivert engine and reinjects in order.
  Hotkey F3, separate hold/toggle mode. Uses one 1024-slot ring over two
  fixed unmanaged blocks (about 2 MiB) allocated on start and freed on stop;
  no per-packet allocation while active. Both WinDivert features need an
  elevated Zox and a running Roblox session.
- **Server hop / rejoin**: the new **Launch** sidebar page lists a place's
  public servers (ping, players, fps) from the public games API and opens the
  chosen server through `roblox://experiences/start?...&gameInstanceId=...`.
  No cookie or ticket is touched. Private-server links and codes are accepted
  in favourites.
- **Auto-rejoin**: follows the newest Roblox player log incrementally (one
  small read every 1.5 s), detects a disconnect while Roblox is still open,
  waits 1-30 s (default 3 s) and reopens the last good place + job through
  the deep link, once per disconnect.

**Utility.**
- **Auto-AFK**: nudges the mouse two pixels and back every 30-3600 s
  (default 300 s) while Roblox is the foreground window. No clicks and no
  memory access. If Roblox is not focused when the interval expires it waits
  and nudges on the first focused tick.
- **Quick Launch**: pinned favourites in
  `%LOCALAPPDATA%\Zox\launch\favourites.json` (place ID, game link, or
  private-server link + code), a current-session card with Rejoin, and the
  server browser.
- **Unfair presets**: save the current Unfair switches under a name and
  optionally bind it to a place ID or game link; auto-apply applies that
  preset once when the log reports the bound place joined. The preset stores
  an explicit whitelist of Unfair settings only
  (`%LOCALAPPDATA%\Zox\unfair-presets.json`).
- **Per-feature hotkeys and conflict check**: bind a key to flip ESP, FOV,
  Fullbright, Noclip, Fly, Walk speed, Jump power, Infinite jump or Hitbox
  expander while Roblox is focused. One `HotkeyCatalog` registry backs the
  rows, the poller and the conflict check on the Unfair page, which reports
  duplicate bindings and keys Roblox games commonly use (WASD, Space, Shift,
  Ctrl, Tab, E/Q/R/F/G, V/B/C/M and the mouse buttons). No optional keys are
  bound by default.

**Memory.** New background threads park at 250-500 ms when idle, the
triggerbot throttles empty polls to 50 Hz, the ESP object scan is cached and
bounded, and the shared ESP frame feeds both overlay windows. Character
desync and fake lag share one WinDivert handle.

**Verification.** 1167 tests (1157 pass, 10 live skipped), `UiSmoke` and
`NavProbe` pass. Live desync and fake lag need an elevated Zox with Roblox
running and were not exercised here.

---

## 0.1.14 - Device tab folded into diagnostics, lighter background use

**Device tab removed.** The device report (Windows, CPU, RAM, GPU, Roblox
client) was already carried by the support bundle, so the sidebar no longer
has a separate Device page. It is copied from **Logs -> Copy diagnostics** or
**Test -> Copy bundle**; the bundle keeps its existing privacy rule (no
usernames, paths, serials or network identifiers).

**Background work trimmed.**

- One shared Roblox process snapshot for every poller (watcher, cheat worker,
  flag proxy, pages) with a 450 ms cache instead of each caller enumerating
  afresh.
- The cheat worker parks on a wake event when every memory feature is off
  (one wake a second instead of ten, instant on settings or Roblox changes).
- Freeze, lag-switch and panic hotkey pollers idle slower when disabled or
  unbound; panic no longer runs at Highest thread priority.
- Presence stretches to a 60 s clock while Discord presence is off, the flag
  proxy watchdog runs every 15 s instead of 3 s, and background-mode trimming
  runs every 10 s instead of 3 s.
- Losing focus to another Zox window (or when background mode is already
  trimming) no longer triggers a redundant working-set trim.

**Also in this build:** the 0.1.14 tree includes the new Test tab (health
check, live write-method test, injection doctor), panic Restore Everything key,
indirect syscall + adaptive Auto chain, pre-inject diff preview, and the
"Support with ad" link with its 24-hour timer.

---

## 0.1.13 - Roblox client reinstall fixed, VirusTotal scans on releases

**Reinstalling or installing a Roblox build now produces a client that starts,
and Windows knows about it.** The 0.1.12 downloader left out two things the
official installer writes, so the client exited with code 1 and no log line —
Roblox looked "not installed" — and roblox.com links still pointed at the old
folder.

- Zox now writes `AppSettings.xml` beside `RobloxPlayerBeta.exe`, the file the
  client resolves its content folder from. Without it the client refuses to
  launch.
- Files download into a staging folder under `Downloads` and are moved into
  `Versions\<guid>` only after `RobloxPlayerBeta.exe` is present. Repairing the
  same version moves the old folder aside and restores it if the move fails;
  old versions are deleted only after the new one is complete.
- Installing registers the client per user the way the official bootstrapper
  does: the `roblox-player` and `roblox` protocol handlers, the Environments
  entry, the Capabilities block and the Apps & Features entry now point at the
  installed version.
- A folder with the executable but no `AppSettings.xml` no longer counts as an
  installed version, so the scanner cannot pick a half-installed client.

**VirusTotal scans on every release.** The release workflow sends `Zox.exe`,
`Zox-standalone.exe`, `Zox-Setup.zip` and the `Zox-Setup.exe` installer inside
the zip to VirusTotal and appends the report links to the release notes, and
the latest `Zox-Setup.exe` report is linked from the repository's Deployments
section. Needs the `VT_API_KEY` repository secret; without it the scan is
skipped.

---

## 0.1.12 - Installer uninstall fixed, client repair and downgrade picker, fresh offsets

**Uninstalling removes the app again, and reinstalling works from the installed
copy.** The setup now puts a copy of itself beside the app in
`%LOCALAPPDATA%\Zox\app\setup\` and the Start Menu shortcut plus the Apps & Features
entry point at that copy. Uninstalling from it removes the app folder, the
shortcuts and the registry entry, then deletes the install folder after the
window closes. Running the original installer after an install says "already
installed. Shortcuts refreshed." instead of failing or half-copying over a
running exe. Your settings, flags and presets are kept unless you choose
"remove everything".

**Settings → Roblox → Client: Reinstall latest, or install an older build.**
"Reinstall latest" downloads the current production WindowsPlayer web client
from Roblox's CDN — the same client roblox.com installs, not the Microsoft
Store app — replaces the client in the selected folder and deletes the other
versions there. "Install an older build" lists the last 7 WindowsPlayer
releases (`DeployHistory.txt` joined with the setup-rbxcdn version map) and
requires you to confirm that Roblox can ban accounts using downgraded clients
before anything downloads. Both refuse to run while Roblox is open.

**Install Roblox from the hub when no client is found.** The launcher hub now
shows an "Install Roblox" button when the scan finds no install; it opens
Settings → Roblox at the Reinstall Roblox row.

**Offset freshness is visible and recovers itself.** The Offsets page and the
Unfair page show a banner whenever the active struct offset table was not
built for the installed Roblox client, with a Dump locally button that scans
the running client. When Roblox is running and no online table passes the live
check after a Roblox update, Zox now dumps the table from the running client
automatically instead of leaving the memory tools dead until you find the
button. Verified dump keys are still shared to the community offsets board.

**Preset export and import.** Each saved preset has an Export button that
writes a `.zoxpreset` file (plain `{"Flag": "value"}` JSON, readable by Zox and
the old Python injector). "Import preset" in the Presets header loads such a
file as a new preset; it never overwrites — a taken name gets " (2)", " (3)"…
appended.

**Signing status documented.** `docs/signing.md` covers the zero-cost code
signing routes (SignPath Foundation for open source, Certum Open Source Code
Signing) and exactly how the release workflow consumes the certificate once
issued. Builds stay unsigned until one is granted; `SHA256SUMS.txt` and the
GitHub build attestation remain on every release.

---

## 0.1.11 - Installer travels beside the app, no embedded or downloaded payload

**Antivirus false positives fixed.** `Zox-Setup.exe` no longer hides a copy
of `Zox.exe` inside itself and no longer downloads one. Both were dropper
shapes antivirus engines flag:

- 0.1.9 and earlier embedded the app as a managed resource, which Defender
  detected as `Trojan:...![MSILRES:Zox.payload.exe]`;
- 0.1.10 replaced that with a downloader that fetched `Zox.exe` from GitHub,
  wrote it to `%LOCALAPPDATA%\Zox\app` and launched it, which is the same
  download-and-execute pattern Chrome Safe Browsing and Defender block.

The download is now `Zox-Setup.zip`. It carries `Zox-Setup.exe` beside the
exact `Zox.exe` the release publishes, and the installer only copies that
sidecar file into `%LOCALAPPDATA%\Zox\app`. There is no network code, no
embedded executable and no downloaded executable in the installer.

**The installer no longer downloads and silently runs Microsoft's .NET
installer.** When the .NET Desktop Runtime is missing, Get .NET 8 opens the
official Microsoft download page in the browser and Recheck picks the install
up afterwards. Downloading an exe and running it `/quiet` was another
download-and-execute sequence in an unsigned installer.

**WPF-UI is a normal DLL again.** `Wpf.Ui.dll` travels beside
`Zox-Setup.exe` in the zip instead of being embedded in the exe and loaded
with `Assembly.Load(byte[])`. The installer also gets an explicit manifest
(`asInvoker`, Windows 10/11, per-monitor DPI) and the release version flows
into its metadata.

**Unsigned until certificate secrets are configured.** The release workflow
signs `Zox.exe`, `Zox-standalone.exe` and `Zox-Setup.exe` automatically when
`ZOX_SIGN_CERT_BASE64` and `ZOX_SIGN_CERT_PASSWORD` are set. Without a
certificate Windows still shows the unknown-publisher SmartScreen prompt; the
installer no longer gives antivirus or browser scanners a malformed
executable to flag.

---

## 0.1.10 — Signed release and installer security fixes

**Signed builds.** The release pipeline now Authenticode signs the app, the
standalone exe and the installer once the signing certificate is added to the
repository secrets. This build is unsigned until then. Signing helps Windows
show the publisher and reduces antivirus false positives.

**Installer downloads the app.** `Zox-Setup.exe` no longer carries a copy of
`Zox.exe` inside it. It downloads `Zox.exe` from this version's GitHub release
and checks its SHA-256 against `SHA256SUMS.txt` in the same release before it
installs the file. An app hidden inside another exe and written to disk looked
like a dropper to antivirus, and it caused the Trojan warning. The install now
needs an internet connection, and the installer says so.

**Installer ignores extra DLLs.** The installer only loads its embedded WPF-UI
copy. A DLL dropped beside the installer is no longer loaded.

**Installer no longer unpacks to a staging folder.** The app is written
directly to `%LOCALAPPDATA%\Zox\app`, where it runs from. The old
`%LOCALAPPDATA%\Zox-Setup` staging copy is gone and is cleaned up on install.

**Build provenance.** Every release file gets a signed GitHub attestation, so
users can check that it was built by the release workflow from this repository.

---

## 0.1.9 — ESP and aimbot fixes, and normal Roblox UI

### ESP

**No more giant rectangles.** Boxes are now built from the head and feet of the
character plus its proportions, instead of the union of every part corner. A
corner near the camera plane used to project thousands of pixels off screen and
stretch the box across the whole screen.

**Box size fix.** The box corners were passed to the overlay as if they were its
width and height, so every box stretched far past its player. The overlay now
gets the real width and height.

**Stable boxes while players move.** Parts that are cut by the camera plane or
far from the character are skipped, so boxes stay on the player and stop jumping.
Chams skip parts that are cut by the camera plane.

### Dump

**Dump locally works again.** The dump could pick a random pointer inside a
part as its Primitive, and then failed to verify Primitive.Rotation and Size.
It now prefers the table's Primitive offsets, checks that the candidate has a
real CFrame before it is accepted, and keeps the table's Size and Rotation
when they still read as valid values.

### Aimbot

**No more jitter.** The aim now sends one correction per camera frame instead of
several per frame. The old loop sent the same move 3–4 times before the game
applied it, overshot the target and bounced back and forth.

**Calibration is kept.** Losing the target inside the FOV circle no longer
re-runs the sensitivity probe and jerks the view. The gain is measured once per
session and kept across presses.

### Injection

**Normal Roblox UI.** Two known-bad flag writes are skipped: the SignalR retry
time flag (a wrong offset in the downloaded table made the whole Roblox UI about
3x larger) and the TaskScheduler max jobs flag (it crashed the client on join).

**Better offset recovery.** A fetched struct table is checked against the running
client before it is used. If no online table passes, Zox tries a local dump.

### Unfair

**Fly.** New Fly switch: WASD moves, Space goes up, Ctrl goes down, and the
character hovers when no key is pressed.

### Fixes

- Noclip, walk speed and jump power find the local character more reliably.
- Walk speed and jump power are re-applied every 150 ms instead of 250 ms.
- The Offsets page shows clearer messages when a table cannot be verified.


---


## 0.1.8 — local offset dumps, feature search and a steadier injector

### Offsets tab

**A new Offsets page.** It holds both tables Zox uses: flag offsets for
injection and struct offsets for the Unfair tools. Each has an **Update** button.

**Dump struct offsets locally.** Scan the running Roblox client for the struct
table and save it as this build's cache. A good dump is also shared to the
board automatically, so other Zox users on the same build get it first.

**Dump flag offsets locally.** New **Dump flags** button scans Roblox memory for
the flag names and writes the table for the current build. A good dump is
applied, cached and uploaded to the board automatically. Other users on the same
build download it first on their next offset update — no dump needed.

### Find anything fast

**Search box in the title bar.** Press **Ctrl+K** (or click it) and type a page
or option name, for example "blur", "aimbot", "walk speed", "nvidia" or
"toast". Results open the right page and scroll the option into view, switching
the Settings tab when needed.

### Appearance

**Easier on the eyes.** The whole shell can now sit over your own artwork with a
tint. Surfaces are transparent, the blur is softer by default (8 px, was 20), and
text and cards stay sharp.

**Overlay tint and strength.** Pick a hex tint colour and how strong it is.
Both are saved when you leave the box.

**Reset appearance.** One button puts artwork, opacity, blur, tint and tint
strength back to defaults. Your Pure black / Image choice stays.

### Flags and injection

**Fewer false UNSAFE results.** The write guard no longer reads the next flag's
bytes, accepts large current int values, accepts any finite float, and no
longer blocks strings with non-zero neighbours. Two ticked aliases that point to
the same address with the same value now report OK instead of a collision.

**Reset NVIDIA texture detail.** Settings > Roblox > Texture detail has a
**Default** button next to Apply. It moves the slider to 0 and restores the
driver default.

### Community and logs

**Several saved usernames.** Zox can keep more than one community identity.
Edit and delete use the matching name's token, and **My posts** shows posts from
all saved names.

**Copy diagnostics.** The Logs page has a **Copy diagnostics** button. It copies
the app version, time, client build, both offset table versions and the last 200
shown log lines.

### Fixes

- Settings text boxes commit when focus leaves them, instead of on every key.
- The overlay tint preview saves even when the window closes while the box has
  focus.
- Offsets buttons disable together while an update or dump is running.
- The identity file no longer writes empty legacy fields next to the new list.


---


## 0.1.7 — posting flags without a prefix

### Posting a list is easier

**Bare flag names are fixed for you when you post.** A flag without a Roblox
prefix (for example `RenderTextureTotalBudgetCount`) now gets the right prefix
automatically: `FFlag` for on/off flags, `FInt` for whole numbers, `FFloat`
for decimals and `FString` for text. You do not need to know or type prefixes.

**Pasting is more forgiving.** The Post a list dialog reads plain lines
(`Name=value`, `Name value`, or a bare `FFlagFoo` that means on), JSON with or
without braces, quoted `"FFlagFoo": "true",` lines and comma-separated
objects. Spaces inside a name and a lowercase prefix (`fflagFoo`) are cleaned
up.

**The preview says what changed.** Before you post, the dialog shows notes
such as "added prefix FInt to RenderTextureTotalBudgetCount".

**The board accepts bare names too.** The server adds the same prefix for
older app versions, so a post from 0.1.6 also works.


---


## 0.1.6 — community flags board, a quieter background and a core-parking fix

### Community flags board

**A public board for flag lists.** A new **Community** page sits in the sidebar
between Presets and Listfix. Players post their flag lists, and anyone can use
a live list for free. No account and no email is needed: a person picks a free
username the first time, and this PC keeps a secret token. The owner can reset
a username; the name becomes free, the old token stops working, and old posts
stay, but the next player to claim the name cannot edit them.

**Search, sort and filter.** Search matches title, username or flag name. Sort
by Latest, Most used or Random. Fixed tags are illegal, safe, fps, ping,
random, funny and nice; a filter shows posts that carry every chosen tag. Each
post can have 1 to 4 tags, with at most one risk tag (illegal or safe).

**Vote, report and count uses.** Each username can upvote or downvote a post
once; pressing the same arrow again clears the vote. Anyone with a username
can report a post with a fixed reason and up to 500 characters of detail. A
use is counted once per username when a list is applied.

**Replace or Merge into your list.** Replace swaps your whole list for the
post after a confirmation. Merge adds new flags and asks before it overwrites
a value you already have. A post tagged illegal asks one more time before it is
applied. The app downloads the post's flags fresh before every apply.

**Post, edit and delete your own lists.** A post needs a username, a title (up
to 48 characters), an optional description (up to 200 characters), tags and at
least one flag. Flags come from your flag list, a preset, pasted text or a
file. Flag names must carry a real Roblox prefix, and the dialog says which name
is wrong before anything is sent. Editing keeps the votes and uses of the post.

**Owner tools.** The owner panel appears only when the board accepts the admin
key saved in Settings. It has the report queue (hide, remove or restore a
post), pin and unpin, reserve exact names or prefixes, unreserve, reset a
username and claim a reserved name. System names (`admin`, `owner`, `mod`,
`staff` and others) stay blocked always. The owner can also pin, hide and
remove posts directly from a card.

**Offline cache and a longer wait.** The last board list is kept locally and
shown with a cached note when the board cannot be reached. Board calls now wait
30 seconds, so a slow save is not reported as a timeout after the post already
landed.

**Settings, stream mode, mini mode and tray mode.** A Community board card in
Settings holds the board address and the admin key. Stream mode hides the admin
key behind dots and keeps the stored key. Mini mode has a Community button
beside Open manager. The tray menu has a Community entry that opens the board.

**Board backend.** The board runs on a Cloudflare Worker with a D1 database.
Setup and the live test are in `docs/cloudflare-setup.md` and
`services/community-board/`.

### Background mode and memory

**One background mode for tray, mini mode and a minimized window.** Hidden to
the tray, in mini mode or minimized, Zox now enters the same state: Idle
process priority, Windows Efficiency mode, very low memory priority and a
cheap working-set trim every 3 seconds. Any visible window leaves that state at
once, so clicks are never scheduled last. Before this, only mini mode had the
full set; the tray stayed at Normal priority and its memory climbed back.

**Background artwork is released while hidden.** In image mode the decoded
background is the largest thing the process holds. It is dropped when Zox
hides to the tray or enters mini mode, and loaded again when a window that
shows it opens.

**Lower memory after startup and page changes.** Zox returns spare pages after
the hub paints, after a page navigation settles, and when a window loses focus.
The garbage collector also decommits spare heap. `--start-hidden` starts Zox in
the tray only; it is a diagnostic switch and is ignored when the tray icon is
off.

### Tweaks

**"Keep all CPU cores awake" stays on.** The tweak read its power setting with
`powercfg /query`, which hides core parking (`CPMINCORES`), so the read failed
and the tweak clicked itself back off. It now reads with `powercfg /qh`, which
includes hidden settings, and takes the AC value explicitly.


## 0.1.5 — startup and page changes are fast again

**The four-second freeze on startup is gone.** The mini tray icon uses WinForms,
and the first WinForms use in a process is slow: measured 4.1 s from an empty
method to a finished tray menu, on the UI thread, right after the hub appeared.
The tray now has its own thread and its own message loop, so the window never
waits for it. `Stop` ends that loop with `PostThreadMessage(WM_QUIT)`.

**Slow page changes had a process-priority cause.** Mini mode drops the whole
process to Idle priority, into Windows Efficiency mode and very low memory
priority — correct while the small window is alone with the game, wrong the
moment a real window is on screen. Only the mini window's own close undid it, so
opening Zox from the tray while the mini window was still open ran the manager at
Idle priority: every click scheduled last. `CompactWindow.LeaveBackgroundMode()`
is now called by the hub, the manager and the tray's "Open Zox". The mini
window's 15 s working-set trim also only runs while it is still the background
window, so it cannot page the manager's UI out from under it.

**No more blur effects in the entrance animation.** The entrance animated a real
`BlurEffect` from 12px to 0 on every block, rail row and whole page. A WPF effect
is a software pixel shader over the element's whole subtree, re-run every frame,
and it takes that subtree off ClearType. The animation is now opacity plus a
small rise, and the departure runs at 0.3 of the chosen duration. `NavProbe`
fails if an entrance ever attaches an effect again.

**Install scans no longer block the first frame.** The hub and the manager both
scanned the disk on the UI thread while the window was still painting. Both now
run on a worker thread and fill the picker on the dispatcher.

**The numbers are in the log.** Each launch writes `render: tier N` (2 = hardware
accelerated) and, once the services are up, `memory: working set / private /
managed`. Each page change writes `main: <page> ready N ms, shown M ms` — click to
page object, and click to first painted frame. Measured here: About 49 ms, Logs
63 ms, Overview 102 ms, Unfair 160 ms, FastFlags 249 ms, Settings 550–690 ms.

**Smaller things:** the app icon is embedded in the assembly (the tray no longer
reads it out of the 8 MB exe), the background artwork uses the cheaper Box blur
kernel, and hiding to the tray trims the working set the way mini mode does.

---


## 0.1.4 — flags and features work again after the Roblox update

**The offset sources are getvexor now.** `https://getvexor.fyi/fflags.json` +
`fflags.hpp` replaced every imtheo and NtRead URL, and
`https://getvexor.fyi/offsets.json` replaced the per-build struct URL as the first
source. Live check on `version-70bb79661b974de9`: 15,283 flag names and 498 struct
entries parsed, and the merge reported "using the dump for your client".

**The features were version-locked, and that is fixed.** The struct table was only
fetched from `.../struct/<your build>.json`, so right after a Roblox deploy that
file did not exist and the app kept using the shipped defaults — aimbot, ESP, FOV
and movement all dead until a mirror caught up. getvexor serves the LIVE layout at
an address with no version in it, so a deploy now changes nothing. A cached table
stamped with another build is also used (with a warning in the log) instead of
being thrown away, because a slightly stale table beats no table at all.

**The namespaced JSON is read correctly.** getvexor nests the struct table as
`{ "Offsets": { "Camera": { "Rotation": 192 } } }`. The parser now walks those
namespaces into the same dotted names the app asks for (`Camera.Rotation`), so the
table actually applies instead of parsing to zero entries.


## 0.1.3 — the updater installs, the Flag Manager stops losing your flags, and the offset filter shows the whole table

**Auto-update installs now.** "Downloaded 0.1.2, but could not install it" came from
the swap step: the app renamed the freshly downloaded exe over itself while the old
process still held the file, and an antivirus scan holds a new exe for a moment after
it lands. The download is now staged next to the target as `Zox.exe.new`, retried up to
four times 150 ms apart, and only then renamed into place — and when the swap still
fails the Updates tab says why instead of going quiet. A failed swap puts the previous
build back, so an update can no longer leave you without an app.

**The Flag Manager stopped losing your list.** Saving wrote an empty file over your
flags. `FlagStore`'s shared instance was built from a static field initialised after
the constructor's lock object, so the first touch locked a null, threw, and the load
handed back an empty list — which the next save then persisted. It is a `Lazy<FlagStore>`
now, and a load that failed refuses to overwrite the file on disk. Startup logs
`flags: N from <path>`, so if it ever comes back it is one line away.

**"Only flags with offsets" now lists the table injection actually uses.** The switch
used to intersect the Roblox tracker's names with the offset table, and the two spell
flags differently — the table drops the prefix (`Voxel` where the tracker says
`FFlagVoxel`) — so a 15.6k-entry table offered about 6.6k flags. The list is now every
name in the merged table, keeping the tracker's value and spelling where it has them:
about 15.6k names on the same data. Names only the table has start at `true`, and a
wrong type guess is refused by the write guard instead of being written.


## 0.1.2 — the Unfair tab goes external: mouse aim, ESP, camera FOV, movement and the lag switch

**The offsets you get are Zox's own.** Flag addresses and the per-build struct
layout now come from tables Zox publishes for the exact Roblox build you are
running, and each one is checked against that client before it is served: the
wrong build, a half-downloaded file, or a table missing a layout the app cannot
start without is refused instead of shipped. It has its own entry in the
Settings source list, it is tried first for the struct layout, and About links
to it. On a brand-new Roblox build the other sources are still tried, so an
update never leaves you with nothing.

**The aimbot aims with the mouse now.** The old build turned the camera by writing its
rotation matrix: exact, but the engine owns that object and is free to rebuild it from
its own state, so on a build where it does the aim quietly does nothing. Zox now produces
the input a person produces — a relative mouse move through `SendInput` — which needs no
memory write at all. The one thing a mouse move lacks is units: "turn 12 degrees" means
nothing to `SendInput`, and counts-per-degree depend on the game's sensitivity and your
DPI. So Zox measures it: a known 40-count nudge, the camera's yaw read before and after,
the ratio kept; the same for pitch. That takes two ticks when the key is pressed, is
never saved, and is re-measured on the next press, so changing sensitivity just works.
Smoothing, prediction and the target part all behave exactly as before. The aim only runs
while Roblox has focus, because injected input goes to the focused window and would
otherwise drag your cursor across Zox's own UI.

**Zox now follows the game, not the app window.** `Launch` starts Roblox with `--app`, and
that desktop app is `RobloxPlayerBeta` — the same executable as the game, with a real camera
and a Players list. Joining a place starts a second, newer `RobloxPlayerBeta` for the game.
Zox used to attach to whichever came first, i.e. the app shell: the FOV went into a camera
nobody was looking through, and the ESP and aim saw `1 Player(s), 0 with a model` while the
game ran fine one process over. It now attaches to the newest client and moves over when a
newer one appears, logging the switch and the pid it is following.

**Flags without memory, and no proxy.** The local HTTPS proxy is gone: the client
completes the handshake and then rejects a locally signed certificate (its own log says
`TlsVerificationFail`), so hijacking the settings host could only stop Roblox from
launching. The switch now writes the two files the client reads before it starts —
`ClientSettings\ClientAppSettings.json` and its flag cache — and puts the previous launch
file back when switched off. No administrator, no hosts file, no certificate, and nothing
that can fail a launch.

**The process exits when you close it.** The hub was not the last window: the ESP overlay
is a window too, hidden but open, so WPF's "shut down on last window close" never fired and
every relaunch stacked another process. Zox now tracks every window it opens and shuts
down - worker, proxy, cleanup - when the last one a person can see closes. Proven: closing
the single visible window logs `worker stopped`, `flag proxy: stopped`, `cleanup complete`
and the process is gone in under two seconds.

**Aimbot, on the Unfair tab.** While its hotkey is held (or toggled), Zox reads the
client's own tree — DataModel → Workspace → Players → each character — and turns the
view onto the target with a measured relative mouse move, so the aim is input the game
itself receives. Pick the part to aim at, the pixel circle around the cursor, smoothing from
instant to 20, one-frame velocity prediction, and a hard lock that keeps the chosen
player until you press the key again.

**ESP.** A transparent, click-through overlay laid over the Roblox client draws a box
per player with name, health bar, distance, skeleton, optional tracer lines and
optional silhouettes, fading out with distance. It never touches the game's rendering,
so turning it off leaves nothing behind.

**Camera FOV override.** One write, in radians, clamped to the range the engine accepts —
and the original value is put back when you switch it off.

**Harder writes.** Writes now try `NtWriteVirtualMemory` before `WriteProcessMemory`,
and the protection fallback always puts the page's protection back, even when the write
fails.

**What is NOT verified:** the ESP and the aim still need a spawned character to do
anything. The struct offsets are one build's layout and are re-fetched per build; a dump
that reports no camera CFrame is fine, because the camera's frame is resolved from the
object itself at runtime. The aim's conversion is tested against a simulated camera; it
has not yet been seen pulling a crosshair onto a player in a real game. Treat this build
as "built and reviewed".


## 0.1.1 — choose the export shape, and a Listfix tab for the crashing flag

**Export asks for a file shape now, not just a scope.** The same dialog offers
**Zox JSON** — the array of name, value and type Zox already wrote — or **Name
to value**, the terse `{ "FFlagFoo": "true" }` object most trackers and
ClientSettings files use. Both shapes are read straight back by Zox's importer;
the object form simply re-infers the types from the flag names on the way in.
The object form gets its own `-simple.json` file name, so choosing it cannot
silently overwrite the typed export from the same list.

**The new Listfix tab finds which flag is breaking the game.** It takes your
current list and splits it into consecutive parts — 10 flags each by default,
any size you type. Paginate through the parts, then **Inject this part** writes
only that part through the normal injection engine, so a crash points inside
it. Each part can be marked **Passed** or **Crashed** (or cleared), and the
verdict appears in the page's jump list. Marks are stored per flag in
`listfix.json`, not per part number: change the part size, edit the list or
come back tomorrow and they still point at the same flags. Blacklisted flags
are left out of the split, since they are never written and cannot be the
cause.

**Bugs found while checking the app end to end are fixed too.** A value typed
in the Flag Manager is now written to `flags.json` when the box loses focus or
Enter injects it, and the shell's Save writes that same shared list instead of
re-reading the old file — so Save, quitting or an import can no longer discard
the edit. After Roblox restarts, the engine notices that every "OK" belongs to
the dead process and re-queues the flags, so Inject and auto-inject actually
write into the new client instead of reporting nothing to do. The shell's Save
also flushes a Settings change made in the half second before the click,
Listfix no longer leaves "Injecting…" on screen after a failed run, and the
Logs page stops following the tail while you are scrolled up reading history.
A type pass found two prefix bugs: float flags (`FFloat`/`DFFloat`/`SFFloat`)
were not recognised by the name parser, and log flags (`FLog`/`DFLog`/`SFLog`)
were treated as text instead of booleans. Both now resolve to the right width
before any write. Verify also names what it read (`value differs — currently
250`) instead of only saying the value changed.

---

## Unreleased — Tweaks as one switch per category, plus three latency toggles

**The four Windows performance categories are now one switch each.** The
Tweaks page has five category switches; four of them change
Windows, and each is now a single toggle — **Frame rate
optimizations**, **Latency reduction**, **Process count off-load** and **GPU
performance profile**. Its custom power plan is deliberately untouched, and no
power-plan entry is part of a pack.

A pack is not a second catalog. It is a list of IDs pointing at the same
reviewed rows further down the page, so switching it on writes exactly what
those rows write, and the switch shows what Windows says about all of them. A
pack that is half applied says "3 of 7 on" rather than claiming either state,
and if Windows refuses one member the result names it instead of reporting
success.

**Three usable latency tweaks are on the Tweaks page.** **Instant window
focus** (`ForegroundLockTimeout`), **Reduced NTFS bookkeeping** (last-access
timestamps and legacy 8.3 names) and **DNS resolver cache tuning** each get a
switch with its registry evidence underneath, alongside everything else.
Routing is not here: it needs its own relay fleet, an account and
a signed relay ticket, so Zox does not pretend to offer it.

Sticky keys and Cortana entries are skipped because the performance pack
already sets them; the Nagle/network-throttling "booster" stays out because
those are the banned folklore keys, and the service-disabling entries are not
reversible registry values.

**The catalog is 46 entries** (42 individual tweaks and 4 packs). The batch of
3 new tweaks is in the usual shape: HKCU unless the value genuinely is
machine-wide, the stock value or a delete as the undo, and every new HKLM name
added to the machine-wide allowlist by hand. One read-back detail came out of
running them on a real machine: NTFS's `0x80000001` — Windows' "user managed,
disabled" form — now counts as ON instead of reading "half applied" on an
install that already had last-access updates off.

---

## Unreleased — a bigger Tweaks catalog, and a performance flag pack

**Tweaks went from 20 to 39, all backed by real, reversible Windows state.**
The new rows cover:
power-plan and power-setting toggles (core parking, minimum processor state, USB
selective suspend, disk sleep, global timer resolution, fast startup, power
throttling, GPU scheduling), plus latency and background-noise entries
(instant menus, keyboard repeat delay, widgets, startup delay, telemetry policy,
error reporting, background apps, fullscreen optimisations). Every row still
shows what Windows actually says, and turning it off restores the Windows
default — for a value that did not ship by default, that means deleting it.

**Power toggles read back properly now.** The old power-plan row was a command
with an undo, so it always showed OFF after a re-read even while the
high-performance plan was active. Power plan and power setting rows are read
with `powercfg` and show the exact setting or plan Windows reports.

**A filter box.** With 39 rows across eight categories, typing three letters
beats scrolling; the page reports "x of 39 tweaks shown".

**Presets gained the Performance pack.** 17 flags from a verified
low-graphics allowlist, merged (never replacing) into your flag list after a
confirmation that names the overwrite. It is explicitly a LOW-GRAPHICS pack:
texture detail, grass, CSG level-of-detail and MSAA are turned down to buy
frame time, so the card says that rather than promising free FPS.

**What was deliberately not ported.** Other tweak lists also carry
Win32PrioritySeparation, NetworkThrottlingIndex, SystemResponsiveness,
TcpAckFrequency, service-disabling packs and security-weakening entries. Zox's
catalog has a written ban on the folklore keys and a machine-wide allowlist;
those stay out. Routing is not here either: it depends on a
relay fleet, account auth and signed tickets, which cannot be reproduced from a
client repository. The client-side latency tweaks and flag allowlist are what
is portable here.

**Fastflag manager.** FPS uncapping, priority, presets (merge/replace),
python-injector import and the flag editor were already in Zox. A read-only
lock on the FPS settings file is deliberately not taken: Zox supports changing
the cap at any time, and a locked file would make that switch lie.

---

## Unreleased — mini mode you can reach, a Device tab, real memory numbers

**Mini mode is reachable from everywhere, not just a launch.** A **Mini mode**
button now sits in the manager's bottom bar (next to Save and Close), so the
shell can hand off to the light window at any moment; the hub gained a
**Quick inject** link that writes the saved flags into the Roblox that is
ALREADY running — the case where the game was opened before Zox — and hands
off to mini mode on success. Every path that ends "the game is running, Zox is
just keeping watch" now ends in the compact window.

**Mini mode's memory, honestly.** Why did it sit at ~70 MB where
the old build sat at ~50, and asked for "under 1 MB". Two real causes were
found and fixed, and one expectation needs correcting:

* the decoded **skin bitmap** is a static full frame (8–33 MB depending on
  resolution) held for the whole process life even with no window showing it —
  mini mode now **releases** it on handoff and the manager re-loads it when
  opened again;
* the process was still carrying the working set of everything it had ever
  touched — mini mode now **compacts the heap and calls
  SetProcessWorkingSetSize(-1,-1)** after layout settles, which is the
  documented way a background process hands spare pages back to Windows.

Under 1 MB is not achievable for a .NET 8 WPF process — the runtime + WPF
baseline alone is tens of MB, and the injection engine, watcher and log bus
have to live somewhere. What the trim achieves is the floor a WPF process can
honestly sit at (Task Manager's number drops to that floor instead of the
"everything decoded once" peak). The engine work itself happens on Roblox's
memory, not Zox's, and the watcher sleeps most of the time.

**A Device tab.** New sidebar page showing the machine as you would DESCRIBE
it: Windows edition + feature update + build, CPU, total RAM, real GPUs, the
scanned Roblox client and its build, and the Zox version. **Copy report** puts
a plain-text summary on the clipboard to paste into a support thread — with
the sensitive stuff DELIBERATELY absent: no usernames, no file paths, no
serials, no MAC addresses, no accounts. Reads happen on demand, in the
background, only while the page is open.

---


## Unreleased — the light background window, quick-inject, a Logs tab

**Zox now gets out of the way when Roblox starts.** Pressing Launch (or Save
and Launch) hands the screen to a new COMPACT background window — the Zox
wordmark, the line "leave this window open in the background — Zox keeps
managing flags and re-injects when Roblox starts", a live status dot, and one
Settings button. This is the low-end-machine ask: the full manager
shell (navigation, flag grid, skin, Mica backdrop) is real work on a weak
machine, and the game should get that budget instead. Management itself never
lived in a window — the watcher, auto-inject, the re-assert sweeper and the
priority applier are process-wide — so nothing changes except what is drawn.
The compact window carries no DataGrid, no NavigationView, no skin image and
no backdrop effect, so its footprint is a fraction of the manager's. Opening
Settings from it brings the manager back; closing the compact window is
exiting Zox (it is the last window, and it says so).

**The close button closes.** WPF-UI 3.0.5's TitleBar closes a window it
captured when ITS own Loaded ran — in Zox that is the launcher hub, which is
already gone by the time the manager is up, so the manager's caption Close
called Close() on a dead window and nothing happened (verified against the
library's IL: `CloseWindow` reads `_currentWindow`, captured in `OnLoaded`,
and only `ForceShutdown` would have bypassed it). Zox now handles the
TitleBar's `CloseClicked` event itself and closes its own window by name,
which the template button raises BEFORE the library's stale call. Same fix in
the compact window, which sits at the end of a longer hub → manager → compact
handoff chain and would have inherited the same bug.

**Quick-inject without ticking.** Double-click a row — or press Enter while its
value box is focused — and THAT one flag writes into the running client
immediately, without tick-selecting anything. This gesture deliberately
overrides the ticks:
the Inject button still injects what is ticked, but the gesture's meaning is
"this flag, now". Enter is handled on the PREVIEW tunnel because a TextBox
eats plain Enter before it bubbles; Escape stays free.

**Row icons behave one at a time.** Both per-row icons (copy, remove) rest
white, there is an 8px gap between them so the cursor cannot jump from one
glyph straight onto its neighbour, and hovering one lights only that one —
the hover trigger is each button's own `IsMouseOver` on its own border, not
the row. (The theme styles already did this; what the screenshots showed was
the pair sitting close enough that a hover on the gap lit both. The gap is
the fix, and the action column widened to fit it.)

**A Logs tab.** New sidebar page: what Zox has been doing, live — it follows
the process's log bus as lines arrive and falls back to today's log file
(`%LOCALAPPDATA%\Zox\logs\`) right after a restart. A filter narrows it:
**All**, **Flag injection** (the fastflags / auto-inject / watcher / offsets /
sweeper / launch lines), **Errors** (errors and warnings), or **Debug**.
The filter is the same setting shown on the Settings page's new LOGS section —
change it in either place and both agree, because it is one stored value.
Copy all hands the shown lines to the clipboard for a bug report; Open folder
shows the raw files. The box caps itself so a chatty sweeper cannot grow a
million-character text buffer, and it only follows the tail when you are
already at the bottom.

**Five new tweaks.** Multimedia timer resolution (reversible, reverts to
Windows' own 10 ms), disable suggested apps and tips, disable advertising ID,
stop Narrator quick-start, and "always show icons, never thumbnails" for
snappier Explorer folders on low-end machines. All reversible registry values
in the existing safety shape: HKCU, the stock value recorded as the undo,
none of the banned folklore knobs.

---


## Unreleased — one-file installer, injection that says why, Snap Tap that works

**The installer is ONE 12.8 MB file with the app inside it.** It used to need
`Zox.exe` beside it or in a `payload\` folder, and someone who was sent only
`Zox-Setup.exe` got a red line saying "Zox.exe was not found" and an Install
button that did nothing. `release.ps1` now hands the published app to the
compiler as an embedded resource, so there is no second file to lose — the exe
is the installer. It also targets **.NET Framework 4.8** instead of .NET 8,
which is what lets it RUN on a machine that has no .NET at all (net48 ships
with Windows 10 1809+ and 11); the net8 build could only manage that by being
self-contained, which is where the old 70 MB came from. **12.8 MB installer,
7.4 MB app.**

**The installer now installs .NET 8 for you.** When the runtime is missing it
downloads Microsoft's own web installer, runs it, and rechecks — instead of
opening a web page and asking the user to come back. Windows asks for
permission itself; if the download or the install fails, the official page
opens as the fallback and Recheck picks up a manual install. It accepts **8 or
newer** (Zox is published with `RollForward=LatestMajor`, so .NET 9/10 run it),
so somebody who already has a newer runtime is not told something false.

**No default dialogs left anywhere.** The uninstaller's question and the crash
report were stock Windows message boxes — grey system chrome over a black
Fluent window. Both are now in-window: one reusable page (title, body, up to
three answers) drawn on the same ink ladder, card and pill as the rest of the
flow, with the destructive answer as the quiet one.

**An installer you can verify without a human.** `Zox-Setup.exe --install` and
`--uninstall [--uninstall-everything]` run the SAME code the buttons run, with
no window, and write `setup-result.txt` beside the exe. They are **double-dash
only on purpose**: `/uninstall` is what the Start Menu shortcut and
Add/Remove Programs run, and that one still opens the window and asks its
question rather than answering it for you. `--selftest` (both
render paths plus the runtime probe, still there) now also proves the
uninstall question renders its three answers. Verified on this machine:
install → app in `%LOCALAPPDATA%\Zox\app`, Start Menu + Desktop shortcuts, an
Add/Remove Programs entry → uninstall keeping data → everything removed except
`settings.json`, `flags.json`, presets and logs.

**The release is obfuscated.** Every `release.ps1` run now pushes both
assemblies through Obfuscar before the single-file exe is bundled: private
members renamed, method bodies optimised, and string literals encrypted — so
a decompiler shows a wall of generated names instead of the source. The
public API is kept on purpose (BAML in XAML, and System.Text.Json property
names, resolve by name — renaming those is how obfuscation usually breaks a
WPF app). `artifacts/obfuscation/Mapping.txt` is written for YOU and is
gitignored: it is the only way to read an obfuscated crash log, and it must
never leave your machine. Not bulletproof — nothing is — but the leaked
"Zox SRC" of the old build is a chapter that does not repeat.

**The tables got the polish pass.** Both flag grids now share real styles:
selection checkboxes are small rounded squares that rest as faint outlines
and fill brand-violet when ticked (the stock WPF ones were saturated blue
blocks); the copy/remove icon buttons rest quiet and the remove (X) lights
red only under the cursor; and on Add new flag, the grey **Add button in
every row is gone — a + icon appears when the row is hovered**, with a real
vector tick replacing the text-drawn ✓ in "In your list".

**About** now shows a Developer row for Zox with a working hyperlink.

**Injection explains itself.** "328 attempted · 0 OK" was four different
failures wearing one sentence, and on an affected machine nobody could tell
which. The status line now names the reasons — `12 attempted · 3 OK — 9 no
offset. The offset table is empty — press Update Offsets, then inject again.`
— and a mismatched table names both builds (`The table is for version-A and
your client is version-B`). The real cause of a fresh machine reporting 0 OK
was simpler still: **nothing ever fetched an offset table.** The development
machine has one cached (14,639 entries); a new install has none, so every flag
resolved to nothing. Zox now fetches on start-up when the table is empty and
again before an inject, and says so in the log if the fetch fails.

**Two more injection fixes.** An offset past the
end of the Roblox module is reported as **NO OFFSET** with "the table looks
stale" instead of surfacing as forty unrelated safety refusals, and a flag
whose value already matches is counted **OK** without a pointless write.
Batch/Write on Settings are now real too: they were saved, reloaded and read by
nothing. **Batch** is how many flags go in before the pause, **Write** is that
pause, and the row says so.

**Snap Tap actually works now.** It never did: the hook asked its own rule with
`alreadyHeld: false` on every event (so the branch that suppresses a key was
unreachable), never handled a key-up, and never SENT anything — and cancelling
a held key needs a synthetic key-up, because filtering events cannot undo a key
the game already has. It now implements the usual Snap Tap behaviour:
hold A, press D → A is released for you; release D → A comes back
because you are still holding it. The rule lives in `Zox.Core`
(`SnapTapPolicy`, 13 new tests) and the hook is a thin Win32 layer that
installs on its own message-pumping thread, ignores its own injected events,
and maps characters through your keyboard layout instead of assuming US.

**Priority applies when you change it.** The combo was pushed only at "Roblox
appeared", so setting it while the game was already running did nothing until
the next launch. It now applies on the spot as well.

**The automatic cleaner runs.** The age combo and the three cache/logs
switches were read by nothing — only the manual "Clean now" button did
anything, so "After 1 Day" cleaned nothing on any day. It now prunes older
files once per launch, in the background, and **never touches the offset
table**: that lives in the same `cache\` folder and pruning it on a timer would
have re-created "every flag reports NO OFFSET" out of a cleaner trying to free
a few megabytes.

For the developer: `scripts/obfuscate.ps1` is standalone-runnable, the
installer has `--selftest` / `--install` / `--uninstall` (off-screen
verification, a headless install, and a headless uninstall), and
`-NoObfuscate` / `-SkipSetup` exist on release.ps1 for throwaway builds.
`release.ps1` now refuses to ship a `Zox-Setup.exe` too small to contain the
app — a missing embedded resource is not a build warning, and it produced a
working 5.4 MB installer with nothing in it before that guard existed.

**Known limitation:** the Add/Remove Programs entry points at wherever
`Zox-Setup.exe` was run from (a Downloads folder, typically). Deleting it
breaks uninstall until a fresh installer is downloaded; the app's own data
folder is untouched by that either way. A self-copying uninstaller is the
follow-up.

---


## Unreleased — the injection fix, offset sources you choose, copy flags

**Injection was aiming half its writes at the wrong build, and the logs said
so.** The offset table's log line read `offsets: 2 source(s) merged · 15,249
entries · 13,733 disagreeing key(s) taken from the newer dump` — two dumps of
two *different* Roblox builds merged into one table, the winner of every
disagreement decided by whichever HTTP response happened to carry the newer
`Last-Modified` header. A table that answers for two builds at once is wrong
for both: flags matched, the write landed at an address that meant something
else, and the value read back unsafe or reverted. Merging is gone. Tables that
match your client's version win outright; tables from a different build can
only fill flags your version's dumps don't cover, and can never overwrite a
key your version already defined. Settings → Offsets has a **"Match my Roblox
version"** toggle for this (on by default) and a detail line showing what the
current table is: how many entries, from which source, dumped when, and
whether it matches your install.

**You now choose the offset source** instead of always drinking from the
firehose. Settings → Offsets → Source offers **imtheo** (JSON + HPP),
**NtRead** (JSON + HPP), **all** (the old behaviour, default) and **custom**
(any URL you paste — useful when a table moves or a mirror appears). The
choice drives the Flag Editor's Update Offsets button too, and persists.
Finding the root cause also turned up a second bug: the JSON feeds nest the
real flag table two levels down inside metadata, and the parser only ever
scanned one level — so it read **zero** flags out of imtheo's JSON and
silently fell back to the HPP copy. Nested containers are walked now, and the
table records which Roblox version it was dumped for.

**Copy flags.** A flag list is JSON, and JSON belongs on the clipboard when
the destination is a chat message or another machine — a save dialog and a
file to delete afterwards is ceremony for a one-way trip. The Flag Editor's
toolbar has **Copy flags**, which copies the *shown* flags, so the filter box
doubles as the picker: search "fps", copy just those. Every row also has a
copy button for sharing a single flag. Both emit the same `{name, value,
type}` array the exports write, so a paste into Import/Merge/Paste round-trips
exactly.

**One Export button, three choices.** The toolbar had grown a button per
export flavour; it now has a single **Export…** that asks what to write —
**full list**, **passed only** (flags Zox confirmed writing and reading
back), or **failed only** (everything else, including never-attempted) — each
with its own live count, and a heads-up in the dialog when the passed set is
empty because nothing has been injected yet. The file format is unchanged.

**The fuzzy-offset setting is honored now.** Settings had a "fuzzy offsets"
toggle that the injection engine never read — the fallback ladder (exact →
case-insensitive → prefix → unique substring) always ran whether you wanted it
or not. The setting now decides: off means only exact-name matches inject,
which is what you want when you would rather a flag *fail loudly* than write
to a name that merely looks like yours.

**Tweaks no longer runs the CTT script — it copies the command.** Running
`irm christitus.com/win | iex` from inside Zox put a download-and-execute
remote script on Zox's record, which is exactly the behaviour antivirus
heuristics flag — and it did get flagged. The row is now **Official CTT (copy
command)**: the button fills the clipboard, the row explains the two steps
(open a terminal as administrator, paste, Enter), and the applier refuses to
execute copy-only commands even if something asks it to directly.

**The Tutorial page shows real screenshots of the real app** instead of a
hand-drawn mock with highlight boxes that drifted out of alignment on every
layout change. Six steps, cropped from the live window (regenerate with
`pwsh scripts/tutorial-shots.ps1`), falling back to text if an image is
missing.

## Unreleased — the nine things you asked for

**The launcher closes when you open the manager.** Clicking Flag Editor or
Settings used to leave the hub sitting behind the window you just opened. It
now hands off and gets out of the way, so there is one window doing one thing.

**Home stopped being a form.** The heading lost its stray `+` (every page had
one, and it read like a typo rather than a style), and the quick actions stopped
being three billboards: they are a tight row of cards, icon and label on one
line, that no longer stretch apart across the width of the window.

**"FastFlags" is now "Flag Editor", and the old Flag Editor is "Add new flag".**
Two pages were both called "Flag Editor", so neither name meant anything. The
one you manage your list in is Flag Editor; the one that creates a flag from
scratch is Add new flag. The `✓` header over the tick column is now an actual
toggle — tick it to select everything shown, untick to clear — and the
All/None/Invert trio is replaced by an All/New switch, where New shows only
the flags that have not been injected yet.

**The flag table can actually be edited.** Values were editable on paper and
not in practice, and there was no way to remove a single flag — only Clear,
which wiped everything. Values are now editable in place, every row has a
Remove button, and **Inject Flags writes the ticked flags and only the ticked
flags**. It used to treat an empty selection as "all of them", which meant one
careless click wrote your entire list into the running game.

**Destructive things ask first.** Clear, Import (which replaces) and Paste
(which replaces) all confirm and say exactly how many flags are at stake.

**The paste dialog looks like the app now** — same window chrome, same
surfaces, instead of a stock light box with hand-picked hex colours — and it
tells you what it found before you press Apply.

**Broken JSON is repaired instead of rejected.** Import, Merge and Paste now
add the missing `{ }`, drop a trailing comma before `}`, convert single quotes,
quote bare names, read `True`/`False`/`None`, strip `//` and `/* */` comments
and close unbalanced braces — then tell you exactly what they fixed
("auto-fixed: quoted bare names; wrapped the list in {}"). Prose is still
prose: the repair never invents flags out of something that was not a list.
The paste dialog shows this live while you type.

**The Channel picker works.** It was a disabled combo holding one hardcoded
item. It is now filled with the installs actually found on your machine
(every install found on the machine, plus a custom pick made on the hub),
and the choice persists — so "Save and Launch" launches what you selected.

**Offsets come from more sources, and the newest dump wins.** Both GitHub
tables the app used are dead (404), so they are gone; in their place is
imtheo.lol (JSON *and* HPP) plus the NtReadVirtualMemory table, which is
refreshed with every Roblox deploy. Measured: imtheo 14,636 flags, NtRead
14,341, **15,244 unique** — and they disagree on roughly 600 shared flags
because they are dumps of different Roblox builds. Rather than let list order
decide, each source is now dated (from its own `Dumped At` stamp, else the
HTTP `Last-Modified` header) and the **freshest dump wins every disagreement**.
The count of resolved conflicts is reported in the status line, so a value that
moved under you has somewhere to be explained. JSON tables are also read
correctly now: they nest the real list under a key and park engine offsets and
metadata beside it, none of which used to be filtered out.

**Two bugs found while fixing the above, and one more at the final pass.** The
flag list was held in three separate in-memory copies — one per page and one
for the Save button — so a flag added on one page never appeared on the other,
and Save re-read the file over your unsaved edits and wrote that back. It is
one shared list now, saved on every change. Making it shared then exposed two
follow-ups of its own: pages that re-read the file on load were discarding
unsaved edits, and the Presets page was still working from its own stale copy,
where "Load (replace)" would overwrite the list without asking. Both fixed, and
replace-a-preset now confirms like every other replace.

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
real use turned up.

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

**Launcher hub** — finds the Roblox installs on your machine (official or
managed by another launcher) plus any running client, newest first. Launch,
or open the manager.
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

**Deployment** — install/update Roblox itself. This path has been run for
real end to end: 22 packages,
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

## In progress — review pass, batch 2

**Settings copy, and what the settings actually do.** The new Settings rows
shipped with placeholder text where the description should have been. All of it
is gone. The two Roblox-process switches, the priority combo, the cleaner rows
and the whole Snap Tap section are now label-and-control only, which is what
they were before this pass added anything. The reasons are recorded in the XAML
comments rather than on screen, where nobody reads them.

**The cleaner follows the launcher's real rules.** Read against the launcher's
own `Cleaner.cs`, three rules were missing and each one could delete something it
should not:

- Age is now the **older** of a file's created and last-written times, not
  last-written alone. A file that has sat on disk for a month and was appended
  to this morning has still been occupying a month of disk.
- The log Zox is writing to right now is never deleted. It is newer than any
  cutoff so it usually survived anyway, but "usually" is not a property to rely
  on when the consequence is losing every error report.
- A folder inside `C:\Windows`, or one with no name at all, is refused outright.

**The "Logs" toggle now does something.** It was saved to `settings.json` and
read back into the switch, and nothing ever used it. Roblox's log folder
(`%LOCALAPPDATA%\Roblox\logs`) is now pruned by age alongside Zox's own.

**Roblox priority is no longer a dead setting.** The combo saved a string and
the combo read it back; the process priority was never touched. It is now
applied to every running Roblox process whenever Roblox appears, and is
applied regardless of the two housekeeping switches. Realtime stays
unreachable by every route, including a hand-edited settings file.

**Snap Tap is real.** A `WH_KEYBOARD_LL` hook with real `ToUnicodeEx`
translation, applied the moment the toggle is switched and again on every
Zox launch while the setting is still on. Turning the setting off removes it.

**Roblox housekeeping.** `RobloxCrashHandler.exe` is ended and Roblox's
untitled start-up window is hidden, both best-effort, both only when switched
on. The report goes to the log.

**Tweaks are hard-coded, and the state is Windows'.** The GitHub catalog is
gone: the list is `Zox.Core.Tweaks.TweakSet`, a file you can read. A tweak
switch shows what the registry actually says, so one you enabled by hand still
shows ON; turning it OFF deletes the value rather than writing a number some
document calls "the default". Entries are a switch, a Run button or an Open
link depending on whether they have an undo — the earlier build drew a switch
for one-way commands, which sprang back every click. "Run official CTT"
(`irm christitus.com/win | iex`) is in, and one-way entries name the exact
command before they run it. `UserPresenceQos` is the only machine-wide value
and Zox is already elevated, so it needs nothing extra.

**About.** The old credit is replaced by a Developer row for Zox with a
working hyperlink.

**Tutorial.** Highlights, cursors and step ticks are no longer measured
against each other at runtime — `Motion.Enter` leaves a live `RenderTransform`
on the page, so any `TranslatePoint` measured a *transformed* space while
`Margin` is applied in untransformed layout space, and the two drifted by tens
of pixels. Every highlightable item now owns its own overlay, so pointing at
something is a `Visibility` change and cannot be misaligned.

## Roadmap — 0.2.0 and beyond

The app works; it is now being redesigned **one screen at a time**, adding features to each
screen as it is rebuilt rather than only restyling.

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
dotnet test Zox.slnx                                    # 451 tests (8 live skipped)
pwsh -NoProfile -File tools/verify-fresh-launch.ps1     # published exe starts clean
dotnet run --project tools/NavProbe                     # window chrome + theme resources
```

Live Roblox tests are opt-in and need the game running:

```powershell
pwsh -c '$env:ZOX_LIVE_ROBLOX=1; dotnet test Zox.slnx --filter "FullyQualifiedName~Live"'
```