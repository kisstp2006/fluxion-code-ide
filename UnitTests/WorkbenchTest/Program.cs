// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using Fluxion.Code.Workbench.Output;
using Fluxion.Code.Workbench.ProjectExplorer;

var checks = new List<(string Name, Action Run)>
{
    ("output retention is bounded by lines and characters", OutputRetention),
    ("workspace tree filters generated folders and expands lazily", WorkspaceTreeExpansion),
    ("file search is bounded and skips generated folders", WorkspaceSearchBounds),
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
        var rootChildren = WorkspaceTree.ReadChildren(tree.Root, CancellationToken.None);
        tree.SetChildren(tree.Root, rootChildren);
        Equal(3, tree.VisibleNodes.Count);
        Equal("alpha", tree.VisibleNodes[0].Node.Name);
        Equal("Beta", tree.VisibleNodes[1].Node.Name);
        Equal("Main.cs", tree.VisibleNodes[2].Node.Name);

        var beta = tree.VisibleNodes[1].Node;
        beta.IsExpanded = true;
        tree.SetChildren(beta, WorkspaceTree.ReadChildren(beta, CancellationToken.None));
        Equal(4, tree.VisibleNodes.Count);
        Equal("Nested.cs", tree.VisibleNodes[2].Node.Name);
        Equal((uint)1, tree.VisibleNodes[2].Depth);
    });
}

static void WorkspaceSearchBounds()
{
    WithWorkspace(root =>
    {
        Directory.CreateDirectory(Path.Combine(root, ".git"));
        Directory.CreateDirectory(Path.Combine(root, "obj"));
        Directory.CreateDirectory(Path.Combine(root, "src"));
        Directory.CreateDirectory(Path.Combine(root, "src", "bin"));
        File.WriteAllText(Path.Combine(root, "Main.cs"), string.Empty);
        File.WriteAllText(Path.Combine(root, ".git", "Hidden.cs"), string.Empty);
        File.WriteAllText(Path.Combine(root, "obj", "Generated.cs"), string.Empty);
        File.WriteAllText(Path.Combine(root, "src", "Worker.cs"), string.Empty);
        File.WriteAllText(Path.Combine(root, "src", "bin", "Output.cs"), string.Empty);

        var results = WorkspaceSearch.FindFiles(root, ".cs", new WorkspaceSearchOptions { MaximumResults = 10 }, CancellationToken.None);
        Equal(2, results.Results.Count);
        True(results.Results.All(result => !result.Path.Contains(".git", StringComparison.OrdinalIgnoreCase)));
        Equal(results.Results[0].Path, Encoding.UTF8.GetString(results.Results[0].PathBytes));

        var limited = WorkspaceSearch.FindFiles(root, ".cs", new WorkspaceSearchOptions { MaximumResults = 1 }, CancellationToken.None);
        Equal(1, limited.Results.Count);
        True(limited.IsTruncated);

        var bounded = WorkspaceSearch.FindFiles(root, ".cs", new WorkspaceSearchOptions { MaximumEntries = 1 }, CancellationToken.None);
        True(bounded.IsTruncated);
    });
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
