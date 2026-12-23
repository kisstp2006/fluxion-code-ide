// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Collections.Concurrent;
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Tooling.Contracts;

/// <summary>What the service says of solutions: their folders and projects, and what each project is made of.</summary>
internal static class Solutions
{
    public static async Task CheckReadingAsync(string host, DirectoryInfo folder, CancellationToken stop)
    {
        var root = folder.FullName;
        Write("Directory.Packages.props", """
            <Project>
              <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>
              <ItemGroup><PackageVersion Include="Some.Package" Version="1.2.3" /></ItemGroup>
            </Project>
            """);
        Write("Shared/Common.cs", "internal static class Common { }");
        Write("Base/Base.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");
        Write("Library/Library.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Some.Package" />
                <ProjectReference Include="../Base/Base.csproj" />
                <Compile Include="../Shared/Common.cs" Link="Linked/Common.cs" />
                <Compile Update="View.Parts.cs" DependentUpon="View.cs" />
              </ItemGroup>
            </Project>
            """);
        Write("Library/View.cs", "public partial class View { }");
        Write("Library/View.Parts.cs", "public partial class View { }");
        Write("Library/Notes/Read me.txt", "Some text.");
        Write("App/App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup>
              <ItemGroup><ProjectReference Include="../Library/Library.csproj" /></ItemGroup>
            </Project>
            """);
        Write("App/Program.cs", "System.Console.WriteLine(new View());");
        var newer = Write("Shop.slnx", """
            <Solution>
              <Configurations><BuildType Name="Debug" /><BuildType Name="Shipping" /><Platform Name="Any CPU" /><Platform Name="x64" /></Configurations>
              <Folder Name="/Notes/"><File Path="Library/Notes/Read me.txt" /></Folder>
              <Folder Name="/Code/Inner/"><Project Path="Library/Library.csproj" /></Folder>
              <Project Path="App/App.csproj" />
              <Project Path="Gone/Gone.csproj" />
            </Solution>
            """);
        var older = Write("Old.sln", """

            Microsoft Visual Studio Solution File, Format Version 12.00
            # Visual Studio Version 17
            Project("{9A19103F-16F7-4668-BE54-9A1E7A4F7556}") = "App", "App\App.csproj", "{11111111-1111-1111-1111-111111111111}"
            EndProject
            Project("{2150E333-8FDC-42A3-9474-1A3956D46DE8}") = "Code", "Code", "{22222222-2222-2222-2222-222222222222}"
            EndProject
            Project("{9A19103F-16F7-4668-BE54-9A1E7A4F7556}") = "Library", "Library\Library.csproj", "{33333333-3333-3333-3333-333333333333}"
            EndProject
            Global
            	GlobalSection(SolutionConfigurationPlatforms) = preSolution
            		Debug|Any CPU = Debug|Any CPU
            		Release|Any CPU = Release|Any CPU
            	EndGlobalSection
            	GlobalSection(NestedProjects) = preSolution
            		{33333333-3333-3333-3333-333333333333} = {22222222-2222-2222-2222-222222222222}
            	EndGlobalSection
            EndGlobal
            """);
        var part = Write("Part.slnf", """{ "solution": { "path": "Shop.slnx", "projects": [ "App\\App.csproj" ] } }""");

        var memory = Path.Combine(root, "memory");
        await using var service = new LanguageHost(host, root, Console.Error.WriteLine, memory);
        var shop = await Read(newer);
        Check(shop.Configurations.SequenceEqual(["Debug", "Shipping"]) && shop.Platforms.SequenceEqual(["Any CPU", "x64"]), "The solution's own configurations were not read.");
        Check(shop.Folders.Select(item => item.Path).Order(StringComparer.Ordinal).SequenceEqual(["Code", "Code/Inner", "Notes"]), $"The solution's folders are {string.Join(", ", shop.Folders.Select(item => item.Path))}.");
        Check(shop.Folders.Single(item => item.Path == "Notes").Files.SequenceEqual([Path.Combine(root, "Library", "Notes", "Read me.txt")]), "The file of a solution folder is missing.");
        Check(shop.Projects.Length == 3 && shop.Projects.Single(project => project.Name == "Library") is { Folder: "Code/Inner" } library && library.Path == Path.Combine(root, "Library", "Library.csproj"), "The solution's projects were not read.");
        Check(new ToolingMemory(memory).RecallSolution(newer)?.Projects.SequenceEqual(shop.Projects) == true, "The solution is not remembered.");
        Check(new ToolingMemory(memory).RecallSolution(older) is null, "A solution that was never read is remembered.");
        var old = await Read(older);
        Check(old.Projects.Length == 2 && old.Projects.Single(project => project.Name == "Library").Folder == "Code" && old.Configurations.SequenceEqual(["Debug", "Release"]), "The older format was not read.");
        var filtered = await Read(part);
        Check(filtered.Path == newer && filtered.Projects.Single().Name == "App", "The filter did not leave its own projects.");
        var alone = await Read(Path.Combine(root, "App", "App.csproj"));
        Check(alone.Projects.Single() is { Name: "App", Folder: "" }, "A project by itself is no solution of one.");
        Console.WriteLine("PASS solutions of both formats, a filter and a project by itself are read");

        var opened = await service.RequestAsync(Asked(LanguageOperation.Open, newer), stop);
        Check(opened.Error is null, opened.Error ?? string.Empty);
        Check(opened.Projects.Select(project => project.Name).SequenceEqual(["App", "Base", "Library"]), "A project that is missing took the others with it.");
        Check(opened.Messages.Any(message => message.Contains("Gone.csproj", StringComparison.Ordinal)), "Nothing was said of the missing project.");
        var described = opened.Projects.Single(project => project.Name == "Library");
        Check(described.Packages.Single() is { Name: "Some.Package", Version: "1.2.3" }, "The package has not its central version.");
        Check(described.Namespace == "Library" && described.CentralVersions == Path.Combine(root, "Directory.Packages.props"), "The namespace or the file of the central versions is missing.");
        Check(described.Frameworks.SequenceEqual(["Microsoft.NETCore.App"]), "The framework is missing.");
        Check(described.Files.Any(file => file.Path == Path.Combine("Notes", "Read me.txt") && file.Link is null), "A file that is not compiled is missing.");
        Check(described.Files.Any(file => file.Path == Path.Combine(root, "Shared", "Common.cs") && file.Link == Path.Combine("Linked", "Common.cs")), "The linked file does not say where it is shown.");
        Check(described.Files.Any(file => file is { Path: "View.Parts.cs", Under: "View.cs" }), "The file does not say what it belongs to.");
        Check(described.Files.All(file => file.Path != "View.cs"), "A compiled file is told twice.");
        Console.WriteLine("PASS packages, frameworks and files of projects, one of which is missing");

        async Task<SolutionInfo> Read(string target)
        {
            var reply = await service.RequestAsync(Asked(LanguageOperation.Solution, target), stop);
            return reply.Solution ?? throw new InvalidOperationException(reply.Error ?? $"{Path.GetFileName(target)} was not read.");
        }

        string Write(string name, string text) => WriteIn(root, name, text);
    }

