// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Workbench.Configuration;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>Tabs that are no files: pages of rows to fill in, which come from the data, and what each page adds to them.</summary>
public sealed partial class Workbench
{
    /// <param name="Key">What its control is called in the interface.</param>
    /// <param name="Values">What there is to choose from, with the names of it.</param>
    private sealed record Field(SettingDefinition Definition, string Key, string Name, string About, string[] Values, string[] Names)
    {
        public bool IsWritten => Definition.Kind is SettingKind.Text or SettingKind.Folder;
    }

    /// <summary>What a page is filled in for.</summary>
    /// <param name="Word">What its button says.</param>
    private sealed record PageAnswer(string Word, Action Run);

    /// <param name="words">What all of its words start with.</param>
    private sealed class Page(string id, string icon, string words, IFieldValues values)
    {
        public string Id { get; } = id;
        public string Icon { get; } = icon;
        public string Words { get; } = words;
        public IFieldValues Values { get; set; } = values;
        public string TitleWord { get; } = $"{words}.title";
        public string Search { get; } = $"{id}-search";
        public string List { get; } = $"{id}-list";
        public string GroupPlace { get; } = $"{id}-group";
        public string Accept { get; } = $"{id}-accept";
        /// <summary>What it is about, where that is more than its kind.</summary>
        public string? Name { get; init; }
        public SettingDefinition[] Definitions { get; set; } = [];
        public Field[] Fields { get; set; } = [];
        public string Group { get; set; } = string.Empty;
        public string Query { get; set; } = string.Empty;
        /// <summary>Groups that are more than rows.</summary>
        public Dictionary<string, Action<Ui>> Own { get; init; } = [];
        /// <summary>What is beside the rows in place of their groups.</summary>
        public Action<Ui>? Side { get; init; }
        public PageAnswer? Answer { get; init; }
        /// <summary>What it looks like where it is more than rows.</summary>
        public Action<Ui>? Body { get; init; }
        /// <summary>Told when something else is searched for.</summary>
        public Action? Searched { get; init; }
        public Action? Closed { get; set; }
        /// <summary>Whether a row can be set back to what it was before anybody set it.</summary>
        public bool CanReset { get; init; }
        /// <summary>Why it cannot be accepted, or null.</summary>
        public string? Problem { get; set; }
        /// <summary>What accepting it does, where that is worth telling.</summary>
        public string Note { get; set; } = string.Empty;
        public bool IsBusy { get; set; }
        /// <summary>Whether it is about the open workspace, and goes with it.</summary>
        public bool IsOfWorkspace { get; init; }
        /// <summary>Goes up with every check: an older one is not taken any more.</summary>
        public int Turn { get; set; }
        /// <summary>Whether there is anything to accept yet.</summary>
        public bool IsReady { get; set; } = true;
        public bool CanAccept => Answer is not null && Problem is null && IsReady && !IsBusy;
    }

    /// <summary>All pages there are. They are in the main window, where their fields are filled in.</summary>
    private IEnumerable<Page> Pages => _main.Sides.SelectMany(static side => side.Tabs).Select(static tab => tab.Page).OfType<Page>();

    private Page? PageOf(string id) => Pages.FirstOrDefault(page => page.Id == id);

    private void ShowPage(Page page)
    {
        var (side, tab) = AllTabs.FirstOrDefault(place => place.Tab.Page == page);
        if (tab is null) (side, tab) = (_main.Side, _main.Side.Add(new SideTab(_main.Side, page)));
        Show(side, tab);
    }

    private void ClosePage(Page page)
    {
        foreach (var (side, tab) in AllTabs.Where(place => place.Tab.Page == page).ToArray()) TakeOut(side, tab);
    }

    private static void PageClosed(Page page)
    {
        page.Turn++;
        page.Closed?.Invoke();
    }

    private bool IsInFront(Page page) => _main.Sides.Exists(side => side.Front?.Page == page);

    private void AcceptPage()
    {
        if (FrontPage is { CanAccept: true, Answer: { } answer }) answer.Run();
    }

