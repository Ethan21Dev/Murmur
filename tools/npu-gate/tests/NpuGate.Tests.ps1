# Dependency-free tests for NpuGate.psm1. No Pester needed.
# Run:  pwsh -File tools/npu-gate/tests/NpuGate.Tests.ps1
#   or: powershell -ExecutionPolicy Bypass -File tools\npu-gate\tests\NpuGate.Tests.ps1
# Exits 0 when every test passes, 1 otherwise.

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot '..\NpuGate.psm1') -Force

$script:Passed = 0
$script:Failed = New-Object System.Collections.Generic.List[string]

function It {
    param([string]$Name, [scriptblock]$Body)
    try { & $Body; $script:Passed++ }
    catch { $script:Failed.Add("$Name -> $($_.Exception.Message)") }
}
function Assert-Equal { param($Expected, $Actual, [string]$What = '')
    if ($Expected -ne $Actual) { throw "Expected '$Expected' but got '$Actual' $What" } }
function Assert-True { param($Value, [string]$What = 'condition') if (-not $Value) { throw "Expected true: $What" } }
function Assert-False { param($Value, [string]$What = 'condition') if ($Value) { throw "Expected false: $What" } }

function New-TestWav {
    param([int]$SampleRate = 16000, [int]$Channels = 1, [int]$Bits = 16, [double]$Seconds = 1.5)
    $byteRate = $SampleRate * $Channels * $Bits / 8
    $dataLen = [int]($byteRate * $Seconds)
    $ms = New-Object System.IO.MemoryStream
    $w = New-Object System.IO.BinaryWriter($ms)
    $w.Write([Text.Encoding]::ASCII.GetBytes('RIFF')); $w.Write([uint32](36 + $dataLen))
    $w.Write([Text.Encoding]::ASCII.GetBytes('WAVE'))
    $w.Write([Text.Encoding]::ASCII.GetBytes('fmt ')); $w.Write([uint32]16)
    $w.Write([uint16]1); $w.Write([uint16]$Channels); $w.Write([uint32]$SampleRate)
    $w.Write([uint32]$byteRate); $w.Write([uint16]($Channels * $Bits / 8)); $w.Write([uint16]$Bits)
    $w.Write([Text.Encoding]::ASCII.GetBytes('data')); $w.Write([uint32]$dataLen)
    $w.Write((New-Object byte[] $dataLen))
    $w.Flush()
    return $ms.ToArray()
}

# --- word normalisation and scoring ---
It 'normalises case and punctuation' {
    $w = Get-NormalizedWords 'What is the WEATHER, today?!'
    Assert-Equal 5 $w.Count
    Assert-Equal 'weather' $w[3]
}
It 'keeps apostrophes inside words' {
    $w = Get-NormalizedWords "It's Ethan's 'quoted' day"
    Assert-Equal "it's" $w[0]; Assert-Equal "ethan's" $w[1]; Assert-Equal 'quoted' $w[2]
}
It 'empty text gives no words' { Assert-Equal 0 (Get-NormalizedWords '').Count }
It 'perfect transcript scores 1' {
    $r = Compare-Transcript 'What is the weather today' 'What is the weather today?'
    Assert-Equal 1 $r.Score; Assert-Equal 0 $r.Wer
}
It 'one wrong word of five scores 0.8' {
    Assert-Equal 0.8 (Compare-Transcript 'What is the weather today' 'What is the feather today').Score
}
It 'missing and extra words count as edits' {
    $r = Compare-Transcript 'a b c d' 'a c d e f'
    Assert-Equal 3 $r.EditDistance
}
It 'empty transcript scores 0' { Assert-Equal 0 (Compare-Transcript 'What is the weather today' '').Score }
It 'score never goes below zero' {
    Assert-Equal 0 (Compare-Transcript 'hi' 'one two three four five six').Score
}

# --- answered instead of transcribed ---
It 'a correct transcript is not an answer' {
    Assert-False (Test-LooksLikeAnswer 'What is the weather today' 'What is the weather today?')
}
It 'a weather answer is caught' {
    Assert-True (Test-LooksLikeAnswer 'What is the weather today' 'The weather today is sunny.')
}
It 'an assistant refusal is caught' {
    Assert-True (Test-LooksLikeAnswer 'What is the weather today' "I'm sorry, I don't have real-time weather data.")
}
It 'a long chatty reply is caught' {
    Assert-True (Test-LooksLikeAnswer 'Send the file' 'Sure thing. I will send the file right away and let you know once it has arrived safely.')
}
It 'an empty reply is not flagged as an answer' { Assert-False (Test-LooksLikeAnswer 'x' '') }

