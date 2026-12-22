// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Languages;

namespace Fluxion.Code.EditorCore.Text;

/// <summary>
/// The strings, comments and brackets of a text, by its language's definition alone: enough to tell where calls, statements
/// and blocks are, at once and in any language. Without brackets the lines and their depth tell it.
/// </summary>
public sealed class CodeStructure
{
    private const string Openers = "([{", Closers = ")]}";
    private const int LongestTypeArguments = 200;
    private readonly EditorBuffer _buffer;
    private readonly string _text;
    private readonly LanguageDefinition? _language;
    private readonly int _indentationWidth;
    private readonly List<SourceClassification> _quoted = [];
    /// <summary>In the order of their opening ones.</summary>
    private readonly List<(int Open, int Close)> _pairs = [];

    public CodeStructure(EditorBuffer buffer, LanguageDefinition? language, int indentationWidth)
    {
        (_buffer, _text, _language, _indentationWidth) = (buffer, buffer.Text, language, indentationWidth);
        if (language is not null) _quoted.AddRange(new SourceLexer(language).Read(_text).Where(static run => run.Name is SourceLexer.Text or SourceLexer.Comment or SourceLexer.Name));
        FindPairs();
    }

    private void FindPairs()
    {
        var open = new Stack<int>();
        var quoted = 0;
        for (var at = 0; at < _text.Length; at++)
        {
            while (quoted < _quoted.Count && _quoted[quoted].Start < at) quoted++;
            if (quoted < _quoted.Count && _quoted[quoted].Start == at)
            {
                at += _quoted[quoted].Length - 1;
                continue;
            }

            if (Openers.Contains(_text[at]))
            {
                open.Push(_pairs.Count);
                _pairs.Add((at, -1));
            }
            else if (Closers.IndexOf(_text[at]) is >= 0 and var kind && open.Any(pair => _text[_pairs[pair].Open] == Openers[kind]))
            {
                // What was opened in it and not closed is passed over.
                while (_text[_pairs[open.Peek()].Open] != Openers[kind]) open.Pop();
                var pair = open.Pop();
                _pairs[pair] = (_pairs[pair].Open, at);
            }
        }

        _pairs.RemoveAll(static pair => pair.Close < 0);
    }

    /// <summary>The nearest braces around a place, both of them inside; or the lines of its block, where there are no braces.</summary>
    public (int Start, int End)? BlockAround(int offset)
    {
        for (var pair = PairAround(offset, offset); pair is var (open, close); pair = PairAround(open, close + 1))
            if (_text[open] == '{') return (open, close + 1);
        return new FoldRegions(_buffer, _indentationWidth).Around(_buffer.LineAt(offset)) is var (first, last) ? LinesOf(first, last) : null;
    }

    /// <summary>The next larger thing around a selection: a word, a string, a call, an argument, a statement, a block, and what has that block.</summary>
    public (int Start, int End) Around(int start, int end)
    {
        var best = (Start: 0, End: _text.Length);
        foreach (var found in ThingsAround(start, end))
            if (found.Start <= start && found.End >= end && found.End - found.Start > end - start && found.End - found.Start < best.End - best.Start) best = found;
        return best;
    }

    private IEnumerable<(int Start, int End)> ThingsAround(int start, int end)
    {
        var word = WordAround(start, end);
        yield return word;
        if (QuotedAround(start, end) is { } quoted)
        {
            yield return ContentOf(quoted);
            yield return (quoted.Start, quoted.Start + quoted.Length);
        }

        foreach (var chain in ChainsAround(word.Start, word.End)) yield return chain;
        if (PairAround(start, end) is var (open, close))
        {
            var inside = (Start: open + 1, End: close);
            yield return PartOf(inside, start, end, _text[open]);
            yield return Trimmed(inside.Start, inside.End);
            yield return (open, close + 1);
        }
        else if (_language?.StatementEnd is not null) yield return PartOf((0, _text.Length), start, end, '{');
        else
        {
            foreach (var lines in LinesAround(start, end)) yield return lines;
        }
    }

    private (int Start, int End) WordAround(int start, int end)
    {
        for (var at = start; at < end; at++)
            if (!NameParts.IsNameLetter(_text[at])) return (start, end);
        while (start > 0 && NameParts.IsNameLetter(_text[start - 1])) start--;
        while (end < _text.Length && NameParts.IsNameLetter(_text[end])) end++;
        return (start, end);
    }

    private SourceClassification? QuotedAround(int start, int end)
    {
        var index = LastBefore(_quoted.Count, at => _quoted[at].Start <= start);
        return index >= 0 && _quoted[index] is var run && end <= run.Start + run.Length && (start < end || start > run.Start) ? run : null;
    }

