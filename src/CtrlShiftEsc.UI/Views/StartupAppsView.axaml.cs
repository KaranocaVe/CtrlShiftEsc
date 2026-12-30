using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CtrlShiftEsc.UI.Controls;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views;

public partial class StartupAppsView : UserControl
{
    private readonly TableColumnLayout _columnLayout = new(4);
    private StartupAppsViewModel? _boundVm;

    public StartupAppsView()
    {
        InitializeComponent();
        _columnLayout.SetRowHeight(28.0);
        _columnLayout.SetColumn(0, 215, true);
        _columnLayout.SetColumn(1, 150, true);
        _columnLayout.SetColumn(2, 100, true);
        _columnLayout.SetColumn(3, 100, true);
        StartupListBox.ColumnLayout = _columnLayout;
        TableHeaderSyncHelper.Attach(StartupListBox, StartupHeaderGrid);
        TableRightClickHelper.Attach(StartupListBox);
        TableScrollAnchorBehavior.Attach(StartupListBox);
        DataContextChanged += (_, _) => RebindViewModel();
        AttachedToVisualTree += (_, _) => RebindViewModel();
        DetachedFromVisualTree += (_, _) => UnbindViewModel();
    }

    private void RebindViewModel()
    {
        UnbindViewModel();
        if (DataContext is StartupAppsViewModel vm)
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
        if (e.PropertyName == nameof(StartupAppsViewModel.RowHeight) &&
            _boundVm is not null &&
            _columnLayout.SetRowHeight(_boundVm.RowHeight))
        {
            _columnLayout.NotifyChanged();
        }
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
