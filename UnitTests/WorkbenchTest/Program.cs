// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using Fluxion.Code.Workbench.Output;
using Fluxion.Code.Workbench.Workspace;
using Fluxion.Code.EditorCore.Search;
using Fluxion.Code.EditorCore.Text;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Workbench.Clipboard;
using Fluxion.Code.Workbench.Commands;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Code.Workbench.Shell;
using Fluxion.Platform;
using Fluxion.RendererCore.UI;

var checks = new List<(string Name, Action Run)>
{
    ("output retention is bounded by lines and characters", OutputRetention),
    ("workspace tree filters generated folders and expands lazily", WorkspaceTreeExpansion),
    ("a file goes under the one whose name it begins with, by rules", FileTrees.Nested),
    ("files under files stay open when their folder is read again", () => WithWorkspace(FileTrees.InAFolder)),
    ("a tree of files shows only what is looked for", FileTrees.Filtered),
    ("a tree of a solution shows only what is looked for", SolutionTrees.Filtered),
    ("a solution shows its folders, projects, what they depend on and their files", SolutionTrees.Shown),
    ("what is open in a solution stays open when it is read again", SolutionTrees.KeptOpen),
    ("what is kept twice at once is remembered without a word", RememberedAtOnce),
    ("a project's properties change, and nothing else in it", ProjectTexts.Properties),
    ("what a project lists is added, changed and taken out in place", ProjectTexts.Items),
    ("the templates of the SDK are told once each, with the options of each framework", TemplateLists.Read),
    ("versions go to where the solution keeps them", TemplateLists.Central),
    ("a reference that closes a circle is told with its way round", ProjectPlanning.Circles),
    ("a file becomes a template without its name and namespace", ProjectPlanning.Templates),
    ("a new file has the namespace of its folder", ProjectPlanning.Namespaces),
    ("the projects that refer to a renamed one follow it", ProjectPlanning.Renamed),
    ("a new solution comes with the files it is to have", ProjectPlanning.NewSolutions),
    ("packages are changed where a project or the central file says them", PackagePlanning.AreMadeInTheFiles),
    ("each package of a project is told once, over all its frameworks", PackagePlanning.InUse),
    ("the package at a place of a project's file is found, written to the end or not", PackagePlanning.Places),
    ("versions are in the order packages have", PackagePlanning.KnowWhatIsNewer),
    ("a form keeps what was filled in over what is suggested", ProjectPlanning.Forms),
    ("file search is bounded and skips generated folders", FileList),
    ("files are ranked by name before path", FileRanking),
    ("text search reads files, unsaved text and leaves binaries out", TextInFiles),
    ("every layout, keymap and setting has its words in each language", DataIsWhole),
    ("a theme takes another accent and tint, and its words stay readable", ThemeLooks.TakeAnAccent),
    ("the dark theme has the colors of the Fluxion editor", ThemeLooks.MatchTheEditor),
    ("a theme follows how the Fluxion editor is set", () => WithWorkspace(ThemeLooks.FollowTheEditor)),
    ("a project of the Fluxion engine is found around a folder, and the editor for it", () => WithWorkspace(FluxionProjects.Find)),
    ("a start knows its workspace and the place in a file", () => WithWorkspace(Starting.KnowWhatToOpen)),
    ("a start is handed to the window that has its workspace open", () => WithWorkspace(Starting.FindTheWindow)),
    ("every icon is a drawing of the program's own font", IconsAreDrawn),
    ("everything others made has its credit and its license", CreditsAreWhole),
    ("the version tells its commit where it was built from one", VersionIsRead),
    ("settings keep only what was changed and survive a broken file", OwnSettings),
    ("a person's keys go over the given ones", OwnKeys),
    ("a shortcut can be two strokes, and the last one written wins over what it hides", ShortcutsOfTwo),
    ("what was copied is kept, the latest first and each once", CopiedBefore),
    ("copied code has its colours for other programs", CopiedColors),
    ("the clipboard gets the text and its colours at once", BothOnClipboard),
    ("a macro keeps what was done, and not what was undone", RecordedMacro),
    ("macros are kept in a file, and their keys go over the others", KeptMacros),
    ("a session comes back as it was saved", SavedSession),
    ("a Markdown page is cut into words and rows", MarkdownPages.AreCut),
    ("a Markdown page knows where the lines of its text are", MarkdownPages.HaveLines),
    ("a Markdown page keeps the heights of what stayed", MarkdownPages.KeepHeights),
    ("a Markdown page finds its headings by their links", MarkdownPages.HavePlaces),
    ("a profile is kept, and another put in its place", Profiles.AreSwitched),
    ("a profile goes elsewhere in a file", Profiles.AreTakenElsewhere),
    ("a file with more than a profile in it is refused", Profiles.AreRefused),
    ("editors divide the room into rows and columns", SplitGrids.AreDivided),
    ("the room of an editor that goes is the others'", SplitGrids.AreJoined),
    ("editors are sized without pushing others away", SplitGrids.AreSized),
    ("rows and columns come back as they were saved", SplitGrids.AreKept),
    ("the branch is read from a repository above the folder", Branch),
    ("git tells what changed, and stages, commits and discards", Git),
    ("keys become what a terminal's programs know", TerminalKeys),
    ("a window has its size at the screen's scale and fits on it", WindowSizes),
};

