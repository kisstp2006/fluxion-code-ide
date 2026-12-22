// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using Fluxion.Code.EditorCore.Text;

namespace Fluxion.Code.EditorCore.Commands;

/// <summary>Edits of the words at the caret, or of what is selected.</summary>
internal static class WordEditing
{
    /// <summary>Changes places with the next word of the line, or the last two do. The caret goes along, so that it can go on.</summary>
    public static bool SwapWords(EditorBuffer buffer)
    {
        var line = buffer.LineAt(buffer.Caret);
        var words = WordsOf(buffer, buffer.LineStart(line), buffer.LineEnd(line));
        if (words.Count < 2) return false;
        var first = Math.Min(Math.Max(0, words.FindLastIndex(word => word.Start <= buffer.Caret)), words.Count - 2);
        var (left, right) = (words[first], words[first + 1]);
        var between = buffer.TextIn(left.End, right.Start - left.End);
        var swapped = buffer.TextIn(right.Start, right.End - right.Start) + between + buffer.TextIn(left.Start, left.End - left.Start);
        return buffer.Replace(left.Start, right.End - left.Start, swapped, right.End, right.End);
    }

    private static List<(int Start, int End)> WordsOf(EditorBuffer buffer, int from, int until)
    {
        var words = new List<(int, int)>();
        for (var at = from; at < until; at++)
        {
            var start = at;
            while (at < until && NameParts.IsNameLetter(buffer[at])) at++;
            if (at > start) words.Add((start, at));
        }

        return words;
    }

    /// <summary>Takes away the spaces around the caret, or those in the selection. One stays between two words.</summary>
    public static bool DeleteSpaces(EditorBuffer buffer)
    {
        var (start, end) = (buffer.MainCaret.Start, buffer.MainCaret.End);
        while (start > 0 && IsSpace(buffer[start - 1])) start--;
        while (end < buffer.Length && IsSpace(buffer[end])) end++;
        var text = buffer.TextIn(start, end - start);
        var made = new StringBuilder(text.Length);
        for (var at = 0; at < text.Length;)
        {
            var run = at;
            while (at < text.Length && IsSpace(text[at])) at++;
            if (at == run) made.Append(text[at++]);
            else if (IsWordAt(start + run - 1) && IsWordAt(start + at)) made.Append(' ');
        }

        if (made.Length == text.Length) return false;
        var caret = start + made.Length;
        return buffer.Replace(start, text.Length, made.ToString(), buffer.HasSelection ? start : caret, caret);

        bool IsWordAt(int offset) => offset >= 0 && offset < buffer.Length && NameParts.IsNameLetter(buffer[offset]);
        static bool IsSpace(char character) => character is ' ' or '\t';
    }

    /// <summary>Writes the selection, or the word at the caret, another way.</summary>
    public static bool Rewrite(EditorBuffer buffer, Func<string, string> change)
    {
        var (start, end) = buffer.HasSelection ? (buffer.MainCaret.Start, buffer.MainCaret.End) : buffer.WordAt(buffer.Caret);
        var text = buffer.TextIn(start, end - start);
        var made = change(text);
        if (made == text) return false;
        var ends = start + made.Length;
        return buffer.HasSelection && buffer.Caret == start ? buffer.Replace(start, text.Length, made, ends, start)
            : buffer.HasSelection ? buffer.Replace(start, text.Length, made, start, ends)
            : buffer.Replace(start, text.Length, made, Math.Min(buffer.Caret, ends), Math.Min(buffer.Caret, ends));
    }
}
