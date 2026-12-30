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

public partial class ProcessesView : UserControl
{
    private readonly TableColumnLayout _columnLayout = new(8);
    private ProcessesViewModel? _boundVm;

    public ProcessesView()
    {
        InitializeComponent();
        ProcessListBox.ColumnLayout = _columnLayout;
        ProcessListBox.UseSecondaryTemplate = static item => item is ProcessRowViewModel { IsTierHeader: true };
        TableHeaderSyncHelper.Attach(ProcessListBox, ProcessesHeaderGrid);
        TableRightClickHelper.Attach(ProcessListBox, item => item is ProcessRowViewModel { IsMetricRow: true });
        TableScrollAnchorBehavior.Attach(ProcessListBox);
        ColumnResizeHelper.Attach(this, key => DataContext is ProcessesViewModel vm ? vm.BeginColumnResize(key) : null);
        ProcessListBox.ContainerPrepared += OnProcessContainerPrepared;
        ProcessListBox.ContainerClearing += OnProcessContainerClearing;
        ProcessListBox.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
        DataContextChanged += (_, _) => RebindViewModel();
        AttachedToVisualTree += (_, _) => RebindViewModel();
        DetachedFromVisualTree += (_, _) => UnbindViewModel();
    }

    private void RebindViewModel()
    {
        UnbindViewModel();
        if (DataContext is ProcessesViewModel vm)
        {
            _boundVm = vm;
            vm.PropertyChanged += OnVmPropertyChanged;
            SyncColumnLayout(vm);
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
        if (_boundVm is null)
        {
            return;
        }

        if (e.PropertyName == nameof(ProcessesViewModel.RowMetricsVersion))
        {
            ProcessListBox.InvalidateRowMetrics();
            return;
        }

        if (e.PropertyName is nameof(ProcessesViewModel.NameColWidth)
            or nameof(ProcessesViewModel.StatusColWidth)
            or nameof(ProcessesViewModel.CpuColWidth)
            or nameof(ProcessesViewModel.MemoryColWidth)
            or nameof(ProcessesViewModel.DiskColWidth)
            or nameof(ProcessesViewModel.NetworkColWidth)
            or nameof(ProcessesViewModel.GpuColWidth)
            or nameof(ProcessesViewModel.PowerColWidth)
            or nameof(ProcessesViewModel.ShowStatusColumn)
            or nameof(ProcessesViewModel.ShowCpuColumn)
            or nameof(ProcessesViewModel.ShowMemoryColumn)
            or nameof(ProcessesViewModel.ShowDiskColumn)
            or nameof(ProcessesViewModel.ShowNetworkColumn)
            or nameof(ProcessesViewModel.ShowGpuColumn)
            or nameof(ProcessesViewModel.ShowPowerColumn))
        {
            SyncColumnLayout(_boundVm);
        }
    }

    private void SyncColumnLayout(ProcessesViewModel vm)
    {
        bool changed = false;
        changed |= _columnLayout.SetColumn(0, vm.NameColWidth, true);
        changed |= _columnLayout.SetColumn(1, vm.StatusColWidth, vm.ShowStatusColumn);
        changed |= _columnLayout.SetColumn(2, vm.CpuColWidth, vm.ShowCpuColumn);
        changed |= _columnLayout.SetColumn(3, vm.MemoryColWidth, vm.ShowMemoryColumn);
        changed |= _columnLayout.SetColumn(4, vm.DiskColWidth, vm.ShowDiskColumn);
        changed |= _columnLayout.SetColumn(5, vm.NetworkColWidth, vm.ShowNetworkColumn);
        changed |= _columnLayout.SetColumn(6, vm.GpuColWidth, vm.ShowGpuColumn);
        changed |= _columnLayout.SetColumn(7, vm.PowerColWidth, vm.ShowPowerColumn);
        if (changed)
        {
            _columnLayout.NotifyChanged();
        }
    }

    private void OnChevronClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ProcessesViewModel vm && sender is Control { DataContext: ProcessRowViewModel row })
        {
            vm.ToggleRowExpandedCommand.Execute(row);
        }
    }

    private static void OnProcessContainerPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        if (e.Container is ListBoxItem item)
        {
            bool isTier = item.DataContext is ProcessRowViewModel { IsTierHeader: true };
            item.Classes.Set("tier-header", isTier);
            item.Focusable = !isTier;
        }
    }

    private static void OnProcessContainerClearing(object? sender, ContainerClearingEventArgs e)
    {
        if (e.Container is ListBoxItem item)
        {
            item.Classes.Remove("tier-header");
            item.Focusable = true;
        }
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
            return;
        }

        ProcessListBox.Classes.Add("context-menu-open");
    }

    private void OnContextMenuClosed(object? sender, RoutedEventArgs e)
    {
        ProcessListBox.Classes.Remove("context-menu-open");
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
        else if (e.Key is Key.Down or Key.Up)
        {
            int idx = vm.Rows.IndexOf(row);
            int dir = e.Key == Key.Down ? 1 : -1;
            int next = idx + dir;
            if (idx >= 0 && next >= 0 && next < vm.Rows.Count && vm.Rows[next].IsTierHeader)
            {
                int skipTo = next + dir;
                while (skipTo >= 0 && skipTo < vm.Rows.Count && vm.Rows[skipTo].IsTierHeader)
                {
                    skipTo += dir;
                }

                if (skipTo >= 0 && skipTo < vm.Rows.Count)
                {
                    vm.SelectedRow = vm.Rows[skipTo];
                    ProcessListBox.ScrollIntoView(vm.Rows[skipTo]);
                    ProcessListBox.UpdateLayout();
                    if (ProcessListBox.ContainerFromIndex(skipTo) is Control nextContainer)
                    {
                        nextContainer.Focus(NavigationMethod.Directional);
                    }
                }

                e.Handled = true;
            }
        }
    }
}
