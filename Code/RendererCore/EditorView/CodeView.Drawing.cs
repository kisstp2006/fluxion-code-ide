// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Commands;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.RendererCore.EditorView;

public sealed partial class CodeView
{
    private const int MostLineNumberDigits = 11;
    private const int MostOverviewMarks = 1000;
    private char[] _characters = [];
    private Color _textColor;
    private readonly Color[] _markColors = new Color[(int)MarkKind.Error + 1];

    protected override void Draw(Ui ui, bool isFocused, bool isCaretLit)
    {
        Measure();
        ScrollForFrame();
        ReadColors(ui);

        var buffer = _document.Buffer;
        var first = (int)_view.Top;
        var top = Area.Y - MathF.Round((_view.Top - first) * LineHeight);
        var last = Math.Min(buffer.LineCount - 1, first + (int)MathF.Ceiling(RowsInView));
        ReserveText(first, last);

        var caretLine = buffer.LineAt(buffer.Caret);
        Scissor(Area);
        if (Options.ShowCurrentLine && !buffer.HasSelection && caretLine >= first && caretLine <= last)
            Rectangle(Area.X, top + (caretLine - first) * LineHeight, Area.Width, LineHeight, _colors.CurrentLine);

        Scissor(new Box { X = TextLeft, Y = Area.Y, Width = TextWidth, Height = TextHeight });
        if (Options.ShowIndentGuides) DrawIndentGuides(first, last, top);
        DrawMatches(first, last, top);
        DrawBrackets(first, last, top);
        for (var line = first; line <= last; line++)
        {
            var y = top + (line - first) * LineHeight;
            DrawSelection(line, y);
            DrawLine(line, y, line == caretLine);
            DrawMarks(line, y);
        }

        PlaceCaret(caretLine, top + (caretLine - first) * LineHeight);
        if (isFocused && isCaretLit) Rectangle(CaretBox.X, CaretBox.Y, CaretBox.Width, CaretBox.Height, _textColor);
        EndScissor();

        for (var line = first; Options.ShowLineNumbers && line <= last; line++)
            DrawLineNumber(line, top + (line - first) * LineHeight, line == caretLine ? _colors.CurrentLineNumber : _colors.LineNumber);
        DrawChanges(first, last, top);
        if (RowsThumb() is { } rows) DrawThumb(rows, Scaled(Options.ScrollbarInset));
        if (ColumnsThumb() is { } columns) DrawThumb(columns, Scaled(Options.ScrollbarInset));
        DrawOverview();
        EndScissor();
    }

    private void Measure()
    {
        MeasureFont(Options.FontSize, Options.LineSpacing);
        var digits = Options.MinimumLineNumberDigits;
        for (var lines = _document.Buffer.LineCount; lines >= Math.Pow(10, digits);) digits++;
        _gutter = MathF.Ceiling((Options.ShowLineNumbers ? digits + 3 : 1) * CharacterWidth);
    }

