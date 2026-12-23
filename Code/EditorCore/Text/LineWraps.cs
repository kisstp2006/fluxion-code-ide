// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Globalization;
using System.Runtime.InteropServices;

namespace Fluxion.Code.EditorCore.Text;

/// <summary>
/// Where lines that are too long for a row go on in the next one. All widths are in columns, the room of one letter of the
/// code. After an edit only the lines it was in are read again.
/// </summary>
public sealed class LineWraps(EditorBuffer buffer)
{
    /// <summary>The most of a row an indentation may take. A deeper one is not kept, or little of the line would find room beside it.</summary>
    private const float MostIndentation = 0.5f;
    /// <summary>A row breaks at a mark rather than at a space that would leave more than this of it empty.</summary>
    private const float LeastFilled = 0.5f;
    /// <summary>From here on are the letters of languages that write no spaces.</summary>
    private const char FirstWide = '\u2E80';

    /// <summary>A line of several rows: where each but the first starts, from the line's start, and how far in they are.</summary>
    private readonly record struct Wrapped(int Line, int[] Breaks, float Indent);

    private readonly List<Wrapped> _lines = [];
    private readonly List<Wrapped> _found = [];
    private readonly List<int> _breaks = [];
    private char[] _characters = [];
    private Func<ReadOnlySpan<char>, float> _columnsOf = static _ => 1;
    private float _columns;
    private int _tabWidth = 1;
    private int _lineCount;
    /// <summary>The lines that changed since they were read.</summary>
    private (int First, int Last)? _changed;
    private bool _rowsChanged;

    /// <summary>What is drawn between the letters, and takes room from them.</summary>
    public Insets? Insets { get; set; }

    /// <summary>How many lines have several rows.</summary>
    public int Count => _lines.Count;

    public (int Line, int Rows) this[int index] => (_lines[index].Line, _lines[index].Breaks.Length + 1);

    /// <summary>Wraps all lines anew.</summary>
    /// <param name="columns">How many a row has room for; nought wraps none.</param>
    /// <param name="columnsOf">How many a letter takes that is not a plain one.</param>
    public void Wrap(float columns, int tabWidth, Func<ReadOnlySpan<char>, float> columnsOf)
    {
        (_columns, _tabWidth, _columnsOf) = (columns, Math.Max(1, tabWidth), columnsOf);
        (_lineCount, _changed, _rowsChanged) = (buffer.LineCount, null, true);
        _lines.Clear();
        if (columns <= 0) return;
        for (var line = 0; line < _lineCount; line++) Read(line, _lines);
    }

    public void Follow(TextChange change)
    {
        var difference = buffer.LineCount - _lineCount;
        _lineCount = buffer.LineCount;
        if (_columns <= 0) return;
        var first = buffer.LineAt(change.Start);
        var last = buffer.LineAt(change.Start + change.Inserted);
        if (difference != 0)
        {
            var from = IndexOf(first);
            _lines.RemoveRange(from, IndexOf(last - difference + 1) - from);
            foreach (ref var line in CollectionsMarshal.AsSpan(_lines)[from..]) line = line with { Line = line.Line + difference };
            _rowsChanged = true;
        }

        if (_changed is var (earlier, later)) (first, last) = (Math.Min(first, earlier), Math.Max(last, later > last - difference ? later + difference : last));
        _changed = (first, last);
    }

    /// <summary>Has lines read again, because what is drawn between their letters came or went.</summary>
    public void Reread(int first, int last)
    {
        if (_columns > 0) _changed = _changed is var (earlier, later) ? (Math.Min(first, earlier), Math.Max(last, later)) : (first, last);
    }

    /// <summary>Reads what changed. Returns whether any line has another number of rows than at the last call.</summary>
    public bool Update()
    {
        if (_changed is var (first, last))
        {
            _changed = null;
            _found.Clear();
            for (var line = first; line <= last; line++) Read(line, _found);
            var from = IndexOf(first);
            var count = IndexOf(last + 1) - from;
            _rowsChanged |= !HasSameRows(CollectionsMarshal.AsSpan(_lines).Slice(from, count), CollectionsMarshal.AsSpan(_found));
            if (count == _found.Count) CollectionsMarshal.AsSpan(_found).CopyTo(CollectionsMarshal.AsSpan(_lines)[from..]);
            else
            {
                _lines.RemoveRange(from, count);
                _lines.InsertRange(from, _found);
            }
        }

        var changed = _rowsChanged;
        _rowsChanged = false;
        return changed;
    }

