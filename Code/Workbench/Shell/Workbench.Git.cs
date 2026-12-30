// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.EditorCore.Text;
using Fluxion.Code.Workbench.Workspace;
using Fluxion.RendererCore.UI;
using Fluxion.Platform;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>What is not as in the last commit: files in the side bar, and lines beside the code.</summary>
public sealed partial class Workbench
{
    private const string MessageField = "commit-message";
    private static readonly TimeSpan ComparePause = TimeSpan.FromMilliseconds(150);
    private GitRepository? _repository;
    private GitWatcher? _gitWatcher;
    private GitStatus? _git;
    private ChangeRow[] _changeRows = [];
    private string _commitMessage = string.Empty;
    /// <summary>Whether git is asked now, and whether it has to be once more.</summary>
    private bool _gitIsRead, _gitIsOld;
    /// <summary>What git was told to do and has not done yet.</summary>
    private bool _gitWorks;

    /// <param name="File">Null for the row above a part's files.</param>
    private sealed record ChangeRow(bool IsStaged, GitFile? File, string Name, string Detail, FileState State);

    private void AddGitCommands()
    {
        var canWork = () => _repository is not null && !_gitWorks;
        _commands.Add("git.refresh", RefreshGit, () => _repository is not null);
        _commands.Add("git.stageAll", () => Stage(FilesOf(staged: false)), () => canWork() && HasFiles(staged: false));
        _commands.Add("git.unstageAll", () => Unstage(FilesOf(staged: true)), () => canWork() && HasFiles(staged: true));
        _commands.Add("git.commit", Commit, () => canWork() && HasFiles(staged: true) && !string.IsNullOrWhiteSpace(_commitMessage));
        _commands.Add("git.nextChange", () => StepChange(forward: true), HasLineChanges);
        _commands.Add("git.previousChange", () => StepChange(forward: false), HasLineChanges);
        _commands.Add("git.revertChange", RevertChange, () => CanEdit && ChangeAtCaret is not null);

        bool HasLineChanges() => IsEditorShown && EditedTab!.ShownLines?.Changes.Count > 0;
        bool HasFiles(bool staged) => Array.Exists(_changeRows, row => row.IsStaged == staged);
        GitFile[] FilesOf(bool staged) => [.. _changeRows.Where(row => row.IsStaged == staged && row.File is not null).Select(static row => row.File!)];
    }

    // ---- What git says

    private void FindRepository()
    {
        var root = _tree!.Root.Path;
        InBackground(() => GitRepository.Find(root) is { } found ? (Repository: found, Branch: found.ReadBranch()) : default, found =>
        {
            if (_tree?.Root.Path != root) return;
            // The same one again keeps what is shown of it until its changes are read.
            if (found.Repository is { } known && known.Folder == _repository?.Folder && known.Root == _repository.Root)
            {
                RefreshGit();
                return;
            }

            _gitWatcher?.Dispose();
            _gitWatcher = null;
            (_repository, _branch, _git, _changeRows) = (found.Repository, found.Branch, null, []);
            if (found.Repository is not { } repository) return;
            _gitWatcher = new GitWatcher(repository.Folder, () => Post(RefreshGit));
            RefreshGit();
        });
    }

    private void RefreshGit()
    {
        foreach (var window in _windows)
            foreach (var side in window.Sides)
                if (side.Front?.File is { } file) ReadCommitted(file);
        if (_repository is not { } repository)
        {
            // One may have been made since.
            if (_tree is not null) FindRepository();
            return;
        }

        _gitIsOld = true;
        if (_gitIsRead) return;
        (_gitIsRead, _gitIsOld) = (true, false);
        InBackground(() => repository.ReadStatus(_stop.Token), status =>
        {
            Read();
            if (_repository != repository) return;
            var changed = ChangedPaths;
            _git = status;
            if (_searchWaits || _searchesChanged && !changed.SequenceEqual(ChangedPaths)) StartTextSearch();
            var way = (status.Ahead > 0 ? $" ↑{status.Ahead}" : string.Empty) + (status.Behind > 0 ? $" ↓{status.Behind}" : string.Empty);
            _branch = status.Branch + way;
            _changeRows = RowsOf(status, repository.Root);
        }, error =>
        {
            Read();
            // Without git, or with a repository it cannot read, there are no changes to show. The output says why.
            Log("git.failed", error.Message);
            if (_searchWaits) StartTextSearch();
        });

        void Read()
        {
            _gitIsRead = false;
            if (_gitIsOld) RefreshGit();
        }
    }

