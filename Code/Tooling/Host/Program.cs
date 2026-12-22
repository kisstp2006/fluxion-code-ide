// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using System.Text.Json;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Tooling.Host;

if (args.Length != 1 || !File.Exists(Path.Combine(args[0], "MSBuild.dll")))
{
    Console.Error.WriteLine("A valid .NET SDK directory is required.");
    return 1;
}

Console.InputEncoding = new UTF8Encoding(false);
Console.OutputEncoding = new UTF8Encoding(false);
Environment.SetEnvironmentVariable("MSBUILD_EXE_PATH", Path.Combine(args[0], "MSBuild.dll"));
Environment.SetEnvironmentVariable("MSBuildSDKsPath", Path.Combine(args[0], "Sdks"));
Environment.SetEnvironmentVariable("MSBuildExtensionsPath", args[0]);
using var session = new CSharpSession();
while (await Console.In.ReadLineAsync().ConfigureAwait(false) is { } line)
{
    if (line.Length > ToolingProtocol.MaximumMessageCharacters) return 2;
    var request = JsonSerializer.Deserialize(line, ToolingJson.Default.LanguageRequest);
    if (request is null || request.Version != ToolingProtocol.Version) return 2;
    LanguageReply reply;
    try { reply = await session.HandleAsync(request).ConfigureAwait(false); }
    catch (Exception error)
    {
        await Console.Error.WriteLineAsync(error.ToString()).ConfigureAwait(false);
        reply = new LanguageReply(ToolingProtocol.Version, request.Id) { Error = error.Message };
    }

    var json = JsonSerializer.Serialize(reply, ToolingJson.Default.LanguageReply);
    if (json.Length > ToolingProtocol.MaximumMessageCharacters)
        json = JsonSerializer.Serialize(new LanguageReply(ToolingProtocol.Version, request.Id)
        {
            Error = "The language service response exceeds its transport limit.",
        }, ToolingJson.Default.LanguageReply);
    await Console.Out.WriteLineAsync(json).ConfigureAwait(false);
}
return 0;
