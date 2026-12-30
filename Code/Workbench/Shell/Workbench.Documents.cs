// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.EditorCore.Languages;
using Fluxion.Code.EditorCore.Text;
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Code.Workbench.Workspace;
using Fluxion.Platform;
using Fluxion.RendererCore.UI;
using PlatformDialogOptions = Fluxion.Platform.DialogOptions;

namespace Fluxion.Code.Workbench.Shell;

public sealed partial class Workbench
{
    private const int MostPlaces = 100;
    /// <summary>The files that are being read, and whether each is only to be looked at.</summary>
    private readonly Dictionary<string, bool> _openingPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _savingPaths = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>What goes on once a file that is being written is written.</summary>
    private readonly Queue<Action> _afterSaving = [];
    private readonly List<SourceLocation> _placesBack = [];
    private readonly List<SourceLocation> _placesForward = [];
    private (SourceLocation Location, int Length)? _navigation;
    private WorkspaceTree? _tree;
    private WorkspaceWatcher? _watcher;
    private ExcludedFolders _excluded = new([]);
    private string _excludedText = string.Empty;
    private FileNesting _nesting = FileNesting.Parse(string.Empty);
    private string _nestingText = string.Empty;
    private CancellationTokenSource _workspaceStop = new();
    private (uint Id, DialogPurpose Purpose)? _fileDialog;
    private Action<string>? _dialogPicked;
    private int _untitledCount;

    private enum DialogPurpose { File, Folder, Solution, Compare, Project, Pick, Profile }

    /// <summary>Reads the indentation of the open files again, after what tells it changed.</summary>
    private void ReadStyles()
    {
        foreach (var tab in _tabs.Where(static tab => tab.Document is { IsReadOnly: false, IsUntitled: false }))
        {
            var (path, text) = (tab.Document.Path, tab.Document.Text);
            InBackground(() => FileStyle.Read(path, text), style =>
            {
                tab.Document.Style = style;
                ApplyEditingRules();
                _redrawRequested = true;
            });
        }
    }

    private void PickIndentation()
    {
        int[] widths = [2, 3, 4, 8];
        FileIndentation[] choices = [default, .. widths.Select(static width => new FileIndentation(false, width)), .. widths.Select(static width => new FileIndentation(true, width))];
        var tab = ActiveTab!;
        PickFrom("quick.indentation", choices, choice => (choice.UsesTabs is null ? Word("quick.indentationOfFile") : DescribeIndentation(choice.UsesTabs.Value, choice.Width!.Value), string.Empty), choice => choice == tab.Indentation, choice =>
        {
            tab.Indentation = choice;
            ApplyEditingRules();
        });
    }

    private string DescribeIndentation(bool usesTabs, int width) => _locale.Format(usesTabs ? "status.tabs" : "status.spaces", width);

    // ---- Opening and closing

    /// <param name="picked">What is done with the answer, where it is not opened.</param>
    private void RequestDialog(DialogPurpose purpose, Action<string>? picked = null)
    {
        if (_fileDialog is not null) return;
        var folder = purpose is DialogPurpose.Folder or DialogPurpose.Pick;
        var (title, filters) = purpose switch
        {
            DialogPurpose.Folder => ("dialog.openFolder", []),
            DialogPurpose.Pick => ("dialog.pickFolder", []),
            DialogPurpose.Project => ("dialog.addProject", _layout.ProjectFilters),
            DialogPurpose.Solution => ("dialog.openSolution", _layout.SolutionFilters),
            DialogPurpose.Profile => ("profile.import", _layout.ProfileFilters),
            _ => ("dialog.openFile", _layout.OpenFilters),
        };
        try
        {
            _fileDialog = (_context.OpenDialog(new PlatformDialogOptions
            {
                Window = _window, Title = Word(title), Folder = folder, InitialFolder = _tree?.Root.Path,
                Filters = [.. filters.Select(filter => new FileFilter(Word(filter.Key), filter.Value))],
            }), purpose);
            _dialogPicked = picked;
        }
        catch (PlatformException failed)
        {
            Notify(Tones.Bad, "note.failed", failed.Message);
        }
    }

