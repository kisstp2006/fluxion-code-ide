// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Configuration;

/// <summary>What is chosen over a theme.</summary>
public sealed record ThemeChoices
{
    /// <summary>Another accent, or null for the theme's own.</summary>
    public Color? Accent { get; init; }
    /// <summary>How much of the accent the grounds take on, from 0 to 1, or null for as much as the theme says.</summary>
    public float? Tint { get; init; }
    /// <summary>Lines that go over the theme's.</summary>
    public IReadOnlyList<(string Key, string Value)> Lines { get; init; } = [];
}

/// <summary>
/// A theme's file: the interface kit's own lines, and beside them the program's: its name, the theme it builds on
/// (base), whether it is dark, how much of the accent its grounds take on (tint, from 0 to 100), which colors those are
/// (tinted), which turn with the accent (with_accent), the line around its cards (card_edge), and the colors of code
/// (code.*). An ink or a color of code can be the name of another in place of a color.
/// </summary>
public sealed class Theme
{
    /// <summary>The theme that is as the Fluxion editor is set.</summary>
    public const string OfEditor = "Editor";

    private const string CodePrefix = "code.", PaletteKey = "palette", GroundKey = "window", AccentKey = "accent", SelectedKey = "selected", QuietKey = "dim_text", OnAccentKey = "look.primary.text", CardEdgeKey = "card_edge";
    private const float WholeTint = 100;

    // What a ground takes on at a whole tint: so much of its lightness goes, and so much of the accent's color comes. Among
    // dark grounds the lighter ones take on far more of it, among light ones all the same. The Fluxion editor does it so too.
    private const float MostDarkening = 0.07f, MostChroma = 0.047f, ChromaOfBlack = 0.28f, ChromaByLightness = 15, ChromaOfLight = 0.83f;

    /// <summary>What words need on their ground.</summary>
    private const float ReadableContrast = 4.5f, LightnessStep = 0.01f;

    private readonly Source _source;
    private readonly Dictionary<string, Color> _colors = [];

    /// <param name="ChosenBeside">The accent that the theme's colors were chosen beside, which is not always the one it has.</param>
    private sealed record Source(string Id, string Name, bool IsDark, float Tint, Color Accent, Color ChosenBeside, (string Key, string Value)[] Lines, HashSet<string> Tinted, HashSet<string> WithAccent);

    private Theme(Source source)
    {
        _source = source;
        var last = new Dictionary<string, string>();
        foreach (var (key, value) in source.Lines) last[key] = value;
        foreach (var key in last.Keys) ColorOf(key, last);
        if (_colors.TryGetValue(OnAccentKey, out var onAccent)) _colors[OnAccentKey] = Readable(onAccent, Accent);
        if (_colors.TryGetValue(SelectedKey, out var selected) && _colors.TryGetValue(QuietKey, out var quiet)) _colors[SelectedKey] = GroundFor(quiet, selected, IsDark);

        var kit = new StringBuilder();
        var code = new Dictionary<string, Color>(StringComparer.Ordinal);
        // The kit takes all of its colors anew with a palette, so that goes before them.
        if (last.TryGetValue(PaletteKey, out var palette)) kit.Append(PaletteKey).Append(" = ").Append(palette).Append('\n');
        foreach (var (key, value) in source.Lines.Where(static line => line.Key is not (PaletteKey or CardEdgeKey)))
        {
            var isColor = _colors.TryGetValue(key, out var color);
            if (!key.StartsWith(CodePrefix, StringComparison.Ordinal)) kit.Append(key).Append(" = ").Append(isColor ? HexOf(color) : value).Append('\n');
            else code[key[CodePrefix.Length..]] = isColor ? color : throw new InvalidDataException($"{Id}: '{value}' is no color.");
        }

        (InterfaceText, CodeColors, Ground, CardEdge) = (kit.ToString(), code, _colors.GetValueOrDefault(GroundKey), _colors.GetValueOrDefault(CardEdgeKey));
    }

