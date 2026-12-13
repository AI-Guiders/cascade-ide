using AIGuiders.Platform.Notations.Presentation.Topology;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Passenger.App.ToolWindows;
using Passenger.Editor;
using AttentionDisplayRole = AIGuiders.Platform.Modeling.Presentation.AttentionDisplayRole;
using ZoneComposeKind = AIGuiders.Platform.Modeling.Presentation.ZoneComposeKind;

namespace Passenger.App.Docking;

/// <summary>Dedicated top-level satellite display host window for any non-Forward display group: renders a single
/// <see cref="ToolPane"/> (<c>OneOf</c>) for <c>(P)</c>, <c>(M)</c>, <c>(P/M)</c> or a weighted <c>Split</c> grid for
/// <c>(P+M)</c>.</summary>
internal sealed class CockpitHostWindow : IdeWindow, ToolTabs.ITabbed
{
    private readonly DockHost dock;
    private readonly List<(AttentionDisplayRole Role, ToolPane Pane)> slotPanes = [];
    private bool closingQuietly;
    private bool closingWithOwner;

    public CockpitHostWindow(
        DockHost dock,
        int hostIndex,
        PresentationDisplayGroup group,
        PixelRect? kept,
        CockpitFrame frame,
        bool maximizeOnScreen = false) : base(asks: false)
    {
        this.dock = dock;
        HostIndex = hostIndex;
        Group = group;
        Role = group.Slots[0].Zone;
        ShowInTaskbar = true;
        this.Bind(BackgroundProperty, this.GetResourceObservable(TokenKeys.Panel));
        if (kept is { } was && StoodOn(was) is { } screen)
        {
            Position = was.Position;
            (Width, Height) = (was.Width, was.Height);
            FitWithin(screen.WorkingArea, screen.Scaling, keepPlace: true);
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = frame.Position;
            (Width, Height) = (frame.Size.Width, frame.Size.Height);
            FitWithin(frame.WorkingArea, frame.Scaling, keepPlace: true);
            if (maximizeOnScreen)
            {
                ShowsIn(WindowState.Maximized);
            }
        }

        Content = BuildHostContent(dock, group);

        Closing += (_, e) =>
        {
            closingWithOwner = e.CloseReason == WindowCloseReason.OwnerWindowClosing;
            ShutDown = e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown;
        };
        Closed += (_, _) =>
        {
            foreach ((_, ToolPane pane) in slotPanes)
            {
                pane.Show(null);
            }
            if (!closingQuietly && !closingWithOwner)
            {
                Dismissed?.Invoke(this, EventArgs.Empty);
            }
        };
    }

    public int HostIndex { get; }

    public PresentationDisplayGroup Group { get; }

    public AttentionDisplayRole Role { get; }

    public bool IsSplit => Group.Compose == ZoneComposeKind.Split && Group.Slots.Count > 1;

    public bool ShutDown { get; private set; }

    internal ToolPane Pane => slotPanes[0].Pane;

    internal IReadOnlyList<(AttentionDisplayRole Role, ToolPane Pane)> SlotPanes => slotPanes;

    public PixelRect Placement => new(Position.X, Position.Y, (int)Bounds.Width, (int)Bounds.Height);

    public event EventHandler? Dismissed;

    public void ShowStack(ToolWindow? active, IReadOnlyList<ToolWindow> stack, TabsInSight sight)
    {
        if (slotPanes.Count == 0)
        {
            return;
        }
        ApplyToPane(slotPanes[0].Pane, active, stack, sight);
    }

    public void ShowSlot(AttentionDisplayRole role, ToolWindow? active, IReadOnlyList<ToolWindow> stack, TabsInSight sight)
    {
        foreach ((AttentionDisplayRole slotRole, ToolPane pane) in slotPanes)
        {
            if (slotRole == role)
            {
                ApplyToPane(pane, active, stack, sight);
                return;
            }
        }
        if (!IsSplit && slotPanes.Count > 0)
        {
            ApplyToPane(slotPanes[0].Pane, active, stack, sight);
        }
    }

    public void CloseQuietly()
    {
        closingQuietly = true;
        Close();
    }

    public bool StepTab(int delta) => dock.CycleCockpitPage(Role, delta);

    public bool CloseTab() => false;

    private Control BuildHostContent(DockHost dock, PresentationDisplayGroup group)
    {
        if (group.Compose != ZoneComposeKind.Split || group.Slots.Count <= 1)
        {
            ToolPane single = CreatePane(dock);
            slotPanes.Add((group.Slots[0].Zone, single));
            return single;
        }

        Grid grid = new();
        for (int i = 0; i < group.Slots.Count; i++)
        {
            if (i > 0)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Pixel));
                HairlineDivider divider = new(GridResizeDirection.Columns);
                Grid.SetColumn(divider, grid.ColumnDefinitions.Count - 1);
                grid.Children.Add(divider);
            }
            PresentationZoneSlot slot = group.Slots[i];
            double weight = slot.Weight is > 0 ? slot.Weight.Value : 1.0;
            grid.ColumnDefinitions.Add(new ColumnDefinition(weight, GridUnitType.Star));
            ToolPane pane = CreatePane(dock);
            Grid.SetColumn(pane, grid.ColumnDefinitions.Count - 1);
            grid.Children.Add(pane);
            slotPanes.Add((slot.Zone, pane));
        }
        return grid;
    }

    private ToolPane CreatePane(DockHost dock)
    {
        ToolPane pane = new(dock) { Cockpit = this, Closes = false };
        pane.LeastChanged += (_, _) =>
        {
            if (IsVisible)
            {
                double leastWidth = slotPanes.Sum(entry => entry.Pane.LeastWidth);
                HoldAtLeast(new Size(leastWidth, Least.Height));
            }
        };
        return pane;
    }

    private void ApplyToPane(ToolPane pane, ToolWindow? active, IReadOnlyList<ToolWindow> stack, TabsInSight sight)
    {
        pane.Show(active);
        pane.ShowTabs(stack, sight);
        if (active is not null && ReferenceEquals(pane, slotPanes[0].Pane))
        {
            this[ShownWords.TitleProperty] = active.Title;
        }
    }
}
