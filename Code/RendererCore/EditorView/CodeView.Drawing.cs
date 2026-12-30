// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Text;
using System.Runtime.InteropServices;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.RendererCore.EditorView;

public sealed partial class CodeView
{
    private const int MostLineNumberDigits = 11;
    private const int MostOverviewMarks = 1000;
    private char[] _characters = [];
    private Color _textColor, _groundColor, _edgeColor;
    /// <summary>The rows of the frame, and where the first of them is.</summary>
    private int _firstRow, _lastRow;
    private float _firstY;
    private readonly Color[] _markColors = new Color[(int)MarkKind.Error + 1];

    protected override void Draw(Ui ui, bool isFocused, bool isCaretLit)
    {
        Measure();
        _inks.Keep(Options, Rules);
        NeedsFrame = !_inks.IsRead;
        WrapForFrame();
        GlideForFrame();
        ScrollForFrame();
        ReadColors(ui);
        FindHeaders();
        PlaceMap(ui);
        ReadBrackets();

        _firstRow = (int)_view.Top;
        _firstY = Area.Y - MathF.Round((_view.Top - _firstRow) * LineHeight);
        _lastRow = Math.Min(Rows.RowCount - 1, _firstRow + (int)MathF.Ceiling(RowsInView));
        ReserveText();

        var main = MainCaret;
        var others = CollectionsMarshal.AsSpan(_others);
        var caretLine = _document.Buffer.LineAt(main.Caret);
        Scissor(Area);
        DrawCompared();
        if (Options.ShowCurrentLine && main.IsEmpty && others.IsEmpty && _isActive && _view.Compared is null)
            Rectangle(Area.X, YOf(caretLine), Area.Width, Rows.RowsOf(caretLine) * LineHeight, _colors.CurrentLine);

        Scissor(new Box { X = TextLeft, Y = Area.Y, Width = TextWidth, Height = TextHeight });
        DrawRulers();
        if (Options.ShowIndentGuides) DrawIndentGuides();
        DrawBracketLine();
        DrawMatches();
        DrawBrackets();
        var composedRow = _preedit.Length > 0 ? PieceWith(main.Caret).Row : -1;
        for (var row = _firstRow; row <= _lastRow; row++)
        {
            if (PieceAt(row) is not { } piece) continue;
            var y = RowY(row);
            DrawSelection(main, piece, y);
            foreach (var other in others) DrawSelection(other, piece, y);
            DrawWhitespace(piece, y);
            DrawLine(piece, TextLeft - _view.Left, TextLeft + TextWidth, y, row == composedRow ? main.Caret - piece.Start : -1);
            DrawMarks(piece, y);
            DrawFoldMark(piece, y);
        }

        DrawNote();
        CaretBox = BoxOf(main.Caret);
        if (isFocused && isCaretLit)
        {
            Rectangle(CaretBox.X, CaretBox.Y, CaretBox.Width, CaretBox.Height, _textColor);
            foreach (var other in others)
                if (BoxOf(other.Caret) is var box && box.Y >= _firstY && box.Y < Area.Y + Area.Height) Rectangle(box.X, box.Y, box.Width, box.Height, _textColor);
        }

        EndScissor();

        var pointer = ui.PointerState().Position;
        var isInGutter = pointer.X >= Area.X && pointer.X < TextLeft && pointer.Y >= Area.Y && pointer.Y < Area.Y + Area.Height;
        DrawBookmarks();
        for (var row = _firstRow; row <= _lastRow; row++)
        {
            if (PieceAt(row) is not { IsFirst: true, Line: var line }) continue;
            if (Options.ShowLineNumbers) DrawLineNumber(line, RowY(row), line == caretLine ? _colors.CurrentLineNumber : _colors.LineNumber);
            if (_view.Compared is null) DrawFoldArrow(line, RowY(row), isInGutter);
        }

        if (_view.Compared is null) DrawChanges();
        DrawHeaders(caretLine);
        DrawMap();
        if (RowsThumb() is { } rows) DrawThumb(rows, Scaled(Options.ScrollbarInset));
        if (ColumnsThumb() is { } columns) DrawThumb(columns, Scaled(Options.ScrollbarInset));
        DrawOverview();
        DrawPreview();
        DrawGlide();
        EndScissor();
    }

