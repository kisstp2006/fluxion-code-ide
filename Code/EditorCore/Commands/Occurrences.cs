// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Text;

namespace Fluxion.Code.EditorCore.Commands;

/// <summary>A caret at each place that has the same text.</summary>
internal static class Occurrences
{
    private const int MostCarets = 10_000;

    /// <summary>Selects the word at the caret, and from then on the next place with the same text too.</summary>
    public static bool SelectNext(EditorBuffer buffer)
    {
        if (!buffer.HasSelection) return SelectWord(buffer);
        CaretRange[] known = [buffer.MainCaret, .. buffer.OtherCarets];
        var text = buffer.Text;
        var wanted = text[known[0].Start..known[0].End];
        // Around the whole text once.
        for (var from = known[0].End; ; from++)
        {
            var at = from > text.Length ? -1 : text.IndexOf(wanted, from, StringComparison.Ordinal);
            if (at < 0) at = text.IndexOf(wanted, StringComparison.Ordinal);
            if (at == known[0].Start) return false;
            from = at;
            if (Array.Exists(known, caret => caret.Start < at + wanted.Length && caret.End > at)) continue;
            buffer.SetCarets(new CaretRange(at, at + wanted.Length), known);
            return true;
        }
    }

    public static bool SelectAll(EditorBuffer buffer)
    {
        if (!buffer.HasSelection && !SelectWord(buffer)) return false;
        var text = buffer.Text;
        var main = buffer.MainCaret;
        var wanted = text[main.Start..main.End];
        var found = new List<CaretRange>();
        for (var at = text.IndexOf(wanted, StringComparison.Ordinal); at >= 0 && found.Count < MostCarets; at = text.IndexOf(wanted, at + wanted.Length, StringComparison.Ordinal))
            if (at >= main.End || at + wanted.Length <= main.Start) found.Add(new CaretRange(at, at + wanted.Length));
        buffer.SetCarets(main, found);
        return true;
    }

    private static bool SelectWord(EditorBuffer buffer)
    {
        var (start, end) = buffer.WordAt(buffer.Caret);
        if (start == end) return false;
        buffer.Select(start, end);
        return true;
    }
}