    private static ChangeRow[] RowsOf(GitStatus status, string root)
    {
        return [.. Part(staged: true), .. Part(staged: false)];

        IEnumerable<ChangeRow> Part(bool staged)
        {
            var rows = status.Files.Select(file => new ChangeRow(staged, file, Path.GetFileName(file.Path), FolderIn(root, file.Path), staged ? file.Staged : file.OnDisk))
                .Where(static row => row.State != FileState.Same).OrderBy(static row => row.File!.Path, StringComparer.OrdinalIgnoreCase).ToArray();
            return rows.Length == 0 ? [] : [new ChangeRow(staged, null, staged ? "git.staged" : "git.changed", rows.Length.ToString(), FileState.Same), .. rows];
        }
    }

    // ---- What git is told

    private void Stage(GitFile[] files) => TellGit((repository, stop) => repository.Stage(files, stop));

    private void Unstage(GitFile[] files)
    {
        var hasCommit = _git?.Commit is not null;
        // A renamed file is two for git: the one that came and the one that went.
        TellGit((repository, stop) => repository.Unstage(files.SelectMany(static file => file.OldPath is { } old ? (string[])[file.Path, old] : [file.Path]), hasCommit, stop));
    }

    private void Discard(GitFile file)
    {
        var isNew = file.OnDisk == FileState.Untracked;
        Ask(new Question(_locale.Format("git.discardTitle", Path.GetFileName(file.Path)), Word(isNew ? "git.trashHint" : "git.discardHint"),
        [
            new Answer("git.discard", () => TellGit((repository, stop) =>
            {
                if (isNew) _options.Trash(file.Path);
                else repository.Discard([file.Path], stop);
            }), IsDanger: true),
        ]));
    }

    private void Commit()
    {
        var message = _commitMessage.Trim();
        TellGit((repository, stop) => repository.Commit(message, stop), () =>
        {
            _commitMessage = string.Empty;
            FillField(MessageField, string.Empty);
            Notify(Tones.Good, "git.committed", message.Split('\n')[0]);
        });
    }

    private void TellGit(Action<GitRepository, CancellationToken> work, Action? done = null)
    {
        if (_repository is not { } repository || _gitWorks) return;
        _gitWorks = true;
        var activity = Word("git.working");
        BeginActivity(activity);
        InBackground(() =>
        {
            work(repository, _stop.Token);
            return true;
        }, _ =>
        {
            Ended();
            done?.Invoke();
        }, error =>
        {
            Ended();
            Notify(Tones.Bad, "git.failed", error.Message);
        });

        void Ended()
        {
            _gitWorks = false;
            EndActivity(activity);
            RefreshGit();
        }
    }

    // ---- Lines

    /// <summary>Reads the open file as it was committed. It may be in another repository than the folder.</summary>
    private void ReadCommitted(DocumentTab tab)
    {
        if (tab.Document is { IsReadOnly: true } or { IsUntitled: true }) return;
        var path = tab.Document.Path;
        InBackground(() => GitRepository.Find(Path.GetDirectoryName(path)!)?.ReadCommitted(path, _stop.Token) is { } contents ? EditorDocument.ReadText(contents) : null, text =>
        {
            if (text != tab.Committed?.Old)
            {
                tab.Committed = text is null ? null : new LineComparison(text);
                if (text is null) _editor.Code.SetChanges(tab.Document, []);
            }

            if (_compareWhenOpen != path || ActiveTab != tab) return;
            _compareWhenOpen = null;
            _commands.TryRun("compare.commit");
        }, static _ => { });
    }

