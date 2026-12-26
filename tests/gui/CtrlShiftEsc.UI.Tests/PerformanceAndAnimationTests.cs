using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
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
using Xunit;

namespace CtrlShiftEsc.UI.Tests;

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

        // Verify responsive OverlayDrawerHost toggles synchronously under headless MotionPolicy.
        window.Width = 760;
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
}
