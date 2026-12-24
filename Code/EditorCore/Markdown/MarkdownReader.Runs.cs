// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Net;
using System.Text;

namespace Fluxion.Code.EditorCore.Markdown;

public sealed partial class MarkdownReader
{
    /// <summary>A text that is longer than anybody writes one is not searched for signs.</summary>
    private const int MostLetters = 10_000;
    private const int LongestEntity = 12;

    /// <summary>What is around the words that are read.</summary>
    private readonly record struct Look(MarkdownStyle Style, string? Link);

    private MarkdownRun[] RunsOf(string text)
    {
        var runs = new List<MarkdownRun>();
        if (text.Length > MostLetters) runs.Add(new MarkdownRun(text));
        else ReadRuns(text, 0, text.Length, default, runs);
        // Spaces beside tags that were left out are nobody's.
        while (runs is [{ Style: MarkdownStyle.Plain, Picture: null } first, ..] && first.Text.TrimStart() is var start && start.Length < first.Text.Length)
            if (start.Length == 0) runs.RemoveAt(0);
            else runs[0] = first with { Text = start };
        while (runs is [.., { Style: MarkdownStyle.Plain, Picture: null } last] && last.Text.TrimEnd() is var end && end.Length < last.Text.Length)
            if (end.Length == 0) runs.RemoveAt(runs.Count - 1);
            else runs[^1] = last with { Text = end };
        return [.. runs];
    }

    private void ReadRuns(string text, int at, int end, Look look, List<MarkdownRun> runs)
    {
        _stop.ThrowIfCancellationRequested();
        var plain = new StringBuilder();
        while (at < end)
        {
            var next = text[at] switch
            {
                '\\' when at + 1 < end && char.IsAsciiLetterOrDigit(text[at + 1]) == false && text[at + 1] > ' ' => Say(text[at + 1].ToString(), at + 2),
                '`' => ReadCode(at),
                '!' when at + 1 < end && text[at + 1] == '[' => ReadPicture(at),
                '[' when look.Link is null => ReadLink(at),
                '<' => ReadTag(at),
                '&' => ReadEntity(at),
                '*' or '_' or '~' => ReadStyled(at),
                'h' when look.Link is null && (at == 0 || !char.IsLetterOrDigit(text[at - 1])) => ReadAddress(at),
                _ => at,
            };
            if (next > at) at = next;
            else plain.Append(text[at++]);
        }

        Flush();

        // Each of these gives where it ends, or where it starts if it is none.

        int Say(string words, int to)
        {
            plain.Append(words);
            return to;
        }

        int Put(MarkdownRun run, int to)
        {
            Flush();
            runs.Add(run);
            return to;
        }

        int ReadCode(int from)
        {
            var count = CountAt(text, from, end);
            if (ClosingCode(text, from + count, end, count) is not { } close) return Say(text.Substring(from, count), from + count);
            var code = text[(from + count)..close];
            if (code is [' ', .., ' '] && !string.IsNullOrWhiteSpace(code)) code = code[1..^1];
            return Put(new MarkdownRun(code, look.Style | MarkdownStyle.Code, look.Link), close + count);
        }

        int ReadPicture(int from)
        {
            if (ClosingBracket(text, from + 1, end) is not { } close || TargetAt(text, from + 1, close, end) is not { } target) return from;
            var inside = new List<MarkdownRun>();
            ReadRuns(text, from + 2, close, look, inside);
            var words = string.Concat(inside.Select(static run => run.Text));
            return Put(new MarkdownRun(words.Length > 0 ? words : target.To[(target.To.LastIndexOf('/') + 1)..], look.Style, look.Link, target.To), target.End);
        }

        int ReadLink(int from)
        {
            if (ClosingBracket(text, from, end) is not { } close || TargetAt(text, from, close, end) is not { } target) return from;
            Flush();
            ReadRuns(text, from + 1, close, look with { Link = target.To }, runs);
            return target.End;
        }

        int ReadTag(int from)
        {
            var rest = text.AsSpan(from, end - from);
            if (rest.StartsWith(CommentStart, StringComparison.Ordinal)) return rest.IndexOf(CommentEnd, StringComparison.Ordinal) is > 0 and var over ? from + over + CommentEnd.Length : from;
            if (rest.IndexOf('>') is not (> 1 and var close)) return from;
            var inside = rest[1..close];
            if (inside.Contains(':') && !inside.ContainsAny(" \"=")) return Put(new MarkdownRun(inside.ToString(), look.Style, look.Link ?? inside.ToString()), from + close + 1);
            if (!char.IsAsciiLetter(inside[0]) && inside[0] != '/') return from;
            if (inside.StartsWith("br", StringComparison.OrdinalIgnoreCase) && inside.TrimEnd("/ ").Length == 2) plain.Append('\n');
            return from + close + 1;
        }

        int ReadEntity(int from)
        {
            var length = text.AsSpan(from, Math.Min(LongestEntity, end - from)).IndexOf(';') + 1;
            var entity = text.Substring(from, length);
            return length > 2 && WebUtility.HtmlDecode(entity) is var letter && letter != entity ? Say(letter, from + length) : from;
        }

        int ReadStyled(int from)
        {
            var (letter, count) = (text[from], CountAt(text, from, end));
            var style = (letter, count) switch
            {
                ('~', 2) => MarkdownStyle.Struck,
                ('*' or '_', 1) => MarkdownStyle.Emphasis,
                ('*' or '_', 2) => MarkdownStyle.Strong,
                ('*' or '_', 3) => MarkdownStyle.Strong | MarkdownStyle.Emphasis,
                _ => MarkdownStyle.Plain,
            };
            var start = from + count;
            if (style == MarkdownStyle.Plain || !Opens(text, from, start, end) || ClosingStyle(text, start, end, letter, count) is not { } close) return Say(text[from..start], start);
            Flush();
            ReadRuns(text, start, close, look with { Style = look.Style | style }, runs);
            return close + count;
        }

        int ReadAddress(int from)
        {
            var rest = text.AsSpan(from, end - from);
            if (!rest.StartsWith("http://", StringComparison.Ordinal) && !rest.StartsWith("https://", StringComparison.Ordinal)) return from;
            var length = rest.IndexOfAny(" \n<>\"") is >= 0 and var stop ? stop : rest.Length;
            var address = rest[..length].TrimEnd(".,;:!?'*_~");
            if (address is [.., ')'] && !address.Contains('(')) address = address[..^1];
            return Put(new MarkdownRun(address.ToString(), look.Style, address.ToString()), from + address.Length);
        }

        void Flush()
        {
            if (plain.Length > 0) runs.Add(new MarkdownRun(plain.ToString(), look.Style, look.Link));
            plain.Clear();
        }
    }

