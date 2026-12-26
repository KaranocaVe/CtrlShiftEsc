using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace CtrlShiftEsc.UI.Helpers;

/// <summary>
/// Suppresses chevron rotation transitions when a virtualized <see cref="ListBox"/> recycles
/// containers during fast scrolling, so only user-initiated expand/collapse clicks animate.
/// </summary>
public static class VirtualizedChevronBehavior
{
    public static void Attach(ListBox listBox)
    {
        listBox.ContainerPrepared += OnContainerPrepared;
        listBox.ContainerClearing += OnContainerClearing;
    }

    private static void OnContainerPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        if (e.Container is not Control container)
        {
            return;
        }

        container.Classes.Add("no-chevron-transition");
        Dispatcher.UIThread.Post(
            () => container.Classes.Remove("no-chevron-transition"),
            DispatcherPriority.Render);
    }

    private static void OnContainerClearing(object? sender, ContainerClearingEventArgs e)
    {
        if (e.Container is Control container)
        {
            container.Classes.Add("no-chevron-transition");
        }
    }
}
