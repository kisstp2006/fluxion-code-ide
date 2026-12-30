// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Globalization;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Workbench.Commands;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Code.Workbench.Workspace;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

public sealed partial class Workbench
{
    private const string QuickField = "quick-open", QuickList = "quick-open-list";
    private const int MostQuickFiles = 200;
    private QuickPick? _quick;
    private List<QuickItem> _quickItems = [];
    private int _quickIndex;
    private string _quickText = string.Empty;
    private WorkspaceFileList _files = WorkspaceFileList.Empty;
    private bool _filesAreFresh;
    private bool _filesAreRead;

    private sealed record QuickItem(string Id, string Icon, string Label, string Detail, Action Accept, string Keys = "", Action? Preview = null);

    /// <summary>A list to pick from by typing. <paramref name="Find"/> gives what fits the text.</summary>
    private sealed record QuickPick(string Placeholder, Func<string, List<QuickItem>> Find, Action? Cancelled = null);

    /// <summary>Opens the picker of files, or of what the prefix stands for.</summary>
    private void OpenQuickPick(string prefix)
    {
        RefreshFiles();
        OpenPick(new QuickPick("quick.files", FindByPrefix), prefix);
    }

    private void OpenPick(QuickPick pick, string text = "")
    {
        CloseMenus();
        ClearLanguagePopup();
        _quick = pick;
        _quickText = text;
        FillField(QuickField, text, FieldFocus.AtEnd);
        RefreshQuickItems();
    }

    private void CloseQuickPick(bool accepted)
    {
        if (_quick is not { } pick) return;
        _quick = null;
        if (!accepted) pick.Cancelled?.Invoke();
        FocusEditor();
        _redrawRequested = true;
    }

    private void RefreshQuickItems()
    {
        if (_quick is null) return;
        _quickItems = _quick.Find(_quickText);
        _quickIndex = 0;
        _redrawRequested = true;
    }

    private void MoveQuickSelection(int by)
    {
        if (_quickItems.Count == 0) return;
        _quickIndex = Math.Abs(by) == 1 ? (_quickIndex + by + _quickItems.Count) % _quickItems.Count : Math.Clamp(_quickIndex + by, 0, _quickItems.Count - 1);
        KeepInView(QuickList, _quickIndex, _metrics.QuickRowHeight, _metrics.QuickRows);
        _quickItems[_quickIndex].Preview?.Invoke();
        _redrawRequested = true;
    }

    /// <summary>Scrolls a list no further than its selected row needs.</summary>
    private void KeepInView(string list, int row, float height, int rows)
    {
        var ui = _editor.Interface;
        if (!ui.ScrollOf(_text[list], out var scroll)) return;
        var top = Math.Abs(scroll.Position.Y) / _scale / height;
        if (row < top) ui.ScrollTo(_text[list], 0, row * height * _scale);
        else if (row + 1 > top + rows) ui.ScrollTo(_text[list], 0, (row + 1 - rows) * height * _scale);
    }

    private void AcceptQuickItem()
    {
        if (_quickIndex >= _quickItems.Count) return;
        var item = _quickItems[_quickIndex];
        CloseQuickPick(accepted: true);
        item.Accept();
    }

    private List<QuickItem> FindByPrefix(string text)
    {
        var kind = text.Length > 0 ? _layout.QuickPrefixes.GetValueOrDefault(text[..1]) : null;
        var query = kind is null ? text.Trim() : text[1..].Trim();
        return kind switch
        {
            "commands" => FindCommands(query),
            "lines" => FindLine(query),
            "symbols" => FindSymbols(query),
            _ => FindFiles(query),
        };
    }

    private List<QuickItem> FindFiles(string query)
    {
        var root = _tree?.Root.Path ?? string.Empty;
        var active = ActiveTab;
        IEnumerable<string> paths = query.Length == 0
            ? _tabs.Where(tab => tab != active && !tab.Document.IsReadOnly).Select(tab => tab.Document.Path)
            : WorkspaceFiles.Rank(root, _files.Paths, query, MostQuickFiles, _nesting.IsCompanion);
        return paths.Select(path =>
        {
            var folder = Path.GetDirectoryName(path)!;
            var shown = root.Length > 0 && IsWithin(folder, root) ? Path.GetRelativePath(root, folder) : folder;
            return new QuickItem($"quick-open-result:{path}", _data.IconOf(Path.GetFileName(path)).Icon, Path.GetFileName(path),
                shown == "." ? string.Empty : shown, () => RequestDocumentOpen(path));
        }).ToList();
    }

    private List<QuickItem> FindCommands(string query) => _commands.All
        .Where(command => command.Id != "view.palette" && TitleOf(command.Id) is not null && command.IsEnabled)
        .Select(command => new QuickItem($"command:{command.Id}", _layout.Icons.GetValueOrDefault(command.Id, "palette"), TitleOf(command.Id)!, string.Empty,
            () => _commands.TryRun(command.Id), KeysOf(command.Id)))
        .Where(item => Fits(item.Label, query))
        .OrderBy(item => RankOf(item.Label, query)).ThenBy(item => item.Label, StringComparer.CurrentCultureIgnoreCase).ToList();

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

    private List<QuickItem> FindSymbols(string query) => _outline.Where(symbol => Fits(symbol.Name, query))
        .OrderBy(symbol => query.Length == 0 ? 0 : RankOf(symbol.Name, query))
        .Select((symbol, index) => new QuickItem($"symbol:{index}", "code", symbol.Name, symbol.Kind, () => NavigateTo(symbol.Location))).ToList();