    /// <summary>How many times the letter at a place is there in a row.</summary>
    private static int CountAt(string text, int at, int end) => CountOf(text.AsSpan(at, end - at), text[at]);

    /// <summary>Where so many backticks are again, and no more.</summary>
    private static int? ClosingCode(string text, int at, int end, int count)
    {
        while (at < end && text.IndexOf('`', at, end - at) is >= 0 and var found)
        {
            var run = CountAt(text, found, end);
            if (run == count) return found;
            at = found + run;
        }

        return null;
    }

    /// <summary>Steps over a sign that is not one, and over code.</summary>
    private static int Over(string text, int at, int end)
    {
        if (text[at] == '\\') return Math.Min(end, at + 2);
        if (text[at] != '`') return at;
        var count = CountAt(text, at, end);
        return ClosingCode(text, at + count, end, count) is { } close ? close + count : at + count;
    }

    private static int? ClosingBracket(string text, int open, int end)
    {
        var depth = 0;
        for (var at = open; at < end;)
        {
            if (Over(text, at, end) is var next && next > at)
            {
                at = next;
                continue;
            }

            if (text[at] == '[') depth++;
            else if (text[at] == ']' && --depth == 0) return at;
            at++;
        }

        return null;
    }

    /// <summary>What a bracket leads to: an address after it, or that of a name.</summary>
    private (string To, int End)? TargetAt(string text, int open, int close, int end)
    {
        var after = close + 1;
        if (after < end && text[after] == '(' && AddressAt(text, after + 1, end) is { } address) return address;
        var name = text[(open + 1)..close];
        if (after < end && text[after] == '[' && text.IndexOf(']', after, end - after) is > 0 and var second)
        {
            if (second > after + 1) name = text[(after + 1)..second];
            after = second + 1;
        }

        return _references.TryGetValue(name, out var to) ? (to, after) : null;
    }

    private static (string To, int End)? AddressAt(string text, int at, int end)
    {
        while (at < end && text[at] == ' ') at++;
        string to;
        if (at < end && text[at] == '<')
        {
            if (text.IndexOf('>', at, end - at) is not (> 0 and var over)) return null;
            to = text[(at + 1)..over];
            at = over + 1;
        }
        else
        {
            var (start, depth) = (at, 0);
            for (; at < end && text[at] != ' ' && (text[at] != ')' || depth > 0); at++) depth += text[at] switch { '(' => 1, ')' => -1, _ => 0 };
            to = text[start..at];
        }

        while (at < end && text[at] == ' ') at++;
        // Its title is not shown.
        if (at < end && text[at] is '"' or '\'')
        {
            if (text.IndexOf(text[at], at + 1, end - at - 1) is not (> 0 and var over)) return null;
            at = over + 1;
            while (at < end && text[at] == ' ') at++;
        }

        return at < end && text[at] == ')' ? (to, at + 1) : null;
    }

    private static bool Opens(string text, int from, int until, int end) =>
        until < end && !char.IsWhiteSpace(text[until]) && (text[from] != '_' || from == 0 || !char.IsLetterOrDigit(text[from - 1]));

    /// <summary>Where a style ends that so many of a sign began. One that is within it is stepped over.</summary>
    private static int? ClosingStyle(string text, int start, int end, char letter, int count)
    {
        int? longer = null;
        var depth = 0;
        for (var at = start; at < end;)
        {
            if (Over(text, at, end) is var next && next > at)
            {
                at = next;
                continue;
            }

            if (text[at] != letter)
            {
                at++;
                continue;
            }

            var run = CountAt(text, at, end);
            var until = at + run;
            if (at > start && !char.IsWhiteSpace(text[at - 1]) && (letter != '_' || until >= end || !char.IsLetterOrDigit(text[until])))
            {
                if (run == count && depth-- == 0) return at;
                if (run > count) longer ??= until - count;
            }
            else if (run == count && Opens(text, at, until, end)) depth++;
            at = until;
        }

        return longer;
    }
}
