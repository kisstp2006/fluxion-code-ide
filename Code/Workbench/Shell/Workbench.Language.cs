// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Numerics;
using System.Text;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.EditorCore.Languages;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

public sealed record ToolingPaths(string LanguageHost, string BuildLogger);

/// <summary>What the editor knows of code: its colours, its problems, and the C# service's answers.</summary>
public sealed partial class Workbench
{
    private const string CSharpExtension = ".cs", CompletionList = "completion-list", ConfigurationSetting = "build.configuration";
    private static readonly TimeSpan LexDelay = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan AnalysisDelay = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan HoverDelay = TimeSpan.FromMilliseconds(500);
    /// <summary>A large solution is long to evaluate, and longer the first time.</summary>
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);
    private readonly Dictionary<LanguageDefinition, SourceLexer> _lexers = [];
    private CancellationTokenSource? _hostStop;
    private CancellationTokenSource? _analysisStop;
    private CancellationTokenSource? _lexStop;
    private Timer? _lexTimer;
    private HostSession? _host;
    private string? _workspaceProject;
    private string? _sdkVersion;
    private string _configuration = string.Empty;
    private string? _framework;
    private string[] _frameworks = [];
    private ProjectInfo[] _projects = [];
    private ProjectRow[] _projectRows = [];
    private (string Path, string Framework)? _startup;
    private (string Path, int Stamp)? _analyzed;
    private CodeProblem[] _liveProblems = [];
    private readonly List<CodeProblem> _buildProblems = [];
    private readonly HashSet<CodeProblem> _knownBuildProblems = [];
    private ProblemRow[] _problems = [];
    private int _errorCount, _warningCount;
    private string _errorText = "0", _warningText = "0";
    private CodeSymbol[] _outline = [];
    private (string Path, long Revision)? _outlineRevision;

    private CodeCompletion[] _allCompletions = [];
    private CodeCompletion[] _completions = [];
    private int _completionIndex;
    /// <summary>Where the caret was when completions were asked for.</summary>
    private int _completionCaret;
    private string? _detail;
    private long _popupVersion;
    private Timer? _hoverTimer;
    private Vector2 _hoverPoint;
    private bool _mouseHover;
    private bool _detailIsHover;

    private sealed record HostSession(LanguageHost Host, CancellationToken Token);
    private sealed record ProjectRow(string Id, string Label, string Detail, int Depth, string? File);
    private sealed record ProblemRow(CodeProblem Problem, string Where);

    private string Configuration => _configuration;

    /// <summary>What Run starts: the one picked, else the one the open file is in, else the first there is.</summary>
    private ProjectInfo? StartupProject
    {
        get
        {
            ProjectInfo? best = null;
            var bestRank = -1;
            foreach (var project in _projects)
            {
                if (!project.Runnable) continue;
                var rank = _startup == (project.Path, project.Framework) ? 4 : 0;
                if (_active is { } tab && project.Documents.Contains(tab.Document.Path)) rank += 2;
                if (string.Equals(project.Framework, _framework, StringComparison.OrdinalIgnoreCase)) rank++;
                if (rank > bestRank) (best, bestRank) = (project, rank);
            }

            return best;
        }
    }

    /// <summary>Starts the C# service anew for the open project.</summary>
    private void ReloadLanguage()
    {
        _hostStop?.Cancel();
        _analysisStop?.Cancel();
        _build?.Cancel();
        if (_host is { } previous) _ = previous.Host.DisposeAsync();
        _host = null;
        _sdkVersion = null;
        _projects = [];
        _projectRows = [];
        if (_framework is null) _frameworks = [];
        _analyzed = null;
        _outline = [];
        _outlineRevision = null;
        _liveProblems = [];
        _buildProblems.Clear();
        _knownBuildProblems.Clear();
        foreach (var tab in _tabs) tab.HasCompilerColors = false;
        UpdateProblems();
        ClearLanguagePopup();
        if (_options.Tooling is not { } tooling || _workspaceProject is not { } target || _tree is not { Root.Path: var root }) return;

        var activity = Word("status.loading");
        BeginActivity(activity);
        var source = _hostStop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        var stop = source.Token;
        var (configuration, framework) = (_configuration, _framework);
        _ = Task.Run(async () =>
        {
            LanguageHost? host = null;
            try
            {
                var sdk = await DotnetToolchain.ResolveAsync(root, stop).ConfigureAwait(false);
                host = new LanguageHost(tooling.LanguageHost, root, sdk, line => Post(() => { if (!stop.IsCancellationRequested) _output.Add(line); }), stop);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(LoadTimeout);
                var opened = await host.RequestAsync(new LanguageRequest(ToolingProtocol.Version, 0, LanguageOperation.Open, target, configuration, framework,
                    null, 0, []), timeout.Token).ConfigureAwait(false);
                if (opened.Error is { } error) throw new InvalidOperationException(error);
                var session = new HostSession(host, stop);
                host = null;
                Post(() =>
                {
                    EndActivity(activity);
                    if (stop.IsCancellationRequested) _ = session.Host.DisposeAsync();
                    else TakeProjects(session, sdk.Version, opened);
                });
            }
            catch (Exception error)
            {
                var isCancelled = stop.IsCancellationRequested;
                Post(() =>
                {
                    EndActivity(activity);
                    if (!isCancelled) Notify(Tones.Bad, "note.languageFailed", error is OperationCanceledException ? Word("note.timeout") : error.Message);
                });
            }
            finally
            {
                if (host is not null) await host.DisposeAsync().ConfigureAwait(false);
            }
        });
    }

    private void TakeProjects(HostSession session, string sdkVersion, LanguageReply opened)
    {
        _host = session;
        _sdkVersion = sdkVersion;
        _projects = opened.Projects;
        _frameworks = [.. _frameworks.Concat(_projects.Select(project => project.Framework)).Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];
        _projectRows = [.. _projects.SelectMany(RowsOf)];
        _analyzed = null;
        if (_projects.Length == 0) Notify(Tones.Warning, "note.noProjects");
        else Log("note.evaluated", _projects.Length, sdkVersion);
        foreach (var message in opened.Messages) _output.Add(message);
    }

    private IEnumerable<ProjectRow> RowsOf(ProjectInfo project)
    {
        var key = $"{project.Path}:{project.Framework}";
        var folder = Path.GetDirectoryName(project.Path)!;
        yield return new ProjectRow($"project:{key}", project.Name, project.Framework, 0, null);
        foreach (var path in project.References) yield return new ProjectRow($"reference:{key}:{path}", Path.GetFileNameWithoutExtension(path), string.Empty, 1, null);
        foreach (var path in project.Documents.Where(path => !_excluded.Hold(folder, path)).Order(StringComparer.OrdinalIgnoreCase))
            yield return new ProjectRow($"project-file:{key}:{path}", Path.GetRelativePath(folder, path), string.Empty, 1, path);
    }

    private bool IsCSharp(EditorDocument document) => Path.GetExtension(document.Path.AsSpan()).Equals(CSharpExtension, StringComparison.OrdinalIgnoreCase);

    // ---- Colours and problems

    /// <summary>Has the open file read again if its text is another one than was last read.</summary>
    private void QueueAnalysis()
    {
        if (_active is not { } tab) return;
        if (!tab.HasCompilerColors && tab.LexedRevision != tab.Document.Revision && tab.Language is { } language) QueueLexer(tab, language);
        if (_host is { } host && IsCSharp(tab.Document)) QueueCompiler(tab, host);
    }

    private void QueueLexer(DocumentTab tab, LanguageDefinition language)
    {
        var isFirst = tab.LexedRevision < 0;
        tab.LexedRevision = tab.Document.Revision;
        if (isFirst) RunLexer(tab, language);
        else
        {
            // One timer for all keys: the text is taken once they stop, and not copied for each of them.
            _lexTimer ??= new Timer(_ => Post(() =>
            {
                if (_active is { HasCompilerColors: false, Language: { } wanted } active) RunLexer(active, wanted);
            }));
            _lexTimer.Change(LexDelay, Timeout.InfiniteTimeSpan);
        }
    }

    private void RunLexer(DocumentTab tab, LanguageDefinition language)
    {
        if (!_lexers.TryGetValue(language, out var lexer)) _lexers[language] = lexer = new SourceLexer(language);
        _lexStop?.Cancel();
        var source = _lexStop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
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
        _analysisStop?.Cancel();
        var source = _analysisStop = CancellationTokenSource.CreateLinkedTokenSource(host.Token);
        var stop = source.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(AnalysisDelay, stop).ConfigureAwait(false);
                // The text is taken after the wait, so a quick typist does not have it copied for every key.
                var captured = new TaskCompletionSource<(LanguageRequest, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
                Post(() =>
                {
                    if (stop.IsCancellationRequested || _analyzed != stamp) captured.TrySetCanceled(stop);
                    else captured.TrySetResult((CaptureRequest(LanguageOperation.Analyze, path), tab.Document.Text));
                });
                var (request, text) = await captured.Task.ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(host.Token);
                timeout.CancelAfter(RequestTimeout);
                var reply = await host.Host.RequestAsync(request, timeout.Token).ConfigureAwait(false);
                var colors = ColorsOf(tab, text, reply);
                Post(() =>
                {
                    if (stop.IsCancellationRequested || _analyzed != stamp) return;
                    if (reply.Error is { } error)
                    {
                        _output.Add(error);
                        return;
                    }

                    tab.HasCompilerColors = true;
                    _editor.Code.SetClassifications(tab.Document, colors);
                    _liveProblems = reply.Problems;
                    UpdateProblems();
                    if (_sideBarShown && _sideView == OutlineView) RequestOutline();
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
        });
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
        new(ToolingProtocol.Version, 0, operation, _workspaceProject!, _configuration, _framework, path, _editor.Document.Buffer.Caret,
            [.. _tabs.Where(tab => !tab.Document.IsReadOnly && IsCSharp(tab.Document))
                .Select(tab => new DocumentSnapshot(tab.Document.Path, tab.Document.Revision, tab.Document.Text))]);

    private void UpdateProblems()
    {
        _problems = [.. _liveProblems.Concat(_buildProblems).Distinct().OrderByDescending(problem => problem.Severity)
            .Select(problem => new ProblemRow(problem, problem.Location is { } at ? $"{Path.GetFileName(at.Path)}:{at.Line}" : string.Empty))];
        _errorCount = _problems.Count(row => row.Problem.Severity == ProblemSeverity.Error);
        _warningCount = _problems.Count(row => row.Problem.Severity == ProblemSeverity.Warning);
        (_errorText, _warningText) = (_errorCount.ToString(), _warningCount.ToString());
        UpdateMarks();
        _redrawRequested = true;
    }

    /// <summary>Underlines the open file's problems, each from its place to the end of the word there.</summary>
    private void UpdateMarks()
    {
        if (_active is not { } tab) return;
        var document = tab.Document;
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
        if (_host is not { } host || _active is not { } tab)
        {
            if (!quietly) Notify(Tones.Warning, "note.noLanguage");
            return;
        }

        ClearLanguagePopup();
        var version = _popupVersion;
        var request = CaptureRequest(operation, tab.Document.Path);
        if (offset is { } at) request = request with { Position = at };
        _ = AskHost(host, request, reply =>
        {
            if (version != _popupVersion || _active != tab) return;
            if (offset is not null && (!_mouseHover || _editor.Code.OffsetAtPoint(_hoverPoint.X, _hoverPoint.Y) != offset)) return;
            ShowReply(reply, request.Position, quietly, isHover: offset is not null);
        });
    }

    private async Task AskHost(HostSession host, LanguageRequest request, Action<LanguageReply> answered)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(host.Token);
            timeout.CancelAfter(RequestTimeout);
            var reply = await host.Host.RequestAsync(request, timeout.Token).ConfigureAwait(false);
            Post(() => { if (_host == host) answered(reply); });
        }
        catch (OperationCanceledException) when (host.Token.IsCancellationRequested)
        {
            // Another project was opened.
        }
        catch (Exception error)
        {
            Post(() => { if (_host == host) Notify(Tones.Bad, "note.failed", error.Message); });
        }
    }

    private void RequestOutline()
    {
        if (_host is not { } host || _active is not { } tab || !IsCSharp(tab.Document)) return;
        var stamp = (tab.Document.Path, tab.Document.Revision);
        if (_outlineRevision == stamp) return;
        _outlineRevision = stamp;
        _ = AskHost(host, CaptureRequest(LanguageOperation.Outline, tab.Document.Path), reply =>
        {
            if (_active != tab) return;
            _outline = reply.Symbols;
            RefreshQuickItems();
        });
    }

    private void ShowReply(LanguageReply reply, int askedAt, bool quietly, bool isHover)
    {
        if (reply.Error is { } error) Notify(Tones.Bad, "note.failed", error);
        else if (reply.Definition is { } definition)
        {
            if (reply.GeneratedSource is { } generated) OpenGenerated(generated, definition);
            else NavigateTo(definition);
        }
        else if (reply.Completions.Length > 0)
        {
            _allCompletions = reply.Completions;
            _completionCaret = askedAt;
            FilterCompletions();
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

    // ---- Completion while typing

    private void CharacterTyped(Rune rune)
    {
        _editor.WakeCaret();
        TextEdited();
        if (_completions.Length > 0 || _host is null || _active is not { } tab || !IsCSharp(tab.Document) || !_settings.IsOn("editing.completeWhileTyping")) return;
        var buffer = _editor.Document.Buffer;
        var before = buffer.Caret > 1 ? buffer[buffer.Caret - 2] : ' ';
        var startsWord = (Rune.IsLetter(rune) || rune.Value == '_') && !IsWordLetter(before);
        if (startsWord || rune.Value == '.') RequestLanguage(LanguageOperation.Complete, quietly: true);
    }

    private static bool IsWordLetter(char character) => char.IsLetterOrDigit(character) || character == '_';

    /// <summary>The text changed at the caret: the list narrows with the word, or closes with its end.</summary>
    private void TextEdited()
    {
        _redrawRequested = true;
        if (_allCompletions.Length > 0) FilterCompletions();
        else if (_detail is not null) ClearLanguagePopup();
    }

    private void FilterCompletions()
    {
        var buffer = _editor.Document.Buffer;
        var start = _allCompletions[0].Start;
        var word = buffer.Caret >= start ? buffer.TextIn(start, buffer.Caret - start) : null;
        if (word is null || !word.All(IsWordLetter))
        {
            ClearLanguagePopup();
            return;
        }

        _completions = [.. _allCompletions.Where(item => Fits(item.Label, word)).OrderBy(item => RankOf(item.Label, word))];
        _completionIndex = 0;
        // The word is there already: nothing is left to complete.
        if (_completions.Length == 0 || _completions.Length == 1 && _completions[0].Text == word) ClearLanguagePopup();
        _redrawRequested = true;
    }

    private void MoveCompletionSelection(int by)
    {
        if (_completions.Length == 0) return;
        _completionIndex = Math.Abs(by) == 1 ? (_completionIndex + by + _completions.Length) % _completions.Length
            : Math.Clamp(_completionIndex + by, 0, _completions.Length - 1);
        KeepInView(CompletionList, _completionIndex, _metrics.RowHeight, _metrics.PopupRows);
    }

    private void AcceptCompletion(int index)
    {
        if (index >= _completions.Length) return;
        var item = _completions[index];
        // What stood after the caret when it was asked for goes too; what was typed since is part of the word.
        var after = Math.Max(0, item.Start + item.Length - _completionCaret);
        var length = Math.Min(_editor.Document.Buffer.Caret + after, _editor.Document.Buffer.Length) - item.Start;
        ClearLanguagePopup();
        _editor.Code.Replace(item.Start, length, item.Text);
        _editor.WakeCaret();
        FocusEditor();
    }

    private bool HasLanguagePopup => _completions.Length > 0 || _detail is not null;

    private void ClearLanguagePopup()
    {
        _popupVersion++;
        _allCompletions = _completions = [];
        _completionIndex = 0;
        _detail = null;
    }

    private void UpdateHover(float x, float y)
    {
        if (_detail is not null && _detailIsHover) ClearLanguagePopup();
        _hoverPoint = new Vector2(x, y);
        _mouseHover = !_leftButtonDown && _host is not null && _quick is null && _menu is null && _contextMenu is null && _dialog is null &&
            !HasLanguagePopup && _active is { } tab && IsCSharp(tab.Document) && _editor.IsPointerOverSource;
        if (!_mouseHover)
        {
            _hoverTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            return;
        }

        _hoverTimer ??= new Timer(_ => Post(() =>
        {
            if (!_mouseHover || HasLanguagePopup || _editor.Code.OffsetAtPoint(_hoverPoint.X, _hoverPoint.Y) is not { } offset) return;
            if (ProblemAt(offset) is { } problem) (_detail, _detailIsHover) = (problem, true);
            else RequestLanguage(LanguageOperation.Inspect, offset, quietly: true);
        }));
        _hoverTimer.Change(HoverDelay, Timeout.InfiniteTimeSpan);
    }

    private string? ProblemAt(int offset)
    {
        var document = _editor.Document;
        var word = document.Buffer.WordAt(offset);
        foreach (var (problem, _) in _problems)
            if (problem.Location is { } at && at.Path.Equals(document.Path, StringComparison.OrdinalIgnoreCase) &&
                document.OffsetAt(at.Line, at.Column) is var start && start >= word.Start && start <= offset) return $"{problem.Code}: {problem.Message}";
        return null;
    }

    private void DrawLanguagePopup(Ui ui)
    {
        if (!HasLanguagePopup || !IsEditorShown) return;
        var caret = _editor.Code.CaretBox;
        var at = _detail is not null && _detailIsHover ? _hoverPoint + new Vector2(0, ui.Sizes.Section * _scale) : new Vector2(caret.X, caret.Y + caret.Height);
        // Above the line where there is no room below it.
        var rows = Math.Min(_completions.Length, _metrics.PopupRows);
        var height = rows * _metrics.RowHeight + ui.Sizes.Normal * 2;
        if (rows > 0 && at.Y / _scale + height > _height) at.Y = caret.Y - height * _scale;
        var floating = new Floating { Attach = Attach.Root, Offset = at / _scale, KeepOnScreen = true, ZIndex = Layer.Popup };
        BeginFloating(ui, _text["language-popup"], ref floating, Math.Min(_metrics.PopupWidth, _width));
        if (_detail is { } detail) SayWrapped(ui, detail, Inks.Text, InterfaceFonts.CodeSlot);
        else
        {
            ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Fixed(rows * _metrics.RowHeight), Direction = Direction.TopToBottom });
            ui.VirtualList(_text[CompletionList], (uint)_completions.Length, _metrics.RowHeight, out var first, out var end);
            for (var index = (int)first; index < end; index++)
            {
                var id = _text.Row("completion", index);
                BeginRow(ui, id, index == _completionIndex);
                Say(ui, _completions[index].Label, font: InterfaceFonts.CodeSlot);
                if (EndControl(ui, id)) LaterComplete(index);
            }

            ui.VirtualListEnd();
            ui.Close();
        }

        ui.Close();
    }

    private void LaterComplete(int index) => Later(() => AcceptCompletion(index));
}
