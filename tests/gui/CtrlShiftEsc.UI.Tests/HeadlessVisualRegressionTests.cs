using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using CtrlShiftEsc.UI.Controls;
using CtrlShiftEsc.UI.Localization;
using CtrlShiftEsc.UI.Services;
using CtrlShiftEsc.UI.ViewModels;
using CtrlShiftEsc.UI.Views;
using Xunit;

namespace CtrlShiftEsc.UI.Tests;

public sealed class HeadlessVisualRegressionTests : IDisposable
{
    private const int FullWidth = 1180;
    private const int FullHeight = 740;
    private const int CompactWidth = 760;
    private const int CompactHeight = 620;
    private const double MaxDarkMeanLuminance = 80.0;
    private const double MinLightMeanLuminance = 180.0;
    private const int ChartWarmupTicks = RingSeries.DefaultCapacity;

    private readonly TempTestDirectory _temp = new("visual");

    public void Dispose()
    {
        LocalizationService.Instance.SetLanguage("en");
        if (Application.Current is App app)
        {
            app.ApplyTheme(AppThemeOption.Dark);
        }

        DispatcherPump.Flush();
        _temp.Dispose();
    }

    [AvaloniaFact]
    public async Task Processes_DarkLight_AndCompactBreakpoint_RenderWithValidContrastAndGeometry()
    {
        var app = Assert.IsType<App>(Application.Current);
        using var client = new AnimatedFixtureCoreClient(FixtureLocator.ResolveSyntheticDesktopPath());
        SettingsService settings = _temp.CreateSettingsService();
        settings.Current.Theme = AppThemeOption.Dark;
        settings.Current.Language = "en";
        settings.Current.UpdateSpeed = UpdateSpeedOption.Normal;
        settings.Save();
        using AppHistoryStore history = _temp.CreateAppHistoryStore();

        MainWindow window = app.InitializeForHeadless(
            client,
            settings,
            history,
            new AppLaunchOptions(
                InitialPage: "processes",
                ThemeOverride: "dark",
                LanguageOverride: "en",
                WindowWidth: FullWidth,
                WindowHeight: FullHeight));
        MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(app.MainViewModel);

        try
        {
            window.Show();
            await FeedTicksAsync(vm, 12);

            Assert.True(vm.IsNavPaneExpanded);
            Assert.Equal(228.0, vm.NavPaneWidth);

            // 1. Processes Dark (1180x740)
            FrameSnapshot darkFull = CaptureAndVerify(
                window,
                FullWidth,
                FullHeight,
                isDark: true,
                docScreenshotName: "processes-dark.png");

            // 2. Processes Light (1180x740)
            ApplyThemeAndLanguage(app, vm, AppThemeOption.Light, "en");
            FrameSnapshot lightFull = CaptureAndVerify(
                window,
                FullWidth,
                FullHeight,
                isDark: false);

            Assert.True(
                darkFull.DiffFraction(lightFull) > 0.70,
                $"Light and Dark renders should differ substantially (diff={darkFull.DiffFraction(lightFull):P1}).");

            // 3. Compact Breakpoint (760x620) collapses navigation rail to 48px icon strip
            ApplyThemeAndLanguage(app, vm, AppThemeOption.Dark, "en");
            window.Width = CompactWidth;
            window.Height = CompactHeight;
            SettleVisuals(window);

            Assert.False(vm.IsNavPaneExpanded);
            Assert.Equal(48.0, vm.NavPaneWidth);

            CaptureAndVerify(
                window,
                CompactWidth,
                CompactHeight,
                isDark: true);
        }
        finally
        {
            window.Close();
            vm.Dispose();
            DispatcherPump.Flush();
        }
    }

