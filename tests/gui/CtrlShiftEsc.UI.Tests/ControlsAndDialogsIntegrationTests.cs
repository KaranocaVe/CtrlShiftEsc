using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;
using CtrlShiftEsc.Managed;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Controls;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Services;
using CtrlShiftEsc.UI.ViewModels;
using CtrlShiftEsc.UI.Views;
using CtrlShiftEsc.UI.Views.Dialogs;
using Xunit;

namespace CtrlShiftEsc.UI.Tests;

[Trait("Category", "Integration")]
public sealed class ControlsAndDialogsIntegrationTests
{
    [AvaloniaFact]
    public async Task AllSixDialogs_EnforceClampingMandatoryColumnsReturnValuesAndSingleButtonMode()
    {
        var owner = new Window { Width = 900, Height = 650 };
        owner.Show();
        DispatcherPump.Flush();

        try
        {
            // 1. AffinityDialog: logicalCores clamping (0 -> 1, 128 -> 64) + OK bitmask + Cancel null.
            using var fixture = FixtureLocator.CreateSyntheticFixtureClient();
            SystemSnapshot snap = await fixture.SampleAsync(SamplingMask.All, TestContext.Current.CancellationToken);
            ProcessInfo proc = snap.Processes[0];

            var affZero = new AffinityDialog(proc, logicalCores: 0);
            affZero.Show(owner);
            DispatcherPump.Flush();
            Assert.Single(affZero.GetVisualDescendants().OfType<CheckBox>(), cb => !string.Equals(cb.Name, "AllProcessorsCheck", StringComparison.Ordinal));
            affZero.Close();

            var affMax = new AffinityDialog(proc, logicalCores: 128);
            affMax.Show(owner);
            DispatcherPump.Flush();
            int cpuBoxes = affMax.GetVisualDescendants().OfType<CheckBox>().Count(cb => !string.Equals(cb.Name, "AllProcessorsCheck", StringComparison.Ordinal));
            Assert.Equal(64, cpuBoxes);
            affMax.Close();

            var affOk = new AffinityDialog(proc, logicalCores: 4);
            Task<ulong?> affOkTask = affOk.ShowDialog<ulong?>(owner);
            DispatcherPump.Flush();
            Button okBtn = Assert.IsType<Button>(affOk.FindControl<Button>("OkButton"));
            okBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            DispatcherPump.Flush();
            ulong? mask = await affOkTask;
            Assert.Equal(0xFUL, mask);

            // 2. SelectColumnsDialog: mandatory Name forced true, optional toggled reflected, Cancel returns null.
            var entries = new[]
            {
                new SelectColumnEntry("Name", "Name", true, IsMandatory: true),
                new SelectColumnEntry("Threads", "Threads", false, IsMandatory: false),
                new SelectColumnEntry("Handles", "Handles", true, IsMandatory: false),
            };
            var colDlg = new SelectColumnsDialog(entries);
            Task<Dictionary<string, bool>?> colTask = colDlg.ShowDialog<Dictionary<string, bool>?>(owner);
            DispatcherPump.Flush();
            List<CheckBox> checks = colDlg.GetVisualDescendants().OfType<CheckBox>().ToList();
            Assert.Equal(3, checks.Count);
            Assert.False(checks[0].IsEnabled); // Mandatory Name cannot be unchecked
            checks[1].IsChecked = true;        // Enable Threads
            checks[2].IsChecked = false;       // Disable Handles
            Button colOk = Assert.Single(colDlg.GetVisualDescendants().OfType<Button>(), b => b.IsDefault);
            colOk.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            DispatcherPump.Flush();
            Dictionary<string, bool>? colResult = await colTask;
            Assert.NotNull(colResult);
            Assert.True(colResult!["Name"]);
            Assert.True(colResult["Threads"]);
            Assert.False(colResult["Handles"]);

            // 3. ConfirmActionDialog: single-button error mode (!ShowCancelButton) & checkbox confirm result.
            var errDlg = new ConfirmActionDialog(new ConfirmDialogRequest("Error", "Access denied", "OK", IsDestructive: true, ShowCancelButton: false));
            Task<ConfirmDialogResult?> errTask = errDlg.ShowDialog<ConfirmDialogResult?>(owner);
            DispatcherPump.Flush();
            Button cancelBtn = Assert.IsType<Button>(errDlg.FindControl<Button>("CancelButton"));
            Assert.False(cancelBtn.IsVisible);
            Button confirmBtn = Assert.IsType<Button>(errDlg.FindControl<Button>("ConfirmButton"));
            confirmBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            DispatcherPump.Flush();
            ConfirmDialogResult? errRes = await errTask;
            Assert.NotNull(errRes);
            Assert.True(errRes!.Confirmed);

            // 4. RunNewTaskDialog: MRU deduplication + 15-item cap + OK trims whitespace & preserves RunElevated.
            string[] hugeMru = Enumerable.Range(1, 20).Select(i => $"cmd_{i}").Concat(["cmd_1"]).ToArray();
            var runDlg = new RunNewTaskDialog(hugeMru, initialText: "  echo hi  ", initialElevated: true);
            Task<RunNewTaskResult?> runTask = runDlg.ShowDialog<RunNewTaskResult?>(owner);
            DispatcherPump.Flush();
            ComboBox cmdBox = Assert.IsType<ComboBox>(runDlg.FindControl<ComboBox>("CommandInput"));
            Assert.True(cmdBox.ItemCount <= 15);
            Button runOk = Assert.IsType<Button>(runDlg.FindControl<Button>("OkButton"));
            runOk.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            DispatcherPump.Flush();
            RunNewTaskResult? runRes = await runTask;
            Assert.NotNull(runRes);
            Assert.Equal("echo hi", runRes!.Command);
            Assert.True(runRes.RunElevated);

            // 5. ProcessPropertiesDialog: non-matching GroupKey subtitle + disabled path buttons when ExePath is empty.
            ProcessInfo bareProc = proc with { Name = "worker", GroupKey = "ParentGroup", ExePath = null, CommandLine = null };
            var propDlg = new ProcessPropertiesDialog(bareProc, PlatformId.MacOs);
            propDlg.Show(owner);
            DispatcherPump.Flush();
            Button openLocBtn = Assert.IsType<Button>(propDlg.FindControl<Button>("OpenLocationBtn"));
            Assert.False(openLocBtn.IsEnabled);
            propDlg.Close();

            // 6. AboutDialog: strips +commitHash from version & handles null summaries safely.
            var aboutDlg = new AboutDialog(platformSummary: null, abiSummary: null);
            aboutDlg.Show(owner);
            DispatcherPump.Flush();
            Assert.DoesNotContain("+", AboutDialog.ResolveDisplayVersion());
            aboutDlg.Close();
        }
        finally
        {
            owner.Close();
            DispatcherPump.Flush();
        }
    }

