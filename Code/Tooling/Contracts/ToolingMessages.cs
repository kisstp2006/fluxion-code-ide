// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace Fluxion.Code.Tooling.Contracts;

/// <summary>
/// A request a line and a reply a line, both JSON. Requests are answered as they are done, in any order, each under
/// its request's id. The texts a request brings are taken in the order the requests were sent.
/// </summary>
public static class ToolingProtocol
{
    public const int Version = 9;
    public const int MaximumMessageCharacters = 8 * 1024 * 1024;
}

public enum LanguageOperation
{
    /// <summary>Loads the target: as it was the last time, if that is known, else as it is.</summary>
    Open,
    /// <summary>Evaluates the target again, and takes over what is another way now.</summary>
    Refresh,
    /// <summary>The changes of files that change what is in a solution.</summary>
    ChangeSolution,
    /// <summary>A question about packages, which has its own kinds.</summary>
    Packages,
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
    /// <summary>What all of the projects declare that fits a name.</summary>
    Symbols,
    /// <summary>What tests the type at a place, or what is tested by it.</summary>
    Tests,
    /// <summary>Every place a symbol is named in.</summary>
    References,
    /// <summary>The changes that give a symbol another name.</summary>
    Rename,
    /// <summary>The changes that lay a file, or a part of it, out by the project's rules.</summary>
    Format,
    /// <summary>What can be done about the problems at a place, and other ways to write what stands there.</summary>
    Fixes,
    /// <summary>The changes of an entry of an earlier list of fixes.</summary>
    Fix,
    /// <summary>Gives an earlier request up. It has no reply of its own.</summary>
    Cancel,
}

public enum ProblemSeverity { Info, Warning, Error }
public enum BuildOperation { Restore, Build, Rebuild, Clean, Test, Run }

public sealed record DocumentSnapshot(string Path, long Revision, string Text);
public sealed record SourceLocation(string Path, int Line, int Column);
public sealed record CodeProblem(ProblemSeverity Severity, string Code, string Message, SourceLocation? Location, string? Project);
public sealed record ProjectInfo(string Name, string Path, string Framework, bool Runnable, string[] Documents, string[] References)
{
    /// <summary>Whether it is one of tests, which are programs of their own too.</summary>
    public bool IsTest { get; init; }
    /// <summary>What the namespaces of its files start with.</summary>
    public string Namespace { get; init; } = string.Empty;
    /// <summary>The file that the versions of its packages are kept in, or null where it says them itself.</summary>
    public string? CentralVersions { get; init; }
    public PackageInfo[] Packages { get; init; } = [];
    /// <summary>The shared frameworks it runs on.</summary>
    public string[] Frameworks { get; init; } = [];
    /// <summary>Its files that are not compiled, and those of the compiled ones that are shown elsewhere than they are.</summary>
    public ProjectFile[] Files { get; init; } = [];
}

/// <param name="Version">The version asked for, or null where the project does not say.</param>
public sealed record PackageInfo(string Name, string? Version)
{
    /// <summary>Whether the SDK has the project ask for it, so that no file says so.</summary>
    public bool IsFromSdk { get; init; }
}

/// <param name="Path">Its path, from the project's folder where it is below that.</param>
/// <param name="Link">Where it is shown in the project, for one that is elsewhere on the disk.</param>
/// <param name="Under">The file it belongs to, if it says so.</param>
public sealed record ProjectFile(string Path, string? Link, string? Under);

/// <param name="Path">Its name and those of the folders it is in, with slashes between them.</param>
public sealed record SolutionFolder(string Path, string[] Files);

/// <param name="Folder">The path of the solution folder it is in, or an empty text.</param>
public sealed record SolutionProject(string Name, string Path, string Folder);

/// <param name="Path">The solution's file. For a filter, that of the whole solution.</param>
public sealed record SolutionInfo(string Path, SolutionFolder[] Folders, SolutionProject[] Projects, string[] Configurations, string[] Platforms);

/// <summary>What is done to a solution. Projects are named by their files, and folders by their paths.</summary>
public enum SolutionChangeKind
{
    /// <summary>To the folder that is named with it, or to the top.</summary>
    AddProject,
    /// <summary>Its files stay.</summary>
    RemoveProject,
    MoveProject,
    /// <summary>Its file is another one now.</summary>
    RenameProject,
    AddFolder,
    /// <summary>What is in it goes to the folder above.</summary>
    RemoveFolder,
    RenameFolder,
    MoveFolder,
    /// <summary>Written anew in the format of the file that is named with it.</summary>
    Migrate,
}

/// <param name="Path">The project or folder. Nothing where it is all of the solution.</param>
/// <param name="To">The other folder, name or file.</param>
public sealed record SolutionChange(SolutionChangeKind Kind, string Path, string? To = null);

