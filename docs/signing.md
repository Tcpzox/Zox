# Code signing and the "unknown publisher" prompt

The installer and app ship unsigned. Windows SmartScreen and Defender show
an "unknown publisher" prompt on `Zox-Setup.exe` and any fresh `Zox.exe`
download because the file carries no Authenticode signature. The prompt cannot
be removed without a code-signing certificate; nothing in the build, the
manifest or the zip layout changes that.

This page lists the zero-cost routes and the exact wiring once one is granted.

## What does NOT work

- **Self-signed certificate.** Windows does not trust it, so SmartScreen still
  says unknown publisher and Defender still sees an unverified signer.
- **Free code-signing cert from a normal CA.** The public CAs that issue
  Authenticode certificates (DigiCert, Sectigo, GlobalSign and resellers) sell
  them as paid products. There is no free ACME-style trusted Authenticode
  certificate.
- **Repackaging only.** Switching to MSIX or MSI does not help unless the
  package is signed with a trusted certificate.
- **Rebuilding the exe.** A new hash resets any reputation SmartScreen had
  built for earlier unsigned builds.

## Free routes, in order of fit

### 1. SignPath Foundation (free EV code signing for open source)

SignPath Foundation (<https://signpath.org>) gives open-source projects a free
code-signing certificate held in SignPath's HSM, with signing performed
through GitHub Actions. SmartScreen treats an EV certificate as established
trust faster than a standard one.

Requirements to apply:

- A public repository under an OSI-approved license (this repo is MIT).
- The built binaries come from the public CI workflow for a tagged release.
- No adware, PUPs or bundled third-party installers.

Application steps:

1. Open a request at <https://signpath.org/apply>.
2. Point at `github.com/Tcpzox/Zox`, license MIT, release workflow
   `.github/workflows/release.yml`, artifacts `Zox.exe`, `Zox-standalone.exe`
   and `Zox-Setup.exe`.
3. Describe the product in one paragraph: a Windows launcher and FastFlag
   manager for Roblox that finds the installed client, edits FastFlags and
   writes them to the running client's own process. No bundled software, no
   telemetry upload beyond update checks, no network code in the installer.
4. Once approved, SignPath issues an organization id, project slug, signing
   policy slug and API token. Add the `signpath/submit-signing-request` and
   `signpath/download-signed-artifacts` steps to `release.yml` and keep the
   existing `Get-AuthenticodeSignature` check as the gate.

### 2. Certum Open Source Code Signing

Certum (<https://certum.eu>) offers a no-cost code-signing certificate for
open-source projects. It is a standard (not EV) certificate, delivered as a
PFX / cloud certificate, which fits the workflow already in this repo.

Application steps:

1. Apply for the Certum Open Source Code Signing certificate with the GitHub
   repository URL and a short description of the project.
2. Export the issued certificate as a `.pfx` with a password.
3. Base64 the `.pfx` and add two repository secrets:
   - `ZOX_SIGN_CERT_BASE64` — base64 of the `.pfx`
   - `ZOX_SIGN_CERT_PASSWORD` — the `.pfx` password
4. Run the next release. `release.yml` already decodes the certificate, signs
   `Zox.exe`, `Zox-standalone.exe` and `Zox-Setup.exe` inside the zip, and
   fails the run if any signature does not verify (`scripts/release.ps1 -Sign`).

### 3. Free routes that are not actually free

- **Azure Trusted Signing.** About $9.99/month for the Basic subscription;
  cheap, not free. Same workflow fit as Certum: export or connect the
  certificate profile to the release job.
- **EV certificate from a commercial CA.** Several hundred dollars per year.
  Out of scope while the operator is not paying.

## Reaching the acceptance gate

After either free route is wired:

- `Get-AuthenticodeSignature` on every shipped exe reports `Valid` and the
  signer name.
- SmartScreen still prompts on the first day for a standard certificate while
  reputation accrues; an EV certificate is trusted immediately.
- Defender stops flagging the binaries as unsigned or unknown-publisher.

## Until a certificate exists

The releases stay unsigned and `release.yml` prints
`Unsigned release: Authenticode check skipped`. Users can verify a download
against `SHA256SUMS.txt` and the GitHub build attestation (both are on every
release) and choose "More info → Run anyway" on the SmartScreen prompt.
