using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CtrlShiftEsc.UI.Helpers;

namespace CtrlShiftEsc.UI.Views.Dialogs;

public partial class AboutDialog : Window
{
    public const string RepositoryUrl = "https://github.com/KaranocaVe/CtrlShiftEsc";

    public AboutDialog() : this(null, null)
    {
    }

    public AboutDialog(string? platformSummary, string? abiSummary)
    {
        InitializeComponent();
        WindowPlatformHelper.ApplyPlatformRenderingDefaults(this);

        string appVersion = ResolveDisplayVersion();
        VersionLineText.Text = string.IsNullOrWhiteSpace(abiSummary)
            ? $"Version {appVersion}"
            : $"Version {appVersion} · {abiSummary}";

        PlatformLineText.Text = !string.IsNullOrWhiteSpace(platformSummary)
            ? platformSummary
            : $"{RuntimeInformation.OSDescription.Trim()} ({RuntimeInformation.ProcessArchitecture})";

        Version? avVer = typeof(Application).Assembly.GetName().Version;
        string avStr = avVer is not null ? $"{avVer.Major}.{avVer.Minor}.{avVer.Build}" : "12";
        RuntimeLineText.Text = $".NET {Environment.Version.Major}.{Environment.Version.Minor}.{Environment.Version.Build} · Avalonia {avStr}";
    }

    internal static string ResolveDisplayVersion()
    {
        Assembly asm = typeof(AboutDialog).Assembly;
        string? infoVer = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVer))
        {
            int plusIdx = infoVer.IndexOf('+');
            return plusIdx > 0 ? infoVer[..plusIdx] : infoVer;
        }

        Version? ver = asm.GetName().Version;
        return ver is not null ? $"{ver.Major}.{ver.Minor}.{ver.Build}" : "0.1.0";
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        WindowPlatformHelper.DisableMinimizeMaximizeButtons(this);
        OkButton.Focus();
    }

    private void OnGitHubClick(object? sender, RoutedEventArgs e)
    {
        _ = ShellLauncher.OpenUrl(RepositoryUrl);
    }

    private void OnOkClick(object? sender, RoutedEventArgs e)
    {
        Close();
    }
}
