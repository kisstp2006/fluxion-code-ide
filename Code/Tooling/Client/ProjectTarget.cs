// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.Tooling.Client;

/// <summary>Which files are opened as a whole: solutions, filters of them, and projects.</summary>
public static class ProjectTarget
{
    private static readonly string[] Solutions = [".slnx", ".sln", ".slnf"];
    private const string Project = ".csproj";

    public static bool IsSolution(string path) => Solutions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
    /// <summary>Whether it is one itself, and not a filter that shows a part of one.</summary>
    public static bool IsWholeSolution(string path) => IsSolution(path) && !Path.GetExtension(path.AsSpan()).Equals(".slnf", StringComparison.OrdinalIgnoreCase);
    public static bool IsProject(string path) => Path.GetExtension(path.AsSpan()).Equals(Project, StringComparison.OrdinalIgnoreCase);
    public static bool IsSupported(string path) => IsSolution(path) || IsProject(path);

    /// <summary>What a folder can be opened with: its solutions, or its projects where it has none.</summary>
    public static string[] FindIn(string folder)
    {
        var files = Directory.EnumerateFiles(folder).Where(IsSupported).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        string[] solutions = [.. files.Where(IsSolution)];
        return solutions.Length > 0 ? solutions : files;
    }

    /// <summary>Whether a file says what a project is made of, by itself or with others.</summary>
    public static bool IsPartOfOne(string path) => IsSupported(path) ||
        Path.GetExtension(path).ToLowerInvariant() is ".props" or ".targets" or ".editorconfig" or ".globalconfig" ||
        Path.GetFileName(path).Equals("global.json", StringComparison.OrdinalIgnoreCase);
}
