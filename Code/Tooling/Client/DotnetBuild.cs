// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics;
using System.Text.Json;
using Fluxion.Code.Tooling.Contracts;

namespace Fluxion.Code.Tooling.Client;

/// <param name="Profile">The launch profile to run with, or null for the project's first one.</param>
public sealed record BuildRequest(BuildOperation Operation, string Target, string Configuration, string? Framework, string? Profile = null);

public static class DotnetBuild
{
    private const string Logger = "Fluxion.Code.Tooling.BuildLogger.DiagnosticLogger";
    private static readonly TimeSpan StopPatience = TimeSpan.FromSeconds(3);

    public static async Task<int> RunAsync(DotnetToolchain toolchain, BuildRequest request, string loggerPath,
        Action<string, bool> output, Action<CodeProblem> problem, CancellationToken token)
    {
        if (request.Operation is BuildOperation.Test or BuildOperation.Run)
        {
            var result = await ExecuteAsync(toolchain, request with { Operation = BuildOperation.Build }, loggerPath,
                output, problem, token).ConfigureAwait(false);
            if (result != 0) return result;
        }
        return await ExecuteAsync(toolchain, request, loggerPath, output, problem, token).ConfigureAwait(false);
    }

    private static async Task<int> ExecuteAsync(DotnetToolchain toolchain, BuildRequest request, string loggerPath,
        Action<string, bool> output, Action<CodeProblem> problem, CancellationToken token)
    {
        var directory = Path.GetDirectoryName(request.Target)!;
        var args = Arguments(request, loggerPath, toolchain.WorkspaceDirectory);
        token.ThrowIfCancellationRequested();
        var start = DotnetToolchain.CreateProcess(toolchain.Executable, toolchain.WorkspaceDirectory, args);
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        using var process = Process.Start(start)
            ?? throw new IOException("Could not start dotnet.");
        using var cancellation = token.Register(() => DotnetToolchain.Stop(process));
        var stdout = DotnetToolchain.ReadLines(process.StandardOutput, line => Take(line, false));
        var stderr = DotnetToolchain.ReadLines(process.StandardError, line => Take(line, true));
        var ending = Task.WhenAll(process.WaitForExitAsync(CancellationToken.None), stdout, stderr);
        try
        {
            await ending.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // A program it left behind may hold its output open: that is not waited for without end.
            await Task.WhenAny(ending, Task.Delay(StopPatience, CancellationToken.None)).ConfigureAwait(false);
            throw;
        }

        return process.ExitCode;

        bool Take(string line, bool isError)
        {
            if (!BuildDiagnosticWire.TryRead(line, out var item))
            {
                output(line, isError);
                return true;
            }

            var location = item.Line <= 0 || item.File.Length == 0 ? null : new SourceLocation(
                Path.GetFullPath(item.File, item.Project.Length > 0 ? Path.GetDirectoryName(Path.GetFullPath(item.Project, directory))! : directory),
                item.Line, item.Column);
            problem(new CodeProblem(item.Error ? ProblemSeverity.Error : ProblemSeverity.Warning,
                item.Code, item.Message, location, item.Project));
            return true;
        }
    }

    private static List<string> Arguments(BuildRequest request, string loggerPath, string workspace)
    {
        var operation = request.Operation;
        var configuration = SolutionConfiguration.NameOf(request.Configuration);
        var isProject = ProjectTarget.IsProject(request.Target);
        string[] platform = SolutionConfiguration.PlatformOf(request.Configuration, isProject) is { } named ? [$"-property:Platform={named}"] : [];
        if (operation == BuildOperation.Run)
        {
            List<string> run = ["run", "--project", request.Target, "--configuration", configuration, "--no-build", .. platform];
            if (request.Framework is { Length: > 0 } framework) run.AddRange(["--framework", framework]);
            if (request.Profile is { } profile) run.AddRange(["--launch-profile", profile]);
            return run;
        }
        if (operation == BuildOperation.Test)
        {
            var test = new List<string> { "test" };
            if (UsesTestingPlatform(workspace))
                test.Add(isProject ? "--project" : "--solution");
            test.AddRange([request.Target, "--configuration", configuration, "--no-build", .. platform]);
            if (request.Framework is { Length: > 0 } framework) test.AddRange(["--framework", framework]);
            return test;
        }

        List<string> args = ["msbuild", request.Target, "-nologo", "-verbosity:minimal", "-nodeReuse:false",
            $"-property:Configuration={configuration}", .. platform, $"-logger:{Logger},{loggerPath}"];
        if (request.Framework is { Length: > 0 } targetFramework) args.Add($"-property:TargetFramework={targetFramework}");
        switch (operation)
        {
            case BuildOperation.Restore: args.Add("-target:Restore"); break;
            case BuildOperation.Build: args.Add("-restore"); break;
            case BuildOperation.Rebuild: args.AddRange(["-restore", "-target:Rebuild"]); break;
            case BuildOperation.Clean: args.Add("-target:Clean"); break;
            default: throw new ArgumentOutOfRangeException(nameof(request));
        }
        return args;
    }

    private static bool UsesTestingPlatform(string workspace)
    {
        for (var directory = new DirectoryInfo(workspace); directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "global.json");
            if (!File.Exists(path)) continue;
            using var json = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
            return json.RootElement.TryGetProperty("test", out var test) && test.TryGetProperty("runner", out var runner) &&
                runner.ValueEquals("Microsoft.Testing.Platform");
        }
        return false;
    }
}
