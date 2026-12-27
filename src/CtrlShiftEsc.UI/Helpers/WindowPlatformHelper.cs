using System.Runtime.InteropServices;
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
    /// Enables pixel-snapped layout rounding globally and applies grayscale antialiasing matching
    /// modern WinUI 3 / DirectWrite on Mica surfaces (eliminating LCD ClearType RGB color fringing
    /// on Windows and keeping identical glyph crispness across Windows, macOS, and Linux).
    /// </summary>
    public static void ApplyPlatformRenderingDefaults(Window window)
    {
        window.UseLayoutRounding = true;
        TextOptions.SetTextRenderingMode(window, TextRenderingMode.Antialias);
    }

    private const int GwlStyle = -16;
    private const nint WsMaximizeBox = 0x00010000;
    private const nint WsMinimizeBox = 0x00020000;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpFrameChanged = 0x0020;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr64(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr64(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    /// <summary>
    /// Strips Win32 minimize and maximize caption buttons from modal dialogs on Windows so the
    /// native title bar displays only the Close button, matching Windows 11 Task Manager dialogs.
    /// Safe to invoke either during construction or from <see cref="Window.OnOpened"/>.
    /// </summary>
    public static void DisableMinimizeMaximizeButtons(Window window)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        static bool TryStrip(Window w)
        {
            if (w.TryGetPlatformHandle()?.Handle is { } hwnd && hwnd != nint.Zero)
            {
                nint style = GetWindowLongPtr64(hwnd, GwlStyle);
                nint updated = style & ~(WsMinimizeBox | WsMaximizeBox);
                if (updated != style)
                {
                    _ = SetWindowLongPtr64(hwnd, GwlStyle, updated);
                    _ = SetWindowPos(hwnd, nint.Zero, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoZOrder | SwpFrameChanged);
                }

                return true;
            }

            return false;
        }

        if (!TryStrip(window))
        {
            window.Opened += (_, _) => _ = TryStrip(window);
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
