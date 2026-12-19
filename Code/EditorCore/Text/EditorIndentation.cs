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

    public static int LeadingCharactersToRemove(ReadOnlySpan<byte> leadingWhitespace, int indentationWidth)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(indentationWidth);
        if (leadingWhitespace.IsEmpty) return 0;
        if (leadingWhitespace[0] == (byte)'\t') return 1;

        var spaces = 0;
        while (spaces < leadingWhitespace.Length && leadingWhitespace[spaces] == (byte)' ') spaces++;
        return Math.Min(spaces, indentationWidth);
    }
}
