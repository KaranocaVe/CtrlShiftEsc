using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using CtrlShiftEsc.UI.Controls;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views;

public partial class ServicesView : UserControl
{
    private readonly TableColumnLayout _columnLayout = new(5);
    private ServicesViewModel? _boundVm;
    private ScrollViewer? _listScrollViewer;
    private double _lastSyncedViewportW = -1.0;
    private bool _isSyncingColumns;

    public ServicesView()
    {
        InitializeComponent();
        _columnLayout.ConfigureFlexColumn(2, 180.0);
        ServicesListBox.ColumnLayout = _columnLayout;
        TableRightClickHelper.Attach(ServicesListBox);
        TableScrollAnchorBehavior.Attach(ServicesListBox);
        ColumnResizeHelper.Attach(this, key => DataContext is ServicesViewModel vm ? vm.BeginColumnResize(key) : null);
        ServicesListBox.TemplateApplied += (_, _) => HookListScrollViewer();
        ServicesListBox.Loaded += (_, _) => HookListScrollViewer();
        DataContextChanged += (_, _) => RebindViewModel();
        AttachedToVisualTree += (_, _) =>
        {
            RebindViewModel();
            HookListScrollViewer();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            UnhookListScrollViewer();
            UnbindViewModel();
        };
    }

    private void RebindViewModel()
    {
        UnbindViewModel();
        if (DataContext is ServicesViewModel vm)
        {
            _boundVm = vm;
            vm.PropertyChanged += OnVmPropertyChanged;
            _lastSyncedViewportW = -1.0;
            SyncHeaderAndViewport(forceDescriptionUpdate: true);
            SyncColumnLayout(vm);
        }
    }

    private void UnbindViewModel()
    {
        if (_boundVm is not null)
        {
            _boundVm.PropertyChanged -= OnVmPropertyChanged;
            _boundVm = null;
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_boundVm is null || _isSyncingColumns)
        {
            return;
        }

        if (e.PropertyName == nameof(ServicesViewModel.FixedColumnsWidth))
        {
            _isSyncingColumns = true;
            try
            {
                SyncHeaderAndViewport(forceDescriptionUpdate: true);
                SyncColumnLayout(_boundVm);
            }
            finally
            {
                _isSyncingColumns = false;
            }
        }
        else if (e.PropertyName is nameof(ServicesViewModel.RowHeight)
                 or nameof(ServicesViewModel.StatusColWidth)
                 or nameof(ServicesViewModel.GroupColWidth)
                 or nameof(ServicesViewModel.DescriptionColWidth))
        {
            SyncColumnLayout(_boundVm);
        }
    }

    private void SyncColumnLayout(ServicesViewModel vm)
    {
        bool changed = false;
        changed |= _columnLayout.SetRowHeight(vm.RowHeight);
        changed |= _columnLayout.SetColumn(0, vm.NameColWidth, true);
        changed |= _columnLayout.SetColumn(1, vm.PidColWidth, true);
        changed |= _columnLayout.SetColumn(2, vm.DescriptionColWidth, true);
        changed |= _columnLayout.SetColumn(3, vm.StatusColWidth, true);
        changed |= _columnLayout.SetColumn(4, vm.GroupColWidth, true);
        if (changed)
        {
            _columnLayout.NotifyChanged();
        }
    }

    private void HookListScrollViewer()
    {
        ScrollViewer? sv = ServicesListBox.Scroll as ScrollViewer
            ?? ServicesListBox.FindDescendantOfType<ScrollViewer>();
        if (ReferenceEquals(sv, _listScrollViewer))
        {
            SyncHeaderAndViewport();
            return;
        }

        UnhookListScrollViewer();
        _listScrollViewer = sv;
        if (_listScrollViewer is not null)
        {
            _listScrollViewer.PropertyChanged += OnListScrollViewerPropertyChanged;
            SyncHeaderAndViewport();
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
        if (e.Property == ScrollViewer.OffsetProperty && _listScrollViewer is not null && ServicesHeaderScrollViewer is not null)
        {
            Vector next = new(_listScrollViewer.Offset.X, 0);
            if (Math.Abs(ServicesHeaderScrollViewer.Offset.X - next.X) > 0.1)
            {
                ServicesHeaderScrollViewer.Offset = next;
            }
        }
        else if (e.Property == ScrollViewer.ViewportProperty ||
                 e.Property == ScrollViewer.ExtentProperty)
        {
            SyncHeaderAndViewport();
        }
    }

    private void SyncHeaderAndViewport(bool forceDescriptionUpdate = false)
    {
        if (_listScrollViewer is null)
        {
            return;
        }

        if (ServicesHeaderScrollViewer is not null)
        {
            bool hasVerticalBar = _listScrollViewer.Extent.Height > _listScrollViewer.Viewport.Height + 0.5;
            Thickness targetMargin = hasVerticalBar ? new Thickness(0, 0, 16, 0) : default;
            if (ServicesHeaderScrollViewer.Margin != targetMargin)
            {
                ServicesHeaderScrollViewer.Margin = targetMargin;
            }

            Vector next = new(_listScrollViewer.Offset.X, 0);
            if (Math.Abs(ServicesHeaderScrollViewer.Offset.X - next.X) > 0.1)
            {
                ServicesHeaderScrollViewer.Offset = next;
            }
        }

        double viewportW = _listScrollViewer.Viewport.Width > 0
            ? _listScrollViewer.Viewport.Width
            : Math.Max(0, ServicesListBox.Bounds.Width - 16);
        bool viewportChanged = Math.Abs(viewportW - _lastSyncedViewportW) > 0.25;
        if (forceDescriptionUpdate || viewportChanged)
        {
            _lastSyncedViewportW = viewportW;
            _boundVm?.UpdateDescriptionColumnForViewport(viewportW);
            if (_columnLayout.SetViewportWidth(viewportW) && !_isSyncingColumns)
            {
                _columnLayout.NotifyChanged();
            }
        }
    }

    private void OnContextMenuOpening(object? sender, CancelEventArgs e)
    {
        if (DataContext is not ServicesViewModel vm ||
            TableRightClickHelper.ShouldCancelContextMenu(ServicesListBox, vm.HasSelection))
        {
            e.Cancel = true;
            return;
        }

        ServicesListBox.Classes.Add("context-menu-open");
    }

    private void OnContextMenuClosed(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ServicesListBox.Classes.Remove("context-menu-open");
    }

    private void OnClearSearchClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is ServicesViewModel vm && vm.HasPidFilter)
        {
            vm.ClearPidFilterCommand.Execute(null);
        }

        if (this.FindAncestorOfType<Window>()?.DataContext is MainWindowViewModel mainVm)
        {
            mainVm.ClearSearchCommand.Execute(null);
        }
    }
}
