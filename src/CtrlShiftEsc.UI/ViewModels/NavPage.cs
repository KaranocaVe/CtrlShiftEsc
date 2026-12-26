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
    bool RequireCheckBoxToConfirm = false);

public sealed record ConfirmDialogResult(bool Confirmed, bool CheckBoxChecked);

public interface IUiInteractionHost
{
    ICoreClient CoreClient { get; }
    SettingsService Settings { get; }
    AppHistoryStore AppHistory { get; }
    PlatformCapabilities Capabilities { get; }
    bool IsDarkTheme { get; }
    AppThemeOption? ActiveThemeOverride => null;
    string? ActiveLanguageOverride => null;

    void ShowNotification(string severity, string title, string message);
    Task RequestImmediateRefreshAsync();
    void NavigateToPage(NavPage page);
    void NavigateToDetails(uint pid);
    void NavigateToServicesForPid(uint pid);
    void OpenRunNewTaskDialog();
    void OpenProcessPropertiesDialog(ProcessInfo process);
    Task<ConfirmDialogResult> ShowConfirmDialogAsync(ConfirmDialogRequest request);
    Task<ulong?> ShowAffinityDialogAsync(ProcessInfo process, uint logicalCores);
    Task CopyToClipboardAsync(string text, string? feedbackMessage = null);
    void NotifySettingsApplied();
}

public sealed partial class NavItemViewModel : ObservableObject
{
    public NavItemViewModel(NavPage page, string titleKey, string regularIconKey, string filledIconKey, string shortcutHint)
    {
        Page = page;
        TitleKey = titleKey;
        RegularIconKey = regularIconKey;
        FilledIconKey = filledIconKey;
        ShortcutHint = shortcutHint;
        RefreshLocalization();
    }

    public NavPage Page { get; }
    public string TitleKey { get; }
    public string RegularIconKey { get; }
    public string FilledIconKey { get; }
    public string ShortcutHint { get; }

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
