// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Workbench.Output;
using Fluxion.Code.Workbench.ProjectExplorer;
using Fluxion.Core.Graphics;
using Fluxion.Platform;
using Fluxion.RendererCore.UI;
using Event = Fluxion.Platform.Event;
using PlatformDialogOptions = Fluxion.Platform.DialogOptions;

namespace Fluxion.Code.Workbench.Shell;

public sealed record WorkbenchOptions
{
    public float DefaultExplorerWidth { get; init; } = 280;
    public float MinimumExplorerWidth { get; init; } = 190;
    public float MinimumEditorWidth { get; init; } = 360;
    public float DefaultBottomPanelHeight { get; init; } = 210;
    public float MinimumEditorPanelHeight { get; init; } = 150;
    public float MinimumBottomPanelHeight { get; init; } = 110;
    public float InitialEditorPanelRatio { get; init; } = 0.68f;
    public float QuickOpenWidth { get; init; } = 640;
    public float QuickOpenHeight { get; init; } = 520;
    public float QuickOpenHeightRatio { get; init; } = 0.72f;
    public float CommandPaletteWidth { get; init; } = 560;
    public float CommandPaletteMaximumHeight { get; init; } = 540;
    public float SearchMinimumWidth { get; init; } = 220;
    public float CompactToolbarWidth { get; init; } = 1150;
    public float MinimalToolbarWidth { get; init; } = 820;
    public float ActivityBarWidth { get; init; } = 44;
    public int IndentationWidth { get; init; } = 4;
    public ushort MinimumFontSize { get; init; } = 10;
    public ushort MaximumFontSize { get; init; } = 28;
    public WorkspaceSearchOptions FileSearch { get; init; } = new();
}

public sealed partial class Workbench : IDisposable
{
    private const uint FileIcon = 0;
    private const uint FolderIcon = 1;
    private const uint SaveIcon = 2;
    private const uint RunIcon = 3;
    private const uint RefreshIcon = 4;
    private static readonly byte[] QuickOpenId = "quick-open"u8.ToArray();
    private static readonly byte[] CommandSearchId = "command-search"u8.ToArray();
    private static readonly byte[] ExplorerId = "explorer"u8.ToArray();
    private static readonly byte[] ProblemsId = "problems"u8.ToArray();
    private static readonly byte[] OutputId = "output"u8.ToArray();
    private static readonly byte[] CloseTabTip = "Close tab"u8.ToArray();
    private static readonly PaletteItem[] PaletteItems =
    [
        new("command-open-file"u8.ToArray(), "Open File…  Ctrl+O"u8.ToArray(), "open file", PaletteCommand.OpenFile),
        new("command-open-folder"u8.ToArray(), "Open Folder…  Ctrl+Shift+O"u8.ToArray(), "open folder workspace", PaletteCommand.OpenFolder),
        new("command-save-all"u8.ToArray(), "Save All  Ctrl+Shift+S"u8.ToArray(), "save all", PaletteCommand.SaveAll),
        new("command-toggle-explorer"u8.ToArray(), "Toggle Explorer  Ctrl+B"u8.ToArray(), "toggle explorer project tree", PaletteCommand.ToggleExplorer),
        new("command-toggle-problems"u8.ToArray(), "Show Problems"u8.ToArray(), "problems diagnostics", PaletteCommand.ShowProblems),
        new("command-show-output"u8.ToArray(), "Show Output"u8.ToArray(), "output log", PaletteCommand.ShowOutput),
        new("command-toggle-theme"u8.ToArray(), "Toggle Theme"u8.ToArray(), "theme light dark", PaletteCommand.ToggleTheme),
        new("command-font-down"u8.ToArray(), "Decrease Editor Font"u8.ToArray(), "font size smaller", PaletteCommand.FontDown),
        new("command-font-up"u8.ToArray(), "Increase Editor Font"u8.ToArray(), "font size larger", PaletteCommand.FontUp),
        new("command-build"u8.ToArray(), "Build  F6"u8.ToArray(), "build compile", PaletteCommand.Build),
        new("command-run"u8.ToArray(), "Run  F5"u8.ToArray(), "run launch", PaletteCommand.Run),
        new("command-startup"u8.ToArray(), "Select Startup Project"u8.ToArray(), "run startup project choose", PaletteCommand.SelectStartup),
        new("command-stop"u8.ToArray(), "Stop  Shift+F5"u8.ToArray(), "cancel stop", PaletteCommand.Stop),
        new("command-restore"u8.ToArray(), "Restore Packages"u8.ToArray(), "restore packages", PaletteCommand.Restore),
        new("command-rebuild"u8.ToArray(), "Rebuild"u8.ToArray(), "rebuild compile", PaletteCommand.Rebuild),
        new("command-clean"u8.ToArray(), "Clean"u8.ToArray(), "clean output", PaletteCommand.Clean),
        new("command-test"u8.ToArray(), "Run Tests"u8.ToArray(), "test run", PaletteCommand.Test),
        new("command-reload-project"u8.ToArray(), "Reload C# Workspace"u8.ToArray(), "reload workspace cs project", PaletteCommand.ReloadProject),
        new("command-config"u8.ToArray(), "Switch Debug / Release"u8.ToArray(), "configuration debug release", PaletteCommand.SwitchConfiguration),
        new("command-framework"u8.ToArray(), "Cycle Target Framework"u8.ToArray(), "framework target context", PaletteCommand.SwitchFramework),
        new("command-completion"u8.ToArray(), "Show C# Completions  Ctrl+Space"u8.ToArray(), "code completion suggestions", PaletteCommand.Completion),
        new("command-definition"u8.ToArray(), "Go to Definition  F12"u8.ToArray(), "definition navigate", PaletteCommand.Definition),
        new("command-information"u8.ToArray(), "Show Symbol Information"u8.ToArray(), "hover symbol information", PaletteCommand.Inspect),
        new("command-signature"u8.ToArray(), "Show Parameter Help"u8.ToArray(), "signature parameter help", PaletteCommand.Signature),
        new("command-outline"u8.ToArray(), "Show Document Outline"u8.ToArray(), "outline symbols", PaletteCommand.Outline),
    ];

    private readonly Context _context;
    private readonly Window _window;
    private readonly GraphicsDevice _graphics;
    private readonly EditorView _editor;
    private readonly Action<Ui> _drawWorkbench;
    private readonly WorkbenchOptions _options;
    private readonly WorkbenchOutput _output = new();
    private readonly ConcurrentQueue<Action> _mainThreadActions = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly List<OpenDocumentTab> _documents = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly HashSet<string> _openingPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _savingPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _darkTheme;
    private readonly string _lightTheme;
    private string _configuration = "Debug";
    private WorkspaceTree _tree;
    private CancellationTokenSource? _searchCancellation;
    private IReadOnlyList<WorkspaceSearchResult> _searchResults = [];
    private bool _searchWasTruncated;
    private string _searchQuery = string.Empty;
    private byte[] _searchQueryBytes = [];
    private string _commandQuery = string.Empty;
    private int _selectedSearchIndex;
    private int _selectedCommandIndex;
    private string? _searchError;
    private string _workspaceRoot;
    private string? _workspaceProject;
    private string _workspaceStatus = "Ready";
    private string? _notice;
    private float _explorerWidth;
    private float _editorPaneHeight;
    private float _logicalWidth;
    private float _logicalHeight;
    private uint? _openDialog;
    private DialogKind _dialogRequest;
    private byte? _cursor;
    private bool _redrawRequested = true;
    private bool _leftButtonDown;
    private bool _explorerVisible = true;
    private bool _bottomPanelVisible = true;
    private bool _showProblems;
    private bool _quickOpenVisible;
    private bool _commandPaletteVisible;
    private bool _lightThemeActive;
    private ushort _fontSize;
    private byte[] _fontSizeLabel;
    private byte[] _workspaceName;
    private TimeSpan _previousFrame;

