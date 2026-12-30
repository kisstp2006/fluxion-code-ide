// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Fluxion.Code.Workbench.Workspace;

/// <summary>What can be told of a project of the Fluxion engine by its files, and the start of the editor for it.</summary>
public static class FluxionProject
{
    /// <summary>The file at the root of each project.</summary>
    public const string FileName = "project.fluxion";
    private const string SceneExtension = ".scene", SceneFolder = "scenes", JsonExtension = ".json", SceneOption = "--scene";
    private const string SignStart = "fluxion-play-";
    private const int SignBytes = 8;

    /// <summary>The folder of the project that a folder belongs to, or null.</summary>
    public static string? Around(string folder)
    {
        for (var at = folder; at is not null; at = Path.GetDirectoryName(at))
            if (File.Exists(Path.Combine(at, FileName))) return at;
        return null;
    }

    /// <summary>How the engine calls a scene of a project, or null for a file that is none. In a folder of scenes it may be plain JSON.</summary>
    public static string? SceneIn(string project, string path)
    {
        var parts = Path.GetRelativePath(project, path).Split(Path.DirectorySeparatorChar);
        if (parts[0] == ".." || Path.IsPathRooted(parts[0])) return null;
        var extension = Path.GetExtension(path);
        var isScene = extension.Equals(SceneExtension, StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(JsonExtension, StringComparison.OrdinalIgnoreCase) && parts.AsSpan(..^1).Contains(SceneFolder, StringComparer.OrdinalIgnoreCase);
        return isScene ? string.Join('/', parts) : null;
    }

    /// <summary>The editor's program, or null where it is not found.</summary>
    /// <param name="chosen">What the person set. It is taken as it is, or nothing where it is empty.</param>
    /// <param name="usual">Where it is otherwise: whole paths, with variables of the system, or names to look for where programs are.</param>
    /// <param name="programs">The folders of programs, as the system lists them.</param>
    public static string? FindEditor(string chosen, IEnumerable<string> usual, string programs)
    {
        if (chosen.Length > 0) return File.Exists(chosen) ? chosen : null;
        var folders = programs.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(static folder => folder.Trim('"')).ToArray();
        return usual.Select(Environment.ExpandEnvironmentVariables)
            .SelectMany(place => Path.IsPathFullyQualified(place) ? [place] : folders.Select(folder => Path.Combine(folder, place))).FirstOrDefault(File.Exists);
    }

    /// <summary>What an editor holds while it has a project open: the same name however the folder is written.</summary>
    public static string SignOf(string project)
    {
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project)).ToLowerInvariant();
        return SignStart + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(folder)).AsSpan(0, SignBytes));
    }

    /// <summary>Whether an editor has a project open now.</summary>
    public static bool IsOpenInEditor(string project)
    {
        if (!Mutex.TryOpenExisting(SignOf(project), out var held)) return false;
        held.Dispose();
        return true;
    }

    /// <summary>Starts the editor with a project, and with one of its scenes.</summary>
    public static void OpenEditor(string editor, string project, string? scene)
    {
        var start = new ProcessStartInfo(editor) { WorkingDirectory = project, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in scene is null ? (string[])[project] : [project, SceneOption, scene]) start.ArgumentList.Add(argument);
        using var _ = Process.Start(start);
    }
}
