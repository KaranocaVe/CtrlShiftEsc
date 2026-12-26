using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using CtrlShiftEsc.UI.Controls;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views;

public partial class PerformanceView : UserControl
{
    private PerformanceViewModel? _subscribedVm;
    private double _savedSidebarWidth = 207.0;

    public PerformanceView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnActualThemeVariantChanged;
        if (DetailScrollViewer is not null)
        {
            DetailScrollViewer.SizeChanged += OnDetailScrollViewerSizeChanged;
            DetailScrollViewer.PropertyChanged += OnDetailScrollViewerPropertyChanged;
        }

        _subscribedVm?.UpdateThemeColors();
        UpdateSummaryViewLayout();
        UpdateDetailViewportMinHeight();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (DetailScrollViewer is not null)
        {
            DetailScrollViewer.SizeChanged -= OnDetailScrollViewerSizeChanged;
            DetailScrollViewer.PropertyChanged -= OnDetailScrollViewerPropertyChanged;
        }

        ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_subscribedVm is not null)
        {
            _subscribedVm.ChartsUpdated -= OnChartsUpdated;
            _subscribedVm.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribedVm = null;
        }

        if (DataContext is PerformanceViewModel vm)
        {
            _subscribedVm = vm;
            vm.ChartsUpdated += OnChartsUpdated;
            vm.PropertyChanged += OnViewModelPropertyChanged;
            vm.UpdateThemeColors();
            UpdateSummaryViewLayout();
            RefreshAllChartControls();
        }
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs e)
    {
        _subscribedVm?.UpdateThemeColors();
        RefreshAllChartControls();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PerformanceViewModel.IsSummaryView))
        {
            UpdateSummaryViewLayout();
            UpdateDetailViewportMinHeight();
        }
        else if (e.PropertyName == nameof(PerformanceViewModel.SelectedTile) && DetailScrollViewer is not null)
        {
            DetailScrollViewer.Offset = default;
            UpdateDetailViewportMinHeight();
        }
    }

    private void OnDetailScrollViewerSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        UpdateDetailViewportMinHeight();
    }

    private void OnDetailScrollViewerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ScrollViewer.ViewportProperty ||
            e.Property == Visual.BoundsProperty ||
            e.Property == IsVisibleProperty)
        {
            UpdateDetailViewportMinHeight();
        }
    }

    private void UpdateDetailViewportMinHeight()
    {
        if (DetailScrollViewer is null || DetailViewportHost is null)
        {
            return;
        }

        double rawHeight = DetailScrollViewer.Viewport.Height > 0.0
            ? DetailScrollViewer.Viewport.Height
            : DetailScrollViewer.Bounds.Height;

        if (!double.IsFinite(rawHeight) || rawHeight <= 0.0)
        {
            return;
        }

        // Floor to whole DIPs so subpixel layout rounding never exceeds Viewport.Height
        // and triggers a spurious vertical scrollbar while Stretch still fills the full viewport.
        double targetMinHeight = Math.Floor(rawHeight);
        if (Math.Abs(DetailViewportHost.MinHeight - targetMinHeight) > 0.25)
        {
            DetailViewportHost.MinHeight = targetMinHeight;
        }
    }

    private void OnSidebarDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_subscribedVm is { IsSummaryView: true } vm)
        {
            vm.IsSummaryView = false;
        }
    }

    private void OnChartsUpdated(object? sender, EventArgs e)
    {
        RefreshAllChartControls();
    }

    private void UpdateSummaryViewLayout()
    {
        if (MasterDetailGrid is null || MasterDetailGrid.ColumnDefinitions.Count < 3 || _subscribedVm is null)
        {
            return;
        }

        if (_subscribedVm.IsSummaryView)
        {
            double currentWidth = MasterDetailGrid.ColumnDefinitions[0].ActualWidth;
            if (currentWidth >= 170.0)
            {
                _savedSidebarWidth = currentWidth;
            }

            MasterDetailGrid.ColumnDefinitions[0].MinWidth = 0;
            MasterDetailGrid.ColumnDefinitions[0].MaxWidth = double.PositiveInfinity;
            MasterDetailGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            MasterDetailGrid.ColumnDefinitions[1].Width = new GridLength(0, GridUnitType.Pixel);
            MasterDetailGrid.ColumnDefinitions[2].MinWidth = 0;
            MasterDetailGrid.ColumnDefinitions[2].Width = new GridLength(0, GridUnitType.Pixel);
        }
        else
        {
            MasterDetailGrid.ColumnDefinitions[0].MinWidth = 170;
            MasterDetailGrid.ColumnDefinitions[0].MaxWidth = 360;
            MasterDetailGrid.ColumnDefinitions[0].Width = new GridLength(_savedSidebarWidth, GridUnitType.Pixel);
            MasterDetailGrid.ColumnDefinitions[1].Width = new GridLength(8, GridUnitType.Pixel);
            MasterDetailGrid.ColumnDefinitions[2].MinWidth = 300;
            MasterDetailGrid.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
        }
    }

    private void RefreshAllChartControls()
    {
        CpuChart?.NotifyDataUpdated();
        CpuMultiCoreGrid?.NotifyDataUpdated();
        MemoryChart?.NotifyDataUpdated();
        DiskActiveChart?.NotifyDataUpdated();
        DiskTransferChart?.NotifyDataUpdated();
        NetChart?.NotifyDataUpdated();
        GpuOverallChart?.NotifyDataUpdated();
        Gpu3dChart?.NotifyDataUpdated();
        GpuCopyChart?.NotifyDataUpdated();
        GpuDecodeChart?.NotifyDataUpdated();
        GpuEncodeChart?.NotifyDataUpdated();
        GpuMemoryChart?.NotifyDataUpdated();

        // Also refresh sidebar sparklines
        if (SidebarListBox is not null)
        {
            foreach (TelemetryChartControl sparkline in SidebarListBox.GetVisualDescendants().OfType<TelemetryChartControl>())
            {
                sparkline.NotifyDataUpdated();
            }
        }
    }
}
