// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Search;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Workbench.Workspace;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>Finding: in the open file, and in all of them.</summary>
public sealed partial class Workbench
{
    private const string FindField = "find-text", ReplaceField = "replace-text", SearchField = "search-text", SearchReplaceField = "search-replace";
    private string _searchReplacement = string.Empty;
    private const int MostMatches = 10_000;
    private static readonly TimeSpan SearchDelay = TimeSpan.FromMilliseconds(250);
    private readonly Label<(int Current, int Count)> _findCount = new();
    private readonly Label<(int Matches, int Files)> _searchSummary = new();
    private bool _findShown;
    private bool _replaceShown;
    private SearchQuery _find = new(string.Empty);
    private string _replacement = string.Empty;
    private TextSearch? _finder;
    private string? _findProblem;
    private List<TextMatch> _found = [];
    private int _foundIndex = -1;
    private (DocumentTab Tab, long State, SearchQuery Query)? _foundIn;

    private SearchQuery _search = new(string.Empty);
    private string? _searchProblem;
    private TextSearchResult? _searchResult;
    private SearchRow[] _searchRows = [];
    private CancellationTokenSource? _searchStop;
    private bool _searchWaits;
    /// <summary>Whether only the files are searched that are not as they were committed.</summary>
    private bool _searchesChanged;

    private sealed record SearchRow(string Path, string Folder, LineMatch? Match, string Count);

    private void ShowFind(bool replace)
    {
        if (!IsEditorShown) return;
        _findShown = true;
        _replaceShown = replace;
        var buffer = _editor.Document.Buffer;
        // What is selected in one line is most likely what is looked for.
        if (buffer.HasSelection && buffer.LineAt(buffer.Anchor) == buffer.LineAt(buffer.Caret)) SetFind(_find with { Text = buffer.SelectedText, IsPattern = false });
        if (replace) FillField(ReplaceField, _replacement);
        FillField(FindField, _find.Text, FieldFocus.Selected);
        UpdateFound();
    }

    private void CloseFind()
    {
        _findShown = false;
        _found = [];
        _foundIn = null;
        _editor.Code.SetMatches([]);
        FocusEditor();
    }

    private void SetFind(SearchQuery query)
    {
        _find = query;
        _finder = TextSearch.Create(query, out _findProblem, TextSearch.ShortSearch);
        _redrawRequested = true;
    }

    /// <summary>Finds again if the text, the file or the query is another one.</summary>
    private void UpdateFound()
    {
        if (!_findShown || ActiveTab is not { } tab) return;
        var place = (tab, tab.Document.Buffer.State, _find);
        if (_foundIn == place) return;
        _foundIn = place;
        _found = _finder?.FindAll(tab.Document.Text, MostMatches) ?? [];
        var from = Math.Min(tab.Document.Buffer.Anchor, tab.Document.Buffer.Caret);
        _foundIndex = _found.Count == 0 ? -1 : Math.Max(0, _found.FindIndex(match => match.Start >= from));
        _editor.Code.SetMatches(_found, _foundIndex);
        _redrawRequested = true;
    }

    private void StepFound(int by)
    {
        if (!_findShown)
        {
            ShowFind(_replaceShown);
            if (_find.Text.Length == 0) return;
        }

        UpdateFound();
        if (_found.Count == 0) return;
        var buffer = _editor.Document.Buffer;
        var (start, end) = (Math.Min(buffer.Anchor, buffer.Caret), Math.Max(buffer.Anchor, buffer.Caret));
        var isOnMatch = _foundIndex >= 0 && _found[_foundIndex].Start == start && _found[_foundIndex].End == end;
        _foundIndex = isOnMatch ? (_foundIndex + by + _found.Count) % _found.Count
            : by > 0 ? Math.Max(0, _found.FindIndex(match => match.Start >= start))
            : _found.FindLastIndex(match => match.End <= start) is >= 0 and var before ? before : _found.Count - 1;
        ShowFound();
    }

    private void ShowFound()
    {
        var match = _found[_foundIndex];
        _editor.Code.Show(match.Start, match.End);
        _editor.Code.SetMatches(_found, _foundIndex);
        _redrawRequested = true;
    }

