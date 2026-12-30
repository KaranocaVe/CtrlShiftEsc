using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Generators;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;
using CtrlShiftEsc.UI.Helpers;

namespace CtrlShiftEsc.UI.Controls;

/// <summary>
/// High-performance virtualizing stack panel that recycles realized item containers IN-PLACE
/// (keeping pooled containers attached in <see cref="Panel.Children"/> with <c>IsVisible = false</c>
/// instead of calling <see cref="VirtualizingPanel.RemoveInternalChild"/> and
/// <see cref="VirtualizingPanel.AddInternalChild"/> on every recycled row).
/// Eliminates per-scroll-frame logical/visual tree detachment, style re-matching, DynamicResource
/// re-subscription, and height-estimation scrollbar drift while preserving full Avalonia
/// <see cref="ItemContainerGenerator"/>, selection, keyboard navigation, and <c>ScrollIntoView</c>
/// semantics.
/// </summary>
public sealed class InPlaceVirtualizingStackPanel : VirtualizingPanel
{
    private const int MaxRecyclePoolPerKey = 64;
    private static readonly object DefaultRecycleKey = new();

    public static readonly StyledProperty<double> CacheLengthProperty =
        AvaloniaProperty.Register<InPlaceVirtualizingStackPanel, double>(nameof(CacheLength), 0.5);

    private static readonly AttachedProperty<object?> ContainerRecycleKeyProperty =
        AvaloniaProperty.RegisterAttached<InPlaceVirtualizingStackPanel, Control, object?>("ContainerRecycleKey");

    private List<Control?> _realized = [];
    private List<Control?> _nextRealized = [];
    private int _firstRealizedIndex = -1;
    private int _lastRealizedIndex = -1;
    private readonly Dictionary<Control, int> _containerToIndex = [];
    private readonly Dictionary<object, Stack<Control>> _recyclePool = [];

    private Control? _focusedContainer;
    private int _focusedIndex = -1;

    private double[] _itemTops = [];
    private int _cachedItemCount = -1;
    private int _cachedMetricsVersion = -1;
    private bool _heightsDirty = true;
    private double _fallbackRowHeight = 28.0;

    private Rect _viewport;
    private bool _hasViewport;
    private double _realizedStartY;
    private double _realizedEndY;
    private bool _isInLayout;

    static InPlaceVirtualizingStackPanel()
    {
        CacheLengthProperty.Changed.AddClassHandler<InPlaceVirtualizingStackPanel>(
            static (panel, _) => panel.InvalidateMeasure());
    }

    public double CacheLength
    {
        get => GetValue(CacheLengthProperty);
        set => SetValue(CacheLengthProperty, value);
    }

