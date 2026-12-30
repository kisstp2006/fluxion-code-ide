// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Collections.Concurrent;
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Tooling.Contracts;

/// <summary>What is asked while typing, in a project whose source generator takes its time.</summary>
internal static class Typing
{
    /// <summary>Far longer than any answer takes, and shorter than the generator is held.</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(30);
    private const string Before = "class ThingOne { }\n", Asking = "class Asking { static int Ask() => Made.", After = "ThingOne(1); }\n";

    public static async Task CheckAsync(string service, string logger, DirectoryInfo folder, CancellationToken stop)
    {
        var hold = Path.Combine(folder.FullName, "hold");
        var solution = Write("Example.slnx", "<Solution><Project Path=\"Generator/Generator.csproj\" /><Project Path=\"App/App.csproj\" /></Solution>");
        Write("Generator/Generator.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
              <ItemGroup><Reference Include="$(MSBuildToolsPath)/Roslyn/bincore/Microsoft.CodeAnalysis.dll" Private="false" /></ItemGroup>
            </Project>
            """);
        // A file for each type whose name begins with "Thing". It waits as long as the other file is there.
        var maker = $$$"""
            using Microsoft.CodeAnalysis;
            [Generator(LanguageNames.CSharp)]
            public sealed class Maker : IIncrementalGenerator
            {
                public void Initialize(IncrementalGeneratorInitializationContext context)
                {
                    context.RegisterSourceOutput(context.CompilationProvider, static (output, compilation) =>
                    {
                        for (; File.Exists(@"{{{hold}}}"); Thread.Sleep(10)) output.CancellationToken.ThrowIfCancellationRequested();
                        foreach (var thing in compilation.GetSymbolsWithName(static name => name.StartsWith("Thing"), SymbolFilter.Type).Select(static type => type.Name).Distinct())
                            output.AddSource($"{thing}.g.cs", $"public static partial class Made {{ public static int {thing}(int number) => number; }}");
                    });
                    context.RegisterSourceOutput(context.AdditionalTextsProvider.Select(static (file, _) => file.GetText().ToString().Trim()), static (output, thing) =>
                        output.AddSource($"{thing}.asset.g.cs", $"public static partial class Made {{ public static int {thing}; }}"));
                }
            }
            """;
        Write("Generator/Maker.cs", maker);
        Write("App/App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="../Generator/Generator.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
                <Reference Include="Outside" HintPath="../Outside/bin/Debug/net10.0/Outside.dll" />
                <AdditionalFiles Include="../Assets/**/*.uid" />
              </ItemGroup>
              <Target Name="NoteCompile" AfterTargets="CoreCompile" Condition="'$(BuildingInsideVisualStudio)' != 'true'"><WriteLinesToFile File="compiled.txt" Lines="$(Configuration)" /></Target>
            </Project>
            """);
        var file = Write("App/Things.cs", Before + Asking + After);
        var output = new ConcurrentQueue<string>();
        var sdk = await DotnetToolchain.ResolveAsync(folder.FullName, stop);
        await using var host = new LanguageHost(service, folder.FullName, Console.Error.WriteLine);
        var revision = 0L;

        // A library that is not of the solution, but built on this computer all the same.
        Write("Outside/Outside.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");
        Write("Outside/Tool.cs", "public static class Tool { public static int ThingOld() => 1; }");
        await BuildAsync(BuildOperation.Build, "Outside/Outside.csproj");

        // As a solution is that was only just fetched: the generator is there after the first build.
        await BuildAsync(BuildOperation.Restore);
        var opened = await Ask(LanguageOperation.Open, Before, stop);
        Check(opened.Projects.Length == 2, "A solution whose generator is not built does not load.");
        Check(opened.Unbuilt.SequenceEqual(["Generator"]), $"What is to be built first is {string.Join(", ", opened.Unbuilt)}.");
        Check(!File.Exists(Path.Combine(folder.FullName, "App", "compiled.txt")), "What a project notes of its last compile was written though nothing was compiled.");
        Check((await Ask(LanguageOperation.Analyze, Before, stop)).Problems.Any(problem => problem.Severity == ProblemSeverity.Error), "What was never generated is known.");
        await BuildAsync(BuildOperation.Build);
        Check((await Ask(LanguageOperation.Refresh, Before, stop)).Unbuilt.Length == 0, "What is built is still missing.");
        Check((await Ask(LanguageOperation.Analyze, Before, stop)).Problems.Length == 0, "The generator is not used once it is built.");
        Console.WriteLine("PASS a solution loads before its source generator is built, and uses it from then on");

        await CompileAsync();
        Check((await Ask(LanguageOperation.Analyze, Before, stop)).Problems.Length == 0, "What is generated is not known.");

        // The generator runs again for the changed text, and does not come to an end.
        await File.WriteAllTextAsync(hold, string.Empty, stop);
        using (var held = CancellationTokenSource.CreateLinkedTokenSource(stop))
        {
            var analysis = Ask(LanguageOperation.Analyze, "class Another { }\n" + Before, held.Token);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            limit.CancelAfter(Longest);
            var text = "class Another { }\nclass More { }\n" + Before;
            try
            {
                Check((await MadeAsync(text, limit.Token)).SequenceEqual(["ThingOne"]), "What was generated is not offered while typing.");
                var call = (await Ask(LanguageOperation.Signature, text, limit.Token, request => request with { Position = request.Position + "ThingOne(".Length })).Call;
                Check(call is { Signatures: [{ Parameters: ["int number"] }] }, "The parameters of what was generated are not told while typing.");
                var hover = (await Ask(LanguageOperation.Inspect, text, limit.Token, request => request with { Position = request.Position + 1 })).Detail;
                Check(hover?.Contains("ThingOne", StringComparison.Ordinal) == true, "What was generated is not told of while typing.");
            }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested)
            {
                Check(false, "What is asked while typing waits for the source generators.");
            }

            Check(!analysis.IsCompleted, "The generator was not held.");
            File.Delete(hold);
            await analysis;
        }

