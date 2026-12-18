using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Murmur.Core.Transcription;

/// <summary>One clip's transcript, with the server's token counts when it sends them.</summary>
public sealed record TranscriptReply(string Text, int? PromptTokens = null, int? OutputTokens = null);

/// <summary>
/// The /v1/chat/completions request and reply for one clip. Same shape the
/// M1 gate used; the prompt comes from <see cref="TranscriptPrompt"/>.
/// </summary>
public static partial class TranscriptRequest
{
    /// <summary>The M1 gate's system prompt (cleanup and formatting off, no vocabulary).</summary>
    public static string SystemPrompt => TranscriptPrompt.Exact.System;

    public const string UserPrompt = TranscriptPrompt.UserText;

    /// <summary>Room for about four words a second of audio, plus slack.</summary>
    public static int MaxTokensFor(double seconds) => Math.Clamp(64 + (int)Math.Ceiling(seconds * 8), 64, 1024);

    public static string BuildJson(string model, byte[] wav, double seconds, TranscriptPrompt? prompt = null)
    {
        prompt ??= TranscriptPrompt.Exact;
        var body = new JsonObject
        {
            ["model"] = model,
            ["temperature"] = 0,
            ["max_tokens"] = MaxTokensFor(seconds),
            ["stream"] = false,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = prompt.System },
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonArray
                    {
                        new JsonObject { ["type"] = "text", ["text"] = prompt.User },
                        new JsonObject
                        {
                            ["type"] = "input_audio",
                            ["input_audio"] = new JsonObject { ["data"] = "data:audio/wav;base64," + Convert.ToBase64String(wav) },
                        },
                    },
                },
            },
        };
        return body.ToJsonString();
    }

    /// <summary>The assistant text from a reply, cleaned. Throws <see cref="JsonException"/> on a reply that isn't JSON.</summary>
    public static string ParseReply(string json) => ParseFullReply(json).Text;

    /// <summary>The cleaned text and the token counts the server reports, if any.</summary>
    public static TranscriptReply ParseFullReply(string json)
    {
        using var doc = JsonDocument.Parse(json);
        int? promptTokens = null, outputTokens = null;
        if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
        {
            if (usage.TryGetProperty("prompt_tokens", out var pt) && pt.TryGetInt32(out var p)) promptTokens = p;
            if (usage.TryGetProperty("completion_tokens", out var ctk) && ctk.TryGetInt32(out var c)) outputTokens = c;
        }
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty("choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
            return new("", promptTokens, outputTokens);
        if (!choices[0].TryGetProperty("message", out var msg) || !msg.TryGetProperty("content", out var content))
            return new("", promptTokens, outputTokens);
        string text = content.ValueKind switch
        {
            JsonValueKind.String => content.GetString() ?? "",
            JsonValueKind.Array => string.Concat(content.EnumerateArray()
                .Where(p => p.ValueKind == JsonValueKind.Object && p.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                .Select(p => p.GetProperty("text").GetString())),
            _ => "",
        };
        return new(Clean(text), promptTokens, outputTokens);
    }

    /// <summary>
    /// Removes what is not the transcript: thinking blocks, channel markers,
    /// a "Transcript:" label, wrapping quotes and extra whitespace. Line
    /// breaks are kept (lists and paragraphs), and "*" or "•" bullets become "- ".
    /// </summary>
    public static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var t = ThinkBlock().Replace(text, "");
        t = ChannelBlock().Replace(t, "");
        t = t.Trim();
        t = Label().Replace(t, "").Trim();
        if (t.Length >= 2 && ((t[0] == '"' && t[^1] == '"') || (t[0] == '\u201C' && t[^1] == '\u201D')))
            t = t[1..^1].Trim();
        var lines = t.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')
            .Select(l => Bullet().Replace(Spaces().Replace(l, " ").Trim(), "- "));
        return BlankLines().Replace(string.Join("\n", lines), "\n\n").Trim();
    }

    /// <summary>Joins the transcripts of a split take: a space, or a new line where one side is a list.</summary>
    public static string Join(IEnumerable<string> parts)
    {
        var sb = new System.Text.StringBuilder();
        string? prev = null;
        foreach (var raw in parts)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var p = raw.Trim();
            if (prev is not null)
                sb.Append(IsListLine(LastLine(prev)) || IsListLine(FirstLine(p)) ? "\n" : " ");
            sb.Append(p);
            prev = p;
        }
        return sb.ToString();
    }

    private static string LastLine(string s) => s[(s.LastIndexOf('\n') + 1)..];
    private static string FirstLine(string s) => s.IndexOf('\n') is var i and >= 0 ? s[..i] : s;
    private static bool IsListLine(string line) => ListLine().IsMatch(line);

    [GeneratedRegex(@"^(-|\d+[.)])\s")]
    private static partial Regex ListLine();

    [GeneratedRegex(@"^[*\u2022\u00B7]\s+")]
    private static partial Regex Bullet();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLines();

    [GeneratedRegex(@"(?s)<think>.*?</think>")]
    private static partial Regex ThinkBlock();

    [GeneratedRegex(@"(?s)<\|?channel\|?>.*?<\|?message\|?>")]
    private static partial Regex ChannelBlock();

    [GeneratedRegex(@"^(?i)(transcript(ion)?|text)\s*:\s*")]
    private static partial Regex Label();

    [GeneratedRegex(@"[ \t]+")]
    private static partial Regex Spaces();
}