    /// <summary>
    /// Invalidates cached cumulative row Y-offsets (e.g. after Compact &lt;-&gt; Default density changes).
    /// </summary>
    public void InvalidateRowMetrics()
    {
        _heightsDirty = true;
        InvalidateMeasure();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        EffectiveViewportChanged += OnEffectiveViewportChanged;
        _heightsDirty = true;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        EffectiveViewportChanged -= OnEffectiveViewportChanged;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnItemsControlChanged(ItemsControl? oldValue)
    {
        base.OnItemsControlChanged(oldValue);
        if (oldValue is not null)
        {
            ClearAllContainers(oldValue);
        }

        _heightsDirty = true;
        InvalidateMeasure();
    }

    private void OnEffectiveViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        if (_isInLayout)
        {
            return;
        }

        Rect raw = e.EffectiveViewport;
        if (raw.Height <= 0.0 && raw.Width <= 0.0)
        {
            return;
        }

        Rect vp = Bounds.Height > 0.5 && Bounds.Width > 0.5
            ? raw.Intersect(new Rect(Bounds.Size))
            : raw;
        if (vp.Height <= 0.0 && raw.Height > 0.0)
        {
            vp = new Rect(Math.Max(0.0, raw.X), Math.Max(0.0, raw.Y), Math.Max(0.0, raw.Width), raw.Height);
        }

        _viewport = vp;
        _hasViewport = true;

        int itemCount = Items.Count;
        if (itemCount == 0)
        {
            return;
        }

        if (_firstRealizedIndex < 0)
        {
            InvalidateMeasure();
            return;
        }

        double viewTop = Math.Max(0.0, vp.Top);
        double viewBottom = Math.Max(viewTop, vp.Bottom);
        double cacheFactor = Math.Clamp(CacheLength, 0.0, 2.0);
        double margin = cacheFactor > 0.0 ? Math.Min(80.0, vp.Height * 0.15) : 0.0;

        bool needMoreAbove = _firstRealizedIndex > 0 && viewTop < _realizedStartY + margin;
        bool needMoreBelow = _lastRealizedIndex < itemCount - 1 && viewBottom > _realizedEndY - margin;
        if (needMoreAbove || needMoreBelow)
        {
            InvalidateMeasure();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (ItemsControl is null)
        {
            return default;
        }

        _isInLayout = true;
        try
        {
            IReadOnlyList<object?> items = Items;
            int count = items.Count;
            double minWidth = GetColumnLayoutWidth();

            if (count == 0)
            {
                RecycleAllInPlace();
                _cachedItemCount = 0;
                _heightsDirty = false;
                return new Size(minWidth, 0.0);
            }

            if (_focusedContainer is not null && !_focusedContainer.IsKeyboardFocusWithin)
            {
                ForceRecycleFocused();
            }

            EnsureItemTops(items);
            double totalHeight = _itemTops[count];

            double viewTop;
            double viewBottom;
            if (_hasViewport && _viewport.Height > 0.5)
            {
                viewTop = Math.Max(0.0, _viewport.Top);
                viewBottom = Math.Max(viewTop + 1.0, _viewport.Bottom);
            }
            else
            {
                viewTop = 0.0;
                viewBottom = double.IsFinite(availableSize.Height) && availableSize.Height > 0.5
                    ? availableSize.Height
                    : 760.0;
            }

            double cacheFactor = Math.Clamp(CacheLength, 0.0, 2.0);
            double buffer = (viewBottom - viewTop) * cacheFactor;
            double extTop = Math.Max(0.0, viewTop - buffer);
            double extBottom = Math.Min(totalHeight, viewBottom + buffer);

            int targetFirst = FindIndexAtOffset(extTop, count);
            int targetLast = FindIndexAtOffset(Math.Max(extTop, extBottom - 0.01), count);
            if (targetLast < targetFirst)
            {
                targetLast = targetFirst;
            }

            // 1. Recycle containers outside the new realized window FIRST so they can be
            //    immediately reused from _recyclePool in Step 2 without growing peak container count.
            if (_firstRealizedIndex >= 0)
            {
                for (int i = 0; i < _realized.Count; i++)
                {
                    Control? c = _realized[i];
                    if (c is null)
                    {
                        continue;
                    }

                    int idx = _firstRealizedIndex + i;
                    if (idx < targetFirst || idx > targetLast)
                    {
                        RecycleContainer(c, idx);
                    }
                }
            }

            // 2. Populate the contiguous realized window [targetFirst .. targetLast], reusing
            //    still-visible overlap containers untouched and acquiring newly entered ones in-place.
            _nextRealized.Clear();
            int targetLen = targetLast - targetFirst + 1;
            if (_nextRealized.Capacity < targetLen)
            {
                _nextRealized.Capacity = targetLen;
            }

            for (int idx = targetFirst; idx <= targetLast; idx++)
            {
                Control? existing = (_firstRealizedIndex >= 0 && idx >= _firstRealizedIndex && idx <= _lastRealizedIndex)
                    ? _realized[idx - _firstRealizedIndex]
                    : null;

                Control container = existing ?? AcquireContainer(items[idx], idx);
                _nextRealized.Add(container);
            }

            (_realized, _nextRealized) = (_nextRealized, _realized);
            _nextRealized.Clear();

            _firstRealizedIndex = targetFirst;
            _lastRealizedIndex = targetLast;
            _realizedStartY = _itemTops[targetFirst];
            _realizedEndY = _itemTops[targetLast + 1];

            // 3. Measure only realized containers (and any parked focused container).
            double childAvailW = double.IsFinite(availableSize.Width)
                ? availableSize.Width
                : double.PositiveInfinity;
            double maxW = minWidth;

            for (int i = 0; i < _realized.Count; i++)
            {
                Control? c = _realized[i];
                if (c is null)
                {
                    continue;
                }

                int idx = _firstRealizedIndex + i;
                double rowH = _itemTops[idx + 1] - _itemTops[idx];
                c.Measure(new Size(childAvailW, rowH));
                if (c.DesiredSize.Width > maxW)
                {
                    maxW = c.DesiredSize.Width;
                }
            }

            if (_focusedContainer is not null && _focusedIndex >= 0 && _focusedIndex < count)
            {
                double rowH = _itemTops[_focusedIndex + 1] - _itemTops[_focusedIndex];
                _focusedContainer.Measure(new Size(childAvailW, rowH));
                if (_focusedContainer.DesiredSize.Width > maxW)
                {
                    maxW = _focusedContainer.DesiredSize.Width;
                }
            }

            return new Size(maxW, totalHeight);
        }
        finally
        {
            _isInLayout = false;
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_firstRealizedIndex >= 0 && _cachedItemCount > 0)
        {
            double arrangeW = Math.Max(finalSize.Width, GetColumnLayoutWidth());
            for (int i = 0; i < _realized.Count; i++)
            {
                Control? c = _realized[i];
                if (c is null)
                {
                    continue;
                }

                int idx = _firstRealizedIndex + i;
                if (idx >= _cachedItemCount)
                {
                    break;
                }

                double top = _itemTops[idx];
                double h = _itemTops[idx + 1] - top;
                c.Arrange(new Rect(0.0, top, arrangeW, h));
            }

            if (_focusedContainer is not null && _focusedIndex >= 0 && _focusedIndex < _cachedItemCount)
            {
                double top = _itemTops[_focusedIndex];
                double h = _itemTops[_focusedIndex + 1] - top;
                _focusedContainer.Arrange(new Rect(0.0, top, arrangeW, h));
            }
        }

        return finalSize;
    }

    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
    {
        base.OnItemsChanged(items, e);
        if (ItemsControl is null)
        {
            return;
        }

        ItemContainerGenerator gen = ItemsControl.ItemContainerGenerator;

        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                HandleItemsAdded(gen, e.NewStartingIndex, e.NewItems?.Count ?? 0);
                break;

            case NotifyCollectionChangedAction.Remove:
                HandleItemsRemoved(gen, e.OldStartingIndex, e.OldItems?.Count ?? 0);
                break;

            case NotifyCollectionChangedAction.Replace:
                HandleItemsReplaced(e.NewStartingIndex >= 0 ? e.NewStartingIndex : e.OldStartingIndex,
                    Math.Max(e.NewItems?.Count ?? 0, e.OldItems?.Count ?? 0));
                break;

            case NotifyCollectionChangedAction.Move:
                HandleItemsMoved(gen, e.OldStartingIndex, e.NewStartingIndex, e.NewItems?.Count ?? 1);
                break;

            case NotifyCollectionChangedAction.Reset:
            default:
                RecycleAllInPlace();
                break;
        }

        _heightsDirty = true;
        InvalidateMeasure();
    }

