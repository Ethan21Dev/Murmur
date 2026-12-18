# Mock run of the whole gate script against a fake geniex (tests/mock/geniex).
# Linux/macOS only (the fake geniex is a pwsh script with a shebang); the
# laptop runs the real thing instead. Run:
#   pwsh -File tools/npu-gate/tests/Invoke-NpuGate.Mock.Tests.ps1
$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -eq 'Win32NT') { Write-Host 'Mock test is for Linux/macOS; skipped on Windows.'; exit 0 }

$gate = Join-Path $PSScriptRoot '..' 'Invoke-NpuGate.ps1'
$fake = Join-Path $PSScriptRoot 'mock' 'geniex'
& chmod +x $fake
Import-Module (Join-Path $PSScriptRoot '..' 'NpuGate.psm1') -Force

# A short silent 16 kHz mono WAV; the fake geniex does not listen to it.
function New-SilentWav([string]$Path) {
    $rate = 16000; $len = 16000
    $ms = New-Object System.IO.MemoryStream; $w = New-Object System.IO.BinaryWriter($ms)
    $w.Write([Text.Encoding]::ASCII.GetBytes('RIFF')); $w.Write([uint32](36 + $len)); $w.Write([Text.Encoding]::ASCII.GetBytes('WAVE'))
    $w.Write([Text.Encoding]::ASCII.GetBytes('fmt ')); $w.Write([uint32]16); $w.Write([uint16]1); $w.Write([uint16]1)
    $w.Write([uint32]$rate); $w.Write([uint32]($rate * 2)); $w.Write([uint16]2); $w.Write([uint16]16)
    $w.Write([Text.Encoding]::ASCII.GetBytes('data')); $w.Write([uint32]$len); $w.Write((New-Object byte[] $len)); $w.Flush()
    [IO.File]::WriteAllBytes($Path, $ms.ToArray())
}

