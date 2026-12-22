// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Runtime.InteropServices;

namespace Fluxion.Code.EditorCore.Text;

/// <summary>Lines, from nought, that stand in one text where others stand in the other. A count of nought is a place between two lines.</summary>
public readonly record struct LineChange(int OldStart, int OldCount, int NewStart, int NewCount)
{
    public int OldEnd => OldStart + OldCount;
    public int NewEnd => NewStart + NewCount;
}

/// <summary>
/// Finds what changed between two texts, line by line. Lines that are in both only once hold them together, which
/// keeps moved braces and blank lines from being taken for each other; what is left between those is made with the fewest changes.
/// </summary>
public sealed class LineDiff
{
    /// <summary>Between two held lines, more changes than this are told of as one.</summary>
    private const int MostSteps = 400;
    private readonly int[] _old, _new;
    private readonly int[] _oldCounts, _newCounts, _newPlaces;
    private readonly List<LineChange> _changes = [];

    private LineDiff(string before, string after)
    {
        var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
        _old = Number(before, numbers);
        _new = Number(after, numbers);
        (_oldCounts, _newCounts, _newPlaces) = (new int[numbers.Count], new int[numbers.Count], new int[numbers.Count]);
    }

    /// <summary>The changes in order. Both texts have "\n" between their lines.</summary>
    public static List<LineChange> Compare(string before, string after)
    {
        if (string.Equals(before, after, StringComparison.Ordinal)) return [];
        var diff = new LineDiff(before, after);
        diff.Compare(0, diff._old.Length, 0, diff._new.Length);
        return diff._changes;
    }

    /// <summary>Where lines are in a text, with the line breaks that go when they do.</summary>
    public static (int Start, int Length) RangeOf(string text, int line, int count)
    {
        var lines = text.AsSpan().Count('\n') + 1;
        // The last lines have the break before them, not after.
        var isLast = line + count == lines && line > 0;
        var start = isLast ? (line == lines ? text.Length : StartOf(text, line) - 1) : StartOf(text, line);
        var end = isLast || line + count == lines ? text.Length : StartOf(text, line + count);
        return (start, end - start);
    }

    private static int StartOf(string text, int line)
    {
        var start = 0;
        for (; line > 0; line--) start = text.IndexOf('\n', start) + 1;
        return start;
    }

    /// <summary>Equal lines get equal numbers.</summary>
    private static int[] Number(string text, Dictionary<string, int> numbers)
    {
        var known = numbers.GetAlternateLookup<ReadOnlySpan<char>>();
        var lines = new int[text.AsSpan().Count('\n') + 1];
        var at = 0;
        foreach (var range in text.AsSpan().Split('\n'))
        {
            ref var number = ref CollectionsMarshal.GetValueRefOrAddDefault(known, text.AsSpan(range), out var isKnown);
            if (!isKnown) number = numbers.Count - 1;
            lines[at++] = number;
        }

        return lines;
    }

    private void Compare(int oldStart, int oldEnd, int newStart, int newEnd)
    {
        while (oldStart < oldEnd && newStart < newEnd && _old[oldStart] == _new[newStart]) (oldStart, newStart) = (oldStart + 1, newStart + 1);
        while (oldStart < oldEnd && newStart < newEnd && _old[oldEnd - 1] == _new[newEnd - 1]) (oldEnd, newEnd) = (oldEnd - 1, newEnd - 1);
        if (oldStart == oldEnd || newStart == newEnd)
        {
            Add(oldStart, oldEnd, newStart, newEnd);
            return;
        }

        var held = HeldLines(oldStart, oldEnd, newStart, newEnd);
        if (held.Count == 0)
        {
            CompareClosely(oldStart, oldEnd, newStart, newEnd);
            return;
        }

        foreach (var (old, @new) in held)
        {
            Compare(oldStart, old, newStart, @new);
            (oldStart, newStart) = (old + 1, @new + 1);
        }

        Compare(oldStart, oldEnd, newStart, newEnd);
    }

