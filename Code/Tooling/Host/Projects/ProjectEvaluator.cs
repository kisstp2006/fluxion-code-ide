// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics;
using Fluxion.Code.Tooling.Contracts;

namespace Fluxion.Code.Tooling.Host.Projects;

internal sealed record Evaluation(ProjectDescription[] Projects, string[] Messages);

/// <summary>Has MSBuild say how each project of a target is compiled, as many projects at once as there are processors.</summary>
internal static class ProjectEvaluator
{
    private const string Target = "FluxionCodeDescribe";
    private const int MostMessages = 100;
    /// <summary>A project may have a folder of any size beside its code, and is described in one message with the others.</summary>
    private const int MostFiles = 5_000;
    private const char Between = '|';
    private const string AnswersPrefix = "fluxion-code-projects-";
    /// <summary>
    /// One process with a thread for each processor. Without it MSBuild starts a process for each, and all of them compile
    /// the same code before they begin, which takes most of the time.
    /// </summary>
    private const string InOneProcess = "-multithreaded";
    /// <summary>No evaluation takes so long that its folder is still in use then.</summary>
    private static readonly TimeSpan LongestUse = TimeSpan.FromDays(1);
    /// <summary>Whether the SDK can do it in one process. An older one cannot, and says so by answering nothing.</summary>
    private static volatile bool _runsInOneProcess = true;

