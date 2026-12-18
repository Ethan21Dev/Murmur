# Murmur's installer (Setup.exe)

`Murmur-Setup-<version>-arm64.exe` is what people download from the Releases page. It's built with [Inno Setup](https://jrsoftware.org/isinfo.php) from `Murmur.iss`.

What it does:

- Installs Murmur for the current user into `%LocalAppData%\Programs\Murmur`, with a Start menu shortcut. No administrator rights and no certificate to trust.
- Runs only on ARM64 Windows 11, and warns before installing on a processor that isn't a Snapdragon.
- Shows `before-you-install.txt`: the computers Murmur works on, GenieX, and the 4 GB model download.
- Looks for GenieX. When it's missing, a page explains how to install it, and Setup offers to open Qualcomm's install guide at the end.
- Offers to download the speech model with `geniex pull` on its last page, when GenieX is there and the model isn't. GenieX shows its progress in its own window.
- Asks you to quit a running Murmur before installing or uninstalling. The uninstaller removes Murmur's start-at-login entry and leaves settings and logs.

The installer isn't code-signed, so SmartScreen warns the first time someone runs it ("More info", then "Run anyway"). Signing it needs a code-signing certificate or a signing service, which costs money.

## Build it

**On GitHub (nothing to install):** Actions > Installer > Run workflow. It runs the tests, builds the installer on a Windows runner and attaches `Murmur-Setup` (the .exe and its SHA-256) to the run. It also runs on pull requests that change the app or the installer, and on tags that start with `v`. It never creates a release.

**On your own computer:** needs the .NET 10 SDK and Inno Setup 6.3 or later.

```powershell
pwsh -File installer\Build-Installer.ps1
```

The installer goes to `artifacts\installer\`. The version comes from `<Version>` in `src\Murmur.App\Murmur.App.csproj`.

## Tests

`pwsh -File installer/tests/Installer.Tests.ps1` checks that `Murmur.iss` stays in step with the app: the single-instance name, the model, the start-at-login entry, GenieX's folders and the files it includes.