        // Once it is through, what it made of the new text is offered, and nothing else.
        await Ask(LanguageOperation.Analyze, "class ThingTwo { }\n" + Before, stop);
        Check((await MadeAsync("class ThingTwo { }\n" + Before, stop)).SequenceEqual(["ThingOne", "ThingTwo"]), "What is generated anew is not offered.");
        await Ask(LanguageOperation.Analyze, "class ThingThree { }\n" + Before, stop);
        Check((await MadeAsync("class ThingThree { }\n" + Before, stop)).SequenceEqual(["ThingOne", "ThingThree"]), "What is not generated any more is still offered.");
        Console.WriteLine("PASS completion, parameters and hover do not wait for source generators, and follow them");

        // A file that is not code, and that code is made of.
        var asset = Write("Assets/one.uid", "ThingAsset");
        await Ask(LanguageOperation.Refresh, Before, stop);
        await CompileAsync();
        Check((await MadeAsync(Before, stop)).SequenceEqual(["ThingAsset", "ThingOne"]), "What is generated of a new file is not offered.");
        File.WriteAllText(asset, "ThingOther");
        await RereadAsync(asset);
        Check((await MadeAsync(Before, stop)).SequenceEqual(["ThingOne", "ThingOther"]), "What is generated of a changed file is not offered.");
        // Nobody has to wait for the projects to be evaluated: a new file belongs where those of its kind do, until then.
        var (second, stray) = (Write("Assets/deep/two.uid", "ThingSecond"), Write("Elsewhere/three.uid", "ThingStray"));
        await RereadAsync(second);
        Check((await MadeAsync(Before, stop)).SequenceEqual(["ThingOne", "ThingOther", "ThingSecond"]), "What is generated of a new file waits for the projects.");
        File.Delete(second);
        await RereadAsync(second, stray);
        Check(!(await MadeAsync(Before, stop)).Contains("ThingSecond"), "What was generated of a deleted file waits for the projects.");
        await Ask(LanguageOperation.Refresh, Before, stop);
        await CompileAsync();
        Check((await MadeAsync(Before, stop)).SequenceEqual(["ThingOne", "ThingOther"]), "A file that belongs to no project is still taken for one.");
        File.Delete(asset);
        await Ask(LanguageOperation.Refresh, Before, stop);
        await CompileAsync();
        Check((await MadeAsync(Before, stop)).SequenceEqual(["ThingOne"]), "What was generated of a deleted file is still offered.");
        Console.WriteLine("PASS what is generated of files that are not code follows them");

