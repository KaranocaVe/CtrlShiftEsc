using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views;

public partial class ServicesView : UserControl
{
    private ScrollViewer? _listScrollViewer;

    public ServicesView()
    {
        InitializeComponent();
        TableRightClickHelper.Attach(ServicesListBox);
        ColumnResizeHelper.Attach(this, key => DataContext is ServicesViewModel vm ? vm.BeginColumnResize(key) : null);
        ServicesListBox.TemplateApplied += (_, _) => HookListScrollViewer();
        ServicesListBox.Loaded += (_, _) => HookListScrollViewer();
        AttachedToVisualTree += (_, _) => HookListScrollViewer();
        DetachedFromVisualTree += (_, _) => UnhookListScrollViewer();
    }

    private void HookListScrollViewer()
    {
        ScrollViewer? sv = ServicesListBox.Scroll as ScrollViewer
            ?? ServicesListBox.FindDescendantOfType<ScrollViewer>();
        if (ReferenceEquals(sv, _listScrollViewer))
        {
            SyncHeaderGutter();
            return;
        }

        UnhookListScrollViewer();
        _listScrollViewer = sv;
        if (_listScrollViewer is not null)
        {
            _listScrollViewer.PropertyChanged += OnListScrollViewerPropertyChanged;
            SyncHeaderGutter();
        }
    }

    private void UnhookListScrollViewer()
    {
        if (_listScrollViewer is not null)
        {
            _listScrollViewer.PropertyChanged -= OnListScrollViewerPropertyChanged;
            _listScrollViewer = null;
        }
    }

    private void OnListScrollViewerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ScrollViewer.ViewportProperty ||
            e.Property == ScrollViewer.ExtentProperty ||
            e.Property == Visual.BoundsProperty)
        {
            SyncHeaderGutter();
        }
    }

    private void SyncHeaderGutter()
    {
        if (_listScrollViewer is null)
        {
            return;
        }

        bool hasVerticalBar = _listScrollViewer.Extent.Height > _listScrollViewer.Viewport.Height + 0.5;
        Thickness targetMargin = hasVerticalBar ? new Thickness(0, 0, 16.5, 0) : default;
        if (ServicesHeaderBorder is not null && ServicesHeaderBorder.Margin != targetMargin)
        {
            ServicesHeaderBorder.Margin = targetMargin;
        }
    }

    private void OnContextMenuOpening(object? sender, CancelEventArgs e)
    {
        if (DataContext is not ServicesViewModel vm ||
            TableRightClickHelper.ShouldCancelContextMenu(ServicesListBox, vm.HasSelection))
        {
            e.Cancel = true;
        }
    }
}
