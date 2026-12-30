// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.EditorCore.Languages;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Workbench.Workspace;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <param name="Memory">The folder the language service remembers projects in, or null for none.</param>
public sealed record ToolingPaths(string LanguageHost, string BuildLogger, string? Memory = null);

/// <summary>What the editor knows of code: its colours, its problems, and the C# service's answers.</summary>
public sealed partial class Workbench
{
    private const string CSharpExtension = ".cs", ConfigurationSetting = "build.configuration";
    private static readonly TimeSpan LexDelay = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan AnalysisDelay = TimeSpan.FromMilliseconds(200);
    /// <summary>The analyzers are heavy, and what they say can wait until the typist rests.</summary>
    private static readonly TimeSpan LintDelay = TimeSpan.FromSeconds(1);
    /// <summary>A large solution is long to evaluate, and longer the first time.</summary>
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);
    private readonly Dictionary<LanguageDefinition, SourceLexer> _lexers = [];
    private CancellationTokenSource? _hostStop;
    private CancellationTokenSource? _analysisStop;
    private Timer? _lexTimer;
    private HostSession? _host;
    private string? _workspaceProject;
    private string? _sdkVersion;
    private string? _framework;
    private string[] _frameworks = [];
    private ProjectInfo[] _projects = [];
    /// <summary>The files that are compiled, and all that the projects have.</summary>
    private HashSet<string> _sources = [], _projectFiles = [];
    private static readonly EnumerationOptions EveryFile = new() { RecurseSubdirectories = true, IgnoreInaccessible = true };
    /// <summary>What was last told to be built before its code is known.</summary>
    private string _unbuilt = string.Empty;
    /// <summary>Whether the projects changed while they were being evaluated.</summary>
    private bool _refreshes, _refreshAgain;
    private CancellationTokenSource? _refreshStop;
    /// <summary>Whether the last refresh was given up. The service may have ended it all the same, and would find nothing new in the next.</summary>
    private bool _hasMissedRefresh;
    private (string Path, string Framework)? _startup;
    private (string Path, int Stamp)? _analyzed;
    private CodeProblem[] _liveProblems = [];
    private (string? Path, CodeProblem[] Found) _lintProblems = (null, []);
    private bool _problemsAreOld;
    private readonly List<CodeProblem> _buildProblems = [];
    private readonly HashSet<CodeProblem> _knownBuildProblems = [];
    private ProblemRow[] _problems = [];
    private int _errorCount, _warningCount;
    private string _errorText = "0", _warningText = "0";
    private CodeSymbol[] _outline = [];
    private (string Path, long Revision)? _outlineRevision;

    private sealed record HostSession(LanguageHost Host, CancellationToken Token);
    /// <summary>The service that was started for the open workspace. It knows its solution before its projects.</summary>
    private HostSession? _startedHost;
    private sealed record ProblemRow(CodeProblem Problem, string Where);

    /// <summary>What Run starts: the one picked, else the one the open file is in, else the first there is. Tests are only run so where there is nothing else.</summary>
    private ProjectInfo? StartupProject
    {
        get
        {
            var question = (_projects, _startup, _framework, ActiveTab);
            if (_startupFound is not { } known || known.Question != question) _startupFound = known = (question, FindStartup());
            return known.Project;
        }
    }

    /// <summary>Kept for the question it answers: frames ask it again and again, and the projects have thousands of files.</summary>
    private ((ProjectInfo[], (string, string)?, string?, DocumentTab?) Question, ProjectInfo? Project)? _startupFound;

    private ProjectInfo? FindStartup()
    {
        ProjectInfo? best = null;
        var bestRank = -1;
        foreach (var project in _projects)
        {
            if (!project.Runnable) continue;
            var rank = _startup == (project.Path, project.Framework) ? 8 : 0;
            if (!project.IsTest) rank += 4;
            if (ActiveTab is { } tab && project.Documents.Contains(tab.Document.Path)) rank += 2;
            if (string.Equals(project.Framework, _framework, StringComparison.OrdinalIgnoreCase)) rank++;
            if (rank > bestRank) (best, bestRank) = (project, rank);
        }

        return best;
    }

    /// <summary>Starts the C# service anew for the open project.</summary>
    private void ReloadLanguage()
    {
        // Processes are ended by it, which is not waited for here.
        _ = _hostStop?.CancelAsync();
        _analysisStop?.Cancel();
        StopBuild();
        _restoreNext?.Invoke(false);
        _restoreNext = null;
        if (_host is { } previous) _ = previous.Host.DisposeAsync();
        _host = _startedHost = null;
        _refreshes = _refreshAgain = false;
        _projects = [];
        _sources = _projectFiles = [];
        _unbuilt = string.Empty;
        _projectsAreCurrent = false;
        if (_framework is null) _frameworks = [];
        _analyzed = null;
        _outline = [];
        _outlineRevision = null;
        _liveProblems = [];
        _lintProblems = (null, []);
        _buildProblems.Clear();
        _knownBuildProblems.Clear();
        ForgetPackages();
        foreach (var tab in _tabs) tab.HasCompilerColors = false;
        UpdateProblems();
        ClearLanguagePopup();
        if (_options.Tooling is not { } tooling || _workspaceProject is null || _tree is not { Root.Path: var root }) return;

        var source = _hostStop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        var stop = source.Token;
        ResolveSdk(root, stop);
        var host = new LanguageHost(tooling.LanguageHost, root, line => Post(() => { if (!stop.IsCancellationRequested) _output.Add(line); }), tooling.Memory, stop);
        LoadProjects(_startedHost = new HostSession(host, stop), LanguageOperation.Open);
    }

    /// <summary>The SDK's version is only told: nothing waits for it.</summary>
    private void ResolveSdk(string root, CancellationToken stop)
    {
        _sdkVersion = null;
        _ = Task.Run(async () =>
        {
            try
            {
                var sdk = await DotnetToolchain.ResolveAsync(root, stop).ConfigureAwait(false);
                Post(() => { if (!stop.IsCancellationRequested) _sdkVersion = sdk.Version; });
            }
            catch (Exception error) when (!stop.IsCancellationRequested)
            {
                Post(() => Notify(Tones.Bad, "note.languageFailed", error.Message));
            }
            catch (Exception)
            {
                // Another project was opened.
            }
        });
    }

    /// <summary>Evaluates the projects again beside the work on the ones that are known, as their files are others now.</summary>
    private void RefreshProjects()
    {
        // A build has the machine and the projects' folders to itself, and is followed by this.
        if (_refreshes || _build is not null) _refreshAgain = true;
        else if (_host is { } host) LoadProjects(host, LanguageOperation.Refresh);
    }

    private void LoadProjects(HostSession session, LanguageOperation operation)
    {
        var activity = Word(operation == LanguageOperation.Open ? "status.loading" : "status.refreshing");
        BeginActivity(activity);
        LoadSolution(session.Token);
        _refreshes = true;
        var stop = session.Token;
        var isRefresh = operation == LanguageOperation.Refresh;
        var givesWay = isRefresh ? Renew(ref _refreshStop, stop) : stop;
        var request = new LanguageRequest(ToolingProtocol.Version, 0, operation, _workspaceProject!, Configuration, _framework, null, 0, []) { HasMissed = _hasMissedRefresh };
        _ = Task.Run(async () =>
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(givesWay);
                timeout.CancelAfter(LoadTimeout);
                var reply = await session.Host.RequestAsync(request, timeout.Token).ConfigureAwait(false);
                if (reply.Error is { } error) throw new InvalidOperationException(error);
                var sources = reply.Projects.SelectMany(project => project.Documents).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var files = reply.Projects.SelectMany(project => project.Files.Select(file => Path.GetFullPath(file.Path, Path.GetDirectoryName(project.Path)!))).ToHashSet(StringComparer.OrdinalIgnoreCase);
                files.UnionWith(sources);
                Post(() =>
                {
                    EndActivity(activity);
                    if (stop.IsCancellationRequested) return;
                    _hasMissedRefresh = false;
                    var isNews = _projectsAreCurrent == reply.IsRemembered;
                    (_projectsAreCurrent, _projectMessages) = (!reply.IsRemembered, reply.Messages);
                    if (!reply.IsUnchanged)
                    {
                        TakeProjects(session, reply, sources, files);
                        ReadLaunchProfiles();
                        ListPackages(stop);
                    }

                    if (!reply.IsRemembered) ReadPackages();
                    if (isNews || !reply.IsUnchanged) BuildSolutionTree();
                    _refreshes = false;
                    // What was remembered is good to work with, and is looked at again meanwhile.
                    if (!reply.IsRemembered && !_refreshAgain) return;
                    _refreshAgain = false;
                    RefreshProjects();
                });
            }
            catch (Exception error)
            {
                var isCancelled = stop.IsCancellationRequested;
                Post(() =>
                {
                    EndActivity(activity);
                    if (isCancelled) return;
                    _refreshes = false;
                    if (givesWay.IsCancellationRequested)
                    {
                        _hasMissedRefresh = true;
                        RefreshProjects();
                        return;
                    }

                    Notify(Tones.Bad, "note.languageFailed", error is OperationCanceledException ? Word("note.timeout") : error.Message);
                });
                if (!isRefresh) await session.Host.DisposeAsync().ConfigureAwait(false);
            }
        });
    }

    private void TakeProjects(HostSession session, LanguageReply reply, HashSet<string> sources, HashSet<string> files)
    {
        _host = session;
        (_projects, _sources, _projectFiles) = (reply.Projects, sources, files);
        // Those outside the folder are found by their names as well.
        _filesAreFresh = false;
        _frameworks = [.. _frameworks.Concat(_projects.Select(project => project.Framework)).Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];
        _analyzed = null;
        _outlineRevision = null;
        if (_projects.Length == 0) Notify(Tones.Warning, "note.noProjects");
        else Log("note.evaluated", _projects.Length);
        var unbuilt = string.Join(", ", reply.Unbuilt);
        if (unbuilt.Length > 0 && unbuilt != _unbuilt) Notify(Tones.Warning, "note.unbuilt", unbuilt);
        _unbuilt = unbuilt;
        foreach (var message in reply.Messages) _output.Add(message);
    }

    /// <summary>Files changed outside the editor: the service reads them again, and the projects too where they have other files now.</summary>
    private void TellService(WorkspaceChanges changes)
    {
        if (_host is not { } host)
        {
            _refreshAgain = _refreshes;
            return;
        }

        var (sources, files, game) = (_sources, _projectFiles, _fluxionProject);
        string[] homes = [.. _projects.Select(static project => Path.GetDirectoryName(project.Path)!).Distinct(StringComparer.OrdinalIgnoreCase)];
        InBackground(() => changes.Everything || changes.Projects || changes.Entries.Any(HasOtherSources), hasOthers =>
        {
            if (hasOthers) RefreshProjects();
        });
        // The service has the text of open code, but not that of other files. It takes note of those that came or went before the projects are evaluated.
        string[] written = [.. changes.Files.Union(changes.Entries.Where(files.Contains), StringComparer.OrdinalIgnoreCase).Where(path => sources.Contains(path) ? changes.Files.Contains(path) && TabOf(path) is null
            : files.Contains(path) || IsOfGame(path) || Path.GetFileName(path.AsSpan()).Equals(EditorConfig.FileName, StringComparison.OrdinalIgnoreCase))];
        if (written.Length == 0) return;
        _ = AskHost(host, CaptureRequest(LanguageOperation.Reread, written[0]) with { Files = written }, _ => _analyzed = null, host.Token);

        // A folder that came or went is only told of by its own name.
        bool HasOtherSources(string path) => File.Exists(path) ? IsNew(path)
            : Directory.Exists(path) ? Directory.EnumerateFiles(path, "*", EveryFile).Any(IsNew)
            : files.Any(file => IsWithin(file, path));

        bool IsNew(string path) => !files.Contains(path) && (Path.GetExtension(path).Equals(CSharpExtension, StringComparison.OrdinalIgnoreCase) || IsOfGame(path) || Array.Exists(homes, home => IsWithin(path, home)));

        bool IsOfGame(string path) => game is not null && _layout.FluxionSources.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase) && IsWithin(path, game);
    }

    private bool IsCSharp(EditorDocument document) => Path.GetExtension(document.Path.AsSpan()).Equals(CSharpExtension, StringComparison.OrdinalIgnoreCase);

    // ---- Colours and problems

    /// <summary>Has each file in view read again if its text is another one than was last read.</summary>
    private void QueueAnalysis()
    {
        foreach (var window in _windows)
            foreach (var side in window.Sides)
            {
                if (side.FileTab is not { File: { } file } tab) continue;
                if (file.Document.IsModified) tab.IsPreview = false;
                if (IsOld(file, file.Committed)) QueueComparison(file, file.Committed, CommitCompared);
                if (IsOld(file, tab.Compared?.Lines)) QueueComparison(file, tab.Compared.Lines, TextCompared);
                if (!file.HasCompilerColors && file.LexedRevision != file.Document.Revision && file.Language is { } language) QueueLexer(file, language);
            }

        QueueSaving();
        if (_host is { } host && ActiveTab is { } active && IsCSharp(active.Document)) QueueCompiler(active, host);
    }

    private void QueueLexer(DocumentTab tab, LanguageDefinition language)
    {
        var isFirst = tab.LexedRevision < 0;
        tab.LexedRevision = tab.Document.Revision;
        if (isFirst)
        {
            RunLexer(tab, language);
            return;
        }

        // One timer for all keys: the text is taken once they stop, and not copied for each of them.
        tab.AwaitsLexer = true;
        _lexTimer ??= new Timer(_ => Post(() =>
        {
            foreach (var waiting in _tabs)
                if (waiting is { AwaitsLexer: true, HasCompilerColors: false, Language: { } wanted }) RunLexer(waiting, wanted);
        }));
        _lexTimer.Change(LexDelay, Timeout.InfiniteTimeSpan);
    }

    private void RunLexer(DocumentTab tab, LanguageDefinition language)
    {
        if (!_lexers.TryGetValue(language, out var lexer)) _lexers[language] = lexer = new SourceLexer(language);
        tab.AwaitsLexer = false;
        tab.LexStop?.Cancel();
        var source = tab.LexStop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        var stop = source.Token;
        var (text, revision) = (tab.Document.Text, tab.Document.Revision);
        InBackground(() => lexer.Read(text, stop), found =>
        {
            if (!tab.HasCompilerColors && tab.Document.Revision == revision) _editor.Code.SetClassifications(tab.Document, found);
        }, stop: stop);
    }

    private void QueueCompiler(DocumentTab tab, HostSession host)
    {
        var path = tab.Document.Path;
        var hash = new HashCode();
        foreach (var open in _tabs) hash.Add(HashCode.Combine(open.Document, open.Document.Revision));
        var stamp = (path, hash.ToHashCode());
        if (_analyzed == stamp) return;
        _analyzed = stamp;
        var stop = Renew(ref _analysisStop, host.Token);
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(AnalysisDelay, stop).ConfigureAwait(false);
                var (request, text) = await Capture(LanguageOperation.Analyze).ConfigureAwait(false);
                var reply = await Ask(request with { TakesDraft = true }).ConfigureAwait(false);
                if (reply.IsDraft)
                {
                    var early = ColorsOf(tab, text, reply);
                    TakeIfNew(() =>
                    {
                        // The right ones of before the last change are better.
                        if (tab is { HasCompilerColors: true, HasDraftColors: false }) return;
                        tab.HasCompilerColors = tab.HasDraftColors = true;
                        _editor.Code.SetClassifications(tab.Document, early);
                    });
                    reply = await Ask(request).ConfigureAwait(false);
                }

                var colors = ColorsOf(tab, text, reply);
                TakeIfNew(() =>
                {
                    (tab.HasCompilerColors, tab.HasDraftColors) = (true, false);
                    _editor.Code.SetClassifications(tab.Document, colors);
                    _liveProblems = reply.Problems;
                    _problemsAreOld = true;
                    if (IsViewShown(OutlineView)) RequestOutline();
                });

                await Task.Delay(LintDelay, stop).ConfigureAwait(false);
                var (lint, _) = await Capture(LanguageOperation.Lint).ConfigureAwait(false);
                var found = await Ask(lint).ConfigureAwait(false);
                TakeIfNew(() =>
                {
                    _lintProblems = (path, found.Problems);
                    _problemsAreOld = true;
                });
            }
            catch (OperationCanceledException)
            {
                // There is newer text, or no service any more.
            }
            catch (Exception error)
            {
                Post(() => _output.Add(error.Message));
            }
        }, CancellationToken.None);

        // The text is taken after the wait, so a quick typist does not have it copied for every key.
        async Task<(LanguageRequest Request, string Text)> Capture(LanguageOperation operation)
        {
            var captured = new TaskCompletionSource<(LanguageRequest, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(() =>
            {
                if (stop.IsCancellationRequested || ActiveTab != tab) captured.TrySetCanceled(stop);
                else captured.TrySetResult((CaptureRequest(operation, path), tab.Document.Text));
            });
            return await captured.Task.WaitAsync(stop).ConfigureAwait(false);
        }

        async Task<LanguageReply> Ask(LanguageRequest request)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            // The first one waits until everything is compiled.
            timeout.CancelAfter(LoadTimeout);
            var reply = await host.Host.RequestAsync(request, timeout.Token).ConfigureAwait(false);
            return reply.Error is { } error ? throw new InvalidOperationException(error) : reply;
        }

        void TakeIfNew(Action take) => Post(() => { if (!stop.IsCancellationRequested) take(); });
    }

    /// <summary>The compiler's colours. It reads only the part of a long file around the caret; the rest keeps the lexer's.</summary>
    private static List<SourceClassification> ColorsOf(DocumentTab tab, string text, LanguageReply reply)
    {
        var colors = reply.Colors.Select(color => new SourceClassification(color.Start, color.Length, color.Classification)).ToList();
        if (colors.Count == 0 || tab.Language is not { } language) return colors;
        var (start, end) = (colors.Min(color => color.Start), colors.Max(color => color.Start + color.Length));
        if (start < text.Length / 2 && end > text.Length - LongestTail(text)) return colors;
        colors.AddRange(new SourceLexer(language).Read(text).Where(color => color.Start + color.Length <= start || color.Start >= end));
        return colors;

        static int LongestTail(string text) => text.Length / 4;
    }

    private LanguageRequest CaptureRequest(LanguageOperation operation, string path) =>
        new(ToolingProtocol.Version, 0, operation, _workspaceProject!, Configuration, _framework, path, _editor.Document.Buffer.Caret,
            [.. _tabs.Where(tab => !tab.Document.IsReadOnly && IsCSharp(tab.Document))
                .Select(tab => new DocumentSnapshot(tab.Document.Path, tab.Document.Revision, tab.Document.Text))]);

    private void UpdateProblems()
    {
        _problemsAreOld = false;
        _problems = [.. _liveProblems.Concat(_lintProblems.Path == ActiveTab?.Document.Path ? _lintProblems.Found : []).Concat(_packageProblems).Concat(_buildProblems.Where(IsNews)).Distinct().OrderByDescending(problem => problem.Severity)
            .Select(problem => new ProblemRow(problem, problem.Location is { } at ? $"{Path.GetFileName(at.Path)}:{at.Line}" : string.Empty))];
        _errorCount = _problems.Count(row => row.Problem.Severity == ProblemSeverity.Error);
        _warningCount = _problems.Count(row => row.Problem.Severity == ProblemSeverity.Warning);
        (_errorText, _warningText) = (_errorCount.ToString(), _warningCount.ToString());
        UpdateMarks();
        _redrawRequested = true;

        // A build says of packages what is known of them already.
        bool IsNews(CodeProblem problem) => !Array.Exists(_packageProblems, known => known.Code == problem.Code && known.Message == problem.Message);
    }

    /// <summary>Underlines the problems of the files in view, each from its place to the end of the word there.</summary>
    private void UpdateMarks()
    {
        foreach (var window in _windows)
            foreach (var side in window.Sides)
                if (side.FileTab?.File is { } file) UpdateMarks(file.Document);
    }

    private void UpdateMarks(EditorDocument document)
    {
        _editor.Code.SetMarks(document, _problems
            .Where(row => row.Problem.Location is { } at && at.Path.Equals(document.Path, StringComparison.OrdinalIgnoreCase))
            .Select(row =>
            {
                var start = document.OffsetAt(row.Problem.Location!.Line, row.Problem.Location.Column);
                var end = Math.Max(start + 1, document.Buffer.WordAt(start).End);
                return new CodeMark(start, Math.Min(end, document.Buffer.Length) - start, row.Problem.Severity switch
                {
                    ProblemSeverity.Error => MarkKind.Error,
                    ProblemSeverity.Warning => MarkKind.Warning,
                    _ => MarkKind.Info,
                });
            }));
    }

    // ---- Questions to the service

    /// <param name="offset">Where to ask about, or null for the caret.</param>
    /// <param name="quietly">Whether an answer of nothing is no news.</param>
    private void RequestLanguage(LanguageOperation operation, int? offset = null, bool quietly = false)
    {
        if (_host is not { } host || ActiveTab is not { } tab)
        {
            if (!quietly) Notify(Tones.Warning, "note.noLanguage");
            return;
        }

        ClearLanguagePopup();
        var stop = Renew(ref _questionStop, host.Token);
        var request = CaptureRequest(operation, tab.Document.Path);
        if (offset is { } at) request = request with { Position = at };
        _ = AskHost(host, request, reply =>
        {
            if (stop.IsCancellationRequested || ActiveTab != tab) return;
            if (offset is not null && (!_mouseHover || _editor.Code.OffsetAtPoint(_hoverPoint.X, _hoverPoint.Y) != offset)) return;
            ShowReply(reply, quietly, isHover: offset is not null);
        }, stop);
    }

    private async Task AskHost(HostSession host, LanguageRequest request, Action<LanguageReply> answered, CancellationToken stop, TimeSpan? limit = null)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(limit ?? RequestTimeout);
            var reply = await host.Host.RequestAsync(request, timeout.Token).ConfigureAwait(false);
            Post(() =>
            {
                if (_host != host) return;
                if (reply.Error is { } error) Notify(Tones.Bad, "note.failed", error);
                else answered(reply);
            });
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // Something newer is asked, or another project was opened.
        }
        catch (Exception error)
        {
            Post(() => { if (_host == host) Notify(Tones.Bad, "note.failed", error.Message); });
        }
    }

    private void RequestOutline()
    {
        if (_host is not { } host || ActiveTab is not { } tab || !IsCSharp(tab.Document)) return;
        var stamp = (tab.Document.Path, tab.Document.Revision);
        if (_outlineRevision == stamp) return;
        _outlineRevision = stamp;
        _ = AskHost(host, CaptureRequest(LanguageOperation.Outline, tab.Document.Path), reply =>
        {
            if (ActiveTab != tab) return;
            _outline = reply.Symbols;
            RefreshQuickItems();
        }, host.Token);
    }

    private void ShowReply(LanguageReply reply, bool quietly, bool isHover)
    {
        if (reply.Definition is { } definition)
        {
            if (reply.GeneratedSource is { } generated) OpenGenerated(generated, definition);
            else NavigateTo(definition);
        }
        else if (!string.IsNullOrWhiteSpace(reply.Detail)) (_detail, _detailIsHover) = (reply.Detail, isHover);
        else if (!quietly) Notify(Tones.Plain, "note.noResult");
    }

    private void OpenGenerated(ReadOnlySource generated, SourceLocation definition)
    {
        RememberPlace();
        if (TabOf(generated.Path) is { } known && !string.Equals(known.Document.Text, generated.Text, StringComparison.Ordinal)) RemoveTab(known);
        if (TabOf(generated.Path) is { } open) Activate(open);
        else AddTab(EditorDocument.OpenGenerated(generated.Path, generated.Text));
        _editor.GoTo(definition.Line, definition.Column);
    }
}
