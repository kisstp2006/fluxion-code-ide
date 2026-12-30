// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Search;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>The list to pick from by typing: how it is moved in and drawn, and the lists of a few choices.</summary>
public sealed partial class Workbench
{
    private const string QuickField = "quick-open", QuickList = "quick-open-list";
    private QuickPick? _quick;
    private List<QuickItem> _quickItems = [];
    private int _quickIndex;
    /// <summary>Whether a person went to the selected row: it then stays selected when more is found.</summary>
    private bool _quickWasMoved;
    private string _quickText = string.Empty;

    /// <param name="Accept">What picking it does, or null for the title above others.</param>
    /// <param name="Note">What stands at the right: its keys, or where it is.</param>
    private sealed record QuickItem(string Id, string Icon, string Label, string Detail, Action? Accept, string Note = "", Action? Preview = null)
    {
        /// <summary>The color of its icon, where that is not a quiet one.</summary>
        public Color? Tint { get; init; }
        /// <summary>The lines of code that are shown below it, and which of them is meant.</summary>
        public string[] Lines { get; init; } = [];
        public int LineMeant { get; init; }
    }

    /// <summary>A list to pick from by typing. <paramref name="Find"/> gives what fits the text.</summary>
    private sealed record QuickPick(string Placeholder, Func<string, List<QuickItem>> Find, Action? Cancelled = null)
    {
        /// <summary>Whether it can be switched to other kinds of things.</summary>
        public bool HasKinds { get; init; }
        /// <summary>Whether letting go of Ctrl picks.</summary>
        public bool IsHeld { get; init; }
        /// <summary>How many lines of code are below each row.</summary>
        public int Lines { get; init; }
    }

    private float QuickRowHeight => _metrics.QuickRowHeight + (_quick?.Lines ?? 0) * _metrics.QuickLineHeight;
    private int QuickRows => Math.Max(1, (int)(_metrics.QuickRows * _metrics.QuickRowHeight / QuickRowHeight));

    private void OpenPick(QuickPick pick, string text = "", FieldFocus focus = FieldFocus.AtEnd)
    {
        CloseMenus();
        ClearLanguagePopup();
        ForgetLateSearches();
        _quick = pick;
        _quickText = text;
        FillField(QuickField, text, focus);
        _foundAtOnce = null;
        RefreshQuickItems(isNewText: true);
    }

    private void CloseQuickPick(bool accepted)
    {
        if (_quick is not { } pick) return;
        _quick = null;
        ForgetLateSearches();
        if (!accepted) pick.Cancelled?.Invoke();
        FocusEditor();
        _redrawRequested = true;
    }

    /// <summary>Finds again: for another text, or because more is known now.</summary>
    private void RefreshQuickItems(bool isNewText = false)
    {
        if (_quick is null) return;
        var selected = !isNewText && _quickWasMoved ? _quickItems.ElementAtOrDefault(_quickIndex)?.Id : null;
        _quickItems = _quick.Find(_quickText);
        var kept = selected is null ? -1 : _quickItems.FindIndex(item => item.Id == selected);
        (_quickWasMoved, _quickIndex) = (kept >= 0, kept >= 0 ? kept : Math.Max(0, _quickItems.FindIndex(static item => item.Accept is not null)));
        if (isNewText) _editor.Interface.ScrollTo(_text[QuickList], 0, 0);
        _redrawRequested = true;
    }

    private void MoveQuickSelection(int by)
    {
        if (_quickItems.Count == 0) return;
        var isStep = Math.Abs(by) == 1;
        var next = isStep ? (_quickIndex + by + _quickItems.Count) % _quickItems.Count : Math.Clamp(_quickIndex + by, 0, _quickItems.Count - 1);
        // Below each title there is something to pick.
        while (_quickItems[next].Accept is null) next = isStep ? (next + by + _quickItems.Count) % _quickItems.Count : next + 1;
        SelectQuickItem(next);
        _quickItems[next].Preview?.Invoke();
    }

    private void SelectQuickItem(int index)
    {
        (_quickIndex, _quickWasMoved) = (index, true);
        KeepInView(QuickList, index, QuickRowHeight, QuickRows);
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
        if (_quickItems.ElementAtOrDefault(_quickIndex)?.Accept is not { } accept) return;
        CloseQuickPick(accepted: true);
        accept();
    }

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
        }).Where(item => NameMatch.HasInOrder(item.Label, query)).ToList(), cancelled));
        if (all.Length > 0) SelectQuickItem(Math.Max(0, Array.FindIndex(all, choice => isChosen(choice))));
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

    // ---- What it looks like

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
        if (pick.HasKinds) DrawQuickKinds(ui);
        if (_quickItems.Count == 0)
        {
            ui.Open(new Declaration { Width = Sizing.Grow(), Padding = Padding.All(ui.Sizes.Wide) });
            Say(ui, Word(IsSearchingLate ? "search.running" : "quick.none"), Inks.DimText);
            ui.Close();
        }
        else
        {
            var height = QuickRowHeight;
            ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Fixed(Math.Min(_quickItems.Count, QuickRows) * height), Direction = Direction.TopToBottom });
            ui.VirtualList(_text[QuickList], (uint)_quickItems.Count, height, out var first, out var end);
            for (var index = (int)first; index < end; index++) DrawQuickItem(ui, index, height);
            ui.VirtualListEnd();
            ui.Close();
        }

        ui.Close();
    }

    private void DrawQuickItem(Ui ui, int index, float height)
    {
        var item = _quickItems[index];
        if (item.Accept is null)
        {
            DrawQuickTitle(ui, item);
            return;
        }

        var id = _text[item.Id];
        BeginRow(ui, id, index == _quickIndex, height);
        if (item.Lines.Length > 0) ui.Open(new Declaration { Width = Sizing.Grow(), Direction = Direction.TopToBottom });
        if (item.Lines.Length > 0) ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Fixed(_metrics.QuickRowHeight), Gap = ui.Sizes.Normal, AlignY = AlignY.CenterY });
        if (_icons.ContainsKey(item.Icon)) DrawIcon(ui, item.Icon, _metrics.ToolIcon, item.Tint ?? ui.Ink(Inks.DimText));
        else Space(ui, _metrics.ToolIcon);
        Say(ui, item.Label);
        SayFitting(ui, item.Detail, ui.Ink(Inks.DimText));
        if (item.Note.Length > 0) Say(ui, item.Note, Inks.DimText, size: ui.Sizes.SmallerSize);
        if (item.Lines.Length > 0)
        {
            ui.Close();
            DrawQuickLines(ui, item);
            ui.Close();
        }

        if (EndControl(ui, id)) LaterAccept(index);
    }

    private void DrawQuickLines(Ui ui, QuickItem item)
    {
        for (var line = 0; line < item.Lines.Length; line++)
        {
            ui.Open(new Declaration
            {
                Width = Sizing.Grow(), Height = Sizing.Fixed(_metrics.QuickLineHeight), Padding = new Padding { Left = (ushort)(_metrics.ToolIcon + ui.Sizes.Normal) }, AlignY = AlignY.CenterY,
            });
            SayFitting(ui, item.Lines[line], ui.Ink((byte)(line == item.LineMeant ? Inks.Text : Inks.DisabledText)), InterfaceFonts.CodeSlot);
            ui.Close();
        }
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
