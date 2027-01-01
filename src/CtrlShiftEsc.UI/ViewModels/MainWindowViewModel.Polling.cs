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

    private long _completedPollingTicks;
    private long _lastPollErrorLogTickMs;
    private bool _needsHistoryReseed;

    /// <summary>
    /// Total number of live snapshots successfully applied by the background polling loop.
    /// </summary>
    public long CompletedPollingTicks => Volatile.Read(ref _completedPollingTicks);

    public bool IsWindowSuspended => Volatile.Read(ref _windowSuspended);

    /// <summary>
    /// True while the window is visible (not minimized/hidden) and update speed is not Paused.
    /// </summary>
    public bool IsActivelyMonitoring =>
        !Volatile.Read(ref _windowSuspended) &&
        _settings.Current.UpdateSpeed != UpdateSpeedOption.Paused;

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

        // Coalesce burst refresh requests (e.g. rapid tab switching) so at most one follow-up runs,
        // including requests that arrive in the tiny window right before releasing the lock.
        while (!_disposed)
        {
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

                    CancellationToken ct = _pollingCts?.Token ?? CancellationToken.None;
                    SamplingMask mask = ComputeSamplingMask(forceFullForActivePage: true);
                    SystemSnapshot snapshot = await _coreClient.SampleAsync(mask, ct).ConfigureAwait(false);
                    if (mask.HasFlag(SamplingMask.Services) || mask.HasFlag(SamplingMask.StartupApps))
                    {
                        Volatile.Write(ref _lastSlowTabSampleTickMs, Environment.TickCount64);
                    }

                    TryAccumulateAppHistoryOffUi(snapshot);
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
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (Exception ex)
            {
                LogPollingError("Telemetry refresh error", ex);
                return;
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

            // Re-check once after releasing the lock so a concurrent request never slips through.
            if (Volatile.Read(ref _immediateRefreshPending) == 0)
            {
                return;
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
        bool isLiveNative = _coreClient is NativeCoreClient;
        bool initialCompleted = false;
        int consecutiveFailures = 0;

        try
        {
            // Phase 1: Initial sample immediately so UI populates names/RAM/PIDs and starts icon
            // loading without blocking behind a 200ms blank warmup stall. Guarded with retry/backoff
            // so a transient startup fault can never permanently kill live monitoring.
            while (!ct.IsCancellationRequested && !_disposed && !initialCompleted)
            {
                try
                {
                    SamplingMask initialMask = ComputeSamplingMask(forceFullForActivePage: true);
                    SystemSnapshot first = await _coreClient.SampleAsync(initialMask, ct).ConfigureAwait(false);
                    Volatile.Write(ref _lastPerformanceSampleTickMs, Environment.TickCount64);
                    TryAccumulateAppHistoryOffUi(first);
                    await Dispatcher.UIThread.InvokeAsync(() => ApplySnapshot(first, bypassCtrlFreeze: true));
                    Interlocked.Increment(ref _completedPollingTicks);
                    consecutiveFailures = 0;
                    initialCompleted = true;

                    if (isLiveNative && !ct.IsCancellationRequested && !_disposed)
                    {
                        // Establish CPU/Disk/Net monotonic delta baseline quickly (200ms) for live OS telemetry
                        await Task.Delay(200, ct).ConfigureAwait(false);
                        SystemSnapshot second = await _coreClient.SampleAsync(initialMask, ct).ConfigureAwait(false);
                        Volatile.Write(ref _lastPerformanceSampleTickMs, Environment.TickCount64);
                        TryAccumulateAppHistoryOffUi(second);
                        await Dispatcher.UIThread.InvokeAsync(() => ApplySnapshot(second, bypassCtrlFreeze: true));
                        Interlocked.Increment(ref _completedPollingTicks);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested || _disposed)
                {
                    return;
                }
                catch (ObjectDisposedException) when (ct.IsCancellationRequested || _disposed)
                {
                    return;
                }
                catch (Exception ex)
                {
                    consecutiveFailures++;
                    LogPollingError("Initial telemetry sample failed; retrying", ex);
                    int backoffMs = Math.Min(2000, 250 * (1 << Math.Min(consecutiveFailures - 1, 3)));
                    await Task.Delay(backoffMs, ct).ConfigureAwait(false);
                }
            }

            // Phase 2: Steady-state polling loop. Every iteration is isolated in its own try/catch
            // so a single transient OS/collector/UI fault can never permanently freeze monitoring.
            while (!ct.IsCancellationRequested && !_disposed)
            {
                // Capture _speedSignal BEFORE reading UpdateSpeed / _windowSuspended so a concurrent
                // WakePollingLoop() on the UI thread can never be lost (prevents permanent pause deadlock).
                Task signalTask = Volatile.Read(ref _speedSignal).Task;

                TimeSpan interval = _settings.Current.GetRefreshInterval();
                if (interval == Timeout.InfiniteTimeSpan)
                {
                    _wasExplicitlyPaused = true;
                    await signalTask.WaitAsync(ct).ConfigureAwait(false);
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

                using (var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    Task delayTask = Task.Delay(interval, delayCts.Token);
                    Task completed = await Task.WhenAny(delayTask, signalTask).ConfigureAwait(false);
                    if (!ReferenceEquals(completed, delayTask))
                    {
                        delayCts.Cancel();
                    }
                }

                if (ct.IsCancellationRequested || _disposed)
                {
                    break;
                }

                if (_settings.Current.UpdateSpeed == UpdateSpeedOption.Paused)
                {
                    continue;
                }

                try
                {
                    SamplingMask mask = ComputeSamplingMask();
                    SystemSnapshot snap = await _coreClient.SampleAsync(mask, ct).ConfigureAwait(false);
                    Volatile.Write(ref _lastPerformanceSampleTickMs, Environment.TickCount64);
                    TryAccumulateAppHistoryOffUi(snap);
                    await Dispatcher.UIThread.InvokeAsync(() => ApplySnapshot(snap, bypassCtrlFreeze: false));
                    Interlocked.Increment(ref _completedPollingTicks);
                    consecutiveFailures = 0;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested || _disposed)
                {
                    break;
                }
                catch (ObjectDisposedException) when (ct.IsCancellationRequested || _disposed)
                {
                    break;
                }
                catch (Exception ex)
                {
                    consecutiveFailures++;
                    LogPollingError("Telemetry tick failed; continuing", ex);
                    int backoffMs = Math.Min(2000, 250 * (1 << Math.Min(consecutiveFailures - 1, 3)));
                    Task retrySignal = Volatile.Read(ref _speedSignal).Task;
                    using var retryCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    Task retryDelay = Task.Delay(backoffMs, retryCts.Token);
                    Task finished = await Task.WhenAny(retryDelay, retrySignal).ConfigureAwait(false);
                    if (!ReferenceEquals(finished, retryDelay))
                    {
                        retryCts.Cancel();
                    }
                }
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
    }

    private void TryAccumulateAppHistoryOffUi(SystemSnapshot snapshot)
    {
        try
        {
            AccumulateAppHistoryOffUi(snapshot);
        }
        catch (Exception ex)
        {
            // A transient SQLite lock/I/O error must never abort live monitoring ticks.
            LogPollingError("App history accumulation skipped", ex);
        }
    }

    private void LogPollingError(string context, Exception ex)
    {
        long nowMs = Environment.TickCount64;
        long prevMs = Volatile.Read(ref _lastPollErrorLogTickMs);
        if (prevMs == 0 || (nowMs - prevMs) >= 5000)
        {
            Volatile.Write(ref _lastPollErrorLogTickMs, nowMs);
            Console.Error.WriteLine($"[CtrlShiftEsc] {context}: {ex.GetType().Name}: {ex.Message}");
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
        else if (IsCtrlFreezeActive &&
                 !bypassCtrlFreeze &&
                 SelectedPage is NavPage.Processes or NavPage.Users or NavPage.Details)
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
    /// CPU/Disk/Network deltas and commit canonical per-app aggregates to <see cref="AppHistoryStore"/>.
    /// </summary>
    private void AccumulateAppHistoryOffUi(SystemSnapshot snapshot)
    {
        long clearEpoch = Volatile.Read(ref _historyClearEpoch);
        bool shouldFlush = false;

        lock (_historyGate)
        {
            // On tick 0 (ElapsedMs == 0) or across sleep/pause discontinuities (GapDetected),
            // never fabricate usage — but DO re-seed CPU baselines so the next normal tick
            // produces an exact delta instead of charging sleep-time spikes.
            if (snapshot.ElapsedMs == 0 || snapshot.GapDetected)
            {
                _pendingHistoryElapsedMs = 0;
                if (snapshot.Processes.Count > 0)
                {
                    _needsHistoryReseed = false;
                    ReseedProcessBaselinesUnlocked(snapshot);
                }
                else
                {
                    // A sleep/pause gap arrived on a non-Processes tab (e.g. Performance/Settings);
                    // defer baseline re-seeding until the next Processes snapshot arrives.
                    _needsHistoryReseed = true;
                }

                return;
            }

            // Preserve _prevProcessCpuMs and _pendingHistoryElapsedMs across ticks where
            // SamplingMask.Processes was intentionally skipped (Performance/Settings tabs, minimized).
            if (snapshot.Processes.Count == 0)
            {
                if (!_needsHistoryReseed)
                {
                    _pendingHistoryElapsedMs = Math.Min(30_000L, _pendingHistoryElapsedMs + (long)snapshot.ElapsedMs);
                }

                return;
            }

            if (_needsHistoryReseed)
            {
                _needsHistoryReseed = false;
                _pendingHistoryElapsedMs = 0;
                ReseedProcessBaselinesUnlocked(snapshot);
                return;
            }

            _pendingHistoryElapsedMs = Math.Min(30_000L, _pendingHistoryElapsedMs + (long)snapshot.ElapsedMs);

            double elapsedSec = Math.Clamp(_pendingHistoryElapsedMs / 1000.0, 0.001, 30.0);
            _pendingHistoryElapsedMs = 0;
            uint logicalCores = Math.Max(1U, snapshot.Cpu.LogicalCores);
            double maxPlausibleCpuDelta = elapsedSec * logicalCores * 1.25;

            _historyGroupScratch.Clear();
            _historyBatchScratch.Clear();
            _activeKeysScratch.Clear();

            // First pass: collect member PIDs per canonical appKey so we can distinguish root
            // processes from helper/renderer children cleanly across all platforms.
            for (int i = 0; i < snapshot.Processes.Count; i++)
            {
                ProcessInfo proc = snapshot.Processes[i];
                string appKey = !string.IsNullOrWhiteSpace(proc.GroupKey) ? proc.GroupKey : proc.Name;
                if (string.IsNullOrWhiteSpace(appKey))
                {
                    continue;
                }

                if (!_historyGroupScratch.TryGetValue(appKey, out HistoryGroupAggregate? agg))
                {
                    agg = new HistoryGroupAggregate { AppKey = appKey };
                    _historyGroupScratch[appKey] = agg;
                }

                agg.MemberPids.Add(proc.Pid);
            }

            bool sawNetworkTelemetry = false;

            // Second pass: compute per-process deltas and fold into canonical app groups.
            for (int i = 0; i < snapshot.Processes.Count; i++)
            {
                ProcessInfo proc = snapshot.Processes[i];
                var id = (proc.Pid, proc.StartTimeNs);
                _activeKeysScratch.Add(id);

                double deltaCpuSec = 0;
                if (proc.CpuTimeMs.IsAvailable)
                {
                    ulong curMs = proc.CpuTimeMs.Value;
                    if (_prevProcessCpuMs.TryGetValue(id, out ulong prevMs))
                    {
                        if (curMs > prevMs)
                        {
                            deltaCpuSec = Math.Min((curMs - prevMs) / 1000.0, maxPlausibleCpuDelta);
                        }
                    }
                    else if (proc.CpuPct.IsAvailable && proc.CpuPct.Value > 0)
                    {
                        deltaCpuSec = Math.Min((proc.CpuPct.Value / 100.0) * elapsedSec * logicalCores, maxPlausibleCpuDelta);
                    }

                    _prevProcessCpuMs[id] = curMs;
                }
                else if (proc.CpuPct.IsAvailable && proc.CpuPct.Value > 0)
                {
                    deltaCpuSec = Math.Min((proc.CpuPct.Value / 100.0) * elapsedSec * logicalCores, maxPlausibleCpuDelta);
                }

                double deltaDisk = 0;
                if (proc.DiskReadBytesPerSec.IsAvailable && proc.DiskReadBytesPerSec.Value > 0)
                {
                    deltaDisk += proc.DiskReadBytesPerSec.Value * elapsedSec;
                }

                if (proc.DiskWriteBytesPerSec.IsAvailable && proc.DiskWriteBytesPerSec.Value > 0)
                {
                    deltaDisk += proc.DiskWriteBytesPerSec.Value * elapsedSec;
                }

                double deltaNet = 0;
                if (proc.NetRxBytesPerSec.IsAvailable)
                {
                    sawNetworkTelemetry = true;
                    if (proc.NetRxBytesPerSec.Value > 0)
                    {
                        deltaNet += proc.NetRxBytesPerSec.Value * elapsedSec;
                    }
                }

                if (proc.NetTxBytesPerSec.IsAvailable)
                {
                    sawNetworkTelemetry = true;
                    if (proc.NetTxBytesPerSec.Value > 0)
                    {
                        deltaNet += proc.NetTxBytesPerSec.Value * elapsedSec;
                    }
                }

                string appKey = !string.IsNullOrWhiteSpace(proc.GroupKey) ? proc.GroupKey : proc.Name;
                if (string.IsNullOrWhiteSpace(appKey) || !_historyGroupScratch.TryGetValue(appKey, out HistoryGroupAggregate? agg))
                {
                    continue;
                }

                agg.IsGuiApp |= proc.Tier == ProcessTier.App;
                agg.DeltaCpuSeconds += deltaCpuSec;
                agg.DeltaDiskBytes += deltaDisk;
                agg.DeltaNetworkBytes += deltaNet;

                if (string.IsNullOrWhiteSpace(agg.Publisher) && !string.IsNullOrWhiteSpace(proc.Publisher))
                {
                    agg.Publisher = proc.Publisher;
                }

                string candidateName = !string.IsNullOrWhiteSpace(proc.DisplayName) ? proc.DisplayName : proc.Name;
                int metaScore = ComputeHistoryMetadataScore(appKey, proc, candidateName, agg.MemberPids);
                if (metaScore > agg.BestMetaScore ||
                    (metaScore == agg.BestMetaScore && proc.Pid < agg.BestMetaPid))
                {
                    agg.BestMetaScore = metaScore;
                    agg.BestMetaPid = proc.Pid;
                    agg.DisplayName = candidateName;
                    if (!string.IsNullOrWhiteSpace(proc.ExePath))
                    {
                        agg.ExePath = proc.ExePath;
                    }
                }
                else if (string.IsNullOrWhiteSpace(agg.ExePath) && !string.IsNullOrWhiteSpace(proc.ExePath))
                {
                    agg.ExePath = proc.ExePath;
                }
            }

            if (sawNetworkTelemetry)
            {
                Volatile.Write(ref _observedProcessNetworkAvailable, true);
            }

            foreach (HistoryGroupAggregate agg in _historyGroupScratch.Values)
            {
                long netBytes = (long)Math.Round(Math.Max(0.0, agg.DeltaNetworkBytes));
                long diskBytes = (long)Math.Round(Math.Max(0.0, agg.DeltaDiskBytes));
                bool hasUsage = agg.DeltaCpuSeconds > 0.0005 || netBytes > 0 || diskBytes > 0;
                if (!hasUsage)
                {
                    continue;
                }

                (string normName, string normExe, _) = AppHistoryStore.NormalizeMetadata(
                    agg.AppKey,
                    agg.DisplayName,
                    agg.ExePath);

                _historyBatchScratch.Add((
                    agg.AppKey,
                    string.IsNullOrWhiteSpace(normName) ? agg.AppKey : normName,
                    agg.Publisher,
                    agg.IsGuiApp,
                    agg.DeltaCpuSeconds,
                    netBytes,
                    diskBytes,
                    normExe));
            }

            _historyGroupScratch.Clear();

            // Discard stale pre-clear batch if ClearAppHistoryAsync ran concurrently.
            if (Volatile.Read(ref _historyClearEpoch) == clearEpoch && _historyBatchScratch.Count > 0)
            {
                _appHistory.AccumulateBatch(_historyBatchScratch);
            }

            _historyBatchScratch.Clear();
            PruneExitedProcessBaselinesUnlocked();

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

    private void ReseedProcessBaselinesUnlocked(SystemSnapshot snapshot)
    {
        _activeKeysScratch.Clear();
        for (int i = 0; i < snapshot.Processes.Count; i++)
        {
            ProcessInfo proc = snapshot.Processes[i];
            var id = (proc.Pid, proc.StartTimeNs);
            _activeKeysScratch.Add(id);
            if (proc.CpuTimeMs.IsAvailable)
            {
                _prevProcessCpuMs[id] = proc.CpuTimeMs.Value;
            }
        }

        PruneExitedProcessBaselinesUnlocked();
    }

    private void PruneExitedProcessBaselinesUnlocked()
    {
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
    }

    private static int ComputeHistoryMetadataScore(
        string appKey,
        ProcessInfo proc,
        string candidateName,
        HashSet<uint> groupPids)
    {
        int score = 0;
        if (proc.Tier == ProcessTier.App) score += 100;
        if (!proc.ParentPid.HasValue || !groupPids.Contains(proc.ParentPid.Value)) score += 40;
        if (!string.IsNullOrWhiteSpace(proc.ExePath)) score += 20;
        if (!string.IsNullOrWhiteSpace(proc.Publisher)) score += 10;
        if (!AppHistoryStore.IsSubprocessHelperPath(appKey, proc.ExePath)) score += 50;
        if (!AppHistoryStore.IsHelperLikeName(candidateName)) score += 30;
        if (appKey.EndsWith(".app", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(candidateName, appKey[..^4], StringComparison.OrdinalIgnoreCase))
        {
            score += 60;
        }

        return score;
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
