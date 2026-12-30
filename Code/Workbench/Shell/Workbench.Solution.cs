// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Code.Workbench.Startup;
using Fluxion.Code.Workbench.Workspace;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>The open solution: what takes its place, its tree, and what is done with one of its projects.</summary>
public sealed partial class Workbench
{
    private const string CloseWorkspaceCommand = "file.closeWorkspace";
    private SolutionInfo? _solution;
    private SolutionTree? _solutionTree;
    /// <summary>Whether the solution is still being read, and its tree is on the way.</summary>
    private bool _solutionIsRead;
    /// <summary>Whether the projects are what they are now, and not what was remembered of them.</summary>
    private bool _projectsAreCurrent;
    /// <summary>What was said while they were evaluated.</summary>
    private string[] _projectMessages = [];
    private bool _showsFiles;
    private int _treeTurn;
    /// <summary>Goes up with every workspace: what was begun for the one before is not taken any more.</summary>
    private int _workspaceTurn;
    private string _workspaceName = string.Empty;
    /// <summary>Folders made here. A project does not say that it has an empty one.</summary>
    private readonly HashSet<string> _madeFolders = new(StringComparer.OrdinalIgnoreCase);
    private string _usualConfiguration = string.Empty;
    private string? _pickedConfiguration;

    private readonly Label<string> _configurationText = new();
    private readonly Label<(string Project, string? Profile)> _startupText = new();
    /// <summary>The launch profile that was picked with the startup project.</summary>
    private string? _launchProfile;
    /// <summary>The launch profiles of the projects that have any.</summary>
    private Dictionary<string, string[]> _launchProfiles = [];

    private string Configuration => _pickedConfiguration ?? _usualConfiguration;
    private void SwitchTree()
    {
        _showsFiles = !_showsFiles;
        Filter();
    }

    private bool ShowsSolution => !_showsFiles && (_solutionTree is not null || _solutionIsRead);

    private void AddSolutionCommands()
    {
        _commands.Add("file.openSolution", () => RequestDialog(DialogPurpose.Solution));
        _commands.Add(CloseWorkspaceCommand, () => AskToSave(Unsaved, CloseWorkspace), () => _tree is not null);
        _commands.Add("explorer.openSolution", () => RequestOpen(TargetPath!), () => TargetPath is { } path && ProjectTarget.IsSupported(path));
        _commands.Add("explorer.solution", SwitchTree, () => _solutionTree is not null, isOn: () => ShowsSolution);
        foreach (var operation in Enum.GetValues<BuildOperation>())
            _commands.Add($"project.{operation.ToString().ToLowerInvariant()}", () => StartBuild(operation, TargetProject),
                () => _build is null && _options.Tooling is not null && TargetProject is { } project && (operation != BuildOperation.Run || IsRunnable(project)));
        _commands.Add("project.startup", () => SetStartup(_projects.First(project => project.Path.Equals(TargetProject, StringComparison.OrdinalIgnoreCase))),
            () => TargetProject is { } project && IsRunnable(project));
        _commands.Add("project.edit", () => RequestDocumentOpen(TargetPath!), () => TargetPath is not null);
    }

    /// <summary>The project a command is for: the one pointed at, or the one that has the open file.</summary>
    private string? TargetProject => TargetPath is not { } path ? null : ProjectTarget.IsProject(path) ? path
        : Array.Find(_projects, project => project.Documents.Contains(path))?.Path;

    private bool IsRunnable(string path) => Array.Exists(_projects, project => project.Runnable && project.Path.Equals(path, StringComparison.OrdinalIgnoreCase));

    private void SetStartup(ProjectInfo project, string? profile = null)
    {
        (_startup, _launchProfile) = ((project.Path, project.Framework), profile);
        KeepSolutionState();
        Log("note.startup", NameOfStart(_locale, (project.Name, ToldProfile(project, profile))));
    }

    /// <summary>The launch profile that a project is run with: the picked one while the project has it, else its first one.</summary>
    private string? ProfileOf(ProjectInfo project) => _launchProfiles.GetValueOrDefault(project.Path) is not { Length: > 0 } names ? null
        : _launchProfile is { } picked && _startup?.Path == project.Path && names.Contains(picked) ? picked : names[0];

