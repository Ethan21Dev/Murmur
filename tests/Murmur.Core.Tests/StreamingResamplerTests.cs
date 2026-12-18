using Murmur.Core.Audio;
using Xunit;

namespace Murmur.Core.Tests;

public sealed class StreamingResamplerTests
{
    [Theory]
    [InlineData(48000)]
    [InlineData(44100)]
    [InlineData(16000)]
    public void Chunked_resampling_matches_the_whole_take(int rate)
    {
        var mono = AudioTests.Sine(440, 3, rate, amp: 0.3f);
        var whole = AudioConverter.Resample(mono, rate);
        var s = new StreamingResampler(rate);
        // The microphone hands over about 10 ms at a time, in uneven pieces.
        for (int at = 0, i = 0; at < mono.Length; i++)
        {
            int n = Math.Min(mono.Length - at, rate / 100 + (i % 7) * 13);
            s.Add(mono.AsSpan(at, n));
            at += n;
        }
        var streamed = s.ToArray();
        Assert.InRange(streamed.Length, whole.Length - 160, whole.Length + 160); // within 10 ms
        // Same tone, same loudness.
        Assert.InRange(SpeechAudio.Rms(streamed.AsSpan(1600, 16000)), SpeechAudio.Rms(whole.AsSpan(1600, 16000)) * 0.98f,
            SpeechAudio.Rms(whole.AsSpan(1600, 16000)) * 1.02f);
    }
}
