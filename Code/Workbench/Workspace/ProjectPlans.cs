// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Tooling.Contracts;

namespace Fluxion.Code.Workbench.Workspace;

/// <summary>What making and changing projects comes to in files. Nothing is written here.</summary>
public static class ProjectPlans
{
    public const string ProjectReference = "ProjectReference", Include = "Include";
    /// <summary>What a template has the name of its file as, and the namespace of its folder.</summary>
    public const string NameValue = "name", NamespaceValue = "namespace";
    private const char Mark = '$';

    /// <summary>The projects on the way from one back to another that is to refer to it, or null where a reference closes no circle.</summary>
    public static string[]? CircleOf(string from, string to, IEnumerable<ProjectInfo> projects)
    {
        var references = projects.ToLookup(static project => project.Path, static project => project.References, StringComparer.OrdinalIgnoreCase);
        var before = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { [to] = null };
        var waiting = new Queue<string>([to]);
        while (waiting.TryDequeue(out var at))
        {
            if (at.Equals(from, StringComparison.OrdinalIgnoreCase))
            {
                var names = new List<string>();
                for (string? step = at; step is not null; step = before[step]) names.Insert(0, Path.GetFileNameWithoutExtension(step));
                return [.. names];
            }

            foreach (var next in references[at].SelectMany(static paths => paths))
                if (before.TryAdd(next, at)) waiting.Enqueue(next);
        }

        return null;
    }

    /// <summary>The namespace of a file in a folder of a project.</summary>
    public static string NamespaceOf(string root, string projectFolder, string folder)
    {
        var way = Path.GetRelativePath(projectFolder, folder);
        if (way == "." || way.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(way)) return root;
        return string.Join('.', way.Split(Path.DirectorySeparatorChar).Select(NameOf).Prepend(root).Where(static part => part.Length > 0));
    }

    /// <summary>A name that code can have.</summary>
    public static string NameOf(string text)
    {
        var name = new StringBuilder(text.Length + 1);
        if (text.Length > 0 && char.IsDigit(text[0])) name.Append('_');
        foreach (var letter in text) name.Append(char.IsLetterOrDigit(letter) || letter is '_' or '.' ? letter : '_');
        return name.ToString();
    }

    /// <summary>Has the projects that refer to one refer to where it is now.</summary>
    /// <param name="projects">The files of the projects with their texts.</param>
    public static FileChange[] Rename(string from, string to, IEnumerable<(string Path, string Text)> projects)
    {
        var changes = new List<FileChange>();
        foreach (var (path, text) in projects)
        {
            var home = Path.GetDirectoryName(path)!;
            if (ChangeOf(path, text, project =>
                {
                    foreach (var item in project.Items(ProjectReference).ToArray())
                    {
                        if (!Path.GetFullPath(item.Include, home).Equals(from, StringComparison.OrdinalIgnoreCase)) continue;
                        var way = Path.GetRelativePath(home, to);
                        project.SetItem(ProjectReference, item.Include, Include, item.Include.Contains('/') ? way.Replace('\\', '/') : way);
                    }
                }) is { } change) changes.Add(change);
        }

        return [.. changes];
    }

    /// <summary>What changing a project comes to, or null where it leaves the text as it is.</summary>
    public static FileChange? ChangeOf(string path, string text, Action<ProjectText> change)
    {
        var project = new ProjectText(text);
        change(project);
        return project.Text == text ? null : FileChange.Between(path, text, project.Text);
    }

    /// <summary>A file's text as it is open, or as it is on the disk.</summary>
    public static string TextOf(string path, IReadOnlyDictionary<string, string> open) => open.GetValueOrDefault(path) ?? EditorDocument.Open(path).Text;

    /// <summary>Takes the versions out of new projects to where the solution keeps them, if it does.</summary>
    public static FileChange[] MoveVersions(string[] projects, IReadOnlyDictionary<string, string> open)
    {
        var changes = new List<FileChange>();
        foreach (var group in projects.GroupBy(static project => CentralVersions.FileFor(Path.GetDirectoryName(project)!)))
        {
            if (group.Key is not { } file) continue;
            var before = TextOf(file, open);
            var central = new ProjectText(before);
            changes.AddRange(group.Select(project => ChangeOf(project, TextOf(project, open), text => CentralVersions.Move(text, central))).OfType<FileChange>());
            if (central.Text != before) changes.Add(FileChange.Between(file, before, central.Text));
        }

        return [.. changes];
    }

    /// <summary>The text of a solution of these projects.</summary>
    public static string SolutionOf(string file, IEnumerable<string> projects)
    {
        var text = new StringBuilder("<Solution>\n");
        foreach (var project in projects) text.Append($"  <Project Path=\"{SecurityElement.Escape(Path.GetRelativePath(Path.GetDirectoryName(file)!, project).Replace('\\', '/'))}\" />\n");
        return text.Append("</Solution>\n").ToString();
    }

    /// <summary>The files a solution starts with.</summary>
    /// <param name="values">What stands for each name between two marks.</param>
    public static FileChange[] NewSolution(string file, IEnumerable<(string Name, string Text)> files, IReadOnlyDictionary<string, string> values) =>
        [.. files.Select(made => FileChange.Made(Path.Combine(Path.GetDirectoryName(file)!, made.Name), Fill(made.Text, values)))];

    /// <summary>Makes a template of a file: its own name and namespace are left to the files that are made of it.</summary>
    /// <param name="name">The file's name without its ending.</param>
    public static string AsTemplate(string text, string name)
    {
        text = Regex.Replace(text, @"(?<=^\s*namespace\s+)[\w.]+", $"$${NamespaceValue}$$", RegexOptions.Multiline);
        return name.Length == 0 ? text : Regex.Replace(text, $@"(?<![\w$]){Regex.Escape(name)}(?![\w$])", $"$${NameValue}$$");
    }

    /// <summary>Puts values in the place of their names. A name that is not known stays as it is.</summary>
    public static string Fill(string text, IReadOnlyDictionary<string, string> values)
    {
        foreach (var (name, value) in values) text = text.Replace($"{Mark}{name}{Mark}", value, StringComparison.Ordinal);
        return text;
    }
}
