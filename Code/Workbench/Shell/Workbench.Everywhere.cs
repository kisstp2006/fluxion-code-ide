// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Globalization;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.EditorCore.Search;
using Fluxion.Code.EditorCore.Text;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Workbench.Commands;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Code.Workbench.Workspace;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>What the picker finds: files, symbols, text, commands and settings, each alone or all at once.</summary>
public sealed partial class Workbench
{
    private const string EveryKind = "everywhere", FileKind = "files", CommandKind = "commands", LineKind = "lines", SymbolKind = "symbols", WorkspaceSymbolKind = "workspaceSymbols",
        TextKind = "text", SettingKindOfPick = "settings";
    private const int MostQuickFiles = 200, MostQuickMatches = 200;
    /// <summary>With fewer letters nearly every line would fit.</summary>
    private const int LeastTextLetters = 3;
    private const int LongestSelection = 100;
    /// <summary>What a text without a prefix is looked for in.</summary>
    private string _quickKind = FileKind;
    private WorkspaceFileList _files = WorkspaceFileList.Empty;
    private bool _filesAreFresh;
    private bool _filesAreRead;
    private readonly Dictionary<string, LateSearch> _lateSearches = [];

    /// <summary>What is looked for beside the window. Until it is found, what was found last stands in, as far as it still fits.</summary>
    private sealed class LateSearch
    {
        public CancellationTokenSource? Stop;
        public string Query { get; set; } = string.Empty;
        public List<QuickItem> Items { get; set; } = [];
        public bool IsRunning { get; set; }
    }

    private bool IsSearchingLate => _lateSearches.Values.Any(static search => search.IsRunning);

    private void ForgetLateSearches()
    {
        foreach (var search in _lateSearches.Values) search.Stop?.Cancel();
        _lateSearches.Clear();
    }

    /// <summary>Opens the picker for one of its kinds.</summary>
    private void OpenQuickPick(string kind)
    {
        RefreshFiles();
        var prefix = PrefixOf(kind);
        _quickKind = prefix.Length > 0 ? FileKind : kind;
        var buffer = _editor.Document.Buffer;
        // What is selected is most likely what is looked for.
        var isSought = kind == EveryKind && _editor.SourceFocused && buffer.HasSelection && Math.Abs(buffer.Anchor - buffer.Caret) <= LongestSelection && buffer.LineAt(buffer.Anchor) == buffer.LineAt(buffer.Caret);
        OpenPick(new QuickPick(kind == EveryKind ? "quick.everywhere" : "quick.files", FindByPrefix) { HasKinds = true }, isSought ? buffer.SelectedText : prefix,
            isSought ? FieldFocus.Selected : FieldFocus.AtEnd);
    }

    /// <summary>The letter that a kind is asked for with, or nothing.</summary>
    private string PrefixOf(string kind) => _layout.QuickPrefixes.FirstOrDefault(pair => pair.Value == kind).Key ?? string.Empty;

    private (string Kind, string Query) ReadQuickText(string text) =>
        text.Length > 0 && _layout.QuickPrefixes.GetValueOrDefault(text[..1]) is { } kind ? (kind, text[1..].Trim()) : (_quickKind, text.Trim());

    private void ShowQuickKind(string kind)
    {
        var (prefix, query) = (PrefixOf(kind), ReadQuickText(_quickText).Query);
        if (prefix.Length == 0) _quickKind = kind;
        _quickText = prefix + query;
        FillField(QuickField, _quickText, FieldFocus.AtEnd);
        RefreshQuickItems(isNewText: true);
    }

    private void StepQuickKind(int by)
    {
        var kinds = _layout.QuickKinds;
        ShowQuickKind(kinds[(Math.Max(0, Array.IndexOf(kinds, ReadQuickText(_quickText).Kind)) + by + kinds.Length) % kinds.Length]);
    }

    private List<QuickItem> FindByPrefix(string text)
    {
        var (kind, query) = ReadQuickText(text);
        return kind switch
        {
            EveryKind => FindEverywhere(query),
            CommandKind => FindCommands(query),
            LineKind => FindLine(query),
            SymbolKind => FindSymbols(query),
            WorkspaceSymbolKind => FindWorkspaceSymbols(query),
            TextKind => FindText(query),
            SettingKindOfPick => FindSettings(query),
            _ => FindFiles(query),
        };
    }

