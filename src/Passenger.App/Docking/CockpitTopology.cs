using AIGuiders.Platform.Execution.Presentation.Binding;
using AIGuiders.Platform.Execution.Sources;
using AIGuiders.Platform.IntermediateRepresentation.Presentation;
using AIGuiders.Platform.Notations.Presentation.Topology;
using Avalonia;
using Avalonia.Platform;
using PlatformWindowFit = AIGuiders.Platform.Execution.Presentation.Binding.WindowFit;

namespace Passenger.App.Docking;

/// <summary>Target bounds for one logical host of <c>(P)(F)(M)</c> on an OS screen.</summary>
public readonly record struct CockpitFrame(PixelPoint Position, Size Size, PixelRect WorkingArea, double Scaling);

/// <summary>Resolved 3-window <c>(P)(F)(M)</c> topology and screen bindings for <see cref="CockpitHostWindow"/> and
/// <see cref="MainWindow"/>.</summary>
public sealed record CockpitPlacement(
    PresentationTopology Topology,
    DisplayBindingProfile Binding,
    CockpitFrame Pfd,
    CockpitFrame Forward,
    CockpitFrame Mfd);

/// <summary>Parses <c>(P)(F)(M)</c> via <see cref="TopologyNotation"/>, loads <see cref="DisplayBindingProfile"/> via
/// <see cref="DisplayBindingSources"/>, and resolves screen frames via <see cref="DisplayPlacementResolver"/>.</summary>
public static class CockpitTopology
{
    public const string CockpitWire = "(P)(F)(M)";
    public const string CompactWire = "single";

    public static PresentationTopology ParseCockpit()
    {
        TopologyParseResult parsed = TopologyNotation.Parse(CockpitWire);
        if (!parsed.IsSuccess || parsed.Topology is null)
        {
            throw new InvalidOperationException(parsed.Error ?? $"Failed to parse topology wire '{CockpitWire}'.");
        }
        return parsed.Topology;
    }

    public static ISource<DisplayBindingProfile> DefaultBindingSource(int screenCount)
    {
        PresentationTopology topology = ParseCockpit();
        List<DisplayScreenInfo> dummyScreens = [.. Enumerable.Range(0, Math.Max(1, screenCount))
            .Select(i => new DisplayScreenInfo(new PlatformWindowFit.Box(i * 1920, 0, 1920, 1080), 1.0, IsPrimary: i == 0))];
        DisplayBindingProfile profile = DisplayPlacementResolver.CreateDefaultBinding(topology, dummyScreens);
        return SourceCatalog.From(() => profile, "cockpit:default");
    }

    public static CockpitPlacement Resolve(
        IReadOnlyList<Screen> screens,
        ISource<DisplayBindingProfile>? bindingSource = null,
        int? preferredForwardScreenIndex = null) =>
        Resolve(IdeWindow.ToDisplayScreens(screens), bindingSource, preferredForwardScreenIndex);

    public static CockpitPlacement Resolve(
        IReadOnlyList<(PixelRect WorkingArea, double Scaling)> screens,
        ISource<DisplayBindingProfile>? bindingSource = null,
        int? preferredForwardScreenIndex = null) =>
        Resolve([.. screens.Select((s, i) => new DisplayScreenInfo(ToBox(s.WorkingArea), s.Scaling, IsPrimary: i == 0))],
            bindingSource, preferredForwardScreenIndex);

    public static CockpitPlacement Resolve(
        IReadOnlyList<(PixelRect WorkingArea, double Scaling, string? DeviceName)> screens,
        ISource<DisplayBindingProfile>? bindingSource = null,
        int? preferredForwardScreenIndex = null) =>
        Resolve([.. screens.Select((s, i) => new DisplayScreenInfo(ToBox(s.WorkingArea), s.Scaling, IsPrimary: i == 0, s.DeviceName))],
            bindingSource, preferredForwardScreenIndex);

    public static CockpitPlacement Resolve(
        IReadOnlyList<DisplayScreenInfo> screens,
        ISource<DisplayBindingProfile>? bindingSource = null,
        int? preferredForwardScreenIndex = null)
    {
        PresentationTopology topology = ParseCockpit();
        DisplayBindingProfile? binding = bindingSource?.Load();
        DisplayPlacementOptions options = new()
        {
            MinForwardWidthDip = MainWindow.SmallestWidth,
            PreferredForwardScreenIndex = preferredForwardScreenIndex,
        };
        DisplayPlacementPlan plan = DisplayPlacementResolver.Resolve(topology, screens, binding, options);
        return new CockpitPlacement(
            topology,
            plan.Binding,
            ToCockpitFrame(plan.Frames[0]),
            ToCockpitFrame(plan.Frames[1]),
            ToCockpitFrame(plan.Frames[2]));
    }

    private static PlatformWindowFit.Box ToBox(PixelRect rect) => new(rect.X, rect.Y, rect.Width, rect.Height);

    private static CockpitFrame ToCockpitFrame(DisplayHostFrame frame) =>
        new(new PixelPoint(frame.Fitted.X, frame.Fitted.Y),
            new Size(frame.Fitted.Width, frame.Fitted.Height),
            new PixelRect(frame.WorkingArea.X, frame.WorkingArea.Y, frame.WorkingArea.Width, frame.WorkingArea.Height),
            frame.Scaling);
}
