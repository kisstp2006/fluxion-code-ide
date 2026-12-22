// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using Fluxion.Code.EditorCore.Commands;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Platform;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>What each command's id does.</summary>
public sealed partial class Workbench
{
    private const string SelectSuffix = ".select";

    private void AddCommands()
    {
        AddFileCommands();
        AddTextCommands();
        AddFindCommands();
        AddViewCommands();
        AddGoCommands();
        AddBuildCommands();
        AddTerminalCommands();
        AddGitCommands();
        AddSideCommands();
        AddListCommands();
        AddFieldCommands();
    }

    private void AddFileCommands()
    {
        var hasWorkspace = () => _tree is not null;
        var hasTarget = () => TargetPath is not null;
        _commands.Add("file.new", CreateFile, hasWorkspace);
        _commands.Add("file.open", () => RequestDialog(DialogPurpose.File));
        _commands.Add("file.openFolder", () => RequestDialog(DialogPurpose.Folder));
        _commands.Add("file.untitled", CreateUntitled);
        _commands.Add("file.save", () =>
        {
            if (ActiveTab!.Document.IsUntitled) SaveAs(ActiveTab);
            else Save([ActiveTab]);
        }, () => ActiveTab is not null);
        _commands.Add("file.saveAs", () => SaveAs(ActiveTab!), () => ActiveTab is { Document.IsReadOnly: false });
        _commands.Add("file.saveAll", () => Save([.. _tabs]), () => _tabs.Exists(static tab => tab.Document.IsModified));
        _commands.Add("file.reload", () => Reload(ActiveTab!), () => ActiveTab is { Document: { IsReadOnly: false, IsUntitled: false } });
        _commands.Add("file.close", () =>
        {
            if (_settingsShown && _contextMenu is null) _settingsOpen = _settingsShown = false;
            else if (TabOf(TargetPath) is { } tab) CloseTab(tab);
        }, () => _settingsShown || ActiveTab is not null);
        _commands.Add("file.closeAll", () => CloseTabs([.. _tabs]), () => _tabs.Count > 0);
        _commands.Add("file.closeOthers", () => CloseTabs([.. _tabs.Where(tab => tab != TabOf(TargetPath))]), () => _tabs.Count > 1);
        _commands.Add("file.copyPath", CopyTargetPath, hasTarget);
        _commands.Add("file.reveal", RevealTarget, hasTarget);

        _commands.Add("explorer.open", () => RequestTargetOpen(TargetPath!), hasTarget);
        _commands.Add("explorer.newFile", CreateFile, hasWorkspace);
        _commands.Add("explorer.newFolder", CreateFolder, hasWorkspace);
        _commands.Add("explorer.rename", RenameTarget, hasTarget);
        _commands.Add("explorer.delete", DeleteTarget, hasTarget);
        _commands.Add("explorer.copyPath", CopyTargetPath, hasTarget);
        _commands.Add("explorer.reveal", RevealTarget, hasTarget);
        _commands.Add("explorer.refresh", RefreshWorkspace, hasWorkspace);
        _commands.Add("explorer.collapse", () => _tree!.CollapseAll(), hasWorkspace);

        _commands.Add("app.settings", ShowSettings, isOn: () => _settingsShown);
        _commands.Add("app.settingsFile", () => OpenUserFile(Settings.FileName, "{\n}\n"), () => _data.UserDirectory is not null);
        _commands.Add("app.keymapFile", () => OpenUserFile(Keymap.FileName, "{\n  \"global\": {\n  },\n  \"text\": {\n  }\n}\n"), () => _data.UserDirectory is not null);
        _commands.Add("app.exit", RequestExit);
    }

    private void RequestTargetOpen(string path)
    {
        if (_tree?.Find(path) is { IsDirectory: true } folder) ToggleFolder(folder);
        else RequestDocumentOpen(path);
    }

    private void CopyTargetPath()
    {
        _context.ClipboardText = TargetPath!;
        Notify(Tones.Good, "note.copied");
    }

    private void RevealTarget()
    {
        try { Places.ShowInFolder(TargetPath!); }
        catch (PlatformException error) { Notify(Tones.Bad, "note.failed", error.Message); }
    }

    private void RequestExit() => AskToSave([.. _tabs.Where(tab => tab.Document.IsModified)], () => _window.ShouldClose = true);

    private void AddTextCommands()
    {
        foreach (var command in Enum.GetValues<EditorCommand>())
        {
            var name = command.ToString();
            var id = $"text.{char.ToLowerInvariant(name[0])}{name[1..]}";
            var edits = command is >= EditorCommand.Backspace and not EditorCommand.MatchingBracket;
            _commands.Add(id, () => Perform(command, extend: false), () => edits ? CanEdit : IsEditorShown);
            if (command is <= EditorCommand.TextEnd) _commands.Add(id + SelectSuffix, () => Perform(command, extend: true), () => IsEditorShown);
        }

        _commands.Add("text.copy", () => CopyText(cut: false), () => IsEditorShown);
        _commands.Add("text.cut", () => CopyText(cut: true), () => CanEdit);
        _commands.Add("text.paste", () =>
        {
            _editor.Code.Insert(_context.ClipboardText);
            TextEdited();
        }, () => CanEdit);
        _commands.Add("text.escape", () =>
        {
            if (HasLanguagePopup) ClearLanguagePopup();
            else if (_editor.Document.Buffer.HasSeveralCarets) _editor.Document.Buffer.KeepMainCaret();
            else if (_findShown) CloseFind();
            else _editor.Code.Select(_editor.Document.Buffer.Caret, _editor.Document.Buffer.Caret);
        });
    }

