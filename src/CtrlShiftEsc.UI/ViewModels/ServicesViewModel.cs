using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;
using CtrlShiftEsc.UI.Services;

namespace CtrlShiftEsc.UI.ViewModels;

public sealed partial class ServiceRowViewModel : ObservableObject
{
    public ServiceRowViewModel(string key)
    {
        Key = key;
    }

    public string Key { get; }

    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _displayName = string.Empty;
    [ObservableProperty] private string _pidText = string.Empty;
    [ObservableProperty] private uint? _pid;
    [ObservableProperty] private string _description = string.Empty;
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private string _rawStatus = string.Empty;
    [ObservableProperty] private string _startupType = string.Empty;
    [ObservableProperty] private string _domain = string.Empty;
    [ObservableProperty] private string _groupText = string.Empty;
    [ObservableProperty] private bool _isReadOnly;
    [ObservableProperty] private bool _canStart;
    [ObservableProperty] private bool _canStop;
    [ObservableProperty] private bool _canRestart;
    [ObservableProperty] private string? _readOnlyTooltip;
    [ObservableProperty] private string? _nameTooltip;
    [ObservableProperty] private string? _descriptionTooltip;
    [ObservableProperty] private string? _groupTooltip;

    public ServiceInfo? Raw { get; set; }
    public int SortStatusRank { get; set; }
}

public sealed partial class ServicesViewModel : ObservableObject, ITreeScrollAnchorSource
{
    private readonly IUiInteractionHost _host;
    private readonly Dictionary<string, ServiceRowViewModel> _cache = new(StringComparer.Ordinal);
    private SystemSnapshot? _lastSnapshot;
    private string _searchQuery = string.Empty;
    private uint? _filterPid;
    private bool _suppressScrollAnchor;

    public event Action<object?>? BeforeRowsReconciled;
    public event Action<object?>? AfterRowsReconciled;

    public bool ShouldAnchorBackgroundTick => !_suppressScrollAnchor;

    public double GetRowHeight(object row) =>
        _host.Settings.Current.Density == RowDensityOption.Compact ? 18.0 : 19.5;

    public ServicesViewModel(IUiInteractionHost host)
    {
        _host = host;
        UpdatePlatformHeaders();
    }

