using AIGuiders.Platform.Execution.Presentation.Binding;
using AIGuiders.Platform.Execution.Sources;
using AIGuiders.Platform.IntermediateRepresentation.Presentation;
using AIGuiders.Platform.Notations.Presentation.Topology;
using Avalonia;
using Avalonia.Platform;
using AttentionDisplayRole = AIGuiders.Platform.Modeling.Presentation.AttentionDisplayRole;
using PlatformWindowFit = AIGuiders.Platform.Execution.Presentation.Binding.WindowFit;

namespace Passenger.App.Docking;

/// <summary>Target bounds for one logical display host on an OS screen.</summary>
public readonly record struct CockpitFrame(PixelPoint Position, Size Size, PixelRect WorkingArea, double Scaling);

/// <summary>One resolved display host window paired with its parsed <see cref="PresentationDisplayGroup"/> and screen frame.</summary>
public sealed record CockpitHostPlacement(
    int HostIndex,
    PresentationDisplayGroup Group,
    CockpitFrame Frame)
{
    public bool Contains(AttentionDisplayRole role) => Group.Slots.Any(slot => slot.Zone == role);
}

/// <summary>Resolved topology groups, screen bindings, and frames for any grammar wire.</summary>
public sealed record CockpitPlacement(
    PresentationTopology Topology,
    IReadOnlyList<PresentationDisplayGroup> Groups,
    DisplayBindingProfile Binding,
    IReadOnlyList<CockpitHostPlacement> Hosts,
    int ForwardHostIndex)
{
    public CockpitFrame Pfd => FindRole(AttentionDisplayRole.Pfd);

    public CockpitFrame Forward => FindRole(AttentionDisplayRole.Forward);

    public CockpitFrame Mfd => FindRole(AttentionDisplayRole.Mfd);

    private CockpitFrame FindRole(AttentionDisplayRole role)
    {
        foreach (CockpitHostPlacement host in Hosts)
        {
            if (host.Contains(role))
            {
                return host.Frame;
            }
        }
        return Hosts[0].Frame;
    }
}

/// <summary>Parses topology wires via <see cref="TopologyNotation"/>, loads <see cref="DisplayBindingProfile"/> via
/// <see cref="DisplayBindingSources"/>, and resolves screen frames via <see cref="DisplayPlacementResolver"/>.</summary>
public static class CockpitTopology
{
    public const string CockpitWire = "(P)(F)(M)";
    public const string CompactWire = "single";

    public static PresentationTopology ParseCockpit() => Parse(CockpitWire).Topology;

    public static (PresentationTopology Topology, IReadOnlyList<PresentationDisplayGroup> Groups) Parse(
        string? wire,
        TopologyGrammar? grammar = null)
    {
        string effectiveWire = string.IsNullOrWhiteSpace(wire) ? CompactWire : wire.Trim();
        TopologyGrammar effectiveGrammar = grammar ?? TopologyGrammar.Default;
        TopologyParseResult parsed = TopologyNotation.Parse(effectiveWire, effectiveGrammar);
        if (!parsed.IsSuccess || parsed.Topology is null)
        {
            throw new InvalidOperationException(parsed.Error ?? $"Failed to parse topology wire '{effectiveWire}'.");
        }
        DisplayGroupsParseResult groupResult = TopologyNotation.ParseDisplayGroups(effectiveWire, effectiveGrammar);
        if (!groupResult.IsSuccess || groupResult.Groups.Count == 0)
        {
            throw new InvalidOperationException(groupResult.Error ?? $"Failed to parse display groups '{effectiveWire}'.");
        }
        return (parsed.Topology, groupResult.Groups);
    }

    public static ISource<DisplayBindingProfile> DefaultBindingSource(int screenCount, string? wire = null, TopologyGrammar? grammar = null)
    {
        PresentationTopology topology = Parse(string.IsNullOrWhiteSpace(wire) ? CockpitWire : wire, grammar).Topology;
        List<DisplayScreenInfo> dummyScreens = [.. Enumerable.Range(0, Math.Max(1, screenCount))
            .Select(i => new DisplayScreenInfo(new PlatformWindowFit.Box(i * 1920, 0, 1920, 1080), 1.0, IsPrimary: i == 0))];
        DisplayBindingProfile profile = DisplayPlacementResolver.CreateDefaultBinding(topology, dummyScreens);
        return SourceCatalog.From(() => profile, "cockpit:default");
    }