# --- output cleanup ---
It 'strips think blocks, labels and quotes' {
    Assert-Equal 'Hello there.' (ConvertFrom-ModelOutput "<think>hmm</think>`nTranscript: `"Hello there.`"")
}
It 'leaves plain text alone' { Assert-Equal 'Hi.' (ConvertFrom-ModelOutput '  Hi.  ') }
It 'cli transcript drops log lines' {
    $out = @(
        'ggml-hex: Hexagon Arch version v73',
        'llama_model_loader: loaded meta data',
        '[INFO] model loaded in 2.1 s',
        'What is the weather today?',
        'eval time = 120 ms'
    ) -join "`n"
    $t = Get-CliTranscript -Stdout $out -Expected 'What is the weather today'
    Assert-Equal 'What is the weather today?' $t.Joined
    Assert-Equal 'What is the weather today?' $t.Best
}
It 'cli transcript picks the best line when a banner slips through' {
    $out = "Welcome to the GenieX chat`nWhat is the weather today?"
    $t = Get-CliTranscript -Stdout $out -Expected 'What is the weather today'
    Assert-Equal 'What is the weather today?' $t.Best
}

It 'cli transcript strips spinner frames redrawn with carriage returns' {
    $globe = [char]::ConvertFromUtf32(0x1F30D)
    $out = "$globe loading model...`r$globe loading model...`rWhat is the weather today?ding...`r`n"
    $t = Get-CliTranscript -Stdout $out -Expected 'What is the weather today'
    Assert-Equal 'What is the weather today?' $t.Best
    Assert-Equal 'What is the weather today?' $t.Joined
    Assert-False ($t.Best -match "`r") 'no CR left'
    Assert-Equal 1 (Compare-Transcript -Expected 'What is the weather today' -Actual $t.Best).Score
}
It 'spinner text alone is dropped' {
    Assert-Equal '' (Remove-SpinnerText 'Loading model...')
    Assert-Equal '' (Remove-SpinnerText ([string][char]0x280B + ' 45%'))
    Assert-Equal 'Hello there.' (Remove-SpinnerText 'Hello there.')
    Assert-Equal 'Well...' (Remove-SpinnerText 'Well...')
}

# --- NPU evidence ---
It 'finds NPU use in Hexagon init lines' {
    $log = @(
        'ggml-hex: Hexagon backend (experimental) : allocating new registry : ndev 1',
        'ggml-hex: Hexagon Arch version v73',
        'ggml-hex: allocating new session: HTP0',
        'load_tensors:         HTP0 model buffer size =   504.26 MiB'
    ) -join "`r`n"
    $r = Find-NpuEvidence $log
    Assert-True ($r.OnNpu -eq $true) 'OnNpu'
    Assert-Equal 'v73' $r.ArchVersion
    Assert-Equal 4 $r.Evidence.Count
}
It 'no Hexagon lines means CPU fallback' {
    $r = Find-NpuEvidence "llama_model_loader: loaded`nload_tensors: CPU model buffer size = 3000 MiB"
    Assert-True ($r.OnNpu -eq $false) 'OnNpu false'
    Assert-True ($r.Problems.Count -ge 1) 'problem listed'
}
It 'an HTP error fails even with an init line' {
    $r = Find-NpuEvidence "ggml-hex: Hexagon Arch version v73`nHTP0 buffer mapping failed"
    Assert-True ($r.OnNpu -eq $false) 'OnNpu false'
}
It 'missing HTP device fails' {
    Assert-True ((Find-NpuEvidence "Device 'HTP0' not found").OnNpu -eq $false) 'OnNpu false'
}
It 'audio skipped warning fails' {
    $r = Find-NpuEvidence "ggml-hex: allocating new session: HTP0`nmodel does not support audio input; skipping 1 audio file(s)"
    Assert-True ($r.OnNpu -eq $false) 'OnNpu false'
}
It 'zero offloaded layers fails' {
    Assert-True ((Find-NpuEvidence "ggml-hex: Hexagon Arch version v73`nload_tensors: offloaded 0/35 layers to GPU").OnNpu -eq $false) 'OnNpu false'
}
It 'empty log is unknown' { Assert-True ($null -eq (Find-NpuEvidence '').OnNpu) 'null' }

# --- HOSTBUF ---
It 'gate-started server with HOSTBUF=0 is OK' { Assert-Equal 'OK' (Get-HostbufStatus $true '0' $null $null).Status }
It 'gate-started server without HOSTBUF=0 warns' { Assert-Equal 'WARN' (Get-HostbufStatus $true '1' $null $null).Status }
It 'existing server with user env 0 is unverified' { Assert-Equal 'UNVERIFIED' (Get-HostbufStatus $false $null '0' $null).Status }
It 'existing server with machine env 0 is unverified' { Assert-Equal 'UNVERIFIED' (Get-HostbufStatus $false $null '' '0').Status }
It 'cli transcript drops emoji encoding frames on their own lines' {
    $e = [char]::ConvertFromUtf32(0x1F30E); $w = [char]::ConvertFromUtf32(0x1F30F); $g = [char]::ConvertFromUtf32(0x1F30D)
    $out = "${e}encoding...`n${w}encoding...`n${g}encoding...`n${e}encoding...`n`nWhat is the weather today?"
    $t = Get-CliTranscript -Stdout $out -Expected 'What is the weather today'
    Assert-Equal 'What is the weather today?' $t.Joined
    Assert-Equal 1 (Compare-Transcript -Expected 'What is the weather today' -Actual $t.Best).Score
}
It 'evidence is trimmed to the ggml-hex part without colour codes' {
    $esc = [char]27
    $line = "${esc}[2mDec 17 18:44:04.405${esc}[0m DBG [2mgo\ml.go:271[0m [ML] [plugin.cpp:83] ggml-hex: HTP0 new session : session-id 0 domain-id 3"
    Assert-Equal 'ggml-hex: HTP0 new session : session-id 0 domain-id 3' (Format-Evidence $line)
    Assert-True ((Format-Evidence ('x' * 300)).Length -le 160) 'max length'
}
$stateStart = [datetime]'2026-12-17T18:39:00Z'
$state = New-ServerState -ProcessId 4242 -ProcessStart $stateStart -ServerUrl 'http://127.0.0.1:18181/' -Hostbuf '0' -LogLevel 'debug' -OutLog 'o.log' -ErrLog 'e.log'
$state = $state | ConvertTo-Json | ConvertFrom-Json
It 'recorded server that is still running is trusted' {
    Assert-True (Test-ServerState $state 'http://127.0.0.1:18181' $stateStart @(4242)).Trusted 'trusted'
    Assert-True (Test-ServerState $state 'http://127.0.0.1:18181' $stateStart @()).Trusted 'listening pids unknown'
}
It 'recorded server is not trusted when gone, reused or elsewhere' {
    Assert-False (Test-ServerState $null 'http://127.0.0.1:18181' $stateStart).Trusted 'no state'
    Assert-False (Test-ServerState $state 'http://127.0.0.1:18181' $null).Trusted 'not running'
    Assert-False (Test-ServerState $state 'http://127.0.0.1:18181' $stateStart.AddMinutes(5)).Trusted 'pid reused'
    Assert-False (Test-ServerState $state 'http://127.0.0.1:9999' $stateStart).Trusted 'other url'
    Assert-False (Test-ServerState $state 'http://127.0.0.1:18181' $stateStart @(77)).Trusted 'other listener'
}
It 'hostbuf from a trusted recorded server' {
    Assert-Equal 'OK' (Get-HostbufFromState $state).Status
    Assert-Equal $null (Get-HostbufFromState $null)
}
It 'existing server without env warns' { Assert-Equal 'WARN' (Get-HostbufStatus $false $null $null $null).Status }
It 'user env overrides machine env' { Assert-Equal 'WARN' (Get-HostbufStatus $false $null '1' '0').Status }

# --- median ---
It 'median of odd count' { Assert-Equal 3 (Get-Median @(5, 1, 3)) }
It 'median of even count' { Assert-Equal 2.5 (Get-Median @(4, 1, 3, 2)) }
It 'median of nothing is null' { Assert-True ($null -eq (Get-Median @())) 'null' }

# --- request body ---
It 'request body carries input_audio as a base64 wav data url' {
    $wav = New-TestWav -Seconds 0.1
    $json = New-TranscribeRequestBody -Model 'google/gemma-4-E2B-it-qat-q4_0-gguf' -WavBytes $wav
    $o = $json | ConvertFrom-Json
    Assert-Equal 'google/gemma-4-E2B-it-qat-q4_0-gguf' $o.model
    Assert-Equal 0 $o.temperature
    Assert-Equal 'system' $o.messages[0].role
    Assert-True ($o.messages[0].content -match 'do not answer questions') 'system prompt holds to transcription'
    $audio = $o.messages[1].content | Where-Object { $_.type -eq 'input_audio' }
    Assert-True ($audio.input_audio.data.StartsWith('data:audio/wav;base64,')) 'data url'
    $decoded = [Convert]::FromBase64String($audio.input_audio.data.Substring('data:audio/wav;base64,'.Length))
    Assert-Equal $wav.Length $decoded.Length
}

# --- response parsing ---
It 'reads string content and ignores reasoning' {
    $resp = '{"choices":[{"message":{"role":"assistant","content":"What is the weather today?","reasoning_content":"thinking..."}}]}' | ConvertFrom-Json
    Assert-Equal 'What is the weather today?' (Get-ChatContent $resp)
}
It 'reads array content parts' {
    $resp = '{"choices":[{"message":{"content":[{"type":"text","text":"Hello "},{"type":"text","text":"world"}]}}]}' | ConvertFrom-Json
    Assert-Equal 'Hello world' (Get-ChatContent $resp)
}
It 'empty choices give empty text' { Assert-Equal '' (Get-ChatContent ('{"choices":[]}' | ConvertFrom-Json)) }

# --- WAV header ---
It 'reads a 16 kHz mono wav header' {
    $i = Read-WavInfo (New-TestWav -SampleRate 16000 -Seconds 1.5)
    Assert-Equal 16000 $i.SampleRate; Assert-Equal 1 $i.Channels; Assert-Equal 16 $i.BitsPerSample
    Assert-Equal 1.5 $i.DurationSec
}
It 'rejects bytes that are not a wav' { Assert-True ($null -eq (Read-WavInfo ([Text.Encoding]::ASCII.GetBytes('ID3' + ('x' * 60))))) 'null' }

# --- argument quoting ---
It 'plain args are not quoted' { Assert-Equal 'infer' (ConvertTo-WindowsArgument 'infer') }
It 'args with spaces are quoted' { Assert-Equal '"Audio: C:\a b\x.wav"' (ConvertTo-WindowsArgument 'Audio: C:\a b\x.wav') }
It 'embedded quotes are escaped' { Assert-Equal '"say \"hi\""' (ConvertTo-WindowsArgument 'say "hi"') }
It 'trailing backslash before closing quote is doubled' { Assert-Equal '"C:\a b\\"' (ConvertTo-WindowsArgument 'C:\a b\') }
It 'empty arg becomes empty quotes' { Assert-Equal '""' (ConvertTo-WindowsArgument '') }
It 'joins a full command line' {
    Assert-Equal 'infer m --compute npu -p "Transcribe. Audio: C:\x.wav"' (Join-WindowsArguments @('infer', 'm', '--compute', 'npu', '-p', 'Transcribe. Audio: C:\x.wav'))
}

# --- model list ---
It 'finds the exact model in geniex list' {
    $r = Test-ModelListed "NAME  PRECISION`ngoogle/gemma-4-E2B-it-qat-q4_0-gguf  Q4_0" 'google/gemma-4-E2B-it-qat-q4_0-gguf'
    Assert-Equal 'Exact' $r.Status
}
It 'ignores a precision suffix on the model name' {
    Assert-Equal 'Exact' (Test-ModelListed 'google/gemma-4-E2B-it-qat-q4_0-gguf' 'google/gemma-4-E2B-it-qat-q4_0-gguf:Q4_0').Status
}
It 'reports a similar name without the org' {
    $r = Test-ModelListed "gemma-4-E2B-it-qat-q4_0-gguf   4.0 GiB" 'google/gemma-4-E2B-it-qat-q4_0-gguf'
    Assert-Equal 'Similar' $r.Status; Assert-Equal 1 $r.Lines.Count
}
It 'reports a similar gemma 4 E2B build' {
    Assert-Equal 'Similar' (Test-ModelListed 'unsloth/gemma-4-E2B-GGUF Q4_0' 'google/gemma-4-E2B-it-qat-q4_0-gguf').Status
}
It 'reports a missing model' {
    Assert-Equal 'Missing' (Test-ModelListed "ai-hub-models/Qwen3-4B-Instruct-2507" 'google/gemma-4-E2B-it-qat-q4_0-gguf').Status
}
It 'empty list is missing' { Assert-Equal 'Missing' (Test-ModelListed '' 'google/gemma-4-E2B-it-qat-q4_0-gguf').Status }

# --- last log line ---
It 'last log line skips blank lines' { Assert-Equal 'loading 40%' (Get-LastLogLine "start`r`nloading 40%`r`n`r`n") }
It 'last log line handles progress bars with carriage returns' { Assert-Equal '[####  ] 62%' (Get-LastLogLine "[#   ] 10%`r[####  ] 62%") }
It 'last log line is trimmed to fit' { Assert-Equal 20 (Get-LastLogLine ('x' * 50) -MaxLength 20).Length }
It 'last log line of nothing is empty' { Assert-Equal '' (Get-LastLogLine '') }

# --- verdict ---
function C($s) { [pscustomobject]@{ Name = 'x'; Status = $s; Detail = '' } }
It 'all gate checks pass and speed passes' {
    $v = Get-GateVerdict @((C PASS), (C PASS), (C PASS), (C PASS)) (C PASS)
    Assert-Equal 'PASS' $v.Gate; Assert-True ($v.Next -match 'M2 can start') 'next step'
}
It 'gate passes but speed fails points to the Whisper backup' {
    $v = Get-GateVerdict @((C PASS), (C PASS), (C PASS), (C PASS)) (C FAIL)
    Assert-Equal 'PASS' $v.Gate; Assert-True ($v.Next -match 'Whisper') 'next step'
}
It 'any failed gate check fails the gate' {
    Assert-Equal 'FAIL' (Get-GateVerdict @((C PASS), (C FAIL), (C UNKNOWN), (C PASS)) (C PASS)).Gate
}
It 'unknown server NPU makes the gate incomplete' {
    Assert-Equal 'INCOMPLETE' (Get-GateVerdict @((C PASS), (C PASS), (C PASS), (C UNKNOWN)) (C PASS)).Gate
}
It 'gate verdict ignores the info-only CLI transcript' {
    # Gate checks are CLI on NPU, server transcript, server on NPU; a WARN
    # CLI transcript is listed in the summary but not passed in.
    $v = Get-GateVerdict @((C PASS), (C PASS), (C PASS)) (C PASS)
    Assert-Equal 'PASS' $v.Gate
    $s = Format-GateSummary -Checks @((C WARN), (C PASS)) -Verdict $v -Facts @{ Model = 'm' }
    Assert-True ($s -match 'NPU GATE: PASS') 'gate line'
}
It 'summary prints the verdict lines' {
    $v = Get-GateVerdict @((C PASS)) (C PASS)
    $s = Format-GateSummary -Checks @((C PASS)) -Verdict $v -Facts @{ Model = 'm' }
    Assert-True ($s -match 'NPU GATE: PASS') 'gate line'
    Assert-True ($s -match 'Model: m') 'facts'
}
It 'defaults use the planned model, server and target' {
    $d = Get-GateDefaults
    Assert-Equal 'google/gemma-4-E2B-it-qat-q4_0-gguf' $d.Model
    Assert-Equal 'http://127.0.0.1:18181' $d.ServerUrl
    Assert-Equal 1000 $d.TargetMs
    Assert-Equal 5 (Get-NormalizedWords $d.Sentence).Count
}

Write-Host ("{0} passed, {1} failed" -f $script:Passed, $script:Failed.Count)
foreach ($f in $script:Failed) { Write-Host "FAIL: $f" -ForegroundColor Red }
if ($script:Failed.Count -gt 0) { exit 1 } else { exit 0 }
