using AIGuiders.Platform.Execution.Presentation.Binding;
using AIGuiders.Platform.Execution.Sources;
using AIGuiders.Platform.IntermediateRepresentation.Presentation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Passenger.App;
using Passenger.App.Docking;
using AttentionDisplayRole = AIGuiders.Platform.Modeling.Gdl.Presentation.AttentionDisplayRole;
using PhysicalScreenSelectorKind = AIGuiders.Platform.Modeling.Gdl.Presentation.PhysicalScreenSelectorKind;

namespace Passenger.Tests;

/// <summary>Three-window <c>(P)(F)(M)</c> cockpit topology: parses via platform <c>TopologyNotation</c>, resolves
/// physical screen bindings across 1–3 monitors, opens single-<c>ToolPane</c> <c>OneOf</c> page stacks for <c>P</c> and
/// <c>M</c> beside an editor-only <c>MainWindow</c>, and restores Compact layout cleanly.</summary>
[SameOnEverySystem]
public sealed class CockpitTopologyTests
{
    [AvaloniaFact]
    public void Cockpit_topology_resolves_hosts_and_screen_bindings_across_1_2_and_3_screens()
    {
        CockpitPlacement one = CockpitTopology.Resolve([(new PixelRect(0, 0, 1920, 1080), 1.0)]);
        Assert.Equal(3, one.Topology.HostCount);
        Assert.Equal(AttentionDisplayRole.Pfd, one.Topology.Hosts[0].Role);
        Assert.Equal(AttentionDisplayRole.Forward, one.Topology.Hosts[1].Role);
        Assert.Equal(AttentionDisplayRole.Mfd, one.Topology.Hosts[2].Role);
        Assert.Equal(3, one.Binding.Bindings.Count);
        Assert.True(one.Pfd.Position.X < one.Forward.Position.X && one.Forward.Position.X < one.Mfd.Position.X);

        CockpitPlacement two = CockpitTopology.Resolve([
            (new PixelRect(0, 0, 1920, 1080), 1.0),
            (new PixelRect(1920, 0, 1920, 1080), 1.0),
        ]);
        Assert.Equal(0, two.Pfd.Position.X);
        Assert.True(two.Forward.Position.X > 0 && two.Forward.Position.X < 1920);
        Assert.Equal(1920, two.Mfd.Position.X);

        CockpitPlacement three = CockpitTopology.Resolve([
            (new PixelRect(0, 0, 1920, 1080), 1.0),
            (new PixelRect(1920, 0, 2560, 1440), 1.0),
            (new PixelRect(4480, 0, 1920, 1080), 1.0),
        ]);
        Assert.Equal(0, three.Pfd.Position.X);
        Assert.Equal(1920, three.Forward.Position.X);
        Assert.Equal(4480, three.Mfd.Position.X);

        // Custom JSON binding source overrides physical screen placement (swap P and M + ultrawide region).
        const string json = """
            {
              "profileId": "custom-swapped",
              "bindings": [
                { "hostIndex": 0, "screen": "index:1" },
                { "hostIndex": 1, "screen": "ultrawide:0.25,0,0.5,1" },
                { "hostIndex": 2, "screen": "primary" }
              ]
            }
            """;
        ISource<DisplayBindingProfile> source = DisplayBindingSources.ProfileFromJson(json, "test:custom");
        CockpitPlacement custom = CockpitTopology.Resolve([
            (new PixelRect(0, 0, 3840, 1080), 1.0),
            (new PixelRect(3840, 0, 1920, 1080), 1.0),
        ], source);
        Assert.Equal("custom-swapped", custom.Binding.ProfileId);
        Assert.Equal(PhysicalScreenSelectorKind.UltrawideRegion, custom.Binding.Bindings[1].Screen.Kind);
        Assert.Equal(3840, custom.Pfd.Position.X);
        Assert.Equal(960, custom.Forward.Position.X);
        Assert.Equal(1920, custom.Forward.Size.Width);
        Assert.Equal(0, custom.Mfd.Position.X);
    }

    [AvaloniaFact]
    public void Cockpit_mode_opens_P_and_M_OneOf_windows_collapses_F_docks_and_restores_Compact()
    {
        string folder = TestFolders.Create("cockpit-");
        MainWindow window = Ui.OpenFolder(folder, languageServer: false);
        try
        {
            Assert.False(window.DockHost.IsCockpit);
            Assert.Empty(window.DockHost.CockpitWindows);

            List<Window> opened = [];
            window.DockHost.WindowOpened += (_, w) => opened.Add(w);

            window.ApplySettings(window.Settings with { Topology = WorkspaceTopology.Cockpit });
            Ui.Settle();

            Assert.True(window.DockHost.IsCockpit);
            Assert.Equal(2, window.DockHost.CockpitWindows.Count);
            Assert.Equal(2, opened.Count);
            Assert.Equal(0, window.DockHost.ColumnDefinitions[0].ActualWidth);
            Assert.Equal(0, window.DockHost.ColumnDefinitions[1].ActualWidth);
            Assert.Equal(0, window.DockHost.ColumnDefinitions[5].ActualWidth);
            Assert.Equal(0, window.DockHost.ColumnDefinitions[6].ActualWidth);
            Assert.Equal(0, window.DockHost.RowDefinitions[2].ActualHeight);

            // Each cockpit host holds a single ToolPane OneOf stack with WindowTabs along its foot.
            foreach (IdeWindow host in window.DockHost.CockpitWindows)
            {
                Assert.True(host.IsVisible);
                List<Border> tabs = [.. host.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains(StyleClasses.Tab) && b.Tag is string)];
                Assert.True(tabs.Count >= 2, $"Cockpit host {host.Title} had fewer than 2 OneOf tabs");
            }

            // Switching pages in P and M updates the active tool inside each OneOf host without reopening MainWindow docks.
            window.DockHost.Show(ToolWindowIds.Build);
            Ui.Settle();
            Assert.Contains(window.BottomPanel.Build, window.DockHost.CockpitWindows.SelectMany(h => h.GetVisualDescendants()));
            Assert.Equal(0, window.DockHost.RowDefinitions[2].ActualHeight);

            window.DockHost.Show(ToolWindowIds.Structure);
            Ui.Settle();
            Assert.Contains(window.StructureView, window.DockHost.CockpitWindows.SelectMany(h => h.GetVisualDescendants()));
            Assert.Equal(0, window.DockHost.ColumnDefinitions[1].ActualWidth);

            // Switching back to Compact closes P and M quietly and restores MainWindow's docked layout.
            IReadOnlyList<IdeWindow> previous = window.DockHost.CockpitWindows;
            window.ApplySettings(window.Settings with { Topology = WorkspaceTopology.Compact });
            Ui.Settle();

            Assert.False(window.DockHost.IsCockpit);
            Assert.Empty(window.DockHost.CockpitWindows);
            Assert.All(previous, h => Assert.False(h.IsVisible));
            Assert.True(window.DockHost.ColumnDefinitions[0].ActualWidth > 0);
        }
        finally
        {
            IReadOnlyList<IdeWindow> remaining = window.DockHost.CockpitWindows;
            window.Close();
            Ui.Settle();
            Assert.All(remaining, h => Assert.False(h.IsVisible));
            TestFolders.Delete(folder);
        }
    }
}
