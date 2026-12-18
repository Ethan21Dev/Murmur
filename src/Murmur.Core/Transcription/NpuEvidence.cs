using System.Text.RegularExpressions;

namespace Murmur.Core.Transcription;

/// <summary>Where GenieX runs the model, as far as its log shows.</summary>
public enum ComputeKind
{
    /// <summary>No log to read, or the log says nothing either way.</summary>
    Unknown,
    /// <summary>The log shows the Hexagon NPU (HTP) in use and no NPU errors.</summary>
    Npu,
    /// <summary>The log shows an NPU error or a fall back to the CPU.</summary>
    Cpu,
}

/// <summary>What GenieX's log says about the NPU.</summary>
public sealed record NpuCheck(ComputeKind Kind, string? Arch, IReadOnlyList<string> Evidence, IReadOnlyList<string> Problems)
{
    public static NpuCheck None { get; } = new(ComputeKind.Unknown, null, [], []);

    /// <summary>One short line for the tray and Settings, e.g. "NPU (Hexagon v73)".</summary>
    public string Label => Kind switch
    {
        ComputeKind.Npu => Arch is null ? "NPU" : $"NPU (Hexagon {Arch})",
        ComputeKind.Cpu => "CPU, not the NPU",
        _ => "not confirmed",
    };
}

/// <summary>
/// Reads GenieX / llama.cpp log text and decides whether the model is on the
/// Hexagon NPU. Same lines as the M1 gate (tools/npu-gate/NpuGate.psm1), which
/// found "allocating new session: HTP0" and "Hexagon Arch version v73" on the
/// test laptop. Murmur only reads lines that match these patterns.
/// </summary>
public static class NpuEvidence
{
    private static readonly Regex[] Positive = Make(
        @"Hexagon Arch version\s*:?\s*v\d+",
        @"allocating new session:\s*HTP\d+(:\d+)?",
        @"HTP\d+(:\d+)?\s+(model|KV|compute)\s+buffer size",
        @"libggml-htp-v\d+",
        @"Hexagon backend.*allocating new registry");

    private static readonly Regex[] Fatal = Make(
        @"Device 'HTP\d+' not found",
        @"buffer mapping failed",
        @"Failed to create device",
        @"(fell|falling|fall) back to CPU",
        @"offloaded 0/\d+ layers",
        @"Multimodal generation failed",
        @"does not support audio input");

    private static readonly Regex ArchVersion = new(@"Hexagon Arch version\s*:?\s*(v\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static NpuCheck Read(string? logText)
    {
        if (string.IsNullOrWhiteSpace(logText)) return NpuCheck.None;
        var evidence = new List<string>();
        var problems = new List<string>();
        string? arch = null;
        foreach (var raw in logText.Split('\n'))
        {
            var line = Clean(raw);
            if (line.Length == 0) continue;
            if (evidence.Count < 8 && Positive.Any(p => p.IsMatch(line))) evidence.Add(line);
            if (problems.Count < 8 && Fatal.Any(p => p.IsMatch(line))) problems.Add(line);
            if (arch is null && ArchVersion.Match(line) is { Success: true } m) arch = m.Groups[1].Value;
        }
        var kind = problems.Count > 0 ? ComputeKind.Cpu
            : evidence.Count > 0 ? ComputeKind.Npu
            : ComputeKind.Unknown;
        return new NpuCheck(kind, arch, evidence, problems);
    }

    /// <summary>Drops colour codes and anything before "ggml-hex:", and trims to 200 characters for the log.</summary>
    public static string Clean(string line)
    {
        var t = Regex.Replace(line, @"\x1B\[[0-9;]*[A-Za-z]", "").Trim();
        int i = t.IndexOf("ggml-hex:", StringComparison.Ordinal);
        if (i > 0) t = t[i..];
        return t.Length > 200 ? t[..200] : t;
    }

    private static Regex[] Make(params string[] patterns) =>
        patterns.Select(p => new Regex(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)).ToArray();
}
