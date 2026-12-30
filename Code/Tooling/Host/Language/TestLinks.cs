// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Collections.Immutable;
using System.Globalization;
using Fluxion.Code.Tooling.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;

namespace Fluxion.Code.Tooling.Host.Language;

/// <summary>The way from a type to what tests it, and back: by how tests are called, and by which types they use.</summary>
/// <param name="open">The documents whose texts count, and not what is on the disk.</param>
/// <param name="isTest">Whether a project is one of tests.</param>
internal sealed class TestLinks(SymbolIndex index, IReadOnlyList<Document> open, Func<Project, bool> isTest)
{
    private const int MostFound = 50;
    private const string FileKind = "File";

    /// <param name="names">How the tests of a type are called, with "{0}" for its name.</param>
    public async Task<CodeSymbol[]> FindAsync(Document document, int position, string[] names, CancellationToken stop)
    {
        if (await document.GetSyntaxRootAsync(stop).ConfigureAwait(false) is not CompilationUnitSyntax root) return [];
        var type = OuterTypeOf(root.FindToken(position).Parent) ?? OuterTypeOf(root.DescendantNodes().FirstOrDefault(IsType));
        var projects = document.Project.Solution.Projects.Where(project => isTest(project) != isTest(document.Project)).ToArray();
        var wanted = projects.Select(static project => project.Name).ToHashSet();
        return isTest(document.Project) ? await TestedAsync().ConfigureAwait(false) : await TestsAsync().ConfigureAwait(false);

        async Task<CodeSymbol[]> TestedAsync()
        {
            if (type is not null && names.Select(name => Without(name, NameOf(type))).OfType<string>().ToArray() is { Length: > 0 } called)
            {
                var found = await index.TypesAsync(called, open, wanted.Contains, stop).ConfigureAwait(false);
                if (found.Length > 0) return found;
            }

            return await UsedAsync(document, (SyntaxNode?)type ?? root, wanted, stop).ConfigureAwait(false);
        }

        async Task<CodeSymbol[]> TestsAsync()
        {
            if (type is null) return [];
            var called = await index.TypesAsync([.. names.Select(name => string.Format(CultureInfo.InvariantCulture, name, NameOf(type)))], open, wanted.Contains, stop).ConfigureAwait(false);
            var users = await UsersAsync(document, type, projects, stop).ConfigureAwait(false);
            return [.. called.Concat(users).DistinctBy(static symbol => (symbol.Name, symbol.Location.Path)).Take(MostFound)];
        }
    }

    /// <summary>The types that have a type's name in them, those with most of them first.</summary>
    private static async Task<CodeSymbol[]> UsersAsync(Document document, SyntaxNode type, Project[] projects, CancellationToken stop)
    {
        var model = await document.GetSemanticModelAsync(stop).ConfigureAwait(false);
        if (model?.GetDeclaredSymbol(type, stop) is not { } symbol) return [];
        var documents = projects.SelectMany(static project => project.Documents).ToImmutableHashSet();
        var found = await SymbolFinder.FindReferencesAsync(symbol, document.Project.Solution, documents, stop).ConfigureAwait(false);
        var users = new List<CodeSymbol>();
        foreach (var place in found.SelectMany(static item => item.Locations).Where(static place => !place.IsImplicit))
        {
            var root = await place.Document.GetSyntaxRootAsync(stop).ConfigureAwait(false);
            var user = OuterTypeOf(root!.FindToken(place.Location.SourceSpan.Start).Parent);
            // A program without a type is told by its file.
            if (Analysis.PlaceOf(user is null ? place.Location : IdentifierOf(user).GetLocation()) is not { } location) continue;
            users.Add(user is null ? new CodeSymbol(Path.GetFileName(location.Path), FileKind, location with { Line = 1, Column = 1 }) : new CodeSymbol(NameOf(user), KindOf(user), location));
        }

        return [.. users.CountBy(static user => user).OrderByDescending(static user => user.Value).Select(static user => user.Key)];
    }

    /// <summary>The types of some projects that a node names, those named most often first.</summary>
    private static async Task<CodeSymbol[]> UsedAsync(Document document, SyntaxNode node, HashSet<string> projects, CancellationToken stop)
    {
        if (await document.GetSemanticModelAsync(stop).ConfigureAwait(false) is not { } model) return [];
        var used = node.DescendantNodes().OfType<SimpleNameSyntax>().Select(name => model.GetSymbolInfo(name, stop).Symbol).OfType<INamedTypeSymbol>()
            .Select(static type => type.OriginalDefinition).CountBy<INamedTypeSymbol, INamedTypeSymbol>(static type => type, SymbolEqualityComparer.Default).OrderByDescending(static type => type.Value);
        return [.. used.Select(static type => type.Key)
            .Select(type => (Type: type, Place: type.Locations.FirstOrDefault(static location => location.IsInSource)))
            .Where(item => item.Place is not null && document.Project.Solution.GetDocument(item.Place.SourceTree) is { } home && projects.Contains(home.Project.Name))
            .Select(static item => new CodeSymbol(item.Type.Name, item.Type.TypeKind.ToString(), Analysis.PlaceOf(item.Place)!)).Take(MostFound)];
    }

    /// <summary>What a type is called whose tests have a name, or null where it is not one for tests.</summary>
    private static string? Without(string pattern, string name)
    {
        var at = pattern.IndexOf("{0}", StringComparison.Ordinal);
        var (before, after) = (pattern[..at], pattern[(at + "{0}".Length)..]);
        return name.Length > before.Length + after.Length && name.StartsWith(before, StringComparison.Ordinal) && name.EndsWith(after, StringComparison.Ordinal) ? name[before.Length..^after.Length] : null;
    }

    private static bool IsType(SyntaxNode node) => node is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax;

    /// <summary>The outermost type around a node, as tests are called after it.</summary>
    private static SyntaxNode? OuterTypeOf(SyntaxNode? node) => node?.AncestorsAndSelf().LastOrDefault(IsType);

    private static SyntaxToken IdentifierOf(SyntaxNode type) => type is BaseTypeDeclarationSyntax named ? named.Identifier : ((DelegateDeclarationSyntax)type).Identifier;

    private static string NameOf(SyntaxNode type) => IdentifierOf(type).ValueText;

    private static string KindOf(SyntaxNode type) => type.Kind() switch
    {
        SyntaxKind.InterfaceDeclaration => nameof(TypeKind.Interface),
        SyntaxKind.StructDeclaration or SyntaxKind.RecordStructDeclaration => nameof(TypeKind.Struct),
        SyntaxKind.EnumDeclaration => nameof(TypeKind.Enum),
        SyntaxKind.DelegateDeclaration => nameof(TypeKind.Delegate),
        _ => nameof(TypeKind.Class),
    };
}
