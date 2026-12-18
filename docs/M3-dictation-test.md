# Milestone 3: dictation test on the laptop

Milestone 3 makes Murmur dictate for real: hold the hotkey, speak, let go, and the text is pasted at the cursor. The microphone is recorded in memory, sent to GenieX on this laptop, and your clipboard is put back afterwards. Vocabulary, correction rules, cleanup and styles come in milestone 4, so for now Murmur types what the model hears.

The code was written and unit tested in the cloud (126 tests). The microphone, GenieX and pasting can only be checked on the laptop.

## 1. Get the code

Quit the Murmur that's running now (tray icon > Quit Murmur), then in PowerShell:

```powershell
cd <your murmur folder>
git checkout claude/murmur-m1-9lv8il
git pull
dotnet test
dotnet run --project src\Murmur.App
```

All tests should pass.

## 2. What to expect at start

- The tray icon is gray while Murmur gets GenieX ready. Hover it to see the step: "Checking GenieX", "Starting GenieX" (only if it wasn't running) and "Loading the speech model".
- Within about 15 seconds (up to a minute if GenieX had to start), the icon turns teal and says "hold Alt + ` to dictate".
- If a notice says "Murmur can't dictate yet", it says why. The usual fix is in Settings: put the full path to geniex.exe in the geniex.exe box, or tick "Start GenieX automatically".

## 3. Checklist

Tick each line, and note anything that looks wrong.

Dictation
- [ ] In Notepad, hold Alt + `, say "What is the weather today", and let go. The pill shows "Listening" with bars that move with your voice, then dots, then "Inserted", and the sentence appears at the cursor.
- [ ] Same in Dia (for example the address bar or a text box) and in Windows Terminal at a PowerShell prompt (don't press Enter afterwards).
- [ ] The text is what you said, not an answer to it.
- [ ] Toggle mode (Settings > "Press to start, press again to stop") works too.
- [ ] Esc while "Listening" cancels, and nothing is typed.
- [ ] Holding the hotkey without speaking shows "Didn't hear anything", and nothing is typed.
- [ ] A longer take of about 40 seconds comes through complete. Murmur sends it in two parts.

Clipboard
- [ ] Copy a word, dictate a sentence, then press Ctrl+V somewhere else: the word you copied is pasted, not the dictation.
- [ ] Press Win + V: the dictated text isn't in clipboard history.

Speed
- [ ] Dictate a short sentence (about five words) a few times after the first one. Then run the log command in section 5 and note the "release to text" times. The target is under 1000 ms.

Microphone and GenieX
- [ ] Settings shows your microphones. Pick one, save, dictate: it still works.
- [ ] End GenieX (Task Manager > geniex.exe > End task), then dictate: the pill says GenieX isn't running and Murmur is starting it. The tray turns gray, then teal again, and the next dictation works.
- [ ] Turn off Settings > Privacy & security > Microphone > "Let desktop apps access your microphone", then dictate: the pill says Windows is blocking the microphone. Turn it back on afterwards.

## 4. Known limits

- The hotkey and pasting don't work over windows running as administrator, because Windows blocks them.
- If you keep Alt held for more than 1.5 seconds after letting go of `, Murmur doesn't paste. It leaves the text on the clipboard and the pill says to press Ctrl+V.
- Since 0.4.4 Murmur starts GenieX without GGML_HEXAGON_HOSTBUF, and restarts it with GGML_HEXAGON_HOSTBUF=0 only if that server fails (the log says why). A GenieX that was already running is used as it is.
- GenieX keeps running after you quit Murmur, so the model stays loaded. (Changed in 0.6.0: quitting Murmur now stops the GenieX it started, to free the NPU.)

## 5. Report back

Paste which lines failed, if any, and the end of the log. The log has timings and errors, never what you said:

```powershell
Get-Content "$env:LOCALAPPDATA\Murmur\logs\murmur.log" -Tail 40
```
