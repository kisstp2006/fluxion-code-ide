// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using Fluxion.Code.Tooling.Contracts;
using Microsoft.VisualStudio.SolutionPersistence.Model;
using Microsoft.VisualStudio.SolutionPersistence.Serializer;

namespace Fluxion.Code.Tooling.Host.Projects;

/// <summary>Changes what is in a solution. Nothing is written here: the changes of the files are the answer, to be made and undone with others.</summary>
internal static class SolutionWriter
{
    private const char Slash = '/';

    public static async Task<FileChange[]> ChangeAsync(string path, SolutionChange[] changes, CancellationToken stop)
    {
        var format = SolutionSerializers.GetSerializerByMoniker(path) ?? throw new NotSupportedException($"{Path.GetFileName(path)} is no solution.");
        var solution = await format.OpenAsync(path, stop).ConfigureAwait(false);
        var root = Path.GetDirectoryName(path)!;
        if (changes is [{ Kind: SolutionChangeKind.Migrate, To: { } other }]) return [FileChange.Made(other, await MigrateAsync(solution, root, other, stop).ConfigureAwait(false))];
        foreach (var change in changes) Make(solution, root, change);
        var before = (await File.ReadAllTextAsync(path, stop).ConfigureAwait(false)).ReplaceLineEndings("\n");
        var after = await WriteAsync(solution, path, stop).ConfigureAwait(false);
        return before == after ? [] : [FileChange.Between(path, before, after)];
    }

    private static void Make(SolutionModel solution, string root, SolutionChange change)
    {
        switch (change.Kind)
        {
            case SolutionChangeKind.AddProject: solution.AddProject(Path.GetRelativePath(root, change.Path), null, FolderOf(change.To)); break;
            case SolutionChangeKind.RemoveProject: solution.RemoveProject(Project()); break;
            case SolutionChangeKind.MoveProject: Project().MoveToFolder(FolderOf(change.To)); break;
            case SolutionChangeKind.RenameProject: Project().FilePath = Path.GetRelativePath(root, change.To!); break;
            case SolutionChangeKind.AddFolder: FolderOf(change.Path); break;
            case SolutionChangeKind.RenameFolder: Folder().Name = change.To!; break;
            case SolutionChangeKind.MoveFolder: Folder().MoveToFolder(FolderOf(change.To)); break;
            case SolutionChangeKind.RemoveFolder:
                var folder = Folder();
                foreach (var item in solution.SolutionItems.Where(item => item.Parent == folder).ToArray()) item.MoveToFolder(folder.Parent);
                solution.RemoveFolder(folder);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(change));
        }

        SolutionProjectModel Project() => solution.SolutionProjects.FirstOrDefault(project => Path.GetFullPath(project.FilePath, root).Equals(change.Path, StringComparison.OrdinalIgnoreCase))
            ?? throw new KeyNotFoundException($"{Path.GetFileName(change.Path)} is not in the solution.");

        SolutionFolderModel Folder() => solution.FindFolder(NameOf(change.Path)) ?? throw new KeyNotFoundException($"{change.Path} is not in the solution.");

        SolutionFolderModel? FolderOf(string? named) => string.IsNullOrEmpty(named) ? null : solution.FindFolder(NameOf(named)) ?? solution.AddFolder(NameOf(named));

        // They are written with a slash at both ends.
        static string NameOf(string folder) => $"{Slash}{folder.Trim(Slash)}{Slash}";
    }

    /// <summary>The solution as another file, which may be in another folder and of another format.</summary>
    private static Task<string> MigrateAsync(SolutionModel solution, string root, string other, CancellationToken stop)
    {
        var otherRoot = Path.GetDirectoryName(other)!;
        if (!otherRoot.Equals(root, StringComparison.OrdinalIgnoreCase))
            foreach (var project in solution.SolutionProjects) project.FilePath = Path.GetRelativePath(otherRoot, Path.GetFullPath(project.FilePath, root));
        solution.SerializerExtension = null;
        return WriteAsync(solution, other, stop);
    }

    private static async Task<string> WriteAsync(SolutionModel solution, string path, CancellationToken stop)
    {
        using var written = new MemoryStream();
        if (SolutionSerializers.SlnXml.IsSupported(path)) await SolutionSerializers.SlnXml.SaveAsync(written, solution, stop).ConfigureAwait(false);
        else await SolutionSerializers.SlnFileV12.SaveAsync(written, solution, stop).ConfigureAwait(false);
        written.Position = 0;
        using var reader = new StreamReader(written, Encoding.UTF8);
        return (await reader.ReadToEndAsync(stop).ConfigureAwait(false)).ReplaceLineEndings("\n");
    }
}
