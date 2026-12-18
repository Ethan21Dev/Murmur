Push-to-talk dictation for Windows on Snapdragon. Hold **Alt + `**, speak, let go, and your words are typed where your cursor is. Speech recognition runs on the laptop's NPU, works offline, and nothing you say leaves your computer.

> [!IMPORTANT]
> **Only for Snapdragon X laptops.** Murmur needs a Windows 11 laptop with a Snapdragon X Elite or X Plus chip (Windows on ARM, Hexagon NPU). It won't run on Intel or AMD PCs, Macs or other Arm chips. Tested on a Dell XPS 13 9345 (Snapdragon X Elite, 32 GB).

## Install

1. **Install GenieX**, Qualcomm's free NPU runtime: [GenieX CLI install guide](https://geniex.aihub.qualcomm.com/en/run/cli/install).
2. **Download and run** `Murmur-Setup-{{VERSION}}-arm64.exe` below. It installs for your account only, with no administrator rights. It isn't code-signed yet, so if Windows SmartScreen appears, choose **More info**, then **Run anyway**.
3. **Download the speech model** when Setup offers it on its last page.

> [!NOTE]
> **The model download takes a while.** Google's [Gemma 4 E2B](https://huggingface.co/google/gemma-4-E2B-it-qat-q4_0-gguf) is about 4 GB: expect 10 to 30 minutes on a typical home connection, longer on a slow one. You only download it once; after that, Murmur works offline.

See the [README](https://github.com/Ethan21Dev/Murmur#readme) for how to use it, and [Troubleshooting](https://github.com/Ethan21Dev/Murmur/blob/main/docs/troubleshooting.md) if something goes wrong.

**SHA-256** of the installer is in `Murmur-Setup-{{VERSION}}-arm64.exe.sha256`. To check it in PowerShell: `Get-FileHash .\Murmur-Setup-{{VERSION}}-arm64.exe`
