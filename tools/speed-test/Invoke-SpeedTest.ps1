<#
.SYNOPSIS
    Measures how fast GenieX writes text and whether it reuses a prompt between requests,
    with and without the GGML_HEXAGON_HOSTBUF=0 workaround Murmur starts it with.

.DESCRIPTION
    Murmur's model time is about 1.3 ms per token the model reads plus about 58 ms per token
    it writes (Dec 18 log), so the writing speed is the main cost of each take. This script:

      1. restarts `geniex serve --think=false` with GGML_HEXAGON_HOSTBUF=0, the way Murmur does,
         and measures writing speed and prompt reuse;
      2. restarts it WITHOUT GGML_HEXAGON_HOSTBUF and measures the same, if it starts and answers;
      3. always puts GenieX back the way Murmur runs it (HOSTBUF=0), even if a step fails or you
         press Ctrl+C;
      4. saves `geniex serve --help` so the other server options can be checked.

    It only talks to GenieX on this laptop. It downloads nothing and changes no settings.
    Quit Murmur first (tray icon > Quit Murmur), because Murmur starts GenieX on its own.

.EXAMPLE
    pwsh -File tools\speed-test\Invoke-SpeedTest.ps1
#>
[CmdletBinding()]
param(
    [string]$ServerUrl = 'http://127.0.0.1:18181',
    [string]$Model = 'google/gemma-4-E2B-it-qat-q4_0-gguf',
    [string]$GeniexPath,
    # Only measure the server that's running now; don't restart it.
    [switch]$NoRestart,
    # Measurements per test; the median is reported.
    [int]$Repeat = 3
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3
$OnWindows = $PSVersionTable.PSEdition -eq 'Desktop' -or $IsWindows
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$outFile = Join-Path ([IO.Path]::GetTempPath()) "murmur-speed-test-$stamp.txt"
$report = [System.Collections.Generic.List[string]]::new()
function Say([string]$Text, [string]$Color = 'Gray') { Write-Host $Text -ForegroundColor $Color; $report.Add($Text) }

# ------------------------------------------------------------------ helpers
function Find-Geniex {
    if ($GeniexPath) {
        if (-not (Test-Path -LiteralPath $GeniexPath)) { throw "geniex not found at $GeniexPath" }
        return (Resolve-Path -LiteralPath $GeniexPath).Path
    }
    $cmd = Get-Command geniex -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($cmd -and $cmd.Source) { return $cmd.Source }
    foreach ($c in @(
            (Join-Path $env:LOCALAPPDATA 'Programs\GenieX\geniex.exe'),
            (Join-Path $env:LOCALAPPDATA 'GenieX\geniex.exe'),
            (Join-Path $env:ProgramFiles 'GenieX\geniex.exe'),
            (Join-Path $env:USERPROFILE '.geniex\bin\geniex.exe'))) {
        if ($c -and (Test-Path -LiteralPath $c)) { return $c }
    }
    throw "Could not find geniex.exe. Pass -GeniexPath <full path>."
}

function Test-ServerUp {
    try { $null = Invoke-RestMethod -Uri "$ServerUrl/v1/models" -TimeoutSec 3; return $true } catch { return $false }
}

function Stop-Server {
    $port = ([Uri]$ServerUrl).Port
    $ids = @()
    try { $ids += Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction Stop | ForEach-Object OwningProcess } catch { }
    try {
        $ids += Get-CimInstance Win32_Process -Filter "Name LIKE 'geniex%'" -ErrorAction Stop |
            Where-Object { $_.CommandLine -match '(?i)\bserve\b' } | ForEach-Object ProcessId
    } catch { }
    foreach ($id in ($ids | Sort-Object -Unique)) {
        if ($OnWindows) { & taskkill.exe /PID $id /T /F 2>&1 | Out-Null } else { Stop-Process -Id $id -Force -ErrorAction SilentlyContinue }
    }
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ((Test-ServerUp) -and $sw.Elapsed.TotalSeconds -lt 15) { Start-Sleep -Milliseconds 500 }
}

function Start-Server([bool]$HostBuf0) {
    Stop-Server
    $old = [Environment]::GetEnvironmentVariable('GGML_HEXAGON_HOSTBUF', 'Process')
    try {
        [Environment]::SetEnvironmentVariable('GGML_HEXAGON_HOSTBUF', $(if ($HostBuf0) { '0' } else { $null }), 'Process')
        $startArgs = @{ FilePath = $script:Geniex; ArgumentList = 'serve --think=false'; PassThru = $true
                   WorkingDirectory = (Split-Path $script:Geniex) }
        if ($OnWindows) { $startArgs.WindowStyle = 'Hidden' }
        $p = Start-Process @startArgs
    }
    finally { [Environment]::SetEnvironmentVariable('GGML_HEXAGON_HOSTBUF', $old, 'Process') }
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while (-not (Test-ServerUp)) {
        if ($p.HasExited) { return "GenieX exited (code $($p.ExitCode)) before it answered" }
        if ($sw.Elapsed.TotalSeconds -gt 120) { return 'GenieX did not answer within 120 s' }
        Start-Sleep -Milliseconds 500
    }
    # The first request loads the model; give it time.
    $warm = Send-Chat -System 'You are a helpful assistant.' -User 'Say OK.' -MaxTokens 1 -TimeoutSec 300
    if (-not $warm.Ok) { return "Model didn't load: $($warm.Error)" }
    return $null
}

function Send-Chat {
    param([string]$System, [string]$User, [int]$MaxTokens, [int]$TimeoutSec = 120, [switch]$CachePrompt)
    $body = [ordered]@{
        model = $Model; temperature = 0; max_tokens = $MaxTokens; stream = $false
        messages = @(@{ role = 'system'; content = $System }, @{ role = 'user'; content = $User })
    }
    if ($CachePrompt) { $body.cache_prompt = $true }
    $json = $body | ConvertTo-Json -Depth 5 -Compress
    $sw = [Diagnostics.Stopwatch]::StartNew()
    try {
        $r = Invoke-WebRequest -Uri "$ServerUrl/v1/chat/completions" -Method Post -TimeoutSec $TimeoutSec `
            -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes($json)) -UseBasicParsing
        $sw.Stop()
        $o = $r.Content | ConvertFrom-Json
        $names = $o.PSObject.Properties.Name
        $usage = if ($names -contains 'usage') { $o.usage } else { $null }
        $text = try { [string]$o.choices[0].message.content } catch { '' }
        [pscustomobject]@{
            Ok = $true; Ms = [math]::Round($sw.Elapsed.TotalMilliseconds)
            In = if ($usage) { $usage.prompt_tokens } else { $null }
            Out = if ($usage) { $usage.completion_tokens } else { $null }
            Timings = if ($names -contains 'timings') { $o.timings | ConvertTo-Json -Compress } else { '' }
            Text = $text; Error = $null
        }
    }
    catch {
        $sw.Stop()
        $msg = $_.Exception.Message
        if ($_.ErrorDetails -and $_.ErrorDetails.Message) { $msg += ' ' + $_.ErrorDetails.Message }
        [pscustomobject]@{ Ok = $false; Ms = [math]::Round($sw.Elapsed.TotalMilliseconds); In = $null; Out = $null; Timings = ''; Text = ''; Error = $msg }
    }
}

function Median([double[]]$xs) {
    if (-not $xs -or $xs.Count -eq 0) { return $null }
    $s = $xs | Sort-Object
    if ($s.Count % 2) { return $s[[int][math]::Floor($s.Count / 2)] }
    return ($s[$s.Count / 2 - 1] + $s[$s.Count / 2]) / 2
}

# A long, fixed system prompt (about 1,500 tokens) to see whether GenieX reuses it.
$longSystem = 'You are a speech-to-text engine. ' + (@(1..40 | ForEach-Object {
    "Rule $_ is a placeholder sentence that only makes this prompt long enough to time how fast it is read."
}) -join ' ')
$shortSystem = 'You are a helpful assistant.'
$countPrompt = 'Write the numbers from one to eighty in words, separated by commas. Output only the numbers.'

function Measure-Server([string]$Label) {
    $r = [ordered]@{ Label = $Label }
    Say ''
    Say "== $Label ==" 'Cyan'

    # 1. Writing speed: the same prompt asked for 1 token and for about 150.
    $one = @(); $long = @(); $outs = @(); $timings = ''
    for ($i = 0; $i -lt $Repeat; $i++) {
        $a = Send-Chat -System $shortSystem -User $countPrompt -MaxTokens 1
        $b = Send-Chat -System $shortSystem -User $countPrompt -MaxTokens 160
        if (-not ($a.Ok -and $b.Ok)) { Say "  Writing test failed: $($a.Error)$($b.Error)" 'Yellow'; $r.WriteFail = $true; return [pscustomobject]$r }
        $one += $a.Ms; $long += $b.Ms; $outs += [double]$b.Out; $timings = $b.Timings
    }
    $oneMs = Median $one; $longMs = Median $long; $outN = Median $outs
    $msPerToken = if ($outN -gt 1) { [math]::Round(($longMs - $oneMs) / ($outN - 1), 1) } else { $null }
    $r.MsPerOutToken = $msPerToken
    $r.TokensPerSec = if ($msPerToken) { [math]::Round(1000 / $msPerToken, 1) } else { $null }
    Say ("  Writing: {0} tokens in {1} ms, 1 token in {2} ms  ->  {3} ms per token written ({4} tokens/s)" -f $outN, $longMs, $oneMs, $msPerToken, $r.TokensPerSec)
    if ($timings) { Say "  Server timings (last run): $timings" }

    # 2. Prompt reuse: a long system prompt read three times with different questions.
    $base = @(); for ($i = 0; $i -lt $Repeat; $i++) { $base += (Send-Chat -System $shortSystem -User "Say OK $i." -MaxTokens 1).Ms }
    $first = Send-Chat -System $longSystem -User 'Say OK.' -MaxTokens 1
    $again = @(); $tim = ''
    foreach ($q in 'Say yes.', 'Say no.', 'Say maybe.') {
        $x = Send-Chat -System $longSystem -User $q -MaxTokens 1
        if ($x.Ok) { $again += $x.Ms; $tim = $x.Timings }
    }
    $withFlag = @()
    foreach ($q in 'Say one.', 'Say two.') {
        $x = Send-Chat -System $longSystem -User $q -MaxTokens 1 -CachePrompt
        if ($x.Ok) { $withFlag += $x.Ms } else { Say "  With cache_prompt=true the server said: $($x.Error)" 'Yellow'; break }
    }
    $baseMs = Median $base; $againMs = Median $again
    $r.LongPromptTokens = $first.In
    $r.ShortMs = $baseMs; $r.LongFirstMs = $first.Ms; $r.LongAgainMs = $againMs; $r.LongWithFlagMs = Median $withFlag
    Say ("  Prompt reuse: short prompt {0} ms; long prompt ({1} tokens) first {2} ms, then {3} ms; with cache_prompt=true {4} ms" -f `
        $baseMs, $first.In, $first.Ms, $againMs, $r.LongWithFlagMs)
    if ($tim) { Say "  Server timings (long prompt, repeat): $tim" }
    $saved = $first.Ms - $againMs
    $cost = $first.Ms - $baseMs
    $r.Reuse = if ($cost -le 50) { 'unclear (long prompt barely costs more)' } elseif ($saved -ge $cost * 0.6) { 'YES' } elseif ($saved -ge $cost * 0.25) { 'PARTLY' } else { 'NO' }
    Say "  Reuses the prompt: $($r.Reuse)"
    return [pscustomobject]$r
}

# ------------------------------------------------------------------- run
Say "Murmur speed test $stamp"
if (Get-Process -Name 'Murmur*' -ErrorAction SilentlyContinue) {
    Write-Host 'Murmur is running. Quit it from the tray icon (Quit Murmur), then run this again.' -ForegroundColor Yellow
    Write-Host 'Murmur starts GenieX by itself, which would get in the way of the restarts.' -ForegroundColor Yellow
    exit 1
}
$results = @()
$restored = $false
try {
    if ($NoRestart) {
        if (-not (Test-ServerUp)) { throw "No GenieX server answered at $ServerUrl." }
        $results += Measure-Server 'Server as it runs now'
    }
    else {
        $script:Geniex = Find-Geniex
        Say "geniex: $script:Geniex"
        try { Say ("geniex version: " + ((& $script:Geniex --version 2>&1 | Out-String).Trim())) } catch { }
        $helpFile = Join-Path ([IO.Path]::GetTempPath()) "geniex-serve-help-$stamp.txt"
        try {
            $help = & $script:Geniex serve --help 2>&1 | Out-String
            Set-Content -LiteralPath $helpFile -Value $help
            Say "Saved 'geniex serve --help' to $helpFile"
        } catch { Say "Couldn't read 'geniex serve --help': $($_.Exception.Message)" 'Yellow' }

        Say ''
        Say 'Restarting GenieX with GGML_HEXAGON_HOSTBUF=0 (how Murmur runs it). Loading the model takes about 10-15 s...'
        $err = Start-Server $true
        if ($err) { throw "GenieX with HOSTBUF=0 didn't start: $err" }
        $results += Measure-Server 'A: GGML_HEXAGON_HOSTBUF=0 (Murmur today)'

        Say ''
        Say 'Restarting GenieX WITHOUT GGML_HEXAGON_HOSTBUF...'
        $err = Start-Server $false
        if ($err) { Say "  Without HOSTBUF: $err" 'Yellow'; $results += [pscustomobject]@{ Label = 'B: no HOSTBUF'; StartFail = $err } }
        else { $results += Measure-Server 'B: without GGML_HEXAGON_HOSTBUF' }
    }
}
catch {
    Say "Stopped: $($_.Exception.Message)" 'Red'
}
finally {
    if (-not $NoRestart -and $script:Geniex) {
        Write-Host ''
        Write-Host 'Putting GenieX back the way Murmur runs it (GGML_HEXAGON_HOSTBUF=0)...' -ForegroundColor Cyan
        $err = Start-Server $true
        if ($err) { Say "GenieX didn't come back: $err. Start Murmur; it starts GenieX the usual way." 'Yellow' }
        else { Say 'GenieX is back as Murmur runs it (HOSTBUF=0), model loaded.'; $restored = $true }
    }
}

Say ''
Say '==================== PASTE FROM HERE ====================' 'Green'
foreach ($r in $results) {
    if ($r.PSObject.Properties.Name -contains 'StartFail') { Say "$($r.Label): did not start ($($r.StartFail))"; continue }
    if ($r.PSObject.Properties.Name -contains 'WriteFail') { Say "$($r.Label): requests failed"; continue }
    Say ("{0}: {1} ms per token written ({2} tokens/s); prompt reuse {3} (short {4} ms, long first {5} ms, long again {6} ms, with flag {7} ms, long prompt {8} tokens)" -f `
        $r.Label, $r.MsPerOutToken, $r.TokensPerSec, $r.Reuse, $r.ShortMs, $r.LongFirstMs, $r.LongAgainMs, $r.LongWithFlagMs, $r.LongPromptTokens)
}
if (-not $NoRestart) { Say "GenieX restored for Murmur: $(if ($restored) { 'yes' } else { 'NO' })" }
Say '==================== PASTE TO HERE ======================' 'Green'
Set-Content -LiteralPath $outFile -Value $report
Write-Host "Saved to $outFile"