    private bool IsEditorShown => ActiveTab is not null && !_settingsShown;
    private bool CanEdit => IsEditorShown && !ActiveTab!.Document.IsReadOnly;

    private void Perform(EditorCommand command, bool extend)
    {
        if (command is not (EditorCommand.Undo or EditorCommand.Redo) || !StepChanges(_editor.Document, command == EditorCommand.Undo)) _editor.Code.Perform(command, extend);
        if (command is EditorCommand.Backspace or EditorCommand.Delete) TextEdited();
        else
        {
            CloseCompletions();
            CallMoved();
        }

        _editor.WakeCaret();
        _redrawRequested = true;
    }

    /// <summary>Copies the selection, or the whole line without one.</summary>
    private void CopyText(bool cut)
    {
        var buffer = _editor.Document.Buffer;
        if (buffer.HasSelection || buffer.HasSeveralCarets && buffer.SelectedText.Length > 0)
        {
            _context.ClipboardText = buffer.SelectedText;
            if (cut) _editor.Code.Insert(string.Empty);
        }
        else
        {
            var line = buffer.LineAt(buffer.Caret);
            _context.ClipboardText = buffer.TextIn(buffer.LineStart(line), buffer.LineEnd(line) - buffer.LineStart(line)) + "\n";
            if (cut) _editor.Code.Perform(EditorCommand.DeleteLines);
        }

        TextEdited();
    }

    private void AddFindCommands()
    {
        _commands.Add("find.show", () => ShowFind(replace: false), () => IsEditorShown);
        _commands.Add("find.replace", () => ShowFind(replace: true), () => CanEdit);
        _commands.Add("find.next", () => StepFound(1), () => IsEditorShown);
        _commands.Add("find.previous", () => StepFound(-1), () => IsEditorShown);
        _commands.Add("find.close", CloseFind);
        _commands.Add("find.inFiles", SearchInFiles, () => _tree is not null);
        _commands.Add("find.replaceInFiles", ReplaceInFiles, () => _tree is not null && _searchResult is { Count: > 0 });
        _commands.Add("changes.undo", () => StepChanges(_changeSets[^1], undo: true), () => _changeSets is [.., { IsUndone: false }]);
    }

    private void AddViewCommands()
    {
        _commands.Add("view.palette", () => OpenQuickPick(PrefixOf("commands")));
        foreach (var view in (string[])[ExplorerView, SearchView, OutlineView, ChangesView])
            _commands.Add(view, () => ShowSideView(view), isOn: () => _sideBarShown && _sideView == view);
        foreach (var panel in _layout.Panels)
            _commands.Add($"view.{panel}", () => ShowPanel(panel), isOn: () => _panelShown && _panel == panel);
        _commands.Add("view.sideBar", () => _sideBarShown = !_sideBarShown, isOn: () => _sideBarShown);
        _commands.Add("view.panel", () => _panelShown = !_panelShown, isOn: () => _panelShown);
        _commands.Add("view.theme", PickTheme);
        _commands.Add("view.language", PickLocale);
        _commands.Add("view.zoomIn", () => _settings.Set(FontSizeSetting, _settings.Number(FontSizeSetting) + 1));
        _commands.Add("view.zoomOut", () => _settings.Set(FontSizeSetting, _settings.Number(FontSizeSetting) - 1));
        _commands.Add("view.nextTab", () => StepTab(1), () => _tabs.Count > 1);
        _commands.Add("view.previousTab", () => StepTab(-1), () => _tabs.Count > 1);
    }

    private const string FontSizeSetting = "editor.fontSize";

    private string PrefixOf(string kind) => _layout.QuickPrefixes.First(pair => pair.Value == kind).Key;

    private void AddGoCommands()
    {
        var hasLanguage = () => IsEditorShown && _host is not null;
        _commands.Add("go.back", () => StepPlace(_placesBack, _placesForward), () => _placesBack.Count > 0);
        _commands.Add("go.forward", () => StepPlace(_placesForward, _placesBack), () => _placesForward.Count > 0);
        _commands.Add("go.file", () => OpenQuickPick(string.Empty));
        _commands.Add("go.line", () => OpenQuickPick(PrefixOf("lines")), () => IsEditorShown);
        _commands.Add("go.symbol", () =>
        {
            RequestOutline();
            OpenQuickPick(PrefixOf("symbols"));
        }, hasLanguage);
        _commands.Add("go.definition", () => RequestLanguage(LanguageOperation.Definition), hasLanguage);
        _commands.Add("code.inspect", () => RequestLanguage(LanguageOperation.Inspect), hasLanguage);
        _commands.Add("code.signature", () => RequestCall(quietly: false), hasLanguage);
        _commands.Add("code.complete", () => RequestCompletions(quietly: false), hasLanguage);
        _commands.Add("code.references", FindReferences, hasLanguage);
        _commands.Add("code.rename", RenameSymbol, () => CanRefactor);
        _commands.Add("code.format", FormatCode, () => CanRefactor);
        _commands.Add("code.fixes", RequestFixes, () => CanRefactor);
    }

