<#
.SYNOPSIS
    Murmur milestone 1: checks that GenieX turns speech into text on the
    Snapdragon NPU, and times how fast it does it.

.DESCRIPTION
    Runs on the Windows ARM64 laptop with GenieX installed. It:
      1. makes a sample WAV (spoken by Windows text-to-speech), records one
         from the mic (-Record) or uses your file (-WavPath);
      2. runs `geniex infer --compute npu` on it and reads the log for
         Hexagon/HTP lines (no such lines = CPU fallback = FAIL);
      3. sends it to the local server's /v1/chat/completions as input_audio;
      4. checks the server's log for HTP use (when the gate started the
         server) and whether GGML_HEXAGON_HOSTBUF=0 is set;
      5. measures cold load and warm release-to-text time against 1 second;
      6. prints a PASS/FAIL summary, saves it and copies it to the clipboard.

    Nothing leaves the laptop: the only network calls go to 127.0.0.1.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\tools\npu-gate\Invoke-NpuGate.ps1

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\tools\npu-gate\Invoke-NpuGate.ps1 -Record

.EXAMPLE
    .\tools\npu-gate\Invoke-NpuGate.ps1 -WavPath C:\clips\hello.wav -ExpectedText "hello there"
#>
[CmdletBinding()]
param(
    # Use this WAV instead of making one.
    [string]$WavPath,
    # Record from the default microphone instead of using text-to-speech.
    [switch]$Record,
    [ValidateRange(2, 30)][int]$RecordSeconds = 4,
    # What the clip says. Defaults to the built-in test sentence.
    [string]$ExpectedText,
    [string]$Model,
    [string]$ServerUrl,
    # Ask: if GenieX is already running, ask before restarting it.
    # Restart: always restart it with GGML_HEXAGON_HOSTBUF=0 and logging on.
    # UseExisting: never restart. If an earlier gate run started that server,
    # its recorded logs and HOSTBUF setting are used; otherwise UNKNOWN.
    [ValidateSet('Ask', 'Restart', 'UseExisting')][string]$ServerMode = 'Ask',
    # Warm requests to time after the first one.
    [ValidateRange(1, 50)][int]$Runs = 5,
    [double]$TargetMs = 0,
    # Lowest transcript score (1 - word error rate) that still passes.
    [ValidateRange(0.0, 1.0)][double]$MinScore = 0.6,
    # Full path to geniex.exe, if it is not on PATH.
    [string]$GeniexPath,
    # Where to keep the sample, logs and summary.
    [string]$OutDir,
    [switch]$SkipCli,
    # Extra arguments for `geniex serve` when the gate starts it.
    [string]$ServeArgs = '--think=false',
    # GenieX log level for the runs the gate starts. Hexagon init lines may
    # only show at debug, so debug is the default.
    [ValidateSet('error', 'warn', 'info', 'debug', 'trace')][string]$LogLevel = 'debug',
    # Longest the cold CLI step (load + transcribe) may take before the gate
    # stops it and reports FAIL.
    [ValidateRange(10, 3600)][int]$InferTimeoutSec = 240,
    # Longest one server request may take.
    [ValidateRange(10, 1800)][int]$TimeoutSec = 120,
    # Download the model without asking if `geniex list` does not show it.
    [switch]$PullIfMissing,
    # Never ask questions: do not download, do not restart a running server.
    [switch]$NoPrompt,
    # Where the gate records the server it starts (pid, HOSTBUF, log files),
    # so a later -ServerMode UseExisting run can still check that server.
    [string]$StateFile
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'NpuGate.psm1') -Force

$defaults = Get-GateDefaults
if (-not $Model) { $Model = $defaults.Model }
if (-not $ServerUrl) { $ServerUrl = $defaults.ServerUrl }
$ServerUrl = $ServerUrl.TrimEnd('/')
if ($TargetMs -le 0) { $TargetMs = $defaults.TargetMs }

$script:CurrentStep = 'Preflight'
$script:RunDir = $null
$script:Checks = New-Object System.Collections.Generic.List[object]
$script:Facts = [ordered]@{}

function Write-Step { param([string]$Text, [string]$Step = $Text) $script:CurrentStep = $Step; Write-Host ''; Write-Host "==> $Text" -ForegroundColor Cyan }
function Write-Note { param([string]$Text) Write-Host "    $Text" }
function Write-Warn { param([string]$Text) Write-Host "    WARNING: $Text" -ForegroundColor Yellow }

function Read-SharedText {
    # Reads a file another process may still be writing to.
    param([string]$Path, [switch]$Quiet)
    if (-not (Test-Path -LiteralPath $Path)) { return '' }
    try {
        $fs = [System.IO.File]::Open($Path, 'Open', 'Read', 'ReadWrite, Delete')
        try { $sr = New-Object System.IO.StreamReader($fs); return $sr.ReadToEnd() }
        finally { $fs.Dispose() }
    }
    catch {
        if (-not $Quiet) { Write-Warn "Could not read ${Path}: $($_.Exception.Message)" }
        return ''
    }
}

function Set-ProcessEnv {
    # Sets process env vars and returns the old values so they can be restored.
    param([System.Collections.IDictionary]$Vars)
    $old = @{}
    foreach ($k in @($Vars.Keys)) {
        $old[$k] = [Environment]::GetEnvironmentVariable($k, 'Process')
        [Environment]::SetEnvironmentVariable($k, [string]$Vars[$k], 'Process')
    }
    return $old
}
function Restore-ProcessEnv {
    param([hashtable]$Old)
    foreach ($k in @($Old.Keys)) { [Environment]::SetEnvironmentVariable($k, $Old[$k], 'Process') }
}

