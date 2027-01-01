using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using CtrlShiftEsc.Managed;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Services;
using CtrlShiftEsc.UI.ViewModels;
using CtrlShiftEsc.UI.Views;
using Xunit;

namespace CtrlShiftEsc.UI.Tests;

/// <summary>
/// Measures and guards interactive motion responsiveness (fast scrolling, column-resize dragging,
/// continuous window resizing across responsive breakpoints, search filtering with active selection,
/// and expand/collapse + mid-scroll live telemetry ticks) at realistic desktop process counts (~400 procs).
/// </summary>
[Trait("Category", "Benchmark")]
public sealed class InteractiveMotionBenchmarkTests(ITestOutputHelper output)
{
    private sealed class ScaledWorkloadCoreClient : ICoreClient
    {
        private readonly AnimatedFixtureCoreClient _inner;
        private readonly int _targetProcessCount;

        public ScaledWorkloadCoreClient(string fixturePath, int targetProcessCount = 400)
        {
            _inner = new AnimatedFixtureCoreClient(fixturePath);
            _targetProcessCount = targetProcessCount;
        }

        public uint AbiVersion => _inner.AbiVersion;

        public PlatformCapabilities GetCapabilities() => _inner.GetCapabilities();

        public async Task<SystemSnapshot> SampleAsync(
            SamplingMask mask = SamplingMask.All,
            CancellationToken cancellationToken = default)
        {
            SystemSnapshot snap = await _inner.SampleAsync(mask, cancellationToken).ConfigureAwait(false);
            if (snap.Processes.Count == 0 || snap.Processes.Count >= _targetProcessCount)
            {
                return snap;
            }

            var scaled = new List<ProcessInfo>(_targetProcessCount);
            IReadOnlyList<ProcessInfo> src = snap.Processes;
            uint nextPid = 10_000;
            int batch = 0;
            while (scaled.Count < _targetProcessCount)
            {
                for (int i = 0; i < src.Count && scaled.Count < _targetProcessCount; i++)
                {
                    ProcessInfo p = src[i];
                    if (batch == 0)
                    {
                        scaled.Add(p);
                    }
                    else
                    {
                        uint pid = nextPid++;
                        string suffix = (batch % 4 == 0) ? string.Empty : $" #{batch}";
                        string? exePath = string.IsNullOrEmpty(p.ExePath) || batch % 4 == 0
                            ? p.ExePath
                            : $"{p.ExePath}.{batch}";
                        scaled.Add(p with
                        {
                            Pid = pid,
                            StartTimeNs = p.StartTimeNs + ((ulong)batch * 1_000_000UL),
                            Name = $"{p.Name}{suffix}",
                            DisplayName = string.IsNullOrEmpty(p.DisplayName) ? string.Empty : $"{p.DisplayName}{suffix}",
                            GroupKey = batch % 4 == 0 ? p.GroupKey : $"{p.GroupKey}_{batch}",
                            ExePath = exePath,
                        });
                    }
                }

                batch++;
            }

            return snap with { Processes = scaled, Services = ScaleServices(snap.Services, 250) };
        }

        private static IReadOnlyList<ServiceInfo> ScaleServices(IReadOnlyList<ServiceInfo> src, int target)
        {
            if (src.Count == 0 || src.Count >= target)
            {
                return src;
            }

            var scaled = new List<ServiceInfo>(target);
            int batch = 0;
            while (scaled.Count < target)
            {
                for (int i = 0; i < src.Count && scaled.Count < target; i++)
                {
                    ServiceInfo s = src[i];
                    scaled.Add(batch == 0 ? s : s with { Name = $"{s.Name}_{batch}" });
                }

                batch++;
            }

            return scaled;
        }

        public Task ExecuteProcessActionAsync(uint pid, ulong startTimeNs, ProcessActionKind action, long arg = 0, CancellationToken cancellationToken = default) =>
            _inner.ExecuteProcessActionAsync(pid, startTimeNs, action, arg, cancellationToken);

        public Task SetProcessPriorityAsync(uint pid, ulong startTimeNs, PriorityLevel level, CancellationToken cancellationToken = default) =>
            _inner.SetProcessPriorityAsync(pid, startTimeNs, level, cancellationToken);

        public Task SetProcessEfficiencyModeAsync(uint pid, ulong startTimeNs, bool enabled, CancellationToken cancellationToken = default) =>
            _inner.SetProcessEfficiencyModeAsync(pid, startTimeNs, enabled, cancellationToken);

