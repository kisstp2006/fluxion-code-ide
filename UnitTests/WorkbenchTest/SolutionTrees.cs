// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Workbench.Workspace;

/// <summary>What the tree of a solution shows, and what stays open in it.</summary>
internal static class SolutionTrees
{
    private const string Root = @"C:\Shop";
    private static readonly SolutionTreeRules Rules = new(ExcludedFolders.Parse("bin, obj"),
        FileNesting.Parse(".xaml.cs = .xaml, .*.json = .json"),
        new SolutionWords("{0} ({1} projects)", "Dependencies", "Packages", "Projects", "Frameworks", "{0} (not loaded)", "{0} (not C#)"), []);

    private static readonly string[] Said = [$@"{Root}\Shop.slnx : warning of everything", $@"{Root}\Library\Library.csproj : error : It has no framework."];

    private static readonly SolutionInfo Shop = new($@"{Root}\Shop.slnx", [new SolutionFolder("Notes", [$@"{Root}\Read me.md"]), new SolutionFolder("Code/Inner", []), new SolutionFolder("Code", [])],
        [new SolutionProject("Library", $@"{Root}\Library\Library.csproj", "Code/Inner"), new SolutionProject("App", $@"{Root}\App\App.csproj", ""), new SolutionProject("Native", $@"{Root}\Native\Native.vcxproj", "")], [], []);

    private static ProjectInfo App(string framework, params string[] documents) => new("App", $@"{Root}\App\App.csproj", framework, true,
        [.. documents.Select(name => $@"{Root}\App\{name}"), $@"{Root}\App\obj\Made.cs", $@"{Root}\Shared\Common.cs"], [$@"{Root}\Library\Library.csproj"])
    {
        Packages = [new PackageInfo("Some.Package", "1.2.3")], Frameworks = ["Microsoft.NETCore.App"],
        Files = [new ProjectFile($@"{Root}\Shared\Common.cs", @"Linked\Common.cs", null), new ProjectFile("View.xaml", null, null), new ProjectFile("settings.json", null, null),
            new ProjectFile("settings.Development.json", null, null), new ProjectFile("Model.Parts.cs", null, "Model.cs")],
    };

    public static void Shown()
    {
        var tree = SolutionTree.Build(Shop, [App("net10.0", "Program.cs", @"Pages\Home.cs", "View.xaml.cs", "Model.cs", "Model.Parts.cs"), App("net11.0", "Program.cs", "Later.cs")], Said, Rules);
        Equal("Shop (3 projects)|-Code|-Notes|-App|-Native (not C#)", Text(tree));

        Open(tree, "Code", "Inner", "Library (not loaded)", "Notes", "App", "Dependencies", "Packages", "Projects", "Frameworks", "Linked", "Pages", "View.xaml", "settings.json", "Model.cs");
        Equal("""
            Shop (3 projects)
            -Code
            --Inner
            ---Library (not loaded)
            ----C:\Shop\Library\Library.csproj : error : It has no framework.
            -Notes
            --Read me.md
            -App
            --Dependencies
            ---Frameworks
            ----Microsoft.NETCore.App
            ---Packages
            ----Some.Package (1.2.3)
            ---Projects
            ----Library
            --Linked
            ---Common.cs
            --Pages
            ---Home.cs
            --Later.cs
            --Model.cs
            ---Model.Parts.cs
            --Program.cs
            --settings.json
            ---settings.Development.json
            --View.xaml
            ---View.xaml.cs
            -Native (not C#)
            """.ReplaceLineEndings("|"), Text(tree));
        var linked = tree.VisibleNodes.Single(item => item.Node.Name == "Common.cs").Node;
        Equal($@"{Root}\Shared\Common.cs", linked.Path!);
        Equal(true, linked.IsLinked && !tree.VisibleNodes.Any(item => item.Node.IsLinked && item.Node != linked));
        Equal($@"{Root}\App\App.csproj", linked.Project!);
        Equal($@"{Root}\App\Pages", tree.VisibleNodes.Single(item => item.Node.Name == "Pages").Node.Path!);
        Equal(tree.VisibleNodes.Count, tree.VisibleNodes.Select(item => item.Node.Id).Distinct().Count());
    }

    public static void KeptOpen()
    {
        var before = SolutionTree.Build(Shop, [App("net10.0", @"Pages\Home.cs")], Said, Rules);
        Open(before, "App", "Pages");
        var after = SolutionTree.Build(Shop, [App("net10.0", @"Pages\Home.cs", @"Pages\New.cs")], Said, Rules);
        after.OpenLike(before);
        Equal(true, Text(after).Contains("--Pages|---Home.cs|---New.cs", StringComparison.Ordinal));
        after.CollapseAll();
        Equal("Shop (3 projects)|-Code|-Notes|-App|-Native (not C#)", Text(after));

        // One opened before anything is known of it opens as soon as something is.
        before = SolutionTree.Build(Shop, [], null, Rules);
        Open(before, "App");
        after = SolutionTree.Build(Shop, [App("net10.0", "Program.cs")], Said, Rules);
        after.OpenLike(before);
        Equal(true, Text(after).Contains("-App|--Dependencies|", StringComparison.Ordinal));

        // While nothing is evaluated nothing is missing either, and a project by itself is open from the start.
        var alone = SolutionTree.Build(new SolutionInfo($@"{Root}\App\App.csproj", [], [new SolutionProject("App", $@"{Root}\App\App.csproj", "")], [], []), [], null, Rules);
        Equal("App (1 projects)|-App", Text(alone));
        alone = SolutionTree.Build(new SolutionInfo($@"{Root}\App\App.csproj", [], [new SolutionProject("App", $@"{Root}\App\App.csproj", "")], [], []), [App("net10.0", "Program.cs")], Said, Rules);
        Equal(true, Text(alone).Contains("--Program.cs", StringComparison.Ordinal));
    }

    public static void Filtered()
    {
        var tree = SolutionTree.Build(Shop, [App("net10.0", "Program.cs", @"Pages\Home.cs", "Model.cs", "Model.Parts.cs")], Said, Rules);
        var found = tree.Filter("home", CancellationToken.None);
        Equal("Shop (3 projects)|-App|--Pages|---Home.cs", Text(found.Tree));
        Equal((1, $@"{Root}\App\Pages\Home.cs"), (found.Count, found.First));
        // A file under another one comes with it, and a folder that fits with all it holds.
        Equal("Shop (3 projects)|-App|--Model.cs|---Model.Parts.cs", Text(tree.Filter("parts", CancellationToken.None).Tree));
        var pages = tree.Filter("pages", CancellationToken.None).Tree;
        Equal("Shop (3 projects)|-App|--Pages", Text(pages));
        pages.Toggle(pages.VisibleNodes[^1].Node);
        Equal("Shop (3 projects)|-App|--Pages|---Home.cs", Text(pages));
        Equal("Shop (3 projects)", Text(tree.Filter("zzz", CancellationToken.None).Tree));
    }

    private static void Open(SolutionTree tree, params string[] names)
    {
        foreach (var name in names) tree.Toggle(tree.VisibleNodes.Single(item => item.Node.Name == name).Node);
    }

    private static string Text(SolutionTree tree) => string.Join('|', tree.VisibleNodes.Select(item => new string('-', (int)item.Depth) + item.Node.Name));

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new InvalidOperationException($"Expected {expected}, but got {actual}.");
    }
}
