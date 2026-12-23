// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Collections.Concurrent;
using System.Net;
using Fluxion.Code.Tooling.Contracts;
using NuGet.Common;
using NuGet.Configuration;
using NuGet.Credentials;
using NuGet.Packaging;
using NuGet.Protocol;
using NuGet.Protocol.Core.Types;
using NuGet.Versioning;
using PackageSource = Fluxion.Code.Tooling.Contracts.PackageSource;
using NuGetSource = NuGet.Configuration.PackageSource;

namespace Fluxion.Code.Tooling.Host.Packages;

/// <summary>
/// The sources that packages come from, as the person's settings name them. Each is asked beside the others, and one that
/// does not answer is told of and keeps nobody waiting. Signing in is up to the helpers that "dotnet" has for it.
/// </summary>
internal sealed class PackageFeeds : IDisposable
{
    private const int MostFound = 60, MostNames = 40, SideBySide = 8;
    /// <summary>How long a source has when no other one has answered, and how long once one has.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20), Grace = TimeSpan.FromSeconds(3);
    /// <summary>How long versions are known for, and how long one that did not answer is left alone while there are others.</summary>
    private static readonly TimeSpan Memory = TimeSpan.FromMinutes(10), Rest = TimeSpan.FromMinutes(1);
    private static readonly Lazy<bool> Helpers = new(static () =>
    {
        DefaultCredentialServiceUtility.SetupDefaultCredentialService(NullLogger.Instance, nonInteractive: true);
        return true;
    });

    private readonly SourceCacheContext _cache = new();
    private readonly ConcurrentDictionary<(string Source, string Name), (DateTime Read, IPackageSearchMetadata[] Versions)> _known = new();

    private readonly ConcurrentDictionary<string, (DateTime Since, SourceFailure Failure)> _silent = new();

    public void Dispose() => _cache.Dispose();

    public async Task<PackageAnswer> AnswerAsync(PackageQuestion question, string folder, CancellationToken stop)
    {
        var provider = new PackageSourceProvider(Settings.LoadDefaultSettings(folder));
        switch (question.Operation)
        {
            case PackageOperation.Sources: return new PackageAnswer { Sources = SourcesOf(provider) };
            case PackageOperation.ChangeSources:
                Change(provider, question.Sources);
                Order(folder, question.Sources);
                return new PackageAnswer { Sources = SourcesOf(new PackageSourceProvider(Settings.LoadDefaultSettings(folder))) };
        }

        _ = Helpers.Value;
        var failures = new ConcurrentDictionary<string, SourceFailure>();
        NuGetSource[] sources = [.. provider.LoadPackageSources().Where(source => question.Source is { } only ? source.Name == only : source.IsEnabled)];
        var answer = question.Operation switch
        {
            PackageOperation.Search => new PackageAnswer { Found = Merged(await AskAsync(source => SearchAsync(source, question, stop)).ConfigureAwait(false), static found => found.Name, question.Text, MostFound) },
            PackageOperation.Names => new PackageAnswer { Names = Merged(await AskAsync(source => NamesAsync(source, question, stop)).ConfigureAwait(false), static name => name, question.Text, MostNames) },
            PackageOperation.Versions => new PackageAnswer { Versions = await VersionsAsync().ConfigureAwait(false) },
            PackageOperation.Details => new PackageAnswer { Details = await DetailsAsync().ConfigureAwait(false) },
            _ => throw new NotSupportedException($"{question.Operation} is not for the sources."),
        };
        return answer with { Failures = [.. failures.Values.OrderBy(static failure => failure.Source, StringComparer.OrdinalIgnoreCase)] };

        // The answers of all sources that gave one, in the order of the sources.
        async Task<(NuGetSource Source, T Answer)[]> AskAsync<T>(Func<NuGetSource, Task<T>> ask)
        {
            using var late = CancellationTokenSource.CreateLinkedTokenSource(stop);
            late.CancelAfter(Patience);
            var answers = await Task.WhenAll(sources.Select(source => Task.Run<(NuGetSource Source, T Answer, bool IsGiven)>(async () =>
            {
                if (sources.Length > 1 && _silent.TryGetValue(source.Source, out var silent) && DateTime.UtcNow - silent.Since < Rest)
                {
                    failures[source.Name] = silent.Failure;
                    return (source, default!, false);
                }

                try
                {
                    var answer = await ask(source).WaitAsync(late.Token).ConfigureAwait(false);
                    late.CancelAfter(Grace);
                    return (source, answer, true);
                }
                catch (Exception error) when (!stop.IsCancellationRequested)
                {
                    var failure = failures[source.Name] = new SourceFailure(source.Name, Told(error), IsAboutSignIn(error));
                    if (!failure.NeedsSignIn) _silent[source.Source] = (DateTime.UtcNow, failure);
                    return (source, default!, false);
                }
            }, stop))).ConfigureAwait(false);
            return [.. answers.Where(static answer => answer.IsGiven).Select(static answer => (answer.Source, answer.Answer))];
        }

        async Task<PackageVersions[]> VersionsAsync()
        {
            using var places = new SemaphoreSlim(SideBySide);
            var all = await Task.WhenAll(question.Names.Distinct(StringComparer.OrdinalIgnoreCase).Select(async name =>
            {
                await places.WaitAsync(stop).ConfigureAwait(false);
                try { return await ListAsync(name).ConfigureAwait(false); }
                finally { places.Release(); }
            })).ConfigureAwait(false);
            return all;
        }

        async Task<PackageVersions> ListAsync(string name)
        {
            var answers = await AskAsync(source => MetadataAsync(source, name, stop)).ConfigureAwait(false);
            var versions = await Task.WhenAll(answers.SelectMany(static answer => answer.Answer).DistinctBy(static version => version.Identity.Version).OrderByDescending(static version => version.Identity.Version)
                .Select(async version => new PackageVersion(version.Identity.Version.ToNormalizedString(), version.Identity.Version.IsPrerelease, RiskOf(version), await WithdrawnAsync(version).ConfigureAwait(false)))).ConfigureAwait(false);
            return new PackageVersions(name, versions);
        }

        async Task<PackageDetails?> DetailsAsync()
        {
            var wanted = NuGetVersion.Parse(question.Version!);
            foreach (var (source, versions) in await AskAsync(source => MetadataAsync(source, question.Names[0], stop)).ConfigureAwait(false))
                if (Array.Find(versions, version => version.Identity.Version == wanted) is { } found) return await DescribeAsync(source, found).ConfigureAwait(false);
            return null;
        }
    }

