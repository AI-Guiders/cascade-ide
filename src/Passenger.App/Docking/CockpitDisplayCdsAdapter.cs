using AIGuiders.Platform.IntermediateRepresentation.Presentation;
using AIGuiders.Platform.Modeling.Cockpit.Cds;
using AIGuiders.Platform.Notations.Presentation.Topology;
using Microsoft.FSharp.Collections;
using AttentionDisplayRole = AIGuiders.Platform.Modeling.Presentation.AttentionDisplayRole;
using PresentationTopology = AIGuiders.Platform.IntermediateRepresentation.Presentation.PresentationTopology;

namespace Passenger.App.Docking;

/// <summary>CDS display &amp; attention-routing adapter over <see cref="DisplayCds"/> for <see cref="DockHost"/>:
/// builds <see cref="DisplayInventory"/> from the active <see cref="PresentationTopology"/> + TOML instrument overrides
/// and routes <see cref="ToolWindow"/> attention through <see cref="DisplayCds.routeAttention"/>.</summary>
public static class CockpitDisplayCdsAdapter
{
    public static AttentionDisplayRole SelectDisplayRole(ToolWindow window, CascadeDisplayDocument? config)
    {
        if (config?.Display?.Instruments is { Count: > 0 } overrides
            && overrides.TryGetValue(window.Id, out string? configuredRole)
            && TryParseRole(configuredRole, out AttentionDisplayRole parsed))
        {
            return parsed;
        }
        return RoleOf(window.Anchor);
    }

    public static DisplayInventory BuildInventory(
        string? wire,
        TopologyGrammar? grammar,
        IReadOnlyList<ToolWindow> windows) =>
        BuildInventory(wire, grammar, windows, config: null, activeTools: null);

    public static DisplayInventory BuildInventory(
        string? wire,
        TopologyGrammar? grammar,
        IReadOnlyList<ToolWindow> windows,
        CascadeDisplayDocument? config,
        IReadOnlyDictionary<(int HostIndex, AttentionDisplayRole Role), ToolWindow?>? activeTools)
    {
        PresentationTopology topology = CockpitTopology.Parse(wire, grammar).Topology;
        List<InstrumentDescriptor> catalog = new(windows.Count);
        Dictionary<AttentionDisplayRole, List<string>> byRole = [];

        foreach (ToolWindow window in windows)
        {
            AttentionDisplayRole role = SelectDisplayRole(window, config);
            catalog.Add(new InstrumentDescriptor(
                window.Id,
                window.Title.English,
                role,
                AttentionDisplayRole.Mfd,
                InstrumentProjectionKind.Face,
                SurfaceIdOf(role)));

            if (!byRole.TryGetValue(role, out List<string>? list))
            {
                list = [];
                byRole[role] = list;
            }
            list.Add(window.Id);
        }

        List<DisplaySurface> surfaces = [];
        foreach ((AttentionDisplayRole role, List<string> ids) in byRole)
        {
            string? active = FindActiveInstrument(role, windows, activeTools);
            surfaces.Add(new DisplaySurface(
                SurfaceIdOf(role),
                role,
                HostIdOf(topology, role),
                ListModule.OfSeq(ids),
                active));
        }

        DisplayRoutingPolicy policy = new(
            ListModule.OfSeq([AttentionDisplayRole.Forward, AttentionDisplayRole.Mfd, AttentionDisplayRole.Pfd]),
            AttentionDisplayRole.Forward,
            "surface:forward");

        return DisplayCds.inventoryFromTopology(
            topology.ToModel(),
            ListModule.OfSeq(surfaces),
            ListModule.OfSeq(catalog),
            policy);
    }

    public static DisplayAttentionDecision RouteAttention(
        DisplayInventory inventory,
        ToolWindow window,
        CascadeDisplayDocument? config,
        bool showFace)
    {
        AttentionDisplayRole role = SelectDisplayRole(window, config);
        DisplayAttentionRequest request = new(
            window.Id,
            role,
            SurfaceIdOf(role),
            showFace);
        return DisplayCds.routeAttention(inventory, request);
    }

    private static string? FindActiveInstrument(
        AttentionDisplayRole role,
        IReadOnlyList<ToolWindow> windows,
        IReadOnlyDictionary<(int HostIndex, AttentionDisplayRole Role), ToolWindow?>? activeTools)
    {
        if (activeTools is not null)
        {
            foreach (((int _, AttentionDisplayRole slotRole), ToolWindow? active) in activeTools)
            {
                if (slotRole == role && active is not null)
                {
                    return active.Id;
                }
            }
        }
        return windows.FirstOrDefault(w => RoleOf(w.Anchor) == role && w.IsShown)?.Id;
    }

    private static bool TryParseRole(string? raw, out AttentionDisplayRole role)
    {
        switch (raw?.Trim().ToLowerInvariant())
        {
            case "pfd" or "p":
                role = AttentionDisplayRole.Pfd;
                return true;
            case "forward" or "fwd" or "f":
                role = AttentionDisplayRole.Forward;
                return true;
            case "mfd" or "m":
                role = AttentionDisplayRole.Mfd;
                return true;
            default:
                role = AttentionDisplayRole.Unknown;
                return false;
        }
    }

    private static AttentionDisplayRole RoleOf(ToolAnchor anchor) => anchor switch
    {
        ToolAnchor.LeftTop or ToolAnchor.LeftBottom => AttentionDisplayRole.Pfd,
        _ => AttentionDisplayRole.Mfd,
    };

    private static string SurfaceIdOf(AttentionDisplayRole role) => role switch
    {
        AttentionDisplayRole.Pfd => "surface:pfd",
        AttentionDisplayRole.Forward => "surface:forward",
        _ => "surface:mfd",
    };

    private static string HostIdOf(PresentationTopology topology, AttentionDisplayRole role)
    {
        foreach (AIGuiders.Platform.IntermediateRepresentation.Presentation.LogicalDisplayHost host in topology.Hosts)
        {
            if (host.Role == role)
            {
                return host.HostId;
            }
        }
        return topology.Hosts.Count > 0 ? topology.Hosts[0].HostId : "single";
    }
}