    public Workbench(Context context, Window window, GraphicsDevice graphics, EditorView editor, string workspaceRoot,
        string darkTheme, string lightTheme, WorkbenchOptions? options = null, ToolingPaths? tooling = null,
        string? workspaceProject = null)
    {
        _context = context;
        _window = window;
        _graphics = graphics;
        _editor = editor;
        _drawWorkbench = DrawWorkbench;
        _options = options ?? new WorkbenchOptions();
        _darkTheme = darkTheme;
        _lightTheme = lightTheme;
        _fontSize = editor.FontSize;
        _fontSizeLabel = Encoding.UTF8.GetBytes(_fontSize.ToString());
        _explorerWidth = _options.DefaultExplorerWidth;
        _workspaceRoot = Path.GetFullPath(workspaceRoot);
        _workspaceName = WorkspaceName();
        _workspaceProject = workspaceProject ?? FindWorkspaceProject(_workspaceRoot);
        _tooling = tooling;
        _tree = new WorkspaceTree(_workspaceRoot);
        _documents.Add(new OpenDocumentTab(editor.Document));
        _output.Add($"Workspace opened: {_workspaceRoot}");
        UpdateWorkspaceStatus();
        RequestDirectoryLoad(_tree.Root);
        ResetLanguageWorkspace();
    }

    public void Run()
    {
        var (pointerX, pointerY) = _context.CursorPos;
        _leftButtonDown = _context.MouseDown(MouseButton.Left);
        _editor.Interface.SetPointer((float)pointerX, (float)pointerY, _leftButtonDown);

        try
        {
            while (!_window.ShouldClose)
            {
                DrawPendingFrame();
                if (_redrawRequested) continue;

                var blinkInterval = _window.IsFocused && !_window.IsIconified && _editor.Interface.FocusedEdit(out _)
                    ? _context.CaretBlinkTimeMs
                    : 0;
                _context.PumpWait(blinkInterval > 0 ? (int)Math.Min(blinkInterval, int.MaxValue) : -1);
                if (blinkInterval > 0) _redrawRequested = true;
                while (_context.Poll(out var happened)) Handle(happened);
            }
        }
        finally
        {
            _stop.Cancel();
            _searchCancellation?.Cancel();
        }
    }

    internal void DrawPendingFrame()
    {
        DrainMainThreadActions();
        DrainBuildEvents();
        if (_redrawRequested && _window.IsIconified) _redrawRequested = false;
        if (!_redrawRequested) return;
        _redrawRequested = false;

        var now = _clock.Elapsed;
        var seconds = (float)(now - _previousFrame).TotalSeconds;
        _previousFrame = now;
        var scale = _window.ContentScale;
        var surfaceScale = Math.Max(scale.X, scale.Y);
        if (!float.IsFinite(surfaceScale) || surfaceScale <= 0)
            throw new InvalidOperationException("The window reported an invalid content scale.");

        var (width, height) = _window.FramebufferSize;
        _logicalWidth = width / surfaceScale;
        _logicalHeight = height / surfaceScale;
        _editor.UpdateDocumentStatus();
        _editor.BuildFrame(width, height, surfaceScale, seconds, _drawWorkbench);
        _graphics.DrawFrame();
        var pointer = _editor.Interface.PointerState();
        if (pointer.State is PointerState.PressedThisFrame or PointerState.ReleasedThisFrame)
            _editor.Interface.SetPointer(pointer.Position.X, pointer.Position.Y, _leftButtonDown);
        CaptureSearchText();
        RefreshTabLabels();
        QueueLiveAnalysis();
        UpdateWindowTextState();
    }

    private void DrawWorkbench(Ui ui)
    {
        DrawToolbar(ui);
        if (_commandPaletteVisible) DrawCommandPalette(ui);
        if (_quickOpenVisible && _searchQuery.Length != 0) DrawQuickOpenResults(ui);
        if (!_commandPaletteVisible && !_quickOpenVisible) DrawLanguagePopup(ui);

        ui.Open(new Declaration
        {
            Width = Sizing.Grow(),
            Height = Sizing.Grow(),
            Direction = Direction.LeftToRight,
            Gap = 0,
        });

        DrawActivityBar(ui);

        if (_explorerVisible)
        {
            var availableWidth = Math.Max(0, _logicalWidth - _options.ActivityBarWidth);
            var minimumLeft = Math.Min(_options.MinimumExplorerWidth, Math.Max(0, availableWidth - _options.MinimumEditorWidth));
            var maximumLeft = Math.Max(minimumLeft, availableWidth - _options.MinimumEditorWidth);
            _explorerWidth = Math.Clamp(_explorerWidth, minimumLeft, maximumLeft);
            ui.Open(new Declaration
            {
                Id = Str.Of("project-pane"u8),
                Width = Sizing.Fixed(_explorerWidth),
                Height = Sizing.Grow(),
                Direction = Direction.TopToBottom,
                Padding = Padding.All(ui.Sizes.Tight),
                Gap = ui.Sizes.Tight,
                BackgroundColor = ui.Ink((byte)Inks.Panel),
            });
            DrawProjectExplorer(ui);
            ui.Close();
            ui.Splitter("explorer-splitter"u8, ref _explorerWidth, minimumLeft, maximumLeft, vertical: false);
        }

        DrawEditorAndPanels(ui);
        ui.Close();
    }

    private void DrawActivityBar(Ui ui)
    {
        ui.Open(new Declaration
        {
            Width = Sizing.Fixed(_options.ActivityBarWidth), Height = Sizing.Grow(),
            Direction = Direction.TopToBottom, AlignX = AlignX.CenterX,
            Padding = Padding.All(ui.Sizes.Tight), Gap = ui.Sizes.Tight,
            BackgroundColor = ui.Ink((byte)Inks.Bar),
        });
        if (ui.IconButton("activity-explorer"u8, (ushort)Icon.Menu, _explorerVisible,
            new ButtonOptions { Tip = Str.Of("Explorer  Ctrl+B"u8) }))
        {
            _explorerVisible = !_explorerVisible;
            _redrawRequested = true;
        }
        if (ui.IconButton("activity-search"u8, (ushort)Icon.Search, _quickOpenVisible,
            new ButtonOptions { Tip = Str.Of("Open files  Ctrl+P"u8) })) OpenQuickSearch();
        if (ui.IconButton("activity-problems"u8, (ushort)Icon.Warning, _bottomPanelVisible && _showProblems,
            new ButtonOptions { Tip = Str.Of("Problems"u8) }))
        {
            _bottomPanelVisible = true;
            _showProblems = true;
            _redrawRequested = true;
        }
        if (ui.IconButton("activity-output"u8, (ushort)Icon.Info, _bottomPanelVisible && !_showProblems,
            new ButtonOptions { Tip = Str.Of("Output"u8) }))
        {
            _bottomPanelVisible = true;
            _showProblems = false;
            _redrawRequested = true;
        }
        ui.Close();
    }

    private void OpenQuickSearch()
    {
        _commandPaletteVisible = false;
        _quickOpenVisible = true;
        _searchQuery = string.Empty;
        _searchQueryBytes = [];
        _searchResults = [];
        _searchCancellation?.Cancel();
        _editor.Interface.SetTextValue(QuickOpenId, []);
        _editor.Interface.SetFocus(QuickOpenId);
        _redrawRequested = true;
    }

