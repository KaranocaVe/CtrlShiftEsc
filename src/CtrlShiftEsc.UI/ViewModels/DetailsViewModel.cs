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
    private DetailRowViewModel? _selectedRow;

    [ObservableProperty] private string _handlesColumnHeader = "File descriptors";
    [ObservableProperty] private string _sortColumn = "Cpu";
    [ObservableProperty] private bool _sortDescending = true;
    [ObservableProperty] private string _countText = string.Empty;
    [ObservableProperty] private bool _isEmptyState;

    public bool HasSelection => SelectedRow?.Raw is not null;
    public bool CanSetAffinity => HasSelection && _host.Capabilities.ProcessAffinity;
    public string AffinityDisabledTooltip => _host.Capabilities.ProcessAffinity
        ? LocalizationService.Instance.GetString("Str.Cmd.SetAffinity", "Set affinity")
        : LocalizationService.Instance.GetString("Str.Dialog.Affinity.MacOsUnsupported", "Processor affinity is not supported on macOS.");
    public bool CanSuspendOrResume => HasSelection && _host.Capabilities.ProcessSuspendResume && !(SelectedRow?.IsCritical ?? true);
    public bool CanToggleEfficiencyMode => HasSelection && _host.Capabilities.ProcessEfficiencyMode && !(SelectedRow?.IsCritical ?? true);
    public bool CanSetPriority => HasSelection && _host.Capabilities.ProcessPriority;
    public bool IsSelectedSuspended => SelectedRow?.IsSuspended ?? false;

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

    public void SelectProcessByPid(uint pid)
    {
        _pendingSelectPid = pid;
        DetailRowViewModel? match = Rows.FirstOrDefault(r => r.Pid == pid);
        if (match is not null)
        {
            SelectedRow = match;
            _pendingSelectPid = null;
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

    public void RefreshIcons()
    {
        foreach (DetailRowViewModel row in _cache.Values)
        {
            if (row.Raw is { } proc && !string.IsNullOrWhiteSpace(proc.ExePath))
            {
                Bitmap? icon = NativeIconProvider.TryGetIcon(proc.ExePath);
                if (!ReferenceEquals(row.AppIcon, icon))
                {
                    row.AppIcon = icon;
                }
            }
        }
    }

    [RelayCommand]
    private void RunNewTask() => _host.OpenRunNewTaskDialog();

    [RelayCommand]
    private void SortBy(string column)
    {
        if (SortColumn == column)
        {
            SortDescending = !SortDescending;
        }
        else
        {
            SortColumn = column;
            SortDescending = column is "Cpu" or "Memory" or "Threads" or "Handles" or "Pid";
        }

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
        ConfirmDialogResult res = await _host.ShowConfirmDialogAsync(new ConfirmDialogRequest(
            Title: loc.FormatString("Str.Dialog.EndTree.Title", proc.Name),
            Body: loc.FormatString("Str.Dialog.EndTree.Body", proc.Name, proc.Pid, 0),
            ConfirmButtonText: loc.GetString("Str.Cmd.EndProcessTree", "End process tree"),
            IsDestructive: true));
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
        string label = LocalizationService.Instance.GetString("Str.Cmd.EfficiencyMode", "Efficiency mode");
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
        uint prevPid = _pendingSelectPid ?? SelectedRow?.Pid ?? 0;
        ulong prevStart = _pendingSelectPid.HasValue ? 0 : SelectedRow?.StartTimeNs ?? 0;

        var desired = new List<DetailRowViewModel>(snap.Processes.Count);
        foreach (ProcessInfo proc in snap.Processes)
        {
            if (hasSearch && !MatchesSearch(proc, _searchQuery))
            {
                continue;
            }

            string key = $"{proc.Pid}:{proc.StartTimeNs}";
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
            row.UserName = string.IsNullOrWhiteSpace(proc.User) ? MetricFormatter.UnavailableDash : proc.User;
            row.CpuText = proc.CpuPct.IsAvailable
                ? string.Format(CultureInfo.CurrentUICulture, "{0:F1}%", proc.CpuPct.Value)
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
            row.CommandLine = !string.IsNullOrWhiteSpace(proc.CommandLine)
                ? proc.CommandLine
                : proc.ExePath ?? string.Empty;
            row.IsSuspended = proc.Status == ProcessStatus.Suspended;
            row.IsEfficiencyMode = proc.EfficiencyMode.IsAvailable && proc.EfficiencyMode.Value;
            row.IsCritical = PlatformFormatter.IsCriticalProcess(proc);
            row.AppIcon = NativeIconProvider.TryGetIcon(proc.ExePath);

            row.SortCpu = proc.CpuPct.IsAvailable ? proc.CpuPct.Value : -1;
            row.SortMemory = proc.MemoryWorkingBytes.IsAvailable ? proc.MemoryWorkingBytes.Value : 0UL;
            row.SortThreads = proc.ThreadCount.IsAvailable ? proc.ThreadCount.Value : 0U;
            row.SortHandles = proc.HandleOrFdCount.IsAvailable ? proc.HandleOrFdCount.Value : 0U;
            desired.Add(row);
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
                "Priority" => StringComparer.CurrentCultureIgnoreCase.Compare(a.PriorityText, b.PriorityText),
                "Arch" => StringComparer.CurrentCultureIgnoreCase.Compare(a.ArchText, b.ArchText),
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
            DetailRowViewModel? restored = Rows.FirstOrDefault(r =>
                r.Pid == prevPid && (prevStart == 0 || r.StartTimeNs == prevStart));
            if (restored is not null)
            {
                SelectedRow = restored;
                _pendingSelectPid = null;
            }
        }

        CountText = hasSearch
            ? LocalizationService.Instance.FormatString("Str.App.ShowingCount", desired.Count, snap.Processes.Count)
            : string.Empty;
        IsEmptyState = Rows.Count == 0;
    }

    private void ReconcileCollection(List<DetailRowViewModel> desired)
    {
        int common = Math.Min(Rows.Count, desired.Count);
        for (int i = 0; i < common; i++)
        {
            if (!ReferenceEquals(Rows[i], desired[i]))
            {
                Rows[i] = desired[i];
            }
        }

        for (int i = common; i < desired.Count; i++)
        {
            Rows.Add(desired[i]);
        }

        while (Rows.Count > desired.Count)
        {
            Rows.RemoveAt(Rows.Count - 1);
        }
    }

    private static bool MatchesSearch(ProcessInfo p, string q)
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

        if (uint.TryParse(q, out uint pidQ) && p.Pid == pidQ)
        {
            return true;
        }

        return false;
    }
}
