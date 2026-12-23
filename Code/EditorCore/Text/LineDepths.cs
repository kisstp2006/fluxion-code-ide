// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Runtime.InteropServices;

namespace Fluxion.Code.EditorCore.Text;

/// <summary>
/// How far in each line starts, and with which letter. It is kept through edits, so that looking for the blocks around a
/// line in each frame need not read the text above it.
/// </summary>
public sealed class LineDepths
{
    private const int NotWritten = -1;

    private readonly record struct Entry(int Depth, char First);

    private readonly EditorBuffer _buffer;
    private readonly int _tabWidth;
    private readonly List<Entry> _lines = [];

    public LineDepths(EditorBuffer buffer, int tabWidth)
    {
        (_buffer, _tabWidth) = (buffer, Math.Max(1, tabWidth));
        CollectionsMarshal.SetCount(_lines, buffer.LineCount);
        Read(0, buffer.LineCount - 1);
    }

    public EditorBuffer Buffer => _buffer;
    public int Count => _lines.Count;

    /// <summary>Whether a line has more than spaces.</summary>
    public bool IsWritten(int line) => _lines[line].Depth != NotWritten;

    /// <summary>The column a written line's text starts in.</summary>
    public int DepthOf(int line) => _lines[line].Depth;

    public char FirstOf(int line) => _lines[line].First;

    public void Follow(TextChange change)
    {
        var first = _buffer.LineAt(change.Start);
        LineList.Resize(_lines, first, _buffer.LineCount - _lines.Count);
        Read(first, _buffer.LineAt(change.Start + change.Inserted));
    }

    private void Read(int first, int last)
    {
        for (var line = first; line <= last; line++) _lines[line] = Read(line);
    }

    private Entry Read(int line)
    {
        var column = 0;
        var end = _buffer.LineEnd(line);
        for (var at = _buffer.LineStart(line); at < end; at++)
        {
            var letter = _buffer[at];
            if (letter == ' ') column++;
            else if (letter == '\t') column += _tabWidth - column % _tabWidth;
            else return new Entry(column, letter);
        }

        return new Entry(NotWritten, '\0');
    }
}
