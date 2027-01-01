using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using CtrlShiftEsc.Managed;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Services;
using CtrlShiftEsc.UI.ViewModels;
using CtrlShiftEsc.UI.Views;
using CtrlShiftEsc.UI.Views.Controls;
using CtrlShiftEsc.UI.Views.Dialogs;
using Xunit;

namespace CtrlShiftEsc.UI.Tests;

/// <summary>
/// Full-window input-driven GUI E2E tests powered by Avalonia 12's official
/// <c>Avalonia.Headless</c> top-level mouse/keyboard simulation (<c>MouseDown</c>/<c>MouseUp</c>,
/// <c>KeyPressQwerty</c>/<c>KeyTextInput</c>) and <see cref="ControlAutomationPeer"/> UIA providers.
/// Drives real visual-tree controls rather than mutating ViewModel properties directly.
/// </summary>
[Trait("Category", "E2E")]
public sealed class HeadlessInputE2ETests
{
    private static Point GetCenterInWindow(Window window, Control control)
    {
        window.UpdateLayout();
        DispatcherPump.Flush();
        Point? center = control.TranslatePoint(new Point(control.Bounds.Width * 0.5, control.Bounds.Height * 0.5), window);
        Assert.True(center.HasValue, $"Control '{control.Name ?? control.GetType().Name}' is not attached to MainWindow visual tree.");
        Assert.True(control.Bounds.Width > 0 && control.Bounds.Height > 0, $"Control '{control.Name ?? control.GetType().Name}' has zero bounds.");
        return center!.Value;
    }

    private static void ClickControl(Window window, Control control)
    {
        Point pt = GetCenterInWindow(window, control);
        window.MouseMove(pt);
        window.MouseDown(pt, MouseButton.Left);
        window.MouseUp(pt, MouseButton.Left);
        DispatcherPump.Flush();
        window.UpdateLayout();
    }

