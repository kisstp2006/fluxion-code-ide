// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Commands;
using Fluxion.Code.EditorCore.Text;
using System.Runtime.InteropServices;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.RendererCore.EditorView;

public sealed partial class CodeView
{
    private const int MostLineNumberDigits = 11;
    private const int MostOverviewMarks = 1000;
    private char[] _characters = [];
    private Color _textColor;
    /// <summary>The rows of the frame, and where the first of them is.</summary>
    private int _firstRow, _lastRow;
    private float _firstY;
    private readonly Color[] _markColors = new Color[(int)MarkKind.Error + 1];

    protected override void Draw(Ui ui, bool isFocused, bool isCaretLit)
    {
        Measure();
        ScrollForFrame();
        ReadColors(ui);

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
            Rectangle(Area.X, YOf(caretLine), Area.Width, LineHeight, _colors.CurrentLine);

        Scissor(new Box { X = TextLeft, Y = Area.Y, Width = TextWidth, Height = TextHeight });
        if (Options.ShowIndentGuides) DrawIndentGuides();
        DrawMatches();
        DrawBrackets(main.Caret);
        for (var row = _firstRow; row <= _lastRow; row++)
        {
            if (Rows.LineAt(row) is not { } line) continue;
            var y = _firstY + (row - _firstRow) * LineHeight;
            DrawSelection(main, line, y);
            foreach (var other in others) DrawSelection(other, line, y);
            DrawLine(line, y, line == caretLine);
            DrawMarks(line, y);
            DrawFoldMark(line, y);
        }

        CaretBox = BoxOf(main.Caret, caretLine);
        if (isFocused && isCaretLit)
        {
            Rectangle(CaretBox.X, CaretBox.Y, CaretBox.Width, CaretBox.Height, _textColor);
            foreach (var other in others)
                if (BoxOf(other.Caret, _document.Buffer.LineAt(other.Caret)) is var box && box.Y >= _firstY && box.Y < Area.Y + Area.Height) Rectangle(box.X, box.Y, box.Width, box.Height, _textColor);
        }

        EndScissor();

        var pointer = ui.PointerState().Position;
        var isInGutter = pointer.X >= Area.X && pointer.X < TextLeft && pointer.Y >= Area.Y && pointer.Y < Area.Y + Area.Height;
        for (var row = _firstRow; row <= _lastRow; row++)
        {
            if (Rows.LineAt(row) is not { } line) continue;
            var y = _firstY + (row - _firstRow) * LineHeight;
            if (Options.ShowLineNumbers) DrawLineNumber(line, y, line == caretLine ? _colors.CurrentLineNumber : _colors.LineNumber);
            if (_view.Compared is null) DrawFoldArrow(line, y, isInGutter);
        }

        if (_view.Compared is null) DrawChanges();
        if (RowsThumb() is { } rows) DrawThumb(rows, Scaled(Options.ScrollbarInset));
        if (ColumnsThumb() is { } columns) DrawThumb(columns, Scaled(Options.ScrollbarInset));
        DrawOverview();
        EndScissor();
    }

    private readonly List<CaretRange> _others = [];

