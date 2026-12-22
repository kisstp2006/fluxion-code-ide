// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Tooling.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Fluxion.Code.Tooling.Host.Language;

/// <summary>The call around a place: what can be called there, and which argument the place is in.</summary>
internal static class Calls
{
    private const int MostSignatures = 100;

    public static async Task<CodeCall?> AtAsync(Document document, int position, CancellationToken stop)
    {
        if (await document.GetSyntaxRootAsync(stop).ConfigureAwait(false) is not { FullSpan.IsEmpty: false } root) return null;
        if (ArgumentsAround(root.FindToken(Math.Clamp(position - 1, 0, root.FullSpan.End - 1)), position) is not var (list, start, arguments, separators)) return null;
        if (await document.GetSemanticModelAsync(stop).ConfigureAwait(false) is not { } model) return null;
        var (chosen, all) = CandidatesOf(model, list.Parent!, stop);
        var scope = model.GetEnclosingSymbol(position, stop);
        var candidates = all.Where(symbol => scope is null || model.IsAccessible(position, symbol))
            .Distinct<ISymbol>(SymbolEqualityComparer.Default).OrderBy(symbol => ParametersOf(symbol).Length).Take(MostSignatures).ToList();
        if (candidates.Count == 0) return null;

        var argument = separators.Count(separator => separator.SpanStart < position);
        var name = argument < arguments.Count ? NameOf(arguments[argument]) : null;
        var index = candidates.FindIndex(symbol => SymbolEqualityComparer.Default.Equals(symbol, chosen));
        // One with a parameter for each argument says more than one that takes any number.
        if (index < 0) index = candidates.FindIndex(symbol => argument < ParametersOf(symbol).Length);
        if (index < 0) index = Math.Max(0, candidates.FindIndex(TakesMore));
        var parameters = ParametersOf(candidates[index]);
        var parameter = name is null ? argument : parameters.ToList().FindIndex(item => item.Name == name);
        if (parameter >= parameters.Length && TakesMore(candidates[index])) parameter = parameters.Length - 1;
        return new CodeCall(start, [.. candidates.Select(symbol => SignatureOf(symbol, model, position))], index, parameter);
    }

    private static (SyntaxNode List, int Start, IReadOnlyList<SyntaxNode> Arguments, IEnumerable<SyntaxToken> Separators)? ArgumentsAround(SyntaxToken token, int position)
    {
        for (var node = token.Parent; node is not null; node = node.Parent)
        {
            switch (node)
            {
                case BaseArgumentListSyntax list when IsWithin(list.GetFirstToken(), list.GetLastToken()):
                    return (list, list.SpanStart, list.Arguments, list.Arguments.GetSeparators());
                case AttributeArgumentListSyntax list when IsWithin(list.OpenParenToken, list.CloseParenToken):
                    return (list, list.SpanStart, list.Arguments, list.Arguments.GetSeparators());
                // Statements in an argument, a lambda's, are not its text any more.
                case BlockSyntax: return null;
            }
        }

        return null;

        bool IsWithin(SyntaxToken open, SyntaxToken close) => position >= open.Span.End &&
            (close.IsMissing || !close.IsKind(SyntaxKind.CloseParenToken) && !close.IsKind(SyntaxKind.CloseBracketToken) || position <= close.SpanStart);
    }

    private static string? NameOf(SyntaxNode argument) => argument switch
    {
        ArgumentSyntax { NameColon.Name.Identifier.ValueText: var name } => name,
        AttributeArgumentSyntax { NameColon.Name.Identifier.ValueText: var name } => name,
        _ => null,
    };

    private static (ISymbol? Chosen, IEnumerable<ISymbol> All) CandidatesOf(SemanticModel model, SyntaxNode call, CancellationToken stop)
    {
        var chosen = model.GetSymbolInfo(call, stop).Symbol;
        IEnumerable<ISymbol> all = call switch
        {
            InvocationExpressionSyntax { Expression: var called } => model.GetMemberGroup(called, stop) is { IsEmpty: false } group ? group
                : model.GetTypeInfo(called, stop).Type is INamedTypeSymbol { DelegateInvokeMethod: { } invoke } ? [invoke] : [],
            BaseObjectCreationExpressionSyntax => model.GetTypeInfo(call, stop) is var info && (info.Type ?? info.ConvertedType) is INamedTypeSymbol made ? made.InstanceConstructors : [],
            ElementAccessExpressionSyntax { Expression: var indexed } => IndexersOf(model.GetTypeInfo(indexed, stop).Type),
            AttributeSyntax => (model.GetTypeInfo(call, stop).Type as INamedTypeSymbol)?.InstanceConstructors ?? [],
            ConstructorInitializerSyntax => model.GetSymbolInfo(call, stop) is var info ? info.Symbol?.ContainingType.InstanceConstructors ??
                info.CandidateSymbols.FirstOrDefault()?.ContainingType.InstanceConstructors ?? [] : [],
            PrimaryConstructorBaseTypeSyntax { Type: var type } => (model.GetTypeInfo(type, stop).Type as INamedTypeSymbol)?.InstanceConstructors ?? [],
            _ => [],
        };
        return (chosen, all);
    }

    private static IEnumerable<ISymbol> IndexersOf(ITypeSymbol? type)
    {
        for (var at = type; at is not null; at = at.BaseType)
            foreach (var member in at.GetMembers().OfType<IPropertySymbol>())
                if (member.IsIndexer) yield return member;
    }

    private static System.Collections.Immutable.ImmutableArray<IParameterSymbol> ParametersOf(ISymbol symbol) =>
        symbol is IPropertySymbol property ? property.Parameters : ((IMethodSymbol)symbol).Parameters;

    private static bool TakesMore(ISymbol symbol) => ParametersOf(symbol) is [.., { IsParams: true }];

    private static CodeSignature SignatureOf(ISymbol symbol, SemanticModel model, int position)
    {
        var format = SymbolDisplayFormat.MinimallyQualifiedFormat;
        var parameters = ParametersOf(symbol).Select(parameter => parameter.ToMinimalDisplayString(model, position, format)).ToArray();
        if (symbol is IPropertySymbol property) return new CodeSignature($"{property.ContainingType.ToMinimalDisplayString(model, position)}[", parameters, $"] : {property.Type.ToMinimalDisplayString(model, position)}");
        var method = (IMethodSymbol)symbol;
        if (method.MethodKind is MethodKind.Constructor) return new CodeSignature($"{method.ContainingType.ToMinimalDisplayString(model, position)}(", parameters, ")");
        var types = method.TypeParameters.IsEmpty ? string.Empty : $"<{string.Join(", ", method.TypeArguments.Select(type => type.ToMinimalDisplayString(model, position)))}>";
        return new CodeSignature($"{method.Name}{types}(", parameters, $") : {method.ReturnType.ToMinimalDisplayString(model, position)}");
    }
}