    [AvaloniaFact]
    public async Task Performance_CpuOverall_LogicalProcessors_Memory_AndGpu_RenderPopulatedSkiaCharts()
    {
        var app = Assert.IsType<App>(Application.Current);
        using var client = new AnimatedFixtureCoreClient(FixtureLocator.ResolveSyntheticDesktopPath());
        SettingsService settings = _temp.CreateSettingsService();
        settings.Current.Theme = AppThemeOption.Dark;
        settings.Current.Language = "en";
        settings.Current.UpdateSpeed = UpdateSpeedOption.Normal;
        settings.Save();
        using AppHistoryStore history = _temp.CreateAppHistoryStore();

        MainWindow window = app.InitializeForHeadless(
            client,
            settings,
            history,
            new AppLaunchOptions(
                InitialPage: "performance",
                ThemeOverride: "dark",
                LanguageOverride: "en",
                WindowWidth: FullWidth,
                WindowHeight: FullHeight));
        MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(app.MainViewModel);

        try
        {
            window.Show();
            await FeedTicksAsync(vm, ChartWarmupTicks);

            Assert.True(vm.PerformanceVm.CpuOverallSeries.Count >= ChartWarmupTicks);
            Assert.True(vm.PerformanceVm.MemorySeries.Count >= ChartWarmupTicks);

            // 1. CPU Overall — Dark & Light
            vm.PerformanceVm.SelectTileByKind(PerformanceSubsystemKind.Cpu);
            vm.PerformanceVm.ShowLogicalProcessors = false;
            vm.PerformanceVm.ShowKernelTimes = true;
            SettleVisuals(window);

            FrameSnapshot cpuOverallDark = CaptureAndVerify(
                window,
                FullWidth,
                FullHeight,
                isDark: true,
                docScreenshotName: "performance-cpu-dark.png");

            ApplyThemeAndLanguage(app, vm, AppThemeOption.Light, "en");
            CaptureAndVerify(window, FullWidth, FullHeight, isDark: false);

            // 2. CPU Logical Processors Grid (10 P/E cores) — Dark & Light
            ApplyThemeAndLanguage(app, vm, AppThemeOption.Dark, "en");
            vm.PerformanceVm.ShowLogicalProcessors = true;
            SettleVisuals(window);

            FrameSnapshot cpuLogicalDark = CaptureAndVerify(window, FullWidth, FullHeight, isDark: true);
            Assert.True(
                cpuOverallDark.DiffFraction(cpuLogicalDark) > 0.03,
                $"CPU Logical Processors grid should visually differ from CPU Overall chart (diff={cpuOverallDark.DiffFraction(cpuLogicalDark):P2}).");

            ApplyThemeAndLanguage(app, vm, AppThemeOption.Light, "en");
            CaptureAndVerify(window, FullWidth, FullHeight, isDark: false);

            // 3. Memory (chart + 4-segment MemoryCompositionBar) — Light & Dark
            vm.PerformanceVm.SelectTileByKind(PerformanceSubsystemKind.Memory);
            SettleVisuals(window);

            FrameSnapshot memoryLight = CaptureAndVerify(
                window,
                FullWidth,
                FullHeight,
                isDark: false,
                docScreenshotName: "performance-memory-light.png");

            ApplyThemeAndLanguage(app, vm, AppThemeOption.Dark, "en");
            FrameSnapshot memoryDark = CaptureAndVerify(window, FullWidth, FullHeight, isDark: true);
            Assert.True(
                cpuOverallDark.DiffFraction(memoryDark) > 0.08,
                "Performance Memory page should visually differ from CPU page.");
            Assert.True(memoryLight.DiffFraction(memoryDark) > 0.70);

            // 4. GPU (unified memory + 4 engines) — Dark & Light
            vm.PerformanceVm.SelectTileByKind(PerformanceSubsystemKind.Gpu);
            SettleVisuals(window);

            FrameSnapshot gpuDark = CaptureAndVerify(window, FullWidth, FullHeight, isDark: true);
            Assert.True(
                memoryDark.DiffFraction(gpuDark) > 0.08,
                "Performance GPU page should visually differ from Memory page.");

            ApplyThemeAndLanguage(app, vm, AppThemeOption.Light, "en");
            CaptureAndVerify(window, FullWidth, FullHeight, isDark: false);
        }
        finally
        {
            window.Close();
            vm.Dispose();
            DispatcherPump.Flush();
        }
    }

