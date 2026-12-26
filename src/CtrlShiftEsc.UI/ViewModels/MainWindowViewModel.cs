using System.Collections.ObjectModel;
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
    public const double ExpandedModeThresholdWidth = 1008;

    private readonly ICoreClient _coreClient;
    private readonly SettingsService _settings;
    private readonly AppHistoryStore _appHistory;
    private readonly PlatformCapabilities _capabilities;

    private readonly Dictionary<(uint Pid, ulong StartTimeNs), ulong> _prevProcessCpuMs = new();
    private CancellationTokenSource? _pollingCts;
    private Task? _pollingTask;
    private TaskCompletionSource<bool> _speedSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationTokenSource? _searchDebounceCts;
    private DateTimeOffset _lastHistoryFlushUtc = DateTimeOffset.UtcNow;
    private SystemSnapshot? _latestSnapshot;
    private AppThemeOption _lastSettingsTheme;
    private string _lastSettingsLanguage;
    private string _lastAppliedLanguage;
    private AppThemeOption _lastAppliedTheme;
    private UpdateSpeedOption _lastUpdateSpeed;
    private WindowChromeStyleOption _lastWindowChromeStyle;
    private bool _hasBufferedFrozenSnapshot;
    private bool _wasExplicitlyPaused;
    private bool _firstSnapshotFired;
    private bool _startupLoadedOnce;
    private bool _useOverlayDrawer;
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
        ActiveThemeOverride = themeOverride;
        ActiveLanguageOverride = !string.IsNullOrWhiteSpace(languageOverride) ? languageOverride.Trim() : null;
        _lastAppliedTheme = ActiveThemeOverride ?? settings.Current.Theme;
        _lastAppliedLanguage = ActiveLanguageOverride ?? settings.Current.Language;

        IsElevated = _capabilities.PrivilegeLevel == PrivilegeLevel.Elevated;
        IsMacOs = OperatingSystem.IsMacOS();
        AlwaysOnTop = settings.Current.AlwaysOnTop;
        IsNavPaneExpanded = settings.Current.NavPaneExpanded;
        UpdateDensityHeights();

        NavItems =
        [
            new NavItemViewModel(NavPage.Processes, "Str.Nav.Processes", "Icon.Processes.Regular", "Icon.Processes.Filled", "1"),
            new NavItemViewModel(NavPage.Performance, "Str.Nav.Performance", "Icon.Performance.Regular", "Icon.Performance.Filled", "2"),
            new NavItemViewModel(NavPage.AppHistory, "Str.Nav.AppHistory", "Icon.AppHistory.Regular", "Icon.AppHistory.Filled", "3"),
            new NavItemViewModel(NavPage.StartupApps, "Str.Nav.StartupApps", "Icon.Startup.Regular", "Icon.Startup.Filled", "4"),
            new NavItemViewModel(NavPage.Users, "Str.Nav.Users", "Icon.Users.Regular", "Icon.Users.Filled", "5"),
            new NavItemViewModel(NavPage.Details, "Str.Nav.Details", "Icon.Details.Regular", "Icon.Details.Filled", "6"),
            new NavItemViewModel(NavPage.Services, "Str.Nav.Services", "Icon.Services.Regular", "Icon.Services.Filled", "7"),
        ];
        SettingsNavItem = new NavItemViewModel(NavPage.Settings, "Str.Nav.Settings", "Icon.Settings.Regular", "Icon.Settings.Filled", ",");

        ProcessesVm = new ProcessesViewModel(this);
        PerformanceVm = new PerformanceViewModel(this);
        AppHistoryVm = new AppHistoryViewModel(this);
        StartupAppsVm = new StartupAppsViewModel(this);
        UsersVm = new UsersViewModel(this);
        DetailsVm = new DetailsViewModel(this);
        ServicesVm = new ServicesViewModel(this);
        SettingsVm = new SettingsViewModel(this);

        NavPage startPage = initialPageOverride ?? ParsePageName(settings.Current.DefaultStartPage);
        SelectedPage = startPage;
        SyncNavigationSelection();
        UpdateSearchAvailability();
        UpdatePauseState();

        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        NativeIconProvider.IconsUpdated += OnNativeIconsUpdated;
    }

    public ICoreClient CoreClient => _coreClient;
    public SettingsService Settings => _settings;
    public AppHistoryStore AppHistory => _appHistory;
    public PlatformCapabilities Capabilities => _capabilities;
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
    public event Action? RequestOpenRunNewTaskDialog;
    public event Action<ProcessInfo>? RequestOpenProcessPropertiesDialog;
    public event Func<ConfirmDialogRequest, Task<ConfirmDialogResult>>? ConfirmDialogHandler;
    public event Func<ProcessInfo, uint, Task<ulong?>>? AffinityDialogHandler;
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

    public double TitleTextOpacity => IsWindowActive ? 1.0 : 0.55;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MaximizeRestoreTooltip))]
    private bool _isMaximized;

    public string MaximizeRestoreTooltip => IsMaximized
        ? LocalizationService.Instance.GetString("Str.Window.Restore", "Restore down")
        : LocalizationService.Instance.GetString("Str.Window.Maximize", "Maximize");

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private bool _isSearchEnabled = true;

    [ObservableProperty]
    private string _searchPlaceholder = string.Empty;

    [ObservableProperty]
    private bool _isCtrlFreezeActive;

    [ObservableProperty]
    private bool _isExplicitlyPaused;

    [ObservableProperty]
    private bool _showPausedBadge;

    [ObservableProperty]
    private string _pausedBadgeText = string.Empty;

    [ObservableProperty]
    private bool _alwaysOnTop;

    [ObservableProperty]
    private double _rowHeight = 28;

    [ObservableProperty]
    private double _childRowHeight = 22;

    [ObservableProperty]
    private double _detailsRowHeight = 24;

    [ObservableProperty]
    private bool _bannerVisible;

    [ObservableProperty]
    private string _bannerSeverity = "info";

    [ObservableProperty]
    private string _bannerTitle = string.Empty;

    [ObservableProperty]
    private string _bannerMessage = string.Empty;

    [ObservableProperty]
    private string _hostSubtitleText = string.Empty;

    [ObservableProperty]
    private UpdateSpeedOption _currentUpdateSpeed = UpdateSpeedOption.Normal;

    partial void OnSelectedPageChanged(NavPage value)
    {
        SyncNavigationSelection();
        UpdateSearchAvailability();
        IsOverlayDrawerOpen = false;

        // Re-apply latest search query to newly selected page
        PropagateSearchToActivePage(SearchQuery);

        // Immediately trigger a refresh when switching to demand-loaded tabs (Startup, Users, Services, Details)
        if (value is NavPage.StartupApps or NavPage.Users or NavPage.Services or NavPage.Details)
        {
            _ = RequestImmediateRefreshAsync();
        }
        else if (value == NavPage.AppHistory)
        {
            AppHistoryVm.Refresh();
        }
    }

    partial void OnSearchQueryChanged(string value)
    {
        _searchDebounceCts?.Cancel();
        _searchDebounceCts?.Dispose();
        var cts = new CancellationTokenSource();
        _searchDebounceCts = cts;

        if (string.IsNullOrEmpty(value))
        {
            PropagateSearchToActivePage(string.Empty);
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(75, cts.Token).ConfigureAwait(false);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (!cts.IsCancellationRequested)
                    {
                        PropagateSearchToActivePage(value);
                    }
                });
            }
            catch (OperationCanceledException)
            {
                // Debounced
            }
        });
    }

    public void StartPolling()
    {
        if (_pollingTask is not null || _disposed)
        {
            return;
        }

        _pollingCts = new CancellationTokenSource();
        _pollingTask = RunPollingLoopAsync(_pollingCts.Token);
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
        ProcessesVm.RefreshVisualThemeOrLocalization();
        PerformanceVm.UpdateThemeColors();
        UsersVm.RefreshVisualThemeOrLocalization();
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

    [RelayCommand]
    private void SelectNavPage(NavPage page) => NavigateToPage(page);

    [RelayCommand]
    private void ClearSearch() => SearchQuery = string.Empty;

    [RelayCommand]
    private void DismissNotification() => BannerVisible = false;

    [RelayCommand]
    private void OpenRunNewTask() => OpenRunNewTaskDialog();

    [RelayCommand]
    private async Task RefreshNowAsync() => await RequestImmediateRefreshAsync();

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

    public void NavigateToPage(NavPage page)
    {
        SelectedPage = page;
    }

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

    public async Task CopyToClipboardAsync(string text, string? feedbackMessage = null)
    {
        if (ClipboardCopyHandler is not null)
        {
            await ClipboardCopyHandler.Invoke(text);
        }

        if (!string.IsNullOrWhiteSpace(feedbackMessage))
        {
            ShowNotification("success", LocalizationService.Instance.GetString("Str.Cmd.Copy", "Copy"), feedbackMessage);
        }
    }

    public void ShowNotification(string severity, string title, string message)
    {
        Dispatcher.UIThread.Post(() =>
        {
            BannerSeverity = severity;
            BannerTitle = title;
            BannerMessage = message;
            BannerVisible = true;
        });
    }

    public async Task RequestImmediateRefreshAsync()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            SamplingMask mask = ComputeSamplingMask(forceFullForActivePage: true);
            SystemSnapshot snapshot = await _coreClient.SampleAsync(mask).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() => ApplySnapshot(snapshot, bypassCtrlFreeze: true));
        }
        catch (OperationCanceledException)
        {
            // Ignore
        }
        catch (Exception ex)
        {
            ShowNotification("error", "Telemetry refresh", ex.Message);
        }
    }

    public void ClearThemeOverride() => ActiveThemeOverride = null;

    public void ClearLanguageOverride() => ActiveLanguageOverride = null;

    public void NotifyAppHistoryCleared() => AppHistoryVm.ClearAndRefresh();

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

            var payload = new
            {
                exportedAtUtc = DateTimeOffset.UtcNow,
                version = SettingsVm.VersionText,
                abiVersion = SettingsVm.AbiVersionText,
                dotnetRuntime = Environment.Version.ToString(),
                osDescription = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                capabilities = _capabilities,
                settings = new
                {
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
                    _settings.Current.HideWhenMinimized,
                },
                latestSnapshotSummary = _latestSnapshot is { } snap
                    ? new
                    {
                        snap.Host.Platform,
                        snap.Host.Arch,
                        snap.Host.OsName,
                        snap.Host.OsVersion,
                        snap.Host.CpuModel,
                        processCount = snap.Processes.Count,
                        diskCount = snap.Disks.Count,
                        networkCount = snap.Networks.Count,
                        gpuCount = snap.Gpus.Count,
                        startupAppCount = snap.StartupApps.Count,
                        serviceCount = snap.Services.Count,
                        userCount = snap.Users.Count,
                    }
                    : null,
            };

            string json = System.Text.Json.JsonSerializer.Serialize(
                payload,
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(outPath, json);
            ShellLauncher.OpenFileLocation(outPath);
            ShowNotification("success", title, $"Saved diagnostics bundle: {outPath}");
        }
        catch (Exception ex)
        {
            ShowNotification("error", title, ex.Message);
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

        ProcessesVm.RefreshVisualThemeOrLocalization();
        UsersVm.RefreshVisualThemeOrLocalization();
        DetailsVm.RefreshLocalization();
        PerformanceVm.UpdateThemeColors();
        AppHistoryVm.ShowAllProcesses = s.ShowHistoryForAllProcesses;
        SettingsVm.LoadFromSettings();

        // Wake polling loop immediately so new interval takes effect
        TaskCompletionSource<bool> prev = Interlocked.Exchange(
            ref _speedSignal,
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));
        prev.TrySetResult(true);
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

    private SamplingMask ComputeSamplingMask(bool forceFullForActivePage = false)
    {
        SamplingMask mask =
            SamplingMask.SystemSummary |
            SamplingMask.CpuCores |
            SamplingMask.Memory |
            SamplingMask.Disks |
            SamplingMask.Networks |
            SamplingMask.Gpus |
            SamplingMask.Processes;

        switch (SelectedPage)
        {
            case NavPage.Details:
                mask |= SamplingMask.ProcessDetails;
                break;
            case NavPage.StartupApps:
                mask |= SamplingMask.StartupApps;
                break;
            case NavPage.Users:
                mask |= SamplingMask.Users;
                break;
            case NavPage.Services:
                mask |= SamplingMask.Services;
                break;
        }

        if (forceFullForActivePage && !_startupLoadedOnce && SelectedPage == NavPage.StartupApps)
        {
            mask |= SamplingMask.StartupApps;
        }

        return mask;
    }

    private async Task RunPollingLoopAsync(CancellationToken ct)
    {
        try
        {
            // Initial sample(s) immediately so UI is populated with live deltas on startup
            bool isLiveNative = _coreClient is NativeCoreClient;
            SamplingMask initialMask = ComputeSamplingMask(forceFullForActivePage: true) | SamplingMask.ProcessDetails;

            SystemSnapshot first = await _coreClient.SampleAsync(initialMask, ct).ConfigureAwait(false);
            if (isLiveNative)
            {
                // Establish CPU/Disk/Net monotonic delta baseline quickly (200ms) for live OS telemetry
                await Task.Delay(200, ct).ConfigureAwait(false);
                SystemSnapshot second = await _coreClient.SampleAsync(initialMask, ct).ConfigureAwait(false);
                await Dispatcher.UIThread.InvokeAsync(() => ApplySnapshot(second, bypassCtrlFreeze: true));
            }
            else
            {
                await Dispatcher.UIThread.InvokeAsync(() => ApplySnapshot(first, bypassCtrlFreeze: true));
            }

            while (!ct.IsCancellationRequested)
            {
                TimeSpan interval = _settings.Current.GetRefreshInterval();
                if (interval == Timeout.InfiniteTimeSpan)
                {
                    _wasExplicitlyPaused = true;
                    Task waitSignal = _speedSignal.Task;
                    await waitSignal.WaitAsync(ct).ConfigureAwait(false);
                    continue;
                }

                if (_wasExplicitlyPaused)
                {
                    _wasExplicitlyPaused = false;
                }

                Task delayTask = Task.Delay(interval, ct);
                Task signalTask = _speedSignal.Task;
                await Task.WhenAny(delayTask, signalTask).ConfigureAwait(false);
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                if (_settings.Current.UpdateSpeed == UpdateSpeedOption.Paused)
                {
                    continue;
                }

                SamplingMask mask = ComputeSamplingMask();
                SystemSnapshot snap = await _coreClient.SampleAsync(mask, ct).ConfigureAwait(false);
                await Dispatcher.UIThread.InvokeAsync(() => ApplySnapshot(snap, bypassCtrlFreeze: false));
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown
        }
        catch (ObjectDisposedException)
        {
            // Normal shutdown
        }
        catch (Exception ex)
        {
            ShowNotification("error", "Telemetry sampler stopped", ex.Message);
        }
    }

    private void ApplySnapshot(SystemSnapshot snapshot, bool bypassCtrlFreeze)
    {
        _latestSnapshot = snapshot;

        if (snapshot.StartupApps.Count > 0)
        {
            _startupLoadedOnce = true;
        }

        HostSubtitleText = $"{snapshot.Host.Hostname} · {snapshot.Host.OsName} {snapshot.Host.OsVersion}";

        // Always update Performance 60s ring buffers & AppHistory even during momentary Ctrl-hold freeze!
        PerformanceVm.UpdateSnapshot(snapshot);
        AccumulateAppHistory(snapshot);

        if (IsCtrlFreezeActive && !bypassCtrlFreeze)
        {
            _hasBufferedFrozenSnapshot = true;
        }
        else
        {
            ApplyTableSnapshot(snapshot);
        }

        if (!_firstSnapshotFired)
        {
            _firstSnapshotFired = true;
            FirstSnapshotApplied?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ApplyTableSnapshot(SystemSnapshot snapshot)
    {
        ProcessesVm.UpdateSnapshot(snapshot);
        DetailsVm.UpdateSnapshot(snapshot);

        if (snapshot.IncludeMask.HasFlag(SamplingMask.StartupApps) || snapshot.StartupApps.Count > 0)
        {
            StartupAppsVm.UpdateSnapshot(snapshot);
        }

        if (snapshot.IncludeMask.HasFlag(SamplingMask.Users) || snapshot.Users.Count > 0)
        {
            UsersVm.UpdateSnapshot(snapshot);
        }

        if (snapshot.IncludeMask.HasFlag(SamplingMask.Services) || snapshot.Services.Count > 0)
        {
            ServicesVm.UpdateSnapshot(snapshot);
        }

        if (SelectedPage == NavPage.AppHistory)
        {
            AppHistoryVm.Refresh();
        }
    }

    private void AccumulateAppHistory(SystemSnapshot snapshot)
    {
        // Never fabricate usage on the initial baseline tick or across sleep/pause discontinuities.
        if (snapshot.ElapsedMs == 0 || snapshot.GapDetected)
        {
            return;
        }

        double elapsedSec = Math.Min(30.0, snapshot.ElapsedMs / 1000.0);

        var activeKeys = new HashSet<(uint, ulong)>(snapshot.Processes.Count);
        foreach (ProcessInfo proc in snapshot.Processes)
        {
            var id = (proc.Pid, proc.StartTimeNs);
            activeKeys.Add(id);

            double deltaCpuSec = 0;
            if (proc.CpuTimeMs.IsAvailable)
            {
                ulong curMs = proc.CpuTimeMs.Value;
                if (_prevProcessCpuMs.TryGetValue(id, out ulong prevMs) && curMs >= prevMs)
                {
                    deltaCpuSec = (curMs - prevMs) / 1000.0;
                }
                else if (proc.CpuPct.IsAvailable && proc.CpuPct.Value > 0)
                {
                    deltaCpuSec = (proc.CpuPct.Value / 100.0) * elapsedSec * Math.Max(1U, snapshot.Cpu.LogicalCores);
                }

                _prevProcessCpuMs[id] = curMs;
            }
            else if (proc.CpuPct.IsAvailable && proc.CpuPct.Value > 0)
            {
                deltaCpuSec = (proc.CpuPct.Value / 100.0) * elapsedSec * Math.Max(1U, snapshot.Cpu.LogicalCores);
            }

            long deltaDisk = 0;
            if (proc.DiskReadBytesPerSec.IsAvailable) deltaDisk += (long)(proc.DiskReadBytesPerSec.Value * elapsedSec);
            if (proc.DiskWriteBytesPerSec.IsAvailable) deltaDisk += (long)(proc.DiskWriteBytesPerSec.Value * elapsedSec);

            long deltaNet = 0;
            if (proc.NetRxBytesPerSec.IsAvailable) deltaNet += (long)(proc.NetRxBytesPerSec.Value * elapsedSec);
            if (proc.NetTxBytesPerSec.IsAvailable) deltaNet += (long)(proc.NetTxBytesPerSec.Value * elapsedSec);

            string appKey = !string.IsNullOrWhiteSpace(proc.GroupKey) ? proc.GroupKey : proc.Name;
            string displayName = !string.IsNullOrWhiteSpace(proc.DisplayName) ? proc.DisplayName : proc.Name;

            _appHistory.AccumulateSample(
                appKey,
                displayName,
                proc.Publisher ?? string.Empty,
                isGuiApp: proc.Tier == ProcessTier.App,
                deltaCpuSec,
                deltaNet,
                deltaDisk,
                proc.ExePath);
        }

        if (_prevProcessCpuMs.Count > activeKeys.Count * 2 + 128)
        {
            foreach (var k in _prevProcessCpuMs.Keys.ToList())
            {
                if (!activeKeys.Contains(k))
                {
                    _prevProcessCpuMs.Remove(k);
                }
            }
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (now - _lastHistoryFlushUtc >= TimeSpan.FromSeconds(30))
        {
            _lastHistoryFlushUtc = now;
            _ = Task.Run(() =>
            {
                try
                {
                    _appHistory.Flush();
                }
                catch (Exception)
                {
                    // Best-effort periodic flush
                }
            });
        }
    }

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
        var loc = LocalizationService.Instance;
        IsExplicitlyPaused = _settings.Current.UpdateSpeed == UpdateSpeedOption.Paused;
        ShowPausedBadge = IsCtrlFreezeActive || IsExplicitlyPaused;
        PausedBadgeText = IsCtrlFreezeActive
            ? loc.GetString("Str.App.PausedCtrlBadge", "Paused (Ctrl)")
            : loc.GetString("Str.App.PausedBadge", "Paused");
    }

    private void UpdateDensityHeights()
    {
        bool compact = _settings.Current.Density == RowDensityOption.Compact;
        RowHeight = compact ? 22 : 28;
        ChildRowHeight = compact ? 20 : 22;
        DetailsRowHeight = compact ? 19 : 22;
    }

    private void OnNativeIconsUpdated()
    {
        if (_disposed)
        {
            return;
        }

        ProcessesVm.RefreshIcons();
        DetailsVm.RefreshIcons();
        StartupAppsVm.RefreshIcons();
        UsersVm.RefreshIcons();
        AppHistoryVm.RefreshIcons();
    }

    private void PropagateSearchToActivePage(string query)
    {
        ProcessesVm.SetSearchQuery(query);
        AppHistoryVm.SetSearchQuery(query);
        StartupAppsVm.SetSearchQuery(query);
        UsersVm.SetSearchQuery(query);
        DetailsVm.SetSearchQuery(query);
        ServicesVm.SetSearchQuery(query);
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

            ProcessesVm.RefreshVisualThemeOrLocalization();
            PerformanceVm.RefreshLocalization();
            AppHistoryVm.Refresh();
            StartupAppsVm.RefreshLocalization();
            UsersVm.RefreshVisualThemeOrLocalization();
            DetailsVm.RefreshLocalization();
            ServicesVm.RefreshLocalization();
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
        NativeIconProvider.IconsUpdated -= OnNativeIconsUpdated;
        AppHistoryVm.Dispose();
        _searchDebounceCts?.Cancel();
        _searchDebounceCts?.Dispose();
        _pollingCts?.Cancel();
        _pollingCts?.Dispose();
        _speedSignal.TrySetCanceled();
    }
}