checks.AddRange(SearchDocumentTests.All);
foreach (var (name, run) in checks)
{
    run();
    Console.WriteLine($"PASS {name}");
}

Console.WriteLine($"{checks.Count} workbench checks passed.");

static void CopiedBefore()
{
    var history = new CopyHistory(mostEntries: 3, mostCharacters: 20);
    history.Add("    one", "one");
    history.Add("two", "two");
    history.Add("    one", "one");
    Equal("    one,two", string.Join(',', history.Entries));
    // What was trimmed for others goes in as it was, for as long as it is what the clipboard has.
    Equal("    one", history.Meant("one"));
    Equal("two", history.Meant("two"));
    history.Add("  a\n  b", "a\nb");
    Equal("  a\n  b", history.Meant("a\r\nb"));
    history.Add("three", "three");
    Equal("three,  a\n  b,    one", string.Join(',', history.Entries));
    history.Add(string.Empty, string.Empty);
    Equal(3, history.Entries.Count);
    // One that is larger than all of it is still the latest.
    history.Add(new string('x', 50), "x");
    Equal(1, history.Entries.Count);
    history.Add("four", "four");
    Equal("four", string.Join(',', history.Entries));
}

static void CopiedColors()
{
    Color blue = new(0, 0, 1), green = new(0, 1, 0), white = new(1, 1, 1), black = new(0, 0, 0);
    var buffer = new EditorBuffer("  var a = \"<é>\";\n  b & c;");
    var html = ColoredHtml.Write(buffer, [(2, 16), (19, 25)], [new ColoredRun(0, 5, blue), new ColoredRun(10, 15, green), new ColoredRun(23, 24, blue)], white, black, 13);
    Equal("<span style=\"color:#0000FF\">var</span> a = <span style=\"color:#00FF00\">\"&lt;é&gt;\"</span>;\nb &amp; <span style=\"color:#0000FF\">c</span>;", html[(html.IndexOf('>') + 1)..^"</pre>".Length]);
    True(html.StartsWith("<pre style=\"") && html.Contains("color:#FFFFFF;background-color:#000000"));

    // The format counts in bytes.
    var bytes = HtmlFormat.Wrap(html);
    var told = Encoding.UTF8.GetString(bytes).Split("\r\n").TakeWhile(static line => line.Contains(':') && line[0] != '<').Select(static line => line.Split(':')).ToDictionary(static pair => pair[0], static pair => pair[1]);
    Equal(html, Encoding.UTF8.GetString(bytes[int.Parse(told["StartFragment"])..int.Parse(told["EndFragment"])]));
    Equal("<html>", Encoding.UTF8.GetString(bytes, int.Parse(told["StartHTML"]), 6));
    Equal(bytes.Length, int.Parse(told["EndHTML"]));
}

static void BothOnClipboard() => OwnClipboard.Run(() =>
{
    const uint UnicodeText = 13;
    new SystemClipboard(null!, window: 0).Put("á\nb", "<pre>á\nb</pre>");
    Equal("á\r\nb", OwnClipboard.TextOf(UnicodeText, Encoding.Unicode));
    True(OwnClipboard.TextOf(OwnClipboard.RegisterClipboardFormatW(HtmlFormat.Name), Encoding.UTF8).Contains("<!--StartFragment--><pre>á\nb</pre><!--EndFragment-->"));
});

static void RecordedMacro()
{
    var (buffer, recorder) = (new EditorBuffer(string.Empty), new MacroRecorder());
    Type("ab");
    buffer.MoveTo(0, extendSelection: false);
    recorder.Ran("text.lineStart", buffer);
    recorder.Ran("view.palette", buffer);
    Type("c");
    Equal("ab|text.lineStart|c", Said());

    buffer.Undo();
    recorder.Ran("text.undo", buffer);
    Equal("ab|text.lineStart", Said());
    buffer.Redo();
    recorder.Ran("text.redo", buffer);
    Equal("ab|text.lineStart|c", Said());
    buffer.Undo();
    recorder.Ran("text.undo", buffer);
    Type("d");
    Equal("ab|text.lineStart|d", Said());

    // A completed word takes the place of what was typed of it.
    Type("Con");
    recorder.Replaced(before: 3, after: 1, "Console", buffer);
    Equal("ab|text.lineStart|d|text.delete|+Console", Said());

    // Another text has its own steps back.
    var other = new EditorBuffer("x");
    recorder.Ran("text.right", other);
    recorder.Ran("text.undo", other);
    Equal("ab|text.lineStart|d|text.delete|+Console|text.right", Said());

    void Type(string text)
    {
        foreach (var letter in text)
        {
            buffer.Insert(letter.ToString(), typed: true);
            recorder.Typed(letter.ToString(), buffer);
        }
    }

    string Said() => string.Join('|', recorder.Steps.Select(static step => step.Run ?? step.Type ?? $"+{step.Insert}"));
}

