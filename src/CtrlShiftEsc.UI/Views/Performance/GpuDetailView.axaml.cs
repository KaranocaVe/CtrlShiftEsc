using Avalonia.Controls;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views.Performance;

public partial class GpuDetailView : UserControl
{
    public GpuDetailView()
    {
        InitializeComponent();
    }

    public void RefreshCharts(PerformanceViewModel vm)
    {
        if (vm.ShowGpuMultiEngineGrid)
        {
            Gpu3dChart?.NotifyDataUpdated();
            GpuCopyChart?.NotifyDataUpdated();
            GpuDecodeChart?.NotifyDataUpdated();
            GpuEncodeChart?.NotifyDataUpdated();
        }
        else
        {
            GpuOverallChart?.NotifyDataUpdated();
        }

        if (vm.ShowGpuMemoryChartSection)
        {
            GpuMemoryChart?.NotifyDataUpdated();
        }
    }
}
