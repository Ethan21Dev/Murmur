using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Murmur.Core.Audio;
using Murmur.Core.Dictation;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Murmur.App.Audio;

// NAudio 3 marks WasapiCapture obsolete in favour of its new recorder API.
// WasapiCapture still works and is the long-proven path, so Murmur keeps it
// for now; moving to the new API is a later clean-up.
#pragma warning disable CS0618

/// <summary>
/// Records one take from a microphone with WASAPI (NAudio's WasapiCapture). The microphone is
/// opened when the hotkey goes down and closed when it comes up, so Windows
/// only shows it in use while you dictate. Audio is kept in memory, never
/// written to disk, and converted to 16 kHz mono when the take ends.
/// </summary>
internal sealed class MicrophoneRecorder : IAudioRecorder
{
    private const int E_ACCESSDENIED = unchecked((int)0x80070005);
    private const string Blocked =
        "Windows is blocking the microphone. Turn on Settings > Privacy & security > Microphone > Let desktop apps access your microphone";

    private readonly Func<string?> _deviceId;
    private readonly object _gate = new();
    private WasapiCapture? _capture;
    private MemoryStream _buffer = new();
    private WaveFormat? _format;
    private TaskCompletionSource<Exception?>? _stopped;
    private IProgress<double>? _level;
    private long _lastLevel;

    /// <param name="deviceId">The chosen microphone's id, or null for the Windows default.</param>
    public MicrophoneRecorder(Func<string?> deviceId) => _deviceId = deviceId;

    /// <summary>The microphones Windows reports as working, for Settings.</summary>
    public static IReadOnlyList<(string Id, string Name)> ListMicrophones()
    {
        var list = new List<(string, string)>();
        try
        {
            using var e = new MMDeviceEnumerator();
            foreach (var d in e.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                using (d) list.Add((d.ID, d.FriendlyName));
            }
        }
        catch (COMException ex) { Log.Write("Listing microphones failed: " + ex.Message); }
        return list;
    }

    public Task StartAsync(IProgress<double> level, CancellationToken ct)
    {
        Reset();
        _level = level;
        var device = OpenDevice();
        WasapiCapture capture;
        try
        {
            capture = new WasapiCapture(device, true, 50);
            _format = capture.WaveFormat;
            if (!AudioConverter.IsSupported(_format))
            {
                capture.Dispose();
                throw new DictationException($"This microphone's format ({_format}) isn't supported yet");
            }
            _stopped = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
            capture.DataAvailable += OnData;
            capture.RecordingStopped += (_, e) => _stopped?.TrySetResult(e.Exception);
            capture.StartRecording();
        }
        catch (Exception ex) when (IsAccessDenied(ex))
        {
            Log.Write("Microphone access denied: " + ex.Message);
            throw new DictationException(Blocked, ex);
        }
        catch (COMException ex)
        {
            Log.Write($"Opening the microphone failed: 0x{ex.HResult:X8} {ex.Message}");
            throw new DictationException($"Couldn't open the microphone (0x{ex.HResult:X8})", ex);
        }
        _capture = capture;
        Log.Write($"Recording from {SafeName(device)} at {_format}");
        return Task.CompletedTask;
    }

    public async Task<float[]> StopAsync()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var error = await StopCaptureAsync().ConfigureAwait(false);
        long stopMs = sw.ElapsedMilliseconds;
        byte[] raw;
        lock (_gate) raw = _buffer.ToArray();
        var format = _format;
        Reset();
        if (raw.Length == 0 && error is not null)
        {
            Log.Write("Microphone stopped with an error: " + error.Message);
            throw new DictationException(IsAccessDenied(error) ? Blocked : "The microphone stopped working. Check that it's still connected", error);
        }
        if (format is null || raw.Length == 0) return [];
        var samples = await Task.Run(() => AudioConverter.ToMono16k(raw, format)).ConfigureAwait(false);
        Log.Write($"Microphone: close {stopMs} ms, convert to 16 kHz mono {sw.ElapsedMilliseconds - stopMs} ms");
        return samples;
    }

    public async Task CancelAsync()
    {
        await StopCaptureAsync().ConfigureAwait(false);
        Reset();
    }

    private MMDevice OpenDevice()
    {
        try
        {
            using var e = new MMDeviceEnumerator();
            var id = _deviceId();
            if (!string.IsNullOrEmpty(id))
            {
                try
                {
                    var chosen = e.GetDevice(id);
                    if (chosen.State == DeviceState.Active) return chosen;
                    chosen.Dispose();
                }
                catch (COMException) { }
                Log.Write("Chosen microphone is not available; using the Windows default");
            }
            if (e.TryGetDefaultAudioEndpoint(DataFlow.Capture, Role.Console, out var d)) return d;
        }
        catch (Exception ex) when (IsAccessDenied(ex)) { throw new DictationException(Blocked, ex); }
        catch (COMException ex) { Log.Write("Finding a microphone failed: " + ex.Message); }
        throw new DictationException("No microphone found. Plug one in, or pick one in Settings");
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0 || _format is null) return;
        var bytes = e.BufferSpan[..e.BytesRecorded];
        lock (_gate) _buffer.Write(bytes);

        // Update the overlay bars about 20 times a second.
        long now = Environment.TickCount64;
        if (now - _lastLevel < 50) return;
        _lastLevel = now;
        try { _level?.Report(SpeechAudio.Level(AudioConverter.ToMono(bytes, _format))); }
        catch (NotSupportedException) { }
    }

    private async Task<Exception?> StopCaptureAsync()
    {
        var capture = _capture;
        var stopped = _stopped;
        _capture = null;
        if (capture is null) return null;
        Exception? error = null;
        try
        {
            capture.StopRecording();
            if (stopped is not null)
            {
                var done = await Task.WhenAny(stopped.Task, Task.Delay(2000)).ConfigureAwait(false);
                if (done == stopped.Task) error = stopped.Task.Result;
                else Log.Write("Microphone took over 2 s to stop");
            }
        }
        catch (Exception ex) { error = ex; }
        finally
        {
            capture.DataAvailable -= OnData;
            capture.Dispose();
        }
        return error;
    }

    private void Reset()
    {
        lock (_gate)
        {
            _buffer.Dispose();
            _buffer = new MemoryStream();
        }
        _level = null;
        _stopped = null;
    }

    private static bool IsAccessDenied(Exception ex) =>
        ex is UnauthorizedAccessException || ex.HResult == E_ACCESSDENIED;

    private static string SafeName(MMDevice d)
    {
        try { return d.FriendlyName; } catch (COMException) { return "microphone"; }
    }
}
