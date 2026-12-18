# Milestone 4: text test on the laptop

Milestone 4 shapes the text before it's pasted:

- **Cleanup** (on by default) leaves out "um", "uh" and the like. When you correct yourself mid-sentence, it keeps only what you meant. Murmur removes um, uh, er and hmm itself after the model, so the model's instructions stay short.
- **Formatting** (on by default) turns three or more spoken items into a list. Lists are numbered by default; the **Lists** box on the Text tab switches to bullets.
- If the model misses a self-correction or a list, Murmur fixes it after the model. It catches common correction words ("no", "I mean", "sorry", "actually", "wait", "scratch that") and lists that follow words like "need", "buy", "bring", "pack" or "are". These fixes only run when their switch is on.
- **Vocabulary** tells the model your words and names. Murmur also fixes how odd ones like GenieX or iPhone are spaced and capitalized.
- **Correction rules** swap whole words for what you want typed. They work even with cleanup off.
- **Style**: Plain, or Message, which drops the final full stop of a one-sentence message.

For speed, Murmur sends the model only the speech: the quiet before your first word and after your last is cut (0.3 s and 0.4 s are kept), and pauses longer than 0.8 s are shortened. When you let go of the keys, Murmur takes the audio at once, already converted to 16 kHz mono while you spoke, and closes the microphone in the background.

The code was written and unit tested in the cloud (258 tests). To check how fast GenieX itself writes, see `tools/speed-test/README.md`. How well the model follows the cleanup and formatting instructions can only be checked on the XPS 13.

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

To see exactly what the model wrote and what Murmur changed, start Murmur this way instead. The log then includes what you say, for that run only:

```powershell
$env:MURMUR_LOG_TEXT = "1"
dotnet run --project src\Murmur.App
```

The setting lasts until you close that PowerShell window. Without it, the log never contains your words.

### Speed retest (0.4.5)

0.4.4 starts GenieX without GGML_HEXAGON_HOSTBUF, and 0.4.5 asks it to keep the model loaded for 24 hours idle (GenieX's default is 5 minutes). A GenieX that's already running keeps the way it was started, so stop it once before starting Murmur:

```powershell
Stop-Process -Name geniex -ErrorAction SilentlyContinue
dotnet run --project src\Murmur.App
```

The log should then show "Started GenieX ... --keepalive 86400 ... without GGML_HEXAGON_HOSTBUF". If it says "Restarting it with GGML_HEXAGON_HOSTBUF=0", GenieX had a problem without the setting and Murmur went back to it; the line says why.

Say "Send the report to Sam." three times with cleanup on and three times with it off (Settings > Text), then paste the last 40 lines of the log.

## 2. Checklist

Cleanup (Text tab: "Remove filler words..." ticked)
- [ ] In Notepad say "Um, so I think, uh, we should leave at five." The "um" and "uh" are gone.
- [ ] Say "Send it Tuesday, no, Wednesday." It comes out as "Send it Wednesday."
- [ ] Say "Meet me at the cafe, I mean the library." It comes out as "Meet me at the library."
- [ ] Say "Let's meet Monday. Scratch that, let's meet Tuesday." Only the Tuesday sentence is left.
- [ ] Say "What is the weather today". It is typed, not answered.

Formatting ("Format lists and paragraphs" ticked)
- [ ] Say "I need to buy eggs, milk and bread." It comes out as a numbered list with one item per line.
- [ ] Set **Lists** to Bulleted, save, and say it again. The items start with "- ".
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

Speed (start Murmur with `$env:MURMUR_LOG_TEXT = "1"` for this part)
- [ ] With cleanup and formatting on, say a 5-word sentence, for example "Send the report to Sam." Do it three times.
- [ ] Say "I need to buy eggs, milk and bread. Then I'll head home." The list is numbered, with a blank line before and after it and none between the items. Try it in Notepad first: apps like Word, Outlook and Google Docs can add their own space after every line.
- [ ] Untick cleanup and formatting, save, and say the same 5-word sentence three times.

Then run:

```powershell
Get-Content "$env:LOCALAPPDATA\Murmur\logs\murmur.log" -Tail 60
```

Each take has its own line, for example:

`Take 4.1 s, sent 2.0 s of speech, 1 clip(s), 23 chars, Pasted: stop 15 ms, model 760 ms, rules 1 ms, paste 40 ms, release to text 860 ms (cleanup on, formatting on, style Plain, prompt 602 chars, tokens in 195 out 8; model gave 1 line(s), Murmur removed 0 filler(s), fixed 0 self-correction(s) and made 0 list(s))`

- "sent 2.0 s of speech" shows how much audio the model got after the quiet was cut.
- "release to text" is the number to watch: the goal is under 1,000 ms for a short sentence.
- The end of the line shows whether the model did the work ("model gave 4 lines" for a list) or Murmur's fix did.
- With MURMUR_LOG_TEXT on, "Model text" and "Final text" lines follow, showing what the model wrote and what was pasted.

Paste the log here, and I'll compare the model time with cleanup on and off.

## 3. Known limits

- With formatting on, a list has line breaks. In a terminal a line break can run a command, so turn formatting off before dictating into Terminal. Choosing a profile per app comes in v1.1.
- A plain capitalized name like "May" isn't force-spelled, so "may" the verb is never changed. The model gets the name from the vocabulary list.
- Only the first 60 vocabulary words go to the model, so its instructions stay short. Spelling fixes still apply to every word on the list.
- The log never contains what you said, only timings and sizes, unless you start Murmur with MURMUR_LOG_TEXT=1.
- The microphone audio is taken the moment you let go, so a word still being spoken as you release can lose its last 50 ms. Keep the keys down until you finish the word.
- Murmur's own fixes are cautious. A correction is fixed when the new words clearly replace the old ones ("Tuesday, no, Wednesday", "at the cafe, I mean the library"); a sentence like "It's, actually, pretty good" is left alone. A list needs three or more short items after words like "need", "buy" or "are", so "I went home, made dinner and slept" stays a sentence. Without commas ("eggs milk and bread"), each item must be one plain word.
