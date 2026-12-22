// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Buffers;
using System.Text;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.RendererCore.EditorView;

public sealed unsafe partial class CodeView
{
    private const int MostBytesPerCharacter = 3;
    private const int MostLineNumberDigits = 11;
    private byte[] _bytes = [];
    private int _byteCount;
    private char[] _characters = [];
    private List<Command> _output = [];
    private Command _slot;

    private Color _selectedColor, _textColor, _dimColor, _currentLineColor, _thumbColor;

    /// <summary>Draws where <paramref name="slot"/> is. The text the commands point at stays until the next call.</summary>
    internal void Draw(List<Command> output, in Command slot, Ui ui, ushort fontSize, float scale, bool caretShown)
    {
        _output = output;
        _slot = slot;
        _box = slot.Box;
        Measure(fontSize, scale);
        ScrollForFrame();
        ReadColors(ui);

        var buffer = _document.Buffer;
        var first = (int)_view.Top;
        var top = _box.Y - MathF.Round((_view.Top - first) * _lineHeight);
        var last = Math.Min(buffer.LineCount - 1, first + (int)MathF.Ceiling(RowsInView));
        ReserveText(first, last);

        var caretLine = buffer.LineAt(buffer.Caret);
        Scissor(_box);
        if (!buffer.HasSelection && caretLine >= first && caretLine <= last)
            Rectangle(_box.X, top + (caretLine - first) * _lineHeight, _box.Width, _lineHeight, _currentLineColor);

        Scissor(new Box { X = TextLeft, Y = _box.Y, Width = TextWidth, Height = TextHeight });
        for (var line = first; line <= last; line++)
        {
            var y = top + (line - first) * _lineHeight;
            DrawSelection(line, y);
            DrawLine(line, y, line == caretLine);
        }

        PlaceCaret(caretLine, top + (caretLine - first) * _lineHeight);
        if (caretShown) Rectangle(CaretBox.X, CaretBox.Y, CaretBox.Width, CaretBox.Height, _textColor);
        EndScissor();

        for (var line = first; line <= last; line++)
            DrawLineNumber(line, top + (line - first) * _lineHeight, line == caretLine ? _textColor : _dimColor);
        if (RowsThumb() is { } rows) Rectangle(rows.X, rows.Y, rows.Width, rows.Height, _thumbColor);
        if (ColumnsThumb() is { } columns) Rectangle(columns.X, columns.Y, columns.Width, columns.Height, _thumbColor);
        EndScissor();
    }

    private void Measure(ushort fontSize, float scale)
    {
        _scale = scale;
        _fontPixels = (ushort)Math.Max(1, MathF.Round(fontSize * scale));
        _fontScale = _font.ScaleFor(_fontPixels);
        _lineHeight = MathF.Ceiling(_font.LineHeight(_fontScale));
        _characterWidth = _font.Measure(_fontScale, "0"u8);
        var digits = _options.MinimumLineNumberDigits;
        for (var lines = _document.Buffer.LineCount; lines >= Math.Pow(10, digits);) digits++;
        _gutter = MathF.Ceiling((digits + 2) * _characterWidth);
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
        _dimColor = ui.Ink((byte)Inks.DimText);
        _selectedColor = ui.Ink((byte)Inks.Selected);
        _currentLineColor = ui.Ink((byte)Inks.FieldHover);
        _thumbColor = ui.Ink((byte)Inks.Scrollbar);
        for (var ink = 0; ink < _inks.Length; ink++) _inks[ink] = ui.Ink((byte)ink);
    }

    private readonly Color[] _inks = new Color[Inks.Count];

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
        Rectangle(TextLeft + left - _view.Left, y, right - left, _lineHeight, _selectedColor);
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
                    color = _inks[range.Ink];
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
        var x = _box.X + _gutter - (length + 1) * _characterWidth;
        Text(digits[..length], ref x, y, color);
    }

    private void PlaceCaret(int line, float y)
    {
        var x = XInLine(line, _document.Buffer.Caret);
        if (_preedit.Length > 0) x = Advance(x, _preedit.AsSpan(0, _preeditCaret));
        var width = Math.Max(1, Scaled(_options.CaretWidth));
        CaretBox = new Box { X = MathF.Round(TextLeft + x - _view.Left), Y = y, Width = width, Height = _lineHeight };
    }

    private Box? RowsThumb()
    {
        if (MostTop <= 0 || _document.Buffer.LineCount <= RowsInView) return null;
        var width = Scaled(_options.ScrollbarWidth);
        var length = Math.Clamp(_box.Height * RowsInView / (MostTop + RowsInView), Math.Min(Scaled(_options.MinimumThumbLength), _box.Height), _box.Height);
        return new Box { X = _box.X + _box.Width - width, Y = _box.Y + _view.Top / MostTop * (_box.Height - length), Width = width, Height = length };
    }

    private Box? ColumnsThumb()
    {
        var most = MostLeft;
        if (most <= 0) return null;
        var height = Scaled(_options.ScrollbarWidth);
        var length = Math.Clamp(TextWidth * TextWidth / (most + TextWidth), Math.Min(Scaled(_options.MinimumThumbLength), TextWidth), TextWidth);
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
            var command = At(CommandKind.Text, new Box { X = x, Y = y, Width = width, Height = _lineHeight });
            command.As.Text = new TextCommand { Text = text, Len = (uint)length, Color = color, FontSize = _fontPixels };
            _output.Add(command);
            _byteCount += length;
        }

        x += width;
    }

    private void Rectangle(float x, float y, float width, float height, Color color)
    {
        if (width <= 0 || height <= 0) return;
        var command = At(CommandKind.Rectangle, new Box { X = x, Y = y, Width = width, Height = height });
        command.As.Rectangle = new RectangleCommand { Color = color };
        _output.Add(command);
    }

    private void Scissor(Box box) => _output.Add(At(CommandKind.ScissorStart, box));

    private void EndScissor() => _output.Add(At(CommandKind.ScissorEnd, _box));

    private Command At(int kind, Box box) =>
        new() { Kind = (byte)kind, Box = box, Transform = _slot.Transform, Id = _slot.Id, ZIndex = _slot.ZIndex };
}
