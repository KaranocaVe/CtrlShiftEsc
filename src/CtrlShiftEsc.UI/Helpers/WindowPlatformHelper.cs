using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace CtrlShiftEsc.UI.Helpers;

/// <summary>
/// Normalizes text rendering, layout rounding, and client-side window resize behavior across
/// Windows, macOS, and Linux so Avalonia's self-drawn UI maintains identical sharpness and
/// ergonomics on all three platforms.
/// </summary>
public static class WindowPlatformHelper
{
    private const double EdgeGripThickness = 5.0;
    private const double CornerGripSize = 10.0;
    private const double CaptionButtonsWidth = 138.0;
    private const double CaptionButtonsHeight = 32.0;
    private const double TopRightCornerGripSize = 3.0;

    /// <summary>
    /// Enables pixel-snapped layout rounding globally and applies the optimal platform-native
    /// Skia/DirectWrite text antialiasing mode on <paramref name="window"/>.
    /// </summary>
    public static void ApplyPlatformRenderingDefaults(Window window)
    {
        window.UseLayoutRounding = true;
        if (OperatingSystem.IsWindows())
        {
            TextOptions.SetTextRenderingMode(window, TextRenderingMode.SubpixelAntialias);
        }
        else
        {
            TextOptions.SetTextRenderingMode(window, TextRenderingMode.Antialias);
        }
    }

    /// <summary>
    /// Attaches 8 lightweight transparent perimeter resize strips wired to
    /// <see cref="Window.BeginResizeDrag"/> for <see cref="WindowDecorations.BorderOnly"/> windows
    /// on macOS and Linux, returning an updater action to toggle visibility when chrome or
    /// window state changes.
    /// </summary>
    public static Action AttachBorderOnlyResizeHandles(
        Window window,
        Panel hostPanel,
        Func<bool> isActive)
    {
        if (OperatingSystem.IsWindows())
        {
            return static () => { };
        }

        var grips = new List<Border>(8);

        Border CreateGrip(
            WindowEdge edge,
            StandardCursorType cursor,
            HorizontalAlignment hAlign,
            VerticalAlignment vAlign,
            double width,
            double height,
            Thickness margin,
            int zIndex)
        {
            var grip = new Border
            {
                Background = Brushes.Transparent,
                HorizontalAlignment = hAlign,
                VerticalAlignment = vAlign,
                Margin = margin,
                Cursor = new Cursor(cursor),
                ZIndex = zIndex,
            };
            if (!double.IsNaN(width))
            {
                grip.Width = width;
            }

            if (!double.IsNaN(height))
            {
                grip.Height = height;
            }

            grip.PointerPressed += (_, e) =>
            {
                if (isActive() && e.GetCurrentPoint(window).Properties.IsLeftButtonPressed)
                {
                    window.BeginResizeDrag(edge, e);
                    e.Handled = true;
                }
            };
            grips.Add(grip);
            hostPanel.Children.Add(grip);
            return grip;
        }

        // 4 straight edges (leave corners and top-right 3x46 Win11 caption buttons clear)
        CreateGrip(WindowEdge.North, StandardCursorType.SizeNorthSouth, HorizontalAlignment.Stretch, VerticalAlignment.Top, double.NaN, EdgeGripThickness, new Thickness(CornerGripSize, 0, CaptionButtonsWidth, 0), 90);
        CreateGrip(WindowEdge.South, StandardCursorType.SizeNorthSouth, HorizontalAlignment.Stretch, VerticalAlignment.Bottom, double.NaN, EdgeGripThickness, new Thickness(CornerGripSize, 0, CornerGripSize, 0), 90);
        CreateGrip(WindowEdge.West, StandardCursorType.SizeWestEast, HorizontalAlignment.Left, VerticalAlignment.Stretch, EdgeGripThickness, double.NaN, new Thickness(0, CornerGripSize, 0, CornerGripSize), 90);
        CreateGrip(WindowEdge.East, StandardCursorType.SizeWestEast, HorizontalAlignment.Right, VerticalAlignment.Stretch, EdgeGripThickness, double.NaN, new Thickness(0, CaptionButtonsHeight, 0, CornerGripSize), 90);

        // 4 corners (keep NorthEast minimal so it never steals Close button clicks)
        CreateGrip(WindowEdge.NorthWest, StandardCursorType.TopLeftCorner, HorizontalAlignment.Left, VerticalAlignment.Top, CornerGripSize, CornerGripSize, default, 91);
        CreateGrip(WindowEdge.NorthEast, StandardCursorType.TopRightCorner, HorizontalAlignment.Right, VerticalAlignment.Top, TopRightCornerGripSize, TopRightCornerGripSize, default, 91);
        CreateGrip(WindowEdge.SouthWest, StandardCursorType.BottomLeftCorner, HorizontalAlignment.Left, VerticalAlignment.Bottom, CornerGripSize, CornerGripSize, default, 91);
        CreateGrip(WindowEdge.SouthEast, StandardCursorType.BottomRightCorner, HorizontalAlignment.Right, VerticalAlignment.Bottom, CornerGripSize, CornerGripSize, default, 91);

        void Refresh()
        {
            bool enabled = isActive();
            foreach (Border grip in grips)
            {
                grip.IsVisible = enabled;
                grip.IsHitTestVisible = enabled;
            }
        }

        Refresh();
        return Refresh;
    }
}
