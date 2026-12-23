// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Code.Workbench.Workspace;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>What is changed in a solution and in its projects: where they are, what they are called, what they refer to, and their properties.</summary>
public sealed partial class Workbench
{
    private const string PropertyWords = "property", ReferenceGroup = "references", FrameworkProperty = "TargetFramework", NewSolutionExtension = ".slnx";
    /// <summary>The entry of the solution's tree that a menu was opened on.</summary>
    private SolutionNode? _menuNode;

    private void AddProjectCommands()
    {
        var hasFolder = () => HasSolution && MenuNode?.Kind == SolutionNodeKind.Folder;
        var hasProject = () => TargetProject is not null;
        var isInSolution = () => HasSolution && MenuNode?.Kind is SolutionNodeKind.Project or SolutionNodeKind.Reference;
        _commands.Add("solution.addProject", () =>
        {
            var folder = TargetSolutionFolder;
            RequestDialog(DialogPurpose.Project, path => AddToSolution(path, folder));
        }, () => HasSolution);
        _commands.Add("solution.newFolder", () =>
        {
            var folder = TargetSolutionFolder;
            AskForText(Word("solution.newFolderTitle"), folder.Length > 0 ? _locale.Format("dialog.nameHint", folder) : string.Empty, string.Empty, "dialog.create", name => CheckFolder(folder, name),
                name => ChangeSolution([new SolutionChange(SolutionChangeKind.AddFolder, Under(folder, name))]));
        }, () => HasSolution);
        _commands.Add("solution.renameFolder", () =>
        {
            var node = MenuNode!;
            var above = node.SolutionFolder[..^node.Name.Length].TrimEnd(SolutionNode.Slash);
            AskForText(_locale.Format("dialog.renameTitle", node.Name), string.Empty, node.Name, "dialog.rename", name => name == node.Name ? "dialog.sameName" : CheckFolder(above, name),
                name => ChangeSolution([new SolutionChange(SolutionChangeKind.RenameFolder, node.SolutionFolder, name)]));
        }, hasFolder);
        _commands.Add("solution.removeFolder", () => ChangeSolution([new SolutionChange(SolutionChangeKind.RemoveFolder, MenuNode!.SolutionFolder)]), hasFolder);
        _commands.Add("solution.removeProject", () =>
        {
            var project = MenuNode!.Path!;
            Ask(new Question(_locale.Format("solution.removeTitle", Path.GetFileNameWithoutExtension(project)), Word("solution.removeHint"),
                [new Answer("solution.remove", () => ChangeSolution([new SolutionChange(SolutionChangeKind.RemoveProject, project)]), IsPrimary: true)]));
        }, isInSolution);
        _commands.Add("solution.migrate", MigrateSolution, () => HasSolution && !Path.GetExtension(_workspaceProject.AsSpan()).Equals(NewSolutionExtension, StringComparison.OrdinalIgnoreCase));
        _commands.Add("project.newItem", PickItem, () => OwnerOf(TargetPath) is not null);
        _commands.Add("project.rename", () =>
        {
            var project = TargetProject!;
            var name = Path.GetFileNameWithoutExtension(project);
            AskForText(_locale.Format("dialog.renameTitle", name), Word("project.renameHint"), name, "dialog.rename", text => IsBadName(text) ? "dialog.badName" : text == name ? "dialog.sameName" : null, text => RenameProject(project, text));
        }, hasProject);
        _commands.Add("project.properties", () => ShowProject(TargetProject!, string.Empty), hasProject);
        _commands.Add("project.references", () => ShowProject(TargetProject!, ReferenceGroup), hasProject);
    }

    private SolutionNode? MenuNode => _contextMenu is null ? null : _menuNode;

    /// <summary>The solution folder that something new goes into.</summary>
    private string TargetSolutionFolder => MenuNode is { } node ? FolderOf(node) : string.Empty;

    private string FolderOf(SolutionNode node) => node.Kind == SolutionNodeKind.Folder ? node.SolutionFolder
        : _solution?.Projects.FirstOrDefault(project => project.Path.Equals(node.Project, StringComparison.OrdinalIgnoreCase))?.Folder ?? string.Empty;