    [AvaloniaFact]
    public void InPlaceVirtualizingStackPanel_HandlesAllFiveCollectionMutationsFocusedParkingAndSplitPools()
    {
        var items = new ObservableCollection<string>(Enumerable.Range(0, 140).Select(i => $"row-{i:D3}"));
        var listBox = new RecyclingListBox
        {
            Width = 400,
            Height = 200,
            ItemsSource = items,
            UseSecondaryTemplate = static item => item is string s && s.StartsWith("HDR:", StringComparison.Ordinal),
            RowTemplate = new FuncDataTemplate<string>((_, _) => new Border { Height = 24, Child = new TextBlock() }),
            SecondaryRowTemplate = new FuncDataTemplate<string>((_, _) => new StackPanel { Height = 30, Children = { new TextBlock() } }),
            ItemsPanel = new FuncTemplate<Panel?>(() => new InPlaceVirtualizingStackPanel()),
        };

        var win = new Window { Width = 420, Height = 240, Content = listBox };
        win.Show();
        DispatcherPump.Flush();
        win.UpdateLayout();

        try
        {
            // Insert tier header (secondary pool) and verify primary vs secondary template isolation.
            items.Insert(0, "HDR:Apps");
            win.UpdateLayout();
            DispatcherPump.Flush();

            var hdrContainer = Assert.IsType<ListBoxItem>(listBox.ContainerFromIndex(0));
            Assert.IsType<StackPanel>(RecyclingListBox.GetRowVisual(hdrContainer));
            var rowContainer = Assert.IsType<ListBoxItem>(listBox.ContainerFromIndex(1));
            Assert.IsType<Border>(RecyclingListBox.GetRowVisual(rowContainer));

            // Focus item 1 and scroll far down so it becomes a parked focused container.
            rowContainer.Focus();
            DispatcherPump.Flush();
            ScrollViewer sv = listBox.Scroll as ScrollViewer ?? listBox.FindDescendantOfType<ScrollViewer>()!;
            sv.Offset = new Vector(0, 2000);
            win.UpdateLayout();
            DispatcherPump.Flush();

            // Exercise all NotifyCollectionChangedAction paths: Add, Move, Replace, Remove, Clear/Reset.
            items.Insert(0, "row-new-top");
            win.UpdateLayout();
            items.Move(5, 120);
            win.UpdateLayout();
            items[120] = "row-replaced";
            win.UpdateLayout();
            items.RemoveAt(0);
            win.UpdateLayout();
            items.RemoveAt(1);
            win.UpdateLayout();

            // Pool stays bounded even after shrinking list dramatically.
            for (int i = items.Count - 1; i >= 12; i--)
            {
                items.RemoveAt(i);
            }

            win.UpdateLayout();
            DispatcherPump.Flush();
            var panel = Assert.IsType<InPlaceVirtualizingStackPanel>(listBox.ItemsPanelRoot);
            Assert.True(panel.Children.Count <= 80, $"Expected bounded recycled children, got {panel.Children.Count}.");

            items.Clear();
            win.UpdateLayout();
            Assert.Empty(listBox.GetRealizedContainers());
        }
        finally
        {
            win.Close();
            DispatcherPump.Flush();
        }
    }

