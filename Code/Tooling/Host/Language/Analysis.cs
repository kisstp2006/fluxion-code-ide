// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Fluxion.Code.Tooling.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Classification;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Fluxion.Code.Tooling.Host.Language;

/// <summary>What there is to say of a whole file: its problems, colours and declarations.</summary>
internal static class Analysis
{
    private const int MostProblems = 1000;
    private const int MostSymbols = 500;
    private const int MostColoredCharacters = 128 * 1024;
    /// <summary>Characters a thread colours: a few hundred lines.</summary>
    private const int ColoredAtOnce = 12 * 1024;
    private static readonly ConditionalWeakTable<IReadOnlyList<AnalyzerReference>, StrongBox<ImmutableArray<DiagnosticAnalyzer>>> Analyzers = [];

    /// <summary>The compiler's own problems and the colours, each found on its own thread.</summary>
    public static async Task<LanguageReply> CompilerAsync(LanguageReply reply, Document document, int position, CancellationToken stop)
    {
        if (await document.GetSemanticModelAsync(stop).ConfigureAwait(false) is not { } model) return reply;
        var problems = Task.Run(() => model.GetDiagnostics(cancellationToken: stop), stop);
        var colors = ColorsAsync(document, position, stop);
        await Task.WhenAll(problems, colors).ConfigureAwait(false);
        return reply with { Problems = ProblemsOf(await problems.ConfigureAwait(false), document), Colors = await colors.ConfigureAwait(false) };
    }

    /// <summary>The colors of a file, or of a long one around a position.</summary>
    public static async Task<CodeColor[]> ColorsAsync(Document document, int position, CancellationToken stop)
    {
        var text = await document.GetTextAsync(stop).ConfigureAwait(false);
        var start = Math.Max(0, position - MostColoredCharacters / 2);
        var span = new TextSpan(start, Math.Min(MostColoredCharacters, text.Length - start));
        var parts = await Task.WhenAll(PartsOf(span).Select(part => Task.Run(() => ColorsAsync(document, part, stop), stop))).ConfigureAwait(false);
        return [.. parts.SelectMany(part => part)];
    }

    private static IEnumerable<TextSpan> PartsOf(TextSpan span)
    {
        for (var start = span.Start; start < span.End; start += ColoredAtOnce) yield return TextSpan.FromBounds(start, Math.Min(start + ColoredAtOnce, span.End));
    }

    private static async Task<IEnumerable<CodeColor>> ColorsAsync(Document document, TextSpan part, CancellationToken stop) =>
        (await Classifier.GetClassifiedSpansAsync(document, part, stop).ConfigureAwait(false))
            // A run over the border of two parts is found in both: the one it starts in has it.
            .Where(item => item.TextSpan.Start >= part.Start && item.TextSpan.Start < part.End)
            .Select(item => new CodeColor(item.TextSpan.Start, item.TextSpan.Length, item.ClassificationType));

    /// <summary>The problems the project's analyzers find in the file.</summary>
    public static async Task<CodeProblem[]> AnalyzersAsync(Document document, CancellationToken stop)
    {
        if (await document.GetSemanticModelAsync(stop).ConfigureAwait(false) is not { } model) return [];
        var wanted = Heard(AnalyzersOf(document.Project), model);
        if (wanted.IsEmpty) return [];
        var analysis = model.Compilation.WithAnalyzers(wanted, new CompilationWithAnalyzersOptions(document.Project.AnalyzerOptions, onAnalyzerException: null,
            concurrentAnalysis: true, logAnalyzerExecutionTime: false));
        var syntax = await analysis.GetAnalyzerSyntaxDiagnosticsAsync(model.SyntaxTree, stop).ConfigureAwait(false);
        var semantics = await analysis.GetAnalyzerSemanticDiagnosticsAsync(model, filterSpan: null, stop).ConfigureAwait(false);
        return ProblemsOf(syntax.Concat(semantics), document);
    }

