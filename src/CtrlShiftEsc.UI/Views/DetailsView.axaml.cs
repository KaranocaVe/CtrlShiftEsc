using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views;

public partial class DetailsView : UserControl
{
    private DetailsViewModel? _boundVm;
    private ScrollViewer? _listScrollViewer;

    public DetailsView()
    {
        InitializeComponent();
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
        _boundVm?.UpdateDescriptionColumnForViewport(viewportW);
    }

    private void RebindViewModel()
    {
        UnbindViewModel();
        if (DataContext is DetailsViewModel vm)
        {
            _boundVm = vm;
            vm.ScrollToRowRequested += OnScrollToRowRequested;
            vm.PropertyChanged += OnVmPropertyChanged;
            SyncHeaderAndViewport();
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
        if (e.PropertyName == nameof(DetailsViewModel.FixedColumnsWidth))
        {
            SyncHeaderAndViewport();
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
