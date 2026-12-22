// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;

namespace Fluxion.Code.Terminal;

/// <summary>Which presses of the mouse a program asked to be told of.</summary>
public enum MouseReports { None, Presses, Drags, Moves }

/// <summary>
/// The cells a program's output makes, and the rows that went off their top. One thread writes while another draws:
/// both hold <see cref="Gate"/> while they do. <see cref="TerminalReader"/> takes the output apart and calls the rest.
/// </summary>
public sealed class TerminalScreen
{
    public const int LeastColumns = 2, LeastRows = 1;
    private const int TabWidth = 8;
    private readonly TerminalRow[] _history;
    private readonly TerminalReader _reader;
    private int _historyStart, _historyCount;
    private TerminalRow[] _rows;
    /// <summary>The usual rows while a program shows a screen of its own.</summary>
    private TerminalRow[]? _usualRows;
    private int _top, _bottom;
    private bool _wrapsNext;
    private (int Column, int Row, TerminalCell Pen, bool DrawsLines) _saved, _usualSaved;
    private TerminalCell _pen;
    private bool _drawsLines;

    public TerminalScreen(int columns, int rows, int history = 5000)
    {
        (Columns, Rows) = (columns, rows);
        _history = new TerminalRow[history];
        _rows = MakeRows();
        _bottom = rows - 1;
        _reader = new TerminalReader(this);
    }

    public Lock Gate { get; } = new();
    public int Columns { get; private set; }
    public int Rows { get; private set; }
    public int Column { get; private set; }
    public int Row { get; private set; }
    public int HistoryCount => _historyCount;
    /// <summary>How many rows were let go of from the history's top, so that a row keeps its number: this and its index.</summary>
    public long Dropped { get; private set; }
    public string Title { get; internal set; } = string.Empty;
    public bool IsCaretShown { get; internal set; } = true;
    public bool HasOwnScreen => _usualRows is not null;
    /// <summary>Whether the arrow keys are sent the way full-screen programs ask for them.</summary>
    public bool SendsApplicationKeys { get; internal set; }
    public bool BracketsPastes { get; internal set; }
    public MouseReports Mouse { get; internal set; }
    internal bool Wraps { get; set; } = true;
    internal ref TerminalCell Pen => ref _pen;

    /// <summary>What a program asked the terminal, answered as if it was typed.</summary>
    public Action<string>? Answer { get; set; }

    /// <summary>A row from the history's first to the screen's last.</summary>
    public TerminalRow RowAt(int index) => index < _historyCount ? _history[(_historyStart + index) % _history.Length] : _rows[index - _historyCount];

    public void Write(ReadOnlySpan<byte> output) => _reader.Read(output);

    public void Resize(int columns, int rows)
    {
        (columns, rows) = (Math.Max(columns, LeastColumns), Math.Max(rows, LeastRows));
        if (columns == Columns && rows == Rows) return;
        // What is above the caret goes to the history where there is no more room for it.
        while (_usualRows is null && Row >= rows)
        {
            ScrollRows(0, Rows - 1, 1);
            Row--;
        }

        Columns = columns;
        _rows = Fit(_rows);
        if (_usualRows is not null) _usualRows = Fit(_usualRows);
        for (var index = 0; index < _historyCount; index++) RowAt(index).Widen(columns);
        (Rows, _top, _bottom) = (rows, 0, rows - 1);
        MoveTo(Column, Row);

        TerminalRow[] Fit(TerminalRow[] old)
        {
            var fitted = new TerminalRow[rows];
            for (var index = 0; index < rows; index++)
            {
                fitted[index] = index < old.Length ? old[index] : new TerminalRow(columns);
                fitted[index].Widen(columns);
            }

            return fitted;
        }
    }

    private TerminalRow[] MakeRows()
    {
        var rows = new TerminalRow[Rows];
        for (var index = 0; index < rows.Length; index++) rows[index] = new TerminalRow(Columns);
        return rows;
    }

    // ---- Writing

    internal bool DrawsLines { set => _drawsLines = value; }

    internal void Put(Rune character)
    {
        if (_drawsLines) character = LineOf(character);
        var width = CharacterWidth.Of(character);
        if (width == 0) return;
        if (_wrapsNext || Column + width > Columns)
        {
            if (Wraps)
            {
                _rows[Row].IsWrapped = true;
                Column = 0;
                LineFeed();
            }
            else Column = Columns - width;
        }

        var cells = _rows[Row].Cells;
        SplitWide(cells, Column);
        if (width == 2 && Column + 1 < Columns) SplitWide(cells, Column + 1);
        cells[Column] = _pen with { Character = character };
        if (width == 2 && Column + 1 < Columns) cells[Column + 1] = _pen with { Character = default, Style = _pen.Style | CellStyle.Tail };
        Column += width;
        _wrapsNext = Column >= Columns;
        if (_wrapsNext) Column = Columns - 1;
    }

