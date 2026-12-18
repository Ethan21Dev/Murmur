<#
.SYNOPSIS
    Builds Murmur's ARM64 MSIX installer on the laptop.

.DESCRIPTION
    1. Publishes Murmur for win-arm64, self-contained (no .NET install needed).
    2. Lays out the package: the app, the icons and AppxManifest.xml.
    3. Packs it with makeappx.exe into artifacts\installer\Murmur-<version>-arm64.msix.
    4. Only with -Sign: signs it with signtool.exe and a code-signing certificate
       from your own certificate store (Cert:\CurrentUser\My).

    It never publishes anything, never installs the package and never changes
    which certificates Windows trusts. It prints those steps for you to run.

    makeappx.exe and signtool.exe come from the Windows SDK. If you don't have
    it, -FetchBuildTools downloads Microsoft's Microsoft.Windows.SDK.BuildTools
    package (one pinned version, checked by SHA-256) from nuget.org into
    tools\installer\.buildtools, inside the repo. Nothing is installed.

.EXAMPLE
    # Pack only (unsigned; Windows won't install an unsigned MSIX):
    pwsh -File tools\installer\Build-Msix.ps1 -FetchBuildTools

.EXAMPLE
    # Pack and sign, making a self-signed certificate "CN=Murmur Local" the first time:
    pwsh -File tools\installer\Build-Msix.ps1 -FetchBuildTools -Sign -NewCertificate
#>
[CmdletBinding()]
param(
    # Certificate subject the package is signed for. Must match the certificate.
    [string]$Publisher = 'CN=Murmur Local',
    # Defaults to <Version> in src\Murmur.App\Murmur.App.csproj.
    [string]$Version,
    [string]$OutDir,
    # Download makeappx/signtool (Microsoft.Windows.SDK.BuildTools) into tools\installer\.buildtools.
    [switch]$FetchBuildTools,
    # Sign the package with a certificate from Cert:\CurrentUser\My.
    [switch]$Sign,
    # Which certificate to sign with; by default the newest code-signing one whose subject is -Publisher.
    [string]$CertificateThumbprint,
    # With -Sign: make a self-signed code-signing certificate for -Publisher if there is none.
    [switch]$NewCertificate
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'MsixBuild.psm1') -Force

function Step([string]$Text) { Write-Host "==> $Text" -ForegroundColor Cyan }

if ([Environment]::OSVersion.Platform -ne 'Win32NT') { throw 'Build the MSIX on Windows (the laptop).' }
if ($NewCertificate -and -not $Sign) { throw '-NewCertificate only makes sense with -Sign.' }

$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$project = Join-Path $repo 'src\Murmur.App\Murmur.App.csproj'
if (-not $Version) { $Version = Get-ProjectVersion $project }
$msixVersion = Get-MsixVersion $Version
if (-not (Test-PublisherName $Publisher)) { throw "Publisher '$Publisher' must look like CN=Name." }
if (-not $OutDir) { $OutDir = Join-Path $repo 'artifacts\installer' }
$layout = Join-Path $OutDir 'layout'
$msix = Join-Path $OutDir "Murmur-$msixVersion-arm64.msix"
$toolsDir = Join-Path $PSScriptRoot '.buildtools'

# --- Packaging tools -------------------------------------------------------
if ($FetchBuildTools) {
    $pin = Get-BuildToolsPin
    $dest = Join-Path $toolsDir $pin.Version
    if (-not (Test-Path (Join-Path $dest 'bin'))) {
        Step "Downloading Microsoft.Windows.SDK.BuildTools $($pin.Version) from nuget.org"
        New-Item -ItemType Directory -Force -Path $dest | Out-Null
        $nupkg = Join-Path $toolsDir "buildtools-$($pin.Version).zip"
        Invoke-WebRequest -Uri $pin.Url -OutFile $nupkg -UseBasicParsing
        $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $nupkg).Hash.ToLowerInvariant()
        if ($hash -ne $pin.Sha256) {
            Remove-Item -Force $nupkg
            throw "The downloaded build tools don't match the expected SHA-256 ($hash). Nothing was used."
        }
        Expand-Archive -LiteralPath $nupkg -DestinationPath $dest -Force
        Remove-Item -Force $nupkg
    }
}
$roots = @(
    (Get-ChildItem -LiteralPath $toolsDir -Directory -ErrorAction SilentlyContinue | ForEach-Object { Join-Path $_.FullName 'bin' })
    (Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin')
    (Join-Path $env:ProgramFiles 'Windows Kits\10\bin')
) | Where-Object { $_ }
$makeappx = Find-PackagingTool -Name 'makeappx.exe' -Roots $roots
if (-not $makeappx) {
    throw "makeappx.exe wasn't found. Run again with -FetchBuildTools to download Microsoft's packaging tools into tools\installer\.buildtools, or install the Windows SDK."
}

# --- Publish and lay out -----------------------------------------------------
Step "Publishing Murmur $Version for win-arm64 (self-contained)"
if (Test-Path $layout) { Remove-Item -Recurse -Force $layout }
New-Item -ItemType Directory -Force -Path $layout | Out-Null
& dotnet publish $project -c Release -r win-arm64 --self-contained true -p:Version=$Version -o $layout
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)." }
if (-not (Test-Path (Join-Path $layout 'Murmur.exe'))) { throw 'Murmur.exe is missing from the publish output.' }
# Debug symbols aren't needed in the installer.
Get-ChildItem -LiteralPath $layout -Filter *.pdb | Remove-Item -Force

