using Avalonia.Input;

namespace Passenger.App.Docking;

/// <summary>Maps window key events to CascadeChord melody glyphs (ported from CascadeIDE).</summary>
public static class CascadeChordMelodyKeyMap
{
    public static bool TryMapChordMelodyGlyph(Key key, KeyModifiers modifiers, PhysicalKey physicalKey, out char ch)
    {
        ch = default;
        bool shift = modifiers.HasFlag(KeyModifiers.Shift);
        if (modifiers.HasFlag(KeyModifiers.Alt) || modifiers.HasFlag(KeyModifiers.Meta))
        {
            return false;
        }

        if (key == Key.Space)
        {
            ch = ' ';
            return true;
        }

        if (physicalKey == PhysicalKey.Semicolon)
        {
            ch = shift ? ':' : ';';
            return true;
        }

        if (physicalKey == PhysicalKey.Digit6 && shift)
        {
            ch = ':';
            return true;
        }

        if (TryMapToChar(key, out ch))
        {
            return true;
        }

        switch (key)
        {
            case Key.OemSemicolon when shift:
                ch = ':';
                return true;
            case Key.OemSemicolon:
                ch = ';';
                return true;
            case Key.OemPeriod when !shift:
                ch = '.';
                return true;
            case Key.Oem2 or Key.Divide:
                ch = '/';
                return true;
            case Key.OemMinus or Key.Subtract:
                ch = shift ? '_' : '-';
                return true;
            case Key.OemPlus or Key.Add:
                ch = shift ? '+' : '=';
                return true;
            default:
                return false;
        }
    }

    public static bool TryMapToChar(Key key, out char ch)
    {
        ch = default;
        if (key >= Key.A && key <= Key.Z)
        {
            ch = (char)('a' + (key - Key.A));
            return true;
        }

        if (key >= Key.D0 && key <= Key.D9)
        {
            ch = (char)('0' + (key - Key.D0));
            return true;
        }

        if (key >= Key.NumPad0 && key <= Key.NumPad9)
        {
            ch = (char)('0' + (key - Key.NumPad0));
            return true;
        }

        return false;
    }
}