function Stop-ProcessTree {
    param($Process)
    if ($null -eq $Process -or $Process.HasExited) { return }
    if ($script:OnWindows) { & taskkill.exe /PID $Process.Id /T /F 2>&1 | Out-Null }
    else { try { $Process.Kill() } catch { } }
}

function Invoke-Captured {
    # Runs an exe with output captured to files, stdin closed and a timeout.
    # With -Heartbeat it prints a progress line every 10 s with the last
    # thing the program wrote, so a long step never looks frozen.
    param(
        [string]$Exe, [string[]]$Arguments, [System.Collections.IDictionary]$EnvVars = @{},
        [string]$Name, [int]$Timeout = $TimeoutSec, [switch]$Heartbeat
    )
    $out = Join-Path $script:RunDir "$Name.out.log"
    $err = Join-Path $script:RunDir "$Name.err.log"
    $argLine = Join-WindowsArguments $Arguments
    $old = Set-ProcessEnv $EnvVars
    $p = $null
    $timedOut = $false
    try {
        $sw = [System.Diagnostics.Stopwatch]::StartNew()
        $p = Start-Process -FilePath $Exe -ArgumentList $argLine -NoNewWindow -PassThru `
            -RedirectStandardOutput $out -RedirectStandardError $err -RedirectStandardInput $script:EmptyFile
        $null = $p.Handle  # makes ExitCode available on Windows PowerShell 5.1
        Restore-ProcessEnv $old; $old = @{}
        $nextBeat = 10
        while (-not $p.WaitForExit(1000)) {
            $elapsed = $sw.Elapsed.TotalSeconds
            if ($elapsed -ge $Timeout) { $timedOut = $true; Stop-ProcessTree $p; break }
            if ($Heartbeat -and $elapsed -ge $nextBeat) {
                $last = Get-LastLogLine ((Read-SharedText $err -Quiet) + "`n" + (Read-SharedText $out -Quiet))
                if (-not $last) { $last = '(no output yet)' }
                Write-Note ("still running: {0} s (stops at {1} s) | {2}" -f [int]$elapsed, $Timeout, $last)
                $nextBeat += 10
            }
        }
        $p.WaitForExit()
        $sw.Stop()
    }
    finally {
        Restore-ProcessEnv $old
        # Also runs on Ctrl+C, so geniex is not left running in the background.
        if ($null -ne $p -and -not $p.HasExited) { Stop-ProcessTree $p }
    }
    $stdout = Read-SharedText $out
    $stderr = Read-SharedText $err
    [pscustomobject]@{
        ExitCode = $(if ($timedOut) { $null } else { $p.ExitCode })
        TimedOut = $timedOut
        Ms       = [math]::Round($sw.Elapsed.TotalMilliseconds)
        Stdout   = $stdout
        Stderr   = $stderr
        LastLine = (Get-LastLogLine ($stderr + "`n" + $stdout))
        Command  = "$Exe $argLine"
    }
}

function Write-GateOutput {
    param([string]$Summary, $Verdict, [object[]]$AllChecks, $Extra)
    Write-Host ''
    $color = 'Yellow'; if ($Verdict.Gate -eq 'PASS') { $color = 'Green' } elseif ($Verdict.Gate -eq 'FAIL') { $color = 'Red' }
    Write-Host $Summary -ForegroundColor $color
    if ($script:RunDir) {
        $summaryPath = Join-Path $script:RunDir 'summary.txt'
        Set-Content -LiteralPath $summaryPath -Value $Summary -Encoding UTF8
        $result = [ordered]@{ verdict = $Verdict; checks = $AllChecks; facts = $script:Facts; extra = $Extra }
        $result | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $script:RunDir 'results.json') -Encoding UTF8
    }
    try { Set-Clipboard -Value $Summary; Write-Host ''; Write-Host 'The summary is on your clipboard, ready to paste back.' }
    catch { if ($script:RunDir) { Write-Host ''; Write-Host "Summary saved to $(Join-Path $script:RunDir 'summary.txt')" } }
}

function Stop-Gate {
    # Ends the run early with a FAIL summary that names the step.
    param([string]$Step, [string]$Detail, [string]$Next)
    $script:Checks.Add((Get-CheckResult $Step 'FAIL' $Detail))
    if (-not $Next) { $Next = "The gate stopped at '$Step' before it could test the NPU. Fix that step and run the gate again (logs are in the run folder)." }
    $verdict = [pscustomobject]@{ Gate = 'FAIL'; Speed = 'UNKNOWN'; Next = $Next }
    if ($script:RunDir) { $script:Facts['Run folder'] = $script:RunDir }
    $all = @($script:Checks.ToArray())
    $summary = Format-GateSummary -Checks $all -Verdict $verdict -Facts $script:Facts
    Write-GateOutput -Summary $summary -Verdict $verdict -AllChecks $all -Extra @{ stoppedAt = $Step }
    exit 1
}

