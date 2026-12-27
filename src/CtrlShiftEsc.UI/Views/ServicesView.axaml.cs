using System.ComponentModel;
using Avalonia.Controls;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views;

public partial class ServicesView : UserControl
{
    public ServicesView()
    {
        InitializeComponent();
        TableRightClickHelper.Attach(ServicesListBox);
        ColumnResizeHelper.Attach(this, key => DataContext is ServicesViewModel vm ? vm.BeginColumnResize(key) : null);
    }

    private void OnContextMenuOpening(object? sender, CancelEventArgs e)
    {
        if (DataContext is not ServicesViewModel vm ||
            TableRightClickHelper.ShouldCancelContextMenu(ServicesListBox, vm.HasSelection))
        {
            e.Cancel = true;
        }
    }
}