    private void ReplaceFound()
    {
        UpdateFound();
        if (_finder is null || _foundIndex < 0 || ActiveTab is not { Document.IsReadOnly: false } tab) return;
        var match = _found[_foundIndex];
        var text = _finder.Replacement(tab.Document.Text, match, _replacement);
        _editor.Code.Replace(match.Start, match.Length, text);
        _editor.Code.Select(match.Start + text.Length, match.Start + text.Length);
        UpdateFound();
        if (_found.Count > 0) ShowFound();
    }

    private void ReplaceAllFound()
    {
        if (_finder is null || ActiveTab is not { Document.IsReadOnly: false } tab) return;
        var text = _finder.ReplaceAll(tab.Document.Text, _replacement, out var count);
        if (count == 0) return;
        var caret = Math.Min(tab.Document.Buffer.Caret, text.Length);
        tab.Document.Buffer.Replace(0, tab.Document.Buffer.Length, text, caret, caret);
        Notify(Tones.Good, "find.replaced", count);
        UpdateFound();
    }

    private void DrawFind(Ui ui)
    {
        if (!_findShown) return;
        var side = _metrics.Gap + _editor.Code.Options.ScrollbarWidth + (_editor.Code.MapBox?.Width ?? 0) / _scale;
        var floating = new Floating
        {
            Anchor = new Anchor { ElementX = AlignX.Right, ParentX = AlignX.Right }, Offset = new System.Numerics.Vector2(-side, _metrics.Gap), ZIndex = Layer.OverPanel,
        };
        BeginFloating(ui, _text["find-pane"], ref floating, Math.Min(_metrics.FindWidth, _width / 2));
        ui.Open(new Declaration { Width = Sizing.Grow(), Gap = ui.Sizes.Hair, AlignY = AlignY.CenterY });
        ui.TextField(_text[FindField], new TextFieldOptions { Placeholder = _text.Of(Word("find.placeholder")), Bad = _findProblem is not null });
        if (DrawQueryOptions(ui, "find", _find) is { } changed) SetFind(changed);
        ui.Close();

        if (_replaceShown)
        {
            ui.Open(new Declaration { Width = Sizing.Grow(), Gap = ui.Sizes.Hair, AlignY = AlignY.CenterY });
            ui.TextField(_text[ReplaceField], new TextFieldOptions { Placeholder = _text.Of(Word("find.replacePlaceholder")) });
            ui.Close();
        }

        ui.Open(new Declaration { Width = Sizing.Grow(), Gap = ui.Sizes.Hair, AlignY = AlignY.CenterY });
        var count = _findProblem is not null ? Word("find.badPattern") : _found.Count == 0 ? _find.Text.Length == 0 ? string.Empty : Word("find.none")
            : _findCount.Of((_foundIndex + 1, _found.Count), _locale, static (locale, at) => locale.Format("find.count", at.Current, at.Count));
        SayFitting(ui, count, ui.Ink((byte)(_find.Text.Length > 0 && _found.Count == 0 ? Inks.Bad : Inks.DimText)));
        if (_replaceShown)
        {
            if (ui.Button("find-replace-one"u8, _text[Word("find.replace")])) Later(ReplaceFound);
            if (ui.Button("find-replace-all"u8, _text[Word("find.replaceAll")])) Later(ReplaceAllFound);
        }
        else CommandButton(ui, "find", "find.replace");
        if (IconButton(ui, _text["find-previous"], "arrowUp", TipOf("find.previous"), enabled: _found.Count > 0)) Later(() => StepFound(-1));
        if (IconButton(ui, _text["find-next"], "arrowDown", TipOf("find.next"), enabled: _found.Count > 0)) Later(() => StepFound(1));
        if (IconButton(ui, _text["find-close"], "close", TipOf("find.close"))) Later(CloseFind);
        ui.Close();
        ui.Close();
    }

    /// <summary>The switches of a query. Returns it changed when one was pressed.</summary>
    private SearchQuery? DrawQueryOptions(Ui ui, string place, SearchQuery query)
    {
        SearchQuery? changed = null;
        if (Switch("find.matchCase", query.MatchCase)) changed = query with { MatchCase = !query.MatchCase };
        if (Switch("find.wholeWord", query.WholeWord)) changed = query with { WholeWord = !query.WholeWord };
        if (Switch("find.pattern", query.IsPattern)) changed = query with { IsPattern = !query.IsPattern };
        return changed;

        bool Switch(string word, bool on)
        {
            var id = _text.Id(place, word);
            BeginControl(ui, id, Sizing.Fixed(ui.Sizes.FieldHeight), ui.Sizes.FieldHeight, on);
            Say(ui, Word(MarkOf(word)), on ? Inks.Text : Inks.DimText);
            return EndControl(ui, id, tip: Word(word));
        }
    }

