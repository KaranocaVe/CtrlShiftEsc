using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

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
    /// Applies authentic Windows 11 dialog chrome when running on macOS/Linux in Windows 11 chrome mode:
    /// strips native macOS traffic-light bars and renders a crisp 32 DIP Win11 dialog title bar
    /// (16x16 app icon, 12px title, single 46x28 Close button, and drag-to-move). On Windows or
    /// Native chrome mode, preserves the OS dialog title bar (with Min/Max stripped on Windows).
    /// </summary>
    public static void ApplyDialogChrome(Window dialog, bool useCustomWin11Chrome)
    {
        if (OperatingSystem.IsWindows() || !useCustomWin11Chrome)
        {
            DisableMinimizeMaximizeButtons(dialog);
            return;
        }

        if (dialog.Content is not Border shellBorder || !shellBorder.Classes.Contains("winui-dialog-shell"))
        {
            return;
        }

        dialog.WindowDecorations = WindowDecorations.BorderOnly;
        dialog.ExtendClientAreaToDecorationsHint = true;
        dialog.ExtendClientAreaTitleBarHeightHint = 32;
        WindowDrawnDecorations.SetTitleBarDecorations(dialog, TitleBarDecorations.None);
        dialog.TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        dialog.Background = Brushes.Transparent;
        shellBorder.Classes.Add("win11-dialog-chrome");

        var titleGrid = new Grid
        {
            Height = 32,
            ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"),
            Background = Brushes.Transparent,
        };

        var leftStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 8, 0),
            Spacing = 8,
            IsHitTestVisible = false,
        };

        var icon = new Image
        {
            Width = 16,
            Height = 12,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
        };
        icon.Bind(Image.SourceProperty, dialog.GetResourceObservable("CseAppIconImage"));

        var titleText = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeight.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        titleText.Bind(TextBlock.FontFamilyProperty, dialog.GetResourceObservable("CseUiFontFamily"));
        titleText.Bind(TextBlock.ForegroundProperty, dialog.GetResourceObservable("CseTitleTextForegroundBrush"));
        titleText.Bind(TextBlock.TextProperty, dialog.GetObservable(Window.TitleProperty));

        leftStack.Children.Add(icon);
        leftStack.Children.Add(titleText);

        var closeCross = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M 0.5,0.5 L 9.5,9.5 M 9.5,0.5 L 0.5,9.5"),
            StrokeThickness = 1,
        };
        var closeCanvas = new Canvas
        {
            Width = 10,
            Height = 10,
            UseLayoutRounding = true,
            IsHitTestVisible = false,
        };
        closeCanvas.Children.Add(closeCross);

        var closeBtn = new Button
        {
            Height = 32,
            MinHeight = 32,
            Content = closeCanvas,
        };
        closeBtn.Classes.Add("caption-btn");
        closeBtn.Classes.Add("caption-close");
        closeCross.Bind(Shape.StrokeProperty, closeBtn.GetObservable(Button.ForegroundProperty));
        closeBtn.Click += (_, _) => dialog.Close();

        Grid.SetColumn(leftStack, 0);
        Grid.SetColumn(closeBtn, 1);
        titleGrid.Children.Add(leftStack);
        titleGrid.Children.Add(closeBtn);

        titleGrid.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(dialog).Properties.IsLeftButtonPressed &&
                e.Source is Visual v &&
                v.FindAncestorOfType<Button>(includeSelf: true) is null)
            {
                dialog.BeginMoveDrag(e);
            }
        };

        Control? originalChild = shellBorder.Child;
        shellBorder.Child = null;
        var rootGrid = new Grid
        {
            RowDefinitions = RowDefinitions.Parse("32,*"),
        };
        Grid.SetRow(titleGrid, 0);
        rootGrid.Children.Add(titleGrid);
        if (originalChild is not null)
        {
            Grid.SetRow(originalChild, 1);
            rootGrid.Children.Add(originalChild);
        }

        shellBorder.Child = rootGrid;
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
