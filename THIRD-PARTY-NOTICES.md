# Third-party notices

Zox is independent software. Parts of the engine are ports of MIT-licensed
work by other people, and those licences require their notices to travel with
the code. This file is that notice. Zox is not affiliated with, endorsed by or
supported by any project listed here, or by Roblox Corporation.

## Bloxstrap

Copyright (c) 2022 MaximumADHD

MIT Licence — https://github.com/bloxstraplabs/bloxstrap

Ported behaviour in `src/Zox.Core/Deployment/`: the client-version model, the
package-manifest parser, the package-name map, the CDN mirror list and
signature-addressed cache, and the shape of the install/update flow
(`VersionCheck`, `PackageManifest`, `PackageMap`, `CdnClient`,
`RobloxInstaller`).

## Voidstrap

MIT Licence — https://github.com/KloBraticc/Voidstrap

Ported behaviour: the trimmed NVIDIA driver wrapper in `src/Zox.Core/Nvidia/`
(NVAPI query ids, struct sizes and the LOD-bias write), plus settings, cleaner
and launcher-layout behaviour that was re-derived from its source.

## WPF UI

Copyright (c) lepo.co — MIT Licence — https://github.com/lepoco/wpfui

The control library behind every window in `src/Zox.App`.

## Others

- **CommunityToolkit.Mvvm** — MIT, .NET Foundation.
- **System.Text.Json** and the .NET runtime — MIT, .NET Foundation.
- **Segoe Fluent Icons** — part of Windows, Microsoft.

Roblox, RobloxPlayerBeta and related marks belong to Roblox Corporation. Zox
ships no Roblox code, assets or credentials; it talks to Roblox's own public
CDN the same way the official bootstrapper does.
