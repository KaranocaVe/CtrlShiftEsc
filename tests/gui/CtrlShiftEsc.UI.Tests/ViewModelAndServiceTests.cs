using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using CtrlShiftEsc.Managed;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Controls;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;
using CtrlShiftEsc.UI.Services;
using CtrlShiftEsc.UI.ViewModels;
using Xunit;

namespace CtrlShiftEsc.UI.Tests;

[Trait("Category", "Unit")]
public sealed class ViewModelAndServiceTests : IDisposable
{
    private readonly TempTestDirectory _temp = new("vm-svc");

    public void Dispose()
    {
        _temp.Dispose();
    }

    // =========================================================================
    // 1. SettingsService: Atomic Save/Load, v0->v1 Migration Backup, RestoreDefaults
    // =========================================================================

    [Fact]
    public void SettingsService_AtomicSaveLoadRoundTrip_AndRestoreDefaults()
    {
        string dir = Path.Combine(_temp.DirectoryPath, "settings-roundtrip");
        var service = new SettingsService(dir);

        int changedCount = 0;
        service.SettingsChanged += (_, _) => changedCount++;

        service.Current.DefaultStartPage = "performance";
        service.Current.UpdateSpeed = UpdateSpeedOption.High;
        service.Current.AlwaysOnTop = true;
        service.Current.MinimizeOnUse = true;
        service.Current.Theme = AppThemeOption.Dark;
        service.Current.Language = "zh-CN";
        service.Current.Density = RowDensityOption.Compact;
        service.Current.HeatmapPalette = HeatmapPaletteOption.ClassicAmber;
        service.Current.GroupProcessesByType = false;
        service.Current.CpuShowLogicalProcessors = true;
        service.Current.WindowBounds.Width = 1440;
        service.Current.WindowBounds.Height = 900;
        service.Current.WindowBounds.HasCustomBounds = true;
        service.Current.RunMruHistory.Add("terminal");

        service.Save();

        Assert.Equal(1, changedCount);
        Assert.True(File.Exists(service.SettingsPath));
        Assert.False(File.Exists(service.SettingsPath + ".tmp"));

        var reloaded = new SettingsService(dir);
        Assert.Equal(AppSettings.CurrentSchemaVersion, reloaded.Current.SchemaVersion);
        Assert.Equal("performance", reloaded.Current.DefaultStartPage);
        Assert.Equal(UpdateSpeedOption.High, reloaded.Current.UpdateSpeed);
        Assert.True(reloaded.Current.AlwaysOnTop);
        Assert.True(reloaded.Current.MinimizeOnUse);
        Assert.Equal(AppThemeOption.Dark, reloaded.Current.Theme);
        Assert.Equal("zh-CN", reloaded.Current.Language);
        Assert.Equal(RowDensityOption.Compact, reloaded.Current.Density);
        Assert.Equal(HeatmapPaletteOption.ClassicAmber, reloaded.Current.HeatmapPalette);
        Assert.False(reloaded.Current.GroupProcessesByType);
        Assert.True(reloaded.Current.CpuShowLogicalProcessors);
        Assert.Equal(1440, reloaded.Current.WindowBounds.Width);
        Assert.Equal(900, reloaded.Current.WindowBounds.Height);
        Assert.True(reloaded.Current.WindowBounds.HasCustomBounds);
        Assert.Contains("terminal", reloaded.Current.RunMruHistory);

        // RestoreDefaults resets in-memory state AND persists clean defaults to disk.
        reloaded.RestoreDefaults();
        Assert.Equal("processes", reloaded.Current.DefaultStartPage);
        Assert.Equal(UpdateSpeedOption.Normal, reloaded.Current.UpdateSpeed);
        Assert.False(reloaded.Current.AlwaysOnTop);
        Assert.Equal(AppThemeOption.System, reloaded.Current.Theme);
        Assert.Equal("system", reloaded.Current.Language);
        Assert.Equal(RowDensityOption.Default, reloaded.Current.Density);
        Assert.Equal(HeatmapPaletteOption.SystemAccent, reloaded.Current.HeatmapPalette);
        Assert.True(reloaded.Current.GroupProcessesByType);
        Assert.False(reloaded.Current.CpuShowLogicalProcessors);

        var afterRestore = new SettingsService(dir);
        Assert.Equal(AppThemeOption.System, afterRestore.Current.Theme);
        Assert.Equal(UpdateSpeedOption.Normal, afterRestore.Current.UpdateSpeed);
        Assert.True(afterRestore.Current.GroupProcessesByType);
    }

    [Fact]
    public void SettingsService_MigratesV0Schema_AndCreatesBackup()
    {
        string dir = Path.Combine(_temp.DirectoryPath, "settings-migration");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "settings.json");

        const string legacyV0Json = """
            {
              "schemaVersion": 0,
              "defaultStartPage": "details",
              "updateSpeed": "low",
              "theme": "dark",
              "language": "zh-CN",
              "alwaysOnTop": true
            }
            """;
        File.WriteAllText(path, legacyV0Json);

        var service = new SettingsService(dir);

        string backupPath = Path.Combine(dir, "settings.v0.bak.json");
        Assert.True(File.Exists(backupPath), "Expected v0->v1 migration to create settings.v0.bak.json.");
        Assert.Equal(legacyV0Json, File.ReadAllText(backupPath));

