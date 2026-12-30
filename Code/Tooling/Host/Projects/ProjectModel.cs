// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Host.Mef;

namespace Fluxion.Code.Tooling.Host.Projects;

/// <summary>The compiler's view of described projects. Another set of descriptions changes only the projects that differ.</summary>
/// <param name="Missing">The files that a project names and that were not there, for the projects that have any.</param>
/// <param name="Assumed">The projects that were given a file, or lost one, before they were described anew.</param>
internal sealed record ProjectModel(Solution Solution, ImmutableDictionary<ProjectId, ProjectDescription> Projects, ImmutableDictionary<ProjectId, string[]> Missing, ImmutableHashSet<ProjectId> Assumed)
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    public static ProjectModel Empty { get; } = new(new AdhocWorkspace(MefHostServices.Create(MefHostServices.DefaultAssemblies.Concat(
    [
        Assembly.Load("Microsoft.CodeAnalysis.Features"),
        Assembly.Load("Microsoft.CodeAnalysis.CSharp.Features"),
    ]).Distinct())).CurrentSolution, ImmutableDictionary<ProjectId, ProjectDescription>.Empty, ImmutableDictionary<ProjectId, string[]>.Empty, []);

    /// <summary>Whether a project is one of tests: it says so, or is called so.</summary>
    public bool IsTest(Project project) => Projects.GetValueOrDefault(project.Id)?.IsTest == true ||
        project.Name.EndsWith("Tests", StringComparison.OrdinalIgnoreCase) || project.Name.EndsWith("Test", StringComparison.OrdinalIgnoreCase);

    public ProjectModel With(ProjectDescription[] descriptions)
    {
        var known = Projects.ToDictionary(pair => pair.Value.Key, pair => (Id: pair.Key, Description: pair.Value));
        var ids = descriptions.ToDictionary(project => project.Key, project => known.TryGetValue(project.Key, out var old) ? old.Id : ProjectId.CreateNewId(project.Name));
        // Projects name each other by the files they make.
        var makers = new Dictionary<string, ProjectId>(Paths);
        foreach (var project in descriptions)
            foreach (var output in project.Outputs) makers.TryAdd(output, ids[project.Key]);

        var present = new ConcurrentDictionary<string, bool>(Paths);
        // One that did without a file is made anew once that is there, as after the first build of a source generator, and after each further build of it.
        var changed = descriptions.Where(project => !known.TryGetValue(project.Key, out var old) || !old.Description.IsCompiledAs(project) || Missing.GetValueOrDefault(old.Id, []).Any(File.Exists) ||
            Assumed.Contains(old.Id) || BuiltFiles.HaveChanged(Solution.GetProject(old.Id)!)).ToArray();
        var (solution, missing) = (Solution, Missing);
        foreach (var id in Projects.Keys.Except(ids.Values)) (solution, missing) = (solution.RemoveProject(id), missing.Remove(id));
        var made = new (ProjectInfo Info, string[] Missing)[changed.Length];
        Parallel.For(0, changed.Length, index => made[index] = InfoOf(changed[index], ids[changed[index].Key], makers, present));
        foreach (var (info, without) in made)
        {
            if (solution.ContainsProject(info.Id)) solution = solution.RemoveProject(info.Id);
            solution = solution.AddProject(info);
            missing = without.Length > 0 ? missing.SetItem(info.Id, without) : missing.Remove(info.Id);
        }

        return new ProjectModel(solution, descriptions.ToImmutableDictionary(project => ids[project.Key]), missing, []);
    }

    /// <summary>
    /// The projects with files that came or went and that are not code, but what code is generated from. Until the projects are
    /// described anew, a file is taken to belong to those that have others of its kind.
    /// </summary>
    /// <returns>The projects, and the same change for other views of them.</returns>
    public (ProjectModel Model, Func<Solution, Solution> Change) WithFiles(string[] paths)
    {
        var (added, removed) = (new List<(DocumentId Id, string Path)>(), new List<DocumentId>());
        foreach (var path in paths)
        {
            var known = Solution.GetDocumentIdsWithFilePath(path);
            if (!File.Exists(path)) removed.AddRange(known.Where(Solution.ContainsAdditionalDocument));
            else if (known.IsEmpty)
                added.AddRange(Solution.Projects.Where(project => project.AdditionalDocuments.Any(other => Path.GetExtension(other.FilePath.AsSpan()).Equals(Path.GetExtension(path.AsSpan()), StringComparison.OrdinalIgnoreCase)))
                    .Select(project => (DocumentId.CreateNewId(project.Id), path)));
        }

        return added.Count + removed.Count == 0 ? (this, static solution => solution)
            : (this with { Solution = Change(Solution), Assumed = Assumed.Union(added.Select(static file => file.Id).Concat(removed).Select(static id => id.ProjectId)) }, Change);

        Solution Change(Solution solution)
        {
            foreach (var id in removed) solution = solution.RemoveAdditionalDocument(id);
            foreach (var (id, path) in added) solution = solution.AddAdditionalDocument(id, Path.GetFileName(path), string.Empty, filePath: path).WithAdditionalDocumentTextLoader(id, new FileTextLoader(path, null), PreservationMode.PreserveValue);
            return solution;
        }
    }

    /// <summary>
    /// The same projects, each on its own: what it refers to is taken as it was last built, and nothing is generated for
    /// it. It answers in a fraction of the time, for what need not be exact, while the real one is being compiled.
    /// </summary>
    public Solution Draft()
    {
        var built = new Dictionary<ProjectId, MetadataReference>();
        foreach (var (id, project) in Projects)
            // Read whole: a file held open could not be built again.
            if (project.Outputs.FirstOrDefault(File.Exists) is { } path) built[id] = MetadataReference.CreateFromImage(File.ReadAllBytes(path), filePath: path);
        var graph = Solution.GetProjectDependencyGraph();
        var draft = Solution;
        foreach (var id in Projects.Keys)
        {
            var needed = graph.GetProjectsThatThisProjectTransitivelyDependsOn(id);
            draft = draft.WithProjectAnalyzerReferences(id, []);
            if (!needed.All(built.ContainsKey)) continue;
            draft = draft.WithProjectReferences(id, []).WithProjectMetadataReferences(id, [.. Solution.GetProject(id)!.MetadataReferences, .. needed.Select(other => built[other])]);
        }

        return draft;
    }

    private (ProjectInfo Info, string[] Missing) InfoOf(ProjectDescription project, ProjectId id, Dictionary<string, ProjectId> makers, ConcurrentDictionary<string, bool> present)
    {
        var folder = Path.GetDirectoryName(project.Path)!;
        var arguments = CSharpCommandLineParser.Default.Parse(project.Arguments, folder, sdkDirectory: null);
        // A file that was never built, or not restored, is left out: with it nothing of the project would be read.
        string[] references = [.. arguments.MetadataReferences.Select(static reference => reference.Reference).Where(IsMissing)], analyzers = [.. arguments.AnalyzerReferences.Select(static reference => reference.FilePath).Where(IsMissing)];
        string[] missing = [.. references, .. analyzers];
        var given = missing.Length == 0 ? project.Arguments : [.. project.Arguments.Where(argument => !missing.Any(path => NamesFile(argument, path)))];
        var read = CommandLineProject.CreateProjectInfo(project.Name, LanguageNames.CSharp, given, folder, Solution.Workspace);

        var projects = new Dictionary<ProjectId, ProjectReference>();
        foreach (var output in project.References)
            if (makers.TryGetValue(output, out var maker) && maker != id) projects[maker] = new ProjectReference(maker);
        var files = new List<MetadataReference>();
        foreach (var reference in read.MetadataReferences)
        {
            if (reference is PortableExecutableReference { FilePath: { } path } && makers.TryGetValue(path, out var maker) && maker != id)
                projects[maker] = new ProjectReference(maker, reference.Properties.Aliases, reference.Properties.EmbedInteropTypes);
            else files.Add(BuiltFiles.Of(reference));
        }

        var info = ProjectInfo.Create(id, VersionStamp.Create(), project.Name, read.AssemblyName, LanguageNames.CSharp, project.Path, project.Outputs.FirstOrDefault(),
                read.CompilationOptions, read.ParseOptions, Own(read.Documents.Select(document => document.FilePath!)), projects.Values, files, read.AnalyzerReferences.Select(BuiltFiles.Of),
                Own(read.AdditionalDocuments.Select(document => document.FilePath!)))
            .WithAnalyzerConfigDocuments(Own(arguments.AnalyzerConfigPaths));
        // What another project makes is taken from its source, unless the compiler is to run it.
        return (info, [.. references.Select(Whole).Where(path => !makers.ContainsKey(path)), .. analyzers.Select(Whole)]);

        string Whole(string path) => Path.GetFullPath(path, folder);
        bool IsMissing(string path) => !present.GetOrAdd(Whole(path), File.Exists);

        static bool NamesFile(string argument, string path) => (argument.StartsWith("/r", StringComparison.OrdinalIgnoreCase) || argument.StartsWith("/a", StringComparison.OrdinalIgnoreCase)) &&
            argument.AsSpan().TrimEnd('"').EndsWith(path, StringComparison.OrdinalIgnoreCase);

        IEnumerable<DocumentInfo> Own(IEnumerable<string> paths) => paths.Distinct(Paths).Select(path =>
            DocumentInfo.Create(DocumentId.CreateNewId(id), Path.GetFileName(path), loader: new FileTextLoader(path, null), filePath: path));
    }
}
