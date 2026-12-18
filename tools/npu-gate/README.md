# M1: NPU audio gate

This script answers one question before any app code gets written: does GenieX turn speech into text on the Snapdragon NPU, fast enough for dictation?

It runs on a Snapdragon X laptop only. It checks three things that decide the result, notes a fourth, and times two:

| Check | Passes when |
|---|---|
| CLI transcript (info) | `geniex infer --compute npu` writes down the spoken words. Info only: a weak score shows as WARN and does not fail the gate, because Murmur uses the server |
| CLI on NPU | its log shows Hexagon/HTP lines (no such lines means it fell back to CPU, which fails) |
| Server transcript | `POST http://127.0.0.1:18181/v1/chat/completions` with `input_audio` writes down the spoken words |
| Server on NPU | the server's log shows Hexagon/HTP lines |
| GGML_HEXAGON_HOSTBUF=0 | warning only: the server was started with it |
| Release-to-text | median of warm requests is under 1 second for a 5-word sentence |

It also reports the cold time: the one-shot CLI run (load + transcribe) and, when the gate starts the server, the server's first request (load + transcribe).

The test sentence is "What is the weather today". It is a question on purpose: if the model answers it instead of writing it down, the gate fails with "model answered instead of transcribing".

## Before you start

1. GenieX v0.13.0 is installed (it is).
2. The model is downloaded. If you are not sure, run this and pick `Q4_0` if it asks:
   ```powershell
   geniex pull google/gemma-4-E2B-it-qat-q4_0-gguf
   ```
   If you skip this, the gate notices before inference and offers to download it with progress shown.
3. The repo is on the laptop:
   ```powershell
   git clone https://github.com/ethan21dev/murmur.git
   cd murmur
   git checkout claude/murmur-m1-9lv8il
   ```
   If you downloaded a zip instead, run `Get-ChildItem -Recurse | Unblock-File` inside the folder once.

## Run it

Open PowerShell in the `murmur` folder.

**Step 1: the quick run** (Windows text-to-speech says the sentence, so no talking needed):

```powershell
powershell -ExecutionPolicy Bypass -File .\tools\npu-gate\Invoke-NpuGate.ps1
```

If GenieX is already running, the script asks to restart it with `GGML_HEXAGON_HOSTBUF=0` and logging on. Press Enter for yes. That is the only way it can read the server's log and prove the server uses the NPU. GenieX keeps running afterwards, so the model stays warm.

**Step 2: your own voice** (press Enter, then say "What is the weather today" while it counts down):

```powershell
powershell -ExecutionPolicy Bypass -File .\tools\npu-gate\Invoke-NpuGate.ps1 -Record -ServerMode UseExisting
```

`-ServerMode UseExisting` keeps the server from step 1 (already started with the right settings), so this run measures warm speed with your real voice. Step 1 records that server (pid, `GGML_HEXAGON_HOSTBUF=0`, log files) in `%LOCALAPPDATA%\Murmur\npu-gate\server-state.json`, so this run still checks the server's NPU log and HOSTBUF, as long as the same server is still running.

The cold CLI step loads the 4 GB model, so it can take a minute or two. It prints a progress line every 10 seconds with the last thing GenieX wrote, and stops with a FAIL summary after 240 seconds instead of hanging. If you press Ctrl+C, the script also stops the `geniex` it started.

