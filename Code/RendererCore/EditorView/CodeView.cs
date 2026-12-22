// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Buffers;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using Fluxion.Code.EditorCore.Commands;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.EditorCore.Text;
using Fluxion.RendererCore.UI;
using FontFace = Fluxion.RendererCore.Fonts.Font;

namespace Fluxion.Code.RendererCore.EditorView;

public sealed record CodeViewOptions
{
    public int IndentationWidth { get; init; } = 4;
    public int WheelLines { get; init; } = 3;
    public int MinimumLineNumberDigits { get; init; } = 3;
    public float ScrollbarWidth { get; init; } = 12;
    public float MinimumThumbLength { get; init; } = 24;
    public float CaretWidth { get; init; } = 2;
    public TimeSpan MultipleClickInterval { get; init; } = TimeSpan.FromMilliseconds(400);
}

/// <summary>
/// A document drawn a row a line, and only the lines in view: a frame costs what the window shows, however long
/// the file is. Places are in the surface's pixels. Each document keeps its own scroll and colours.
/// </summary>
public sealed unsafe partial class CodeView
{
    private readonly FontFace _font;
    private readonly CodeViewOptions _options;
    private readonly ConditionalWeakTable<EditorDocument, DocumentView> _views = [];
    private EditorDocument _document;
    private DocumentView _view;
    private Box _box;
    private float _scale = 1;
    private float _fontScale;
    private ushort _fontPixels;
    private float _lineHeight;
    private float _characterWidth;
    private float _gutter;
    private Drag _drag;
    private float _dragOffset;
    private float _pointerX;
    private float _pointerY;
    private int _clicks;
    private int _clickOffset;
    private long _clickedAt;
    private string _preedit = string.Empty;
    private int _preeditCaret;

    public CodeView(FontFace font, EditorDocument document, CodeViewOptions? options = null)
    {
        _font = font;
        _options = options ?? new CodeViewOptions();
        _document = document;
        _view = ViewOf(document);
    }

    private enum Drag { None, Text, Rows, Columns }

    public EditorDocument Document
    {
        get => _document;
        set
        {
            _document = value;
            _view = ViewOf(value);
            _drag = Drag.None;
            _preedit = string.Empty;
        }
    }

    /// <summary>Whether the last frame has to be followed by another: a drag past the edge goes on scrolling.</summary>
    public bool NeedsFrame { get; private set; }

    public Box CaretBox { get; private set; }

    /// <summary>The first line in view, from nought.</summary>
    public int FirstLine => (int)_view.Top;

    private float TextLeft => _box.X + _gutter;
    private float TextWidth => Math.Max(1, _box.Width - _gutter - Scaled(_options.ScrollbarWidth));
    private float TextHeight => Math.Max(1, _box.Height - (MostLeft > 0 ? Scaled(_options.ScrollbarWidth) : 0));
    private float RowsInView => TextHeight / Math.Max(1, _lineHeight);
    private float MostTop => _document.Buffer.LineCount - 1;
    private float MostLeft => Math.Max(0, (_document.Buffer.LongestLine + 2) * _characterWidth - TextWidth);

    private DocumentView ViewOf(EditorDocument document) => _views.GetValue(document, static made => new DocumentView(made.Buffer));

    private float Scaled(float length) => MathF.Round(length * _scale);

    /// <summary>Whether the pointer is on the text, where its shape is a beam.</summary>
    public bool IsOverText(float x, float y) => x >= TextLeft && x < TextLeft + TextWidth && y >= _box.Y && y < _box.Y + TextHeight;

    public bool Perform(EditorCommand command, bool extendSelection = false)
    {
        var buffer = _document.Buffer;
        var rows = command switch
        {
            EditorCommand.Up => -1,
            EditorCommand.Down => 1,
            EditorCommand.PageUp => -Math.Max(1, (int)RowsInView - 1),
            EditorCommand.PageDown => Math.Max(1, (int)RowsInView - 1),
            _ => 0,
        };
        _view.Reveal = true;
        if (rows == 0)
        {
            _view.WantedX = null;
            return _document.Perform(command, extendSelection, _options.IndentationWidth);
        }

        var line = buffer.LineAt(buffer.Caret);
        var wanted = _view.WantedX ??= XInLine(line, buffer.Caret);
        var to = line + rows;
        if (command is EditorCommand.PageUp or EditorCommand.PageDown) _view.Top += rows;
        var offset = to < 0 ? 0 : to >= buffer.LineCount && line == buffer.LineCount - 1
            ? buffer.Length : OffsetInLine(Math.Min(to, buffer.LineCount - 1), wanted, nearest: true);
        buffer.MoveTo(offset, extendSelection);
        return true;
    }

