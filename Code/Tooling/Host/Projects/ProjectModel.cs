// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Host.Mef;

namespace Fluxion.Code.Tooling.Host.Projects;

/// <summary>The compiler's view of described projects. Another set of descriptions changes only the projects that differ.</summary>
internal sealed record ProjectModel(Solution Solution, ImmutableDictionary<ProjectId, ProjectDescription> Projects)
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    public static ProjectModel Empty { get; } = new(new AdhocWorkspace(MefHostServices.Create(MefHostServices.DefaultAssemblies.Concat(
    [
        Assembly.Load("Microsoft.CodeAnalysis.Features"),
        Assembly.Load("Microsoft.CodeAnalysis.CSharp.Features"),
    ]).Distinct())).CurrentSolution, ImmutableDictionary<ProjectId, ProjectDescription>.Empty);

    public ProjectModel With(ProjectDescription[] descriptions)
    {
        var known = Projects.ToDictionary(pair => pair.Value.Key, pair => (Id: pair.Key, Description: pair.Value));
        var ids = descriptions.ToDictionary(project => project.Key, project => known.TryGetValue(project.Key, out var old) ? old.Id : ProjectId.CreateNewId(project.Name));
        // Projects name each other by the files they make.
        var makers = new Dictionary<string, ProjectId>(Paths);
        foreach (var project in descriptions)
            foreach (var output in project.Outputs) makers.TryAdd(output, ids[project.Key]);

        var present = new ConcurrentDictionary<string, bool>(Paths);
        var changed = descriptions.Where(project => !known.TryGetValue(project.Key, out var old) || !old.Description.IsCompiledAs(project)).ToArray();
        var solution = Solution;
        foreach (var id in Projects.Keys.Except(ids.Values)) solution = solution.RemoveProject(id);
        var made = new ProjectInfo[changed.Length];
        Parallel.For(0, changed.Length, index => made[index] = InfoOf(changed[index], ids[changed[index].Key], makers, present));
        foreach (var info in made)
        {
            if (solution.ContainsProject(info.Id)) solution = solution.RemoveProject(info.Id);
            solution = solution.AddProject(info);
        }

        return new ProjectModel(solution, descriptions.ToImmutableDictionary(project => ids[project.Key]));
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

    private ProjectInfo InfoOf(ProjectDescription project, ProjectId id, Dictionary<string, ProjectId> makers, ConcurrentDictionary<string, bool> present)
    {
        var folder = Path.GetDirectoryName(project.Path)!;
        var arguments = CSharpCommandLineParser.Default.Parse(project.Arguments, folder, sdkDirectory: null);
        // A file that was never built, or not restored, is left out: with it nothing of the project would be read.
        var missing = arguments.MetadataReferences.Select(reference => reference.Reference).Where(path => !present.GetOrAdd(path, File.Exists)).ToArray();
        var given = missing.Length == 0 ? project.Arguments : [.. project.Arguments.Where(argument => !missing.Any(path => NamesReference(argument, path)))];
        var read = CommandLineProject.CreateProjectInfo(project.Name, LanguageNames.CSharp, given, folder, Solution.Workspace);

        var references = new Dictionary<ProjectId, ProjectReference>();
        foreach (var output in project.References)
            if (makers.TryGetValue(output, out var maker) && maker != id) references[maker] = new ProjectReference(maker);
        var files = new List<MetadataReference>();
        foreach (var reference in read.MetadataReferences)
        {
            if (reference is PortableExecutableReference { FilePath: { } path } && makers.TryGetValue(path, out var maker) && maker != id)
                references[maker] = new ProjectReference(maker, reference.Properties.Aliases, reference.Properties.EmbedInteropTypes);
            else files.Add(reference);
        }

        return ProjectInfo.Create(id, VersionStamp.Create(), project.Name, read.AssemblyName, LanguageNames.CSharp, project.Path, project.Outputs.FirstOrDefault(),
                read.CompilationOptions, read.ParseOptions, Own(read.Documents.Select(document => document.FilePath!)), references.Values, files, read.AnalyzerReferences,
                Own(read.AdditionalDocuments.Select(document => document.FilePath!)))
            .WithAnalyzerConfigDocuments(Own(arguments.AnalyzerConfigPaths));

        static bool NamesReference(string argument, string path) => argument.StartsWith("/r", StringComparison.OrdinalIgnoreCase) &&
            argument.AsSpan().TrimEnd('"').EndsWith(path, StringComparison.OrdinalIgnoreCase);

        IEnumerable<DocumentInfo> Own(IEnumerable<string> paths) => paths.Distinct(Paths).Select(path =>
            DocumentInfo.Create(DocumentId.CreateNewId(id), Path.GetFileName(path), loader: new FileTextLoader(path, null), filePath: path));
    }
}