    private void HandleItemsAdded(ItemContainerGenerator gen, int startIdx, int count)
    {
        if (count <= 0 || startIdx < 0)
        {
            return;
        }

        if (_focusedContainer is not null && _focusedIndex >= startIdx)
        {
            int oldIdx = _focusedIndex;
            _focusedIndex += count;
            gen.ItemContainerIndexChanged(_focusedContainer, oldIdx, _focusedIndex);
        }

        if (_firstRealizedIndex < 0)
        {
            return;
        }

        if (startIdx <= _firstRealizedIndex)
        {
            for (int i = _realized.Count - 1; i >= 0; i--)
            {
                if (_realized[i] is { } c)
                {
                    int oldIdx = _firstRealizedIndex + i;
                    int newIdx = oldIdx + count;
                    _containerToIndex[c] = newIdx;
                    gen.ItemContainerIndexChanged(c, oldIdx, newIdx);
                }
            }

            _firstRealizedIndex += count;
            _lastRealizedIndex += count;
        }
        else if (startIdx <= _lastRealizedIndex)
        {
            int localPos = startIdx - _firstRealizedIndex;
            for (int i = _realized.Count - 1; i >= localPos; i--)
            {
                if (_realized[i] is { } c)
                {
                    int oldIdx = _firstRealizedIndex + i;
                    int newIdx = oldIdx + count;
                    _containerToIndex[c] = newIdx;
                    gen.ItemContainerIndexChanged(c, oldIdx, newIdx);
                }
            }

            for (int k = 0; k < count; k++)
            {
                _realized.Insert(localPos, null);
            }

            _lastRealizedIndex += count;
        }
    }