        public Task SetProcessAffinityAsync(uint pid, ulong startTimeNs, ulong affinityMask, CancellationToken cancellationToken = default) =>
            _inner.SetProcessAffinityAsync(pid, startTimeNs, affinityMask, cancellationToken);

        public Task ExecuteServiceActionAsync(string name, ServiceActionKind action, string? scope = null, CancellationToken cancellationToken = default) =>
            _inner.ExecuteServiceActionAsync(name, action, scope, cancellationToken);

        public Task ExecuteStartupActionAsync(string id, StartupActionKind action, CancellationToken cancellationToken = default) =>
            _inner.ExecuteStartupActionAsync(id, action, cancellationToken);

        public void Dispose() => _inner.Dispose();
    }

    private readonly record struct GestureMetrics(double AvgMs, double P95Ms, double MaxMs, double AllocKb);

    private static GestureMetrics MeasureFrames(int frameCount, Action<int> stepFrame)
    {
        // Warmup 3 frames
        for (int w = 0; w < 3; w++)
        {
            stepFrame(w);
        }

        var times = new double[frameCount];
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();

        for (int i = 0; i < frameCount; i++)
        {
            long t0 = Stopwatch.GetTimestamp();
            stepFrame(i);
            times[i] = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        }

        long allocAfter = GC.GetAllocatedBytesForCurrentThread();
        Array.Sort(times);

        double sum = 0;
        for (int i = 0; i < times.Length; i++)
        {
            sum += times[i];
        }

        return new GestureMetrics(
            AvgMs: sum / times.Length,
            P95Ms: times[(int)(times.Length * 0.95)],
            MaxMs: times[^1],
            AllocKb: (allocAfter - allocBefore) / 1024.0);
    }

