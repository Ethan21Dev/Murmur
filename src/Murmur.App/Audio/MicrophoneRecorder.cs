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
/// opened when the hotkey goes down. When it comes up, Murmur takes the audio it already has at
/// once and closes the microphone in the background, so the model doesn't wait for Windows to
/// close it, and Windows still stops showing the microphone in use right after the take.
/// Audio is kept in memory, never written to disk, and converted to 16 kHz mono when the take ends.
/// </summary>
internal sealed class MicrophoneRecorder : IAudioRecorder
{
    private const int E_ACCESSDENIED = unchecked((int)0x80070005);
    private const string Blocked =
        "Windows is blocking the microphone. Turn on Settings > Privacy & security > Microphone > Let desktop apps access your microphone";

    /// <summary>One open microphone and what it has recorded. Late audio after the take ends is dropped.</summary>
    private sealed class Take(WasapiCapture capture, WaveFormat format, IProgress<double> level)
    {
        public readonly WasapiCapture Capture = capture;
        public readonly WaveFormat Format = format;
        public readonly IProgress<double> Level = level;
        public readonly MemoryStream Buffer = new();
        public readonly TaskCompletionSource<Exception?> Stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Ended;
        public long LastLevel;
    }

    private readonly Func<string?> _deviceId;
    private Take? _take;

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
        if (Interlocked.Exchange(ref _take, null) is { } old) _ = CloseAsync(old, "previous take");
        var device = OpenDevice();
        Take take;
        try
        {
            var capture = new WasapiCapture(device, true, 50);
            var format = capture.WaveFormat;
            if (!AudioConverter.IsSupported(format))
            {
                capture.Dispose();
                throw new DictationException($"This microphone's format ({format}) isn't supported yet");
            }
            take = new Take(capture, format, level);
            capture.DataAvailable += (_, e) => OnData(take, e);
            capture.RecordingStopped += (_, e) => take.Stopped.TrySetResult(e.Exception);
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
        _take = take;
        Log.Write($"Recording from {SafeName(device)} at {take.Format}");
        return Task.CompletedTask;
    }

    public async Task<float[]> StopAsync()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var take = Interlocked.Exchange(ref _take, null);
        if (take is null) return [];
        byte[] raw;
        lock (take)
        {
            take.Ended = true;
            raw = take.Buffer.ToArray();
            take.Buffer.Dispose();
        }
        var closing = CloseAsync(take, "take");
        long snapshotMs = sw.ElapsedMilliseconds;
        if (raw.Length == 0)
        {
            // Nothing arrived: wait for the close to learn whether the microphone failed.
            var error = await closing.ConfigureAwait(false);
            if (error is not null)
            {
                Log.Write("Microphone stopped with an error: " + error.Message);
                throw new DictationException(IsAccessDenied(error) ? Blocked : "The microphone stopped working. Check that it's still connected", error);
            }
            return [];
        }
        var samples = await Task.Run(() => AudioConverter.ToMono16k(raw, take.Format)).ConfigureAwait(false);
        Log.Write($"Microphone: audio taken in {snapshotMs} ms (closing in the background), convert to 16 kHz mono {sw.ElapsedMilliseconds - snapshotMs} ms");
        return samples;
    }

    public async Task CancelAsync()
    {
        var take = Interlocked.Exchange(ref _take, null);
        if (take is null) return;
        lock (take)
        {
            take.Ended = true;
            take.Buffer.Dispose();
        }
        await CloseAsync(take, "cancelled take").ConfigureAwait(false);
    }

    /// <summary>Stops and frees the microphone off the hotkey's path. Returns the capture's error, if any.</summary>
    private static Task<Exception?> CloseAsync(Take take, string what) => Task.Run(async () =>
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Exception? error = null;
        try
        {
            take.Capture.StopRecording();
            var done = await Task.WhenAny(take.Stopped.Task, Task.Delay(2000)).ConfigureAwait(false);
            if (done == take.Stopped.Task) error = take.Stopped.Task.Result;
            else Log.Write($"Microphone took over 2 s to close after the {what}");
        }
        catch (Exception ex) { error = ex; }
        finally
        {
            try { take.Capture.Dispose(); }
            catch (Exception ex) { Log.Write("Closing the microphone failed: " + ex.Message); }
        }
        if (error is not null) Log.Write($"Microphone closed with an error after the {what}: {error.Message}");
        else if (sw.ElapsedMilliseconds > 500) Log.Write($"Microphone took {sw.ElapsedMilliseconds} ms to close after the {what}");
        return error;
    });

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

    private static void OnData(Take take, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0) return;
        var bytes = e.BufferSpan[..e.BytesRecorded];
        lock (take)
        {
            if (take.Ended) return;
            take.Buffer.Write(bytes);
        }

        // Update the overlay bars about 20 times a second.
        long now = Environment.TickCount64;
        if (now - take.LastLevel < 50) return;
        take.LastLevel = now;
        try { take.Level.Report(SpeechAudio.Level(AudioConverter.ToMono(bytes, take.Format))); }
        catch (NotSupportedException) { }
    }

    private static bool IsAccessDenied(Exception ex) =>
        ex is UnauthorizedAccessException || ex.HResult == E_ACCESSDENIED;

    private static string SafeName(MMDevice d)
    {
        try { return d.FriendlyName; } catch (COMException) { return "microphone"; }
    }
}