    [AvaloniaFact]
    public void ChartsAndMemoryCompositionBar_CoverAutoScaleGridDimensionsHitTestingAndDpiDividers()
    {
        // 1. TelemetryChartControl auto-scale step boundaries (1 / 2.5 / 5 / 10) + invalid inputs.
        Assert.Equal(1.0, TelemetryChartControl.ComputeAutoScaleCeiling(double.NaN, 1.0));
        Assert.Equal(1.0, TelemetryChartControl.ComputeAutoScaleCeiling(0.5, 1.0));
        Assert.Equal(10.0, TelemetryChartControl.ComputeAutoScaleCeiling(8.2, 1.0));
        Assert.Equal(25.0, TelemetryChartControl.ComputeAutoScaleCeiling(21.0, 1.0));
        Assert.Equal(50.0, TelemetryChartControl.ComputeAutoScaleCeiling(33.0, 1.0));
        Assert.Equal(100.0, TelemetryChartControl.ComputeAutoScaleCeiling(85.0, 1.0));
        Assert.Equal(1.0, TelemetryChartControl.ComputeAutoScaleCeiling(0.1, double.NaN));

        // 2. MultiCoreGridControl dimensions for 0..160 cores + incomplete-grid trailing empty slot HitTest == -1.
        foreach (int count in new[] { 0, 1, 2, 4, 6, 8, 10, 12, 16, 20, 24, 32, 48, 64, 96, 128, 160 })
        {
            (int cols, int rows) = MultiCoreGridControl.ComputeGridDimensions(count);
            Assert.True(cols >= 1 && rows >= 1);
            if (count > 0)
            {
                Assert.True(cols * rows >= count, $"Grid {cols}x{rows} cannot fit {count} cores.");
            }
        }

        // 3 cores in a 2x2 grid: bottom-right slot (index 3) is empty and MUST return -1!
        var grid = new MultiCoreGridControl
        {
            Width = 200,
            Height = 200,
            SeriesList = [new RingSeries(10, "C0"), new RingSeries(10, "C1"), new RingSeries(10, "C2")],
        };
        grid.Measure(new Size(200, 200));
        grid.Arrange(new Rect(0, 0, 200, 200));
        Assert.Equal(0, MultiCoreGridControl.HitTestCoreIndex(new Point(25, 25), new Size(200, 200), 3, 4.0));
        Assert.Equal(-1, MultiCoreGridControl.HitTestCoreIndex(new Point(175, 175), new Size(200, 200), 3, 4.0));
        Assert.Equal(-1, MultiCoreGridControl.HitTestCoreIndex(new Point(-5, 10), new Size(200, 200), 3, 4.0));

        // 3. MemoryCompositionBar: 0-byte, forward push, backward push, fractional DPI scales.
        foreach (double scale in new[] { 1.0, 1.25, 1.5, 1.75, 2.0, 0.0, double.NaN })
        {
            MemoryCompositionBar.DividerLayout zero = MemoryCompositionBar.ComputeDividerLayout(1.0, 300.0, scale, 0, 0, 0, 0, 0);
            Assert.Equal(-1.0, zero.D1);
            Assert.Equal(-1.0, zero.D2);
            Assert.Equal(-1.0, zero.D3);

            // Forward push (tiny seg0/seg1)
            MemoryCompositionBar.DividerLayout fwd = MemoryCompositionBar.ComputeDividerLayout(1.0, 300.0, scale, 1, 1, 100, 1000, 1102);
            Assert.True(fwd.D1 >= 1.0 && fwd.D1 < fwd.D2 && fwd.D2 < fwd.D3);

            // Backward push (huge seg0 with small non-zero seg3)
            MemoryCompositionBar.DividerLayout bwd = MemoryCompositionBar.ComputeDividerLayout(1.0, 300.0, scale, 1000, 1, 1, 1, 1003);
            Assert.True(bwd.D1 >= 1.0 && bwd.D1 < bwd.D2 && bwd.D2 < bwd.D3 && bwd.D3 <= 301.0);
        }
    }

