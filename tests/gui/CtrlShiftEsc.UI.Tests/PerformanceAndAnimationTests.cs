using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Reflection;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using CtrlShiftEsc.Managed;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Controls;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Services;
using CtrlShiftEsc.UI.ViewModels;
using CtrlShiftEsc.UI.Views;
using CtrlShiftEsc.UI.Views.Controls;
using SkiaSharp;
using Xunit;

namespace CtrlShiftEsc.UI.Tests;

[Trait("Category", "Unit")]
public sealed class PerformanceAndAnimationTests
{
    private sealed class Box(int id)
    {
        public int Id { get; } = id;
        public override string ToString() => $"Box({Id})";
    }

    [Fact]
    public void CollectionReconciler_UsesLisMinimalMoves_SingleItemMovedToEndEmitsOneMove()
    {
        var items = Enumerable.Range(0, 300).Select(i => new Box(i)).ToList();
        var target = new ObservableCollection<Box>(items);

        // Move item 0 to the very end: naive reconciliation emits 299 Move events; LIS emits 1.
        var desired = items.Skip(1).Append(items[0]).ToList();

        int moveCount = 0;
        int otherCount = 0;
        target.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Move) moveCount++;
            else otherCount++;
        };

        CollectionReconciler.Reconcile(target, desired);

        Assert.Equal(1, moveCount);
        Assert.Equal(0, otherCount);
        Assert.Equal(desired.Count, target.Count);
        for (int i = 0; i < desired.Count; i++)
        {
            Assert.Same(desired[i], target[i]);
        }
    }

    [Fact]
    public void CollectionReconciler_PreservesPinnedItemAcrossRandomPermutationsInsertsAndDeletes()
    {
        var rng = new Random(20261226);
        var pool = Enumerable.Range(0, 120).Select(i => new Box(i)).ToList();
        var pinned = pool[42];
        var target = new ObservableCollection<Box>(pool.Take(80));

        for (int iter = 0; iter < 50; iter++)
        {
            var desired = pool
                .Where(b => ReferenceEquals(b, pinned) || rng.NextDouble() < 0.72)
                .OrderBy(_ => rng.Next())
                .ToList();

            bool pinnedRemovedOrMovedDirectly = false;
            NotifyCollectionChangedEventHandler handler = (_, e) =>
            {
                if (e.Action == NotifyCollectionChangedAction.Remove &&
                    e.OldItems is not null &&
                    e.OldItems.Cast<Box>().Any(b => ReferenceEquals(b, pinned)))
                {
                    pinnedRemovedOrMovedDirectly = true;
                }

                if (e.Action == NotifyCollectionChangedAction.Move &&
                    e.OldItems is not null &&
                    e.OldItems.Cast<Box>().Any(b => ReferenceEquals(b, pinned)))
                {
                    pinnedRemovedOrMovedDirectly = true;
                }
            };

            target.CollectionChanged += handler;
            CollectionReconciler.Reconcile(target, desired, preserveItem: pinned);
            target.CollectionChanged -= handler;

            Assert.False(pinnedRemovedOrMovedDirectly, $"Pinned item was directly moved or removed on iteration {iter}.");
            Assert.Equal(desired.Count, target.Count);
            for (int i = 0; i < desired.Count; i++)
            {
                Assert.Same(desired[i], target[i]);
            }
        }
    }

    [Fact]
    public void SkiaChartPrimitives_SnapCenter_AlignsGlobalMatrixPhysicalPixelCenters()
    {
        float[] scales = [1.0f, 1.25f, 1.5f, 1.75f, 2.0f];
        float[] translations = [0.0f, 0.3f, 17.4f, 103.75f, 240.1f];
        float[] coords = [0.0f, 1.0f, 12.4f, 59.9f, 217.3f];

        foreach (float scale in scales)
        {
            float invScale = 1f / scale;
            foreach (float trans in translations)
            {
                foreach (float local in coords)
                {
                    float snapped = SkiaChartPrimitives.SnapCenter(local, scale, invScale, trans);
                    float deviceCoord = (snapped * scale) + trans;
                    float frac = deviceCoord - MathF.Floor(deviceCoord);
                    Assert.InRange(MathF.Abs(frac - 0.5f), 0f, 1e-3f);
                }
            }
        }

        Assert.NotNull(SkiaChartPrimitives.LatinTypeface);
        Assert.NotNull(SkiaChartPrimitives.CjkTypeface);
    }

    [Fact]
    public void SkiaChartPrimitives_BuildSeriesPaths_ClosesLeadingEdgeWhenNoPriorReadingsExist()
    {
        const int capacity = 61; // 60 intervals
        const float left = 0f;
        const float top = 0f;
        const float width = 600f; // 10px per sample interval
        const float height = 100f;
        const float bottom = 100f;

        using var linePath = new SKPath();
        using var fillPath = new SKPath();

        // 1. Partial startup history (10 samples at 40% -> slots 51..60):
        //    Leading edge MUST anchor at (slot 50 = x 500, bottom = y 100) and ramp up to (slot 51 = x 510, y 60).
        float[] partial = Enumerable.Repeat(40f, 10).ToArray();
        Assert.True(SkiaChartPrimitives.BuildSeriesPaths(
            partial, capacity, left, top, width, height, bottom, 100f, linePath, fillPath, buildFill: true));

        SKPoint[] linePts = linePath.Points;
        Assert.Equal(11, linePts.Length); // 1 baseline anchor + 10 samples
        Assert.Equal(500f, linePts[0].X, precision: 2);
        Assert.Equal(bottom, linePts[0].Y, precision: 2);
        Assert.Equal(510f, linePts[1].X, precision: 2);
        Assert.Equal(60f, linePts[1].Y, precision: 2);
        Assert.Equal(600f, linePts[^1].X, precision: 2);
        Assert.Equal(60f, linePts[^1].Y, precision: 2);

        Assert.Equal(500f, fillPath.Bounds.Left, precision: 2);
        Assert.Equal(600f, fillPath.Bounds.Right, precision: 2);
        Assert.Equal(60f, fillPath.Bounds.Top, precision: 2);
        Assert.Equal(bottom, fillPath.Bounds.Bottom, precision: 2);

        static void AssertPointNear(float expectedX, float expectedY, SKPoint actual)
        {
            Assert.Equal(expectedX, actual.X, precision: 2);
            Assert.Equal(expectedY, actual.Y, precision: 2);
        }

        // 2. Single sample at startup (slot 60, value 50%):
        //    Must emit a closed 1-slot triangle from (slot 59 = x 590, bottom) to (x 600, y 50).
        Assert.True(SkiaChartPrimitives.BuildSeriesPaths(
            [50f], capacity, left, top, width, height, bottom, 100f, linePath, fillPath, buildFill: true));
        Assert.Equal(2, linePath.Points.Length);
        AssertPointNear(590f, bottom, linePath.Points[0]);
        AssertPointNear(600f, 50f, linePath.Points[1]);
        Assert.Equal(590f, fillPath.Bounds.Left, precision: 2);
        Assert.Equal(600f, fillPath.Bounds.Right, precision: 2);

        // 3. Full 60s history (61 samples -> slots 0..60):
        //    Must start directly at (x = 0, y = 60) with NO spurious drop to baseline.
        float[] full = Enumerable.Repeat(40f, capacity).ToArray();
        Assert.True(SkiaChartPrimitives.BuildSeriesPaths(
            full, capacity, left, top, width, height, bottom, 100f, linePath, fillPath, buildFill: true));
        Assert.Equal(capacity, linePath.Points.Length);
        AssertPointNear(0f, 60f, linePath.Points[0]);

        // 4. Zero-valued leading sample (slot 58 = 0%, slot 59 = 50%, slot 60 = 50%):
        //    Already on baseline at slot 58 -> no extra segment back to slot 57.
        Assert.True(SkiaChartPrimitives.BuildSeriesPaths(
            [0f, 50f, 50f], capacity, left, top, width, height, bottom, 100f, linePath, fillPath, buildFill: true));
        Assert.Equal(3, linePath.Points.Length);
        AssertPointNear(580f, bottom, linePath.Points[0]);
        AssertPointNear(590f, 50f, linePath.Points[1]);

        // 5. Mid-series NaN pause gap:
        //    Segment 1 closes at its leading edge; segment 2 after NaN starts directly at its real reading (no fake 0% drop).
        Assert.True(SkiaChartPrimitives.BuildSeriesPaths(
            [30f, 35f, float.NaN, 40f, 45f], capacity, left, top, width, height, bottom, 100f, linePath, fillPath, buildFill: true));
        SKPoint[] gapPts = linePath.Points;
        // Segment 1: anchor(slot 55, 100) + (56, 70) + (57, 65) = 3 points; Segment 2: (59, 60) + (60, 55) = 2 points.
        Assert.Equal(5, gapPts.Length);
        AssertPointNear(550f, bottom, gapPts[0]);
        AssertPointNear(560f, 70f, gapPts[1]);
        AssertPointNear(570f, 65f, gapPts[2]);
        AssertPointNear(590f, 60f, gapPts[3]);
        AssertPointNear(600f, 55f, gapPts[4]);
    }

    [Fact]
    public async Task DetailsViewModel_ShowUacColumn_OnlyOnWindows_AndPrunesExitedProcessCache()
    {
        using var tmp = new TempTestDirectory("details-cache-uac");
        using var history = tmp.CreateAppHistoryStore();
        SettingsService settings = tmp.CreateSettingsService();
        using var fixture = FixtureLocator.CreateSyntheticFixtureClient();
        SystemSnapshot baseSnap = await fixture.SampleAsync(SamplingMask.All, TestContext.Current.CancellationToken);

        PlatformCapabilities winCaps = baseSnap.Capabilities with { Platform = PlatformId.Windows };
        using var winClient = new SteppingSnapshotClient(winCaps, (_, _) => baseSnap with
        {
            Capabilities = winCaps,
            Host = baseSnap.Host with { Platform = PlatformId.Windows },
        });
        using var winVm = new MainWindowViewModel(winClient, settings, history, NavPage.Details);
        Assert.True(winVm.DetailsVm.ShowUacColumn);

        PlatformCapabilities macCaps = baseSnap.Capabilities with { Platform = PlatformId.MacOs };
        using var macClient = new SteppingSnapshotClient(macCaps, (_, _) => baseSnap with
        {
            Capabilities = macCaps,
            Host = baseSnap.Host with { Platform = PlatformId.MacOs },
        });
        using var macVm = new MainWindowViewModel(macClient, settings, history, NavPage.Details);
        Assert.False(macVm.DetailsVm.ShowUacColumn);

        // Push 200 ephemeral PIDs then drop back to 2 processes: _cache must prune exited PIDs cleanly.
        ProcessInfo proto = baseSnap.Processes[0];
        var manyProcs = Enumerable.Range(1000, 200)
            .Select(pid => proto with { Pid = (uint)pid, StartTimeNs = (ulong)pid * 1000UL, Name = $"tmp-{pid}", DisplayName = $"Tmp {pid}" })
            .ToArray();
        macVm.DetailsVm.UpdateSnapshot(baseSnap with { Processes = manyProcs });
        Assert.Equal(200, macVm.DetailsVm.Rows.Count);

        var twoProcs = new[]
        {
            proto with { Pid = 10, StartTimeNs = 10_000UL, Name = "init", DisplayName = "Init" },
            proto with { Pid = 20, StartTimeNs = 20_000UL, Name = "app", DisplayName = "App" },
        };
        macVm.DetailsVm.UpdateSnapshot(baseSnap with { Processes = twoProcs });

        FieldInfo? cacheField = typeof(DetailsViewModel).GetField("_cache", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(cacheField);
        var cacheDict = Assert.IsAssignableFrom<IDictionary>(cacheField!.GetValue(macVm.DetailsVm));
        Assert.Equal(2, cacheDict.Count);
    }

    [Fact]
    public async Task PerformanceViewModel_ActiveTabGating_KeepsRingBuffersLiveButDefersChartInvalidation()
    {
        using var tmp = new TempTestDirectory("perf-gating");
        using var history = tmp.CreateAppHistoryStore();
        SettingsService settings = tmp.CreateSettingsService();
        using var fixture = FixtureLocator.CreateSyntheticFixtureClient();
        using var mainVm = new MainWindowViewModel(fixture, settings, history, NavPage.Processes);

        // Started on Processes -> PerformanceVm must be inactive!
        Assert.False(mainVm.PerformanceVm.IsPageActive);

        int chartsUpdatedEvents = 0;
        mainVm.PerformanceVm.ChartsUpdated += (_, _) => chartsUpdatedEvents++;

        SystemSnapshot snap = await fixture.SampleAsync(SamplingMask.All, TestContext.Current.CancellationToken);
        mainVm.PerformanceVm.UpdateSnapshot(snap);
        mainVm.PerformanceVm.UpdateSnapshot(snap);

        // Ring buffers stayed live, while zero ChartsUpdated repaints fired on the hidden tab.
        Assert.True(mainVm.PerformanceVm.CpuOverallSeries.Count >= 2);
        Assert.Equal(0, chartsUpdatedEvents);

        // Switching to Performance activates PerformanceVm and flushes tiles + ChartsUpdated synchronously.
        mainVm.NavigateToPage(NavPage.Performance);
        Assert.True(mainVm.PerformanceVm.IsPageActive);
        Assert.NotEmpty(mainVm.PerformanceVm.Tiles);
        Assert.True(chartsUpdatedEvents >= 1);
    }

    [AvaloniaFact]
    public async Task HeadlessMotionPolicy_NavRailPill_TokensAndChevrons_WorkDeterministically()
    {
        using var tmp = new TempTestDirectory("motion-nav-tokens");
        using var history = tmp.CreateAppHistoryStore();
        SettingsService settings = tmp.CreateSettingsService();
        using var fixture = FixtureLocator.CreateSyntheticFixtureClient();

        var app = Assert.IsType<App>(Application.Current);
        MainWindow window = app.InitializeForHeadless(fixture, settings, history);
        MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(window.DataContext);

        // Headless mode disables motion so layout/pill/drawer state snaps synchronously.
        Assert.False(MotionPolicy.IsEnabled);
        Assert.DoesNotContain("motion-enabled", window.Classes);

        // Cross-platform icon resources & SemiBold section weight must exist in BOTH Light and Dark ThemeDictionaries.
        Assert.True(app.TryGetResource("CseAppIconImage", ThemeVariant.Light, out object? appIcon));
        Assert.IsAssignableFrom<IImage>(appIcon);

        Assert.True(app.TryGetResource("CseDefaultExeIcon", ThemeVariant.Light, out object? lightExe));
        Assert.True(app.TryGetResource("CseDefaultExeIcon", ThemeVariant.Dark, out object? darkExe));
        Assert.IsAssignableFrom<IImage>(lightExe);
        Assert.IsAssignableFrom<IImage>(darkExe);
        Assert.NotSame(lightExe, darkExe);

        Assert.True(app.TryGetResource("CseServiceGearIcon", ThemeVariant.Light, out object? lightGear));
        Assert.True(app.TryGetResource("CseServiceGearIcon", ThemeVariant.Dark, out object? darkGear));
        Assert.IsAssignableFrom<IImage>(lightGear);
        Assert.IsAssignableFrom<IImage>(darkGear);
        Assert.NotSame(lightGear, darkGear);

        // Pre-rasterized non-Windows stock icons MUST keep 96 DPI (PixelSize == Size) and render
        // their full uncropped bounds inside <Image Stretch="Uniform"/> (never cropped to top-left 1/4).
        if (!OperatingSystem.IsWindows())
        {
            Bitmap exeBmp = Assert.IsAssignableFrom<Bitmap>(lightExe);
            Assert.Equal(96.0, exeBmp.Dpi.X, precision: 1);
            Assert.Equal(96.0, exeBmp.Dpi.Y, precision: 1);
            Assert.Equal(exeBmp.PixelSize.Width, exeBmp.Size.Width, precision: 1);
            Assert.Equal(exeBmp.PixelSize.Height, exeBmp.Size.Height, precision: 1);

            Bitmap gearBmp = Assert.IsAssignableFrom<Bitmap>(lightGear);
            Assert.Equal(96.0, gearBmp.Dpi.X, precision: 1);
            Assert.Equal(96.0, gearBmp.Dpi.Y, precision: 1);

            // Render CseDefaultExeIcon through an <Image Width="32" Height="32" Stretch="Uniform"/>
            // and verify the blue inner tile sits centered (NOT pushed into the bottom-right corner).
            using SKBitmap exeRendered = RenderImageControlToSkBitmap(exeBmp, 32, 32);
            SKColor centerPx = exeRendered.GetPixel(16, 17);
            SKColor rightEdgePx = exeRendered.GetPixel(28, 22);
            Assert.True(centerPx.Blue > centerPx.Red + 80, $"Expected centered blue accent tile in CseDefaultExeIcon, got {centerPx}");
            Assert.True(rightEdgePx.Red > 180 && rightEdgePx.Green > 180 && rightEdgePx.Blue > 180,
                $"Expected light window interior near right edge of CseDefaultExeIcon (uncropped), got {rightEdgePx}");

            // Render CseServiceGearIcon through <Image Width="32" Height="32" Stretch="Uniform"/>
            // and verify BOTH the top-left blue gear and bottom-right gray gear are present.
            using SKBitmap gearRendered = RenderImageControlToSkBitmap(gearBmp, 32, 32);
            bool hasBlueTopLeft = false;
            bool hasGrayBottomRight = false;
            for (int y = 4; y < 18; y++)
            {
                for (int x = 4; x < 18; x++)
                {
                    SKColor p = gearRendered.GetPixel(x, y);
                    if (p.Alpha > 200 && p.Blue > p.Red + 30)
                    {
                        hasBlueTopLeft = true;
                    }
                }
            }

            for (int y = 18; y < 30; y++)
            {
                for (int x = 18; x < 30; x++)
                {
                    SKColor p = gearRendered.GetPixel(x, y);
                    if (p.Alpha > 200 && Math.Abs(p.Red - p.Blue) < 35 && p.Red > 70 && p.Red < 235)
                    {
                        hasGrayBottomRight = true;
                    }
                }
            }

            Assert.True(hasBlueTopLeft, "Expected top-left blue gear in rendered CseServiceGearIcon.");
            Assert.True(hasGrayBottomRight, "Expected bottom-right gray gear in rendered CseServiceGearIcon (uncropped).");
        }

        Assert.True(app.TryGetResource("CseSectionFontWeight", ThemeVariant.Light, out object? weight));
        Assert.Equal(FontWeight.SemiBold, Assert.IsType<FontWeight>(weight));

        window.Width = 1180;
        window.Height = 740;
        window.Show();
        await DispatcherPump.WaitUntilAsync(() => vm.ProcessesVm.Rows.Count > 0, TimeSpan.FromSeconds(5));
        window.CaptureRenderedFrame();
        DispatcherPump.Flush();

        // Verify NavRailView connected pill moves from Processes -> Performance -> Settings cleanly.
        NavRailView? rail = window.FindControl<NavRailView>("PersistentNavRail");
        Assert.NotNull(rail);
        Border? pill = rail!.FindControl<Border>("ActiveIndicatorPill");
        Assert.NotNull(pill);
        Assert.True(pill!.IsVisible);

        double procY = ((TransformGroup)pill.RenderTransform!).Children.OfType<TranslateTransform>().First().Y;

        vm.NavigateToPage(NavPage.Performance);
        window.CaptureRenderedFrame();
        DispatcherPump.Flush();
        double perfY = ((TransformGroup)pill.RenderTransform!).Children.OfType<TranslateTransform>().First().Y;
        Assert.True(perfY > procY, $"Expected Performance pill Y ({perfY}) > Processes pill Y ({procY}).");

        vm.NavigateToPage(NavPage.Settings);
        window.CaptureRenderedFrame();
        DispatcherPump.Flush();
        double settingsY = ((TransformGroup)pill.RenderTransform!).Children.OfType<TranslateTransform>().First().Y;
        Assert.True(settingsY > perfY + 100.0, $"Expected footer Settings pill Y ({settingsY}) well below Performance pill Y ({perfY}).");

        // Verify Settings single-chevron rotation class toggles cleanly.
        List<PathIcon> expanderChevrons = window.GetVisualDescendants()
            .OfType<PathIcon>()
            .Where(p => p.Classes.Contains("expander-chevron"))
            .ToList();
        Assert.Equal(2, expanderChevrons.Count);
        Assert.All(expanderChevrons, c => Assert.Contains("expanded", c.Classes));

        vm.SettingsVm.ToggleWindowManagementCommand.Execute(null);
        DispatcherPump.Flush();
        Assert.Contains(expanderChevrons, c => !c.Classes.Contains("expanded"));

        // Verify responsive OverlayDrawerHost toggles synchronously under headless MotionPolicy (<=640 DIP).
        window.Width = 600;
        window.CaptureRenderedFrame();
        DispatcherPump.Flush();
        Panel? overlayHost = window.FindControl<Panel>("OverlayDrawerHost");
        Assert.NotNull(overlayHost);
        Assert.False(overlayHost!.IsVisible);

        vm.ToggleNavPaneCommand.Execute(null);
        DispatcherPump.Flush();
        Assert.True(vm.IsOverlayDrawerOpen);
        Assert.True(overlayHost.IsVisible);

        vm.ToggleNavPaneCommand.Execute(null);
        DispatcherPump.Flush();
        Assert.False(vm.IsOverlayDrawerOpen);
        Assert.False(overlayHost.IsVisible);

        window.Close();
        vm.Dispose();
    }

    [AvaloniaFact]
    public async Task InteractionStability_FrameAnimator_ColumnResize_AndDeterministicSorting_HaveZeroJitter()
    {
        // 1. FrameAnimator commits Frame-0 start state synchronously when motion is enabled (zero 1-frame flash)
        //    and snaps synchronously to 1.0 when MotionPolicy.ForceDisabled is true.
        bool prevForceDisabled = MotionPolicy.ForceDisabled;
        bool? prevOverrideEnabled = MotionPolicy.OverrideEnabled;
        var hostWindow = new Window { Width = 240, Height = 160 };
        var box = new Border { Width = 40, Height = 40 };
        hostWindow.Content = box;
        hostWindow.Show();
        DispatcherPump.Flush();

        try
        {
            using var animator = new FrameAnimator();
            var observed = new List<double>();
            bool completed = false;

            MotionPolicy.ForceDisabled = false;
            MotionPolicy.OverrideEnabled = true;
            animator.Run(
                box,
                TimeSpan.FromMilliseconds(180),
                MotionPolicy.DecelerateEasing,
                p => observed.Add(p),
                () => completed = true);

            // Frame-0 value MUST be committed synchronously (0.0) before any compositor tick.
            Assert.NotEmpty(observed);
            Assert.Equal(0.0, observed[0], precision: 6);
            Assert.True(animator.IsRunning);
            Assert.False(completed);

            animator.Cancel();
            Assert.False(animator.IsRunning);

            // When reduced-motion / headless ForceDisabled is on, snaps directly to 1.0.
            observed.Clear();
            MotionPolicy.ForceDisabled = true;
            animator.Run(
                box,
                TimeSpan.FromMilliseconds(180),
                MotionPolicy.DecelerateEasing,
                p => observed.Add(p),
                () => completed = true);
            Assert.Equal([1.0], observed);
            Assert.True(completed);
            Assert.False(animator.IsRunning);
        }
        finally
        {
            MotionPolicy.OverrideEnabled = prevOverrideEnabled;
            MotionPolicy.ForceDisabled = prevForceDisabled;
            hostWindow.Close();
            DispatcherPump.Flush();
        }

        // 2. Stationary total-delta column resizing stays 1:1 with cursor even across clamp limits (no feedback oscillation).
        using var tmp = new TempTestDirectory("jitter-fixes");
        using var history = tmp.CreateAppHistoryStore();
        SettingsService settings = tmp.CreateSettingsService();
        using var fixture = FixtureLocator.CreateSyntheticFixtureClient();
        SystemSnapshot baseSnap = await fixture.SampleAsync(SamplingMask.All, TestContext.Current.CancellationToken);

        using var vm = new MainWindowViewModel(fixture, settings, history, NavPage.Processes);
        Action<double>? resizeCpu = vm.ProcessesVm.BeginColumnResize("Cpu");
        Assert.NotNull(resizeCpu);
        double initialCpuW = vm.ProcessesVm.CpuColWidth;
        resizeCpu!(-500); // hit MinColumnWidth clamp (56)
        Assert.Equal(56.0, vm.ProcessesVm.CpuColWidth);
        resizeCpu!(+25);  // drag back to +25 from start -> exact initial + 25 (zero cumulative clamp drift!)
        Assert.Equal(initialCpuW + 25.0, vm.ProcessesVm.CpuColWidth);

        Action<double>? resizeSvcStatus = vm.ServicesVm.BeginColumnResize("Status");
        Assert.NotNull(resizeSvcStatus);
        double origStatusW = vm.ServicesVm.StatusColWidth;
        double origGroupW = vm.ServicesVm.GroupColWidth;
        resizeSvcStatus!(+15);
        Assert.Equal(origStatusW + 15.0, vm.ServicesVm.StatusColWidth);
        Assert.Equal(origGroupW - 15.0, vm.ServicesVm.GroupColWidth);
        resizeSvcStatus!(0); // returning cursor to drag origin restores exact starting widths
        Assert.Equal(origStatusW, vm.ServicesVm.StatusColWidth);
        Assert.Equal(origGroupW, vm.ServicesVm.GroupColWidth);

        // 3. Deterministic PID/RowKey tie-breaker prevents equal-name/equal-metric processes from randomly swapping on ticks.
        ProcessInfo proto = baseSnap.Processes[0];
        ProcessInfo[] duplicateProcs = Enumerable.Range(0, 12)
            .Select(i => proto with
            {
                Pid = (uint)(4000 + i),
                StartTimeNs = 9000UL + (ulong)i,
                Name = "worker_host",
                DisplayName = "Worker Host",
                GroupKey = $"solo-{i}",
                Tier = ProcessTier.Background,
                CpuPct = MetricValue<double>.Available(0.0),
                MemoryWorkingBytes = MetricValue<ulong>.Available(16UL * 1024 * 1024),
            })
            .ToArray();

        SystemSnapshot dupSnap = baseSnap with { Processes = duplicateProcs };
        vm.ProcessesVm.GroupByType = false;
        vm.ProcessesVm.UpdateSnapshot(dupSnap);

        int collectionEvents = 0;
        vm.ProcessesVm.Rows.CollectionChanged += (_, _) => collectionEvents++;

        // Feed reversed and permuted input orders with identical metrics: deterministic tie-breaker must emit ZERO moves!
        vm.ProcessesVm.UpdateSnapshot(baseSnap with { Processes = duplicateProcs.Reverse().ToArray() });
        vm.ProcessesVm.UpdateSnapshot(baseSnap with { Processes = duplicateProcs.OrderBy(p => p.Pid % 5).ToArray() });
        Assert.Equal(0, collectionEvents);
    }

    [AvaloniaFact]
    public async Task AvaloniaFluent2_UnwantedBuiltInTransitions_AndOverAnimations_AreSuppressed()
    {
        using var tmp = new TempTestDirectory("no-unwanted-anim");
        using var history = tmp.CreateAppHistoryStore();
        SettingsService settings = tmp.CreateSettingsService();
        using var fixture = FixtureLocator.CreateSyntheticFixtureClient();

        var app = Assert.IsType<App>(Application.Current);

        // 1. All overridden Fluent2Theme duration resources resolve to TimeSpan.Zero.
        foreach (string key in new[]
        {
            "ControlFasterAnimationDuration",
            "ControlFastAnimationDuration",
            "ControlNormalAnimationDuration",
            "ToolTipOpacityTransitionDuration",
            "ComboBoxItemScaleAnimationDuration",
        })
        {
            Assert.True(app.TryFindResource(key, ThemeVariant.Light, out object? raw), $"Missing duration override '{key}'.");
            Assert.Equal(TimeSpan.Zero, Assert.IsType<TimeSpan>(raw));
        }

        // 2. Standalone ToolTip must have NO Fluent2Theme opacity fade transition.
        var tipHost = new Window { Width = 240, Height = 120 };
        var tip = new ToolTip { Content = "Instant Win11 ToolTip" };
        tipHost.Content = tip;
        tipHost.Show();
        try
        {
            DispatcherPump.Flush();
            Assert.True(tip.Transitions is null or { Count: 0 }, "ToolTip must not inherit Fluent2Theme opacity fade transition.");
        }
        finally
        {
            tipHost.Close();
            DispatcherPump.Flush();
        }

        // 3. Audit EVERY visual descendant across ALL 8 pages + RunNewTaskDialog under BOTH motion-off and motion-on!
        MainWindow window = app.InitializeForHeadless(fixture, settings, history);
        MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
        window.Width = 1180;
        window.Height = 740;
        window.Show();

        bool prevForceDisabled = MotionPolicy.ForceDisabled;
        bool? prevOverrideEnabled = MotionPolicy.OverrideEnabled;
        try
        {
            await DispatcherPump.WaitUntilAsync(() => vm.ProcessesVm.Rows.Count > 0, TimeSpan.FromSeconds(5));
            window.CaptureRenderedFrame();
            DispatcherPump.Flush();

            // 3a. With motion-enabled OFF: ZERO non-zero-duration Transitions may exist anywhere in MainWindow!
            foreach (NavPage page in Enum.GetValues<NavPage>())
            {
                vm.NavigateToPage(page);
                window.UpdateLayout();
                DispatcherPump.Flush();

                List<string> offenders = CollectActiveTransitions(window, allowAuthenticChrome: false);
                Assert.True(offenders.Count == 0,
                    $"Unexpected active transitions on {page} with motion disabled:\n" + string.Join("\n", offenders));
            }

            // 3b. With motion-enabled ON: ONLY authentic Win11 Task Manager chrome targets may animate;
            //     Button presenters (col-header, command-btn, nav-item, etc.), tree chevrons, SearchBox,
            //     and ScrollViewer separators must stay strictly transition-free, AND page/perf switches
            //     must snap immediately with Opacity == 1.0 and zero vertical slide offset.
            MotionPolicy.ForceDisabled = false;
            MotionPolicy.OverrideEnabled = true;
            MotionPolicy.ApplyMotionClass(window);
            Assert.Contains("motion-enabled", window.Classes);

            foreach (NavPage page in Enum.GetValues<NavPage>())
            {
                vm.NavigateToPage(page);
                window.UpdateLayout();
                DispatcherPump.Flush();

                List<string> offenders = CollectActiveTransitions(window, allowAuthenticChrome: true);
                Assert.True(offenders.Count == 0,
                    $"Unexpected non-Win11 transitions on {page} with motion enabled:\n" + string.Join("\n", offenders));
            }

            // Verify switching pages & Performance tiles never triggers slide-up or opacity fade.
            vm.NavigateToPage(NavPage.Performance);
            DispatcherPump.Flush();
            PerformanceView perfView = window.GetVisualDescendants().OfType<PerformanceView>().First();
            Assert.Equal(1.0, perfView.Opacity);
            Assert.Null(perfView.RenderTransform);

            vm.PerformanceVm.SelectTileByKind(PerformanceSubsystemKind.Memory);
            DispatcherPump.Flush();
            Border detailHost = perfView.FindControl<Border>("DetailViewportHost")!;
            Assert.Equal(1.0, detailHost.Opacity);
            Assert.Null(detailHost.RenderTransform);

            // 3c. RunNewTaskDialog buttons, editable ComboBox, and CheckBox must have ZERO active transitions.
            var dlg = new CtrlShiftEsc.UI.Views.Dialogs.RunNewTaskDialog();
            dlg.Show();
            try
            {
                dlg.UpdateLayout();
                DispatcherPump.Flush();
                List<string> dlgOffenders = CollectActiveTransitions(dlg, allowAuthenticChrome: false);
                Assert.True(dlgOffenders.Count == 0,
                    "Unexpected transitions inside RunNewTaskDialog:\n" + string.Join("\n", dlgOffenders));
            }
            finally
            {
                dlg.Close();
            }
        }
        finally
        {
            MotionPolicy.OverrideEnabled = prevOverrideEnabled;
            MotionPolicy.ForceDisabled = prevForceDisabled;
            window.Close();
            vm.Dispose();
            DispatcherPump.Flush();
        }
    }

    private static List<string> CollectActiveTransitions(Visual root, bool allowAuthenticChrome)
    {
        var offenders = new List<string>();
        foreach (Visual visual in root.GetVisualDescendants())
        {
            if (visual is not Animatable anim || anim.Transitions is not { Count: > 0 } transitions)
            {
                continue;
            }

            var active = transitions
                .OfType<TransitionBase>()
                .Where(t => t.Duration > TimeSpan.Zero)
                .ToList();
            if (active.Count == 0)
            {
                continue;
            }

            if (allowAuthenticChrome && IsAllowedWin11ChromeMotionTarget(visual))
            {
                continue;
            }

            string classes = visual is StyledElement se ? string.Join(".", se.Classes) : string.Empty;
            string name = visual is StyledElement se2 ? se2.Name ?? string.Empty : string.Empty;
            string desc = string.Join(", ", active.Select(t => $"{t.GetType().Name}({t.Property?.Name},{t.Duration.TotalMilliseconds:F0}ms)"));
            offenders.Add($"{visual.GetType().Name}#{name}.{classes} -> [{desc}]");
        }

        return offenders;
    }

    private static bool IsAllowedWin11ChromeMotionTarget(Visual visual)
    {
        if (visual is Border b && b.Classes.Contains("nav-rail-persistent"))
        {
            return true;
        }

        if (visual is PathIcon p && p.Classes.Contains("expander-chevron"))
        {
            return true;
        }

        if (visual is RepeatButton rb && rb.Name is "PART_LineUpButton" or "PART_LineDownButton")
        {
            return true;
        }

        if (visual is Border thumbPill && thumbPill.Name == "PART_ThumbPill")
        {
            return true;
        }

        return false;
    }

    [Fact]
    public void BulkObservableCollection_AndReconciler_UseSingleResetForBulkFillAndLargeUnpinnedResort()
    {
        var target = new BulkObservableCollection<Box>();
        var events = new List<NotifyCollectionChangedAction>();
        target.CollectionChanged += (_, e) => events.Add(e.Action);

        // 1. Initial bulk fill emits ONE Reset instead of 200 Add notifications
        var initial = Enumerable.Range(0, 200).Select(i => new Box(i)).ToList();
        CollectionReconciler.Reconcile(target, initial);
        Assert.Single(events);
        Assert.Equal(NotifyCollectionChangedAction.Reset, events[0]);
        Assert.Equal(200, target.Count);

        // 2. Complete reversal without pinned selection (>65% churn) emits ONE Reset
        events.Clear();
        var reversed = initial.AsEnumerable().Reverse().ToList();
        CollectionReconciler.Reconcile(target, reversed, preserveItem: null);
        Assert.Single(events);
        Assert.Equal(NotifyCollectionChangedAction.Reset, events[0]);
        Assert.Same(reversed[0], target[0]);
        Assert.Same(reversed[^1], target[^1]);

        // 3. Reversal WITH pinned item keeps LIS incremental moves so selection/scroll anchor stays intact
        events.Clear();
        CollectionReconciler.Reconcile(target, initial, preserveItem: initial[42]);
        Assert.DoesNotContain(NotifyCollectionChangedAction.Reset, events);
        Assert.Equal(initial.Count, target.Count);
        Assert.Same(initial[42], target[42]);
    }

    [Fact]
    public void RingSeries_ContentVersion_AndCachedMaxValue_HandleIdleLinesAndPeakEviction()
    {
        var series = new RingSeries(capacity: 5);
        ulong initialVer = series.ContentVersion;

        // Fill with 5 zeros: ContentVersion advances while ring fills
        for (int i = 0; i < 5; i++)
        {
            series.Push(0f);
        }

        ulong filledZeroVer = series.ContentVersion;
        Assert.True(filledZeroVer > initialVer);
        Assert.Equal(0f, series.MaxValue());

        // Subsequent zeros on an already-full uniform-zero ring must NOT bump ContentVersion
        series.Push(0f);
        series.Push(0f);
        Assert.Equal(filledZeroVer, series.ContentVersion);

        // Pushing a spike bumps ContentVersion and updates cached MaxValue
        series.Push(42.5f);
        ulong spikeVer = series.ContentVersion;
        Assert.True(spikeVer > filledZeroVer);
        Assert.Equal(42.5f, series.MaxValue());

        // Push a smaller peak and then shift 42.5f completely out of the 5-slot ring
        series.Push(15.0f);
        Assert.Equal(42.5f, series.MaxValue());
        series.Push(0f);
        series.Push(0f);
        series.Push(0f);
        Assert.Equal(42.5f, series.MaxValue()); // 42.5f is now the oldest slot (index 0 of 5)

        series.Push(0f); // evicts 42.5f -> MaxValue must recompute to 15.0f
        Assert.Equal(15.0f, series.MaxValue());

        series.Push(0f); // evicts 15.0f -> MaxValue drops back to 0f
        Assert.Equal(0f, series.MaxValue());

        // Ring is now all zeros again (5 consecutive zeros); next zero must freeze ContentVersion
        ulong steadyZeroVer = series.ContentVersion;
        series.Push(0f);
        Assert.Equal(steadyZeroVer, series.ContentVersion);
    }

    [Fact]
    public void AppHistoryStore_LazyLoadsWithoutStartupFileIo_AndFlushesDirtyEntriesOnly()
    {
        using var temp = new TempTestDirectory("lazy-history");
        string dbPath = temp.HistoryDbPath;

        // Constructor must perform zero SQLite I/O on startup
        using (var store = new AppHistoryStore(dbPath))
        {
            Assert.False(File.Exists(dbPath));

            long v0 = store.MutationVersion;
            store.AccumulateBatch(
                [
                    ("demo.app", "Demo App", "Demo Corp", true, 0.5, 2048L, 6144L, "/Applications/Demo.app/Contents/MacOS/Demo"),
                ]);

            Assert.True(store.MutationVersion > v0);
            store.Flush();
            Assert.True(File.Exists(dbPath));
        }

        // Reopen and verify persisted data + clean lazy load
        using (var reopened = new AppHistoryStore(dbPath))
        {
            IReadOnlyList<AppHistoryRecord> rows = reopened.GetSnapshot(includeAllProcesses: false);
            AppHistoryRecord rec = Assert.Single(rows);
            Assert.Equal("Demo App", rec.DisplayName);
            Assert.True(rec.CpuTimeSeconds >= 0.5);
            Assert.Equal(6144, rec.DiskBytes);
            Assert.Equal(2048, rec.NetworkBytes);
        }
    }

    [Fact]
    public void NativeIconProvider_MatchesUpdatedBatch_DeduplicatesMacAppBundles()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        const string helperExe = "/Applications/Google Chrome.app/Contents/Frameworks/Google Chrome Framework.framework/Helpers/Google Chrome Helper.app/Contents/MacOS/Google Chrome Helper";
        const string mainExe = "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome";

        var batch = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "/Applications/Google Chrome.app",
        };

        Assert.True(NativeIconProvider.MatchesUpdatedBatch(mainExe, batch));
        Assert.True(NativeIconProvider.MatchesUpdatedBatch(helperExe, batch));
        Assert.False(NativeIconProvider.MatchesUpdatedBatch("/Applications/Safari.app/Contents/MacOS/Safari", batch));
    }

    [AvaloniaFact]
    public async Task MainWindowViewModel_SetWindowSuspended_FreezesTablesAndFlushesOnRestore()
    {
        var app = Assert.IsType<App>(Application.Current);
        using var temp = new TempTestDirectory("suspend-throttle");
        using var client = new AnimatedFixtureCoreClient(FixtureLocator.ResolveSyntheticDesktopPath());
        SettingsService settings = temp.CreateSettingsService();
        using AppHistoryStore history = temp.CreateAppHistoryStore();

        MainWindow window = app.InitializeForHeadless(
            client,
            settings,
            history,
            new AppLaunchOptions(InitialPage: "processes", ThemeOverride: "dark", LanguageOverride: "en"));
        MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(app.MainViewModel);

        try
        {
            window.Show();
            await vm.RequestImmediateRefreshAsync();
            DispatcherPump.Flush();
            Assert.NotEmpty(vm.ProcessesVm.Rows);

            // Suspend (minimized / hidden to tray): ticks must NOT churn table Rows
            vm.SetWindowSuspended(true);
            Assert.True(vm.IsWindowSuspended);
            string summaryBefore = vm.ProcessesVm.TotalCpuSummary;
            string rowCpuBefore = vm.ProcessesVm.Rows.First(r => r.IsMetricRow).CpuText;

            // Advance fixture snapshots while suspended
            await vm.RequestImmediateRefreshAsync();
            await vm.RequestImmediateRefreshAsync();
            DispatcherPump.Flush();
            Assert.Equal(summaryBefore, vm.ProcessesVm.TotalCpuSummary);
            Assert.Equal(rowCpuBefore, vm.ProcessesVm.Rows.First(r => r.IsMetricRow).CpuText);

            // Restore from tray / un-minimize: pending snapshot flushes immediately
            vm.SetWindowSuspended(false);
            Assert.False(vm.IsWindowSuspended);
            DispatcherPump.Flush();
            Assert.NotEmpty(vm.ProcessesVm.Rows);
        }
        finally
        {
            window.Close();
            vm.Dispose();
            DispatcherPump.Flush();
        }
    }

    [AvaloniaFact]
    public void AboutDialog_RendersInDarkAndLight_WithValidMetadata()
    {
        var app = Assert.IsType<App>(Application.Current);
        Assert.False(string.IsNullOrWhiteSpace(CtrlShiftEsc.UI.Views.Dialogs.AboutDialog.ResolveDisplayVersion()));

        foreach (AppThemeOption theme in new[] { AppThemeOption.Dark, AppThemeOption.Light })
        {
            app.ApplyTheme(theme);
            var dlg = new CtrlShiftEsc.UI.Views.Dialogs.AboutDialog("macOS Test Host (Arm64)", "Core ABI v1");
            try
            {
                dlg.Show();
                DispatcherPump.Flush();
                dlg.UpdateLayout();
                DispatcherPump.Flush();

                TextBlock versionText = dlg.FindControl<TextBlock>("VersionLineText")!;
                TextBlock platformText = dlg.FindControl<TextBlock>("PlatformLineText")!;
                TextBlock runtimeText = dlg.FindControl<TextBlock>("RuntimeLineText")!;

                Assert.Contains("Core ABI v1", versionText.Text, StringComparison.Ordinal);
                Assert.Equal("macOS Test Host (Arm64)", platformText.Text);
                Assert.Contains("Avalonia", runtimeText.Text, StringComparison.Ordinal);
                Assert.True(dlg.Bounds.Width >= 400);
                Assert.True(dlg.Bounds.Height >= 220);
            }
            finally
            {
                dlg.Close();
                DispatcherPump.Flush();
            }
        }
    }

    [Fact]
    public void CollectionReconciler_BulkShrinkWithoutPinnedSelection_UsesSingleReset()
    {
        var items = Enumerable.Range(0, 300).Select(i => new Box(i)).ToList();
        var target = new BulkObservableCollection<Box>();
        target.ResetRange(items);

        var actions = new List<NotifyCollectionChangedAction>();
        target.CollectionChanged += (_, e) => actions.Add(e.Action);

        // Shrinking from 300 rows to 20 matching rows during search (preserveItem == null)
        // must emit ONE Reset rather than 280 individual RemoveAt notifications.
        var filtered = items.Where(b => b.Id % 15 == 0).ToList();
        CollectionReconciler.Reconcile(target, filtered, preserveItem: null);

        Assert.Single(actions);
        Assert.Equal(NotifyCollectionChangedAction.Reset, actions[0]);
        Assert.Equal(filtered.Count, target.Count);
        for (int i = 0; i < filtered.Count; i++)
        {
            Assert.Same(filtered[i], target[i]);
        }
    }

    [Fact]
    public void TableColumnLayout_FlexColumnVisibilityAndRowHeightFlag_WorkDeterministically()
    {
        var layout = new TableColumnLayout(4, trackLastVisibleBorder: true);
        layout.ConfigureFlexColumn(3, minWidth: 120.0);

        bool? lastHeightChanged = null;
        layout.LayoutChanged += heightChanged => lastHeightChanged = heightChanged;

        Assert.True(layout.SetRowHeight(22.0));
        Assert.True(layout.SetColumn(0, 150.0, true));
        Assert.True(layout.SetColumn(1, 80.0, true));
        Assert.True(layout.SetColumn(2, 90.0, false));
        Assert.True(layout.SetColumn(3, 120.0, true));
        Assert.True(layout.SetViewportWidth(600.0));
        layout.NotifyChanged();

        Assert.True(lastHeightChanged);
        Assert.Equal(3, layout.LastVisibleColumnIndex);
        // Flex col 3 = max(120, 600 - (150 + 80)) = 370
        Assert.Equal(370.0, layout.GetColumnWidth(3), precision: 2);
        Assert.Equal(600.0, layout.GetTotalWidth(), precision: 2);

        // Width-only drag must signal rowHeightChanged == false
        Assert.True(layout.SetWidth(0, 200.0));
        layout.NotifyChanged();
        Assert.False(lastHeightChanged);
        Assert.Equal(320.0, layout.GetColumnWidth(3), precision: 2);

        // Hiding trailing col 3 shifts LastVisibleColumnIndex to col 1
        Assert.True(layout.SetVisible(3, false));
        layout.NotifyChanged();
        Assert.Equal(1, layout.LastVisibleColumnIndex);
    }

    [Fact]
    public void SettingsService_DeferDiskWrites_FlushesAtomicallyOnDemand()
    {
        using var tmp = new TempTestDirectory("settings-defer");
        SettingsService svc = tmp.CreateSettingsService();
        svc.DeferDiskWrites = true;

        svc.Current.AlwaysOnTop = true;
        svc.Save();
        // Deferred write coalesces off the UI thread; Flush persists atomically right away.
        svc.Flush();

        SettingsService reloaded = tmp.CreateSettingsService();
        Assert.True(reloaded.Current.AlwaysOnTop);
    }

    [Fact]
    public void App_ResolvePlatformFontFamily_PromotesUnifiedCjkFontsAndLatinFallbacks()
    {
        // 1. Authentic Windows 11 font set present (Windows 11 or macOS/Linux with MS fonts installed):
        //    EVERY language must select its authentic Windows 11 Taskmgr primary typeface first!
        var win11Catalog = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Segoe UI Variable Text",
            "Segoe UI Variable Display",
            "Segoe UI Variable Small",
            "Segoe UI",
            "Microsoft YaHei UI",
            "Microsoft JhengHei UI",
            "Yu Gothic UI",
            "Malgun Gothic",
            "Cascadia Mono",
            "Consolas",
            "PingFang SC",
            "Hiragino Sans",
            "Apple SD Gothic Neo",
            "SF Pro Text",
            "Noto Sans",
            "Noto Sans CJK SC",
        };

        var zhCnWin = App.ResolvePlatformFontStacks("zh-CN", win11Catalog, isWindowsOverride: true);
        var zhTwWin = App.ResolvePlatformFontStacks("zh-TW", win11Catalog, isWindowsOverride: true);
        var jaJpWin = App.ResolvePlatformFontStacks("ja-JP", win11Catalog, isWindowsOverride: true);
        var koKrWin = App.ResolvePlatformFontStacks("ko-KR", win11Catalog, isWindowsOverride: true);
        var enUsWin = App.ResolvePlatformFontStacks("en", win11Catalog, isWindowsOverride: true);

        Assert.StartsWith("Microsoft YaHei UI", zhCnWin.Ui, StringComparison.Ordinal);
        Assert.StartsWith("Microsoft JhengHei UI", zhTwWin.Ui, StringComparison.Ordinal);
        Assert.StartsWith("Yu Gothic UI", jaJpWin.Ui, StringComparison.Ordinal);
        Assert.StartsWith("Malgun Gothic", koKrWin.Ui, StringComparison.Ordinal);
        Assert.StartsWith("Segoe UI Variable Text", enUsWin.Ui, StringComparison.Ordinal);
        Assert.StartsWith("Segoe UI Variable Display", enUsWin.Display, StringComparison.Ordinal);
        Assert.StartsWith("Segoe UI Variable Small", enUsWin.Small, StringComparison.Ordinal);
        Assert.StartsWith("Cascadia Mono", enUsWin.Mono, StringComparison.Ordinal);

        // On standard Windows where authentic Windows 11 system fonts are installed, bundled font
        // packs MUST be omitted completely so zero Brotli decompression ever happens even on
        // unmapped-glyph fallback scans.
        Assert.DoesNotContain("fonts:CtrlShiftEsc#", enUsWin.Ui, StringComparison.Ordinal);
        Assert.DoesNotContain("fonts:CtrlShiftEsc#", zhCnWin.Ui, StringComparison.Ordinal);
        Assert.DoesNotContain("fonts:CtrlShiftEsc#", zhTwWin.Ui, StringComparison.Ordinal);
        Assert.DoesNotContain("fonts:CtrlShiftEsc#", jaJpWin.Ui, StringComparison.Ordinal);
        Assert.DoesNotContain("fonts:CtrlShiftEsc#", koKrWin.Ui, StringComparison.Ordinal);

        // 1b. Windows 11 exposing typographic "Segoe UI Variable" without separate optical sub-families,
        //     and missing optional Japanese/Korean language font packs:
        //     - Western uses native "Segoe UI Variable" + "Segoe UI" without bundled packs;
        //     - Missing CJK locale falls back to ONLY its matching bundled regional pack ahead of other-region CJK.
        var enOnlyWinCatalog = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Segoe UI Variable",
            "Segoe UI",
            "Microsoft YaHei UI",
        };
        var enVarWin = App.ResolvePlatformFontStacks("en", enOnlyWinCatalog, isWindowsOverride: true);
        var jaMissingPackWin = App.ResolvePlatformFontStacks("ja-JP", enOnlyWinCatalog, isWindowsOverride: true);
        Assert.StartsWith("Segoe UI Variable, Segoe UI", enVarWin.Ui, StringComparison.Ordinal);
        Assert.StartsWith("Segoe UI Variable, Segoe UI", enVarWin.Display, StringComparison.Ordinal);
        Assert.DoesNotContain("fonts:CtrlShiftEsc#", enVarWin.Ui, StringComparison.Ordinal);
        Assert.StartsWith("fonts:CtrlShiftEsc#CseUiJP", jaMissingPackWin.Ui, StringComparison.Ordinal);
        Assert.DoesNotContain("fonts:CtrlShiftEsc#Selawik", jaMissingPackWin.Ui, StringComparison.Ordinal);
        Assert.True(
            jaMissingPackWin.Ui.IndexOf("fonts:CtrlShiftEsc#CseUiJP", StringComparison.Ordinal) <
            jaMissingPackWin.Ui.IndexOf("Microsoft YaHei UI", StringComparison.Ordinal),
            $"Expected bundled CseUiJP fallback before mismatched YaHei on Windows without JP font pack: {jaMissingPackWin.Ui}");

        // 1c. Stripped Windows environment missing Segoe UI and CJK still falls back cleanly to bundled Selawik + CseUiSC.
        var strippedWin = App.ResolvePlatformFontStacks("en", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Arial" }, isWindowsOverride: true);
        Assert.StartsWith("fonts:CtrlShiftEsc#Selawik", strippedWin.Ui, StringComparison.Ordinal);
        Assert.Contains("fonts:CtrlShiftEsc#CseUiSC", strippedWin.Ui, StringComparison.Ordinal);

        // 2. Non-Windows machines WITH massive Windows/system CJK .ttc fonts installed (e.g. macOS/Linux
        //    with Microsoft Office msyh.ttc / YuGoth.ttc / PingFang SC / Noto Sans CJK):
        //    MUST promote our compact bundled CFF .otf regional packs (zero `glyf` LOH pinning)
        //    and Selawik FIRST, and omit Windows TrueType CJK .ttc families completely so Avalonia
        //    fallback probes can never LOH-pin 15-60 MB of TrueType `glyf` tables on macOS/Linux!
        var zhCnNonWinWithMs = App.ResolvePlatformFontStacks("zh-CN", win11Catalog, isWindowsOverride: false);
        var zhTwNonWinWithMs = App.ResolvePlatformFontStacks("zh-TW", win11Catalog, isWindowsOverride: false);
        var jaJpNonWinWithMs = App.ResolvePlatformFontStacks("ja-JP", win11Catalog, isWindowsOverride: false);
        var koKrNonWinWithMs = App.ResolvePlatformFontStacks("ko-KR", win11Catalog, isWindowsOverride: false);
        var enUsNonWinWithMs = App.ResolvePlatformFontStacks("en", win11Catalog, isWindowsOverride: false);

        Assert.StartsWith("fonts:CtrlShiftEsc#CseUiSC, fonts:CtrlShiftEsc#Selawik", zhCnNonWinWithMs.Ui, StringComparison.Ordinal);
        Assert.StartsWith("fonts:CtrlShiftEsc#CseUiTC, fonts:CtrlShiftEsc#Selawik", zhTwNonWinWithMs.Ui, StringComparison.Ordinal);
        Assert.StartsWith("fonts:CtrlShiftEsc#CseUiJP, fonts:CtrlShiftEsc#Selawik", jaJpNonWinWithMs.Ui, StringComparison.Ordinal);
        Assert.StartsWith("fonts:CtrlShiftEsc#CseUiKR, fonts:CtrlShiftEsc#Selawik", koKrNonWinWithMs.Ui, StringComparison.Ordinal);
        Assert.DoesNotContain("Microsoft YaHei", zhCnNonWinWithMs.Ui, StringComparison.Ordinal);
        Assert.DoesNotContain("Yu Gothic", jaJpNonWinWithMs.Ui, StringComparison.Ordinal);
        Assert.DoesNotContain("Microsoft YaHei", enUsNonWinWithMs.Ui, StringComparison.Ordinal);
        Assert.Contains("fonts:CtrlShiftEsc#CseUiSC", enUsNonWinWithMs.Ui, StringComparison.Ordinal);
        if (OperatingSystem.IsMacOS())
        {
            Assert.True(
                zhCnNonWinWithMs.Ui.IndexOf("SF Pro Text", StringComparison.Ordinal) <
                zhCnNonWinWithMs.Ui.IndexOf("PingFang SC", StringComparison.Ordinal),
                $"Expected compact Latin/symbol SF Pro Text ahead of PingFang SC .ttc on macOS: {zhCnNonWinWithMs.Ui}");
        }

        // 3. Stock non-Windows machine WITHOUT proprietary Microsoft fonts installed:
        //    Western locales promote bundled Selawik (Segoe UI twin) + CseUiSC + native Latin/Cyrillic fallback before OS CJK;
        //    CJK locales promote clean unified CFF CJK sans-serif (never splitting Latin Selawik ahead of CJK).
        if (!OperatingSystem.IsWindows())
        {
            var stockCatalog = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "SF Pro Text",
                "Helvetica Neue",
                "PingFang SC",
                "PingFang TC",
                "Hiragino Sans",
                "Apple SD Gothic Neo",
                "Noto Sans",
                "Noto Sans CJK SC",
                "Noto Sans CJK TC",
                "Noto Sans CJK JP",
                "Noto Sans CJK KR",
                "SF Mono",
                "Menlo",
                "DejaVu Sans",
            };

            var zhCnStock = App.ResolvePlatformFontStacks("zh-CN", stockCatalog, isWindowsOverride: false);
            var zhTwStock = App.ResolvePlatformFontStacks("zh-TW", stockCatalog, isWindowsOverride: false);
            var jaJpStock = App.ResolvePlatformFontStacks("ja-JP", stockCatalog, isWindowsOverride: false);
            var koKrStock = App.ResolvePlatformFontStacks("ko-KR", stockCatalog, isWindowsOverride: false);
            var enUsStock = App.ResolvePlatformFontStacks("en", stockCatalog, isWindowsOverride: false);

            Assert.StartsWith("fonts:CtrlShiftEsc#CseUiSC", zhCnStock.Ui, StringComparison.Ordinal);
            Assert.StartsWith("fonts:CtrlShiftEsc#CseUiTC", zhTwStock.Ui, StringComparison.Ordinal);
            Assert.StartsWith("fonts:CtrlShiftEsc#CseUiJP", jaJpStock.Ui, StringComparison.Ordinal);
            Assert.StartsWith("fonts:CtrlShiftEsc#CseUiKR", koKrStock.Ui, StringComparison.Ordinal);
            Assert.StartsWith("fonts:CtrlShiftEsc#Selawik", enUsStock.Ui, StringComparison.Ordinal);

            if (OperatingSystem.IsMacOS())
            {
                Assert.True(
                    enUsStock.Ui.IndexOf("SF Pro Text", StringComparison.Ordinal) < enUsStock.Ui.IndexOf("PingFang SC", StringComparison.Ordinal),
                    $"Expected native Latin/Cyrillic fallback before CJK on macOS: {enUsStock.Ui}");
            }
            else
            {
                Assert.True(
                    enUsStock.Ui.IndexOf("Noto Sans,", StringComparison.Ordinal) < enUsStock.Ui.IndexOf("Noto Sans CJK SC", StringComparison.Ordinal),
                    $"Expected Noto Sans Latin/Cyrillic fallback before CJK on Linux: {enUsStock.Ui}");
            }
        }
    }

    [Fact]
    public void BundledFontCollection_LoadsPacksWithoutAvaloniaInitialization()
    {
        // Pure [Fact] (no Avalonia app / AssetLoader initialized): EmbeddedResource packs MUST
        // decompress cleanly regardless of xUnit execution order!
        byte[]? latin = BundledFontCollection.TryGetRawFontBytesStatic("selawk.ttf");
        byte[]? cjk = BundledFontCollection.TryGetRawFontBytesStatic("CseUiSC-Regular.otf");
        Assert.NotNull(latin);
        Assert.NotEmpty(latin!);
        Assert.NotNull(cjk);
        Assert.NotEmpty(cjk!);

        using SKTypeface? skLatin = BundledFontCollection.TryCreateSkTypefaceStatic("selawk.ttf");
        using SKTypeface? skCjk = BundledFontCollection.TryCreateSkTypefaceStatic("CseUiSC-Regular.otf");
        Assert.NotNull(skLatin);
        Assert.NotNull(skCjk);
        Assert.NotEqual(0, skLatin!.GetGlyph('A'));
        Assert.NotEqual(0, skCjk!.GetGlyph('进'));
    }

    [Fact]
    public void BundledFontCollection_PerRegionIsolation_DecompressesOnlyRequestedPack_AndSurvivesCompactingGc()
    {
        BundledFontCollection.ResetDecompressedPacksTrackingForTest();

        using SKTypeface? jp = BundledFontCollection.TryCreateSkTypefaceStatic("CseUiJP-Regular.otf");
        Assert.NotNull(jp);
        Assert.NotEqual(0, jp!.GetGlyph('プ'));

        IReadOnlyCollection<string> loaded = BundledFontCollection.GetDecompressedPacksSnapshot();
        Assert.Contains(BundledFontCollection.CjkJpPackFileName, loaded);
        Assert.DoesNotContain(BundledFontCollection.CjkScPackFileName, loaded);
        Assert.DoesNotContain(BundledFontCollection.CjkTcPackFileName, loaded);
        Assert.DoesNotContain(BundledFontCollection.CjkKrPackFileName, loaded);
        Assert.DoesNotContain(BundledFontCollection.LatinPackFileName, loaded);

        // Force full compacting LOH GC to verify native Skia stream copy owns its bytes independently.
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

        Assert.NotEqual(0, jp.GetGlyph('タ'));
        Assert.NotEqual(0, jp.GetGlyph('0'));
    }

    [Fact]
    public async Task BackgroundMemoryTrimmer_DebounceCancelCooldownAndDispose_WorkDeterministically()
    {
        long nowMs = 1_000;
        int trimCount = 0;
        var firstTrimDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondTrimDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var trimmer = new BackgroundMemoryTrimmer(
            debounceDelay: TimeSpan.FromMilliseconds(40),
            cooldown: TimeSpan.FromSeconds(30),
            customTrimAction: _ =>
            {
                int n = Interlocked.Increment(ref trimCount);
                if (n == 1) firstTrimDone.TrySetResult(true);
                else if (n == 2) secondTrimDone.TrySetResult(true);
            },
            clockMsProvider: () => Volatile.Read(ref nowMs));

        // 1. Quick minimize + restore before debounce elapses -> ZERO trims (zero wake jank).
        trimmer.NotifySuspended(true);
        trimmer.NotifySuspended(false);
        await Task.Delay(90, TestContext.Current.CancellationToken);
        Assert.Equal(0, Volatile.Read(ref trimCount));

        // 2. Sustained suspension -> fires exactly once after debounce.
        trimmer.NotifySuspended(true);
        Task completed = await Task.WhenAny(firstTrimDone.Task, Task.Delay(2_000, TestContext.Current.CancellationToken));
        Assert.Same(firstTrimDone.Task, completed);
        Assert.Equal(1, Volatile.Read(ref trimCount));

        // 3. Second suspend inside cooldown window -> suppressed.
        trimmer.NotifySuspended(false);
        Volatile.Write(ref nowMs, 10_000);
        trimmer.NotifySuspended(true);
        await Task.Delay(90, TestContext.Current.CancellationToken);
        Assert.Equal(1, Volatile.Read(ref trimCount));

        // 4. Advance synthetic clock past 30s cooldown -> fires a second time.
        trimmer.NotifySuspended(false);
        Volatile.Write(ref nowMs, 40_000);
        trimmer.NotifySuspended(true);
        Task completed2 = await Task.WhenAny(secondTrimDone.Task, Task.Delay(2_000, TestContext.Current.CancellationToken));
        Assert.Same(secondTrimDone.Task, completed2);
        Assert.Equal(2, Volatile.Read(ref trimCount));

        // 5. Dispose cancels any pending trim cleanly.
        trimmer.NotifySuspended(false);
        Volatile.Write(ref nowMs, 90_000);
        trimmer.NotifySuspended(true);
        trimmer.Dispose();
        await Task.Delay(90, TestContext.Current.CancellationToken);
        Assert.Equal(2, Volatile.Read(ref trimCount));

        // 6. Cross-platform native malloc allocator trim must execute safely without throwing.
        BackgroundMemoryTrimmer.TrimNativeMallocAllocator();
    }

    [Fact]
    public async Task GpuPurgeScheduler_DebounceEscalationCancelCooldownAndImmediate_WorkDeterministically()
    {
        long nowMs = 1_000;
        var dispatched = new System.Collections.Concurrent.ConcurrentQueue<GpuPurgeMode>();
        var firstEvent = new TaskCompletionSource<GpuPurgeMode>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondEvent = new TaskCompletionSource<GpuPurgeMode>(TaskCreationOptions.RunContinuationsAsynchronously);
        int dispatchCount = 0;

        using var scheduler = new GpuPurgeScheduler(
            onDispatch: mode =>
            {
                dispatched.Enqueue(mode);
                int n = Interlocked.Increment(ref dispatchCount);
                if (n == 1) firstEvent.TrySetResult(mode);
                else if (n == 2) secondEvent.TrySetResult(mode);
            },
            idleDebounce: TimeSpan.FromMilliseconds(40),
            fullDebounce: TimeSpan.FromMilliseconds(40),
            idleCooldown: TimeSpan.FromSeconds(5),
            fullCooldown: TimeSpan.FromSeconds(10),
            clockMsProvider: () => Volatile.Read(ref nowMs));

        // 1. Schedule + CancelPending before debounce -> zero dispatches (zero focus-return interruption).
        scheduler.ScheduleIdleScratch();
        scheduler.CancelPending();
        await Task.Delay(90, TestContext.Current.CancellationToken);
        Assert.Empty(dispatched);

        // 2. IdleScratch escalated by FullUnlocked, followed by another IdleScratch (must NOT downgrade!).
        scheduler.ScheduleIdleScratch();
        scheduler.ScheduleFullUnlocked();
        scheduler.ScheduleIdleScratch();
        Task completed1 = await Task.WhenAny(firstEvent.Task, Task.Delay(2_000, TestContext.Current.CancellationToken));
        Assert.Same(firstEvent.Task, completed1);
        Assert.Equal(GpuPurgeMode.FullUnlocked, await firstEvent.Task);

        // 3. Cooldown suppresses rapid repeat dispatches inside 5s/10s windows.
        Volatile.Write(ref nowMs, 3_000);
        scheduler.ScheduleIdleScratch();
        scheduler.ScheduleFullUnlocked();
        await Task.Delay(90, TestContext.Current.CancellationToken);
        Assert.Equal(1, Volatile.Read(ref dispatchCount));

        // 4. Advance clock past idle cooldown (5s) -> IdleScratch fires cleanly.
        Volatile.Write(ref nowMs, 7_000);
        scheduler.ScheduleIdleScratch();
        Task completed2 = await Task.WhenAny(secondEvent.Task, Task.Delay(2_000, TestContext.Current.CancellationToken));
        Assert.Same(secondEvent.Task, completed2);
        Assert.Equal(GpuPurgeMode.IdleScratch, await secondEvent.Task);

        // 5. RequestImmediate bypasses debounce and cooldown cleanly; None is ignored.
        scheduler.RequestImmediate(GpuPurgeMode.None);
        Assert.Equal(2, Volatile.Read(ref dispatchCount));
        scheduler.RequestImmediate(GpuPurgeMode.FullUnlocked);
        Assert.Equal(3, Volatile.Read(ref dispatchCount));

        // 6. Dispose cancels any pending work and ignores subsequent schedules.
        Volatile.Write(ref nowMs, 50_000);
        scheduler.ScheduleFullUnlocked();
        scheduler.Dispose();
        scheduler.ScheduleFullUnlocked();
        await Task.Delay(90, TestContext.Current.CancellationToken);
        Assert.Equal(3, Volatile.Read(ref dispatchCount));
    }

    [AvaloniaFact]
    public void BundledFontCollection_DecompressesAllLatinAndCjkPacks_AndResolvesGlyphs()
    {
        BundledFontCollection.EnsureRegistered();
        BundledFontCollection pack = BundledFontCollection.Instance;

        // Verify all 5 Selawik faces + all 8 regional CJK Regular/Bold faces decompress cleanly and resolve in Avalonia + Skia.
        (string Family, string Entry, char SampleChar, FontWeight Weight)[] checks =
        [
            ("Selawik", "selawk.ttf", 'A', FontWeight.Normal),
            ("Selawik", "selawksb.ttf", 'A', FontWeight.SemiBold),
            ("CseUiSC", "CseUiSC-Regular.otf", '浏', FontWeight.Normal),
            ("CseUiSC", "CseUiSC-Bold.otf", '浏', FontWeight.Bold),
            ("CseUiTC", "CseUiTC-Regular.otf", '殭', FontWeight.Normal),
            ("CseUiTC", "CseUiTC-Bold.otf", '殭', FontWeight.Bold),
            ("CseUiJP", "CseUiJP-Regular.otf", 'プ', FontWeight.Normal),
            ("CseUiJP", "CseUiJP-Bold.otf", 'プ', FontWeight.Bold),
            ("CseUiKR", "CseUiKR-Regular.otf", '프', FontWeight.Normal),
            ("CseUiKR", "CseUiKR-Bold.otf", '프', FontWeight.Bold),
        ];

        foreach ((string family, string entry, char ch, FontWeight weight) in checks)
        {
            using SKTypeface? skTf = pack.TryCreateSkTypeface(entry);
            Assert.NotNull(skTf);
            Assert.NotEqual(0, skTf!.GetGlyph(ch));
            Assert.NotEqual(0, skTf.GetGlyph('0'));

            var typeface = new Typeface(new FontFamily(BundledFontCollection.FamilyUri(family)), FontStyle.Normal, weight);
            Assert.True(
                FontManager.Current.TryGetGlyphTypeface(typeface, out GlyphTypeface? glyphTf) && glyphTf is not null,
                $"Expected FontManager to resolve bundled {family} ({weight}) via fonts:CtrlShiftEsc.");
            Assert.True(
                glyphTf!.CharacterToGlyphMap.TryGetGlyph(ch, out ushort gid) && gid != 0,
                $"Expected bundled {family} ({weight}) to contain glyph for '{ch}'.");
        }

        // Verify composite FontFamily fallback across Regular + SemiBold + Bold (no Regular/Bold subset tofu bug)
        // AND western -> bundled CseUiSC fallback for CJK text (e.g. Settings language dropdown / CJK process names).
        (string Stack, FontWeight Weight, string Sample, string ExpectedFamily)[] compositeChecks =
        [
            ("fonts:CtrlShiftEsc#CseUiSC, PingFang SC", FontWeight.Normal, "浏览器 网易云音乐 CPU 12.3%", "CseUiSC"),
            ("fonts:CtrlShiftEsc#CseUiSC, PingFang SC", FontWeight.SemiBold, "浏览器 网易云音乐 琥珀", "CseUiSC"),
            ("fonts:CtrlShiftEsc#CseUiTC, PingFang TC", FontWeight.SemiBold, "殭屍處理程序 繁體中文", "CseUiTC"),
            ("fonts:CtrlShiftEsc#CseUiJP, Hiragino Sans", FontWeight.SemiBold, "タスク マネージャー 日本語", "CseUiJP"),
            ("fonts:CtrlShiftEsc#CseUiKR, Apple SD Gothic Neo", FontWeight.SemiBold, "작업 관리자 한국어", "CseUiKR"),
            ("fonts:CtrlShiftEsc#Selawik, fonts:CtrlShiftEsc#CseUiSC, SF Pro Text", FontWeight.Normal, "Task Manager 简体中文", "Selawik"),
        ];

        foreach ((string stack, FontWeight weight, string sample, string expectedPrimary) in compositeChecks)
        {
            var ff = new FontFamily(stack);
            var tf = new Typeface(ff, FontStyle.Normal, weight);
            Assert.True(
                FontManager.Current.TryGetGlyphTypeface(tf, out GlyphTypeface? primaryGt) && primaryGt is not null,
                $"Expected composite stack '{stack}' ({weight}) to resolve primary typeface.");
            Assert.Equal(expectedPrimary, primaryGt!.FamilyName);

            using var layout = new Avalonia.Media.TextFormatting.TextLayout(
                sample,
                tf,
                14.0,
                Brushes.Black);
            Assert.True(layout.Width > 0 && layout.Height > 0, $"Expected positive layout bounds for '{sample}'.");

            foreach (char c in sample)
            {
                if (char.IsWhiteSpace(c))
                {
                    continue;
                }

                if (primaryGt.CharacterToGlyphMap.TryGetGlyph(c, out ushort primaryGid) && primaryGid != 0)
                {
                    continue;
                }

                Assert.True(
                    FontManager.Current.TryMatchCharacter(c, FontStyle.Normal, weight, FontStretch.Normal, ff, null, out Typeface matched) &&
                    FontManager.Current.TryGetGlyphTypeface(matched, out GlyphTypeface? fallbackGt) &&
                    fallbackGt is not null &&
                    fallbackGt.CharacterToGlyphMap.TryGetGlyph(c, out ushort fbGid) &&
                    fbGid != 0,
                    $"Expected composite stack '{stack}' ({weight}) to shape '{c}' without tofu.");
            }
        }
    }

    [AvaloniaFact]
    public async Task InPlaceVirtualizingStackPanel_AndRecyclingListBox_RecycleInPlaceWithoutReinflatingRowVisuals()
    {
        var app = Assert.IsType<App>(Application.Current);
        using var tmp = new TempTestDirectory("inplace-recycle");
        using var history = tmp.CreateAppHistoryStore();
        SettingsService settings = tmp.CreateSettingsService();
        using var fixture = FixtureLocator.CreateSyntheticFixtureClient();
        SystemSnapshot baseSnap = await fixture.SampleAsync(SamplingMask.All, TestContext.Current.CancellationToken);

        ProcessInfo proto = baseSnap.Processes[0];
        var many = Enumerable.Range(1, 240)
            .Select(i => proto with
            {
                Pid = (uint)(5000 + i),
                StartTimeNs = (ulong)i * 1000UL,
                Name = $"proc_{i:D3}.exe",
                DisplayName = $"Proc {i:D3}",
                GroupKey = $"proc_{i:D3}",
            })
            .ToArray();
        using var client = new SteppingSnapshotClient(baseSnap.Capabilities, (_, _) => baseSnap with { Processes = many });

        MainWindow window = app.InitializeForHeadless(
            client,
            settings,
            history,
            new AppLaunchOptions(InitialPage: "details", ThemeOverride: "dark", LanguageOverride: "en", WindowWidth: 1080, WindowHeight: 640));
        MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(app.MainViewModel);

        try
        {
            window.Show();
            await vm.RequestImmediateRefreshAsync();
            DispatcherPump.Flush();
            window.UpdateLayout();

            DetailsView detailsView = window.GetVisualDescendants().OfType<DetailsView>().First();
            RecyclingListBox listBox = Assert.IsType<RecyclingListBox>(detailsView.FindControl<ListBox>("DetailsListBox"));
            InPlaceVirtualizingStackPanel panel = Assert.IsType<InPlaceVirtualizingStackPanel>(listBox.ItemsPanelRoot);
            ScrollViewer sv = listBox.Scroll as ScrollViewer ?? listBox.FindDescendantOfType<ScrollViewer>()!;

            // Record the exact RowVisual instances attached on initial viewport
            var initialRowVisuals = new HashSet<Control>(ReferenceEqualityComparer.Instance);
            foreach (Control container in listBox.GetRealizedContainers())
            {
                if (container is ListBoxItem lbi && RecyclingListBox.GetRowVisual(lbi) is { } rv)
                {
                    initialRowVisuals.Add(rv);
                }
            }

            Assert.NotEmpty(initialRowVisuals);
            int initialChildCount = panel.Children.Count;

            // Scroll far down through 240 rows and back up
            sv.Offset = new Vector(0, 2600);
            window.UpdateLayout();
            DispatcherPump.Flush();

            // Recycled containers must reuse the exact same RowVisual references (zero template re-inflation)
            // and never grow Children unboundedly across 240 items.
            int reusedCount = 0;
            foreach (Control container in listBox.GetRealizedContainers())
            {
                if (container is ListBoxItem lbi && RecyclingListBox.GetRowVisual(lbi) is { } rv && initialRowVisuals.Contains(rv))
                {
                    reusedCount++;
                }
            }

            Assert.True(reusedCount > 0, "Expected scrolled containers to reuse existing RowVisual trees.");
            Assert.True(panel.Children.Count <= initialChildCount + 24, $"Expected bounded in-place pool, got {panel.Children.Count} children (initial {initialChildCount}).");

            // ScrollIntoView must realize an offscreen item deterministically
            DetailRowViewModel targetRow = vm.DetailsVm.Rows[10];
            listBox.ScrollIntoView(targetRow);
            window.UpdateLayout();
            Control? targetContainer = listBox.ContainerFromIndex(10);
            Assert.NotNull(targetContainer);
            Assert.Same(targetRow, targetContainer!.DataContext);
        }
        finally
        {
            window.Close();
            vm.Dispose();
            DispatcherPump.Flush();
        }
    }

    private static SKBitmap RenderImageControlToSkBitmap(IImage source, int width, int height)
    {
        var img = new Image
        {
            Source = source,
            Width = width,
            Height = height,
            Stretch = Stretch.Uniform,
        };
        var size = new Size(width, height);
        img.Measure(size);
        img.Arrange(new Rect(size));
        using var rtb = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
        rtb.Render(img);
        using var ms = new MemoryStream();
        rtb.Save(ms, new PngBitmapEncoderOptions());
        ms.Position = 0;
        return SKBitmap.Decode(ms);
    }
}
