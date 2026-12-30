using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;
using CtrlShiftEsc.UI.Services;

namespace CtrlShiftEsc.UI.ViewModels;

public sealed partial class ProcessesViewModel : ObservableObject, ITreeScrollAnchorSource
{
    private const double MinNameColumnWidth = 140;
    private const double MaxNameColumnWidth = 720;
    private const double MinColumnWidth = 56;
    private const double MaxColumnWidth = 260;

    private readonly IUiInteractionHost _host;
    private readonly Dictionary<string, ProcessRowViewModel> _rowCache = new(StringComparer.Ordinal);
    private readonly Dictionary<(uint Pid, ulong StartTimeNs), ProcessRowViewModel> _singleProcessRowCache = new();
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
    private bool _suppressScrollAnchor;
    private ProcessRowViewModel? _pendingAnchorRow;

    private int _rowMetricsVersion;

    public event Action<object?>? BeforeRowsReconciled;
    public event Action<object?>? AfterRowsReconciled;

    public bool ShouldAnchorBackgroundTick => !_suppressScrollAnchor && SortColumn is "Name" or "Status";

    public int RowMetricsVersion => _rowMetricsVersion;

    public double GetRowHeight(object row) =>
        row is ProcessRowViewModel r ? r.EffectiveRowHeight : 28.0;

    public void UpdateDensityHeights(double parentRowHeight, double childRowHeight)
    {
        foreach (ProcessRowViewModel row in _rowCache.Values)
        {
            if (!row.IsTierHeader)
            {
                row.EffectiveRowHeight = row.Depth >= 1 ? childRowHeight : parentRowHeight;
            }
        }

        foreach (ProcessRowViewModel row in _singleProcessRowCache.Values)
        {
            if (!row.IsTierHeader)
            {
                row.EffectiveRowHeight = row.Depth >= 1 ? childRowHeight : parentRowHeight;
            }
        }

        _rowMetricsVersion++;
        OnPropertyChanged(nameof(RowMetricsVersion));
    }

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

