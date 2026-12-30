// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Languages;

namespace Fluxion.Code.EditorCore.Text;

/// <param name="Line">The line it is declared in.</param>
/// <param name="Last">The last line that belongs to it.</param>
/// <param name="Name">Where its name starts.</param>
public readonly record struct Member(int Line, int Last, int Name);

/// <summary>The types and members of a text, by how deep the lines stand and the words that name containers: at once, and without a compiler.</summary>
public static class Members
{
    /// <summary>What a line starts with that declares nothing: the rest of something, a remark, an attribute or an instruction.</summary>
    private const string NoDeclaration = "{}()[]=:.,?&|+-*/#\"<>";
    /// <summary>What the line before a declaration ends with.</summary>
    private const string Ends = ";{},]/>";

    /// <summary>All of them in the order of their lines.</summary>
    public static List<Member> Read(EditorBuffer buffer, LanguageDefinition? language, int indentationWidth)
    {
        var found = new List<Member>();
        var regions = new FoldRegions(buffer, Math.Max(1, indentationWidth));
        Collect(0, buffer.LineCount - 1, isInContainer: false);
        return found;

        void Collect(int first, int last, bool isInContainer)
        {
            int? depth = isInContainer ? null : 0;
            var isAfterEnd = true;
            for (var line = first; line <= last; line++)
            {
                if (regions.DepthOf(line) is not { } own) continue;
                var text = buffer.TextIn(buffer.LineStart(line), buffer.LineEnd(line) - buffer.LineStart(line)).AsSpan();
                var start = text.IndexOfAnyExcept(' ', '\t');
                var isDeclaration = isAfterEnd && !NoDeclaration.Contains(text[start]) && own == (depth ??= own);
                isAfterEnd = EndsSomething(text);
                if (!isDeclaration) continue;
                var end = regions.EndOf(line);
                var isType = language is not null && regions.IsContainer(line, end is null ? language.BodylessTypes : language.Containers);
                // Outside of all containers there are statements too, and what is used.
                if (end is null && !isInContainer && !isType) continue;
                found.Add(new Member(line, end ?? line, buffer.LineStart(line) + NameIn(text, start, isType ? language!.Containers : [])));
                if (end is not { } until) continue;
                if (isType) Collect(line + 1, until, isInContainer: true);
                line = until;
                isAfterEnd = true;
            }
        }

        bool EndsSomething(ReadOnlySpan<char> text)
        {
            var written = text.TrimEnd();
            if (Ends.Contains(written[^1])) return true;
            // A remark may stand after it.
            if (language?.LineComment is not { } remark || text.LastIndexOf(remark) is not (>= 0 and var at)) return false;
            var before = text[..at].TrimEnd();
            return before.IsEmpty || Ends.Contains(before[^1]);
        }
    }

    /// <summary>The first one below a line.</summary>
    public static Member? Next(List<Member> members, int line) => members.FindIndex(member => member.Line > line) is >= 0 and var next ? members[next] : null;

    /// <summary>The first one above a line, which may be the one the line is in.</summary>
    public static Member? Previous(List<Member> members, int line) => members.FindLastIndex(member => member.Line < line) is >= 0 and var previous ? members[previous] : null;

    /// <summary>The innermost one that a line is in. A line that declares something is not in that.</summary>
    public static Member? Around(List<Member> members, int line) => members.FindLastIndex(member => member.Line < line && member.Last >= line) is >= 0 and var around ? members[around] : null;

    /// <summary>Where the name is in a line that declares something: before what is in brackets, assigned or built on.</summary>
    /// <param name="containers">The words of which the name follows the last one, if it is a container.</param>
    private static int NameIn(ReadOnlySpan<char> text, int start, string[] containers)
    {
        var (name, isAfterContainer) = (start, false);
        for (var at = start; at < text.Length; at++)
        {
            if (NameParts.IsNameLetter(text[at]))
            {
                name = at;
                while (at + 1 < text.Length && NameParts.IsNameLetter(text[at + 1])) at++;
                var isContainer = Contains(containers, text[name..(at + 1)]);
                if (isAfterContainer && !isContainer) return name;
                isAfterContainer = isContainer;
            }
            else if (text[at] is '<' or '[' or '(')
            {
                // What a type is made of is passed over, and what follows a name is not.
                if (EndOf(text, at) is not { } end || !IsOfType(text, at, end)) return name;
                at = end;
            }
            else if (text[at..].StartsWith("::")) at++;
            else if (text[at] is not (' ' or '\t' or '?' or '.' or '*' or '&')) return name;
        }

        return name;

        static bool Contains(string[] words, ReadOnlySpan<char> word)
        {
            foreach (var other in words)
                if (word.SequenceEqual(other)) return true;
            return false;
        }
    }

    private static int? EndOf(ReadOnlySpan<char> text, int open)
    {
        var (opener, closer) = (text[open], text[open] switch { '<' => '>', '[' => ']', _ => ')' });
        var depth = 0;
        for (var at = open; at < text.Length; at++)
        {
            if (text[at] == opener) depth++;
            else if (text[at] == closer && --depth == 0) return at;
        }

        return null;
    }

    /// <summary>Whether brackets belong to a type: a name comes after them, or more of the type.</summary>
    private static bool IsOfType(ReadOnlySpan<char> text, int open, int end)
    {
        var next = end + 1;
        while (next < text.Length && text[next] is '?' or '*') next++;
        if (next < text.Length && text[next] is '[' or '.') return true;
        return next + 1 < text.Length && text[next] == ' ' && NameParts.IsNameLetter(text[next + 1]) && (text[open] != '(' || open == 0 || text[open - 1] == ' ');
    }
}
