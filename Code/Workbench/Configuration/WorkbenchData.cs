// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text.Json;
using System.Text.Json.Serialization;
using Fluxion.Code.EditorCore.Languages;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Workbench.Commands;
using Fluxion.Code.Workbench.Workspace;

namespace Fluxion.Code.Workbench.Configuration;

/// <summary>Sizes, in pixels at a scale of one.</summary>
public sealed record LayoutMetrics
{
    public ushort Gap { get; init; }
    public float TitleHeight { get; init; }
    /// <summary>How high a button in the title is.</summary>
    public float TitleButton { get; init; }
    /// <summary>How wide those are that minimize, maximize and close the window.</summary>
    public float WindowButton { get; init; }
    public float ToolbarHeight { get; init; }
    public float StatusHeight { get; init; }
    public float ActivityWidth { get; init; }
    public float ActivityButton { get; init; }
    public float ActivityIcon { get; init; }
    public float ToolButton { get; init; }
    public float ToolIcon { get; init; }
    public float TabHeight { get; init; }
    public float TabMinimumWidth { get; init; }
    public float TabMaximumWidth { get; init; }
    public float HeaderHeight { get; init; }
    public float BreadcrumbHeight { get; init; }
    public float RowHeight { get; init; }
    public float PanelRadius { get; init; }
    public float TabRadius { get; init; }
    public float SideWidth { get; init; }
    public float SideMinimumWidth { get; init; }
    public float SideMaximumWidth { get; init; }
    public float EditorMinimumWidth { get; init; }
    public float PanelHeight { get; init; }
    public float PanelMinimumHeight { get; init; }
    /// <summary>How wide the panel is where it stands beside the code.</summary>
    public float PanelWidth { get; init; }
    public float PanelMinimumWidth { get; init; }
    public float EditorMinimumHeight { get; init; }
    public float SearchWidth { get; init; }
    /// <summary>The most of a window's width that the search box has.</summary>
    public float SearchShare { get; init; }
    public float QuickWidth { get; init; }
    public int QuickRows { get; init; }
    public float QuickRowHeight { get; init; }
    /// <summary>A line of code below a row of the picker.</summary>
    public float QuickLineHeight { get; init; }
    /// <summary>How many of each kind are shown where all kinds are.</summary>
    public int QuickGroupRows { get; init; }
    public float PopupWidth { get; init; }
    public int PopupRows { get; init; }
    public float CallWidth { get; init; }
    public float MenuWidth { get; init; }
    public float FindWidth { get; init; }
    public float DialogWidth { get; init; }
    public float SettingsWidth { get; init; }
    public float SettingsNavigationWidth { get; init; }
    public float SettingsControlWidth { get; init; }
    public float TemplateListWidth { get; init; }
    public float PackageListWidth { get; init; }
    public float PackageRowHeight { get; init; }
    /// <summary>How far something is pulled before it comes along.</summary>
    public float DragDistance { get; init; }
    public float WelcomeWidth { get; init; }
    public float WelcomePicture { get; init; }
    public float AboutPicture { get; init; }
    /// <summary>How wide the code is when nothing else is in the window.</summary>
    public float ZenWidth { get; init; }
    /// <summary>How far apart the lines are of what is only read, in heights of a letter.</summary>
    public float ReaderSpacing { get; init; }
    /// <summary>How far in a list is in Markdown, for each it is in, and how wide the line before what is quoted is.</summary>
    public float MarkdownIndent { get; init; }
    public float MarkdownQuote { get; init; }
    /// <summary>How large the headings are, from the first to the sixth, in heights of a letter.</summary>
    public float[] MarkdownHeadings { get; init; } = [];
    /// <summary>How many of them have a line below.</summary>
    public int MarkdownLinedHeadings { get; init; }
    public float PickerSize { get; init; }
    public float CreditListWidth { get; init; }
    /// <summary>The room for what a fact is called, beside the fact.</summary>
    public float FactWidth { get; init; }
    public float FoldWidth { get; init; }
    public float AccentLine { get; init; }
    public uint WindowWidth { get; init; }
    public uint WindowHeight { get; init; }
    public uint WindowMinimumWidth { get; init; }
    public uint WindowMinimumHeight { get; init; }
    /// <summary>The largest part of a screen's width and height that a window is made for.</summary>
    public float WindowScreenShare { get; init; }
    public float WideToolbar { get; init; }
    public float NarrowToolbar { get; init; }
    /// <summary>How wide a window has room in its title for all menus.</summary>
    public float MenuBarWidth { get; init; }
}

