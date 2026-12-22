// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.EditorCore.Text;

public static class EditorIndentation
{
    public static int SpacesToNextStop(int column, int indentationWidth)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(column);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(indentationWidth);
        return indentationWidth - column % indentationWidth;
    }

    public static int LeadingCharactersToRemove(ReadOnlySpan<char> line, int indentationWidth)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(indentationWidth);
        if (line.StartsWith('\t')) return 1;
        var spaces = line.IndexOfAnyExcept(' ');
        return Math.Min(spaces < 0 ? line.Length : spaces, indentationWidth);
    }
}
