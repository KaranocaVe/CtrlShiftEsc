using System.ComponentModel;
using Avalonia.Controls;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views;

public partial class StartupAppsView : UserControl
{
    public StartupAppsView()
    {
        InitializeComponent();
    }

    private void OnContextMenuOpening(object? sender, CancelEventArgs e)
    {
        if (DataContext is not StartupAppsViewModel vm || !vm.HasSelection)
        {
            e.Cancel = true;
        }
    }
}
