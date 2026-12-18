using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Murmur.Core.Audio;
using Murmur.Core.Transcription;

namespace Murmur.Core.Tests;

/// <summary>Answers HTTP requests from a function, and remembers what it was sent.</summary>
internal sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    public List<(HttpRequestMessage Request, string? Body)> Seen { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Seen.Add((request, request.Content is null ? null : await request.Content.ReadAsStringAsync(ct)));
        return await respond(request, ct);
    }

    public static FakeHandler Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(json) }));

    public static string Reply(string text) =>
        JsonSerializer.Serialize(new { choices = new[] { new { message = new { role = "assistant", content = text } } } });
}

public sealed class TranscriptionTests
{
    private static readonly byte[] Wav = AudioConverter.ToWav(new float[1600]);
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(10);

    [Fact]
    public void Request_matches_the_gate_shape()
    {
        using var doc = JsonDocument.Parse(TranscriptRequest.BuildJson("m", Wav, 2));
        var root = doc.RootElement;
        Assert.Equal("m", root.GetProperty("model").GetString());
        Assert.Equal(0, root.GetProperty("temperature").GetInt32());
        Assert.False(root.GetProperty("stream").GetBoolean());
        Assert.Equal(80, root.GetProperty("max_tokens").GetInt32());
        var msgs = root.GetProperty("messages");
        Assert.Equal(TranscriptRequest.SystemPrompt, msgs[0].GetProperty("content").GetString());
        var audio = msgs[1].GetProperty("content")[1];
        Assert.Equal("input_audio", audio.GetProperty("type").GetString());
        var data = audio.GetProperty("input_audio").GetProperty("data").GetString()!;
        Assert.StartsWith("data:audio/wav;base64,", data);
        Assert.Equal(Wav, Convert.FromBase64String(data["data:audio/wav;base64,".Length..]));
    }

    [Fact]
    public void Max_tokens_grow_with_length_and_are_capped()
    {
        Assert.Equal(64, TranscriptRequest.MaxTokensFor(0));
        Assert.Equal(288, TranscriptRequest.MaxTokensFor(28));
        Assert.Equal(1024, TranscriptRequest.MaxTokensFor(600));
    }

    [Theory]
    [InlineData("What is the weather today?", "What is the weather today?")]
    [InlineData("<think>hmm</think>  Hello   there. ", "Hello there.")]
    [InlineData("Transcript: \"Call me later.\"", "Call me later.")]
    [InlineData("\u201CQuoted\u201D", "Quoted")]
    [InlineData("", "")]
    public void Model_output_is_cleaned(string raw, string expected) =>
        Assert.Equal(expected, TranscriptRequest.Clean(raw));

    [Fact]
    public void Reply_text_can_be_a_string_or_parts()
    {
        Assert.Equal("Hi.", TranscriptRequest.ParseReply(FakeHandler.Reply("Hi.")));
        Assert.Equal("Hello world", TranscriptRequest.ParseReply("""{"choices":[{"message":{"content":[{"type":"text","text":"Hello "},{"type":"text","text":"world"}]}}]}"""));
        Assert.Equal("", TranscriptRequest.ParseReply("""{"choices":[]}"""));
        Assert.Equal("", TranscriptRequest.ParseReply("""{"error":"x"}"""));
    }

    [Fact]
    public void Clip_transcripts_join_with_single_spaces() =>
        Assert.Equal("One. Two.", TranscriptRequest.Join([" One. ", "", "Two."]));

    [Theory]
    [InlineData("http://192.168.1.5:18181")]
    [InlineData("https://example.com")]
    public void Client_refuses_addresses_off_this_computer(string url) =>
        Assert.Throws<ArgumentException>(() => new GenieXClient(url, "m"));

    [Fact]
    public async Task Client_posts_to_chat_completions_and_returns_the_text()
    {
        var h = FakeHandler.Json(FakeHandler.Reply("Hello there."));
        using var c = new GenieXClient("http://127.0.0.1:18181/", "gemma", h);
        Assert.Equal("Hello there.", (await c.TranscribeAsync(Wav, 0.1, TranscriptPrompt.Exact, Long, default)).Text);
        var (req, body) = Assert.Single(h.Seen);
        Assert.Equal(HttpMethod.Post, req.Method);
        Assert.Equal("http://127.0.0.1:18181/v1/chat/completions", req.RequestUri!.ToString());
        Assert.Contains("\"model\":\"gemma\"", body);
    }

    [Fact]
    public async Task Error_status_is_a_server_error_with_detail_for_the_log()
    {
        using var c = new GenieXClient("http://127.0.0.1:18181", "m", FakeHandler.Json("model not loaded", HttpStatusCode.InternalServerError));
        var ex = await Assert.ThrowsAsync<GenieXException>(() => c.TranscribeAsync(Wav, 0.1, TranscriptPrompt.Exact, Long, default));
        Assert.Equal(GenieXError.ServerError, ex.Kind);
        Assert.Contains("500", ex.Message);
        Assert.Contains("model not loaded", ex.Detail);
    }

    [Fact]
    public async Task Refused_connection_means_not_running()
    {
        var h = new FakeHandler((_, _) => throw new HttpRequestException(HttpRequestError.ConnectionError, "refused", new SocketException((int)SocketError.ConnectionRefused)));
        using var c = new GenieXClient("http://localhost:18181", "m", h);
        var ex = await Assert.ThrowsAsync<GenieXException>(() => c.TranscribeAsync(Wav, 0.1, TranscriptPrompt.Exact, Long, default));
        Assert.Equal(GenieXError.NotRunning, ex.Kind);
        Assert.False(await c.IsUpAsync());
    }

    [Fact]
    public async Task Slow_server_times_out_but_user_cancel_is_a_cancel()
    {
        var h = new FakeHandler(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return new HttpResponseMessage(); });
        using var c = new GenieXClient("http://127.0.0.1:18181", "m", h);
        var ex = await Assert.ThrowsAsync<GenieXException>(() => c.TranscribeAsync(Wav, 0.1, TranscriptPrompt.Exact, TimeSpan.FromMilliseconds(50), default));
        Assert.Equal(GenieXError.Timeout, ex.Kind);

        using var cts = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => c.TranscribeAsync(Wav, 0.1, TranscriptPrompt.Exact, Long, cts.Token));
    }

    [Fact]
    public async Task Non_json_reply_is_a_bad_reply()
    {
        using var c = new GenieXClient("http://127.0.0.1:18181", "m", FakeHandler.Json("<html>"));
        var ex = await Assert.ThrowsAsync<GenieXException>(() => c.TranscribeAsync(Wav, 0.1, TranscriptPrompt.Exact, Long, default));
        Assert.Equal(GenieXError.BadReply, ex.Kind);
    }

    [Fact]
    public async Task Up_check_reads_v1_models()
    {
        var h = FakeHandler.Json("""{"data":[]}""");
        using var c = new GenieXClient("http://127.0.0.1:18181", "m", h);
        Assert.True(await c.IsUpAsync());
        Assert.Equal("http://127.0.0.1:18181/v1/models", h.Seen[0].Request.RequestUri!.ToString());
    }
}
