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

    public static bool Move(EditorBuffer buffer, bool down)
    {
        var (first, last) = SelectedLines(buffer);
        if (down ? last + 1 >= buffer.LineCount : first == 0) return false;
        var (start, end) = (buffer.LineStart(first), buffer.LineEnd(last));
        var moved = buffer.TextIn(start, end - start);
        var other = down ? last + 1 : first - 1;
        var (otherStart, otherEnd) = (buffer.LineStart(other), buffer.LineEnd(other));
        var passed = buffer.TextIn(otherStart, otherEnd - otherStart);
        var shift = down ? passed.Length + 1 : -passed.Length - 1;
        return down
            ? buffer.Replace(start, otherEnd - start, passed + "\n" + moved, buffer.Anchor + shift, buffer.Caret + shift)
            : buffer.Replace(otherStart, end - otherStart, moved + "\n" + passed, buffer.Anchor + shift, buffer.Caret + shift);
    }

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

    public static bool Indent(EditorBuffer buffer, int width) => Rewrite(buffer, Lines(buffer), line =>
        line.Length == 0 ? (0, 0, string.Empty) : (0, 0, new string(' ', width)));

    public static bool Unindent(EditorBuffer buffer, int width) => Rewrite(buffer, Lines(buffer), line =>
        (0, EditorIndentation.LeadingCharactersToRemove(line, width), string.Empty));

    /// <summary>A line break that keeps the line's indentation, a step deeper after an opening bracket.</summary>
    public static bool NewLine(EditorBuffer buffer, int width)
    {
        var start = Math.Min(buffer.Anchor, buffer.Caret);
        var end = Math.Max(buffer.Anchor, buffer.Caret);
        var lineStart = buffer.LineStart(buffer.LineAt(start));
        var before = buffer.TextIn(lineStart, start - lineStart);
        var indentation = before[..IndentationOf(before)];
        var opener = before.AsSpan().TrimEnd() is [.., var last] ? last : '\0';
        if (opener is not ('{' or '(' or '[')) return buffer.Insert("\n" + indentation);

        var deeper = "\n" + indentation + new string(' ', width);
        var closes = end < buffer.Length && buffer[end] == TypedPairs.CloserOf(opener);
        var caret = start + deeper.Length;
        return buffer.Replace(start, end - start, closes ? deeper + "\n" + indentation : deeper, caret, caret);
    }

    public static int IndentationOf(ReadOnlySpan<char> line)
    {
        var at = line.IndexOfAnyExcept(' ', '\t');
        return at < 0 ? line.Length : at;
    }

    private static (int First, int Last) SelectedLines(EditorBuffer buffer)
    {
        var start = Math.Min(buffer.Anchor, buffer.Caret);
        var end = Math.Max(buffer.Anchor, buffer.Caret);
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
