// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics;
using System.Text;
using Fluxion.Code.Terminal;
using Fluxion.RendererCore.UI;
using FontFace = Fluxion.RendererCore.Fonts.Font;

namespace Fluxion.Code.RendererCore.EditorView;

public sealed record TerminalViewOptions
{
    public ushort FontSize { get; init; } = 13;
    public float LineSpacing { get; init; } = 1.1f;
    public int WheelLines { get; init; } = 3;
    public float Inset { get; init; } = 8;
    public float ScrollbarWidth { get; init; } = 12;
    public float ScrollbarInset { get; init; } = 3;
    public float MinimumThumbLength { get; init; } = 24;
    public float CaretWidth { get; init; } = 2;
    public TimeSpan MultipleClickInterval { get; init; } = TimeSpan.FromMilliseconds(400);
}

/// <summary>A terminal's cells, drawn from its screen as it is at that moment. The screen takes the size that has room here.</summary>
public sealed class TerminalView(FontFace face, string id) : TextSurface(face, id)
{
    private const int PaletteCount = 256, NamedCount = 16, BrightFrom = 8;
    private const float DimAlpha = 0.6f, OwnScreenCaretAlpha = 0.5f, QuietCaretAlpha = 0.35f;
    /// <summary>Up to here each letter of the code's face is as wide as a cell; others are put in their cells one by one.</summary>
    private const int LastPlainLetter = 0x24F;
    private static readonly string[] Names = ["black", "red", "green", "yellow", "blue", "magenta", "cyan", "white"];
    private readonly Color[] _palette = new Color[PaletteCount];
    private TerminalSession? _session;
    private Color _textColor, _groundColor, _selectionColor;
    private (long Row, int Column) _anchor, _caret, _clicked;
    /// <summary>The first row in view by its number, or null to stay at the end.</summary>
    private long? _top;
    /// <summary>The part of a row the wheel was turned by: a touchpad sends a notch in small ones.</summary>
    private float _turned;
    private int _clicks;
    private long _clickedAt;
    private Drag _drag;
    private float _thumbHeld;
    private (float X, float Y) _pointer;
    private (int Column, int Row) _reported;
    private char[] _run = [];

    private enum Drag { None, Text, Thumb, Reported }

    public TerminalViewOptions Options { get; set; } = new();

    public TerminalSession? Session
    {
        get => _session;
        set
        {
            if (_session == value) return;
            _session = value;
            _top = null;
            _drag = Drag.None;
            _anchor = _caret = default;
        }
    }

    /// <summary>How many cells there was room for in the last frame.</summary>
    public (int Columns, int Rows) Size { get; private set; } = (80, 24);

    public bool HasSelection => _session is not null && _anchor != _caret;

    public string SelectedText
    {
        get
        {
            if (_session is not { Screen: var screen } || !HasSelection) return string.Empty;
            var (from, until) = Selection;
            lock (screen.Gate) return screen.TextBetween(from, until);
        }
    }

    private ((long Row, int Column) From, (long Row, int Column) Until) Selection => _anchor.CompareTo(_caret) <= 0 ? (_anchor, _caret) : (_caret, _anchor);
    private float Left => Area.X + Scaled(Options.Inset);
    private float ThumbWidth => Scaled(Options.ScrollbarWidth);

    /// <summary>The theme's colours of code, by their names in it.</summary>
    public void SetColors(IReadOnlyDictionary<string, Color> colors)
    {
        _selectionColor = colors["selection"];
        for (var index = 0; index < Names.Length; index++)
        {
            _palette[index] = colors[$"terminal.{Names[index]}"];
            _palette[index + BrightFrom] = colors[$"terminal.{Names[index]}Bright"];
        }

        // The rest of the 256 is the same everywhere: a cube of six steps a colour, and then greys.
        for (var index = NamedCount; index < PaletteCount; index++)
        {
            var cube = index - NamedCount;
            var gray = 8 + (index - 232) * 10;
            _palette[index] = index >= 232 ? Of(gray, gray, gray) : Of(Step(cube / 36), Step(cube / 6 % 6), Step(cube % 6));
        }

        static int Step(int at) => at == 0 ? 0 : 55 + at * 40;
    }

    private static Color Of(int red, int green, int blue) => new() { R = red / 255f, G = green / 255f, B = blue / 255f, A = 1 };

    public void ClearSelection() => _anchor = _caret;

