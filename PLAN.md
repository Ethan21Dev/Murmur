# Murmur — Plan

v1.0 · Status: Ready to build · 2026-12-17

Name "Murmur" confirmed Dec 17. Built from Ethan's project brief (Dec 17). Anything not stated in the brief is marked ASSUMED.
This file began as an export of the original plan document and is now the working plan.

## Decisions from the v1.0 gap check (Dec 17, confirmed)
1. A speech model built for the NPU but run outside GenieX (for example Whisper from Qualcomm AI Hub) is allowed only as a backup if Gemma 4 E2B misses the speed target, and it must run on the NPU.
2. If that backup is used, short sentences skip formatting; only longer text goes through a second model for formatting.
3. Setup asks once whether to start Murmur at login, with "on" preselected, so the model stays warm.
4. ~~If GenieX is already running without GGML_HEXAGON_HOSTBUF=0, Murmur warns and offers to restart GenieX itself.~~ Changed Dec 18 (see change log): Murmur starts GenieX without GGML_HEXAGON_HOSTBUF and falls back to HOSTBUF=0 only if that server fails.
5. Formatting acceptance criterion added (section 4).
6. Defaults confirmed: formatting automatic with an off switch, settings and vocabulary saved as JSON in AppData, recording with NAudio.

## 1. Overview
An original Windows ARM64 desktop dictation app for Ethan's Dell XPS 13 (9345), Snapdragon X Elite, 32 GB RAM. Hold a hotkey, speak, release, and cleaned text is typed at the cursor in whatever app is active. All speech recognition runs locally through GenieX on the Hexagon NPU, and the core workflow works offline once models are downloaded. Wispr Flow is a reference for broad feature ideas only; name, UI, icons and wording are original.

## 2. Goals and non-goals
Goals:
- Push-to-talk dictation into any app, fully local, on the NPU.
- Clear status at every step, and honest reporting of NPU vs CPU.
- Works with Wi-Fi off after setup.

Non-goals (v1):
- Live word-by-word streaming (v1 is record, release, process, insert).
- Any cloud transcription, telemetry, LAN exposure or remote endpoints.
- Reading window contents.
- CUDA/NVIDIA support.

## 3. Scope: v1 vs later
v1 (confirmed Dec 17):
- Phase 1 NPU audio gate.
- Hotkey (hold and toggle), mic select + level, overlay, tray, single instance, start at login (opt-in).
- Record WAV, send to GenieX, insert text with clipboard restore.
- Styles: plain and message only.
- Custom vocabulary and whole-word correction rules (global).
- Filler-word cleanup, on by default (confirmed Dec 17). Self-corrections (Ethan asked Dec 18): when he starts a phrase and changes his mind mid-sentence, only what he meant is kept. Done in the same model request as filler cleanup and turned off by the same cleanup toggle. Smart formatting (Ethan asked Dec 17): turns spoken lists into bullet or numbered lists, adds paragraph breaks, and tidies text layout while keeping the meaning. Done in the same model request; ASSUMED automatic with an off switch.
- GenieX client: health check, timeouts, optional auto-launch, NPU log check.
- On/off switch in the tray that frees the NPU and memory when dictation isn't needed (Ethan, Dec 18).

Later (v1.1+), confirmed Dec 17:
- Formal and code styles.
- Per-app style profiles and per-app correction scope.
- "Fix last dictation" editor, undo/copy action.
- Local history (off by default, with clear).
- Separate text-only cleanup model.

