// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.EditorCore.Markdown;

public enum MarkdownKind : byte { Paragraph, Heading, Code, Rule, Picture, TableHead, TableRow }

[Flags]
public enum MarkdownStyle : byte { Plain = 0, Strong = 1, Emphasis = 2, Code = 4, Struck = 8 }

/// <summary>Words that look the same throughout. A line break in them is one that was asked for.</summary>
/// <param name="Link">Where they lead, or null.</param>
/// <param name="Picture">The picture that they stand for, or null.</param>
public readonly record struct MarkdownRun(string Text, MarkdownStyle Style = MarkdownStyle.Plain, string? Link = null, string? Picture = null);

/// <summary>A piece of a Markdown text that has rows to itself. Blocks within lists and quotes know how deep they are, and are otherwise like all others.</summary>
/// <param name="Line">Where it starts in the text, from one.</param>
/// <param name="Cells">Its words. Only the rows of a table have several cells.</param>
public sealed record MarkdownBlock(MarkdownKind Kind, int Line, MarkdownRun[][] Cells)
{
    /// <summary>How high a heading is: one is the highest.</summary>
    public int Level { get; init; }
    public int Lists { get; init; }
    public int Quotes { get; init; }
    /// <summary>What is before an item of a list: a dot, or its number.</summary>
    public string? Marker { get; init; }
    /// <summary>Whether a task is done, or null where it is none.</summary>
    public bool? IsDone { get; init; }
    /// <summary>The language of code, or the file of a picture.</summary>
    public string Source { get; init; } = string.Empty;
}
