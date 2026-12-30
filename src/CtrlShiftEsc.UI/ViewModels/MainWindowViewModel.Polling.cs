using Avalonia.Threading;
using CtrlShiftEsc.Managed;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Services;

namespace CtrlShiftEsc.UI.ViewModels;

public sealed partial class MainWindowViewModel
{
    public void StartPolling()
    {
        if (_pollingTask is not null || _disposed)
        {
            return;
        }

        _pollingCts = new CancellationTokenSource();
        _pollingTask = RunPollingLoopAsync(_pollingCts.Token);
    }

    public bool IsWindowSuspended => Volatile.Read(ref _windowSuspended);

    /// <summary>
    /// Suspends all Avalonia chart/table rendering and slows telemetry sampling when minimized
    /// or hidden to the system tray, then resumes and flushes fresh data immediately on restore.
    /// </summary>
    public void SetWindowSuspended(bool suspended)
    {
        if (Volatile.Read(ref _windowSuspended) == suspended)
        {
            return;
        }

        Volatile.Write(ref _windowSuspended, suspended);
        PerformanceVm.SetPageActive(!suspended && SelectedPage == NavPage.Performance);
        if (!suspended)
        {
            FlushPendingDataForPage(SelectedPage);
            WakePollingLoop();
        }
    }

    public async Task RequestImmediateRefreshAsync()
    {
        if (_disposed)
        {
            return;
        }

        // Coalesce burst refresh requests (e.g. rapid tab switching) so at most one follow-up runs.
        if (!await _immediateRefreshLock.WaitAsync(0).ConfigureAwait(false))
        {
            Interlocked.Exchange(ref _immediateRefreshPending, 1);
            return;
        }

        try
        {
            do
            {
                Interlocked.Exchange(ref _immediateRefreshPending, 0);
                if (_disposed)
                {
                    return;
                }

                SamplingMask mask = ComputeSamplingMask(forceFullForActivePage: true);
                SystemSnapshot snapshot = await _coreClient.SampleAsync(mask).ConfigureAwait(false);
                if (mask.HasFlag(SamplingMask.Services) || mask.HasFlag(SamplingMask.StartupApps))
                {
                    Volatile.Write(ref _lastSlowTabSampleTickMs, Environment.TickCount64);
                }

                AccumulateAppHistoryOffUi(snapshot);
                long nowMs = Environment.TickCount64;
                long prevPerfMs = Volatile.Read(ref _lastPerformanceSampleTickMs);
                bool skipPerfHistory = _coreClient is NativeCoreClient && prevPerfMs > 0 && (nowMs - prevPerfMs) < 350;
                if (!skipPerfHistory)
                {
                    Volatile.Write(ref _lastPerformanceSampleTickMs, nowMs);
                }

                await Dispatcher.UIThread.InvokeAsync(() => ApplySnapshot(snapshot, bypassCtrlFreeze: true, skipPerformanceHistory: skipPerfHistory));
            }
            while (!_disposed && Interlocked.Exchange(ref _immediateRefreshPending, 0) == 1);
        }
        catch (OperationCanceledException)
        {
            // Ignore
        }
        catch (ObjectDisposedException)
        {
            // Normal shutdown
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Telemetry refresh error: {ex.Message}");
        }
        finally
        {
            if (!_disposed)
            {
                try
                {
                    _immediateRefreshLock.Release();
                }
                catch (ObjectDisposedException)
                {
                    // Disposed concurrently during shutdown
                }
            }
        }
    }

