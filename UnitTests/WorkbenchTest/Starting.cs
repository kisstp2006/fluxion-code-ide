// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Workbench.Startup;

/// <summary>What the program is asked to open, and which of its windows opens it.</summary>
internal static class Starting
{
    public static void KnowWhatToOpen(string root)
    {
        var (solution, file) = MakeSolution(root, "Shop");
        var folder = Path.GetDirectoryName(solution)!;

        Equal(null, StartTarget.Of(null, null));
        Equal(new StartTarget(folder, null, null), StartTarget.Of(folder, null));
        Equal(new StartTarget(folder, solution, null), StartTarget.Of(solution, null));
        Equal(new StartTarget(folder, solution, new SourceLocation(file, 12, 5)), StartTarget.Of(solution, $"{file}:12:5"));
        Equal(new StartTarget(folder, solution, new SourceLocation(file, 12, 1)), StartTarget.Of(solution, $"{file}:12"));
        // A file without a line is opened where it was.
        Equal(new StartTarget(folder, solution, new SourceLocation(file, 0, 0)), StartTarget.Of(solution, file));
        Equal(new StartTarget(folder, solution, new SourceLocation(file, 0, 0)), StartTarget.Of(solution, $"{file}:0:0"));

        // A file by itself is opened with the solution above it.
        Equal(new StartTarget(folder, solution, new SourceLocation(file, 0, 0)), StartTarget.Of(file, null));
        Equal(new StartTarget(folder, solution, new SourceLocation(file, 7, 2)), StartTarget.Of(null, $"{file}:7:2"));
        // Of several solutions none is taken for the person.
        var second = Path.Combine(folder, "Other.sln");
        File.WriteAllText(second, string.Empty);
        Equal(new StartTarget(folder, null, new SourceLocation(file, 0, 0)), StartTarget.Of(file, null));
        File.Delete(second);

        // For a file that is not there no folder is opened.
        Equal(new StartTarget(null, null, new SourceLocation(Path.Combine(root, "none.cs"), 0, 0)), StartTarget.Of(Path.Combine(root, "none.cs"), null));

        // A repository without a solution ends the search, and the file's own folder is opened.
        var repository = Directory.CreateDirectory(Path.Combine(folder, "tools", ".git")).Parent!.FullName;
        var script = Path.Combine(Directory.CreateDirectory(Path.Combine(repository, "scripts")).FullName, "run.lua");
        File.WriteAllText(script, string.Empty);
        Equal(new StartTarget(Path.GetDirectoryName(script), null, new SourceLocation(script, 0, 0)), StartTarget.Of(script, null));
    }

    public static void FindTheWindow(string root)
    {
        var (shop, shopFile) = MakeSolution(root, "Shop");
        var (bank, bankFile) = MakeSolution(root, "Bank");
        var asked = StartTarget.Of(shop, $"{shopFile}:3:4")!;
        Equal(false, RunningWindows.Show(asked, root));

        var opened = new System.Collections.Concurrent.ConcurrentQueue<(string By, SourceLocation? Place)>();
        using (Listen("whole", new OpenWorkspace(root, null)))
        using (Listen("shop", new OpenWorkspace(Path.GetDirectoryName(shop)!, shop)))
        using (Listen("empty", null))
        {
            Equal(true, RunningWindows.Show(asked, root));
            Equal(("shop", new SourceLocation(shopFile, 3, 4)), Next());
            Equal(true, RunningWindows.Show(StartTarget.Of(shop, null)!, root));
            Equal(("shop", null), Next());
            // Nobody has that solution open, though one has the folder around it.
            Equal(false, RunningWindows.Show(StartTarget.Of(bank, null)!, root));
            Equal(true, RunningWindows.Show(StartTarget.Of(bankFile, null)!, root));
            Equal(("whole", new SourceLocation(bankFile, 0, 0)), Next());
            // The windows of another person's folder are not asked.
            Equal(false, RunningWindows.Show(asked, Path.Combine(root, "other")));
        }

        Equal(false, RunningWindows.Show(asked, root));

        RunningWindows Listen(string name, OpenWorkspace? open) => RunningWindows.Listen(root, () => open, place => opened.Enqueue((name, place)));
        (string, SourceLocation?) Next() => opened.TryDequeue(out var next) ? next : throw new InvalidOperationException("No window opened it.");
    }

    private static (string Solution, string File) MakeSolution(string root, string name)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
        var (solution, file) = (Path.Combine(folder, $"{name}.slnx"), Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "Code", "Deep")).FullName, "Program.cs"));
        File.WriteAllText(solution, "<Solution />");
        File.WriteAllText(file, string.Empty);
        return (solution, file);
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new InvalidOperationException($"Expected <{expected}> but received <{actual}>.");
    }
}
