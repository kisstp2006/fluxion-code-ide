// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.Workbench.Commands;

/// <summary>One thing the program can do. Its words, icon, keys and places are data, found by its id.</summary>
public sealed class Command(string id, Action run, Func<bool>? isEnabled, Func<bool>? isOn, Func<bool>? isShown)
{
    public string Id { get; } = id;
    public bool IsEnabled => IsShown && (isEnabled?.Invoke() ?? true);
    /// <summary>Whether there is a use for it in what is open. Without one it is in no menu.</summary>
    public bool IsShown => isShown?.Invoke() ?? true;
    /// <summary>Whether it is a switch that is on now, such as a panel that is shown.</summary>
    public bool IsOn => isOn?.Invoke() ?? false;
    public bool IsSwitch => isOn is not null;

    public bool TryRun()
    {
        if (!IsEnabled) return false;
        run();
        return true;
    }
}

/// <summary>Every command by its id: menus, the toolbar, keys and the palette all run them from here.</summary>
public sealed class CommandTable
{
    private readonly Dictionary<string, Command> _commands = new(StringComparer.Ordinal);

    public IReadOnlyCollection<Command> All => _commands.Values;

    public void Add(string id, Action run, Func<bool>? isEnabled = null, Func<bool>? isOn = null, Func<bool>? isShown = null) =>
        _commands.Add(id, new Command(id, run, isEnabled, isOn, isShown));

    public void Remove(string id) => _commands.Remove(id);

    /// <summary>Told of each command after it ran.</summary>
    public event Action<string>? Ran;

    public Command? Find(string id) => _commands.GetValueOrDefault(id);

    public bool TryRun(string id)
    {
        if (Find(id) is not { } command || !command.TryRun()) return false;
        Ran?.Invoke(id);
        return true;
    }
}