    private SamplingMask ComputeSamplingMask(bool forceFullForActivePage = false)
    {
        SamplingMask mask =
            SamplingMask.SystemSummary |
            SamplingMask.CpuCores |
            SamplingMask.Memory |
            SamplingMask.Disks |
            SamplingMask.Networks |
            SamplingMask.Gpus;

        if (!forceFullForActivePage && Volatile.Read(ref _windowSuspended))
        {
            // While minimized / hidden to tray, skip heavy per-process/service/startup enumeration.
            return mask;
        }

        long nowMs = Environment.TickCount64;
        NavPage page = SelectedPage;

        // On Performance & Settings tabs, sample Processes at a calm 2s cadence for AppHistory
        // instead of re-enumerating 800+ processes at 2Hz (High update speed).
        bool needProcesses = forceFullForActivePage ||
                             page is not (NavPage.Performance or NavPage.Settings) ||
                             (nowMs - Volatile.Read(ref _lastPerfProcessSampleTickMs)) >= 2000;
        if (needProcesses)
        {
            mask |= SamplingMask.Processes;
            Volatile.Write(ref _lastPerfProcessSampleTickMs, nowMs);
        }

        switch (page)
        {
            case NavPage.Details:
                mask |= SamplingMask.ProcessDetails;
                break;
            case NavPage.StartupApps:
                if (forceFullForActivePage || !_startupLoadedOnce || (nowMs - Volatile.Read(ref _lastSlowTabSampleTickMs)) >= 4000)
                {
                    mask |= SamplingMask.StartupApps;
                    Volatile.Write(ref _lastSlowTabSampleTickMs, nowMs);
                }

                break;
            case NavPage.Users:
                mask |= SamplingMask.Users;
                break;
            case NavPage.Services:
                if (forceFullForActivePage || (nowMs - Volatile.Read(ref _lastSlowTabSampleTickMs)) >= 4000)
                {
                    mask |= SamplingMask.Services;
                    Volatile.Write(ref _lastSlowTabSampleTickMs, nowMs);
                }

                break;
        }

        return mask;
    }

