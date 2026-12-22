// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Collections.Concurrent;
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Tooling.Contracts;

if (args is ["refactoring", var refactoringHost])
{
    await CheckRefactoring(refactoringHost, CancellationToken.None);
    return 0;
}

if (args is ["workspace", var workspaceHost, var workspaceLogger, var workspaceTarget])
{
    using var workspaceLimit = new CancellationTokenSource(TimeSpan.FromMinutes(9));
    await CheckWorkspace(workspaceHost, workspaceLogger, workspaceTarget, workspaceLimit.Token);
    return 0;
}

if (args.Length is < 2 or > 3)
{
    Console.Error.WriteLine("Pass the language host and build logger assembly paths, and optionally a workspace to evaluate.");
    return 2;
}

var timeout = args.Length == 3 ? TimeSpan.FromMinutes(9) : TimeSpan.FromMinutes(4);
using var limit = new CancellationTokenSource(timeout);
var root = Directory.CreateTempSubdirectory("fluxion-tooling-test-");
var refactoring = CheckRefactoring(args[0], limit.Token);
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

    var leftBehind = Directory.CreateTempSubdirectory("fluxion-code-projects-");
    File.WriteAllText(Path.Combine(leftBehind.FullName, "answer.txt"), string.Empty);
    leftBehind.LastWriteTimeUtc = DateTime.UtcNow.AddDays(-2);
    await using var host = new LanguageHost(Path.GetFullPath(args[0]), root.FullName, Console.Error.WriteLine);
    var opened = await Request(LanguageOperation.Open, null, 0, []);
    Check(!Directory.Exists(leftBehind.FullName), "The answers that an earlier host left were not deleted.");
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
    var call = (await Request(LanguageOperation.Signature, appFile, AppText.IndexOf("Read(", StringComparison.Ordinal) + "Read(".Length, [])).Call;
    Check(call is { Signatures: [{ Parameters: [] } only] } && only.Before.Contains("Read", StringComparison.Ordinal), "No method signature was returned.");
    const string CallText = "string.Compare(\"a\", string.Concat(\"b\", \"c\"), ";
    call = (await Request(LanguageOperation.Signature, appFile, CallText.Length, [new DocumentSnapshot(appFile, 1, CallText)])).Call;
    Check(call is { Parameter: 2, Signatures.Length: > 1 } && call.Signatures[call.Signature].Parameters.Length > 2, "The parameters are not those of the argument at the caret.");
    const string InnerText = "string.Compare(\"a\", string.Concat(\"b\", ";
    call = (await Request(LanguageOperation.Signature, appFile, InnerText.Length, [new DocumentSnapshot(appFile, 2, InnerText)])).Call;
    Check(call is { Parameter: 1 } && call.Start == InnerText.LastIndexOf('('), $"The parameters are not those of the inner call: {call}.");

    const string CompletionText = "System.Console.WriteLine(Example.Counter.";
    var completion = await Request(LanguageOperation.Complete, appFile, CompletionText.Length, [new DocumentSnapshot(appFile, 3, CompletionText)]);
    Check(completion.Completion is { } members && members.Start == CompletionText.Length && members.Items.Any(item => item is { Label: "Read", Text: "Read", Origin: null }),
        "Completion omitted the referenced symbol.");

    // The word grows while the list is shown, and the entry is accepted for the longer one.
    const string TypeText = "\nCoun";
    completion = await Request(LanguageOperation.Complete, appFile, TypeText.Length, [new DocumentSnapshot(appFile, 4, TypeText)]);
    var counter = completion.Completion?.Items.SingleOrDefault(item => item.Label == "Counter" && item.Origin == "Example");
    Check(counter is not null, "A type of another namespace was not offered.");
    var accepted = await host.RequestAsync(Asked(LanguageOperation.Accept, appFile, TypeText.Length + 2, [new DocumentSnapshot(appFile, 5, TypeText + "te")]) with
    {
        Subject = completion.Id, Item = counter!.Item,
    }, limit.Token);
    var made = accepted.Edits.OrderByDescending(edit => edit.Start).ThenByDescending(edit => edit.Length).Aggregate(TypeText + "te", (text, edit) => text.Remove(edit.Start, edit.Length).Insert(edit.Start, edit.Text));
    Check(made.TrimStart().StartsWith("using Example;", StringComparison.Ordinal) && made.EndsWith("Counter", StringComparison.Ordinal) && !made.Contains("Counterte", StringComparison.Ordinal),
        $"Accepting a type of another namespace made '{made}'.");
    Console.WriteLine("PASS unsaved cross-project analysis, definition, outline, parameters, hover, completion and import");

    // Many at once, some given up: each answer is its own request's, and the process stays.
    var many = Enumerable.Range(0, 40).Select(async index =>
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
        var isGivenUp = index % 4 == 0;
        var asked = host.RequestAsync(Asked(index % 2 == 0 ? LanguageOperation.Analyze : LanguageOperation.Outline, index % 3 == 0 ? appFile : libraryFile, 0, []), stop.Token);
        if (isGivenUp) await stop.CancelAsync();
        try
        {
            var answer = await asked;
            return answer.Error is null && (index % 2 == 0 || answer.Symbols.Any(symbol => symbol.Name == "Counter") == (index % 3 != 0));
        }
        catch (OperationCanceledException)
        {
            return isGivenUp;
        }
    });
    Check((await Task.WhenAll(many)).All(isRight => isRight), "Requests that ran side by side got each other's answers.");
    Console.WriteLine("PASS concurrent and cancelled requests");

    // Written by another program while it is not open here.
    File.WriteAllText(libraryFile, LibraryText.Replace("Read()", "ReadLater()", StringComparison.Ordinal));
    var reread = await host.RequestAsync(Asked(LanguageOperation.Reread, null, 0, []) with { Files = [libraryFile] }, limit.Token);
    Check(reread.Error is null, reread.Error ?? string.Empty);
    outline = await Request(LanguageOperation.Outline, libraryFile, 0, []);
    Check(outline.Symbols.Any(symbol => symbol.Name == "ReadLater"), "A file changed on disk was not read again.");
    File.WriteAllText(libraryFile, LibraryText);
    var extra = Path.Combine(library.FullName, "Extra.cs");
    File.WriteAllText(extra, "namespace Example; public static class Extra { }");
    var refreshed = await Request(LanguageOperation.Refresh, null, 0, []);
    Check(!refreshed.IsUnchanged && refreshed.Projects.Any(project => project.Documents.Contains(extra)), "A new file was not found by a refresh.");
    Check((await Request(LanguageOperation.Refresh, null, 0, [])).IsUnchanged, "A refresh of nothing new changed the projects.");
    File.Delete(extra);
    Console.WriteLine("PASS files changed on disk and refreshed projects");

    // The first run remembers the projects, the second starts from them and finds what changed since.
    var memory = Path.Combine(root.FullName, "memory");
    await using (var first = new LanguageHost(Path.GetFullPath(args[0]), root.FullName, Console.Error.WriteLine, memory))
        Check(!(await first.RequestAsync(Asked(LanguageOperation.Open, null, 0, []), limit.Token)).IsRemembered, "Unknown projects were remembered.");
    await using (var second = new LanguageHost(Path.GetFullPath(args[0]), root.FullName, Console.Error.WriteLine, memory))
    {
        var remembered = await second.RequestAsync(Asked(LanguageOperation.Open, null, 0, []), limit.Token);
        Check(remembered is { IsRemembered: true, Projects.Length: 2 }, "The projects were not remembered.");
        definition = await second.RequestAsync(Asked(LanguageOperation.Definition, appFile, AppText.IndexOf("Read", StringComparison.Ordinal), []), limit.Token);
        Check(definition.Definition?.Path == libraryFile, "Remembered projects do not see each other.");
        Check((await second.RequestAsync(Asked(LanguageOperation.Refresh, null, 0, []), limit.Token)).IsUnchanged, "The projects are remembered as others than they are.");
    }

    Console.WriteLine("PASS remembered projects");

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

    await refactoring;
    if (args.Length == 3) await CheckWorkspace(args[0], args[1], args[2], limit.Token);

    LanguageRequest Asked(LanguageOperation operation, string? path, int position, DocumentSnapshot[] documents) =>
        new(ToolingProtocol.Version, 0, operation, solution, "Debug", null, path, position, documents);

    async Task<LanguageReply> Request(LanguageOperation operation, string? path, int position, DocumentSnapshot[] documents)
    {
        var result = await host.RequestAsync(Asked(operation, path, position, documents), limit.Token);
        if (result.Error is { } error) throw new InvalidOperationException(error);
        return result;
    }
}
finally
{
    root.Delete(recursive: true);
}
return 0;

