using System.Collections.ObjectModel;
using Avalonia.Controls;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views.Performance;

public partial class GpuDetailView : UserControl
{
    private readonly ObservableCollection<MenuItem> _slot0Items = [];
    private readonly ObservableCollection<MenuItem> _slot1Items = [];
    private readonly ObservableCollection<MenuItem> _slot2Items = [];
    private readonly ObservableCollection<MenuItem> _slot3Items = [];
    private readonly ObservableCollection<MenuItem> _singleEngineItems = [];

    public GpuDetailView()
    {
        InitializeComponent();

        // Bind each MenuFlyout's ItemsSource to a persistent ObservableCollection BEFORE
        // Avalonia lazily constructs MenuFlyoutPresenter on first open, so dynamic item
        // refreshes inside Opening propagate reliably to the popup presenter.
        AttachFlyoutItems(GpuSlot0Button, _slot0Items);
        AttachFlyoutItems(GpuSlot1Button, _slot1Items);
        AttachFlyoutItems(GpuSlot2Button, _slot2Items);
        AttachFlyoutItems(GpuSlot3Button, _slot3Items);
        AttachFlyoutItems(GpuSingleEngineButton, _singleEngineItems);
    }

    private static void AttachFlyoutItems(Button? button, ObservableCollection<MenuItem> items)
    {
        if (button?.Flyout is MenuFlyout flyout)
        {
            flyout.ItemsSource = items;
        }
    }

    public void RefreshCharts(PerformanceViewModel vm)
    {
        if (vm.ShowGpuMultiEngineGrid)
        {
            GpuSlot0Chart?.NotifyDataUpdated();
            GpuSlot1Chart?.NotifyDataUpdated();
            GpuSlot2Chart?.NotifyDataUpdated();
            GpuSlot3Chart?.NotifyDataUpdated();
        }
        else if (vm.ShowGpuSingleEngineChart)
        {
            GpuSingleEngineChart?.NotifyDataUpdated();
        }
        else
        {
            GpuOverallChart?.NotifyDataUpdated();
        }

        if (vm.ShowGpuDedicatedMemoryChartSection)
        {
            GpuDedicatedMemoryChart?.NotifyDataUpdated();
        }

        if (vm.ShowGpuSharedMemoryChartSection)
        {
            GpuSharedMemoryChart?.NotifyDataUpdated();
        }
    }

    private void OnSlot0FlyoutOpening(object? sender, EventArgs e) => PopulateEngineFlyout(_slot0Items, GpuSlot0Button, 0);
    private void OnSlot1FlyoutOpening(object? sender, EventArgs e) => PopulateEngineFlyout(_slot1Items, GpuSlot1Button, 1);
    private void OnSlot2FlyoutOpening(object? sender, EventArgs e) => PopulateEngineFlyout(_slot2Items, GpuSlot2Button, 2);
    private void OnSlot3FlyoutOpening(object? sender, EventArgs e) => PopulateEngineFlyout(_slot3Items, GpuSlot3Button, 3);
    private void OnSingleEngineFlyoutOpening(object? sender, EventArgs e) => PopulateEngineFlyout(_singleEngineItems, GpuSingleEngineButton, -1);

    private void OnSlot0FlyoutClosed(object? sender, EventArgs e) => GpuSlot0Button?.Classes.Set("flyout-open", false);
    private void OnSlot1FlyoutClosed(object? sender, EventArgs e) => GpuSlot1Button?.Classes.Set("flyout-open", false);
    private void OnSlot2FlyoutClosed(object? sender, EventArgs e) => GpuSlot2Button?.Classes.Set("flyout-open", false);
    private void OnSlot3FlyoutClosed(object? sender, EventArgs e) => GpuSlot3Button?.Classes.Set("flyout-open", false);
    private void OnSingleEngineFlyoutClosed(object? sender, EventArgs e) => GpuSingleEngineButton?.Classes.Set("flyout-open", false);

    private void PopulateEngineFlyout(ObservableCollection<MenuItem> targetItems, Button? ownerButton, int slotIndex)
    {
        if (DataContext is not PerformanceViewModel vm)
        {
            return;
        }

        ownerButton?.Classes.Set("flyout-open", true);
        string currentEngine = vm.GetSelectedGpuEngineForSlot(slotIndex);
        IReadOnlyList<string> engines = vm.AvailableGpuEngines;

        targetItems.Clear();
        for (int i = 0; i < engines.Count; i++)
        {
            string engineName = engines[i];
            var item = new MenuItem
            {
                Header = new TextBlock { Text = engineName },
                ToggleType = MenuItemToggleType.Radio,
                GroupName = $"GpuEngineSlot{slotIndex}",
                IsChecked = string.Equals(engineName, currentEngine, StringComparison.OrdinalIgnoreCase),
            };
            item.Click += (_, _) => vm.SelectGpuEngineForSlot(slotIndex, engineName);
            targetItems.Add(item);
        }
    }
}
