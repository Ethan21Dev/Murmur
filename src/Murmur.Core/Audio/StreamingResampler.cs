using NAudio.Dsp;

namespace Murmur.Core.Audio;

/// <summary>
/// Turns microphone audio into 16 kHz mono while the take is still being recorded, so that work
/// is already done when the hotkey comes up. Uses the same resampler and settings as
/// <see cref="AudioConverter.Resample"/>. Not thread safe: the caller feeds it from one place.
/// </summary>
public sealed class StreamingResampler
{
    private readonly WdlResampler? _resampler;
    private readonly int _fromRate;
    private readonly int _toRate;
    private readonly List<float> _output = [];
    private float[] _scratch = [];

    public StreamingResampler(int fromRate, int toRate = AudioConverter.TargetRate)
    {
        if (fromRate <= 0 || toRate <= 0) throw new ArgumentOutOfRangeException(nameof(fromRate));
        _fromRate = fromRate;
        _toRate = toRate;
        if (fromRate == toRate) return;
        _resampler = new WdlResampler();
        _resampler.SetMode(true, 2, false);
        _resampler.SetFilterParms();
        _resampler.SetFeedMode(true); // input driven: we hand it what the microphone gave
        _resampler.SetRates(fromRate, toRate);
    }

    /// <summary>Samples made so far.</summary>
    public int Count => _output.Count;

    /// <summary>Adds mono samples at the microphone's rate.</summary>
    public void Add(ReadOnlySpan<float> mono)
    {
        if (mono.IsEmpty) return;
        if (_resampler is null) { _output.AddRange(mono); return; }
        int needed = _resampler.ResamplePrepare(mono.Length, 1, out Span<float> input);
        mono[..Math.Min(needed, mono.Length)].CopyTo(input);
        int room = (int)((long)mono.Length * _toRate / _fromRate) + 64;
        if (_scratch.Length < room) _scratch = new float[room];
        int made = _resampler.ResampleOut(_scratch, Math.Min(needed, mono.Length), room, 1);
        _output.AddRange(_scratch.AsSpan(0, made));
    }

    /// <summary>The take so far as 16 kHz mono.</summary>
    public float[] ToArray() => [.. _output];
}
