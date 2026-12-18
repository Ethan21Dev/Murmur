# GenieX speed test

Checks three things that decide how fast Murmur can paste:

- **Writing speed:** how many milliseconds GenieX takes for each token it writes. The first run on the test laptop (Dec 18) measured about 33 ms either way.
- **Prompt reuse:** whether GenieX skips re-reading Murmur's instructions when the next request starts the same way. First run: only partly, and only with HOSTBUF=0.
- **Audio:** how long GenieX takes to take in audio. The Windows voice says "Send the report to Sam." once (about 2 s) and four times in a row (about 8 s); each is sent asking for 1 token, so only the audio part is timed. Then the short clip is transcribed in full, to check the words still come out right without HOSTBUF.

It measures all three with GenieX started with `GGML_HEXAGON_HOSTBUF=0` (how Murmur ran it before 0.4.4), then without that setting, and then starts GenieX again the way Murmur 0.4.4 runs it (without the setting, or with it if GenieX won't start), even if a step fails. It also saves `geniex serve --help` so other server options can be checked. It only talks to GenieX on this laptop and changes no settings.

## Run it

1. Quit Murmur (tray icon > Quit Murmur). Murmur starts GenieX by itself, which would get in the way.
2. In PowerShell:

```powershell
cd $HOME\murmur
powershell -ExecutionPolicy Bypass -File .\tools\speed-test\Invoke-SpeedTest.ps1
```

It takes about three minutes, most of it loading the model three times. Paste back the lines between "PASTE FROM HERE" and "PASTE TO HERE", and the file `geniex-serve-help-....txt` it names (or its first 60 lines).

`-NoRestart` measures the running server only, without restarting it. `-WavPath <file>` uses your own 16 kHz, 16-bit mono WAV for the audio step instead of the Windows voice.
