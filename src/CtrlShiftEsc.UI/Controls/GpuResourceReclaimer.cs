using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using CtrlShiftEsc.UI.Helpers;
using SkiaSharp;

namespace CtrlShiftEsc.UI.Controls;

/// <summary>
/// Tier of GPU resource reclamation executed on Avalonia's render thread via
/// <see cref="ISkiaSharpApiLeaseFeature"/>.
/// </summary>
public enum GpuPurgeMode
{
    None = 0,

    /// <summary>
    /// Non-disruptive idle trim: keeps active glyph atlases and recent textures warm while
    /// reclaiming stale GPU resources and unlocked temporary scratch render targets.
    /// </summary>
    IdleScratch = 1,

    /// <summary>
    /// Deep unlocked trim (window unfocused, minimizing, or hiding to tray): releases all
    /// unlocked Skia GPU &amp; CPU resource caches and relieves native malloc fragmentation off-thread.
    /// </summary>
    FullUnlocked = 2,
}

/// <summary>
/// Debounced, cooldown-gated scheduler for <see cref="GpuResourceReclaimer"/>. Separated from
/// Avalonia rendering so debounce, escalation, cancellation, and cooldown semantics are
/// deterministically unit-testable without a live GPU context.
/// </summary>
public sealed class GpuPurgeScheduler : IDisposable
{
    private static readonly TimeSpan DefaultIdleDebounce = TimeSpan.FromMilliseconds(2_500);
    private static readonly TimeSpan DefaultFullDebounce = TimeSpan.FromMilliseconds(1_500);
    private static readonly TimeSpan DefaultIdleCooldown = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DefaultFullCooldown = TimeSpan.FromSeconds(10);

    private readonly Lock _gate = new();
    private readonly TimeSpan _idleDebounce;
    private readonly TimeSpan _fullDebounce;
    private readonly TimeSpan _idleCooldown;
    private readonly TimeSpan _fullCooldown;
    private readonly Action<GpuPurgeMode> _onDispatch;
    private readonly Func<long> _clockMsProvider;

    private CancellationTokenSource? _pendingCts;
    private GpuPurgeMode _pendingMode;
    private long _lastIdleDispatchMs;
    private long _lastFullDispatchMs;
    private bool _hasIdleDispatched;
    private bool _hasFullDispatched;
    private bool _disposed;

    public GpuPurgeScheduler(
        Action<GpuPurgeMode> onDispatch,
        TimeSpan? idleDebounce = null,
        TimeSpan? fullDebounce = null,
        TimeSpan? idleCooldown = null,
        TimeSpan? fullCooldown = null,
        Func<long>? clockMsProvider = null)
    {
        _onDispatch = onDispatch;
        _idleDebounce = idleDebounce ?? DefaultIdleDebounce;
        _fullDebounce = fullDebounce ?? DefaultFullDebounce;
        _idleCooldown = idleCooldown ?? DefaultIdleCooldown;
        _fullCooldown = fullCooldown ?? DefaultFullCooldown;
        _clockMsProvider = clockMsProvider ?? (static () => Environment.TickCount64);
    }

    /// <summary>
    /// Schedules a gentle <see cref="GpuPurgeMode.IdleScratch"/> purge after a quiet period
    /// (e.g. after page navigation, theme/language change, or window resize settles).
    /// Never downgrades an already-pending <see cref="GpuPurgeMode.FullUnlocked"/> purge.
    /// </summary>
    public void ScheduleIdleScratch() => Schedule(GpuPurgeMode.IdleScratch);

    /// <summary>
    /// Schedules a deep <see cref="GpuPurgeMode.FullUnlocked"/> purge after a short deactivation
    /// quiet period. Escalates any pending <see cref="GpuPurgeMode.IdleScratch"/> purge.
    /// </summary>
    public void ScheduleFullUnlocked() => Schedule(GpuPurgeMode.FullUnlocked);

    /// <summary>
    /// Cancels any pending debounced purge and dispatches <paramref name="mode"/> immediately
    /// (used right before minimizing/hiding and during automated steady-state checks).
    /// </summary>
    public void RequestImmediate(GpuPurgeMode mode)
    {
        if (mode == GpuPurgeMode.None)
        {
            return;
        }

        CancellationTokenSource? toCancel;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            toCancel = _pendingCts;
            _pendingCts = null;
            _pendingMode = GpuPurgeMode.None;

            long nowMs = _clockMsProvider();
            if (mode == GpuPurgeMode.FullUnlocked)
            {
                _lastFullDispatchMs = nowMs;
                _hasFullDispatched = true;
                _lastIdleDispatchMs = nowMs;
                _hasIdleDispatched = true;
            }
            else
            {
                _lastIdleDispatchMs = nowMs;
                _hasIdleDispatched = true;
            }
        }

