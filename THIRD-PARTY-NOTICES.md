# Third-party notices

Zox was built with inspiration from other Roblox launchers, and some of the
engine's behaviour was ported from publicly available MIT-licensed code. Those
licences require their copyright and permission notices to travel with the
code, so they are reproduced below. Zox is not affiliated with, endorsed by or
supported by any of the projects behind that code, or by Roblox Corporation.

## MIT-licensed work used in the engine

```
Copyright (c) 2022 MaximumADHD
Copyright (c) 2024 KloBraticc

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

Behaviour in `src/Zox.Core` that is derived from that work: the deployment
client/package model and install flow, the driver-settings wrapper behind the
texture-detail control, and parts of the FPS-cap, cleaner and settings layout.

## WinDivert

Character desync embeds the official WinDivert 2.2.2 x64 runtime
(`WinDivert.dll` and the signed `WinDivert64.sys`) from
<https://github.com/basil00/WinDivert>. WinDivert is dual-licensed under the
GNU Lesser General Public License v3-or-later or the GNU General Public
License v2; Zox uses it under the LGPL v3-or-later option. The licence text
travels with the binaries in `third_party/windivert/LICENSE`. The files are
shipped unmodified and extracted to `%LOCALAPPDATA%\Zox\native` at runtime.

## Libraries

- **WPF UI** - Copyright (c) lepo.co, MIT. The control library behind every
  window in `src/Zox.App`.
- **CommunityToolkit.Mvvm** — .NET Foundation, MIT.
- **System.Text.Json** and the .NET runtime — .NET Foundation, MIT.
- **Segoe Fluent Icons** — part of Windows, Microsoft.

## Roblox

Roblox, RobloxPlayerBeta and related marks belong to Roblox Corporation. Zox
ships no Roblox code, assets or credentials; it talks to Roblox's own public
CDN the same way the official bootstrapper does.