    private static string MarkOf(string word) => word switch
    {
        "find.matchCase" => "find.matchCaseMark",
        "find.wholeWord" => "find.wholeWordMark",
        _ => "find.patternMark",
    };

    private void SearchInFiles()
    {
        var buffer = _editor.Document.Buffer;
        if (_editor.SourceFocused && buffer.HasSelection && buffer.LineAt(buffer.Anchor) == buffer.LineAt(buffer.Caret)) SetSearch(_search with { Text = buffer.SelectedText });
        ShowSideView(SearchView, toggles: false);
        FillField(SearchField, _search.Text, FieldFocus.Selected);
    }

    private void SetSearch(SearchQuery query)
    {
        if (_search == query) return;
        _search = query;
        StartTextSearch();
    }

    /// <summary>The files that are not as they were committed. One that was deleted has no text to find anything in.</summary>
    private string[] ChangedPaths => _git is null ? [] : [.. _git.Files.Select(static file => file.Path).Distinct(StringComparer.OrdinalIgnoreCase)];

    private void StartTextSearch()
    {
        _searchStop?.Cancel();
        _searchStop = null;
        _searchWaits = false;
        var search = TextSearch.Create(_search, out _searchProblem);
        if (search is null || _tree is null)
        {
            (_searchResult, _searchRows) = (null, []);
            return;
        }

        RefreshFiles();
        if (!_filesAreRead || _searchesChanged && _git is null && _gitIsRead)
        {
            _searchWaits = true;
            return;
        }

        var source = _searchStop = CancellationTokenSource.CreateLinkedTokenSource(_workspaceStop.Token);
        var stop = source.Token;
        var root = _tree.Root.Path;
        var files = _searchesChanged ? ChangedPaths : _files.Paths;
        var unsaved = UnsavedTexts();
        InBackground(() =>
        {
            if (stop.WaitHandle.WaitOne(SearchDelay)) throw new OperationCanceledException(stop);
            var result = WorkspaceTextSearch.Find(files, search, unsaved, _options.SearchLimits, stop);
            var rows = result.Files.SelectMany(file => (IEnumerable<SearchRow>)
            [
                new SearchRow(file.Path, FolderIn(root, file.Path), null, file.Lines.Length.ToString()),
                .. file.Lines.Select(match => new SearchRow(file.Path, string.Empty, match, match.Line.ToString())),
            ]).ToArray();
            return (result, rows);
        }, done =>
        {
            (_searchResult, _searchRows) = done;
            _searchStop = null;
            if (done.result.IsTruncated) Log("search.truncated", done.result.Count);
        }, stop: stop);
        _redrawRequested = true;
    }

    /// <summary>Counts what would be replaced, in the texts as they are now, and asks before any of it is.</summary>
    private void ReplaceInFiles()
    {
        if (TextSearch.Create(_search, out _searchProblem) is not { } search) return;
        var (files, replacement, stop) = (_files.Paths, _searchReplacement, _workspaceStop.Token);
        var open = _tabs.Where(tab => tab.Document is { IsUntitled: false }).ToDictionary(tab => tab.Document.Path, tab => tab.Document.IsReadOnly ? null : tab.Document.Text, StringComparer.OrdinalIgnoreCase);
        var activity = Word("search.running");
        BeginActivity(activity);
        InBackground(() => WorkspaceTextSearch.Replace(files, search, replacement, open, _options.SearchLimits, stop), found =>
        {
            EndActivity(activity);
            var (changes, unread) = found;
            foreach (var path in unread) Notify(Tones.Warning, "changes.kept", Path.GetFileName(path));
            if (changes.Length == 0)
            {
                Notify(Tones.Plain, "changes.none");
                return;
            }

            Ask(new Question(_locale.Format("search.replaceTitle", changes.Sum(static change => change.Edits.Length), changes.Length), _locale.Format("search.replaceHint", _search.Text, replacement),
                [new Answer("find.replaceAll", () => ApplyChanges(changes, (_, _) =>
                {
                    Notify(Tones.Good, "find.replaced", changes.Sum(static change => change.Edits.Length));
                    StartTextSearch();
                }), IsPrimary: true)]));
        }, error =>
        {
            EndActivity(activity);
            Notify(Tones.Bad, "changes.failed", error.Message);
        });
    }

