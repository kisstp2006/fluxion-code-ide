// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using System.Threading.Channels;
using System.Numerics;
using System.Collections.Concurrent;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Platform;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

public sealed record ToolingPaths(string LanguageHost, string BuildLogger);

public sealed partial class Workbench
{
    private const int MaximumBuildProblems = 2_000;
    private const int MaximumPendingOutput = 512;
    private const int MaximumPopupRows = 10;
    private static readonly TimeSpan AnalysisDebounce = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan HoverDelay = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan LanguageRequestTimeout = TimeSpan.FromSeconds(30);
    private readonly ToolingPaths? _tooling;
    private readonly object _toolingWakeGate = new();
    private bool _toolingDisposed;
    private CancellationTokenSource? _workspaceCancellation;
    private CancellationTokenSource? _analysisDelay;
    private CancellationTokenSource? _buildCancellation;
    private WorkspaceSession? _session;
    private string? _sdkLabel;
    private string? _framework;
    private string[] _frameworks = [];
    private ProjectInfo[] _projects = [];
    private (string Path, string Framework)? _startupProject;
    private ProjectRow[] _projectRows = [];
    private bool _showProjectModel;
    private (string Path, int Stamp)? _lastAnalysis;
    private CodeProblem[] _liveProblems = [];
    private readonly List<CodeProblem> _buildProblems = [];
    private readonly HashSet<CodeProblem> _uniqueBuildProblems = [];
    private readonly Dictionary<CodeProblem, byte[]> _problemLabels = [];
    private byte[] _problemCountLabel = "Problems"u8.ToArray();
    private BuildEvents? _buildEvents;
    private int _buildWakePending;
    private SourceLocation? _navigation;
    private byte[]? _languageDetail;
    private PopupRow[] _languageRows = [];
    private int _selectedLanguageRow;
    private long _languageRequest;
    private Timer? _hoverTimer;
    private Vector2 _hoverPoint;
    private bool _mouseHover;
    private bool _showingHover;

    private void ResetLanguageWorkspace()
    {
        _workspaceCancellation?.Cancel();
        _workspaceCancellation?.Dispose();
        _workspaceCancellation = null;
        _analysisDelay?.Cancel();
        _analysisDelay?.Dispose();
        _analysisDelay = null;
        _buildCancellation?.Cancel();
        if (_session is { } previous) _ = previous.Host.DisposeAsync();
        _session = null;
        _sdkLabel = null;
        _projects = [];
        _projectRows = [];
        if (_framework is null) _frameworks = [];
        _lastAnalysis = null;
        _liveProblems = [];
        _buildProblems.Clear();
        _uniqueBuildProblems.Clear();
        UpdateProblemLabels();
        ClearLanguagePopup();
        _workspaceStatus = "Ready";
        UpdateWorkspaceStatus();
        _redrawRequested = true;
        if (_tooling is null || _workspaceProject is not { } target) return;

        _workspaceStatus = "Loading C# workspace…";
        UpdateWorkspaceStatus();
        var source = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _workspaceCancellation = source;
        var token = source.Token;
        var root = _workspaceRoot;
        var config = _configuration;
        var framework = _framework;
        _ = Task.Run(async () =>
        {
            LanguageHost? host = null;
            try
            {
                var sdk = await DotnetToolchain.ResolveAsync(root, token).ConfigureAwait(false);
                host = new LanguageHost(_tooling.LanguageHost, root, sdk, line =>
                    PostTooling(() => { if (!token.IsCancellationRequested) _output.Add(line); }), token);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(LanguageRequestTimeout);
                var opened = await host.RequestAsync(new LanguageRequest(ToolingProtocol.Version, 0,
                    LanguageOperation.Open, target, config, framework, null, 0, []), timeout.Token).ConfigureAwait(false);
                if (opened.Error is { } error) throw new InvalidOperationException(error);
                var session = new WorkspaceSession(sdk, host, token);
                if (PostTooling(() =>
                {
                    if (token.IsCancellationRequested)
                    {
                        _ = session.Host.DisposeAsync();
                        return;
                    }
                    _session = session;
                    _sdkLabel = sdk.Version;
                    _projects = opened.Projects;
                    _frameworks = _frameworks.Concat(_projects.Select(project => project.Framework))
                        .Where(item => !string.IsNullOrEmpty(item)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    _projectRows = CreateProjectRows(_projects);
                    _lastAnalysis = null;
                    _workspaceStatus = _projects.Length == 0 ? "No evaluated C# projects" : "Ready";
                    _output.Add($"Evaluated {_projects.Length} C# projects with .NET SDK {sdk.Version}.");
                    foreach (var message in opened.Messages) _output.Add(message);
                    UpdateWorkspaceStatus();
                    if ((_activeDocumentPath is null || !IsWithinWorkspace(_activeDocumentPath, root)) &&
                        _projects.SelectMany(project => project.Documents).FirstOrDefault(File.Exists) is { } first)
                        RequestDocumentOpen(first);
                })) host = null;
            }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                PostTooling(() =>
                {
                    if (token.IsCancellationRequested) return;
                    _workspaceStatus = "C# workspace could not load";
                    _notice = error is OperationCanceledException ? "C# project evaluation timed out." : error.Message;
                    _output.Add(_notice);
                    UpdateWorkspaceStatus();
                });
            }
            catch (Exception) when (token.IsCancellationRequested) { }
            finally
            {
                if (host is not null) await host.DisposeAsync().ConfigureAwait(false);
            }
        });
    }