    public void SelectAll()
    {
        if (_session is not { Screen: var screen }) return;
        lock (screen.Gate) (_anchor, _caret) = ((screen.Dropped, 0), (screen.Dropped + screen.HistoryCount + screen.Rows - 1, screen.Columns));
    }

    /// <summary>Goes back to where the program writes.</summary>
    public void ShowEnd() => _top = null;

    public void ScrollPages(int by) => ScrollRows(by * Math.Max(1, Size.Rows - 1));

    private void ScrollRows(int by)
    {
        if (_session is not { Screen: var screen }) return;
        lock (screen.Gate)
        {
            var end = screen.Dropped + screen.HistoryCount;
            var to = Math.Max(FirstRow(screen) + by, screen.Dropped);
            _top = to >= end ? null : to;
        }
    }

    /// <summary>The first row that is seen, counted from the first there ever was.</summary>
    public long FirstRowShown => _session is { Screen: var screen } ? FirstRow(screen) : 0;

    private long FirstRow(TerminalScreen screen) =>
        _top is { } top && !screen.HasOwnScreen ? Math.Clamp(top, screen.Dropped, screen.Dropped + screen.HistoryCount) : screen.Dropped + screen.HistoryCount;

    public override bool IsOverText(float x, float y) =>
        x >= Area.X && x < Area.X + Area.Width - ThumbWidth && y >= Area.Y && y < Area.Y + Area.Height && _session?.Screen.Mouse == MouseReports.None;

    // ---- The pointer

    public override void Press(float x, float y, bool extendSelection)
    {
        if (_session is not { Screen: var screen } || LineHeight <= 0) return;
        _pointer = (x, y);
        if (Thumb(screen) is { } thumb && x >= thumb.X)
        {
            _drag = Drag.Thumb;
            _thumbHeld = y >= thumb.Y && y < thumb.Y + thumb.Height ? y - thumb.Y : thumb.Height / 2;
            DragTo(x, y);
            return;
        }

        // With Shift the pointer is the person's, whatever the program asked for.
        if (screen.Mouse != MouseReports.None && !extendSelection)
        {
            _drag = Drag.Reported;
            _reported = CellAt(x, y);
            Report(0, _reported, isDown: true);
            return;
        }

        var place = PlaceAt(screen, x, y);
        var repeated = place == _clicked && Stopwatch.GetElapsedTime(_clickedAt) <= Options.MultipleClickInterval;
        _clicks = extendSelection || !repeated ? 1 : _clicks % 3 + 1;
        (_clicked, _clickedAt, _drag) = (place, Stopwatch.GetTimestamp(), Drag.Text);
        if (!extendSelection) _anchor = place;
        SelectTo(screen, place);
    }

    public override void DragTo(float x, float y)
    {
        _pointer = (x, y);
        if (_session is not { Screen: var screen }) return;
        switch (_drag)
        {
            case Drag.Text:
                SelectTo(screen, PlaceAt(screen, x, y));
                break;
            case Drag.Thumb when Thumb(screen) is { } thumb:
                lock (screen.Gate)
                {
                    var at = Math.Clamp((y - _thumbHeld - Area.Y) / Math.Max(1, Area.Height - thumb.Height), 0, 1);
                    _top = at >= 1 ? null : screen.Dropped + (long)(at * screen.HistoryCount);
                }

                break;
            case Drag.Reported when screen.Mouse >= MouseReports.Drags && CellAt(x, y) is var cell && cell != _reported:
                _reported = cell;
                Report(32, cell, isDown: true);
                break;
        }
    }

    public override void Release()
    {
        if (_drag == Drag.Reported) Report(0, _reported, isDown: false);
        _drag = Drag.None;
    }

    public override void Wheel(float x, float y)
    {
        if (_session is not { Screen: var screen }) return;
        _turned -= y * Options.WheelLines;
        var rows = (int)MathF.Round(_turned);
        if (rows == 0) return;
        _turned -= rows;
        if (screen.Mouse != MouseReports.None) Report(rows < 0 ? 64 : 65, CellAt(_pointer.X, _pointer.Y), isDown: true);
        else if (screen.HasOwnScreen)
        {
            // It has no history: a program that shows a text moves in it with the arrows.
            var arrow = (screen.SendsApplicationKeys ? "\eO" : "\e[") + (rows < 0 ? 'A' : 'B');
            _session.Send(string.Concat(Enumerable.Repeat(arrow, Math.Abs(rows))));
        }
        else ScrollRows(rows);
    }

    private void Report(int button, (int Column, int Row) cell, bool isDown) =>
        _session!.Send($"\e[<{button};{cell.Column + 1};{cell.Row + 1}{(isDown ? 'M' : 'm')}");

