// SPDX-License-Identifier: MIT OR Apache-2.0
using System.IO.Enumeration;

namespace Fluxion.Code.Workbench.Configuration;

/// <summary>Something the program is made with, or the program itself.</summary>
/// <param name="Id">Names the words for what it is there for.</param>
/// <param name="Text">The file with its license.</param>
/// <param name="IsPublicDomain">Whether its author gave it to everyone and asks for no credit.</param>
/// <param name="Files">The program's files that it is, a star standing for any part of a name; null where it is a part of one.</param>
public sealed record Credit(string Id, string Name, string Author, string License, string Link, string Text, bool IsPublicDomain = false, string[]? Files = null)
{
    public bool IsOf(string file) => Files is not null && Files.Any(pattern => FileSystemName.MatchesSimpleExpression(pattern, file));
}

/// <summary>Whose work the program is made with.</summary>
public sealed record CreditList(Credit Program, Credit[] Parts)
{
    /// <summary>Those of the program's files that nobody is told to have made.</summary>
    public IEnumerable<string> Uncredited(IEnumerable<string> files) => files.Where(file => !Program.IsOf(file) && !Parts.Any(part => part.IsOf(file)));
}
