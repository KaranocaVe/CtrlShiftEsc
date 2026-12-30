using System.Collections;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace CtrlShiftEsc.UI.Helpers;

/// <summary>
/// Implemented by virtualized tree/table ViewModels that reconcile their bound row collection
/// in place so <see cref="TableScrollAnchorBehavior"/> can keep the user's visible anchor row
/// pixel-stationary across expand/collapse clicks and background live-telemetry updates.
/// </summary>
public interface ITreeScrollAnchorSource
{
    event Action<object?>? BeforeRowsReconciled;
    event Action<object?>? AfterRowsReconciled;
    bool ShouldAnchorBackgroundTick { get; }
    double GetRowHeight(object row);
    int RowMetricsVersion => 0;
}

/// <summary>
/// Keeps a virtualized <see cref="ListBox"/> viewport visually rock-steady across tree
/// expand/collapse toggles and above-viewport live row insertions/removals without fighting
/// user scrolling or volatile metric sorts.
/// </summary>
public static class TableScrollAnchorBehavior
{
    private sealed class AnchorState
    {
        public ITreeScrollAnchorSource? Source;
        public ScrollViewer? CachedScrollViewer;
        public long LastUserScrollTickMs;
        public bool IsRestoring;
        public bool HasAnchor;
        public bool IsExplicitAnchor;
        public object? AnchorItem;
        public object? FallbackNextItem;
        public object? FallbackPrevItem;
        public int AnchorOldIndex;
        public double AnchorOldY;
        public double AnchorOldCumulativeY;
        public double AnchorOldOffsetY;
    }

    private static readonly ConditionalWeakTable<ListBox, AnchorState> States = new();

    public static void Attach(ListBox listBox)
    {
        AnchorState state = States.GetOrCreateValue(listBox);

        void OnBeforeReconcile(object? explicitAnchorItem) => CaptureAnchor(listBox, state, explicitAnchorItem);
        void OnAfterReconcile(object? _) => RestoreAnchor(listBox, state);

        void BindSource(object? dataContext)
        {
            ITreeScrollAnchorSource? next = dataContext as ITreeScrollAnchorSource;
            if (ReferenceEquals(state.Source, next))
            {
                return;
            }

            if (state.Source is not null)
            {
                state.Source.BeforeRowsReconciled -= OnBeforeReconcile;
                state.Source.AfterRowsReconciled -= OnAfterReconcile;
                state.Source = null;
            }

            if (next is not null)
            {
                state.Source = next;
                next.BeforeRowsReconciled += OnBeforeReconcile;
                next.AfterRowsReconciled += OnAfterReconcile;
            }
        }

        listBox.AddHandler(
            InputElement.PointerWheelChangedEvent,
            (_, _) => state.LastUserScrollTickMs = Environment.TickCount64,
            RoutingStrategies.Tunnel,
            handledEventsToo: true);

        listBox.DataContextChanged += (_, _) => BindSource(listBox.DataContext);
        listBox.AttachedToVisualTree += (_, _) =>
        {
            state.CachedScrollViewer = null;
            BindSource(listBox.DataContext);
        };
        listBox.DetachedFromVisualTree += (_, _) =>
        {
            state.HasAnchor = false;
            state.CachedScrollViewer = null;
            BindSource(null);
        };

        BindSource(listBox.DataContext);
    }

    private static ScrollViewer? GetScrollViewer(ListBox listBox, AnchorState state)
    {
        if (state.CachedScrollViewer is { } cached && cached.IsAttachedToVisualTree())
        {
            return cached;
        }

        ScrollViewer? found = listBox.Scroll as ScrollViewer ?? listBox.FindDescendantOfType<ScrollViewer>();
        state.CachedScrollViewer = found;
        return found;
    }

    private static void CaptureAnchor(ListBox listBox, AnchorState state, object? explicitAnchorItem)
    {
        state.HasAnchor = false;
        state.IsExplicitAnchor = false;
        state.AnchorItem = null;
        state.FallbackNextItem = null;
        state.FallbackPrevItem = null;

        if (state.Source is not { } source ||
            !listBox.IsVisible ||
            listBox.ItemsSource is not IList items ||
            items.Count == 0 ||
            GetScrollViewer(listBox, state) is not { } sv)
        {
            return;
        }

        int anchorIdx = -1;
        double anchorY = 0;

        if (explicitAnchorItem is not null)
        {
            int idx = FindReferenceIndex(items, explicitAnchorItem);
            if (idx >= 0 && listBox.ContainerFromIndex(idx) is Control container)
            {
                Point? pt = container.TranslatePoint(default, listBox);
                if (pt.HasValue)
                {
                    anchorIdx = idx;
                    anchorY = pt.Value.Y;
                }
            }
        }
        else
        {
            // Stay pinned to top when the user hasn't scrolled down, pause background anchor writes
            // during active user scrolling (<180ms), and avoid chasing rows under volatile sorts.
            if (sv.Offset.Y <= 0.5 ||
                !source.ShouldAnchorBackgroundTick ||
                (state.LastUserScrollTickMs > 0 && Environment.TickCount64 - state.LastUserScrollTickMs < 180))
            {
                return;
            }

            (anchorIdx, anchorY) = FindTopVisibleContainer(listBox);
        }

        if (anchorIdx < 0 || anchorIdx >= items.Count)
        {
            return;
        }

        state.AnchorItem = items[anchorIdx];
        state.FallbackNextItem = anchorIdx + 1 < items.Count ? items[anchorIdx + 1] : null;
        state.FallbackPrevItem = anchorIdx - 1 >= 0 ? items[anchorIdx - 1] : null;
        state.AnchorOldIndex = anchorIdx;
        state.AnchorOldY = anchorY;
        state.AnchorOldCumulativeY = ComputeCumulativeHeight(items, anchorIdx, source);
        state.AnchorOldOffsetY = sv.Offset.Y;
        state.IsExplicitAnchor = explicitAnchorItem is not null;
        state.HasAnchor = true;
    }

