# Downloading the speech model

Murmur uses one model, `google/gemma-4-E2B-it-qat-q4_0-gguf` (Gemma 4 E2B, 4-bit). It's the smallest audio-capable model GenieX documents, and it transcribes on the Snapdragon X Elite's NPU. The download needs the internet once; after that everything works offline.

The download is about 4 GB (GenieX's documentation gives about 4.0 GiB for the model and its audio part together), so it takes a while: on a typical home connection 10 to 30 minutes, and longer on a slow one. Murmur's installer offers to start it for you at the end of setup. The model is Google's Gemma 4 E2B, from its official page, [google/gemma-4-E2B-it-qat-q4_0-gguf](https://huggingface.co/google/gemma-4-E2B-it-qat-q4_0-gguf) on Hugging Face, released under the [Apache 2.0 license](https://ai.google.dev/gemma/docs/gemma_4_license).

## Download

In PowerShell:

```powershell
$geniex = "$env:LOCALAPPDATA\GenieX CLI\geniex.exe"   # or wherever GenieX is
& $geniex pull google/gemma-4-E2B-it-qat-q4_0-gguf
```

GenieX shows its progress while it downloads. Leave the laptop plugged in and awake until it finishes.

## Check it's there

```powershell
& $geniex list
```

The list should include `google/gemma-4-E2B-it-qat-q4_0-gguf`. If it doesn't, run the pull again.

## If Murmur says the model is missing

When GenieX answers that it doesn't have the model, Murmur shows "GenieX doesn't have the speech model yet. Download it with: geniex pull ..." in the tray and Settings. Run the pull above, then choose **Restart GenieX** from the tray menu.

## Another model

Settings has a **Model** field, but v1 is tested only with Gemma 4 E2B. Gemma 4 E4B audio on GenieX isn't confirmed, so don't switch to it expecting it to work. A different model has to accept audio input (`input_audio`) on GenieX's `/v1/chat/completions`.

## Where GenieX keeps models

GenieX manages its own model folder; Murmur never reads or moves the model files. GenieX's documentation describes where they're stored and how to remove one.