    /// <summary>Makes the rows of what is known now: their words are the open language's.</summary>
    private void RenewFields(Page page)
    {
        page.Fields = [.. page.Definitions.Select(definition =>
        {
            var word = $"{page.Words}.{definition.Id}";
            var (values, names) = ChoicesOf(definition, word);
            return new Field(definition, page == _settingsPage ? definition.Id : $"{page.Id}:{definition.Id}", definition.Name ?? Word(word), definition.About ?? Word($"{word}.about"), values, names);
        })];
        if (page.Group.Length == 0 && page.Fields.Length > 0) page.Group = page.Fields[0].Definition.Group;
    }

    /// <summary>Has the fields show what was found out for them meanwhile. What was typed goes before it, and is only in its field after the next frame.</summary>
    private void SuggestValues(Page page, Form form, IEnumerable<(string Id, string Value)> found, Action? then = null) => Later(() =>
    {
        if (IsInFront(page)) ReadPage(page);
        foreach (var (id, value) in found) form.Suggest(id, value);
        foreach (var field in page.Fields)
            if (field.IsWritten && form.IsDefault(field.Definition.Id)) FillField(field.Key, form.Text(field.Definition.Id));
        then?.Invoke();
    });

    private void FillFields(Page page)
    {
        foreach (var field in page.Fields)
            if (field.IsWritten) FillField(field.Key, page.Values.Text(field.Definition.Id));
    }

    /// <summary>Takes what was typed into the page's fields.</summary>
    private void ReadPage(Page page)
    {
        if (Changed(page.Search, page.Query, out var query))
        {
            page.Query = query;
            page.Searched?.Invoke();
            _redrawRequested = true;
        }

        foreach (var field in page.Fields)
            if (field.IsWritten && Changed(field.Key, page.Values.Text(field.Definition.Id), out var text)) page.Values.Set(field.Definition.Id, text);
    }

    private (string[] Values, string[] Names) ChoicesOf(SettingDefinition field, string word) => field.Source switch
    {
        "themes" => ([.. _data.Themes.Values.Select(theme => theme.Id)], [.. _data.Themes.Values.Select(theme => theme.Name)]),
        "locales" => ([.. _data.Locales.Keys], [.. _data.Locales.Values.Select(locale => locale.Name)]),
        _ when field.Options is { } options => (options, field.OptionNames ?? [.. options.Select(option => _locale.Find($"{word}.{option}") ?? option)]),
        _ => ([], []),
    };

    // ---- What it looks like

    private string TitleOf(Page page) => page.Name ?? Word(page.TitleWord);

