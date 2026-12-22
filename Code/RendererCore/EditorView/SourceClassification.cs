// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Runtime.InteropServices;
using Fluxion.Code.EditorCore.Text;

namespace Fluxion.Code.RendererCore.EditorView;

public enum MarkKind : byte { Info = 1, Warning, Error }

/// <summary>A run that is underlined, in UTF-16 offsets.</summary>
public readonly record struct CodeMark(int Start, int Length, MarkKind Kind);

/// <summary>A run of a document and the place of its colour. A list of them is in order and does not overlap.</summary>
internal readonly record struct InkRange(int Start, int End, byte Ink)
{
    /// <summary>Reads runs in order. One that starts inside the run before it, or has no ink, is left out.</summary>
    public static void Read(IEnumerable<InkRange> ranges, int textLength, List<InkRange> into)
    {
        into.Clear();
        var end = 0;
        foreach (var range in ranges.OrderBy(range => range.Start))
        {
            if (range.Ink == 0 || range.Start < end || range.End <= range.Start || range.End > textLength) continue;
            end = range.End;
            into.Add(range);
        }
    }

    /// <summary>Moves the runs with an edit, so the text keeps its colours until new ones are read.</summary>
    public static void Follow(List<InkRange> ranges, TextChange change, bool extendsWord)
    {
        var removedEnd = change.Start + change.Removed;
        var difference = change.Inserted - change.Removed;
        // A word goes on in its colour where it is typed on.
        var first = FirstEndingAfter(ranges, extendsWord ? change.Start - 1 : change.Start);
        var kept = first;
        for (var index = first; index < ranges.Count; index++)
        {
            var range = ranges[index];
            var start = range.Start < change.Start ? range.Start : Math.Max(range.Start, removedEnd) + difference;
            var end = range.End < removedEnd ? change.Start : range.End + difference;
            if (range.Start >= change.Start && range.End <= removedEnd) continue;
            if (end > start) ranges[kept++] = new InkRange(start, end, range.Ink);
        }

        CollectionsMarshal.SetCount(ranges, kept);
    }

    public static int FirstEndingAfter(List<InkRange> ranges, int offset)
    {
        var low = 0;
        var high = ranges.Count;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (ranges[middle].End <= offset) low = middle + 1;
            else high = middle;
        }

        return low;
    }
}
