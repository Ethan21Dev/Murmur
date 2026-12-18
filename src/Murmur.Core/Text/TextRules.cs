using System.Text;
using System.Text.RegularExpressions;
using Murmur.Core.Settings;

namespace Murmur.Core.Text;

/// <summary>
/// Fixes applied to the model's text on the laptop, without the model, so
/// they hold even with cleanup off: vocabulary spelling, then the user's
/// whole-word correction rules, then the style.
/// </summary>
public sealed class TextRules
{
    private static readonly TimeSpan RegexLimit = TimeSpan.FromMilliseconds(200);
    private const string Before = @"(?<![\p{L}\p{N}_])";
    private const string After = @"(?![\p{L}\p{N}_])";

    private readonly List<(Regex Pattern, string Term)> _vocabulary = [];
    private readonly List<(Regex Pattern, string To)> _corrections = [];
    private readonly DictationStyle _style;

    public TextRules(IEnumerable<string> vocabulary, IEnumerable<CorrectionRule> corrections, DictationStyle style = DictationStyle.Plain)
    {
        _style = style;
        foreach (var term in vocabulary)
        {
            var t = term?.Trim();
            if (string.IsNullOrEmpty(t) || !NeedsSpellingFix(t)) continue;
            _vocabulary.Add((new Regex(Before + VocabularyPattern(t) + After,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexLimit), t));
        }
        foreach (var rule in corrections)
        {
            var from = rule?.From?.Trim();
            if (string.IsNullOrEmpty(from)) continue;
            var words = from.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape);
            _corrections.Add((new Regex(Before + string.Join(@"\s+", words) + After,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexLimit), rule!.To?.Trim() ?? ""));
        }
    }

    public static TextRules For(MurmurSettings s) => new(s.Vocabulary, s.Corrections, s.Style);

    public string Apply(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var t = text;
        try
        {
            foreach (var (pattern, term) in _vocabulary)
                t = pattern.Replace(t, term);
            foreach (var (pattern, to) in _corrections)
                t = pattern.Replace(t, m => MatchCase(m.Value, to));
        }
        catch (RegexMatchTimeoutException)
        {
            // A pathological rule must never lose the dictation: keep what we have.
        }
        t = Tidy(t);
        if (_style == DictationStyle.Message) t = AsMessage(t);
        return t;
    }

    /// <summary>
    /// Only words whose spelling the model is likely to get wrong get a fixed
    /// spelling: mixed case after the first letter (GenieX, iPhone), all caps
    /// (NASA), digits, hyphens or several words. A plain capitalized word such
    /// as "May" is left to the prompt, so "may" the verb is never changed.
    /// </summary>
    public static bool NeedsSpellingFix(string term)
    {
        if (term.Any(c => char.IsDigit(c) || c == '-' || c == '.' || char.IsWhiteSpace(c))) return true;
        var letters = term.Where(char.IsLetter).ToArray();
        if (letters.Length < 2) return false;
        if (letters.All(char.IsUpper)) return true;
        return letters.Skip(1).Any(char.IsUpper) || char.IsLower(letters[0]) && letters.Any(char.IsUpper);
    }

    /// <summary>
    /// Matches the term however the model spaced it: "GenieX" also matches
    /// "genie x" and "Genie-X"; "Wi-Fi" also matches "wifi".
    /// </summary>
    public static string VocabularyPattern(string term)
    {
        var parts = new List<string>();
        var sb = new StringBuilder();
        void Flush() { if (sb.Length > 0) { parts.Add(sb.ToString()); sb.Clear(); } }
        for (int i = 0; i < term.Length; i++)
        {
            char c = term[i];
            if (char.IsWhiteSpace(c) || c == '-' || c == '.') { Flush(); continue; }
            if (sb.Length > 0)
            {
                char p = sb[^1];
                bool camel = char.IsLower(p) && char.IsUpper(c);
                bool digit = char.IsDigit(p) != char.IsDigit(c);
                if (camel || digit) Flush();
            }
            sb.Append(c);
        }
        Flush();
        return string.Join(@"[\s\-.]*", parts.Select(Regex.Escape));
    }

    /// <summary>"Thursday" heard at the start of a sentence keeps its capital when the rule's text is all lowercase.</summary>
    private static string MatchCase(string matched, string to)
    {
        if (to.Length == 0 || matched.Length == 0) return to;
        if (char.IsUpper(matched[0]) && to.All(c => !char.IsLetter(c) || char.IsLower(c)))
            return char.ToUpperInvariant(to[0]) + to[1..];
        return to;
    }

    /// <summary>Removes the gaps a rule that deletes words leaves behind. Line breaks are kept.</summary>
    private static string Tidy(string t)
    {
        t = Regex.Replace(t, @"[ \t]{2,}", " ");
        t = Regex.Replace(t, @"[ \t]+([,.!?;:])", "$1");
        t = Regex.Replace(t, @"(?m)^[ \t]+|[ \t]+$", "");
        return t.Trim();
    }

    /// <summary>A message that is one sentence drops its final full stop, the way people text.</summary>
    public static string AsMessage(string t)
    {
        if (t.Contains('\n') || !t.EndsWith('.') || t.EndsWith("..", StringComparison.Ordinal)) return t;
        var body = t[..^1];
        if (Regex.IsMatch(body, @"[.!?](\s|$)")) return t;
        return body;
    }
}
