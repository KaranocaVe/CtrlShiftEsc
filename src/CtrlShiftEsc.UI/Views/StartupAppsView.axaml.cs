using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views;

public partial class StartupAppsView : UserControl
{
    public StartupAppsView()
    {
        InitializeComponent();
        TableRightClickHelper.Attach(StartupListBox);
        TableScrollAnchorBehavior.Attach(StartupListBox);
    }

    private void OnContextMenuOpening(object? sender, CancelEventArgs e)
    {
        if (DataContext is not StartupAppsViewModel vm ||
            TableRightClickHelper.ShouldCancelContextMenu(StartupListBox, vm.HasSelection))
        {
            e.Cancel = true;
            return;
        }

        StartupListBox.Classes.Add("context-menu-open");
    }

    private void OnContextMenuClosed(object? sender, RoutedEventArgs e)
    {
        StartupListBox.Classes.Remove("context-menu-open");
    }

    private void OnClearSearchClick(object? sender, RoutedEventArgs e)
    {
        if (this.FindAncestorOfType<Window>()?.DataContext is MainWindowViewModel mainVm)
        {
            mainVm.ClearSearchCommand.Execute(null);
        }
    }
}
