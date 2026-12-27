using System.Diagnostics;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;

namespace CtrlShiftEsc.UI.Helpers;

/// <summary>
/// Allocation-free, compositor VSync-locked animator built on <see cref="TopLevel.RequestAnimationFrame"/>.
/// Synchronously applies the initial <c>progress = 0</c> state before the first rendered frame so
/// elements never flash at their destination or origin for 1 frame, avoids Avalonia
/// <see cref="Avalonia.Animation.Animation"/> priority locks, and supports seamless mid-flight
/// interruption from live property values.
/// </summary>
public sealed class FrameAnimator : IDisposable
{
    private int _generation;
    private bool _isRunning;
    private bool _disposed;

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
            _isRunning = false;
            onFrame(1.0);
            onCompleted?.Invoke();
            return;
        }

        TopLevel? topLevel = TopLevel.GetTopLevel(host);
        if (topLevel is null)
        {
            _isRunning = false;
            onFrame(1.0);
            onCompleted?.Invoke();
            return;
        }

        _isRunning = true;
        long startTimestamp = Stopwatch.GetTimestamp();
        double durationMs = duration.TotalMilliseconds;

        // Commit exact Frame-0 start state synchronously before the compositor draws the next frame.
        onFrame(0.0);

        void Step(TimeSpan _)
        {
            if (_disposed || gen != _generation)
            {
                return;
            }

            double elapsedMs = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
            double raw = Math.Clamp(elapsedMs / durationMs, 0.0, 1.0);
            double eased = raw >= 1.0 ? 1.0 : easing.Ease(raw);

            onFrame(eased);

            if (raw >= 1.0)
            {
                _isRunning = false;
                onCompleted?.Invoke();
                return;
            }

            TopLevel? activeTopLevel = TopLevel.GetTopLevel(host);
            if (activeTopLevel is null)
            {
                _isRunning = false;
                onFrame(1.0);
                onCompleted?.Invoke();
                return;
            }

            activeTopLevel.RequestAnimationFrame(Step);
        }

        topLevel.RequestAnimationFrame(Step);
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

        _isRunning = false;
    }

    public void Dispose()
    {
        _disposed = true;
        Cancel();
    }
}
