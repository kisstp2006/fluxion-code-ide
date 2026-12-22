// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Workbench.Commands;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Platform;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>Keys that are recorded, and played again as one step.</summary>
public sealed partial class Workbench
{
    private MacroRecorder? _recorder;
    private MacroList _macros;
    /// <summary>The one recorded or picked last.</summary>
    private Macro? _macro;

    private bool CanPlay => CanEdit && _recorder is null;

    private void AddMacroCommands()
    {
        _commands.Ran += command => _recorder?.Ran(command, _editor.Document.Buffer);
        _commands.Add("macro.record", RecordMacro, () => CanEdit || _recorder is not null, () => _recorder is not null);
        _commands.Add("macro.play", () => PlayMacro(_macro!), () => CanPlay && _macro is not null);
        _commands.Add("macro.save", NameMacro, () => _macro is not null && _recorder is null && _data.UserDirectory is not null);
        _commands.Add("macro.pick", PickMacro, () => CanPlay && _macros.All.Count > 0);
        _commands.Add("macro.file", () => OpenUserFile(MacroList.FileName, "[\n]\n"), () => _data.UserDirectory is not null);
        AddNamedMacros();
    }

    private void AddNamedMacros()
    {
        foreach (var macro in _macros.All) _commands.Add(macro.Command, () => PlayMacro(macro), () => CanPlay);
    }

    /// <summary>Takes another list, with its commands and keys.</summary>
    private void TakeMacros(MacroList macros)
    {
        foreach (var macro in _macros.All) _commands.Remove(macro.Command);
        _macros = macros;
        AddNamedMacros();
        ReadKeymap();
    }

    private void ReadKeymap()
    {
        _keymap = new Keymap(_data, _macros.Keys);
        ForgetLabels();
    }

    private void RecordMacro()
    {
        _redrawRequested = true;
        if (_recorder is not { } recorder)
        {
            _recorder = new MacroRecorder();
            return;
        }

        _recorder = null;
        var steps = recorder.Steps;
        if (steps.Length == 0) Notify(Tones.Plain, "note.macroEmpty");
        else
        {
            _macro = new Macro(string.Empty, null, steps);
            Notify(Tones.Good, "note.macroRecorded", KeysOf("macro.play"));
        }
    }

    private void PlayMacro(Macro macro)
    {
        _macro = macro;
        ClearLanguagePopup();
        _editor.Document.Together(() =>
        {
            foreach (var step in macro.Steps)
            {
                if (step.Run is { } command && MacroRecorder.CanHave(command)) _commands.TryRun(command);
                foreach (var letter in (step.Type ?? string.Empty).EnumerateRunes()) _editor.Code.Type(letter.ToString());
                if (step.Insert is { } text) _editor.Code.Insert(text);
            }

            return true;
        });
        ClearLanguagePopup();
        _editor.WakeCaret();
        _redrawRequested = true;
    }

    private void PickMacro() => PickFrom("quick.macros", _macros.All, macro => (macro.Name, DescribeKeys(macro)), macro => macro == _macro, PlayMacro);

    private string DescribeKeys(Macro macro) => Shortcut.TryParse(macro.Keys ?? string.Empty, out var keys) ? keys.Describe(_locale) : string.Empty;

    /// <summary>Asks for a name and then for keys, and keeps the macro.</summary>
    private void NameMacro()
    {
        if (_macros.Problem is { } problem)
        {
            Notify(Tones.Warning, "note.settingsBroken", MacroList.FileName, problem);
            return;
        }

        var macro = _macro!;
        Ask(new Question(Word("dialog.macroTitle"), Word("dialog.macroHint"), [new Answer("dialog.next", () => AskForKeys(_dialogName.Trim()), IsPrimary: true)],
            name => name.Trim().Length == 0 ? "dialog.badName" : _macros.Has(name.Trim()) ? "dialog.taken" : null), macro.Name);

        void AskForKeys(string name) => Ask(new Question(_locale.Format("dialog.keysTitle", name), Word("dialog.keysHint"),
            [new Answer("dialog.save", () => Keep(new Macro(name, _dialogName.Trim() is { Length: > 0 } keys ? keys : null, macro.Steps)), IsPrimary: true)], keys => CheckKeys(keys.Trim())));

        void Keep(Macro named)
        {
            _macro = named;
            var macros = _macros.With(named);
            TakeMacros(macros);
            InBackground(() =>
            {
                macros.Save(_data.UserFile(MacroList.FileName)!);
                return true;
            }, _ => Notify(Tones.Good, "note.macroSaved", named.Name));
        }
    }

    /// <summary>What is wrong with keys for a macro, or null.</summary>
    private string? CheckKeys(string text)
    {
        if (text.Length == 0) return null;
        // A letter alone is there to be typed.
        if (!Shortcut.TryParse(text, out var keys) || keys.First is { Writes: true, Key: not (>= Key.F1 and <= Key.F25) }) return "dialog.badKeys";
        return ((string[])[TextKeys, GlobalKeys]).Any(context => _keymap.CommandFor(context, keys) is not null || _keymap.CommandFor(context, keys.First) is not null ||
            keys.Second is null && _keymap.Begins(context, keys.First)) ? "dialog.keysTaken" : null;
    }
}
