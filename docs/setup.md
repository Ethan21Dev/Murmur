# Setting up Murmur

Murmur is push-to-talk dictation for Windows on Snapdragon. Hold **Alt + `**, speak, let go, and the text is typed where your cursor is. The speech model runs on the laptop's NPU through GenieX, and nothing you say leaves the laptop.

Setup takes three parts, in this order. Only the model download needs the internet.

1. GenieX, Qualcomm's local AI runtime.
2. The speech model, Gemma 4 E2B. See [model-download.md](model-download.md).
3. Murmur itself.

## 1. GenieX

Murmur is built and tested with GenieX v0.13.0 on a Dell XPS 13 9345 (Snapdragon X Elite, Windows 11 on ARM). Install GenieX from Qualcomm (CLI reference: https://geniex.aihub.qualcomm.com/en/run/cli/reference), then check that it runs, in PowerShell:

```powershell
& "$env:LOCALAPPDATA\GenieX CLI\geniex.exe" list
```

The installer doesn't add GenieX to PATH. Murmur looks for `geniex.exe` on PATH and in the usual install folders, including `%LocalAppData%\GenieX CLI`. If it's somewhere else, set its location in Murmur's Settings under **Startup and GenieX**.

You don't need to start GenieX yourself. With **Start GenieX automatically** ticked (the default), Murmur starts `geniex serve` in the background, loads the model and keeps it loaded for 24 hours after the last dictation. When you quit Murmur, or turn dictation off, Murmur stops that GenieX, so the NPU and memory are free for other models. A GenieX you started yourself is never stopped by Murmur.

## 2. The speech model

Download it once with `geniex pull`. The steps are in [model-download.md](model-download.md).

## 3. Murmur

Pick one:

- **Installer (MSIX).** Build it with `tools\installer\Build-Msix.ps1`, then sign and install it as [tools/installer/README.md](../tools/installer/README.md) explains. Murmur then shows in the Start menu and in Settings > Apps.
- **From source.** Needs the .NET 10 SDK.

  ```powershell
  cd C:\Users\EthanA\murmur
  dotnet run --project src\Murmur.App -c Release
  ```

On first start Murmur asks whether to start when you sign in to Windows. Yes is the default, because it keeps the model warm for your first dictation. You can change it later in Settings.

## First dictation

1. Look for Murmur's icon in the notification area (it may be under the ^ arrow). Teal means ready. Grey means paused or not ready; hover over it to see why.
2. Open Notepad, hold **Alt + `**, say "Testing one two three", and let go.
3. The text appears in about a second. The pill at the bottom of the screen shows "Listening" while you speak, dots while it works, then "Inserted".

Right-click the icon for **Dictation on**, **Pause dictation**, **Settings**, **Restart GenieX**, **Open logs folder** and **Quit**. Left-click opens Settings.

## Turning dictation off to free the NPU

Untick **Dictation on** in the tray menu when you want the NPU and memory for other models. Murmur stops the GenieX it started, which unloads the speech model, and keeps running in the tray. Pressing the hotkey then says dictation is off. Tick **Dictation on** again and Murmur starts GenieX and loads the model, about 10 seconds. Murmur remembers the switch, so if you start Murmur while it's off, it stays off.

**Pause dictation** is different: it only stops the hotkey, and the model stays loaded so dictation is instant when you resume.

## Is it on the NPU?

When Murmur starts GenieX itself, it keeps GenieX's log at debug level (the level that shows the NPU lines) and reads it after the model loads. The tray tooltip then says "(NPU)", and Settings shows **Runs on: NPU (Hexagon v73)**. If GenieX fell back to the CPU, the tray says so and dictation is slow; see [troubleshooting.md](troubleshooting.md). If GenieX was already running when Murmur started, Murmur can't see its log and shows "not confirmed".

## Offline

After the model download, Murmur and GenieX need no internet. Murmur only talks to GenieX at `http://127.0.0.1:18181` on the laptop itself, and refuses any address that isn't on this computer. It sends no telemetry.

## What's kept on the laptop

- Settings: `%AppData%\Murmur\settings.json`.
- Murmur's log: `%LocalAppData%\Murmur\logs\murmur.log`. It holds timings and errors, never what you said, unless you start Murmur with `MURMUR_LOG_TEXT=1` for one run.
- GenieX's own output: `%LocalAppData%\Murmur\logs\geniex.log`, when Murmur started GenieX. Murmur reads only its NPU lines.
- Audio is kept in memory for one dictation and never written to disk.