    private void SelectNextFramework()
    {
        if (_frameworks.Length == 0) return;
        var index = Array.IndexOf(_frameworks, _framework);
        _framework = index + 1 < _frameworks.Length ? _frameworks[index + 1] : null;
        ResetLanguageWorkspace();
    }

    private void QueueLiveAnalysis()
    {
        var path = _activeDocumentPath;
        if (path is null || _session is not { } session) return;
        var hash = new HashCode();
        foreach (var tab in _documents) { hash.Add(tab.Document); hash.Add(tab.Document.Revision); }
        var identity = (path, hash.ToHashCode());
        if (_lastAnalysis == identity) return;
        _lastAnalysis = identity;
        _analysisDelay?.Cancel();
        _analysisDelay?.Dispose();
        var delay = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
        _analysisDelay = delay;
        var wait = delay.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(AnalysisDebounce, wait).ConfigureAwait(false);
                var captured = new TaskCompletionSource<LanguageRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
                if (!PostTooling(() =>
                {
                    if (wait.IsCancellationRequested || !ReferenceEquals(_session, session) || _lastAnalysis != identity) captured.TrySetCanceled(wait);
                    else captured.TrySetResult(CaptureLanguageRequest(LanguageOperation.Analyze, path));
                })) return;
                var request = await captured.Task.ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
                timeout.CancelAfter(LanguageRequestTimeout);
                var reply = await session.Host.RequestAsync(request, timeout.Token).ConfigureAwait(false);
                PostTooling(() =>
                {
                    if (wait.IsCancellationRequested || !ReferenceEquals(_session, session) || _lastAnalysis != identity) return;
                    if (reply.Error is { } error) { _output.Add(error); return; }
                    _editor.SetClassifications(reply.Colors.Select(item => new SourceClassification(item.Start, item.Length, item.Classification)));
                    _liveProblems = reply.Problems;
                    UpdateProblemLabels();
                });
            }
            catch (OperationCanceledException) when (wait.IsCancellationRequested || session.Token.IsCancellationRequested) { }
            catch (Exception error)
            {
                PostTooling(() =>
                {
                    if (ReferenceEquals(_session, session)) _output.Add($"C# analysis: {error.Message}");
                });
            }
        });
    }

    private LanguageRequest CaptureLanguageRequest(LanguageOperation operation, string path) =>
        new(ToolingProtocol.Version, 0, operation, _workspaceProject!, _configuration, _framework, path,
            _editor.CaretOffset, _documents.Where(tab => !tab.Document.IsReadOnly &&
                Path.GetExtension(tab.Document.Path).Equals(".cs", StringComparison.OrdinalIgnoreCase))
                .Select(tab => new DocumentSnapshot(tab.Document.Path, tab.Document.Revision, tab.Document.Text)).ToArray());

    private void RequestLanguage(LanguageOperation operation, int? hoverOffset = null)
    {
        if (_session is not { } session || _activeDocumentPath is not { } path)
        {
            _notice = "Open a C# project or solution to use language commands.";
            UpdateWorkspaceStatus();
            _redrawRequested = true;
            return;
        }

        ClearLanguagePopup();
        var version = _languageRequest;
        var revision = _editor.Document.Revision;
        var request = CaptureLanguageRequest(operation, path);
        if (hoverOffset is int offset) request = request with { Position = offset };
        _ = Task.Run(async () =>
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
                timeout.CancelAfter(LanguageRequestTimeout);
                var reply = await session.Host.RequestAsync(request, timeout.Token).ConfigureAwait(false);
                PostTooling(() =>
                {
                    if (ReferenceEquals(_session, session) && version == _languageRequest && _activeDocumentPath == path &&
                        _editor.Document.Revision == revision &&
                        (hoverOffset is null ? _editor.CaretOffset == request.Position :
                            _mouseHover && _editor.Code.OffsetAtPoint(_hoverPoint.X, _hoverPoint.Y) == hoverOffset))
                    {
                        if (hoverOffset is null || !string.IsNullOrWhiteSpace(reply.Detail))
                        {
                            _showingHover = hoverOffset is not null;
                            ShowLanguageReply(reply);
                        }
                    }
                });
            }
            catch (OperationCanceledException) when (session.Token.IsCancellationRequested) { }
            catch (Exception error)
            {
                PostTooling(() =>
                {
                    if (!ReferenceEquals(_session, session)) return;
                    _notice = error.Message;
                    UpdateWorkspaceStatus();
                });
            }
        });
    }

    private void ShowLanguageReply(LanguageReply reply)
    {
        if (reply.Error is { } error)
        {
            _notice = error;
            UpdateWorkspaceStatus();
        }
        else if (reply.Definition is { } definition)
        {
            if (reply.GeneratedSource is { } generated)
            {
                var existing = _documents.FirstOrDefault(tab => tab.Document.IsReadOnly && tab.Document.Path == generated.Path);
                if (existing is null || !string.Equals(existing.Document.Text, generated.Text, StringComparison.Ordinal))
                {
                    if (existing is not null) _documents.Remove(existing);
                    existing = new OpenDocumentTab(EditorDocument.OpenGenerated(generated.Path, generated.Text));
                    _documents.Add(existing);
                }
                ActivateDocument(existing);
                _editor.GoTo(definition.Line, definition.Column);
            }
            else NavigateTo(definition);
        }
        else if (reply.Completions.Length > 0) _languageRows = reply.Completions.Select((item, index) => new PopupRow(
            Encoding.UTF8.GetBytes($"completion:{index}"), Encoding.UTF8.GetBytes(item.Label), item, null)).ToArray();
        else if (reply.Symbols.Length > 0) _languageRows = reply.Symbols.Select((item, index) => new PopupRow(
            Encoding.UTF8.GetBytes($"symbol:{index}"), Encoding.UTF8.GetBytes($"{item.Kind}  {item.Name}"), null, item.Location)).ToArray();
        else if (!string.IsNullOrWhiteSpace(reply.Detail)) _languageDetail = Encoding.UTF8.GetBytes(reply.Detail);
        else
        {
            _notice = "No C# result at the current position.";
            UpdateWorkspaceStatus();
        }
    }

    private void ClearLanguagePopup()
    {
        _languageRequest++;
        _languageDetail = null;
        _languageRows = [];
        _selectedLanguageRow = 0;
        _showingHover = false;
    }

    private void ClearLanguagePopupOnScroll()
    {
        if (_showingHover) ClearLanguagePopup();
    }

    private void UpdateLanguageHover(float x, float y)
    {
        _mouseHover = !_leftButtonDown && _session is not null && !_quickOpenVisible && !_commandPaletteVisible &&
            _languageRows.Length == 0 && _editor.Interface.IsPointerWithin("source"u8);
        if (_showingHover) ClearLanguagePopup();
        _hoverPoint = new Vector2(x, y);
        if (!_mouseHover)
        {
            _hoverTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            return;
        }
        _hoverTimer ??= new Timer(_ => PostTooling(() =>
        {
            if (_mouseHover && _editor.Code.OffsetAtPoint(_hoverPoint.X, _hoverPoint.Y) is int offset)
                RequestLanguage(LanguageOperation.Inspect, offset);
        }));
        _hoverTimer.Change(HoverDelay, Timeout.InfiniteTimeSpan);
    }

    private unsafe void DrawLanguagePopup(Ui ui)
    {
        if (_languageRows.Length == 0 && _languageDetail is null) return;
        var scale = Math.Max(_window.ContentScale.X, _window.ContentScale.Y);
        var offset = _showingHover ? _hoverPoint / scale + new Vector2(0, ui.Sizes.Tight) : CaretBox is { } caret
            ? new Vector2(caret.X / scale, (caret.Y + caret.Height) / scale)
            : new Vector2(ui.Sizes.Normal, ui.Sizes.MenubarHeight);
        var floating = new Floating { Attach = Attach.Root, Offset = offset, KeepOnScreen = true, ZIndex = 3 };
        var maxHeight = ui.Sizes.RowHeight * MaximumPopupRows;
        ui.Open(new Declaration
        {
            Width = Sizing.Fixed(Math.Min(_options.CommandPaletteWidth, _logicalWidth)),
            Height = _languageDetail is not null ? Sizing.Fit(0, maxHeight) :
                Sizing.Fixed(ui.Sizes.RowHeight * Math.Min(_languageRows.Length, MaximumPopupRows)),
            Direction = Direction.TopToBottom,
            Padding = Padding.All(ui.Sizes.Hair),
            BackgroundColor = ui.Ink((byte)Inks.Menu),
            Floating = &floating,
        });
        if (_languageDetail is { } detail) ui.Text(detail, new TextStyle { Wrap = WrapMode.Words, Color = ui.Ink((byte)Inks.Text) });
        else
        {
            ui.VirtualList("csharp-popup-items"u8, (uint)_languageRows.Length, ui.Sizes.RowHeight, out var first, out var end);
            var clicked = -1;
            for (var index = first; index < end; index++)
            {
                if (ui.Button(_languageRows[index].Id, _languageRows[index].Label,
                    new ButtonOptions { Width = Sizing.Grow(), Primary = index == _selectedLanguageRow })) clicked = (int)index;
            }
            ui.VirtualListEnd();
            if (clicked >= 0) AcceptLanguageRow(clicked);
        }
        ui.Close();
    }

    private bool HandleToolingKey(KeyData key, bool control, bool shift)
    {
        if (key.Action != KeyAction.Press) return false;
        _mouseHover = false;
        switch (key.Key)
        {
            case Key.Space when control: RequestLanguage(LanguageOperation.Complete); return true;
            case Key.F12: RequestLanguage(LanguageOperation.Definition); return true;
            case Key.F6: StartBuild(BuildOperation.Build); return true;
            case Key.F5 when shift: _buildCancellation?.Cancel(); return true;
            case Key.F5: StartBuild(BuildOperation.Run); return true;
        }

        if (_languageRows.Length == 0 && _languageDetail is null) return false;
        switch (key.Key)
        {
            case Key.Escape:
                ClearLanguagePopup();
                _redrawRequested = true;
                return true;
            case Key.Up or Key.Down when _languageRows.Length > 0:
                _selectedLanguageRow = MoveSelection(_selectedLanguageRow, _languageRows.Length, key.Key == Key.Down);
                _editor.Interface.ScrollTo("csharp-popup-items"u8, 0, _selectedLanguageRow * _editor.Interface.Sizes.RowHeight);
                _redrawRequested = true;
                return true;
            case Key.Enter or Key.KpEnter when _languageRows.Length > 0:
                AcceptLanguageRow(_selectedLanguageRow);
                return true;
            default:
                ClearLanguagePopup();
                _redrawRequested = true;
                return false;
        }
    }

    private void AcceptLanguageRow(int index)
    {
        var row = _languageRows[index];
        ClearLanguagePopup();
        FocusEditor();
        if (row.Completion is { } item) _editor.Code.Replace(item.Start, item.Length, item.Text);
        if (row.Location is { } location) NavigateTo(location);
        if (row.Project is { } project)
        {
            _startupProject = (project.Path, project.Framework);
            _notice = $"Startup project: {project.Name} {project.Framework}";
            UpdateWorkspaceStatus();
        }
        _redrawRequested = true;
    }

    private void SelectStartupProject()
    {
        ClearLanguagePopup();
        _languageRows = _projects.Where(project => project.Runnable)
            .Select((project, index) => new PopupRow(Encoding.UTF8.GetBytes($"startup:{index}"),
                Encoding.UTF8.GetBytes($"{project.Name}  {project.Framework}"), null, null, project)).ToArray();
        if (_languageRows.Length > 0) return;
        _notice = "No runnable C# project is loaded.";
        UpdateWorkspaceStatus();
    }

    private void NavigateTo(SourceLocation location)
    {
        if (!File.Exists(location.Path)) return;
        _navigation = location;
        RequestDocumentOpen(location.Path);
        CompleteNavigation();
    }

    private void CompleteNavigation()
    {
        if (_navigation is not { } location || !string.Equals(location.Path, _activeDocumentPath, StringComparison.OrdinalIgnoreCase)) return;
        _navigation = null;
        _editor.GoTo(location.Line, location.Column);
        _redrawRequested = true;
    }

    private void DrawProblems(Ui ui)
    {
        var count = _liveProblems.Length + _buildProblems.Count;
        if (count == 0) { ui.EmptyState(0, "No problems"u8, "C# and build diagnostics appear here."u8); return; }
        ui.VirtualList("problems-list"u8, (uint)count, ui.Sizes.RowHeight, out var first, out var end);
        for (var index = first; index < end; index++)
        {
            var problem = index < _liveProblems.Length ? _liveProblems[index] : _buildProblems[(int)index - _liveProblems.Length];
            if (ui.Button(Encoding.UTF8.GetBytes($"problem:{index}"), _problemLabels[problem],
                new ButtonOptions { Width = Sizing.Grow() }) && problem.Location is { } location) NavigateTo(location);
        }
        ui.VirtualListEnd();
    }

    private void UpdateProblemLabels()
    {
        _problemLabels.Clear();
        foreach (var problem in _liveProblems.Concat(_buildProblems))
        {
            var where = problem.Location is { } loc ? $"  {Path.GetFileName(loc.Path)}:{loc.Line}:{loc.Column}" : string.Empty;
            _problemLabels[problem] = Encoding.UTF8.GetBytes($"{problem.Severity} {problem.Code}  {problem.Message}{where}");
        }
        _problemCountLabel = Encoding.UTF8.GetBytes($"Problems ({_liveProblems.Length + _buildProblems.Count})");
    }

    private static ProjectRow[] CreateProjectRows(IEnumerable<ProjectInfo> projects) => projects.SelectMany(project =>
    {
        var key = $"{project.Path}:{project.Framework}";
        var rows = new List<ProjectRow> { new(Encoding.UTF8.GetBytes($"project:{key}"),
            Encoding.UTF8.GetBytes($"{project.Name}  {project.Framework}"), null) };
        rows.AddRange(project.References.Select(path => new ProjectRow(Encoding.UTF8.GetBytes($"reference:{key}:{path}"),
            Encoding.UTF8.GetBytes($"  → {Path.GetFileNameWithoutExtension(path)}"), null)));
        rows.AddRange(project.Documents.Order(StringComparer.OrdinalIgnoreCase).Select(path => new ProjectRow(
            Encoding.UTF8.GetBytes($"project-file:{key}:{path}"), Encoding.UTF8.GetBytes($"  {Path.GetRelativePath(Path.GetDirectoryName(project.Path)!, path)}"), path)));
        return rows;
    }).ToArray();

    private void DrawEvaluatedProjects(Ui ui)
    {
        ui.VirtualList("evaluated-projects"u8, (uint)_projectRows.Length, ui.Sizes.RowHeight, out var first, out var end);
        for (var index = first; index < end; index++)
        {
            var row = _projectRows[index];
            if (row.File is null) ui.Text(row.Label);
            else if (ui.Button(row.Id, row.Label, new ButtonOptions { Width = Sizing.Grow(),
                Primary = string.Equals(_activeDocumentPath, row.File, StringComparison.OrdinalIgnoreCase) }))
                RequestDocumentOpen(row.File);
        }
        ui.VirtualListEnd();
    }

    private void StartBuild(BuildOperation operation)
    {
        if (_buildCancellation is not null) return;
        if (_tooling is null || _workspaceProject is not { } target)
        {
            _notice = "Open a C# project or solution to build.";
            UpdateWorkspaceStatus();
            _redrawRequested = true;
            return;
        }
        if (_savingPaths.Count > 0)
        {
            _notice = "Wait for the current save before starting the build.";
            UpdateWorkspaceStatus();
            _redrawRequested = true;
            return;
        }
        var framework = _framework;
        if (framework is not null && operation != BuildOperation.Run)
        {
            var selected = _projects.Where(item => string.Equals(item.Framework, framework, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(item => item.Documents.Contains(_activeDocumentPath ?? string.Empty, StringComparer.OrdinalIgnoreCase))
                .FirstOrDefault();
            if (selected is not null) target = selected.Path;
            else framework = null;
        }
        if (operation == BuildOperation.Run)
        {
            var project = _projects.Where(item => item.Runnable)
                .OrderByDescending(item => _startupProject == (item.Path, item.Framework))
                .ThenByDescending(item => item.Documents.Contains(_activeDocumentPath ?? string.Empty, StringComparer.OrdinalIgnoreCase))
                .ThenByDescending(item => string.Equals(item.Framework, framework, StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault();
            if (project is null)
            {
                _notice = "No runnable C# project is loaded.";
                UpdateWorkspaceStatus();
                _redrawRequested = true;
                return;
            }
            target = project.Path;
            framework = project.Framework;
        }
        var directory = _workspaceRoot;
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _buildCancellation = cancellation;
        var token = cancellation.Token;
        var request = new BuildRequest(operation, target, _configuration, framework);
        var dirty = operation == BuildOperation.Clean ? [] : _documents.Where(tab => tab.Document.IsModified &&
            (IsWithinWorkspace(tab.Document.Path, directory) || _projects.Any(project =>
                project.Documents.Contains(tab.Document.Path, StringComparer.OrdinalIgnoreCase))))
            .Select(tab => tab.Document).ToArray();
        var saves = dirty.Select(document => document.SaveAsync(token)).ToArray();
        foreach (var document in dirty) _savingPaths.Add(document.Path);
        var events = new BuildEvents();
        _buildEvents = events;
        var savesReleased = false;
        _buildProblems.Clear();
        _uniqueBuildProblems.Clear();
        UpdateProblemLabels();
        _bottomPanelVisible = true;
        _showProblems = false;
        _workspaceStatus = $"{operation}…";
        _output.Add($"{operation} {target} ({request.Configuration})");
        UpdateWorkspaceStatus();
        _redrawRequested = true;
        _ = Task.Run(async () =>
        {
            string result;
            try
            {
                await Task.WhenAll(saves).ConfigureAwait(false);
                PostTooling(ReleaseSaves);
                var sdk = await DotnetToolchain.ResolveAsync(directory, token).ConfigureAwait(false);
                void SignalOutput()
                {
                    if (Interlocked.Exchange(ref _buildWakePending, 1) == 0) WakeTooling();
                }
                var code = await DotnetBuild.RunAsync(sdk, request, _tooling.BuildLogger,
                    (line, error) =>
                    {
                        events.Lines.Writer.TryWrite(error ? $"stderr: {line}" : line);
                        SignalOutput();
                    },
                    problem =>
                    {
                        if (Interlocked.Increment(ref events.ProblemCount) <= MaximumBuildProblems)
                        {
                            events.Problems.Enqueue(problem);
                            SignalOutput();
                        }
                    }, token).ConfigureAwait(false);
                result = code == 0 ? $"{operation} succeeded." : $"{operation} failed with exit code {code}.";
            }
            catch (OperationCanceledException) { result = $"{operation} cancelled."; }
            catch (Exception error) { result = $"{operation} could not complete: {error.Message}"; }
            events.Lines.Writer.TryComplete();
            PostTooling(() =>
            {
                if (!ReferenceEquals(_buildCancellation, cancellation)) return;
                DrainBuildEvents();
                ReleaseSaves();
                _buildCancellation = null;
                _buildEvents = null;
                cancellation.Dispose();
                _workspaceStatus = "Ready";
                _output.Add(result);
                _notice = result;
                UpdateWorkspaceStatus();
            });
        });

        void ReleaseSaves()
        {
            if (savesReleased) return;
            savesReleased = true;
            foreach (var document in dirty) _savingPaths.Remove(document.Path);
        }
    }

    private static bool IsWithinWorkspace(string path, string workspace)
    {
        var relative = Path.GetRelativePath(workspace, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
    }

    private void DrainBuildEvents()
    {
        Interlocked.Exchange(ref _buildWakePending, 0);
        if (_buildEvents is not { } events) return;
        var changed = false;
        var problemsChanged = false;
        for (var index = 0; index < MaximumPendingOutput && events.Lines.Reader.TryRead(out var line); index++)
        {
            changed = true;
            _output.Add(line);
        }
        while (events.Problems.TryDequeue(out var problem))
        {
            if (_uniqueBuildProblems.Add(problem))
            {
                _buildProblems.Add(problem);
                problemsChanged = true;
            }
        }
        if (problemsChanged) UpdateProblemLabels();
        _redrawRequested |= changed || problemsChanged;
    }

    private bool PostTooling(Action action)
    {
        lock (_toolingWakeGate)
        {
            if (_toolingDisposed) return false;
            _mainThreadActions.Enqueue(() => { action(); _redrawRequested = true; });
            _context.Post();
            return true;
        }
    }

    private void WakeTooling()
    {
        lock (_toolingWakeGate)
            if (!_toolingDisposed) _context.Post();
    }

    private void DisposeTooling()
    {
        lock (_toolingWakeGate) _toolingDisposed = true;
        _workspaceCancellation?.Cancel();
        _workspaceCancellation?.Dispose();
        _analysisDelay?.Cancel();
        _analysisDelay?.Dispose();
        _buildCancellation?.Cancel();
        _buildCancellation?.Dispose();
        _hoverTimer?.Dispose();
        if (_session is { } session) _ = session.Host.DisposeAsync();
    }

    private sealed record WorkspaceSession(DotnetToolchain Sdk, LanguageHost Host, CancellationToken Token);
    private sealed record PopupRow(byte[] Id, byte[] Label, CodeCompletion? Completion, SourceLocation? Location, ProjectInfo? Project = null);
    private sealed record ProjectRow(byte[] Id, byte[] Label, string? File);
    private sealed class BuildEvents
    {
        internal readonly Channel<string> Lines = Channel.CreateBounded<string>(new BoundedChannelOptions(MaximumPendingOutput)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropOldest,
        });
        internal readonly ConcurrentQueue<CodeProblem> Problems = new();
        internal int ProblemCount;
    }
}
