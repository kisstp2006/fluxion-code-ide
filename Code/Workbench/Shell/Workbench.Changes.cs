// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Collections.Concurrent;
using Fluxion.Code.EditorCore.Commands;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Workbench.Workspace;
using Fluxion.Platform;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>Changes of several files as one: open ones change in their editors, closed ones on disk, and one undo takes all of it back.</summary>
public sealed partial class Workbench
{
    private const int MostChangeSets = 10;
    private readonly List<ChangeSet> _changeSets = [];

    /// <summary>Makes all of the changes, or none where one of the files is no longer what they were made for.</summary>
    /// <param name="made">Told of how many places and files were changed.</param>
    /// <param name="written">Done when the files that are not open have their texts on the disk.</param>
    /// <param name="keepsUndo">Whether it can be undone as one.</param>
    /// <param name="failed">Told when none of it was made.</param>
    private void ApplyChanges(FileChange[] changes, Action<int, int> made, Action? written = null, bool keepsUndo = true, Action? failed = null)
    {
        if (changes.Length == 0)
        {
            Notify(Tones.Plain, "changes.none");
            return;
        }

        var activity = Word("status.changing");
        BeginActivity(activity);
        var open = _tabs.Select(tab => tab.Document.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        InBackground(() =>
        {
            var closed = new ConcurrentDictionary<string, EditorDocument>(StringComparer.OrdinalIgnoreCase);
            Parallel.ForEach(changes.Where(change => change.Before is not null && !open.Contains(change.Path)), change => closed[change.Path] = ClosedFiles.Read(change));
            return closed;
        }, read =>
        {
            EndActivity(activity);
            var stale = changes.FirstOrDefault(change => TabOf(change.Path) is { } tab
                ? tab.Document.IsReadOnly || FileChange.Fingerprint(tab.Document.Text) != change.Before
                : change.Before is not null && !read.ContainsKey(change.Path));
            if (stale is null)
            {
                Apply(read);
                return;
            }

            Notify(Tones.Bad, "changes.stale", Path.GetFileName(stale.Path));
            failed?.Invoke();
        }, error =>
        {
            EndActivity(activity);
            Notify(Tones.Bad, "changes.failed", error.Message);
            failed?.Invoke();
        });

        void Apply(ConcurrentDictionary<string, EditorDocument> read)
        {
            var files = new List<ChangedFile>();
            var closed = new List<Action>();
            foreach (var change in changes)
            {
                if (change.Before is null)
                {
                    var text = change.Edits[0].Text;
                    closed.Add(() => ClosedFiles.Make(change.Path, text));
                    files.Add(new ChangedFile(change.Path, null, text));
                    continue;
                }

                var tab = TabOf(change.Path);
                var document = tab?.Document ?? read[change.Path];
                var (text1, state) = (document.Text, document.Buffer.State);
                document.ReplaceAll(change.Edits.Select(edit => (edit.Start, edit.Length, edit.Text)), ClosedFiles.OffsetAfter(change.Edits, document.Buffer.Caret));
                if (tab is null) closed.Add(document.Save);
                files.Add(new ChangedFile(change.Path, text1, document.Text, tab?.Document, state, document.Buffer.State));
            }

            if (keepsUndo) _changeSets.Add(new ChangeSet([.. files]));
            if (_changeSets.Count > MostChangeSets) _changeSets.RemoveAt(0);
            _editor.WakeCaret();
            _redrawRequested = true;
            made(changes.Sum(change => change.Edits.Length), changes.Length);
            WriteClosed(closed, files, written);
        }
    }

    private void WriteClosed(List<Action> writes, IEnumerable<ChangedFile> files, Action? written)
    {
        if (writes.Count == 0)
        {
            written?.Invoke();
            return;
        }

        string[] paths = [.. files.Where(file => file.Document is null).Select(file => file.Path)];
        InBackground(() =>
        {
            var failed = new List<string>();
            foreach (var write in writes)
            {
                try { write(); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { failed.Add(error.Message); }
            }

            return failed;
        }, failed =>
        {
            foreach (var error in failed) Notify(Tones.Bad, "changes.failed", error);
            written?.Invoke();
            if (_watcher is not null) return;
            var changes = new WorkspaceChanges([.. paths], []);
            foreach (var path in paths) changes.Entries.Add(path);
            _filesAreFresh = false;
            TellService(changes);
        });
    }

    /// <summary>Undoes, or does again, all of a change that the open file's last step is a part of.</summary>
    private bool StepChanges(EditorDocument document, bool undo)
    {
        if (_changeSets.FindLast(set => set.IsNextIn(document, undo)) is not { } set) return false;
        StepChanges(set, undo);
        return true;
    }

    private void StepChanges(ChangeSet set, bool undo)
    {
        set.IsUndone = undo;
        var closed = new List<ChangedFile>();
        var skipped = new List<string>();
        foreach (var file in set.Files)
        {
            var (from, to) = undo ? (file.After, file.Before) : (file.Before, file.After);
            if (TabOf(file.Path) is not { } tab) closed.Add(file);
            else if (tab.Document == file.Document && tab.Document.Buffer.State == (undo ? file.StateAfter : file.StateBefore))
                tab.Document.Perform(undo ? EditorCommand.Undo : EditorCommand.Redo, extendSelection: false, _editor.Code.Rules);
            else if (from is not null && to is not null && tab.Document.Text == from) tab.Document.ReplaceAll([(0, from.Length, to)], Math.Min(tab.Document.Buffer.Caret, to.Length));
            else skipped.Add(file.Path);
        }

        InBackground(() => closed.Where(file => !Step(file)).Select(file => file.Path).ToArray(), left =>
        {
            // A file that was made goes where it can be had back from.
            foreach (var file in closed.Where(file => undo && file.Before is null && File.Exists(file.Path)).ToArray())
                ChangeDisk(file.Path, () => _options.Trash(file.Path));
            foreach (var path in skipped.Concat(left)) Notify(Tones.Warning, "changes.kept", Path.GetFileName(path));
            set.Stepped?.Invoke();
        }, error => Notify(Tones.Bad, "changes.failed", error.Message));

        bool Step(ChangedFile file)
        {
            if (file.Before is { } before) return undo ? ClosedFiles.Exchange(file.Path, file.After, before) : ClosedFiles.Exchange(file.Path, before, file.After);
            if (undo) return true;
            ClosedFiles.Make(file.Path, file.After);
            return true;
        }
    }
}
