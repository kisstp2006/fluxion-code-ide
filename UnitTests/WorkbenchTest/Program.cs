// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using Fluxion.Code.Workbench.Output;
using Fluxion.Code.Workbench.Workspace;
using Fluxion.Code.EditorCore.Search;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Platform;

var checks = new List<(string Name, Action Run)>
{
    ("output retention is bounded by lines and characters", OutputRetention),
    ("workspace tree filters generated folders and expands lazily", WorkspaceTreeExpansion),
    ("file search is bounded and skips generated folders", FileList),
    ("files are ranked by name before path", FileRanking),
    ("text search reads files, unsaved text and leaves binaries out", TextInFiles),
    ("every layout, keymap and setting has its words in each language", DataIsWhole),
    ("settings keep only what was changed and survive a broken file", OwnSettings),
    ("a person's keys go over the given ones", OwnKeys),
    ("a session comes back as it was saved", SavedSession),
    ("the branch is read from a repository above the folder", Branch),
};

foreach (var (name, run) in checks)
{
    run();
    Console.WriteLine($"PASS {name}");
}

Console.WriteLine($"{checks.Count} workbench checks passed.");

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
        var rootChildren = WorkspaceTree.ReadChildren(tree.Root, new ExcludedFolders(["bin"]), CancellationToken.None);
        tree.SetChildren(tree.Root, rootChildren);
        Equal(3, tree.VisibleNodes.Count);
        Equal("alpha", tree.VisibleNodes[0].Node.Name);
        Equal("Beta", tree.VisibleNodes[1].Node.Name);
        Equal("Main.cs", tree.VisibleNodes[2].Node.Name);

        var beta = tree.VisibleNodes[1].Node;
        beta.IsExpanded = true;
        tree.SetChildren(beta, WorkspaceTree.ReadChildren(beta, new ExcludedFolders(["bin"]), CancellationToken.None));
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
    True(WorkspaceTextSearch.Find([first], search, unsaved, new TextSearchLimits { MaximumMatches = 1 }, CancellationToken.None).IsTruncated);
});

static void DataIsWhole()
{
    var data = WorkbenchData.Load();
    var layout = data.Layout;
    var commands = layout.MenuBar.SelectMany(menu => menu.Items).Concat(layout.ContextMenus.Values.SelectMany(items => items)).Concat(layout.Welcome)
        .Concat(layout.ActivityBar.Top).Concat(layout.ActivityBar.Bottom).Where(item => item != WorkbenchLayout.Separator).Distinct().ToArray();
    var words = commands.Concat(layout.MenuBar.Select(menu => $"menu.{menu.Id}")).Concat(layout.Panels.Select(panel => $"view.{panel}")).Concat(layout.OpenFilters.Keys)
        .Concat(data.Settings.SelectMany(setting => (string[])[$"settings.{setting.Id}", $"settings.{setting.Id}.about", $"settings.group.{setting.Group}"])).ToArray();
    foreach (var (name, locale) in data.Locales)
        foreach (var word in words)
            if (locale.Find(word) is null) throw new InvalidOperationException($"{name} has no words for {word}.");
    foreach (var (command, icon) in layout.Icons)
        if (!data.Icons.Kit.ContainsKey(icon) && !data.Icons.Own.ContainsKey(icon)) throw new InvalidOperationException($"{command} has the unknown icon {icon}.");
    foreach (var theme in data.Themes.Values)
        foreach (var color in data.Syntax.Values.Concat(data.Languages.Select(language => language.IconColor).OfType<string>()))
            if (!theme.CodeColors.ContainsKey(color)) throw new InvalidOperationException($"{theme.Id} has no colour {color}.");
    foreach (var command in layout.Tints.Keys)
        if (!layout.Icons.ContainsKey(command)) throw new InvalidOperationException($"The tint of {command} is on nothing.");
    Equal(0, new Keymap(data).Unknown.Count);
    True(data.Themes.Count >= 3 && data.Locales.Count >= 2);

    var root = Path.Combine(AppContext.BaseDirectory, "Data", "Base", "Locales");
    var keys = Directory.EnumerateFiles(root).Select(file => (Path.GetFileName(file), Keys: ReadKeys(file))).ToArray();
    foreach (var (file, own) in keys)
        foreach (var missing in keys[0].Keys.Except(own).Concat(own.Except(keys[0].Keys)))
            throw new InvalidOperationException($"{file} and {keys[0].Item1} differ in {missing}.");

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
    settings.Changed += _ => heard++;
    settings.Set("editor.tabSize", 2);
    settings.Set("editor.tabSize", 1000);
    Equal(2, heard);
    var most = (int)data.Settings.First(setting => setting.Id == "editor.tabSize").Maximum;
    var again = new Settings(data.Settings, path);
    Equal(most, again.Number("editor.tabSize"));
    True(!File.ReadAllText(path).Contains("appearance.theme"));
    again.Reset("editor.tabSize");
    Equal(given, again.Number("editor.tabSize"));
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

static void SavedSession() => WithWorkspace(root =>
{
    var data = WorkbenchData.Load(userDirectory: root);
    var empty = Session.Load(data);
    True(empty.SideBarShown && empty.PanelShown && empty.Files.Length == 0);
    (empty with { Workspace = root, Files = [new OpenFile("a.cs", 3, 7)] }).WithRecent("x").WithRecent("y").WithRecent("X").Save(data);
    var session = Session.Load(data);
    Equal(new OpenFile("a.cs", 3, 7), session.Files.Single());
    Equal("X|y", string.Join("|", session.RecentWorkspaces));
    File.WriteAllText(data.UserFile("session.json")!, "{}");
    True(Session.Load(data) is { SideBarShown: true, Files.Length: 0 });
});

static void Branch() => WithWorkspace(root =>
{
    Directory.CreateDirectory(Path.Combine(root, ".git"));
    var folder = Directory.CreateDirectory(Path.Combine(root, "a", "b")).FullName;
    File.WriteAllText(Path.Combine(root, ".git", "HEAD"), "ref: refs/heads/feature/tabs\n");
    Equal("feature/tabs", GitHead.Read(folder));
    File.WriteAllText(Path.Combine(root, ".git", "HEAD"), "0123456789abcdef0123456789abcdef01234567\n");
    True(GitHead.Read(folder) is { Length: < 40 } name && "0123456789abcdef".StartsWith(name));
});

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
