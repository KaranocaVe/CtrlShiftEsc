using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;
using CtrlShiftEsc.UI.Services;

namespace CtrlShiftEsc.UI.ViewModels;

public sealed partial class AppHistoryRowViewModel : ObservableObject
{
    public AppHistoryRowViewModel(string appKey)
    {
        AppKey = appKey;
    }

    public string AppKey { get; }

    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _publisher = string.Empty;
    [ObservableProperty] private string _cpuTimeText = "0:00:00";
    [ObservableProperty] private string _networkText = "0 B";
    [ObservableProperty] private string _diskText = "0 B";
    [ObservableProperty] private string _lastSeenText = string.Empty;
    [ObservableProperty] private bool _isGuiApp;

    public double SortCpuSeconds { get; set; }
    public long SortNetworkBytes { get; set; }
    public long SortDiskBytes { get; set; }
}

public sealed partial class AppHistoryViewModel : ObservableObject
{
    private readonly IUiInteractionHost _host;
    private readonly Dictionary<string, AppHistoryRowViewModel> _cache = new(StringComparer.OrdinalIgnoreCase);
    private string _searchQuery = string.Empty;

    public AppHistoryViewModel(IUiInteractionHost host)
    {
        _host = host;
        _showAllProcesses = host.Settings.Current.ShowHistoryForAllProcesses;
        Refresh();
    }

    public ObservableCollection<AppHistoryRowViewModel> Rows { get; } = [];

    [ObservableProperty]
    private AppHistoryRowViewModel? _selectedRow;

    [ObservableProperty]
    private bool _showAllProcesses;

    [ObservableProperty]
    private string _provenanceBannerText = string.Empty;

    [ObservableProperty]
    private string _provenanceTooltip = string.Empty;

    [ObservableProperty]
    private string _sortColumn = "CpuTime";

    [ObservableProperty]
    private bool _sortDescending = true;

    [ObservableProperty]
    private bool _isEmptyState;

    public bool IsSortedByName => SortColumn == "Name";
    public bool IsSortedByPublisher => SortColumn == "Publisher";
    public bool IsSortedByCpuTime => SortColumn == "CpuTime";
    public bool IsSortedByNetwork => SortColumn == "Network";
    public bool IsSortedByDisk => SortColumn == "Disk";

    partial void OnShowAllProcessesChanged(bool value)
    {
        _host.Settings.Current.ShowHistoryForAllProcesses = value;
        _host.Settings.Save();
        Refresh();
    }

    public void SetSearchQuery(string query)
    {
        string normalized = query.Trim();
        if (string.Equals(_searchQuery, normalized, StringComparison.Ordinal))
        {
            return;
        }

        _searchQuery = normalized;
        Refresh();
    }

    public void Refresh()
    {
        var loc = LocalizationService.Instance;
        string sinceDate = _host.AppHistory.TrackingSinceUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", loc.CurrentCulture);
        ProvenanceBannerText = loc.FormatString("Str.AppHistory.BannerLocal", sinceDate);
        ProvenanceTooltip = loc.GetString("Str.AppHistory.TooltipLocal");

        IReadOnlyList<AppHistoryRecord> records = _host.AppHistory.GetSnapshot(ShowAllProcesses);
        bool hasSearch = !string.IsNullOrWhiteSpace(_searchQuery);

        var list = new List<AppHistoryRowViewModel>(records.Count);
        foreach (AppHistoryRecord rec in records)
        {
            if (hasSearch &&
                !rec.DisplayName.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) &&
                !rec.Publisher.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) &&
                !rec.AppKey.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!_cache.TryGetValue(rec.AppKey, out AppHistoryRowViewModel? row))
            {
                row = new AppHistoryRowViewModel(rec.AppKey);
                _cache[rec.AppKey] = row;
            }

            row.Name = rec.DisplayName;
            row.Publisher = string.IsNullOrWhiteSpace(rec.Publisher) ? MetricFormatter.UnavailableDash : rec.Publisher;
            row.CpuTimeText = PlatformFormatter.FormatCpuTimeSeconds(rec.CpuTimeSeconds);
            row.NetworkText = MetricFormatter.FormatBytes(rec.NetworkBytes);
            row.DiskText = MetricFormatter.FormatBytes(rec.DiskBytes);
            row.LastSeenText = rec.LastSeenUtc.ToLocalTime().ToString("HH:mm:ss", loc.CurrentCulture);
            row.IsGuiApp = rec.IsGuiApp;
            row.SortCpuSeconds = rec.CpuTimeSeconds;
            row.SortNetworkBytes = rec.NetworkBytes;
            row.SortDiskBytes = rec.DiskBytes;
            list.Add(row);
        }

        list.Sort((a, b) =>
        {
            int cmp = SortColumn switch
            {
                "Name" => StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name),
                "Publisher" => StringComparer.CurrentCultureIgnoreCase.Compare(a.Publisher, b.Publisher),
                "Network" => a.SortNetworkBytes.CompareTo(b.SortNetworkBytes),
                "Disk" => a.SortDiskBytes.CompareTo(b.SortDiskBytes),
                _ => a.SortCpuSeconds.CompareTo(b.SortCpuSeconds),
            };
            return SortDescending ? -cmp : cmp;
        });

        string? selectedKey = SelectedRow?.AppKey;
        ReconcileCollection(list);

        if (selectedKey is not null)
        {
            SelectedRow = Rows.FirstOrDefault(r => string.Equals(r.AppKey, selectedKey, StringComparison.OrdinalIgnoreCase));
        }

        IsEmptyState = Rows.Count == 0;
    }

    private void ReconcileCollection(List<AppHistoryRowViewModel> desired)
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
            SortDescending = column != "Name" && column != "Publisher";
        }

        NotifySortProperties();
        Refresh();
    }

    [RelayCommand]
    private void ToggleShowAllProcesses() => ShowAllProcesses = !ShowAllProcesses;

    [RelayCommand]
    private async Task DeleteUsageHistoryAsync()
    {
        var loc = LocalizationService.Instance;
        ConfirmDialogResult res = await _host.ShowConfirmDialogAsync(new ConfirmDialogRequest(
            Title: loc.GetString("Str.Dialog.ClearHistory.Title", "Delete usage history?"),
            Body: loc.GetString("Str.Dialog.ClearHistory.Body", "This will clear all accumulated local application usage records and reset the tracking start date."),
            ConfirmButtonText: loc.GetString("Str.Cmd.DeleteUsageHistory", "Delete usage history"),
            IsDestructive: true));
        if (!res.Confirmed)
        {
            return;
        }

        _host.AppHistory.ClearHistory();
        _cache.Clear();
        Refresh();
        _host.ShowNotification("info", loc.GetString("Str.Nav.AppHistory", "App history"), "Cleared local application usage history.");
    }

    private void NotifySortProperties()
    {
        OnPropertyChanged(nameof(IsSortedByName));
        OnPropertyChanged(nameof(IsSortedByPublisher));
        OnPropertyChanged(nameof(IsSortedByCpuTime));
        OnPropertyChanged(nameof(IsSortedByNetwork));
        OnPropertyChanged(nameof(IsSortedByDisk));
    }
}
