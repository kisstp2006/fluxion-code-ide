// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using Fluxion.Code.EditorCore.Text;

namespace Fluxion.Code.EditorCore.Commands;

/// <summary>Edits of whole lines. Each is one step to undo and keeps the selection on the lines it had.</summary>
internal static class LineEditing
{
    public static bool Duplicate(EditorBuffer buffer)
    {
        var (first, last) = SelectedLines(buffer);
        var (start, end) = (buffer.LineStart(first), buffer.LineEnd(last));
        // Put in above, the copy takes every caret of the lines down with them.
        var copy = buffer.TextIn(start, end - start) + "\n";
        return buffer.Replace(start, 0, copy, buffer.Anchor + copy.Length, buffer.Caret + copy.Length);
    }

    public static bool Delete(EditorBuffer buffer)
    {
        var (first, last) = SelectedLines(buffer);
        var (start, end) = (buffer.LineStart(first), buffer.LineEnd(last));
        if (last + 1 < buffer.LineCount) end++;
        else if (first > 0) start--;
        var caret = first > 0 && last + 1 == buffer.LineCount ? buffer.LineStart(first - 1) : start;
        return buffer.Replace(start, end - start, string.Empty, caret, caret);
    }

    /// <summary>Moves the lines of all carets past the one beside them. Where one of them cannot, none does.</summary>
    public static bool Move(EditorBuffer buffer, bool down)
    {
        CaretRange[] carets = [buffer.MainCaret, .. buffer.OtherCarets];
        var blocks = new List<(int First, int Last)>();
        foreach (var lines in carets.Select(caret => SelectedLines(buffer, caret)).Order())
            // Lines beside each other go as one.
            if (blocks.Count > 0 && lines.First <= blocks[^1].Last + 1) blocks[^1] = (blocks[^1].First, Math.Max(blocks[^1].Last, lines.Last));
            else blocks.Add(lines);

        if (down ? blocks[^1].Last + 1 >= buffer.LineCount : blocks[0].First == 0) return false;
        // What is passed is as long before as after, so the places of the others stay.
        var moved = Array.ConvertAll(carets, caret =>
        {
            var line = SelectedLines(buffer, caret).First;
            var (first, last) = blocks.Find(block => block.First <= line && line <= block.Last);
            var other = down ? last + 1 : first - 1;
            var shift = buffer.LineEnd(other) + 1 - buffer.LineStart(other);
            return down ? new CaretRange(caret.Anchor + shift, caret.Caret + shift) : new CaretRange(caret.Anchor - shift, caret.Caret - shift);
        });
        return buffer.Together(() =>
        {
            foreach (var (first, last) in blocks)
            {
                var (upper, lower) = down ? (first, last + 1) : (first - 1, last);
                var middle = down ? last : first - 1;
                var (start, end) = (buffer.LineStart(upper), buffer.LineEnd(middle));
                var above = buffer.TextIn(start, end - start);
                var below = buffer.TextIn(end + 1, buffer.LineEnd(lower) - end - 1);
                buffer.Replace(start, above.Length + 1 + below.Length, below + "\n" + above, start, start);
            }

            buffer.SetCarets(moved[0], moved[1..]);
            return true;
        });
    }

    /// <summary>Joins the selected lines, or the caret's with the next: with a space where one belongs, and two strings into one.</summary>
    public static bool Join(EditorBuffer buffer, EditingRules rules)
    {
        var (first, last) = SelectedLines(buffer, buffer.MainCaret);
        if (last == first) last++;
        if (last >= buffer.LineCount) return false;
        var start = buffer.LineStart(first);
        var joined = LineText(buffer, first);
        var caret = 0;
        for (var line = first + 1; line <= last; line++) (joined, caret) = JoinedWith(joined, LineText(buffer, line), rules);
        return buffer.Replace(start, buffer.LineEnd(last) - start, joined, start + caret, start + caret);
    }

    private static (string Text, int Seam) JoinedWith(string line, string next, EditingRules rules)
    {
        const string OpensNoSpace = "([", ClosesNoSpace = ")].,;";
        line = line.TrimEnd();
        next = next.TrimStart();
        if (rules.Language?.LineComment is { } comment && line.AsSpan().TrimStart().StartsWith(comment) && next.StartsWith(comment, StringComparison.Ordinal)) next = next[comment.Length..].TrimStart();
        if (WithoutQuotesBetween(line, next, rules) is { } text) return text;
        var isSpaced = line.Length > 0 && next.Length > 0 && !OpensNoSpace.Contains(line[^1]) && !ClosesNoSpace.Contains(next[0]);
        return (isSpaced ? $"{line} {next}" : line + next, line.Length);
    }

    /// <summary>Two strings that are added to each other as one, or null where there are none of the same kind.</summary>
    private static (string Text, int Seam)? WithoutQuotesBetween(string line, string next, EditingRules rules)
    {
        const char Plus = '+', Quote = '"';
        // Some languages add strings that merely stand beside each other.
        if (!line.EndsWith(Plus) && !next.StartsWith(Plus) && rules.Language?.StatementEnd is null) return null;
        var left = line.TrimEnd(Plus).TrimEnd();
        var right = next.TrimStart(Plus).TrimStart();
        if (OpeningQuote(left) is not { } quote) return null;
        var prefix = quote > 0 && left[quote - 1] == '$' ? "$" : string.Empty;
        var opening = prefix + Quote;
        if (quote > prefix.Length && left[quote - prefix.Length - 1] is '@' or '$' || !right.StartsWith(opening, StringComparison.Ordinal)) return null;
        return (left[..^1] + right[opening.Length..], left.Length - 1);

        static int? OpeningQuote(string text)
        {
            int? open = null;
            for (var at = 0; at < text.Length; at++)
            {
                if (open is not null && text[at] == '\\') at++;
                else if (text[at] != Quote) continue;
                else if (open is null) open = at;
                else if (at == text.Length - 1) return open;
                else open = null;
            }

            return null;
        }
    }

