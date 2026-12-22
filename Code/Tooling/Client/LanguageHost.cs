// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Fluxion.Code.Tooling.Contracts;

namespace Fluxion.Code.Tooling.Client;

/// <summary>
/// The C# service in its own process. Any number of requests can wait for their answers at once; one that is given up
/// is cancelled over there too, and the process goes on. Nothing here runs on the caller's thread.
/// </summary>
/// <param name="memory">The folder the service remembers projects in, or null for none.</param>
public sealed class LanguageHost(string hostAssembly, string workspace, Action<string> log,
    string? memory = null, CancellationToken lifetime = default) : IAsyncDisposable
{
    private readonly SemaphoreSlim _writing = new(1);
    private Connection? _connection;
    private long _lastId;

    /// <summary>One run of the process, with the requests that wait for it.</summary>
    private sealed class Connection(Process process)
    {
        public readonly Process Process = process;
        public readonly ConcurrentDictionary<long, TaskCompletionSource<LanguageReply>> Waiting = new();
        public readonly Dictionary<string, long> SentRevisions = new(StringComparer.OrdinalIgnoreCase);
        public Task Reading = Task.CompletedTask;
        public Task Logging = Task.CompletedTask;
        public CancellationTokenRegistration Stopping;
        public volatile bool IsOver;
    }

    public Task<LanguageReply> RequestAsync(LanguageRequest request, CancellationToken token) =>
        Task.Run(() => SendAsync(request, token), token);

    private async Task<LanguageReply> SendAsync(LanguageRequest request, CancellationToken token)
    {
        var id = Interlocked.Increment(ref _lastId);
        var answered = new TaskCompletionSource<LanguageReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        Connection connection;
        await _writing.WaitAsync(token).ConfigureAwait(false);
        try
        {
            connection = await ConnectAsync().ConfigureAwait(false);
            var isAboutFiles = request.Operation is not (LanguageOperation.Open or LanguageOperation.Refresh);
            var snapshots = request.Documents;
            request = request with
            {
                Version = ToolingProtocol.Version,
                Id = id,
                OpenDocuments = [.. snapshots.Select(item => item.Path)],
                Documents = [.. snapshots.Where(item => !connection.SentRevisions.TryGetValue(item.Path, out var sent) || sent != item.Revision)],
            };
            var json = JsonSerializer.Serialize(request, ToolingJson.Default.LanguageRequest);
            if (json.Length > ToolingProtocol.MaximumMessageCharacters)
                throw new InvalidOperationException("The open document snapshots exceed the language service transport limit.");
            connection.Waiting[id] = answered;
            await WriteAsync(connection, json).ConfigureAwait(false);
            if (isAboutFiles)
            {
                connection.SentRevisions.Clear();
                foreach (var snapshot in snapshots) connection.SentRevisions[snapshot.Path] = snapshot.Revision;
            }
        }
        finally
        {
            _writing.Release();
        }

        // The process may have ended between the request's being written and its being waited for.
        if (connection.IsOver) Disconnect(connection);
        try
        {
            var reply = await answered.Task.WaitAsync(token).ConfigureAwait(false);
            return reply.IsCancelled ? throw new OperationCanceledException("The C# service gave the request up.") : reply;
        }
        catch (OperationCanceledException) when (connection.Waiting.TryRemove(id, out _))
        {
            _ = Task.Run(() => CancelAsync(connection, id), CancellationToken.None);
            throw;
        }
    }

    /// <summary>A request once begun is written whole, whoever still wants it: half of one would spoil the next.</summary>
    private static async Task WriteAsync(Connection connection, string json)
    {
        try
        {
            await connection.Process.StandardInput.WriteLineAsync(json).ConfigureAwait(false);
            await connection.Process.StandardInput.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception failed) when (failed is IOException or ObjectDisposedException)
        {
            Disconnect(connection);
        }
    }

    private async Task CancelAsync(Connection connection, long id)
    {
        var json = JsonSerializer.Serialize(new LanguageRequest(ToolingProtocol.Version, 0, LanguageOperation.Cancel, string.Empty, string.Empty, null, null, 0, [])
        {
            Subject = id,
        }, ToolingJson.Default.LanguageRequest);
        await _writing.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (!connection.IsOver) await WriteAsync(connection, json).ConfigureAwait(false);
        }
        finally
        {
            _writing.Release();
        }
    }

    // ---- The process

    private async Task<Connection> ConnectAsync()
    {
        lifetime.ThrowIfCancellationRequested();
        if (_connection is { IsOver: false } open) return open;
        await StopAsync().ConfigureAwait(false);
        if (!File.Exists(hostAssembly)) throw new FileNotFoundException("The C# language host is missing.", hostAssembly);
        var start = DotnetToolchain.CreateProcess(DotnetToolchain.HostExecutable, workspace, memory is null ? [hostAssembly] : [hostAssembly, memory]);
        start.RedirectStandardInput = true;
        start.StandardInputEncoding = new UTF8Encoding(false);
        start.StandardOutputEncoding = Encoding.UTF8;
        var connection = new Connection(Process.Start(start) ?? throw new IOException("Could not start the C# language host."));
        _connection = connection;
        connection.Stopping = lifetime.Register(() => DotnetToolchain.Stop(connection.Process));
        connection.Reading = Task.Run(() => ReadRepliesAsync(connection), CancellationToken.None);
        connection.Logging = Task.Run(() => LogErrorsAsync(connection.Process.StandardError), CancellationToken.None);
        return connection;
    }

    private static async Task ReadRepliesAsync(Connection connection)
    {
        try
        {
            while (await connection.Process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (line.Length > ToolingProtocol.MaximumMessageCharacters || JsonSerializer.Deserialize(line, ToolingJson.Default.LanguageReply) is not { Version: ToolingProtocol.Version } reply) break;
                if (connection.Waiting.TryRemove(reply.Id, out var waiting)) waiting.TrySetResult(reply);
            }
        }
        catch (Exception failed) when (failed is IOException or JsonException or ObjectDisposedException)
        {
            // Nothing more can be made of what it says.
        }

        Disconnect(connection);
        DotnetToolchain.Stop(connection.Process);
    }

    /// <summary>Nobody will answer any more. The next request starts the process again.</summary>
    private static void Disconnect(Connection connection)
    {
        connection.IsOver = true;
        foreach (var id in connection.Waiting.Keys)
            if (connection.Waiting.TryRemove(id, out var waiting)) waiting.TrySetException(new IOException("The C# language host has stopped."));
    }

    private async Task LogErrorsAsync(StreamReader reader)
    {
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line) log(line);
    }

    private async Task StopAsync()
    {
        if (_connection is not { } connection) return;
        _connection = null;
        connection.Stopping.Dispose();
        Disconnect(connection);
        using (connection.Process)
        {
            DotnetToolchain.Stop(connection.Process);
            await connection.Process.WaitForExitAsync().ConfigureAwait(false);
            await Task.WhenAll(connection.Reading, connection.Logging).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _writing.WaitAsync().ConfigureAwait(false);
        try { await StopAsync().ConfigureAwait(false); }
        finally { _writing.Release(); }
    }
}
