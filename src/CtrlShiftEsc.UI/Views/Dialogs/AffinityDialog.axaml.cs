using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;

namespace CtrlShiftEsc.UI.Views.Dialogs;

public partial class AffinityDialog : Window
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private readonly List<CheckBox> _coreBoxes = [];
    private bool _syncing;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessAffinityMask(nint hProcess, out nuint lpProcessAffinityMask, out nuint lpSystemAffinityMask);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);

    public AffinityDialog()
    {
        InitializeComponent();
        WindowPlatformHelper.ApplyPlatformRenderingDefaults(this);
    }

    public AffinityDialog(ProcessInfo process, uint logicalCores) : this()
    {
        HeaderText.Text = LocalizationService.Instance.FormatString(
            "Str.Dialog.Affinity.Prompt",
            process.Name);
        int count = (int)Math.Clamp(logicalCores, 1U, 64U);
        ulong? currentMask = TryReadCurrentAffinityMask(process.Pid);

        _syncing = true;
        int checkedCount = 0;
        for (int i = 0; i < count; i++)
        {
            bool isChecked = currentMask is null || ((currentMask.Value & (1UL << i)) != 0);
            if (isChecked)
            {
                checkedCount++;
            }

            var cb = new CheckBox
            {
                Content = $"CPU {i}",
                FontSize = 12,
                IsChecked = isChecked,
                Tag = i,
            };
            cb.Classes.Add("dialog-compact");
            cb.IsCheckedChanged += OnCoreCheckChanged;
            _coreBoxes.Add(cb);
            CpuCheckList.Children.Add(cb);
        }

        AllProcessorsCheck.IsChecked = checkedCount == _coreBoxes.Count
            ? true
            : checkedCount == 0
                ? false
                : null;
        OkButton.IsEnabled = checkedCount > 0;
        _syncing = false;
    }

    private static ulong? TryReadCurrentAffinityMask(uint pid)
    {
        if (!OperatingSystem.IsWindows() || pid == 0)
        {
            return null;
        }

        nint handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == nint.Zero)
        {
            return null;
        }

        try
        {
            if (GetProcessAffinityMask(handle, out nuint procMask, out _))
            {
                ulong mask = procMask;
                return mask != 0 ? mask : null;
            }
        }
        finally
        {
            _ = CloseHandle(handle);
        }

        return null;
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        WindowPlatformHelper.DisableMinimizeMaximizeButtons(this, showTitleIcon: false);
    }

    private void OnAllCheckChanged(object? sender, RoutedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        _syncing = true;
        // Clicking when all cores are checked unchecks all; clicking when unchecked or indeterminate checks all.
        bool target = !_coreBoxes.All(c => c.IsChecked == true);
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
