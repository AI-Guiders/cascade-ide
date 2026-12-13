using System.Globalization;
using AIGuiders.Platform.Execution.Cockpit.Channels.Primitives;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Passenger.Core;
using Passenger.Editor;

namespace Passenger.App.Docking;

/// <summary>Shared Korry / annunciator lamp housing and geometry helpers (ported from CascadeIDE
/// <c>AnnunciatorLampChrome</c> / <c>AnnunciatorLampMetrics</c>), reading universal tokens from
/// <see cref="Theme/Tokens.axaml"/> via the owning control.</summary>
internal static class AnnunciatorLampChrome
{
    public const double DefaultCellSize = 40;
    public const double CompactCellSize = 26;
    public static readonly Thickness StripPadding = new(Gaps.Normal, Gaps.Tight);

    public static Color ColorOf(Func<string, IBrush> brushOf, string tokenKey) =>
        brushOf(tokenKey) is ISolidColorBrush solid ? solid.Color : default;

    public static void DrawCellHousing(Func<string, IBrush> brushOf, DrawingContext context, Rect outerRect)
    {
        IBrush housing = brushOf(TokenKeys.Frame);
        IBrush bezelInner = brushOf(TokenKeys.Divider);
        IBrush bevelHi = brushOf(TokenKeys.FieldBorder);
        IBrush bevelLo = brushOf(TokenKeys.Divider);

        context.DrawRectangle(housing, new Pen(bezelInner, Hairlines.Width), outerRect);
        Pen penHi = new(bevelHi, Hairlines.Width);
        Pen penLo = new(bevelLo, Hairlines.Width);
        context.DrawLine(penHi, outerRect.TopLeft, outerRect.TopRight);
        context.DrawLine(penHi, outerRect.TopLeft, outerRect.BottomLeft);
        context.DrawLine(penLo, outerRect.BottomLeft, outerRect.BottomRight);
        context.DrawLine(penLo, outerRect.TopRight, outerRect.BottomRight);

        Rect bezel = Deflate(outerRect, Hairlines.Width * 2);
        context.DrawRectangle(null, new Pen(bezelInner, Hairlines.Width), bezel);
    }

    public static Rect ComputeFaceSquare(Rect outerRect)
    {
        double inset = Math.Max(2.0, outerRect.Width * 0.125);
        double side = Math.Max(4.0, Math.Min(outerRect.Width, outerRect.Height) - (2 * inset));
        return new Rect(
            outerRect.X + ((outerRect.Width - side) / 2),
            outerRect.Y + ((outerRect.Height - side) / 2),
            side,
            side);
    }

    public static IBrush OffLensBrush(Func<string, IBrush> brushOf) =>
        new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(ColorOf(brushOf, TokenKeys.Field), 0),
                new GradientStop(ColorOf(brushOf, TokenKeys.Panel), 1),
            },
        };

    public static Typeface BoldLabelTypeface(Control owner) =>
        new(TextElement.GetFontFamily(owner), FontStyle.Normal, FontWeight.Bold);

    public static void DrawOutlinedText(DrawingContext context, FormattedText stroke, FormattedText fill, Point origin)
    {
        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dy == 0)
                {
                    continue;
                }
                context.DrawText(stroke, origin + new Vector(dx, dy));
            }
        }
        context.DrawText(fill, origin);
    }

    private static Rect Deflate(Rect r, double d) =>
        r.Width <= 2 * d || r.Height <= 2 * d
            ? new Rect(r.X + d, r.Y + d, 0, 0)
            : new Rect(r.X + d, r.Y + d, r.Width - (2 * d), r.Height - (2 * d));
}

