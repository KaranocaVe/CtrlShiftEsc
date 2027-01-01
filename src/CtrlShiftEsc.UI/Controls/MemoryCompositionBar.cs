using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives.PopupPositioning;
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

    public static readonly StyledProperty<ulong> InUseBytesProperty =
        AvaloniaProperty.Register<MemoryCompositionBar, ulong>(nameof(InUseBytes));

    public static readonly StyledProperty<ulong> CompressedBytesProperty =
        AvaloniaProperty.Register<MemoryCompositionBar, ulong>(nameof(CompressedBytes));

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
    private Point _lastPointerPos;
    private Point _lastCommittedTooltipPos = new(double.NaN, double.NaN);
    private long _lastAutomationUpdateMs;
    private Color _cachedAccentColor;
    private double _cachedStrokeWidth;
    private ImmutableSolidColorBrush? _cachedAccentBrush;
    private ImmutablePen? _cachedDividerPen;
    private TopLevel? _attachedTopLevel;
    private double _renderScaling = 1.0;

    static MemoryCompositionBar()
    {
        AffectsRender<MemoryCompositionBar>(
            InUseBytesProperty,
            CompressedBytesProperty,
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
        ToolTip.SetShowDelay(this, 400);
        ToolTip.SetPlacement(this, PlacementMode.Custom);
        ToolTip.SetCustomPopupPlacementCallback(this, PositionTooltipNearPointer);
        ToolTip.SetHorizontalOffset(this, 0.0);
        ToolTip.SetVerticalOffset(this, 0.0);
    }

    public ulong InUseBytes
    {
        get => GetValue(InUseBytesProperty);
        set => SetValue(InUseBytesProperty, value);
    }

    public ulong CompressedBytes
    {
        get => GetValue(CompressedBytesProperty);
        set => SetValue(CompressedBytesProperty, value);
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
        _attachedTopLevel = TopLevel.GetTopLevel(this);
        if (_attachedTopLevel is not null)
        {
            _attachedTopLevel.ScalingChanged += OnTopLevelScalingChanged;
            UpdateCachedScaling(_attachedTopLevel.RenderScaling);
        }

        UpdateAutomationName();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_attachedTopLevel is not null)
        {
            _attachedTopLevel.ScalingChanged -= OnTopLevelScalingChanged;
            _attachedTopLevel = null;
        }

        ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        ClearHoverTooltip();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnTopLevelScalingChanged(object? sender, EventArgs e)
    {
        if (_attachedTopLevel is not null)
        {
            UpdateCachedScaling(_attachedTopLevel.RenderScaling);
            InvalidateVisual();
        }
    }

    private void UpdateCachedScaling(double scale)
    {
        _renderScaling = double.IsFinite(scale) && scale > 0.0 ? scale : 1.0;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == IsVisibleProperty && !change.GetNewValue<bool>())
        {
            ClearHoverTooltip();
            return;
        }

        if (change.Property == InUseBytesProperty ||
            change.Property == CompressedBytesProperty ||
            change.Property == ModifiedBytesProperty ||
            change.Property == StandbyBytesProperty ||
            change.Property == FreeBytesProperty ||
            change.Property == TotalBytesProperty)
        {
            long nowMs = Environment.TickCount64;
            if (IsVisible && (nowMs - _lastAutomationUpdateMs >= 5000 || IsFocused))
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

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        UpdatePointerHover(e.GetPosition(this));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        UpdatePointerHover(e.GetPosition(this));
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        ClearHoverTooltip();
    }

    private void UpdatePointerHover(Point pos)
    {
        var segment = HitTestSegment(pos.X, Bounds.Width);
        if (segment < 0)
        {
            ClearHoverTooltip();
            return;
        }

        _lastPointerPos = pos;
        bool segChanged = segment != _hoveredSegment;
        _hoveredSegment = segment;

        if (segChanged)
        {
            UpdateSegmentTooltip(segment);
            CommitTooltipPointerPosition(pos);
        }
        else if (!ToolTip.GetIsOpen(this) && HasMovedEnoughForReposition(pos))
        {
            CommitTooltipPointerPosition(pos);
        }
    }

    private bool HasMovedEnoughForReposition(Point pos)
    {
        if (double.IsNaN(_lastCommittedTooltipPos.X) || double.IsNaN(_lastCommittedTooltipPos.Y))
        {
            return true;
        }

        return Math.Abs(pos.X - _lastCommittedTooltipPos.X) >= 2.0 ||
               Math.Abs(pos.Y - _lastCommittedTooltipPos.Y) >= 2.0;
    }

    private void CommitTooltipPointerPosition(Point pos)
    {
        double rx = Math.Round(Math.Clamp(pos.X, 0.0, Math.Max(0.0, Bounds.Width)));
        double ry = Math.Round(Math.Clamp(pos.Y, 0.0, Math.Max(0.0, Bounds.Height)));
        _lastCommittedTooltipPos = new Point(rx, ry);
        ToolTip.SetHorizontalOffset(this, rx);
        ToolTip.SetVerticalOffset(this, ry);
    }

    private void PositionTooltipNearPointer(CustomPopupPlacement placement)
    {
        double x = Math.Clamp(_lastPointerPos.X, 0.0, Math.Max(0.0, Bounds.Width));
        double y = Math.Clamp(_lastPointerPos.Y, 0.0, Math.Max(0.0, Bounds.Height));
        placement.AnchorRectangle = new Rect(
            placement.AnchorRectangle.X + x,
            placement.AnchorRectangle.Y + y,
            1.0,
            20.0);
        placement.Anchor = PopupAnchor.BottomLeft;
        placement.Gravity = PopupGravity.BottomRight;
        placement.Offset = default;
        placement.ConstraintAdjustment =
            PopupPositionerConstraintAdjustment.FlipY |
            PopupPositionerConstraintAdjustment.SlideX |
            PopupPositionerConstraintAdjustment.SlideY;
    }

    private void ClearHoverTooltip()
    {
        bool hadHover = _hoveredSegment != -1 || ToolTip.GetTip(this) is not null || ToolTip.GetIsOpen(this);
        _hoveredSegment = -1;
        _lastCommittedTooltipPos = new Point(double.NaN, double.NaN);
        if (hadHover)
        {
            ToolTip.SetIsOpen(this, false);
            ToolTip.SetTip(this, null);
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
        double scale = _renderScaling;

        const double borderThickness = 1.0;
        const double halfBorder = 0.5;
        if (_cachedDividerPen is null || _cachedAccentColor != opaqueAccent || Math.Abs(_cachedStrokeWidth - borderThickness) > 0.001)
        {
            _cachedAccentColor = opaqueAccent;
            _cachedStrokeWidth = borderThickness;
            _cachedAccentBrush = new ImmutableSolidColorBrush(opaqueAccent);
            _cachedDividerPen = new ImmutablePen(_cachedAccentBrush, borderThickness);
        }

        var dividerPen = _cachedDividerPen;

        var canvasBrush = CanvasFill ?? (isDark ? DarkCanvasBrush : LightCanvasBrush);
        var inUseBrush = InUseFill ?? (isDark ? DarkInUseBrush : LightInUseBrush);

        // Opaque page canvas background (#FFFFFFFF Light / #FF191919 Dark)
        context.FillRectangle(canvasBrush, new Rect(0.0, 0.0, width, height));

        var innerLeft = borderThickness;
        var innerTop = borderThickness;
        var innerWidth = Math.Max(0.0, width - (borderThickness * 2.0));
        var innerHeight = Math.Max(0.0, height - (borderThickness * 2.0));

        DividerLayout layout = ComputeDividerLayout(
            innerLeft,
            innerWidth,
            scale,
            InUseBytes,
            ModifiedBytes,
            StandbyBytes,
            FreeBytes,
            EffectiveTotal());

        // Win11 25H2 shades BOTH In-use (segment 0) AND Modified (segment 1) with the soft Memory
        // area fill (#FFC9E1FF Light / #FF0F1D34 Dark); Standby and Free remain clean page canvas.
        if (layout.HasSeg0 || layout.HasSeg1)
        {
            double fillRight = layout.HasSeg2 || layout.HasSeg3
                ? (layout.D2 >= 0 ? layout.D2 : (layout.D1 >= 0 ? layout.D1 : innerLeft + innerWidth))
                : innerLeft + innerWidth;
            if (fillRight > innerLeft)
            {
                context.FillRectangle(inUseBrush, new Rect(innerLeft, innerTop, fillRight - innerLeft, innerHeight));
            }
        }

        // Draw crisp 1.0 DIP vertical segment dividers in 100% opaque AccentColor
        if (layout.D1 >= 0)
        {
            context.DrawLine(dividerPen, new Point(layout.D1 + halfBorder, innerTop), new Point(layout.D1 + halfBorder, innerTop + innerHeight));
        }

        if (layout.D2 >= 0 && (layout.D1 < 0 || layout.D2 >= layout.D1 + 1.5))
        {
            context.DrawLine(dividerPen, new Point(layout.D2 + halfBorder, innerTop), new Point(layout.D2 + halfBorder, innerTop + innerHeight));
        }

        if (layout.D3 >= 0 && (layout.D2 < 0 || layout.D3 >= layout.D2 + 1.5) && (layout.D1 < 0 || layout.D3 >= layout.D1 + 1.5))
        {
            context.DrawLine(dividerPen, new Point(layout.D3 + halfBorder, innerTop), new Point(layout.D3 + halfBorder, innerTop + innerHeight));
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

    internal readonly record struct DividerLayout(
        bool HasSeg0,
        bool HasSeg1,
        bool HasSeg2,
        bool HasSeg3,
        double D1,
        double D2,
        double D3);

    /// <summary>
    /// Computes pixel-snapped divider coordinates with both forward (<c>d1 -> d2 -> d3</c>) and
    /// backward (<c>d3 -> d2 -> d1</c>) <c>minGap</c> clearance so narrow segments remain distinct
    /// and <see cref="Render"/> and <see cref="HitTestSegment"/> agree on every pixel.
    /// </summary>
    internal static DividerLayout ComputeDividerLayout(
        double innerLeft,
        double innerWidth,
        double scale,
        ulong inUseBytes,
        ulong modifiedBytes,
        ulong standbyBytes,
        ulong freeBytes,
        ulong totalBytes)
    {
        if (innerWidth <= 0.0)
        {
            return new DividerLayout(false, false, false, false, -1.0, -1.0, -1.0);
        }

        Span<double> widths = stackalloc double[4];
        if (totalBytes == 0)
        {
            widths[3] = innerWidth;
        }
        else
        {
            double totalD = totalBytes;
            widths[0] = innerWidth * (inUseBytes / totalD);
            widths[1] = innerWidth * (modifiedBytes / totalD);
            widths[2] = innerWidth * (standbyBytes / totalD);
            widths[3] = Math.Max(0.0, innerWidth - (widths[0] + widths[1] + widths[2]));
        }

        bool hasSeg0 = widths[0] > 0.0;
        bool hasSeg1 = widths[1] > 0.0;
        bool hasSeg2 = widths[2] > 0.0;
        bool hasSeg3 = widths[3] > 0.0;

        double safeScale = double.IsFinite(scale) && scale > 0.0 ? scale : 1.0;
        double minGap = Math.Min(2.5, innerWidth / 4.0);
        double minDividerX = innerLeft + minGap;
        double maxDividerX = Math.Max(minDividerX, innerLeft + innerWidth - minGap);

        double b1 = innerLeft + widths[0];
        double b2 = b1 + widths[1];
        double b3 = b2 + widths[2];

        double Snap(double x) => Math.Floor(x * safeScale) / safeScale;

        double d1 = hasSeg0 && (hasSeg1 || hasSeg2 || hasSeg3) ? Math.Clamp(Snap(b1), minDividerX, maxDividerX) : -1.0;
        double d2 = (hasSeg0 || hasSeg1) && hasSeg1 && (hasSeg2 || hasSeg3) ? Math.Clamp(Snap(b2), minDividerX, maxDividerX) : -1.0;
        double d3 = (hasSeg0 || hasSeg1 || hasSeg2) && hasSeg3 ? Math.Clamp(Snap(b3), minDividerX, maxDividerX) : -1.0;

        // Forward spacing pass (d1 -> d2 -> d3)
        if (d1 >= 0 && d2 >= 0 && d2 < d1 + minGap)
        {
            d2 = Math.Min(maxDividerX, d1 + minGap);
        }

        if (d3 >= 0)
        {
            double prev = d2 >= 0 ? d2 : d1;
            if (prev >= 0 && d3 < prev + minGap)
            {
                d3 = Math.Min(maxDividerX, prev + minGap);
            }
        }

        // Backward right-edge clearance pass (d3 -> d2 -> d1) so high InUse never crushes Modified/Free dividers
        if (d3 >= 0 && d2 >= 0 && d2 > d3 - minGap)
        {
            d2 = Math.Max(minDividerX, d3 - minGap);
        }

        if (d1 >= 0)
        {
            double next = d2 >= 0 ? d2 : d3;
            if (next >= 0 && d1 > next - minGap)
            {
                d1 = Math.Max(minDividerX, next - minGap);
            }
        }

        return new DividerLayout(hasSeg0, hasSeg1, hasSeg2, hasSeg3, d1, d2, d3);
    }

    internal int HitTestSegment(double x, double totalWidth)
    {
        var innerWidth = Math.Max(0.0, totalWidth - 2.0);
        if (innerWidth <= 0.0 || x < 1.0 || x > totalWidth - 1.0)
        {
            return -1;
        }

        DividerLayout layout = ComputeDividerLayout(
            1.0,
            innerWidth,
            _renderScaling,
            InUseBytes,
            ModifiedBytes,
            StandbyBytes,
            FreeBytes,
            EffectiveTotal());

        if (layout.HasSeg0 && (layout.D1 < 0 || x <= layout.D1))
        {
            return 0;
        }

        if (layout.HasSeg1 && (layout.D2 < 0 || x <= layout.D2))
        {
            return 1;
        }

        if (layout.HasSeg2 && (layout.D3 < 0 || x <= layout.D3))
        {
            return 2;
        }

        if (layout.HasSeg3)
        {
            return 3;
        }

        // Fallback to the last non-empty segment rather than hardcoding Free (3).
        if (layout.HasSeg2) return 2;
        if (layout.HasSeg1) return 1;
        if (layout.HasSeg0) return 0;
        return -1;
    }

    private void UpdateSegmentTooltip(int segmentIndex)
    {
        if (segmentIndex < 0 || segmentIndex > 3)
        {
            ToolTip.SetTip(this, null);
            return;
        }

        var loc = LocalizationService.Instance;

        var (label, bytes, description) = segmentIndex switch
        {
            0 => (
                loc.GetString("Str.Perf.InUse", "In use"),
                InUseBytes,
                loc.GetString("Str.Perf.MemComp.InUseDesc", "Memory used by processes, drivers, or the operating system.")),
            1 => (
                loc.GetString("Str.Perf.Modified", "Modified"),
                ModifiedBytes,
                loc.GetString("Str.Perf.MemComp.ModifiedDesc", "Memory whose contents must be written to disk before it can be used for another purpose.")),
            2 => (
                loc.GetString("Str.Perf.Standby", "Standby"),
                StandbyBytes,
                loc.GetString("Str.Perf.MemComp.StandbyDesc", "Memory that contains cached data and code that is not actively in use.")),
            _ => (
                loc.GetString("Str.Perf.Free", "Free"),
                FreeBytes,
                loc.GetString("Str.Perf.MemComp.FreeDesc", "Memory that is not currently in use, and that will be repurposed first when processes, drivers, or the operating system need more memory.")),
        };

        string sizeMb = FormatMegabytes(bytes);
        string text = $"{label}({sizeMb})\n{description}";

        if (segmentIndex == 0 && CompressedBytes > 0)
        {
            string compLabel = loc.GetString("Str.Perf.MemComp.InUseCompressed", "In use, compressed");
            string compDesc = loc.GetString(
                "Str.Perf.MemComp.CompressedDesc",
                "Memory actively compressed in RAM to reduce paging to disk.");
            text += $"\n\n{compLabel}({FormatMegabytes(CompressedBytes)})\n{compDesc}";
        }

        if (ToolTip.GetTip(this) is TextBlock tb)
        {
            tb.Text = text;
        }
        else
        {
            ToolTip.SetTip(this, new TextBlock
            {
                Text = text,
                MaxWidth = 198.0,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 15.0,
            });
        }
    }

    private static string FormatMegabytes(ulong bytes)
    {
        ulong mb = (bytes + (512UL * 1024UL)) / (1024UL * 1024UL);
        return string.Format(CultureInfo.CurrentUICulture, "{0} MB", mb);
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
