<p align="center">
  <img src="docs/assets/banner.svg" alt="Murmur: hold a key, speak, let go. Runs on the Snapdragon X NPU." width="100%">
</p>

# Murmur

Murmur is push-to-talk dictation for Windows on Snapdragon. Hold **Alt + `**, speak, and let go: your words are typed wherever your cursor is, in any app. Speech recognition runs on your laptop's NPU, so it's fast, works offline, and nothing you say leaves your computer.

> [!IMPORTANT]
> **Murmur only works on one kind of computer:** a Windows 11 laptop with a **Snapdragon X Elite or X Plus** chip (Windows on ARM, Hexagon NPU). It won't run on Intel or AMD PCs, on Macs, or on other Arm chips. It was built and tested on a Dell XPS 13 9345 (Snapdragon X Elite, 32 GB of memory).

## What it does

- **Push to talk, anywhere.** Hold the hotkey in Notepad, a browser, a chat app or a terminal, and the text lands at the cursor. Your clipboard is put back afterwards.
- **On the NPU.** Google's Gemma 4 E2B speech model runs on the Hexagon NPU through Qualcomm's GenieX. A short sentence shows up in about half a second to a second after you let go.
- **Cleans up as you speak.** Murmur drops "um" and "uh", and when you correct yourself ("send it Tuesday, no, Wednesday") it keeps what you meant. Spoken lists become numbered or bulleted lists.
- **Your words, your way.** Add names and terms to its vocabulary, and set rules that swap one word for another.
- **Private.** Audio stays in memory for one dictation and is never saved. Murmur talks only to GenieX on your own laptop and sends no telemetry.
- **Off when you need the NPU.** Untick **Dictation on** in the tray menu and Murmur unloads the model, so the NPU and memory are free for other AI work.

## Install

Three steps. The first two take a few minutes. The model download in step 3 takes longer.

**1. Install GenieX.** GenieX is Qualcomm's free runtime that runs AI models on the Snapdragon NPU. Follow Qualcomm's [GenieX CLI install guide](https://geniex.aihub.qualcomm.com/en/run/cli/install) for Windows on ARM, including its step to update the Hexagon NPU driver.

**2. Run the Murmur installer.** Download `Murmur-Setup-<version>-arm64.exe` from the [Releases page](https://github.com/Ethan21Dev/Murmur/releases) and open it.

- It installs for your user account only, so you don't need to be an administrator.
- The installer isn't code-signed yet, so Windows SmartScreen may say it "protected your PC". Choose **More info**, then **Run anyway**. GenieX's own installer shows the same warning.
- Setup checks for GenieX and for a Snapdragon processor, and tells you if something is missing.

**3. Download the speech model.** On the last page, leave **Download the speech model now** ticked. GenieX downloads the model, about 4 GB, in its own window, and shows its progress.

> [!NOTE]
> **The model download takes a while.** It's about 4 GB, so on a typical home connection expect 10 to 30 minutes, and longer on a slow one. You only download it once; after that, Murmur works with Wi-Fi off.

If you skipped it, you can download the model later in PowerShell:

```powershell
geniex pull google/gemma-4-E2B-it-qat-q4_0-gguf
```

When Murmur starts, it asks whether to start with Windows. Saying yes keeps the model ready, so your first dictation is fast.

## Using Murmur

| Do this | To |
| --- | --- |
| Hold **Alt + `**, speak, let go | Dictate at the cursor |
| Press **Esc** while speaking | Cancel the dictation |
| Left-click the tray icon | Open Settings: hotkey, microphone, cleanup, lists, vocabulary, rules |
| Right-click the tray icon > **Dictation on** | Turn Murmur off to free the NPU, or back on |
| Right-click the tray icon > **Pause dictation** | Stop the hotkey for a while (the model stays loaded) |
| Right-click the tray icon > **Restart GenieX** | Fix a stuck or slow GenieX |

The tray icon is teal when Murmur is ready and grey when it's paused, off or busy. Settings shows **Runs on: NPU (Hexagon v73)** once GenieX has confirmed the model is on the NPU.

## Help

- [Setup guide](docs/setup.md): GenieX, the model, first dictation, where files are kept.
- [Downloading the model](docs/model-download.md).
- [Troubleshooting](docs/troubleshooting.md): every message Murmur can show, and what to do about it.

## Uninstall

Settings > Apps > Installed apps > Murmur > Uninstall. Your settings and logs stay in `%AppData%\Murmur` and `%LocalAppData%\Murmur`; delete those folders to remove them too. GenieX and the model are separate; remove them with GenieX's own tools.

## Build from source

Needs the .NET 10 SDK on Windows 11 on ARM.

```powershell
git clone https://github.com/Ethan21Dev/Murmur.git
cd Murmur
dotnet test
dotnet run --project src\Murmur.App -c Release
```

To build the installer, run `installer\Build-Installer.ps1` (needs Inno Setup 6.3 or later), or run the **Installer** workflow on GitHub Actions, which builds `Murmur-Setup-<version>-arm64.exe` without installing anything on your computer. An ARM64 MSIX package can also be built with `tools\installer\Build-Msix.ps1`.

### Project layout

- `src/Murmur.Core`: settings, hotkey engine, audio conversion, the GenieX client and prompt, text cleanup and rules, and the dictation flow. No Windows dependencies, so it's unit tested anywhere.
- `src/Murmur.App`: the WPF app (tray, keyboard hook, overlay, settings window, microphone, paste), built for win-arm64.
- `tests/Murmur.Core.Tests`: xUnit tests for the core library.
- `installer`: the Setup.exe installer (Inno Setup).
- `tools/npu-gate`, `tools/speed-test`, `tools/installer`: the NPU check, GenieX speed test and MSIX build used during development.
- `PLAN.md` and `docs/M*-test.md`: the development plan and the test steps for each milestone.

## License

Murmur is released under the [MIT License](LICENSE).

## Acknowledgements

Murmur is an independent project. It isn't affiliated with or endorsed by Qualcomm, Google, Dell or Microsoft. Snapdragon and Hexagon are trademarks of Qualcomm Incorporated, and Gemma is a trademark of Google LLC. Murmur doesn't include GenieX or the Gemma model; you get them from their official pages: [GenieX](https://geniex.aihub.qualcomm.com/en/run/cli/install) from Qualcomm, and [Gemma 4 E2B](https://huggingface.co/google/gemma-4-E2B-it-qat-q4_0-gguf) from Google (Apache 2.0). Bundled components and their licenses are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
