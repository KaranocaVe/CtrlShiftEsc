using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using CtrlShiftEsc.Managed;
using CtrlShiftEsc.UI.Localization;
using CtrlShiftEsc.UI.Services;
using CtrlShiftEsc.UI.ViewModels;
using CtrlShiftEsc.UI.Views;

namespace CtrlShiftEsc.UI;

public sealed record AppLaunchOptions(
    string? FixturePath = null,
    string? InitialPage = null,
    string? InitialPerfTile = null,
    string? ThemeOverride = null,
    string? LanguageOverride = null,
    string? ScreenshotPath = null,
    int? SmokeExitMs = null,
    double? WindowWidth = null,
    double? WindowHeight = null);

public partial class App : Application
{
    private ICoreClient? _coreClient;
    private SettingsService? _settings;
    private AppHistoryStore? _appHistory;
    private AppLaunchOptions _launchOptions = new();
    private bool _ownsClient;

    public static Func<App, (ICoreClient Client, SettingsService Settings, AppHistoryStore History, AppLaunchOptions Options)>? BootstrapFactory { get; set; }

    public MainWindow? MainWindowInstance { get; private set; }
    public MainWindowViewModel? MainViewModel { get; private set; }
    public bool IsAutomationRun =>
        !string.IsNullOrWhiteSpace(_launchOptions.ScreenshotPath) ||
        (_launchOptions.SmokeExitMs is int ms && ms > 0);

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

