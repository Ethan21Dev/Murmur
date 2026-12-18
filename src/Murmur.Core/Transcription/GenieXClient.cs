using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Murmur.Core.Settings;

namespace Murmur.Core.Transcription;

public enum GenieXError
{
    /// <summary>Nothing answered at the server address.</summary>
    NotRunning,
    /// <summary>The server did not answer in time.</summary>
    Timeout,
    /// <summary>The server answered with an error status.</summary>
    ServerError,
    /// <summary>The server answered with something that isn't a chat reply.</summary>
    BadReply,
}

/// <summary>A GenieX problem, with a message that can go straight on the overlay.</summary>
public sealed class GenieXException(GenieXError kind, string message, string? detail = null, Exception? inner = null)
    : Exception(message, inner)
{
    public GenieXError Kind { get; } = kind;

    /// <summary>Extra detail for the log only (status code, start of the body). Never holds audio or text.</summary>
    public string? Detail { get; } = detail;
}

public interface ITranscriber
{
    /// <summary>Transcribes one WAV clip. Throws <see cref="GenieXException"/> on a server problem.</summary>
    Task<TranscriptReply> TranscribeAsync(byte[] wav, double seconds, TranscriptPrompt prompt, TimeSpan timeout, CancellationToken ct);
}

/// <summary>
/// HTTP client for the local GenieX server. Refuses any address that is not
/// on this computer and never uses a proxy, so audio can't leave the laptop.
/// </summary>
public sealed class GenieXClient : IGenieXServer, IDisposable
{
    private readonly HttpClient _http;
    private readonly Uri _base;
    private readonly string _model;

    public GenieXClient(string serverUrl, string model, HttpMessageHandler? handler = null)
    {
        if (!SettingsStore.IsLoopbackUrl(serverUrl))
            throw new ArgumentException($"GenieX address \"{serverUrl}\" is not on this computer.", nameof(serverUrl));
        _base = new Uri(serverUrl.TrimEnd('/') + "/");
        _model = model;
        _http = new HttpClient(handler ?? new SocketsHttpHandler { UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(3) })
        {
            Timeout = Timeout.InfiniteTimeSpan, // each call sets its own
        };
    }

    public string ServerUrl => _base.ToString().TrimEnd('/');

    /// <summary>True when the server answers /v1/models.</summary>
    public async Task<bool> IsUpAsync(CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var resp = await _http.GetAsync(new Uri(_base, "v1/models"), cts.Token).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return false;
        }
    }

    public async Task<TranscriptReply> TranscribeAsync(byte[] wav, double seconds, TranscriptPrompt prompt, TimeSpan timeout, CancellationToken ct)
    {
        var json = TranscriptRequest.BuildJson(_model, wav, seconds, prompt);
        using var content = new StringContent(json, Encoding.UTF8);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        HttpResponseMessage resp;
        string body;
        try
        {
            resp = await _http.PostAsync(new Uri(_base, "v1/chat/completions"), content, cts.Token).ConfigureAwait(false);
            body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new GenieXException(GenieXError.Timeout,
                $"GenieX didn't answer within {timeout.TotalSeconds:0} seconds", $"POST timed out after {timeout}");
        }
        catch (HttpRequestException ex) when (IsNotRunning(ex))
        {
            throw new GenieXException(GenieXError.NotRunning,
                "GenieX isn't running. Start it, or let Murmur start it in Settings", ex.Message, ex);
        }
        catch (HttpRequestException ex)
        {
            throw new GenieXException(GenieXError.ServerError, "Couldn't reach GenieX; see the log", ex.Message, ex);
        }

        using (resp)
        {
            if (!resp.IsSuccessStatusCode)
            {
                var snippet = body.Length > 300 ? body[..300] : body;
                throw new GenieXException(GenieXError.ServerError,
                    $"GenieX returned an error ({(int)resp.StatusCode}); see the log",
                    $"HTTP {(int)resp.StatusCode}: {snippet}");
            }
            try
            {
                return TranscriptRequest.ParseFullReply(body);
            }
            catch (JsonException ex)
            {
                throw new GenieXException(GenieXError.BadReply, "GenieX sent a reply Murmur can't read; see the log",
                    "Reply was not JSON: " + (body.Length > 120 ? body[..120] : body), ex);
            }
        }
    }

    private static bool IsNotRunning(HttpRequestException ex) =>
        ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused or SocketError.TimedOut or SocketError.HostUnreachable }
        || ex.HttpRequestError == HttpRequestError.ConnectionError;

    public void Dispose() => _http.Dispose();
}
