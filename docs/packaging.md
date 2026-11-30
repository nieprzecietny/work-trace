# Packaging

WorkTrace ships in three forms, all built from the same self-contained publish (`packaging/common.ps1`):

| Form | Script | Output |
|---|---|---|
| MSIX for the Microsoft Store (or sideloading) | `packaging/build-msix.ps1` | `.artifacts/msix/WorkTrace_<version>.0_x64.msix` |
| Classic per-user installer (Inno Setup) | `packaging/build-installer.ps1` | `.artifacts/installer/WorkTrace-Setup-<version>-x64.exe` |
| Portable zip (release workflow only) | `.github/workflows/release.yml` | `WorkTrace-<version>-win-x64-portable.zip` |

Versions come from git tags, not from a file: a release is numbered by the release workflow (see below), and a
local build is labelled with the latest release tag, or with `<Version>` from `Directory.Build.props` when git
knows no tag. `0.1.4` gives the MSIX version `0.1.4.0`; the Store reserves the fourth part, so it is always `0`.

The application says which build it is: the version and the build number at the foot of the dashboard's
navigation and in the tray menu, and with the commit under Ustawienia → O programie. The version and the commit
come from the assembly (`-p:Version`, and the commit the SDK appends). The build number is the run number of the
workflow that built the package: `packaging/common.ps1` passes `GITHUB_RUN_NUMBER` to the build as `BuildNumber`.
A build made anywhere else has no number and says "kompilacja lokalna". The publish step fails when the
assembly does not carry the version the package is numbered with.

Requirements: the .NET SDK from `global.json` and access to nuget.org. No Visual Studio and no installed Windows SDK:
`makeappx`, `makepri` and `signtool` come from the NuGet package `Microsoft.Windows.SDK.BuildTools`, the Inno Setup
compiler from `Tools.InnoSetup`. Both are restored into `.artifacts/tools/` (git-ignored); versions are pinned in
`packaging/common.ps1`.

## Building

```
powershell -ExecutionPolicy Bypass -File packaging/build-msix.ps1
powershell -ExecutionPolicy Bypass -File packaging/build-installer.ps1
```

Both scripts publish `src/WorkTrace.App` with `-c Release -r win-x64 --self-contained true` into
`.artifacts/publish/win-x64/` and fail unless:

- `wwwroot/_framework/blazor.web.js` is in the output and in the static web assets endpoints (without it the
  dashboard is not interactive; see the `OutputType` comment in the App project);
- `WorkTrace.App.exe` is a Windows GUI executable (PE subsystem 2), so no console window opens;
- the native SQLite library `e_sqlite3.dll` is next to the exe.

The scripts are idempotent: every run replaces the staging folders and the output. Tool output goes to `*.log` files
next to the output and is printed only when a tool fails.

### MSIX parameters

| Parameter | Default | Store value (Partner Center → the app → Product management → Product identity) |
|---|---|---|
| `-IdentityName` | `WorkTrace.Dev` | `Package/Identity/Name` |
| `-Publisher` | `CN=WorkTrace Dev` | `Package/Identity/Publisher` (`CN=<GUID>`) |
| `-PublisherDisplayName` | `WorkTrace Dev` | `Package/Properties/PublisherDisplayName` |
| `-DisplayName` | `WorkTrace` | a name reserved for the app in Partner Center |
| `-Version` | the latest release tag | must grow with every submission |
| `-Architecture` | `x64` | `x64` (an `arm64` build is possible but untested) |
| `-CertificatePath`, `-CertificatePassword` | none | not used for the Store |

`packaging/msix/AppxManifest.xml` is a template; the script fills the `{{...}}` placeholders (XML-escaped). `makeappx
pack` validates the result against the manifest schema, so a successful pack is the schema check. `resources.pri` is
built from the manifest and the logos only.

The release workflow takes the identity values from the repository variables `MSIX_IDENTITY_NAME`, `MSIX_PUBLISHER`,
`MSIX_PUBLISHER_DISPLAY_NAME` and `MSIX_DISPLAY_NAME` and falls back to the dev defaults. No secrets are needed.

### Logos and the exe icon

`packaging/make-assets.ps1` draws the mark (accent `#2b7de9` rounded square with three white staggered lanes) and
writes every logo under `packaging/msix/Assets/` plus `src/WorkTrace.App/app.ico`. The results are committed; rerun
the script only after changing the drawing. A designer can replace the PNGs under the same file names instead.

## Testing a sideload build (not done by the scripts)

The Store signs the package itself; to install a package on a test machine it must be signed with a certificate the
machine trusts:

1. Create a self-signed code-signing certificate whose subject equals `-Publisher` exactly, e.g. with
   `New-SelfSignedCertificate -Type CodeSigningCert -Subject "CN=WorkTrace Dev" -CertStoreLocation Cert:\CurrentUser\My`,
   and export it as a `.pfx` with a password.
2. Build signed: `packaging/build-msix.ps1 -CertificatePath dev.pfx -CertificatePassword ...`.
3. On the test machine (preferably a VM), import the certificate's public part into
   `Local Machine → Trusted People`, then install the `.msix` by double-clicking it or with `Add-AppxPackage`.
4. Remove the app and the certificate afterwards.

## Store submission notes