    /// <summary>Where a line is; one that is folded away is where the line is that it is folded into.</summary>
    private float YOf(int line) => _firstY + (Rows.RowOf(line) - _firstRow) * LineHeight;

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
            var y = _firstY + (from - _firstRow) * LineHeight;
            Rectangle(Area.X, y, Area.Width, count * LineHeight, _view.IsOld ? _colors.OldLine : _colors.NewLine);
            Rectangle(Area.X, y + count * LineHeight, Area.Width, (rows - count) * LineHeight, _colors.MissingLine);
        }
    }

    private void Measure()
    {
        _others.Clear();
        if (!_isActive) _others.AddRange(KeptCarets);
        else _others.AddRange(_document.Buffer.OtherCarets);
        MeasureFont(Options.FontSize, Options.LineSpacing);
        var digits = Options.MinimumLineNumberDigits;
        for (var lines = _document.Buffer.LineCount; lines >= Math.Pow(10, digits);) digits++;
        _gutter = MathF.Ceiling(((Options.ShowLineNumbers ? digits + 2 : 1) + FoldColumns) * CharacterWidth);
    }

    private void ScrollForFrame()
    {
        NeedsFrame = false;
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
        var row = Rows.RowOf(line);
        var isInView = row >= _view.Top && row + 1 <= _view.Top + RowsInView;
        if (_view.RevealInMiddle && !isInView) _view.Top = Math.Max(0, row - RowsInView / 3);
        _view.RevealInMiddle = false;
        if (row < _view.Top) _view.Top = row;
        else if (row + 1 > _view.Top + RowsInView) _view.Top = Math.Max(0, row + 1 - RowsInView);

        var x = XInLine(line, MainCaret.Caret);
        var room = CharacterWidth * 2;
        if (x < _view.Left + room) _view.Left = Math.Max(0, x - room);
        else if (x > _view.Left + TextWidth - room) _view.Left = x - TextWidth + room;
    }

    private void ReadColors(Ui ui)
    {
        _textColor = ui.Ink((byte)Inks.Text);
        _markColors[(int)MarkKind.Info] = ui.Ink((byte)Inks.Accent);
        _markColors[(int)MarkKind.Warning] = ui.Ink((byte)Inks.Warning);
        _markColors[(int)MarkKind.Error] = ui.Ink((byte)Inks.Bad);
    }

    private void ReserveText()
    {
        var buffer = _document.Buffer;
        var (longest, characters) = (0, _preedit.Length);
        for (var row = _firstRow; row <= _lastRow; row++)
        {
            if (Rows.LineAt(row) is not { } line) continue;
            var length = buffer.LineEnd(line) - buffer.LineStart(line);
            longest = Math.Max(longest, length);
            // Its number and the arrow beside it are text too.
            characters += length + MostLineNumberDigits + 2;
        }

        ReserveText(characters);
        if (_characters.Length < longest) _characters = new char[longest * 2];
    }

    private void DrawSelection(CaretRange caret, int line, float y)
    {
        var buffer = _document.Buffer;
        var (from, until) = (caret.Start, caret.End);
        var start = buffer.LineStart(line);
        var end = buffer.LineEnd(line);
        if (from == until || until <= start && line != buffer.LineAt(from) || from > end) return;
        var left = XInLine(line, Math.Max(from, start));
        var right = XInLine(line, Math.Min(until, end));
        // A selected line break shows as a sliver past the line's end.
        if (until > end) right += CharacterWidth / 2;
        Rectangle(TextLeft + left - _view.Left, y, right - left, LineHeight, _colors.Selection);
    }

    private void DrawIndentGuides()
    {
        var width = Math.Max(1, Scaled(1));
        var step = CharacterWidth * Rules.IndentationWidth;
        var depth = 0f;
        for (var row = _firstRow; row <= _lastRow; row++)
        {
            if (Rows.LineAt(row) is not { } line) continue;
            var y = _firstY + (row - _firstRow) * LineHeight;
            // An empty line is as deep as the one above it.
            if (IndentationOf(line) is { } own) depth = own;
            for (var x = 0f; x < depth - 1; x += step) Rectangle(MathF.Round(TextLeft + x - _view.Left), y, width, LineHeight, _colors.IndentGuide);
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
        var from = buffer.LineStart(Rows.NearestLineAt(_firstRow));
        var until = buffer.LineEnd(Rows.NearestLineAt(_lastRow));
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

    private void DrawBrackets(int caret)
    {
        var buffer = _document.Buffer;
        var at = (_document, buffer.State, caret);
        if (_bracketsAt != at) (_bracketsAt, _brackets) = (at, TypedPairs.FindMatch(buffer, caret));
        if (_brackets is not { } pair) return;
        Highlight(pair.At, pair.At + 1, _colors.Bracket);
        Highlight(pair.Match, pair.Match + 1, _colors.Bracket);
    }

    /// <summary>A run's ground, on each of its lines in view.</summary>
    private void Highlight(int start, int end, Color color)
    {
        if (start >= end) return;
        var buffer = _document.Buffer;
        for (var row = Math.Max(_firstRow, Rows.RowOf(buffer.LineAt(start))); row <= _lastRow; row++)
        {
            if (Rows.LineAt(row) is not { } line) continue;
            if (buffer.LineStart(line) >= end) break;
            if (buffer.LineEnd(line) < start) continue;
            var left = XInLine(line, Math.Max(start, buffer.LineStart(line)));
            var right = XInLine(line, Math.Min(end, buffer.LineEnd(line)));
            Rectangle(TextLeft + left - _view.Left, _firstY + (row - _firstRow) * LineHeight, right - left, LineHeight, color);
        }
    }

    /// <summary>A bar beside changed and new lines, and a short one where lines went.</summary>
    private void DrawChanges()
    {
        var width = Scaled(Options.ChangeWidth);
        var x = TextLeft - FoldColumns * CharacterWidth - width;
        var (first, last) = (Rows.NearestLineAt(_firstRow), Rows.NearestLineAt(_lastRow));
        var lines = _document.LineCount;
        foreach (var change in _inks.Changes)
        {
            if (change.NewStart > last + 1) break;
            if (change.NewEnd < first) continue;
            var y = change.NewStart < lines ? YOf(change.NewStart) : YOf(lines - 1) + LineHeight;
            if (change.NewCount > 0)
            {
                var end = YOf(Math.Min(change.NewEnd, lines) - 1) + LineHeight;
                Rectangle(x, y, width, end - y, change.OldCount == 0 ? _colors.Added : _colors.Changed);
            }
            else Rectangle(x, y - width / 2, width * 3, width, _colors.Deleted);
        }
    }

    /// <summary>The waves below a line's problems.</summary>
    private void DrawMarks(int line, float y)
    {
        var buffer = _document.Buffer;
        var start = buffer.LineStart(line);
        var end = buffer.LineEnd(line);
        var step = Math.Max(2, Scaled(2));
        for (var index = InkRange.FirstEndingAfter(_inks.Marks, start); index < _inks.Marks.Count && _inks.Marks[index].Start <= end; index++)
        {
            var mark = _inks.Marks[index];
            var left = TextLeft + XInLine(line, Math.Max(mark.Start, start)) - _view.Left;
            var right = Math.Min(TextLeft + XInLine(line, Math.Min(mark.End, end)) - _view.Left, TextLeft + TextWidth);
            var isLow = false;
            for (var x = Math.Max(left, TextLeft); x < right; x += step, isLow = !isLow)
                Rectangle(x, y + LineHeight - step - (isLow ? 0 : step / 2), Math.Min(step, right - x), Math.Max(1, step / 2), _markColors[mark.Ink]);
        }
    }

    /// <summary>Where the problems and the matches are in the whole document, along the scrollbar.</summary>
    private void DrawOverview()
    {
        var buffer = _document.Buffer;
        var width = Scaled(Options.ScrollbarWidth) / 2;
        var height = Math.Max(2, Scaled(2));
        var x = Area.X + Area.Width - width;
        for (var index = 0; index < Math.Min(_matches.Count, MostOverviewMarks); index++) At(_matches[index].Start, _colors.CurrentMatch);
        for (var index = 0; index < Math.Min(_inks.Marks.Count, MostOverviewMarks); index++) At(_inks.Marks[index].Start, _markColors[_inks.Marks[index].Ink]);

        void At(int offset, Color color) =>
            Rectangle(x, Area.Y + (float)Rows.RowOf(buffer.LineAt(offset)) / Rows.RowCount * (Area.Height - height), width, height, color);
    }

    private void DrawLine(int line, float y, bool hasCaret)
    {
        var buffer = _document.Buffer;
        var start = buffer.LineStart(line);
        var text = _characters.AsSpan(0, buffer.LineEnd(line) - start);
        buffer.CopyTo(start, text);
        var composing = hasCaret && _preedit.Length > 0 ? MainCaret.Caret - start : -1;
        var syntax = _inks.Syntax;
        var next = InkRange.FirstEndingAfter(syntax, start);
        var x = TextLeft - _view.Left;
        var right = TextLeft + TextWidth;
        var origin = x;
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

    private Box BoxOf(int caret, int line)
    {
        var x = XInLine(line, caret);
        if (_preedit.Length > 0 && caret == MainCaret.Caret) x = Advance(x, _preedit.AsSpan(0, _preeditCaret));
        var width = Math.Max(1, Scaled(Options.CaretWidth));
        return new Box { X = MathF.Round(TextLeft + x - _view.Left), Y = YOf(line), Width = width, Height = LineHeight };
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
