// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics;

namespace Fluxion.Code.Tooling.Host.Projects;

internal sealed record Evaluation(ProjectDescription[] Projects, string[] Messages);

/// <summary>Has MSBuild say how each project of a target is compiled, as many projects at once as there are processors.</summary>
internal static class ProjectEvaluator
{
    private const string Target = "FluxionCodeDescribe";
    private const int MostMessages = 100;
    private const string AnswersPrefix = "fluxion-code-projects-";
    /// <summary>No evaluation takes so long that its folder is still in use then.</summary>
    private static readonly TimeSpan LongestUse = TimeSpan.FromDays(1);

    public static async Task<Evaluation> EvaluateAsync(string target, string configuration, bool isAwaited, CancellationToken stop)
    {
        DeleteLeftBehind();
        var answers = Directory.CreateTempSubdirectory(AnswersPrefix);
        try
        {
            var messages = await RunAsync(target, configuration, answers.FullName, isAwaited, stop).ConfigureAwait(false);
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

    private static async Task<string[]> RunAsync(string target, string configuration, string answers, bool isAwaited, CancellationToken stop)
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
            $"-property:Configuration={configuration}", $"-property:FluxionCodeAnswers={answers}",
            $"-property:CustomAfterMicrosoftCommonTargets={Path.Combine(own, "Describe.targets")}",
            $"-property:CustomAfterMicrosoftCommonCrossTargetingTargets={Path.Combine(own, "DescribeFrameworks.targets")}",
            // What tells the targets that nobody is building: they compile nothing and go on past what is missing.
            "-property:DesignTimeBuild=true", "-property:BuildProjectReferences=false", "-property:BuildingProject=false",
            "-property:ProvideCommandLineArgs=true", "-property:SkipCompilerExecution=true", "-property:ContinueOnError=ErrorAndContinue",
            // The compile step is skipped where its output is new enough; no output is.
            "-property:NonExistentFile=__None__/__None__",
        ]) start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new IOException("Could not start MSBuild.");
        // Its many processes take what is left over where somebody works with the projects as they were.
        try { if (!isAwaited) process.PriorityClass = ProcessPriorityClass.BelowNormal; }
        catch (InvalidOperationException) { }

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
            values["kind"].FirstOrDefault() ?? string.Empty, [.. values["output"]], [.. values["reference"].Order(StringComparer.OrdinalIgnoreCase)], [.. values["argument"]]);
    }
}