    private (int Column, int Row) CellAt(float x, float y) =>
        ((int)Math.Clamp((x - Left) / Math.Max(1, CharacterWidth), 0, Size.Columns - 1), (int)Math.Clamp((y - Area.Y) / Math.Max(1, LineHeight), 0, Size.Rows - 1));

    /// <summary>The nearest gap between two cells.</summary>
    private (long Row, int Column) PlaceAt(TerminalScreen screen, float x, float y)
    {
        lock (screen.Gate)
        {
            var row = FirstRow(screen) + (long)MathF.Floor((y - Area.Y) / LineHeight);
            var column = (int)Math.Clamp(MathF.Round((x - Left) / CharacterWidth), 0, screen.Columns);
            return (Math.Clamp(row, screen.Dropped, screen.Dropped + screen.HistoryCount + screen.Rows - 1), column);
        }
    }

    private void SelectTo(TerminalScreen screen, (long Row, int Column) place)
    {
        if (_clicks < 2)
        {
            _caret = place;
            return;
        }

        lock (screen.Gate)
        {
            // The word or the row that was clicked stays selected whichever way the drag goes.
            var (from, until) = UnitAt(_clicked);
            var (start, end) = UnitAt(place);
            (_anchor, _caret) = start.CompareTo(from) < 0 ? (until, start) : (from, end.CompareTo(until) > 0 ? end : until);
        }

        ((long, int) Start, (long, int) End) UnitAt((long Row, int Column) at)
        {
            var (start, end) = _clicks == 2 ? screen.WordAt(at.Row, at.Column) : (0, screen.Columns);
            return ((at.Row, start), (at.Row, end));
        }
    }

    // ---- Drawing

    protected override void Draw(Ui ui, bool isFocused, bool isCaretLit)
    {
        NeedsFrame = false;
        MeasureFont(Options.FontSize, Options.LineSpacing);
        _textColor = ui.Ink((byte)Inks.Text);
        _groundColor = ui.Ink((byte)Inks.Panel);
        if (_session is not { Screen: var screen }) return;

        Size = (Math.Max(TerminalScreen.LeastColumns, (int)((Area.X + Area.Width - ThumbWidth - Left) / CharacterWidth)),
            Math.Max(TerminalScreen.LeastRows, (int)(Area.Height / LineHeight)));
        if (Size != (screen.Columns, screen.Rows)) _session.Resize(Size.Columns, Size.Rows);
        if (_drag == Drag.Text && (_pointer.Y < Area.Y || _pointer.Y >= Area.Y + Area.Height))
        {
            ScrollRows(_pointer.Y < Area.Y ? -1 : 1);
            SelectTo(screen, PlaceAt(screen, _pointer.X, _pointer.Y));
            NeedsFrame = true;
        }

        Scissor(Area);
        lock (screen.Gate)
        {
            // Each cell is up to two UTF-16 units.
            ReserveText(screen.Columns * screen.Rows * 2);
            if (_run.Length < screen.Columns) _run = new char[screen.Columns];
            var first = FirstRow(screen);
            for (var row = 0; row < screen.Rows; row++)
            {
                var number = first + row;
                var cells = screen.RowAt((int)(number - screen.Dropped)).Cells;
                var y = Area.Y + row * LineHeight;
                DrawGrounds(cells, y);
                DrawSelection(number, screen.Columns, y);
                DrawCells(cells, y);
            }

            DrawCaret(screen, first, isFocused, isCaretLit);
        }

        if (Thumb(screen) is { } thumb) DrawThumb(thumb, Scaled(Options.ScrollbarInset));
        EndScissor();
    }

    private void DrawGrounds(TerminalCell[] cells, float y)
    {
        for (var column = 0; column < cells.Length;)
        {
            var (ground, style) = (cells[column].Ground, cells[column].Style & CellStyle.Inverse);
            var ink = cells[column].Ink;
            var end = column + 1;
            if (ground.IsDefault && style == 0)
            {
                column = end;
                continue;
            }

            while (end < cells.Length && cells[end].Ground == ground && (cells[end].Style & CellStyle.Inverse) == style && (style == 0 || cells[end].Ink == ink)) end++;
            Rectangle(Left + column * CharacterWidth, y, (end - column) * CharacterWidth, LineHeight,
                style == 0 ? ColorOf(ground, _groundColor) : ColorOf(ink, _textColor));
            column = end;
        }
    }