    public static async Task CheckPlatformsAsync(string host, string logger, DirectoryInfo folder, CancellationToken stop)
    {
        var root = folder.FullName;
        var shipping = SolutionConfiguration.Of("Shipping", "x64");
        var project = WriteIn(root, "App/App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType><Platforms>AnyCPU;x64</Platforms></PropertyGroup>
              <ItemGroup Condition="'$(Configuration)|$(Platform)' == 'Shipping|x64'"><None Include="../Shipped.txt" Link="Shipped.txt" /></ItemGroup>
              <ItemGroup><ProjectReference Include="../Library/Library.csproj" /></ItemGroup>
            </Project>
            """);
        WriteIn(root, "App/Program.cs", "System.Console.WriteLine(System.AppContext.BaseDirectory);");
        var library = WriteIn(root, "Library/Library.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><ProjectReference Include="../Base/Base.csproj" /></ItemGroup>
            </Project>
            """);
        WriteIn(root, "Base/Base.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");
        WriteIn(root, "Shipped.txt", "Some text.");
        var solution = WriteIn(root, "Shop.slnx", """
            <Solution>
              <Configurations><BuildType Name="Debug" /><BuildType Name="Shipping" /><Platform Name="Any CPU" /><Platform Name="x64" /></Configurations>
              <Project Path="App/App.csproj"><Platform Solution="*|x64" Project="x64" /></Project>
            </Solution>
            """);
        await using var service = new LanguageHost(host, root, Console.Error.WriteLine);
        Check(!await HasShipped(solution, "Debug"), "What is only for another platform is in the project.");
        Check(await HasShipped(solution, shipping), "The platform did not reach the projects of the solution.");
        Check(await HasShipped(project, shipping), "The platform did not reach a project by itself.");
        var said = new ConcurrentQueue<string>();
        var status = await DotnetBuild.RunAsync(await DotnetToolchain.ResolveAsync(root, stop), new BuildRequest(BuildOperation.Run, project, shipping, null), logger, (line, _) => said.Enqueue(line), _ => { }, stop);
        Check(status == 0 && said.Any(line => line.Contains(Path.Combine("bin", "x64", "Shipping"), StringComparison.Ordinal)), $"The project was not built and run for its platform. {string.Join(Environment.NewLine, said)}");

        // Once it is restored NuGet names those reached through others as well.
        var restored = await service.RequestAsync(Asked(LanguageOperation.Open, solution), stop);
        Check(restored.Projects.Single(item => item.Name == "App").References.SequenceEqual([library]), "A project refers to more than it says itself.");
        Console.WriteLine("PASS a platform goes to the projects, to the build and to what is run");

        async Task<bool> HasShipped(string target, string configuration)
        {
            var reply = await service.RequestAsync(Asked(LanguageOperation.Open, target, configuration), stop);
            return reply.Projects.Single(item => item.Name == "App").Files.Any(file => file.Link == "Shipped.txt");
        }
    }

