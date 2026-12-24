// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Globalization;
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Code.Workbench.Workspace;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>Packages: what the projects have of them, what the sources offer, and how the one becomes the other.</summary>
public sealed partial class Workbench
{
    private const string PackagesPage = "packages", InstalledTab = "installed", BrowseTab = "browse", UpdatesTab = "updates", SeveralTab = "several", SourcesTab = "sources";
    private const string LevelRow = "level", PreviewRow = "previews", SourceRow = "source", SourceNameRow = "sourceName", SourceAddressRow = "sourceAddress", LookSetting = "packages.lookForUpdates";
    private static readonly string[] PackageTabs = [InstalledTab, BrowseTab, UpdatesTab, SeveralTab, SourcesTab];

    /// <summary>What the last restore left of the projects' packages.</summary>
    private ProjectPackages[] _used = [];
    private CodeProblem[] _packageProblems = [];
    /// <summary>The same with what the projects say since. There may be many thousands, so it is worked out beside the window.</summary>
    private (ProjectInfo Project, UsedPackage Package)[] _packagesInUse = [];
    /// <summary>What is known to be bad, as the tree shows it.</summary>
    private readonly HashSet<string> _badPackages = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Whether a restore would bring something that a project asks for.</summary>
    private bool _lacksPackages;
    /// <summary>The versions there are, of the packages that were asked for since the workspace was opened.</summary>
    private readonly Dictionary<string, PackageVersion[]> _packageVersions = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Those of them that a source said nothing about. They are asked for again.</summary>
    private readonly HashSet<string> _partlyKnown = new(StringComparer.OrdinalIgnoreCase);
    private bool _hasLookedForUpdates;
    private bool _hasReadPackages;
    /// <summary>Only the last one that was begun counts.</summary>
    private CancellationTokenSource? _readStop;
    private PackageView? _packages;

    /// <param name="Newer">The version to update to, or null.</param>
    /// <param name="Facts">Who made it, and how often it was fetched.</param>
    /// <param name="IsIndirect">Whether the projects have it only through others.</param>
    /// <param name="IsVerified">Whether the source knows that it is by who says so.</param>
    /// <param name="IsFromSdk">Whether it comes with the SDK, which is indirect too.</param>
    private sealed record PackageRow(string Name, string Version, string? Newer, string About, string Facts, bool IsBad, bool IsIndirect, bool IsVerified = false, bool IsFromSdk = false);

    /// <param name="Has">The version the project has now, or null.</param>
    private sealed record PackageUser(string Path, string Name, string? Has);

    /// <summary>What the page shows.</summary>
    /// <param name="only">The one project it is about, or null for all of them.</param>
    private sealed class PackageView(Page page, Form form, string? only)
    {
        public Page Page { get; } = page;
        public Form Form { get; } = form;
        public string? Only { get; } = only;
        public string Tab { get; set; } = InstalledTab;
        public PackageRow[] Rows { get; set; } = [];
        /// <summary>All that there is to show of what the projects have, and those of it that have several versions.</summary>
        public PackageRow[] All { get; set; } = [];
        public HashSet<string> Different { get; set; } = [];
        /// <summary>Goes up when it is worked out anew, and what was worked out last.</summary>
        public int ListTurn { get; set; }
        public int ListedTurn { get; set; }
        public FoundPackage[] Found { get; set; } = [];
        public PackageSource[] Sources { get; set; } = [];
        public SourceFailure[] Failures { get; set; } = [];
        public CancellationTokenSource? SearchStop, DetailsStop, VersionsStop;
        public bool IsAsking { get; set; }
        public int Newer { get; set; }

        /// <summary>The package that is looked at, or null.</summary>
        public string? Name { get; set; }
        public PackageDetails? Details { get; set; }
        /// <summary>What it needs, each once with all the frameworks that it needs it for.</summary>
        public (string Frameworks, PackageInfo[] Packages)[] Needs { get; set; } = [];
        public string Facts { get; set; } = string.Empty;
        public string[] Ways { get; set; } = [];
        /// <summary>What it is to be, or an empty text where each project keeps what it has.</summary>
        public string Version { get; set; } = string.Empty;
        public string[] Versions { get; set; } = [];
        public string[] VersionNames { get; set; } = [];
        public PackageUser[] Users { get; set; } = [];
        /// <summary>The projects that have it from the SDK, where it cannot be changed.</summary>
        public string[] SdkUsers { get; set; } = [];
        public HashSet<string> Ticked { get; } = new(StringComparer.OrdinalIgnoreCase);
        public PackagePlan? Plan { get; set; }
        /// <summary>What the plan was made for.</summary>
        public PackageStep[] Planned { get; set; } = [];
        /// <summary>What the button says for it.</summary>
        public string Doing { get; set; } = "packages.apply";
        public int Turn { get; set; }

