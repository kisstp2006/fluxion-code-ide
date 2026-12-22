// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text.Json.Serialization;

namespace Fluxion.Code.Tooling.Contracts;

public static class ToolingProtocol
{
    public const int Version = 1;
    public const int MaximumMessageCharacters = 8 * 1024 * 1024;
}

public enum LanguageOperation { Open, Analyze, Complete, Inspect, Signature, Definition, Outline }
public enum ProblemSeverity { Info, Warning, Error }
public enum BuildOperation { Restore, Build, Rebuild, Clean, Test, Run }

public sealed record DocumentSnapshot(string Path, long Revision, string Text);
public sealed record SourceLocation(string Path, int Line, int Column);
public sealed record CodeProblem(ProblemSeverity Severity, string Code, string Message, SourceLocation? Location, string? Project);
public sealed record ProjectInfo(string Name, string Path, string Framework, bool Runnable, string[] Documents, string[] References);
public sealed record CodeCompletion(string Label, string Text, int Start, int Length);
public sealed record CodeColor(int Start, int Length, string Classification);
public sealed record CodeSymbol(string Name, string Kind, SourceLocation Location);
public sealed record ReadOnlySource(string Path, string Text);

public sealed record LanguageRequest(int Version, long Id, LanguageOperation Operation, string Target, string Configuration,
    string? Framework, string? Path, int Position, DocumentSnapshot[] Documents)
{
    public string[] OpenDocuments { get; init; } = [];
}

public sealed record LanguageReply(int Version, long Id)
{
    public string? Error { get; init; }
    public string[] Messages { get; init; } = [];
    public ProjectInfo[] Projects { get; init; } = [];
    public CodeProblem[] Problems { get; init; } = [];
    public CodeCompletion[] Completions { get; init; } = [];
    public CodeColor[] Colors { get; init; } = [];
    public CodeSymbol[] Symbols { get; init; } = [];
    public SourceLocation? Definition { get; init; }
    public ReadOnlySource? GeneratedSource { get; init; }
    public string? Detail { get; init; }
}

[JsonSerializable(typeof(LanguageRequest))]
[JsonSerializable(typeof(LanguageReply))]
public sealed partial class ToolingJson : JsonSerializerContext;
