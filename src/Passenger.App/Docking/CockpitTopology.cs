using System.Globalization;
using AIGuiders.Platform.Execution.Presentation.Binding;
using AIGuiders.Platform.Execution.Sources;
using AIGuiders.Platform.IntermediateRepresentation.Presentation;
using AIGuiders.Platform.Notations.Presentation.Topology;
using Avalonia;
using Avalonia.Platform;
using AttentionDisplayRole = AIGuiders.Platform.Modeling.Gdl.Presentation.AttentionDisplayRole;
using PhysicalScreenSelectorKind = AIGuiders.Platform.Modeling.Gdl.Presentation.PhysicalScreenSelectorKind;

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
/// <see cref="DisplayBindingSources"/>, and resolves screen frames from the binding profile.</summary>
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

    public static ISource<DisplayBindingProfile> DefaultBindingSource(int screenCount)
    {
        int pfdScreen = 0;
        int forwardScreen = screenCount >= 3 ? 1 : 0;
        int mfdScreen = screenCount switch
        {
            >= 3 => 2,
            2 => 1,
            _ => 0,
        };
        string json = string.Create(
            CultureInfo.InvariantCulture,
            $$"""
            {
              "profileId": "cascade-cockpit",
              "bindings": [
                { "hostIndex": 0, "screen": "index:{{pfdScreen}}" },
                { "hostIndex": 1, "screen": "index:{{forwardScreen}}" },
                { "hostIndex": 2, "screen": "index:{{mfdScreen}}" }
              ]
            }
            """);
        return DisplayBindingSources.ProfileFromJson(json, "cockpit:default");
    }

    public static CockpitPlacement Resolve(
        IReadOnlyList<Screen> screens,
        ISource<DisplayBindingProfile>? bindingSource = null) =>
        Resolve([.. screens.Select(s => (s.WorkingArea, s.Scaling, s.DisplayName))], bindingSource);

    public static CockpitPlacement Resolve(
        IReadOnlyList<(PixelRect WorkingArea, double Scaling)> screens,
        ISource<DisplayBindingProfile>? bindingSource = null) =>
        Resolve([.. screens.Select(s => (s.WorkingArea, s.Scaling, (string?)null))], bindingSource);

    public static CockpitPlacement Resolve(
        IReadOnlyList<(PixelRect WorkingArea, double Scaling, string? DeviceName)> screens,
        ISource<DisplayBindingProfile>? bindingSource = null)
    {
        PresentationTopology topology = ParseCockpit();
        List<(PixelRect WorkingArea, double Scaling, string? DeviceName)> ordered = screens.Count > 0
            ? [.. screens.OrderBy(s => s.WorkingArea.X).ThenBy(s => s.WorkingArea.Y)]
            : [(new PixelRect(0, 0, 1920, 1080), 1.0, null)];

        DisplayBindingProfile binding = (bindingSource ?? DefaultBindingSource(ordered.Count)).Load();
        Dictionary<int, (int ScreenIndex, PhysicalScreenSelector Selector)> assigned = [];

        foreach (LogicalDisplayHost host in topology.Hosts)
        {
            DisplayHostBinding? entry = binding.Bindings.FirstOrDefault(b => b.HostIndex == host.HostIndex);
            PhysicalScreenSelector selector = entry?.Screen ?? PhysicalScreenSelector.ByIndex(Math.Min(host.HostIndex, ordered.Count - 1));
            int screenIndex = ResolveScreenIndex(selector, ordered);
            assigned[host.HostIndex] = (screenIndex, selector);
        }

        Dictionary<int, CockpitFrame> resolvedFrames = [];

        // Explicit ultrawide regions are materialized directly on the primary/selected screen.
        foreach (LogicalDisplayHost host in topology.Hosts)
        {
            (int screenIndex, PhysicalScreenSelector selector) = assigned[host.HostIndex];
            if (selector.Kind == PhysicalScreenSelectorKind.UltrawideRegion)
            {
                resolvedFrames[host.HostIndex] = RegionFrame(ordered[screenIndex], selector);
            }
        }

        // Hosts sharing a screen without explicit regions partition that screen's working area cleanly.
        IEnumerable<IGrouping<int, LogicalDisplayHost>> byScreen = topology.Hosts
            .Where(h => !resolvedFrames.ContainsKey(h.HostIndex))
            .GroupBy(h => assigned[h.HostIndex].ScreenIndex);

        foreach (IGrouping<int, LogicalDisplayHost> group in byScreen)
        {
            (PixelRect WorkingArea, double Scaling, string? DeviceName) screen = ordered[group.Key];
            List<LogicalDisplayHost> sharing = [.. group.OrderBy(h => h.HostIndex)];
            PlaceOnScreen(screen, sharing, resolvedFrames);
        }

        return new CockpitPlacement(
            topology,
            binding,
            resolvedFrames[0],
            resolvedFrames[1],
            resolvedFrames[2]);
    }

    private static int ResolveScreenIndex(
        PhysicalScreenSelector selector,
        IReadOnlyList<(PixelRect WorkingArea, double Scaling, string? DeviceName)> ordered) => selector.Kind switch
    {
        PhysicalScreenSelectorKind.Index when selector.ScreenIndex is int index => Math.Clamp(index, 0, ordered.Count - 1),
        PhysicalScreenSelectorKind.DeviceName when !string.IsNullOrWhiteSpace(selector.DeviceName) =>
            FindDeviceIndex(ordered, selector.DeviceName!),
        _ => 0,
    };

    private static int FindDeviceIndex(
        IReadOnlyList<(PixelRect WorkingArea, double Scaling, string? DeviceName)> ordered,
        string deviceName)
    {
        for (int i = 0; i < ordered.Count; i++)
        {
            if (string.Equals(ordered[i].DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return 0;
    }

    private static void PlaceOnScreen(
        (PixelRect WorkingArea, double Scaling, string? DeviceName) screen,
        IReadOnlyList<LogicalDisplayHost> hosts,
        Dictionary<int, CockpitFrame> output)
    {
        if (hosts.Count == 1)
        {
            output[hosts[0].HostIndex] = FullScreenFrame(screen);
            return;
        }

        double areaWidth = screen.WorkingArea.Width / screen.Scaling;
        if (hosts.Count == 2)
        {
            bool hasPfd = hosts.Any(h => h.Role == AttentionDisplayRole.Pfd);
            bool hasForward = hosts.Any(h => h.Role == AttentionDisplayRole.Forward);
            if (hasPfd && hasForward)
            {
                double pfdWidth = Math.Clamp(Math.Floor(areaWidth * 0.28), MinPfdWidth, MaxPfdWidth);
                LogicalDisplayHost pfd = hosts.First(h => h.Role == AttentionDisplayRole.Pfd);
                LogicalDisplayHost forward = hosts.First(h => h.Role == AttentionDisplayRole.Forward);
                if (areaWidth >= MainWindow.SmallestWidth + MinPfdWidth)
                {
                    output[pfd.HostIndex] = SliceFrame(screen, 0, pfdWidth);
                    output[forward.HostIndex] = SliceFrame(screen, pfdWidth, areaWidth - pfdWidth);
                }
                else
                {
                    output[pfd.HostIndex] = SliceFrame(screen, 0, pfdWidth);
                    output[forward.HostIndex] = FullScreenFrame(screen);
                }
                return;
            }

            double firstWidth = Math.Floor(areaWidth * 0.45);
            output[hosts[0].HostIndex] = SliceFrame(screen, 0, firstWidth);
            output[hosts[1].HostIndex] = SliceFrame(screen, firstWidth, areaWidth - firstWidth);
            return;
        }

        double pWidth = Math.Clamp(Math.Floor(areaWidth * 0.22), MinPfdWidth, MaxPfdWidth);
        double mWidth = Math.Clamp(Math.Floor(areaWidth * 0.28), MinMfdWidth, MaxMfdWidth);
        double fWidth = Math.Max(Math.Min(MainWindow.SmallestWidth, areaWidth), areaWidth - pWidth - mWidth);
        double fX = Math.Max(0, Math.Min(pWidth, areaWidth - fWidth));
        double mX = Math.Max(0, areaWidth - mWidth);

        foreach (LogicalDisplayHost host in hosts)
        {
            output[host.HostIndex] = host.Role switch
            {
                AttentionDisplayRole.Pfd => SliceFrame(screen, 0, pWidth),
                AttentionDisplayRole.Forward => SliceFrame(screen, fX, fWidth),
                _ => SliceFrame(screen, mX, mWidth),
            };
        }
    }

    private static CockpitFrame FullScreenFrame((PixelRect WorkingArea, double Scaling, string? DeviceName) screen) =>
        new(screen.WorkingArea.Position, new Size(screen.WorkingArea.Width / screen.Scaling, screen.WorkingArea.Height / screen.Scaling),
            screen.WorkingArea, screen.Scaling);

    private static CockpitFrame SliceFrame((PixelRect WorkingArea, double Scaling, string? DeviceName) screen, double xOffsetDip, double widthDip)
    {
        double heightDip = screen.WorkingArea.Height / screen.Scaling;
        int xPx = screen.WorkingArea.X + (int)Math.Round(xOffsetDip * screen.Scaling);
        return new CockpitFrame(new PixelPoint(xPx, screen.WorkingArea.Y), new Size(widthDip, heightDip), screen.WorkingArea, screen.Scaling);
    }

    private static CockpitFrame RegionFrame(
        (PixelRect WorkingArea, double Scaling, string? DeviceName) screen,
        PhysicalScreenSelector selector)
    {
        double areaWidth = screen.WorkingArea.Width / screen.Scaling;
        double areaHeight = screen.WorkingArea.Height / screen.Scaling;
        double left = Math.Clamp(selector.RegionLeft ?? 0, 0, 1) * areaWidth;
        double top = Math.Clamp(selector.RegionTop ?? 0, 0, 1) * areaHeight;
        double width = Math.Clamp(selector.RegionWidth ?? 1, 0.1, 1) * areaWidth;
        double height = Math.Clamp(selector.RegionHeight ?? 1, 0.1, 1) * areaHeight;
        int xPx = screen.WorkingArea.X + (int)Math.Round(left * screen.Scaling);
        int yPx = screen.WorkingArea.Y + (int)Math.Round(top * screen.Scaling);
        return new CockpitFrame(new PixelPoint(xPx, yPx), new Size(width, height), screen.WorkingArea, screen.Scaling);
    }
}