    /// <summary>What Run starts, as the toolbar says it.</summary>
    internal string? StartName => StartupProject is { } startup ? _startupText.Of((startup.Name, ToldProfile(startup, ProfileOf(startup))), _locale, NameOfStart) : null;

    /// <summary>A profile is only told where there are several.</summary>
    private string? ToldProfile(ProjectInfo project, string? profile) => _launchProfiles.GetValueOrDefault(project.Path) is { Length: > 1 } ? profile : null;

    private static string NameOfStart(Locale locale, (string Project, string? Profile) start) => start.Profile is null ? start.Project : locale.Format("startup.withProfile", start.Project, start.Profile);

    /// <summary>Reads which launch profiles the projects have that can be run.</summary>
    private void ReadLaunchProfiles()
    {
        string[] runnable = [.. _projects.Where(static project => project.Runnable).Select(static project => project.Path).Distinct(StringComparer.OrdinalIgnoreCase)];
        var turn = _workspaceTurn;
        InBackground(() => runnable.Select(static path => (Path: path, Names: LaunchProfiles.NamesOf(path))).Where(static project => project.Names.Length > 0)
            .ToDictionary(static project => project.Path, static project => project.Names, StringComparer.OrdinalIgnoreCase), profiles =>
        {
            if (turn == _workspaceTurn) _launchProfiles = profiles;
        });
    }

    // ---- One workspace in place of another

    private DocumentTab[] Unsaved => [.. _tabs.Where(static tab => tab.Document.IsModified)];

    /// <summary>What is open, for the programs that are started later. It may be asked on any thread.</summary>
    public OpenWorkspace? Opened => _tree is { } tree && !_stop.IsCancellationRequested ? new OpenWorkspace(tree.Root.Path, _workspaceProject) : null;

    /// <summary>Comes to the front with a file, as a program that was started later was asked to. It may be told on any thread.</summary>
    public void ShowFromOutside(SourceLocation? place) => Post(() =>
    {
        if (!_options.IsUnseen)
        {
            if (_typed.Window.IsIconified) _typed.Window.Restore();
            _typed.Window.Focus();
        }

        if (place is not null) Show(place);
    });

    /// <summary>Opens a file at its place. Without a line it is opened where it was.</summary>
    public void Show(SourceLocation place)
    {
        if (!File.Exists(place.Path)) Notify(Tones.Bad, "note.openFailed", place.Path, new FileNotFoundException().Message);
        else if (place.Line > 0) NavigateTo(place);
        else RequestDocumentOpen(place.Path);
    }

    /// <summary>Opens what was chosen or dropped: a folder or a solution in place of the open one, any other file as text.</summary>
    internal void RequestOpen(string path)
    {
        path = Path.GetFullPath(path);
        if (Directory.Exists(path)) RequestWorkspace(path, null);
        else if (ProjectTarget.IsSupported(path)) RequestWorkspace(Path.GetDirectoryName(path)!, path);
        else RequestDocumentOpen(path);
    }

    private void RequestWorkspace(string folder, string? project)
    {
        var wanted = project ?? folder;
        if (!Path.Exists(wanted))
        {
            _session = _session with { RecentWorkspaces = [.. _session.RecentWorkspaces.Where(recent => !recent.Equals(wanted, StringComparison.OrdinalIgnoreCase))] };
            Notify(Tones.Bad, "note.openFailed", wanted, new FileNotFoundException().Message);
            return;
        }

        ShowSideView(ExplorerView, toggles: false);
        if (folder.Equals(_tree?.Root.Path, StringComparison.OrdinalIgnoreCase) && (project is null || project.Equals(_workspaceProject, StringComparison.OrdinalIgnoreCase))) return;
        AskToSave(Unsaved, () =>
        {
            CloseWorkspace();
            OpenWorkspace(folder, project);
        });
    }

