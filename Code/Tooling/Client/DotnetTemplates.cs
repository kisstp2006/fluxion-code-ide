// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.Tooling.Client;

/// <param name="Folder">Made for it, and not there yet.</param>
/// <param name="Options">Values by the options' arguments.</param>
public sealed record NewProject(ProjectTemplate Template, string Name, string Folder, string? Framework, Dictionary<string, string> Options);

/// <summary>Makes projects from the SDK's templates and from those that were installed for it.</summary>
public static class DotnetTemplates
{
    public static async Task<ProjectTemplate[]> ListAsync(DotnetToolchain toolchain, CancellationToken stop)
    {
        var home = Environment.GetEnvironmentVariable("DOTNET_CLI_HOME") is { Length: > 0 } set ? set : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var list = Path.Combine(home, ".templateengine", "dotnetcli", toolchain.Version, "templatecache.json");
        // An SDK that was never asked for its templates has no list yet, and makes it with the answer.
        if (!File.Exists(list)) await RunAsync(toolchain, ["new", "list"], stop).ConfigureAwait(false);
        return TemplateList.Read(await File.ReadAllBytesAsync(list, stop).ConfigureAwait(false));
    }

    /// <summary>Makes a project, and returns the files of all that were made: a template may have several.</summary>
    /// <exception cref="IOException">There is something in the folder.</exception>
    public static async Task<string[]> CreateAsync(DotnetToolchain toolchain, NewProject project, CancellationToken stop)
    {
        if (Path.Exists(project.Folder) && (File.Exists(project.Folder) || Directory.EnumerateFileSystemEntries(project.Folder).Any()))
            throw new IOException($"{project.Folder} is not empty.");
        var isNew = !Directory.Exists(project.Folder);
        try { await RunAsync(toolchain, ArgumentsOf(project), stop).ConfigureAwait(false); }
        catch when (isNew && Directory.Exists(project.Folder))
        {
            // Half a project is of no use, and all of it is from here.
            Directory.Delete(project.Folder, recursive: true);
            throw;
        }

        return [.. Directory.EnumerateFiles(project.Folder, "*.csproj", SearchOption.AllDirectories)];
    }

    public static List<string> ArgumentsOf(NewProject project)
    {
        var version = project.Template.VersionFor(project.Framework);
        List<string> arguments = ["new", project.Template.ShortName, "--language", TemplateList.Language, "--name", project.Name, "--output", project.Folder];
        if (project.Framework is { Length: > 0 } framework && version.Frameworks.Length > 0) arguments.AddRange(["--framework", framework]);
        if (version.CanSkipRestore) arguments.Add("--no-restore");
        foreach (var option in version.Options)
            if (project.Options.TryGetValue(option.Argument, out var value) && value != option.Default) arguments.AddRange([option.Argument, value]);
        return arguments;
    }

    private static async Task RunAsync(DotnetToolchain toolchain, IEnumerable<string> arguments, CancellationToken stop)
    {
        var (code, output, errors) = await DotnetToolchain.RunAsync(toolchain.Executable, toolchain.WorkspaceDirectory, arguments, stop).ConfigureAwait(false);
        if (code != 0) throw new InvalidOperationException((errors.Trim() is { Length: > 0 } said ? said : output.Trim()).ReplaceLineEndings(" "));
    }
}
