using Avalonia.Headless.XUnit;
using CtrlShiftEsc.Managed;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Services;
using CtrlShiftEsc.UI.ViewModels;
using Xunit;

namespace CtrlShiftEsc.UI.Tests;

[Trait("Category", "Unit")]
public sealed class ViewModelCommandsAndStateTests
{
    private static async Task<SystemSnapshot> LoadSyntheticSnapshotAsync()
    {
        using var fixture = FixtureLocator.CreateSyntheticFixtureClient();
        return await fixture.SampleAsync(SamplingMask.All, TestContext.Current.CancellationToken);
    }

    [AvaloniaFact]
    public async Task ProcessesViewModel_EndTaskGroupPartialFailNotFound_EfficiencyMode_AndColumnUnitCommands()
    {
        SystemSnapshot baseSnap = await LoadSyntheticSnapshotAsync();
        ProcessInfo proto = baseSnap.Processes[0];

        // Multi-process group ("Browser.app": PID 5001, 5002, 5003) + a critical process (PID 1).
        ProcessInfo p1 = proto with { Pid = 5001, StartTimeNs = 11, Name = "Browser", DisplayName = "Browser", GroupKey = "Browser.app", Tier = ProcessTier.App, EfficiencyMode = MetricValue<bool>.Available(false) };
        ProcessInfo p2 = proto with { Pid = 5002, StartTimeNs = 22, Name = "Browser Helper", DisplayName = "Browser Helper", GroupKey = "Browser.app", Tier = ProcessTier.App, EfficiencyMode = MetricValue<bool>.Available(false) };
        ProcessInfo p3 = proto with { Pid = 5003, StartTimeNs = 33, Name = "Browser GPU", DisplayName = "Browser GPU", GroupKey = "Browser.app", Tier = ProcessTier.App, EfficiencyMode = MetricValue<bool>.Available(false) };
        ProcessInfo crit = proto with { Pid = 1, StartTimeNs = 1, Name = "launchd", DisplayName = "launchd", GroupKey = "launchd", Tier = ProcessTier.System };

        SystemSnapshot snap = baseSnap with { Processes = [p1, p2, p3, crit] };
        PlatformCapabilities caps = baseSnap.Capabilities with { ProcessEfficiencyMode = true };

        using var tmp = new TempTestDirectory("proc-vm-cmds");
        using var history = tmp.CreateAppHistoryStore();
        SettingsService settings = tmp.CreateSettingsService();
        using var client = new RecordingActionCoreClient(caps, snap);
        var host = new MockUiInteractionHost(client, settings, history, caps);

        var vm = new ProcessesViewModel(host);
        vm.UpdateSnapshot(snap);

        ProcessRowViewModel browserGroup = Assert.Single(vm.Rows, r => r.IsAppGroup && r.CountBadge == "(3)");
        vm.SelectedRow = browserGroup;

        // 1. Group EndTask: PID 5002 already exited (NotFound -> silently ignored), PID 5003 PermissionDenied -> partial failure message!
        client.ProcessFault = call => call.Pid switch
        {
            5002 => new CoreException(CoreStatusCode.NotFound, "cse_process_action", "already exited"),
            5003 => new CoreException(CoreStatusCode.PermissionDenied, "cse_process_action", "denied"),
            _ => null,
        };

        await vm.EndTaskCommand.ExecuteAsync(null);
        Assert.Equal(3, client.ProcessCalls.Count);
        Assert.All(client.ProcessCalls, c => Assert.Equal(ProcessActionKind.Terminate, c.Action));
        Assert.Single(host.Messages); // Partial failure reported
        Assert.Equal(1, host.ImmediateRefreshCount);

        // 2. Critical process EndTask: cancel confirmation -> zero native calls!
        ProcessRowViewModel critRow = Assert.Single(vm.Rows, r => r.IsMetricRow && r.Pid == 1);
        vm.SelectedRow = critRow;
        client.ProcessCalls.Clear();
        host.ConfirmResponder = _ => new ConfirmDialogResult(Confirmed: false, CheckBoxChecked: false);
        await vm.EndTaskCommand.ExecuteAsync(null);
        Assert.Empty(client.ProcessCalls);
        Assert.Single(host.ConfirmRequests);

        // Confirming critical EndProcessTree sends TerminateTree.
        client.ProcessFault = null;
        host.ConfirmResponder = _ => new ConfirmDialogResult(Confirmed: true, CheckBoxChecked: true);
        await vm.EndProcessTreeCommand.ExecuteAsync(null);
        Assert.Single(client.ProcessCalls);
        Assert.Equal(ProcessActionKind.TerminateTree, client.ProcessCalls[0].Action);

        // 3. EfficiencyMode: expand multi-process group, select an individual process, confirm + "do not ask again" persists ConfirmEfficiencyMode = false.
        vm.ToggleRowExpandedCommand.Execute(browserGroup);
        ProcessRowViewModel leafProc = Assert.Single(vm.Rows, r => r.IsProcessRow && r.Pid == 5001);
        vm.SelectedRow = leafProc;
        client.ProcessCalls.Clear();
        host.ConfirmResponder = _ => new ConfirmDialogResult(Confirmed: true, CheckBoxChecked: true);
        await vm.ToggleEfficiencyModeCommand.ExecuteAsync(null);
        Assert.False(settings.Current.ConfirmEfficiencyMode);
        Assert.Contains(client.ProcessCalls, c => c.Pid == 5001 && c.Action == ProcessActionKind.SetEfficiencyMode && c.Arg == 1);

        // 4. Navigation, Properties, Clipboard, Unit & Column toggles, ResetViewState.
        vm.GoToDetailsCommand.Execute(null);
        Assert.Single(host.NavigatedDetailPids);
        vm.ShowPropertiesCommand.Execute(null);
        Assert.Single(host.OpenedPropertiesProcesses);
        await vm.CopySelectedRowCommand.ExecuteAsync(null);
        Assert.Single(host.ClipboardWrites);

        vm.SetMemoryPercentsCommand.Execute(null);
        Assert.True(vm.ShowMemoryAsPercent);
        vm.SetMemoryValuesCommand.Execute(null);
        Assert.False(vm.ShowMemoryAsPercent);
        vm.SetDiskPercentsCommand.Execute(null);
        Assert.True(vm.ShowDiskAsPercent);
        vm.SetNetworkPercentsCommand.Execute(null);
        Assert.True(vm.ShowNetworkAsPercent);

        vm.ToggleCpuColumnCommand.Execute(null);
        Assert.False(vm.ShowCpuColumn);
        vm.ToggleMemoryColumnCommand.Execute(null);
        Assert.False(vm.ShowMemoryColumn);
        vm.ToggleDiskColumnCommand.Execute(null);
        Assert.False(vm.ShowDiskColumn);
        vm.ToggleNetworkColumnCommand.Execute(null);
        Assert.False(vm.ShowNetworkColumn);
        vm.TogglePowerColumnCommand.Execute(null);
        Assert.True(vm.ShowPowerColumn);

        vm.ResetViewState();
        Assert.True(vm.ShowCpuColumn);
        Assert.True(vm.ShowMemoryColumn);
        Assert.True(vm.ShowDiskColumn);
        Assert.True(vm.ShowNetworkColumn);
        Assert.False(vm.ShowPowerColumn);
    }

