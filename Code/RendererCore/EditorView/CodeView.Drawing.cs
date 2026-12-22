// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Buffers;
using System.Text;
using Fluxion.Code.EditorCore.Commands;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.RendererCore.EditorView;

public sealed unsafe partial class CodeView
{
    private const int MostBytesPerCharacter = 3;
    private const int MostLineNumberDigits = 11;
    private const int MostOverviewMarks = 1000;
    private float _textTop;
    private byte[] _bytes = [];
    private int _byteCount;
    private char[] _characters = [];
    private List<Command> _output = [];
    private Command _slot;

    private Color _textColor, _thumbColor;
    private readonly Color[] _markColors = new Color[(int)MarkKind.Error + 1];

    /// <summary>Draws where <paramref name="slot"/> is. The text the commands point at stays until the next call.</summary>
    internal void Draw(List<Command> output, in Command slot, Ui ui, float scale, bool caretShown)
    {
        _output = output;
        _slot = slot;
        _box = slot.Box;
        Measure(scale);
        ScrollForFrame();
        ReadColors(ui);

        var buffer = _document.Buffer;
        var first = (int)_view.Top;
        var top = _box.Y - MathF.Round((_view.Top - first) * _lineHeight);
        var last = Math.Min(buffer.LineCount - 1, first + (int)MathF.Ceiling(RowsInView));
        ReserveText(first, last);

        var caretLine = buffer.LineAt(buffer.Caret);
        Scissor(_box);
        if (Options.ShowCurrentLine && !buffer.HasSelection && caretLine >= first && caretLine <= last)
            Rectangle(_box.X, top + (caretLine - first) * _lineHeight, _box.Width, _lineHeight, _colors.CurrentLine);

        Scissor(new Box { X = TextLeft, Y = _box.Y, Width = TextWidth, Height = TextHeight });
        if (Options.ShowIndentGuides) DrawIndentGuides(first, last, top);
        DrawMatches(first, last, top);
        DrawBrackets(first, last, top);
        for (var line = first; line <= last; line++)
        {
            var y = top + (line - first) * _lineHeight;
            DrawSelection(line, y);
            DrawLine(line, y, line == caretLine);
            DrawMarks(line, y);
        }

        PlaceCaret(caretLine, top + (caretLine - first) * _lineHeight);
        if (caretShown) Rectangle(CaretBox.X, CaretBox.Y, CaretBox.Width, CaretBox.Height, _textColor);
        EndScissor();

        for (var line = first; Options.ShowLineNumbers && line <= last; line++)
            DrawLineNumber(line, top + (line - first) * _lineHeight, line == caretLine ? _colors.CurrentLineNumber : _colors.LineNumber);
        if (RowsThumb() is { } rows) DrawThumb(rows);
        if (ColumnsThumb() is { } columns) DrawThumb(columns);
        DrawOverview();
        EndScissor();
    }

    private void Measure(float scale)
    {
        _scale = scale;
        _fontPixels = (ushort)Math.Max(1, MathF.Round(Options.FontSize * scale));
        _fontScale = _font.ScaleFor(_fontPixels);
        _lineHeight = MathF.Ceiling(_font.LineHeight(_fontScale) * Options.LineSpacing);
        _textTop = MathF.Round((_lineHeight - _font.LineHeight(_fontScale)) / 2);
        _characterWidth = _font.Measure(_fontScale, "0"u8);
        var digits = Options.MinimumLineNumberDigits;
        for (var lines = _document.Buffer.LineCount; lines >= Math.Pow(10, digits);) digits++;
        _gutter = MathF.Ceiling((Options.ShowLineNumbers ? digits + 3 : 1) * _characterWidth);
    }

