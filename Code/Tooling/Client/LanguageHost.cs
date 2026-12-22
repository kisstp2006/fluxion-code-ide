// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics;
using System.Text.Json;
using Fluxion.Code.Tooling.Contracts;

namespace Fluxion.Code.Tooling.Client;

public sealed class LanguageHost(string hostAssembly, string workspace, DotnetToolchain toolchain, Action<string> log,
    CancellationToken lifetime = default)
    : IAsyncDisposable
{
    private readonly SemaphoreSlim _exchange = new(1);
    private Process? _process;
    private Task? _stderr;
    private CancellationTokenRegistration _stopProcess;
    private readonly Dictionary<string, long> _sentVersions = new(StringComparer.OrdinalIgnoreCase);
    private long _nextId;

    public async Task<LanguageReply> RequestAsync(LanguageRequest request, CancellationToken token)
    {
        await _exchange.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var process = await GetProcessAsync().ConfigureAwait(false);
            if (request.Operation == LanguageOperation.Open) _sentVersions.Clear();
            var snapshots = request.Documents;
            request = request with
            {
                Version = ToolingProtocol.Version,
                Id = ++_nextId,
                OpenDocuments = snapshots.Select(item => item.Path).ToArray(),
                Documents = snapshots.Where(item => !_sentVersions.TryGetValue(item.Path, out var version) || version != item.Revision).ToArray(),
            };
            var json = JsonSerializer.Serialize(request, ToolingJson.Default.LanguageRequest);
            if (json.Length > ToolingProtocol.MaximumMessageCharacters)
                throw new InvalidOperationException("The open document snapshots exceed the language service transport limit.");

            try
            {
                await process.StandardInput.WriteLineAsync(json.AsMemory(), token).ConfigureAwait(false);
                await process.StandardInput.FlushAsync(token).ConfigureAwait(false);
                var line = await process.StandardOutput.ReadLineAsync(token).ConfigureAwait(false);
                if (line is null || line.Length > ToolingProtocol.MaximumMessageCharacters)
                    throw new IOException("The C# language host disconnected or returned an oversized response.");

                var reply = JsonSerializer.Deserialize(line, ToolingJson.Default.LanguageReply);
                if (reply is null || reply.Id != request.Id || reply.Version != ToolingProtocol.Version)
                    throw new IOException("The C# language host returned an incompatible response.");
                if (reply.Error is null)
                {
                    _sentVersions.Clear();
                    foreach (var snapshot in snapshots) _sentVersions[snapshot.Path] = snapshot.Revision;
                }
                return reply;
            }
            catch
            {
                await StopAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _exchange.Release();
        }
    }

    private async Task<Process> GetProcessAsync()
    {
        lifetime.ThrowIfCancellationRequested();
        if (_process is { HasExited: false } running) return running;
        await StopAsync().ConfigureAwait(false);
        if (!File.Exists(hostAssembly)) throw new FileNotFoundException("The C# language host is missing.", hostAssembly);
        var start = DotnetToolchain.CreateProcess(toolchain.Executable, workspace, [hostAssembly, toolchain.SdkDirectory]);
        start.RedirectStandardInput = true;
        start.StandardInputEncoding = new System.Text.UTF8Encoding(false);
        start.StandardOutputEncoding = System.Text.Encoding.UTF8;
        var process = Process.Start(start) ?? throw new IOException("Could not start the C# language host.");
        _process = process;
        _stopProcess = lifetime.Register(() => DotnetToolchain.Stop(process));
        _stderr = DrainErrorsAsync(process.StandardError);
        return process;
    }

    private async Task DrainErrorsAsync(StreamReader reader)
    {
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line) log(line);
    }

    private async Task StopAsync()
    {
        if (_process is not { } process) return;
        _process = null;
        _sentVersions.Clear();
        _stopProcess.Dispose();
        using (process)
        {
            DotnetToolchain.Stop(process);
            await process.WaitForExitAsync().ConfigureAwait(false);
            if (_stderr is not null) await _stderr.ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _exchange.WaitAsync().ConfigureAwait(false);
        try { await StopAsync().ConfigureAwait(false); }
        finally { _exchange.Release(); }
    }
}
