using Avalonia.Input;

namespace Passenger.App.Docking;

/// <summary>Resolves root gestures (<c>cascade_chord</c>, <c>toggle_command_palette</c>) from merged
/// <c>hotkeys.toml</c> via <see cref="KeyGesture.Parse"/> (ported from CascadeIDE).</summary>
public static class CascadeChordHotkey
{
    public const string TomlKey = "cascade_chord";
    public const string PaletteTomlKey = "toggle_command_palette";
    private static readonly KeyGesture DefaultRootGesture = new(Key.K, KeyModifiers.Control);
    private static readonly KeyGesture DefaultPaletteGesture = new(Key.Q, KeyModifiers.Control);

    public static KeyGesture ResolveRootGesture(IReadOnlyDictionary<string, string> mergedMap) =>
        ResolveGesture(mergedMap, TomlKey, DefaultRootGesture);

    public static KeyGesture ResolvePaletteGesture(IReadOnlyDictionary<string, string> mergedMap) =>
        ResolveGesture(mergedMap, PaletteTomlKey, DefaultPaletteGesture);

    public static bool RootGestureMatches(KeyGesture resolved, KeyEventArgs e) =>
        KeyGestureChordMatching.Matches(resolved, e);

    public static bool MatchesPhysicalKeyFallback(KeyGesture resolved, PhysicalKey physicalKey, KeyModifiers modifiers)
    {
        if (KeyGestureChordMatching.NormalizeChordModifiers(modifiers) !=
            KeyGestureChordMatching.NormalizeChordModifiers(resolved.KeyModifiers))
        {
            return false;
        }
        return physicalKey == PhysicalKey.K && resolved.Key == Key.K;
    }

    private static KeyGesture ResolveGesture(
        IReadOnlyDictionary<string, string> mergedMap,
        string key,
        KeyGesture fallback)
    {
        if (!mergedMap.TryGetValue(key, out string? configured) || string.IsNullOrWhiteSpace(configured))
        {
            return fallback;
        }
        try
        {
            return KeyGesture.Parse(configured.Trim());
        }
        catch (FormatException)
        {
            return fallback;
        }
        catch (ArgumentException)
        {
            return fallback;
        }
    }
}
