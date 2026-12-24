// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Fluxion.Code.EditorCore.Commands;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.EditorCore.Languages;
using Fluxion.Code.EditorCore.Search;
using Fluxion.Code.EditorCore.Text;
using Fluxion.RendererCore.UI;
using FontFace = Fluxion.RendererCore.Fonts.Font;

namespace Fluxion.Code.RendererCore.EditorView;

/// <summary>
/// A document drawn in rows, and only those in view: a frame costs what the window shows, however long the file is.
/// Places are in the surface's pixels. A view keeps its own scroll, folds and carets of each document;
/// the colours are the document's, in all views of it.
/// </summary>
public sealed partial class CodeView : TextSurface
{
    private static readonly ConditionalWeakTable<EditorDocument, DocumentInks> AllInks = [];
    private readonly ConditionalWeakTable<EditorDocument, DocumentView> _views = [];
    private readonly CodeColors _colors = new();
    private IReadOnlyList<TextMatch> _matches = [];
    private int _currentMatch = -1;
    private EditorDocument _document;
    private DocumentView _view;
    private DocumentInks _inks;
    private bool _isActive = true;
    /// <summary>The carets a drag leaves where they are.</summary>
    private CaretRange[] _dragOthers = [];
    private CaretRange _dragMain;
    private (float X, int Row) _boxStart;
    private float _lastTop;
    private float _gutter;
    private Drag _drag;
    private float _dragOffset;
    private float _pointerX;
    private float _pointerY;
    private int _clicks;
    private int _clickOffset;
    private long _clickedAt;
    private string _preedit = string.Empty;
    private int _preeditCaret;

    public CodeView(FontFace face, string id, EditorDocument document, CodeViewOptions? options = null) : base(face, id)
    {
        Options = options ?? new CodeViewOptions();
        _document = document;
        (_view, _inks) = (ViewOf(document), InksOf(document));
    }

    private enum Drag { None, Text, Box, Rows, Columns, Map }

    /// <summary>Another view that is scrolled with this one.</summary>
    public CodeView? Partner { get; set; }

