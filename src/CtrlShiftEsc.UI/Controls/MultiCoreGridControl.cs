using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Styling;
using CtrlShiftEsc.UI.Localization;
using SkiaSharp;

namespace CtrlShiftEsc.UI.Controls;

/// <summary>
/// Single-canvas Avalonia control that renders 1 to 128+ logical CPU core telemetry charts
/// in an auto-balanced <c>rows × cols</c> grid within ONE <see cref="ICustomDrawOperation"/> /
/// <see cref="SKCanvas"/> pass — eliminating per-core Avalonia visual-tree and layout overhead.
/// </summary>
public sealed class MultiCoreGridControl : Control
{
    private const long AutomationUpdateIntervalTicks = TimeSpan.TicksPerSecond * 5;

    private static readonly Color DefaultBorderColor = Color.Parse("#FF757575");
    private static readonly Color DefaultLightGridColor = Color.Parse("#FFEBEBEB");
    private static readonly Color DefaultDarkGridColor = Color.Parse("#FF2C2C2C");

    public static readonly StyledProperty<IReadOnlyList<RingSeries>?> SeriesListProperty =
        AvaloniaProperty.Register<MultiCoreGridControl, IReadOnlyList<RingSeries>?>(nameof(SeriesList));

    public static readonly StyledProperty<IReadOnlyList<RingSeries>?> KernelSeriesListProperty =
        AvaloniaProperty.Register<MultiCoreGridControl, IReadOnlyList<RingSeries>?>(nameof(KernelSeriesList));

    public static readonly StyledProperty<Color> StrokeColorProperty =
        AvaloniaProperty.Register<MultiCoreGridControl, Color>(nameof(StrokeColor), Color.Parse("#FF006F91"));

    public static readonly StyledProperty<Color> FillColorProperty =
        AvaloniaProperty.Register<MultiCoreGridControl, Color>(nameof(FillColor), Color.FromArgb(0x4D, 0x38, 0xBF, 0xEF));

    public static readonly StyledProperty<Color> BorderColorProperty =
        AvaloniaProperty.Register<MultiCoreGridControl, Color>(nameof(BorderColor), DefaultBorderColor);

    public static readonly StyledProperty<Color> GridColorProperty =
        AvaloniaProperty.Register<MultiCoreGridControl, Color>(nameof(GridColor), DefaultLightGridColor);

    public static readonly StyledProperty<bool> ShowKernelTimesProperty =
        AvaloniaProperty.Register<MultiCoreGridControl, bool>(nameof(ShowKernelTimes), false);

    public static readonly StyledProperty<bool> ShowCoreLabelsProperty =
        AvaloniaProperty.Register<MultiCoreGridControl, bool>(nameof(ShowCoreLabels), false);

    public static readonly StyledProperty<bool> ShowGridProperty =
        AvaloniaProperty.Register<MultiCoreGridControl, bool>(nameof(ShowGrid), true);

    public static readonly StyledProperty<double> CellSpacingProperty =
        AvaloniaProperty.Register<MultiCoreGridControl, double>(nameof(CellSpacing), 4.0);

    public static readonly StyledProperty<double> MaxValueProperty =
        AvaloniaProperty.Register<MultiCoreGridControl, double>(nameof(MaxValue), 100.0);

    private SkiaGridResources? _resources;
    private int _hoveredCoreIndex = -1;
    private Point _lastPointerPos;
    private Point _lastCommittedTooltipPos = new(double.NaN, double.NaN);
    private long _lastAutomationUpdateTimestamp;
    private Color? _cachedThemeGridColor;

    static MultiCoreGridControl()
    {
        AffectsRender<MultiCoreGridControl>(
            SeriesListProperty,
            KernelSeriesListProperty,
            StrokeColorProperty,
            FillColorProperty,
            BorderColorProperty,
            GridColorProperty,
            ShowKernelTimesProperty,
            ShowCoreLabelsProperty,
            ShowGridProperty,
            CellSpacingProperty,
            MaxValueProperty);
    }

    public MultiCoreGridControl()
    {
        ClipToBounds = true;
        ToolTip.SetShowDelay(this, 400);
        ToolTip.SetPlacement(this, PlacementMode.Custom);
        ToolTip.SetCustomPopupPlacementCallback(this, PositionTooltipNearPointer);
        ToolTip.SetHorizontalOffset(this, 0.0);
        ToolTip.SetVerticalOffset(this, 0.0);
    }

    public IReadOnlyList<RingSeries>? SeriesList
    {
        get => GetValue(SeriesListProperty);
        set => SetValue(SeriesListProperty, value);
    }

    public IReadOnlyList<RingSeries>? KernelSeriesList
    {
        get => GetValue(KernelSeriesListProperty);
        set => SetValue(KernelSeriesListProperty, value);
    }

    public Color StrokeColor
    {
        get => GetValue(StrokeColorProperty);
        set => SetValue(StrokeColorProperty, value);
    }

    public Color FillColor
    {
        get => GetValue(FillColorProperty);
        set => SetValue(FillColorProperty, value);
    }

    public Color BorderColor
    {
        get => GetValue(BorderColorProperty);
        set => SetValue(BorderColorProperty, value);
    }

    public Color GridColor
    {
        get => GetValue(GridColorProperty);
        set => SetValue(GridColorProperty, value);
    }

    public bool ShowKernelTimes
    {
        get => GetValue(ShowKernelTimesProperty);
        set => SetValue(ShowKernelTimesProperty, value);
    }

