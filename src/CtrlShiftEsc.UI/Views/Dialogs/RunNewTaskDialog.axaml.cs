using Avalonia.Controls;
using Avalonia.Interactivity;

namespace CtrlShiftEsc.UI.Views.Dialogs;

public sealed record RunNewTaskResult(string Command, bool RunElevated);

public partial class RunNewTaskDialog : Window
{
    public RunNewTaskDialog()
    {
        InitializeComponent();
    }

    public RunNewTaskDialog(IEnumerable<string> mruHistory) : this()
    {
        var items = mruHistory.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().Take(15).ToList();
        CommandInput.ItemsSource = items;
        if (items.Count > 0)
        {
            CommandInput.Text = items[0];
        }
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        CommandInput.Focus();
    }

    private void OnOkClick(object? sender, RoutedEventArgs e)
    {
        string cmd = (CommandInput.Text ?? string.Empty).Trim();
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
