using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace CtrlShiftEsc.UI.Helpers;

/// <summary>
/// Enables native Windows Task Manager right-click semantics on virtualized <see cref="ListBox"/> tables:
/// right-clicking an unselected data row selects it before the context menu opens, while right-clicking
/// blank space, scrollbars, or non-selectable headers suppresses the context menu (without breaking
/// keyboard Shift+F10 / ContextMenu key invocation when a row is already selected). Also auto-closes
/// any open ContextMenu if the hosting page becomes hidden (e.g. tab switch via keyboard shortcut).
/// </summary>
public static class TableRightClickHelper
{
    private sealed class RightClickState
    {
        public long LastRightClickTickMs;
        public bool LastRightClickHitSelectable;
        public UserControl? AttachedOwner;
    }

    private static readonly ConditionalWeakTable<ListBox, RightClickState> States = new();

    public static void Attach(ListBox listBox, Func<object?, bool>? isSelectableItem = null)
    {
        RightClickState state = States.GetOrCreateValue(listBox);

        void CloseIfHidden(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property == Visual.IsVisibleProperty &&
                sender is Visual { IsVisible: false } &&
                listBox.ContextMenu is { IsOpen: true } menu)
            {
                menu.Close();
            }
        }

        listBox.AttachedToVisualTree += (_, _) =>
        {
            UserControl? owner = listBox.FindAncestorOfType<UserControl>();
            if (owner is not null && !ReferenceEquals(state.AttachedOwner, owner))
            {
                if (state.AttachedOwner is not null)
                {
                    state.AttachedOwner.PropertyChanged -= CloseIfHidden;
                }

                state.AttachedOwner = owner;
                owner.PropertyChanged += CloseIfHidden;
            }
        };

        listBox.DetachedFromVisualTree += (_, _) =>
        {
            if (listBox.ContextMenu is { IsOpen: true } menu)
            {
                menu.Close();
            }

            if (state.AttachedOwner is not null)
            {
                state.AttachedOwner.PropertyChanged -= CloseIfHidden;
                state.AttachedOwner = null;
            }
        };

        listBox.AddHandler(
            InputElement.PointerPressedEvent,
            (_, e) =>
            {
                if (!e.GetCurrentPoint(listBox).Properties.IsRightButtonPressed)
                {
                    return;
                }

                state.LastRightClickTickMs = Environment.TickCount64;
                if (e.Source is not Visual source ||
                    source.FindAncestorOfType<ScrollBar>(includeSelf: true) is not null)
                {
                    state.LastRightClickHitSelectable = false;
                    return;
                }

                ListBoxItem? item = source.FindAncestorOfType<ListBoxItem>(includeSelf: true);
                if (item is null || (isSelectableItem is not null && !isSelectableItem(item.DataContext)))
                {
                    state.LastRightClickHitSelectable = false;
                    return;
                }

                state.LastRightClickHitSelectable = true;
                if (!ReferenceEquals(listBox.SelectedItem, item.DataContext))
                {
                    listBox.SelectedItem = item.DataContext;
                }
            },
            RoutingStrategies.Tunnel,
            handledEventsToo: true);
    }

    public static bool ShouldCancelContextMenu(ListBox listBox, bool hasValidSelection)
    {
        if (!hasValidSelection)
        {
            return true;
        }

        if (States.TryGetValue(listBox, out RightClickState? state) &&
            Environment.TickCount64 - state.LastRightClickTickMs < 500 &&
            !state.LastRightClickHitSelectable)
        {
            return true;
        }

        return false;
    }
}
