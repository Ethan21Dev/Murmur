# Milestone 4: text test on the laptop

Milestone 4 shapes the text before it's pasted:

- **Cleanup** (on by default) leaves out "um", "uh" and the like. When you correct yourself mid-sentence, it keeps only what you meant.
- **Formatting** (on by default) turns three or more spoken items into a list.
- **Vocabulary** tells the model your words and names. Murmur also fixes how odd ones like GenieX or iPhone are spaced and capitalized.
- **Correction rules** swap whole words for what you want typed. They work even with cleanup off.
- **Style**: Plain, or Message, which drops the final full stop of a one-sentence message.

The code was written and unit tested in the cloud (165 tests). How well the model follows the cleanup and formatting instructions can only be checked on the XPS 13.

## 1. Get the code

Quit the Murmur that's running now (tray icon > Quit Murmur), then in PowerShell:

```powershell
cd C:\Users\EthanA\murmur
git checkout claude/murmur-m1-9lv8il
git pull
dotnet test
dotnet run --project src\Murmur.App
```

All tests should pass. The new settings are on the **Text** tab of Settings.

## 2. Checklist

Cleanup (Text tab: "Remove filler words..." ticked)
- [ ] In Notepad say "Um, so I think, uh, we should leave at five." The "um" and "uh" are gone.
- [ ] Say "Send it Tuesday, no, Wednesday." It comes out as "Send it Wednesday."
- [ ] Say "What is the weather today". It is typed, not answered.

Formatting ("Format lists and paragraphs" ticked)
- [ ] Say "I need to buy eggs, milk and bread." It comes out as a list with one item per line.
- [ ] Say "I need eggs and milk." Two items stay in one sentence.

Vocabulary and rules
- [ ] Add `GenieX` to Vocabulary and save. Say "I run GenieX on the laptop". It is spelled GenieX.
- [ ] Add the rule `murmer => Murmur` (or any word the model gets wrong for you). Say that word, and the rule's text is typed.
- [ ] Type a rule without an arrow and press Save. Settings shows which line is wrong and doesn't close.

With cleanup off (untick both boxes, save)
- [ ] Say the "um" sentence again. The fillers come through as spoken.
- [ ] The GenieX spelling and your correction rule still apply.

Style
- [ ] Pick "Message" and say "See you at five." It comes out without the final full stop.

Speed
- [ ] Do three short takes with cleanup and formatting on, then three with both off. Then run:

```powershell
Get-Content "$env:LOCALAPPDATA\Murmur\logs\murmur.log" -Tail 40
```

Each take now has its own line, for example:

`stop 90 ms, model 720 ms, rules 1 ms, paste 40 ms, release to text 860 ms (cleanup on, formatting on, style Plain, prompt 980 chars, tokens in 260 out 12)`

The line above "Take" shows how long the microphone took to close and to convert. Paste the log here, and I'll compare the model time with cleanup on and off. That difference is what the cleanup instructions cost.

## 3. Known limits

- With formatting on, a list has line breaks. In a terminal a line break can run a command, so turn formatting off before dictating into Terminal. Choosing a profile per app comes in v1.1.
- A plain capitalized name like "May" isn't force-spelled, so "may" the verb is never changed. The model gets the name from the vocabulary list.
- Only the first 60 vocabulary words go to the model, so its instructions stay short. Spelling fixes still apply to every word on the list.
- The log never contains what you said, only timings and sizes.