static async Task CheckRefactoring(string host, CancellationToken stop)
{
    var folder = Directory.CreateTempSubdirectory("fluxion-refactoring-test-");
    try { await Refactoring.CheckAsync(Path.GetFullPath(host), folder, stop); }
    finally { folder.Delete(recursive: true); }
}

static async Task CheckWorkspace(string host, string logger, string target, CancellationToken stop)
{
    target = Path.GetFullPath(target);
    var workspace = Path.GetDirectoryName(target)!;
    await using var targetHost = new LanguageHost(Path.GetFullPath(host), workspace, Console.Error.WriteLine);
    var model = await targetHost.RequestAsync(new LanguageRequest(ToolingProtocol.Version, 0,
        LanguageOperation.Open, target, "Debug", null, null, 0, []), stop);
    Check(model.Error is null && model.Projects.Length > 0, model.Error ?? "No C# projects were evaluated.");
    Console.WriteLine($"PASS evaluated {model.Projects.Length} projects in {Path.GetFileName(target)} ({model.Messages.Length} workspace messages)");
    foreach (var message in model.Messages.Take(3)) Console.WriteLine(message);

    var fluxion = Directory.CreateTempSubdirectory("fluxion-game-test-");
    try
    {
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
        var output = new ConcurrentQueue<string>();
        var sdk = await DotnetToolchain.ResolveAsync(fluxion.FullName, stop);
        int status;
        var previousAuditSetting = Environment.GetEnvironmentVariable("NuGetAudit");
        try
        {
            Environment.SetEnvironmentVariable("NuGetAudit", "false");
            status = await DotnetBuild.RunAsync(sdk, new BuildRequest(BuildOperation.Build, fluxionProject, "Debug", null),
                Path.GetFullPath(logger), (line, _) => output.Enqueue(line), static _ => { }, stop);
        }
        finally
        {
            Environment.SetEnvironmentVariable("NuGetAudit", previousAuditSetting);
        }
        Check(status == 0, "The project with Fluxion.props did not build. " + string.Join(Environment.NewLine, output));
        await using var fluxionHost = new LanguageHost(Path.GetFullPath(host), fluxion.FullName, Console.Error.WriteLine);
        var generated = await fluxionHost.RequestAsync(new LanguageRequest(ToolingProtocol.Version, 0,
            LanguageOperation.Definition, fluxionProject, "Debug", null, source,
            GameSource.LastIndexOf("Tile", StringComparison.Ordinal), []), stop);
        Check(generated.GeneratedSource?.Text.Contains("GameAssets", StringComparison.Ordinal) == true,
            generated.Error ?? "The definition could not open the Fluxion-generated asset source.");
        Console.WriteLine("PASS Fluxion.props build and navigation into generated GameAssets source");
    }
    finally
    {
        fluxion.Delete(recursive: true);
    }
}

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
