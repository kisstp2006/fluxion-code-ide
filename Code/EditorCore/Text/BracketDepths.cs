// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Buffers;
using System.Runtime.InteropServices;
using Fluxion.Code.EditorCore.Languages;

namespace Fluxion.Code.EditorCore.Text;

/// <summary>A bracket of the code.</summary>
/// <param name="Depth">How many are open around it, or less than nought where it closes none.</param>
public readonly record struct CodeBracket(int Offset, int Depth, bool Opens);

/// <summary>
/// How deep the brackets of a text are in each other, but for those in strings and comments, by its language's definition
/// alone. Each line keeps what is open at its start. After an edit lines are read again only until that is as it was, and
/// only as far as somebody looks.
/// </summary>
public sealed class BracketDepths
{
    private const string Openers = "([{", Closers = ")]}";
    private const byte InCode = 0;

    /// <summary>A bracket that is open, and those around it. Lines share them.</summary>
    private sealed class Open(Open? around, char kind)
    {
        public Open? Around { get; } = around;
        public char Kind { get; } = kind;
        public int Depth { get; } = (around?.Depth ?? 0) + 1;
    }

    /// <summary>Text that goes on past a line's end until its closing mark.</summary>
    private readonly record struct Span(string Start, string End, bool HasEscapes);

    private struct Line
    {
        public Open? Open;
        /// <summary>The least that is open anywhere in the line.</summary>
        public int Lowest;
        /// <summary>The span the line starts in, by its number from one, or nought.</summary>
        public byte State;
    }

    private readonly EditorBuffer _buffer;
    private readonly string? _lineComment;
    private readonly string _quotes;
    private readonly Span[] _spans;
    private readonly SearchValues<char> _marks;
    private readonly List<Line> _lines = [];
    private readonly List<char> _opened = [];
    private readonly List<CodeBracket> _brackets = [];
    private char[] _characters = [];
    /// <summary>What is open at the start of each line up to this one is right.</summary>
    private int _right;
    /// <summary>The lines below this were read once, each after the one above it.</summary>
    private int _read;
    /// <summary>The last line that changed since.</summary>
    private int _lastChanged = -1;

    public BracketDepths(EditorBuffer buffer, LanguageDefinition language)
    {
        _buffer = buffer;
        (_lineComment, _quotes) = (language.LineComment, language.Quotes);
        var spans = language.PlainQuotes.Select(static mark => new Span(mark, mark[^1..], false))
            .Concat(language.LongQuotes.Select(static mark => new Span(mark, mark, false)))
            .Concat(language.MultilineQuotes.Select(static quote => new Span(quote.ToString(), quote.ToString(), true)));
        if (language is { BlockCommentStart: { } start, BlockCommentEnd: { } end }) spans = spans.Prepend(new Span(start, end, false));
        _spans = [.. spans.OrderByDescending(static span => span.Start.Length)];
        _marks = SearchValues.Create([.. Openers, .. Closers, .. _quotes, .. _spans.Select(static span => span.Start[0]), .. _lineComment is [var first, ..] ? [first] : (char[])[]]);
        CollectionsMarshal.SetCount(_lines, buffer.LineCount);
        CollectionsMarshal.AsSpan(_lines).Clear();
    }

    public void Follow(TextChange change)
    {
        var first = _buffer.LineAt(change.Start);
        var last = _buffer.LineAt(change.Start + change.Inserted);
        var difference = _buffer.LineCount - _lines.Count;
        LineList.Resize(_lines, first, difference);
        _read = _read > last - difference ? _read + difference : Math.Min(_read, first);
        _lastChanged = Math.Max(last, _lastChanged > last - difference ? _lastChanged + difference : last);
        _right = Math.Min(_right, first);
    }

    /// <summary>Whether what is open at the start of a line is known as it is now.</summary>
    public bool IsReadTo(int line) => _right >= line;