public sealed record MenuLayout(string Id, string[] Items);
public sealed record TitleBarLayout(string[] Left, string[] Center, string[] Right);
public sealed record ToolbarLayout(string[] Left, string[] Right);
public sealed record ActivityBarLayout(string[] Top, string[] Bottom);
public sealed record StatusBarLayout(string[] Left, string[] Right);

/// <summary>What stands where. Every entry is a command's id, or the name of a part the shell draws.</summary>
public sealed record WorkbenchLayout
{
    /// <summary>The line between two groups of a menu.</summary>
    public const string Separator = "-";

    public required LayoutMetrics Metrics { get; init; }
    public required MenuLayout[] MenuBar { get; init; }
    public required Dictionary<string, string[]> ContextMenus { get; init; }
    /// <summary>The kinds of things the picker can be switched to, and the letters that some are asked for with.</summary>
    public required string[] QuickKinds { get; init; }
    public required Dictionary<string, string> QuickPrefixes { get; init; }
    /// <summary>The commands of the start page that have a card with what they are for, and those below them.</summary>
    public required string[] WelcomeCards { get; init; }
    public required string[] Welcome { get; init; }
    /// <summary>The file of the picture beside the program's name.</summary>
    public required string Logo { get; init; }
    public required TitleBarLayout TitleBar { get; init; }
    /// <summary>The title of a window with nothing but code in it.</summary>
    public required TitleBarLayout PlainTitleBar { get; init; }
    public required string[] WindowButtons { get; init; }
    public required ToolbarLayout Toolbar { get; init; }
    public required ActivityBarLayout ActivityBar { get; init; }
    /// <summary>The buttons at the end of a row of tabs.</summary>
    public required string[] TabRow { get; init; }
    /// <summary>The views that are in the second side bar until a person moves them.</summary>
    public required string[] SecondSideBar { get; init; }
    public required string[] Panels { get; init; }
    public required StatusBarLayout StatusBar { get; init; }
    public required Dictionary<string, string> Icons { get; init; }
    /// <summary>The tint of a command that stands out: good, warning, bad or accent.</summary>
    public required Dictionary<string, string> Tints { get; init; }
    /// <summary>What the file dialog offers, by the word for it.</summary>
    public required Dictionary<string, string[]> OpenFilters { get; init; }
    public required Dictionary<string, string[]> SolutionFilters { get; init; }
    public required Dictionary<string, string[]> ProjectFilters { get; init; }
    public required Dictionary<string, string[]> ProfileFilters { get; init; }
    /// <summary>What the list of profiles offers below them.</summary>
    public required string[] ProfileCommands { get; init; }
    /// <summary>The icon of each kind of entry in the tree of a solution.</summary>
    public required Dictionary<SolutionNodeKind, string> TreeIcons { get; init; }
    /// <summary>The icons of files that do not have the one of their language.</summary>
    public required FileIcons[] FileIcons { get; init; }
    /// <summary>Where the editor of the Fluxion engine is looked for: paths with variables of the system, or names of programs.</summary>
    public required string[] FluxionEditors { get; init; }
    /// <summary>The extensions of what code is generated from in a project of the engine, wherever in it the files are.</summary>
    public required string[] FluxionSources { get; init; }
}

/// <summary>What the files with some extensions look like in lists.</summary>
/// <param name="Color">One of the theme's colors for code, or null for a quiet one.</param>
public sealed record FileIcons(string Icon, string? Color, string[] Extensions);

