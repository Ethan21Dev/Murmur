# Milestone 2: shell test on the laptop

Milestone 2 is the app's shell: tray icon, single instance, settings, the global hotkey and the overlay. There is no recording or typing yet; that is milestone 3. When the hotkey works, the overlay shows "Listening", then "Transcribing", then "Hotkey works", and nothing is typed.

The code was written and unit tested in the cloud (76 tests). Everything below needs the XPS 13, because a keyboard hook, a tray icon and an overlay can't run there.

## 1. Install the .NET 10 SDK (once)

Murmur targets .NET 10, the current long-term support release. In PowerShell:

```powershell
winget install --id Microsoft.DotNet.SDK.10 --exact
```

Open a new PowerShell window afterwards, then check it with `dotnet --version` (it should start with 10).

## 2. Get the code and run the tests

```powershell
cd <your murmur folder>
git fetch origin
git checkout claude/murmur-m1-9lv8il
git pull
dotnet test
```

All tests should pass.

## 3. Start Murmur

```powershell
dotnet run --project src\Murmur.App
```

Murmur has no main window. It lives in the notification area (click the ^ arrow by the clock if the icon is hidden).

Settings are saved to `%AppData%\Murmur\settings.json` and a log to `%LocalAppData%\Murmur\logs\murmur.log`. The log never contains dictated text. To see the first-run prompt again, quit Murmur and delete `settings.json`.

## 4. Checklist

Tick each line, and note anything that looks wrong.

First run
- [ ] A question asks whether to start Murmur when you sign in, with Yes preselected. Answer either way. (Yes points Windows at this test build; you can turn it off later in Settings.)
- [ ] A notice says Murmur is running and names the hotkey.
- [ ] The tray icon shows a small teal tile with three bars. Hovering it says Murmur.

Hotkey, hold mode (default: hold Alt + `)
- [ ] In Notepad, hold Alt + ` for a second or two: the pill at the bottom centre shows "Listening" with moving bars.
- [ ] Release: it shows dots ("Transcribing"), then a tick with "Hotkey works", then fades.
- [ ] No backtick was typed, and Notepad's menu bar did not light up when you let go of Alt.
- [ ] Same in your browser (Dia) and in Windows Terminal.
- [ ] Release Alt before ` : the take still ends normally, and no backtick is typed.
- [ ] A quick tap (under a quarter second) shows Listening briefly and then disappears with no "Hotkey works".
- [ ] Hold the hotkey and press Esc: the pill disappears, and Esc doesn't reach the app.
- [ ] Alt and ` still work normally on their own (Alt+Tab, Alt+F4, typing a backtick).

Settings and toggle mode
- [ ] Left click the tray icon, or right click and choose Settings: the settings window opens.
- [ ] Choose "Press to start, press again to stop" and Save. Press the hotkey once: Listening stays up after you let go. Press again: Transcribing, then "Hotkey works". Esc during Listening cancels.
- [ ] Click Change... and press a new combination such as Ctrl + Shift + Space. It shows the new keys; Save. The new hotkey works and the old one types normally again. While you are choosing, the old hotkey does nothing.
- [ ] In the GenieX address box, type a non-local address such as `http://192.168.1.5:18181` and Save: it refuses and says the address must be on this computer.
- [ ] Set things back the way you like them (Alt + ` and Hold to talk, unless you prefer the new ones).

Tray and single instance
- [ ] Right click the tray icon and tick "Pause dictation": the icon turns gray and the hotkey types normally. Untick it: the icon turns teal and the hotkey works again.
- [ ] While Murmur runs, start it again from a second PowerShell window with `dotnet run --project src\Murmur.App --no-build` (`--no-build` because the running copy locks its files): no second icon appears, and the settings window opens instead.
- [ ] "Quit Murmur" removes the icon and ends the app.

Start at login (only if you answered Yes)
- [ ] Sign out and back in: Murmur starts quietly, with the tray icon and no notice.
- [ ] To undo it, untick "Start Murmur when I sign in to Windows" in Settings and Save.

## 5. Known limits

- Windows doesn't let a normal app watch the keyboard while an app running as administrator is in front, so the hotkey does nothing over elevated windows (for example an admin terminal). This is expected.
- "Start GenieX automatically", style, cleanup and the model name are saved but not used yet; they come in milestones 3 and 4.
- The overlay appears on the main screen only.

## 6. Report back

Paste which lines failed, if any, and the last 30 lines of the log:

```powershell
Get-Content "$env:LOCALAPPDATA\Murmur\logs\murmur.log" -Tail 30
```
