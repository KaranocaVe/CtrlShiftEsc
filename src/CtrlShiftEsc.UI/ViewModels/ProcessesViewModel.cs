using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;
using CtrlShiftEsc.UI.Services;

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

    [ObservableProperty]
    private int _depth;

    [ObservableProperty]
    private uint _pid;

    [ObservableProperty]
    private ulong _startTimeNs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TierHeaderDisplayText))]
    private string _name = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TierHeaderDisplayText))]
    private string _countBadge = string.Empty;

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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCpuHeat))]
    private int _cpuHeatTier;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMemoryHeat))]
    private int _memoryHeatTier;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDiskHeat))]
    private int _diskHeatTier;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNetworkHeat))]
    private int _networkHeatTier;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGpuHeat))]
    private int _gpuHeatTier;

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
}

public sealed partial class ProcessesViewModel : ObservableObject
{
    private readonly IUiInteractionHost _host;
    private readonly Dictionary<string, ProcessRowViewModel> _rowCache = new(StringComparer.Ordinal);
    private readonly HashSet<string> _expandedKeys = new(StringComparer.Ordinal)
    {
        "tier:App",
        "tier:Background",
        "tier:System",
    };

    private SystemSnapshot? _lastSnapshot;
    private string _searchQuery = string.Empty;
    private bool _hasUserToggledGpuColumn;
    private bool _suppressSettingsSync;

    public ProcessesViewModel(IUiInteractionHost host)
    {
        _host = host;
        _groupByType = host.Settings.Current.GroupProcessesByType;
        _showMemoryAsPercent = host.Settings.Current.ShowMemoryAsPercent;
        _showDiskAsPercent = host.Settings.Current.ShowDiskAsPercent;
        _showNetworkAsPercent = host.Settings.Current.ShowNetworkAsPercent;
        _showGpuColumn = false;
        _showPowerColumn = false;
    }

