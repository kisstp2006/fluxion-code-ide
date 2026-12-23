// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Globalization;
using System.Text;
using Fluxion.Code.Tooling.Contracts;

namespace Fluxion.Code.Workbench.Workspace;

public enum SolutionNodeKind { Solution, Folder, Project, Group, Package, Reference, Framework, Directory, File, Note }

/// <summary>The words of the tree. Those with a place in them take the name, and that of the solution its number of projects.</summary>
public sealed record SolutionWords(string Solution, string Dependencies, string Packages, string Projects, string Frameworks, string NotLoaded, string Foreign);

/// <param name="Folders">Folders to show though no project has a file in them.</param>
public sealed record SolutionTreeRules(ExcludedFolders Excluded, FileNesting Nesting, SolutionWords Words, IReadOnlyCollection<string> Folders);

/// <param name="path">Where it is on the disk, if it is anything there.</param>
/// <param name="project">The project it belongs to, or is.</param>
public sealed class SolutionNode(string id, string name, SolutionNodeKind kind, string? path, string? project)
{
    public const char Slash = '/';

    public string Id { get; } = id;
    public string Name { get; } = name;
    public SolutionNodeKind Kind { get; } = kind;
    public string? Path { get; } = path;
    public string? Project { get; } = project;
    public byte[] IdBytes { get; } = Encoding.UTF8.GetBytes(id);
    public byte[] NameBytes { get; } = Encoding.UTF8.GetBytes(name);
    public List<SolutionNode> Children { get; } = [];
    public bool IsExpanded { get; set; }
    /// <summary>Where a folder of the solution is in it.</summary>
    public string SolutionFolder => Kind == SolutionNodeKind.Folder ? Id[(Id.IndexOf(Slash) + 1)..] : string.Empty;
    /// <summary>Whether it is a file from elsewhere, which is only shown here.</summary>
    public bool IsLinked { get; internal set; }
    /// <summary>Whether it is a project that the C# service could not read.</summary>
    public bool IsBroken { get; init; }

    internal SolutionNode Add(string name, SolutionNodeKind kind, string? path = null, string? project = null)
    {
        var child = new SolutionNode($"{Id}/{name}", name, kind, path, project ?? Project);
        Children.Add(child);
        return child;
    }

    internal SolutionNode CopyWith(IEnumerable<SolutionNode> children, bool isExpanded = true)
    {
        var copy = new SolutionNode(Id, Name, Kind, Path, Project) { IsLinked = IsLinked, IsBroken = IsBroken, IsExpanded = isExpanded };
        copy.Children.AddRange(children);
        return copy;
    }
}

public readonly record struct VisibleSolutionNode(SolutionNode Node, uint Depth);

/// <summary>A solution as it is thought of: its folders and projects, and of each what it depends on and its files.</summary>
public sealed class SolutionTree
{
    private const string CSharpProject = ".csproj";
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private readonly List<VisibleSolutionNode> _visible = [];

    private SolutionTree(SolutionNode root) => Root = root;

    public SolutionNode Root { get; }
    public IReadOnlyList<VisibleSolutionNode> VisibleNodes => _visible;

    /// <param name="projects">What is known of the projects, each framework of one by itself.</param>
    /// <param name="said">What was said while the projects were evaluated: one that is not among them could not be read. Null while they still are.</param>
    public static SolutionTree Build(SolutionInfo solution, ProjectInfo[] projects, string[]? said, SolutionTreeRules rules)
    {
        var words = rules.Words;
        var name = string.Format(CultureInfo.CurrentCulture, words.Solution, Path.GetFileNameWithoutExtension(solution.Path), solution.Projects.Length);
        var root = new SolutionNode("solution:", name, SolutionNodeKind.Solution, solution.Path, null) { IsExpanded = true };
        var folders = new Dictionary<string, SolutionNode> { [string.Empty] = root };
        foreach (var folder in solution.Folders)
            foreach (var file in folder.Files) FolderOf(folder.Path).Add(Path.GetFileName(file), SolutionNodeKind.File, file);
        foreach (var folder in solution.Folders) FolderOf(folder.Path);

        var known = projects.ToLookup(project => project.Path, Paths);
        foreach (var project in solution.Projects)
        {
            var isOurs = Path.GetExtension(project.Path).Equals(CSharpProject, StringComparison.OrdinalIgnoreCase);
            var isBroken = isOurs && said is not null && !known.Contains(project.Path);
            var shown = !isOurs ? string.Format(CultureInfo.CurrentCulture, words.Foreign, project.Name)
                : isBroken ? string.Format(CultureInfo.CurrentCulture, words.NotLoaded, project.Name) : project.Name;
            var node = new SolutionNode($"project:{project.Path}", shown, SolutionNodeKind.Project, project.Path, project.Path)
            {
                IsBroken = isBroken, IsExpanded = solution.Projects.Length == 1,
            };
            FolderOf(project.Folder).Children.Add(node);
            if (isBroken && Array.Find(said!, message => message.Contains(Path.GetFileName(project.Path), StringComparison.OrdinalIgnoreCase)) is { } reason) node.Add(reason, SolutionNodeKind.Note);
            ProjectInfo[] frameworks = [.. known[project.Path]];
            if (frameworks.Length == 0) continue;
            AddDependencies(node, frameworks, words);
            AddFiles(node, frameworks, rules);
        }

        Sort(root);
        var tree = new SolutionTree(root);
        tree.RebuildVisibleNodes();
        return tree;

        SolutionNode FolderOf(string path)
        {
            if (folders.TryGetValue(path, out var folder)) return folder;
            var slash = path.LastIndexOf('/');
            return folders[path] = FolderOf(slash < 0 ? string.Empty : path[..slash]).Add(path[(slash + 1)..], SolutionNodeKind.Folder);
        }
    }

