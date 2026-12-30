# Winget manifest (Tcpzox.Zox)

The three manifests under `manifests/t/Tcpzox/Zox/0.1.14/` let Windows Package
Manager install Zox with:

```powershell
winget install Tcpzox.Zox
```

They point at the GitHub release asset `Zox-Setup.zip` and run its
`Zox-Setup.exe` with `--install` (the headless per-user install path the
installer already exposes).

## Before submitting a new version

1. Copy the folder to a new version directory and bump `PackageVersion` in all
   three files and `DisplayVersion` in the installer manifest.
2. Update `InstallerUrl` to the new tag's `Zox-Setup.zip` and replace
   `InstallerSha256` with the matching hash from that release's
   `SHA256SUMS.txt` (or `Get-FileHash Zox-Setup.zip -Algorithm SHA256`).
3. Update `ReleaseNotesUrl` to the new tag.
4. Validate locally:

   ```powershell
   winget validate --manifest packaging\winget\manifests\t\Tcpzox\Zox\<version>
   ```

5. Submit to the community repository: fork
   `microsoft/winget-pkgs`, place the folder at
   `manifests/t/Tcpzox/Zox/<version>/`, and open a pull request. The first
   submission is reviewed manually; later versions can use
   `wingetcreate update Tcpzox.Zox --version <version> --urls <url>`.
