using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CtrlShiftEsc.Managed;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;
using CtrlShiftEsc.UI.Services;

namespace CtrlShiftEsc.UI.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject, IUiInteractionHost, IDisposable
{
    public const double OpenPaneLength = 240;
    public const double CompactPaneLength = 48;
    public const double CompactModeThresholdWidth = 540;
    public const double ExpandedModeThresholdWidth = 641;

    private readonly ICoreClient _coreClient;
    private readonly SettingsService _settings;
    private readonly AppHistoryStore _appHistory;
    private readonly PlatformCapabilities _capabilities;

    private readonly Lock _historyGate = new();
    private readonly Dictionary<(uint Pid, ulong StartTimeNs), ulong> _prevProcessCpuMs = new();
    private readonly HashSet<(uint Pid, ulong StartTimeNs)> _activeKeysScratch = new(256);
    private readonly Dictionary<string, HistoryGroupAggregate> _historyGroupScratch = new(128, StringComparer.OrdinalIgnoreCase);
    private readonly List<(string AppKey, string DisplayName, string Publisher, bool IsGuiApp, double DeltaCpuSeconds, long DeltaNetworkBytes, long DeltaDiskBytes, string? ExePath)> _historyBatchScratch = new(256);
    private readonly SemaphoreSlim _immediateRefreshLock = new(1, 1);

    private long _historyClearEpoch;
    private long _pendingHistoryElapsedMs;
    private bool _observedProcessNetworkAvailable;

    private sealed class HistoryGroupAggregate
    {
        public string AppKey = string.Empty;
        public string DisplayName = string.Empty;
        public string Publisher = string.Empty;
        public string? ExePath;
        public bool IsGuiApp;
        public double DeltaCpuSeconds;
        public double DeltaNetworkBytes;
        public double DeltaDiskBytes;
        public int BestMetaScore = int.MinValue;
        public uint BestMetaPid = uint.MaxValue;
        public HashSet<uint> MemberPids = new();
    }

    private CancellationTokenSource? _pollingCts;
    private Task? _pollingTask;
    private TaskCompletionSource<bool> _speedSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private DispatcherTimer? _searchDebounceTimer;
    private string _pendingSearchValue = string.Empty;
    private DateTimeOffset _lastHistoryFlushUtc = DateTimeOffset.UtcNow;
    private long _lastPerformanceSampleTickMs;
    private long _lastSlowTabSampleTickMs;
    private long _lastPerfProcessSampleTickMs;
    private SystemSnapshot? _latestSnapshot;
    private SystemSnapshot? _pendingProcessesSnapshot;
    private SystemSnapshot? _pendingDetailsSnapshot;
    private AppThemeOption _lastSettingsTheme;
    private string _lastSettingsLanguage;
    private string _lastAppliedLanguage;
    private AppThemeOption _lastAppliedTheme;
    private UpdateSpeedOption _lastUpdateSpeed;
    private WindowChromeStyleOption _lastWindowChromeStyle;
    private int _immediateRefreshPending;
    private bool _windowSuspended;
    private bool _hasBufferedFrozenSnapshot;
    private bool _wasExplicitlyPaused;
    private bool _firstSnapshotFired;
    private bool _startupLoadedOnce;
    private bool _useOverlayDrawer;
    private bool _dirtyProcessesIcons;
    private bool _dirtyDetailsIcons;
    private bool _dirtyStartupIcons;
    private bool _dirtyUsersIcons;
    private bool _dirtyAppHistoryIcons;
    private bool _dirtyProcessesVisuals;
    private bool _dirtyDetailsVisuals;
    private bool _dirtyUsersVisuals;
    private bool _dirtyServicesVisuals;
    private bool _dirtyStartupVisuals;
    private bool _dirtyAppHistoryVisuals;
    private bool _disposed;

