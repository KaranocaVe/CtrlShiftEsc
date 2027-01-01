using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using CtrlShiftEsc.Managed;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Controls;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;
using CtrlShiftEsc.UI.Services;
using CtrlShiftEsc.UI.ViewModels;
using CtrlShiftEsc.UI.Views;
using Xunit;

namespace CtrlShiftEsc.UI.Tests;

/// <summary>
/// Deep stress, memory/lifecycle leak, differential virtualization fuzzing, and 8-locale
/// layout/rendering invariant tests.
/// </summary>
[Trait("Category", "Integration")]
public sealed class StressLeakAndAllLocalesTests : IDisposable
{
    public void Dispose()
    {
        LocalizationService.Instance.SetLanguage("en");
        if (Application.Current is App app)
        {
            app.ApplyTheme(AppThemeOption.Dark);
        }

        DispatcherPump.Flush();
    }

    [AvaloniaFact]
    public async Task All8Locales_FullAndCompactLayouts_RenderNonBlankZeroOverlapAndFormatSafely()
    {
        var app = Assert.IsType<App>(Application.Current);
        using var tmp = new TempTestDirectory("all-8-locales");
        using var history = tmp.CreateAppHistoryStore();
        SettingsService settings = tmp.CreateSettingsService();
        settings.Current.UpdateSpeed = UpdateSpeedOption.Paused;
        settings.Save();

        using var client = new AnimatedFixtureCoreClient(FixtureLocator.ResolveSyntheticDesktopPath());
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
        MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(window.DataContext);

        window.Show();
        DispatcherPump.Flush();

        try
        {
            for (int i = 0; i < 8; i++)
            {
                await vm.RequestImmediateRefreshAsync();
            }

            DispatcherPump.Flush();

            // LocalizationService.FormatString must never throw even if an extra or missing arg occurs.
            LocalizationService loc = LocalizationService.Instance;
            Assert.False(string.IsNullOrEmpty(loc.FormatString("Str.Dialog.Efficiency.Body", "DemoProc")));
            Assert.False(string.IsNullOrEmpty(loc.FormatString("Str.Dialog.EndCritical.Body", "OnlyOneArg")));

            Border searchShell = Assert.IsType<Border>(window.FindControl<Border>("SearchShellBorder"));
            TextBlock titleText = Assert.IsType<TextBlock>(window.FindControl<TextBlock>("AppTitleText"));

            NavPage[] auditPages = [NavPage.Processes, NavPage.Performance, NavPage.Details, NavPage.Users, NavPage.Settings];

            foreach (string lang in LocalizationService.SupportedLanguageCodes)
            {
                vm.Settings.Current.Language = lang;
                loc.SetLanguage(lang);
                vm.NotifySettingsApplied();

                // Verify comma-decimal and CJK locales format percentages & bytes without throwing or producing empty text.
                Assert.False(string.IsNullOrWhiteSpace(MetricFormatter.FormatPercent(42.5, decimals: 1)));
                Assert.False(string.IsNullOrWhiteSpace(MetricFormatter.FormatBytes(3UL * 1024 * 1024 * 1024)));

                // Full width (1180x740): render & validate non-blank frames and non-NaN geometry across key pages.
                window.Width = 1180;
                window.Height = 740;
                foreach (NavPage page in auditPages)
                {
                    vm.NavigateToPage(page);
                    DispatcherPump.Flush();
                    window.UpdateLayout();
                    DispatcherPump.Flush();

                    AssertNoInvalidControlBounds(window, lang, page, 1180);

                    using WriteableBitmap? frame = window.CaptureRenderedFrame();
                    Assert.NotNull(frame);
                    FrameSnapshot metrics = FrameSnapshot.Analyze(frame!);
                    Assert.True(
                        metrics.LuminanceStdDev > 4.0 && metrics.DistinctQuantizedColors >= 10,
                        $"Locale '{lang}' page '{page}' rendered flat/blank (stdDev={metrics.LuminanceStdDev:F2}, colors={metrics.DistinctQuantizedColors}).");
                }

                // Compact width (520x580): verify title never collides with GlobalSearchBox in ANY of the 8 locales!
                vm.NavigateToPage(NavPage.Processes);
                window.Width = 520;
                window.Height = 580;
                DispatcherPump.Flush();
                window.UpdateLayout();
                DispatcherPump.Flush();

                Point? sp = searchShell.TranslatePoint(default, window);
                Point? tp = titleText.TranslatePoint(default, window);
                Assert.True(sp.HasValue && tp.HasValue);
                Rect searchRect = new(sp!.Value, searchShell.Bounds.Size);
                Rect titleRect = new(tp!.Value, titleText.Bounds.Size);
                Assert.True(
                    searchRect.Left >= titleRect.Right - 1.5,
                    $"Locale '{lang}' at 520px: SearchShell ({searchRect.Left:F1}) overlapped AppTitle ({titleRect.Right:F1}).");
            }
        }
        finally
        {
            window.Close();
            vm.Dispose();
            DispatcherPump.Flush();
        }
    }