    private static void AddDependencies(SolutionNode project, ProjectInfo[] frameworks, SolutionWords words)
    {
        var all = project.Add(words.Dependencies, SolutionNodeKind.Group);
        AddGroup(words.Frameworks, SolutionNodeKind.Framework, frameworks.SelectMany(framework => framework.Frameworks).Select(name => (name, (string?)null)));
        AddGroup(words.Packages, SolutionNodeKind.Package, frameworks.SelectMany(framework => framework.Packages)
            .Select(package => (package.Version is null ? package.Name : $"{package.Name} ({package.Version})", (string?)null)));
        AddGroup(words.Projects, SolutionNodeKind.Reference, frameworks.SelectMany(framework => framework.References).Select(path => (Path.GetFileNameWithoutExtension(path), (string?)path)));
        if (all.Children.Count == 0) project.Children.Remove(all);

        void AddGroup(string name, SolutionNodeKind kind, IEnumerable<(string Name, string? Path)> entries)
        {
            var distinct = entries.DistinctBy(entry => entry.Name, Paths).ToArray();
            if (distinct.Length == 0) return;
            var group = all.Add(name, SolutionNodeKind.Group);
            foreach (var (entry, path) in distinct) group.Add(entry, kind, path);
        }
    }

    private static void AddFiles(SolutionNode project, ProjectInfo[] frameworks, SolutionTreeRules rules)
    {
        var home = Path.GetDirectoryName(project.Path)!;
        // Where each is shown, and where it is.
        var files = new Dictionary<string, string>(Paths);
        var owners = new Dictionary<string, string>(Paths);
        var (known, linked) = (new HashSet<string>(Paths), new HashSet<string>(Paths));
        foreach (var file in frameworks.SelectMany(framework => framework.Files))
        {
            var path = Path.GetFullPath(file.Path, home);
            if (rules.Excluded.Hold(home, path)) continue;
            var shown = file.Link ?? ShownPath(path);
            files.TryAdd(shown, path);
            known.Add(path);
            if (file.Link is not null) linked.Add(path);
            if (file.Under is { } owner) owners.TryAdd(shown, Path.Combine(Path.GetDirectoryName(shown)!, Path.GetFileName(owner)));
        }

        foreach (var path in frameworks.SelectMany(framework => framework.Documents).Distinct(Paths))
            if (!known.Contains(path) && !rules.Excluded.Hold(home, path)) files.TryAdd(ShownPath(path), path);

        var folders = new Dictionary<string, SolutionNode>(Paths) { [string.Empty] = project };
        var nodes = new Dictionary<string, SolutionNode>(Paths);
        foreach (var shown in files.Keys) NodeOf(shown, 0);
        foreach (var folder in rules.Folders)
            if (Path.GetRelativePath(home, folder) is var shown && !shown.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(shown) && Directory.Exists(folder)) FolderOf(shown);

        string ShownPath(string path)
        {
            var relative = Path.GetRelativePath(home, path);
            return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? Path.GetFileName(path) : relative;
        }

        SolutionNode NodeOf(string shown, int depth)
        {
            if (nodes.TryGetValue(shown, out var made)) return made;
            var owner = depth < FileNesting.MostDeep ? owners.GetValueOrDefault(shown) ?? rules.Nesting.OwnerOf(shown, files.ContainsKey) : null;
            var parent = owner is not null && files.ContainsKey(owner) && !Paths.Equals(owner, shown) ? NodeOf(owner, depth + 1) : FolderOf(Path.GetDirectoryName(shown)!);
            if (nodes.TryGetValue(shown, out made)) return made;
            made = nodes[shown] = parent.Add(Path.GetFileName(shown), SolutionNodeKind.File, files[shown]);
            made.IsLinked = linked.Contains(files[shown]);
            return made;
        }

        SolutionNode FolderOf(string shown)
        {
            if (folders.TryGetValue(shown, out var folder)) return folder;
            return folders[shown] = FolderOf(Path.GetDirectoryName(shown)!).Add(Path.GetFileName(shown), SolutionNodeKind.Directory, Path.Combine(home, shown));
        }
    }

