using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using CtrlShiftEsc.UI.Controls;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views;

public partial class PerformanceView : UserControl
{
    private readonly TranslateTransform _detailTranslate = new(0.0, 0.0);
    private PerformanceViewModel? _subscribedVm;
    private CancellationTokenSource? _detailAnimCts;
    private readonly List<TelemetryChartControl> _cachedSidebarSparklines = [];
    private bool _sidebarSparklinesDirty = true;
    private double _savedSidebarWidth = 207.0;

    public PerformanceView()
    {
        InitializeComponent();
        DetailViewportHost.RenderTransform = _detailTranslate;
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

        if (SidebarListBox is not null)
        {
            SidebarListBox.ContainerPrepared += OnSidebarContainerChanged;
            SidebarListBox.ContainerClearing += OnSidebarContainerChanged;
        }

        _sidebarSparklinesDirty = true;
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

        if (SidebarListBox is not null)
        {
            SidebarListBox.ContainerPrepared -= OnSidebarContainerChanged;
            SidebarListBox.ContainerClearing -= OnSidebarContainerChanged;
        }

        CancelDetailEntrance();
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
        if (_subscribedVm is not null)
        {
            _subscribedVm.ChartsUpdated -= OnChartsUpdated;
            _subscribedVm.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribedVm.Tiles.CollectionChanged -= OnTilesCollectionChanged;
            _subscribedVm = null;
        }

        if (DataContext is PerformanceViewModel vm)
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
        if (e.PropertyName == nameof(PerformanceViewModel.IsSummaryView))
        {
            UpdateSummaryViewLayout();
            UpdateDetailViewportMinHeight();
        }
        else if (e.PropertyName == nameof(PerformanceViewModel.SelectedTile) && DetailScrollViewer is not null)
        {
            DetailScrollViewer.Offset = default;
            UpdateDetailViewportMinHeight();
            RefreshActiveChartControls();
            if (MotionPolicy.IsEnabled && IsVisible)
            {
                _ = PlayDetailEntranceAsync();
            }
        }
        else if (e.PropertyName == nameof(PerformanceViewModel.HideSidebarGraphs))
        {
            _sidebarSparklinesDirty = true;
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
        RefreshActiveChartControls();
    }

    private async Task PlayDetailEntranceAsync()
    {
        CancelDetailEntrance();
        var cts = new CancellationTokenSource();
        _detailAnimCts = cts;

        _detailTranslate.Y = 0.0;
        DetailViewportHost.Opacity = 1.0;

        var anim = new Animation
        {
            Duration = MotionPolicy.PerfDetailEntranceDuration,
            Easing = MotionPolicy.DecelerateEasing,
            FillMode = FillMode.None,
            Children =
            {
                new KeyFrame
                {
                    Cue = new Cue(0.0),
                    Setters =
                    {
                        new Setter(TranslateTransform.YProperty, 8.0),
                        new Setter(OpacityProperty, 0.72),
                    },
                },
                new KeyFrame
                {
                    Cue = new Cue(1.0),
                    Setters =
                    {
                        new Setter(TranslateTransform.YProperty, 0.0),
                        new Setter(OpacityProperty, 1.0),
                    },
                },
            },
        };

        try
        {
            await anim.RunAsync(DetailViewportHost, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Superseded by rapid tile switch
        }
        finally
        {
            _detailTranslate.Y = 0.0;
            DetailViewportHost.Opacity = 1.0;
        }
    }

    private void CancelDetailEntrance()
    {
        if (_detailAnimCts is not null)
        {
            _detailAnimCts.Cancel();
            _detailAnimCts.Dispose();
            _detailAnimCts = null;
        }

        _detailTranslate.Y = 0.0;
        if (DetailViewportHost is not null)
        {
            DetailViewportHost.Opacity = 1.0;
        }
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

    private void RefreshActiveChartControls()
    {
        if (!IsVisible || _subscribedVm is not { } vm)
        {
            return;
        }

        // Notify ONLY the active detail pane's visible chart(s) instead of all 12 controls.
        if (!vm.IsSummaryView && vm.SelectedTile is { } tile)
        {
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

        // Refresh sidebar sparklines using cached visual list (skip completely when hidden)
        if (!vm.HideSidebarGraphs && SidebarListBox is not null)
        {
            if (_sidebarSparklinesDirty)
            {
                CancelDetailEntrance();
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