    public bool Insert(string text, bool typed = false)
    {
        _view.WantedX = null;
        _view.Reveal = true;
        return _document.Insert(text, typed);
    }

    public bool Replace(int start, int length, string text)
    {
        _view.WantedX = null;
        _view.Reveal = true;
        return _document.Replace(start, length, text);
    }

    public void Select(int anchor, int caret)
    {
        _document.Buffer.Select(anchor, caret);
        _view.WantedX = null;
        _view.Reveal = true;
    }

    /// <summary>What an input method is composing: shown at the caret, and not yet the document's.</summary>
    public void SetPreedit(string text, int caret)
    {
        _preedit = _document.IsReadOnly ? string.Empty : text;
        _preeditCaret = Math.Clamp(caret, 0, _preedit.Length);
        _view.Reveal = true;
    }

    public void SetClassifications(IEnumerable<SourceClassification> classifications) =>
        InkRange.Read(classifications, _document.Buffer.Length, _view.Syntax);

    public void Wheel(float x, float y)
    {
        _view.Top -= y * _options.WheelLines;
        _view.Left -= x * _options.WheelLines * _characterWidth;
        ClampScroll();
    }

    public void Press(float x, float y, bool extendSelection)
    {
        if (_lineHeight <= 0) return;
        (_pointerX, _pointerY) = (x, y);
        if (RowsThumb() is { } rows && x >= rows.X)
        {
            _drag = Drag.Rows;
            _dragOffset = y >= rows.Y && y < rows.Y + rows.Height ? y - rows.Y : rows.Height / 2;
            DragTo(x, y);
            return;
        }

        if (ColumnsThumb() is { } columns && y >= columns.Y && x >= TextLeft)
        {
            _drag = Drag.Columns;
            _dragOffset = x >= columns.X && x < columns.X + columns.Width ? x - columns.X : columns.Width / 2;
            DragTo(x, y);
            return;
        }

        var offset = NearestOffset(x, y);
        var repeated = offset == _clickOffset && Stopwatch.GetElapsedTime(_clickedAt) <= _options.MultipleClickInterval;
        _clicks = extendSelection || !repeated ? 1 : _clicks % 3 + 1;
        _clickOffset = offset;
        _clickedAt = Stopwatch.GetTimestamp();
        _drag = Drag.Text;
        SelectTo(offset, extendSelection);
    }

    public void DragTo(float x, float y)
    {
        (_pointerX, _pointerY) = (x, y);
        switch (_drag)
        {
            case Drag.Rows when RowsThumb() is { } thumb:
                _view.Top = (y - _dragOffset - _box.Y) / Math.Max(1, _box.Height - thumb.Height) * MostTop;
                ClampScroll();
                break;
            case Drag.Columns when ColumnsThumb() is { } thumb:
                _view.Left = (x - _dragOffset - TextLeft) / Math.Max(1, TextWidth - thumb.Width) * MostLeft;
                ClampScroll();
                break;
            case Drag.Text:
                SelectTo(NearestOffset(x, y), extendSelection: true);
                break;
        }
    }

    public void Release() => _drag = Drag.None;

    /// <summary>Where a character starts, whether or not it is in view.</summary>
    public (float X, float Y) PointAt(int offset)
    {
        var line = _document.Buffer.LineAt(offset);
        return (TextLeft + XInLine(line, offset) - _view.Left, _box.Y + (line - _view.Top) * _lineHeight);
    }

    /// <summary>The character under a point, or null where there is none.</summary>
    public int? OffsetAtPoint(float x, float y)
    {
        if (_lineHeight <= 0 || !IsOverText(x, y)) return null;
        var line = (int)MathF.Floor((y - _box.Y) / _lineHeight + _view.Top);
        if (line >= _document.Buffer.LineCount) return null;
        var offset = OffsetInLine(line, x - TextLeft + _view.Left, nearest: false);
        return offset < _document.Buffer.LineEnd(line) ? offset : null;
    }

