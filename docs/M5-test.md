# Milestone 5: errors, NPU check and offline test on the laptop

Milestone 5 makes Murmur say what's wrong and recover by itself where it can:

- **Clear messages** for GenieX not running, not found, slow to start, slow to load the model, the model missing, an NPU load failure, a CPU fallback and a dictation that times out. Each says what to do; [troubleshooting.md](troubleshooting.md) lists them all.
- **Recovery.** Every 30 seconds Murmur checks whether the GenieX it started has closed (and starts it again), or whether a GenieX that wasn't running or wasn't found is there now. Pressing the hotkey while GenieX has a problem shows the message at once, before you speak, and checks again. A dictation that times out makes Murmur check the model again.
- **Tray menu:** **Restart GenieX** and **Open logs folder**.
- **NPU check.** When Murmur starts GenieX, GenieX's output goes to `logs\geniex.log`. After the model loads, Murmur reads its Hexagon lines and shows **Runs on: NPU (Hexagon v73)** in Settings and "(NPU)" in the tray tooltip.
- **Installer:** `tools\installer\Build-Msix.ps1` builds an ARM64 MSIX. Signing and installing it wait for your decision; see [tools/installer/README.md](../tools/installer/README.md).
- **Guides:** [setup.md](setup.md), [model-download.md](model-download.md), [troubleshooting.md](troubleshooting.md).

The code was written and unit tested in the cloud (296 tests, plus 19 installer script tests). Everything below runs on the XPS 13.

## 1. Get the code

Quit Murmur (tray icon > Quit Murmur), then in PowerShell:

```powershell
cd C:\Users\EthanA\murmur
git checkout claude/murmur-m1-9lv8il
git pull
dotnet test
Stop-Process -Name geniex -ErrorAction SilentlyContinue
dotnet run --project src\Murmur.App -c Release
```

All tests should pass. Stopping GenieX first lets Murmur start it, so Murmur can read its log.

## 2. NPU check

- [ ] Once the icon is teal, hover over it: the tooltip ends with "(NPU)".
- [ ] Settings shows "Runs on: NPU (Hexagon v73)" under the GenieX fields.

If it says "not confirmed", GenieX may print its NPU lines only at a more detailed log level. Quit Murmur and run:

```powershell
Stop-Process -Name geniex -ErrorAction SilentlyContinue
$env:MURMUR_GENIEX_LOG = "debug"
dotnet run --project src\Murmur.App -c Release
```

Then tell me what Settings shows, so I can set the right default.

## 3. Errors and recovery

- [ ] **Cancel:** hold Alt + `, say a few words, press Esc before letting go. The pill disappears and nothing is typed.
- [ ] **Silence:** hold Alt + ` for a second without speaking. The pill says "Didn't hear anything".
- [ ] **GenieX closes:** in PowerShell run `Stop-Process -Name geniex`. Within 30 seconds the tray turns grey, then teal again. The next dictation works.
- [ ] **Restart GenieX:** tray > Restart GenieX. The tray goes grey, then teal, and dictation works.
- [ ] **GenieX not running, auto-start off:** in Settings untick "Start GenieX automatically if it isn't running" and Save. Run `Stop-Process -Name geniex` and wait until the icon turns grey (up to 30 seconds). Press Alt + `: the pill says at once that GenieX isn't running and how to fix it, without recording. Tick the box again and Save: Murmur starts GenieX and the tray turns teal.
- [ ] **Microphone blocked:** turn off Settings > Privacy & security > Microphone > "Let desktop apps access your microphone", then dictate. The pill says Windows is blocking the microphone. Turn it back on.

A dictation timeout and an NPU load failure can't be caused safely on purpose, so they're covered by unit tests only. If you ever see one, the message says what to do.

## 4. Offline

- [ ] Turn on Airplane mode (or turn Wi-Fi off). Quit Murmur, run `Stop-Process -Name geniex`, start Murmur again, wait for the teal icon, and dictate a sentence in Notepad. It's typed as usual. Turn Wi-Fi back on afterwards.

## 5. Still open from M3 and M4

These were never reported line by line, and v1 is done only when they pass:

- [ ] Dictation works in Notepad, in Dia and in Windows Terminal.
- [ ] Toggle mode (Settings > "Press to start, press again to stop") works.
- [ ] Copy a word, dictate, then paste somewhere else: the word you copied comes back, not the dictation.
- [ ] "Um, so I think, uh, we should leave at five." comes out without um and uh; "Send it Tuesday, no, Wednesday." comes out as "Send it Wednesday."; with cleanup off both come through as spoken.
- [ ] "I need to buy eggs, milk and bread" comes out as a list.
- [ ] A vocabulary word (for example GenieX) and a correction rule apply with cleanup off.
- [ ] Message style drops the final full stop of a one-sentence message.

## 6. Installer

Building, signing and installing the MSIX are in [tools/installer/README.md](../tools/installer/README.md). Signing adds a certificate that Windows trusts, so that step waits for your go-ahead.

## 7. Report back

Paste what Settings shows on the "Runs on" line, which boxes didn't pass, and the last 60 lines of the log:

```powershell
Get-Content "$env:LOCALAPPDATA\Murmur\logs\murmur.log" -Tail 60
```
