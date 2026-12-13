using AIGuiders.Platform.Execution.Presentation.Binding;
using AIGuiders.Platform.Execution.Sources;
using AIGuiders.Platform.IntermediateRepresentation.Presentation;
using AIGuiders.Platform.Notations.Presentation.Topology;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Passenger.App;
using Passenger.App.Docking;
using AttentionDisplayRole = AIGuiders.Platform.Modeling.Presentation.AttentionDisplayRole;
using PhysicalScreenSelectorKind = AIGuiders.Platform.Modeling.Presentation.PhysicalScreenSelectorKind;
using TopologyGrammar = AIGuiders.Platform.Notations.Presentation.Topology.TopologyGrammar;

namespace Passenger.Tests;

/// <summary>Multi-grammar cockpit topology: TOML + Combinations display settings merge, parsing via
/// <c>TopologyNotation</c>, physical screen binding resolution across 1–3 monitors, and materializing arbitrary
/// <c>(F)</c>, <c>(P+F+M)</c>, <c>(0.25P+0.75F)(M)</c>, <c>(P+M)(F)</c>, <c>(P/M)(F)</c>, and <c>(P)(F)(M)</c>
/// layouts in <see cref="DockHost"/>.</summary>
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
        string jsonPath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Display", "custom-swapped.json");
        ISource<DisplayBindingProfile> source = DisplayBindingSources.ProfileFromJson(File.ReadAllText(jsonPath), "test:custom");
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

    [Theory]
    [InlineData("(F)", 1, 0, false)]
    [InlineData("(P+F+M)", 1, 0, true)]
    [InlineData("(0.25P+0.75F)(M)", 2, 0, true)]
    [InlineData("(P+M)(F)", 2, 1, false)]
    [InlineData("(P/M)(F)", 2, 1, false)]
    [InlineData("(P)(F)(M)", 3, 1, false)]
    public void Presentation_grammar_wires_parse_and_resolve_display_groups(
        string wire,
        int expectedHosts,
        int expectedForwardHostIndex,
        bool expectedPfdWithForward)
    {
        CockpitPlacement placement = CockpitTopology.Resolve(wire, [
            (new PixelRect(0, 0, 1920, 1080), 1.0),
            (new PixelRect(1920, 0, 1920, 1080), 1.0),
        ]);
        Assert.Equal(expectedHosts, placement.Hosts.Count);
        Assert.Equal(expectedForwardHostIndex, placement.ForwardHostIndex);
        Assert.Equal(expectedPfdWithForward, placement.Hosts[placement.ForwardHostIndex].Contains(AttentionDisplayRole.Pfd));
    }

    [Fact]
    public void Display_config_sources_merges_embedded_defaults_user_toml_and_workspace_toml()
    {
        string folder = TestFolders.Create("display-toml-");
        try
        {
            string fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Display");
            string userToml = Path.Combine(fixtures, "user-settings.toml");
            string cascadeDir = Path.Combine(folder, ".cascade");
            Directory.CreateDirectory(cascadeDir);
            File.Copy(Path.Combine(fixtures, "workspace.toml"), Path.Combine(cascadeDir, "workspace.toml"));

            CascadeDisplayDocument merged = DisplayConfigSources.Load(userToml, folder);
            Assert.NotNull(merged.Display);
            Assert.True(merged.Display!.MaximizeHostsOnDedicatedScreens);
            Assert.Equal("cockpit", merged.Display.Presentation?.Tier);
            Assert.Equal("[PFD][FWD][MFD]", merged.Display.Screens?.Topology);
            Assert.Equal("[]", merged.Display.Screens?.Grammar?.Brackets);
            Assert.Equal(1920, merged.Display.Mfd?.PixelX);

            TopologyGrammar grammar = DisplayConfigSources.ToGrammar(merged);
            string wire = DisplayConfigSources.ResolveEffectiveWire(WorkspaceTopology.Compact, merged);
            (PresentationTopology topology, IReadOnlyList<PresentationDisplayGroup> groups) = CockpitTopology.Parse(wire, grammar);
            Assert.Equal(3, topology.HostCount);
            Assert.Equal(3, groups.Count);
        }
        finally
        {
            TestFolders.Delete(folder);
        }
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
            AIGuiders.Platform.Modeling.Cockpit.Cds.DisplayAttentionDecision cdsBuild =
                window.DockHost.RouteInstrumentAttention(ToolWindowIds.Build, showFace: true);
            Assert.True(cdsBuild.Accepted);
            Assert.Equal(AttentionDisplayRole.Mfd, cdsBuild.DisplayRole);
            Assert.Equal(AIGuiders.Platform.Modeling.Cockpit.Cds.DisplayRoutingReason.RoutedDisplay, cdsBuild.RoutingReason);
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

            // Situational & command-driven MFD page switching keeps Forward editor focus when requested quietly.
            window.DockHost.SelectCockpitPage(ToolWindowIds.Problems, activateHost: false);
            Ui.Settle();
            Assert.Equal(ToolWindowIds.Problems, window.DockHost.ActiveCockpitPage(AttentionDisplayRole.Mfd)?.Id);
            Assert.True(window.DockHost.CycleCockpitPage(AttentionDisplayRole.Mfd, 1));
            Ui.Settle();
            Assert.NotEqual(ToolWindowIds.Problems, window.DockHost.ActiveCockpitPage(AttentionDisplayRole.Mfd)?.Id);

            // CascadeIDE Ctrl+K melody (e r s -> Problems immediate; g s Enter -> Git after prefix disambiguation) & Ctrl+Q command palette.
            window.EditorArea.CodeEditor.Focus();
            Ui.Press(window, "control K");
            Ui.Press(window, "E");
            Ui.Press(window, "R");
            Ui.Press(window, "S");
            Ui.Settle();
            Assert.Equal(ToolWindowIds.Problems, window.DockHost.ActiveCockpitPage(AttentionDisplayRole.Mfd)?.Id);

            window.EditorArea.CodeEditor.Focus();
            Ui.Press(window, "control K");
            Ui.Press(window, "G");
            Ui.Press(window, "S");
            Ui.Press(window, "ENTER");
            Ui.Settle();
            Assert.Equal(ToolWindowIds.Git, window.DockHost.ActiveCockpitPage(AttentionDisplayRole.Mfd)?.Id);

            window.EditorArea.CodeEditor.Focus();
            Ui.Press(window, "control Q");
            Ui.WaitFor(() => window.Popup is Passenger.App.Navigation.ActionPopup, "Ctrl+Q Command Palette to open");
            Ui.Press(window, "ESCAPE");
            Ui.Settle();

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

    [AvaloniaTheory]
    [InlineData("(0.25P+0.75F)(M)", 1, true, false, 1)]
    [InlineData("(P+M)(F)", 1, false, false, 2)]
    [InlineData("(P/M)(F)", 1, false, false, 1)]
    [InlineData("(P+F+M)", 0, true, true, 0)]
    public void DockHost_materializes_multi_grammar_topologies(
        string wire,
        int expectedSatelliteWindows,
        bool expectedLeftHostedInMain,
        bool expectedRightHostedInMain,
        int expectedFirstSatellitePanes)
    {
        string folder = TestFolders.Create("grammar-");
        MainWindow window = Ui.OpenFolder(folder, languageServer: false);
        try
        {
            window.DockHost.TopologyWire = wire;
            Ui.Settle();

            Assert.Equal(expectedSatelliteWindows, window.DockHost.CockpitWindows.Count);
            Assert.Equal(expectedLeftHostedInMain, window.DockHost.ColumnDefinitions[0].ActualWidth > 0);
            Assert.Equal(expectedRightHostedInMain, window.DockHost.ColumnDefinitions[6].ActualWidth > 0);

            if (expectedSatelliteWindows > 0)
            {
                IdeWindow satellite = window.DockHost.CockpitWindows[0];
                Assert.True(satellite.IsVisible);
                int paneHeaders = satellite.GetVisualDescendants().OfType<TextBlock>()
                    .Count(t => t.Classes.Contains(StyleClasses.ToolTitle));
                Assert.Equal(expectedFirstSatellitePanes, paneHeaders);
            }

            window.DockHost.TopologyWire = CockpitTopology.CompactWire;
            Ui.Settle();
            Assert.Empty(window.DockHost.CockpitWindows);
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
