<#
.SYNOPSIS
    Builds Murmur-Setup-<version>-arm64.exe, the installer people download.

.DESCRIPTION
    1. Publishes Murmur for win-arm64, self-contained (people don't need .NET).
    2. Runs Inno Setup's compiler (ISCC.exe) on installer\Murmur.iss.

    Output: artifacts\installer\Murmur-Setup-<version>-arm64.exe

    Needs the .NET 10 SDK and Inno Setup 6.3 or later. The "Installer" GitHub
    Actions workflow runs this same script on a Windows runner, so you don't
    have to install Inno Setup on your own computer.

    It builds the file only. It doesn't sign, upload or publish anything.
#>
[CmdletBinding()]
param(
    # Defaults to <Version> in src\Murmur.App\Murmur.App.csproj.
    [string]$Version,
    # Full path to ISCC.exe if it isn't in the usual places.
    [string]$IsccPath
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$project = Join-Path $repo 'src\Murmur.App\Murmur.App.csproj'
if (-not $Version) {
    [xml]$xml = Get-Content -Raw -LiteralPath $project
    $Version = @($xml.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0]
}
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Version '$Version' should look like 1.0.0." }

$publish = Join-Path $repo 'artifacts\publish'
$output = Join-Path $repo 'artifacts\installer'

if (-not $IsccPath) {
    $IsccPath = @(
        (Get-Command ISCC.exe -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source)
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe')
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    ) | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
}
if (-not $IsccPath) { throw "Inno Setup's ISCC.exe wasn't found. Install Inno Setup 6.3 or later, pass -IsccPath, or use the Installer workflow on GitHub." }

Write-Host "==> Publishing Murmur $Version for win-arm64 (self-contained)" -ForegroundColor Cyan
if (Test-Path $publish) { Remove-Item -Recurse -Force $publish }
& dotnet publish $project -c Release -r win-arm64 --self-contained true -p:Version=$Version -o $publish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)." }
Get-ChildItem -LiteralPath $publish -Filter *.pdb | Remove-Item -Force

Write-Host "==> Building the installer with $IsccPath" -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path $output | Out-Null
& $IsccPath "/DAppVersion=$Version" "/DPublishDir=$publish" "/DOutputDir=$output" (Join-Path $PSScriptRoot 'Murmur.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed ($LASTEXITCODE)." }

$exe = Join-Path $output "Murmur-Setup-$Version-arm64.exe"
if (-not (Test-Path $exe)) { throw "Expected $exe, but it isn't there." }
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $exe).Hash.ToLowerInvariant()
Set-Content -LiteralPath "$exe.sha256" -Value "$hash  $(Split-Path -Leaf $exe)" -Encoding ascii
Write-Host ''
Write-Host "Built: $exe" -ForegroundColor Green
Write-Host "SHA-256: $hash"
