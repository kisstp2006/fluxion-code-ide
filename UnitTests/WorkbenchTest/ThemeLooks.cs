// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.RendererCore.UI;

/// <summary>The checks of what a theme makes of an accent, and of the look that the Fluxion editor is set to.</summary>
internal static class ThemeLooks
{
    private const float Close = 0.01f;

    /// <summary>The grounds take on some of the accent, what was chosen beside it turns with it, and words stay as they are.</summary>
    public static void TakeAnAccent()
    {
        var given = WorkbenchData.Load().Themes["Dark"];
        var plain = given.With(new ThemeChoices { Tint = 0 });
        var (red, green, blue) = Channels(plain.Ground);
        True(red == green && green == blue);
        True(given.Ground.G > given.Ground.R, "The ground has nothing of the theme's own accent.");

        var other = given.With(new ThemeChoices { Accent = Hex("#FF3B30"), Tint = 1 });
        True(other.Ground.R > other.Ground.G, "The ground has nothing of the chosen accent.");
        True(InkOf(other, "selected") is var selected && selected.R > selected.G, "What is selected did not turn with the accent.");
        Same(InkOf(given, "text"), InkOf(other, "text"));
        Same(given.CodeColors["keyword"], other.CodeColors["keyword"]);
        Same(Hex("#FF3B30"), other.CodeColors["change.changed"]);
    }

    /// <summary>The colors the editor draws with, as it works them out of the same accent and tint.</summary>
    public static void MatchTheEditor()
    {
        var dark = WorkbenchData.Load().Themes["Dark"];
        Same(Hex("#111716"), dark.Ground);
        Same(Hex("#1D2423"), InkOf(dark, "panel"));
        Same(Hex("#2FD0C2"), dark.Accent);
        Same(Hex("#0F4A46"), InkOf(dark, "selected"));
    }

    /// <summary>The theme that follows the editor has its theme, accent and tint, also those of a theme of the person's own, and does without the editor.</summary>
    public static void FollowTheEditor(string root)
    {
        var without = WorkbenchData.Load(applicationData: root);
        var dark = without.Themes["Dark"];
        Same(dark.Ground, without.Themes[Theme.OfEditor].Ground);
        Equal(false, without.RenewEditorTheme());

        var folder = Directory.CreateDirectory(Path.Combine(root, "Fluxion", "Editor")).FullName;
        var settings = Path.Combine(folder, "settings.json");
        File.WriteAllText(settings, """{ "fluxion.look.theme": "fluxion.light", "fluxion.look.accent": "#ff0000", "fluxion.look.tint": 100 }""");
        True(without.RenewEditorTheme());
        Equal(false, without.RenewEditorTheme());
        var followed = without.Themes[Theme.OfEditor];
        Equal(false, followed.IsDark);
        Same(Hex("#FF0000"), followed.Accent);
        Same(without.Themes["Light"].With(new ThemeChoices { Accent = Hex("#FF0000"), Tint = 1 }).Ground, followed.Ground);

        Directory.CreateDirectory(Path.Combine(folder, "themes"));
        File.WriteAllText(Path.Combine(folder, "themes", "mine.json"), """
            {
              // One of the person's own.
              "base": "fluxion.dark", "accent": "#FF9E58", "tint": 0, "colours": { "panel": "#202428", "code.word": "#ABCDEF" },
            }
            """);
        Write(settings, """{ "fluxion.look.theme": "own/mine", "fluxion.look.edges": true }""");
        True(without.RenewEditorTheme());
        followed = without.Themes[Theme.OfEditor];
        Same(Hex("#FF9E58"), followed.Accent);
        Same(Hex("#202428"), InkOf(followed, "panel"));
        Same(Hex("#ABCDEF"), followed.CodeColors["keyword"]);
        Same(InkOf(followed, "border"), InkOf(followed, "button_edge"));

        // Where grounds are alike, only a line tells one from another.
        Same(InkOf(without.Themes["HighContrast"], "border"), without.Themes["HighContrast"].CardEdge);
        Equal(1f, without.Themes["HighContrast"].CardEdge.A);
        Equal(0f, dark.CardEdge.A);

        Write(settings, "{ this is no settings file");
        True(without.RenewEditorTheme());
        Same(dark.Ground, without.Themes[Theme.OfEditor].Ground);
    }

    /// <summary>Writes a file so that its time is another one, however quickly it follows.</summary>
    private static void Write(string path, string text)
    {
        var before = File.GetLastWriteTimeUtc(path);
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, before.AddSeconds(1));
    }

    /// <summary>What the interface kit reads for an ink, the last line of it.</summary>
    private static Color InkOf(Theme theme, string ink) =>
        Hex(theme.InterfaceText.Split('\n').Last(line => line.StartsWith($"{ink} = ", StringComparison.Ordinal))[(ink.Length + 3)..]);

    private static Color Hex(string text) => Ui.ParseHex(Encoding.UTF8.GetBytes(text), out var color) ? color : throw new InvalidOperationException($"{text} is no color.");

    private static (float Red, float Green, float Blue) Channels(Color color) => (MathF.Round(color.R * 255), MathF.Round(color.G * 255), MathF.Round(color.B * 255));

    private static void Same(Color expected, Color actual)
    {
        if (MathF.Abs(expected.R - actual.R) > Close || MathF.Abs(expected.G - actual.G) > Close || MathF.Abs(expected.B - actual.B) > Close)
            throw new InvalidOperationException($"Expected {Channels(expected)} but received {Channels(actual)}.");
    }

    private static void True(bool value, string problem = "Expected condition to be true.")
    {
        if (!value) throw new InvalidOperationException(problem);
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new InvalidOperationException($"Expected <{expected}> but received <{actual}>.");
    }
}
