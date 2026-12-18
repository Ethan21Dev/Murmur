using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Murmur.Core.Text;

/// <summary>
/// A backstop for what a small model may miss: self-corrections that are
/// still in the text, and spoken lists it left as a sentence. Run only when
/// cleanup (for corrections) or formatting (for lists) is on. Each rule is
/// narrow on purpose: when it isn't sure, it leaves the text alone.
/// </summary>
public static partial class SpokenCleanup
{
    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(200);

    // Cues that only ever mean "I'm correcting myself".
    private static readonly string[] StrongCues =
        ["no wait", "no sorry", "no, sorry", "no, wait", "sorry i mean", "sorry, i mean", "i mean", "or rather", "correction", "make that", "i meant"];

    // Cues that often mean something else ("It's, actually, good"), so they need more evidence.
    private static readonly string[] WeakCues = ["no", "nope", "sorry", "actually", "wait"];

    private static readonly HashSet<string> Pronouns = new(StringComparer.OrdinalIgnoreCase)
        { "i", "you", "we", "they", "he", "she", "it", "i'm", "we're", "they're", "it's", "that", "this" };

    private static readonly HashSet<string> Weekdays = new(StringComparer.OrdinalIgnoreCase)
        { "monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday", "today", "tomorrow", "tonight", "yesterday" };

    private static readonly HashSet<string> Months = new(StringComparer.OrdinalIgnoreCase)
        { "january", "february", "march", "april", "may", "june", "july", "august", "september", "october", "november", "december" };

