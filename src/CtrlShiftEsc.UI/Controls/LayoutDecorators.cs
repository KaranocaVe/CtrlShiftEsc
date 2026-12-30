using Avalonia;
using Avalonia.Controls;

namespace CtrlShiftEsc.UI.Controls;

/// <summary>
/// Single-pass responsive max-width wrapper for the Win11 25H2 titlebar search box.
/// Computes <c>Clamp(Round(windowWidth * 0.3395 * 2) / 2, 80, 366.5)</c> synchronously
/// inside <see cref="MeasureOverride"/> so resizing the window never triggers a post-layout
/// second pass via <c>SizeChanged</c>.
/// </summary>
public sealed class ProportionalMaxWidthDecorator : Decorator
{
    public static readonly StyledProperty<double> WidthFractionProperty =
        AvaloniaProperty.Register<ProportionalMaxWidthDecorator, double>(nameof(WidthFraction), 0.3395);

    public static readonly StyledProperty<double> MinProportionalWidthProperty =
        AvaloniaProperty.Register<ProportionalMaxWidthDecorator, double>(nameof(MinProportionalWidth), 80.0);

    public static readonly StyledProperty<double> MaxProportionalWidthProperty =
        AvaloniaProperty.Register<ProportionalMaxWidthDecorator, double>(nameof(MaxProportionalWidth), 366.5);

    public double WidthFraction
    {
        get => GetValue(WidthFractionProperty);
        set => SetValue(WidthFractionProperty, value);
    }

    public double MinProportionalWidth
    {
        get => GetValue(MinProportionalWidthProperty);
        set => SetValue(MinProportionalWidthProperty, value);
    }

    public double MaxProportionalWidth
    {
        get => GetValue(MaxProportionalWidthProperty);
        set => SetValue(MaxProportionalWidthProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double winWidth = ResolveWindowWidth(availableSize.Width);
        if (double.IsFinite(winWidth) && winWidth > 0.0)
        {
            double proportionalMax = Math.Clamp(
                Math.Round(winWidth * WidthFraction * 2.0) / 2.0,
                MinProportionalWidth,
                MaxProportionalWidth);

            if (Child is Control child)
            {
                double maxAllowed = Math.Min(availableSize.Width, proportionalMax);
                if (double.IsFinite(maxAllowed) && maxAllowed > 0.0)
                {
                    // Account for child's own horizontal margins when constraining.
                    double marginH = child.Margin.Left + child.Margin.Right;
                    double targetMax = Math.Min(proportionalMax, Math.Max(0.0, availableSize.Width - marginH));
                    if (Math.Abs(child.MaxWidth - targetMax) > 0.05)
                    {
                        child.MaxWidth = targetMax;
                    }
                }
            }
        }

        return base.MeasureOverride(availableSize);
    }

    private double ResolveWindowWidth(double fallbackWidth)
    {
        if (TopLevel.GetTopLevel(this) is Window win)
        {
            if (win.ClientSize.Width > 0.0 && double.IsFinite(win.ClientSize.Width))
            {
                return win.ClientSize.Width;
            }

            if (win.Width > 0.0 && double.IsFinite(win.Width))
            {
                return win.Width;
            }
        }

        return fallbackWidth;
    }
}

/// <summary>
/// Single-pass <see cref="ScrollViewer"/> whose content automatically fills at least the exact
/// floored viewport height inside Pass 1 <see cref="MeasureOverride"/> (zero post-layout
/// <c>SizeChanged</c>/<c>Viewport</c> mutation, zero second layout pass, zero spurious scrollbar flicker).
/// </summary>
public sealed class ViewportFillScrollViewer : ScrollViewer
{
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Content is Control content &&
            double.IsFinite(availableSize.Height) &&
            availableSize.Height > 0.0)
        {
            double targetMinHeight = Math.Floor(availableSize.Height);
            if (Math.Abs(content.MinHeight - targetMinHeight) > 0.25)
            {
                content.MinHeight = targetMinHeight;
            }
        }

        return base.MeasureOverride(availableSize);
    }
}