    // ---- One source

    /// <summary>One connection for each source, and another one when somebody else signs in there.</summary>
    private SourceRepository RepositoryOf(NuGetSource source) =>
        _repositories.GetOrAdd((source.Source, source.Credentials?.Username, source.Credentials?.PasswordText), static (_, source) => Repository.Factory.GetCoreV3(source), source);
    private readonly ConcurrentDictionary<(string, string?, string?), SourceRepository> _repositories = new();

    private async Task<FoundPackage[]> SearchAsync(NuGetSource source, PackageQuestion question, CancellationToken stop)
    {
        // Not every source has everything that can be asked for.
        if (await RepositoryOf(source).GetResourceAsync<PackageSearchResource>(stop).ConfigureAwait(false) is not { } search) return [];
        var found = await search.SearchAsync(question.Text, new SearchFilter(question.HasPreviews), 0, MostFound, NullLogger.Instance, stop).ConfigureAwait(false);
        return [.. found.Select(static package => new FoundPackage(package.Identity.Id, package.Identity.Version.ToNormalizedString(), package.Description ?? string.Empty, package.Authors ?? string.Empty,
            package.DownloadCount, package.PrefixReserved, RiskOf(package)))];
    }

    private async Task<string[]> NamesAsync(NuGetSource source, PackageQuestion question, CancellationToken stop)
    {
        if (await RepositoryOf(source).GetResourceAsync<AutoCompleteResource>(stop).ConfigureAwait(false) is not { } names) return [];
        return [.. (await names.IdStartsWith(question.Text, question.HasPreviews, NullLogger.Instance, stop).ConfigureAwait(false)).Take(MostNames)];
    }

    /// <summary>All versions of a package that are not hidden. They are kept for a while: one after the other is looked at.</summary>
    private async Task<IPackageSearchMetadata[]> MetadataAsync(NuGetSource source, string name, CancellationToken stop)
    {
        var key = (source.Source, name.ToUpperInvariant());
        if (_known.TryGetValue(key, out var known) && DateTime.UtcNow - known.Read < Memory) return known.Versions;
        if (await RepositoryOf(source).GetResourceAsync<PackageMetadataResource>(stop).ConfigureAwait(false) is not { } metadata) return [];
        IPackageSearchMetadata[] versions = [.. await metadata.GetMetadataAsync(name, includePrerelease: true, includeUnlisted: false, _cache, NullLogger.Instance, stop).ConfigureAwait(false)];
        // What is in a folder can change under one's hands, and costs little to read again.
        if (source.IsHttp) _known[key] = (DateTime.UtcNow, versions);
        return versions;
    }

