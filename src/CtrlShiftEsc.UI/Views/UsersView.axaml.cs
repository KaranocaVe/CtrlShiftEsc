using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CtrlShiftEsc.UI.Controls;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views;

public partial class UsersView : UserControl
{
    private readonly TableColumnLayout _columnLayout = new(6);
    private UsersViewModel? _boundVm;

    public UsersView()
    {
        InitializeComponent();
        _columnLayout.SetColumn(0, 215, true);
        _columnLayout.SetColumn(1, 120, true);
        _columnLayout.SetColumn(2, 73, true);
        _columnLayout.SetColumn(3, 84, true);
        _columnLayout.SetColumn(4, 73, true);
        _columnLayout.SetColumn(5, 73, true);
        UsersListBox.ColumnLayout = _columnLayout;
        TableHeaderSyncHelper.Attach(UsersListBox, UsersHeaderGrid);
        TableRightClickHelper.Attach(UsersListBox);
        TableScrollAnchorBehavior.Attach(UsersListBox);
        UsersListBox.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
        DataContextChanged += (_, _) => RebindViewModel();
        AttachedToVisualTree += (_, _) => RebindViewModel();
        DetachedFromVisualTree += (_, _) => UnbindViewModel();
    }

    private void RebindViewModel()
    {
        UnbindViewModel();
        if (DataContext is UsersViewModel vm)
        {
            _boundVm = vm;
            vm.PropertyChanged += OnVmPropertyChanged;
        }
    }

    private void UnbindViewModel()
    {
        if (_boundVm is not null)
        {
            _boundVm.PropertyChanged -= OnVmPropertyChanged;
            _boundVm = null;
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UsersViewModel.RowMetricsVersion))
        {
            UsersListBox.InvalidateRowMetrics();
        }
    }

    private void OnChevronClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is UsersViewModel vm && sender is Control { DataContext: UserTreeRowViewModel row })
        {
            vm.ToggleExpandCommand.Execute(row);
        }
    }

    private void OnRunNewTaskClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is UsersViewModel vm)
        {
            vm.OpenRunNewTask();
        }
        else if (this.FindAncestorOfType<Window>()?.DataContext is MainWindowViewModel mainVm)
        {
            mainVm.OpenRunNewTaskDialog();
        }
    }

    private void OnContextMenuOpening(object? sender, CancelEventArgs e)
    {
        if (DataContext is not UsersViewModel vm ||
            TableRightClickHelper.ShouldCancelContextMenu(UsersListBox, vm.HasSelection))
        {
            e.Cancel = true;
            return;
        }

        UsersListBox.Classes.Add("context-menu-open");
    }

    private void OnContextMenuClosed(object? sender, RoutedEventArgs e)
    {
        UsersListBox.Classes.Remove("context-menu-open");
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
        if (e.Source is Visual src &&
            (src.FindAncestorOfType<Button>(includeSelf: true) is not null ||
             src.FindAncestorOfType<ScrollBar>(includeSelf: true) is not null ||
             src.FindAncestorOfType<ListBoxItem>(includeSelf: true) is null))
        {
            return;
        }

        if (DataContext is UsersViewModel vm && vm.SelectedRow is { IsExpandable: true } row)
        {
            vm.ToggleExpandCommand.Execute(row);
        }
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not UsersViewModel vm || vm.SelectedRow is not { } row)
        {
            return;
        }

        if (e.Key == Key.Right && row.IsExpandable && !row.IsExpanded)
        {
            vm.ToggleExpandCommand.Execute(row);
            e.Handled = true;
        }
        else if (e.Key == Key.Left && row.IsExpandable && row.IsExpanded)
        {
            vm.ToggleExpandCommand.Execute(row);
            e.Handled = true;
        }
    }
}
