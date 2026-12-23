// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.EditorCore.Text;

/// <summary>The lines that name the blocks around a line, by how far in the lines start: in any language, and without a compiler.</summary>
public static class BlockHeaders
{
    private const string Openers = "([{", Closers = ")]}", Remarks = "#/*";
    /// <summary>What a line ends with that has no block below it.</summary>
    private const string Ends = ",;([{}";

    /// <summary>Reads the headers of the blocks a line is in, the outermost first. The brace that ends a block is in it.</summary>
    public static void Read(LineDepths depths, int line, List<int> into)
    {
        into.Clear();
        var from = line;
        while (from < depths.Count && !depths.IsWritten(from)) from++;
        if (from == depths.Count) return;
        // Only a line that is less deep than this can be a header.
        var limit = depths.DepthOf(from) + (Openers.Contains(depths.FirstOf(from)) || Closers.Contains(depths.FirstOf(from)) ? 1 : 0);
        for (var at = line - 1; at >= 0 && limit > 0; at--)
        {
            if (!depths.IsWritten(at) || depths.DepthOf(at) is var depth && depth >= limit || Remarks.Contains(depths.FirstOf(at))) continue;
            if (HasWords(depths.Buffer, at))
            {
                into.Add(at);
                limit = depth;
            }
            else if (Openers.Contains(depths.FirstOf(at))) limit = IsNamedAbove(depths, at) ? depth + 1 : depth;
        }

        into.Reverse();
    }

    /// <summary>Whether a brace on a line of its own belongs to the line above it, and is not an item of a list.</summary>
    private static bool IsNamedAbove(LineDepths depths, int brace)
    {
        var above = brace - 1;
        while (above >= 0 && !depths.IsWritten(above)) above--;
        if (above < 0 || depths.DepthOf(above) < depths.DepthOf(brace)) return false;
        return depths.DepthOf(above) > depths.DepthOf(brace) || !Ends.Contains(LastOf(depths.Buffer, above));
    }

    private static bool HasWords(EditorBuffer buffer, int line)
    {
        for (var at = buffer.LineStart(line); at < buffer.LineEnd(line); at++)
            if (char.IsLetterOrDigit(buffer[at])) return true;
        return false;
    }

    private static char LastOf(EditorBuffer buffer, int line)
    {
        var at = buffer.LineEnd(line) - 1;
        while (buffer[at] is ' ' or '\t') at--;
        return buffer[at];
    }
}