/// <summary>CascadeChord "CMD + green strip" Korry lamp face (ported from CascadeIDE <c>CommandArmedStripLampFace</c>).</summary>
internal readonly record struct CommandArmedStripLampFace(bool IsArmed)
{
    public void Draw(Control owner, Func<string, IBrush> brushOf, DrawingContext context, Rect outerRect)
    {
        AnnunciatorLampChrome.DrawCellHousing(brushOf, context, outerRect);
        Rect face = AnnunciatorLampChrome.ComputeFaceSquare(outerRect);
        Pen offBorder = new(brushOf(TokenKeys.Divider), 0.75);
        context.DrawRectangle(AnnunciatorLampChrome.OffLensBrush(brushOf), offBorder, face);

        if (!IsArmed)
        {
            return;
        }

        double barH = Math.Max(3.0, face.Height * 0.28);
        double padX = Math.Max(1.0, face.Width * 0.08);
        double barY = face.Bottom - barH - Math.Max(1.0, face.Height * 0.06);
        Rect barRect = new(face.X + padX, barY, Math.Max(2.0, face.Width - (2 * padX)), barH);

        IBrush green = brushOf(TokenKeys.Test_Passed);
        context.DrawRectangle(green, new Pen(brushOf(TokenKeys.Divider), 0.5), barRect);

        double labelBottom = barRect.Y - 1;
        if (labelBottom <= face.Y + 3)
        {
            return;
        }

        IBrush amber = brushOf(TokenKeys.Focus);
        IBrush stroke = brushOf(TokenKeys.Divider);
        Typeface typeface = AnnunciatorLampChrome.BoldLabelTypeface(owner);
        double emSize = Math.Clamp(face.Height * 0.32, 6.5, TypeRamp.Badge);
        FormattedText ftFill = new("CMD", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, emSize, amber);
        FormattedText ftStroke = new("CMD", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, emSize, stroke);
        Point origin = new(
            face.X + ((face.Width - ftFill.Width) / 2),
            face.Y + ((labelBottom - face.Y - ftFill.Height) / 2));
        AnnunciatorLampChrome.DrawOutlinedText(context, ftStroke, ftFill, origin);
    }
}

/// <summary>Labeled Korry annunciator lamp face for <see cref="AnnunciatorLampItem"/> (ported from CascadeIDE).</summary>
internal readonly record struct LabeledAnnunciatorLampFace(string ShortLabel, AnnunciatorLampLevel Level)
{
    public void Draw(Control owner, Func<string, IBrush> brushOf, DrawingContext context, Rect outerRect)
    {
        AnnunciatorLampChrome.DrawCellHousing(brushOf, context, outerRect);
        Rect face = AnnunciatorLampChrome.ComputeFaceSquare(outerRect);
        bool isOff = Level == AnnunciatorLampLevel.Ok;

        if (face.Width > 1 && face.Height > 1)
        {
            if (isOff)
            {
                context.DrawRectangle(
                    AnnunciatorLampChrome.OffLensBrush(brushOf),
                    new Pen(brushOf(TokenKeys.Divider), 0.75),
                    face);
            }
            else
            {
                string lensKey = Level switch
                {
                    AnnunciatorLampLevel.Caution => TokenKeys.Warning,
                    AnnunciatorLampLevel.Advisory => TokenKeys.Accent,
                    AnnunciatorLampLevel.Critical => TokenKeys.Error,
                    _ => TokenKeys.TextDisabled,
                };
                IBrush litBrush = brushOf(lensKey);
                context.DrawRectangle(
                    litBrush,
                    new Pen(brushOf(TokenKeys.Divider), 0.75),
                    face);
                double hlH = Math.Max(1.0, face.Height * 0.22);
                Rect highlight = new(face.X + 1, face.Y + 1, Math.Max(1.0, face.Width - 2), hlH);
                context.DrawRectangle(brushOf(TokenKeys.Hover), null, highlight);
            }
        }

        IBrush fillBrush = brushOf(isOff ? TokenKeys.TextMuted : TokenKeys.AccentText);
        IBrush strokeBrush = brushOf(TokenKeys.Divider);
        DrawShortLabel(owner, context, outerRect, ShortLabel, fillBrush, strokeBrush);
    }

    private static void DrawShortLabel(
        Control owner,
        DrawingContext context,
        Rect outerRect,
        string shortLabel,
        IBrush fillBrush,
        IBrush strokeBrush)
    {
        string text = shortLabel.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault() ?? string.Empty;
        if (text.Length == 0)
        {
            return;
        }

        double emSize = Math.Clamp(outerRect.Height * 0.26, 6.0, TypeRamp.Badge);
        Typeface typeface = AnnunciatorLampChrome.BoldLabelTypeface(owner);
        FormattedText ftFill = new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, emSize, fillBrush);
        FormattedText ftStroke = new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, emSize, strokeBrush);
        Point origin = new(
            outerRect.X + ((outerRect.Width - ftFill.Width) / 2),
            outerRect.Y + ((outerRect.Height - ftFill.Height) / 2));
        AnnunciatorLampChrome.DrawOutlinedText(context, ftStroke, ftFill, origin);
    }
}

/// <summary>CascadeChord CMD lamp control (<see cref="CommandArmedStripLampFace"/>).</summary>
public sealed class CommandArmedStripLampCell : Control
{
    public static readonly StyledProperty<bool> IsArmedProperty =
        AvaloniaProperty.Register<CommandArmedStripLampCell, bool>(nameof(IsArmed));

    public static readonly StyledProperty<double> CellSizeProperty =
        AvaloniaProperty.Register<CommandArmedStripLampCell, double>(nameof(CellSize), AnnunciatorLampChrome.CompactCellSize);