static void KeptMacros()
{
    var folder = Directory.CreateTempSubdirectory("fluxion-code-macros-");
    try
    {
        var path = Path.Combine(folder.FullName, MacroList.FileName);
        var list = MacroList.Load(path);
        Equal(0, list.All.Count);
        list.With(new Macro("Wrap", "Ctrl+K 1", [new MacroStep { Run = "text.lineStart" }, new MacroStep { Type = "é(" }])).Save(path);
        list = MacroList.Load(path);
        Equal(("Wrap", "Ctrl+K 1", "text.lineStart", "é("), (list.All[0].Name, list.All[0].Keys, list.All[0].Steps[0].Run, list.All[0].Steps[1].Type));
        // One of the same name takes its place.
        Equal("Ctrl+K 2", list.With(new Macro("wrap", "Ctrl+K 2", [])).All.Single().Keys);

        var data = WorkbenchData.Load();
        True(Shortcut.TryParse("Ctrl+K 1", out var keys));
        Equal("macro:Wrap", new Keymap(data, list.Keys).CommandFor("text", keys));
        Equal<string?>(null, new Keymap(data).CommandFor("text", keys));

        // A file that cannot be read is told of and left alone.
        File.WriteAllText(path, "[ { ");
        list = MacroList.Load(path);
        True(list.Problem is not null && list.All.Count == 0);
    }
    finally
    {
        folder.Delete(recursive: true);
    }
}

static void WindowSizes()
{
    const float Share = 0.87f;
    var fullHd = new Rect { Width = 1920, Height = 1032 };
    var ultraHd = new Rect { Width = 3840, Height = 2064 };
    Equal((1440u, 898u), WindowSizing.Pixels(1440, 898, 1, fullHd, Share));
    Equal((1800u, 1125u), WindowSizing.Pixels(1440, 900, 1.25f, ultraHd, Share));
    Equal((2880u, 1796u), WindowSizing.Pixels(1440, 900, 2, ultraHd, Share));
    Equal((1670u, 898u), WindowSizing.Pixels(1440, 900, 2, fullHd, Share));
    Equal((1280u, 800u), WindowSizing.Pixels(640, 400, 2, fullHd, Share));
    Equal((2880u, 1800u), WindowSizing.Pixels(1440, 900, 2, null, Share));
}

static void OutputRetention()
{
    var output = new WorkbenchOutput(new WorkbenchOutputOptions { MaximumLines = 2, MaximumCharacters = 6 });
    output.Add("a\nbb\nccc");
    Equal(2, output.Count);
    Equal("bb", output.Snapshot[0].Text);
    Equal("ccc", output.Snapshot[1].Text);

    output.Add("123456789");
    Equal(1, output.Count);
    Equal("123456", output.Snapshot[0].Text);
    Equal("123456", Encoding.UTF8.GetString(output.Snapshot[0].Utf8));
}

static void WorkspaceTreeExpansion()
{
    WithWorkspace(root =>
    {
        Directory.CreateDirectory(Path.Combine(root, "Beta"));
        Directory.CreateDirectory(Path.Combine(root, "alpha"));
        Directory.CreateDirectory(Path.Combine(root, "bin"));
        File.WriteAllText(Path.Combine(root, "Main.cs"), "class Main {}");
        File.WriteAllText(Path.Combine(root, "bin", "Generated.cs"), "class Generated {}");
        File.WriteAllText(Path.Combine(root, "Beta", "Nested.cs"), "class Nested {}");

        var tree = new WorkspaceTree(root);
        var rootChildren = WorkspaceTree.ReadChildren(tree.Root, new ExcludedFolders(["bin"]), FileNesting.Parse(string.Empty), CancellationToken.None);
        tree.SetChildren(tree.Root, rootChildren);
        Equal(3, tree.VisibleNodes.Count);
        Equal("alpha", tree.VisibleNodes[0].Node.Name);
        Equal("Beta", tree.VisibleNodes[1].Node.Name);
        Equal("Main.cs", tree.VisibleNodes[2].Node.Name);

        var beta = tree.VisibleNodes[1].Node;
        beta.IsExpanded = true;
        tree.SetChildren(beta, WorkspaceTree.ReadChildren(beta, new ExcludedFolders(["bin"]), FileNesting.Parse(string.Empty), CancellationToken.None));
        Equal(4, tree.VisibleNodes.Count);
        Equal("Nested.cs", tree.VisibleNodes[2].Node.Name);
        Equal((uint)1, tree.VisibleNodes[2].Depth);
    });
}