    private async Task RunPollingLoopAsync(CancellationToken ct)
    {
        try
        {
            // Initial sample immediately so UI populates names/RAM/PIDs and starts icon loading
            // without blocking behind a 200ms blank warmup stall.
            bool isLiveNative = _coreClient is NativeCoreClient;
            SamplingMask initialMask = ComputeSamplingMask(forceFullForActivePage: true);

            SystemSnapshot first = await _coreClient.SampleAsync(initialMask, ct).ConfigureAwait(false);
            Volatile.Write(ref _lastPerformanceSampleTickMs, Environment.TickCount64);
            AccumulateAppHistoryOffUi(first);
            await Dispatcher.UIThread.InvokeAsync(() => ApplySnapshot(first, bypassCtrlFreeze: true));

            if (isLiveNative)
            {
                // Establish CPU/Disk/Net monotonic delta baseline quickly (200ms) for live OS telemetry
                await Task.Delay(200, ct).ConfigureAwait(false);
                SystemSnapshot second = await _coreClient.SampleAsync(initialMask, ct).ConfigureAwait(false);
                Volatile.Write(ref _lastPerformanceSampleTickMs, Environment.TickCount64);
                AccumulateAppHistoryOffUi(second);
                await Dispatcher.UIThread.InvokeAsync(() => ApplySnapshot(second, bypassCtrlFreeze: true));
            }

            while (!ct.IsCancellationRequested)
            {
                TimeSpan interval = _settings.Current.GetRefreshInterval();
                if (interval == Timeout.InfiniteTimeSpan)
                {
                    _wasExplicitlyPaused = true;
                    Task waitSignal = _speedSignal.Task;
                    await waitSignal.WaitAsync(ct).ConfigureAwait(false);
                    continue;
                }

                if (_wasExplicitlyPaused)
                {
                    _wasExplicitlyPaused = false;
                }

                if (Volatile.Read(ref _windowSuspended) && interval < TimeSpan.FromSeconds(4))
                {
                    interval = TimeSpan.FromSeconds(4);
                }

                Task delayTask = Task.Delay(interval, ct);
                Task signalTask = _speedSignal.Task;
                await Task.WhenAny(delayTask, signalTask).ConfigureAwait(false);
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                if (_settings.Current.UpdateSpeed == UpdateSpeedOption.Paused)
                {
                    continue;
                }

                SamplingMask mask = ComputeSamplingMask();
                SystemSnapshot snap = await _coreClient.SampleAsync(mask, ct).ConfigureAwait(false);
                Volatile.Write(ref _lastPerformanceSampleTickMs, Environment.TickCount64);
                AccumulateAppHistoryOffUi(snap);
                await Dispatcher.UIThread.InvokeAsync(() => ApplySnapshot(snap, bypassCtrlFreeze: false));
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown
        }
        catch (ObjectDisposedException)
        {
            // Normal shutdown
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Telemetry sampler stopped: {ex.Message}");
        }
    }

    private void ApplySnapshot(SystemSnapshot snapshot, bool bypassCtrlFreeze, bool skipPerformanceHistory = false)
    {
        if (_disposed)
        {
            return;
        }

        _latestSnapshot = snapshot;

        if (snapshot.StartupApps.Count > 0)
        {
            _startupLoadedOnce = true;
        }

        // Always update Performance 60s ring buffers on cadence even during momentary Ctrl-hold freeze
        // (UI label & chart invalidation inside PerformanceVm is active-tab & visibility gated).
        if (!skipPerformanceHistory)
        {
            PerformanceVm.UpdateSnapshot(snapshot);
        }

        if (Volatile.Read(ref _windowSuspended))
        {
            if (snapshot.Processes.Count > 0)
            {
                _pendingProcessesSnapshot = snapshot;
                _pendingDetailsSnapshot = snapshot;
            }
        }
        else if (IsCtrlFreezeActive && !bypassCtrlFreeze)
        {
            _hasBufferedFrozenSnapshot = true;
        }
        else
        {
            ApplyTableSnapshot(snapshot);
        }

        if (!_firstSnapshotFired)
        {
            _firstSnapshotFired = true;
            FirstSnapshotApplied?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ApplyTableSnapshot(SystemSnapshot snapshot)
    {
        bool hasProcesses = snapshot.IncludeMask.HasFlag(SamplingMask.Processes) || snapshot.Processes.Count > 0;

        // Active-tab gating: only rebuild the currently visible process table on every tick.
        // Hidden process tables cache the latest snapshot and flush synchronously on tab switch.
        if (hasProcesses)
        {
            if (SelectedPage == NavPage.Processes)
            {
                _pendingProcessesSnapshot = null;
                ProcessesVm.UpdateSnapshot(snapshot);
            }
            else
            {
                _pendingProcessesSnapshot = snapshot;
            }

            if (SelectedPage == NavPage.Details)
            {
                _pendingDetailsSnapshot = null;
                DetailsVm.UpdateSnapshot(snapshot);
            }
            else
            {
                _pendingDetailsSnapshot = snapshot;
            }
        }

        if (SelectedPage == NavPage.StartupApps &&
            (snapshot.IncludeMask.HasFlag(SamplingMask.StartupApps) || snapshot.StartupApps.Count > 0))
        {
            StartupAppsVm.UpdateSnapshot(snapshot);
        }

        if (SelectedPage == NavPage.Users &&
            (snapshot.IncludeMask.HasFlag(SamplingMask.Users) || snapshot.Users.Count > 0))
        {
            UsersVm.UpdateSnapshot(snapshot);
        }

        if (SelectedPage == NavPage.Services &&
            (snapshot.IncludeMask.HasFlag(SamplingMask.Services) || snapshot.Services.Count > 0))
        {
            ServicesVm.UpdateSnapshot(snapshot);
        }

        if (SelectedPage == NavPage.AppHistory)
        {
            AppHistoryVm.RefreshIfChanged();
        }
    }

    private void FlushPendingDataForPage(NavPage page)
    {
        switch (page)
        {
            case NavPage.Processes:
                if (_pendingProcessesSnapshot is { } pSnap)
                {
                    _pendingProcessesSnapshot = null;
                    _dirtyProcessesIcons = false;
                    _dirtyProcessesVisuals = false;
                    ProcessesVm.UpdateSnapshot(pSnap);
                }
                else
                {
                    if (_dirtyProcessesVisuals)
                    {
                        _dirtyProcessesVisuals = false;
                        ProcessesVm.RefreshVisualThemeOrLocalization();
                    }

                    if (_dirtyProcessesIcons)
                    {
                        _dirtyProcessesIcons = false;
                        ProcessesVm.RefreshIcons();
                    }
                }

                break;

            case NavPage.Details:
                if (_pendingDetailsSnapshot is { } dSnap)
                {
                    _pendingDetailsSnapshot = null;
                    _dirtyDetailsIcons = false;
                    _dirtyDetailsVisuals = false;
                    DetailsVm.UpdateSnapshot(dSnap);
                }
                else
                {
                    if (_dirtyDetailsVisuals)
                    {
                        _dirtyDetailsVisuals = false;
                        DetailsVm.RefreshLocalization();
                    }

                    if (_dirtyDetailsIcons)
                    {
                        _dirtyDetailsIcons = false;
                        DetailsVm.RefreshIcons();
                    }
                }

                break;

            case NavPage.StartupApps:
                if (_dirtyStartupVisuals)
                {
                    _dirtyStartupVisuals = false;
                    StartupAppsVm.RefreshLocalization();
                }

                if (_dirtyStartupIcons)
                {
                    _dirtyStartupIcons = false;
                    StartupAppsVm.RefreshIcons();
                }

                break;

            case NavPage.Users:
                if (_dirtyUsersVisuals)
                {
                    _dirtyUsersVisuals = false;
                    UsersVm.RefreshVisualThemeOrLocalization();
                }

                if (_dirtyUsersIcons)
                {
                    _dirtyUsersIcons = false;
                    UsersVm.RefreshIcons();
                }

                break;

            case NavPage.Services:
                if (_dirtyServicesVisuals)
                {
                    _dirtyServicesVisuals = false;
                    ServicesVm.RefreshLocalization();
                }

                break;

            case NavPage.AppHistory:
                if (_dirtyAppHistoryVisuals)
                {
                    _dirtyAppHistoryVisuals = false;
                    _dirtyAppHistoryIcons = false;
                    AppHistoryVm.Refresh();
                }
                else if (_dirtyAppHistoryIcons)
                {
                    _dirtyAppHistoryIcons = false;
                    AppHistoryVm.RefreshIcons();
                }

                break;
        }
    }

    /// <summary>
    /// Runs off the UI thread (on the background polling / refresh worker) to compute process
    /// CPU/Disk/Network deltas and commit them to <see cref="AppHistoryStore"/> under a single lock.
    /// </summary>
    private void AccumulateAppHistoryOffUi(SystemSnapshot snapshot)
    {
        // Never fabricate usage on the initial baseline tick or across sleep/pause discontinuities.
        if (snapshot.ElapsedMs == 0 || snapshot.GapDetected)
        {
            return;
        }

        bool shouldFlush = false;
        lock (_historyGate)
        {
            double elapsedSec = Math.Min(30.0, snapshot.ElapsedMs / 1000.0);
            uint logicalCores = Math.Max(1U, snapshot.Cpu.LogicalCores);

            _historyBatchScratch.Clear();
            _activeKeysScratch.Clear();

            for (int i = 0; i < snapshot.Processes.Count; i++)
            {
                ProcessInfo proc = snapshot.Processes[i];
                var id = (proc.Pid, proc.StartTimeNs);
                _activeKeysScratch.Add(id);

                double deltaCpuSec = 0;
                if (proc.CpuTimeMs.IsAvailable)
                {
                    ulong curMs = proc.CpuTimeMs.Value;
                    if (_prevProcessCpuMs.TryGetValue(id, out ulong prevMs) && curMs >= prevMs)
                    {
                        deltaCpuSec = (curMs - prevMs) / 1000.0;
                    }
                    else if (proc.CpuPct.IsAvailable && proc.CpuPct.Value > 0)
                    {
                        deltaCpuSec = (proc.CpuPct.Value / 100.0) * elapsedSec * logicalCores;
                    }

                    _prevProcessCpuMs[id] = curMs;
                }
                else if (proc.CpuPct.IsAvailable && proc.CpuPct.Value > 0)
                {
                    deltaCpuSec = (proc.CpuPct.Value / 100.0) * elapsedSec * logicalCores;
                }

                long deltaDisk = 0;
                if (proc.DiskReadBytesPerSec.IsAvailable) deltaDisk += (long)(proc.DiskReadBytesPerSec.Value * elapsedSec);
                if (proc.DiskWriteBytesPerSec.IsAvailable) deltaDisk += (long)(proc.DiskWriteBytesPerSec.Value * elapsedSec);

                long deltaNet = 0;
                if (proc.NetRxBytesPerSec.IsAvailable) deltaNet += (long)(proc.NetRxBytesPerSec.Value * elapsedSec);
                if (proc.NetTxBytesPerSec.IsAvailable) deltaNet += (long)(proc.NetTxBytesPerSec.Value * elapsedSec);

                string appKey = !string.IsNullOrWhiteSpace(proc.GroupKey) ? proc.GroupKey : proc.Name;
                string displayName = !string.IsNullOrWhiteSpace(proc.DisplayName) ? proc.DisplayName : proc.Name;

                _historyBatchScratch.Add((
                    appKey,
                    displayName,
                    proc.Publisher ?? string.Empty,
                    proc.Tier == ProcessTier.App,
                    deltaCpuSec,
                    deltaNet,
                    deltaDisk,
                    proc.ExePath));
            }

            _appHistory.AccumulateBatch(_historyBatchScratch);
            _historyBatchScratch.Clear();

            if (_prevProcessCpuMs.Count > _activeKeysScratch.Count * 2 + 128)
            {
                foreach (var k in _prevProcessCpuMs.Keys.ToList())
                {
                    if (!_activeKeysScratch.Contains(k))
                    {
                        _prevProcessCpuMs.Remove(k);
                    }
                }
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (now - _lastHistoryFlushUtc >= TimeSpan.FromSeconds(30))
            {
                _lastHistoryFlushUtc = now;
                shouldFlush = true;
            }
        }

        if (shouldFlush)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    _appHistory.Flush();
                }
                catch (Exception)
                {
                    // Best-effort periodic flush
                }
            });
        }
    }

