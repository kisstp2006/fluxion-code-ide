// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Languages;

namespace Fluxion.Code.EditorCore.Text;

/// <summary>
/// What can be folded, by how far in the lines start: the lines below one that are deeper than it. A brace on a line of its
/// own belongs to the line above it, so a block folds to its first line in either style of braces.
/// </summary>
public readonly struct FoldRegions(EditorBuffer buffer, int indentationWidth)
{
    /// <summary>Beyond so many empty lines nothing is looked for, which bounds what a line costs.</summary>
    private const int MostEmptyLines = 200;

    public bool StartsAt(int line) => BodyOf(line) is not null;

    /// <summary>The last line of the region that starts at a line, or null where none does.</summary>
    public int? EndOf(int line)
    {
        if (BodyOf(line) is not var (body, isBraced)) return null;
        var depth = DepthOf(line)!.Value;
        var end = body;
        for (var next = isBraced ? NextWritten(body) : body; next is { } at && DepthOf(at) > depth; next = NextWritten(at)) end = at;
        return isBraced && NextWritten(end) is { } closer && DepthOf(closer) == depth && FirstOf(closer) == '}' ? closer : end;
    }

    /// <summary>The nearest region around a line, which may start there.</summary>
    public (int First, int Last)? Around(int line)
    {
        var depth = int.MaxValue;
        for (var first = line; first >= 0; first--)
        {
            if (DepthOf(first) is not { } own || own > depth) continue;
            if (EndOf(first) is { } last && last >= line) return (first, last);
            depth = own;
            if (depth == 0 && first < line && FirstOf(first) is not ('{' or '}') && StartsAt(first)) return null;
        }

        return null;
    }

    public IEnumerable<(int First, int Last)> All()
    {
        for (var line = 0; line < buffer.LineCount; line++)
            if (EndOf(line) is { } last) yield return (line, last);
    }

    /// <summary>
    /// What declarations have in them, so that only they are left. What names a container is looked into, and so is what is
    /// outermost in a language without such names.
    /// </summary>
    public IEnumerable<(int First, int Last)> Bodies(LanguageDefinition? language)
    {
        for (var line = 0; line < buffer.LineCount; line++)
        {
            if (EndOf(line) is not { } last || (language is { Containers.Length: > 0 } ? IsContainer(line, language.Containers) : DepthOf(line) == 0)) continue;
            yield return (line, last);
            line = last;
        }
    }

    /// <summary>Whether a line names a container before its first bracket, and not what a method returns.</summary>
    private bool IsContainer(int line, string[] containers)
    {
        var text = buffer.TextIn(buffer.LineStart(line), buffer.LineEnd(line) - buffer.LineStart(line));
        var end = text.AsSpan().IndexOfAny("(<=:{\"");
        var words = text[..(end < 0 ? text.Length : end)].Split((char[])[' ', '\t', '*'], StringSplitOptions.RemoveEmptyEntries);
        var named = Array.FindLastIndex(words, containers.Contains);
        return named >= 0 && (end < 0 || text[end] != '(' || words.Length - named <= 2);
    }

    private (int Line, bool IsBraced)? BodyOf(int line)
    {
        if (DepthOf(line) is not { } depth || NextWritten(line) is not { } next) return null;
        var nextDepth = DepthOf(next);
        var opens = FirstOf(line) == '{';
        if (nextDepth == depth && !opens && FirstOf(line) != '}' && FirstOf(next) == '{') return (next, true);
        if (nextDepth <= depth) return null;
        // The line above has this region already.
        if (opens && line > 0 && DepthOf(line - 1) == depth && FirstOf(line - 1) is not ('{' or '}')) return null;
        return (next, false);
    }

    private int? NextWritten(int line)
    {
        for (var next = line + 1; next < Math.Min(buffer.LineCount, line + MostEmptyLines); next++)
            if (DepthOf(next) is not null) return next;
        return null;
    }

    private char FirstOf(int line)
    {
        var at = buffer.LineStart(line);
        while (buffer[at] is ' ' or '\t') at++;
        return buffer[at];
    }

    /// <summary>The column a line's text starts in, or null for a line without any.</summary>
    private int? DepthOf(int line)
    {
        var column = 0;
        var end = buffer.LineEnd(line);
        for (var at = buffer.LineStart(line); at < end; at++)
        {
            if (buffer[at] == ' ') column++;
            else if (buffer[at] == '\t') column += indentationWidth - column % indentationWidth;
            else return column;
        }

        return null;
    }
}
