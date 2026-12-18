using System.Buffers.Binary;
using Murmur.Core.Audio;
using NAudio.Wave;

namespace Murmur.Core.Tests;

public sealed class AudioTests
{
    internal static float[] Sine(double hz, double seconds, int rate = 16000, float amp = 0.5f) =>
        [.. Enumerable.Range(0, (int)(rate * seconds)).Select(i => amp * (float)Math.Sin(2 * Math.PI * hz * i / rate))];

    private static int ZeroCrossings(float[] s)
    {
        int n = 0;
        for (int i = 1; i < s.Length; i++) if ((s[i - 1] < 0) != (s[i] < 0)) n++;
        return n;
    }

    [Fact]
    public void Pcm16_stereo_is_averaged_to_mono()
    {
        var raw = new byte[8];
        BinaryPrimitives.WriteInt16LittleEndian(raw.AsSpan(0), 16384);   // L 0.5
        BinaryPrimitives.WriteInt16LittleEndian(raw.AsSpan(2), 0);       // R 0
        BinaryPrimitives.WriteInt16LittleEndian(raw.AsSpan(4), -32768);  // L -1
        BinaryPrimitives.WriteInt16LittleEndian(raw.AsSpan(6), -32768);  // R -1
        var mono = AudioConverter.ToMono(raw, new WaveFormat(48000, 16, 2));
        Assert.Equal([0.25f, -1f], mono);
    }

    [Fact]
    public void Float32_and_extensible_float_decode()
    {
        var raw = new byte[8];
        BinaryPrimitives.WriteSingleLittleEndian(raw.AsSpan(0), 0.75f);
        BinaryPrimitives.WriteSingleLittleEndian(raw.AsSpan(4), -0.25f);
        Assert.Equal([0.75f, -0.25f], AudioConverter.ToMono(raw, WaveFormat.CreateIeeeFloatWaveFormat(16000, 1)));
        var ext = new WaveFormatExtensible(48000, 32, 2);
        Assert.Equal(WaveFormatEncoding.Extensible, ext.Encoding);
        Assert.Equal([0.25f], AudioConverter.ToMono(raw, ext));
    }

    [Fact]
    public void Pcm24_negative_values_keep_their_sign()
    {
        byte[] raw = [0x00, 0x00, 0xC0]; // -0.5 in 24-bit
        Assert.Equal(-0.5f, Assert.Single(AudioConverter.ToMono(raw, new WaveFormat(16000, 24, 1))), 5);
    }

    [Fact]
    public void Pcm32_decodes()
    {
        var raw = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(raw, int.MinValue / 2);
        Assert.Equal(-0.5f, Assert.Single(AudioConverter.ToMono(raw, new WaveFormat(16000, 32, 1))), 5);
    }

    [Fact]
    public void Eight_bit_is_not_supported()
    {
        var f = new WaveFormat(8000, 8, 1);
        Assert.False(AudioConverter.IsSupported(f));
        Assert.Throws<NotSupportedException>(() => AudioConverter.ToMono(new byte[4], f));
    }

    [Theory]
    [InlineData(48000)]
    [InlineData(44100)]
    [InlineData(16000)]
    public void Resampling_to_16k_keeps_length_and_pitch(int from)
    {
        var tone = Sine(440, 2, from);
        var out16 = AudioConverter.Resample(tone, from);
        Assert.InRange(out16.Length, 32000 * 0.98, 32000 * 1.02);
        // 440 Hz crosses zero about 880 times a second.
        Assert.InRange(ZeroCrossings(out16), 1700, 1820);
    }

    [Fact]
    public void Wav_header_describes_16k_mono_pcm()
    {
        var wav = AudioConverter.ToWav([0f, 1f, -1f, 2f]);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal(44 + 8, wav.Length);
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(20)));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(22)));
        Assert.Equal(16000, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24)));
        Assert.Equal(16, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(34)));
        Assert.Equal(8, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(40)));
        Assert.Equal(short.MaxValue, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(46)));
        Assert.Equal(-short.MaxValue, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(48)));
        Assert.Equal(short.MaxValue, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(50))); // clamped
    }

    [Fact]
    public void Silence_and_short_takes_are_not_speech()
    {
        Assert.False(SpeechAudio.HasSpeech(new float[16000]));
        Assert.False(SpeechAudio.HasSpeech(Sine(200, 0.1)));
        Assert.False(SpeechAudio.HasSpeech(Sine(200, 1, amp: 0.002f)));
        Assert.True(SpeechAudio.HasSpeech(Sine(200, 1, amp: 0.05f)));
    }

    [Fact]
    public void Level_maps_minus_60_to_0_dB_onto_0_to_1()
    {
        Assert.Equal(0, SpeechAudio.Level(new float[100]));
        Assert.Equal(1, SpeechAudio.Level(Enumerable.Repeat(1f, 100).ToArray()), 3);
        Assert.Equal(0.5, SpeechAudio.Level(Enumerable.Repeat(0.0316228f, 100).ToArray()), 2);
    }

    [Fact]
    public void Short_takes_are_one_clip()
    {
        var take = Sine(200, 5);
        var clip = Assert.Single(SpeechAudio.Split(take));
        Assert.Equal(take.Length, clip.Length);
    }

    [Fact]
    public void Long_takes_split_at_a_pause_before_the_limit()
    {
        // 60 s of tone with a half-second pause at 26 s and at 52 s.
        var take = Sine(200, 60);
        for (int i = 26 * 16000; i < 26.5 * 16000; i++) take[i] = 0;
        for (int i = 52 * 16000; i < 52.5 * 16000; i++) take[i] = 0;
        var clips = SpeechAudio.Split(take);
        Assert.Equal(3, clips.Count);
        Assert.All(clips, c => Assert.True(c.Length <= 28 * 16000));
        Assert.Equal(take.Length, clips.Sum(c => c.Length));
        Assert.InRange(clips[0].Length / 16000.0, 26, 26.5);
    }
}
