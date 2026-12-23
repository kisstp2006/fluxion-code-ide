// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Fluxion.Code.EditorCore.Documents;

/// <summary>What the .editorconfig files above a file say of it.</summary>
public static class EditorConfig
{
    public const string FileName = ".editorconfig";
    private const int MostNumbers = 1000;

    /// <summary>The properties of a file: the nearest folder's go over those above it, and a later section over an earlier one.</summary>
    public static Dictionary<string, string> Read(string path)
    {
        var files = new Stack<(string Folder, string[] Lines)>();
        for (var folder = Path.GetDirectoryName(path); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            if (LinesOf(Path.Combine(folder, FileName)) is not { } lines) continue;
            files.Push((folder, lines));
            if (IsRoot(lines)) break;
        }

        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (folder, lines) in files)
        {
            var relative = Path.GetRelativePath(folder, path).Replace(Path.DirectorySeparatorChar, '/');
            var isOurs = false;
            foreach (var line in lines)
                if (SectionOf(line) is { } section) isOurs = Fits(section, relative);
                else if (isOurs && PropertyOf(line) is var (name, value)) properties[name] = value;
        }

        return properties;
    }

    /// <summary>How long a line should be at most, where the properties of a file tell it.</summary>
    public static int? LongestLine(IReadOnlyDictionary<string, string> properties) =>
        int.TryParse(properties.GetValueOrDefault("max_line_length"), NumberStyles.None, CultureInfo.InvariantCulture, out var columns) && columns > 0 ? columns : null;

    private static string[]? LinesOf(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllLines(path) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsRoot(string[] lines) => lines.TakeWhile(static line => SectionOf(line) is null)
        .Any(static line => PropertyOf(line) is var (name, value) && name.Equals("root", StringComparison.OrdinalIgnoreCase) && value.Equals("true", StringComparison.OrdinalIgnoreCase));

    private static string? SectionOf(string line) => line.Trim() is ['[', .. var section, ']'] ? section : null;

    private static (string Name, string Value)? PropertyOf(string line)
    {
        var text = line.Trim();
        if (text.StartsWith('#') || text.StartsWith(';') || text.IndexOf('=') is not (> 0 and var at)) return null;
        return (text[..at].TrimEnd(), text[(at + 1)..].TrimStart());
    }

    private static bool Fits(string section, string relative)
    {
        try
        {
            // It reads each letter once, whatever a file asks for.
            return Regex.IsMatch(relative, PatternOf(section), RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>A section's name as a regular expression over the path from its folder.</summary>
    private static string PatternOf(string section)
    {
        // Without a folder it is about files of that name anywhere below.
        var pattern = new StringBuilder(section.Contains('/') ? "^" : "^(?:.*/)?");
        var braces = 0;
        for (var at = section.StartsWith('/') ? 1 : 0; at < section.Length; at++)
        {
            switch (section[at])
            {
                case '\\' when at + 1 < section.Length: Letter(section[++at]); break;
                case '*' when at + 1 < section.Length && section[at + 1] == '*':
                    pattern.Append(".*");
                    at++;
                    break;
                case '*': pattern.Append("[^/]*"); break;
                case '?': pattern.Append("[^/]"); break;
                case '[' when section.IndexOf(']', at) is > 0 and var end:
                    var letters = section[(at + 1)..end];
                    var isOther = letters.StartsWith('!');
                    pattern.Append(isOther ? "[^" : "[").Append((isOther ? letters[1..] : letters).Replace("\\", "\\\\").Replace("^", "\\^")).Append(']');
                    at = end;
                    break;
                case '{' when section.IndexOf('}', at) is > 0 and var end && NumbersOf(section[(at + 1)..end]) is { } numbers:
                    pattern.Append(numbers);
                    at = end;
                    break;
                case '{':
                    braces++;
                    pattern.Append("(?:");
                    break;
                case '}' when braces > 0:
                    braces--;
                    pattern.Append(')');
                    break;
                case ',' when braces > 0: pattern.Append('|'); break;
                default: Letter(section[at]); break;
            }
        }

        return pattern.Append('$').ToString();

        void Letter(char letter) => pattern.Append(Regex.Escape(letter.ToString()));
    }

    /// <summary>Reads "1..12" as any of these numbers.</summary>
    private static string? NumbersOf(string range)
    {
        if (range.IndexOf("..", StringComparison.Ordinal) is not (> 0 and var dots)) return null;
        if (!int.TryParse(range.AsSpan(0, dots), CultureInfo.InvariantCulture, out var first) || !int.TryParse(range.AsSpan(dots + 2), CultureInfo.InvariantCulture, out var last)) return null;
        if (last < first || (long)last - first >= MostNumbers) return null;
        return $"(?:{string.Join('|', Enumerable.Range(first, last - first + 1).Select(static number => number.ToString(CultureInfo.InvariantCulture)))})";
    }
}