    private FoundAtOnce? _foundAtOnce;

    private sealed record FoundAtOnce(string Query, WorkspaceFileList Among, List<QuickItem> Files, List<QuickItem> Commands, List<QuickItem> Settings);

    /// <summary>A few of each kind below its title. The kind with the closest name is first, and text is last.</summary>
    private List<QuickItem> FindEverywhere(string query)
    {
        if (query.Length == 0) return FindFiles(query);
        // Of "Type.Member" and "Name.cs" either part may be the name.
        var last = query[(query.LastIndexOf('.') + 1)..];
        // What is asked for elsewhere comes later, and changes nothing about the rest.
        if (_foundAtOnce is not { } atOnce || atOnce.Query != query || atOnce.Among != _files)
            _foundAtOnce = atOnce = new FoundAtOnce(query, _files, [.. FindFiles(query).Where(IsClose)], [.. FindCommands(query).Where(IsClose)], FindSettings(query));
        (string Kind, List<QuickItem> Items)[] found = [(FileKind, atOnce.Files), (WorkspaceSymbolKind, FindWorkspaceSymbols(query)), (CommandKind, atOnce.Commands), (SettingKindOfPick, atOnce.Settings)];
        return [.. found.Where(static group => group.Items.Count > 0).OrderBy(group => group.Items.Take(_metrics.QuickGroupRows).Min(RankOf))
            .Append((TextKind, query.Length >= LeastTextLetters ? FindText(query) : [])).Where(static group => group.Item2.Count > 0).SelectMany(group => (IEnumerable<QuickItem>)
            [
                new QuickItem($"quick-title:{group.Item1}", string.Empty, Word($"quick.kind.{group.Item1}"), string.Empty, null, group.Item1), .. group.Item2.Take(_metrics.QuickGroupRows),
            ])];

        bool IsClose(QuickItem item) => NameMatch.Of(item.Label, query) < NameRank.InOrder;
        NameRank RankOf(QuickItem item) => (NameRank)Math.Min((byte)NameMatch.Of(item.Label, query), (byte)NameMatch.Of(item.Label, last));
    }

    private List<QuickItem> FindFiles(string query)
    {
        var root = _tree?.Root.Path ?? string.Empty;
        var active = ActiveTab;
        IEnumerable<string> paths = query.Length == 0
            ? AllTabs.OrderByDescending(static place => place.Tab.UsedAt).Select(static place => place.Tab.File).OfType<DocumentTab>().Distinct()
                .Where(file => file != active && !file.Document.IsReadOnly).Select(static file => file.Document.Path)
            : WorkspaceFiles.Rank(root, _files.Paths, query, MostQuickFiles, _nesting.IsCompanion);
        return paths.Select(path => new QuickItem($"quick-open-result:{path}", _data.IconOf(Path.GetFileName(path)).Icon, Path.GetFileName(path), ShownFolderOf(path), () => RequestDocumentOpen(path))).ToList();
    }

    /// <summary>The folder of a file, from the workspace's where it is in that.</summary>
    private string ShownFolderOf(string path)
    {
        var folder = Path.GetDirectoryName(path) ?? string.Empty;
        return _tree is { } tree && IsWithin(folder, tree.Root.Path) ? FolderIn(tree.Root.Path, path) : folder;
    }

    private List<QuickItem> FindCommands(string query) => _commands.All
        .Where(command => command.Id != "view.palette" && TitleOf(command.Id) is not null && command.IsEnabled)
        .Select(command => (Command: command, Title: TitleOf(command.Id)!, Rank: NameMatch.Of(TitleOf(command.Id)!, query))).Where(static item => item.Rank != NameRank.None)
        .OrderBy(static item => item.Rank).ThenBy(static item => item.Title, StringComparer.CurrentCultureIgnoreCase)
        .Select(item => new QuickItem($"command:{item.Command.Id}", _layout.Icons.GetValueOrDefault(item.Command.Id, "palette"), item.Title, string.Empty,
            () => _commands.TryRun(item.Command.Id), KeysOf(item.Command.Id))).ToList();

