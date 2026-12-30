using Avalonia;
using Avalonia.Controls;

namespace CtrlShiftEsc.UI.Controls;

/// <summary>
/// Shared mutable column-layout descriptor owned by a virtualized table view and consumed
/// directly by <see cref="FixedColumnsRowPanel"/> instances with zero ancestor-binding fanout
/// and zero per-row <see cref="Grid"/> layout solver overhead.
/// </summary>
public sealed class TableColumnLayout
{
    private readonly double[] _widths;
    private readonly bool[] _visible;
    private readonly HashSet<FixedColumnsRowPanel> _attachedPanels = [];
    private double _rowHeight = double.NaN;
    private bool _rowHeightDirty;
    private int _flexColumnIndex = -1;
    private double _flexMinWidth;
    private double _viewportWidth;
    private int _lastVisibleColumnIndex = -1;
    private int _version = 1;

    public TableColumnLayout(int columnCount, bool trackLastVisibleBorder = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columnCount);
        _widths = new double[columnCount];
        _visible = new bool[columnCount];
        Array.Fill(_visible, true);
        TrackLastVisibleBorder = trackLastVisibleBorder;
        RecomputeLastVisibleColumn();
    }

    public int ColumnCount => _widths.Length;

    public bool TrackLastVisibleBorder { get; }

    public int Version => _version;

    public double RowHeight => _rowHeight;

    public int LastVisibleColumnIndex => _lastVisibleColumnIndex;

    public int FlexColumnIndex => _flexColumnIndex;

    public double FlexMinWidth => _flexMinWidth;

    public double ViewportWidth => _viewportWidth;

    public void ConfigureFlexColumn(int columnIndex, double minWidth)
    {
        _flexColumnIndex = columnIndex;
        _flexMinWidth = minWidth;
    }

    public bool SetColumn(int index, double width, bool visible)
    {
        bool changed = false;
        if (Math.Abs(_widths[index] - width) > 0.01)
        {
            _widths[index] = width;
            changed = true;
        }

        if (_visible[index] != visible)
        {
            _visible[index] = visible;
            changed = true;
        }

        return changed;
    }

    public bool SetWidth(int index, double width)
    {
        if (Math.Abs(_widths[index] - width) <= 0.01)
        {
            return false;
        }

        _widths[index] = width;
        return true;
    }

    public bool SetVisible(int index, bool visible)
    {
        if (_visible[index] == visible)
        {
            return false;
        }

        _visible[index] = visible;
        return true;
    }

    public bool SetRowHeight(double height)
    {
        if ((double.IsNaN(_rowHeight) && double.IsNaN(height)) ||
            Math.Abs(_rowHeight - height) <= 0.01)
        {
            return false;
        }

        _rowHeight = height;
        _rowHeightDirty = true;
        return true;
    }

    public bool SetViewportWidth(double viewportWidth)
    {
        double clamped = double.IsFinite(viewportWidth) && viewportWidth > 0.0
            ? Math.Floor(viewportWidth)
            : 0.0;
        if (Math.Abs(_viewportWidth - clamped) <= 0.25)
        {
            return false;
        }

        _viewportWidth = clamped;
        return true;
    }

    public bool IsColumnVisible(int index) =>
        (uint)index < (uint)_visible.Length && _visible[index];

    public double GetColumnWidth(int index)
    {
        if ((uint)index >= (uint)_widths.Length || !_visible[index])
        {
            return 0.0;
        }

        if (index == _flexColumnIndex && _viewportWidth > 0.0)
        {
            double fixedSum = 0.0;
            for (int i = 0; i < _widths.Length; i++)
            {
                if (i != index && _visible[i])
                {
                    fixedSum += _widths[i];
                }
            }

            return Math.Max(_flexMinWidth, _viewportWidth - fixedSum);
        }

        return _widths[index];
    }

    public double GetTotalWidth()
    {
        double fixedSum = 0.0;
        for (int i = 0; i < _widths.Length; i++)
        {
            if (i != _flexColumnIndex && _visible[i])
            {
                fixedSum += _widths[i];
            }
        }

        if (_flexColumnIndex >= 0 && _flexColumnIndex < _widths.Length && _visible[_flexColumnIndex])
        {
            double flexW = _viewportWidth > 0.0
                ? Math.Max(_flexMinWidth, _viewportWidth - fixedSum)
                : Math.Max(_flexMinWidth, _widths[_flexColumnIndex]);
            return fixedSum + flexW;
        }

        return fixedSum;
    }

    public event Action<bool>? LayoutChanged;

    public void NotifyChanged()
    {
        bool heightChanged = _rowHeightDirty;
        _rowHeightDirty = false;
        RecomputeLastVisibleColumn();
        unchecked
        {
            _version++;
        }

        foreach (FixedColumnsRowPanel panel in _attachedPanels)
        {
            panel.OnLayoutChanged();
        }

        LayoutChanged?.Invoke(heightChanged);
    }

    internal void Register(FixedColumnsRowPanel panel) => _attachedPanels.Add(panel);

    internal void Unregister(FixedColumnsRowPanel panel) => _attachedPanels.Remove(panel);

    private void RecomputeLastVisibleColumn()
    {
        int last = -1;
        for (int i = _visible.Length - 1; i >= 0; i--)
        {
            if (_visible[i])
            {
                last = i;
                break;
            }
        }

        _lastVisibleColumnIndex = last;
    }
}

