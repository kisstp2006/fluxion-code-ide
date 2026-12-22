// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Tooling.Host;
using Fluxion.Code.Tooling.Host.Projects;

// An optional folder to remember projects in.
if (args.Length > 1)
{
    Console.Error.WriteLine("Pass at most the folder to remember projects in.");
    return 1;
}

using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
await using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
// What a library prints must not get between the replies.
Console.SetOut(Console.Error);

// The services take a while to put together, so they are begun before anybody asks.
_ = Task.Run(() => ProjectModel.Empty);
var session = new CSharpSession(new ToolingMemory(args.FirstOrDefault()));
var running = new ConcurrentDictionary<long, CancellationTokenSource>();
var replies = Channel.CreateUnbounded<LanguageReply>(new UnboundedChannelOptions { SingleReader = true });
var writing = Task.Run(WriteReplies);

while (await input.ReadLineAsync().ConfigureAwait(false) is { } line)
{
    if (line.Length > ToolingProtocol.MaximumMessageCharacters) return 2;
    var request = JsonSerializer.Deserialize(line, ToolingJson.Default.LanguageRequest);
    if (request is null || request.Version != ToolingProtocol.Version) return 2;
    if (request.Operation == LanguageOperation.Cancel)
    {
        // Cancelled in the background: what listens to it runs right there, and the next request is waiting.
        if (running.TryGetValue(request.Subject, out var wanted)) _ = Task.Run(wanted.Cancel);
        continue;
    }

    // The texts are taken here, in the order they were sent. The work is done beside the other requests'.
    var work = session.Take(request);
    var stop = running[request.Id] = new CancellationTokenSource();
    _ = Task.Run(() => Answer(request, work, stop.Token));
}

replies.Writer.Complete();
await writing.ConfigureAwait(false);
return 0;

async Task Answer(LanguageRequest request, Func<CancellationToken, Task<LanguageReply>> work, CancellationToken stop)
{
    LanguageReply reply;
    try
    {
        reply = await work(stop).ConfigureAwait(false);
    }
    catch (OperationCanceledException)
    {
        reply = new LanguageReply(ToolingProtocol.Version, request.Id) { IsCancelled = true };
    }
    catch (Exception error)
    {
        await Console.Error.WriteLineAsync(error.ToString()).ConfigureAwait(false);
        reply = new LanguageReply(ToolingProtocol.Version, request.Id) { Error = error.Message };
    }

    // Not disposed: a cancellation may be on its way to it.
    running.TryRemove(request.Id, out _);
    replies.Writer.TryWrite(reply);
}

async Task WriteReplies()
{
    await foreach (var reply in replies.Reader.ReadAllAsync().ConfigureAwait(false))
    {
        var json = JsonSerializer.Serialize(reply, ToolingJson.Default.LanguageReply);
        if (json.Length > ToolingProtocol.MaximumMessageCharacters)
            json = JsonSerializer.Serialize(new LanguageReply(ToolingProtocol.Version, reply.Id)
            {
                Error = "The language service response exceeds its transport limit.",
            }, ToolingJson.Default.LanguageReply);
        await output.WriteLineAsync(json).ConfigureAwait(false);
        await output.FlushAsync().ConfigureAwait(false);
    }
}
