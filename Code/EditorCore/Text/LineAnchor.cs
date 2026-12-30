// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.EditorCore.Text;

/// <summary>Keeps a line that something was said about, such as a bookmark, through the edits of its text.</summary>
public static class LineAnchor
{
    /// <summary>Which line it is after an edit.</summary>
    /// <param name="buffer">The text as it is after the edit.</param>
    /// <param name="linesBefore">How many lines the text had before it.</param>
    public static int Follow(EditorBuffer buffer, TextChange change, int linesBefore, int line)
    {
        var (first, last) = (buffer.LineAt(change.Start), buffer.LineAt(change.Start + change.Inserted));
        var difference = buffer.LineCount - linesBefore;
        var lastBefore = last - difference;
        if (line < first) return line;
        if (line > lastBefore) return line + difference;
        if (line > first) return line == lastBefore ? last : Math.Min(line, last);
        // What is put in before the text of the line moves the text.
        return first == lastBefore && change.Removed == 0 && IsBlankBefore(buffer, change.Start) ? last : line;
    }

    private static bool IsBlankBefore(EditorBuffer buffer, int offset)
    {
        for (var at = buffer.LineStart(buffer.LineAt(offset)); at < offset; at++)
            if (buffer[at] is not (' ' or '\t')) return false;
        return true;
    }
}