    /// <summary>Whether a text changed since it was compared, and is not being compared now.</summary>
    private static bool IsOld(DocumentTab tab, [NotNullWhen(true)] LineComparison? lines) => lines is { IsRunning: false } && lines.Revision != tab.Document.Revision;

    /// <summary>Compares the text with another one a little after it changed.</summary>
    private void QueueComparison(DocumentTab tab, LineComparison lines, Action<DocumentTab, LineComparison> found)
    {
        lines.IsRunning = true;
        _ = Task.Delay(lines.Revision < 0 ? TimeSpan.Zero : ComparePause).ContinueWith(_ => Post(() =>
        {
            var (revision, text) = (tab.Document.Revision, tab.Document.Text);
            InBackground(() => LineDiff.Compare(lines.Old, text), changes =>
            {
                (lines.IsRunning, lines.Revision, lines.Changes) = (false, revision, changes);
                found(tab, lines);
            }, _ => lines.IsRunning = false);
        }), TaskScheduler.Default);
    }

    private void CommitCompared(DocumentTab tab, LineComparison lines)
    {
        if (tab.Committed == lines) _editor.Code.SetChanges(tab.Document, lines.Changes);
    }

    private void TextCompared(DocumentTab tab, LineComparison lines)
    {
        foreach (var (side, shown) in PlacesOf(tab))
            if (side.FileTab == shown && shown.Compared?.Lines == lines) ShowComparison(side);
    }

    private LineChange? ChangeAtCaret
    {
        get
        {
            var buffer = _editor.Document.Buffer;
            var line = buffer.LineAt(buffer.Caret);
            foreach (var change in EditedTab!.ShownLines?.Changes ?? [])
                if (line >= change.NewStart && line < Math.Max(change.NewEnd, change.NewStart + 1)) return change;
            return null;
        }
    }

    private void StepChange(bool forward)
    {
        var buffer = _editor.Document.Buffer;
        var line = buffer.LineAt(buffer.Caret);
        var changes = EditedTab!.ShownLines!.Changes;
        // Past the last it starts over.
        var to = forward ? changes.FirstOrDefault(change => change.NewStart > line, changes[0]) : changes.LastOrDefault(change => change.NewStart < line, changes[^1]);
        var start = buffer.LineStart(Math.Min(to.NewStart, buffer.LineCount - 1));
        _editor.Code.Show(start, start);
        _redrawRequested = true;
    }

    /// <summary>Puts back the committed lines, as an edit.</summary>
    private void RevertChange()
    {
        var tab = ActiveTab!;
        // The change was found in this text, or its lines are others by now.
        if (EditedTab!.ShownLines is not { Old: var committed } lines || lines.Revision != tab.Document.Revision || ChangeAtCaret is not { } change) return;
        var (from, count) = LineDiff.RangeOf(committed, change.OldStart, change.OldCount);
        var (start, length) = LineDiff.RangeOf(tab.Document.Text, change.NewStart, change.NewCount);
        _editor.Code.Replace(start, length, committed.Substring(from, count));
        TextEdited();
    }

    // ---- Drawing

    private void DrawChangesView(Ui ui)
    {
        BeginViewHeader(ui, ChangesView);
        if (_repository is not null)
        {
            CommandButton(ui, "changes", "git.unstageAll");
            CommandButton(ui, "changes", "git.stageAll");
            CommandButton(ui, "changes", "git.refresh");
        }

        EndViewHeader(ui, ChangesView);
        if (_repository is null)
        {
            DrawEmpty(ui, "changes", "git.noRepository", "git.noRepositoryHint");
            return;
        }

        ui.Open(new Declaration
        {
            Width = Sizing.Grow(), Direction = Direction.TopToBottom, Padding = new Padding { Left = ui.Sizes.Tight, Right = ui.Sizes.Tight, Bottom = ui.Sizes.Normal }, Gap = ui.Sizes.Tight,
        });
        ui.TextField(_text[MessageField], new TextFieldOptions { Placeholder = _text.Of(Word("git.message")), Multiline = true });
        if (ui.Button("commit"u8, _text[Word("git.commit")], new ButtonOptions { Primary = true, Disabled = !_commands.Find("git.commit")!.IsEnabled })) LaterRun("git.commit");
        ui.Close();
        if (_changeRows.Length == 0)
        {
            if (_git is not null) DrawEmpty(ui, "check", "git.none", "git.noneHint");
            return;
        }

        ui.VirtualList("changes-list"u8, (uint)_changeRows.Length, _metrics.RowHeight, out var first, out var end);
        for (var index = (int)first; index < end; index++) DrawChange(ui, _changeRows[index], index);
        ui.VirtualListEnd();
    }

