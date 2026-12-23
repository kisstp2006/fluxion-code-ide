// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Workbench.Workspace;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>Places in several files: where a symbol is used, or what a change is about to do, to take or leave file by file.</summary>
public sealed partial class Workbench
{
    private const string ReferencesPanel = "references";
    private const int MostPreviewed = 5000;
    private Results? _results;

    /// <param name="Place">Null for the row of a file itself.</param>
    private sealed record ResultRow(int File, string Path, string Text, string Detail, SourceLocation? Place, int Length);

    /// <param name="Changes">What is applied when it is accepted, a file for each row of one; empty for places only.</param>
    private sealed record Results(string Title, ResultRow[] Rows, FileChange[] Changes, bool HasErrors = false)
    {
        public bool[] Taken { get; } = [.. Changes.Select(static _ => true)];
    }

    private void ShowReferences(string title, CodeReference[] references)
    {
        var root = _tree?.Root.Path;
        var rows = new List<ResultRow>();
        foreach (var (index, file) in references.GroupBy(item => item.Location.Path, StringComparer.OrdinalIgnoreCase).Index())
        {
            rows.Add(FileRow(index, file.Key, file.Count(), root));
            rows.AddRange(file.Select(item => new ResultRow(index, file.Key, item.Line, item.Location.Line.ToString(), item.Location, item.Length)));
        }

        ShowResults(new Results(title, [.. rows], []));
    }

    /// <summary>Shows what would be changed, and changes it when told to.</summary>
    private void PreviewChanges(string title, FileChange[] changes, bool hasErrors)
    {
        var root = _tree?.Root.Path;
        var open = _tabs.ToDictionary(tab => tab.Document.Path, tab => tab.Document.Text, StringComparer.OrdinalIgnoreCase);
        InBackground(() =>
            {
                // No parallel query: the parts of an ordered one wait for each other, and on a busy computer one of them gets no thread.
                var files = new List<ResultRow>[changes.Length];
                Parallel.For(0, changes.Length, index =>
                {
                    var change = changes[index];
                    files[index] = RowsOf(index, change, change.Before is null ? string.Empty : open.GetValueOrDefault(change.Path) ?? ClosedFiles.Read(change).Text, root);
                });
                return files.SelectMany(static rows => rows).Take(MostPreviewed).ToArray();
            },
            rows => ShowResults(new Results(title, rows, changes, hasErrors)), error => Notify(Tones.Bad, "changes.failed", error.Message));
    }

    private void ShowResults(Results results)
    {
        _results = results;
        _main.View.Interface.ScrollTo("results-list"u8, 0, 0);
        ShowPanel(ReferencesPanel, toggles: false);
    }

    private static ResultRow FileRow(int index, string path, int count, string? root) =>
        new(index, path, root is not null && IsWithin(path, root) ? FolderIn(root, path) : Path.GetDirectoryName(path)!, count.ToString(), null, 0);

    /// <summary>Each changed line as it will be.</summary>
    private static List<ResultRow> RowsOf(int index, FileChange change, string text, string? root)
    {
        var rows = new List<ResultRow> { FileRow(index, change.Path, change.Edits.Length, root) };
        var made = ClosedFiles.Apply(text, change.Edits);
        var (line, lineStart, moved, shown) = (1, 0, 0, -1);
        foreach (var edit in change.Edits.OrderBy(edit => edit.Start))
        {
            for (int at; (at = text.AsSpan(lineStart, edit.Start - lineStart).IndexOf('\n')) >= 0; line++) lineStart += at + 1;
            var start = edit.Start + moved;
            moved += edit.Text.Length - edit.Length;
            if (line == shown) continue;
            shown = line;
            var from = start == 0 ? 0 : made.LastIndexOf('\n', start - 1) + 1;
            var end = made.IndexOf('\n', start) is >= 0 and var found ? found : made.Length;
            rows.Add(new ResultRow(index, change.Path, made[from..end].Trim(), line.ToString(), new SourceLocation(change.Path, line, edit.Start - lineStart + 1), edit.Length));
        }

        return rows;
    }

    private void AcceptResults()
    {
        if (_results is not { Changes.Length: > 0 } results) return;
        var taken = results.Changes.Where((_, index) => results.Taken[index]).ToArray();
        _results = null;
        _panelShown = false;
        FocusEditor();
        ApplyChanges(taken, SayChanged);
    }

    private void SayChanged(int places, int files) => Notify(Tones.Good, "changes.made", places, files);

    private void DropResults()
    {
        _results = null;
        _panelShown = false;
        FocusEditor();
    }

    private void DrawResults(Ui ui)
    {
        if (_results is not { } results)
        {
            DrawEmpty(ui, "references", "references.empty", "references.emptyHint");
            return;
        }

        ui.Open(new Declaration
        {
            Width = Sizing.Grow(), Height = Sizing.Fixed(_metrics.HeaderHeight), Padding = Padding.Xy(ui.Sizes.Loose, 0), Gap = ui.Sizes.Normal, AlignY = AlignY.CenterY,
        });
        SayFitting(ui, results.Title, ui.Ink((byte)(results.HasErrors ? Inks.Warning : Inks.DimText)));
        if (results.Changes.Length > 0)
        {
            if (ui.Button("results-apply"u8, _text[Word("changes.apply")], new ButtonOptions { Primary = true, Disabled = !results.Taken.Contains(true) })) Later(AcceptResults);
            if (ui.Button("results-drop"u8, _text[Word("dialog.cancel")])) Later(DropResults);
        }

        ui.Close();
        ui.VirtualList("results-list"u8, (uint)results.Rows.Length, _metrics.RowHeight, out var first, out var end);
        for (var index = (int)first; index < end; index++) DrawResult(ui, results, index);
        ui.VirtualListEnd();
    }

    private void DrawResult(Ui ui, Results results, int index)
    {
        var row = results.Rows[index];
        var id = _text.Row("result", index);
        var hasChoice = results.Changes.Length > 0;
        var isTaken = !hasChoice || results.Taken[row.File];
        if (row.Place is not null)
        {
            BeginRow(ui, id, inset: (ushort)(ui.Sizes.Loose + _metrics.FoldWidth));
            Say(ui, row.Detail, Inks.DisabledText, size: ui.Sizes.SmallerSize);
            SayFitting(ui, row.Text, ui.Ink((byte)(isTaken ? Inks.DimText : Inks.DisabledText)), InterfaceFonts.CodeSlot);
        }
        else
        {
            BeginRow(ui, id);
            if (hasChoice) ui.TickBox(isTaken);
            var name = Path.GetFileName(row.Path);
            var (icon, color) = FileIcon(ui, name);
            DrawIcon(ui, icon, _metrics.ToolIcon, color);
            Say(ui, name);
            SayFitting(ui, row.Text, ui.Ink(Inks.DisabledText));
            ui.Badge(_text[row.Detail], accent: false);
        }

        if (!EndControl(ui, id)) return;
        if (row.Place is not null) LaterShowPlace(row);
        else if (hasChoice) results.Taken[row.File] = !isTaken;
        else LaterOpen(row.Path);
    }

    private void LaterShowPlace(ResultRow row) => Later(() => NavigateTo(row.Place!, row.Length));
}
