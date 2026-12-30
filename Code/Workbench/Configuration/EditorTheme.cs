// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text.Json;

namespace Fluxion.Code.Workbench.Configuration;

/// <summary>How the settings of the Fluxion editor become a theme here: where they are, what they are called, and which theme and colors here are which there.</summary>
/// <param name="Own">What stands before the name of a theme of the person's own.</param>
/// <param name="Switches">Lines that a setting adds while it is on.</param>
/// <param name="Colors">The editor's colors to the theme's lines that have them.</param>
internal sealed record EditorThemeRules(string Name, string Folder, string Settings, string OwnThemes, string Theme, string Accent, string Tint, string Own, Dictionary<string, string> Themes,
    string Contrast, string HighContrast, string HighContrastTheme, Dictionary<string, Dictionary<string, string>> Switches, Dictionary<string, string[]> Colors);

/// <summary>The theme that is as the Fluxion editor is set. The editor's files are only read, and without them it is the first theme there is a rule for.</summary>
internal sealed class EditorTheme(EditorThemeRules rules, string? applicationData, IReadOnlyDictionary<string, Theme> themes)
{
    private const string FileEnd = ".json";
    private const float WholeTint = 100;
    private static readonly JsonDocumentOptions AsPeopleWrite = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private readonly string? _folder = applicationData is null ? null : Path.Combine(applicationData, rules.Folder);
    private string? _ownTheme;
    private (DateTime Settings, DateTime Theme) _read;

    /// <summary>Whether the editor's files are others than the last time they were read.</summary>
    public bool HasChanged => _folder is not null && Times() != _read;

    public Theme Read()
    {
        _ownTheme = null;
        var choices = new ThemeChoices();
        var first = rules.Themes.Values.First();
        var name = first;
        if (_folder is not null && Open(Path.Combine(_folder, rules.Settings)) is { } settings)
        {
            var id = TextOf(settings, rules.Theme) ?? string.Empty;
            if (id.StartsWith(rules.Own, StringComparison.Ordinal))
            {
                _ownTheme = Path.Combine(_folder, rules.OwnThemes, id[rules.Own.Length..] + FileEnd);
                if (Open(_ownTheme) is { } own)
                {
                    id = TextOf(own, "base") ?? string.Empty;
                    choices = Over(choices, own, "accent", "tint") with { Lines = [.. ColorsOf(own)] };
                }
            }

            name = TextOf(settings, rules.Contrast) == rules.HighContrast ? rules.HighContrastTheme : rules.Themes.GetValueOrDefault(id, first);
            choices = Over(choices, settings, rules.Accent, rules.Tint);
            foreach (var (setting, lines) in rules.Switches)
                if (settings.TryGetProperty(setting, out var value) && value.ValueKind == JsonValueKind.True) choices = choices with { Lines = [.. choices.Lines, .. lines.Select(static line => (line.Key, line.Value))] };
        }

        if (_folder is not null) _read = Times();
        return themes[name].As(Theme.OfEditor, rules.Name, choices);
    }

    private static ThemeChoices Over(ThemeChoices choices, JsonElement from, string accent, string tint) => choices with
    {
        Accent = Theme.TryParse(TextOf(from, accent) ?? string.Empty, out var color) ? color : choices.Accent,
        Tint = from.TryGetProperty(tint, out var share) && share.ValueKind == JsonValueKind.Number ? share.GetSingle() / WholeTint : choices.Tint,
    };

    private IEnumerable<(string, string)> ColorsOf(JsonElement theme) => theme.TryGetProperty("colours", out var colors) && colors.ValueKind == JsonValueKind.Object
        ? colors.EnumerateObject().Where(static color => color.Value.ValueKind == JsonValueKind.String && Theme.TryParse(color.Value.GetString()!, out _))
            .SelectMany(color => rules.Colors.GetValueOrDefault(color.Name, []).Select(line => (line, color.Value.GetString()!)))
        : [];

    private static string? TextOf(JsonElement from, string name) => from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>What a file says, or null where it is not there or cannot be read: the editor may be writing it, or be of another version.</summary>
    private static JsonElement? Open(string path)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path), AsPeopleWrite);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private (DateTime, DateTime) Times() => (File.GetLastWriteTimeUtc(Path.Combine(_folder!, rules.Settings)), _ownTheme is null ? default : File.GetLastWriteTimeUtc(_ownTheme));
}
