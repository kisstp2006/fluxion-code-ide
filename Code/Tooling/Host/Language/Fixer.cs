// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.CompilerServices;
using Fluxion.Code.Tooling.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CodeRefactorings;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Fluxion.Code.Tooling.Host.Language;

/// <summary>
/// The fixes of problems at a place, from the compiler's features and the project's analyzers, and the other ways to
/// write what stands there. The changes of one are worked out when it is picked, and not before.
/// </summary>
internal sealed class Fixer
{
    private const int MostFixes = 100;
    /// <summary>How many lists can still be picked from.</summary>
    private const int KeptLists = 4;
    private static readonly Assembly[] Features = [Assembly.Load("Microsoft.CodeAnalysis.Features"), Assembly.Load("Microsoft.CodeAnalysis.CSharp.Features")];
    private static readonly Lazy<CodeFixProvider[]> KnownFixes = new(() => Exported<CodeFixProvider>(Features));
    private static readonly Lazy<CodeRefactoringProvider[]> KnownRefactorings = new(() =>
        Exported<CodeRefactoringProvider>(Features));
    private static readonly ConditionalWeakTable<IReadOnlyList<AnalyzerReference>, CodeFixProvider[]> OwnFixes = [];
    private readonly Lock _gate = new();
    private readonly Queue<Listed> _lists = new();

    private sealed record Listed(long Id, Solution Solution, CodeAction[] Actions);

    public async Task<string[]> ListAsync(Document document, TextSpan span, long id, CancellationToken stop)
    {
        var line = (await document.GetTextAsync(stop).ConfigureAwait(false)).Lines.GetLineFromPosition(span.Start).Span;
        var problems = await Analysis.ProblemsAtAsync(document, line, stop).ConfigureAwait(false);
        var providers = KnownFixes.Value.Concat(OwnFixes.GetValue(document.Project.AnalyzerReferences, static references =>
            Exported<CodeFixProvider>(references.OfType<AnalyzerFileReference>().Select(AssemblyOf).OfType<Assembly>()))).ToArray();
        // The problem at the caret first, then the line's others.
        var fixes = problems.GroupBy(problem => problem.Location.SourceSpan)
            .OrderBy(group => group.Key.IntersectsWith(span) ? 0 : 1).ThenBy(group => group.Key.Length)
            .SelectMany(group => providers.Select(provider => FixesAsync(provider, document, group.Key, [.. group.Where(problem => CanFix(provider, problem.Id))], stop)));
        var refactorings = KnownRefactorings.Value.Select(provider => RefactoringsAsync(provider, document, span, stop));
        var found = await Task.WhenAll(fixes.Concat(refactorings)).ConfigureAwait(false);
        var actions = found.SelectMany(part => part).DistinctBy(action => action.Title)
            // An import is what is wanted for a missing name far more often than a new type.
            .OrderByDescending(action => action.Title.StartsWith("using ", StringComparison.Ordinal)).ThenByDescending(action => action.Action.Priority).Take(MostFixes).ToArray();
        lock (_gate)
        {
            _lists.Enqueue(new Listed(id, document.Project.Solution, [.. actions.Select(action => action.Action)]));
            if (_lists.Count > KeptLists) _lists.Dequeue();
        }

        return [.. actions.Select(action => action.Title)];
    }

    public async Task<FileChange[]> ChangesOfAsync(long list, int item, CancellationToken stop)
    {
        Listed? listed;
        lock (_gate) listed = _lists.FirstOrDefault(known => known.Id == list);
        if (listed is null || item < 0 || item >= listed.Actions.Length) return [];
        var operations = await listed.Actions[item].GetOperationsAsync(stop).ConfigureAwait(false);
        return operations.OfType<ApplyChangesOperation>().FirstOrDefault() is { } apply
            ? await Changes.BetweenAsync(listed.Solution, apply.ChangedSolution, stop).ConfigureAwait(false) : [];
    }

    private static Task<List<(string Title, CodeAction Action)>> FixesAsync(CodeFixProvider provider, Document document, TextSpan span, ImmutableArray<Diagnostic> problems, CancellationToken stop) =>
        problems.IsEmpty ? Task.FromResult(new List<(string, CodeAction)>())
            : CollectAsync(add => provider.RegisterCodeFixesAsync(new CodeFixContext(document, span, problems, (action, _) => add(action), stop)), stop);

    private static Task<List<(string Title, CodeAction Action)>> RefactoringsAsync(CodeRefactoringProvider provider, Document document, TextSpan span, CancellationToken stop) =>
        CollectAsync(add => provider.ComputeRefactoringsAsync(new CodeRefactoringContext(document, span, add, stop)), stop);

    private static Task<List<(string Title, CodeAction Action)>> CollectAsync(Func<Action<CodeAction>, Task> ask, CancellationToken stop) => Task.Run(async () =>
    {
        var actions = new List<(string, CodeAction)>();
        try
        {
            await ask(action => { lock (actions) Add(action, action.Title); }).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // One that fails keeps the others' fixes from nobody.
            await Console.Error.WriteLineAsync(error.Message).ConfigureAwait(false);
        }

        lock (actions) return actions.ToList();

        void Add(CodeAction action, string title)
        {
            // One with options needs a window of its own to ask for them.
            if (action is CodeActionWithOptions) return;
            if (action.NestedActions.IsEmpty) actions.Add((title, action));
            foreach (var nested in action.NestedActions) Add(nested, $"{title}: {nested.Title}");
        }
    }, stop);

    private static bool CanFix(CodeFixProvider provider, string problem)
    {
        try { return provider.FixableDiagnosticIds.Contains(problem); }
        catch (Exception) { return false; }
    }

    private static Assembly? AssemblyOf(AnalyzerFileReference reference)
    {
        try { return reference.GetAssembly(); }
        catch (Exception) { return null; }
    }

    /// <summary>What the assemblies offer for C#. A type that needs more than itself to be made is left out.</summary>
    private static TProvider[] Exported<TProvider>(IEnumerable<Assembly> assemblies) where TProvider : class =>
        [.. assemblies.SelectMany(TypesOf).Where(type => !type.IsAbstract && type.IsAssignableTo(typeof(TProvider))).Select(Make).OfType<TProvider>()];

    private static object? Make(Type type)
    {
        try
        {
            var languages = type.GetCustomAttribute<ExportCodeFixProviderAttribute>()?.Languages ?? type.GetCustomAttribute<ExportCodeRefactoringProviderAttribute>()?.Languages;
            return languages?.Contains(LanguageNames.CSharp) == true && type.GetConstructor(Type.EmptyTypes) is { } make ? make.Invoke(null) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static IEnumerable<Type> TypesOf(Assembly assembly)
    {
        try { return assembly.GetTypes(); }
        catch (ReflectionTypeLoadException partly) { return partly.Types.OfType<Type>(); }
    }
}
