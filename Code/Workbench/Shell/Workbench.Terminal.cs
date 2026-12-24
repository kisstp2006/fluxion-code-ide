// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Terminal;
using Fluxion.Code.Workbench.Commands;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Platform;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>The terminals of the panel below. Each is a shell in a console of its own; one of them is shown.</summary>
public sealed partial class Workbench
{
    private const string TerminalPanel = "terminal", TerminalMenu = "terminal";
    private static readonly string[] UsualShells = ["pwsh.exe", "powershell.exe", "cmd.exe"];
    private readonly List<OpenTerminal> _terminals = [];
    /// <summary>Every shell that runs, from the moment it does, behind <see cref="_wakeGate"/>: they are started on other threads.</summary>
    private readonly HashSet<TerminalSession> _sessions = [];
    private OpenTerminal? _terminal;
    /// <summary>The one on the screen. Output of others needs no new frame.</summary>
    private volatile TerminalSession? _shownTerminal;
    private int _terminalHasNews;
    private int _terminalsMade;

    private sealed record OpenTerminal(TerminalSession Session, string Name, string Shell);

    private TerminalView Screen => _main.View.Terminal;
    private bool IsTerminalFocused => _editor.FocusedSurface == Screen;

    private void FocusTerminal()
    {
        GoToMain();
        _editor.Focus(Screen);
    }

    private void AddTerminalCommands()
    {
        var hasTerminal = () => _terminal is not null;
        _commands.Add("terminal.new", () => StartTerminal(_tree?.Root.Path));
        _commands.Add("terminal.close", () => CloseTerminal(_terminal!), hasTerminal);
        _commands.Add("terminal.next", () => StepTerminal(1), () => _terminals.Count > 1);
        _commands.Add("terminal.previous", () => StepTerminal(-1), () => _terminals.Count > 1);
        _commands.Add("terminal.clear", ClearTerminal, hasTerminal);
        _commands.Add("terminal.copy", () =>
        {
            Copy(Screen.SelectedText);
            Screen.ClearSelection();
        }, () => Screen.HasSelection);
        _commands.Add("terminal.paste", () => Paste(ClipboardText()), hasTerminal);
        _commands.Add("terminal.selectAll", Screen.SelectAll, hasTerminal);
        _commands.Add("terminal.pageUp", () => Screen.ScrollPages(-1), hasTerminal);
        _commands.Add("terminal.pageDown", () => Screen.ScrollPages(1), hasTerminal);
        _commands.Add("terminal.end", Screen.ShowEnd, hasTerminal);
        _commands.Add("explorer.terminal", () => StartTerminal(TargetFolder), () => TargetFolder is not null);
    }

    /// <summary>Shows the terminal and goes to it, or hides it where it has the keys already.</summary>
    private void ShowTerminal()
    {
        if (!LeaveZen() && _panelShown && _panel == TerminalPanel && IsTerminalFocused)
        {
            _panelShown = false;
            FocusEditor();
            return;
        }

        (_panelShown, _panel) = (true, TerminalPanel);
        if (_terminal is null) StartTerminal(_tree?.Root.Path);
        else FocusTerminal();
    }

    private void StartTerminal(string? folder)
    {
        (_panelShown, _panel) = (true, TerminalPanel);
        var chosen = _settings.Text("terminal.shell").Trim();
        var (columns, rows) = Screen.Size;
        var history = _settings.Number("terminal.history");
        folder ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        InBackground(() =>
        {
            var shell = chosen.Length > 0 ? chosen : UsualShells.First(static name => FindProgram(name) is not null);
            TerminalSession? session = null;
            session = new TerminalSession(File.Exists(shell) ? $"\"{shell}\"" : shell, folder, columns, rows, history, () => TerminalChanged(session),
                code => Post(() => TerminalEnded(session, code)));
            lock (_wakeGate)
            {
                _sessions.Add(session);
                // The window closed while it started, and nobody else will end it.
                if (_disposed) EndTerminals();
            }

            return (Session: session, Shell: Path.GetFileNameWithoutExtension(File.Exists(shell) ? shell : shell.Split(' ')[0]));
        }, made =>
        {
            var terminal = new OpenTerminal(made.Session, _locale.Format("terminal.name", ++_terminalsMade, made.Shell), made.Shell);
            _terminals.Add(terminal);
            Show(terminal);
            // One that ended at once did so before anybody knew it.
            if (made.Session.ExitCode is { } code) TerminalEnded(made.Session, code);
        }, error => Notify(Tones.Bad, "terminal.failed", error.Message));
    }