        public string? Source => Form.Text(SourceRow) is { Length: > 0 } source ? source : null;
        public bool HasPreviews => Form.IsOn(PreviewRow);
        public UpdateLevel Level => Enum.Parse<UpdateLevel>(Form.Text(LevelRow), ignoreCase: true);
    }

    private void AddPackageCommands()
    {
        _commands.Add("packages.manage", () => ShowPackages(null), () => _projects.Length > 0);
        _commands.Add("packages.ofProject", () => ShowPackages(TargetProject), () => TargetProject is not null);
        _commands.Add("packages.show", () => ShowPackages(null, PackageAtHand), () => PackageAtHand is not null);
        _commands.Add("packages.next", () => StepPackage(1), () => _packages is not null);
        _commands.Add("packages.previous", () => StepPackage(-1), () => _packages is not null);
    }

    /// <summary>Whether what the projects have is known, and nothing is being changed about it.</summary>
    internal bool HasQuietPackages => _hasReadPackages && _packages is null or { IsAsking: false, Page.IsBusy: false } && _packages?.ListTurn == _packages?.ListedTurn;

    private bool IsPickingPackage => FrontPage?.Id == PackagesPage && _packages is { Name: null, Rows.Length: > 0 };

    /// <summary>Of another workspace, or of its projects read anew, nothing is known yet.</summary>
    private void ForgetPackages()
    {
        (_used, _packageProblems, _packagesInUse) = ([], [], []);
        _lacksPackages = _hasLookedForUpdates = _hasReadPackages = false;
        _badPackages.Clear();
        _packageVersions.Clear();
        _partlyKnown.Clear();
        if (_packages is { } view) view.IsAsking = false;
    }

    /// <summary>The package whose entry the menu was opened on, or that stands at the caret of a project's file.</summary>
    private string? PackageAtHand => MenuNode is { Kind: SolutionNodeKind.Package } node ? NameOf(node)
        : ActiveTab is { } tab && HoldsPackages(tab.Document.Path) ? PackagePlace.At(tab.Document.Text, tab.Document.Buffer.Caret)?.Package : null;

    /// <summary>The tree says the version too.</summary>
    private static string NameOf(SolutionNode package) => package.Name.Split(' ')[0];

    private static bool HoldsPackages(string path) => ProjectTarget.IsProject(path) || Path.GetExtension(path).ToLowerInvariant() is ".props" or ".targets";

    // ---- Asking

    private void AskPackages(PackageQuestion question, Action<PackageAnswer> answered, CancellationToken stop, TimeSpan rest = default)
    {
        if (_startedHost is not { } host || _workspaceProject is not { } target) return;
        var request = new LanguageRequest(ToolingProtocol.Version, 0, LanguageOperation.Packages, target, Configuration, null, null, 0, []) { Packages = question };
        Await(async stop =>
        {
            if (rest > TimeSpan.Zero) await Task.Delay(rest, stop).ConfigureAwait(false);
            var reply = await host.Host.RequestAsync(request, stop).ConfigureAwait(false);
            return reply.Packages ?? throw new InvalidOperationException(reply.Error ?? question.Operation.ToString());
        }, answer =>
        {
            answered(answer);
            _redrawRequested = true;
        }, error =>
        {
            if (_packages is { } view) view.IsAsking = false;
            Log("note.failed", error.Message);
            _redrawRequested = true;
        }, stop);
    }

