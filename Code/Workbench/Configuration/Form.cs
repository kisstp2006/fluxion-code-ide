// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Globalization;
using System.Text.Json;

namespace Fluxion.Code.Workbench.Configuration;

/// <summary>Values by their names, as the rows of a page show and change them.</summary>
public interface IFieldValues
{
    bool IsOn(string id);
    int Number(string id);
    string Text(string id);
    /// <summary>Whether nobody has set it.</summary>
    bool IsDefault(string id);
    void Set(string id, bool value);
    void Set(string id, double value);
    void Set(string id, string value);
    void Reset(string id);
}

/// <summary>The values of a page that is filled in, all kept as text.</summary>
public sealed class Form(IEnumerable<SettingDefinition> fields) : IFieldValues
{
    private const string On = "true", Off = "false";
    private readonly Dictionary<string, string> _defaults = fields.ToDictionary(field => field.Id, field => field.Default.ValueKind == JsonValueKind.String ? field.Default.GetString()! : field.Default.GetRawText());
    private readonly Dictionary<string, string> _own = [];

    public event Action<string>? Changed;

    public IReadOnlyDictionary<string, string> Own => _own;

    public bool IsOn(string id) => Text(id).Equals(On, StringComparison.OrdinalIgnoreCase);
    public int Number(string id) => (int)Math.Round(double.Parse(Text(id), CultureInfo.InvariantCulture));
    public string Text(string id) => _own.TryGetValue(id, out var own) ? own : _defaults.GetValueOrDefault(id, string.Empty);
    public bool IsDefault(string id) => !_own.ContainsKey(id);

    public void Set(string id, bool value) => Set(id, value ? On : Off);
    public void Set(string id, double value) => Set(id, value.ToString(CultureInfo.InvariantCulture));

    public void Set(string id, string value)
    {
        if (Text(id) == value) return;
        _own[id] = value;
        Changed?.Invoke(id);
    }

    public void Reset(string id)
    {
        if (_own.Remove(id)) Changed?.Invoke(id);
    }

    /// <summary>Gives another value to what is not set.</summary>
    public void Suggest(string id, string value) => _defaults[id] = value;
}
