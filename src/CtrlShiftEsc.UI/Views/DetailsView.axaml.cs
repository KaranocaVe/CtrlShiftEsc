using System.ComponentModel;
using Avalonia.Controls;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views;

public partial class DetailsView : UserControl
{
    private DetailsViewModel? _boundVm;

    public DetailsView()
    {
        InitializeComponent();
        TableRightClickHelper.Attach(DetailsListBox);
        ColumnResizeHelper.Attach(this, key => DataContext is DetailsViewModel vm ? vm.BeginColumnResize(key) : null);
        DataContextChanged += (_, _) => RebindScrollRequest();
        DetachedFromVisualTree += (_, _) => UnbindScrollRequest();
    }

    private void RebindScrollRequest()
    {
        UnbindScrollRequest();
        if (DataContext is DetailsViewModel vm)
        {
            _boundVm = vm;
            vm.ScrollToRowRequested += OnScrollToRowRequested;
        }
    }

    private void UnbindScrollRequest()
    {
        if (_boundVm is not null)
        {
            _boundVm.ScrollToRowRequested -= OnScrollToRowRequested;
            _boundVm = null;
        }
    }

    private void OnScrollToRowRequested(DetailRowViewModel row)
    {
        DetailsListBox.ScrollIntoView(row);
    }

    private void OnContextMenuOpening(object? sender, CancelEventArgs e)
    {
        if (DataContext is not DetailsViewModel vm ||
            TableRightClickHelper.ShouldCancelContextMenu(DetailsListBox, vm.HasSelection))
        {
            e.Cancel = true;
        }
    }
}