    private static string Under(string folder, string name) => folder.Length == 0 ? name.Trim() : $"{folder}{SolutionNode.Slash}{name.Trim()}";

    private string? CheckFolder(string above, string name) => IsBadName(name) ? "dialog.badName"
        : _solution!.Folders.Any(folder => folder.Path.Equals(Under(above, name), StringComparison.OrdinalIgnoreCase)) ? "dialog.taken" : null;

    /// <summary>Asks for a name of something that is no file.</summary>
    private void AskForText(string title, string about, string initial, string accept, Func<string, string?> check, Action<string> done) =>
        Ask(new Question(title, about, [new Answer(accept, () => done(_dialogName.Trim()), IsPrimary: true)], check), initial);

    // ---- The solution's file

    internal void AddToSolution(string project, string folder) => ChangeSolution([new SolutionChange(SolutionChangeKind.AddProject, Path.GetFullPath(project), folder)], restores: true);

    private void ChangeSolution(SolutionChange[] changes, FileChange[]? others = null, bool restores = false, Action? then = null) =>
        AskForChanges(changes, made => ApplyProjectChanges([.. made, .. others ?? []], restores, then));

    /// <summary>Has the language service say what changing the solution comes to in its file.</summary>
    private void AskForChanges(SolutionChange[] changes, Action<FileChange[]> answered) => WithSavedProjects(() =>
    {
        if (_startedHost is not { } host || _workspaceProject is not { } target)
        {
            Notify(Tones.Warning, "note.noLanguage");
            return;
        }

        var request = new LanguageRequest(ToolingProtocol.Version, 0, LanguageOperation.ChangeSolution, target, Configuration, null, null, 0, []) { Changes = changes };
        Await(async stop =>
        {
            var reply = await host.Host.RequestAsync(request, stop).ConfigureAwait(false);
            return reply.Error is { } error ? throw new InvalidOperationException(error) : reply.Changes;
        }, answered, error => Notify(Tones.Bad, "note.failed", error.Message), host.Token);
    });

    /// <summary>Changes files of the solution, on the disk too where they are open, and has the projects be what they say now.</summary>
    /// <param name="restores">Whether the projects have other packages or projects to find now.</param>
    /// <param name="ended">Told when all of it is over. Where it is given, a change whose packages cannot be had is taken back.</param>
    private void ApplyProjectChanges(FileChange[] changes, bool restores = false, Action? then = null, bool keepsUndo = true, Action? ended = null)
    {
        ChangeSet? made = null;
        // Where something was missing before, a restore that fails says nothing about the change.
        var isToBlame = !_lacksPackages;
        if (changes.Length == 0) Finish();
        else ApplyChanges(changes, (_, _) =>
        {
            if (!keepsUndo) return;
            made = _changeSets[^1];
            made.Stepped = () => SaveChanged(() => ReadSolutionAgain(restores));
        }, () => SaveChanged(Finish), keepsUndo, ended);

        void SaveChanged(Action then) => Save([.. changes.Select(change => TabOf(change.Path)).OfType<DocumentTab>()], then);

        void Finish()
        {
            ReadSolutionAgain(restores, ended is null ? null : Restored);
            then?.Invoke();
        }

        void Restored(bool hasFailed)
        {
            if (hasFailed && isToBlame && made is { IsUndone: false })
            {
                Notify(Tones.Bad, "changes.takenBack", _buildProblems.Find(static problem => problem.Severity == ProblemSeverity.Error)?.Message ?? Word("changes.noRestore"));
                _changeSets.Remove(made);
                StepChanges(made, undo: true);
            }

            ended!();
        }
    }

    /// <param name="restored">Told whether finding the packages failed.</param>
    private void ReadSolutionAgain(bool restores, Action<bool>? restored = null)
    {
        if (_startedHost is not { } host) return;
        LoadSolution(host);
        _awaitsProjects = true;
        if (!restores)
        {
            RefreshProjects();
            restored?.Invoke(false);
            return;
        }

        _refreshAgain = true;
        // What runs now may have read the projects before they were changed.
        if (_build is not null) _restoreNext += restored ?? (static _ => { });
        else if (!StartBuild(BuildOperation.Restore, quietly: true, ended: restored)) restored?.Invoke(false);
    }

