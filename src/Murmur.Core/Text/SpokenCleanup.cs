using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Murmur.Core.Settings;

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
        "is", "of",
    };

    // Words that are never a list item on their own, so "I need to pick up my son and go" stays a sentence.
    private static readonly HashSet<string> NotAnItem = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the", "my", "your", "his", "her", "our", "their", "its", "to", "for", "from", "with", "at", "in",
        "on", "by", "some", "more", "then", "too", "also", "them", "him", "me", "us", "these", "those", "home", "there",
        "here", "now", "later", "soon", "down", "out", "back", "off", "all", "both", "just", "really", "very", "go",
        "do", "be", "is", "was", "and", "or", "but", "so", "not", "please", "thanks", "okay", "ok", "yes", "yeah",
    };

    /// <summary>
    /// Removes filler sounds the model left in: um, umm, uh, uhm, er, erm, hmm. "ER" in capitals
    /// (the emergency room) stays. Returns how many were removed.
    /// </summary>
    public static string RemoveFillers(string text, out int count)
    {
        int n = 0;
        if (string.IsNullOrEmpty(text)) { count = 0; return text; }
        var result = Filler().Replace(text, m =>
        {
            n++;
            bool pre = m.Groups["pre"].Success, post = m.Groups["post"].Value.Contains(',');
            string end = m.Groups["end"].Value;
            if (end.Length > 0) return end + m.Groups["space"].Value;   // "I think so, um." -> "I think so."
            if (pre && post) return m.Groups["pre"].Value;                // "So, um, I think" -> "So, I think"
            if (pre) return m.Groups["pre"].Value;                        // "So, um I think" -> "So, I think"
            return m.Index == 0 || IsSentenceGap(text, m.Index) ? "" : " ";
        });
        count = n;
        if (n == 0) return text;
        result = Regex.Replace(result, @"[ \t]{2,}", " ");
        result = Regex.Replace(result, @"[ \t]+([,.!?;:])", "$1");
        result = Regex.Replace(result, @"(?m)^[ \t]+|[ \t]+$", "");
        // A sentence that started with the filler gets its capital back.
        result = Regex.Replace(result, @"(^|[.!?]\s+|\n)(\p{Ll})", m => m.Groups[1].Value + m.Groups[2].Value.ToUpperInvariant());
        return result.Trim();
    }

    private static bool IsSentenceGap(string text, int index)
    {
        int i = index - 1;
        while (i >= 0 && text[i] == ' ') i--;
        return i < 0 || text[i] is '.' or '!' or '?' or '\n';
    }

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
        List<string> parts;
        if (colon > 0)
        {
            lead = body[..colon].Trim();
            items = body[(colon + 1)..].Trim();
            parts = CommaItems(items, needAnd: false) ?? [];
        }
        else if (body.Contains(','))
        {
            if (!FindLead(body, out lead, out items)) return null;
            parts = CommaItems(items, needAnd: true) ?? [];
        }
        else
        {
            // No commas, as speech models often write it: "I need to buy eggs milk and bread".
            parts = BareItems(body, out lead) ?? [];
        }
        if (parts.Count < 3 || parts.Any(p => Words(p).Count > 5)) return null;

        // "I need to email Sam, call the bank and book flights": the "to" belongs to the lead.
        if (parts[0].StartsWith("to ", StringComparison.OrdinalIgnoreCase) && !parts.Skip(1).Any(p => p.StartsWith("to ", StringComparison.OrdinalIgnoreCase)))
        {
            lead = (lead + " " + parts[0][..2]).Trim();
            parts[0] = parts[0][3..].Trim();
        }

        var sb = new StringBuilder(lead.Length == 0 ? "" : lead + ":");
        foreach (var p in parts) sb.Append(sb.Length == 0 ? "" : "\n").Append("- ").Append(p);
        return sb.ToString();
    }

    // The lead ends at a list word before one of the first two commas: "For the trip, pack a tent, a stove and a bag".
    private static bool FindLead(string body, out string lead, out string items)
    {
        lead = items = "";
        int comma = -1;
        for (int n = 0; n < 2; n++)
        {
            comma = body.IndexOf(',', comma + 1);
            if (comma < 0) return false;
            var before = Words(body[..comma]);
            for (int i = before.Count - 2; i >= 0; i--)
            {
                if (!ListLeads.Contains(Bare(before[i])) || before[i].EndsWith(',')) continue;
                lead = string.Join(' ', before.Take(i + 1));
                items = string.Join(' ', before.Skip(i + 1)) + body[comma..];
                return true;
            }
        }
        return false;
    }

    private static List<string>? CommaItems(string items, bool needAnd)
    {
        var parts = items.Split(',').Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        if (parts.Count < 2) return null;
        var last = parts[^1];
        var tail = LastAnd().Match(last);
        if (tail.Success)
        {
            parts[^1] = last[..tail.Index].Trim();
            parts.Add(last[(tail.Index + tail.Length)..].Trim());
        }
        bool hasAnd = tail.Success || LeadingAnd().IsMatch(last);
        parts = [.. parts.Select(p => LeadingAnd().Replace(p, "").Trim()).Where(p => p.Length > 0)];
        if (needAnd && !hasAnd) return null; // "and"/"or" before the last item, or a colon
        return parts;
    }

    // "lead w1 w2 ... and wN" with one plain word per item, at the end of the sentence.
    private static List<string>? BareItems(string body, out string lead)
    {
        lead = "";
        var words = Words(body);
        int and = words.FindLastIndex(w => w.Equals("and", StringComparison.OrdinalIgnoreCase) || w.Equals("or", StringComparison.OrdinalIgnoreCase));
        if (and < 0 || and != words.Count - 2) return null;
        int leadEnd = -1;
        for (int i = and - 3; i >= 0; i--)
            if (ListLeads.Contains(Bare(words[i]))) { leadEnd = i; break; }
        if (leadEnd < 0) return null;
        var items = words.Skip(leadEnd + 1).Where((_, k) => leadEnd + 1 + k != and).Select(Bare).ToList();
        if (items.Count is < 3 or > 8) return null;
        if (items.Any(w => w.Length < 2 || !w.All(char.IsLetter) || NotAnItem.Contains(w) || Weekdays.Contains(w) || Months.Contains(w) || Pronouns.Contains(w) || ListLeads.Contains(w)))
            return null;
        lead = string.Join(' ', words.Take(leadEnd + 1));
        return items;
    }

    /// <summary>
    /// Spaces lists the way Ethan asked: one blank line between the text before a list and the
    /// list, one between the list and the text after it, and none between the items. Only runs
    /// of two or more list lines count as a list.
    /// </summary>
    public static string SpaceLists(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains('\n')) return text;
        var lines = text.Split('\n').Select(l => l.TrimEnd()).ToList();
        bool IsItem(int i) => i >= 0 && i < lines.Count && ListLine().IsMatch(lines[i]);

        // Drop blank lines between two list items.
        for (int i = lines.Count - 2; i > 0; i--)
        {
            if (lines[i].Length != 0) continue;
            int prev = i - 1, next = i + 1;
            while (next < lines.Count && lines[next].Length == 0) next++;
            if (IsItem(prev) && IsItem(next)) lines.RemoveRange(i, next - i);
        }

        var output = new List<string>(lines.Count + 4);
        for (int i = 0; i < lines.Count; i++)
        {
            bool item = IsItem(i);
            bool startsList = item && !IsItem(i - 1) && IsItem(i + 1);
            bool endsList = item && IsItem(i - 1) && !IsItem(i + 1);
            if (lines[i].Length == 0 && output.Count > 0 && output[^1].Length == 0) continue; // one blank line at most
            if (startsList && output.Count > 0 && output[^1].Length != 0) output.Add("");
            output.Add(lines[i]);
            if (endsList && i + 1 < lines.Count && lines[i + 1].Length != 0) output.Add("");
        }
        return string.Join('\n', output).Trim('\n');
    }

    /// <summary>
    /// Lays out lists as the user chose: "1." numbers or "- " bullets. Only runs of two or more
    /// list lines change, so a line that merely starts with a number is left alone.
    /// </summary>
    public static string SetListStyle(string text, ListStyle style)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains('\n')) return text;
        var lines = text.Split('\n');
        for (int i = 0; i < lines.Length;)
        {
            int j = i;
            while (j < lines.Length && ListLine().IsMatch(lines[j])) j++;
            if (j - i >= 2)
            {
                for (int k = i; k < j; k++)
                {
                    var item = ListLine().Match(lines[k]).Groups["item"].Value;
                    lines[k] = (style == ListStyle.Numbered ? $"{k - i + 1}. " : "- ") + item;
                }
            }
            i = Math.Max(j, i + 1);
        }
        return string.Join('\n', lines);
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

    [GeneratedRegex(@"(?<pre>[,;][ \t]*)?(?<![\p{L}\p{N}'\-])(?:[Uu]m+|[Uu]h+m*|[Ee]rm?|[Hh]m+)(?![\p{L}\p{N}'\-])(?<post>,?)(?<end>[.!?]?)(?<space>[ \t]*)",
        RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex Filler();

    [GeneratedRegex(@"^(and|or)\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LeadingAnd();

    [GeneratedRegex(@"^\s*(?:[-*\u2022]|\d{1,2}[.)])\s+(?<item>\S.*?)\s*$")]
    private static partial Regex ListLine();
}