## 4. Features and acceptance criteria
- [x] NPU gate (passed in M1, Dec 18): done when a sample WAV returns a transcript via `geniex infer --compute npu` and via the server's `/v1/chat/completions` with `input_audio`, and logs show HTP/NPU use (CPU fallback fails the gate).
- [ ] Hotkey: done when hold-to-record and toggle both work over a text editor, a browser and a terminal.
- [ ] Insert: done when text lands at the cursor and the previous clipboard is restored.
- [ ] Overlay: done when idle, recording, processing, success and error states each show clearly.
- [ ] Vocabulary/corrections: done when a custom term and a whole-word rule apply even with model cleanup off.
- [ ] GenieX client: done when "GenieX isn't running", timeout and NPU load failure each show an actionable message and the app recovers. (Dec 18: GenieX stopped and restarted on the laptop; timeout and NPU load failure covered by unit tests only, since they can't be caused on purpose.)
- [x] Offline (Ethan, Dec 18: "Offline worked"): done when a full dictation works with Wi-Fi off.
- [ ] Cleanup: done when "um" and "uh" are removed, and a sentence like "Send it Tuesday, no, Wednesday" comes out as "Send it Wednesday"; with cleanup off, both come through as spoken.
- [ ] Formatting: done when a spoken list of three items comes out as a bullet list.
- [x] Speed (Dec 18, 0.5.0 log: short takes 551 ms and 879 ms release to text; longer takes about 1.2 s): done when a five-word sentence shows up in under 1 second after key release.

## 5. User flows and UI
Main flow: press hotkey → overlay shows Recording with level → release → Processing → text inserted → Success, overlay fades. Tray menu: Pause dictation, Settings, Quit. Settings: hotkey + mode, microphone, style, vocabulary, correction rules, cleanup toggle, start at login, launch GenieX automatically, model name. Overlay and icons are original (small pill at bottom center above the taskbar, confirmed Dec 17).

Default hotkey: hold Alt + the backtick/tilde key (` ~, left of 1) (changed Dec 18; no common Windows or VS Code binding), changeable in Settings. ASSUMED: Murmur swallows the ` keystroke while the hotkey is held so no stray backtick is typed, and must stop the app's menu bar from activating when Alt is released after dictating.

## 6. Architecture
Components: Hotkey service (low-level keyboard hook) → Recorder (WASAPI capture to temp WAV in app-data) → GenieX client (HTTP to 127.0.0.1:18181, optional process launcher that runs `geniex serve --think=false --keepalive 86400` without GGML_HEXAGON_HOSTBUF (falling back to `GGML_HEXAGON_HOSTBUF=0` if that server fails, changed Dec 18) with its output in `logs\geniex.log`, and a log check for the NPU lines) → Text pipeline (prompt style, then deterministic vocabulary/corrections) → Inserter (clipboard save, paste, restore) → UI (overlay, tray, settings). One audio-capable model does transcription plus light cleanup in a single request.

## 7. Tech stack
- .NET 10 (LTS) built natively for win-arm64 (confirmed Dec 17 as .NET 9; moved to .NET 10 on Dec 18 because .NET 9 support ended Nov 10, 2026, see change log).
- WPF for tray, overlay and settings (confirmed Dec 17).
- Audio capture: NAudio (WASAPI) (confirmed Dec 17), confirm it runs on ARM64.
- GenieX v0.13.0 on the laptop; model `google/gemma-4-E2B-it-qat-q4_0-gguf`.
- No CUDA or NVIDIA dependencies.

Load time (Ethan wants it short, Dec 17). Proposed, ASSUMED:
- Keep the model warm: GenieX server starts at login and loads the model once, so each dictation pays no load time.
- Default model: Gemma 4 E2B q4_0, the smallest audio-capable model GenieX documents.
- Milestone 1 measures cold load time and time from key release to text.
- If E2B is too slow, test a dedicated speech model built for the Snapdragon NPU (for example a Whisper build from Qualcomm AI Hub) as a fallback, checked in M1.

Speed target (confirmed Dec 17): a short sentence of about five words shows up in under 1 second from key release; longer dictation may take a little longer. Measured in M1. GenieX v0.13.0 is installed and running on the laptop (confirmed Dec 17). If Gemma 4 E2B misses the target, the NPU-built speech model becomes the default. Processing audio while speaking is a v1.1 item.

## 8. Data model
- Settings JSON in %AppData%.
- Vocabulary and correction rules as JSON lists.
- Audio stays in memory for the length of one dictation and is never written to disk (changed Dec 18, see change log). Audio history, if added later, is off by default.
- History (later): local file or SQLite, off by default.

## 9. Integrations
GenieX local server only, at http://127.0.0.1:18181, loopback-bound. No API keys, no costs, no network calls besides the first-run model download.

## 10. Security and privacy
Audio and text never leave the laptop. Server stays loopback-only. No telemetry. Temp audio deleted by default. Window contents never read; per-app profiles (later) use process name only.

## 11. Hosting and deploy
Runs on the laptop only. Delivered as an ARM64 MSIX installer (confirmed Dec 17), with source, setup guide, model-download guide and troubleshooting guide.

## 12. Testing plan
Unit tests for the text pipeline, vocabulary/corrections and GenieX client (mocked server). Manual laptop tests in the brief's order: sample on NPU, live mic offline, hotkey in editor/browser/terminal, clipboard restore, then cancel, timeout, empty audio, mic denied, GenieX shutdown, NPU load failure.

## 13. Milestones
- [x] M1: NPU audio gate (laptop). Stop and report if it fails. Passed Dec 18: E2B stays the default.
  - [x] Gate tooling written and tested in the cloud: `tools/npu-gate/Invoke-NpuGate.ps1`, helper module, 69 unit tests and 9 mock end-to-end runs pass (Dec 17; model check, progress lines and step timeouts added Dec 18 after the first laptop run sat silent at the CLI step; CLI spinner text stripped and CLI transcript made info only Dec 18; server state file for UseExisting runs Dec 18).
  - [x] M1 run guide: `tools/npu-gate/README.md` (Dec 17).
  - [x] Gate run on the XPS 13 with GenieX v0.13.0 (Dec 17 evening, two runs; passed on the server path).
    - Dec 18 TTS-sample run: server transcript exact (WER 0), CLI and server both on the NPU (HTP0 session, Hexagon v73), HOSTBUF=0 OK, warm release-to-text median 594 ms (576 to 632). Cold: first server request about 10.3 s, CLI cold run about 14.1 s. It showed FAIL only because the CLI transcript scorer read spinner text; fixed below. E2B stays the default; no switch to Whisper.
    - Dec 18 mic run (-Record, Ethan's own voice, -ServerMode UseExisting on the server the TTS run started): server transcript exact (WER 0), CLI on the NPU (HTP0, v73), warm release-to-text median 630 ms (613 to 648; prompt+audio 233 ms, generation 205 ms), CLI cold run about 22.4 s. It printed FAIL from the old CLI scoring ("encoding..." spinner lines), and Server on NPU UNKNOWN plus a HOSTBUF warning because it could not see the running server's log; that server was the one the TTS run started with HOSTBUF=0, whose log showed the HTP0 session. Both fixed below.
    - Cold load is about 10 s, so M2/M3 must load and warm the model when Murmur starts at login, before the first dictation.
- [x] M2: Shell: tray, single instance, settings, hotkey, overlay. Merged Dec 18 (PR #2).
  - [x] Shell code written and tested in the cloud (Dec 18): `src/Murmur.Core` (settings store, hotkey engine, overlay state, dictation flow with a stand-in pipeline) and `src/Murmur.App` (WPF tray, low-level keyboard hook, overlay, settings window, single instance, start at login). 76 unit tests pass; the app builds for win-arm64.
  - [x] Laptop test guide: `docs/M2-shell-test.md` (Dec 18).
  - [x] Laptop check on the XPS 13 (Dec 18): Ethan ran the app and was happy with how it works ("I like the way that it works"). He didn't report the checklist line by line, so the hotkey and overlay criteria in section 4 are rechecked with real dictation in M3. One unit test failed on Windows only (time zone in the test clock); fixed.
- [x] M3: Recording + GenieX client + insert with clipboard restore. Merged Dec 18 (PR #3).
  - [x] Code written and tested in the cloud (Dec 18): audio conversion to 16 kHz mono WAV, silence check, splitting of long takes, GenieX client (loopback only, no proxy, timeouts), GenieX start and model warm-up at launch, dictation pipeline; in the app, WASAPI microphone capture (NAudio 3.3.0), paste with clipboard restore, microphone picker and GenieX status. 126 unit tests pass; the app builds for win-arm64.
  - [x] Laptop test guide: `docs/M3-dictation-test.md` (Dec 18).
  - [x] Laptop check on the XPS 13 (Dec 18): GenieX loaded at start (about 13 s), three takes pasted, release to text 870, 960 and 936 ms (model 700 to 868 ms, microphone stop 72 to 207 ms), 48 kHz stereo mic converted fine. Ethan said "Merge and start M4". He didn't report the checklist line by line (apps, clipboard restore, long take, error cases), so those section 4 boxes stay open and are rechecked in M4's laptop check. Speed is under 1 s but tight; M4 logs each step's time.
- [x] M4: Vocabulary, corrections, cleanup toggle (fillers and self-corrections), plain/message styles. Merged Dec 18 (PR #4). Ethan was fine with the speed at about 1.2 s release to text ("okay if not perfect"), so the Speed criterion in section 4 stays open but isn't chased further in v1.
  - [x] Code written and tested in the cloud (Dec 18): prompt built from settings (cleanup, formatting, vocabulary; everything off gives the M1 gate prompt), text rules after the model (vocabulary spelling, whole-word correction rules, Message style), line breaks kept for lists, Text tab in Settings, per-step timings and token counts in the log. 165 unit tests pass; the app builds for win-arm64.
  - [x] Fix after Ethan's first M4 test (Dec 18: fillers were removed, but self-corrections and lists weren't made): short examples in the prompt, and a backstop after the model for correction cues and spoken lists of three or more items. 206 unit tests pass.
  - [x] Second fix (Dec 18: Ethan's list didn't come out, and he expected a numbered list): lists are numbered by default, with a Lists setting (Numbered or Bulleted) under formatting; the backstop also catches lists the model writes without commas, with capitals, or with the lead-in before the first comma. 226 unit tests pass.
  - [x] Speed fixes (Dec 18, Ethan: "Build all three"): trim silence before sending, short prompt with Murmur removing fillers itself, and no wait for the microphone to close. 245 unit tests pass.
  - [x] List spacing (Dec 18, Ethan: blank line between every list item): Murmur closes up blank lines between items and keeps one blank line before and after the list. 253 unit tests pass.
  - [x] Smaller trims and a speed test (Dec 18, Ethan: "Build both"): the prompt no longer asks the model for lists (Murmur makes them), audio is converted to 16 kHz mono while recording, the text pass is warmed up at start, and `tools/speed-test/Invoke-SpeedTest.ps1` measures GenieX's writing speed and prompt reuse with and without the HOSTBUF workaround. 258 unit tests pass.
  - [x] Start GenieX without GGML_HEXAGON_HOSTBUF (Dec 18, Ethan: "Drop the setting"): audio is read about 35% faster with the same words. If GenieX started that way exits, never answers, fails the warm-up or fails a take with a server error, Murmur stops it and starts it again with HOSTBUF=0 for the rest of the session, and logs why. v0.4.4, 265 unit tests pass.
  - [x] Keep the model loaded (Dec 18, Ethan: "Build the keepalive fix"): GenieX unloads the model after 300 s idle by default, so a take after a break reloaded it (13.4 s). Murmur now starts GenieX with `--keepalive 86400` (24 hours). v0.4.5, 266 unit tests pass.
  - [x] Laptop test guide: `docs/M4-text-test.md` (Dec 18).
  - [x] Laptop use on the XPS 13 (Dec 18): fillers, self-corrections and numbered lists work in Ethan's takes, list spacing as he asked, 0.4.5 first take 1.27 s release to text. The checklist lines not reported one by one (other apps, clipboard restore, vocabulary and a rule with cleanup off, Message style) moved to the M5 laptop check.
- [x] M5: Error handling, offline test, installer and guides. Merged Dec 18 (PR #5) at Ethan's word ("Offline worked, merge"); the open lines below stay open. Also: confirm NPU use from GenieX logs (moved from M3, Dec 18). (The HOSTBUF warning was dropped Dec 18; see change log.)
  - [x] Code written and tested in the cloud (Dec 18): actionable messages for GenieX not running, not found, start and load timeouts, missing model, NPU load failure, CPU fallback and take timeouts; a 30-second watch that restarts a GenieX Murmur started if it closes and notices a GenieX that appears; the hotkey says at once when GenieX has a problem; tray items Restart GenieX and Open logs folder; GenieX's output in `logs\geniex.log` and the NPU check after each model load (Settings "Runs on", tray "(NPU)"); start at sign-in as an MSIX startup task when installed. v0.5.0, 296 unit tests pass; the app builds for win-arm64.
  - [x] Laptop check of the NPU line (Dec 18): "not confirmed" at GenieX log level info; Ethan's debug run showed "ggml-hex: Hexagon Arch version v73" and "device 0: HTP0". At his word ("Build it"), GenieX's log is debug by default, Murmur logs when the check finds no NPU lines, and notes once if geniex.log passes 20 MB. v0.5.1, 301 unit tests pass.
  - [x] Installer tooling (Dec 18): `tools/installer/Build-Msix.ps1`, manifest, icons and 19 script tests; self-contained win-arm64 publish checked in the cloud. Packing, signing and installing run on the laptop.
  - [x] Guides (Dec 18): `docs/setup.md`, `docs/model-download.md`, `docs/troubleshooting.md`, `tools/installer/README.md`.
  - [x] Laptop test guide: `docs/M5-test.md` (Dec 18).
  - [x] Laptop check on the XPS 13 (Dec 18): "Runs on: NPU (Hexagon v73)", silent takes not sent, Restart GenieX from the tray, GenieX stopped by hand and restarted by Murmur in about 17 s, and a dictation with Wi-Fi off (Ethan: "Offline worked").
  - [ ] Still open, after the merge (docs/M5-test.md section 5): dictation in Dia and Windows Terminal, toggle mode, clipboard restore, cleanup on/off phrases, a spoken list, vocabulary and a correction rule with cleanup off, Message style.
  - [ ] Installer built, signed and installed on the XPS 13. Signing adds a certificate Windows trusts, so it waits for Ethan's decision.
- [x] On/off switch (added Dec 18 at Ethan's request, see change log): tray **Dictation on** frees the NPU by stopping Murmur's GenieX; quitting Murmur stops it too.
  - [x] Code written and tested in the cloud (Dec 18): Off state, turn on/off during a start, a GenieX from an earlier Murmur taken back, quit stops only Murmur's own GenieX, switch saved in settings. v0.6.0, 310 unit tests pass.
  - [x] Laptop check (Dec 18): Ethan: "The button worked", and Task Manager showed shared memory going down when off and up when on; `Get-Process geniex` found no GenieX while off. Merged (PR #6) at his word ("Merge it"). Test steps: docs/onoff-test.md.
- [ ] Public release prep (added Dec 18 at Ethan's request, see change log): an easy installer for other people and a repo ready to make public.
  - [x] Written in the cloud (Dec 18): `installer/` (Inno Setup Setup.exe, per user, GenieX and processor checks, offers the model download), GitHub Actions workflow that tests and builds it, README with banner and requirements, THIRD-PARTY-NOTICES.md, app icon, personal paths taken out of the docs. Version 1.0.0.
  - [ ] Ethan: run the Installer workflow, try the Setup.exe on the XPS 13, choose a license, then make the repo public and publish a release (his steps).

## 14. Risks and open questions
- Gemma 4 E2B audio on the NPU may not work on GenieX v0.13.0; that is the gate.
- Gemma 4 E4B audio is unconfirmed; don't assume it.
- Latency per clip on the NPU is unknown until M1.
- Global hotkeys and paste may be blocked in elevated (admin) windows.
- An LLM can "answer" instead of transcribe; the prompt must hold it to the spoken words.

## 15. Definition of done (v1)
All v1 acceptance criteria pass on the XPS 13 with Wi-Fi off, the app reports the model and confirms NPU use from GenieX logs, and the installer plus guides are delivered.

## 16. Steps that can't run in the cloud
- M1 NPU gate (needs the Snapdragon NPU and GenieX).
- All hotkey, mic, paste and overlay tests.
- Building and testing the ARM64 installer on Windows.
- Offline test. Cloud sessions can write the code and unit tests; everything above runs on the laptop.

## 17. Change log
- Dec 17: M1 split into cloud-written gate tooling (done) and the on-laptop run (pending). No scope change.
- Dec 18: Default hotkey changed from hold Ctrl + Windows to hold Ctrl + ` (backtick/tilde), at Ethan's request. Start-menu suppression dropped, since the Windows key is no longer involved. Ctrl + ` is VS Code's terminal toggle and Murmur takes it while running.
- Dec 18: Default hotkey changed again to hold Alt + `, because Ctrl + ` clashes with VS Code's terminal toggle (Ethan: "Pick another key"). Added: suppress menu-bar activation on Alt release.
- Dec 17: M1 test sentence is "What is the weather today", a question on purpose, so the gate also catches the model answering instead of transcribing (risk in section 14).
- Dec 18: Gate verdict now rests on the server path (CLI on NPU, server transcript, server on NPU). The CLI transcript is info only (WARN, not FAIL), since Murmur talks to the server. CLI output is cleaned of spinner frames and carriage-return redraws before scoring. /v1/models names with a :Q4_0 suffix no longer trigger a warning. No scope change.
- Dec 18: A server the gate starts is recorded (pid, start time, HOSTBUF, log files) in %LOCALAPPDATA%\Murmur\npu-gate\server-state.json, so a later -ServerMode UseExisting run checks its NPU log and HOSTBUF instead of reporting UNKNOWN/WARN. CLI spinner lines such as "encoding..." are dropped before scoring, and NPU evidence lines are trimmed to the ggml-hex part. M1 marked passed on the server path. No scope change.
- Dec 18: Tech stack moved from .NET 9 to .NET 10 (LTS). .NET 9 reached end of support on Nov 10, 2026, so building v1 on it would ship without security fixes. Same WPF and win-arm64 plan; no scope change.
- Dec 18: M2 hotkey details, ASSUMED: Esc while recording cancels the take, and in hold mode a tap shorter than 250 ms is ignored. When the hotkey fires while Alt or Win is held, Murmur sends an unassigned key (0xE8) so releasing Alt doesn't open the app's menu bar. The ` key-up is swallowed even if Alt is released first.
- Dec 18: M2 overlay shows on the primary monitor's work area, ASSUMED. Multi-monitor placement can follow later.
- Dec 18: Start at login uses the per-user Run registry key (HKCU) until the MSIX installer in M5, which will switch to an MSIX startup task. Settings that later milestones use (style, cleanup, model, launch GenieX) are saved in M2 but not acted on yet; microphone, vocabulary and corrections UI come in M3 and M4. No scope change.
- Dec 18: M3 keeps each take's audio in memory and sends it straight to GenieX, instead of writing a temp WAV to app-data. Nothing to clean up and nothing left on disk if Murmur crashes. Section 8 updated.
- Dec 18: M3 details, ASSUMED: takes with no sound above about -48 dBFS, or shorter than a quarter second, are not sent to the model ("Didn't hear anything"). Takes longer than 28 s are split at a pause and sent as several requests, because Gemma's audio input is documented for clips of about 30 s; the 30 s limit on GenieX is not measured yet.
- Dec 18: M3 paste details: Murmur waits up to 1.5 s for the hotkey's modifier keys to be let go before sending Ctrl+V; if Alt is still held, the text is left on the clipboard and the overlay says to press Ctrl+V. The previous clipboard comes back 400 ms after the paste unless something else was copied meanwhile. Murmur's clipboard text is marked so Windows clipboard history and cloud clipboard skip it.
- Dec 18: M3 starts GenieX itself when "Start GenieX automatically" is on: `geniex serve --think=false` with GGML_HEXAGON_HOSTBUF=0, hidden, as the M1 gate did, then sends a half-second silent clip to load the model. GenieX keeps running after Murmur quits. Per-clip timeout is 20 s once the model is loaded and 120 s before.
- Dec 18: Moved to M5 (scope moved, not dropped): the warning and restart offer when GenieX is already running without GGML_HEXAGON_HOSTBUF=0 (decision 4), and confirming NPU use from GenieX's logs. Both need GenieX's log output, which M5's error-handling work covers. M3 starts its own GenieX with the variable set.
- Dec 18: NAudio 3.3.0 (current stable line) is used. It marks WasapiCapture obsolete in favour of a new recorder API; Murmur keeps WasapiCapture for now and can move later. Overlay errors now wrap and stay 6 s instead of 4 s so longer fixes can be read. Esc cancels only while recording, not while GenieX is working.
- Dec 18: Added to M4 at Ethan's request ("Add it to M4"): self-corrections. When he starts a phrase and changes his mind mid-sentence, the text keeps only what he meant. Same model request as filler cleanup, under the same cleanup toggle; new Cleanup acceptance criterion in section 4. M3 still writes the words exactly as spoken.
- Dec 18: M4 adds a separate "Format lists and paragraphs" switch (on by default) beside the cleanup switch, ASSUMED, because formatting can put line breaks into a terminal. Section 3 already called for an off switch for formatting; this makes it its own setting. No scope change.
- Dec 18: M4 text rules, ASSUMED: the model gets the vocabulary (the first 60 words, up to 600 characters) at the end of its instructions, so the fixed part stays the same between takes. After the model, Murmur fixes spacing and capitals only for vocabulary words with an unusual shape (GenieX, iPhone, NASA, Wi-Fi, Node.js), so a plain name like "May" never changes the verb "may". Correction rules are whole-word, ignore case, run in list order after the vocabulary, keep a capital at the start of a sentence when the rule's text is all lowercase, and an empty replacement removes the words. Rules and vocabulary apply with cleanup off, as section 4 requires.
- Dec 18: Message style, ASSUMED: it only drops the final full stop of a one-sentence, one-line message, done by Murmur after the model rather than in the prompt, so style never changes the prompt or the words. Plain leaves the text as the model wrote it.
- Dec 18: Formatting makes a list only for three or more spoken items, matching the section 4 criterion; two items stay in the sentence.
- Dec 18: The log now records each take's stop, model, rules and paste times, the prompt length and the server's token counts, so the cost of the cleanup and formatting instructions can be measured on the laptop with them on and off. The dictated text is still never logged.
- Dec 18: First M4 laptop test: Gemma 4 E2B removed fillers but kept self-corrections and didn't make lists from the instructions alone. Added short examples to the prompt (prompt with cleanup and formatting on is now about 1,190 characters, against 351 for the gate prompt), and a backstop that Murmur runs after the model, ASSUMED. With cleanup on, it fixes corrections signalled by "no", "nope", "sorry", "actually", "wait", "I mean", "or rather", "make that" and "scratch that". It keeps the new words and drops as many old words as were replaced, or back to the same starting word ("at the cafe, I mean at the library"). The weaker cues (no, sorry, actually, wait) only count when the two words are the same kind (days, months, numbers, times, names), so "It's, actually, pretty good" stays. With formatting on, a sentence becomes a list when three or more short items (five words or fewer) follow a lead-in such as need, buy, bring, pack, include or are, or a colon. Both stay off when their switch is off. Starting Murmur with MURMUR_LOG_TEXT=1 logs the model's text and the final text, for that run only; otherwise the log still holds no dictated text.
- Dec 18: Lists are numbered ("1.", "2.") by default, because Ethan expected a numbered list, ASSUMED as the default. A new Lists setting on the Text tab switches to bullets ("- "). It applies to lists from the model and from Murmur's backstop, only with formatting on, and only to runs of two or more list lines. The list backstop now also handles "eggs milk and bread" with no commas (one plain word per item after a lead-in, never words like "my", "home" or days), a lead-in before the first comma ("For the trip, pack a tent, ..."), "is" and "of" as lead-ins, and moves a leading "to" into the lead-in. No scope change.
- Dec 18: Speed fixes after the second M4 laptop test (release to text 1.26 to 1.78 s for 7 to 12 s takes holding about 3 s of speech; the model costs about 1.6 ms per input token, about 40 ms per second of audio). Ethan said "Build all three". (1) Silence is trimmed before the model: 0.3 s kept before the first loud window and 0.4 s after the last, pauses over 0.8 s shortened to 0.8 s, ASSUMED values. (2) The prompt goes back to a short form, about 600 characters with cleanup and formatting on (was 1,190; the gate prompt is 351), without examples; with cleanup on, Murmur removes um, uh, er and hmm itself after the model, before the self-correction and list fixes. (3) "Keep the mic open" is done as: on release Murmur takes the audio it has at once and closes the microphone in the background, ASSUMED, so release no longer waits for the close and Windows still stops showing the microphone in use right after each take. Keeping the microphone open between takes was not done, because it would leave the microphone light on while Murmur is idle. No scope change.
- Dec 18: List spacing at Ethan's request ("I only want a space in between what's said before the list and what's said after the list. In the list, there doesn't need to be a space."): with formatting on, Murmur removes blank lines between list items, then puts one blank line between the text before the list (including its lead-in, such as "I need to buy:") and the list, and one between the list and the text after it. It runs before numbering, so a list the model spread over blank lines is numbered as one list. Apps that add their own space after each pasted line (Word, Outlook, Google Docs) can still show gaps; Murmur pastes plain text and can't change that. No scope change.
- Dec 18: Ethan's 0.4.2 log showed model time is about 1.3 ms per token read plus about 58 ms per token written, so the reply's length is the main cost. At his word ("Build both, and I actually did say milk twice"): the model is no longer asked for lists, only paragraphs (prompt 513 characters with everything on), because Murmur makes lists itself and list markers cost output tokens; audio is turned into 16 kHz mono while recording; the text pass runs once at start. A speed test script measures GenieX's writing speed and prompt reuse with and without GGML_HEXAGON_HOSTBUF=0 and puts GenieX back the way Murmur runs it. Repeated list items are kept, because people do say an item twice. No scope change.
- Dec 18: Ethan's speed test: writing about 33 ms per token with or without GGML_HEXAGON_HOSTBUF=0; without it a long text prompt is read about 2.5 times faster; prompt reuse only partly works (with HOSTBUF=0) and would save about 15 ms on Murmur's short prompt, so it isn't used. HOSTBUF=0 stays until audio is checked. At his word ("Add the audio check") the speed test gains an audio step: the same Windows-voice sentence at about 2 s and 8 s, timed for audio intake, plus a full transcript to check the words. Script only; Murmur unchanged. No scope change.
- Dec 18: SCOPE CHANGE at Ethan's word ("Drop the setting"), after his audio speed test (without HOSTBUF: 2.25 s clip read in 297 ms vs 460 ms, transcript 451 ms vs 598 ms, words exact both ways). Murmur 0.4.4 starts GenieX without GGML_HEXAGON_HOSTBUF. Fallback: if a GenieX that Murmur started this way exits, never answers, fails the warm-up, or fails a take with a server error or bad reply (not a timeout), Murmur stops it and restarts it with HOSTBUF=0 for the rest of the session, and writes the reason in the log. A GenieX that was already running is used as it is and never restarted for this. Decision 4 and the M5 item (warn when GenieX runs without HOSTBUF=0) are dropped, because running without it is now the normal case. The speed test now puts GenieX back without HOSTBUF.
- Dec 18: Ethan's 0.4.4 take after a 14-minute break took 13.4 s: `geniex serve --help` shows `--keepalive` (model idle timeout, default 300 s), and his Dec 17 log showed the same reload with HOSTBUF on. At his word ("Build the keepalive fix") Murmur 0.4.5 starts GenieX with `--keepalive 86400` (24 hours; GenieX's docs don't say whether 0 or -1 means never, so an explicit value is used). The model then stays in memory up to a day after the last take, also after Murmur quits. A GenieX that was already running keeps its own setting. The speed test starts GenieX the same way. No scope change.
- Dec 18: M5 details, ASSUMED: when Murmur starts GenieX, it runs it through `cmd.exe /c ... > logs\geniex.log 2>&1`, so GenieX's output is kept without a pipe to Murmur (a pipe would break when Murmur quits and GenieX keeps running). The previous run's log is kept as `geniex.old.log`. GenieX's log level was info (GENIEX_LOG) at first, or MURMUR_GENIEX_LOG when set; changed to debug in 0.5.1 (see below). Murmur reads only lines that match the M1 gate's NPU patterns. A GenieX started outside Murmur shows "not confirmed", because its log can't be read.
- Dec 18: M5 recovery, ASSUMED: every 30 seconds Murmur checks whether the GenieX it started has exited (then starts it again) and rechecks GenieX when it wasn't running or wasn't found. After a failure (start or load timeout, NPU error) it doesn't retry by itself, so a broken GenieX isn't restarted over and over; Restart GenieX in the tray, or pressing the hotkey, tries again. Pressing the hotkey while GenieX has a problem shows the message before recording. A take that times out makes Murmur warm the model again, so the next take gets the longer timeout. Restart GenieX stops only a GenieX that Murmur started; one started by hand is only checked again. A warm-up error that says the model is missing (HTTP 404, or "model not found" and similar) shows the `geniex pull` command. No scope change.
- Dec 18: MSIX, ASSUMED: self-contained win-arm64 (no .NET runtime needed), identity Murmur.Dictation, publisher "CN=Murmur Local", Windows 10 2004 or later. File and registry write virtualization are off (restricted capability unvirtualizedResources), so the installed app uses the same settings and log folders as a source build and GenieX sees its own model files. Start at sign-in is the startup task MurmurStartup; the installed app removes a source build's Run entry. The app now targets net10.0-windows10.0.19041.0 for the Windows startup-task API. makeappx and signtool come from the Windows SDK, or from Microsoft.Windows.SDK.BuildTools 10.0.28000.3231 (pinned, SHA-256 checked) downloaded into the repo with -FetchBuildTools. The script never installs, publishes or trusts a certificate; signing is opt-in (-Sign, -NewCertificate) and the certificate trust and install steps are printed for Ethan to run. No scope change.
- Dec 18: Murmur also looks for geniex.exe in `%LocalAppData%\GenieX CLI`, where the GenieX v0.13.0 installer put it on the XPS 13. The microphone message now also names Murmur's own switch, which the installed app gets in Windows' microphone settings. No scope change.
- Dec 18: First M5 laptop test: at GenieX log level info, geniex.log had no Hexagon lines, so "Runs on" said "not confirmed". A run with MURMUR_GENIEX_LOG=debug showed "ggml-hex: Hexagon Arch version v73" and "ggml-hex: device 0: HTP0", and the log was 54 KB after start and a few takes. At Ethan's word ("Build it"), Murmur 0.5.1 starts GenieX with GENIEX_LOG=debug (MURMUR_GENIEX_LOG still overrides it), writes "GenieX log doesn't show NPU lines yet" on the first read and "still doesn't" on the last of five, and notes once in murmur.log if geniex.log passes 20 MB, ASSUMED limit. The log can't be cut short while GenieX writes it, so it grows until Murmur next starts GenieX. No scope change.
- Dec 18: SCOPE ADDITION at Ethan's request ("I would like an on-and-off switch because I'll be running some pretty heavy models on the same chip, and I could use the space when I'm not using it"). v0.6.0 adds **Dictation on** to the tray menu. Off stops the GenieX that Murmur started, which unloads the model and frees the NPU and memory; the hotkey then says dictation is off. On starts GenieX and loads the model again (about 10 s). The switch is saved in settings (DictationOn, default on), so Murmur started while off stays off, ASSUMED. Pause dictation is unchanged (hotkey only, model stays loaded). A GenieX started outside Murmur is never stopped; turning off then says so.
- Dec 18: CHANGED with the switch: quitting Murmur now stops the GenieX it started, so the model doesn't stay loaded for up to a day (M3 kept GenieX running after Murmur quit). The next Murmur start loads the model again, about 10 s, in the background. Murmur records the GenieX it starts in %LocalAppData%\Murmur\geniex-started.json (cmd.exe pid, start time, log path), so after a crash or a Murmur closed without Quit, the next Murmur takes that GenieX back and can still stop it; the start time guards against Windows reusing the pid. ASSUMED.
- Dec 18: SCOPE ADDITION at Ethan's request ("I want you to build an installer, but I also want you to make this ready for me to make it public ... tells the possible user that it's only for my specific computer ... install process is easy and seamless ... the AI model will take a while to download"). Added, ASSUMED: a Setup.exe made with Inno Setup instead of the MSIX for other people, because an MSIX only installs when its certificate is trusted, and a self-signed one means every user adds a certificate as an administrator. Setup.exe installs per user (no admin) into %LocalAppData%\Programs\Murmur, refuses non-ARM64 Windows, warns on a processor that isn't Snapdragon, checks for GenieX (with a page and a link to Qualcomm's install guide when it's missing), and offers `geniex pull` for the model (about 4.0 GiB per GenieX's docs) with GenieX's progress window. Unsigned for now, so SmartScreen warns once (GenieX's own installer does the same); signing needs a paid certificate or service, Ethan's decision. The uninstaller removes Murmur's start-at-login entry and keeps settings and logs. It's built by `installer/Build-Installer.ps1`, also on GitHub Actions (Windows runner) so nothing is installed on the laptop; the workflow uploads the file as an artifact and never makes a release. Version set to 1.0.0. The MSIX script stays for people who build it themselves.
- Dec 18: Privacy pass before going public: personal folder paths replaced in docs, tests and scripts with %LocalAppData% or $HOME; the link to the private plan document removed. Kept: the name Ethan and quotes in this plan (his GitHub name is public), and the test notes. Git history still holds the old paths and his GitHub email on the merge commits; Ethan chose to keep the history ("I'm fine with the history").
- Dec 18: At Ethan's word ("Delete CLAUDE.md too"), CLAUDE.md is removed from the repo before it goes public (it mentioned his other projects; its text is kept outside the repo for future sessions), and the MIT License is added, copyright Ethan21Dev. The installer copies LICENSE.txt next to the app.
- Dec 18: At Ethan's request, the third-party notices, README, model guide and installer's requirements page link the official pages for GenieX (Qualcomm's install guide) and the model (google/gemma-4-E2B-it-qat-q4_0-gguf on Hugging Face). Corrected: Gemma 4 is released under Apache 2.0 (its model card), not the older Gemma terms of use.
- Dec 18: At Ethan's word ("Automate it"), the Installer workflow gains a release job: on a v tag that matches the app version, it checks the installer's SHA-256 and creates the release "Murmur <version>" with notes from installer/release-notes.md, attaching the .exe and .sha256 (or replaces them if the release exists). Only that job can write to the repo.