    public MainWindowViewModel(
        ICoreClient coreClient,
        SettingsService settings,
        AppHistoryStore appHistory,
        NavPage? initialPageOverride = null,
        AppThemeOption? themeOverride = null,
        string? languageOverride = null)
    {
        _coreClient = coreClient;
        _settings = settings;
        _appHistory = appHistory;
        _capabilities = coreClient.GetCapabilities();
        _lastSettingsTheme = settings.Current.Theme;
        _lastSettingsLanguage = settings.Current.Language;
        _lastWindowChromeStyle = settings.Current.WindowChromeStyle;
        _lastUpdateSpeed = settings.Current.UpdateSpeed;
        CurrentUpdateSpeed = settings.Current.UpdateSpeed;
        ActiveThemeOverride = themeOverride;
        ActiveLanguageOverride = !string.IsNullOrWhiteSpace(languageOverride) ? languageOverride.Trim() : null;
        _lastAppliedTheme = ActiveThemeOverride ?? settings.Current.Theme;
        _lastAppliedLanguage = ActiveLanguageOverride ?? settings.Current.Language;

        IsElevated = _capabilities.PrivilegeLevel == PrivilegeLevel.Elevated;
        IsMacOs = OperatingSystem.IsMacOS();
        AlwaysOnTop = settings.Current.AlwaysOnTop;
        IsNavPaneExpanded = settings.Current.NavPaneExpanded;
        NativeIconProvider.SetThemeVariant(IsDarkTheme);

        NavItems =
        [
            new NavItemViewModel(NavPage.Processes, "Str.Nav.Processes", "Icon.Processes.Regular", "1"),
            new NavItemViewModel(NavPage.Performance, "Str.Nav.Performance", "Icon.Performance.Regular", "2"),
            new NavItemViewModel(NavPage.AppHistory, "Str.Nav.AppHistory", "Icon.AppHistory.Regular", "3"),
            new NavItemViewModel(NavPage.StartupApps, "Str.Nav.StartupApps", "Icon.Startup.Regular", "4"),
            new NavItemViewModel(NavPage.Users, "Str.Nav.Users", "Icon.Users.Regular", "5"),
            new NavItemViewModel(NavPage.Details, "Str.Nav.Details", "Icon.Details.Regular", "6"),
            new NavItemViewModel(NavPage.Services, "Str.Nav.Services", "Icon.Services.Regular", "7"),
        ];
        SettingsNavItem = new NavItemViewModel(NavPage.Settings, "Str.Nav.Settings", "Icon.Settings.Regular", ",");

        ProcessesVm = new ProcessesViewModel(this);
        PerformanceVm = new PerformanceViewModel(this);
        AppHistoryVm = new AppHistoryViewModel(this);
        StartupAppsVm = new StartupAppsViewModel(this);
        UsersVm = new UsersViewModel(this);
        DetailsVm = new DetailsViewModel(this);
        ServicesVm = new ServicesViewModel(this);
        SettingsVm = new SettingsViewModel(this);
        UpdateDensityHeights();

        NavPage startPage = initialPageOverride ?? ParsePageName(settings.Current.DefaultStartPage);
        SelectedPage = startPage;
        PerformanceVm.SetPageActive(startPage == NavPage.Performance);
        if (startPage == NavPage.AppHistory)
        {
            AppHistoryVm.Refresh();
        }

        SyncNavigationSelection();
        UpdateSearchAvailability();
        UpdatePauseState();

        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        NativeIconProvider.IconsBatchUpdated += OnNativeIconsBatchUpdated;
        PerformanceVm.PropertyChanged += OnPerformanceVmPropertyChanged;
    }

