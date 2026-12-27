using System.Globalization;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using CtrlShiftEsc.UI.Controls;
using CtrlShiftEsc.UI.Localization;

namespace CtrlShiftEsc.UI.ViewModels;

public enum PerformanceSubsystemKind
{
    Cpu = 0,
    Memory = 1,
    Disk = 2,
    Network = 3,
    Gpu = 4,
}

public sealed partial class PerformanceTileViewModel : ObservableObject
{
    public PerformanceTileViewModel(
        string id,
        PerformanceSubsystemKind kind,
        RingSeries sparklineSeries,
        RingSeries? secondarySeries = null)
    {
        Id = id;
        Kind = kind;
        SparklineSeries = sparklineSeries;
        SecondarySparklineSeries = secondarySeries;
    }

    public string Id { get; }
    public PerformanceSubsystemKind Kind { get; }
    public RingSeries SparklineSeries { get; }
    public RingSeries? SecondarySparklineSeries { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActivityTooltip))]
    private string _title = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SubtitleTooltip))]
    private string _subtitleLine1 = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SubtitleTooltip))]
    private string _subtitleLine2 = string.Empty;

    public string SubtitleTooltip => string.IsNullOrWhiteSpace(SubtitleLine2)
        ? SubtitleLine1
        : $"{SubtitleLine1}\n{SubtitleLine2}";

    public string ActivityTooltip => string.IsNullOrWhiteSpace(Title)
        ? string.Empty
        : string.Format(
            CultureInfo.CurrentUICulture,
            LocalizationService.Instance.GetString("Str.Perf.ActivityTooltip", "{0} Activity"),
            Title);

    [ObservableProperty]
    private Color _strokeColor = Color.Parse("#FF006F91");

    [ObservableProperty]
    private Color _fillColor = Color.Parse("#4D38BFEF");

    [ObservableProperty]
    private IBrush _strokeBrush = new ImmutableSolidColorBrush(Color.Parse("#FF006F91"));

    [ObservableProperty]
    private ChartSecondaryStyle _secondaryStyle = ChartSecondaryStyle.None;

    [ObservableProperty]
    private double _maxValue = 100.0;

    [ObservableProperty]
    private bool _autoScale;

    [ObservableProperty]
    private bool _isSelected;

    partial void OnStrokeColorChanged(Color value)
    {
        StrokeBrush = new ImmutableSolidColorBrush(value);
    }
}