    [AvaloniaFact]
    public async Task AllNavigationPages_AndZhCnLocalization_RenderDistinctCrispFrames()
    {
        var app = Assert.IsType<App>(Application.Current);
        using var client = new AnimatedFixtureCoreClient(FixtureLocator.ResolveSyntheticDesktopPath());
        SettingsService settings = _temp.CreateSettingsService();
        settings.Current.Theme = AppThemeOption.Dark;
        settings.Current.Language = "en";
        settings.Current.UpdateSpeed = UpdateSpeedOption.Normal;
        settings.Save();
        using AppHistoryStore history = _temp.CreateAppHistoryStore();

        MainWindow window = app.InitializeForHeadless(
            client,
            settings,
            history,
            new AppLaunchOptions(
                InitialPage: "processes",
                ThemeOverride: "dark",
                LanguageOverride: "en",
                WindowWidth: FullWidth,
                WindowHeight: FullHeight));
        MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(app.MainViewModel);

        try
        {
            window.Show();
            await FeedTicksAsync(vm, 14);

            // Baseline pages for cross-page distinctness check
            FrameSnapshot processesDark = CaptureAndVerify(window, FullWidth, FullHeight, isDark: true);

            vm.NavigateToPage(NavPage.Performance);
            await vm.RequestImmediateRefreshAsync();
            SettleVisuals(window);
            FrameSnapshot performanceDark = CaptureAndVerify(window, FullWidth, FullHeight, isDark: true);

            // App History — Dark & Light (populated by accumulated fixture samples)
            vm.NavigateToPage(NavPage.AppHistory);
            vm.AppHistoryVm.Refresh();
            SettleVisuals(window);
            Assert.NotEmpty(vm.AppHistoryVm.Rows);
            FrameSnapshot appHistoryDark = CaptureAndVerify(window, FullWidth, FullHeight, isDark: true);

            ApplyThemeAndLanguage(app, vm, AppThemeOption.Light, "en");
            CaptureAndVerify(window, FullWidth, FullHeight, isDark: false);

            // Startup Apps — Dark & Light
            ApplyThemeAndLanguage(app, vm, AppThemeOption.Dark, "en");
            vm.NavigateToPage(NavPage.StartupApps);
            await vm.RequestImmediateRefreshAsync();
            SettleVisuals(window);
            Assert.NotEmpty(vm.StartupAppsVm.Rows);
            FrameSnapshot startupDark = CaptureAndVerify(window, FullWidth, FullHeight, isDark: true);

            ApplyThemeAndLanguage(app, vm, AppThemeOption.Light, "en");
            CaptureAndVerify(window, FullWidth, FullHeight, isDark: false);

            // Users — Dark & Light
            ApplyThemeAndLanguage(app, vm, AppThemeOption.Dark, "en");
            vm.NavigateToPage(NavPage.Users);
            await vm.RequestImmediateRefreshAsync();
            SettleVisuals(window);
            Assert.NotEmpty(vm.UsersVm.Rows);
            FrameSnapshot usersDark = CaptureAndVerify(window, FullWidth, FullHeight, isDark: true);

            ApplyThemeAndLanguage(app, vm, AppThemeOption.Light, "en");
            CaptureAndVerify(window, FullWidth, FullHeight, isDark: false);

            // Details — Dark & Light
            ApplyThemeAndLanguage(app, vm, AppThemeOption.Dark, "en");
            vm.NavigateToPage(NavPage.Details);
            await vm.RequestImmediateRefreshAsync();
            SettleVisuals(window);
            Assert.NotEmpty(vm.DetailsVm.Rows);
            FrameSnapshot detailsDark = CaptureAndVerify(
                window,
                FullWidth,
                FullHeight,
                isDark: true,
                docScreenshotName: "details-dark.png");

            ApplyThemeAndLanguage(app, vm, AppThemeOption.Light, "en");
            CaptureAndVerify(window, FullWidth, FullHeight, isDark: false);

            // Services — Dark & Light
            ApplyThemeAndLanguage(app, vm, AppThemeOption.Dark, "en");
            vm.NavigateToPage(NavPage.Services);
            await vm.RequestImmediateRefreshAsync();
            SettleVisuals(window);
            Assert.NotEmpty(vm.ServicesVm.Rows);
            FrameSnapshot servicesDark = CaptureAndVerify(window, FullWidth, FullHeight, isDark: true);

            ApplyThemeAndLanguage(app, vm, AppThemeOption.Light, "en");
            CaptureAndVerify(window, FullWidth, FullHeight, isDark: false);

            // Settings — Dark EN, Light EN, and Light zh-CN
            ApplyThemeAndLanguage(app, vm, AppThemeOption.Dark, "en");
            vm.NavigateToPage(NavPage.Settings);
            SettleVisuals(window);
            FrameSnapshot settingsDarkEn = CaptureAndVerify(window, FullWidth, FullHeight, isDark: true);

            ApplyThemeAndLanguage(app, vm, AppThemeOption.Light, "en");
            FrameSnapshot settingsLightEn = CaptureAndVerify(window, FullWidth, FullHeight, isDark: false);

            ApplyThemeAndLanguage(app, vm, AppThemeOption.Light, "zh-CN");
            SettleVisuals(window);
            FrameSnapshot settingsLightZh = CaptureAndVerify(
                window,
                FullWidth,
                FullHeight,
                isDark: false,
                docScreenshotName: "settings-zh-light.png");

            // Distinct page assertions (never stuck on one view or blank overlay)
            Assert.True(processesDark.DiffFraction(performanceDark) > 0.05, "Processes and Performance frames must differ.");
            Assert.True(processesDark.DiffFraction(settingsDarkEn) > 0.05, "Processes and Settings frames must differ.");
            Assert.True(performanceDark.DiffFraction(settingsDarkEn) > 0.05, "Performance and Settings frames must differ.");
            Assert.True(appHistoryDark.DiffFraction(startupDark) > 0.03, "AppHistory and StartupApps frames must differ.");
            Assert.True(usersDark.DiffFraction(detailsDark) > 0.03, "Users and Details frames must differ.");
            Assert.True(detailsDark.DiffFraction(servicesDark) > 0.03, "Details and Services frames must differ.");
            Assert.True(settingsLightEn.DiffFraction(settingsLightZh) > 0.005, "Settings EN and zh-CN frames must visibly differ.");
        }
        finally
        {
            window.Close();
            vm.Dispose();
            DispatcherPump.Flush();
        }
    }

