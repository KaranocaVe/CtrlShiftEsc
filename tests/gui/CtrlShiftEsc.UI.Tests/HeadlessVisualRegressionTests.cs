using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using CtrlShiftEsc.UI.Controls;
using CtrlShiftEsc.UI.Localization;
using CtrlShiftEsc.UI.Services;
using CtrlShiftEsc.UI.ViewModels;
using CtrlShiftEsc.UI.Views;
using CtrlShiftEsc.UI.Views.Dialogs;
using Xunit;

namespace CtrlShiftEsc.UI.Tests;

public sealed class HeadlessVisualRegressionTests : IDisposable
{
    private const int FullWidth = 1180;
    private const int FullHeight = 740;
    private const int CompactWidth = 600;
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

            // Win11 25H2 opens with 240 DIP expanded NavigationView rail at 1180x740; hamburger toggles 240 <-> 48 DIP
            Assert.True(vm.IsNavPaneExpanded);
            Assert.Equal(240.0, vm.NavPaneWidth);
            vm.ToggleNavPaneCommand.Execute(null);
            Assert.False(vm.IsNavPaneExpanded);
            Assert.Equal(48.0, vm.NavPaneWidth);
            vm.ToggleNavPaneCommand.Execute(null);
            Assert.True(vm.IsNavPaneExpanded);
            Assert.Equal(240.0, vm.NavPaneWidth);

            // 1. Processes Dark (1180x740)
            FrameSnapshot darkFull = CaptureAndVerify(
                window,
                FullWidth,
                FullHeight,
                isDark: true,
                docScreenshotName: "processes-dark.png",
                auditName: "01-processes-dark.png");

            // 2. Processes Light (1180x740)
            ApplyThemeAndLanguage(app, vm, AppThemeOption.Light, "en");
            FrameSnapshot lightFull = CaptureAndVerify(
                window,
                FullWidth,
                FullHeight,
                isDark: false,
                auditName: "02-processes-light.png");

            Assert.True(
                darkFull.DiffFraction(lightFull) > 0.70,
                $"Light and Dark renders should differ substantially (diff={darkFull.DiffFraction(lightFull):P1}).");