    public ObservableCollection<ServiceRowViewModel> Rows { get; } = new BulkObservableCollection<ServiceRowViewModel>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyPropertyChangedFor(nameof(CanStartSelected))]
    [NotifyPropertyChangedFor(nameof(CanStopSelected))]
    [NotifyPropertyChangedFor(nameof(CanRestartSelected))]
    [NotifyPropertyChangedFor(nameof(CanGoToDetails))]
    [NotifyPropertyChangedFor(nameof(SelectedActionTooltip))]
    private ServiceRowViewModel? _selectedRow;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsScopeAll))]
    [NotifyPropertyChangedFor(nameof(IsScopeSystem))]
    [NotifyPropertyChangedFor(nameof(IsScopeUser))]
    private string _selectedScope = "all";

    [ObservableProperty] private string _nameColumnHeader = "Name";
    [ObservableProperty] private string _groupColumnHeader = "Group";
    [ObservableProperty] private string _sortColumn = "Name";
    [ObservableProperty] private bool _sortDescending;
    [ObservableProperty] private string _countText = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmptySearchResult))]
    [NotifyPropertyChangedFor(nameof(IsEmptyNoData))]
    private bool _isEmptyState;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmptySearchResult))]
    [NotifyPropertyChangedFor(nameof(IsEmptyNoData))]
    private bool _hasPidFilter;
    [ObservableProperty] private string _activePidFilterText = string.Empty;

    public bool IsEmptySearchResult => IsEmptyState && (!string.IsNullOrWhiteSpace(_searchQuery) || HasPidFilter);
    public bool IsEmptyNoData => IsEmptyState && string.IsNullOrWhiteSpace(_searchQuery) && !HasPidFilter;

    [ObservableProperty]
    private double _rowHeight = 19.5;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FixedColumnsWidth))]
    private double _nameColWidth = OperatingSystem.IsWindows() ? 180 : 260;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FixedColumnsWidth))]
    private double _pidColWidth = 50;

    [ObservableProperty]
    private double _descriptionColWidth = 260;

    private double _statusColWidth = OperatingSystem.IsWindows() ? 100 : 124;

    private double _groupColWidth = OperatingSystem.IsWindows() ? 101 : 128;

    public double StatusColWidth
    {
        get => _statusColWidth;
        set
        {
            if (SetProperty(ref _statusColWidth, value))
            {
                OnPropertyChanged(nameof(FixedColumnsWidth));
            }
        }
    }

    public double GroupColWidth
    {
        get => _groupColWidth;
        set
        {
            if (SetProperty(ref _groupColWidth, value))
            {
                OnPropertyChanged(nameof(FixedColumnsWidth));
            }
        }
    }

    public double FixedColumnsWidth => NameColWidth + PidColWidth + StatusColWidth + GroupColWidth;

    public void UpdateDescriptionColumnForViewport(double viewportWidth)
    {
        if (!double.IsFinite(viewportWidth) || viewportWidth <= 0)
        {
            return;
        }

        double target = Math.Max(180.0, Math.Floor(viewportWidth) - FixedColumnsWidth);
        if (Math.Abs(DescriptionColWidth - target) > 0.25)
        {
            DescriptionColWidth = target;
        }
    }

    public bool IsSortedByName => SortColumn == "Name";
    public bool IsSortedByPid => SortColumn == "Pid";
    public bool IsSortedByDescription => SortColumn == "Description";
    public bool IsSortedByStatus => SortColumn == "Status";
    public bool IsSortedByGroup => SortColumn == "Group";

    public bool ShowScopeFilter => _host.Capabilities.ServicesBackend != ServicesBackendKind.WindowsScm;
    public bool ShowOpenServicesButton => _host.Capabilities.ServicesBackend == ServicesBackendKind.WindowsScm;
    public bool HasSelection => SelectedRow?.Raw is not null;
    public bool IsScopeAll => SelectedScope == "all";
    public bool IsScopeSystem => SelectedScope == "system";
    public bool IsScopeUser => SelectedScope == "user";

    public bool CanStartSelected => SelectedRow is { IsReadOnly: false, CanStart: true };
    public bool CanStopSelected => SelectedRow is { IsReadOnly: false, CanStop: true };
    public bool CanRestartSelected => SelectedRow is { IsReadOnly: false, CanRestart: true };
    public bool CanGoToDetails => SelectedRow?.Pid is uint p && p > 0;
    public string? SelectedActionTooltip => SelectedRow?.ReadOnlyTooltip;

    public void UpdatePlatformHeaders()
    {
        var loc = LocalizationService.Instance;
        switch (_host.Capabilities.ServicesBackend)
        {
            case ServicesBackendKind.MacOsLaunchd:
                NameColumnHeader = loc.GetString("Str.Col.Label", "Label");
                GroupColumnHeader = loc.GetString("Str.Col.Domain", "Domain");
                break;
            case ServicesBackendKind.LinuxSystemd:
                NameColumnHeader = loc.GetString("Str.Col.Unit", "Unit");
                GroupColumnHeader = loc.GetString("Str.Col.Scope", "Scope");
                break;
            default:
                NameColumnHeader = loc.GetString("Str.Col.Name", "Name");
                GroupColumnHeader = loc.GetString("Str.Col.Group", "Group");
                break;
        }

        OnPropertyChanged(nameof(ShowScopeFilter));
        OnPropertyChanged(nameof(ShowOpenServicesButton));
    }

    public void SetSearchQuery(string query)
    {
        string normalized = query.Trim();
        bool clearedPid = _filterPid.HasValue;
        _filterPid = null;
        UpdatePidFilterState();
        if (!clearedPid && string.Equals(_searchQuery, normalized, StringComparison.Ordinal))
        {
            return;
        }

        _searchQuery = normalized;
        RebuildRowsWithoutScrollAnchor();
        OnPropertyChanged(nameof(IsEmptySearchResult));
        OnPropertyChanged(nameof(IsEmptyNoData));
    }

    public void FilterByPid(uint pid)
    {
        _filterPid = pid;
        SelectedScope = "all";
        UpdatePidFilterState();
        RebuildRowsWithoutScrollAnchor();
    }

    [RelayCommand]
    private void ClearPidFilter()
    {
        if (_filterPid.HasValue)
        {
            _filterPid = null;
            UpdatePidFilterState();
            RebuildRowsWithoutScrollAnchor();
        }
    }

    public void ResetViewState()
    {
        NameColWidth = OperatingSystem.IsWindows() ? 180 : 260;
        PidColWidth = 50;
        StatusColWidth = OperatingSystem.IsWindows() ? 100 : 124;
        GroupColWidth = OperatingSystem.IsWindows() ? 101 : 128;
        _filterPid = null;
        UpdatePidFilterState();
        RebuildRows();
    }

    private void UpdatePidFilterState()
    {
        HasPidFilter = _filterPid.HasValue;
        ActivePidFilterText = _filterPid.HasValue ? $"PID: {_filterPid.Value}" : string.Empty;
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

    public Action<double>? BeginColumnResize(string key)
    {
        switch (key)
        {
            case "Name":
                {
                    double start = NameColWidth;
                    return d => { if (double.IsFinite(d)) NameColWidth = Math.Clamp(start + d, 100, 540); };
                }
            case "Pid":
                {
                    double start = PidColWidth;
                    return d => { if (double.IsFinite(d)) PidColWidth = Math.Clamp(start + d, 44, 160); };
                }
            case "Description":
                {
                    double start = StatusColWidth;
                    return d => { if (double.IsFinite(d)) StatusColWidth = Math.Clamp(start - d, 64, 220); };
                }
            case "Group":
                {
                    double start = GroupColWidth;
                    return d => { if (double.IsFinite(d)) GroupColWidth = Math.Clamp(start + d, 80, 320); };
                }
            case "Status":
                {
                    double startStatus = StatusColWidth;
                    double startGroup = GroupColWidth;
                    return d =>
                    {
                        if (!double.IsFinite(d))
                        {
                            return;
                        }

                        const double minStatus = 64;
                        const double maxStatus = 220;
                        const double minGroup = 80;
                        const double maxGroup = 320;
                        double actualDelta = Math.Clamp(
                            d,
                            Math.Max(minStatus - startStatus, startGroup - maxGroup),
                            Math.Min(maxStatus - startStatus, startGroup - minGroup));
                        double nextStatus = startStatus + actualDelta;
                        double nextGroup = startGroup - actualDelta;
                        // Status + Group sum is invariant during a split drag: update backing fields
                        // together so FixedColumnsWidth is NOT thrashed twice per drag frame.
                        if (Math.Abs(_statusColWidth - nextStatus) > 0.01 || Math.Abs(_groupColWidth - nextGroup) > 0.01)
                        {
                            _statusColWidth = nextStatus;
                            _groupColWidth = nextGroup;
                            OnPropertyChanged(nameof(StatusColWidth));
                            OnPropertyChanged(nameof(GroupColWidth));
                        }
                    };
                }
            default:
                return null;
        }
    }

    public void AdjustColumnWidth(string key, double delta)
    {
        if (double.IsNaN(delta) || double.IsInfinity(delta) || Math.Abs(delta) < 0.01)
        {
            return;
        }

        switch (key)
        {
            case "Name":
                NameColWidth = Math.Clamp(NameColWidth + delta, 80, 360);
                break;
            case "Pid":
                PidColWidth = Math.Clamp(PidColWidth + delta, 44, 160);
                break;
            case "Description":
                StatusColWidth = Math.Clamp(StatusColWidth - delta, 64, 220);
                break;
            case "Group":
                GroupColWidth = Math.Clamp(GroupColWidth + delta, 80, 320);
                break;
            case "Status":
                {
                    const double minStatus = 64;
                    const double maxStatus = 220;
                    const double minGroup = 80;
                    const double maxGroup = 320;
                    double actualDelta = Math.Clamp(
                        delta,
                        Math.Max(minStatus - StatusColWidth, GroupColWidth - maxGroup),
                        Math.Min(maxStatus - StatusColWidth, GroupColWidth - minGroup));
                    StatusColWidth += actualDelta;
                    GroupColWidth -= actualDelta;
                    break;
                }
        }
    }

    [RelayCommand]
    private void RunNewTask() => _host.OpenRunNewTaskDialog();

    [RelayCommand]
    private void SetScope(string scope)
    {
        _filterPid = null;
        UpdatePidFilterState();
        SelectedScope = scope;
        RebuildRowsWithoutScrollAnchor();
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
            SortDescending = column is "Status" or "Pid";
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
    private Task StartServiceAsync() => ExecuteServiceActionAsync(ServiceActionKind.Start);

    [RelayCommand]
    private Task StopServiceAsync() => ExecuteServiceActionAsync(ServiceActionKind.Stop);

    [RelayCommand]
    private Task RestartServiceAsync() => ExecuteServiceActionAsync(ServiceActionKind.Restart);

    [RelayCommand]
    private void OpenServicesApp()
    {
        var loc = LocalizationService.Instance;
        string title = loc.GetString("Str.Cmd.OpenServices", "Open Services");
        if (OperatingSystem.IsWindows())
        {
            try
            {
                Process.Start(new ProcessStartInfo("services.msc") { UseShellExecute = true });
                _host.NotifyMinimizeOnUse();
            }
            catch (Exception ex)
            {
                _ = _host.ShowMessageDialogAsync(title, ex.Message);
            }
        }
        else
        {
            _ = _host.ShowMessageDialogAsync(
                title,
                loc.GetString("Str.Error.ServicesWindowsOnly", "Windows Services console (services.msc) is only available on Windows."),
                isError: false);
        }
    }

    [RelayCommand]
    private void GoToDetails()
    {
        if (SelectedRow?.Pid is uint pid && pid > 0)
        {
            _host.NavigateToDetails(pid);
        }
    }

    [RelayCommand]
    private void SearchOnline()
    {
        if (SelectedRow is not null && !string.IsNullOrWhiteSpace(SelectedRow.Name))
        {
            ShellLauncher.SearchOnline(SelectedRow.Name);
        }
    }

    [RelayCommand]
    private async Task CopyNameAsync()
    {
        if (SelectedRow is not null)
        {
            await _host.CopyToClipboardAsync(SelectedRow.Name);
        }
    }

    private async Task ExecuteServiceActionAsync(ServiceActionKind action)
    {
        if (SelectedRow?.Raw is not { } svc)
        {
            return;
        }

        var loc = LocalizationService.Instance;
        if (svc.IsReadOnly)
        {
            await _host.ShowMessageDialogAsync(
                loc.GetString("Str.Nav.Services", "Services"),
                SelectedRow.ReadOnlyTooltip ?? loc.GetString("Str.Services.ReadOnlyTooltip", "Administrator privileges are required to control this service."),
                isError: false);
            return;
        }

        try
        {
            await _host.CoreClient.ExecuteServiceActionAsync(svc.Name, action, svc.Domain);
            await _host.RequestImmediateRefreshAsync();
        }
        catch (Exception ex)
        {
            await _host.ShowMessageDialogAsync(loc.GetString("Str.Nav.Services", "Services"), ex.Message);
        }
    }

    private void RebuildRows()
    {
        if (_lastSnapshot is null)
        {
            return;
        }

        var loc = LocalizationService.Instance;
        IReadOnlyList<ServiceInfo> services = _lastSnapshot.Services;
        bool isWindowsScm = _host.Capabilities.ServicesBackend == ServicesBackendKind.WindowsScm;
        bool hasSearch = !string.IsNullOrWhiteSpace(_searchQuery);
        uint? parsedPidQuery = hasSearch && uint.TryParse(_searchQuery, out uint parsedPid) ? parsedPid : null;
        string? prevKey = SelectedRow?.Key;

        var desired = new List<ServiceRowViewModel>(services.Count);
        var activeKeys = new HashSet<string>(services.Count, StringComparer.Ordinal);
        foreach (ServiceInfo svc in services)
        {
            string key = $"{svc.Domain}:{svc.Name}";
            activeKeys.Add(key);

            if (_filterPid.HasValue && svc.Pid != _filterPid.Value)
            {
                continue;
            }

            if (ShowScopeFilter && !MatchesScope(svc, SelectedScope))
            {
                continue;
            }

            if (hasSearch && !MatchesSearch(svc, _searchQuery, parsedPidQuery))
            {
                continue;
            }

            if (!_cache.TryGetValue(key, out ServiceRowViewModel? row))
            {
                row = new ServiceRowViewModel(key);
                _cache[key] = row;
            }

            row.Raw = svc;
            row.Name = svc.Name;
            row.DisplayName = string.IsNullOrWhiteSpace(svc.DisplayName) ? svc.Name : svc.DisplayName;
            row.Pid = svc.Pid;
            row.PidText = svc.Pid is uint p && p > 0 ? p.ToString(CultureInfo.CurrentUICulture) : string.Empty;
            if (isWindowsScm)
            {
                row.Description = !string.IsNullOrWhiteSpace(svc.Description)
                    ? svc.Description
                    : svc.DisplayName;
                row.GroupText = svc.Group ?? string.Empty;
            }
            else
            {
                row.Description = !string.IsNullOrWhiteSpace(svc.Description)
                    ? svc.Description
                    : svc.StartupType;
                row.GroupText = svc.Domain ?? string.Empty;
            }

            row.RawStatus = svc.Status;
            row.SortStatusRank = RankStatus(svc.Status);
            row.StatusText = LocalizeStatus(svc.Status, loc);
            row.StartupType = string.IsNullOrWhiteSpace(svc.StartupType) ? string.Empty : svc.StartupType;
            row.Domain = svc.Domain ?? string.Empty;
            row.IsReadOnly = svc.IsReadOnly;
            row.CanStart = svc.CanStart;
            row.CanStop = svc.CanStop;
            row.CanRestart = svc.CanRestart;
            row.ReadOnlyTooltip = svc.IsReadOnly
                ? (OperatingSystem.IsMacOS()
                    ? loc.GetString("Str.Services.SipProtectedTooltip", "Protected by macOS System Integrity Protection (SIP); read-only.")
                    : loc.GetString("Str.Services.ReadOnlyTooltip", "Administrator privileges are required to control this service."))
                : null;
            row.NameTooltip = CombineCellTooltip(row.Name, row.ReadOnlyTooltip);
            row.DescriptionTooltip = CombineCellTooltip(row.Description, row.ReadOnlyTooltip);
            row.GroupTooltip = CombineCellTooltip(row.GroupText, row.ReadOnlyTooltip);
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
                "Pid" => (a.Pid ?? 0U).CompareTo(b.Pid ?? 0U),
                "Description" => StringComparer.CurrentCultureIgnoreCase.Compare(a.Description, b.Description),
                "Group" or "Domain" => StringComparer.CurrentCultureIgnoreCase.Compare(a.GroupText, b.GroupText),
                "StartupType" => StringComparer.CurrentCultureIgnoreCase.Compare(a.StartupType, b.StartupType),
                _ => a.SortStatusRank.CompareTo(b.SortStatusRank),
            };
            if (cmp == 0)
            {
                int nameCmp = StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name);
                return nameCmp != 0 ? nameCmp : StringComparer.Ordinal.Compare(a.Key, b.Key);
            }

            return SortDescending ? -cmp : cmp;
        });

        ReconcileCollection(desired);

        if (prevKey is not null)
        {
            SelectedRow = Rows.FirstOrDefault(r => string.Equals(r.Key, prevKey, StringComparison.Ordinal));
        }

        CountText = hasSearch || _filterPid.HasValue
            ? loc.FormatString("Str.App.ShowingCount", desired.Count, services.Count)
            : string.Empty;
        IsEmptyState = Rows.Count == 0;
        OnPropertyChanged(nameof(IsEmptySearchResult));
        OnPropertyChanged(nameof(IsEmptyNoData));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(CanStartSelected));
        OnPropertyChanged(nameof(CanStopSelected));
        OnPropertyChanged(nameof(CanRestartSelected));
        OnPropertyChanged(nameof(CanGoToDetails));
    }

    private void ReconcileCollection(List<ServiceRowViewModel> desired)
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

        if (alreadyIdentical)
        {
            return;
        }

        BeforeRowsReconciled?.Invoke(null);
        try
        {
            CollectionReconciler.Reconcile(Rows, desired, _suppressScrollAnchor ? null : SelectedRow);
        }
        finally
        {
            AfterRowsReconciled?.Invoke(null);
        }
    }

    private static bool MatchesScope(ServiceInfo svc, string scope)
    {
        if (scope == "all")
        {
            return true;
        }

        string dom = svc.Domain ?? string.Empty;
        if (scope == "user")
        {
            return dom.Contains("user", StringComparison.OrdinalIgnoreCase) ||
                   dom.Contains("gui", StringComparison.OrdinalIgnoreCase);
        }

        if (scope == "system")
        {
            return dom.Contains("system", StringComparison.OrdinalIgnoreCase) ||
                   dom.Contains("daemon", StringComparison.OrdinalIgnoreCase) ||
                   dom.Contains("scm", StringComparison.OrdinalIgnoreCase) ||
                   (!dom.Contains("user", StringComparison.OrdinalIgnoreCase) &&
                    !dom.Contains("gui", StringComparison.OrdinalIgnoreCase));
        }

        return true;
    }

    private static bool MatchesSearch(ServiceInfo svc, string q, uint? parsedPidQuery)
    {
        if (svc.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            svc.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            svc.Domain.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            svc.Status.Contains(q, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(svc.Description) && svc.Description.Contains(q, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(svc.Group) && svc.Group.Contains(q, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (parsedPidQuery.HasValue && svc.Pid is uint p && p == parsedPidQuery.Value)
        {
            return true;
        }

        return false;
    }

    private static int RankStatus(string? status)
    {
        if (string.IsNullOrEmpty(status))
        {
            return 0;
        }

        if (status.Contains("running", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("active", StringComparison.OrdinalIgnoreCase))
        {
            return 3;
        }

        if (status.Contains("failed", StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }

        if (status.Contains("pending", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("paused", StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }

        return 0;
    }

    private static string LocalizeStatus(string status, LocalizationService loc)
    {
        string lower = (status ?? string.Empty).Trim().ToLowerInvariant();
        return lower switch
        {
            "running" => loc.GetString("Str.Status.Running", "Running"),
            "stopped" => loc.GetString("Str.Status.Stopped", "Stopped"),
            "failed" => loc.GetString("Str.Status.Failed", "Failed"),
            "pending" => loc.GetString("Str.Status.Pending", "Pending"),
            "paused" => loc.GetString("Str.Status.Paused", "Paused"),
            "loaded (idle)" or "loaded/idle" or "idle" or "loaded" => loc.GetString("Str.Status.LoadedIdle", "Loaded (Idle)"),
            _ => string.IsNullOrWhiteSpace(status) ? string.Empty : status,
        };
    }

    private static string? CombineCellTooltip(string? cellText, string? readOnlyTooltip)
    {
        bool hasCell = !string.IsNullOrWhiteSpace(cellText);
        bool hasRo = !string.IsNullOrWhiteSpace(readOnlyTooltip);
        if (hasCell && hasRo)
        {
            return $"{cellText}\n{readOnlyTooltip}";
        }

        if (hasCell)
        {
            return cellText;
        }

        return hasRo ? readOnlyTooltip : null;
    }

    private void NotifySortProperties()
    {
        OnPropertyChanged(nameof(IsSortedByName));
        OnPropertyChanged(nameof(IsSortedByPid));
        OnPropertyChanged(nameof(IsSortedByDescription));
        OnPropertyChanged(nameof(IsSortedByStatus));
        OnPropertyChanged(nameof(IsSortedByGroup));
    }
}