    private void AddBuildCommands()
    {
        var canBuild = () => _workspaceProject is not null && _options.Tooling is not null && _build is null;
        foreach (var operation in Enum.GetValues<BuildOperation>())
            _commands.Add(WordOf(operation), () => StartBuild(operation), canBuild);
        _commands.Add("build.stop", StopBuild, () => _build is not null);
        _commands.Add("build.startup", PickStartupProject, () => _projects.Length > 0);
        _commands.Add("build.configuration", PickConfiguration, () => _workspaceProject is not null);
        _commands.Add("build.framework", PickFramework, () => _frameworks.Length > 0);
        _commands.Add("build.reload", ReloadLanguage, () => _workspaceProject is not null);
    }

    private static string WordOf(BuildOperation operation) => $"build.{operation.ToString().ToLowerInvariant()}";

    private void AddListCommands()
    {
        _commands.Add("list.next", () => MoveListSelection(1));
        _commands.Add("list.previous", () => MoveListSelection(-1));
        _commands.Add("list.pageDown", () => MoveListSelection(_metrics.PopupRows));
        _commands.Add("list.pageUp", () => MoveListSelection(-_metrics.PopupRows));
        _commands.Add("list.accept", () =>
        {
            if (_quick is not null) AcceptQuickItem();
            else AcceptCompletion(_completionIndex);
        });
        _commands.Add("list.cancel", () =>
        {
            if (_quick is not null) CloseQuickPick(accepted: false);
            else ClearLanguagePopup();
        });
        _commands.Add("menu.close", CloseMenus);
        _commands.Add("dialog.accept", AcceptDialog);
        _commands.Add("dialog.close", CloseDialog);
    }

    private void MoveListSelection(int by)
    {
        if (_quick is not null) MoveQuickSelection(by);
        else MoveCompletionSelection(by);
    }

    private void CloseMenus()
    {
        _menu = null;
        _contextMenu = null;
        _redrawRequested = true;
    }

    private void AddFieldCommands()
    {
        foreach (var (name, to) in (ReadOnlySpan<(string, int)>)
            [("left", MoveTo.Left), ("right", MoveTo.Right), ("up", MoveTo.Up), ("down", MoveTo.Down), ("start", MoveTo.Start), ("end", MoveTo.End),
                ("wordLeft", MoveTo.WordLeft), ("wordRight", MoveTo.WordRight), ("textStart", MoveTo.TextStart), ("textEnd", MoveTo.TextEnd)])
        {
            _commands.Add($"field.{name}", () => Act(new EditAction { Kind = EditKind.Move, To = (byte)to }));
            _commands.Add($"field.{name}{SelectSuffix}", () => Act(new EditAction { Kind = EditKind.Move, To = (byte)to, Select = true }));
        }

        foreach (var (name, kind) in (ReadOnlySpan<(string, int)>)
            [("backspace", EditKind.Backspace), ("delete", EditKind.Delete), ("deleteWordLeft", EditKind.BackspaceWord), ("deleteWordRight", EditKind.DeleteWord),
                ("selectAll", EditKind.SelectAll), ("undo", EditKind.Undo), ("redo", EditKind.Redo)])
            _commands.Add($"field.{name}", () => Act(new EditAction { Kind = (byte)kind }));

        _commands.Add("field.copy", () => Take(EditKind.Copy));
        _commands.Add("field.cut", () => Take(EditKind.Cut));
        _commands.Add("field.paste", PasteIntoField);
        _commands.Add("field.submit", () => _editor.Interface.SubmitFocused());
        _commands.Add("field.newLine", () => _editor.Interface.TypeText("\n"u8));
        _commands.Add("field.next", () => _editor.Interface.Navigate(Way.Next));
        _commands.Add("field.previous", () => _editor.Interface.Navigate(Way.Previous));
        _commands.Add("field.cancel", FocusEditor);

        void Act(EditAction action) => _editor.Interface.TextAction(action);

        void Take(int kind)
        {
            var taken = _editor.Interface.TextAction(new EditAction { Kind = (byte)kind });
            if (taken.Len > 0) _context.ClipboardText = taken.ToString();
        }
    }

    private unsafe void PasteIntoField()
    {
        // A field is one line, and what is pasted into it becomes one.
        var text = Encoding.UTF8.GetBytes(_context.ClipboardText.ReplaceLineEndings(" "));
        fixed (byte* bytes = text) _editor.Interface.TextAction(new EditAction { Kind = EditKind.Paste, Text = new Str(bytes, (nuint)text.Length) });
    }
}
