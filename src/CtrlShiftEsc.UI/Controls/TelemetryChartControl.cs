using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Styling;
using SkiaSharp;

namespace CtrlShiftEsc.UI.Controls;

/// <summary>
/// Visual style for the optional secondary telemetry series overlaid on <see cref="TelemetryChartControl"/>.
/// </summary>
public enum ChartSecondaryStyle
{
    /// <summary>No secondary series rendered.</summary>
    None = 0,

    /// <summary>Inner translucent filled area overlay (used for CPU kernel times).</summary>
    FilledOverlay = 1,

    /// <summary>Dashed line series (used for Disk Write and Network Send).</summary>
    DashedLine = 2,
}

/// <summary>
/// High-performance real-time Win11 Task Manager telemetry chart control supporting both
/// full Performance charts (scrolling vertical grid, dual series, hover crosshair + pill badge)
/// and compact sidebar <see cref="IsSparkline"/> mode.
/// Renders via <see cref="ICustomDrawOperation"/> over <see cref="ISkiaSharpApiLeaseFeature"/>
/// with zero steady-state Skia allocations and a full Avalonia <see cref="ImmediateDrawingContext"/> fallback.
/// </summary>
public sealed class TelemetryChartControl : Control
{
    private const long AutomationUpdateIntervalTicks = TimeSpan.TicksPerSecond * 5;

    public static readonly StyledProperty<RingSeries?> PrimarySeriesProperty =
        AvaloniaProperty.Register<TelemetryChartControl, RingSeries?>(nameof(PrimarySeries));

    public static readonly StyledProperty<RingSeries?> SecondarySeriesProperty =
        AvaloniaProperty.Register<TelemetryChartControl, RingSeries?>(nameof(SecondarySeries));

    public static readonly StyledProperty<Color> StrokeColorProperty =
        AvaloniaProperty.Register<TelemetryChartControl, Color>(nameof(StrokeColor), Color.Parse("#FF117DBB"));

    public static readonly StyledProperty<Color> FillColorProperty =
        AvaloniaProperty.Register<TelemetryChartControl, Color>(nameof(FillColor), Color.FromArgb(0x26, 0x11, 0x7D, 0xBB));

    public static readonly StyledProperty<ChartSecondaryStyle> SecondaryStyleProperty =
        AvaloniaProperty.Register<TelemetryChartControl, ChartSecondaryStyle>(nameof(SecondaryStyle), ChartSecondaryStyle.None);

    public static readonly StyledProperty<double> MaxValueProperty =
        AvaloniaProperty.Register<TelemetryChartControl, double>(nameof(MaxValue), 100.0);

    public static readonly StyledProperty<bool> AutoScaleProperty =
        AvaloniaProperty.Register<TelemetryChartControl, bool>(nameof(AutoScale), false);

    public static readonly StyledProperty<int> GridColumnsProperty =
        AvaloniaProperty.Register<TelemetryChartControl, int>(nameof(GridColumns), 10);

    public static readonly StyledProperty<int> GridRowsProperty =
        AvaloniaProperty.Register<TelemetryChartControl, int>(nameof(GridRows), 10);

    public static readonly StyledProperty<bool> ShowGridProperty =
        AvaloniaProperty.Register<TelemetryChartControl, bool>(nameof(ShowGrid), true);

    public static readonly StyledProperty<bool> IsSparklineProperty =
        AvaloniaProperty.Register<TelemetryChartControl, bool>(nameof(IsSparkline), false);

    public static readonly StyledProperty<string> UnitSuffixProperty =
        AvaloniaProperty.Register<TelemetryChartControl, string>(nameof(UnitSuffix), "%");

    public static readonly StyledProperty<bool> ShowHoverCrosshairProperty =
        AvaloniaProperty.Register<TelemetryChartControl, bool>(nameof(ShowHoverCrosshair), true);

    public static readonly StyledProperty<string> SeriesTitleProperty =
        AvaloniaProperty.Register<TelemetryChartControl, string>(nameof(SeriesTitle), string.Empty);

    public static readonly DirectProperty<TelemetryChartControl, double> EffectiveMaxValueProperty =
        AvaloniaProperty.RegisterDirect<TelemetryChartControl, double>(
            nameof(EffectiveMaxValue),
            o => o.EffectiveMaxValue);

    private SkiaChartResources? _resources;
    private Point _hoverPoint;
    private bool _isPointerOver;
    private long _lastAutomationUpdateTimestamp;
    private double _effectiveMaxValue = 100.0;

