// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.Workbench.Commands;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>The settings page. Its groups and rows come from the list of settings.</summary>
public sealed partial class Workbench
{
    private const string SettingsSearch = "settings-search", KeysGroup = "keys";
    private bool _settingsOpen;
    private bool _settingsShown;
    private string _settingsGroup = string.Empty;
    private string _settingsQuery = string.Empty;

    private void ShowSettings()
    {
        _settingsOpen = _settingsShown = true;
        if (_settingsGroup.Length == 0) _settingsGroup = _data.Settings[0].Group;
        FillSettingFields();
        _editor.Interface.ClearFocus();
        ClearLanguagePopup();
    }

    private void FillSettingFields()
    {
        foreach (var setting in _data.Settings.Where(setting => setting.Kind == SettingKind.Text))
            FillField(setting.Id, _settings.Text(setting.Id));
    }

    private void DrawSettings(Ui ui)
    {
        ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Grow(), AlignX = AlignX.CenterX, Padding = Padding.All(ui.Sizes.Section) });
        ui.Open(new Declaration { Width = Sizing.Grow() with { Max = _metrics.SettingsWidth }, Height = Sizing.Grow(), Gap = ui.Sizes.Section });
        DrawSettingGroups(ui);
        ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Grow(), Direction = Direction.TopToBottom, Gap = ui.Sizes.Normal });
        ui.SearchField(_text[SettingsSearch], _text[Word("settings.search")], 0);
        ui.ScrollArea("settings-list"u8, new ScrollAreaOptions { Look = Look.Max, Gap = ui.Sizes.Hair, Padding = Padding.Xy(ui.Sizes.Loose, 0) });
        if (_settingsGroup == KeysGroup && _settingsQuery.Length == 0) DrawKeys(ui);
        else DrawSettingRows(ui);
        ui.Close();
        ui.Close();
        ui.Close();
        ui.Close();
    }

    private void DrawSettingGroups(Ui ui)
    {
        ui.Open(new Declaration { Width = Sizing.Fixed(_metrics.SettingsNavigationWidth), Direction = Direction.TopToBottom, Gap = ui.Sizes.Hair });
        string? last = null;
        foreach (var setting in _data.Settings)
        {
            if (setting.Group == last) continue;
            DrawSettingGroup(ui, last = setting.Group);
        }

        DrawSettingGroup(ui, KeysGroup);
        ui.Close();
    }

    private void DrawSettingGroup(Ui ui, string group)
    {
        var id = _text.Id("settings-group", group);
        var isShown = _settingsGroup == group && _settingsQuery.Length == 0;
        BeginRow(ui, id, isShown, _metrics.QuickRowHeight);
        Say(ui, Word($"settings.group.{group}"), isShown ? Inks.Text : Inks.DimText);
        if (!EndControl(ui, id)) return;
        _settingsGroup = group;
        _settingsQuery = string.Empty;
        ui.SetTextValue(_text[SettingsSearch], []);
    }

    private void DrawSettingRows(Ui ui)
    {
        var shown = 0;
        foreach (var setting in _data.Settings)
        {
            var name = Word($"settings.{setting.Id}");
            var about = Word($"settings.{setting.Id}.about");
            var fits = _settingsQuery.Length == 0 ? setting.Group == _settingsGroup
                : name.Contains(_settingsQuery, StringComparison.CurrentCultureIgnoreCase) || about.Contains(_settingsQuery, StringComparison.CurrentCultureIgnoreCase) ||
                    setting.Id.Contains(_settingsQuery, StringComparison.OrdinalIgnoreCase);
            if (!fits) continue;
            if (shown++ > 0) ui.Separator();
            DrawSetting(ui, setting, name, about);
        }

        if (shown == 0) Say(ui, Word("settings.none"), Inks.DimText);
    }

    private void DrawSetting(Ui ui, SettingDefinition setting, string name, string about)
    {
        ui.Open(new Declaration { Width = Sizing.Grow(), Padding = Padding.Xy(ui.Sizes.Normal, ui.Sizes.Wide), Gap = ui.Sizes.Section, AlignY = AlignY.CenterY });
        ui.Open(new Declaration { Width = Sizing.Grow(), Direction = Direction.TopToBottom, Gap = ui.Sizes.Hair });
        Say(ui, name, strong: true);
        SayWrapped(ui, about);
        ui.Close();
        if (!_settings.IsDefault(setting.Id) && IconButton(ui, _text.Id("reset", setting.Id), "undo", Word("settings.reset"))) LaterReset(setting);
        ui.Open(new Declaration { Width = Sizing.Fixed(_metrics.SettingsControlWidth), AlignX = AlignX.Right, AlignY = AlignY.CenterY });
        switch (setting.Kind)
        {
            case SettingKind.Toggle:
                var on = _settings.IsOn(setting.Id);
                if (ui.Toggle(_text[setting.Id], ref on, [])) LaterSet(setting.Id, on);
                break;
            case SettingKind.Number:
                DrawStepper(ui, setting);
                break;
            case SettingKind.Text:
                ui.TextField(_text[setting.Id]);
                break;
            case SettingKind.Choice:
                DrawChoice(ui, setting);
                break;
        }

        ui.Close();
        ui.Close();
    }

    private void DrawStepper(Ui ui, SettingDefinition setting)
    {
        var number = _settings.Number(setting.Id);
        ui.Open(new Declaration { Gap = ui.Sizes.Tight, AlignY = AlignY.CenterY });
        if (IconButton(ui, _text.Id("less", setting.Id), "minus", Word("settings.less"), enabled: number > setting.Minimum)) LaterSet(setting.Id, number - setting.Step);
        ui.Open(new Declaration { Width = Sizing.Fixed(ui.Sizes.FieldHeight), AlignX = AlignX.CenterX });
        Say(ui, NumberText(number));
        ui.Close();
        if (IconButton(ui, _text.Id("more", setting.Id), "plus", Word("settings.more"), enabled: number < setting.Maximum)) LaterSet(setting.Id, number + setting.Step);
        ui.Close();
    }

    private void DrawChoice(Ui ui, SettingDefinition setting)
    {
        var (values, names) = ChoicesOf(setting);
        var chosen = (uint)Math.Max(0, Array.IndexOf(values, _settings.Text(setting.Id)));
        Span<Str> words = stackalloc Str[names.Length];
        for (var index = 0; index < names.Length; index++) words[index] = _text.Of(names[index]);
        if (ui.Combo(_text[setting.Id], ref chosen, words, new ComboOptions { Width = Sizing.Grow() })) LaterSet(setting.Id, values[chosen]);
    }

    private (string[] Values, string[] Names) ChoicesOf(SettingDefinition setting) => setting.Source switch
    {
        "themes" => ([.. _data.Themes.Values.Select(theme => theme.Id)], [.. _data.Themes.Values.Select(theme => theme.Name)]),
        "locales" => ([.. _data.Locales.Keys], [.. _data.Locales.Values.Select(locale => locale.Name)]),
        _ => (setting.Options!, setting.Options!),
    };

    private void LaterSet(string id, bool value) => Later(() => _settings.Set(id, value));
    private void LaterSet(string id, double value) => Later(() => _settings.Set(id, value));
    private void LaterSet(string id, string value) => Later(() => _settings.Set(id, value));

    private void LaterReset(SettingDefinition setting) => Later(() =>
    {
        _settings.Reset(setting.Id);
        FillSettingFields();
    });

    private void DrawKeys(Ui ui)
    {
        if (ui.Button("edit-keymap"u8, _text[Word("app.keymapFile")], new ButtonOptions { Icon = _icons["keyboard"] })) LaterRun("app.keymapFile");
        foreach (var menu in _layout.MenuBar)
        {
            ui.Empty(new Declaration { Height = Sizing.Fixed(ui.Sizes.Normal) });
            Say(ui, Word($"menu.{menu.Id}"), strong: true);
            foreach (var command in menu.Items)
            {
                if (KeysOf(command).Length == 0) continue;
                ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Fixed(_metrics.RowHeight), Padding = Padding.Xy(ui.Sizes.Normal, 0), AlignY = AlignY.CenterY });
                SayFitting(ui, Word(command), ui.Ink(Inks.DimText));
                ui.Keys(_text[KeysOf(command)]);
                ui.Close();
            }
        }
    }

    /// <summary>Opens a file of the person's own, made with something to start from if it is not there yet.</summary>
    private void OpenUserFile(string name, string start)
    {
        if (_data.UserFile(name) is not { } path) return;
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, start);
        }

        RequestDocumentOpen(path);
    }

    /// <summary>Takes up the person's files after they were edited here.</summary>
    private void UserFileSaved(string path)
    {
        if (path.Equals(_data.UserFile(Settings.FileName), StringComparison.OrdinalIgnoreCase)) _settings.Reload();
        else if (path.Equals(_data.UserFile(Keymap.FileName), StringComparison.OrdinalIgnoreCase))
            ReadKeymap();
        else if (path.Equals(_data.UserFile(MacroList.FileName), StringComparison.OrdinalIgnoreCase)) TakeMacros(MacroList.Load(path));
        else if (Path.GetFileName(path).Equals(EditorConfig.FileName, StringComparison.OrdinalIgnoreCase)) ReadIndentations();
        else return;
        TellProblems();
    }
}