    private static string? FindProgram(string name) => (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
        .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(folder => Path.Combine(folder, name)).FirstOrDefault(File.Exists);

    /// <summary>To be called within the gate.</summary>
    private void EndTerminals()
    {
        foreach (var session in _sessions) session.Dispose();
        _sessions.Clear();
    }

    private void Show(OpenTerminal terminal)
    {
        _terminal = terminal;
        Screen.Session = terminal.Session;
        if (_panelShown && _panel == TerminalPanel && _dialog is null && _quick is null) FocusTerminal();
    }

    private void StepTerminal(int by) => Show(_terminals[(_terminals.IndexOf(_terminal!) + by + _terminals.Count) % _terminals.Count]);

    private void CloseTerminal(OpenTerminal terminal)
    {
        var index = _terminals.IndexOf(terminal);
        if (index < 0) return;
        _terminals.RemoveAt(index);
        lock (_wakeGate) _sessions.Remove(terminal.Session);
        terminal.Session.Dispose();
        if (terminal != _terminal) return;
        if (_terminals.Count > 0)
        {
            Show(_terminals[Math.Min(index, _terminals.Count - 1)]);
            return;
        }

        (_terminal, Screen.Session, _shownTerminal) = (null, null, null);
        if (_panel == TerminalPanel) _panelShown = false;
        FocusEditor();
    }

    /// <summary>A shell ended by itself.</summary>
    private void TerminalEnded(TerminalSession? session, int code)
    {
        if (_terminals.Find(terminal => terminal.Session == session) is not { } ended) return;
        CloseTerminal(ended);
        if (code != 0) Notify(Tones.Warning, "terminal.ended", ended.Name, code);
    }

    /// <summary>On the terminal's thread: asks for one frame, however much comes before it is drawn.</summary>
    private void TerminalChanged(TerminalSession? session)
    {
        if (session is null || session != _shownTerminal || Interlocked.Exchange(ref _terminalHasNews, 1) != 0) return;
        Post(() =>
        {
            Volatile.Write(ref _terminalHasNews, 0);
            _editor.WakeCaret();
        });
    }

    private void ClearTerminal()
    {
        var screen = _terminal!.Session.Screen;
        lock (screen.Gate) screen.ClearHistory();
        // The shell clears the rest itself: only it knows what stands in its line.
        if (!_terminal.Shell.Equals("cmd", StringComparison.OrdinalIgnoreCase)) _terminal.Session.Send("\f");
        Screen.ShowEnd();
    }

    // ---- The keyboard

    private void SendText(string text)
    {
        if (_terminal is null) return;
        Screen.ShowEnd();
        Screen.ClearSelection();
        _editor.WakeCaret();
        _terminal.Session.Send(text);
    }

    private void Paste(string text)
    {
        // What is pasted is text: it may not hold keys.
        text = text.ReplaceLineEndings("\r").Replace("\e", string.Empty, StringComparison.Ordinal);
        SendText(_terminal!.Session.Screen.BracketsPastes ? $"\e[200~{text}\e[201~" : text);
    }

    private void SendKey(Chord pressed)
    {
        if (_terminal is not null && TerminalKeyText.Of(pressed, _terminal.Session.Screen.SendsApplicationKeys) is { } text) SendText(text);
    }

    // ---- Drawing

    private void DrawTerminalTabs(Ui ui)
    {
        foreach (var terminal in _terminals)
        {
            var id = _text.Id("terminal", terminal.Name);
            BeginControl(ui, id, Sizing.Fit(), ui.Sizes.FieldHeight, terminal == _terminal, inset: ui.Sizes.Loose);
            Say(ui, terminal.Name, terminal == _terminal ? Inks.Text : Inks.DimText);
            if (EndControl(ui, id)) LaterShow(terminal);
        }

        CommandButton(ui, "panel-tool", "terminal.new");
        if (_terminal is not null) CommandButton(ui, "panel-tool", "terminal.close");
    }

    private void LaterShow(OpenTerminal terminal) => Later(() => Show(terminal));

    private void DrawTerminal(Ui ui)
    {
        if (_terminal is null)
        {
            DrawEmpty(ui, "terminal", "terminal.empty", "terminal.emptyHint");
            return;
        }

        _shownTerminal = _terminal.Session;
        _editor.Draw(Screen);
    }
}
