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
/// Windows 11 25H2 Task Manager 4-segment Memory Composition bar (<c>In use</c>, <c>Modified</c>,
/// <c>Standby</c>, <c>Free</c>; measured 50px height) with soft In-use area fill (<c>#0F1D34</c> Dark /
/// <c>#C9E1FF</c> Light), clean page canvas for Modified/Standby/Free separated by crisp 1px opaque
/// Memory accent dividers, hover highlight, and localized tooltips.
/// </summary>
public sealed class MemoryCompositionBar : Control
{
    private const double DefaultBarHeight = 52.0;

    private static readonly Color LightMemoryAccentColor = Color.Parse("#FF095BDE");
    private static readonly Color DarkMemoryAccentColor = Color.Parse("#FF5C9EFA");

    private static readonly IImmutableBrush LightInUseBrush = new ImmutableSolidColorBrush(Color.Parse("#FFC9E1FF"));
    private static readonly IImmutableBrush DarkInUseBrush = new ImmutableSolidColorBrush(Color.Parse("#FF0F1D34"));

    private static readonly IImmutableBrush LightCanvasBrush = new ImmutableSolidColorBrush(Color.Parse("#FFFFFFFF"));
    private static readonly IImmutableBrush DarkCanvasBrush = new ImmutableSolidColorBrush(Color.Parse("#FF191919"));

    private static readonly IImmutableBrush LightSegmentHoverTintBrush = new ImmutableSolidColorBrush(Color.Parse("#14095BDE"));
    private static readonly IImmutableBrush DarkSegmentHoverTintBrush = new ImmutableSolidColorBrush(Color.Parse("#225C9EFA"));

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
        AvaloniaProperty.Register<MemoryCompositionBar, Color>(nameof(AccentColor), LightMemoryAccentColor);

    public static readonly StyledProperty<IBrush?> InUseFillProperty =
        AvaloniaProperty.Register<MemoryCompositionBar, IBrush?>(nameof(InUseFill));

    public static readonly StyledProperty<IBrush?> CanvasFillProperty =
        AvaloniaProperty.Register<MemoryCompositionBar, IBrush?>(nameof(CanvasFill));

    private int _hoveredSegment = -1;
    private long _lastAutomationUpdateMs;
    private Color _cachedAccentColor;
    private double _cachedStrokeWidth;
    private ImmutableSolidColorBrush? _cachedAccentBrush;
    private ImmutablePen? _cachedDividerPen;
    private ImmutablePen? _cachedHighlightPen;

    static MemoryCompositionBar()
    {
        AffectsRender<MemoryCompositionBar>(
            InUseBytesProperty,
            ModifiedBytesProperty,
            StandbyBytesProperty,
            FreeBytesProperty,
            TotalBytesProperty,
            AccentColorProperty,
            InUseFillProperty,
            CanvasFillProperty);
    }

