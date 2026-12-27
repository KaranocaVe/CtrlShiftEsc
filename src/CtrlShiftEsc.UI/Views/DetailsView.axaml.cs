using System.ComponentModel;
using Avalonia.Controls;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views;

public partial class DetailsView : UserControl
{
    public DetailsView()
    {
        InitializeComponent();
        TableRightClickHelper.Attach(DetailsListBox);
        ColumnResizeHelper.Attach(this, key => DataContext is DetailsViewModel vm ? vm.BeginColumnResize(key) : null);
    }

    private void OnContextMenuOpening(object? sender, CancelEventArgs e)
    {
        if (DataContext is not DetailsViewModel vm ||
            TableRightClickHelper.ShouldCancelContextMenu(DetailsListBox, vm.HasSelection))
        {
            e.Cancel = true;
        }
    }
}
