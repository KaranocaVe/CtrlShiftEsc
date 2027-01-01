using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CtrlShiftEsc.UI.Controls;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views;

public partial class PerformanceView : UserControl
{
    private PerformanceViewModel? _subscribedVm;
    private readonly List<TelemetryChartControl> _cachedSidebarSparklines = [];
    private bool _sidebarSparklinesDirty = true;
    private double _savedSidebarWidth = OperatingSystem.IsMacOS() ? 236.0 : 207.0;

    public PerformanceView()
    {
        InitializeComponent();
        TableRightClickHelper.Attach(SidebarListBox);
        SidebarListBox.AddHandler(PointerPressedEvent, OnSidebarPointerPressed, RoutingStrategies.Tunnel);
        DetailViewportHost.AddHandler(PointerPressedEvent, OnDetailPointerPressed, RoutingStrategies.Tunnel);
        DataContextChanged += OnDataContextChanged;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnActualThemeVariantChanged;

        if (_subscribedVm is null && DataContext is PerformanceViewModel vm)
        {
            AttachVm(vm);
        }

        if (SidebarListBox is not null)
        {
            SidebarListBox.ContainerPrepared += OnSidebarContainerChanged;
            SidebarListBox.ContainerClearing += OnSidebarContainerChanged;
        }

        _sidebarSparklinesDirty = true;
        _subscribedVm?.UpdateThemeColors();
        UpdateSummaryViewLayout();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        DetachVm();

        if (SidebarListBox is not null)
        {
            SidebarListBox.ContainerPrepared -= OnSidebarContainerChanged;
            SidebarListBox.ContainerClearing -= OnSidebarContainerChanged;
        }

        _cachedSidebarSparklines.Clear();
        _sidebarSparklinesDirty = true;

        ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty && change.GetNewValue<bool>())
        {
            RefreshActiveChartControls();
        }
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        DetachVm();