    /// <summary>A string without its quotes, or a comment without its marks.</summary>
    private (int Start, int End) ContentOf(SourceClassification quoted)
    {
        var (start, end) = (quoted.Start, quoted.Start + quoted.Length);
        if (quoted.Name == SourceLexer.Comment)
        {
            foreach (var mark in (ReadOnlySpan<string?>)[_language!.BlockCommentStart, _language.LineComment])
                if (mark is not null && string.CompareOrdinal(_text, start, mark, 0, mark.Length) == 0)
                {
                    start += mark.Length;
                    while (start < end && _text[start] == mark[^1]) start++;
                }

            if (_language.BlockCommentEnd is { } closing && _text.AsSpan(start, end - start).EndsWith(closing)) end -= closing.Length;
            return Trimmed(start, end);
        }

        var quote = _text[start];
        while (start < end && _text[start] == quote) start++;
        while (end > start && _text[end - 1] == quote) end--;
        return (start, end);
    }

    /// <summary>A name with what it is called on and with, as in "a.B(c).D()": up to its own call, and all of it.</summary>
    private IEnumerable<(int Start, int End)> ChainsAround(int start, int end)
    {
        if (start == end || !NameParts.IsNameLetter(_text[start]) && !Openers.Contains(_text[start])) yield break;
        for (var from = LeftOf(start); from < start; from = LeftOf(start)) start = from;
        for (var until = RightOf(end); until > end; until = RightOf(end))
        {
            end = until;
            yield return (start, end);
        }

        yield return (start, end);
    }

    private int LeftOf(int start)
    {
        var at = start;
        if (Openers.Contains(_text[at]) && _text[at] != '{')
        {
            if (at > 0 && _text[at - 1] == ' ') at--;
            return PrimaryBefore(at) ?? start;
        }

        if (at > 1 && string.CompareOrdinal(_text, at - 2, "::", 0, 2) == 0 || at > 1 && string.CompareOrdinal(_text, at - 2, "->", 0, 2) == 0) at -= 2;
        else if (at > 0 && _text[at - 1] == '.') at--;
        else return start;
        if (at > 0 && _text[at - 1] is '?' or '!') at--;
        while (at > 0 && char.IsWhiteSpace(_text[at - 1])) at--;
        return PrimaryBefore(at) ?? start;
    }

    /// <summary>Where the name, the string or the brackets start that end at a place.</summary>
    private int? PrimaryBefore(int end)
    {
        if (end == 0) return null;
        if (Closers.Contains(_text[end - 1])) return _pairs.FindIndex(pair => pair.Close == end - 1) is >= 0 and var pair && _text[_pairs[pair].Open] != '{' ? _pairs[pair].Open : null;
        if (QuotedAround(end, end) is { } quoted && quoted.Start + quoted.Length == end) return quoted.Start;
        var start = end;
        while (start > 0 && NameParts.IsNameLetter(_text[start - 1])) start--;
        return start < end ? start : null;
    }

    private int RightOf(int end)
    {
        var at = end;
        if (at + 1 < _text.Length && _text[at] == ' ' && _text[at + 1] == '(') at++;
        if (at < _text.Length && _text[at] is '(' or '[') return IndexOfPair(at) is >= 0 and var pair ? _pairs[pair].Close + 1 : end;
        while (at < _text.Length && char.IsWhiteSpace(_text[at])) at++;
        if (at < _text.Length && _text[at] is '?' or '!') at++;
        if (at >= _text.Length) return end;
        if (_text[at] == '.') at++;
        else if (string.CompareOrdinal(_text, at, "::", 0, 2) == 0 || string.CompareOrdinal(_text, at, "->", 0, 2) == 0) at += 2;
        else return end;
        var name = at;
        while (at < _text.Length && NameParts.IsNameLetter(_text[at])) at++;
        return at > name ? at : end;
    }

    /// <summary>The nearest brackets that a selection is between.</summary>
    private (int Open, int Close)? PairAround(int start, int end)
    {
        for (var index = LastBefore(_pairs.Count, at => _pairs[at].Open < start); index >= 0; index--)
            if (_pairs[index].Close >= end) return _pairs[index];
        return null;
    }

    private int IndexOfPair(int open) => LastBefore(_pairs.Count, at => _pairs[at].Open <= open) is >= 0 and var index && _pairs[index].Open == open ? index : -1;

    /// <summary>The last of so many for which something is true that is so for all before it, or -1.</summary>
    private static int LastBefore(int count, Func<int, bool> holds)
    {
        var (low, high) = (0, count);
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (holds(middle)) low = middle + 1;
            else high = middle;
        }

