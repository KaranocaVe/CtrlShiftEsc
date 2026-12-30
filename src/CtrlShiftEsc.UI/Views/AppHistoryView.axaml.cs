using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views;

public partial class AppHistoryView : UserControl
{
    public AppHistoryView()
    {
        InitializeComponent();
        TableRightClickHelper.Attach(AppHistoryListBox);
        TableScrollAnchorBehavior.Attach(AppHistoryListBox);
    }

    private void OnContextMenuOpening(object? sender, CancelEventArgs e)
    {
        if (DataContext is not AppHistoryViewModel vm ||
            TableRightClickHelper.ShouldCancelContextMenu(AppHistoryListBox, vm.HasSelection))
        {
            e.Cancel = true;
            return;
        }

        AppHistoryListBox.Classes.Add("context-menu-open");
    }

    private void OnContextMenuClosed(object? sender, RoutedEventArgs e)
    {
        AppHistoryListBox.Classes.Remove("context-menu-open");
    }

    private void OnClearSearchClick(object? sender, RoutedEventArgs e)
    {
        if (this.FindAncestorOfType<Window>()?.DataContext is MainWindowViewModel mainVm)
        {
            mainVm.ClearSearchCommand.Execute(null);
        }
    }
}