    private void FileDialogClosed(string? selected)
    {
        var purpose = _fileDialog!.Value.Purpose;
        _fileDialog = null;
        if (selected is null) return;
        if (_dialogPicked is { } picked)
        {
            _dialogPicked = null;
            picked(selected);
            return;
        }

        if (purpose == DialogPurpose.Compare) CompareWithFile(selected);
        else RequestOpen(selected);
    }

    /// <param name="isPreview">Whether it is only looked at: the next one that is takes its tab.</param>
    private void RequestDocumentOpen(string path, bool isPreview = false)
    {
        path = Path.GetFullPath(path);
        if (TabOf(path) is { } open)
        {
            Activate(open);
            if (!isPreview) Keep(open);
        }
        else if (_openingPaths.TryGetValue(path, out var wasPreview)) _openingPaths[path] = wasPreview && isPreview;
        else
        {
            _openingPaths.Add(path, isPreview);
            OpenDocument(path);
        }
    }

    /// <summary>Opens what was clicked in the explorer. Two clicks open it for good.</summary>
    private void OpenClicked(string path, int happened) =>
        RequestDocumentOpen(path, isPreview: (happened & NodeFlags.Double) == 0 && _settings.IsOn("files.previewTab"));

    private void OpenDocument(string path)
    {
        var activity = Word("status.opening");
        var turn = _workspaceTurn;
        BeginActivity(activity);
        InBackground(() => EditorDocument.Open(path), document =>
        {
            var isPreview = _openingPaths.GetValueOrDefault(path);
            EndOpening();
            if (turn != _workspaceTurn) return;
            if (TabOf(document.Path) is { } known) Activate(known);
            else AddTab(document, isPreview);
            Log("note.opened", document.Path);
        }, error =>
        {
            EndOpening();
            if (_navigation?.Location.Path.Equals(path, StringComparison.OrdinalIgnoreCase) == true) _navigation = null;
            Notify(Tones.Bad, "note.openFailed", path, error.Message);
        });

        void EndOpening()
        {
            _openingPaths.Remove(path);
            EndActivity(activity);
        }
    }

    // ---- Saving

    private void CreateUntitled() => AddTab(EditorDocument.CreateUntitled(_locale.Format("file.untitledName", ++_untitledCount)));

    private void SaveAs(DocumentTab tab, Action? then = null)
    {
        var document = tab.Document;
        var initial = document.IsUntitled ? Path.Combine(_tree?.Root.Path ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), document.Path + ".txt") : document.Path;
        AskForPath(_locale.Format("dialog.saveAsTitle", tab.Name), initial, "dialog.save", path =>
        {
            if (TabOf(path) is { } open && open != tab)
            {
                // Its text is what is written over: it may not stay open with another.
                Notify(Tones.Bad, "note.isOpen", open.Name);
                return;
            }

            if (!_savingPaths.Add(document.Path)) return;
            var from = document.Path;
            var activity = Word("status.saving");
            BeginActivity(activity);
            Task save;
            try { save = document.SaveAsAsync(path, _stop.Token); }
            catch (Exception error) { save = Task.FromException(error); }
            _ = save.ContinueWith(task => Post(() =>
            {
                EndActivity(activity);
                EndSaving(from);
                if (task.Exception?.GetBaseException() is { } error)
                {
                    Notify(Tones.Bad, "note.saveFailed", tab.Name, error.Message);
                    return;
                }

                Log("note.saved", path);
                Renamed(tab);
                UserFileSaved(path);
                ReadStyles();
                then?.Invoke();
            }), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        });
    }