    private void ScrollForFrame()
    {
        NeedsFrame = false;
        if (_drag == Drag.Text && (_pointerY < _box.Y || _pointerY >= _box.Y + TextHeight ||
            _pointerX < TextLeft && _view.Left > 0 || _pointerX >= TextLeft + TextWidth && _view.Left < MostLeft))
        {
            if (_pointerY < _box.Y) _view.Top--;
            else if (_pointerY >= _box.Y + TextHeight) _view.Top++;
            if (_pointerX < TextLeft) _view.Left -= _characterWidth;
            else if (_pointerX >= TextLeft + TextWidth) _view.Left += _characterWidth;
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
        var room = _characterWidth * 2;
        if (x < _view.Left + room) _view.Left = Math.Max(0, x - room);
        else if (x > _view.Left + TextWidth - room) _view.Left = x - TextWidth + room;
    }

    private void ReadColors(Ui ui)
    {
        _textColor = ui.Ink((byte)Inks.Text);
        _thumbColor = ui.Ink((byte)Inks.Scrollbar);
        _markColors[(int)MarkKind.Info] = ui.Ink((byte)Inks.Accent);
        _markColors[(int)MarkKind.Warning] = ui.Ink((byte)Inks.Warning);
        _markColors[(int)MarkKind.Error] = ui.Ink((byte)Inks.Bad);
    }

    /// <summary>Room for every byte the frame draws, taken first: the commands point into it.</summary>
    private void ReserveText(int first, int last)
    {
        var buffer = _document.Buffer;
        var longest = 0;
        for (var line = first; line <= last; line++) longest = Math.Max(longest, buffer.LineEnd(line) - buffer.LineStart(line));
        var characters = buffer.LineEnd(last) - buffer.LineStart(first) + _preedit.Length;
        var needed = characters * MostBytesPerCharacter + (last - first + 1) * MostLineNumberDigits;
        if (_bytes.Length < needed) _bytes = GC.AllocateUninitializedArray<byte>(needed * 2, pinned: true);
        if (_characters.Length < longest) _characters = new char[longest * 2];
        _byteCount = 0;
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
        if (until > end) right += _characterWidth / 2;
        Rectangle(TextLeft + left - _view.Left, y, right - left, _lineHeight, _colors.Selection);
    }

    private void DrawIndentGuides(int first, int last, float top)
    {
        var width = Math.Max(1, Scaled(1));
        var step = _characterWidth * Rules.IndentationWidth;
        var depth = 0f;
        for (var line = first; line <= last; line++)
        {
            var y = top + (line - first) * _lineHeight;
            // An empty line is as deep as the one above it.
            if (IndentationOf(line) is { } own) depth = own;
            for (var x = 0f; x < depth - 1; x += step) Rectangle(MathF.Round(TextLeft + x - _view.Left), y, width, _lineHeight, _colors.IndentGuide);
        }
    }

    /// <summary>How far in a line's text starts, or null for a line without any.</summary>
    private float? IndentationOf(int line)
    {
        var buffer = _document.Buffer;
        var x = 0f;
        for (var offset = buffer.LineStart(line); offset < buffer.LineEnd(line); offset++)
        {
            if (buffer[offset] == ' ') x += _characterWidth;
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
            Rectangle(TextLeft + left - _view.Left, top + (line - first) * _lineHeight, right - left, _lineHeight, color);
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
                Rectangle(x, y + _lineHeight - step - (isLow ? 0 : step / 2), Math.Min(step, right - x), Math.Max(1, step / 2), _markColors[mark.Ink]);
        }
    }

    /// <summary>Where the problems and the matches are in the whole document, along the scrollbar.</summary>
    private void DrawOverview()
    {
        var buffer = _document.Buffer;
        var width = Scaled(Options.ScrollbarWidth) / 2;
        var height = Math.Max(2, Scaled(2));
        var x = _box.X + _box.Width - width;
        for (var index = 0; index < Math.Min(_matches.Count, MostOverviewMarks); index++) At(_matches[index].Start, _colors.CurrentMatch);
        for (var index = 0; index < Math.Min(_view.Marks.Count, MostOverviewMarks); index++) At(_view.Marks[index].Start, _markColors[_view.Marks[index].Ink]);

        void At(int offset, Color color) =>
            Rectangle(x, _box.Y + (float)buffer.LineAt(offset) / buffer.LineCount * (_box.Height - height), width, height, color);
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
                Rectangle(from, y + _lineHeight - Scaled(1), x - from, Scaled(1), _textColor);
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
        var x = _box.X + _gutter - (length + 2) * _characterWidth;
        Text(digits[..length], ref x, y, color);
    }

    private void PlaceCaret(int line, float y)
    {
        var x = XInLine(line, _document.Buffer.Caret);
        if (_preedit.Length > 0) x = Advance(x, _preedit.AsSpan(0, _preeditCaret));
        var width = Math.Max(1, Scaled(Options.CaretWidth));
        CaretBox = new Box { X = MathF.Round(TextLeft + x - _view.Left), Y = y, Width = width, Height = _lineHeight };
    }

    private Box? RowsThumb()
    {
        if (MostTop <= 0 || _document.Buffer.LineCount <= RowsInView) return null;
        var width = Scaled(Options.ScrollbarWidth);
        var length = Math.Clamp(_box.Height * RowsInView / (MostTop + RowsInView), Math.Min(Scaled(Options.MinimumThumbLength), _box.Height), _box.Height);
        return new Box { X = _box.X + _box.Width - width, Y = _box.Y + _view.Top / MostTop * (_box.Height - length), Width = width, Height = length };
    }

    private Box? ColumnsThumb()
    {
        var most = MostLeft;
        if (most <= 0) return null;
        var height = Scaled(Options.ScrollbarWidth);
        var length = Math.Clamp(TextWidth * TextWidth / (most + TextWidth), Math.Min(Scaled(Options.MinimumThumbLength), TextWidth), TextWidth);
        return new Box
        {
            X = TextLeft + Math.Min(1, _view.Left / most) * (TextWidth - length), Y = _box.Y + _box.Height - height,
            Width = length, Height = height,
        };
    }

    private void Text(ReadOnlySpan<char> run, ref float x, float y, Color color)
    {
        if (run.IsEmpty) return;
        var bytes = _bytes.AsSpan(_byteCount);
        var length = Encoding.UTF8.GetBytes(run, bytes);
        var width = _font.Measure(_fontScale, bytes[..length]);
        if (x + width > _box.X)
        {
            // The array is pinned for its life, so its address outlives this statement.
            byte* text;
            fixed (byte* start = bytes) text = start;
            var command = At(CommandKind.Text, new Box { X = x, Y = y + _textTop, Width = width, Height = _lineHeight });
            command.As.Text = new TextCommand
            {
                Text = text, Len = (uint)length, Color = color, FontSize = _fontPixels, Font = InterfaceFonts.CodeSlot,
            };
            _output.Add(command);
            _byteCount += length;
        }

        x += width;
    }

    /// <summary>A thumb is thinner than the room it is taken by.</summary>
    private void DrawThumb(Box room)
    {
        var inset = Scaled(Options.ScrollbarInset);
        var (width, height) = (room.Width - inset * 2, room.Height - inset * 2);
        Rectangle(room.X + inset, room.Y + inset, width, height, _thumbColor, Math.Min(width, height) / 2);
    }

    private void Rectangle(float x, float y, float width, float height, Color color, float radius = 0)
    {
        if (width <= 0 || height <= 0) return;
        var command = At(CommandKind.Rectangle, new Box { X = x, Y = y, Width = width, Height = height });
        command.As.Rectangle = new RectangleCommand { Color = color, CornerRadius = Corners.All(radius) };
        _output.Add(command);
    }

    private void Scissor(Box box) => _output.Add(At(CommandKind.ScissorStart, box));

    private void EndScissor() => _output.Add(At(CommandKind.ScissorEnd, _box));

    private Command At(int kind, Box box) =>
        new() { Kind = (byte)kind, Box = box, Transform = _slot.Transform, Id = _slot.Id, ZIndex = _slot.ZIndex };
}