/// <param name="Item">The entry's number, to accept it by.</param>
/// <param name="Text">What it writes in place of the word, or null where it has to be accepted to know.</param>
/// <param name="Origin">The namespace that comes with it, if one does.</param>
public sealed record CodeCompletion(int Item, string Label, string Kind, string? Text, string? Origin);

/// <param name="Start">Where the word being completed starts.</param>
/// <param name="Length">How much of the text belongs to it.</param>
/// <param name="IsPartial">Whether there were more entries than are sent: another word may have others.</param>
public sealed record CodeCompletionList(int Start, int Length, bool IsPartial, CodeCompletion[] Items);

public sealed record CodeEdit(int Start, int Length, string Text);

/// <summary>The edits of one file, whose offsets count each line break as one character.</summary>
/// <param name="Before">The fingerprint of the text they were made for, or null for a file that is new.</param>
public sealed record FileChange(string Path, string? Before, CodeEdit[] Edits)
{
    /// <summary>Changes a file from one text to another where they differ.</summary>
    public static FileChange Between(string path, string before, string after)
    {
        var start = before.AsSpan().CommonPrefixLength(after);
        var (end, newEnd) = (before.Length, after.Length);
        for (; end > start && newEnd > start && before[end - 1] == after[newEnd - 1]; end--) newEnd--;
        return new FileChange(path, Fingerprint(before), [new CodeEdit(start, end - start, after[start..newEnd])]);
    }

    public static FileChange Made(string path, string text) => new(path, null, [new CodeEdit(0, 0, text)]);

    public static string Fingerprint(string text) => Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(text.AsSpan())));
}

/// <param name="Line">The line it stands in, as it is shown.</param>
public sealed record CodeReference(SourceLocation Location, int Length, string Line, bool IsDefinition);

public sealed record CodeSignature(string Before, string[] Parameters, string After);

/// <param name="Start">Where the bracket that opens the call's arguments stands.</param>
public sealed record CodeCall(int Start, CodeSignature[] Signatures, int Signature, int Parameter);

public sealed record CodeColor(int Start, int Length, string Classification);
public sealed record CodeSymbol(string Name, string Kind, SourceLocation Location)
{
    /// <summary>The type it is in, or the namespace of a type that is in none.</summary>
    public string Container { get; init; } = string.Empty;
}

public sealed record ReadOnlySource(string Path, string Text);

public sealed record LanguageRequest(int Version, long Id, LanguageOperation Operation, string Target, string Configuration,
    string? Framework, string? Path, int Position, DocumentSnapshot[] Documents)
{
    public string[] OpenDocuments { get; init; } = [];
    /// <summary>The earlier request this one is about: the one to cancel, or the list to accept from.</summary>
    public long Subject { get; init; }
    public int Item { get; init; }
    /// <summary>How much is selected from the position on.</summary>
    public int Length { get; init; }
    /// <summary>The new name of a symbol, or what the names that are looked for have in them.</summary>
    public string? Name { get; init; }
    /// <summary>How the tests of a type are called, with "{0}" for its name.</summary>
    public string[] Names { get; init; } = [];
    /// <summary>The files to read again.</summary>
    public string[] Files { get; init; } = [];
    public SolutionChange[] Changes { get; init; } = [];
    public PackageQuestion? Packages { get; init; }
    /// <summary>Whether colors that may not all be right yet are welcome, where the right ones take longer.</summary>
    public bool TakesDraft { get; init; }
    /// <summary>Whether the answer to the last refresh was given up, so that the projects are to be told though they are as they were.</summary>
    public bool HasMissed { get; init; }
    /// <summary>Whether a rename notes the former name on what the scenes of a Fluxion project name.</summary>
    public bool KeepsFormerNames { get; init; }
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
    /// <summary>Whether it was found before everything was compiled: the colors may not all be right, and the problems are not told.</summary>
    public bool IsDraft { get; init; }
    public CodeProblem[] Problems { get; init; } = [];
    public CodeCompletionList? Completion { get; init; }
    public CodeEdit[] Edits { get; init; } = [];
    /// <summary>Where the caret goes after the edits, or null for the end of the entry's text.</summary>
    public int? Caret { get; init; }
    public CodeReference[] References { get; init; } = [];
    public FileChange[] Changes { get; init; } = [];
    public PackageAnswer? Packages { get; init; }
    /// <summary>The libraries and source generators that the projects name and that are not there, as they were never built.</summary>
    public string[] Unbuilt { get; init; } = [];
    /// <summary>How many errors the changed files would have more than now.</summary>
    public int NewErrors { get; init; }
    /// <summary>The former names that a rename noted, so that the scenes with them can still be read.</summary>
    public string[] FormerNames { get; init; } = [];
    public string[] Fixes { get; init; } = [];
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
