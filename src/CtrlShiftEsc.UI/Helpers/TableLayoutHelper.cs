using Avalonia;
using Avalonia.Controls;

namespace CtrlShiftEsc.UI.Helpers;

/// <summary>
/// Attached layout properties for Win11-accurate fixed-column table hover and selection overlays.
/// </summary>
public static class TableLayoutHelper
{
    /// <summary>
    /// Constrains a table row's hover and selection overlay (<c>PART_SelectionOverlay</c>)
    /// to the exact width of visible columns so highlights and selection borders never bleed
    /// across trailing blank viewport space or intersect the vertical scrollbar.
    /// </summary>
    public static readonly AttachedProperty<double> RowOverlayWidthProperty =
        AvaloniaProperty.RegisterAttached<Control, double>(
            "RowOverlayWidth",
            typeof(TableLayoutHelper),
            defaultValue: double.NaN,
            inherits: false);

    public static double GetRowOverlayWidth(AvaloniaObject element) =>
        element.GetValue(RowOverlayWidthProperty);

    public static void SetRowOverlayWidth(AvaloniaObject element, double value) =>
        element.SetValue(RowOverlayWidthProperty, value);
}
