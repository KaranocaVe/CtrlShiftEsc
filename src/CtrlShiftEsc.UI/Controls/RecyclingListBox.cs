using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Metadata;

namespace CtrlShiftEsc.UI.Controls;

/// <summary>
/// High-performance virtualizing <see cref="ListBox"/> that preserves inflated row visual trees
/// across <see cref="VirtualizingStackPanel"/> container recycles instead of tearing down and
/// re-inflating XAML <see cref="DataTemplate"/>s on every scroll frame.
/// Supports split recycle pools via <see cref="SecondaryRowTemplate"/> + <see cref="UseSecondaryTemplate"/>
/// and direct O(1) <see cref="TableColumnLayout"/> attachment onto <see cref="FixedColumnsRowPanel"/> roots.
/// </summary>
public sealed class RecyclingListBox : ListBox
{
    private static readonly object PrimaryRecycleKey = new();
    private static readonly object SecondaryRecycleKey = new();

    public static readonly AttachedProperty<Control?> RowVisualProperty =
        AvaloniaProperty.RegisterAttached<RecyclingListBox, ListBoxItem, Control?>("RowVisual");

    public static readonly StyledProperty<IDataTemplate?> RowTemplateProperty =
        AvaloniaProperty.Register<RecyclingListBox, IDataTemplate?>(nameof(RowTemplate));

    public static readonly StyledProperty<IDataTemplate?> SecondaryRowTemplateProperty =
        AvaloniaProperty.Register<RecyclingListBox, IDataTemplate?>(nameof(SecondaryRowTemplate));

    private TableColumnLayout? _columnLayout;

    public RecyclingListBox()
    {
        Classes.Add("recycling");
    }

    protected override Type StyleKeyOverride => typeof(ListBox);

    public static Control? GetRowVisual(ListBoxItem item) => item.GetValue(RowVisualProperty);

    public static void SetRowVisual(ListBoxItem item, Control? value) => item.SetValue(RowVisualProperty, value);

    [InheritDataTypeFromItems(nameof(ItemsSource))]
    public IDataTemplate? RowTemplate
    {
        get => GetValue(RowTemplateProperty);
        set => SetValue(RowTemplateProperty, value);
    }

    [InheritDataTypeFromItems(nameof(ItemsSource))]
    public IDataTemplate? SecondaryRowTemplate
    {
        get => GetValue(SecondaryRowTemplateProperty);
        set => SetValue(SecondaryRowTemplateProperty, value);
    }

    /// <summary>
    /// Optional predicate selecting <see cref="SecondaryRowTemplate"/> (and an isolated recycle pool)
    /// for heterogeneous rows such as tier headers in <c>ProcessesView</c>.
    /// </summary>
    public Func<object?, bool>? UseSecondaryTemplate { get; set; }

    /// <summary>
    /// Shared <see cref="TableColumnLayout"/> injected directly onto every created
    /// <see cref="FixedColumnsRowPanel"/> row root (zero ancestor bindings).
    /// </summary>
    public TableColumnLayout? ColumnLayout
    {
        get => _columnLayout;
        set
        {
            if (ReferenceEquals(_columnLayout, value))
            {
                return;
            }

            if (_columnLayout is not null)
            {
                _columnLayout.LayoutChanged -= OnColumnLayoutChanged;
            }

            _columnLayout = value;
            if (_columnLayout is not null)
            {
                _columnLayout.LayoutChanged += OnColumnLayoutChanged;
            }

            foreach (Control container in GetRealizedContainers())
            {
                if (container is ListBoxItem lbi && GetRowVisual(lbi) is FixedColumnsRowPanel panel)
                {
                    panel.ColumnLayout = value;
                }
            }

            InvalidateRowMetrics();
        }
    }

    public void InvalidateRowMetrics(bool rowHeightChanged = true)
    {
        if (ItemsPanelRoot is InPlaceVirtualizingStackPanel panel)
        {
            if (rowHeightChanged)
            {
                panel.InvalidateRowMetrics();
            }
            else
            {
                panel.InvalidateMeasure();
            }
        }
    }

    private void OnColumnLayoutChanged(bool rowHeightChanged)
    {
        InvalidateRowMetrics(rowHeightChanged);
    }

    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey)
    {
        if (SecondaryRowTemplate is not null && UseSecondaryTemplate?.Invoke(item) == true)
        {
            recycleKey = SecondaryRecycleKey;
            return true;
        }

        recycleKey = PrimaryRecycleKey;
        return true;
    }

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey)
    {
        var lbi = new ListBoxItem();
        BuildAndAttachRowVisual(lbi, item, ReferenceEquals(recycleKey, SecondaryRecycleKey));
        return lbi;
    }

    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        base.PrepareContainerForItemOverride(container, item, index);
        if (container is ListBoxItem lbi)
        {
            Control? visual = GetRowVisual(lbi);
            if (visual is null)
            {
                bool useSecondary = SecondaryRowTemplate is not null && UseSecondaryTemplate?.Invoke(item) == true;
                visual = BuildAndAttachRowVisual(lbi, item, useSecondary);
            }

            if (visual is FixedColumnsRowPanel panel && !ReferenceEquals(panel.ColumnLayout, _columnLayout))
            {
                panel.ColumnLayout = _columnLayout;
            }

            lbi.DataContext = item;
        }
    }

    protected override void ClearContainerForItemOverride(Control container)
    {
        base.ClearContainerForItemOverride(container);
        if (container is ListBoxItem lbi)
        {
            // Keep RowVisual alive in the container so recycling swaps DataContext with zero
            // XAML re-inflation, zero control allocations, and zero DynamicResource re-binding.
            lbi.DataContext = null;
        }
    }

    private Control? BuildAndAttachRowVisual(ListBoxItem lbi, object? item, bool useSecondary)
    {
        IDataTemplate? template = useSecondary ? SecondaryRowTemplate : RowTemplate;
        if (template is null)
        {
            return null;
        }

        Control? visual = template.Build(item);
        if (visual is not null)
        {
            if (visual is FixedColumnsRowPanel panel)
            {
                panel.ColumnLayout = _columnLayout;
            }

            SetRowVisual(lbi, visual);
        }

        return visual;
    }
}