static void FileList() => WithWorkspace(root =>
{
    foreach (var folder in (string[])[".git", "obj", "src", "src/bin"]) Directory.CreateDirectory(Path.Combine(root, folder));
    foreach (var file in (string[])["Main.cs", ".git/Hidden.cs", "obj/Generated.cs", "src/Worker.cs", "src/bin/Output.cs"])
        File.WriteAllText(Path.Combine(root, file), string.Empty);
    var excluded = ExcludedFolders.Parse(".git, bin, obj");
    var all = WorkspaceFiles.List(root, excluded, new WorkspaceLimits(), CancellationToken.None);
    Equal("Main.cs|Worker.cs", string.Join("|", all.Paths.Select(Path.GetFileName).Order()));
    True(!all.IsTruncated);
    True(excluded.Hold(root, Path.Combine(root, "src", "bin", "Output.cs")));
    True(WorkspaceFiles.List(root, excluded, new WorkspaceLimits { MaximumFiles = 1 }, CancellationToken.None).IsTruncated);
    True(WorkspaceFiles.List(root, excluded, new WorkspaceLimits { MaximumDirectories = 1 }, CancellationToken.None).IsTruncated);
});

static void FileRanking()
{
    string[] files = ["C:/w/theme/Other.cs", "C:/w/a/MyTheme.cs", "C:/w/a/Theme.cs", "C:/w/a/Unrelated.txt"];
    var ranked = WorkspaceFiles.Rank("C:/w", files, "theme", 10);
    Equal("C:/w/a/Theme.cs", ranked[0]);
    Equal("C:/w/a/MyTheme.cs", ranked[1]);
    True(!ranked.Contains(files[3]));
    Equal(1, WorkspaceFiles.Rank("C:/w", files, "theme", 1).Count);

    // Of many the closest come first as well, wherever they are in the list.
    string[] many = [.. Enumerable.Range(0, 5000).Select(static number => $"C:/w/a/The{number}me.cs"), files[1], .. Enumerable.Range(0, 5000).Select(static number => $"C:/w/theme/{number}.cs"), files[2]];
    Equal("C:/w/a/Theme.cs C:/w/a/MyTheme.cs C:/w/theme/0.cs C:/w/theme/1.cs", string.Join(' ', WorkspaceFiles.Rank("C:/w", many, "theme", 4)));
    Equal(300, WorkspaceFiles.Rank("C:/w", many, "t", 300).Distinct().Count());
}

static void TextInFiles() => WithWorkspace(root =>
{
    var (first, second, binary) = (Path.Combine(root, "a.txt"), Path.Combine(root, "b.txt"), Path.Combine(root, "c.bin"));
    File.WriteAllText(first, "one\n  needle and needle\n");
    File.WriteAllText(second, "nothing");
    File.WriteAllBytes(binary, [0, .. Encoding.UTF8.GetBytes("needle")]);
    var search = TextSearch.Create(new SearchQuery("needle"), out _)!;
    var unsaved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [second] = "a needle now" };
    var result = WorkspaceTextSearch.Find([first, second, binary], search, unsaved, new TextSearchLimits(), CancellationToken.None);
    Equal(3, result.Count);
    Equal(2, result.Files.Length);
    var match = result.Files.Single(file => file.Path == first).Lines[0];
    Equal((2, 3, 6), (match.Line, match.Column, match.Length));
    var (changes, unread) = WorkspaceTextSearch.Replace([first, second, binary], search, "pin", new Dictionary<string, string?> { [second] = "a needle now" }, new TextSearchLimits(), CancellationToken.None);
    Equal((2, 0), (changes.Length, unread.Length));
    Equal("a pin now", ClosedFiles.Apply("a needle now", changes.Single(change => change.Path == second).Edits));
    Equal(0, WorkspaceTextSearch.Replace([second], search, "pin", new Dictionary<string, string?> { [second] = null }, new TextSearchLimits(), CancellationToken.None).Changes.Length);
    True(WorkspaceTextSearch.Find([first], search, unsaved, new TextSearchLimits { MaximumMatches = 1 }, CancellationToken.None).IsTruncated);
});

static void IconsAreDrawn()
{
    var data = WorkbenchData.Load();
    using var font = new Fluxion.RendererCore.Fonts.Font(File.ReadAllBytes(data.IconFontFile));
    var icons = data.Icons.Kit.Concat(data.Icons.Own).ToDictionary();
    foreach (var name in icons.Keys)
    {
        var glyph = font.Render(font.GlyphFor(data.LetterOf(name)[0]), font.ScaleFor(data.Layout.Metrics.ToolIcon));
        if (!glyph.Pixels.Any(static pixel => pixel > 128)) throw new InvalidOperationException($"Nothing is to be seen of the icon {name}.");
    }

    True(Icon.Count + data.Icons.Own.Count <= Limits.MaxIcons);
    Equal(string.Empty, string.Join(", ", data.Icons.Drawings.Except(icons.Values)));
    var named = data.Layout.Icons.Values.Concat(data.Layout.TreeIcons.Values).Concat(data.Languages.Select(static language => language.Icon)).Concat(data.Projects.Items.Select(static item => item.Icon));
    Equal(string.Empty, string.Join(", ", named.Distinct().Except(icons.Keys)));
    foreach (var row in new[] { data.Layout.ActivityBar.Top.Concat(data.Layout.ActivityBar.Bottom), data.Layout.WelcomeCards.Concat(data.Layout.Welcome) })
        Equal(string.Empty, string.Join(", ", row.GroupBy(command => icons[data.Layout.Icons[command]]).Where(static same => same.Count() > 1).SelectMany(static same => same)));
}