    private static async Task FeedTicksAsync(MainWindowViewModel vm, int ticks)
    {
        for (int i = 0; i < ticks; i++)
        {
            await vm.RequestImmediateRefreshAsync();
        }

        DispatcherPump.Flush();
    }

    private static void ApplyThemeAndLanguage(
        App app,
        MainWindowViewModel vm,
        AppThemeOption theme,
        string language)
    {
        vm.Settings.Current.Theme = theme;
        vm.Settings.Current.Language = language;
        vm.Settings.Save();
        app.ApplyTheme(theme);
        vm.NotifySettingsApplied();
        DispatcherPump.Flush();
    }

    private static void SettleVisuals(MainWindow window)
    {
        DispatcherPump.Flush();
        window.UpdateLayout();
        DispatcherPump.Flush();
    }

    private static FrameSnapshot CaptureAndVerify(
        MainWindow window,
        int expectedWidth,
        int expectedHeight,
        bool isDark,
        string? docScreenshotName = null)
    {
        SettleVisuals(window);

        WriteableBitmap? bitmap = window.CaptureRenderedFrame();
        Assert.NotNull(bitmap);

        try
        {
            FrameSnapshot metrics = FrameSnapshot.Analyze(bitmap);

            Assert.Equal(expectedWidth, metrics.Width);
            Assert.Equal(expectedHeight, metrics.Height);

            Assert.True(
                metrics.LuminanceStdDev > 4.0,
                $"Rendered frame appears flat/blank (StdDev={metrics.LuminanceStdDev:F2}, Mean={metrics.MeanLuminance:F2}).");
            Assert.True(
                metrics.DistinctQuantizedColors >= 12,
                $"Rendered frame lacks visual richness (DistinctQuantizedColors={metrics.DistinctQuantizedColors}).");

            if (isDark)
            {
                Assert.True(
                    metrics.MeanLuminance < MaxDarkMeanLuminance,
                    $"Dark theme mean luminance expected < {MaxDarkMeanLuminance}, got {metrics.MeanLuminance:F2}.");
            }
            else
            {
                Assert.True(
                    metrics.MeanLuminance > MinLightMeanLuminance,
                    $"Light theme mean luminance expected > {MinLightMeanLuminance}, got {metrics.MeanLuminance:F2}.");
            }

            if (!string.IsNullOrWhiteSpace(docScreenshotName))
            {
                string? exportDir = Environment.GetEnvironmentVariable("CSE_EXPORT_DOCS_SCREENSHOTS");
                if (!string.IsNullOrWhiteSpace(exportDir))
                {
                    Directory.CreateDirectory(exportDir);
                    string outputPath = Path.Combine(exportDir, docScreenshotName);
                    bitmap.Save(outputPath, new PngBitmapEncoderOptions());
                }
            }

            return metrics;
        }
        finally
        {
            bitmap.Dispose();
        }
    }
}