    private static void AssertNoInvalidControlBounds(Window window, string lang, NavPage page, int width)
    {
        foreach (Control ctrl in window.GetVisualDescendants().OfType<Control>())
        {
            if (!ctrl.IsVisible)
            {
                continue;
            }

            Assert.True(
                double.IsFinite(ctrl.Bounds.Width) && double.IsFinite(ctrl.Bounds.Height) &&
                ctrl.Bounds.Width >= 0 && ctrl.Bounds.Height >= 0,
                $"Invalid control bounds {ctrl.Bounds} on {ctrl.GetType().Name} ({lang}/{page}@{width}px).");
        }
    }

    [AvaloniaFact]
    public async Task HighChurn2500ProcessesAnd500Services_50Ticks_VirtualizationAndMemoryStayBounded()
    {
        var app = Assert.IsType<App>(Application.Current);
        using var tmp = new TempTestDirectory("stress-2500-procs");
        using var history = tmp.CreateAppHistoryStore();
        SettingsService settings = tmp.CreateSettingsService();
        settings.Current.UpdateSpeed = UpdateSpeedOption.Paused;
        settings.Save();

        using var fixture = FixtureLocator.CreateSyntheticFixtureClient();
        SystemSnapshot baseSnap = await fixture.SampleAsync(SamplingMask.All, TestContext.Current.CancellationToken);
        ProcessInfo protoProc = baseSnap.Processes[0];
        ServiceInfo protoSvc = baseSnap.Services[0];

        var services500 = new ServiceInfo[500];
        for (int s = 0; s < 500; s++)
        {
            services500[s] = protoSvc with
            {
                Name = $"svc_stress_{s:D4}",
                DisplayName = $"Stress Service {s:D4}",
                Pid = s % 3 == 0 ? (uint)(20000 + s) : null,
                Status = s % 3 == 0 ? "Running" : "Stopped",
            };
        }

        // Build 2,500 processes with 20% PID churn per tick (500 ephemeral PIDs replaced every tick).
        SystemSnapshot BuildTickSnapshot(int tick, SamplingMask mask)
        {
            var procs = new ProcessInfo[2500];
            for (int i = 0; i < 2000; i++)
            {
                int grp = i / 5;
                string gName = $"SteadyApp_{grp:D3}";
                uint pid = (uint)(10000 + i);
                procs[i] = protoProc with
                {
                    Pid = pid,
                    StartTimeNs = 1_000_000UL + pid,
                    Name = $"{gName}_proc",
                    DisplayName = gName,
                    GroupKey = gName,
                    Tier = grp < 80 ? ProcessTier.App : (grp < 300 ? ProcessTier.Background : ProcessTier.System),
                    CpuPct = MetricValue<double>.Available(((i + tick * 7) % 100) * 0.1),
                    CpuTimeMs = MetricValue<ulong>.Available((ulong)(1000 + tick * 50 + (i % 20))),
                    MemoryWorkingBytes = MetricValue<ulong>.Available((ulong)(10 + ((i + tick) % 200)) * 1024UL * 1024UL),
                };
            }

            // 500 transient processes with brand new PIDs every tick to stress row caches & GC.
            uint ephemeralBase = (uint)(100_000 + (tick * 1000));
            for (int j = 0; j < 500; j++)
            {
                uint pid = ephemeralBase + (uint)j;
                string name = $"TransientWorker_{tick}_{j:D3}";
                procs[2000 + j] = protoProc with
                {
                    Pid = pid,
                    StartTimeNs = 9_000_000UL + pid,
                    Name = name,
                    DisplayName = name,
                    GroupKey = name,
                    Tier = ProcessTier.Background,
                    CpuPct = MetricValue<double>.Available((j % 20) * 0.2),
                    CpuTimeMs = MetricValue<ulong>.Available(100),
                    MemoryWorkingBytes = MetricValue<ulong>.Available(8UL * 1024UL * 1024UL),
                };
            }

            return baseSnap with
            {
                Sequence = (ulong)(tick + 1),
                ElapsedMs = tick == 0 ? 0UL : 1000UL,
                IncludeMask = mask,
                Processes = procs,
                Services = services500,
            };
        }

        using var client = new SteppingSnapshotClient(baseSnap.Capabilities, BuildTickSnapshot);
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
        MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(window.DataContext);

        window.Show();
        DispatcherPump.Flush();

        try
        {
            await vm.RequestImmediateRefreshAsync();
            DispatcherPump.Flush();
            window.UpdateLayout();

            // Expand 10 multi-process groups at the top to stress tree diffing under churn.
            int expanded = 0;
            foreach (ProcessRowViewModel row in vm.ProcessesVm.Rows.ToList())
            {
                if (row.IsExpandable && expanded < 10)
                {
                    vm.ProcessesVm.ToggleRowExpandedCommand.Execute(row);
                    expanded++;
                }
            }

            DispatcherPump.Flush();
            window.UpdateLayout();

            ProcessesView procView = Assert.IsType<ProcessesView>(window.GetVisualDescendants().OfType<ProcessesView>().First());
            ListBox procList = Assert.IsAssignableFrom<ListBox>(procView.FindControl<ListBox>("ProcessListBox"));
            InPlaceVirtualizingStackPanel panel = Assert.IsType<InPlaceVirtualizingStackPanel>(
                procList.GetVisualDescendants().OfType<InPlaceVirtualizingStackPanel>().First());

            long memAfterWarmup = 0;
            var sw = Stopwatch.StartNew();

            for (int tick = 1; tick <= 50; tick++)
            {
                if (tick == 20)
                {
                    vm.SearchQuery = "SteadyApp_00";
                }
                else if (tick == 25)
                {
                    vm.SearchQuery = string.Empty;
                }

                await vm.RequestImmediateRefreshAsync();
                DispatcherPump.Flush();
                window.UpdateLayout();

                // Virtualization invariant: even with 2,500 processes, realized + pooled children stay tiny!
                Assert.True(
                    panel.Children.Count <= 160,
                    $"Tick {tick}: virtualization broke down (panel.Children.Count={panel.Children.Count} for 2,500 processes).");

                // Visible containers must never hold duplicate DataContexts.
                var visibleContexts = new HashSet<object>(ReferenceEqualityComparer.Instance);
                foreach (Control child in panel.Children)
                {
                    if (child.IsVisible && child.DataContext is not null)
                    {
                        Assert.True(visibleContexts.Add(child.DataContext), $"Tick {tick}: duplicate DataContext in visible containers.");
                    }
                }

                if (tick == 15)
                {
                    GC.Collect(2, GCCollectionMode.Aggressive, true, true);
                    GC.WaitForPendingFinalizers();
                    GC.Collect(2, GCCollectionMode.Aggressive, true, true);
                    memAfterWarmup = GC.GetTotalMemory(forceFullCollection: true);
                }
            }

            sw.Stop();
            GC.Collect(2, GCCollectionMode.Aggressive, true, true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Aggressive, true, true);
            long memAtEnd = GC.GetTotalMemory(forceFullCollection: true);

            double heapGrowthMb = (memAtEnd - memAfterWarmup) / (1024.0 * 1024.0);
            Assert.True(
                heapGrowthMb < 48.0,
                $"Runaway managed heap growth across 35 high-churn ticks (2,500 procs/tick): +{heapGrowthMb:F1} MB.");

            // Also verify 500 Services load cleanly into ServicesView with virtualization intact.
            vm.NavigateToPage(NavPage.Services);
            await vm.RequestImmediateRefreshAsync();
            DispatcherPump.Flush();
            window.UpdateLayout();
            Assert.Equal(500, vm.ServicesVm.Rows.Count);
        }
        finally
        {
            window.Close();
            vm.Dispose();
            DispatcherPump.Flush();
        }
    }

