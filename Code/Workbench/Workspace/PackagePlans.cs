// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Globalization;
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Tooling.Contracts;

namespace Fluxion.Code.Workbench.Workspace;

/// <summary>What a project is to have of a package.</summary>
/// <param name="Version">Null where it is to have none.</param>
public sealed record PackageStep(string Project, string Name, string? Version);

/// <summary>How far an update may go.</summary>
public enum UpdateLevel { Newest, SameMajor, Patch }

/// <param name="Others">The projects that get the version too, because it is kept for all of them.</param>
/// <param name="Elsewhere">The projects that do not say the package themselves, so that it cannot be changed there.</param>
/// <param name="Lines">What is taken out and put in, file by file.</param>
public sealed record PackagePlan(FileChange[] Changes, string[] Others, string[] Elsewhere, PlannedLine[] Lines);

/// <param name="Sign">'+' or '-', or a space for the name of a file.</param>
public sealed record PlannedLine(char Sign, string Text);

/// <summary>What changing packages comes to in the files of the projects.</summary>
public static class PackagePlans
{
    private const string Reference = "PackageReference", Central = "PackageVersion", Version = "Version", Override = "VersionOverride";
    private const StringComparison Same = StringComparison.OrdinalIgnoreCase;

    public static PackagePlan Make(PackageStep[] steps, ProjectInfo[] projects, IReadOnlyDictionary<string, string> open)
    {
        var texts = new Dictionary<string, (string Before, ProjectText Now)>(StringComparer.OrdinalIgnoreCase);
        var (others, elsewhere) = (new List<string>(), new List<string>());
        foreach (var step in steps)
        {
            var project = projects.First(project => project.Path.Equals(step.Project, Same));
            var (text, central) = (TextOf(project.Path), project.CentralVersions is { } file ? TextOf(file) : null);
            var item = ItemOf(text, Reference, step.Name);
            if (item is null && project.Packages.Any(package => package.IsFromSdk && package.Name.Equals(step.Name, Same)))
            {
                elsewhere.Add(project.Name);
                continue;
            }

            if (step.Version is not { } version)
            {
                if (!text.RemoveItem(Reference, step.Name)) elsewhere.Add(project.Name);
                else if (central is not null && !Sharing(project, step.Name).Any()) central.RemoveItem(Central, step.Name);
                continue;
            }

            var hasIt = projects.Any(other => other.Path.Equals(project.Path, Same) && Has(other, step.Name));
            if (item is null && !hasIt)
            {
                if (central is null) text.AddItem(Reference, step.Name, (Version, version));
                else text.AddItem(Reference, step.Name);
            }

            if (item?[Override] is not null) text.SetItem(Reference, step.Name, Override, version);
            else if (central is not null)
            {
                var known = ItemOf(central, Central, step.Name);
                if (known is null) central.AddItem(Central, step.Name, (Version, version));
                else if (known[Version] != version)
                {
                    central.SetItem(Central, step.Name, Version, version);
                    others.AddRange(Sharing(project, step.Name).Select(static other => other.Name));
                }
            }
            else if (item is not null) text.SetItem(Reference, step.Name, Version, version);
            else if (hasIt) elsewhere.Add(project.Name);
        }

        var changed = texts.Where(static pair => pair.Value.Now.Text != pair.Value.Before).ToArray();
        return new PackagePlan([.. changed.Select(static pair => FileChange.Between(pair.Key, pair.Value.Before, pair.Value.Now.Text))], [.. others.Distinct()], [.. elsewhere.Distinct()],
            [.. changed.SelectMany(static pair => LinesOf(Path.GetFileName(pair.Key), pair.Value.Before, pair.Value.Now.Text))]);

        ProjectText TextOf(string path)
        {
            if (texts.TryGetValue(path, out var known)) return known.Now;
            var before = ProjectPlans.TextOf(path, open);
            return (texts[path] = (before, new ProjectText(before))).Now;
        }

        // The projects with the same file of versions that have the package, and are not told to change it themselves.
        IEnumerable<ProjectInfo> Sharing(ProjectInfo project, string name) => projects.Where(other => string.Equals(other.CentralVersions, project.CentralVersions, Same) && Has(other, name) &&
            !steps.Any(step => step.Project.Equals(other.Path, Same) && step.Name.Equals(name, Same))).DistinctBy(static other => other.Path, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Each package of each project once, whatever number of frameworks it is for: those it asks for, and then what came with them.</summary>
    /// <param name="restored">What is known from the last restore. It may be older than the projects.</param>
    public static IEnumerable<(ProjectInfo Project, UsedPackage Package)> InUse(ProjectInfo[] projects, ProjectPackages[] restored)
    {
        foreach (var frameworks in projects.GroupBy(static project => project.Path, StringComparer.OrdinalIgnoreCase))
        {
            var known = restored.Where(used => used.Project.Equals(frameworks.Key, Same)).SelectMany(static used => used.Packages).ToLookup(static package => package.Name, StringComparer.OrdinalIgnoreCase);
            var asked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var project in frameworks)
                foreach (var package in project.Packages)
                    if (asked.Add(package.Name)) yield return (project, known[package.Name].FirstOrDefault(used => package.IsFromSdk ? used.IsFromSdk : used.Asked is not null && used.Asked == package.Version) ?? UsedPackage.Of(package));
            foreach (var others in known)
                if (!asked.Contains(others.Key) && others.All(static used => used.Asked is null)) yield return (frameworks.First(), others.First());
        }
    }

    /// <summary>Whether a file has the project ask for it.</summary>
    private static bool Has(ProjectInfo project, string name) => project.Packages.Any(package => !package.IsFromSdk && package.Name.Equals(name, Same));
    private static ProjectItem? ItemOf(ProjectText text, string kind, string name) => text.Items(kind).FirstOrDefault(item => item.Include.Equals(name, Same));

    private static IEnumerable<PlannedLine> LinesOf(string file, string before, string after)
    {
        var (old, now) = (before.Split('\n'), after.Split('\n'));
        return [new PlannedLine(' ', file), .. Without(old, now).Select(static line => new PlannedLine('-', line)), .. Without(now, old).Select(static line => new PlannedLine('+', line))];

        static IEnumerable<string> Without(string[] lines, string[] others)
        {
            var known = others.ToHashSet();
            return lines.Where(line => !known.Contains(line) && !string.IsNullOrWhiteSpace(line)).Select(static line => line.Trim());
        }
    }

    // ---- Versions

    /// <summary>The version to update to, or null where there is none that is newer.</summary>
    /// <param name="versions">The newest first.</param>
    public static string? NewerThan(string? current, IEnumerable<PackageVersion> versions, UpdateLevel level, bool hasPreviews)
    {
        if (current is null || Numbers(current) is not { } now) return null;
        // Who has a preview wants to hear of the next one.
        var takesPreviews = hasPreviews || now.Preview.Length > 0;
        foreach (var version in versions)
        {
            if (Compare(version.Version, current) <= 0) return null;
            if (version.IsPreview && !takesPreviews || Numbers(version.Version) is not { } other) continue;
            if (level == UpdateLevel.Newest || other.Parts[0] == now.Parts[0] && (level == UpdateLevel.SameMajor || other.Parts[1] == now.Parts[1])) return version.Version;
        }

        return null;
    }

    /// <summary>Which of two versions is the later one, as packages count them: a preview comes before what it is one of.</summary>
    public static int Compare(string left, string right)
    {
        if (Numbers(left) is not { } one || Numbers(right) is not { } other) return string.Compare(left, right, Same);
        for (var index = 0; index < one.Parts.Length; index++)
            if (one.Parts[index].CompareTo(other.Parts[index]) is not 0 and var order) return order;
        if (one.Preview.Length == 0 || other.Preview.Length == 0) return other.Preview.Length.CompareTo(one.Preview.Length);
        var (names, others) = (one.Preview.Split('.'), other.Preview.Split('.'));
        for (var index = 0; index < Math.Min(names.Length, others.Length); index++)
        {
            var isNumber = int.TryParse(names[index], NumberStyles.None, CultureInfo.InvariantCulture, out var number);
            var isOther = int.TryParse(others[index], NumberStyles.None, CultureInfo.InvariantCulture, out var second);
            var order = isNumber && isOther ? number.CompareTo(second) : isNumber != isOther ? isNumber ? -1 : 1 : string.Compare(names[index], others[index], Same);
            if (order != 0) return order;
        }

        return names.Length.CompareTo(others.Length);
    }

    /// <summary>The version that a project asks for, which may be the least of a range.</summary>
    public static string? LeastOf(string? asked) => asked?.TrimStart('[', '(').Split(',', ']', ')')[0].Trim() is { Length: > 0 } least ? least : null;

    private static (int[] Parts, string Preview)? Numbers(string version)
    {
        const int MostParts = 4;
        var text = version.Split('+')[0];
        var dash = text.IndexOf('-');
        var numbers = (dash < 0 ? text : text[..dash]).Split('.');
        var parts = new int[MostParts];
        if (numbers.Length > MostParts) return null;
        for (var index = 0; index < numbers.Length; index++)
            if (!int.TryParse(numbers[index], NumberStyles.None, CultureInfo.InvariantCulture, out parts[index])) return null;
        return (parts, dash < 0 ? string.Empty : text[(dash + 1)..]);
    }
}