    private void DrawToolbar(Ui ui)
    {
        var sizes = ui.Sizes;
        var compact = _logicalWidth < _options.CompactToolbarWidth;
        var minimal = _logicalWidth < _options.MinimalToolbarWidth;
        ui.Toolbar(new ToolbarOptions
        {
            HasPadding = true,
            Padding = Padding.Xy(sizes.Normal, sizes.Hair),
            Gap = sizes.Tight,
            Background = (byte)Look.Bar,
            LeastHeight = sizes.MenubarHeight,
        });
        ui.Heading("Fluxion Code"u8);
        if (!compact) ui.Badge("C#"u8, accent: true);
        ui.BarDivider();
        if (!compact) _editor.DrawIcon(ui, FileIcon);
        if (ui.Button("toolbar-open-file"u8, "Open File"u8)) RequestOpenFile();
        if (!compact) _editor.DrawIcon(ui, FolderIcon);
        if (ui.Button("toolbar-open-folder"u8, "Open Folder"u8)) RequestOpenFolder();
        if (!compact) _editor.DrawIcon(ui, SaveIcon);
        if (!minimal && ui.Button("toolbar-save"u8, "Save All"u8, new ButtonOptions { Disabled = _documents.All(static tab => !tab.Document.IsModified) }))
            SaveAll();
        if (_workspaceProject is not null && _tooling is not null)
        {
            if (ui.Button("toolbar-build"u8, "Build"u8, new ButtonOptions { Disabled = _buildCancellation is not null }))
                StartBuild(BuildOperation.Build);
            if (_buildCancellation is not null)
            {
                if (ui.Button("toolbar-stop"u8, "Stop"u8)) _buildCancellation.Cancel();
            }
            else
            {
                if (!compact) _editor.DrawIcon(ui, RunIcon);
                if (ui.Button("toolbar-run"u8, "Run"u8)) StartBuild(BuildOperation.Run);
            }
        }
        ui.BarDivider();
        if (ui.Button("toolbar-explorer"u8, "Explorer"u8, new ButtonOptions { Primary = _explorerVisible }))
        {
            _explorerVisible = !_explorerVisible;
            _redrawRequested = true;
        }
        if (!minimal && ui.Button("toolbar-problems"u8, "Problems"u8, new ButtonOptions { Primary = _bottomPanelVisible && _showProblems }))
        {
            _bottomPanelVisible = true;
            _showProblems = true;
            _redrawRequested = true;
        }
        if (!minimal && ui.Button("toolbar-output"u8, "Output"u8, new ButtonOptions { Primary = _bottomPanelVisible && !_showProblems }))
        {
            _bottomPanelVisible = true;
            _showProblems = false;
            _redrawRequested = true;
        }
        ui.Empty(new Declaration { Width = Sizing.Grow(), Height = Sizing.Fixed(sizes.Hair) });
        if (!minimal || _quickOpenVisible) ui.SearchField(QuickOpenId, "Open files…  Ctrl+P"u8, compact ? 0 : _options.SearchMinimumWidth);
        if (ui.Button("toolbar-palette"u8, compact ? "Commands"u8 : "Commands  Ctrl+Shift+P"u8)) ToggleCommandPalette();
        if (ui.Button("toolbar-theme"u8, _lightThemeActive ? "Light"u8 : "Dark"u8)) ToggleTheme();
        if (!compact)
        {
            if (ui.Button("toolbar-font-down"u8, "A−"u8)) ChangeFontSize(-1);
            ui.Text(_fontSizeLabel);
            if (ui.Button("toolbar-font-up"u8, "A+"u8)) ChangeFontSize(1);
        }
        ui.Close();
    }

    private void DrawProjectExplorer(Ui ui)
    {
        ui.Open(new Declaration
        {
            Width = Sizing.Grow(),
            Height = Sizing.Fixed(ui.Sizes.HeaderHeight),
            Direction = Direction.LeftToRight,
            AlignY = AlignY.CenterY,
            Gap = ui.Sizes.Tight,
        });
        ui.Heading("EXPLORER"u8);
        ui.Empty(new Declaration { Width = Sizing.Grow(), Height = Sizing.Fixed(ui.Sizes.Hair) });
        _editor.DrawIcon(ui, RefreshIcon);
        if (ui.Button("explorer-refresh"u8, "Refresh"u8)) RefreshWorkspace();
        ui.Close();

        ui.Open(new Declaration
        {
            Width = Sizing.Grow(),
            Height = Sizing.Fixed(ui.Sizes.HeaderHeight),
            Direction = Direction.LeftToRight,
            AlignY = AlignY.CenterY,
            Gap = ui.Sizes.Tight,
        });
        _editor.DrawIcon(ui, FolderIcon);
        if (ui.Button("workspace-root"u8, _workspaceName))
            RequestOpenFolder();
        ui.Close();

        if (_projects.Length > 0 && ui.Button("explorer-view"u8, _showProjectModel ? "Show Files"u8 : "Show Projects"u8))
        {
            _showProjectModel = !_showProjectModel;
            _redrawRequested = true;
        }
        if (_showProjectModel && _projects.Length > 0)
        {
            DrawEvaluatedProjects(ui);
            return;
        }

        if (_tree.VisibleNodes.Count == 0 && !_tree.Root.IsLoading)
        {
            ui.EmptyState(0, "Empty workspace"u8, "Open a folder to browse source files."u8);
            return;
        }

        if (_tree.VisibleNodes.Count == 0)
        {
            ui.Text("Loading workspace…"u8);
            return;
        }

        WorkspaceNode? changedDirectory = null;
        var nextExpanded = false;
        var activePath = _activeDocumentPath;
        ui.VirtualList("workspace-tree-list"u8, checked((uint)_tree.VisibleNodes.Count), ui.Sizes.TreeRow, out var first, out var end);
        for (var index = first; index < end; index++)
        {
            var row = _tree.VisibleNodes[(int)index];
            var node = row.Node;
            var expanded = node.IsExpanded;
            var flags = ui.TreeNode(node.IdBytes, node.NameBytes, ref expanded, new TreeOptions
            {
                Depth = row.Depth,
                HasChildren = node.HasChildren,
                Selected = string.Equals(activePath, node.Path, StringComparison.OrdinalIgnoreCase),
                Guides = true,
            });

            if (node.IsPlaceholder) continue;

            var toggled = (flags & NodeFlags.Toggled) != 0;
            var clicked = (flags & NodeFlags.Clicked) != 0;
            if (node.IsDirectory && (toggled || clicked))
            {
                changedDirectory = node;
                nextExpanded = toggled ? expanded : !node.IsExpanded;
            }
            else if (clicked) RequestDocumentOpen(node.Path);
        }
        ui.VirtualListEnd();

        if (changedDirectory is null) return;
        changedDirectory.IsExpanded = nextExpanded;
        if (nextExpanded && !changedDirectory.IsLoaded && !changedDirectory.IsLoading)
            RequestDirectoryLoad(changedDirectory);
        else _tree.RebuildVisibleNodes();
        _redrawRequested = true;
    }