    /// <summary>Leaves nothing of the open workspace: no files, no places to go back to, no results.</summary>
    private void CloseWorkspace()
    {
        _workspaceTurn++;
        SaveBookmarks();
        // The one in front goes last, so that no other is shown for a moment.
        foreach (var tab in _tabs.OrderBy(tab => tab == ActiveTab).ToArray()) RemoveTab(tab);
        _openingPaths.Clear();
        foreach (var page in Pages.Where(static page => page.IsOfWorkspace).ToArray()) ClosePage(page);
        _projectEdits.Clear();
        _navigation = null;
        _placesBack.Clear();
        _placesForward.Clear();
        _recentPlaces.Clear();
        _bookmarks.Clear();
        ShowBookmarks();
        _searchesChanged = false;
        _changeSets.Clear();
        _results = null;
        _madeFolders.Clear();
        _workspaceStop.Cancel();
        _watcher?.Dispose();
        _gitWatcher?.Dispose();
        (_watcher, _gitWatcher, _repository, _branch, _git, _changeRows) = (null, null, null, null, null, []);
        _files = WorkspaceFileList.Empty;
        (_searchResult, _searchRows, _searchStop) = (null, [], null);
        (_tree, _workspaceProject, _workspaceName, _framework, _startup, _launchProfile, _pickedConfiguration) = (null, null, string.Empty, null, null, null, null);
        _launchProfiles = [];
        (_fluxionProject, _sceneOfTarget) = (null, default);
        // A tree that is still being put together is not taken either.
        _treeTurn++;
        (_solution, _solutionTree, _solutionIsRead) = (null, null, false);
        (_filterShown, _foundFiles, _foundNodes) = (false, null, null);
        ReloadLanguage();
        UpdateTitle();
    }

    private void OpenWorkspace(string path, string? project = null)
    {
        path = Path.GetFullPath(path);
        if (!Directory.Exists(path))
        {
            Notify(Tones.Bad, "note.openFailed", path, new DirectoryNotFoundException().Message);
            return;
        }

        var found = File.Exists(project) ? [project] : ProjectTarget.FindIn(path);
        _workspaceProject = found.Length == 1 ? found[0] : _session.LastSolutionOf(found);
        _workspaceName = WorkspaceTree.NameOf(path);
        _tree = new WorkspaceTree(path);
        _session = _session.WithRecent(project is null ? path : found[0]);
        Log("note.workspace", project is null ? path : found[0]);
        RefreshWorkspace();
        LoadBookmarks();
        TakeSolutionState();
        ReloadLanguage();
        UpdateTitle();
        if (_workspaceProject is null && found.Length > 1) Post(() => PickSolution(found));
    }

    /// <summary>A folder may have several solutions. The one picked is taken the next time.</summary>
    private void PickSolution(string[] found) => PickFrom("quick.solutions", found, path => (Path.GetFileName(path), string.Empty), static _ => false, SwitchSolution);

    /// <summary>Goes on in the same folder with another solution.</summary>
    private void SwitchSolution(string path)
    {
        _workspaceProject = path;
        TakeSolutionState();
        KeepSolutionState();
        ReloadLanguage();
        UpdateTitle();
    }

    private void TakeSolutionState()
    {
        if (_workspaceProject is not { } path) return;
        _workspaceName = Path.GetFileNameWithoutExtension(path);
        var state = _session.StateOf(path);
        _startup = state?.Startup is { } startup ? (startup, state.Framework ?? string.Empty) : null;
        (_launchProfile, _pickedConfiguration) = (state?.Profile, state?.Configuration);
    }

    private void KeepSolutionState()
    {
        if (_workspaceProject is { } path) _session = _session.WithState(new SolutionState(path, _startup?.Path, _startup?.Framework, _pickedConfiguration, _launchProfile));
    }

    // ---- The solution's own file, and its tree

