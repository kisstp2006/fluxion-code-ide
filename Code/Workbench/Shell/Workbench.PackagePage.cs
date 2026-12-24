// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Workbench.Workspace;
using Fluxion.Platform;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>What the page of packages looks like: the list on one side, and on the other the package that is looked at with all that can be done with it.</summary>
public sealed partial class Workbench
{
    private const string PackageList = "package-list";

    private void DrawPackages(Ui ui)
    {
        if (_packages is not { } view) return;
        ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Grow(), Direction = Direction.TopToBottom, Padding = Padding.All(ui.Sizes.Loose), Gap = ui.Sizes.Normal });
        DrawPackageTabs(ui, view);
        if (view.Tab == SourcesTab) DrawSources(ui, view);
        else
        {
            DrawPackageSearch(ui, view);
            foreach (var failure in view.Failures) DrawFailure(ui, failure);
            ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Grow(), Gap = ui.Sizes.Section });
            DrawPackageRows(ui, view);
            ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Grow(), Direction = Direction.TopToBottom });
            ui.ScrollArea("package-details"u8, new ScrollAreaOptions { Look = Look.Max, Gap = ui.Sizes.Normal, Padding = Padding.Xy(ui.Sizes.Loose, 0) });
            if (view.Name is { } name) DrawPackage(ui, view, name);
            else if (view.Plan is { } plan) DrawPlan(ui, view, plan);
            else SayWrapped(ui, Word("packages.pick"));
            ui.Close();
            if (view.Plan is not null) DrawPackageAnswer(ui, view);
            ui.Close();
            ui.Close();
        }

        ui.Close();
    }

    private void DrawPackageTabs(Ui ui, PackageView view)
    {
        ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Fixed(_metrics.HeaderHeight), Gap = ui.Sizes.Tight, AlignY = AlignY.CenterY });
        foreach (var tab in PackageTabs)
        {
            var id = _text.Id("packages", tab);
            BeginControl(ui, id, Sizing.Fit(), ui.Sizes.FieldHeight, view.Tab == tab, inset: ui.Sizes.Loose);
            Say(ui, Word($"packages.{tab}"), view.Tab == tab ? Inks.Text : Inks.DimText);
            var count = tab == UpdatesTab ? view.Newer : tab == SeveralTab ? view.Different.Count : 0;
            if (count > 0) ui.Badge(_text[NumberText(count)], accent: false);
            if (EndControl(ui, id)) LaterShowTab(tab);
        }

        Fill(ui);
        if (view.IsAsking || view.Page.IsBusy) ui.Spinner(_metrics.ToolIcon, ui.Ink(Inks.Accent));
        ui.Close();
    }

    private void DrawPackageSearch(Ui ui, PackageView view)
    {
        ui.Open(new Declaration { Width = Sizing.Grow(), Gap = ui.Sizes.Normal, AlignY = AlignY.CenterY });
        ui.SearchField(_text[view.Page.Search], _text[Word("packages.search")], 0);
        var previews = view.HasPreviews;
        if (ui.Checkbox("packages-previews"u8, ref previews, _text[Word("packages.previews")])) LaterSet(view.Page, PreviewRow, previews);
        if (view.Tab == UpdatesTab)
        {
            Span<Str> levels = stackalloc Str[Levels.Length];
            for (var index = 0; index < Levels.Length; index++) levels[index] = _text.Of(Word(LevelWords[index]));
            var level = (uint)view.Level;
            if (ui.Combo("packages-level"u8, ref level, levels, new ComboOptions { Width = Sizing.Fixed(_metrics.SettingsControlWidth) })) LaterSet(view.Page, LevelRow, Levels[level]);
        }
        else if (view.Sources.Length > 1)
        {
            Span<Str> sources = stackalloc Str[Math.Min(view.Sources.Length, MostSources) + 1];
            sources[0] = _text.Of(Word("packages.allSources"));
            for (var index = 1; index < sources.Length; index++) sources[index] = _text.Of(view.Sources[index - 1].Name);
            var source = (uint)(Array.FindIndex(view.Sources, source => source.Name == view.Source) + 1);
            if (ui.Combo("packages-source"u8, ref source, sources, new ComboOptions { Width = Sizing.Fixed(_metrics.SettingsControlWidth) })) LaterSet(view.Page, SourceRow, source == 0 ? string.Empty : view.Sources[source - 1].Name);
        }

        ui.Close();
    }

    private const int MostSources = 40, MostVersions = 400;
    private static readonly string[] Levels = Enum.GetNames<UpdateLevel>();
    private static readonly string[] LevelWords = [.. Levels.Select(static level => $"packages.level.{char.ToLowerInvariant(level[0])}{level[1..]}")];

    private void LaterShowTab(string tab) => Later(() => ShowPackageTab(tab));

    /// <summary>A source that gave nothing, and what can be done about it.</summary>
    private void DrawFailure(Ui ui, SourceFailure failure)
    {
        ui.Open(new Declaration { Width = Sizing.Grow(), Gap = ui.Sizes.Normal, AlignY = AlignY.CenterY });
        DrawIcon(ui, "warning", Inks.Warning);
        SayFitting(ui, FailureText(failure), ui.Ink(Inks.Text));
        ui.Close();
    }

    private readonly Dictionary<SourceFailure, string> _failureTexts = [];
    private string FailureText(SourceFailure failure) => _failureTexts.TryGetValue(failure, out var text) ? text
        : _failureTexts[failure] = failure.NeedsSignIn ? _locale.Format("packages.needsSignIn", failure.Source)
        : failure.Message.Length > 0 ? $"{failure.Source}: {failure.Message}" : _locale.Format("packages.silent", failure.Source);

    private void DrawPackageRows(Ui ui, PackageView view)
    {
        ui.Open(new Declaration { Width = Sizing.Fixed(_metrics.PackageListWidth), Height = Sizing.Grow(), Direction = Direction.TopToBottom });
        if (view.Rows.Length == 0) SayWrapped(ui, Word(view.IsAsking ? "packages.asking" : view.Tab == InstalledTab && view.All.Length == 0 ? "packages.installed.empty" : $"packages.{view.Tab}.none"));
        ui.VirtualList(_text[PackageList], (uint)view.Rows.Length, _metrics.PackageRowHeight, out var first, out var end);
        for (var index = (int)first; index < end; index++)
        {
            var row = view.Rows[index];
            var id = _text.Id("package", row.Name);
            BeginRow(ui, id, row.Name.Equals(view.Name, StringComparison.OrdinalIgnoreCase), _metrics.PackageRowHeight);
            DrawIcon(ui, row.IsBad ? "warning" : "package", row.IsBad ? Inks.Warning : row.IsIndirect ? Inks.DisabledText : Inks.DimText);
            ui.Open(new Declaration { Width = Sizing.Grow(), Direction = Direction.TopToBottom, Gap = ui.Sizes.Hair });
            ui.Open(new Declaration { Width = Sizing.Grow(), Gap = ui.Sizes.Normal, AlignY = AlignY.CenterY });
            SayFitting(ui, row.Name, ui.Ink((byte)(row.IsIndirect ? Inks.DimText : Inks.Text)), strong: !row.IsIndirect);
            if (row.IsVerified) DrawIcon(ui, "check", ui.Sizes.SmallestSize, ui.Ink(Inks.Good));
            if (row.Version.Length > 0) Say(ui, row.Version, Inks.DimText);
            if (row.Newer is { } newer && newer != row.Version)
            {
                if (row.Version.Length > 0) DrawIcon(ui, "forward", ui.Sizes.SmallestSize, ui.Ink(Inks.DimText));
                Say(ui, newer, row.Version.Length > 0 ? Inks.Accent : Inks.DimText);
            }

            ui.Close();
            SayFitting(ui, row.About.Length > 0 ? row.About : row.IsFromSdk ? Word("packages.fromSdk") : row.Facts, ui.Ink(Inks.DimText));
            ui.Close();
            if (EndControl(ui, id)) LaterLookAt(row.Name);
        }

        ui.VirtualListEnd();
        ui.Close();
    }

    private void LaterLookAt(string name) => Later(() => LookAt(name));

    // ---- The package that is looked at

    private void DrawPackage(Ui ui, PackageView view, string name)
    {
        var details = view.Details;
        ui.Text(_text[details?.Name ?? name], new TextStyle { Color = ui.Ink(Inks.Text), FontSize = ui.Sizes.TitleSize, Font = ui.Sizes.StrongFont, Wrap = WrapMode.Words });
        if (details is not null)
        {
            SayWrapped(ui, view.Facts);
            ui.Open(new Declaration { Gap = ui.Sizes.Wide });
            if (details.Website is { } website) DrawLink(ui, "package-website", Word("packages.website"), website);
            if (details.LicenseAddress is { } license) DrawLink(ui, "package-license", details.License.Length > 0 ? details.License : Word("packages.license"), license);
            else if (details.License.Length > 0) Say(ui, details.License, Inks.DimText);
            ui.Close();
            if (details.Risk != PackageRisk.None) DrawWarning(ui, RiskWord(details.Risk));
            for (var index = 0; index < details.Advisories.Length; index++) DrawLink(ui, _text.Row("package-advisory", index), details.Advisories[index], details.Advisories[index]);
            if (details.Withdrawn is { } reason) DrawWarning(ui, reason.Length > 0 ? reason : Word("packages.withdrawn"));
        }

        if (view.SdkUsers.Length > 0) SayWrapped(ui, PlanText("packages.sdkUsers", view.SdkUsers));
        if (view.Users.Length > 0) DrawVersionChoice(ui, view);
        foreach (var user in view.Users) DrawUser(ui, view, user);
        if (view.Plan is { } plan) DrawPlan(ui, view, plan);
        if (view.Ways.Length > 0) SayHeading(ui, "packages.ways");
        foreach (var way in view.Ways) SayWrapped(ui, way);
        if (details is null) return;
        if (details.About.Length > 0)
        {
            SayHeading(ui, "packages.about");
            SayWrapped(ui, details.About, Inks.Text);
        }

        if (view.Needs.Length > 0) SayHeading(ui, "packages.needs");
        foreach (var (frameworks, packages) in view.Needs)
        {
            if (frameworks.Length > 0) SayWrapped(ui, frameworks);
            if (packages.Length == 0) Say(ui, Word("packages.needsNothing"));
            foreach (var package in packages)
            {
                ui.Open(new Declaration { Gap = ui.Sizes.Normal });
                Say(ui, package.Name);
                if (package.Version is { } least) Say(ui, least, Inks.DimText);
                ui.Close();
            }
        }
    }

    private void SayHeading(Ui ui, string word)
    {
        ui.Empty(new Declaration { Height = Sizing.Fixed(ui.Sizes.Tight) });
        Say(ui, Word(word), Inks.Text, strong: true);
    }

    private void DrawWarning(Ui ui, string text)
    {
        ui.Open(new Declaration { Width = Sizing.Grow(), Gap = ui.Sizes.Normal });
        DrawIcon(ui, "warning", Inks.Warning);
        SayWrapped(ui, text, Inks.Text);
        ui.Close();
    }

    private void DrawLink(Ui ui, string id, string words, string address) => DrawLink(ui, _text[id], words, address);

    private void DrawLink(Ui ui, byte[] id, string words, string address)
    {
        if (ui.Link(id, _text[words], _text[address])) LaterBrowseTo(address);
    }

    private void LaterBrowseTo(string address) => Later(() =>
    {
        // Who made the package wrote it: it may lead to the web, and to nothing on this computer.
        if (!Uri.TryCreate(address, UriKind.Absolute, out var place) || place.Scheme != Uri.UriSchemeHttps && place.Scheme != Uri.UriSchemeHttp) return;
        try { Places.OpenUrl(place.AbsoluteUri); }
        catch (PlatformException error) { Notify(Tones.Bad, "note.failed", error.Message); }
    });

    private void DrawVersionChoice(Ui ui, PackageView view)
    {
        if (view.Versions.Length == 0) return;
        ui.Open(new Declaration { Width = Sizing.Grow(), Gap = ui.Sizes.Normal, AlignY = AlignY.CenterY });
        Say(ui, Word("packages.version"), Inks.DimText);
        Span<Str> names = stackalloc Str[Math.Min(view.VersionNames.Length, MostVersions)];
        for (var index = 0; index < names.Length; index++) names[index] = _text.Of(view.VersionNames[index]);
        var chosen = (uint)Math.Clamp(Array.IndexOf(view.Versions, view.Version), 0, names.Length - 1);
        if (ui.Combo("packages-version"u8, ref chosen, names, new ComboOptions { Width = Sizing.Fixed(_metrics.SettingsControlWidth), Search = names.Length > 10 })) LaterChoose(view, view.Versions[chosen]);
        ui.Close();
    }

    private void LaterChoose(PackageView view, string version) => Later(() =>
    {
        view.Version = version;
        AskDetails(view);
        PlanPackages();
    });

    /// <summary>A project, ticked where it is to have the package.</summary>
    private void DrawUser(Ui ui, PackageView view, PackageUser user)
    {
        ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Fixed(_metrics.QuickRowHeight), Gap = ui.Sizes.Normal, AlignY = AlignY.CenterY });
        var isTicked = view.Ticked.Contains(user.Path);
        if (ui.Checkbox(_text.Id("package-user", user.Path), ref isTicked, _text[user.Name])) LaterTick(view, user.Path, isTicked);
        if (user.Has is { } version) Say(ui, version, Inks.DimText);
        ui.Close();
    }

    private void LaterTick(PackageView view, string project, bool isTicked) => Later(() =>
    {
        if (isTicked) view.Ticked.Add(project);
        else view.Ticked.Remove(project);
        PlanPackages();
    });

    /// <summary>What will be written.</summary>
    private void DrawPlan(Ui ui, PackageView view, PackagePlan plan)
    {
        SayHeading(ui, "packages.plan");
        foreach (var line in plan.Lines)
            ui.Text(_text[line.Sign == ' ' ? line.Text : LineText(line)], new TextStyle
            {
                Color = ui.Ink((byte)(line.Sign switch { '+' => Inks.Good, '-' => Inks.Bad, _ => Inks.DimText })), FontSize = ui.Sizes.SmallSize, Font = line.Sign == ' ' ? (ushort)0 : InterfaceFonts.CodeSlot, Wrap = WrapMode.Words,
            });
        if (plan.Others.Length > 0) SayWrapped(ui, PlanText("packages.others", plan.Others));
        if (plan.Elsewhere.Length > 0) DrawWarning(ui, PlanText("packages.elsewhere", plan.Elsewhere));
    }

    /// <summary>The strip below what is told of a package. More of that comes in later, and may not move the button.</summary>
    private void DrawPackageAnswer(Ui ui, PackageView view)
    {
        ui.Separator();
        ui.Open(new Declaration { Width = Sizing.Grow(), Padding = new Padding { Left = ui.Sizes.Loose, Right = ui.Sizes.Loose, Top = ui.Sizes.Normal }, AlignX = AlignX.Right });
        if (ui.Button(_text[view.Page.Accept], _text[Word(view.Doing)], new ButtonOptions { Primary = true, Disabled = !view.Page.CanAccept })) Later(AcceptPage);
        ui.Close();
    }

    private readonly Dictionary<PlannedLine, string> _lineTexts = [];
    private string LineText(PlannedLine line) => _lineTexts.TryGetValue(line, out var text) ? text : _lineTexts[line] = $"{line.Sign} {line.Text}";
    private readonly Dictionary<string[], string> _planTexts = [];
    private string PlanText(string word, string[] projects) => _planTexts.TryGetValue(projects, out var text) ? text : _planTexts[projects] = _locale.Format(word, string.Join(", ", projects));

    // ---- The sources

    private void DrawSources(Ui ui, PackageView view)
    {
        ui.ScrollArea("package-sources"u8, new ScrollAreaOptions { Look = Look.Max, Gap = ui.Sizes.Hair, Padding = Padding.Xy(ui.Sizes.Loose, 0) });
        SayWrapped(ui, Word("packages.sourcesHint"));
        for (var index = 0; index < view.Sources.Length; index++)
        {
            var source = view.Sources[index];
            ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Fixed(_metrics.QuickRowHeight), Gap = ui.Sizes.Normal, AlignY = AlignY.CenterY });
            var isOn = source.IsEnabled;
            if (ui.Checkbox(_text.Id("package-source", source.Name), ref isOn, _text[source.Name])) LaterSwitch(view, source, isOn);
            SayFitting(ui, source.Address, ui.Ink(Inks.DimText));
            if (IconButton(ui, _text.Id("source-up", source.Name), "arrowUp", Word("packages.sourceUp"), enabled: index > 0)) LaterMoveSource(index, -1);
            if (IconButton(ui, _text.Id("source-down", source.Name), "arrowDown", Word("packages.sourceDown"), enabled: index + 1 < view.Sources.Length)) LaterMoveSource(index, 1);
            if (IconButton(ui, _text.Id("source-remove", source.Name), "delete", Word("packages.sourceRemove"))) LaterRemove(view, source);
            ui.Close();
        }

        foreach (var field in view.Page.Fields)
            if (field.Definition.Id is SourceNameRow or SourceAddressRow) DrawField(ui, view.Page, field);
        if (ui.Button("package-source-add"u8, _text[Word("packages.sourceAdd")], new ButtonOptions { Disabled = !CanAddSource(view) })) Later(AddSource);
        ui.Close();
    }

    private void LaterMoveSource(int index, int by) => Later(() => MoveSource(index, by));
    private void LaterSwitch(PackageView view, PackageSource source, bool isOn) => Later(() => ChangeSources([.. view.Sources.Select(other => other == source ? other with { IsEnabled = isOn } : other)]));
    private void LaterRemove(PackageView view, PackageSource source) => Later(() => Ask(new Question(_locale.Format("packages.sourceRemoveTitle", source.Name), source.Address,
        [new Answer("packages.sourceRemove", () => ChangeSources([.. view.Sources.Where(other => other != source)]), IsPrimary: true)])));
}
