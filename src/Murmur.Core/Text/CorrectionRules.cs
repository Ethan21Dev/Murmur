using Murmur.Core.Settings;

namespace Murmur.Core.Text;

/// <summary>Correction rules as the lines of a text box: "heard => write", one per line.</summary>
public static class CorrectionRules
{
    private static readonly string[] Arrows = ["=>", "->", "\u2192"];

    public static string Format(IEnumerable<CorrectionRule> rules) =>
        string.Join(Environment.NewLine, rules.Select(r => r.To.Length == 0 ? $"{r.From} =>" : $"{r.From} => {r.To}"));

    /// <summary>Reads the box. Blank lines are skipped; a line without an arrow is an error that names its line number.</summary>
    public static List<CorrectionRule> Parse(string? text, List<string> errors)
    {
        var rules = new List<CorrectionRule>();
        var lines = (text ?? "").Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0) continue;
            int at = -1, len = 0;
            foreach (var a in Arrows)
            {
                int k = line.IndexOf(a, StringComparison.Ordinal);
                if (k >= 0 && (at < 0 || k < at)) { at = k; len = a.Length; }
            }
            if (at < 0)
            {
                errors.Add($"Rule on line {i + 1} needs an arrow, like: murmer => Murmur");
                continue;
            }
            var from = line[..at].Trim();
            var to = line[(at + len)..].Trim();
            if (from.Length == 0)
            {
                errors.Add($"Rule on line {i + 1} needs the words to replace before the arrow");
                continue;
            }
            rules.Add(new CorrectionRule(from, to));
        }
        return rules;
    }

    /// <summary>The vocabulary box: one word or name per line.</summary>
    public static List<string> ParseVocabulary(string? text) =>
        [.. (text ?? "").Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)];
}