    public static CockpitPlacement Resolve(
        IReadOnlyList<Screen> screens,
        ISource<DisplayBindingProfile>? bindingSource = null,
        int? preferredForwardScreenIndex = null) =>
        Resolve(CockpitWire, IdeWindow.ToDisplayScreens(screens), null, bindingSource, preferredForwardScreenIndex);

    public static CockpitPlacement Resolve(
        string wire,
        IReadOnlyList<Screen> screens,
        TopologyGrammar? grammar = null,
        ISource<DisplayBindingProfile>? bindingSource = null,
        int? preferredForwardScreenIndex = null) =>
        Resolve(wire, IdeWindow.ToDisplayScreens(screens), grammar, bindingSource, preferredForwardScreenIndex);

    public static CockpitPlacement Resolve(
        IReadOnlyList<(PixelRect WorkingArea, double Scaling)> screens,
        ISource<DisplayBindingProfile>? bindingSource = null,
        int? preferredForwardScreenIndex = null) =>
        Resolve(
            CockpitWire,
            [.. screens.Select((s, i) => new DisplayScreenInfo(ToBox(s.WorkingArea), s.Scaling, IsPrimary: i == 0))],
            null,
            bindingSource,
            preferredForwardScreenIndex);

    public static CockpitPlacement Resolve(
        string wire,
        IReadOnlyList<(PixelRect WorkingArea, double Scaling)> screens,
        TopologyGrammar? grammar = null,
        ISource<DisplayBindingProfile>? bindingSource = null,
        int? preferredForwardScreenIndex = null) =>
        Resolve(
            wire,
            [.. screens.Select((s, i) => new DisplayScreenInfo(ToBox(s.WorkingArea), s.Scaling, IsPrimary: i == 0))],
            grammar,
            bindingSource,
            preferredForwardScreenIndex);

    public static CockpitPlacement Resolve(
        IReadOnlyList<(PixelRect WorkingArea, double Scaling, string? DeviceName)> screens,
        ISource<DisplayBindingProfile>? bindingSource = null,
        int? preferredForwardScreenIndex = null) =>
        Resolve(
            CockpitWire,
            [.. screens.Select((s, i) => new DisplayScreenInfo(ToBox(s.WorkingArea), s.Scaling, IsPrimary: i == 0, s.DeviceName))],
            null,
            bindingSource,
            preferredForwardScreenIndex);

    public static CockpitPlacement Resolve(
        IReadOnlyList<DisplayScreenInfo> screens,
        ISource<DisplayBindingProfile>? bindingSource = null,
        int? preferredForwardScreenIndex = null) =>
        Resolve(CockpitWire, screens, null, bindingSource, preferredForwardScreenIndex);

    public static CockpitPlacement Resolve(
        string wire,
        IReadOnlyList<DisplayScreenInfo> screens,
        TopologyGrammar? grammar = null,
        ISource<DisplayBindingProfile>? bindingSource = null,
        int? preferredForwardScreenIndex = null)
    {
        (PresentationTopology topology, IReadOnlyList<PresentationDisplayGroup> groups) = Parse(wire, grammar);
        DisplayBindingProfile? binding = bindingSource?.Load();
        DisplayPlacementOptions options = new()
        {
            MinForwardWidthDip = MainWindow.SmallestWidth,
            PreferredForwardScreenIndex = preferredForwardScreenIndex,
        };
        DisplayPlacementPlan plan = DisplayPlacementResolver.Resolve(topology, screens, binding, options);
        List<CockpitHostPlacement> hosts = new(groups.Count);
        int forwardIndex = -1;
        for (int i = 0; i < groups.Count; i++)
        {
            CockpitFrame frame = ToCockpitFrame(plan.Frames[i]);
            CockpitHostPlacement host = new(i, groups[i], frame);
            hosts.Add(host);
            if (forwardIndex < 0 && host.Contains(AttentionDisplayRole.Forward))
            {
                forwardIndex = i;
            }
        }
        return new CockpitPlacement(topology, groups, plan.Binding, hosts, forwardIndex);
    }

    private static PlatformWindowFit.Box ToBox(PixelRect rect) => new(rect.X, rect.Y, rect.Width, rect.Height);

    private static CockpitFrame ToCockpitFrame(DisplayHostFrame frame) =>
        new(new PixelPoint(frame.Fitted.X, frame.Fitted.Y),
            new Size(frame.Fitted.Width, frame.Fitted.Height),
            new PixelRect(frame.WorkingArea.X, frame.WorkingArea.Y, frame.WorkingArea.Width, frame.WorkingArea.Height),
            frame.Scaling);
}
