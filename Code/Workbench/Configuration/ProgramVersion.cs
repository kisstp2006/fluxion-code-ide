// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Reflection;

namespace Fluxion.Code.Workbench.Configuration;

/// <summary>Which version of the program this is.</summary>
/// <param name="Commit">The start of the commit it was built from, or null where that was not in a repository.</param>
public sealed record ProgramVersion(string Number, string? Commit)
{
    private const int CommitLetters = 7;

    /// <summary>The one that runs: the build writes "number+commit" into it.</summary>
    public static ProgramVersion Current { get; } = Read(typeof(ProgramVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion);

    /// <param name="text">"number+commit", or the number alone.</param>
    public static ProgramVersion Read(string text) => text.Split('+', 2) is [var number, { Length: >= CommitLetters } commit] ? new(number, commit[..CommitLetters]) : new(text.Split('+')[0], null);
}