    private static bool HasSameRows(ReadOnlySpan<Wrapped> before, ReadOnlySpan<Wrapped> now)
    {
        if (before.Length != now.Length) return false;
        for (var index = 0; index < now.Length; index++)
            if (before[index].Line != now[index].Line || before[index].Breaks.Length != now[index].Breaks.Length) return false;
        return true;
    }

    public int RowsOf(int line) => Find(line) is { } wrapped ? wrapped.Breaks.Length + 1 : 1;

    /// <summary>The piece of a line in one of its rows, and how far in that starts.</summary>
    public (int Start, int End, float Indent) PartOf(int line, int part)
    {
        var (start, end) = (buffer.LineStart(line), buffer.LineEnd(line));
        if (Find(line) is not { } wrapped) return (start, end, 0);
        // While the text is newer than its rows, none reaches past it.
        return (part == 0 ? start : Math.Min(end, start + wrapped.Breaks[part - 1]), part < wrapped.Breaks.Length ? Math.Min(end, start + wrapped.Breaks[part]) : end, part == 0 ? 0 : wrapped.Indent);
    }

    /// <summary>Which of its line's rows a place is in. Where one ends and the next starts, it is in the next.</summary>
    public int PartAt(int line, int offset)
    {
        if (Find(line) is not { } wrapped) return 0;
        var found = Array.BinarySearch(wrapped.Breaks, offset - buffer.LineStart(line));
        return found >= 0 ? found + 1 : ~found;
    }

    private Wrapped? Find(int line) => IndexOf(line) is var index && index < _lines.Count && _lines[index].Line == line ? _lines[index] : null;

    /// <summary>The first wrapped line that is this one or below it.</summary>
    private int IndexOf(int line)
    {
        var (low, high) = (0, _lines.Count);
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (_lines[middle].Line < line) low = middle + 1;
            else high = middle;
        }

        return low;
    }

    private void Read(int line, List<Wrapped> into)
    {
        var start = buffer.LineStart(line);
        var length = buffer.LineEnd(line) - start;
        if (_characters.Length < length) _characters = new char[Math.Max(length, _characters.Length * 2)];
        var text = _characters.AsSpan(0, length);
        buffer.CopyTo(start, text);
        var inset = Insets?.FirstFrom(start) ?? 0;
        var hasInsets = inset < (Insets?.Count ?? 0) && Insets![inset].Offset < start + length;
        // Most lines are plain and short, and need no closer look.
        if (length <= _columns && !hasInsets && !text.ContainsAnyExceptInRange(' ', '~')) return;

        _breaks.Clear();
        var indent = IndentationOf(text);
        var (x, left, rowStart, space, spaceX, mark) = (0f, 0f, 0, 0, 0f, 0);
        for (var at = 0; at < length;)
        {
            if (hasInsets && inset < Insets!.Count && Insets[inset].Offset == start + at) x += Insets[inset++].Columns;
            var next = at + LetterLength(text[at..]);
            var isSpace = text[at] is ' ' or '\t';
            var right = text[at] == '\t' ? NextStop(x) : x + (text[at] < '\x7F' ? 1 : _columnsOf(text[at..next]));
            // Spaces that find no room hang over: no row starts with them.
            if (right > _columns && at > rowStart && !isSpace)
            {
                var isFilled = spaceX - left >= (_columns - left) * LeastFilled;
                at = space > rowStart && (isFilled || mark <= rowStart) ? space : mark > rowStart ? mark : at;
                _breaks.Add(rowStart = at);
                x = left = indent;
                if (hasInsets) inset = Insets!.FirstFrom(start + at);
                continue;
            }

            (at, x) = (next, right);
            if (isSpace) (space, spaceX) = (at, x);
            else if (text[at - 1] >= FirstWide || IsMark(text[at - 1]) && (at == length || !IsMark(text[at]))) mark = at;
        }

        if (_breaks.Count > 0) into.Add(new Wrapped(line, [.. _breaks], indent));
    }

    private float IndentationOf(ReadOnlySpan<char> text)
    {
        var x = 0f;
        foreach (var letter in text)
        {
            if (letter is not (' ' or '\t')) break;
            x = letter == '\t' ? NextStop(x) : x + 1;
        }

        return x > _columns * MostIndentation ? 0 : x;
    }

    private float NextStop(float x) => (MathF.Floor(x / _tabWidth) + 1) * _tabWidth;

    private static bool IsMark(char letter) => letter != '_' && (char.IsPunctuation(letter) || char.IsSymbol(letter));

    /// <summary>How many characters the first letter has. Plain ones that nothing is written over have one.</summary>
    private static int LetterLength(ReadOnlySpan<char> text) =>
        text[0] < '\x7F' && (text.Length == 1 || text[1] < '\u0300') ? 1 : StringInfo.GetNextTextElementLength(text);
}
