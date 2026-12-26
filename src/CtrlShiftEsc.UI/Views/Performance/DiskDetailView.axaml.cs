using Avalonia.Controls;

namespace CtrlShiftEsc.UI.Views.Performance;

public partial class DiskDetailView : UserControl
{
    public DiskDetailView()
    {
        InitializeComponent();
    }

    public void RefreshCharts()
    {
        DiskActiveChart?.NotifyDataUpdated();
        DiskTransferChart?.NotifyDataUpdated();
    }
}
