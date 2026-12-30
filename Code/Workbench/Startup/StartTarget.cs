// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Globalization;
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Tooling.Contracts;

namespace Fluxion.Code.Workbench.Startup;

/// <summary>What the program is asked to open.</summary>
/// <param name="Folder">The workspace.</param>
/// <param name="Project">Its solution or project, or null where the folder is to tell.</param>
/// <param name="Place">A file, and where in it. Without a line it is opened where it was.</param>
public sealed record StartTarget(string? Folder, string? Project, SourceLocation? Place)
{
    private const char Separator = ':';

    /// <param name="path">A folder, a solution, a project or a file.</param>
    /// <param name="place">A file, with a line and a column after colons where there are any.</param>
    /// <returns>Null where neither is given.</returns>
    public static StartTarget? Of(string? path, string? place)
    {
        var location = place is null ? null : PlaceOf(place);
        if (path is null) return location is null ? null : Around(location);
        path = Path.GetFullPath(path);
        if (Directory.Exists(path)) return new StartTarget(path, null, location);
        return ProjectTarget.IsSupported(path) ? new StartTarget(Path.GetDirectoryName(path), path, location) : Around(location ?? new SourceLocation(path, 0, 0));
    }

    private static SourceLocation PlaceOf(string text)
    {
        // The colon of a drive has no number after it.
        var numbers = new Stack<int>();
        while (numbers.Count < 2 && text.LastIndexOf(Separator) is > 0 and var at && int.TryParse(text.AsSpan(at + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            numbers.Push(number);
            text = text[..at];
        }

        var path = Path.GetFullPath(text);
        return numbers.TryPop(out var line) && line > 0 ? new SourceLocation(path, line, Math.Max(1, numbers.TryPop(out var column) ? column : 1)) : new SourceLocation(path, 0, 0);
    }

    /// <summary>A file with the solution above it, or with its own folder where there is none in its repository.</summary>
    private static StartTarget Around(SourceLocation place)
    {
        if (!File.Exists(place.Path)) return new StartTarget(null, null, place);
        var beside = Path.GetDirectoryName(place.Path);
        try
        {
            for (var folder = beside; folder is not null; folder = Path.GetDirectoryName(folder))
            {

                string[] solutions = [.. Directory.EnumerateFiles(folder).Where(ProjectTarget.IsWholeSolution)];
                if (solutions.Length > 0) return new StartTarget(folder, solutions.Length == 1 ? solutions[0] : null, place);
                if (Path.Exists(Path.Combine(folder, ".git"))) break;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // What is above cannot be looked at: the file is opened all the same.
        }

        return new StartTarget(beside, null, place);
    }
}
