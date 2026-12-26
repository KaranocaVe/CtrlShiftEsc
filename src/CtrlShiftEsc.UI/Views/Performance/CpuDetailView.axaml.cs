using Avalonia.Controls;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views.Performance;

public partial class CpuDetailView : UserControl
{
    public CpuDetailView()
    {
        InitializeComponent();
    }

    public void RefreshCharts(PerformanceViewModel vm)
    {
        if (vm.ShowLogicalProcessors)
        {
            CpuMultiCoreGrid?.NotifyDataUpdated();
        }
        else
        {
            CpuChart?.NotifyDataUpdated();
        }
    }
}
