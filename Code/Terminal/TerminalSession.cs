// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using System.Threading.Channels;

namespace Fluxion.Code.Terminal;

/// <summary>A shell and its screen. Reading, writing and closing it are done on threads of their own: nobody waits for the program in it.</summary>
public sealed class TerminalSession : IDisposable
{
    private const int ReadBytes = 16 * 1024;
    /// <summary>How long a program may take to end once its console closes: a little more than Windows itself gives it.</summary>
    private static readonly TimeSpan LongestFarewell = TimeSpan.FromSeconds(6);
    private readonly PseudoConsole _console;
    private readonly Channel<Action<FileStream>> _inputs = Channel.CreateUnbounded<Action<FileStream>>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Action _changed;
    private readonly Action<int> _ended;
    private readonly ManualResetEvent _isOver = new(false);
    private volatile bool _isClosed;
    private volatile int _exitCode;
    private volatile bool _hasEnded;

    /// <param name="changed">Told on another thread that there is something new to show.</param>
    /// <param name="ended">Told on another thread, once, that the program ended by itself, and with which code.</param>
    public TerminalSession(string commandLine, string directory, int columns, int rows, int history, Action changed, Action<int> ended)
    {
        (_changed, _ended) = (changed, ended);
        Screen = new TerminalScreen(columns, rows, history) { Answer = Send };
        _console = PseudoConsole.Start(commandLine, directory, columns, rows);
        new Thread(Read) { IsBackground = true, Name = "Terminal output" }.Start();
        new Thread(Write) { IsBackground = true, Name = "Terminal input" }.Start();
        new Thread(WaitForEnd) { IsBackground = true, Name = "Terminal end" }.Start();
    }

    public TerminalScreen Screen { get; }

    /// <summary>The code its program ended with, or null while it runs.</summary>
    public int? ExitCode => _hasEnded ? _exitCode : null;

    public void Send(string text)
    {
        if (text.Length > 0) _inputs.Writer.TryWrite(input => input.Write(Encoding.UTF8.GetBytes(text)));
    }

    public void Resize(int columns, int rows)
    {
        lock (Screen.Gate) Screen.Resize(columns, rows);
        _inputs.Writer.TryWrite(_ => _console.Resize(columns, rows));
    }

    private void Read()
    {
        var bytes = new byte[ReadBytes];
        using var output = new FileStream(_console.Output, FileAccess.Read, bufferSize: 0);
        try
        {
            while (output.Read(bytes) is > 0 and var count)
            {
                // Once it is closed the rest is only taken so that the console can end.
                if (_isClosed) continue;
                lock (Screen.Gate) Screen.Write(bytes.AsSpan(0, count));
                _changed();
            }
        }
        catch (IOException)
        {
            // The other end is gone.
        }

        _hasEnded = true;
        if (!_isClosed) _ended(_exitCode);
    }

    private void Write()
    {
        using var input = new FileStream(_console.Input, FileAccess.Write, bufferSize: 0);
        try
        {
            while (_inputs.Reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
                while (_inputs.Reader.TryRead(out var act)) act(input);
        }
        catch (IOException)
        {
            // Nobody reads it any more.
        }
    }

    private void WaitForEnd()
    {
        using var process = new ManualResetEvent(false) { SafeWaitHandle = _console.Process };
        process.WaitOne();
        _isOver.Set();
        // The output ends with the console, so the code is there before anybody asks for it.
        _exitCode = _console.ExitCode;
        _inputs.Writer.TryComplete();
        _console.Close();
    }

    public void Dispose()
    {
        _isClosed = true;
        _inputs.Writer.TryComplete();
        // Closing asks every program in it to end, and the slowest is waited for: not here. It is no background thread, so nothing stays when the window was the last one.
        new Thread(End) { Name = "Terminal close" }.Start();
    }

    private void End()
    {
        _console.Close();
        // A shell that was only starting is not told that its console closes, and would stay for ever.
        if (!_isOver.WaitOne(LongestFarewell)) _console.Stop();
    }
}
