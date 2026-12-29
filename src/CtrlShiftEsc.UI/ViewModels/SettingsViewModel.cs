using System.Collections.ObjectModel;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;
using CtrlShiftEsc.UI.Services;

namespace CtrlShiftEsc.UI.ViewModels;

public interface ISettingChoice
{
    string Label { get; }
}

public sealed record SettingChoice<T>(T Value, string Label) : ISettingChoice;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly IUiInteractionHost _host;
    private bool _suppressSave;

    public SettingsViewModel(IUiInteractionHost host)
    {
        _host = host;
        RefreshLocalizedChoices();
        LoadFromSettings();
    }

    public bool ShowWindowChromeOption => !OperatingSystem.IsWindows();

    public ObservableCollection<SettingChoice<string>> StartPageChoices { get; } = [];
    public ObservableCollection<SettingChoice<UpdateSpeedOption>> UpdateSpeedChoices { get; } = [];
    public ObservableCollection<SettingChoice<AppThemeOption>> ThemeChoices { get; } = [];
    public ObservableCollection<SettingChoice<string>> LanguageChoices { get; } = [];
    public ObservableCollection<SettingChoice<RowDensityOption>> DensityChoices { get; } = [];
    public ObservableCollection<SettingChoice<HeatmapPaletteOption>> HeatmapChoices { get; } = [];
    public ObservableCollection<SettingChoice<WindowChromeStyleOption>> WindowChromeChoices { get; } = [];
    public ObservableCollection<string> LogLevelChoices { get; } = ["Error", "Warn", "Info", "Debug"];

    [ObservableProperty] private SettingChoice<string>? _selectedStartPage;
    [ObservableProperty] private SettingChoice<UpdateSpeedOption>? _selectedUpdateSpeed;
    [ObservableProperty] private bool _alwaysOnTop;
    [ObservableProperty] private bool _minimizeOnUse;
    [ObservableProperty] private bool _hideWhenMinimized;
    [ObservableProperty] private SettingChoice<AppThemeOption>? _selectedTheme;
    [ObservableProperty] private SettingChoice<string>? _selectedLanguage;
    [ObservableProperty] private SettingChoice<RowDensityOption>? _selectedDensity;
    [ObservableProperty] private SettingChoice<HeatmapPaletteOption>? _selectedHeatmap;
    [ObservableProperty] private SettingChoice<WindowChromeStyleOption>? _selectedWindowChrome;
    [ObservableProperty] private bool _showFullAccountName;
    [ObservableProperty] private bool _showHistoryForAllProcesses;
    [ObservableProperty] private bool _confirmEndCriticalProcess;
    [ObservableProperty] private bool _confirmEfficiencyMode;
    [ObservableProperty] private string _selectedLogLevel = "Warn";

    [ObservableProperty] private bool _isWindowManagementExpanded = true;
    [ObservableProperty] private bool _isOtherOptionsExpanded = true;

    [ObservableProperty] private string _versionText = string.Empty;
    [ObservableProperty] private string _platformSummaryText = string.Empty;
    [ObservableProperty] private string _abiVersionText = string.Empty;
    [ObservableProperty] private string _settingsFilePath = string.Empty;

    public void LoadFromSettings()
    {
        _suppressSave = true;
        try
        {
            AppSettings s = _host.Settings.Current;
            AppThemeOption effectiveTheme = _host.ActiveThemeOverride ?? s.Theme;
            string effectiveLang = !string.IsNullOrWhiteSpace(_host.ActiveLanguageOverride)
                ? _host.ActiveLanguageOverride
                : s.Language;

            SelectedStartPage = StartPageChoices.FirstOrDefault(c => string.Equals(c.Value, s.DefaultStartPage, StringComparison.OrdinalIgnoreCase)) ?? StartPageChoices.FirstOrDefault();
            SelectedUpdateSpeed = UpdateSpeedChoices.FirstOrDefault(c => c.Value == s.UpdateSpeed) ?? UpdateSpeedChoices.FirstOrDefault();
            AlwaysOnTop = s.AlwaysOnTop;
            MinimizeOnUse = s.MinimizeOnUse;
            HideWhenMinimized = s.HideWhenMinimized;
            SelectedTheme = ThemeChoices.FirstOrDefault(c => c.Value == effectiveTheme) ?? ThemeChoices.FirstOrDefault();
            SelectedLanguage = ResolveLanguageChoice(effectiveLang);
            SelectedDensity = DensityChoices.FirstOrDefault(c => c.Value == s.Density) ?? DensityChoices.FirstOrDefault();
            SelectedHeatmap = HeatmapChoices.FirstOrDefault(c => c.Value == s.HeatmapPalette) ?? HeatmapChoices.FirstOrDefault();
            SelectedWindowChrome = WindowChromeChoices.FirstOrDefault(c => c.Value == s.WindowChromeStyle) ?? WindowChromeChoices.FirstOrDefault();
            ShowFullAccountName = s.ShowFullAccountName;
            ShowHistoryForAllProcesses = s.ShowHistoryForAllProcesses;
            ConfirmEndCriticalProcess = s.ConfirmEndCriticalProcess;
            ConfirmEfficiencyMode = s.ConfirmEfficiencyMode;
            SelectedLogLevel = LogLevelChoices.Contains(s.LogLevel) ? s.LogLevel : "Warn";

            Version? ver = Assembly.GetExecutingAssembly().GetName().Version;
            VersionText = $"CtrlShiftEsc {(ver is not null ? $"{ver.Major}.{ver.Minor}.{ver.Build}" : "0.1.0")}";
            uint abi = _host.CoreClient.AbiVersion;
            AbiVersionText = $"Core ABI v{abi >> 16}.{abi & 0xFFFF}";
            PlatformSummaryText = FormatPlatformSummary(_host.Capabilities);
            SettingsFilePath = _host.Settings.SettingsPath;
        }
        finally
        {
            _suppressSave = false;
        }
    }

    private static string FormatPlatformSummary(Managed.Models.PlatformCapabilities caps)
    {
        string osName = caps.Platform switch
        {
            Managed.Models.PlatformId.Windows => "Windows",
            Managed.Models.PlatformId.MacOs => "macOS",
            Managed.Models.PlatformId.Linux => "Linux",
            _ => caps.Platform.ToString(),
        };
        string archName = caps.Arch switch
        {
            Managed.Models.ArchId.Aarch64 => "ARM64",
            Managed.Models.ArchId.X86_64 => "x64",
            Managed.Models.ArchId.X86 => "x86",
            _ => caps.Arch.ToString(),
        };
        string svcName = caps.ServicesBackend switch
        {
            Managed.Models.ServicesBackendKind.WindowsScm => "SCM",
            Managed.Models.ServicesBackendKind.MacOsLaunchd => "launchd",
            Managed.Models.ServicesBackendKind.LinuxSystemd => "systemd",
            _ => caps.ServicesBackend.ToString(),
        };
        return caps.PrivilegeLevel == Managed.Models.PrivilegeLevel.Elevated
            ? $"{osName} ({archName}) · {svcName} · {LocalizationService.Instance.GetString("Str.App.ElevatedBadge", "Elevated")}"
            : $"{osName} ({archName}) · {svcName}";
    }

    public void RefreshLocalizedChoices()
    {
        _suppressSave = true;
        try
        {
            var loc = LocalizationService.Instance;
            AppSettings s = _host.Settings.Current;
            AppThemeOption effectiveTheme = _host.ActiveThemeOverride ?? s.Theme;
            string effectiveLang = !string.IsNullOrWhiteSpace(_host.ActiveLanguageOverride)
                ? _host.ActiveLanguageOverride
                : s.Language;

            StartPageChoices.Clear();
            StartPageChoices.Add(new("processes", loc.GetString("Str.Nav.Processes", "Processes")));
            StartPageChoices.Add(new("performance", loc.GetString("Str.Nav.Performance", "Performance")));
            StartPageChoices.Add(new("app-history", loc.GetString("Str.Nav.AppHistory", "App history")));
            StartPageChoices.Add(new("startup", loc.GetString("Str.Nav.StartupApps", "Startup apps")));
            StartPageChoices.Add(new("users", loc.GetString("Str.Nav.Users", "Users")));
            StartPageChoices.Add(new("details", loc.GetString("Str.Nav.Details", "Details")));
            StartPageChoices.Add(new("services", loc.GetString("Str.Nav.Services", "Services")));

            UpdateSpeedChoices.Clear();
            UpdateSpeedChoices.Add(new(UpdateSpeedOption.High, loc.GetString("Str.Cmd.SpeedHigh", "High (0.5s)")));
            UpdateSpeedChoices.Add(new(UpdateSpeedOption.Normal, loc.GetString("Str.Cmd.SpeedNormal", "Normal (1.0s)")));
            UpdateSpeedChoices.Add(new(UpdateSpeedOption.Low, loc.GetString("Str.Cmd.SpeedLow", "Low (4.0s)")));
            UpdateSpeedChoices.Add(new(UpdateSpeedOption.Paused, loc.GetString("Str.Cmd.SpeedPaused", "Paused")));

            ThemeChoices.Clear();
            ThemeChoices.Add(new(AppThemeOption.System, loc.GetString("Str.Settings.ThemeSystem", "Use system setting")));
            ThemeChoices.Add(new(AppThemeOption.Light, loc.GetString("Str.Settings.ThemeLight", "Light")));
            ThemeChoices.Add(new(AppThemeOption.Dark, loc.GetString("Str.Settings.ThemeDark", "Dark")));

            LanguageChoices.Clear();
            LanguageChoices.Add(new("system", loc.GetString("Str.Settings.LanguageSystem", "Use system language")));
            LanguageChoices.Add(new("en", loc.GetString("Str.Settings.LanguageEnglish", "English")));
            LanguageChoices.Add(new("zh-CN", loc.GetString("Str.Settings.LanguageZhCn", "简体中文")));
            LanguageChoices.Add(new("zh-TW", loc.GetString("Str.Settings.LanguageZhTw", "繁體中文")));
            LanguageChoices.Add(new("ja-JP", loc.GetString("Str.Settings.LanguageJaJp", "日本語")));
            LanguageChoices.Add(new("ko-KR", loc.GetString("Str.Settings.LanguageKoKr", "한국어")));
            LanguageChoices.Add(new("de-DE", loc.GetString("Str.Settings.LanguageDeDe", "Deutsch")));
            LanguageChoices.Add(new("fr-FR", loc.GetString("Str.Settings.LanguageFrFr", "Français")));
            LanguageChoices.Add(new("es-ES", loc.GetString("Str.Settings.LanguageEsEs", "Español")));

            DensityChoices.Clear();
            DensityChoices.Add(new(RowDensityOption.Default, loc.GetString("Str.Settings.DensityDefault", "Default (28px)")));
            DensityChoices.Add(new(RowDensityOption.Compact, loc.GetString("Str.Settings.DensityCompact", "Compact (22px)")));

            HeatmapChoices.Clear();
            HeatmapChoices.Add(new(HeatmapPaletteOption.ClassicAmber, loc.GetString("Str.Settings.HeatmapAmber", "Classic amber")));
            HeatmapChoices.Add(new(HeatmapPaletteOption.SystemAccent, loc.GetString("Str.Settings.HeatmapAccent", "System accent (Win11)")));

            WindowChromeChoices.Clear();
            WindowChromeChoices.Add(new(WindowChromeStyleOption.Windows11, loc.GetString("Str.Settings.ChromeWindows11", "Windows 11")));
            WindowChromeChoices.Add(new(WindowChromeStyleOption.Native, loc.GetString("Str.Settings.ChromeNative", "Native platform")));

            SelectedStartPage = StartPageChoices.FirstOrDefault(c => string.Equals(c.Value, s.DefaultStartPage, StringComparison.OrdinalIgnoreCase)) ?? StartPageChoices[0];
            SelectedUpdateSpeed = UpdateSpeedChoices.FirstOrDefault(c => c.Value == s.UpdateSpeed) ?? UpdateSpeedChoices[1];
            SelectedTheme = ThemeChoices.FirstOrDefault(c => c.Value == effectiveTheme) ?? ThemeChoices[0];
            SelectedLanguage = ResolveLanguageChoice(effectiveLang);
            SelectedDensity = DensityChoices.FirstOrDefault(c => c.Value == s.Density) ?? DensityChoices[0];
            SelectedHeatmap = HeatmapChoices.FirstOrDefault(c => c.Value == s.HeatmapPalette) ?? HeatmapChoices[0];
            SelectedWindowChrome = WindowChromeChoices.FirstOrDefault(c => c.Value == s.WindowChromeStyle) ?? WindowChromeChoices[0];
            PlatformSummaryText = FormatPlatformSummary(_host.Capabilities);
        }
        finally
        {
            _suppressSave = false;
        }
    }

    private SettingChoice<string>? ResolveLanguageChoice(string language)
    {
        string normalized = LocalizationService.NormalizePreference(language);
        return LanguageChoices.FirstOrDefault(
            c => string.Equals(c.Value, normalized, StringComparison.OrdinalIgnoreCase))
            ?? LanguageChoices.FirstOrDefault();
    }

    partial void OnSelectedStartPageChanged(SettingChoice<string>? value) => Persist(s => { if (value is not null) s.DefaultStartPage = value.Value; });
    partial void OnSelectedUpdateSpeedChanged(SettingChoice<UpdateSpeedOption>? value) => Persist(s => { if (value is not null) s.UpdateSpeed = value.Value; });
    partial void OnAlwaysOnTopChanged(bool value) => Persist(s => s.AlwaysOnTop = value);
    partial void OnMinimizeOnUseChanged(bool value) => Persist(s => s.MinimizeOnUse = value);
    partial void OnHideWhenMinimizedChanged(bool value) => Persist(s => s.HideWhenMinimized = value);
    partial void OnSelectedThemeChanged(SettingChoice<AppThemeOption>? value)
    {
        if (_suppressSave || value is null)
        {
            return;
        }

        _host.ClearThemeOverride();
        Persist(s => s.Theme = value.Value);
    }

    partial void OnSelectedLanguageChanged(SettingChoice<string>? value)
    {
        if (_suppressSave || value is null)
        {
            return;
        }

        _host.ClearLanguageOverride();
        Persist(s => s.Language = value.Value);
    }
    partial void OnSelectedDensityChanged(SettingChoice<RowDensityOption>? value) => Persist(s => { if (value is not null) s.Density = value.Value; });
    partial void OnSelectedHeatmapChanged(SettingChoice<HeatmapPaletteOption>? value) => Persist(s => { if (value is not null) s.HeatmapPalette = value.Value; });
    partial void OnSelectedWindowChromeChanged(SettingChoice<WindowChromeStyleOption>? value) => Persist(s => { if (value is not null) s.WindowChromeStyle = value.Value; });
    partial void OnShowFullAccountNameChanged(bool value) => Persist(s => s.ShowFullAccountName = value);
    partial void OnShowHistoryForAllProcessesChanged(bool value) => Persist(s => s.ShowHistoryForAllProcesses = value);
    partial void OnConfirmEndCriticalProcessChanged(bool value) => Persist(s => s.ConfirmEndCriticalProcess = value);
    partial void OnConfirmEfficiencyModeChanged(bool value) => Persist(s => s.ConfirmEfficiencyMode = value);
    partial void OnSelectedLogLevelChanged(string value) => Persist(s => s.LogLevel = value);

    [RelayCommand]
    private void ToggleWindowManagement() => IsWindowManagementExpanded = !IsWindowManagementExpanded;

    [RelayCommand]
    private void ToggleOtherOptions() => IsOtherOptionsExpanded = !IsOtherOptionsExpanded;

    [RelayCommand]
    private void OpenLogsFolder()
    {
        string dir = SettingsService.GetDefaultDataDirectory();
        (bool ok, string msg) = ShellLauncher.OpenFolder(dir);
        if (!ok)
        {
            _host.ShowNotification("warning", LocalizationService.Instance.GetString("Str.Settings.OpenLogsFolder", "Open logs folder"), msg);
        }
        else
        {
            _host.NotifyMinimizeOnUse();
        }
    }

    [RelayCommand]
    private Task ExportDiagnosticsAsync() => _host.ExportDiagnosticsAsync();

    [RelayCommand]
    private async Task ClearAppHistoryAsync()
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
        _host.NotifyAppHistoryCleared();
        _host.ShowNotification("info", loc.GetString("Str.Settings.ClearAppHistory", "Clear App history database"), "Cleared local App history database.");
    }

    [RelayCommand]
    private async Task RestoreDefaultsAsync()
    {
        var loc = LocalizationService.Instance;
        ConfirmDialogResult res = await _host.ShowConfirmDialogAsync(new ConfirmDialogRequest(
            Title: loc.GetString("Str.Dialog.RestoreDefaults.Title", "Restore default settings?"),
            Body: loc.GetString("Str.Dialog.RestoreDefaults.Body", "All preferences, visible columns, and window bounds will be reset to factory defaults."),
            ConfirmButtonText: loc.GetString("Str.Settings.RestoreDefaults", "Restore defaults"),
            IsDestructive: true));
        if (!res.Confirmed)
        {
            return;
        }

        _host.Settings.RestoreDefaults();
        IsWindowManagementExpanded = true;
        IsOtherOptionsExpanded = true;
        RefreshLocalizedChoices();
        LoadFromSettings();
        _host.NotifyRestoreDefaults();
        _host.ShowNotification("success", loc.GetString("Str.Settings.RestoreDefaults", "Restore defaults"), "Restored default settings.");
    }

    [RelayCommand]
    private async Task CopyVersionInfoAsync()
    {
        string info = $"{VersionText}\n{PlatformSummaryText}\n{AbiVersionText}\n.NET {Environment.Version}";
        await _host.CopyToClipboardAsync(info, "Copied version info to clipboard.");
    }

    private void Persist(Action<AppSettings> mutate)
    {
        if (_suppressSave)
        {
            return;
        }

        mutate(_host.Settings.Current);
        _host.Settings.Save();
        _host.NotifySettingsApplied();
    }
}
