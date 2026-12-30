using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views.Dialogs;

public partial class ProcessPropertiesDialog : Window
{
    private readonly string? _exePath;

    public ProcessPropertiesDialog()
    {
        InitializeComponent();
        WindowPlatformHelper.ApplyPlatformRenderingDefaults(this);
    }

    public ProcessPropertiesDialog(ProcessInfo proc, PlatformId platform) : this()
    {
        _exePath = proc.ExePath;
        string displayName = string.IsNullOrWhiteSpace(proc.DisplayName) ? proc.Name : proc.DisplayName;
        Title = $"{displayName} — {LocalizationService.Instance.GetString("Str.Cmd.Properties", "Properties")}";
        ProcessTitleText.Text = displayName;
        ProcessSubtitleText.Text = !string.IsNullOrWhiteSpace(proc.GroupKey) &&
                                   !string.Equals(proc.GroupKey, proc.Name, StringComparison.OrdinalIgnoreCase)
            ? $"{proc.Name} · {proc.GroupKey}"
            : proc.Name;

        PidValue.Text = proc.Pid.ToString(CultureInfo.CurrentUICulture);
        ParentPidValue.Text = proc.ParentPid?.ToString(CultureInfo.CurrentUICulture) ?? MetricFormatter.UnavailableDash;
        StatusValue.Text = PlatformFormatter.FormatProcessStatus(proc.Status);
        UserValue.Text = string.IsNullOrWhiteSpace(proc.User) ? MetricFormatter.UnavailableDash : proc.User;
        ArchValue.Text = PlatformFormatter.FormatArchitecture(proc.Arch);
        PriorityValue.Text = PlatformFormatter.FormatPriority(proc.PriorityRaw, platform);
        ElevatedValue.Text = proc.IsElevated.IsAvailable
            ? (proc.IsElevated.Value
                ? LocalizationService.Instance.GetString("Str.Status.Yes", "Yes")
                : LocalizationService.Instance.GetString("Str.Status.No", "No"))
            : MetricFormatter.UnavailableDash;

        CpuValue.Text = PlatformFormatter.FormatMetricPercent(proc.CpuPct).Text;
        CpuTimeValue.Text = proc.CpuTimeMs.IsAvailable
            ? PlatformFormatter.FormatCpuTime(proc.CpuTimeMs.Value)
            : MetricFormatter.UnavailableDash;
        MemoryValue.Text = PlatformFormatter.FormatMetricBytes(proc.MemoryWorkingBytes).Text;
        VirtualValue.Text = PlatformFormatter.FormatMetricBytes(proc.MemoryVirtualBytes).Text;
        ThreadsValue.Text = PlatformFormatter.FormatMetricCount(proc.ThreadCount).Text;

        ExePathValue.Text = string.IsNullOrWhiteSpace(proc.ExePath) ? MetricFormatter.UnavailableDash : proc.ExePath;
        CmdLineValue.Text = string.IsNullOrWhiteSpace(proc.CommandLine) ? MetricFormatter.UnavailableDash : proc.CommandLine;
        bool hasPath = !string.IsNullOrWhiteSpace(_exePath);
        OpenLocationBtn.IsEnabled = hasPath;
        FilePropertiesBtn.IsVisible = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();
        FilePropertiesBtn.IsEnabled = hasPath;
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        WindowPlatformHelper.DisableMinimizeMaximizeButtons(this);
    }

    private void OnFilePropertiesClick(object? sender, RoutedEventArgs e)
    {
        (bool ok, string msg) = ShellLauncher.OpenFileProperties(_exePath);
        if (!ok && Owner?.DataContext is MainWindowViewModel mainVm)
        {
            mainVm.ShowNotification(
                "warning",
                LocalizationService.Instance.GetString("Str.Cmd.Properties", "Properties"),
                msg);
        }
    }

    private void OnOpenLocationClick(object? sender, RoutedEventArgs e)
    {
        (bool ok, string msg) = ShellLauncher.OpenFileLocation(_exePath);
        if (!ok && Owner?.DataContext is MainWindowViewModel mainVm)
        {
            mainVm.ShowNotification(
                "warning",
                LocalizationService.Instance.GetString("Str.Cmd.OpenFileLocation", "Open file location"),
                msg);
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        Close();
    }
}