    /// <summary>Everything that is said about a part of a file, hidden hints included: some of them have fixes.</summary>
    public static async Task<Diagnostic[]> ProblemsAtAsync(Document document, TextSpan span, CancellationToken stop)
    {
        if (await document.GetSemanticModelAsync(stop).ConfigureAwait(false) is not { } model) return [];
        IEnumerable<Diagnostic> found = model.GetDiagnostics(span, stop);
        var wanted = Heard(AnalyzersOf(document.Project), model);
        if (!wanted.IsEmpty)
        {
            var analysis = model.Compilation.WithAnalyzers(wanted, new CompilationWithAnalyzersOptions(document.Project.AnalyzerOptions, onAnalyzerException: null,
                concurrentAnalysis: true, logAnalyzerExecutionTime: false));
            var syntax = await analysis.GetAnalyzerSyntaxDiagnosticsAsync(model.SyntaxTree, span, stop).ConfigureAwait(false);
            found = found.Concat(syntax).Concat(await analysis.GetAnalyzerSemanticDiagnosticsAsync(model, span, stop).ConfigureAwait(false));
        }

        return [.. found.Where(problem => !problem.IsSuppressed && problem.Location.IsInSource && problem.Location.SourceSpan.IntersectsWith(span))];
    }

    private static ImmutableArray<DiagnosticAnalyzer> AnalyzersOf(Project project) => Analyzers.GetValue(project.AnalyzerReferences, references =>
        new StrongBox<ImmutableArray<DiagnosticAnalyzer>>([.. references.SelectMany(reference => reference.GetAnalyzers(LanguageNames.CSharp))])).Value;

    /// <summary>Those of the analyzers that can say something that is shown: many are there only for fixes, and stay silent.</summary>
    private static ImmutableArray<DiagnosticAnalyzer> Heard(ImmutableArray<DiagnosticAnalyzer> analyzers, SemanticModel model)
    {
        var options = model.Compilation.Options;
        return [.. analyzers.Where(analyzer => analyzer is DiagnosticSuppressor || analyzer.SupportedDiagnostics.Any(IsShown))];

        bool IsShown(DiagnosticDescriptor descriptor)
        {
            var severity = descriptor.GetEffectiveSeverity(options);
            if (options.SyntaxTreeOptionsProvider is { } files && (files.TryGetDiagnosticValue(model.SyntaxTree, descriptor.Id, default, out var set) ||
                files.TryGetGlobalDiagnosticValue(descriptor.Id, default, out set))) severity = set;
            return severity is ReportDiagnostic.Error or ReportDiagnostic.Warn or ReportDiagnostic.Info;
        }
    }

    private static CodeProblem[] ProblemsOf(IEnumerable<Diagnostic> diagnostics, Document document) =>
        [.. diagnostics.Where(item => !item.IsSuppressed && item.Severity != DiagnosticSeverity.Hidden).Take(MostProblems).Select(item => new CodeProblem(item.Severity switch
        {
            DiagnosticSeverity.Error => ProblemSeverity.Error,
            DiagnosticSeverity.Warning => ProblemSeverity.Warning,
            _ => ProblemSeverity.Info,
        }, item.Id, item.GetMessage(), PlaceOf(item.Location), document.Project.Name))];

    public static async Task<CodeSymbol[]> OutlineAsync(Document document, CancellationToken stop)
    {
        var root = await document.GetSyntaxRootAsync(stop).ConfigureAwait(false);
        var model = await document.GetSemanticModelAsync(stop).ConfigureAwait(false);
        if (root is null || model is null) return [];
        var symbols = new List<CodeSymbol>();
        foreach (var node in root.DescendantNodes(descendIntoChildren: node => node is not BlockSyntax))
        {
            if (node is not (MemberDeclarationSyntax or VariableDeclaratorSyntax)) continue;
            if (model.GetDeclaredSymbol(node, stop) is not { IsImplicitlyDeclared: false } symbol) continue;
            // A partial type has places in other files too: the one meant is here.
            if (PlaceOf(symbol.Locations.FirstOrDefault(location => location.SourceTree == root.SyntaxTree)) is not { } place) continue;
            symbols.Add(new CodeSymbol(symbol.Name, symbol.Kind.ToString(), place));
            if (symbols.Count == MostSymbols) break;
        }

        return [.. symbols];
    }

    public static SourceLocation? PlaceOf(Location? location)
    {
        if (location is not { IsInSource: true }) return null;
        var span = location.GetMappedLineSpan();
        if (string.IsNullOrEmpty(span.Path)) return null;
        return new SourceLocation(span.Path, span.StartLinePosition.Line + 1, span.StartLinePosition.Character + 1);
    }
}