    private void DrawChange(Ui ui, ChangeRow row, int index)
    {
        var id = _text.Row("change", index);
        if (row.File is not { } file)
        {
            BeginRow(ui, id);
            SayFitting(ui, Word(row.Name), ui.Ink(Inks.DimText), strong: true);
            ui.Badge(_text[row.Detail], accent: false);
            EndControl(ui, id);
            return;
        }

        BeginRow(ui, id, string.Equals(ActiveTab?.Document.Path, file.Path, StringComparison.OrdinalIgnoreCase));
        var (icon, color) = FileIcon(ui, row.Name);
        DrawIcon(ui, icon, _metrics.ToolIcon, color);
        Say(ui, row.Name, row.State == FileState.Deleted ? Inks.DisabledText : Inks.Text);
        SayFitting(ui, row.Detail, ui.Ink(Inks.DisabledText));
        var isTold = false;
        if (ui.IsPointerWithin(id) && !_gitWorks)
        {
            var side = ui.Sizes.TreeRow - ui.Sizes.Tight;
            if (!row.IsStaged && row.State != FileState.Conflicted &&
                IconButton(ui, _text.Row("change-discard", index), "undo", Word("git.discard"), side: side, iconSize: ui.Sizes.SmallerSize))
            {
                LaterDiscard(file);
                isTold = true;
            }

            var (toolIcon, word) = row.IsStaged ? ("minus", "git.unstage") : ("plus", "git.stage");
            if (IconButton(ui, _text.Row("change-stage", index), toolIcon, Word(word), side: side, iconSize: ui.Sizes.SmallerSize))
            {
                LaterStage(file, !row.IsStaged);
                isTold = true;
            }
        }

        var (letter, ink) = LetterOf(row.State);
        Say(ui, letter, ink, strong: true, size: ui.Sizes.SmallerSize);
        if (EndControl(ui, id) && !isTold) LaterOpenChange(row);
    }

    private static (string Letter, int Ink) LetterOf(FileState state) => state switch
    {
        FileState.Added => ("A", Inks.Good), FileState.Untracked => ("U", Inks.Good), FileState.Deleted => ("D", Inks.Bad), FileState.Renamed => ("R", Inks.Accent),
        FileState.Conflicted => ("!", Inks.Bad), _ => ("M", Inks.Warning),
    };

    private void LaterDiscard(GitFile file) => Later(() => Discard(file));

    private void LaterStage(GitFile file, bool stage) => Later(() =>
    {
        if (stage) Stage([file]);
        else Unstage([file]);
    });

    private void LaterOpenChange(ChangeRow row) => Later(() =>
    {
        var path = row.File!.Path;
        if (row.State == FileState.Deleted || !File.Exists(path)) OpenCommitted(path);
        else
        {
            // Without a text in the last commit there is nothing to compare with.
            _compareWhenOpen = row.State is FileState.Changed or FileState.Conflicted ? path : null;
            RequestDocumentOpen(path);
        }
    });

    /// <summary>The file whose comparison with the commit was asked for, until both of its texts are read.</summary>
    private string? _compareWhenOpen;

    private void OpenCommitted(string path)
    {
        if (_repository is not { } repository) return;
        InBackground(() => repository.ReadCommitted(path, _stop.Token), contents =>
        {
            if (contents is null) return;
            if (TabOf(path) is { } open) Activate(open);
            else AddTab(EditorDocument.OpenGenerated(path, EditorDocument.ReadText(contents)));
        });
    }
}