    private void DrawEditorAndPanels(Ui ui)
    {
        ui.Open(new Declaration
        {
            Width = Sizing.Grow(),
            Height = Sizing.Grow(),
            Direction = Direction.TopToBottom,
            Gap = 0,
            BackgroundColor = ui.Ink((byte)Inks.Panel),
        });

        if (_documents.Count == 0)
        {
            ui.EmptyState(0, "No file open"u8, "Open a source file from the workspace or use Open File."u8);
        }
        else
        {
            var sizes = ui.Sizes;
            var contentHeight = Math.Max(0, _logicalHeight - sizes.MenubarHeight - sizes.RowHeight);
            var minEditor = Math.Min(_options.MinimumEditorPanelHeight, contentHeight);
            var maxEditor = Math.Max(minEditor, contentHeight - _options.MinimumBottomPanelHeight - sizes.RowHeight);
            if (_editorPaneHeight <= 0)
                _editorPaneHeight = Math.Clamp(contentHeight * _options.InitialEditorPanelRatio, minEditor, maxEditor);

            if (_bottomPanelVisible)
            {
                _editorPaneHeight = Math.Clamp(_editorPaneHeight, minEditor, maxEditor);
                ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Fixed(_editorPaneHeight), Direction = Direction.TopToBottom, Gap = 0 });
            }
            else
            {
                ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Grow(), Direction = Direction.TopToBottom, Gap = 0 });
            }

            DrawDocumentTabs(ui);
            ui.Open(new Declaration
            {
                Width = Sizing.Grow(),
                Height = Sizing.Grow(),
                Padding = Padding.All(ui.Sizes.Tight),
            });
            if (_editor.DrawEditorInput()) _redrawRequested = true;
            ui.Close();
            ui.Close();

            if (_bottomPanelVisible)
            {
                ui.Splitter("bottom-panel-splitter"u8, ref _editorPaneHeight, minEditor, maxEditor, vertical: true);
                DrawBottomPanel(ui);
            }
        }

        ui.Close();
    }

    private void DrawDocumentTabs(Ui ui)
    {
        ui.TabBar("documents"u8);
        var selectedDocument = -1;
        var closedDocument = -1;
        for (var index = 0; index < _documents.Count; index++)
        {
            var tab = _documents[index];
            var selected = ReferenceEquals(tab.Document, _editor.Document);
            ui.Open(new Declaration
            {
                Width = Sizing.Fit(),
                Height = Sizing.Grow(),
                Direction = Direction.LeftToRight,
                AlignY = AlignY.CenterY,
                Gap = ui.Sizes.Hair,
                BackgroundColor = ui.Ink((byte)(selected ? Inks.Field : Inks.Tab)),
            });
            _editor.DrawIcon(ui, FileIcon);
            var result = ui.Tab(tab.IdBytes, tab.LabelBytes, selected, closable: false);
            if (result == TabResult.Clicked) selectedDocument = index;
            if (ui.IconButton(tab.CloseIdBytes, (ushort)Icon.Close, on: false,
                    new ButtonOptions { Tip = Str.Of(CloseTabTip) })) closedDocument = index;
            ui.Close();
        }
        ui.TabBarEnd();

        if (selectedDocument >= 0) ActivateDocument(_documents[selectedDocument]);
        if (closedDocument >= 0) CloseDocument(_documents[closedDocument]);
    }

    private void DrawBottomPanel(Ui ui)
    {
        ui.Open(new Declaration
        {
            Width = Sizing.Grow(),
            Height = Sizing.Grow(),
            Direction = Direction.TopToBottom,
            Padding = Padding.All(ui.Sizes.Tight),
            Gap = ui.Sizes.Tight,
            BackgroundColor = ui.Ink((byte)Inks.Panel),
        });
        ui.Open(new Declaration
        {
            Width = Sizing.Grow(),
            Height = Sizing.Fixed(ui.Sizes.HeaderHeight),
            Direction = Direction.LeftToRight,
            AlignY = AlignY.CenterY,
            Gap = ui.Sizes.Tight,
        });
        if (ui.Button("panel-problems-tab"u8, _problemCountLabel, new ButtonOptions { Primary = _showProblems }))
            _showProblems = true;
        if (ui.Button("panel-output-tab"u8, "Output"u8, new ButtonOptions { Primary = !_showProblems }))
            _showProblems = false;
        if (!_showProblems && ui.Button("panel-clear-output"u8, "Clear"u8)) _output.Clear();
        ui.Empty(new Declaration { Width = Sizing.Grow(), Height = Sizing.Fixed(ui.Sizes.Hair) });
        if (ui.Button("panel-hide"u8, "Hide"u8))
        {
            _bottomPanelVisible = false;
            _redrawRequested = true;
        }
        ui.Close();

        if (_showProblems)
        {
            DrawProblems(ui);
        }
        else
        {
            var lines = _output.Snapshot;
            if (lines.Count == 0) ui.EmptyState(0, "Output is empty"u8, "Workspace and editor messages will appear here."u8);
            else
            {
                ui.VirtualList("output-list"u8, checked((uint)lines.Count), ui.Sizes.RowHeight, out var first, out var end);
                for (var index = first; index < end; index++) ui.Text(lines[(int)index].Utf8);
                ui.VirtualListEnd();
            }
        }
        ui.Close();
    }

    private void DrawQuickOpenResults(Ui ui)
    {
        ui.Open(new Declaration
        {
            Width = Sizing.Fixed(Math.Min(_options.QuickOpenWidth, _logicalWidth - ui.Sizes.Normal)),
            Height = Sizing.Fixed(Math.Min(_options.QuickOpenHeight, _logicalHeight * _options.QuickOpenHeightRatio)),
            Padding = Padding.All(ui.Sizes.Tight),
            Gap = ui.Sizes.Hair,
            Direction = Direction.TopToBottom,
            BackgroundColor = ui.Ink((byte)Inks.Menu),
            ZIndex = 1,
        });
        if (_searchError is { } error) ui.Message(Encoding.UTF8.GetBytes(error), (byte)Tones.Warning);
        else if (_searchResults.Count == 0)
        {
            if (_searchWasTruncated) ui.Message("Search reached its workspace limit. Refine the query."u8, (byte)Tones.Warning);
            ui.EmptyState(0, "No matching files"u8, "Search by file name."u8);
        }
        else
        {
            if (_searchWasTruncated) ui.Message("More files may match; narrow the search."u8, (byte)Tones.Warning);
            ui.VirtualList("quick-open-list"u8, checked((uint)_searchResults.Count), ui.Sizes.RowHeight, out var first, out var end);
            for (var index = first; index < end; index++)
            {
                var result = _searchResults[(int)index];
                if (ui.Button(result.IdBytes, result.NameBytes, new ButtonOptions
                    {
                        Width = Sizing.Grow(),
                        Primary = index == _selectedSearchIndex,
                        Tip = Str.Of(result.PathBytes),
                    })) OpenSearchResult((int)index);
            }
            ui.VirtualListEnd();
        }
        ui.Close();
    }

    private void DrawCommandPalette(Ui ui)
    {
        ui.Open(new Declaration
        {
            Width = Sizing.Fixed(_options.CommandPaletteWidth),
            Height = Sizing.Fit(0, _options.CommandPaletteMaximumHeight),
            Padding = Padding.All(ui.Sizes.Normal),
            Gap = ui.Sizes.Tight,
            Direction = Direction.TopToBottom,
            BackgroundColor = ui.Ink((byte)Inks.Menu),
            ZIndex = 2,
        });
        ui.Heading("Command Palette"u8);
        ui.SearchField(CommandSearchId, "Search commands…"u8, _options.SearchMinimumWidth);
        var matches = 0;
        foreach (var item in PaletteItems)
            if (item.SearchText.Contains(_commandQuery, StringComparison.OrdinalIgnoreCase)) matches++;
        if (matches == 0) ui.EmptyState(0, "No matching commands"u8, "Try a shorter search."u8);
        else
        {
            _selectedCommandIndex = Math.Clamp(_selectedCommandIndex, 0, matches - 1);
            var matchIndex = 0;
            foreach (var item in PaletteItems)
            {
                if (!item.SearchText.Contains(_commandQuery, StringComparison.OrdinalIgnoreCase)) continue;
                if (ui.Button(item.IdBytes, item.LabelBytes, new ButtonOptions
                    {
                        Width = Sizing.Grow(),
                        Primary = matchIndex == _selectedCommandIndex,
                    })) RunPaletteCommand(item.Command);
                matchIndex++;
            }
        }
        ui.Close();
    }

    private void RunPaletteCommand(PaletteCommand command)
    {
        CloseCommandPalette();
        switch (command)
        {
            case PaletteCommand.OpenFile: RequestOpenFile(); break;
            case PaletteCommand.OpenFolder: RequestOpenFolder(); break;
            case PaletteCommand.SaveAll: SaveAll(); break;
            case PaletteCommand.ToggleExplorer: _explorerVisible = !_explorerVisible; break;
            case PaletteCommand.ShowProblems: _bottomPanelVisible = true; _showProblems = true; break;
            case PaletteCommand.ShowOutput: _bottomPanelVisible = true; _showProblems = false; break;
            case PaletteCommand.ToggleTheme: ToggleTheme(); break;
            case PaletteCommand.FontDown: ChangeFontSize(-1); break;
            case PaletteCommand.FontUp: ChangeFontSize(1); break;
            case PaletteCommand.Build: StartBuild(BuildOperation.Build); break;
            case PaletteCommand.Run: StartBuild(BuildOperation.Run); break;
            case PaletteCommand.SelectStartup: SelectStartupProject(); break;
            case PaletteCommand.Stop: _buildCancellation?.Cancel(); break;
            case PaletteCommand.Restore: StartBuild(BuildOperation.Restore); break;
            case PaletteCommand.Rebuild: StartBuild(BuildOperation.Rebuild); break;
            case PaletteCommand.Clean: StartBuild(BuildOperation.Clean); break;
            case PaletteCommand.Test: StartBuild(BuildOperation.Test); break;
            case PaletteCommand.ReloadProject: ResetLanguageWorkspace(); break;
            case PaletteCommand.SwitchConfiguration:
                _configuration = _configuration == "Debug" ? "Release" : "Debug";
                ResetLanguageWorkspace();
                break;
            case PaletteCommand.SwitchFramework: SelectNextFramework(); break;
            case PaletteCommand.Completion: RequestLanguage(LanguageOperation.Complete); break;
            case PaletteCommand.Definition: RequestLanguage(LanguageOperation.Definition); break;
            case PaletteCommand.Inspect: RequestLanguage(LanguageOperation.Inspect); break;
            case PaletteCommand.Signature: RequestLanguage(LanguageOperation.Signature); break;
            case PaletteCommand.Outline: RequestLanguage(LanguageOperation.Outline); break;
        }
        _redrawRequested = true;
    }

    private void CaptureSearchText()
    {
        var ui = _editor.Interface;
        if (ui.TextChanged(QuickOpenId) && ui.TextValueOf(QuickOpenId, out var value))
        {
            var bytes = value.Span;
            if (!_searchQueryBytes.AsSpan().SequenceEqual(bytes))
            {
                _searchQueryBytes = bytes.ToArray();
                _searchQuery = Encoding.UTF8.GetString(bytes);
                _searchError = null;
                _selectedSearchIndex = 0;
                StartFileSearch();
                _redrawRequested = true;
            }
        }

        if (ui.TextChanged(CommandSearchId) && ui.TextValueOf(CommandSearchId, out var commandValue))
        {
            var query = commandValue.ToString();
            if (!string.Equals(_commandQuery, query, StringComparison.Ordinal))
            {
                _commandQuery = query;
                _selectedCommandIndex = 0;
                _redrawRequested = true;
            }
        }
    }

    private void OpenSearchResult(int index)
    {
        if ((uint)index >= (uint)_searchResults.Count) return;
        var path = _searchResults[index].Path;
        _quickOpenVisible = false;
        _searchQuery = string.Empty;
        _searchQueryBytes = [];
        _editor.Interface.SetTextValue(QuickOpenId, []);
        RequestDocumentOpen(path);
        _redrawRequested = true;
    }

    private void ToggleCommandPalette()
    {
        if (_commandPaletteVisible)
        {
            CloseCommandPalette();
            return;
        }

        _commandPaletteVisible = true;
        _quickOpenVisible = false;
        _commandQuery = string.Empty;
        _selectedCommandIndex = 0;
        _editor.Interface.SetTextValue(CommandSearchId, []);
        _editor.Interface.SetFocus(CommandSearchId);
        _redrawRequested = true;
    }

    private void CloseCommandPalette()
    {
        _commandPaletteVisible = false;
        FocusEditor();
        _redrawRequested = true;
    }

    private void FocusEditor()
    {
        if (_documents.Count > 0) _editor.Interface.SetFocus("source"u8);
        else _editor.Interface.ClearFocus();
    }

    private void StartFileSearch()
    {
        _searchCancellation?.Cancel();
        _searchCancellation?.Dispose();
        _searchResults = [];
        _searchWasTruncated = false;
        _searchError = null;
        if (string.IsNullOrWhiteSpace(_searchQuery)) return;

        _quickOpenVisible = true;
        var source = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _searchCancellation = source;
        var root = _workspaceRoot;
        var query = _searchQuery;
        var token = source.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(_options.FileSearch.Debounce, token).ConfigureAwait(false);
                var results = WorkspaceSearch.FindFiles(root, query, _options.FileSearch, token);
                if (token.IsCancellationRequested) return;
                _mainThreadActions.Enqueue(() =>
                {
                    if (token.IsCancellationRequested || !string.Equals(query, _searchQuery, StringComparison.Ordinal)) return;
                    _searchResults = results.Results;
                    _searchWasTruncated = results.IsTruncated;
                    _redrawRequested = true;
                });
                _context.Post();
            }
            catch (OperationCanceledException) { }
            catch (Exception failed)
            {
                if (token.IsCancellationRequested) return;
                _mainThreadActions.Enqueue(() =>
                {
                    _searchError = failed.Message;
                    _redrawRequested = true;
                });
                _context.Post();
            }
        }, token);
    }

    private void RequestDirectoryLoad(WorkspaceNode node)
    {
        if (!node.IsDirectory || node.IsLoaded || node.IsLoading) return;
        node.IsLoading = true;
        _tree.RebuildVisibleNodes();
        _redrawRequested = true;
        var token = _stop.Token;
        _ = Task.Run(() =>
        {
            IReadOnlyList<WorkspaceNode> children = [];
            string? error = null;
            try { children = WorkspaceTree.ReadChildren(node, token); }
            catch (OperationCanceledException) { return; }
            catch (Exception failed) when (failed is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                error = failed.Message;
            }

            if (token.IsCancellationRequested) return;
            _mainThreadActions.Enqueue(() =>
            {
                _tree.SetChildren(node, children, error);
                if (error is not null) _output.Add($"Could not read {node.Path}: {error}");
                _redrawRequested = true;
            });
            _context.Post();
        }, token);
    }

    private void RequestOpenFile() => RequestDialog(DialogKind.OpenFile);
    private void RequestOpenFolder() => RequestDialog(DialogKind.OpenFolder);

    private void RequestDialog(DialogKind kind)
    {
        if (_openDialog is not null) return;
        try
        {
            _dialogRequest = kind;
            _openDialog = _context.OpenDialog(new PlatformDialogOptions
            {
                Window = _window,
                Title = kind == DialogKind.OpenFolder ? "Open workspace folder" : "Open source file",
                Folder = kind == DialogKind.OpenFolder,
                Filters = kind == DialogKind.OpenFolder ? [] :
                    [new FileFilter("C# workspace and source", "slnx", "sln", "csproj", "cs", "csx"), new FileFilter("All files", "*")],
                InitialFolder = _workspaceRoot,
            });
            _notice = kind == DialogKind.OpenFolder ? "Choose a workspace folder." : "Choose a source file.";
            UpdateWorkspaceStatus();
        }
        catch (PlatformException failed)
        {
            _notice = $"Open failed: {failed.Message}";
            _output.Add(_notice);
        }
        _redrawRequested = true;
    }

    private void RequestDocumentOpen(string path)
    {
        path = Path.GetFullPath(path);
        if (ProjectTarget.IsSupported(path))
        {
            SetWorkspaceRoot(Path.GetDirectoryName(path)!, path);
            return;
        }
        var existing = _documents.FirstOrDefault(tab => string.Equals(tab.Document.Path, path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            ActivateDocument(existing);
            return;
        }
        if (!_openingPaths.Add(path)) return;

        _workspaceStatus = "Opening file…";
        _editor.SetWorkspaceStatus(_workspaceStatus);
        _output.Add($"Opening {path}");
        _redrawRequested = true;
        var token = _stop.Token;
        _ = Task.Run(() => EditorDocument.Open(path), token).ContinueWith(task =>
        {
            if (token.IsCancellationRequested) return;
            var error = task.IsFaulted ? task.Exception?.GetBaseException() : null;
            var document = task.Status == TaskStatus.RanToCompletion ? task.Result : null;
            _mainThreadActions.Enqueue(() =>
            {
                _openingPaths.Remove(path);
                _workspaceStatus = "Ready";
                if (error is not null)
                {
                    _notice = $"Open failed: {error.Message}";
                    _output.Add(_notice);
                }
                else if (document is not null)
                {
                    var duplicate = _documents.FirstOrDefault(tab => string.Equals(tab.Document.Path, document.Path, StringComparison.OrdinalIgnoreCase));
                    if (duplicate is null)
                    {
                        duplicate = new OpenDocumentTab(document);
                        _documents.Add(duplicate);
                    }
                    ActivateDocument(duplicate);
                    _output.Add($"Opened {document.Path}");
                }
                UpdateWorkspaceStatus();
                _redrawRequested = true;
            });
            _context.Post();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void ActivateDocument(OpenDocumentTab tab)
    {
        if (ReferenceEquals(_editor.Document, tab.Document)) return;
        _editor.SynchronizeText();
        _editor.SetDocument(tab.Document);
        ClearLanguagePopup();
        CompleteNavigation();
        _window.Title = $"Fluxion Code — {Path.GetFileName(tab.Document.Path)}";
        _notice = null;
        UpdateWorkspaceStatus();
        _redrawRequested = true;
    }

    private void CloseDocument(OpenDocumentTab tab)
    {
        if (ReferenceEquals(_editor.Document, tab.Document)) _editor.SynchronizeText();
        if (tab.Document.IsModified)
        {
            _notice = "Save this file before closing its tab.";
            _editor.SetNotice(_notice);
            _redrawRequested = true;
            return;
        }

        var wasActive = ReferenceEquals(tab.Document, _editor.Document);
        var index = _documents.IndexOf(tab);
        if (index < 0) return;
        _documents.RemoveAt(index);
        if (wasActive && _documents.Count > 0) ActivateDocument(_documents[Math.Min(index, _documents.Count - 1)]);
        else if (_documents.Count == 0)
        {
            _editor.Interface.ClearFocus();
            _window.Title = "Fluxion Code";
        }
        _output.Add($"Closed {tab.Document.Path}");
        _redrawRequested = true;
    }

    private void SaveAll()
    {
        _editor.SynchronizeText();
        foreach (var tab in _documents) SaveDocument(tab);
    }

    private void SaveDocument(OpenDocumentTab tab)
    {
        var document = tab.Document;
        if (ReferenceEquals(_editor.Document, document)) _editor.SynchronizeText();
        if (!document.IsModified || !_savingPaths.Add(document.Path)) return;
        _workspaceStatus = "Saving…";
        UpdateWorkspaceStatus();
        _output.Add($"Saving {document.Path}");
        _redrawRequested = true;
        Task save;
        try { save = document.SaveAsync(_stop.Token); }
        catch (Exception failed)
        {
            _savingPaths.Remove(document.Path);
            _notice = $"Save failed: {failed.Message}";
            _output.Add(_notice);
            return;
        }

        var token = _stop.Token;
        _ = save.ContinueWith(task =>
        {
            if (token.IsCancellationRequested) return;
            var error = task.IsFaulted ? task.Exception?.GetBaseException() : null;
            _mainThreadActions.Enqueue(() =>
            {
                _savingPaths.Remove(document.Path);
                _workspaceStatus = "Ready";
                if (error is not null)
                {
                    _notice = $"Save failed: {error.Message}";
                    _output.Add(_notice);
                }
                else
                {
                    _notice = "Saved";
                    _output.Add($"Saved {document.Path}");
                    if (ReferenceEquals(_editor.Document, document)) _editor.SetNotice(_notice);
                }
                UpdateWorkspaceStatus();
                _redrawRequested = true;
            });
            _context.Post();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void RefreshWorkspace()
    {
        _tree = new WorkspaceTree(_workspaceRoot);
        _searchCancellation?.Cancel();
        _searchCancellation?.Dispose();
        _searchResults = [];
        _searchWasTruncated = false;
        _output.Add($"Refreshed workspace tree: {_workspaceRoot}");
        RequestDirectoryLoad(_tree.Root);
    }

    private void SetWorkspaceRoot(string path, string? projectPath = null)
    {
        _workspaceRoot = Path.GetFullPath(path);
        _workspaceName = WorkspaceName();
        _workspaceProject = projectPath ?? FindWorkspaceProject(_workspaceRoot);
        _framework = null;
        _showProjectModel = false;
        _tree = new WorkspaceTree(_workspaceRoot);
        _searchCancellation?.Cancel();
        _searchCancellation?.Dispose();
        _searchResults = [];
        _searchWasTruncated = false;
        _searchQuery = string.Empty;
        _searchQueryBytes = [];
        _quickOpenVisible = false;
        _notice = null;
        _output.Add($"Workspace opened: {_workspaceRoot}");
        UpdateWorkspaceStatus();
        RequestDirectoryLoad(_tree.Root);
        ResetLanguageWorkspace();
    }

    private void ToggleTheme()
    {
        _lightThemeActive = !_lightThemeActive;
        try
        {
            _editor.ApplyTheme(_lightThemeActive ? _lightTheme : _darkTheme, _fontSize);
            _output.Add($"Theme: {(_lightThemeActive ? "Light" : "Dark")}");
        }
        catch (InvalidDataException failed)
        {
            _notice = failed.Message;
            _output.Add(_notice);
        }
        _redrawRequested = true;
    }

    private void ChangeFontSize(int delta)
    {
        var next = Math.Clamp(_fontSize + delta, _options.MinimumFontSize, _options.MaximumFontSize);
        if (next == _fontSize) return;
        _fontSize = (ushort)next;
        _fontSizeLabel = Encoding.UTF8.GetBytes(_fontSize.ToString());
        _editor.ApplyTheme(_lightThemeActive ? _lightTheme : _darkTheme, _fontSize);
        _output.Add($"Editor font size: {_fontSize}");
        _redrawRequested = true;
    }

    private byte[] WorkspaceName()
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(_workspaceRoot));
        return Encoding.UTF8.GetBytes(string.IsNullOrEmpty(name) ? _workspaceRoot : name);
    }

    private void UpdateWorkspaceStatus()
    {
        var workspace = Path.GetFileName(_workspaceRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrEmpty(workspace)) workspace = _workspaceRoot;
        var notice = string.IsNullOrWhiteSpace(_notice) ? string.Empty : $" · {_notice}";
        var project = _workspaceProject is null ? "Folder" : Path.GetFileName(_workspaceProject);
        var activity = string.Equals(_workspaceStatus, "Ready", StringComparison.Ordinal) ? string.Empty : $" · {_workspaceStatus}";
        var toolchain = _sdkLabel is null ? string.Empty : $" · SDK {_sdkLabel}";
        var framework = _framework is null ? string.Empty : $" · {_framework}";
        _editor.SetWorkspaceStatus($"{workspace} · {project} · {_configuration}{framework}{toolchain}{activity}{notice}");
    }

    private static string? FindWorkspaceProject(string root)
    {
        if (!Directory.Exists(root)) return null;
        string[] extensions = [".slnx", ".sln", ".csproj"];
        foreach (var extension in extensions)
        {
            var project = Directory.EnumerateFiles(root, $"*{extension}", SearchOption.TopDirectoryOnly)
                .Order(StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (project is not null) return project;
        }

        return null;
    }

    private void RefreshTabLabels()
    {
        foreach (var tab in _documents)
        {
            if (tab.RefreshLabel()) _redrawRequested = true;
        }
    }

    private string? _activeDocumentPath
    {
        get
        {
            foreach (var tab in _documents)
                if (ReferenceEquals(tab.Document, _editor.Document)) return tab.Document.Path;
            return null;
        }
    }

    private void UpdateWindowTextState()
    {
        var editing = _editor.Interface.FocusedEdit(out _);
        if (_window.TextInput != editing) _window.TextInput = editing;
        if (editing && _editor.Interface.Caret(out var caret))
        {
            var lineHeight = Math.Max(caret.Height, _editor.Interface.Sizes.FontSize);
            _window.SetTextInputArea((int)MathF.Floor(caret.X), (int)MathF.Floor(caret.Y),
                (uint)MathF.Ceiling(caret.Width), (uint)MathF.Ceiling(lineHeight));
        }

        var cursor = _editor.Interface.Cursor();
        if (_cursor == cursor) return;
        _cursor = cursor;
        _window.CursorShape = cursor == Cursor.None ? CursorShape.Arrow : (CursorShape)(cursor - 1);
    }

    internal void Handle(in Event happened)
    {
        if (happened.Window != 0 && happened.Window != _window.Id) return;

        switch (happened.Kind)
        {
            case EventKind.Close:
                _editor.SynchronizeText();
                if (_documents.Any(static tab => tab.Document.IsModified))
                {
                    _notice = "Save all modified files before closing.";
                    UpdateWorkspaceStatus();
                    _redrawRequested = true;
                }
                else _window.ShouldClose = true;
                break;
            case EventKind.Refresh:
            case EventKind.Resize:
            case EventKind.Scale:
            case EventKind.Focus:
            case EventKind.Iconify:
            case EventKind.Maximize:
                _redrawRequested = true;
                break;
            case EventKind.FramebufferResize:
                _graphics.Resize(happened.Size.Width, happened.Size.Height);
                _redrawRequested = true;
                break;
            case EventKind.Cursor:
                SetPointer(happened.Cursor.X, happened.Cursor.Y, _leftButtonDown);
                UpdateLanguageHover((float)happened.Cursor.X, (float)happened.Cursor.Y);
                break;
            case EventKind.MouseButton:
                var down = happened.Button.Button == MouseButton.Left
                    ? happened.Button.Action != KeyAction.Release
                    : _leftButtonDown;
                SetPointer(happened.Button.X, happened.Button.Y, down);
                if (down) UpdateLanguageHover((float)happened.Button.X, (float)happened.Button.Y);
                break;
            case EventKind.Scroll:
                _editor.Interface.ScrollHovered((float)happened.Scroll.X, (float)happened.Scroll.Y);
                _redrawRequested = true;
                break;
            case EventKind.Char when _editor.Interface.WantsKeyboard():
                TypeCharacter(happened.Character.Codepoint);
                _redrawRequested = true;
                break;
            case EventKind.Key:
                HandleKey(happened.Key);
                break;
            case EventKind.TextEdited:
                ApplyPlatformText();
                _redrawRequested = true;
                break;
            case EventKind.FileDialog when _openDialog == happened.Paths.Dialog:
                _openDialog = null;
                var selected = happened.Paths.Count > 0 ? happened.Paths[0] : null;
                if (selected is not null)
                {
                    if (_dialogRequest == DialogKind.OpenFolder) SetWorkspaceRoot(selected);
                    else RequestDocumentOpen(selected);
                }
                else
                {
                    _notice = null;
                    UpdateWorkspaceStatus();
                }
                _redrawRequested = true;
                break;
            case EventKind.Drop when happened.Paths.Count > 0:
                RequestDocumentOpen(happened.Paths[0]);
                break;
        }
    }

    private void SetPointer(double x, double y, bool down)
    {
        // Fluxion UI keeps one button transition. Consume it before another pointer event replaces it.
        if (_editor.Interface.PointerState().State is PointerState.PressedThisFrame or PointerState.ReleasedThisFrame)
            DrawPendingFrame();

        _leftButtonDown = down;
        _editor.Interface.SetPointer((float)x, (float)y, down);
        _redrawRequested = true;
    }

    private void HandleKey(KeyData key)
    {
        if (key.Action == KeyAction.Release) return;
        var control = (key.Mods & (Mods.Control | Mods.Super)) != 0;
        var shift = (key.Mods & Mods.Shift) != 0;
        _editor.Interface.SetShift(shift);
        if (HandleToolingKey(key, control, shift)) return;

        if (control && key.Action == KeyAction.Press && key.Key == Key.O)
        {
            if (shift) RequestOpenFolder();
            else RequestOpenFile();
            _redrawRequested = true;
            return;
        }

        if (control && key.Action == KeyAction.Press && key.Key == Key.S)
        {
            if (shift) SaveAll();
            else if (_activeDocumentPath is { } path) SaveDocumentForPath(path);
            _redrawRequested = true;
            return;
        }

        if (control && key.Action == KeyAction.Press && key.Key == Key.P)
        {
            if (shift) ToggleCommandPalette();
            else
            {
                _commandPaletteVisible = false;
                _quickOpenVisible = true;
                _searchQuery = string.Empty;
                _searchQueryBytes = [];
                _searchResults = [];
                _searchCancellation?.Cancel();
                _editor.Interface.SetTextValue(QuickOpenId, []);
                _editor.Interface.SetFocus(QuickOpenId);
            }
            _redrawRequested = true;
            return;
        }

        if (control && key.Action == KeyAction.Press && key.Key == Key.B)
        {
            _explorerVisible = !_explorerVisible;
            _redrawRequested = true;
            return;
        }

        if (control && key.Action == KeyAction.Press && key.Key == Key.J)
        {
            _bottomPanelVisible = !_bottomPanelVisible;
            _redrawRequested = true;
            return;
        }

        if (control && key.Action == KeyAction.Press && key.Key == Key.W)
        {
            var active = _documents.FirstOrDefault(tab => ReferenceEquals(tab.Document, _editor.Document));
            if (active is not null) CloseDocument(active);
            return;
        }

        if (control && key.Action == KeyAction.Press && key.Key == Key.Tab && _documents.Count > 1)
        {
            var index = _documents.FindIndex(tab => ReferenceEquals(tab.Document, _editor.Document));
            var next = (index + (shift ? _documents.Count - 1 : 1)) % _documents.Count;
            ActivateDocument(_documents[next]);
            return;
        }

        if (key.Key == Key.Escape)
        {
            if (_commandPaletteVisible) CloseCommandPalette();
            if (_quickOpenVisible)
            {
                _quickOpenVisible = false;
                FocusEditor();
            }
            _redrawRequested = true;
            return;
        }

        if (!control && key.Action == KeyAction.Press && key.Key is Key.Up or Key.Down)
        {
            if (_quickOpenVisible)
            {
                _selectedSearchIndex = MoveSelection(_selectedSearchIndex, _searchResults.Count, key.Key == Key.Down);
                _editor.Interface.ScrollTo("quick-open-list"u8, 0, _selectedSearchIndex * _editor.Interface.Sizes.RowHeight);
                _redrawRequested = true;
                return;
            }

            if (_commandPaletteVisible)
            {
                var matchCount = PaletteItems.Count(item => item.SearchText.Contains(_commandQuery, StringComparison.OrdinalIgnoreCase));
                _selectedCommandIndex = MoveSelection(_selectedCommandIndex, matchCount, key.Key == Key.Down);
                _redrawRequested = true;
                return;
            }
        }

        if (!control && key.Action == KeyAction.Press && key.Key is Key.Enter or Key.KpEnter)
        {
            if (_quickOpenVisible)
            {
                OpenSearchResult(_selectedSearchIndex);
                return;
            }

            if (_commandPaletteVisible)
            {
                var matchIndex = 0;
                foreach (var item in PaletteItems)
                {
                    if (!item.SearchText.Contains(_commandQuery, StringComparison.OrdinalIgnoreCase)) continue;
                    if (matchIndex++ == _selectedCommandIndex)
                    {
                        RunPaletteCommand(item.Command);
                        return;
                    }
                }

                return;
            }
        }

        if (!_editor.Interface.WantsKeyboard() || _documents.Count == 0) return;
        _editor.CaptureSelection();
        if (_editor.SourceFocused && _editor.Document.IsReadOnly &&
            (key.Key is Key.Tab or Key.Backspace or Key.Delete or Key.Enter or Key.KpEnter ||
             control && key.Key is Key.V or Key.X or Key.Z or Key.Y))
            return;

        if (control && _editor.SourceFocused && key.Key is Key.Z or Key.Y)
        {
            _editor.StepHistory(undo: key.Key == Key.Z && !shift);
            _redrawRequested = true;
            return;
        }

        if (key.Key == Key.Tab)
        {
            var focusId = _editor.Interface.FocusId();
            if (_quickOpenVisible || _commandPaletteVisible || focusId == Ui.Identify(QuickOpenId) ||
                focusId == Ui.Identify(CommandSearchId) || focusId != Ui.Identify("source"u8))
                _editor.Interface.Navigate((byte)(shift ? Way.Previous : Way.Next));
            else if (shift) _editor.RemoveIndent(_options.IndentationWidth);
            else _editor.InsertIndent(_options.IndentationWidth);
            if (_editor.SourceFocused) _editor.SynchronizeText();
            _redrawRequested = true;
            return;
        }

        if (control && HandleClipboardShortcut(key.Key))
        {
            if (_editor.SourceFocused && key.Key != Key.C) _editor.SynchronizeText();
            _redrawRequested = true;
            return;
        }

        var word = control;
        var action = key.Key switch
        {
            Key.Backspace => new EditAction { Kind = (byte)(word ? EditKind.BackspaceWord : EditKind.Backspace) },
            Key.Delete => new EditAction { Kind = (byte)(word ? EditKind.DeleteWord : EditKind.Delete) },
            Key.Left => Move(word ? MoveTo.WordLeft : MoveTo.Left, shift),
            Key.Right => Move(word ? MoveTo.WordRight : MoveTo.Right, shift),
            Key.Up => Move(MoveTo.Up, shift),
            Key.Down => Move(MoveTo.Down, shift),
            Key.Home => Move(word ? MoveTo.TextStart : MoveTo.Start, shift),
            Key.End => Move(word ? MoveTo.TextEnd : MoveTo.End, shift),
            Key.Enter or Key.KpEnter => default,
            Key.A when control => new EditAction { Kind = EditKind.SelectAll },
            Key.Z when control => new EditAction { Kind = (byte)(shift ? EditKind.Redo : EditKind.Undo) },
            Key.Y when control => new EditAction { Kind = EditKind.Redo },
            _ => new EditAction { Kind = byte.MaxValue },
        };

        if (key.Key is Key.Enter or Key.KpEnter) _editor.Interface.TypeText("\n"u8);
        else if (action.Kind != byte.MaxValue) _editor.Interface.TextAction(action);
        else if (!control) return;
        if (_editor.SourceFocused && key.Key is Key.Backspace or Key.Delete or Key.Enter or Key.KpEnter)
            _editor.SynchronizeText();
        _redrawRequested = true;
    }

    private bool HandleClipboardShortcut(Key key)
    {
        if (key == Key.V)
        {
            var paste = Encoding.UTF8.GetBytes(_context.ClipboardText);
            unsafe
            {
                fixed (byte* bytes = paste)
                    _editor.Interface.TextAction(new EditAction { Kind = EditKind.Paste, Text = new Str(bytes, (nuint)paste.Length) });
            }
            return true;
        }

        if (key is not (Key.C or Key.X)) return false;
        var selected = _editor.Interface.TextAction(new EditAction { Kind = (byte)(key == Key.C ? EditKind.Copy : EditKind.Cut) });
        if (selected.Len > 0) _context.ClipboardText = selected.ToString();
        return true;
    }

    private void TypeCharacter(uint codepoint)
    {
        if (_editor.SourceFocused && _editor.Document.IsReadOnly) return;
        Span<byte> encoded = stackalloc byte[sizeof(int)];
        if (!Rune.IsValid((int)codepoint)) return;
        var rune = new Rune((int)codepoint);
        var length = rune.EncodeToUtf8(encoded);
        _editor.CaptureSelection();
        _editor.Interface.TypeText(encoded[..length]);
        if (_editor.SourceFocused) _editor.SynchronizeText(typed: true);
    }

    private void ApplyPlatformText()
    {
        if (_editor.SourceFocused && _editor.Document.IsReadOnly) return;
        var edited = _context.EditedText;
        var bytes = Encoding.UTF8.GetBytes(edited.Text);
        _editor.CaptureSelection();
        _editor.Interface.ReplaceFocusedText(bytes, edited.SelectionStart, edited.SelectionEnd);
        if (_editor.SourceFocused) _editor.SynchronizeText();
    }

    private void SaveDocumentForPath(string path)
    {
        var tab = _documents.FirstOrDefault(item => string.Equals(item.Document.Path, path, StringComparison.OrdinalIgnoreCase));
        if (tab is not null) SaveDocument(tab);
    }

    private void DrainMainThreadActions()
    {
        while (_mainThreadActions.TryDequeue(out var action)) action();
    }

    private static EditAction Move(int to, bool select) => new() { Kind = EditKind.Move, To = (byte)to, Select = select };

    private static int MoveSelection(int current, int count, bool down)
    {
        if (count == 0) return 0;
        return down ? (current + 1) % count : (current + count - 1) % count;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _searchCancellation?.Cancel();
        _searchCancellation?.Dispose();
        DisposeTooling();
        _stop.Dispose();
    }

    private enum DialogKind { OpenFile, OpenFolder }
    private enum PaletteCommand
    {
        OpenFile, OpenFolder, SaveAll, ToggleExplorer, ShowProblems, ShowOutput, ToggleTheme, FontDown, FontUp,
        Build, Run, SelectStartup, Stop, Restore, Rebuild, Clean, Test, ReloadProject, SwitchConfiguration, SwitchFramework,
        Completion, Definition, Inspect, Signature, Outline,
    }

    private sealed record PaletteItem(byte[] IdBytes, byte[] LabelBytes, string SearchText, PaletteCommand Command);

    private sealed class OpenDocumentTab(EditorDocument document)
    {
        private bool _modified = document.IsModified;
        private string _label = string.Empty;

        public EditorDocument Document { get; } = document;
        public byte[] IdBytes { get; } = Encoding.UTF8.GetBytes($"document:{document.Path}");
        public byte[] CloseIdBytes { get; } = Encoding.UTF8.GetBytes($"document:{document.Path}:close");
        public byte[] LabelBytes { get; private set; } = [];

        public bool RefreshLabel()
        {
            var modified = Document.IsModified;
            if (_label.Length != 0 && modified == _modified) return false;
            _modified = modified;
            var fileName = Path.GetFileName(Document.Path);
            _label = modified ? $"● {fileName}" : fileName;
            LabelBytes = Encoding.UTF8.GetBytes(_label);
            return true;
        }
    }
}
