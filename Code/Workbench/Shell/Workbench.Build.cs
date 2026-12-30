// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Collections.Concurrent;
using System.Threading.Channels;
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

public sealed partial class Workbench
{
    private const int MostBuildProblems = 2_000;
    private const int MostWaitingLines = 512;
    private readonly Lock _wakeGate = new();
    private bool _disposed;
    private CancellationTokenSource? _build;
    private BuildEvents? _buildEvents;
    private int _buildWakePending;

    /// <summary>Who is told of the restore that comes after what runs now, or null where nobody wants one.</summary>
    private Action<bool>? _restoreNext;

    /// <summary>What a running build says, until the window's thread takes it.</summary>
    private sealed class BuildEvents
    {
        public readonly Channel<string> Lines = Channel.CreateBounded<string>(new BoundedChannelOptions(MostWaitingLines)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropOldest,
        });
        public readonly ConcurrentQueue<CodeProblem> Problems = new();
        public int ProblemCount;
    }

    /// <param name="only">The project it is done with, or null for the whole solution and for what is started usually.</param>
    /// <param name="quietly">Whether it is a part of something else, and only worth a word when it fails.</param>
    /// <param name="ended">Told whether it failed. Then it is told there and not here.</param>
    /// <returns>Whether it was started.</returns>
    private bool StartBuild(BuildOperation operation, string? only = null, bool quietly = false, Action<bool>? ended = null)
    {
        if (_build is not null) return false;
        if (_options.Tooling is null || _workspaceProject is not { } target || _tree is null)
        {
            Notify(Tones.Warning, "build.noProject");
            return false;
        }

        if (_savingPaths.Count > 0)
        {
            Notify(Tones.Warning, "build.saving");
            return false;
        }

        var framework = _framework;
        string? profile = null;
        if (operation == BuildOperation.Run)
        {
            if ((only is null ? StartupProject : RunnableOf(only)) is not { } startup)
            {
                Notify(Tones.Warning, "build.noRunnable");
                return false;
            }

            (target, framework, profile) = (startup.Path, startup.Framework, ProfileOf(startup));
        }
        else if (only is not null)
        {
            target = only;
            if (!_projects.Any(project => project.Path.Equals(only, StringComparison.OrdinalIgnoreCase) && string.Equals(project.Framework, framework, StringComparison.OrdinalIgnoreCase))) framework = null;
        }
        else if (framework is not null)
        {
            // A solution has no framework of its own: the project that has it is built.
            var open = ActiveTab?.Document.Path ?? string.Empty;
            var project = _projects.Where(project => string.Equals(project.Framework, framework, StringComparison.OrdinalIgnoreCase))
                .MaxBy(project => project.Documents.Contains(open, StringComparer.OrdinalIgnoreCase));
            if (project is null) framework = null;
            else target = project.Path;
        }

        var request = new BuildRequest(operation, target, Configuration, framework, profile);
        var build = _build = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        var root = _tree.Root.Path;
        // What is a part of something else has what it needs on the disk.
        var unsaved = operation == BuildOperation.Clean || quietly ? [] : _tabs.Where(tab => tab.Document.IsModified && (IsWithin(tab.Document.Path, root) ||
            _projects.Any(project => project.Documents.Contains(tab.Document.Path, StringComparer.OrdinalIgnoreCase)))).ToArray();
        _buildProblems.Clear();
        _knownBuildProblems.Clear();
        UpdateProblems();
        if (_settings.IsOn("build.showOutput") && !quietly) ShowPanel(OutputPanel, toggles: false);
        var name = Word(WordOf(operation));
        Log("build.started", name, target, request.Configuration);
        var activity = _locale.Format("build.running", name);
        BeginActivity(activity);
        _ = _refreshStop?.CancelAsync();
        // A failed save leaves the build waiting for nothing: it is given up below.
        Save(unsaved, () => _ = RunBuild(request, root, build, name, activity, quietly, ended));
        if (unsaved.Length > 0) WatchSaves(unsaved, build, activity);
        return true;
    }

    /// <summary>A project as Run starts it: under the framework that was picked, if it has that.</summary>
    private ProjectInfo? RunnableOf(string path) => _projects.Where(project => project.Runnable && project.Path.Equals(path, StringComparison.OrdinalIgnoreCase))
        .MaxBy(project => string.Equals(project.Framework, _framework, StringComparison.OrdinalIgnoreCase));

    /// <summary>Ending a tree of processes takes a while, and is not waited for here.</summary>
    private void StopBuild() => _ = _build?.CancelAsync();

    private void WatchSaves(DocumentTab[] tabs, CancellationTokenSource build, string activity) => Task.Run(async () =>
    {
        while (!build.IsCancellationRequested)
        {
            await Task.Delay(SavePoll).ConfigureAwait(false);
            var done = new TaskCompletionSource<bool>();
            Post(() =>
            {
                var saving = tabs.Any(tab => _savingPaths.Contains(tab.Document.Path));
                if (!saving && _buildEvents is null && _build == build) EndBuild(build, activity);
                done.SetResult(!saving);
            });
            if (await done.Task.ConfigureAwait(false)) return;
        }
    });

    private static readonly TimeSpan SavePoll = TimeSpan.FromMilliseconds(100);

    private async Task RunBuild(BuildRequest request, string root, CancellationTokenSource build, string name, string activity, bool quietly, Action<bool>? ended)
    {
        var events = _buildEvents = new BuildEvents();
        var stop = build.Token;
        (int Tone, string Word, object?[] Values) result;
        try
        {
            var code = await Task.Run(async () =>
            {
                var sdk = await DotnetToolchain.ResolveAsync(root, stop).ConfigureAwait(false);
                return await DotnetBuild.RunAsync(sdk, request, _options.Tooling!.BuildLogger, (line, isError) =>
                {
                    events.Lines.Writer.TryWrite(line);
                    WakeForBuild();
                }, problem =>
                {
                    if (Interlocked.Increment(ref events.ProblemCount) > MostBuildProblems) return;
                    events.Problems.Enqueue(problem);
                    WakeForBuild();
                }, stop).ConfigureAwait(false);
            }).ConfigureAwait(false);
            result = code == 0 ? (Tones.Good, "build.succeeded", [name]) : (Tones.Bad, "build.failed", [name, code]);
        }
        catch (OperationCanceledException) { result = (Tones.Plain, "build.cancelled", [name]); }
        catch (Exception error) { result = (Tones.Bad, "build.broken", [name, error.Message]); }

        events.Lines.Writer.TryComplete();
        Post(() =>
        {
            DrainBuildEvents();
            UpdateProblems();
            EndBuild(build, activity);
            var hasFailed = result.Tone == Tones.Bad;
            if (quietly && (!hasFailed || ended is not null)) Log(result.Word, result.Values);
            else Notify(result.Tone, result.Word, result.Values);
            ended?.Invoke(hasFailed);
            if (ended is null && _errorCount > 0 && result.Tone == Tones.Bad) ShowPanel(ProblemsPanel, toggles: false);
        });
    }

    internal bool Run(string command) => _commands.TryRun(command);
    internal bool CanRun(string command) => _commands.Find(command) is { IsEnabled: true };

    internal Settings Settings => _settings;
    internal IEnumerable<string> MissingIcons => _missingIcons;
    internal bool HasOffers => _completions.Length > 0;
    /// <summary>Whether something came from the background that the next frame takes in.</summary>
    internal bool HasPosts => !_posted.IsEmpty;
    internal bool IsBuilding => _build is not null || _restoreNext is not null;
    internal bool IsReadingProjects => _refreshes;
    internal bool HasLanguage => _host is not null;
    internal bool HasSolutionTree => _solutionTree is not null;
    internal bool HasFirstColors => ActiveTab is { HasCompilerColors: true };
    internal bool HasCompilerColors => ActiveTab is { HasCompilerColors: true, HasDraftColors: false };
    /// <summary>What is asked and done, and the last that was said.</summary>
    internal IEnumerable<string> OutputTail =>
        [.. _dialog is { } question ? [$"{question.Title} \"{_dialogName}\""] : Array.Empty<string>(), .. _activities, .. _output.Snapshot.TakeLast(8).Select(static line => line.Text)];

    private void EndBuild(CancellationTokenSource build, string activity)
    {
        EndActivity(activity);
        if (_build != build) return;
        _build = null;
        _buildEvents = null;
        build.Dispose();
        if (_restoreNext is not null)
        {
            // Who waited for this one hears of it first.
            Post(RestoreNext);
            return;
        }

        if (_refreshes) return;
        if (!_refreshAgain)
        {
            ReadPackages();
            return;
        }

        _refreshAgain = false;
        RefreshProjects();
    }

    /// <summary>Finds the packages of what was changed while something else ran.</summary>
    private void RestoreNext()
    {
        if (_build is not null || _restoreNext is not { } told) return;
        if (_savingPaths.Count > 0)
        {
            _ = Task.Delay(SavePoll, _stop.Token).ContinueWith(_ => Post(RestoreNext), TaskContinuationOptions.OnlyOnRanToCompletion);
            return;
        }

        _restoreNext = null;
        if (StartBuild(BuildOperation.Restore, quietly: true, ended: told)) return;
        told(false);
        RefreshProjects();
    }

    private void WakeForBuild()
    {
        if (Interlocked.Exchange(ref _buildWakePending, 1) != 0) return;
        lock (_wakeGate)
            if (!_disposed) _context.Post();
    }

    private void DrainBuildEvents()
    {
        Interlocked.Exchange(ref _buildWakePending, 0);
        if (_buildEvents is not { } events) return;
        for (var count = 0; count < MostWaitingLines && events.Lines.Reader.TryRead(out var line); count++)
        {
            _output.Add(line);
            _redrawRequested = true;
        }

        var known = _buildProblems.Count;
        while (events.Problems.TryDequeue(out var problem))
            if (_knownBuildProblems.Add(problem)) _buildProblems.Add(problem);
        if (_buildProblems.Count != known) _problemsAreOld = true;
    }

    private void DisposeTooling()
    {
        _hostStop?.Cancel();
        _build?.Cancel();
        _hoverTimer?.Dispose();
        _lexTimer?.Dispose();
        _markdownTimer?.Dispose();
        _saveTimer?.Dispose();
        if (_host is { } session) _ = session.Host.DisposeAsync();
    }
}
