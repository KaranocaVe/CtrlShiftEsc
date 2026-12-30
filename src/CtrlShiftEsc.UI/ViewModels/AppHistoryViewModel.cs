using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAppIcon))]
    [NotifyPropertyChangedFor(nameof(ShowFallbackIcon))]
    private Bitmap? _appIcon;

    public bool HasAppIcon => AppIcon is not null;
    public bool ShowFallbackIcon => AppIcon is null;

    public string? IconExePath { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowTooltip))]
    private string _name = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowTooltip))]
    private string _publisher = string.Empty;

    [ObservableProperty] private string _cpuTimeText = "0:00:00";
    [ObservableProperty] private string _networkText = "0 MB";
    [ObservableProperty] private string? _networkTooltip;
    [ObservableProperty] private string _diskText = "0 MB";
    [ObservableProperty] private string _lastSeenText = string.Empty;
    [ObservableProperty] private bool _isGuiApp;
    public bool HasNetworkTelemetry { get; set; }

    public string RowTooltip =>
        string.IsNullOrWhiteSpace(Publisher) || Publisher == MetricFormatter.UnavailableDash
            ? Name
            : $"{Name} — {Publisher}";

    [ObservableProperty] private int _cpuTimeHeatTier;
    [ObservableProperty] private int _networkHeatTier;
    [ObservableProperty] private int _diskIoHeatTier;

    [ObservableProperty] private IBrush _cpuTimeHeatBrush = Brushes.Transparent;
    [ObservableProperty] private IBrush _cpuTimeForegroundBrush = Brushes.Transparent;
    [ObservableProperty] private IBrush _networkHeatBrush = Brushes.Transparent;
    [ObservableProperty] private IBrush _networkForegroundBrush = Brushes.Transparent;
    [ObservableProperty] private IBrush _diskIoHeatBrush = Brushes.Transparent;
    [ObservableProperty] private IBrush _diskIoForegroundBrush = Brushes.Transparent;

    public double SortCpuSeconds { get; set; }
    public long SortNetworkBytes { get; set; }
    public long SortDiskBytes { get; set; }
}

public sealed partial class AppHistoryViewModel : ObservableObject, ITreeScrollAnchorSource, IDisposable
{
    private readonly IUiInteractionHost _host;
    private readonly Dictionary<string, AppHistoryRowViewModel> _cache = new(StringComparer.OrdinalIgnoreCase);
    private EventHandler? _themeChangedHandler;
    private HeatmapPaletteOption _lastAppliedPalette;
    private string _searchQuery = string.Empty;
    private long _lastRenderedMutationVersion = -1;
    private bool _lastRenderedNetTelemetryAvailable;
    private bool _syncingFromSettings;
    private bool _suppressScrollAnchor;
    private bool _disposed;

    public event Action<object?>? BeforeRowsReconciled;
    public event Action<object?>? AfterRowsReconciled;

    public bool ShouldAnchorBackgroundTick => !_suppressScrollAnchor && SortColumn is "Name" or "Publisher";

    public double GetRowHeight(object row) =>
        _host.Settings.Current.Density == RowDensityOption.Compact ? 22.0 : 28.0;

    public AppHistoryViewModel(IUiInteractionHost host)
    {
        _host = host;
        _showAllProcesses = host.Settings.Current.ShowHistoryForAllProcesses;
        _lastAppliedPalette = host.Settings.Current.HeatmapPalette;
        _host.Settings.SettingsChanged += OnSettingsChanged;
        SubscribeToThemeChanges();
    }

