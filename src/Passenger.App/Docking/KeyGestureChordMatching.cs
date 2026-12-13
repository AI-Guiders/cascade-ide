using Avalonia.Input;

namespace Passenger.App.Docking;

/// <summary>Matches <see cref="KeyGesture"/> against <see cref="KeyEventArgs"/> with modifier normalization
/// and QWERTY physical-key fallback for non-Latin keyboard layouts (ported from CascadeIDE).</summary>
public static class KeyGestureChordMatching
{
    private const KeyModifiers ChordModifierMask =
        KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Alt | KeyModifiers.Meta;

    public static KeyModifiers NormalizeChordModifiers(KeyModifiers m) => m & ChordModifierMask;

    /// <summary>Matches <see cref="KeyGesture"/> numpad key aliases.</summary>
    public static Key NormalizeNumPadAlias(Key key) => key switch
    {
        Key.Add => Key.OemPlus,
        Key.Subtract => Key.OemMinus,
        Key.Decimal => Key.OemPeriod,
        _ => key,
    };

    /// <summary>Strict <see cref="KeyGesture.Matches(KeyEventArgs)"/> first, then normalized modifiers +
    /// key/QWERTY physical-key fallback for non-Latin layouts.</summary>
    public static bool Matches(KeyGesture gesture, KeyEventArgs e)
    {
        if (gesture.Matches(e))
        {
            return true;
        }
        if (NormalizeChordModifiers(e.KeyModifiers) != NormalizeChordModifiers(gesture.KeyModifiers))
        {
            return false;
        }
        if (NormalizeNumPadAlias(e.Key) == NormalizeNumPadAlias(gesture.Key))
        {
            return true;
        }
        Key qwertyKey = e.PhysicalKey.ToQwertyKey();
        return qwertyKey != Key.None && NormalizeNumPadAlias(qwertyKey) == NormalizeNumPadAlias(gesture.Key);
    }
}
