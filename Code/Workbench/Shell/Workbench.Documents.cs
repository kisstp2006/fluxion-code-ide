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
    private readonly List<DocumentTab> _tabs = [];
    private readonly HashSet<string> _openingPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _savingPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<SourceLocation> _placesBack = [];
    private readonly List<SourceLocation> _placesForward = [];
    private (SourceLocation Location, int Length)? _navigation;
    private WorkspaceTree? _tree;
    private WorkspaceWatcher? _watcher;
    private ExcludedFolders _excluded = new([]);
    private string _excludedText = string.Empty;
    private CancellationTokenSource _workspaceStop = new();
    private (uint Id, DialogPurpose Purpose)? _fileDialog;
    private int _untitledCount;

    private enum DialogPurpose { File, Folder, Compare }

    /// <summary>An open file with what the shell keeps of it.</summary>
    private sealed class DocumentTab
    {
        public DocumentTab(EditorDocument document, LanguageDefinition? language, string? root)
        {
            Document = document;
            Language = language;
            Name = Path.GetFileName(document.Path);
            Id = Pin($"document:{document.Path}");
            CloseId = Pin($"document:{document.Path}:close");
            EncodingName = document.EncodingName;
            var shown = root is not null && !document.IsUntitled && IsWithin(document.Path, root) ? Path.GetRelativePath(root, document.Path) : document.Path;
            Crumbs = shown.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        }

        public EditorDocument Document { get; }
        public LanguageDefinition? Language { get; }
        public string Name { get; }
        public byte[] Id { get; }
        public byte[] CloseId { get; }
        public string EncodingName { get; }
        public string[] Crumbs { get; }
        public bool HasChangedOnDisk { get; set; }
        /// <summary>What was picked for the file here, over what it says itself.</summary>
        public FileIndentation Indentation { get; set; }
        /// <summary>The revision last coloured without the compiler, or -1.</summary>
        public long LexedRevision { get; set; } = -1;
        public bool HasCompilerColors { get; set; }
        /// <summary>The text of the last commit, or null where the file is not in one.</summary>
        public LineComparison? Committed { get; set; }
        /// <summary>What it is shown beside, if it is.</summary>
        public Comparison? Compared { get; set; }
        /// <summary>The changes that are shown, and are stepped through and reverted.</summary>
        public LineComparison? ShownLines => Compared?.Lines ?? Committed;

        private static byte[] Pin(string text)
        {
            var bytes = GC.AllocateUninitializedArray<byte>(Encoding.UTF8.GetByteCount(text), pinned: true);
            Encoding.UTF8.GetBytes(text, bytes);
            return bytes;
        }
    }

    private DocumentTab? _active;

    /// <summary>The tab being edited, if there is one.</summary>
    private DocumentTab? ActiveTab => _active;

    private DocumentTab? TabOf(string? path) => path is null ? null : _tabs.Find(tab => tab.Document.Path.Equals(path, StringComparison.OrdinalIgnoreCase));

    private DocumentTab AddTab(EditorDocument document)
    {
        var tab = new DocumentTab(document, _data.LanguageOf(Path.GetFileName(document.Path)), _tree?.Root.Path);
        _tabs.Insert(_active is null ? _tabs.Count : _tabs.IndexOf(_active) + 1, tab);
        Activate(tab);
        return tab;
    }

    private void Activate(DocumentTab? tab)
    {
        _settingsShown = false;
        _active = tab;
        ClearLanguagePopup();
        if (tab is not null && !ReferenceEquals(_editor.Document, tab.Document)) _editor.SetDocument(tab.Document);
        if (tab is not null) ShowComparison(tab);
        FocusEditor();
        ApplyEditingRules();
        _outline = [];
        _outlineRevision = null;
        _problemsAreOld = true;
        UpdateFound();
        CompleteNavigation();
        ReadCommitted();
        UpdateTitle();
        _redrawRequested = true;
    }

    /// <summary>Reads the indentation of the open files again, after what tells it changed.</summary>
    private void ReadIndentations()
    {
        foreach (var tab in _tabs.Where(static tab => tab.Document is { IsReadOnly: false, IsUntitled: false }))
        {
            var (path, text) = (tab.Document.Path, tab.Document.Text);
            InBackground(() => EditorDocument.ReadIndentation(path, text), indentation =>
            {
                tab.Document.Indentation = indentation;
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

    private void StepTab(int by)
    {
        if (_active is null || _tabs.Count < 2) return;
        Activate(_tabs[(_tabs.IndexOf(_active) + by + _tabs.Count) % _tabs.Count]);
    }

    private void FocusEditor()
    {
        if (_active is not null && !_settingsShown) _editor.FocusSource();
        else _editor.Interface.ClearFocus();
    }

    // ---- Opening and closing

    private void RequestDialog(DialogPurpose purpose)
    {
        if (_fileDialog is not null) return;
        var folder = purpose == DialogPurpose.Folder;
        try
        {
            _fileDialog = (_context.OpenDialog(new PlatformDialogOptions
            {
                Window = _window, Title = Word(folder ? "dialog.openFolder" : "dialog.openFile"), Folder = folder, InitialFolder = _tree?.Root.Path,
                Filters = folder ? [] : [.. _layout.OpenFilters.Select(filter => new FileFilter(Word(filter.Key), filter.Value))],
            }), purpose);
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
        if (purpose == DialogPurpose.Folder) OpenWorkspace(selected);
        else if (purpose == DialogPurpose.Compare) CompareWithFile(selected);
        else RequestDocumentOpen(selected);
    }

    private void RequestDocumentOpen(string path)
    {
        path = Path.GetFullPath(path);
        if (ProjectTarget.IsSupported(path) && _workspaceProject is null) OpenWorkspace(Path.GetDirectoryName(path)!, path);
        else if (Directory.Exists(path)) OpenWorkspace(path);
        else if (TabOf(path) is { } open) Activate(open);
        else if (_openingPaths.Add(path)) OpenDocument(path);
    }

    private void OpenDocument(string path)
    {
        var activity = Word("status.opening");
        BeginActivity(activity);
        InBackground(() => EditorDocument.Open(path), document =>
        {
            EndOpening();
            if (TabOf(document.Path) is { } known) Activate(known);
            else AddTab(document);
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

    private void CloseTab(DocumentTab tab) => AskToSave(tab.Document.IsModified ? [tab] : [], () => RemoveTab(tab));

    private void CloseTabs(DocumentTab[] tabs) => AskToSave([.. tabs.Where(tab => tab.Document.IsModified)], () =>
    {
        foreach (var tab in tabs) RemoveTab(tab);
    });

    private void RemoveTab(DocumentTab tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0) return;
        _tabs.RemoveAt(index);
        Log("note.closed", tab.Document.Path);
        _redrawRequested = true;
        if (tab == _otherTab) _otherTab = null;
        if (tab != _active) return;
        if (_otherTab is not null)
        {
            // Its side goes with it.
            ActivateSide(OtherSide);
            _otherTab = null;
            return;
        }

        if (_tabs.Count == 0) CloseFind();
        var isBehindSettings = _settingsShown;
        Activate(_tabs.Count == 0 ? null : _tabs[Math.Min(index, _tabs.Count - 1)]);
        _settingsShown = isBehindSettings;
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
                _savingPaths.Remove(from);
                if (task.Exception?.GetBaseException() is { } error)
                {
                    Notify(Tones.Bad, "note.saveFailed", tab.Name, error.Message);
                    return;
                }

                Log("note.saved", path);
                Renamed(tab);
                UserFileSaved(path);
                ReadIndentations();
                then?.Invoke();
            }), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        });
    }

    /// <summary>Gives a document that has another path now a tab with its name and its language.</summary>
    private void Renamed(DocumentTab tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0) return;
        var renamed = new DocumentTab(tab.Document, _data.LanguageOf(Path.GetFileName(tab.Document.Path)), _tree?.Root.Path) { Compared = tab.Compared, Indentation = tab.Indentation };
        _tabs[index] = renamed;
        _editor.Code.SetClassifications(tab.Document, []);
        _editor.Code.SetChanges(tab.Document, []);
        if (_otherTab == tab) _otherTab = renamed;
        if (_active == tab) Activate(renamed);
        _filesAreFresh = false;
        if (_tree?.Find(Path.GetDirectoryName(tab.Document.Path)!) is { IsLoaded: true } folder) LoadFolder(folder);
    }

    private void Save(DocumentTab[] tabs, Action? then = null)
    {
        // Each without a file is asked about before the rest is saved.
        if (Array.Find(tabs, static tab => tab.Document is { IsUntitled: true, IsModified: true }) is { } untitled)
        {
            SaveAs(untitled, () => Save([.. tabs.Where(tab => tab != untitled)], then));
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
            _savingPaths.Remove(path);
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

    private void OpenWorkspace(string path, string? project = null)
    {
        path = Path.GetFullPath(path);
        if (!Directory.Exists(path))
        {
            _session = _session with { RecentWorkspaces = [.. _session.RecentWorkspaces.Where(recent => !recent.Equals(path, StringComparison.OrdinalIgnoreCase))] };
            Notify(Tones.Bad, "note.openFailed", path, new DirectoryNotFoundException().Message);
            return;
        }

        _workspaceProject = project ?? FindProject(path);
        _framework = null;
        _startup = null;
        _showsProjects = false;
        _tree = new WorkspaceTree(path);
        _session = _session.WithRecent(path);
        Log("note.workspace", path);
        RefreshWorkspace();
        ReloadLanguage();
        UpdateTitle();
    }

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
        var excluded = _settings.Text("files.excluded");
        if (_excludedText != excluded)
        {
            _excludedText = excluded;
            _excluded = ExcludedFolders.Parse(excluded);
            RefreshWorkspace();
        }
        else if (_settings.IsOn("files.watch") != _watcher is not null) Watch();

        if (_configuration == _settings.Text(ConfigurationSetting)) return;
        var isFirst = _configuration.Length == 0;
        _configuration = _settings.Text(ConfigurationSetting);
        if (!isFirst) ReloadLanguage();
    }

    private void DiskChanged(WorkspaceChanges changes)
    {
        if (_tree is not { } tree) return;
        TellService(changes);
        RefreshGit();
        if (changes.Everything) RefreshWorkspace();
        if (changes.Everything || changes.Files.Any(static path => Path.GetFileName(path.AsSpan()).Equals(EditorConfig.FileName, StringComparison.OrdinalIgnoreCase))) ReadIndentations();
        if (changes.Folders.Count > 0) _filesAreFresh = false;
        foreach (var folder in changes.Folders)
            if (tree.Find(folder) is { IsLoaded: true, IsLoading: false } node) LoadFolder(node);
        foreach (var tab in _tabs)
        {
            if (tab.Document.IsReadOnly || !changes.Everything && !changes.Files.Contains(tab.Document.Path)) continue;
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
        var (excluded, stop) = (_excluded, _workspaceStop.Token);
        InBackground(() => WorkspaceTree.ReadChildren(node, excluded, stop), children => tree.SetChildren(node, children), error =>
        {
            if (stop.IsCancellationRequested) return;
            tree.SetChildren(node, [], error.Message);
            Log("explorer.unreadable", node.Path, error.Message);
        }, stop);
    }

    private void ToggleFolder(WorkspaceNode node)
    {
        node.IsExpanded = !node.IsExpanded;
        if (node.IsExpanded && node is { IsLoaded: false, IsLoading: false }) LoadFolder(node);
        _tree!.RebuildVisibleNodes();
    }

    private static string? FindProject(string root) => ((string[])["*.slnx", "*.sln", "*.csproj"])
        .SelectMany(pattern => Directory.EnumerateFiles(root, pattern).Order(StringComparer.OrdinalIgnoreCase)).FirstOrDefault();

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
        RequestDocumentOpen(path);
    }));

    private void CreateFolder() => AskForName(Word("dialog.newFolder"), TargetFolder!, string.Empty, "dialog.create",
        path => ChangeDisk(path, () => Directory.CreateDirectory(path)));

    private void RenameTarget()
    {
        if (TargetPath is not { } from) return;
        var name = Path.GetFileName(from);
        AskForName(_locale.Format("dialog.renameTitle", name), Path.GetDirectoryName(from)!, name, "dialog.rename", to =>
        {
            var inside = _tabs.Where(tab => IsWithin(tab.Document.Path, from)).ToArray();
            AskToSave([.. inside.Where(tab => tab.Document.IsModified)], () => ChangeDisk(to, () =>
            {
                if (Directory.Exists(from)) Directory.Move(from, to);
                else File.Move(from, to);
                foreach (var tab in inside)
                {
                    RemoveTab(tab);
                    RequestDocumentOpen(tab.Document.Path.Equals(from, StringComparison.OrdinalIgnoreCase) ? to : Path.Combine(to, Path.GetRelativePath(from, tab.Document.Path)));
                }
            }));
        });
    }

    private void DeleteTarget()
    {
        if (TargetPath is not { } path) return;
        Ask(new Question(_locale.Format("dialog.deleteTitle", Path.GetFileName(path)), Word("dialog.deleteHint"),
        [
            new Answer("dialog.delete", () => ChangeDisk(path, () =>
            {
                Places.Trash(path);
                foreach (var tab in _tabs.Where(tab => IsWithin(tab.Document.Path, path)).ToArray()) RemoveTab(tab);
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
            if (_active is not { Document: { IsReadOnly: false, IsUntitled: false } } tab) return null;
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
        if (_navigation is not { } wanted || !wanted.Location.Path.Equals(_active?.Document.Path, StringComparison.OrdinalIgnoreCase)) return;
        _navigation = null;
        _editor.GoTo(wanted.Location.Line, wanted.Location.Column);
        if (wanted.Length == 0) return;
        var start = _editor.Document.Buffer.Caret;
        _editor.Code.Show(start, Math.Min(start + wanted.Length, _editor.Document.Buffer.Length));
    }

    // ---- The session

    private void RestoreLayout()
    {
        _sideWidth = _session.SideWidth ?? _metrics.SideWidth;
        _panelHeight = _session.PanelHeight ?? _metrics.PanelHeight;
        _sideView = _session.SideView ?? ExplorerView;
        _sideBarShown = _session.SideBarShown;
        _panel = _session.PanelView is { } panel && _layout.Panels.Contains(panel) ? panel : ProblemsPanel;
        _panelShown = _session.PanelShown;
    }

    private void RestoreFiles()
    {
        if (_tree is null || !_tree.Root.Path.Equals(_session.Workspace, StringComparison.OrdinalIgnoreCase) || !_settings.IsOn("files.restoreSession")) return;
        var files = _session.Files.Where(file => File.Exists(file.Path) && TabOf(file.Path) is null).ToArray();
        var active = _active?.Document.Path ?? _session.ActiveFile;
        InBackground(() => files.Select(file => (file, Document: TryOpen(file.Path))).Where(item => item.Document is not null).ToArray(), opened =>
        {
            foreach (var (file, document) in opened)
            {
                if (TabOf(file.Path) is not null) continue;
                var offset = document!.OffsetAt(file.Line, file.Column);
                document.Buffer.Select(offset, offset);
                _active = _tabs.LastOrDefault();
                AddTab(document);
                _editor.Code.Show(offset, offset);
            }

            if (TabOf(active) is { } tab) Activate(tab);
        });

        static EditorDocument? TryOpen(string path)
        {
            try { return EditorDocument.Open(path); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or DecoderFallbackException) { return null; }
        }
    }

    internal void SaveSession()
    {
        var session = _session with
        {
            Workspace = _tree?.Root.Path, Project = _workspaceProject, ActiveFile = _active?.Document.Path, SideView = _sideView, SideBarShown = _sideBarShown,
            PanelView = _panel, PanelShown = _panelShown, SideWidth = _sideWidth, PanelHeight = _panelHeight,
            Files = [.. _tabs.Where(tab => !tab.Document.IsReadOnly && !tab.Document.IsUntitled).Select(tab =>
            {
                var (line, column) = tab.Document.PositionAt(tab.Document.Buffer.Caret);
                return new OpenFile(tab.Document.Path, line, column);
            })],
        };
        try
        {
            session.Save(_data);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log("note.failed", error.Message);
        }
    }
}