/// <summary>A file that can be added to a project.</summary>
/// <param name="Name">What it is called unless it is told otherwise.</param>
/// <param name="Text">The file its text is in.</param>
/// <param name="Needs">Packages that it needs one of, or null.</param>
/// <param name="Text">The file of its text among the templates.</param>
public sealed record ItemTemplate(string Id, string Icon, string Name, string Text, string[]? Needs = null)
{
    /// <summary>Whether a person made it. It is called what its file is then.</summary>
    [JsonIgnore] public bool IsOwn { get; init; }
}

/// <summary>What is asked and offered where solutions and projects are made and changed.</summary>
public sealed record ProjectPages
{
    public required SettingDefinition[] NewSolution { get; init; }
    /// <summary>The files a solution may start with, by the row that says whether it does.</summary>
    public required Dictionary<string, string> SolutionFiles { get; init; }
    public required SettingDefinition[] NewProject { get; init; }
    /// <summary>The templates that go before the others, by their short names.</summary>
    public required string[] UsualTemplates { get; init; }
    public required SettingDefinition[] Properties { get; init; }
    public required ItemTemplate[] Items { get; init; }
    /// <summary>What the page of packages asks beside its lists.</summary>
    public required SettingDefinition[] Packages { get; init; }
}

/// <summary>Which drawing of the icon font each icon is.</summary>
public sealed record IconFont
{
    /// <summary>The kit's own, by its names.</summary>
    public required Dictionary<string, string> Kit { get; init; }
    public required Dictionary<string, string> Own { get; init; }
    /// <summary>All that the font has, in the order of its letters.</summary>
    [JsonIgnore] public string[] Drawings { get; init; } = [];
}

/// <summary>Files of the system's fonts, the best first.</summary>
public sealed record FontChoices(string[] Text, string[] Strong, string[] Code, string[] Slanted);

public sealed class DataException(string file, Exception inner) : Exception($"{file}: {inner.Message}", inner);

/// <summary>Everything of the program's look, words and keys that is not code: read once from its data files.</summary>
public sealed class WorkbenchData
{
    private const string DefaultLocale = "en", CreditFolder = "Credits";
    private const float WholeTint = 100;
    /// <summary>The letter of the icon font's first drawing.</summary>
    private const char FirstIcon = '\uF000';

    private readonly string _directory;
    private ProjectPages? _projects;
    private CreditList? _credits;

    private readonly Dictionary<string, Theme> _themes;
    private readonly EditorTheme _editorTheme;

    private WorkbenchData(string directory, string? userDirectory, string? applicationData)
    {
        _directory = directory;
        UserDirectory = userDirectory;
        Layout = Read(Path.Combine(directory, "Layouts", "Default.json"), DataJson.Default.WorkbenchLayout);
        Icons = Read(Path.Combine(directory, "Icons", "Icons.json"), DataJson.Default.IconFont) with { Drawings = File.ReadAllLines(Path.Combine(directory, "Icons", "Icons.txt")) };
        Fonts = Read(Path.Combine(directory, "Fonts", "Fonts.json"), DataJson.Default.FontChoices);
        Settings = Read(Path.Combine(directory, "Settings", "Settings.json"), DataJson.Default.SettingDefinitionArray);
        Languages = Read(Path.Combine(directory, "Languages", "Languages.json"), DataJson.Default.LanguageDefinitionArray);
        Syntax = Read(Path.Combine(directory, "Languages", "Syntax.json"), DataJson.Default.DictionaryStringString);
        Keys = Read(Path.Combine(directory, "Keymaps", "Default.json"), DataJson.Default.DictionaryStringDictionaryStringString);
        var themes = Configuration.Theme.ReadAll(Files(directory, "Themes", "*.theme"));
        _editorTheme = new EditorTheme(Read(Path.Combine(directory, "Themes", "Editor.json"), DataJson.Default.EditorThemeRules), applicationData, themes);
        _themes = new Dictionary<string, Theme>(StringComparer.OrdinalIgnoreCase) { [Configuration.Theme.OfEditor] = _editorTheme.Read() };
        foreach (var (id, theme) in themes) _themes[id] = theme;
        var words = Files(directory, "Locales", "*.json")
            .ToDictionary(path => Path.GetFileNameWithoutExtension(path)!, path => Read(path, DataJson.Default.DictionaryStringString), StringComparer.OrdinalIgnoreCase);
        Locales = words.ToDictionary(pair => pair.Key, pair => new Locale(pair.Value, words[DefaultLocale]), StringComparer.OrdinalIgnoreCase);
    }