    public ObservableCollection<ProcessRowViewModel> Rows { get; } = new BulkObservableCollection<ProcessRowViewModel>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedProcess))]
    [NotifyPropertyChangedFor(nameof(CanEndSelectedTask))]
    [NotifyPropertyChangedFor(nameof(CanToggleEfficiencyMode))]
    [NotifyPropertyChangedFor(nameof(IsSelectedEfficiencyMode))]
    [NotifyPropertyChangedFor(nameof(CanOpenFileLocation))]
    [NotifyPropertyChangedFor(nameof(CanGoToDetails))]
    [NotifyPropertyChangedFor(nameof(IsSelectedExpandable))]
    [NotifyPropertyChangedFor(nameof(CanExpandSelected))]
    [NotifyPropertyChangedFor(nameof(CanCollapseSelected))]
    private ProcessRowViewModel? _selectedRow;

    public bool IsSelectedEfficiencyMode => SelectedRow?.IsEfficiencyMode ?? false;
    public bool IsSelectedExpandable => SelectedRow is { IsExpandable: true };
    public bool CanExpandSelected => SelectedRow is { IsExpandable: true, IsExpanded: false };
    public bool CanCollapseSelected => SelectedRow is { IsExpandable: true, IsExpanded: true };

    [ObservableProperty] private string _totalCpuSummary = "0%";
    [ObservableProperty] private string _totalMemorySummary = "0%";
    [ObservableProperty] private string _totalDiskSummary = "0%";
    [ObservableProperty] private string _totalNetworkSummary = "0%";
    [ObservableProperty] private string _totalGpuSummary = "0%";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalVisibleColumnsWidth))]
    private bool _showStatusColumn = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalVisibleColumnsWidth))]
    private bool _showCpuColumn = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalVisibleColumnsWidth))]
    private bool _showMemoryColumn = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalVisibleColumnsWidth))]
    private bool _showDiskColumn = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalVisibleColumnsWidth))]
    private bool _showNetworkColumn = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NetworkCellBorderThickness))]
    [NotifyPropertyChangedFor(nameof(GpuCellBorderThickness))]
    [NotifyPropertyChangedFor(nameof(TotalVisibleColumnsWidth))]
    private bool _showGpuColumn;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NetworkCellBorderThickness))]
    [NotifyPropertyChangedFor(nameof(GpuCellBorderThickness))]
    [NotifyPropertyChangedFor(nameof(TotalVisibleColumnsWidth))]
    private bool _showPowerColumn;

    // Native Win11 frames the rightmost heatmap column continuously through TierHeaders and rows.
    public Thickness NetworkCellBorderThickness => new(0, 0, 1, 0);

    public Thickness GpuCellBorderThickness => new(0, 0, 1, 0);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExpandAllCommand))]
    [NotifyCanExecuteChangedFor(nameof(CollapseAllCommand))]
    private bool _groupByType = true;
    [ObservableProperty] private bool _showMemoryAsPercent;
    [ObservableProperty] private bool _showDiskAsPercent;
    [ObservableProperty] private bool _showNetworkAsPercent;
    [ObservableProperty] private string _sortColumn = "Name";
    [ObservableProperty] private bool _sortDescending;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalVisibleColumnsWidth))]
    private double _nameColWidth = 360;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalVisibleColumnsWidth))]
    private double _statusColWidth = 120;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalVisibleColumnsWidth))]
    private double _cpuColWidth = 73;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalVisibleColumnsWidth))]
    private double _memoryColWidth = OperatingSystem.IsMacOS() ? 80 : 73;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalVisibleColumnsWidth))]
    private double _diskColWidth = 73;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalVisibleColumnsWidth))]
    private double _networkColWidth = 73;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalVisibleColumnsWidth))]
    private double _gpuColWidth = 73;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalVisibleColumnsWidth))]
    private double _powerColWidth = 92;

    [ObservableProperty] private bool _isEmptySearchResult;
    [ObservableProperty] private string _matchCountText = string.Empty;

    public double TotalFixedColumnsWidth =>
        (ShowStatusColumn ? StatusColWidth : 0) +
        (ShowCpuColumn ? CpuColWidth : 0) +
        (ShowMemoryColumn ? MemoryColWidth : 0) +
        (ShowDiskColumn ? DiskColWidth : 0) +
        (ShowNetworkColumn ? NetworkColWidth : 0) +
        (ShowGpuColumn ? GpuColWidth : 0) +
        (ShowPowerColumn ? PowerColWidth : 0);

    public double TotalVisibleColumnsWidth => NameColWidth + TotalFixedColumnsWidth;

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

        RebuildRowsWithoutScrollAnchor();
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

    partial void OnShowGpuColumnChanged(bool value)
    {
        if (value && _lastSnapshot is not null)
        {
            RebuildRows();
        }
    }

    partial void OnShowPowerColumnChanged(bool value)
    {
        if (value && _lastSnapshot is not null)
        {
            RebuildRows();
        }
    }

    public Action<double>? BeginColumnResize(string columnKey) => columnKey switch
    {
        "Name" => CreateClampedResize(NameColWidth, MinNameColumnWidth, MaxNameColumnWidth, w => NameColWidth = w),
        "Status" => CreateClampedResize(StatusColWidth, MinColumnWidth, MaxColumnWidth, w => StatusColWidth = w),
        "Cpu" => CreateClampedResize(CpuColWidth, MinColumnWidth, MaxColumnWidth, w => CpuColWidth = w),
        "Memory" => CreateClampedResize(MemoryColWidth, MinColumnWidth, MaxColumnWidth, w => MemoryColWidth = w),
        "Disk" => CreateClampedResize(DiskColWidth, MinColumnWidth, MaxColumnWidth, w => DiskColWidth = w),
        "Network" => CreateClampedResize(NetworkColWidth, MinColumnWidth, MaxColumnWidth, w => NetworkColWidth = w),
        "Gpu" => CreateClampedResize(GpuColWidth, MinColumnWidth, MaxColumnWidth, w => GpuColWidth = w),
        "Power" => CreateClampedResize(PowerColWidth, MinColumnWidth, MaxColumnWidth, w => PowerColWidth = w),
        _ => null,
    };

    private static Action<double> CreateClampedResize(double startWidth, double min, double max, Action<double> setter) =>
        totalDelta =>
        {
            if (double.IsFinite(totalDelta))
            {
                setter(Math.Clamp(startWidth + totalDelta, min, max));
            }
        };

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
        ShowStatusColumn = true;
        ShowCpuColumn = true;
        ShowMemoryColumn = true;
        ShowDiskColumn = true;
        ShowNetworkColumn = true;
        ShowGpuColumn = false;
        ShowPowerColumn = false;
        NameColWidth = 360;
        StatusColWidth = 120;
        CpuColWidth = 73;
        MemoryColWidth = OperatingSystem.IsMacOS() ? 80 : 73;
        DiskColWidth = 73;
        NetworkColWidth = 73;
        GpuColWidth = 73;
        PowerColWidth = 92;
        SyncSettingsFromHost();
        RebuildRowsWithoutScrollAnchor();
    }

    public void SetSearchQuery(string query)
    {
        string normalized = query.Trim();
        if (string.Equals(_searchQuery, normalized, StringComparison.Ordinal))
        {
            return;
        }

        _searchQuery = normalized;
        RebuildRowsWithoutScrollAnchor();
    }

    public void RefreshVisualThemeOrLocalization() => RebuildRows();

    public void RefreshIcons(IReadOnlySet<string>? updatedPaths = null)
    {
        foreach (ProcessRowViewModel row in _rowCache.Values)
        {
            if (row.IsMetricRow && !string.IsNullOrEmpty(row.IconExePath))
            {
                if (updatedPaths is not null && !NativeIconProvider.MatchesUpdatedBatch(row.IconExePath, updatedPaths))
                {
                    continue;
                }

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
        for (int i = 0; i < snapshot.Disks.Count; i++)
        {
            DiskInfo d = snapshot.Disks[i];
            if (d.ActiveTimePct.IsAvailable)
            {
                anyDiskActive = true;
                maxDiskActive = Math.Max(maxDiskActive, d.ActiveTimePct.Value);
            }
        }

        TotalDiskSummary = anyDiskActive
            ? string.Format(CultureInfo.CurrentUICulture, "{0:F0}%", Math.Clamp(maxDiskActive, 0, 100))
            : "0%";

        double netPct = ProcessMetricsFormatter.ComputeSystemNetworkPercent(snapshot.Networks);
        TotalNetworkSummary = string.Format(CultureInfo.CurrentUICulture, "{0:F0}%", Math.Clamp(netPct, 0, 100));

        double maxGpu = 0;
        bool anyGpu = false;
        for (int i = 0; i < snapshot.Gpus.Count; i++)
        {
            GpuInfo g = snapshot.Gpus[i];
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
        RebuildRowsWithoutScrollAnchor();
    }

    private void RebuildRowsWithoutScrollAnchor()
    {
        _suppressScrollAnchor = true;
        try
        {
            RebuildRows();
        }
        finally
        {
            _suppressScrollAnchor = false;
        }
    }

    [RelayCommand]
    private void ToggleRowExpanded(ProcessRowViewModel? row = null)
    {
        row ??= SelectedRow;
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

        OnPropertyChanged(nameof(CanExpandSelected));
        OnPropertyChanged(nameof(CanCollapseSelected));

        _pendingAnchorRow = row;
        try
        {
            if (!TrySpliceGroupChildrenInPlace(row))
            {
                RebuildRows();
            }
        }
        finally
        {
            _pendingAnchorRow = null;
        }
    }

    private bool TrySpliceGroupChildrenInPlace(ProcessRowViewModel groupRow)
    {
        if (_lastSnapshot is null ||
            groupRow.Kind != ProcessRowKind.AppGroup ||
            groupRow.GroupMembers is not { Count: > 0 } members)
        {
            return false;
        }

        int rowIdx = Rows.IndexOf(groupRow);
        if (rowIdx < 0)
        {
            return false;
        }

        BeforeRowsReconciled?.Invoke(groupRow);
        try
        {
            if (!groupRow.IsExpanded)
            {
                int endIdx = rowIdx + 1;
                bool selectedWasChild = false;
                while (endIdx < Rows.Count && Rows[endIdx].Depth > groupRow.Depth)
                {
                    if (ReferenceEquals(Rows[endIdx], SelectedRow))
                    {
                        selectedWasChild = true;
                    }

                    endIdx++;
                }

                if (selectedWasChild)
                {
                    SelectedRow = groupRow;
                }

                for (int i = endIdx - 1; i > rowIdx; i--)
                {
                    Rows.RemoveAt(i);
                }
            }
            else
            {
                // Avoid duplicate insertion if children are already present.
                if (rowIdx + 1 < Rows.Count && Rows[rowIdx + 1].Depth > groupRow.Depth)
                {
                    return false;
                }

                SystemSnapshot snap = _lastSnapshot;
                HeatmapPaletteOption palette = _host.Settings.Current.HeatmapPalette;
                bool isDark = _host.IsDarkTheme;
                bool compact = _host.Settings.Current.Density == RowDensityOption.Compact;
                double rowH = compact ? 22 : 28;
                ulong totalRam = Math.Max(1UL, snap.Memory.TotalBytes);

                List<ProcessInfo> sortedChildren = SortProcessList(members);
                for (int i = 0; i < sortedChildren.Count; i++)
                {
                    ProcessRowViewModel childRow = PopulateSingleProcessRow(
                        sortedChildren[i],
                        groupRow.Depth + 1,
                        snap,
                        totalRam,
                        palette,
                        isDark,
                        rowH,
                        rowH);
                    Rows.Insert(rowIdx + 1 + i, childRow);
                }
            }
        }
        finally
        {
            AfterRowsReconciled?.Invoke(groupRow);
        }

        return true;
    }

    [RelayCommand(CanExecute = nameof(GroupByType))]
    private void ExpandAll()
    {
        if (_lastSnapshot is null || !GroupByType)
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

        _pendingAnchorRow = SelectedRow;
        try
        {
            RebuildRows();
        }
        finally
        {
            _pendingAnchorRow = null;
        }

        OnPropertyChanged(nameof(CanExpandSelected));
        OnPropertyChanged(nameof(CanCollapseSelected));
    }

    [RelayCommand(CanExecute = nameof(GroupByType))]
    private void CollapseAll()
    {
        if (!GroupByType)
        {
            return;
        }

        _expandedKeys.Clear();
        _expandedKeys.Add("tier:App");
        _expandedKeys.Add("tier:Background");
        _expandedKeys.Add("tier:System");

        _pendingAnchorRow = SelectedRow;
        try
        {
            RebuildRows();
        }
        finally
        {
            _pendingAnchorRow = null;
        }

        OnPropertyChanged(nameof(CanExpandSelected));
        OnPropertyChanged(nameof(CanCollapseSelected));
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
    private void SetMemoryValues() => ShowMemoryAsPercent = false;

    [RelayCommand]
    private void SetMemoryPercents() => ShowMemoryAsPercent = true;

    [RelayCommand]
    private void SetDiskValues() => ShowDiskAsPercent = false;

    [RelayCommand]
    private void SetDiskPercents() => ShowDiskAsPercent = true;

    [RelayCommand]
    private void SetNetworkValues() => ShowNetworkAsPercent = false;

    [RelayCommand]
    private void SetNetworkPercents() => ShowNetworkAsPercent = true;

    [RelayCommand]
    private void ToggleStatusColumn() => ShowStatusColumn = !ShowStatusColumn;

    [RelayCommand]
    private void ToggleCpuColumn() => ShowCpuColumn = !ShowCpuColumn;

    [RelayCommand]
    private void ToggleMemoryColumn() => ShowMemoryColumn = !ShowMemoryColumn;

    [RelayCommand]
    private void ToggleDiskColumn() => ShowDiskColumn = !ShowDiskColumn;

    [RelayCommand]
    private void ToggleNetworkColumn() => ShowNetworkColumn = !ShowNetworkColumn;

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
        int descendants = ProcessMetricsFormatter.CountDescendants(_lastSnapshot?.Processes, proc.Pid);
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
