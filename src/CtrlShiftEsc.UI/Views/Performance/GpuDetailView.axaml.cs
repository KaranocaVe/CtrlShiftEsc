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
        if (vm.GpuHasEngines)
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

        if (vm.ShowGpuMemoryChart)
        {
            GpuMemoryChart?.NotifyDataUpdated();
        }
    }
}
