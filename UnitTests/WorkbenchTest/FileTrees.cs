// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Workbench.Workspace;

/// <summary>Files under files, and a tree with only what was looked for.</summary>
internal static class FileTrees
{
    private static readonly FileNesting Nesting = FileNesting.Parse(".xaml.cs = .xaml, .*.cs = .cs, , nonsense, .Designer.cs=.cs");

    public static void Nested()
    {
        Check("Shell.cs", "Shell.Tabs.cs", "Shell.cs", "Other.cs");
        // The nearest one there is, and never itself.
        Check("Shell.Tabs.cs", "Shell.Tabs.Drawing.cs", "Shell.cs", "Shell.Tabs.cs");
        Check("Shell.cs", "Shell.Tabs.Drawing.cs", "Shell.cs");
        Check("View.xaml", "View.xaml.cs", "View.xaml", "View.cs");
        Check(null, "Shell.cs", "Shell.cs");
        Check(null, "Shell.Tabs.cs", "Tabs.cs");
        Check(null, ".editorconfig", "Shell.cs");
        Require(FileNesting.Parse(string.Empty).OwnerOf("Shell.Tabs.cs", static _ => true) is null, "Without rules something is nested.");

        // A star stands for any file: what has the whole name of another one and then the ending goes with it.
        var companions = FileNesting.Parse(".uid = *, .import = *, .*.json = .json");
        string[] art = ["hero.png", "hero.png.uid", "hero.png.import", "hero.json", "lost.png.uid"];
        Require(companions.OwnerOf("hero.png.uid", art.Contains) == "hero.png" && companions.OwnerOf("lost.png.uid", art.Contains) is null && companions.OwnerOf(".uid", static _ => true) is null, "A companion is not under its file.");
        Require(string.Join('|', companions.CompanionsOf("hero.png", art.Contains)) == ".uid|.import" && !companions.CompanionsOf("hero.json", art.Contains).Any(), "The companions of a file are not found.");
        Require(companions.IsCompanion("hero.png.uid") && !companions.IsCompanion("hero.png") && !companions.IsCompanion("hero.a.json"), "It is not known what goes with another file.");

        static void Check(string? expected, string name, params string[] files) =>
            Require(Nesting.OwnerOf(name, file => files.Contains(file)) == expected, $"{name} is not under {expected ?? "nothing"}.");
    }

    public static void InAFolder(string root)
    {
        foreach (var name in (string[])["Shell.cs", "Shell.Tabs.cs", "Shell.Tabs.Drawing.cs", "Other.cs"]) File.WriteAllText(Path.Combine(root, name), string.Empty);
        Directory.CreateDirectory(Path.Combine(root, "Shell.Data.cs"));
        var tree = new WorkspaceTree(root);
        Read();
        Require(Text(tree) == "Shell.Data.cs|Other.cs|Shell.cs", $"The folder shows {Text(tree)}.");
        var shell = tree.Find(Path.Combine(root, "Shell.cs"))!;
        Require(shell is { HasChildren: true, IsDirectory: false } && !tree.Find(Path.Combine(root, "Other.cs"))!.HasChildren, "Only the file that others belong to is to have an arrow.");
        shell.IsExpanded = true;
        tree.Find(Path.Combine(root, "Shell.Tabs.cs"))!.IsExpanded = true;
        // What is open stays so when the folder is read again, with a file more and one less.
        File.WriteAllText(Path.Combine(root, "Shell.Input.cs"), string.Empty);
        File.Delete(Path.Combine(root, "Other.cs"));
        Read();
        Require(Text(tree) == "Shell.Data.cs|Shell.cs|-Shell.Input.cs|-Shell.Tabs.cs|--Shell.Tabs.Drawing.cs", $"The folder shows {Text(tree)} after a change.");

        void Read() => tree.SetChildren(tree.Root, WorkspaceTree.ReadChildren(tree.Root, new ExcludedFolders([]), Nesting, CancellationToken.None));
    }

    public static void Filtered()
    {
        const string Root = @"C:\Shop";
        string[] files = [@"C:\Shop\App\Program.cs", @"C:\Shop\App\Pages\Home.cs", @"C:\Shop\App\Pages\Homely.Parts.cs", @"C:\Shop\Home\Notes.md", @"C:\Shop\readme.md", @"D:\Elsewhere\Home.cs"];
        var found = WorkspaceTree.Filter(Root, files, "home", most: 10, CancellationToken.None);
        Require(Text(found.Tree) == "App|-Pages|--Home.cs|--Homely.Parts.cs", $"The filter leaves {Text(found.Tree)}.");
        Require(found is { Count: 2, IsCut: false } && found.First == files[1], "The filter counts wrong.");
        // Words may stand anywhere in the name, in any order.
        Require(Text(WorkspaceTree.Filter(Root, files, "cs  part", 10, CancellationToken.None).Tree) == "App|-Pages|--Homely.Parts.cs", "Two words do not both count.");
        Require(WorkspaceTree.Filter(Root, files, ".", 2, CancellationToken.None) is { Count: 2, IsCut: true }, "A long list is not cut.");
        Require(WorkspaceTree.Filter(Root, files, "zzz", 2, CancellationToken.None) is { Count: 0, First: null, Tree.VisibleNodes.Count: 0 }, "Something is found that is not there.");
    }

    private static string Text(WorkspaceTree tree) => string.Join('|', tree.VisibleNodes.Select(item => new string('-', (int)item.Depth) + item.Node.Name));

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
