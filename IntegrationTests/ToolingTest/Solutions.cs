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
