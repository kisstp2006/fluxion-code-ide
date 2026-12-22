// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Platform;

namespace Fluxion.Code.Workbench.Configuration;

/// <summary>A key with what is held down beside it.</summary>
public readonly record struct Chord(Key Key, Mods Mods)
{
    private const Mods Counted = Mods.Shift | Mods.Control | Mods.Alt;

    /// <summary>The chord of a key press, or null while AltGr writes a character. A letter is the one on the key, wherever its layout has it.</summary>
    public static Chord? Of(in KeyData pressed)
    {
        if ((pressed.Mods & Mods.AltGraph) != 0) return null;
        return new Chord(pressed.VirtualKey is >= Key.A and <= Key.Z ? pressed.VirtualKey : pressed.Key, pressed.Mods & Counted);
    }

    /// <summary>Whether it is Shift or its like and no key yet.</summary>
    public bool IsHeldAlone => Key is >= Key.LeftShift and <= Key.RightSuper;

    /// <summary>Whether the key goes on to type a letter.</summary>
    public bool Writes => (Mods & (Mods.Control | Mods.Alt)) == 0;

    /// <summary>Reads "Ctrl+Shift+P".</summary>
    public static bool TryParse(string text, out Chord chord)
    {
        chord = default;
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        var mods = Mods.None;
        foreach (var part in parts[..^1])
        {
            var held = part switch { "Ctrl" => Mods.Control, "Shift" => Mods.Shift, "Alt" => Mods.Alt, _ => Mods.None };
            if (held == Mods.None) return false;
            mods |= held;
        }

        // A digit is a key of that name, and not the number of one.
        var name = parts[^1] is [>= '0' and <= '9'] digit ? $"D{digit}" : parts[^1];
        if (!Enum.TryParse<Key>(name, out var key) || !Enum.IsDefined(key)) return false;
        chord = new Chord(key, mods);
        return true;
    }

    public string Describe(Locale locale)
    {
        var parts = new List<string>(4);
        if ((Mods & Mods.Control) != 0) parts.Add(locale["key.Ctrl"]);
        if ((Mods & Mods.Shift) != 0) parts.Add(locale["key.Shift"]);
        if ((Mods & Mods.Alt) != 0) parts.Add(locale["key.Alt"]);
        parts.Add(Key is >= Key.D0 and <= Key.D9 ? ((char)Key).ToString() : locale.Find($"key.{Key}") ?? Key.ToString());
        return string.Join('+', parts);
    }
}

/// <summary>The keys of a command: one chord, or two after each other.</summary>
public readonly record struct Shortcut(Chord First, Chord? Second = null)
{
    public static implicit operator Shortcut(Chord chord) => new(chord);

    /// <summary>Reads "Ctrl+Shift+P" or "Ctrl+K Ctrl+W".</summary>
    public static bool TryParse(string text, out Shortcut shortcut)
    {
        shortcut = default;
        var strokes = text.Replace(" +", "+").Replace("+ ", "+").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (strokes.Length is 0 or > 2 || !Chord.TryParse(strokes[0], out var first)) return false;
        shortcut = first;
        if (strokes.Length == 1) return true;
        if (!Chord.TryParse(strokes[1], out var second)) return false;
        shortcut = new Shortcut(first, second);
        return true;
    }

    public string Describe(Locale locale) => Second is { } second ? $"{First.Describe(locale)} {second.Describe(locale)}" : First.Describe(locale);
}

/// <summary>Which command a shortcut means in each place: the code, a list, a field, or anywhere (global).</summary>
public sealed class Keymap
{
    public const string FileName = "keymap.json";
    /// <summary>Where the keys of the code are.</summary>
    public const string CodeContext = "text";
    private readonly Dictionary<(string Context, Shortcut Keys), string> _commands = [];
    /// <summary>How many shortcuts of two strokes begin with a chord.</summary>
    private readonly Dictionary<(string Context, Chord First), int> _beginnings = [];
    private readonly Dictionary<string, Shortcut> _firstShortcut = [];

    /// <summary>The person's keys go over the program's; an empty command takes a key away.</summary>
    /// <param name="macros">The keys of the person's macros, which go over both in the code.</param>
    public Keymap(WorkbenchData data, IEnumerable<KeyValuePair<string, string>>? macros = null)
    {
        foreach (var (context, keys) in data.Keys) Add(context, keys);
        AddOwn(data.UserFile(FileName));
        Add(CodeContext, macros ?? []);
    }

    private void AddOwn(string? path)
    {
        if (path is null || !File.Exists(path)) return;
        try
        {
            foreach (var (context, keys) in WorkbenchData.Read(path, DataJson.Default.DictionaryStringDictionaryStringString)) Add(context, keys);
        }
        catch (DataException error)
        {
            Problem = error.InnerException!.Message;
        }
    }

    public string? Problem { get; private set; }

    /// <summary>What was written as keys and is not.</summary>
    public List<string> Unknown { get; } = [];

    public IEnumerable<string> CommandIds => _commands.Values;

    public string? CommandFor(string context, Shortcut keys) => _commands.GetValueOrDefault((context, keys));

    /// <summary>Whether a chord waits for a second one.</summary>
    public bool Begins(string context, Chord chord) => _beginnings.GetValueOrDefault((context, chord)) > 0;

    /// <summary>The keys shown for a command: the first of those it has.</summary>
    public Shortcut? ShortcutOf(string command) => _firstShortcut.TryGetValue(command, out var keys) ? keys : null;

    private void Add(string context, IEnumerable<KeyValuePair<string, string>> keys)
    {
        foreach (var (text, command) in keys)
        {
            if (!Shortcut.TryParse(text, out var shortcut))
            {
                Unknown.Add(text);
                continue;
            }

            // One stroke hides the shortcuts it would begin, and they hide it.
            if (shortcut.Second is not null) Remove(context, shortcut.First);
            else if (Begins(context, shortcut.First))
                foreach (var hidden in _commands.Keys.Where(keys => keys.Context == context && keys.Keys.First == shortcut.First).ToArray()) Remove(context, hidden.Keys);
            Remove(context, shortcut);
            if (command.Length == 0) continue;
            _commands[(context, shortcut)] = command;
            _firstShortcut.TryAdd(command, shortcut);
            if (shortcut.Second is not null) _beginnings[(context, shortcut.First)] = _beginnings.GetValueOrDefault((context, shortcut.First)) + 1;
        }
    }

    private void Remove(string context, Shortcut shortcut)
    {
        if (!_commands.Remove((context, shortcut), out var command)) return;
        if (shortcut.Second is not null) _beginnings[(context, shortcut.First)]--;
        if (_firstShortcut.GetValueOrDefault(command) != shortcut) return;
        _firstShortcut.Remove(command);
        foreach (var other in _commands.Where(pair => pair.Value == command)) _firstShortcut.TryAdd(command, other.Key.Keys);
    }
}
