// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Tooling.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Rename;

namespace Fluxion.Code.Tooling.Host.Language;

/// <summary>A symbol wherever it is named: finding all of the places, and giving it another name in them.</summary>
internal static class Symbols
{
    private const int MostReferences = 5000;
    private const int LongestLine = 200;
    /// <summary>How many of the changed files are looked through for new errors.</summary>
    private const int MostChecked = 40;

    public static async Task<CodeReference[]> ReferencesAsync(Document document, int position, CancellationToken stop)
    {
        if (await SymbolFinder.FindSymbolAtPositionAsync(document, position, stop).ConfigureAwait(false) is not { } symbol) return [];
        var found = await SymbolFinder.FindReferencesAsync(symbol, document.Project.Solution, stop).ConfigureAwait(false);
        var places = found.SelectMany(item => item.Definition.Locations.Where(location => location.IsInSource).Select(location => (Location: location, IsDefinition: true))
            .Concat(item.Locations.Where(reference => !reference.IsImplicit).Select(reference => (reference.Location, IsDefinition: false))));
        var references = new Dictionary<SourceLocation, CodeReference>();
        foreach (var (location, isDefinition) in places)
        {
            stop.ThrowIfCancellationRequested();
            if (references.Count == MostReferences) break;
            if (Analysis.PlaceOf(location) is not { } place || references.ContainsKey(place)) continue;
            var text = await location.SourceTree!.GetTextAsync(stop).ConfigureAwait(false);
            var line = text.Lines.GetLineFromPosition(location.SourceSpan.Start).ToString().Trim();
            references[place] = new CodeReference(place, location.SourceSpan.Length, line[..Math.Min(line.Length, LongestLine)], isDefinition);
        }

        return [.. references.Values.OrderBy(item => item.Location.Path, StringComparer.OrdinalIgnoreCase).ThenBy(item => item.Location.Line).ThenBy(item => item.Location.Column)];
    }

    /// <param name="keepsFormer">Whether the former name is noted on what the scenes of a game name.</param>
    public static async Task<LanguageReply> RenameAsync(LanguageReply reply, Document document, int position, string? name, bool keepsFormer, CancellationToken stop)
    {
        if (name is null || !SyntaxFacts.IsValidIdentifier(name.TrimStart('@'))) throw new ArgumentException($"'{name}' is not a name.");
        if (await SymbolFinder.FindSymbolAtPositionAsync(document, position, stop).ConfigureAwait(false) is not { } symbol) return reply;
        var before = document.Project.Solution;
        symbol = await SymbolFinder.FindSourceDefinitionAsync(symbol, before, stop).ConfigureAwait(false) ?? symbol;
        if (!symbol.Locations.Any(location => location.IsInSource)) throw new ArgumentException($"'{symbol.Name}' is not part of this source.");
        var after = await Renamer.RenameSymbolAsync(before, symbol, new SymbolRenameOptions(), name, stop).ConfigureAwait(false);
        string[] former = [];
        if (keepsFormer && symbol.Name != name)
        {
            var home = symbol.Locations.Where(static location => location.IsInSource).Select(location => before.GetDocument(location.SourceTree)?.Project).FirstOrDefault(static project => project is not null) ?? document.Project;
            (after, former) = await FormerNames.KeepAsync(before, after, home, symbol, name, stop).ConfigureAwait(false);
        }

        var changes = await Changes.BetweenAsync(before, after, stop).ConfigureAwait(false);
        return reply with { Changes = changes, FormerNames = former, NewErrors = await NewErrorsAsync(before, after, stop).ConfigureAwait(false) };
    }

    private static async Task<int> NewErrorsAsync(Solution before, Solution after, CancellationToken stop)
    {
        var changed = after.GetChanges(before).GetProjectChanges().SelectMany(project => project.GetChangedDocuments()).Take(MostChecked);
        var counts = await Task.WhenAll(changed.Select(id => Task.Run(async () =>
            Math.Max(0, await ErrorsOfAsync(after, id).ConfigureAwait(false) - await ErrorsOfAsync(before, id).ConfigureAwait(false)), stop))).ConfigureAwait(false);
        return counts.Sum();

        async Task<int> ErrorsOfAsync(Solution solution, DocumentId id) =>
            (await solution.GetDocument(id)!.GetSemanticModelAsync(stop).ConfigureAwait(false))!.GetDiagnostics(cancellationToken: stop).Count(item => item.Severity == DiagnosticSeverity.Error);
    }
}
