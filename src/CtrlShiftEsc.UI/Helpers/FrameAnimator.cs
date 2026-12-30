using System.Diagnostics;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace CtrlShiftEsc.UI.Helpers;

/// <summary>
/// Allocation-free, compositor VSync-locked animator built on <see cref="TopLevel.RequestAnimationFrame"/>.
/// Reuses a single cached RAF callback delegate and captured <see cref="TopLevel"/> reference across
/// frames, paces against the compositor's monotonic frame timestamp (jitter-free on 60Hz/120Hz ProMotion),
/// synchronously applies the initial <c>progress = 0</c> state before the first rendered frame,
/// avoids Avalonia <see cref="Avalonia.Animation.Animation"/> priority locks, and supports seamless
/// mid-flight interruption from live property values.
/// </summary>
public sealed class FrameAnimator : IDisposable
{
    private readonly Action<TimeSpan> _stepCallback;
    private int _generation;
    private int _activeGeneration;
    private bool _isRunning;
    private bool _disposed;

    private Visual? _activeHost;
    private TopLevel? _activeTopLevel;
    private Easing? _activeEasing;
    private Action<double>? _activeOnFrame;
    private Action? _activeOnCompleted;
    private double _durationMs;
    private long _startWallTicks;
    private bool _hasAnchorFrameTime;
    private TimeSpan _anchorFrameTime;
    private double _anchorElapsedOffsetMs;

    public FrameAnimator()
    {
        _stepCallback = OnAnimationFrame;
    }

    public bool IsRunning => _isRunning;

    /// <summary>
    /// Starts a VSync-driven animation over <paramref name="duration"/> using <paramref name="easing"/>.
    /// When <see cref="MotionPolicy.IsEnabled"/> is <see langword="false"/> or <paramref name="host"/>
    /// is detached from a <see cref="TopLevel"/>, snaps synchronously to <c>1.0</c>.
    /// </summary>
    public void Run(
        Visual host,
        TimeSpan duration,
        Easing easing,
        Action<double> onFrame,
        Action? onCompleted = null)
    {
        int gen = unchecked(++_generation);

        if (_disposed || !MotionPolicy.IsEnabled || duration <= TimeSpan.Zero)
        {
            ClearActiveState();
            onFrame(1.0);
            onCompleted?.Invoke();
            return;
        }

        TopLevel? topLevel = TopLevel.GetTopLevel(host);
        if (topLevel is null)
        {
            ClearActiveState();
            onFrame(1.0);
            onCompleted?.Invoke();
            return;
        }

        _activeGeneration = gen;
        _activeHost = host;
        _activeTopLevel = topLevel;
        _activeEasing = easing;
        _activeOnFrame = onFrame;
        _activeOnCompleted = onCompleted;
        _durationMs = duration.TotalMilliseconds;
        _startWallTicks = Stopwatch.GetTimestamp();
        _hasAnchorFrameTime = false;
        _anchorFrameTime = default;
        _anchorElapsedOffsetMs = 0.0;
        _isRunning = true;

        // Commit exact Frame-0 start state synchronously before the compositor draws the next frame.
        onFrame(0.0);
        topLevel.RequestAnimationFrame(_stepCallback);
    }

    private void OnAnimationFrame(TimeSpan frameTime)
    {
        if (_disposed || _activeGeneration != _generation || !_isRunning)
        {
            return;
        }

        Visual? host = _activeHost;
        TopLevel? topLevel = _activeTopLevel;
        Easing? easing = _activeEasing;
        Action<double>? onFrame = _activeOnFrame;
        Action? onCompleted = _activeOnCompleted;

        if (host is null || topLevel is null || easing is null || onFrame is null)
        {
            ClearActiveState();
            return;
        }

        double elapsedMs;
        if (frameTime > TimeSpan.Zero)
        {
            if (!_hasAnchorFrameTime)
            {
                _hasAnchorFrameTime = true;
                _anchorFrameTime = frameTime;
                // Anchor to wall-clock elapsed time on the first compositor tick so sub-frame
                // launch latency is reflected accurately while subsequent ticks stay VSync-smooth.
                _anchorElapsedOffsetMs = Math.Clamp(
                    Stopwatch.GetElapsedTime(_startWallTicks).TotalMilliseconds,
                    0.0,
                    _durationMs);
            }

            elapsedMs = _anchorElapsedOffsetMs + Math.Max(0.0, (frameTime - _anchorFrameTime).TotalMilliseconds);
        }
        else
        {
            elapsedMs = Stopwatch.GetElapsedTime(_startWallTicks).TotalMilliseconds;
        }

        double raw = Math.Clamp(elapsedMs / _durationMs, 0.0, 1.0);
        double eased = raw >= 1.0 ? 1.0 : easing.Ease(raw);

        onFrame(eased);

        if (_disposed || _activeGeneration != _generation)
        {
            return;
        }

        if (raw >= 1.0)
        {
            ClearActiveState();
            onCompleted?.Invoke();
            return;
        }

        if (!host.IsAttachedToVisualTree())
        {
            ClearActiveState();
            onFrame(1.0);
            onCompleted?.Invoke();
            return;
        }

        topLevel.RequestAnimationFrame(_stepCallback);
    }

    /// <summary>
    /// Cancels any active animation without resetting the target visual's current property values.
    /// </summary>
    public void Cancel()
    {
        unchecked
        {
            _generation++;
        }

        ClearActiveState();
    }

    private void ClearActiveState()
    {
        _isRunning = false;
        _activeHost = null;
        _activeTopLevel = null;
        _activeEasing = null;
        _activeOnFrame = null;
        _activeOnCompleted = null;
    }

    public void Dispose()
    {
        _disposed = true;
        Cancel();
    }
}