    static CommandArmedStripLampCell()
    {
        AffectsRender<CommandArmedStripLampCell>(IsArmedProperty, CellSizeProperty);
        AffectsMeasure<CommandArmedStripLampCell>(CellSizeProperty);
        FocusableProperty.OverrideDefaultValue<CommandArmedStripLampCell>(false);
    }

    public CommandArmedStripLampCell() => Tokens.Follow(this, InvalidateVisual);

    public bool IsArmed
    {
        get => GetValue(IsArmedProperty);
        set => SetValue(IsArmedProperty, value);
    }

    public double CellSize
    {
        get => GetValue(CellSizeProperty);
        set => SetValue(CellSizeProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double size = Math.Max(16, CellSize);
        return new Size(size, size);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        double side = Math.Min(Bounds.Width, Bounds.Height);
        if (side <= 0)
        {
            return;
        }
        Rect outer = new((Bounds.Width - side) / 2, (Bounds.Height - side) / 2, side, side);
        new CommandArmedStripLampFace(IsArmed).Draw(this, key => Tokens.Brush(this, key), context, outer);
    }
}

/// <summary>Compact horizontal Korry annunciator strip driven by <see cref="AnnunciatorLampItem"/> rows.</summary>
public sealed class AnnunciatorLampStrip : Control
{
    public static readonly StyledProperty<IReadOnlyList<AnnunciatorLampItem>?> ItemsProperty =
        AvaloniaProperty.Register<AnnunciatorLampStrip, IReadOnlyList<AnnunciatorLampItem>?>(nameof(Items));

    public static readonly StyledProperty<double> CellSizeProperty =
        AvaloniaProperty.Register<AnnunciatorLampStrip, double>(nameof(CellSize), AnnunciatorLampChrome.CompactCellSize);

    private readonly List<(Rect Rect, AnnunciatorLampItem Item)> hitCells = [];
    private string? hoveredId;

    static AnnunciatorLampStrip()
    {
        AffectsRender<AnnunciatorLampStrip>(ItemsProperty, CellSizeProperty);
        AffectsMeasure<AnnunciatorLampStrip>(ItemsProperty, CellSizeProperty);
        FocusableProperty.OverrideDefaultValue<AnnunciatorLampStrip>(false);
    }

    public AnnunciatorLampStrip() => Tokens.Follow(this, InvalidateVisual);

    public IReadOnlyList<AnnunciatorLampItem>? Items
    {
        get => GetValue(ItemsProperty);
        set => SetValue(ItemsProperty, value);
    }

    public double CellSize
    {
        get => GetValue(CellSizeProperty);
        set => SetValue(CellSizeProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        IReadOnlyList<AnnunciatorLampItem>? items = Items;
        if (items is null || items.Count == 0)
        {
            return default;
        }
        double cell = Math.Max(16, CellSize);
        double width = (Gaps.Hair * 2) + (items.Count * cell) + ((items.Count - 1) * Gaps.Hair);
        double height = cell + (Gaps.Hair * 2);
        return new Size(width, height);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        hitCells.Clear();
        IReadOnlyList<AnnunciatorLampItem>? items = Items;
        if (items is null || items.Count == 0 || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }

        context.DrawRectangle(
            Tokens.Brush(this, TokenKeys.Frame),
            new Pen(Tokens.Brush(this, TokenKeys.FieldBorder), Hairlines.Width),
            new Rect(0, 0, Bounds.Width, Bounds.Height));

        double cell = Math.Max(16, CellSize);
        double x = Gaps.Hair;
        double y = (Bounds.Height - cell) / 2;
        foreach (AnnunciatorLampItem item in items)
        {
            Rect rect = new(x, y, cell, cell);
            hitCells.Add((rect, item));
            new LabeledAnnunciatorLampFace(item.LampShortLabel, item.Level).Draw(this, key => Tokens.Brush(this, key), context, rect);
            x += cell + Gaps.Hair;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Point p = e.GetPosition(this);
        foreach ((Rect rect, AnnunciatorLampItem item) in hitCells)
        {
            if (rect.Contains(p))
            {
                if (!string.Equals(hoveredId, item.Id, StringComparison.Ordinal))
                {
                    hoveredId = item.Id;
                    ShownWords.Set(this, ToolTip.TipProperty, Words.Verbatim($"{item.Title}: {item.Detail}"));
                }
                return;
            }
        }
        ClearTip();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        ClearTip();
    }

    private void ClearTip()
    {
        hoveredId = null;
        ShownWords.Set(this, ToolTip.TipProperty, null);
    }
}
