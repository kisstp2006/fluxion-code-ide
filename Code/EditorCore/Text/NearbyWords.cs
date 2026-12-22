// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Buffers;

namespace Fluxion.Code.EditorCore.Text;

/// <summary>The words of a text around a place in it.</summary>
public static class NearbyWords
{
    /// <summary>How far to look on either side: a key is not to wait for all of a long text.</summary>
    private const int Farthest = 50_000;
    private const int ShortestWord = 2;

    /// <summary>The words around a range, the nearest first and each once.</summary>
    /// <param name="beginning">How they are to begin, in capitals or not.</param>
    public static List<string> Around(EditorBuffer buffer, int start, int end, string beginning = "", int most = int.MaxValue)
    {
        var (from, to) = (Math.Max(0, start - Farthest), Math.Min(buffer.Length, end + Farthest));
        var letters = ArrayPool<char>.Shared.Rent(to - from);
        try
        {
            var text = letters.AsSpan(0, to - from);
            buffer.CopyTo(from, text);
            var runs = beginning.Length == 0 ? All(text) : Beginning(text, beginning);
            // A word cut off where the looking ends is none.
            if (from > 0 && runs.Count > 0 && runs[0].Start == 0) runs.RemoveAt(0);
            if (to < buffer.Length && runs.Count > 0 && runs[^1].End == text.Length) runs.RemoveAt(runs.Count - 1);
            return Nearest(text, runs, start - from, end - from, most);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(letters);
        }
    }

    private static List<string> Nearest(ReadOnlySpan<char> text, List<(int Start, int End)> runs, int start, int end, int most)
    {
        var words = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal).GetAlternateLookup<ReadOnlySpan<char>>();
        var on = runs.FindIndex(run => run.Start >= end);
        if (on < 0) on = runs.Count;
        var back = on - 1;
        while (back >= 0 && runs[back].End > start) back--;
        while (words.Count < most && (back >= 0 || on < runs.Count))
        {
            var run = on == runs.Count || back >= 0 && start - runs[back].End <= runs[on].Start - end ? runs[back--] : runs[on++];
            var word = text[run.Start..run.End];
            if (word.Length < ShortestWord || char.IsDigit(word[0]) || !seen.Add(word)) continue;
            seen.TryGetValue(word, out var kept);
            words.Add(kept!);
        }

        return words;
    }

    private static List<(int Start, int End)> All(ReadOnlySpan<char> text)
    {
        var runs = new List<(int, int)>();
        for (var at = 0; at < text.Length; at++)
        {
            if (!NameParts.IsNameLetter(text[at])) continue;
            var end = EndOf(text, at);
            runs.Add((at, end));
            at = end;
        }

        return runs;
    }

    private static List<(int Start, int End)> Beginning(ReadOnlySpan<char> text, string beginning)
    {
        var runs = new List<(int, int)>();
        for (var from = 0; text[from..].IndexOf(beginning, StringComparison.OrdinalIgnoreCase) is >= 0 and var found;)
        {
            var at = from + found;
            from = EndOf(text, at);
            if (at == 0 || !NameParts.IsNameLetter(text[at - 1])) runs.Add((at, from));
        }

        return runs;
    }

    private static int EndOf(ReadOnlySpan<char> text, int start)
    {
        while (start < text.Length && NameParts.IsNameLetter(text[start])) start++;
        return start;
    }
}
