# Building Lapsus installers

This explains how to build the Lapsus installer yourself, on macOS or on Windows. You don't
need to be a developer — just follow the steps for your platform.

## What you need first (both platforms)

1. **.NET SDK 10** — download and install from https://dotnet.microsoft.com/download
   (Lapsus is built against .NET 10, so an older SDK won't do; after installing, check that
   `dotnet --version` prints a `10.` number).
2. Nothing else to install by hand: the packaging scripts fetch **`vpk`** (Velopack's packaging CLI)
   themselves, at the version pinned in `dotnet-tools.json`. That version must match the `Velopack`
   package in `Lapsus/Lapsus.csproj` (a test checks it): update both together. A `vpk` installed
   globally with `dotnet tool install -g` is not used.

## macOS

1. Open **Terminal**.
2. Go to the project folder, for example:
   ```
   cd ~/RiderProjects/Lapsus
   ```
3. Run the build script:
   ```
   ./scripts/package-macos.sh
   ```
   This builds for Apple Silicon (M1/M2/M3/M4) Macs by default. If you need an Intel Mac
   build instead, run:
   ```
   ./scripts/package-macos.sh osx-x64
   ```

The version number is read automatically from the `VERSION` file in the project root — you
don't need to type it. (To release a new version, edit that file first.)

When it finishes, you'll find the installer and related files in:
```
build/macos/Releases/
```
The file you hand to someone to install the app is `Lapsus-osx.dmg` — the familiar window
where you drag Lapsus into Applications. `Lapsus-osx-Setup.pkg` is the same app as a
step-through installer, and `Lapsus-osx-Portable.zip` a copy-and-run version.

**Note:** this build is not notarized by Apple, so macOS Gatekeeper may warn that the app
is from an "unidentified developer" the first time it's opened on another Mac. That's
expected for a self-built copy — right-click the app and choose "Open" to bypass it once.

## Windows

1. Open **PowerShell**. Either version works:
   - **PowerShell 7** (`pwsh`) — the modern one, if you have it installed.
   - **Windows PowerShell 5** (`powershell`) — the one already on every Windows machine,
     listed in the Start menu as "Windows PowerShell". Nothing extra to install.
2. Go to the project folder, for example:
   ```
   cd C:\Users\<you>\RiderProjects\Lapsus
   ```
3. Run the build script.

   On **PowerShell 7**:
   ```
   pwsh scripts/package-windows.ps1
   ```
   On **Windows PowerShell 5** — step into the `scripts` folder and run it by name:
   ```
   cd scripts
   .\package-windows.ps1
   ```
   The leading `.\` is not a typo: PowerShell won't run a script from the current folder
   without it. Which folder you start it from makes no difference — the script works out
   the project folder from its own location — so `.\scripts\package-windows.ps1` straight
   from the project root does exactly the same thing.

   Either way this builds a 64-bit (`win-x64`) installer by default. If you need the ARM64
   build instead (for Windows on ARM devices), add `-Rid win-arm64` at the end:
   ```
   pwsh scripts/package-windows.ps1 -Rid win-arm64   # PowerShell 7
   .\package-windows.ps1 -Rid win-arm64              # Windows PowerShell 5
   ```

The version number is likewise read automatically from the `VERSION` file.

When it finishes, you'll find the installer and related files in:
```
build\windows\Releases\
```
The file you hand to someone to install the app is `Lapsus-win-Setup.exe` (or
`Lapsus-win-Portable.zip` for a copy-and-run version, no installer needed). An `.msi` is
also produced for IT-managed deployments (Group Policy / Intune / SCCM). The names are the
same for the ARM64 build, so keep the two out of one folder if you build both.

**Note:** this build is not code-signed, so Windows SmartScreen may show "Windows
protected your PC" the first time it's run on another machine. Click "More info" then
"Run anyway" to continue — that's expected for a self-built, unsigned copy.

## Publishing a release

Building only produces files; nothing updates until they are published. Create one GitHub
Release tagged `v<version>` — matching the `VERSION` file — and upload **every** file from
`build\windows\Releases\` and `build/macos/Releases/` to it. That release *is* the update
feed `Lapsus/Updates/AppUpdater.cs` reads; there is nothing else to host.

Upload the whole folder, not just the installer. `RELEASES`, `releases.win.json` and the
`.nupkg` files are what the feed is made of — an installer on its own gives an existing user
nothing to find.

**The repository has to be public for this to work.** `AppUpdater` builds its `GithubSource`
with no access token, so it reads the feed anonymously, and a private repository answers 404
to an anonymous request. The app would then fail every check — silently, as far as the user
is concerned, with only a line in `crash.log` to show for it. Embedding a token instead is
not an option: it ships inside the client, where anyone can read it back out.

If the code must stay private, publish the releases to a second, public repository and point
`RepoUrl` at that one.

## winget

`winget install Lapsus.Lapsus` installs the same `Lapsus-win-Setup.exe`. It does not get round
SmartScreen: the installer is unsigned, so the "Windows protected your PC" window appears here
too until the file earns reputation. `.github/workflows/winget.yml` opens the pull
request to [microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs) each time a release
is **published** — the draft the Release workflow creates does not count — and does nothing while
the `WINGET_TOKEN` secret is missing.

Set up once, by hand:

1. Fork `microsoft/winget-pkgs` under the account that will own the token.
2. Create a classic personal access token with the `public_repo` scope and save it as the
   repository secret `WINGET_TOKEN`.
3. Submit the first version yourself — the workflow can only update a package that already
   exists:

   ```powershell
   winget install wingetcreate
   wingetcreate new https://github.com/AleksandrPidlozhevich/Lapsus/releases/download/v<version>/Lapsus-win-Setup.exe
   ```

   Answer its questions with: identifier `Lapsus.Lapsus`, publisher
   `Aliaksandr Pidlazhevich` (the spelling in `LICENSE`; the identifier cannot be changed
   later), installer type `exe`, scope `user`, silent switches `--silent`, license
   `BUSL-1.1`.
4. Before letting it submit, try the manifest it wrote on a machine without Lapsus:

   ```powershell
   winget settings --enable LocalManifestFiles
   winget install --manifest <folder wingetcreate printed>
   ```

Microsoft's validation installs the package silently in a clean VM, so a wrong silent switch
fails there and not here. Later versions need nothing: publishing the release is enough.

## Microsoft Store

The Store takes an MSIX package instead of the Velopack installer. `vpk` is not needed for
it, and neither is the Windows SDK — the script downloads the two tools it uses
(`makeappx`, `makepri`) into `build\tools\` the first time.

```
pwsh scripts/package-store.ps1
```
It builds both x64 and ARM64 and bundles them into
`build\store\Lapsus_<version>.0.msixbundle`. Upload that one file in your submission's
*Packages* page. It is unsigned on purpose: the Store signs it.

The package identity in `Lapsus\Packaging\Store\AppxManifest.xml` (`Pidlozhevich.Lapsus`, its
`CN=…` publisher and the publisher display name) is copied from Partner Center → *Product
management* → *Product identity* and must stay exactly as shown there, or the upload is rejected.

To try the Store copy on your own machine first, turn on **Developer Mode** (Settings →
System → For developers), quit Lapsus, and run:
```
pwsh scripts/package-store.ps1 -Register
```
Lapsus then appears in the Start menu running exactly as the Store copy does: the update
button is gone, "Run at startup" shows up in Task Manager → Startup apps, and settings live
under `%LOCALAPPDATA%\Packages\<package>\LocalCache\Roaming\Lapsus` instead of
`%APPDATA%\Lapsus`. It is registered under the real Store identity, so remove it again from
Settings → Apps before installing Lapsus from the Store — the two cannot sit side by side.

A Store release needs a new `VERSION` like any other — the Store rejects a package whose
version is not higher than the one already published.

## Mac App Store

The App Store edition is free and has its own version line: `VERSION.mas` (2.x), separate from
`VERSION`, which numbers the website builds for Windows and macOS. Bump the file of the edition you
are releasing. Neural correction and voice typing are not compiled into it (`Lapsus/AppEdition.cs`):
`Lapsus.Neural` and `Lapsus.Speech` are not referenced, so no ONNX Runtime or Whisper libraries ship,
and nothing is sold there. Its intermediates go to `obj/mas`/`bin/mas`, so building both editions
side by side is safe.

The App Store takes a sandboxed `.pkg` instead of the Velopack bundle. `scripts/package-mas.sh`
publishes with `-p:MacAppStore=true` (Velopack is left out: the store updates the app), builds the
`.app` itself, signs it with `Lapsus/Packaging/Mas/Lapsus.entitlements` and wraps it with
`productbuild`. It builds Apple silicon only (`osx-arm64`).

What it needs, all from the Apple Developer site:

- an **Apple Distribution** certificate and a **Mac Installer Distribution** certificate in your
  login keychain;
- a **Mac App Store** provisioning profile for the App ID `com.lapsus.app`;
- the app's record in App Store Connect, under the same bundle id.

```
export LAPSUS_MAS_APP_IDENTITY="Apple Distribution: …"
export LAPSUS_MAS_INSTALLER_IDENTITY="3rd Party Mac Developer Installer: …"
export LAPSUS_MAS_PROFILE=~/Downloads/Lapsus_Mac_App_Store.provisionprofile
scripts/package-mas.sh
```
The result is `build/mas/Lapsus-<version>-<build>.pkg`; upload it with Transporter. The build
number (`CFBundleVersion`) is the UTC time of the build, `YYYYMMDD.HHMM`, so every upload gets a new
and higher one; App Store Connect refuses a repeated number and anything with more than three parts.
`LAPSUS_MAS_BUILD` overrides it.

### Lapsus Plus in App Store Connect

Not sold at the moment: the current App Store edition ships without the paid modules, so
`package-mas.sh` no longer builds the StoreKit bridge and the app never asks for these products.
The code stays in the tree (`StoreViewModel`, `MacStoreKitPurchases`) for when Plus returns. What
follows is how it was set up.

Neural correction (and features added after it) is paid for in this edition only; see
`COMMERCIAL-USE.md`. The app asks the App Store for exactly these two products
(`Lapsus.Core/Licensing/StoreAccess.cs`), so create them with these ids before the first upload:

| Product id | Type | Notes |
|---|---|---|
| `com.lapsus.app.plus.yearly` | Auto-renewable subscription, 1 year | its own subscription group; Family Sharing on |
| `com.lapsus.app.plus.lifetime` | Non-consumable | Family Sharing on |

Give the yearly subscription an **introductory offer: Free, 2 months**, for new subscribers in
every territory. That offer is the trial: the App Store counts it and decides who is still eligible
(App Review guideline 3.1.1 does not allow a trial counted by the app). Use only a free trial as the
introductory offer; the app reads any introductory period as "in the trial". The purchase needs the Paid Apps agreement, bank and
tax details in App Store Connect. Purchases cannot be tried in the `--test` copy below (the App
Store does not know its bundle id); use a sandbox tester account with a TestFlight build.

The StoreKit 2 bridge is Swift (`native/LapsusStoreKit/StoreBridge.swift`); the script compiles it
with `scripts/build-storekit-bridge.sh`, so Xcode has to be installed.

A store-signed app does not run outside the store. To try the sandboxed build on your own Mac,
quit Lapsus and run:
```
LAPSUS_MAC_APP_IDENTITY="Developer ID Application: …" scripts/package-mas.sh --test
open "build/mas-test/Lapsus Sandbox.app"
```
It is a separate app, "Lapsus Sandbox" (`com.lapsus.app.sandboxtest`), so it needs its own
Accessibility and Input Monitoring grants and keeps its settings in
`~/Library/Containers/com.lapsus.app.sandboxtest/`. Without `LAPSUS_MAC_APP_IDENTITY` it is signed
ad hoc and macOS asks for the grants again after every rebuild.

What the sandboxed build does differently, decided at run time by `MacSandbox.IsSandboxed` (the
missing AI and Voice tabs are the compile-time `MAS` switch instead):

- no Accessibility API: text is replaced by backspacing and retyping, or by pasting in browsers
  and Electron apps; the layout badge at the caret is not offered;
- "Run at startup" is a login item (`SMAppService`, System Settings → General → Login Items),
  off by default;
- no update button;
- no License tab: keys are not accepted and nothing is sold; no links to the website's prices or
  to Ko-fi (guideline 3.1.1);
- one copy at a time through `LSMultipleInstancesProhibited`; opening the app again shows Settings.

## Issuing license keys

Keys and activation tokens are ECDSA P-256 signatures, verified offline against the public key
compiled into the app. **Signing happens only on the server** — three Supabase Edge Functions, whose
source lives in the Supabase dashboard and not in this repository:

| Function | Called by | Guard | Issues |
|---|---|---|---|
| `lapsus-issue` | the [trial form](https://getlapsus.com/en/trial/) | none, by design | pro, 1 seat, 30 days — hard-coded, request fields ignored |
| `lapsus-admin-issue` | you, from a terminal | `x-lapsus-admin` header | any edition, seat count and expiry, taken from the request |
| `lapsus-activate` | the app | none needed | a 35-day activation token, after checking the key's signature and claiming a seat |

`lapsus-activate` needs no guard because the request proves itself: it carries a key that only the
private half could have signed. `lapsus-admin-issue` can prove nothing of the sort — "issue a license
for Acme" says nothing about who is asking — so it needs a shared secret, `LAPSUS_ADMIN_SECRET`, held
in Supabase secrets and nowhere else. Without it that endpoint is an open Business-key generator, and
the trial limits become pointless: why take thirty days when the next URL along grants forever?

Issuing a paid key, in Git Bash:

```bash
curl -X POST "https://<project>.supabase.co/functions/v1/lapsus-admin-issue" -H "content-type: application/json" -H "x-lapsus-admin: $LAPSUS_ADMIN_SECRET" -d '{"email":"buyer@example.com","name":"Acme","edition":"business","seats":25}'
```

`edition` is `pro` or `business`; `seats` defaults to 1. Business defaults to one year and Pro to no
expiry at all, and either is overridden by `"years": 3` or `"expires": "2030-01-01"`.

### Creating or rotating the signing pair

In **Git Bash** (it ships with OpenSSL; PowerShell does not), somewhere outside the repository:

```bash
openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 | openssl pkcs8 -topk8 -nocrypt -outform DER -out priv.der && openssl pkey -in priv.der -inform DER -pubout -outform DER -out pub.der && echo "PUBLIC : $(base64 -w0 pub.der)" && echo "PRIVATE: $(base64 -w0 priv.der)"
```

`-topk8` is not optional. Without it OpenSSL writes a SEC1 key, which starts `MHcCAQEE`, and the app
rejects it. A correct private key starts `MIGH`; the public one starts
`MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE`.

A rotation touches **three** places, and missing the third is the failure that looks like a bug:

1. `LAPSUS_PRIVATE_KEY` in Supabase secrets — signs keys and tokens.
2. `LAPSUS_PUBLIC_KEY` in Supabase secrets — `lapsus-activate` checks pasted keys with it.
3. `LicenseVerifier.EmbeddedPublicKey` in this repository — the app checks everything with it.

Change the first two and not the third, and the app rejects keys the server has just minted. Change
the pair at all after the first sale, and every key already issued stops verifying.

Verify a new public key took:

```bash
dotnet test Lapsus.Core.Tests --filter TheShippedVerifierNeverThrows
```

## Troubleshooting

- **`dotnet tool restore` fails** — the scripts download `vpk` from NuGet the first time, so that
  run needs an internet connection. Run `dotnet tool restore` in the project folder to see the error.
- **"cannot be loaded because running scripts is disabled on this system"** — some
  machines block PowerShell scripts by default. Allow them for this one window and run the
  script again:
  ```
  Set-ExecutionPolicy -Scope Process Bypass
  ```
  That lasts until you close the window and changes nothing permanently.
- **Build fails partway through** — make sure the .NET SDK is installed and up to date
  (`dotnet --version`).