    /// <summary>Reads what the projects have. It asks nobody but the disk.</summary>
    private void ReadPackages()
    {
        if (_startedHost is not { } host) return;
        _hasReadPackages = false;
        var stop = Renew(ref _readStop, host.Token);
        AskPackages(new PackageQuestion(PackageOperation.Used), answer =>
        {
            var texts = answer.Projects.Where(static project => project.Packages.Any(static package => package.Warning is not null)).Select(static project => project.Project).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var projects = _projects;
            InBackground(() => (Problems: ProblemsOf(answer.Projects, texts), InUse: PackagePlans.InUse(projects, answer.Projects).ToArray()), known =>
            {
                (_used, _packageProblems, _packagesInUse) = (answer.Projects, known.Problems, known.InUse);
                _hasReadPackages = true;
                _lacksPackages = _used.Any(static project => !project.IsRestored);
                MarkPackages();
                UpdateProblems();
                RenewPackages();
                if (_hasLookedForUpdates || !_settings.IsOn(LookSetting)) return;
                _hasLookedForUpdates = true;
                AskVersions(host.Token, () =>
                {
                    var (inUse, versions) = (_packagesInUse, KnownVersions);
                    InBackground(() => RowsOf(inUse, versions, UpdateLevel.Newest, hasPreviews: false).Count(static row => row.Newer is not null), newer =>
                    {
                        if (newer > 0) Notify(Tones.Plain, "packages.newer", newer);
                    }, stop: host.Token);
                });
            }, stop: stop);
        }, stop);
    }

    /// <summary>Has the page show what the projects say, though it is not known yet what was restored.</summary>
    private void ListPackages(CancellationToken stop)
    {
        var (projects, used) = (_projects, _used);
        InBackground(() => PackagePlans.InUse(projects, used).ToArray(), inUse =>
        {
            if (_projects != projects || _used != used) return;
            _packagesInUse = inUse;
            RenewPackages();
        }, stop: stop);
    }

    private static CodeProblem[] ProblemsOf(ProjectPackages[] projects, string[] files)
    {
        var lines = files.Where(File.Exists).ToDictionary(static file => file, File.ReadAllLines, StringComparer.OrdinalIgnoreCase);
        return [.. projects.SelectMany(project => project.Packages.Where(static package => package.Warning is not null).Select(package =>
        {
            // It is told where the project names the package, or at its beginning where something else brought it.
            var (text, name) = (lines.GetValueOrDefault(project.Project, []), $"\"{package.Name}\"");
            var line = Math.Max(0, Array.FindIndex(text, line => line.Contains(name, StringComparison.OrdinalIgnoreCase)));
            var column = text.Length == 0 ? -1 : text[line].IndexOf(name, StringComparison.OrdinalIgnoreCase);
            return new CodeProblem(ProblemSeverity.Warning, package.Code!, package.Warning!, new SourceLocation(project.Project, line + 1, column < 0 ? 1 : column + 2), project.Project);
        })).Distinct()];
    }

    private void MarkPackages()
    {
        _badPackages.Clear();
        foreach (var package in _used.SelectMany(static project => project.Packages))
            if (package.Risk != PackageRisk.None || KnownVersion(_packageVersions, package.Name, package.Version) is { } known && IsBad(known)) _badPackages.Add($"{package.Name} ({package.Asked ?? package.Version})");
    }

    private static bool IsBad(PackageVersion version) => version.Risk != PackageRisk.None || version.Withdrawn is not null;
    private static PackageVersion? KnownVersion(Dictionary<string, PackageVersion[]> versions, string name, string? version) =>
        version is null || !versions.TryGetValue(name, out var all) ? null : Array.Find(all, known => PackagePlans.Compare(known.Version, version) == 0);

    /// <summary>For what is worked out beside the window.</summary>
    private Dictionary<string, PackageVersion[]> KnownVersions => new(_packageVersions, StringComparer.OrdinalIgnoreCase);

    /// <summary>Asks the sources which versions there are of what the projects have.</summary>
    private void AskVersions(CancellationToken stop, Action done)
    {
        string[] names = [.. PackagesIn(_packages?.Only).Where(static entry => entry.Package.Asked is not null).Select(static entry => entry.Package.Name).Distinct(StringComparer.OrdinalIgnoreCase).Where(IsUnknown)];
        if (names.Length == 0)
        {
            done();
            return;
        }

        AskPackages(new PackageQuestion(PackageOperation.Versions) { Names = names }, answer =>
        {
            TakeVersions(answer);
            done();
        }, stop);
    }

