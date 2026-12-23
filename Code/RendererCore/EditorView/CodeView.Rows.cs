// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Buffers;
using System.Text;
using Fluxion.Code.EditorCore.Text;

namespace Fluxion.Code.RendererCore.EditorView;

/// <summary>Where letters are: a line may go on in several rows, and something may be drawn between its letters.</summary>
public sealed partial class CodeView
{
    /// <summary>A row has room for so many letters at least, however narrow the window is.</summary>
    private const int LeastWrapColumns = 20;
    /// <summary>The caret after the last letter needs room too.</summary>
    private const int CaretColumns = 1;

    /// <summary>Squares between the letters may make a line this much longer than its letters do.</summary>
    private const int InsetColumns = 8;

    /// <summary>What lines are wrapped for.</summary>
    private readonly record struct WrapFit(float Columns, int TabWidth, float FontScale, Insets? Insets);

    /// <summary>What of a line is in one row, and how far in that starts.</summary>
    private readonly record struct Piece(int Row, int Line, int Start, int End, float Left, bool IsFirst, bool IsLast);

    /// <summary>Which line is in which row, as of now.</summary>
    private RowMap Rows
    {
        get
        {
            var lines = _document.Buffer.LineCount;
            if (_view.Wraps is { } wraps && wraps.Update()) _view.RowsChanged();
            if (_view.MappedLines == lines) return _view.Rows;
            _view.MappedLines = lines;
            _view.Rows.Build(lines, _view.Compared is null ? _view.Folds : [], EmptyRows(), _view.Wraps);
            return _view.Rows;
        }
    }

    /// <summary>Lines that are compared are beside each other, and do not wrap.</summary>
    private LineWrapping Wrapping => _view.Compared is null ? Options.Wrapping : LineWrapping.Never;
    private bool IsWrappedToWindow => Wrapping == LineWrapping.Window;

    /// <summary>The columns of a row, or nought where lines are as long as they are.</summary>
    private float WrapColumns => Wrapping switch
    {
        LineWrapping.Window => Math.Max(LeastWrapColumns, MathF.Floor(TextWidth / CharacterWidth) - CaretColumns),
        LineWrapping.Column => Math.Max(LeastWrapColumns, Options.WrapColumn),
        _ => 0,
    };

    private float LongestRow => (_view.Fit.Columns > 0 ? _view.Fit.Columns : _document.Buffer.LongestLine) + (_inks.Insets is { Count: > 0 } ? InsetColumns : 0);

    /// <summary>Wraps the lines anew where the room for them is another one. The line at the top stays there.</summary>
    private void WrapForFrame()
    {
        var fit = new WrapFit(WrapColumns, Rules.IndentationWidth, FontScale, _inks.Insets);
        if (_view.Fit == fit || fit.Columns == 0 && _view.Wraps is null) return;
        var row = (int)_view.Top;
        var (top, within) = (NearestPiece(row).Start, _view.Top - row);
        _view.Fit = fit;
        _view.Wraps = fit.Columns == 0 ? null : _view.Wraps ?? new LineWraps(_document.Buffer);
        if (_view.Wraps is { } wraps)
        {
            wraps.Insets = _inks.Insets;
            wraps.Wrap(fit.Columns, fit.TabWidth, letter => WidthOf(letter) / CharacterWidth);
        }

        _view.RowsChanged();
        _view.Top = PieceWith(top).Row + within;
        ClampScroll();
    }

    /// <summary>Goes to the end or the start of the row, and from there to the line's.</summary>
    private bool MoveInRows(bool toEnd, bool extendSelection)
    {
        if (_view.Wraps is null) return false;
        var buffer = _document.Buffer;
        return buffer.AtEachCaret(_ =>
        {
            var piece = PieceWith(buffer.Caret);
            var to = toEnd ? LastIn(piece) : piece.Start;
            if (buffer.Caret == to) to = toEnd ? buffer.LineEnd(piece.Line) : buffer.LineStart(piece.Line);
            buffer.MoveTo(to, extendSelection);
            return true;
        });
    }

