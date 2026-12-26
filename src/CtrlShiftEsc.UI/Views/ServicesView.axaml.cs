using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views;

public partial class ServicesView : UserControl
{
    public ServicesView()
    {
        InitializeComponent();
    }

    private void OnColumnResizeDelta(object? sender, VectorEventArgs e)
    {
        if (sender is Thumb { Tag: string key } && DataContext is ServicesViewModel vm)
        {
            vm.AdjustColumnWidth(key, e.Vector.X);
        }
    }
}
