// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.EditorCore.Text;

namespace Fluxion.Code.RendererCore.EditorView;

/// <summary>What is said of lines: a message beside the one the caret is in, and the marks of those to come back to.</summary>
public sealed partial class CodeView
{
    private const int MostNoteLetters = 400;
    private ShownNote? _note;

    private sealed record ShownNote(string Text, MarkKind Kind, EditorDocument Document, long Revision, int Line);

    /// <summary>The message beside the line of the caret, until the caret leaves it or the text changes.</summary>
    public string? Note => _note is { } note && note.Document == _document && note.Revision == _document.Revision && note.Line == NotedLine ? note.Text : null;

    private int NotedLine => _document.Buffer.LineAt(MainCaret.Caret);

    public void ShowNote(string text, MarkKind kind)
    {
        var line = text.ReplaceLineEndings(" ");
        _note = new ShownNote(line.Length > MostNoteLetters ? line[..MostNoteLetters] : line, kind, _document, _document.Revision, NotedLine);
    }

    public void HideNote() => _note = null;

    /// <summary>Has every view of a document show which of its lines have a bookmark. The lines are in their order.</summary>
    public static void SetBookmarks(EditorDocument document, int[] lines) => InksOf(document).Bookmarks = lines;

    private void DrawNote()
    {
        if (Note is null)
        {
            _note = null;
            return;
        }

        var row = Rows.RowOf(_note!.Line) + Rows.RowsOf(_note.Line) - 1;
        if (row < _firstRow || row > _lastRow || PieceAt(row) is not { } piece) return;
        var (y, inset, color) = (RowY(row), Scaled(1), _markColors[(int)_note.Kind]);
        var width = MathF.Min(_note.Text.Length * CharacterWidth + CharacterWidth * 2, TextWidth);
        // Where the line goes on to the right edge the message lies over its end.
        var x = MathF.Max(TextLeft, MathF.Min(TextLeft + XIn(piece, piece.End) - _view.Left + CharacterWidth * 2, TextLeft + TextWidth - width));
        Rectangle(x, y + inset, width, LineHeight - inset * 2, _groundColor, Scaled(3));
        Rectangle(x, y + inset, width, LineHeight - inset * 2, color with { A = NoteGround }, Scaled(3));
        x += CharacterWidth;
        Text(_note.Text, ref x, y, color);
    }

    private const float NoteGround = 0.14f;

    /// <summary>The marks behind the numbers of the lines with a bookmark.</summary>
    private void DrawBookmarks()
    {
        var bookmarks = _inks.Bookmarks;
        if (bookmarks.Length == 0) return;
        var (left, inset) = (Area.X + Scaled(2), Scaled(1));
        var right = TextLeft - (FoldColumns + 0.5f) * CharacterWidth;
        for (var index = Math.Max(0, Array.BinarySearch(bookmarks, Rows.NearestLineAt(_firstRow)) is var at && at < 0 ? ~at : at); index < bookmarks.Length; index++)
        {
            var line = bookmarks[index];
            if (line >= _document.LineCount) return;
            var row = Rows.RowOf(line);
            if (row > _lastRow) return;
            Rectangle(left, RowY(row) + inset, right - left, LineHeight - inset * 2, _markColors[(int)MarkKind.Info] with { A = BookmarkGround }, Scaled(3));
        }
    }

    private const float BookmarkGround = 0.35f;
}