    public bool ShowCoreLabels
    {
        get => GetValue(ShowCoreLabelsProperty);
        set => SetValue(ShowCoreLabelsProperty, value);
    }

    public bool ShowGrid
    {
        get => GetValue(ShowGridProperty);
        set => SetValue(ShowGridProperty, value);
    }

    public double CellSpacing
    {
        get => GetValue(CellSpacingProperty);
        set => SetValue(CellSpacingProperty, value);
    }

    public double MaxValue
    {
        get => GetValue(MaxValueProperty);
        set => SetValue(MaxValueProperty, value);
    }

    /// <summary>
    /// Computes Windows 11 Task Manager-proportioned <c>(Rows, Columns)</c> for 1 to 128+ logical processors.
    /// </summary>
    public static (int Rows, int Columns) ComputeGridDimensions(int coreCount, double aspectRatio = 1.6)
    {
        if (coreCount <= 1)
        {
            return (1, 1);
        }

        return coreCount switch
        {
            2 => (1, 2),
            <= 4 => (2, 2),
            <= 6 => (2, 3),
            <= 8 => (2, 4),
            9 => (3, 3),
            10 => (2, 5),
            <= 12 => (3, 4),
            14 => (2, 7),
            15 => (3, 5),
            <= 16 => (4, 4),
            18 => (3, 6),
            <= 20 => (4, 5),
            <= 24 => (4, 6),
            <= 32 => (4, 8),
            <= 48 => (6, 8),
            <= 64 => (8, 8),
            <= 96 => (8, 12),
            <= 128 => (8, 16),
            _ => ComputeDynamicGrid(coreCount, aspectRatio),
        };
    }