    /// <summary>What is changed for the person is changed in what they wrote, saved or not: it is saved first.</summary>
    private void WithSavedProjects(Action then) => Save([.. _tabs.Where(static tab => tab.Document.IsModified && ProjectTarget.IsPartOfOne(tab.Document.Path))], then);

    /// <summary>The texts of the open files, which are newer than those on the disk.</summary>
    private Dictionary<string, string> OpenTexts => _tabs.Where(static tab => !tab.Document.IsReadOnly && !tab.Document.IsUntitled).ToDictionary(static tab => tab.Document.Path, static tab => tab.Document.Text, StringComparer.OrdinalIgnoreCase);

    private void MigrateSolution()
    {
        var (from, to) = (_workspaceProject!, Path.ChangeExtension(_workspaceProject!, NewSolutionExtension));
        AskForChanges([new SolutionChange(SolutionChangeKind.Migrate, string.Empty, to)], changes => InBackground(() =>
        {
            ClosedFiles.MakeAll(changes);
            return to;
        }, SwitchTo, error => Notify(Tones.Bad, "note.failed", error.Message)));

        void SwitchTo(string made)
        {
            SwitchSolution(made);
            Notify(Tones.Good, "solution.migrated", Path.GetFileName(made), Path.GetFileName(from));
        }
    }

    // ---- What is dragged in the tree

    private (SolutionNode Node, (float X, float Y) From, bool Moves)? _draggedNode;

    /// <summary>Follows a project or folder that is pulled to another place in its solution.</summary>
    private void DragInTree(Ui ui, SolutionNode node)
    {
        var pointer = ui.PointerState();
        if (pointer.State == PointerState.PressedThisFrame && HasSolution && node.Kind is SolutionNodeKind.Project or SolutionNodeKind.Folder && ui.IsPointerOver(node.IdBytes))
            _draggedNode = (node, (pointer.Position.X, pointer.Position.Y), false);
        if (_draggedNode is not { Moves: true } drag || !ui.IsPointerWithin(node.IdBytes) || PlaceFor(drag.Node, node) is not { } place) return;
        if (ui.BoxOf(node.IdBytes, out var box)) ui.DropPreview("tree-drop"u8, box, DropHow.Into);
        if (pointer.State == PointerState.ReleasedThisFrame) LaterMove(drag.Node, place);
    }

    private void EndDragInTree(Ui ui)
    {
        if (_draggedNode is not { } drag) return;
        var pointer = ui.PointerState();
        if (pointer.State is not (PointerState.Pressed or PointerState.PressedThisFrame)) _draggedNode = null;
        else if (!drag.Moves && Math.Abs(pointer.Position.X - drag.From.X) + Math.Abs(pointer.Position.Y - drag.From.Y) > _metrics.DragDistance * _scale) _draggedNode = drag with { Moves = true };
    }

    /// <summary>The solution folder that something would go into where it is let go, or null where it cannot, or is there already.</summary>
    private string? PlaceFor(SolutionNode moved, SolutionNode over)
    {
        if (over.Kind is not (SolutionNodeKind.Solution or SolutionNodeKind.Folder or SolutionNodeKind.Project)) return null;
        var place = over.Kind == SolutionNodeKind.Solution ? string.Empty : FolderOf(over);
        if (moved.Kind == SolutionNodeKind.Project) return place == FolderOf(moved) ? null : place;
        var isInside = place == moved.SolutionFolder || place.StartsWith(moved.SolutionFolder + SolutionNode.Slash, StringComparison.Ordinal);
        return isInside || Under(place, moved.Name) == moved.SolutionFolder ? null : place;
    }

    private void LaterMove(SolutionNode node, string place) => Later(() => ChangeSolution([node.Kind == SolutionNodeKind.Project
        ? new SolutionChange(SolutionChangeKind.MoveProject, node.Path!, place) : new SolutionChange(SolutionChangeKind.MoveFolder, node.SolutionFolder, place)]));

    // ---- New files

    /// <summary>The project that a file or folder belongs to: the nearest one above it.</summary>
    private ProjectInfo? OwnerOf(string? path) => path is null ? null : _projects.Where(project => project.Path.Equals(path, StringComparison.OrdinalIgnoreCase) || IsWithin(path, Path.GetDirectoryName(project.Path)!))
        .MaxBy(static project => Path.GetDirectoryName(project.Path)!.Length);