    private void OnNativeIconsBatchUpdated(IReadOnlySet<string> updatedPaths)
    {
        if (_disposed || updatedPaths.Count == 0)
        {
            return;
        }

        // Only refresh rows on the active tab; mark inactive tabs dirty for lazy refresh on activation.
        switch (SelectedPage)
        {
            case NavPage.Processes:
                ProcessesVm.RefreshIcons(updatedPaths);
                _dirtyDetailsIcons = true;
                _dirtyStartupIcons = true;
                _dirtyUsersIcons = true;
                _dirtyAppHistoryIcons = true;
                break;
            case NavPage.Details:
                DetailsVm.RefreshIcons(updatedPaths);
                _dirtyProcessesIcons = true;
                _dirtyStartupIcons = true;
                _dirtyUsersIcons = true;
                _dirtyAppHistoryIcons = true;
                break;
            case NavPage.StartupApps:
                StartupAppsVm.RefreshIcons(updatedPaths);
                _dirtyProcessesIcons = true;
                _dirtyDetailsIcons = true;
                _dirtyUsersIcons = true;
                _dirtyAppHistoryIcons = true;
                break;
            case NavPage.Users:
                UsersVm.RefreshIcons(updatedPaths);
                _dirtyProcessesIcons = true;
                _dirtyDetailsIcons = true;
                _dirtyStartupIcons = true;
                _dirtyAppHistoryIcons = true;
                break;
            case NavPage.AppHistory:
                AppHistoryVm.RefreshIcons(updatedPaths);
                _dirtyProcessesIcons = true;
                _dirtyDetailsIcons = true;
                _dirtyStartupIcons = true;
                _dirtyUsersIcons = true;
                break;
            default:
                _dirtyProcessesIcons = true;
                _dirtyDetailsIcons = true;
                _dirtyStartupIcons = true;
                _dirtyUsersIcons = true;
                _dirtyAppHistoryIcons = true;
                break;
        }
    }
}
