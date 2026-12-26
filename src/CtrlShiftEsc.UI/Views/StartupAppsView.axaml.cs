using System.ComponentModel;
using Avalonia.Controls;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views;

public partial class StartupAppsView : UserControl
{
    public StartupAppsView()
    {
        InitializeComponent();
        TableRightClickHelper.Attach(StartupListBox);
    }

    private void OnContextMenuOpening(object? sender, CancelEventArgs e)
    {
        if (DataContext is not StartupAppsViewModel vm ||
            TableRightClickHelper.ShouldCancelContextMenu(StartupListBox, vm.HasSelection))
        {
            e.Cancel = true;
        }
    }
}
