// SPDX-License-Identifier: MIT OR Apache-2.0
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Fluxion.Code.Tooling.Contracts;

namespace Fluxion.Code.Workbench.Startup;

/// <summary>What a running program has open.</summary>
public sealed record OpenWorkspace(string Folder, string? Project);

/// <summary>
/// The programs of a person that run at the same time. Each has a pipe on which a new one asks whether it has the
/// wanted workspace open, and hands over what it was started for.
/// </summary>
public sealed partial class RunningWindows : IDisposable
{
    private const string Prefix = "FluxionCode", Pipes = @"\\.\pipe\";
    private const int KeyLength = 16, ConnectMilliseconds = 500;
    private static readonly TimeSpan LongestTalk = TimeSpan.FromSeconds(2);
    private static int _count;

    private readonly CancellationTokenSource _stop = new();
    private readonly Task _listening;

    private RunningWindows(string name, Func<OpenWorkspace?> open, Action<SourceLocation?> show) => _listening = ListenAsync(name, open, show, _stop.Token);

    /// <summary>How well a running program suits what is asked for.</summary>
    private enum Match { None, HoldsFile, SameWorkspace }

    /// <summary>Answers the programs that are started from now on.</summary>
    /// <param name="userDirectory">Where the person's settings are: only programs with the same ones know of each other.</param>
    /// <param name="open">What is open now. It is asked on another thread.</param>
    /// <param name="show">Told on another thread what to show, or null for the window alone.</param>
    public static RunningWindows Listen(string? userDirectory, Func<OpenWorkspace?> open, Action<SourceLocation?> show) =>
        new($"{PrefixOf(userDirectory)}{Environment.ProcessId}.{Interlocked.Increment(ref _count)}", open, show);

    /// <summary>Has a running program show it that has its workspace open, or else its file in the open workspace.</summary>
    /// <returns>Whether one does.</returns>
    public static bool Show(StartTarget target, string? userDirectory)
    {
        var prefix = PrefixOf(userDirectory);
        var asked = new List<(Match Match, Talk Talk, int Process)>();
        try
        {
            foreach (var name in Directory.EnumerateFiles(Pipes).Select(static path => path[Pipes.Length..]).Where(name => name.StartsWith(prefix, StringComparison.Ordinal)))
                if (Talk.With(name) is { } talk) asked.Add((talk.Ask(target), talk, int.Parse(name.AsSpan(prefix.Length, name.LastIndexOf('.') - prefix.Length))));
            var best = asked.Where(static one => one.Match != Match.None).OrderByDescending(static one => one.Match).FirstOrDefault();
            if (best.Talk is null) return false;
            // Only who is in front may let another program come to the front.
            AllowSetForegroundWindow(best.Process);
            return best.Talk.Open();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            foreach (var (_, talk, _) in asked) talk.Dispose();
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listening.Wait();
        _stop.Dispose();
    }

    private static string PrefixOf(string? userDirectory) => $"{Prefix}.{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(userDirectory ?? string.Empty).ToUpperInvariant())))[..KeyLength]}.";

    private static async Task ListenAsync(string name, Func<OpenWorkspace?> open, Action<SourceLocation?> show, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                // Who asks and then says nothing does not keep the others waiting.
                using var limit = new Timer(static pipe => ((IDisposable)pipe!).Dispose(), pipe, LongestTalk, Timeout.InfiniteTimeSpan);
                Answer(pipe, open, show);
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException or UnauthorizedAccessException)
            {
                // The one that asked is gone, or this one is.
            }
        }
    }

    private static void Answer(Stream pipe, Func<OpenWorkspace?> open, Action<SourceLocation?> show)
    {
        using var reader = new BinaryReader(pipe, Encoding.UTF8, leaveOpen: true);
        using var writer = new BinaryWriter(pipe, Encoding.UTF8, leaveOpen: true);
        var target = ReadTarget(reader);
        writer.Write((byte)MatchOf(target, open()));
        writer.Flush();
        if (!reader.ReadBoolean()) return;
        show(target.Place);
        writer.Write(true);
        writer.Flush();
    }

    private static Match MatchOf(StartTarget target, OpenWorkspace? open)
    {
        if (open is null) return Match.None;
        if (target.Folder is { } folder && Same(folder, open.Folder) && (target.Project is null || open.Project is null || Same(target.Project, open.Project))) return Match.SameWorkspace;
        return target.Place is { } place && place.Path.StartsWith(Path.TrimEndingDirectorySeparator(open.Folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? Match.HoldsFile : Match.None;

        static bool Same(string one, string other) => Path.TrimEndingDirectorySeparator(one).Equals(Path.TrimEndingDirectorySeparator(other), StringComparison.OrdinalIgnoreCase);
    }

    private static StartTarget ReadTarget(BinaryReader reader)
    {
        var (folder, project, file) = (Next(), Next(), Next());
        var (line, column) = (reader.ReadInt32(), reader.ReadInt32());
        return new StartTarget(folder, project, file is null ? null : new SourceLocation(file, line, column));

        string? Next() => reader.ReadString() is { Length: > 0 } text ? text : null;
    }

    private static void WriteTarget(BinaryWriter writer, StartTarget target)
    {
        foreach (var text in (ReadOnlySpan<string?>)[target.Folder, target.Project, target.Place?.Path]) writer.Write(text ?? string.Empty);
        writer.Write(target.Place?.Line ?? 0);
        writer.Write(target.Place?.Column ?? 0);
        writer.Flush();
    }

    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool AllowSetForegroundWindow(int process);

    /// <summary>The talk with one running program.</summary>
    private sealed class Talk : IDisposable
    {
        private readonly NamedPipeClientStream _pipe;
        private readonly BinaryReader _reader;
        private readonly BinaryWriter _writer;

        private Talk(NamedPipeClientStream pipe) => (_pipe, _reader, _writer) = (pipe, new BinaryReader(pipe), new BinaryWriter(pipe));

        /// <returns>Null where it does not answer: it is just closing, or it runs with other rights.</returns>
        public static Talk? With(string name)
        {
            var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            try
            {
                pipe.Connect(ConnectMilliseconds);
                return new Talk(pipe);
            }
            catch (Exception error) when (error is IOException or TimeoutException or UnauthorizedAccessException)
            {
                pipe.Dispose();
                return null;
            }
        }

        public Match Ask(StartTarget target)
        {
            try
            {
                WriteTarget(_writer, target);
                return (Match)_reader.ReadByte();
            }
            catch (IOException)
            {
                return Match.None;
            }
        }

        public bool Open()
        {
            _writer.Write(true);
            _writer.Flush();
            return _reader.ReadBoolean();
        }

        public void Dispose() => _pipe.Dispose();
    }
}