    public ObservableCollection<ProcessRowViewModel> Rows { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedProcess))]
    [NotifyPropertyChangedFor(nameof(CanEndSelectedTask))]
    [NotifyPropertyChangedFor(nameof(CanToggleEfficiencyMode))]
    [NotifyPropertyChangedFor(nameof(IsSelectedEfficiencyMode))]
    [NotifyPropertyChangedFor(nameof(CanOpenFileLocation))]
    [NotifyPropertyChangedFor(nameof(CanGoToDetails))]
    private ProcessRowViewModel? _selectedRow;

    public bool IsSelectedEfficiencyMode => SelectedRow?.IsEfficiencyMode ?? false;

    [ObservableProperty]
    private string _totalCpuSummary = "0%";

    [ObservableProperty]
    private string _totalMemorySummary = "0%";

    [ObservableProperty]
    private string _totalDiskSummary = "0%";

    [ObservableProperty]
    private string _totalNetworkSummary = "0%";

    [ObservableProperty]
    private string _totalGpuSummary = "0%";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NetworkCellBorderThickness))]
    [NotifyPropertyChangedFor(nameof(GpuCellBorderThickness))]
    private bool _showGpuColumn;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NetworkCellBorderThickness))]
    [NotifyPropertyChangedFor(nameof(GpuCellBorderThickness))]
    private bool _showPowerColumn;

    public Thickness NetworkCellBorderThickness =>
        (ShowGpuColumn || ShowPowerColumn) ? new Thickness(0, 0, 1, 0) : new Thickness(0);

    public Thickness GpuCellBorderThickness =>
        ShowPowerColumn ? new Thickness(0, 0, 1, 0) : new Thickness(0);

    [ObservableProperty]
    private bool _groupByType = true;

    [ObservableProperty]
    private bool _showMemoryAsPercent;

    [ObservableProperty]
    private bool _showDiskAsPercent;

    [ObservableProperty]
    private bool _showNetworkAsPercent;

    [ObservableProperty]
    private string _sortColumn = "Name";

    [ObservableProperty]
    private bool _sortDescending;

    private const double MinNameColumnWidth = 140;
    private const double MaxNameColumnWidth = 720;
    private const double MinColumnWidth = 56;
    private const double MaxColumnWidth = 260;

    [ObservableProperty]
    private double _nameColWidth = 360;

    [ObservableProperty]
    private double _statusColWidth = 120;

    [ObservableProperty]
    private double _cpuColWidth = 73;

    [ObservableProperty]
    private double _memoryColWidth = 73;

    [ObservableProperty]
    private double _diskColWidth = 73;

    [ObservableProperty]
    private double _networkColWidth = 73;

    [ObservableProperty]
    private double _gpuColWidth = 73;

    [ObservableProperty]
    private double _powerColWidth = 92;

    public double TotalFixedColumnsWidth =>
        StatusColWidth + CpuColWidth + MemoryColWidth + DiskColWidth + NetworkColWidth +
        (ShowGpuColumn ? GpuColWidth : 0) +
        (ShowPowerColumn ? PowerColWidth : 0);

    public void AdjustColumnWidth(string columnKey, double delta)
    {
        switch (columnKey)
        {
            case "Name":
                NameColWidth = Math.Clamp(NameColWidth + delta, MinNameColumnWidth, MaxNameColumnWidth);
                break;
            case "Status":
                StatusColWidth = Math.Clamp(StatusColWidth + delta, MinColumnWidth, MaxColumnWidth);
                break;
            case "Cpu":
                CpuColWidth = Math.Clamp(CpuColWidth + delta, MinColumnWidth, MaxColumnWidth);
                break;
            case "Memory":
                MemoryColWidth = Math.Clamp(MemoryColWidth + delta, MinColumnWidth, MaxColumnWidth);
                break;
            case "Disk":
                DiskColWidth = Math.Clamp(DiskColWidth + delta, MinColumnWidth, MaxColumnWidth);
                break;
            case "Network":
                NetworkColWidth = Math.Clamp(NetworkColWidth + delta, MinColumnWidth, MaxColumnWidth);
                break;
            case "Gpu":
                GpuColWidth = Math.Clamp(GpuColWidth + delta, MinColumnWidth, MaxColumnWidth);
                break;
            case "Power":
                PowerColWidth = Math.Clamp(PowerColWidth + delta, MinColumnWidth, MaxColumnWidth);
                break;
        }
    }

    [ObservableProperty]
    private bool _isEmptySearchResult;

    [ObservableProperty]
    private string _matchCountText = string.Empty;

    public bool HasSelectedProcess => SelectedRow is { IsMetricRow: true };
    public bool CanEndSelectedTask => SelectedRow is { IsMetricRow: true };
    public bool CanToggleEfficiencyMode =>
        _host.Capabilities.ProcessEfficiencyMode &&
        SelectedRow is { IsProcessRow: true, IsCritical: false, RawProcess: not null };
    public bool CanOpenFileLocation =>
        SelectedRow?.RawProcess?.ExePath is { Length: > 0 } ||
        (SelectedRow?.GroupMembers?.Any(m => !string.IsNullOrEmpty(m.ExePath)) ?? false);
    public bool CanGoToDetails => SelectedRow is { IsProcessRow: true, RawProcess: not null };

    public bool IsSortedByName => SortColumn == "Name";
    public bool IsSortedByStatus => SortColumn == "Status";
    public bool IsSortedByCpu => SortColumn == "Cpu";
    public bool IsSortedByMemory => SortColumn == "Memory";
    public bool IsSortedByDisk => SortColumn == "Disk";
    public bool IsSortedByNetwork => SortColumn == "Network";
    public bool IsSortedByGpu => SortColumn == "Gpu";
    public bool IsSortedByPower => SortColumn == "Power";

    partial void OnGroupByTypeChanged(bool value)
    {
        if (!_suppressSettingsSync)
        {
            _host.Settings.Current.GroupProcessesByType = value;
            _host.Settings.Save();
        }

        RebuildRows();
    }

    partial void OnShowMemoryAsPercentChanged(bool value)
    {
        if (!_suppressSettingsSync)
        {
            _host.Settings.Current.ShowMemoryAsPercent = value;
            _host.Settings.Save();
        }

        RebuildRows();
    }

    partial void OnShowDiskAsPercentChanged(bool value)
    {
        if (!_suppressSettingsSync)
        {
            _host.Settings.Current.ShowDiskAsPercent = value;
            _host.Settings.Save();
        }

        RebuildRows();
    }

    partial void OnShowNetworkAsPercentChanged(bool value)
    {
        if (!_suppressSettingsSync)
        {
            _host.Settings.Current.ShowNetworkAsPercent = value;
            _host.Settings.Save();
        }

        RebuildRows();
    }

    public void SyncSettingsFromHost()
    {
        _suppressSettingsSync = true;
        try
        {
            AppSettings s = _host.Settings.Current;
            GroupByType = s.GroupProcessesByType;
            ShowMemoryAsPercent = s.ShowMemoryAsPercent;
            ShowDiskAsPercent = s.ShowDiskAsPercent;
            ShowNetworkAsPercent = s.ShowNetworkAsPercent;
        }
        finally
        {
            _suppressSettingsSync = false;
        }
    }

    public void ResetViewState()
    {
        _hasUserToggledGpuColumn = false;
        ShowGpuColumn = false;
        ShowPowerColumn = false;
        NameColWidth = 360;
        StatusColWidth = 120;
        CpuColWidth = 73;
        MemoryColWidth = 73;
        DiskColWidth = 73;
        NetworkColWidth = 73;
        GpuColWidth = 73;
        PowerColWidth = 92;
        SyncSettingsFromHost();
        RebuildRows();
    }

    public void SetSearchQuery(string query)
    {
        string normalized = query.Trim();
        if (string.Equals(_searchQuery, normalized, StringComparison.Ordinal))
        {
            return;
        }

        _searchQuery = normalized;
        RebuildRows();
    }

    public void RefreshVisualThemeOrLocalization()
    {
        RebuildRows();
    }

    public void RefreshIcons()
    {
        foreach (ProcessRowViewModel row in _rowCache.Values)
        {
            if (row.IsMetricRow && !string.IsNullOrEmpty(row.IconExePath))
            {
                Bitmap? icon = NativeIconProvider.TryGetIcon(row.IconExePath);
                if (!ReferenceEquals(row.AppIcon, icon))
                {
                    row.AppIcon = icon;
                }
            }
        }
    }

    public void UpdateSnapshot(SystemSnapshot snapshot)
    {
        _lastSnapshot = snapshot;

        // Update dual-line summary column headers
        TotalCpuSummary = snapshot.Cpu.TotalUsagePct.IsAvailable
            ? string.Format(CultureInfo.CurrentUICulture, "{0:F0}%", Math.Clamp(snapshot.Cpu.TotalUsagePct.Value, 0, 100))
            : MetricFormatter.UnavailableDash;

        double memPct = snapshot.Memory.TotalBytes > 0
            ? (snapshot.Memory.UsedBytes * 100.0) / snapshot.Memory.TotalBytes
            : 0;
        TotalMemorySummary = string.Format(CultureInfo.CurrentUICulture, "{0:F0}%", Math.Clamp(memPct, 0, 100));

        double maxDiskActive = 0;
        bool anyDiskActive = false;
        foreach (DiskInfo d in snapshot.Disks)
        {
            if (d.ActiveTimePct.IsAvailable)
            {
                anyDiskActive = true;
                maxDiskActive = Math.Max(maxDiskActive, d.ActiveTimePct.Value);
            }
        }

        TotalDiskSummary = anyDiskActive
            ? string.Format(CultureInfo.CurrentUICulture, "{0:F0}%", Math.Clamp(maxDiskActive, 0, 100))
            : "0%";

        double netPct = ComputeSystemNetworkPercent(snapshot.Networks);
        TotalNetworkSummary = string.Format(CultureInfo.CurrentUICulture, "{0:F0}%", Math.Clamp(netPct, 0, 100));

        double maxGpu = 0;
        bool anyGpu = false;
        foreach (GpuInfo g in snapshot.Gpus)
        {
            if (g.UtilizationPct.IsAvailable)
            {
                anyGpu = true;
                maxGpu = Math.Max(maxGpu, g.UtilizationPct.Value);
            }
        }

        if (!_hasUserToggledGpuColumn)
        {
            ShowGpuColumn = snapshot.Capabilities.ProcessGpu && anyGpu;
        }

        TotalGpuSummary = anyGpu
            ? string.Format(CultureInfo.CurrentUICulture, "{0:F0}%", Math.Clamp(maxGpu, 0, 100))
            : MetricFormatter.UnavailableDash;

        RebuildRows();
    }

    [RelayCommand]
    private void SortBy(string column)
    {
        if (string.Equals(SortColumn, column, StringComparison.Ordinal))
        {
            SortDescending = !SortDescending;
        }
        else
        {
            SortColumn = column;
            SortDescending = column != "Name" && column != "Status";
        }

        NotifySortProperties();
        RebuildRows();
    }

    [RelayCommand]
    private void ToggleRowExpanded(ProcessRowViewModel? row)
    {
        if (row is null || !row.IsExpandable)
        {
            return;
        }

        if (_expandedKeys.Contains(row.RowKey))
        {
            _expandedKeys.Remove(row.RowKey);
            row.IsExpanded = false;
        }
        else
        {
            _expandedKeys.Add(row.RowKey);
            row.IsExpanded = true;
        }

        RebuildRows();
    }

    [RelayCommand]
    private void ExpandAll()
    {
        if (_lastSnapshot is null)
        {
            return;
        }

        _expandedKeys.Add("tier:App");
        _expandedKeys.Add("tier:Background");
        _expandedKeys.Add("tier:System");
        foreach (ProcessRowViewModel row in _rowCache.Values)
        {
            if (row.IsExpandable)
            {
                _expandedKeys.Add(row.RowKey);
            }
        }

        RebuildRows();
    }

    [RelayCommand]
    private void CollapseAll()
    {
        _expandedKeys.Clear();
        _expandedKeys.Add("tier:App");
        _expandedKeys.Add("tier:Background");
        _expandedKeys.Add("tier:System");
        RebuildRows();
    }

    [RelayCommand]
    private void ToggleGroupByType() => GroupByType = !GroupByType;

    [RelayCommand]
    private void ToggleMemoryPercent() => ShowMemoryAsPercent = !ShowMemoryAsPercent;

    [RelayCommand]
    private void ToggleDiskPercent() => ShowDiskAsPercent = !ShowDiskAsPercent;

    [RelayCommand]
    private void ToggleNetworkPercent() => ShowNetworkAsPercent = !ShowNetworkAsPercent;

    [RelayCommand]
    private void ToggleGpuColumn()
    {
        _hasUserToggledGpuColumn = true;
        ShowGpuColumn = !ShowGpuColumn;
    }

    [RelayCommand]
    private void TogglePowerColumn() => ShowPowerColumn = !ShowPowerColumn;

    [RelayCommand]
    private async Task EndTaskAsync(ProcessRowViewModel? target = null)
    {
        ProcessRowViewModel? row = target ?? SelectedRow;
        if (row is null || !row.IsMetricRow)
        {
            return;
        }

        List<ProcessInfo> targets = row.IsProcessRow && row.RawProcess is not null
            ? [row.RawProcess]
            : row.GroupMembers?.ToList() ?? [];

        if (targets.Count == 0)
        {
            return;
        }

        bool anyCritical = targets.Any(PlatformFormatter.IsCriticalProcess);
        if (anyCritical && _host.Settings.Current.ConfirmEndCriticalProcess)
        {
            ProcessInfo first = targets[0];
            var loc = LocalizationService.Instance;
            ConfirmDialogResult res = await _host.ShowConfirmDialogAsync(new ConfirmDialogRequest(
                Title: loc.FormatString("Str.Dialog.EndCritical.Title", first.DisplayName),
                Body: loc.FormatString("Str.Dialog.EndCritical.Body", first.DisplayName, first.Pid),
                ConfirmButtonText: loc.GetString("Str.Cmd.EndTask", "End task"),
                IsDestructive: true,
                CheckBoxText: loc.GetString("Str.Dialog.EndCritical.ConfirmCheck", "Abandon unsaved data and end process"),
                RequireCheckBoxToConfirm: true));
            if (!res.Confirmed)
            {
                return;
            }
        }

        int succeeded = 0;
        int failed = 0;
        string? lastError = null;
        bool isGroup = targets.Count > 1;
        foreach (ProcessInfo proc in targets)
        {
            try
            {
                await _host.CoreClient.ExecuteProcessActionAsync(proc.Pid, proc.StartTimeNs, ProcessActionKind.Terminate);
                succeeded++;
            }
            catch (CoreException ex) when (isGroup && ex.StatusCode == CoreStatusCode.NotFound)
            {
                // Sibling process already exited when another process in the same app group was terminated.
            }
            catch (Exception ex)
            {
                failed++;
                lastError = ex.Message;
            }
        }

        string endTitle = LocalizationService.Instance.GetString("Str.Cmd.EndTask", "End task");
        if (succeeded > 0)
        {
            if (failed > 0 && lastError is not null)
            {
                _host.ShowNotification("warning", endTitle, $"Ended {succeeded}/{targets.Count} processes for {row.Name} ({failed} failed: {lastError}).");
            }
            else
            {
                _host.ShowNotification(
                    "success",
                    endTitle,
                    $"Sent termination signal to {row.Name} ({succeeded} process{(succeeded == 1 ? "" : "es")}).");
            }

            await _host.RequestImmediateRefreshAsync();
        }
        else if (lastError is not null)
        {
            _host.ShowNotification("error", endTitle, lastError);
        }
    }

    [RelayCommand]
    private async Task EndProcessTreeAsync(ProcessRowViewModel? target = null)
    {
        ProcessRowViewModel? row = target ?? SelectedRow;
        if (row?.RawProcess is null)
        {
            return;
        }

        ProcessInfo proc = row.RawProcess;
        int descendants = CountDescendants(proc.Pid);
        var loc = LocalizationService.Instance;
        ConfirmDialogResult res = await _host.ShowConfirmDialogAsync(new ConfirmDialogRequest(
            Title: loc.FormatString("Str.Dialog.EndTree.Title", proc.DisplayName),
            Body: loc.FormatString("Str.Dialog.EndTree.Body", proc.DisplayName, proc.Pid, descendants),
            ConfirmButtonText: loc.GetString("Str.Cmd.EndProcessTree", "End process tree"),
            IsDestructive: true));
        if (!res.Confirmed)
        {
            return;
        }

        try
        {
            await _host.CoreClient.ExecuteProcessActionAsync(proc.Pid, proc.StartTimeNs, ProcessActionKind.TerminateTree);
            _host.ShowNotification("success", loc.GetString("Str.Cmd.EndProcessTree", "End process tree"), $"Terminated process tree for {proc.DisplayName} (PID {proc.Pid}).");
            await _host.RequestImmediateRefreshAsync();
        }
        catch (Exception ex)
        {
            _host.ShowNotification("error", loc.GetString("Str.Cmd.EndProcessTree", "End process tree"), ex.Message);
        }
    }

    [RelayCommand]
    private async Task ToggleEfficiencyModeAsync(ProcessRowViewModel? target = null)
    {
        ProcessRowViewModel? row = target ?? SelectedRow;
        if (row?.RawProcess is null || !CanToggleEfficiencyMode)
        {
            return;
        }

        ProcessInfo proc = row.RawProcess;
        bool enable = !(proc.EfficiencyMode.IsAvailable && proc.EfficiencyMode.Value);
        var loc = LocalizationService.Instance;

        if (enable && _host.Settings.Current.ConfirmEfficiencyMode)
        {
            ConfirmDialogResult res = await _host.ShowConfirmDialogAsync(new ConfirmDialogRequest(
                Title: loc.FormatString("Str.Dialog.Efficiency.Title", proc.DisplayName),
                Body: loc.FormatString("Str.Dialog.Efficiency.Body", proc.DisplayName),
                ConfirmButtonText: loc.GetString("Str.Dialog.Ok", "OK"),
                IsDestructive: false,
                CheckBoxText: loc.GetString("Str.Dialog.DoNotAskAgain", "Do not ask me again")));
            if (!res.Confirmed)
            {
                return;
            }

            if (res.CheckBoxChecked)
            {
                _host.Settings.Current.ConfirmEfficiencyMode = false;
                _host.Settings.Save();
            }
        }

        try
        {
            await _host.CoreClient.SetProcessEfficiencyModeAsync(proc.Pid, proc.StartTimeNs, enable);
            _host.ShowNotification(
                "success",
                loc.GetString("Str.Cmd.EfficiencyMode", "Efficiency mode"),
                $"{(enable ? "Enabled" : "Disabled")} Efficiency mode for {proc.DisplayName} (PID {proc.Pid}).");
            await _host.RequestImmediateRefreshAsync();
        }
        catch (Exception ex)
        {
            _host.ShowNotification("error", loc.GetString("Str.Cmd.EfficiencyMode", "Efficiency mode"), ex.Message);
        }
    }

    [RelayCommand]
    private void OpenFileLocation(ProcessRowViewModel? target = null)
    {
        ProcessRowViewModel? row = target ?? SelectedRow;
        string? exe = row?.RawProcess?.ExePath
            ?? row?.GroupMembers?.FirstOrDefault(m => !string.IsNullOrEmpty(m.ExePath))?.ExePath;

        (bool ok, string msg) = ShellLauncher.OpenFileLocation(exe);
        if (!ok)
        {
            _host.ShowNotification("warning", LocalizationService.Instance.GetString("Str.Cmd.OpenFileLocation", "Open file location"), msg);
        }
        else
        {
            _host.NotifyMinimizeOnUse();
        }
    }

    [RelayCommand]
    private void GoToDetails(ProcessRowViewModel? target = null)
    {
        ProcessRowViewModel? row = target ?? SelectedRow;
        uint? pid = row?.RawProcess?.Pid ?? row?.GroupMembers?.FirstOrDefault()?.Pid;
        if (pid.HasValue)
        {
            _host.NavigateToDetails(pid.Value);
        }
    }

    [RelayCommand]
    private void ShowProperties(ProcessRowViewModel? target = null)
    {
        ProcessRowViewModel? row = target ?? SelectedRow;
        ProcessInfo? proc = row?.RawProcess ?? row?.GroupMembers?.FirstOrDefault();
        if (proc is not null)
        {
            _host.OpenProcessPropertiesDialog(proc);
        }
    }

    [RelayCommand]
    private void SearchOnline(ProcessRowViewModel? target = null)
    {
        ProcessRowViewModel? row = target ?? SelectedRow;
        if (row is not null && !string.IsNullOrWhiteSpace(row.Name))
        {
            ShellLauncher.SearchOnline(row.Name);
        }
    }

    [RelayCommand]
    private async Task CopySelectedRowAsync()
    {
        if (SelectedRow is null)
        {
            return;
        }

        string line = $"{SelectedRow.Name}\t{SelectedRow.StatusText}\t{SelectedRow.CpuText}\t{SelectedRow.MemoryText}\t{SelectedRow.DiskText}\t{SelectedRow.NetworkText}\t{SelectedRow.GpuText}";
        await _host.CopyToClipboardAsync(line, "Copied process metrics to clipboard.");
    }

    private void RebuildRows()
    {
        if (_lastSnapshot is null)
        {
            return;
        }

        SystemSnapshot snap = _lastSnapshot;
        bool hasSearch = !string.IsNullOrWhiteSpace(_searchQuery);
        HeatmapPaletteOption palette = _host.Settings.Current.HeatmapPalette;
        bool isDark = _host.IsDarkTheme;
        bool compact = _host.Settings.Current.Density == RowDensityOption.Compact;
        double parentRowHeight = compact ? 22 : 28;
        double childRowHeight = compact ? 20 : 22;
        ulong totalRam = Math.Max(1UL, snap.Memory.TotalBytes);

        // Preserve selection identity
        string? prevKey = SelectedRow?.RowKey;
        uint prevPid = SelectedRow?.Pid ?? 0;
        ulong prevStart = SelectedRow?.StartTimeNs ?? 0;

        // Filter processes
        List<ProcessInfo> matched = new(snap.Processes.Count);
        foreach (ProcessInfo p in snap.Processes)
        {
            if (!hasSearch || MatchesSearch(p, _searchQuery))
            {
                matched.Add(p);
            }
        }

        IsEmptySearchResult = hasSearch && matched.Count == 0;
        MatchCountText = hasSearch
            ? LocalizationService.Instance.FormatString("Str.App.ShowingCount", matched.Count, snap.Processes.Count)
            : string.Empty;

        var desired = new List<ProcessRowViewModel>(matched.Count + 16);

        if (GroupByType)
        {
            ProcessTier[] tierOrder = [ProcessTier.App, ProcessTier.Background, ProcessTier.System];
            foreach (ProcessTier tier in tierOrder)
            {
                var tierProcs = matched.Where(p => p.Tier == tier).ToList();
                if (tierProcs.Count == 0)
                {
                    continue;
                }

                string tierKey = $"tier:{tier}";
                ProcessRowViewModel tierRow = GetOrCreateRow(tierKey, ProcessRowKind.TierHeader);
                tierRow.Depth = 0;
                tierRow.EffectiveRowHeight = 38;
                tierRow.IconExePath = null;
                tierRow.AppIcon = null;
                tierRow.Tier = tier;
                tierRow.Name = PlatformFormatter.FormatTierName(tier, snap.Host.Platform);
                tierRow.CountBadge = $"({tierProcs.Count})";
                tierRow.IsExpandable = false;
                tierRow.IsExpanded = true;
                tierRow.CpuText = string.Empty;
                tierRow.MemoryText = string.Empty;
                tierRow.DiskText = string.Empty;
                tierRow.NetworkText = string.Empty;
                tierRow.GpuText = string.Empty;
                tierRow.PowerUsageText = string.Empty;
                tierRow.StatusText = string.Empty;
                tierRow.CpuHeatTier = 0;
                tierRow.MemoryHeatTier = 0;
                tierRow.DiskHeatTier = 0;
                tierRow.NetworkHeatTier = 0;
                tierRow.GpuHeatTier = 0;
                tierRow.CpuHeatBrush = Brushes.Transparent;
                tierRow.MemoryHeatBrush = Brushes.Transparent;
                tierRow.DiskHeatBrush = Brushes.Transparent;
                tierRow.NetworkHeatBrush = Brushes.Transparent;
                tierRow.GpuHeatBrush = Brushes.Transparent;
                desired.Add(tierRow);

                AppendGroupedOrFlatNodes(
                    desired,
                    tierProcs,
                    tier,
                    baseDepth: 0,
                    hasSearch,
                    snap,
                    totalRam,
                    palette,
                    isDark,
                    parentRowHeight,
                    childRowHeight);
            }
        }
        else
        {
            var sorted = SortProcessList(matched);
            foreach (ProcessInfo p in sorted)
            {
                desired.Add(PopulateSingleProcessRow(
                    p,
                    depth: 0,
                    snap,
                    totalRam,
                    palette,
                    isDark,
                    parentRowHeight,
                    childRowHeight));
            }
        }

        ReconcileCollection(desired);

        // Restore selection stably
        if (prevKey is not null)
        {
            ProcessRowViewModel? restored = Rows.FirstOrDefault(r =>
                (prevPid != 0 && r.Pid == prevPid && r.StartTimeNs == prevStart) ||
                string.Equals(r.RowKey, prevKey, StringComparison.Ordinal));
            if (!ReferenceEquals(SelectedRow, restored))
            {
                SelectedRow = restored;
            }
        }
    }

    private void AppendGroupedOrFlatNodes(
        List<ProcessRowViewModel> output,
        List<ProcessInfo> tierProcs,
        ProcessTier tier,
        int baseDepth,
        bool hasSearch,
        SystemSnapshot snap,
        ulong totalRam,
        HeatmapPaletteOption palette,
        bool isDark,
        double parentRowHeight,
        double childRowHeight)
    {
        var byGroup = new Dictionary<string, List<ProcessInfo>>(StringComparer.OrdinalIgnoreCase);
        foreach (ProcessInfo p in tierProcs)
        {
            string gk = !string.IsNullOrWhiteSpace(p.GroupKey) ? p.GroupKey : p.DisplayName;
            if (!byGroup.TryGetValue(gk, out List<ProcessInfo>? bucket))
            {
                bucket = [];
                byGroup[gk] = bucket;
            }

            bucket.Add(p);
        }

        var nodes = new List<(ProcessRowViewModel Row, List<ProcessInfo>? Children)>(byGroup.Count);
        foreach ((string gk, List<ProcessInfo> members) in byGroup)
        {
            if (members.Count == 1)
            {
                ProcessRowViewModel single = PopulateSingleProcessRow(
                    members[0],
                    baseDepth,
                    snap,
                    totalRam,
                    palette,
                    isDark,
                    parentRowHeight,
                    childRowHeight);
                nodes.Add((single, null));
            }
            else
            {
                string groupRowKey = $"group:{tier}:{gk}";
                bool isExpanded = hasSearch || _expandedKeys.Contains(groupRowKey);
                ProcessRowViewModel groupRow = PopulateGroupRow(
                    groupRowKey,
                    gk,
                    tier,
                    members,
                    baseDepth,
                    isExpanded,
                    snap,
                    totalRam,
                    palette,
                    isDark,
                    parentRowHeight,
                    childRowHeight);
                nodes.Add((groupRow, members));
            }
        }

        SortNodes(nodes);

        foreach ((ProcessRowViewModel row, List<ProcessInfo>? children) in nodes)
        {
            output.Add(row);
            if (children is not null && row.IsExpanded)
            {
                var sortedChildren = SortProcessList(children);
                foreach (ProcessInfo child in sortedChildren)
                {
                    output.Add(PopulateSingleProcessRow(
                        child,
                        baseDepth + 1,
                        snap,
                        totalRam,
                        palette,
                        isDark,
                        parentRowHeight,
                        childRowHeight));
                }
            }
        }
    }

    private ProcessRowViewModel PopulateGroupRow(
        string rowKey,
        string groupKey,
        ProcessTier tier,
        List<ProcessInfo> members,
        int depth,
        bool isExpanded,
        SystemSnapshot snap,
        ulong totalRam,
        HeatmapPaletteOption palette,
        bool isDark,
        double parentRowHeight,
        double childRowHeight)
    {
        ProcessRowViewModel row = GetOrCreateRow(rowKey, ProcessRowKind.AppGroup);
        row.Depth = depth;
        row.EffectiveRowHeight = depth >= 1 ? childRowHeight : parentRowHeight;
        row.Tier = tier;
        row.Pid = 0;
        row.StartTimeNs = 0;
        row.RawProcess = null;
        row.GroupMembers = members;
        row.IsExpandable = true;
        row.IsExpanded = isExpanded;

        string? iconPath = members.FirstOrDefault(m => !string.IsNullOrWhiteSpace(m.ExePath))?.ExePath;
        row.IconExePath = iconPath;
        row.AppIcon = NativeIconProvider.TryGetIcon(iconPath);

        string displayTitle = members.FirstOrDefault(m =>
                !string.IsNullOrWhiteSpace(m.DisplayName) &&
                !string.Equals(m.DisplayName, m.Name, StringComparison.OrdinalIgnoreCase))?.DisplayName
            ?? members.FirstOrDefault(m => !string.IsNullOrWhiteSpace(m.DisplayName))?.DisplayName
            ?? groupKey;

        if (snap.Host.Platform == PlatformId.Windows &&
            snap.Host.Arch != ArchId.X86 &&
            members.All(m => m.Arch == ArchId.X86) &&
            !displayTitle.Contains("(32", StringComparison.OrdinalIgnoreCase))
        {
            displayTitle += LocalizationService.Instance.GetString("Str.Process.Bit32Suffix", " (32 bit)");
        }

        row.Name = displayTitle;
        row.CountBadge = $"({members.Count})";
        row.IsEfficiencyMode = members.All(m => m.EfficiencyMode.IsAvailable && m.EfficiencyMode.Value);
        row.IsSuspended = members.All(m => m.Status is ProcessStatus.Suspended or ProcessStatus.Stopped);
        row.IsCritical = members.Any(PlatformFormatter.IsCriticalProcess);
        row.StatusText = row.IsSuspended
            ? LocalizationService.Instance.GetString("Str.Status.Suspended", "Suspended")
            : row.IsEfficiencyMode
                ? LocalizationService.Instance.GetString("Str.Status.EfficiencyMode", "Efficiency mode")
                : string.Empty;

        double sumCpu = 0;
        bool anyCpu = false;
        ulong sumMem = 0;
        bool anyMem = false;
        double sumDisk = 0;
        bool anyDisk = false;
        double sumNet = 0;
        bool anyNet = false;
        double sumGpu = 0;
        bool anyGpu = false;
        double sumEnergy = 0;
        bool anyEnergy = false;

        MetricAvailability fallbackDiskAvail = MetricAvailability.TemporarilyUnavailable;
        MetricAvailability fallbackNetAvail = MetricAvailability.TemporarilyUnavailable;
        MetricAvailability fallbackGpuAvail = MetricAvailability.TemporarilyUnavailable;

        foreach (ProcessInfo m in members)
        {
            if (m.CpuPct.IsAvailable)
            {
                anyCpu = true;
                sumCpu += m.CpuPct.Value;
            }

            if (m.MemoryWorkingBytes.IsAvailable)
            {
                anyMem = true;
                sumMem += m.MemoryWorkingBytes.Value;
            }

            if (m.DiskReadBytesPerSec.IsAvailable || m.DiskWriteBytesPerSec.IsAvailable)
            {
                anyDisk = true;
                if (m.DiskReadBytesPerSec.IsAvailable) sumDisk += m.DiskReadBytesPerSec.Value;
                if (m.DiskWriteBytesPerSec.IsAvailable) sumDisk += m.DiskWriteBytesPerSec.Value;
            }
            else
            {
                fallbackDiskAvail = m.DiskReadBytesPerSec.Availability;
            }

            if (m.NetRxBytesPerSec.IsAvailable || m.NetTxBytesPerSec.IsAvailable)
            {
                anyNet = true;
                if (m.NetRxBytesPerSec.IsAvailable) sumNet += m.NetRxBytesPerSec.Value;
                if (m.NetTxBytesPerSec.IsAvailable) sumNet += m.NetTxBytesPerSec.Value;
            }
            else
            {
                fallbackNetAvail = m.NetRxBytesPerSec.Availability;
            }

            if (m.GpuPct.IsAvailable)
            {
                anyGpu = true;
                sumGpu += m.GpuPct.Value;
            }
            else
            {
                fallbackGpuAvail = m.GpuPct.Availability;
            }

            if (m.EnergyWatts.IsAvailable)
            {
                anyEnergy = true;
                sumEnergy += m.EnergyWatts.Value;
            }
        }

        ApplyRowMetrics(
            row,
            anyCpu ? MetricValue<double>.Available(Math.Min(100.0, sumCpu)) : MetricValue<double>.Unavailable(MetricAvailability.TemporarilyUnavailable),
            anyMem ? MetricValue<ulong>.Available(sumMem) : MetricValue<ulong>.Unavailable(MetricAvailability.TemporarilyUnavailable),
            anyDisk ? MetricValue<double>.Available(sumDisk) : MetricValue<double>.Unavailable(fallbackDiskAvail),
            anyNet ? MetricValue<double>.Available(sumNet) : MetricValue<double>.Unavailable(fallbackNetAvail),
            anyGpu ? MetricValue<double>.Available(Math.Min(100.0, sumGpu)) : MetricValue<double>.Unavailable(fallbackGpuAvail),
            anyEnergy ? MetricValue<double>.Available(sumEnergy) : MetricValue<double>.Unavailable(MetricAvailability.NotApplicable),
            totalRam,
            palette,
            isDark);

        return row;
    }

    private ProcessRowViewModel PopulateSingleProcessRow(
        ProcessInfo proc,
        int depth,
        SystemSnapshot snap,
        ulong totalRam,
        HeatmapPaletteOption palette,
        bool isDark,
        double parentRowHeight,
        double childRowHeight)
    {
        string rowKey = $"proc:{proc.Pid}:{proc.StartTimeNs}";
        ProcessRowViewModel row = GetOrCreateRow(rowKey, ProcessRowKind.Process);
        row.Depth = depth;
        row.EffectiveRowHeight = depth >= 1 ? childRowHeight : parentRowHeight;
        row.Tier = proc.Tier;
        row.Pid = proc.Pid;
        row.StartTimeNs = proc.StartTimeNs;
        row.RawProcess = proc;
        row.GroupMembers = null;
        row.IsExpandable = false;
        row.IsExpanded = false;
        row.IconExePath = proc.ExePath;
        row.AppIcon = NativeIconProvider.TryGetIcon(proc.ExePath);
        string procTitle = string.IsNullOrWhiteSpace(proc.DisplayName) ? proc.Name : proc.DisplayName;
        if (snap.Host.Platform == PlatformId.Windows &&
            snap.Host.Arch != ArchId.X86 &&
            proc.Arch == ArchId.X86 &&
            !procTitle.Contains("(32", StringComparison.OrdinalIgnoreCase))
        {
            procTitle += LocalizationService.Instance.GetString("Str.Process.Bit32Suffix", " (32 bit)");
        }

        row.Name = procTitle;
        row.CountBadge = string.Empty;
        row.IsEfficiencyMode = proc.EfficiencyMode.IsAvailable && proc.EfficiencyMode.Value;
        row.IsSuspended = proc.Status is ProcessStatus.Suspended or ProcessStatus.Stopped;
        row.IsCritical = PlatformFormatter.IsCriticalProcess(proc);
        row.StatusText = row.IsSuspended
            ? LocalizationService.Instance.GetString("Str.Status.Suspended", "Suspended")
            : row.IsEfficiencyMode
                ? LocalizationService.Instance.GetString("Str.Status.EfficiencyMode", "Efficiency mode")
                : string.Empty;

        MetricValue<double> disk = (proc.DiskReadBytesPerSec.IsAvailable || proc.DiskWriteBytesPerSec.IsAvailable)
            ? MetricValue<double>.Available(
                (proc.DiskReadBytesPerSec.IsAvailable ? proc.DiskReadBytesPerSec.Value : 0.0) +
                (proc.DiskWriteBytesPerSec.IsAvailable ? proc.DiskWriteBytesPerSec.Value : 0.0))
            : MetricValue<double>.Unavailable(proc.DiskReadBytesPerSec.Availability);

        MetricValue<double> net = (proc.NetRxBytesPerSec.IsAvailable || proc.NetTxBytesPerSec.IsAvailable)
            ? MetricValue<double>.Available(
                (proc.NetRxBytesPerSec.IsAvailable ? proc.NetRxBytesPerSec.Value : 0.0) +
                (proc.NetTxBytesPerSec.IsAvailable ? proc.NetTxBytesPerSec.Value : 0.0))
            : MetricValue<double>.Unavailable(proc.NetRxBytesPerSec.Availability);

        ApplyRowMetrics(
            row,
            proc.CpuPct,
            proc.MemoryWorkingBytes,
            disk,
            net,
            proc.GpuPct,
            proc.EnergyWatts,
            totalRam,
            palette,
            isDark);

        return row;
    }

    private void ApplyRowMetrics(
        ProcessRowViewModel row,
        MetricValue<double> cpu,
        MetricValue<ulong> memory,
        MetricValue<double> diskBytesPerSec,
        MetricValue<double> netBytesPerSec,
        MetricValue<double> gpu,
        MetricValue<double> energyWatts,
        ulong totalRam,
        HeatmapPaletteOption palette,
        bool isDark)
    {
        // CPU
        if (!cpu.IsAvailable)
        {
            row.CpuText = MetricFormatter.UnavailableDash;
            row.CpuTooltip = MetricFormatter.FormatAvailabilityTooltip(cpu.Availability);
        }
        else
        {
            row.CpuText = FormatZeroAwarePercent(cpu.Value);
            row.CpuTooltip = null;
        }

        row.SortCpu = cpu.IsAvailable ? cpu.Value : -1;
        row.CpuHeatTier = cpu.IsAvailable ? HeatmapHelper.ComputeCpuOrGpuTier(cpu.Value) : 0;
        row.CpuHeatBrush = HeatmapHelper.GetDataCellBackgroundBrush(row.CpuHeatTier, palette, isDark, cpu.IsAvailable);
        row.CpuForegroundBrush = HeatmapHelper.GetDataCellForegroundBrush(row.CpuHeatTier, palette, isDark, !cpu.IsAvailable);

        // Memory
        double memPct = memory.IsAvailable ? (memory.Value * 100.0) / totalRam : 0;
        if (!memory.IsAvailable)
        {
            row.MemoryText = MetricFormatter.UnavailableDash;
            row.MemoryTooltip = MetricFormatter.FormatAvailabilityTooltip(memory.Availability);
        }
        else if (ShowMemoryAsPercent)
        {
            row.MemoryText = FormatZeroAwarePercent(memPct);
            row.MemoryTooltip = MetricFormatter.FormatBytes(memory.Value);
        }
        else
        {
            row.MemoryText = FormatMemoryMb(memory.Value);
            row.MemoryTooltip = $"{MetricFormatter.FormatPercent(memPct, decimals: 1)} of system memory";
        }

        row.SortMemoryBytes = memory.IsAvailable ? memory.Value : -1;
        row.MemoryHeatTier = memory.IsAvailable ? HeatmapHelper.ComputeMemoryTier(memPct) : 0;
        row.MemoryHeatBrush = HeatmapHelper.GetDataCellBackgroundBrush(row.MemoryHeatTier, palette, isDark, memory.IsAvailable);
        row.MemoryForegroundBrush = HeatmapHelper.GetDataCellForegroundBrush(row.MemoryHeatTier, palette, isDark, !memory.IsAvailable);

        // Disk
        if (!diskBytesPerSec.IsAvailable)
        {
            row.DiskText = MetricFormatter.UnavailableDash;
            row.DiskTooltip = MetricFormatter.FormatAvailabilityTooltip(diskBytesPerSec.Availability);
        }
        else if (ShowDiskAsPercent)
        {
            double diskPct = Math.Min(100.0, (diskBytesPerSec.Value / (500.0 * 1024 * 1024)) * 100.0);
            row.DiskText = FormatZeroAwarePercent(diskPct);
            row.DiskTooltip = MetricFormatter.FormatRateBytesPerSec(diskBytesPerSec.Value);
        }
        else
        {
            row.DiskText = FormatDiskMbPerSec(diskBytesPerSec.Value);
            row.DiskTooltip = null;
        }

        row.SortDiskBytesPerSec = diskBytesPerSec.IsAvailable ? diskBytesPerSec.Value : -1;
        row.DiskHeatTier = diskBytesPerSec.IsAvailable ? HeatmapHelper.ComputeDiskTier(diskBytesPerSec.Value) : 0;
        row.DiskHeatBrush = HeatmapHelper.GetDataCellBackgroundBrush(row.DiskHeatTier, palette, isDark, diskBytesPerSec.IsAvailable);
        row.DiskForegroundBrush = HeatmapHelper.GetDataCellForegroundBrush(row.DiskHeatTier, palette, isDark, !diskBytesPerSec.IsAvailable);

        // Network
        if (!netBytesPerSec.IsAvailable)
        {
            row.NetworkText = MetricFormatter.UnavailableDash;
            row.NetworkTooltip = MetricFormatter.FormatAvailabilityTooltip(netBytesPerSec.Availability);
        }
        else if (ShowNetworkAsPercent)
        {
            double netPct = Math.Min(100.0, ((netBytesPerSec.Value * 8.0) / 1_000_000_000.0) * 100.0);
            row.NetworkText = FormatZeroAwarePercent(netPct);
            row.NetworkTooltip = MetricFormatter.FormatBitsPerSec(netBytesPerSec.Value * 8.0);
        }
        else
        {
            row.NetworkText = FormatNetMbps(netBytesPerSec.Value);
            row.NetworkTooltip = null;
        }

        row.SortNetworkBytesPerSec = netBytesPerSec.IsAvailable ? netBytesPerSec.Value : -1;
        row.NetworkHeatTier = netBytesPerSec.IsAvailable ? HeatmapHelper.ComputeNetworkTier(netBytesPerSec.Value) : 0;
        row.NetworkHeatBrush = HeatmapHelper.GetDataCellBackgroundBrush(row.NetworkHeatTier, palette, isDark, netBytesPerSec.IsAvailable);
        row.NetworkForegroundBrush = HeatmapHelper.GetDataCellForegroundBrush(row.NetworkHeatTier, palette, isDark, !netBytesPerSec.IsAvailable);

        // GPU
        if (!gpu.IsAvailable)
        {
            row.GpuText = MetricFormatter.UnavailableDash;
            row.GpuTooltip = MetricFormatter.FormatAvailabilityTooltip(gpu.Availability);
        }
        else
        {
            row.GpuText = FormatZeroAwarePercent(gpu.Value);
            row.GpuTooltip = null;
        }
        row.SortGpu = gpu.IsAvailable ? gpu.Value : -1;
        row.GpuHeatTier = gpu.IsAvailable ? HeatmapHelper.ComputeCpuOrGpuTier(gpu.Value) : 0;
        row.GpuHeatBrush = HeatmapHelper.GetDataCellBackgroundBrush(row.GpuHeatTier, palette, isDark, gpu.IsAvailable);
        row.GpuForegroundBrush = HeatmapHelper.GetDataCellForegroundBrush(row.GpuHeatTier, palette, isDark, !gpu.IsAvailable);

        // Power usage
        double cpuVal = cpu.IsAvailable ? cpu.Value : 0;
        double gpuVal = gpu.IsAvailable ? gpu.Value : 0;
        double diskVal = diskBytesPerSec.IsAvailable ? diskBytesPerSec.Value : 0;
        row.PowerUsageText = PlatformFormatter.FormatPowerImpact(cpuVal, gpuVal, diskVal, energyWatts);
        row.SortPowerScore = cpuVal + (gpuVal * 0.8) + ((diskVal / (1024.0 * 1024.0)) * 0.3);
    }

    private ProcessRowViewModel GetOrCreateRow(string key, ProcessRowKind kind)
    {
        if (!_rowCache.TryGetValue(key, out ProcessRowViewModel? existing) || existing.Kind != kind)
        {
            existing = new ProcessRowViewModel(key, kind);
            _rowCache[key] = existing;
        }

        return existing;
    }

    private void ReconcileCollection(List<ProcessRowViewModel> desired)
    {
        CollectionReconciler.Reconcile(Rows, desired, SelectedRow);

        // Periodically prune stale cache keys
        if (_rowCache.Count > Math.Max(1024, desired.Count * 3))
        {
            var desiredSet = new HashSet<string>(desired.Count, StringComparer.Ordinal);
            foreach (ProcessRowViewModel r in desired)
            {
                desiredSet.Add(r.RowKey);
            }

            foreach (string key in _rowCache.Keys.ToList())
            {
                if (!desiredSet.Contains(key) && !_expandedKeys.Contains(key))
                {
                    _rowCache.Remove(key);
                }
            }
        }
    }

    private void SortNodes(List<(ProcessRowViewModel Row, List<ProcessInfo>? Children)> nodes)
    {
        nodes.Sort((a, b) =>
        {
            int cmp = CompareRows(a.Row, b.Row);
            return SortDescending ? -cmp : cmp;
        });
    }

    private List<ProcessInfo> SortProcessList(List<ProcessInfo> procs)
    {
        var copy = new List<ProcessInfo>(procs);
        copy.Sort((a, b) =>
        {
            int cmp = SortColumn switch
            {
                "Name" => StringComparer.CurrentCultureIgnoreCase.Compare(
                    string.IsNullOrWhiteSpace(a.DisplayName) ? a.Name : a.DisplayName,
                    string.IsNullOrWhiteSpace(b.DisplayName) ? b.Name : b.DisplayName),
                "Status" => a.Status.CompareTo(b.Status),
                "Memory" => (a.MemoryWorkingBytes.IsAvailable ? (double)a.MemoryWorkingBytes.Value : -1)
                    .CompareTo(b.MemoryWorkingBytes.IsAvailable ? (double)b.MemoryWorkingBytes.Value : -1),
                "Disk" => GetTotalDisk(a).CompareTo(GetTotalDisk(b)),
                "Network" => GetTotalNet(a).CompareTo(GetTotalNet(b)),
                "Gpu" => (a.GpuPct.IsAvailable ? a.GpuPct.Value : -1).CompareTo(b.GpuPct.IsAvailable ? b.GpuPct.Value : -1),
                "Power" => GetPowerScore(a).CompareTo(GetPowerScore(b)),
                _ => (a.CpuPct.IsAvailable ? a.CpuPct.Value : -1).CompareTo(b.CpuPct.IsAvailable ? b.CpuPct.Value : -1),
            };
            if (cmp == 0)
            {
                cmp = StringComparer.CurrentCultureIgnoreCase.Compare(a.DisplayName, b.DisplayName);
                return cmp;
            }

            return SortDescending ? -cmp : cmp;
        });
        return copy;
    }

    private int CompareRows(ProcessRowViewModel a, ProcessRowViewModel b)
    {
        int cmp = SortColumn switch
        {
            "Name" => StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name),
            "Status" => StringComparer.CurrentCultureIgnoreCase.Compare(a.StatusText, b.StatusText),
            "Memory" => a.SortMemoryBytes.CompareTo(b.SortMemoryBytes),
            "Disk" => a.SortDiskBytesPerSec.CompareTo(b.SortDiskBytesPerSec),
            "Network" => a.SortNetworkBytesPerSec.CompareTo(b.SortNetworkBytesPerSec),
            "Gpu" => a.SortGpu.CompareTo(b.SortGpu),
            "Power" => a.SortPowerScore.CompareTo(b.SortPowerScore),
            _ => a.SortCpu.CompareTo(b.SortCpu),
        };

        return cmp != 0
            ? cmp
            : StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name);
    }

    private static double GetTotalDisk(ProcessInfo p) =>
        (p.DiskReadBytesPerSec.IsAvailable ? p.DiskReadBytesPerSec.Value : 0) +
        (p.DiskWriteBytesPerSec.IsAvailable ? p.DiskWriteBytesPerSec.Value : 0);

    private static double GetTotalNet(ProcessInfo p) =>
        (p.NetRxBytesPerSec.IsAvailable ? p.NetRxBytesPerSec.Value : 0) +
        (p.NetTxBytesPerSec.IsAvailable ? p.NetTxBytesPerSec.Value : 0);

    private static double GetPowerScore(ProcessInfo p)
    {
        double cpuVal = p.CpuPct.IsAvailable ? p.CpuPct.Value : 0;
        double gpuVal = p.GpuPct.IsAvailable ? p.GpuPct.Value : 0;
        double diskVal = GetTotalDisk(p);
        return cpuVal + (gpuVal * 0.8) + ((diskVal / (1024.0 * 1024.0)) * 0.3);
    }

    private static bool MatchesSearch(ProcessInfo p, string q)
    {
        if (p.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            p.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            p.GroupKey.Contains(q, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(p.Publisher) && p.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(p.CommandLine) && p.CommandLine.Contains(q, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (uint.TryParse(q, out uint pidQuery) && p.Pid == pidQuery)
        {
            return true;
        }

        return false;
    }

    private int CountDescendants(uint rootPid)
    {
        if (_lastSnapshot is null)
        {
            return 0;
        }

        var childrenByParent = new Dictionary<uint, List<uint>>();
        foreach (ProcessInfo p in _lastSnapshot.Processes)
        {
            if (p.ParentPid is uint ppid && ppid != p.Pid)
            {
                if (!childrenByParent.TryGetValue(ppid, out List<uint>? list))
                {
                    list = [];
                    childrenByParent[ppid] = list;
                }

                list.Add(p.Pid);
            }
        }

        var visited = new HashSet<uint>();
        var queue = new Queue<uint>();
        queue.Enqueue(rootPid);
        while (queue.Count > 0)
        {
            uint cur = queue.Dequeue();
            if (!childrenByParent.TryGetValue(cur, out List<uint>? kids))
            {
                continue;
            }

            foreach (uint k in kids)
            {
                if (visited.Add(k))
                {
                    queue.Enqueue(k);
                }
            }
        }

        return visited.Count;
    }

    private static double ComputeSystemNetworkPercent(IReadOnlyList<NetworkInfo> networks)
    {
        double totalThroughputBps = 0;
        double totalCapacityBps = 0;
        foreach (NetworkInfo n in networks)
        {
            if (n.InterfaceType == NetworkInterfaceType.Loopback || n.OperState != NetworkOperState.Up)
            {
                continue;
            }

            double rate = ((n.RxBytesPerSec.IsAvailable ? n.RxBytesPerSec.Value : 0) +
                           (n.TxBytesPerSec.IsAvailable ? n.TxBytesPerSec.Value : 0)) * 8.0;
            totalThroughputBps += rate;

            double link = n.LinkSpeedRxBps.IsAvailable && n.LinkSpeedRxBps.Value > 0
                ? n.LinkSpeedRxBps.Value
                : 1_000_000_000.0;
            totalCapacityBps += link;
        }

        if (totalCapacityBps <= 0)
        {
            return 0;
        }

        return Math.Min(100.0, (totalThroughputBps * 100.0) / totalCapacityBps);
    }

    private static string FormatZeroAwarePercent(double percent)
    {
        if (!double.IsFinite(percent))
        {
            return MetricFormatter.UnavailableDash;
        }

        if (percent < 0.05)
        {
            return "0%";
        }

        return string.Format(CultureInfo.CurrentUICulture, "{0:F1}%", percent);
    }

    private static string FormatMemoryMb(ulong bytes)
    {
        double mb = bytes / (1024.0 * 1024.0);
        return string.Format(CultureInfo.CurrentUICulture, "{0:N1} MB", mb);
    }

    private static string FormatDiskMbPerSec(double bytesPerSec)
    {
        if (!double.IsFinite(bytesPerSec) || bytesPerSec < 0)
        {
            return MetricFormatter.UnavailableDash;
        }

        bool isZh = LocalizationService.Instance.ResolvedLanguageCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        string unit = isZh ? "MB/秒" : "MB/s";
        double mbPerSec = bytesPerSec / (1024.0 * 1024.0);
        if (mbPerSec < 0.05)
        {
            return $"0 {unit}";
        }

        return string.Format(CultureInfo.CurrentUICulture, "{0:F1} {1}", mbPerSec, unit);
    }

    private static string FormatNetMbps(double bytesPerSec)
    {
        if (!double.IsFinite(bytesPerSec) || bytesPerSec < 0)
        {
            return MetricFormatter.UnavailableDash;
        }

        double mbps = (bytesPerSec * 8.0) / 1_000_000.0;
        if (mbps < 0.05)
        {
            return "0 Mbps";
        }

        return string.Format(CultureInfo.CurrentUICulture, "{0:F1} Mbps", mbps);
    }

    private void NotifySortProperties()
    {
        OnPropertyChanged(nameof(IsSortedByName));
        OnPropertyChanged(nameof(IsSortedByStatus));
        OnPropertyChanged(nameof(IsSortedByCpu));
        OnPropertyChanged(nameof(IsSortedByMemory));
        OnPropertyChanged(nameof(IsSortedByDisk));
        OnPropertyChanged(nameof(IsSortedByNetwork));
        OnPropertyChanged(nameof(IsSortedByGpu));
        OnPropertyChanged(nameof(IsSortedByPower));
    }
}
