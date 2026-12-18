# Troubleshooting Murmur

Murmur says what's wrong in the pill at the bottom of the screen, in the tray icon's tooltip and menu, and in Settings. Most problems are fixed by the step in the message. The logs say more: right-click the tray icon > **Open logs folder**.

- `murmur.log`: what Murmur did, with timings. Never what you said.
- `geniex.log`: GenieX's own output, when Murmur started GenieX. `geniex.old.log` is the run before.

## Messages and what to do

| Message | What it means | What to do |
| --- | --- | --- |
| GenieX isn't running. Start it, or turn on "Start GenieX automatically" in Settings. | Nothing answers at 127.0.0.1:18181 and Murmur may not start GenieX. | Tick **Start GenieX automatically** in Settings, or start `geniex serve` yourself. Murmur checks again every 30 seconds and when you press the hotkey. |
| Murmur couldn't find geniex.exe. Install GenieX, or set where it is in Settings. | `geniex.exe` isn't on PATH or in the usual folders. | Set the **geniex.exe** path in Settings, for example `C:\Users\EthanA\AppData\Local\GenieX CLI\geniex.exe`. |
| GenieX didn't start within 120 seconds. | GenieX started but never answered. | Tray > **Restart GenieX**. If it happens again, look at the end of `geniex.log`. |
| The speech model didn't load within 180 seconds. | GenieX is up but loading the model took too long. | Tray > **Restart GenieX**. The first load after a reboot takes about 10 to 15 seconds, so three minutes means something is stuck. |
| GenieX doesn't have the speech model yet. | GenieX said it doesn't know the model. | Run `geniex pull google/gemma-4-E2B-it-qat-q4_0-gguf` (see [model-download.md](model-download.md)), then **Restart GenieX**. |
| GenieX couldn't load the model on the NPU. | GenieX's log shows an NPU error while loading. | Tray > **Restart GenieX**. If that doesn't help, restart the laptop; the NPU driver sometimes needs it. |
| Ready, but GenieX is using the CPU, not the NPU. | Dictation works but is slow, because GenieX's log shows a CPU fallback. | Same as above: **Restart GenieX**, then restart the laptop if needed. |
| Dictation is off and the NPU is free. | You turned dictation off in the tray menu. | Tick **Dictation on** in the tray menu. |
| Dictation is off, but GenieX was started outside Murmur, so it's still running and holding the model. | Murmur stops only a GenieX it started. | Close that GenieX (`Stop-Process -Name geniex`), or let Murmur start GenieX next time. |
| GenieX stopped. Murmur is starting it again. | The GenieX that Murmur started has closed. | Nothing; Murmur starts it again within 30 seconds. |
| GenieX didn't answer within 20 seconds. Try again; if it keeps happening, choose Restart GenieX in the tray menu | One dictation took too long. Murmur checks the model again in the background. | Try again. If it keeps happening, **Restart GenieX**. |
| GenieX had a problem, so Murmur is restarting it. Try again in a moment | A dictation failed with a server error, so Murmur restarted GenieX the older way (with GGML_HEXAGON_HOSTBUF=0). | Wait a few seconds and try again. The log line "Restarting it with GGML_HEXAGON_HOSTBUF=0" says why. |
| Windows is blocking the microphone. | Microphone access is off. | Settings > Privacy & security > Microphone: turn on Murmur, or **Let desktop apps access your microphone**. |
| No microphone found. | No recording device. | Plug one in, or pick one in Murmur's Settings. |
| Didn't hear anything | The take was silent or under a quarter second. | Check the level bar in the pill moves when you speak, and the right microphone is picked in Settings. |
| Copied. Press Ctrl+V to paste | A key was still held, so pasting wasn't safe. | Press Ctrl+V. |
| Couldn't use the clipboard; another app is holding it | Another app had the clipboard open. | Try again. |

## Is GenieX on the NPU?

Settings shows **Runs on:** once the model is loaded:

- **NPU (Hexagon v73)**: GenieX's log shows the Hexagon NPU in use.
- **CPU, not the NPU**: GenieX's log shows an NPU error or a CPU fallback. See the table above.
- **not confirmed**: Murmur didn't find NPU lines in the log. Usually GenieX was started outside Murmur, so Murmur can't see its log. Stop it and let Murmur start it: `Stop-Process -Name geniex`, then tray > **Restart GenieX**.

Murmur starts GenieX with its log at debug level, because GenieX prints the Hexagon lines only at that level (at info there were none). On the XPS 13 the debug log was about 54 KB after a start and a few dictations, and Murmur replaces it every time it starts GenieX. If `murmur.log` ever says "GenieX's log is 20 MB", GenieX is logging more than expected; you can start Murmur with a quieter GenieX log for that session:

```powershell
$env:MURMUR_GENIEX_LOG = "info"
dotnet run --project src\Murmur.App -c Release
```

The NPU check then shows "not confirmed", because the Hexagon lines aren't printed.

## Slow dictation

- The first dictation after starting the laptop loads the model, about 10 to 15 seconds. Starting Murmur at sign-in does this before you need it.
- Murmur keeps the model loaded for 24 hours idle. A GenieX that you started yourself keeps its own setting (GenieX's default unloads after 5 minutes). Stop it and let Murmur start it: `Stop-Process -Name geniex`, then **Restart GenieX**.
- `murmur.log` has a line per take: "stop", "model", "rules", "paste" and "release to text" times. "model" is GenieX's time.

## Hotkey does nothing

- Check the tray icon isn't paused.
- Windows keeps normal apps from seeing keys pressed in, or pasting into, apps running as administrator, so Murmur doesn't work in those windows.
- Another app may use Alt + `. Change Murmur's hotkey in Settings.

## Starting at sign-in

- From source, Murmur uses the per-user Run entry in the registry.
- Installed from the MSIX, it's the startup task "Murmur" in Task Manager > Startup apps. If you turned it off there, Windows doesn't let Murmur turn it back on; turn it on in Task Manager.

## Before you share a log

`murmur.log` never holds what you said unless you started Murmur with `MURMUR_LOG_TEXT=1`. `geniex.log` is written by GenieX, not Murmur, so read it before you send it to anyone.
