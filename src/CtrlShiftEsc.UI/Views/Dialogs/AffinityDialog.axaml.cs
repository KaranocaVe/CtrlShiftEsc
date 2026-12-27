using Avalonia.Controls;
using Avalonia.Interactivity;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Helpers;

namespace CtrlShiftEsc.UI.Views.Dialogs;

public partial class AffinityDialog : Window
{
    private readonly List<CheckBox> _coreBoxes = [];
    private bool _syncing;

    public AffinityDialog()
    {
        InitializeComponent();
        WindowPlatformHelper.ApplyPlatformRenderingDefaults(this);
    }

    public AffinityDialog(ProcessInfo process, uint logicalCores) : this()
    {
        HeaderText.Text = $"{process.Name} (PID {process.Pid})";
        int count = (int)Math.Clamp(logicalCores, 1U, 64U);
        for (int i = 0; i < count; i++)
        {
            var cb = new CheckBox
            {
                Content = $"CPU {i}",
                IsChecked = true,
                Tag = i,
            };
            cb.IsCheckedChanged += OnCoreCheckChanged;
            _coreBoxes.Add(cb);
            CpuCheckList.Children.Add(cb);
        }
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        WindowPlatformHelper.DisableMinimizeMaximizeButtons(this);
    }

    private void OnAllCheckChanged(object? sender, RoutedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        _syncing = true;
        // Clicking from indeterminate resolves to checked; clicking checked unchecks all.
        bool target = AllProcessorsCheck.IsChecked != false;
        AllProcessorsCheck.IsChecked = target;
        foreach (CheckBox cb in _coreBoxes)
        {
            cb.IsChecked = target;
        }

        OkButton.IsEnabled = target;
        _syncing = false;
    }

    private void OnCoreCheckChanged(object? sender, RoutedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        _syncing = true;
        int checkedCount = _coreBoxes.Count(c => c.IsChecked == true);
        AllProcessorsCheck.IsChecked = checkedCount == _coreBoxes.Count
            ? true
            : checkedCount == 0
                ? false
                : null;
        OkButton.IsEnabled = checkedCount > 0;
        _syncing = false;
    }

    private void OnOkClick(object? sender, RoutedEventArgs e)
    {
        ulong mask = 0;
        foreach (CheckBox cb in _coreBoxes)
        {
            if (cb.IsChecked == true && cb.Tag is int bit && bit < 64)
            {
                mask |= 1UL << bit;
            }
        }

        Close(mask == 0 ? null : mask);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        Close(null);
    }
}
