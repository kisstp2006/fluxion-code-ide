// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text.Json;
using Fluxion.Code.Tooling.Contracts;
using Microsoft.VisualStudio.SolutionPersistence.Model;
using Microsoft.VisualStudio.SolutionPersistence.Serializer;

namespace Fluxion.Code.Tooling.Host.Projects;

/// <summary>Reads solutions of both formats and filters of them. A project by itself is a solution of one.</summary>
internal static class SolutionReader
{
    private const string FilterExtension = ".slnf";
    private static readonly JsonDocumentOptions Lenient = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    public static async Task<SolutionInfo> ReadAsync(string path, CancellationToken stop)
    {
        if (Path.GetExtension(path).Equals(FilterExtension, StringComparison.OrdinalIgnoreCase)) return await ReadFilterAsync(path, stop).ConfigureAwait(false);
        if (SolutionSerializers.GetSerializerByMoniker(path) is not { } format)
            return new SolutionInfo(path, [], [new SolutionProject(Path.GetFileNameWithoutExtension(path), path, string.Empty)], [], []);

        var solution = await format.OpenAsync(path, stop).ConfigureAwait(false);
        var root = Path.GetDirectoryName(path)!;
        return new SolutionInfo(path, [.. solution.SolutionFolders.Select(folder => new SolutionFolder(NameOf(folder), [.. folder.Files?.Select(PathOf) ?? []]))],
            [.. solution.SolutionProjects.Select(project => new SolutionProject(project.ActualDisplayName, PathOf(project.FilePath), NameOf(project.Parent)))],
            [.. solution.BuildTypes], [.. solution.Platforms]);

        string PathOf(string named) => Path.GetFullPath(named, root);

        // They are written with a slash at both ends.
        static string NameOf(SolutionFolderModel? folder) => folder?.Path.Trim('/') ?? string.Empty;
    }

    private static async Task<SolutionInfo> ReadFilterAsync(string path, CancellationToken stop)
    {
        using var filter = JsonDocument.Parse(await File.ReadAllTextAsync(path, stop).ConfigureAwait(false), Lenient);
        var part = filter.RootElement.GetProperty("solution");
        var whole = Path.GetFullPath(part.GetProperty("path").GetString()!, Path.GetDirectoryName(path)!);
        // The projects are named from the solution's folder, and not from the filter's.
        var named = part.GetProperty("projects").EnumerateArray().Select(project => Path.GetFullPath(project.GetString()!, Path.GetDirectoryName(whole)!)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var solution = await ReadAsync(whole, stop).ConfigureAwait(false);
        var projects = solution.Projects.Where(project => named.Contains(project.Path)).ToArray();
        return solution with { Projects = projects, Folders = [.. solution.Folders.Where(folder => projects.Any(project => $"{project.Folder}/".StartsWith($"{folder.Path}/", StringComparison.Ordinal)))] };
    }
}
