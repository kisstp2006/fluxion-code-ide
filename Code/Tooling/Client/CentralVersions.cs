// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.Tooling.Client;

/// <summary>Versions of packages that are kept in one file for all the projects below it.</summary>
public static class CentralVersions
{
    public const string FileName = "Directory.Packages.props", Switch = "ManagePackageVersionsCentrally";
    internal const string Reference = "PackageReference", Central = "PackageVersion", Version = "Version";

    /// <summary>The file for the projects of a folder, or null where each says its versions itself.</summary>
    public static string? FileFor(string folder)
    {
        for (var at = new DirectoryInfo(folder); at is not null; at = at.Parent)
            if (Path.Combine(at.FullName, FileName) is var file && File.Exists(file))
                return new ProjectText(File.ReadAllText(file)).Property(Switch) is { } said && said.Equals("true", StringComparison.OrdinalIgnoreCase) ? file : null;
        return null;
    }

    /// <summary>Takes the versions out of a project. One that is kept already is the version for this project too.</summary>
    public static void Move(ProjectText project, ProjectText central)
    {
        foreach (var package in project.Items(Reference).ToArray())
        {
            if (package[Version] is not { } version) continue;
            project.SetItem(Reference, package.Include, Version, null);
            if (!central.Items(Central).Any(known => known.Include.Equals(package.Include, StringComparison.OrdinalIgnoreCase))) central.AddItem(Central, package.Include, (Version, version));
        }
    }
}