    private void DrawSelection(long number, int columns, float y)
    {
        var (from, until) = Selection;
        if (from == until || number < from.Row || number > until.Row) return;
        var start = number == from.Row ? from.Column : 0;
        var end = number == until.Row ? until.Column : columns;
        Rectangle(Left + start * CharacterWidth, y, (end - start) * CharacterWidth, LineHeight, _selectionColor);
    }

    private void DrawCells(TerminalCell[] cells, float y)
    {
        Span<char> units = stackalloc char[2];
        for (var column = 0; column < cells.Length;)
        {
            var cell = cells[column];
            if (cell.IsEmpty || (cell.Style & CellStyle.Hidden) != 0 || cell.Character.Value == ' ' && (cell.Style & (CellStyle.Underline | CellStyle.Struck)) == 0)
            {
                column++;
                continue;
            }

            var x = Left + column * CharacterWidth;
            var end = column + 1;
            var color = InkOf(cell);
            if (cell.Character.Value > LastPlainLetter)
            {
                var length = cell.Character.EncodeToUtf16(units);
                var at = x;
                Text(units[..length], ref at, y, color);
            }
            else
            {
                _run[0] = (char)cell.Character.Value;
                while (end < cells.Length && cells[end] is var next && next.Ink == cell.Ink && next.Ground == cell.Ground && next.Style == cell.Style &&
                       next.Character.Value is > 0 and <= LastPlainLetter)
                    _run[end++ - column] = (char)next.Character.Value;
                var at = x;
                Text(_run.AsSpan(0, end - column), ref at, y, color);
            }

            var width = (end - column) * CharacterWidth;
            var line = Math.Max(1, Scaled(1));
            if ((cell.Style & CellStyle.Underline) != 0) Rectangle(x, y + LineHeight - line * 2, width, line, color);
            if ((cell.Style & CellStyle.Struck) != 0) Rectangle(x, y + MathF.Round(LineHeight / 2), width, line, color);
            column = end;
        }
    }

    private void DrawCaret(TerminalScreen screen, long first, bool isFocused, bool isCaretLit)
    {
        var row = screen.Dropped + screen.HistoryCount + screen.Row - first;
        // A program with a screen of its own moves the caret over letters, and is given a block.
        var width = screen.HasOwnScreen ? CharacterWidth : Math.Max(1, Scaled(Options.CaretWidth));
        CaretBox = new Box { X = MathF.Round(Left + screen.Column * CharacterWidth), Y = Area.Y + row * LineHeight, Width = width, Height = LineHeight };
        if (!screen.IsCaretShown || row >= screen.Rows || isFocused && !isCaretLit) return;
        var alpha = !isFocused ? QuietCaretAlpha : screen.HasOwnScreen ? OwnScreenCaretAlpha : 1;
        Rectangle(CaretBox.X, CaretBox.Y, CaretBox.Width, CaretBox.Height, Faded(_textColor, alpha));
    }

    private Color InkOf(in TerminalCell cell)
    {
        var ink = cell.Ink;
        // Bold letters of the first eight colours are in the bright ones, as every terminal has them.
        if ((cell.Style & CellStyle.Bold) != 0 && ink.Index is { } index and < BrightFrom) ink = CellColor.Indexed(index + BrightFrom);
        var color = (cell.Style & CellStyle.Inverse) != 0 ? ColorOf(cell.Ground, _groundColor) : ColorOf(ink, _textColor);
        return (cell.Style & CellStyle.Dim) != 0 ? Faded(color, DimAlpha) : color;
    }

    private Color ColorOf(CellColor color, Color usual)
    {
        if (color.IsDefault) return usual;
        if (color.Index is { } index) return _palette[index];
        var (red, green, blue) = color.Parts;
        return Of(red, green, blue);
    }

    private static Color Faded(Color color, float by) => color with { A = color.A * by };

    private Box? Thumb(TerminalScreen screen)
    {
        lock (screen.Gate)
        {
            if (screen.HistoryCount == 0 || screen.HasOwnScreen) return null;
            var total = screen.HistoryCount + screen.Rows;
            var length = Math.Clamp(Area.Height * screen.Rows / total, Math.Min(Scaled(Options.MinimumThumbLength), Area.Height), Area.Height);
            var at = (float)(FirstRow(screen) - screen.Dropped) / screen.HistoryCount;
            return new Box { X = Area.X + Area.Width - ThumbWidth, Y = Area.Y + at * (Area.Height - length), Width = ThumbWidth, Height = length };
        }
    }
}