    /// <summary>What holds others comes first, but for the files that others belong to.</summary>
    private static void Sort(SolutionNode node)
    {
        node.Children.Sort(static (left, right) => RankOf(left) != RankOf(right) ? RankOf(left).CompareTo(RankOf(right)) : Paths.Compare(left.Name, right.Name));
        foreach (var child in node.Children) Sort(child);

        static int RankOf(SolutionNode node) => node.Kind switch
        {
            SolutionNodeKind.Folder => 0,
            SolutionNodeKind.Project => 1,
            SolutionNodeKind.Group => 2,
            SolutionNodeKind.Directory => 3,
            _ => 4,
        };
    }

    /// <summary>What fits of the tree, with all that it is in. What fits and holds nothing that does comes closed, with all it has.</summary>
    public FilteredTree<SolutionTree> Filter(string query, CancellationToken stop)
    {
        var (filter, count, first) = (new NameFilter(query), 0, (string?)null);
        var tree = new SolutionTree(Copy(Root) ?? Root.CopyWith([]));
        tree.RebuildVisibleNodes();
        return new FilteredTree<SolutionTree>(tree, count, first);

        SolutionNode? Copy(SolutionNode node)
        {
            stop.ThrowIfCancellationRequested();
            var fits = node != Root && node.Kind is not (SolutionNodeKind.Group or SolutionNodeKind.Note) && filter.Fits(node.Name);
            if (fits) count++;
            if (fits && node.Kind == SolutionNodeKind.File) first ??= node.Path;
            var children = node.Children.Select(Copy).OfType<SolutionNode>().ToList();
            return children.Count > 0 ? node.CopyWith(children) : fits ? node.CopyWith(node.Children, isExpanded: false) : null;
        }
    }

    // ---- What is open

    public void Toggle(SolutionNode node)
    {
        node.IsExpanded = !node.IsExpanded;
        RebuildVisibleNodes();
    }

    /// <summary>Opens or closes a folder of the disk where it is shown.</summary>
    public void ToggleFolder(string path)
    {
        if (_visible.Find(item => item.Node.Kind == SolutionNodeKind.Directory && Paths.Equals(item.Node.Path, path)).Node is { } folder) Toggle(folder);
    }

    /// <summary>Opens what is open in an earlier tree of the same solution.</summary>
    public void OpenLike(SolutionTree other)
    {
        var known = new Dictionary<string, bool>();
        Read(other.Root);
        Take(Root);
        RebuildVisibleNodes();

        void Read(SolutionNode node)
        {
            // Nothing had been read below it yet, and nobody asked for it: how it stood says nothing.
            if (node.Children.Count == 0 && !node.IsExpanded) return;
            known[node.Id] = node.IsExpanded;
            foreach (var child in node.Children) Read(child);
        }

        void Take(SolutionNode node)
        {
            if (known.TryGetValue(node.Id, out var isExpanded)) node.IsExpanded = isExpanded;
            foreach (var child in node.Children) Take(child);
        }
    }

    public void CollapseAll()
    {
        Collapse(Root);
        Root.IsExpanded = true;
        RebuildVisibleNodes();

        static void Collapse(SolutionNode node)
        {
            node.IsExpanded = false;
            foreach (var child in node.Children) Collapse(child);
        }
    }

    private void RebuildVisibleNodes()
    {
        _visible.Clear();
        Add(Root, 0);

        void Add(SolutionNode node, uint depth)
        {
            _visible.Add(new VisibleSolutionNode(node, depth));
            if (!node.IsExpanded) return;
            foreach (var child in node.Children) Add(child, depth + 1);
        }
    }
}