/// <summary>
/// O(C) fixed-column horizontal row panel driven by a shared <see cref="TableColumnLayout"/>.
/// Eliminates per-row <see cref="Grid"/> column solvers, <c>$parent</c> width/visibility bindings,
/// and post-layout ViewModel feedback loops for flex-fill trailing columns.
/// </summary>
public sealed class FixedColumnsRowPanel : Panel
{
    private TableColumnLayout? _layout;
    private int _appliedVersion = -1;
    private bool _isAttached;

    public TableColumnLayout? ColumnLayout
    {
        get => _layout;
        set
        {
            if (ReferenceEquals(_layout, value))
            {
                return;
            }

            if (_isAttached)
            {
                _layout?.Unregister(this);
            }

            _layout = value;
            _appliedVersion = -1;

            if (_isAttached && _layout is not null)
            {
                _layout.Register(this);
                SyncChildrenIfNeeded();
                InvalidateMeasure();
            }
        }
    }

    internal void OnLayoutChanged()
    {
        SyncChildrenIfNeeded();
        InvalidateMeasure();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttached = true;
        if (_layout is not null)
        {
            _layout.Register(this);
            SyncChildrenIfNeeded();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _isAttached = false;
        _layout?.Unregister(this);
        base.OnDetachedFromVisualTree(e);
    }

    private void SyncChildrenIfNeeded()
    {
        TableColumnLayout? layout = _layout;
        if (layout is null || _appliedVersion == layout.Version)
        {
            return;
        }

        _appliedVersion = layout.Version;

        var children = Children;
        int count = Math.Min(children.Count, layout.ColumnCount);
        int lastVisible = layout.LastVisibleColumnIndex;
        bool trackLast = layout.TrackLastVisibleBorder;

        for (int i = 0; i < count; i++)
        {
            Control child = children[i];
            bool vis = layout.IsColumnVisible(i);
            if (child.IsVisible != vis)
            {
                child.IsVisible = vis;
            }

            if (trackLast)
            {
                bool isLast = i == lastVisible;
                if (child.Classes.Contains("last-col") != isLast)
                {
                    child.Classes.Set("last-col", isLast);
                }
            }
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        TableColumnLayout? layout = _layout;
        if (layout is null)
        {
            return base.MeasureOverride(availableSize);
        }

        SyncChildrenIfNeeded();

        double rowH = !double.IsNaN(layout.RowHeight)
            ? layout.RowHeight
            : (double.IsFinite(Height) ? Height : (double.IsFinite(availableSize.Height) ? availableSize.Height : 28.0));

        var children = Children;
        int count = Math.Min(children.Count, layout.ColumnCount);
        double totalW = 0.0;

        for (int i = 0; i < count; i++)
        {
            if (!layout.IsColumnVisible(i))
            {
                continue;
            }

            double colW = layout.GetColumnWidth(i);
            children[i].Measure(new Size(colW, rowH));
            totalW += colW;
        }

        return new Size(totalW, rowH);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        TableColumnLayout? layout = _layout;
        if (layout is null)
        {
            return base.ArrangeOverride(finalSize);
        }

        SyncChildrenIfNeeded();

        double rowH = !double.IsNaN(layout.RowHeight)
            ? layout.RowHeight
            : (double.IsFinite(Height) ? Height : finalSize.Height);

        var children = Children;
        int count = Math.Min(children.Count, layout.ColumnCount);
        double x = 0.0;

        for (int i = 0; i < count; i++)
        {
            if (!layout.IsColumnVisible(i))
            {
                continue;
            }

            double colW = layout.GetColumnWidth(i);
            children[i].Arrange(new Rect(x, 0.0, colW, rowH));
            x += colW;
        }

        return new Size(Math.Max(finalSize.Width, x), rowH);
    }
}
