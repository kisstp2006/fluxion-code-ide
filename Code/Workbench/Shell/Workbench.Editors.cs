// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Workbench.Workspace;
using Fluxion.RendererCore.UI;
using Picture = Fluxion.RendererCore.UI.Image;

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

        _panelShown = LeaveZen() || !toggles || !_panelShown || _panel != panel;
        _panel = panel;
    }

    private void DrawEditorsAndPanel(Ui ui)
    {
        ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Grow(), Direction = Direction.TopToBottom });
        DrawSides(ui);
        if (_panelShown)
        {
            var most = _height - _metrics.ToolbarHeight - _metrics.StatusHeight - _metrics.EditorMinimumHeight - _metrics.TabHeight;
            DrawSplitter(ui, "panel-splitter", ref _panelHeight, _metrics.PanelMinimumHeight, most, vertical: true, grows: -1);
            DrawPanel(ui);
        }

        ui.Close();
    }

    private void DrawBanners(Ui ui, EditorSide side, DocumentTab file)
    {
        if (file.Document.IsReadOnly) DrawBanner(ui, side, Word("banner.readOnly"), null);
        else if (file.HasChangedOnDisk) DrawBanner(ui, side, _locale.Format("banner.changed", file.Name), file);
        else if (_lacksPackages && _build is null && (IsCSharp(file.Document) || HoldsPackages(file.Document.Path))) DrawBanner(ui, side, Word("banner.notRestored"), null, "build.restore");
    }

    private void DrawBreadcrumbs(Ui ui, DocumentTab tab, bool isActive)
    {
        ui.Open(new Declaration
        {
            Width = Sizing.Grow(), Height = Sizing.Fixed(_metrics.BreadcrumbHeight), Padding = Padding.Xy(ui.Sizes.Wide, 0), Gap = ui.Sizes.Tight,
            AlignY = AlignY.CenterY, Clip = new Clip { Horizontal = true, NoDragScroll = true },
        });
        for (var index = 0; index < tab.Crumbs.Length; index++)
        {
            if (index > 0) DrawIcon(ui, "chevronRight", ui.Sizes.SmallestSize - 2, ui.Ink(Inks.DisabledText));
            Say(ui, tab.Crumbs[index], isActive && index == tab.Crumbs.Length - 1 ? Inks.Text : Inks.DimText, size: ui.Sizes.SmallerSize);
        }

        ui.Close();
    }

    /// <summary>Something to know about the open file, with what can be done about it.</summary>
    /// <param name="command">What helps, or null.</param>
    private void DrawBanner(Ui ui, EditorSide side, string message, DocumentTab? changed, string? command = null)
    {
        ui.Open(new Declaration
        {
            Width = Sizing.Grow(), Padding = Padding.Xy(ui.Sizes.Wide, ui.Sizes.Tight), Gap = ui.Sizes.Normal, AlignY = AlignY.CenterY,
            BackgroundColor = ui.Ink(Inks.Warning) with { A = 0.12f },
        });
        DrawIcon(ui, "info", changed is null && command is null ? Inks.DimText : Inks.Warning);
        SayFitting(ui, message, ui.Ink(Inks.Text));
        if (changed is not null)
        {
            if (ui.Button(IdOf(side, "banner-reload"), _text[Word("banner.reload")])) LaterReload(changed);
            if (ui.Button(IdOf(side, "banner-keep"), _text[Word("banner.keep")])) LaterKeep(changed);
        }

        if (command is not null && ui.Button(IdOf(side, "banner-help"), _text[Word(command)])) LaterRun(command);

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

    /// <summary>The number of the picture beside the program's name, or null until it is read.</summary>
    private uint? _logo;
    private bool _readsLogo;

    private unsafe void DrawLogo(Ui ui, string id, float size)
    {
        var side = Sizing.Fixed(size);
        if (_logo is { } picture)
        {
            var image = new Picture { Texture = picture };
            ui.Empty(new Declaration { Id = _text.Of(id), Width = side, Height = side, Image = &image });
            return;
        }

        // Its place is kept, so that nothing moves when it comes.
        ui.Empty(new Declaration { Width = side, Height = side });
        if (_readsLogo) return;
        _readsLogo = true;
        InBackground(() => Fluxion.Image.Image.DecodeFile(_data.Picture(_layout.Logo)), read => _logo = _main.View.AddPicture(read.Pixels, read.Width, read.Height));
    }

    private void DrawWelcome(Ui ui)
    {
        ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Grow(), AlignX = AlignX.CenterX, AlignY = AlignY.CenterY });
        ui.Open(new Declaration { Width = Sizing.Fixed(_metrics.WelcomeWidth), Direction = Direction.TopToBottom, Gap = ui.Sizes.Hair });
        ui.Open(new Declaration { Width = Sizing.Grow(), Padding = Padding.Xy(ui.Sizes.Normal, 0), Gap = ui.Sizes.Tight, AlignY = AlignY.CenterY });
        DrawLogo(ui, "welcome-picture", _metrics.WelcomePicture);
        ui.Open(new Declaration { Width = Sizing.Grow(), Direction = Direction.TopToBottom, Gap = ui.Sizes.Hair });
        SayInset(ui, "welcome.title", Inks.Text, (ushort)(ui.Sizes.TitleSize * 3 / 2));
        SayInset(ui, "welcome.hint", Inks.DimText);
        ui.Close();
        ui.Close();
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
            DrawIcon(ui, IconOfWorkspace(path));
            Say(ui, WorkspaceTree.NameOf(path));
            SayFitting(ui, path, ui.Ink(Inks.DisabledText));
            if (EndControl(ui, id)) LaterOpenWorkspace(path);
        }

        ui.Close();
        ui.Close();
    }
}