    private void TakeVersions(PackageAnswer answer)
    {
        foreach (var package in answer.Versions)
        {
            if (package.Versions.Length > 0) _packageVersions[package.Name] = package.Versions;
            // Where a source gave nothing there may be more than was told.
            if (answer.Failures.Length > 0) _partlyKnown.Add(package.Name);
            else _partlyKnown.Remove(package.Name);
        }

        if (_packages is { } view) view.Failures = answer.Failures;
        MarkPackages();
    }

    private bool IsUnknown(string name) => !_packageVersions.ContainsKey(name) || _partlyKnown.Contains(name);

    private IEnumerable<(ProjectInfo Project, UsedPackage Package)> PackagesIn(string? only) =>
        only is null ? _packagesInUse : _packagesInUse.Where(entry => entry.Project.Path.Equals(only, StringComparison.OrdinalIgnoreCase));

    private static string VersionOf(UsedPackage package) => package.Version ?? PackagePlans.LeastOf(package.Asked) ?? string.Empty;

    // ---- The page

    private void ShowPackages(string? only, string? name = null)
    {
        var page = PageOf(PackagesPage);
        if (page is null || _packages!.Only != only)
        {
            if (page is not null) ClosePage(page);
            var definitions = _data.Projects.Packages;
            var form = new Form(definitions);
            page = new Page(PackagesPage, "package", PackagesPage, form)
            {
                Definitions = definitions, Name = only is null ? null : _locale.Format("packages.of", Path.GetFileNameWithoutExtension(only)), IsOfWorkspace = true, IsReady = false,
                Answer = new PageAnswer("packages.apply", ApplyPackages), Body = DrawPackages, Searched = FindPackages,
            };
            var view = _packages = new PackageView(page, form, only);
            form.Changed += id =>
            {
                if (id is SourceNameRow or SourceAddressRow) return;
                if (id != SourceRow) RenewPackages();
                FindPackages();
                if (id == PreviewRow && view.Name is not null) ShowVersions(view);
            };
            page.Closed = () =>
            {
                view.SearchStop?.Cancel();
                view.DetailsStop?.Cancel();
                view.VersionsStop?.Cancel();
                _packages = null;
            };
            if (_startedHost is { } host)
            {
                AskPackages(new PackageQuestion(PackageOperation.Sources), answer => view.Sources = answer.Sources, host.Token);
                view.IsAsking = true;
                AskVersions(Renew(ref view.VersionsStop, host.Token), () =>
                {
                    view.IsAsking = false;
                    RenewPackages();
                });
            }
        }

        ShowPage(page);
        RenewPackages();
        if (name is not null) LookAt(name);
        else _editor.Interface.SetFocus(_text[page.Search]);
    }

    private void ShowPackageTab(string tab)
    {
        if (_packages is not { } view || view.Tab == tab) return;
        view.Tab = tab;
        view.Name = null;
        view.Page.Query = string.Empty;
        FillField(view.Page.Search, string.Empty, FieldFocus.AtEnd);
        FindPackages();
    }

    /// <summary>Has the rows be those that fit. What is in the sources is asked for after a short rest, and what is shown stays until then.</summary>
    private void FindPackages()
    {
        if (_packages is not { } view) return;
        FilterPackages(view);
        PlanPackages();
        if (view.Tab != BrowseTab || _startedHost is not { } host) return;
        view.IsAsking = true;
        AskPackages(new PackageQuestion(PackageOperation.Search) { Text = view.Page.Query.Trim(), HasPreviews = view.HasPreviews, Source = view.Source }, answer =>
        {
            (view.Found, view.Failures, view.IsAsking) = (answer.Found, answer.Failures, false);
            FilterPackages(view);
        }, Renew(ref view.SearchStop, host.Token), SearchDelay);
    }

