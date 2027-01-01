using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Controls;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;
using CtrlShiftEsc.UI.Services;

namespace CtrlShiftEsc.UI.ViewModels;

public sealed partial class PerformanceViewModel : ObservableObject
{
    // Windows 11 25H2 (Build 26200) live-measured ChartView / DarkMode::ChartView palette
    private static readonly Color CpuLightStroke = Color.Parse("#FF006F91");
    private static readonly Color CpuLightFill = Color.Parse("#4D38BFEF");
    private static readonly Color CpuDarkStroke = Color.Parse("#FF39B8E3");
    private static readonly Color CpuDarkFill = Color.Parse("#6600566E");

    private static readonly Color MemoryLightStroke = Color.Parse("#FF095BDE");
    private static readonly Color MemoryLightFill = Color.Parse("#4D4C9AFF");
    private static readonly Color MemoryDarkStroke = Color.Parse("#FF5C9EFA");
    private static readonly Color MemoryDarkFill = Color.Parse("#6600225C");

    private static readonly Color DiskLightStroke = Color.Parse("#FF4A7500");
    private static readonly Color DiskLightFill = Color.Parse("#4D7DDB0A");
    private static readonly Color DiskDarkStroke = Color.Parse("#FF84C718");
    private static readonly Color DiskDarkFill = Color.Parse("#664B7500");

    private static readonly Color NetLightStroke = Color.Parse("#FFBF174F");
    private static readonly Color NetLightFill = Color.Parse("#4DF36D92");
    private static readonly Color NetDarkStroke = Color.Parse("#FFF5628E");
    private static readonly Color NetDarkFill = Color.Parse("#6682002F");

    private static readonly Color GpuLightStroke = Color.Parse("#FF7E13F0");
    private static readonly Color GpuLightFill = Color.Parse("#4DA564FF");
    private static readonly Color GpuDarkStroke = Color.Parse("#FFDE68F2");
    private static readonly Color GpuDarkFill = Color.Parse("#667D008A");

    private sealed class GpuSeriesState
    {
        public RingSeries Overall { get; }
        public RingSeries DedicatedMemory { get; }
        public RingSeries SharedMemory { get; }
        public Dictionary<string, RingSeries> EngineSeries { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> AvailableEngineNames { get; } = [];
        public string[] SelectedSlotEngines { get; } = ["3D", "Copy", "Video Encode", "Video Decode"];
        public string SingleEngineName { get; set; } = "3D";
        public bool DefaultSlotsInitialized { get; set; }

        public GpuSeriesState(uint gpuIndex)
        {
            Overall = new RingSeries(RingSeries.DefaultCapacity, $"GPU {gpuIndex}");
            DedicatedMemory = new RingSeries(RingSeries.DefaultCapacity, "Dedicated GPU memory");
            SharedMemory = new RingSeries(RingSeries.DefaultCapacity, "Shared GPU memory");
        }

        public RingSeries GetOrCreateEngineSeries(string engineName)
        {
            if (!EngineSeries.TryGetValue(engineName, out RingSeries? series))
            {
                series = new RingSeries(RingSeries.DefaultCapacity, engineName);
                EngineSeries[engineName] = series;
            }

            return series;
        }
    }

    private readonly IUiInteractionHost _host;
    private readonly Dictionary<string, PerformanceTileViewModel> _tilesById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (RingSeries Active, RingSeries Read, RingSeries Write)> _diskSeries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (RingSeries Rx, RingSeries Tx)> _netSeries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GpuSeriesState> _gpuSeries = new(StringComparer.Ordinal);

    private readonly List<RingSeries> _coreSeries = [];
    private readonly List<RingSeries> _coreKernelSeries = [];

