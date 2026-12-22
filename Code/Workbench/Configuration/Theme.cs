// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Configuration;

/// <summary>
/// A theme's file: the interface kit's own lines, and beside them the program's: its name, the theme it builds on
/// (base), whether it is dark, and the colours of code (code.*).
/// </summary>
public sealed class Theme
{
    private const string CodePrefix = "code.", GroundKey = "window";

    private Theme(string id, string name, bool isDark, string interfaceText, Color ground, Dictionary<string, Color> codeColors) =>
        (Id, Name, IsDark, InterfaceText, Ground, CodeColors) = (id, name, isDark, interfaceText, ground, codeColors);

    public string Id { get; }
    public string Name { get; }
    public bool IsDark { get; }
    /// <summary>The lines the interface kit reads.</summary>
    public string InterfaceText { get; }
    /// <summary>The window's own colour, for the time before anything is drawn in it.</summary>
    public Color Ground { get; }
    public IReadOnlyDictionary<string, Color> CodeColors { get; }

    public static Dictionary<string, Theme> ReadAll(IEnumerable<string> paths)
    {
        var texts = paths.ToDictionary(path => Path.GetFileNameWithoutExtension(path)!, File.ReadAllText, StringComparer.OrdinalIgnoreCase);
        return texts.Keys.Order(StringComparer.OrdinalIgnoreCase).ToDictionary(id => id, id => Read(id, texts), StringComparer.OrdinalIgnoreCase);
    }

    private static Theme Read(string id, Dictionary<string, string> texts)
    {
        var name = id;
        var isDark = true;
        var ground = default(Color);
        var kit = new StringBuilder();
        var colors = new Dictionary<string, Color>(StringComparer.Ordinal);
        ReadInto(id, []);
        return new Theme(id, name, isDark, kit.ToString(), ground, colors);

        void ReadInto(string from, HashSet<string> seen)
        {
            if (!seen.Add(from) || !texts.TryGetValue(from, out var text))
                throw new InvalidDataException($"The theme '{id}' builds on '{from}', which is not there or builds on itself.");
            var lines = text.Split('\n').Select(Split).Where(line => line.Key.Length > 0).ToArray();
            if (Array.Find(lines, line => line.Key == "base").Value is { } under) ReadInto(under, seen);
            foreach (var (key, value) in lines)
            {
                if (key == GroundKey) ground = ColorOf(value, from);
                if (key == "name") name = value;
                else if (key == "dark") isDark = bool.Parse(value);
                else if (key.StartsWith(CodePrefix, StringComparison.Ordinal))
                    colors[key[CodePrefix.Length..]] = ColorOf(value, from);
                else if (key != "base") kit.Append(key).Append(" = ").Append(value).Append('\n');
            }
        }
    }

    private static Color ColorOf(string value, string file) => Ui.ParseHex(Encoding.UTF8.GetBytes(value), out var color)
        ? color : throw new InvalidDataException($"{file}: '{value}' is no colour.");

    private static (string Key, string Value) Split(string line)
    {
        var text = line.AsSpan().Trim();
        var at = text.IndexOf('=');
        return at <= 0 || text[0] == '#' ? (string.Empty, string.Empty) : (text[..at].Trim().ToString(), text[(at + 1)..].Trim().ToString());
    }
}
