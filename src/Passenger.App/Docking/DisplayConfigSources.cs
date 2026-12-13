using System.Reflection;
using AIGuiders.Platform.Combinations;
using AIGuiders.Platform.Combinations.Overlay;
using AIGuiders.Platform.Combinations.Sources;
using AIGuiders.Platform.Execution.Sources;
using AIGuiders.Platform.Notations.Presentation.Topology;
using Passenger.Core;
using TopologyGrammar = AIGuiders.Platform.Notations.Presentation.Topology.TopologyGrammar;

namespace Passenger.App.Docking;

/// <summary>TOML root slice containing only <c>[display*]</c> sections; unrelated tables are ignored by Tomlyn.</summary>
public sealed class CascadeDisplayDocument
{
    public CascadeDisplaySection? Display { get; set; }
}

/// <summary>Display host and screen settings (<c>[display]</c>).</summary>
public sealed class CascadeDisplaySection
{
    public bool? MaximizeHostsOnDedicatedScreens { get; set; }
    public bool? PreferRepoInstruments { get; set; }
    public Dictionary<string, string>? Instruments { get; set; }
    public CascadeDisplayScreensSection? Screens { get; set; }
    public CascadeDisplayPresentationSection? Presentation { get; set; }
    public CascadeDisplayHostSection? Pfd { get; set; }
    public CascadeDisplayHostSection? Mfd { get; set; }
    public CascadeDisplayHostSection? Pm { get; set; }
}

/// <summary>Screen topology wire and grammar section (<c>[display.screens]</c>).</summary>
public sealed class CascadeDisplayScreensSection
{
    public string? Topology { get; set; }
    public CascadeDisplayGrammarSection? Grammar { get; set; }
}

/// <summary>Custom presentation grammar tokens (<c>[display.screens.grammar]</c>).</summary>
public sealed class CascadeDisplayGrammarSection
{
    public string? Brackets { get; set; }
    public string? BetweenScreens { get; set; }
    public string? BetweenZones { get; set; }
    public string? Pfd { get; set; }
    public string? Forward { get; set; }
    public string? Mfd { get; set; }
}

/// <summary>Optional persisted position and size for a satellite display host (<c>[display.pfd|mfd|pm]</c>).</summary>
public sealed class CascadeDisplayHostSection
{
    public bool? OpenOnStartup { get; set; }
    public int? PixelX { get; set; }
    public int? PixelY { get; set; }
    public double? Width { get; set; }
    public double? Height { get; set; }
}

/// <summary>Presentation tier policy (<c>[display.presentation]</c>).</summary>
public sealed class CascadeDisplayPresentationSection
{
    public string? Tier { get; set; }
    public int? CockpitMinTotalWidthPx { get; set; }
    public int? CockpitMinAnchorWidthPx { get; set; }
    public string? CompactIntercomPlacement { get; set; }
    public int? CompactAuxiliaryPanelWidthPx { get; set; }
    public bool? UltrawideCockpitEnabled { get; set; }
    public bool? TierFirstRunCompleted { get; set; }
}

/// <summary>Loads CascadeIDE <c>[display*]</c> TOML layers (embedded defaults → user <c>settings.toml</c> →
/// repo <c>.cascade/workspace.toml</c>) via <see cref="SourceCombination"/> and <see cref="OverlayProfile"/>.</summary>
public static class DisplayConfigSources
{
    public const string DefaultsResourceName = "Docking/defaults-display.toml";

    private static readonly OverlayPolicy<CascadeDisplayDocument> MergePolicy =
        OverlayProfile.For<CascadeDisplayDocument>(
                "cascade-display",
                CombinationSemantics.FieldOverlay)
            .Rule(MergeNestedDisplay)
            .Build();

    [VerbatimWords("Internal missing embedded resource diagnostic")]
    public static ISource<CascadeDisplayDocument> EmbeddedDefaultsSource() =>
        SourceCatalog.From(() =>
        {
            Assembly assembly = typeof(DisplayConfigSources).Assembly;
            using Stream stream = assembly.GetManifestResourceStream(DefaultsResourceName)
                ?? throw new InvalidOperationException($"Missing embedded resource '{DefaultsResourceName}'.");
            using StreamReader reader = new(stream);
            return TomlFormatReader<CascadeDisplayDocument>.SnakeCase.Read(reader.ReadToEnd());
        }, "embedded:defaults-display");