**Step 3:** each run copies its summary to the clipboard. Paste it back in the chat. The summary, logs and the sample WAV are also saved in `%LOCALAPPDATA%\Murmur\npu-gate\<date-time>\`.

The exit code is 0 for PASS, 1 for FAIL and 2 for INCOMPLETE.

## Reading the result

The summary ends with three lines:

- `NPU GATE: PASS` means the CLI ran on the NPU and the server transcribed correctly on the NPU. `FAIL` means one of those three checks failed. `INCOMPLETE` means a check could not run (for example the server's log was not visible).
- `SPEED` compares the warm median with 1 second.
- `NEXT` says what the plan does next: start M2 with E2B, or test the NPU-built Whisper backup (PLAN.md decisions 1 and 2).

The warm request time is the part of release-to-text that GenieX controls. In the app, stopping the recording and pasting add a little on top, so a median close to 1000 ms is a near miss, not a pass.

## Options

| Option | What it does |
|---|---|
| `-Record` / `-RecordSeconds 4` | Record the default mic instead of text-to-speech |
| `-WavPath C:\clips\x.wav -ExpectedText "..."` | Use your own WAV and say what it contains |
| `-ServerMode Ask\|Restart\|UseExisting` | What to do if GenieX is already running (default `Ask`) |
| `-Runs 5` | Warm requests to time |
| `-GeniexPath C:\...\geniex.exe` | Use this if `geniex` is not on PATH (the installer does not add it) |
| `-LogLevel debug` | GenieX log level for the runs the gate starts (default `debug`) |
| `-ServeArgs "--think=false"` | Extra arguments when the gate starts `geniex serve` |
| `-SkipCli` | Skip the CLI check (the gate then reports INCOMPLETE) |
| `-InferTimeoutSec 240` | Longest the cold CLI step may take before it stops with FAIL |
| `-TimeoutSec 120` | Longest one server request may take |
| `-PullIfMissing` | Download the model without asking if `geniex list` does not show it |
| `-NoPrompt` | Ask nothing: no download, no server restart |
| `-StateFile <path>` | Where the gate records a server it starts (default `%LOCALAPPDATA%\Murmur\npu-gate\server-state.json`) |

## If something goes wrong

- **Any step fails or times out**: the summary names the step and its last output, and is on your clipboard. Paste it back.
- **"Could not find geniex.exe"**: run `where.exe /R C:\ geniex.exe` and pass the path with `-GeniexPath`.
- **"Recording failed"**: Settings > Privacy & security > Microphone > turn on "Let desktop apps access your microphone".
- **Server on NPU is UNKNOWN**: run again and answer yes to the restart, or add `-ServerMode Restart`.
- **CLI or server on NPU FAIL with no Hexagon lines**: that is a CPU fallback. Paste the summary back; the logs in the run folder (`cli-infer.err.log`, `server.err.log`) show why.

## Privacy

Every request goes to `127.0.0.1`. Audio, transcripts and logs stay in the run folder on the laptop. No telemetry, no cloud calls.

## What I could not confirm from the GenieX docs

These are written as best guesses and marked in the code. If one is wrong, the summary or the logs will show it.

1. **Log file location.** The docs do not give one, so the gate captures GenieX's output itself. That is why it restarts the server.
2. **Which log level prints the Hexagon lines.** The docs say `GGML_HEX_VERBOSE=1` shows `Hexagon Arch version vNN` and an HTP session. The gate sets that for the CLI run and uses `debug` level for both runs.
3. **`GGML_HEXAGON_HOSTBUF`.** It is a llama.cpp Hexagon setting (default 1). The GenieX docs never mention it, so the gate cannot confirm GenieX honours it, only that it was set.
4. **An already running server's settings.** Windows does not let a script read another process's environment. For a server an earlier gate run started and recorded, the gate trusts that record when the same process (same pid and start time) is still running. For any other server it only checks your User/Machine environment and says UNVERIFIED or WARN.
5. **`geniex infer -p` output format.** Not documented. The gate drops log-looking lines and picks the line closest to the expected sentence.
6. **`-s` system prompt with audio, `--think=false` on `serve`, and `geniex --version`.** All three are listed in the CLI reference, but not shown together with audio. If `serve` rejects `--think=false`, run with `-ServeArgs ""`.
7. **When the server loads the model.** Not documented (at start or on first request). The summary shows both "server start to answering" and "cold first request".
8. **Windows-only parts were not run in the cloud:** text-to-speech to a 16 kHz WAV (SAPI), mic recording (winmm MCI), the hidden server window, and port/process lookup. The rest of the flow was run end to end against a fake `geniex` (see below).

## Tests

No extra modules needed.

```powershell
# Unit tests for the helper module (any OS)
powershell -ExecutionPolicy Bypass -File .\tools\npu-gate\tests\NpuGate.Tests.ps1
```

```bash
# Whole-script mock run against a fake geniex (Linux/macOS, pwsh 7)
pwsh -File tools/npu-gate/tests/Invoke-NpuGate.Mock.Tests.ps1
```

## Sources

- GenieX audio input tutorial: https://geniex.aihub.qualcomm.com/en/tutorials/audio-input
- GenieX CLI reference: https://geniex.aihub.qualcomm.com/en/run/cli/reference
- GenieX local server: https://geniex.aihub.qualcomm.com/en/run/cli/local-server
- GenieX troubleshooting (NPU check with `GGML_HEX_VERBOSE=1`): https://geniex.aihub.qualcomm.com/en/resources/troubleshooting
- llama.cpp Snapdragon backend (`GGML_HEXAGON_HOSTBUF`, HTP log lines): https://github.com/ggml-org/llama.cpp/blob/master/docs/backend/snapdragon/README.md