    [AvaloniaFact]
    public async Task InteractiveMotion_ScrollColumnDragWindowResizeAndSearch_StayResponsive()
    {
        var app = Assert.IsType<App>(Application.Current);
        using var temp = new TempTestDirectory("motion-bench");
        using var client = new ScaledWorkloadCoreClient(FixtureLocator.ResolveSyntheticDesktopPath(), targetProcessCount: 500);
        SettingsService settings = temp.CreateSettingsService();
        settings.Current.Theme = AppThemeOption.Dark;
        settings.Current.Language = "en";
        settings.Save();
        using AppHistoryStore history = temp.CreateAppHistoryStore();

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
            await vm.RequestImmediateRefreshAsync();
            DispatcherPump.Flush();
            window.UpdateLayout();
            _ = window.CaptureRenderedFrame();
            Assert.True(vm.ProcessesVm.Rows.Count >= 200, $"Expected >=200 rows, got {vm.ProcessesVm.Rows.Count}");

            // 1. ProcessesView Fast Scroll (60 frames)
            ProcessesView procView = window.GetVisualDescendants().OfType<ProcessesView>().First();
            ListBox procList = procView.FindControl<ListBox>("ProcessListBox")!;
            ScrollViewer procSv = procList.Scroll as ScrollViewer ?? procList.FindDescendantOfType<ScrollViewer>()!;
            double procMaxY = Math.Max(1.0, procSv.Extent.Height - procSv.Viewport.Height);
            GestureMetrics procScroll = MeasureFrames(60, i =>
            {
                double y = Math.Min(procMaxY, (i < 30 ? i : 60 - i) * 64.0);
                procSv.Offset = new Vector(0, y);
                window.UpdateLayout();
                using var frame = window.CaptureRenderedFrame();
            });
            procSv.Offset = default;
            window.UpdateLayout();

            // 2. ProcessesView Column Resize Drag (60 frames)
            Action<double> procDrag = vm.ProcessesVm.BeginColumnResize("Name")!;
            GestureMetrics procColDrag = MeasureFrames(60, i =>
            {
                double delta = (i < 30 ? i : 60 - i) * 3.0;
                procDrag(delta);
                window.UpdateLayout();
                using var frame = window.CaptureRenderedFrame();
            });
            procDrag(0);
            window.UpdateLayout();

            // 3. ProcessesView Expand/Collapse + Mid-Scroll Live Tick
            ProcessRowViewModel? expandable = vm.ProcessesVm.Rows.FirstOrDefault(r => r.IsExpandable);
            procSv.Offset = new Vector(0, Math.Min(procMaxY, 320.0));
            window.UpdateLayout();
            GestureMetrics procExpand = MeasureFrames(20, _idx =>
            {
                if (expandable is not null)
                {
                    vm.ProcessesVm.ToggleRowExpandedCommand.Execute(expandable);
                    window.UpdateLayout();
                    using var frame = window.CaptureRenderedFrame();
                }
            });

            // 4. Search Filtering WITH Selected Row Active
            vm.ProcessesVm.SelectedRow = vm.ProcessesVm.Rows.First(r => r.IsMetricRow);
            window.UpdateLayout();
            string[] queries = ["chrome", "code", "zzzz_none", ""];
            GestureMetrics procSearch = MeasureFrames(16, i =>
            {
                vm.ProcessesVm.SetSearchQuery(queries[i % queries.Length]);
                window.UpdateLayout();
                using var frame = window.CaptureRenderedFrame();
            });
            vm.ProcessesVm.SetSearchQuery(string.Empty);
            window.UpdateLayout();

            // 5. DetailsView Fast Scroll (60 frames)
            vm.NavigateToPage(NavPage.Details);
            await vm.RequestImmediateRefreshAsync();
            DispatcherPump.Flush();
            window.UpdateLayout();
            DetailsView detailsView = window.GetVisualDescendants().OfType<DetailsView>().First();
            ListBox detailsList = detailsView.FindControl<ListBox>("DetailsListBox")!;
            ScrollViewer detailsSv = detailsList.Scroll as ScrollViewer ?? detailsList.FindDescendantOfType<ScrollViewer>()!;
            double detailsMaxY = Math.Max(1.0, detailsSv.Extent.Height - detailsSv.Viewport.Height);
            GestureMetrics detailsScroll = MeasureFrames(60, i =>
            {
                double y = Math.Min(detailsMaxY, (i < 30 ? i : 60 - i) * 70.0);
                detailsSv.Offset = new Vector(0, y);
                window.UpdateLayout();
                using var frame = window.CaptureRenderedFrame();
            });
            detailsSv.Offset = default;
            window.UpdateLayout();

            // 6. DetailsView Column Resize Drag (60 frames)
            Action<double> detailsDrag = vm.DetailsVm.BeginColumnResize("Name")!;
            GestureMetrics detailsColDrag = MeasureFrames(60, i =>
            {
                double delta = (i < 30 ? i : 60 - i) * 3.0;
                detailsDrag(delta);
                window.UpdateLayout();
                using var frame = window.CaptureRenderedFrame();
            });
            detailsDrag(0);
            window.UpdateLayout();

            // 7. Continuous Window Resize Across 641 DIP Breakpoint on DetailsView (40 frames)
            GestureMetrics detailsResize = MeasureFrames(40, i =>
            {
                double t = i < 20 ? i / 20.0 : (40 - i) / 20.0;
                window.Width = 1180.0 - (560.0 * t);
                window.Height = 740.0 - (200.0 * t);
                window.UpdateLayout();
                using var frame = window.CaptureRenderedFrame();
            });

            // 8. ServicesView Fast Scroll (60 frames — tests vector/cached ServiceGear icon + classic-grid recycling)
            window.Width = 1180;
            window.Height = 740;
            vm.NavigateToPage(NavPage.Services);
            await vm.RequestImmediateRefreshAsync();
            DispatcherPump.Flush();
            window.UpdateLayout();
            ServicesView servicesView = window.GetVisualDescendants().OfType<ServicesView>().First();
            ListBox servicesList = servicesView.FindControl<ListBox>("ServicesListBox")!;
            ScrollViewer servicesSv = servicesList.Scroll as ScrollViewer ?? servicesList.FindDescendantOfType<ScrollViewer>()!;
            double servicesMaxY = Math.Max(1.0, servicesSv.Extent.Height - servicesSv.Viewport.Height);
            GestureMetrics servicesScroll = MeasureFrames(60, i =>
            {
                double y = Math.Min(servicesMaxY, (i < 30 ? i : 60 - i) * 65.0);
                servicesSv.Offset = new Vector(0, y);
                window.UpdateLayout();
                using var frame = window.CaptureRenderedFrame();
            });

            // 9. Continuous Window Resize on PerformanceView (40 frames)
            window.Width = 1180;
            window.Height = 740;
            vm.NavigateToPage(NavPage.Performance);
            await vm.RequestImmediateRefreshAsync();
            await vm.RequestImmediateRefreshAsync();
            DispatcherPump.Flush();
            window.UpdateLayout();
            GestureMetrics perfResize = MeasureFrames(40, i =>
            {
                double t = i < 20 ? i / 20.0 : (40 - i) / 20.0;
                window.Width = 1180.0 - (540.0 * t);
                window.Height = 740.0 - (220.0 * t);
                window.UpdateLayout();
                using var frame = window.CaptureRenderedFrame();
            });

            output.WriteLine($"MOTION_BENCH | ProcessesScroll(60f)   | avg={procScroll.AvgMs:F2}ms p95={procScroll.P95Ms:F2}ms max={procScroll.MaxMs:F2}ms alloc={procScroll.AllocKb:F0}KB");
            output.WriteLine($"MOTION_BENCH | ProcessesColDrag(60f)  | avg={procColDrag.AvgMs:F2}ms p95={procColDrag.P95Ms:F2}ms max={procColDrag.MaxMs:F2}ms alloc={procColDrag.AllocKb:F0}KB");
            output.WriteLine($"MOTION_BENCH | ProcessesExpand(20f)   | avg={procExpand.AvgMs:F2}ms p95={procExpand.P95Ms:F2}ms max={procExpand.MaxMs:F2}ms alloc={procExpand.AllocKb:F0}KB");
            output.WriteLine($"MOTION_BENCH | ProcessesSearch(16f)   | avg={procSearch.AvgMs:F2}ms p95={procSearch.P95Ms:F2}ms max={procSearch.MaxMs:F2}ms alloc={procSearch.AllocKb:F0}KB");
            output.WriteLine($"MOTION_BENCH | DetailsScroll(60f)     | avg={detailsScroll.AvgMs:F2}ms p95={detailsScroll.P95Ms:F2}ms max={detailsScroll.MaxMs:F2}ms alloc={detailsScroll.AllocKb:F0}KB");
            output.WriteLine($"MOTION_BENCH | DetailsColDrag(60f)    | avg={detailsColDrag.AvgMs:F2}ms p95={detailsColDrag.P95Ms:F2}ms max={detailsColDrag.MaxMs:F2}ms alloc={detailsColDrag.AllocKb:F0}KB");
            output.WriteLine($"MOTION_BENCH | DetailsWinResize(40f)  | avg={detailsResize.AvgMs:F2}ms p95={detailsResize.P95Ms:F2}ms max={detailsResize.MaxMs:F2}ms alloc={detailsResize.AllocKb:F0}KB");
            output.WriteLine($"MOTION_BENCH | ServicesScroll(60f)    | avg={servicesScroll.AvgMs:F2}ms p95={servicesScroll.P95Ms:F2}ms max={servicesScroll.MaxMs:F2}ms alloc={servicesScroll.AllocKb:F0}KB");
            output.WriteLine($"MOTION_BENCH | PerfWinResize(40f)     | avg={perfResize.AvgMs:F2}ms p95={perfResize.P95Ms:F2}ms max={perfResize.MaxMs:F2}ms alloc={perfResize.AllocKb:F0}KB");

            // Generous CI-safe wall-time guards + hardware-independent allocation regression guards
            // (baseline before in-place virtualization: ProcessesScroll=225MB, DetailsScroll=305MB,
            // ServicesScroll=115MB, ProcessesExpand=51MB, ProcessesSearch=250MB).
            Assert.True(procScroll.AvgMs < 150.0, $"ProcessesScroll avg too slow: {procScroll.AvgMs:F2}ms");
            Assert.True(detailsScroll.AvgMs < 150.0, $"DetailsScroll avg too slow: {detailsScroll.AvgMs:F2}ms");
            Assert.True(procScroll.AllocKb < 60_000.0, $"ProcessesScroll allocation regression: {procScroll.AllocKb:F0}KB");
            Assert.True(detailsScroll.AllocKb < 60_000.0, $"DetailsScroll allocation regression: {detailsScroll.AllocKb:F0}KB");
            Assert.True(servicesScroll.AllocKb < 40_000.0, $"ServicesScroll allocation regression: {servicesScroll.AllocKb:F0}KB");
            Assert.True(procExpand.AllocKb < 20_000.0, $"ProcessesExpand allocation regression: {procExpand.AllocKb:F0}KB");
            Assert.True(procSearch.AllocKb < 80_000.0, $"ProcessesSearch allocation regression: {procSearch.AllocKb:F0}KB");
        }
        finally
        {
            window.Close();
            vm.Dispose();
            DispatcherPump.Flush();
        }
    }
}
