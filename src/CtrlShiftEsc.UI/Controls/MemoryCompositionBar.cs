using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using CtrlShiftEsc.UI.Localization;

namespace CtrlShiftEsc.UI.Controls;

/// <summary>
/// Windows 11 Task Manager 4-segment Memory Composition bar (<c>In use</c>, <c>Modified</c>,
/// <c>Standby</c>, <c>Free</c>) with distinct opacity fills (<c>0.72</c>, <c>0.38</c>, <c>0.18</c>, <c>0.0</c>),
/// crisp 1px border, hover segment highlight, and localized explanatory tooltips.
/// </summary>
public sealed class MemoryCompositionBar : Control
{
    public static readonly StyledProperty<ulong> InUseBytesProperty =
        AvaloniaProperty.Register<MemoryCompositionBar, ulong>(nameof(InUseBytes));

    public static readonly StyledProperty<ulong> ModifiedBytesProperty =
        AvaloniaProperty.Register<MemoryCompositionBar, ulong>(nameof(ModifiedBytes));

    public static readonly StyledProperty<ulong> StandbyBytesProperty =
        AvaloniaProperty.Register<MemoryCompositionBar, ulong>(nameof(StandbyBytes));

    public static readonly StyledProperty<ulong> FreeBytesProperty =
        AvaloniaProperty.Register<MemoryCompositionBar, ulong>(nameof(FreeBytes));

    public static readonly StyledProperty<ulong> TotalBytesProperty =
        AvaloniaProperty.Register<MemoryCompositionBar, ulong>(nameof(TotalBytes));

    public static readonly StyledProperty<Color> AccentColorProperty =
        AvaloniaProperty.Register<MemoryCompositionBar, Color>(nameof(AccentColor), Color.Parse("#FF8B12AE"));

    private static readonly double[] SegmentOpacities = [0.72, 0.38, 0.18, 0.00];
    private static readonly double[] HoverOpacities = [0.86, 0.52, 0.30, 0.08];

    private int _hoveredSegment = -1;

    static MemoryCompositionBar()
    {
        AffectsRender<MemoryCompositionBar>(
            InUseBytesProperty,
            ModifiedBytesProperty,
            StandbyBytesProperty,
            FreeBytesProperty,
            TotalBytesProperty,
            AccentColorProperty);
    }

    public MemoryCompositionBar()
    {
        MinHeight = 28;
        ClipToBounds = true;
    }

    public ulong InUseBytes
    {
        get => GetValue(InUseBytesProperty);
        set => SetValue(InUseBytesProperty, value);
    }

    public ulong ModifiedBytes
    {
        get => GetValue(ModifiedBytesProperty);
        set => SetValue(ModifiedBytesProperty, value);
    }

    public ulong StandbyBytes
    {
        get => GetValue(StandbyBytesProperty);
        set => SetValue(StandbyBytesProperty, value);
    }

    public ulong FreeBytes
    {
        get => GetValue(FreeBytesProperty);
        set => SetValue(FreeBytesProperty, value);
    }

    public ulong TotalBytes
    {
        get => GetValue(TotalBytesProperty);
        set => SetValue(TotalBytesProperty, value);
    }