    private void HandleItemsRemoved(ItemContainerGenerator gen, int startIdx, int count)
    {
        if (count <= 0 || startIdx < 0)
        {
            return;
        }

        int endIdx = startIdx + count - 1;

        if (_focusedContainer is not null)
        {
            if (_focusedIndex >= startIdx && _focusedIndex <= endIdx)
            {
                ForceRecycleFocused();
            }
            else if (_focusedIndex > endIdx)
            {
                int oldIdx = _focusedIndex;
                _focusedIndex -= count;
                gen.ItemContainerIndexChanged(_focusedContainer, oldIdx, _focusedIndex);
            }
        }

        if (_firstRealizedIndex < 0)
        {
            return;
        }

        if (endIdx < _firstRealizedIndex)
        {
            for (int i = 0; i < _realized.Count; i++)
            {
                if (_realized[i] is { } c)
                {
                    int oldIdx = _firstRealizedIndex + i;
                    int newIdx = oldIdx - count;
                    _containerToIndex[c] = newIdx;
                    gen.ItemContainerIndexChanged(c, oldIdx, newIdx);
                }
            }

            _firstRealizedIndex -= count;
            _lastRealizedIndex -= count;
        }
        else if (startIdx <= _lastRealizedIndex)
        {
            int overlapStart = Math.Max(startIdx, _firstRealizedIndex);
            int overlapEnd = Math.Min(endIdx, _lastRealizedIndex);
            int localStart = overlapStart - _firstRealizedIndex;
            int localCount = overlapEnd - overlapStart + 1;

            for (int i = localStart; i < localStart + localCount; i++)
            {
                if (_realized[i] is { } c)
                {
                    RecycleContainerOnRemove(c);
                }
            }

            _realized.RemoveRange(localStart, localCount);

            int shiftAbove = Math.Max(0, _firstRealizedIndex - startIdx);
            int newFirst = _firstRealizedIndex - shiftAbove;

            if (_realized.Count == 0)
            {
                _firstRealizedIndex = -1;
                _lastRealizedIndex = -1;
                return;
            }

            for (int i = 0; i < _realized.Count; i++)
            {
                if (_realized[i] is { } c)
                {
                    int oldIdx = _containerToIndex.TryGetValue(c, out int prev) ? prev : newFirst + i;
                    int newIdx = newFirst + i;
                    if (oldIdx != newIdx)
                    {
                        _containerToIndex[c] = newIdx;
                        gen.ItemContainerIndexChanged(c, oldIdx, newIdx);
                    }
                }
            }

            _firstRealizedIndex = newFirst;
            _lastRealizedIndex = newFirst + _realized.Count - 1;
        }
    }

    private void HandleItemsReplaced(int startIdx, int count)
    {
        if (count <= 0 || startIdx < 0)
        {
            return;
        }

        int endIdx = startIdx + count - 1;
        if (_focusedContainer is not null && _focusedIndex >= startIdx && _focusedIndex <= endIdx)
        {
            ForceRecycleFocused();
        }

        if (_firstRealizedIndex < 0 || endIdx < _firstRealizedIndex || startIdx > _lastRealizedIndex)
        {
            return;
        }

        int overlapStart = Math.Max(startIdx, _firstRealizedIndex);
        int overlapEnd = Math.Min(endIdx, _lastRealizedIndex);
        for (int idx = overlapStart; idx <= overlapEnd; idx++)
        {
            int local = idx - _firstRealizedIndex;
            if (_realized[local] is { } c)
            {
                RecycleContainerOnRemove(c);
                _realized[local] = null;
            }
        }
    }