    [AvaloniaFact]
    public async Task RealInputE2E_NavRailClicksKeyboardShortcutsSearchCtrlFreezeAndColumnHeaderSort()
    {
        var app = Assert.IsType<App>(Application.Current);
        using var temp = new TempTestDirectory("headless-input-e2e");
        using var history = temp.CreateAppHistoryStore();
        SettingsService settings = temp.CreateSettingsService();
        settings.Current.UpdateSpeed = UpdateSpeedOption.Normal;
        settings.Current.NavPaneExpanded = true;
        settings.Save();

        using var fixture = FixtureLocator.CreateSyntheticFixtureClient();
        SystemSnapshot snap = await fixture.SampleAsync(SamplingMask.All, TestContext.Current.CancellationToken);
        using var client = new SteppingSnapshotClient(snap.Capabilities, (_, _) => snap);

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
        window.UpdateLayout();

        try
        {
            await vm.RequestImmediateRefreshAsync();
            DispatcherPump.Flush();
            window.UpdateLayout();
            Assert.True(vm.ProcessesVm.Rows.Count > 0);

            // 1. Click EVERY NavRailView button by real rendered coordinates (hit-testing + XAML command binding).
            NavRailView navRail = Assert.IsType<NavRailView>(window.FindControl<NavRailView>("PersistentNavRail"));
            NavPage[] expectedPages =
            [
                NavPage.Performance,
                NavPage.AppHistory,
                NavPage.StartupApps,
                NavPage.Users,
                NavPage.Details,
                NavPage.Services,
                NavPage.Settings,
                NavPage.Processes,
            ];

            foreach (NavPage targetPage in expectedPages)
            {
                Button navBtn = navRail
                    .GetVisualDescendants()
                    .OfType<Button>()
                    .First(b => b.Classes.Contains("nav-item") &&
                                b.CommandParameter is NavPage p &&
                                p == targetPage);

                ClickControl(window, navBtn);
                Assert.Equal(targetPage, vm.SelectedPage);
            }

            // 2. Click real hamburger toggle button -> collapses & re-expands NavPane.
            Button hamburger = navRail
                .GetVisualDescendants()
                .OfType<Button>()
                .First(static b => b.Classes.Contains("nav-toggle") && b.IsVisible);
            Assert.True(vm.IsNavPaneExpanded);
            ClickControl(window, hamburger);
            Assert.False(vm.IsNavPaneExpanded);
            ClickControl(window, hamburger);
            Assert.True(vm.IsNavPaneExpanded);

            // 3. Real Ctrl+F / Cmd+F focuses GlobalSearchBox -> KeyTextInput filters to 0 rows -> Escape restores!
            RawInputModifiers primaryMod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            TextBox searchBox = Assert.IsType<TextBox>(window.FindControl<TextBox>("GlobalSearchBox"));

            window.KeyPressQwerty(PhysicalKey.F, primaryMod);
            DispatcherPump.Flush();
            Assert.True(searchBox.IsFocused, "Ctrl+F / Cmd+F must focus GlobalSearchBox.");

            window.KeyTextInput("__no_such_e2e_proc__");
            DispatcherPump.Flush();
            Assert.Equal("__no_such_e2e_proc__", searchBox.Text);

            await DispatcherPump.WaitUntilAsync(() => vm.ProcessesVm.Rows.Count == 0, TimeSpan.FromMilliseconds(2500));
            Assert.Empty(vm.ProcessesVm.Rows);
            Assert.True(vm.ProcessesVm.IsEmptySearchResult);

            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            DispatcherPump.Flush();
            await DispatcherPump.WaitUntilAsync(() => vm.ProcessesVm.Rows.Count > 0, TimeSpan.FromMilliseconds(2500));
            Assert.NotEmpty(vm.ProcessesVm.Rows);
            Assert.Equal(string.Empty, vm.SearchQuery);

            // 4. Clear search focus by clicking non-input area, then hold LeftCtrl -> freeze -> release -> unfreeze.
            ClickControl(window, navRail);
            Assert.False(searchBox.IsFocused);

            window.KeyPress(Key.LeftCtrl, RawInputModifiers.Control, PhysicalKey.ControlLeft, null);
            DispatcherPump.Flush();
            Assert.True(vm.IsCtrlFreezeActive, "Holding LeftCtrl on Processes page must engage Ctrl freeze.");

            window.KeyRelease(Key.LeftCtrl, RawInputModifiers.None, PhysicalKey.ControlLeft, null);
            DispatcherPump.Flush();
            Assert.False(vm.IsCtrlFreezeActive, "Releasing LeftCtrl must disengage Ctrl freeze.");

            // Self-heal when OS swallows KeyUp(LeftCtrl) and subsequent pointer move lacks Control modifier.
            window.KeyPress(Key.LeftCtrl, RawInputModifiers.Control, PhysicalKey.ControlLeft, null);
            DispatcherPump.Flush();
            Assert.True(vm.IsCtrlFreezeActive);
            window.MouseMove(new Point(300, 300), RawInputModifiers.None);
            DispatcherPump.Flush();
            Assert.False(vm.IsCtrlFreezeActive, "Pointer move without Control modifier must self-heal stuck Ctrl freeze.");

            // 5. Real F5 key press triggers an immediate telemetry refresh.
            int callsBeforeF5 = client.CallCount;
            window.KeyPressQwerty(PhysicalKey.F5, RawInputModifiers.None);
            await DispatcherPump.WaitUntilAsync(() => client.CallCount > callsBeforeF5, TimeSpan.FromMilliseconds(2000));
            Assert.True(client.CallCount > callsBeforeF5, "F5 shortcut must trigger an immediate refresh.");

            // 6. Click actual Memory column header Button in ProcessesView -> sorts by Memory and toggles direction.
            Button memHeader = window
                .GetVisualDescendants()
                .OfType<Button>()
                .First(static b => b.Classes.Contains("col-header") &&
                                   string.Equals(b.CommandParameter as string, "Memory", StringComparison.Ordinal));
            ClickControl(window, memHeader);
            Assert.Equal("Memory", vm.ProcessesVm.SortColumn);
            bool firstDir = vm.ProcessesVm.SortDescending;
            ClickControl(window, memHeader);
            Assert.Equal("Memory", vm.ProcessesVm.SortColumn);
            Assert.Equal(!firstDir, vm.ProcessesVm.SortDescending);
        }
        finally
        {
            window.Close();
            vm.Dispose();
            DispatcherPump.Flush();
        }
    }