    /// <summary>Whether the document's carets are the ones of this view. Of the views of one document only one is.</summary>
    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive == value) return;
            if (!value) KeepCarets();
            _isActive = value;
            if (value) ReturnCarets();
        }
    }

    private CaretRange MainCaret => _isActive || _view.Carets.Length == 0 ? _document.Buffer.MainCaret : _view.Carets[0];
    private ReadOnlySpan<CaretRange> KeptCarets => _view.Carets.AsSpan(Math.Min(1, _view.Carets.Length));

    private void KeepCarets() => _view.Carets = [_document.Buffer.MainCaret, .. _document.Buffer.OtherCarets];

    private void ReturnCarets()
    {
        if (_view.Carets.Length > 0) _document.Buffer.SetCarets(_view.Carets[0], _view.Carets[1..]);
        _view.Carets = [];
    }

    public CodeViewOptions Options { get; set; }

    /// <summary>How the open document is typed in.</summary>
    public EditingRules Rules { get; set; } = new();

    public EditorDocument Document
    {
        get => _document;
        set
        {
            if (_document == value) return;
            if (_isActive) KeepCarets();
            _document = value;
            (_view, _inks) = (ViewOf(value), InksOf(value));
            if (_isActive) ReturnCarets();
            else if (_view.Carets.Length == 0) KeepCarets();
            _drag = Drag.None;
            _preedit = string.Empty;
        }
    }

    /// <summary>The first line in view, from nought.</summary>
    public int FirstLine => Rows.NearestLineAt((int)_view.Top);

    /// <summary>The line at the top, from nought. What is after the point is how much of it is above.</summary>
    public double TopLine
    {
        get
        {
            var line = FirstLine;
            return line + Math.Clamp((_view.Top - Rows.RowOf(line)) / (double)Rows.RowsOf(line), 0, 1);
        }
    }

    /// <summary>Has a line at the top, or as near to it as it can be.</summary>
    public void ScrollToLine(double line)
    {
        var whole = Math.Clamp((int)line, 0, _document.LineCount - 1);
        _view.Top = Rows.RowOf(whole) + (float)(Math.Clamp(line - whole, 0, 1) * Rows.RowsOf(whole));
        ClampScroll();
    }

    private float TextLeft => Area.X + _gutter;
    private float TextWidth => Math.Max(1, Area.Width - _gutter - _mapWidth - Scaled(Options.ScrollbarWidth));
    private float TextHeight => Math.Max(1, Area.Height - (MostLeft > 0 ? Scaled(Options.ScrollbarWidth) : 0));
    private float RowsInView => TextHeight / Math.Max(1, LineHeight);
    private float MostTop => Rows.RowCount - 1;
    private float MostLeft => IsWrappedToWindow ? 0 : Math.Max(0, (LongestRow + 2) * CharacterWidth - TextWidth);

    // What is drawn from an edit is made before what is measured with it: both follow the text, in this order.
    private DocumentView ViewOf(EditorDocument document) => _views.GetValue(document, static made => new DocumentView(made.Buffer, InksOf(made)));
    private static DocumentInks InksOf(EditorDocument document) => AllInks.GetValue(document, static made => new DocumentInks(made.Buffer));

    public override bool IsOverText(float x, float y) => x >= TextLeft && x < TextLeft + TextWidth && y >= Area.Y && y < Area.Y + TextHeight && !IsOnHeader(x, y);

    public override bool IsOverButton(float x, float y) => IsOnHeader(x, y) || ColorAt(x, y) is not null;

    public bool Perform(EditorCommand command, bool extendSelection = false)
    {
        if (command is EditorCommand.CaretAbove or EditorCommand.CaretBelow) return AddCaret(command == EditorCommand.CaretAbove ? -1 : 1);
        var buffer = _document.Buffer;
        var rows = command switch
        {
            EditorCommand.Up => -1,
            EditorCommand.Down => 1,
            EditorCommand.PageUp => -Math.Max(1, (int)RowsInView - 1),
            EditorCommand.PageDown => Math.Max(1, (int)RowsInView - 1),
            _ => 0,
        };
        _view.Reveal = true;
        if (rows == 0)
        {
            _view.WantedX = null;
            if (command is EditorCommand.LineStart or EditorCommand.LineEnd && MoveInRows(command == EditorCommand.LineEnd, extendSelection)) return true;
            return _document.Perform(command, extendSelection, Rules);
        }

        if (command is EditorCommand.PageUp or EditorCommand.PageDown) _view.Top += rows;
        var count = buffer.OtherCarets.Count + 1;
        if (_view.WantedX?.Length != count) _view.WantedX = null;
        var known = _view.WantedX;
        var wanted = known ?? new float[count];
        buffer.AtEachCaret(index =>
        {
            var piece = PieceWith(buffer.Caret);
            if (known is null) wanted[index] = XIn(piece, buffer.Caret);
            buffer.MoveTo(OffsetByRows(piece.Row, rows, wanted[index]), extendSelection);
            return true;
        });
        _view.WantedX = wanted;
        return true;
    }

    /// <summary>The place so many rows away. Beyond the first and the last row it is the text's start and end.</summary>
    private int OffsetByRows(int from, int by, float wantedX)
    {
        var row = from + by;
        if (row < 0) return 0;
        if (row >= Rows.RowCount && from == Rows.RowCount - 1) return _document.Buffer.Length;
        row = Math.Min(row, Rows.RowCount - 1);
        // An empty row is passed over, down as well as up.
        while (by > 0 && row < Rows.RowCount - 1 && Rows.LineAt(row) is null) row++;
        return OffsetIn(NearestPiece(row), wantedX, nearest: true);
    }

    /// <summary>One more caret, a row above the highest or below the lowest.</summary>
    private bool AddCaret(int by)
    {
        var buffer = _document.Buffer;
        CaretRange[] all = [buffer.MainCaret, .. buffer.OtherCarets];
        var outer = by < 0 ? all.MinBy(static caret => caret.Caret) : all.MaxBy(static caret => caret.Caret);
        var from = PieceWith(outer.Caret).Row;
        if (from + by < 0 || from + by >= Rows.RowCount) return false;
        var offset = OffsetByRows(from, by, XOf(all[0].Caret));
        buffer.SetCarets(new CaretRange(offset, offset), all);
        _view.Reveal = true;
        return true;
    }

    public bool Insert(string text)
    {
        _view.WantedX = null;
        _view.Reveal = true;
        return _document.Insert(text);
    }

    /// <summary>Puts in a character from the keyboard.</summary>
    public bool Type(string character)
    {
        _view.WantedX = null;
        _view.Reveal = true;
        return _document.Type(character, Rules);
    }

    public bool Replace(int start, int length, string text)
    {
        _view.WantedX = null;
        _view.Reveal = true;
        return _document.Replace(start, length, text);
    }

    public bool ReplaceAll(IEnumerable<(int Start, int Length, string Text)> edits, int caret)
    {
        _view.WantedX = null;
        _view.Reveal = true;
        return _document.ReplaceAll(edits, caret);
    }

    public void Select(int anchor, int caret)
    {
        _document.Buffer.Select(anchor, caret);
        _view.WantedX = null;
        _view.Reveal = true;
    }

    /// <summary>Goes to where another view of the document is.</summary>
    public void ScrollTo(CodeView other)
    {
        _view.Folds.Clear();
        _view.Folds.AddRange(other._view.Folds);
        _view.RowsChanged();
        var row = (int)other._view.Top;
        (_view.Top, _view.Left) = (PieceWith(other.NearestPiece(row).Start).Row + other._view.Top - row, other._view.Left);
    }

    /// <summary>Takes over how another view has a document: its scroll, its folds and its carets.</summary>
    public void TakeView(CodeView other, EditorDocument document)
    {
        var (to, from) = (ViewOf(document), other.ViewOf(document));
        to.Folds.Clear();
        to.Folds.AddRange(from.Folds);
        to.RowsChanged();
        (to.Top, to.Left) = (from.Top, from.Left);
        to.Carets = other._isActive && other._document == document ? [document.Buffer.MainCaret, .. document.Buffer.OtherCarets] : [.. from.Carets];
    }

    /// <summary>Where the caret of this view is in a document, shown or not.</summary>
    public int CaretIn(EditorDocument document) => _isActive && _document == document ? document.Buffer.Caret : ViewOf(document).Carets is [var caret, ..] ? caret.Caret : document.Buffer.Caret;

    /// <summary>Puts the caret of this view somewhere in a document that need not be shown yet.</summary>
    public void Place(EditorDocument document, int offset)
    {
        if (_isActive && _document == document) document.Buffer.Select(offset, offset);
        var view = ViewOf(document);
        view.Carets = [new CaretRange(offset, offset)];
        view.Reveal = view.RevealInMiddle = true;
    }

    /// <summary>Lets go of what it kept of a document that it does not show any more.</summary>
    public void Forget(EditorDocument document)
    {
        if (document == _document || !_views.TryGetValue(document, out var view)) return;
        view.Leave();
        _views.Remove(document);
    }

    /// <summary>Lets go of everything, as nothing is shown in it any more.</summary>
    internal void Leave()
    {
        foreach (var (_, view) in _views) view.Leave();
        _views.Clear();
        if (_mapPicture is { } picture) Pictures?.Free(picture);
        _mapPicture = null;
        _mapSize = default;
    }

    /// <summary>Selects a place that was asked for from elsewhere, and leaves room around it.</summary>
    public void Show(int anchor, int caret)
    {
        Select(anchor, caret);
        _view.RevealInMiddle = true;
    }

    /// <summary>What an input method is composing: shown at the caret, and not yet the document's.</summary>
    public void SetPreedit(string text, int caret)
    {
        _preedit = _document.IsReadOnly ? string.Empty : text;
        _preeditCaret = Math.Clamp(caret, 0, _preedit.Length);
        _view.Reveal = true;
    }

    /// <summary>What a frame shows as found, and which of them is the one stepped to.</summary>
    public void SetMatches(IReadOnlyList<TextMatch> matches, int current = -1) => (_matches, _currentMatch) = (matches, current);

    /// <summary>The theme's colours of code, by their names in it.</summary>
    public void SetColors(IReadOnlyDictionary<string, Color> colors) => _colors.SetTheme(colors);

    /// <summary>Which of the theme's colours each classification takes.</summary>
    public void SetSyntax(IReadOnlyDictionary<string, string> colorNames) => _colors.SetSyntax(colorNames);

    public void SetClassifications(EditorDocument document, IEnumerable<SourceClassification> classifications) =>
        InksOf(document).SetSyntax(classifications.Select(item => new InkRange(item.Start, item.Start + item.Length, _colors.SlotOf(item.Name))));

    /// <summary>Pieces of the document in the colours they are shown in, for other programs.</summary>
    public string HtmlOf(IReadOnlyList<(int Start, int End)> pieces, Color ground)
    {
        var (syntax, runs) = (_inks.Syntax, new List<ColoredRun>());
        for (var index = InkRange.FirstEndingAfter(syntax, pieces[0].Start); index < syntax.Count && syntax[index].Start < pieces[^1].End; index++)
            runs.Add(new ColoredRun(syntax[index].Start, syntax[index].End, _colors[syntax[index].Ink]));
        return ColoredHtml.Write(_document.Buffer, pieces, runs, _textColor, ground, Options.FontSize);
    }

    public void SetMarks(EditorDocument document, IEnumerable<CodeMark> marks) =>
        InkRange.Read(marks.Select(mark => new InkRange(mark.Start, mark.Start + mark.Length, (byte)mark.Kind)),
            document.Buffer.Length, InksOf(document).Marks);

    /// <summary>Which lines are not as they were committed: they get a mark beside their numbers.</summary>
    public void SetChanges(EditorDocument document, IReadOnlyList<LineChange> changes) => InksOf(document).Changes = changes;

    public override void Wheel(float x, float y)
    {
        _view.Top -= y * Options.WheelLines;
        _view.Left += x * Options.WheelLines * CharacterWidth;
        ClampScroll();
    }

    public override void Press(float x, float y, bool extendSelection) => Press(x, y, extendSelection, addsCaret: false);

    /// <param name="addsCaret">Leaves the carets there are, and puts one more; with the selection extended, one in each row on the way.</param>
    public void Press(float x, float y, bool extendSelection, bool addsCaret)
    {
        if (LineHeight <= 0) return;
        _dragOthers = [];
        (_pointerX, _pointerY) = (x, y);
        if (RowsThumb() is { } rows && x >= rows.X)
        {
            _drag = Drag.Rows;
            _dragOffset = y >= rows.Y && y < rows.Y + rows.Height ? y - rows.Y : rows.Height / 2;
            DragTo(x, y);
            return;
        }

        if (ColumnsThumb() is { } columns && y >= columns.Y && x >= TextLeft)
        {
            _drag = Drag.Columns;
            _dragOffset = x >= columns.X && x < columns.X + columns.Width ? x - columns.X : columns.Width / 2;
            DragTo(x, y);
            return;
        }

        if (PressMap(x, y) || PressHeader(x, y) || PressFold(x, y)) return;
        if (addsCaret && extendSelection)
        {
            _drag = Drag.Box;
            _boxStart = (XOf(_document.Buffer.Caret), PieceWith(_document.Buffer.Caret).Row);
            SelectBox();
            return;
        }

        if (addsCaret) _dragOthers = [_document.Buffer.MainCaret, .. _document.Buffer.OtherCarets];
        var offset = NearestOffset(x, y);
        var repeated = offset == _clickOffset && Stopwatch.GetElapsedTime(_clickedAt) <= Options.MultipleClickInterval;
        _clicks = extendSelection || !repeated ? 1 : _clicks % 3 + 1;
        _clickOffset = offset;
        _clickedAt = Stopwatch.GetTimestamp();
        _drag = Drag.Text;
        SelectTo(offset, extendSelection);
    }

    public override void DragTo(float x, float y)
    {
        (_pointerX, _pointerY) = (x, y);
        switch (_drag)
        {
            case Drag.Rows when RowsThumb() is { } thumb:
                _view.Top = (y - _dragOffset - Area.Y) / Math.Max(1, Area.Height - thumb.Height) * MostTop;
                ClampScroll();
                break;
            case Drag.Columns when ColumnsThumb() is { } thumb:
                _view.Left = (x - _dragOffset - TextLeft) / Math.Max(1, TextWidth - thumb.Width) * MostLeft;
                ClampScroll();
                break;
            case Drag.Map:
                _view.Top = _map.TopFor(y - Area.Y - _dragOffset);
                ClampScroll();
                break;
            case Drag.Text:
                SelectTo(NearestOffset(x, y), extendSelection: true);
                break;
            case Drag.Box:
                SelectBox();
                break;
        }
    }

    /// <summary>Selects from the box's corner to the pointer, in each row between them.</summary>
    private void SelectBox()
    {
        var to = Math.Clamp(RowAt(_pointerY), 0, Rows.RowCount - 1);
        var x = _pointerX - TextLeft + _view.Left;
        var carets = new List<CaretRange>();
        for (var row = _boxStart.Row; ; row += Math.Sign(to - row))
        {
            if (PieceAt(row) is { } piece) carets.Add(new CaretRange(OffsetIn(piece, _boxStart.X, nearest: true), OffsetIn(piece, x, nearest: true)));
            if (row == to) break;
        }

        if (carets.Count > 0) _document.Buffer.SetCarets(carets[^1], carets);
        _view.WantedX = null;
    }

    public override void Release() => _drag = Drag.None;

    /// <summary>Where a character starts, whether or not it is in view.</summary>
    public (float X, float Y) PointAt(int offset)
    {
        var piece = PieceWith(offset);
        return (TextLeft + XIn(piece, offset) - _view.Left, Area.Y + (piece.Row - _view.Top) * LineHeight);
    }

    private int RowAt(float y) => (int)MathF.Floor((y - Area.Y) / LineHeight + _view.Top);

    /// <summary>The character under a point, or null where there is none.</summary>
    public int? OffsetAtPoint(float x, float y)
    {
        if (LineHeight <= 0 || !IsOverText(x, y)) return null;
        if (RowAt(y) is var row && row >= Rows.RowCount || PieceAt(row) is not { } piece) return null;
        var offset = OffsetIn(piece, x - TextLeft + _view.Left, nearest: false);
        return offset < piece.End ? offset : null;
    }

    private void SelectTo(int offset, bool extendSelection)
    {
        // The others went with the first press, and are where they were again.
        if (_dragOthers.Length > 0) _document.Buffer.SetCarets(_dragMain, []);
        SelectMainTo(offset, extendSelection);
        _dragMain = _document.Buffer.MainCaret;
        if (_dragOthers.Length > 0) _document.Buffer.SetCarets(_dragMain, _dragOthers);
    }

    private void SelectMainTo(int offset, bool extendSelection)
    {
        var buffer = _document.Buffer;
        _view.WantedX = null;
        if (_clicks < 2)
        {
            buffer.MoveTo(offset, extendSelection);
            return;
        }

        // The word or the line that was clicked stays selected whichever way the drag goes.
        var (from, until) = UnitAt(_clickOffset);
        var (start, end) = UnitAt(offset);
        if (start < from) buffer.Select(until, start);
        else buffer.Select(from, Math.Max(until, end));

        (int Start, int End) UnitAt(int at)
        {
            if (_clicks == 2) return buffer.WordAt(at);
            var line = buffer.LineAt(at);
            return (buffer.LineStart(line), Math.Min(buffer.LineEnd(line) + 1, buffer.Length));
        }
    }

    private int NearestOffset(float x, float y) => OffsetIn(NearestPiece(RowAt(y)), x - TextLeft + _view.Left, nearest: true);

    private void ClampScroll()
    {
        _view.Top = Math.Clamp(_view.Top, 0, MostTop);
        _view.Left = Math.Clamp(_view.Left, 0, MostLeft);
    }

    /// <summary>What the view keeps of one document.</summary>
    private sealed class DocumentView
    {
        public float Top;
        public float Left;
        /// <summary>Where the carets go on to in the next row, from the last to the first.</summary>
        public float[]? WantedX;
        public bool Reveal;
        public bool RevealInMiddle;
        /// <summary>The carets while they are not the document's own, the main one first.</summary>
        public CaretRange[] Carets = [];
        public readonly List<(int First, int Last)> Folds = [];
        public readonly RowMap Rows = new();
        /// <summary>How many lines the rows are made for; nought has them made again.</summary>
        public int MappedLines;
        /// <summary>Goes up when the lines come to be in other rows, but for an edit.</summary>
        public long RowsVersion;
        /// <summary>Where lines go on in the next row, or null while they do not.</summary>
        public LineWraps? Wraps;
        /// <summary>What they are wrapped for.</summary>
        public WrapFit Fit;
        /// <summary>The lines that look different since the map was drawn.</summary>
        public (int First, int Last)? Repainted;
        public int LineCount;
        public IReadOnlyList<LineChange>? Compared;
        public bool IsOld;

        private readonly EditorBuffer _buffer;
        private readonly DocumentInks _inks;

        public DocumentView(EditorBuffer buffer, DocumentInks inks)
        {
            (_buffer, _inks, LineCount) = (buffer, inks, buffer.LineCount);
            inks.Recolored += Repaint;
            inks.InsetsFound += Rewrap;
            buffer.Changed += Follow;
        }

        /// <summary>Follows its document no longer.</summary>
        public void Leave()
        {
            _inks.Recolored -= Repaint;
            _inks.InsetsFound -= Rewrap;
            _buffer.Changed -= Follow;
        }

        private void Rewrap(int first, int last) => Wraps?.Reread(first, last);

        private void Follow(TextChange change)
        {
            // All that is below moves where lines came or went.
            Repaint(_buffer.LineAt(change.Start), _buffer.LineCount == LineCount ? _buffer.LineAt(change.Start + change.Inserted) : int.MaxValue);
            Wraps?.Follow(change);
            FollowFolds(this, _buffer, change);
            for (var index = 0; index < Carets.Length; index++) Carets[index] = Carets[index].After(change);
        }

        public void RowsChanged()
        {
            MappedLines = 0;
            RowsVersion++;
        }

        private void Repaint(int first, int last) =>
            Repainted = Repainted is var (from, until) ? (Math.Min(from, first), Math.Max(until, last)) : (first, last);
    }
}