    /// <summary>
    /// Signals that core series data changed; invalidates visuals and updates accessibility label on a throttled cadence.
    /// </summary>
    public void NotifyDataUpdated()
    {
        if (!IsEffectivelyVisible)
        {
            return;
        }

        InvalidateVisual();
        if (_hoveredCoreIndex >= 0)
        {
            UpdateHoveredTooltip();
        }

        if (IsFocused || _hoveredCoreIndex >= 0)
        {
            UpdateAutomationNameIfDue(force: false);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnActualThemeVariantChanged;
        _cachedThemeGridColor = null;
        UpdateAutomationNameIfDue(force: true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        _cachedThemeGridColor = null;
        ClearHoverTooltip();
        base.OnDetachedFromVisualTree(e);

        var res = Interlocked.Exchange(ref _resources, null);
        res?.Dispose();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == IsVisibleProperty && !change.GetNewValue<bool>())
        {
            ClearHoverTooltip();
        }
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        UpdateAutomationNameIfDue(force: true);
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
        var series = SeriesList;
        if (series is null || series.Count == 0)
        {
            ClearHoverTooltip();
            return;
        }

        var spacing = Math.Clamp(CellSpacing, 0.0, 24.0);
        var idx = HitTestCoreIndex(pos, Bounds.Size, series.Count, spacing);
        if (idx < 0)
        {
            ClearHoverTooltip();
            return;
        }

        _lastPointerPos = pos;
        bool cellChanged = idx != _hoveredCoreIndex;
        _hoveredCoreIndex = idx;

        if (cellChanged)
        {
            UpdateHoveredTooltip();
            CommitTooltipPointerPosition(pos);
        }
        else if (!ToolTip.GetIsOpen(this) && HasMovedEnoughForReposition(pos))
        {
            // Keep pre-open target synced with the resting cursor so the popup appears
            // directly beneath the pointer when ShowDelay elapses.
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
        bool hadHover = _hoveredCoreIndex != -1 || ToolTip.GetTip(this) is not null || ToolTip.GetIsOpen(this);
        _hoveredCoreIndex = -1;
        _lastCommittedTooltipPos = new Point(double.NaN, double.NaN);
        if (hadHover)
        {
            ToolTip.SetIsOpen(this, false);
            ToolTip.SetTip(this, null);
        }
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 1.0 || bounds.Height <= 1.0)
        {
            return;
        }

        var seriesList = SeriesList;
        if (seriesList is null || seriesList.Count == 0)
        {
            return;
        }

        var resources = EnsureResources();
        var isDark = ActualThemeVariant == ThemeVariant.Dark;
        var maxVal = double.IsFinite(MaxValue) && MaxValue > 0 ? MaxValue : 100.0;
        var spacing = Math.Clamp(CellSpacing, 0.0, 24.0);
        var effectiveGridColor = ShowGrid ? ResolveGridColor(isDark) : default;

        var renderParams = new MultiCoreRenderParams(
            bounds,
            StrokeColor,
            FillColor,
            BorderColor,
            effectiveGridColor,
            ShowKernelTimes,
            ShowCoreLabels,
            ShowGrid,
            spacing,
            maxVal,
            isDark);

        context.Custom(new MultiCoreDrawOperation(resources, seriesList, KernelSeriesList, renderParams));
    }

    private Color ResolveGridColor(bool isDark)
    {
        if (IsSet(GridColorProperty))
        {
            return GridColor;
        }

        if (_cachedThemeGridColor is Color cached)
        {
            return cached;
        }

        Color resolved = this.TryFindResource("CseChartGridColor", ActualThemeVariant, out var res) && res is Color tokenColor
            ? tokenColor
            : (isDark ? DefaultDarkGridColor : DefaultLightGridColor);
        _cachedThemeGridColor = resolved;
        return resolved;
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs e)
    {
        _cachedThemeGridColor = null;
        InvalidateVisual();
    }

    private SkiaGridResources EnsureResources()
    {
        var existing = _resources;
        if (existing is not null && !existing.IsDisposed)
        {
            return existing;
        }

        var created = new SkiaGridResources();
        _resources = created;
        return created;
    }

    private void UpdateHoveredTooltip()
    {
        var series = SeriesList;
        if (series is null || _hoveredCoreIndex < 0 || _hoveredCoreIndex >= series.Count)
        {
            ClearHoverTooltip();
            return;
        }

        var core = series[_hoveredCoreIndex];
        var label = string.IsNullOrWhiteSpace(core.Label) ? $"CPU {_hoveredCoreIndex}" : core.Label;
        var latest = core.LatestFinite;
        var valueText = float.IsFinite(latest)
            ? $"{latest.ToString("F1", CultureInfo.CurrentUICulture)}%"
            : "—";

        ToolTip.SetTip(this, $"{label}: {valueText}");
    }

    private void UpdateAutomationNameIfDue(bool force)
    {
        var now = Environment.TickCount64 * TimeSpan.TicksPerMillisecond;
        if (!force && now - _lastAutomationUpdateTimestamp < AutomationUpdateIntervalTicks)
        {
            return;
        }

        _lastAutomationUpdateTimestamp = now;

        var series = SeriesList;
        if (series is null || series.Count == 0)
        {
            AutomationProperties.SetName(this, "Logical processors chart: no data");
            return;
        }

        var sum = 0.0;
        var valid = 0;
        for (var i = 0; i < series.Count; i++)
        {
            var latest = series[i].LatestFinite;
            if (float.IsFinite(latest))
            {
                sum += latest;
                valid++;
            }
        }

        var avgText = valid > 0
            ? $"{(sum / valid).ToString("F1", CultureInfo.CurrentUICulture)}%"
            : "—";
        AutomationProperties.SetName(this, $"Logical processors: {series.Count} cores, average {avgText}");
    }

    private static (int Rows, int Columns) ComputeDynamicGrid(int coreCount, double aspectRatio)
    {
        var clampedAspect = Math.Clamp(double.IsFinite(aspectRatio) ? aspectRatio : 1.6, 0.5, 4.0);
        var cols = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(coreCount * clampedAspect)));
        var rows = (coreCount + cols - 1) / cols;
        return (rows, cols);
    }

    internal static int HitTestCoreIndex(Point pos, Size size, int count, double spacing)
    {
        if (size.Width <= 1.0 || size.Height <= 1.0 || count <= 0)
        {
            return -1;
        }

        spacing = Math.Clamp(spacing, 0.0, 24.0);
        var (rows, cols) = ComputeGridDimensions(count, size.Width / size.Height);
        if (cols > 8)
        {
            spacing = Math.Min(spacing, 4.0);
        }

        var cellW = (size.Width - (spacing * (cols - 1))) / cols;
        var cellH = (size.Height - (spacing * (rows - 1))) / rows;
        if (cellW <= 1.0 || cellH <= 1.0)
        {
            return -1;
        }

        var col = (int)Math.Floor(pos.X / (cellW + spacing));
        var row = (int)Math.Floor(pos.Y / (cellH + spacing));
        if (col < 0 || col >= cols || row < 0 || row >= rows)
        {
            return -1;
        }

        var localX = pos.X - (col * (cellW + spacing));
        var localY = pos.Y - (row * (cellH + spacing));
        if (localX > cellW || localY > cellH)
        {
            return -1;
        }

        var idx = (row * cols) + col;
        return idx < count ? idx : -1;
    }

    private readonly record struct MultiCoreRenderParams(
        Rect Bounds,
        Color StrokeColor,
        Color FillColor,
        Color BorderColor,
        Color GridColor,
        bool ShowKernelTimes,
        bool ShowCoreLabels,
        bool ShowGrid,
        double CellSpacing,
        double MaxValue,
        bool IsDarkTheme);

    private sealed class SkiaGridResources : IDisposable
    {
        public readonly Lock Sync = new();
        public readonly SKPath BackgroundPath = new();
        public readonly SKPath GridPath = new();
        public readonly SKPath LinePath = new();
        public readonly SKPath FillPath = new();
        public readonly SKPath KernelLinePath = new();
        public readonly SKPath KernelFillPath = new();
        public readonly SKPath BorderPath = new();

        public readonly SKPaint BackgroundPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = false };
        public readonly SKPaint GridPaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = false };
        public readonly SKPaint BorderPaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = false };
        public readonly SKPaint StrokePaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round };
        public readonly SKPaint FillPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
        public readonly SKPaint KernelFillPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
        public readonly SKPaint KernelStrokePaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeWidth = 0.85f, StrokeCap = SKStrokeCap.Butt };
        public readonly SKPaint LabelPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
        public readonly SKPathEffect KernelDashEffect = SKPathEffect.CreateDash([1.25f, 0.75f], 0f);

        public readonly SKFont LabelFont = new(SkiaChartPrimitives.LatinTypeface, 10f) { Subpixel = true };
        private string? _syncedFontLangCode;

        public void SyncLocaleFonts(string? langCode)
        {
            if (string.Equals(_syncedFontLangCode, langCode, StringComparison.Ordinal))
            {
                return;
            }

            _syncedFontLangCode = langCode;
            LabelFont.Typeface = SkiaChartPrimitives.ResolveTypefaceForLanguage(langCode);
        }

        public float[] SampleScratch = new float[RingSeries.DefaultCapacity];
        public float[] KernelScratch = new float[RingSeries.DefaultCapacity];

        public bool IsDisposed { get; private set; }

        public void EnsureScratchCapacity(int capacity)
        {
            if (SampleScratch.Length < capacity)
            {
                SampleScratch = new float[capacity];
            }

            if (KernelScratch.Length < capacity)
            {
                KernelScratch = new float[capacity];
            }
        }

        public void Dispose()
        {
            lock (Sync)
            {
                if (IsDisposed)
                {
                    return;
                }

                IsDisposed = true;
                BackgroundPath.Dispose();
                GridPath.Dispose();
                LinePath.Dispose();
                FillPath.Dispose();
                KernelLinePath.Dispose();
                KernelFillPath.Dispose();
                BorderPath.Dispose();

                BackgroundPaint.Dispose();
                GridPaint.Dispose();
                BorderPaint.Dispose();
                StrokePaint.Dispose();
                FillPaint.Dispose();
                KernelFillPaint.Dispose();
                KernelStrokePaint.PathEffect = null;
                KernelStrokePaint.Dispose();
                KernelDashEffect.Dispose();
                LabelPaint.Dispose();
                LabelFont.Dispose();
            }
        }
    }

    private sealed class MultiCoreDrawOperation(
        SkiaGridResources resources,
        IReadOnlyList<RingSeries> seriesList,
        IReadOnlyList<RingSeries>? kernelSeriesList,
        MultiCoreRenderParams renderParams) : ICustomDrawOperation
    {
        private static readonly SKColor LightCanvasSkColor = SKColors.White;
        private static readonly SKColor DarkCanvasSkColor = new(0x19, 0x19, 0x19, 0xFF);
        private static readonly SKColor LightLabelSkColor = new(0x70, 0x70, 0x70, 0xFF);
        private static readonly SKColor DarkLabelSkColor = new(0x8F, 0x8F, 0x8F, 0xFF);

        private static readonly IImmutableBrush LightCanvasBrush = new ImmutableSolidColorBrush(Color.Parse("#FFFFFFFF"));
        private static readonly IImmutableBrush DarkCanvasBrush = new ImmutableSolidColorBrush(Color.Parse("#FF191919"));

        private static readonly string[] DefaultCoreLabels = CreateDefaultCoreLabels(256);
        private static readonly string[] CachedPercentLabels = CreatePercentLabels();

        private readonly ulong _tickSignature = ComputeTickSignature(seriesList, kernelSeriesList);
        private readonly int _coreCount = seriesList.Count;

        private static ulong ComputeTickSignature(
            IReadOnlyList<RingSeries> primary,
            IReadOnlyList<RingSeries>? kernel)
        {
            ulong sig = 14695981039346656037UL;
            for (int i = 0; i < primary.Count; i++)
            {
                sig ^= primary[i].TickIndex;
                sig *= 1099511628211UL;
            }

            if (kernel is not null)
            {
                for (int i = 0; i < kernel.Count; i++)
                {
                    sig ^= kernel[i].TickIndex ^ 0x9E3779B97F4A7C15UL;
                    sig *= 1099511628211UL;
                }
            }

            return sig;
        }

        private static string[] CreateDefaultCoreLabels(int maxCores)
        {
            var labels = new string[maxCores];
            for (var i = 0; i < maxCores; i++)
            {
                labels[i] = string.Create(CultureInfo.InvariantCulture, $"CPU {i}");
            }

            return labels;
        }

        private static string[] CreatePercentLabels()
        {
            var labels = new string[101];
            for (var i = 0; i <= 100; i++)
            {
                labels[i] = string.Create(CultureInfo.InvariantCulture, $"{i}%");
            }

            return labels;
        }

        private static string GetCoreLabel(RingSeries series, int index)
        {
            if (!string.IsNullOrWhiteSpace(series.Label))
            {
                return series.Label;
            }

            return (uint)index < (uint)DefaultCoreLabels.Length
                ? DefaultCoreLabels[index]
                : string.Create(CultureInfo.InvariantCulture, $"CPU {index}");
        }

        private static string GetPercentLabel(float value)
        {
            var rounded = (int)MathF.Round(value);
            if ((uint)rounded <= 100u)
            {
                return CachedPercentLabels[rounded];
            }

            return $"{value.ToString("F0", CultureInfo.CurrentUICulture)}%";
        }

        public Rect Bounds => renderParams.Bounds;

        public void Dispose()
        {
            // Resources are owned by MultiCoreGridControl and disposed on visual tree detach.
        }

        public bool HitTest(Point p) => Bounds.Contains(p);

        public bool Equals(ICustomDrawOperation? other) =>
            other is MultiCoreDrawOperation op &&
            ReferenceEquals(resources, op._resourcesRef) &&
            ReferenceEquals(seriesList, op._seriesListRef) &&
            ReferenceEquals(kernelSeriesList, op._kernelListRef) &&
            _coreCount == op._coreCount &&
            _tickSignature == op._tickSignature &&
            renderParams == op._paramsRef;

        private SkiaGridResources _resourcesRef => resources;
        private IReadOnlyList<RingSeries> _seriesListRef => seriesList;
        private IReadOnlyList<RingSeries>? _kernelListRef => kernelSeriesList;
        private MultiCoreRenderParams _paramsRef => renderParams;

        public void Render(ImmediateDrawingContext context)
        {
            var leaseFeature = context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) as ISkiaSharpApiLeaseFeature;
            if (leaseFeature is not null)
            {
                using var lease = leaseFeature.Lease();
                RenderSkia(lease.SkCanvas);
            }
            else
            {
                RenderFallback(context);
            }
        }

        private void RenderSkia(SKCanvas canvas)
        {
            lock (resources.Sync)
            {
                if (resources.IsDisposed || seriesList.Count == 0)
                {
                    return;
                }

                var width = (float)renderParams.Bounds.Width;
                var height = (float)renderParams.Bounds.Height;
                if (width <= 1f || height <= 1f)
                {
                    return;
                }

                var count = seriesList.Count;
                var (rows, cols) = ComputeGridDimensions(count, width / height);
                var spacing = (float)renderParams.CellSpacing;
                if (cols > 8)
                {
                    spacing = MathF.Min(spacing, 4f);
                }

                var cellW = (width - (spacing * (cols - 1))) / cols;
                var cellH = (height - (spacing * (rows - 1))) / rows;
                if (cellW <= 2f || cellH <= 2f)
                {
                    return;
                }

                var matrix = canvas.TotalMatrix;
                SkiaChartPrimitives.GetAxisTransform(
                    in matrix,
                    out var scaleX,
                    out var invScaleX,
                    out var transX,
                    out var scaleY,
                    out var invScaleY,
                    out var transY);
                var halfPxX = 0.5f * invScaleX;
                var halfPxY = 0.5f * invScaleY;
                var onePx = MathF.Min(invScaleX, invScaleY);

                var strokeSk = SkiaChartPrimitives.ToSkColor(renderParams.StrokeColor).WithAlpha(0xFF);
                var fillSk = SkiaChartPrimitives.ToSkColor(renderParams.FillColor);
                var borderSk = SkiaChartPrimitives.ToSkColor(renderParams.BorderColor);
                var gridSk = SkiaChartPrimitives.ToSkColor(renderParams.GridColor);
                var effectiveMax = (float)Math.Max(1e-6, renderParams.MaxValue);

                resources.BackgroundPaint.Color = renderParams.IsDarkTheme ? DarkCanvasSkColor : LightCanvasSkColor;
                resources.GridPaint.Color = gridSk;
                resources.GridPaint.StrokeWidth = onePx;
                var seriesStroke = onePx;
                resources.FillPaint.Color = fillSk;
                resources.StrokePaint.Color = strokeSk;
                resources.StrokePaint.StrokeWidth = seriesStroke;
                resources.KernelFillPaint.Color = fillSk.WithAlpha((byte)Math.Min(0x90, fillSk.Alpha + 0x26));
                resources.KernelStrokePaint.Color = strokeSk;
                resources.KernelStrokePaint.PathEffect = resources.KernelDashEffect;
                resources.KernelStrokePaint.StrokeWidth = seriesStroke;
                resources.LabelPaint.Color = renderParams.IsDarkTheme ? DarkLabelSkColor : LightLabelSkColor;

                var drawInteriorGrid = renderParams.ShowGrid && cellW >= 44f && cellH >= 32f;
                var drawLabels = renderParams.ShowCoreLabels && cellW >= 36f && cellH >= 24f;
                var drawPercentText = drawLabels && cellW >= 82f && cellH >= 34f;
                resources.SyncLocaleFonts(LocalizationService.Instance.ResolvedLanguageCode);
                var labelMetrics = resources.LabelFont.Metrics;

                // Check once whether any per-core kernel series actually contains finite samples.
                var hasAnyKernelSamples = false;
                if (renderParams.ShowKernelTimes && kernelSeriesList is not null)
                {
                    int checkCount = Math.Min(count, kernelSeriesList.Count);
                    for (int k = 0; k < checkCount; k++)
                    {
                        if (float.IsFinite(kernelSeriesList[k].LatestFinite))
                        {
                            hasAnyKernelSamples = true;
                            break;
                        }
                    }
                }

                // Single pass over all N cores: batch backgrounds, gridlines, fills, strokes,
                // kernel overlays, and cell borders into shared SKPaths (~6 Skia draw calls total).
                resources.BackgroundPath.Rewind();
                resources.GridPath.Rewind();
                resources.FillPath.Rewind();
                resources.LinePath.Rewind();
                resources.KernelFillPath.Rewind();
                resources.KernelLinePath.Rewind();
                resources.BorderPath.Rewind();

                bool hasPrimaryPaths = false;
                bool hasKernelPaths = false;

                for (var i = 0; i < count; i++)
                {
                    var row = i / cols;
                    var col = i % cols;

                    var left = SkiaChartPrimitives.SnapCenter(col * (cellW + spacing), scaleX, invScaleX, transX);
                    var top = SkiaChartPrimitives.SnapCenter(row * (cellH + spacing), scaleY, invScaleY, transY);
                    var right = SkiaChartPrimitives.SnapCenter((col * (cellW + spacing)) + cellW - invScaleX, scaleX, invScaleX, transX);
                    var bottom = SkiaChartPrimitives.SnapCenter((row * (cellH + spacing)) + cellH - invScaleY, scaleY, invScaleY, transY);
                    var tileW = MathF.Max(1f, right - left);
                    var tileH = MathF.Max(1f, bottom - top);

                    resources.BackgroundPath.AddRect(new SKRect(left - halfPxX, top - halfPxY, right + halfPxX, bottom + halfPxY));
                    resources.BorderPath.AddRect(new SKRect(left, top, left + tileW, top + tileH));

                    var series = seriesList[i];
                    var capacity = series.Capacity;
                    resources.EnsureScratchCapacity(capacity);
                    var sampleCount = series.CopyTo(resources.SampleScratch.AsSpan(0, capacity), out var tickIndex);

                    if (drawInteriorGrid)
                    {
                        const int hDivs = 10;
                        int vDivs = Math.Clamp((int)MathF.Round(tileW / 42f), 4, 24);
                        for (var r = 1; r < hDivs; r++)
                        {
                            var y = SkiaChartPrimitives.SnapCenter(top + (tileH * r / hDivs), scaleY, invScaleY, transY);
                            resources.GridPath.MoveTo(left, y);
                            resources.GridPath.LineTo(right, y);
                        }

                        var intervals = Math.Max(1, capacity - 1);
                        float stepSamples = intervals / (float)vDivs;
                        float phase = (float)(tickIndex % Math.Max(1UL, (ulong)MathF.Max(1f, MathF.Round(stepSamples))));
                        for (float s = phase; s < intervals; s += stepSamples)
                        {
                            if (s <= 0.01f)
                            {
                                continue;
                            }

                            var x = SkiaChartPrimitives.SnapCenter(left + (tileW * (1f - (s / intervals))), scaleX, invScaleX, transX);
                            if (x > left + invScaleX && x < right - invScaleX)
                            {
                                resources.GridPath.MoveTo(x, top);
                                resources.GridPath.LineTo(x, bottom);
                            }
                        }
                    }

                    // Primary utilization area & line (strictly disjoint per cell, batched without rewind)
                    if (sampleCount > 0 && SkiaChartPrimitives.BuildSeriesPaths(
                        resources.SampleScratch.AsSpan(0, sampleCount),
                        capacity,
                        left,
                        top,
                        tileW,
                        tileH,
                        bottom,
                        effectiveMax,
                        resources.LinePath,
                        resources.FillPath,
                        buildFill: true,
                        rewind: false))
                    {
                        hasPrimaryPaths = true;
                    }

                    // Optional kernel times overlay (only when per-core kernel telemetry exists)
                    if (hasAnyKernelSamples &&
                        kernelSeriesList is not null &&
                        i < kernelSeriesList.Count)
                    {
                        var kSeries = kernelSeriesList[i];
                        var kCap = kSeries.Capacity;
                        resources.EnsureScratchCapacity(kCap);
                        var kCount = kSeries.CopyTo(resources.KernelScratch.AsSpan(0, kCap));
                        if (kCount > 0 && SkiaChartPrimitives.BuildSeriesPaths(
                            resources.KernelScratch.AsSpan(0, kCount),
                            kCap,
                            left,
                            top,
                            tileW,
                            tileH,
                            bottom,
                            effectiveMax,
                            resources.KernelLinePath,
                            resources.KernelFillPath,
                            buildFill: true,
                            rewind: false))
                        {
                            hasKernelPaths = true;
                        }
                    }
                }

                // Draw batched layers in exact Win11 z-order: Background -> Grid -> Primary -> Kernel -> Labels -> Border
                canvas.DrawPath(resources.BackgroundPath, resources.BackgroundPaint);

                if (drawInteriorGrid)
                {
                    canvas.DrawPath(resources.GridPath, resources.GridPaint);
                }

                if (hasPrimaryPaths)
                {
                    canvas.DrawPath(resources.FillPath, resources.FillPaint);
                    canvas.DrawPath(resources.LinePath, resources.StrokePaint);
                }

                if (hasKernelPaths)
                {
                    canvas.DrawPath(resources.KernelFillPath, resources.KernelFillPaint);
                    canvas.DrawPath(resources.KernelLinePath, resources.KernelStrokePaint);
                }

                if (drawLabels)
                {
                    for (var i = 0; i < count; i++)
                    {
                        var row = i / cols;
                        var col = i % cols;

                        var left = SkiaChartPrimitives.SnapCenter(col * (cellW + spacing), scaleX, invScaleX, transX);
                        var top = SkiaChartPrimitives.SnapCenter(row * (cellH + spacing), scaleY, invScaleY, transY);
                        var right = SkiaChartPrimitives.SnapCenter((col * (cellW + spacing)) + cellW - invScaleX, scaleX, invScaleX, transX);

                        var series = seriesList[i];
                        var label = GetCoreLabel(series, i);
                        var textY = top + 3f - labelMetrics.Ascent;
                        canvas.DrawText(label, left + 4f, textY, resources.LabelFont, resources.LabelPaint);

                        if (drawPercentText)
                        {
                            var latest = series.Latest;
                            if (float.IsFinite(latest))
                            {
                                var pctText = GetPercentLabel(latest);
                                var pctWidth = resources.LabelFont.MeasureText(pctText);
                                canvas.DrawText(pctText, right - pctWidth - 4f, textY, resources.LabelFont, resources.LabelPaint);
                            }
                        }
                    }
                }

                // Crisp 1px physical-pixel-snapped neutral gray borders (#757575)
                resources.BorderPaint.Color = borderSk;
                resources.BorderPaint.StrokeWidth = onePx;
                canvas.DrawPath(resources.BorderPath, resources.BorderPaint);
            }
        }

        private void RenderFallback(ImmediateDrawingContext context)
        {
            var width = renderParams.Bounds.Width;
            var height = renderParams.Bounds.Height;
            var count = seriesList.Count;
            if (width <= 1.0 || height <= 1.0 || count == 0)
            {
                return;
            }

            var (rows, cols) = ComputeGridDimensions(count, width / height);
            var spacing = renderParams.CellSpacing;
            if (cols > 8)
            {
                spacing = Math.Min(spacing, 4.0);
            }

            var cellW = (width - (spacing * (cols - 1))) / cols;
            var cellH = (height - (spacing * (rows - 1))) / rows;
            if (cellW <= 2.0 || cellH <= 2.0)
            {
                return;
            }

            var opaqueStroke = Color.FromArgb(0xFF, renderParams.StrokeColor.R, renderParams.StrokeColor.G, renderParams.StrokeColor.B);
            var strokeBrush = new ImmutableSolidColorBrush(opaqueStroke);
            var fillBrush = new ImmutableSolidColorBrush(renderParams.FillColor);
            var borderBrush = new ImmutableSolidColorBrush(renderParams.BorderColor);
            var canvasBrush = renderParams.IsDarkTheme ? DarkCanvasBrush : LightCanvasBrush;
            var gridPen = new ImmutablePen(new ImmutableSolidColorBrush(renderParams.GridColor), 1.0);
            var linePen = new ImmutablePen(strokeBrush, count > 32 ? 1.0 : 1.25);
            var kernelPen = new ImmutablePen(strokeBrush, 1.0);
            var borderPen = new ImmutablePen(borderBrush, 1.0);
            var effectiveMax = Math.Max(1e-6, renderParams.MaxValue);
            var drawInteriorGrid = renderParams.ShowGrid && cellW >= 44.0 && cellH >= 32.0;

            for (var i = 0; i < count; i++)
            {
                var row = i / cols;
                var col = i % cols;
                var cellLeft = col * (cellW + spacing);
                var cellTop = row * (cellH + spacing);
                var plotLeft = Math.Floor(cellLeft) + 0.5;
                var plotTop = Math.Floor(cellTop) + 0.5;
                var plotRight = Math.Floor(cellLeft + cellW - 1.0) + 0.5;
                var plotBottom = Math.Floor(cellTop + cellH - 1.0) + 0.5;
                var tileW = Math.Max(1.0, plotRight - plotLeft);
                var tileH = Math.Max(1.0, plotBottom - plotTop);

                var series = seriesList[i];
                var cap = series.Capacity;
                var buf = new float[cap];
                var n = series.CopyTo(buf, out var tickIndex);

                using (context.PushClip(new Rect(cellLeft, cellTop, cellW, cellH)))
                {
                    // 0. Opaque Win11 25H2 ChartView cell canvas background
                    context.FillRectangle(canvasBrush, new Rect(cellLeft, cellTop, cellW, cellH));

                    // 1. Neutral gray interior gridlines (adaptive square ~42 DIP columns x 10 rows)
                    if (drawInteriorGrid)
                    {
                        const int hDivs = 10;
                        int vDivs = Math.Clamp((int)Math.Round(tileW / 42.0), 4, 24);
                        for (var r = 1; r < hDivs; r++)
                        {
                            var y = Math.Floor(plotTop + (tileH * r / hDivs)) + 0.5;
                            context.DrawLine(gridPen, new Point(plotLeft, y), new Point(plotRight, y));
                        }

                        var intervals = Math.Max(1, cap - 1);
                        double stepSamples = intervals / (double)vDivs;
                        double phase = tickIndex % Math.Max(1UL, (ulong)Math.Max(1.0, Math.Round(stepSamples)));
                        for (double s = phase; s < intervals; s += stepSamples)
                        {
                            if (s <= 0.01)
                            {
                                continue;
                            }

                            var x = Math.Floor(plotLeft + (tileW * (1.0 - (s / intervals)))) + 0.5;
                            if (x > plotLeft + 1.0 && x < plotRight - 1.0)
                            {
                                context.DrawLine(gridPen, new Point(x, plotTop), new Point(x, plotBottom));
                            }
                        }
                    }

                    // 2. Flat translucent primary area fill + opaque stroke
                    if (n > 0)
                    {
                        DrawFallbackTileFill(context, buf.AsSpan(0, n), cap, plotLeft, plotTop, tileW, tileH, plotBottom, effectiveMax, fillBrush);
                        DrawFallbackTilePolyline(context, buf.AsSpan(0, n), cap, plotLeft, plotTop, tileW, tileH, plotBottom, effectiveMax, linePen);
                    }

                    // 3. Optional kernel times overlay
                    if (renderParams.ShowKernelTimes &&
                        kernelSeriesList is not null &&
                        i < kernelSeriesList.Count)
                    {
                        var kSeries = kernelSeriesList[i];
                        var kCap = kSeries.Capacity;
                        var kBuf = new float[kCap];
                        var kCount = kSeries.CopyTo(kBuf);
                        if (kCount > 0)
                        {
                            DrawFallbackTileFill(context, kBuf.AsSpan(0, kCount), kCap, plotLeft, plotTop, tileW, tileH, plotBottom, effectiveMax, fillBrush);
                            DrawFallbackTilePolyline(context, kBuf.AsSpan(0, kCount), kCap, plotLeft, plotTop, tileW, tileH, plotBottom, effectiveMax, kernelPen);
                        }
                    }

                    // 4. Crisp 100% opaque 1px cell border
                    context.DrawRectangle(null, borderPen, new Rect(plotLeft, plotTop, tileW, tileH));
                }
            }
        }

        private static void DrawFallbackTileFill(
            ImmediateDrawingContext context,
            ReadOnlySpan<float> samples,
            int capacity,
            double left,
            double top,
            double width,
            double height,
            double bottom,
            double effectiveMax,
            IImmutableBrush fillBrush)
        {
            var intervals = Math.Max(1, capacity - 1);
            var startSlot = capacity - samples.Length;
            var minCol = (int)Math.Floor(left);
            var maxCol = (int)Math.Floor(left + width);
            var isFirstSegment = true;

            var i = 0;
            while (i < samples.Length)
            {
                if (!float.IsFinite(samples[i]))
                {
                    i++;
                    continue;
                }

                var segStart = i;
                while (i + 1 < samples.Length && float.IsFinite(samples[i + 1]))
                {
                    i++;
                }

                var segEnd = i;
                i++;

                var firstSlot = startSlot + segStart;
                var hasLeadingAnchor = isFirstSegment && firstSlot > 0 && samples[segStart] > 0f;
                isFirstSegment = false;

                if (segEnd <= segStart && !hasLeadingAnchor)
                {
                    continue;
                }

                if (hasLeadingAnchor)
                {
                    var anchorLeftX = left + (width * (firstSlot - 1) / intervals);
                    var anchorRightX = left + (width * firstSlot / intervals);
                    var aColStart = Math.Max(minCol, (int)Math.Floor(anchorLeftX));
                    var aColEnd = Math.Min(maxCol, (int)Math.Floor(anchorRightX));
                    var firstVal = samples[segStart];
                    for (var col = aColStart; col <= aColEnd; col++)
                    {
                        var sampleX = Math.Clamp(col + 0.5, anchorLeftX, anchorRightX);
                        var t = anchorRightX > anchorLeftX ? Math.Clamp((sampleX - anchorLeftX) / (anchorRightX - anchorLeftX), 0.0, 1.0) : 1.0;
                        var value = firstVal * t;
                        var y = top + ((1.0 - Math.Clamp(value / effectiveMax, 0.0, 1.0)) * height);
                        var h = bottom - y;
                        if (h > 0.0)
                        {
                            context.FillRectangle(fillBrush, new Rect(col, y, 1.0, h));
                        }
                    }
                }

                if (segEnd <= segStart)
                {
                    continue;
                }

                var segLeftX = left + (width * (startSlot + segStart) / intervals);
                var segRightX = left + (width * (startSlot + segEnd) / intervals);
                var colStart = Math.Max(minCol, (int)Math.Floor(segLeftX));
                var colEnd = Math.Min(maxCol, (int)Math.Floor(segRightX));

                var cursor = segStart;
                for (var col = colStart; col <= colEnd; col++)
                {
                    var sampleX = Math.Clamp(col + 0.5, segLeftX, segRightX);
                    while (cursor + 1 < segEnd)
                    {
                        var nextX = left + (width * (startSlot + cursor + 1) / intervals);
                        if (nextX >= sampleX)
                        {
                            break;
                        }

                        cursor++;
                    }

                    var x0 = left + (width * (startSlot + cursor) / intervals);
                    var x1 = left + (width * (startSlot + cursor + 1) / intervals);
                    var v0 = samples[cursor];
                    var v1 = samples[cursor + 1];
                    var t = x1 > x0 ? Math.Clamp((sampleX - x0) / (x1 - x0), 0.0, 1.0) : 0.0;
                    var value = v0 + ((v1 - v0) * t);
                    var y = top + ((1.0 - Math.Clamp(value / effectiveMax, 0.0, 1.0)) * height);
                    var h = bottom - y;
                    if (h > 0.0)
                    {
                        context.FillRectangle(fillBrush, new Rect(col, y, 1.0, h));
                    }
                }
            }
        }

        private static void DrawFallbackTilePolyline(
            ImmediateDrawingContext context,
            ReadOnlySpan<float> samples,
            int capacity,
            double left,
            double top,
            double width,
            double height,
            double bottom,
            double effectiveMax,
            ImmutablePen pen)
        {
            var intervals = Math.Max(1, capacity - 1);
            var startSlot = capacity - samples.Length;
            Point? prev = null;
            var hasFinite = false;

            for (var s = 0; s < samples.Length; s++)
            {
                var v = samples[s];
                if (!float.IsFinite(v))
                {
                    prev = null;
                    continue;
                }

                var isLeading = !hasFinite;
                hasFinite = true;
                var slot = startSlot + s;
                var x = left + (width * slot / intervals);
                var normalized = Math.Clamp(v / effectiveMax, 0.0, 1.0);
                var y = top + (height * (1.0 - normalized));
                var pt = new Point(x, y);
                if (prev is { } p)
                {
                    context.DrawLine(pen, p, pt);
                }
                else if (isLeading && slot > 0 && normalized > 0.0)
                {
                    var anchorX = left + (width * (slot - 1) / intervals);
                    context.DrawLine(pen, new Point(anchorX, bottom), pt);
                }

                prev = pt;
            }
        }
    }
}
