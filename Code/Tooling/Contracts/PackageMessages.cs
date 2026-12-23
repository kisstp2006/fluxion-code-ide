// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.Tooling.Contracts;

/// <summary>What is asked about packages. From <see cref="Search"/> on it goes to the sources, which may be far away.</summary>
public enum PackageOperation
{
    /// <summary>What the projects use, as their last restore left it.</summary>
    Used,
    /// <summary>The ways from a project to a package that it has.</summary>
    Ways,
    Sources,
    /// <summary>Has the sources be the ones that come with the question, in their order.</summary>
    ChangeSources,
    Search,
    /// <summary>The versions there are of the named packages.</summary>
    Versions,
    /// <summary>All there is to know of one version.</summary>
    Details,
    /// <summary>The names that begin with a text.</summary>
    Names,
}

public sealed record PackageQuestion(PackageOperation Operation)
{
    /// <summary>What is searched for, or what a name begins with.</summary>
    public string Text { get; init; } = string.Empty;
    public string[] Names { get; init; } = [];
    public string? Version { get; init; }
    /// <summary>The one source to ask, or null for all that are switched on.</summary>
    public string? Source { get; init; }
    public bool HasPreviews { get; init; }
    /// <summary>The file of the project that is asked about.</summary>
    public string? Project { get; init; }
    public PackageSource[] Sources { get; init; } = [];
}

public sealed record PackageAnswer
{
    public ProjectPackages[] Projects { get; init; } = [];
    /// <summary>Each with the project first and the package last.</summary>
    public string[][] Ways { get; init; } = [];
    public PackageSource[] Sources { get; init; } = [];
    public FoundPackage[] Found { get; init; } = [];
    public PackageVersions[] Versions { get; init; } = [];
    public PackageDetails? Details { get; init; }
    public string[] Names { get; init; } = [];
    public SourceFailure[] Failures { get; init; } = [];
}

/// <param name="Address">Where it is on the web or on the disk.</param>
public sealed record PackageSource(string Name, string Address, bool IsEnabled);

/// <param name="Message">What went wrong, or an empty text where it did not answer at all.</param>
/// <param name="NeedsSignIn">Whether it wants to know who asks.</param>
public sealed record SourceFailure(string Source, string Message, bool NeedsSignIn);

/// <summary>How bad a known hole of a package is.</summary>
public enum PackageRisk { None, Low, Moderate, High, Critical }

/// <param name="Asked">The version the project says, or null where it has the package only through others or from the SDK.</param>
/// <param name="Version">The one that is used, or null where it was not restored.</param>
public sealed record UsedPackage(string Name, string? Asked, string? Version)
{
    /// <summary>Whether the SDK has the project ask for it. It comes and goes with the SDK, and is not changed.</summary>
    public bool IsFromSdk { get; init; }
    public PackageRisk Risk { get; init; }
    /// <summary>What the restore said about it.</summary>
    public string? Warning { get; init; }
    public string? Code { get; init; }

    /// <summary>What is known of a package before it was restored.</summary>
    public static UsedPackage Of(PackageInfo package) => package.IsFromSdk ? new UsedPackage(package.Name, null, package.Version) { IsFromSdk = true } : new UsedPackage(package.Name, package.Version ?? string.Empty, null);
}

/// <param name="IsRestored">Whether the last restore was of what the project says now.</param>
public sealed record ProjectPackages(string Project, string Framework, bool IsRestored, UsedPackage[] Packages);

/// <param name="Downloads">How often it was downloaded, where the source counts that.</param>
/// <param name="IsVerified">Whether the source knows that the name belongs to who made it.</param>
public sealed record FoundPackage(string Name, string Version, string About, string Authors, long? Downloads, bool IsVerified, PackageRisk Risk);

/// <param name="Withdrawn">Why it should not be used any more, or null.</param>
public sealed record PackageVersion(string Version, bool IsPreview, PackageRisk Risk, string? Withdrawn);

/// <param name="Versions">The newest first.</param>
public sealed record PackageVersions(string Name, PackageVersion[] Versions);

/// <param name="Framework">What it is needed for, or an empty text where that does not matter.</param>
public sealed record PackageNeeds(string Framework, PackageInfo[] Packages);

public sealed record PackageDetails(string Name, string Version, string Source)
{
    public string About { get; init; } = string.Empty;
    public string Authors { get; init; } = string.Empty;
    public string Owners { get; init; } = string.Empty;
    public long? Downloads { get; init; }
    public DateTimeOffset? Published { get; init; }
    /// <summary>An SPDX expression or the name of a file, or an empty text.</summary>
    public string License { get; init; } = string.Empty;
    public string? LicenseAddress { get; init; }
    public string? Website { get; init; }
    public PackageRisk Risk { get; init; }
    /// <summary>Where its known holes are written about.</summary>
    public string[] Advisories { get; init; } = [];
    public string? Withdrawn { get; init; }
    public PackageNeeds[] Needs { get; init; } = [];
}