    public Color AccentColor
    {
        get => GetValue(AccentColorProperty);
        set => SetValue(AccentColorProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : 240.0;
        var height = double.IsFinite(availableSize.Height) && availableSize.Height > 0
            ? Math.Max(MinHeight, Math.Min(availableSize.Height, 48.0))
            : 28.0;
        return new Size(width, height);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnActualThemeVariantChanged;
        UpdateAutomationName();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == InUseBytesProperty ||
            change.Property == ModifiedBytesProperty ||
            change.Property == StandbyBytesProperty ||
            change.Property == FreeBytesProperty ||
            change.Property == TotalBytesProperty)
        {
            UpdateAutomationName();
            if (_hoveredSegment >= 0)
            {
                UpdateSegmentTooltip(_hoveredSegment);
            }
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        var pos = e.GetPosition(this);
        var segment = HitTestSegment(pos.X, Bounds.Width);
        if (segment != _hoveredSegment)
        {
            _hoveredSegment = segment;
            UpdateSegmentTooltip(segment);
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);

        if (_hoveredSegment != -1)
        {
            _hoveredSegment = -1;
            ToolTip.SetTip(this, null);
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        var width = Bounds.Width;
        var height = Bounds.Height;
        if (width <= 2.0 || height <= 2.0)
        {
            return;
        }

        var accent = AccentColor;
        var isDark = ActualThemeVariant == ThemeVariant.Dark;
        var innerLeft = 1.0;
        var innerTop = 1.0;
        var innerWidth = Math.Max(0.0, width - 2.0);
        var innerHeight = Math.Max(0.0, height - 2.0);

        Span<double> widths = stackalloc double[4];
        ComputeSegmentWidths(innerWidth, widths);

        var dividerColor = Color.FromArgb(isDark ? (byte)0x55 : (byte)0x48, accent.R, accent.G, accent.B);
        var dividerPen = new ImmutablePen(new ImmutableSolidColorBrush(dividerColor), 1.0);

        var cursorX = innerLeft;
        for (var i = 0; i < 4; i++)
        {
            var segW = widths[i];
            if (segW <= 0.0)
            {
                continue;
            }

            var isHovered = i == _hoveredSegment;
            var opacity = isHovered ? HoverOpacities[i] : SegmentOpacities[i];
            var rect = new Rect(cursorX, innerTop, segW, innerHeight);

            if (opacity > 0.0)
            {
                var alpha = (byte)Math.Clamp((int)Math.Round(opacity * 255.0), 0, 255);
                var fillBrush = new ImmutableSolidColorBrush(Color.FromArgb(alpha, accent.R, accent.G, accent.B));
                context.FillRectangle(fillBrush, rect);
            }

            // Crisp separator between adjacent non-empty segments
            if (cursorX > innerLeft + 0.5)
            {
                var snapX = Math.Floor(cursorX) + 0.5;
                context.DrawLine(dividerPen, new Point(snapX, innerTop), new Point(snapX, innerTop + innerHeight));
            }

            if (isHovered)
            {
                var highlightPen = new ImmutablePen(new ImmutableSolidColorBrush(accent), 1.5);
                var insetRect = new Rect(
                    rect.X + 0.75,
                    rect.Y + 0.75,
                    Math.Max(0.0, rect.Width - 1.5),
                    Math.Max(0.0, rect.Height - 1.5));
                context.DrawRectangle(null, highlightPen, insetRect);
            }

            cursorX += segW;
        }

        // Crisp 1px outer frame matching Win11 Task Manager memory bar
        var borderAlpha = isDark ? (byte)0x99 : (byte)0x8C;
        var borderPen = new ImmutablePen(
            new ImmutableSolidColorBrush(Color.FromArgb(borderAlpha, accent.R, accent.G, accent.B)),
            1.0);
        context.DrawRectangle(null, borderPen, new Rect(0.5, 0.5, width - 1.0, height - 1.0));
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs e)
    {
        InvalidateVisual();
    }

    private ulong EffectiveTotal()
    {
        var sum = InUseBytes + ModifiedBytes + StandbyBytes + FreeBytes;
        return Math.Max(TotalBytes, sum);
    }

    private void ComputeSegmentWidths(double availableWidth, Span<double> widths)
    {
        widths.Clear();
        if (availableWidth <= 0.0)
        {
            return;
        }

        var total = EffectiveTotal();
        if (total == 0)
        {
            widths[3] = availableWidth;
            return;
        }

        double totalD = total;
        widths[0] = availableWidth * (InUseBytes / totalD);
        widths[1] = availableWidth * (ModifiedBytes / totalD);
        widths[2] = availableWidth * (StandbyBytes / totalD);
        var used = widths[0] + widths[1] + widths[2];
        widths[3] = Math.Max(0.0, availableWidth - used);
    }

    private int HitTestSegment(double x, double totalWidth)
    {
        var innerWidth = Math.Max(0.0, totalWidth - 2.0);
        if (innerWidth <= 0.0 || x < 1.0 || x > totalWidth - 1.0)
        {
            return -1;
        }

        Span<double> widths = stackalloc double[4];
        ComputeSegmentWidths(innerWidth, widths);

        var localX = x - 1.0;
        var acc = 0.0;
        for (var i = 0; i < 4; i++)
        {
            acc += widths[i];
            if (localX <= acc && widths[i] > 0.0)
            {
                return i;
            }
        }

        return 3;
    }

    private void UpdateSegmentTooltip(int segmentIndex)
    {
        if (segmentIndex < 0 || segmentIndex > 3)
        {
            ToolTip.SetTip(this, null);
            return;
        }

        var loc = LocalizationService.Instance;
        var total = EffectiveTotal();

        var (label, bytes, description) = segmentIndex switch
        {
            0 => (
                loc.GetString("Str.Perf.InUse", "In use"),
                InUseBytes,
                loc.GetString("Str.Perf.MemComp.InUseDesc", "Memory actively used by processes, drivers, and the operating system kernel.")),
            1 => (
                loc.GetString("Str.Perf.Modified", "Modified"),
                ModifiedBytes,
                loc.GetString("Str.Perf.MemComp.ModifiedDesc", "Modified pages whose contents must be written to storage before reuse.")),
            2 => (
                loc.GetString("Str.Perf.Standby", "Standby"),
                StandbyBytes,
                loc.GetString("Str.Perf.MemComp.StandbyDesc", "Cached data and code pages that are not currently active and can be reclaimed immediately.")),
            _ => (
                loc.GetString("Str.Perf.Free", "Free"),
                FreeBytes,
                loc.GetString("Str.Perf.MemComp.FreeDesc", "Unused physical memory immediately available for new allocations.")),
        };

        var formattedBytes = MetricFormatter.FormatBytes(bytes);
        var percent = total > 0 ? (bytes * 100.0) / total : 0.0;
        var pctText = percent.ToString("F1", CultureInfo.CurrentUICulture);
        ToolTip.SetTip(this, $"{label}: {formattedBytes} ({pctText}%)\n{description}");
    }

    private void UpdateAutomationName()
    {
        var loc = LocalizationService.Instance;
        var inUse = MetricFormatter.FormatBytes(InUseBytes);
        var modified = MetricFormatter.FormatBytes(ModifiedBytes);
        var standby = MetricFormatter.FormatBytes(StandbyBytes);
        var free = MetricFormatter.FormatBytes(FreeBytes);
        var title = loc.GetString("Str.Perf.MemoryComposition", "Memory composition");

        AutomationProperties.SetName(
            this,
            $"{title}: {loc.GetString("Str.Perf.InUse", "In use")} {inUse}, " +
            $"{loc.GetString("Str.Perf.Modified", "Modified")} {modified}, " +
            $"{loc.GetString("Str.Perf.Standby", "Standby")} {standby}, " +
            $"{loc.GetString("Str.Perf.Free", "Free")} {free}");
    }
}