    public string? UserDirectory { get; }
    public WorkbenchLayout Layout { get; }
    public IconFont Icons { get; }
    public FontChoices Fonts { get; }
    public SettingDefinition[] Settings { get; }
    public LanguageDefinition[] Languages { get; }
    /// <summary>A classification's name to a theme's code colour.</summary>
    public Dictionary<string, string> Syntax { get; }
    public Dictionary<string, Dictionary<string, string>> Keys { get; }
    /// <summary>The themes by their ids, the one that is as the Fluxion editor is set before the others.</summary>
    public IReadOnlyDictionary<string, Theme> Themes => _themes;
    public IReadOnlyDictionary<string, Locale> Locales { get; }

    /// <summary>The program's data, with the person's own themes and languages beside it.</summary>
    /// <param name="applicationData">The folder that programs keep a person's settings in. Without it no other program's are looked at.</param>
    public static WorkbenchData Load(string? directory = null, string? userDirectory = null, string? applicationData = null) =>
        new(directory ?? Path.Combine(AppContext.BaseDirectory, "Data", "Base"), userDirectory, applicationData);

    /// <summary>The theme that is set, with the accent and tint that are set, or the first where there is none of that name.</summary>
    public Theme Theme(Settings settings) => Chosen(Themes.GetValueOrDefault(settings.Text("appearance.theme")) ?? Themes.Values.First(), settings);

    /// <summary>A theme with the accent and tint that are set.</summary>
    public static Theme Chosen(Theme theme, Settings settings) => theme.With(new ThemeChoices
    {
        Accent = Configuration.Theme.TryParse(settings.Text("appearance.accent"), out var accent) ? accent : null, Tint = theme.Tint * settings.Number("appearance.tint") / WholeTint,
    });

    /// <summary>Reads again how the Fluxion editor is set, if that changed. Says whether it did.</summary>
    public bool RenewEditorTheme()
    {
        if (!_editorTheme.HasChanged) return false;
        _themes[Configuration.Theme.OfEditor] = _editorTheme.Read();
        return true;
    }

    public Locale Locale(Settings settings) => Locales.GetValueOrDefault(settings.Text("appearance.language")) ?? Locales.Values.First();

    /// <summary>Read when it is first asked for: a start has no use for it.</summary>
    public ProjectPages Projects => _projects ??= Read(Path.Combine(_directory, "Projects", "Projects.json"), DataJson.Default.ProjectPages);

    /// <summary>Read when the About page is first opened.</summary>
    public CreditList Credits => _credits ??= Read(Path.Combine(_directory, CreditFolder, "Credits.json"), DataJson.Default.CreditList);

    public string LicenseText(Credit credit) => File.ReadAllText(Path.Combine(_directory, CreditFolder, credit.Text)).ReplaceLineEndings("\n").TrimEnd();

    public const string TemplateFolder = "Templates";
    private string GivenTemplate(string name) => Path.Combine(_directory, "Projects", TemplateFolder, name);

    /// <summary>The text of a new file. The person's own goes before the given one.</summary>
    public string Template(string name)
    {
        var own = UserFile(Path.Combine(TemplateFolder, name));
        return File.ReadAllText(own is not null && File.Exists(own) ? own : GivenTemplate(name)).ReplaceLineEndings("\n");
    }

    /// <summary>The templates that a person made, but for those that only go before a given one.</summary>
    public ItemTemplate[] OwnTemplates() => UserFile(TemplateFolder) is not { } folder || !Directory.Exists(folder) ? [] :
        [.. Directory.GetFiles(folder).Select(static path => Path.GetFileName(path)).Where(name => !File.Exists(GivenTemplate(name))).Order(StringComparer.CurrentCultureIgnoreCase)
            .Select(static name => new ItemTemplate(string.Empty, "template", Path.GetFileNameWithoutExtension(name), name) { IsOwn = true })];

