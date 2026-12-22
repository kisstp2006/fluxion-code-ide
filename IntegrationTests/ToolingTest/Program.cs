// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Collections.Concurrent;
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Tooling.Contracts;

if (args.Length is < 2 or > 3)
{
    Console.Error.WriteLine("Pass the language host and build logger assembly paths, and optionally a workspace to evaluate.");
    return 2;
}

var timeout = args.Length == 3 ? TimeSpan.FromMinutes(5) : TimeSpan.FromMinutes(2);
using var limit = new CancellationTokenSource(timeout);
var root = Directory.CreateTempSubdirectory("fluxion-tooling-test-");
try
{
    var library = root.CreateSubdirectory("Library");
    var app = root.CreateSubdirectory("App");
    var libraryProject = Path.Combine(library.FullName, "Library.csproj");
    var libraryFile = Path.Combine(library.FullName, "Counter.cs");
    var appProject = Path.Combine(app.FullName, "App.csproj");
    var appFile = Path.Combine(app.FullName, "Program.cs");
    var solution = Path.Combine(root.FullName, "Example.slnx");
    const string LibraryText = "namespace Example; public static class Counter { public static string Read() => \"hello\"; }";
    const string AppText = "System.Console.WriteLine(Example.Counter.Read());";
    File.WriteAllText(libraryFile, LibraryText);
    File.WriteAllText(appFile, AppText);
    File.WriteAllText(libraryProject, """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
        </Project>
        """);
    File.WriteAllText(appProject, """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup>
          <ItemGroup><ProjectReference Include="../Library/Library.csproj" /></ItemGroup>
        </Project>
        """);
    File.WriteAllText(solution, """
        <Solution><Project Path="Library/Library.csproj" /><Project Path="App/App.csproj" /></Solution>
        """);
    var sdk = await DotnetToolchain.ResolveAsync(root.FullName, limit.Token);
    var problems = new ConcurrentQueue<CodeProblem>();
    var output = new ConcurrentQueue<string>();
    var status = await DotnetBuild.RunAsync(sdk, new BuildRequest(BuildOperation.Build, solution, "Debug", null),
        Path.GetFullPath(args[1]), (line, _) => output.Enqueue(line), problems.Enqueue, limit.Token);
    Check(status == 0, "Build failed. " + string.Join(Environment.NewLine, output));
    Console.WriteLine($"PASS build with SDK {sdk.Version}");

    await using var host = new LanguageHost(Path.GetFullPath(args[0]), root.FullName, sdk, Console.Error.WriteLine);
    var opened = await Request(LanguageOperation.Open, null, 0, []);
    Check(opened.Projects.Length == 2 && opened.Projects.Any(project => project.References.Contains(libraryProject)), "The solution reference was not evaluated.");
    Console.WriteLine("PASS evaluated .slnx project model and reference");

    var unsaved = new DocumentSnapshot(libraryFile, 1, LibraryText.Replace("Read()", "ReadNew()", StringComparison.Ordinal));
    var diagnostics = await Request(LanguageOperation.Analyze, appFile, 0, [unsaved]);
    Check(diagnostics.Problems.Any(item => item.Code == "CS0117"), "An unsaved cross-project edit did not affect the caller.");
    Check(diagnostics.Colors.Length > 0, "Roslyn returned no syntax or semantic classifications.");
    Check(File.ReadAllText(libraryFile) == LibraryText, "The analysis changed the file on disk.");
    var definition = await Request(LanguageOperation.Definition, appFile, AppText.IndexOf("Read", StringComparison.Ordinal), []);
    Check(definition.Definition?.Path == libraryFile, "Definition did not resolve to the referenced project.");
    var outline = await Request(LanguageOperation.Outline, libraryFile, 0, []);
    Check(outline.Symbols.Any(symbol => symbol.Name == "Read"), "The outline omitted the method.");
    var hover = await Request(LanguageOperation.Inspect, appFile, AppText.IndexOf("Read", StringComparison.Ordinal), []);
    Check(hover.Detail?.Contains("Read", StringComparison.Ordinal) == true, "No symbol information was returned.");
    var signature = await Request(LanguageOperation.Signature, appFile, AppText.IndexOf("Read(", StringComparison.Ordinal) + "Read(".Length, []);
    Check(signature.Detail?.Contains("Read", StringComparison.Ordinal) == true, "No method signature was returned.");
    const string CompletionText = "System.Console.WriteLine(Example.Counter.";
    var completion = await Request(LanguageOperation.Complete, appFile, CompletionText.Length,
        [new DocumentSnapshot(appFile, 1, CompletionText)]);
    Check(completion.Completions.Any(item => item.Label == "Read"), "Completion omitted the referenced symbol.");
    Console.WriteLine("PASS unsaved cross-project analysis, definition, outline, signature, hover, and completion");

    status = await DotnetBuild.RunAsync(sdk, new BuildRequest(BuildOperation.Run, appProject, "Debug", null),
        Path.GetFullPath(args[1]), (line, _) => output.Enqueue(line), problems.Enqueue, limit.Token);
    Check(status == 0 && output.Contains("hello"), "Run did not produce the application's output.");

    foreach (var operation in new[] { BuildOperation.Clean, BuildOperation.Restore, BuildOperation.Rebuild })
    {
        status = await DotnetBuild.RunAsync(sdk, new BuildRequest(operation, solution, "Debug", null),
            Path.GetFullPath(args[1]), (line, _) => output.Enqueue(line), problems.Enqueue, limit.Token);
        Check(status == 0, $"{operation} failed.");
    }

    File.WriteAllText(appFile, "System.Console.WriteLine(\"ready to stop\"); System.Threading.Thread.Sleep(System.Threading.Timeout.Infinite);");
    using (var stop = CancellationTokenSource.CreateLinkedTokenSource(limit.Token))
    {
        var started = false;
        try
        {
            await DotnetBuild.RunAsync(sdk, new BuildRequest(BuildOperation.Run, appProject, "Debug", null),
                Path.GetFullPath(args[1]), (line, _) =>
                {
                    if (line != "ready to stop") return;
                    started = true;
                    stop.Cancel();
                }, problems.Enqueue, stop.Token);
            throw new InvalidOperationException("Run did not observe cancellation.");
        }
        catch (OperationCanceledException) when (started) { }
    }
    Console.WriteLine("PASS clean, restore, rebuild and cancellation of a running program");

    File.WriteAllText(appFile, "System.Console.WriteLine(Example.Counter.DoesNotExist());");
    status = await DotnetBuild.RunAsync(sdk, new BuildRequest(BuildOperation.Build, solution, "Debug", null),
        Path.GetFullPath(args[1]), (line, _) => output.Enqueue(line), problems.Enqueue, limit.Token);
    Check(status != 0 && problems.Any(item => item.Code == "CS0117" && item.Location?.Path == appFile && item.Location.Line == 1),
        "The build did not deliver a structured error and location. " + string.Join(Environment.NewLine, output));
    Console.WriteLine("PASS run output and structured build errors");

    var test = root.CreateSubdirectory("Tests");
    var testProject = Path.Combine(test.FullName, "Tests.csproj");
    File.WriteAllText(testProject, """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup><TargetFramework>net10.0</TargetFramework><IsTestProject>true</IsTestProject><NuGetAudit>false</NuGetAudit></PropertyGroup>
          <ItemGroup>
            <PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.3.0" />
            <PackageReference Include="MSTest.TestAdapter" Version="4.2.3" />
            <PackageReference Include="MSTest.TestFramework" Version="4.2.3" />
          </ItemGroup>
        </Project>
        """);
    File.WriteAllText(Path.Combine(test.FullName, "ArithmeticTests.cs"), """
        using Microsoft.VisualStudio.TestTools.UnitTesting;
        [TestClass]
        public sealed class ArithmeticTests
        {
            [TestMethod] public void Addition() => Assert.AreEqual(4, 2 + 2);
        }
        """);
    output.Clear();
    status = await DotnetBuild.RunAsync(sdk, new BuildRequest(BuildOperation.Test, testProject, "Debug", null),
        Path.GetFullPath(args[1]), (line, _) => output.Enqueue(line), problems.Enqueue, limit.Token);
    Check(status == 0 && output.Any(line => line.Contains("Passed:", StringComparison.OrdinalIgnoreCase)),
        $"The test command did not run MSTest, exit code {status}. " + string.Join(Environment.NewLine, output));
    Console.WriteLine("PASS test command ran an MSTest test");

    var multi = root.CreateSubdirectory("Multi");
    var multiProject = Path.Combine(multi.FullName, "Multi.csproj");
    File.WriteAllText(multiProject, """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup><TargetFrameworks>net10.0;net11.0</TargetFrameworks></PropertyGroup>
        </Project>
        """);
    File.WriteAllText(Path.Combine(multi.FullName, "Multi.cs"), "public sealed class Multi { }");
    status = await DotnetBuild.RunAsync(sdk, new BuildRequest(BuildOperation.Build, multiProject, "Debug", null),
        Path.GetFullPath(args[1]), (line, _) => output.Enqueue(line), problems.Enqueue, limit.Token);
    Check(status == 0, "The multi-target project did not build.");
    var multiTarget = await host.RequestAsync(new LanguageRequest(ToolingProtocol.Version, 0,
        LanguageOperation.Open, multiProject, "Debug", null, null, 0, []), limit.Token);
    Check(multiTarget.Projects.Any(project => project.Framework == "net10.0") &&
        multiTarget.Projects.Any(project => project.Framework == "net11.0"), multiTarget.Error ?? "Both target frameworks were not evaluated.");
    Console.WriteLine("PASS evaluated .csproj with net10.0 and net11.0 contexts");

    if (args.Length == 3)
    {
        var target = Path.GetFullPath(args[2]);
        var workspace = Path.GetDirectoryName(target)!;
        var targetSdk = await DotnetToolchain.ResolveAsync(workspace, limit.Token);
        await using var targetHost = new LanguageHost(Path.GetFullPath(args[0]), workspace, targetSdk, Console.Error.WriteLine);
        var model = await targetHost.RequestAsync(new LanguageRequest(ToolingProtocol.Version, 0,
            LanguageOperation.Open, target, "Debug", null, null, 0, []), limit.Token);
        Check(model.Error is null && model.Projects.Length > 0, model.Error ?? "No C# projects were evaluated.");
        Console.WriteLine($"PASS evaluated {model.Projects.Length} projects in {Path.GetFileName(target)} ({model.Messages.Length} workspace messages)");
        foreach (var message in model.Messages.Take(3)) Console.WriteLine(message);

        var fluxion = root.CreateSubdirectory("FluxionGame");
        var fluxionProject = Path.Combine(fluxion.FullName, "FluxionGame.csproj");
        var source = Path.Combine(fluxion.FullName, "Catalog.cs");
        var import = System.Security.SecurityElement.Escape(Path.Combine(workspace, "Fluxion.props"));
        File.WriteAllText(fluxionProject, $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <Import Project="{import}" />
              <PropertyGroup><RootNamespace>Demo</RootNamespace><NuGetAudit>false</NuGetAudit></PropertyGroup>
              <ItemGroup><AdditionalFiles Include="Tile.txt.uid" /></ItemGroup>
            </Project>
            """);
        const string GameSource = "namespace Demo; public static class Catalog { public static Fluxion.Core.Assets.AssetId Selected => GameAssets.Tile; }";
        File.WriteAllText(source, GameSource);
        File.WriteAllText(Path.Combine(fluxion.FullName, "Tile.txt.uid"), "uid://874a5b7228554d28a16e51ca48cf2d7a");
        output.Clear();
        problems.Clear();
        var previousAuditSetting = Environment.GetEnvironmentVariable("NuGetAudit");
        try
        {
            Environment.SetEnvironmentVariable("NuGetAudit", "false");
            status = await DotnetBuild.RunAsync(sdk, new BuildRequest(BuildOperation.Build, fluxionProject, "Debug", null),
                Path.GetFullPath(args[1]), (line, _) => output.Enqueue(line), problems.Enqueue, limit.Token);
        }
        finally
        {
            Environment.SetEnvironmentVariable("NuGetAudit", previousAuditSetting);
        }
        Check(status == 0, "The project with Fluxion.props did not build. " + string.Join(Environment.NewLine, output));
        var fluxionSdk = await DotnetToolchain.ResolveAsync(fluxion.FullName, limit.Token);
        await using var fluxionHost = new LanguageHost(Path.GetFullPath(args[0]), fluxion.FullName, fluxionSdk, Console.Error.WriteLine);
        var generated = await fluxionHost.RequestAsync(new LanguageRequest(ToolingProtocol.Version, 0,
            LanguageOperation.Definition, fluxionProject, "Debug", null, source,
            GameSource.LastIndexOf("Tile", StringComparison.Ordinal), []), limit.Token);
        Check(generated.GeneratedSource?.Text.Contains("GameAssets", StringComparison.Ordinal) == true,
            generated.Error ?? "The definition could not open the Fluxion-generated asset source.");
        Console.WriteLine("PASS Fluxion.props build and navigation into generated GameAssets source");
    }

    async Task<LanguageReply> Request(LanguageOperation operation, string? path, int position, DocumentSnapshot[] documents)
    {
        var result = await host.RequestAsync(new LanguageRequest(ToolingProtocol.Version, 0, operation,
            solution, "Debug", null, path, position, documents), limit.Token);
        if (result.Error is { } error) throw new InvalidOperationException(error);
        return result;
    }
}
finally
{
    var temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
    if (string.Equals(root.Parent?.FullName, temp, StringComparison.OrdinalIgnoreCase) &&
        root.Name.StartsWith("fluxion-tooling-test-", StringComparison.Ordinal))
        root.Delete(recursive: true);
}
return 0;

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
