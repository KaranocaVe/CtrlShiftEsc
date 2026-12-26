using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Controls;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;
using CtrlShiftEsc.UI.Services;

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

public sealed partial class PerformanceViewModel : ObservableObject
{
    // Windows 11 25H2 (Build 26200) live-measured ChartView / DarkMode::ChartView palette
    private static readonly Color CpuLightStroke = Color.Parse("#FF117DBB");
    private static readonly Color CpuLightFill = Color.Parse("#3838BFEF");
    private static readonly Color CpuDarkStroke = Color.Parse("#FF39B8E3");
    private static readonly Color CpuDarkFill = Color.Parse("#6600566E");

    private static readonly Color MemoryLightStroke = Color.Parse("#FF095BDE");
    private static readonly Color MemoryLightFill = Color.Parse("#404C9AFF");
    private static readonly Color MemoryDarkStroke = Color.Parse("#FF5C9EFA");
    private static readonly Color MemoryDarkFill = Color.Parse("#6600225C");

    private static readonly Color DiskLightStroke = Color.Parse("#FF4D8217");
    private static readonly Color DiskLightFill = Color.Parse("#367DDB0A");
    private static readonly Color DiskDarkStroke = Color.Parse("#FF84C718");
    private static readonly Color DiskDarkFill = Color.Parse("#664B7500");

    private static readonly Color NetLightStroke = Color.Parse("#FFB4285F");
    private static readonly Color NetLightFill = Color.Parse("#38F36D92");
    private static readonly Color NetDarkStroke = Color.Parse("#FFF5628E");
    private static readonly Color NetDarkFill = Color.Parse("#6682002F");

    private static readonly Color GpuLightStroke = Color.Parse("#FF7E13F0");
    private static readonly Color GpuLightFill = Color.Parse("#4DA564FF");
    private static readonly Color GpuDarkStroke = Color.Parse("#FFDE68F2");
    private static readonly Color GpuDarkFill = Color.Parse("#667D008A");

    private readonly IUiInteractionHost _host;
    private readonly Dictionary<string, PerformanceTileViewModel> _tilesById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (RingSeries Active, RingSeries Read, RingSeries Write)> _diskSeries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (RingSeries Rx, RingSeries Tx)> _netSeries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (RingSeries Overall, RingSeries E3d, RingSeries Copy, RingSeries Decode, RingSeries Encode, RingSeries Memory)> _gpuSeries = new(StringComparer.Ordinal);

    private readonly List<RingSeries> _coreSeries = [];
    private readonly List<RingSeries> _coreKernelSeries = [];

    private SystemSnapshot? _lastSnapshot;
    private bool _suppressSettingsSync;

    public PerformanceViewModel(IUiInteractionHost host)
    {
        _host = host;
        CpuOverallSeries = new RingSeries(RingSeries.DefaultCapacity, "CPU");
        CpuKernelSeries = new RingSeries(RingSeries.DefaultCapacity, "Kernel");
        MemorySeries = new RingSeries(RingSeries.DefaultCapacity, "Memory");

        _showLogicalProcessors = host.Settings.Current.CpuShowLogicalProcessors;
        _showKernelTimes = host.Settings.Current.CpuShowKernelTimes;
        _hideSidebarGraphs = host.Settings.Current.HidePerformanceSidebarGraphs;

        UpdateTimeWindowLabel();
        UpdateThemeColors();
    }

    public event EventHandler? ChartsUpdated;

    public bool IsWindows => OperatingSystem.IsWindows();

    public ObservableCollection<PerformanceTileViewModel> Tiles { get; } = [];