        return low - 1;
    }

    /// <summary>The statements or the elements between brackets that a selection is in.</summary>
    private (int Start, int End) PartOf((int Start, int End) region, int start, int end, char opener)
    {
        var (commas, ends) = Divide(region, opener == '{' && _language?.StatementEnd is not null);
        var isList = commas.Count > 0 && ends.Count == 0;
        var cuts = isList ? commas : ends;
        var before = cuts.FindLastIndex(cut => cut <= start);
        var after = cuts.FindIndex(cut => cut >= end);
        // The comma is none of either side's.
        var from = before < 0 ? region.Start : isList ? cuts[before] + 1 : cuts[before];
        var until = after < 0 ? region.End : cuts[after];
        var part = Trimmed(from, until);
        while (QuotedAround(part.Start, part.Start + 1) is { Name: SourceLexer.Comment } comment && comment.Start + comment.Length < start)
            part = Trimmed(comment.Start + comment.Length, part.End);
        return part;
    }

    /// <summary>Where the commas of a region are, and where its statements end, not looking into the brackets in it.</summary>
    private (List<int> Commas, List<int> Ends) Divide((int Start, int End) region, bool hasBlocks)
    {
        var (commas, ends) = (new List<int>(), new List<int>());
        var pair = LastBefore(_pairs.Count, at => _pairs[at].Open < region.Start) + 1;
        var quoted = LastBefore(_quoted.Count, at => _quoted[at].Start < region.Start) + 1;
        var statementEnd = _language?.StatementEnd is [var mark, ..] ? mark : '\0';
        for (var at = region.Start; at < region.End; at++)
        {
            while (quoted < _quoted.Count && _quoted[quoted].Start < at) quoted++;
            while (pair < _pairs.Count && _pairs[pair].Open < at) pair++;
            if (quoted < _quoted.Count && _quoted[quoted].Start == at) at += _quoted[quoted].Length - 1;
            else if (pair < _pairs.Count && _pairs[pair].Open == at)
            {
                at = _pairs[pair].Close;
                if (hasBlocks && _text[at] == '}' && !GoesOnAfter(at + 1, region.End)) ends.Add(at + 1);
            }
            else if (_text[at] == ',') commas.Add(at);
            else if (_text[at] == statementEnd) ends.Add(at + 1);
            else if (_text[at] == '<' && at > 0 && NameParts.IsNameLetter(_text[at - 1])) at = EndOfTypeArguments(at) ?? at;
            else if (_text[at] == '#' && hasBlocks && IsFirstOfLine(at))
            {
                ends.Add(at);
                at = _buffer.LineEnd(_buffer.LineAt(at));
                ends.Add(Math.Min(at, region.End));
            }
        }

        return (commas, ends);
    }

    /// <summary>Whether a statement goes on after its block, as with "else", a name on the same line, or the end of the call it is in.</summary>
    private bool GoesOnAfter(int at, int regionEnd)
    {
        var line = _buffer.LineAt(at);
        while (at < regionEnd && char.IsWhiteSpace(_text[at])) at++;
        if (at >= regionEnd || QuotedAround(at, at + 1) is { Name: SourceLexer.Comment }) return false;
        if (_buffer.LineAt(at) == line || ")];,.=?:".Contains(_text[at])) return true;
        var (start, end) = WordAround(at, at);
        return _text.AsSpan(start, end - start) is "else" or "catch" or "finally";
    }

    private bool IsFirstOfLine(int at)
    {
        while (at > 0 && _text[at - 1] is ' ' or '\t') at--;
        return at == 0 || _text[at - 1] == '\n';
    }

    /// <summary>The end of "&lt;int, List&lt;string&gt;&gt;", or null where the sign compares.</summary>
    private int? EndOfTypeArguments(int at)
    {
        var depth = 0;
        for (var end = at; end < Math.Min(_text.Length, at + LongestTypeArguments); end++)
        {
            if (_text[end] == '<') depth++;
            else if (_text[end] == '>' && --depth == 0) return end;
            else if (!NameParts.IsNameLetter(_text[end]) && !" ,.?[]\n>".Contains(_text[end])) return null;
        }

        return null;
    }

    /// <summary>The line of a selection, and the blocks it is in by how deep the lines are.</summary>
    private IEnumerable<(int Start, int End)> LinesAround(int start, int end)
    {
        var line = _buffer.LineAt(start);
        yield return LinesOf(line, _buffer.LineAt(end));
        var regions = new FoldRegions(_buffer, _indentationWidth);
        for (; line >= 0; line--)
        {
            // What is around the selection would be around this line too.
            if (regions.Around(line) is not var (first, last)) yield break;
            yield return LinesOf(first, last);
            line = first;
        }
    }

    private (int Start, int End) LinesOf(int first, int last) => Trimmed(_buffer.LineStart(first), _buffer.LineEnd(last));

    private (int Start, int End) Trimmed(int start, int end)
    {
        while (start < end && char.IsWhiteSpace(_text[start])) start++;
        while (end > start && char.IsWhiteSpace(_text[end - 1])) end--;
        return (start, end);
    }
}