static void CreditsAreWhole()
{
    var data = WorkbenchData.Load();
    Credit[] all = [data.Credits.Program, .. data.Credits.Parts];
    foreach (var credit in all)
    {
        True(credit.Name.Length > 0 && credit.Author.Length > 0 && credit.License.Length > 0 && Uri.TryCreate(credit.Link, UriKind.Absolute, out var link) && link.Scheme == Uri.UriSchemeHttps);
        if (data.LicenseText(credit).Length < 100) throw new InvalidOperationException($"The license of {credit.Name} is not told.");
    }

    Equal(all.Length, all.Select(static credit => credit.Id).Distinct().Count());
    True(data.Credits.Parts.SkipWhile(static credit => !credit.IsPublicDomain).All(static credit => credit.IsPublicDomain));
    var folder = Path.Combine(AppContext.BaseDirectory, "Data", "Base");
    Equal(string.Empty, string.Join(", ", Directory.EnumerateFiles(Path.Combine(folder, "Credits"), "*.txt").Select(Path.GetFileName).Except(all.Select(static credit => credit.Text))));
    var foreign = Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll").Concat(Directory.EnumerateFiles(folder, "*.ttf", SearchOption.AllDirectories)).Select(static file => Path.GetFileName(file)!);
    Equal(string.Empty, string.Join(", ", data.Credits.Uncredited(foreign)));
    Equal("Other.dll", string.Join(", ", data.Credits.Uncredited(["Other.dll", "NuGet.Protocol.dll", "Fluxion.Core.dll"])));
}

static void VersionIsRead()
{
    Equal(new ProgramVersion("1.2.3", "9bccfc1"), ProgramVersion.Read("1.2.3+9bccfc1e5a0dd1b2"));
    Equal(new ProgramVersion("1.2.3", null), ProgramVersion.Read("1.2.3"));
    Equal(new ProgramVersion("1.2.3-beta", null), ProgramVersion.Read("1.2.3-beta+9b"));
    True(ProgramVersion.Current.Number.Length > 0);
}

static void DataIsWhole()
{
    var data = WorkbenchData.Load();
    var layout = data.Layout;
    var commands = layout.MenuBar.SelectMany(menu => menu.Items).Concat(layout.ContextMenus.Values.SelectMany(items => items)).Concat(layout.WelcomeCards).Concat(layout.Welcome)
        .Concat(layout.ActivityBar.Top).Concat(layout.ActivityBar.Bottom).Where(item => item != WorkbenchLayout.Separator).Distinct().ToArray();
    var words = commands.Concat(layout.MenuBar.Select(menu => $"menu.{menu.Id}")).Concat(layout.Panels.Select(panel => $"view.{panel}")).Concat(layout.OpenFilters.Keys)
        .Concat(data.Settings.SelectMany(setting => (string[])[$"settings.{setting.Id}", $"settings.{setting.Id}.about", $"settings.group.{setting.Group}"]))
        .Concat(data.Credits.Parts.Append(data.Credits.Program).Select(static credit => $"about.{credit.Id}"))
        .Concat(layout.QuickKinds.Select(static kind => $"quick.kind.{kind}")).Concat(layout.WelcomeCards.Select(static command => $"welcome.{command}")).Concat(layout.SolutionFilters.Keys).Concat(layout.ProjectFilters.Keys)
        .Concat(data.Projects.Packages.SelectMany(static field => WordsOf("packages", field))).Concat(data.Projects.NewSolution.SelectMany(static field => WordsOf("newSolution", field))).Concat(data.Projects.NewProject.SelectMany(static field => WordsOf("newProject", field)))
        .Concat(data.Projects.Properties.SelectMany(static field => (string[])[.. WordsOf("property", field), $"property.group.{field.Group}"])).Concat(data.Projects.Items.Select(static item => $"item.{item.Id}")).ToArray();
    foreach (var name in data.Projects.Items.Select(static item => item.Text).Concat(data.Projects.SolutionFiles.Keys.Select(static file => $"{file}.txt")).Append("Solution.sln").Append("Solution.slnx")) True(data.Template(name).Length > 0);
    foreach (var (name, locale) in data.Locales)
        foreach (var word in words)
            if (locale.Find(word) is null) throw new InvalidOperationException($"{name} has no words for {word}.");
    foreach (var (command, icon) in layout.Icons)
        if (!data.Icons.Kit.ContainsKey(icon) && !data.Icons.Own.ContainsKey(icon)) throw new InvalidOperationException($"{command} has the unknown icon {icon}.");
    foreach (var theme in data.Themes.Values)
        foreach (var color in data.Syntax.Values.Concat(data.Languages.Select(language => language.IconColor).OfType<string>()))
            if (!theme.CodeColors.ContainsKey(color)) throw new InvalidOperationException($"{theme.Id} has no colour {color}.");
    foreach (var file in layout.FileIcons)
        if (!data.Icons.Own.ContainsKey(file.Icon) || file.Color is { } own && !data.Themes.Values.All(theme => theme.CodeColors.ContainsKey(own))) throw new InvalidOperationException($"The files {file.Extensions[0]} have an unknown icon or color.");
    foreach (var command in layout.Tints.Keys)
        if (!layout.Icons.ContainsKey(command)) throw new InvalidOperationException($"The tint of {command} is on nothing.");
    Equal(0, new Keymap(data).Unknown.Count);
    // Together these write what is third on a key, as braces are on many keyboards.
    foreach (var written in data.Keys.Values.SelectMany(static context => context.Keys))
        foreach (var stroke in written.Split(' '))
            if (Chord.TryParse(stroke, out var chord) && chord.Mods.HasFlag(Mods.Control | Mods.Alt) && chord.Key < Key.Escape) throw new InvalidOperationException($"{written} keeps a letter from being written.");
    True(data.Themes.Count >= 3 && data.Locales.Count >= 2);

    var root = Path.Combine(AppContext.BaseDirectory, "Data", "Base", "Locales");
    var keys = Directory.EnumerateFiles(root).Select(file => (Path.GetFileName(file), Keys: ReadKeys(file))).ToArray();
    foreach (var (file, own) in keys)
        foreach (var missing in keys[0].Keys.Except(own).Concat(own.Except(keys[0].Keys)))
            throw new InvalidOperationException($"{file} and {keys[0].Item1} differ in {missing}.");

    static string[] WordsOf(string page, SettingDefinition field) => [$"{page}.{field.Id}", $"{page}.{field.Id}.about"];

    static HashSet<string> ReadKeys(string file)
    {
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file), new() { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true });
        return [.. json.RootElement.EnumerateObject().Select(word => word.Name)];
    }
}

