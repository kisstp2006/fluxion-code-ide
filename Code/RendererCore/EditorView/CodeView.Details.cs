// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Numerics;
using Fluxion.Code.EditorCore.Commands;
using Fluxion.Code.EditorCore.Text;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.RendererCore.EditorView;

/// <summary>A colour in the code: where it is written, and whether its alpha is too. Its parts are from nought to one.</summary>
public readonly record struct CodeColor(int Start, int Length, Vector4 Color, bool HasAlpha);

/// <summary>What helps to read code and is not in it: brackets in the colour of their depth, spaces that show, rulers, and squares of colours.</summary>
public sealed partial class CodeView
{
    /// <summary>A long text is read for its brackets over several frames.</summary>
    private const int BracketLinesPerFrame = 2_000;
    /// <summary>The brackets of longer lines keep the colour of the code.</summary>
    private const int LongestBracketLine = 20_000;
    private const int MostLineEndLetters = 4, DotsAtOnce = 64;
    private const string Tab = "→";
    private const float SquareShare = 0.6f, LineEndShare = 0.5f;
    private static readonly string Dots = new('·', DotsAtOnce);

    private readonly List<CodeBracket> _lineBrackets = [];
    /// <summary>The line they are of, which its next rows need too.</summary>
    private int _lineBracketsOf = -1;
    private (EditorBuffer Buffer, BracketDepths? Depths, long State, int Caret, bool IsRead, bool HasLine) _bracketsAt;
    private (int At, int Match)? _brackets;
    private (int Open, int Close)? _pair;

    private bool AreBracketsRead { get; set; }

    private void ReadBrackets()
    {
        _lineBracketsOf = -1;
        AreBracketsRead = _inks.Brackets?.ReadOn(BracketLinesPerFrame) ?? true;
        if (!AreBracketsRead) NeedsFrame = true;
        var buffer = _document.Buffer;
        var at = (Buffer: buffer, _inks.Brackets, buffer.State, MainCaret.Caret, AreBracketsRead, Options.ShowBracketLine);
        if (_bracketsAt == at) return;
        _bracketsAt = at;
        if (_inks.Brackets is not { } brackets) (_brackets, _pair) = (TypedPairs.FindMatch(buffer, at.Caret), null);
        else if (AreBracketsRead) (_brackets, _pair) = (brackets.MatchAt(at.Caret), at.ShowBracketLine ? brackets.PairAround(at.Caret) : null);
        else (_brackets, _pair) = (null, null);
    }

    private List<CodeBracket> BracketsOf(int line)
    {
        if (_lineBracketsOf == line) return _lineBrackets;
        _lineBracketsOf = line;
        _lineBrackets.Clear();
        var buffer = _document.Buffer;
        if (Options.ColorBrackets && _inks.Brackets is { } brackets && brackets.IsReadTo(line) && buffer.LineEnd(line) - buffer.LineStart(line) <= LongestBracketLine) brackets.Read(line, _lineBrackets);
        return _lineBrackets;
    }

    private void DrawBrackets()
    {
        if (_brackets is not { } match) return;
        Highlight(match.At, match.At + 1, _colors.Bracket);
        Highlight(match.Match, match.Match + 1, _colors.Bracket);
    }

    /// <summary>Joins the brackets around the caret where they are in different lines, as far in as the one that is less so.</summary>
    private void DrawBracketLine()
    {
        if (_pair is not { } pair) return;
        var buffer = _document.Buffer;
        var (from, until) = (buffer.LineAt(pair.Open), buffer.LineAt(pair.Close));
        if (from == until) return;
        var x = Math.Min(IndentationOf(from) ?? 0, IndentationOf(until) ?? 0);
        var first = Math.Max(_firstRow, Rows.RowOf(from) + Rows.RowsOf(from));
        var last = Math.Min(_lastRow, Rows.RowOf(until) - 1);
        if (last < first) return;
        Rectangle(MathF.Round(TextLeft + x - _view.Left), RowY(first), Math.Max(1, Scaled(1)), (last - first + 1) * LineHeight, _colors.BracketLine);
    }

    private void DrawRulers()
    {
        for (var index = 0; index < Options.Rulers.Count; index++) At(Options.Rulers[index]);
        if (Options.ShowFileRuler && Rules.LongestLine is { } longest) At(longest);

        void At(int column) => Rectangle(MathF.Round(TextLeft + column * CharacterWidth - _view.Left), Area.Y, Math.Max(1, Scaled(1)), Area.Height, _colors.Ruler);
    }