    public string Id => _source.Id;
    public string Name => _source.Name;
    public bool IsDark => _source.IsDark;
    public Color Accent => _source.Accent;
    /// <summary>How much of the accent the grounds take on, from 0 to 1.</summary>
    public float Tint => _source.Tint;
    /// <summary>The lines the interface kit reads.</summary>
    public string InterfaceText { get; }
    /// <summary>The window's own color, for the time before anything is drawn in it.</summary>
    public Color Ground { get; }
    /// <summary>The line around cards, or a clear color where they have none.</summary>
    public Color CardEdge { get; }
    public IReadOnlyDictionary<string, Color> CodeColors { get; }

    /// <summary>The theme with what is chosen over it.</summary>
    public Theme With(ThemeChoices choices) => As(Id, Name, choices);

    /// <summary>What is chosen over this theme as another one, which can be chosen over in turn.</summary>
    public Theme As(string id, string name, ThemeChoices choices) => new(_source with
    {
        Id = id, Name = name, Accent = choices.Accent ?? _source.Accent, Tint = Math.Clamp(choices.Tint ?? _source.Tint, 0, 1), Lines = [.. _source.Lines, .. choices.Lines],
        // A color that comes with the choice was made for it.
        WithAccent = [.. _source.WithAccent.Except(choices.Lines.Select(static line => line.Key))],
    });

    public static Dictionary<string, Theme> ReadAll(IEnumerable<string> paths)
    {
        var texts = paths.ToDictionary(path => Path.GetFileNameWithoutExtension(path)!, File.ReadAllText, StringComparer.OrdinalIgnoreCase);
        return texts.Keys.Order(StringComparer.OrdinalIgnoreCase).ToDictionary(id => id, id => new Theme(Read(id, texts)), StringComparer.OrdinalIgnoreCase);
    }

    public static bool TryParse(string text, out Color color) => Ui.ParseHex(Encoding.UTF8.GetBytes(text), out color);

    private static Source Read(string id, Dictionary<string, string> texts)
    {
        var source = new Source(id, id, IsDark: true, Tint: 0, default, default, [], [], []);
        var kept = new List<(string, string)>();
        ReadInto(id, []);
        return source with { ChosenBeside = source.Accent, Lines = [.. kept] };

        void ReadInto(string from, HashSet<string> seen)
        {
            if (!seen.Add(from) || !texts.TryGetValue(from, out var text))
                throw new InvalidDataException($"The theme '{id}' builds on '{from}', which is not there or builds on itself.");
            var lines = text.Split('\n').Select(Split).Where(line => line.Key.Length > 0).ToArray();
            if (Array.Find(lines, line => line.Key == "base").Value is { } under) ReadInto(under, seen);
            foreach (var (key, value) in lines)
            {
                if (key == AccentKey) source = source with { Accent = TryParse(value, out var accent) ? accent : throw new InvalidDataException($"{from}: '{value}' is no color.") };
                switch (key)
                {
                    case "base": break;
                    case "name": source = source with { Name = value }; break;
                    case "dark": source = source with { IsDark = bool.Parse(value) }; break;
                    case "tint": source = source with { Tint = float.Parse(value, System.Globalization.CultureInfo.InvariantCulture) / WholeTint }; break;
                    case "tinted": source.Tinted.UnionWith(NamesIn(value)); break;
                    case "with_accent": source.WithAccent.UnionWith(NamesIn(value)); break;
                    default: kept.Add((key, value)); break;
                }
            }
        }
    }