    private Piece PieceOf(int line, int part)
    {
        var row = Rows.RowOf(line) + part;
        if (_view.Wraps is not { } wraps) return new Piece(row, line, _document.Buffer.LineStart(line), _document.Buffer.LineEnd(line), 0, true, true);
        var (start, end, indent) = wraps.PartOf(line, part);
        return new Piece(row, line, start, end, indent * CharacterWidth, part == 0, part == wraps.RowsOf(line) - 1);
    }

    /// <summary>What is in a row, or null where it is empty.</summary>
    private Piece? PieceAt(int row) => Rows.LineAt(row) is { } line ? PieceOf(line, Rows.PartAt(row)) : null;

    /// <summary>What is in a row, or the nearest one above an empty one.</summary>
    private Piece NearestPiece(int row)
    {
        row = Math.Clamp(row, 0, Rows.RowCount - 1);
        if (PieceAt(row) is { } piece) return piece;
        var line = Rows.NearestLineAt(row);
        return PieceOf(line, Rows.RowsOf(line) - 1);
    }

    /// <summary>The row a place is in, with what is in it. Of one that is folded away it is the row of the fold.</summary>
    private Piece PieceWith(int offset)
    {
        var line = _document.Buffer.LineAt(offset);
        return PieceOf(line, _view.Wraps is { } wraps && Rows.IsShown(line) ? wraps.PartAt(line, offset) : 0);
    }

    /// <summary>The last place that is in a row, and not at the start of the next one.</summary>
    private int LastIn(in Piece piece) => piece.IsLast ? piece.End : Math.Max(piece.Start, _document.Buffer.PreviousTextElement(piece.End));

    private float XOf(int offset) => XIn(PieceWith(offset), offset);

    /// <summary>How far in a place of a row is. What is drawn before a letter is after the place.</summary>
    private float XIn(in Piece piece, int offset) => XFrom(piece.Start, piece.Left, Math.Clamp(offset, piece.Start, piece.End));

    /// <summary>How far in a place is, told from one before it in the row.</summary>
    private float XFrom(int at, float x, int offset)
    {
        if (_inks.Insets is { Count: > 0 } insets)
            for (var index = insets.FirstFrom(at); index < insets.Count && insets[index].Offset < offset; index++)
            {
                x = Advance(x, at, insets[index].Offset) + insets[index].Columns * CharacterWidth;
                at = insets[index].Offset;
            }

        return Advance(x, at, offset);
    }

    private int OffsetIn(in Piece piece, float wanted, bool nearest)
    {
        var buffer = _document.Buffer;
        var insets = _inks.Insets;
        var inset = insets?.FirstFrom(piece.Start) ?? 0;
        var x = piece.Left;
        Span<char> element = stackalloc char[64];
        for (var at = piece.Start; at < piece.End;)
        {
            var next = Math.Min(buffer.NextTextElement(at), piece.End);
            if (insets is not null && inset < insets.Count && insets[inset].Offset == at) x += insets[inset++].Columns * CharacterWidth;
            var characters = element[..Math.Min(element.Length, next - at)];
            buffer.CopyTo(at, characters);
            var right = Advance(x, characters);
            if (wanted < (nearest ? (x + right) / 2 : right)) return at;
            (at, x) = (next, right);
        }

        return nearest ? LastIn(piece) : piece.End;
    }

    /// <summary>Where a run of the document ends that starts <paramref name="x"/> into its line.</summary>
    private float Advance(float x, int from, int until)
    {
        if (until <= from) return x;
        var characters = ArrayPool<char>.Shared.Rent(until - from);
        var run = characters.AsSpan(0, until - from);
        _document.Buffer.CopyTo(from, run);
        x = Advance(x, run);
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
        var stop = CharacterWidth * Rules.IndentationWidth;
        return stop <= 0 ? x : (MathF.Floor((x + stop / 1000) / stop) + 1) * stop;
    }

    private float WidthOf(ReadOnlySpan<char> run)
    {
        var most = Encoding.UTF8.GetMaxByteCount(run.Length);
        var rented = most > 512 ? ArrayPool<byte>.Shared.Rent(most) : null;
        var bytes = rented ?? stackalloc byte[512];
        var width = Face.Measure(FontScale, bytes[..Encoding.UTF8.GetBytes(run, bytes)]);
        if (rented is not null) ArrayPool<byte>.Shared.Return(rented);
        return width;
    }
}