    public ObservableCollection<AppHistoryRowViewModel> Rows { get; } = new BulkObservableCollection<AppHistoryRowViewModel>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyPropertyChangedFor(nameof(CanOpenApp))]
    [NotifyPropertyChangedFor(nameof(CanOpenFileLocation))]
    private AppHistoryRowViewModel? _selectedRow;

    public bool HasSelection => SelectedRow is not null;
    public bool CanOpenApp => !string.IsNullOrWhiteSpace(SelectedRow?.IconExePath);
    public bool CanOpenFileLocation => !string.IsNullOrWhiteSpace(SelectedRow?.IconExePath);

    [ObservableProperty]
    private bool _showAllProcesses;

    [ObservableProperty]
    private string _provenanceBannerText = string.Empty;

    [ObservableProperty]
    private string _provenanceTooltip = string.Empty;

    [ObservableProperty]
    private double _rowHeight = 28.0;

    [ObservableProperty]
    private string _sortColumn = "Name";

    [ObservableProperty]
    private bool _sortDescending;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmptySearchResult))]
    [NotifyPropertyChangedFor(nameof(IsEmptyNoData))]
    private bool _isEmptyState;

    public bool IsEmptySearchResult => IsEmptyState && !string.IsNullOrWhiteSpace(_searchQuery);
    public bool IsEmptyNoData => IsEmptyState && string.IsNullOrWhiteSpace(_searchQuery);

    public bool IsSortedByName => SortColumn == "Name";
    public bool IsSortedByPublisher => SortColumn == "Publisher";
    public bool IsSortedByCpuTime => SortColumn == "CpuTime";
    public bool IsSortedByNetwork => SortColumn == "Network";
    public bool IsSortedByDisk => SortColumn == "Disk";

    partial void OnShowAllProcessesChanged(bool value)
    {
        if (!_syncingFromSettings && _host.Settings.Current.ShowHistoryForAllProcesses != value)
        {
            _host.Settings.Current.ShowHistoryForAllProcesses = value;
            _host.Settings.Save();
            _host.NotifySettingsApplied();
        }

        RefreshWithoutScrollAnchor();
    }

    public void SyncShowAllProcessesFromSettings(bool value)
    {
        if (ShowAllProcesses == value)
        {
            return;
        }

        _syncingFromSettings = true;
        try
        {
            ShowAllProcesses = value;
        }
        finally
        {
            _syncingFromSettings = false;
        }
    }

    public void SetSearchQuery(string query)
    {
        string normalized = query.Trim();
        if (string.Equals(_searchQuery, normalized, StringComparison.Ordinal))
        {
            return;
        }

        _searchQuery = normalized;
        RefreshWithoutScrollAnchor();
        OnPropertyChanged(nameof(IsEmptySearchResult));
        OnPropertyChanged(nameof(IsEmptyNoData));
    }

    public void RefreshVisualTheme()
    {
        if (Application.Current is not null && !Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(RefreshVisualTheme);
            return;
        }

        HeatmapPaletteOption palette = _host.Settings.Current.HeatmapPalette;
        bool isDark = _host.IsDarkTheme;
        foreach (AppHistoryRowViewModel row in _cache.Values)
        {
            ApplyHeatmapBrushes(row, palette, isDark);
        }
    }

    public void RefreshVisualThemeOrLocalization() => Refresh();

    public void RefreshIcons(IReadOnlySet<string>? updatedPaths = null)
    {
        foreach (AppHistoryRowViewModel row in _cache.Values)
        {
            if (!string.IsNullOrEmpty(row.IconExePath))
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

    public void RefreshIfChanged()
    {
        long currentVersion = _host.AppHistory.MutationVersion;
        bool netAvail = _host.IsProcessNetworkTelemetryAvailable;
        if (currentVersion == _lastRenderedMutationVersion &&
            netAvail == _lastRenderedNetTelemetryAvailable)
        {
            return;
        }

        Refresh();
    }

    public void Refresh()
    {
        _lastRenderedMutationVersion = _host.AppHistory.MutationVersion;
        bool netTelemetryAvailable = _host.IsProcessNetworkTelemetryAvailable;
        _lastRenderedNetTelemetryAvailable = netTelemetryAvailable;
        var loc = LocalizationService.Instance;
        string sinceDate = _host.AppHistory.TrackingSinceUtc.ToLocalTime().ToString("d", loc.CurrentCulture);
        ProvenanceBannerText = loc.FormatString("Str.AppHistory.BannerSystem", sinceDate);
        ProvenanceTooltip = string.Empty;

        IReadOnlyList<AppHistoryRecord> records = _host.AppHistory.GetSnapshotUnsorted(ShowAllProcesses);
        bool hasSearch = !string.IsNullOrWhiteSpace(_searchQuery);
        HeatmapPaletteOption palette = _host.Settings.Current.HeatmapPalette;
        bool isDark = _host.IsDarkTheme;
        string? netUnsupportedTooltip = netTelemetryAvailable
            ? null
            : MetricFormatter.FormatAvailabilityTooltip(Managed.Models.MetricAvailability.Unsupported);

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
            row.IconExePath = rec.ExePath;
            row.AppIcon = NativeIconProvider.TryGetIcon(rec.ExePath);
            row.CpuTimeText = PlatformFormatter.FormatCpuTimeSeconds(rec.CpuTimeSeconds);
            bool rowHasNet = netTelemetryAvailable || rec.NetworkBytes > 0;
            row.HasNetworkTelemetry = rowHasNet;
            row.NetworkText = rowHasNet ? FormatHistoryBytes(rec.NetworkBytes) : MetricFormatter.UnavailableDash;
            row.NetworkTooltip = rowHasNet ? null : netUnsupportedTooltip;
            row.DiskText = FormatHistoryBytes(rec.DiskBytes);
            row.LastSeenText = rec.LastSeenUtc.ToLocalTime().ToString("HH:mm:ss", loc.CurrentCulture);
            row.IsGuiApp = rec.IsGuiApp;
            row.SortCpuSeconds = rec.CpuTimeSeconds;
            row.SortNetworkBytes = rowHasNet ? rec.NetworkBytes : -1L;
            row.SortDiskBytes = rec.DiskBytes;
            ApplyHeatmapBrushes(row, palette, isDark);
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

        OnPropertyChanged(nameof(CanOpenApp));
        OnPropertyChanged(nameof(CanOpenFileLocation));
        IsEmptyState = Rows.Count == 0;
        OnPropertyChanged(nameof(IsEmptySearchResult));
        OnPropertyChanged(nameof(IsEmptyNoData));
    }

    public void ClearAndRefresh()
    {
        _cache.Clear();
        RefreshWithoutScrollAnchor();
    }

    private void RefreshWithoutScrollAnchor()
    {
        _suppressScrollAnchor = true;
        try
        {
            Refresh();
        }
        finally
        {
            _suppressScrollAnchor = false;
        }
    }

    private void ReconcileCollection(List<AppHistoryRowViewModel> desired)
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

    [RelayCommand]
    private void RunNewTask() => _host.OpenRunNewTaskDialog();

    [RelayCommand]
    private void OpenApp()
    {
        if (SelectedRow is not { IconExePath: { Length: > 0 } exePath })
        {
            return;
        }

        (bool ok, string msg) = ShellLauncher.OpenApplication(exePath);
        if (!ok)
        {
            _ = _host.ShowMessageDialogAsync(LocalizationService.Instance.GetString("Str.Cmd.OpenApp", "Open app"), msg);
        }
        else
        {
            _host.NotifyMinimizeOnUse();
        }
    }

    [RelayCommand]
    private void OpenFileLocation()
    {
        if (SelectedRow is not { IconExePath: { Length: > 0 } exePath })
        {
            return;
        }

        (bool ok, string msg) = ShellLauncher.OpenFileLocation(exePath);
        if (!ok)
        {
            _ = _host.ShowMessageDialogAsync(LocalizationService.Instance.GetString("Str.Cmd.OpenFileLocation", "Open file location"), msg);
        }
        else
        {
            _host.NotifyMinimizeOnUse();
        }
    }

    [RelayCommand]
    private async Task CopySelectedNameAsync()
    {
        if (SelectedRow is { } row && !string.IsNullOrWhiteSpace(row.Name))
        {
            string line = $"{row.Name}\t{row.CpuTimeText}\t{row.NetworkText}\t{row.DiskText}";
            await _host.CopyToClipboardAsync(line);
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
            SortDescending = column != "Name" && column != "Publisher";
        }

        NotifySortProperties();
        RefreshWithoutScrollAnchor();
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

        await _host.ClearAppHistoryAsync();
    }

    private void SubscribeToThemeChanges()
    {
        if (Application.Current is not { } app)
        {
            return;
        }

        _themeChangedHandler = (_, _) => RefreshVisualTheme();
        app.ActualThemeVariantChanged += _themeChangedHandler;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _host.Settings.SettingsChanged -= OnSettingsChanged;
        if (_themeChangedHandler is not null && Application.Current is { } app)
        {
            app.ActualThemeVariantChanged -= _themeChangedHandler;
            _themeChangedHandler = null;
        }
    }

    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        if (settings.HeatmapPalette != _lastAppliedPalette)
        {
            _lastAppliedPalette = settings.HeatmapPalette;
            RefreshVisualTheme();
        }
    }

    private static void ApplyHeatmapBrushes(AppHistoryRowViewModel row, HeatmapPaletteOption palette, bool isDark)
    {
        double safeCpuSec = double.IsFinite(row.SortCpuSeconds) && row.SortCpuSeconds > 0
            ? Math.Min(row.SortCpuSeconds, TimeSpan.MaxValue.TotalSeconds - 1)
            : 0;
        int cpuTier = HeatmapHelper.ComputeCpuTimeTier(TimeSpan.FromSeconds(safeCpuSec));
        row.CpuTimeHeatTier = cpuTier;
        row.CpuTimeHeatBrush = HeatmapHelper.GetDataCellBackgroundBrush(cpuTier, palette, isDark);
        row.CpuTimeForegroundBrush = HeatmapHelper.GetDataCellForegroundBrush(cpuTier, palette, isDark);

        if (row.HasNetworkTelemetry)
        {
            ulong safeNetBytes = row.SortNetworkBytes > 0 ? (ulong)row.SortNetworkBytes : 0UL;
            int netTier = HeatmapHelper.ComputeCumulativeBytesTier(safeNetBytes);
            row.NetworkHeatTier = netTier;
            row.NetworkHeatBrush = HeatmapHelper.GetDataCellBackgroundBrush(netTier, palette, isDark);
            row.NetworkForegroundBrush = HeatmapHelper.GetDataCellForegroundBrush(netTier, palette, isDark);
        }
        else
        {
            row.NetworkHeatTier = 0;
            row.NetworkHeatBrush = Brushes.Transparent;
            row.NetworkForegroundBrush = HeatmapHelper.GetDataCellForegroundBrush(0, palette, isDark);
        }

        ulong safeDiskBytes = row.SortDiskBytes > 0 ? (ulong)row.SortDiskBytes : 0UL;
        int diskTier = HeatmapHelper.ComputeCumulativeBytesTier(safeDiskBytes);
        row.DiskIoHeatTier = diskTier;
        row.DiskIoHeatBrush = HeatmapHelper.GetDataCellBackgroundBrush(diskTier, palette, isDark);
        row.DiskIoForegroundBrush = HeatmapHelper.GetDataCellForegroundBrush(diskTier, palette, isDark);
    }

    private static string FormatHistoryBytes(long bytes)
    {
        if (bytes <= 0)
        {
            return "0 MB";
        }

        return MetricFormatter.FormatBytes(bytes);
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