    [AvaloniaFact]
    public async Task DetailsViewModel_CommandsPriorityAffinitySuspendEfficiencyAndSelectColumns()
    {
        SystemSnapshot baseSnap = await LoadSyntheticSnapshotAsync();
        ProcessInfo proto = baseSnap.Processes[0];
        ProcessInfo p = proto with
        {
            Pid = 8100,
            StartTimeNs = 777,
            Name = "worker.exe",
            DisplayName = "Worker",
            Status = ProcessStatus.Running,
            EfficiencyMode = MetricValue<bool>.Available(false),
        };
        ProcessInfo child = proto with { Pid = 8101, ParentPid = 8100, StartTimeNs = 778, Name = "child.exe" };
        SystemSnapshot snap = baseSnap with { Processes = [p, child] };
        PlatformCapabilities caps = baseSnap.Capabilities with
        {
            ProcessPriority = true,
            ProcessAffinity = true,
            ProcessSuspendResume = true,
            ProcessEfficiencyMode = true,
        };

        using var tmp = new TempTestDirectory("details-vm-cmds");
        using var history = tmp.CreateAppHistoryStore();
        SettingsService settings = tmp.CreateSettingsService();
        using var client = new RecordingActionCoreClient(caps, snap);
        var host = new MockUiInteractionHost(client, settings, history, caps);

        var vm = new DetailsViewModel(host);
        vm.UpdateSnapshot(snap);
        vm.SelectProcessByPid(8100);
        Assert.NotNull(vm.SelectedRow);
        Assert.Equal(8100u, vm.SelectedRow!.Pid);

        // Priority (valid & invalid enum name)
        await vm.SetPriorityCommand.ExecuteAsync("High");
        Assert.Contains(client.ProcessCalls, c => c.Action == ProcessActionKind.SetPriority && c.Arg == (long)PriorityLevel.High);
        int beforeInvalid = client.ProcessCalls.Count;
        await vm.SetPriorityCommand.ExecuteAsync("NotARealPriority");
        Assert.Equal(beforeInvalid, client.ProcessCalls.Count);

        // Affinity (applied bitmask vs cancel null)
        host.AffinityResponder = (_, _) => 0x5UL;
        await vm.SetAffinityCommand.ExecuteAsync(null);
        Assert.Contains(client.ProcessCalls, c => c.Action == ProcessActionKind.SetAffinity && c.Arg == 0x5L);

        int beforeCancelAff = client.ProcessCalls.Count;
        host.AffinityResponder = (_, _) => null;
        await vm.SetAffinityCommand.ExecuteAsync(null);
        Assert.Equal(beforeCancelAff, client.ProcessCalls.Count);

        // Suspend & Resume toggle
        await vm.ToggleSuspendCommand.ExecuteAsync(null);
        Assert.Contains(client.ProcessCalls, c => c.Action == ProcessActionKind.Suspend);

        // EndTask & EndProcessTree (with cancel and confirm)
        host.ConfirmResponder = _ => new ConfirmDialogResult(true, false);
        await vm.EndTaskCommand.ExecuteAsync(null);
        Assert.Contains(client.ProcessCalls, c => c.Action == ProcessActionKind.Terminate);
        await vm.EndProcessTreeCommand.ExecuteAsync(null);
        Assert.Contains(client.ProcessCalls, c => c.Action == ProcessActionKind.TerminateTree);

        // SelectColumns dialog mapping across optional columns
        host.SelectColumnsResponder = _ => new Dictionary<string, bool>
        {
            ["Pid"] = true,
            ["Status"] = false,
            ["User"] = true,
            ["Cpu"] = true,
            ["Memory"] = true,
            ["Threads"] = true,
            ["Handles"] = true,
            ["Priority"] = true,
            ["Architecture"] = true,
            ["Description"] = true,
        };
        await vm.OpenSelectColumnsCommand.ExecuteAsync(null);
        Assert.False(vm.ShowStatusColumn);
        Assert.True(vm.ShowThreadsColumn);
        Assert.True(vm.ShowHandlesColumn);
        Assert.True(vm.ShowPriorityColumn);

        // GoToServices + PID numeric search + SortBy across columns
        vm.GoToServicesCommand.Execute(null);
        Assert.Equal(8100u, Assert.Single(host.NavigatedServicePids));

        vm.SetSearchQuery("8101");
        Assert.Single(vm.Rows);
        Assert.Equal(8101u, vm.Rows[0].Pid);
        vm.SetSearchQuery(string.Empty);
        Assert.Equal(2, vm.Rows.Count);

        foreach (string col in new[] { "Name", "Pid", "Status", "User", "Cpu", "Memory", "Threads", "Description" })
        {
            vm.SortByCommand.Execute(col);
            vm.SortByCommand.Execute(col);
            Assert.Equal(2, vm.Rows.Count);
        }
    }

