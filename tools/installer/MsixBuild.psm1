# Helpers for Build-Msix.ps1, kept apart so they can be tested anywhere.

# Microsoft's packaging tools (makeappx.exe, signtool.exe), pinned to one
# version and checked against this SHA-256 when -FetchBuildTools downloads them.
$script:BuildToolsVersion = '10.0.28000.3231'
$script:BuildToolsSha256 = '8a4264ae5b6294fbe74718f954fe276a5ee88c0df2b2483a6e5f53ce2be963d0'

function Get-BuildToolsPin {
    [pscustomobject]@{
        Version = $script:BuildToolsVersion
        Sha256  = $script:BuildToolsSha256
        Url     = "https://api.nuget.org/v3-flatcontainer/microsoft.windows.sdk.buildtools/$($script:BuildToolsVersion)/microsoft.windows.sdk.buildtools.$($script:BuildToolsVersion).nupkg"
    }
}

function Get-MsixVersion {
    <# "0.5.0" (the app's <Version>) becomes "0.5.0.0"; MSIX wants four numbers of 0..65535. #>
    param([Parameter(Mandatory)][string]$Version)
    $parts = @($Version.Trim() -split '\.')
    if ($parts.Count -lt 1 -or $parts.Count -gt 4) { throw "Version '$Version' must have one to four numbers." }
    foreach ($p in $parts) {
        if ($p -notmatch '^\d+$' -or [int64]$p -gt 65535) { throw "Version '$Version' must be numbers from 0 to 65535 separated by dots." }
    }
    while ($parts.Count -lt 4) { $parts += '0' }
    ($parts | ForEach-Object { [string][int]$_ }) -join '.'
}

function Get-ProjectVersion {
    <# Reads <Version> from a .csproj. #>
    param([Parameter(Mandatory)][string]$ProjectPath)
    [xml]$xml = Get-Content -Raw -LiteralPath $ProjectPath
    $v = @($xml.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ }) | Select-Object -First 1
    if (-not $v) { throw "No <Version> in $ProjectPath." }
    [string]$v
}

function Test-PublisherName {
    <# A publisher is a certificate subject such as "CN=Murmur Local". #>
    param([string]$Publisher)
    return ($Publisher -match '^CN=[^,"<>&]+(,\s*[A-Z]+=[^,"<>&]+)*$')
}

function Expand-ManifestTemplate {
    <# Fills {{VERSION}} and {{PUBLISHER}}; fails if a token is left or the XML doesn't parse. #>
    param([Parameter(Mandatory)][string]$Template, [Parameter(Mandatory)][string]$Version, [Parameter(Mandatory)][string]$Publisher)
    if (-not (Test-PublisherName $Publisher)) { throw "Publisher '$Publisher' must look like CN=Name." }
    $out = $Template.Replace('{{VERSION}}', (Get-MsixVersion $Version)).Replace('{{PUBLISHER}}', $Publisher)
    if ($out -match '\{\{[A-Z]+\}\}') { throw "The manifest still has a {{...}} token: $($Matches[0])." }
    [void][xml]$out
    $out
}

function Find-PackagingTool {
    <#
    Finds makeappx.exe or signtool.exe: first in the downloaded build tools folder,
    then in an installed Windows SDK. Prefers the ARM64 build, then x64 (runs
    under emulation on Windows on ARM). Newest version first.
    #>
    param([Parameter(Mandatory)][ValidateSet('makeappx.exe', 'signtool.exe')][string]$Name,
          [string[]]$Roots = @())
    foreach ($root in $Roots) {
        if (-not $root -or -not (Test-Path -LiteralPath $root)) { continue }
        foreach ($arch in 'arm64', 'x64') {
            $hit = Get-ChildItem -LiteralPath $root -Directory -ErrorAction SilentlyContinue |
                Where-Object { $_.Name -match '^\d+(\.\d+){3}$' } |
                Sort-Object { [version]$_.Name } -Descending |
                ForEach-Object { Join-Path (Join-Path $_.FullName $arch) $Name } |
                Where-Object { Test-Path -LiteralPath $_ } |
                Select-Object -First 1
            if ($hit) { return $hit }
        }
    }
    $null
}

Export-ModuleMember -Function Get-BuildToolsPin, Get-MsixVersion, Get-ProjectVersion, Test-PublisherName, Expand-ManifestTemplate, Find-PackagingTool
