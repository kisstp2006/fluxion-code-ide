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

    /// <summary>A file may have others under it as well.</summary>
    public bool HasChildren => Children.Count != 0 || (IsDirectory && !IsLoaded);

    /// <summary>Takes a new list, and keeps the nodes it had, with what is open below them.</summary>
    internal void SetChildren(IReadOnlyList<WorkspaceNode> children)
    {
        var known = Children.ToDictionary(child => child.Path, StringComparer.OrdinalIgnoreCase);
        Children = children.Select(child =>
        {
            if (!known.TryGetValue(child.Path, out var kept) || kept.IsDirectory != child.IsDirectory || kept.Name != child.Name) return child;
            // What a folder holds is read by itself.
            if (!kept.IsDirectory) kept.SetChildren(child.Children);
            return kept;
        }).ToList();
    }
}

public readonly record struct VisibleWorkspaceNode(WorkspaceNode Node, uint Depth);

/// <summary>What is left of a tree when only some names are looked for.</summary>
/// <param name="First">The first file that fits.</param>
/// <param name="IsCut">Whether there are more than are shown.</param>
public sealed record FilteredTree<T>(T Tree, int Count, string? First, bool IsCut = false);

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

    public static IReadOnlyList<WorkspaceNode> ReadChildren(WorkspaceNode directory, ExcludedFolders excluded, FileNesting nesting, CancellationToken stop)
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

        children.Sort(InOrder);
        return Nest(children, nesting);
    }

    /// <summary>Folders before files, and each by name.</summary>
    private static int InOrder(WorkspaceNode left, WorkspaceNode right) => left.IsDirectory != right.IsDirectory
        ? right.IsDirectory.CompareTo(left.IsDirectory) : StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name);

    private static List<WorkspaceNode> Nest(List<WorkspaceNode> children, FileNesting nesting)
    {
        var files = children.Where(static child => !child.IsDirectory).ToDictionary(static child => child.Name, StringComparer.OrdinalIgnoreCase);
        return children.FindAll(child =>
        {
            if (child.IsDirectory || nesting.OwnerOf(child.Name, files.ContainsKey) is not { } owner || !Ends(owner)) return true;
            files[owner].Children.Add(child);
            return false;
        });

        // Rules may lead round in a circle: then none of it is under another.
        bool Ends(string name)
        {
            for (var depth = 0; depth < FileNesting.MostDeep; depth++)
            {
                if (nesting.OwnerOf(name, files.ContainsKey) is not { } next) return true;
                name = next;
            }

            return false;
        }
    }

    /// <summary>A tree of only the files whose names fit, with the folders they are in, all open.</summary>
    /// <param name="most">How many files it holds at most.</param>
    public static FilteredTree<WorkspaceTree> Filter(string root, IReadOnlyList<string> paths, string query, int most, CancellationToken stop)
    {
        var (tree, filter, count, isCut) = (new WorkspaceTree(root), new NameFilter(query), 0, false);
        tree.Root.IsLoaded = true;
        var folders = new Dictionary<string, WorkspaceNode>(StringComparer.OrdinalIgnoreCase) { [tree.Root.Path] = tree.Root };
        var inside = System.IO.Path.TrimEndingDirectorySeparator(tree.Root.Path) + System.IO.Path.DirectorySeparatorChar;
        foreach (var path in paths)
        {
            stop.ThrowIfCancellationRequested();
            var name = System.IO.Path.GetFileName(path);
            if (!path.StartsWith(inside, StringComparison.OrdinalIgnoreCase) || !filter.Fits(name)) continue;
            isCut = count == most;
            if (isCut) break;
            count++;
            FolderOf(System.IO.Path.GetDirectoryName(path)!).Children.Add(new WorkspaceNode(path, name, false));
        }

        foreach (var folder in folders.Values) folder.Children.Sort(InOrder);
        tree.RebuildVisibleNodes();
        return new FilteredTree<WorkspaceTree>(tree, count, tree._visible.Find(static item => !item.Node.IsDirectory).Node?.Path, isCut);

        WorkspaceNode FolderOf(string path)
        {
            if (folders.TryGetValue(path, out var known)) return known;
            var made = folders[path] = new WorkspaceNode(path, System.IO.Path.GetFileName(path), true) { IsExpanded = true, IsLoaded = true };
            FolderOf(System.IO.Path.GetDirectoryName(path)!).Children.Add(made);
            return made;
        }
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
        return path.Equals(Root.Path, StringComparison.OrdinalIgnoreCase) ? Root : Below(Root);

        WorkspaceNode? Below(WorkspaceNode node)
        {
            foreach (var child in node.Children)
            {
                if (path.Equals(child.Path, StringComparison.OrdinalIgnoreCase)) return child;
                if (!child.IsDirectory)
                {
                    if (Below(child) is { } under) return under;
                }
                else if (path.StartsWith(child.Path + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return Below(child);
            }

            return null;
        }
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
            if (child.IsExpanded) AddVisibleChildren(child, depth + 1);
        }
    }
}
