// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Platform;

namespace Fluxion.Code.Workbench.Commands;

/// <summary>What a terminal sends for the keys that are no letters, as programs have known them since the xterm.</summary>
public static class TerminalKeyText
{
    /// <summary>The text of a key, or null for one that is told of as a letter, or means nothing.</summary>
    public static string? Of(Chord pressed, bool applicationKeys)
    {
        var (key, mods) = pressed;
        var (shift, control, alt) = ((mods & Mods.Shift) != 0, (mods & Mods.Control) != 0, (mods & Mods.Alt) != 0);
        switch (key)
        {
            case Key.Enter or Key.KpEnter: return WithAlt("\r");
            case Key.Escape: return WithAlt("\e");
            case Key.Tab: return shift ? "\e[Z" : "\t";
            case Key.Backspace: return WithAlt(control ? "\b" : "\x7F");
            case Key.Space when control: return "\0";
            case >= Key.A and <= Key.Z when control: return WithAlt(((char)(key - Key.A + 1)).ToString());
            case >= Key.A and <= Key.Z when alt: return "\e" + (char)(shift ? (int)key : key - Key.A + 'a');
            case >= Key.D0 and <= Key.D9 when alt && !control: return "\e" + (char)key;
        }

        // Held keys are one number after the sequence's own.
        var held = 1 + (shift ? 1 : 0) + (alt ? 2 : 0) + (control ? 4 : 0);
        if (LetterOf(key) is { } letter)
            return held > 1 ? $"\e[1;{held}{letter}" : (key is >= Key.F1 and <= Key.F4 || applicationKeys ? "\eO" : "\e[") + letter;
        if (NumberOf(key) is { } number) return held > 1 ? $"\e[{number};{held}~" : $"\e[{number}~";
        return null;

        string WithAlt(string text) => alt ? "\e" + text : text;
    }

    private static char? LetterOf(Key key) => key switch
    {
        Key.Up => 'A', Key.Down => 'B', Key.Right => 'C', Key.Left => 'D', Key.End => 'F', Key.Home => 'H',
        >= Key.F1 and <= Key.F4 => (char)('P' + (key - Key.F1)),
        _ => null,
    };

    private static int? NumberOf(Key key) => key switch
    {
        Key.Insert => 2, Key.Delete => 3, Key.PageUp => 5, Key.PageDown => 6, Key.F5 => 15,
        >= Key.F6 and <= Key.F10 => 17 + (key - Key.F6),
        Key.F11 => 23, Key.F12 => 24,
        _ => null,
    };
}