    /// <summary>What a command is called, or null where it has no words. A macro has its own name.</summary>
    private string? TitleOf(string command) => command.StartsWith(Macro.CommandPrefix, StringComparison.Ordinal) ? command[Macro.CommandPrefix.Length..] : _locale.Find(command);

    private List<QuickItem> FindLine(string query)
    {
        if (ActiveTab is not { } tab) return [];
        var most = tab.Document.LineCount;
        if (!int.TryParse(query, CultureInfo.InvariantCulture, out var line) || line < 1 || line > most)
            return [new QuickItem("quick-line", "info", _locale.Format("quick.lineRange", most), string.Empty, () => { })];
        return [new QuickItem("quick-line", "forward", _locale.Format("quick.lineHint", line), string.Empty, () =>
        {
            RememberPlace();
            _editor.GoTo(line, 1);
        })];
    }

    /// <summary>Those of the open file. Where no service tells them, they are what the text itself shows.</summary>
    private List<QuickItem> FindSymbols(string query) => (_outline.Length > 0 || ActiveTab is not { } tab ? _outline : [.. MembersOf(tab).Select(member => SymbolOf(tab.Document, member))])
        .Select(symbol => (Symbol: symbol, Rank: NameMatch.Of(symbol.Name, query))).Where(static item => item.Rank != NameRank.None)
        .OrderBy(item => query.Length == 0 ? NameRank.Equal : item.Rank)
        .Select((item, index) => new QuickItem($"symbol:{index}", "code", item.Symbol.Name, item.Symbol.Kind, () => NavigateTo(item.Symbol.Location)) { Tint = SymbolColor(item.Symbol.Kind) }).ToList();

    private static CodeSymbol SymbolOf(EditorDocument document, Member member)
    {
        var ((start, end), (line, column)) = (document.Buffer.WordAt(member.Name), document.PositionAt(member.Name));
        return new CodeSymbol(document.Buffer.TextIn(start, end - start), string.Empty, new SourceLocation(document.Path, line, column));
    }

    private List<QuickItem> FindWorkspaceSymbols(string query) => _host is not { } host ? [] : FindLate(WorkspaceSymbolKind, query, (search, stop) =>
        _ = AskHost(host, CaptureRequest(LanguageOperation.Symbols, string.Empty) with { Name = query }, reply =>
        {
            if (!stop.IsCancellationRequested) TakeLate(search, reply.Symbols.Select(ItemOf));
        }, stop));

    private QuickItem ItemOf(CodeSymbol symbol) => new($"symbol:{symbol.Location.Path}:{symbol.Location.Line}:{symbol.Location.Column}", "code", symbol.Name, symbol.Container, () => NavigateTo(symbol.Location),
        $"{Path.GetFileName(symbol.Location.Path)}:{symbol.Location.Line}") { Tint = SymbolColor(symbol.Kind) };

    private List<QuickItem> FindText(string query) => FindLate(TextKind, query, (search, stop) =>
    {
        // Where the files are not listed yet, it is asked again as soon as they are.
        if (!_filesAreRead || TextSearch.Create(new SearchQuery(query), out _) is not { } finder)
        {
            search.Query = string.Empty;
            return;
        }

        var (files, unsaved, limits) = (_files.Paths, UnsavedTexts(), _options.SearchLimits with { MaximumMatches = MostQuickMatches });
        InBackground(() =>
        {
            if (stop.WaitHandle.WaitOne(SearchDelay)) throw new OperationCanceledException(stop);
            return WorkspaceTextSearch.Find(files, finder, unsaved, limits, stop);
        }, found => TakeLate(search, found.Files.SelectMany(file => file.Lines, (file, match) => new QuickItem($"text:{file.Path}:{match.Line}:{match.Column}", _data.IconOf(Path.GetFileName(file.Path)).Icon,
            $"{Path.GetFileName(file.Path)}:{match.Line}", match.Preview.Trim(), () => NavigateTo(new SourceLocation(file.Path, match.Line, match.Column), match.Length))).Take(MostQuickMatches)), stop: stop);
    });