    private SystemSnapshot? _lastSnapshot;
    private List<NetworkInfo> _lastDisplayNics = [];
    private bool _suppressSettingsSync;
    private bool _isPageActive = true;
    private bool _pendingUiRefresh;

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
    public bool IsPageActive => _isPageActive;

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
    [NotifyPropertyChangedFor(nameof(ShowMasterDetailSplitter))]
    private bool _isSummaryView;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowMasterDetailSplitter))]
    [NotifyPropertyChangedFor(nameof(ShowGpuDedicatedMemoryChartSection))]
    [NotifyPropertyChangedFor(nameof(ShowGpuSharedMemoryChartSection))]
    [NotifyPropertyChangedFor(nameof(ShowGpuAnyMemoryChartSection))]
    private bool _isGraphSummaryView;

    public bool ShowMasterDetailSplitter => !IsSummaryView && !IsGraphSummaryView;

    [ObservableProperty] private bool _hideSidebarGraphs;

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

    [ObservableProperty] private string _timeWindowLabel = "60 seconds";
    [ObservableProperty] private double _sampleIntervalSeconds = 1.0;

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
    [ObservableProperty] private bool _showCpuL2Cache = true;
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
    [ObservableProperty] private string _memoryHardwareReservedText = "—";
    [ObservableProperty] private bool _showMemorySpeed;
    [ObservableProperty] private bool _showMemorySlots;
    [ObservableProperty] private bool _showMemoryFormFactor;
    [ObservableProperty] private bool _showMemoryHardwareReserved;
    [ObservableProperty] private bool _showMemoryPressure;
    [ObservableProperty] private bool _isUnifiedMemory;
    [ObservableProperty] private ulong _memoryInUseBytes;
    [ObservableProperty] private ulong _memoryCompressedBytes;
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
    [ObservableProperty] private string _netDnsNameText = string.Empty;
    [ObservableProperty] private bool _showNetDnsName;
    [ObservableProperty] private string _netConnectionTypeText = "—";
    [ObservableProperty] private string _netOperStateText = "—";
    [ObservableProperty] private string _netIpv4Text = "—";
    [ObservableProperty] private string _netIpv6Text = "—";
    [ObservableProperty] private string _netMacText = "—";
    [ObservableProperty] private string _netLinkSpeedText = "—";
    [ObservableProperty] private string? _netLinkSpeedTooltip;
    [ObservableProperty] private bool _showNetLinkSpeed;
    [ObservableProperty] private string _netMtuText = "—";
    [ObservableProperty] private RingSeries? _activeNetRxSeries;
    [ObservableProperty] private RingSeries? _activeNetTxSeries;

    // ===================== GPU DETAIL FIELDS (Win11 24H2/25H2 1:1) =====================
    [ObservableProperty] private string _gpuTitle = "GPU";
    [ObservableProperty] private string _gpuModelSubtitle = string.Empty;
    [ObservableProperty] private string _gpuUtilizationText = "—";
    [ObservableProperty] private string _gpuCombinedMemText = "—";
    [ObservableProperty] private bool _showGpuCombinedMem;
    [ObservableProperty] private string _gpuDedicatedMemLabel = "Dedicated GPU memory";
    [ObservableProperty] private string _gpuDedicatedMemText = "—";
    [ObservableProperty] private string? _gpuDedicatedMemTooltip;
    [ObservableProperty] private bool _showGpuDedicatedMem;
    [ObservableProperty] private string _gpuSharedMemLabel = "Shared GPU memory";
    [ObservableProperty] private string _gpuSharedMemText = "—";
    [ObservableProperty] private string? _gpuSharedMemTooltip;
    [ObservableProperty] private bool _showGpuSharedMem;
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
    [ObservableProperty] private bool _showGpuCoreCount;
    [ObservableProperty] private string _gpuDriverVersionText = "—";
    [ObservableProperty] private bool _showGpuDriverVersion;
    [ObservableProperty] private string _gpuDriverDateText = "—";
    [ObservableProperty] private bool _showGpuDriverDate;
    [ObservableProperty] private string _gpuGraphicsApiLabel = "DirectX version";
    [ObservableProperty] private string _gpuGraphicsApiText = "—";
    [ObservableProperty] private bool _showGpuGraphicsApi;
    [ObservableProperty] private string _gpuPhysicalLocationText = "—";
    [ObservableProperty] private bool _showGpuPhysicalLocation;
    [ObservableProperty] private string _gpuHardwareReservedText = "—";
    [ObservableProperty] private bool _showGpuHardwareReserved;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowGpuMultiEngineGrid))]
    [NotifyPropertyChangedFor(nameof(ShowGpuSingleEngineChart))]
    [NotifyPropertyChangedFor(nameof(ShowGpuOverallFallbackChart))]
    private bool _gpuHasEngines;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowGpuMultiEngineGrid))]
    [NotifyPropertyChangedFor(nameof(ShowGpuSingleEngineChart))]
    private bool _showGpuSingleEngine;

    public bool ShowGpuMultiEngineGrid => GpuHasEngines && !ShowGpuSingleEngine;
    public bool ShowGpuSingleEngineChart => GpuHasEngines && ShowGpuSingleEngine;
    public bool ShowGpuOverallFallbackChart => !GpuHasEngines;

    [ObservableProperty] private bool _gpuIsUnifiedMemory;
    [ObservableProperty] private bool _gpuIsSleepingD3;

    // 4 dynamic engine slots + Single engine mode selector
    [ObservableProperty] private string _gpuSlot0Name = "3D";
    [ObservableProperty] private string _gpuSlot0PctText = "0%";
    [ObservableProperty] private string _gpuSlot1Name = "Copy";
    [ObservableProperty] private string _gpuSlot1PctText = "0%";
    [ObservableProperty] private string _gpuSlot2Name = "Video Encode";
    [ObservableProperty] private string _gpuSlot2PctText = "0%";
    [ObservableProperty] private string _gpuSlot3Name = "Video Decode";
    [ObservableProperty] private string _gpuSlot3PctText = "0%";
    [ObservableProperty] private string _gpuSingleEngineName = "3D";
    [ObservableProperty] private string _gpuSingleEnginePctText = "0%";
    [ObservableProperty] private IReadOnlyList<string> _availableGpuEngines = Array.Empty<string>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowGpuDedicatedMemoryChartSection))]
    [NotifyPropertyChangedFor(nameof(ShowGpuAnyMemoryChartSection))]
    private bool _showGpuDedicatedMemoryChart;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowGpuSharedMemoryChartSection))]
    [NotifyPropertyChangedFor(nameof(ShowGpuAnyMemoryChartSection))]
    private bool _showGpuSharedMemoryChart;

    public bool ShowGpuDedicatedMemoryChartSection => ShowGpuDedicatedMemoryChart && !IsGraphSummaryView;
    public bool ShowGpuSharedMemoryChartSection => ShowGpuSharedMemoryChart && !IsGraphSummaryView;
    public bool ShowGpuAnyMemoryChartSection => (ShowGpuDedicatedMemoryChart || ShowGpuSharedMemoryChart) && !IsGraphSummaryView;

    [ObservableProperty] private string _gpuDedicatedMemChartMaxLabel = string.Empty;
    [ObservableProperty] private string _gpuSharedMemChartTitle = "Shared GPU memory";
    [ObservableProperty] private string _gpuSharedMemChartMaxLabel = string.Empty;

    [ObservableProperty] private RingSeries? _activeGpuOverallSeries;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveGpu3dSeries))]
    private RingSeries? _activeGpuSlot0Series;
    [ObservableProperty] private RingSeries? _activeGpuSlot1Series;
    [ObservableProperty] private RingSeries? _activeGpuSlot2Series;
    [ObservableProperty] private RingSeries? _activeGpuSlot3Series;
    [ObservableProperty] private RingSeries? _activeGpuSingleSeries;
    [ObservableProperty] private RingSeries? _activeGpuDedicatedMemorySeries;
    [ObservableProperty] private RingSeries? _activeGpuSharedMemorySeries;

    /// <summary>Compatibility alias pointing to Slot 0 (defaults to 3D engine).</summary>
    public RingSeries? ActiveGpu3dSeries => ActiveGpuSlot0Series;

    /// <summary>
    /// Controls whether UI label/detail updates and chart invalidation events are emitted on
    /// every tick. Ring buffers always stay live regardless of visibility so switching back to
    /// Performance shows an uninterrupted 60-second history.
    /// </summary>
    public void SetPageActive(bool active)
    {
        if (_isPageActive == active)
        {
            return;
        }

        _isPageActive = active;
        if (active && _pendingUiRefresh && _lastSnapshot is not null)
        {
            _pendingUiRefresh = false;
            FlushVisibleUiState(_lastSnapshot, _lastDisplayNics);
        }
    }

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
        if (_isPageActive)
        {
            ChartsUpdated?.Invoke(this, EventArgs.Empty);
        }
    }

    partial void OnShowLogicalProcessorsChanged(bool value)
    {
        if (!_suppressSettingsSync)
        {
            _host.Settings.Current.CpuShowLogicalProcessors = value;
            _host.Settings.Save();
        }

        if (_isPageActive)
        {
            ChartsUpdated?.Invoke(this, EventArgs.Empty);
        }
    }

    partial void OnShowKernelTimesChanged(bool value)
    {
        if (!_suppressSettingsSync)
        {
            _host.Settings.Current.CpuShowKernelTimes = value;
            _host.Settings.Save();
        }

        if (_isPageActive)
        {
            ChartsUpdated?.Invoke(this, EventArgs.Empty);
        }
    }

    partial void OnIsSummaryViewChanged(bool value)
    {
        if (value && IsGraphSummaryView)
        {
            IsGraphSummaryView = false;
        }
    }

    partial void OnIsGraphSummaryViewChanged(bool value)
    {
        if (value && IsSummaryView)
        {
            IsSummaryView = false;
        }

        if (_isPageActive)
        {
            ChartsUpdated?.Invoke(this, EventArgs.Empty);
        }
    }

    partial void OnShowGpuSingleEngineChanged(bool value)
    {
        if (_isPageActive)
        {
            ChartsUpdated?.Invoke(this, EventArgs.Empty);
        }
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
        IsGraphSummaryView = false;
        ShowGpuSingleEngine = false;
        SyncSettingsFromHost();
        UpdateTimeWindowLabel();
        if (_isPageActive)
        {
            ChartsUpdated?.Invoke(this, EventArgs.Empty);
        }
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

        if (_isPageActive)
        {
            ChartsUpdated?.Invoke(this, EventArgs.Empty);
        }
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
            if (_isPageActive)
            {
                UpdateTileLabels(_lastSnapshot);
                RefreshDetailPane();
            }
            else
            {
                _pendingUiRefresh = true;
            }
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

        foreach (GpuSeriesState g in _gpuSeries.Values)
        {
            g.Overall.PushGap();
            g.DedicatedMemory.PushGap();
            g.SharedMemory.PushGap();
            foreach (RingSeries eng in g.EngineSeries.Values)
            {
                eng.PushGap();
            }
        }

        if (_isPageActive)
        {
            ChartsUpdated?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            _pendingUiRefresh = true;
        }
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
        _lastDisplayNics = displayNics;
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

        // 5. Push GPU ring buffers (dynamic WDDM engines + separate Dedicated & Shared VRAM series)
        for (int i = 0; i < snapshot.Gpus.Count; i++)
        {
            GpuInfo gpu = snapshot.Gpus[i];
            string key = $"gpu:{gpu.Index}:{gpu.Id}";
            if (!_gpuSeries.TryGetValue(key, out GpuSeriesState? gs))
            {
                gs = new GpuSeriesState(gpu.Index);
                _gpuSeries[key] = gs;
            }

            gs.Overall.Push(gpu.UtilizationPct.IsAvailable ? (float)Math.Clamp(gpu.UtilizationPct.Value, 0, 100) : float.NaN);

            List<GpuEngineInfo> resolvedEngines = ResolveGpuEnginesList(gpu);
            var pushedEngines = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (resolvedEngines.Count > 0)
            {
                gs.AvailableEngineNames.Clear();
                for (int e = 0; e < resolvedEngines.Count; e++)
                {
                    GpuEngineInfo eng = resolvedEngines[e];
                    gs.AvailableEngineNames.Add(eng.Name);
                    pushedEngines.Add(eng.Name);
                    gs.GetOrCreateEngineSeries(eng.Name).Push((float)Math.Clamp(eng.UsagePct, 0, 100));
                }

                if (!gs.DefaultSlotsInitialized)
                {
                    InitializeDefaultGpuEngineSlots(gs);
                    gs.DefaultSlotsInitialized = true;
                }
            }

            // Keep previously seen engine buffers time-aligned even if an engine wasn't reported on a tick
            foreach (KeyValuePair<string, RingSeries> kv in gs.EngineSeries)
            {
                if (!pushedEngines.Contains(kv.Key))
                {
                    kv.Value.Push(float.NaN);
                }
            }

            float dedicatedPct = gpu.DedicatedMemoryTotalBytes.IsAvailable &&
                                 gpu.DedicatedMemoryTotalBytes.Value > 0 &&
                                 gpu.DedicatedMemoryUsedBytes.IsAvailable
                ? (float)Math.Clamp((gpu.DedicatedMemoryUsedBytes.Value * 100.0) / gpu.DedicatedMemoryTotalBytes.Value, 0, 100)
                : float.NaN;
            gs.DedicatedMemory.Push(dedicatedPct);

            float sharedPct = gpu.SharedMemoryTotalBytes.IsAvailable &&
                              gpu.SharedMemoryTotalBytes.Value > 0 &&
                              gpu.SharedMemoryUsedBytes.IsAvailable
                ? (float)Math.Clamp((gpu.SharedMemoryUsedBytes.Value * 100.0) / gpu.SharedMemoryTotalBytes.Value, 0, 100)
                : float.NaN;
            gs.SharedMemory.Push(sharedPct);
        }

        // 6. When Performance tab is inactive, defer all tile/detail UI bindings & chart repaints until activation.
        if (!_isPageActive)
        {
            _pendingUiRefresh = true;
            return;
        }

        _pendingUiRefresh = false;
        FlushVisibleUiState(snapshot, displayNics);
    }

    public void SelectTileByKind(PerformanceSubsystemKind kind)
    {
        if (Tiles.Count == 0 && _lastSnapshot is not null)
        {
            SyncTiles(_lastSnapshot, _lastDisplayNics);
            UpdateTileLabels(_lastSnapshot);
        }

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
            _ = _host.ShowMessageDialogAsync(
                LocalizationService.Instance.GetString("Str.Cmd.OpenResourceMonitor", "Open Resource Monitor"),
                result.Message);
        }
        else
        {
            _host.NotifyMinimizeOnUse();
        }
    }

    [RelayCommand] private void ExitSummaryView() => IsSummaryView = false;
    [RelayCommand] private void ExitGraphSummaryView() => IsGraphSummaryView = false;
    [RelayCommand] private void SetGraphOverall() => ShowLogicalProcessors = false;
    [RelayCommand] private void SetGraphLogicalProcessors() => ShowLogicalProcessors = true;
    [RelayCommand] private void SetGpuMultipleEngines() => ShowGpuSingleEngine = false;
    [RelayCommand] private void SetGpuSingleEngine() => ShowGpuSingleEngine = true;
    [RelayCommand] private void ToggleLogicalProcessors() => ShowLogicalProcessors = !ShowLogicalProcessors;
    [RelayCommand] private void ToggleKernelTimes() => ShowKernelTimes = !ShowKernelTimes;
    [RelayCommand] private void ToggleSummaryView() => IsSummaryView = !IsSummaryView;
    [RelayCommand] private void ToggleGraphSummaryView() => IsGraphSummaryView = !IsGraphSummaryView;
    [RelayCommand] private void ToggleHideSidebarGraphs() => HideSidebarGraphs = !HideSidebarGraphs;

    [RelayCommand]
    private async Task CopySummaryAsync()
    {
        if (_lastSnapshot is null || SelectedTile is null)
        {
            return;
        }

        string text = BuildCopySummary(_lastSnapshot, SelectedTile);
        await _host.CopyToClipboardAsync(text);
    }

    private void FlushVisibleUiState(SystemSnapshot snapshot, List<NetworkInfo> displayNics)
    {
        SyncTiles(snapshot, displayNics);
        UpdateTileLabels(snapshot);
        RefreshDetailPane();
        ChartsUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void SyncTiles(SystemSnapshot snapshot, List<NetworkInfo> displayNics)
    {
        var desiredIds = new List<string>(8);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);

        EnsureTile("cpu", PerformanceSubsystemKind.Cpu, CpuOverallSeries, CpuKernelSeries, desiredIds, seenIds);
        EnsureTile("memory", PerformanceSubsystemKind.Memory, MemorySeries, null, desiredIds, seenIds);

        for (int i = 0; i < snapshot.Disks.Count; i++)
        {
            DiskInfo disk = snapshot.Disks[i];
            if (disk.DiskType == DiskType.Virtual && !disk.IsSystemDisk && disk.MountPoints.Count == 0)
            {
                continue;
            }

            string key = $"disk:{disk.Id}";
            var ds = _diskSeries[key];
            EnsureTile(key, PerformanceSubsystemKind.Disk, ds.Active, null, desiredIds, seenIds);
        }

        foreach (NetworkInfo nic in displayNics)
        {
            string key = $"net:{nic.Name}";
            var ns = _netSeries[key];
            PerformanceTileViewModel tile = EnsureTile(key, PerformanceSubsystemKind.Network, ns.Rx, ns.Tx, desiredIds, seenIds);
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
            EnsureTile(key, PerformanceSubsystemKind.Gpu, gs.Overall, null, desiredIds, seenIds);
        }

        for (int i = Tiles.Count - 1; i >= 0; i--)
        {
            if (!seenIds.Contains(Tiles[i].Id))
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

        if ((SelectedTile is null || !seenIds.Contains(SelectedTile.Id)) && Tiles.Count > 0)
        {
            SelectedTile = Tiles[0];
        }
    }

    private PerformanceTileViewModel EnsureTile(
        string id,
        PerformanceSubsystemKind kind,
        RingSeries primary,
        RingSeries? secondary,
        List<string> desiredIds,
        HashSet<string> seenIds)
    {
        if (seenIds.Add(id))
        {
            desiredIds.Add(id);
        }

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
}
