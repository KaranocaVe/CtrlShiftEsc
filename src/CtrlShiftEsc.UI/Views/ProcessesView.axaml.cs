using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views;

public partial class ProcessesView : UserControl
{
    public ProcessesView()
    {
        InitializeComponent();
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

    private void OnRowDoubleTapped(object? sender, TappedEventArgs e)
    {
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

        double delta = -e.Vector.X;
        if (delta > 0 && Bounds.Width > 0)
        {
            double maxFixedSum = Math.Max(0, Bounds.Width - 120);
            double availableGrowth = maxFixedSum - vm.TotalFixedColumnsWidth;
            if (availableGrowth <= 0)
            {
                return;
            }

            delta = Math.Min(delta, availableGrowth);
        }

        vm.AdjustColumnWidth(columnKey, delta);
    }
}
