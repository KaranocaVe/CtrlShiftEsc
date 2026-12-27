using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;

namespace CtrlShiftEsc.UI.Views.Dialogs;

public sealed record RunNewTaskResult(string Command, bool RunElevated);

public partial class RunNewTaskDialog : Window
{
    public RunNewTaskDialog()
    {
        InitializeComponent();
        WindowPlatformHelper.ApplyPlatformRenderingDefaults(this);
        CommandInput.PlaceholderText = OperatingSystem.IsWindows()
            ? "notepad.exe / cmd / powershell"
            : OperatingSystem.IsMacOS()
                ? "Calculator.app / open -a Terminal / zsh"
                : "xdg-open / bash / htop";
        UpdateOkState();
    }

    public RunNewTaskDialog(IEnumerable<string> mruHistory) : this()
    {
        var items = mruHistory.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().Take(15).ToList();
        CommandInput.ItemsSource = items;
        if (items.Count > 0)
        {
            CommandInput.Text = items[0];
        }

        UpdateOkState();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        WindowPlatformHelper.DisableMinimizeMaximizeButtons(this);
        CommandInput.Focus();
        UpdateOkState();
    }

    private void OnCommandInputPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ComboBox.TextProperty || e.Property == ComboBox.SelectedItemProperty)
        {
            UpdateOkState();
        }
    }

    private void UpdateOkState()
    {
        string text = CommandInput.Text ?? CommandInput.SelectedItem?.ToString() ?? string.Empty;
        OkButton.IsEnabled = !string.IsNullOrWhiteSpace(text);
    }

    private async void OnBrowseClick(object? sender, RoutedEventArgs e)
    {
        IStorageProvider? provider = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (provider is null)
        {
            return;
        }

        try
        {
            IReadOnlyList<IStorageFile> files = await provider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = LocalizationService.Instance.GetString("Str.Dialog.RunTask.Title", "Create new task"),
                AllowMultiple = false,
            });
            if (files.Count > 0)
            {
                string? localPath = files[0].TryGetLocalPath();
                if (!string.IsNullOrWhiteSpace(localPath))
                {
                    CommandInput.Text = localPath.Contains(' ') ? $"\"{localPath}\"" : localPath;
                    UpdateOkState();
                }
            }
        }
        catch (Exception)
        {
            // Ignore file picker cancellation or headless unavailability.
        }
    }

    private void OnOkClick(object? sender, RoutedEventArgs e)
    {
        string cmd = (CommandInput.Text ?? CommandInput.SelectedItem?.ToString() ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cmd))
        {
            return;
        }

        Close(new RunNewTaskResult(cmd, RunElevatedCheckBox.IsChecked == true));
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        Close(null);
    }
}