    private static void RestoreAnchor(ListBox listBox, AnchorState state)
    {
        if (!state.HasAnchor)
        {
            return;
        }

        state.HasAnchor = false;
        bool isExplicit = state.IsExplicitAnchor;
        int oldIdx = state.AnchorOldIndex;
        object? anchorItem = state.AnchorItem;
        object? fallbackNext = state.FallbackNextItem;
        object? fallbackPrev = state.FallbackPrevItem;
        state.AnchorItem = null;
        state.FallbackNextItem = null;
        state.FallbackPrevItem = null;

        if (state.Source is not { } source ||
            !listBox.IsVisible ||
            listBox.ItemsSource is not IList items ||
            items.Count == 0 ||
            GetScrollViewer(listBox, state) is not { } sv)
        {
            return;
        }

        int newIdx = -1;
        // O(1) fast path: check oldIdx first before linear scan.
        if (anchorItem is not null && oldIdx >= 0 && oldIdx < items.Count && ReferenceEquals(items[oldIdx], anchorItem))
        {
            newIdx = oldIdx;
        }
        else if (anchorItem is not null)
        {
            newIdx = FindReferenceIndex(items, anchorItem);
        }

        if (newIdx < 0 && fallbackNext is not null)
        {
            newIdx = FindReferenceIndex(items, fallbackNext);
        }

        if (newIdx < 0 && fallbackPrev is not null)
        {
            newIdx = FindReferenceIndex(items, fallbackPrev);
        }

        if (newIdx < 0)
        {
            return;
        }

        double newCumulativeY = ComputeCumulativeHeight(items, newIdx, source);
        double heightDelta = newCumulativeY - state.AnchorOldCumulativeY;

        // Fast path: if the anchor row stayed at the exact same index and cumulative height above
        // it did not change, skip ALL synchronous UpdateLayout() passes! (On explicit collapse near
        // the very bottom edge, allow clamp correction if Extent shrinks below current Offset+Viewport.)
        if (newIdx == oldIdx && Math.Abs(heightDelta) <= 0.25)
        {
            if (!isExplicit ||
                sv.Offset.Y <= 0.5 ||
                sv.Offset.Y + sv.Viewport.Height < sv.Extent.Height - 2.0)
            {
                return;
            }
        }

        state.IsRestoring = true;
        try
        {
            // Apply known height delta directly BEFORE flushing layout, cutting up to 3 full-window
            // synchronous UpdateLayout() passes down to at most 1.
            if (Math.Abs(heightDelta) > 0.25)
            {
                double preTarget = Math.Max(0.0, state.AnchorOldOffsetY + heightDelta);
                if (Math.Abs(preTarget - sv.Offset.Y) > 0.25)
                {
                    sv.Offset = new Vector(sv.Offset.X, preTarget);
                }
            }

            listBox.UpdateLayout();

            // Residual pass: cancel any VirtualizingStackPanel height-estimation drift so
            // the anchored row stays at its exact pre-update screen Y coordinate.
            if (listBox.ContainerFromIndex(newIdx) is Control realized)
            {
                Point? actualPt = realized.TranslatePoint(default, listBox);
                if (actualPt.HasValue)
                {
                    double residual = actualPt.Value.Y - state.AnchorOldY;
                    if (Math.Abs(residual) > 0.25)
                    {
                        double maxAfter = Math.Max(0.0, sv.Extent.Height - sv.Viewport.Height);
                        double corrected = Math.Clamp(sv.Offset.Y + residual, 0.0, maxAfter);
                        if (Math.Abs(corrected - sv.Offset.Y) > 0.25)
                        {
                            sv.Offset = new Vector(sv.Offset.X, corrected);
                            listBox.UpdateLayout();
                        }
                    }
                }
            }
        }
        finally
        {
            state.IsRestoring = false;
        }
    }

    private static (int Index, double Y) FindTopVisibleContainer(ListBox listBox)
    {
        if (listBox.ItemsPanelRoot is not Panel panel)
        {
            return (-1, 0);
        }

        int bestIdx = -1;
        double bestY = double.PositiveInfinity;
        int partialIdx = -1;
        double partialY = double.NegativeInfinity;

        foreach (Control child in panel.Children)
        {
            if (!child.IsVisible)
            {
                continue;
            }

            int idx = listBox.IndexFromContainer(child);
            if (idx < 0)
            {
                continue;
            }

            Point? pt = child.TranslatePoint(default, listBox);
            if (!pt.HasValue)
            {
                continue;
            }

            double y = pt.Value.Y;
            if (y >= -0.5)
            {
                if (y < bestY)
                {
                    bestY = y;
                    bestIdx = idx;
                }
            }
            else if (y + child.Bounds.Height > 0.5 && y > partialY)
            {
                partialY = y;
                partialIdx = idx;
            }
        }

        return bestIdx >= 0 ? (bestIdx, bestY) : (partialIdx, partialY);
    }

    private static double ComputeCumulativeHeight(IList items, int upToExclusive, ITreeScrollAnchorSource source)
    {
        double sum = 0;
        int limit = Math.Min(upToExclusive, items.Count);
        for (int i = 0; i < limit; i++)
        {
            object? item = items[i];
            if (item is not null)
            {
                sum += source.GetRowHeight(item);
            }
        }

        return sum;
    }

    private static int FindReferenceIndex(IList items, object target)
    {
        for (int i = 0; i < items.Count; i++)
        {
            if (ReferenceEquals(items[i], target))
            {
                return i;
            }
        }

        return -1;
    }
}