    /// <summary>A pick from a few choices, shown as they are.</summary>
    private void PickFrom<T>(string placeholder, IEnumerable<T> choices, Func<T, (string Label, string Detail)> describe, Func<T, bool> isChosen,
        Action<T> accept, Action<T>? preview = null, Action? cancelled = null)
    {
        var all = choices.ToArray();
        OpenPick(new QuickPick(placeholder, query => all.Select((choice, index) =>
        {
            var (label, detail) = describe(choice);
            return new QuickItem($"choice:{index}", isChosen(choice) ? "check" : "blank", label, detail, () => accept(choice),
                Preview: preview is null ? null : () => preview(choice));
        }).Where(item => Fits(item.Label, query)).ToList(), cancelled));
        _quickIndex = Math.Max(0, Array.FindIndex(all, choice => isChosen(choice)));
        KeepInView(QuickList, _quickIndex, _metrics.QuickRowHeight, _metrics.QuickRows);
    }

    private void PickTheme() => PickFrom("quick.themes", _data.Themes.Values, theme => (theme.Name, string.Empty), theme => theme.Id == _theme.Id,
        theme => _settings.Set("appearance.theme", theme.Id), theme => ShowTheme(WorkbenchData.Chosen(theme, _settings)), () => ShowTheme(_theme));

    private void PickLocale() => PickFrom("quick.locales", _data.Locales, pair => (pair.Value.Name, pair.Key), pair => pair.Value == _locale,
        pair => _settings.Set("appearance.language", pair.Key));

    private void PickFramework() => PickFrom<string?>("quick.frameworks", [null, .. _frameworks],
        name => (name ?? Word("build.anyFramework"), string.Empty), name => name == _framework, name =>
        {
            _framework = name;
            ReloadLanguage();
        });

    private void PickStartupProject()
    {
        // Each launch profile of a project is a choice of its own.
        var starts = _projects.Where(static project => project.Runnable)
            .SelectMany(project => _launchProfiles.GetValueOrDefault(project.Path) is { } names ? names.Select(name => (Project: project, Profile: (string?)name)) : [(project, null)]).ToArray();
        if (starts.Length == 0) Notify(Tones.Warning, "build.noRunnable");
        else PickFrom("quick.startup", starts, start => (NameOfStart(_locale, (start.Project.Name, ToldProfile(start.Project, start.Profile))), start.Project.Framework),
            start => start.Project == StartupProject && start.Profile == ProfileOf(start.Project), start => SetStartup(start.Project, start.Profile));
    }

    private static bool Fits(string label, string query) => WorkspaceFiles.HasInOrder(label, query);

    private static int RankOf(string label, string query) => label.StartsWith(query, StringComparison.CurrentCultureIgnoreCase) ? 0
        : label.Contains(query, StringComparison.CurrentCultureIgnoreCase) ? 1 : 2;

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

    private void DrawQuickPick(Ui ui)
    {
        if (_quick is not { } pick) return;
        var id = _text["quick-pick"];
        if (IsDismissed(ui, id, null)) Later(() => CloseQuickPick(accepted: false));
        var floating = new Floating
        {
            Attach = Attach.Root, ZIndex = Layer.ContextMenu, KeepOnScreen = true, Offset = new System.Numerics.Vector2(0, _metrics.TitleHeight),
            Anchor = new Anchor { ElementX = AlignX.CenterX, ParentX = AlignX.CenterX },
        };
        BeginFloating(ui, id, ref floating, Math.Min(_metrics.QuickWidth, _width - _metrics.Gap * 2));
        ui.SearchField(_text[QuickField], _text[Word(pick.Placeholder)], 0);
        if (_quickItems.Count == 0)
        {
            ui.Open(new Declaration { Width = Sizing.Grow(), Padding = Padding.All(ui.Sizes.Wide) });
            Say(ui, Word("quick.none"), Inks.DimText);
            ui.Close();
        }
        else
        {
            var rows = Math.Min(_quickItems.Count, _metrics.QuickRows);
            ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Fixed(rows * _metrics.QuickRowHeight), Direction = Direction.TopToBottom });
            ui.VirtualList(_text[QuickList], (uint)_quickItems.Count, _metrics.QuickRowHeight, out var first, out var end);
            for (var index = (int)first; index < end; index++) DrawQuickItem(ui, index);
            ui.VirtualListEnd();
            ui.Close();
        }

        ui.Close();
    }

    private void DrawQuickItem(Ui ui, int index)
    {
        var item = _quickItems[index];
        var id = _text[item.Id];
        BeginRow(ui, id, index == _quickIndex, _metrics.QuickRowHeight);
        if (_icons.ContainsKey(item.Icon)) DrawIcon(ui, item.Icon);
        else Space(ui, _metrics.ToolIcon);
        Say(ui, item.Label);
        SayFitting(ui, item.Detail, ui.Ink(Inks.DimText));
        if (item.Keys.Length > 0) Say(ui, item.Keys, Inks.DimText, size: ui.Sizes.SmallerSize);
        if (EndControl(ui, id)) LaterAccept(index);
    }

    private void LaterAccept(int index) => Later(() =>
    {
        _quickIndex = index;
        AcceptQuickItem();
    });

    private static void BeginFloating(Ui ui, byte[] id, ref Floating floating, float width) => BeginFloating(ui, id, ref floating, Sizing.Fixed(width));

    private static unsafe void BeginFloating(Ui ui, byte[] id, ref Floating floating, Sizing width)
    {
        fixed (Floating* place = &floating)
            ui.Open(ui.Dress(new Declaration
            {
                Id = Str.Of(id), Width = width, Direction = Direction.TopToBottom, Padding = Padding.All(ui.Sizes.Normal), Gap = ui.Sizes.Normal,
                Floating = place, Capture = true, PreserveFocus = true,
            }, Look.Popup, State.Normal));
    }
}
