using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views;

public partial class ProcessesView : UserControl
{
    public ProcessesView()
    {
        InitializeComponent();
        TableRightClickHelper.Attach(ProcessListBox, item => item is ProcessRowViewModel { IsMetricRow: true });
        VirtualizedChevronBehavior.Attach(ProcessListBox);
    }

    private void OnRunNewTaskClick(object? sender, RoutedEventArgs e)
    {
        if (this.FindAncestorOfType<Window>()?.DataContext is MainWindowViewModel mainVm)
        {
            mainVm.OpenRunNewTaskDialog();
        }
    }

    private void OnClearSearchClick(object? sender, RoutedEventArgs e)
    {
        if (this.FindAncestorOfType<Window>()?.DataContext is MainWindowViewModel mainVm)
        {
            mainVm.ClearSearchCommand.Execute(null);
        }
    }

    private void OnTierHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // Group tier headers (Apps / Background processes / Windows processes) are non-selectable visual dividers.
        e.Handled = true;
    }

    private void OnContextMenuOpening(object? sender, CancelEventArgs e)
    {
        if (DataContext is not ProcessesViewModel vm ||
            TableRightClickHelper.ShouldCancelContextMenu(ProcessListBox, vm.HasSelectedProcess))
        {
            e.Cancel = true;
        }
    }

    private void OnRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual src &&
            (src.FindAncestorOfType<Button>(includeSelf: true) is not null ||
             src.FindAncestorOfType<ScrollBar>(includeSelf: true) is not null ||
             src.FindAncestorOfType<ListBoxItem>(includeSelf: true) is null))
        {
            return;
        }

        if (DataContext is ProcessesViewModel vm && vm.SelectedRow is { IsExpandable: true } row)
        {
            vm.ToggleRowExpandedCommand.Execute(row);
        }
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not ProcessesViewModel vm || vm.SelectedRow is not { } row)
        {
            return;
        }

        if (e.Key == Key.Right && row.IsExpandable && !row.IsExpanded)
        {
            vm.ToggleRowExpandedCommand.Execute(row);
            e.Handled = true;
        }
        else if (e.Key == Key.Left && row.IsExpandable && row.IsExpanded)
        {
            vm.ToggleRowExpandedCommand.Execute(row);
            e.Handled = true;
        }
    }

    private void OnColumnResizeDelta(object? sender, VectorEventArgs e)
    {
        if (sender is not Thumb { Tag: string columnKey } || DataContext is not ProcessesViewModel vm)
        {
            return;
        }

        vm.AdjustColumnWidth(columnKey, e.Vector.X);
    }
}
