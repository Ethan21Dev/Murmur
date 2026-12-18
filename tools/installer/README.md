# Murmur installer (ARM64 MSIX)

Most people should use the Setup.exe installer in [installer/](../../installer), which needs no certificate. This MSIX is for people who build and sign Murmur themselves.

`Build-Msix.ps1` builds `artifacts\installer\Murmur-<version>-arm64.msix` on the laptop. The package holds Murmur and its own copy of .NET, so the laptop doesn't need a .NET runtime to run it. GenieX and the speech model stay separate; see [docs/setup.md](../../docs/setup.md).

The script never publishes anything, never installs Murmur and never changes which certificates Windows trusts. It prints those steps for you to run if you choose to.

## What the package does differently from a source build

- **Start at sign-in** is a Windows startup task named Murmur. It shows in Task Manager under Startup apps, and Murmur turns it on or off from its first-run question and from Settings. When the installed Murmur first starts, it removes the old start-at-login entry of a source build, so Murmur doesn't start twice.
- **Same folders as a source build.** The package turns off Windows' file and registry redirection for packaged apps, so settings stay in `%AppData%\Murmur` and logs in `%LocalAppData%\Murmur\logs`. GenieX, which Murmur starts, also sees its own model files as usual. This needs the restricted capability `unvirtualizedResources`, which is fine for an app you install yourself.
- **Microphone.** Windows may list Murmur by name under Settings > Privacy & security > Microphone.

## Build it

Needs the .NET 10 SDK, and `makeappx.exe` from the Windows SDK. Without the Windows SDK, add `-FetchBuildTools`: the script downloads Microsoft's `Microsoft.Windows.SDK.BuildTools` package (version 10.0.28000.3231, checked by SHA-256) from nuget.org into `tools\installer\.buildtools`. Nothing is installed on Windows, and git ignores that folder.

```powershell
cd $HOME\murmur
pwsh -File tools\installer\Build-Msix.ps1 -FetchBuildTools
```

That makes an unsigned package. Windows installs only signed MSIX packages, so it can't be installed yet.

## Signing (your call)

There are two ways to install it on your own laptop. Both change something on Windows, so neither runs without you.

1. **Self-signed certificate.** `-Sign -NewCertificate` makes a code-signing certificate named "CN=Murmur Local" in your own certificate store (`Cert:\CurrentUser\My`) and signs the package with it. Windows then has to trust that certificate, which you do once in an admin PowerShell. That adds it to the computer's Trusted People store, and anything signed with that certificate later is trusted too. The certificate's private key stays in your user store and is never written to the repo.

   ```powershell
   pwsh -File tools\installer\Build-Msix.ps1 -FetchBuildTools -Sign -NewCertificate
   # Admin PowerShell, once:
   Import-Certificate -FilePath $HOME\murmur\artifacts\installer\Murmur-signing.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople
   # Install:
   Add-AppxPackage -Path $HOME\murmur\artifacts\installer\Murmur-0.5.0.0-arm64.msix
   ```

   Later builds sign with the same certificate (drop `-NewCertificate`), and `Add-AppxPackage` updates Murmur in place.

2. **Developer Mode, no certificate.** With Windows Developer Mode on (Settings > System > For developers), you can register the unpacked layout instead: `Add-AppxPackage -Register artifacts\installer\layout\AppxManifest.xml`. Developer Mode relaxes other Windows checks too, which is why it's listed second.

To remove Murmur: Settings > Apps > Installed apps > Murmur > Uninstall, or `Get-AppxPackage Murmur.Dictation | Remove-AppxPackage`. To stop trusting the certificate later, delete "Murmur Local" from Trusted People in `certlm.msc`.

## Tests

`pwsh -File tools/installer/tests/MsixBuild.Tests.ps1` checks the version and publisher rules, the manifest template (it parses, keeps the startup task off and points at icons that exist) and how the packaging tools are found. They run anywhere; packing and signing run only on Windows.
