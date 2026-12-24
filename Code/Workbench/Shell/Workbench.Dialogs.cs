// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>Questions that stop everything else until they are answered.</summary>
public sealed partial class Workbench
{
    private const string NameField = "dialog-name";
    private Question? _dialog;
    private string _dialogName = string.Empty, _dialogStart = string.Empty;

    private sealed record Answer(string Word, Action Run, bool IsPrimary = false, bool IsDanger = false);

    /// <param name="Check">For a question that asks for a name: the word for what is wrong with it, or null.</param>
    private sealed record Question(string Title, string About, Answer[] Answers, Func<string, string?>? Check = null);

    private void Ask(Question question, string name = "")
    {
        CloseMenus();
        CloseQuickPick(accepted: false);
        ClearLanguagePopup();
        _dialog = question;
        _dialogName = _dialogStart = name;
        if (question.Check is null) _editor.Interface.ClearFocus();
        else FillField(NameField, name, FieldFocus.Selected);

        _redrawRequested = true;
    }

    private void CloseDialog()
    {
        _dialog = null;
        FocusEditor();
        _redrawRequested = true;
    }

    private void AnswerDialog(Answer answer)
    {
        if (_dialog?.Check?.Invoke(_dialogName) is not null) return;
        CloseDialog();
        answer.Run();
    }

    private void AcceptDialog()
    {
        if (_dialog is { } question) AnswerDialog(question.Answers.First(answer => answer.IsPrimary || answer.IsDanger));
    }

    private void DrawDialog(Ui ui)
    {
        if (_dialog is not { } question) return;
        var problem = question.Check?.Invoke(_dialogName);
        ui.Dialog("dialog"u8, _text[question.Title], new DialogOptions { Width = _metrics.DialogWidth });
        SayWrapped(ui, question.About);
        if (question.Check is not null)
        {
            var isBad = problem is not null && _dialogName.Length > 0 && _dialogName != _dialogStart;
            ui.TextField(_text[NameField], new TextFieldOptions { Bad = isBad });
            if (isBad) Say(ui, Word(problem!), Inks.Bad);
        }

        ui.Empty(new Declaration { Height = Sizing.Fixed(ui.Sizes.Wide) });
        ui.DialogFoot("dialog-foot"u8);
        Fill(ui);
        foreach (var answer in question.Answers)
            if (ui.Button(_text[answer.Word], _text[Word(answer.Word)], new ButtonOptions
                {
                    Primary = answer.IsPrimary, Danger = answer.IsDanger, Disabled = answer.IsPrimary && problem is not null,
                })) LaterAnswer(answer);
        if (ui.Button("dialog.cancel"u8, _text[Word("dialog.cancel")])) Later(CloseDialog);
        ui.DialogEnd();
    }

    private void LaterAnswer(Answer answer) => Later(() => AnswerDialog(answer));

    /// <summary>Saves or drops unsaved text, and then does what would have lost it.</summary>
    private void AskToSave(DocumentTab[] unsaved, Action then)
    {
        if (unsaved.Length == 0)
        {
            then();
            return;
        }

        // What saves itself is not asked about: only its time has not come yet.
        if (unsaved.Any(SavesUnasked))
        {
            Save([.. unsaved.Where(SavesUnasked)], () => AskToSave([.. unsaved.Where(static tab => tab.Document.IsModified)], then));
            return;
        }

        var about = unsaved.Length == 1 ? _locale.Format("dialog.unsavedOne", unsaved[0].Name) : _locale.Format("dialog.unsavedMany", unsaved.Length);
        Ask(new Question(Word("dialog.unsaved"), about,
        [
            new Answer("dialog.save", () => Save(unsaved, then), IsPrimary: true),
            new Answer("dialog.discard", then),
        ]));
    }

    /// <summary>Asks for a whole path. One that is there already is asked about once more.</summary>
    private void AskForPath(string title, string initial, string accept, Action<string> chosen) => Ask(
        new Question(title, Word("dialog.pathHint"), [new Answer(accept, () =>
        {
            var path = Path.GetFullPath(_dialogName.Trim());
            if (!File.Exists(path)) chosen(path);
            else Ask(new Question(_locale.Format("dialog.replaceTitle", Path.GetFileName(path)), Word("dialog.replaceHint"), [new Answer("dialog.replace", () => chosen(path), IsDanger: true)]));
        }, IsPrimary: true)], static text => CheckPath(text.Trim())), initial);

    private static string? CheckPath(string path) =>
        path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathFullyQualified(path) || Path.GetFileName(path) is var name && (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.'))
            || Directory.Exists(path) ? "dialog.badName" : Directory.Exists(Path.GetDirectoryName(path)) ? null : "dialog.noFolder";

    private void AskForName(string title, string folder, string initial, string accept, Action<string> named) => Ask(
        new Question(title, _locale.Format("dialog.nameHint", folder), [new Answer(accept, () => named(Path.Combine(folder, _dialogName.Trim())), IsPrimary: true)],
            name => CheckName(folder, name.Trim(), initial)), initial);

    private static string? CheckName(string folder, string name, string initial)
    {
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.')) return "dialog.badName";
        if (name == initial) return "dialog.taken";
        // Only the letters' case may change on the way to the same file.
        return Path.Exists(Path.Combine(folder, name)) && !name.Equals(initial, StringComparison.OrdinalIgnoreCase) ? "dialog.taken" : null;
    }
}