function Find-Geniex {
    if ($GeniexPath) {
        if (-not (Test-Path -LiteralPath $GeniexPath)) { throw "geniex not found at $GeniexPath" }
        return (Resolve-Path -LiteralPath $GeniexPath).Path
    }
    $cmd = Get-Command geniex -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($cmd) {
        if ($cmd.CommandType -eq 'Alias' -and $cmd.ResolvedCommand) { return $cmd.ResolvedCommand.Source }
        if ($cmd.Source) { return $cmd.Source }
    }
    $candidates = @(
        (Join-Path $env:LOCALAPPDATA 'Programs\GenieX\geniex.exe'),
        (Join-Path $env:LOCALAPPDATA 'GenieX\geniex.exe'),
        (Join-Path $env:ProgramFiles 'GenieX\geniex.exe'),
        (Join-Path $env:USERPROFILE '.geniex\bin\geniex.exe')
    )
    foreach ($c in $candidates) { if (Test-Path -LiteralPath $c) { return $c } }
    throw "Could not find geniex.exe. The GenieX installer does not add itself to PATH. Find it with 'where.exe /R C:\ geniex.exe' and pass -GeniexPath <full path>."
}

function Test-ServerUp {
    try {
        $r = Invoke-RestMethod -Uri "$ServerUrl/v1/models" -TimeoutSec 3 -UseBasicParsing
        return $r
    }
    catch { return $null }
}

function Get-ServerProcesses {
    $ids = New-Object System.Collections.Generic.List[int]
    $port = ([Uri]$ServerUrl).Port
    try {
        Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction Stop |
            ForEach-Object { if (-not $ids.Contains([int]$_.OwningProcess)) { $ids.Add([int]$_.OwningProcess) } }
    }
    catch { }
    try {
        Get-CimInstance Win32_Process -Filter "Name LIKE 'geniex%'" -ErrorAction Stop |
            Where-Object { $_.CommandLine -match '(?i)\bserve\b' } |
            ForEach-Object { if (-not $ids.Contains([int]$_.ProcessId)) { $ids.Add([int]$_.ProcessId) } }
    }
    catch { }
    return @($ids | ForEach-Object { Get-Process -Id $_ -ErrorAction SilentlyContinue } | Where-Object { $_ })
}