    private void OnPerformanceVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PerformanceViewModel.IsGraphSummaryView))
        {
            OnPropertyChanged(nameof(IsGraphSummaryView));
        }
    }

    public ICoreClient CoreClient => _coreClient;
    public SettingsService Settings => _settings;
    public AppHistoryStore AppHistory => _appHistory;
    public PlatformCapabilities Capabilities => _capabilities;
    public bool IsProcessNetworkTelemetryAvailable =>
        _capabilities.ProcessNetwork || Volatile.Read(ref _observedProcessNetworkAvailable);
    public AppThemeOption? ActiveThemeOverride { get; private set; }
    public string? ActiveLanguageOverride { get; private set; }

    public bool IsDarkTheme
    {
        get
        {
            if (Application.Current is { } app)
            {
                return app.ActualThemeVariant == ThemeVariant.Dark;
            }

            return (ActiveThemeOverride ?? _settings.Current.Theme) == AppThemeOption.Dark;
        }
    }

    public bool IsMacOs { get; }
    public bool IsWindows => OperatingSystem.IsWindows();
    public bool UseCustomWin11Chrome =>
        !OperatingSystem.IsWindows() &&
        _settings.Current.WindowChromeStyle == WindowChromeStyleOption.Windows11;
    public bool ShowWin11CaptionButtons => UseCustomWin11Chrome || OperatingSystem.IsWindows();
    public bool ShowMacTrafficLightSpacer => OperatingSystem.IsMacOS() && !UseCustomWin11Chrome;
    public bool ShowWindowsNativeCaptionSpacer => false;
    public Thickness AppIconMargin => OperatingSystem.IsWindows() ? new Thickness(15, -6, 25, 0) : new Thickness(15, 0, 25, 0);
    public bool IsElevated { get; }

    public ObservableCollection<NavItemViewModel> NavItems { get; }
    public NavItemViewModel SettingsNavItem { get; }

    public ProcessesViewModel ProcessesVm { get; }
    public PerformanceViewModel PerformanceVm { get; }
    public AppHistoryViewModel AppHistoryVm { get; }
    public StartupAppsViewModel StartupAppsVm { get; }
    public UsersViewModel UsersVm { get; }
    public DetailsViewModel DetailsVm { get; }
    public ServicesViewModel ServicesVm { get; }
    public SettingsViewModel SettingsVm { get; }

    public event EventHandler? FirstSnapshotApplied;
    public bool HasAppliedFirstSnapshot => _firstSnapshotFired;
    public event Action? RequestOpenRunNewTaskDialog;
    public event Action<ProcessInfo>? RequestOpenProcessPropertiesDialog;
    public event Func<ConfirmDialogRequest, Task<ConfirmDialogResult>>? ConfirmDialogHandler;
    public event Func<ProcessInfo, uint, Task<ulong?>>? AffinityDialogHandler;
    public event Func<IReadOnlyList<SelectColumnEntry>, Task<Dictionary<string, bool>?>>? SelectColumnsDialogHandler;
    public event Func<string, Task>? ClipboardCopyHandler;
    public event Action<AppThemeOption>? ThemeChangeRequested;
    public event Action? WindowChromeChanged;
    public event Action? MinimizeOnUseRequested;
    public event Action? ResetWindowBoundsRequested;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProcessesSelected))]
    [NotifyPropertyChangedFor(nameof(IsPerformanceSelected))]
    [NotifyPropertyChangedFor(nameof(IsAppHistorySelected))]
    [NotifyPropertyChangedFor(nameof(IsStartupAppsSelected))]
    [NotifyPropertyChangedFor(nameof(IsUsersSelected))]
    [NotifyPropertyChangedFor(nameof(IsDetailsSelected))]
    [NotifyPropertyChangedFor(nameof(IsServicesSelected))]
    [NotifyPropertyChangedFor(nameof(IsSettingsSelected))]
    [NotifyPropertyChangedFor(nameof(IsGraphSummaryView))]
    [NotifyPropertyChangedFor(nameof(ActivePageTitle))]
    private NavPage _selectedPage = NavPage.Processes;

    public bool IsProcessesSelected => SelectedPage == NavPage.Processes;
    public bool IsPerformanceSelected => SelectedPage == NavPage.Performance;
    public bool IsAppHistorySelected => SelectedPage == NavPage.AppHistory;
    public bool IsStartupAppsSelected => SelectedPage == NavPage.StartupApps;
    public bool IsUsersSelected => SelectedPage == NavPage.Users;
    public bool IsDetailsSelected => SelectedPage == NavPage.Details;
    public bool IsServicesSelected => SelectedPage == NavPage.Services;
    public bool IsSettingsSelected => SelectedPage == NavPage.Settings;
    public bool IsGraphSummaryView => IsPerformanceSelected && PerformanceVm.IsGraphSummaryView;

    public string ActivePageTitle => SelectedPage switch
    {
        NavPage.Processes => LocalizationService.Instance.GetString("Str.Nav.Processes", "Processes"),
        NavPage.Performance => LocalizationService.Instance.GetString("Str.Nav.Performance", "Performance"),
        NavPage.AppHistory => LocalizationService.Instance.GetString("Str.Nav.AppHistory", "App history"),
        NavPage.StartupApps => LocalizationService.Instance.GetString("Str.Nav.StartupApps", "Startup apps"),
        NavPage.Users => LocalizationService.Instance.GetString("Str.Nav.Users", "Users"),
        NavPage.Details => LocalizationService.Instance.GetString("Str.Nav.Details", "Details"),
        NavPage.Services => LocalizationService.Instance.GetString("Str.Nav.Services", "Services"),
        NavPage.Settings => LocalizationService.Instance.GetString("Str.Nav.Settings", "Settings"),
        _ => "Processes",
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NavPaneWidth))]
    private bool _isNavPaneExpanded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NavPaneWidth))]
    private bool _isNavMinimalMode;

    [ObservableProperty]
    private bool _isOverlayDrawerOpen;

    public double NavPaneWidth => IsNavMinimalMode ? 0 : (IsNavPaneExpanded ? OpenPaneLength : CompactPaneLength);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TitleTextOpacity))]
    private bool _isWindowActive = true;

    public double TitleTextOpacity => IsWindowActive ? 1.0 : 0.65;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MaximizeRestoreTooltip))]
    private bool _isMaximized;

    public string MaximizeRestoreTooltip => IsMaximized
        ? LocalizationService.Instance.GetString("Str.Window.Restore", "Restore down")
        : LocalizationService.Instance.GetString("Str.Window.Maximize", "Maximize");

    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private bool _hasSearchTextOrPreedit;
    [ObservableProperty] private bool _isSearchEnabled = true;
    [ObservableProperty] private string _searchPlaceholder = string.Empty;
    [ObservableProperty] private bool _isCtrlFreezeActive;
    [ObservableProperty] private bool _isExplicitlyPaused;
    [ObservableProperty] private bool _alwaysOnTop;
    [ObservableProperty] private double _rowHeight = 28;
    [ObservableProperty] private double _childRowHeight = 22;
    [ObservableProperty] private double _detailsRowHeight = 17.5;
    [ObservableProperty] private double _servicesRowHeight = 19.5;
    [ObservableProperty] private UpdateSpeedOption _currentUpdateSpeed = UpdateSpeedOption.Normal;

    partial void OnSelectedPageChanged(NavPage value)
    {
        // Never allow a momentary Ctrl-hold freeze to bleed across tab switches.
        SetCtrlFreeze(false);
        SyncNavigationSelection();
        UpdateSearchAvailability();
        IsOverlayDrawerOpen = false;

        // Toggle Performance chart/detail active-tab gating
        PerformanceVm.SetPageActive(!Volatile.Read(ref _windowSuspended) && value == NavPage.Performance);

        // Flush any deferred snapshots or icon refreshes for the newly activated tab synchronously
        FlushPendingDataForPage(value);

        // Re-apply latest search query to newly selected page
        PropagateSearchToActivePage(SearchQuery);

        // Immediately trigger a refresh when switching to demand-loaded tabs (Startup, Users, Services, Details)
        if (value is NavPage.StartupApps or NavPage.Users or NavPage.Services or NavPage.Details)
        {
            bool detailsAlreadyFresh = value == NavPage.Details &&
                                       _coreClient is NativeCoreClient &&
                                       _latestSnapshot is not null &&
                                       _latestSnapshot.IncludeMask.HasFlag(SamplingMask.ProcessDetails) &&
                                       (Environment.TickCount64 - Volatile.Read(ref _lastPerformanceSampleTickMs)) < 500;
            if (!detailsAlreadyFresh)
            {
                _ = RequestImmediateRefreshAsync();
            }
        }
        else if (value == NavPage.AppHistory)
        {
            AppHistoryVm.RefreshIfChanged();
        }
    }

    partial void OnSearchQueryChanged(string value)
    {
        HasSearchTextOrPreedit = !string.IsNullOrEmpty(value);
        ScheduleSearchPropagation(value, fromPreedit: false);
    }

    /// <summary>
    /// Applies live IME composition text (preedit) to the active page filter without mutating
    /// <see cref="SearchQuery"/> or disrupting ongoing IME composition, matching Windows 11 Task Manager.
    /// </summary>
    public void SetLivePreeditFilter(string? preeditText, int caretIndex = -1)
    {
        HasSearchTextOrPreedit = !string.IsNullOrEmpty(SearchQuery) || !string.IsNullOrEmpty(preeditText);
        string effective;
        if (string.IsNullOrEmpty(preeditText))
        {
            effective = SearchQuery;
        }
        else if (caretIndex >= 0 && caretIndex < SearchQuery.Length)
        {
            effective = SearchQuery.Insert(caretIndex, preeditText);
        }
        else
        {
            effective = string.Concat(SearchQuery, preeditText);
        }

        // Always debounce preedit updates (including transient empty preedit right before IME commit)
        // so IME commit never flashes/rebuilds the full unfiltered 800-row table for 1 frame.
        ScheduleSearchPropagation(effective, fromPreedit: true);
    }

    private void ScheduleSearchPropagation(string value, bool fromPreedit)
    {
        _pendingSearchValue = value;

        if (!fromPreedit && string.IsNullOrEmpty(value))
        {
            _searchDebounceTimer?.Stop();
            PropagateSearchToActivePage(string.Empty);
            return;
        }

        if (_searchDebounceTimer is null)
        {
            _searchDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(75) };
            _searchDebounceTimer.Tick += (_, _) =>
            {
                _searchDebounceTimer.Stop();
                if (!_disposed)
                {
                    PropagateSearchToActivePage(_pendingSearchValue);
                }
            };
        }

        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    public void UpdateResponsiveLayout(double windowWidth)
    {
        if (windowWidth < CompactModeThresholdWidth)
        {
            IsNavMinimalMode = true;
            _useOverlayDrawer = true;
            IsNavPaneExpanded = false;
        }
        else if (windowWidth < ExpandedModeThresholdWidth)
        {
            bool wasOverlay = _useOverlayDrawer;
            IsNavMinimalMode = false;
            _useOverlayDrawer = true;
            IsNavPaneExpanded = false;
            if (!wasOverlay)
            {
                IsOverlayDrawerOpen = false;
            }
        }
        else
        {
            IsNavMinimalMode = false;
            _useOverlayDrawer = false;
            IsOverlayDrawerOpen = false;
            IsNavPaneExpanded = _settings.Current.NavPaneExpanded;
        }
    }

    public void SetCtrlFreeze(bool active)
    {
        bool relevantPage = SelectedPage is NavPage.Processes or NavPage.Users or NavPage.Details;
        bool next = active && relevantPage;
        if (IsCtrlFreezeActive == next)
        {
            return;
        }

        IsCtrlFreezeActive = next;
        UpdatePauseState();

        // When releasing Ctrl, immediately flush the buffered latest snapshot to tables
        if (!next && _hasBufferedFrozenSnapshot && _latestSnapshot is not null)
        {
            _hasBufferedFrozenSnapshot = false;
            ApplyTableSnapshot(_latestSnapshot);
        }
    }

    public void NotifyThemeVariantChanged()
    {
        NativeIconProvider.SetThemeVariant(IsDarkTheme);
        ProcessesVm.RefreshVisualThemeOrLocalization();
        ProcessesVm.RefreshIcons();
        PerformanceVm.UpdateThemeColors();
        UsersVm.RefreshVisualThemeOrLocalization();
        UsersVm.RefreshIcons();
        DetailsVm.RefreshIcons();
        AppHistoryVm.RefreshVisualTheme();
    }

    [RelayCommand]
    private void ToggleNavPane()
    {
        if (IsNavMinimalMode || _useOverlayDrawer)
        {
            IsOverlayDrawerOpen = !IsOverlayDrawerOpen;
            return;
        }

        IsNavPaneExpanded = !IsNavPaneExpanded;
        _settings.Current.NavPaneExpanded = IsNavPaneExpanded;
        _settings.Save();
    }

    [RelayCommand] private void SelectNavPage(NavPage page) => NavigateToPage(page);
    [RelayCommand] private void ClearSearch() => SearchQuery = string.Empty;
    [RelayCommand] private void OpenRunNewTask() => OpenRunNewTaskDialog();
    [RelayCommand] private async Task RefreshNowAsync() => await RequestImmediateRefreshAsync();

    [RelayCommand]
    private void TogglePause()
    {
        if (_settings.Current.UpdateSpeed == UpdateSpeedOption.Paused)
        {
            SetUpdateSpeed(UpdateSpeedOption.Normal);
        }
        else
        {
            SetUpdateSpeed(UpdateSpeedOption.Paused);
        }
    }

    [RelayCommand]
    private void SetUpdateSpeed(UpdateSpeedOption speed)
    {
        bool resumingFromPause = _settings.Current.UpdateSpeed == UpdateSpeedOption.Paused && speed != UpdateSpeedOption.Paused;
        _settings.Current.UpdateSpeed = speed;
        _settings.Save();

        if (resumingFromPause)
        {
            PerformanceVm.PushPauseGap();
        }

        NotifySettingsApplied();
    }

    [RelayCommand]
    private void ToggleAlwaysOnTop()
    {
        _settings.Current.AlwaysOnTop = !_settings.Current.AlwaysOnTop;
        _settings.Save();
        NotifySettingsApplied();
    }

    public void NavigateToPage(NavPage page) => SelectedPage = page;

    public void NavigateToNextPage(int delta)
    {
        int count = 8;
        int next = (((int)SelectedPage + delta) % count + count) % count;
        SelectedPage = (NavPage)next;
    }

    public void NavigateToDetails(uint pid)
    {
        if (!string.IsNullOrEmpty(SearchQuery))
        {
            SearchQuery = string.Empty;
        }

        SelectedPage = NavPage.Details;
        DetailsVm.SelectProcessByPid(pid);
    }

    public void NavigateToServicesForPid(uint pid)
    {
        if (!string.IsNullOrEmpty(SearchQuery))
        {
            SearchQuery = string.Empty;
        }

        SelectedPage = NavPage.Services;
        ServicesVm.FilterByPid(pid);
    }

    public void OpenRunNewTaskDialog() => RequestOpenRunNewTaskDialog?.Invoke();

    public void OpenProcessPropertiesDialog(ProcessInfo process) => RequestOpenProcessPropertiesDialog?.Invoke(process);

    public Task<ConfirmDialogResult> ShowConfirmDialogAsync(ConfirmDialogRequest request)
    {
        if (ConfirmDialogHandler is not null)
        {
            return ConfirmDialogHandler.Invoke(request);
        }

        // Headless fallback with no modal host attached: safely decline destructive ops.
        return Task.FromResult(new ConfirmDialogResult(!request.IsDestructive, false));
    }

    public Task<ulong?> ShowAffinityDialogAsync(ProcessInfo process, uint logicalCores)
    {
        if (AffinityDialogHandler is not null)
        {
            return AffinityDialogHandler.Invoke(process, logicalCores);
        }

        return Task.FromResult<ulong?>(null);
    }

    public Task<Dictionary<string, bool>?> ShowSelectColumnsDialogAsync(IReadOnlyList<SelectColumnEntry> columns)
    {
        if (SelectColumnsDialogHandler is not null)
        {
            return SelectColumnsDialogHandler.Invoke(columns);
        }

        return Task.FromResult<Dictionary<string, bool>?>(null);
    }

    public async Task CopyToClipboardAsync(string text)
    {
        if (ClipboardCopyHandler is not null)
        {
            await ClipboardCopyHandler.Invoke(text);
        }
    }

    public Task ShowMessageDialogAsync(string title, string message, bool isError = true)
    {
        if (ConfirmDialogHandler is null)
        {
            return Task.CompletedTask;
        }

        string okText = LocalizationService.Instance.GetString("Str.Dialog.Ok", "OK");
        var request = new ConfirmDialogRequest(
            Title: title,
            Body: message,
            ConfirmButtonText: okText,
            IsDestructive: isError,
            ShowCancelButton: false);

        if (Dispatcher.UIThread.CheckAccess())
        {
            return ShowConfirmDialogAsync(request);
        }

        return Dispatcher.UIThread.InvokeAsync(() => ShowConfirmDialogAsync(request));
    }

    public void ClearThemeOverride() => ActiveThemeOverride = null;
    public void ClearLanguageOverride() => ActiveLanguageOverride = null;
    public void NotifyAppHistoryCleared() => AppHistoryVm.ClearAndRefresh();

    public async Task ClearAppHistoryAsync()
    {
        Interlocked.Increment(ref _historyClearEpoch);
        lock (_historyGate)
        {
            _pendingHistoryElapsedMs = 0;
        }

        await _appHistory.ClearHistoryAsync();

        // Bump epoch again after SQLite clear completes so any in-flight poll tick that started
        // during the async clear is discarded instead of immediately repopulating the table.
        Interlocked.Increment(ref _historyClearEpoch);
        AppHistoryVm.ClearAndRefresh();
    }
    public void NotifyMinimizeOnUse() => MinimizeOnUseRequested?.Invoke();

    public void NotifyRestoreDefaults()
    {
        ActiveThemeOverride = null;
        ActiveLanguageOverride = null;
        ProcessesVm.ResetViewState();
        PerformanceVm.ResetViewState();
        DetailsVm.ResetViewState();
        ServicesVm.ResetViewState();
        ResetWindowBoundsRequested?.Invoke();
        NotifySettingsApplied();
    }

    public async Task ExportDiagnosticsAsync()
    {
        var loc = LocalizationService.Instance;
        string title = loc.GetString("Str.Settings.ExportDiagnostics", "Export diagnostics");
        try
        {
            string dir = SettingsService.GetDefaultDataDirectory();
            Directory.CreateDirectory(dir);
            string fileName = $"ctrlshiftesc-diagnostics-{DateTimeOffset.Now:yyyyMMdd-HHmmss}.json";
            string outPath = Path.Combine(dir, fileName);

            var payload = new DiagnosticsExportPayload(
                ExportedAtUtc: DateTimeOffset.UtcNow,
                Version: SettingsVm.VersionText,
                AbiVersion: SettingsVm.AbiVersionText,
                DotnetRuntime: Environment.Version.ToString(),
                OsDescription: System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                Capabilities: _capabilities,
                Settings: new DiagnosticsSettingsSummary(
                    _settings.Current.DefaultStartPage,
                    _settings.Current.UpdateSpeed,
                    _settings.Current.Theme,
                    _settings.Current.Language,
                    _settings.Current.Density,
                    _settings.Current.HeatmapPalette,
                    _settings.Current.WindowChromeStyle,
                    _settings.Current.ShowFullAccountName,
                    _settings.Current.ShowHistoryForAllProcesses,
                    _settings.Current.MinimizeOnUse,
                    _settings.Current.HideWhenMinimized),
                LatestSnapshotSummary: _latestSnapshot is { } snap
                    ? new DiagnosticsSnapshotSummary(
                        snap.Host.Platform,
                        snap.Host.Arch,
                        snap.Host.OsName,
                        snap.Host.OsVersion,
                        snap.Host.CpuModel,
                        snap.Processes.Count,
                        snap.Disks.Count,
                        snap.Networks.Count,
                        snap.Gpus.Count,
                        snap.StartupApps.Count,
                        snap.Services.Count,
                        snap.Users.Count)
                    : null);

            string json = JsonSerializer.Serialize(payload, DiagnosticsJsonContext.Default.DiagnosticsExportPayload);
            await File.WriteAllTextAsync(outPath, json);
            ShellLauncher.OpenFileLocation(outPath);
        }
        catch (Exception ex)
        {
            await ShowMessageDialogAsync(title, ex.Message);
        }
    }

    public void NotifySettingsApplied()
    {
        AppSettings s = _settings.Current;
        bool resumingFromPause = _lastUpdateSpeed == UpdateSpeedOption.Paused && s.UpdateSpeed != UpdateSpeedOption.Paused;
        _lastUpdateSpeed = s.UpdateSpeed;

        AlwaysOnTop = s.AlwaysOnTop;
        CurrentUpdateSpeed = s.UpdateSpeed;
        if (resumingFromPause)
        {
            PerformanceVm.PushPauseGap();
        }

        if (!IsNavMinimalMode && !_useOverlayDrawer)
        {
            IsNavPaneExpanded = s.NavPaneExpanded;
        }

        UpdateDensityHeights();
        UpdatePauseState();
        PerformanceVm.UpdateTimeWindowLabel();
        ProcessesVm.SyncSettingsFromHost();
        PerformanceVm.SyncSettingsFromHost();

        if (s.Theme != _lastSettingsTheme)
        {
            _lastSettingsTheme = s.Theme;
            ActiveThemeOverride = null;
        }

        if (!string.Equals(s.Language, _lastSettingsLanguage, StringComparison.OrdinalIgnoreCase))
        {
            _lastSettingsLanguage = s.Language;
            ActiveLanguageOverride = null;
        }

        if (s.WindowChromeStyle != _lastWindowChromeStyle)
        {
            _lastWindowChromeStyle = s.WindowChromeStyle;
            OnPropertyChanged(nameof(UseCustomWin11Chrome));
            OnPropertyChanged(nameof(ShowWin11CaptionButtons));
            OnPropertyChanged(nameof(ShowMacTrafficLightSpacer));
            WindowChromeChanged?.Invoke();
        }

        string effectiveLang = ActiveLanguageOverride ?? s.Language;
        if (!string.Equals(effectiveLang, _lastAppliedLanguage, StringComparison.OrdinalIgnoreCase))
        {
            _lastAppliedLanguage = effectiveLang;
            LocalizationService.Instance.SetLanguage(effectiveLang);
        }

        AppThemeOption effectiveTheme = ActiveThemeOverride ?? s.Theme;
        if (effectiveTheme != _lastAppliedTheme)
        {
            _lastAppliedTheme = effectiveTheme;
            ThemeChangeRequested?.Invoke(effectiveTheme);
        }

        RefreshActivePageVisualsOrMarkDirty();
        PerformanceVm.UpdateThemeColors();
        AppHistoryVm.SyncShowAllProcessesFromSettings(s.ShowHistoryForAllProcesses);
        SettingsVm.LoadFromSettings();

        // Wake polling loop immediately so new interval takes effect
        WakePollingLoop();
    }

    private void WakePollingLoop()
    {
        TaskCompletionSource<bool> prev = Interlocked.Exchange(
            ref _speedSignal,
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));
        prev.TrySetResult(true);
    }

    private void RefreshActivePageVisualsOrMarkDirty(bool includeLocalization = false)
    {
        _dirtyProcessesVisuals = SelectedPage != NavPage.Processes;
        _dirtyUsersVisuals = SelectedPage != NavPage.Users;
        _dirtyDetailsVisuals = SelectedPage != NavPage.Details;
        _dirtyServicesVisuals = includeLocalization && SelectedPage != NavPage.Services;
        _dirtyStartupVisuals = includeLocalization && SelectedPage != NavPage.StartupApps;
        _dirtyAppHistoryVisuals = includeLocalization && SelectedPage != NavPage.AppHistory;

        switch (SelectedPage)
        {
            case NavPage.Processes:
                ProcessesVm.RefreshVisualThemeOrLocalization();
                break;
            case NavPage.Users:
                UsersVm.RefreshVisualThemeOrLocalization();
                break;
            case NavPage.Details:
                DetailsVm.RefreshLocalization();
                break;
            case NavPage.Services when includeLocalization:
                ServicesVm.RefreshLocalization();
                break;
            case NavPage.StartupApps when includeLocalization:
                StartupAppsVm.RefreshLocalization();
                break;
            case NavPage.AppHistory when includeLocalization:
                AppHistoryVm.Refresh();
                break;
        }
    }

    public static NavPage ParsePageName(string? name) => (name ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "performance" or "perf" => NavPage.Performance,
        "app-history" or "apphistory" or "history" => NavPage.AppHistory,
        "startup" or "startup-apps" or "startupapps" => NavPage.StartupApps,
        "users" => NavPage.Users,
        "details" => NavPage.Details,
        "services" => NavPage.Services,
        "settings" => NavPage.Settings,
        _ => NavPage.Processes,
    };

    private void SyncNavigationSelection()
    {
        foreach (NavItemViewModel item in NavItems)
        {
            item.IsSelected = item.Page == SelectedPage;
        }

        SettingsNavItem.IsSelected = SelectedPage == NavPage.Settings;
    }

    private void UpdateSearchAvailability()
    {
        var loc = LocalizationService.Instance;
        IsSearchEnabled = SelectedPage != NavPage.Performance && SelectedPage != NavPage.Settings;
        SearchPlaceholder = IsSearchEnabled
            ? loc.GetString("Str.App.SearchPlaceholder", "Type a name, publisher, or PID to search")
            : loc.GetString("Str.App.SearchUnavailable", "Search is not available on this page");
    }

    private void UpdatePauseState()
    {
        IsExplicitlyPaused = _settings.Current.UpdateSpeed == UpdateSpeedOption.Paused;
    }

    private void UpdateDensityHeights()
    {
        bool compact = _settings.Current.Density == RowDensityOption.Compact;
        RowHeight = compact ? 22 : 28;
        ChildRowHeight = compact ? 20 : 22;
        DetailsRowHeight = compact ? 16 : 17.5;
        ServicesRowHeight = compact ? 18 : 19.5;
        ProcessesVm.UpdateDensityHeights(RowHeight, ChildRowHeight);
        UsersVm.UpdateDensityHeights(RowHeight, ChildRowHeight);
        DetailsVm.RowHeight = DetailsRowHeight;
        ServicesVm.RowHeight = ServicesRowHeight;
        AppHistoryVm.RowHeight = RowHeight;
        StartupAppsVm.RowHeight = RowHeight;
    }

    private void PropagateSearchToActivePage(string query)
    {
        switch (SelectedPage)
        {
            case NavPage.Processes:
                ProcessesVm.SetSearchQuery(query);
                break;
            case NavPage.AppHistory:
                AppHistoryVm.SetSearchQuery(query);
                break;
            case NavPage.StartupApps:
                StartupAppsVm.SetSearchQuery(query);
                break;
            case NavPage.Users:
                UsersVm.SetSearchQuery(query);
                break;
            case NavPage.Details:
                DetailsVm.SetSearchQuery(query);
                break;
            case NavPage.Services:
                ServicesVm.SetSearchQuery(query);
                break;
        }
    }

    private void OnLanguageChanged(object? sender, System.Globalization.CultureInfo culture)
    {
        Dispatcher.UIThread.Post(() =>
        {
            foreach (NavItemViewModel item in NavItems)
            {
                item.RefreshLocalization();
            }

            SettingsNavItem.RefreshLocalization();
            OnPropertyChanged(nameof(ActivePageTitle));
            OnPropertyChanged(nameof(MaximizeRestoreTooltip));
            UpdateSearchAvailability();
            UpdatePauseState();

            RefreshActivePageVisualsOrMarkDirty(includeLocalization: true);
            PerformanceVm.RefreshLocalization();
            SettingsVm.RefreshLocalizedChoices();
        });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        NativeIconProvider.IconsBatchUpdated -= OnNativeIconsBatchUpdated;
        PerformanceVm.PropertyChanged -= OnPerformanceVmPropertyChanged;
        AppHistoryVm.Dispose();
        _searchDebounceTimer?.Stop();
        _searchDebounceTimer = null;
        _pollingCts?.Cancel();
        _speedSignal.TrySetCanceled();
        if (_pollingTask is { IsCompleted: false } runningPoll)
        {
            // Give the cancelled background polling worker a brief window to observe cancellation
            // before callers dispose _coreClient, eliminating teardown ObjectDisposedException noise.
            try
            {
                runningPoll.Wait(TimeSpan.FromMilliseconds(200));
            }
            catch (Exception)
            {
                // Ignore cancellation/fault on teardown
            }
        }

        _pollingCts?.Dispose();
        _immediateRefreshLock.Dispose();
    }
}

