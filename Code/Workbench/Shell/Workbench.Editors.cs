// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Workbench.Workspace;
using Fluxion.RendererCore.UI;
using Picture = Fluxion.RendererCore.UI.Image;

namespace Fluxion.Code.Workbench.Shell;

public sealed partial class Workbench
{
    private void DrawBanners(Ui ui, EditorSide side, DocumentTab file)
    {
        if (file.Document.IsReadOnly) DrawBanner(ui, side, Word("banner.readOnly"), null);
        else if (file.HasChangedOnDisk) DrawBanner(ui, side, _locale.Format("banner.changed", file.Name), file);
        else if (_lacksPackages && _build is null && (IsCSharp(file.Document) || HoldsPackages(file.Document.Path))) DrawBanner(ui, side, Word("banner.notRestored"), null, "build.restore");
    }

    private void DrawBreadcrumbs(Ui ui, EditorSide side, DocumentTab tab)
    {
        var isActive = side == _typed.Side;
        ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Fixed(_metrics.BreadcrumbHeight), Padding = Padding.Xy(ui.Sizes.Wide, 0), Gap = ui.Sizes.Tight, AlignY = AlignY.CenterY });
        ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Grow(), Gap = ui.Sizes.Tight, AlignY = AlignY.CenterY, Clip = new Clip { Horizontal = true, NoDragScroll = true } });
        for (var index = 0; index < tab.Crumbs.Length; index++)
        {
            if (index > 0) DrawIcon(ui, "chevronRight", ui.Sizes.SmallestSize - 2, ui.Ink(Inks.DisabledText));
            Say(ui, tab.Crumbs[index], isActive && index == tab.Crumbs.Length - 1 ? Inks.Text : Inks.DimText, size: ui.Sizes.SmallerSize);
        }

        ui.Close();
        if (tab.Language is { HasPreview: true }) CommandButton(ui, side.CrumbPlace, "markdown.preview", _metrics.BreadcrumbHeight, ui.Sizes.FontSize, showsState: true);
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

    /// <summary>What is in a side without files: what can be begun, and what was open before.</summary>
    private void DrawWelcome(Ui ui, EditorSide side)
    {
        var isWide = ui.BoxOf(IdOf(side, "editor-pane"), out var pane) && pane.Width / _scale >= _metrics.WelcomeWidth + 2 * ui.Sizes.Section;
        ui.ScrollArea("welcome-list"u8, new ScrollAreaOptions { Look = Look.Max, Padding = Padding.All(ui.Sizes.Section) });
        ui.Open(new Declaration { Width = Sizing.Grow(), AlignX = AlignX.CenterX });
        ui.Open(new Declaration { Width = Sizing.Grow() with { Max = _metrics.WelcomeWidth }, Direction = Direction.TopToBottom, Gap = (ushort)(2 * ui.Sizes.Section) });
        ui.Open(new Declaration { Width = Sizing.Grow(), Gap = ui.Sizes.Wide, AlignY = AlignY.CenterY });
        DrawLogo(ui, "welcome-picture", _metrics.WelcomePicture);
        Say(ui, Word("app.title"), strong: true, size: (ushort)(ui.Sizes.TitleSize * 3 / 2));
        ui.Close();
        ui.Open(new Declaration { Width = Sizing.Grow(), Gap = (ushort)(2 * ui.Sizes.Section), Direction = (byte)(isWide ? Direction.LeftToRight : Direction.TopToBottom) });
        DrawStarts(ui);
        if (_session.RecentWorkspaces.Length > 0) DrawRecent(ui);
        ui.Close();
        ui.Close();
        ui.Close();
        ui.Close();
    }

    private void DrawStarts(Ui ui)
    {
        BeginWelcomePart(ui, "welcome.start");
        foreach (var command in _layout.WelcomeCards)
        {
            var id = _text.Id("welcome", command);
            ui.Open(ui.Dress(new Declaration
            {
                Id = Str.Of(id), Width = Sizing.Grow(), Padding = Padding.All(ui.Sizes.Wide), Gap = ui.Sizes.Wide, AlignY = AlignY.CenterY, PreserveFocus = true,
            }, Look.Tile, Ui.StateOf(true, ui.IsPointerOver(id), ui.IsElementPressed(id), false, false)));
            DrawIcon(ui, _layout.Icons[command], _metrics.ActivityIcon, ui.Ink(Inks.Accent));
            ui.Open(new Declaration { Width = Sizing.Grow(), Direction = Direction.TopToBottom, Gap = ui.Sizes.Hair });
            Say(ui, Word(command), strong: true);
            SayWrapped(ui, Word($"welcome.{command}"));
            ui.Close();
            if (EndControl(ui, id)) LaterRun(command);
        }

        foreach (var command in _layout.Welcome)
        {
            var id = _text.Id("welcome", command);
            BeginRow(ui, id, height: _metrics.QuickRowHeight);
            DrawIcon(ui, _layout.Icons[command], Inks.DimText);
            SayFitting(ui, Word(command), ui.Ink(Inks.Text));
            Say(ui, KeysOf(command), Inks.DisabledText);
            if (EndControl(ui, id)) LaterRun(command);
        }

        ui.Close();
    }

    private void DrawRecent(Ui ui)
    {
        BeginWelcomePart(ui, "welcome.recent");
        foreach (var path in _session.RecentWorkspaces)
        {
            var id = _text.Id("welcome-recent", path);
            BeginRow(ui, id, height: _metrics.PackageRowHeight);
            DrawIcon(ui, IconOfWorkspace(path));
            ui.Open(new Declaration { Width = Sizing.Grow(), Direction = Direction.TopToBottom, Gap = ui.Sizes.Hair });
            SayFitting(ui, WorkspaceTree.NameOf(path), ui.Ink(Inks.Text), strong: true);
            SayFitting(ui, path, ui.Ink(Inks.DisabledText));
            ui.Close();
            if (EndControl(ui, id)) LaterOpenWorkspace(path);
        }

        ui.Close();
    }

    /// <summary>A part of the page with its heading. Close it.</summary>
    private void BeginWelcomePart(Ui ui, string heading)
    {
        ui.Open(new Declaration { Width = Sizing.Grow(), Direction = Direction.TopToBottom, Gap = ui.Sizes.Normal });
        Say(ui, Word(heading), strong: true, size: ui.Sizes.TitleSize);
    }
}