            // 3. Compact Breakpoint (600x620, below 641px Win11 inline threshold) retains 48px icon strip and toggles cleanly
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
                isDark: true,
                auditName: "03-processes-compact-dark.png");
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
                docScreenshotName: "performance-cpu-dark.png",
                auditName: "04-perf-cpu-dark.png");

            ApplyThemeAndLanguage(app, vm, AppThemeOption.Light, "en");
            CaptureAndVerify(window, FullWidth, FullHeight, isDark: false, auditName: "05-perf-cpu-light.png");

            // 2. CPU Logical Processors Grid (10 P/E cores) — Dark & Light
            ApplyThemeAndLanguage(app, vm, AppThemeOption.Dark, "en");
            vm.PerformanceVm.ShowLogicalProcessors = true;
            SettleVisuals(window);

            FrameSnapshot cpuLogicalDark = CaptureAndVerify(window, FullWidth, FullHeight, isDark: true, auditName: "06-perf-cpu-logical-dark.png");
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
                docScreenshotName: "performance-memory-light.png",
                auditName: "07-perf-memory-light.png");

            ApplyThemeAndLanguage(app, vm, AppThemeOption.Dark, "en");
            FrameSnapshot memoryDark = CaptureAndVerify(window, FullWidth, FullHeight, isDark: true, auditName: "08-perf-memory-dark.png");
            Assert.True(
                cpuOverallDark.DiffFraction(memoryDark) > 0.08,
                "Performance Memory page should visually differ from CPU page.");
            Assert.True(memoryLight.DiffFraction(memoryDark) > 0.70);

            // 4. Disk & Network — Dark
            vm.PerformanceVm.SelectTileByKind(PerformanceSubsystemKind.Disk);
            SettleVisuals(window);
            CaptureAndVerify(window, FullWidth, FullHeight, isDark: true, auditName: "09-perf-disk-dark.png");

            vm.PerformanceVm.SelectTileByKind(PerformanceSubsystemKind.Network);
            SettleVisuals(window);
            CaptureAndVerify(window, FullWidth, FullHeight, isDark: true, auditName: "10-perf-network-dark.png");

            // 5. GPU (unified memory + 4 engines) — Dark & Light
            vm.PerformanceVm.SelectTileByKind(PerformanceSubsystemKind.Gpu);
            SettleVisuals(window);

            FrameSnapshot gpuDark = CaptureAndVerify(window, FullWidth, FullHeight, isDark: true, auditName: "11-perf-gpu-dark.png");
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
            FrameSnapshot appHistoryDark = CaptureAndVerify(window, FullWidth, FullHeight, isDark: true, auditName: "12-apphistory-dark.png");

            ApplyThemeAndLanguage(app, vm, AppThemeOption.Light, "en");
            CaptureAndVerify(window, FullWidth, FullHeight, isDark: false);

            // Startup Apps — Dark & Light
            ApplyThemeAndLanguage(app, vm, AppThemeOption.Dark, "en");
            vm.NavigateToPage(NavPage.StartupApps);
            await vm.RequestImmediateRefreshAsync();
            SettleVisuals(window);
            Assert.NotEmpty(vm.StartupAppsVm.Rows);
            FrameSnapshot startupDark = CaptureAndVerify(window, FullWidth, FullHeight, isDark: true, auditName: "13-startup-dark.png");

            ApplyThemeAndLanguage(app, vm, AppThemeOption.Light, "en");
            CaptureAndVerify(window, FullWidth, FullHeight, isDark: false);

            // Users — Dark & Light
            ApplyThemeAndLanguage(app, vm, AppThemeOption.Dark, "en");
            vm.NavigateToPage(NavPage.Users);
            await vm.RequestImmediateRefreshAsync();
            SettleVisuals(window);
            Assert.NotEmpty(vm.UsersVm.Rows);
            FrameSnapshot usersDark = CaptureAndVerify(window, FullWidth, FullHeight, isDark: true, auditName: "14-users-dark.png");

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
                docScreenshotName: "details-dark.png",
                auditName: "15-details-dark.png");

            ApplyThemeAndLanguage(app, vm, AppThemeOption.Light, "en");
            CaptureAndVerify(window, FullWidth, FullHeight, isDark: false, auditName: "16-details-light.png");

            // Services — Dark & Light
            ApplyThemeAndLanguage(app, vm, AppThemeOption.Dark, "en");
            vm.NavigateToPage(NavPage.Services);
            await vm.RequestImmediateRefreshAsync();
            SettleVisuals(window);
            Assert.NotEmpty(vm.ServicesVm.Rows);
            FrameSnapshot servicesDark = CaptureAndVerify(window, FullWidth, FullHeight, isDark: true, auditName: "17-services-dark.png");

            ApplyThemeAndLanguage(app, vm, AppThemeOption.Light, "en");
            CaptureAndVerify(window, FullWidth, FullHeight, isDark: false);

            // Settings — Dark EN (top + scrolled), Light EN, and Light zh-CN
            ApplyThemeAndLanguage(app, vm, AppThemeOption.Dark, "en");
            vm.NavigateToPage(NavPage.Settings);
            SettleVisuals(window);
            FrameSnapshot settingsDarkEn = CaptureAndVerify(window, FullWidth, FullHeight, isDark: true, auditName: "18-settings-dark.png");

            if (window.GetVisualDescendants().OfType<SettingsView>().FirstOrDefault()?.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } settingsScroll)
            {
                settingsScroll.Offset = new Vector(0, 420);
                SettleVisuals(window);
                CaptureAndVerify(window, FullWidth, FullHeight, isDark: true, auditName: "19-settings-scrolled-dark.png");
                settingsScroll.Offset = new Vector(0, 0);
            }

            ApplyThemeAndLanguage(app, vm, AppThemeOption.Light, "en");
            FrameSnapshot settingsLightEn = CaptureAndVerify(window, FullWidth, FullHeight, isDark: false, auditName: "20-settings-light-en.png");

            ApplyThemeAndLanguage(app, vm, AppThemeOption.Light, "zh-CN");
            SettleVisuals(window);
            FrameSnapshot settingsLightZh = CaptureAndVerify(
                window,
                FullWidth,
                FullHeight,
                isDark: false,
                docScreenshotName: "settings-zh-light.png",
                auditName: "21-settings-light-zh.png");

            // Distinct page assertions (never stuck on one view or blank overlay)
            Assert.True(processesDark.DiffFraction(performanceDark) > 0.05, "Processes and Performance frames must differ.");
            Assert.True(processesDark.DiffFraction(settingsDarkEn) > 0.05, "Processes and Settings frames must differ.");
            Assert.True(performanceDark.DiffFraction(settingsDarkEn) > 0.05, "Performance and Settings frames must differ.");
            Assert.True(appHistoryDark.DiffFraction(startupDark) > 0.03, "AppHistory and StartupApps frames must differ.");
            Assert.True(usersDark.DiffFraction(detailsDark) > 0.03, "Users and Details frames must differ.");
            Assert.True(detailsDark.DiffFraction(servicesDark) > 0.03, "Details and Services frames must differ.");
            Assert.True(settingsLightEn.DiffFraction(settingsLightZh) > 0.005, "Settings EN and zh-CN frames must visibly differ.");

            string? zhDiffDir = Environment.GetEnvironmentVariable("CSE_EXPORT_ZH_DIFF_DIR");
            if (!string.IsNullOrWhiteSpace(zhDiffDir))
            {
                await ExportZhParitySuiteAsync(app, vm, window, zhDiffDir);
            }
        }
        finally
        {
            window.Close();
            vm.Dispose();
            DispatcherPump.Flush();
        }
    }

    private static async Task ExportZhParitySuiteAsync(
        App app,
        MainWindowViewModel vm,
        MainWindow window,
        string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        vm.PerformanceVm.ShowLogicalProcessors = false;
        vm.PerformanceVm.ShowKernelTimes = false;

        foreach ((string themeTag, AppThemeOption themeOpt, bool isDark) in new[]
        {
            ("dark", AppThemeOption.Dark, true),
            ("light", AppThemeOption.Light, false),
        })
        {
            ApplyThemeAndLanguage(app, vm, themeOpt, "zh-CN");
            await FeedTicksAsync(vm, 20);

            void SaveFrame(string suffix)
            {
                SettleVisuals(window);
                WriteableBitmap? bmp = window.CaptureRenderedFrame();
                Assert.NotNull(bmp);
                try
                {
                    bmp.Save(Path.Combine(outputDir, $"tm-{themeTag}-{suffix}.png"), new PngBitmapEncoderOptions());
                }
                finally
                {
                    bmp.Dispose();
                }
            }

            vm.NavigateToPage(NavPage.Processes);
            await vm.RequestImmediateRefreshAsync();
            SaveFrame("01-processes");

            vm.NavigateToPage(NavPage.Performance);
            await vm.RequestImmediateRefreshAsync();
            vm.PerformanceVm.SelectTileByKind(PerformanceSubsystemKind.Cpu);
            SaveFrame("02-performance");
            SaveFrame("perf-cpu");

            vm.PerformanceVm.SelectTileByKind(PerformanceSubsystemKind.Memory);
            SaveFrame("perf-memory");

            vm.PerformanceVm.SelectTileByKind(PerformanceSubsystemKind.Disk);
            SaveFrame("perf-disk");

            vm.PerformanceVm.SelectTileByKind(PerformanceSubsystemKind.Network);
            SaveFrame("perf-network");

            vm.PerformanceVm.SelectTileByKind(PerformanceSubsystemKind.Gpu);
            SaveFrame("perf-gpu");

            vm.NavigateToPage(NavPage.AppHistory);
            vm.AppHistoryVm.Refresh();
            SaveFrame("03-apphistory");

            vm.NavigateToPage(NavPage.StartupApps);
            await vm.RequestImmediateRefreshAsync();
            SaveFrame("04-startup");

            vm.NavigateToPage(NavPage.Users);
            await vm.RequestImmediateRefreshAsync();
            SaveFrame("05-users");

            vm.NavigateToPage(NavPage.Details);
            await vm.RequestImmediateRefreshAsync();
            SaveFrame("06-details");

            vm.NavigateToPage(NavPage.Services);
            await vm.RequestImmediateRefreshAsync();
            SaveFrame("07-services");

            vm.NavigateToPage(NavPage.Settings);
            SaveFrame("08-settings");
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

    [AvaloniaFact]
    public void WinUI3_ContentDialogs_RenderTwoToneLayoutInDarkAndLight()
    {
        var app = Assert.IsType<App>(Application.Current);
        LocalizationService.Instance.SetLanguage("en");
        app.ApplyTheme(AppThemeOption.Dark);
        DispatcherPump.Flush();

        var runDlg = new RunNewTaskDialog(["open -a Terminal", "pwsh"]);
        try
        {
            runDlg.Show();
            DispatcherPump.Flush();
            runDlg.UpdateLayout();
            DispatcherPump.Flush();
            SaveAuditWindow(runDlg, "22-dialog-runnewtask-dark.png");

            app.ApplyTheme(AppThemeOption.Light);
            DispatcherPump.Flush();
            runDlg.UpdateLayout();
            DispatcherPump.Flush();
            SaveAuditWindow(runDlg, "23-dialog-runnewtask-light.png");
        }
        finally
        {
            runDlg.Close();
            DispatcherPump.Flush();
        }

        app.ApplyTheme(AppThemeOption.Dark);
        var confirmDlg = new ConfirmActionDialog(new ConfirmDialogRequest(
            Title: "Do you want to end System Process?",
            Body: "Ending this process (PID 4) may cause the system to become unstable or lose unsaved data.",
            ConfirmButtonText: "End task",
            IsDestructive: true,
            CheckBoxText: "Abandon unsaved data and end process",
            RequireCheckBoxToConfirm: true));
        try
        {
            confirmDlg.Show();
            DispatcherPump.Flush();
            confirmDlg.UpdateLayout();
            DispatcherPump.Flush();
            SaveAuditWindow(confirmDlg, "24-dialog-confirm-dark.png");
        }
        finally
        {
            confirmDlg.Close();
            DispatcherPump.Flush();
        }
    }

    private static void SaveAuditWindow(Window window, string fileName)
    {
        WriteableBitmap? bmp = window.CaptureRenderedFrame();
        Assert.NotNull(bmp);
        try
        {
            FrameSnapshot snap = FrameSnapshot.Analyze(bmp);
            Assert.True(snap.LuminanceStdDev > 4.0);
            string? auditDir = Environment.GetEnvironmentVariable("CSE_EXPORT_AUDIT_SCREENSHOTS");
            if (!string.IsNullOrWhiteSpace(auditDir))
            {
                Directory.CreateDirectory(auditDir);
                bmp.Save(Path.Combine(auditDir, fileName), new PngBitmapEncoderOptions());
            }
        }
        finally
        {
            bmp.Dispose();
        }
    }

    private static FrameSnapshot CaptureAndVerify(
        MainWindow window,
        int expectedWidth,
        int expectedHeight,
        bool isDark,
        string? docScreenshotName = null,
        string? auditName = null)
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

            if (!string.IsNullOrWhiteSpace(auditName))
            {
                string? auditDir = Environment.GetEnvironmentVariable("CSE_EXPORT_AUDIT_SCREENSHOTS");
                if (!string.IsNullOrWhiteSpace(auditDir))
                {
                    Directory.CreateDirectory(auditDir);
                    string outputPath = Path.Combine(auditDir, auditName);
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
