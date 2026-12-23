// SPDX-License-Identifier: MIT OR Apache-2.0
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

/// <summary>Packages of a test's own, in a folder that is a source of them, or behind a small server that wants to know who asks.</summary>
internal static class PackageFeed
{
    /// <param name="Hole">How bad a known hole is, from 0 for a small one to 3, or null for none.</param>
    /// <param name="Withdrawn">Why it should not be used any more, or null.</param>
    public sealed record Package(string Name, string Version, string? Needs = null, int? Hole = null, string? Withdrawn = null)
    {
        public string File => $"{Name}.{Version}.nupkg";
    }

    public static readonly Package[] All =
    [
        new("Alpha", "1.0.0", "Beta"), new("Alpha", "1.1.0", "Beta"), new("Alpha", "2.0.0-beta.1", "Beta"), new("Beta", "1.0.0"), new("Gamma", "1.0.0", Hole: 2), new("Gamma", "1.0.1", Withdrawn: "Gamma is no more."), new("Gamma", "2.0.0"),
        // This one cannot be had: nobody has what it needs.
        new("Delta", "1.0.0", "Missing"),
        .. Enumerable.Range(0, 12).Select(static number => new Package("Many", $"1.{number}.0")),
    ];

    public static void Fill(string folder)
    {
        Directory.CreateDirectory(folder);
        foreach (var package in All)
        {
            using var file = ZipFile.Open(Path.Combine(folder, package.File), ZipArchiveMode.Create);
            Write($"{package.Name}.nuspec", $"""
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                  <metadata>
                    <id>{package.Name}</id>
                    <version>{package.Version}</version>
                    <authors>Somebody</authors>
                    <license type="expression">MIT</license>
                    <projectUrl>https://example.com/{package.Name}</projectUrl>
                    <description>The package {package.Name}.</description>
                    <dependencies><group targetFramework="net10.0">{(package.Needs is { } needs ? $"<dependency id=\"{needs}\" version=\"1.0.0\" />" : string.Empty)}</group></dependencies>
                  </metadata>
                </package>
                """);
            Write("lib/net10.0/_._", string.Empty);

            void Write(string name, string text)
            {
                using var stream = new StreamWriter(file.CreateEntry(name).Open(), new UTF8Encoding(false));
                stream.Write(text);
            }
        }
    }

    /// <summary>Has only the given sources count in a folder, and keeps what they give there.</summary>
    public static void Name(string folder, string credentials, params (string Name, string Address)[] sources) => File.WriteAllText(Path.Combine(folder, "nuget.config"), $"""
        <?xml version="1.0" encoding="utf-8"?>
        <configuration>
          <config><add key="globalPackagesFolder" value="packages" /></config>
          <packageSources>
            <clear />
            {string.Join("\n    ", sources.Select(static source => $"<add key=\"{source.Name}\" value=\"{source.Address}\" {(source.Address.StartsWith("http:", StringComparison.Ordinal) ? "protocolVersion=\"3\" allowInsecureConnections=\"true\" " : string.Empty)}/>"))}
          </packageSources>
          <!-- What is switched off is said here too, and not in the person's own file. -->
          <disabledPackageSources><clear /></disabledPackageSources>
          {credentials}
        </configuration>
        """);

    /// <summary>The settings of the person who runs the tests, which are none of a test's business.</summary>
    public static string PersonsOwn => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NuGet", "NuGet.Config") is var file && File.Exists(file) ? File.ReadAllText(file) : string.Empty;

    /// <summary>The packages of a folder as a source on the web gives them.</summary>
    /// <param name="user">Who may ask, with a password that is only good here.</param>
    public sealed class Server : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly string _folder, _home, _allowed;