    public RingSeries CpuOverallSeries { get; }
    public RingSeries CpuKernelSeries { get; }
    public RingSeries MemorySeries { get; }
    public IReadOnlyList<RingSeries> CoreSeriesList => _coreSeries;
    public IReadOnlyList<RingSeries> CoreKernelSeriesList => _coreKernelSeries;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCpuSelected))]
    [NotifyPropertyChangedFor(nameof(IsMemorySelected))]
    [NotifyPropertyChangedFor(nameof(IsDiskSelected))]
    [NotifyPropertyChangedFor(nameof(IsNetworkSelected))]
    [NotifyPropertyChangedFor(nameof(IsGpuSelected))]
    private PerformanceTileViewModel? _selectedTile;

    public bool IsCpuSelected => SelectedTile?.Kind == PerformanceSubsystemKind.Cpu;
    public bool IsMemorySelected => SelectedTile?.Kind == PerformanceSubsystemKind.Memory;
    public bool IsDiskSelected => SelectedTile?.Kind == PerformanceSubsystemKind.Disk;
    public bool IsNetworkSelected => SelectedTile?.Kind == PerformanceSubsystemKind.Network;
    public bool IsGpuSelected => SelectedTile?.Kind == PerformanceSubsystemKind.Gpu;

    [ObservableProperty]
    private bool _isSummaryView;

    [ObservableProperty]
    private bool _hideSidebarGraphs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CpuChartTopLeftLabel))]
    private bool _showLogicalProcessors;

    public string CpuChartTopLeftLabel
    {
        get
        {
            var loc = LocalizationService.Instance;
            return ShowLogicalProcessors
                ? loc.GetString("Str.Perf.PercentUtilization60s", "% Utilization over 60 seconds")
                : loc.GetString("Str.Perf.PercentUtilization", "% Utilization");
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CpuSecondaryStyle))]
    private bool _showKernelTimes;

    public ChartSecondaryStyle CpuSecondaryStyle =>
        ShowKernelTimes ? ChartSecondaryStyle.FilledOverlay : ChartSecondaryStyle.None;

    [ObservableProperty]
    private string _timeWindowLabel = "60 seconds";

    [ObservableProperty]
    private double _sampleIntervalSeconds = 1.0;

    // Chart theme colors (Win11 25H2 ChartView / DarkMode::ChartView)
    [ObservableProperty] private Color _cpuStrokeColor;
    [ObservableProperty] private Color _cpuFillColor;
    [ObservableProperty] private Color _memoryStrokeColor;
    [ObservableProperty] private Color _memoryFillColor;
    [ObservableProperty] private Color _diskStrokeColor;
    [ObservableProperty] private Color _diskFillColor;
    [ObservableProperty] private Color _netStrokeColor;
    [ObservableProperty] private Color _netFillColor;
    [ObservableProperty] private Color _gpuStrokeColor;
    [ObservableProperty] private Color _gpuFillColor;

    // ===================== CPU DETAIL FIELDS =====================
    [ObservableProperty] private string _cpuModelName = "CPU";
    [ObservableProperty] private string _cpuUtilizationText = "—";
    [ObservableProperty] private string _cpuSpeedText = "—";
    [ObservableProperty] private string? _cpuSpeedTooltip;
    [ObservableProperty] private string _cpuProcessesText = "—";
    [ObservableProperty] private string _cpuThreadsText = "—";
    [ObservableProperty] private string _cpuHandlesLabel = "Open file descriptors";
    [ObservableProperty] private string _cpuHandlesText = "—";
    [ObservableProperty] private string? _cpuHandlesTooltip;
    [ObservableProperty] private bool _showCpuHandles = true;
    [ObservableProperty] private string _cpuUptimeText = "—";
    [ObservableProperty] private string _cpuBaseSpeedText = "—";
    [ObservableProperty] private string? _cpuBaseSpeedTooltip;
    [ObservableProperty] private bool _showCpuBaseSpeed = true;
    [ObservableProperty] private string _cpuSocketsText = "1";
    [ObservableProperty] private string _cpuCoresText = "—";
    [ObservableProperty] private string _cpuLogicalProcessorsText = "—";
    [ObservableProperty] private bool _isCpuVirtualMachine;
    [ObservableProperty] private string _cpuVirtualizationLabel = "Virtualization";
    [ObservableProperty] private string _cpuVirtualizationText = "—";
    [ObservableProperty] private string? _cpuVirtualizationTooltip;
    [ObservableProperty] private string _cpuL1CacheText = "—";
    [ObservableProperty] private string? _cpuL1Tooltip;
    [ObservableProperty] private string _cpuL2CacheText = "—";
    [ObservableProperty] private string? _cpuL2Tooltip;
    [ObservableProperty] private string _cpuL3CacheText = "—";
    [ObservableProperty] private string? _cpuL3Tooltip;
    [ObservableProperty] private bool _showCpuL3Cache = true;
    [ObservableProperty] private string _cpuTemperatureText = "—";
    [ObservableProperty] private string? _cpuTemperatureTooltip;
    [ObservableProperty] private string _cpuPowerText = "—";
    [ObservableProperty] private string? _cpuPowerTooltip;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCpuSensorsRow))]
    private bool _showCpuTemperature;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCpuSensorsRow))]
    private bool _showCpuPower;
    public bool ShowCpuSensorsRow => ShowCpuTemperature || ShowCpuPower;
    [ObservableProperty] private string _cpuLoadAvgText = "—";
    [ObservableProperty] private bool _showLoadAvg;

    // ===================== MEMORY DETAIL FIELDS =====================
    [ObservableProperty] private string _memoryHardwareSubtitle = string.Empty;
    [ObservableProperty] private string _memoryGraphTopLabel = string.Empty;
    [ObservableProperty] private string _memoryInUseText = "—";
    [ObservableProperty] private string _memoryAvailableText = "—";
    [ObservableProperty] private string _memoryCommittedLabel = "Swap used";
    [ObservableProperty] private string _memoryCommittedText = "—";
    [ObservableProperty] private string _memoryCachedText = "—";
    [ObservableProperty] private string _memoryPool1Label = "Wired memory";
    [ObservableProperty] private string _memoryPool1Text = "—";
    [ObservableProperty] private string? _memoryPool1Tooltip;
    [ObservableProperty] private string _memoryPool2Label = "App memory";
    [ObservableProperty] private string _memoryPool2Text = "—";
    [ObservableProperty] private string? _memoryPool2Tooltip;
    [ObservableProperty] private string _memoryPressureText = "—";
    [ObservableProperty] private string _memorySpeedText = "—";
    [ObservableProperty] private string? _memorySpeedTooltip;
    [ObservableProperty] private string _memorySlotsText = "—";
    [ObservableProperty] private string? _memorySlotsTooltip;
    [ObservableProperty] private string _memoryFormFactorText = "—";
    [ObservableProperty] private string? _memoryFormFactorTooltip;
    [ObservableProperty] private bool _showMemorySpeed;
    [ObservableProperty] private bool _showMemorySlots;
    [ObservableProperty] private bool _showMemoryFormFactor;
    [ObservableProperty] private bool _showMemoryPressure;
    [ObservableProperty] private bool _isUnifiedMemory;
    [ObservableProperty] private ulong _memoryInUseBytes;
    [ObservableProperty] private ulong _memoryModifiedBytes;
    [ObservableProperty] private ulong _memoryStandbyBytes;
    [ObservableProperty] private ulong _memoryFreeBytes;
    [ObservableProperty] private ulong _memoryTotalBytes;

    // ===================== DISK DETAIL FIELDS =====================
    [ObservableProperty] private string _diskTitle = "Disk 0";
    [ObservableProperty] private string _diskModelSubtitle = string.Empty;
    [ObservableProperty] private string _diskTransferRateMaxLabel = "10 MB/s";
    [ObservableProperty] private string _diskTransferRateUnitSuffix = " MB/s";
    [ObservableProperty] private string _diskActiveTimeText = "—";
    [ObservableProperty] private string _diskAvgResponseText = "—";
    [ObservableProperty] private string? _diskAvgResponseTooltip;
    [ObservableProperty] private string _diskReadSpeedText = "—";
    [ObservableProperty] private string _diskWriteSpeedText = "—";
    [ObservableProperty] private string _diskReadIopsText = "—";
    [ObservableProperty] private string _diskWriteIopsText = "—";
    [ObservableProperty] private string _diskCapacityText = "—";
    [ObservableProperty] private string _diskFormattedText = "—";
    [ObservableProperty] private bool _showDiskFormatted;
    [ObservableProperty] private string _diskAvailableText = "—";
    [ObservableProperty] private string _diskFileSystemText = "—";
    [ObservableProperty] private string _diskTypeText = "—";
    [ObservableProperty] private string _diskSystemDiskText = "—";
    [ObservableProperty] private string _diskPageFileText = "—";
    [ObservableProperty] private bool _showDiskPageFile;
    [ObservableProperty] private string _diskMountPointsText = "—";
    [ObservableProperty] private RingSeries? _activeDiskActiveSeries;
    [ObservableProperty] private RingSeries? _activeDiskReadSeries;
    [ObservableProperty] private RingSeries? _activeDiskWriteSeries;

    // ===================== NETWORK DETAIL FIELDS =====================
    [ObservableProperty] private string _netTitle = "Ethernet";
    [ObservableProperty] private string _netAdapterSubtitle = string.Empty;
    [ObservableProperty] private string _netThroughputMaxLabel = "100 Kbps";
    [ObservableProperty] private string _netSendText = "—";
    [ObservableProperty] private string _netReceiveText = "—";
    [ObservableProperty] private string _netTotalRxText = "—";
    [ObservableProperty] private string _netTotalTxText = "—";
    [ObservableProperty] private string _netAdapterNameText = "—";
    [ObservableProperty] private string _netConnectionTypeText = "—";
    [ObservableProperty] private string _netOperStateText = "—";
    [ObservableProperty] private string _netIpv4Text = "—";
    [ObservableProperty] private string _netIpv6Text = "—";
    [ObservableProperty] private string _netMacText = "—";
    [ObservableProperty] private string _netLinkSpeedText = "—";
    [ObservableProperty] private string? _netLinkSpeedTooltip;
    [ObservableProperty] private string _netMtuText = "—";
    [ObservableProperty] private RingSeries? _activeNetRxSeries;
    [ObservableProperty] private RingSeries? _activeNetTxSeries;

    // ===================== GPU DETAIL FIELDS =====================
    [ObservableProperty] private string _gpuTitle = "GPU 0";
    [ObservableProperty] private string _gpuModelSubtitle = string.Empty;
    [ObservableProperty] private string _gpuUtilizationText = "—";
    [ObservableProperty] private string _gpuDedicatedMemLabel = "Dedicated GPU memory";
    [ObservableProperty] private string _gpuDedicatedMemText = "—";
    [ObservableProperty] private string? _gpuDedicatedMemTooltip;
    [ObservableProperty] private string _gpuSharedMemLabel = "Unified GPU memory";
    [ObservableProperty] private string _gpuSharedMemText = "—";
    [ObservableProperty] private string? _gpuSharedMemTooltip;
    [ObservableProperty] private string _gpuTempText = "—";
    [ObservableProperty] private string? _gpuTempTooltip;
    [ObservableProperty] private bool _showGpuTemperature;
    [ObservableProperty] private string _gpuPowerText = "—";
    [ObservableProperty] private string? _gpuPowerTooltip;
    [ObservableProperty] private bool _showGpuPower;
    [ObservableProperty] private string _gpuClockText = "—";
    [ObservableProperty] private string? _gpuClockTooltip;
    [ObservableProperty] private bool _showGpuClock;
    [ObservableProperty] private string _gpuCoreCountText = "—";
    [ObservableProperty] private string _gpuDriverVersionText = "—";
    [ObservableProperty] private string _gpuGraphicsApiText = "—";
    [ObservableProperty] private bool _gpuHasEngines;
    [ObservableProperty] private bool _gpuIsUnifiedMemory;
    [ObservableProperty] private bool _gpuIsSleepingD3;
    [ObservableProperty] private bool _showGpuMemoryChart;
    [ObservableProperty] private string _gpuMemoryChartTitle = "GPU Memory";
    [ObservableProperty] private string _gpuMemoryChartMaxLabel = string.Empty;
    [ObservableProperty] private RingSeries? _activeGpuOverallSeries;
    [ObservableProperty] private RingSeries? _activeGpu3dSeries;
    [ObservableProperty] private RingSeries? _activeGpuCopySeries;
    [ObservableProperty] private RingSeries? _activeGpuDecodeSeries;
    [ObservableProperty] private RingSeries? _activeGpuEncodeSeries;
    [ObservableProperty] private RingSeries? _activeGpuMemorySeries;

    partial void OnSelectedTileChanged(PerformanceTileViewModel? oldValue, PerformanceTileViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.IsSelected = false;
        }

        if (newValue is not null)
        {
            newValue.IsSelected = true;
        }

        RefreshDetailPane();
        ChartsUpdated?.Invoke(this, EventArgs.Empty);
    }

    partial void OnShowLogicalProcessorsChanged(bool value)
    {
        if (!_suppressSettingsSync)
        {
            _host.Settings.Current.CpuShowLogicalProcessors = value;
            _host.Settings.Save();
        }

        ChartsUpdated?.Invoke(this, EventArgs.Empty);
    }

    partial void OnShowKernelTimesChanged(bool value)
    {
        if (!_suppressSettingsSync)
        {
            _host.Settings.Current.CpuShowKernelTimes = value;
            _host.Settings.Save();
        }

        ChartsUpdated?.Invoke(this, EventArgs.Empty);
    }

    partial void OnHideSidebarGraphsChanged(bool value)
    {
        if (!_suppressSettingsSync)
        {
            _host.Settings.Current.HidePerformanceSidebarGraphs = value;
            _host.Settings.Save();
        }
    }

    public void SyncSettingsFromHost()
    {
        _suppressSettingsSync = true;
        try
        {
            AppSettings s = _host.Settings.Current;
            ShowLogicalProcessors = s.CpuShowLogicalProcessors;
            ShowKernelTimes = s.CpuShowKernelTimes;
            HideSidebarGraphs = s.HidePerformanceSidebarGraphs;
        }
        finally
        {
            _suppressSettingsSync = false;
        }
    }

    public void ResetViewState()
    {
        IsSummaryView = false;
        SyncSettingsFromHost();
        UpdateTimeWindowLabel();
        ChartsUpdated?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateThemeColors()
    {
        bool dark = _host.IsDarkTheme;

        CpuStrokeColor = dark ? CpuDarkStroke : CpuLightStroke;
        CpuFillColor = dark ? CpuDarkFill : CpuLightFill;

        MemoryStrokeColor = dark ? MemoryDarkStroke : MemoryLightStroke;
        MemoryFillColor = dark ? MemoryDarkFill : MemoryLightFill;

        DiskStrokeColor = dark ? DiskDarkStroke : DiskLightStroke;
        DiskFillColor = dark ? DiskDarkFill : DiskLightFill;

        NetStrokeColor = dark ? NetDarkStroke : NetLightStroke;
        NetFillColor = dark ? NetDarkFill : NetLightFill;

        GpuStrokeColor = dark ? GpuDarkStroke : GpuLightStroke;
        GpuFillColor = dark ? GpuDarkFill : GpuLightFill;

        foreach (PerformanceTileViewModel tile in _tilesById.Values)
        {
            ApplyTilePalette(tile);
        }

        ChartsUpdated?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateTimeWindowLabel()
    {
        var loc = LocalizationService.Instance;
        UpdateSpeedOption speed = _host.Settings.Current.UpdateSpeed;
        TimeWindowLabel = speed switch
        {
            UpdateSpeedOption.High => loc.GetString("Str.Perf.TimeWindow30s", "30 seconds"),
            UpdateSpeedOption.Low => loc.GetString("Str.Perf.TimeWindow4m", "4 minutes"),
            _ => loc.GetString("Str.Perf.TimeWindow60s", "60 seconds"),
        };
        SampleIntervalSeconds = speed switch
        {
            UpdateSpeedOption.High => 0.5,
            UpdateSpeedOption.Low => 4.0,
            _ => 1.0,
        };
        DiskTransferRateUnitSuffix = IsChineseUi() ? " MB/秒" : " MB/s";
    }

    public void RefreshLocalization()
    {
        UpdateTimeWindowLabel();
        OnPropertyChanged(nameof(CpuChartTopLeftLabel));
        if (_lastSnapshot is not null)
        {
            UpdateTileLabels(_lastSnapshot);
            RefreshDetailPane();
        }
    }

    public void PushPauseGap()
    {
        CpuOverallSeries.PushGap();
        CpuKernelSeries.PushGap();
        foreach (RingSeries s in _coreSeries) s.PushGap();
        foreach (RingSeries s in _coreKernelSeries) s.PushGap();
        MemorySeries.PushGap();
        foreach (var d in _diskSeries.Values)
        {
            d.Active.PushGap();
            d.Read.PushGap();
            d.Write.PushGap();
        }

        foreach (var n in _netSeries.Values)
        {
            n.Rx.PushGap();
            n.Tx.PushGap();
        }

        foreach (var g in _gpuSeries.Values)
        {
            g.Overall.PushGap();
            g.E3d.PushGap();
            g.Copy.PushGap();
            g.Decode.PushGap();
            g.Encode.PushGap();
            g.Memory.PushGap();
        }

        ChartsUpdated?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateSnapshot(SystemSnapshot snapshot)
    {
        _lastSnapshot = snapshot;

        if (snapshot.GapDetected)
        {
            PushPauseGap();
        }

        // 1. Push CPU ring buffers
        CpuOverallSeries.Push(snapshot.Cpu.TotalUsagePct.IsAvailable ? (float)Math.Clamp(snapshot.Cpu.TotalUsagePct.Value, 0, 100) : float.NaN);
        CpuKernelSeries.Push(snapshot.Cpu.KernelUsagePct.IsAvailable ? (float)Math.Clamp(snapshot.Cpu.KernelUsagePct.Value, 0, 100) : float.NaN);

        EnsureCoreSeriesCount(snapshot.Cpu.Cores);
        for (int i = 0; i < snapshot.Cpu.Cores.Count; i++)
        {
            CpuCoreInfo core = snapshot.Cpu.Cores[i];
            float usage = core.UsagePct.IsAvailable ? (float)Math.Clamp(core.UsagePct.Value, 0, 100) : float.NaN;
            _coreSeries[i].Push(usage);
            _coreKernelSeries[i].Push(float.NaN);
        }

        // 2. Push Memory ring buffer
        double memPct = snapshot.Memory.TotalBytes > 0
            ? (snapshot.Memory.UsedBytes * 100.0) / snapshot.Memory.TotalBytes
            : 0;
        MemorySeries.Push((float)Math.Clamp(memPct, 0, 100));

        // 3. Push Disk ring buffers
        for (int i = 0; i < snapshot.Disks.Count; i++)
        {
            DiskInfo disk = snapshot.Disks[i];
            string key = $"disk:{disk.Id}";
            if (!_diskSeries.TryGetValue(key, out var ds))
            {
                ds = (
                    new RingSeries(RingSeries.DefaultCapacity, $"Disk {i} Active"),
                    new RingSeries(RingSeries.DefaultCapacity, $"Disk {i} Read"),
                    new RingSeries(RingSeries.DefaultCapacity, $"Disk {i} Write"));
                _diskSeries[key] = ds;
            }

            ds.Active.Push(disk.ActiveTimePct.IsAvailable ? (float)Math.Clamp(disk.ActiveTimePct.Value, 0, 100) : float.NaN);
            ds.Read.Push(disk.ReadBytesPerSec.IsAvailable ? (float)(disk.ReadBytesPerSec.Value / (1024.0 * 1024.0)) : float.NaN);
            ds.Write.Push(disk.WriteBytesPerSec.IsAvailable ? (float)(disk.WriteBytesPerSec.Value / (1024.0 * 1024.0)) : float.NaN);
        }

        // 4. Push Network ring buffers (skip pure loopback unless only interface)
        List<NetworkInfo> displayNics = SelectDisplayNetworks(snapshot.Networks);
        foreach (NetworkInfo nic in displayNics)
        {
            string key = $"net:{nic.Name}";
            if (!_netSeries.TryGetValue(key, out var ns))
            {
                ns = (
                    new RingSeries(RingSeries.DefaultCapacity, $"{nic.Name} Rx"),
                    new RingSeries(RingSeries.DefaultCapacity, $"{nic.Name} Tx"));
                _netSeries[key] = ns;
            }

            ns.Rx.Push(nic.RxBytesPerSec.IsAvailable ? (float)Math.Max(0, (nic.RxBytesPerSec.Value * 8.0) / 1_000.0) : float.NaN);
            ns.Tx.Push(nic.TxBytesPerSec.IsAvailable ? (float)Math.Max(0, (nic.TxBytesPerSec.Value * 8.0) / 1_000.0) : float.NaN);
        }

        // 5. Push GPU ring buffers
        for (int i = 0; i < snapshot.Gpus.Count; i++)
        {
            GpuInfo gpu = snapshot.Gpus[i];
            string key = $"gpu:{gpu.Index}:{gpu.Id}";
            if (!_gpuSeries.TryGetValue(key, out var gs))
            {
                gs = (
                    new RingSeries(RingSeries.DefaultCapacity, $"GPU {gpu.Index}"),
                    new RingSeries(RingSeries.DefaultCapacity, "3D"),
                    new RingSeries(RingSeries.DefaultCapacity, "Copy"),
                    new RingSeries(RingSeries.DefaultCapacity, "Video Decode"),
                    new RingSeries(RingSeries.DefaultCapacity, "Video Encode"),
                    new RingSeries(RingSeries.DefaultCapacity, "GPU Memory"));
                _gpuSeries[key] = gs;
            }

            gs.Overall.Push(gpu.UtilizationPct.IsAvailable ? (float)Math.Clamp(gpu.UtilizationPct.Value, 0, 100) : float.NaN);
            gs.E3d.Push(gpu.Engine3dPct.IsAvailable ? (float)Math.Clamp(gpu.Engine3dPct.Value, 0, 100) : float.NaN);
            gs.Copy.Push(gpu.EngineCopyPct.IsAvailable ? (float)Math.Clamp(gpu.EngineCopyPct.Value, 0, 100) : float.NaN);
            gs.Decode.Push(gpu.EngineVideoDecodePct.IsAvailable ? (float)Math.Clamp(gpu.EngineVideoDecodePct.Value, 0, 100) : float.NaN);
            gs.Encode.Push(gpu.EngineVideoEncodePct.IsAvailable ? (float)Math.Clamp(gpu.EngineVideoEncodePct.Value, 0, 100) : float.NaN);

            float gpuMemPct = float.NaN;
            if (gpu.DedicatedMemoryTotalBytes.IsAvailable && gpu.DedicatedMemoryTotalBytes.Value > 0 && gpu.DedicatedMemoryUsedBytes.IsAvailable)
            {
                gpuMemPct = (float)Math.Clamp((gpu.DedicatedMemoryUsedBytes.Value * 100.0) / gpu.DedicatedMemoryTotalBytes.Value, 0, 100);
            }
            else if (gpu.SharedMemoryTotalBytes.IsAvailable && gpu.SharedMemoryTotalBytes.Value > 0 && gpu.SharedMemoryUsedBytes.IsAvailable)
            {
                gpuMemPct = (float)Math.Clamp((gpu.SharedMemoryUsedBytes.Value * 100.0) / gpu.SharedMemoryTotalBytes.Value, 0, 100);
            }

            gs.Memory.Push(gpuMemPct);
        }

        // 6. Sync sidebar tiles
        SyncTiles(snapshot, displayNics);
        UpdateTileLabels(snapshot);
        RefreshDetailPane();

        ChartsUpdated?.Invoke(this, EventArgs.Empty);
    }

    public void SelectTileByKind(PerformanceSubsystemKind kind)
    {
        PerformanceTileViewModel? tile = Tiles.FirstOrDefault(t => t.Kind == kind);
        if (tile is not null)
        {
            SelectedTile = tile;
        }
    }

    [RelayCommand]
    private void OpenRunNewTask() => _host.OpenRunNewTaskDialog();

    [RelayCommand]
    private void OpenResourceMonitor()
    {
        (bool Ok, string Message) result;
        if (OperatingSystem.IsWindows())
        {
            result = ShellLauncher.RunNewTask("resmon.exe", runElevated: false);
        }
        else if (OperatingSystem.IsMacOS())
        {
            result = ShellLauncher.RunNewTask("/System/Applications/Utilities/Activity Monitor.app", runElevated: false);
        }
        else
        {
            result = ShellLauncher.RunNewTask("gnome-system-monitor || plasma-systemmonitor || xfce4-taskmanager", runElevated: false);
        }

        if (!result.Ok)
        {
            _host.ShowNotification(
                "warning",
                LocalizationService.Instance.GetString("Str.Cmd.OpenResourceMonitor", "Open Resource Monitor"),
                result.Message);
        }
        else
        {
            _host.NotifyMinimizeOnUse();
        }
    }

    [RelayCommand]
    private void ExitSummaryView() => IsSummaryView = false;

    [RelayCommand]
    private void SetGraphOverall() => ShowLogicalProcessors = false;

    [RelayCommand]
    private void SetGraphLogicalProcessors() => ShowLogicalProcessors = true;

    [RelayCommand]
    private void ToggleLogicalProcessors() => ShowLogicalProcessors = !ShowLogicalProcessors;

    [RelayCommand]
    private void ToggleKernelTimes() => ShowKernelTimes = !ShowKernelTimes;

    [RelayCommand]
    private void ToggleSummaryView() => IsSummaryView = !IsSummaryView;

    [RelayCommand]
    private void ToggleHideSidebarGraphs() => HideSidebarGraphs = !HideSidebarGraphs;

    [RelayCommand]
    private async Task CopySummaryAsync()
    {
        if (_lastSnapshot is null || SelectedTile is null)
        {
            return;
        }

        string text = BuildCopySummary(_lastSnapshot, SelectedTile);
        await _host.CopyToClipboardAsync(text, $"Copied {SelectedTile.Title} summary to clipboard.");
    }

    private void SyncTiles(SystemSnapshot snapshot, List<NetworkInfo> displayNics)
    {
        var desiredIds = new List<string>(8);

        EnsureTile("cpu", PerformanceSubsystemKind.Cpu, CpuOverallSeries, CpuKernelSeries, desiredIds);
        EnsureTile("memory", PerformanceSubsystemKind.Memory, MemorySeries, null, desiredIds);

        for (int i = 0; i < snapshot.Disks.Count; i++)
        {
            DiskInfo disk = snapshot.Disks[i];
            if (disk.DiskType == DiskType.Virtual && !disk.IsSystemDisk && disk.MountPoints.Count == 0)
            {
                continue;
            }

            string key = $"disk:{disk.Id}";
            var ds = _diskSeries[key];
            EnsureTile(key, PerformanceSubsystemKind.Disk, ds.Active, null, desiredIds);
        }

        foreach (NetworkInfo nic in displayNics)
        {
            string key = $"net:{nic.Name}";
            var ns = _netSeries[key];
            PerformanceTileViewModel tile = EnsureTile(key, PerformanceSubsystemKind.Network, ns.Rx, ns.Tx, desiredIds);
            tile.SecondaryStyle = ChartSecondaryStyle.DashedLine;
            tile.AutoScale = true;
            tile.MaxValue = 100.0;
        }

        foreach (GpuInfo gpu in snapshot.Gpus)
        {
            // Match Windows 11 Task Manager: hide counterless virtual adapters (e.g. VMware SVGA 3D / Basic Render)
            // that expose neither utilization nor active memory usage counters.
            if (!gpu.UtilizationPct.IsAvailable &&
                !gpu.DedicatedMemoryUsedBytes.IsAvailable &&
                !gpu.SharedMemoryUsedBytes.IsAvailable)
            {
                continue;
            }

            string key = $"gpu:{gpu.Index}:{gpu.Id}";
            var gs = _gpuSeries[key];
            EnsureTile(key, PerformanceSubsystemKind.Gpu, gs.Overall, null, desiredIds);
        }

        var idSet = new HashSet<string>(desiredIds, StringComparer.Ordinal);
        for (int i = Tiles.Count - 1; i >= 0; i--)
        {
            if (!idSet.Contains(Tiles[i].Id))
            {
                Tiles.RemoveAt(i);
            }
        }

        for (int idx = 0; idx < desiredIds.Count; idx++)
        {
            PerformanceTileViewModel tile = _tilesById[desiredIds[idx]];
            if (idx >= Tiles.Count || !ReferenceEquals(Tiles[idx], tile))
            {
                int oldIdx = Tiles.IndexOf(tile);
                if (oldIdx >= 0)
                {
                    Tiles.Move(oldIdx, idx);
                }
                else
                {
                    Tiles.Insert(idx, tile);
                }
            }
        }

        if ((SelectedTile is null || !idSet.Contains(SelectedTile.Id)) && Tiles.Count > 0)
        {
            SelectedTile = Tiles[0];
        }
    }

    private PerformanceTileViewModel EnsureTile(
        string id,
        PerformanceSubsystemKind kind,
        RingSeries primary,
        RingSeries? secondary,
        List<string> desiredIds)
    {
        desiredIds.Add(id);
        if (!_tilesById.TryGetValue(id, out PerformanceTileViewModel? tile))
        {
            tile = new PerformanceTileViewModel(id, kind, primary, secondary);
            ApplyTilePalette(tile);
            _tilesById[id] = tile;
        }

        return tile;
    }

    private void ApplyTilePalette(PerformanceTileViewModel tile)
    {
        switch (tile.Kind)
        {
            case PerformanceSubsystemKind.Cpu:
                tile.StrokeColor = CpuStrokeColor;
                tile.FillColor = CpuFillColor;
                break;
            case PerformanceSubsystemKind.Memory:
                tile.StrokeColor = MemoryStrokeColor;
                tile.FillColor = MemoryFillColor;
                break;
            case PerformanceSubsystemKind.Disk:
                tile.StrokeColor = DiskStrokeColor;
                tile.FillColor = DiskFillColor;
                break;
            case PerformanceSubsystemKind.Network:
                tile.StrokeColor = NetStrokeColor;
                tile.FillColor = NetFillColor;
                break;
            case PerformanceSubsystemKind.Gpu:
                tile.StrokeColor = GpuStrokeColor;
                tile.FillColor = GpuFillColor;
                break;
        }
    }

    private void UpdateTileLabels(SystemSnapshot snap)
    {
        var loc = LocalizationService.Instance;

        if (_tilesById.TryGetValue("cpu", out var cpuTile))
        {
            cpuTile.Title = loc.GetString("Str.Perf.Cpu", "CPU");
            string pct = snap.Cpu.TotalUsagePct.IsAvailable
                ? string.Format(CultureInfo.CurrentUICulture, "{0:F0}%", snap.Cpu.TotalUsagePct.Value)
                : MetricFormatter.UnavailableDash;
            string freq = snap.Cpu.CurrentFrequencyMhz.IsAvailable
                ? MetricFormatter.FormatFrequencyMhz(snap.Cpu.CurrentFrequencyMhz.Value)
                : string.Empty;
            cpuTile.SubtitleLine1 = string.IsNullOrEmpty(freq) ? pct : $"{pct} {freq}";
            cpuTile.SubtitleLine2 = string.Empty;
        }

        if (_tilesById.TryGetValue("memory", out var memTile))
        {
            memTile.Title = loc.GetString("Str.Perf.Memory", "Memory");
            double usedGb = snap.Memory.UsedBytes / (1024.0 * 1024.0 * 1024.0);
            double totalGb = snap.Memory.TotalBytes / (1024.0 * 1024.0 * 1024.0);
            double memPct = snap.Memory.TotalBytes > 0 ? (snap.Memory.UsedBytes * 100.0) / snap.Memory.TotalBytes : 0;
            memTile.SubtitleLine1 = string.Format(CultureInfo.CurrentUICulture, "{0:F1}/{1:F1} GB ({2:F0}%)", usedGb, totalGb, memPct);
            memTile.SubtitleLine2 = string.Empty;
        }

        bool isZh = IsChineseUi();
        for (int i = 0; i < snap.Disks.Count; i++)
        {
            DiskInfo d = snap.Disks[i];
            if (_tilesById.TryGetValue($"disk:{d.Id}", out var tile))
            {
                string mountTag = FormatDiskMountTag(d.MountPoints);
                tile.Title = $"{loc.GetString("Str.Perf.Disk", "Disk")} {i}{mountTag}";
                tile.SubtitleLine1 = PlatformFormatter.FormatDiskType(d.DiskType);
                tile.SubtitleLine2 = d.ActiveTimePct.IsAvailable
                    ? string.Format(CultureInfo.CurrentUICulture, "{0:F0}%", d.ActiveTimePct.Value)
                    : FormatDiskRateValue(
                        (d.ReadBytesPerSec.IsAvailable ? d.ReadBytesPerSec.Value : 0) +
                        (d.WriteBytesPerSec.IsAvailable ? d.WriteBytesPerSec.Value : 0),
                        isZh);
            }
        }

        foreach (NetworkInfo nic in snap.Networks)
        {
            if (_tilesById.TryGetValue($"net:{nic.Name}", out var tile))
            {
                tile.Title = FormatNetworkDisplayTitle(nic);
                double txBps = nic.TxBytesPerSec.IsAvailable ? nic.TxBytesPerSec.Value * 8.0 : 0.0;
                double rxBps = nic.RxBytesPerSec.IsAvailable ? nic.RxBytesPerSec.Value * 8.0 : 0.0;
                tile.SubtitleLine1 = PlatformFormatter.FormatNetworkType(nic.InterfaceType);
                tile.SubtitleLine2 = FormatNetworkTileRates(txBps, rxBps, loc, isZh);
            }
        }

        foreach (GpuInfo gpu in snap.Gpus)
        {
            if (_tilesById.TryGetValue($"gpu:{gpu.Index}:{gpu.Id}", out var tile))
            {
                tile.Title = $"{loc.GetString("Str.Perf.Gpu", "GPU")} {gpu.Index}";
                tile.SubtitleLine1 = gpu.Name;
                string pct = gpu.UtilizationPct.IsAvailable
                    ? string.Format(CultureInfo.CurrentUICulture, "{0:F0}%", gpu.UtilizationPct.Value)
                    : MetricFormatter.UnavailableDash;
                string temp = gpu.TemperatureCelsius.IsAvailable
                    ? $" ({MetricFormatter.FormatTemperatureCelsius(gpu.TemperatureCelsius.Value)})"
                    : string.Empty;
                tile.SubtitleLine2 = $"{pct}{temp}";
            }
        }
    }

    private void RefreshDetailPane()
    {
        if (_lastSnapshot is null || SelectedTile is null)
        {
            return;
        }

        SystemSnapshot snap = _lastSnapshot;
        switch (SelectedTile.Kind)
        {
            case PerformanceSubsystemKind.Cpu:
                UpdateCpuDetail(snap);
                break;
            case PerformanceSubsystemKind.Memory:
                UpdateMemoryDetail(snap);
                break;
            case PerformanceSubsystemKind.Disk:
                UpdateDiskDetail(snap, SelectedTile.Id);
                break;
            case PerformanceSubsystemKind.Network:
                UpdateNetworkDetail(snap, SelectedTile.Id);
                break;
            case PerformanceSubsystemKind.Gpu:
                UpdateGpuDetail(snap, SelectedTile.Id);
                break;
        }
    }

    private void UpdateCpuDetail(SystemSnapshot snap)
    {
        var loc = LocalizationService.Instance;
        CpuInfo cpu = snap.Cpu;
        CpuModelName = string.IsNullOrWhiteSpace(cpu.ModelName) ? snap.Host.CpuModel : cpu.ModelName;
        CpuUtilizationText = cpu.TotalUsagePct.IsAvailable
            ? string.Format(CultureInfo.CurrentUICulture, "{0:F0}%", cpu.TotalUsagePct.Value)
            : MetricFormatter.UnavailableDash;

        (CpuSpeedText, CpuSpeedTooltip) = PlatformFormatter.FormatMetricFreqMhz(cpu.CurrentFrequencyMhz);
        (CpuBaseSpeedText, CpuBaseSpeedTooltip) = PlatformFormatter.FormatMetricFreqMhz(cpu.BaseFrequencyMhz);
        ShowCpuBaseSpeed = cpu.BaseFrequencyMhz.IsAvailable;
        CpuProcessesText = cpu.ProcessCount.ToString(CultureInfo.CurrentUICulture);
        (CpuThreadsText, _) = FormatPlainMetricCount(cpu.ThreadCount);

        CpuHandlesLabel = snap.Host.Platform == PlatformId.Windows
            ? loc.GetString("Str.Perf.Handles", "Handles")
            : loc.GetString("Str.Perf.OpenFileDescriptors", "Open file descriptors");
        (CpuHandlesText, CpuHandlesTooltip) = FormatPlainMetricCount(cpu.HandleOrFdCount);
        ShowCpuHandles = snap.Host.Platform == PlatformId.Windows || cpu.HandleOrFdCount.IsAvailable;

        CpuUptimeText = MetricFormatter.FormatUptime(cpu.UptimeSecs);
        CpuSocketsText = Math.Max(1U, cpu.Sockets).ToString(CultureInfo.CurrentUICulture);
        CpuCoresText = cpu.PhysicalCores.ToString(CultureInfo.CurrentUICulture);
        CpuLogicalProcessorsText = cpu.LogicalCores.ToString(CultureInfo.CurrentUICulture);
        IsCpuVirtualMachine = snap.Host.IsVirtualMachine;
        if (snap.Host.IsVirtualMachine)
        {
            CpuVirtualizationLabel = loc.GetString("Str.Perf.VirtualMachine", "Virtual machine");
            CpuVirtualizationText = loc.GetString("Str.Status.Yes", "Yes");
            CpuVirtualizationTooltip = null;
        }
        else
        {
            CpuVirtualizationLabel = loc.GetString("Str.Perf.Virtualization", "Virtualization");
            (CpuVirtualizationText, CpuVirtualizationTooltip) = PlatformFormatter.FormatMetricBool(cpu.VirtualizationEnabled);
        }

        (CpuL1CacheText, CpuL1Tooltip) = FormatCleanCacheBytes(cpu.L1CacheBytes);
        (CpuL2CacheText, CpuL2Tooltip) = FormatCleanCacheBytes(cpu.L2CacheBytes);
        (CpuL3CacheText, CpuL3Tooltip) = FormatCleanCacheBytes(cpu.L3CacheBytes);
        ShowCpuL3Cache = cpu.L3CacheBytes.IsAvailable;

        ShowCpuTemperature = cpu.TemperatureCelsius.IsAvailable;
        (CpuTemperatureText, CpuTemperatureTooltip) = PlatformFormatter.FormatMetricTempC(cpu.TemperatureCelsius);

        MetricValue<double> preferredPower = cpu.PowerWatts.IsAvailable
            ? cpu.PowerWatts
            : cpu.PackagePowerWatts.IsAvailable
                ? cpu.PackagePowerWatts
                : cpu.SystemPowerWatts;
        ShowCpuPower = preferredPower.IsAvailable;
        (CpuPowerText, CpuPowerTooltip) = PlatformFormatter.FormatMetricWatts(preferredPower);

        ShowLoadAvg = cpu.LoadAvg1m.IsAvailable;
        CpuLoadAvgText = cpu.LoadAvg1m.IsAvailable
            ? string.Format(
                CultureInfo.CurrentUICulture,
                "{0:F2}, {1:F2}, {2:F2}",
                cpu.LoadAvg1m.Value,
                cpu.LoadAvg5m.IsAvailable ? cpu.LoadAvg5m.Value : 0,
                cpu.LoadAvg15m.IsAvailable ? cpu.LoadAvg15m.Value : 0)
            : MetricFormatter.UnavailableDash;
    }

    private void UpdateMemoryDetail(SystemSnapshot snap)
    {
        var loc = LocalizationService.Instance;
        MemoryInfo mem = snap.Memory;

        bool isMac = snap.Host.Platform == PlatformId.MacOs;
        bool isLinux = snap.Host.Platform == PlatformId.Linux;
        IsUnifiedMemory = snap.Capabilities.GpuUnifiedMemory;

        double totalGb = mem.TotalBytes / (1024.0 * 1024.0 * 1024.0);
        MemoryGraphTopLabel = string.Format(CultureInfo.CurrentUICulture, "{0:F1} GB", totalGb);
        MemoryHardwareSubtitle = IsUnifiedMemory
            ? $"{MemoryGraphTopLabel} {loc.GetString("Str.Perf.UnifiedMemory", "Unified memory")}"
            : MemoryGraphTopLabel;

        string compressedPart = mem.CompressedBytes.IsAvailable && mem.CompressedBytes.Value > 0
            ? $" ({MetricFormatter.FormatBytes(mem.CompressedBytes.Value)})"
            : string.Empty;
        MemoryInUseText = $"{MetricFormatter.FormatBytes(mem.UsedBytes)}{compressedPart}";
        MemoryAvailableText = MetricFormatter.FormatBytes(mem.AvailableBytes);

        if (isMac || isLinux)
        {
            MemoryCommittedLabel = loc.GetString("Str.Perf.SwapUsed", "Swap used");
            MemoryCommittedText = mem.SwapTotalBytes > 0
                ? FormatCompactByteRatio(mem.SwapUsedBytes, mem.SwapTotalBytes)
                : MetricFormatter.FormatBytes(mem.SwapUsedBytes);
        }
        else
        {
            MemoryCommittedLabel = loc.GetString("Str.Perf.Committed", "Committed");
            MemoryCommittedText = mem.CommittedBytes.IsAvailable && mem.CommitLimitBytes.IsAvailable
                ? FormatCompactByteRatio(mem.CommittedBytes.Value, mem.CommitLimitBytes.Value)
                : MetricFormatter.UnavailableDash;
        }

        MemoryCachedText = mem.CachedBytes.IsAvailable
            ? MetricFormatter.FormatBytes(mem.CachedBytes.Value)
            : MetricFormatter.UnavailableDash;

        if (isMac)
        {
            MemoryPool1Label = loc.GetString("Str.Perf.WiredMemory", "Wired memory");
            (MemoryPool1Text, MemoryPool1Tooltip) = FormatMetricPoolBytes(mem.WiredBytes);
            MemoryPool2Label = loc.GetString("Str.Perf.AppMemory", "App memory");
            (MemoryPool2Text, MemoryPool2Tooltip) = FormatMetricPoolBytes(mem.ActiveBytes);
        }
        else if (isLinux)
        {
            MemoryPool1Label = loc.GetString("Str.Perf.Buffers", "Buffers");
            (MemoryPool1Text, MemoryPool1Tooltip) = FormatMetricPoolBytes(mem.BuffersBytes);
            MemoryPool2Label = loc.GetString("Str.Perf.KernelSlab", "Kernel slab");
            (MemoryPool2Text, MemoryPool2Tooltip) = FormatMetricPoolBytes(mem.ReclaimableBytes);
        }
        else
        {
            MemoryPool1Label = loc.GetString("Str.Perf.PagedPool", "Paged pool");
            (MemoryPool1Text, MemoryPool1Tooltip) = FormatMetricPoolBytes(mem.PagedPoolBytes);
            MemoryPool2Label = loc.GetString("Str.Perf.NonPagedPool", "Non-paged pool");
            (MemoryPool2Text, MemoryPool2Tooltip) = FormatMetricPoolBytes(mem.NonPagedPoolBytes);
        }

        bool isWindows = snap.Host.Platform == PlatformId.Windows;
        bool hasPressureLevel = mem.PressureLevel != MemoryPressureLevel.Unknown;
        string pressureLvl = PlatformFormatter.FormatMemoryPressureLevel(mem.PressureLevel);
        if (isWindows)
        {
            ShowMemoryPressure = false;
            MemoryPressureText = MetricFormatter.UnavailableDash;
        }
        else if (mem.PressurePct.IsAvailable && hasPressureLevel)
        {
            ShowMemoryPressure = true;
            MemoryPressureText = $"{MetricFormatter.FormatPercent(mem.PressurePct.Value, decimals: 0)} ({pressureLvl})";
        }
        else if (mem.PressurePct.IsAvailable)
        {
            ShowMemoryPressure = true;
            MemoryPressureText = MetricFormatter.FormatPercent(mem.PressurePct.Value, decimals: 0);
        }
        else if (hasPressureLevel)
        {
            ShowMemoryPressure = true;
            MemoryPressureText = pressureLvl;
        }
        else
        {
            ShowMemoryPressure = false;
            MemoryPressureText = MetricFormatter.UnavailableDash;
        }

        if (mem.SpeedMts.IsAvailable && mem.SpeedMts.Value > 0)
        {
            ShowMemorySpeed = true;
            MemorySpeedText = MetricFormatter.FormatMemorySpeedMts(mem.SpeedMts.Value);
            MemorySpeedTooltip = null;
        }
        else
        {
            ShowMemorySpeed = false;
            MemorySpeedText = MetricFormatter.UnavailableDash;
            MemorySpeedTooltip = MetricFormatter.FormatAvailabilityTooltip(mem.SpeedMts.Availability);
        }

        if (mem.SlotsUsed.IsAvailable && mem.SlotsTotal.IsAvailable && mem.SlotsTotal.Value > 0)
        {
            ShowMemorySlots = true;
            MemorySlotsText = IsChineseUi()
                ? $"{mem.SlotsUsed.Value} / {mem.SlotsTotal.Value}"
                : $"{mem.SlotsUsed.Value} of {mem.SlotsTotal.Value}";
            MemorySlotsTooltip = null;
        }
        else
        {
            ShowMemorySlots = false;
            MemorySlotsText = MetricFormatter.UnavailableDash;
            MemorySlotsTooltip = MetricFormatter.FormatAvailabilityTooltip(mem.SlotsUsed.Availability);
        }

        if (mem.FormFactor.IsAvailable && !string.IsNullOrWhiteSpace(mem.FormFactor.Value))
        {
            ShowMemoryFormFactor = true;
            MemoryFormFactorText = mem.FormFactor.Value;
            MemoryFormFactorTooltip = null;
        }
        else if (IsUnifiedMemory)
        {
            ShowMemoryFormFactor = true;
            MemoryFormFactorText = loc.GetString("Str.Perf.UnifiedMemory", "Unified memory");
            MemoryFormFactorTooltip = null;
        }
        else
        {
            ShowMemoryFormFactor = false;
            MemoryFormFactorText = MetricFormatter.UnavailableDash;
            MemoryFormFactorTooltip = MetricFormatter.FormatAvailabilityTooltip(mem.FormFactor.Availability);
        }

        // 4-segment Memory Composition Bar mapping (Win11 parity: In Use includes Compressed!)
        ulong total = mem.TotalBytes;
        ulong inUse = Math.Min(mem.UsedBytes, total);
        ulong remainingAfterInUse = total > inUse ? total - inUse : 0UL;
        ulong modified = mem.PurgeableBytes.IsAvailable
            ? Math.Min(mem.PurgeableBytes.Value, remainingAfterInUse)
            : 0UL;
        ulong remainingAfterModified = remainingAfterInUse > modified ? remainingAfterInUse - modified : 0UL;
        ulong cachedRaw = mem.CachedBytes.IsAvailable ? mem.CachedBytes.Value : 0UL;
        ulong standbyRaw = cachedRaw > modified ? cachedRaw - modified : cachedRaw;
        ulong free = Math.Min(mem.FreeBytes, remainingAfterModified);
        ulong standby = Math.Min(standbyRaw, remainingAfterModified > free ? remainingAfterModified - free : 0UL);
        if (inUse + modified + standby + free < total)
        {
            standby += total - (inUse + modified + standby + free);
        }

        MemoryInUseBytes = inUse;
        MemoryModifiedBytes = modified;
        MemoryStandbyBytes = standby;
        MemoryFreeBytes = free;
        MemoryTotalBytes = total;
    }

    private void UpdateDiskDetail(SystemSnapshot snap, string tileId)
    {
        var loc = LocalizationService.Instance;
        string rawId = tileId.StartsWith("disk:", StringComparison.Ordinal) ? tileId[5..] : tileId;
        int idx = -1;
        DiskInfo? disk = null;
        for (int i = 0; i < snap.Disks.Count; i++)
        {
            if (string.Equals(snap.Disks[i].Id, rawId, StringComparison.Ordinal))
            {
                idx = i;
                disk = snap.Disks[i];
                break;
            }
        }

        if (disk is null)
        {
            return;
        }

        bool isZh = IsChineseUi();
        string mountSuffix = FormatDiskMountTag(disk.MountPoints);
        DiskTitle = $"{loc.GetString("Str.Perf.Disk", "Disk")} {idx}{mountSuffix}";
        DiskModelSubtitle = string.IsNullOrWhiteSpace(disk.Model) ? disk.Name : disk.Model;
        DiskActiveTimeText = disk.ActiveTimePct.IsAvailable
            ? string.Format(CultureInfo.CurrentUICulture, "{0:F0}%", disk.ActiveTimePct.Value)
            : MetricFormatter.UnavailableDash;
        (DiskAvgResponseText, DiskAvgResponseTooltip) = FormatDiskLatencyMs(disk.AvgLatencyMs, isZh);
        (DiskReadSpeedText, _) = FormatDiskRateBytes(disk.ReadBytesPerSec, isZh);
        (DiskWriteSpeedText, _) = FormatDiskRateBytes(disk.WriteBytesPerSec, isZh);
        DiskReadIopsText = disk.ReadIops.IsAvailable
            ? string.Format(CultureInfo.CurrentUICulture, "{0:N0} IOPS", disk.ReadIops.Value)
            : MetricFormatter.UnavailableDash;
        DiskWriteIopsText = disk.WriteIops.IsAvailable
            ? string.Format(CultureInfo.CurrentUICulture, "{0:N0} IOPS", disk.WriteIops.Value)
            : MetricFormatter.UnavailableDash;
        DiskCapacityText = FormatDiskCapacityText(disk.TotalBytes);
        ShowDiskFormatted = disk.FormattedBytes.IsAvailable && disk.FormattedBytes.Value > 0;
        DiskFormattedText = ShowDiskFormatted
            ? FormatDiskCapacityText(disk.FormattedBytes.Value)
            : MetricFormatter.UnavailableDash;
        DiskAvailableText = MetricFormatter.FormatBytes(disk.AvailableBytes);
        DiskFileSystemText = string.IsNullOrWhiteSpace(disk.FileSystem) ? MetricFormatter.UnavailableDash : disk.FileSystem;
        DiskTypeText = PlatformFormatter.FormatDiskType(disk.DiskType);
        DiskSystemDiskText = disk.IsSystemDisk
            ? loc.GetString("Str.Status.Yes", "Yes")
            : loc.GetString("Str.Status.No", "No");
        ShowDiskPageFile = disk.HasPageFile.IsAvailable;
        DiskPageFileText = disk.HasPageFile.IsAvailable
            ? (disk.HasPageFile.Value
                ? loc.GetString("Str.Status.Yes", "Yes")
                : loc.GetString("Str.Status.No", "No"))
            : MetricFormatter.UnavailableDash;
        DiskMountPointsText = disk.MountPoints.Count > 0 ? string.Join(", ", disk.MountPoints) : MetricFormatter.UnavailableDash;

        DiskTransferRateUnitSuffix = isZh ? " MB/秒" : " MB/s";
        if (_diskSeries.TryGetValue(tileId, out var ds))
        {
            ActiveDiskActiveSeries = ds.Active;
            ActiveDiskReadSeries = ds.Read;
            ActiveDiskWriteSeries = ds.Write;

            double peakMb = Math.Max(ds.Read.MaxValue(), ds.Write.MaxValue());
            double ceilingMb = TelemetryChartControl.ComputeAutoScaleCeiling(peakMb, 0.1);
            string perSec = isZh ? "/秒" : "/s";
            DiskTransferRateMaxLabel = ceilingMb >= 1024.0
                ? string.Format(CultureInfo.CurrentUICulture, "{0:0.#} GB{1}", ceilingMb / 1024.0, perSec)
                : ceilingMb >= 1.0
                    ? string.Format(CultureInfo.CurrentUICulture, "{0:0.#} MB{1}", ceilingMb, perSec)
                    : string.Format(CultureInfo.CurrentUICulture, "{0:0} KB{1}", Math.Round(ceilingMb * 1000.0), perSec);
        }
    }

    private void UpdateNetworkDetail(SystemSnapshot snap, string tileId)
    {
        string name = tileId.StartsWith("net:", StringComparison.Ordinal) ? tileId[4..] : tileId;
        NetworkInfo? nic = snap.Networks.FirstOrDefault(n => string.Equals(n.Name, name, StringComparison.Ordinal));
        if (nic is null)
        {
            return;
        }

        string hardwareName = string.IsNullOrWhiteSpace(nic.Description) ? nic.Name : nic.Description;
        NetTitle = FormatNetworkDisplayTitle(nic);
        NetAdapterSubtitle = hardwareName;
        NetSendText = nic.TxBytesPerSec.IsAvailable
            ? FormatNetworkKbpsOrHigher(nic.TxBytesPerSec.Value * 8.0)
            : MetricFormatter.UnavailableDash;
        NetReceiveText = nic.RxBytesPerSec.IsAvailable
            ? FormatNetworkKbpsOrHigher(nic.RxBytesPerSec.Value * 8.0)
            : MetricFormatter.UnavailableDash;
        NetTotalRxText = MetricFormatter.FormatBytes(nic.RxTotalBytes);
        NetTotalTxText = MetricFormatter.FormatBytes(nic.TxTotalBytes);
        NetAdapterNameText = !string.IsNullOrWhiteSpace(nic.Name) ? nic.Name : hardwareName;
        NetConnectionTypeText = PlatformFormatter.FormatNetworkType(nic.InterfaceType);
        NetOperStateText = PlatformFormatter.FormatNetworkOperState(nic.OperState);
        NetIpv4Text = nic.Ipv4Addresses.Count > 0
            ? string.Join(", ", nic.Ipv4Addresses.Select(StripCidrPrefix))
            : MetricFormatter.UnavailableDash;
        NetIpv6Text = nic.Ipv6Addresses.Count > 0
            ? StripCidrPrefix(nic.Ipv6Addresses[0])
            : MetricFormatter.UnavailableDash;
        NetMacText = string.IsNullOrWhiteSpace(nic.MacAddress) ? MetricFormatter.UnavailableDash : nic.MacAddress;
        NetMtuText = nic.Mtu > 0 ? nic.Mtu.ToString(CultureInfo.CurrentUICulture) : MetricFormatter.UnavailableDash;

        if (nic.LinkSpeedRxBps.IsAvailable && nic.LinkSpeedRxBps.Value > 0)
        {
            NetLinkSpeedText = MetricFormatter.FormatBitsPerSec(nic.LinkSpeedRxBps.Value);
            NetLinkSpeedTooltip = null;
        }
        else if (nic.LinkSpeedTxBps.IsAvailable && nic.LinkSpeedTxBps.Value > 0)
        {
            NetLinkSpeedText = MetricFormatter.FormatBitsPerSec(nic.LinkSpeedTxBps.Value);
            NetLinkSpeedTooltip = null;
        }
        else
        {
            NetLinkSpeedText = MetricFormatter.UnavailableDash;
            NetLinkSpeedTooltip = MetricFormatter.FormatAvailabilityTooltip(nic.LinkSpeedRxBps.Availability);
        }

        if (_netSeries.TryGetValue(tileId, out var ns))
        {
            ActiveNetRxSeries = ns.Rx;
            ActiveNetTxSeries = ns.Tx;

            double peakKbps = Math.Max(ns.Rx.MaxValue(), ns.Tx.MaxValue());
            double ceilingKbps = TelemetryChartControl.ComputeAutoScaleCeiling(peakKbps, 100.0);
            NetThroughputMaxLabel = ceilingKbps >= 1_000_000.0
                ? string.Format(CultureInfo.CurrentUICulture, "{0:0.#} Gbps", ceilingKbps / 1_000_000.0)
                : ceilingKbps >= 1_000.0
                    ? string.Format(CultureInfo.CurrentUICulture, "{0:0.#} Mbps", ceilingKbps / 1_000.0)
                    : string.Format(CultureInfo.CurrentUICulture, "{0:0.#} Kbps", ceilingKbps);
        }
    }

    private void UpdateGpuDetail(SystemSnapshot snap, string tileId)
    {
        var loc = LocalizationService.Instance;
        GpuInfo? gpu = snap.Gpus.FirstOrDefault(g => $"gpu:{g.Index}:{g.Id}" == tileId);
        if (gpu is null)
        {
            return;
        }

        GpuTitle = $"{loc.GetString("Str.Perf.Gpu", "GPU")} {gpu.Index}";
        GpuModelSubtitle = gpu.Name;
        GpuUtilizationText = gpu.UtilizationPct.IsAvailable
            ? string.Format(CultureInfo.CurrentUICulture, "{0:F0}%", gpu.UtilizationPct.Value)
            : MetricFormatter.UnavailableDash;

        GpuIsUnifiedMemory = gpu.IsUnifiedMemory;
        GpuIsSleepingD3 = gpu.IsSleepingD3;

        // Dedicated GPU VRAM: NEVER collapse known DXGI VRAM total to "—" when Used is unavailable
        GpuDedicatedMemLabel = loc.GetString("Str.Perf.DedicatedGpuMemory", "Dedicated GPU memory");
        if (gpu.DedicatedMemoryTotalBytes.IsAvailable && gpu.DedicatedMemoryTotalBytes.Value > 0)
        {
            string totalText = MetricFormatter.FormatBytes(gpu.DedicatedMemoryTotalBytes.Value);
            if (gpu.DedicatedMemoryUsedBytes.IsAvailable)
            {
                GpuDedicatedMemText = $"{MetricFormatter.FormatBytes(gpu.DedicatedMemoryUsedBytes.Value)} / {totalText}";
                GpuDedicatedMemTooltip = null;
            }
            else
            {
                GpuDedicatedMemText = $"{MetricFormatter.UnavailableDash} / {totalText}";
                GpuDedicatedMemTooltip = MetricFormatter.FormatAvailabilityTooltip(gpu.DedicatedMemoryUsedBytes.Availability);
            }
        }
        else if (gpu.DedicatedMemoryUsedBytes.IsAvailable && gpu.DedicatedMemoryUsedBytes.Value > 0)
        {
            GpuDedicatedMemText = MetricFormatter.FormatBytes(gpu.DedicatedMemoryUsedBytes.Value);
            GpuDedicatedMemTooltip = null;
        }
        else
        {
            GpuDedicatedMemText = MetricFormatter.UnavailableDash;
            GpuDedicatedMemTooltip = MetricFormatter.FormatAvailabilityTooltip(gpu.DedicatedMemoryTotalBytes.Availability);
        }

        // Shared / Unified GPU memory: preserve known total even if Used is unavailable
        GpuSharedMemLabel = gpu.IsUnifiedMemory
            ? loc.GetString("Str.Perf.UnifiedGpuMemory", "Unified GPU memory")
            : loc.GetString("Str.Perf.SharedGpuMemory", "Shared GPU memory");
        if (gpu.SharedMemoryTotalBytes.IsAvailable && gpu.SharedMemoryTotalBytes.Value > 0)
        {
            string totalText = MetricFormatter.FormatBytes(gpu.SharedMemoryTotalBytes.Value);
            if (gpu.SharedMemoryUsedBytes.IsAvailable)
            {
                GpuSharedMemText = $"{MetricFormatter.FormatBytes(gpu.SharedMemoryUsedBytes.Value)} / {totalText}";
                GpuSharedMemTooltip = null;
            }
            else
            {
                GpuSharedMemText = $"{MetricFormatter.UnavailableDash} / {totalText}";
                GpuSharedMemTooltip = MetricFormatter.FormatAvailabilityTooltip(gpu.SharedMemoryUsedBytes.Availability);
            }
        }
        else if (gpu.SharedMemoryUsedBytes.IsAvailable)
        {
            GpuSharedMemText = MetricFormatter.FormatBytes(gpu.SharedMemoryUsedBytes.Value);
            GpuSharedMemTooltip = null;
        }
        else
        {
            GpuSharedMemText = MetricFormatter.UnavailableDash;
            GpuSharedMemTooltip = MetricFormatter.FormatAvailabilityTooltip(gpu.SharedMemoryTotalBytes.Availability);
        }

        ShowGpuTemperature = gpu.TemperatureCelsius.IsAvailable;
        (GpuTempText, GpuTempTooltip) = PlatformFormatter.FormatMetricTempC(gpu.TemperatureCelsius);

        ShowGpuPower = gpu.PowerWatts.IsAvailable;
        (GpuPowerText, GpuPowerTooltip) = PlatformFormatter.FormatMetricWatts(gpu.PowerWatts);

        ShowGpuClock = gpu.CoreClockMhz.IsAvailable;
        (GpuClockText, GpuClockTooltip) = PlatformFormatter.FormatMetricFreqMhz(gpu.CoreClockMhz);

        GpuCoreCountText = gpu.CoreCount.IsAvailable
            ? gpu.CoreCount.Value.ToString(CultureInfo.CurrentUICulture)
            : MetricFormatter.UnavailableDash;
        GpuDriverVersionText = gpu.DriverVersion.IsAvailable && !string.IsNullOrWhiteSpace(gpu.DriverVersion.Value)
            ? gpu.DriverVersion.Value
            : MetricFormatter.UnavailableDash;
        GpuGraphicsApiText = PlatformFormatter.FormatPlatformGraphicsApi(snap.Host.Platform);

        GpuHasEngines = gpu.Engine3dPct.IsAvailable || gpu.EngineCopyPct.IsAvailable ||
                        gpu.EngineVideoDecodePct.IsAvailable || gpu.EngineVideoEncodePct.IsAvailable;

        if (gpu.DedicatedMemoryTotalBytes.IsAvailable && gpu.DedicatedMemoryTotalBytes.Value > 0 && gpu.DedicatedMemoryUsedBytes.IsAvailable)
        {
            ShowGpuMemoryChart = true;
            GpuMemoryChartTitle = GpuDedicatedMemLabel;
            GpuMemoryChartMaxLabel = MetricFormatter.FormatBytes(gpu.DedicatedMemoryTotalBytes.Value);
        }
        else if (gpu.SharedMemoryTotalBytes.IsAvailable && gpu.SharedMemoryTotalBytes.Value > 0 && gpu.SharedMemoryUsedBytes.IsAvailable)
        {
            ShowGpuMemoryChart = true;
            GpuMemoryChartTitle = GpuSharedMemLabel;
            GpuMemoryChartMaxLabel = MetricFormatter.FormatBytes(gpu.SharedMemoryTotalBytes.Value);
        }
        else
        {
            ShowGpuMemoryChart = false;
            GpuMemoryChartTitle = loc.GetString("Str.Perf.GpuMemory", "GPU Memory");
            GpuMemoryChartMaxLabel = string.Empty;
        }

        if (_gpuSeries.TryGetValue(tileId, out var gs))
        {
            ActiveGpuOverallSeries = gs.Overall;
            ActiveGpu3dSeries = gs.E3d;
            ActiveGpuCopySeries = gs.Copy;
            ActiveGpuDecodeSeries = gs.Decode;
            ActiveGpuEncodeSeries = gs.Encode;
            ActiveGpuMemorySeries = gs.Memory;
        }
    }

    private void EnsureCoreSeriesCount(IReadOnlyList<CpuCoreInfo> cores)
    {
        if (_coreSeries.Count == cores.Count)
        {
            for (int i = 0; i < cores.Count; i++)
            {
                _coreSeries[i].Label = FormatCoreLabel(cores[i]);
            }

            return;
        }

        _coreSeries.Clear();
        _coreKernelSeries.Clear();
        for (int i = 0; i < cores.Count; i++)
        {
            string label = FormatCoreLabel(cores[i]);
            _coreSeries.Add(new RingSeries(RingSeries.DefaultCapacity, label));
            _coreKernelSeries.Add(new RingSeries(RingSeries.DefaultCapacity, $"{label} Kernel"));
        }

        OnPropertyChanged(nameof(CoreSeriesList));
        OnPropertyChanged(nameof(CoreKernelSeriesList));
    }

    private static bool IsChineseUi() =>
        LocalizationService.Instance.ResolvedLanguageCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

    private static string FormatDiskMountTag(IReadOnlyList<string> mountPoints)
    {
        if (mountPoints.Count == 0)
        {
            return string.Empty;
        }

        string primary = mountPoints[0].Trim();
        if (string.IsNullOrEmpty(primary))
        {
            return string.Empty;
        }

        // Strip trailing backslash on Windows drive letters (e.g., "C:\" -> "C:") while preserving POSIX "/".
        if (primary.Length > 1 && primary.EndsWith('\\'))
        {
            primary = primary.TrimEnd('\\');
        }
        else if (primary.Length >= 3 && char.IsLetter(primary[0]) && primary[1] == ':' && primary.EndsWith('/'))
        {
            primary = primary.TrimEnd('/');
        }

        return string.IsNullOrEmpty(primary) ? string.Empty : $" ({primary})";
    }

    private static (string Text, string? Tooltip) FormatDiskLatencyMs(MetricValue<double> metric, bool isZh)
    {
        if (!metric.IsAvailable || !double.IsFinite(metric.Value) || metric.Value < 0)
        {
            return (MetricFormatter.UnavailableDash, MetricFormatter.FormatAvailabilityTooltip(metric.Availability));
        }

        string unit = isZh ? "毫秒" : "ms";
        return (string.Format(CultureInfo.CurrentUICulture, "{0:F1} {1}", metric.Value, unit), null);
    }

    private static (string Text, string? Tooltip) FormatDiskRateBytes(MetricValue<double> metric, bool isZh)
    {
        if (!metric.IsAvailable || !double.IsFinite(metric.Value) || metric.Value < 0)
        {
            return (MetricFormatter.UnavailableDash, MetricFormatter.FormatAvailabilityTooltip(metric.Availability));
        }

        return (FormatDiskRateValue(metric.Value, isZh), null);
    }

    private static string FormatDiskRateValue(double bytesPerSec, bool isZh)
    {
        const double kiB = 1024.0;
        const double miB = 1024.0 * 1024.0;
        const double giB = 1024.0 * 1024.0 * 1024.0;

        string perSec = isZh ? "/秒" : "/s";
        if (!double.IsFinite(bytesPerSec) || bytesPerSec < 51.2)
        {
            return $"0 KB{perSec}";
        }

        var culture = CultureInfo.CurrentUICulture;
        if (bytesPerSec < miB)
        {
            double kb = bytesPerSec / kiB;
            return kb >= 100.0
                ? string.Format(culture, "{0:F0} KB{1}", kb, perSec)
                : string.Format(culture, "{0:F1} KB{1}", kb, perSec);
        }

        if (bytesPerSec < giB)
        {
            return string.Format(culture, "{0:F1} MB{1}", bytesPerSec / miB, perSec);
        }

        return string.Format(culture, "{0:F2} GB{1}", bytesPerSec / giB, perSec);
    }

    private static (string Text, string? Tooltip) FormatPlainMetricCount(MetricValue<uint> metric) =>
        metric.IsAvailable
            ? (metric.Value.ToString(CultureInfo.CurrentUICulture), null)
            : (MetricFormatter.UnavailableDash, MetricFormatter.FormatAvailabilityTooltip(metric.Availability));

    private static (string Text, string? Tooltip) FormatPlainMetricCount(MetricValue<ulong> metric) =>
        metric.IsAvailable
            ? (metric.Value.ToString(CultureInfo.CurrentUICulture), null)
            : (MetricFormatter.UnavailableDash, MetricFormatter.FormatAvailabilityTooltip(metric.Availability));

    private static string FormatPoolBytes(ulong bytes)
    {
        const double miB = 1024.0 * 1024.0;
        const double giB = 1024.0 * 1024.0 * 1024.0;
        if (bytes >= miB && bytes < giB)
        {
            double mb = bytes / miB;
            if (mb >= 100.0)
            {
                return string.Format(CultureInfo.CurrentUICulture, "{0:F0} MB", mb);
            }
        }

        return MetricFormatter.FormatBytes(bytes);
    }

    private static (string Text, string? Tooltip) FormatMetricPoolBytes(MetricValue<ulong> metric) =>
        metric.IsAvailable
            ? (FormatPoolBytes(metric.Value), null)
            : (MetricFormatter.UnavailableDash, MetricFormatter.FormatAvailabilityTooltip(metric.Availability));

    private static string FormatCompactByteRatio(ulong usedBytes, ulong totalBytes)
    {
        string usedText = FormatPoolBytes(usedBytes);
        string totalText = FormatPoolBytes(totalBytes);

        int usedSpace = usedText.LastIndexOf(' ');
        int totalSpace = totalText.LastIndexOf(' ');
        if (usedSpace > 0 && totalSpace > 0)
        {
            string usedUnit = usedText[(usedSpace + 1)..];
            string totalUnit = totalText[(totalSpace + 1)..];
            if (string.Equals(usedUnit, totalUnit, StringComparison.Ordinal))
            {
                return $"{usedText[..usedSpace]}/{totalText[..totalSpace]} {totalUnit}";
            }
        }

        return $"{usedText}/{totalText}";
    }

    private static string FormatNetworkTileRates(double txBitsPerSec, double rxBitsPerSec, LocalizationService loc, bool isZh)
    {
        double safeTx = double.IsFinite(txBitsPerSec) && txBitsPerSec > 0 ? txBitsPerSec : 0.0;
        double safeRx = double.IsFinite(rxBitsPerSec) && rxBitsPerSec > 0 ? rxBitsPerSec : 0.0;
        double peak = Math.Max(safeTx, safeRx);

        double divisor;
        string unit;
        if (peak >= 999_500_000.0)
        {
            divisor = 1_000_000_000.0;
            unit = "Gbps";
        }
        else if (peak >= 999_500.0)
        {
            divisor = 1_000_000.0;
            unit = "Mbps";
        }
        else
        {
            divisor = 1_000.0;
            unit = "Kbps";
        }

        string rawSend = loc.GetString("Str.Perf.Send", isZh ? "发送" : "S");
        string rawRecv = loc.GetString("Str.Perf.Receive", isZh ? "接收" : "R");
        string sendLabel = string.Equals(rawSend, "Send", StringComparison.OrdinalIgnoreCase) ? "S" : rawSend;
        string recvLabel = string.Equals(rawRecv, "Receive", StringComparison.OrdinalIgnoreCase) ? "R" : rawRecv;

        string txText = FormatCompactTileRateNumber(safeTx / divisor, isKbps: unit == "Kbps");
        string rxText = FormatCompactTileRateNumber(safeRx / divisor, isKbps: unit == "Kbps");
        return $"{sendLabel}: {txText} {recvLabel}: {rxText} {unit}";
    }

    private static string FormatNetworkKbpsOrHigher(double bitsPerSec)
    {
        if (!double.IsFinite(bitsPerSec) || bitsPerSec < 50.0)
        {
            return "0 Kbps";
        }

        var culture = CultureInfo.CurrentUICulture;
        if (bitsPerSec < 1_000_000.0)
        {
            double kbps = bitsPerSec / 1_000.0;
            return kbps >= 10.0
                ? string.Format(culture, "{0:F0} Kbps", kbps)
                : string.Format(culture, "{0:0.#} Kbps", kbps);
        }

        if (bitsPerSec < 1_000_000_000.0)
        {
            return string.Format(culture, "{0:0.#} Mbps", bitsPerSec / 1_000_000.0);
        }

        return string.Format(culture, "{0:0.##} Gbps", bitsPerSec / 1_000_000_000.0);
    }

    private static string StripCidrPrefix(string ip)
    {
        if (string.IsNullOrWhiteSpace(ip))
        {
            return ip;
        }

        int slash = ip.IndexOf('/');
        return slash > 0 ? ip[..slash] : ip;
    }

    private static string FormatCompactTileRateNumber(double value, bool isKbps)
    {
        if (!double.IsFinite(value) || value < 0.05)
        {
            return "0";
        }

        var culture = CultureInfo.CurrentUICulture;
        if (isKbps)
        {
            return value >= 10.0
                ? string.Format(culture, "{0:F0}", value)
                : string.Format(culture, "{0:0.0}", value);
        }

        return value >= 100.0
            ? string.Format(culture, "{0:F0}", value)
            : string.Format(culture, "{0:0.#}", value);
    }

    private static (string Text, string? Tooltip) FormatCleanCacheBytes(MetricValue<ulong> metric)
    {
        if (!metric.IsAvailable)
        {
            return (MetricFormatter.UnavailableDash, MetricFormatter.FormatAvailabilityTooltip(metric.Availability));
        }

        ulong bytes = metric.Value;
        var culture = CultureInfo.CurrentUICulture;
        if (bytes >= 1024UL * 1024UL)
        {
            double mb = bytes / (1024.0 * 1024.0);
            string fmt = Math.Abs(mb - Math.Round(mb)) < 0.05 ? "{0:F0} MB" : "{0:F1} MB";
            return (string.Format(culture, fmt, mb), null);
        }

        if (bytes >= 1024UL)
        {
            double kb = bytes / 1024.0;
            string fmt = Math.Abs(kb - Math.Round(kb)) < 0.05 ? "{0:F0} KB" : "{0:F1} KB";
            return (string.Format(culture, fmt, kb), null);
        }

        return (string.Format(culture, "{0:N0} B", bytes), null);
    }

    private static string FormatDiskCapacityText(ulong bytes)
    {
        if (bytes == 0)
        {
            return MetricFormatter.UnavailableDash;
        }

        var culture = CultureInfo.CurrentUICulture;
        double gb = bytes / (1024.0 * 1024.0 * 1024.0);
        if (gb >= 1024.0)
        {
            double tb = gb / 1024.0;
            return string.Format(culture, "{0:0.##} TB", tb);
        }

        if (gb >= 100.0)
        {
            return string.Format(culture, "{0:F0} GB", Math.Round(gb));
        }

        return string.Format(culture, "{0:0.#} GB", gb);
    }

    private static string FormatCoreLabel(CpuCoreInfo core) => core.Tier switch
    {
        CoreTier.Performance => $"P{core.Index}",
        CoreTier.Efficiency => $"E{core.Index}",
        CoreTier.Super => $"S{core.Index}",
        _ => string.IsNullOrWhiteSpace(core.Name) ? $"CPU {core.Index}" : core.Name,
    };

    private static string FormatNetworkDisplayTitle(NetworkInfo nic)
    {
        var loc = LocalizationService.Instance;
        string name = nic.Name?.Trim() ?? string.Empty;

        if (nic.InterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wifi)
        {
            string typeLabel = nic.InterfaceType == NetworkInterfaceType.Wifi
                ? loc.GetString("Str.Perf.Wifi", "Wi-Fi")
                : loc.GetString("Str.Perf.Ethernet", "Ethernet");

            if (string.IsNullOrEmpty(name) || IsGenericNetworkInterfaceName(name, nic.InterfaceType, typeLabel))
            {
                return typeLabel;
            }

            if (StartsWithNetworkTypePrefix(name, nic.InterfaceType, typeLabel))
            {
                return name;
            }

            return $"{typeLabel} ({name})";
        }

        // Never wrap unknown/virtual adapters as "Network (以太网)"; show adapter name directly when non-empty.
        if (!string.IsNullOrEmpty(name))
        {
            return name;
        }

        return PlatformFormatter.FormatNetworkType(nic.InterfaceType);
    }

    private static bool IsGenericNetworkInterfaceName(string name, NetworkInterfaceType type, string localizedTypeLabel)
    {
        if (string.Equals(name, localizedTypeLabel, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return type switch
        {
            NetworkInterfaceType.Ethernet =>
                string.Equals(name, "Ethernet", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "以太网", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Local Area Connection", StringComparison.OrdinalIgnoreCase),
            NetworkInterfaceType.Wifi =>
                string.Equals(name, "Wi-Fi", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "WiFi", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "WLAN", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "无线网络连接", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    private static bool StartsWithNetworkTypePrefix(string name, NetworkInterfaceType type, string localizedTypeLabel)
    {
        if (name.StartsWith(localizedTypeLabel + " ", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return type switch
        {
            NetworkInterfaceType.Ethernet =>
                name.StartsWith("Ethernet ", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("以太网 ", StringComparison.OrdinalIgnoreCase),
            NetworkInterfaceType.Wifi =>
                name.StartsWith("Wi-Fi ", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("WiFi ", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("WLAN ", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    private static bool IsLoopbackName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return false;
        }

        string name = rawName.Trim();
        return string.Equals(name, "lo", StringComparison.OrdinalIgnoreCase) ||
               (name.Length > 2 &&
                name.StartsWith("lo", StringComparison.OrdinalIgnoreCase) &&
                char.IsAsciiDigit(name[2]));
    }

    private static bool IsVirtualOrTunnelInterface(NetworkInfo nic)
    {
        if (nic.InterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Virtual)
        {
            return true;
        }

        if (IsLoopbackName(nic.Name))
        {
            return true;
        }

        string name = nic.Name?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            return false;
        }

        if (name.StartsWith("utun", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("awdl", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("llw", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("bridge", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("gif", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("stf", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("anpi", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("vmenet", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("vmnet", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("feth", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("pktap", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("vboxnet", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("docker", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("veth", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("virbr", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("tailscale", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("xhc", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (name.StartsWith("ap", StringComparison.OrdinalIgnoreCase) &&
            (nic.InterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wifi) ||
             name.Length == 2 ||
             char.IsAsciiDigit(name[2])))
        {
            return true;
        }

        return false;
    }

    private static List<NetworkInfo> SelectDisplayNetworks(IReadOnlyList<NetworkInfo> networks)
    {
        var physicalActive = networks
            .Where(n => !IsVirtualOrTunnelInterface(n) &&
                        n.OperState == NetworkOperState.Up &&
                        (n.Ipv4Addresses.Count > 0 || n.RxTotalBytes > 0 || n.TxTotalBytes > 0))
            .OrderByDescending(n => n.InterfaceType is NetworkInterfaceType.Wifi or NetworkInterfaceType.Ethernet)
            .ThenByDescending(n => n.Ipv4Addresses.Count > 0)
            .ThenByDescending(n => n.RxTotalBytes + n.TxTotalBytes)
            .Take(2)
            .ToList();

        if (physicalActive.Count > 0)
        {
            return physicalActive;
        }

        var physicalFallback = networks
            .Where(n => !IsVirtualOrTunnelInterface(n))
            .OrderByDescending(n => n.OperState == NetworkOperState.Up)
            .ThenByDescending(n => n.InterfaceType is NetworkInterfaceType.Wifi or NetworkInterfaceType.Ethernet)
            .ThenByDescending(n => n.Ipv4Addresses.Count > 0)
            .ThenByDescending(n => n.RxTotalBytes + n.TxTotalBytes)
            .Take(1)
            .ToList();

        if (physicalFallback.Count > 0)
        {
            return physicalFallback;
        }

        var virtualFallback = networks
            .Where(n => n.InterfaceType != NetworkInterfaceType.Loopback && !IsLoopbackName(n.Name))
            .OrderByDescending(n => n.OperState == NetworkOperState.Up)
            .ThenByDescending(n => n.Ipv4Addresses.Count > 0)
            .ThenByDescending(n => n.RxTotalBytes + n.TxTotalBytes)
            .Take(1)
            .ToList();

        if (virtualFallback.Count > 0)
        {
            return virtualFallback;
        }

        return networks.Count > 0 ? [networks[0]] : [];
    }

    private string BuildCopySummary(SystemSnapshot snap, PerformanceTileViewModel tile)
    {
        var sb = new StringBuilder();
        switch (tile.Kind)
        {
            case PerformanceSubsystemKind.Cpu:
                sb.AppendLine($"CPU\t{CpuModelName}");
                sb.AppendLine();
                sb.AppendLine($"\tBase speed:\t{CpuBaseSpeedText}");
                sb.AppendLine($"\tSockets:\t{CpuSocketsText}");
                sb.AppendLine($"\tCores:\t{CpuCoresText}");
                sb.AppendLine($"\tLogical processors:\t{CpuLogicalProcessorsText}");
                sb.AppendLine($"\tVirtualization:\t{CpuVirtualizationText}");
                sb.AppendLine($"\tL1 cache:\t{CpuL1CacheText}");
                sb.AppendLine($"\tL2 cache:\t{CpuL2CacheText}");
                sb.AppendLine($"\tL3 cache:\t{CpuL3CacheText}");
                sb.AppendLine();
                sb.AppendLine($"\tUtilization\t{CpuUtilizationText}");
                sb.AppendLine($"\tSpeed\t{CpuSpeedText}");
                sb.AppendLine($"\tUp time\t{CpuUptimeText}");
                sb.AppendLine($"\tProcesses\t{CpuProcessesText}");
                sb.AppendLine($"\tThreads\t{CpuThreadsText}");
                sb.AppendLine($"\t{CpuHandlesLabel}\t{CpuHandlesText}");
                break;

            case PerformanceSubsystemKind.Memory:
                sb.AppendLine($"Memory\t{MemoryHardwareSubtitle}");
                sb.AppendLine();
                sb.AppendLine($"\tIn use:\t{MemoryInUseText}");
                sb.AppendLine($"\tAvailable:\t{MemoryAvailableText}");
                sb.AppendLine($"\t{MemoryCommittedLabel}:\t{MemoryCommittedText}");
                sb.AppendLine($"\tCached:\t{MemoryCachedText}");
                sb.AppendLine($"\t{MemoryPool1Label}:\t{MemoryPool1Text}");
                sb.AppendLine($"\t{MemoryPool2Label}:\t{MemoryPool2Text}");
                sb.AppendLine($"\tSpeed:\t{MemorySpeedText}");
                sb.AppendLine($"\tForm factor:\t{MemoryFormFactorText}");
                break;

            case PerformanceSubsystemKind.Disk:
                sb.AppendLine($"{DiskTitle}\t{DiskModelSubtitle}");
                sb.AppendLine();
                sb.AppendLine($"\tCapacity:\t{DiskCapacityText}");
                sb.AppendLine($"\tAvailable:\t{DiskAvailableText}");
                sb.AppendLine($"\tType:\t{DiskTypeText}");
                sb.AppendLine($"\tFile system:\t{DiskFileSystemText}");
                sb.AppendLine($"\tActive time:\t{DiskActiveTimeText}");
                sb.AppendLine($"\tRead speed:\t{DiskReadSpeedText}");
                sb.AppendLine($"\tWrite speed:\t{DiskWriteSpeedText}");
                sb.AppendLine($"\tAverage response time:\t{DiskAvgResponseText}");
                break;

            case PerformanceSubsystemKind.Network:
                sb.AppendLine($"{NetTitle}\t{NetAdapterSubtitle}");
                sb.AppendLine();
                sb.AppendLine($"\tConnection type:\t{NetConnectionTypeText}");
                sb.AppendLine($"\tStatus:\t{NetOperStateText}");
                sb.AppendLine($"\tIPv4 address:\t{NetIpv4Text}");
                sb.AppendLine($"\tIPv6 address:\t{NetIpv6Text}");
                sb.AppendLine($"\tMAC address:\t{NetMacText}");
                sb.AppendLine($"\tSend:\t{NetSendText}");
                sb.AppendLine($"\tReceive:\t{NetReceiveText}");
                break;

            case PerformanceSubsystemKind.Gpu:
                sb.AppendLine($"{GpuTitle}\t{GpuModelSubtitle}");
                sb.AppendLine();
                sb.AppendLine($"\tUtilization:\t{GpuUtilizationText}");
                sb.AppendLine($"\t{GpuDedicatedMemLabel}:\t{GpuDedicatedMemText}");
                sb.AppendLine($"\t{GpuSharedMemLabel}:\t{GpuSharedMemText}");
                sb.AppendLine($"\tTemperature:\t{GpuTempText}");
                sb.AppendLine($"\tPower:\t{GpuPowerText}");
                sb.AppendLine($"\tClock:\t{GpuClockText}");
                sb.AppendLine($"\tGraphics API:\t{GpuGraphicsApiText}");
                break;
        }

        return sb.ToString().TrimEnd();
    }
}
