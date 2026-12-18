using System.Buffers.Binary;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Murmur.Core.Audio;

/// <summary>
/// Turns what the microphone gives (any rate, any channel count, 16/24/32-bit
/// PCM or 32-bit float) into what GenieX gets: 16 kHz mono 16-bit PCM WAV.
/// </summary>
public static class AudioConverter
{
    /// <summary>Sample rate sent to the model.</summary>
    public const int TargetRate = 16000;

    private static readonly Guid PcmSubFormat = new("00000001-0000-0010-8000-00aa00389b71");
    private static readonly Guid FloatSubFormat = new("00000003-0000-0010-8000-00aa00389b71");

    /// <summary>Decodes interleaved frames and averages the channels to mono, -1..1.</summary>
    public static float[] ToMono(ReadOnlySpan<byte> raw, WaveFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);
        var (isFloat, bits) = Describe(format);
        int bytesPerSample = bits / 8;
        int channels = Math.Max(1, format.Channels);
        int frameBytes = bytesPerSample * channels;
        int frames = raw.Length / frameBytes;
        var mono = new float[frames];
        for (int f = 0; f < frames; f++)
        {
            float sum = 0;
            int at = f * frameBytes;
            for (int c = 0; c < channels; c++, at += bytesPerSample)
                sum += ReadSample(raw.Slice(at, bytesPerSample), isFloat, bits);
            mono[f] = sum / channels;
        }
        return mono;
    }

    /// <summary>True when <see cref="ToMono"/> can read this format.</summary>
    public static bool IsSupported(WaveFormat format)
    {
        try { Describe(format); return true; }
        catch (NotSupportedException) { return false; }
    }

    /// <summary>Resamples mono audio. Returns the input unchanged when the rates match.</summary>
    public static float[] Resample(float[] mono, int fromRate, int toRate = TargetRate)
    {
        ArgumentNullException.ThrowIfNull(mono);
        if (fromRate <= 0 || toRate <= 0) throw new ArgumentOutOfRangeException(nameof(fromRate));
        if (fromRate == toRate || mono.Length == 0) return mono;

        var source = new ArraySampleProvider(mono, fromRate);
        var resampler = new WdlResamplingSampleProvider(source, toRate);
        var expected = (int)((long)mono.Length * toRate / fromRate);
        var output = new List<float>(expected + 1024);
        var buffer = new float[4096];
        int read;
        while ((read = resampler.Read(buffer)) > 0)
            output.AddRange(buffer.AsSpan(0, read));
        return [.. output];
    }

    /// <summary>Microphone bytes straight to 16 kHz mono samples.</summary>
    public static float[] ToMono16k(ReadOnlySpan<byte> raw, WaveFormat format) =>
        Resample(ToMono(raw, format), format.SampleRate);

    /// <summary>Wraps 16-bit PCM samples in a RIFF/WAVE file.</summary>
    public static byte[] ToWav(ReadOnlySpan<float> mono, int sampleRate = TargetRate)
    {
        int dataBytes = mono.Length * 2;
        var wav = new byte[44 + dataBytes];
        var s = wav.AsSpan();
        "RIFF"u8.CopyTo(s);
        BinaryPrimitives.WriteInt32LittleEndian(s[4..], 36 + dataBytes);
        "WAVE"u8.CopyTo(s[8..]);
        "fmt "u8.CopyTo(s[12..]);
        BinaryPrimitives.WriteInt32LittleEndian(s[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(s[20..], 1);          // PCM
        BinaryPrimitives.WriteInt16LittleEndian(s[22..], 1);          // mono
        BinaryPrimitives.WriteInt32LittleEndian(s[24..], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(s[28..], sampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(s[32..], 2);          // block align
        BinaryPrimitives.WriteInt16LittleEndian(s[34..], 16);         // bits
        "data"u8.CopyTo(s[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(s[40..], dataBytes);
        for (int i = 0; i < mono.Length; i++)
        {
            var v = Math.Clamp(mono[i], -1f, 1f);
            BinaryPrimitives.WriteInt16LittleEndian(s[(44 + i * 2)..], (short)Math.Round(v * short.MaxValue));
        }
        return wav;
    }

    private static (bool IsFloat, int Bits) Describe(WaveFormat format)
    {
        var encoding = format.Encoding;
        int bits = format.BitsPerSample;
        bool isFloat;
        if (encoding == WaveFormatEncoding.Extensible && format is WaveFormatExtensible ext)
        {
            if (ext.SubFormat == FloatSubFormat) isFloat = true;
            else if (ext.SubFormat == PcmSubFormat) isFloat = false;
            else throw new NotSupportedException($"Microphone format {ext.SubFormat} is not supported.");
        }
        else if (encoding == WaveFormatEncoding.IeeeFloat) isFloat = true;
        else if (encoding == WaveFormatEncoding.Pcm) isFloat = false;
        else throw new NotSupportedException($"Microphone format {encoding} is not supported.");

        if (isFloat ? bits != 32 : bits is not (16 or 24 or 32))
            throw new NotSupportedException($"Microphone format {(isFloat ? "float" : "PCM")} {bits}-bit is not supported.");
        return (isFloat, bits);
    }

    private static float ReadSample(ReadOnlySpan<byte> b, bool isFloat, int bits)
    {
        if (isFloat) return BinaryPrimitives.ReadSingleLittleEndian(b);
        return bits switch
        {
            16 => BinaryPrimitives.ReadInt16LittleEndian(b) / 32768f,
            24 => ((b[0] | (b[1] << 8) | (b[2] << 16)) << 8 >> 8) / 8388608f,
            _ => BinaryPrimitives.ReadInt32LittleEndian(b) / 2147483648f,
        };
    }

    /// <summary>Feeds an in-memory buffer to NAudio's resampler.</summary>
    private sealed class ArraySampleProvider(float[] samples, int rate) : ISampleProvider
    {
        private int _pos;
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(rate, 1);

        public int Read(Span<float> buffer)
        {
            int n = Math.Min(buffer.Length, samples.Length - _pos);
            samples.AsSpan(_pos, n).CopyTo(buffer);
            _pos += n;
            return n;
        }
    }
}