    /// <summary>Half of a wide character is none: what is left of one that is written over goes.</summary>
    private void SplitWide(TerminalCell[] cells, int column)
    {
        if ((cells[column].Style & CellStyle.Tail) != 0 && column > 0) cells[column - 1].Character = new Rune(' ');
        if (column + 1 < cells.Length && (cells[column + 1].Style & CellStyle.Tail) != 0) cells[column + 1] = Blank;
    }

    /// <summary>The letters that stand for lines and corners in the line-drawing set.</summary>
    private static Rune LineOf(Rune character) => character.Value switch
    {
        'j' => new Rune('┘'), 'k' => new Rune('┐'), 'l' => new Rune('┌'), 'm' => new Rune('└'), 'n' => new Rune('┼'), 'q' => new Rune('─'),
        't' => new Rune('├'), 'u' => new Rune('┤'), 'v' => new Rune('┴'), 'w' => new Rune('┬'), 'x' => new Rune('│'), 'a' => new Rune('▒'), '`' => new Rune('◆'),
        _ => character,
    };

    private TerminalCell Blank => new(default, default, _pen.Ground, CellStyle.None);

    internal void MoveTo(int column, int row)
    {
        Column = Math.Clamp(column, 0, Columns - 1);
        Row = Math.Clamp(row, 0, Rows - 1);
        _wrapsNext = false;
    }

    internal void MoveBy(int columns, int rows)
    {
        // Moving up and down stays in the part that scrolls, if it starts there.
        var (least, most) = (Row >= _top ? _top : 0, Row <= _bottom ? _bottom : Rows - 1);
        MoveTo(Column + columns, Math.Clamp(Row + rows, least, most));
    }

    internal void Tab(int count)
    {
        for (; count > 0; count--) MoveTo((Column / TabWidth + 1) * TabWidth, Row);
        for (; count < 0; count++) MoveTo((Column - 1) / TabWidth * TabWidth, Row);
    }

    internal void LineFeed()
    {
        _wrapsNext = false;
        if (Row == _bottom) ScrollRows(_top, _bottom, 1);
        else if (Row < Rows - 1) Row++;
    }

    internal void ReverseLineFeed()
    {
        _wrapsNext = false;
        if (Row == _top) ScrollRows(_top, _bottom, -1);
        else if (Row > 0) Row--;
    }

    internal void Scroll(int count) => ScrollRows(_top, _bottom, count);

    /// <summary>Moves a part's rows up, or down for a negative count. What leaves the whole screen's top is kept.</summary>
    private void ScrollRows(int first, int last, int count)
    {
        var height = last - first + 1;
        for (var left = Math.Min(Math.Abs(count), height); left > 0; left--)
        {
            var (gone, free) = count > 0 ? (first, last) : (last, first);
            var row = _rows[gone];
            if (count > 0)
            {
                Array.Copy(_rows, first + 1, _rows, first, height - 1);
                if (first == 0 && _usualRows is null) row = Keep(row);
            }
            else Array.Copy(_rows, first, _rows, first + 1, height - 1);

            row.Clear(Columns, _pen.Ground);
            _rows[free] = row;
        }
    }

    /// <summary>Puts a row into the history. Returns one to use in its place.</summary>
    private TerminalRow Keep(TerminalRow row)
    {
        if (_historyCount < _history.Length)
        {
            _history[(_historyStart + _historyCount++) % _history.Length] = row;
            return new TerminalRow(Columns);
        }

        var oldest = _history[_historyStart];
        _history[_historyStart] = row;
        _historyStart = (_historyStart + 1) % _history.Length;
        Dropped++;
        return oldest;
    }

    internal void SetScrolledPart(int top, int bottom)
    {
        (top, bottom) = (Math.Clamp(top, 0, Rows - 1), Math.Clamp(bottom, 0, Rows - 1));
        if (top >= bottom) (top, bottom) = (0, Rows - 1);
        (_top, _bottom) = (top, bottom);
        MoveTo(0, 0);
    }

    internal void InsertRows(int count)
    {
        if (Row < _top || Row > _bottom) return;
        ScrollRows(Row, _bottom, -count);
        MoveTo(0, Row);
    }

    internal void DeleteRows(int count)
    {
        if (Row < _top || Row > _bottom) return;
        // Rows taken out from below the top are no output that went by.
        var usual = _usualRows;
        _usualRows ??= _rows;
        ScrollRows(Row, _bottom, count);
        _usualRows = usual;
        MoveTo(0, Row);
    }

    internal void InsertCells(int count)
    {
        var cells = _rows[Row].Cells;
        count = Math.Min(count, Columns - Column);
        Array.Copy(cells, Column, cells, Column + count, Columns - Column - count);
        Array.Fill(cells, Blank, Column, count);
        _wrapsNext = false;
    }

