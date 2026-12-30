using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace CtrlShiftEsc.UI.Helpers;

/// <summary>
/// Eliminates the classic Avalonia/WPF <see cref="Thumb.DragDelta"/> column-resize feedback loop:
/// because a column resizer <see cref="Thumb"/> moves horizontally with the column it resizes,
/// computing deltas in the <see cref="Thumb"/>'s own local coordinates causes overshoot and
/// violent back-and-forth oscillation whenever high-rate pointer events arrive between layout passes.
/// This helper tracks total pointer displacement strictly in a stationary ancestor's coordinate space
/// (<paramref name="referenceRoot"/>) from drag start, giving crisp 1:1 cursor tracking with zero jitter
/// and exact clamp behavior.
/// </summary>
public static class ColumnResizeHelper
{
    public static void Attach(
        InputElement referenceRoot,
        Func<string, Action<double>?> beginResize)
    {
        Thumb? activeThumb = null;
        Action<double>? applyTotalDelta = null;
        double dragStartX = 0.0;
        double lastAppliedDeltaX = double.NaN;
        double pendingDeltaX = double.NaN;
        bool rafScheduled = false;

        void FlushPendingDelta()
        {
            rafScheduled = false;
            if (applyTotalDelta is null || double.IsNaN(pendingDeltaX))
            {
                return;
            }

            double delta = pendingDeltaX;
            pendingDeltaX = double.NaN;
            if (delta != lastAppliedDeltaX)
            {
                lastAppliedDeltaX = delta;
                applyTotalDelta(delta);
            }
        }

        void EndDrag(IPointer? pointer = null)
        {
            if (activeThumb is null)
            {
                return;
            }

            FlushPendingDelta();
            if (pointer is not null && ReferenceEquals(pointer.Captured, activeThumb))
            {
                pointer.Capture(null);
            }

            activeThumb.Classes.Remove("resizing");
            activeThumb = null;
            applyTotalDelta = null;
            lastAppliedDeltaX = double.NaN;
            pendingDeltaX = double.NaN;
            rafScheduled = false;
        }

        referenceRoot.AddHandler(
            InputElement.PointerPressedEvent,
            (_, e) =>
            {
                if (!e.GetCurrentPoint(referenceRoot).Properties.IsLeftButtonPressed)
                {
                    return;
                }

                if (e.Source is not Visual source ||
                    source.FindAncestorOfType<Thumb>(includeSelf: true) is not { Tag: string key } thumb ||
                    !thumb.Classes.Contains("col-resizer"))
                {
                    return;
                }

                Action<double>? applier = beginResize(key);
                if (applier is null)
                {
                    return;
                }

                activeThumb = thumb;
                applyTotalDelta = applier;
                dragStartX = e.GetPosition(referenceRoot).X;
                lastAppliedDeltaX = 0.0;
                pendingDeltaX = double.NaN;
                rafScheduled = false;
                thumb.Classes.Add("resizing");
                e.Pointer.Capture(thumb);
                e.Handled = true;
            },
            RoutingStrategies.Tunnel);

        referenceRoot.AddHandler(
            InputElement.PointerMovedEvent,
            (_, e) =>
            {
                if (activeThumb is null || applyTotalDelta is null)
                {
                    return;
                }

                if (!e.GetCurrentPoint(referenceRoot).Properties.IsLeftButtonPressed)
                {
                    EndDrag(e.Pointer);
                    return;
                }

                double totalDeltaX = Math.Round(e.GetPosition(referenceRoot).X - dragStartX);
                e.Handled = true;
                if (totalDeltaX == lastAppliedDeltaX && double.IsNaN(pendingDeltaX))
                {
                    return;
                }

                pendingDeltaX = totalDeltaX;
                TopLevel? topLevel = TopLevel.GetTopLevel(referenceRoot);
                if (topLevel is null)
                {
                    FlushPendingDelta();
                    return;
                }

                if (!rafScheduled)
                {
                    rafScheduled = true;
                    topLevel.RequestAnimationFrame(_ => FlushPendingDelta());
                }
            },
            RoutingStrategies.Tunnel);

        referenceRoot.AddHandler(
            InputElement.PointerReleasedEvent,
            (_, e) =>
            {
                if (activeThumb is not null)
                {
                    EndDrag(e.Pointer);
                    e.Handled = true;
                }
            },
            RoutingStrategies.Tunnel);

        referenceRoot.AddHandler(
            InputElement.PointerCaptureLostEvent,
            (_, _) => EndDrag(),
            RoutingStrategies.Tunnel);
    }
}
