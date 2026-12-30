// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.Workbench.Commands;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>The settings page. Its groups and rows come from the list of settings.</summary>
public sealed partial class Workbench
{
    private const string KeysGroup = "keys";
    private Page? _settingsPage;

    private void ShowSettings()
    {
        _settingsPage ??= new Page("settings", "settings", "settings", _settings) { Definitions = _data.Settings, CanReset = true, Own = new() { [KeysGroup] = DrawKeys } };
        ShowPage(_settingsPage);
    }

    /// <summary>Shows the settings that a name leads to.</summary>
    private void ShowSetting(string name)
    {
        ShowSettings();
        _settingsPage!.Query = name;
        FillField(_settingsPage.Search, name, FieldFocus.Selected);
    }

    private void DrawKeys(Ui ui)
    {
        if (ui.Button("edit-keymap"u8, _text[Word("app.keymapFile")], new ButtonOptions { Icon = IconOf("keyboard") })) LaterRun("app.keymapFile");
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
        else if (Path.GetFileName(path).Equals(EditorConfig.FileName, StringComparison.OrdinalIgnoreCase)) ReadStyles();
        else return;
        TellProblems();
    }
}
