using Avalonia.Controls;
using Avalonia.VisualTree;
using CtrlShiftEsc.UI.Controls;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views;

public partial class PerformanceView : UserControl
{
    private PerformanceViewModel? _subscribedVm;

    public PerformanceView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_subscribedVm is not null)
        {
            _subscribedVm.ChartsUpdated -= OnChartsUpdated;
            _subscribedVm = null;
        }

        if (DataContext is PerformanceViewModel vm)
        {
            _subscribedVm = vm;
            vm.ChartsUpdated += OnChartsUpdated;
            RefreshAllChartControls();
        }
    }

    private void OnChartsUpdated(object? sender, EventArgs e)
    {
        RefreshAllChartControls();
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