    public static async Task<Evaluation> EvaluateAsync(string target, string configuration, CancellationToken stop)
    {
        DeleteLeftBehind();
        var answers = Directory.CreateTempSubdirectory(AnswersPrefix);
        try
        {
            var messages = await RunAsync(target, configuration, answers.FullName, _runsInOneProcess, stop).ConfigureAwait(false);
            if (_runsInOneProcess && !answers.EnumerateFiles().Any())
            {
                messages = await RunAsync(target, configuration, answers.FullName, false, stop).ConfigureAwait(false);
                _runsInOneProcess = !answers.EnumerateFiles().Any();
            }

            var projects = answers.EnumerateFiles().Select(file => Read(File.ReadAllLines(file.FullName)))
                // A project that others refer to may have answered more than once.
                .DistinctBy(project => project.Key)
                .OrderBy(project => project.Path, StringComparer.OrdinalIgnoreCase).ThenBy(project => project.Framework, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (projects.Length == 0 && messages.Length > 0) throw new InvalidOperationException(messages[0]);
            return new Evaluation(projects, messages);
        }
        finally
        {
            answers.Delete(recursive: true);
        }
    }

    /// <summary>A host that is stopped in the middle leaves its answers.</summary>
    private static void DeleteLeftBehind()
    {
        foreach (var folder in new DirectoryInfo(Path.GetTempPath()).EnumerateDirectories(AnswersPrefix + "*"))
        {
            if (DateTime.UtcNow - folder.LastWriteTimeUtc < LongestUse) continue;
            try { folder.Delete(recursive: true); }
            catch (Exception failed) when (failed is IOException or UnauthorizedAccessException)
            {
                // Another host may be at it. The next evaluation tries again.
            }
        }
    }

    private static async Task<string[]> RunAsync(string target, string configuration, string answers, bool inOneProcess, CancellationToken stop)
    {
        var own = Path.Combine(AppContext.BaseDirectory, "Projects");
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            WorkingDirectory = Path.GetDirectoryName(target), UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var argument in (string[])
        [
            "msbuild", target, "-nologo", "-verbosity:quiet", "-maxCpuCount", "-nodeReuse:false", $"-target:{Target}",
            $"-property:Configuration={SolutionConfiguration.NameOf(configuration)}", $"-property:FluxionCodeAnswers={answers}",
            $"-property:CustomAfterMicrosoftCommonTargets={Path.Combine(own, "Describe.targets")}",
            $"-property:CustomAfterMicrosoftCommonCrossTargetingTargets={Path.Combine(own, "DescribeFrameworks.targets")}",
            // What tells the targets that nobody is building: they compile nothing and go on past what is missing.
            "-property:DesignTimeBuild=true", "-property:BuildProjectReferences=false", "-property:BuildingProject=false",
            "-property:ProvideCommandLineArgs=true", "-property:SkipCompilerExecution=true", "-property:ContinueOnError=ErrorAndContinue",
            // The compile step is skipped where its output is new enough; no output is.
            "-property:NonExistentFile=__None__/__None__",
        ]) start.ArgumentList.Add(argument);
        if (inOneProcess) start.ArgumentList.Add(InOneProcess);
        var isProject = Path.GetExtension(target).Equals(".csproj", StringComparison.OrdinalIgnoreCase);
        if (SolutionConfiguration.PlatformOf(configuration, isProject) is { } platform) start.ArgumentList.Add($"-property:Platform={platform}");

        using var process = Process.Start(start) ?? throw new IOException("Could not start MSBuild.");
        process.StandardInput.Close();
        using var cancellation = stop.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        });
        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        var said = await output.ConfigureAwait(false) + await errors.ConfigureAwait(false);
        stop.ThrowIfCancellationRequested();
        return [.. said.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct().Take(MostMessages)];
    }

    private static ProjectDescription Read(string[] lines)
    {
        var values = lines.Select(line => line.Split('=', 2)).Where(parts => parts.Length == 2 && parts[1].Length > 0)
            .ToLookup(parts => parts[0], parts => parts[1]);
        return new ProjectDescription(values["path"].First(), values["name"].First(), values["framework"].FirstOrDefault() ?? string.Empty,
            values["kind"].FirstOrDefault() ?? string.Empty, [.. values["output"]], [.. values["reference"].Order(StringComparer.OrdinalIgnoreCase)], [.. values["argument"]],
            PackagesOf(values), [.. values["shared"].Distinct(StringComparer.OrdinalIgnoreCase)], [.. values["direct"].Distinct(StringComparer.OrdinalIgnoreCase)], FilesOf(values))
        {
            IsTest = bool.TrueString.Equals(values["test"].FirstOrDefault(), StringComparison.OrdinalIgnoreCase),
            Assets = values["assets"].FirstOrDefault(), Namespace = values["namespace"].FirstOrDefault() ?? string.Empty, CentralVersions = values["central"].FirstOrDefault(),
        };
    }

    private static PackageInfo[] PackagesOf(ILookup<string, string> values)
    {
        var central = values["version"].Select(line => line.Split(Between)).DistinctBy(parts => parts[0], StringComparer.OrdinalIgnoreCase)
            .ToDictionary(parts => parts[0], parts => parts[1], StringComparer.OrdinalIgnoreCase);
        return [.. values["package"].Select(line => line.Split(Between))
            // The name, the version that goes over the central one, the version, and whether the SDK put it there.
            .Select(parts => new PackageInfo(parts[0], parts[1].Length > 0 ? parts[1] : parts[2].Length > 0 ? parts[2] : central.GetValueOrDefault(parts[0])) { IsFromSdk = parts[3].Equals(bool.TrueString, StringComparison.OrdinalIgnoreCase) })
            // What a file says goes over what the SDK says.
            .OrderBy(package => package.Name, StringComparer.OrdinalIgnoreCase).ThenBy(package => package.IsFromSdk).DistinctBy(package => package.Name, StringComparer.OrdinalIgnoreCase)];
    }

    private static ProjectFile[] FilesOf(ILookup<string, string> values)
    {
        var folder = Path.GetDirectoryName(values["path"].First())!;
        // A compiled file is known by the compiler's arguments already, unless there is more to say of it.
        return [.. values["file"].Select(FileOf).Concat(values["compiled"].Select(FileOf).Where(file => file.Link is not null || file.Under is not null))
            .DistinctBy(file => file.Path, StringComparer.OrdinalIgnoreCase).OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase).Take(MostFiles)];

        ProjectFile FileOf(string line)
        {
            var parts = line.Split(Between);
            var path = Path.GetRelativePath(folder, parts[0]);
            return new ProjectFile(path.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ? parts[0] : path, Written(parts[1]), Written(parts[2]));
        }

        // A project may write its paths with either slash.
        static string? Written(string path) => path.Length > 0 ? path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar) : null;
    }
}