    private void HandleItemsMoved(ItemContainerGenerator gen, int oldIdx, int newIdx, int count)
    {
        if (count != 1 || oldIdx < 0 || newIdx < 0)
        {
            RecycleAllInPlace();
            return;
        }

        if (oldIdx == newIdx)
        {
            return;
        }

        // Preserve any container moving within or touching the realized window cleanly by
        // extracting the slot at oldIdx and re-inserting at newIdx with exact index notifications.
        Control? moved = null;
        bool wasFocused = _focusedContainer is not null && _focusedIndex == oldIdx;
        if (wasFocused)
        {
            _focusedIndex = newIdx;
            gen.ItemContainerIndexChanged(_focusedContainer!, oldIdx, newIdx);
        }
        else if (_focusedContainer is not null)
        {
            if (oldIdx < _focusedIndex && newIdx >= _focusedIndex)
            {
                int prev = _focusedIndex--;
                gen.ItemContainerIndexChanged(_focusedContainer, prev, _focusedIndex);
            }
            else if (oldIdx > _focusedIndex && newIdx <= _focusedIndex)
            {
                int prev = _focusedIndex++;
                gen.ItemContainerIndexChanged(_focusedContainer, prev, _focusedIndex);
            }
        }

        if (_firstRealizedIndex < 0)
        {
            return;
        }

        // 1. Remove oldIdx from realized tracking (keeping container alive if newIdx is also in window).
        bool oldInWindow = oldIdx >= _firstRealizedIndex && oldIdx <= _lastRealizedIndex;
        if (oldInWindow)
        {
            int localOld = oldIdx - _firstRealizedIndex;
            moved = _realized[localOld];
            _realized.RemoveAt(localOld);
            if (_realized.Count == 0)
            {
                _firstRealizedIndex = -1;
                _lastRealizedIndex = -1;
            }
            else
            {
                _lastRealizedIndex--;
            }
        }
        else if (oldIdx < _firstRealizedIndex)
        {
            _firstRealizedIndex--;
            _lastRealizedIndex--;
        }

        // 2. Insert at newIdx in realized tracking.
        if (_firstRealizedIndex >= 0)
        {
            if (newIdx <= _firstRealizedIndex)
            {
                if (moved is not null)
                {
                    if (newIdx == _firstRealizedIndex)
                    {
                        _realized.Insert(0, moved);
                        _lastRealizedIndex++;
                        moved = null;
                    }
                    else
                    {
                        _firstRealizedIndex++;
                        _lastRealizedIndex++;
                    }
                }
                else
                {
                    _firstRealizedIndex++;
                    _lastRealizedIndex++;
                }
            }
            else if (newIdx <= _lastRealizedIndex + 1)
            {
                int localNew = newIdx - _firstRealizedIndex;
                _realized.Insert(localNew, moved);
                _lastRealizedIndex++;
                moved = null;
            }
        }

        if (moved is not null)
        {
            RecycleContainer(moved, newIdx);
        }

        // 3. Re-sync container-to-index map and notify generator for any shifted containers.
        if (_firstRealizedIndex >= 0)
        {
            for (int i = 0; i < _realized.Count; i++)
            {
                if (_realized[i] is { } c)
                {
                    int targetIdx = _firstRealizedIndex + i;
                    int prevIdx = _containerToIndex.TryGetValue(c, out int p) ? p : targetIdx;
                    if (prevIdx != targetIdx)
                    {
                        _containerToIndex[c] = targetIdx;
                        gen.ItemContainerIndexChanged(c, prevIdx, targetIdx);
                    }
                }
            }
        }
    }