    /// <summary>What is changed in a solution of either format, and what stays as it was written.</summary>
    public static async Task CheckChangesAsync(string host, DirectoryInfo folder, CancellationToken stop)
    {
        var root = folder.FullName;
        var (app, library, tools) = (Project("App"), Project("Library"), Project("Tools"));
        var newer = WriteIn(root, "Shop.slnx", """
            <Solution>
              <!-- What is sold. -->
              <Project Path="App/App.csproj" />
            </Solution>

            """);
        await using var service = new LanguageHost(host, root, Console.Error.WriteLine);
        await CheckAsync(newer);

        var older = Path.Combine(root, "Older", "Shop.sln");
        Directory.CreateDirectory(Path.GetDirectoryName(older)!);
        var written = await Change(newer, new SolutionChange(SolutionChangeKind.Migrate, string.Empty, older));
        Check(written is [{ Path: var made, Before: null }] && made == older && File.Exists(older), "The solution was not written in the other format.");
        var before = await Read(older);
        Check(before.Projects.Select(project => project.Path).Order(StringComparer.Ordinal).SequenceEqual((await Read(newer)).Projects.Select(project => project.Path).Order(StringComparer.Ordinal)), "The other format has other projects.");
        foreach (var project in before.Projects) await Change(older, new SolutionChange(SolutionChangeKind.RemoveProject, project.Path));
        foreach (var name in before.Folders.OrderByDescending(item => item.Path.Length)) await Change(older, new SolutionChange(SolutionChangeKind.RemoveFolder, name.Path));
        await Change(older, new SolutionChange(SolutionChangeKind.AddProject, app));
        await CheckAsync(older);
        Console.WriteLine("PASS projects and folders of solutions of both formats are added, moved, renamed and removed");

        async Task CheckAsync(string solution)
        {
            await Change(solution, new SolutionChange(SolutionChangeKind.AddProject, library, "Code/Inner"), new SolutionChange(SolutionChangeKind.AddProject, tools));
            Check(await Text() == "App, Code/Inner/Library, Tools | Code, Code/Inner", $"Adding made {await Text()}.");
            Check(solution != newer || (await File.ReadAllTextAsync(newer, stop)).Contains("  <!-- What is sold. -->\n  <Project Path=\"App/App.csproj\" />", StringComparison.Ordinal), "What was written beside the changes is not as it was.");
            await Change(solution, new SolutionChange(SolutionChangeKind.MoveProject, app, "Code"), new SolutionChange(SolutionChangeKind.AddFolder, "Empty"));
            Check(await Text() == "Code/App, Code/Inner/Library, Tools | Code, Code/Inner, Empty", $"Moving made {await Text()}.");
            await Change(solution, new SolutionChange(SolutionChangeKind.RenameFolder, "Code/Inner", "Parts"), new SolutionChange(SolutionChangeKind.MoveFolder, "Empty", "Code"));
            Check(await Text() == "Code/App, Code/Parts/Library, Tools | Code, Code/Empty, Code/Parts", $"Renaming made {await Text()}.");
            await Change(solution, new SolutionChange(SolutionChangeKind.MoveFolder, "Code/Parts"), new SolutionChange(SolutionChangeKind.RemoveFolder, "Code"));
            Check(await Text() == "App, Parts/Library, Tools | Empty, Parts", $"Taking a folder out made {await Text()}.");
            await Change(solution, new SolutionChange(SolutionChangeKind.RenameProject, tools, Path.Combine(root, "Gear", "Gear.csproj")), new SolutionChange(SolutionChangeKind.RemoveProject, app));
            Check(await Text() == "Gear, Parts/Library | Empty, Parts", $"Renaming a project made {await Text()}.");
            var twice = await service.RequestAsync(Asked(LanguageOperation.ChangeSolution, solution) with { Changes = [new SolutionChange(SolutionChangeKind.AddProject, library)] }, stop);
            Check(twice.Error is not null && twice.Changes.Length == 0, "A project was added twice.");

            async Task<string> Text()
            {
                var read = await Read(solution);
                return string.Join(", ", read.Projects.Select(project => project.Folder.Length > 0 ? $"{project.Folder}/{project.Name}" : project.Name).Order(StringComparer.Ordinal)) + " | " +
                    string.Join(", ", read.Folders.Select(item => item.Path).Order(StringComparer.Ordinal));
            }
        }

        async Task<FileChange[]> Change(string solution, params SolutionChange[] changes)
        {
            var reply = await service.RequestAsync(Asked(LanguageOperation.ChangeSolution, solution) with { Changes = changes }, stop);
            Check(reply.Error is null, reply.Error ?? string.Empty);
            foreach (var change in reply.Changes)
            {
                var text = change.Before is null ? string.Empty : (await File.ReadAllTextAsync(change.Path, stop)).ReplaceLineEndings("\n");
                Check(change.Before is null || FileChange.Fingerprint(text) == change.Before, "The change is for another text.");
                var edit = change.Edits.Single();
                await File.WriteAllTextAsync(change.Path, text[..edit.Start] + edit.Text + text[(edit.Start + edit.Length)..], stop);
            }

            return reply.Changes;
        }

        async Task<SolutionInfo> Read(string target)
        {
            var reply = await service.RequestAsync(Asked(LanguageOperation.Solution, target), stop);
            return reply.Solution ?? throw new InvalidOperationException(reply.Error ?? $"{Path.GetFileName(target)} was not read.");
        }

        string Project(string name) => WriteIn(root, $"{name}/{name}.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");
    }