function Invoke-Transcribe {
    param([byte[]]$BodyBytes)
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    try {
        $resp = Invoke-WebRequest -Uri "$ServerUrl/v1/chat/completions" -Method Post `
            -ContentType 'application/json; charset=utf-8' -Body $BodyBytes -TimeoutSec $TimeoutSec -UseBasicParsing
        $sw.Stop()
        $obj = $resp.Content | ConvertFrom-Json
        $timings = $null
        if ($obj.PSObject.Properties.Name -contains 'timings') { $timings = $obj.timings }
        return [pscustomobject]@{ Ok = $true; Ms = [math]::Round($sw.Elapsed.TotalMilliseconds); Text = (Get-ChatContent $obj); Timings = $timings; Error = $null }
    }
    catch {
        $sw.Stop()
        $msg = $_.Exception.Message
        if ($_.ErrorDetails -and $_.ErrorDetails.Message) { $msg = "$msg $($_.ErrorDetails.Message)" }
        return [pscustomobject]@{ Ok = $false; Ms = [math]::Round($sw.Elapsed.TotalMilliseconds); Text = ''; Timings = $null; Error = $msg }
    }
}

function New-SpeechSample {
    # Windows text-to-speech (SAPI) straight to a 16 kHz, 16-bit mono WAV.
    param([string]$Text, [string]$Path)
    $voice = New-Object -ComObject SAPI.SpVoice
    $stream = New-Object -ComObject SAPI.SpFileStream
    $fmt = New-Object -ComObject SAPI.SpAudioFormat
    $fmt.Type = 18   # SAFT16kHz16BitMono
    $stream.Format = $fmt
    $stream.Open($Path, 3, $false)  # SSFMCreateForWrite
    try {
        $voice.AudioOutputStream = $stream
        $voice.Rate = 0
        [void]$voice.Speak($Text)
    }
    finally { $stream.Close() }
}

function New-MicSample {
    # Records the default microphone with the built-in Windows MCI recorder.
    param([string]$Path, [int]$Seconds)
    if (-not ('MurmurGate.Winmm' -as [type])) {
        Add-Type -Namespace MurmurGate -Name Winmm -MemberDefinition @'
[DllImport("winmm.dll", CharSet = CharSet.Unicode)]
public static extern int mciSendString(string command, System.Text.StringBuilder returnValue, int returnLength, System.IntPtr winHandle);
[DllImport("winmm.dll", CharSet = CharSet.Unicode)]
public static extern bool mciGetErrorString(int errorCode, System.Text.StringBuilder errorText, int errorTextSize);
'@
    }
    function Invoke-Mci([string]$Command) {
        $sb = New-Object System.Text.StringBuilder 256
        $rc = [MurmurGate.Winmm]::mciSendString($Command, $sb, 256, [IntPtr]::Zero)
        if ($rc -ne 0) {
            $e = New-Object System.Text.StringBuilder 256
            [void][MurmurGate.Winmm]::mciGetErrorString($rc, $e, 256)
            throw "Recording failed at '$Command': $e. Check Settings > Privacy & security > Microphone > Let desktop apps access your microphone."
        }
    }
    Invoke-Mci 'open new Type waveaudio Alias murmurgate'
    try {
        Invoke-Mci 'set murmurgate bitspersample 16 channels 1 samplespersec 16000 bytespersec 32000 alignment 2'
        Invoke-Mci 'record murmurgate'
        for ($i = $Seconds; $i -gt 0; $i--) { Write-Host "    recording... $i" ; Start-Sleep -Seconds 1 }
        Invoke-Mci 'stop murmurgate'
        Invoke-Mci ('save murmurgate "{0}"' -f $Path)
    }
    finally { try { Invoke-Mci 'close murmurgate' } catch { } }
}

# Any unexpected error still ends with a FAIL summary naming the step.
trap {
    $msg = $_.Exception.Message
    if ($_.InvocationInfo -and $_.InvocationInfo.ScriptLineNumber) { $msg = "$msg (line $($_.InvocationInfo.ScriptLineNumber))" }
    Stop-Gate -Step $script:CurrentStep -Detail $msg
}

# ---------------------------------------------------------------- preflight
Write-Step 'Preflight'
$script:OnWindows = ([Environment]::OSVersion.Platform -eq 'Win32NT')
# MURMUR_GATE_MOCK=1 lets the mock test in tests/ drive this script on Linux
# with a fake geniex. It is never needed on the laptop.
if (-not $script:OnWindows -and $env:MURMUR_GATE_MOCK -ne '1') { throw 'The NPU gate only runs on Windows on Snapdragon.' }
$osArch = $env:PROCESSOR_ARCHITEW6432
if (-not $osArch) { $osArch = $env:PROCESSOR_ARCHITECTURE }
$procArch = $osArch
try { $procArch = [System.Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString() } catch { }
Write-Note "Windows arch: $osArch, PowerShell process: $procArch, PowerShell $($PSVersionTable.PSVersion)"
if ($osArch -ne 'ARM64') { Write-Warn 'This is not an ARM64 machine; the NPU gate is meant for the Snapdragon laptop.' }

if (-not $StateFile) {
    $stateRoot = $env:LOCALAPPDATA; if (-not $stateRoot) { $stateRoot = [IO.Path]::GetTempPath() }
    $StateFile = Join-Path $stateRoot 'Murmur\npu-gate\server-state.json'
}
if (-not $OutDir) { $OutDir = Join-Path $env:LOCALAPPDATA ('Murmur\npu-gate\' + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
$script:RunDir = $OutDir
New-Item -ItemType Directory -Force -Path $script:RunDir | Out-Null
$script:EmptyFile = Join-Path $script:RunDir 'empty-stdin.txt'
Set-Content -LiteralPath $script:EmptyFile -Value '' -NoNewline
Write-Note "Run folder: $script:RunDir"

$geniex = Find-Geniex
Write-Note "geniex: $geniex"
$verRun = Invoke-Captured -Exe $geniex -Arguments @('--version') -Name 'geniex-version' -Timeout 20
$geniexVersion = (($verRun.Stdout + ' ' + $verRun.Stderr) -split "`r?`n" | Where-Object { $_ -match '\d+\.\d+' } | Select-Object -First 1)
if (-not $geniexVersion) { $geniexVersion = 'unknown (geniex --version gave no version)' }
$geniexVersion = $geniexVersion.Trim()
Write-Note "GenieX version: $geniexVersion"
$script:Facts['Date'] = (Get-Date -Format 'yyyy-MM-dd HH:mm')
$script:Facts['Machine'] = "$env:COMPUTERNAME ($osArch, PowerShell $($PSVersionTable.PSVersion) $procArch)"
$script:Facts['GenieX'] = $geniexVersion
$script:Facts['Model'] = $Model
if ($geniexVersion -notmatch '0\.13') { Write-Warn 'The plan was written for GenieX v0.13.0.' }

Write-Step 'Model check'
$listRun = Invoke-Captured -Exe $geniex -Arguments @('list') -Name 'geniex-list' -Timeout 60
$listed = Test-ModelListed -ListText ($listRun.Stdout + "`n" + $listRun.Stderr) -Model $Model
if ($listed.Status -eq 'Missing') {
    Write-Warn "'geniex list' does not show $Model, so it is not downloaded yet."
    Write-Note 'Without it, the CLI step would quietly start a ~4 GB download and look frozen.'
    Write-Note "To download it yourself (pick Q4_0 if asked):  geniex pull $Model"
    $doPull = $PullIfMissing.IsPresent
    if (-not $doPull -and -not $NoPrompt) {
        Write-Host '    Download it now, with progress shown? [Y/n]' -ForegroundColor Green
        $ans = Read-Host
        $doPull = ($ans -eq '' -or $ans -match '^(?i)y')
    }
    if (-not $doPull) {
        Stop-Gate -Step 'Model check' -Detail "$Model is not downloaded" -Next "Download the model with: geniex pull $Model (pick Q4_0 if asked), then run the gate again."
    }
    Write-Step "geniex pull $Model" 'Model download'
    & $geniex pull $Model
    if ($LASTEXITCODE -ne 0) { Stop-Gate -Step 'Model download' -Detail "geniex pull exited with $LASTEXITCODE" -Next "Run geniex pull $Model yourself to see the error, then run the gate again." }
    $listRun = Invoke-Captured -Exe $geniex -Arguments @('list') -Name 'geniex-list-after-pull' -Timeout 60
    $listed = Test-ModelListed -ListText ($listRun.Stdout + "`n" + $listRun.Stderr) -Model $Model
    if ($listed.Status -eq 'Missing') {
        Stop-Gate -Step 'Model download' -Detail "geniex pull finished but 'geniex list' still does not show $Model" -Next "Run geniex list and paste its output back; the model may be cached under another name."
    }
}
if ($listed.Status -eq 'Similar') {
    Write-Warn "'geniex list' shows a similar name, not exactly $Model :"
    foreach ($l in $listed.Lines) { Write-Note "  $($l.Trim())" }
    Write-Note "Going on with $Model. If the next step fails, run again with -Model '<the name above>'."
}
else { Write-Note "Model is downloaded: $Model" }

# ------------------------------------------------------------------- sample
Write-Step 'Sample audio'
$sample = Join-Path $script:RunDir 'sample.wav'
$sampleSource = ''
if ($WavPath) {
    Copy-Item -LiteralPath (Resolve-Path -LiteralPath $WavPath).Path -Destination $sample -Force
    $sampleSource = "your file $WavPath"
}
elseif ($Record) {
    if (-not $ExpectedText) { $ExpectedText = $defaults.Sentence }
    Write-Host ''
    Write-Host "    When recording starts, say clearly:  `"$ExpectedText`"" -ForegroundColor Green
    Write-Host '    Press Enter to start recording.' -ForegroundColor Green
    [void](Read-Host)
    New-MicSample -Path $sample -Seconds $RecordSeconds
    $sampleSource = "microphone, $RecordSeconds s"
}
else {
    if (-not $ExpectedText) { $ExpectedText = $defaults.Sentence }
    New-SpeechSample -Text $ExpectedText -Path $sample
    $sampleSource = 'Windows text-to-speech'
}
$wavBytes = [System.IO.File]::ReadAllBytes($sample)
$wavInfo = Read-WavInfo $wavBytes
if ($null -eq $wavInfo) { throw "$sample is not a PCM WAV file." }
Write-Note ("{0}: {1} Hz, {2} ch, {3}-bit, {4} s" -f $sampleSource, $wavInfo.SampleRate, $wavInfo.Channels, $wavInfo.BitsPerSample, $wavInfo.DurationSec)
if ($ExpectedText) { Write-Note "Expected words: $ExpectedText" } else { Write-Note 'No -ExpectedText given: transcripts are only checked for being non-empty.' }

# GenieX's CLI finds audio by the path in the prompt; avoid spaces in it.
$cliWav = $sample
if ($cliWav -match '\s') {
    $safeDir = Join-Path $env:PUBLIC 'murmur-npu-gate'
    New-Item -ItemType Directory -Force -Path $safeDir | Out-Null
    $cliWav = Join-Path $safeDir 'sample.wav'
    Copy-Item -LiteralPath $sample -Destination $cliWav -Force
}

function Get-BestEvidence {
    # The HTP session / buffer line is the clearest proof; fall back to the first line.
    param([string[]]$Lines)
    $best = $Lines | Where-Object { $_ -match 'HTP\d' } | Select-Object -First 1
    if (-not $best) { $best = $Lines | Select-Object -First 1 }
    return (Format-Evidence $best)
}

function Get-TranscriptCheck {
    param([string]$Name, [string]$Text)
    if ([string]::IsNullOrWhiteSpace($Text)) { return Get-CheckResult $Name 'FAIL' 'empty transcript' }
    if (Test-LooksLikeAnswer -Expected $ExpectedText -Actual $Text) {
        return Get-CheckResult $Name 'FAIL' "model answered instead of transcribing: `"$Text`""
    }
    if (-not $ExpectedText) { return Get-CheckResult $Name 'PASS' "`"$Text`" (not scored)" }
    $cmp = Compare-Transcript -Expected $ExpectedText -Actual $Text
    $status = 'FAIL'; if ($cmp.Score -ge $MinScore) { $status = 'PASS' }
    return Get-CheckResult $Name $status ("`"{0}`" (score {1}, WER {2})" -f $Text, $cmp.Score, $cmp.Wer)
}

$checks = $script:Checks
$facts = $script:Facts
$facts['Sample'] = "$sampleSource, $($wavInfo.DurationSec) s"
$facts['Expected'] = $(if ($ExpectedText) { $ExpectedText } else { '(not given)' })

# ---------------------------------------------------------------------- CLI
$cliTranscriptCheck = $null; $cliNpuCheck = $null; $archVersion = $null
if ($SkipCli) {
    $cliTranscriptCheck = Get-CheckResult 'CLI transcript (info)' 'SKIPPED' '-SkipCli'
    $cliNpuCheck = Get-CheckResult 'CLI on NPU' 'SKIPPED' '-SkipCli'
}
else {
    Write-Step 'geniex infer --compute npu (cold: loads the model, then transcribes)' 'CLI cold run'
    Write-Note "This can take a minute or two. A progress line prints every 10 s; it stops after $InferTimeoutSec s."
    $cliArgs = @(
        'infer', $Model, '--compute', 'npu', '--think=false',
        '--temperature', '0', '--max-tokens', '128',
        '-s', $defaults.SystemPrompt,
        '-p', ('{0} Audio: {1}' -f $defaults.UserPrompt, $cliWav)
    )
    $cliEnv = [ordered]@{ GENIEX_LOG = $LogLevel; GGML_HEX_VERBOSE = '1'; GGML_HEXAGON_HOSTBUF = '0' }
    $cli = Invoke-Captured -Exe $geniex -Arguments $cliArgs -EnvVars $cliEnv -Name 'cli-infer' -Timeout $InferTimeoutSec -Heartbeat
    if ($cli.TimedOut) {
        $last = $cli.LastLine; if (-not $last) { $last = 'no output at all' }
        Stop-Gate -Step 'CLI cold run' -Detail "geniex infer did not finish in $InferTimeoutSec s; last output: $last" `
            -Next "The cold CLI step timed out. Paste this summary back; cli-infer.err.log in the run folder shows how far it got. To give it longer, add -InferTimeoutSec 600."
    }
    Write-Note "Took $($cli.Ms) ms, exit code $($cli.ExitCode)"
    $cliText = (Get-CliTranscript -Stdout $cli.Stdout -Expected $ExpectedText).Best
    if ($cli.ExitCode -ne 0 -and [string]::IsNullOrWhiteSpace($cliText)) {
        $cliTranscriptCheck = Get-CheckResult 'CLI transcript' 'FAIL' "geniex exited with $($cli.ExitCode); see cli-infer.err.log"
    }
    else {
        $cliTranscriptCheck = Get-TranscriptCheck 'CLI transcript' $cliText
    }
    # Info only: Murmur uses the server path, so a weak CLI transcript is a
    # warning, not a gate failure.
    if ($cliTranscriptCheck.Status -eq 'FAIL') {
        $cliTranscriptCheck = Get-CheckResult 'CLI transcript (info)' 'WARN' $cliTranscriptCheck.Detail
    }
    else {
        $cliTranscriptCheck = Get-CheckResult 'CLI transcript (info)' $cliTranscriptCheck.Status $cliTranscriptCheck.Detail
    }
    $ev = Find-NpuEvidence ($cli.Stdout + "`n" + $cli.Stderr)
    $archVersion = $ev.ArchVersion
    if ($ev.OnNpu -eq $true) {
        $cliNpuCheck = Get-CheckResult 'CLI on NPU' 'PASS' (Get-BestEvidence $ev.Evidence)
    }
    elseif ($ev.OnNpu -eq $false) {
        $cliNpuCheck = Get-CheckResult 'CLI on NPU' 'FAIL' ($ev.Problems -join ' | ')
    }
    else {
        $cliNpuCheck = Get-CheckResult 'CLI on NPU' 'UNKNOWN' 'no log output; try -LogLevel debug'
    }
    $facts['CLI cold run (load + transcribe)'] = "$($cli.Ms) ms"
    Write-Note "CLI transcript: $cliText"
}
$checks.Add($cliNpuCheck)

# ------------------------------------------------------------------- server
Write-Step "GenieX server at $ServerUrl" 'Server start'
$startedByGate = $false
$serverOut = Join-Path $script:RunDir 'server.out.log'
$serverErr = Join-Path $script:RunDir 'server.err.log'
$up = Test-ServerUp
$restart = $false
if ($up) {
    if ($ServerMode -eq 'Restart') { $restart = $true }
    elseif ($ServerMode -eq 'Ask' -and $NoPrompt) { $restart = $false }
    elseif ($ServerMode -eq 'Ask') {
        Write-Host ''
        Write-Host '    GenieX is already running. The gate can only prove the server uses the NPU' -ForegroundColor Green
        Write-Host '    from logs of a server it starts itself. Restart GenieX now with' -ForegroundColor Green
        Write-Host '    GGML_HEXAGON_HOSTBUF=0 and logging on? It keeps running afterwards. [Y/n]' -ForegroundColor Green
        $ans = Read-Host
        $restart = ($ans -eq '' -or $ans -match '^(?i)y')
    }
}
else {
    Write-Note 'No server answered; the gate will start one.'
    $restart = $true
}

$serverStartMs = $null
if ($restart) {
    $procs = Get-ServerProcesses
    foreach ($p in $procs) {
        Write-Note "Stopping $($p.ProcessName) (pid $($p.Id))"
        Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
    }
    if ($procs.Count -gt 0) {
        $deadline = (Get-Date).AddSeconds(20)
        while ((Test-ServerUp) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
        Start-Sleep -Seconds 1
    }
    $serveLine = ('serve ' + $ServeArgs).Trim()
    $old = Set-ProcessEnv ([ordered]@{ GGML_HEXAGON_HOSTBUF = '0'; GENIEX_LOG = $LogLevel })
    try {
        $sw = [System.Diagnostics.Stopwatch]::StartNew()
        $startArgs = @{
            FilePath = $geniex; ArgumentList = $serveLine; PassThru = $true
            RedirectStandardOutput = $serverOut; RedirectStandardError = $serverErr
        }
        if ($script:OnWindows) { $startArgs['WindowStyle'] = 'Hidden' } else { $startArgs['NoNewWindow'] = $true }
        $srv = Start-Process @startArgs
    }
    finally { Restore-ProcessEnv $old }
    $startedByGate = $true
    Write-Note "Started: geniex $serveLine (pid $($srv.Id)), logs in $script:RunDir"
    $deadline = (Get-Date).AddSeconds(120)
    $up = $null
    $nextBeat = (Get-Date).AddSeconds(10)
    while (-not $up -and (Get-Date) -lt $deadline) {
        if ($srv.HasExited) { break }
        Start-Sleep -Milliseconds 250
        $up = Test-ServerUp
        if (-not $up -and (Get-Date) -ge $nextBeat) {
            Write-Note ("waiting for the server... | {0}" -f (Get-LastLogLine ((Read-SharedText $serverErr -Quiet) + "`n" + (Read-SharedText $serverOut -Quiet))))
            $nextBeat = (Get-Date).AddSeconds(10)
        }
    }
    $sw.Stop()
    if (-not $up) {
        $tail = ((Read-SharedText $serverErr) + (Read-SharedText $serverOut)).Trim()
        if ($tail.Length -gt 600) { $tail = $tail.Substring($tail.Length - 600) }
        Stop-Gate -Step 'Server start' -Detail "geniex serve did not answer at $ServerUrl within 120 s; last output: $(Get-LastLogLine $tail)" `
            -Next 'The GenieX server did not start. Paste this summary back; server.err.log in the run folder shows why.'
    }
    $serverStartMs = [math]::Round($sw.Elapsed.TotalMilliseconds)
    Write-Note "Server answering after $serverStartMs ms"
    try {
        $state = New-ServerState -ProcessId $srv.Id -ProcessStart (Get-Process -Id $srv.Id).StartTime -ServerUrl $ServerUrl `
            -Hostbuf '0' -LogLevel $LogLevel -OutLog $serverOut -ErrLog $serverErr
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $StateFile) | Out-Null
        $state | ConvertTo-Json | Set-Content -LiteralPath $StateFile -Encoding UTF8
    }
    catch { Write-Warn "Could not record the server for later runs: $($_.Exception.Message)" }
}
else {
    Write-Note 'Using the GenieX server that is already running.'
}

# A server an earlier gate run started (and is still the one answering) can
# be checked from its recorded log files and HOSTBUF setting.
$trustedState = $null
if (-not $startedByGate) {
    $saved = $null
    if (Test-Path -LiteralPath $StateFile) {
        try { $saved = Get-Content -LiteralPath $StateFile -Raw | ConvertFrom-Json } catch { $saved = $null }
    }
    $runningStart = $null
    if ($saved) { try { $runningStart = (Get-Process -Id ([int]$saved.Pid) -ErrorAction Stop).StartTime } catch { } }
    $listening = @()
    if ($script:OnWindows) {
        try { $listening = @(Get-NetTCPConnection -LocalPort ([Uri]$ServerUrl).Port -State Listen -ErrorAction Stop | ForEach-Object { [int]$_.OwningProcess }) } catch { }
    }
    $verdictState = Test-ServerState -State $saved -ServerUrl $ServerUrl -RunningStart $runningStart -ListeningPids $listening
    if ($verdictState.Trusted) { $trustedState = $saved; Write-Note "Running server was $($verdictState.Reason)." }
    else { Write-Note "Running server not recorded by the gate: $($verdictState.Reason)." }
}

$modelIds = @()
try { $modelIds = @($up.data | ForEach-Object { $_.id }) } catch { }
if ($modelIds.Count -gt 0 -and (Test-ModelListed -ListText ($modelIds -join "`n") -Model $Model).Status -ne 'Exact') {
    Write-Warn ("/v1/models lists: {0}" -f ($modelIds -join ', '))
}

$body = [System.Text.Encoding]::UTF8.GetBytes((New-TranscribeRequestBody -Model $Model -WavBytes $wavBytes))

Write-Step 'Timing requests' 'Server requests'
Write-Note "First request (cold if the server was just started; each request stops after $TimeoutSec s)..."
$first = Invoke-Transcribe $body
if (-not $first.Ok) { Write-Warn "First request failed: $($first.Error)" }
else { Write-Note "First request: $($first.Ms) ms -> $($first.Text)" }

$warm = New-Object System.Collections.Generic.List[object]
for ($i = 1; $i -le $Runs; $i++) {
    $r = Invoke-Transcribe $body
    $warm.Add($r)
    if ($r.Ok) { Write-Note ("Warm run {0}/{1}: {2} ms -> {3}" -f $i, $Runs, $r.Ms, $r.Text) }
    else { Write-Warn ("Warm run {0}/{1} failed: {2}" -f $i, $Runs, $r.Error) }
}
$okRuns = @($warm | Where-Object { $_.Ok })

# Server transcript: every successful run must pass.
if (-not $first.Ok -and $okRuns.Count -eq 0) {
    $checks.Add((Get-CheckResult 'Server transcript' 'FAIL' "requests failed: $($first.Error)"))
}
else {
    $all = @(); if ($first.Ok) { $all += $first }; $all += $okRuns
    $worst = $null
    foreach ($r in $all) {
        $c = Get-TranscriptCheck 'Server transcript' $r.Text
        if ($null -eq $worst -or $c.Status -eq 'FAIL') { $worst = $c }
        if ($c.Status -eq 'FAIL') { break }
    }
    if ($okRuns.Count -lt $Runs -and $worst.Status -eq 'PASS') {
        $worst = Get-CheckResult 'Server transcript' 'FAIL' ("{0} of {1} warm requests failed" -f ($Runs - $okRuns.Count), $Runs)
    }
    $checks.Add($worst)
}

# Server on NPU: needs the server's own log (this run's, or the one an
# earlier gate run recorded for the same still-running server).
if ($startedByGate -or $trustedState) {
    Start-Sleep -Milliseconds 500
    if ($startedByGate) { $srvLog = (Read-SharedText $serverOut) + "`n" + (Read-SharedText $serverErr) }
    else { $srvLog = (Read-SharedText $trustedState.OutLog) + "`n" + (Read-SharedText $trustedState.ErrLog) }
    $sev = Find-NpuEvidence $srvLog
    if ($null -eq $archVersion) { $archVersion = $sev.ArchVersion }
    if ($sev.OnNpu -eq $true) { $checks.Add((Get-CheckResult 'Server on NPU' 'PASS' (Get-BestEvidence $sev.Evidence))) }
    elseif ([string]::IsNullOrWhiteSpace($srvLog)) {
        $checks.Add((Get-CheckResult 'Server on NPU' 'UNKNOWN' 'server wrote no log; run again with -LogLevel debug'))
    }
    elseif ($sev.OnNpu -eq $false -and @($sev.Problems | Where-Object { $_ -notmatch '^No Hexagon' }).Count -gt 0) {
        $checks.Add((Get-CheckResult 'Server on NPU' 'FAIL' ($sev.Problems -join ' | ')))
    }
    elseif ($LogLevel -ne 'debug' -and $LogLevel -ne 'trace') {
        $checks.Add((Get-CheckResult 'Server on NPU' 'UNKNOWN' "no Hexagon/HTP lines at log level '$LogLevel'; run again with -LogLevel debug before calling it a CPU fallback"))
    }
    else {
        $checks.Add((Get-CheckResult 'Server on NPU' 'FAIL' ($sev.Problems -join ' | ')))
    }
}
else {
    $checks.Add((Get-CheckResult 'Server on NPU' 'UNKNOWN' 'server was already running and not started by the gate, so its log is not visible; run with -ServerMode Restart'))
}

# HOSTBUF
$hb = Get-HostbufStatus -StartedByGate $startedByGate -GateValue '0' `
    -UserValue ([Environment]::GetEnvironmentVariable('GGML_HEXAGON_HOSTBUF', 'User')) `
    -MachineValue ([Environment]::GetEnvironmentVariable('GGML_HEXAGON_HOSTBUF', 'Machine'))
if ($trustedState) { $hb = Get-HostbufFromState $trustedState }
if ($hb.Status -ne 'OK') { Write-Warn $hb.Message }
$hostbufCheck = Get-CheckResult 'GGML_HEXAGON_HOSTBUF=0' $hb.Status $hb.Message

# Speed
$speedCheck = $null
if ($okRuns.Count -gt 0) {
    $ms = @($okRuns | ForEach-Object { [double]$_.Ms })
    $median = Get-Median $ms
    $min = ($ms | Measure-Object -Minimum).Minimum; $max = ($ms | Measure-Object -Maximum).Maximum
    $status = 'FAIL'; if ($median -lt $TargetMs) { $status = 'PASS' }
    $detail = "median {0} ms over {1} warm runs (min {2}, max {3}); target under {4} ms" -f [math]::Round($median), $okRuns.Count, $min, $max, $TargetMs
    $t = $okRuns[0].Timings
    if ($null -ne $t) {
        $pm = $null; $gm = $null
        if ($t.PSObject.Properties.Name -contains 'prompt_ms') { $pm = [math]::Round([double]$t.prompt_ms) }
        if ($t.PSObject.Properties.Name -contains 'predicted_ms') { $gm = [math]::Round([double]$t.predicted_ms) }
        if ($null -ne $pm -or $null -ne $gm) { $detail += "; server timings: prompt+audio $pm ms, generation $gm ms" }
    }
    $speedCheck = Get-CheckResult 'Release-to-text (warm)' $status $detail
    $facts['Warm request median'] = "$([math]::Round($median)) ms"
}
else {
    $speedCheck = Get-CheckResult 'Release-to-text (warm)' 'UNKNOWN' 'no successful warm requests'
}
if ($first.Ok) {
    $label = 'Server first request'
    if ($startedByGate) { $label = 'Server cold first request (load + transcribe)' }
    $facts[$label] = "$($first.Ms) ms"
}
if ($null -ne $serverStartMs) { $facts['Server start to answering'] = "$serverStartMs ms" }
if ($archVersion) { $facts['Hexagon arch'] = $archVersion }
$facts['Server mode'] = $(if ($startedByGate) { 'started by gate' } else { 'already running' })
$facts['Run folder'] = $script:RunDir

# ------------------------------------------------------------------ summary
$gateChecks = @($checks.ToArray())
$verdict = Get-GateVerdict -GateChecks $gateChecks -SpeedCheck $speedCheck
$allChecks = @($cliTranscriptCheck) + @($gateChecks) + @($hostbufCheck, $speedCheck)
$summary = Format-GateSummary -Checks $allChecks -Verdict $verdict -Facts $facts

Write-GateOutput -Summary $summary -Verdict $verdict -AllChecks $allChecks -Extra ([ordered]@{
        warmRunsMs = @($okRuns | ForEach-Object { $_.Ms }); firstRequestMs = $first.Ms })
if ($startedByGate) { Write-Host "GenieX keeps running in the background with GGML_HEXAGON_HOSTBUF=0 (logs: $serverOut)." }

switch ($verdict.Gate) { 'PASS' { exit 0 } 'FAIL' { exit 1 } default { exit 2 } }