    private Control AcquireContainer(object? item, int index)
    {
        if (_focusedContainer is not null && _focusedIndex == index)
        {
            Control reclaimed = _focusedContainer;
            _focusedContainer = null;
            _focusedIndex = -1;
            _containerToIndex[reclaimed] = index;
            return reclaimed;
        }

        ItemContainerGenerator gen = ItemsControl!.ItemContainerGenerator;
        bool needsContainer = gen.NeedsContainer(item, index, out object? recycleKey);
        if (!needsContainer && item is Control ownControl)
        {
            if (ownControl.Parent is null)
            {
                AddInternalChild(ownControl);
            }

            ownControl.IsVisible = true;
            _containerToIndex[ownControl] = index;
            return ownControl;
        }

        object poolKey = recycleKey ?? DefaultRecycleKey;
        if (_recyclePool.TryGetValue(poolKey, out Stack<Control>? stack) && stack.Count > 0)
        {
            Control recycled = stack.Pop();
            recycled.IsVisible = true;
            gen.PrepareItemContainer(recycled, item, index);
            gen.ItemContainerPrepared(recycled, item, index);
            _containerToIndex[recycled] = index;
            return recycled;
        }

        Control created = gen.CreateContainer(item, index, recycleKey);
        created.SetValue(ContainerRecycleKeyProperty, poolKey);
        gen.PrepareItemContainer(created, item, index);
        AddInternalChild(created);
        gen.ItemContainerPrepared(created, item, index);
        _containerToIndex[created] = index;
        return created;
    }

    private void RecycleContainer(Control container, int index)
    {
        _containerToIndex.Remove(container);

        if (container.IsKeyboardFocusWithin && _focusedContainer is null)
        {
            _focusedContainer = container;
            _focusedIndex = index;
            return;
        }

        PushToPoolInPlace(container);
    }

    private void RecycleContainerOnRemove(Control container)
    {
        _containerToIndex.Remove(container);
        PushToPoolInPlace(container);
    }

    private void ForceRecycleFocused()
    {
        if (_focusedContainer is null)
        {
            return;
        }

        Control focused = _focusedContainer;
        _focusedContainer = null;
        _focusedIndex = -1;
        PushToPoolInPlace(focused);
    }

    private void PushToPoolInPlace(Control container)
    {
        ItemContainerGenerator? gen = ItemsControl?.ItemContainerGenerator;
        gen?.ClearItemContainer(container);

        object? poolKey = container.GetValue(ContainerRecycleKeyProperty);
        if (poolKey is null)
        {
            RemoveInternalChild(container);
            return;
        }

        if (!_recyclePool.TryGetValue(poolKey, out Stack<Control>? stack))
        {
            stack = new Stack<Control>();
            _recyclePool[poolKey] = stack;
        }

        if (stack.Count >= MaxRecyclePoolPerKey)
        {
            RemoveInternalChild(container);
            return;
        }

        // CRITICAL: Keep pooled container attached in Panel.Children with IsVisible = false!
        // Never call RemoveInternalChild on normal scroll recycles so style instances,
        // DynamicResource subscriptions, and compiled bindings survive across recycles.
        container.IsVisible = false;
        stack.Push(container);
    }

    private void RecycleAllInPlace()
    {
        ForceRecycleFocused();
        for (int i = 0; i < _realized.Count; i++)
        {
            if (_realized[i] is { } c)
            {
                _containerToIndex.Remove(c);
                PushToPoolInPlace(c);
            }
        }

        _realized.Clear();
        _containerToIndex.Clear();
        _firstRealizedIndex = -1;
        _lastRealizedIndex = -1;
        _realizedStartY = 0.0;
        _realizedEndY = 0.0;
    }

