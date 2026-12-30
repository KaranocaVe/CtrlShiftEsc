using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;
using CtrlShiftEsc.UI.Services;

namespace CtrlShiftEsc.UI.ViewModels;

public sealed partial class UserTreeRowViewModel : ObservableObject
{
    public UserTreeRowViewModel(string rowKey, bool isUserSession)
    {
        RowKey = rowKey;
        IsUserSession = isUserSession;
    }

    public string RowKey { get; }
    public bool IsUserSession { get; }
    public bool IsProcessRow => !IsUserSession;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAppIcon))]
    [NotifyPropertyChangedFor(nameof(ShowFallbackIcon))]
    private Bitmap? _appIcon;

    public bool HasAppIcon => AppIcon is not null;
    public bool ShowFallbackIcon => IsProcessRow && AppIcon is null;

    [ObservableProperty] private double _effectiveRowHeight = 28;
    [ObservableProperty] private int _depth;
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCountBadge))]
    private string _countBadge = string.Empty;

    public bool HasCountBadge => !string.IsNullOrEmpty(CountBadge);
    [ObservableProperty] private string _sessionIdText = string.Empty;
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private string _clientText = string.Empty;
    [ObservableProperty] private bool _isExpandable;
    [ObservableProperty] private bool _isExpanded;

    [ObservableProperty] private string _cpuText = string.Empty;
    [ObservableProperty] private string _memoryText = string.Empty;
    [ObservableProperty] private string _diskText = string.Empty;
    [ObservableProperty] private string _networkText = string.Empty;

    [ObservableProperty] private int _cpuHeatTier;
    [ObservableProperty] private int _memoryHeatTier;
    [ObservableProperty] private int _diskHeatTier;
    [ObservableProperty] private int _networkHeatTier;

    public bool HasCpuHeat => CpuHeatTier > 0;
    public bool HasMemoryHeat => MemoryHeatTier > 0;
    public bool HasDiskHeat => DiskHeatTier > 0;
    public bool HasNetworkHeat => NetworkHeatTier > 0;

    [ObservableProperty] private IBrush _cpuHeatBrush = Brushes.Transparent;
    [ObservableProperty] private IBrush _cpuForegroundBrush = Brushes.Transparent;
    [ObservableProperty] private IBrush _memoryHeatBrush = Brushes.Transparent;
    [ObservableProperty] private IBrush _memoryForegroundBrush = Brushes.Transparent;
    [ObservableProperty] private IBrush _diskHeatBrush = Brushes.Transparent;
    [ObservableProperty] private IBrush _diskForegroundBrush = Brushes.Transparent;
    [ObservableProperty] private IBrush _networkHeatBrush = Brushes.Transparent;
    [ObservableProperty] private IBrush _networkForegroundBrush = Brushes.Transparent;

    public string? IconExePath { get; set; }
    public UserSessionInfo? RawUser { get; set; }
    public ProcessInfo? RawProcess { get; set; }
}

public sealed partial class UsersViewModel : ObservableObject, ITreeScrollAnchorSource
{
    private readonly IUiInteractionHost _host;
    private readonly Dictionary<string, UserTreeRowViewModel> _cache = new(StringComparer.Ordinal);
    private readonly HashSet<string> _expandedUserKeys = new(StringComparer.Ordinal);
    private SystemSnapshot? _lastSnapshot;
    private string _searchQuery = string.Empty;
    private bool _suppressScrollAnchor;
    private UserTreeRowViewModel? _pendingAnchorRow;

    private int _rowMetricsVersion;

    public event Action<object?>? BeforeRowsReconciled;
    public event Action<object?>? AfterRowsReconciled;

    public bool ShouldAnchorBackgroundTick => !_suppressScrollAnchor && SortColumn is "User" or "SessionId" or "Status";

    public int RowMetricsVersion => _rowMetricsVersion;

    public double GetRowHeight(object row) =>
        row is UserTreeRowViewModel r ? r.EffectiveRowHeight : 28.0;