    public MemoryCompositionBar()
    {
        MinHeight = DefaultBarHeight;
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

    public IBrush? InUseFill
    {
        get => GetValue(InUseFillProperty);
        set => SetValue(InUseFillProperty, value);
    }

    public IBrush? CanvasFill
    {
        get => GetValue(CanvasFillProperty);
        set => SetValue(CanvasFillProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : 240.0;
        var height = double.IsFinite(availableSize.Height) && availableSize.Height > 0
            ? Math.Max(MinHeight, Math.Min(availableSize.Height, DefaultBarHeight))
            : DefaultBarHeight;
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
            long nowMs = Environment.TickCount64;
            if (IsVisible && (nowMs - _lastAutomationUpdateMs >= 5000 || IsFocused || _hoveredSegment >= 0))
            {
                _lastAutomationUpdateMs = nowMs;
                UpdateAutomationName();
            }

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

        var isDark = ActualThemeVariant == ThemeVariant.Dark;
        var effectiveAccent = isDark && !IsSet(AccentColorProperty)
            ? DarkMemoryAccentColor
            : AccentColor;
        var opaqueAccent = Color.FromArgb(0xFF, effectiveAccent.R, effectiveAccent.G, effectiveAccent.B);

        // Win11 25H2 Memory Composition bar uses crisp 1.0 DIP borders and internal segment dividers.
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        if (!double.IsFinite(scale) || scale <= 0.0)
        {
            scale = 1.0;
        }

        const double borderThickness = 1.0;
        const double halfBorder = 0.5;
        if (_cachedDividerPen is null || _cachedHighlightPen is null || _cachedAccentColor != opaqueAccent || Math.Abs(_cachedStrokeWidth - borderThickness) > 0.001)
        {
            _cachedAccentColor = opaqueAccent;
            _cachedStrokeWidth = borderThickness;
            _cachedAccentBrush = new ImmutableSolidColorBrush(opaqueAccent);
            _cachedDividerPen = new ImmutablePen(_cachedAccentBrush, borderThickness);
            _cachedHighlightPen = new ImmutablePen(_cachedAccentBrush, 1.5);
        }

        var dividerPen = _cachedDividerPen;
        var highlightPen = _cachedHighlightPen;

        var canvasBrush = CanvasFill ?? (isDark ? DarkCanvasBrush : LightCanvasBrush);
        var inUseBrush = InUseFill ?? (isDark ? DarkInUseBrush : LightInUseBrush);
        var hoverTintBrush = isDark ? DarkSegmentHoverTintBrush : LightSegmentHoverTintBrush;

        // Opaque page canvas background (#FFFFFFFF Light / #FF191919 Dark)
        context.FillRectangle(canvasBrush, new Rect(0.0, 0.0, width, height));

        var innerLeft = borderThickness;
        var innerTop = borderThickness;
        var innerWidth = Math.Max(0.0, width - (borderThickness * 2.0));
        var innerHeight = Math.Max(0.0, height - (borderThickness * 2.0));

        Span<double> widths = stackalloc double[4];
        ComputeSegmentWidths(innerWidth, widths);

        var cursorX = innerLeft;
        for (var i = 0; i < 4; i++)
        {
            var segW = widths[i];
            if (segW <= 0.0)
            {
                continue;
            }

            var isHovered = i == _hoveredSegment;
            var rect = new Rect(cursorX, innerTop, segW, innerHeight);

            // Segment 0 (In use): soft Win11 25H2 Memory area fill (#FF0F1D34 Dark / #FFC9E1FF Light)
            // Segments 1-3 (Modified, Standby, Free): clean page canvas separated only by 1 DIP accent dividers
            if (i == 0)
            {
                var hasFollowing = widths[1] > 0.0 || widths[2] > 0.0 || widths[3] > 0.0;
                var inUseRight = hasFollowing
                    ? Math.Clamp(Math.Floor((cursorX + segW) * scale) / scale, innerLeft, innerLeft + innerWidth)
                    : innerLeft + innerWidth;
                var inUseRect = new Rect(innerLeft, innerTop, Math.Max(0.0, inUseRight - innerLeft), innerHeight);
                context.FillRectangle(inUseBrush, inUseRect);
            }

            if (isHovered)
            {
                context.FillRectangle(hoverTintBrush, rect);
            }

            // Crisp 1.0 DIP vertical left divider in 100% opaque AccentColor for Modified, Standby, Free
            if (i > 0 && cursorX > innerLeft + borderThickness && cursorX < innerLeft + innerWidth - borderThickness)
            {
                var snapX = (Math.Floor(cursorX * scale) / scale) + halfBorder;
                context.DrawLine(dividerPen, new Point(snapX, innerTop), new Point(snapX, innerTop + innerHeight));
            }

            if (isHovered)
            {
                var inset = highlightPen.Thickness * 0.5;
                var insetRect = new Rect(
                    rect.X + inset,
                    rect.Y + inset,
                    Math.Max(0.0, rect.Width - highlightPen.Thickness),
                    Math.Max(0.0, rect.Height - highlightPen.Thickness));
                context.DrawRectangle(null, highlightPen, insetRect);
            }

            cursorX += segW;
        }

        // Crisp 100% opaque 1.0 DIP outer frame
        context.DrawRectangle(null, dividerPen, new Rect(halfBorder, halfBorder, Math.Max(0.0, width - borderThickness), Math.Max(0.0, height - borderThickness)));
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
