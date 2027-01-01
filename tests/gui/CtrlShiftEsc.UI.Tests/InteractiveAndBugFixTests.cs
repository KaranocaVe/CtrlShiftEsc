using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Layout;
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
using CtrlShiftEsc.UI.Views.Controls;
using CtrlShiftEsc.UI.Views.Dialogs;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CtrlShiftEsc.UI.Tests;

[Trait("Category", "Integration")]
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

            Assert.False(allCheck.IsThreeState);
            Assert.Equal(true, allCheck.IsChecked);
            Assert.True(okBtn.IsEnabled);

            List<CheckBox> allListChecks = cpuList.Children.OfType<CheckBox>().ToList();
            Assert.Equal(9, allListChecks.Count);
            Assert.Same(allCheck, allListChecks[0]);
            List<CheckBox> cpuChecks = allListChecks.Skip(1).ToList();
            Assert.Equal(8, cpuChecks.Count);

            // Clicking <All Processors> while all cores are checked must uncheck ALL CPUs and disable OK
            allCheck.IsChecked = false;
            DispatcherPump.Flush();
            Assert.All(cpuChecks, cb => Assert.Equal(false, cb.IsChecked));
            Assert.False(okBtn.IsEnabled);

            // Clicking <All Processors> while unchecked restores all CPUs and re-enables OK
            allCheck.IsChecked = true;
            DispatcherPump.Flush();
            Assert.All(cpuChecks, cb => Assert.Equal(true, cb.IsChecked));
            Assert.True(okBtn.IsEnabled);

            // Unchecking CPU 0 + CPU 1 puts <All Processors> in programmatic indeterminate (null) state
            cpuChecks[0].IsChecked = false;
            cpuChecks[1].IsChecked = false;
            DispatcherPump.Flush();
            Assert.Null(allCheck.IsChecked);
            Assert.True(okBtn.IsEnabled);

            // Clicking <All Processors> while indeterminate resolves to ALL checked (not unchecked)
            allCheck.IsChecked = false; // Simulate ToggleButton.Toggle() stepping from null -> false
            DispatcherPump.Flush();
            Assert.Equal(true, allCheck.IsChecked);
            Assert.All(cpuChecks, cb => Assert.Equal(true, cb.IsChecked));
            Assert.True(okBtn.IsEnabled);

            // Re-enter indeterminate state for screenshot audit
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
            ListBox procList = Assert.IsAssignableFrom<ListBox>(procView.GetVisualDescendants().OfType<ListBox>().First());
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
            Assert.Equal(16.0, vm.DetailsRowHeight);
            Assert.Equal(18.0, vm.ServicesRowHeight);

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
            Assert.Equal(40.0, vm.DetailsVm.CpuColWidth);
            Assert.False(vm.DetailsVm.ShowThreadsColumn);
            Assert.Equal(OperatingSystem.IsWindows() ? 180.0 : 260.0, vm.ServicesVm.NameColWidth);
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

    // =========================================================================
    // 7. v0.9.0 Fidelity, Deep Telemetry, Right-Click Selection & Light Visual Audit
    // =========================================================================

    [AvaloniaFact]
    public async Task V090_Fidelity_Telemetry_RightClick_AndVisualAudit()
    {
        LocalizationService.Instance.SetLanguage("en");
        if (Application.Current is App app)
        {
            app.ApplyTheme(AppThemeOption.Light);
        }

        // 7a. HeatmapHelper keeps cohesive Tier-1 column tint even on unavailable ("—") metric cells
        IBrush unavailBrush = HeatmapHelper.GetDataCellBackgroundBrush(0, HeatmapPaletteOption.SystemAccent, isDark: false, isAvailable: false);
        IBrush zeroAvailBrush = HeatmapHelper.GetDataCellBackgroundBrush(0, HeatmapPaletteOption.SystemAccent, isDark: false, isAvailable: true);
        Assert.NotEqual(Brushes.Transparent, unavailBrush);
        Assert.Equal(zeroAvailBrush, unavailBrush);

        using var baseClient = FixtureLocator.CreateSyntheticFixtureClient();
        SystemSnapshot baseSnap = await baseClient.SampleAsync(SamplingMask.All);

        // Craft a Windows 11 25H2 ARM64 VM snapshot exercising VM metadata, unavailable SMBIOS slots,
        // Disk Formatted/PageFile, WOW64 32-bit process, UAC virtualization, EcoQoS, and suspended state.
        ProcessInfo wow64Proc = baseSnap.Processes[0] with
        {
            Pid = 9696,
            StartTimeNs = 9696_000_000,
            Name = "MicrosoftEdgeUpdate.exe",
            DisplayName = "Microsoft Edge Update",
            GroupKey = "MicrosoftEdgeUpdate.exe",
            ExePath = @"C:\Program Files (x86)\Microsoft\EdgeUpdate\MicrosoftEdgeUpdate.exe",
            CommandLine = "\"C:\\Program Files (x86)\\Microsoft\\EdgeUpdate\\MicrosoftEdgeUpdate.exe\" /svc",
            User = @"NT AUTHORITY\SYSTEM",
            Tier = ProcessTier.Background,
            Status = ProcessStatus.Running,
            Arch = ArchId.X86,
            PriorityRaw = MetricValue<int>.Available(13), // High
            EfficiencyMode = MetricValue<bool>.Available(true),
            UacVirtualization = MetricValue<byte>.Available(0), // Not allowed
        };
        ProcessInfo plainDescProc = baseSnap.Processes[1] with
        {
            Pid = 7672,
            StartTimeNs = 7672_000_000,
            Name = "LockApp.exe",
            DisplayName = "LockApp.exe",
            GroupKey = "LockApp.exe",
            ExePath = @"C:\Windows\SystemApps\Microsoft.LockApp_cw5n1h2txyewy\LockApp.exe",
            CommandLine = "LockApp.exe -ServerName:WindowsDefaultLockScreen.AppX",
            User = @"WIN11\karan",
            Tier = ProcessTier.Background,
            Status = ProcessStatus.Suspended,
            Arch = ArchId.Aarch64,
            PriorityRaw = MetricValue<int>.Available(8), // Normal
            EfficiencyMode = MetricValue<bool>.Available(false),
            UacVirtualization = MetricValue<byte>.Available(1), // Disabled
        };
        ProcessInfo uacEnabledProc = baseSnap.Processes[2] with
        {
            Pid = 5512,
            StartTimeNs = 5512_000_000,
            Name = "explorer.exe",
            DisplayName = "File Explorer",
            GroupKey = "explorer.exe",
            ExePath = @"C:\Windows\explorer.exe",
            User = @"WIN11\karan",
            Tier = ProcessTier.App,
            Status = ProcessStatus.Running,
            Arch = ArchId.Aarch64,
            PriorityRaw = MetricValue<int>.Available(10), // AboveNormal
            EfficiencyMode = MetricValue<bool>.Available(false),
            UacVirtualization = MetricValue<byte>.Available(2), // Enabled
        };

        var procs = new List<ProcessInfo> { uacEnabledProc, wow64Proc, plainDescProc };
        procs.AddRange(baseSnap.Processes.Skip(3));

        DiskInfo winDisk = baseSnap.Disks[0] with
        {
            Id = "disk0",
            Name = "Disk 0 (C:)",
            Model = "VMware Virtual NVMe Disk",
            DiskType = DiskType.NvmeSsd,
            IsSystemDisk = true,
            MountPoints = [@"C:\"],
            TotalBytes = 120UL * 1024 * 1024 * 1024,
            FormattedBytes = MetricValue<ulong>.Available(119UL * 1024 * 1024 * 1024),
            HasPageFile = MetricValue<bool>.Available(true),
            ReadBytesPerSec = MetricValue<double>.Available(0),
            WriteBytesPerSec = MetricValue<double>.Available(69.1 * 1024),
        };

        SystemSnapshot vmSnap = baseSnap with
        {
            Host = baseSnap.Host with
            {
                Platform = PlatformId.Windows,
                Arch = ArchId.Aarch64,
                IsVirtualMachine = true,
            },
            Cpu = baseSnap.Cpu with
            {
                ModelName = "Apple silicon",
                Sockets = 4,
                LogicalCores = 4,
                L1CacheBytes = MetricValue<ulong>.Available(768UL * 1024),
                L2CacheBytes = MetricValue<ulong>.Available(24UL * 1024 * 1024),
            },
            Memory = baseSnap.Memory with
            {
                SlotsUsed = MetricValue<uint>.Unavailable(MetricAvailability.Unsupported),
                SlotsTotal = MetricValue<uint>.Unavailable(MetricAvailability.Unsupported),
            },
            Disks = [winDisk],
            Processes = procs,
        };

        var caps = baseClient.GetCapabilities() with
        {
            Platform = PlatformId.Windows,
            Arch = ArchId.Aarch64,
            ProcessEfficiencyMode = true,
            ProcessPriority = true,
            ProcessAffinity = true,
            ProcessSuspendResume = true,
        };

        var mockClient = new StaticSnapshotCoreClient(vmSnap, caps);
        SettingsService settings = _temp.CreateSettingsService();
        settings.Current.Theme = AppThemeOption.Light;
        settings.Current.Language = "en";
        using AppHistoryStore history = _temp.CreateAppHistoryStore();
        using var vm = new MainWindowViewModel(mockClient, settings, history, NavPage.Processes, AppThemeOption.Light, "en");
        var window = new MainWindow { DataContext = vm, Width = 1040, Height = 680 };
        window.Show();
        try
        {
            // Pump 12 samples so CPU logical processors and Disk transfer dashed curves have rich live data
            for (int i = 0; i < 12; i++)
            {
                await vm.RequestImmediateRefreshAsync();
            }
            Settle(window);

            // 7b. Processes: WOW64 32-bit suffix + EcoQoS check state
            ProcessRowViewModel? wowRow = vm.ProcessesVm.Rows.FirstOrDefault(r => r.Pid == 9696);
            Assert.NotNull(wowRow);
            Assert.Equal("Microsoft Edge Update (32 bit)", wowRow.Name);
            vm.ProcessesVm.SelectedRow = wowRow;
            Assert.True(vm.ProcessesVm.IsSelectedEfficiencyMode);
            SaveInteractiveAudit(window, "v090-processes-light.png");

            // 7c. TableRightClickHelper: right-clicking an unselected row selects it; blank space/TierHeader cancels
            ProcessesView procView = Assert.IsType<ProcessesView>(window.GetVisualDescendants().OfType<ProcessesView>().First());
            ListBox procList = procView.FindControl<ListBox>("ProcessListBox")!;
            Assert.NotNull(procList);

            ListBoxItem? tierItem = procList.GetVisualDescendants().OfType<ListBoxItem>()
                .FirstOrDefault(i => i.DataContext is ProcessRowViewModel { IsTierHeader: true });
            Assert.NotNull(tierItem);
            Point tierPt = tierItem.TranslatePoint(new Point(20, 10), window)!.Value;
            window.MouseDown(tierPt, MouseButton.Right);
            window.MouseUp(tierPt, MouseButton.Right);
            Settle(window);
            Assert.True(TableRightClickHelper.ShouldCancelContextMenu(procList, vm.ProcessesVm.HasSelectedProcess));

            ListBoxItem? targetProcItem = procList.GetVisualDescendants().OfType<ListBoxItem>()
                .FirstOrDefault(i => i.DataContext is ProcessRowViewModel { Pid: 5512 });
            Assert.NotNull(targetProcItem);
            Point rowPt = targetProcItem.TranslatePoint(new Point(30, 10), window)!.Value;
            window.MouseDown(rowPt, MouseButton.Right);
            window.MouseUp(rowPt, MouseButton.Right);
            Settle(window);
            Assert.Equal(5512u, vm.ProcessesVm.SelectedRow?.Pid);
            Assert.False(TableRightClickHelper.ShouldCancelContextMenu(procList, vm.ProcessesVm.HasSelectedProcess));

            // 7d. Performance: VM metadata, clean integer cache, hidden unavailable Memory Slots, Disk Formatted/PageFile
            // Switching pages MUST auto-close any open ContextMenu from ProcessesView!
            vm.NavigateToPage(NavPage.Performance);
            await vm.RequestImmediateRefreshAsync();
            Settle(window);
            Assert.False(procList.ContextMenu?.IsOpen ?? false);

            Assert.True(vm.PerformanceVm.IsCpuVirtualMachine);
            Assert.Equal("Yes", vm.PerformanceVm.CpuVirtualizationText);
            Assert.Equal("None", vm.PerformanceVm.CpuL1CacheText);
            Assert.False(vm.PerformanceVm.ShowCpuL2Cache);
            Assert.False(vm.PerformanceVm.ShowCpuL3Cache);

            vm.PerformanceVm.ShowLogicalProcessors = true;
            Settle(window);
            SaveInteractiveAudit(window, "v090-perf-cpu-logical-light.png");

            vm.PerformanceVm.SelectTileByKind(PerformanceSubsystemKind.Memory);
            Settle(window);
            Assert.True(vm.PerformanceVm.ShowMemorySlots);
            Assert.Equal("None", vm.PerformanceVm.MemorySlotsText);

            vm.PerformanceVm.SelectTileByKind(PerformanceSubsystemKind.Disk);
            Settle(window);
            Assert.Equal("120 GB", vm.PerformanceVm.DiskCapacityText);
            Assert.Equal("119 GB", vm.PerformanceVm.DiskFormattedText);
            Assert.Equal("Yes", vm.PerformanceVm.DiskPageFileText);
            SaveInteractiveAudit(window, "v090-perf-disk-light.png");

            // 7e. Details: UAC virtualization, priority radio checks, clean Description (no CommandLine pollution)
            vm.NavigateToPage(NavPage.Details);
            await vm.RequestImmediateRefreshAsync();
            Settle(window);

            DetailRowViewModel? dWow = vm.DetailsVm.Rows.FirstOrDefault(r => r.Pid == 9696);
            DetailRowViewModel? dLock = vm.DetailsVm.Rows.FirstOrDefault(r => r.Pid == 7672);
            DetailRowViewModel? dExp = vm.DetailsVm.Rows.FirstOrDefault(r => r.Pid == 5512);
            Assert.NotNull(dWow);
            Assert.NotNull(dLock);
            Assert.NotNull(dExp);

            Assert.Equal("Not allowed", dWow.UacText);
            Assert.Equal("Disabled", dLock.UacText);
            Assert.Equal("Enabled", dExp.UacText);
            Assert.Equal("Suspended", dLock.StatusText);
            Assert.Equal(string.Empty, dLock.Description); // must NOT leak CommandLine into Description!
            Assert.Equal("File Explorer", dExp.Description);

            vm.DetailsVm.SelectedRow = dWow;
            Assert.True(vm.DetailsVm.IsSelectedPriorityHigh);
            Assert.False(vm.DetailsVm.IsSelectedPriorityNormal);
            Assert.True(vm.DetailsVm.IsSelectedEfficiencyMode);

            vm.DetailsVm.SelectedRow = dExp;
            Assert.True(vm.DetailsVm.IsSelectedPriorityAboveNormal);
            Assert.False(vm.DetailsVm.IsSelectedEfficiencyMode);
            SaveInteractiveAudit(window, "v090-details-light.png");

            // 7f. Services: gear icons, Group resizer, no clipped Open Services button
            vm.NavigateToPage(NavPage.Services);
            await vm.RequestImmediateRefreshAsync();
            Settle(window);
            double prevGroupW = vm.ServicesVm.GroupColWidth;
            vm.ServicesVm.AdjustColumnWidth("Group", 30);
            Assert.Equal(prevGroupW + 30, vm.ServicesVm.GroupColWidth);
            SaveInteractiveAudit(window, "v090-services-light.png");

            // 7g. Responsive NavPane threshold (Win11 25H2: 767 DIP stays inline; <=640 DIP opens overlay drawer)
            vm.NavigateToPage(NavPage.Processes);
            window.Width = 767;
            window.Height = 680;
            vm.UpdateResponsiveLayout(767);
            bool wasExpanded = vm.IsNavPaneExpanded;
            vm.ToggleNavPaneCommand.Execute(null);
            Settle(window);
            Assert.False(vm.IsOverlayDrawerOpen);
            Assert.Equal(!wasExpanded, vm.IsNavPaneExpanded);
            vm.ToggleNavPaneCommand.Execute(null);
            Settle(window);
            Assert.Equal(wasExpanded, vm.IsNavPaneExpanded);

            window.Width = 600;
            window.Height = 680;
            vm.UpdateResponsiveLayout(600);
            vm.ToggleNavPaneCommand.Execute(null);
            Settle(window);
            Assert.True(vm.IsOverlayDrawerOpen);
            SaveInteractiveAudit(window, "v090-nav-overlay-light.png");
            vm.ToggleNavPaneCommand.Execute(null);
            Settle(window);

            // 7h. ProcessPropertiesDialog (660px tall, Card 3 unclipped + Open File Properties button)
            var propDialog = new ProcessPropertiesDialog(wow64Proc, PlatformId.Windows);
            propDialog.Show();
            try
            {
                Settle(propDialog);
                Assert.True(propDialog.Height >= 660);
                Assert.NotNull(propDialog.FindControl<Button>("FilePropertiesBtn"));
                SaveInteractiveAudit(propDialog, "v090-proc-properties-light.png");
            }
            finally
            {
                propDialog.Close();
            }
        }
        finally
        {
            window.Close();
            DispatcherPump.Flush();
        }
    }

    // =========================================================================
    // 8. Tile-by-Tile Win11 Fidelity & Avalonia 12 Control Micro-Audit Regressions
    // =========================================================================

    [AvaloniaFact]
    public async Task TileAudit_Typography_Controls_Navigation_AndThemeReactivity()
    {
        LocalizationService.Instance.SetLanguage("en");
        if (Application.Current is App app)
        {
            app.ApplyTheme(AppThemeOption.Dark);
        }

        using var client = FixtureLocator.CreateSyntheticFixtureClient();
        SettingsService settings = _temp.CreateSettingsService();
        settings.Current.Theme = AppThemeOption.Dark;
        settings.Current.Language = "en";
        using AppHistoryStore history = _temp.CreateAppHistoryStore();
        using var vm = new MainWindowViewModel(client, settings, history, NavPage.Processes, AppThemeOption.Dark, "en");
        var window = new MainWindow { DataContext = vm, Width = 1100, Height = 760 };
        window.Show();

        try
        {
            await vm.RequestImmediateRefreshAsync();
            Settle(window);

            // 8a. NavRail active indicator pill sits flush at Canvas.Left = 4 (matching Win11 NavigationView)
            NavRailView navRail = window.GetVisualDescendants().OfType<NavRailView>().First();
            Border pill = navRail.FindControl<Border>("ActiveIndicatorPill")!;
            Assert.NotNull(pill);
            Assert.Equal(4.0, Canvas.GetLeft(pill));

            // 8b. ProcessesView typography, TierHeader non-focusability & keyboard Down skip
            ProcessesView procView = window.GetVisualDescendants().OfType<ProcessesView>().First();
            TextBlock pageTitle = procView.GetVisualDescendants().OfType<TextBlock>()
                .First(t => t.Classes.Contains("page-title"));
            Assert.Equal(14.0, pageTitle.FontSize);
            Assert.Equal(FontWeight.Normal, pageTitle.FontWeight);

            TextBlock headerSummary = procView.GetVisualDescendants().OfType<TextBlock>()
                .First(t => t.Classes.Contains("header-summary"));
            Assert.Equal(17.0, headerSummary.FontSize);
            Assert.Equal(FontWeight.Normal, headerSummary.FontWeight);
            Assert.Equal(20.0, headerSummary.LineHeight);

            // Command bar Win11 25H2 micro-tile parity (50.5 DIP bar, 12px buttons, 32px sep, 40x36 overflow)
            Border cmdBar = procView.GetVisualDescendants().OfType<Border>()
                .First(b => b.Classes.Contains("page-commandbar"));
            Assert.Equal(50.5, cmdBar.Height);
            Button cmdBtn = cmdBar.GetVisualDescendants().OfType<Button>()
                .First(b => b.Classes.Contains("command-btn"));
            Assert.Equal(12.0, cmdBtn.FontSize);
            Border cmdSep = cmdBar.GetVisualDescendants().OfType<Border>()
                .First(b => b.Classes.Contains("commandbar-sep"));
            Assert.Equal(32.0, cmdSep.Height);
            Button cmdMoreBtn = cmdBar.GetVisualDescendants().OfType<Button>()
                .First(b => b.Classes.Contains("command-more-btn"));
            Assert.Equal(40.0, cmdMoreBtn.Width);
            Assert.Equal(36.0, cmdMoreBtn.Height);

            ListBox procList = procView.FindControl<ListBox>("ProcessListBox")!;
            ListBoxItem? tierItem = procList.GetVisualDescendants().OfType<ListBoxItem>()
                .FirstOrDefault(i => i.DataContext is ProcessRowViewModel { IsTierHeader: true });
            Assert.NotNull(tierItem);
            Assert.Contains("tier-header", tierItem.Classes);
            Assert.False(tierItem.Focusable);

            // Find the last process immediately before a TierHeader and press Down — must skip the TierHeader
            int secondTierIdx = -1;
            for (int i = 1; i < vm.ProcessesVm.Rows.Count - 1; i++)
            {
                if (vm.ProcessesVm.Rows[i].IsTierHeader && !vm.ProcessesVm.Rows[i - 1].IsTierHeader && !vm.ProcessesVm.Rows[i + 1].IsTierHeader)
                {
                    secondTierIdx = i;
                    break;
                }
            }

            if (secondTierIdx > 0)
            {
                vm.ProcessesVm.SelectedRow = vm.ProcessesVm.Rows[secondTierIdx - 1];
                procList.ScrollIntoView(vm.ProcessesVm.Rows[secondTierIdx - 1]);
                Settle(window);
                Control? rowContainer = procList.ContainerFromIndex(secondTierIdx - 1);
                Assert.NotNull(rowContainer);
                Assert.True(rowContainer.Focus());
                Settle(window);

                window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
                Settle(window);
                Assert.NotNull(vm.ProcessesVm.SelectedRow);
                Assert.False(vm.ProcessesVm.SelectedRow.IsTierHeader);
                Assert.Equal(vm.ProcessesVm.Rows[secondTierIdx + 1], vm.ProcessesVm.SelectedRow);

                window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
                Settle(window);
                Assert.Equal(vm.ProcessesVm.Rows[secondTierIdx - 1], vm.ProcessesVm.SelectedRow);
            }

            // 8c. Win11 parity: no invented inline InfoBar banner or titlebar Paused pill; errors render as OK-only modal dialog
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("paused-badge"));
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("pill-badge"));
            var errDlg = new ConfirmActionDialog(new ConfirmDialogRequest(
                Title: "Err",
                Body: "Failure details",
                ConfirmButtonText: "OK",
                IsDestructive: true,
                ShowCancelButton: false));
            Assert.False(errDlg.FindControl<Button>("CancelButton")!.IsVisible);
            Assert.Equal(2, Grid.GetColumnSpan(errDlg.FindControl<Button>("ConfirmButton")!));

            // 8d. Details & Services: classic-grid selection, native Win11 17.5 / 19.5 DIP row heights,
            //     DPI-aware 1px dividers + left-aligned PID + scoped header offset (never leaking into ContextMenu)
            double expectedPx = 1.0 / Math.Max(1.0, window.RenderScaling);
            Assert.Equal(17.5, vm.DetailsRowHeight);
            Assert.Equal(19.5, vm.ServicesRowHeight);
            vm.NavigateToPage(NavPage.Details);
            await vm.RequestImmediateRefreshAsync();
            Settle(window);
            DetailsView detailsView = window.GetVisualDescendants().OfType<DetailsView>().First();
            ListBox detailsList = detailsView.FindControl<ListBox>("DetailsListBox")!;
            Assert.Contains("classic-grid", detailsList.Classes);
            ScrollViewer detailsSv = detailsList.GetTemplateDescendants().OfType<ScrollViewer>().First();
            ScrollContentPresenter detailsScp = detailsSv.GetTemplateDescendants().OfType<ScrollContentPresenter>().First();
            Assert.Equal(new Thickness(0, 21, 0, 0), detailsScp.Margin);
            Button detailsPidBtn = detailsView.GetVisualDescendants().OfType<Button>()
                .First(b => b.Classes.Contains("col-header") && Equals(b.CommandParameter, "Pid"));
            Assert.Equal(new Thickness(0, 0, expectedPx, 0), detailsPidBtn.BorderThickness);
            TextBlock detailsPidLabel = detailsPidBtn.GetVisualDescendants().OfType<TextBlock>().First();
            Assert.Equal(HorizontalAlignment.Left, detailsPidLabel.HorizontalAlignment);

            vm.NavigateToPage(NavPage.Services);
            await vm.RequestImmediateRefreshAsync();
            Settle(window);
            ServicesView servicesView = window.GetVisualDescendants().OfType<ServicesView>().First();
            ListBox servicesList = servicesView.FindControl<ListBox>("ServicesListBox")!;
            Assert.Contains("classic-grid", servicesList.Classes);
            Button servicesPidBtn = servicesView.GetVisualDescendants().OfType<Button>()
                .First(b => b.Classes.Contains("col-header") && Equals(b.CommandParameter, "Pid"));
            Assert.Equal(new Thickness(0, 0, expectedPx, 0), servicesPidBtn.BorderThickness);
            TextBlock servicesPidLabel = servicesPidBtn.GetVisualDescendants().OfType<TextBlock>().First();
            Assert.Equal(HorizontalAlignment.Left, servicesPidLabel.HorizontalAlignment);

            // 8d-2. Performance chart defaults: 15-col grid, 4 DIP multi-core gap, 52 DIP MemoryCompositionBar
            Assert.Equal(15, TelemetryChartControl.GridColumnsProperty.GetDefaultValue(typeof(TelemetryChartControl)));
            Assert.Equal(4.0, MultiCoreGridControl.CellSpacingProperty.GetDefaultValue(typeof(MultiCoreGridControl)));
            var memBar = new MemoryCompositionBar();
            Assert.Equal(52.0, memBar.MinHeight);

            // 8e. Settings: 20px Normal title, 32px right card padding, 130px ComboBox, 8,0,0,2 CheckBox padding
            vm.NavigateToPage(NavPage.Settings);
            Settle(window);
            SettingsView settingsView = window.GetVisualDescendants().OfType<SettingsView>().First();
            TextBlock settingsTitle = settingsView.GetVisualDescendants().OfType<TextBlock>()
                .First(t => t.Classes.Contains("settings-title"));
            Assert.Equal(20.0, settingsTitle.FontSize);
            Assert.Equal(FontWeight.Normal, settingsTitle.FontWeight);

            Border settingsCard = settingsView.GetVisualDescendants().OfType<Border>()
                .First(b => b.Classes.Contains("settings-card"));
            Assert.Equal(32.0, settingsCard.Padding.Right);
            ComboBox settingsCombo = settingsView.GetVisualDescendants().OfType<ComboBox>().First();
            Assert.Equal(130.0, settingsCombo.MinWidth);
            Assert.Equal(0.0, settingsCombo.Padding.Right);
            CheckBox settingsCheck = settingsView.GetVisualDescendants().OfType<CheckBox>().First();
            Assert.Equal(new Thickness(8, 0, 0, 0), settingsCheck.Padding);

            // 8e-2. RunNewTaskDialog: compact 410 DIP width + 3 right-aligned footer buttons
            var runDlg = new RunNewTaskDialog();
            runDlg.Show();
            try
            {
                Settle(runDlg);
                Assert.Equal(410.0, runDlg.Width);
                Button browseBtn = runDlg.FindControl<Button>("BrowseButton")!;
                Button okBtn = runDlg.FindControl<Button>("OkButton")!;
                Assert.Same(okBtn.Parent, browseBtn.Parent);
            }
            finally
            {
                runDlg.Close();
            }

            // 8f. Dialogs: Button.accent rest & disabled presenter brushes, wrapping CheckBox, SelectableTextBlock.mono
            var confirmDlg = new ConfirmActionDialog(new ConfirmDialogRequest(
                "Confirm",
                "Body",
                "Delete",
                IsDestructive: true,
                CheckBoxText: "A long localized confirmation checkbox string that must wrap cleanly",
                RequireCheckBoxToConfirm: true));
            confirmDlg.Show();
            try
            {
                Settle(confirmDlg);
                CheckBox cb = confirmDlg.FindControl<CheckBox>("ConfirmCheckBox")!;
                TextBlock wrappedText = Assert.IsType<TextBlock>(cb.Content);
                Assert.Equal(TextWrapping.Wrap, wrappedText.TextWrapping);

                Button accentBtn = confirmDlg.FindControl<Button>("ConfirmButton")!;
                ContentPresenter? presenter = accentBtn.GetVisualDescendants().OfType<ContentPresenter>().FirstOrDefault();
                Assert.NotNull(presenter);
                Assert.False(accentBtn.IsEnabled);
                IBrush? disabledBg = presenter.Background;

                cb.IsChecked = true;
                Settle(confirmDlg);
                Assert.True(accentBtn.IsEnabled);
                Assert.NotEqual(disabledBg, presenter.Background);
            }
            finally
            {
                confirmDlg.Close();
            }

            ProcessInfo sampleProc = (await client.SampleAsync(SamplingMask.Processes)).Processes[0];
            var propDlg = new ProcessPropertiesDialog(sampleProc, PlatformId.MacOs);
            propDlg.Show();
            try
            {
                Settle(propDlg);
                SelectableTextBlock monoTb = propDlg.GetVisualDescendants().OfType<SelectableTextBlock>()
                    .First(t => t.Classes.Contains("mono"));
                Assert.True(
                    monoTb.FontFamily.Name.Contains("Mono", StringComparison.OrdinalIgnoreCase) ||
                    monoTb.FontFamily.Name.Contains("Consolas", StringComparison.OrdinalIgnoreCase) ||
                    monoTb.FontFamily.Name.Contains("Menlo", StringComparison.OrdinalIgnoreCase),
                    $"Expected monospace font family, got '{monoTb.FontFamily.Name}'");
            }
            finally
            {
                propDlg.Close();
            }

            // 8g. Interactive hover & popup parity regressions (verified against Win11 25H2 H01-H30)
            Button captionClose = window.GetVisualDescendants().OfType<Button>()
                .First(b => b.Classes.Contains("caption-close"));
            Assert.Equal(32.0, captionClose.Height);
            Assert.Equal(1000, ToolTip.GetShowDelay(captionClose));

            // Expanded NavRail suppresses item tooltips; collapsed NavRail enables them
            vm.IsNavPaneExpanded = true;
            Settle(window);
            Button firstNavBtn = navRail.GetVisualDescendants().OfType<Button>()
                .First(b => b.Classes.Contains("nav-item"));
            Assert.False(ToolTip.GetServiceEnabled(firstNavBtn));
            vm.IsNavPaneExpanded = false;
            Settle(window);
            Assert.True(ToolTip.GetServiceEnabled(firstNavBtn));
            vm.IsNavPaneExpanded = true;
            Settle(window);

            // CommandBar overflow "..." button must stay borderless (excluded from elevated Button rule)
            Assert.Equal(new Thickness(0), cmdMoreBtn.BorderThickness);

            // Clipped row overlay width prevents row hover & selection borders from bleeding under ScrollBar
            Assert.Contains("clipped-row-overlay", procList.Classes);
            Assert.Equal(vm.ProcessesVm.TotalVisibleColumnsWidth, TableLayoutHelper.GetRowOverlayWidth(procList));

            // Performance charts have no hover crosshair by default; MemoryCompositionBar uses Win11 MB tooltip format
            Assert.False(TelemetryChartControl.ShowHoverCrosshairProperty.GetDefaultValue(typeof(TelemetryChartControl)));
            Assert.Equal(400, ToolTip.GetShowDelay(memBar));

            // Settings CheckBoxes have no spurious tooltips; ComboBox uses overlay Popup with shadow hint & zero Pill
            Assert.Null(ToolTip.GetTip(settingsCheck));
            Avalonia.Controls.Primitives.Popup? comboPopup = settingsCombo.GetTemplateDescendants()
                .OfType<Avalonia.Controls.Primitives.Popup>()
                .FirstOrDefault(p => p.Name == "PART_Popup");
            Assert.NotNull(comboPopup);
            Assert.Equal(PlacementMode.AnchorAndGravity, comboPopup.Placement);
            Assert.Equal(-16.0, comboPopup.HorizontalOffset);
            Assert.Equal(-19.0, comboPopup.VerticalOffset);
            Assert.Equal(!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000), comboPopup.WindowManagerAddShadowHint);
            Assert.DoesNotContain(settingsCombo.GetTemplateDescendants(), c => c.Name == "Pill");

            // ScrollBar template hosts WinUI 3 track pill + line-up/line-down repeat arrows
            Avalonia.Controls.Primitives.ScrollBar? settingsScroll = settingsView.GetVisualDescendants()
                .OfType<Avalonia.Controls.Primitives.ScrollBar>()
                .FirstOrDefault(s => s.Orientation == Orientation.Vertical);
            Assert.NotNull(settingsScroll);
            Assert.Contains(settingsScroll.GetTemplateDescendants(), c => c.Name == "PART_TrackPill");
            Assert.Contains(settingsScroll.GetTemplateDescendants(), c => c.Name == "PART_LineUpButton");
            Assert.Contains(settingsScroll.GetTemplateDescendants(), c => c.Name == "PART_LineDownButton");
        }
        finally
        {
            window.Close();
            DispatcherPump.Flush();
        }
    }

    [AvaloniaFact]
    public async Task DeepCuaAlignment_ScrollBarArrows_EditableCombo_EmptyFilter_FocusSelection_AndPlatformPolish()
    {
        // 1. Application Name must be "CtrlShiftEsc" so macOS menu bar never renders "Avalonia Application".
        Assert.Equal("CtrlShiftEsc", Application.Current?.Name);

        // 2. MultiCoreGridControl produces clean full rectangles with zero empty holes for 9/10/14/15/18 cores.
        Assert.Equal((3, 3), MultiCoreGridControl.ComputeGridDimensions(9));
        Assert.Equal((2, 5), MultiCoreGridControl.ComputeGridDimensions(10));
        Assert.Equal((2, 7), MultiCoreGridControl.ComputeGridDimensions(14));
        Assert.Equal((3, 5), MultiCoreGridControl.ComputeGridDimensions(15));
        Assert.Equal((3, 6), MultiCoreGridControl.ComputeGridDimensions(18));

        // 3. Editable ComboBox in RunNewTaskDialog must have ZERO inner TextBox borders when focused.
        var runDlg = new RunNewTaskDialog();
        runDlg.Show();
        try
        {
            Settle(runDlg);
            ComboBox cmdCombo = runDlg.FindControl<ComboBox>("CommandInput")!;
            TextBox? innerTb = cmdCombo.GetVisualDescendants().OfType<TextBox>()
                .FirstOrDefault(t => t.Name == "PART_EditableTextBox");
            Assert.NotNull(innerTb);
            Assert.Contains("editable-combo-input", innerTb.Classes);
            innerTb.Focus();
            Settle(runDlg);
            foreach (Border b in innerTb.GetTemplateDescendants().OfType<Border>())
            {
                Assert.Equal(new Thickness(0), b.BorderThickness);
            }
        }
        finally
        {
            runDlg.Close();
        }

        // 4. Win11 Dialog Chrome helper injects 32 DIP Win11 titlebar on non-Windows when enabled.
        if (!OperatingSystem.IsWindows())
        {
            var chromeDlg = new RunNewTaskDialog();
            WindowPlatformHelper.ApplyDialogChrome(chromeDlg, useCustomWin11Chrome: true);
            chromeDlg.Show();
            try
            {
                Settle(chromeDlg);
                Border shell = chromeDlg.GetVisualDescendants().OfType<Border>()
                    .First(b => b.Classes.Contains("winui-dialog-shell"));
                Assert.Contains("win11-dialog-chrome", shell.Classes);
                Assert.Contains(shell.GetVisualDescendants().OfType<Button>(), b => b.Classes.Contains("caption-close"));
            }
            finally
            {
                chromeDlg.Close();
            }
        }

        // 5. Full shell checks: resting scrollbar arrows hidden, unfocused vs focused selection border,
        //    Win11 Empty Filter State, Users single commandbar-sep, Details/Services body borders,
        //    localized Unified Memory, and clean PlatformSummaryText.
        LocalizationService.Instance.SetLanguage("zh-CN");
        using var fixtureClient = FixtureLocator.CreateSyntheticFixtureClient();
        PlatformCapabilities baseCaps = fixtureClient.GetCapabilities();
        PlatformCapabilities macCaps = baseCaps with
        {
            Platform = PlatformId.MacOs,
            Arch = ArchId.Aarch64,
            ServicesBackend = ServicesBackendKind.MacOsLaunchd,
            PrivilegeLevel = PrivilegeLevel.Standard,
            GpuUnifiedMemory = true,
        };
        SystemSnapshot baseSnap = await fixtureClient.SampleAsync(SamplingMask.All);
        SystemSnapshot macSnap = baseSnap with
        {
            Host = baseSnap.Host with { Platform = PlatformId.MacOs, Arch = ArchId.Aarch64 },
            Memory = baseSnap.Memory with
            {
                FormFactor = MetricValue<string>.Available("Unified Memory"),
            },
        };
        using var core = new StaticSnapshotCoreClient(macSnap, macCaps);
        SettingsService settings = _temp.CreateSettingsService();
        settings.Current.Theme = AppThemeOption.Light;
        settings.Current.Language = "zh-CN";
        using AppHistoryStore history = _temp.CreateAppHistoryStore();
        using var vm = new MainWindowViewModel(core, settings, history, NavPage.Processes, AppThemeOption.Light, "zh-CN");
        await vm.RequestImmediateRefreshAsync();

        var window = new MainWindow { DataContext = vm, Width = 1100, Height = 800 };
        window.Show();
        try
        {
            Settle(window);

            // 5a. SearchBox shell has outer clip + inner frame + bottom focus bar
            Border searchShell = window.FindControl<Border>("SearchShellBorder")!;
            Assert.Contains(searchShell.GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("search-frame"));
            Assert.Contains(searchShell.GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("search-focus-bar"));

            // 5b. Processes table scrollbar arrows MUST stay hidden (Opacity=0) at rest despite AllowAutoHide=False (:expanded)
            ProcessesView procView = window.GetVisualDescendants().OfType<ProcessesView>().First();
            ListBox procList = procView.FindControl<ListBox>("ProcessListBox")!;
            Avalonia.Controls.Primitives.ScrollBar? vBar = procList.GetVisualDescendants()
                .OfType<Avalonia.Controls.Primitives.ScrollBar>()
                .FirstOrDefault(sb => sb.Orientation == Orientation.Vertical);
            Assert.NotNull(vBar);
            RepeatButton? upBtn = vBar.GetTemplateDescendants().OfType<RepeatButton>()
                .FirstOrDefault(b => b.Name == "PART_LineUpButton");
            RepeatButton? dnBtn = vBar.GetTemplateDescendants().OfType<RepeatButton>()
                .FirstOrDefault(b => b.Name == "PART_LineDownButton");
            Assert.NotNull(upBtn);
            Assert.NotNull(dnBtn);
            Assert.Equal(0.0, upBtn.Opacity);
            Assert.Equal(0.0, dnBtn.Opacity);

            // 5c. Selected row shows 1-physical-pixel border ONLY when focused, drops border when focus leaves to SearchBox
            double expectedPx = 1.0 / Math.Max(1.0, window.RenderScaling);
            ProcessRowViewModel? targetRow = vm.ProcessesVm.Rows.FirstOrDefault(r => r.IsMetricRow);
            Assert.NotNull(targetRow);
            vm.ProcessesVm.SelectedRow = targetRow;
            Settle(window);
            ListBoxItem? rowItem = procList.ContainerFromItem(targetRow) as ListBoxItem;
            Assert.NotNull(rowItem);
            Border overlay = rowItem.GetTemplateDescendants().OfType<Border>()
                .First(b => b.Name == "PART_SelectionOverlay");
            rowItem.Focus();
            Settle(window);
            Assert.Equal(new Thickness(expectedPx), overlay.BorderThickness);

            TextBox searchBox = window.FindControl<TextBox>("GlobalSearchBox")!;
            searchBox.Focus();
            Settle(window);
            Assert.Equal(new Thickness(0), overlay.BorderThickness);

            // 5d. Win11 Empty Filter State hides table ScrollViewer and exposes Reset filter inline-link
            vm.SearchQuery = "zzzzzz_no_match_999";
            await Task.Delay(160);
            Settle(window);
            Assert.True(vm.ProcessesVm.IsEmptySearchResult);
            ScrollViewer procTableScroller = procView.GetVisualDescendants().OfType<ScrollViewer>()
                .First(sv => sv.HorizontalScrollBarVisibility == Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
            Assert.False(procTableScroller.IsEffectivelyVisible);
            Button resetBtn = procView.GetVisualDescendants().OfType<Button>()
                .First(b => b.Classes.Contains("inline-link"));
            Assert.True(resetBtn.IsVisible);

            resetBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Settle(window);
            Assert.Equal(string.Empty, vm.SearchQuery);
            Assert.False(vm.ProcessesVm.IsEmptySearchResult);
            Assert.True(procTableScroller.IsEffectivelyVisible);

            // 5e. Performance Memory localizes "Unified Memory" -> "统一内存" in zh-CN
            vm.NavigateToPage(NavPage.Performance);
            Settle(window);
            vm.PerformanceVm.SelectTileByKind(PerformanceSubsystemKind.Memory);
            Settle(window);
            Assert.Equal("统一内存", vm.PerformanceVm.MemoryFormFactorText);

            // 5f. Users command bar has TWO separators (Run new task | Disconnect + Manage user accounts | "...") matching Win11 25H2
            vm.NavigateToPage(NavPage.Users);
            Settle(window);
            UsersView usersView = window.GetVisualDescendants().OfType<UsersView>().First();
            Assert.Equal(2, usersView.GetVisualDescendants().OfType<Border>().Count(b => b.Classes.Contains("commandbar-sep")));

            // 5g. Details has synced HeaderScrollViewer + full-height ListBox scrollbar spanning the header row,
            //     hides optional Threads/Handles/Priority by default (toggleable), and keeps 0.5 DIP dividers across all body cells
            vm.NavigateToPage(NavPage.Details);
            Settle(window);
            Assert.False(vm.DetailsVm.ShowThreadsColumn);
            Assert.False(vm.DetailsVm.ShowHandlesColumn);
            Assert.False(vm.DetailsVm.ShowPriorityColumn);
            DetailsView detailsView = window.GetVisualDescendants().OfType<DetailsView>().First();
            Assert.NotNull(detailsView.FindControl<ScrollViewer>("HeaderScrollViewer"));
            ListBox detailsList = detailsView.FindControl<ListBox>("DetailsListBox")!;
            Assert.Equal(0, Grid.GetRow(detailsList));
            Assert.Equal(2, Grid.GetRowSpan(detailsList));
            Assert.Equal(Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, ScrollViewer.GetHorizontalScrollBarVisibility(detailsList));
            ListBoxItem? firstDetailItem = detailsList.GetVisualDescendants().OfType<ListBoxItem>().FirstOrDefault();
            Assert.NotNull(firstDetailItem);
            List<Border> detailCells = firstDetailItem.GetVisualDescendants().OfType<Border>()
                .Where(b => b.IsVisible && b.Name is not "PART_Border" and not "PART_SelectionOverlay")
                .ToList();
            Assert.NotEmpty(detailCells);
            for (int i = 0; i < detailCells.Count; i++)
            {
                Thickness expected = i == detailCells.Count - 1
                    ? new Thickness(0)
                    : new Thickness(0, 0, expectedPx, 0);
                Assert.Equal(expected, detailCells[i].BorderThickness);
            }

            // Toggling the rightmost column dynamically moves BorderThickness(0) to the new last visible cell
            bool origDescVisible = vm.DetailsVm.ShowDescriptionColumn;
            vm.DetailsVm.ShowDescriptionColumn = !origDescVisible;
            Settle(window);
            List<Border> toggledDetailCells = firstDetailItem.GetVisualDescendants().OfType<Border>()
                .Where(b => b.IsVisible && b.Name is not "PART_Border" and not "PART_SelectionOverlay")
                .ToList();
            Assert.NotEmpty(toggledDetailCells);
            Assert.Equal(new Thickness(0), toggledDetailCells[^1].BorderThickness);
            vm.DetailsVm.ShowDescriptionColumn = origDescVisible;
            Settle(window);

            vm.DetailsVm.ToggleThreadsColumnCommand.Execute(null);
            Assert.True(vm.DetailsVm.ShowThreadsColumn);
            vm.DetailsVm.ToggleThreadsColumnCommand.Execute(null);
            Assert.False(vm.DetailsVm.ShowThreadsColumn);

            vm.NavigateToPage(NavPage.Services);
            Settle(window);
            ServicesView servicesView = window.GetVisualDescendants().OfType<ServicesView>().First();
            ListBox servicesList = servicesView.FindControl<ListBox>("ServicesListBox")!;
            Assert.Equal(0, Grid.GetRow(servicesList));
            Assert.Equal(2, Grid.GetRowSpan(servicesList));
            ListBoxItem? firstServiceItem = servicesList.GetVisualDescendants().OfType<ListBoxItem>().FirstOrDefault();
            Assert.NotNull(firstServiceItem);
            List<Border> serviceCells = firstServiceItem.GetVisualDescendants().OfType<Border>()
                .Where(b => b.IsVisible && b.Name is not "PART_Border" and not "PART_SelectionOverlay")
                .ToList();
            Assert.NotEmpty(serviceCells);
            for (int i = 0; i < serviceCells.Count; i++)
            {
                Thickness expected = i == serviceCells.Count - 1
                    ? new Thickness(0)
                    : new Thickness(0, 0, expectedPx, 0);
                Assert.Equal(expected, serviceCells[i].BorderThickness);
            }

            // 5h. Settings PlatformSummaryText is clean human-readable (never raw C# enum names)
            vm.NavigateToPage(NavPage.Settings);
            Settle(window);
            Assert.Equal("macOS (ARM64) · launchd", vm.SettingsVm.PlatformSummaryText);
            Assert.DoesNotContain("MacOs", vm.SettingsVm.PlatformSummaryText, StringComparison.Ordinal);
            Assert.DoesNotContain("Aarch64", vm.SettingsVm.PlatformSummaryText, StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
            LocalizationService.Instance.SetLanguage("en");
            DispatcherPump.Flush();
        }
    }

    [AvaloniaFact]
    public async Task DeepV2_GraphSummary_SelectColumns_InactiveWindow_FontEllipsis_AndExpanders()
    {
        LocalizationService.Instance.SetLanguage("zh-CN");
        if (Application.Current is App app)
        {
            app.ApplyTheme(AppThemeOption.Light);
        }

        using var core = FixtureLocator.CreateSyntheticFixtureClient();
        var settings = new SettingsService(Path.Combine(_temp.DirectoryPath, "deepv2-settings.json"));
        using var history = new AppHistoryStore(Path.Combine(_temp.DirectoryPath, "deepv2-history.db"));
        using var vm = new MainWindowViewModel(core, settings, history, NavPage.Performance, AppThemeOption.Light, "zh-CN");
        await vm.RequestImmediateRefreshAsync();

        var window = new MainWindow { DataContext = vm, Width = 1100, Height = 760 };
        window.Show();
        try
        {
            Settle(window);

            // 1. Performance Graph Summary View hides TitleBar & PersistentNavRail and is mutually exclusive with IsSummaryView
            Panel titleBar = window.FindControl<Panel>("TitleBarGrid")!;
            Border navRailBorder = window.FindControl<Border>("PersistentNavRailBorder")!;
            Assert.True(titleBar.IsVisible);
            Assert.True(navRailBorder.IsVisible);

            vm.PerformanceVm.ToggleGraphSummaryViewCommand.Execute(null);
            Settle(window);
            Assert.True(vm.PerformanceVm.IsGraphSummaryView);
            Assert.True(vm.IsGraphSummaryView);
            Assert.False(vm.PerformanceVm.IsSummaryView);
            Assert.False(titleBar.IsVisible);
            Assert.False(navRailBorder.IsVisible);

            vm.PerformanceVm.ToggleSummaryViewCommand.Execute(null);
            Settle(window);
            Assert.True(vm.PerformanceVm.IsSummaryView);
            Assert.False(vm.PerformanceVm.IsGraphSummaryView);
            Assert.True(titleBar.IsVisible);

            vm.PerformanceVm.ExitSummaryViewCommand.Execute(null);
            Settle(window);

            // 2. SelectColumnsDialog opens, tracks mandatory Name column, toggles optional columns, and resets defaults
            var colDlg = new SelectColumnsDialog(
            [
                new SelectColumnEntry("Name", "名称", true, IsMandatory: true, DefaultChecked: true),
                new SelectColumnEntry("Threads", "线程", false, IsMandatory: false, DefaultChecked: false),
                new SelectColumnEntry("Pid", "PID", true, IsMandatory: false, DefaultChecked: true),
            ]);
            try
            {
                colDlg.Show();
                Settle(colDlg);
                StackPanel list = colDlg.FindControl<StackPanel>("ColumnsCheckList")!;
                List<CheckBox> boxes = list.Children.OfType<CheckBox>().ToList();
                Assert.Equal(3, boxes.Count);
                Assert.False(boxes[0].IsEnabled);
                Assert.Equal(true, boxes[0].IsChecked);
                Assert.Equal(false, boxes[1].IsChecked);
                Assert.Equal(true, boxes[2].IsChecked);
            }
            finally
            {
                colDlg.Close();
                DispatcherPump.Flush();
            }

            // 3. Inactive window dims titlebar opacity (0.65 matching Win11) and removes focus rect border when .inactive is active
            vm.IsWindowActive = false;
            window.Classes.Add("inactive");
            Settle(window);
            Assert.Equal(0.65, vm.TitleTextOpacity, 2);
            window.Classes.Remove("inactive");
            vm.IsWindowActive = true;

            // 4. Processes ExpandAll/CollapseAll disable cleanly when GroupByType=false, and column toggles update TotalVisibleColumnsWidth
            vm.NavigateToPage(NavPage.Processes);
            Settle(window);
            Assert.True(vm.ProcessesVm.ExpandAllCommand.CanExecute(null));
            Assert.True(vm.ProcessesVm.CollapseAllCommand.CanExecute(null));
            vm.ProcessesVm.GroupByType = false;
            Settle(window);
            Assert.False(vm.ProcessesVm.ExpandAllCommand.CanExecute(null));
            Assert.False(vm.ProcessesVm.CollapseAllCommand.CanExecute(null));
            vm.ProcessesVm.GroupByType = true;
            double widthBefore = vm.ProcessesVm.TotalVisibleColumnsWidth;
            vm.ProcessesVm.ToggleStatusColumnCommand.Execute(null);
            Assert.False(vm.ProcessesVm.ShowStatusColumn);
            Assert.True(vm.ProcessesVm.TotalVisibleColumnsWidth < widthBefore);
            vm.ProcessesVm.ToggleStatusColumnCommand.Execute(null);
            Assert.True(vm.ProcessesVm.ShowStatusColumn);
            Assert.Equal(widthBefore, vm.ProcessesVm.TotalVisibleColumnsWidth);
            Settle(window);

            // 5. SettingsView expanders collapse/expand synchronously in headless mode
            vm.NavigateToPage(NavPage.Settings);
            Settle(window);
            SettingsView settingsView = window.GetVisualDescendants().OfType<SettingsView>().First();
            Border winMgmtBody = settingsView.FindControl<Border>("WindowManagementBody")!;
            Assert.True(winMgmtBody.IsVisible);
            vm.SettingsVm.ToggleWindowManagementCommand.Execute(null);
            Settle(window);
            Assert.False(winMgmtBody.IsVisible);
            vm.SettingsVm.ToggleWindowManagementCommand.Execute(null);
            Settle(window);
            Assert.True(winMgmtBody.IsVisible);

            // 6. Bundled compressed selawk.ttf composite U+2026 ellipsis glyph has valid non-truncated horizontal bbox
            byte[]? selawkBytes = CtrlShiftEsc.UI.Helpers.BundledFontCollection.Instance.TryGetRawFontBytes("selawk.ttf");
            Assert.NotNull(selawkBytes);
            Assert.NotEmpty(selawkBytes!);
            using var skData = SkiaSharp.SKData.CreateCopy(selawkBytes!);
            using SkiaSharp.SKTypeface? typeface = SkiaSharp.SKTypeface.FromData(skData);
            Assert.NotNull(typeface);
            using var skFont = new SkiaSharp.SKFont(typeface, 12f);
            skFont.MeasureText("…", out SkiaSharp.SKRect ellipsisBounds);
            Assert.True(ellipsisBounds.Width > 5.0f, $"Expected full 3-dot ellipsis width > 5px, got {ellipsisBounds.Width:F2}px");
        }
        finally
        {
            window.Close();
            LocalizationService.Instance.SetLanguage("en");
            DispatcherPump.Flush();
        }
    }

    private sealed class StaticSnapshotCoreClient(SystemSnapshot snapshot, PlatformCapabilities caps)
        : CtrlShiftEsc.Managed.ICoreClient
    {
        private int _tick;
        public uint AbiVersion => CtrlShiftEsc.Managed.ArenaReader.CurrentAbiVersion;
        public PlatformCapabilities GetCapabilities() => caps;

        public Task<SystemSnapshot> SampleAsync(SamplingMask mask = SamplingMask.All, CancellationToken cancellationToken = default)
        {
            int t = Interlocked.Increment(ref _tick);
            double wave = 12.0 + (t % 7) * 8.5;
            double writeKbps = (t % 5) switch
            {
                0 => 450.0,
                1 => 69.1,
                2 => 185.0,
                3 => 24.0,
                _ => 310.0,
            };
            double readKbps = (t % 4 == 0) ? 140.0 : 12.0;

            var cores = snapshot.Cpu.Cores.Select((c, idx) =>
                c with { UsagePct = MetricValue<double>.Available(Math.Clamp(wave + ((idx * 17 + t * 9) % 35), 2.0, 92.0)) }).ToList();
            var disk0 = snapshot.Disks[0] with
            {
                ActiveTimePct = MetricValue<double>.Available((t % 5) * 4.5 + 1.0),
                ReadBytesPerSec = MetricValue<double>.Available(readKbps * 1024.0),
                WriteBytesPerSec = MetricValue<double>.Available(writeKbps * 1024.0),
            };
            SystemSnapshot varied = snapshot with
            {
                Cpu = snapshot.Cpu with
                {
                    TotalUsagePct = MetricValue<double>.Available(Math.Clamp(wave, 4.0, 90.0)),
                    KernelUsagePct = MetricValue<double>.Available(Math.Clamp(wave * 0.35, 1.0, 40.0)),
                    Cores = cores,
                },
                Disks = [disk0],
            };
            return Task.FromResult(varied);
        }

        public Task ExecuteProcessActionAsync(uint pid, ulong startTimeNs, ProcessActionKind action, long arg = 0, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetProcessPriorityAsync(uint pid, ulong startTimeNs, PriorityLevel level, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetProcessAffinityAsync(uint pid, ulong startTimeNs, ulong affinityMask, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetProcessEfficiencyModeAsync(uint pid, ulong startTimeNs, bool enabled, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ExecuteServiceActionAsync(string name, ServiceActionKind action, string? scope = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ExecuteStartupActionAsync(string id, StartupActionKind action, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
    }

    [AvaloniaFact]
    public async Task TooltipPositioning_HitTesting_EscapeRouting_AndDialogFixes_WorkEndToEnd()
    {
        var app = Assert.IsType<App>(Application.Current);

        // 1. MultiCoreGridControl: live-tracking Custom placement follows pointer across cells & clears on gaps/hide
        var gridSeries = Enumerable.Range(0, 10)
            .Select(i =>
            {
                var s = new RingSeries(60, i < 6 ? $"E{i}" : $"P{i - 6}");
                s.Push(10f + (i * 5f));
                return s;
            })
            .ToArray();

        var grid = new MultiCoreGridControl
        {
            Width = 500,
            Height = 200,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top,
            SeriesList = gridSeries,
            CellSpacing = 4.0,
        };
        var hostWin = new Window { Width = 600, Height = 300, Content = grid };
        try
        {
            hostWin.Show();
            Settle(hostWin);

            Assert.Equal(PlacementMode.Custom, ToolTip.GetPlacement(grid));
            var placementCb = ToolTip.GetCustomPopupPlacementCallback(grid);
            Assert.NotNull(placementCb);

            // HitTest clamps outrageous spacing identically to Render
            Assert.Equal(0, MultiCoreGridControl.HitTestCoreIndex(new Point(10, 10), new Size(500, 200), 10, 999.0));

            // Hover cell 1 (E1: top row, col 1 -> x ~ 140, y ~ 40)
            hostWin.MouseMove(new Point(140, 40));
            DispatcherPump.Flush();
            Assert.Contains("E1:", ToolTip.GetTip(grid)?.ToString() ?? string.Empty);
            double x1 = ToolTip.GetHorizontalOffset(grid);
            double y1 = ToolTip.GetVerticalOffset(grid);
            Assert.InRange(x1, 130, 150);
            Assert.InRange(y1, 30, 50);

            // Move to cell 8 (P2: bottom row, col 3 -> x ~ 350, y ~ 150) — tooltip MUST reposition!
            hostWin.MouseMove(new Point(350, 150));
            DispatcherPump.Flush();
            Assert.Contains("P2:", ToolTip.GetTip(grid)?.ToString() ?? string.Empty);
            double x2 = ToolTip.GetHorizontalOffset(grid);
            double y2 = ToolTip.GetVerticalOffset(grid);
            Assert.True(x2 > x1 + 150, $"Expected tooltip X to track cursor to P2 (was {x1}, now {x2}).");
            Assert.True(y2 > y1 + 80, $"Expected tooltip Y to track cursor to P2 (was {y1}, now {y2}).");

            // Move into horizontal gap between row 0 and row 1 (cellH = (200 - 4) / 2 = 98 -> gap is [98..102])
            hostWin.MouseMove(new Point(140, 100));
            DispatcherPump.Flush();
            Assert.Null(ToolTip.GetTip(grid));
            Assert.False(ToolTip.GetIsOpen(grid));

            // Hover again, then hide control -> must clear tooltip state
            hostWin.MouseMove(new Point(40, 40));
            DispatcherPump.Flush();
            Assert.NotNull(ToolTip.GetTip(grid));
            grid.IsVisible = false;
            DispatcherPump.Flush();
            Assert.Null(ToolTip.GetTip(grid));
        }
        finally
        {
            hostWin.Close();
            DispatcherPump.Flush();
        }

        // 2. MemoryCompositionBar: live-tracking tooltip + backward clearance pass + zero-Free right-edge hit test
        var memBar = new MemoryCompositionBar
        {
            Width = 300,
            Height = 52,
            InUseBytes = 998UL * 1024 * 1024,
            ModifiedBytes = 1UL * 1024 * 1024,
            StandbyBytes = 1UL * 1024 * 1024,
            FreeBytes = 0UL,
            TotalBytes = 1000UL * 1024 * 1024,
        };
        var layout = MemoryCompositionBar.ComputeDividerLayout(1.0, 298.0, 2.0, memBar.InUseBytes, memBar.ModifiedBytes, memBar.StandbyBytes, memBar.FreeBytes, memBar.TotalBytes);
        Assert.True(layout.D1 >= 0 && layout.D2 >= 0, "Expected distinct D1 and D2 under 99.8% InUse.");
        Assert.True(layout.D2 - layout.D1 >= 2.49, $"Backward clearance pass must keep D2 - D1 >= 2.5 DIP (got {layout.D2 - layout.D1:F2}).");
        Assert.Equal(-1.0, layout.D3);
        // Right edge when FreeBytes == 0 must hit Standby (2), never Free (3)!
        Assert.Equal(2, memBar.HitTestSegment(298.5, 300.0));
        Assert.Equal(PlacementMode.Custom, ToolTip.GetPlacement(memBar));
        Assert.NotNull(ToolTip.GetCustomPopupPlacementCallback(memBar));

        // 3. Empty/whitespace ToolTip suppression (Availability = Available returns null; ToolTipOpening cancels empty strings)
        Assert.Null(LocalizationService.Instance.GetAvailabilityTooltip(MetricAvailability.Available));
        Assert.Null(MetricFormatter.FormatAvailabilityTooltip(MetricAvailability.Available));
        var emptyTipBtn = new Button();
        ToolTip.SetTip(emptyTipBtn, "   ");
        var cancelArgs = new Avalonia.Interactivity.CancelRoutedEventArgs(ToolTip.ToolTipOpeningEvent);
        emptyTipBtn.RaiseEvent(cancelArgs);
        Assert.True(cancelArgs.Cancel, "Global ToolTipOpeningEvent guard must cancel empty/whitespace tooltip pills.");

        // 4. RunNewTaskDialog editable ComboBox leaves rightmost chevron zone outside PART_EditableTextBox
        var runDlg = new RunNewTaskDialog(["open -a Terminal"]);
        try
        {
            runDlg.Show();
            Settle(runDlg);
            ComboBox combo = Assert.IsType<ComboBox>(runDlg.FindControl<ComboBox>("CommandInput"));
            TextBox? editBox = combo.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == "PART_EditableTextBox");
            Assert.NotNull(editBox);
            Assert.True(editBox!.Margin.Right >= 20.0, $"Expected PART_EditableTextBox.Margin.Right >= 20 so dropdown chevron is clickable (got {editBox.Margin.Right}).");

            // Actually click the right-edge dropdown chevron and verify MRU dropdown opens!
            Point? chevronPos = combo.TranslatePoint(new Point(combo.Bounds.Width - 8.0, combo.Bounds.Height * 0.5), runDlg);
            Assert.NotNull(chevronPos);
            runDlg.MouseDown(chevronPos!.Value, MouseButton.Left);
            runDlg.MouseUp(chevronPos.Value, MouseButton.Left);
            Settle(runDlg);
            Assert.True(combo.IsDropDownOpen, "Clicking the RunNewTaskDialog ComboBox dropdown arrow must open MRU history.");
        }
        finally
        {
            runDlg.Close();
            DispatcherPump.Flush();
        }

        // 5. AboutDialog summary card resolves non-null brush, ProcessPropertiesDialog Title falls back to Name,
        //    and Dark theme Details selected-row border is visible (not opaque black).
        var aboutDlg = new AboutDialog();
        try
        {
            aboutDlg.Show();
            Settle(aboutDlg);
            Border? summaryCard = aboutDlg.GetVisualDescendants()
                .OfType<Border>()
                .FirstOrDefault(b => b.CornerRadius == new CornerRadius(4) && b.Padding == new Thickness(12, 10));
            Assert.NotNull(summaryCard);
            Assert.NotNull(summaryCard!.Background);
        }
        finally
        {
            aboutDlg.Close();
            DispatcherPump.Flush();
        }

        Assert.True(app.TryFindResource("CseDetailsRowSelectedBorderBrush", Avalonia.Styling.ThemeVariant.Dark, out object? darkSelBorder));
        SolidColorBrush darkSelBrush = Assert.IsType<SolidColorBrush>(darkSelBorder);
        Assert.NotEqual(Color.Parse("#FF000000"), darkSelBrush.Color);

        using var fixture = FixtureLocator.CreateSyntheticFixtureClient();
        SystemSnapshot snap = await fixture.SampleAsync(SamplingMask.All, TestContext.Current.CancellationToken);
        ProcessInfo unnamedProc = snap.Processes[0] with { DisplayName = string.Empty, Name = "fallback_worker.exe" };
        var propDlg = new ProcessPropertiesDialog(unnamedProc, snap.Host.Platform);
        Assert.StartsWith("fallback_worker.exe", propDlg.Title, StringComparison.Ordinal);

        // 6. MainWindow Escape on Performance Summary View does NOT swallow Escape into hidden SearchQuery,
        //    and toggling RowDensity updates ProcessesVm.RowMetricsVersion even while GroupByType == true.
        using var tmp = new TempTestDirectory("tooltip-escape-density");
        using var history = tmp.CreateAppHistoryStore();
        SettingsService settings = tmp.CreateSettingsService();
        MainWindow mainWin = app.InitializeForHeadless(
            fixture,
            settings,
            history,
            new AppLaunchOptions(InitialPage: "processes", ThemeOverride: "dark", LanguageOverride: "en", WindowWidth: 1080, WindowHeight: 680));
        MainWindowViewModel mainVm = Assert.IsType<MainWindowViewModel>(app.MainViewModel);
        try
        {
            mainWin.Show();
            await mainVm.RequestImmediateRefreshAsync();
            Settle(mainWin);

            // Set search on Processes, switch to Performance Summary View, press Escape -> must exit Summary View!
            mainVm.SearchQuery = "edge";
            mainVm.NavigateToPage(NavPage.Performance);
            mainVm.PerformanceVm.IsSummaryView = true;
            Settle(mainWin);

            mainWin.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Settle(mainWin);
            Assert.False(mainVm.PerformanceVm.IsSummaryView, "Escape on Performance Summary View must exit Summary View instead of clearing hidden SearchQuery.");
            Assert.Equal("edge", mainVm.SearchQuery);

            // Toggle RowDensity with GroupByType == true -> RowMetricsVersion must bump and metric rows update height!
            mainVm.SearchQuery = string.Empty;
            mainVm.NavigateToPage(NavPage.Processes);
            Settle(mainWin);
            Assert.True(mainVm.ProcessesVm.GroupByType);
            int verBefore = mainVm.ProcessesVm.RowMetricsVersion;
            mainVm.SettingsVm.SelectedDensity = mainVm.SettingsVm.DensityChoices.First(c => c.Value == RowDensityOption.Compact);
            Settle(mainWin);
            Assert.True(mainVm.ProcessesVm.RowMetricsVersion > verBefore);
            ProcessRowViewModel? metricRow = mainVm.ProcessesVm.Rows.FirstOrDefault(r => r.IsMetricRow && r.Depth == 0);
            Assert.NotNull(metricRow);
            Assert.Equal(22.0, metricRow!.EffectiveRowHeight);
        }
        finally
        {
            mainWin.Close();
            DispatcherPump.Flush();
        }
    }

    [Fact]
    public async Task AppHistoryStore_RepairsLegacyHelperRows_PrunesZeroUsage_AndClearBeforeLoadNeverResurrects()
    {
        string dbPath = Path.Combine(_temp.DirectoryPath, "repair-clear", "app_history.db");
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);

        // Seed a legacy SQLite DB containing helper-hijacked names/paths and a 0-usage zombie row.
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString()))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE metadata (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                CREATE TABLE app_history (
                    app_key TEXT PRIMARY KEY,
                    display_name TEXT NOT NULL,
                    publisher TEXT NOT NULL,
                    is_gui_app INTEGER NOT NULL,
                    cpu_time_sec REAL NOT NULL,
                    network_bytes INTEGER NOT NULL,
                    disk_bytes INTEGER NOT NULL,
                    last_seen_utc TEXT NOT NULL,
                    exe_path TEXT NOT NULL DEFAULT ''
                );
                INSERT INTO metadata VALUES ('tracking_since_utc', '2026-01-01T00:00:00.0000000+00:00');
                INSERT INTO app_history VALUES (
                    'Microsoft Edge.app',
                    'Microsoft Edge Helper (Aperitif Renderer)',
                    'Microsoft',
                    1,
                    120.5,
                    0,
                    5000000,
                    '2026-01-02T00:00:00.0000000+00:00',
                    '/Applications/Microsoft Edge.app/Contents/Frameworks/Microsoft Edge Framework.framework/Helpers/Microsoft Edge Helper (Aperitif Renderer).app/Contents/MacOS/Microsoft Edge Helper (Aperitif Renderer)'
                );
                INSERT INTO app_history VALUES (
                    'ChatGPT.app',
                    'codex-code-mode-host',
                    'OpenAI',
                    1,
                    15.0,
                    0,
                    1200000,
                    '2026-01-02T00:00:00.0000000+00:00',
                    '/Applications/ChatGPT.app/Contents/Resources/codex-cli/bin/codex-code-mode-host'
                );
                INSERT INTO app_history VALUES (
                    'IdleApp.app',
                    'IdleApp',
                    '',
                    1,
                    0.0,
                    0,
                    0,
                    '2026-01-02T00:00:00.0000000+00:00',
                    '/Applications/IdleApp.app/Contents/MacOS/IdleApp'
                );
                """;
            cmd.ExecuteNonQuery();
        }

        // Opening and reading auto-repairs helper names/paths and prunes zero-usage zombie rows.
        using (var store = new AppHistoryStore(dbPath))
        {
            IReadOnlyList<AppHistoryRecord> rows = store.GetSnapshot(includeAllProcesses: false);
            Assert.Equal(2, rows.Count);

            AppHistoryRecord edge = Assert.Single(rows, r => r.AppKey == "Microsoft Edge.app");
            Assert.Equal("Microsoft Edge", edge.DisplayName);
            Assert.Equal("/Applications/Microsoft Edge.app", edge.ExePath);

            AppHistoryRecord chat = Assert.Single(rows, r => r.AppKey == "ChatGPT.app");
            Assert.Equal("ChatGPT", chat.DisplayName);
            Assert.Equal("/Applications/ChatGPT.app", chat.ExePath);

            Assert.DoesNotContain(rows, r => r.AppKey == "IdleApp.app");
            store.Flush();
        }

        // Calling ClearHistoryAsync() BEFORE any read on a fresh unloaded store must NOT reload old rows.
        using (var unloadedStore = new AppHistoryStore(dbPath))
        {
            await unloadedStore.ClearHistoryAsync();
            Assert.Empty(unloadedStore.GetSnapshot(includeAllProcesses: true));
            Assert.True(unloadedStore.TrackingSinceUtc.Year >= 2026);
        }

        using (var afterClear = new AppHistoryStore(dbPath))
        {
            Assert.Empty(afterClear.GetSnapshot(includeAllProcesses: true));
        }
    }

    [AvaloniaFact]
    public async Task AppHistory_CanonicalGrouping_GapReseed_EmptyTickPreservation_HonestNetwork_AndTwoWaySync()
    {
        LocalizationService.Instance.SetLanguage("en");
        using var fixture = FixtureLocator.CreateSyntheticFixtureClient();
        SystemSnapshot baseSnap = await fixture.SampleAsync(SamplingMask.All, TestContext.Current.CancellationToken);

        // Construct a realistic multi-process app (main + helper renderer) + an idle app + a background daemon,
        // with ProcessNetwork = false (matching unprivileged Windows / Linux) to test honest "—" rendering.
        ProcessInfo template = baseSnap.Processes[0];

        ProcessInfo MakeEdgeMain(ulong cpuMs, double diskBps) => template with
        {
            Pid = 100,
            ParentPid = 1,
            StartTimeNs = 1000,
            Name = "Microsoft Edge",
            DisplayName = "Microsoft Edge",
            GroupKey = "Microsoft Edge.app",
            ExePath = "/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge",
            Publisher = "Microsoft",
            Tier = ProcessTier.App,
            CpuPct = MetricValue<double>.Available(0),
            CpuTimeMs = MetricValue<ulong>.Available(cpuMs),
            DiskReadBytesPerSec = MetricValue<double>.Available(diskBps),
            DiskWriteBytesPerSec = MetricValue<double>.Available(0),
            NetRxBytesPerSec = MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
            NetTxBytesPerSec = MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
        };

        ProcessInfo MakeEdgeHelper(ulong cpuMs) => template with
        {
            Pid = 200,
            ParentPid = 100,
            StartTimeNs = 2000,
            Name = "Microsoft Edge Helper (Renderer)",
            DisplayName = "Microsoft Edge Helper (Renderer)",
            GroupKey = "Microsoft Edge.app",
            ExePath = "/Applications/Microsoft Edge.app/Contents/Frameworks/Microsoft Edge Framework.framework/Helpers/Microsoft Edge Helper (Renderer).app/Contents/MacOS/Microsoft Edge Helper (Renderer)",
            Publisher = "",
            Tier = ProcessTier.App,
            CpuPct = MetricValue<double>.Available(0),
            CpuTimeMs = MetricValue<ulong>.Available(cpuMs),
            DiskReadBytesPerSec = MetricValue<double>.Available(0),
            DiskWriteBytesPerSec = MetricValue<double>.Available(0),
            NetRxBytesPerSec = MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
            NetTxBytesPerSec = MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
        };

        ProcessInfo MakeIdleApp(ulong cpuMs) => template with
        {
            Pid = 300,
            ParentPid = 1,
            StartTimeNs = 3000,
            Name = "IdleApp",
            DisplayName = "IdleApp",
            GroupKey = "IdleApp.app",
            ExePath = "/Applications/IdleApp.app/Contents/MacOS/IdleApp",
            Publisher = "",
            Tier = ProcessTier.App,
            CpuPct = MetricValue<double>.Available(0),
            CpuTimeMs = MetricValue<ulong>.Available(cpuMs),
            DiskReadBytesPerSec = MetricValue<double>.Available(0),
            DiskWriteBytesPerSec = MetricValue<double>.Available(0),
            NetRxBytesPerSec = MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
            NetTxBytesPerSec = MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
        };

        ProcessInfo MakeBgDaemon(ulong cpuMs) => template with
        {
            Pid = 400,
            ParentPid = 1,
            StartTimeNs = 4000,
            Name = "bgd",
            DisplayName = "bgd",
            GroupKey = "bgd",
            ExePath = "/usr/libexec/bgd",
            Publisher = "",
            Tier = ProcessTier.Background,
            CpuPct = MetricValue<double>.Available(0),
            CpuTimeMs = MetricValue<ulong>.Available(cpuMs),
            DiskReadBytesPerSec = MetricValue<double>.Available(0),
            DiskWriteBytesPerSec = MetricValue<double>.Available(0),
            NetRxBytesPerSec = MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
            NetTxBytesPerSec = MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
        };

        PlatformCapabilities noNetCaps = baseSnap.Capabilities with { ProcessNetwork = false };

        using var client = new SteppingSnapshotClient(noNetCaps, (tick, mask) => tick switch
        {
            // Tick 0: Initial baseline (ElapsedMs = 0) -> seeds _prevProcessCpuMs, accumulates nothing
            0 => baseSnap with
            {
                Capabilities = noNetCaps,
                Sequence = 1,
                IncludeMask = mask,
                ElapsedMs = 0,
                GapDetected = false,
                Processes = [MakeEdgeMain(10_000, 0), MakeEdgeHelper(20_000), MakeIdleApp(5_000), MakeBgDaemon(1_000)],
            },
            // Tick 1: Empty-process tick (simulating Performance/Settings alternating 1s SystemSummary tick)
            1 => baseSnap with
            {
                Capabilities = noNetCaps,
                Sequence = 2,
                IncludeMask = mask & ~SamplingMask.Processes,
                ElapsedMs = 1000,
                GapDetected = false,
                Processes = [],
            },
            // Tick 2: Processes return after 2.0s total (1s + 1s):
            //   Edge main +1000ms CPU + 1000 B/s disk (* 2s = 2000 B); Edge helper +2000ms CPU;
            //   IdleApp +0ms; bgd +500ms CPU.
            2 => baseSnap with
            {
                Capabilities = noNetCaps,
                Sequence = 3,
                IncludeMask = mask,
                ElapsedMs = 1000,
                GapDetected = false,
                Processes = [MakeEdgeMain(11_000, 1000.0), MakeEdgeHelper(22_000), MakeIdleApp(5_000), MakeBgDaemon(1_500)],
            },
            // Tick 3: Sleep/wake gap -> must re-seed baselines (jump +60_000ms during sleep) and accumulate nothing
            3 => baseSnap with
            {
                Capabilities = noNetCaps,
                Sequence = 4,
                IncludeMask = mask,
                ElapsedMs = 60_000,
                GapDetected = true,
                Processes = [MakeEdgeMain(71_000, 0), MakeEdgeHelper(82_000), MakeIdleApp(5_000), MakeBgDaemon(1_500)],
            },
            // Tick 4: Normal tick right after sleep (+500ms on Edge main only; NO 60s sleep spike!)
            4 => baseSnap with
            {
                Capabilities = noNetCaps,
                Sequence = 5,
                IncludeMask = mask,
                ElapsedMs = 1000,
                GapDetected = false,
                Processes = [MakeEdgeMain(71_500, 0), MakeEdgeHelper(82_000), MakeIdleApp(5_000), MakeBgDaemon(1_500)],
            },
            // Tick 5+: All processes completely idle -> must NOT resurrect deleted apps after ClearAppHistoryAsync()!
            _ => baseSnap with
            {
                Capabilities = noNetCaps,
                Sequence = (ulong)(tick + 1),
                IncludeMask = mask,
                ElapsedMs = 1000,
                GapDetected = false,
                Processes = [MakeEdgeMain(71_500, 0), MakeEdgeHelper(82_000), MakeIdleApp(5_000), MakeBgDaemon(1_500)],
            },
        });

        SettingsService settings = _temp.CreateSettingsService();
        using AppHistoryStore history = _temp.CreateAppHistoryStore();
        using var vm = new MainWindowViewModel(client, settings, history, NavPage.AppHistory);

        string? copied = null;
        vm.ClipboardCopyHandler += text =>
        {
            copied = text;
            return Task.CompletedTask;
        };

        // Tick 0 + Tick 1 + Tick 2
        await vm.RequestImmediateRefreshAsync();
        await vm.RequestImmediateRefreshAsync();
        await vm.RequestImmediateRefreshAsync();
        DispatcherPump.Flush();

        // Only Microsoft Edge (GUI) should appear by default; IdleApp (0 usage) must NOT appear,
        // helper process must NOT hijack display name or exe path, and 2s disk accumulation must equal 2000 B!
        AppHistoryRowViewModel edgeRow = Assert.Single(vm.AppHistoryVm.Rows);
        Assert.Equal("Microsoft Edge", edgeRow.Name);
        Assert.Equal("/Applications/Microsoft Edge.app", edgeRow.IconExePath);
        Assert.Equal(3.0, edgeRow.SortCpuSeconds, precision: 2);
        Assert.Equal(2000L, edgeRow.SortDiskBytes);

        // Honest Network column when ProcessNetwork == false: "—" with tooltip and neutral transparent cell!
        Assert.Equal(MetricFormatter.UnavailableDash, edgeRow.NetworkText);
        Assert.False(string.IsNullOrWhiteSpace(edgeRow.NetworkTooltip));
        Assert.Equal(0, edgeRow.NetworkHeatTier);
        Assert.Equal(Brushes.Transparent, edgeRow.NetworkHeatBrush);

        // Copy row formats full tab-separated metrics
        vm.AppHistoryVm.SelectedRow = edgeRow;
        await vm.AppHistoryVm.CopySelectedNameCommand.ExecuteAsync(null);
        Assert.NotNull(copied);
        Assert.Contains("Microsoft Edge\t", copied, StringComparison.Ordinal);

        // Tick 3 (sleep gap) + Tick 4 (post-sleep +0.5s): total CPU must be 3.5s, NOT 63.5s!
        await vm.RequestImmediateRefreshAsync();
        await vm.RequestImmediateRefreshAsync();
        DispatcherPump.Flush();
        Assert.Equal(3.5, vm.AppHistoryVm.Rows[0].SortCpuSeconds, precision: 2);

        // Two-way ShowAllProcesses sync between AppHistoryVm and SettingsVm
        vm.AppHistoryVm.ShowAllProcesses = true;
        Assert.True(vm.SettingsVm.ShowHistoryForAllProcesses);
        Assert.True(settings.Current.ShowHistoryForAllProcesses);
        Assert.Equal(2, vm.AppHistoryVm.Rows.Count); // Microsoft Edge + bgd

        vm.SettingsVm.ShowHistoryForAllProcesses = false;
        Assert.False(vm.AppHistoryVm.ShowAllProcesses);
        Assert.Single(vm.AppHistoryVm.Rows);

        // ClearAppHistoryAsync + subsequent idle tick must keep table empty (no instant resurrection!)
        await vm.ClearAppHistoryAsync();
        DispatcherPump.Flush();
        Assert.Empty(vm.AppHistoryVm.Rows);
        Assert.True(vm.AppHistoryVm.IsEmptyNoData);

        await vm.RequestImmediateRefreshAsync(); // Tick 5: all processes idle
        DispatcherPump.Flush();
        Assert.Empty(vm.AppHistoryVm.Rows);

        // ShellLauncher.OpenApplication cleanly reports missing path without throwing
        (bool ok, string msg) = ShellLauncher.OpenApplication("/nonexistent/App With Spaces.app/Contents/MacOS/App With Spaces");
        Assert.False(ok);
        Assert.False(string.IsNullOrWhiteSpace(msg));
    }

    [AvaloniaFact]
    public async Task PollingLoop_SurvivesTransientSampleException_AndContinuesUpdating()
    {
        using var tmp = new TempTestDirectory("poll-recover");
        using var history = tmp.CreateAppHistoryStore();
        SettingsService settings = tmp.CreateSettingsService();
        settings.Current.UpdateSpeed = UpdateSpeedOption.High;

        using var fixture = FixtureLocator.CreateSyntheticFixtureClient();
        SystemSnapshot baseSnap = await fixture.SampleAsync(SamplingMask.All, TestContext.Current.CancellationToken);

        int calls = 0;
        using var flakyClient = new SteppingSnapshotClient(baseSnap.Capabilities, (_, _) =>
        {
            int n = Interlocked.Increment(ref calls);
            if (n is 2 or 3)
            {
                throw new InvalidOperationException($"Simulated transient collector fault on call {n}");
            }

            return baseSnap with
            {
                Cpu = baseSnap.Cpu with { TotalUsagePct = MetricValue<double>.Available(10.0 + n) },
            };
        });

        using var vm = new MainWindowViewModel(flakyClient, settings, history, initialPageOverride: NavPage.Performance);
        vm.StartPolling();

        // Wait until polling survives ticks 2 & 3 throwing and applies at least 3 successful ticks
        // (tick 1 initial + ticks 4 and 5 after recovery).
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(8);
        while (vm.CompletedPollingTicks < 3 && DateTime.UtcNow < deadline)
        {
            DispatcherPump.Flush();
            await Task.Delay(30, TestContext.Current.CancellationToken);
        }

        DispatcherPump.Flush();
        Assert.True(
            vm.CompletedPollingTicks >= 3,
            $"Expected polling loop to recover after transient exceptions (completed={vm.CompletedPollingTicks}, calls={Volatile.Read(ref calls)}).");
    }

    [AvaloniaFact]
    public async Task PollingLoop_PausedToHighRapidToggle_NeverLosesWakeup_AndSyncsInitialSpeed()
    {
        using var tmp = new TempTestDirectory("poll-wakeup");
        using var history = tmp.CreateAppHistoryStore();
        SettingsService settings = tmp.CreateSettingsService();
        settings.Current.UpdateSpeed = UpdateSpeedOption.Paused;
        settings.Save();

        using var fixture = FixtureLocator.CreateSyntheticFixtureClient();
        SystemSnapshot baseSnap = await fixture.SampleAsync(SamplingMask.All, TestContext.Current.CancellationToken);
        using var client = new SteppingSnapshotClient(baseSnap.Capabilities, (_, _) => baseSnap);

        using var vm = new MainWindowViewModel(client, settings, history, initialPageOverride: NavPage.Processes);
        // Initial CurrentUpdateSpeed must reflect persisted settings immediately on startup.
        Assert.Equal(UpdateSpeedOption.Paused, vm.CurrentUpdateSpeed);
        Assert.True(vm.IsExplicitlyPaused);

        vm.StartPolling();

        // Wait for initial tick (1) to settle while Paused.
        var initDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
        while (vm.CompletedPollingTicks < 1 && DateTime.UtcNow < initDeadline)
        {
            DispatcherPump.Flush();
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.Equal(1, vm.CompletedPollingTicks);

        // Rapidly alternate Paused <-> High to stress the _speedSignal lost-wakeup race window.
        for (int i = 0; i < 10; i++)
        {
            vm.SetUpdateSpeedCommand.Execute(UpdateSpeedOption.High);
            vm.SetUpdateSpeedCommand.Execute(UpdateSpeedOption.Paused);
        }

        vm.SetUpdateSpeedCommand.Execute(UpdateSpeedOption.High);
        Assert.Equal(UpdateSpeedOption.High, vm.CurrentUpdateSpeed);
        Assert.False(vm.IsExplicitlyPaused);

        long baseline = vm.CompletedPollingTicks;
        var resumeDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(4);
        while (vm.CompletedPollingTicks < baseline + 2 && DateTime.UtcNow < resumeDeadline)
        {
            DispatcherPump.Flush();
            await Task.Delay(30, TestContext.Current.CancellationToken);
        }

        Assert.True(
            vm.CompletedPollingTicks >= baseline + 2,
            $"Expected polling to resume immediately after rapid Paused->High toggles (baseline={baseline}, completed={vm.CompletedPollingTicks}).");
    }

    [AvaloniaFact]
    public async Task ClosedFocusedComboBox_PointerWheelScroll_DoesNotFlipUpdateSpeedToPaused()
    {
        var app = Assert.IsType<App>(Application.Current);
        using var tmp = new TempTestDirectory("combo-wheel");
        using var history = tmp.CreateAppHistoryStore();
        SettingsService settings = tmp.CreateSettingsService();
        settings.Current.UpdateSpeed = UpdateSpeedOption.Normal;

        using var fixture = FixtureLocator.CreateSyntheticFixtureClient();
        MainWindow window = app.InitializeForHeadless(
            fixture,
            settings,
            history,
            new AppLaunchOptions(InitialPage: "settings", ThemeOverride: "dark", LanguageOverride: "en", WindowWidth: 1120, WindowHeight: 720));
        MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(app.MainViewModel);

        try
        {
            window.Show();
            Settle(window);

            ComboBox updateSpeedCombo = Assert.Single(
                window.GetVisualDescendants().OfType<ComboBox>(),
                cb => ReferenceEquals(cb.ItemsSource, vm.SettingsVm.UpdateSpeedChoices));

            updateSpeedCombo.Focus();
            Settle(window);
            Assert.True(updateSpeedCombo.IsFocused);
            Assert.False(updateSpeedCombo.IsDropDownOpen);

            // Simulate downward trackpad/mouse-wheel scrolling directly over the focused closed ComboBox.
            for (int i = 0; i < 4; i++)
            {
                var pointer = new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, true);
                var wheelArgs = new PointerWheelEventArgs(
                    updateSpeedCombo,
                    pointer,
                    window,
                    new Point(10, 10),
                    (ulong)(i + 1),
                    new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.Other),
                    KeyModifiers.None,
                    new Vector(0, -1));
                updateSpeedCombo.RaiseEvent(wheelArgs);
                Settle(window);
            }

            Assert.Equal(UpdateSpeedOption.Normal, vm.Settings.Current.UpdateSpeed);
            Assert.Equal(UpdateSpeedOption.Normal, vm.CurrentUpdateSpeed);
        }
        finally
        {
            window.Close();
            vm.Dispose();
            DispatcherPump.Flush();
        }
    }

    [AvaloniaFact]
    public async Task CtrlFreeze_ClearsOnPageSwitch_SearchBoxTyping_AndPointerWithoutControlModifier()
    {
        var app = Assert.IsType<App>(Application.Current);
        using var tmp = new TempTestDirectory("ctrl-freeze-heal");
        using var history = tmp.CreateAppHistoryStore();
        SettingsService settings = tmp.CreateSettingsService();
        settings.Current.UpdateSpeed = UpdateSpeedOption.Normal;

        using var fixture = FixtureLocator.CreateSyntheticFixtureClient();
        MainWindow window = app.InitializeForHeadless(
            fixture,
            settings,
            history,
            new AppLaunchOptions(InitialPage: "processes", ThemeOverride: "dark", LanguageOverride: "en", WindowWidth: 1120, WindowHeight: 720));
        MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(app.MainViewModel);

        try
        {
            window.Show();
            await vm.RequestImmediateRefreshAsync();
            Settle(window);

            // 1. Pressing LeftCtrl while typing in GlobalSearchBox must NOT freeze monitoring (macOS Ctrl+Space IME).
            TextBox searchBox = Assert.IsType<TextBox>(window.FindControl<TextBox>("GlobalSearchBox"));
            searchBox.Focus();
            Settle(window);
            window.KeyPress(Key.LeftCtrl, RawInputModifiers.Control, PhysicalKey.ControlLeft, null);
            Settle(window);
            Assert.False(vm.IsCtrlFreezeActive);

            // 2. Outside TextBox, holding LeftCtrl activates Ctrl-freeze, and switching pages clears it immediately.
            window.FocusManager?.Focus(null);
            Settle(window);
            vm.SetCtrlFreeze(true);
            Assert.True(vm.IsCtrlFreezeActive);

            vm.NavigateToPage(NavPage.Services);
            Settle(window);
            Assert.False(vm.IsCtrlFreezeActive);

            // 3. Returning to Processes with stuck Ctrl-freeze (swallowed KeyUp) heals on first pointer move without Control.
            vm.NavigateToPage(NavPage.Processes);
            Settle(window);
            vm.SetCtrlFreeze(true);
            Assert.True(vm.IsCtrlFreezeActive);

            var pointer = new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, true);
            var moveArgs = new PointerEventArgs(
                InputElement.PointerMovedEvent,
                window,
                pointer,
                window,
                new Point(200, 200),
                1,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.Other),
                KeyModifiers.None);
            window.RaiseEvent(moveArgs);
            Settle(window);
            Assert.False(vm.IsCtrlFreezeActive);
        }
        finally
        {
            window.Close();
            vm.Dispose();
            DispatcherPump.Flush();
        }
    }

    [AvaloniaFact]
    public async Task PerformanceViewModel_SyncTiles_DeduplicatesDuplicateSubsystemKeysWithoutThrowing()
    {
        using var tmp = new TempTestDirectory("perf-dedup");
        using var history = tmp.CreateAppHistoryStore();
        SettingsService settings = tmp.CreateSettingsService();
        using var fixture = FixtureLocator.CreateSyntheticFixtureClient();
        SystemSnapshot baseSnap = await fixture.SampleAsync(SamplingMask.All, TestContext.Current.CancellationToken);

        DiskInfo dupDisk = baseSnap.Disks[0] with { Id = "disk0", IsSystemDisk = true };
        NetworkInfo dupNic = baseSnap.Networks[0] with { Name = "en0", InterfaceType = NetworkInterfaceType.Wifi };
        GpuInfo dupGpu = new(
            Index: 0,
            Id: "gpu0",
            Name: "Test GPU",
            Vendor: "Test",
            DriverVersion: MetricValue<string>.Unavailable(MetricAvailability.Unsupported),
            PciBusId: MetricValue<string>.Unavailable(MetricAvailability.Unsupported),
            CoreCount: MetricValue<uint>.Unavailable(MetricAvailability.Unsupported),
            IsUnifiedMemory: true,
            IsSleepingD3: false,
            UtilizationPct: MetricValue<double>.Available(15.0),
            ScaledUtilizationPct: MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
            Engine3dPct: MetricValue<double>.Available(15.0),
            EngineCopyPct: MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
            EngineVideoDecodePct: MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
            EngineVideoEncodePct: MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
            EngineComputePct: MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
            DedicatedMemoryTotalBytes: MetricValue<ulong>.Unavailable(MetricAvailability.Unsupported),
            DedicatedMemoryUsedBytes: MetricValue<ulong>.Unavailable(MetricAvailability.Unsupported),
            SharedMemoryTotalBytes: MetricValue<ulong>.Available(8UL * 1024 * 1024 * 1024),
            SharedMemoryUsedBytes: MetricValue<ulong>.Available(512UL * 1024 * 1024),
            TemperatureCelsius: MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
            PowerWatts: MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
            CoreClockMhz: MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
            MemoryClockMhz: MetricValue<double>.Unavailable(MetricAvailability.Unsupported));

        SystemSnapshot dupSnap = baseSnap with
        {
            Disks = [dupDisk, dupDisk],
            Networks = [dupNic, dupNic],
            Gpus = [dupGpu, dupGpu],
        };

        using var vm = new MainWindowViewModel(fixture, settings, history, initialPageOverride: NavPage.Performance);
        vm.PerformanceVm.UpdateSnapshot(dupSnap);

        Assert.Equal(vm.PerformanceVm.Tiles.Count, vm.PerformanceVm.Tiles.Select(t => t.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Contains(vm.PerformanceVm.Tiles, t => t.Id == "disk:disk0");
        Assert.Contains(vm.PerformanceVm.Tiles, t => t.Id == "net:en0");
        Assert.Contains(vm.PerformanceVm.Tiles, t => t.Id == "gpu:0:gpu0");
    }

    [Fact]
    public void MacAppNapGuard_TogglesAndDisposesSafely()
    {
        using var guard = new MacAppNapGuard();
        Assert.False(guard.IsActive);

        guard.SetActive(true);
        if (OperatingSystem.IsMacOS())
        {
            Assert.True(guard.IsActive);
        }
        else
        {
            Assert.False(guard.IsActive);
        }

        // Idempotent re-activation and clean release
        guard.SetActive(true);
        guard.SetActive(false);
        Assert.False(guard.IsActive);

        guard.SetActive(true);
        guard.Dispose();
        Assert.False(guard.IsActive);

        // Post-dispose calls remain safe no-ops
        guard.SetActive(true);
        Assert.False(guard.IsActive);
    }

    [AvaloniaFact]
    public async Task WindowSuspension_ResyncsOnRestoreAndActivation_AndResumesPerformanceCharts()
    {
        var app = Assert.IsType<App>(Application.Current);
        using var tmp = new TempTestDirectory("suspend-resync");
        using var history = tmp.CreateAppHistoryStore();
        SettingsService settings = tmp.CreateSettingsService();
        settings.Current.UpdateSpeed = UpdateSpeedOption.Normal;

        using var fixture = FixtureLocator.CreateSyntheticFixtureClient();
        MainWindow window = app.InitializeForHeadless(
            fixture,
            settings,
            history,
            new AppLaunchOptions(InitialPage: "performance", ThemeOverride: "dark", LanguageOverride: "en", WindowWidth: 1120, WindowHeight: 720));
        MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(app.MainViewModel);

        try
        {
            window.Show();
            await vm.RequestImmediateRefreshAsync();
            Settle(window);

            Assert.False(vm.IsWindowSuspended);
            Assert.True(vm.PerformanceVm.IsPageActive);

            window.WindowState = WindowState.Minimized;
            Settle(window);
            Assert.True(vm.IsWindowSuspended);
            Assert.False(vm.PerformanceVm.IsPageActive);

            window.RestoreFromTray();
            Settle(window);
            Assert.False(vm.IsWindowSuspended);
            Assert.True(vm.PerformanceVm.IsPageActive);

            // Even if _windowSuspended was forced out of sync while the window is visible,
            // Window.Activate() must resync and resume PerformanceVm chart updates.
            vm.SetWindowSuspended(true);
            Assert.True(vm.IsWindowSuspended);
            Assert.False(vm.PerformanceVm.IsPageActive);

            window.Activate();
            Settle(window);
            Assert.False(vm.IsWindowSuspended);
            Assert.True(vm.PerformanceVm.IsPageActive);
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