    /// <summary>Read here and not by the language service, which takes seconds to start.</summary>
    private void LoadSolution(CancellationToken stop)
    {
        var target = _workspaceProject!;
        if (_solution is null) _solutionIsRead = true;
        Await(token => SolutionReader.ReadAsync(target, token), solution =>
        {
            TakeSolution(solution);
            // The usual one may be none of the solution's.
            if (solution.Configurations.Length > 0 && !solution.Configurations.Contains(SolutionConfiguration.NameOf(Configuration), StringComparer.OrdinalIgnoreCase))
                PickConfiguration(ConfigurationsOf(solution)[0]);
        }, failed =>
        {
            _solutionIsRead = false;
            Notify(Tones.Bad, "note.openFailed", Path.GetFileName(target), failed.Message);
        }, stop);
    }

    private void TakeSolution(SolutionInfo solution)
    {
        _solution = solution;
        BuildSolutionTree();
    }

    private void BuildSolutionTree()
    {
        if (_solution is not { } solution) return;
        var turn = ++_treeTurn;
        var (projects, said, folders) = (_projects, _projectsAreCurrent ? _projectMessages : null, _madeFolders.ToArray());
        var words = new SolutionWords(Word(solution.Projects.Length == 1 ? "solution.nameOfOne" : "solution.name"), Word("solution.dependencies"), Word("solution.packages"), Word("solution.projects"), Word("solution.frameworks"),
            Word("solution.notLoaded"), Word("solution.foreign"));
        var rules = new SolutionTreeRules(_excluded, _nesting, words, folders);
        // A project opened by itself shows those it refers to as well.
        if (_workspaceProject is { } target && ProjectTarget.IsProject(target))
            solution = solution with { Projects = [.. solution.Projects, .. projects.Where(project => project.Path != target).DistinctBy(project => project.Path).Select(project => new SolutionProject(project.Name, project.Path, string.Empty))] };
        InBackground(() => SolutionTree.Build(solution, projects, said, rules), tree =>
        {
            if (turn != _treeTurn) return;
            if (_solutionTree is { } before) tree.OpenLike(before);
            _solutionTree = tree;
            _solutionIsRead = false;
            Filter();
        });
    }

    /// <summary>Shows a file or folder where it is now, before the projects are evaluated and say so themselves.</summary>
    /// <param name="from">Where it was, or null for a new one.</param>
    /// <param name="to">Where it is, or null for one that is gone.</param>
    private void MoveInTree(string? from, string? to)
    {
        var owner = from is not null || to is null ? null : _projects.Where(project => IsWithin(to, Path.GetDirectoryName(project.Path)!)).MaxBy(static project => Path.GetDirectoryName(project.Path)!.Length)?.Path;
        var isCompiled = Path.GetExtension(to.AsSpan()).Equals(CSharpExtension, StringComparison.OrdinalIgnoreCase);
        _projects = [.. _projects.Select(project =>
        {
            var home = Path.GetDirectoryName(project.Path)!;
            var isNew = project.Path == owner;
            return project with
            {
                Documents = [.. project.Documents.Select(Moved).OfType<string>(), .. isNew && isCompiled ? [to!] : Array.Empty<string>()],
                Files = [.. project.Files.Select(file => Moved(Path.GetFullPath(file.Path, home)) is { } path ? file with { Path = path } : null).OfType<ProjectFile>(),
                    .. isNew && !isCompiled ? [new ProjectFile(to!, null, null)] : Array.Empty<ProjectFile>()],
            };
        })];
        BuildSolutionTree();

        string? Moved(string path) => from is null || !IsWithin(path, from) ? path
            : to is null ? null : path.Equals(from, StringComparison.OrdinalIgnoreCase) ? to : Path.Combine(to, Path.GetRelativePath(from, path));
    }

    private static string IconOfWorkspace(string path) => ProjectTarget.IsSupported(path) ? "solution" : "folder";

    /// <summary>A platform is only told where there are several, and the usual one never.</summary>
    private static string[] ConfigurationsOf(SolutionInfo solution) => [.. solution.Configurations.SelectMany(name =>
        solution.Platforms.Length < 2 ? [name] : solution.Platforms.Select(platform => SolutionConfiguration.Of(name, platform == SolutionConfiguration.UsualPlatform ? null : platform)))];

    private static string TextOf(string configuration) => configuration.Replace("|", " | ", StringComparison.Ordinal);

