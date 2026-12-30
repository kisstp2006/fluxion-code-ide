// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Collections.Concurrent;
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Tooling.Contracts;

/// <summary>What the language service says of projects and code.</summary>
internal static class Language
{
    public static async Task CheckAsync(string service, string logger, DirectoryInfo folder, CancellationToken stop)
    {
        var example = Example.WriteIn(folder);
        var (libraryFile, appFile, solution) = (example.LibraryFile, example.AppFile, example.Solution);
        const string LibraryText = Example.LibraryText, AppText = Example.AppText;
        var sdk = await DotnetToolchain.ResolveAsync(folder.FullName, stop);
        var problems = new ConcurrentQueue<CodeProblem>();
        var output = new ConcurrentQueue<string>();
        var status = await DotnetBuild.RunAsync(sdk, new BuildRequest(BuildOperation.Build, solution, "Debug", null),
            logger, (line, _) => output.Enqueue(line), problems.Enqueue, stop);
        Check(status == 0, "Build failed. " + string.Join(Environment.NewLine, output));
        Console.WriteLine($"PASS build with SDK {sdk.Version}");

        var leftBehind = Directory.CreateTempSubdirectory("fluxion-code-projects-");
        File.WriteAllText(Path.Combine(leftBehind.FullName, "answer.txt"), string.Empty);
        leftBehind.LastWriteTimeUtc = DateTime.UtcNow.AddDays(-2);
        await using var host = new LanguageHost(service, folder.FullName, Console.Error.WriteLine);
        var opened = await Request(LanguageOperation.Open, null, 0, []);
        Check(!Directory.Exists(leftBehind.FullName), "The answers that an earlier host left were not deleted.");
        Check(opened.Projects.Length == 2 && opened.Projects.Any(project => project.References.Contains(example.LibraryProject)), "The solution reference was not evaluated.");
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

        // The word grows while the list is shown, and the entry is accepted for the longer one: also when a list for that was made meanwhile, which nobody has seen yet.
        const string TypeText = "\nCoun";
        const string LongerText = TypeText + "te";
        var revision = 4;
        foreach (var (isListedAgain, after) in new[] { (false, string.Empty), (true, string.Empty), (true, "\n// What follows.") })
        {
            completion = await Request(LanguageOperation.Complete, appFile, TypeText.Length, [new DocumentSnapshot(appFile, revision++, TypeText + after)]);
            var counter = completion.Completion?.Items.SingleOrDefault(item => item.Label == "Counter" && item.Origin == "Example");
            Check(counter is not null, "A type of another namespace was not offered.");
            var longer = new DocumentSnapshot(appFile, revision++, LongerText + after);
            if (isListedAgain) await Request(LanguageOperation.Complete, appFile, LongerText.Length, [longer]);
            var accepted = await host.RequestAsync(Asked(LanguageOperation.Accept, appFile, LongerText.Length, [longer]) with { Subject = completion.Id, Item = counter!.Item }, stop);
            var made = accepted.Edits.OrderByDescending(edit => edit.Start).ThenByDescending(edit => edit.Length).Aggregate(longer.Text, (text, edit) => text.Remove(edit.Start, edit.Length).Insert(edit.Start, edit.Text));
            Check(made.TrimStart().StartsWith("using Example;", StringComparison.Ordinal) && made.EndsWith("\nCounter" + after, StringComparison.Ordinal),
                $"Accepting a type of another namespace{(isListedAgain ? " after a newer list" : null)} made '{made}'.");
        }

        Console.WriteLine("PASS unsaved cross-project analysis, definition, outline, parameters, hover, completion and import");

        // Many at once, some given up: each answer is its own request's, and the process stays.
        var many = Enumerable.Range(0, 40).Select(async index =>
        {
            using var unwanted = CancellationTokenSource.CreateLinkedTokenSource(stop);
            var isGivenUp = index % 4 == 0;
            var asked = host.RequestAsync(Asked(index % 2 == 0 ? LanguageOperation.Analyze : LanguageOperation.Outline, index % 3 == 0 ? appFile : libraryFile, 0, []), unwanted.Token);
            if (isGivenUp) await unwanted.CancelAsync();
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
        var reread = await host.RequestAsync(Asked(LanguageOperation.Reread, null, 0, []) with { Files = [libraryFile] }, stop);
        Check(reread.Error is null, reread.Error ?? string.Empty);
        outline = await Request(LanguageOperation.Outline, libraryFile, 0, []);
        Check(outline.Symbols.Any(symbol => symbol.Name == "ReadLater"), "A file changed on disk was not read again.");
        File.WriteAllText(libraryFile, LibraryText);
        var extra = Path.Combine(Path.GetDirectoryName(libraryFile)!, "Extra.cs");
        File.WriteAllText(extra, "namespace Example; public static class Extra { }");
        var refreshed = await Request(LanguageOperation.Refresh, null, 0, []);
        Check(!refreshed.IsUnchanged && refreshed.Projects.Any(project => project.Documents.Contains(extra)), "A new file was not found by a refresh.");
        Check((await Request(LanguageOperation.Refresh, null, 0, [])).IsUnchanged, "A refresh of nothing new changed the projects.");
        File.Delete(extra);
        Console.WriteLine("PASS files changed on disk and refreshed projects");

        // The first run remembers the projects, the second starts from them and finds what changed since.
        var memory = Path.Combine(folder.FullName, "memory");
        await using (var first = new LanguageHost(service, folder.FullName, Console.Error.WriteLine, memory))
            Check(!(await first.RequestAsync(Asked(LanguageOperation.Open, null, 0, []), stop)).IsRemembered, "Unknown projects were remembered.");
        await using (var second = new LanguageHost(service, folder.FullName, Console.Error.WriteLine, memory))
        {
            var remembered = await second.RequestAsync(Asked(LanguageOperation.Open, null, 0, []), stop);
            Check(remembered is { IsRemembered: true, Projects.Length: 2 }, "The projects were not remembered.");
            definition = await second.RequestAsync(Asked(LanguageOperation.Definition, appFile, AppText.IndexOf("Read", StringComparison.Ordinal), []), stop);
            Check(definition.Definition?.Path == libraryFile, "Remembered projects do not see each other.");
            var early = await second.RequestAsync(Asked(LanguageOperation.Analyze, appFile, 0, []) with { TakesDraft = true }, stop);
            Check(early is { IsDraft: true, Colors.Length: > 0, Problems.Length: 0 }, "The first colors waited until everything was compiled.");
            var whole = await second.RequestAsync(Asked(LanguageOperation.Analyze, appFile, 0, []), stop);
            Check(!whole.IsDraft && whole.Colors.SequenceEqual(early.Colors), "The colors of the draft are others than the real ones.");
            while ((await second.RequestAsync(Asked(LanguageOperation.Analyze, appFile, 0, []) with { TakesDraft = true }, stop)).IsDraft) await Task.Delay(50, stop);
            Check((await second.RequestAsync(Asked(LanguageOperation.Refresh, null, 0, []), stop)).IsUnchanged, "The projects are remembered as others than they are.");
        }

        Console.WriteLine("PASS remembered projects");

        LanguageRequest Asked(LanguageOperation operation, string? path, int position, DocumentSnapshot[] documents) =>
            new(ToolingProtocol.Version, 0, operation, solution, "Debug", null, path, position, documents);

        async Task<LanguageReply> Request(LanguageOperation operation, string? path, int position, DocumentSnapshot[] documents)
        {
            var result = await host.RequestAsync(Asked(operation, path, position, documents), stop);
            if (result.Error is { } error) throw new InvalidOperationException(error);
            return result;
        }
    }

    public static async Task CheckWorkspaceAsync(string service, string logger, string target, CancellationToken stop)
    {
        target = Path.GetFullPath(target);
        var workspace = Path.GetDirectoryName(target)!;
        await using var targetHost = new LanguageHost(service, workspace, Console.Error.WriteLine);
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
                    logger, (line, _) => output.Enqueue(line), static _ => { }, stop);
            }
            finally
            {
                Environment.SetEnvironmentVariable("NuGetAudit", previousAuditSetting);
            }
            Check(status == 0, "The project with Fluxion.props did not build. " + string.Join(Environment.NewLine, output));
            await using var fluxionHost = new LanguageHost(service, fluxion.FullName, Console.Error.WriteLine);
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

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
