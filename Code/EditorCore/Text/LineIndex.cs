// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Runtime.InteropServices;

namespace Fluxion.Code.EditorCore.Text;

/// <summary>Where each line starts, kept as the text changes.</summary>
internal sealed class LineIndex
{
    private readonly List<int> _starts = [0];

    public LineIndex(ReadOnlySpan<char> text) => Reset(text);

    public int Count => _starts.Count;

    public int StartOf(int line) => _starts[line];

    public int LineAt(int offset) => FirstAfter(offset) - 1;

    public void Reset(ReadOnlySpan<char> text)
    {
        _starts.Clear();
        _starts.Add(0);
        AddStarts(text, 0, _starts);
    }

    public void Replace(int start, int removedLength, ReadOnlySpan<char> inserted)
    {
        var first = FirstAfter(start);
        var end = FirstAfter(start + removedLength);
        _starts.RemoveRange(first, end - first);
        if (inserted.Contains('\n'))
        {
            var added = new List<int>();
            AddStarts(inserted, start, added);
            _starts.InsertRange(first, added);
            first += added.Count;
        }

        var difference = inserted.Length - removedLength;
        foreach (ref var line in CollectionsMarshal.AsSpan(_starts)[first..]) line += difference;
    }

    public int LongestLine(int textLength)
    {
        var longest = 0;
        var starts = CollectionsMarshal.AsSpan(_starts);
        for (var line = 1; line < starts.Length; line++) longest = Math.Max(longest, starts[line] - starts[line - 1] - 1);
        return Math.Max(longest, textLength - starts[^1]);
    }

    private int FirstAfter(int offset)
    {
        var found = _starts.BinarySearch(offset);
        return found >= 0 ? found + 1 : ~found;
    }

    private static void AddStarts(ReadOnlySpan<char> text, int offset, List<int> starts)
    {
        for (var from = 0; text[from..].IndexOf('\n') is >= 0 and var next;)
        {
            from += next + 1;
            starts.Add(offset + from);
        }
    }
}
