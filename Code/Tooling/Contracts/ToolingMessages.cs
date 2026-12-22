// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text.Json.Serialization;

namespace Fluxion.Code.Tooling.Contracts;

/// <summary>
/// A request a line and a reply a line, both JSON. Requests are answered as they are done, in any order, each under
/// its request's id. The texts a request brings are taken in the order the requests were sent.
/// </summary>
public static class ToolingProtocol
{
    public const int Version = 2;
    public const int MaximumMessageCharacters = 8 * 1024 * 1024;
}

public enum LanguageOperation
{
    /// <summary>Loads the target: as it was the last time, if that is known, else as it is.</summary>
    Open,
    /// <summary>Evaluates the target again, and takes over what is another way now.</summary>
    Refresh,
    /// <summary>Files that are not open were written by another program.</summary>
    Reread,
    /// <summary>The compiler's problems and colours.</summary>
    Analyze,
    /// <summary>The problems the project's analyzers find, which take longer.</summary>
    Lint,
    Complete,
    /// <summary>The edits of an entry of an earlier completion.</summary>
    Accept,
    Inspect,
    Signature,
    Definition,
    Outline,
    /// <summary>Gives an earlier request up. It has no reply of its own.</summary>
    Cancel,
}

public enum ProblemSeverity { Info, Warning, Error }
public enum BuildOperation { Restore, Build, Rebuild, Clean, Test, Run }

public sealed record DocumentSnapshot(string Path, long Revision, string Text);
public sealed record SourceLocation(string Path, int Line, int Column);
public sealed record CodeProblem(ProblemSeverity Severity, string Code, string Message, SourceLocation? Location, string? Project);
public sealed record ProjectInfo(string Name, string Path, string Framework, bool Runnable, string[] Documents, string[] References);

/// <param name="Item">The entry's number, to accept it by.</param>
/// <param name="Text">What it writes in place of the word, or null where it has to be accepted to know.</param>
/// <param name="Origin">The namespace that comes with it, if one does.</param>
public sealed record CodeCompletion(int Item, string Label, string Kind, string? Text, string? Origin);

/// <param name="Start">Where the word being completed starts.</param>
/// <param name="Length">How much of the text belongs to it.</param>
/// <param name="IsPartial">Whether there were more entries than are sent: another word may have others.</param>
public sealed record CodeCompletionList(int Start, int Length, bool IsPartial, CodeCompletion[] Items);

public sealed record CodeEdit(int Start, int Length, string Text);
public sealed record CodeSignature(string Before, string[] Parameters, string After);

/// <param name="Start">Where the bracket that opens the call's arguments stands.</param>
public sealed record CodeCall(int Start, CodeSignature[] Signatures, int Signature, int Parameter);

public sealed record CodeColor(int Start, int Length, string Classification);
public sealed record CodeSymbol(string Name, string Kind, SourceLocation Location);
public sealed record ReadOnlySource(string Path, string Text);

public sealed record LanguageRequest(int Version, long Id, LanguageOperation Operation, string Target, string Configuration,
    string? Framework, string? Path, int Position, DocumentSnapshot[] Documents)
{
    public string[] OpenDocuments { get; init; } = [];
    /// <summary>The earlier request this one is about: the one to cancel, or the completion to accept from.</summary>
    public long Subject { get; init; }
    public int Item { get; init; }
    /// <summary>The files to read again.</summary>
    public string[] Files { get; init; } = [];
}

public sealed record LanguageReply(int Version, long Id)
{
    public string? Error { get; init; }
    public bool IsCancelled { get; init; }
    public string[] Messages { get; init; } = [];
    public ProjectInfo[] Projects { get; init; } = [];
    /// <summary>Whether the projects are the ones of the last time, and may be others by now.</summary>
    public bool IsRemembered { get; init; }
    /// <summary>Whether a refresh found everything as it was.</summary>
    public bool IsUnchanged { get; init; }
    public CodeProblem[] Problems { get; init; } = [];
    public CodeCompletionList? Completion { get; init; }
    public CodeEdit[] Edits { get; init; } = [];
    /// <summary>Where the caret goes after the edits, or null for the end of the entry's text.</summary>
    public int? Caret { get; init; }
    public CodeCall? Call { get; init; }
    public CodeColor[] Colors { get; init; } = [];
    public CodeSymbol[] Symbols { get; init; } = [];
    public SourceLocation? Definition { get; init; }
    public ReadOnlySource? GeneratedSource { get; init; }
    public string? Detail { get; init; }
}

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault)]
[JsonSerializable(typeof(LanguageRequest))]
[JsonSerializable(typeof(LanguageReply))]
public sealed partial class ToolingJson : JsonSerializerContext;