    private readonly List<CaretRange> _others = [];

    /// <summary>Where a line is; one that is folded away is where the line is that it is folded into.</summary>
    private float YOf(int line) => RowY(Rows.RowOf(line));

    private float RowY(int row) => _firstY + (row - _firstRow) * LineHeight;

    /// <summary>The ground of lines that are not in the other text, and of the rows it has more.</summary>
    private void DrawCompared()
    {
        if (_view.Compared is not { } changes) return;
        foreach (var change in changes)
        {
            var (start, count) = _view.IsOld ? (change.OldStart, change.OldCount) : (change.NewStart, change.NewCount);
            var rows = Math.Max(change.OldCount, change.NewCount);
            // The rows of the change end where the next line starts.
            var next = start + count;
            var end = next < _document.LineCount ? Rows.RowOf(next) : Rows.RowCount;
            var from = end - rows;
            if (from > _lastRow) break;
            if (end <= _firstRow) continue;
            var y = RowY(from);
            Rectangle(Area.X, y, Area.Width, count * LineHeight, _view.IsOld ? _colors.OldLine : _colors.NewLine);
            Rectangle(Area.X, y + count * LineHeight, Area.Width, (rows - count) * LineHeight, _colors.MissingLine);
        }
    }

    private void Measure()
    {
        _others.Clear();
        if (!_isActive) _others.AddRange(KeptCarets);
        else _others.AddRange(_document.Buffer.OtherCarets);
        // What is only read has more air, but not beside a text that has not.
        MeasureFont(Options.FontSize, _document.IsReadOnly && _view.Compared is null && Partner is null && Options.ReaderSpacing is { } spacing ? spacing : Options.LineSpacing);
        var digits = Options.MinimumLineNumberDigits;
        for (var lines = _document.Buffer.LineCount; lines >= Math.Pow(10, digits);) digits++;
        _gutter = MathF.Ceiling(((Options.ShowLineNumbers ? digits + 2 : 1) + FoldColumns) * CharacterWidth);
        MeasureMap();
    }

    private void ScrollForFrame()
    {
        if (_drag is Drag.Text or Drag.Box && (_pointerY < Area.Y || _pointerY >= Area.Y + TextHeight ||
            _pointerX < TextLeft && _view.Left > 0 || _pointerX >= TextLeft + TextWidth && _view.Left < MostLeft))
        {
            if (_pointerY < Area.Y) _view.Top--;
            else if (_pointerY >= Area.Y + TextHeight) _view.Top++;
            if (_pointerX < TextLeft) _view.Left -= CharacterWidth;
            else if (_pointerX >= TextLeft + TextWidth) _view.Left += CharacterWidth;
            NeedsFrame = true;
            ClampScroll();
            DragTo(_pointerX, _pointerY);
        }

        ClampScroll();
        if (_view.Reveal) RevealCaret();
        if (Partner is { } partner && _view.Top != _lastTop && partner._view.Top != _view.Top)
        {
            partner._view.Top = partner._lastTop = _view.Top;
            // It may have been drawn already.
            NeedsFrame = true;
        }

        _lastTop = _view.Top;
    }

    private void RevealCaret()
    {
        _view.Reveal = false;
        var line = CaretLine;
        Uncover(line);
        var piece = PieceWith(MainCaret.Caret);
        var row = piece.Row;
        // The headers that stay at the top would cover it.
        var covered = HeadersAbove(line);
        var isInView = row >= _view.Top + covered && row + 1 <= _view.Top + RowsInView;
        if (_view.RevealInMiddle && !isInView) _view.Top = Math.Max(0, row - RowsInView / 3);
        _view.RevealInMiddle = false;
        if (row < _view.Top + covered) _view.Top = Math.Max(0, row - covered);
        else if (row + 1 > _view.Top + RowsInView) _view.Top = Math.Max(0, row + 1 - RowsInView);

        if (IsWrappedToWindow) return;
        var x = XIn(piece, MainCaret.Caret);
        var room = CharacterWidth * 2;
        if (x < _view.Left + room) _view.Left = Math.Max(0, x - room);
        else if (x > _view.Left + TextWidth - room) _view.Left = x - TextWidth + room;
    }