static void OwnSettings() => WithWorkspace(root =>
{
    var data = WorkbenchData.Load(userDirectory: root);
    var path = data.UserFile("settings.json")!;
    var settings = new Settings(data.Settings, path);
    var given = settings.Number("editor.tabSize");
    var heard = 0;
    settings.Changed += () => heard++;
    settings.Set("editor.tabSize", 2);
    settings.Set("editor.tabSize", 1000);
    Equal(2, heard);
    var most = (int)data.Settings.First(setting => setting.Id == "editor.tabSize").Maximum;
    var again = new Settings(data.Settings, path);
    Equal(most, again.Number("editor.tabSize"));
    True(!File.ReadAllText(path).Contains("appearance.theme"));
    again.Reset("editor.tabSize");
    Equal(given, again.Number("editor.tabSize"));
    // What a setting cannot be is passed over.
    File.WriteAllText(path, """{ "editor.wordWrap": "sometimes", "editor.whitespace": "always", "editor.tabSize": "wide" }""");
    var read = 0;
    again.Changed += () => read++;
    again.Reload();
    Equal(1, read);
    Equal(("never", "always", given), (again.Text("editor.wordWrap"), again.Text("editor.whitespace"), again.Number("editor.tabSize")));
    // They are asked for in every frame, which must not make another text each time.
    True(ReferenceEquals(again.Text("editor.wordWrap"), again.Text("editor.wordWrap")));
    True(ReferenceEquals(again.Text("editor.whitespace"), again.Text("editor.whitespace")));
    again.Set("editor.whitespace", "never");
    Equal("never", again.Text("editor.whitespace"));
    again.Reset("editor.whitespace");
    Equal(data.Settings.First(setting => setting.Id == "editor.whitespace").Default.GetString(), again.Text("editor.whitespace"));
    File.WriteAllText(path, "{ broken");
    again.Reload();
    True(again.Problem is not null);
    Equal(given, again.Number("editor.tabSize"));
});

static void OwnKeys() => WithWorkspace(root =>
{
    var data = WorkbenchData.Load(userDirectory: root);
    True(Chord.TryParse("Ctrl+Shift+P", out var palette));
    Equal("view.palette", new Keymap(data).CommandFor("global", palette));
    File.WriteAllText(data.UserFile(Keymap.FileName)!, """{ "global": { "Ctrl+Shift+P": "go.file", "Nonsense+Q": "go.line" } }""");
    var keymap = new Keymap(data);
    Equal("go.file", keymap.CommandFor("global", palette));
    Equal(1, keymap.Unknown.Count);
    Equal("Ctrl+Shift+P", palette.Describe(data.Locales["en"]));
});

