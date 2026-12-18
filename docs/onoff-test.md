# On/off switch: laptop test

Murmur 0.6.0 adds **Dictation on** to the tray menu, so you can free the NPU and memory for other models:

- **Off** stops the GenieX that Murmur started, which unloads the speech model. Murmur stays in the tray, and the hotkey says dictation is off.
- **On** starts GenieX and loads the model again, about 10 seconds.
- Murmur remembers the switch. Started while off, it stays off.
- **Quitting Murmur** now also stops the GenieX it started. Before, GenieX kept the model loaded for up to a day.
- A GenieX you started yourself is never stopped by Murmur.

## 1. Get the code

```powershell
cd C:\Users\EthanA\murmur
Stop-Process -Name Murmur, geniex -ErrorAction SilentlyContinue
git checkout claude/murmur-m1-9lv8il
git pull
dotnet test
dotnet run --project src\Murmur.App -c Release
```

## 2. Checklist

- [ ] Wait for the teal icon. Right-click it: **Dictation on** is ticked.
- [ ] Untick **Dictation on**. The icon turns grey and its tooltip says "off, the NPU is free". In PowerShell, `Get-Process geniex` finds nothing.
- [ ] Press Alt + `: the pill says dictation is off, and nothing is recorded.
- [ ] Tick **Dictation on** again. After about 10 seconds the icon is teal and a dictation works.
- [ ] Untick **Dictation on**, quit Murmur, start it again (`dotnet run ...` above). It stays off and doesn't start GenieX.
- [ ] Tick **Dictation on**, wait for teal, then tray > **Quit Murmur**. `Get-Process geniex` finds nothing.

## 3. Report back

Which boxes didn't pass, and the last 30 lines of the log:

```powershell
Get-Content "$env:LOCALAPPDATA\Murmur\logs\murmur.log" -Tail 30
```