    public void UpdateDensityHeights(double userRowHeight, double childRowHeight)
    {
        foreach (UserTreeRowViewModel row in _cache.Values)
        {
            row.EffectiveRowHeight = row.Depth >= 1 ? childRowHeight : userRowHeight;
        }

        _rowMetricsVersion++;
        OnPropertyChanged(nameof(RowMetricsVersion));
    }

    public UsersViewModel(IUiInteractionHost host)
    {
        _host = host;
    }

    public ObservableCollection<UserTreeRowViewModel> Rows { get; } = new BulkObservableCollection<UserTreeRowViewModel>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyPropertyChangedFor(nameof(CanDisconnect))]
    [NotifyPropertyChangedFor(nameof(DisconnectTooltip))]
    [NotifyPropertyChangedFor(nameof(CanExpandSelected))]
    [NotifyPropertyChangedFor(nameof(CanCollapseSelected))]
    [NotifyPropertyChangedFor(nameof(CanEndSelectedProcess))]
    [NotifyPropertyChangedFor(nameof(CanOpenFileLocation))]
    [NotifyPropertyChangedFor(nameof(CanSearchOnline))]
    private UserTreeRowViewModel? _selectedRow;

    [ObservableProperty] private string _totalCpuSummary = "0%";
    [ObservableProperty] private string _totalMemorySummary = "0%";
    [ObservableProperty] private string _totalDiskSummary = "0%";
    [ObservableProperty] private string _totalNetworkSummary = "0%";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmptySearchResult))]
    [NotifyPropertyChangedFor(nameof(IsEmptyNoData))]
    private bool _isEmptyState;

    public bool IsEmptySearchResult => IsEmptyState && !string.IsNullOrWhiteSpace(_searchQuery);
    public bool IsEmptyNoData => IsEmptyState && string.IsNullOrWhiteSpace(_searchQuery);

    [ObservableProperty] private string _sortColumn = "User";
    [ObservableProperty] private bool _sortDescending;

    public bool IsSortedByUser => SortColumn == "User";
    public bool IsSortedBySessionId => SortColumn == "SessionId";
    public bool IsSortedByStatus => SortColumn == "Status";
    public bool IsSortedByCpu => SortColumn == "Cpu";
    public bool IsSortedByMemory => SortColumn == "Memory";
    public bool IsSortedByDisk => SortColumn == "Disk";
    public bool IsSortedByNetwork => SortColumn == "Network";

    public bool CanDisconnect => false;

    public string DisconnectTooltip =>
        LocalizationService.Instance.GetString(
            "Str.Availability.Unsupported.Tooltip",
            "Session disconnect is not supported in this build.");

    public bool HasSelection => SelectedRow is not null;
    public bool CanExpandSelected => SelectedRow is { IsExpandable: true, IsExpanded: false };
    public bool CanCollapseSelected => SelectedRow is { IsExpandable: true, IsExpanded: true };
    public bool CanEndSelectedProcess => SelectedRow is { IsProcessRow: true, RawProcess: not null };
    public bool CanOpenFileLocation => SelectedRow is { IsProcessRow: true, RawProcess.ExePath.Length: > 0 };
    public bool CanSearchOnline => SelectedRow is { IsProcessRow: true, RawProcess: not null };

    public void OpenRunNewTask() => _host.OpenRunNewTaskDialog();

    public void SetSearchQuery(string query)
    {
        string normalized = query.Trim();
        if (string.Equals(_searchQuery, normalized, StringComparison.Ordinal))
        {
            return;
        }

        _searchQuery = normalized;
        RebuildRowsWithoutScrollAnchor();
        OnPropertyChanged(nameof(IsEmptySearchResult));
        OnPropertyChanged(nameof(IsEmptyNoData));
    }

    public void UpdateSnapshot(SystemSnapshot snapshot)
    {
        _lastSnapshot = snapshot;

        TotalCpuSummary = snapshot.Cpu.TotalUsagePct.IsAvailable
            ? string.Format(CultureInfo.CurrentUICulture, "{0:F0}%", Math.Clamp(snapshot.Cpu.TotalUsagePct.Value, 0, 100))
            : MetricFormatter.UnavailableDash;

        double memPct = snapshot.Memory.TotalBytes > 0
            ? (snapshot.Memory.UsedBytes * 100.0) / snapshot.Memory.TotalBytes
            : 0;
        TotalMemorySummary = string.Format(CultureInfo.CurrentUICulture, "{0:F0}%", Math.Clamp(memPct, 0, 100));

        double maxDisk = snapshot.Disks.Where(d => d.ActiveTimePct.IsAvailable).Select(d => d.ActiveTimePct.Value).DefaultIfEmpty(0).Max();
        TotalDiskSummary = string.Format(CultureInfo.CurrentUICulture, "{0:F0}%", Math.Clamp(maxDisk, 0, 100));

        double netPct = ProcessMetricsFormatter.ComputeSystemNetworkPercent(snapshot.Networks);
        TotalNetworkSummary = string.Format(CultureInfo.CurrentUICulture, "{0:F0}%", Math.Clamp(netPct, 0, 100));

        RebuildRows();
    }

    public void RefreshVisualThemeOrLocalization() => RebuildRows();

    public void RefreshIcons(IReadOnlySet<string>? updatedPaths = null)
    {
        foreach (UserTreeRowViewModel row in _cache.Values)
        {
            if (row.IsProcessRow && !string.IsNullOrEmpty(row.IconExePath))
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
            SortDescending = column != "User" && column != "Status";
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
    private void ToggleExpand(UserTreeRowViewModel? row)
    {
        if (row is null || !row.IsExpandable)
        {
            return;
        }

        if (!_expandedUserKeys.Remove(row.RowKey))
        {
            _expandedUserKeys.Add(row.RowKey);
        }

        _pendingAnchorRow = row;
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
    private void ExpandSelected()
    {
        if (CanExpandSelected && SelectedRow is not null)
        {
            ToggleExpand(SelectedRow);
        }
    }

    [RelayCommand]
    private void CollapseSelected()
    {
        if (CanCollapseSelected && SelectedRow is not null)
        {
            ToggleExpand(SelectedRow);
        }
    }

    [RelayCommand]
    private async Task CopySelectedNameAsync()
    {
        if (SelectedRow is { } row && !string.IsNullOrWhiteSpace(row.Name))
        {
            await _host.CopyToClipboardAsync(row.Name, $"Copied \"{row.Name}\" to clipboard.");
        }
    }

    [RelayCommand]
    private async Task EndSelectedProcessAsync()
    {
        if (SelectedRow?.RawProcess is not { } proc)
        {
            return;
        }

        var loc = LocalizationService.Instance;
        if (PlatformFormatter.IsCriticalProcess(proc) && _host.Settings.Current.ConfirmEndCriticalProcess)
        {
            ConfirmDialogResult res = await _host.ShowConfirmDialogAsync(new ConfirmDialogRequest(
                Title: loc.FormatString("Str.Dialog.EndCritical.Title", proc.DisplayName),
                Body: loc.FormatString("Str.Dialog.EndCritical.Body", proc.DisplayName, proc.Pid),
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
            _host.ShowNotification("success", loc.GetString("Str.Cmd.EndTask", "End task"), $"Sent termination signal to {proc.DisplayName} (PID {proc.Pid}).");
            await _host.RequestImmediateRefreshAsync();
        }
        catch (Exception ex)
        {
            _host.ShowNotification("error", loc.GetString("Str.Cmd.EndTask", "End task"), ex.Message);
        }
    }

    [RelayCommand]
    private void DisconnectSession()
    {
        if (!CanDisconnect)
        {
            _host.ShowNotification("info", LocalizationService.Instance.GetString("Str.Cmd.Disconnect", "Disconnect"), DisconnectTooltip);
            return;
        }

        _host.ShowNotification("info", LocalizationService.Instance.GetString("Str.Cmd.Disconnect", "Disconnect"), "Session disconnect requires OS session manager privileges.");
    }

    [RelayCommand]
    private void ManageUserAccounts()
    {
        (bool ok, string msg) = ShellLauncher.OpenManageUserAccounts();
        if (!ok)
        {
            _host.ShowNotification("warning", LocalizationService.Instance.GetString("Str.Cmd.ManageUserAccounts", "Manage user accounts"), msg);
        }
        else
        {
            _host.NotifyMinimizeOnUse();
        }
    }

    [RelayCommand]
    private void OpenFileLocation()
    {
        string? exe = SelectedRow?.RawProcess?.ExePath;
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
    private void SearchOnline()
    {
        if (SelectedRow is { IsProcessRow: true } row && !string.IsNullOrWhiteSpace(row.Name))
        {
            ShellLauncher.SearchOnline(row.Name);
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
        bool fullName = _host.Settings.Current.ShowFullAccountName;
        HeatmapPaletteOption palette = _host.Settings.Current.HeatmapPalette;
        bool isDark = _host.IsDarkTheme;
        bool compact = _host.Settings.Current.Density == RowDensityOption.Compact;
        double userRowHeight = compact ? 22 : 28;
        double childRowHeight = userRowHeight;
        ulong totalRam = Math.Max(1UL, snap.Memory.TotalBytes);

        string? prevKey = SelectedRow?.RowKey;
        var desired = new List<UserTreeRowViewModel>(snap.Users.Count * 4);
        var sortedUsers = snap.Users.ToList();
        SortUserList(sortedUsers);

        // Single-pass O(P) user bucketing instead of O(U * P) LINQ scans per user.
        var procsByUserIdx = new List<ProcessInfo>[sortedUsers.Count];
        for (int u = 0; u < sortedUsers.Count; u++)
        {
            procsByUserIdx[u] = [];
        }

        for (int pi = 0; pi < snap.Processes.Count; pi++)
        {
            ProcessInfo proc = snap.Processes[pi];
            for (int u = 0; u < sortedUsers.Count; u++)
            {
                if (MatchesUser(proc, sortedUsers[u]))
                {
                    procsByUserIdx[u].Add(proc);
                    break;
                }
            }
        }

        for (int u = 0; u < sortedUsers.Count; u++)
        {
            UserSessionInfo user = sortedUsers[u];
            List<ProcessInfo> userProcs = procsByUserIdx[u];

            string userKey = $"user:{user.SessionId}:{user.Username}";
            bool isExpanded = hasSearch || _expandedUserKeys.Contains(userKey);

            List<ProcessInfo> filteredProcs;
            if (hasSearch)
            {
                filteredProcs = new List<ProcessInfo>(userProcs.Count);
                bool userNameMatches = user.Username.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase);
                for (int i = 0; i < userProcs.Count; i++)
                {
                    ProcessInfo p = userProcs[i];
                    if (userNameMatches ||
                        p.DisplayName.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ||
                        p.Name.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase))
                    {
                        filteredProcs.Add(p);
                    }
                }

                if (!userNameMatches && filteredProcs.Count == 0)
                {
                    continue;
                }
            }
            else
            {
                filteredProcs = userProcs;
            }

            // Skip sorting child processes when the user session node is collapsed.
            if (isExpanded && filteredProcs.Count > 1)
            {
                SortProcessList(filteredProcs);
            }

            UserTreeRowViewModel uRow = GetOrCreate(userKey, isUserSession: true);
            uRow.Depth = 0;
            uRow.EffectiveRowHeight = userRowHeight;
            uRow.IconExePath = null;
            uRow.AppIcon = null;
            uRow.RawUser = user;
            uRow.RawProcess = null;
            uRow.Name = fullName && !string.IsNullOrWhiteSpace(user.DomainOrHost)
                ? $"{user.DomainOrHost}\\{user.Username}"
                : user.Username;
            uRow.CountBadge = $"({(user.ProcessCount > 0 ? user.ProcessCount : userProcs.Count)})";
            uRow.SessionIdText = string.IsNullOrWhiteSpace(user.SessionId) ? MetricFormatter.UnavailableDash : user.SessionId;
            uRow.StatusText = LocalizeSessionStatus(user.Status);
            uRow.ClientText = string.IsNullOrWhiteSpace(user.TtyOrStation) ? MetricFormatter.UnavailableDash : user.TtyOrStation;
            uRow.IsExpandable = filteredProcs.Count > 0;
            uRow.IsExpanded = isExpanded;

            bool defaultZeroWindowsNetwork = snap.Host.Platform == PlatformId.Windows && snap.Networks.Count > 0;
            MetricValue<double> userNet = user.NetworkBytesPerSec.IsAvailable
                ? user.NetworkBytesPerSec
                : defaultZeroWindowsNetwork
                    ? MetricValue<double>.Available(0.0)
                    : user.NetworkBytesPerSec;

            ApplyMetrics(
                uRow,
                user.CpuPct,
                user.MemoryBytes,
                user.DiskBytesPerSec,
                userNet,
                totalRam,
                palette,
                isDark);

            desired.Add(uRow);

            if (isExpanded)
            {
                foreach (ProcessInfo proc in filteredProcs)
                {
                    string pKey = $"{userKey}:proc:{proc.Pid}:{proc.StartTimeNs}";
                    UserTreeRowViewModel pRow = GetOrCreate(pKey, isUserSession: false);
                    pRow.Depth = 1;
                    pRow.EffectiveRowHeight = childRowHeight;
                    pRow.IconExePath = proc.ExePath;
                    pRow.AppIcon = NativeIconProvider.TryGetIcon(proc.ExePath);
                    pRow.RawUser = user;
                    pRow.RawProcess = proc;
                    pRow.Name = string.IsNullOrWhiteSpace(proc.DisplayName) ? proc.Name : proc.DisplayName;
                    pRow.CountBadge = string.Empty;
                    pRow.SessionIdText = proc.Pid.ToString(CultureInfo.CurrentUICulture);
                    pRow.StatusText = PlatformFormatter.FormatProcessStatus(proc.Status);
                    pRow.ClientText = string.Empty;
                    pRow.IsExpandable = false;
                    pRow.IsExpanded = false;

                    MetricValue<double> disk = (proc.DiskReadBytesPerSec.IsAvailable || proc.DiskWriteBytesPerSec.IsAvailable)
                        ? MetricValue<double>.Available(
                            (proc.DiskReadBytesPerSec.IsAvailable ? proc.DiskReadBytesPerSec.Value : 0) +
                            (proc.DiskWriteBytesPerSec.IsAvailable ? proc.DiskWriteBytesPerSec.Value : 0))
                        : MetricValue<double>.Unavailable(proc.DiskReadBytesPerSec.Availability);

                    MetricValue<double> net = (proc.NetRxBytesPerSec.IsAvailable || proc.NetTxBytesPerSec.IsAvailable)
                        ? MetricValue<double>.Available(
                            (proc.NetRxBytesPerSec.IsAvailable ? proc.NetRxBytesPerSec.Value : 0) +
                            (proc.NetTxBytesPerSec.IsAvailable ? proc.NetTxBytesPerSec.Value : 0))
                        : defaultZeroWindowsNetwork
                            ? MetricValue<double>.Available(0.0)
                            : MetricValue<double>.Unavailable(proc.NetRxBytesPerSec.Availability);

                    ApplyMetrics(pRow, proc.CpuPct, proc.MemoryWorkingBytes, disk, net, totalRam, palette, isDark);
                    desired.Add(pRow);
                }
            }
        }

        ReconcileCollection(desired);

        if (prevKey is not null)
        {
            UserTreeRowViewModel? restored = Rows.FirstOrDefault(r => string.Equals(r.RowKey, prevKey, StringComparison.Ordinal));
            if (!ReferenceEquals(SelectedRow, restored))
            {
                SelectedRow = restored;
            }
        }

        IsEmptyState = Rows.Count == 0;
        OnPropertyChanged(nameof(IsEmptySearchResult));
        OnPropertyChanged(nameof(IsEmptyNoData));
        OnPropertyChanged(nameof(CanExpandSelected));
        OnPropertyChanged(nameof(CanCollapseSelected));
    }

    private void ReconcileCollection(List<UserTreeRowViewModel> desired)
    {
        bool alreadyIdentical = Rows.Count == desired.Count;
        if (alreadyIdentical)
        {
            for (int i = 0; i < desired.Count; i++)
            {
                if (!ReferenceEquals(Rows[i], desired[i]))
                {
                    alreadyIdentical = false;
                    break;
                }
            }
        }

        if (!alreadyIdentical)
        {
            BeforeRowsReconciled?.Invoke(_pendingAnchorRow);
            try
            {
                CollectionReconciler.Reconcile(Rows, desired, _suppressScrollAnchor ? null : SelectedRow);
            }
            finally
            {
                AfterRowsReconciled?.Invoke(_pendingAnchorRow);
            }
        }

        if (_cache.Count > Math.Max(512, desired.Count * 3))
        {
            var desiredSet = new HashSet<string>(desired.Count, StringComparer.Ordinal);
            foreach (UserTreeRowViewModel r in desired)
            {
                desiredSet.Add(r.RowKey);
            }

            foreach (string key in _cache.Keys.ToList())
            {
                if (!desiredSet.Contains(key) && !_expandedUserKeys.Contains(key))
                {
                    _cache.Remove(key);
                }
            }
        }
    }

    private void SortUserList(List<UserSessionInfo> users)
    {
        users.Sort((a, b) =>
        {
            int cmp = SortColumn switch
            {
                "User" => StringComparer.CurrentCultureIgnoreCase.Compare(a.Username, b.Username),
                "SessionId" => StringComparer.CurrentCultureIgnoreCase.Compare(a.SessionId, b.SessionId),
                "Status" => StringComparer.CurrentCultureIgnoreCase.Compare(
                    LocalizeSessionStatus(a.Status),
                    LocalizeSessionStatus(b.Status)),
                "Memory" => (a.MemoryBytes.IsAvailable ? (double)a.MemoryBytes.Value : -1)
                    .CompareTo(b.MemoryBytes.IsAvailable ? (double)b.MemoryBytes.Value : -1),
                "Disk" => (a.DiskBytesPerSec.IsAvailable ? a.DiskBytesPerSec.Value : -1)
                    .CompareTo(b.DiskBytesPerSec.IsAvailable ? b.DiskBytesPerSec.Value : -1),
                "Network" => (a.NetworkBytesPerSec.IsAvailable ? a.NetworkBytesPerSec.Value : -1)
                    .CompareTo(b.NetworkBytesPerSec.IsAvailable ? b.NetworkBytesPerSec.Value : -1),
                _ => (a.CpuPct.IsAvailable ? a.CpuPct.Value : -1)
                    .CompareTo(b.CpuPct.IsAvailable ? b.CpuPct.Value : -1),
            };

            if (cmp == 0)
            {
                return StringComparer.CurrentCultureIgnoreCase.Compare(a.Username, b.Username);
            }

            return SortDescending ? -cmp : cmp;
        });
    }

    private void SortProcessList(List<ProcessInfo> procs)
    {
        procs.Sort((a, b) =>
        {
            int cmp = SortColumn switch
            {
                "User" => StringComparer.CurrentCultureIgnoreCase.Compare(
                    string.IsNullOrWhiteSpace(a.DisplayName) ? a.Name : a.DisplayName,
                    string.IsNullOrWhiteSpace(b.DisplayName) ? b.Name : b.DisplayName),
                "SessionId" => a.Pid.CompareTo(b.Pid),
                "Status" => a.Status.CompareTo(b.Status),
                "Memory" => (a.MemoryWorkingBytes.IsAvailable ? (double)a.MemoryWorkingBytes.Value : -1)
                    .CompareTo(b.MemoryWorkingBytes.IsAvailable ? (double)b.MemoryWorkingBytes.Value : -1),
                "Disk" => ProcessMetricsFormatter.GetTotalDisk(a).CompareTo(ProcessMetricsFormatter.GetTotalDisk(b)),
                "Network" => ProcessMetricsFormatter.GetTotalNet(a).CompareTo(ProcessMetricsFormatter.GetTotalNet(b)),
                _ => (a.CpuPct.IsAvailable ? a.CpuPct.Value : -1)
                    .CompareTo(b.CpuPct.IsAvailable ? b.CpuPct.Value : -1),
            };

            if (cmp == 0)
            {
                cmp = (a.MemoryWorkingBytes.IsAvailable ? a.MemoryWorkingBytes.Value : 0UL)
                    .CompareTo(b.MemoryWorkingBytes.IsAvailable ? b.MemoryWorkingBytes.Value : 0UL);
                if (cmp != 0)
                {
                    return -cmp;
                }

                return StringComparer.CurrentCultureIgnoreCase.Compare(a.DisplayName, b.DisplayName);
            }

            return SortDescending ? -cmp : cmp;
        });
    }

    private UserTreeRowViewModel GetOrCreate(string key, bool isUserSession)
    {
        if (!_cache.TryGetValue(key, out UserTreeRowViewModel? existing))
        {
            existing = new UserTreeRowViewModel(key, isUserSession);
            _cache[key] = existing;
        }

        return existing;
    }

    private static bool MatchesUser(ProcessInfo proc, UserSessionInfo user)
    {
        if (proc.Uid.HasValue && user.Uid.HasValue)
        {
            return proc.Uid.Value == user.Uid.Value;
        }

        // Exclude Windows system/DWM/UMFD accounts even if they run inside an interactive WTS SessionId.
        if (!string.IsNullOrWhiteSpace(proc.User))
        {
            string bare = StripDomainPrefix(proc.User);
            if (bare.Equals("SYSTEM", StringComparison.OrdinalIgnoreCase) ||
                bare.Equals("LOCAL SERVICE", StringComparison.OrdinalIgnoreCase) ||
                bare.Equals("NETWORK SERVICE", StringComparison.OrdinalIgnoreCase) ||
                bare.StartsWith("DWM-", StringComparison.OrdinalIgnoreCase) ||
                bare.StartsWith("UMFD-", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        // On Windows, WTS SessionId disambiguates multi-session users accurately even when usernames have DOMAIN\ prefixes.
        if (!string.IsNullOrWhiteSpace(proc.SessionId) && !string.IsNullOrWhiteSpace(user.SessionId))
        {
            return string.Equals(proc.SessionId.Trim(), user.SessionId.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        if (!string.IsNullOrWhiteSpace(proc.User) && !string.IsNullOrWhiteSpace(user.Username))
        {
            string bareProcUser = StripDomainPrefix(proc.User);
            string bareSessionUser = StripDomainPrefix(user.Username);
            return string.Equals(bareProcUser, bareSessionUser, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static string StripDomainPrefix(string account)
    {
        string trimmed = account.Trim();
        int sep = trimmed.LastIndexOf('\\');
        return sep >= 0 && sep + 1 < trimmed.Length ? trimmed[(sep + 1)..] : trimmed;
    }

    private static string LocalizeSessionStatus(string? rawStatus)
    {
        if (string.IsNullOrWhiteSpace(rawStatus) ||
            rawStatus.Equals("Active", StringComparison.OrdinalIgnoreCase) ||
            rawStatus.Equals("Connected", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        if (rawStatus.Equals("Disconnected", StringComparison.OrdinalIgnoreCase))
        {
            return LocalizationService.Instance.GetString("Str.Status.Disconnected", "Disconnected");
        }

        return rawStatus;
    }

    private static void ApplyMetrics(
        UserTreeRowViewModel row,
        MetricValue<double> cpu,
        MetricValue<ulong> mem,
        MetricValue<double> disk,
        MetricValue<double> net,
        ulong totalRam,
        HeatmapPaletteOption palette,
        bool isDark)
    {
        row.CpuText = cpu.IsAvailable ? ProcessMetricsFormatter.FormatZeroAwarePercent(cpu.Value) : MetricFormatter.UnavailableDash;
        int cpuTier = cpu.IsAvailable ? HeatmapHelper.ComputeCpuOrGpuTier(cpu.Value) : 0;
        row.CpuHeatTier = cpuTier;
        row.CpuHeatBrush = HeatmapHelper.GetDataCellBackgroundBrush(cpuTier, palette, isDark, cpu.IsAvailable);
        row.CpuForegroundBrush = HeatmapHelper.GetDataCellForegroundBrush(cpuTier, palette, isDark, !cpu.IsAvailable);

        row.MemoryText = mem.IsAvailable
            ? ProcessMetricsFormatter.FormatMemoryMb(mem.Value)
            : MetricFormatter.UnavailableDash;
        double memPct = mem.IsAvailable ? (mem.Value * 100.0) / totalRam : 0;
        int memTier = mem.IsAvailable ? HeatmapHelper.ComputeMemoryTier(memPct) : 0;
        row.MemoryHeatTier = memTier;
        row.MemoryHeatBrush = HeatmapHelper.GetDataCellBackgroundBrush(memTier, palette, isDark, mem.IsAvailable);
        row.MemoryForegroundBrush = HeatmapHelper.GetDataCellForegroundBrush(memTier, palette, isDark, !mem.IsAvailable);

        row.DiskText = disk.IsAvailable ? ProcessMetricsFormatter.FormatDiskMbPerSec(disk.Value) : MetricFormatter.UnavailableDash;
        int diskTier = disk.IsAvailable ? HeatmapHelper.ComputeDiskTier(disk.Value) : 0;
        row.DiskHeatTier = diskTier;
        row.DiskHeatBrush = HeatmapHelper.GetDataCellBackgroundBrush(diskTier, palette, isDark, disk.IsAvailable);
        row.DiskForegroundBrush = HeatmapHelper.GetDataCellForegroundBrush(diskTier, palette, isDark, !disk.IsAvailable);

        row.NetworkText = net.IsAvailable ? ProcessMetricsFormatter.FormatNetMbps(net.Value) : MetricFormatter.UnavailableDash;
        int netTier = net.IsAvailable ? HeatmapHelper.ComputeNetworkTier(net.Value) : 0;
        row.NetworkHeatTier = netTier;
        row.NetworkHeatBrush = HeatmapHelper.GetDataCellBackgroundBrush(netTier, palette, isDark, net.IsAvailable);
        row.NetworkForegroundBrush = HeatmapHelper.GetDataCellForegroundBrush(netTier, palette, isDark, !net.IsAvailable);
    }

    private void NotifySortProperties()
    {
        OnPropertyChanged(nameof(IsSortedByUser));
        OnPropertyChanged(nameof(IsSortedBySessionId));
        OnPropertyChanged(nameof(IsSortedByStatus));
        OnPropertyChanged(nameof(IsSortedByCpu));
        OnPropertyChanged(nameof(IsSortedByMemory));
        OnPropertyChanged(nameof(IsSortedByDisk));
        OnPropertyChanged(nameof(IsSortedByNetwork));
    }
}
