// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;

namespace Fluxion.Code.EditorCore.Text;

public enum NameStyle { Camel, Pascal, Snake }

/// <summary>The words inside a name, as in "camelCase", "XMLReader" and "snake_case".</summary>
public static class NameParts
{
    public static bool IsNameLetter(char character) => char.IsLetterOrDigit(character) || character == '_';

    /// <summary>Whether a part starts at a letter, by the ones around it.</summary>
    public static bool Starts(char before, char letter, char after) => letter != '_' &&
        (before == '_' || char.IsUpper(letter) && (!char.IsUpper(before) || char.IsLower(after)));

    /// <summary>Writes each name in a text another way. Marks before and after a name stay.</summary>
    public static string Restyle(string text, NameStyle style)
    {
        var made = new StringBuilder(text.Length);
        for (var at = 0; at < text.Length;)
        {
            var end = at;
            while (end < text.Length && IsNameLetter(text[end])) end++;
            if (end == at) made.Append(text[at++]);
            else
            {
                AppendName(made, text.AsSpan(at, end - at), style);
                at = end;
            }
        }

        return made.ToString();
    }

    private static void AppendName(StringBuilder made, ReadOnlySpan<char> name, NameStyle style)
    {
        var core = name.Trim('_');
        if (core.IsEmpty)
        {
            made.Append(name);
            return;
        }

        var before = name.IndexOf(core[0]);
        made.Append(name[..before]);
        for (var index = 0; index < core.Length; index++)
        {
            var letter = core[index];
            if (letter == '_') continue;
            var starts = index > 0 && Starts(core[index - 1], letter, index + 1 < core.Length ? core[index + 1] : '\0');
            if (starts && style == NameStyle.Snake) made.Append('_');
            made.Append(starts && style != NameStyle.Snake || index == 0 && style == NameStyle.Pascal ? char.ToUpperInvariant(letter) : char.ToLowerInvariant(letter));
        }

        made.Append(name[(before + core.Length)..]);
    }
}