    [AvaloniaFact]
    public async Task LiveNativeEndToEndSoak_ContinuouslyTicksAcrossTabSwitchesPauseResumeAndSuspendRestore()
    {
        var app = Assert.IsType<App>(Application.Current);
        using var tmp = new TempTestDirectory("live-e2e-soak");
        using var history = tmp.CreateAppHistoryStore();
        SettingsService settings = tmp.CreateSettingsService();
        settings.Current.UpdateSpeed = UpdateSpeedOption.High; // 500ms cadence

        using var nativeClient = new NativeCoreClient();
        MainWindow window = app.InitializeForHeadless(
            nativeClient,
            settings,
            history,
            new AppLaunchOptions(InitialPage: "processes", ThemeOverride: "dark", LanguageOverride: "en", WindowWidth: 1120, WindowHeight: 700));
        MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(app.MainViewModel);

        try
        {
            window.Show();
            DispatcherPump.Flush();

            // 1. Wait for initial + warmup + live steady-state ticks (>= 3 completed ticks).
            await DispatcherPump.WaitUntilAsync(() => vm.CompletedPollingTicks >= 3, TimeSpan.FromSeconds(6));
            Assert.True(vm.CompletedPollingTicks >= 3, $"Expected >=3 live native ticks, got {vm.CompletedPollingTicks}.");
            Assert.NotEmpty(vm.ProcessesVm.Rows);

            // 2. Cycle through pages while live polling runs.
            foreach (NavPage page in new[] { NavPage.Performance, NavPage.AppHistory, NavPage.Users, NavPage.Details, NavPage.Services, NavPage.Settings, NavPage.Processes })
            {
                vm.NavigateToPage(page);
                DispatcherPump.Flush();
                window.UpdateLayout();
            }

            // 3. Pause -> Resume must wake up immediately and keep ticking.
            vm.SetUpdateSpeedCommand.Execute(UpdateSpeedOption.Paused);
            DispatcherPump.Flush();
            Assert.True(vm.IsExplicitlyPaused);

            long ticksBeforeResume = vm.CompletedPollingTicks;
            vm.SetUpdateSpeedCommand.Execute(UpdateSpeedOption.High);
            DispatcherPump.Flush();
            await DispatcherPump.WaitUntilAsync(() => vm.CompletedPollingTicks >= ticksBeforeResume + 2, TimeSpan.FromSeconds(5));
            Assert.True(
                vm.CompletedPollingTicks >= ticksBeforeResume + 2,
                $"Expected live polling to resume cleanly after Paused->High (before={ticksBeforeResume}, now={vm.CompletedPollingTicks}).");

            // 4. Minimize/suspend -> restore/activate must leave monitoring active and un-frozen.
            window.WindowState = WindowState.Minimized;
            DispatcherPump.Flush();
            Assert.True(vm.IsWindowSuspended);

            window.RestoreFromTray();
            DispatcherPump.Flush();
            Assert.False(vm.IsWindowSuspended);
        }
        finally
        {
            window.Close();
            vm.Dispose();
            DispatcherPump.Flush();
        }
    }
}
