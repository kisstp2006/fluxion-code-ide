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
        AddSolutionCommands();
        AddNewProjectCommands();
        AddProjectCommands();
        AddPackageCommands();
        AddTextCommands();
        AddMacroCommands();
        AddFindCommands();
        AddViewCommands();
        AddLookCommands();
        AddGoCommands();
        AddBuildCommands();
        AddTerminalCommands();
        AddFluxionCommands();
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
            if (ActiveTab is { Found: null, Document.IsUntitled: true } untitled) SaveAs(untitled);
            else Save([ActiveTab!]);
        }, () => ActiveTab is not null);
        _commands.Add("file.saveAs", () => SaveAs(ActiveTab!), () => ActiveTab is { Document.IsReadOnly: false });
        _commands.Add("file.saveAll", () => Save([.. _tabs]), () => _tabs.Exists(static tab => tab.Document.IsModified));
        _commands.Add("file.reload", () => Reload(ActiveTab!), () => ActiveTab is { Document: { IsReadOnly: false, IsUntitled: false } });
        _commands.Add("file.close", () => CloseTab(TargetTab!.Value.Side, TargetTab.Value.Tab), () => TargetTab is not null);
        _commands.Add("file.closeAll", () => CloseTabs([.. AllTabs]), () => AllTabs.Any());
        _commands.Add("file.closeOthers", () =>
        {
            var (side, tab) = TargetTab!.Value;
            CloseTabs([.. side.Tabs.Where(other => other != tab && !other.IsPinned).Select(other => (side, other))]);
        }, () => TargetTab is { Side.Tabs.Count: > 1 });
        _commands.Add("file.pinTab", () => SwitchPin(TargetTab!.Value.Side, TargetTab.Value.Tab), () => TargetTab is not null, () => TargetTab?.Tab.IsPinned == true);
        _commands.Add("file.keepOpen", () => TargetTab!.Value.Tab.IsPreview = false, () => TargetTab?.Tab.IsPreview == true);
        _commands.Add("file.copyPath", CopyTargetPath, hasTarget);
        _commands.Add("file.reveal", RevealTarget, hasTarget);

        _commands.Add("explorer.open", () => RequestTargetOpen(TargetPath!), hasTarget);
        _commands.Add("explorer.newFile", CreateFile, hasWorkspace);
        _commands.Add("explorer.newFolder", CreateFolder, hasWorkspace);
        _commands.Add("explorer.rename", RenameTarget, hasTarget);
        _commands.Add("explorer.delete", DeleteTarget, hasTarget);
        _commands.Add("explorer.copyPath", CopyTargetPath, hasTarget);
        _commands.Add("explorer.reveal", RevealTarget, hasTarget);
        _commands.Add("explorer.refresh", () =>
        {
            RefreshWorkspace();
            RefreshProjects();
        }, hasWorkspace);
        _commands.Add("explorer.collapse", () =>
        {
            if (ShowsSolution) ShownNodes?.CollapseAll();
            else ShownFiles!.CollapseAll();
        }, hasWorkspace);

        _commands.Add("app.settings", ShowSettings, isOn: () => FrontPage is { } page && page == _settingsPage);
        _commands.Add("app.about", ShowAbout, isOn: () => FrontPage is { } page && page == _aboutPage);
        _commands.Add("app.settingsFile", () => OpenUserFile(Settings.FileName, "{\n}\n"), () => _data.UserDirectory is not null);
        _commands.Add("app.keymapFile", () => OpenUserFile(Keymap.FileName, "{\n  \"global\": {\n  },\n  \"text\": {\n  }\n}\n"), () => _data.UserDirectory is not null);
        _commands.Add("app.exit", RequestExit);
        AddTitleCommands();
    }

    private void RequestTargetOpen(string path)
    {
        if (!Directory.Exists(path)) RequestDocumentOpen(path);
        else if (ShowsSolution) ShownNodes?.ToggleFolder(path);
        else if (ShownFiles?.Find(path) is { } folder) ToggleFolder(folder);
    }

    private void CopyTargetPath()
    {
        Copy(TargetPath!);
        Notify(Tones.Good, "note.copied");
    }

    private void RevealTarget()
    {
        try { Places.ShowInFolder(TargetPath!); }
        catch (PlatformException error) { Notify(Tones.Bad, "note.failed", error.Message); }
    }

    private void RequestExit() => AskToSave([.. _tabs.Where(tab => tab.Document.IsModified)], () =>
    {
        var window = _main.Window;
        window.ShouldClose = true;
    });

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

        AddClipboardCommands();
        _commands.Add("code.indentation", PickIndentation, () => CanEdit);
        _commands.Add("text.escape", () =>
        {
            var buffer = _editor.Document.Buffer;
            if (_picked is not null) ClosePicker(keeps: false);
            else if (HasLanguagePopup) ClearLanguagePopup();
            else if (buffer.HasSeveralCarets) buffer.KeepMainCaret();
            else if (_findShown) CloseFind();
            else if (IsZen && buffer.Anchor == buffer.Caret) SetZen(false);
            else _editor.Code.Select(buffer.Caret, buffer.Caret);
        });
    }

    private bool IsEditorShown => _typed.Side.Front?.File is not null;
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
        AddTypedSearchCommands();
        AddSearchDocumentCommands();
    }

    private void AddViewCommands()
    {
        _commands.Add("view.palette", () => OpenQuickPick(CommandKind));
        AddSideBarCommands();
        AddFilterCommands();
        AddTemplateCommands();
        AddMarkdownCommands();
        AddProfileCommands();
        AddPanelCommands();
        _commands.Add("view.theme", PickTheme);
        _commands.Add("view.language", PickLocale);
        _commands.Add("view.zoomIn", () => _settings.Set(FontSizeSetting, _settings.Number(FontSizeSetting) + 1));
        _commands.Add("view.zoomOut", () => _settings.Set(FontSizeSetting, _settings.Number(FontSizeSetting) - 1));
        _commands.Add("view.nextTab", () => StepTab(1), () => _typed.Side.Tabs.Count > 1);
        _commands.Add("view.previousTab", () => StepTab(-1), () => _typed.Side.Tabs.Count > 1);
        _commands.Add("view.recentTab", () => StepRecentTab(1), () => AllTabs.Skip(1).Any());
        _commands.Add("view.leastRecentTab", () => StepRecentTab(-1), () => AllTabs.Skip(1).Any());
    }

    private const string FontSizeSetting = "editor.fontSize";

    private void AddGoCommands()
    {
        var hasLanguage = () => IsEditorShown && _host is not null;
        _commands.Add("go.back", () => StepPlace(_placesBack, _placesForward), () => _placesBack.Count > 0);
        _commands.Add("go.forward", () => StepPlace(_placesForward, _placesBack), () => _placesForward.Count > 0);
        _commands.Add("go.everywhere", () => OpenQuickPick(EveryKind));
        _commands.Add("go.file", () => OpenQuickPick(FileKind));
        _commands.Add("go.line", () => OpenQuickPick(LineKind), () => IsEditorShown);
        _commands.Add("go.symbol", () =>
        {
            RequestOutline();
            OpenQuickPick(SymbolKind);
        }, () => IsEditorShown);
        _commands.Add("go.workspaceSymbol", () => OpenQuickPick(WorkspaceSymbolKind), () => _host is not null);
        _commands.Add("go.recentPlaces", PickRecentPlace, () => _recentPlaces.Count > 0);
        AddMemberCommands();
        AddBookmarkCommands();
        // In a project's file a package is what is gone to.
        _commands.Add("go.definition", () => { if (FrontPage is null && PackageAtHand is { } package) ShowPackages(null, package); else if (!GoToFound()) RequestLanguage(LanguageOperation.Definition); }, () => hasLanguage() || IsEditorShown && ActiveTab is { Found: not null });
        _commands.Add("code.inspect", () => RequestLanguage(LanguageOperation.Inspect), hasLanguage);
        _commands.Add("code.signature", () => RequestCall(quietly: false), hasLanguage);
        _commands.Add("code.complete", () => RequestCompletions(quietly: false), () => CanEdit);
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
        _commands.Add("picker.nextKind", () => StepQuickKind(1), () => _quick is { HasKinds: true });
        _commands.Add("picker.previousKind", () => StepQuickKind(-1), () => _quick is { HasKinds: true });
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
        _commands.Add("field.submit", () =>
        {
            _editor.Interface.SubmitFocused();
            if (_picked is not null) _picked.IsSubmitted = true;
        });
        _commands.Add("field.newLine", () => _editor.Interface.TypeText("\n"u8));
        _commands.Add("field.next", () => _editor.Interface.Navigate(Way.Next));
        _commands.Add("field.previous", () => _editor.Interface.Navigate(Way.Previous));
        _commands.Add("field.cancel", () =>
        {
            ClosePicker(keeps: false);
            FocusEditor();
        });

        void Act(EditAction action) => _editor.Interface.TextAction(action);

        void Take(int kind)
        {
            var taken = _editor.Interface.TextAction(new EditAction { Kind = (byte)kind });
            if (taken.Len > 0) Copy(taken.ToString());
        }
    }

    private unsafe void PasteIntoField()
    {
        // A field is one line, and what is pasted into it becomes one.
        var text = Encoding.UTF8.GetBytes(ClipboardText().ReplaceLineEndings(" "));
        fixed (byte* bytes = text) _editor.Interface.TextAction(new EditAction { Kind = EditKind.Paste, Text = new Str(bytes, (nuint)text.Length) });
    }
}
