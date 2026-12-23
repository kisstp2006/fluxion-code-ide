// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.Workbench.Workspace;

/// <summary>A place in a project's text where a package or its version is named, whether the text around it is whole or still being written.</summary>
/// <param name="Package">The name of the package, as far as it is there.</param>
/// <param name="Start">Where the value begins that the place is in.</param>
public sealed record PackagePlace(string Package, bool IsVersion, int Start, int Length)
{
    private static readonly string[] Kinds = ["PackageReference", "PackageVersion", "GlobalPackageReference"], Names = ["Include", "Update"], Versions = ["Version", "VersionOverride"];

    /// <summary>What names and versions of packages are written with.</summary>
    public static bool IsLetter(char letter) => char.IsLetterOrDigit(letter) || letter is '.' or '-' or '_' or '+';

    public static PackagePlace? At(string text, int place)
    {
        var start = place == 0 ? -1 : text.LastIndexOf('<', place - 1);
        if (start < 0) return null;
        var at = start + 1;
        while (at < text.Length && char.IsLetter(text[at])) at++;
        if (!Array.Exists(Kinds, kind => text.AsSpan(start + 1, at - start - 1).SequenceEqual(kind))) return null;

        var package = string.Empty;
        (string Name, int Start, int End)? found = null;
        while (at < text.Length && text[at] is not ('>' or '<'))
        {
            if (!char.IsLetter(text[at]))
            {
                at++;
                continue;
            }

            var name = at;
            while (at < text.Length && char.IsLetter(text[at])) at++;
            var word = text[name..at];
            while (at < text.Length && text[at] is ' ' or '=') at++;
            if (at == text.Length || text[at] is not ('"' or '\'')) continue;
            // A value that is not closed yet goes to the end of its line at most.
            var value = at + 1;
            var end = text.AsSpan(value).IndexOfAny(text[at], '\n', '<');
            end = end < 0 ? text.Length : value + end;
            if (Names.Contains(word)) package = text[value..end];
            if (place >= value && place <= end) found = (word, value, end);
            at = end + 1;
        }

        return found is not var (attribute, from, to) ? null : Names.Contains(attribute) ? new PackagePlace(package, false, from, to - from)
            : Versions.Contains(attribute) && package.Length > 0 ? new PackagePlace(package, true, from, to - from) : null;
    }
}
