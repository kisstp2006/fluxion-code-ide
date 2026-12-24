// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Runtime.InteropServices;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>The page that tells the version, what it runs on, and whose work the program is made with.</summary>
public sealed partial class Workbench
{
    private const string AboutPage = "about";
    private Page? _aboutPage;
    private CreditView? _credit;
    private string[]? _systemLines;
    private readonly Label<ProgramVersion> _versionLabel = new();

    /// <summary>The one whose license is shown.</summary>
    /// <param name="Use">The word for what it is there for.</param>
    private sealed record CreditView(Credit Credit, string Use, string License, string Files);

    private void ShowAbout()
    {
        _aboutPage ??= new Page(AboutPage, "info", AboutPage, _settings) { Body = DrawAbout };
        if (_credit is null) LookAtCredit(_data.Credits.Program);
        ShowPage(_aboutPage);
    }

    private void LookAtCredit(Credit credit) => _credit = new CreditView(credit, $"about.{credit.Id}", _data.LicenseText(credit), string.Join(", ", credit.Files ?? []));
    private void LaterLookAtCredit(Credit credit) => Later(() => LookAtCredit(credit));

    /// <summary>What the program runs on, a line each: what is asked first of who tells of an error.</summary>
    private string[] SystemLines => _systemLines ??= [$".NET {Environment.Version}", RuntimeInformation.OSDescription, $"{_main.Graphics.Device.Info.Renderer}, {_main.Graphics.Device.Info.Name}"];

    /// <summary>In English whatever the language is: it is for who mends the program.</summary>
    private void CopyVersion()
    {
        var (number, commit) = ProgramVersion.Current;
        Copy(string.Join(Environment.NewLine, [$"{_data.Credits.Program.Name} {number}{(commit is null ? string.Empty : $" ({commit})")}", .. SystemLines]));
        Notify(Tones.Good, "about.copied");
    }

    // ---- What it looks like

    private void DrawAbout(Ui ui)
    {
        ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Grow(), Direction = Direction.TopToBottom, Padding = Padding.All(ui.Sizes.Section), Gap = ui.Sizes.Section });
        DrawProgram(ui);
        ui.Separator();
        ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Grow(), Gap = ui.Sizes.Section });
        DrawCredits(ui, _data.Credits);
        ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Grow(), Direction = Direction.TopToBottom });
        if (_credit is { } shown) DrawCredit(ui, shown);
        ui.Close();
        ui.Close();
        ui.Close();
    }

    private void DrawProgram(Ui ui)
    {
        ui.Open(new Declaration { Width = Sizing.Grow(), Gap = ui.Sizes.Section, AlignY = AlignY.CenterY });
        DrawLogo(ui, "about-logo", _metrics.AboutPicture);
        ui.Open(new Declaration { Width = Sizing.Grow(), Direction = Direction.TopToBottom, Gap = ui.Sizes.Hair });
        Say(ui, Word("app.title"), strong: true, size: (ushort)(ui.Sizes.TitleSize * 3 / 2));
        SayFitting(ui, _versionLabel.Of(ProgramVersion.Current, _locale, static (locale, version) => version.Commit is { } commit ? locale.Format("about.commit", version.Number, commit) : locale.Format("about.version", version.Number)), ui.Ink(Inks.Text));
        foreach (var line in SystemLines) SayFitting(ui, line, ui.Ink(Inks.DimText));
        ui.Close();
        if (ui.Button("about-copy"u8, _text[Word("about.copy")], new ButtonOptions { Icon = IconOf("copy") })) Later(CopyVersion);
        if (ui.Button("about-source"u8, _text[Word("about.source")], new ButtonOptions { Icon = IconOf("reveal") })) LaterBrowseTo(_data.Credits.Program.Link);
        ui.Close();
    }

    private void DrawCredits(Ui ui, CreditList credits)
    {
        ui.Open(new Declaration { Width = Sizing.Fixed(_metrics.CreditListWidth), Height = Sizing.Grow(), Direction = Direction.TopToBottom });
        ui.ScrollArea("credit-list"u8, new ScrollAreaOptions { Look = Look.Max, Gap = ui.Sizes.Hair, Padding = new Padding { Right = ui.Sizes.Section } });
        DrawCreditRow(ui, credits.Program);
        DrawCreditHead(ui, "about.madeWith");
        var isTold = false;
        foreach (var part in credits.Parts)
        {
            if (part.IsPublicDomain && !isTold)
            {
                DrawCreditHead(ui, "about.publicDomain");
                isTold = true;
            }

            DrawCreditRow(ui, part);
        }

        ui.Close();
        ui.Close();
    }

    private void DrawCreditHead(Ui ui, string word)
    {
        ui.Empty(new Declaration { Height = Sizing.Fixed(ui.Sizes.Normal) });
        SayInset(ui, word, Inks.DimText);
    }

    private void DrawCreditRow(Ui ui, Credit credit)
    {
        var id = _text.Id("credit", credit.Id);
        BeginRow(ui, id, _credit?.Credit == credit, _metrics.QuickRowHeight, ui.Sizes.Loose);
        SayFitting(ui, credit.Name, ui.Ink(Inks.Text));
        Say(ui, credit.License, Inks.DisabledText);
        if (EndControl(ui, id)) LaterLookAtCredit(credit);
    }

    private void DrawCredit(Ui ui, CreditView view)
    {
        var credit = view.Credit;
        // Each has a place of its own, so that every license is read from its start.
        ui.ScrollArea(_text.Id("credit-license", credit.Id), new ScrollAreaOptions { Look = Look.Max, Gap = ui.Sizes.Normal, Padding = Padding.Xy(ui.Sizes.Loose, 0) });
        ui.Text(_text[credit.Name], new TextStyle { Color = ui.Ink(Inks.Text), FontSize = ui.Sizes.TitleSize, Font = ui.Sizes.StrongFont, Wrap = WrapMode.Words });
        SayWrapped(ui, Word(view.Use), Inks.Text);
        DrawFact(ui, "about.author", credit.Author);
        DrawFact(ui, "about.license", credit.License);
        if (view.Files.Length > 0) DrawFact(ui, "about.files", view.Files);
        ui.Open(new Declaration { Width = Sizing.Grow() });
        DrawLink(ui, "credit-website", credit.Link, credit.Link);
        ui.Close();
        ui.Separator();
        ui.Text(_text[view.License], new TextStyle { Color = ui.Ink(Inks.DimText), FontSize = ui.Sizes.SmallSize, Font = InterfaceFonts.CodeSlot, Wrap = WrapMode.Words });
        ui.Close();
    }

    private void DrawFact(Ui ui, string word, string text)
    {
        ui.Open(new Declaration { Width = Sizing.Grow(), Gap = ui.Sizes.Normal });
        ui.Open(new Declaration { Width = Sizing.Fixed(_metrics.FactWidth) });
        Say(ui, Word(word), Inks.DimText);
        ui.Close();
        SayWrapped(ui, text, Inks.Text);
        ui.Close();
    }
}
