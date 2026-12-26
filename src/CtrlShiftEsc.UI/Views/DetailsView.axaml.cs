using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views;

public partial class DetailsView : UserControl
{
    public DetailsView()
    {
        InitializeComponent();
    }

    private void OnColumnResizeDelta(object? sender, VectorEventArgs e)
    {
        if (sender is Thumb { Tag: string key } && DataContext is DetailsViewModel vm)
        {
            vm.AdjustColumnWidth(key, e.Vector.X);
        }
    }

    private void OnContextMenuOpening(object? sender, CancelEventArgs e)
    {
        if (DataContext is not DetailsViewModel vm || !vm.HasSelection)
        {
            e.Cancel = true;
        }
    }
}