    private void ScrollForFrame()
    {
        NeedsFrame = false;
        if (_drag == Drag.Text && (_pointerY < Area.Y || _pointerY >= Area.Y + TextHeight ||
            _pointerX < TextLeft && _view.Left > 0 || _pointerX >= TextLeft + TextWidth && _view.Left < MostLeft))
        {
            if (_pointerY < Area.Y) _view.Top--;
            else if (_pointerY >= Area.Y + TextHeight) _view.Top++;
            if (_pointerX < TextLeft) _view.Left -= CharacterWidth;
            else if (_pointerX >= TextLeft + TextWidth) _view.Left += CharacterWidth;
            NeedsFrame = true;
            ClampScroll();
            SelectTo(NearestOffset(_pointerX, _pointerY), extendSelection: true);
        }

        ClampScroll();
        if (!_view.Reveal) return;
        _view.Reveal = false;
        var buffer = _document.Buffer;
        var line = buffer.LineAt(buffer.Caret);
        var isInView = line >= _view.Top && line + 1 <= _view.Top + RowsInView;
        if (_view.RevealInMiddle && !isInView) _view.Top = Math.Max(0, line - RowsInView / 3);
        _view.RevealInMiddle = false;
        if (line < _view.Top) _view.Top = line;
        else if (line + 1 > _view.Top + RowsInView) _view.Top = Math.Max(0, line + 1 - RowsInView);

        var x = XInLine(line, buffer.Caret);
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

    private void ReserveText(int first, int last)
    {
        var buffer = _document.Buffer;
        var longest = 0;
        for (var line = first; line <= last; line++) longest = Math.Max(longest, buffer.LineEnd(line) - buffer.LineStart(line));
        var characters = buffer.LineEnd(last) - buffer.LineStart(first) + _preedit.Length;
        ReserveText(characters + (last - first + 1) * MostLineNumberDigits);
        if (_characters.Length < longest) _characters = new char[longest * 2];
    }

    private void DrawSelection(int line, float y)
    {
        var buffer = _document.Buffer;
        var from = Math.Min(buffer.Anchor, buffer.Caret);
        var until = Math.Max(buffer.Anchor, buffer.Caret);
        var start = buffer.LineStart(line);
        var end = buffer.LineEnd(line);
        if (from == until || until <= start && line != buffer.LineAt(from) || from > end) return;
        var left = XInLine(line, Math.Max(from, start));
        var right = XInLine(line, Math.Min(until, end));
        // A selected line break shows as a sliver past the line's end.
        if (until > end) right += CharacterWidth / 2;
        Rectangle(TextLeft + left - _view.Left, y, right - left, LineHeight, _colors.Selection);
    }

    private void DrawIndentGuides(int first, int last, float top)
    {
        var width = Math.Max(1, Scaled(1));
        var step = CharacterWidth * Rules.IndentationWidth;
        var depth = 0f;
        for (var line = first; line <= last; line++)
        {
            var y = top + (line - first) * LineHeight;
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

    private void DrawMatches(int first, int last, float top)
    {
        var buffer = _document.Buffer;
        var from = buffer.LineStart(first);
        var until = buffer.LineEnd(last);
        for (var index = FirstMatchEndingAfter(from); index < _matches.Count && _matches[index].Start <= until; index++)
            Highlight(_matches[index].Start, Math.Min(_matches[index].End, buffer.Length), first, last, top,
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

    private void DrawBrackets(int first, int last, float top)
    {
        var buffer = _document.Buffer;
        var at = (_document, buffer.State, buffer.Caret);
        if (_bracketsAt != at) (_bracketsAt, _brackets) = (at, TypedPairs.FindMatch(buffer, buffer.Caret));
        if (_brackets is not { } pair) return;
        Highlight(pair.At, pair.At + 1, first, last, top, _colors.Bracket);
        Highlight(pair.Match, pair.Match + 1, first, last, top, _colors.Bracket);
    }

    /// <summary>A run's ground, on each of its lines in view.</summary>
    private void Highlight(int start, int end, int first, int last, float top, Color color)
    {
        if (start >= end) return;
        var buffer = _document.Buffer;
        for (var line = Math.Max(first, buffer.LineAt(start)); line <= last && buffer.LineStart(line) < end; line++)
        {
            var left = XInLine(line, Math.Max(start, buffer.LineStart(line)));
            var right = XInLine(line, Math.Min(end, buffer.LineEnd(line)));
            Rectangle(TextLeft + left - _view.Left, top + (line - first) * LineHeight, right - left, LineHeight, color);
        }
    }

    /// <summary>A bar beside changed and new lines, and a short one where lines went.</summary>
    private void DrawChanges(int first, int last, float top)
    {
        var width = Scaled(Options.ChangeWidth);
        var x = TextLeft - CharacterWidth;
        foreach (var change in _view.Changes)
        {
            if (change.NewStart > last + 1) break;
            if (change.NewEnd < first) continue;
            var y = top + (change.NewStart - first) * LineHeight;
            if (change.NewCount > 0) Rectangle(x, y, width, change.NewCount * LineHeight, change.OldCount == 0 ? _colors.Added : _colors.Changed);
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
        for (var index = InkRange.FirstEndingAfter(_view.Marks, start); index < _view.Marks.Count && _view.Marks[index].Start <= end; index++)
        {
            var mark = _view.Marks[index];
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
        for (var index = 0; index < Math.Min(_view.Marks.Count, MostOverviewMarks); index++) At(_view.Marks[index].Start, _markColors[_view.Marks[index].Ink]);

        void At(int offset, Color color) =>
            Rectangle(x, Area.Y + (float)buffer.LineAt(offset) / buffer.LineCount * (Area.Height - height), width, height, color);
    }

    private void DrawLine(int line, float y, bool hasCaret)
    {
        var buffer = _document.Buffer;
        var start = buffer.LineStart(line);
        var text = _characters.AsSpan(0, buffer.LineEnd(line) - start);
        buffer.CopyTo(start, text);
        var composing = hasCaret && _preedit.Length > 0 ? buffer.Caret - start : -1;
        var syntax = _view.Syntax;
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
        var x = Area.X + _gutter - (length + 2) * CharacterWidth;
        Text(digits[..length], ref x, y, color);
    }

    private void PlaceCaret(int line, float y)
    {
        var x = XInLine(line, _document.Buffer.Caret);
        if (_preedit.Length > 0) x = Advance(x, _preedit.AsSpan(0, _preeditCaret));
        var width = Math.Max(1, Scaled(Options.CaretWidth));
        CaretBox = new Box { X = MathF.Round(TextLeft + x - _view.Left), Y = y, Width = width, Height = LineHeight };
    }

    private Box? RowsThumb()
    {
        if (MostTop <= 0 || _document.Buffer.LineCount <= RowsInView) return null;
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
