// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.EditorCore.Languages;

/// <summary>A run of a text and what it is, in UTF-16 offsets.</summary>
public readonly record struct SourceClassification(int Start, int Length, string Name);

/// <summary>What the editor knows of a language without a compiler: read from a data file.</summary>
/// <remarks>The JSON reader keeps a default only where it can set the property later, so these are not init-only.</remarks>
public sealed record LanguageDefinition
{
    public required string Name { get; init; }
    /// <summary>What it is called elsewhere, as by the code in a Markdown text.</summary>
    public string[] OtherNames { get; set; } = [];
    public string[] Extensions { get; set; } = [];
    public string[] FileNames { get; set; } = [];
    public string Icon { get; set; } = "file";
    /// <summary>The colour of its files' icon, by a theme's code colour.</summary>
    public string? IconColor { get; set; }
    public string? LineComment { get; set; }
    public string? BlockCommentStart { get; set; }
    public string? BlockCommentEnd { get; set; }
    /// <summary>What a statement ends with. Without one a line is one.</summary>
    public string? StatementEnd { get; set; }
    public string Quotes { get; set; } = string.Empty;
    /// <summary>Quotes that go on past the line's end.</summary>
    public string MultilineQuotes { get; set; } = string.Empty;
    /// <summary>Marks of several quotes, between which a text is as it stands.</summary>
    public string[] LongQuotes { get; set; } = [];
    /// <summary>Marks that end with a quote, after which a text is as it stands until that quote, and may go on past the line's end.</summary>
    public string[] PlainQuotes { get; set; } = [];
    /// <summary>Whether its brackets come in twos. In plain text they need not.</summary>
    public bool HasBrackets { get; set; } = true;
    /// <summary>The words that name what has declarations in it, as a class does.</summary>
    public string[] Containers { get; set; } = [];
    /// <summary>Those of them that name a type also where it has no body.</summary>
    public string[] BodylessTypes { get; set; } = [];
    /// <summary>How the tests of a type are called, with "{0}" for its name.</summary>
    public string[] TestNames { get; set; } = [];
    public ColorForm[] Colors { get; set; } = [];
    public string[] Keywords { get; set; } = [];
    public string[] Types { get; set; } = [];
    /// <summary>A quoted word before a colon is a name, as in JSON.</summary>
    public bool QuotedNames { get; set; }
    /// <summary>Tags in angle brackets, as in XML.</summary>
    public bool Tags { get; set; }
    /// <summary>Whether it can be shown as it is read, beside its text.</summary>
    public bool HasPreview { get; set; }
}