    private static string LineText(EditorBuffer buffer, int line) => buffer.TextIn(buffer.LineStart(line), buffer.LineEnd(line) - buffer.LineStart(line));

    public static bool ToggleComment(EditorBuffer buffer, string prefix)
    {
        var lines = Lines(buffer);
        var written = lines.Where(line => line.Text.AsSpan().ContainsAnyExcept(' ', '\t')).ToArray();
        if (written.Length == 0) return false;
        var remove = written.All(line => line.Text.AsSpan().TrimStart().StartsWith(prefix, StringComparison.Ordinal));
        var column = written.Min(line => IndentationOf(line.Text));
        return Rewrite(buffer, lines, line =>
        {
            if (!line.AsSpan().ContainsAnyExcept(' ', '\t')) return (0, 0, string.Empty);
            if (!remove) return (column, 0, prefix + " ");
            var at = IndentationOf(line);
            var length = prefix.Length + (line.AsSpan(at + prefix.Length).StartsWith(' ') ? 1 : 0);
            return (at, length, string.Empty);
        });
    }

    public static bool Indent(EditorBuffer buffer, EditingRules rules) => Rewrite(buffer, Lines(buffer), line =>
        line.Length == 0 ? (0, 0, string.Empty) : (0, 0, rules.OneStep));

    public static bool Unindent(EditorBuffer buffer, int width) => Rewrite(buffer, Lines(buffer), line =>
        (0, EditorIndentation.LeadingCharactersToRemove(line, width), string.Empty));

    /// <summary>A line break that keeps the line's indentation, a step deeper after an opening bracket.</summary>
    public static bool NewLine(EditorBuffer buffer, EditingRules rules) => NewLine(buffer, rules, buffer.MainCaret.Start, buffer.MainCaret.End);

    public static bool NewLineBelow(EditorBuffer buffer, EditingRules rules) =>
        buffer.LineEnd(buffer.LineAt(buffer.Caret)) is var end && NewLine(buffer, rules, end, end);

    public static bool NewLineAbove(EditorBuffer buffer, EditingRules rules)
    {
        var line = buffer.LineAt(buffer.Caret);
        var text = LineText(buffer, line);
        var indentation = rules.KeepIndentation ? text[..IndentationOf(text)] : string.Empty;
        var caret = buffer.LineStart(line) + indentation.Length;
        return buffer.Replace(buffer.LineStart(line), 0, indentation + "\n", caret, caret);
    }

    private static bool NewLine(EditorBuffer buffer, EditingRules rules, int start, int end)
    {
        if (!rules.KeepIndentation) return buffer.Replace(start, end - start, "\n", start + 1, start + 1);
        var lineStart = buffer.LineStart(buffer.LineAt(start));
        var before = buffer.TextIn(lineStart, start - lineStart);
        var indentation = before[..IndentationOf(before)];
        var opener = before.AsSpan().TrimEnd() is [.., var last] ? last : '\0';
        var isDeeper = opener is '{' or '(' or '[';
        var deeper = "\n" + indentation + (isDeeper ? rules.OneStep : string.Empty);
        var closes = isDeeper && end < buffer.Length && buffer[end] == TypedPairs.CloserOf(opener);
        var caret = start + deeper.Length;
        return buffer.Replace(start, end - start, closes ? deeper + "\n" + indentation : deeper, caret, caret);
    }

    public static int IndentationOf(ReadOnlySpan<char> line)
    {
        var at = line.IndexOfAnyExcept(' ', '\t');
        return at < 0 ? line.Length : at;
    }

    private static (int First, int Last) SelectedLines(EditorBuffer buffer) => SelectedLines(buffer, buffer.MainCaret);

    private static (int First, int Last) SelectedLines(EditorBuffer buffer, CaretRange caret)
    {
        var (start, end) = (caret.Start, caret.End);
        var first = buffer.LineAt(start);
        var last = buffer.LineAt(end);
        // A selection that ends where a line starts does not hold that line.
        return (first, last > first && end == buffer.LineStart(last) ? last - 1 : last);
    }

    private static List<(int Start, string Text)> Lines(EditorBuffer buffer)
    {
        var (first, last) = SelectedLines(buffer);
        var lines = new List<(int, string)>(last - first + 1);
        for (var line = first; line <= last; line++)
        {
            var start = buffer.LineStart(line);
            lines.Add((start, buffer.TextIn(start, buffer.LineEnd(line) - start)));
        }

        return lines;
    }

    /// <summary>One small change in each line, made as one edit.</summary>
    private static bool Rewrite(EditorBuffer buffer, List<(int Start, string Text)> lines, Func<string, (int At, int Removed, string Added)> change)
    {
        var text = new StringBuilder();
        var (anchor, caret) = (buffer.Anchor, buffer.Caret);
        var changed = false;
        foreach (var (start, line) in lines)
        {
            var (at, removed, added) = change(line);
            changed |= removed > 0 || added.Length > 0;
            anchor += Shift(buffer.Anchor, start + at, removed, added.Length);
            caret += Shift(buffer.Caret, start + at, removed, added.Length);
            if (text.Length > 0 || start != lines[0].Start) text.Append('\n');
            text.Append(line, 0, at).Append(added).Append(line, at + removed, line.Length - at - removed);
        }

        var from = lines[0].Start;
        return changed && buffer.Replace(from, lines[^1].Start + lines[^1].Text.Length - from, text.ToString(), anchor, caret);

        static int Shift(int offset, int at, int removed, int added) =>
            offset < at ? 0 : offset >= at + removed ? added - removed : at - offset;
    }
}