    private static readonly HashSet<string> NumberWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve",
        "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen", "twenty", "thirty", "forty",
        "fifty", "sixty", "seventy", "eighty", "ninety", "hundred", "thousand", "half", "noon", "midnight",
        "first", "second", "third", "fourth", "fifth",
    };

    // Words that end the lead-in of a list: "I need to buy eggs, milk and bread".
    private static readonly HashSet<string> ListLeads = new(StringComparer.OrdinalIgnoreCase)
    {
        "need", "needs", "buy", "get", "grab", "bring", "pack", "add", "order", "include", "includes", "including",
        "are", "were", "want", "pick", "up", "remember", "list", "following", "these", "items", "things", "bought",
    };

    /// <summary>
    /// "Send it Tuesday, no, Wednesday" becomes "Send it Wednesday". Returns how many corrections were made.
    /// </summary>
    public static string ApplySelfCorrections(string text, out int count)
    {
        count = 0;
        if (string.IsNullOrEmpty(text)) return text;
        try
        {
            text = ScratchThat(text, ref count);
            int from = 0;
            for (int guard = 0; guard < 20; guard++)
            {
                var m = Cue().Match(text, from);
                if (!m.Success) break;
                var replaced = TryCorrect(text, m);
                if (replaced is null) { from = m.Index + m.Length; continue; }
                text = replaced.Value.Text;
                from = replaced.Value.Resume;
                count++;
            }
        }
        catch (RegexMatchTimeoutException) { }
        return text;
    }

    /// <summary>"..., scratch that, ..." or "Scratch that." drops what came before it in the sentence, or the sentence before.</summary>
    private static string ScratchThat(string text, ref int count)
    {
        for (int guard = 0; guard < 10; guard++)
        {
            var m = Scratch().Match(text);
            if (!m.Success) return text;
            int sentenceStart = SentenceStart(text, m.Index);
            bool startsSentence = text[sentenceStart..m.Index].Trim().Length == 0;
            int dropFrom = startsSentence ? SentenceStart(text, Math.Max(0, sentenceStart - 1)) : sentenceStart;
            if (startsSentence && sentenceStart == 0) dropFrom = 0;
            var rest = text[(m.Index + m.Length)..].TrimStart(' ', ',', '.');
            var before = text[..dropFrom];
            if (rest.Length == 0 && before.Trim().Length == 0) return text; // nothing would be left
            text = (before + Capitalize(rest)).Trim();
            count++;
        }
        return text;
    }

    private static (string Text, int Resume)? TryCorrect(string text, Match m)
    {
        var cue = m.Groups["cue"].Value.ToLowerInvariant().Replace(",", "");
        bool strong = StrongCues.Any(c => c.Replace(",", "") == cue);

        int clauseStart = SentenceStart(text, m.Index);
        var aText = text[clauseStart..m.Index];
        var a = Words(aText);
        if (a.Count == 0) return null;

        int afterCue = m.Index + m.Length;
        int bEnd = afterCue;
        while (bEnd < text.Length && ",.!?;\n".IndexOf(text[bEnd]) < 0) bEnd++;
        var bText = text[afterCue..bEnd].Trim();
        var b = Words(bText);
        if (b.Count == 0) return null;
        if (!strong && (b.Count > 4 || Pronouns.Contains(Bare(b[0])))) return null;
        if (strong && b.Count > 8) return null;

        // Where the replaced part starts: at the same word B starts with ("at the cafe, I mean at the library"),
        // or else as many words back as B has ("Tuesday, no, Wednesday").
        int keep = -1;
        var first = Bare(b[0]);
        for (int i = a.Count - 1; i >= 0; i--)
        {
            if (string.Equals(Bare(a[i]), first, StringComparison.OrdinalIgnoreCase)) { keep = i; break; }
        }
        if (keep >= 0)
        {
            if (!strong && a.Count - keep > 4) return null;
        }
        else
        {
            int n = Math.Min(b.Count, a.Count);
            keep = a.Count - n;
            if (!strong && !SameKind(a[keep], b[0], keep == 0)) return null;
            if (strong && n > 6) return null;
        }

        var kept = string.Join(' ', a.Take(keep));
        var lead = text[..clauseStart];
        var joined = kept.Length == 0 ? Capitalize(bText) : kept + " " + bText;
        var space = lead.Length > 0 && !char.IsWhiteSpace(lead[^1]) ? " " : "";
        var result = lead + space + joined;
        int resume = result.Length;
        return (result + text[bEnd..], resume);
    }

    /// <summary>Two words of the same kind: days, months, numbers or times, or names.</summary>
    private static bool SameKind(string replaced, string replacement, bool replacedStartsSentence)
    {
        var x = Bare(replaced);
        var y = Bare(replacement);
        if (Kind(x) is { } kx && kx == Kind(y)) return true;
        // Names: both capitalized, and the first isn't capitalized only because it starts the sentence.
        return !replacedStartsSentence && x.Length > 0 && y.Length > 0 && char.IsUpper(x[0]) && char.IsUpper(y[0]);
    }

    private static string? Kind(string w)
    {
        if (Weekdays.Contains(w)) return "day";
        if (Months.Contains(w)) return "month";
        if (NumberWords.Contains(w) || NumberLike().IsMatch(w)) return "number";
        return null;
    }

    /// <summary>
    /// "I need to buy eggs, milk and bread." becomes a lead-in and a bullet list. Only for three or more short
    /// items after a lead-in word such as need, buy, bring or are, so a run of actions stays a sentence.
    /// </summary>
    public static string MakeLists(string text, out int count)
    {
        count = 0;
        if (string.IsNullOrEmpty(text) || text.Contains('\n')) return text; // the model already laid it out
        var sentences = SentenceSplit().Split(text);
        var sb = new StringBuilder();
        bool lastWasList = false;
        foreach (var raw in sentences)
        {
            var s = raw.Trim();
            if (s.Length == 0) continue;
            var list = TryList(s);
            if (sb.Length > 0) sb.Append(list is not null || lastWasList ? "\n" : " ");
            if (list is not null) { sb.Append(list); count++; lastWasList = true; }
            else { sb.Append(s); lastWasList = false; }
        }
        return count == 0 ? text : sb.ToString();
    }

    private static string? TryList(string sentence)
    {
        var body = sentence.TrimEnd('.', '!', ' ');
        if (body.EndsWith('?')) return null;
        int colon = body.IndexOf(':');
        string lead, items;
        if (colon > 0)
        {
            lead = body[..colon].Trim();
            items = body[(colon + 1)..].Trim();
        }
        else
        {
            int comma = body.IndexOf(',');
            if (comma < 0) return null;
            var firstPart = Words(body[..comma]);
            int leadEnd = -1;
            for (int i = firstPart.Count - 2; i >= 0; i--)
                if (ListLeads.Contains(Bare(firstPart[i]))) { leadEnd = i; break; }
            if (leadEnd < 0) return null;
            lead = string.Join(' ', firstPart.Take(leadEnd + 1));
            items = string.Join(' ', firstPart.Skip(leadEnd + 1)) + body[comma..];
        }

        var parts = items.Split(',').Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        if (parts.Count < 2) return null;
        var last = parts[^1];
        var tail = LastAnd().Match(last);
        if (tail.Success)
        {
            parts[^1] = last[..tail.Index].Trim();
            parts.Add(last[(tail.Index + tail.Length)..].Trim());
        }
        parts = [.. parts.Select(p => LeadingAnd().Replace(p, "").Trim()).Where(p => p.Length > 0)];
        if (parts.Count < 3 || parts.Any(p => Words(p).Count > 5)) return null;
        if (!tail.Success && !LeadingAnd().IsMatch(items.Split(',')[^1].Trim())) return null; // needs "and"/"or" before the last item

        var sb = new StringBuilder(lead.Length == 0 ? "" : lead + ":");
        foreach (var p in parts) sb.Append(sb.Length == 0 ? "" : "\n").Append("- ").Append(p);
        return sb.ToString();
    }

    private static int SentenceStart(string text, int index)
    {
        for (int i = Math.Min(index, text.Length) - 1; i >= 0; i--)
        {
            char c = text[i];
            if (c == '\n' || ((c == '.' || c == '!' || c == '?') && (i + 1 >= text.Length || char.IsWhiteSpace(text[i + 1]))))
                return i + 1;
        }
        return 0;
    }

    private static List<string> Words(string s) => [.. s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)];

    private static string Bare(string w) => w.Trim(',', '.', '!', '?', ';', ':', '"', '\'', '(', ')');

    private static string Capitalize(string s) =>
        s.Length == 0 ? s : char.ToUpper(s[0], CultureInfo.InvariantCulture) + s[1..];

    [GeneratedRegex(@"(?:,|;|\.|\u2014|\u2013| -)\s*(?<cue>no,? wait|no,? sorry|sorry,? i mean|i mean|i meant|or rather|correction|make that|nope|no|sorry|actually|wait)(?![\p{L}'])\s*[,:]?\s*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex Cue();

    [GeneratedRegex(@"(?:(?<=[,.!?])\s*|^)(?:scratch that|strike that|never mind that)\b[,.]?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex Scratch();

    [GeneratedRegex(@"^\d+([:.]\d+)?(am|pm|a\.m\.|p\.m\.|%)?$|^\$\d", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NumberLike();

    [GeneratedRegex(@"(?<=[.!?])\s+")]
    private static partial Regex SentenceSplit();

    [GeneratedRegex(@"\s+(and|or)\s+(?!.*\s(and|or)\s)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LastAnd();

    [GeneratedRegex(@"^(and|or)\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LeadingAnd();
}