        if (DataContext is PerformanceViewModel vm)
        {
            AttachVm(vm);
        }
    }

    private void AttachVm(PerformanceViewModel vm)
    {
        _subscribedVm = vm;
        vm.ChartsUpdated += OnChartsUpdated;
        vm.PropertyChanged += OnViewModelPropertyChanged;
        vm.Tiles.CollectionChanged += OnTilesCollectionChanged;
        _sidebarSparklinesDirty = true;
        vm.UpdateThemeColors();
        UpdateSummaryViewLayout();
        RefreshActiveChartControls();
    }

    private void DetachVm()
    {
        if (_subscribedVm is not null)
        {
            _subscribedVm.ChartsUpdated -= OnChartsUpdated;
            _subscribedVm.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribedVm.Tiles.CollectionChanged -= OnTilesCollectionChanged;
            _subscribedVm = null;
        }
    }

    private void OnTilesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _sidebarSparklinesDirty = true;
    }

    private void OnSidebarContainerChanged(object? sender, ContainerPreparedEventArgs e)
    {
        _sidebarSparklinesDirty = true;
    }

    private void OnSidebarContainerChanged(object? sender, ContainerClearingEventArgs e)
    {
        _sidebarSparklinesDirty = true;
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs e)
    {
        _subscribedVm?.UpdateThemeColors();
        RefreshActiveChartControls();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PerformanceViewModel.IsSummaryView) or nameof(PerformanceViewModel.IsGraphSummaryView))
        {
            UpdateSummaryViewLayout();
        }
        else if (e.PropertyName == nameof(PerformanceViewModel.SelectedTile) && DetailScrollViewer is not null)
        {
            DetailScrollViewer.Offset = default;
            // SelectedTile change already raises ChartsUpdated once from PerformanceViewModel;
            // refresh only the active detail pane without redundantly notifying sidebar sparklines.
            RefreshDetailChartsOnly();
        }
        else if (e.PropertyName == nameof(PerformanceViewModel.HideSidebarGraphs))
        {
            _sidebarSparklinesDirty = true;
        }
    }

    private void OnSidebarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.ClickCount != 2 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (e.Source is Visual src &&
            (src.FindAncestorOfType<ScrollBar>(includeSelf: true) is not null ||
             src.FindAncestorOfType<ListBoxItem>(includeSelf: true) is null))
        {
            return;
        }

        if (_subscribedVm is { } vm)
        {
            vm.IsSummaryView = !vm.IsSummaryView;
            e.Handled = true;
        }
    }

    private void OnDetailPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.ClickCount != 2 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (e.Source is Visual src &&
            (src.FindAncestorOfType<Button>(includeSelf: true) is not null ||
             src.FindAncestorOfType<ScrollBar>(includeSelf: true) is not null))
        {
            return;
        }

        if (_subscribedVm is { } vm)
        {
            vm.IsGraphSummaryView = !vm.IsGraphSummaryView;
            e.Handled = true;
        }
    }

    private void OnSidebarContextMenuOpening(object? sender, CancelEventArgs e)
    {
        if (_subscribedVm is null ||
            TableRightClickHelper.ShouldCancelContextMenu(SidebarListBox, _subscribedVm.SelectedTile is not null))
        {
            e.Cancel = true;
        }
    }

    private void OnChartsUpdated(object? sender, EventArgs e)
    {
        RefreshActiveChartControls();
    }

    private void UpdateSummaryViewLayout()
    {
        if (MasterDetailGrid is null || MasterDetailGrid.ColumnDefinitions.Count < 3 || _subscribedVm is null)
        {
            return;
        }

        if (_subscribedVm.IsGraphSummaryView)
        {
            double currentWidth = MasterDetailGrid.ColumnDefinitions[0].ActualWidth;
            if (currentWidth >= 170.0)
            {
                _savedSidebarWidth = currentWidth;
            }

            MasterDetailGrid.ColumnDefinitions[0].MinWidth = 0;
            MasterDetailGrid.ColumnDefinitions[0].MaxWidth = 0;
            MasterDetailGrid.ColumnDefinitions[0].Width = new GridLength(0, GridUnitType.Pixel);
            MasterDetailGrid.ColumnDefinitions[1].Width = new GridLength(0, GridUnitType.Pixel);
            MasterDetailGrid.ColumnDefinitions[2].MinWidth = 0;
            MasterDetailGrid.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
        }
        else if (_subscribedVm.IsSummaryView)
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

    private void RefreshDetailChartsOnly()
    {
        if (!IsVisible || _subscribedVm is not { } vm || vm.IsSummaryView || vm.SelectedTile is not { } tile)
        {
            return;
        }

        switch (tile.Kind)
        {
            case PerformanceSubsystemKind.Cpu:
                CpuDetailPane?.RefreshCharts(vm);
                break;

            case PerformanceSubsystemKind.Memory:
                MemoryDetailPane?.RefreshCharts();
                break;

            case PerformanceSubsystemKind.Disk:
                DiskDetailPane?.RefreshCharts();
                break;

            case PerformanceSubsystemKind.Network:
                NetworkDetailPane?.RefreshCharts();
                break;

            case PerformanceSubsystemKind.Gpu:
                GpuDetailPane?.RefreshCharts(vm);
                break;
        }
    }

    private void RefreshActiveChartControls()
    {
        if (!IsVisible || _subscribedVm is not { } vm)
        {
            return;
        }

        // Notify ONLY the active detail pane's visible chart(s) instead of all 12 controls.
        RefreshDetailChartsOnly();

        // Refresh sidebar sparklines using cached visual list (skip completely when hidden or in Graph Summary View)
        if (!vm.HideSidebarGraphs && !vm.IsGraphSummaryView && SidebarListBox is not null)
        {
            if (_sidebarSparklinesDirty)
            {
                _cachedSidebarSparklines.Clear();
                foreach (TelemetryChartControl sparkline in SidebarListBox.GetVisualDescendants().OfType<TelemetryChartControl>())
                {
                    _cachedSidebarSparklines.Add(sparkline);
                }

                _sidebarSparklinesDirty = false;
            }

            for (int i = 0; i < _cachedSidebarSparklines.Count; i++)
            {
                _cachedSidebarSparklines[i].NotifyDataUpdated();
            }
        }
    }
}