        public Server(string folder, string user, string password)
        {
            using (var port = new TcpListener(IPAddress.Loopback, 0))
            {
                port.Start();
                _home = $"http://localhost:{((IPEndPoint)port.LocalEndpoint).Port}/";
            }

            (_folder, _allowed) = (folder, $"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}"))}");
            _listener.Prefixes.Add(_home);
            _listener.Start();
            _ = Task.Run(AnswerAsync);
        }

        public string Address => $"{_home}index.json";
        /// <summary>Whether it takes its time for ever.</summary>
        public bool IsSilent { get; set; }

        public void Dispose() => _listener.Close();

        private async Task AnswerAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try { context = await _listener.GetContextAsync().ConfigureAwait(false); }
                catch (Exception error) when (error is HttpListenerException or ObjectDisposedException) { return; }
                if (IsSilent) continue;
                using var response = context.Response;
                if (context.Request.Headers["Authorization"] != _allowed)
                {
                    response.StatusCode = (int)HttpStatusCode.Unauthorized;
                    response.AddHeader("WWW-Authenticate", "Basic realm=\"packages\"");
                    continue;
                }

                var body = Find(context.Request.Url!);
                if (body is null) response.StatusCode = (int)HttpStatusCode.NotFound;
                else
                {
                    if (body[0] == '{' || body[0] == '[') response.ContentType = "application/json";
                    await response.OutputStream.WriteAsync(body).ConfigureAwait(false);
                }
            }
        }

        private byte[]? Find(Uri address)
        {
            string[] parts = address.AbsolutePath.Trim('/').Split('/');
            var query = System.Web.HttpUtility.ParseQueryString(address.Query);
            var hasPreviews = query["prerelease"] == "true";
            JsonNode? answer = parts switch
            {
                ["index.json"] => new JsonObject
                {
                    ["version"] = "3.0.0",
                    ["resources"] = new JsonArray(Resource("search", "SearchQueryService/3.0.0-beta"), Resource("names", "SearchAutocompleteService/3.0.0-beta"), Resource("about/", "RegistrationsBaseUrl/3.6.0"), Resource("files/", "PackageBaseAddress/3.0.0"),
                        Resource("holes.json", "VulnerabilityInfo/6.7.0")),
                },
                ["search"] => Listed(Named(query["q"] ?? string.Empty, hasPreviews).Select(group => new JsonObject
                {
                    ["id"] = group.Key, ["version"] = group.Last().Version, ["description"] = $"The package {group.Key}.", ["authors"] = new JsonArray("Somebody"), ["totalDownloads"] = 12345, ["verified"] = true,
                    ["versions"] = new JsonArray([.. group.Select(package => new JsonObject { ["version"] = package.Version, ["downloads"] = 1, ["@id"] = $"{_home}about/{package.Name.ToLowerInvariant()}/{package.Version}.json" })]),
                })),
                ["names"] => Listed(Named(query["q"] ?? string.Empty, hasPreviews).Select(static group => JsonValue.Create(group.Key))),
                ["about", var name, "index.json"] when Of(name) is { Length: > 0 } packages => new JsonObject
                {
                    ["count"] = 1,
                    ["items"] = new JsonArray(new JsonObject
                    {
                        ["@id"] = $"{_home}about/{name}/index.json#page", ["count"] = packages.Length, ["lower"] = packages[0].Version, ["upper"] = packages[^1].Version, ["items"] = new JsonArray([.. packages.Select(About)]),
                    }),
                },
                ["files", var name, "index.json"] when Of(name) is { Length: > 0 } packages => new JsonObject { ["versions"] = new JsonArray([.. packages.Select(static package => JsonValue.Create(package.Version))]) },
                ["holes.json"] => new JsonArray(new JsonObject { ["@name"] = "all", ["@id"] = $"{_home}all-holes.json", ["@updated"] = "2026-01-01T00:00:00Z" }),
                ["all-holes.json"] => new JsonObject(All.Where(static package => package.Hole is not null).Select(static package => KeyValuePair.Create(package.Name.ToLowerInvariant(), (JsonNode?)new JsonArray(new JsonObject
                {
                    ["severity"] = package.Hole, ["url"] = "https://example.com/hole", ["versions"] = $"[{package.Version}]",
                })))),
                _ => null,
            };
            if (answer is not null) return Encoding.UTF8.GetBytes(answer.ToJsonString());
            return parts is ["files", _, _, var file] && file.EndsWith(".nupkg", StringComparison.Ordinal) && File.Exists(Path.Combine(_folder, file)) ? File.ReadAllBytes(Path.Combine(_folder, file)) : null;
        }

        private JsonObject Resource(string place, string kind) => new() { ["@id"] = _home + place, ["@type"] = kind };
        private static JsonObject Listed(IEnumerable<JsonNode> found) => new() { ["totalHits"] = 1, ["data"] = new JsonArray([.. found]) };
        private static Package[] Of(string name) => [.. All.Where(package => package.Name.Equals(name, StringComparison.OrdinalIgnoreCase))];

        private static IEnumerable<IGrouping<string, Package>> Named(string text, bool hasPreviews) =>
            All.Where(package => package.Name.Contains(text, StringComparison.OrdinalIgnoreCase) && (hasPreviews || !package.Version.Contains('-'))).GroupBy(static package => package.Name);

        private JsonObject About(Package package)
        {
            var file = $"{_home}files/{package.Name.ToLowerInvariant()}/{package.Version}/{package.File.ToLowerInvariant()}";
            var entry = new JsonObject
            {
                ["@id"] = $"{_home}about/{package.Name}/{package.Version}.json#entry", ["id"] = package.Name, ["version"] = package.Version, ["description"] = $"The package {package.Name}.", ["authors"] = "Somebody", ["listed"] = true,
                ["licenseExpression"] = "MIT", ["projectUrl"] = $"https://example.com/{package.Name}", ["published"] = "2026-01-01T00:00:00Z", ["packageContent"] = file,
            };
            if (package.Needs is { } needs)
                entry["dependencyGroups"] = new JsonArray(new JsonObject { ["targetFramework"] = "net10.0", ["dependencies"] = new JsonArray(new JsonObject { ["id"] = needs, ["range"] = "[1.0.0, )" }) });
            if (package.Hole is { } hole) entry["vulnerabilities"] = new JsonArray(new JsonObject { ["advisoryUrl"] = "https://example.com/hole", ["severity"] = hole.ToString() });
            if (package.Withdrawn is { } reason) entry["deprecation"] = new JsonObject { ["message"] = reason, ["reasons"] = new JsonArray("Legacy") };
            return new JsonObject { ["@id"] = $"{_home}about/{package.Name}/{package.Version}.json", ["catalogEntry"] = entry, ["packageContent"] = file, ["registration"] = $"{_home}about/{package.Name.ToLowerInvariant()}/index.json" };
        }
    }
}
