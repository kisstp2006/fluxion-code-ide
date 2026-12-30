// SPDX-License-Identifier: MIT OR Apache-2.0
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Fluxion.Code.Tooling.Host.Projects;

/// <summary>What the source generators of a project made. It can stand in for them where nobody can wait until they have run again.</summary>
/// <param name="Texts">The files by their paths, which are on no disk.</param>
internal sealed record GeneratedFiles(ProjectId Project, Dictionary<string, SourceText> Texts)
{
    public static async Task<GeneratedFiles> OfAsync(Project project, CancellationToken stop)
    {
        var texts = new Dictionary<string, SourceText>(StringComparer.Ordinal);
        foreach (var file in await project.GetSourceGeneratedDocumentsAsync(stop).ConfigureAwait(false)) texts[file.FilePath!] = await file.GetTextAsync(stop).ConfigureAwait(false);
        return new GeneratedFiles(project.Id, texts);
    }

    /// <summary>The solution with these files in place of the generators, and of what they made before.</summary>
    /// <param name="written">The solution with only the files that somebody wrote.</param>
    public Solution StandIn(Solution solution, Solution written)
    {
        if (solution.GetProject(Project) is not { } project) return solution;
        if (project.AnalyzerReferences.Count > 0) solution = solution.WithProjectAnalyzerReferences(Project, []);
        var before = project.Documents.Where(file => !written.ContainsDocument(file.Id)).ToDictionary(file => file.FilePath!, StringComparer.Ordinal);
        solution = solution.RemoveDocuments([.. before.Where(file => !Texts.ContainsKey(file.Key)).Select(file => file.Value.Id)]);
        foreach (var (path, file) in before)
            if (Texts.TryGetValue(path, out var text) && !(file.TryGetText(out var old) && old.ContentEquals(text))) solution = solution.WithDocumentText(file.Id, text);
        return solution.AddDocuments([.. Texts.Where(file => !before.ContainsKey(file.Key)).Select(file => DocumentInfo.Create(DocumentId.CreateNewId(Project), Path.GetFileName(file.Key),
            loader: TextLoader.From(TextAndVersion.Create(file.Value, VersionStamp.Create())), filePath: file.Key))]);
    }
}
