// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.RendererCore.EditorView;

/// <summary>Where a long line goes on in the next row.</summary>
public enum LineWrapping { Never, Window, Column }

public enum WhitespaceShown { Never, Selection, Always }

/// <summary>What a code view shows. Lengths are in pixels at a scale of one.</summary>
public sealed record CodeViewOptions
{
    public ushort FontSize { get; init; } = 14;
    public float LineSpacing { get; init; } = 1.2f;
    /// <summary>The line spacing of what is only read, or null for the usual one.</summary>
    public float? ReaderSpacing { get; init; }
    public bool ShowLineNumbers { get; init; } = true;
    public bool ShowIndentGuides { get; init; } = true;
    public bool ShowCurrentLine { get; init; } = true;
    public LineWrapping Wrapping { get; init; }
    public int WrapColumn { get; init; } = 100;
    public WhitespaceShown Whitespace { get; init; }
    /// <summary>The columns a line is drawn after.</summary>
    public IReadOnlyList<int> Rulers { get; init; } = [];
    /// <summary>Whether there is a line where the file says that its lines should end.</summary>
    public bool ShowFileRuler { get; init; }
    /// <summary>How many headers of the blocks around the first line stay at the top.</summary>
    public int HeaderLines { get; init; }
    public bool ColorBrackets { get; init; }
    /// <summary>Whether a line joins the brackets around the caret.</summary>
    public bool ShowBracketLine { get; init; }
    /// <summary>Whether colours in the code have a square of theirs before them.</summary>
    public bool ShowColors { get; init; }
    public bool ShowMap { get; init; }
    /// <summary>How many letters of a line the map has room for.</summary>
    public int MapColumns { get; init; } = 100;
    public float MapInset { get; init; } = 6;
    public float PreviewInset { get; init; } = 8;
    public float PreviewRadius { get; init; } = 6;
    public int WheelLines { get; init; } = 3;
    public int MinimumLineNumberDigits { get; init; } = 3;
    public float ScrollbarWidth { get; init; } = 12;
    public float ScrollbarInset { get; init; } = 3;
    public float MinimumThumbLength { get; init; } = 24;
    public float CaretWidth { get; init; } = 2;
    public float ChangeWidth { get; init; } = 3;
    /// <summary>The letters of the icon font beside a line that can be folded, and one that is.</summary>
    public string OpenIcon { get; init; } = string.Empty;
    public string FoldedIcon { get; init; } = string.Empty;
    public TimeSpan MultipleClickInterval { get; init; } = TimeSpan.FromMilliseconds(400);
}