        CancelAndDispose(toCancel);
        _onDispatch(mode);
    }

    /// <summary>
    /// Cancels any pending debounced purge without performing work (e.g. when the user returns
    /// focus to the window).
    /// </summary>
    public void CancelPending()
    {
        CancellationTokenSource? toCancel;
        lock (_gate)
        {
            toCancel = _pendingCts;
            _pendingCts = null;
            _pendingMode = GpuPurgeMode.None;
        }

        CancelAndDispose(toCancel);
    }

    private void Schedule(GpuPurgeMode requestedMode)
    {
        CancellationTokenSource? toCancel;
        CancellationTokenSource? scheduledCts;
        GpuPurgeMode effectiveMode;
        TimeSpan delay;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            // Never downgrade a pending FullUnlocked request back to IdleScratch.
            effectiveMode = _pendingMode == GpuPurgeMode.FullUnlocked && requestedMode == GpuPurgeMode.IdleScratch
                ? GpuPurgeMode.FullUnlocked
                : requestedMode;

            long nowMs = _clockMsProvider();
            if (effectiveMode == GpuPurgeMode.FullUnlocked)
            {
                if (_hasFullDispatched && (nowMs - _lastFullDispatchMs) < (long)_fullCooldown.TotalMilliseconds)
                {
                    return;
                }

                delay = _fullDebounce;
            }
            else
            {
                if (_hasIdleDispatched && (nowMs - _lastIdleDispatchMs) < (long)_idleCooldown.TotalMilliseconds)
                {
                    return;
                }

                delay = _idleDebounce;
            }

            toCancel = _pendingCts;
            scheduledCts = new CancellationTokenSource();
            _pendingCts = scheduledCts;
            _pendingMode = effectiveMode;
        }

        CancelAndDispose(toCancel);

        CancellationToken ct = scheduledCts.Token;
        _ = Task.Run(() => RunDebouncedAsync(scheduledCts, effectiveMode, delay, ct), CancellationToken.None);
    }

    private async Task RunDebouncedAsync(
        CancellationTokenSource ownerCts,
        GpuPurgeMode mode,
        TimeSpan delay,
        CancellationToken ct)
    {
        try
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }

            lock (_gate)
            {
                if (_disposed || ct.IsCancellationRequested || !ReferenceEquals(_pendingCts, ownerCts))
                {
                    return;
                }

                long nowMs = _clockMsProvider();
                if (mode == GpuPurgeMode.FullUnlocked)
                {
                    if (_hasFullDispatched && (nowMs - _lastFullDispatchMs) < (long)_fullCooldown.TotalMilliseconds)
                    {
                        _pendingCts = null;
                        _pendingMode = GpuPurgeMode.None;
                        return;
                    }

                    _lastFullDispatchMs = nowMs;
                    _hasFullDispatched = true;
                    _lastIdleDispatchMs = nowMs;
                    _hasIdleDispatched = true;
                }
                else
                {
                    if (_hasIdleDispatched && (nowMs - _lastIdleDispatchMs) < (long)_idleCooldown.TotalMilliseconds)
                    {
                        _pendingCts = null;
                        _pendingMode = GpuPurgeMode.None;
                        return;
                    }

                    _lastIdleDispatchMs = nowMs;
                    _hasIdleDispatched = true;
                }

                _pendingCts = null;
                _pendingMode = GpuPurgeMode.None;
            }

            _onDispatch(mode);
        }
        catch (OperationCanceledException)
        {
            // Cancelled due to user reactivation, newer resize/nav event, or disposal.
        }
        catch (Exception)
        {
            // Best-effort GPU reclamation must never crash the process.
        }
        finally
        {
            bool disposeOwner = false;
            lock (_gate)
            {
                if (!ReferenceEquals(_pendingCts, ownerCts))
                {
                    disposeOwner = true;
                }
            }

            if (disposeOwner)
            {
                try
                {
                    ownerCts.Dispose();
                }
                catch (ObjectDisposedException)
                {
                    // Already disposed during cancel/teardown.
                }
            }
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? toCancel;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            toCancel = _pendingCts;
            _pendingCts = null;
            _pendingMode = GpuPurgeMode.None;
        }

        CancelAndDispose(toCancel);
    }

    private static void CancelAndDispose(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Ignore teardown races.
        }

        try
        {
            cts.Dispose();
        }
        catch (ObjectDisposedException)
        {
            // Ignore teardown races.
        }
    }
}

/// <summary>
/// Invisible, zero-overhead 1x1 overlay control that executes Skia <see cref="GRContext"/>
/// idle GPU resource reclamation on Avalonia's render thread via <see cref="ISkiaSharpApiLeaseFeature"/>
/// (100% public, zero-reflection, NativeAOT-safe). On ordinary frames <see cref="Render"/> returns
/// immediately with zero allocations so active scrolling and animations incur zero cost.
/// </summary>
public sealed class GpuResourceReclaimer : Control, IDisposable
{
    // Slightly below DefaultIdleDebounce (2.5s) so stale textures from the pre-settle resize/nav
    // frame (~2.3-2.5s old when the timer fires) are reclaimed while actively updating 0.5s/1.0s
    // live-telemetry surfaces remain hot.
    private const long IdleUnusedThresholdMs = 2_000;