        // On Windows 11, promote native optical-size Segoe UI Variable families and SemiBold section weight;
        // on macOS, pair bundled Microsoft Selawik with PingFang SC and keep Medium section weight for clean CJK weight parity.
        if (OperatingSystem.IsWindows())
        {
            Resources["CseUiFontFamily"] = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
            Resources["CseDisplayFontFamily"] = new FontFamily("Segoe UI Variable Display, Segoe UI, Microsoft YaHei UI");
            Resources["CseSmallFontFamily"] = new FontFamily("Segoe UI Variable Small, Segoe UI, Microsoft YaHei UI");
            Resources["CseSectionFontWeight"] = FontWeight.SemiBold;
        }
        else if (OperatingSystem.IsMacOS())
        {
            var macUiFont = new FontFamily("avares://CtrlShiftEsc.UI/Assets/Fonts#Selawik, PingFang SC");
            Resources["CseUiFontFamily"] = macUiFont;
            Resources["CseDisplayFontFamily"] = macUiFont;
            Resources["CseSmallFontFamily"] = macUiFont;
            Resources["CseSectionFontWeight"] = FontWeight.Medium;
        }
    }

    public void InitializeForDesktop(
        ICoreClient client,
        SettingsService settings,
        AppHistoryStore history,
        AppLaunchOptions? options = null,
        bool ownsClient = true)
    {
        _coreClient = client;
        _settings = settings;
        _appHistory = history;
        _launchOptions = options ?? new AppLaunchOptions();
        _ownsClient = ownsClient;
    }

    public MainWindow InitializeForHeadless(
        ICoreClient client,
        SettingsService settings,
        AppHistoryStore history,
        AppLaunchOptions? options = null)
    {
        InitializeForDesktop(client, settings, history, options, ownsClient: false);
        ApplyInitialPreferences();

        NavPage? pageOverride = !string.IsNullOrWhiteSpace(_launchOptions.InitialPage)
            ? MainWindowViewModel.ParsePageName(_launchOptions.InitialPage)
            : null;
        (AppThemeOption? themeOverride, string? langOverride) = ParseLaunchOverrides();

        var vm = new MainWindowViewModel(client, settings, history, pageOverride, themeOverride, langOverride);
        var window = CreateMainWindow(vm);
        MainViewModel = vm;
        MainWindowInstance = window;
        return window;
    }

    public void ApplyTheme(AppThemeOption theme)
    {
        RequestedThemeVariant = theme switch
        {
            AppThemeOption.Light => ThemeVariant.Light,
            AppThemeOption.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (_coreClient is null && BootstrapFactory is not null)
            {
                (ICoreClient c, SettingsService s, AppHistoryStore h, AppLaunchOptions o) = BootstrapFactory(this);
                InitializeForDesktop(c, s, h, o, ownsClient: true);
            }

            _settings ??= new SettingsService();
            _appHistory ??= new AppHistoryStore();
            if (_coreClient is null)
            {
                _coreClient = !string.IsNullOrWhiteSpace(_launchOptions.FixturePath)
                    ? FixtureCoreClient.FromFile(_launchOptions.FixturePath)
                    : new NativeCoreClient();
                _ownsClient = true;
            }

            ApplyInitialPreferences();

            NavPage? pageOverride = !string.IsNullOrWhiteSpace(_launchOptions.InitialPage)
                ? MainWindowViewModel.ParsePageName(_launchOptions.InitialPage)
                : null;
            (AppThemeOption? themeOverride, string? langOverride) = ParseLaunchOverrides();

            var vm = new MainWindowViewModel(_coreClient, _settings, _appHistory, pageOverride, themeOverride, langOverride);
            MainWindow window = CreateMainWindow(vm);
            MainViewModel = vm;
            MainWindowInstance = window;
            desktop.MainWindow = window;

            desktop.ShutdownRequested += (_, _) => DisposeServices();

            if (!string.IsNullOrWhiteSpace(_launchOptions.ScreenshotPath))
            {
                ScheduleScreenshotCapture(desktop, window, vm, _launchOptions.ScreenshotPath);
            }
            else if (_launchOptions.SmokeExitMs is int smokeMs && smokeMs > 0)
            {
                ScheduleSmokeExit(desktop, smokeMs);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    private MainWindow CreateMainWindow(MainWindowViewModel vm)
    {
        var window = new MainWindow
        {
            DataContext = vm,
        };

        if (_launchOptions.WindowWidth is double w && w >= window.MinWidth)
        {
            window.Width = w;
        }

        if (_launchOptions.WindowHeight is double h && h >= window.MinHeight)
        {
            window.Height = h;
        }

        if (!string.IsNullOrWhiteSpace(_launchOptions.InitialPerfTile))
        {
            vm.FirstSnapshotApplied += (_, _) =>
            {
                PerformanceSubsystemKind? kind = _launchOptions.InitialPerfTile.Trim().ToLowerInvariant() switch
                {
                    "cpu" => PerformanceSubsystemKind.Cpu,
                    "memory" or "mem" => PerformanceSubsystemKind.Memory,
                    "disk" => PerformanceSubsystemKind.Disk,
                    "network" or "net" => PerformanceSubsystemKind.Network,
                    "gpu" => PerformanceSubsystemKind.Gpu,
                    _ => null,
                };
                if (kind.HasValue)
                {
                    vm.PerformanceVm.SelectTileByKind(kind.Value);
                }
            };
        }

        return window;
    }

    private (AppThemeOption? ThemeOverride, string? LanguageOverride) ParseLaunchOverrides()
    {
        AppThemeOption? themeOverride = null;
        if (!string.IsNullOrWhiteSpace(_launchOptions.ThemeOverride))
        {
            themeOverride = _launchOptions.ThemeOverride.Trim().ToLowerInvariant() switch
            {
                "light" => AppThemeOption.Light,
                "dark" => AppThemeOption.Dark,
                _ => AppThemeOption.System,
            };
        }

        string? langOverride = !string.IsNullOrWhiteSpace(_launchOptions.LanguageOverride)
            ? _launchOptions.LanguageOverride.Trim()
            : null;

        return (themeOverride, langOverride);
    }

    private void ApplyInitialPreferences()
    {
        if (_settings is null)
        {
            return;
        }

        (AppThemeOption? themeOverride, string? langOverride) = ParseLaunchOverrides();
        ApplyTheme(themeOverride ?? _settings.Current.Theme);
        LocalizationService.Instance.SetLanguage(langOverride ?? _settings.Current.Language);
    }

    private void ScheduleScreenshotCapture(
        IClassicDesktopStyleApplicationLifetime desktop,
        MainWindow window,
        MainWindowViewModel vm,
        string outputPath)
    {
        var firstSnapTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.FirstSnapshotApplied += (_, _) => firstSnapTcs.TrySetResult(true);

        _ = Task.Run(async () =>
        {
            // Wait for initial live snapshot (up to 6s) plus several live ticks so charts render real curves
            await Task.WhenAny(firstSnapTcs.Task, Task.Delay(6000)).ConfigureAwait(false);
            await Task.Delay(_coreClient is NativeCoreClient ? 3500 : 400).ConfigureAwait(false);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                try
                {
                    window.UpdateLayout();
                    double scale = window.RenderScaling >= 1.5 ? window.RenderScaling : 1.0;
                    double logicalW = window.Bounds.Width > 0 ? window.Bounds.Width : window.Width;
                    double logicalH = window.Bounds.Height > 0 ? window.Bounds.Height : window.Height;
                    int pxW = Math.Max(1, (int)Math.Round(logicalW * scale));
                    int pxH = Math.Max(1, (int)Math.Round(logicalH * scale));
                    double dpi = 96.0 * scale;
                    string? dir = Path.GetDirectoryName(outputPath);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    using var rtb = new RenderTargetBitmap(new PixelSize(pxW, pxH), new Vector(dpi, dpi));
                    rtb.Render(window);
                    rtb.Save(outputPath, new PngBitmapEncoderOptions());
                    Console.WriteLine($"[CtrlShiftEsc] Saved screenshot: {outputPath} ({pxW}x{pxH} @ {dpi:0} DPI)");
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[CtrlShiftEsc] Screenshot capture failed: {ex}");
                    desktop.Shutdown(1);
                    return;
                }

                desktop.Shutdown(0);
            });
        });
    }

    private static void ScheduleSmokeExit(IClassicDesktopStyleApplicationLifetime desktop, int ms)
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(ms).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() => desktop.Shutdown(0));
        });
    }

    private void DisposeServices()
    {
        MainViewModel?.Dispose();
        MainViewModel = null;
        _appHistory?.Dispose();
        if (_ownsClient)
        {
            _coreClient?.Dispose();
        }
    }
}