    private void RenewPackages()
    {
        if (_packages is not { } view) return;
        var (turn, inUse, versions, level, hasPreviews, only) = (++view.ListTurn, _packagesInUse, KnownVersions, view.Level, view.HasPreviews, view.Only);
        InBackground(() =>
        {
            var different = inUse.Where(static entry => entry.Package.Asked is not null).GroupBy(static entry => entry.Package.Name, StringComparer.OrdinalIgnoreCase)
                .Where(static group => group.Select(static entry => VersionOf(entry.Package)).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1).Select(static group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var all = RowsOf(only is null ? inUse : inUse.Where(entry => entry.Project.Path.Equals(only, StringComparison.OrdinalIgnoreCase)), versions, level, hasPreviews);
            different.IntersectWith(all.Where(static row => !row.IsIndirect).Select(static row => row.Name));
            return (all, different);
        }, made =>
        {
            if (view.ListTurn != turn) return;
            (view.All, view.Different, view.ListedTurn) = (made.all, made.different, turn);
            view.Newer = view.All.Count(static row => row.Newer is not null);
            FilterPackages(view);
            if (view.Name is { } name) TakeUsers(view, name, keepsTicks: true);
            PlanPackages();
        });
    }

    /// <summary>Has the rows be those of the open tab that fit what is searched for.</summary>
    private void FilterPackages(PackageView view)
    {
        var has = view.All.Where(static row => !row.IsIndirect).ToDictionary(static row => row.Name, StringComparer.OrdinalIgnoreCase);
        view.Rows = view.Tab switch
        {
            BrowseTab => [.. view.Found.Select(found => new PackageRow(found.Name, has.GetValueOrDefault(found.Name)?.Version ?? string.Empty, found.Version, found.About, FactsOf(found.Authors, found.Downloads), found.Risk != PackageRisk.None, false, found.IsVerified))],
            UpdatesTab => [.. view.All.Where(row => row.Newer is not null && IsAsked(row))],
            SeveralTab => [.. view.All.Where(row => !row.IsIndirect && view.Different.Contains(row.Name) && IsAsked(row))],
            _ => [.. view.All.Where(IsAsked)],
        };
        _redrawRequested = true;

        bool IsAsked(PackageRow row) => view.Page.Query.Length == 0 || row.Name.Contains(view.Page.Query.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static PackageRow[] RowsOf(IEnumerable<(ProjectInfo Project, UsedPackage Package)> packages, Dictionary<string, PackageVersion[]> known, UpdateLevel level, bool hasPreviews) =>
        [.. packages.GroupBy(static entry => entry.Package.Name, StringComparer.OrdinalIgnoreCase).Select(group =>
        {
            // One that a project asks for itself is not one that it only has through others.
            var direct = group.Where(static entry => entry.Package.Asked is not null).ToArray();
            var entries = direct.Length > 0 ? direct : [.. group];
            string[] versions = [.. entries.Select(static entry => VersionOf(entry.Package)).Distinct(StringComparer.OrdinalIgnoreCase).Order(Comparer<string>.Create(PackagePlans.Compare))];
            var newer = direct.Length == 0 || !known.TryGetValue(group.Key, out var all) ? null : versions.Select(version => PackagePlans.NewerThan(version, all, level, hasPreviews)).FirstOrDefault(static version => version is not null);
            var isBad = entries.Any(entry => entry.Package.Risk != PackageRisk.None || KnownVersion(known, group.Key, VersionOf(entry.Package)) is { } version && IsBad(version));
            return new PackageRow(group.Key, string.Join(", ", versions), newer, string.Empty, string.Join(", ", entries.Select(static entry => entry.Project.Name)), isBad, direct.Length == 0, IsFromSdk: direct.Length == 0 && entries.Any(static entry => entry.Package.IsFromSdk));
        }).OrderBy(static row => row.IsIndirect).ThenByDescending(static row => row.IsFromSdk).ThenBy(static row => row.Name, StringComparer.OrdinalIgnoreCase)];

    private string FactsOf(string authors, long? downloads) => downloads is { } count ? $"{authors}  ·  {_locale.Format("packages.downloads", ShortCount(count))}" : authors;

    private static string ShortCount(long count) => count switch
    {
        >= 1_000_000_000 => $"{count / 1e9:0.#}B", >= 1_000_000 => $"{count / 1e6:0.#}M", >= 1_000 => $"{count / 1e3:0.#}K", _ => count.ToString(),
    };

    // ---- One package

    private void StepPackage(int by)
    {
        if (_packages is not { Rows: { Length: > 0 } rows } view) return;
        var index = Math.Clamp(Array.FindIndex(rows, row => row.Name.Equals(view.Name, StringComparison.OrdinalIgnoreCase)) + by, 0, rows.Length - 1);
        LookAt(rows[index].Name);
        KeepInView(PackageList, index, _metrics.PackageRowHeight, 1);
    }

    private void LookAt(string name)
    {
        if (_packages is not { } view) return;
        (view.Name, view.Details, view.Ways) = (name, null, []);
        TakeUsers(view, name, keepsTicks: false);
        var row = Array.Find(view.Rows, row => row.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        view.Version = view.Tab is BrowseTab or UpdatesTab && row?.Newer is { } newer ? newer
            : view.Tab == SeveralTab ? view.Users.Select(static user => user.Has).OfType<string>().Order(Comparer<string>.Create(PackagePlans.Compare)).LastOrDefault() ?? string.Empty : string.Empty;
        ShowVersions(view);
        if (_startedHost is not { } host) return;
        if (IsUnknown(name))
            AskPackages(new PackageQuestion(PackageOperation.Versions) { Names = [name], Source = view.Source }, answer =>
            {
                TakeVersions(answer);
                if (view.Name == name) ShowVersions(view);
            }, host.Token);
        if (_projects.Length > 0 && (row is null || row.IsIndirect || view.Users.Any(static user => user.Has is not null)))
            AskPackages(new PackageQuestion(PackageOperation.Ways) { Names = [name], Project = view.Only }, answer =>
            {
                // To one that a project asks for itself, the way is known.
                if (view.Name == name) view.Ways = [.. answer.Ways.Where(static way => way.Length > 2).Select(static way => string.Join("  →  ", way))];
            }, host.Token);
    }

    /// <summary>Takes who has the package. What was ticked before stays so where it is still the same one.</summary>
    private void TakeUsers(PackageView view, string name, bool keepsTicks)
    {
        var has = PackagesIn(view.Only).Where(entry => entry.Package.Asked is not null && entry.Package.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToDictionary(static entry => entry.Project.Path, static entry => VersionOf(entry.Package), StringComparer.OrdinalIgnoreCase);
        var (before, sdks) = (view.Users, PackagesIn(view.Only).Where(entry => entry.Package.IsFromSdk && entry.Package.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(static entry => entry.Project).ToArray());
        view.SdkUsers = [.. sdks.Select(static project => project.Name)];
        view.Users = [.. _projects.DistinctBy(static project => project.Path, StringComparer.OrdinalIgnoreCase).Where(project => (view.Only is null || project.Path.Equals(view.Only, StringComparison.OrdinalIgnoreCase)) && !sdks.Any(other => other.Path.Equals(project.Path, StringComparison.OrdinalIgnoreCase)))
            .Select(project => new PackageUser(project.Path, project.Name, has.GetValueOrDefault(project.Path)))];
        if (keepsTicks && view.Users.SequenceEqual(before)) return;
        view.Ticked.Clear();
        view.Ticked.UnionWith(has.Keys);
        // Where there is only one it can go to, that is where it goes.
        if (view.Tab == BrowseTab && view.Users is [var only]) view.Ticked.Add(only.Path);
    }

    private void ShowVersions(PackageView view)
    {
        var known = _packageVersions.GetValueOrDefault(view.Name!, []);
        var shown = known.Where(version => !version.IsPreview || view.HasPreviews || version.Version == view.Version || view.Users.Any(user => user.Has == version.Version)).ToArray();
        view.Versions = [string.Empty, .. shown.Select(static version => version.Version)];
        // The one that was offered may be from a source that has not told its versions.
        var isMissing = view.Version.Length > 0 && !view.Versions.Contains(view.Version);
        if (isMissing) view.Versions = [.. view.Versions, view.Version];
        view.VersionNames = [Word(view.Users.Any(static user => user.Has is not null) ? "packages.keep" : "packages.newest"), .. shown.Select(version =>
            version.Withdrawn is not null ? $"{version.Version}  ·  {Word("packages.withdrawn")}" : version.Risk != PackageRisk.None ? $"{version.Version}  ·  {RiskWord(version.Risk)}" : version.Version), .. isMissing ? [view.Version] : Array.Empty<string>()];
        AskDetails(view);
        PlanPackages();
    }

    private string RiskWord(PackageRisk risk) => Word($"packages.risk.{risk.ToString().ToLowerInvariant()}");

    /// <summary>The version that is described: the one chosen, else the one there is, else the newest.</summary>
    private string? ShownVersion(PackageView view) => view.Version.Length > 0 ? view.Version : view.Users.Select(static user => user.Has).FirstOrDefault(static has => has is not null) ?? UsedThroughOthers(view) ?? NewestOf(view);
    private string? NewestOf(PackageView view) => (_packageVersions.GetValueOrDefault(view.Name!, []) is var all && Array.Find(all, version => !version.IsPreview || view.HasPreviews) is { } newest ? newest : all.FirstOrDefault())?.Version;
    private string? UsedThroughOthers(PackageView view) => PackagesIn(view.Only).FirstOrDefault(entry => entry.Package.Name.Equals(view.Name, StringComparison.OrdinalIgnoreCase)).Package?.Version;

    private void AskDetails(PackageView view)
    {
        if (_startedHost is not { } host || view.Name is not { } name || ShownVersion(view) is not { } version || view.Details is { } known && known.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && known.Version == version) return;
        AskPackages(new PackageQuestion(PackageOperation.Details) { Names = [name], Version = version, Source = view.Source }, answer =>
        {
            (view.Details, view.Failures) = (answer.Details, answer.Failures);
            if (answer.Details is not { } details) return;
            view.Needs = [.. details.Needs.GroupBy(static needs => string.Join('|', needs.Packages.Select(static package => $"{package.Name} {package.Version}")))
                .Select(static group => (string.Join(", ", group.Select(static needs => needs.Framework).Where(static framework => framework.Length > 0)), group.First().Packages))];
            // How often it was fetched is only told where it is searched for.
            var downloads = details.Downloads ?? Array.Find(view.Found, found => found.Name.Equals(details.Name, StringComparison.OrdinalIgnoreCase))?.Downloads;
            string[] facts = [FactsOf(details.Owners.Length > 0 ? details.Owners : details.Authors, downloads), .. details.Published is { Year: > UnlistedYear } published ? [published.ToString("d", CultureInfo.CurrentCulture)] : Array.Empty<string>(), details.Source];
            view.Facts = string.Join("  ·  ", facts.Where(static fact => fact.Length > 0));
        }, Renew(ref view.DetailsStop, host.Token));
    }

    /// <summary>What was taken off a source's lists has a day of this year there.</summary>
    private const int UnlistedYear = 1900;

    // ---- Changing

    /// <summary>What is to be done: with the package that is looked at, or with all updates where none is.</summary>
    private PackageStep[] StepsOf(PackageView view)
    {
        if (view.Name is not { } name)
            return view.Tab != UpdatesTab ? [] : [.. PackagesIn(view.Only).Where(static entry => entry.Package.Asked is not null).Select(entry => (entry.Project, entry.Package, Row: Array.Find(view.Rows, row => row.Name.Equals(entry.Package.Name, StringComparison.OrdinalIgnoreCase))))
                .Where(static entry => entry.Row?.Newer is { } newer && PackagePlans.Compare(VersionOf(entry.Package), newer) < 0).Select(static entry => new PackageStep(entry.Project.Path, entry.Package.Name, entry.Row!.Newer))];

        var version = view.Version.Length > 0 ? view.Version : null;
        return [.. view.Users.Select(user => (User: user, IsTicked: view.Ticked.Contains(user.Path))).Where(entry => entry.IsTicked ? entry.User.Has is null || version is not null && version != entry.User.Has : entry.User.Has is not null)
            .Select(entry => new PackageStep(entry.User.Path, name, entry.IsTicked ? version ?? ShownVersion(view) : null)).Where(step => step.Version is not null || !view.Ticked.Contains(step.Project))];
    }

    /// <summary>Works out what would be written, to be seen before it is.</summary>
    private void PlanPackages()
    {
        if (_packages is not { } view) return;
        var (turn, steps, projects, open) = (++view.Turn, StepsOf(view), _projects, OpenTexts);
        // More that is known of versions does not mean other steps: then the button stays as it is, and a click on it counts.
        if (steps.Length == 0 || !steps.SequenceEqual(view.Planned)) view.Page.IsReady = false;
        if (steps.Length == 0)
        {
            (view.Plan, view.Planned) = (null, []);
            return;
        }

        view.Doing = view.Name is null ? "packages.updateAll" : steps.All(static step => step.Version is null) ? "packages.remove" : view.Users.All(static user => user.Has is null) ? "packages.install" : steps.All(static step => step.Version is not null) ? "packages.update" : "packages.apply";
        InBackground(() => PackagePlans.Make(steps, projects, open), plan =>
        {
            if (view.Turn != turn) return;
            (view.Plan, view.Planned) = (plan, steps);
            view.Page.IsReady = plan.Changes.Length > 0;
            _redrawRequested = true;
        }, error => Log("note.failed", error.Message));
    }

    private void ApplyPackages()
    {
        if (_packages is not { } view) return;
        var (steps, doing) = (StepsOf(view), view.Doing);
        // The files are read once more as they are when they have been saved.
        WithSavedProjects(() =>
        {
            view.Page.IsBusy = true;
            Log("packages.doing", Word(doing), string.Join(", ", steps.Select(static step => step.Version is null ? step.Name : $"{step.Name} {step.Version}").Distinct()));
            var (projects, open) = (_projects, OpenTexts);
            InBackground(() => PackagePlans.Make(steps, projects, open), plan => ApplyProjectChanges(plan.Changes, restores: true, ended: End), error =>
            {
                Notify(Tones.Bad, "note.failed", error.Message);
                End();
            });
        });

        void End()
        {
            view.Page.IsBusy = false;
            _redrawRequested = true;
        }
    }

    // ---- The sources

    private void ChangeSources(PackageSource[] sources)
    {
        if (_packages is not { } view || _startedHost is not { } host) return;
        AskPackages(new PackageQuestion(PackageOperation.ChangeSources) { Sources = sources }, answer =>
        {
            view.Sources = answer.Sources;
            // What is known of versions came from others.
            _packageVersions.Clear();
            _partlyKnown.Clear();
        }, host.Token);
    }

    private void AddSource()
    {
        if (_packages is not { } view || !CanAddSource(view)) return;
        ChangeSources([.. view.Sources, new PackageSource(view.Form.Text(SourceNameRow).Trim(), view.Form.Text(SourceAddressRow).Trim(), true)]);
        view.Form.Reset(SourceNameRow);
        view.Form.Reset(SourceAddressRow);
        FillFields(view.Page);
    }

    private static bool CanAddSource(PackageView view) => view.Form.Text(SourceNameRow).Trim() is { Length: > 0 } name && view.Form.Text(SourceAddressRow).Trim().Length > 0 &&
        !Array.Exists(view.Sources, source => source.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private void MoveSource(int index, int by)
    {
        if (_packages is not { } view || index + by < 0 || index + by >= view.Sources.Length) return;
        PackageSource[] moved = [.. view.Sources];
        (moved[index], moved[index + by]) = (moved[index + by], moved[index]);
        ChangeSources(moved);
    }

    // ---- In a project's file

    /// <summary>Offers names or versions where a file names a package. Only when it is asked for: what is typed goes to the sources.</summary>
    /// <param name="rest">How long nothing more is to be typed before they are asked.</param>
    private bool OfferPackages(TimeSpan rest = default)
    {
        if (ActiveTab is not { } tab || _startedHost is not { } host || !HoldsPackages(tab.Document.Path)) return false;
        var buffer = tab.Document.Buffer;
        if (PackagePlace.At(tab.Document.Text, buffer.Caret) is not { } place) return false;
        var stop = Renew(ref _completionStop, host.Token);
        var question = place.IsVersion ? new PackageQuestion(PackageOperation.Versions) { Names = [place.Package] } : new PackageQuestion(PackageOperation.Names) { Text = tab.Document.Text[place.Start..buffer.Caret] };
        AskPackages(question, answer =>
        {
            if (ActiveTab != tab) return;
            var words = place.IsVersion ? answer.Versions.SelectMany(static package => package.Versions).Select(static version => version.Version) : answer.Names;
            _offered = (new CodeCompletionList(place.Start, place.Length, IsPartial: !place.IsVersion, [.. words.Select(static (word, index) => new CodeCompletion(index, word, string.Empty, word, null))]), NoReply);
            _offersPackages = true;
            _offersAsTyped = false;
            _completionCaret = buffer.Caret;
            FilterCompletions();
            if (_completions.Length == 0) Notify(Tones.Plain, "note.noResult");
        }, stop, rest);
        return true;
    }
}
