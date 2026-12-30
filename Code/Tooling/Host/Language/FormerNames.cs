// SPDX-License-Identifier: MIT OR Apache-2.0
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Fluxion.Code.Tooling.Host.Language;

/// <summary>
/// What the scenes of a Fluxion project name: its scripts, components and messages, what they save, and the methods that are
/// connected to messages. The engine reads a scene with an older name if the code notes that name in an attribute.
/// </summary>
internal static class FormerNames
{
    private const string Short = "FormerName", Ending = "Attribute", Scripting = "Fluxion.Core.Scripting";
    private const string Script = Scripting + ".Script", Connectable = Scripting + ".ConnectableAttribute";
    private const string Component = "Fluxion.Ecs.ComponentAttribute", Message = "Fluxion.Core.Messages.MessageAttribute";
    /// <summary>What a scene names by something else than the name in the code, or not at all.</summary>
    private const string SavedAs = "Fluxion.Ecs.SavedAsAttribute", NotSaved = "System.NonSerializedAttribute";

    /// <summary>Notes the names from before a rename on what scenes know by them. Returns the solution with the notes, and the names.</summary>
    /// <param name="renamed">What was renamed, in the solution from before.</param>
    public static async Task<(Solution Solution, string[] Names)> KeepAsync(Solution before, Solution after, Project project, ISymbol renamed, string name, CancellationToken stop)
    {
        if (await project.GetCompilationAsync(stop).ConfigureAwait(false) is not { } compilation || compilation.GetTypeByMetadataName($"{Scripting}.{Short}{Ending}") is null) return (after, []);
        var names = new List<string>();
        foreach (var (symbol, former) in await NamedInScenesAsync(before, project, renamed, stop).ConfigureAwait(false))
        {
            if (await DeclarationOf(symbol, before, stop).ConfigureAwait(false) is not var (document, declaration)) continue;
            // A rename leaves every declaration at its place among the others.
            var place = (await document.GetSyntaxRootAsync(stop).ConfigureAwait(false))!.DescendantNodes().OfType<MemberDeclarationSyntax>().TakeWhile(other => other != declaration).Count();
            var isImported = (await document.GetSemanticModelAsync(stop).ConfigureAwait(false))!.LookupNamespacesAndTypes(declaration.SpanStart, name: Short + Ending).Length > 0;
            var changed = after.GetDocument(document.Id)!;
            var text = await changed.GetTextAsync(stop).ConfigureAwait(false);
            var target = (await changed.GetSyntaxRootAsync(stop).ConfigureAwait(false))!.DescendantNodes().OfType<MemberDeclarationSyntax>().ElementAt(place);
            text = text.WithChanges(NoteOf(target, text, isImported ? Short : $"{Scripting}.{Short}", former, name));
            // A project of several frameworks has the file once for each.
            foreach (var id in changed.GetLinkedDocumentIds().Prepend(document.Id)) after = after.WithDocumentText(id, text);
            names.Add(former);
        }

        return (after, [.. names]);
    }

    private static TextChange NoteOf(MemberDeclarationSyntax declaration, SourceText text, string attribute, string former, string name)
    {
        var written = SymbolDisplay.FormatLiteral(former, quote: true);
        // One that is noted already is added to. The name that it has again is none of its former ones.
        if (declaration.AttributeLists.SelectMany(static list => list.Attributes).FirstOrDefault(IsNote)?.ArgumentList is { } known)
            return new TextChange(known.Span, $"({string.Join(", ", known.Arguments.Select(static argument => argument.ToString()).Where(other => other != SymbolDisplay.FormatLiteral(name, quote: true)).Prepend(written))})");

        var start = declaration.GetFirstToken().SpanStart;
        var line = text.Lines.GetLineFromPosition(start);
        var indentation = text.ToString(TextSpan.FromBounds(line.Start, start));
        // Before a value it is on the same line, and above anything longer.
        var isAbove = declaration is BaseTypeDeclarationSyntax or MethodDeclarationSyntax && string.IsNullOrWhiteSpace(indentation) && line.EndIncludingLineBreak > line.End;
        var between = isAbove ? text.ToString(TextSpan.FromBounds(line.End, line.EndIncludingLineBreak)) + indentation : " ";
        return new TextChange(new TextSpan(start, 0), $"[{attribute}({written})]{between}");

        static bool IsNote(AttributeSyntax attribute) => (attribute.Name is QualifiedNameSyntax qualified ? qualified.Right : attribute.Name).ToString() is Short or Short + Ending;
    }

