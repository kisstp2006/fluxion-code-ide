// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text.Json;

namespace Fluxion.Code.Tooling.Client;

public enum TemplateOptionKind { Toggle, Text, Choice }

public sealed record TemplateChoice(string Value, string Name);

/// <param name="Argument">What it is called on a command line.</param>
public sealed record TemplateOption(string Argument, string Name, string About, TemplateOptionKind Kind, string Default, TemplateChoice[] Choices);

/// <summary>A template as it is for some of its frameworks: each version of .NET brings its own.</summary>
public sealed record TemplateVersion(string[] Frameworks, TemplateOption[] Options, bool CanSkipRestore);

/// <param name="DefaultName">What a project of it is called unless it is told otherwise.</param>
/// <param name="Versions">The newest first.</param>
public sealed record ProjectTemplate(string Name, string ShortName, string DefaultName, string About, string Author, string[] Classes, TemplateVersion[] Versions)
{
    public string[] Frameworks { get; } = [.. Versions.SelectMany(static version => version.Frameworks).Distinct(StringComparer.OrdinalIgnoreCase)];
    public TemplateOption[] OptionsFor(string? framework) => VersionFor(framework).Options;
    internal TemplateVersion VersionFor(string? framework) => Array.Find(Versions, version => version.Frameworks.Contains(framework, StringComparer.OrdinalIgnoreCase)) ?? Versions[0];
}

/// <summary>Reads the list the SDK keeps of its templates and of those that were installed.</summary>
public static class TemplateList
{
    internal const string Language = "C#";
    private const string Framework = "Framework", SkipRestore = "skipRestore", UsualName = "Project1";
    /// <summary>Stands before the letter of a name that is a key in other programs.</summary>
    private const string KeyMark = "_";
    /// <summary>Asked for by themselves, or the SDK's own matter.</summary>
    private static readonly string[] NoOptions = ["name", "language", "type", Framework, SkipRestore];

    public static ProjectTemplate[] Read(ReadOnlyMemory<byte> list)
    {
        using var json = JsonDocument.Parse(list);
        return [.. json.RootElement.GetProperty("TemplateInfo").EnumerateArray()
            .Where(static entry => entry.TryGetProperty("TagsCollection", out var tags) && TextOf(tags, "type") == "project" && TextOf(tags, "language") == Language)
            .GroupBy(static entry => TextOf(entry, "GroupIdentity") is { Length: > 0 } group ? group : TextOf(entry, "Identity"), StringComparer.OrdinalIgnoreCase)
            .Select(static group =>
            {
                var entries = group.OrderByDescending(static entry => entry.TryGetProperty("Precedence", out var precedence) ? precedence.GetInt32() : 0).ToArray();
                var newest = entries[0];
                return new ProjectTemplate(TextOf(newest, "Name"), newest.GetProperty("ShortNameList")[0].GetString()!, TextOf(newest, "DefaultName") is { Length: > 0 } usual ? usual : UsualName, TextOf(newest, "Description"), TextOf(newest, "Author"),
                    [.. newest.GetProperty("Classifications").EnumerateArray().Select(static name => name.GetString()!)], [.. entries.Select(VersionOf)]);
            })
            .OrderBy(static template => template.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    private static TemplateVersion VersionOf(JsonElement entry)
    {
        // What the options are called on a command line is another text in the same form.
        using var host = JsonDocument.Parse(TextOf(entry, "HostData") is { Length: > 0 } text ? text : "{}");
        var symbols = host.RootElement.TryGetProperty("symbolInfo", out var found) ? found : default;
        var frameworks = Array.Empty<string>();
        var options = new List<TemplateOption>();
        var canSkipRestore = false;
        foreach (var parameter in entry.GetProperty("Parameters").EnumerateArray())
        {
            var name = TextOf(parameter, "Name");
            canSkipRestore |= name == SkipRestore;
            if (name == Framework) frameworks = [.. ChoicesOf(parameter).Select(static choice => choice.Value)];
            var symbol = symbols.ValueKind == JsonValueKind.Object && symbols.TryGetProperty(name, out var said) ? said : default;
            if (NoOptions.Contains(name) || TextOf(symbol, "isHidden").Equals("true", StringComparison.OrdinalIgnoreCase)) continue;
            var kind = TextOf(parameter, "DataType") switch { "bool" => TemplateOptionKind.Toggle, "choice" => TemplateOptionKind.Choice, _ => TemplateOptionKind.Text };
            options.Add(new TemplateOption($"--{(TextOf(symbol, "longName") is { Length: > 0 } longName ? longName : name)}",
                TextOf(parameter, "DisplayName") is { Length: > 0 } title ? title.Replace(KeyMark, string.Empty, StringComparison.Ordinal) : name, TextOf(parameter, "Description"), kind, TextOf(parameter, "DefaultValue"), ChoicesOf(parameter)));
        }

        return new TemplateVersion(frameworks, [.. options], canSkipRestore);
    }

    private static TemplateChoice[] ChoicesOf(JsonElement parameter) => !parameter.TryGetProperty("Choices", out var choices) || choices.ValueKind != JsonValueKind.Object ? []
        : [.. choices.EnumerateObject().Select(static choice => new TemplateChoice(choice.Name, TextOf(choice.Value, "DisplayName") is { Length: > 0 } name ? name : choice.Name))];

    private static string TextOf(JsonElement element, string name) => element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value) ? string.Empty
        : value.ValueKind == JsonValueKind.String ? value.GetString()! : value.ValueKind == JsonValueKind.Null ? string.Empty : value.GetRawText();
}