    private void ReadColors(Ui ui)
    {
        _textColor = ui.Ink((byte)Inks.Text);
        _groundColor = ui.Ink((byte)Inks.Panel);
        _edgeColor = ui.Ink((byte)Inks.Border);
        _markColors[(int)MarkKind.Info] = ui.Ink((byte)Inks.Accent);
        _markColors[(int)MarkKind.Warning] = ui.Ink((byte)Inks.Warning);
        _markColors[(int)MarkKind.Error] = ui.Ink((byte)Inks.Bad);
    }

    private void ReserveText()
    {
        var (longest, characters) = (0, _preedit.Length + (_note?.Text.Length ?? 0));
        for (var row = _firstRow; row <= _lastRow; row++) Count(PieceAt(row));
        foreach (var line in _headers) Count(PieceOf(line, 0));
        var (first, last) = PreviewedRows;
        for (var row = first; row <= last; row++) Count(PieceAt(row));
        ReserveText(characters);
        if (_characters.Length < longest) _characters = new char[longest * 2];

        void Count(Piece? shown)
        {
            if (shown is not { } piece) return;
            var length = piece.End - piece.Start;
            longest = Math.Max(longest, length);
            // Its number, the arrow beside it, and the marks of its spaces and its end are text too.
            characters += length + MostLineNumberDigits + 2;
            if (Options.Whitespace != WhitespaceShown.Never) characters += length + MostLineEndLetters;
        }
    }

    private void DrawSelection(CaretRange caret, in Piece piece, float y)
    {
        var (from, until) = (caret.Start, caret.End);
        if (from == until || until <= piece.Start || from > piece.End || from == piece.End && !piece.IsLast) return;
        var left = XIn(piece, from);
        var right = XIn(piece, until);
        // A selected line break shows as a sliver past the line's end.
        if (until > piece.End && piece.IsLast) right += CharacterWidth / 2;
        Rectangle(TextLeft + left - _view.Left, y, right - left, LineHeight, _colors.Selection);
    }

    private void DrawIndentGuides()
    {
        var width = Math.Max(1, Scaled(1));
        var step = CharacterWidth * Rules.IndentationWidth;
        var depth = 0f;
        for (var row = _firstRow; row <= _lastRow; row++)
        {
            if (PieceAt(row) is not { } piece) continue;
            // An empty line is as deep as the one above it.
            if (IndentationOf(piece.Line) is { } own) depth = own;
            var end = piece.IsFirst ? depth : Math.Min(depth, piece.Left);
            for (var x = 0f; x < end - 1; x += step) Rectangle(MathF.Round(TextLeft + x - _view.Left), RowY(row), width, LineHeight, _colors.IndentGuide);
        }
    }

    /// <summary>How far in a line's text starts, or null for a line without any.</summary>
    private float? IndentationOf(int line)
    {
        var buffer = _document.Buffer;
        var x = 0f;
        for (var offset = buffer.LineStart(line); offset < buffer.LineEnd(line); offset++)
        {
            if (buffer[offset] == ' ') x += CharacterWidth;
            else if (buffer[offset] == '\t') x = NextTabStop(x);
            else return x;
        }

        return null;
    }

    private void DrawMatches()
    {
        var buffer = _document.Buffer;
        var (from, until) = (NearestPiece(_firstRow).Start, NearestPiece(_lastRow).End);
        for (var index = FirstMatchEndingAfter(from); index < _matches.Count && _matches[index].Start <= until; index++)
            Highlight(_matches[index].Start, Math.Min(_matches[index].End, buffer.Length),
                index == _currentMatch ? _colors.CurrentMatch : _colors.Match);
    }

    private int FirstMatchEndingAfter(int offset)
    {
        var low = 0;
        var high = _matches.Count;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (_matches[middle].End <= offset) low = middle + 1;
            else high = middle;
        }