    private void ClearAllContainers(ItemsControl oldOwner)
    {
        ItemContainerGenerator gen = oldOwner.ItemContainerGenerator;
        if (_focusedContainer is not null)
        {
            gen.ClearItemContainer(_focusedContainer);
            RemoveInternalChild(_focusedContainer);
            _focusedContainer = null;
            _focusedIndex = -1;
        }

        for (int i = 0; i < _realized.Count; i++)
        {
            if (_realized[i] is { } c)
            {
                gen.ClearItemContainer(c);
                RemoveInternalChild(c);
            }
        }

        _realized.Clear();
        _containerToIndex.Clear();

        foreach (Stack<Control> stack in _recyclePool.Values)
        {
            while (stack.Count > 0)
            {
                Control pooled = stack.Pop();
                RemoveInternalChild(pooled);
            }
        }

        _recyclePool.Clear();
        _firstRealizedIndex = -1;
        _lastRealizedIndex = -1;
        _realizedStartY = 0.0;
        _realizedEndY = 0.0;
    }

    private void EnsureItemTops(IReadOnlyList<object?> items)
    {
        int count = items.Count;
        ITreeScrollAnchorSource? anchorSource = ItemsControl?.DataContext as ITreeScrollAnchorSource;
        int metricsVersion = anchorSource?.RowMetricsVersion ?? 0;

        if (!_heightsDirty && _cachedItemCount == count && _cachedMetricsVersion == metricsVersion)
        {
            // Fast sanity check in case density changed without explicit InvalidateRowMetrics call.
            double firstH = ResolveItemHeight(items, 0);
            if (Math.Abs((_itemTops[1] - _itemTops[0]) - firstH) <= 0.01)
            {
                return;
            }
        }

        if (_itemTops.Length < count + 1)
        {
            int nextCap = Math.Max(count + 1, _itemTops.Length * 2);
            _itemTops = new double[nextCap];
        }

        double uniformFallback = GetUniformRowHeightFallback();

        double y = 0.0;
        _itemTops[0] = 0.0;
        for (int i = 0; i < count; i++)
        {
            double h = uniformFallback;
            if (anchorSource is not null && items[i] is { } item)
            {
                double exact = anchorSource.GetRowHeight(item);
                if (exact > 0.0 && double.IsFinite(exact))
                {
                    h = exact;
                }
            }

            y += h;
            _itemTops[i + 1] = y;
        }

        _cachedItemCount = count;
        _cachedMetricsVersion = metricsVersion;
        _heightsDirty = false;
    }

    private double ResolveItemHeight(IReadOnlyList<object?> items, int index)
    {
        if (ItemsControl?.DataContext is ITreeScrollAnchorSource anchorSource &&
            index >= 0 &&
            index < items.Count &&
            items[index] is { } item)
        {
            double exact = anchorSource.GetRowHeight(item);
            if (exact > 0.0 && double.IsFinite(exact))
            {
                return exact;
            }
        }

        return GetUniformRowHeightFallback();
    }

    private double GetUniformRowHeightFallback()
    {
        if (ItemsControl is RecyclingListBox { ColumnLayout: { } layout } &&
            double.IsFinite(layout.RowHeight) &&
            layout.RowHeight > 0.0)
        {
            _fallbackRowHeight = layout.RowHeight;
            return layout.RowHeight;
        }

        return _fallbackRowHeight;
    }

    private double GetColumnLayoutWidth() =>
        ItemsControl is RecyclingListBox { ColumnLayout: { } layout }
            ? layout.GetTotalWidth()
            : 0.0;

    private int FindIndexAtOffset(double y, int count)
    {
        if (count <= 1 || y <= 0.0)
        {
            return 0;
        }

        if (y >= _itemTops[count])
        {
            return count - 1;
        }

        int lo = 0;
        int hi = count - 1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (_itemTops[mid + 1] <= y)
            {
                lo = mid + 1;
            }
            else if (_itemTops[mid] > y)
            {
                hi = mid - 1;
            }
            else
            {
                return mid;
            }
        }