    internal void DeleteCells(int count)
    {
        var cells = _rows[Row].Cells;
        count = Math.Min(count, Columns - Column);
        Array.Copy(cells, Column + count, cells, Column, Columns - Column - count);
        Array.Fill(cells, Blank, Columns - count, count);
        _wrapsNext = false;
    }

    internal void EraseCells(int count) => EraseIn(Row, Column, Math.Min(Column + count, Columns));

    /// <param name="which">0 to the end, 1 up to the caret, 2 all.</param>
    internal void EraseLine(int which) => EraseIn(Row, which == 0 ? Column : 0, which == 1 ? Column + 1 : Columns);

    /// <param name="which">0 to the end, 1 up to the caret, 2 all, 3 the history.</param>
    internal void EraseScreen(int which)
    {
        if (which == 3)
        {
            ClearHistory();
            return;
        }

        if (which != 2) EraseLine(which);
        for (var row = which == 0 ? Row + 1 : 0; row < (which == 1 ? Row : Rows); row++) EraseIn(row, 0, Columns);
    }

    public void ClearHistory()
    {
        Dropped += _historyCount;
        (_historyStart, _historyCount) = (0, 0);
    }

    private void EraseIn(int row, int from, int until)
    {
        Array.Fill(_rows[row].Cells, Blank, from, until - from);
        if (until == Columns) _rows[row].IsWrapped = false;
        _wrapsNext = false;
    }

    internal void SaveCaret() => _saved = (Column, Row, _pen, _drawsLines);

    internal void RestoreCaret()
    {
        (_, _, _pen, _drawsLines) = _saved;
        MoveTo(_saved.Column, _saved.Row);
    }

    /// <summary>Goes to a screen without a history for a program that takes all of it, and back to what was there.</summary>
    internal void UseOwnScreen(bool own)
    {
        if (own == HasOwnScreen) return;
        if (own)
        {
            SaveCaret();
            (_usualSaved, _usualRows) = (_saved, _rows);
            _rows = MakeRows();
        }
        else
        {
            _rows = _usualRows!;
            _usualRows = null;
            _saved = _usualSaved;
            RestoreCaret();
        }

        (_top, _bottom) = (0, Rows - 1);
    }

    internal void Reset()
    {
        UseOwnScreen(false);
        (_pen, _saved, _drawsLines) = (default, default, false);
        (_top, _bottom) = (0, Rows - 1);
        (Wraps, IsCaretShown, SendsApplicationKeys, BracketsPastes, Mouse) = (true, true, false, false, MouseReports.None);
        MoveTo(0, 0);
        EraseScreen(2);
    }

    // ---- Reading

    /// <summary>The text between two places, each a row's number and a column. A line that was wrapped is one.</summary>
    public string TextBetween((long Row, int Column) from, (long Row, int Column) until)
    {
        var text = new StringBuilder();
        for (var number = Math.Max(from.Row, Dropped); number <= until.Row && number - Dropped < _historyCount + Rows; number++)
        {
            var row = RowAt((int)(number - Dropped));
            var start = number == from.Row ? from.Column : 0;
            var end = Math.Min(number == until.Row ? until.Column : Columns, row.Cells.Length);
            var line = new StringBuilder();
            for (var column = start; column < end; column++)
            {
                var cell = row.Cells[column];
                if ((cell.Style & CellStyle.Tail) == 0) line.Append(cell.IsEmpty ? " " : cell.Character.ToString());
            }

            var isWhole = !row.IsWrapped || number == until.Row;
            text.Append(isWhole ? line.ToString().TrimEnd(' ') : line.ToString());
            if (!row.IsWrapped && number < until.Row) text.Append('\n');
        }

        return text.ToString();
    }

    /// <summary>The word at a place, or the run of what is no word.</summary>
    public (int Start, int End) WordAt(long number, int column)
    {
        if (number < Dropped || number - Dropped >= _historyCount + Rows) return (column, column);
        var cells = RowAt((int)(number - Dropped)).Cells;
        column = Math.Clamp(column, 0, cells.Length - 1);
        var kind = IsWord(cells[column]);
        var (start, end) = (column, column + 1);
        while (start > 0 && IsWord(cells[start - 1]) == kind) start--;
        while (end < cells.Length && IsWord(cells[end]) == kind) end++;
        return (start, end);

        // A path is one word, as it is what is copied most.
        static bool IsWord(TerminalCell cell) => (cell.Style & CellStyle.Tail) != 0 ||
            !cell.IsEmpty && !Rune.IsWhiteSpace(cell.Character) && !"\"'`()[]{}<>|,;".Contains(cell.Character.ToString(), StringComparison.Ordinal);
    }
}