    private static string FolderIn(string root, string path) => Path.GetRelativePath(root, Path.GetDirectoryName(path)!) is var folder && folder == "." ? string.Empty : folder;

    private void DrawSearchView(Ui ui)
    {
        BeginViewHeader(ui, SearchView);
        EndViewHeader(ui, SearchView);
        ui.Open(new Declaration
        {
            Width = Sizing.Grow(), Direction = Direction.TopToBottom, Padding = new Padding { Left = ui.Sizes.Tight, Right = ui.Sizes.Tight, Bottom = ui.Sizes.Normal },
            Gap = ui.Sizes.Tight,
        });
        ui.Open(new Declaration { Width = Sizing.Grow(), Gap = ui.Sizes.Hair, AlignY = AlignY.CenterY });
        ui.TextField(_text[SearchField], new TextFieldOptions { Placeholder = _text.Of(Word("search.placeholder")), Bad = _searchProblem is not null });
        if (DrawQueryOptions(ui, "search", _search) is { } changed) LaterSearch(changed);
        if (_repository is not null) CommandButton(ui, "search", "search.changedOnly", ui.Sizes.FieldHeight, showsState: true);
        ui.Close();
        ui.Open(new Declaration { Width = Sizing.Grow(), Gap = ui.Sizes.Hair, AlignY = AlignY.CenterY });
        ui.TextField(_text[SearchReplaceField], new TextFieldOptions { Placeholder = _text.Of(Word("find.replacePlaceholder")) });
        CommandButton(ui, "search", "find.replaceInFiles");
        CommandButton(ui, "search", "search.toDocument");
        ui.Close();
        var summary = _searchProblem is not null ? Word("find.badPattern") : _searchStop is not null || _searchWaits ? Word("search.running")
            : _searchResult is { Count: > 0 } result ? _searchSummary.Of((result.Count, result.Files.Length), _locale,
                static (locale, found) => locale.Format("search.summary", found.Matches, found.Files)) : null;
        if (summary is not null) Say(ui, summary, Inks.DimText, size: ui.Sizes.SmallerSize);
        ui.Close();

        if (_searchResult is null) DrawEmpty(ui, "search", "search.start", "search.startHint");
        else if (_searchRows.Length == 0) DrawEmpty(ui, "search", "search.none", "search.noneHint");
        else DrawSearchRows(ui);
    }

    private void LaterSearch(SearchQuery query) => Later(() => SetSearch(query));

    private void DrawSearchRows(Ui ui)
    {
        ui.VirtualList("search-list"u8, (uint)_searchRows.Length, _metrics.RowHeight, out var first, out var end);
        for (var index = (int)first; index < end; index++)
        {
            var row = _searchRows[index];
            var id = _text.Row("search-result", index);
            if (row.Match is { } match)
            {
                BeginRow(ui, id, inset: (ushort)(ui.Sizes.Loose + _metrics.FoldWidth));
                Say(ui, row.Count, Inks.DisabledText, size: ui.Sizes.SmallerSize);
                SayFitting(ui, match.Preview, ui.Ink(Inks.DimText), InterfaceFonts.CodeSlot);
            }
            else
            {
                BeginRow(ui, id);
                var name = Path.GetFileName(row.Path);
                var (icon, color) = FileIcon(ui, name);
                DrawIcon(ui, icon, _metrics.ToolIcon, color);
                Say(ui, name);
                SayFitting(ui, row.Folder, ui.Ink(Inks.DisabledText));
                ui.Badge(_text[row.Count], accent: false);
            }

            if (!EndControl(ui, id)) continue;
            LaterShowMatch(row);
        }

        ui.VirtualListEnd();
    }

    private void LaterShowMatch(SearchRow row) => Later(() =>
    {
        if (row.Match is { } match) NavigateTo(new SourceLocation(row.Path, match.Line, match.Column), match.Length);
        else RequestDocumentOpen(row.Path);
    });
}
