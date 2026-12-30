using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using CtrlShiftEsc.Managed;
using CtrlShiftEsc.UI.Helpers;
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
    private NativeMenuItem? _trayRestoreItem;
    private NativeMenuItem? _trayAlwaysOnTopItem;
    private NativeMenuItem? _trayExitItem;
    private bool _ownsClient;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TopLevel, object> ScalingHookedTopLevels = new();

    private static void UpdateTopLevelHairlineThickness(TopLevel topLevel)
    {
        double scale = Math.Max(1.0, topLevel.RenderScaling);
        double px = 1.0 / scale;
        topLevel.Resources["CseHairlineThickness"] = new Thickness(px);
        topLevel.Resources["CseHairlineRightThickness"] = new Thickness(0, 0, px, 0);
        topLevel.Resources["CseHairlineBottomThickness"] = new Thickness(0, 0, 0, px);
        topLevel.Resources["CseHairlineHeight"] = px;
        // Native Win32 Details/Services small icon is 16 physical px (16 DIP @ 100%, 8 DIP @ 200%);
        // macOS/Linux use crisp 12 DIP small icons.
        topLevel.Resources["CseSmallIconSize"] = OperatingSystem.IsWindows() ? (16.0 / scale) : 12.0;
    }

    static App()
    {
        // Enforce grayscale antialiasing and exact 1-physical-pixel hairlines on EVERY TopLevel
        // (Windows, Dialogs, and PopupRoot windows hosting ToolTips, ContextMenus, MenuFlyouts, and ComboBox popups).
        Control.LoadedEvent.AddClassHandler<TopLevel>(
            static (topLevel, _) =>
            {
                topLevel.UseLayoutRounding = true;
                TextOptions.SetTextRenderingMode(topLevel, TextRenderingMode.Antialias);
                UpdateTopLevelHairlineThickness(topLevel);
                if (!ScalingHookedTopLevels.TryGetValue(topLevel, out object? _))
                {
                    ScalingHookedTopLevels.Add(topLevel, new object());
                    topLevel.ScalingChanged += (_, _) => UpdateTopLevelHairlineThickness(topLevel);
                }

                WindowPlatformHelper.ApplyWindowsPopupRoundedCorners(topLevel);
            },
            Avalonia.Interactivity.RoutingStrategies.Direct,
            handledEventsToo: true);

        // Route MenuFlyout popups through Avalonia's window OverlayLayer so they render
        // crisp WinUI 3 downward-biased ThemeShadow without heavy DWM top-level window shadows.
        // Disable SlideX so right-aligned shadow bleed padding does not shove the flyout card left.
        Popup.ChildProperty.Changed.AddClassHandler<Popup>(
            static (popup, e) =>
            {
                if (e.NewValue is MenuFlyoutPresenter)
                {
                    popup.ShouldUseOverlayLayer = true;
                    popup.PlacementConstraintAdjustment =
                        Avalonia.Controls.Primitives.PopupPositioning.PopupPositionerConstraintAdjustment.FlipY |
                        Avalonia.Controls.Primitives.PopupPositioning.PopupPositionerConstraintAdjustment.SlideY;
                }
            });

        // Toggle .flyout-open on CommandBar overflow "..." buttons while their MenuFlyout is open,
        // matching Windows 11's #F6F6F6 active highlight pill behind "...".
        Button.FlyoutProperty.Changed.AddClassHandler<Button>(
            static (btn, e) =>
            {
                if (e.OldValue is FlyoutBase oldFlyout)
                {
                    oldFlyout.Opened -= OnButtonFlyoutOpened;
                    oldFlyout.Closed -= OnButtonFlyoutClosed;
                }

                if (e.NewValue is FlyoutBase newFlyout && btn.Classes.Contains("command-more-btn"))
                {
                    newFlyout.Opened += OnButtonFlyoutOpened;
                    newFlyout.Closed += OnButtonFlyoutClosed;
                }
            });
    }

    private static void OnButtonFlyoutOpened(object? sender, EventArgs e)
    {
        if (sender is FlyoutBase { Target: Control target })
        {
            target.Classes.Add("flyout-open");
        }
    }

    private static void OnButtonFlyoutClosed(object? sender, EventArgs e)
    {
        if (sender is FlyoutBase { Target: Control target })
        {
            target.Classes.Remove("flyout-open");
        }
    }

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

        // On Windows 11, promote locale-matched Windows NONCLIENTMETRICS UI font so CJK locales
        // (e.g. zh-CN Microsoft YaHei UI) render Latin digits/names at the exact same optical cap-height
        // as native Taskmgr.exe, while Western locales use crisp Segoe UI.
        if (OperatingSystem.IsWindows())
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            {
                // Disable Win32 CS_DROPSHADOW so Avalonia never spawns square SysShadow HWNDs
                // before DWM rounded corners & shadows take effect on PopupRoot windows.
                Resources["CsePopupShadowHint"] = false;
            }

            ApplyWindowsCultureFonts(LocalizationService.Instance.ResolvedLanguageCode);
            LocalizationService.Instance.LanguageChanged += (_, _) =>
                ApplyWindowsCultureFonts(LocalizationService.Instance.ResolvedLanguageCode);
            Resources["CseSectionFontWeight"] = FontWeight.SemiBold;
            Resources["CseSmallIconSize"] = 8.0;
        }
        else if (OperatingSystem.IsMacOS())
        {
            var macUiFont = new FontFamily("avares://CtrlShiftEsc.UI/Assets/Fonts#Selawik, PingFang SC, PingFang TC, Hiragino Sans, Apple SD Gothic Neo");
            Resources["CseUiFontFamily"] = macUiFont;
            Resources["CseWinUiFontFamily"] = macUiFont;
            Resources["CseDisplayFontFamily"] = macUiFont;
            Resources["CseSmallFontFamily"] = macUiFont;
            Resources["ContentControlThemeFontFamily"] = macUiFont;
            // Selawik bundles 300/400/600/700 (no 500 master), so SemiBold (600) keeps weights consistent across OSes.
            Resources["CseSectionFontWeight"] = FontWeight.SemiBold;
        }
        else
        {
            var linuxUiFont = new FontFamily("avares://CtrlShiftEsc.UI/Assets/Fonts#Selawik, Noto Sans CJK SC, Noto Sans CJK TC, Noto Sans CJK JP, Noto Sans CJK KR, DejaVu Sans");
            Resources["CseUiFontFamily"] = linuxUiFont;
            Resources["CseWinUiFontFamily"] = linuxUiFont;
            Resources["CseDisplayFontFamily"] = linuxUiFont;
            Resources["CseSmallFontFamily"] = linuxUiFont;
            Resources["ContentControlThemeFontFamily"] = linuxUiFont;
            Resources["CseSectionFontWeight"] = FontWeight.SemiBold;
        }
    }

    private string? _appliedWindowsFontFamily;

    private void ApplyWindowsCultureFonts(string? langCode)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ApplyWindowsCultureFonts(langCode));
            return;
        }

        string family = langCode switch
        {
            "zh-CN" => "Microsoft YaHei UI, Segoe UI, Microsoft JhengHei UI, Yu Gothic UI, Malgun Gothic",
            "zh-TW" => "Microsoft JhengHei UI, Segoe UI, Microsoft YaHei UI, Yu Gothic UI, Malgun Gothic",
            "ja-JP" => "Yu Gothic UI, Segoe UI, Microsoft YaHei UI, Microsoft JhengHei UI, Malgun Gothic",
            "ko-KR" => "Malgun Gothic, Segoe UI, Microsoft YaHei UI, Microsoft JhengHei UI, Yu Gothic UI",
            _ => "Segoe UI, Microsoft YaHei UI, Microsoft JhengHei UI, Yu Gothic UI, Malgun Gothic",
        };
        if (string.Equals(_appliedWindowsFontFamily, family, StringComparison.Ordinal))
        {
            return;
        }

        _appliedWindowsFontFamily = family;
        var uiFont = new FontFamily(family);
        Resources["CseUiFontFamily"] = uiFont;
        Resources["CseWinUiFontFamily"] = new FontFamily("Segoe UI, Microsoft YaHei UI, Microsoft JhengHei UI, Yu Gothic UI, Malgun Gothic");
        Resources["CseDisplayFontFamily"] = uiFont;
        Resources["CseSmallFontFamily"] = uiFont;
        Resources["ContentControlThemeFontFamily"] = uiFont;
    }

    private void ApplyRuntimeWindowsNativeIcons()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Dynamically load native Windows 11 stock shell & Taskmgr icons directly from the user's OS
        // at runtime — zero Microsoft proprietary binaries are bundled in the repository.
        if (NativeIconProvider.TryGetSystemDefaultExeIcon() is { } stockExe)
        {
            Resources["CseDefaultExeIcon"] = stockExe;
        }

        if (NativeIconProvider.TryGetSystemServiceGearIcon() is { } stockGear)
        {
            Resources["CseServiceGearIcon"] = stockGear;
        }

        if (NativeIconProvider.TryGetSystemTaskManagerIcon() is { } stockTm)
        {
            Resources["CseAppIconImage"] = stockTm;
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
        MotionPolicy.ForceDisabled = true;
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

            ApplyRuntimeWindowsNativeIcons();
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

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime &&
            CreateAppWindowIcon() is { } appIcon)
        {
            window.Icon = appIcon;
        }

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
            // Wait for initial live snapshot (up to 6s) plus live ticks so charts render real curves
            await Task.WhenAny(firstSnapTcs.Task, Task.Delay(6000)).ConfigureAwait(false);
            int settleMs = _launchOptions.SmokeExitMs is int customMs && customMs > 0
                ? customMs
                : (_coreClient is NativeCoreClient ? 3500 : 400);
            await Task.Delay(settleMs).ConfigureAwait(false);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                try
                {
                    window.UpdateLayout();
                    double scale = window.RenderScaling > 0 ? window.RenderScaling : 1.0;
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
                Icon = CreateAppWindowIcon(),
                Menu = menu,
                IsVisible = true,
            };
            trayIcon.Clicked += (_, _) => RestoreFromTray(window);

            TrayIcons icons = TrayIcon.GetIcons(this) ?? [];
            icons.Add(trayIcon);
            TrayIcon.SetIcons(this, icons);
            _trayIcon = trayIcon;
            _trayRestoreItem = restoreItem;
            _trayAlwaysOnTopItem = alwaysOnTopItem;
            _trayExitItem = exitItem;
            LocalizationService.Instance.LanguageChanged += OnTrayLanguageChanged;
        }
        catch (Exception)
        {
            // Headless or restricted desktop environments without system tray support.
            _trayIcon = null;
        }
    }

    private void OnTrayLanguageChanged(object? sender, System.Globalization.CultureInfo culture)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var loc = LocalizationService.Instance;
            string title = loc.GetString("Str.App.Title", "Task Manager");
            if (_trayIcon is not null)
            {
                _trayIcon.ToolTipText = title;
            }

            if (_trayRestoreItem is not null)
            {
                _trayRestoreItem.Header = title;
            }

            if (_trayAlwaysOnTopItem is not null)
            {
                _trayAlwaysOnTopItem.Header = loc.GetString("Str.Settings.AlwaysOnTop", "Always on top");
            }

            if (_trayExitItem is not null)
            {
                _trayExitItem.Header = loc.GetString("Str.Window.Close", "Close");
            }
        });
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

    private WindowIcon? CreateAppWindowIcon()
    {
        try
        {
            if (TryGetResource("CseAppIconImage", ActualThemeVariant, out object? res))
            {
                if (res is Bitmap bmp)
                {
                    return new WindowIcon(bmp);
                }

                if (res is IImage img)
                {
                    var imgControl = new Image
                    {
                        Source = img,
                        Width = 32,
                        Height = 24,
                        Stretch = Stretch.Uniform,
                    };
                    var host = new Border
                    {
                        Width = 32,
                        Height = 32,
                        Background = Brushes.Transparent,
                        Child = imgControl,
                    };
                    host.Measure(new Size(32, 32));
                    host.Arrange(new Rect(0, 0, 32, 32));
                    using var rtb = new RenderTargetBitmap(new PixelSize(32, 32), new Vector(96, 96));
                    rtb.Render(host);
                    using var ms = new MemoryStream();
                    rtb.Save(ms, new PngBitmapEncoderOptions());
                    ms.Position = 0;
                    return new WindowIcon(ms);
                }
            }
        }
        catch (Exception)
        {
            // Headless or restricted platform where icon rendering is unavailable.
        }

        return null;
    }

    private void DisposeServices()
    {
        LocalizationService.Instance.LanguageChanged -= OnTrayLanguageChanged;
        _trayRestoreItem = null;
        _trayAlwaysOnTopItem = null;
        _trayExitItem = null;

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