    private static async Task<(Document Document, MemberDeclarationSyntax Declaration)?> DeclarationOf(ISymbol symbol, Solution solution, CancellationToken stop)
    {
        foreach (var reference in symbol.DeclaringSyntaxReferences)
        {
            var node = await reference.GetSyntaxAsync(stop).ConfigureAwait(false);
            // What is said before several fields is said of all of them.
            if (node is VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax { Variables.Count: 1, Parent: FieldDeclarationSyntax field } }) node = field;
            if (node is MemberDeclarationSyntax declaration && solution.GetDocument(reference.SyntaxTree) is { } document) return (document, declaration);
        }

        return null;
    }

    /// <summary>What has another name for a scene once something is renamed, with the name it had.</summary>
    private static async Task<List<(ISymbol Symbol, string Former)>> NamedInScenesAsync(Solution solution, Project project, ISymbol renamed, CancellationToken stop)
    {
        switch (renamed)
        {
            // The whole name of a type is saved, so all that is in it is named anew as well.
            case INamespaceOrTypeSymbol outer:
                return [.. TypesIn(outer).Where(static type => (IsScript(type) && !type.IsAbstract || Has(type, Component) || Has(type, Message)) && !type.IsGenericType && !Has(type, SavedAs))
                    .Select(static type => ((ISymbol)type, type.ToDisplayString()))];
            case IMethodSymbol when Has(renamed, Connectable):
            case IFieldSymbol or IPropertySymbol when IsSaved(renamed) && (Holds(renamed.ContainingType) || await IsPartOfSavedAsync(solution, project, renamed.ContainingType, stop).ConfigureAwait(false)):
                return [(renamed, renamed.Name)];
            default: return [];
        }
    }

    private static IEnumerable<INamedTypeSymbol> TypesIn(INamespaceOrTypeSymbol outer)
    {
        var inner = outer.GetMembers().OfType<INamespaceOrTypeSymbol>().SelectMany(TypesIn);
        return outer is INamedTypeSymbol type ? inner.Prepend(type) : inner;
    }

    private static bool IsScript(INamedTypeSymbol type)
    {
        for (var level = type.BaseType; level is not null; level = level.BaseType)
            if (level.ToDisplayString() == Script) return true;
        return false;
    }

    private static bool Has(ISymbol symbol, string attribute) => symbol.GetAttributes().Any(item => item.AttributeClass?.ToDisplayString() == attribute);

    private static bool Holds(INamedTypeSymbol type) => IsScript(type) || Has(type, Component) || Has(type, Message);

    private static bool IsSaved(ISymbol member) => !Has(member, NotSaved) && !Has(member, SavedAs) && (member.ContainingType.TypeKind == TypeKind.Enum || !member.IsStatic && member.DeclaredAccessibility == Accessibility.Public &&
        member is IFieldSymbol { IsReadOnly: false } or IPropertySymbol { IsIndexer: false, GetMethod.DeclaredAccessibility: Accessibility.Public, SetMethod: { DeclaredAccessibility: Accessibility.Public, IsInitOnly: false } });

    /// <summary>Whether a type is what something saved is made of, in its own project or in one that uses it.</summary>
    private static async Task<bool> IsPartOfSavedAsync(Solution solution, Project project, INamedTypeSymbol wanted, CancellationToken stop)
    {
        var name = wanted.OriginalDefinition.ToDisplayString();
        foreach (var id in solution.GetProjectDependencyGraph().GetProjectsThatTransitivelyDependOnThisProject(project.Id).Prepend(project.Id))
        {
            if (await solution.GetProject(id)!.GetCompilationAsync(stop).ConfigureAwait(false) is not { } compilation) continue;
            var seen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
            var left = new Stack<ITypeSymbol>(TypesIn(compilation.Assembly.GlobalNamespace).Where(Holds));
            while (left.TryPop(out var type))
            {
                stop.ThrowIfCancellationRequested();
                if (type is IArrayTypeSymbol array) left.Push(array.ElementType);
                if (type is not INamedTypeSymbol named || !seen.Add(named)) continue;
                if (named.OriginalDefinition.ToDisplayString() == name) return true;
                foreach (var argument in named.TypeArguments) left.Push(argument);
                // What comes from elsewhere holds nothing of this code but what it is given.
                if (!named.Locations.Any(static location => location.IsInSource)) continue;
                foreach (var member in named.GetMembers().Where(IsSaved))
                    if (member is IFieldSymbol field) left.Push(field.Type);
                    else if (member is IPropertySymbol property) left.Push(property.Type);
            }
        }

        return false;
    }
}