static void ShortcutsOfTwo() => WithWorkspace(root =>
{
    var data = WorkbenchData.Load(userDirectory: root);
    True(Shortcut.TryParse("Ctrl+K Ctrl+W", out var both) && both.Second is not null);
    True(!Shortcut.TryParse("Ctrl+K Ctrl+W Ctrl+Q", out _) && !Shortcut.TryParse("Ctrl+K Nonsense", out _) && !Shortcut.TryParse(string.Empty, out _));
    True(Shortcut.TryParse("Ctrl + P", out var spaced) && spaced.Second is null);
    Equal("Ctrl+K Ctrl+W", both.Describe(data.Locales["en"]));

    var keymap = With("""{ "text": { "Ctrl+D Ctrl+W": "go.file", "Ctrl+D X": "go.line" } }""");
    Equal(null, keymap.CommandFor("text", Keys("Ctrl+D")));
    True(keymap.Begins("text", Keys("Ctrl+D").First) && !keymap.Begins("global", Keys("Ctrl+D").First));
    Equal("go.file", keymap.CommandFor("text", Keys("Ctrl+D Ctrl+W")));
    Equal("go.line", keymap.CommandFor("text", Keys("Ctrl+D X")));
    Equal(null, keymap.ShortcutOf("text.duplicateLines"));

    keymap = With("""{ "text": { "Ctrl+K": "go.file" } }""");
    Equal("go.file", keymap.CommandFor("text", Keys("Ctrl+K")));
    True(!keymap.Begins("text", Keys("Ctrl+K").First));
    keymap = With("""{ "text": { "Ctrl+K": "" } }""");
    True(!keymap.Begins("text", Keys("Ctrl+K").First) && keymap.CommandFor("text", Keys("Ctrl+K")) is null);

    Keymap With(string own)
    {
        File.WriteAllText(data.UserFile(Keymap.FileName)!, own);
        return new Keymap(data);
    }

    static Shortcut Keys(string text) => Shortcut.TryParse(text, out var keys) ? keys : throw new InvalidOperationException(text);
});

static void RememberedAtOnce() => WithWorkspace(root =>
{
    const string Target = "Shop.slnx", What = "Debug";
    var (memory, kept, said, errors) = (new ToolingMemory(root), new LanguageReply(ToolingProtocol.Version, 0) { Detail = "Debug" }, new StringWriter(), Console.Error);
    Console.SetError(said);
    try
    {
        Thread[] readers = [.. Enumerable.Range(0, 4).Select(_ => new Thread(() =>
        {
            for (var count = 0; count < 50; count++) memory.Keep(Target, What, kept, ToolingJson.Default.LanguageReply);
        }))];
        foreach (var reader in readers) reader.Start();
        foreach (var reader in readers) reader.Join();
    }
    finally { Console.SetError(errors); }

    Equal(string.Empty, said.ToString());
    Equal("Debug", memory.Recall(Target, What, ToolingJson.Default.LanguageReply)!.Detail);
});

static void SavedSession() => WithWorkspace(root =>
{
    var data = WorkbenchData.Load(userDirectory: root);
    var empty = Session.Load(data);
    True(empty.SideBarShown && empty.PanelShown && empty.Windows.Length == 0);
    var file = new OpenFile("a.cs", 3, 7) { IsPinned = true };
    var bounds = new SavedBounds(-1200, 40, 800, 600, true);
    var grid = new SavedSplit { IsColumn = true, Parts = [new SavedSplit { Share = 0.25f, Side = new SavedSide { Files = [file], Active = "a.cs" } }, new SavedSplit { Share = 0.75f, Side = new SavedSide() }] };
    (empty with { Workspace = root, Windows = [new SavedWindow(), new SavedWindow { Bounds = bounds, Grid = grid, ActiveSide = 1 }], ActiveWindow = 1 }).WithRecent("x").WithRecent("y").WithRecent("X").Save(data);
    var session = Session.Load(data);
    True(session is { ActiveWindow: 1, Windows: [{ Bounds: null }, { ActiveSide: 1, Grid: { IsColumn: true, Parts: [{ Share: 0.25f, Side: { Active: "a.cs" } side }, _] } }] } && side.Files.Single() == file && session.Windows[1].Bounds == bounds);
    Equal("X|y", string.Join("|", session.RecentWorkspaces));
    File.WriteAllText(data.UserFile("session.json")!, "{}");
    True(Session.Load(data) is { SideBarShown: true, Windows.Length: 0 });
    // One from before there were several windows.
    File.WriteAllText(data.UserFile("session.json")!, """{ "files": [{ "path": "a.cs", "line": 3, "column": 7 }, { "path": "b.cs", "line": 1, "column": 1 }], "activeFile": "b.cs" }""");
    True(Session.Load(data) is { Files: null, Windows: [{ Grid.Side: { Active: "b.cs", Files: [{ Line: 3, Column: 7 }, _] } }] });
});

static void Branch() => WithWorkspace(root =>
{
    Directory.CreateDirectory(Path.Combine(root, ".git"));
    var folder = Directory.CreateDirectory(Path.Combine(root, "a", "b")).FullName;
    File.WriteAllText(Path.Combine(root, ".git", "HEAD"), "ref: refs/heads/feature/tabs\n");
    Equal("feature/tabs", GitRepository.Find(folder)?.ReadBranch());
    File.WriteAllText(Path.Combine(root, ".git", "HEAD"), "0123456789abcdef0123456789abcdef01234567\n");
    True(GitRepository.Find(folder)?.ReadBranch() is { Length: < 40 } name && "0123456789abcdef".StartsWith(name));
});

