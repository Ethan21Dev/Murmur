# Dependency-free tests for MsixBuild.psm1. No Pester needed.
# Run:  pwsh -File tools/installer/tests/MsixBuild.Tests.ps1
# Exits 0 when every test passes, 1 otherwise.
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot '..' 'MsixBuild.psm1') -Force
$failures = New-Object System.Collections.Generic.List[string]
$count = 0
function Check([string]$Name, [scriptblock]$Test) {
    $script:count++
    try { if (-not (& $Test)) { $failures.Add($Name) } } catch { $failures.Add("$Name ($($_.Exception.Message))") }
}
function Throws([scriptblock]$Block) { try { & $Block | Out-Null; $false } catch { $true } }

$root = Join-Path $PSScriptRoot '..'
Check 'version gets four numbers' { (Get-MsixVersion '0.5.0') -eq '0.5.0.0' }
Check 'four-number version kept' { (Get-MsixVersion '1.2.3.4') -eq '1.2.3.4' }
Check 'leading zeros dropped' { (Get-MsixVersion '01.05') -eq '1.5.0.0' }
Check 'text version refused' { Throws { Get-MsixVersion '0.5.0-beta' } }
Check 'too big refused' { Throws { Get-MsixVersion '70000.0.0' } }
Check 'too many parts refused' { Throws { Get-MsixVersion '1.2.3.4.5' } }
Check 'project version read' { (Get-ProjectVersion (Join-Path $root '..' '..' 'src' 'Murmur.App' 'Murmur.App.csproj')) -match '^\d+\.\d+\.\d+$' }
Check 'publisher CN accepted' { Test-PublisherName 'CN=Murmur Local' }
Check 'publisher with O accepted' { Test-PublisherName 'CN=Murmur, O=Example' }
Check 'publisher without CN refused' { -not (Test-PublisherName 'Murmur Local') }
Check 'publisher with quote refused' { -not (Test-PublisherName 'CN=Mur"mur') }

$template = Get-Content -Raw (Join-Path $root 'Package.appxmanifest')
Check 'manifest expands and parses' {
    $x = [xml](Expand-ManifestTemplate -Template $template -Version '0.5.0' -Publisher 'CN=Murmur Local')
    $x.Package.Identity.Version -eq '0.5.0.0' -and $x.Package.Identity.Publisher -eq 'CN=Murmur Local' -and
        $x.Package.Identity.ProcessorArchitecture -eq 'arm64'
}
Check 'manifest has the startup task, off' {
    $x = [xml](Expand-ManifestTemplate -Template $template -Version '0.5.0' -Publisher 'CN=Murmur Local')
    $ns = New-Object Xml.XmlNamespaceManager($x.NameTable)
    $ns.AddNamespace('d', 'http://schemas.microsoft.com/appx/manifest/desktop/windows10')
    $t = $x.SelectSingleNode('//d:StartupTask', $ns)
    $t.TaskId -eq 'MurmurStartup' -and $t.Enabled -eq 'false'
}
Check 'startup task id matches the app' {
    (Get-Content -Raw (Join-Path $root '..' '..' 'src' 'Murmur.App' 'StartupRegistration.cs')) -match 'TaskId = "MurmurStartup"'
}
Check 'manifest icons exist' {
    $x = [xml](Expand-ManifestTemplate -Template $template -Version '0.5.0' -Publisher 'CN=Murmur Local')
    $files = @($x.Package.Properties.Logo) + @($x.Package.Applications.Application.VisualElements.Square150x150Logo, $x.Package.Applications.Application.VisualElements.Square44x44Logo)
    @($files | Where-Object { -not (Test-Path (Join-Path $root ($_ -replace '\\', '/'))) }).Count -eq 0
}
Check 'leftover token refused' { Throws { Expand-ManifestTemplate -Template '<a v="{{OTHER}}"/>' -Version '1' -Publisher 'CN=X' } }
Check 'build tools pinned with a hash' {
    $p = Get-BuildToolsPin
    $p.Sha256 -match '^[0-9a-f]{64}$' -and $p.Url -like 'https://api.nuget.org/*' -and $p.Url -like "*$($p.Version)*"
}

$tmp = Join-Path ([IO.Path]::GetTempPath()) ("msix-tools-" + [guid]::NewGuid().ToString('N'))
foreach ($rel in '10.0.22621.0/x64', '10.0.28000.0/arm64', '10.0.28000.0/x64', 'notaversion/arm64') {
    New-Item -ItemType Directory -Force -Path (Join-Path $tmp $rel) | Out-Null
    Set-Content -Path (Join-Path (Join-Path $tmp $rel) 'makeappx.exe') -Value ''
}
Check 'newest arm64 tool preferred' { (Find-PackagingTool -Name 'makeappx.exe' -Roots @($tmp)) -like '*10.0.28000.0*arm64*makeappx.exe' }
Check 'missing tool is null' { $null -eq (Find-PackagingTool -Name 'signtool.exe' -Roots @($tmp, (Join-Path $tmp 'nope'))) }
Remove-Item -Recurse -Force $tmp

if ($failures.Count) { Write-Host "FAILED $($failures.Count) of ${count}:"; $failures | ForEach-Object { Write-Host "  $_" }; exit 1 }
Write-Host "All $count installer tests passed."
