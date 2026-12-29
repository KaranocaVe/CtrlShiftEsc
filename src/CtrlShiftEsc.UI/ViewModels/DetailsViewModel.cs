using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;

namespace CtrlShiftEsc.UI.ViewModels;

public sealed partial class DetailRowViewModel : ObservableObject
{
    public DetailRowViewModel(string key)
    {
        Key = key;
    }

    public string Key { get; }

    [ObservableProperty] private uint _pid;
    [ObservableProperty] private ulong _startTimeNs;
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _pidText = string.Empty;
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private string _userName = string.Empty;
    [ObservableProperty] private string _cpuText = string.Empty;
    [ObservableProperty] private string _memoryText = string.Empty;
    [ObservableProperty] private string _threadsText = string.Empty;
    [ObservableProperty] private string _handlesText = string.Empty;
    [ObservableProperty] private string? _handlesTooltip;
    [ObservableProperty] private string _priorityText = string.Empty;
    [ObservableProperty] private string _archText = string.Empty;
    [ObservableProperty] private string _uacText = string.Empty;
    [ObservableProperty] private string _description = string.Empty;
    [ObservableProperty] private string? _descriptionTooltip;
    [ObservableProperty] private string _commandLine = string.Empty;
    [ObservableProperty] private bool _isSuspended;
    [ObservableProperty] private bool _isEfficiencyMode;
    [ObservableProperty] private bool _isCritical;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAppIcon))]
    private Bitmap? _appIcon;

    public bool HasAppIcon => AppIcon is not null;

    public ProcessInfo? Raw { get; set; }
    public double SortCpu { get; set; }
    public ulong SortMemory { get; set; }
    public uint SortThreads { get; set; }
    public uint SortHandles { get; set; }
}

public sealed partial class DetailsViewModel : ObservableObject
{
    private readonly IUiInteractionHost _host;
    private readonly Dictionary<string, DetailRowViewModel> _cache = new(StringComparer.Ordinal);
    private SystemSnapshot? _lastSnapshot;
    private string _searchQuery = string.Empty;
    private uint? _pendingSelectPid;

    public DetailsViewModel(IUiInteractionHost host)
    {
        _host = host;
        UpdatePlatformHeaders();
    }

    public ObservableCollection<DetailRowViewModel> Rows { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyPropertyChangedFor(nameof(CanSetAffinity))]
    [NotifyPropertyChangedFor(nameof(CanSuspendOrResume))]
    [NotifyPropertyChangedFor(nameof(CanToggleEfficiencyMode))]
    [NotifyPropertyChangedFor(nameof(CanSetPriority))]
    [NotifyPropertyChangedFor(nameof(IsSelectedSuspended))]
    [NotifyPropertyChangedFor(nameof(IsSelectedEfficiencyMode))]
    [NotifyPropertyChangedFor(nameof(IsSelectedPriorityRealtime))]
    [NotifyPropertyChangedFor(nameof(IsSelectedPriorityHigh))]
    [NotifyPropertyChangedFor(nameof(IsSelectedPriorityAboveNormal))]
    [NotifyPropertyChangedFor(nameof(IsSelectedPriorityNormal))]
    [NotifyPropertyChangedFor(nameof(IsSelectedPriorityBelowNormal))]
    [NotifyPropertyChangedFor(nameof(IsSelectedPriorityLow))]
    private DetailRowViewModel? _selectedRow;