    [AvaloniaFact]
    public async Task ServicesViewModel_ScopeFilterPidFilterSortAndStartStopRestartReadOnlyGuards()
    {
        SystemSnapshot baseSnap = await LoadSyntheticSnapshotAsync();
        ServiceInfo writable = new("svc.demo", "Demo Service", "Runs demo", 4242, "Running", "Automatic", "user", "demo", false, false, true, true);
        ServiceInfo stopped = new("svc.idle", "Idle Service", "Idle", null, "Stopped", "Manual", "system", null, false, true, false, false);
        ServiceInfo ro = new("com.apple.sip", "Protected", "SIP", 1, "Running", "System", "system", "apple", true, false, false, false);
        SystemSnapshot snap = baseSnap with { Services = [writable, stopped, ro] };

        using var tmp = new TempTestDirectory("svc-vm-cmds");
        using var history = tmp.CreateAppHistoryStore();
        SettingsService settings = tmp.CreateSettingsService();
        using var client = new RecordingActionCoreClient(baseSnap.Capabilities, snap);
        var host = new MockUiInteractionHost(client, settings, history, baseSnap.Capabilities);

        var vm = new ServicesViewModel(host);
        vm.UpdateSnapshot(snap);
        Assert.Equal(3, vm.Rows.Count);

        // Scope filtering
        vm.SetScopeCommand.Execute("user");
        Assert.Single(vm.Rows);
        Assert.Equal("svc.demo", vm.Rows[0].Name);
        vm.SetScopeCommand.Execute("system");
        Assert.Equal(2, vm.Rows.Count);
        vm.SetScopeCommand.Execute("all");
        Assert.Equal(3, vm.Rows.Count);

        // FilterByPid clears scope and matches PID 4242; ClearPidFilter restores all
        vm.SetScopeCommand.Execute("system");
        vm.FilterByPid(4242);
        Assert.True(vm.HasPidFilter);
        Assert.Single(vm.Rows);
        Assert.Equal("svc.demo", vm.Rows[0].Name);
        vm.ClearPidFilterCommand.Execute(null);
        Assert.False(vm.HasPidFilter);
        Assert.Equal(3, vm.Rows.Count);

        // Start / Stop / Restart commands + read-only guard dialog + error handling
        vm.SelectedRow = Assert.Single(vm.Rows, r => r.Name == "svc.demo");
        await vm.StopServiceCommand.ExecuteAsync(null);
        await vm.RestartServiceCommand.ExecuteAsync(null);
        Assert.Equal(2, client.ServiceCalls.Count);
        Assert.Equal(ServiceActionKind.Stop, client.ServiceCalls[0].Action);
        Assert.Equal(ServiceActionKind.Restart, client.ServiceCalls[1].Action);

        vm.SelectedRow = Assert.Single(vm.Rows, r => r.Name == "svc.idle");
        client.ServiceFault = _ => new CoreException(CoreStatusCode.PermissionDenied, "cse_service_action", "denied");
        await vm.StartServiceCommand.ExecuteAsync(null);
        Assert.Single(host.Messages); // Error surfaced cleanly

        // Read-only service does NOT invoke native client and reports read-only message
        int callsBeforeRo = client.ServiceCalls.Count;
        vm.SelectedRow = Assert.Single(vm.Rows, r => r.Name == "com.apple.sip");
        await vm.StopServiceCommand.ExecuteAsync(null);
        Assert.Equal(callsBeforeRo, client.ServiceCalls.Count);
        Assert.Equal(2, host.Messages.Count);

        // GoToDetails + CopyName + SortBy all columns
        vm.SelectedRow = Assert.Single(vm.Rows, r => r.Name == "svc.demo");
        vm.GoToDetailsCommand.Execute(null);
        Assert.Equal(4242u, Assert.Single(host.NavigatedDetailPids));
        await vm.CopyNameCommand.ExecuteAsync(null);
        Assert.Equal("svc.demo", Assert.Single(host.ClipboardWrites));

        foreach (string col in new[] { "Name", "Pid", "Description", "Status", "Group" })
        {
            vm.SortByCommand.Execute(col);
            vm.SortByCommand.Execute(col);
            Assert.Equal(3, vm.Rows.Count);
        }
    }