        return Math.Clamp(lo, 0, count - 1);
    }

    protected override Control? ContainerFromIndex(int index)
    {
        if (index < 0)
        {
            return null;
        }

        if (_focusedContainer is not null && _focusedIndex == index)
        {
            return _focusedContainer;
        }

        if (_firstRealizedIndex >= 0 && index >= _firstRealizedIndex && index <= _lastRealizedIndex)
        {
            return _realized[index - _firstRealizedIndex];
        }

        return null;
    }

    protected override int IndexFromContainer(Control container)
    {
        if (_containerToIndex.TryGetValue(container, out int idx))
        {
            return idx;
        }

        if (ReferenceEquals(container, _focusedContainer))
        {
            return _focusedIndex;
        }

        return -1;
    }

    protected override IEnumerable<Control> GetRealizedContainers()
    {
        for (int i = 0; i < _realized.Count; i++)
        {
            if (_realized[i] is { } c)
            {
                yield return c;
            }
        }

        if (_focusedContainer is not null)
        {
            yield return _focusedContainer;
        }
    }

    protected override Control? ScrollIntoView(int index)
    {
        IReadOnlyList<object?> items = Items;
        if (index < 0 || index >= items.Count || !IsEffectivelyVisible)
        {
            return null;
        }

        if (ContainerFromIndex(index) is { } existing)
        {
            existing.BringIntoView();
            return existing;
        }

        EnsureItemTops(items);
        double itemTop = _itemTops[index];
        double itemBottom = _itemTops[index + 1];

        ScrollViewer? sv = this.FindAncestorOfType<ScrollViewer>();
        if (sv is not null)
        {
            double viewH = sv.Viewport.Height > 0.5
                ? sv.Viewport.Height
                : (Bounds.Height > 0.5 ? Bounds.Height : 400.0);
            double maxOff = Math.Max(0.0, _itemTops[items.Count] - viewH);
            double curOff = sv.Offset.Y;
            double targetOff = curOff;
            if (itemTop < curOff)
            {
                targetOff = itemTop;
            }
            else if (itemBottom > curOff + viewH)
            {
                targetOff = itemBottom - viewH;
            }

            targetOff = Math.Clamp(targetOff, 0.0, maxOff);
            sv.Offset = new Vector(sv.Offset.X, targetOff);
            _viewport = new Rect(sv.Offset.X, targetOff, Math.Max(1.0, sv.Viewport.Width), viewH);
            _hasViewport = true;
            InvalidateMeasure();
            sv.UpdateLayout();
            return ContainerFromIndex(index);
        }

        return null;
    }

    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap)
    {
        int count = Items.Count;
        if (count == 0)
        {
            return null;
        }

        int fromIndex = from is Control fromControl ? IndexFromContainer(fromControl) : -1;
        int targetIndex = fromIndex;

        switch (direction)
        {
            case NavigationDirection.First:
                targetIndex = 0;
                break;
            case NavigationDirection.Last:
                targetIndex = count - 1;
                break;
            case NavigationDirection.Previous:
            case NavigationDirection.Up:
                targetIndex = fromIndex < 0 ? 0 : fromIndex - 1;
                break;
            case NavigationDirection.Next:
            case NavigationDirection.Down:
                targetIndex = fromIndex < 0 ? 0 : fromIndex + 1;
                break;
            case NavigationDirection.PageUp:
                {
                    EnsureItemTops(Items);
                    int baseIdx = Math.Clamp(fromIndex, 0, count - 1);
                    double pageH = _hasViewport && _viewport.Height > 0.5 ? _viewport.Height : 400.0;
                    targetIndex = FindIndexAtOffset(Math.Max(0.0, _itemTops[baseIdx] - pageH), count);
                    break;
                }
            case NavigationDirection.PageDown:
                {
                    EnsureItemTops(Items);
                    int baseIdx = Math.Clamp(fromIndex, 0, count - 1);
                    double pageH = _hasViewport && _viewport.Height > 0.5 ? _viewport.Height : 400.0;
                    targetIndex = FindIndexAtOffset(Math.Min(_itemTops[count], _itemTops[baseIdx] + pageH), count);
                    break;
                }
            default:
                return null;
        }

        if (wrap)
        {
            if (targetIndex < 0) targetIndex = count - 1;
            else if (targetIndex >= count) targetIndex = 0;
        }
        else
        {
            if (targetIndex < 0 || targetIndex >= count)
            {
                return null;
            }
        }

        return ScrollIntoView(targetIndex);
    }
}
