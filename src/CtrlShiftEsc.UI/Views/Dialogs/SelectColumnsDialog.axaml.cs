using Avalonia.Controls;
using Avalonia.Interactivity;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views.Dialogs;

public partial class SelectColumnsDialog : Window
{
    private readonly List<(SelectColumnEntry Entry, CheckBox Box)> _entries = [];

    public SelectColumnsDialog()
    {
        InitializeComponent();
        WindowPlatformHelper.ApplyPlatformRenderingDefaults(this);
    }

    public SelectColumnsDialog(IEnumerable<SelectColumnEntry> columns) : this()
    {
        foreach (SelectColumnEntry entry in columns)
        {
            var cb = new CheckBox
            {
                Content = entry.Label,
                FontSize = 12,
                IsChecked = entry.IsChecked,
                IsEnabled = !entry.IsMandatory,
            };
            cb.Classes.Add("dialog-compact");
            _entries.Add((entry, cb));
            ColumnsCheckList.Children.Add(cb);
        }
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        WindowPlatformHelper.DisableMinimizeMaximizeButtons(this, showTitleIcon: false);
    }

    private void OnOkClick(object? sender, RoutedEventArgs e)
    {
        var result = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach ((SelectColumnEntry entry, CheckBox box) in _entries)
        {
            result[entry.Key] = entry.IsMandatory || box.IsChecked == true;
        }

        Close(result);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        Close(null);
    }
}