Step 'Adding the icons and the manifest'
Copy-Item -Recurse -Force (Join-Path $PSScriptRoot 'Assets') (Join-Path $layout 'Assets')
$template = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'Package.appxmanifest')
$manifest = Expand-ManifestTemplate -Template $template -Version $msixVersion -Publisher $Publisher
[IO.File]::WriteAllText((Join-Path $layout 'AppxManifest.xml'), $manifest, (New-Object Text.UTF8Encoding($false)))

# --- Pack -------------------------------------------------------------------
Step "Packing $msix"
& $makeappx pack /d $layout /p $msix /o
if ($LASTEXITCODE -ne 0) { throw "makeappx failed ($LASTEXITCODE)." }

# --- Sign (only when asked) -------------------------------------------------
$cerPath = $null
if ($Sign) {
    $signtool = Find-PackagingTool -Name 'signtool.exe' -Roots $roots
    if (-not $signtool) { throw "signtool.exe wasn't found. Run again with -FetchBuildTools." }
    $codeSigning = '1.3.6.1.5.5.7.3.3'
    $cert = if ($CertificateThumbprint) {
        Get-Item -LiteralPath "Cert:\CurrentUser\My\$CertificateThumbprint"
    } else {
        Get-ChildItem Cert:\CurrentUser\My | Where-Object {
            $_.Subject -eq $Publisher -and $_.HasPrivateKey -and $_.NotAfter -gt (Get-Date) -and
            ($_.EnhancedKeyUsageList | Where-Object { $_.ObjectId -eq $codeSigning })
        } | Sort-Object NotAfter -Descending | Select-Object -First 1
    }
    if (-not $cert -and $NewCertificate) {
        Step "Making a self-signed code-signing certificate '$Publisher' in your certificate store (Cert:\CurrentUser\My)"
        $cert = New-SelfSignedCertificate -Type Custom -Subject $Publisher -KeyUsage DigitalSignature `
            -FriendlyName 'Murmur package signing' -CertStoreLocation 'Cert:\CurrentUser\My' `
            -NotAfter (Get-Date).AddYears(2) `
            -TextExtension @("2.5.29.37={text}$codeSigning", '2.5.29.19={text}')
    }
    if (-not $cert) { throw "No code-signing certificate for '$Publisher' in Cert:\CurrentUser\My. Run again with -NewCertificate to make one." }
    if ($cert.Subject -ne $Publisher) { throw "Certificate subject '$($cert.Subject)' doesn't match the publisher '$Publisher'." }

    Step "Signing with $($cert.Subject) ($($cert.Thumbprint))"
    & $signtool sign /fd SHA256 /sha1 $cert.Thumbprint /s My $msix
    if ($LASTEXITCODE -ne 0) { throw "signtool failed ($LASTEXITCODE)." }
    $cerPath = Join-Path $OutDir 'Murmur-signing.cer'
    Export-Certificate -Cert $cert -FilePath $cerPath -Type CERT | Out-Null
}

# --- What's next ------------------------------------------------------------
Write-Host ''
Write-Host "Built: $msix" -ForegroundColor Green
if (-not $Sign) {
    Write-Host 'The package is not signed, and Windows only installs signed MSIX packages. See tools\installer\README.md.'
} else {
    Write-Host "Public certificate: $cerPath"
    Write-Host ''
    Write-Host 'Not done by this script (your call, see tools\installer\README.md):' -ForegroundColor Yellow
    Write-Host '  1. Trust the certificate, once, in an admin PowerShell:'
    Write-Host "       Import-Certificate -FilePath `"$cerPath`" -CertStoreLocation Cert:\LocalMachine\TrustedPeople"
    Write-Host '  2. Install Murmur:'
    Write-Host "       Add-AppxPackage -Path `"$msix`""
}
