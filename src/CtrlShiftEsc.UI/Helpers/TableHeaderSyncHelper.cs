using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace CtrlShiftEsc.UI.Helpers;

/// <summary>
/// Synchronizes a table header strip horizontally with a <see cref="ListBox"/>'s internal
/// <see cref="ScrollViewer"/> using a GPU <see cref="TranslateTransform"/> — eliminating nested
/// outer <see cref="ScrollViewer"/>s (which swallow diagonal/horizontal trackpad swipes and clip
/// vertical scrollbars off-screen) with zero header layout invalidation during horizontal scroll.
/// </summary>
public static class TableHeaderSyncHelper
{
    public static void Attach(ListBox listBox, Visual headerTarget)
    {
        var translate = new TranslateTransform(0.0, 0.0);
        headerTarget.RenderTransform = translate;

        ScrollViewer? hooked = null;

        void SyncOffset(ScrollViewer sv)
        {
            double targetX = -sv.Offset.X;
            if (Math.Abs(translate.X - targetX) > 0.05)
            {
                translate.X = targetX;
            }
        }

        void OnScrollViewerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == ScrollViewer.OffsetProperty && hooked is not null)
            {
                SyncOffset(hooked);
            }
        }

        void Unhook()
        {
            if (hooked is not null)
            {
                hooked.PropertyChanged -= OnScrollViewerPropertyChanged;
                hooked = null;
            }
        }

        void Hook()
        {
            ScrollViewer? sv = listBox.Scroll as ScrollViewer
                ?? listBox.FindDescendantOfType<ScrollViewer>();
            if (ReferenceEquals(sv, hooked))
            {
                if (hooked is not null)
                {
                    SyncOffset(hooked);
                }

                return;
            }

            Unhook();
            hooked = sv;
            if (hooked is not null)
            {
                hooked.PropertyChanged += OnScrollViewerPropertyChanged;
                SyncOffset(hooked);
            }
        }

        listBox.TemplateApplied += (_, _) => Hook();
        listBox.Loaded += (_, _) => Hook();
        listBox.AttachedToVisualTree += (_, _) => Hook();
        listBox.DetachedFromVisualTree += (_, _) => Unhook();
    }
}
