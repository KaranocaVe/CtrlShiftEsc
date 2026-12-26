using Avalonia.Controls;

namespace CtrlShiftEsc.UI.Views.Performance;

public partial class MemoryDetailView : UserControl
{
    public MemoryDetailView()
    {
        InitializeComponent();
    }

    public void RefreshCharts() => MemoryChart?.NotifyDataUpdated();
}