    public static string? DefaultUserSettingsPath()
    {
        string? explicitPath = Environment.GetEnvironmentVariable("CASCADE_SETTINGS");
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return explicitPath;
        }
        if (PassengerApp.ShowsNoWindow)
        {
            return null;
        }
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrWhiteSpace(localAppData) ? null : Path.Combine(localAppData, "CascadeIDE", "settings.toml");
    }

    public static CascadeDisplayDocument Load(string? userSettingsPath = null, string? workspaceRoot = null)
    {
        List<ISource<CascadeDisplayDocument>> layers = [EmbeddedDefaultsSource()];
        string? resolvedUser = userSettingsPath ?? DefaultUserSettingsPath();
        if (!string.IsNullOrWhiteSpace(resolvedUser) && File.Exists(resolvedUser) && new FileInfo(resolvedUser).Length > 0)
        {
            layers.Add(FileSources.FromFile(resolvedUser, TomlFormatReader<CascadeDisplayDocument>.SnakeCase, "cascade:user-settings"));
        }
        if (!string.IsNullOrWhiteSpace(workspaceRoot))
        {
            string workspaceToml = Path.Combine(workspaceRoot, ".cascade", "workspace.toml");
            if (File.Exists(workspaceToml) && new FileInfo(workspaceToml).Length > 0)
            {
                layers.Add(FileSources.FromFile(workspaceToml, TomlFormatReader<CascadeDisplayDocument>.SnakeCase, "cascade:workspace"));
            }
        }
        ISource<CascadeDisplayDocument> combined = SourceCombination.Merge(layers, MergePolicy.Combinator, "cascade:display");
        return combined.Load();
    }

    public static TopologyGrammar ToGrammar(CascadeDisplayDocument? document)
    {
        CascadeDisplayGrammarSection? g = document?.Display?.Screens?.Grammar;
        return g is null
            ? TopologyGrammar.Default
            : TopologyGrammar.FromSettings(g.Brackets, g.BetweenScreens, g.BetweenZones, g.Pfd, g.Forward, g.Mfd);
    }

    public static string ResolveEffectiveWire(
        WorkspaceTopology mode,
        CascadeDisplayDocument? document,
        string? explicitWire = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitWire))
        {
            return explicitWire.Trim();
        }
        string? configured = document?.Display?.Screens?.Topology?.Trim();
        string? tier = document?.Display?.Presentation?.Tier?.Trim();
        if (mode == WorkspaceTopology.Cockpit)
        {
            if (string.IsNullOrWhiteSpace(configured) || IsSingleWire(configured, ToGrammar(document)))
            {
                return CockpitTopology.CockpitWire;
            }
            return configured;
        }
        if (string.Equals(tier, "cockpit", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }
        return !string.IsNullOrWhiteSpace(configured) && !IsSingleWire(configured, ToGrammar(document))
            ? configured
            : CockpitTopology.CompactWire;
    }

    private static bool IsSingleWire(string wire, TopologyGrammar grammar)
    {
        if (string.Equals(wire, CockpitTopology.CompactWire, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        DisplayGroupsParseResult parsed = TopologyNotation.ParseDisplayGroups(wire, grammar);
        return parsed.IsSuccess
            && parsed.Groups.Count == 1
            && parsed.Groups[0].Slots.Count == 1
            && parsed.Groups[0].Slots[0].Zone == AIGuiders.Platform.Modeling.Presentation.AttentionDisplayRole.Forward;
    }

    private static CascadeDisplayDocument MergeNestedDisplay(CascadeDisplayDocument baseline, CascadeDisplayDocument overlay)
    {
        CascadeDisplaySection? baseDisplay = baseline.Display;
        CascadeDisplaySection? overDisplay = overlay.Display;
        if (overDisplay is null)
        {
            return baseline;
        }
        if (baseDisplay is null)
        {
            return overlay;
        }
        return new CascadeDisplayDocument
        {
            Display = new CascadeDisplaySection
            {
                MaximizeHostsOnDedicatedScreens = overDisplay.MaximizeHostsOnDedicatedScreens ?? baseDisplay.MaximizeHostsOnDedicatedScreens,
                PreferRepoInstruments = overDisplay.PreferRepoInstruments ?? baseDisplay.PreferRepoInstruments,
                Instruments = MergeInstruments(baseDisplay.Instruments, overDisplay.Instruments),
                Screens = MergeScreens(baseDisplay.Screens, overDisplay.Screens),
                Presentation = MergePresentation(baseDisplay.Presentation, overDisplay.Presentation),
                Pfd = MergeHost(baseDisplay.Pfd, overDisplay.Pfd),
                Mfd = MergeHost(baseDisplay.Mfd, overDisplay.Mfd),
                Pm = MergeHost(baseDisplay.Pm, overDisplay.Pm),
            },
        };
    }

    private static Dictionary<string, string>? MergeInstruments(
        Dictionary<string, string>? baseline,
        Dictionary<string, string>? overlay)
    {
        if (baseline is null)
        {
            return overlay;
        }
        if (overlay is null)
        {
            return baseline;
        }
        Dictionary<string, string> merged = new(baseline, StringComparer.OrdinalIgnoreCase);
        foreach ((string key, string value) in overlay)
        {
            merged[key] = value;
        }
        return merged;
    }

    private static CascadeDisplayScreensSection? MergeScreens(
        CascadeDisplayScreensSection? baseline,
        CascadeDisplayScreensSection? overlay)
    {
        if (overlay is null)
        {
            return baseline;
        }
        if (baseline is null)
        {
            return overlay;
        }
        return new CascadeDisplayScreensSection
        {
            Topology = overlay.Topology ?? baseline.Topology,
            Grammar = MergeGrammar(baseline.Grammar, overlay.Grammar),
        };
    }

    private static CascadeDisplayGrammarSection? MergeGrammar(
        CascadeDisplayGrammarSection? baseline,
        CascadeDisplayGrammarSection? overlay) =>
        overlay is null ? baseline : baseline is null ? overlay : new CascadeDisplayGrammarSection
        {
            Brackets = overlay.Brackets ?? baseline.Brackets,
            BetweenScreens = overlay.BetweenScreens ?? baseline.BetweenScreens,
            BetweenZones = overlay.BetweenZones ?? baseline.BetweenZones,
            Pfd = overlay.Pfd ?? baseline.Pfd,
            Forward = overlay.Forward ?? baseline.Forward,
            Mfd = overlay.Mfd ?? baseline.Mfd,
        };

    private static CascadeDisplayPresentationSection? MergePresentation(
        CascadeDisplayPresentationSection? baseline,
        CascadeDisplayPresentationSection? overlay) =>
        overlay is null ? baseline : baseline is null ? overlay : new CascadeDisplayPresentationSection
        {
            Tier = overlay.Tier ?? baseline.Tier,
            CockpitMinTotalWidthPx = overlay.CockpitMinTotalWidthPx ?? baseline.CockpitMinTotalWidthPx,
            CockpitMinAnchorWidthPx = overlay.CockpitMinAnchorWidthPx ?? baseline.CockpitMinAnchorWidthPx,
            CompactIntercomPlacement = overlay.CompactIntercomPlacement ?? baseline.CompactIntercomPlacement,
            CompactAuxiliaryPanelWidthPx = overlay.CompactAuxiliaryPanelWidthPx ?? baseline.CompactAuxiliaryPanelWidthPx,
            UltrawideCockpitEnabled = overlay.UltrawideCockpitEnabled ?? baseline.UltrawideCockpitEnabled,
            TierFirstRunCompleted = overlay.TierFirstRunCompleted ?? baseline.TierFirstRunCompleted,
        };

    private static CascadeDisplayHostSection? MergeHost(
        CascadeDisplayHostSection? baseline,
        CascadeDisplayHostSection? overlay) =>
        overlay is null ? baseline : baseline is null ? overlay : new CascadeDisplayHostSection
        {
            OpenOnStartup = overlay.OpenOnStartup ?? baseline.OpenOnStartup,
            PixelX = overlay.PixelX ?? baseline.PixelX,
            PixelY = overlay.PixelY ?? baseline.PixelY,
            Width = overlay.Width ?? baseline.Width,
            Height = overlay.Height ?? baseline.Height,
        };
}
