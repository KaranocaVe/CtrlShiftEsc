using System.Runtime;
using System.Runtime.InteropServices;

namespace CtrlShiftEsc.UI.Helpers;

/// <summary>
/// Debounced, off-thread memory trimmer that compacts the managed heap (including the LOH) and
/// trims the Windows working set ONLY after the main window has remained minimized or hidden to
/// the system tray for a quiet period. Active foreground interactions never incur GC pauses.
/// </summary>
public sealed class BackgroundMemoryTrimmer : IDisposable
{
    private static readonly TimeSpan DefaultDebounceDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan DefaultCooldown = TimeSpan.FromSeconds(30);

    private readonly Lock _gate = new();
    private readonly TimeSpan _debounceDelay;
    private readonly TimeSpan _cooldown;
    private readonly Action<CancellationToken>? _customTrimAction;
    private readonly Func<long> _clockMsProvider;

    private CancellationTokenSource? _pendingCts;
    private long _lastTrimTickMs;
    private bool _hasTrimmed;
    private bool _isSuspended;
    private bool _disposed;

    public BackgroundMemoryTrimmer(
        TimeSpan? debounceDelay = null,
        TimeSpan? cooldown = null,
        Action<CancellationToken>? customTrimAction = null,
        Func<long>? clockMsProvider = null)
    {
        _debounceDelay = debounceDelay ?? DefaultDebounceDelay;
        _cooldown = cooldown ?? DefaultCooldown;
        _customTrimAction = customTrimAction;
        _clockMsProvider = clockMsProvider ?? (static () => Environment.TickCount64);
    }

    public void NotifySuspended(bool isSuspended)
    {
        CancellationTokenSource? toCancel = null;
        CancellationTokenSource? scheduledCts = null;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            bool wasSuspended = _isSuspended;
            _isSuspended = isSuspended;

            if (!isSuspended)
            {
                toCancel = _pendingCts;
                _pendingCts = null;
            }
            else if (!wasSuspended || _pendingCts is null)
            {
                long nowMs = _clockMsProvider();
                if (_hasTrimmed && (nowMs - _lastTrimTickMs) < (long)_cooldown.TotalMilliseconds)
                {
                    return;
                }

                toCancel = _pendingCts;
                scheduledCts = new CancellationTokenSource();
                _pendingCts = scheduledCts;
            }
        }

        CancelAndDispose(toCancel);

        if (scheduledCts is not null)
        {
            CancellationToken ct = scheduledCts.Token;
            _ = Task.Run(() => RunDebouncedTrimAsync(scheduledCts, ct), CancellationToken.None);
        }
    }

    private async Task RunDebouncedTrimAsync(CancellationTokenSource ownerCts, CancellationToken ct)
    {
        try
        {
            if (_debounceDelay > TimeSpan.Zero)
            {
                await Task.Delay(_debounceDelay, ct).ConfigureAwait(false);
            }

            lock (_gate)
            {
                if (_disposed || !_isSuspended || ct.IsCancellationRequested || !ReferenceEquals(_pendingCts, ownerCts))
                {
                    return;
                }

                long nowMs = _clockMsProvider();
                if (_hasTrimmed && (nowMs - _lastTrimTickMs) < (long)_cooldown.TotalMilliseconds)
                {
                    _pendingCts = null;
                    return;
                }

                _lastTrimTickMs = nowMs;
                _hasTrimmed = true;
                _pendingCts = null;
            }

            if (_customTrimAction is not null)
            {
                _customTrimAction(ct);
            }
            else
            {
                PerformDefaultTrim(ct);
            }
        }
        catch (OperationCanceledException)
        {
            // Window restored or closed before debounce elapsed — zero work performed.
        }
        catch (Exception)
        {
            // Best-effort background trim must never crash the process.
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
                    // Already disposed on cancel/teardown.
                }
            }
        }
    }

    private void PerformDefaultTrim(CancellationToken ct)
    {
        if (!IsStillSuspended(ct))
        {
            return;
        }

        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

        if (OperatingSystem.IsWindows() && IsStillSuspended(ct))
        {
            _ = K32EmptyWorkingSet(GetCurrentProcess());
        }
    }

    private bool IsStillSuspended(CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return false;
        }

        lock (_gate)
        {
            return !_disposed && _isSuspended;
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
            _isSuspended = false;
            toCancel = _pendingCts;
            _pendingCts = null;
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
            // Ignore races during teardown.
        }

        try
        {
            cts.Dispose();
        }
        catch (ObjectDisposedException)
        {
            // Ignore races during teardown.
        }
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int K32EmptyWorkingSet(nint hProcess);
}