- **Capability.** The package declares only the restricted capability `runFullTrust`, required for every desktop
  (Win32) app. Suggested text for "Submission options → Restricted capabilities" / certification notes:
  *"WorkTrace is a desktop (Win32, .NET) time tracker packaged as MSIX. runFullTrust is needed because it is a classic
  desktop application: it reads the title of the foreground window and of other top-level windows, idle time and
  the working folder of console windows to record working time locally. It shows a tray icon and a local dashboard
  served on 127.0.0.1 only and opened in the default browser. It makes no outbound network connections."*
  This is true of the Store package: the update check of the installer build (design section 2.1, the only
  request the application can make) is switched off inside a package, where the Store does the updating.
- **Testing notes for certification.** The app starts in the tray (notification area) without a window; a
  double-click on the tray icon, "Otwórz panel" in its menu, or starting the app again from Start opens the dashboard
  in the default browser. No sign-in or account is needed.
- **Privacy policy.** Required, because the app processes personal data: it records window titles, document and
  folder paths and browser page titles of the signed-in user. Everything is stored locally in a SQLite database
  in the user's profile; nothing is sent anywhere, there is no telemetry and no account. The policy must say so and
  say how to delete the data (uninstalling the Store version removes it).
- **Age rating / category.** Productivity; no user-generated content shared with others.

## How the packaged (Store) build differs

The app detects a package at run time (`IPackageInfo`, kernel32 `GetCurrentPackageFullName`). Inside a package, HKCU
writes are virtualized per app, so the two registry switches would silently do nothing:

- **Autostart.** The checkbox is replaced by a note and a link to `ms-settings:startupapps`. The manifest declares a
  startup task (`WorkTraceStartup`, off by default) that the user switches on in Windows Settings → Aplikacje →
  Autostart. The app never writes the Run key when packaged.
- **Console title switch.** The checkbox ("Konsole: katalog roboczy") is replaced by a `setx PROMPT "..."` command,
  built from the same constants, for the user to run in their own `cmd` window.
- **Data location.** The app still asks for `%LOCALAPPDATA%\WorkTrace`, but Windows redirects it into the package's
  private folder (`%LOCALAPPDATA%\Packages\<package family>\LocalCache\Local\WorkTrace`). The settings page notes this.
  Windows deletes that folder when the app is uninstalled.

## Classic installer (Inno Setup)

`packaging/build-installer.ps1 [-Version 0.1.0] [-Architecture x64] [-IsccPath <ISCC.exe>]` compiles
`packaging/installer/WorkTrace.iss`. Without `-IsccPath` it uses the `Tools.InnoSetup` NuGet package; on a GitHub
runner the preinstalled `C:\Program Files (x86)\Inno Setup 6\ISCC.exe` works as well.

- Per-user install without elevation (`PrivilegesRequired=lowest`) into `%LOCALAPPDATA%\Programs\WorkTrace`; the
  tray app must run unelevated (an elevated process gets no document paths from Office).
- Polish and English wizard; Start menu shortcut; optional desktop shortcut; optional "run WorkTrace" at the end.
- A fixed `AppId` (`A71EE7C5-405C-4ACE-8578-EE705857C695`): a newer setup replaces the previous version in place.
  Never change it.
- A running WorkTrace holds the mutex `Local\WorkTrace.App.Running` (`SingleInstance`); setup and uninstall
  (`AppMutex`) ask the user to close it, and the Restart Manager (`CloseApplications`) detects locked files.
- The licence page appears when a `LICENSE` file exists at the repository root.
- Uninstall removes the program files and the autostart value `HKCU\...\Run\WorkTrace` (only when it points into the
  installation folder). **The data folder `%LOCALAPPDATA%\WorkTrace` is kept**; the uninstaller says so at the end.
  Delete it by hand to remove all recorded data.
- The setup is not code-signed; SmartScreen will warn until it is signed with a trusted certificate.

## Release workflow

`.github/workflows/ci.yml` builds and runs the non-live tests on every push and pull request.

`.github/workflows/release.yml` publishes a version. It runs the tests, builds the installer, a portable zip of
the same self-contained files and the unsigned MSIX, and creates the GitHub release named after the tag with
three files attached: the installer, the zip and `SHA256SUMS.txt`. The text at the top of the release comes from
`packaging/release-notes.md`; GitHub's generated list of changes follows it. The MSIX is kept as a workflow
artifact only, because it is for the Store and cannot be installed as it is.

Releases are automatic. Nobody edits a version number or pushes a tag:

- **Every push to `main` that changes the application** (`src/`, `packaging/`, the solution or build settings;
  not documentation, tests or workflows alone) is released. The workflow takes the latest tag, raises the patch
  part (`v0.1.4` becomes `v0.1.5`), tags the pushed commit with it and publishes the release. Two pushes in a
  row give two consecutive numbers.
- **A bigger step** (`v0.2.0`, `v1.0.0`): Actions → Release → Run workflow, and choose `minor` or `major`, or
  `gh workflow run release.yml --ref main -f bump=minor`. This releases the tip of `main`.
- **An exact number:** push the tag yourself, `git tag v1.0.0 && git push origin v1.0.0`.

A commit that already carries a version tag is not released again. When a release run fails before publishing
(a failing test, for example), nothing is tagged: fix it and push, or start the workflow by hand. Running it for
a tag whose release exists replaces the attached files.
