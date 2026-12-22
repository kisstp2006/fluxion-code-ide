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

        var about = unsaved.Length == 1 ? _locale.Format("dialog.unsavedOne", unsaved[0].Name) : _locale.Format("dialog.unsavedMany", unsaved.Length);
        Ask(new Question(Word("dialog.unsaved"), about,
        [
            new Answer("dialog.save", () => Save(unsaved, then), IsPrimary: true),
            new Answer("dialog.discard", then),
        ]));
    }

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