    private void DrawPage(Ui ui, Page page)
    {
        if (page.Body is { } body)
        {
            body(ui);
            return;
        }

        ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Grow(), AlignX = AlignX.CenterX, Padding = Padding.All(ui.Sizes.Section) });
        ui.Open(new Declaration { Width = Sizing.Grow() with { Max = _metrics.SettingsWidth }, Height = Sizing.Grow(), Gap = ui.Sizes.Section });
        if (page.Side is { } side) side(ui);
        else if (page.Fields.Select(static field => field.Definition.Group).Distinct().Count() + page.Own.Count > 1) DrawGroups(ui, page);
        ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Grow(), Direction = Direction.TopToBottom, Gap = ui.Sizes.Normal });
        var hasSearch = page.Side is null && page.CanReset;
        if (hasSearch) ui.SearchField(_text[page.Search], _text[Word($"{page.Words}.search")], 0);
        ui.ScrollArea(_text[page.List], new ScrollAreaOptions { Look = Look.Max, Gap = ui.Sizes.Hair, Padding = Padding.Xy(ui.Sizes.Loose, 0) });
        if (page.Own.GetValueOrDefault(page.Group) is { } own && page.Query.Length == 0) own(ui);
        else DrawFields(ui, page);
        ui.Close();
        if (page.Answer is { } answer) DrawAnswer(ui, page, answer);
        ui.Close();
        ui.Close();
        ui.Close();
    }

    private void DrawGroups(Ui ui, Page page)
    {
        ui.Open(new Declaration { Width = Sizing.Fixed(_metrics.SettingsNavigationWidth), Direction = Direction.TopToBottom, Gap = ui.Sizes.Hair });
        string? last = null;
        foreach (var field in page.Fields)
        {
            if (field.Definition.Group == last) continue;
            DrawGroup(ui, page, last = field.Definition.Group);
        }

        foreach (var group in page.Own.Keys) DrawGroup(ui, page, group);
        ui.Close();
    }

    private void DrawGroup(Ui ui, Page page, string group)
    {
        var id = _text.Id(page.GroupPlace, group);
        var isShown = page.Group == group && page.Query.Length == 0;
        BeginRow(ui, id, isShown, _metrics.QuickRowHeight);
        Say(ui, Word($"{page.Words}.group.{group}"), isShown ? Inks.Text : Inks.DimText);
        if (!EndControl(ui, id)) return;
        page.Group = group;
        page.Query = string.Empty;
        ui.SetTextValue(_text[page.Search], []);
    }

    private void DrawFields(Ui ui, Page page)
    {
        var shown = 0;
        foreach (var field in page.Fields)
        {
            var fits = page.Side is not null || (page.Query.Length == 0 ? field.Definition.Group == page.Group
                : field.Name.Contains(page.Query, StringComparison.CurrentCultureIgnoreCase) || field.About.Contains(page.Query, StringComparison.CurrentCultureIgnoreCase) ||
                    field.Definition.Id.Contains(page.Query, StringComparison.OrdinalIgnoreCase));
            if (!fits) continue;
            if (shown++ > 0) ui.Separator();
            DrawField(ui, page, field);
        }

        if (shown == 0) Say(ui, Word("page.none"), Inks.DimText);
    }

    private void DrawField(Ui ui, Page page, Field field)
    {
        var id = field.Definition.Id;
        var isFolder = field.Definition.Kind == SettingKind.Folder;
        ui.Open(new Declaration
        {
            Width = Sizing.Grow(), Padding = Padding.Xy(ui.Sizes.Normal, ui.Sizes.Wide), Gap = isFolder ? ui.Sizes.Normal : ui.Sizes.Section, AlignY = AlignY.CenterY,
            Direction = (byte)(isFolder ? Direction.TopToBottom : Direction.LeftToRight),
        });
        ui.Open(new Declaration { Width = Sizing.Grow(), Direction = Direction.TopToBottom, Gap = ui.Sizes.Hair });
        Say(ui, field.Name, strong: true);
        if (field.About.Length > 0) SayWrapped(ui, field.About);
        ui.Close();
        if (page.CanReset && !page.Values.IsDefault(id) && IconButton(ui, _text.Id("reset", id), "undo", Word("page.reset"))) LaterReset(page, id);
        ui.Open(new Declaration { Width = isFolder ? Sizing.Grow() : Sizing.Fixed(_metrics.SettingsControlWidth), Gap = ui.Sizes.Normal, AlignX = AlignX.Right, AlignY = AlignY.CenterY });
        switch (field.Definition.Kind)
        {
            case SettingKind.Toggle:
                var on = page.Values.IsOn(id);
                if (ui.Toggle(_text[field.Key], ref on, [])) LaterSet(page, id, on);
                break;
            case SettingKind.Number:
                DrawStepper(ui, page, field);
                break;
            case SettingKind.Text:
                ui.TextField(_text[field.Key]);
                break;
            case SettingKind.Folder:
                ui.TextField(_text[field.Key]);
                if (ui.Button(_text.Id("browse", field.Key), _text[Word("page.browse")])) LaterBrowse(page, field);
                break;
            case SettingKind.Choice:
                DrawChoice(ui, page, field);
                break;
            case SettingKind.Color:
                DrawColors(ui, page, field);
                break;
        }

        ui.Close();
        ui.Close();
    }

    private void DrawStepper(Ui ui, Page page, Field field)
    {
        var (setting, number) = (field.Definition, page.Values.Number(field.Definition.Id));
        ui.Open(new Declaration { Gap = ui.Sizes.Tight, AlignY = AlignY.CenterY });
        if (IconButton(ui, _text.Id("less", setting.Id), "minus", Word("settings.less"), enabled: number > setting.Minimum)) LaterSet(page, setting.Id, number - setting.Step);
        ui.Open(new Declaration { Width = Sizing.Fixed(ui.Sizes.FieldHeight), AlignX = AlignX.CenterX });
        Say(ui, NumberText(number));
        ui.Close();
        if (IconButton(ui, _text.Id("more", setting.Id), "plus", Word("settings.more"), enabled: number < setting.Maximum)) LaterSet(page, setting.Id, number + setting.Step);
        ui.Close();
    }

    private void DrawChoice(Ui ui, Page page, Field field)
    {
        var value = page.Values.Text(field.Definition.Id);
        var at = Array.IndexOf(field.Values, value);
        // What it is now may be none of those that are offered, and is shown behind them.
        Span<Str> words = stackalloc Str[field.Names.Length + (at < 0 ? 1 : 0)];
        for (var index = 0; index < field.Names.Length; index++) words[index] = _text.Of(field.Names[index]);
        if (at < 0) words[^1] = _text.Of(value.Length > 0 ? value : Word("page.unset"));
        var chosen = (uint)(at < 0 ? field.Names.Length : at);
        if (ui.Combo(_text[field.Key], ref chosen, words, new ComboOptions { Width = Sizing.Grow() }) && chosen < field.Values.Length) LaterSet(page, field.Definition.Id, field.Values[chosen]);
    }

    /// <summary>The offered colors, and a field for any other. Where none is chosen the one in use is marked.</summary>
    private void DrawColors(Ui ui, Page page, Field field)
    {
        var id = field.Definition.Id;
        if (!Theme.TryParse(page.Values.Text(id), out var chosen)) chosen = _theme.Accent;
        ui.Open(new Declaration { Width = Sizing.Grow(), Direction = Direction.TopToBottom, Gap = ui.Sizes.Normal, AlignX = AlignX.Right });
        ui.Open(new Declaration { Gap = ui.Sizes.Tight, AlignY = AlignY.CenterY });
        foreach (var offered in field.Values)
        {
            _ = Theme.TryParse(offered, out var color);
            var swatch = _text.Id(id, offered);
            ui.Open(new Declaration
            {
                Id = Str.Of(swatch), Width = Sizing.Fixed(ui.Sizes.TreeRow - ui.Sizes.Tight), Height = Sizing.Fixed(ui.Sizes.TreeRow - ui.Sizes.Tight), PreserveFocus = true,
                BackgroundColor = color, CornerRadius = Corners.All(ui.Sizes.TreeRow / 2f),
                Border = color.Equals(chosen) ? new Border { Color = ui.Ink(Inks.Text), Width = Padding.All((ushort)_metrics.AccentLine) } : default,
            });
            if (ui.JustReleased()) LaterSet(page, id, offered);
            ui.Close();
        }

        ui.Close();
        if (ui.ColorField(_text[field.Key], ref chosen, alpha: false)) LaterSet(page, id, Theme.HexOf(chosen));
        ui.Close();
    }

    /// <summary>The strip below the rows: what is wrong or will be done, and the button that does it.</summary>
    private void DrawAnswer(Ui ui, Page page, PageAnswer answer)
    {
        ui.Separator();
        ui.Open(new Declaration { Width = Sizing.Grow(), Padding = Padding.Xy(ui.Sizes.Normal, 0), Gap = ui.Sizes.Normal, AlignY = AlignY.CenterY });
        if (page.IsBusy) ui.Spinner(_metrics.ToolIcon, ui.Ink(Inks.Accent));
        SayFitting(ui, page.Problem ?? page.Note, ui.Ink((byte)(page.Problem is null ? Inks.DimText : Inks.Warning)));
        if (ui.Button(_text[page.Accept], _text[Word(answer.Word)], new ButtonOptions { Primary = true, Disabled = !page.CanAccept })) Later(AcceptPage);
        ui.Close();
    }

    private void LaterSet(Page page, string id, bool value) => Later(() => page.Values.Set(id, value));
    private void LaterSet(Page page, string id, double value) => Later(() => page.Values.Set(id, value));
    private void LaterSet(Page page, string id, string value) => Later(() => page.Values.Set(id, value));

    private void LaterReset(Page page, string id) => Later(() =>
    {
        page.Values.Reset(id);
        FillFields(page);
    });

    private void LaterBrowse(Page page, Field field) => Later(() => RequestDialog(DialogPurpose.Pick, folder =>
    {
        page.Values.Set(field.Definition.Id, folder);
        FillField(field.Key, folder);
    }));
}
