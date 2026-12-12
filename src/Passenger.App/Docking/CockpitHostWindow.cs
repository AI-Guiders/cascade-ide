using AIGuiders.Platform.Modeling.Gdl.Presentation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Passenger.Editor;

namespace Passenger.App.Docking;

/// <summary>Dedicated top-level <c>P</c> (<see cref="AttentionDisplayRole.Pfd"/>) or <c>M</c>
/// (<see cref="AttentionDisplayRole.Mfd"/>) window in <c>(P)(F)(M)</c> cockpit topology: hosts a single
/// <see cref="ToolPane"/> <c>OneOf</c> page stack with no split zones.</summary>
internal sealed class CockpitHostWindow : IdeWindow
{
    private readonly ToolPane pane;
    private bool closingQuietly;
    private bool closingWithOwner;

    public CockpitHostWindow(DockHost dock, AttentionDisplayRole role, PixelRect? kept, CockpitFrame frame) : base(asks: false)
    {
        Role = role;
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
        }

        pane = new ToolPane(dock) { Cockpit = this, Closes = false };
        pane.LeastChanged += (_, _) =>
        {
            if (IsVisible)
            {
                HoldAtLeast(new Size(pane.LeastWidth, Least.Height));
            }
        };
        Content = pane;

        Closing += (_, e) =>
        {
            closingWithOwner = e.CloseReason == WindowCloseReason.OwnerWindowClosing;
            ShutDown = e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown;
        };
        Closed += (_, _) =>
        {
            pane.Show(null);
            if (!closingQuietly && !closingWithOwner)
            {
                Dismissed?.Invoke(this, EventArgs.Empty);
            }
        };
    }

    public AttentionDisplayRole Role { get; }

    public bool ShutDown { get; private set; }

    internal ToolPane Pane => pane;

    public PixelRect Placement => new(Position.X, Position.Y, (int)Bounds.Width, (int)Bounds.Height);

    public event EventHandler? Dismissed;

    public void ShowStack(ToolWindow? active, IReadOnlyList<ToolWindow> stack, TabsInSight sight)
    {
        pane.Show(active);
        pane.ShowTabs(stack, sight);
        if (active is not null)
        {
            this[ShownWords.TitleProperty] = active.Title;
        }
    }

    public void CloseQuietly()
    {
        closingQuietly = true;
        Close();
    }

    private Screen? StoodOn(PixelRect kept)
    {
        Screen? on = null;
        long most = 0;
        foreach (Screen screen in Screens.All)
        {
            PixelRect shown = new PixelRect(kept.X, kept.Y, (int)(kept.Width * screen.Scaling), (int)(kept.Height * screen.Scaling)).Intersect(screen.WorkingArea);
            if ((long)shown.Width * shown.Height > most)
            {
                (on, most) = (screen, (long)shown.Width * shown.Height);
            }
        }
        return on;
    }
}
