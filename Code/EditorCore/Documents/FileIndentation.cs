// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Globalization;

namespace Fluxion.Code.EditorCore.Documents;

/// <summary>What a file is indented with, and how far, as far as that is known.</summary>
public readonly record struct FileIndentation(bool? UsesTabs, int? Width)
{
    private const int MostLines = 10_000, LeastWidth = 2, MostWidth = 8, WidestAllowed = 16;

    /// <summary>This, with what is not known here taken from another.</summary>
    public FileIndentation Or(FileIndentation other) => new(UsesTabs ?? other.UsesTabs, Width ?? (UsesTabs is null || UsesTabs == other.UsesTabs ? other.Width : null));

    /// <summary>By the properties of its .editorconfig.</summary>
    public static FileIndentation Of(IReadOnlyDictionary<string, string> properties)
    {
        var style = properties.GetValueOrDefault("indent_style")?.ToLowerInvariant();
        var size = properties.GetValueOrDefault("indent_size");
        if (size is null || size.Equals("tab", StringComparison.OrdinalIgnoreCase)) size = properties.GetValueOrDefault("tab_width");
        return new FileIndentation(style switch { "tab" => true, "space" => false, _ => null },
            int.TryParse(size, CultureInfo.InvariantCulture, out var width) && width is > 0 and <= WidestAllowed ? width : null);
    }

    /// <summary>By the text: whether more lines start with tabs or spaces, and by how many spaces most of them differ from the one before.</summary>
    public static FileIndentation Detect(string text)
    {
        var (tabs, spaces, lines, last) = (0, 0, 0, 0);
        Span<int> steps = stackalloc int[MostWidth + 1];
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            if (++lines > MostLines) break;
            var depth = line.IndexOfAnyExcept(' ');
            if (depth < 0) continue;
            if (line[depth] == '\t')
            {
                tabs++;
                continue;
            }

            if (depth > 0) spaces++;
            if (Math.Abs(depth - last) is >= LeastWidth and <= MostWidth and var step) steps[step]++;
            last = depth;
        }

        if (tabs > spaces) return new FileIndentation(true, null);
        var width = 0;
        for (var step = LeastWidth; step <= MostWidth; step++)
            if (steps[step] > steps[width]) width = step;
        return width > 0 ? new FileIndentation(false, width) : default;
    }
}