        // Who writes a generator builds it again and again, with the solution open.
        foreach (var name in (string[])["Again", "OnceMore"])
        {
            Write("Generator/Maker.cs", maker.Replace("public static int {thing}(", $"public static int {{thing}}{name}(", StringComparison.Ordinal));
            await BuildAsync(BuildOperation.Build, "Generator/Generator.csproj");
            await Ask(LanguageOperation.Refresh, Before, stop);
            await CompileAsync();
            var made = await MadeAsync(Before, stop);
            Check(made.SequenceEqual([$"ThingOne{name}"]), $"A generator that was built anew is not used: {string.Join(", ", made)}.");
        }

        Check((await MadeAsync("class Uses { static int Use() => Tool.; }\n", stop, "Tool.")).SequenceEqual(["ThingOld"]), "A library beside the solution is not known.");
        Write("Outside/Tool.cs", "public static class Tool { public static int ThingNew() => 1; }");
        await BuildAsync(BuildOperation.Build, "Outside/Outside.csproj");
        await Ask(LanguageOperation.Refresh, Before, stop);
        Check((await MadeAsync("class Uses { static int Use() => Tool.; }\n", stop, "Tool.")).SequenceEqual(["ThingNew"]), "A library that was built anew is not read again.");
        Console.WriteLine("PASS source generators and libraries are built while they are in use, and the newer ones are used from then on");

        async Task RereadAsync(params string[] files)
        {
            await Ask(LanguageOperation.Reread, Before, stop, request => request with { Files = files });
            await Ask(LanguageOperation.Analyze, Before, stop);
        }

        // Until then what is asked is answered without what is generated.
        async Task CompileAsync()
        {
            while ((await Ask(LanguageOperation.Analyze, Before, stop, request => request with { TakesDraft = true })).IsDraft) await Task.Delay(50, stop);
        }

        async Task BuildAsync(BuildOperation operation, string? project = null)
        {
            var target = project is null ? solution : Path.GetFullPath(project, folder.FullName);
            var status = await DotnetBuild.RunAsync(sdk, new BuildRequest(operation, target, "Debug", null), logger, (line, _) => output.Enqueue(line), _ => { }, stop);
            Check(status == 0, $"{operation} failed. " + string.Join(Environment.NewLine, output));
        }

        async Task<string[]> MadeAsync(string before, CancellationToken token, string? at = null) =>
            [.. ((await Ask(LanguageOperation.Complete, before, token, request => at is null ? request : request with { Position = before.IndexOf(at, StringComparison.Ordinal) + at.Length })).Completion?.Items ?? [])
                .Select(item => item.Label).Where(label => label.StartsWith("Thing", StringComparison.Ordinal)).Order(StringComparer.Ordinal)];

        // Asked where the generated class is named, in another text each time.
        async Task<LanguageReply> Ask(LanguageOperation operation, string before, CancellationToken token, Func<LanguageRequest, LanguageRequest>? change = null)
        {
            var request = new LanguageRequest(ToolingProtocol.Version, 0, operation, solution, "Debug", null, file, (before + Asking).Length, [new DocumentSnapshot(file, ++revision, before + Asking + After)]);
            var reply = await host.RequestAsync(change?.Invoke(request) ?? request, token);
            return reply.Error is { } error ? throw new InvalidOperationException(error) : reply;
        }

        string Write(string name, string text)
        {
            var path = Path.GetFullPath(name, folder.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return path;
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
