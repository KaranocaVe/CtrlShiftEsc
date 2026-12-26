using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views;

public partial class ServicesView : UserControl
{
    public ServicesView()
    {
        InitializeComponent();
        TableRightClickHelper.Attach(ServicesListBox);
    }

    private void OnColumnResizeDelta(object? sender, VectorEventArgs e)
    {
        if (sender is Thumb { Tag: string key } && DataContext is ServicesViewModel vm)
        {
            vm.AdjustColumnWidth(key, e.Vector.X);
        }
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