    [AvaloniaFact]
    public void CollectionReconcilerAndVirtualizingPanel_DifferentialFuzz_120RandomMutations_ExactParity()
    {
        var items = new ObservableCollection<string>();
        for (int i = 0; i < 80; i++)
        {
            items.Add($"Row_{i:D4}");
        }

        var listBox = new RecyclingListBox
        {
            Width = 320,
            Height = 260,
            ItemsSource = items,
            ItemsPanel = new FuncTemplate<Panel?>(() => new InPlaceVirtualizingStackPanel()),
        };
        var window = new Window { Width = 340, Height = 280, Content = listBox };
        window.Show();
        DispatcherPump.Flush();

        try
        {
            string pinned = items[25];
            listBox.SelectedItem = pinned;
            ScrollViewer sv = listBox.GetVisualDescendants().OfType<ScrollViewer>().First();
            InPlaceVirtualizingStackPanel panel = listBox.GetVisualDescendants().OfType<InPlaceVirtualizingStackPanel>().First();
            sv.Offset = new Vector(0, 200);
            DispatcherPump.Flush();

            var rng = new Random(20270102);
            int nextId = 100;

            for (int step = 0; step < 120; step++)
            {
                var desired = items.ToList();
                int op = rng.Next(0, 6);
                switch (op)
                {
                    case 0: // Add burst at random indices
                        for (int k = 0; k < rng.Next(1, 6); k++)
                        {
                            desired.Insert(rng.Next(0, desired.Count + 1), $"Row_{nextId++:D4}");
                        }

                        break;
                    case 1: // Remove random non-pinned items
                        for (int k = 0; k < rng.Next(1, 5) && desired.Count > 25; k++)
                        {
                            int rmIdx = rng.Next(0, desired.Count);
                            if (desired[rmIdx] != pinned)
                            {
                                desired.RemoveAt(rmIdx);
                            }
                        }

                        break;
                    case 2: // Shuffle subset (simulating CPU-sort tick reordering)
                        for (int k = 0; k < 8 && desired.Count > 1; k++)
                        {
                            int a = rng.Next(0, desired.Count);
                            int b = rng.Next(0, desired.Count);
                            (desired[a], desired[b]) = (desired[b], desired[a]);
                        }

                        break;
                    case 3: // Move pinned item to top or bottom
                        desired.Remove(pinned);
                        desired.Insert(step % 2 == 0 ? 0 : desired.Count, pinned);
                        break;
                    case 4: // Sort ascending/descending
                        desired.Sort(StringComparer.Ordinal);
                        if (step % 2 == 1)
                        {
                            desired.Reverse();
                        }

                        break;
                    default: // Replace a few non-pinned items
                        for (int k = 0; k < 3; k++)
                        {
                            int idx = rng.Next(0, desired.Count);
                            if (desired[idx] != pinned)
                            {
                                desired[idx] = $"Row_{nextId++:D4}";
                            }
                        }

                        break;
                }

                CollectionReconciler.Reconcile(items, desired, preserveItem: pinned);
                DispatcherPump.Flush();
                window.UpdateLayout();

                Assert.Equal(desired, items.ToArray());
                Assert.Same(pinned, listBox.SelectedItem);
                Assert.True(panel.Children.Count <= 120, $"Step {step}: panel children exploded to {panel.Children.Count}.");

                // Every realized container must strictly match Items[index].
                for (int i = 0; i < items.Count; i++)
                {
                    if (listBox.ContainerFromIndex(i) is ListBoxItem container)
                    {
                        Assert.Same(items[i], container.DataContext);
                    }
                }
            }
        }
        finally
        {
            window.Close();
            DispatcherPump.Flush();
        }
    }

