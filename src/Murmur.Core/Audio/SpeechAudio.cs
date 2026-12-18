namespace Murmur.Core.Audio;

/// <summary>Loudness and splitting helpers for 16 kHz mono takes.</summary>
public static class SpeechAudio
{
    /// <summary>Shortest take worth sending, in seconds.</summary>
    public const double MinSeconds = 0.25;

    /// <summary>
    /// Window RMS that counts as someone speaking (about -48 dBFS). Room noise
    /// is usually well below it and normal speech well above. ASSUMED; tune on
    /// the laptop if quiet speech is dropped.
    /// </summary>
    public const float SpeechRms = 0.004f;

    /// <summary>
    /// Longest audio sent in one request. Gemma's audio input is documented
    /// for clips of about 30 seconds, so longer takes are split. ASSUMED for
    /// GenieX; not measured yet.
    /// </summary>
    public const double MaxChunkSeconds = 28;

    /// <summary>Root mean square of a block of samples.</summary>
    public static float Rms(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty) return 0;
        double sum = 0;
        foreach (var s in samples) sum += s * s;
        return (float)Math.Sqrt(sum / samples.Length);
    }

    /// <summary>
    /// Maps a block's loudness to the overlay's 0..1 level bars on a
    /// -60..0 dBFS scale, so quiet speech still moves them.
    /// </summary>
    public static double Level(ReadOnlySpan<float> samples)
    {
        var rms = Rms(samples);
        if (rms <= 0) return 0;
        var db = 20 * Math.Log10(rms);
        return Math.Clamp((db + 60) / 60, 0, 1);
    }

    /// <summary>True when the take is long enough and has at least one loud 30 ms window.</summary>
    public static bool HasSpeech(ReadOnlySpan<float> mono, int sampleRate = AudioConverter.TargetRate)
    {
        if (mono.Length < sampleRate * MinSeconds) return false;
        int window = sampleRate * 30 / 1000;
        for (int at = 0; at + window <= mono.Length; at += window / 2)
            if (Rms(mono.Slice(at, window)) >= SpeechRms) return true;
        return false;
    }

    /// <summary>Quiet kept before the first word, so a soft start ("f", "s", "h") isn't cut.</summary>
    public const double LeadPadSeconds = 0.3;

    /// <summary>Quiet kept after the last word, so a soft ending isn't cut.</summary>
    public const double TailPadSeconds = 0.4;

    /// <summary>Pauses inside a take longer than this are shortened to it. The model still hears a pause.</summary>
    public const double MaxPauseSeconds = 0.8;

    /// <summary>
    /// Cuts the quiet before the first word and after the last, and shortens long pauses in
    /// between, because the model spends time on every second of audio it gets (about 40 ms
    /// per second on the laptop). Uses the same loudness test as <see cref="HasSpeech"/>.
    /// Returns the take unchanged when no window is loud.
    /// </summary>
    public static float[] TrimSilence(float[] mono, int sampleRate = AudioConverter.TargetRate)
    {
        ArgumentNullException.ThrowIfNull(mono);
        int window = sampleRate * 30 / 1000;
        int step = window / 2;
        if (mono.Length < window) return mono;

        // Loud stretches, as [start, end) sample ranges, merged when they touch.
        var loud = new List<(int Start, int End)>();
        for (int at = 0; at + window <= mono.Length; at += step)
        {
            if (Rms(mono.AsSpan(at, window)) < SpeechRms) continue;
            if (loud.Count > 0 && at <= loud[^1].End) loud[^1] = (loud[^1].Start, at + window);
            else loud.Add((at, at + window));
        }
        if (loud.Count == 0) return mono;

        int lead = (int)(sampleRate * LeadPadSeconds), tail = (int)(sampleRate * TailPadSeconds);
        int maxPause = (int)(sampleRate * MaxPauseSeconds);
        var output = new List<float>(mono.Length);
        int from = Math.Max(0, loud[0].Start - lead);
        for (int i = 0; i < loud.Count; i++)
        {
            int end = loud[i].End;
            if (i + 1 < loud.Count && loud[i + 1].Start - end > maxPause)
            {
                // Keep half the allowed pause after this stretch and half before the next.
                output.AddRange(mono.AsSpan(from, end + maxPause / 2 - from).ToArray());
                from = loud[i + 1].Start - maxPause / 2;
            }
        }
        int last = Math.Min(mono.Length, loud[^1].End + tail);
        output.AddRange(mono.AsSpan(from, last - from).ToArray());
        return output.Count == mono.Length ? mono : [.. output];
    }

    /// <summary>
    /// Splits a take into pieces of at most <paramref name="maxSeconds"/>.
    /// Each cut is placed at the quietest 100 ms in the last 4 seconds before
    /// the limit, so it usually falls between words.
    /// </summary>
    public static List<float[]> Split(float[] mono, int sampleRate = AudioConverter.TargetRate, double maxSeconds = MaxChunkSeconds)
    {
        ArgumentNullException.ThrowIfNull(mono);
        int max = (int)(sampleRate * maxSeconds);
        var chunks = new List<float[]>();
        int start = 0;
        while (mono.Length - start > max)
        {
            int cut = QuietestPoint(mono, start, max, sampleRate);
            chunks.Add(mono[start..cut]);
            start = cut;
        }
        if (start < mono.Length || chunks.Count == 0) chunks.Add(mono[start..]);
        return chunks;
    }

    private static int QuietestPoint(float[] mono, int start, int max, int sampleRate)
    {
        int window = sampleRate / 10;
        int searchFrom = start + Math.Max(window, max - 4 * sampleRate);
        int searchTo = start + max - window;
        int best = start + max;
        float bestRms = float.MaxValue;
        for (int at = searchFrom; at <= searchTo; at += window / 2)
        {
            var rms = Rms(mono.AsSpan(at, window));
            if (rms < bestRms) { bestRms = rms; best = at + window / 2; }
        }
        return best;
    }
}