    private void PickConfiguration()
    {
        var choices = _solution is { Configurations.Length: > 0 } solution ? ConfigurationsOf(solution) : _data.Settings.First(setting => setting.Id == ConfigurationSetting).Options!;
        PickFrom("quick.configurations", choices, name => (TextOf(name), string.Empty), name => name == Configuration, PickConfiguration);
    }

    private void PickConfiguration(string name)
    {
        if (name == Configuration) return;
        _pickedConfiguration = name == _usualConfiguration ? null : name;
        KeepSolutionState();
        ReloadLanguage();
    }

    private void DrawSolution(Ui ui, SolutionTree tree)
    {
        var (active, startup) = (ActiveTab?.Document.Path, StartupProject?.Path);
        ui.VirtualList("solution-tree"u8, (uint)tree.VisibleNodes.Count, ui.Sizes.TreeRow, out var first, out var end);
        for (var index = (int)first; index < end; index++)
        {
            var (node, depth) = tree.VisibleNodes[index];
            var expanded = node.IsExpanded;
            var (icon, color) = node.Kind == SolutionNodeKind.File && !node.IsLinked ? FileIcon(ui, node.Name) : (node.IsLinked ? "link" : _layout.TreeIcons[node.Kind], ui.Ink(Inks.DimText));
            if (node.IsBroken || node.Kind == SolutionNodeKind.Note) color = ui.Ink(Inks.Warning);
            else if (node.Kind == SolutionNodeKind.Project && node.Path == startup) color = ui.Ink(Inks.Accent);
            else if (node.Kind == SolutionNodeKind.Package && _badPackages.Contains(node.Name)) (icon, color) = ("warning", ui.Ink(Inks.Warning));
            var happened = ui.TreeNode(node.IdBytes, node.NameBytes, ref expanded, new TreeOptions
            {
                // What a project holds may still be on its way.
                Depth = depth, HasChildren = node.Children.Count > 0 || (node.Kind == SolutionNodeKind.Project && !node.IsBroken && !_projectsAreCurrent), Guides = true, Icon = IconOf(icon), IconColor = color,
                Selected = node.Kind == SolutionNodeKind.File && string.Equals(active, node.Path, StringComparison.OrdinalIgnoreCase),
            });
            if (happened != 0) LaterTouch(tree, node, happened);
            DragInTree(ui, node);
        }

        ui.VirtualListEnd();
        EndDragInTree(ui);
    }

    private void LaterTouch(SolutionTree tree, SolutionNode node, int happened) => Later(() =>
    {
        // A file that others are under opens by its name, and them by its arrow.
        if (node.Kind == SolutionNodeKind.File && (happened & NodeFlags.Clicked) != 0) OpenClicked(node.Path!, happened);
        else if (node.Kind == SolutionNodeKind.Package) ShowPackages(null, NameOf(node));
        else if (node.Children.Count > 0 || node.Kind == SolutionNodeKind.Project) tree.Toggle(node);
    });

    private SolutionNode? SolutionNodeAtPointer()
    {
        foreach (var (node, _) in ShownNodes!.VisibleNodes)
            if (_editor.Interface.IsPointerWithin(node.IdBytes)) return node;
        return null;
    }

    private void OpenSolutionMenu()
    {
        if ((SolutionNodeAtPointer() ?? _solutionTree?.Root) is not { } node) return;
        // A reference is another project of the solution, and has that one's menu.
        if (!_layout.ContextMenus.ContainsKey(MenuOf(node.Kind))) return;
        _menuNode = node;
        OpenContextMenu(MenuOf(node.Kind), node.Path ?? node.Project);

        static string MenuOf(SolutionNodeKind kind) => kind switch
        {
            SolutionNodeKind.Solution => "solution",
            SolutionNodeKind.Folder => "solutionFolder",
            SolutionNodeKind.Project or SolutionNodeKind.Reference => "project",
            SolutionNodeKind.File or SolutionNodeKind.Directory => "tree",
            SolutionNodeKind.Package => "package",
            SolutionNodeKind.Group => "dependencies",
            _ => string.Empty,
        };
    }
}
