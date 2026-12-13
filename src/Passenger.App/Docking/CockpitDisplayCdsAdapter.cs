using AIGuiders.Platform.IntermediateRepresentation.Presentation;
using AIGuiders.Platform.Modeling.Cockpit.Cds;
using AIGuiders.Platform.Notations.Presentation.Topology;
using Microsoft.FSharp.Collections;
using AttentionDisplayRole = AIGuiders.Platform.Modeling.Presentation.AttentionDisplayRole;
using PresentationTopology = AIGuiders.Platform.IntermediateRepresentation.Presentation.PresentationTopology;

namespace Passenger.App.Docking;

/// <summary>CDS display &amp; attention-routing adapter over <see cref="DisplayCds"/> for <see cref="DockHost"/>:
/// builds <see cref="DisplayInventory"/> from the active <see cref="PresentationTopology"/> and routes
/// <see cref="ToolWindow"/> attention through <see cref="DisplayCds.routeAttention"/>.</summary>
public static class CockpitDisplayCdsAdapter
{
    public static DisplayInventory BuildInventory(
        string? wire,
        TopologyGrammar? grammar,
        IReadOnlyList<ToolWindow> windows)
    {
        PresentationTopology topology = CockpitTopology.Parse(wire, grammar).Topology;
        List<InstrumentDescriptor> catalog = new(windows.Count);
        Dictionary<AttentionDisplayRole, List<string>> byRole = [];

        foreach (ToolWindow window in windows)
        {
            AttentionDisplayRole role = RoleOf(window.Anchor);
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
            string? active = windows.FirstOrDefault(w => RoleOf(w.Anchor) == role && w.IsShown)?.Id;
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
        bool showFace)
    {
        AttentionDisplayRole role = RoleOf(window.Anchor);
        DisplayAttentionRequest request = new(
            window.Id,
            role,
            SurfaceIdOf(role),
            showFace);
        return DisplayCds.routeAttention(inventory, request);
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
