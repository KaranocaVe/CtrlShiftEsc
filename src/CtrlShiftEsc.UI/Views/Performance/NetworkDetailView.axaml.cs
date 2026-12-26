using Avalonia.Controls;

namespace CtrlShiftEsc.UI.Views.Performance;

public partial class NetworkDetailView : UserControl
{
    public NetworkDetailView()
    {
        InitializeComponent();
    }

    public void RefreshCharts() => NetChart?.NotifyDataUpdated();
}
