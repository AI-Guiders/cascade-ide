using System.Reflection;
using AIGuiders.Platform.Execution.CommandPlane.Binding;
using AIGuiders.Platform.Execution.CommandPlane.Binding.Sources;
using AIGuiders.Platform.IntermediateRepresentation.Binding;
using Passenger.Core;

namespace Passenger.App.Docking;

/// <summary>Loads merged <c>hotkeys.toml</c> via platform <see cref="TomlBindingFormatReader"/> and
/// <see cref="BindingCatalogIndex"/> (embedded baseline + bundled + user overlay).</summary>
internal static class HotkeyTomlLoader
{
    private const string EmbeddedResource = "Docking/hotkeys.toml";

    public static BindingCatalogIndex LoadMergedIndex()
    {
        BindingCatalogIndex index = BindingCatalogIndex.Empty;
        string embedded = ReadEmbedded(EmbeddedResource);
        index = MergeText(index, embedded);

        string bundled = Path.Combine(AppContext.BaseDirectory, "Hotkeys", "hotkeys.toml");
        string user = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CascadeIDE",
            "hotkeys.toml");

        foreach (string path in new[] { bundled, user })
        {
            if (File.Exists(path))
            {
                try
                {
                    index = MergeText(index, File.ReadAllText(path));
                }
                catch (IOException)
                {
                    // Ignore unreadable optional hotkey overlay.
                }
            }
        }

        return index;
    }

    public static Dictionary<string, string> LoadMergedDictionary()
    {
        BindingCatalogIndex index = LoadMergedIndex();
        Dictionary<string, string> merged = new(StringComparer.OrdinalIgnoreCase);
        foreach (BindingEntry entry in index.Entries)
        {
            merged[entry.Descriptor.BindingKey] = entry.Descriptor.GestureWire;
        }
        return merged;
    }

    private static BindingCatalogIndex MergeText(BindingCatalogIndex current, string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return current;
        }
        try
        {
            IReadOnlyList<BindingDescriptor> descriptors = TomlBindingFormatReader.Instance.Read(text);
            return current.Merge(BindingCatalogIndex.FromDescriptors(descriptors));
        }
        catch (InvalidOperationException)
        {
            return current;
        }
    }

    [VerbatimWords("Internal missing embedded resource diagnostic")]
    private static string ReadEmbedded(string resourceName)
    {
        Assembly assembly = typeof(HotkeyTomlLoader).Assembly;
        using Stream stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing embedded resource '{resourceName}'.");
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }
}
