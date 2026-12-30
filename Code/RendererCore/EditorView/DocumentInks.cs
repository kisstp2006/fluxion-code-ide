// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Commands;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.EditorCore.Languages;
using Fluxion.Code.EditorCore.Text;

namespace Fluxion.Code.RendererCore.EditorView;

/// <summary>What every view of a document shows in it. All of it follows the edits; what is switched off is not kept.</summary>
internal sealed class DocumentInks
{
    /// <summary>A long text is read for its colours over several frames.</summary>
    private const int LettersPerFrame = 250_000;

    private readonly EditorBuffer _buffer;
    private List<InkRange> _syntax = [];
    /// <summary>The runs before the last ones, whose room the next ones take.</summary>
    private List<InkRange> _former = [];
    private int _depthsTabWidth;
    private LanguageDefinition? _colorsOf, _bracketsOf;

    public DocumentInks(EditorBuffer buffer)
    {
        _buffer = buffer;
        buffer.Changed += change =>
        {
            InkRange.Follow(_syntax, change, extendsWord: change.Inserted > 0 && char.IsLetterOrDigit(buffer[change.Start]));
            InkRange.Follow(Marks, change, extendsWord: false);
            Insets?.Follow(change);
            Depths?.Follow(change);
            Brackets?.Follow(change);
        };
    }

    /// <summary>Told which lines have other colours, from the first to the last.</summary>
    public event Action<int, int>? Recolored;
    /// <summary>Told which lines have squares in them that had none, from the first to the last.</summary>
    public event Action<int, int>? InsetsFound;

    /// <summary>Whether the whole text was read for what is drawn in it.</summary>
    public bool IsRead => Insets?.IsRead ?? true;

    public List<InkRange> Syntax => _syntax;
    public List<InkRange> Marks { get; } = [];
    public IReadOnlyList<LineChange> Changes { get; set; } = [];
    /// <summary>The lines with a bookmark, in their order. Who keeps them has them follow the edits.</summary>
    public int[] Bookmarks { get; set; } = [];

    /// <summary>Finds and writes the colours of the document's language.</summary>
    public ColorReader? Colors { get; private set; }
    /// <summary>The squares before the colours in the code.</summary>
    public Insets? Insets { get; private set; }
    public LineDepths? Depths { get; private set; }
    public BracketDepths? Brackets { get; private set; }

    public void SetSyntax(IEnumerable<InkRange> ranges)
    {
        InkRange.Read(ranges, _buffer.Length, _former);
        (_syntax, _former) = (_former, _syntax);
        var (most, same, sameEnd) = (Math.Min(_syntax.Count, _former.Count), 0, 0);
        while (same < most && _syntax[same] == _former[same]) same++;
        if (same == _syntax.Count && same == _former.Count) return;
        while (sameEnd < most - same && _syntax[^(sameEnd + 1)] == _former[^(sameEnd + 1)]) sameEnd++;
        var (start, end) = (_buffer.Length, 0);
        foreach (var ranked in (ReadOnlySpan<List<InkRange>>)[_syntax, _former])
        {
            if (ranked.Count == same + sameEnd) continue;
            start = Math.Min(start, ranked[same].Start);
            end = Math.Max(end, ranked[^(sameEnd + 1)].End);
        }

        Recolored?.Invoke(_buffer.LineAt(start), _buffer.LineAt(end));
    }

    /// <summary>Keeps what is shown, and lets go of what is not.</summary>
    public void Keep(CodeViewOptions options, EditingRules rules)
    {
        if (options.HeaderLines == 0) Depths = null;
        else if (Depths is null || _depthsTabWidth != rules.IndentationWidth)
            (Depths, _depthsTabWidth) = (new LineDepths(_buffer, rules.IndentationWidth), rules.IndentationWidth);

        var colored = options.ShowColors && rules.Language is { Colors.Length: > 0 } ? rules.Language : null;
        if (!ReferenceEquals(_colorsOf, colored))
        {
            _colorsOf = colored;
            Colors = colored is null ? null : new ColorReader(colored.Colors);
            Insets = Colors is null ? null : new Insets(_buffer, Colors);
        }

        if (Insets?.ReadOn(LettersPerFrame) is var (first, last)) InsetsFound?.Invoke(first, last);

        var bracketed = (options.ColorBrackets || options.ShowBracketLine) && rules.Language is { HasBrackets: true } ? rules.Language : null;
        if (ReferenceEquals(_bracketsOf, bracketed)) return;
        _bracketsOf = bracketed;
        Brackets = bracketed is null ? null : new BracketDepths(_buffer, bracketed);
    }
}