    [AvaloniaFact]
    public async Task RealInputE2E_TreeChevronClick_AutomationPeers_AndModalRunNewTaskButton()
    {
        var app = Assert.IsType<App>(Application.Current);
        using var temp = new TempTestDirectory("headless-input-peers");
        using var history = temp.CreateAppHistoryStore();
        SettingsService settings = temp.CreateSettingsService();
        settings.Current.UpdateSpeed = UpdateSpeedOption.Paused;
        settings.Save();

        using var fixture = FixtureLocator.CreateSyntheticFixtureClient();
        SystemSnapshot baseSnap = await fixture.SampleAsync(SamplingMask.All, TestContext.Current.CancellationToken);
        ProcessInfo proto = baseSnap.Processes[0];

        // Guarantee at least one expandable multi-process group at the top of the table.
        ProcessInfo g1 = proto with { Pid = 9001, StartTimeNs = 101, Name = "AlphaApp", DisplayName = "AlphaApp", GroupKey = "AlphaApp.app", Tier = ProcessTier.App };
        ProcessInfo g2 = proto with { Pid = 9002, StartTimeNs = 102, Name = "AlphaApp Helper", DisplayName = "AlphaApp Helper", GroupKey = "AlphaApp.app", Tier = ProcessTier.App };
        SystemSnapshot snap = baseSnap with { Processes = [g1, g2] };

        using var client = new SteppingSnapshotClient(snap.Capabilities, (_, _) => snap);
        MainWindow window = app.InitializeForHeadless(
            client,
            settings,
            history,
            new AppLaunchOptions(
                InitialPage: "processes",
                ThemeOverride: "light",
                LanguageOverride: "en",
                WindowWidth: 1180,
                WindowHeight: 740));
        MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(window.DataContext);

        window.Show();
        DispatcherPump.Flush();
        window.UpdateLayout();

        try
        {
            await vm.RequestImmediateRefreshAsync();
            DispatcherPump.Flush();
            window.UpdateLayout();

            // 1. Click real rendered tree-chevron button on the expandable AppGroup row -> children expand & collapse.
            int rowsCollapsed = vm.ProcessesVm.Rows.Count;
            Button chevron = window
                .GetVisualDescendants()
                .OfType<Button>()
                .First(static b => b.Classes.Contains("tree-chevron") && b.IsVisible && b.Bounds.Width > 0);
            ClickControl(window, chevron);
            Assert.True(vm.ProcessesVm.Rows.Count > rowsCollapsed, "Clicking tree-chevron must expand group children.");

            // Click same chevron again to collapse.
            Button expandedChevron = window
                .GetVisualDescendants()
                .OfType<Button>()
                .First(static b => b.Classes.Contains("tree-chevron") && b.IsVisible && b.Bounds.Width > 0);
            ClickControl(window, expandedChevron);
            Assert.Equal(rowsCollapsed, vm.ProcessesVm.Rows.Count);

            // 2. Verify Avalonia ControlAutomationPeer (UIA / AX / AT-SPI provider layer) on NavRail & SearchBox.
            NavRailView navRail = Assert.IsType<NavRailView>(window.FindControl<NavRailView>("PersistentNavRail"));
            Button settingsNavBtn = Assert.IsType<Button>(navRail.FindControl<Button>("SettingsNavButton"));
            AutomationPeer navPeer = ControlAutomationPeer.CreatePeerForElement(settingsNavBtn);
            IInvokeProvider invokeProvider = Assert.IsAssignableFrom<IInvokeProvider>(navPeer.GetProvider<IInvokeProvider>());
            invokeProvider.Invoke();
            DispatcherPump.Flush();
            Assert.Equal(NavPage.Settings, vm.SelectedPage);

            // Invoke back to Processes via AutomationPeer
            Button procNavBtn = navRail
                .GetVisualDescendants()
                .OfType<Button>()
                .First(static b => b.Classes.Contains("nav-item") && b.CommandParameter is NavPage p && p == NavPage.Processes);
            Assert.IsAssignableFrom<IInvokeProvider>(
                ControlAutomationPeer.CreatePeerForElement(procNavBtn).GetProvider<IInvokeProvider>())
                .Invoke();
            DispatcherPump.Flush();
            Assert.Equal(NavPage.Processes, vm.SelectedPage);

            // GlobalSearchBox exposes IValueProvider with non-empty accessible name.
            TextBox searchBox = Assert.IsType<TextBox>(window.FindControl<TextBox>("GlobalSearchBox"));
            AutomationPeer searchPeer = ControlAutomationPeer.CreatePeerForElement(searchBox);
            IValueProvider valueProvider = Assert.IsAssignableFrom<IValueProvider>(searchPeer.GetProvider<IValueProvider>());
            valueProvider.SetValue("AlphaApp");
            DispatcherPump.Flush();
            Assert.Equal("AlphaApp", searchBox.Text);
            valueProvider.SetValue(string.Empty);
            DispatcherPump.Flush();

            // 3. Click real "Run new task" button in ProcessesView command bar -> real RunNewTaskDialog opens and closes cleanly!
            Button runTaskBtn = window
                .GetVisualDescendants()
                .OfType<Button>()
                .First(static b => b.Classes.Contains("command-btn") && b.IsVisible && b.IsEnabled);

            ClickControl(window, runTaskBtn);
            await DispatcherPump.WaitUntilAsync(
                () => window.OwnedWindows.OfType<RunNewTaskDialog>().Any(),
                TimeSpan.FromMilliseconds(2000));
            Assert.True(window.OwnedWindows.OfType<RunNewTaskDialog>().Any(), "Clicking 'Run new task' command-bar button must open RunNewTaskDialog.");

            RunNewTaskDialog runDlg = window.OwnedWindows.OfType<RunNewTaskDialog>().First();
            Button cancelBtn = Assert.IsType<Button>(runDlg.FindControl<Button>("CancelButton"));
            ClickControl(runDlg, cancelBtn);
            await DispatcherPump.WaitUntilAsync(
                () => !window.OwnedWindows.OfType<RunNewTaskDialog>().Any(),
                TimeSpan.FromMilliseconds(2000));
            Assert.False(window.OwnedWindows.OfType<RunNewTaskDialog>().Any(), "Clicking CancelButton must close RunNewTaskDialog.");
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
}