    private static async Task<PackageDetails> DescribeAsync(NuGetSource source, IPackageSearchMetadata version) => new(version.Identity.Id, version.Identity.Version.ToNormalizedString(), source.Name)
    {
        About = version.Description ?? string.Empty, Authors = version.Authors ?? string.Empty, Owners = version.Owners ?? string.Empty, Downloads = version.DownloadCount, Published = version.Published,
        License = version.LicenseMetadata is { } license ? license.License : string.Empty, LicenseAddress = WebAddress(version.LicenseMetadata?.LicenseUrl ?? version.LicenseUrl), Website = WebAddress(version.ProjectUrl),
        Risk = RiskOf(version), Advisories = [.. (version.Vulnerabilities ?? []).Select(static hole => WebAddress(hole.AdvisoryUrl)).OfType<string>()], Withdrawn = await WithdrawnAsync(version).ConfigureAwait(false),
        Needs = [.. version.DependencySets.Select(static set => new PackageNeeds(set.TargetFramework.IsAny ? string.Empty : set.TargetFramework.GetShortFolderName(),
            [.. set.Packages.Select(static package => new PackageInfo(package.Id, package.VersionRange?.MinVersion?.ToNormalizedString()))]))],
    };

    /// <summary>Only what leads to a page: a package may name anything.</summary>
    private static string? WebAddress(Uri? address) => address is { IsAbsoluteUri: true, Scheme: "https" or "http" } ? address.AbsoluteUri : null;

    private static PackageRisk RiskOf(IPackageSearchMetadata version) => version.Vulnerabilities?.Any() == true
        ? (PackageRisk)Math.Clamp(version.Vulnerabilities.Max(static hole => hole.Severity) + 1, (int)PackageRisk.Low, (int)PackageRisk.Critical) : PackageRisk.None;

    private static async Task<string?> WithdrawnAsync(IPackageSearchMetadata version)
    {
        if (await version.GetDeprecationMetadataAsync().ConfigureAwait(false) is not { } deprecation) return null;
        var reasons = deprecation.Message is { Length: > 0 } message ? message : string.Join(", ", deprecation.Reasons ?? []);
        return deprecation.AlternatePackage is { } other ? $"{reasons} → {other.PackageId}" : reasons;
    }

    // ---- All of them

    /// <summary>One list of several: the first of each, then the second of each. What is called as it was asked goes first.</summary>
    private static T[] Merged<T>((NuGetSource Source, T[] Answer)[] answers, Func<T, string> nameOf, string asked, int most) =>
        [.. answers.SelectMany(static answer => answer.Answer.Select(static (item, place) => (item, place))).OrderBy(static entry => entry.place).Select(static entry => entry.item)
            .DistinctBy(nameOf, StringComparer.OrdinalIgnoreCase).OrderBy(item => nameOf(item).Equals(asked, StringComparison.OrdinalIgnoreCase) ? 0 : 1).Take(most)];

    private static bool IsAboutSignIn(Exception error)
    {
        for (var at = error; at is not null; at = at.InnerException)
            if (at is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden }) return true;
        return false;
    }

    /// <summary>The innermost says what happened; the others say where.</summary>
    private static string Told(Exception error) => error is TimeoutException or OperationCanceledException ? string.Empty : error.GetBaseException().Message;

    private static PackageSource[] SourcesOf(PackageSourceProvider provider) => [.. provider.LoadPackageSources().Select(static source => new PackageSource(source.Name, source.Source, source.IsEnabled))];

    private static void Change(PackageSourceProvider provider, PackageSource[] wanted)
    {
        var known = provider.LoadPackageSources().ToDictionary(static source => source.Name, StringComparer.OrdinalIgnoreCase);
        // What is said of one besides its address, such as who signs in there, stays with it.
        provider.SavePackageSources(wanted.Select(source =>
        {
            var changed = known.GetValueOrDefault(source.Name) is { } old && old.Source == source.Address ? old.Clone() : new NuGetSource(source.Address, source.Name);
            changed.IsEnabled = source.IsEnabled;
            return changed;
        }));
    }

    /// <summary>Puts the sources in their order, each within the file that names it: a team's own do not move into the person's settings.</summary>
    private static void Order(string folder, PackageSource[] wanted)
    {
        string[] names = [.. wanted.Select(static source => source.Name)];
        var items = Settings.LoadDefaultSettings(folder).GetSection(ConfigurationConstants.PackageSources)?.Items.OfType<SourceItem>() ?? [];
        foreach (var file in items.Where(item => item.ConfigPath is not null && names.Contains(item.Key)).GroupBy(static item => item.ConfigPath!))
        {
            SourceItem[] ordered = [.. file.OrderBy(item => Array.IndexOf(names, item.Key))];
            if (ordered.SequenceEqual(file)) continue;
            var settings = new Settings(Path.GetDirectoryName(file.Key)!, Path.GetFileName(file.Key));
            foreach (var item in ordered)
            {
                settings.Remove(ConfigurationConstants.PackageSources, item);
                settings.AddOrUpdate(ConfigurationConstants.PackageSources, (SourceItem)item.Clone());
            }

            settings.SaveToDisk();
        }
    }
}