    private Dictionary<string, string> UnsavedTexts() => _tabs.Where(static tab => tab.Document.IsModified)
        .ToDictionary(static tab => tab.Document.Path, static tab => tab.Document.Text, StringComparer.OrdinalIgnoreCase);

    private List<QuickItem> FindSettings(string query) => _data.Settings.Select(setting => (Setting: setting, Name: Word($"settings.{setting.Id}")))
        .Select(item => (item.Setting, item.Name, Rank: NameMatch.Of(item.Name, query))).Where(static item => item.Rank < NameRank.InOrder).OrderBy(static item => item.Rank)
        .Select(item => new QuickItem($"setting:{item.Setting.Id}", "settings", item.Name, Word($"settings.group.{item.Setting.Group}"), () => ShowSetting(item.Name))).ToList();

    /// <summary>Asks for something beside the window if the text is another one, and gives what is known by now.</summary>
    private List<QuickItem> FindLate(string kind, string query, Action<LateSearch, CancellationToken> ask)
    {
        if (!_lateSearches.TryGetValue(kind, out var search)) _lateSearches[kind] = search = new LateSearch();
        if (search.Query != query)
        {
            search.Query = query;
            search.IsRunning = query.Length > 0;
            var stop = Renew(ref search.Stop, _workspaceStop.Token);
            if (search.IsRunning) ask(search, stop);
            else search.Items = [];
        }

        return search.IsRunning ? search.Items.FindAll(item => $"{item.Label} {item.Detail}".Contains(query, StringComparison.CurrentCultureIgnoreCase)) : search.Items;
    }

    private void TakeLate(LateSearch search, IEnumerable<QuickItem> items)
    {
        (search.Items, search.IsRunning) = ([.. items], false);
        RefreshQuickItems();
    }

    /// <summary>Reads the list of files again if something came or went since.</summary>
    private void RefreshFiles()
    {
        if (_filesAreFresh || _tree is not { } tree) return;
        _filesAreFresh = true;
        var (root, excluded, ofProjects) = (tree.Root.Path, _excluded, _projectFiles);
        var stop = _workspaceStop.Token;
        InBackground(() =>
        {
            var inside = WorkspaceFiles.List(root, excluded, _options.FileLimits, stop);
            // The projects of a solution may lie beside its folder.
            return inside with { Paths = [.. inside.Paths, .. ofProjects.Where(path => !IsWithin(path, root) && !excluded.Hold(Path.GetPathRoot(path)!, path)).Order(StringComparer.OrdinalIgnoreCase)] };
        }, files =>
        {
            _files = files;
            _filesAreRead = true;
            if (files.IsTruncated) Log("quick.truncated");
            RefreshQuickItems();
            Filter();
            if (_searchWaits) StartTextSearch();
        }, stop: stop);
    }

    // ---- What it looks like

    private void DrawQuickKinds(Ui ui)
    {
        var shown = ReadQuickText(_quickText).Kind;
        ui.Open(new Declaration { Width = Sizing.Grow(), Gap = ui.Sizes.Hair, AlignY = AlignY.CenterY });
        foreach (var kind in _layout.QuickKinds)
        {
            var id = _text.Id("quick-kind", kind);
            BeginControl(ui, id, Sizing.Fit(), _metrics.RowHeight, on: kind == shown, inset: ui.Sizes.Normal);
            Say(ui, Word(_text.Name("quick.kind", kind)), kind == shown ? Inks.Text : Inks.DimText, size: ui.Sizes.SmallerSize);
            if (EndControl(ui, id)) LaterShowKind(kind);
        }

        ui.Close();
    }

    /// <summary>The title of a kind, which shows all that is of it.</summary>
    private void DrawQuickTitle(Ui ui, QuickItem item)
    {
        var id = _text[item.Id];
        BeginRow(ui, id, height: _metrics.QuickRowHeight);
        Say(ui, item.Label, Inks.DimText, strong: true, size: ui.Sizes.SmallerSize);
        Fill(ui);
        Say(ui, Word("quick.showAll"), Inks.DisabledText, size: ui.Sizes.SmallerSize);
        if (EndControl(ui, id)) LaterShowKind(item.Note);
    }

    private void LaterShowKind(string kind) => Later(() => ShowQuickKind(kind));
}
