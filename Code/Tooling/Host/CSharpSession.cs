// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Tooling.Host.Language;
using Fluxion.Code.Tooling.Host.Packages;
using Fluxion.Code.Tooling.Host.Projects;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.QuickInfo;
using Microsoft.CodeAnalysis.Text;
using ProjectInfo = Fluxion.Code.Tooling.Contracts.ProjectInfo;

namespace Fluxion.Code.Tooling.Host;

/// <summary>
/// The open target and its unsaved texts. Each request works on the solution as it was when the request came, which
/// nothing changes any more, so any number of them run side by side.
/// </summary>
internal sealed class CSharpSession(ToolingMemory memory)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (long Revision, SourceText Text)> _texts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Completer _completer = new();
    private readonly Fixer _fixer = new();
    private readonly PackageFeeds _feeds = new();
    private readonly SymbolIndex _symbols = new(memory);
    private (string Target, string Configuration) _identity;
    private Task<Opened>? _opening;
    private ProjectModel _model = ProjectModel.Empty;
    private Views? _views;
    private readonly HashSet<ProjectId> _warm = [];
    private readonly HashSet<ProjectId> _warming = [];

    /// <summary>The solution, and two others for what cannot wait for it.</summary>
    /// <param name="Model">The projects as they were taken over: other ones have other views.</param>
    /// <param name="Draft">For while a project is not compiled yet.</param>
    /// <param name="Typing">For afterwards: what the source generators made last stands in for them, as they would run again for each key.</param>
    private sealed record Views(ProjectModel Model, Solution Real, Solution Draft, Solution Typing)
    {
        public Views Changed(Func<Solution, Solution> change) => this with { Real = change(Real), Draft = change(Draft), Typing = change(Typing) };
    }

    private sealed record Opened(bool IsRemembered, string[] Messages);

    /// <summary>Takes a request's texts at once, and gives the work that answers it.</summary>
    public Func<CancellationToken, Task<LanguageReply>> Take(LanguageRequest request)
    {
        if (request.Operation == LanguageOperation.ChangeSolution)
            return async stop => new LanguageReply(ToolingProtocol.Version, request.Id) { Changes = await SolutionWriter.ChangeAsync(request.Target, request.Changes, stop).ConfigureAwait(false) };

        // The sources know nothing of the projects, and need not wait for them.
        if (request is { Operation: LanguageOperation.Packages, Packages: { Operation: not (PackageOperation.Used or PackageOperation.Ways) } question })
            return async stop => new LanguageReply(ToolingProtocol.Version, request.Id) { Packages = await _feeds.AnswerAsync(question, Path.GetDirectoryName(request.Target)!, stop).ConfigureAwait(false) };

        lock (_gate)
        {
            var identity = (request.Target, request.Configuration);
            if (_opening is null || _opening.IsFaulted || _identity != identity || request.Operation == LanguageOperation.Open)
            {
                _identity = identity;
                _views = null;
                _opening = Task.Run(() => OpenAsync(identity));
            }

            TakeTexts(request);
            if (request.Operation == LanguageOperation.Reread) Reread(request.Files);
            var (opening, views) = (_opening, _views);
            return async stop =>
            {
                var opened = await opening.WaitAsync(stop).ConfigureAwait(false);
                return await AnswerAsync(request, opened, views ?? CurrentViews(), stop).ConfigureAwait(false);
            };
        }
    }

    private Views CurrentViews()
    {
        lock (_gate) return _views ?? throw new OperationCanceledException("Another target was opened.");
    }

    private async Task<LanguageReply> AnswerAsync(LanguageRequest request, Opened opened, Views views, CancellationToken stop)
    {
        var reply = new LanguageReply(ToolingProtocol.Version, request.Id);
        switch (request.Operation)
        {
            case LanguageOperation.Open:
                return reply with { Projects = ProjectsNow(), Unbuilt = UnbuiltNow(), Messages = opened.Messages, IsRemembered = opened.IsRemembered };
            case LanguageOperation.Refresh:
                var (isChanged, messages) = await RefreshAsync((request.Target, request.Configuration), stop).ConfigureAwait(false);
                return isChanged || request.HasMissed ? reply with { Projects = ProjectsNow(), Unbuilt = UnbuiltNow(), Messages = messages } : reply with { IsUnchanged = true };
            case LanguageOperation.Packages: return reply with { Packages = PackagesNow(request.Packages!) };
            case LanguageOperation.Symbols: return reply with { Symbols = await _symbols.FindAsync(request.Name ?? string.Empty, OpenOnes(), stop).ConfigureAwait(false) };
        }

        if (DocumentOf(views.Real, request.Path, request.Framework) is not { } document) return reply;
        // What is wanted while typing does not wait for the first compilation of everything, and neither do the first colors.
        var isTyping = request.Operation is LanguageOperation.Complete or LanguageOperation.Accept or LanguageOperation.Signature or LanguageOperation.Inspect;
        var isDraft = (isTyping || request.TakesDraft) && !IsWarm(views, document.Project.Id);
        if (isDraft || isTyping) document = (isDraft ? views.Draft : views.Typing).GetDocument(document.Id) ?? document;
        var text = await document.GetTextAsync(stop).ConfigureAwait(false);
        var position = Math.Clamp(request.Position, 0, text.Length);
        switch (request.Operation)
        {
            case LanguageOperation.Analyze when isDraft: return reply with { IsDraft = true, Colors = await Analysis.ColorsAsync(document, position, stop).ConfigureAwait(false) };
            case LanguageOperation.Analyze:
                reply = await Analysis.CompilerAsync(reply, document, position, stop).ConfigureAwait(false);
                await KeepGeneratedAsync(views, document.Project, stop).ConfigureAwait(false);
                return reply;
            case LanguageOperation.Lint: return reply with { Problems = await Analysis.AnalyzersAsync(document, stop).ConfigureAwait(false) };
            case LanguageOperation.Complete: return reply with { Completion = await _completer.ListAsync(document, position, request.Id, stop).ConfigureAwait(false) };
            case LanguageOperation.Accept:
                var (edits, caret) = await _completer.AcceptAsync(document, request.Subject, request.Item, stop).ConfigureAwait(false);
                return reply with { Edits = edits, Caret = caret };
            case LanguageOperation.Inspect: return reply with { Detail = await InspectAsync(document, position, stop).ConfigureAwait(false) };
            case LanguageOperation.Signature: return reply with { Call = await Calls.AtAsync(document, position, stop).ConfigureAwait(false) };
            case LanguageOperation.Definition: return await DefineAsync(reply, document, position, stop).ConfigureAwait(false);
            case LanguageOperation.Outline: return reply with { Symbols = await Analysis.OutlineAsync(document, stop).ConfigureAwait(false) };
            case LanguageOperation.Tests: return reply with { Symbols = await new TestLinks(_symbols, OpenOnes(), views.Model.IsTest).FindAsync(document, position, request.Names, stop).ConfigureAwait(false) };
            case LanguageOperation.References: return reply with { References = await Symbols.ReferencesAsync(document, position, stop).ConfigureAwait(false) };
            case LanguageOperation.Rename: return await Symbols.RenameAsync(reply, document, position, request.Name, request.KeepsFormerNames, stop).ConfigureAwait(false);
            case LanguageOperation.Format: return reply with { Changes = await Changes.FormatAsync(document, position, request.Length, stop).ConfigureAwait(false) };
            case LanguageOperation.Fixes: return reply with { Fixes = await _fixer.ListAsync(document, new TextSpan(position, Math.Clamp(request.Length, 0, text.Length - position)), request.Id, stop).ConfigureAwait(false) };
            case LanguageOperation.Fix: return reply with { Changes = await _fixer.ChangesOfAsync(request.Subject, request.Item, stop).ConfigureAwait(false) };
            default: return reply;
        }

        Document[] OpenOnes() => [.. request.OpenDocuments.Select(path => DocumentOf(views.Real, path, request.Framework)).OfType<Document>()];
    }

    /// <summary>Whether a project has been compiled once: from then on a change costs little. Has it compiled if not.</summary>
    private bool IsWarm(Views views, ProjectId project)
    {
        lock (_gate)
        {
            if (_warm.Contains(project)) return true;
            if (!_warming.Add(project)) return false;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                // All it needs is started at once: what does not wait for another project is compiled beside it.
                var needed = views.Real.GetProjectDependencyGraph().GetProjectsThatThisProjectTransitivelyDependsOn(project).Append(project);
                await Task.WhenAll(needed.Select(id => Task.Run(() => views.Real.GetProject(id)!.GetCompilationAsync()))).ConfigureAwait(false);
                if (await KeepGeneratedAsync(views, views.Real.GetProject(project)!, CancellationToken.None).ConfigureAwait(false) is { } typing)
                    await typing.GetProject(project)!.GetCompilationAsync().ConfigureAwait(false);
            }
            finally
            {
                lock (_gate)
                {
                    _warming.Remove(project);
                    // Others may have been taken over meanwhile, which are not compiled by this.
                    if (_views?.Model == views.Model) _warm.Add(project);
                }
            }
        });
        return false;
    }

    /// <summary>Has what the source generators made of a project stand in for them while somebody types. Returns the solution for that, unless the projects are others by now.</summary>
    private async Task<Solution?> KeepGeneratedAsync(Views views, Project project, CancellationToken stop)
    {
        var files = await GeneratedFiles.OfAsync(project, stop).ConfigureAwait(false);
        lock (_gate)
        {
            if (_views?.Model != views.Model) return null;
            _views = _views! with { Typing = files.StandIn(_views.Typing, _views.Real) };
            return _views.Typing;
        }
    }

    // ---- The target

    private async Task<Opened> OpenAsync((string Target, string Configuration) identity)
    {
        if (memory.Recall(identity.Target, identity.Configuration, ProjectJson.Default.ProjectDescriptionArray) is { } remembered)
        {
            TakeOver(identity, remembered);
            return new Opened(true, []);
        }

        var evaluation = await ProjectEvaluator.EvaluateAsync(identity.Target, identity.Configuration, CancellationToken.None).ConfigureAwait(false);
        TakeOver(identity, evaluation.Projects);
        memory.Keep(identity.Target, identity.Configuration, evaluation.Projects, ProjectJson.Default.ProjectDescriptionArray);
        return new Opened(false, evaluation.Messages);
    }

    private async Task<(bool IsChanged, string[] Messages)> RefreshAsync((string Target, string Configuration) identity, CancellationToken stop)
    {
        var evaluation = await ProjectEvaluator.EvaluateAsync(identity.Target, identity.Configuration, stop).ConfigureAwait(false);
        var isChanged = TakeOver(identity, evaluation.Projects);
        if (isChanged) memory.Keep(identity.Target, identity.Configuration, evaluation.Projects, ProjectJson.Default.ProjectDescriptionArray);
        return (isChanged, evaluation.Messages);
    }

    /// <summary>Makes the described projects the open ones. Returns whether they are others than before.</summary>
    private bool TakeOver((string Target, string Configuration) identity, ProjectDescription[] projects)
    {
        ProjectModel before;
        lock (_gate) before = _model;
        var model = before.With(projects);
        var draft = model.Draft();
        lock (_gate)
        {
            if (_identity != identity) throw new OperationCanceledException("Another target was opened.");
            var isCompiledAnew = _views is null || !ReferenceEquals(model.Solution, before.Solution);
            _model = model;
            if (!isCompiledAnew) return projects.Any(project => !before.Projects.Values.Any(project.IsSameAs));
            _warm.Clear();
            var views = new Views(model, model.Solution, draft, model.Solution);
            foreach (var (path, (_, text)) in _texts) views = views.Changed(solution => WithText(solution, path, text));
            _views = views;
            _symbols.Read(identity, model.Solution);
            return true;
        }
    }

    private ProjectInfo[] ProjectsNow()
    {
        ProjectModel model;
        lock (_gate) model = _model;
        return [.. model.Projects.Select(pair => (Description: pair.Value, Project: model.Solution.GetProject(pair.Key)!))
            .OrderBy(item => item.Description.Path, StringComparer.OrdinalIgnoreCase).ThenBy(item => item.Description.Framework, StringComparer.OrdinalIgnoreCase)
            .Select(item => new ProjectInfo(item.Description.Name, item.Description.Path, item.Description.Framework, item.Description.IsRunnable,
                [.. item.Project.Documents.Select(document => document.FilePath!)], item.Description.Projects)
            {
                Packages = item.Description.Packages, Frameworks = item.Description.Frameworks, Files = item.Description.Files,
                IsTest = item.Description.IsTest, Namespace = item.Description.Namespace, CentralVersions = item.Description.CentralVersions,
            })];
    }

    private string[] UnbuiltNow()
    {
        lock (_gate) return [.. _model.Missing.Values.SelectMany(static files => files).Select(static file => Path.GetFileNameWithoutExtension(file)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
    }

    private PackageAnswer PackagesNow(PackageQuestion question)
    {
        ProjectDescription[] projects;
        lock (_gate) projects = [.. _model.Projects.Values];
        if (question.Operation == PackageOperation.Used)
            return new PackageAnswer { Projects = RestoredPackages.Of(projects.OrderBy(static project => project.Path, StringComparer.OrdinalIgnoreCase).ThenBy(static project => project.Framework, StringComparer.OrdinalIgnoreCase)) };
        var asked = projects.Where(project => question.Project is null || project.Path.Equals(question.Project, StringComparison.OrdinalIgnoreCase));
        return new PackageAnswer { Ways = [.. asked.SelectMany(project => RestoredPackages.WaysTo(project, question.Names[0])).DistinctBy(static way => string.Join('\n', way))] };
    }

    // ---- The texts

    private void TakeTexts(LanguageRequest request)
    {
        // Neither says anything about the open files.
        if (request.Operation is LanguageOperation.Open or LanguageOperation.Refresh) return;
        var open = request.OpenDocuments.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var closed in _texts.Keys.Where(path => !open.Contains(path)).ToArray())
        {
            _texts.Remove(closed);
            _views = _views?.Changed(solution => FromDisk(solution, closed));
            _symbols.Read([closed]);
        }

        foreach (var snapshot in request.Documents)
        {
            var isKnown = _texts.TryGetValue(snapshot.Path, out var known);
            if (isKnown && known.Revision == snapshot.Revision) continue;
            var text = isKnown ? Changed(known.Text, snapshot.Text) : SourceText.From(snapshot.Text);
            _texts[snapshot.Path] = (snapshot.Revision, text);
            _views = _views?.Changed(solution => WithText(solution, snapshot.Path, text));
        }
    }

    /// <summary>The new text told as a change of the old, so that only what changed is parsed again.</summary>
    private static SourceText Changed(SourceText old, string text)
    {
        var most = Math.Min(old.Length, text.Length);
        var start = 0;
        while (start < most && old[start] == text[start]) start++;
        var end = 0;
        while (end < most - start && old[old.Length - end - 1] == text[text.Length - end - 1]) end++;
        return old.WithChanges(new TextChange(TextSpan.FromBounds(start, old.Length - end), text[start..(text.Length - end)]));
    }

    private void Reread(string[] paths)
    {
        var closed = paths.Where(path => !_texts.ContainsKey(path)).ToArray();
        var (model, change) = _model.WithFiles(closed);
        _model = model with { Solution = FromDisk(model.Solution, closed) };
        _views = _views?.Changed(solution => FromDisk(change(solution), closed));
        _symbols.Read(closed);
    }

    private static Solution FromDisk(Solution solution, params ReadOnlySpan<string> paths)
    {
        foreach (var path in paths)
        {
            var loader = new FileTextLoader(path, null);
            foreach (var id in solution.GetDocumentIdsWithFilePath(path))
                solution = solution.ContainsDocument(id) ? solution.WithDocumentTextLoader(id, loader, PreservationMode.PreserveValue)
                    : solution.ContainsAdditionalDocument(id) ? solution.WithAdditionalDocumentTextLoader(id, loader, PreservationMode.PreserveValue)
                    : solution.ContainsAnalyzerConfigDocument(id) ? solution.WithAnalyzerConfigDocumentTextLoader(id, loader, PreservationMode.PreserveValue)
                    : solution;
        }

        return solution;
    }

    private static Solution WithText(Solution solution, string path, SourceText text)
    {
        foreach (var id in solution.GetDocumentIdsWithFilePath(path))
            if (solution.GetDocument(id) is not null) solution = solution.WithDocumentText(id, text);
        return solution;
    }

    /// <summary>The file in the project of the wanted framework, or in any that has it.</summary>
    private Document? DocumentOf(Solution solution, string? path, string? framework)
    {
        if (string.IsNullOrEmpty(path)) return null;
        ProjectModel model;
        lock (_gate) model = _model;
        return solution.GetDocumentIdsWithFilePath(path).Select(solution.GetDocument).OfType<Document>()
            .MaxBy(document => string.Equals(model.Projects.GetValueOrDefault(document.Project.Id)?.Framework, framework, StringComparison.OrdinalIgnoreCase));
    }

    // ---- Small questions

    private static async Task<string?> InspectAsync(Document document, int position, CancellationToken stop)
    {
        if (QuickInfoService.GetService(document) is not { } service) return null;
        var item = await service.GetQuickInfoAsync(document, position, stop).ConfigureAwait(false);
        return item is null ? null : string.Join(Environment.NewLine, item.Sections.Select(section => string.Concat(section.TaggedParts.Select(part => part.Text))));
    }

    private static async Task<LanguageReply> DefineAsync(LanguageReply reply, Document document, int position, CancellationToken stop)
    {
        var symbol = await SymbolFinder.FindSymbolAtPositionAsync(document, position, stop).ConfigureAwait(false);
        if (symbol is null) return reply;
        var definition = await SymbolFinder.FindSourceDefinitionAsync(symbol, document.Project.Solution, stop).ConfigureAwait(false) ?? symbol;
        foreach (var location in definition.Locations)
        {
            if (Analysis.PlaceOf(location) is not { } target) continue;
            var tree = location.SourceTree;
            var generated = tree is null || File.Exists(target.Path) ? null : new ReadOnlySource(target.Path, tree.GetText(stop).ToString());
            return reply with { Definition = target, GeneratedSource = generated };
        }

        return reply;
    }
}
