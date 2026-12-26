using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;
using CtrlShiftEsc.UI.Services;
using CtrlShiftEsc.UI.ViewModels;
using CtrlShiftEsc.UI.Views.Dialogs;

namespace CtrlShiftEsc.UI.Views;

public partial class MainWindow : Window
{
    private MainWindowViewModel? _vm;

    public MainWindow()
    {
        InitializeComponent();

        // Default to authentic Windows 11 chrome on non-Windows before DataContext attaches.
        ApplyWindowChrome();

        DataContextChanged += OnDataContextChanged;
        SizeChanged += OnWindowSizeChanged;
        ActualThemeVariantChanged += OnActualThemeVariantChanged;
        Activated += OnWindowActivated;
        Deactivated += OnWindowDeactivated;
        Opened += (_, _) => ApplyBackdropTransparency();
        Closing += OnWindowClosing;

        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnPreviewKeyUp, RoutingStrategies.Tunnel);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty && _vm is not null)
        {
            _vm.IsMaximized = WindowState == WindowState.Maximized;
        }
        else if (change.Property == ActualTransparencyLevelProperty)
        {
            ApplyBackdropTransparency();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Margins
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(nint hWnd, ref Win32Margins pMarInset);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hWnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    private void ApplyBackdropTransparency()
    {
        if (OperatingSystem.IsWindows() &&
            (ActualTransparencyLevel == WindowTransparencyLevel.Mica ||
             ActualTransparencyLevel == WindowTransparencyLevel.AcrylicBlur))
        {
            Background = Brushes.Transparent;
            // Extend DWM Mica across the full window including y=0..32 custom titlebar (official Win11 Mica pattern).
            nint hwnd = TryGetPlatformHandle()?.Handle ?? 0;
            if (hwnd != 0)
            {
                var fullSheet = new Win32Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                _ = DwmExtendFrameIntoClientArea(hwnd, ref fullSheet);
                int micaBackdrop = 2; // DWMSBT_MAINWINDOW
                _ = DwmSetWindowAttribute(hwnd, 38, ref micaBackdrop, sizeof(int));
            }
        }
        else if (OperatingSystem.IsMacOS() &&
                 (_vm?.UseCustomWin11Chrome ?? true) &&
                 ActualTransparencyLevel == WindowTransparencyLevel.Transparent)
        {
            Background = Brushes.Transparent;
        }
        else
        {
            ClearValue(BackgroundProperty);
        }
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        DetachVm();
        if (DataContext is MainWindowViewModel vm)
        {
            _vm = vm;
            vm.RequestOpenRunNewTaskDialog += OnRequestOpenRunNewTaskDialog;
            vm.RequestOpenProcessPropertiesDialog += OnRequestOpenProcessPropertiesDialog;
            vm.ConfirmDialogHandler += OnConfirmDialogAsync;
            vm.AffinityDialogHandler += OnAffinityDialogAsync;
            vm.ClipboardCopyHandler += OnClipboardCopyAsync;
            vm.ThemeChangeRequested += OnThemeChangeRequested;
            vm.WindowChromeChanged += ApplyWindowChrome;

            vm.IsMaximized = WindowState == WindowState.Maximized;
            ApplyWindowChrome();
            ApplyBackdropTransparency();

            RestoreWindowBounds(vm.Settings.Current.WindowBounds);
            vm.UpdateResponsiveLayout(Bounds.Width > 0 ? Bounds.Width : Width);
            vm.StartPolling();
        }
    }

    private void DetachVm()
    {
        if (_vm is null)
        {
            return;
        }

        _vm.RequestOpenRunNewTaskDialog -= OnRequestOpenRunNewTaskDialog;
        _vm.RequestOpenProcessPropertiesDialog -= OnRequestOpenProcessPropertiesDialog;
        _vm.ConfirmDialogHandler -= OnConfirmDialogAsync;
        _vm.AffinityDialogHandler -= OnAffinityDialogAsync;
        _vm.ClipboardCopyHandler -= OnClipboardCopyAsync;
        _vm.ThemeChangeRequested -= OnThemeChangeRequested;
        _vm.WindowChromeChanged -= ApplyWindowChrome;
        _vm = null;
    }

    private void ApplyWindowChrome()
    {
        if (OperatingSystem.IsWindows())
        {
            // BorderOnly removes Win32's opaque 32px non-client caption fill while preserving native
            // Win11 rounded corners, shadow, resize borders, and full-sheet DWM Mica from y=0..H.
            WindowDecorations = WindowDecorations.BorderOnly;
            ExtendClientAreaToDecorationsHint = true;
            ExtendClientAreaTitleBarHeightHint = 0;
            WindowDrawnDecorations.SetTitleBarDecorations(this, TitleBarDecorations.None);
        }
        else if (_vm?.UseCustomWin11Chrome ?? true)
        {
            if (OperatingSystem.IsMacOS())
            {
                TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
            }

            WindowDecorations = WindowDecorations.BorderOnly;
            ExtendClientAreaToDecorationsHint = true;
            ExtendClientAreaTitleBarHeightHint = 52;
            WindowDrawnDecorations.SetTitleBarDecorations(this, TitleBarDecorations.None);
        }
        else
        {
            if (OperatingSystem.IsMacOS())
            {
                TransparencyLevelHint =
                [
                    WindowTransparencyLevel.Mica,
                    WindowTransparencyLevel.AcrylicBlur,
                    WindowTransparencyLevel.Transparent,
                ];
            }

            WindowDecorations = WindowDecorations.Full;
            ExtendClientAreaToDecorationsHint = true;
            ExtendClientAreaTitleBarHeightHint = 52;
            WindowDrawnDecorations.SetTitleBarDecorations(
                this,
                TitleBarDecorations.MinimizeButton |
                TitleBarDecorations.MaximizeButton |
                TitleBarDecorations.CloseButton |
                (OperatingSystem.IsMacOS() ? TitleBarDecorations.FullScreenButton : TitleBarDecorations.None));
        }
    }

    private void OnMinimizeClick(object? sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void OnMaximizeRestoreClick(object? sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    private void RestoreWindowBounds(WindowBoundsSettings bounds)
    {
        if (!bounds.HasCustomBounds)
        {
            return;
        }

        if (bounds.Width >= MinWidth && bounds.Width <= 4096)
        {
            Width = bounds.Width;
        }

        if (bounds.Height >= MinHeight && bounds.Height <= 2400)
        {
            Height = bounds.Height;
        }
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_vm is not null && (Application.Current is not App app || !app.IsAutomationRun))
        {
            WindowBoundsSettings b = _vm.Settings.Current.WindowBounds;
            b.Width = Width;
            b.Height = Height;
            b.Maximized = WindowState == WindowState.Maximized;
            b.HasCustomBounds = true;
            try
            {
                _vm.Settings.Save();
            }
            catch (Exception)
            {
                // Ignore save errors on teardown
            }
        }
    }

    private void OnWindowSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        _vm?.UpdateResponsiveLayout(e.NewSize.Width);
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs e)
    {
        _vm?.NotifyThemeVariantChanged();
    }

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        if (_vm is not null)
        {
            _vm.IsWindowActive = true;
        }
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (_vm is not null)
        {
            _vm.SetCtrlFreeze(false);
            if (Application.Current is not App app || !app.IsAutomationRun)
            {
                _vm.IsWindowActive = false;
            }
        }
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        // Only drag when clicking non-interactive chrome regions, not buttons or search input.
        if (e.Source is Visual sourceVisual &&
            (sourceVisual.FindAncestorOfType<Button>(includeSelf: true) is not null ||
             sourceVisual.FindAncestorOfType<TextBox>(includeSelf: true) is not null))
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }
        else
        {
            BeginMoveDrag(e);
        }
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }

        bool isMac = OperatingSystem.IsMacOS();
        KeyModifiers mods = e.KeyModifiers;
        bool primaryMod = isMac ? mods.HasFlag(KeyModifiers.Meta) : mods.HasFlag(KeyModifiers.Control);
        bool altMod = mods.HasFlag(KeyModifiers.Alt);

        // Pure Ctrl-hold momentary freeze (not chorded with another key)
        if ((e.Key == Key.LeftCtrl || e.Key == Key.RightCtrl) && mods == KeyModifiers.Control)
        {
            _vm.SetCtrlFreeze(true);
            return;
        }

        // Any non-modifier key pressed while Ctrl held dispatches shortcut and releases momentary freeze
        if (_vm.IsCtrlFreezeActive && e.Key is not (Key.LeftCtrl or Key.RightCtrl))
        {
            _vm.SetCtrlFreeze(false);
        }

        // Focus Search: Alt+F / Cmd+F / Ctrl+F
        if (e.Key == Key.F && (primaryMod || altMod))
        {
            if (_vm.IsSearchEnabled)
            {
                GlobalSearchBox.Focus();
                GlobalSearchBox.SelectAll();
            }

            e.Handled = true;
            return;
        }

        // Escape: clear search / exit summary view / close overlay drawer
        if (e.Key == Key.Escape)
        {
            if (!string.IsNullOrEmpty(_vm.SearchQuery))
            {
                _vm.SearchQuery = string.Empty;
                e.Handled = true;
                return;
            }

            if (_vm.IsOverlayDrawerOpen)
            {
                _vm.IsOverlayDrawerOpen = false;
                e.Handled = true;
                return;
            }

            if (_vm.IsPerformanceSelected && _vm.PerformanceVm.IsSummaryView)
            {
                _vm.PerformanceVm.IsSummaryView = false;
                e.Handled = true;
                return;
            }
        }

        // Refresh Now: F5 or Cmd+R
        if (e.Key == Key.F5 || (isMac && primaryMod && e.Key == Key.R))
        {
            _ = _vm.RequestImmediateRefreshAsync();
            e.Handled = true;
            return;
        }

        // Run New Task: Alt+N / Cmd+N
        if (e.Key == Key.N && (altMod || (isMac && primaryMod)))
        {
            _vm.OpenRunNewTaskDialog();
            e.Handled = true;
            return;
        }

        // Open Settings: Ctrl+, / Cmd+, / Alt+,
        if (e.Key == Key.OemComma && (primaryMod || altMod))
        {
            _vm.NavigateToPage(NavPage.Settings);
            e.Handled = true;
            return;
        }

        // Switch Pages 1..7: Alt+1..7 or Cmd+1..7
        if (altMod || (isMac && primaryMod))
        {
            NavPage? targetPage = e.Key switch
            {
                Key.D1 => NavPage.Processes,
                Key.D2 => NavPage.Performance,
                Key.D3 => NavPage.AppHistory,
                Key.D4 => NavPage.StartupApps,
                Key.D5 => NavPage.Users,
                Key.D6 => NavPage.Details,
                Key.D7 => NavPage.Services,
                _ => null,
            };
            if (targetPage.HasValue)
            {
                _vm.NavigateToPage(targetPage.Value);
                e.Handled = true;
                return;
            }
        }

        // Next / Previous Page: Ctrl+Tab / Ctrl+Shift+Tab
        if (e.Key == Key.Tab && mods.HasFlag(KeyModifiers.Control))
        {
            _vm.NavigateToNextPage(mods.HasFlag(KeyModifiers.Shift) ? -1 : 1);
            e.Handled = true;
            return;
        }

        // Toggle Pause: Ctrl+P (Win/Linux) or Cmd+Shift+P (macOS)
        if (e.Key == Key.P && ((!isMac && mods == KeyModifiers.Control) || (isMac && primaryMod && mods.HasFlag(KeyModifiers.Shift))))
        {
            _vm.TogglePauseCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // Toggle Always on Top: Ctrl+Shift+T / Cmd+Shift+T
        if (e.Key == Key.T && primaryMod && mods.HasFlag(KeyModifiers.Shift))
        {
            _vm.ToggleAlwaysOnTopCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // End Task: Alt+E or Delete (when not typing in search box)
        if (!GlobalSearchBox.IsFocused &&
            ((e.Key == Key.E && altMod) ||
             (e.Key == Key.Delete && mods == KeyModifiers.None) ||
             (isMac && e.Key == Key.Back && primaryMod)))
        {
            if (_vm.IsProcessesSelected && _vm.ProcessesVm.CanEndSelectedTask)
            {
                _ = _vm.ProcessesVm.EndTaskCommand.ExecuteAsync(null);
                e.Handled = true;
            }
            else if (_vm.IsDetailsSelected && _vm.DetailsVm.HasSelection)
            {
                _ = _vm.DetailsVm.EndTaskCommand.ExecuteAsync(null);
                e.Handled = true;
            }
            else if (_vm.IsUsersSelected && _vm.UsersVm.CanEndSelectedProcess)
            {
                _ = _vm.UsersVm.EndSelectedProcessCommand.ExecuteAsync(null);
                e.Handled = true;
            }
        }
    }

    private void OnPreviewKeyUp(object? sender, KeyEventArgs e)
    {
        if (_vm is not null && (e.Key == Key.LeftCtrl || e.Key == Key.RightCtrl))
        {
            _vm.SetCtrlFreeze(false);
        }
    }

    private async void OnRequestOpenRunNewTaskDialog()
    {
        if (_vm is null)
        {
            return;
        }

        var dlg = new RunNewTaskDialog(_vm.Settings.Current.RunMruHistory);
        RunNewTaskResult? result = await dlg.ShowDialog<RunNewTaskResult?>(this);
        if (result is null || string.IsNullOrWhiteSpace(result.Command))
        {
            return;
        }

        List<string> mru = _vm.Settings.Current.RunMruHistory;
        mru.RemoveAll(s => string.Equals(s, result.Command, StringComparison.OrdinalIgnoreCase));
        mru.Insert(0, result.Command);
        if (mru.Count > 20)
        {
            mru.RemoveRange(20, mru.Count - 20);
        }

        _vm.Settings.Save();

        (bool ok, string msg) = ShellLauncher.RunNewTask(result.Command, result.RunElevated);
        _vm.ShowNotification(
            ok ? "success" : "error",
            LocalizationService.Instance.GetString("Str.Cmd.RunNewTask", "Run new task"),
            msg);
    }

    private async void OnRequestOpenProcessPropertiesDialog(ProcessInfo process)
    {
        if (_vm is null)
        {
            return;
        }

        var dlg = new ProcessPropertiesDialog(process, _vm.Capabilities.Platform);
        await dlg.ShowDialog(this);
    }

    private async Task<ConfirmDialogResult> OnConfirmDialogAsync(ConfirmDialogRequest request)
    {
        var dlg = new ConfirmActionDialog(request);
        ConfirmDialogResult? result = await dlg.ShowDialog<ConfirmDialogResult?>(this);
        return result ?? new ConfirmDialogResult(false, false);
    }

    private async Task<ulong?> OnAffinityDialogAsync(ProcessInfo process, uint logicalCores)
    {
        var dlg = new AffinityDialog(process, logicalCores);
        return await dlg.ShowDialog<ulong?>(this);
    }

    private async Task OnClipboardCopyAsync(string text)
    {
        if (Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
        }
    }

    private void OnThemeChangeRequested(AppThemeOption theme)
    {
        if (Application.Current is App app)
        {
            app.ApplyTheme(theme);
        }
    }
}
