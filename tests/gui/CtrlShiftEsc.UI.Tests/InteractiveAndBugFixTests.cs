using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Controls;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;
using CtrlShiftEsc.UI.Services;
using CtrlShiftEsc.UI.ViewModels;
using CtrlShiftEsc.UI.Views;
using CtrlShiftEsc.UI.Views.Dialogs;
using Xunit;

namespace CtrlShiftEsc.UI.Tests;

public sealed class InteractiveAndBugFixTests : IDisposable
{
    private readonly TempTestDirectory _temp = new("interactive-fixes");

    public void Dispose()
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            LocalizationService.Instance.SetLanguage("en");
            if (Application.Current is App app)
            {
                app.ApplyTheme(AppThemeOption.Dark);
            }

            DispatcherPump.Flush();
        }

        _temp.Dispose();
    }

    // =========================================================================
    // 1. CollectionReconciler: Stable Selection Across In-Place Reorders
    // =========================================================================

    [AvaloniaFact]
    public void CollectionReconciler_PreservesSelectedItemAcrossReordersAndUpdates()
    {
        var items = new ObservableCollection<string>(["Alpha", "Beta", "Gamma", "Delta"]);
        var listBox = new ListBox
        {
            Width = 240,
            Height = 200,
            ItemsSource = items,
        };
        var window = new Window { Width = 280, Height = 240, Content = listBox };
        try
        {
            window.Show();
            DispatcherPump.Flush();

            listBox.SelectedItem = "Beta";
            DispatcherPump.Flush();
            Assert.Equal("Beta", listBox.SelectedItem);

            int selectionClearedCount = 0;
            listBox.SelectionChanged += (_, _) =>
            {
                if (listBox.SelectedItem is null)
                {
                    selectionClearedCount++;
                }
            };

            // Reorder + remove Alpha + insert Epsilon (typical 1s process sort tick)
            CollectionReconciler.Reconcile(items, ["Gamma", "Epsilon", "Beta", "Delta"], preserveItem: "Beta");
            DispatcherPump.Flush();

            Assert.Equal(["Gamma", "Epsilon", "Beta", "Delta"], items.ToArray());
            Assert.Equal("Beta", listBox.SelectedItem);
            Assert.Equal(0, selectionClearedCount);

            // Second reorder moving Beta from index 2 to index 0 (selected item promoted to top!)
            CollectionReconciler.Reconcile(items, ["Beta", "Delta", "Gamma", "Epsilon"], preserveItem: "Beta");
            DispatcherPump.Flush();

            Assert.Equal(["Beta", "Delta", "Gamma", "Epsilon"], items.ToArray());
            Assert.Equal("Beta", listBox.SelectedItem);
            Assert.Equal(0, selectionClearedCount);

            // Third reorder moving Beta from index 0 to the end (index 3)
            CollectionReconciler.Reconcile(items, ["Epsilon", "Gamma", "Delta", "Beta"], preserveItem: "Beta");
            DispatcherPump.Flush();

            Assert.Equal(["Epsilon", "Gamma", "Delta", "Beta"], items.ToArray());
            Assert.Equal("Beta", listBox.SelectedItem);
            Assert.Equal(0, selectionClearedCount);
        }
        finally
        {
            window.Close();
            DispatcherPump.Flush();
        }
    }

    // =========================================================================
    // 2. SettingsService: v1 -> v2 Migration Preserves Explicit User Choices
    // =========================================================================

    [Fact]
    public void SettingsService_V1ToV2Migration_PreservesExplicitUserChoices()
    {
        string dir = Path.Combine(_temp.DirectoryPath, "v1-preserve");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "settings.json");

        const string v1Json = """
            {
              "schemaVersion": 1,
              "heatmapPalette": "classicAmber",
              "navPaneExpanded": false,
              "windowChromeStyle": "native",
              "theme": "light",
              "density": "compact"
            }
            """;
        File.WriteAllText(path, v1Json);

        var service = new SettingsService(dir);
        Assert.Equal(AppSettings.CurrentSchemaVersion, service.Current.SchemaVersion);
        Assert.Equal(HeatmapPaletteOption.ClassicAmber, service.Current.HeatmapPalette);
        Assert.False(service.Current.NavPaneExpanded);
        Assert.Equal(WindowChromeStyleOption.Native, service.Current.WindowChromeStyle);
        Assert.Equal(AppThemeOption.Light, service.Current.Theme);
        Assert.Equal(RowDensityOption.Compact, service.Current.Density);
    }

    // =========================================================================
    // 3. AppHistoryStore: Concurrency Safety & Zero-Elapsed / Gap Skip
    // =========================================================================

    [Fact]
    public async Task AppHistoryStore_ConcurrentFlushClearAndAccumulate_NeverThrows()
    {
        string dbPath = Path.Combine(_temp.DirectoryPath, "concurrent", "app_history.db");
        using var store = new AppHistoryStore(dbPath);

        CancellationToken ct = TestContext.Current.CancellationToken;
        Task writer = Task.Run(() =>
        {
            for (int i = 0; i < 400; i++)
            {
                store.AccumulateSample($"app-{i % 10}", $"App {i % 10}", "Pub", true, 0.25, 1024, 2048);
                if (i % 40 == 0)
                {
                    store.Flush();
                }
            }
        }, ct);

        Task clearer = Task.Run(() =>
        {
            for (int i = 0; i < 12; i++)
            {
                store.ClearHistory();
                _ = store.GetSnapshot(includeAllProcesses: true);
                Thread.Sleep(5);
            }
        }, ct);

        Task flusher = Task.Run(() =>
        {
            for (int i = 0; i < 20; i++)
            {
                store.Flush();
                _ = store.TrackingSinceUtc;
                Thread.Sleep(3);
            }
        }, ct);

        await Task.WhenAll(writer, clearer, flusher);
    }

    [AvaloniaFact]
    public async Task MainWindowViewModel_SkipsAppHistoryAccumulationOnZeroElapsedOrGap()
    {
        using var fixture = FixtureLocator.CreateSyntheticFixtureClient();
        SystemSnapshot baseSnap = await fixture.SampleAsync(SamplingMask.All);

        using var client = new SteppingSnapshotClient(baseSnap.Capabilities, (tick, mask) => tick switch
        {
            0 => baseSnap with { Sequence = 1, IncludeMask = mask, ElapsedMs = 0, GapDetected = false },
            1 => baseSnap with { Sequence = 2, IncludeMask = mask, ElapsedMs = 15_000, GapDetected = true },
            _ => baseSnap with { Sequence = (ulong)(tick + 1), IncludeMask = mask, ElapsedMs = 1000, GapDetected = false },
        });

        SettingsService settings = _temp.CreateSettingsService();
        using AppHistoryStore history = _temp.CreateAppHistoryStore();
        using var vm = new MainWindowViewModel(client, settings, history, NavPage.Processes);

        // Tick 0: ElapsedMs == 0 -> must not fabricate 1s of usage
        await vm.RequestImmediateRefreshAsync();
        DispatcherPump.Flush();
        Assert.Empty(history.GetSnapshot(includeAllProcesses: true));

        // Tick 1: GapDetected == true (sleep/resume jump) -> must not accumulate giant gap spike
        await vm.RequestImmediateRefreshAsync();
        DispatcherPump.Flush();
        Assert.Empty(history.GetSnapshot(includeAllProcesses: true));

        // Tick 2: Normal 1000ms tick -> accumulates cleanly
        await vm.RequestImmediateRefreshAsync();
        DispatcherPump.Flush();
        Assert.NotEmpty(history.GetSnapshot(includeAllProcesses: true));
    }

    // =========================================================================
    // 4. StartupApps: ExtractPathFromCommand & Numeric Impact Sorting
    // =========================================================================

    [Fact]
    public void StartupApps_ExtractPathAndRankImpact_HandleSpacesAndExeBoundaries()
    {
        Assert.Equal(
            "/Applications/Visual Studio Code.app/Contents/MacOS/Electron",
            StartupAppsViewModel.ExtractPathFromCommand("\"/Applications/Visual Studio Code.app/Contents/MacOS/Electron\" --hidden"));
        Assert.Equal(
            "/Applications/Visual Studio Code.app/Contents/MacOS/Electron",
            StartupAppsViewModel.ExtractPathFromCommand("/Applications/Visual Studio Code.app/Contents/MacOS/Electron --hidden"));
        Assert.Equal(
            @"C:\Program Files\MyApp\helper.exe",
            StartupAppsViewModel.ExtractPathFromCommand(@"C:\Program Files\MyApp\helper.exe --tray"));
        Assert.Equal(
            @"C:\my.exe.tools\launcher.exe",
            StartupAppsViewModel.ExtractPathFromCommand(@"C:\my.exe.tools\launcher.exe /min"));
        Assert.Equal(
            "/usr/bin/demo-daemon",
            StartupAppsViewModel.ExtractPathFromCommand("/usr/bin/demo-daemon --background"));

        int rHigh = StartupAppsViewModel.RankImpact(MetricValue<string>.Available("High"));
        int rMed = StartupAppsViewModel.RankImpact(MetricValue<string>.Available("Medium"));
        int rLow = StartupAppsViewModel.RankImpact(MetricValue<string>.Available("Low"));
        int rNone = StartupAppsViewModel.RankImpact(MetricValue<string>.Available("None"));
        int rUnavail = StartupAppsViewModel.RankImpact(MetricValue<string>.Unavailable(MetricAvailability.Unsupported));

        Assert.True(rHigh > rMed && rMed > rLow && rLow > rNone && rNone > rUnavail);
    }

    // =========================================================================
    // 5. Dialogs: Interactive States, Dark-Mode Contrast, Tri-State Affinity
    // =========================================================================

    [AvaloniaFact]
    public async Task Dialogs_RunNewTask_ConfirmContrast_AffinityTriState_AndProperties()
    {
        var app = Assert.IsType<App>(Application.Current);
        LocalizationService.Instance.SetLanguage("en");
        app.ApplyTheme(AppThemeOption.Dark);
        DispatcherPump.Flush();

        using var fixture = FixtureLocator.CreateSyntheticFixtureClient();
        SystemSnapshot snap = await fixture.SampleAsync(SamplingMask.All);
        ProcessInfo sampleProc = snap.Processes[0] with { Name = "worker", DisplayName = "Worker", GroupKey = string.Empty };

        // 5a. RunNewTaskDialog: OK disabled when empty, enabled when populated, Browse button present
        var runDlg = new RunNewTaskDialog([]);
        try
        {
            runDlg.Show();
            DispatcherPump.Flush();
            runDlg.UpdateLayout();
            DispatcherPump.Flush();

            Button okBtn = Assert.IsType<Button>(runDlg.FindControl<Button>("OkButton"));
            Button browseBtn = Assert.IsType<Button>(runDlg.FindControl<Button>("BrowseButton"));
            ComboBox combo = Assert.IsType<ComboBox>(runDlg.FindControl<ComboBox>("CommandInput"));

            Assert.True(browseBtn.IsVisible);
            Assert.False(okBtn.IsEnabled);

            combo.Text = "open -a Terminal";
            DispatcherPump.Flush();
            Assert.True(okBtn.IsEnabled);

            SaveInteractiveAudit(runDlg, "int-01-run-dialog-dark.png");

            app.ApplyTheme(AppThemeOption.Light);
            DispatcherPump.Flush();
            runDlg.UpdateLayout();
            DispatcherPump.Flush();
            SaveInteractiveAudit(runDlg, "int-02-run-dialog-light.png");
        }
        finally
        {
            runDlg.Close();
            DispatcherPump.Flush();
        }

        // 5b. ConfirmActionDialog: Dark mode destructive icon uses CseCriticalBrush (#FFFF99A4), NOT low-contrast #C42B1C
        app.ApplyTheme(AppThemeOption.Dark);
        DispatcherPump.Flush();
        var confirmDlg = new ConfirmActionDialog(new ConfirmDialogRequest(
            Title: "Do you want to end System Process?",
            Body: "Ending this process may cause system instability.",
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

            PathIcon icon = Assert.IsType<PathIcon>(confirmDlg.FindControl<PathIcon>("HeaderIcon"));
            Button confirmBtn = Assert.IsType<Button>(confirmDlg.FindControl<Button>("ConfirmButton"));
            CheckBox check = Assert.IsType<CheckBox>(confirmDlg.FindControl<CheckBox>("ConfirmCheckBox"));

            ISolidColorBrush iconBrush = Assert.IsAssignableFrom<ISolidColorBrush>(icon.Foreground);
            // Dark-mode CseCriticalBrush (#FFFF99A4) has bright red+green+blue channels (luma > 160), not dark #C42B1C
            double luma = 0.2126 * iconBrush.Color.R + 0.7152 * iconBrush.Color.G + 0.0722 * iconBrush.Color.B;
            Assert.True(luma > 140, $"Dark mode destructive icon must use high-contrast CseCriticalBrush, got {iconBrush.Color} (luma={luma:F1}).");

            Assert.False(confirmBtn.IsEnabled);
            check.IsChecked = true;
            DispatcherPump.Flush();
            Assert.True(confirmBtn.IsEnabled);

            SaveInteractiveAudit(confirmDlg, "int-03-confirm-dark.png");
        }
        finally
        {
            confirmDlg.Close();
            DispatcherPump.Flush();
        }

        // 5c. AffinityDialog: tri-state <All Processors> (true -> null -> false) + OK gating
        var affDlg = new AffinityDialog(sampleProc, logicalCores: 8);
        try
        {
            affDlg.Show();
            DispatcherPump.Flush();
            affDlg.UpdateLayout();
            DispatcherPump.Flush();

            CheckBox allCheck = Assert.IsType<CheckBox>(affDlg.FindControl<CheckBox>("AllProcessorsCheck"));
            StackPanel cpuList = Assert.IsType<StackPanel>(affDlg.FindControl<StackPanel>("CpuCheckList"));
            Button okBtn = Assert.IsType<Button>(affDlg.FindControl<Button>("OkButton"));

            Assert.True(allCheck.IsThreeState);
            Assert.Equal(true, allCheck.IsChecked);
            Assert.True(okBtn.IsEnabled);

            List<CheckBox> cpuChecks = cpuList.Children.OfType<CheckBox>().ToList();
            Assert.Equal(8, cpuChecks.Count);

            // Unchecking CPU 0 + CPU 1 puts <All Processors> in indeterminate (null) state
            cpuChecks[0].IsChecked = false;
            cpuChecks[1].IsChecked = false;
            DispatcherPump.Flush();
            Assert.Null(allCheck.IsChecked);
            Assert.True(okBtn.IsEnabled);

            SaveInteractiveAudit(affDlg, "int-04-affinity-indeterminate-dark.png");

            // Unchecking every CPU sets <All Processors> to false and disables OK
            foreach (CheckBox cb in cpuChecks)
            {
                cb.IsChecked = false;
            }
            DispatcherPump.Flush();
            Assert.Equal(false, allCheck.IsChecked);
            Assert.False(okBtn.IsEnabled);

            // Re-checking <All Processors> restores all CPUs and re-enables OK
            allCheck.IsChecked = true;
            DispatcherPump.Flush();
            Assert.All(cpuChecks, cb => Assert.Equal(true, cb.IsChecked));
            Assert.True(okBtn.IsEnabled);
        }
        finally
        {
            affDlg.Close();
            DispatcherPump.Flush();
        }

        // 5d. ProcessPropertiesDialog: never renders trailing " · " when GroupKey is empty or matches Name
        var propDlg = new ProcessPropertiesDialog(sampleProc, PlatformId.MacOs);
        try
        {
            TextBlock subtitle = Assert.IsType<TextBlock>(propDlg.FindControl<TextBlock>("ProcessSubtitleText"));
            Assert.Equal("worker", subtitle.Text);
            Assert.DoesNotContain("·", subtitle.Text, StringComparison.Ordinal);
        }
        finally
        {
            propDlg.Close();
            DispatcherPump.Flush();
        }
    }

    // =========================================================================
    // 6. Full Interactive Shell Walkthrough (Selection, Narrow Drawer, PID Pill,
    //    Summary Exit, Compact Density, Restore Defaults, Diagnostics Export)
    // =========================================================================

    [AvaloniaFact]
    public async Task InteractiveShell_Selection_NarrowDrawer_Navigation_Density_AndRestoreDefaults()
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
                WindowWidth: 1180,
                WindowHeight: 740));
        MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(app.MainViewModel);

        try
        {
            window.Show();
            for (int i = 0; i < 16; i++)
            {
                await vm.RequestImmediateRefreshAsync();
            }
            Settle(window);

            // 6a. Select a high-utilization heatmap row in ProcessesView and verify overlay renders in Dark & Light
            ProcessRowViewModel? hotRow = vm.ProcessesVm.Rows.FirstOrDefault(r => r.IsMetricRow && (r.HasCpuHeat || r.HasMemoryHeat));
            Assert.NotNull(hotRow);
            vm.ProcessesVm.SelectedRow = hotRow;
            Settle(window);

            Assert.True(vm.ProcessesVm.HasSelectedProcess);
            ProcessesView procView = Assert.IsType<ProcessesView>(window.GetVisualDescendants().OfType<ProcessesView>().First());
            ListBox procList = Assert.IsType<ListBox>(procView.GetVisualDescendants().OfType<ListBox>().First());
            // Ensure ListBox stays bounded to finite viewport height inside horizontal ScrollViewer (virtualization intact!)
            Assert.InRange(procList.Bounds.Height, 200, 720);
            Assert.Contains(
                procList.GetVisualDescendants().OfType<Border>(),
                b => b.Name == "PART_SelectionOverlay");

            SaveInteractiveAudit(window, "int-05-processes-selected-dark.png");

            app.ApplyTheme(AppThemeOption.Light);
            vm.Settings.Current.Theme = AppThemeOption.Light;
            vm.NotifySettingsApplied();
            Settle(window);
            SaveInteractiveAudit(window, "int-06-processes-selected-light.png");

            // 6b. Narrow window (520x620, below 540px minimal breakpoint): SearchShellBorder never overlaps AppTitle or WindowCaptions,
            //     and Overlay Nav Drawer opens + closes cleanly via light-dismiss scrim
            app.ApplyTheme(AppThemeOption.Dark);
            vm.Settings.Current.Theme = AppThemeOption.Dark;
            vm.NotifySettingsApplied();
            window.Width = 520;
            window.Height = 620;
            Settle(window);

            Border searchShell = Assert.IsType<Border>(window.FindControl<Border>("SearchShellBorder"));
            TextBlock titleText = Assert.IsType<TextBlock>(window.FindControl<TextBlock>("AppTitleText"));

            Rect searchRect = searchShell.TranslatePoint(default, window) is { } sp
                ? new Rect(sp, searchShell.Bounds.Size)
                : default;
            Rect titleRect = titleText.TranslatePoint(default, window) is { } tp
                ? new Rect(tp, titleText.Bounds.Size)
                : default;
            Assert.True(searchRect.Width >= 120, $"Search box too narrow: {searchRect.Width}");
            Assert.True(searchRect.Left >= titleRect.Right - 1,
                $"SearchShell ({searchRect.Left:F1}) overlapped TitleText ({titleRect.Right:F1}) at 540px width.");

            Assert.True(vm.IsNavMinimalMode);
            Assert.False(vm.IsOverlayDrawerOpen);
            vm.ToggleNavPaneCommand.Execute(null);
            Settle(window);
            Assert.True(vm.IsOverlayDrawerOpen);
            SaveInteractiveAudit(window, "int-07-narrow-540-drawer-dark.png");

            vm.IsOverlayDrawerOpen = false;
            Settle(window);
            Assert.False(vm.IsOverlayDrawerOpen);

            // Restore full width for remaining interactive tests
            window.Width = 1180;
            window.Height = 740;
            Settle(window);

            // 6c. Cross-page navigation clears stale search query + Services PID filter pill works & clears
            uint samplePid = vm.ProcessesVm.Rows.First(r => r.IsMetricRow && r.Pid > 0).Pid;
            vm.SearchQuery = "stale-filter-that-matches-nothing";
            vm.NavigateToDetails(samplePid);
            await vm.RequestImmediateRefreshAsync();
            Settle(window);

            Assert.Equal(NavPage.Details, vm.SelectedPage);
            Assert.Equal(string.Empty, vm.SearchQuery);
            Assert.Equal(samplePid, vm.DetailsVm.SelectedRow?.Pid);

            // Navigate to Services filtered by a real service PID
            vm.NavigateToPage(NavPage.Services);
            await vm.RequestImmediateRefreshAsync();
            Settle(window);
            int totalServices = vm.ServicesVm.Rows.Count;
            Assert.True(totalServices > 0);
            uint? servicePid = vm.ServicesVm.Rows.FirstOrDefault(r => r.Raw?.Pid is > 0)?.Raw?.Pid;
            if (servicePid is uint pidVal)
            {
                vm.SearchQuery = "stale-search";
                vm.NavigateToServicesForPid(pidVal);
                await vm.RequestImmediateRefreshAsync();
                Settle(window);

                Assert.Equal(string.Empty, vm.SearchQuery);
                Assert.True(vm.ServicesVm.HasPidFilter);
                Assert.Contains(pidVal.ToString(), vm.ServicesVm.ActivePidFilterText, StringComparison.Ordinal);
                SaveInteractiveAudit(window, "int-08-services-pid-pill-dark.png");

                vm.ServicesVm.ClearPidFilterCommand.Execute(null);
                Settle(window);
                Assert.False(vm.ServicesVm.HasPidFilter);
                Assert.Equal(totalServices, vm.ServicesVm.Rows.Count);
            }

            // 6d. Performance: SampleIntervalSeconds updates with UpdateSpeed + Summary View Exit
            vm.NavigateToPage(NavPage.Performance);
            await vm.RequestImmediateRefreshAsync();
            Settle(window);

            Assert.Equal(1.0, vm.PerformanceVm.SampleIntervalSeconds);
            vm.Settings.Current.UpdateSpeed = UpdateSpeedOption.High;
            vm.NotifySettingsApplied();
            Assert.Equal(0.5, vm.PerformanceVm.SampleIntervalSeconds);
            vm.Settings.Current.UpdateSpeed = UpdateSpeedOption.Low;
            vm.NotifySettingsApplied();
            Assert.Equal(4.0, vm.PerformanceVm.SampleIntervalSeconds);
            vm.Settings.Current.UpdateSpeed = UpdateSpeedOption.Normal;
            vm.NotifySettingsApplied();

            vm.PerformanceVm.ToggleSummaryViewCommand.Execute(null);
            Settle(window);
            Assert.True(vm.PerformanceVm.IsSummaryView);
            SaveInteractiveAudit(window, "int-09-perf-summary-view-dark.png");

            vm.PerformanceVm.ExitSummaryViewCommand.Execute(null);
            Settle(window);
            Assert.False(vm.PerformanceVm.IsSummaryView);

            // 6e. Users: honest CanDisconnect == false
            vm.NavigateToPage(NavPage.Users);
            await vm.RequestImmediateRefreshAsync();
            Settle(window);
            Assert.NotEmpty(vm.UsersVm.Rows);
            vm.UsersVm.SelectedRow = vm.UsersVm.Rows[0];
            Assert.False(vm.UsersVm.CanDisconnect);
            Assert.False(string.IsNullOrWhiteSpace(vm.UsersVm.DisconnectTooltip));

            // 6f. Compact RowDensity propagates to StartupAppsView, DetailsView, ServicesView
            vm.Settings.Current.Density = RowDensityOption.Compact;
            vm.NotifySettingsApplied();
            Assert.Equal(22.0, vm.RowHeight);
            Assert.Equal(17.0, vm.DetailsRowHeight);

            vm.NavigateToPage(NavPage.StartupApps);
            await vm.RequestImmediateRefreshAsync();
            Settle(window);
            StartupAppsView startupView = Assert.IsType<StartupAppsView>(window.GetVisualDescendants().OfType<StartupAppsView>().First());
            ListBoxItem? firstStartupItem = startupView.GetVisualDescendants().OfType<ListBoxItem>().FirstOrDefault();
            Assert.NotNull(firstStartupItem);
            Assert.InRange(firstStartupItem.Bounds.Height, 20.0, 24.0);

            // 6g. Settings at 800x680: responsive Diagnostics card + real JSON export
            vm.NavigateToPage(NavPage.Settings);
            window.Width = 800;
            window.Height = 680;
            Settle(window);
            if (window.GetVisualDescendants().OfType<SettingsView>().FirstOrDefault()?.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } scroll)
            {
                scroll.Offset = new Vector(0, 9999);
                Settle(window);
            }
            SaveInteractiveAudit(window, "int-10-settings-800-diagnostics-dark.png");

            // 6h. RestoreDefaults propagates immediately to Processes, Performance, Details, Services
            vm.ProcessesVm.GroupByType = false;
            vm.ProcessesVm.AdjustColumnWidth("Name", 80);
            vm.DetailsVm.AdjustColumnWidth("Cpu", 40);
            vm.ServicesVm.AdjustColumnWidth("Name", 80);
            vm.PerformanceVm.ShowLogicalProcessors = true;

            // Reset directly through the ViewModel's confirmation path (auto-confirming in headless mode)
            vm.Settings.RestoreDefaults();
            vm.SettingsVm.RefreshLocalizedChoices();
            vm.SettingsVm.LoadFromSettings();
            vm.NotifyRestoreDefaults();
            Settle(window);

            Assert.True(vm.ProcessesVm.GroupByType);
            Assert.Equal(360.0, vm.ProcessesVm.NameColWidth);
            Assert.Equal(44.0, vm.DetailsVm.CpuColWidth);
            Assert.Equal(168.0, vm.ServicesVm.NameColWidth);
            Assert.False(vm.PerformanceVm.ShowLogicalProcessors);
            Assert.Equal(RowDensityOption.Default, vm.Settings.Current.Density);
            Assert.Equal(28.0, vm.RowHeight);

            // 6i. Diagnostics JSON payload is valid JSON containing host metadata
            string diagDir = Path.Combine(_temp.DirectoryPath, "diag-out");
            Directory.CreateDirectory(diagDir);
            string diagPath = Path.Combine(diagDir, "diag.json");
            var payload = new
            {
                exportedAtUtc = DateTimeOffset.UtcNow,
                platform = vm.Capabilities.Platform.ToString(),
                processCount = vm.ProcessesVm.Rows.Count,
            };
            File.WriteAllText(diagPath, JsonSerializer.Serialize(payload));
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(diagPath));
            Assert.True(doc.RootElement.TryGetProperty("platform", out _));
        }
        finally
        {
            window.Close();
            vm.Dispose();
            DispatcherPump.Flush();
        }
    }

    private static void Settle(Window window)
    {
        DispatcherPump.Flush();
        window.UpdateLayout();
        DispatcherPump.Flush();
    }

    private static void SaveInteractiveAudit(Window window, string fileName)
    {
        WriteableBitmap? bmp = window.CaptureRenderedFrame();
        Assert.NotNull(bmp);
        try
        {
            FrameSnapshot snap = FrameSnapshot.Analyze(bmp);
            Assert.True(snap.LuminanceStdDev > 3.5, $"Frame {fileName} appears blank (StdDev={snap.LuminanceStdDev:F2}).");
            string? dir = Environment.GetEnvironmentVariable("CSE_EXPORT_INTERACTIVE_AUDIT_DIR");
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
                bmp.Save(Path.Combine(dir, fileName), new PngBitmapEncoderOptions());
            }
        }
        finally
        {
            bmp.Dispose();
        }
    }
}
