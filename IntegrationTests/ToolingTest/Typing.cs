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
        Write("Generator/Maker.cs", $$$"""
            using Microsoft.CodeAnalysis;
            [Generator(LanguageNames.CSharp)]
            public sealed class Maker : IIncrementalGenerator
            {
                public void Initialize(IncrementalGeneratorInitializationContext context) => context.RegisterSourceOutput(context.CompilationProvider, static (output, compilation) =>
                {
                    for (; File.Exists(@"{{{hold}}}"); Thread.Sleep(10)) output.CancellationToken.ThrowIfCancellationRequested();
                    foreach (var thing in compilation.GetSymbolsWithName(static name => name.StartsWith("Thing"), SymbolFilter.Type).Select(static type => type.Name).Distinct())
                        output.AddSource($"{thing}.g.cs", $"public static partial class Made {{ public static int {thing}(int number) => number; }}");
                });
            }
            """);
        Write("App/App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><ProjectReference Include="../Generator/Generator.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" /></ItemGroup>
            </Project>
            """);
        var file = Write("App/Things.cs", Before + Asking + After);
        var output = new ConcurrentQueue<string>();
        var sdk = await DotnetToolchain.ResolveAsync(folder.FullName, stop);
        await using var host = new LanguageHost(service, folder.FullName, Console.Error.WriteLine);
        var revision = 0L;

        // As a solution is that was only just fetched: the generator is there after the first build.
        await BuildAsync(BuildOperation.Restore);
        Check((await Ask(LanguageOperation.Open, Before, stop)).Projects.Length == 2, "A solution whose generator is not built does not load.");
        Check((await Ask(LanguageOperation.Analyze, Before, stop)).Problems.Any(problem => problem.Severity == ProblemSeverity.Error), "What was never generated is known.");
        await BuildAsync(BuildOperation.Build);
        await Ask(LanguageOperation.Refresh, Before, stop);
        Check((await Ask(LanguageOperation.Analyze, Before, stop)).Problems.Length == 0, "The generator is not used once it is built.");
        Console.WriteLine("PASS a solution loads before its source generator is built, and uses it from then on");

        while ((await Ask(LanguageOperation.Analyze, Before, stop, request => request with { TakesDraft = true })).IsDraft) await Task.Delay(50, stop);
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

        async Task BuildAsync(BuildOperation operation)
        {
            var status = await DotnetBuild.RunAsync(sdk, new BuildRequest(operation, solution, "Debug", null), logger, (line, _) => output.Enqueue(line), _ => { }, stop);
            Check(status == 0, $"{operation} failed. " + string.Join(Environment.NewLine, output));
        }

        async Task<string[]> MadeAsync(string before, CancellationToken token) =>
            [.. ((await Ask(LanguageOperation.Complete, before, token)).Completion?.Items ?? []).Select(item => item.Label).Where(label => label.StartsWith("Thing", StringComparison.Ordinal)).Order(StringComparer.Ordinal)];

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
