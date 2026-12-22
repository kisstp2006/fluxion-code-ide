// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Runtime.InteropServices;
using Fluxion.Code.EditorCore.Text;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.RendererCore.EditorView;

public readonly record struct SourceClassification(int Start, int Length, string Name);

/// <summary>A coloured run of a document, in UTF-16 offsets. A list of them is in order and does not overlap.</summary>
internal readonly record struct InkRange(int Start, int End, byte Ink)
{
    public static void Read(IEnumerable<SourceClassification> classifications, int textLength, List<InkRange> into)
    {
        into.Clear();
        var end = 0;
        foreach (var item in classifications.OrderBy(item => item.Start))
        {
            var ink = InkFor(item.Name);
            if (ink == 0 || item.Start < end || item.Length <= 0 || item.Start > textLength - item.Length) continue;
            end = item.Start + item.Length;
            into.Add(new InkRange(item.Start, end, ink));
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

    private static byte InkFor(string name) => (byte)(name switch
    {
        "keyword" or "control keyword" or "preprocessor keyword" => Inks.Accent,
        "comment" or "xml doc comment - text" => Inks.DimText,
        "string" or "string - verbatim" or "string - escape character" => Inks.Good,
        "number" or "class name" or "struct name" or "interface name" or "enum name" => Inks.Warning,
        _ => 0,
    });
}