$failures = New-Object System.Collections.Generic.List[string]
$port = 18999
function Invoke-Case([string]$Name, [string]$Mode, [int]$ExpectExit, [string[]]$Expect, [double]$TargetMs = 1000, [string[]]$Extra = @()) {
    $dir = Join-Path ([IO.Path]::GetTempPath()) ("murmur-gate-mock-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $dir | Out-Null
    Remove-Item -Force -ErrorAction SilentlyContinue (Join-Path ([IO.Path]::GetTempPath()) "murmur-mock-pulled-$port")
    $wav = Join-Path $dir 'in.wav'; New-SilentWav $wav
    $env:MURMUR_GATE_MOCK = '1'; $env:MOCK_GENIEX_MODE = $Mode; $env:MOCK_GENIEX_PORT = "$port"
    try {
        $out = & pwsh -NoProfile -File $gate -WavPath $wav -ExpectedText 'What is the weather today' `
            -GeniexPath $fake -ServerUrl "http://127.0.0.1:$port" -ServerMode Restart -Runs 3 `
            -TargetMs $TargetMs -OutDir (Join-Path $dir 'run') -TimeoutSec 30 -NoPrompt -StateFile (Join-Path $dir 'state.json') @Extra *>&1 | Out-String
        $code = $LASTEXITCODE
    }
    finally {
        Get-Process pwsh -ErrorAction SilentlyContinue | Where-Object { $_.CommandLine -match 'mock/geniex serve' } | Stop-Process -Force -ErrorAction SilentlyContinue
    }
    if ($code -ne $ExpectExit) { $failures.Add("$Name : exit $code, expected $ExpectExit`n$out") ; return }
    foreach ($e in $Expect) { if ($out -notmatch $e) { $failures.Add("$Name : output lacks /$e/`n$out"); return } }
    if (-not (Test-Path (Join-Path $dir 'run' 'summary.txt'))) { $failures.Add("$Name : no summary.txt") }
    Write-Host "ok - $Name"
    $script:port++
}

Invoke-Case 'NPU run passes' 'npu' 0 @('NPU GATE: PASS', '\[PASS\s*\] CLI transcript \(info\): "What is the weather today\?"', 'SPEED .*: PASS', '\[PASS\s*\] Server on NPU', '\[OK\s*\] GGML_HEXAGON_HOSTBUF=0', 'Hexagon arch: v73', 'M2 can start')
Invoke-Case 'weak CLI transcript is info only' 'cliwrong' 0 @('NPU GATE: PASS', '\[WARN\s*\] CLI transcript \(info\)', '\[PASS\s*\] Server transcript')
Invoke-Case 'CPU fallback fails' 'cpu' 1 @('NPU GATE: FAIL', '\[FAIL\s*\] CLI on NPU', 'Whisper backup')
Invoke-Case 'answering instead of transcribing fails' 'answer' 1 @('NPU GATE: FAIL', 'answered instead of transcribing')
Invoke-Case 'slow run misses speed target' 'npu' 0 @('NPU GATE: PASS', 'SPEED .*: FAIL', 'Whisper backup becomes the default') 50
Invoke-Case 'missing model stops before inference' 'missing' 1 @('not downloaded yet', '\[FAIL\s*\] Model check', 'geniex pull google/gemma-4-E2B')
Invoke-Case 'missing model is pulled with -PullIfMissing' 'missing' 0 @('Downloading\.\.\. 100%', 'NPU GATE: PASS') 1000 @('-PullIfMissing')
Invoke-Case 'hung CLI step times out with a FAIL summary' 'hang' 1 @('still running: \d+ s .*loading model weights', '\[FAIL\s*\] CLI cold run: geniex infer did not finish in 15 s', 'InferTimeoutSec') 1000 @('-InferTimeoutSec', '15')

# Restart once, then a UseExisting run against that same server: it should
# trust the recorded server for the NPU and HOSTBUF checks.
& {
    $name = 'UseExisting trusts a server the gate started'
    $dir = Join-Path ([IO.Path]::GetTempPath()) ("murmur-gate-mock-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $dir | Out-Null
    $wav = Join-Path $dir 'in.wav'; New-SilentWav $wav
    $env:MURMUR_GATE_MOCK = '1'; $env:MOCK_GENIEX_MODE = 'npu'; $env:MOCK_GENIEX_PORT = "$port"
    $common = @('-WavPath', $wav, '-ExpectedText', 'What is the weather today', '-GeniexPath', $fake,
        '-ServerUrl', "http://127.0.0.1:$port", '-Runs', '2', '-TimeoutSec', '30', '-NoPrompt', '-SkipCli',
        '-StateFile', (Join-Path $dir 'state.json'))
    try {
        $out1 = & pwsh -NoProfile -File $gate @common -ServerMode Restart -OutDir (Join-Path $dir 'run1') *>&1 | Out-String
        $out2 = & pwsh -NoProfile -File $gate @common -ServerMode UseExisting -OutDir (Join-Path $dir 'run2') *>&1 | Out-String
    }
    finally {
        Get-Process pwsh -ErrorAction SilentlyContinue | Where-Object { $_.CommandLine -match 'mock/geniex serve' } | Stop-Process -Force -ErrorAction SilentlyContinue
    }
    $ok = $true
    foreach ($e in @('started by an earlier gate run', '\[PASS\s*\] Server on NPU', '\[OK\s*\] GGML_HEXAGON_HOSTBUF=0')) {
        if ($out2 -notmatch $e) { $failures.Add("$name : output lacks /$e/`n$out2"); $ok = $false; break }
    }
    if ($ok -and $out2 -match 'Stopping') { $failures.Add("$name : UseExisting restarted the server`n$out2"); $ok = $false }
    if ($ok) { Write-Host "ok - $name" }
    $script:port++
}

if ($failures.Count -gt 0) { $failures | ForEach-Object { Write-Host "FAIL: $_" -ForegroundColor Red }; exit 1 }
Write-Host 'All mock cases passed.'
exit 0
