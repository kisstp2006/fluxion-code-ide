// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.RendererCore.EditorView;

/// <summary>The colours of code by a theme's names, and which of them a classification takes.</summary>
internal sealed class CodeColors
{
    private readonly Dictionary<string, byte> _slots = new(StringComparer.Ordinal);
    private string[] _names = [];
    private Color[] _syntax = [];
    private IReadOnlyDictionary<string, Color> _theme = new Dictionary<string, Color>();
    private readonly Color[] _depths = new Color[DepthColors];
    /// <summary>After so many depths the colours of brackets start again.</summary>
    private const int DepthColors = 4;

    public Color Selection, CurrentLine, LineNumber, CurrentLineNumber, IndentGuide, Match, CurrentMatch, Bracket, Added, Changed, Deleted, OldLine, NewLine, MissingLine;
    public Color LoneBracket, BracketLine, Ruler, Whitespace, MapView;

    /// <summary>Goes up with every change.</summary>
    public long Version { get; private set; }

    /// <summary>A classification's colour, by its slot. Slot nought is the text's own.</summary>
    public Color this[byte slot] => _syntax[slot - 1];

    /// <summary>A bracket's colour by how many are around it, or of one that closes none.</summary>
    public Color OfDepth(int depth) => depth < 0 ? LoneBracket : _depths[depth % DepthColors];

    public byte SlotOf(string classification) => _slots.GetValueOrDefault(classification);

    public void SetSyntax(IReadOnlyDictionary<string, string> colorNames)
    {
        _names = colorNames.Values.Distinct().ToArray();
        _slots.Clear();
        foreach (var (classification, color) in colorNames) _slots[classification] = (byte)(Array.IndexOf(_names, color) + 1);
        Resolve();
    }

    public void SetTheme(IReadOnlyDictionary<string, Color> colors)
    {
        _theme = colors;
        Selection = colors["selection"];
        CurrentLine = colors["currentLine"];
        LineNumber = colors["lineNumber"];
        CurrentLineNumber = colors["lineNumberCurrent"];
        IndentGuide = colors["indentGuide"];
        Match = colors["match"];
        CurrentMatch = colors["matchCurrent"];
        Bracket = colors["bracket"];
        Added = colors["change.added"];
        Changed = colors["change.changed"];
        Deleted = colors["change.deleted"];
        OldLine = colors["compare.old"];
        NewLine = colors["compare.new"];
        MissingLine = colors["compare.missing"];
        for (var depth = 0; depth < DepthColors; depth++) _depths[depth] = colors[$"depth.{depth + 1}"];
        LoneBracket = colors["depth.none"];
        BracketLine = colors["bracketLine"];
        Ruler = colors["ruler"];
        Whitespace = colors["whitespace"];
        MapView = colors["mapView"];
        Resolve();
    }

    private void Resolve()
    {
        Version++;
        if (_theme.Count > 0) _syntax = Array.ConvertAll(_names, name => _theme[name]);
    }
}
