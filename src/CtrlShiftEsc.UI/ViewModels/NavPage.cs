using CommunityToolkit.Mvvm.ComponentModel;
using CtrlShiftEsc.Managed;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;
using CtrlShiftEsc.UI.Services;
using Avalonia.Media;

namespace CtrlShiftEsc.UI.ViewModels;

public enum NavPage
{
    Processes = 0,
    Performance = 1,
    AppHistory = 2,
    StartupApps = 3,
    Users = 4,
    Details = 5,
    Services = 6,
    Settings = 7,
}

public sealed record ConfirmDialogRequest(
    string Title,
    string Body,
    string ConfirmButtonText,
    bool IsDestructive = false,
    string? CheckBoxText = null,
    bool RequireCheckBoxToConfirm = false,
    bool ShowCancelButton = true);

public sealed record ConfirmDialogResult(bool Confirmed, bool CheckBoxChecked);

public sealed record SelectColumnEntry(
    string Key,
    string Label,
    bool IsChecked,
    bool IsMandatory = false,
    bool DefaultChecked = true);

public interface IUiInteractionHost
{
    ICoreClient CoreClient { get; }
    SettingsService Settings { get; }
    AppHistoryStore AppHistory { get; }
    PlatformCapabilities Capabilities { get; }
    bool IsDarkTheme { get; }
    bool IsProcessNetworkTelemetryAvailable => Capabilities.ProcessNetwork;
    AppThemeOption? ActiveThemeOverride => null;
    string? ActiveLanguageOverride => null;

    Task ShowMessageDialogAsync(string title, string message, bool isError = true);
    Task RequestImmediateRefreshAsync();
    void NavigateToPage(NavPage page);
    void NavigateToDetails(uint pid);
    void NavigateToServicesForPid(uint pid);
    void OpenRunNewTaskDialog();
    void OpenProcessPropertiesDialog(ProcessInfo process);
    Task<ConfirmDialogResult> ShowConfirmDialogAsync(ConfirmDialogRequest request);
    Task<ulong?> ShowAffinityDialogAsync(ProcessInfo process, uint logicalCores);
    Task<Dictionary<string, bool>?> ShowSelectColumnsDialogAsync(IReadOnlyList<SelectColumnEntry> columns) =>
        Task.FromResult<Dictionary<string, bool>?>(null);
    Task CopyToClipboardAsync(string text);
    void NotifySettingsApplied();
    void ClearThemeOverride() { }
    void ClearLanguageOverride() { }
    void NotifyRestoreDefaults() { }
    void NotifyAppHistoryCleared() { }
    async Task ClearAppHistoryAsync()
    {
        await AppHistory.ClearHistoryAsync();
        NotifyAppHistoryCleared();
    }
    void NotifyMinimizeOnUse() { }
    Task ExportDiagnosticsAsync() => Task.CompletedTask;
}

public sealed partial class NavItemViewModel : ObservableObject
{
    public NavItemViewModel(NavPage page, string titleKey, string regularIconKey, string shortcutHint)
    {
        Page = page;
        TitleKey = titleKey;
        RegularIconKey = regularIconKey;
        ShortcutHint = shortcutHint;
        RefreshLocalization();
    }

    public NavPage Page { get; }
    public string TitleKey { get; }
    public string RegularIconKey { get; }
    public string ShortcutHint { get; }

    public double IconWidth => Page switch
    {
        NavPage.Processes => 13.0,
        NavPage.Performance => 14.0,
        NavPage.AppHistory => 16.0,
        NavPage.StartupApps => 16.0,
        NavPage.Users => 16.0,
        NavPage.Details => 16.0,
        NavPage.Services => 14.0,
        NavPage.Settings => 14.5,
        _ => 15.0,
    };

    public double IconHeight => Page switch
    {
        NavPage.Processes => 13.0,
        NavPage.Performance => 14.0,
        NavPage.AppHistory => 16.0,
        NavPage.StartupApps => 11.0,
        NavPage.Users => 15.0,
        NavPage.Details => 10.0,
        NavPage.Services => 16.0,
        NavPage.Settings => 15.0,
        _ => 15.0,
    };

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveIcon))]
    private bool _isSelected;

    // Win11 25H2 Taskmgr.exe keeps crisp Regular outlines for all 8 NavigationView icons even when selected.
    public StreamGeometry? ActiveIcon => UiConverters.LookupIcon(RegularIconKey);

    public void RefreshLocalization()
    {
        Title = LocalizationService.Instance.GetString(TitleKey, Page.ToString());
        OnPropertyChanged(nameof(ActiveIcon));
    }
}
