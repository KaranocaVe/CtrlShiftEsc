using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Styling;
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

    public static readonly StyledProperty<IReadOnlyList<RingSeries>?> SeriesListProperty =
        AvaloniaProperty.Register<MultiCoreGridControl, IReadOnlyList<RingSeries>?>(nameof(SeriesList));

    public static readonly StyledProperty<IReadOnlyList<RingSeries>?> KernelSeriesListProperty =
        AvaloniaProperty.Register<MultiCoreGridControl, IReadOnlyList<RingSeries>?>(nameof(KernelSeriesList));

    public static readonly StyledProperty<Color> StrokeColorProperty =
        AvaloniaProperty.Register<MultiCoreGridControl, Color>(nameof(StrokeColor), Color.Parse("#FF117DBB"));

    public static readonly StyledProperty<Color> FillColorProperty =
        AvaloniaProperty.Register<MultiCoreGridControl, Color>(nameof(FillColor), Color.FromArgb(0x26, 0x11, 0x7D, 0xBB));

    public static readonly StyledProperty<bool> ShowKernelTimesProperty =
        AvaloniaProperty.Register<MultiCoreGridControl, bool>(nameof(ShowKernelTimes), false);

    public static readonly StyledProperty<bool> ShowCoreLabelsProperty =
        AvaloniaProperty.Register<MultiCoreGridControl, bool>(nameof(ShowCoreLabels), true);

    public static readonly StyledProperty<bool> ShowGridProperty =
        AvaloniaProperty.Register<MultiCoreGridControl, bool>(nameof(ShowGrid), true);

    public static readonly StyledProperty<double> CellSpacingProperty =
        AvaloniaProperty.Register<MultiCoreGridControl, double>(nameof(CellSpacing), 6.0);

    public static readonly StyledProperty<double> MaxValueProperty =
        AvaloniaProperty.Register<MultiCoreGridControl, double>(nameof(MaxValue), 100.0);

    private SkiaGridResources? _resources;
    private int _hoveredCoreIndex = -1;
    private long _lastAutomationUpdateTimestamp;

    static MultiCoreGridControl()
    {
        AffectsRender<MultiCoreGridControl>(
            SeriesListProperty,
            KernelSeriesListProperty,
            StrokeColorProperty,
            FillColorProperty,
            ShowKernelTimesProperty,
            ShowCoreLabelsProperty,
            ShowGridProperty,
            CellSpacingProperty,
            MaxValueProperty);
    }

    public MultiCoreGridControl()
    {
        ClipToBounds = true;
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
            <= 12 => (3, 4),
            <= 16 => (4, 4),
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
        InvalidateVisual();
        UpdateHoveredTooltip();
        UpdateAutomationNameIfDue(force: false);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnActualThemeVariantChanged;
        UpdateAutomationNameIfDue(force: true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        base.OnDetachedFromVisualTree(e);

        var res = Interlocked.Exchange(ref _resources, null);
        res?.Dispose();
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        UpdateAutomationNameIfDue(force: true);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        var series = SeriesList;
        if (series is null || series.Count == 0)
        {
            return;
        }

        var pos = e.GetPosition(this);
        var idx = HitTestCoreIndex(pos, Bounds.Size, series.Count, CellSpacing);
        if (idx != _hoveredCoreIndex)
        {
            _hoveredCoreIndex = idx;
            UpdateHoveredTooltip();
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);

        if (_hoveredCoreIndex != -1)
        {
            _hoveredCoreIndex = -1;
            ToolTip.SetTip(this, null);
            InvalidateVisual();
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

        var renderParams = new MultiCoreRenderParams(
            bounds,
            StrokeColor,
            FillColor,
            ShowKernelTimes,
            ShowCoreLabels,
            ShowGrid,
            spacing,
            maxVal,
            _hoveredCoreIndex,
            isDark);

        context.Custom(new MultiCoreDrawOperation(resources, seriesList, KernelSeriesList, renderParams));
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs e)
    {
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

    private static int HitTestCoreIndex(Point pos, Size size, int count, double spacing)
    {
        if (size.Width <= 1.0 || size.Height <= 1.0 || count <= 0)
        {
            return -1;
        }

        var (rows, cols) = ComputeGridDimensions(count, size.Width / size.Height);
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
        bool ShowKernelTimes,
        bool ShowCoreLabels,
        bool ShowGrid,
        double CellSpacing,
        double MaxValue,
        int HoveredCoreIndex,
        bool IsDarkTheme);

    private sealed class SkiaGridResources : IDisposable
    {
        public readonly Lock Sync = new();
        public readonly SKPath LinePath = new();
        public readonly SKPath FillPath = new();
        public readonly SKPath KernelLinePath = new();
        public readonly SKPath KernelFillPath = new();

        public readonly SKPaint GridPaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = false };
        public readonly SKPaint BorderPaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = false };
        public readonly SKPaint StrokePaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round };
        public readonly SKPaint FillPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
        public readonly SKPaint KernelFillPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
        public readonly SKPaint KernelStrokePaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeWidth = 0.9f };
        public readonly SKPaint LabelPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };

        public readonly SKFont LabelFont = new(SKTypeface.Default, 10f) { Subpixel = true };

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
                LinePath.Dispose();
                FillPath.Dispose();
                KernelLinePath.Dispose();
                KernelFillPath.Dispose();

                GridPaint.Dispose();
                BorderPaint.Dispose();
                StrokePaint.Dispose();
                FillPaint.Dispose();
                KernelFillPaint.Dispose();
                KernelStrokePaint.Dispose();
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
        private static readonly string[] DefaultCoreLabels = CreateDefaultCoreLabels(256);
        private static readonly string[] CachedPercentLabels = CreatePercentLabels();

        private readonly ulong _firstTick = seriesList.Count > 0 ? seriesList[0].TickIndex : 0;
        private readonly int _coreCount = seriesList.Count;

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
            _coreCount == op._coreCount &&
            _firstTick == op._firstTick &&
            renderParams == op._paramsRef;

        private SkiaGridResources _resourcesRef => resources;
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

                var scale = MathF.Max(1f, MathF.Abs(canvas.TotalMatrix.ScaleX));
                var invScale = 1f / scale;
                var halfPx = 0.5f * invScale;
                var onePx = invScale;

                static float Snap(float v, float s, float invS, float half) =>
                    (MathF.Floor(v * s) * invS) + half;

                var strokeSk = new SKColor(renderParams.StrokeColor.R, renderParams.StrokeColor.G, renderParams.StrokeColor.B, renderParams.StrokeColor.A);
                var fillSk = new SKColor(renderParams.FillColor.R, renderParams.FillColor.G, renderParams.FillColor.B, renderParams.FillColor.A);
                var effectiveMax = (float)Math.Max(1e-6, renderParams.MaxValue);

                var gridAlpha = renderParams.IsDarkTheme ? (byte)0x24 : (byte)0x1E;
                var normalBorderAlpha = renderParams.IsDarkTheme ? (byte)0x84 : (byte)0x6E;
                var kernelAlpha = renderParams.IsDarkTheme ? (byte)0x5C : (byte)0x50;

                resources.GridPaint.Color = strokeSk.WithAlpha(gridAlpha);
                resources.GridPaint.StrokeWidth = onePx;
                resources.FillPaint.Color = fillSk;
                resources.StrokePaint.Color = strokeSk;
                resources.StrokePaint.StrokeWidth = count > 32 ? 1.0f : 1.25f;
                resources.KernelFillPaint.Color = strokeSk.WithAlpha(kernelAlpha);
                resources.KernelStrokePaint.Color = strokeSk.WithAlpha(0xBA);
                resources.LabelPaint.Color = renderParams.IsDarkTheme
                    ? new SKColor(0xFF, 0xFF, 0xFF, 0xA8)
                    : new SKColor(0x1A, 0x1A, 0x1A, 0x9E);

                var drawInteriorGrid = renderParams.ShowGrid && cellW >= 44f && cellH >= 32f;
                var drawLabels = renderParams.ShowCoreLabels && cellW >= 36f && cellH >= 24f;
                var drawPercentText = drawLabels && cellW >= 82f && cellH >= 34f;
                var labelMetrics = resources.LabelFont.Metrics;

                for (var i = 0; i < count; i++)
                {
                    var row = i / cols;
                    var col = i % cols;

                    var left = Snap(col * (cellW + spacing), scale, invScale, halfPx);
                    var top = Snap(row * (cellH + spacing), scale, invScale, halfPx);
                    var right = Snap((col * (cellW + spacing)) + cellW - onePx, scale, invScale, halfPx);
                    var bottom = Snap((row * (cellH + spacing)) + cellH - onePx, scale, invScale, halfPx);
                    var tileW = MathF.Max(1f, right - left);
                    var tileH = MathF.Max(1f, bottom - top);

                    var series = seriesList[i];
                    var capacity = series.Capacity;
                    resources.EnsureScratchCapacity(capacity);
                    var sampleCount = series.CopyTo(resources.SampleScratch.AsSpan(0, capacity), out var tickIndex);

                    canvas.Save();
                    canvas.ClipRect(new SKRect(left - halfPx, top - halfPx, right + halfPx, bottom + halfPx));

                    // Subtle 4x4 interior grid when tiles have sufficient size
                    if (drawInteriorGrid)
                    {
                        const int gridDivs = 4;
                        for (var r = 1; r < gridDivs; r++)
                        {
                            var y = Snap(top + (tileH * r / gridDivs), scale, invScale, halfPx);
                            canvas.DrawLine(left, y, right, y, resources.GridPaint);
                        }

                        var intervals = Math.Max(1, capacity - 1);
                        var stepSamples = Math.Max(1, intervals / gridDivs);
                        var phase = (int)(tickIndex % (ulong)stepSamples);
                        for (var s = phase; s < intervals; s += stepSamples)
                        {
                            if (s == 0)
                            {
                                continue;
                            }

                            var x = Snap(left + (tileW * (1f - ((float)s / intervals))), scale, invScale, halfPx);
                            if (x > left + onePx && x < right - onePx)
                            {
                                canvas.DrawLine(x, top, x, bottom, resources.GridPaint);
                            }
                        }
                    }

                    // Primary utilization area & line
                    if (sampleCount > 0)
                    {
                        BuildTilePaths(
                            resources.SampleScratch.AsSpan(0, sampleCount),
                            capacity,
                            left,
                            top,
                            tileW,
                            tileH,
                            bottom,
                            effectiveMax,
                            resources.LinePath,
                            resources.FillPath);

                        canvas.DrawPath(resources.FillPath, resources.FillPaint);
                        canvas.DrawPath(resources.LinePath, resources.StrokePaint);
                    }

                    // Optional kernel times overlay
                    if (renderParams.ShowKernelTimes &&
                        kernelSeriesList is not null &&
                        i < kernelSeriesList.Count)
                    {
                        var kSeries = kernelSeriesList[i];
                        var kCap = kSeries.Capacity;
                        resources.EnsureScratchCapacity(kCap);
                        var kCount = kSeries.CopyTo(resources.KernelScratch.AsSpan(0, kCap));
                        if (kCount > 0)
                        {
                            BuildTilePaths(
                                resources.KernelScratch.AsSpan(0, kCount),
                                kCap,
                                left,
                                top,
                                tileW,
                                tileH,
                                bottom,
                                effectiveMax,
                                resources.KernelLinePath,
                                resources.KernelFillPath);

                            canvas.DrawPath(resources.KernelFillPath, resources.KernelFillPaint);
                            canvas.DrawPath(resources.KernelLinePath, resources.KernelStrokePaint);
                        }
                    }

                    // Subtle core corner label (e.g. "CPU 0", "P0", "E4")
                    if (drawLabels)
                    {
                        var label = GetCoreLabel(series, i);
                        var textY = top + 3f - labelMetrics.Ascent;
                        canvas.DrawText(label, left + 4f, textY, resources.LabelFont, resources.LabelPaint);

                        if (drawPercentText && sampleCount > 0)
                        {
                            var latest = resources.SampleScratch[sampleCount - 1];
                            if (float.IsFinite(latest))
                            {
                                var pctText = GetPercentLabel(latest);
                                var pctWidth = resources.LabelFont.MeasureText(pctText);
                                canvas.DrawText(pctText, right - pctWidth - 4f, textY, resources.LabelFont, resources.LabelPaint);
                            }
                        }
                    }

                    // Crisp snapped border (highlighted on hover)
                    var isHovered = i == renderParams.HoveredCoreIndex;
                    resources.BorderPaint.Color = isHovered ? strokeSk : strokeSk.WithAlpha(normalBorderAlpha);
                    resources.BorderPaint.StrokeWidth = isHovered ? onePx * 1.5f : onePx;
                    canvas.DrawRect(left, top, tileW, tileH, resources.BorderPaint);

                    canvas.Restore();
                }
            }
        }

        private static void BuildTilePaths(
            ReadOnlySpan<float> samples,
            int capacity,
            float left,
            float top,
            float width,
            float height,
            float bottom,
            float effectiveMax,
            SKPath linePath,
            SKPath fillPath)
        {
            linePath.Rewind();
            fillPath.Rewind();

            var intervals = Math.Max(1, capacity - 1);
            var startSlot = capacity - samples.Length;
            var inSegment = false;
            var segStartX = 0f;
            var lastX = 0f;

            for (var i = 0; i < samples.Length; i++)
            {
                var v = samples[i];
                if (!float.IsFinite(v))
                {
                    if (inSegment)
                    {
                        fillPath.LineTo(lastX, bottom);
                        fillPath.LineTo(segStartX, bottom);
                        fillPath.Close();
                    }

                    inSegment = false;
                    continue;
                }

                var x = left + (width * (startSlot + i) / intervals);
                var y = top + ((1f - Math.Clamp(v / effectiveMax, 0f, 1f)) * height);

                if (!inSegment)
                {
                    linePath.MoveTo(x, y);
                    fillPath.MoveTo(x, y);
                    segStartX = x;
                    inSegment = true;
                }
                else
                {
                    linePath.LineTo(x, y);
                    fillPath.LineTo(x, y);
                }

                lastX = x;
            }

            if (inSegment)
            {
                fillPath.LineTo(lastX, bottom);
                fillPath.LineTo(segStartX, bottom);
                fillPath.Close();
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
            var cellW = (width - (spacing * (cols - 1))) / cols;
            var cellH = (height - (spacing * (rows - 1))) / rows;
            if (cellW <= 2.0 || cellH <= 2.0)
            {
                return;
            }

            var strokeColor = renderParams.StrokeColor;
            var linePen = new ImmutablePen(new ImmutableSolidColorBrush(strokeColor), 1.2);
            var borderPen = new ImmutablePen(
                new ImmutableSolidColorBrush(Color.FromArgb(0x78, strokeColor.R, strokeColor.G, strokeColor.B)),
                1.0);
            var effectiveMax = Math.Max(1e-6, renderParams.MaxValue);

            for (var i = 0; i < count; i++)
            {
                var row = i / cols;
                var col = i % cols;
                var left = col * (cellW + spacing);
                var top = row * (cellH + spacing);

                var series = seriesList[i];
                var cap = series.Capacity;
                var buf = new float[cap];
                var n = series.CopyTo(buf);

                if (n > 1)
                {
                    var intervals = Math.Max(1, cap - 1);
                    var startSlot = cap - n;
                    Point? prev = null;

                    for (var s = 0; s < n; s++)
                    {
                        var v = buf[s];
                        if (!float.IsFinite(v))
                        {
                            prev = null;
                            continue;
                        }

                        var x = left + (cellW * (startSlot + s) / intervals);
                        var y = top + (cellH * (1.0 - Math.Clamp(v / effectiveMax, 0.0, 1.0)));
                        var pt = new Point(x, y);
                        if (prev is { } p)
                        {
                            context.DrawLine(linePen, p, pt);
                        }

                        prev = pt;
                    }
                }

                context.DrawRectangle(null, borderPen, new Rect(left + 0.5, top + 0.5, cellW - 1.0, cellH - 1.0));
            }
        }
    }
}
