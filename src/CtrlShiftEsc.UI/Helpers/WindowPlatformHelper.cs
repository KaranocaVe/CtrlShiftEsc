using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using CtrlShiftEsc.UI.Localization;
using CtrlShiftEsc.UI.Views;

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
        if (OperatingSystem.IsMacOS() && window is not MainWindow)
        {
            window.AddHandler(InputElement.KeyDownEvent, OnMacDialogKeyDown, RoutingStrategies.Tunnel);
        }
    }

    private static void OnMacDialogKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is Window w && e.Key == Key.W && e.KeyModifiers == KeyModifiers.Meta)
        {
            w.Close();
            e.Handled = true;
        }
    }

    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const int GclStyle = -26;
    private const nint CsDropShadow = 0x00020000;
    private const nint WsMaximizeBox = 0x00010000;
    private const nint WsMinimizeBox = 0x00020000;
    private const nint WsExDlgModalFrame = 0x00000001;
    private const uint WmSetIcon = 0x0080;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpFrameChanged = 0x0020;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwcpRound = 2;
    private const int DwmwcpRoundSmall = 3;
    private const int DwmwaColorNone = unchecked((int)0xFFFFFFFE);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr64(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr64(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW", SetLastError = true)]
    private static extern nint GetClassLongPtr64(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetClassLongPtrW", SetLastError = true)]
    private static extern nint SetClassLongPtr64(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hWnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessageW(nint hWnd, uint msg, nint wParam, nint lParam);

    /// <summary>
    /// On Windows 11, opts Avalonia popup windows (ContextMenu, MenuFlyout, ComboBox, ToolTip) into
    /// native DWM rounded corners &amp; soft elevation shadows while removing legacy square CS_DROPSHADOW
    /// corners that otherwise jut past 8 DIP rounded flyout borders.
    /// </summary>
    public static void ApplyWindowsPopupRoundedCorners(TopLevel topLevel)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) || topLevel is not PopupRoot)
        {
            return;
        }

        if (topLevel.TryGetPlatformHandle()?.Handle is not { } hwnd || hwnd == nint.Zero)
        {
            return;
        }

        try
        {
            nint clsStyle = GetClassLongPtr64(hwnd, GclStyle);
            if ((clsStyle & CsDropShadow) != 0)
            {
                _ = SetClassLongPtr64(hwnd, GclStyle, clsStyle & ~CsDropShadow);
            }

            // Use DWMWCP_ROUNDSMALL (4 DIP corners + light Win32 menu shadow) on native PopupRoot windows
            // (ContextMenus, submenus, ToolTips, compact dialog dropdowns); WinUI 3 8 DIP MenuFlyouts and
            // Settings ComboBoxes render in Avalonia's OverlayLayer with lightweight ThemeShadow.
            int cornerPref = DwmwcpRoundSmall;
            _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref cornerPref, sizeof(int));

            // Suppress DWM's dark #B5B5B5 system border so our crisp 1px flyout border is authoritative.
            int borderNone = DwmwaColorNone;
            _ = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref borderNone, sizeof(int));
        }
        catch
        {
            // Best-effort DWM styling; ignore on older Windows or headless test hosts.
        }
    }

    /// <summary>
    /// Strips Win32 minimize and maximize caption buttons from modal dialogs on Windows so the
    /// native title bar displays only the Close button, matching Windows 11 Task Manager dialogs.
    /// Also aligns Dark-mode dialog title bars to the #2B2B2B dialog surface on Windows 11.
    /// Safe to invoke either during construction or from <see cref="Window.OnOpened"/>.
    /// </summary>
    public static void DisableMinimizeMaximizeButtons(Window window, bool showTitleIcon = true)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        bool TryStrip(Window w)
        {
            if (w.TryGetPlatformHandle()?.Handle is { } hwnd && hwnd != nint.Zero)
            {
                bool frameChanged = false;
                nint style = GetWindowLongPtr64(hwnd, GwlStyle);
                nint updated = style & ~(WsMinimizeBox | WsMaximizeBox);
                if (updated != style)
                {
                    _ = SetWindowLongPtr64(hwnd, GwlStyle, updated);
                    frameChanged = true;
                }

                if (!showTitleIcon)
                {
                    nint exStyle = GetWindowLongPtr64(hwnd, GwlExStyle);
                    if ((exStyle & WsExDlgModalFrame) == 0)
                    {
                        _ = SetWindowLongPtr64(hwnd, GwlExStyle, exStyle | WsExDlgModalFrame);
                        frameChanged = true;
                    }

                    _ = SendMessageW(hwnd, WmSetIcon, 0, nint.Zero);
                    _ = SendMessageW(hwnd, WmSetIcon, 1, nint.Zero);
                }

                if (frameChanged)
                {
                    _ = SetWindowPos(hwnd, nint.Zero, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoZOrder | SwpFrameChanged);
                }

                if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
                {
                    bool isDark = w.ActualThemeVariant == ThemeVariant.Dark;
                    int dark = isDark ? 1 : 0;
                    _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
                    // COLORREF 0x00BBGGRR: #2B2B2B Dark dialog surface vs #FFFFFF Light dialog surface
                    int captionColor = isDark ? 0x002B2B2B : 0x00FFFFFF;
                    _ = DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref captionColor, sizeof(int));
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
    /// (optional 16x16 app icon, 12px title, single 46x28 Close button, and drag-to-move). On Windows or
    /// Native chrome mode, preserves the OS dialog title bar (with Min/Max stripped on Windows).
    /// </summary>
    public static void ApplyDialogChrome(Window dialog, bool useCustomWin11Chrome, bool showTitleIcon = true, IImage? customTitleIcon = null)
    {
        if (OperatingSystem.IsWindows() || !useCustomWin11Chrome)
        {
            DisableMinimizeMaximizeButtons(dialog, showTitleIcon);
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

        if (showTitleIcon)
        {
            var icon = new Image
            {
                Width = 16,
                Height = customTitleIcon is not null ? 16 : 12,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (customTitleIcon is not null)
            {
                icon.Source = customTitleIcon;
            }
            else
            {
                icon.Bind(Image.SourceProperty, dialog.GetResourceObservable("CseAppIconImage"));
            }

            leftStack.Children.Add(icon);
        }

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

        string closeLabel = LocalizationService.Instance.GetString("Str.Window.Close", "Close");
        var closeBtn = new Button
        {
            Height = 32,
            MinHeight = 32,
            Content = closeCanvas,
        };
        ToolTip.SetTip(closeBtn, closeLabel);
        AutomationProperties.SetName(closeBtn, closeLabel);
        closeBtn.Classes.Add("caption-btn");
        closeBtn.Classes.Add("caption-close");
        closeCross.Bind(Shape.StrokeProperty, closeBtn.GetObservable(Button.ForegroundProperty));
        closeBtn.Click += (_, _) => dialog.Close();

        dialog.Activated += (_, _) =>
        {
            dialog.Classes.Remove("inactive");
            leftStack.Opacity = 1.0;
        };
        dialog.Deactivated += (_, _) =>
        {
            dialog.Classes.Add("inactive");
            leftStack.Opacity = 0.45;
        };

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

        if (dialog.CanResize)
        {
            dialog.Content = null;
            var resizeHost = new Panel();
            resizeHost.Children.Add(shellBorder);
            dialog.Content = resizeHost;
            _ = AttachBorderOnlyResizeHandles(
                dialog,
                resizeHost,
                () => dialog.CanResize && dialog.WindowState == WindowState.Normal);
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