static void Git() => WithWorkspace(root =>
{
    Tell("init", "--quiet", "--initial-branch=main");
    foreach (var (name, value) in (ReadOnlySpan<(string, string)>)[("user.name", "Test"), ("user.email", "test@example.invalid"), ("commit.gpgsign", "false"), ("core.autocrlf", "false")])
        Tell("config", name, value);
    var repository = GitRepository.Find(root)!;
    var (first, second) = (Path.Combine(root, "árvíz a [1].txt"), Path.Combine(root, "b.txt"));
    File.WriteAllText(first, "one\n");
    File.WriteAllText(second, "two\n");
    Equal("main  a U, b U", Status());
    // One of them is gone again by the time it is staged, as what programs write for a moment is.
    var third = Path.Combine(root, "c.txt");
    File.WriteAllText(third, "three\n");
    var listed = repository.ReadStatus(default).Files;
    File.Delete(third);
    repository.Stage(listed, default);
    Equal("main  a A, b A", Status());
    repository.Unstage([second], hasCommit: false, default);
    Equal("main  a A, b U", Status());
    repository.Stage(FilesOf(second), default);
    repository.Commit("Első\n\n# kept", default);
    Equal("main + ", Status());
    Equal("one\n", System.Text.Encoding.UTF8.GetString(repository.ReadCommitted(first, default)!));
    True(repository.ReadCommitted(Path.Combine(root, "none"), default) is null);
    File.WriteAllText(first, "changed\n");
    repository.Stage(FilesOf(first), default);
    File.WriteAllText(first, "again\n");
    File.Delete(second);
    Equal("main + a C, a C, b D", Status());
    repository.Discard([first, second], default);
    Equal("changed\n", File.ReadAllText(first));
    True(File.Exists(second));
    repository.Unstage([first], hasCommit: true, default);
    Equal("main + a C", Status());
    var failure = string.Empty;
    try { repository.Commit("nothing", default); }
    catch (GitException error) { failure = error.Message; }
    True(failure.Length > 0);
    Equal("topic 3 -4 R old -> new.txt", GitRepository.ParseStatus(
        "# branch.oid 0123\0# branch.head topic\0# branch.ab +3 -4\0" + "2 R. N... 100644 100644 100644 1 2 R100 new.txt\0old.txt\0", root) is var parsed
        ? $"{parsed.Branch} {parsed.Ahead} -{parsed.Behind} {parsed.Files[0].Staged.ToString()[0]} {Path.GetFileNameWithoutExtension(parsed.Files[0].OldPath)} -> {Path.GetFileName(parsed.Files[0].Path)}" : null);
    // Git's own files are read-only, and would stay.
    foreach (var file in Directory.EnumerateFiles(Path.Combine(root, ".git"), "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);

    GitFile[] FilesOf(string path) => [.. repository.ReadStatus(default).Files.Where(file => file.Path == path)];

    string Status()
    {
        var status = repository.ReadStatus(default);
        var files = status.Files.OrderBy(static file => file.Path, StringComparer.Ordinal).SelectMany(static file => new[] { file.Staged, file.OnDisk }
            .Where(static state => state != FileState.Same).Select(state => $"{(Path.GetFileName(file.Path)[0] == 'b' ? 'b' : 'a')} {state.ToString()[0]}"));
        return $"{status.Branch} {(status.Commit is null ? "" : "+")} {string.Join(", ", files.OrderBy(static file => file[0]))}";
    }

    void Tell(params string[] arguments)
    {
        using var git = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("git", arguments) { WorkingDirectory = root })!;
        git.WaitForExit();
        Equal(0, git.ExitCode);
    }
});

static void TerminalKeys()
{
    Equal("\x3", Of("Ctrl+C"));
    Equal("\e[A", Of("Up"));
    Equal("\eOA", TerminalKeyText.Of(new Chord(Fluxion.Platform.Key.Up, default), applicationKeys: true));
    Equal("\e[1;5D", Of("Ctrl+Left"));
    Equal("\e[3~", Of("Delete"));
    Equal("\e[15;2~", Of("Shift+F5"));
    Equal("\eOP", Of("F1"));
    Equal("\e[Z", Of("Shift+Tab"));
    Equal("\ef", Of("Alt+F"));
    // A letter comes as text, by the keyboard's layout.
    Equal(null, Of("C"));

    static string? Of(string keys) => Chord.TryParse(keys, out var chord) ? TerminalKeyText.Of(chord, applicationKeys: false) : throw new ArgumentException(keys);
}

static void WithWorkspace(Action<string> run)
{
    var root = Path.Combine(Path.GetTempPath(), $"fluxion-code-workbench-{Guid.NewGuid():N}");
    Directory.CreateDirectory(root);
    try { run(root); }
    finally
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }
}

static void True(bool value)
{
    if (!value) throw new InvalidOperationException("Expected condition to be true.");
}

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new InvalidOperationException($"Expected <{expected}> but received <{actual}>.");
}
