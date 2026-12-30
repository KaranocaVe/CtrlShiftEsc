using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CtrlShiftEsc.UI.Controls;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views;

public partial class AppHistoryView : UserControl
{
    private readonly TableColumnLayout _columnLayout = new(4);
    private AppHistoryViewModel? _boundVm;

    public AppHistoryView()
    {
        InitializeComponent();
        _columnLayout.SetRowHeight(28.0);
        _columnLayout.SetColumn(0, 198, true);
        _columnLayout.SetColumn(1, 107, true);
        _columnLayout.SetColumn(2, 107, true);
        _columnLayout.SetColumn(3, 107, true);
        AppHistoryListBox.ColumnLayout = _columnLayout;
        TableHeaderSyncHelper.Attach(AppHistoryListBox, AppHistoryHeaderGrid);
        TableRightClickHelper.Attach(AppHistoryListBox);
        TableScrollAnchorBehavior.Attach(AppHistoryListBox);
        AppHistoryListBox.DoubleTapped += OnRowDoubleTapped;
        DataContextChanged += (_, _) => RebindViewModel();
        AttachedToVisualTree += (_, _) => RebindViewModel();
        DetachedFromVisualTree += (_, _) => UnbindViewModel();
    }

    private void RebindViewModel()
    {
        UnbindViewModel();
        if (DataContext is AppHistoryViewModel vm)
        {
            _boundVm = vm;
            vm.PropertyChanged += OnVmPropertyChanged;
            if (_columnLayout.SetRowHeight(vm.RowHeight))
            {
                _columnLayout.NotifyChanged();
            }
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
        if (e.PropertyName == nameof(AppHistoryViewModel.RowHeight) &&
            _boundVm is not null &&
            _columnLayout.SetRowHeight(_boundVm.RowHeight))
        {
            _columnLayout.NotifyChanged();
        }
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

    private void OnRowDoubleTapped(object? sender, Avalonia.Input.TappedEventArgs e)
    {
        if (e.Source is Avalonia.Visual source &&
            source.FindAncestorOfType<Avalonia.Controls.Primitives.ScrollBar>(includeSelf: true) is null &&
            source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null &&
            DataContext is AppHistoryViewModel vm &&
            vm.CanOpenApp)
        {
            vm.OpenAppCommand.Execute(null);
        }
    }

    private void OnClearSearchClick(object? sender, RoutedEventArgs e)
    {
        if (this.FindAncestorOfType<Window>()?.DataContext is MainWindowViewModel mainVm)
        {
            mainVm.ClearSearchCommand.Execute(null);
        }
    }
}
