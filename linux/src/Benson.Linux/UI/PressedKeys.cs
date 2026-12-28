using Benson.Core.Models;
using Held = Avalonia.Input.KeyModifiers;
using Key = Avalonia.Input.Key;

namespace Benson.Linux.UI;

/// <summary>Reads the keys that one of Benson's windows gets, for a shortcut.</summary>
internal static class PressedKeys
{
    /// <summary>Null for keys that are only held, for the number pad and for keys without a name.</summary>
    /// <param name="symbol">What the key types.</param>
    public static KeyCombo? From(Key key, Held held, string? symbol)
    {
        var modifiers = (held.HasFlag(Held.Control) ? KeyModifiers.Ctrl : 0) | (held.HasFlag(Held.Alt) ? KeyModifiers.Alt : 0) |
                        (held.HasFlag(Held.Shift) ? KeyModifiers.Shift : 0) | (held.HasFlag(Held.Meta) ? KeyModifiers.Win : 0);
        return KeyCombo.Of(modifiers, NameOf(key, symbol));
    }

    private static string? NameOf(Key key, string? symbol)
    {
        if (key >= Key.A && key <= Key.Z) return key.ToString();
        if (key >= Key.D0 && key <= Key.D9) return ((char)('0' + (key - Key.D0))).ToString();
        if (key >= Key.F1 && key <= Key.F24) return $"F{key - Key.F1 + 1}";
        if (key >= Key.NumPad0 && key <= Key.Divide) return null;
        switch (key)
        {
            case Key.Space: return "Space";
            case Key.Enter: return "Enter";
            case Key.Tab: return "Tab";
            case Key.Escape: return "Esc";
            case Key.Back: return "Backspace";
            case Key.Delete: return "Delete";
            case Key.Insert: return "Insert";
            case Key.Home: return "Home";
            case Key.End: return "End";
            case Key.PageUp: return "PageUp";
            case Key.PageDown: return "PageDown";
            case Key.Left: return "Left";
            case Key.Right: return "Right";
            case Key.Up: return "Up";
            case Key.Down: return "Down";
        }
        if (symbol is { Length: 1 } && symbol[0] > ' ' && !char.IsControl(symbol[0])) return symbol;
        // With Ctrl held a key types nothing that can be shown.
        return key switch
        {
            Key.OemMinus => "-",
            Key.OemPlus => "=",
            Key.OemOpenBrackets => "[",
            Key.OemCloseBrackets => "]",
            Key.OemPipe => "\\",
            Key.OemSemicolon => ";",
            Key.OemQuotes => "'",
            Key.OemComma => ",",
            Key.OemPeriod => ".",
            Key.OemQuestion => "/",
            Key.OemTilde => "`",
            _ => null
        };
    }
}
