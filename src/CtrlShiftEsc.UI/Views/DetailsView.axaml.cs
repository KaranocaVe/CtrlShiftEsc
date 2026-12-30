using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using CtrlShiftEsc.UI.Controls;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views;

public partial class DetailsView : UserControl
{
    private readonly TableColumnLayout _columnLayout = new(12, trackLastVisibleBorder: true);
    private DetailsViewModel? _boundVm;
    private ScrollViewer? _listScrollViewer;
    private double _lastSyncedViewportW = -1.0;
    private bool _isSyncingColumns;

    public DetailsView()
    {
        InitializeComponent();
        _columnLayout.ConfigureFlexColumn(11, 140.0);
        DetailsListBox.ColumnLayout = _columnLayout;
        TableRightClickHelper.Attach(DetailsListBox);
        TableScrollAnchorBehavior.Attach(DetailsListBox);
        ColumnResizeHelper.Attach(this, key => DataContext is DetailsViewModel vm ? vm.BeginColumnResize(key) : null);
        DetailsListBox.TemplateApplied += OnListBoxTemplateApplied;
        DetailsListBox.Loaded += (_, _) => HookListScrollViewer();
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

    private void OnListBoxTemplateApplied(object? sender, TemplateAppliedEventArgs e)
    {
        HookListScrollViewer();
    }

    private void HookListScrollViewer()
    {
        ScrollViewer? sv = DetailsListBox.Scroll as ScrollViewer
            ?? DetailsListBox.FindDescendantOfType<ScrollViewer>();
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
        if (e.Property == ScrollViewer.OffsetProperty && _listScrollViewer is not null && HeaderScrollViewer is not null)
        {
            Vector next = new(_listScrollViewer.Offset.X, 0);
            if (Math.Abs(HeaderScrollViewer.Offset.X - next.X) > 0.1)
            {
                HeaderScrollViewer.Offset = next;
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

        if (HeaderScrollViewer is not null)
        {
            bool hasVerticalBar = _listScrollViewer.Extent.Height > _listScrollViewer.Viewport.Height + 0.5;
            Thickness targetMargin = hasVerticalBar ? new Thickness(0, 0, 16, 0) : default;
            if (HeaderScrollViewer.Margin != targetMargin)
            {
                HeaderScrollViewer.Margin = targetMargin;
            }

            Vector next = new(_listScrollViewer.Offset.X, 0);
            if (Math.Abs(HeaderScrollViewer.Offset.X - next.X) > 0.1)
            {
                HeaderScrollViewer.Offset = next;
            }
        }

        double viewportW = _listScrollViewer.Viewport.Width > 0
            ? _listScrollViewer.Viewport.Width
            : Math.Max(0, DetailsListBox.Bounds.Width - 16);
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

    private void RebindViewModel()
    {
        UnbindViewModel();
        if (DataContext is DetailsViewModel vm)
        {
            _boundVm = vm;
            vm.ScrollToRowRequested += OnScrollToRowRequested;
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
            _boundVm.ScrollToRowRequested -= OnScrollToRowRequested;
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

        if (e.PropertyName == nameof(DetailsViewModel.FixedColumnsWidth))
        {
            _isSyncingColumns = true;
            try
            {
                // Update DescriptionColWidth BEFORE notifying _columnLayout so column dragging
                // triggers a single row-layout pass per frame instead of two.
                SyncHeaderAndViewport(forceDescriptionUpdate: true);
                SyncColumnLayout(_boundVm);
            }
            finally
            {
                _isSyncingColumns = false;
            }
        }
        else if (e.PropertyName is nameof(DetailsViewModel.RowHeight)
                 or nameof(DetailsViewModel.DescriptionColWidth)
                 or nameof(DetailsViewModel.ShowDescriptionColumn))
        {
            SyncColumnLayout(_boundVm);
        }
    }

    private void SyncColumnLayout(DetailsViewModel vm)
    {
        bool changed = false;
        changed |= _columnLayout.SetRowHeight(vm.RowHeight);
        changed |= _columnLayout.SetColumn(0, vm.NameColWidth, true);
        changed |= _columnLayout.SetColumn(1, vm.PidColWidth, vm.ShowPidColumn);
        changed |= _columnLayout.SetColumn(2, vm.StatusColWidth, vm.ShowStatusColumn);
        changed |= _columnLayout.SetColumn(3, vm.UserColWidth, vm.ShowUserColumn);
        changed |= _columnLayout.SetColumn(4, vm.CpuColWidth, vm.ShowCpuColumn);
        changed |= _columnLayout.SetColumn(5, vm.MemoryColWidth, vm.ShowMemoryColumn);
        changed |= _columnLayout.SetColumn(6, vm.ThreadsColWidth, vm.ShowThreadsColumn);
        changed |= _columnLayout.SetColumn(7, vm.HandlesColWidth, vm.ShowHandlesColumn);
        changed |= _columnLayout.SetColumn(8, vm.PriorityColWidth, vm.ShowPriorityColumn);
        changed |= _columnLayout.SetColumn(9, vm.ArchColWidth, vm.ShowArchColumn);
        changed |= _columnLayout.SetColumn(10, vm.UacColWidth, vm.ShowUacColumn);
        changed |= _columnLayout.SetColumn(11, vm.DescriptionColWidth, vm.ShowDescriptionColumn);
        if (changed)
        {
            _columnLayout.NotifyChanged();
        }
    }

    private void OnScrollToRowRequested(DetailRowViewModel row)
    {
        DetailsListBox.ScrollIntoView(row);
    }

    private void OnContextMenuOpening(object? sender, CancelEventArgs e)
    {
        if (DataContext is not DetailsViewModel vm ||
            TableRightClickHelper.ShouldCancelContextMenu(DetailsListBox, vm.HasSelection))
        {
            e.Cancel = true;
            return;
        }

        DetailsListBox.Classes.Add("context-menu-open");
    }

    private void OnContextMenuClosed(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        DetailsListBox.Classes.Remove("context-menu-open");
    }

    private void OnClearSearchClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (this.FindAncestorOfType<Window>()?.DataContext is MainWindowViewModel mainVm)
        {
            mainVm.ClearSearchCommand.Execute(null);
        }
    }
}
