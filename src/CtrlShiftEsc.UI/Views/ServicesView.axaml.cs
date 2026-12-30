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
    private ServicesViewModel? _boundVm;
    private ScrollViewer? _listScrollViewer;

    public ServicesView()
    {
        InitializeComponent();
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
            SyncHeaderAndViewport();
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
        if (e.PropertyName == nameof(ServicesViewModel.FixedColumnsWidth))
        {
            SyncHeaderAndViewport();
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
                 e.Property == ScrollViewer.ExtentProperty ||
                 e.Property == Visual.BoundsProperty)
        {
            SyncHeaderAndViewport();
        }
    }

    private void SyncHeaderAndViewport()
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
        _boundVm?.UpdateDescriptionColumnForViewport(viewportW);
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