    private void PickItem()
    {
        var (project, path) = (OwnerOf(TargetPath)!, TargetPath!);
        var folder = Directory.Exists(path) ? path : Path.GetDirectoryName(path)!;
        var items = _data.Projects.Items.Where(item => item.Needs is null || project.Packages.Any(package => item.Needs.Contains(package.Name, StringComparer.OrdinalIgnoreCase)));
        PickFrom("quick.items", items, item => (Word($"item.{item.Id}"), string.Empty), static _ => false, item =>
            AskForText(Word($"item.{item.Id}"), _locale.Format("dialog.nameHint", folder), item.Name, "dialog.create", name => CheckName(folder, FileOf(name), string.Empty), name => AddItem(project, item, Path.Combine(folder, FileOf(name)))));

        static string FileOf(string name) => name.Trim() is var trimmed && trimmed.EndsWith(CSharpExtension, StringComparison.OrdinalIgnoreCase) ? trimmed : trimmed + CSharpExtension;
    }

    private void AddItem(ProjectInfo project, ItemTemplate item, string path)
    {
        var values = new Dictionary<string, string>
        {
            ["name"] = ProjectPlans.NameOf(Path.GetFileNameWithoutExtension(path)),
            ["namespace"] = ProjectPlans.NamespaceOf(project.Namespace.Length > 0 ? project.Namespace : ProjectPlans.NameOf(project.Name), Path.GetDirectoryName(project.Path)!, Path.GetDirectoryName(path)!),
        };
        InBackground(() =>
        {
            const string Caret = "$caret$";
            var text = ProjectPlans.Fill(_data.Template(item.Text), values);
            var before = text.AsSpan(0, Math.Max(0, text.IndexOf(Caret, StringComparison.Ordinal)));
            ClosedFiles.Make(path, text.Replace(Caret, string.Empty, StringComparison.Ordinal));
            return new SourceLocation(path, before.Count('\n') + 1, before.Length - before.LastIndexOf('\n'));
        }, place =>
        {
            _filesAreFresh = false;
            MoveInTree(null, path);
            if (_watcher is null) RefreshProjects();
            NavigateTo(place);
        }, error => Notify(Tones.Bad, "note.failed", error.Message));
    }

    // ---- A project's name

    /// <summary>Renames a project, its folder where that has the same name, and what the others and the solution call it.</summary>
    private void RenameProject(string from, string name)
    {
        var home = Path.GetDirectoryName(from)!;
        var hasOwnFolder = Path.GetFileName(home).Equals(Path.GetFileNameWithoutExtension(from), StringComparison.OrdinalIgnoreCase);
        var newHome = hasOwnFolder ? Path.Combine(Path.GetDirectoryName(home)!, name) : home;
        var to = Path.Combine(newHome, name + Path.GetExtension(from));
        string[] others = [.. (_solution?.Projects ?? []).Select(static project => project.Path).Where(path => ProjectTarget.IsProject(path) && !path.Equals(from, StringComparison.OrdinalIgnoreCase))];
        var inside = _tabs.Where(tab => IsWithin(tab.Document.Path, home)).ToArray();
        AskToSave([.. inside.Where(static tab => tab.Document.IsModified)], () =>
        {
            if (HasSolution) AskForChanges([new SolutionChange(SolutionChangeKind.RenameProject, from, to)], Move);
            else Move([]);
        });

        void Move(FileChange[] changes)
        {
            var open = OpenTexts;
            InBackground(() =>
            {
                if (Path.Exists(to) || hasOwnFolder && Path.Exists(newHome)) throw new IOException(_locale.Format("page.taken", hasOwnFolder ? newHome : to));
                var follow = ProjectPlans.Rename(from, to, others.Where(File.Exists).Select(path => (path, ProjectPlans.TextOf(path, open))));
                if (hasOwnFolder) Directory.Move(home, newHome);
                try { File.Move(Path.Combine(newHome, Path.GetFileName(from)), to); }
                catch when (hasOwnFolder)
                {
                    Directory.Move(newHome, home);
                    throw;
                }

                return follow;
            }, follow =>
            {
                foreach (var tab in inside)
                {
                    RemoveTab(tab);
                    RequestDocumentOpen(tab.Document.Path.Equals(from, StringComparison.OrdinalIgnoreCase) ? to : Path.Combine(newHome, Path.GetRelativePath(home, tab.Document.Path)));
                }

                if (_workspaceProject == from) SwitchSolution(to);
                // The folder does not go back with the texts, so neither do they.
                ApplyProjectChanges([.. changes, .. follow], restores: true, keepsUndo: false);
            }, error => Notify(Tones.Bad, "note.failed", error.Message));
        }
    }

