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
using CtrlShiftEsc.UI.Localization;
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

    private static readonly Color DefaultBorderColor = Color.Parse("#FF757575");
    private static readonly Color DefaultLightGridColor = Color.Parse("#FFEBEBEB");
    private static readonly Color DefaultDarkGridColor = Color.Parse("#FF2C2C2C");
    private static readonly Color DefaultLightCanvasColor = Color.Parse("#FFFFFFFF");
    private static readonly Color DefaultDarkMainCanvasColor = Color.Parse("#FF191919");
    private static readonly Color DefaultDarkSparklineCanvasColor = Color.Parse("#FF292929");

    public static readonly StyledProperty<RingSeries?> PrimarySeriesProperty =
        AvaloniaProperty.Register<TelemetryChartControl, RingSeries?>(nameof(PrimarySeries));

    public static readonly StyledProperty<RingSeries?> SecondarySeriesProperty =
        AvaloniaProperty.Register<TelemetryChartControl, RingSeries?>(nameof(SecondarySeries));

    public static readonly StyledProperty<Color> StrokeColorProperty =
        AvaloniaProperty.Register<TelemetryChartControl, Color>(nameof(StrokeColor), Color.Parse("#FF006F91"));

    public static readonly StyledProperty<Color> FillColorProperty =
        AvaloniaProperty.Register<TelemetryChartControl, Color>(nameof(FillColor), Color.FromArgb(0x4D, 0x38, 0xBF, 0xEF));

    public static readonly StyledProperty<Color> BorderColorProperty =
        AvaloniaProperty.Register<TelemetryChartControl, Color>(nameof(BorderColor), DefaultBorderColor);

    public static readonly StyledProperty<Color> GridColorProperty =
        AvaloniaProperty.Register<TelemetryChartControl, Color>(nameof(GridColor), DefaultLightGridColor);

    public static readonly StyledProperty<IBrush?> BackgroundProperty =
        AvaloniaProperty.Register<TelemetryChartControl, IBrush?>(nameof(Background));

    public static readonly StyledProperty<ChartSecondaryStyle> SecondaryStyleProperty =
        AvaloniaProperty.Register<TelemetryChartControl, ChartSecondaryStyle>(nameof(SecondaryStyle), ChartSecondaryStyle.None);

    public static readonly StyledProperty<double> MaxValueProperty =
        AvaloniaProperty.Register<TelemetryChartControl, double>(nameof(MaxValue), 100.0);

    public static readonly StyledProperty<bool> AutoScaleProperty =
        AvaloniaProperty.Register<TelemetryChartControl, bool>(nameof(AutoScale), false);

    public static readonly StyledProperty<bool> ShowTopScaleLineProperty =
        AvaloniaProperty.Register<TelemetryChartControl, bool>(nameof(ShowTopScaleLine), false);

    public static readonly StyledProperty<int> GridColumnsProperty =
        AvaloniaProperty.Register<TelemetryChartControl, int>(nameof(GridColumns), 15);

    public static readonly StyledProperty<int> GridRowsProperty =
        AvaloniaProperty.Register<TelemetryChartControl, int>(nameof(GridRows), 10);

    public static readonly StyledProperty<bool> ShowGridProperty =
        AvaloniaProperty.Register<TelemetryChartControl, bool>(nameof(ShowGrid), true);

    public static readonly StyledProperty<bool> IsSparklineProperty =
        AvaloniaProperty.Register<TelemetryChartControl, bool>(nameof(IsSparkline), false);

    public static readonly StyledProperty<string> UnitSuffixProperty =
        AvaloniaProperty.Register<TelemetryChartControl, string>(nameof(UnitSuffix), "%");

    public static readonly StyledProperty<bool> ShowHoverCrosshairProperty =
        AvaloniaProperty.Register<TelemetryChartControl, bool>(nameof(ShowHoverCrosshair), false);

    public static readonly StyledProperty<string> SeriesTitleProperty =
        AvaloniaProperty.Register<TelemetryChartControl, string>(nameof(SeriesTitle), string.Empty);

    public static readonly StyledProperty<double> SampleIntervalSecondsProperty =
        AvaloniaProperty.Register<TelemetryChartControl, double>(nameof(SampleIntervalSeconds), 1.0);

    public static readonly DirectProperty<TelemetryChartControl, double> EffectiveMaxValueProperty =
        AvaloniaProperty.RegisterDirect<TelemetryChartControl, double>(
            nameof(EffectiveMaxValue),
            o => o.EffectiveMaxValue);

    private SkiaChartResources? _resources;
    private Point _hoverPoint;
    private bool _isPointerOver;
    private int _lastHoverSlot = -1;
    private long _lastAutomationUpdateTimestamp;
    private double _effectiveMaxValue = 100.0;
    private Color? _cachedThemeGridColor;
    private ulong _lastSparklinePrimaryVersion = ulong.MaxValue;
    private ulong _lastSparklineSecondaryVersion = ulong.MaxValue;

    static TelemetryChartControl()
    {
        AffectsRender<TelemetryChartControl>(
            PrimarySeriesProperty,
            SecondarySeriesProperty,
            StrokeColorProperty,
            FillColorProperty,
            BorderColorProperty,
            GridColorProperty,
            BackgroundProperty,
            SecondaryStyleProperty,
            MaxValueProperty,
            AutoScaleProperty,
            ShowTopScaleLineProperty,
            GridColumnsProperty,
            GridRowsProperty,
            ShowGridProperty,
            IsSparklineProperty,
            UnitSuffixProperty,
            ShowHoverCrosshairProperty,
            SampleIntervalSecondsProperty);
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

    public IBrush? Background
    {
        get => GetValue(BackgroundProperty);
        set => SetValue(BackgroundProperty, value);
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

    public bool ShowTopScaleLine
    {
        get => GetValue(ShowTopScaleLineProperty);
        set => SetValue(ShowTopScaleLineProperty, value);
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

    public double SampleIntervalSeconds
    {
        get => GetValue(SampleIntervalSecondsProperty);
        set => SetValue(SampleIntervalSecondsProperty, value);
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
        if (!IsEffectivelyVisible)
        {
            return;
        }

        // Idle sidebar sparklines (no scrolling grid) with unchanged flat samples skip repaint completely.
        if (IsSparkline && !ShowGrid)
        {
            ulong primaryVer = PrimarySeries?.ContentVersion ?? 0;
            ulong secondaryVer = SecondaryStyle != ChartSecondaryStyle.None
                ? (SecondarySeries?.ContentVersion ?? 0)
                : 0;
            if (primaryVer == _lastSparklinePrimaryVersion && secondaryVer == _lastSparklineSecondaryVersion)
            {
                return;
            }

            _lastSparklinePrimaryVersion = primaryVer;
            _lastSparklineSecondaryVersion = secondaryVer;
        }

        UpdateEffectiveMaxValue();
        InvalidateVisual();
        if (IsFocused || _isPointerOver)
        {
            UpdateAutomationNameIfDue(force: false);
        }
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
        _cachedThemeGridColor = null;
        _lastSparklinePrimaryVersion = ulong.MaxValue;
        _lastSparklineSecondaryVersion = ulong.MaxValue;
        UpdateEffectiveMaxValue();
        UpdateAutomationNameIfDue(force: true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        _cachedThemeGridColor = null;
        _isPointerOver = false;
        _lastHoverSlot = -1;
        base.OnDetachedFromVisualTree(e);

        var res = Interlocked.Exchange(ref _resources, null);
        res?.Dispose();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if ((change.Property == ShowHoverCrosshairProperty && !change.GetNewValue<bool>()) ||
            (change.Property == IsSparklineProperty && change.GetNewValue<bool>()) ||
            (change.Property == IsVisibleProperty && !change.GetNewValue<bool>()))
        {
            _isPointerOver = false;
            _lastHoverSlot = -1;
        }

        if (change.Property == PrimarySeriesProperty ||
            change.Property == SecondarySeriesProperty ||
            change.Property == MaxValueProperty ||
            change.Property == AutoScaleProperty ||
            change.Property == SecondaryStyleProperty ||
            change.Property == IsSparklineProperty ||
            change.Property == ShowGridProperty)
        {
            _lastSparklinePrimaryVersion = ulong.MaxValue;
            _lastSparklineSecondaryVersion = ulong.MaxValue;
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

        Point pos = e.GetPosition(this);
        bool wasOver = _isPointerOver;
        _hoverPoint = pos;
        _isPointerOver = true;

        int capacity = PrimarySeries?.Capacity ?? SecondarySeries?.Capacity ?? RingSeries.DefaultCapacity;
        int intervals = Math.Max(1, capacity - 1);
        double plotWidth = Math.Max(1.0, Bounds.Width - 1.0);
        double ratio = Math.Clamp(pos.X / plotWidth, 0.0, 1.0);
        int slot = Math.Clamp((int)Math.Round(ratio * intervals), 0, intervals);

        if (!wasOver || slot != _lastHoverSlot)
        {
            _lastHoverSlot = slot;
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);

        if (_isPointerOver)
        {
            _isPointerOver = false;
            _lastHoverSlot = -1;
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
        var configuredMax = double.IsFinite(MaxValue) && MaxValue > 0 ? MaxValue : 100.0;
        var effectiveMax = UpdateEffectiveMaxValue();
        var isDark = ActualThemeVariant == ThemeVariant.Dark;
        var effectiveBackground = ResolveBackgroundColor(isDark);
        var showGrid = ShowGrid && !IsSparkline;
        var effectiveGridColor = showGrid ? ResolveGridColor(isDark) : default;

        var effectiveColumns = !IsSet(GridColumnsProperty)
            ? Math.Clamp((int)Math.Round(bounds.Width / 42.0), 4, 24)
            : Math.Max(1, GridColumns);
        var effectiveRows = !IsSet(GridRowsProperty) && bounds.Height < 100.0
            ? 5
            : Math.Max(1, GridRows);

        var renderParams = new ChartRenderParams(
            bounds,
            StrokeColor,
            FillColor,
            BorderColor,
            effectiveGridColor,
            effectiveBackground,
            SecondaryStyle,
            effectiveMax,
            ShowTopScaleLine && AutoScale && effectiveMax > configuredMax * 1.001,
            effectiveColumns,
            effectiveRows,
            showGrid,
            IsSparkline,
            !IsSparkline && ShowHoverCrosshair && _isPointerOver,
            _hoverPoint,
            UnitSuffix ?? string.Empty,
            double.IsFinite(SampleIntervalSeconds) && SampleIntervalSeconds > 0 ? SampleIntervalSeconds : 1.0,
            isDark);

        context.Custom(new ChartDrawOperation(resources, PrimarySeries, SecondarySeries, renderParams));
    }

    private Color ResolveBackgroundColor(bool isDark)
    {
        if (Background is ISolidColorBrush solid)
        {
            var c = solid.Color;
            var a = (byte)Math.Round(c.A * Math.Clamp(solid.Opacity, 0.0, 1.0));
            return Color.FromArgb(a, c.R, c.G, c.B);
        }

        if (!isDark)
        {
            return DefaultLightCanvasColor;
        }

        return IsSparkline ? DefaultDarkSparklineCanvasColor : DefaultDarkMainCanvasColor;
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
        _lastSparklinePrimaryVersion = ulong.MaxValue;
        _lastSparklineSecondaryVersion = ulong.MaxValue;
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
        Color BorderColor,
        Color GridColor,
        Color BackgroundColor,
        ChartSecondaryStyle SecondaryStyle,
        double EffectiveMax,
        bool ShowTopScaleLine,
        int GridColumns,
        int GridRows,
        bool ShowGrid,
        bool IsSparkline,
        bool ShowCrosshair,
        Point HoverPoint,
        string UnitSuffix,
        double SampleIntervalSeconds,
        bool IsDarkTheme);

    private sealed class SkiaChartResources : IDisposable
    {
        public readonly Lock Sync = new();
        public readonly SKPath GridPath = new();
        public readonly SKPath PrimaryLinePath = new();
        public readonly SKPath PrimaryFillPath = new();
        public readonly SKPath SecondaryLinePath = new();
        public readonly SKPath SecondaryFillPath = new();

        public readonly SKPaint BackgroundPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = false };
        public readonly SKPaint GridPaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = false };
        public readonly SKPaint ScaleLinePaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = false };
        public readonly SKPaint BorderPaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = false };
        public readonly SKPaint PrimaryStrokePaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round };
        public readonly SKPaint PrimaryFillPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
        public readonly SKPaint SecondaryStrokePaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeJoin = SKStrokeJoin.Miter, StrokeCap = SKStrokeCap.Butt };
        public readonly SKPaint SecondaryFillPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
        public readonly SKPaint CrosshairPaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = false };
        public readonly SKPaint DotPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
        public readonly SKPaint DotHaloPaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeWidth = 1f };
        public readonly SKPaint BadgeBgPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
        public readonly SKPaint BadgeBorderPaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeWidth = 1f };
        public readonly SKPaint BadgeTextPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };

        public readonly SKPathEffect DashEffect = SKPathEffect.CreateDash([1.5f, 1.0f], 0f);
        public readonly SKFont BadgeFontLatin = new(SkiaChartPrimitives.LatinTypeface, 11f) { Subpixel = true };
        public readonly SKFont BadgeFontCjk = new(SkiaChartPrimitives.LatinTypeface, 11f) { Subpixel = true };
        public readonly SKFont ScaleRefFontLatin = new(SkiaChartPrimitives.LatinTypeface, 10.5f) { Subpixel = true };
        public readonly SKFont ScaleRefFontCjk = new(SkiaChartPrimitives.LatinTypeface, 10.5f) { Subpixel = true };
        private string? _syncedFontLangCode;

        public void SyncLocaleFonts(string? langCode)
        {
            if (string.Equals(_syncedFontLangCode, langCode, StringComparison.Ordinal))
            {
                return;
            }

            _syncedFontLangCode = langCode;
            SKTypeface tf = SkiaChartPrimitives.ResolveTypefaceForLanguage(langCode);
            BadgeFontCjk.Typeface = tf;
            ScaleRefFontCjk.Typeface = tf;
            CachedScaleRefFont = null;
        }

        public float[] PrimaryScratch = new float[RingSeries.DefaultCapacity];
        public float[] SecondaryScratch = new float[RingSeries.DefaultCapacity];

        // Cached scale-reference text & width (invalidated only when effectiveMax, UnitSuffix, or UI culture changes)
        public double CachedScaleRefMax = double.NaN;
        public string? CachedScaleRefUnit;
        public CultureInfo? CachedScaleRefCulture;
        public string CachedScaleRefLabel = string.Empty;
        public float CachedScaleRefWidth;
        public SKFont? CachedScaleRefFont;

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

        public void Dispose()
        {
            lock (Sync)
            {
                if (IsDisposed)
                {
                    return;
                }

                IsDisposed = true;

                GridPath.Dispose();
                PrimaryLinePath.Dispose();
                PrimaryFillPath.Dispose();
                SecondaryLinePath.Dispose();
                SecondaryFillPath.Dispose();

                BackgroundPaint.Dispose();
                GridPaint.Dispose();
                ScaleLinePaint.PathEffect = null;
                ScaleLinePaint.Dispose();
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
                BadgeFontLatin.Dispose();
                BadgeFontCjk.Dispose();
                ScaleRefFontLatin.Dispose();
                ScaleRefFontCjk.Dispose();
            }
        }
    }

    private sealed class ChartDrawOperation(
        SkiaChartResources resources,
        RingSeries? primarySeries,
        RingSeries? secondarySeries,
        ChartRenderParams renderParams) : ICustomDrawOperation
    {
        private static readonly ImmutableDashStyle SecondaryDashStyle = new([1.5, 1.0], 0.0);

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
            ReferenceEquals(primarySeries, op._primaryRef) &&
            ReferenceEquals(secondarySeries, op._secondaryRef) &&
            _primaryTick == op._primaryTick &&
            _secondaryTick == op._secondaryTick &&
            renderParams == op._paramsRef;

        private SkiaChartResources _resourcesRef => resources;
        private RingSeries? _primaryRef => primarySeries;
        private RingSeries? _secondaryRef => secondarySeries;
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

                var matrix = canvas.TotalMatrix;
                SkiaChartPrimitives.GetAxisTransform(
                    in matrix,
                    out var scaleX,
                    out var invScaleX,
                    out var transX,
                    out var scaleY,
                    out var invScaleY,
                    out var transY);
                var onePx = MathF.Min(invScaleX, invScaleY);

                var plotLeft = SkiaChartPrimitives.SnapCenter(0f, scaleX, invScaleX, transX);
                var plotTop = SkiaChartPrimitives.SnapCenter(0f, scaleY, invScaleY, transY);
                var plotRight = SkiaChartPrimitives.SnapCenter(width - invScaleX, scaleX, invScaleX, transX);
                var plotBottom = SkiaChartPrimitives.SnapCenter(height - invScaleY, scaleY, invScaleY, transY);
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

                var strokeSk = SkiaChartPrimitives.ToSkColor(renderParams.StrokeColor).WithAlpha(0xFF);
                var fillSk = SkiaChartPrimitives.ToSkColor(renderParams.FillColor);
                var borderSk = SkiaChartPrimitives.ToSkColor(renderParams.BorderColor);
                var gridSk = SkiaChartPrimitives.ToSkColor(renderParams.GridColor);
                var bgSk = SkiaChartPrimitives.ToSkColor(renderParams.BackgroundColor);
                var effectiveMax = (float)Math.Max(1e-6, renderParams.EffectiveMax);

                canvas.Save();
                canvas.ClipRect(new SKRect(0f, 0f, width, height));

                // 0. Opaque Win11 25H2 ChartView canvas background
                resources.BackgroundPaint.Color = bgSk;
                canvas.DrawRect(0f, 0f, width, height, resources.BackgroundPaint);

                var drawTopScaleLine = renderParams.ShowTopScaleLine && !renderParams.IsSparkline && plotHeight >= 16f;
                var topScaleY = drawTopScaleLine
                    ? SkiaChartPrimitives.SnapCenter(plotTop + (plotHeight * 0.10f) - invScaleY, scaleY, invScaleY, transY)
                    : 0f;

                // 1. Batched crisp 1px physical-pixel-aligned neutral gray gridlines
                if (renderParams.ShowGrid)
                {
                    resources.GridPaint.Color = gridSk;
                    resources.GridPaint.StrokeWidth = onePx;
                    resources.GridPath.Rewind();

                    var rows = renderParams.GridRows;
                    var scaleCollisionMargin = MathF.Max(1.5f * invScaleY, 1.5f);
                    for (var r = 1; r < rows; r++)
                    {
                        var y = SkiaChartPrimitives.SnapCenter(plotTop + (plotHeight * r / rows), scaleY, invScaleY, transY);
                        if (drawTopScaleLine && MathF.Abs(y - topScaleY) < scaleCollisionMargin)
                        {
                            continue;
                        }

                        resources.GridPath.MoveTo(plotLeft, y);
                        resources.GridPath.LineTo(plotRight, y);
                    }

                    var intervals = Math.Max(1, capacity - 1);
                    float stepSamples = intervals / (float)Math.Max(1, renderParams.GridColumns);
                    float phase = (float)(tickIndex % Math.Max(1UL, (ulong)MathF.Max(1f, MathF.Round(stepSamples))));

                    for (float sampleFromRight = phase; sampleFromRight < intervals; sampleFromRight += stepSamples)
                    {
                        if (sampleFromRight <= 0.01f)
                        {
                            continue;
                        }

                        var ratio = 1f - (sampleFromRight / intervals);
                        var x = SkiaChartPrimitives.SnapCenter(plotLeft + (plotWidth * ratio), scaleX, invScaleX, transX);
                        if (x > plotLeft + invScaleX && x < plotRight - invScaleX)
                        {
                            resources.GridPath.MoveTo(x, plotTop);
                            resources.GridPath.LineTo(x, plotBottom);
                        }
                    }

                    canvas.DrawPath(resources.GridPath, resources.GridPaint);
                }

                // 1b. Horizontal scale reference line at 90% when auto-scaling above baseline floor (100% opaque accent hairline matching Win11)
                if (drawTopScaleLine)
                {
                    resources.ScaleLinePaint.PathEffect = null;
                    resources.ScaleLinePaint.Color = strokeSk;
                    resources.ScaleLinePaint.StrokeWidth = onePx;
                    canvas.DrawLine(plotLeft + onePx, topScaleY, plotRight - onePx, topScaleY, resources.ScaleLinePaint);
                }

                // Crisp Win11 1px physical curves (slight boost on main charts prevents 50% subpixel
                // antialiasing washout on flat horizontal curves like steady Memory usage).
                var seriesStrokeWidth = renderParams.IsSparkline ? onePx : onePx * 1.15f;

                // 2. Primary flat translucent area fill + crisp opaque stroke (gap-aware for float.NaN)
                if (primaryCount > 0 && SkiaChartPrimitives.BuildSeriesPaths(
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
                    buildFill: true,
                    snapY: !renderParams.IsSparkline,
                    scaleY: scaleY,
                    invScaleY: invScaleY,
                    transY: transY))
                {
                    resources.PrimaryFillPaint.Color = fillSk;
                    canvas.DrawPath(resources.PrimaryFillPath, resources.PrimaryFillPaint);

                    resources.PrimaryStrokePaint.Color = strokeSk;
                    resources.PrimaryStrokePaint.StrokeWidth = seriesStrokeWidth;
                    canvas.DrawPath(resources.PrimaryLinePath, resources.PrimaryStrokePaint);
                }

                // 3. Secondary series (CPU kernel deeper fill + fine dashed boundary OR Disk Write / Network Send dense dashed line)
                if (secondaryCount > 0 && renderParams.SecondaryStyle != ChartSecondaryStyle.None)
                {
                    var isFilledOverlay = renderParams.SecondaryStyle == ChartSecondaryStyle.FilledOverlay;
                    if (SkiaChartPrimitives.BuildSeriesPaths(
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
                        buildFill: isFilledOverlay,
                        snapY: !renderParams.IsSparkline,
                        scaleY: scaleY,
                        invScaleY: invScaleY,
                        transY: transY))
                    {
                        if (isFilledOverlay)
                        {
                            resources.SecondaryFillPaint.Color = fillSk.WithAlpha((byte)Math.Min(0x90, fillSk.Alpha + 0x26));
                            canvas.DrawPath(resources.SecondaryFillPath, resources.SecondaryFillPaint);
                        }

                        resources.SecondaryStrokePaint.PathEffect = resources.DashEffect;
                        resources.SecondaryStrokePaint.Color = strokeSk;
                        resources.SecondaryStrokePaint.StrokeWidth = onePx;
                        canvas.DrawPath(resources.SecondaryLinePath, resources.SecondaryStrokePaint);
                    }
                }

                // 3b. Top-right scale reference label (above the 90% line on tall charts like Network, below on short Disk transfer charts; no halo box)
                if (drawTopScaleLine && !renderParams.IsSparkline && plotWidth > 120f && plotHeight >= 48f)
                {
                    var culture = CultureInfo.CurrentUICulture;
                    resources.SyncLocaleFonts(LocalizationService.Instance.ResolvedLanguageCode);
                    string refLabel;
                    SKFont refFont;
                    float labelWidth;
                    if (resources.CachedScaleRefFont is not null &&
                        resources.CachedScaleRefMax == effectiveMax &&
                        string.Equals(resources.CachedScaleRefUnit, renderParams.UnitSuffix, StringComparison.Ordinal) &&
                        Equals(resources.CachedScaleRefCulture, culture))
                    {
                        refLabel = resources.CachedScaleRefLabel;
                        refFont = resources.CachedScaleRefFont;
                        labelWidth = resources.CachedScaleRefWidth;
                    }
                    else
                    {
                        var refValue = effectiveMax * 0.9;
                        refLabel = FormatScaleReferenceValue(refValue, renderParams.UnitSuffix);
                        refFont = SkiaChartPrimitives.SelectFont(refLabel, resources.ScaleRefFontLatin, resources.ScaleRefFontCjk);
                        labelWidth = refFont.MeasureText(refLabel);
                        resources.CachedScaleRefMax = effectiveMax;
                        resources.CachedScaleRefUnit = renderParams.UnitSuffix;
                        resources.CachedScaleRefCulture = culture;
                        resources.CachedScaleRefLabel = refLabel;
                        resources.CachedScaleRefFont = refFont;
                        resources.CachedScaleRefWidth = labelWidth;
                    }

                    var fm = refFont.Metrics;
                    var labelHeight = fm.Descent - fm.Ascent;
                    var labelX = plotRight - labelWidth - 4.5f;
                    var placeAbove = (topScaleY - plotTop) >= (labelHeight + 4f);
                    var labelBaseline = placeAbove
                        ? topScaleY - 2.5f - fm.Descent
                        : topScaleY - fm.Ascent + 2.0f;

                    resources.BadgeTextPaint.Color = renderParams.IsDarkTheme
                        ? new SKColor(0xCD, 0xCD, 0xCD, 0xFF)
                        : new SKColor(0x64, 0x64, 0x64, 0xFF);
                    canvas.DrawText(
                        refLabel,
                        labelX,
                        labelBaseline,
                        SKTextAlign.Left,
                        refFont,
                        resources.BadgeTextPaint);
                }

                // 4. Outer crisp 1px pixel-aligned neutral gray border (#757575 in Win11 25H2 Light & Dark)
                resources.BorderPaint.Color = borderSk;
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
                        scaleX,
                        invScaleX,
                        transX,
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
            float scaleX,
            float invScaleX,
            float transX,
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

            var sampleX = SkiaChartPrimitives.SnapCenter(plotLeft + (plotWidth * slot / intervals), scaleX, invScaleX, transX);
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
            resources.DotHaloPaint.Color = renderParams.IsDarkTheme ? new SKColor(0x19, 0x19, 0x19, 0xEE) : SKColors.White;
            canvas.DrawCircle(sampleX, sampleY, 2.75f, resources.DotPaint);
            canvas.DrawCircle(sampleX, sampleY, 2.75f, resources.DotHaloPaint);

            // Pill badge text
            var samplesAgo = intervals - slot;
            var secondsAgo = samplesAgo * renderParams.SampleIntervalSeconds;
            var timeLabel = FormatTimeAgo(secondsAgo);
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

            resources.SyncLocaleFonts(LocalizationService.Instance.ResolvedLanguageCode);
            var badgeFont = SkiaChartPrimitives.SelectFont(badgeText, resources.BadgeFontLatin, resources.BadgeFontCjk);
            var textWidth = badgeFont.MeasureText(badgeText);
            var metrics = badgeFont.Metrics;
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
            canvas.DrawText(badgeText, pillX + padX, baselineY, badgeFont, resources.BadgeTextPaint);
        }

        private static string FormatTimeAgo(double secondsAgo)
        {
            if (secondsAgo <= 0.05)
            {
                return "0s";
            }

            if (secondsAgo >= 60.0)
            {
                int mins = (int)(secondsAgo / 60.0);
                int remSecs = (int)Math.Round(secondsAgo % 60.0);
                if (remSecs == 60)
                {
                    mins++;
                    remSecs = 0;
                }

                return remSecs > 0 ? $"-{mins}m {remSecs}s" : $"-{mins}m";
            }

            return Math.Abs(secondsAgo - Math.Round(secondsAgo)) < 0.05
                ? $"-{Math.Round(secondsAgo):F0}s"
                : $"-{secondsAgo:F1}s";
        }

        private static string FormatScaleReferenceValue(double value, string unitSuffix)
        {
            var culture = CultureInfo.CurrentUICulture;
            string trimmedUnit = unitSuffix.Trim();
            if (trimmedUnit.Equals("MB/s", StringComparison.OrdinalIgnoreCase) ||
                trimmedUnit.Equals("MB/秒", StringComparison.OrdinalIgnoreCase))
            {
                string perSec = trimmedUnit.EndsWith("/秒", StringComparison.Ordinal) ? "/秒" : "/s";
                if (value >= 1024.0)
                {
                    return string.Format(culture, "{0:0.#} GB{1}", value / 1024.0, perSec);
                }

                if (value >= 1.0)
                {
                    return string.Format(culture, "{0:0.#} MB{1}", value, perSec);
                }

                return string.Format(culture, "{0:0} KB{1}", Math.Round(value * 1000.0), perSec);
            }

            if (trimmedUnit.Equals("Kbps", StringComparison.OrdinalIgnoreCase))
            {
                if (value >= 1_000_000.0)
                {
                    return string.Format(culture, "{0:0.#} Gbps", value / 1_000_000.0);
                }

                if (value >= 1_000.0)
                {
                    return string.Format(culture, "{0:0.#} Mbps", value / 1_000.0);
                }

                return string.Format(culture, "{0:0} Kbps", Math.Round(value));
            }

            return FormatBadgeValue((float)value, unitSuffix);
        }

        private static string FormatBadgeValue(float value, string unitSuffix)
        {
            var culture = CultureInfo.CurrentUICulture;
            string trimmedUnit = unitSuffix.Trim();
            if (trimmedUnit.Equals("Kbps", StringComparison.OrdinalIgnoreCase))
            {
                if (value >= 1_000_000f)
                {
                    return string.Format(culture, "{0:0.##} Gbps", value / 1_000_000f);
                }

                if (value >= 1_000f)
                {
                    return string.Format(culture, "{0:0.#} Mbps", value / 1_000f);
                }

                return value < 0.05f ? "0 Kbps" : string.Format(culture, "{0:0.#} Kbps", value);
            }

            if ((trimmedUnit.Equals("MB/s", StringComparison.OrdinalIgnoreCase) || trimmedUnit == "MB/秒") &&
                value > 0f && value < 1f)
            {
                string perSec = trimmedUnit.EndsWith("/秒", StringComparison.Ordinal) ? "/秒" : "/s";
                return string.Format(culture, "{0:0.#} KB{1}", value * 1024f, perSec);
            }

            var formatted = value >= 100f
                ? value.ToString("F0", culture)
                : value.ToString("F1", culture);
            return string.IsNullOrEmpty(unitSuffix) ? formatted : $"{formatted}{unitSuffix}";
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

            float[]? secBuffer = null;
            var secCount = 0;
            if (secondarySeries is not null && renderParams.SecondaryStyle != ChartSecondaryStyle.None)
            {
                secBuffer = new float[capacity];
                secCount = secondarySeries.CopyTo(secBuffer, out var secTick);
                if (primarySeries is null)
                {
                    tickIndex = secTick;
                }
            }

            var opaqueStrokeColor = Color.FromArgb(0xFF, renderParams.StrokeColor.R, renderParams.StrokeColor.G, renderParams.StrokeColor.B);
            var strokeBrush = new ImmutableSolidColorBrush(opaqueStrokeColor);
            var fillBrush = new ImmutableSolidColorBrush(renderParams.FillColor);
            var borderBrush = new ImmutableSolidColorBrush(renderParams.BorderColor);
            var canvasBrush = new ImmutableSolidColorBrush(renderParams.BackgroundColor);
            var gridPen = new ImmutablePen(new ImmutableSolidColorBrush(renderParams.GridColor), 1.0);
            var effectiveMax = Math.Max(1e-6, renderParams.EffectiveMax);

            var plotLeft = 0.5;
            var plotTop = 0.5;
            var plotRight = width - 0.5;
            var plotBottom = height - 0.5;
            var plotWidth = Math.Max(1.0, plotRight - plotLeft);
            var plotHeight = Math.Max(1.0, plotBottom - plotTop);

            using (context.PushClip(new Rect(0, 0, width, height)))
            {
                // 0. Opaque Win11 25H2 ChartView canvas background
                context.FillRectangle(canvasBrush, new Rect(0, 0, width, height));

                var drawTopScaleLine = renderParams.ShowTopScaleLine && plotHeight >= 16.0;
                var topScaleY = drawTopScaleLine
                    ? Math.Floor(plotTop + (plotHeight * 0.10)) + 0.5
                    : 0.0;

                // 1. Crisp 1px pixel-aligned neutral gray gridlines
                if (renderParams.ShowGrid)
                {
                    for (var r = 1; r < renderParams.GridRows; r++)
                    {
                        var y = Math.Floor(plotTop + (plotHeight * r / renderParams.GridRows)) + 0.5;
                        if (drawTopScaleLine && Math.Abs(y - topScaleY) < 1.5)
                        {
                            continue;
                        }

                        context.DrawLine(gridPen, new Point(plotLeft, y), new Point(plotRight, y));
                    }

                    var intervals = Math.Max(1, capacity - 1);
                    double stepSamples = intervals / (double)Math.Max(1, renderParams.GridColumns);
                    double phase = tickIndex % Math.Max(1UL, (ulong)Math.Max(1.0, Math.Round(stepSamples)));

                    for (double s = phase; s < intervals; s += stepSamples)
                    {
                        if (s <= 0.01)
                        {
                            continue;
                        }

                        var x = Math.Floor(plotLeft + (plotWidth * (1.0 - (s / intervals)))) + 0.5;
                        if (x > plotLeft + 1.0 && x < plotRight - 1.0)
                        {
                            context.DrawLine(gridPen, new Point(x, plotTop), new Point(x, plotBottom));
                        }
                    }
                }

                // 1b. Horizontal scale reference line at 90% when auto-scaling above baseline floor
                if (drawTopScaleLine)
                {
                    var scalePen = new ImmutablePen(strokeBrush, 1.0);
                    context.DrawLine(scalePen, new Point(plotLeft + 1.0, topScaleY), new Point(plotRight - 1.0, topScaleY));
                }

                // 2. Primary flat translucent area fill + opaque stroke
                if (primaryCount > 0)
                {
                    DrawFallbackAreaFill(
                        context,
                        primaryBuffer.AsSpan(0, primaryCount),
                        capacity,
                        plotLeft,
                        plotTop,
                        plotWidth,
                        plotHeight,
                        plotBottom,
                        effectiveMax,
                        fillBrush);

                    var linePen = new ImmutablePen(strokeBrush, renderParams.IsSparkline ? 1.0 : 1.25);
                    DrawFallbackPolyline(
                        context,
                        primaryBuffer.AsSpan(0, primaryCount),
                        capacity,
                        plotLeft,
                        plotTop,
                        plotWidth,
                        plotHeight,
                        plotBottom,
                        effectiveMax,
                        linePen);
                }

                // 3. Secondary series (flat translucent overlay OR dashed stroke)
                if (secBuffer is not null && secCount > 0)
                {
                    if (renderParams.SecondaryStyle == ChartSecondaryStyle.FilledOverlay)
                    {
                        DrawFallbackAreaFill(
                            context,
                            secBuffer.AsSpan(0, secCount),
                            capacity,
                            plotLeft,
                            plotTop,
                            plotWidth,
                            plotHeight,
                            plotBottom,
                            effectiveMax,
                            fillBrush);

                        var secPen = new ImmutablePen(strokeBrush, 1.0);
                        DrawFallbackPolyline(
                            context,
                            secBuffer.AsSpan(0, secCount),
                            capacity,
                            plotLeft,
                            plotTop,
                            plotWidth,
                            plotHeight,
                            plotBottom,
                            effectiveMax,
                            secPen);
                    }
                    else
                    {
                        var secPen = new ImmutablePen(
                            strokeBrush,
                            renderParams.IsSparkline ? 1.0 : 1.25,
                            SecondaryDashStyle);
                        DrawFallbackPolyline(
                            context,
                            secBuffer.AsSpan(0, secCount),
                            capacity,
                            plotLeft,
                            plotTop,
                            plotWidth,
                            plotHeight,
                            plotBottom,
                            effectiveMax,
                            secPen);
                    }
                }

                // 4. Crisp 1px pixel-aligned neutral gray outer border (#757575)
                var borderPen = new ImmutablePen(borderBrush, 1.0);
                context.DrawRectangle(null, borderPen, new Rect(0.5, 0.5, width - 1.0, height - 1.0));
            }
        }

        private static void DrawFallbackAreaFill(
            ImmediateDrawingContext context,
            ReadOnlySpan<float> samples,
            int capacity,
            double plotLeft,
            double plotTop,
            double plotWidth,
            double plotHeight,
            double plotBottom,
            double effectiveMax,
            IImmutableBrush fillBrush)
        {
            var intervals = Math.Max(1, capacity - 1);
            var startSlot = capacity - samples.Length;
            var minCol = (int)Math.Floor(plotLeft);
            var maxCol = (int)Math.Floor(plotLeft + plotWidth);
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
                    var anchorLeftX = plotLeft + (plotWidth * (firstSlot - 1) / intervals);
                    var anchorRightX = plotLeft + (plotWidth * firstSlot / intervals);
                    var aColStart = Math.Max(minCol, (int)Math.Floor(anchorLeftX));
                    var aColEnd = Math.Min(maxCol, (int)Math.Floor(anchorRightX));
                    var firstVal = samples[segStart];
                    for (var col = aColStart; col <= aColEnd; col++)
                    {
                        var sampleX = Math.Clamp(col + 0.5, anchorLeftX, anchorRightX);
                        var t = anchorRightX > anchorLeftX ? Math.Clamp((sampleX - anchorLeftX) / (anchorRightX - anchorLeftX), 0.0, 1.0) : 1.0;
                        var value = firstVal * t;
                        var y = plotTop + ((1.0 - Math.Clamp(value / effectiveMax, 0.0, 1.0)) * plotHeight);
                        var h = plotBottom - y;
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

                var segLeftX = plotLeft + (plotWidth * (startSlot + segStart) / intervals);
                var segRightX = plotLeft + (plotWidth * (startSlot + segEnd) / intervals);
                var colStart = Math.Max(minCol, (int)Math.Floor(segLeftX));
                var colEnd = Math.Min(maxCol, (int)Math.Floor(segRightX));

                var cursor = segStart;
                for (var col = colStart; col <= colEnd; col++)
                {
                    var sampleX = Math.Clamp(col + 0.5, segLeftX, segRightX);
                    while (cursor + 1 < segEnd)
                    {
                        var nextX = plotLeft + (plotWidth * (startSlot + cursor + 1) / intervals);
                        if (nextX >= sampleX)
                        {
                            break;
                        }

                        cursor++;
                    }

                    var x0 = plotLeft + (plotWidth * (startSlot + cursor) / intervals);
                    var x1 = plotLeft + (plotWidth * (startSlot + cursor + 1) / intervals);
                    var v0 = samples[cursor];
                    var v1 = samples[cursor + 1];
                    var t = x1 > x0 ? Math.Clamp((sampleX - x0) / (x1 - x0), 0.0, 1.0) : 0.0;
                    var value = v0 + ((v1 - v0) * t);
                    var y = plotTop + ((1.0 - Math.Clamp(value / effectiveMax, 0.0, 1.0)) * plotHeight);
                    var h = plotBottom - y;
                    if (h > 0.0)
                    {
                        context.FillRectangle(fillBrush, new Rect(col, y, 1.0, h));
                    }
                }
            }
        }

        private static void DrawFallbackPolyline(
            ImmediateDrawingContext context,
            ReadOnlySpan<float> samples,
            int capacity,
            double plotLeft,
            double plotTop,
            double plotWidth,
            double plotHeight,
            double plotBottom,
            double effectiveMax,
            ImmutablePen pen)
        {
            var intervals = Math.Max(1, capacity - 1);
            var startSlot = capacity - samples.Length;
            Point? prev = null;
            var hasFinite = false;

            for (var i = 0; i < samples.Length; i++)
            {
                var v = samples[i];
                if (!float.IsFinite(v))
                {
                    prev = null;
                    continue;
                }

                var isLeading = !hasFinite;
                hasFinite = true;
                var slot = startSlot + i;
                var x = plotLeft + (plotWidth * slot / intervals);
                var normalized = Math.Clamp(v / effectiveMax, 0.0, 1.0);
                var y = plotTop + ((1.0 - normalized) * plotHeight);
                var pt = new Point(x, y);
                if (prev is { } p)
                {
                    context.DrawLine(pen, p, pt);
                }
                else if (isLeading && slot > 0 && normalized > 0.0)
                {
                    var anchorX = plotLeft + (plotWidth * (slot - 1) / intervals);
                    context.DrawLine(pen, new Point(anchorX, plotBottom), pt);
                }

                prev = pt;
            }
        }
    }
}
