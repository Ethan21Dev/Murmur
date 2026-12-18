# Checks that installer\Murmur.iss stays in step with the app. No Pester needed.
# Run:  pwsh -File installer/tests/Installer.Tests.ps1
$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot '..'
$repo = Join-Path $root '..'
$iss = Get-Content -Raw (Join-Path $root 'Murmur.iss')
$failures = New-Object System.Collections.Generic.List[string]
$count = 0
function Check([string]$Name, [scriptblock]$Test) {
    $script:count++
    try { if (-not (& $Test)) { $failures.Add($Name) } } catch { $failures.Add("$Name ($($_.Exception.Message))") }
}
function Read-Repo([string]$Rel) { Get-Content -Raw (Join-Path $repo $Rel) }

Check 'mutex matches the app' {
    $m = [regex]::Match((Read-Repo 'src/Murmur.App/SingleInstance.cs'), 'MutexName = @"([^"]+)"').Groups[1].Value
    $m -and $iss.Contains("#define AppMutexName `"$m`"")
}
Check 'model matches the app default' {
    $m = [regex]::Match((Read-Repo 'src/Murmur.Core/Settings/MurmurSettings.cs'), 'DefaultModel = "([^"]+)"').Groups[1].Value
    $m -and $iss.Contains("#define Model `"$m`"") -and $iss.Contains('#define ModelFolder "' + ($m -replace '/', '\') + '"')
}
Check 'start-at-login value matches the app' {
    (Read-Repo 'src/Murmur.App/StartupRegistration.cs') -match 'ValueName = "Murmur"' -and $iss -match "RegDeleteValue\(HKCU, 'Software\\Microsoft\\Windows\\CurrentVersion\\Run', 'Murmur'\)"
}
Check 'arm64 only, per user' {
    $iss -match '(?m)^ArchitecturesAllowed=arm64\s*$' -and $iss -match '(?m)^PrivilegesRequired=lowest\s*$'
}
Check 'every file the script names exists' {
    $missing = @()
    foreach ($m in [regex]::Matches($iss, '(?m)^(?:WizardImageFile|WizardSmallImageFile|SetupIconFile|InfoBeforeFile)=(.+)$')) {
        foreach ($f in $m.Groups[1].Value.Split(',')) { if (-not (Test-Path (Join-Path $root ($f.Trim() -replace '\\', '/')))) { $missing += $f } }
    }
    foreach ($f in 'THIRD-PARTY-NOTICES.md', 'LICENSE') { if (-not (Test-Path (Join-Path $repo $f))) { $missing += $f } }
    $missing.Count -eq 0
}
Check 'geniex folders match the app' {
    $app = Read-Repo 'src/Murmur.Core/Transcription/GenieXSupervisor.cs'
    ($app -match '"GenieX CLI", "geniex.exe"') -and $iss.Contains('{localappdata}\GenieX CLI\geniex.exe')
}
Check 'install guide link is https on Qualcomm''s GenieX site' { $iss -match '#define GenieXInstallUrl "https://geniex\.aihub\.qualcomm\.com/' }
Check 'model download is offered, not forced' { $iss -match 'Check: OfferModelDownload' -and $iss -match 'pull \{#Model\}' }
Check 'requirements page names the chip and the download size' {
    $t = Get-Content -Raw (Join-Path $root 'before-you-install.txt')
    $t -match 'Snapdragon X Elite' -and $t -match '4 GB' -and $t -match 'take'
}
Check 'project version looks like 1.2.3' {
    [xml]$x = Read-Repo 'src/Murmur.App/Murmur.App.csproj'
    (@($x.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0]) -match '^\d+\.\d+\.\d+$'
}
Check 'build script parses' {
    $e = $null; [void][System.Management.Automation.Language.Parser]::ParseFile((Join-Path $root 'Build-Installer.ps1'), [ref]$null, [ref]$e); $e.Count -eq 0
}

if ($failures.Count) { Write-Host "FAILED $($failures.Count) of ${count}:"; $failures | ForEach-Object { Write-Host "  $_" }; exit 1 }
Write-Host "All $count installer script tests passed."
