using System.Globalization;
using AIGuiders.Platform.Execution.Presentation.Binding;
using AIGuiders.Platform.IntermediateRepresentation.Presentation;
using AIGuiders.Platform.Notations.Presentation.Topology;
using Avalonia;
using Avalonia.Platform;
using AttentionDisplayRole = AIGuiders.Platform.Modeling.Gdl.Presentation.AttentionDisplayRole;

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

/// <summary>Parses <c>(P)(F)(M)</c> via <see cref="TopologyNotation"/> and maps its logical hosts left-to-right across
/// available displays via <see cref="DisplayBindingProfileBuilder"/>.</summary>
public static class CockpitTopology
{
    public const string CockpitWire = "(P)(F)(M)";
    public const string CompactWire = "single";

    private const double MinPfdWidth = 260;
    private const double MaxPfdWidth = 420;
    private const double MinMfdWidth = 320;
    private const double MaxMfdWidth = 520;

    public static PresentationTopology ParseCockpit()
    {
        TopologyParseResult parsed = TopologyNotation.Parse(CockpitWire);
        if (!parsed.IsSuccess || parsed.Topology is null)
        {
            throw new InvalidOperationException(parsed.Error ?? $"Failed to parse topology wire '{CockpitWire}'.");
        }
        return parsed.Topology;
    }

    public static CockpitPlacement Resolve(IReadOnlyList<Screen> screens) =>
        Resolve([.. screens.Select(s => (s.WorkingArea, s.Scaling))]);

    public static CockpitPlacement Resolve(IReadOnlyList<(PixelRect WorkingArea, double Scaling)> screens)
    {
        PresentationTopology topology = ParseCockpit();
        List<(PixelRect WorkingArea, double Scaling)> ordered = screens.Count > 0
            ? [.. screens.OrderBy(s => s.WorkingArea.X).ThenBy(s => s.WorkingArea.Y)]
            : [(new PixelRect(0, 0, 1920, 1080), 1.0)];

        DisplayBindingProfile binding = BuildBinding(topology, ordered.Count);
        (CockpitFrame pfd, CockpitFrame forward, CockpitFrame mfd) = ordered.Count switch
        {
            >= 3 => PlaceThreeScreens(ordered[0], ordered[1], ordered[2]),
            2 => PlaceTwoScreens(ordered[0], ordered[1]),
            _ => PlaceSingleScreen(ordered[0]),
        };

        return new CockpitPlacement(topology, binding, pfd, forward, mfd);
    }

    private static DisplayBindingProfile BuildBinding(PresentationTopology topology, int screenCount)
    {
        List<Dictionary<string, object?>> rows = new(topology.Hosts.Count);
        foreach (LogicalDisplayHost host in topology.Hosts)
        {
            int screenIndex = screenCount switch
            {
                >= 3 => Math.Min(host.HostIndex, screenCount - 1),
                2 => host.Role == AttentionDisplayRole.Mfd ? 1 : 0,
                _ => 0,
            };
            rows.Add(new Dictionary<string, object?>
            {
                ["host_index"] = host.HostIndex,
                ["screen"] = screenIndex == 0 ? "primary" : string.Create(CultureInfo.InvariantCulture, $"index:{screenIndex}"),
            });
        }
        Dictionary<string, object?> table = new()
        {
            ["profile_id"] = "cascade-cockpit",
            ["bindings"] = rows,
        };
        DisplayBindingBuildResult result = DisplayBindingProfileBuilder.TryBuild(table);
        return result.IsSuccess && result.Profile is not null
            ? result.Profile
            : throw new InvalidOperationException(result.Error ?? "Failed to build cockpit display binding.");
    }

    private static (CockpitFrame Pfd, CockpitFrame Forward, CockpitFrame Mfd) PlaceThreeScreens(
        (PixelRect WorkingArea, double Scaling) left,
        (PixelRect WorkingArea, double Scaling) center,
        (PixelRect WorkingArea, double Scaling) right) =>
        (FullScreenFrame(left), FullScreenFrame(center), FullScreenFrame(right));

    private static (CockpitFrame Pfd, CockpitFrame Forward, CockpitFrame Mfd) PlaceTwoScreens(
        (PixelRect WorkingArea, double Scaling) first,
        (PixelRect WorkingArea, double Scaling) second)
    {
        double firstWidth = first.WorkingArea.Width / first.Scaling;
        if (firstWidth >= MainWindow.SmallestWidth + MinPfdWidth)
        {
            double pfdWidth = Math.Clamp(Math.Floor(firstWidth * 0.28), MinPfdWidth, MaxPfdWidth);
            double forwardWidth = firstWidth - pfdWidth;
            CockpitFrame pfd = SliceFrame(first, 0, pfdWidth);
            CockpitFrame forward = SliceFrame(first, pfdWidth, forwardWidth);
            return (pfd, forward, FullScreenFrame(second));
        }

        double secondWidth = second.WorkingArea.Width / second.Scaling;
        double splitPfd = Math.Floor(secondWidth * 0.45);
        return (SliceFrame(second, 0, splitPfd), FullScreenFrame(first), SliceFrame(second, splitPfd, secondWidth - splitPfd));
    }

    private static (CockpitFrame Pfd, CockpitFrame Forward, CockpitFrame Mfd) PlaceSingleScreen(
        (PixelRect WorkingArea, double Scaling) screen)
    {
        double areaWidth = screen.WorkingArea.Width / screen.Scaling;
        double pfdWidth = Math.Clamp(Math.Floor(areaWidth * 0.22), MinPfdWidth, MaxPfdWidth);
        double mfdWidth = Math.Clamp(Math.Floor(areaWidth * 0.28), MinMfdWidth, MaxMfdWidth);
        double forwardWidth = Math.Max(Math.Min(MainWindow.SmallestWidth, areaWidth), areaWidth - pfdWidth - mfdWidth);
        double forwardX = Math.Max(0, Math.Min(pfdWidth, areaWidth - forwardWidth));
        double mfdX = Math.Max(0, areaWidth - mfdWidth);
        return (SliceFrame(screen, 0, pfdWidth), SliceFrame(screen, forwardX, forwardWidth), SliceFrame(screen, mfdX, mfdWidth));
    }

    private static CockpitFrame FullScreenFrame((PixelRect WorkingArea, double Scaling) screen) =>
        new(screen.WorkingArea.Position, new Size(screen.WorkingArea.Width / screen.Scaling, screen.WorkingArea.Height / screen.Scaling),
            screen.WorkingArea, screen.Scaling);

    private static CockpitFrame SliceFrame((PixelRect WorkingArea, double Scaling) screen, double xOffsetDip, double widthDip)
    {
        double heightDip = screen.WorkingArea.Height / screen.Scaling;
        int xPx = screen.WorkingArea.X + (int)Math.Round(xOffsetDip * screen.Scaling);
        return new CockpitFrame(new PixelPoint(xPx, screen.WorkingArea.Y), new Size(widthDip, heightDip), screen.WorkingArea, screen.Scaling);
    }
}