        return low;
    }

    /// <summary>A run's ground, on each of its rows in view.</summary>
    private void Highlight(int start, int end, Color color)
    {
        if (start >= end) return;
        for (var row = Math.Max(_firstRow, PieceWith(start).Row); row <= _lastRow; row++)
        {
            if (PieceAt(row) is not { } piece || piece.End < start) continue;
            if (piece.Start >= end) break;
            var left = XIn(piece, start);
            Rectangle(TextLeft + left - _view.Left, RowY(row), XIn(piece, end) - left, LineHeight, color);
        }
    }

    /// <summary>A bar beside changed and new lines, and a short one where lines went.</summary>
    private void DrawChanges()
    {
        var width = Scaled(Options.ChangeWidth);
        var x = TextLeft - FoldColumns * CharacterWidth - width;
        var (first, last) = (Rows.NearestLineAt(_firstRow), Rows.NearestLineAt(_lastRow));
        var lines = _document.LineCount;
        for (var index = 0; index < _inks.Changes.Count; index++)
        {
            var change = _inks.Changes[index];
            if (change.NewStart > last + 1) break;
            if (change.NewEnd < first) continue;
            var y = change.NewStart < lines ? YOf(change.NewStart) : EndOf(lines - 1);
            if (change.NewCount > 0)
            {
                Rectangle(x, y, width, EndOf(Math.Min(change.NewEnd, lines) - 1) - y, ColorOf(change));
            }
            else Rectangle(x, y - width / 2, width * 3, width, ColorOf(change));
        }

        float EndOf(int line) => YOf(line) + Rows.RowsOf(line) * LineHeight;
    }

    private Color ColorOf(LineChange change) => change.NewCount == 0 ? _colors.Deleted : change.OldCount == 0 ? _colors.Added : _colors.Changed;

    /// <summary>The waves below a row's problems.</summary>
    private void DrawMarks(in Piece piece, float y)
    {
        var step = Math.Max(2, Scaled(2));
        for (var index = InkRange.FirstEndingAfter(_inks.Marks, piece.Start); index < _inks.Marks.Count && _inks.Marks[index].Start <= piece.End; index++)
        {
            var mark = _inks.Marks[index];
            var left = TextLeft + XIn(piece, mark.Start) - _view.Left;
            var right = Math.Min(TextLeft + XIn(piece, mark.End) - _view.Left, TextLeft + TextWidth);
            var isLow = false;
            for (var x = Math.Max(left, TextLeft); x < right; x += step, isLow = !isLow)
                Rectangle(x, y + LineHeight - step - (isLow ? 0 : step / 2), Math.Min(step, right - x), Math.Max(1, step / 2), _markColors[mark.Ink]);
        }
    }

    /// <summary>Where the problems and the matches are in the whole document, along the scrollbar.</summary>
    private void DrawOverview()
    {
        var width = Scaled(Options.ScrollbarWidth) / 2;
        var height = Math.Max(2, Scaled(2));
        var x = Area.X + Area.Width - width;
        for (var index = 0; index < Math.Min(_matches.Count, MostOverviewMarks); index++) At(_matches[index].Start, _colors.CurrentMatch);
        for (var index = 0; index < Math.Min(_inks.Marks.Count, MostOverviewMarks); index++) At(_inks.Marks[index].Start, _markColors[_inks.Marks[index].Ink]);
        foreach (var line in _inks.Bookmarks)
            if (line < _document.LineCount) At(_document.Buffer.LineStart(line), _markColors[(int)MarkKind.Info]);

        void At(int offset, Color color) =>
            Rectangle(x, Area.Y + (float)PieceWith(offset).Row / Rows.RowCount * (Area.Height - height), width, height, color);
    }

    /// <summary>Draws the letters of a row, and what is between them.</summary>
    /// <param name="origin">Where a row that starts at its line's start would be.</param>
    /// <param name="composing">Where in it an input method writes, or less than nought.</param>
    private void DrawLine(in Piece piece, float origin, float right, float y, int composing = -1)
    {
        var start = piece.Start;
        var text = _characters.AsSpan(0, piece.End - start);
        _document.Buffer.CopyTo(start, text);
        var syntax = _inks.Syntax;
        var next = InkRange.FirstEndingAfter(syntax, start);
        var brackets = BracketsOf(piece.Line);
        var bracket = 0;
        while (bracket < brackets.Count && brackets[bracket].Offset < start) bracket++;
        var insets = _inks.Insets;
        var inset = insets?.FirstFrom(start) ?? 0;
        var x = origin + piece.Left;
        var at = 0;
        while (at <= text.Length && x < right)
        {
            if (at == composing)
            {
                var from = x;
                Text(_preedit, ref x, y, _textColor);
                Rectangle(from, y + LineHeight - Scaled(1), x - from, Scaled(1), _textColor);
                composing = -1;
            }

            if (at == text.Length) break;
            if (insets is not null && inset < insets.Count && insets[inset].Offset == start + at)
            {
                DrawInset(insets[inset], x, y);
                x += insets[inset++].Columns * CharacterWidth;
            }

            if (text[at] == '\t')
            {
                x = origin + NextTabStop(x - origin);
                at++;
                continue;
            }

            while (next < syntax.Count && syntax[next].End <= start + at) next++;
            var until = text.Length;
            var color = _textColor;
            if (next < syntax.Count)
            {
                var range = syntax[next];
                if (range.Start <= start + at)
                {
                    until = Math.Min(until, range.End - start);
                    color = _colors[range.Ink];
                }
                else until = Math.Min(until, range.Start - start);
            }

            if (bracket < brackets.Count)
            {
                if (brackets[bracket].Offset == start + at) (until, color) = (at + 1, _colors.OfDepth(brackets[bracket++].Depth));
                else until = Math.Min(until, brackets[bracket].Offset - start);
            }

            if (insets is not null && inset < insets.Count) until = Math.Min(until, insets[inset].Offset - start);
            if (composing > at) until = Math.Min(until, composing);
            var tab = text[at..until].IndexOf('\t');
            if (tab >= 0) until = at + tab;
            Text(text[at..until], ref x, y, color);
            at = until;
        }
    }

    private void DrawLineNumber(int line, float y, Color color)
    {
        Span<char> digits = stackalloc char[MostLineNumberDigits];
        (line + 1).TryFormat(digits, out var length);
        var x = Area.X + _gutter - (length + 1 + FoldColumns) * CharacterWidth;
        Text(digits[..length], ref x, y, color);
    }

    private Box BoxOf(int caret)
    {
        var piece = PieceWith(caret);
        var x = XIn(piece, caret);
        if (_preedit.Length > 0 && caret == MainCaret.Caret) x = Advance(x, _preedit.AsSpan(0, _preeditCaret));
        var width = Math.Max(1, Scaled(Options.CaretWidth));
        return new Box { X = MathF.Round(TextLeft + x - _view.Left), Y = RowY(piece.Row), Width = width, Height = LineHeight };
    }

    private Box? RowsThumb()
    {
        if (MostTop <= 0 || Rows.RowCount <= RowsInView) return null;
        var width = Scaled(Options.ScrollbarWidth);
        var length = Math.Clamp(Area.Height * RowsInView / (MostTop + RowsInView), Math.Min(Scaled(Options.MinimumThumbLength), Area.Height), Area.Height);
        return new Box { X = Area.X + Area.Width - width, Y = Area.Y + _view.Top / MostTop * (Area.Height - length), Width = width, Height = length };
    }

    private Box? ColumnsThumb()
    {
        var most = MostLeft;
        if (most <= 0) return null;
        var height = Scaled(Options.ScrollbarWidth);
        var length = Math.Clamp(TextWidth * TextWidth / (most + TextWidth), Math.Min(Scaled(Options.MinimumThumbLength), TextWidth), TextWidth);
        return new Box
        {
            X = TextLeft + Math.Min(1, _view.Left / most) * (TextWidth - length), Y = Area.Y + Area.Height - height,
            Width = length, Height = height,
        };
    }
}
