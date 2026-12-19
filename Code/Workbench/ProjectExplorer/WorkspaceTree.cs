// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Security;
using System.Text;

namespace Fluxion.Code.Workbench.ProjectExplorer;

public sealed class WorkspaceNode(string path, string name, bool isDirectory)
{
    public string Path { get; } = path;
    public string Name { get; } = name;
    public bool IsDirectory { get; } = isDirectory;
    public byte[] IdBytes { get; } = Encoding.UTF8.GetBytes(path);
    public byte[] NameBytes { get; } = Encoding.UTF8.GetBytes(name);
    public bool IsExpanded { get; set; }
    public bool IsLoading { get; set; }
    public bool IsLoaded { get; set; }
    public string? Error { get; set; }
    public bool IsPlaceholder { get; init; }
    public List<WorkspaceNode> Children { get; } = [];

    public bool HasChildren => IsDirectory && (!IsLoaded || Children.Count != 0);
}

public readonly record struct VisibleWorkspaceNode(WorkspaceNode Node, uint Depth);

public sealed class WorkspaceTree
{
    private static readonly HashSet<string> ExcludedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", "bin", "obj",
    };

    private readonly List<VisibleWorkspaceNode> _visible = [];

    public WorkspaceTree(string rootPath) => SetRoot(rootPath);

    public WorkspaceNode Root { get; private set; } = null!;
    public IReadOnlyList<VisibleWorkspaceNode> VisibleNodes => _visible;

    public void SetRoot(string rootPath)
    {
        var fullPath = System.IO.Path.GetFullPath(rootPath);
        var rootName = System.IO.Path.GetFileName(fullPath.TrimEnd(System.IO.Path.DirectorySeparatorChar,
            System.IO.Path.AltDirectorySeparatorChar));
        Root = new WorkspaceNode(fullPath, string.IsNullOrEmpty(rootName) ? fullPath : rootName, true)
        {
            IsExpanded = true,
        };
        _visible.Clear();
    }

    public static IReadOnlyList<WorkspaceNode> ReadChildren(WorkspaceNode directory, CancellationToken cancellationToken)
    {
        if (!directory.IsDirectory) return [];

        var children = new List<WorkspaceNode>();
        foreach (var path in Directory.EnumerateFileSystemEntries(directory.Path))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = System.IO.Path.GetFileName(path);
            try
            {
                var attributes = File.GetAttributes(path);
                var isDirectory = (attributes & FileAttributes.Directory) != 0;
                if (isDirectory && IsExcludedDirectory(name)) continue;
                if (isDirectory && (attributes & FileAttributes.ReparsePoint) != 0) continue;
                children.Add(new WorkspaceNode(path, name, isDirectory));
            }
            catch (Exception failed) when (failed is IOException or UnauthorizedAccessException or SecurityException)
            {
                // A disappearing or inaccessible entry does not prevent the rest of the folder from loading.
            }
        }

        children.Sort(static (left, right) =>
        {
            var directoryOrder = right.IsDirectory.CompareTo(left.IsDirectory);
            return directoryOrder != 0 ? directoryOrder : StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name);
        });
        return children;
    }

    public static bool IsExcludedDirectory(string name) => ExcludedDirectories.Contains(name);

    public void SetChildren(WorkspaceNode directory, IReadOnlyList<WorkspaceNode> children, string? error = null)
    {
        directory.Children.Clear();
        directory.Children.AddRange(children);
        directory.IsLoading = false;
        directory.IsLoaded = error is null;
        directory.Error = error;
        RebuildVisibleNodes();
    }

    public void RebuildVisibleNodes()
    {
        _visible.Clear();
        if (Root.IsLoading)
        {
            _visible.Add(new VisibleWorkspaceNode(new WorkspaceNode(Root.Path, "Loading workspace…", false) { IsPlaceholder = true }, 0));
            return;
        }

        if (Root.Error is { } error)
        {
            _visible.Add(new VisibleWorkspaceNode(new WorkspaceNode(Root.Path, error, false) { IsPlaceholder = true }, 0));
            return;
        }

        AddVisibleChildren(Root, 0);
    }

    private void AddVisibleChildren(WorkspaceNode parent, uint depth)
    {
        foreach (var child in parent.Children)
        {
            _visible.Add(new VisibleWorkspaceNode(child, depth));
            if (!child.IsDirectory || !child.IsExpanded) continue;

            if (child.IsLoading)
            {
                _visible.Add(new VisibleWorkspaceNode(new WorkspaceNode(child.Path, "Loading…", false) { IsPlaceholder = true }, depth + 1));
                continue;
            }

            if (child.Error is { } error)
            {
                _visible.Add(new VisibleWorkspaceNode(new WorkspaceNode(child.Path, error, false) { IsPlaceholder = true }, depth + 1));
                continue;
            }

            AddVisibleChildren(child, depth + 1);
        }
    }
}
