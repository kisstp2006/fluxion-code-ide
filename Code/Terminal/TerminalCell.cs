// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;

namespace Fluxion.Code.Terminal;

[Flags]
public enum CellStyle : byte
{
    None = 0, Bold = 1, Dim = 2, Italic = 4, Underline = 8, Inverse = 16, Hidden = 32, Struck = 64,
    /// <summary>The second half of a character two cells wide.</summary>
    Tail = 128,
}

/// <summary>A colour of a cell: the terminal's own, one of the 256 of the palette, or any.</summary>
public readonly record struct CellColor
{
    private const int Exact = 1 << 24;
    private readonly int _value;

    private CellColor(int value) => _value = value;

    public static CellColor Default => default;
    public static CellColor Indexed(int index) => new((index & 0xFF) + 1);
    public static CellColor Rgb(int red, int green, int blue) => new(Exact | (red & 0xFF) << 16 | (green & 0xFF) << 8 | blue & 0xFF);

    public bool IsDefault => _value == 0;
    /// <summary>Its place in the palette, or null for one that is not from there.</summary>
    public int? Index => _value is > 0 and < Exact ? _value - 1 : null;
    public (byte Red, byte Green, byte Blue) Parts => ((byte)(_value >> 16), (byte)(_value >> 8), (byte)_value);
}

public record struct TerminalCell(Rune Character, CellColor Ink, CellColor Ground, CellStyle Style)
{
    /// <summary>Whether it was written to. An empty one is no blank of the text.</summary>
    public readonly bool IsEmpty => Character.Value == 0;
}

/// <summary>A row of cells.</summary>
public sealed class TerminalRow(int columns)
{
    public TerminalCell[] Cells = new TerminalCell[columns];
    /// <summary>Whether the next row goes on with the same line.</summary>
    public bool IsWrapped;

    internal void Clear(int columns, CellColor ground)
    {
        if (Cells.Length != columns) Cells = new TerminalCell[columns];
        Array.Fill(Cells, new TerminalCell(default, default, ground, CellStyle.None));
        IsWrapped = false;
    }

    internal void Widen(int columns)
    {
        if (Cells.Length != columns) Array.Resize(ref Cells, columns);
    }
}

public static class CharacterWidth
{
    /// <summary>The characters that take two cells: East Asian ones and pictures.</summary>
    private static readonly (int First, int Last)[] Wide =
    [
        (0x1100, 0x115F), (0x231A, 0x231B), (0x2329, 0x232A), (0x23E9, 0x23EC), (0x23F0, 0x23F0), (0x23F3, 0x23F3), (0x25FD, 0x25FE), (0x2614, 0x2615),
        (0x2648, 0x2653), (0x267F, 0x267F), (0x2693, 0x2693), (0x26A1, 0x26A1), (0x26AA, 0x26AB), (0x26BD, 0x26BE), (0x26C4, 0x26C5), (0x26CE, 0x26CE),
        (0x26D4, 0x26D4), (0x26EA, 0x26EA), (0x26F2, 0x26F3), (0x26F5, 0x26F5), (0x26FA, 0x26FA), (0x26FD, 0x26FD), (0x2705, 0x2705), (0x270A, 0x270B),
        (0x2728, 0x2728), (0x274C, 0x274C), (0x274E, 0x274E), (0x2753, 0x2755), (0x2757, 0x2757), (0x2795, 0x2797), (0x27B0, 0x27B0), (0x27BF, 0x27BF),
        (0x2B1B, 0x2B1C), (0x2B50, 0x2B50), (0x2B55, 0x2B55), (0x2E80, 0x303E), (0x3041, 0x33FF), (0x3400, 0x4DBF), (0x4E00, 0xA4CF), (0xA960, 0xA97F),
        (0xAC00, 0xD7A3), (0xF900, 0xFAFF), (0xFE10, 0xFE19), (0xFE30, 0xFE6F), (0xFF00, 0xFF60), (0xFFE0, 0xFFE6), (0x1F004, 0x1F004), (0x1F0CF, 0x1F0CF),
        (0x1F18E, 0x1F18E), (0x1F191, 0x1F19A), (0x1F200, 0x1F320), (0x1F32D, 0x1F335), (0x1F337, 0x1F37C), (0x1F37E, 0x1F393), (0x1F3A0, 0x1F3CA),
        (0x1F3CF, 0x1F3D3), (0x1F3E0, 0x1F3F0), (0x1F3F4, 0x1F3F4), (0x1F3F8, 0x1F43E), (0x1F440, 0x1F440), (0x1F442, 0x1F4FC), (0x1F4FF, 0x1F53D),
        (0x1F54B, 0x1F54E), (0x1F550, 0x1F567), (0x1F57A, 0x1F57A), (0x1F595, 0x1F596), (0x1F5A4, 0x1F5A4), (0x1F5FB, 0x1F64F), (0x1F680, 0x1F6C5),
        (0x1F6CC, 0x1F6CC), (0x1F6D0, 0x1F6D2), (0x1F6D5, 0x1F6D7), (0x1F6DC, 0x1F6DF), (0x1F6EB, 0x1F6EC), (0x1F6F4, 0x1F6FC), (0x1F7E0, 0x1F7EB),
        (0x1F90C, 0x1F93A), (0x1F93C, 0x1F945), (0x1F947, 0x1F9FF), (0x1FA70, 0x1FAFF), (0x20000, 0x3FFFD),
    ];

    /// <summary>How many cells a character takes: none for one that joins the one before it.</summary>
    public static int Of(Rune character)
    {
        var value = character.Value;
        if (value < 0x300) return 1;
        if (Rune.GetUnicodeCategory(character) is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.EnclosingMark
            or System.Globalization.UnicodeCategory.Format) return 0;
        var (low, high) = (0, Wide.Length - 1);
        while (low <= high)
        {
            var middle = (low + high) / 2;
            if (value < Wide[middle].First) high = middle - 1;
            else if (value > Wide[middle].Last) low = middle + 1;
            else return 2;
        }

        return 1;
    }
}
