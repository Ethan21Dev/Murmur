# Murmur

Local push-to-talk voice dictation for Windows on Snapdragon. Hold a hotkey, speak, release, and the text is typed at the cursor. Speech recognition runs on the NPU through GenieX; nothing leaves the laptop.

- Plan and progress: [PLAN.md](PLAN.md)
- Milestone 1, the NPU audio gate: [tools/npu-gate/README.md](tools/npu-gate/README.md)
- Milestone 2, shell test on the laptop: [docs/M2-shell-test.md](docs/M2-shell-test.md)
- Milestone 3, dictation test on the laptop: [docs/M3-dictation-test.md](docs/M3-dictation-test.md)
- Milestone 4, text test on the laptop: [docs/M4-text-test.md](docs/M4-text-test.md)
- Milestone 5, errors, NPU check and offline test: [docs/M5-test.md](docs/M5-test.md)
- On/off switch test: [docs/onoff-test.md](docs/onoff-test.md)
- Setup: [docs/setup.md](docs/setup.md), model download: [docs/model-download.md](docs/model-download.md), troubleshooting: [docs/troubleshooting.md](docs/troubleshooting.md)
- Installer (ARM64 MSIX): [tools/installer/README.md](tools/installer/README.md)

## Build and run

Needs the .NET 10 SDK on Windows 11 ARM64.

```powershell
dotnet test
dotnet run --project src\Murmur.App
```

## Layout

- `src/Murmur.Core`: settings, hotkey engine, overlay state, audio conversion, the GenieX client and prompt, text rules (vocabulary, corrections, style) and the dictation flow, with no Windows dependencies, so it is unit tested anywhere.
- `src/Murmur.App`: the WPF app (tray, keyboard hook, overlay, settings window, microphone capture, paste), built for win-arm64.
- `tests/Murmur.Core.Tests`: xUnit tests for the core library.
- `tools/npu-gate`: the milestone 1 NPU gate script.
- `tools/speed-test`: measures GenieX's speed with and without the HOSTBUF workaround.
- `tools/installer`: builds the ARM64 MSIX installer.