    /// <summary>A solution made of the SDK's own templates builds, runs and passes its test.</summary>
    public static async Task CheckNewProjectsAsync(string host, string logger, DirectoryInfo folder, CancellationToken stop)
    {
        var root = folder.FullName;
        var solution = WriteIn(root, "Shop.slnx", "<Solution />\n");
        // The versions that are there already are the ones the new projects get.
        var versions = WriteIn(root, "Directory.Packages.props", """
            <Project>
              <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally><NuGetAudit>false</NuGetAudit></PropertyGroup>
              <ItemGroup>
                <PackageVersion Include="MSTest" Version="4.2.3" />
              </ItemGroup>
            </Project>
            """);
        var sdk = await DotnetToolchain.ResolveAsync(root, stop);
        var templates = await DotnetTemplates.ListAsync(sdk, stop);
        var (app, library, tests) = (await Make("console", "Shop.App", ("--use-program-main", "true")), await Make("classlib", "Shop.Library"), await Make("mstest", "Shop.Tests"));
        Check((await File.ReadAllTextAsync(Path.Combine(root, "Shop.App", "Program.cs"), stop)).Contains("static void Main", StringComparison.Ordinal), "The option was not taken.");
        try
        {
            await Make("console", "Shop.App");
            throw new InvalidOperationException("A project was made where another one is.");
        }
        catch (IOException) { }

        Refer(app, library);
        Refer(tests, library);
        await File.WriteAllTextAsync(Path.Combine(root, "Shop.App", "Program.cs"), "System.Console.WriteLine(new Shop.Library.Class1().GetType().Name);", stop);
        await using var service = new LanguageHost(host, root, Console.Error.WriteLine);
        var reply = await service.RequestAsync(Asked(LanguageOperation.ChangeSolution, solution) with { Changes = [.. new[] { app, library, tests }.Select(project => new SolutionChange(SolutionChangeKind.AddProject, project))] }, stop);
        Check(reply.Changes is [{ Edits: [_] }], reply.Error ?? "The projects were not added.");
        var edit = reply.Changes[0].Edits[0];
        await File.WriteAllTextAsync(solution, (await File.ReadAllTextAsync(solution, stop)).Remove(edit.Start, edit.Length).Insert(edit.Start, edit.Text), stop);

        var output = new ConcurrentQueue<string>();
        await Do(BuildOperation.Test, solution);
        Check(output.Any(line => line.Contains("Passed", StringComparison.OrdinalIgnoreCase)), $"No test passed. {string.Join(Environment.NewLine, output)}");
        await Do(BuildOperation.Run, app);
        Check(output.Contains("Class1"), $"The application did not say its line. {string.Join(Environment.NewLine, output)}");

        var said = DotnetProperties.ReadAsync(sdk, app, ["TargetFramework", "OutputType", "AssemblyName", "PackageTags"], stop);
        var opened = await service.RequestAsync(Asked(LanguageOperation.Open, solution), stop);
        Check(opened.Projects.Length == 3 && opened.Projects.All(project => project.IsTest == (project.Path == tests)), "A project does not say whether it is one of tests.");
        var values = await said;
        Check(values["OutputType"] == "Exe" && values["AssemblyName"] == "Shop.App" && values["PackageTags"].Length == 0 && values["TargetFramework"].StartsWith("net", StringComparison.Ordinal), "The properties are not what the project comes to.");
        Console.WriteLine("PASS an application, a library and tests are made from templates, build, run and pass");

        async Task<string> Make(string template, string name, params (string Option, string Value)[] options)
        {
            var found = templates.First(item => item.ShortName == template);
            var made = await DotnetTemplates.CreateAsync(sdk, new NewProject(found, name, Path.Combine(root, name), found.Frameworks[0], options.ToDictionary()), stop);
            Check(made is [var only] && only == Path.Combine(root, name, $"{name}.csproj"), $"{template} made {string.Join(", ", made)}.");
            var (own, central) = (new ProjectText(await File.ReadAllTextAsync(made[0], stop)), new ProjectText(await File.ReadAllTextAsync(versions, stop)));
            CentralVersions.Move(own, central);
            await File.WriteAllTextAsync(made[0], own.Text, stop);
            await File.WriteAllTextAsync(versions, central.Text, stop);
            return made[0];
        }

        void Refer(string from, string to)
        {
            var text = new ProjectText(File.ReadAllText(from));
            text.AddItem("ProjectReference", Path.GetRelativePath(Path.GetDirectoryName(from)!, to));
            File.WriteAllText(from, text.Text);
        }

        async Task Do(BuildOperation operation, string target)
        {
            var status = await DotnetBuild.RunAsync(sdk, new BuildRequest(operation, target, "Debug", null), logger, (line, _) => output.Enqueue(line), problem => output.Enqueue(problem.Message), stop);
            Check(status == 0, $"{operation} failed. {string.Join(Environment.NewLine, output)}");
        }
    }

    private static LanguageRequest Asked(LanguageOperation operation, string target, string configuration = "Debug") => new(ToolingProtocol.Version, 0, operation, target, configuration, null, null, 0, []);

    private static string WriteIn(string root, string name, string text)
    {
        var path = Path.GetFullPath(name, root);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
