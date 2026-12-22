// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.EditorCore.Text;

namespace Fluxion.Code.RendererCore.EditorView;

/// <summary>Lines that are folded away, and rows that are kept empty beside another text's.</summary>
public sealed partial class CodeView
{
    private const float FoldColumns = 2, FoldMarkColumns = 3;

    private FoldRegions Regions => new(_document.Buffer, Math.Max(1, Rules.IndentationWidth));

    /// <summary>Which line is in which row, as of now.</summary>
    private RowMap Rows
    {
        get
        {
            var lines = _document.Buffer.LineCount;
            if (_view.MappedLines == lines) return _view.Rows;
            _view.MappedLines = lines;
            _view.Rows.Build(lines, _view.Compared is null ? _view.Folds : [], EmptyRows());
            return _view.Rows;
        }
    }

    /// <summary>Shows what is not in the other text of a comparison, with the rows of both side by side. Null ends it.</summary>
    /// <param name="isOld">Whether this is the text the changes are from.</param>
    public void SetComparison(EditorDocument document, IReadOnlyList<LineChange>? changes, bool isOld)
    {
        var view = ViewOf(document);
        if (view != _view)
        {
            (view.Compared, view.IsOld, view.MappedLines) = (changes, isOld, 0);
            return;
        }

        // The lines stay where they are, whatever rows come or go above them.
        var row = (int)_view.Top;
        var line = Rows.NearestLineAt(row);
        var within = _view.Top - row;
        (view.Compared, view.IsOld, view.MappedLines) = (changes, isOld, 0);
        _view.Top = Rows.RowOf(line) + within;
        ClampScroll();
        // The text that is typed in leads, and the other goes where it is.
        _lastTop = isOld ? _view.Top : float.NaN;
    }

    private IEnumerable<(int Line, int Count)> EmptyRows()
    {
        foreach (var change in _view.Compared ?? [])
        {
            var (end, missing) = _view.IsOld ? (change.OldEnd, change.NewCount - change.OldCount) : (change.NewEnd, change.OldCount - change.NewCount);
            if (missing > 0) yield return (end, missing);
        }
    }

    public int RowCount => Rows.RowCount;
    public bool CanFold => _view.Compared is null && Regions.Around(CaretLine) is not null;
    public bool HasFolds => _view.Folds.Count > 0;

    public void Fold()
    {
        if (Regions.Around(CaretLine) is { } region) Fold([region]);
    }

    public void FoldAll() => Fold(Regions.All());

    /// <summary>Opens what is folded at the caret's line.</summary>
    public void Unfold() => Unfold(CaretLine);

    public void UnfoldAll()
    {
        _view.Folds.Clear();
        RowsChanged();
    }

    private int CaretLine => _document.Buffer.LineAt(MainCaret.Caret);

    private void Fold(IEnumerable<(int First, int Last)> regions)
    {
        var buffer = _document.Buffer;
        foreach (var region in regions)
            if (!_view.Folds.Contains(region)) _view.Folds.Add(region);
        RowsChanged();
        // No caret is left where it cannot be seen.
        if (IsActive) buffer.SetCarets(OutOfFolds(buffer.MainCaret), buffer.OtherCarets.Select(OutOfFolds).ToArray());

        CaretRange OutOfFolds(CaretRange caret)
        {
            var line = buffer.LineAt(caret.Caret);
            if (Rows.IsShown(line)) return caret;
            var end = buffer.LineEnd(Rows.NearestLineAt(Rows.RowOf(line)));
            return new CaretRange(end, end);
        }
    }

    private void Unfold(int line)
    {
        if (_view.Folds.RemoveAll(fold => fold.First == line) > 0) RowsChanged();
    }

    /// <summary>Opens every fold that hides a line.</summary>
    private void Uncover(int line)
    {
        if (_view.Folds.Count > 0) UncoverFolded(line);
    }

    private void UncoverFolded(int line)
    {
        if (_view.Folds.RemoveAll(fold => fold.First < line && fold.Last >= line) > 0) RowsChanged();
    }

    private void RowsChanged()
    {
        _view.MappedLines = 0;
        ClampScroll();
    }

    private bool IsFolded(int line)
    {
        if (_view.Compared is not null) return false;
        // Asked for each row of a frame.
        foreach (var fold in _view.Folds)
            if (fold.First == line) return true;
        return false;
    }

    /// <summary>Folds or opens what is pressed: the arrow beside a line, or the mark after one that is folded.</summary>
    private bool PressFold(float x, float y)
    {
        if (_view.Compared is not null || Rows.LineAt(RowAt(y)) is not { } line) return false;
        var isOnArrow = x >= TextLeft - FoldColumns * CharacterWidth && x < TextLeft;
        if (IsFolded(line))
        {
            var end = TextLeft + XInLine(line, _document.Buffer.LineEnd(line)) - _view.Left;
            if (!isOnArrow && (x < end || x >= end + (FoldMarkColumns + 1) * CharacterWidth)) return false;
            Unfold(line);
            return true;
        }

        if (!isOnArrow || Regions.EndOf(line) is not { } last) return false;
        Fold([(line, last)]);
        return true;
    }

    private void DrawFoldArrow(int line, float y, bool isPointed)
    {
        var isFolded = IsFolded(line);
        if (!isFolded && (!isPointed || !Regions.StartsAt(line))) return;
        Icon(isFolded ? Options.FoldedIcon : Options.OpenIcon, TextLeft - FoldColumns * CharacterWidth, y, FoldColumns * CharacterWidth, _colors.CurrentLineNumber);
    }

    private void DrawFoldMark(int line, float y)
    {
        if (!IsFolded(line)) return;
        var x = TextLeft + XInLine(line, _document.Buffer.LineEnd(line)) - _view.Left + CharacterWidth / 2;
        var inset = Scaled(3);
        Rectangle(x, y + inset, FoldMarkColumns * CharacterWidth, LineHeight - inset * 2, _colors.Bracket, inset);
        for (var dot = 0; dot < 3; dot++)
            Rectangle(MathF.Round(x + (dot + 0.8f) * CharacterWidth * 0.75f), MathF.Round(y + LineHeight / 2) - 1, Scaled(2), Scaled(2), _colors.CurrentLineNumber);
    }

    /// <summary>Keeps folds on their lines through an edit. One that is edited inside opens.</summary>
    private static void FollowFolds(DocumentView view, EditorBuffer buffer, TextChange change)
    {
        var difference = buffer.LineCount - view.LineCount;
        view.LineCount = buffer.LineCount;
        if (view.Folds.Count == 0) return;
        var first = buffer.LineAt(change.Start);
        var last = buffer.LineAt(change.Start + change.Inserted) - difference;
        var startsLine = change.Start == buffer.LineStart(first);
        var kept = 0;
        for (var index = 0; index < view.Folds.Count; index++)
        {
            var fold = view.Folds[index];
            if (first > fold.Last || first == fold.First && last == first && difference == 0) view.Folds[kept++] = fold;
            else if (last < fold.First || last == fold.First && (first < last || startsLine && change.Removed == 0))
                view.Folds[kept++] = (fold.First + difference, fold.Last + difference);
        }

        view.Folds.RemoveRange(kept, view.Folds.Count - kept);
        view.MappedLines = 0;
    }
}
