using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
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
    private TrayIcon? _trayIcon;
    private bool _ownsClient;

    public static Func<App, (ICoreClient Client, SettingsService Settings, AppHistoryStore History, AppLaunchOptions Options)>? BootstrapFactory { get; set; }

    public MainWindow? MainWindowInstance { get; private set; }
    public MainWindowViewModel? MainViewModel { get; private set; }
    public bool HasTrayIcon => _trayIcon is not null;
    public bool IsAutomationRun =>
        !string.IsNullOrWhiteSpace(_launchOptions.ScreenshotPath) ||
        (_launchOptions.SmokeExitMs is int ms && ms > 0);

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

        // On Windows 11, promote crisp Segoe UI + Microsoft YaHei UI (avoids Skia resolving thin
        // optical Display masters on Segoe UI Variable) and override Fluent2Theme's Inter fallback.
        if (OperatingSystem.IsWindows())
        {
            var winUiFont = new FontFamily("Segoe UI, Microsoft YaHei UI");
            Resources["CseUiFontFamily"] = winUiFont;
            Resources["CseDisplayFontFamily"] = winUiFont;
            Resources["CseSmallFontFamily"] = winUiFont;
            Resources["ContentControlThemeFontFamily"] = winUiFont;
            Resources["CseSectionFontWeight"] = FontWeight.SemiBold;
        }
        else if (OperatingSystem.IsMacOS())
        {
            var macUiFont = new FontFamily("avares://CtrlShiftEsc.UI/Assets/Fonts#Selawik, PingFang SC");
            Resources["CseUiFontFamily"] = macUiFont;
            Resources["CseDisplayFontFamily"] = macUiFont;
            Resources["CseSmallFontFamily"] = macUiFont;
            Resources["ContentControlThemeFontFamily"] = macUiFont;
            Resources["CseSectionFontWeight"] = FontWeight.Medium;
        }
        else
        {
            var linuxUiFont = new FontFamily("avares://CtrlShiftEsc.UI/Assets/Fonts#Selawik, Noto Sans CJK SC, DejaVu Sans");
            Resources["CseUiFontFamily"] = linuxUiFont;
            Resources["CseDisplayFontFamily"] = linuxUiFont;
            Resources["CseSmallFontFamily"] = linuxUiFont;
            Resources["ContentControlThemeFontFamily"] = linuxUiFont;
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
            if (!IsAutomationRun)
            {
                InitializeTrayIcon(desktop, window, vm);
            }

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

    private void InitializeTrayIcon(
        IClassicDesktopStyleApplicationLifetime desktop,
        MainWindow window,
        MainWindowViewModel vm)
    {
        try
        {
            var restoreItem = new NativeMenuItem(LocalizationService.Instance.GetString("Str.App.Title", "Task Manager"));
            restoreItem.Click += (_, _) => RestoreFromTray(window);

            var alwaysOnTopItem = new NativeMenuItem(LocalizationService.Instance.GetString("Str.Settings.AlwaysOnTop", "Always on top"))
            {
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = vm.AlwaysOnTop,
            };
            alwaysOnTopItem.Click += (_, _) =>
            {
                vm.ToggleAlwaysOnTopCommand.Execute(null);
                alwaysOnTopItem.IsChecked = vm.AlwaysOnTop;
            };

            var exitItem = new NativeMenuItem(LocalizationService.Instance.GetString("Str.Window.Close", "Close"));
            exitItem.Click += (_, _) => desktop.Shutdown();

            var menu = new NativeMenu();
            menu.Items.Add(restoreItem);
            menu.Items.Add(alwaysOnTopItem);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(exitItem);

            var trayIcon = new TrayIcon
            {
                ToolTipText = LocalizationService.Instance.GetString("Str.App.Title", "Task Manager"),
                Icon = CreateTrayWindowIcon(),
                Menu = menu,
                IsVisible = true,
            };
            trayIcon.Clicked += (_, _) => RestoreFromTray(window);

            TrayIcons icons = TrayIcon.GetIcons(this) ?? [];
            icons.Add(trayIcon);
            TrayIcon.SetIcons(this, icons);
            _trayIcon = trayIcon;
        }
        catch (Exception)
        {
            // Headless or restricted desktop environments without system tray support.
            _trayIcon = null;
        }
    }

    private static void RestoreFromTray(MainWindow window)
    {
        if (!window.IsVisible)
        {
            window.Show();
        }

        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        window.Activate();
    }

    private static WindowIcon CreateTrayWindowIcon()
    {
        // Programmatically render our clean-room 3-band blue waveform badge into a crisp 32x32 BGRA icon.
        const int w = 32;
        const int h = 32;
        var wb = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (ILockedFramebuffer fb = wb.Lock())
        {
            byte[] pixels = new byte[w * h * 4];
            for (int y = 4; y < 28; y++)
            {
                for (int x = 1; x < 31; x++)
                {
                    // Waveform heights along x: two crisp peaks at x=8 and x=22.
                    double midWave = 14.0 - 6.0 * Math.Exp(-Math.Pow((x - 8.5) / 2.2, 2)) - 6.0 * Math.Exp(-Math.Pow((x - 21.5) / 2.2, 2));
                    double lowWave = midWave + 5.5;
                    byte r, g, b;
                    if (y >= lowWave)
                    {
                        r = 0x9C; g = 0xDE; b = 0xFF;
                    }
                    else if (y >= midWave)
                    {
                        r = 0x1D; g = 0x9F; b = 0xE5;
                    }
                    else
                    {
                        r = 0x06; g = 0x62; b = 0xB4;
                    }

                    int idx = (y * w + x) * 4;
                    pixels[idx + 0] = b;
                    pixels[idx + 1] = g;
                    pixels[idx + 2] = r;
                    pixels[idx + 3] = 0xFF;
                }
            }

            System.Runtime.InteropServices.Marshal.Copy(pixels, 0, fb.Address, pixels.Length);
        }

        return new WindowIcon(wb);
    }

    private void DisposeServices()
    {
        if (_trayIcon is not null)
        {
            try
            {
                _trayIcon.IsVisible = false;
                _trayIcon.Dispose();
            }
            catch (Exception)
            {
                // Ignore tray teardown errors
            }

            _trayIcon = null;
        }

        MainViewModel?.Dispose();
        MainViewModel = null;
        _appHistory?.Dispose();
        if (_ownsClient)
        {
            _coreClient?.Dispose();
        }
    }
}