    /// <summary>Reads on, so that a long text is not read all at once. Returns whether all of it is read.</summary>
    /// <param name="lines">How many lines at most.</param>
    public bool ReadOn(int lines)
    {
        ReadUntil(Math.Min(_lines.Count, _right + lines));
        return _right == _lines.Count;
    }

    /// <summary>Adds the brackets of a line, in order.</summary>
    public void Read(int line, List<CodeBracket> into)
    {
        ReadUntil(line);
        ReadLine(line, into);
    }

    /// <summary>The nearest brackets around a place.</summary>
    public (int Open, int Close)? PairAround(int offset)
    {
        var line = _buffer.LineAt(offset);
        var depth = _lines.Count == 0 ? 0 : DepthAt(line, offset);
        return depth > 0 && OpenerOf(depth - 1, offset) is { } open && CloserOf(depth - 1, offset) is { } close ? (open, close) : null;
    }

    /// <summary>The bracket after the caret, or the one before it, and its other half.</summary>
    public (int At, int Match)? MatchAt(int caret)
    {
        for (var at = caret; at >= caret - 1; at--)
        {
            if (at < 0 || at >= _buffer.Length || !Openers.Contains(_buffer[at]) && !Closers.Contains(_buffer[at])) continue;
            foreach (var bracket in BracketsOf(_buffer.LineAt(at)))
                if (bracket.Offset == at && bracket.Depth >= 0)
                    return (bracket.Opens ? CloserOf(bracket.Depth, at + 1) : OpenerOf(bracket.Depth, at)) is { } match ? (at, match) : null;
        }

        return null;
    }

    private int DepthAt(int line, int offset)
    {
        var brackets = BracketsOf(line);
        var depth = _lines[line].Open?.Depth ?? 0;
        foreach (var bracket in brackets)
        {
            if (bracket.Offset >= offset) break;
            if (bracket.Depth >= 0) depth = bracket.Opens ? bracket.Depth + 1 : bracket.Depth;
        }

        return depth;
    }

    /// <summary>The bracket of a depth that is open at a place: the last one of that depth before it.</summary>
    private int? OpenerOf(int depth, int before)
    {
        var last = _buffer.LineAt(before);
        ReadUntil(last);
        for (var line = last; line >= 0; line--)
        {
            // Where never so few are open, none of that depth is opened.
            if (line < last && _lines[line].Lowest > depth) continue;
            var brackets = BracketsOf(line);
            for (var index = brackets.Count - 1; index >= 0; index--)
                if (brackets[index] is { Opens: true } bracket && bracket.Offset < before && bracket.Depth == depth) return bracket.Offset;
        }

        return null;
    }

    /// <summary>What closes a bracket of a depth from a place on, or null where one around it is closed first.</summary>
    private int? CloserOf(int depth, int from)
    {
        var first = _buffer.LineAt(from);
        for (var line = first; line < _lines.Count; line++)
        {
            ReadUntil(line + 1);
            if (_lines[line].Lowest > depth) continue;
            foreach (var bracket in BracketsOf(line))
                if (bracket is { Opens: false, Depth: >= 0 } && bracket.Offset >= from && bracket.Depth <= depth) return bracket.Depth == depth ? bracket.Offset : null;
        }

        return null;
    }

    private List<CodeBracket> BracketsOf(int line)
    {
        _brackets.Clear();
        Read(line, _brackets);
        return _brackets;
    }

    /// <summary>Has what is open at the start of a line be right, and all above it read.</summary>
    private void ReadUntil(int line)
    {
        while (_right < line)
        {
            var (open, state) = ReadLine(_right, null);
            _right++;
            if (_right < _lines.Count)
            {
                ref var next = ref CollectionsMarshal.AsSpan(_lines)[_right];
                // From here on all is as it was.
                if (_right > _lastChanged && _right <= _read && next.State == state && AreSame(next.Open, open)) _right = _read;
                else (next.Open, next.State) = (open, state);
            }

            if (_right > _lastChanged) _lastChanged = -1;
            _read = Math.Max(_read, _right);
        }
    }

