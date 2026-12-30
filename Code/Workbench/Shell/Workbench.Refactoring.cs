// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Tooling.Contracts;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>What the C# service changes in code, and finds to be changed.</summary>
public sealed partial class Workbench
{
    /// <summary>The reply whose fixes are in the list, to pick from by.</summary>
    private long? _fixes;
    private CancellationTokenSource? _refactorStop;

    private bool CanRefactor => CanEdit && _host is not null && IsCSharp(ActiveTab!.Document);

    /// <summary>Asks for something that may have to compile every project first. A newer such question gives this one up.</summary>
    private void AskLong(LanguageRequest request, string activity, Action<LanguageReply> answered)
    {
        if (_host is not { } host) return;
        var stop = Renew(ref _refactorStop, host.Token);
        BeginActivity(activity);
        _ = Ask();

        async Task Ask()
        {
            await AskHost(host, request, reply => { if (!stop.IsCancellationRequested) answered(reply); }, stop, LoadTimeout).ConfigureAwait(false);
            Post(() => EndActivity(activity));
        }
    }

    private string? NameAtCaret()
    {
        var buffer = _editor.Document.Buffer;
        var (start, end) = buffer.WordAt(buffer.Caret);
        var word = buffer.TextIn(start, end - start);
        return IsIdentifier(word) ? word : null;
    }

    private static bool IsIdentifier(string text) => text.Length > 0 && !char.IsDigit(text[0]) && text.All(IsWordLetter);

    private void FindReferences()
    {
        if (NameAtCaret() is not { } name)
        {
            Notify(Tones.Plain, "note.noResult");
            return;
        }

        ClearLanguagePopup();
        AskLong(CaptureRequest(LanguageOperation.References, ActiveTab!.Document.Path), Word("status.references"), reply =>
        {
            if (reply.References.Length == 0) Notify(Tones.Plain, "note.noResult");
            else ShowReferences(_locale.Format("references.title", name, reply.References.Length,
                reply.References.DistinctBy(item => item.Location.Path, StringComparer.OrdinalIgnoreCase).Count()), reply.References);
        });
    }

    private void RenameSymbol()
    {
        if (NameAtCaret() is not { } name)
        {
            Notify(Tones.Plain, "note.noResult");
            return;
        }

        var request = CaptureRequest(LanguageOperation.Rename, ActiveTab!.Document.Path) with { KeepsFormerNames = _settings.IsOn("fluxion.keepFormerNames") };
        Ask(new Question(_locale.Format("dialog.renameTitle", name), Word("dialog.renameHint"),
            [new Answer("dialog.rename", () => Rename(request, name, _dialogName.Trim()), IsPrimary: true)],
            to => !IsIdentifier(to.Trim()) ? "dialog.badName" : to.Trim() == name ? "dialog.sameName" : null), name);
    }

    private void Rename(LanguageRequest request, string from, string to) => AskLong(request with { Name = to }, Word("status.renaming"), reply =>
    {
        object? former = reply.FormerNames switch { [] => null, [var name] => name, var names => names.Length };
        // One file is seen at a glance; more of them, or new errors, are looked at first.
        if (reply is { Changes.Length: <= 1, NewErrors: 0 })
            ApplyChanges(reply.Changes, (places, files) =>
            {
                if (former is not null) Notify(Tones.Good, "changes.formerNames", former);
                else SayChanged(places, files);
            });
        else
        {
            var title = _locale.Format("changes.rename", from, to, reply.Changes.Sum(change => change.Edits.Length), reply.Changes.Length);
            if (former is not null) title += $"  {_locale.Format("changes.formerNames", former)}";
            PreviewChanges(reply.NewErrors > 0 ? $"{title}  {_locale.Format("changes.errors", reply.NewErrors)}" : title, reply.Changes, reply.NewErrors > 0);
        }
    });

    /// <summary>Lays out the selection, or the file without one.</summary>
    private void FormatCode()
    {
        var buffer = _editor.Document.Buffer;
        ClearLanguagePopup();
        AskLong(CaptureRequest(LanguageOperation.Format, ActiveTab!.Document.Path) with
        {
            Position = Math.Min(buffer.Anchor, buffer.Caret), Length = Math.Abs(buffer.Anchor - buffer.Caret),
        }, Word("status.formatting"), reply =>
        {
            if (reply.Changes.Length == 0) Notify(Tones.Plain, "changes.formatted");
            else ApplyChanges(reply.Changes, static (_, _) => { });
        });
    }

    private void RequestFixes()
    {
        ClearLanguagePopup();
        var tab = ActiveTab!;
        var buffer = tab.Document.Buffer;
        var (revision, caret) = (tab.Document.Revision, buffer.Caret);
        AskLong(CaptureRequest(LanguageOperation.Fixes, tab.Document.Path) with
        {
            Position = Math.Min(buffer.Anchor, buffer.Caret), Length = Math.Abs(buffer.Anchor - buffer.Caret),
        }, Word("status.fixes"), reply =>
        {
            if (ActiveTab != tab || tab.Document.Revision != revision || buffer.Caret != caret) return;
            if (reply.Fixes.Length == 0)
            {
                Notify(Tones.Plain, "note.noFixes");
                return;
            }

            CloseCompletions();
            _fixes = reply.Id;
            _completions = [.. reply.Fixes.Select((title, index) => new CodeCompletion(index, title.ReplaceLineEndings(" "), string.Empty, null, null))];
            _redrawRequested = true;
        });
    }

    private void ApplyFix(long list, int item) => AskLong(CaptureRequest(LanguageOperation.Fix, ActiveTab!.Document.Path) with { Subject = list, Item = item },
        Word("status.changing"), reply => ApplyChanges(reply.Changes, (places, files) =>
        {
            if (files > 1) SayChanged(places, files);
        }));
}