    /// <summary>Has a document that has another path now go by its new name, and in its new language.</summary>
    private void Renamed(DocumentTab file)
    {
        var index = _tabs.IndexOf(file);
        if (index < 0) return;
        var renamed = _tabs[index] = new DocumentTab(file.Document, _data.LanguageOf(Path.GetFileName(file.Document.Path)), _tree?.Root.Path) { Indentation = file.Indentation };
        _editor.Code.SetClassifications(file.Document, []);
        _editor.Code.SetChanges(file.Document, []);
        foreach (var (side, tab) in PlacesOf(file).ToArray())
        {
            var again = new SideTab(side, renamed) { Compared = tab.Compared, Rendered = tab.Rendered };
            if (renamed.Language is not { HasPreview: true }) CloseMarkdown(side.Window, again);
            side.Tabs[side.Tabs.IndexOf(tab)] = again;
            if (side.FileTab == tab) side.FileTab = again;
            if (side.Front == tab) SetFront(side, again);
        }

        _filesAreFresh = false;
        if (_tree?.Find(Path.GetDirectoryName(file.Document.Path)!) is { IsLoaded: true } folder) LoadFolder(folder);
    }

    private void Save(DocumentTab[] tabs, Action? then = null)
    {
        // Each without a file is asked about before the rest is saved.
        if (Array.Find(tabs, static tab => tab.Document is { IsUntitled: true, IsModified: true }) is { } untitled)
        {
            SaveAs(untitled, () => Save([.. tabs.Where(tab => tab != untitled)], then));
            return;
        }

        // One that is being written may have been changed since, which what comes then would lose.
        if (then is not null && tabs.Any(tab => tab.Document.IsModified && _savingPaths.Contains(tab.Document.Path)))
        {
            _afterSaving.Enqueue(() => Save(tabs, then));
            return;
        }

        var waiting = tabs.Where(tab => tab.Document.IsModified && !tab.Document.IsReadOnly && _savingPaths.Add(tab.Document.Path)).ToArray();
        var left = waiting.Length;
        var allSaved = true;
        if (left == 0)
        {
            then?.Invoke();
            return;
        }

        var activity = Word("status.saving");
        BeginActivity(activity);
        foreach (var tab in waiting)
        {
            // The text is taken now, on this thread; the disk is written on another.
            Task save;
            try { save = tab.Document.SaveAsync(_stop.Token); }
            catch (Exception error) { save = Task.FromException(error); }
            _ = save.ContinueWith(task => Post(() => Saved(tab, task.Exception?.GetBaseException())), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        void Saved(DocumentTab tab, Exception? error)
        {
            var path = tab.Document.Path;
            EndSaving(path);
            if (error is null)
            {
                tab.HasChangedOnDisk = false;
                Log("note.saved", path);
                UserFileSaved(path);
            }
            else
            {
                allSaved = false;
                InBackground(tab.Document.HasChangedOnDisk, changed => tab.HasChangedOnDisk |= changed);
                Notify(Tones.Bad, "note.saveFailed", tab.Name, error.Message);
            }

            if (--left > 0) return;
            EndActivity(activity);
            if (allSaved) then?.Invoke();
        }
    }

    /// <summary>Lets a file be written again, and has what waited for it go on after what is being done now.</summary>
    private void EndSaving(string path)
    {
        _savingPaths.Remove(path);
        while (_afterSaving.TryDequeue(out var action)) Post(action);
    }

    // What the settings say of when files save themselves.
    private const string SavesAfterRest = "rest", SavesWhenLeft = "leave", NeverSaves = "never";
    private Timer? _saveTimer;

    /// <summary>Has the changed files saved once the keys rest, where that is wanted.</summary>
    private void QueueSaving()
    {
        var isWanted = _settings.Text("files.autoSave") == SavesAfterRest;
        var isNew = false;
        foreach (var tab in _tabs)
        {
            if (tab.AwaitedRevision == tab.Document.Revision || !SavesByItself(tab) || !isWanted && !IsScratch(tab.Document.Path)) continue;
            tab.AwaitedRevision = tab.Document.Revision;
            isNew = true;
        }

        if (!isNew) return;
        _saveTimer ??= new Timer(_ => Post(SaveUnasked));
        _saveTimer.Change(TimeSpan.FromSeconds(_settings.Number("files.autoSaveRest")), Timeout.InfiniteTimeSpan);
    }

    /// <summary>Whether a file can be saved without a question: it has a name, and nobody else wrote it.</summary>
    private static bool SavesByItself(DocumentTab tab) => tab.Document is { IsModified: true, IsUntitled: false, IsReadOnly: false } && !tab.HasChangedOnDisk;

    /// <summary>Whether a file is saved without a question when its time comes.</summary>
    private bool SavesUnasked(DocumentTab tab) => SavesByItself(tab) && (_settings.Text("files.autoSave") != NeverSaves || IsScratch(tab.Document.Path));

    private void SaveUnasked() => Save([.. _tabs.Where(SavesUnasked)]);

    private void Reload(DocumentTab tab)
    {
        var revision = tab.Document.Revision;
        InBackground(() => EditorDocument.Open(tab.Document.Path), fresh =>
        {
            // What was typed while the file was read is not thrown away unasked.
            if (tab.Document.Revision != revision)
            {
                tab.HasChangedOnDisk = true;
                return;
            }

            tab.Document.TakeOver(fresh);
            tab.HasChangedOnDisk = false;
            Log("note.reloaded", tab.Document.Path);
        }, error => Notify(Tones.Bad, "note.openFailed", tab.Name, error.Message));
    }

    private void KeepMine(DocumentTab tab)
    {
        tab.HasChangedOnDisk = false;
        InBackground(() =>
        {
            tab.Document.KeepOverDisk();
            return tab;
        }, static _ => { });
    }

    // ---- The workspace

    /// <summary>Reads the folder again from nothing.</summary>
    private void RefreshWorkspace()
    {
        if (_tree is null) return;
        _workspaceStop.Cancel();
        _workspaceStop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _files = WorkspaceFileList.Empty;
        _filesAreFresh = _filesAreRead = false;
        (_searchResult, _searchRows, _searchStop) = (null, [], null);
        _tree = new WorkspaceTree(_tree.Root.Path);
        LoadFolder(_tree.Root);
        FindRepository();
        FindFluxionProject();
        Watch();
    }

    private void Watch()
    {
        _watcher?.Dispose();
        _watcher = null;
        if (_tree is null || !_settings.IsOn("files.watch")) return;
        try
        {
            _watcher = new WorkspaceWatcher(_tree.Root.Path, _excluded, changes => Post(() => DiskChanged(changes)));
        }
        catch (Exception error) when (error is IOException or ArgumentException)
        {
            Log("note.failed", error.Message);
        }
    }

    private void ApplyWorkspaceSettings()
    {
        var (excluded, nesting) = (_settings.Text("files.excluded"), _settings.Text("files.nesting"));
        if (_excludedText != excluded || _nestingText != nesting)
        {
            (_excludedText, _nestingText) = (excluded, nesting);
            (_excluded, _nesting) = (ExcludedFolders.Parse(excluded), FileNesting.Parse(nesting));
            RefreshWorkspace();
            BuildSolutionTree();
        }
        else if (_settings.IsOn("files.watch") != _watcher is not null) Watch();

        if (_usualConfiguration == _settings.Text(ConfigurationSetting)) return;
        var isFirst = _usualConfiguration.Length == 0;
        _usualConfiguration = _settings.Text(ConfigurationSetting);
        if (!isFirst && _pickedConfiguration is null) ReloadLanguage();
    }

    private void DiskChanged(WorkspaceChanges changes)
    {
        if (_tree is not { } tree) return;
        TellService(changes);
        RefreshGit();
        if (changes.Everything) RefreshWorkspace();
        if (Changed(EditorConfig.FileName)) ReadStyles();
        if (Changed(LaunchProfiles.FileName)) ReadLaunchProfiles();
        if (Changed(FluxionProject.FileName)) FindFluxionProject();
        if (changes.Folders.Count > 0) _filesAreFresh = false;
        foreach (var folder in changes.Folders)
            if (tree.Find(folder) is { IsLoaded: true, IsLoading: false } node) LoadFolder(node);
        CheckDisk(path => changes.Everything || changes.Files.Contains(path));

        bool Changed(string name) => changes.Everything || changes.Files.Any(path => Path.GetFileName(path.AsSpan()).Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Reads files again that somebody else wrote, but for those with changes of their own.</summary>
    private void CheckDisk(Func<string, bool> isMeant)
    {
        foreach (var tab in _tabs)
        {
            if (tab.Document.IsReadOnly || !isMeant(tab.Document.Path)) continue;
            InBackground(tab.Document.HasChangedOnDisk, changed =>
            {
                if (!changed) return;
                if (tab.Document.IsModified) tab.HasChangedOnDisk = true;
                else Reload(tab);
            });
        }
    }

    private void LoadFolder(WorkspaceNode node)
    {
        if (_tree is not { } tree) return;
        node.IsLoading = true;
        var (excluded, nesting, stop) = (_excluded, _nesting, _workspaceStop.Token);
        InBackground(() => WorkspaceTree.ReadChildren(node, excluded, nesting, stop), children => tree.SetChildren(node, children), error =>
        {
            if (stop.IsCancellationRequested) return;
            tree.SetChildren(node, [], error.Message);
            Log("explorer.unreadable", node.Path, error.Message);
        }, stop);
    }

    private void ToggleFolder(WorkspaceNode node)
    {
        node.IsExpanded = !node.IsExpanded;
        if (node.IsExpanded && node is { IsDirectory: true, IsLoaded: false, IsLoading: false }) LoadFolder(node);
        ShownFiles!.RebuildVisibleNodes();
    }

    private static bool IsWithin(string path, string folder)
    {
        var relative = Path.GetRelativePath(folder, path);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
    }

    // ---- Files made, renamed and deleted

    /// <summary>The folder a new file goes into: the one pointed at, or the one of the file that is.</summary>
    private string? TargetFolder => TargetPath is { } path && _tree is { } tree && IsWithin(path, tree.Root.Path)
        ? Directory.Exists(path) ? path : Path.GetDirectoryName(path) : _tree?.Root.Path;

    private void CreateFile() => AskForName(Word("dialog.newFile"), TargetFolder!, string.Empty, "dialog.create", path => ChangeDisk(path, () =>
    {
        using (new FileStream(path, FileMode.CreateNew)) { }
        MoveInTree(null, path);
        RequestDocumentOpen(path);
    }));

    private void CreateFolder() => AskForName(Word("dialog.newFolder"), TargetFolder!, string.Empty, "dialog.create",
        path => ChangeDisk(path, () =>
        {
            Directory.CreateDirectory(path);
            _madeFolders.Add(path);
            BuildSolutionTree();
        }));

    private void RenameTarget()
    {
        if (TargetPath is not { } from) return;
        var name = Path.GetFileName(from);
        AskForName(_locale.Format("dialog.renameTitle", name), Path.GetDirectoryName(from)!, name, "dialog.rename", to =>
        {
            var companions = _nesting.CompanionsOf(from, File.Exists).ToArray();
            var inside = _tabs.Where(tab => IsWithin(tab.Document.Path, from) || companions.Any(ending => tab.Document.Path.Equals(from + ending, StringComparison.OrdinalIgnoreCase))).ToArray();
            AskToSave([.. inside.Where(tab => tab.Document.IsModified)], () => ChangeDisk(to, () =>
            {
                // Nothing is moved unless all of it can be.
                if (!from.Equals(to, StringComparison.OrdinalIgnoreCase) && Array.Find(companions, ending => Path.Exists(to + ending)) is { } taken)
                    throw new IOException(_locale.Format("note.exists", Path.GetFileName(to + taken)));
                if (Directory.Exists(from)) Directory.Move(from, to);
                else File.Move(from, to);
                foreach (var ending in companions) File.Move(from + ending, to + ending);
                MoveInTree(from, to);
                foreach (var tab in inside)
                {
                    RemoveTab(tab);
                    RequestDocumentOpen(to + tab.Document.Path[from.Length..]);
                }
            }));
        });
    }

    private void DeleteTarget()
    {
        if (TargetPath is not { } path) return;
        string[] all = [path, .. _nesting.CompanionsOf(path, File.Exists).Select(ending => path + ending)];
        var hint = all.Length == 1 ? Word("dialog.deleteHint") : _locale.Format("dialog.deleteAlso", string.Join(", ", all[1..].Select(Path.GetFileName)));
        Ask(new Question(_locale.Format("dialog.deleteTitle", Path.GetFileName(path)), hint,
        [
            new Answer("dialog.delete", () => ChangeDisk(path, () =>
            {
                foreach (var gone in all) _options.Trash(gone);
                MoveInTree(path, null);
                foreach (var tab in _tabs.Where(tab => Array.Exists(all, gone => IsWithin(tab.Document.Path, gone))).ToArray()) RemoveTab(tab);
            }), IsDanger: true),
        ]));
    }

    private void ChangeDisk(string path, Action change)
    {
        try
        {
            change();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformException)
        {
            Notify(Tones.Bad, "note.failed", error.Message);
            return;
        }

        _filesAreFresh = false;
        if (_tree?.Find(Path.GetDirectoryName(path)!) is { IsLoaded: true } folder) LoadFolder(folder);
        // The project's list of files is another one now. The watcher tells of it, where there is one.
        if (_watcher is null && Path.GetExtension(path).Equals(CSharpExtension, StringComparison.OrdinalIgnoreCase)) RefreshProjects();
    }

    // ---- Places gone to

    private SourceLocation? CurrentPlace
    {
        get
        {
            if (ActiveTab is not { Document: { IsReadOnly: false, IsUntitled: false } } tab) return null;
            var (line, column) = tab.Document.PositionAt(tab.Document.Buffer.Caret);
            return new SourceLocation(tab.Document.Path, line, column);
        }
    }

    private void RememberPlace()
    {
        if (CurrentPlace is not { } place) return;
        _placesForward.Clear();
        Push(_placesBack, place);
    }

    private static void Push(List<SourceLocation> places, SourceLocation place)
    {
        if (places.Count == MostPlaces) places.RemoveAt(0);
        places.Add(place);
    }

    private void StepPlace(List<SourceLocation> from, List<SourceLocation> to)
    {
        if (from.Count == 0) return;
        if (CurrentPlace is { } place) Push(to, place);
        var target = from[^1];
        from.RemoveAt(from.Count - 1);
        GoTo(target, 0);
    }

    private void NavigateTo(SourceLocation location, int length = 0)
    {
        if (!File.Exists(location.Path) && TabOf(location.Path) is null) return;
        RememberPlace();
        GoTo(location, length);
    }

    private void GoTo(SourceLocation location, int length)
    {
        _navigation = (location, length);
        if (TabOf(location.Path) is { } open) Activate(open);
        else RequestDocumentOpen(location.Path);
    }

    private void CompleteNavigation()
    {
        if (_navigation is not { } wanted || !wanted.Location.Path.Equals(ActiveTab?.Document.Path, StringComparison.OrdinalIgnoreCase)) return;
        _navigation = null;
        _editor.GoTo(wanted.Location.Line, wanted.Location.Column);
        if (wanted.Length == 0) return;
        var start = _editor.Document.Buffer.Caret;
        _editor.Code.Show(start, Math.Min(start + wanted.Length, _editor.Document.Buffer.Length));
    }
}