    /// <summary>Reads the fonts of the window. The one who asked disposes them.</summary>
    public InterfaceFonts LoadFonts() => InterfaceFonts.Load(Path.Combine(_directory, "Fonts"), Fonts.Text, Fonts.Strong, Fonts.Code, Fonts.Slanted, IconFontFile);

    /// <summary>The font that the icons are letters of.</summary>
    public string IconFontFile => Path.Combine(_directory, "Icons", "Icons.ttf");

    /// <summary>An icon as text in the icon font.</summary>
    /// <param name="icon">Its name in the kit or in the program.</param>
    public string LetterOf(string icon)
    {
        var drawing = Icons.Kit.GetValueOrDefault(icon) ?? Icons.Own[icon];
        var place = Array.IndexOf(Icons.Drawings, drawing);
        return place >= 0 ? ((char)(FirstIcon + place)).ToString() : throw new InvalidDataException($"The icon {icon} is the drawing {drawing}, which the font does not have.");
    }

    public string Picture(string name) => Path.Combine(_directory, "Pictures", name);
    public string? UserFile(string name) => UserDirectory is null ? null : Path.Combine(UserDirectory, name);

    private readonly Dictionary<string, LanguageDefinition?> _languageByName = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The language of a file, by its name without folders.</summary>
    public LanguageDefinition? LanguageOf(string name)
    {
        if (_languageByName.TryGetValue(name, out var known)) return known;
        return _languageByName[name] = FindLanguage(name);
    }

    private const string UsualFileIcon = "file";
    private readonly Dictionary<string, (string Icon, string? Color)> _iconByName = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The icon of a file, by its name without folders, and the color for code that it has, if any.</summary>
    public (string Icon, string? Color) IconOf(string name)
    {
        if (_iconByName.TryGetValue(name, out var known)) return known;
        var extension = Path.GetExtension(name);
        var own = Array.Find(Layout.FileIcons, icons => icons.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase));
        return _iconByName[name] = own is not null ? (own.Icon, own.Color) : LanguageOf(name) is { } language ? (language.Icon, language.IconColor) : (UsualFileIcon, null);
    }

    private LanguageDefinition? FindLanguage(string name)
    {
        var extension = Path.GetExtension(name);
        return Array.Find(Languages, language => language.FileNames.Contains(name, StringComparer.OrdinalIgnoreCase)) ??
            Array.Find(Languages, language => language.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase));
    }

    internal static T Read<T>(string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type)
    {
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllBytes(path), type) ?? throw new JsonException("The file is empty.");
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new DataException(path, error);
        }
    }

    private string[] Files(string directory, string folder, string pattern)
    {
        var own = UserDirectory is null ? null : Path.Combine(UserDirectory, folder);
        var files = Directory.GetFiles(Path.Combine(directory, folder), pattern);
        return own is not null && Directory.Exists(own) ? [.. files, .. Directory.GetFiles(own, pattern)] : files;
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true, WriteIndented = true, UseStringEnumConverter = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(WorkbenchLayout))]
[JsonSerializable(typeof(SavedLayout))]
[JsonSerializable(typeof(ProjectPages))]
[JsonSerializable(typeof(IconFont))]
[JsonSerializable(typeof(EditorThemeRules))]
[JsonSerializable(typeof(CreditList))]
[JsonSerializable(typeof(FontChoices))]
[JsonSerializable(typeof(SettingDefinition[]))]
[JsonSerializable(typeof(LanguageDefinition[]))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(Dictionary<string, Dictionary<string, string>>))]
[JsonSerializable(typeof(Dictionary<string, JsonElement>))]
[JsonSerializable(typeof(Macro[]))]
[JsonSerializable(typeof(WorkspaceBookmarks[]))]
[JsonSerializable(typeof(Session))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(string))]
internal sealed partial class DataJson : JsonSerializerContext;