    [ObservableProperty] private string _handlesColumnHeader = "File descriptors";
    [ObservableProperty] private string _sortColumn = "Name";
    [ObservableProperty] private bool _sortDescending;
    [ObservableProperty] private string _countText = string.Empty;
    [ObservableProperty] private bool _isEmptyState;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FixedColumnsWidth))]
    private double _nameColWidth = 145;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FixedColumnsWidth))]
    private double _pidColWidth = 50;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FixedColumnsWidth))]
    private double _statusColWidth = 76;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FixedColumnsWidth))]
    private double _userColWidth = 80;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FixedColumnsWidth))]
    private double _cpuColWidth = 40;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FixedColumnsWidth))]
    private double _memoryColWidth = 124;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FixedColumnsWidth))]
    private double _threadsColWidth = 54;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FixedColumnsWidth))]
    private double _handlesColWidth = 64;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FixedColumnsWidth))]
    private double _priorityColWidth = 74;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FixedColumnsWidth))]
    private double _archColWidth = 64;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FixedColumnsWidth))]
    private double _uacColWidth = 88;

    [ObservableProperty]
    private double _descriptionColWidth = 160;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FixedColumnsWidth))]
    private bool _showThreadsColumn;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FixedColumnsWidth))]
    private bool _showHandlesColumn;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FixedColumnsWidth))]
    private bool _showPriorityColumn;

    public double FixedColumnsWidth =>
        NameColWidth + PidColWidth + StatusColWidth + UserColWidth + CpuColWidth +
        MemoryColWidth +
        (ShowThreadsColumn ? ThreadsColWidth : 0) +
        (ShowHandlesColumn ? HandlesColWidth : 0) +
        (ShowPriorityColumn ? PriorityColWidth : 0) +
        ArchColWidth +
        (ShowUacColumn ? UacColWidth : 0);

    public void UpdateDescriptionColumnForViewport(double viewportWidth)
    {
        if (!double.IsFinite(viewportWidth) || viewportWidth <= 0)
        {
            return;
        }

        double target = Math.Max(72.0, Math.Floor(viewportWidth) - FixedColumnsWidth);
        if (Math.Abs(DescriptionColWidth - target) > 0.25)
        {
            DescriptionColWidth = target;
        }
    }

    public bool IsSortedByName => SortColumn == "Name";
    public bool IsSortedByPid => SortColumn == "Pid";
    public bool IsSortedByStatus => SortColumn == "Status";
    public bool IsSortedByUser => SortColumn == "User";
    public bool IsSortedByCpu => SortColumn == "Cpu";
    public bool IsSortedByMemory => SortColumn == "Memory";
    public bool IsSortedByThreads => SortColumn == "Threads";
    public bool IsSortedByHandles => SortColumn == "Handles";
    public bool IsSortedByPriority => SortColumn == "Priority";
    public bool IsSortedByArch => SortColumn == "Arch";
    public bool IsSortedByUac => SortColumn == "Uac";
    public bool IsSortedByDescription => SortColumn == "Description";

    public bool ShowUacColumn => _host.Capabilities.Platform == PlatformId.Windows;
    public bool HasSelection => SelectedRow?.Raw is not null;
    public bool CanSetAffinity => HasSelection && _host.Capabilities.ProcessAffinity;
    public string AffinityDisabledTooltip => _host.Capabilities.ProcessAffinity
        ? LocalizationService.Instance.GetString("Str.Cmd.SetAffinity", "Set affinity")
        : LocalizationService.Instance.GetString("Str.Dialog.Affinity.MacOsUnsupported", "Processor affinity is not supported on macOS.");
    public bool CanSuspendOrResume => HasSelection && _host.Capabilities.ProcessSuspendResume && !(SelectedRow?.IsCritical ?? true);
    public bool CanToggleEfficiencyMode => HasSelection && _host.Capabilities.ProcessEfficiencyMode && !(SelectedRow?.IsCritical ?? true);
    public bool CanSetPriority => HasSelection && _host.Capabilities.ProcessPriority;
    public bool IsSelectedSuspended => SelectedRow?.IsSuspended ?? false;
    public bool IsSelectedEfficiencyMode => SelectedRow?.IsEfficiencyMode ?? false;
    private int SelectedPriorityBucket => RankPriority(SelectedRow?.Raw?.PriorityRaw, _host.Capabilities.Platform);
    public bool IsSelectedPriorityRealtime => SelectedRow?.Raw?.PriorityRaw.IsAvailable == true && SelectedPriorityBucket == 6;
    public bool IsSelectedPriorityHigh => SelectedRow?.Raw?.PriorityRaw.IsAvailable == true && SelectedPriorityBucket == 5;
    public bool IsSelectedPriorityAboveNormal => SelectedRow?.Raw?.PriorityRaw.IsAvailable == true && SelectedPriorityBucket == 4;
    public bool IsSelectedPriorityNormal => SelectedRow?.Raw?.PriorityRaw.IsAvailable == true && SelectedPriorityBucket == 3;
    public bool IsSelectedPriorityBelowNormal => SelectedRow?.Raw?.PriorityRaw.IsAvailable == true && SelectedPriorityBucket == 2;
    public bool IsSelectedPriorityLow => SelectedRow?.Raw?.PriorityRaw.IsAvailable == true && SelectedPriorityBucket == 1;

    public void UpdatePlatformHeaders()
    {
        var loc = LocalizationService.Instance;
        HandlesColumnHeader = _host.Capabilities.Platform == PlatformId.Windows
            ? loc.GetString("Str.Col.Handles", "Handles")
            : loc.GetString("Str.Col.FileDescriptors", "File descriptors");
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

    public event Action<DetailRowViewModel>? ScrollToRowRequested;

    public void SelectProcessByPid(uint pid)
    {
        _pendingSelectPid = pid;
        DetailRowViewModel? match = Rows.FirstOrDefault(r => r.Pid == pid);
        if (match is not null)
        {
            SelectedRow = match;
            _pendingSelectPid = null;
            ScrollToRowRequested?.Invoke(match);
        }
    }

    public void UpdateSnapshot(SystemSnapshot snapshot)
    {
        _lastSnapshot = snapshot;
        UpdatePlatformHeaders();
        RebuildRows();
    }

    public void RefreshLocalization()
    {
        UpdatePlatformHeaders();
        RebuildRows();
    }

    public void RefreshIcons(IReadOnlySet<string>? updatedPaths = null)
    {
        foreach (DetailRowViewModel row in _cache.Values)
        {
            if (row.Raw is { } proc && !string.IsNullOrWhiteSpace(proc.ExePath))
            {
                if (updatedPaths is not null && !updatedPaths.Contains(proc.ExePath))
                {
                    continue;
                }

                Bitmap? icon = NativeIconProvider.TryGetSmallIcon(proc.ExePath);
                if (!ReferenceEquals(row.AppIcon, icon))
                {
                    row.AppIcon = icon;
                }
            }
        }
    }

    public Action<double>? BeginColumnResize(string key) => key switch
    {
        "Name" => CreateClampedResize(NameColWidth, 44, 480, w => NameColWidth = w),
        "Pid" => CreateClampedResize(PidColWidth, 44, 300, w => PidColWidth = w),
        "Status" => CreateClampedResize(StatusColWidth, 44, 300, w => StatusColWidth = w),
        "User" => CreateClampedResize(UserColWidth, 44, 300, w => UserColWidth = w),
        "Cpu" => CreateClampedResize(CpuColWidth, 44, 300, w => CpuColWidth = w),
        "Memory" => CreateClampedResize(MemoryColWidth, 44, 300, w => MemoryColWidth = w),
        "Threads" => CreateClampedResize(ThreadsColWidth, 44, 300, w => ThreadsColWidth = w),
        "Handles" => CreateClampedResize(HandlesColWidth, 44, 300, w => HandlesColWidth = w),
        "Priority" => CreateClampedResize(PriorityColWidth, 44, 300, w => PriorityColWidth = w),
        "Arch" => CreateClampedResize(ArchColWidth, 44, 300, w => ArchColWidth = w),
        "Uac" => CreateClampedResize(UacColWidth, 56, 300, w => UacColWidth = w),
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

    public void AdjustColumnWidth(string key, double delta)
    {
        if (double.IsNaN(delta) || double.IsInfinity(delta) || Math.Abs(delta) < 0.01)
        {
            return;
        }

        switch (key)
        {
            case "Name": NameColWidth = Math.Clamp(NameColWidth + delta, 44, 480); break;
            case "Pid": PidColWidth = Math.Clamp(PidColWidth + delta, 44, 300); break;
            case "Status": StatusColWidth = Math.Clamp(StatusColWidth + delta, 44, 300); break;
            case "User": UserColWidth = Math.Clamp(UserColWidth + delta, 44, 300); break;
            case "Cpu": CpuColWidth = Math.Clamp(CpuColWidth + delta, 44, 300); break;
            case "Memory": MemoryColWidth = Math.Clamp(MemoryColWidth + delta, 44, 300); break;
            case "Threads": ThreadsColWidth = Math.Clamp(ThreadsColWidth + delta, 44, 300); break;
            case "Handles": HandlesColWidth = Math.Clamp(HandlesColWidth + delta, 44, 300); break;
            case "Priority": PriorityColWidth = Math.Clamp(PriorityColWidth + delta, 44, 300); break;
            case "Arch": ArchColWidth = Math.Clamp(ArchColWidth + delta, 44, 300); break;
            case "Uac": UacColWidth = Math.Clamp(UacColWidth + delta, 56, 300); break;
        }
    }

    public void ResetViewState()
    {
        NameColWidth = 145;
        PidColWidth = 50;
        StatusColWidth = 76;
        UserColWidth = 80;
        CpuColWidth = 40;
        MemoryColWidth = 124;
        ThreadsColWidth = 54;
        HandlesColWidth = 64;
        PriorityColWidth = 74;
        ArchColWidth = 64;
        UacColWidth = 88;
        DescriptionColWidth = 160;
        ShowThreadsColumn = false;
        ShowHandlesColumn = false;
        ShowPriorityColumn = false;
    }

    [RelayCommand]
    private void ToggleThreadsColumn() => ShowThreadsColumn = !ShowThreadsColumn;

    [RelayCommand]
    private void ToggleHandlesColumn() => ShowHandlesColumn = !ShowHandlesColumn;

    [RelayCommand]
    private void TogglePriorityColumn() => ShowPriorityColumn = !ShowPriorityColumn;

    [RelayCommand]
    private void RunNewTask() => _host.OpenRunNewTaskDialog();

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
            SortDescending = column is "Cpu" or "Memory" or "Threads" or "Handles" or "Pid";
        }

        NotifySortProperties();
        RebuildRows();
    }

    [RelayCommand]
    private async Task EndTaskAsync()
    {
        if (SelectedRow?.Raw is not { } proc)
        {
            return;
        }

        var loc = LocalizationService.Instance;
        if (SelectedRow.IsCritical && _host.Settings.Current.ConfirmEndCriticalProcess)
        {
            ConfirmDialogResult res = await _host.ShowConfirmDialogAsync(new ConfirmDialogRequest(
                Title: loc.FormatString("Str.Dialog.EndCritical.Title", proc.Name),
                Body: loc.FormatString("Str.Dialog.EndCritical.Body", proc.Name, proc.Pid),
                ConfirmButtonText: loc.GetString("Str.Cmd.EndTask", "End task"),
                IsDestructive: true,
                CheckBoxText: loc.GetString("Str.Dialog.EndCritical.ConfirmCheck", "Abandon unsaved data and end process"),
                RequireCheckBoxToConfirm: true));
            if (!res.Confirmed)
            {
                return;
            }
        }

        try
        {
            await _host.CoreClient.ExecuteProcessActionAsync(proc.Pid, proc.StartTimeNs, ProcessActionKind.Terminate);
            _host.ShowNotification("success", loc.GetString("Str.Cmd.EndTask", "End task"), $"Terminated {proc.Name} (PID {proc.Pid}).");
            await _host.RequestImmediateRefreshAsync();
        }
        catch (Exception ex)
        {
            _host.ShowNotification("error", loc.GetString("Str.Cmd.EndTask", "End task"), ex.Message);
        }
    }

    [RelayCommand]
    private async Task EndProcessTreeAsync()
    {
        if (SelectedRow?.Raw is not { } proc)
        {
            return;
        }

        var loc = LocalizationService.Instance;
        int descendants = CountDescendants(proc.Pid);
        bool requireCheck = SelectedRow.IsCritical && _host.Settings.Current.ConfirmEndCriticalProcess;
        ConfirmDialogResult res = await _host.ShowConfirmDialogAsync(new ConfirmDialogRequest(
            Title: loc.FormatString("Str.Dialog.EndTree.Title", proc.Name),
            Body: loc.FormatString("Str.Dialog.EndTree.Body", proc.Name, proc.Pid, descendants),
            ConfirmButtonText: loc.GetString("Str.Cmd.EndProcessTree", "End process tree"),
            IsDestructive: true,
            CheckBoxText: requireCheck ? loc.GetString("Str.Dialog.EndCritical.ConfirmCheck", "Abandon unsaved data and end process") : null,
            RequireCheckBoxToConfirm: requireCheck));
        if (!res.Confirmed)
        {
            return;
        }

        try
        {
            await _host.CoreClient.ExecuteProcessActionAsync(proc.Pid, proc.StartTimeNs, ProcessActionKind.TerminateTree);
            _host.ShowNotification("success", loc.GetString("Str.Cmd.EndProcessTree", "End process tree"), $"Terminated process tree for {proc.Name} (PID {proc.Pid}).");
            await _host.RequestImmediateRefreshAsync();
        }
        catch (Exception ex)
        {
            _host.ShowNotification("error", loc.GetString("Str.Cmd.EndProcessTree", "End process tree"), ex.Message);
        }
    }

    [RelayCommand]
    private async Task SetPriorityAsync(string levelName)
    {
        if (SelectedRow?.Raw is not { } proc || !Enum.TryParse(levelName, ignoreCase: true, out PriorityLevel level))
        {
            return;
        }

        var loc = LocalizationService.Instance;
        try
        {
            await _host.CoreClient.SetProcessPriorityAsync(proc.Pid, proc.StartTimeNs, level);
            _host.ShowNotification("success", loc.GetString("Str.Cmd.SetPriority", "Set priority"), $"Updated priority of {proc.Name} (PID {proc.Pid}) to {level}.");
            await _host.RequestImmediateRefreshAsync();
        }
        catch (Exception ex)
        {
            _host.ShowNotification("error", loc.GetString("Str.Cmd.SetPriority", "Set priority"), ex.Message);
        }
    }

    [RelayCommand]
    private async Task SetAffinityAsync()
    {
        if (SelectedRow?.Raw is not { } proc)
        {
            return;
        }

        var loc = LocalizationService.Instance;
        if (!_host.Capabilities.ProcessAffinity)
        {
            _host.ShowNotification("info", loc.GetString("Str.Cmd.SetAffinity", "Set affinity"), AffinityDisabledTooltip);
            return;
        }

        uint logicalCores = _lastSnapshot?.Cpu.LogicalCores ?? (uint)Environment.ProcessorCount;
        ulong? newMask = await _host.ShowAffinityDialogAsync(proc, logicalCores);
        if (!newMask.HasValue)
        {
            return;
        }

        try
        {
            await _host.CoreClient.SetProcessAffinityAsync(proc.Pid, proc.StartTimeNs, newMask.Value);
            _host.ShowNotification("success", loc.GetString("Str.Cmd.SetAffinity", "Set affinity"), $"Updated CPU affinity mask for {proc.Name} (PID {proc.Pid}).");
        }
        catch (Exception ex)
        {
            _host.ShowNotification("error", loc.GetString("Str.Cmd.SetAffinity", "Set affinity"), ex.Message);
        }
    }

    [RelayCommand]
    private async Task ToggleSuspendAsync()
    {
        if (SelectedRow?.Raw is not { } proc || !CanSuspendOrResume)
        {
            return;
        }

        ProcessActionKind action = SelectedRow.IsSuspended ? ProcessActionKind.Resume : ProcessActionKind.Suspend;
        string label = action == ProcessActionKind.Suspend
            ? LocalizationService.Instance.GetString("Str.Cmd.Suspend", "Suspend")
            : LocalizationService.Instance.GetString("Str.Cmd.Resume", "Resume");

        try
        {
            await _host.CoreClient.ExecuteProcessActionAsync(proc.Pid, proc.StartTimeNs, action);
            _host.ShowNotification("success", label, $"{label} succeeded for {proc.Name} (PID {proc.Pid}).");
            await _host.RequestImmediateRefreshAsync();
        }
        catch (Exception ex)
        {
            _host.ShowNotification("error", label, ex.Message);
        }
    }

    [RelayCommand]
    private async Task ToggleEfficiencyModeAsync()
    {
        if (SelectedRow?.Raw is not { } proc || !CanToggleEfficiencyMode)
        {
            return;
        }

        bool enable = !SelectedRow.IsEfficiencyMode;
        var loc = LocalizationService.Instance;
        string label = loc.GetString("Str.Cmd.EfficiencyMode", "Efficiency mode");

        if (enable && _host.Settings.Current.ConfirmEfficiencyMode)
        {
            ConfirmDialogResult res = await _host.ShowConfirmDialogAsync(new ConfirmDialogRequest(
                Title: loc.FormatString("Str.Dialog.Efficiency.Title", proc.Name),
                Body: loc.FormatString("Str.Dialog.Efficiency.Body", proc.Name),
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
            _host.ShowNotification("success", label, $"{(enable ? "Enabled" : "Disabled")} Efficiency mode for {proc.Name} (PID {proc.Pid}).");
            await _host.RequestImmediateRefreshAsync();
        }
        catch (Exception ex)
        {
            _host.ShowNotification("error", label, ex.Message);
        }
    }

    [RelayCommand]
    private void OpenFileLocation()
    {
        if (SelectedRow?.Raw is not { } proc)
        {
            return;
        }

        (bool ok, string msg) = ShellLauncher.OpenFileLocation(proc.ExePath);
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
    private void ShowProperties()
    {
        if (SelectedRow?.Raw is { } proc)
        {
            _host.OpenProcessPropertiesDialog(proc);
        }
    }

    [RelayCommand]
    private void GoToServices()
    {
        if (SelectedRow?.Raw is { } proc)
        {
            _host.NavigateToServicesForPid(proc.Pid);
        }
    }

    private void RebuildRows()
    {
        if (_lastSnapshot is null)
        {
            return;
        }

        SystemSnapshot snap = _lastSnapshot;
        bool hasSearch = !string.IsNullOrWhiteSpace(_searchQuery);
        uint? parsedPidQuery = hasSearch && uint.TryParse(_searchQuery, out uint parsedPid) ? parsedPid : null;
        uint prevPid = _pendingSelectPid ?? SelectedRow?.Pid ?? 0;
        ulong prevStart = _pendingSelectPid.HasValue ? 0 : SelectedRow?.StartTimeNs ?? 0;

        var desired = new List<DetailRowViewModel>(snap.Processes.Count);
        var activeKeys = new HashSet<string>(snap.Processes.Count, StringComparer.Ordinal);
        foreach (ProcessInfo proc in snap.Processes)
        {
            string key = $"{proc.Pid}:{proc.StartTimeNs}";
            activeKeys.Add(key);

            if (hasSearch && !MatchesSearch(proc, _searchQuery, parsedPidQuery))
            {
                continue;
            }

            if (!_cache.TryGetValue(key, out DetailRowViewModel? row))
            {
                row = new DetailRowViewModel(key);
                _cache[key] = row;
            }

            row.Raw = proc;
            row.Pid = proc.Pid;
            row.StartTimeNs = proc.StartTimeNs;
            row.Name = proc.Name;
            row.PidText = proc.Pid.ToString(CultureInfo.CurrentUICulture);
            row.StatusText = PlatformFormatter.FormatProcessStatus(proc.Status);
            row.UserName = FormatUserName(proc.User, snap.Host.Platform, snap.Host.Hostname, _host.Settings.Current.ShowFullAccountName);
            row.CpuText = proc.CpuPct.IsAvailable && double.IsFinite(proc.CpuPct.Value)
                ? Math.Clamp((int)Math.Round(proc.CpuPct.Value), 0, 100).ToString("D2", CultureInfo.InvariantCulture)
                : MetricFormatter.UnavailableDash;
            row.MemoryText = proc.MemoryWorkingBytes.IsAvailable
                ? string.Format(CultureInfo.CurrentUICulture, "{0:N0} K", proc.MemoryWorkingBytes.Value / 1024UL)
                : MetricFormatter.UnavailableDash;
            row.ThreadsText = proc.ThreadCount.IsAvailable
                ? proc.ThreadCount.Value.ToString(CultureInfo.CurrentUICulture)
                : MetricFormatter.UnavailableDash;
            (row.HandlesText, row.HandlesTooltip) = PlatformFormatter.FormatMetricCount(proc.HandleOrFdCount);
            row.PriorityText = PlatformFormatter.FormatPriority(proc.PriorityRaw, snap.Host.Platform);
            row.ArchText = PlatformFormatter.FormatArchitecture(proc.Arch);
            row.UacText = FormatUacVirtualization(proc.UacVirtualization);
            row.CommandLine = !string.IsNullOrWhiteSpace(proc.CommandLine)
                ? proc.CommandLine
                : proc.ExePath ?? string.Empty;
            row.Description = !string.IsNullOrWhiteSpace(proc.DisplayName) &&
                              !string.Equals(proc.DisplayName, proc.Name, StringComparison.OrdinalIgnoreCase)
                ? proc.DisplayName
                : string.Empty;
            row.DescriptionTooltip = !string.IsNullOrWhiteSpace(row.Description) &&
                                     !string.IsNullOrWhiteSpace(row.CommandLine) &&
                                     !string.Equals(row.Description, row.CommandLine, StringComparison.Ordinal)
                ? $"{row.Description}\n{row.CommandLine}"
                : !string.IsNullOrWhiteSpace(row.CommandLine)
                    ? row.CommandLine
                    : !string.IsNullOrWhiteSpace(row.Description)
                        ? row.Description
                        : null;
            row.IsSuspended = proc.Status is ProcessStatus.Suspended or ProcessStatus.Stopped;
            row.IsEfficiencyMode = proc.EfficiencyMode.IsAvailable && proc.EfficiencyMode.Value;
            row.IsCritical = PlatformFormatter.IsCriticalProcess(proc);
            row.AppIcon = NativeIconProvider.TryGetSmallIcon(proc.ExePath);

            row.SortCpu = proc.CpuPct.IsAvailable ? proc.CpuPct.Value : -1;
            row.SortMemory = proc.MemoryWorkingBytes.IsAvailable ? proc.MemoryWorkingBytes.Value : 0UL;
            row.SortThreads = proc.ThreadCount.IsAvailable ? proc.ThreadCount.Value : 0U;
            row.SortHandles = proc.HandleOrFdCount.IsAvailable ? proc.HandleOrFdCount.Value : 0U;
            desired.Add(row);
        }

        if (_cache.Count > activeKeys.Count)
        {
            foreach (string key in _cache.Keys.ToList())
            {
                if (!activeKeys.Contains(key))
                {
                    _cache.Remove(key);
                }
            }
        }

        desired.Sort((a, b) =>
        {
            int cmp = SortColumn switch
            {
                "Name" => StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name),
                "Pid" => a.Pid.CompareTo(b.Pid),
                "Status" => StringComparer.CurrentCultureIgnoreCase.Compare(a.StatusText, b.StatusText),
                "User" => StringComparer.CurrentCultureIgnoreCase.Compare(a.UserName, b.UserName),
                "Memory" => a.SortMemory.CompareTo(b.SortMemory),
                "Threads" => a.SortThreads.CompareTo(b.SortThreads),
                "Handles" => a.SortHandles.CompareTo(b.SortHandles),
                "Priority" => RankPriority(a.Raw?.PriorityRaw, snap.Host.Platform).CompareTo(RankPriority(b.Raw?.PriorityRaw, snap.Host.Platform)),
                "Arch" => StringComparer.CurrentCultureIgnoreCase.Compare(a.ArchText, b.ArchText),
                "Uac" => StringComparer.CurrentCultureIgnoreCase.Compare(a.UacText, b.UacText),
                "Description" => StringComparer.CurrentCultureIgnoreCase.Compare(a.Description, b.Description),
                _ => a.SortCpu.CompareTo(b.SortCpu),
            };
            if (cmp == 0)
            {
                return a.Pid.CompareTo(b.Pid);
            }

            return SortDescending ? -cmp : cmp;
        });

        ReconcileCollection(desired);

        if (prevPid != 0)
        {
            bool wasPendingSelect = _pendingSelectPid.HasValue;
            DetailRowViewModel? restored = Rows.FirstOrDefault(r =>
                r.Pid == prevPid && (prevStart == 0 || r.StartTimeNs == prevStart));
            if (restored is not null)
            {
                SelectedRow = restored;
                _pendingSelectPid = null;
                if (wasPendingSelect)
                {
                    ScrollToRowRequested?.Invoke(restored);
                }
            }
        }

        CountText = hasSearch
            ? LocalizationService.Instance.FormatString("Str.App.ShowingCount", desired.Count, snap.Processes.Count)
            : string.Empty;
        IsEmptyState = Rows.Count == 0;
    }

    private int CountDescendants(uint rootPid) =>
        ProcessMetricsFormatter.CountDescendants(_lastSnapshot?.Processes, rootPid);

    private static string FormatUacVirtualization(MetricValue<byte> metric)
    {
        if (!metric.IsAvailable)
        {
            return MetricFormatter.UnavailableDash;
        }

        var loc = LocalizationService.Instance;
        return metric.Value switch
        {
            0 => loc.GetString("Str.Uac.NotAllowed", "Not allowed"),
            1 => loc.GetString("Str.Status.Disabled", "Disabled"),
            2 => loc.GetString("Str.Status.Enabled", "Enabled"),
            _ => MetricFormatter.UnavailableDash,
        };
    }

    private static int RankPriority(MetricValue<int>? rawPriority, PlatformId platform)
    {
        if (rawPriority is not { IsAvailable: true })
        {
            return 0;
        }

        int v = rawPriority.Value.Value;
        if (platform == PlatformId.Windows)
        {
            return v switch
            {
                >= 24 => 6, // Realtime
                >= 13 => 5, // High
                >= 10 => 4, // AboveNormal
                >= 8 => 3,  // Normal
                >= 6 => 2,  // BelowNormal
                _ => 1,     // Low / Idle
            };
        }

        // POSIX nice buckets (-20 highest .. +19 lowest).
        return v switch
        {
            <= -15 => 6,
            <= -5 => 5,
            < 0 => 4,
            0 => 3,
            <= 10 => 2,
            _ => 1,
        };
    }

    private void ReconcileCollection(List<DetailRowViewModel> desired) =>
        CollectionReconciler.Reconcile(Rows, desired, SelectedRow);

    private static string FormatUserName(string? rawUser, PlatformId platform, string? hostname, bool showFullAccountName)
    {
        if (string.IsNullOrWhiteSpace(rawUser))
        {
            return MetricFormatter.UnavailableDash;
        }

        string user = rawUser.Trim();
        if (platform == PlatformId.Windows)
        {
            // sysinfo resolves S-1-5-18 (LocalSystem) via LookupAccountSidW as "COMPUTERNAME$".
            if (user.EndsWith('$') &&
                !string.IsNullOrWhiteSpace(hostname) &&
                string.Equals(user[..^1], hostname.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return showFullAccountName ? @"NT AUTHORITY\SYSTEM" : "SYSTEM";
            }

            if (!showFullAccountName)
            {
                int sep = user.LastIndexOf('\\');
                if (sep >= 0 && sep + 1 < user.Length)
                {
                    user = user[(sep + 1)..];
                }
            }
        }

        return user;
    }

    private static bool MatchesSearch(ProcessInfo p, string q, uint? parsedPidQuery)
    {
        if (p.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            p.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(p.User) && p.User.Contains(q, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(p.CommandLine) && p.CommandLine.Contains(q, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (parsedPidQuery.HasValue && p.Pid == parsedPidQuery.Value)
        {
            return true;
        }

        return false;
    }

    private void NotifySortProperties()
    {
        OnPropertyChanged(nameof(IsSortedByName));
        OnPropertyChanged(nameof(IsSortedByPid));
        OnPropertyChanged(nameof(IsSortedByStatus));
        OnPropertyChanged(nameof(IsSortedByUser));
        OnPropertyChanged(nameof(IsSortedByCpu));
        OnPropertyChanged(nameof(IsSortedByMemory));
        OnPropertyChanged(nameof(IsSortedByThreads));
        OnPropertyChanged(nameof(IsSortedByHandles));
        OnPropertyChanged(nameof(IsSortedByPriority));
        OnPropertyChanged(nameof(IsSortedByArch));
        OnPropertyChanged(nameof(IsSortedByUac));
        OnPropertyChanged(nameof(IsSortedByDescription));
    }
}