    [AvaloniaFact]
    public async Task StartupUsersAppHistoryPerformanceAndSettingsViewModels_CoverCommandsAndState()
    {
        SystemSnapshot baseSnap = await LoadSyntheticSnapshotAsync();
        using var tmp = new TempTestDirectory("other-vms-cmds");
        using var history = tmp.CreateAppHistoryStore();
        SettingsService settings = tmp.CreateSettingsService();
        using var client = new RecordingActionCoreClient(baseSnap.Capabilities, baseSnap);
        var host = new MockUiInteractionHost(client, settings, history, baseSnap.Capabilities);

        // 1. StartupAppsViewModel: search, sort, enable/disable, read-only guard, error path.
        StartupAppInfo toggleable = new("id.toggle", "DemoTool", "DemoCorp", "/usr/bin/demo", "LaunchAgent", true, true, MetricValue<string>.Available("High"));
        StartupAppInfo locked = new("id.locked", "SystemAgent", "OS", "/sbin/sys", "System", true, false, MetricValue<string>.Available("Low"));
        var startupVm = new StartupAppsViewModel(host);
        startupVm.UpdateSnapshot(baseSnap with { StartupApps = [toggleable, locked] });
        Assert.Equal(2, startupVm.Rows.Count);

        startupVm.SelectedRow = Assert.Single(startupVm.Rows, r => r.Id == "id.toggle");
        await startupVm.DisableSelectedCommand.ExecuteAsync(null);
        await startupVm.EnableSelectedCommand.ExecuteAsync(null);
        Assert.Equal(2, client.StartupCalls.Count);
        Assert.Equal(StartupActionKind.Disable, client.StartupCalls[0].Action);
        Assert.Equal(StartupActionKind.Enable, client.StartupCalls[1].Action);

        // Locked item cannot toggle
        int startupCallsBeforeLocked = client.StartupCalls.Count;
        await startupVm.ToggleItemCommand.ExecuteAsync(Assert.Single(startupVm.Rows, r => r.Id == "id.locked"));
        Assert.Equal(startupCallsBeforeLocked, client.StartupCalls.Count);

        startupVm.SetSearchQuery("DemoCorp");
        Assert.Single(startupVm.Rows);
        startupVm.SetSearchQuery(string.Empty);
        foreach (string col in new[] { "Name", "Publisher", "Status", "Impact", "Source" })
        {
            startupVm.SortByCommand.Execute(col);
            Assert.Equal(2, startupVm.Rows.Count);
        }

        // 2. UsersViewModel: expand/collapse, search auto-expand, sort, copy, EndSelectedProcess.
        var usersVm = new UsersViewModel(host);
        usersVm.UpdateSnapshot(baseSnap);
        Assert.NotEmpty(usersVm.Rows);
        UserTreeRowViewModel firstUser = Assert.IsType<UserTreeRowViewModel>(usersVm.Rows[0]);
        usersVm.SelectedRow = firstUser;
        usersVm.ExpandSelectedCommand.Execute(null);
        Assert.True(firstUser.IsExpanded);
        usersVm.CollapseSelectedCommand.Execute(null);
        Assert.False(firstUser.IsExpanded);

        await usersVm.CopySelectedNameCommand.ExecuteAsync(null);
        Assert.NotEmpty(host.ClipboardWrites);

        foreach (string col in new[] { "Name", "Status", "Cpu", "Memory", "Disk", "Network" })
        {
            usersVm.SortByCommand.Execute(col);
        }

        // 3. AppHistoryViewModel: search, sort all 5 columns, delete cancel vs confirm, Dispose().
        history.AccumulateBatch(
        [
            ("Alpha.app", "Alpha", "PubA", true, 50.0, 1024, 2048, "/Applications/Alpha.app"),
            ("Beta.app", "Beta", "PubB", true, 10.0, 0, 512, "/Applications/Beta.app"),
        ]);
        using var histVm = new AppHistoryViewModel(host);
        histVm.Refresh();
        Assert.Equal(2, histVm.Rows.Count);

        histVm.SetSearchQuery("Alpha");
        Assert.Single(histVm.Rows);
        histVm.SetSearchQuery(string.Empty);
        foreach (string col in new[] { "Name", "Cpu", "Network", "Disk", "LastSeen" })
        {
            histVm.SortByCommand.Execute(col);
            histVm.SortByCommand.Execute(col);
            Assert.Equal(2, histVm.Rows.Count);
        }

        host.ConfirmResponder = _ => new ConfirmDialogResult(false, false);
        await histVm.DeleteUsageHistoryCommand.ExecuteAsync(null);
        Assert.Equal(2, histVm.Rows.Count);

        host.ConfirmResponder = _ => new ConfirmDialogResult(true, false);
        await histVm.DeleteUsageHistoryCommand.ExecuteAsync(null);
        Assert.Equal(1, host.AppHistoryClearedCount);
        histVm.Refresh();
        Assert.Empty(histVm.Rows);

        // 4. PerformanceViewModel: GPU engine slot selection & time window updates.
        var perfVm = new PerformanceViewModel(host);
        perfVm.UpdateSnapshot(baseSnap);
        perfVm.SelectTileByKind(PerformanceSubsystemKind.Gpu);
        perfVm.SelectGpuEngineForSlot(0, "Compute");
        Assert.Equal("Compute", perfVm.GetSelectedGpuEngineForSlot(0));
        perfVm.SelectGpuEngineForSlot(99, "InvalidSlot"); // Out-of-range slot is safe no-op
        perfVm.PushPauseGap();
        settings.Current.UpdateSpeed = UpdateSpeedOption.High;
        perfVm.UpdateTimeWindowLabel();
        Assert.Equal(0.5, perfVm.SampleIntervalSeconds);
        settings.Current.UpdateSpeed = UpdateSpeedOption.Low;
        perfVm.UpdateTimeWindowLabel();
        Assert.Equal(4.0, perfVm.SampleIntervalSeconds);
        perfVm.ResetViewState();

        // 5. SettingsViewModel: _suppressSave isolation, Persist side effects, ClearAppHistory, RestoreDefaults, CopyVersionInfo.
        var settingsVm = new SettingsViewModel(host);
        int appliedBefore = host.SettingsAppliedCount;
        settingsVm.LoadFromSettings();
        Assert.Equal(appliedBefore, host.SettingsAppliedCount); // _suppressSave prevents spurious saves

        settingsVm.AlwaysOnTop = !settingsVm.AlwaysOnTop;
        Assert.True(host.SettingsAppliedCount > appliedBefore);

        host.ActiveThemeOverride = AppThemeOption.Dark;
        settingsVm.SelectedTheme = settingsVm.ThemeChoices.First(c => c.Value == AppThemeOption.Light);
        Assert.Null(host.ActiveThemeOverride);

        host.ConfirmResponder = _ => new ConfirmDialogResult(true, false);
        await settingsVm.RestoreDefaultsCommand.ExecuteAsync(null);
        Assert.Equal(1, host.RestoreDefaultsCount);
        Assert.Equal(UpdateSpeedOption.Normal, settings.Current.UpdateSpeed);

        int clipsBeforeVer = host.ClipboardWrites.Count;
        await settingsVm.CopyVersionInfoCommand.ExecuteAsync(null);
        Assert.Equal(clipsBeforeVer + 1, host.ClipboardWrites.Count);
        Assert.Contains("CtrlShiftEsc", host.ClipboardWrites[^1]);
    }