    /// <summary>The lines that are once in both parts, as many of them as are in the same order.</summary>
    private List<(int Old, int New)> HeldLines(int oldStart, int oldEnd, int newStart, int newEnd)
    {
        for (var line = oldStart; line < oldEnd; line++) _oldCounts[_old[line]]++;
        for (var line = newStart; line < newEnd; line++)
        {
            _newCounts[_new[line]]++;
            _newPlaces[_new[line]] = line;
        }

        var pairs = new List<(int Old, int New)>();
        for (var line = oldStart; line < oldEnd; line++)
            if (_oldCounts[_old[line]] == 1 && _newCounts[_old[line]] == 1) pairs.Add((line, _newPlaces[_old[line]]));
        for (var line = oldStart; line < oldEnd; line++) _oldCounts[_old[line]] = 0;
        for (var line = newStart; line < newEnd; line++) _newCounts[_new[line]] = 0;
        return LongestInOrder(pairs);
    }

    private static List<(int Old, int New)> LongestInOrder(List<(int Old, int New)> pairs)
    {
        // The pair each length of a run ends with at best, and the pair before each.
        var ends = new List<int>();
        var before = new int[pairs.Count];
        for (var index = 0; index < pairs.Count; index++)
        {
            var (low, high) = (0, ends.Count);
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (pairs[ends[middle]].New < pairs[index].New) low = middle + 1;
                else high = middle;
            }

            before[index] = low > 0 ? ends[low - 1] : -1;
            if (low == ends.Count) ends.Add(index);
            else ends[low] = index;
        }

        var longest = new List<(int, int)>(ends.Count);
        for (var index = ends.Count > 0 ? ends[^1] : -1; index >= 0; index = before[index]) longest.Add(pairs[index]);
        longest.Reverse();
        return longest;
    }

    /// <summary>
    /// The fewest lines taken out and put in. After each step it is known how far each diagonal (old line less new line)
    /// can be followed; the way there is found by going the steps back.
    /// </summary>
    private void CompareClosely(int oldStart, int oldEnd, int newStart, int newEnd)
    {
        var (olds, news) = (oldEnd - oldStart, newEnd - newStart);
        var steps = Math.Min(MostSteps, olds + news);
        var reached = new int[2 * steps + 3];
        var middle = steps + 1;
        var trace = new List<int[]>();
        for (var step = 0; step <= steps; step++)
        {
            // Only these are read on the way back.
            trace.Add(reached[(middle - step - 1)..(middle + step + 2)]);
            for (var diagonal = -step; diagonal <= step; diagonal += 2)
            {
                var old = diagonal == -step || diagonal != step && reached[middle + diagonal - 1] < reached[middle + diagonal + 1]
                    ? reached[middle + diagonal + 1] : reached[middle + diagonal - 1] + 1;
                while (old < olds && old - diagonal < news && _old[oldStart + old] == _new[newStart + old - diagonal]) old++;
                reached[middle + diagonal] = old;
                if (old != olds || old - diagonal != news) continue;
                AddBackwards(trace, oldStart, olds, newStart, news);
                return;
            }
        }

        Add(oldStart, oldEnd, newStart, newEnd);
    }

    private void AddBackwards(List<int[]> trace, int oldStart, int old, int newStart, int @new)
    {
        var found = new List<LineChange>();
        for (var step = trace.Count - 1; step > 0; step--)
        {
            var reached = trace[step];
            var diagonal = old - @new;
            var isPutIn = diagonal == -step || diagonal != step && reached[step + diagonal] < reached[step + diagonal + 2];
            var from = isPutIn ? reached[step + diagonal + 2] : reached[step + diagonal];
            var fromNew = from - (isPutIn ? diagonal + 1 : diagonal - 1);
            found.Add(isPutIn ? new LineChange(oldStart + from, 0, newStart + fromNew, 1) : new LineChange(oldStart + from, 1, newStart + fromNew, 0));
            (old, @new) = (from, fromNew);
        }

        for (var index = found.Count - 1; index >= 0; index--) Add(found[index].OldStart, found[index].OldEnd, found[index].NewStart, found[index].NewEnd);
    }

    private void Add(int oldStart, int oldEnd, int newStart, int newEnd)
    {
        if (oldStart == oldEnd && newStart == newEnd) return;
        if (_changes.Count > 0 && _changes[^1] is var last && last.OldEnd == oldStart && last.NewEnd == newStart)
            _changes[^1] = new LineChange(last.OldStart, oldEnd - last.OldStart, last.NewStart, newEnd - last.NewStart);
        else _changes.Add(new LineChange(oldStart, oldEnd - oldStart, newStart, newEnd - newStart));
    }
}