    [AvaloniaFact]
    public async Task ViewsAttachDetachLifecycle_PerformanceAndSettingsViews_AreCollectableByGc()
    {
        using var tmp = new TempTestDirectory("view-leak-check");
        using var history = tmp.CreateAppHistoryStore();
        SettingsService settings = tmp.CreateSettingsService();
        settings.Current.UpdateSpeed = UpdateSpeedOption.Paused;
        settings.Save();

        using var fixture = FixtureLocator.CreateSyntheticFixtureClient();
        using var mainVm = new MainWindowViewModel(fixture, settings, history, NavPage.Processes);
        await mainVm.RequestImmediateRefreshAsync();
        DispatcherPump.Flush();

        var window = new Window { Width = 900, Height = 640 };
        window.Show();
        DispatcherPump.Flush();

        try
        {
            (WeakReference perfWeak, WeakReference settingsWeak) = CreateAttachAndDetachViews(window, mainVm);

            // Force thorough GC passes to verify VM event subscriptions did NOT root detached views!
            for (int i = 0; i < 4; i++)
            {
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                DispatcherPump.Flush();
            }

            Assert.False(perfWeak.IsAlive, "Detached PerformanceView is still rooted (event subscription leak on PerformanceViewModel).");
            Assert.False(settingsWeak.IsAlive, "Detached SettingsView is still rooted (event subscription leak on SettingsViewModel).");
        }
        finally
        {
            window.Close();
            DispatcherPump.Flush();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference PerfView, WeakReference SettingsView) CreateAttachAndDetachViews(
        Window window,
        MainWindowViewModel mainVm)
    {
        // PerformanceView keeps explicit DataContext to prove OnDetachedFromVisualTree unsubscribes
        // ChartsUpdated, PropertyChanged, and Tiles.CollectionChanged directly.
        var perfView = new PerformanceView { DataContext = mainVm.PerformanceVm };
        window.Content = perfView;
        DispatcherPump.Flush();
        window.UpdateLayout();

        // SettingsView inherits DataContext from Window (clearing Button.Command CanExecuteChanged
        // on visual-tree detach) while proving SettingsView.OnDetachedFromVisualTree leaves zero
        // PropertyChanged or FrameAnimator roots behind.
        window.DataContext = mainVm.SettingsVm;
        var settingsView = new SettingsView();
        window.Content = settingsView;
        DispatcherPump.Flush();
        window.UpdateLayout();

        window.Content = new Border();
        window.DataContext = null;
        DispatcherPump.Flush();
        window.UpdateLayout();
        // Commit one compositor frame so Avalonia's scene graph flushes the previous visual batch.
        window.CaptureRenderedFrame()?.Dispose();
        DispatcherPump.Flush();

        return (new WeakReference(perfView), new WeakReference(settingsView));
    }
}
