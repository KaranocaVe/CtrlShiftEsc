using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views.Dialogs;

public partial class ConfirmActionDialog : Window
{
    private readonly bool _requireCheck;

    public ConfirmActionDialog()
    {
        InitializeComponent();
        WindowPlatformHelper.ApplyPlatformRenderingDefaults(this);
    }

    public ConfirmActionDialog(ConfirmDialogRequest request) : this()
    {
        _requireCheck = request.RequireCheckBoxToConfirm;
        Title = request.Title;
        TitleText.Text = request.Title;
        BodyText.Text = request.Body;
        ConfirmButton.Content = request.ConfirmButtonText;

        if (request.IsDestructive)
        {
            HeaderIcon.Bind(PathIcon.ForegroundProperty, this.GetResourceObservable("CseCriticalBrush"));
        }

        if (!request.ShowCancelButton)
        {
            CancelButton.IsVisible = false;
            Grid.SetColumnSpan(ConfirmButton, 2);
            ConfirmButton.IsCancel = true;
            if (request.IsDestructive)
            {
                HeaderIcon.Bind(PathIcon.DataProperty, this.GetResourceObservable("Icon.ErrorCircle.Filled"));
            }
        }

        if (!string.IsNullOrWhiteSpace(request.CheckBoxText))
        {
            ConfirmCheckBox.Content = new TextBlock
            {
                Text = request.CheckBoxText,
                TextWrapping = TextWrapping.Wrap,
            };
            ConfirmCheckBox.IsVisible = true;
            if (_requireCheck)
            {
                ConfirmButton.IsEnabled = false;
            }
        }
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        WindowPlatformHelper.DisableMinimizeMaximizeButtons(this);
    }

    private void OnCheckChanged(object? sender, RoutedEventArgs e)
    {
        if (_requireCheck)
        {
            ConfirmButton.IsEnabled = ConfirmCheckBox.IsChecked == true;
        }
    }

    private void OnConfirmClick(object? sender, RoutedEventArgs e)
    {
        Close(new ConfirmDialogResult(true, ConfirmCheckBox.IsChecked == true));
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        Close(new ConfirmDialogResult(false, false));
    }
}