    private void SelectTo(int offset, bool extendSelection)
    {
        var buffer = _document.Buffer;
        _view.WantedX = null;
        if (_clicks < 2)
        {
            buffer.MoveTo(offset, extendSelection);
            return;
        }

        // The word or the line that was clicked stays selected whichever way the drag goes.
        var (from, until) = UnitAt(_clickOffset);
        var (start, end) = UnitAt(offset);
        if (start < from) buffer.Select(until, start);
        else buffer.Select(from, Math.Max(until, end));

        (int Start, int End) UnitAt(int at)
        {
            if (_clicks == 2) return buffer.WordAt(at);
            var line = buffer.LineAt(at);
            return (buffer.LineStart(line), Math.Min(buffer.LineEnd(line) + 1, buffer.Length));
        }
    }

    private int NearestOffset(float x, float y)
    {
        var line = (int)Math.Clamp(MathF.Floor((y - _box.Y) / _lineHeight + _view.Top), 0, _document.Buffer.LineCount - 1);
        return OffsetInLine(line, x - TextLeft + _view.Left, nearest: true);
    }

    private void ClampScroll()
    {
        _view.Top = Math.Clamp(_view.Top, 0, MostTop);
        _view.Left = Math.Clamp(_view.Left, 0, MostLeft);
    }

    private int OffsetInLine(int line, float wanted, bool nearest)
    {
        var buffer = _document.Buffer;
        var at = buffer.LineStart(line);
        var end = buffer.LineEnd(line);
        var x = 0f;
        Span<char> element = stackalloc char[64];
        while (at < end)
        {
            var next = Math.Min(buffer.NextTextElement(at), end);
            var characters = element[..Math.Min(element.Length, next - at)];
            buffer.CopyTo(at, characters);
            var right = Advance(x, characters);
            if (wanted < (nearest ? (x + right) / 2 : right)) return at;
            (at, x) = (next, right);
        }

        return end;
    }

    private float XInLine(int line, int offset)
    {
        var start = _document.Buffer.LineStart(line);
        var characters = ArrayPool<char>.Shared.Rent(Math.Max(1, offset - start));
        var run = characters.AsSpan(0, offset - start);
        _document.Buffer.CopyTo(start, run);
        var x = Advance(0, run);
        ArrayPool<char>.Shared.Return(characters);
        return x;
    }

    /// <summary>Where a run that starts <paramref name="x"/> into its line ends: a tab reaches the next stop.</summary>
    private float Advance(float x, ReadOnlySpan<char> run)
    {
        while (!run.IsEmpty)
        {
            var tab = run.IndexOf('\t');
            var words = tab < 0 ? run : run[..tab];
            if (!words.IsEmpty) x += WidthOf(words);
            if (tab < 0) break;
            x = NextTabStop(x);
            run = run[(tab + 1)..];
        }

        return x;
    }

    private float NextTabStop(float x)
    {
        var stop = _characterWidth * _options.IndentationWidth;
        return stop <= 0 ? x : (MathF.Floor((x + stop / 1000) / stop) + 1) * stop;
    }

    private float WidthOf(ReadOnlySpan<char> run)
    {
        var most = Encoding.UTF8.GetMaxByteCount(run.Length);
        var rented = most > 512 ? ArrayPool<byte>.Shared.Rent(most) : null;
        var bytes = rented ?? stackalloc byte[512];
        var width = _font.Measure(_fontScale, bytes[..Encoding.UTF8.GetBytes(run, bytes)]);
        if (rented is not null) ArrayPool<byte>.Shared.Return(rented);
        return width;
    }

    /// <summary>What the view keeps of one document.</summary>
    private sealed class DocumentView
    {
        public float Top;
        public float Left;
        public float? WantedX;
        public bool Reveal;
        public readonly List<InkRange> Syntax = [];

        public DocumentView(EditorBuffer buffer) => buffer.Changed += change =>
            InkRange.Follow(Syntax, change, extendsWord: change.Inserted > 0 && char.IsLetterOrDigit(buffer[change.Start]));
    }
}
