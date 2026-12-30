// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Fluxion.Code.Workbench.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<SettingKind>))]
public enum SettingKind
{
    Toggle, Number, Text, Choice,
    /// <summary>A text that is a folder on the disk.</summary>
    Folder,
    /// <summary>A text that is a color, or empty for none of its own. The options are the ones that are offered.</summary>
    Color,
}

/// <summary>A setting there is: its kind, its default and its limits. The settings page is made from these.</summary>
public sealed record SettingDefinition
{
    public required string Id { get; init; }
    public required string Group { get; init; }
    public required SettingKind Kind { get; init; }
    public required JsonElement Default { get; init; }
    public double Minimum { get; init; }
    public double Maximum { get; init; }
    /// <summary>How much one press of less or more is. The JSON reader keeps a default only where it can set the property later.</summary>
    public double Step { get; set; } = 1;
    public string[]? Options { get; init; }
    /// <summary>What the options are called where no words are kept for them.</summary>
    public string[]? OptionNames { get; init; }
    /// <summary>Its name and what is told of it, where no words are kept for them.</summary>
    public string? Name { get; init; }
    public string? About { get; init; }
    /// <summary>Where the options come from when they are not listed: the themes or the locales.</summary>
    public string? Source { get; init; }
}

/// <summary>The settings' values: the person's own where there is one, else the default. Saved on every change.</summary>
public sealed class Settings : IFieldValues
{
    public const string FileName = "settings.json";
    private readonly Dictionary<string, SettingDefinition> _definitions;
    private readonly Dictionary<string, JsonElement> _own = [];
    /// <summary>The texts that were asked for. A value would make another one each time, and some are asked for in every frame.</summary>
    private readonly Dictionary<string, string> _texts = [];
    private readonly string? _path;

    public Settings(IEnumerable<SettingDefinition> definitions, string? path)
    {
        _definitions = definitions.ToDictionary(definition => definition.Id);
        _path = path;
        Problem = Load();
    }

    /// <summary>Why the person's file could not be read. It is then never written over.</summary>
    public string? Problem { get; private set; }

    /// <summary>Whether the file is being changed by someone else. Nothing can be set until it is read again.</summary>
    public bool IsHeld { get; set; }

    public event Action? Changed;

    public bool IsOn(string id) => Value(id).GetBoolean();
    public int Number(string id) => (int)Math.Round(Value(id).GetDouble());
    public string Text(string id) => _texts.TryGetValue(id, out var known) ? known : _texts[id] = Value(id).GetString()!;
    public bool IsDefault(string id) => !_own.ContainsKey(id);

    public void Set(string id, bool value) => Set(id, JsonSerializer.SerializeToElement(value, DataJson.Default.Boolean));
    public void Set(string id, double value) => Set(id, JsonSerializer.SerializeToElement(value, DataJson.Default.Double));
    public void Set(string id, string value) => Set(id, JsonSerializer.SerializeToElement(value, DataJson.Default.String));

    public void Reset(string id)
    {
        if (IsHeld || !_own.Remove(id)) return;
        _texts.Remove(id);
        Store();
    }

    /// <summary>Reads the file again after it was edited by hand.</summary>
    public void Reload()
    {
        var before = _definitions.Keys.ToDictionary(id => id, id => Value(id).GetRawText());
        _own.Clear();
        _texts.Clear();
        Problem = Load();
        if (before.Any(pair => Value(pair.Key).GetRawText() != pair.Value)) Changed?.Invoke();
    }

    private JsonElement Value(string id) => _own.TryGetValue(id, out var own) ? own : _definitions[id].Default;

    private void Set(string id, JsonElement value)
    {
        var definition = _definitions[id];
        if (IsHeld || Valid(definition, value) is not { } valid || valid.GetRawText() == Value(id).GetRawText()) return;
        if (valid.GetRawText() == definition.Default.GetRawText()) _own.Remove(id);
        else _own[id] = valid;
        _texts.Remove(id);
        Store();
    }

    private void Store()
    {
        if (_path is not null && Problem is null) UserFile.Write(_path, _own, DataJson.Default.DictionaryStringJsonElement);
        Changed?.Invoke();
    }

    private string? Load()
    {
        if (_path is null || !File.Exists(_path)) return null;
        try
        {
            // What this version does not know is kept in the file for the one that does.
            foreach (var (id, value) in WorkbenchData.Read(_path, DataJson.Default.DictionaryStringJsonElement))
                if (!_definitions.TryGetValue(id, out var definition)) _own[id] = value;
                else if (Valid(definition, value) is { } valid) _own[id] = valid;
            return null;
        }
        catch (DataException error)
        {
            return error.InnerException!.Message;
        }
    }

    private static JsonElement? Valid(SettingDefinition definition, JsonElement value) => definition.Kind switch
    {
        SettingKind.Toggle => value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value : null,
        SettingKind.Number => value.ValueKind == JsonValueKind.Number
            ? JsonSerializer.SerializeToElement(Math.Clamp(value.GetDouble(), definition.Minimum, definition.Maximum), DataJson.Default.Double) : null,
        SettingKind.Color => value.ValueKind == JsonValueKind.String && (value.GetString()!.Length == 0 || Theme.TryParse(value.GetString()!, out _)) ? value : null,
        _ => value.ValueKind == JsonValueKind.String && definition.Options?.Contains(value.GetString()) != false ? value : null,
    };
}

/// <summary>Files the program keeps for a person.</summary>
internal static class UserFile
{
    /// <summary>Writes beside the file and then takes its place, so a crash leaves the old one whole.</summary>
    public static void Write(string path, Action<Stream> write)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var fresh = path + ".new";
        using (var file = File.Create(fresh)) write(file);
        File.Move(fresh, path, overwrite: true);
    }

    public static void Write<T>(string path, T value, JsonTypeInfo<T> type) => Write(path, file => JsonSerializer.Serialize(file, value, type));
}