    private static bool AreSame(Open? one, Open? other)
    {
        for (; one != other; (one, other) = (one.Around, other.Around))
            if (one is null || other is null || one.Kind != other.Kind || one.Depth != other.Depth) return false;
        return true;
    }

    /// <summary>Reads a line whose start is right. Returns what is open at its end.</summary>
    private (Open? Open, byte State) ReadLine(int line, List<CodeBracket>? into)
    {
        var start = _buffer.LineStart(line);
        var length = _buffer.LineEnd(line) - start;
        if (_characters.Length < length) _characters = new char[Math.Max(length, _characters.Length * 2)];
        var text = _characters.AsSpan(0, length);
        _buffer.CopyTo(start, text);

        ref var entry = ref CollectionsMarshal.AsSpan(_lines)[line];
        var (open, state) = (entry.Open, entry.State);
        var lowest = open?.Depth ?? 0;
        _opened.Clear();
        for (var at = 0; at < length;)
        {
            if (state != InCode)
            {
                if (EndOf(_spans[state - 1], text[at..]) is not { } end) break;
                at += end;
                state = InCode;
                continue;
            }

            if (text[at..].IndexOfAny(_marks) is not (>= 0 and var next)) break;
            at += next;
            var rest = text[at..];
            if (_lineComment is not null && rest.StartsWith(_lineComment)) break;
            if (SpanAt(rest) is > 0 and var span)
            {
                state = (byte)span;
                at += _spans[span - 1].Start.Length;
            }
            else if (_quotes.Contains(rest[0])) at += QuotedLength(rest);
            else
            {
                if (Openers.Contains(rest[0]))
                {
                    into?.Add(new CodeBracket(start + at, Depth(), true));
                    _opened.Add(rest[0]);
                }
                else if (Closers.IndexOf(rest[0]) is >= 0 and var kind)
                {
                    var closes = Close(Openers[kind]);
                    into?.Add(new CodeBracket(start + at, closes ? Depth() : -1, false));
                    lowest = Math.Min(lowest, Depth());
                }

                at++;
            }
        }

        entry.Lowest = lowest;
        // What is only looked at is not kept.
        if (into is null)
            foreach (var kind in _opened) open = new Open(open, kind);
        return (open, state);

        int Depth() => (open?.Depth ?? 0) + _opened.Count;

        // What was opened in it and not closed is passed over.
        bool Close(char kind)
        {
            if (_opened.LastIndexOf(kind) is >= 0 and var index)
            {
                _opened.RemoveRange(index, _opened.Count - index);
                return true;
            }

            for (var around = open; around is not null; around = around.Around)
                if (around.Kind == kind)
                {
                    _opened.Clear();
                    open = around.Around;
                    return true;
                }

            return false;
        }
    }

    /// <summary>The number of the span that starts a text, from one, or nought.</summary>
    private int SpanAt(ReadOnlySpan<char> text)
    {
        for (var index = 0; index < _spans.Length; index++)
            if (text.StartsWith(_spans[index].Start)) return index + 1;
        return 0;
    }

    private static int? EndOf(Span span, ReadOnlySpan<char> text)
    {
        for (var at = 0; at < text.Length; at++)
        {
            if (text[at..].IndexOf(span.End) is not (>= 0 and var found)) return null;
            if (!span.HasEscapes || text.Slice(at, found).IndexOf('\\') is not (>= 0 and var escape)) return at + found + span.End.Length;
            at += escape + 1;
        }

        return null;
    }

    private static int QuotedLength(ReadOnlySpan<char> text)
    {
        for (var at = 1; at < text.Length; at++)
            if (text[at] == '\\') at++;
            else if (text[at] == text[0]) return at + 1;
        return text.Length;
    }
}