        Assert.Equal(AppSettings.CurrentSchemaVersion, service.Current.SchemaVersion);
        Assert.Equal("details", service.Current.DefaultStartPage);
        Assert.Equal(UpdateSpeedOption.Low, service.Current.UpdateSpeed);
        Assert.Equal(AppThemeOption.Dark, service.Current.Theme);
        Assert.Equal("zh-CN", service.Current.Language);
        Assert.True(service.Current.AlwaysOnTop);
    }

    // =========================================================================
    // 2. AppHistoryStore: SQLite Accumulation, Flush, Reload, ClearHistory
    // =========================================================================

    [Fact]
    public void AppHistoryStore_AccumulatesFlushesReloadsAndClearsHistory()
    {
        string dbPath = Path.Combine(_temp.DirectoryPath, "history", "app_history.db");
        DateTimeOffset initialSince;

        using (var store = new AppHistoryStore(dbPath))
        {
            initialSince = store.TrackingSinceUtc;

            // GUI apps + background daemon
            store.AccumulateSample("WebBrowser.app", "Demo Web Browser", "Demo Web Foundation", isGuiApp: true, 12.5, 2_000_000, 5_000_000);
            store.AccumulateSample("WebBrowser.app", "Demo Web Browser", "Demo Web Foundation", isGuiApp: true, 7.5, 500_000, 1_500_000);
            store.AccumulateSample("CodeStudio.app", "Demo Code Studio", "Demo DevTools", isGuiApp: true, 35.0, 150_000, 9_000_000);
            store.AccumulateSample("workspace-indexer", "Workspace Indexer", "Demo DevTools", isGuiApp: false, 50.0, 0, 12_000_000);

            // Invalid / NaN / negative inputs should be safely ignored or clamped to 0
            store.AccumulateSample("", "EmptyKey", "", true, 10.0, 100, 100);
            store.AccumulateSample("CodeStudio.app", "", "", false, double.NaN, -500, -1000);

            IReadOnlyList<AppHistoryRecord> guiOnly = store.GetSnapshot(includeAllProcesses: false);
            Assert.Equal(2, guiOnly.Count);
            Assert.Equal("CodeStudio.app", guiOnly[0].AppKey);
            Assert.Equal(35.0, guiOnly[0].CpuTimeSeconds, precision: 4);
            Assert.Equal("WebBrowser.app", guiOnly[1].AppKey);
            Assert.Equal(20.0, guiOnly[1].CpuTimeSeconds, precision: 4);
            Assert.Equal(2_500_000L, guiOnly[1].NetworkBytes);
            Assert.Equal(6_500_000L, guiOnly[1].DiskBytes);

            IReadOnlyList<AppHistoryRecord> all = store.GetSnapshot(includeAllProcesses: true);
            Assert.Equal(3, all.Count);
            Assert.Equal("workspace-indexer", all[0].AppKey);

            store.Flush();
        }

        // Reload from SQLite on disk
        using (var reloaded = new AppHistoryStore(dbPath))
        {
            Assert.True(
                Math.Abs((reloaded.TrackingSinceUtc - initialSince).TotalSeconds) < 1.0,
                "TrackingSinceUtc should persist across restarts.");

            IReadOnlyList<AppHistoryRecord> all = reloaded.GetSnapshot(includeAllProcesses: true);
            Assert.Equal(3, all.Count);
            AppHistoryRecord browser = Assert.Single(all, r => r.AppKey == "WebBrowser.app");
            Assert.Equal("Demo Web Browser", browser.DisplayName);
            Assert.Equal("Demo Web Foundation", browser.Publisher);
            Assert.True(browser.IsGuiApp);
            Assert.Equal(20.0, browser.CpuTimeSeconds, precision: 4);
            Assert.Equal(2_500_000L, browser.NetworkBytes);
            Assert.Equal(6_500_000L, browser.DiskBytes);

            // ClearHistory empties cache + SQLite table
            reloaded.ClearHistory();
            Assert.Empty(reloaded.GetSnapshot(includeAllProcesses: true));
            Assert.True(reloaded.TrackingSinceUtc >= initialSince);
        }

        using var afterClear = new AppHistoryStore(dbPath);
        Assert.Empty(afterClear.GetSnapshot(includeAllProcesses: true));
    }

    // =========================================================================
    // 3. RingSeries: Bounded Wraparound, PushGap(NaN), MaxValue, Thread-Safe CopyTo
    // =========================================================================

    [Fact]
    public void RingSeries_Wraparound_GapMarkers_MaxValue_AndClear()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RingSeries(1));

        var series = new RingSeries(capacity: 5, label: "CPU");
        Assert.Equal(0, series.Count);
        Assert.Equal(0UL, series.TickIndex);
        Assert.True(float.IsNaN(series.Latest));
        Assert.True(float.IsNaN(series.LatestFinite));
        Assert.Equal(0f, series.MaxValue());

        // Push 12 samples -> wraps around twice, keeping [8, 9, 10, 11, 12]
        for (int i = 1; i <= 12; i++)
        {
            series.Push(i);
        }

        Assert.Equal(5, series.Count);
        Assert.Equal(12UL, series.TickIndex);
        Assert.Equal(12f, series.Latest);
        Assert.Equal(12f, series.LatestFinite);
        Assert.Equal(12f, series.MaxValue());
        Assert.Equal(8f, series.MinValue());

        Span<float> full = stackalloc float[5];
        int copied = series.CopyTo(full, out ulong tick);
        Assert.Equal(5, copied);
        Assert.Equal(12UL, tick);
        Assert.Equal([8f, 9f, 10f, 11f, 12f], full.ToArray());

        // Smaller destination receives the N most recent chronological samples
        Span<float> tail = stackalloc float[3];
        Assert.Equal(3, series.CopyTo(tail));
        Assert.Equal([10f, 11f, 12f], tail.ToArray());

        // PushGap inserts NaN without corrupting LatestFinite or MaxValue
        series.PushGap();
        Assert.True(float.IsNaN(series.Latest));
        Assert.Equal(12f, series.LatestFinite);
        Assert.Equal(12f, series.MaxValue());

        series.Push(42.5f);
        Assert.Equal(42.5f, series.MaxValue());
        copied = series.CopyTo(full, out ulong tickAfterGap);
        Assert.Equal(5, copied);
        Assert.Equal(14UL, tickAfterGap);
        Assert.Equal(10f, full[0]);
        Assert.Equal(11f, full[1]);
        Assert.Equal(12f, full[2]);
        Assert.True(float.IsNaN(full[3]));
        Assert.Equal(42.5f, full[4]);

        // All-NaN series returns 0 for MaxValue
        series.Clear();
        Assert.Equal(0, series.Count);
        Assert.Equal(0UL, series.TickIndex);
        series.PushGap();
        series.PushGap();
        Assert.Equal(0f, series.MaxValue());
        Assert.Equal(0f, series.MinValue());
    }

    [Fact]
    public async Task RingSeries_ThreadSafeConcurrentCopyTo()
    {
        const int totalWrites = 4000;
        var series = new RingSeries(RingSeries.DefaultCapacity, "Concurrent");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        Task writer = Task.Run(() =>
        {
            for (int i = 1; i <= totalWrites; i++)
            {
                if (i % 50 == 0)
                {
                    series.PushGap();
                }
                else
                {
                    series.Push(i);
                }
            }
        }, cts.Token);

        Task[] readers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            float[] scratch = new float[RingSeries.DefaultCapacity];
            ulong prevTick = 0;

            while (!writer.IsCompleted && !cts.IsCancellationRequested)
            {
                int n = series.CopyTo(scratch, out ulong tick);
                Assert.True(tick >= prevTick, "TickIndex must be monotonically non-decreasing.");
                prevTick = tick;

                float prevFinite = -1f;
                for (int i = 0; i < n; i++)
                {
                    float v = scratch[i];
                    if (float.IsFinite(v))
                    {
                        Assert.True(v > prevFinite, $"Chronological order violated: {v} after {prevFinite}.");
                        prevFinite = v;
                    }
                }

                float max = series.MaxValue();
                Assert.True(float.IsFinite(max) && max >= 0f);
            }
        }, cts.Token)).ToArray();

        await Task.WhenAll([writer, .. readers]);
        Assert.Equal((ulong)totalWrites, series.TickIndex);
        Assert.Equal(RingSeries.DefaultCapacity, series.Count);
    }

    // =========================================================================
    // 4. ProcessesViewModel: 3-Tier Grouping, Search, GroupByType, Heatmaps, Ctrl-Freeze
    // =========================================================================

    [AvaloniaFact]
    public async Task ProcessesViewModel_ThreeTierGrouping_Search_GroupToggle_AndHeatmaps()
    {
        LocalizationService.Instance.SetLanguage("en");
        DispatcherPump.Flush();

        using var client = FixtureLocator.CreateSyntheticFixtureClient();
        SettingsService settings = _temp.CreateSettingsService();
        using AppHistoryStore history = _temp.CreateAppHistoryStore();
        using var vm = new MainWindowViewModel(client, settings, history, NavPage.Processes);

        await vm.RequestImmediateRefreshAsync();
        DispatcherPump.Flush();

        ProcessesViewModel pvm = vm.ProcessesVm;
        Assert.True(pvm.GroupByType);

        // 3-tier headers in order: Apps, Background, System.
        // Matching Windows 11 Task Manager, each tier header displays its top-level grouped row count
        // (not the sum of collapsed child processes).
        List<ProcessRowViewModel> tierHeaders = pvm.Rows.Where(r => r.IsTierHeader).ToList();
        Assert.Equal(3, tierHeaders.Count);
        Assert.Equal(ProcessTier.App, tierHeaders[0].Tier);
        Assert.Equal("(6)", tierHeaders[0].CountBadge);
        Assert.Equal(ProcessTier.Background, tierHeaders[1].Tier);
        Assert.Equal(ProcessTier.System, tierHeaders[2].Tier);
        foreach (ProcessRowViewModel header in tierHeaders)
        {
            int topLevelCount = pvm.Rows.Count(r => !r.IsTierHeader && r.Depth == 0 && r.Tier == header.Tier);
            Assert.Equal($"({topLevelCount})", header.CountBadge);
        }

        // Multi-instance AppGroup row exists and expands/collapses children cleanly
        ProcessRowViewModel browserGroup = Assert.Single(
            pvm.Rows,
            r => r.IsAppGroup && r.Name == "Demo Web Browser");
        Assert.Equal("(8)", browserGroup.CountBadge);
        Assert.False(browserGroup.IsExpanded);

        int rowsBeforeExpand = pvm.Rows.Count;
        pvm.ToggleRowExpandedCommand.Execute(browserGroup);
        Assert.True(browserGroup.IsExpanded);
        Assert.Equal(rowsBeforeExpand + 8, pvm.Rows.Count);
        pvm.ToggleRowExpandedCommand.Execute(browserGroup);
        Assert.False(browserGroup.IsExpanded);
        Assert.Equal(rowsBeforeExpand, pvm.Rows.Count);

        // GroupByType toggle -> flat list of all 120 individual processes
        pvm.GroupByType = false;
        Assert.Equal(120, pvm.Rows.Count);
        Assert.DoesNotContain(pvm.Rows, r => r.IsTierHeader || r.IsAppGroup);
        Assert.False(settings.Current.GroupProcessesByType);

        pvm.GroupByType = true;
        Assert.Equal(3, pvm.Rows.Count(r => r.IsTierHeader));

        // Search filtering: by name, PID, publisher, and no-match
        pvm.SetSearchQuery("Code Studio");
        Assert.False(pvm.IsEmptySearchResult);
        Assert.Contains("7", pvm.MatchCountText, StringComparison.Ordinal);
        Assert.Contains(pvm.Rows, r => r.Name.Contains("Demo Code Studio", StringComparison.Ordinal));
        Assert.DoesNotContain(pvm.Rows, r => r.Name.Contains("Demo Web Browser", StringComparison.Ordinal));

        pvm.SetSearchQuery("1000"); // PID match
        Assert.False(pvm.IsEmptySearchResult);
        Assert.Contains(pvm.Rows, r => r.Pid == 1000);

        pvm.SetSearchQuery("Demo Creative Labs"); // Publisher match
        Assert.False(pvm.IsEmptySearchResult);
        Assert.Contains(pvm.Rows, r => r.Name.Contains("Demo Design Canvas", StringComparison.Ordinal));

        pvm.SetSearchQuery("no-such-process-zzz-999");
        Assert.True(pvm.IsEmptySearchResult);
        Assert.Empty(pvm.Rows);

        pvm.SetSearchQuery(string.Empty);
        Assert.False(pvm.IsEmptySearchResult);
        Assert.Equal(3, pvm.Rows.Count(r => r.IsTierHeader));

        // Win11 25H2 6-tier heatmap boundaries & brush contrast across palettes/themes
        Assert.Equal(0, HeatmapHelper.ComputeCpuOrGpuTier(0.9));
        Assert.Equal(1, HeatmapHelper.ComputeCpuOrGpuTier(1.0));
        Assert.Equal(1, HeatmapHelper.ComputeCpuOrGpuTier(24.9));
        Assert.Equal(2, HeatmapHelper.ComputeCpuOrGpuTier(25.0));
        Assert.Equal(2, HeatmapHelper.ComputeCpuOrGpuTier(49.9));
        Assert.Equal(3, HeatmapHelper.ComputeCpuOrGpuTier(50.0));
        Assert.Equal(3, HeatmapHelper.ComputeCpuOrGpuTier(74.9));
        Assert.Equal(4, HeatmapHelper.ComputeCpuOrGpuTier(75.0));
        Assert.Equal(4, HeatmapHelper.ComputeCpuOrGpuTier(100.0));
        Assert.Equal(0, HeatmapHelper.ComputeCpuOrGpuTier(double.NaN));

        Assert.Equal(0, HeatmapHelper.ComputeMemoryTier(0.5));
        Assert.Equal(1, HeatmapHelper.ComputeMemoryTier(0.6));
        Assert.Equal(2, HeatmapHelper.ComputeMemoryTier(8.0));
        Assert.Equal(3, HeatmapHelper.ComputeMemoryTier(25.0));
        Assert.Equal(4, HeatmapHelper.ComputeMemoryTier(50.0));

        Assert.Equal(0, HeatmapHelper.ComputeDiskTier(100_000));
        Assert.Equal(1, HeatmapHelper.ComputeDiskTier(200_000));
        Assert.Equal(2, HeatmapHelper.ComputeDiskTier(5.0 * 1024 * 1024));
        Assert.Equal(3, HeatmapHelper.ComputeDiskTier(30.0 * 1024 * 1024));
        Assert.Equal(4, HeatmapHelper.ComputeDiskTier(120.0 * 1024 * 1024));
        Assert.Equal(0, HeatmapHelper.ComputeNetworkTier(50_000));
        Assert.Equal(1, HeatmapHelper.ComputeNetworkTier(500_000)); // 4 Mbps
        Assert.Equal(4, HeatmapHelper.ComputeNetworkTier(25.0 * 1000 * 1000)); // 200 Mbps

        Assert.Same(Brushes.Transparent, HeatmapHelper.GetBackgroundBrush(0, HeatmapPaletteOption.ClassicAmber, isDark: true));
        Assert.NotSame(Brushes.Transparent, HeatmapHelper.GetBackgroundBrush(4, HeatmapPaletteOption.ClassicAmber, isDark: true));
        Assert.NotSame(Brushes.Transparent, HeatmapHelper.GetBackgroundBrush(4, HeatmapPaletteOption.SystemAccent, isDark: false));
        Assert.NotSame(Brushes.Transparent, HeatmapHelper.GetBackgroundBrush(5, HeatmapPaletteOption.SystemAccent, isDark: false));
        Assert.NotSame(Brushes.Transparent, HeatmapHelper.GetBackgroundBrush(5, HeatmapPaletteOption.SystemAccent, isDark: true));

        // Verify heatmap tiers flow onto ProcessRowViewModel cells (all metric rows get Tier 1+ continuous shading)
        Assert.Contains(pvm.Rows, r => r.IsMetricRow && !ReferenceEquals(r.MemoryHeatBrush, Brushes.Transparent));
    }

    [AvaloniaFact]
    public async Task ProcessesViewModel_CtrlHoldMomentaryFreeze_FreezesTableWhilePerformanceAdvances()
    {
        LocalizationService.Instance.SetLanguage("en");
        DispatcherPump.Flush();

        using FixtureCoreClient seedFixture = FixtureLocator.CreateSyntheticFixtureClient();
        SystemSnapshot baseSnap = await seedFixture.SampleAsync(SamplingMask.All);

        ProcessInfo templateProc = baseSnap.Processes[0];
        using var steppingClient = new SteppingSnapshotClient(baseSnap.Capabilities, (tick, mask) =>
        {
            bool isInitial = tick == 0;
            double cpuPct = isInitial ? 20.0 : 75.0;
            string procName = isInitial ? "AlphaApp" : "BetaApp";
            uint pid = isInitial ? 5001u : 5002u;

            ProcessInfo proc = templateProc with
            {
                Pid = pid,
                StartTimeNs = 1000UL + (ulong)tick,
                Name = procName,
                DisplayName = procName,
                GroupKey = procName,
                Tier = ProcessTier.App,
                CpuPct = MetricValue<double>.Available(cpuPct),
            };

            return baseSnap with
            {
                Sequence = (ulong)(tick + 1),
                IncludeMask = mask,
                Cpu = baseSnap.Cpu with { TotalUsagePct = MetricValue<double>.Available(cpuPct) },
                Processes = [proc],
            };
        });

        SettingsService settings = _temp.CreateSettingsService();
        settings.Current.UpdateSpeed = UpdateSpeedOption.High; // 500ms interval
        settings.Save();
        using AppHistoryStore history = _temp.CreateAppHistoryStore();

        using var vm = new MainWindowViewModel(steppingClient, settings, history, NavPage.Processes);
        bool firstApplied = false;
        vm.FirstSnapshotApplied += (_, _) => firstApplied = true;

        vm.StartPolling();
        await DispatcherPump.WaitUntilAsync(() => firstApplied, TimeSpan.FromSeconds(5));

        Assert.True(firstApplied);
        Assert.Equal("20%", vm.ProcessesVm.TotalCpuSummary);
        Assert.Contains(vm.ProcessesVm.Rows, r => r.Name == "AlphaApp");
        ulong perfTickBeforeFreeze = vm.PerformanceVm.CpuOverallSeries.TickIndex;
        Assert.True(perfTickBeforeFreeze >= 1);

        // Hold Ctrl -> momentary freeze active (without any non-Win11 titlebar badge)
        vm.SetCtrlFreeze(true);
        Assert.True(vm.IsCtrlFreezeActive);

        // Wait for at least 2 more polling ticks while frozen
        await DispatcherPump.WaitUntilAsync(
            () => vm.PerformanceVm.CpuOverallSeries.TickIndex >= perfTickBeforeFreeze + 2,
            TimeSpan.FromSeconds(5));

        // Performance RingSeries MUST continue advancing with new 75% samples
        Assert.True(vm.PerformanceVm.CpuOverallSeries.TickIndex >= perfTickBeforeFreeze + 2);
        Assert.Equal(75f, vm.PerformanceVm.CpuOverallSeries.LatestFinite);

        // Processes table MUST stay frozen at pre-freeze AlphaApp / 20%
        Assert.Equal("20%", vm.ProcessesVm.TotalCpuSummary);
        Assert.Contains(vm.ProcessesVm.Rows, r => r.Name == "AlphaApp");
        Assert.DoesNotContain(vm.ProcessesVm.Rows, r => r.Name == "BetaApp");

        // Releasing Ctrl immediately flushes the buffered latest snapshot to Processes
        vm.SetCtrlFreeze(false);
        DispatcherPump.Flush();

        Assert.False(vm.IsCtrlFreezeActive);
        Assert.Equal("75%", vm.ProcessesVm.TotalCpuSummary);
        Assert.Contains(vm.ProcessesVm.Rows, r => r.Name == "BetaApp");

        // Error feedback routes to a single-button modal dialog (no inline InfoBar banner)
        ConfirmDialogRequest? capturedModal = null;
        vm.ConfirmDialogHandler += req =>
        {
            capturedModal = req;
            return Task.FromResult(new ConfirmDialogResult(true, false));
        };
        await vm.ShowMessageDialogAsync("End task", "Access denied.");
        Assert.NotNull(capturedModal);
        Assert.Equal("End task", capturedModal!.Title);
        Assert.Equal("Access denied.", capturedModal.Body);
        Assert.False(capturedModal.ShowCancelButton);
        Assert.True(capturedModal.IsDestructive);
    }

    // =========================================================================
    // 5. PerformanceViewModel: LogicalProcessors, Memory Bar Invariants, Tiles, CopySummary
    // =========================================================================

    [AvaloniaFact]
    public async Task PerformanceViewModel_LogicalProcessors_MemoryInvariants_TileSelection_AndCopySummary()
    {
        LocalizationService.Instance.SetLanguage("en");
        DispatcherPump.Flush();

        using var client = FixtureLocator.CreateSyntheticFixtureClient();
        SettingsService settings = _temp.CreateSettingsService();
        using AppHistoryStore history = _temp.CreateAppHistoryStore();
        using var vm = new MainWindowViewModel(client, settings, history, NavPage.Performance);

        string? copiedText = null;
        vm.ClipboardCopyHandler += text =>
        {
            copiedText = text;
            return Task.CompletedTask;
        };

        await vm.RequestImmediateRefreshAsync();
        DispatcherPump.Flush();

        PerformanceViewModel perf = vm.PerformanceVm;

        // CPU LogicalProcessors toggle & core series labels
        Assert.True(perf.IsCpuSelected);
        Assert.False(perf.ShowLogicalProcessors);
        Assert.Equal(10, perf.CoreSeriesList.Count);
        Assert.Equal("P0", perf.CoreSeriesList[0].Label);
        Assert.Equal("E4", perf.CoreSeriesList[4].Label);

        int chartUpdates = 0;
        perf.ChartsUpdated += (_, _) => chartUpdates++;
        perf.ToggleLogicalProcessorsCommand.Execute(null);
        Assert.True(perf.ShowLogicalProcessors);
        Assert.True(settings.Current.CpuShowLogicalProcessors);
        Assert.True(chartUpdates >= 1);

        // CopySummary Win11 format for CPU
        await perf.CopySummaryCommand.ExecuteAsync(null);
        Assert.NotNull(copiedText);
        Assert.StartsWith("CPU\tSynthetic Silicon M-Series (10-Core)", copiedText, StringComparison.Ordinal);
        Assert.Contains("\tBase speed:\t", copiedText, StringComparison.Ordinal);
        Assert.Contains("\tSockets:\t1", copiedText, StringComparison.Ordinal);
        Assert.Contains("\tCores:\t10", copiedText, StringComparison.Ordinal);
        Assert.Contains("\tLogical processors:\t10", copiedText, StringComparison.Ordinal);
        Assert.Contains("\tUtilization\t", copiedText, StringComparison.Ordinal);
        Assert.Contains("\tUp time\t", copiedText, StringComparison.Ordinal);
        Assert.Contains("\tProcesses\t120", copiedText, StringComparison.Ordinal);

        // Memory tile & 4-segment composition bar invariants
        perf.SelectTileByKind(PerformanceSubsystemKind.Memory);
        Assert.True(perf.IsMemorySelected);
        Assert.Equal(32UL * 1024 * 1024 * 1024, perf.MemoryTotalBytes);
        Assert.Equal(
            perf.MemoryTotalBytes,
            perf.MemoryInUseBytes + perf.MemoryModifiedBytes + perf.MemoryStandbyBytes + perf.MemoryFreeBytes);
        Assert.True(perf.MemoryInUseBytes > 0);
        Assert.True(perf.MemoryModifiedBytes > 0);
        Assert.True(perf.MemoryStandbyBytes > 0);
        Assert.True(perf.MemoryFreeBytes > 0);

        await perf.CopySummaryCommand.ExecuteAsync(null);
        Assert.NotNull(copiedText);
        Assert.StartsWith("Memory\t32.0 GB", copiedText, StringComparison.Ordinal);
        Assert.Contains("\tIn use:\t", copiedText, StringComparison.Ordinal);
        Assert.Contains("\tAvailable:\t", copiedText, StringComparison.Ordinal);
        Assert.Contains("\tCached:\t", copiedText, StringComparison.Ordinal);

        // Disk tile selection & CopySummary
        perf.SelectTileByKind(PerformanceSubsystemKind.Disk);
        Assert.True(perf.IsDiskSelected);
        Assert.Equal("SYNTHETIC AP1024Z NVMe", perf.DiskModelSubtitle);
        Assert.Equal("APFS", perf.DiskFileSystemText);
        Assert.NotNull(perf.ActiveDiskActiveSeries);
        Assert.NotNull(perf.ActiveDiskReadSeries);
        Assert.NotNull(perf.ActiveDiskWriteSeries);

        await perf.CopySummaryCommand.ExecuteAsync(null);
        Assert.NotNull(copiedText);
        Assert.Contains("SYNTHETIC AP1024Z NVMe", copiedText, StringComparison.Ordinal);
        Assert.Contains("\tCapacity:\t", copiedText, StringComparison.Ordinal);
        Assert.Contains("\tActive time:\t", copiedText, StringComparison.Ordinal);

        // Network tile selection & CopySummary
        perf.SelectTileByKind(PerformanceSubsystemKind.Network);
        Assert.True(perf.IsNetworkSelected);
        Assert.Contains("192.0.2.42", perf.NetIpv4Text, StringComparison.Ordinal);
        Assert.NotNull(perf.ActiveNetRxSeries);
        Assert.NotNull(perf.ActiveNetTxSeries);

        await perf.CopySummaryCommand.ExecuteAsync(null);
        Assert.NotNull(copiedText);
        Assert.Contains("Wi-Fi 6E Adapter", copiedText, StringComparison.Ordinal);
        Assert.Contains("\tIPv4 address:\t192.0.2.42", copiedText, StringComparison.Ordinal);

        // GPU tile selection & CopySummary
        perf.SelectTileByKind(PerformanceSubsystemKind.Gpu);
        Assert.True(perf.IsGpuSelected);
        Assert.Contains("Synthetic Integrated GPU", perf.GpuModelSubtitle, StringComparison.Ordinal);
        Assert.True(perf.GpuIsUnifiedMemory);
        Assert.True(perf.GpuHasEngines);
        Assert.NotNull(perf.ActiveGpuOverallSeries);
        Assert.NotNull(perf.ActiveGpu3dSeries);

        await perf.CopySummaryCommand.ExecuteAsync(null);
        Assert.NotNull(copiedText);
        Assert.Contains("Synthetic Integrated GPU (16-Core)", copiedText, StringComparison.Ordinal);
        Assert.Contains("\tUtilization:\t", copiedText, StringComparison.Ordinal);
        Assert.Contains("\tTemperature:\t", copiedText, StringComparison.Ordinal);

        // Edge-case memory invariant check: clamped UsedBytes > TotalBytes must never underflow
        SystemSnapshot raw = await client.SampleAsync(SamplingMask.All);
        SystemSnapshot extremeSnap = raw with
        {
            Memory = raw.Memory with
            {
                TotalBytes = 16UL * 1024 * 1024 * 1024,
                UsedBytes = 17UL * 1024 * 1024 * 1024, // intentionally oversized
                FreeBytes = 1024UL * 1024 * 1024,
            },
        };
        perf.SelectTileByKind(PerformanceSubsystemKind.Memory);
        perf.UpdateSnapshot(extremeSnap);
        Assert.Equal(
            perf.MemoryTotalBytes,
            perf.MemoryInUseBytes + perf.MemoryModifiedBytes + perf.MemoryStandbyBytes + perf.MemoryFreeBytes);
        Assert.Equal(perf.MemoryTotalBytes, perf.MemoryInUseBytes);
    }

    [AvaloniaFact]
    public async Task PerformanceViewModel_Windows11GpuEngines_DualMemory_AndIssue35Stats()
    {
        LocalizationService.Instance.SetLanguage("en");
        DispatcherPump.Flush();

        using var baseClient = FixtureLocator.CreateSyntheticFixtureClient();
        SettingsService settings = _temp.CreateSettingsService();
        using AppHistoryStore history = _temp.CreateAppHistoryStore();
        using var vm = new MainWindowViewModel(baseClient, settings, history, NavPage.Performance);
        PerformanceViewModel perf = vm.PerformanceVm;

        SystemSnapshot baseSnap = await baseClient.SampleAsync(
            SamplingMask.All,
            TestContext.Current.CancellationToken);

        const ulong GiB = 1024UL * 1024UL * 1024UL;
        const ulong MiB = 1024UL * 1024UL;

        var winGpuIntegrated = new GpuInfo(
            Index: 0,
            Id: "0x00000000_0x0000a001",
            Name: "Intel(R) UHD Graphics 770",
            Vendor: "Intel",
            DriverVersion: MetricValue<string>.Available("31.0.101.5590"),
            PciBusId: MetricValue<string>.Available("PCI bus 0, device 2, function 0"),
            CoreCount: MetricValue<uint>.Unavailable(MetricAvailability.Unsupported),
            IsUnifiedMemory: true,
            IsSleepingD3: false,
            UtilizationPct: MetricValue<double>.Available(2.0),
            ScaledUtilizationPct: MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
            Engine3dPct: MetricValue<double>.Available(2.0),
            EngineCopyPct: MetricValue<double>.Available(0.0),
            EngineVideoDecodePct: MetricValue<double>.Available(0.0),
            EngineVideoEncodePct: MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
            EngineComputePct: MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
            DedicatedMemoryTotalBytes: MetricValue<ulong>.Unavailable(MetricAvailability.NotApplicable),
            DedicatedMemoryUsedBytes: MetricValue<ulong>.Unavailable(MetricAvailability.NotApplicable),
            SharedMemoryTotalBytes: MetricValue<ulong>.Available((ulong)(15.9 * GiB)),
            SharedMemoryUsedBytes: MetricValue<ulong>.Available((ulong)(0.2 * GiB)),
            TemperatureCelsius: MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
            PowerWatts: MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
            CoreClockMhz: MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
            MemoryClockMhz: MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
            DriverDate: MetricValue<string>.Available("2025-06-18"),
            GraphicsApi: MetricValue<string>.Available("12 (FL 12.1)"),
            HardwareReservedMemoryBytes: MetricValue<ulong>.Unavailable(MetricAvailability.Unsupported),
            Engines:
            [
                new GpuEngineInfo("3D", 2.0),
                new GpuEngineInfo("Copy", 0.0),
                new GpuEngineInfo("Video Decode", 0.0),
                new GpuEngineInfo("Video Processing", 0.0),
            ]);

        var winGpuDiscrete = new GpuInfo(
            Index: 1,
            Id: "0x00000000_0x0000b102",
            Name: "NVIDIA GeForce RTX 5070 Ti",
            Vendor: "NVIDIA",
            DriverVersion: MetricValue<string>.Available("32.0.15.8157"),
            PciBusId: MetricValue<string>.Available("PCI bus 1, device 0, function 0"),
            CoreCount: MetricValue<uint>.Unavailable(MetricAvailability.Unsupported),
            IsUnifiedMemory: false,
            IsSleepingD3: false,
            UtilizationPct: MetricValue<double>.Available(18.0),
            ScaledUtilizationPct: MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
            Engine3dPct: MetricValue<double>.Available(18.0),
            EngineCopyPct: MetricValue<double>.Available(3.0),
            EngineVideoDecodePct: MetricValue<double>.Available(12.0),
            EngineVideoEncodePct: MetricValue<double>.Available(1.0),
            EngineComputePct: MetricValue<double>.Available(7.0),
            DedicatedMemoryTotalBytes: MetricValue<ulong>.Available(16UL * GiB),
            DedicatedMemoryUsedBytes: MetricValue<ulong>.Available(3UL * GiB),
            SharedMemoryTotalBytes: MetricValue<ulong>.Available((ulong)(15.5 * GiB)),
            SharedMemoryUsedBytes: MetricValue<ulong>.Available((ulong)(0.1 * GiB)),
            TemperatureCelsius: MetricValue<double>.Available(48.0),
            PowerWatts: MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
            CoreClockMhz: MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
            MemoryClockMhz: MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
            DriverDate: MetricValue<string>.Available("2025-10-09"),
            GraphicsApi: MetricValue<string>.Available("12 (FL 12.1)"),
            HardwareReservedMemoryBytes: MetricValue<ulong>.Available(477UL * MiB),
            Engines:
            [
                new GpuEngineInfo("3D", 18.0),
                new GpuEngineInfo("Copy", 3.0),
                new GpuEngineInfo("Video Encode", 1.0),
                new GpuEngineInfo("Video Decode", 12.0),
                new GpuEngineInfo("Video Processing", 4.0),
                new GpuEngineInfo("Compute_0", 7.0),
            ]);

        SystemSnapshot winSnap = baseSnap with
        {
            Capabilities = baseSnap.Capabilities with
            {
                Platform = PlatformId.Windows,
                GpuUnifiedMemory = false,
                GpuEngines = true,
                GpuTemperature = true,
            },
            Host = baseSnap.Host with { Platform = PlatformId.Windows },
            Memory = baseSnap.Memory with
            {
                TotalBytes = 32UL * GiB,
                MemoryType = MetricValue<string>.Available("DDR5"),
            },
            Disks =
            [
                baseSnap.Disks[0] with { Id = "0 C:", DiskType = DiskType.NvmeSsd, MountPoints = ["C:\\"] },
                baseSnap.Disks[1] with { Id = "1 D:", DiskType = DiskType.SataHdd, IsRemovable = false, MountPoints = ["D:\\"] },
                baseSnap.Disks[1] with { Id = "2 G:", DiskType = DiskType.UsbRemovable, IsRemovable = true, MountPoints = ["G:\\"] },
            ],
            Networks =
            [
                baseSnap.Networks[0] with
                {
                    Name = "Ethernet",
                    Description = "Realtek Gaming 2.5GbE Family Controller",
                    InterfaceType = NetworkInterfaceType.Ethernet,
                    LinkSpeedRxBps = MetricValue<ulong>.Available(2_500_000_000UL),
                    LinkSpeedTxBps = MetricValue<ulong>.Available(2_500_000_000UL),
                },
            ],
            Gpus = [winGpuIntegrated, winGpuDiscrete],
        };

        perf.UpdateSnapshot(winSnap);

        // Issue #35: Memory Type (DDR5), SATA & USB Disk Types, Network Link Speed
        perf.SelectTileByKind(PerformanceSubsystemKind.Memory);
        Assert.Contains("DDR5", perf.MemoryHardwareSubtitle, StringComparison.Ordinal);

        Assert.Equal("SSD (SATA)", PlatformFormatter.FormatDiskType(DiskType.SataSsd));
        Assert.Equal("HDD (SATA)", PlatformFormatter.FormatDiskType(DiskType.SataHdd));
        Assert.Equal("Removable (USB)", PlatformFormatter.FormatDiskType(DiskType.UsbRemovable));
        Assert.Equal("SSD (USB)", PlatformFormatter.FormatDiskType(DiskType.UsbSsd));

        perf.SelectTileByKind(PerformanceSubsystemKind.Network);
        Assert.True(perf.ShowNetLinkSpeed);
        Assert.Contains("2.5 Gbps", perf.NetLinkSpeedText, StringComparison.Ordinal);

        // Win11 Discrete GPU (GPU 1): 1:1 layout, 2x2 engine defaults, dual VRAM charts, metadata
        PerformanceTileViewModel discreteTile = perf.Tiles.Single(t => t.Id == "gpu:1:0x00000000_0x0000b102");
        perf.SelectedTile = discreteTile;
        Assert.Equal("GPU", perf.GpuTitle);
        Assert.Equal("NVIDIA GeForce RTX 5070 Ti", perf.GpuModelSubtitle);
        Assert.True(perf.ShowGpuMultiEngineGrid);
        Assert.Equal("3D", perf.GpuSlot0Name);
        Assert.Equal("18%", perf.GpuSlot0PctText);
        Assert.Equal("Copy", perf.GpuSlot1Name);
        Assert.Equal("3%", perf.GpuSlot1PctText);
        Assert.Equal("Video Encode", perf.GpuSlot2Name);
        Assert.Equal("1%", perf.GpuSlot2PctText);
        Assert.Equal("Video Decode", perf.GpuSlot3Name);
        Assert.Equal("12%", perf.GpuSlot3PctText);
        Assert.Equal(6, perf.AvailableGpuEngines.Count);

        // Dynamic engine dropdown swap
        perf.SelectGpuEngineForSlot(2, "Compute_0");
        Assert.Equal("Compute_0", perf.GpuSlot2Name);
        Assert.Equal("7%", perf.GpuSlot2PctText);

        // Single engine mode + dropdown selection
        perf.SetGpuSingleEngineCommand.Execute(null);
        Assert.True(perf.ShowGpuSingleEngineChart);
        Assert.False(perf.ShowGpuMultiEngineGrid);
        perf.SelectGpuEngineForSlot(-1, "Video Decode");
        Assert.Equal("Video Decode", perf.GpuSingleEngineName);
        Assert.Equal("12%", perf.GpuSingleEnginePctText);
        perf.SetGpuMultipleEnginesCommand.Execute(null);

        // Dual Dedicated + Shared GPU memory charts & combined GPU Memory KPI
        Assert.True(perf.ShowGpuDedicatedMemoryChartSection);
        Assert.True(perf.ShowGpuSharedMemoryChartSection);
        Assert.True(perf.ShowGpuCombinedMem);
        Assert.True(perf.ShowGpuDedicatedMem);
        Assert.True(perf.ShowGpuSharedMem);
        Assert.True(perf.ShowGpuTemperature);
        Assert.Equal("DirectX version", perf.GpuGraphicsApiLabel);
        Assert.Equal("12 (FL 12.1)", perf.GpuGraphicsApiText);
        Assert.True(perf.ShowGpuDriverDate);
        Assert.Equal("PCI bus 1, device 0, function 0", perf.GpuPhysicalLocationText);
        Assert.True(perf.ShowGpuHardwareReserved);
        Assert.Equal("477 MB", perf.GpuHardwareReservedText);

        // Localized zh-CN formatting check
        LocalizationService.Instance.SetLanguage("zh-CN");
        perf.RefreshLocalization();
        Assert.Equal("DirectX 版本", perf.GpuGraphicsApiLabel);
        Assert.Equal("PCI 总线 1、设备 0、功能 0", perf.GpuPhysicalLocationText);

        // Win11 Integrated GPU (GPU 0): hides Dedicated GPU memory cleanly, auto-picks [3D, Copy, Video Decode, Video Processing]
        LocalizationService.Instance.SetLanguage("en");
        perf.RefreshLocalization();
        PerformanceTileViewModel igpuTile = perf.Tiles.Single(t => t.Id == "gpu:0:0x00000000_0x0000a001");
        perf.SelectedTile = igpuTile;
        Assert.False(perf.ShowGpuDedicatedMem);
        Assert.False(perf.ShowGpuDedicatedMemoryChartSection);
        Assert.True(perf.ShowGpuSharedMemoryChartSection);
        Assert.Equal("Video Decode", perf.GpuSlot2Name);
        Assert.Equal("Video Processing", perf.GpuSlot3Name);
    }

    // =========================================================================
    // 6. MainWindowViewModel: Demand-Driven SamplingMask & EN <-> zh-CN Hot-Swap
    // =========================================================================

    [AvaloniaFact]
    public async Task MainWindowViewModel_DemandDrivenSamplingMask_OnlyRequestsActiveTabSubsystems()
    {
        using var recording = new RecordingCoreClient(FixtureLocator.CreateSyntheticFixtureClient());
        SettingsService settings = _temp.CreateSettingsService();
        using AppHistoryStore history = _temp.CreateAppHistoryStore();
        using var vm = new MainWindowViewModel(recording, settings, history, NavPage.Processes);

        // Processes tab: must NOT request Services, StartupApps, Users, or ProcessDetails
        await vm.RequestImmediateRefreshAsync();
        SamplingMask procMask = recording.RecordedMasks[^1];
        Assert.True(procMask.HasFlag(SamplingMask.Processes));
        Assert.True(procMask.HasFlag(SamplingMask.CpuCores));
        Assert.False(procMask.HasFlag(SamplingMask.Services));
        Assert.False(procMask.HasFlag(SamplingMask.StartupApps));
        Assert.False(procMask.HasFlag(SamplingMask.Users));
        Assert.False(procMask.HasFlag(SamplingMask.ProcessDetails));

        // Performance tab: still must NOT request Services or StartupApps
        vm.NavigateToPage(NavPage.Performance);
        await vm.RequestImmediateRefreshAsync();
        SamplingMask perfMask = recording.RecordedMasks[^1];
        Assert.False(perfMask.HasFlag(SamplingMask.Services));
        Assert.False(perfMask.HasFlag(SamplingMask.StartupApps));

        // Services tab: now requests Services, still NOT StartupApps
        int countBeforeServices = recording.SampleCount;
        vm.NavigateToPage(NavPage.Services);
        await DispatcherPump.WaitUntilAsync(() => recording.SampleCount > countBeforeServices, TimeSpan.FromSeconds(3));
        SamplingMask servicesMask = recording.RecordedMasks[^1];
        Assert.True(servicesMask.HasFlag(SamplingMask.Services));
        Assert.False(servicesMask.HasFlag(SamplingMask.StartupApps));

        // StartupApps tab: now requests StartupApps, NOT Services
        int countBeforeStartup = recording.SampleCount;
        vm.NavigateToPage(NavPage.StartupApps);
        await DispatcherPump.WaitUntilAsync(() => recording.SampleCount > countBeforeStartup, TimeSpan.FromSeconds(3));
        SamplingMask startupMask = recording.RecordedMasks[^1];
        Assert.True(startupMask.HasFlag(SamplingMask.StartupApps));
        Assert.False(startupMask.HasFlag(SamplingMask.Services));

        // Users tab: requests Users
        int countBeforeUsers = recording.SampleCount;
        vm.NavigateToPage(NavPage.Users);
        await DispatcherPump.WaitUntilAsync(() => recording.SampleCount > countBeforeUsers, TimeSpan.FromSeconds(3));
        Assert.True(recording.RecordedMasks[^1].HasFlag(SamplingMask.Users));

        // Details tab: requests ProcessDetails
        int countBeforeDetails = recording.SampleCount;
        vm.NavigateToPage(NavPage.Details);
        await DispatcherPump.WaitUntilAsync(() => recording.SampleCount > countBeforeDetails, TimeSpan.FromSeconds(3));
        Assert.True(recording.RecordedMasks[^1].HasFlag(SamplingMask.ProcessDetails));
    }

    [AvaloniaFact]
    public async Task MainWindowViewModel_LocalizationHotSwap_EnglishToSimplifiedChineseAndBack()
    {
        try
        {
            LocalizationService.Instance.SetLanguage("en");
            DispatcherPump.Flush();

            using var client = FixtureLocator.CreateSyntheticFixtureClient();
            SettingsService settings = _temp.CreateSettingsService();
            using AppHistoryStore history = _temp.CreateAppHistoryStore();
            using var vm = new MainWindowViewModel(client, settings, history, NavPage.Processes);
            await vm.RequestImmediateRefreshAsync();
            DispatcherPump.Flush();

            // English state
            Assert.Equal("en", LocalizationService.Instance.ResolvedLanguageCode);
            Assert.Equal("Processes", vm.ActivePageTitle);
            Assert.Equal("Processes", vm.NavItems[0].Title);
            Assert.Equal("Performance", vm.NavItems[1].Title);
            Assert.Equal("Settings", vm.SettingsNavItem.Title);
            Assert.Contains(vm.SettingsVm.ThemeChoices, c => c.Label == "Dark");
            Assert.True(Application.Current!.TryFindResource("Str.App.Title", out object? enTitle));
            Assert.Equal("Task Manager", enTitle);

            // Hot-swap to Simplified Chinese
            LocalizationService.Instance.SetLanguage("zh-CN");
            DispatcherPump.Flush();

            Assert.Equal("zh-CN", LocalizationService.Instance.ResolvedLanguageCode);
            Assert.Equal("进程", vm.ActivePageTitle);
            Assert.Equal("进程", vm.NavItems[0].Title);
            Assert.Equal("性能", vm.NavItems[1].Title);
            Assert.Equal("设置", vm.SettingsNavItem.Title);
            Assert.Contains(vm.SettingsVm.ThemeChoices, c => c.Label == "深色");
            Assert.Contains("搜索", vm.SearchPlaceholder, StringComparison.Ordinal);
            Assert.True(Application.Current!.TryFindResource("Str.App.Title", out object? zhTitle));
            Assert.Equal("任务管理器", zhTitle);

            // Hot-swap back to English
            LocalizationService.Instance.SetLanguage("en");
            DispatcherPump.Flush();

            Assert.Equal("en", LocalizationService.Instance.ResolvedLanguageCode);
            Assert.Equal("Processes", vm.ActivePageTitle);
            Assert.Equal("Processes", vm.NavItems[0].Title);
            Assert.Equal("Settings", vm.SettingsNavItem.Title);
            Assert.True(Application.Current!.TryFindResource("Str.App.Title", out object? restoredTitle));
            Assert.Equal("Task Manager", restoredTitle);
        }
        finally
        {
            LocalizationService.Instance.SetLanguage("en");
            DispatcherPump.Flush();
        }
    }

    [AvaloniaFact]
    public void LocalizationService_AllEightLanguages_HotSwapCleanlyWithExpectedTitles()
    {
        (string Code, string ExpectedTitle, string ExpectedPerf)[] locales =
        [
            ("en", "Task Manager", "Performance"),
            ("zh-CN", "任务管理器", "性能"),
            ("zh-TW", "工作管理員", "效能"),
            ("ja-JP", "タスク マネージャー", "パフォーマンス"),
            ("ko-KR", "작업 관리자", "성능"),
            ("de-DE", "Task-Manager", "Leistung"),
            ("fr-FR", "Gestionnaire des tâches", "Performance"),
            ("es-ES", "Administrador de tareas", "Rendimiento"),
        ];

        try
        {
            foreach ((string code, string expectedTitle, string expectedPerf) in locales)
            {
                LocalizationService.Instance.SetLanguage(code);
                DispatcherPump.Flush();

                Assert.Equal(code, LocalizationService.Instance.ResolvedLanguageCode);
                Assert.Equal(expectedTitle, LocalizationService.Instance.GetString("Str.App.Title"));
                Assert.Equal(expectedPerf, LocalizationService.Instance.GetString("Str.Nav.Performance"));
                Assert.Equal("CtrlShiftEsc", LocalizationService.Instance.GetString("Str.App.Brand"));
            }

            Assert.Equal("zh-TW", LocalizationService.NormalizePreference("zh-Hant-HK"));
            Assert.Equal("zh-CN", LocalizationService.NormalizePreference("zh_Hans_SG"));
            Assert.Equal("ja-JP", LocalizationService.NormalizePreference("ja"));
            Assert.Equal("ko-KR", LocalizationService.NormalizePreference("ko"));
            Assert.Equal("de-DE", LocalizationService.NormalizePreference("de-AT"));
            Assert.Equal("fr-FR", LocalizationService.NormalizePreference("fr-CA"));
            Assert.Equal("es-ES", LocalizationService.NormalizePreference("es-MX"));
        }
        finally
        {
            LocalizationService.Instance.SetLanguage("en");
            DispatcherPump.Flush();
        }
    }

    [AvaloniaFact]
    public async Task SystemLanguageDetection_FollowsOrderedOsPreferences_SurvivesRuntimeSwitches_AndRefreshesLive()
    {
        IReadOnlyList<string> mockOsLanguages = ["zh-Hans-US", "en-US"];
        SystemLanguageDetector.ProviderOverride = () => mockOsLanguages;

        try
        {
            // 1. Ordered preferred-language resolution & tag normalization
            Assert.Equal("zh-CN", LocalizationService.ResolveLanguageCode("system", ["pt-BR", "zh-Hans-US", "en-US"]));
            Assert.Equal("zh-TW", LocalizationService.ResolveLanguageCode("system", ["zh_TW.UTF-8"]));
            Assert.Equal("zh-TW", LocalizationService.ResolveLanguageCode("system", ["zh-CHT"]));
            Assert.Equal("zh-TW", LocalizationService.ResolveLanguageCode("system", ["yue-Hant-HK", "en-US"]));
            Assert.Equal("ja-JP", LocalizationService.ResolveLanguageCode("system", ["C.UTF-8", "POSIX", "ja_JP.UTF-8"]));
            Assert.Equal("en", LocalizationService.ResolveLanguageCode("system", ["en-CN", "zh-Hans-CN"]));
            Assert.Equal("en", LocalizationService.ResolveLanguageCode("system", ["ru-RU", "pt-BR"]));

            // 2. POSIX Linux env precedence: LC_ALL > LANGUAGE (colon-separated) > LC_MESSAGES > LANG, skipping C/POSIX
            IReadOnlyList<string> ubuntuZh = SystemLanguageDetector.ParsePosixLocaleEnv(
                lcAll: null,
                language: "zh_CN:zh:en_US",
                lcMessages: null,
                lang: "en_US.UTF-8");
            Assert.Equal("zh-CN", LocalizationService.ResolveLanguageCode("system", ubuntuZh));

            IReadOnlyList<string> lcAllJa = SystemLanguageDetector.ParsePosixLocaleEnv(
                lcAll: "ja_JP.UTF-8",
                language: "zh_CN:en_US",
                lcMessages: "de_DE.UTF-8",
                lang: "en_US.UTF-8");
            Assert.Equal("ja-JP", LocalizationService.ResolveLanguageCode("system", lcAllJa));

            IReadOnlyList<string> lcMessagesTw = SystemLanguageDetector.ParsePosixLocaleEnv(
                lcAll: null,
                language: null,
                lcMessages: "zh_TW.UTF-8",
                lang: "en_US.UTF-8");
            Assert.Equal("zh-TW", LocalizationService.ResolveLanguageCode("system", lcMessagesTw));

            IReadOnlyList<string> cUtf8Fallback = SystemLanguageDetector.ParsePosixLocaleEnv(
                lcAll: null,
                language: "ko_KR:en",
                lcMessages: "C.UTF-8",
                lang: "C.UTF-8");
            Assert.Equal("ko-KR", LocalizationService.ResolveLanguageCode("system", cUtf8Fallback));

            // 3. Switching explicit -> explicit -> "system" in Settings must NEVER be polluted by mutated CurrentUICulture
            using var client = FixtureLocator.CreateSyntheticFixtureClient();
            SettingsService settings = _temp.CreateSettingsService();
            settings.Current.Language = "en";
            settings.Save();
            using AppHistoryStore history = _temp.CreateAppHistoryStore();

            LocalizationService.Instance.SetLanguage("en");
            DispatcherPump.Flush();

            using var vm = new MainWindowViewModel(client, settings, history, NavPage.Settings);
            await vm.RequestImmediateRefreshAsync();
            DispatcherPump.Flush();
            Assert.Equal("en", LocalizationService.Instance.ResolvedLanguageCode);

            // User picks "Use system language" via SettingsViewModel
            vm.SettingsVm.SelectedLanguage = vm.SettingsVm.LanguageChoices.First(c => c.Value == "system");
            DispatcherPump.Flush();

            Assert.Equal("system", settings.Current.Language);
            Assert.Equal("zh-CN", LocalizationService.Instance.ResolvedLanguageCode);
            Assert.Equal("任务管理器", LocalizationService.Instance.GetString("Str.App.Title"));
            Assert.Equal("system", vm.SettingsVm.SelectedLanguage?.Value);

            // Switch to explicit German, then back to "system" -> must still resolve to OS zh-CN
            vm.SettingsVm.SelectedLanguage = vm.SettingsVm.LanguageChoices.First(c => c.Value == "de-DE");
            DispatcherPump.Flush();
            Assert.Equal("de-DE", LocalizationService.Instance.ResolvedLanguageCode);

            vm.SettingsVm.SelectedLanguage = vm.SettingsVm.LanguageChoices.First(c => c.Value == "system");
            DispatcherPump.Flush();
            Assert.Equal("zh-CN", LocalizationService.Instance.ResolvedLanguageCode);

            // 4. Live OS display language change while Language == "system" hot-swaps via RefreshSystemLanguageIfNeeded
            mockOsLanguages = ["ja-JP", "en-US"];
            Assert.True(LocalizationService.Instance.RefreshSystemLanguageIfNeeded());
            DispatcherPump.Flush();
            Assert.Equal("ja-JP", LocalizationService.Instance.ResolvedLanguageCode);
            Assert.Equal("タスク マネージャー", LocalizationService.Instance.GetString("Str.App.Title"));
            Assert.False(LocalizationService.Instance.RefreshSystemLanguageIfNeeded());

            // Explicit user choice is never overridden by RefreshSystemLanguageIfNeeded
            vm.SettingsVm.SelectedLanguage = vm.SettingsVm.LanguageChoices.First(c => c.Value == "fr-FR");
            DispatcherPump.Flush();
            mockOsLanguages = ["ko-KR"];
            Assert.False(LocalizationService.Instance.RefreshSystemLanguageIfNeeded());
            Assert.Equal("fr-FR", LocalizationService.Instance.ResolvedLanguageCode);

            // 5. Real host OS detector smoke test (non-throwing, returns at least one non-empty language tag)
            SystemLanguageDetector.ProviderOverride = null;
            IReadOnlyList<string> realHostLangs = SystemLanguageDetector.GetPreferredSystemLanguages();
            Assert.NotEmpty(realHostLangs);
            Assert.All(realHostLangs, tag => Assert.False(string.IsNullOrWhiteSpace(tag)));
        }
        finally
        {
            SystemLanguageDetector.ProviderOverride = null;
            LocalizationService.Instance.SetLanguage("en");
            DispatcherPump.Flush();
        }
    }

    [AvaloniaFact]
    public async Task WindowChromeStyle_AndColumnResizers_WorkAndClampCleanly()
    {
        using var temp = new TempTestDirectory("winui3-chrome-cols");
        using var client = new AnimatedFixtureCoreClient(FixtureLocator.ResolveSyntheticDesktopPath());
        SettingsService settings = temp.CreateSettingsService();
        using AppHistoryStore history = temp.CreateAppHistoryStore();

        using var vm = new MainWindowViewModel(client, settings, history, NavPage.Processes);
        await vm.RequestImmediateRefreshAsync();
        DispatcherPump.Flush();

        // Default chrome style is Windows 11 across platforms
        Assert.Equal(WindowChromeStyleOption.Windows11, settings.Current.WindowChromeStyle);
        if (!OperatingSystem.IsWindows())
        {
            Assert.True(vm.UseCustomWin11Chrome);
            Assert.False(vm.ShowMacTrafficLightSpacer);
            Assert.True(vm.SettingsVm.ShowWindowChromeOption);

            bool chromeChangedFired = false;
            vm.WindowChromeChanged += () => chromeChangedFired = true;
            vm.SettingsVm.SelectedWindowChrome = vm.SettingsVm.WindowChromeChoices.First(c => c.Value == WindowChromeStyleOption.Native);
            Assert.True(chromeChangedFired);
            Assert.False(vm.UseCustomWin11Chrome);
            Assert.Equal(OperatingSystem.IsMacOS(), vm.ShowMacTrafficLightSpacer);
        }

        // Processes resizable column clamping + Has*Heat flags
        double origCpuWidth = vm.ProcessesVm.CpuColWidth;
        vm.ProcessesVm.AdjustColumnWidth("Cpu", 40);
        Assert.Equal(origCpuWidth + 40, vm.ProcessesVm.CpuColWidth);
        vm.ProcessesVm.AdjustColumnWidth("Cpu", -999);
        Assert.Equal(56.0, vm.ProcessesVm.CpuColWidth);
        vm.ProcessesVm.AdjustColumnWidth("Cpu", 999);
        Assert.Equal(260.0, vm.ProcessesVm.CpuColWidth);
        Assert.Contains(vm.ProcessesVm.Rows, r => r.IsMetricRow && (r.HasCpuHeat || r.HasMemoryHeat));

        // Details Description column + resizer clamping
        vm.NavigateToPage(NavPage.Details);
        await vm.RequestImmediateRefreshAsync();
        DispatcherPump.Flush();
        Assert.NotEmpty(vm.DetailsVm.Rows);
        Assert.Contains(vm.DetailsVm.Rows, r => !string.IsNullOrWhiteSpace(r.Description));
        double origDetailsNameWidth = vm.DetailsVm.NameColWidth;
        vm.DetailsVm.AdjustColumnWidth("Name", 50);
        Assert.Equal(origDetailsNameWidth + 50, vm.DetailsVm.NameColWidth);
        vm.DetailsVm.AdjustColumnWidth("Name", -999);
        Assert.Equal(44.0, vm.DetailsVm.NameColWidth);

        // Services resizer clamping
        double origServicesPidWidth = vm.ServicesVm.PidColWidth;
        vm.ServicesVm.AdjustColumnWidth("Pid", 20);
        Assert.Equal(origServicesPidWidth + 20, vm.ServicesVm.PidColWidth);
        vm.ServicesVm.AdjustColumnWidth("Pid", -999);
        Assert.Equal(44.0, vm.ServicesVm.PidColWidth);
    }
}
