// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Workbench.Workspace;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

public sealed partial class Workbench
{
    private const string ProblemsPanel = "problems", OutputPanel = "output";
    private string _panel = ProblemsPanel;
    private bool _panelShown = true;
    private float _panelHeight;

    private void ShowPanel(string panel, bool toggles = true)
    {
        if (panel == TerminalPanel)
        {
            ShowTerminal();
            return;
        }

        _panelShown = !toggles || !_panelShown || _panel != panel;
        _panel = panel;
    }

    private void DrawEditorsAndPanel(Ui ui)
    {
        ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Grow(), Direction = Direction.TopToBottom });
        DrawEditors(ui);
        if (_panelShown)
        {
            var most = _height - _metrics.ToolbarHeight - _metrics.StatusHeight - _metrics.EditorMinimumHeight - _metrics.TabHeight;
            DrawSplitter(ui, "panel-splitter", ref _panelHeight, _metrics.PanelMinimumHeight, most, vertical: true, grows: -1);
            DrawPanel(ui);
        }

        ui.Close();
    }

    private void DrawEditors(Ui ui)
    {
        ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Grow(), Direction = Direction.TopToBottom });
        var hasTabs = _tabs.Count > 0 || _settingsOpen;
        if (hasTabs) DrawTabs(ui);
        var radius = _metrics.PanelRadius;
        ui.Open(new Declaration
        {
            Id = Str.Of("editor-pane"u8), Width = Sizing.Grow(), Height = Sizing.Grow(), Direction = Direction.TopToBottom,
            BackgroundColor = ui.Ink(Inks.Panel),
            CornerRadius = new Corners { TopLeft = hasTabs ? 0 : radius, TopRight = radius, BottomLeft = radius, BottomRight = radius },
        });
        if (_settingsShown) DrawSettings(ui);
        else if (ActiveTab is { } tab) DrawEditor(ui, tab);
        else DrawWelcome(ui);
        ui.Close();
        ui.Close();
    }

    private void DrawTabs(Ui ui)
    {
        ui.Open(new Declaration
        {
            Id = _text.Of("document-tabs"), Width = Sizing.Grow(), Height = Sizing.Fixed(_metrics.TabHeight),
            Clip = new Clip { Horizontal = true, ScrollX = true, NoDragScroll = true },
        });
        foreach (var tab in _tabs) DrawTab(ui, tab);
        if (_settingsOpen) DrawSettingsTab(ui);
        ui.Close();
    }

    private void DrawTab(Ui ui, DocumentTab tab)
    {
        var isActive = !_settingsShown && tab == ActiveTab;
        var (icon, color) = FileIcon(ui, tab.Name);
        BeginTab(ui, tab.Id, isActive);
        DrawIcon(ui, icon, _metrics.ToolIcon, color);
        SayFitting(ui, tab.Name, ui.Ink((byte)(isActive ? Inks.Text : Inks.DimText)));
        // The mark of unsaved text gives way to the cross under the pointer.
        var isModified = tab.Document.IsModified && !ui.IsPointerWithin(tab.Id);
        if (IconButton(ui, tab.CloseId, isModified ? "dot" : "close", Word(isModified ? "tab.unsaved" : "tab.close"), side: ui.Sizes.TreeRow - ui.Sizes.Tight,
                iconSize: ui.Sizes.SmallerSize)) LaterClose(tab);
        else if (EndTab(ui)) LaterActivate(tab);
        ui.Close();
    }

    private void DrawSettingsTab(Ui ui)
    {
        BeginTab(ui, _text["settings-tab"], _settingsShown);
        DrawIcon(ui, "settings");
        SayFitting(ui, Word("settings.title"), ui.Ink((byte)(_settingsShown ? Inks.Text : Inks.DimText)));
        if (IconButton(ui, _text["settings-close"], "close", Word("tab.close"), side: ui.Sizes.TreeRow - ui.Sizes.Tight, iconSize: ui.Sizes.SmallerSize))
            Later(() => _settingsOpen = _settingsShown = false);
        else if (EndTab(ui)) Later(() => _settingsShown = true);
        ui.Close();
    }

    /// <summary>A tab that is one surface with the pane below it while it is the open one.</summary>
    private void BeginTab(Ui ui, byte[] id, bool isActive)
    {
        var radius = _metrics.TabRadius;
        ui.Open(new Declaration
        {
            Id = Str.Of(id), Width = Sizing.Fit(_metrics.TabMinimumWidth, _metrics.TabMaximumWidth), Height = Sizing.Grow(),
            Padding = new Padding { Left = ui.Sizes.Loose, Right = ui.Sizes.Tight }, Gap = ui.Sizes.Normal, AlignY = AlignY.CenterY, PreserveFocus = true,
            BackgroundColor = isActive ? ui.Ink(Inks.Panel) : ui.IsPointerWithin(id) ? ui.Ink(Inks.Hover) with { A = Lit } : default,
            CornerRadius = new Corners { TopLeft = radius, TopRight = radius },
        });
        if (!isActive) return;
        var line = new Floating { Anchor = new Anchor { ElementX = AlignX.CenterX, ParentX = AlignX.CenterX } };
        ui.Empty(TabLine(ui, ref line));
    }

    private unsafe Declaration TabLine(Ui ui, ref Floating line) => new()
    {
        Width = Sizing.Percent(0.5f), Height = Sizing.Fixed(_metrics.AccentLine), BackgroundColor = ui.Ink(Inks.Accent), CornerRadius = Corners.All(1),
        Floating = (Floating*)System.Runtime.CompilerServices.Unsafe.AsPointer(ref line), Passthrough = true,
    };

    private static bool EndTab(Ui ui) => ui.JustReleased();

    private void DrawEditor(Ui ui, DocumentTab tab)
    {
        if (_settings.IsOn("appearance.breadcrumbs")) DrawBreadcrumbs(ui, tab);
        if (tab.Document.IsReadOnly) DrawBanner(ui, Word("banner.readOnly"), null);
        else if (tab.HasChangedOnDisk) DrawBanner(ui, _locale.Format("banner.changed", tab.Name), tab);
        ui.Open(new Declaration
        {
            Id = Str.Of("code-area"u8), Width = Sizing.Grow(), Height = Sizing.Grow(), Padding = new Padding { Bottom = ui.Sizes.Tight, Right = ui.Sizes.Hair },
        });
        _editor.Draw(_editor.Code);
        DrawFind(ui);
        ui.Close();
    }

    private void DrawBreadcrumbs(Ui ui, DocumentTab tab)
    {
        ui.Open(new Declaration
        {
            Width = Sizing.Grow(), Height = Sizing.Fixed(_metrics.BreadcrumbHeight), Padding = Padding.Xy(ui.Sizes.Wide, 0), Gap = ui.Sizes.Tight,
            AlignY = AlignY.CenterY, Clip = new Clip { Horizontal = true, NoDragScroll = true },
        });
        for (var index = 0; index < tab.Crumbs.Length; index++)
        {
            if (index > 0) DrawIcon(ui, "chevronRight", ui.Sizes.SmallestSize - 2, ui.Ink(Inks.DisabledText));
            Say(ui, tab.Crumbs[index], index == tab.Crumbs.Length - 1 ? Inks.Text : Inks.DimText, size: ui.Sizes.SmallerSize);
        }

        ui.Close();
    }

    /// <summary>Something to know about the open file, with what can be done about it.</summary>
    private void DrawBanner(Ui ui, string message, DocumentTab? changed)
    {
        ui.Open(new Declaration
        {
            Width = Sizing.Grow(), Padding = Padding.Xy(ui.Sizes.Wide, ui.Sizes.Tight), Gap = ui.Sizes.Normal, AlignY = AlignY.CenterY,
            BackgroundColor = ui.Ink(Inks.Warning) with { A = 0.12f },
        });
        DrawIcon(ui, "info", changed is null ? Inks.DimText : Inks.Warning);
        SayFitting(ui, message, ui.Ink(Inks.Text));
        if (changed is not null)
        {
            if (ui.Button("banner-reload"u8, _text[Word("banner.reload")])) LaterReload(changed);
            if (ui.Button("banner-keep"u8, _text[Word("banner.keep")])) LaterKeep(changed);
        }

        ui.Close();
    }

    /// <summary>Words that stand as far in as the rows below them.</summary>
    private void SayInset(Ui ui, string word, int ink, ushort size = 0)
    {
        ui.Open(new Declaration { Padding = Padding.Xy(ui.Sizes.Loose, 0) });
        Say(ui, Word(word), ink, strong: size > 0, size: size);
        ui.Close();
    }

    private void LaterReload(DocumentTab tab) => Later(() => Reload(tab));
    private void LaterKeep(DocumentTab tab) => Later(() => KeepMine(tab));

    private void DrawWelcome(Ui ui)
    {
        ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Grow(), AlignX = AlignX.CenterX, AlignY = AlignY.CenterY });
        ui.Open(new Declaration { Width = Sizing.Fixed(_metrics.WelcomeWidth), Direction = Direction.TopToBottom, Gap = ui.Sizes.Hair });
        SayInset(ui, "welcome.title", Inks.Text, (ushort)(ui.Sizes.TitleSize * 3 / 2));
        SayInset(ui, "welcome.hint", Inks.DimText);
        ui.Empty(new Declaration { Height = Sizing.Fixed(ui.Sizes.Wide) });
        foreach (var item in _layout.Welcome)
        {
            var id = _text.Id("welcome", item);
            BeginRow(ui, id, height: _metrics.QuickRowHeight);
            DrawIcon(ui, _layout.Icons[item], Inks.Accent);
            SayFitting(ui, Word(item), ui.Ink(Inks.Text));
            Say(ui, KeysOf(item), Inks.DisabledText);
            if (EndControl(ui, id)) LaterRun(item);
        }

        if (_session.RecentWorkspaces.Length > 0)
        {
            ui.Empty(new Declaration { Height = Sizing.Fixed(ui.Sizes.Wide) });
            SayInset(ui, "welcome.recent", Inks.DimText);
        }

        foreach (var path in _session.RecentWorkspaces)
        {
            var id = _text.Id("welcome-recent", path);
            BeginRow(ui, id, height: _metrics.QuickRowHeight);
            DrawIcon(ui, "folder");
            Say(ui, WorkspaceTree.NameOf(path));
            SayFitting(ui, path, ui.Ink(Inks.DisabledText));
            if (EndControl(ui, id)) LaterOpenWorkspace(path);
        }

        ui.Close();
        ui.Close();
    }
}