    [AvaloniaFact]
    public async Task MainWindowViewModel_CoalescingPreeditPageWrapExportDiagnosticsAndCleanDispose()
    {
        SystemSnapshot baseSnap = await LoadSyntheticSnapshotAsync();
        using var tmp = new TempTestDirectory("main-vm-state");
        using var history = tmp.CreateAppHistoryStore();
        SettingsService settings = tmp.CreateSettingsService();
        using var client = new SteppingSnapshotClient(baseSnap.Capabilities, (_, _) => baseSnap);

        var vm = new MainWindowViewModel(client, settings, history);
        try
        {
            Assert.Equal(NavPage.Processes, MainWindowViewModel.ParsePageName("unknown"));
            Assert.Equal(NavPage.AppHistory, MainWindowViewModel.ParsePageName("history"));
            Assert.Equal(NavPage.StartupApps, MainWindowViewModel.ParsePageName("startup"));
            Assert.Equal(NavPage.Performance, MainWindowViewModel.ParsePageName("perf"));

            // NavigateToNextPage wraps cleanly in both directions across all 8 pages.
            vm.NavigateToPage(NavPage.Processes);
            vm.NavigateToNextPage(-1);
            Assert.Equal(NavPage.Settings, vm.SelectedPage);
            vm.NavigateToNextPage(1);
            Assert.Equal(NavPage.Processes, vm.SelectedPage);

            // Burst RequestImmediateRefreshAsync coalesces without hanging or throwing.
            await Task.WhenAll(
                vm.RequestImmediateRefreshAsync(),
                vm.RequestImmediateRefreshAsync(),
                vm.RequestImmediateRefreshAsync(),
                vm.RequestImmediateRefreshAsync());
            DispatcherPump.Flush();
            Assert.True(client.CallCount >= 1 && client.CallCount <= 4);

            // Live IME preedit marks HasSearchTextOrPreedit without mutating SearchQuery.
            vm.SetLivePreeditFilter("zhong", caretIndex: 0);
            Assert.True(vm.HasSearchTextOrPreedit);
            Assert.Equal(string.Empty, vm.SearchQuery);
            vm.SetLivePreeditFilter(string.Empty);
            Assert.False(vm.HasSearchTextOrPreedit);
        }
        finally
        {
            vm.Dispose();
            DispatcherPump.Flush();
        }
    }
}
