// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Commands;
using Fluxion.Code.EditorCore.Text;
using Fluxion.Platform;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

public sealed partial class Workbench
{
    /// <summary>Longer texts are copied without their colours, which would take many times as much.</summary>
    private const int MostColoredCharacters = 200_000;
    private const int LongestCopiedLabel = 100;

    private void AddClipboardCommands()
    {
        _commands.Add("text.copy", () => CopyText(cut: false), () => IsEditorShown);
        _commands.Add("text.cut", () => CopyText(cut: true), () => CanEdit);
        _commands.Add("text.paste", () => PasteText(_copied.Meant(ClipboardText())), () => CanEdit);
        _commands.Add("text.pasteHistory", PickCopied, () => CanEdit && _copied.Entries.Count > 0);
    }

    /// <summary>Copies the selection, or the whole line without one.</summary>
    private void CopyText(bool cut)
    {
        var buffer = _editor.Document.Buffer;
        var isLine = !buffer.HasSelection && buffer.OtherCarets.All(static caret => caret.IsEmpty);
        var pieces = CopiedText.Pieces(buffer, _settings.IsOn("editing.trimCopied"));
        var written = CopiedText.Join(buffer, pieces);
        Copy(CopiedText.Join(buffer, CopiedText.Pieces(buffer, trims: false)), written,
            _settings.IsOn("editing.copyColors") && written.Length <= MostColoredCharacters ? _editor.Code.HtmlOf(pieces, _theme.Ground) : null);
        if (cut && isLine) _editor.Code.Perform(EditorCommand.DeleteLines);
        else if (cut) _editor.Code.Insert(string.Empty);
        TextEdited();
    }

    /// <summary>Puts a text on the clipboard, and keeps it for later.</summary>
    /// <param name="written">What other programs get of it, where that is not all.</param>
    private void Copy(string text, string? written = null, string? html = null)
    {
        written ??= text;
        _copied.Add(text, written);
        try { _clipboard.Put(written, html); }
        catch (PlatformException error) { Notify(Tones.Bad, "note.failed", error.Message); }
    }

    /// <summary>What the clipboard has, or nothing while another program does not let go of it.</summary>
    private string ClipboardText()
    {
        try { return _clipboard.Text; }
        catch (PlatformException error)
        {
            Notify(Tones.Bad, "note.failed", error.Message);
            return string.Empty;
        }
    }

    private void PasteText(string text)
    {
        if (text.Length == 0) return;
        _editor.Code.Insert(text);
        TextEdited();
    }

    private void PickCopied() => PickFrom("quick.copied", _copied.Entries.Select(text => (Text: text, Label: LabelOf(text), Lines: text.AsSpan().TrimEnd('\n').Count('\n') + 1)),
        copied => (copied.Label, copied.Lines > 1 ? _locale.Format("quick.copiedLines", copied.Lines) : string.Empty), static _ => false, copied =>
        {
            Copy(copied.Text);
            PasteText(copied.Text);
            _recorder?.Replaced(before: 0, after: 0, copied.Text, _editor.Document.Buffer);
        });

    /// <summary>The first line that has a word in it: a bracket alone tells nothing.</summary>
    private static string LabelOf(string text)
    {
        ReadOnlySpan<char> shown = default;
        foreach (var part in text.AsSpan().EnumerateLines())
        {
            if (shown.IsEmpty || HasLetter(part)) shown = part.Trim();
            if (HasLetter(part)) break;
        }

        return shown[..Math.Min(shown.Length, LongestCopiedLabel)].ToString().Replace('\t', ' ');

        static bool HasLetter(ReadOnlySpan<char> line)
        {
            foreach (var letter in line)
                if (char.IsLetterOrDigit(letter)) return true;
            return false;
        }
    }
}
