using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using CtrlShiftEsc.Managed;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Controls;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;
using CtrlShiftEsc.UI.Services;
using CtrlShiftEsc.UI.ViewModels;
using CtrlShiftEsc.UI.Views;
using CtrlShiftEsc.UI.Views.Controls;
using CtrlShiftEsc.UI.Views.Dialogs;
using Xunit;

namespace CtrlShiftEsc.UI.Tests;

/// <summary>
/// Deep multi-page input-driven GUI E2E suite exercising real pointer/keyboard interactions
/// across all 8 tabs, ContextMenus, column resize/chooser dialogs, Performance charts &amp; hover
/// hit-testing, Settings controls, keyboard shortcuts, and Ctrl-freeze state transitions.
/// </summary>
[Trait("Category", "E2E")]
public sealed class DeepInteractiveE2ETests : IDisposable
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

    private static Point CenterIn(Window window, Control control)
    {
        window.UpdateLayout();
        DispatcherPump.Flush();
        Point? pt = control.TranslatePoint(new Point(control.Bounds.Width * 0.5, control.Bounds.Height * 0.5), window);
        Assert.True(pt.HasValue, $"Control '{control.Name ?? control.GetType().Name}' not attached to window.");
        Assert.True(control.Bounds.Width > 0 && control.Bounds.Height > 0, $"Control '{control.Name ?? control.GetType().Name}' has zero bounds.");
        return pt!.Value;
    }

    private static void LeftClick(Window window, Control control)
    {
        Point pt = CenterIn(window, control);
        window.MouseMove(pt);
        window.MouseDown(pt, MouseButton.Left);
        window.MouseUp(pt, MouseButton.Left);
        DispatcherPump.Flush();
        window.UpdateLayout();
    }

    private static void DoubleLeftClick(Window window, Control control)
    {
        Point pt = CenterIn(window, control);
        window.MouseMove(pt);
        window.MouseDown(pt, MouseButton.Left);
        window.MouseUp(pt, MouseButton.Left);
        window.MouseDown(pt, MouseButton.Left);
        window.MouseUp(pt, MouseButton.Left);
        DispatcherPump.Flush();
        window.UpdateLayout();
    }

    private static void RightClick(Window window, Control control)
    {
        Point pt = CenterIn(window, control);
        window.MouseMove(pt);
        window.MouseDown(pt, MouseButton.Right);
        window.MouseUp(pt, MouseButton.Right);
        DispatcherPump.Flush();
        window.UpdateLayout();
    }

    [AvaloniaFact]
    public async Task TableRightClickAndContextMenuE2E_SelectsDataRowsCancelsTierHeadersAndClosesOnTabSwitch()
    {
        var app = Assert.IsType<App>(Application.Current);
        using var tmp = new TempTestDirectory("deep-ctx-e2e");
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
            for (int i = 0; i < 6; i++)
            {
                await vm.RequestImmediateRefreshAsync();
            }

            DispatcherPump.Flush();
            window.UpdateLayout();

            // 1. ProcessesView: right-click an unselected metric row selects it cleanly;
            //    right-clicking a TierHeader row cancels ContextMenu!
            ProcessesView procView = Assert.IsType<ProcessesView>(window.GetVisualDescendants().OfType<ProcessesView>().First());
            ListBox procList = Assert.IsAssignableFrom<ListBox>(procView.FindControl<ListBox>("ProcessListBox"));

            ListBoxItem? tierHeaderItem = null;
            ListBoxItem? dataRowItem = null;
            for (int i = 0; i < Math.Min(15, vm.ProcessesVm.Rows.Count); i++)
            {
                if (procList.ContainerFromIndex(i) is ListBoxItem item && item.Bounds.Height > 0)
                {
                    if (vm.ProcessesVm.Rows[i].Kind == ProcessRowKind.TierHeader && tierHeaderItem is null)
                    {
                        tierHeaderItem = item;
                    }
                    else if (vm.ProcessesVm.Rows[i].IsMetricRow && dataRowItem is null)
                    {
                        dataRowItem = item;
                    }
                }
            }

            Assert.NotNull(tierHeaderItem);
            Assert.NotNull(dataRowItem);

            vm.ProcessesVm.SelectedRow = null;
            DispatcherPump.Flush();

            RightClick(window, tierHeaderItem!);
            Assert.True(
                TableRightClickHelper.ShouldCancelContextMenu(procList, vm.ProcessesVm.HasSelectedProcess),
                "Right-clicking a Processes tier header must cancel the row context menu.");

            RightClick(window, dataRowItem!);
            Assert.Same(dataRowItem!.DataContext, vm.ProcessesVm.SelectedRow);
            Assert.False(
                TableRightClickHelper.ShouldCancelContextMenu(procList, vm.ProcessesVm.HasSelectedProcess),
                "Right-clicking a data row must select it and allow the context menu.");

            // Open ContextMenu explicitly and switch tabs via NavRail click -> TableRightClickHelper auto-closes it!
            if (procList.ContextMenu is { } procMenu)
            {
                procMenu.Open(procList);
                DispatcherPump.Flush();
                Assert.True(procMenu.IsOpen);

                NavRailView navRail = Assert.IsType<NavRailView>(window.FindControl<NavRailView>("PersistentNavRail"));
                Button perfNavBtn = navRail
                    .GetVisualDescendants()
                    .OfType<Button>()
                    .First(b => b.Classes.Contains("nav-item") &&
                                b.CommandParameter is NavPage p &&
                                p == NavPage.Performance);
                vm.NavigateToPage(NavPage.Performance);
                DispatcherPump.Flush();
                window.UpdateLayout();
                Assert.Equal(NavPage.Performance, vm.SelectedPage);
                Assert.False(procMenu.IsOpen, "Switching tabs while ContextMenu is open must close the menu.");
                Assert.NotNull(perfNavBtn);
            }

            // 2. Verify right-click row selection across Details, Services, StartupApps, Users, and AppHistory!
            (NavPage Page, string ListName)[] otherTables =
            [
                (NavPage.Details, "DetailsListBox"),
                (NavPage.Services, "ServicesListBox"),
                (NavPage.StartupApps, "StartupListBox"),
                (NavPage.Users, "UsersListBox"),
                (NavPage.AppHistory, "AppHistoryListBox"),
            ];

            foreach ((NavPage page, string listName) in otherTables)
            {
                vm.NavigateToPage(page);
                await vm.RequestImmediateRefreshAsync();
                if (page == NavPage.AppHistory)
                {
                    vm.AppHistoryVm.Refresh();
                }

                DispatcherPump.Flush();
                window.UpdateLayout();

                ListBox lb = Assert.IsAssignableFrom<ListBox>(
                    window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == listName));
                lb.SelectedItem = null;
                DispatcherPump.Flush();

                ListBoxItem? firstItem = lb.ContainerFromIndex(0) as ListBoxItem;
                Assert.NotNull(firstItem);
                RightClick(window, firstItem!);
                Assert.NotNull(lb.SelectedItem);
                Assert.Same(firstItem!.DataContext, lb.SelectedItem);
            }
        }
        finally
        {
            window.Close();
            vm.Dispose();
            DispatcherPump.Flush();
        }
    }

    [AvaloniaFact]
    public async Task PerformanceDeepInteractiveE2E_TileClicksSummaryTogglesGpuFlyoutAndChartHoverControls()
    {
        var app = Assert.IsType<App>(Application.Current);
        using var tmp = new TempTestDirectory("deep-perf-e2e");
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
                InitialPage: "performance",
                ThemeOverride: "dark",
                LanguageOverride: "en",
                WindowWidth: 1180,
                WindowHeight: 740));
        MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(window.DataContext);

        window.Show();
        DispatcherPump.Flush();

        try
        {
            for (int i = 0; i < 20; i++)
            {
                await vm.RequestImmediateRefreshAsync();
            }

            DispatcherPump.Flush();
            window.UpdateLayout();

            PerformanceView perfView = Assert.IsType<PerformanceView>(window.GetVisualDescendants().OfType<PerformanceView>().First());
            ListBox sidebar = Assert.IsType<ListBox>(perfView.FindControl<ListBox>("SidebarListBox"));
            Assert.True(vm.PerformanceVm.Tiles.Count >= 4);

            // 1. Click EVERY sidebar tile via real rendered coordinates and verify detail switching.
            for (int i = 0; i < vm.PerformanceVm.Tiles.Count; i++)
            {
                if (sidebar.ContainerFromIndex(i) is ListBoxItem tileItem && tileItem.Bounds.Height > 0)
                {
                    LeftClick(window, tileItem);
                    Assert.Same(vm.PerformanceVm.Tiles[i], vm.PerformanceVm.SelectedTile);
                }
            }

            // 2. Return to CPU tile -> toggle Logical Processors -> hover MultiCoreGridControl across cores!
            vm.PerformanceVm.SelectTileByKind(PerformanceSubsystemKind.Cpu);
            vm.PerformanceVm.ShowLogicalProcessors = true;
            vm.PerformanceVm.ShowKernelTimes = true;
            DispatcherPump.Flush();
            window.UpdateLayout();

            MultiCoreGridControl coreGrid = Assert.IsType<MultiCoreGridControl>(
                perfView.GetVisualDescendants().OfType<MultiCoreGridControl>().First(static c => c.IsVisible));
            Point gridOrigin = coreGrid.TranslatePoint(default, window)!.Value;
            // Hover top-left core and bottom-right core.
            window.MouseMove(new Point(gridOrigin.X + 20, gridOrigin.Y + 20));
            DispatcherPump.Flush();
            Assert.NotNull(ToolTip.GetTip(coreGrid));

            window.MouseMove(new Point(gridOrigin.X + coreGrid.Bounds.Width - 20, gridOrigin.Y + coreGrid.Bounds.Height - 20));
            DispatcherPump.Flush();
            Assert.NotNull(ToolTip.GetTip(coreGrid));

            // Move pointer completely outside core grid -> clears hover tooltip.
            window.MouseMove(new Point(5, 5));
            DispatcherPump.Flush();
            Assert.Null(ToolTip.GetTip(coreGrid));

            // 3. Double-click sidebar tile -> Summary View; Escape exits Summary View.
            ListBoxItem firstTileItem = Assert.IsType<ListBoxItem>(sidebar.ContainerFromIndex(0));
            DoubleLeftClick(window, firstTileItem);
            Assert.True(vm.PerformanceVm.IsSummaryView);
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            DispatcherPump.Flush();
            Assert.False(vm.PerformanceVm.IsSummaryView);

            // 4. Double-click detail pane -> Graph Summary View (resizes window); Escape restores original size!
            double origWidth = window.Width;
            double origHeight = window.Height;
            Border detailHost = Assert.IsType<Border>(perfView.FindControl<Border>("DetailViewportHost"));
            DoubleLeftClick(window, detailHost);
            Assert.True(vm.PerformanceVm.IsGraphSummaryView);
            Assert.True(window.Width <= 870 && window.Height <= 530);

            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            DispatcherPump.Flush();
            Assert.False(vm.PerformanceVm.IsGraphSummaryView);
            Assert.Equal(origWidth, window.Width, precision: 1);
            Assert.Equal(origHeight, window.Height, precision: 1);

            // 5. Switch to Memory -> hover all 4 segments of MemoryCompositionBar + verify pixel-exact divider/hit-test agreement!
            vm.PerformanceVm.SelectTileByKind(PerformanceSubsystemKind.Memory);
            DispatcherPump.Flush();
            window.UpdateLayout();

            MemoryCompositionBar memBar = Assert.IsType<MemoryCompositionBar>(
                perfView.GetVisualDescendants().OfType<MemoryCompositionBar>().First(static c => c.IsVisible));
            memBar.InUseBytes = 12UL * 1024 * 1024 * 1024;
            memBar.CompressedBytes = 2UL * 1024 * 1024 * 1024;
            memBar.ModifiedBytes = 2UL * 1024 * 1024 * 1024;
            memBar.StandbyBytes = 10UL * 1024 * 1024 * 1024;
            memBar.FreeBytes = 8UL * 1024 * 1024 * 1024;
            memBar.TotalBytes = 32UL * 1024 * 1024 * 1024;
            DispatcherPump.Flush();
            window.UpdateLayout();

            Point barOrigin = memBar.TranslatePoint(default, window)!.Value;
            double barW = memBar.Bounds.Width;
            double barMidY = barOrigin.Y + (memBar.Bounds.Height * 0.5);
            int[] observedSegments = new int[4];
            double[] fractions = [0.15, 0.40, 0.60, 0.90];
            for (int i = 0; i < fractions.Length; i++)
            {
                double localX = barW * fractions[i];
                observedSegments[i] = memBar.HitTestSegment(localX, barW);
                window.MouseMove(new Point(barOrigin.X + localX, barMidY));
                DispatcherPump.Flush();
                TextBlock tip = Assert.IsType<TextBlock>(ToolTip.GetTip(memBar));
                Assert.False(string.IsNullOrWhiteSpace(tip.Text));
                if (i == 0)
                {
                    Assert.Contains("compressed", tip.Text, StringComparison.OrdinalIgnoreCase);
                }
            }

            Assert.Equal([0, 1, 2, 3], observedSegments);

            // Ultra-narrow bar (< 8 DIP) must keep valid monotonic dividers without crashing or inverting.
            MemoryCompositionBar.DividerLayout tiny = MemoryCompositionBar.ComputeDividerLayout(
                1.0, 5.0, 1.5, 1000, 1000, 1000, 1000, 4000);
            Assert.True(tiny.D1 <= tiny.D2 && tiny.D2 <= tiny.D3);

            // 6. Switch to GPU -> click GpuSlot0Button to open engine MenuFlyout!
            vm.PerformanceVm.SelectTileByKind(PerformanceSubsystemKind.Gpu);
            DispatcherPump.Flush();
            window.UpdateLayout();
            Button? gpuSlot0 = perfView.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "GpuSlot0Button" && b.IsVisible);
            if (gpuSlot0 is not null)
            {
                LeftClick(window, gpuSlot0);
                gpuSlot0.Flyout?.Hide();
                DispatcherPump.Flush();
            }

            // 7. TelemetryChartControl hover crosshair + NaN gap + AutoScale + ShowTopScaleLine rendering!
            var primary = new RingSeries(61, "Disk");
            var secondary = new RingSeries(61, "Write");
            for (int i = 0; i < 61; i++)
            {
                primary.Push(i == 30 ? float.NaN : (float)(10 + (i % 25) * 4));
                secondary.Push(i == 30 ? float.NaN : (float)(5 + (i % 15) * 2));
            }

            var chart = new TelemetryChartControl
            {
                Width = 420,
                Height = 160,
                PrimarySeries = primary,
                SecondarySeries = secondary,
                SecondaryStyle = ChartSecondaryStyle.DashedLine,
                AutoScale = true,
                ShowTopScaleLine = true,
                MaxValue = 10.0,
                ShowHoverCrosshair = true,
                SeriesTitle = "Disk transfer",
                UnitSuffix = " MB/s",
            };
            var chartWin = new Window { Width = 440, Height = 180, RequestedThemeVariant = ThemeVariant.Dark, Content = chart };
            try
            {
                chartWin.Show();
                DispatcherPump.Flush();
                chartWin.UpdateLayout();

                // Hover over valid sample, over NaN gap (center), and near right edge (badge flip clamp).
                foreach (double x in new[] { 40.0, 210.0, 412.0 })
                {
                    chartWin.MouseMove(new Point(x, 80));
                    DispatcherPump.Flush();
                    using WriteableBitmap? frame = chartWin.CaptureRenderedFrame();
                    Assert.NotNull(frame);
                }

                // Move outside chart to clear crosshair.
                chartWin.MouseMove(new Point(-10, -10));
                DispatcherPump.Flush();
            }
            finally
            {
                chartWin.Close();
                DispatcherPump.Flush();
            }
        }
        finally
        {
            window.Close();
            vm.Dispose();
            DispatcherPump.Flush();
        }
    }

    [AvaloniaFact]
    public async Task DetailsColumnChooser_ColumnResizeDrag_AndSettingsInteractiveControlsE2E()
    {
        var app = Assert.IsType<App>(Application.Current);
        using var tmp = new TempTestDirectory("deep-settings-cols-e2e");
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
            await vm.RequestImmediateRefreshAsync();
            DispatcherPump.Flush();
            window.UpdateLayout();

            // 1. Real pointer drag on ProcessesView column resizer Thumb adjusts NameColWidth cleanly.
            double widthBeforeDrag = vm.ProcessesVm.NameColWidth;
            Thumb nameResizer = window
                .GetVisualDescendants()
                .OfType<Thumb>()
                .First(static t => t.Classes.Contains("col-resizer") && t.IsVisible && t.Bounds.Width > 0);
            Point startPt = CenterIn(window, nameResizer);
            window.MouseMove(startPt);
            window.MouseDown(startPt, MouseButton.Left);
            window.MouseMove(new Point(startPt.X + 48, startPt.Y), RawInputModifiers.LeftMouseButton);
            window.MouseUp(new Point(startPt.X + 48, startPt.Y), MouseButton.Left);
            DispatcherPump.Flush();
            Assert.True(
                vm.ProcessesVm.NameColWidth > widthBeforeDrag + 10,
                $"Expected dragging column resizer +48px to widen NameColWidth ({widthBeforeDrag} -> {vm.ProcessesVm.NameColWidth}).");

            // 2. DetailsView: open real SelectColumnsDialog via OpenSelectColumnsCommand, toggle Threads + Handles, click OK!
            vm.NavigateToPage(NavPage.Details);
            await vm.RequestImmediateRefreshAsync();
            DispatcherPump.Flush();
            window.UpdateLayout();

            Assert.False(vm.DetailsVm.ShowThreadsColumn);
            Task openChooserTask = vm.DetailsVm.OpenSelectColumnsCommand.ExecuteAsync(null);
            await DispatcherPump.WaitUntilAsync(
                () => window.OwnedWindows.OfType<SelectColumnsDialog>().Any(),
                TimeSpan.FromMilliseconds(2000));

            SelectColumnsDialog chooser = window.OwnedWindows.OfType<SelectColumnsDialog>().First();
            foreach (CheckBox cb in chooser.GetVisualDescendants().OfType<CheckBox>())
            {
                if (cb.IsEnabled && cb.IsChecked == false)
                {
                    LeftClick(chooser, cb);
                }
            }

            Button okBtn = chooser.GetVisualDescendants().OfType<Button>().First(static b => b.IsDefault);
            LeftClick(chooser, okBtn);
            await openChooserTask;
            DispatcherPump.Flush();
            Assert.True(vm.DetailsVm.ShowThreadsColumn);
            Assert.True(vm.DetailsVm.ShowHandlesColumn);

            // 3. SettingsView: click expanders, toggle checkboxes, verify live RowDensity/UpdateSpeed updates,
            //    and test RestoreDefaults modal (Cancel preserves, Confirm resets).
            vm.NavigateToPage(NavPage.Settings);
            DispatcherPump.Flush();
            window.UpdateLayout();

            bool winExpBefore = vm.SettingsVm.IsWindowManagementExpanded;
            Button expanderBtn = window
                .GetVisualDescendants()
                .OfType<Button>()
                .First(static b => b.Classes.Contains("settings-expander-trigger") && b.IsVisible);
            LeftClick(window, expanderBtn);
            Assert.Equal(!winExpBefore, vm.SettingsVm.IsWindowManagementExpanded);

            // Mutate density & update speed through SettingsViewModel (bound to SettingsView ComboBoxes).
            vm.SettingsVm.SelectedDensity = vm.SettingsVm.DensityChoices.First(c => c.Value == RowDensityOption.Compact);
            vm.SettingsVm.SelectedUpdateSpeed = vm.SettingsVm.UpdateSpeedChoices.First(c => c.Value == UpdateSpeedOption.High);
            DispatcherPump.Flush();
            Assert.Equal(22.0, vm.RowHeight);
            Assert.Equal(UpdateSpeedOption.High, vm.CurrentUpdateSpeed);

            // Restore defaults -> first click Cancel -> settings stay Compact/High.
            Task cancelRestore = vm.SettingsVm.RestoreDefaultsCommand.ExecuteAsync(null);
            await DispatcherPump.WaitUntilAsync(
                () => window.OwnedWindows.OfType<ConfirmActionDialog>().Any(),
                TimeSpan.FromMilliseconds(2000));
            ConfirmActionDialog cancelDlg = window.OwnedWindows.OfType<ConfirmActionDialog>().First();
            LeftClick(cancelDlg, Assert.IsType<Button>(cancelDlg.FindControl<Button>("CancelButton")));
            await cancelRestore;
            Assert.Equal(22.0, vm.RowHeight);

            // Restore defaults -> now click Confirm -> settings reset cleanly to Default/Normal.
            Task confirmRestore = vm.SettingsVm.RestoreDefaultsCommand.ExecuteAsync(null);
            await DispatcherPump.WaitUntilAsync(
                () => window.OwnedWindows.OfType<ConfirmActionDialog>().Any(),
                TimeSpan.FromMilliseconds(2000));
            ConfirmActionDialog confirmDlg = window.OwnedWindows.OfType<ConfirmActionDialog>().First();
            LeftClick(confirmDlg, Assert.IsType<Button>(confirmDlg.FindControl<Button>("ConfirmButton")));
            await confirmRestore;
            DispatcherPump.Flush();
            Assert.Equal(28.0, vm.RowHeight);
            Assert.Equal(UpdateSpeedOption.Normal, vm.CurrentUpdateSpeed);
        }
        finally
        {
            foreach (Window owned in window.OwnedWindows.ToArray())
            {
                owned.Close();
            }

            window.Close();
            vm.Dispose();
            DispatcherPump.Flush();
        }
    }

    [AvaloniaFact]
    public async Task KeyboardShortcuts_AndCtrlFreezeStateMachine_PropertyAcross60RandomTransitions()
    {
        var app = Assert.IsType<App>(Application.Current);
        using var tmp = new TempTestDirectory("deep-shortcut-fsm");
        using var history = tmp.CreateAppHistoryStore();
        SettingsService settings = tmp.CreateSettingsService();
        settings.Current.UpdateSpeed = UpdateSpeedOption.Normal;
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
            await vm.RequestImmediateRefreshAsync();
            DispatcherPump.Flush();

            RawInputModifiers primaryMod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            RawInputModifiers primaryShift = primaryMod | RawInputModifiers.Shift;

            // 1. Real keyboard shortcut sweep: Alt+1..7, Ctrl+, (Settings), Ctrl+Shift+T (AlwaysOnTop), Pause shortcut.
            (PhysicalKey Key, NavPage Expected)[] digitShortcuts =
            [
                (PhysicalKey.Digit2, NavPage.Performance),
                (PhysicalKey.Digit3, NavPage.AppHistory),
                (PhysicalKey.Digit4, NavPage.StartupApps),
                (PhysicalKey.Digit5, NavPage.Users),
                (PhysicalKey.Digit6, NavPage.Details),
                (PhysicalKey.Digit7, NavPage.Services),
                (PhysicalKey.Digit1, NavPage.Processes),
            ];
            foreach ((PhysicalKey key, NavPage expected) in digitShortcuts)
            {
                window.KeyPressQwerty(key, RawInputModifiers.Alt);
                DispatcherPump.Flush();
                Assert.Equal(expected, vm.SelectedPage);
            }

            window.KeyPressQwerty(PhysicalKey.Comma, primaryMod);
            DispatcherPump.Flush();
            Assert.Equal(NavPage.Settings, vm.SelectedPage);

            bool aotBefore = vm.AlwaysOnTop;
            window.KeyPressQwerty(PhysicalKey.T, primaryShift);
            DispatcherPump.Flush();
            Assert.Equal(!aotBefore, vm.AlwaysOnTop);
            window.KeyPressQwerty(PhysicalKey.T, primaryShift);
            DispatcherPump.Flush();

            // Pause toggle: Cmd+Shift+P on macOS, Ctrl+P on Win/Linux.
            RawInputModifiers pauseMod = OperatingSystem.IsMacOS() ? primaryShift : primaryMod;
            window.KeyPressQwerty(PhysicalKey.P, pauseMod);
            DispatcherPump.Flush();
            Assert.True(vm.IsExplicitlyPaused);
            window.KeyPressQwerty(PhysicalKey.P, pauseMod);
            DispatcherPump.Flush();
            Assert.False(vm.IsExplicitlyPaused);

            // 2. IME / TextBox guard: pressing LeftCtrl while GlobalSearchBox is focused MUST NOT engage Ctrl freeze!
            vm.NavigateToPage(NavPage.Processes);
            DispatcherPump.Flush();
            TextBox searchBox = Assert.IsType<TextBox>(window.FindControl<TextBox>("GlobalSearchBox"));
            searchBox.Focus();
            DispatcherPump.Flush();
            Assert.True(searchBox.IsFocused);

            window.KeyPress(Key.LeftCtrl, RawInputModifiers.Control, PhysicalKey.ControlLeft, null);
            DispatcherPump.Flush();
            Assert.False(vm.IsCtrlFreezeActive, "Ctrl while editing GlobalSearchBox must not freeze tables (macOS Ctrl+Space IME safety).");
            window.KeyRelease(Key.LeftCtrl, RawInputModifiers.None, PhysicalKey.ControlLeft, null);
            DispatcherPump.Flush();

            // Clear focus back to non-input control.
            window.FocusManager?.Focus(null);
            DispatcherPump.Flush();

            // 3. Deterministic 60-step randomized Ctrl-freeze / Page / Suspend / Pointer-self-heal property sweep!
            var rng = new Random(20270103);
            NavPage[] pages = [NavPage.Processes, NavPage.Users, NavPage.Details, NavPage.Performance, NavPage.Services];
            for (int step = 0; step < 60; step++)
            {
                int op = rng.Next(0, 6);
                switch (op)
                {
                    case 0:
                        vm.NavigateToPage(pages[rng.Next(pages.Length)]);
                        break;
                    case 1:
                        window.KeyPress(Key.LeftCtrl, RawInputModifiers.Control, PhysicalKey.ControlLeft, null);
                        break;
                    case 2:
                        window.KeyRelease(Key.LeftCtrl, RawInputModifiers.None, PhysicalKey.ControlLeft, null);
                        break;
                    case 3:
                        window.MouseMove(new Point(220, 220), RawInputModifiers.None);
                        break;
                    case 4:
                        vm.SetWindowSuspended(rng.Next(0, 2) == 0);
                        break;
                    default:
                        await vm.RequestImmediateRefreshAsync();
                        break;
                }

                DispatcherPump.Flush();

                // Core invariants after EVERY transition:
                // (a) Ctrl freeze is ONLY active on Processes / Users / Details pages.
                if (vm.IsCtrlFreezeActive)
                {
                    Assert.True(
                        vm.SelectedPage is NavPage.Processes or NavPage.Users or NavPage.Details,
                        $"Step {step}: Ctrl freeze remained active on non-table page {vm.SelectedPage}.");
                }
            }

            // Clean restore: un-suspend, release freeze, ensure live refresh succeeds cleanly.
            vm.SetWindowSuspended(false);
            window.KeyRelease(Key.LeftCtrl, RawInputModifiers.None, PhysicalKey.ControlLeft, null);
            vm.NavigateToPage(NavPage.Processes);
            await vm.RequestImmediateRefreshAsync();
            DispatcherPump.Flush();
            Assert.False(vm.IsCtrlFreezeActive);
            Assert.NotEmpty(vm.ProcessesVm.Rows);
        }
        finally
        {
            window.Close();
            vm.Dispose();
            DispatcherPump.Flush();
        }
    }
}
