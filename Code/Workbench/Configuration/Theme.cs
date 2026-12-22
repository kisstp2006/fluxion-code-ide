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
    private const string CodePrefix = "code.";

    private Theme(string id, string name, bool isDark, string interfaceText, Dictionary<string, Color> codeColors) =>
        (Id, Name, IsDark, InterfaceText, CodeColors) = (id, name, isDark, interfaceText, codeColors);

    public string Id { get; }
    public string Name { get; }
    public bool IsDark { get; }
    /// <summary>The lines the interface kit reads.</summary>
    public string InterfaceText { get; }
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
        var kit = new StringBuilder();
        var colors = new Dictionary<string, Color>(StringComparer.Ordinal);
        ReadInto(id, []);
        return new Theme(id, name, isDark, kit.ToString(), colors);

        void ReadInto(string from, HashSet<string> seen)
        {
            if (!seen.Add(from) || !texts.TryGetValue(from, out var text))
                throw new InvalidDataException($"The theme '{id}' builds on '{from}', which is not there or builds on itself.");
            var lines = text.Split('\n').Select(Split).Where(line => line.Key.Length > 0).ToArray();
            if (Array.Find(lines, line => line.Key == "base").Value is { } under) ReadInto(under, seen);
            foreach (var (key, value) in lines)
            {
                if (key == "name") name = value;
                else if (key == "dark") isDark = bool.Parse(value);
                else if (key.StartsWith(CodePrefix, StringComparison.Ordinal))
                {
                    if (!Ui.ParseHex(Encoding.UTF8.GetBytes(value), out var color)) throw new InvalidDataException($"{from}: '{value}' is no colour.");
                    colors[key[CodePrefix.Length..]] = color;
                }
                else if (key != "base") kit.Append(key).Append(" = ").Append(value).Append('\n');
            }
        }
    }

    private static (string Key, string Value) Split(string line)
    {
        var text = line.AsSpan().Trim();
        var at = text.IndexOf('=');
        return at <= 0 || text[0] == '#' ? (string.Empty, string.Empty) : (text[..at].Trim().ToString(), text[(at + 1)..].Trim().ToString());
    }
}