    // ---- The page of a project

    /// <param name="Circle">Why it cannot be referred to: the way back from it, or null.</param>
    private sealed record Referable(string Path, string Name, string? Circle);

    /// <summary>What is changed of a project on its page.</summary>
    private sealed class ProjectEdit(string path, Form form)
    {
        public string Path { get; } = path;
        public Form Form { get; } = form;
        /// <summary>What the project says itself.</summary>
        public Dictionary<string, string> Said { get; } = [];
        public HashSet<string> Referred { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Ticked { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Referable[] Others { get; set; } = [];

        public string[] ChangedProperties => [.. Said.Keys.Union(Form.Own.Keys).Where(id => Said.GetValueOrDefault(id) != Form.Own.GetValueOrDefault(id))];
        public bool HasOtherReferences => !Referred.SetEquals(Ticked);
    }

    private readonly Dictionary<string, ProjectEdit> _projectEdits = new(StringComparer.OrdinalIgnoreCase);

    private void ShowProject(string path, string group)
    {
        var id = $"properties:{path}";
        if (PageOf(id) is { } known)
        {
            if (group.Length > 0) known.Group = group;
            ShowPage(known);
            return;
        }

        var definitions = _data.Projects.Properties;
        var form = new Form(definitions);
        var edit = _projectEdits[path] = new ProjectEdit(path, form);
        var page = new Page(id, "project", PropertyWords, form)
        {
            Name = Path.GetFileNameWithoutExtension(path), Definitions = definitions, Group = group.Length > 0 ? group : definitions[0].Group, CanReset = true, IsReady = false, IsOfWorkspace = true,
            Answer = new PageAnswer("property.save", () => SaveProject(path)), Own = new() { [ReferenceGroup] = ui => DrawReferences(ui, edit) },
        };
        ShowPage(page);
        ReadProject(page, edit);
        form.Changed += _ => CheckProject(page, edit);
    }

    private static void CheckProject(Page page, ProjectEdit edit) => page.IsReady = edit.HasOtherReferences || edit.ChangedProperties.Length > 0;

    /// <summary>Shows what the project says at once, and what the rest comes to when that is found out.</summary>
    private void ReadProject(Page page, ProjectEdit edit)
    {
        var (path, open, projects) = (edit.Path, OpenTexts, _projects);
        var solution = _solution?.Projects ?? [];
        string[] names = [.. page.Definitions.Select(static definition => definition.Id)];
        InBackground(() =>
        {
            var text = new ProjectText(ProjectPlans.TextOf(path, open));
            var home = Path.GetDirectoryName(path)!;
            var said = names.Select(name => (name, Value: name == FrameworkProperty ? text.Frameworks : text.Property(name))).Where(static item => item.Value is not null).ToArray();
            string[] referred = [.. text.Items(ProjectPlans.ProjectReference).Select(item => Path.GetFullPath(item.Include, home))];
            var others = solution.Select(static project => project.Path).Concat(referred).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(other => ProjectTarget.IsProject(other) && !other.Equals(path, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase)
                .Select(other => new Referable(other, Path.GetFileNameWithoutExtension(other), ProjectPlans.CircleOf(path, other, projects) is { } way ? string.Join(" → ", way) : null)).ToArray();
            return (said, referred, others);
        }, found =>
        {
            foreach (var (name, value) in found.said)
            {
                edit.Said[name] = value!;
                edit.Form.Set(name, value!);
            }

            edit.Referred.UnionWith(found.referred);
            edit.Ticked.UnionWith(found.referred);
            edit.Others = found.others;
            CheckProject(page, edit);
            FillFields(page);
        }, error => page.Problem = error.Message);

        var root = _tree!.Root.Path;
        Await(async stop => await DotnetProperties.ReadAsync(await DotnetToolchain.ResolveAsync(root, stop).ConfigureAwait(false), path, [.. names, "TargetFrameworks"], stop).ConfigureAwait(false), values =>
        {
            SuggestValues(page, edit.Form, names.Select(name => (name, name == FrameworkProperty && values.GetValueOrDefault("TargetFrameworks") is { Length: > 0 } several ? several : values.GetValueOrDefault(name, string.Empty))));
        }, error => Log("note.failed", error.Message), _hostStop?.Token ?? _stop.Token);
    }

    private void SaveProject(string path)
    {
        var (edit, page) = (_projectEdits[path], PageOf($"properties:{path}")!);
        var changed = edit.ChangedProperties.Select(id => (Id: id, Value: edit.Form.Own.GetValueOrDefault(id))).ToArray();
        string[] added = [.. edit.Ticked.Except(edit.Referred, StringComparer.OrdinalIgnoreCase)], removed = [.. edit.Referred.Except(edit.Ticked, StringComparer.OrdinalIgnoreCase)];
        WithSavedProjects(() =>
        {
            var open = OpenTexts;
            InBackground(() => ProjectPlans.ChangeOf(path, ProjectPlans.TextOf(path, open), text =>
            {
                var home = Path.GetDirectoryName(path)!;
                foreach (var (id, value) in changed)
                    if (id == FrameworkProperty) text.Frameworks = value;
                    else text.SetProperty(id, value);
                foreach (var item in text.Items(ProjectPlans.ProjectReference).ToArray())
                    if (removed.Contains(Path.GetFullPath(item.Include, home), StringComparer.OrdinalIgnoreCase)) text.RemoveItem(ProjectPlans.ProjectReference, item.Include);
                foreach (var other in added) text.AddItem(ProjectPlans.ProjectReference, Path.GetRelativePath(home, other));
            }), change =>
            {
                foreach (var (id, value) in changed)
                    if (value is null) edit.Said.Remove(id);
                    else edit.Said[id] = value;
                edit.Referred.UnionWith(added);
                edit.Referred.ExceptWith(removed);
                CheckProject(page, edit);
                if (change is not null) ApplyProjectChanges([change], added.Length + removed.Length > 0 || changed.Any(static item => item.Id == FrameworkProperty), () => Notify(Tones.Good, "property.saved", page.Name));
            }, error => Notify(Tones.Bad, "note.failed", error.Message));
        });
    }

    private void DrawReferences(Ui ui, ProjectEdit edit)
    {
        SayWrapped(ui, Word("property.referencesHint"));
        ui.Empty(new Declaration { Height = Sizing.Fixed(ui.Sizes.Normal) });
        if (edit.Others.Length == 0) Say(ui, Word("property.noReferences"), Inks.DimText);
        foreach (var other in edit.Others)
        {
            ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Fixed(_metrics.QuickRowHeight), Padding = Padding.Xy(ui.Sizes.Normal, 0), Gap = ui.Sizes.Normal, AlignY = AlignY.CenterY });
            var isTicked = edit.Ticked.Contains(other.Path);
            // One that is there may always go; it is only new ones that may not close a circle.
            if (other.Circle is null || isTicked)
            {
                if (ui.Checkbox(_text.Id("reference", other.Path), ref isTicked, _text[other.Name])) LaterTick(edit, other.Path, isTicked);
            }
            else
            {
                DrawIcon(ui, "warning", _metrics.ToolIcon, ui.Ink(Inks.DisabledText));
                Say(ui, other.Name, Inks.DisabledText);
                SayFitting(ui, CircleText(other), ui.Ink(Inks.DisabledText));
            }

            ui.Close();
        }
    }

    private readonly Dictionary<Referable, string> _circleTexts = [];
    private string CircleText(Referable other) => _circleTexts.TryGetValue(other, out var text) ? text : _circleTexts[other] = _locale.Format("property.circle", other.Circle);

    private void LaterTick(ProjectEdit edit, string path, bool isTicked) => Later(() =>
    {
        if (isTicked) edit.Ticked.Add(path);
        else edit.Ticked.Remove(path);
        CheckProject(PageOf($"properties:{edit.Path}")!, edit);
    });
}