    private static string[] NamesIn(string value) => value.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Works out the color of a line, or none where it says something else.</summary>
    private bool ColorOf(string key, Dictionary<string, string> lines, int depth = 0)
    {
        if (_colors.ContainsKey(key)) return true;
        if (!lines.TryGetValue(key, out var value)) return false;
        if (key == AccentKey) _colors[key] = Accent;
        else if (value.StartsWith('#') && TryParse(value, out var color))
            _colors[key] = _source.Tinted.Contains(key) ? Tinted(color, Accent, Tint, IsDark) : _source.WithAccent.Contains(key) ? Turned(color, _source.ChosenBeside, Accent) : color;
        // A line of a look names an ink too, which the kit looks up itself.
        else if (depth <= lines.Count && !key.StartsWith("look.", StringComparison.Ordinal) && ColorOf(value, lines, depth + 1)) _colors[key] = _colors[value];
        else return false;
        return true;
    }

    /// <summary>A ground with some of the accent's color in it. A light one keeps its lightness, for the dark words on it.</summary>
    private static Color Tinted(Color ground, Color accent, float tint, bool isDark)
    {
        var (plain, color) = (OkLab.Of(ground), OkLab.Of(accent));
        var share = isDark ? MathF.Min(1, ChromaOfBlack + ChromaByLightness * MathF.Pow(plain.Lightness, 3)) : ChromaOfLight;
        // A gray accent has no hue to give.
        return tint == 0 ? ground : new OkLab(plain.Lightness * (isDark ? 1 - MostDarkening * tint : 1), MathF.Min(MostChroma, color.Chroma) * share * tint, color.Hue).ToColor(ground.A);
    }

    /// <summary>A color that was chosen beside one accent, beside another: as light as it was, and turned as far.</summary>
    private static Color Turned(Color color, Color from, Color to)
    {
        var (own, before, after) = (OkLab.Of(color), OkLab.Of(from), OkLab.Of(to));
        var strength = before.Chroma > 0 ? MathF.Min(1, after.Chroma / before.Chroma) : 0;
        return before == after ? color : new OkLab(own.Lightness, own.Chroma * strength, own.Hue + after.Hue - before.Hue).ToColor(color.A);
    }

    /// <summary>A ground, taken away from the words on it only as far as they need.</summary>
    private static Color GroundFor(Color words, Color ground, bool isDark)
    {
        for (var own = OkLab.Of(ground); OkLab.Contrast(words, ground) < ReadableContrast && own.Lightness is > LightnessStep and < 1 - LightnessStep;)
        {
            own = own with { Lightness = own.Lightness + (isDark ? -LightnessStep : LightnessStep) };
            ground = own.ToColor(ground.A);
        }

        return ground;
    }

    /// <summary>A color for words, lighter or darker only as far as they need on a ground.</summary>
    private static Color Readable(Color words, Color ground)
    {
        if (OkLab.Contrast(words, ground) >= ReadableContrast) return words;
        var own = OkLab.Of(words);
        for (var by = LightnessStep; by <= 1; by += LightnessStep)
        {
            if (OkLab.Contrast((own with { Lightness = MathF.Min(1, own.Lightness + by) }).ToColor(words.A), ground) >= ReadableContrast)
                return (own with { Lightness = MathF.Min(1, own.Lightness + by) }).ToColor(words.A);
            if (OkLab.Contrast((own with { Lightness = MathF.Max(0, own.Lightness - by) }).ToColor(words.A), ground) >= ReadableContrast)
                return (own with { Lightness = MathF.Max(0, own.Lightness - by) }).ToColor(words.A);
        }

        return words;
    }

    public static string HexOf(Color color) => $"#{ByteOf(color.R):X2}{ByteOf(color.G):X2}{ByteOf(color.B):X2}{ByteOf(color.A):X2}";
    private static int ByteOf(float channel) => (int)MathF.Round(Math.Clamp(channel, 0, 1) * byte.MaxValue);

    private static (string Key, string Value) Split(string line)
    {
        var text = line.AsSpan().Trim();
        var at = text.IndexOf('=');
        return at <= 0 || text[0] == '#' ? (string.Empty, string.Empty) : (text[..at].Trim().ToString(), text[(at + 1)..].Trim().ToString());
    }
}
