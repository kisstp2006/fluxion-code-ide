// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Security;
using System.Text;

namespace Fluxion.Code.Workbench.Workspace;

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
    public List<WorkspaceNode> Children { get; private set; } = [];

    public bool HasChildren => IsDirectory && (!IsLoaded || Children.Count != 0);

    /// <summary>Takes a folder's new list, and keeps the nodes it had, with what is open below them.</summary>
    internal void SetChildren(IReadOnlyList<WorkspaceNode> children)
    {
        var known = Children.ToDictionary(child => child.Path, StringComparer.OrdinalIgnoreCase);
        Children = children.Select(child => known.TryGetValue(child.Path, out var kept) && kept.IsDirectory == child.IsDirectory && kept.Name == child.Name
            ? kept : child).ToList();
    }
}

public readonly record struct VisibleWorkspaceNode(WorkspaceNode Node, uint Depth);

/// <summary>A folder's files as a tree whose folders are read when they are opened.</summary>
public sealed class WorkspaceTree(string rootPath)
{
    private readonly List<VisibleWorkspaceNode> _visible = [];

    public WorkspaceNode Root { get; } = new(System.IO.Path.GetFullPath(rootPath), NameOf(rootPath), true) { IsExpanded = true };
    public IReadOnlyList<VisibleWorkspaceNode> VisibleNodes => _visible;

    public static string NameOf(string path)
    {
        var name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path)));
        return name.Length == 0 ? path : name;
    }

    public static IReadOnlyList<WorkspaceNode> ReadChildren(WorkspaceNode directory, ExcludedFolders excluded, CancellationToken stop)
    {
        var children = new List<WorkspaceNode>();
        foreach (var entry in new DirectoryInfo(directory.Path).EnumerateFileSystemInfos())
        {
            stop.ThrowIfCancellationRequested();
            try
            {
                var isDirectory = (entry.Attributes & FileAttributes.Directory) != 0;
                if (isDirectory && (excluded.Contains(entry.Name) || (entry.Attributes & FileAttributes.ReparsePoint) != 0)) continue;
                children.Add(new WorkspaceNode(entry.FullName, entry.Name, isDirectory));
            }
            catch (Exception failed) when (failed is IOException or UnauthorizedAccessException or SecurityException)
            {
                // An entry that vanished or is closed to us does not stop the rest of the folder.
            }
        }

        children.Sort(static (left, right) => left.IsDirectory != right.IsDirectory
            ? right.IsDirectory.CompareTo(left.IsDirectory) : StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name));
        return children;
    }

    public void SetChildren(WorkspaceNode directory, IReadOnlyList<WorkspaceNode> children, string? error = null)
    {
        directory.IsLoading = false;
        directory.IsLoaded = error is null;
        directory.Error = error;
        directory.SetChildren(children);
        RebuildVisibleNodes();
    }

    /// <summary>The node of a path, if its folder has been read.</summary>
    public WorkspaceNode? Find(string path)
    {
        var node = Root;
        while (!path.Equals(node.Path, StringComparison.OrdinalIgnoreCase))
        {
            var next = node.Children.Find(child => path.Equals(child.Path, StringComparison.OrdinalIgnoreCase) ||
                child.IsDirectory && path.StartsWith(child.Path + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            if (next is null) return null;
            node = next;
        }

        return node;
    }

    public void CollapseAll()
    {
        Collapse(Root);
        Root.IsExpanded = true;
        RebuildVisibleNodes();

        static void Collapse(WorkspaceNode node)
        {
            node.IsExpanded = false;
            foreach (var child in node.Children) Collapse(child);
        }
    }

    public void RebuildVisibleNodes()
    {
        _visible.Clear();
        AddVisibleChildren(Root, 0);
    }

    private void AddVisibleChildren(WorkspaceNode parent, uint depth)
    {
        foreach (var child in parent.Children)
        {
            _visible.Add(new VisibleWorkspaceNode(child, depth));
            if (child.IsDirectory && child.IsExpanded) AddVisibleChildren(child, depth + 1);
        }
    }
}
