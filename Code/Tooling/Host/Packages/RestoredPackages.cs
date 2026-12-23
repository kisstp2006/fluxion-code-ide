// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Tooling.Host.Projects;
using NuGet.Common;
using NuGet.Frameworks;
using NuGet.LibraryModel;
using NuGet.ProjectModel;
using NuGet.Versioning;

namespace Fluxion.Code.Tooling.Host.Packages;

/// <summary>What the last restore of a project left behind. It asks nobody.</summary>
internal static class RestoredPackages
{
    /// <summary>More ways than these say nothing new.</summary>
    private const int MostWays = 12;

    public static ProjectPackages[] Of(IEnumerable<ProjectDescription> projects) => [.. projects.AsParallel().AsOrdered().Select(Of)];

    private static ProjectPackages Of(ProjectDescription project)
    {
        if (Read(project) is not var (file, target))
            return new ProjectPackages(project.Path, project.Framework, project.Packages.Length == 0, [.. project.Packages.Select(UsedPackage.Of)]);

        var warnings = file.LogMessages.Where(static message => message.LibraryId is not null && message.Level >= LogLevel.Warning).ToLookup(static message => message.LibraryId!, StringComparer.OrdinalIgnoreCase);
        var libraries = target.Libraries.Where(static library => library is { Name: not null, Version: not null } && library.Type != "project").ToDictionary(static library => library.Name!, StringComparer.OrdinalIgnoreCase);
        var asked = AskedOf(file, target).ToLookup(static dependency => dependency.AutoReferenced);
        var restored = asked[false].ToDictionary(static dependency => dependency.Name, static dependency => dependency.LibraryRange.VersionRange, StringComparer.OrdinalIgnoreCase);
        var sdks = asked[true].Select(static dependency => dependency.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var direct = project.Packages.Select(package =>
        {
            var version = libraries.GetValueOrDefault(package.Name)?.Version?.ToNormalizedString();
            if (package.IsFromSdk) return version is null ? UsedPackage.Of(package) : Used(package.Name, null, version);
            // What was found for another version says nothing about the one that is asked for now.
            return IsSame(package, restored) ? Used(package.Name, package.Version ?? string.Empty, version) : UsedPackage.Of(package);
        });
        var names = project.Packages.Select(static package => package.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var others = libraries.Values.Where(library => !names.Contains(library.Name!)).Select(library => Used(library.Name!, null, library.Version!.ToNormalizedString())).OrderBy(static package => package.Name, StringComparer.OrdinalIgnoreCase);
        // The SDK may bring some that are only known when they are restored.
        var isRestored = restored.Count == project.Packages.Count(static package => !package.IsFromSdk) && project.Packages.All(package => package.IsFromSdk ? libraries.ContainsKey(package.Name) : IsSame(package, restored));
        return new ProjectPackages(project.Path, project.Framework, isRestored, [.. direct, .. others]);

        UsedPackage Used(string name, string? asked, string? version)
        {
            var worst = warnings[name].OrderByDescending(static message => RiskOf(message.Code)).ThenByDescending(static message => message.Level).FirstOrDefault();
            return new UsedPackage(name, asked, version) { IsFromSdk = asked is null && sdks.Contains(name), Risk = worst is null ? PackageRisk.None : RiskOf(worst.Code), Warning = worst?.Message, Code = worst?.Code.ToString() };
        }
    }

    public static string[][] WaysTo(ProjectDescription project, string package)
    {
        if (Read(project) is not var (_, target)) return [];
        var libraries = target.Libraries.Where(static library => library.Name is not null).ToDictionary(static library => library.Name!, StringComparer.OrdinalIgnoreCase);
        var ways = new List<string[]>();
        // The shortest come first, and each package is gone through once.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var next = new Queue<string[]>(project.Packages.Select(static direct => direct.Name).Concat(target.Libraries.Where(static library => library.Type == "project").Select(static library => library.Name!)).Select(name => (string[])[name]));
        while (next.TryDequeue(out var way) && ways.Count < MostWays)
        {
            if (way[^1].Equals(package, StringComparison.OrdinalIgnoreCase))
            {
                ways.Add([project.Name, .. way.Select(name => libraries.GetValueOrDefault(name) is { Type: not "project", Version: { } version } ? $"{name} {version.ToNormalizedString()}" : name)]);
                continue;
            }

            if (!seen.Add(way[^1]) || libraries.GetValueOrDefault(way[^1]) is not { } library) continue;
            foreach (var dependency in library.Dependencies) next.Enqueue([.. way, dependency.Id]);
        }

        return [.. ways];
    }

    private static (LockFile, LockFileTarget)? Read(ProjectDescription project)
    {
        if (project.Assets is not { } path || !File.Exists(path)) return null;
        var file = LockFileUtilities.GetLockFile(path, NullLogger.Instance);
        var framework = NuGetFramework.Parse(project.Framework);
        return file?.Targets.FirstOrDefault(target => target.RuntimeIdentifier is null && target.TargetFramework.Equals(framework)) is { } found ? (file, found) : null;
    }

    /// <summary>What the project asked for when it was restored, itself or through the SDK.</summary>
    private static IEnumerable<LibraryDependency> AskedOf(LockFile file, LockFileTarget target) =>
        file.PackageSpec?.TargetFrameworks.FirstOrDefault(framework => framework.FrameworkName.Equals(target.TargetFramework))?.Dependencies ?? [];

    private static bool IsSame(PackageInfo package, Dictionary<string, VersionRange?> restored) => restored.TryGetValue(package.Name, out var range) &&
        (package.Version is null || VersionRange.TryParse(package.Version, out var now) && now.MinVersion == range?.MinVersion && now.MaxVersion == range?.MaxVersion);

    /// <summary>The restore has a code for each kind of hole.</summary>
    private static PackageRisk RiskOf(NuGetLogCode code) => code switch
    {
        NuGetLogCode.NU1901 => PackageRisk.Low, NuGetLogCode.NU1902 => PackageRisk.Moderate, NuGetLogCode.NU1903 => PackageRisk.High, NuGetLogCode.NU1904 => PackageRisk.Critical, _ => PackageRisk.None,
    };
}
