using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CtrlShiftEsc.Managed.Models;

namespace CtrlShiftEsc.UI.ViewModels;

public enum ProcessRowKind
{
    TierHeader = 0,
    AppGroup = 1,
    Process = 2,
}

public sealed partial class ProcessRowViewModel : ObservableObject
{
    public ProcessRowViewModel(string rowKey, ProcessRowKind kind)
    {
        RowKey = rowKey;
        Kind = kind;
    }

    public string RowKey { get; }
    public ProcessRowKind Kind { get; }

    public bool IsTierHeader => Kind == ProcessRowKind.TierHeader;
    public bool IsAppGroup => Kind == ProcessRowKind.AppGroup;
    public bool IsProcessRow => Kind == ProcessRowKind.Process;
    public bool IsMetricRow => Kind != ProcessRowKind.TierHeader;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAppIcon))]
    [NotifyPropertyChangedFor(nameof(ShowFallbackIcon))]
    private Bitmap? _appIcon;

    public bool HasAppIcon => AppIcon is not null;
    public bool ShowFallbackIcon => IsMetricRow && AppIcon is null;

    [ObservableProperty]
    private double _effectiveRowHeight = 28;

    public string? IconExePath { get; set; }

    private static readonly Thickness[] CachedIndentMargins =
    [
        default,
        new(24, 0, 0, 0),
        new(48, 0, 0, 0),
        new(72, 0, 0, 0),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IndentMargin))]
    private int _depth;

    public Thickness IndentMargin =>
        (uint)Depth < (uint)CachedIndentMargins.Length
            ? CachedIndentMargins[Depth]
            : new Thickness(Depth * 24.0, 0, 0, 0);

    [ObservableProperty]
    private uint _pid;

    [ObservableProperty]
    private ulong _startTimeNs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TierHeaderDisplayText))]
    private string _name = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TierHeaderDisplayText))]
    [NotifyPropertyChangedFor(nameof(HasCountBadge))]
    private string _countBadge = string.Empty;

    public bool HasCountBadge => !string.IsNullOrEmpty(CountBadge);

    public string TierHeaderDisplayText =>
        string.IsNullOrEmpty(CountBadge) ? Name : $"{Name} {CountBadge}";

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private bool _isEfficiencyMode;

    [ObservableProperty]
    private bool _isSuspended;

    [ObservableProperty]
    private bool _isCritical;

    [ObservableProperty]
    private bool _isExpandable;

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private string _cpuText = string.Empty;

    [ObservableProperty]
    private string? _cpuTooltip;

    [ObservableProperty]
    private string _memoryText = string.Empty;

    [ObservableProperty]
    private string? _memoryTooltip;

    [ObservableProperty]
    private string _diskText = string.Empty;

    [ObservableProperty]
    private string? _diskTooltip;

    [ObservableProperty]
    private string _networkText = string.Empty;

    [ObservableProperty]
    private string? _networkTooltip;

    [ObservableProperty]
    private string _gpuText = string.Empty;

    [ObservableProperty]
    private string? _gpuTooltip;

    [ObservableProperty]
    private string _powerUsageText = string.Empty;

    [ObservableProperty] private int _cpuHeatTier;
    [ObservableProperty] private int _memoryHeatTier;
    [ObservableProperty] private int _diskHeatTier;
    [ObservableProperty] private int _networkHeatTier;
    [ObservableProperty] private int _gpuHeatTier;

    public bool HasCpuHeat => CpuHeatTier > 0;
    public bool HasMemoryHeat => MemoryHeatTier > 0;
    public bool HasDiskHeat => DiskHeatTier > 0;
    public bool HasNetworkHeat => NetworkHeatTier > 0;
    public bool HasGpuHeat => GpuHeatTier > 0;

    [ObservableProperty]
    private IBrush _cpuHeatBrush = Brushes.Transparent;

    [ObservableProperty]
    private IBrush _cpuForegroundBrush = Brushes.Transparent;

    [ObservableProperty]
    private IBrush _memoryHeatBrush = Brushes.Transparent;

    [ObservableProperty]
    private IBrush _memoryForegroundBrush = Brushes.Transparent;

    [ObservableProperty]
    private IBrush _diskHeatBrush = Brushes.Transparent;

    [ObservableProperty]
    private IBrush _diskForegroundBrush = Brushes.Transparent;

    [ObservableProperty]
    private IBrush _networkHeatBrush = Brushes.Transparent;

    [ObservableProperty]
    private IBrush _networkForegroundBrush = Brushes.Transparent;

    [ObservableProperty]
    private IBrush _gpuHeatBrush = Brushes.Transparent;

    [ObservableProperty]
    private IBrush _gpuForegroundBrush = Brushes.Transparent;

    public ProcessInfo? RawProcess { get; set; }
    public IReadOnlyList<ProcessInfo>? GroupMembers { get; set; }
    public ProcessTier Tier { get; set; }

    public double SortCpu { get; set; }
    public double SortMemoryBytes { get; set; }
    public double SortDiskBytesPerSec { get; set; }
    public double SortNetworkBytesPerSec { get; set; }
    public double SortGpu { get; set; }
    public double SortPowerScore { get; set; }

    // Quantized display-value caches to skip string.Format & tooltip allocations when values are unchanged
    internal int CachedFormatGen = -1;
    internal int CachedCpuTenths = int.MinValue;
    internal long CachedMemTenthsMb = long.MinValue;
    internal int CachedMemPctTenths = int.MinValue;
    internal long CachedDiskTenths = long.MinValue;
    internal long CachedNetTenths = long.MinValue;
    internal int CachedGpuTenths = int.MinValue;
}