    private static readonly bool TraceGpuPurge =
        string.Equals(Environment.GetEnvironmentVariable("CSE_TRACE_GPU_PURGE"), "1", StringComparison.Ordinal);

    private static readonly GpuPurgeDrawOperation IdleScratchOp = new(GpuPurgeMode.IdleScratch);
    private static readonly GpuPurgeDrawOperation FullUnlockedOp = new(GpuPurgeMode.FullUnlocked);

    private readonly GpuPurgeScheduler _scheduler;
    private int _pendingMode;
    private int _disposed;

    public GpuResourceReclaimer()
    {
        Width = 1;
        Height = 1;
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;
        IsHitTestVisible = false;
        Focusable = false;
        IsTabStop = false;
        _scheduler = new GpuPurgeScheduler(OnScheduledPurgeDispatch);
    }

    public void ScheduleIdleScratch()
    {
        if (Volatile.Read(ref _disposed) == 0)
        {
            _scheduler.ScheduleIdleScratch();
        }
    }

    public void ScheduleFullUnlocked()
    {
        if (Volatile.Read(ref _disposed) == 0)
        {
            _scheduler.ScheduleFullUnlocked();
        }
    }

    public void RequestImmediatePurge(GpuPurgeMode mode)
    {
        if (Volatile.Read(ref _disposed) == 0)
        {
            _scheduler.RequestImmediate(mode);
        }
    }

    public void CancelPending()
    {
        _scheduler.CancelPending();
        Volatile.Write(ref _pendingMode, (int)GpuPurgeMode.None);
    }

    public override void Render(DrawingContext context)
    {
        GpuPurgeMode mode = (GpuPurgeMode)Interlocked.Exchange(ref _pendingMode, (int)GpuPurgeMode.None);
        if (mode == GpuPurgeMode.None)
        {
            return;
        }

        context.Custom(mode == GpuPurgeMode.FullUnlocked ? FullUnlockedOp : IdleScratchOp);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _scheduler.Dispose();
        Volatile.Write(ref _pendingMode, (int)GpuPurgeMode.None);
    }

    private void OnScheduledPurgeDispatch(GpuPurgeMode mode)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        int target = (int)mode;
        while (true)
        {
            int current = Volatile.Read(ref _pendingMode);
            int next = Math.Max(current, target);
            if (Interlocked.CompareExchange(ref _pendingMode, next, current) == current)
            {
                break;
            }
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            TriggerVisualPass();
        }
        else
        {
            Dispatcher.UIThread.Post(TriggerVisualPass, DispatcherPriority.Background);
        }
    }

    private void TriggerVisualPass()
    {
        if (Volatile.Read(ref _disposed) == 0 && IsVisible && VisualRoot is not null)
        {
            InvalidateVisual();
        }
    }

    private sealed class GpuPurgeDrawOperation(GpuPurgeMode mode) : ICustomDrawOperation
    {
        private readonly GpuPurgeMode _mode = mode;

        public Rect Bounds => new(0, 0, 1, 1);

        public bool HitTest(Point p) => false;

        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);

        public void Dispose()
        {
        }

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature leaseFeature)
            {
                return;
            }

            bool executedFullPurge = false;
            try
            {
                using ISkiaSharpApiLease lease = leaseFeature.Lease();
                GRContext? gr = lease.GrContext;
                if (gr is null)
                {
                    return;
                }

                int beforeCount = 0;
                long beforeBytes = 0;
                if (TraceGpuPurge)
                {
                    gr.GetResourceCacheUsage(out beforeCount, out beforeBytes);
                }

                if (_mode == GpuPurgeMode.FullUnlocked)
                {
                    // Release all unlocked GPU resources (stale page textures, old-size render
                    // targets, idle glyph atlases) while preserving the currently active surface.
                    gr.PurgeResources();
                    SKGraphics.PurgeResourceCache();
                    executedFullPurge = true;
                }
                else
                {
                    // Non-disruptive idle trim: keep active glyph atlases & recent textures warm
                    // while reclaiming stale textures and unlocked scratch render targets.
                    gr.PurgeUnusedResources(IdleUnusedThresholdMs);
                    gr.PurgeUnlockedResources(scratchResourcesOnly: true);
                }

                if (TraceGpuPurge)
                {
                    gr.GetResourceCacheUsage(out int afterCount, out long afterBytes);
                    Console.Error.WriteLine(
                        $"[GpuResourceReclaimer] mode={_mode} cache={beforeCount}({beforeBytes / 1024} KiB)->{afterCount}({afterBytes / 1024} KiB)");
                }
            }
            catch (Exception)
            {
                // Best-effort GPU reclamation must never disrupt frame rendering.
            }

            if (executedFullPurge && !OperatingSystem.IsWindows())
            {
                // Return fragmented native malloc magazine pages to the OS kernel off the render thread.
                _ = Task.Run(static () => BackgroundMemoryTrimmer.TrimNativeMallocAllocator());
            }
        }
    }
}