internal sealed record DiagnosticsSettingsSummary(
    string DefaultStartPage,
    UpdateSpeedOption UpdateSpeed,
    AppThemeOption Theme,
    string Language,
    RowDensityOption Density,
    HeatmapPaletteOption HeatmapPalette,
    WindowChromeStyleOption WindowChromeStyle,
    bool ShowFullAccountName,
    bool ShowHistoryForAllProcesses,
    bool MinimizeOnUse,
    bool HideWhenMinimized);

internal sealed record DiagnosticsSnapshotSummary(
    PlatformId Platform,
    ArchId Arch,
    string OsName,
    string OsVersion,
    string CpuModel,
    int ProcessCount,
    int DiskCount,
    int NetworkCount,
    int GpuCount,
    int StartupAppCount,
    int ServiceCount,
    int UserCount);

internal sealed record DiagnosticsExportPayload(
    DateTimeOffset ExportedAtUtc,
    string Version,
    string AbiVersion,
    string DotnetRuntime,
    string OsDescription,
    PlatformCapabilities Capabilities,
    DiagnosticsSettingsSummary Settings,
    DiagnosticsSnapshotSummary? LatestSnapshotSummary);

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(DiagnosticsExportPayload))]
internal sealed partial class DiagnosticsJsonContext : JsonSerializerContext;