    static TelemetryChartControl()
    {
        AffectsRender<TelemetryChartControl>(
            PrimarySeriesProperty,
            SecondarySeriesProperty,
            StrokeColorProperty,
            FillColorProperty,
            SecondaryStyleProperty,
            MaxValueProperty,
            AutoScaleProperty,
            GridColumnsProperty,
            GridRowsProperty,
            ShowGridProperty,
            IsSparklineProperty,
            UnitSuffixProperty,
            ShowHoverCrosshairProperty);
    }

    public TelemetryChartControl()
    {
        ClipToBounds = true;
    }

    public RingSeries? PrimarySeries
    {
        get => GetValue(PrimarySeriesProperty);
        set => SetValue(PrimarySeriesProperty, value);
    }

    public RingSeries? SecondarySeries
    {
        get => GetValue(SecondarySeriesProperty);
        set => SetValue(SecondarySeriesProperty, value);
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

    public ChartSecondaryStyle SecondaryStyle
    {
        get => GetValue(SecondaryStyleProperty);
        set => SetValue(SecondaryStyleProperty, value);
    }

    public double MaxValue
    {
        get => GetValue(MaxValueProperty);
        set => SetValue(MaxValueProperty, value);
    }

    public bool AutoScale
    {
        get => GetValue(AutoScaleProperty);
        set => SetValue(AutoScaleProperty, value);
    }

    public int GridColumns
    {
        get => GetValue(GridColumnsProperty);
        set => SetValue(GridColumnsProperty, value);
    }

    public int GridRows
    {
        get => GetValue(GridRowsProperty);
        set => SetValue(GridRowsProperty, value);
    }

    public bool ShowGrid
    {
        get => GetValue(ShowGridProperty);
        set => SetValue(ShowGridProperty, value);
    }

    public bool IsSparkline
    {
        get => GetValue(IsSparklineProperty);
        set => SetValue(IsSparklineProperty, value);
    }

    public string UnitSuffix
    {
        get => GetValue(UnitSuffixProperty);
        set => SetValue(UnitSuffixProperty, value);
    }

    public bool ShowHoverCrosshair
    {
        get => GetValue(ShowHoverCrosshairProperty);
        set => SetValue(ShowHoverCrosshairProperty, value);
    }

    public string SeriesTitle
    {
        get => GetValue(SeriesTitleProperty);
        set => SetValue(SeriesTitleProperty, value);
    }

    /// <summary>
    /// Current Y-axis ceiling after applying <see cref="AutoScale"/> if enabled.
    /// </summary>
    public double EffectiveMaxValue
    {
        get => _effectiveMaxValue;
        private set => SetAndRaise(EffectiveMaxValueProperty, ref _effectiveMaxValue, value);
    }

    /// <summary>
    /// Signals that underlying <see cref="RingSeries"/> data changed. Invalidates visuals
    /// and updates accessible <see cref="AutomationProperties.NameProperty"/> on a throttled cadence.
    /// </summary>
    public void NotifyDataUpdated()
    {
        UpdateEffectiveMaxValue();
        InvalidateVisual();
        UpdateAutomationNameIfDue(force: false);
    }

    /// <summary>
    /// Computes a clean Task Manager Y-axis ceiling (1 / 2.5 / 5 / 10 steps) for dynamic auto-scaling.
    /// </summary>
    public static double ComputeAutoScaleCeiling(double peak, double minimumFloor = 1.0)
    {
        var floor = double.IsFinite(minimumFloor) && minimumFloor > 0 ? minimumFloor : 1.0;
        if (!double.IsFinite(peak) || peak <= floor)
        {
            return floor;
        }

        var exponent = Math.Floor(Math.Log10(peak));
        var magnitude = Math.Pow(10.0, exponent);
        var normalized = peak / magnitude;

        double step;
        if (normalized <= 1.0)
        {
            step = 1.0;
        }
        else if (normalized <= 2.5)
        {
            step = 2.5;
        }
        else if (normalized <= 5.0)
        {
            step = 5.0;
        }
        else
        {
            step = 10.0;
        }

        return Math.Max(floor, step * magnitude);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnActualThemeVariantChanged;
        UpdateEffectiveMaxValue();
        UpdateAutomationNameIfDue(force: true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        base.OnDetachedFromVisualTree(e);

        var res = Interlocked.Exchange(ref _resources, null);
        res?.Dispose();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == PrimarySeriesProperty ||
            change.Property == SecondarySeriesProperty ||
            change.Property == MaxValueProperty ||
            change.Property == AutoScaleProperty)
        {
            UpdateEffectiveMaxValue();
        }

        if (change.Property == SeriesTitleProperty || change.Property == UnitSuffixProperty)
        {
            UpdateAutomationNameIfDue(force: true);
        }
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        UpdateAutomationNameIfDue(force: true);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        if (IsSparkline || !ShowHoverCrosshair)
        {
            return;
        }

        _hoverPoint = e.GetPosition(this);
        _isPointerOver = true;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);

        if (_isPointerOver)
        {
            _isPointerOver = false;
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

        var resources = EnsureResources();
        var effectiveMax = UpdateEffectiveMaxValue();
        var isDark = ActualThemeVariant == ThemeVariant.Dark;

        var renderParams = new ChartRenderParams(
            bounds,
            StrokeColor,
            FillColor,
            SecondaryStyle,
            effectiveMax,
            Math.Max(1, GridColumns),
            Math.Max(1, GridRows),
            ShowGrid && !IsSparkline,
            IsSparkline,
            !IsSparkline && ShowHoverCrosshair && _isPointerOver,
            _hoverPoint,
            UnitSuffix ?? string.Empty,
            isDark);

        context.Custom(new ChartDrawOperation(resources, PrimarySeries, SecondarySeries, renderParams));
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs e)
    {
        InvalidateVisual();
    }

    private SkiaChartResources EnsureResources()
    {
        var existing = _resources;
        if (existing is not null && !existing.IsDisposed)
        {
            return existing;
        }

        var created = new SkiaChartResources();
        _resources = created;
        return created;
    }

    private double UpdateEffectiveMaxValue()
    {
        var configuredMax = double.IsFinite(MaxValue) && MaxValue > 0 ? MaxValue : 100.0;
        double effective;

        if (AutoScale)
        {
            var peak = 0.0;
            if (PrimarySeries is { } primary)
            {
                peak = Math.Max(peak, primary.MaxValue());
            }

            if (SecondarySeries is { } secondary && SecondaryStyle != ChartSecondaryStyle.None)
            {
                peak = Math.Max(peak, secondary.MaxValue());
            }

            effective = ComputeAutoScaleCeiling(peak, minimumFloor: configuredMax);
        }
        else
        {
            effective = configuredMax;
        }

        EffectiveMaxValue = effective;
        return effective;
    }

    private void UpdateAutomationNameIfDue(bool force)
    {
        var now = Environment.TickCount64 * TimeSpan.TicksPerMillisecond;
        if (!force && now - _lastAutomationUpdateTimestamp < AutomationUpdateIntervalTicks)
        {
            return;
        }

        _lastAutomationUpdateTimestamp = now;

        var title = string.IsNullOrWhiteSpace(SeriesTitle) ? "Telemetry chart" : SeriesTitle;
        var latest = PrimarySeries?.LatestFinite ?? float.NaN;
        string summary;

        if (float.IsFinite(latest))
        {
            var suffix = UnitSuffix ?? string.Empty;
            var formatted = string.IsNullOrEmpty(suffix)
                ? latest.ToString("F1", CultureInfo.CurrentUICulture)
                : $"{latest.ToString("F1", CultureInfo.CurrentUICulture)}{suffix}";
            summary = $"{title}: {formatted}";
        }
        else
        {
            summary = $"{title}: —";
        }

        AutomationProperties.SetName(this, summary);
    }

    private readonly record struct ChartRenderParams(
        Rect Bounds,
        Color StrokeColor,
        Color FillColor,
        ChartSecondaryStyle SecondaryStyle,
        double EffectiveMax,
        int GridColumns,
        int GridRows,
        bool ShowGrid,
        bool IsSparkline,
        bool ShowCrosshair,
        Point HoverPoint,
        string UnitSuffix,
        bool IsDarkTheme);

    private sealed class SkiaChartResources : IDisposable
    {
        public readonly Lock Sync = new();
        public readonly SKPath PrimaryLinePath = new();
        public readonly SKPath PrimaryFillPath = new();
        public readonly SKPath SecondaryLinePath = new();
        public readonly SKPath SecondaryFillPath = new();

        public readonly SKPaint GridPaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = false };
        public readonly SKPaint BorderPaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = false };
        public readonly SKPaint PrimaryStrokePaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round };
        public readonly SKPaint PrimaryFillPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
        public readonly SKPaint SecondaryStrokePaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round };
        public readonly SKPaint SecondaryFillPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
        public readonly SKPaint CrosshairPaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = false };
        public readonly SKPaint DotPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
        public readonly SKPaint DotHaloPaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeWidth = 1.5f };
        public readonly SKPaint BadgeBgPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
        public readonly SKPaint BadgeBorderPaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeWidth = 1f };
        public readonly SKPaint BadgeTextPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };

        public readonly SKPathEffect DashEffect = SKPathEffect.CreateDash([4f, 3f], 0f);
        public readonly SKFont BadgeFont = new(SKTypeface.Default, 11f) { Subpixel = true };

        public float[] PrimaryScratch = new float[RingSeries.DefaultCapacity];
        public float[] SecondaryScratch = new float[RingSeries.DefaultCapacity];

        private SKShader? _fillGradientShader;
        private SKColor _cachedGradientColor;
        private float _cachedGradientTop;
        private float _cachedGradientBottom;

        public bool IsDisposed { get; private set; }

        public void EnsureScratchCapacity(int capacity)
        {
            if (PrimaryScratch.Length < capacity)
            {
                PrimaryScratch = new float[capacity];
            }

            if (SecondaryScratch.Length < capacity)
            {
                SecondaryScratch = new float[capacity];
            }
        }

        public SKShader GetOrUpdateFillGradient(SKColor fillColor, float top, float bottom)
        {
            if (_fillGradientShader is not null &&
                _cachedGradientColor == fillColor &&
                MathF.Abs(_cachedGradientTop - top) < 0.5f &&
                MathF.Abs(_cachedGradientBottom - bottom) < 0.5f)
            {
                return _fillGradientShader;
            }

            _fillGradientShader?.Dispose();

            var bottomAlpha = (byte)Math.Clamp((int)(fillColor.Alpha * 0.25f), 0, 255);
            var bottomColor = new SKColor(fillColor.Red, fillColor.Green, fillColor.Blue, bottomAlpha);

            _fillGradientShader = SKShader.CreateLinearGradient(
                new SKPoint(0, top),
                new SKPoint(0, bottom),
                [fillColor, bottomColor],
                [0f, 1f],
                SKShaderTileMode.Clamp);

            _cachedGradientColor = fillColor;
            _cachedGradientTop = top;
            _cachedGradientBottom = bottom;
            return _fillGradientShader;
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
                _fillGradientShader?.Dispose();
                _fillGradientShader = null;

                PrimaryLinePath.Dispose();
                PrimaryFillPath.Dispose();
                SecondaryLinePath.Dispose();
                SecondaryFillPath.Dispose();

                GridPaint.Dispose();
                BorderPaint.Dispose();
                PrimaryStrokePaint.Dispose();
                PrimaryFillPaint.Dispose();
                SecondaryStrokePaint.Dispose();
                SecondaryFillPaint.Dispose();
                CrosshairPaint.Dispose();
                DotPaint.Dispose();
                DotHaloPaint.Dispose();
                BadgeBgPaint.Dispose();
                BadgeBorderPaint.Dispose();
                BadgeTextPaint.Dispose();

                DashEffect.Dispose();
                BadgeFont.Dispose();
            }
        }
    }

    private sealed class ChartDrawOperation(
        SkiaChartResources resources,
        RingSeries? primarySeries,
        RingSeries? secondarySeries,
        ChartRenderParams renderParams) : ICustomDrawOperation
    {
        private readonly ulong _primaryTick = primarySeries?.TickIndex ?? 0;
        private readonly ulong _secondaryTick = secondarySeries?.TickIndex ?? 0;

        public Rect Bounds => renderParams.Bounds;

        public void Dispose()
        {
            // Resources are owned by TelemetryChartControl and disposed on visual tree detach.
        }

        public bool HitTest(Point p) => Bounds.Contains(p);

        public bool Equals(ICustomDrawOperation? other) =>
            other is ChartDrawOperation op &&
            ReferenceEquals(resources, op._resourcesRef) &&
            _primaryTick == op._primaryTick &&
            _secondaryTick == op._secondaryTick &&
            renderParams == op._paramsRef;

        private SkiaChartResources _resourcesRef => resources;
        private ChartRenderParams _paramsRef => renderParams;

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
                if (resources.IsDisposed)
                {
                    return;
                }

                var width = (float)renderParams.Bounds.Width;
                var height = (float)renderParams.Bounds.Height;
                if (width <= 1f || height <= 1f)
                {
                    return;
                }

                var scale = MathF.Max(1f, MathF.Abs(canvas.TotalMatrix.ScaleX));
                var invScale = 1f / scale;
                var halfPx = 0.5f * invScale;
                var onePx = invScale;

                static float Snap(float v, float s, float invS, float half) =>
                    (MathF.Floor(v * s) * invS) + half;

                var plotLeft = Snap(0f, scale, invScale, halfPx);
                var plotTop = Snap(0f, scale, invScale, halfPx);
                var plotRight = Snap(width - onePx, scale, invScale, halfPx);
                var plotBottom = Snap(height - onePx, scale, invScale, halfPx);
                var plotWidth = MathF.Max(1f, plotRight - plotLeft);
                var plotHeight = MathF.Max(1f, plotBottom - plotTop);

                var capacity = primarySeries?.Capacity ?? secondarySeries?.Capacity ?? RingSeries.DefaultCapacity;
                resources.EnsureScratchCapacity(capacity);

                var primaryCount = 0;
                ulong tickIndex = 0;
                if (primarySeries is not null)
                {
                    primaryCount = primarySeries.CopyTo(resources.PrimaryScratch.AsSpan(0, capacity), out tickIndex);
                }

                var secondaryCount = 0;
                if (secondarySeries is not null && renderParams.SecondaryStyle != ChartSecondaryStyle.None)
                {
                    secondaryCount = secondarySeries.CopyTo(resources.SecondaryScratch.AsSpan(0, capacity), out var secTick);
                    if (primarySeries is null)
                    {
                        tickIndex = secTick;
                    }
                }

                var strokeSk = ToSkColor(renderParams.StrokeColor);
                var fillSk = ToSkColor(renderParams.FillColor);
                var effectiveMax = (float)Math.Max(1e-6, renderParams.EffectiveMax);

                canvas.Save();
                canvas.ClipRect(new SKRect(0f, 0f, width, height));

                // 1. Crisp 0.5px-snapped gridlines (scrolling vertical phase tied to TickIndex)
                if (renderParams.ShowGrid)
                {
                    var gridAlpha = renderParams.IsDarkTheme ? (byte)0x29 : (byte)0x24;
                    resources.GridPaint.Color = strokeSk.WithAlpha(gridAlpha);
                    resources.GridPaint.StrokeWidth = onePx;

                    var rows = renderParams.GridRows;
                    for (var r = 1; r < rows; r++)
                    {
                        var y = Snap(plotTop + (plotHeight * r / rows), scale, invScale, halfPx);
                        canvas.DrawLine(plotLeft, y, plotRight, y, resources.GridPaint);
                    }

                    var intervals = Math.Max(1, capacity - 1);
                    var stepSamples = Math.Max(1, intervals / renderParams.GridColumns);
                    var phase = (int)(tickIndex % (ulong)stepSamples);

                    for (var sampleFromRight = phase; sampleFromRight < intervals; sampleFromRight += stepSamples)
                    {
                        if (sampleFromRight == 0)
                        {
                            continue;
                        }

                        var ratio = 1f - ((float)sampleFromRight / intervals);
                        var x = Snap(plotLeft + (plotWidth * ratio), scale, invScale, halfPx);
                        if (x > plotLeft + onePx && x < plotRight - onePx)
                        {
                            canvas.DrawLine(x, plotTop, x, plotBottom, resources.GridPaint);
                        }
                    }
                }

                // 2. Primary area fill + stroke (gap-aware for float.NaN)
                if (primaryCount > 0)
                {
                    BuildSeriesPaths(
                        resources.PrimaryScratch.AsSpan(0, primaryCount),
                        capacity,
                        plotLeft,
                        plotTop,
                        plotWidth,
                        plotHeight,
                        plotBottom,
                        effectiveMax,
                        resources.PrimaryLinePath,
                        resources.PrimaryFillPath,
                        buildFill: true);

                    resources.PrimaryFillPaint.Shader = resources.GetOrUpdateFillGradient(fillSk, plotTop, plotBottom);
                    canvas.DrawPath(resources.PrimaryFillPath, resources.PrimaryFillPaint);

                    resources.PrimaryStrokePaint.Color = strokeSk;
                    resources.PrimaryStrokePaint.StrokeWidth = renderParams.IsSparkline ? 1.25f : 1.5f;
                    canvas.DrawPath(resources.PrimaryLinePath, resources.PrimaryStrokePaint);
                }

                // 3. Secondary series (CPU kernel filled overlay OR Disk Write / Network Send dashed line)
                if (secondaryCount > 0 && renderParams.SecondaryStyle != ChartSecondaryStyle.None)
                {
                    var isFilledOverlay = renderParams.SecondaryStyle == ChartSecondaryStyle.FilledOverlay;
                    BuildSeriesPaths(
                        resources.SecondaryScratch.AsSpan(0, secondaryCount),
                        capacity,
                        plotLeft,
                        plotTop,
                        plotWidth,
                        plotHeight,
                        plotBottom,
                        effectiveMax,
                        resources.SecondaryLinePath,
                        resources.SecondaryFillPath,
                        buildFill: isFilledOverlay);

                    if (isFilledOverlay)
                    {
                        var overlayAlpha = renderParams.IsDarkTheme ? (byte)0x61 : (byte)0x57;
                        resources.SecondaryFillPaint.Color = strokeSk.WithAlpha(overlayAlpha);
                        canvas.DrawPath(resources.SecondaryFillPath, resources.SecondaryFillPaint);

                        resources.SecondaryStrokePaint.PathEffect = null;
                        resources.SecondaryStrokePaint.Color = strokeSk.WithAlpha(0xCC);
                        resources.SecondaryStrokePaint.StrokeWidth = 1.0f;
                        canvas.DrawPath(resources.SecondaryLinePath, resources.SecondaryStrokePaint);
                    }
                    else
                    {
                        resources.SecondaryStrokePaint.PathEffect = resources.DashEffect;
                        resources.SecondaryStrokePaint.Color = strokeSk;
                        resources.SecondaryStrokePaint.StrokeWidth = renderParams.IsSparkline ? 1.15f : 1.5f;
                        canvas.DrawPath(resources.SecondaryLinePath, resources.SecondaryStrokePaint);
                    }
                }

                // 4. Outer crisp 1px snapped border
                var borderAlpha = renderParams.IsSparkline
                    ? (byte)0x80
                    : renderParams.IsDarkTheme ? (byte)0x8C : (byte)0x73;
                resources.BorderPaint.Color = strokeSk.WithAlpha(borderAlpha);
                resources.BorderPaint.StrokeWidth = onePx;
                canvas.DrawRect(plotLeft, plotTop, plotWidth, plotHeight, resources.BorderPaint);

                // 5. Interactive hover crosshair + Fluent pill badge
                if (renderParams.ShowCrosshair && primaryCount > 0 && plotWidth > 40f && plotHeight > 32f)
                {
                    DrawHoverCrosshair(
                        canvas,
                        resources.PrimaryScratch.AsSpan(0, primaryCount),
                        secondaryCount > 0 ? resources.SecondaryScratch.AsSpan(0, secondaryCount) : ReadOnlySpan<float>.Empty,
                        capacity,
                        plotLeft,
                        plotTop,
                        plotRight,
                        plotBottom,
                        plotWidth,
                        plotHeight,
                        effectiveMax,
                        strokeSk,
                        scale,
                        invScale,
                        halfPx,
                        onePx);
                }

                canvas.Restore();
            }
        }

        private void DrawHoverCrosshair(
            SKCanvas canvas,
            ReadOnlySpan<float> primary,
            ReadOnlySpan<float> secondary,
            int capacity,
            float plotLeft,
            float plotTop,
            float plotRight,
            float plotBottom,
            float plotWidth,
            float plotHeight,
            float effectiveMax,
            SKColor strokeSk,
            float scale,
            float invScale,
            float halfPx,
            float onePx)
        {
            var intervals = Math.Max(1, capacity - 1);
            var clampedX = Math.Clamp((float)renderParams.HoverPoint.X, plotLeft, plotRight);
            var ratio = (clampedX - plotLeft) / plotWidth;
            var slot = Math.Clamp((int)MathF.Round(ratio * intervals), 0, intervals);

            var startSlot = capacity - primary.Length;
            var sampleIdx = slot - startSlot;
            if (sampleIdx < 0 || sampleIdx >= primary.Length)
            {
                return;
            }

            var value = primary[sampleIdx];
            if (!float.IsFinite(value))
            {
                return;
            }

            var sampleX = (MathF.Floor((plotLeft + (plotWidth * slot / intervals)) * scale) * invScale) + halfPx;
            var normalized = Math.Clamp(value / effectiveMax, 0f, 1f);
            var sampleY = plotBottom - (normalized * plotHeight);

            // Vertical hairline crosshair
            resources.CrosshairPaint.Color = renderParams.IsDarkTheme
                ? new SKColor(0xFF, 0xFF, 0xFF, 0x55)
                : new SKColor(0x00, 0x00, 0x00, 0x45);
            resources.CrosshairPaint.StrokeWidth = onePx;
            canvas.DrawLine(sampleX, plotTop, sampleX, plotBottom, resources.CrosshairPaint);

            // Highlight dot
            resources.DotPaint.Color = strokeSk;
            resources.DotHaloPaint.Color = renderParams.IsDarkTheme ? new SKColor(0x20, 0x20, 0x20, 0xEE) : SKColors.White;
            canvas.DrawCircle(sampleX, sampleY, 3.5f, resources.DotPaint);
            canvas.DrawCircle(sampleX, sampleY, 3.5f, resources.DotHaloPaint);

            // Pill badge text
            var samplesAgo = intervals - slot;
            var timeLabel = samplesAgo == 0 ? "0s" : $"-{samplesAgo}s";
            var valStr = FormatBadgeValue(value, renderParams.UnitSuffix);

            string badgeText;
            if (!secondary.IsEmpty && renderParams.SecondaryStyle != ChartSecondaryStyle.None)
            {
                var secStartSlot = capacity - secondary.Length;
                var secIdx = slot - secStartSlot;
                if (secIdx >= 0 && secIdx < secondary.Length && float.IsFinite(secondary[secIdx]))
                {
                    var secStr = FormatBadgeValue(secondary[secIdx], renderParams.UnitSuffix);
                    badgeText = $"{timeLabel}  {valStr} / {secStr}";
                }
                else
                {
                    badgeText = $"{timeLabel}  {valStr}";
                }
            }
            else
            {
                badgeText = $"{timeLabel}  {valStr}";
            }

            var textWidth = resources.BadgeFont.MeasureText(badgeText);
            var metrics = resources.BadgeFont.Metrics;
            var textHeight = metrics.Descent - metrics.Ascent;
            const float padX = 7f;
            const float padY = 4f;
            var pillW = textWidth + (padX * 2f);
            var pillH = textHeight + (padY * 2f);

            var pillX = sampleX + 8f;
            if (pillX + pillW > plotRight - 4f)
            {
                pillX = sampleX - pillW - 8f;
            }

            pillX = Math.Clamp(pillX, plotLeft + 4f, MathF.Max(plotLeft + 4f, plotRight - pillW - 4f));
            var pillY = Math.Clamp(sampleY - (pillH * 0.5f), plotTop + 4f, MathF.Max(plotTop + 4f, plotBottom - pillH - 4f));

            var pillRect = new SKRect(pillX, pillY, pillX + pillW, pillY + pillH);
            resources.BadgeBgPaint.Color = renderParams.IsDarkTheme
                ? new SKColor(0x2C, 0x2C, 0x2C, 0xEC)
                : new SKColor(0xFA, 0xFA, 0xFA, 0xF2);
            resources.BadgeBorderPaint.Color = renderParams.IsDarkTheme
                ? new SKColor(0xFF, 0xFF, 0xFF, 0x28)
                : new SKColor(0x00, 0x00, 0x00, 0x22);
            resources.BadgeTextPaint.Color = renderParams.IsDarkTheme
                ? SKColors.White
                : new SKColor(0x1A, 0x1A, 0x1A, 0xFF);

            canvas.DrawRoundRect(pillRect, 4f, 4f, resources.BadgeBgPaint);
            canvas.DrawRoundRect(pillRect, 4f, 4f, resources.BadgeBorderPaint);

            var baselineY = pillY + padY - metrics.Ascent;
            canvas.DrawText(badgeText, pillX + padX, baselineY, resources.BadgeFont, resources.BadgeTextPaint);
        }

        private static string FormatBadgeValue(float value, string unitSuffix)
        {
            var formatted = value >= 100f
                ? value.ToString("F0", CultureInfo.CurrentUICulture)
                : value.ToString("F1", CultureInfo.CurrentUICulture);
            return string.IsNullOrEmpty(unitSuffix) ? formatted : $"{formatted}{unitSuffix}";
        }

        private static void BuildSeriesPaths(
            ReadOnlySpan<float> samples,
            int capacity,
            float plotLeft,
            float plotTop,
            float plotWidth,
            float plotHeight,
            float plotBottom,
            float effectiveMax,
            SKPath linePath,
            SKPath fillPath,
            bool buildFill)
        {
            linePath.Rewind();
            if (buildFill)
            {
                fillPath.Rewind();
            }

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
                    if (inSegment && buildFill)
                    {
                        fillPath.LineTo(lastX, plotBottom);
                        fillPath.LineTo(segStartX, plotBottom);
                        fillPath.Close();
                    }

                    inSegment = false;
                    continue;
                }

                var slot = startSlot + i;
                var x = plotLeft + (plotWidth * slot / intervals);
                var normalized = Math.Clamp(v / effectiveMax, 0f, 1f);
                var y = plotTop + ((1f - normalized) * plotHeight);

                if (!inSegment)
                {
                    linePath.MoveTo(x, y);
                    if (buildFill)
                    {
                        fillPath.MoveTo(x, y);
                    }

                    segStartX = x;
                    inSegment = true;
                }
                else
                {
                    linePath.LineTo(x, y);
                    if (buildFill)
                    {
                        fillPath.LineTo(x, y);
                    }
                }

                lastX = x;
            }

            if (inSegment && buildFill)
            {
                fillPath.LineTo(lastX, plotBottom);
                fillPath.LineTo(segStartX, plotBottom);
                fillPath.Close();
            }
        }

        private void RenderFallback(ImmediateDrawingContext context)
        {
            var bounds = renderParams.Bounds;
            var width = bounds.Width;
            var height = bounds.Height;
            if (width <= 1.0 || height <= 1.0)
            {
                return;
            }

            var capacity = primarySeries?.Capacity ?? secondarySeries?.Capacity ?? RingSeries.DefaultCapacity;
            var primaryBuffer = new float[capacity];
            var primaryCount = 0;
            ulong tickIndex = 0;

            if (primarySeries is not null)
            {
                primaryCount = primarySeries.CopyTo(primaryBuffer, out tickIndex);
            }

            var strokeColor = renderParams.StrokeColor;
            var effectiveMax = Math.Max(1e-6, renderParams.EffectiveMax);

            // Grid fallback
            if (renderParams.ShowGrid)
            {
                var gridAlpha = renderParams.IsDarkTheme ? (byte)0x29 : (byte)0x24;
                var gridPen = new ImmutablePen(
                    new ImmutableSolidColorBrush(Color.FromArgb(gridAlpha, strokeColor.R, strokeColor.G, strokeColor.B)),
                    1.0);

                for (var r = 1; r < renderParams.GridRows; r++)
                {
                    var y = height * r / renderParams.GridRows;
                    context.DrawLine(gridPen, new Point(0, y), new Point(width, y));
                }

                var intervals = Math.Max(1, capacity - 1);
                var stepSamples = Math.Max(1, intervals / renderParams.GridColumns);
                var phase = (int)(tickIndex % (ulong)stepSamples);

                for (var s = phase; s < intervals; s += stepSamples)
                {
                    if (s == 0)
                    {
                        continue;
                    }

                    var x = width * (1.0 - ((double)s / intervals));
                    context.DrawLine(gridPen, new Point(x, 0), new Point(x, height));
                }
            }

            // Primary polyline fallback
            if (primaryCount > 1)
            {
                var linePen = new ImmutablePen(
                    new ImmutableSolidColorBrush(strokeColor),
                    renderParams.IsSparkline ? 1.25 : 1.5);

                var intervals = Math.Max(1, capacity - 1);
                var startSlot = capacity - primaryCount;
                Point? prev = null;

                for (var i = 0; i < primaryCount; i++)
                {
                    var v = primaryBuffer[i];
                    if (!float.IsFinite(v))
                    {
                        prev = null;
                        continue;
                    }

                    var x = width * (startSlot + i) / intervals;
                    var y = height * (1.0 - Math.Clamp(v / effectiveMax, 0.0, 1.0));
                    var pt = new Point(x, y);
                    if (prev is { } p)
                    {
                        context.DrawLine(linePen, p, pt);
                    }

                    prev = pt;
                }
            }

            // Secondary polyline fallback
            if (secondarySeries is not null && renderParams.SecondaryStyle != ChartSecondaryStyle.None)
            {
                var secBuffer = new float[capacity];
                var secCount = secondarySeries.CopyTo(secBuffer);
                if (secCount > 1)
                {
                    var dashStyle = renderParams.SecondaryStyle == ChartSecondaryStyle.DashedLine
                        ? new ImmutableDashStyle([4.0, 3.0], 0.0)
                        : null;
                    var secPen = new ImmutablePen(
                        new ImmutableSolidColorBrush(strokeColor),
                        1.25,
                        dashStyle);

                    var intervals = Math.Max(1, capacity - 1);
                    var startSlot = capacity - secCount;
                    Point? prev = null;

                    for (var i = 0; i < secCount; i++)
                    {
                        var v = secBuffer[i];
                        if (!float.IsFinite(v))
                        {
                            prev = null;
                            continue;
                        }

                        var x = width * (startSlot + i) / intervals;
                        var y = height * (1.0 - Math.Clamp(v / effectiveMax, 0.0, 1.0));
                        var pt = new Point(x, y);
                        if (prev is { } p)
                        {
                            context.DrawLine(secPen, p, pt);
                        }

                        prev = pt;
                    }
                }
            }

            // Border fallback
            var borderAlpha = renderParams.IsSparkline ? (byte)0x80 : (byte)0x78;
            var borderPen = new ImmutablePen(
                new ImmutableSolidColorBrush(Color.FromArgb(borderAlpha, strokeColor.R, strokeColor.G, strokeColor.B)),
                1.0);
            context.DrawRectangle(null, borderPen, new Rect(0.5, 0.5, width - 1.0, height - 1.0));
        }

        private static SKColor ToSkColor(Color c) => new(c.R, c.G, c.B, c.A);
    }
}
