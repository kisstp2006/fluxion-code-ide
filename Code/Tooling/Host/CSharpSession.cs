// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Collections.Immutable;
using System.Reflection;
using Fluxion.Code.Tooling.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Classification;
using Microsoft.CodeAnalysis.Completion;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Host.Mef;
using Microsoft.CodeAnalysis.MSBuild;
using Microsoft.CodeAnalysis.QuickInfo;
using Microsoft.CodeAnalysis.Text;
using ProjectInfo = Fluxion.Code.Tooling.Contracts.ProjectInfo;

namespace Fluxion.Code.Tooling.Host;

internal sealed class CSharpSession : IDisposable
{
    private const int MaximumProblems = 1000;
    private const int MaximumCompletions = 100;
    private const int MaximumSymbols = 500;
    private const int MaximumClassifiedCharacters = 128 * 1024;
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly Dictionary<string, long> _versions = new(Paths);
    private MSBuildWorkspace? _workspace;
    private Solution? _baseSolution;
    private Solution? _solution;
    private (string Target, string Configuration, string? Framework) _identity;

    public async Task<LanguageReply> HandleAsync(LanguageRequest request)
    {
        var identity = (request.Target, request.Configuration, request.Framework);
        if (_solution is null || _identity != identity || request.Operation == LanguageOperation.Open)
        {
            await OpenAsync(request).ConfigureAwait(false);
            _identity = identity;
        }

        var reply = new LanguageReply(ToolingProtocol.Version, request.Id);
        if (request.Operation == LanguageOperation.Open)
            return reply with { Projects = Projects(), Messages = _workspace!.Diagnostics.Select(item => item.Message).ToArray() };

        ApplySnapshots(request.OpenDocuments, request.Documents);
        var document = Documents(request.Path)
            .OrderByDescending(item => string.Equals(FrameworkOf(item.Project), request.Framework, StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();
        if (document is null) return reply;

        var text = await document.GetTextAsync().ConfigureAwait(false);
        var position = Math.Clamp(request.Position, 0, text.Length);
        return request.Operation switch
        {
            LanguageOperation.Analyze => await AnalyzeAsync(reply, document, position, text.Length).ConfigureAwait(false),
            LanguageOperation.Complete => reply with { Completions = await CompleteAsync(document, position).ConfigureAwait(false) },
            LanguageOperation.Inspect => reply with { Detail = await InspectAsync(document, position).ConfigureAwait(false) },
            LanguageOperation.Signature => reply with { Detail = await SignatureAsync(document, position).ConfigureAwait(false) },
            LanguageOperation.Definition => await DefineAsync(reply, document, position).ConfigureAwait(false),
            LanguageOperation.Outline => reply with { Symbols = await OutlineAsync(document).ConfigureAwait(false) },
            _ => reply,
        };
    }

    private async Task OpenAsync(LanguageRequest request)
    {
        _workspace?.Dispose();
        _workspace = null;
        _baseSolution = _solution = null;
        _versions.Clear();
        var properties = new Dictionary<string, string> { ["Configuration"] = request.Configuration };
        if (!string.IsNullOrWhiteSpace(request.Framework) &&
            Path.GetExtension(request.Target).Equals(".csproj", StringComparison.OrdinalIgnoreCase))
            properties.Add("TargetFramework", request.Framework);
        var services = MefHostServices.Create(MefHostServices.DefaultAssemblies.Concat(
        [
            Assembly.Load("Microsoft.CodeAnalysis.Features"),
            Assembly.Load("Microsoft.CodeAnalysis.CSharp.Features"),
        ]).Distinct());
        var workspace = MSBuildWorkspace.Create(properties, services);
        workspace.SkipUnrecognizedProjects = true;
        _workspace = workspace;
        if (Path.GetExtension(request.Target).Equals(".csproj", StringComparison.OrdinalIgnoreCase))
            await workspace.OpenProjectAsync(request.Target).ConfigureAwait(false);
        else
            await workspace.OpenSolutionAsync(request.Target).ConfigureAwait(false);
        _baseSolution = _solution = workspace.CurrentSolution;
    }

    private ProjectInfo[] Projects() => _solution!.Projects.Where(project => project.Language == LanguageNames.CSharp && project.FilePath is not null)
        .Select(project => new ProjectInfo(project.Name, project.FilePath!, FrameworkOf(project),
            project.CompilationOptions?.OutputKind is OutputKind.ConsoleApplication or OutputKind.WindowsApplication or OutputKind.WindowsRuntimeApplication,
            project.Documents.Select(document => document.FilePath).OfType<string>().Distinct(Paths).ToArray(),
            project.ProjectReferences.Select(reference => _solution.GetProject(reference.ProjectId)?.FilePath).OfType<string>().ToArray())).ToArray();

    private static string FrameworkOf(Project project)
    {
        if (project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions.TryGetValue("build_property.TargetFramework", out var framework))
            return framework;
        var output = project.OutputFilePath;
        return output is null ? string.Empty : Path.GetFileName(Path.GetDirectoryName(output)) ?? string.Empty;
    }

    private IEnumerable<Document> Documents(string? path)
    {
        if (string.IsNullOrEmpty(path)) yield break;
        foreach (var id in _solution!.GetDocumentIdsWithFilePath(path))
            if (_solution.GetDocument(id) is { Project.Language: LanguageNames.CSharp } document)
                yield return document;
    }

    private void ApplySnapshots(string[] openDocuments, DocumentSnapshot[] snapshots)
    {
        var current = openDocuments.ToHashSet(Paths);
        foreach (var closed in _versions.Keys.Where(path => !current.Contains(path)).ToArray())
        {
            foreach (var document in Documents(closed))
                if (_baseSolution!.GetDocument(document.Id) is { } original)
                    _solution = _solution!.WithDocumentTextLoader(document.Id, new FileTextLoader(original.FilePath!, null), PreservationMode.PreserveValue);
            _versions.Remove(closed);
        }
        foreach (var snapshot in snapshots)
        {
            if (_versions.TryGetValue(snapshot.Path, out var version) && version == snapshot.Revision) continue;
            var text = SourceText.From(snapshot.Text);
            foreach (var document in Documents(snapshot.Path))
                _solution = _solution!.WithDocumentText(document.Id, text, PreservationMode.PreserveIdentity);
            _versions[snapshot.Path] = snapshot.Revision;
        }
    }

    private static async Task<LanguageReply> AnalyzeAsync(LanguageReply reply, Document document, int position, int length)
    {
        var model = await document.GetSemanticModelAsync().ConfigureAwait(false);
        IEnumerable<Diagnostic> diagnostics = model?.GetDiagnostics() ?? [];
        if (model is not null)
        {
            var analyzers = document.Project.AnalyzerReferences.SelectMany(reference => reference.GetAnalyzers(document.Project.Language))
                .ToImmutableArray();
            if (!analyzers.IsDefaultOrEmpty)
            {
                var analysis = model.Compilation.WithAnalyzers(analyzers, document.Project.AnalyzerOptions);
                var syntax = await analysis.GetAnalyzerSyntaxDiagnosticsAsync(model.SyntaxTree, CancellationToken.None).ConfigureAwait(false);
                var semantics = await analysis.GetAnalyzerSemanticDiagnosticsAsync(model, filterSpan: null, CancellationToken.None).ConfigureAwait(false);
                diagnostics = diagnostics.Concat(syntax).Concat(semantics);
            }
        }
        var problems = diagnostics.Where(item => !item.IsSuppressed && item.Severity != DiagnosticSeverity.Hidden)
            .Take(MaximumProblems).Select(item => new CodeProblem(item.Severity switch
            {
                DiagnosticSeverity.Error => ProblemSeverity.Error,
                DiagnosticSeverity.Warning => ProblemSeverity.Warning,
                _ => ProblemSeverity.Info,
            }, item.Id, item.GetMessage(), LocationOf(item.Location), document.Project.Name)).ToArray();
        var start = Math.Max(0, position - MaximumClassifiedCharacters / 2);
        var span = new TextSpan(start, Math.Min(MaximumClassifiedCharacters, length - start));
        var colors = await Classifier.GetClassifiedSpansAsync(document, span).ConfigureAwait(false);
        return reply with
        {
            Problems = problems,
            Colors = colors.Select(item => new CodeColor(item.TextSpan.Start, item.TextSpan.Length, item.ClassificationType)).ToArray(),
        };
    }

    private static async Task<CodeCompletion[]> CompleteAsync(Document document, int position)
    {
        var service = CompletionService.GetService(document);
        if (service is null) return [];
        var list = await service.GetCompletionsAsync(document, position).ConfigureAwait(false);
        if (list is null) return [];
        var results = new List<CodeCompletion>(MaximumCompletions);
        var text = await document.GetTextAsync().ConfigureAwait(false);
        var prefix = text.ToString(TextSpan.FromBounds(list.Span.Start, Math.Max(list.Span.Start, position)));
        foreach (var item in list.ItemsList.OrderByDescending(item => item.FilterText.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Take(MaximumCompletions))
        {
            var change = await service.GetChangeAsync(document, item).ConfigureAwait(false);
            if (change.TextChanges.Length > 1) continue;
            results.Add(new CodeCompletion(item.DisplayText, change.TextChange.NewText ?? string.Empty,
                change.TextChange.Span.Start, change.TextChange.Span.Length));
        }
        return results.ToArray();
    }

    private static async Task<string?> InspectAsync(Document document, int position)
    {
        var service = QuickInfoService.GetService(document);
        if (service is null) return null;
        var item = await service.GetQuickInfoAsync(document, position).ConfigureAwait(false);
        return item is null ? null : string.Join(Environment.NewLine, item.Sections.Select(section =>
            string.Concat(section.TaggedParts.Select(part => part.Text))));
    }

    private static async Task<string?> SignatureAsync(Document document, int position)
    {
        var root = await document.GetSyntaxRootAsync().ConfigureAwait(false);
        var model = await document.GetSemanticModelAsync().ConfigureAwait(false);
        if (root is null || model is null || root.FullSpan.IsEmpty) return null;
        var token = root.FindToken(Math.Clamp(position - 1, 0, root.FullSpan.End - 1));
        var call = token.Parent?.AncestorsAndSelf().FirstOrDefault(node => node is InvocationExpressionSyntax or ObjectCreationExpressionSyntax);
        if (call is null) return null;
        var info = model.GetSymbolInfo(call);
        IEnumerable<ISymbol> candidates = info.Symbol is { } symbol ? [symbol] : info.CandidateSymbols;
        if (call is InvocationExpressionSyntax invocation)
            candidates = candidates.Concat(model.GetMemberGroup(invocation.Expression));
        var signatures = candidates.OfType<IMethodSymbol>().Distinct(SymbolEqualityComparer.Default)
            .Select(method => method!.ToDisplayString()).Take(MaximumCompletions).ToArray();
        return signatures.Length == 0 ? null : string.Join(Environment.NewLine, signatures);
    }

    private static async Task<LanguageReply> DefineAsync(LanguageReply reply, Document document, int position)
    {
        var symbol = await SymbolFinder.FindSymbolAtPositionAsync(document, position).ConfigureAwait(false);
        if (symbol is null) return reply;
        var definition = await SymbolFinder.FindSourceDefinitionAsync(symbol, document.Project.Solution).ConfigureAwait(false) ?? symbol;
        foreach (var location in definition.Locations)
        {
            if (LocationOf(location) is not { } target) continue;
            var tree = location.SourceTree;
            var generated = tree is null || File.Exists(target.Path) ? null : new ReadOnlySource(target.Path, tree.GetText().ToString());
            return reply with { Definition = target, GeneratedSource = generated };
        }
        return reply;
    }

    private static async Task<CodeSymbol[]> OutlineAsync(Document document)
    {
        var root = await document.GetSyntaxRootAsync().ConfigureAwait(false);
        var model = await document.GetSemanticModelAsync().ConfigureAwait(false);
        if (root is null || model is null) return [];
        var symbols = new List<CodeSymbol>();
        foreach (var node in root.DescendantNodes(descendIntoChildren: node => node is not BlockSyntax))
        {
            if (node is not (MemberDeclarationSyntax or VariableDeclaratorSyntax)) continue;
            if (model.GetDeclaredSymbol(node) is not { IsImplicitlyDeclared: false } symbol) continue;
            if (symbol.Locations.Select(LocationOf).FirstOrDefault(location => location is not null) is not { } location) continue;
            symbols.Add(new CodeSymbol(symbol.Name, symbol.Kind.ToString(), location));
            if (symbols.Count == MaximumSymbols) break;
        }
        return symbols.ToArray();
    }

    private static SourceLocation? LocationOf(Location location)
    {
        if (!location.IsInSource) return null;
        var span = location.GetMappedLineSpan();
        if (string.IsNullOrEmpty(span.Path)) return null;
        return new SourceLocation(span.Path, span.StartLinePosition.Line + 1, span.StartLinePosition.Character + 1);
    }

    public void Dispose() => _workspace?.Dispose();

}