    /// <summary>A dot for each space, an arrow for a tab, and what a line ends with where it is not what the file ends its lines with.</summary>
    private void DrawWhitespace(in Piece piece, float y)
    {
        if (Options.Whitespace == WhitespaceShown.Never) return;
        var isAlways = Options.Whitespace == WhitespaceShown.Always;
        if (!isAlways && MainCaret.IsEmpty && !_others.Exists(static caret => !caret.IsEmpty)) return;
        var buffer = _document.Buffer;
        var text = _characters.AsSpan(0, piece.End - piece.Start);
        buffer.CopyTo(piece.Start, text);
        var origin = TextLeft - _view.Left;
        var (x, known) = (piece.Left, 0);
        for (var at = 0; at < text.Length && origin + x < TextLeft + TextWidth;)
        {
            if (text[at..].IndexOfAny(' ', '\t') is not (>= 0 and var next)) break;
            at += next;
            x = XFrom(piece.Start + known, x, piece.Start + at);
            var count = 1;
            while (text[at] == ' ' && at + count < text.Length && text[at + count] == ' ' && count < DotsAtOnce) count++;
            var place = origin + x;
            for (var from = 0; from < count; from++)
            {
                if (!isAlways && !IsSelected(piece.Start + at + from)) continue;
                var until = isAlways ? count : from + 1;
                while (until < count && IsSelected(piece.Start + at + until)) until++;
                var dots = place + from * CharacterWidth;
                Text(text[at] == '\t' ? Tab : Dots.AsSpan(0, until - from), ref dots, y, _colors.Whitespace);
                from = until;
            }

            (known, at) = (at, at + count);
        }

        if (!piece.IsLast || IsFolded(piece.Line) || _document.OddLineEndOf(piece.Line) is not { } end || !isAlways && !IsSelected(piece.End)) return;
        var label = origin + XIn(piece, piece.End) + CharacterWidth * LineEndShare;
        Text(end, ref label, y, _colors.Whitespace);
    }

    private bool IsSelected(int offset)
    {
        if (offset >= MainCaret.Start && offset < MainCaret.End) return true;
        foreach (var caret in _others)
            if (offset >= caret.Start && offset < caret.End) return true;
        return false;
    }

    /// <summary>A square of the colour that is written after it.</summary>
    private void DrawInset(in Inset inset, float x, float y)
    {
        var side = MathF.Round(LineHeight * SquareShare);
        var edge = Math.Max(1, Scaled(1));
        side = Math.Min(side, MathF.Floor(inset.Columns * CharacterWidth) - edge * 2);
        var (left, top) = (MathF.Round(x), MathF.Round(y + (LineHeight - side) / 2));
        Rectangle(left, top, side, side, _edgeColor);
        Rectangle(left + edge, top + edge, side - edge * 2, side - edge * 2, Ui.Bytes((byte)inset.Value, (byte)(inset.Value >> 8), (byte)(inset.Value >> 16), (byte)(inset.Value >> 24)));
    }

    /// <summary>The colour whose square is at a point, or null where there is none.</summary>
    public CodeColor? ColorAt(float x, float y)
    {
        if (_inks.Insets is not { Count: > 0 } insets || !IsOverText(x, y) || RowAt(y) >= Rows.RowCount || PieceAt(RowAt(y)) is not { } piece) return null;
        for (var index = insets.FirstFrom(piece.Start); index < insets.Count && insets[index].Offset < piece.End; index++)
            if (TextLeft + XIn(piece, insets[index].Offset) - _view.Left is var left && x >= left && x < left + insets[index].Columns * CharacterWidth) return ColorFrom(insets[index].Offset);
        return null;
    }

    private CodeColor? ColorFrom(int start)
    {
        var buffer = _document.Buffer;
        var line = buffer.LineAt(start);
        var text = buffer.TextIn(buffer.LineStart(line), buffer.LineEnd(line) - buffer.LineStart(line));
        return _inks.Colors?.At(text, start - buffer.LineStart(line)) is var (length, color, hasAlpha) ? new CodeColor(start, length, color, hasAlpha) : null;
    }

    /// <summary>Writes another colour in the place of one, in the same way. What is in view stays.</summary>
    public CodeColor? WriteColor(CodeColor old, Vector4 color)
    {
        if (_inks.Colors is not { } colors) return null;
        var text = colors.Write(_document.Buffer.TextIn(old.Start, old.Length), color);
        var (caret, end) = (_document.Buffer.Caret, old.Start + old.Length);
        if (caret >= end) caret += text.Length - old.Length;
        else if (caret > old.Start) caret = old.Start;
        return _document.ReplaceAll([(old.Start, old.Length, text)], caret) ? old with { Length = text.Length, Color = color } : null;
    }
}
