// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Text;

namespace Fluxion.Code.EditorCore.Search;

/// <summary>How well a name fits what is looked for, the best first.</summary>
public enum NameRank : byte
{
    Equal,
    Starts,
    /// <summary>The letters start the words of the name from its first one on, as "cses" and "CSe" do in "CSharpSession".</summary>
    StartsWords,
    ContainsWord,
    Contains,
    /// <summary>As <see cref="StartsWords"/>, but from a later word on.</summary>
    LaterWords,
    /// <summary>The letters are all there in their order, wherever they are.</summary>
    InOrder,
    None,
}

/// <summary>Looks names up by a few of their letters, whatever their case.</summary>
public static class NameMatch
{
    public static NameRank Of(ReadOnlySpan<char> name, ReadOnlySpan<char> query)
    {
        if (query.IsEmpty) return NameRank.Starts;
        // Most names lack a letter, and are done with here.
        if (!HasInOrder(name, query)) return NameRank.None;
        if (name.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return name.Length == query.Length ? NameRank.Equal : NameRank.Starts;
        if (HasWords(name, 0, query)) return NameRank.StartsWords;
        var isContained = false;
        for (var at = 1; at <= name.Length - query.Length; at++)
        {
            if (!IsSame(name[at], query[0]) || !name[at..].StartsWith(query, StringComparison.OrdinalIgnoreCase)) continue;
            if (IsStart(name, at)) return NameRank.ContainsWord;
            isContained = true;
        }

        if (isContained) return NameRank.Contains;
        for (var at = 1; at < name.Length; at++)
            if (IsStart(name, at) && HasWords(name, at, query)) return NameRank.LaterWords;
        return NameRank.InOrder;
    }

    /// <summary>Whether a text has the letters of another in their order, as "wbi" is in "Workbench.Input".</summary>
    public static bool HasInOrder(ReadOnlySpan<char> text, ReadOnlySpan<char> letters)
    {
        if (letters.IsEmpty) return true;
        var next = 0;
        foreach (var character in text)
            if (IsSame(character, letters[next]) && ++next == letters.Length) return true;
        return false;
    }

    /// <summary>Whether the letters are those that words start with, one or more of each, from a place on.</summary>
    private static bool HasWords(ReadOnlySpan<char> name, int at, ReadOnlySpan<char> letters)
    {
        if (letters.IsEmpty) return true;
        if (at >= name.Length || !IsSame(name[at], letters[0])) return false;
        if (HasWords(name, at + 1, letters[1..])) return true;
        for (var next = at + 2; next < name.Length; next++)
            if (IsStart(name, next) && HasWords(name, next, letters[1..])) return true;
        return false;
    }

    private static bool IsStart(ReadOnlySpan<char> name, int at) => !NameParts.IsNameLetter(name[at - 1])
        || NameParts.Starts(name[at - 1], name[at], at + 1 < name.Length ? name[at + 1] : '\0');

    private static bool IsSame(char left, char right) => left == right || char.ToUpperInvariant(left) == char.ToUpperInvariant(right);
}
