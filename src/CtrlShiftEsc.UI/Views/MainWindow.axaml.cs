using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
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
    private readonly TranslateTransform _drawerTranslate = new(-MainWindowViewModel.OpenPaneLength, 0.0);
    private MainWindowViewModel? _vm;
    private Action? _refreshResizeHandles;
    private CancellationTokenSource? _drawerAnimCts;
    private CancellationTokenSource? _pageAnimCts;
    private Control? _animatingPageControl;
    private PixelPoint _lastNormalPosition;
    private Size _lastNormalSize = new(1180, 740);
    private bool _hasNormalBounds;

    public MainWindow()
    {
        InitializeComponent();
        WindowPlatformHelper.ApplyPlatformRenderingDefaults(this);
        MotionPolicy.ApplyMotionClass(this);
        OverlayDrawerCard.RenderTransform = _drawerTranslate;
        _refreshResizeHandles = WindowPlatformHelper.AttachBorderOnlyResizeHandles(
            this,
            RootChromeHost,
            () => (_vm?.UseCustomWin11Chrome ?? false) && WindowState == WindowState.Normal);

        DataContextChanged += OnDataContextChanged;
        SizeChanged += OnWindowSizeChanged;
        PositionChanged += OnWindowPositionChanged;
        ActualThemeVariantChanged += OnActualThemeVariantChanged;
        Activated += OnWindowActivated;
        Deactivated += OnWindowDeactivated;
        Opened += (_, _) =>
        {
            ApplyBackdropTransparency();
            ApplyPendingMaximizedState();
        };
        Closing += OnWindowClosing;

        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnPreviewKeyUp, RoutingStrategies.Tunnel);
    }

    private bool _pendingMaximizedRestore;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty && _vm is not null)
        {
            _vm.IsMaximized = WindowState == WindowState.Maximized;
            _refreshResizeHandles?.Invoke();
            if (WindowState == WindowState.Minimized &&
                _vm.Settings.Current.HideWhenMinimized &&
                Application.Current is App { HasTrayIcon: true, IsAutomationRun: false })
            {
                Hide();
            }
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
        else if (!OperatingSystem.IsWindows() &&
                 (_vm?.UseCustomWin11Chrome ?? true) &&
                 ActualTransparencyLevel == WindowTransparencyLevel.Transparent)
        {
            Background = Brushes.Transparent;
        }
        else
        {
            ClearValue(BackgroundProperty);
        }

        // Prevent opaque corner artifacts outside CornerRadius="8" on Linux X11 compositors without RGBA alpha.
        // Guard against null because Win32 fires ActualTransparencyLevelChanged mid-InitializeComponent().
        if (WindowFrameBorder is not null)
        {
            bool noAlphaCorner = !OperatingSystem.IsWindows() &&
                                 (_vm?.UseCustomWin11Chrome ?? false) &&
                                 ActualTransparencyLevel != WindowTransparencyLevel.Transparent;
            WindowFrameBorder.Classes.Set("no-alpha-corner", noAlphaCorner);
        }
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        DetachVm();
        if (DataContext is MainWindowViewModel vm)
        {
            _vm = vm;
            vm.PropertyChanged += OnVmPropertyChanged;
            vm.RequestOpenRunNewTaskDialog += OnRequestOpenRunNewTaskDialog;
            vm.RequestOpenProcessPropertiesDialog += OnRequestOpenProcessPropertiesDialog;
            vm.ConfirmDialogHandler += OnConfirmDialogAsync;
            vm.AffinityDialogHandler += OnAffinityDialogAsync;
            vm.ClipboardCopyHandler += OnClipboardCopyAsync;
            vm.ThemeChangeRequested += OnThemeChangeRequested;
            vm.WindowChromeChanged += ApplyWindowChrome;
            vm.MinimizeOnUseRequested += OnMinimizeOnUseRequested;
            vm.ResetWindowBoundsRequested += OnResetWindowBoundsRequested;

            vm.IsMaximized = WindowState == WindowState.Maximized;
            ApplyWindowChrome();
            SyncOverlayDrawer(vm.IsOverlayDrawerOpen, animate: false);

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

        CancelDrawerAnimation();
        CancelPageAnimation();
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm.RequestOpenRunNewTaskDialog -= OnRequestOpenRunNewTaskDialog;
        _vm.RequestOpenProcessPropertiesDialog -= OnRequestOpenProcessPropertiesDialog;
        _vm.ConfirmDialogHandler -= OnConfirmDialogAsync;
        _vm.AffinityDialogHandler -= OnAffinityDialogAsync;
        _vm.ClipboardCopyHandler -= OnClipboardCopyAsync;
        _vm.ThemeChangeRequested -= OnThemeChangeRequested;
        _vm.WindowChromeChanged -= ApplyWindowChrome;
        _vm.MinimizeOnUseRequested -= OnMinimizeOnUseRequested;
        _vm.ResetWindowBoundsRequested -= OnResetWindowBoundsRequested;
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
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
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

        _refreshResizeHandles?.Invoke();
        ApplyBackdropTransparency();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }

        if (e.PropertyName == nameof(MainWindowViewModel.IsNavMinimalMode))
        {
            // Snap instantly when crossing the 0 <-> 48 Minimal breakpoint while preserving smooth 48 <-> 240 glide.
            PersistentNavRailBorder.Classes.Add("nav-rail-snap");
            Dispatcher.UIThread.Post(
                () => PersistentNavRailBorder.Classes.Remove("nav-rail-snap"),
                DispatcherPriority.Render);
        }
        else if (e.PropertyName == nameof(MainWindowViewModel.IsOverlayDrawerOpen))
        {
            SyncOverlayDrawer(_vm.IsOverlayDrawerOpen, animate: MotionPolicy.IsEnabled);
        }
        else if (e.PropertyName == nameof(MainWindowViewModel.SelectedPage))
        {
            if (MotionPolicy.IsEnabled)
            {
                PlayPageEntrance(_vm.SelectedPage);
            }
        }
    }

    private void SyncOverlayDrawer(bool isOpen, bool animate)
    {
        CancelDrawerAnimation();

        if (!animate)
        {
            OverlayDrawerHost.IsVisible = isOpen;
            _drawerTranslate.X = isOpen ? 0.0 : -MainWindowViewModel.OpenPaneLength;
            OverlayDrawerCard.Opacity = 1.0;
            if (isOpen)
            {
                OverlayNavRail.SyncSelectionIndicatorImmediate();
            }

            return;
        }

        _ = AnimateOverlayDrawerAsync(isOpen);
    }

    private async Task AnimateOverlayDrawerAsync(bool isOpen)
    {
        var cts = new CancellationTokenSource();
        _drawerAnimCts = cts;

        if (isOpen)
        {
            OverlayDrawerHost.IsVisible = true;
            Dispatcher.UIThread.Post(() => OverlayNavRail.SyncSelectionIndicatorImmediate(), DispatcherPriority.Loaded);

            double fromX = _drawerTranslate.X < -1.0 ? _drawerTranslate.X : -MainWindowViewModel.OpenPaneLength;
            _drawerTranslate.X = 0.0;
            OverlayDrawerCard.Opacity = 1.0;

            var openAnim = new Animation
            {
                Duration = MotionPolicy.DrawerOpenDuration,
                Easing = MotionPolicy.DecelerateEasing,
                FillMode = FillMode.None,
                Children =
                {
                    new KeyFrame
                    {
                        Cue = new Cue(0.0),
                        Setters =
                        {
                            new Setter(TranslateTransform.XProperty, fromX),
                            new Setter(OpacityProperty, 0.92),
                        },
                    },
                    new KeyFrame
                    {
                        Cue = new Cue(1.0),
                        Setters =
                        {
                            new Setter(TranslateTransform.XProperty, 0.0),
                            new Setter(OpacityProperty, 1.0),
                        },
                    },
                },
            };

            try
            {
                await openAnim.RunAsync(OverlayDrawerCard, cts.Token);
            }
            catch (OperationCanceledException)
            {
                // Superseded by rapid toggle
            }
        }
        else
        {
            if (!OverlayDrawerHost.IsVisible)
            {
                return;
            }

            double fromX = _drawerTranslate.X;
            double toX = -MainWindowViewModel.OpenPaneLength;
            _drawerTranslate.X = toX;

            var closeAnim = new Animation
            {
                Duration = MotionPolicy.DrawerCloseDuration,
                Easing = MotionPolicy.AccelerateEasing,
                FillMode = FillMode.None,
                Children =
                {
                    new KeyFrame
                    {
                        Cue = new Cue(0.0),
                        Setters = { new Setter(TranslateTransform.XProperty, fromX) },
                    },
                    new KeyFrame
                    {
                        Cue = new Cue(1.0),
                        Setters = { new Setter(TranslateTransform.XProperty, toX) },
                    },
                },
            };

            try
            {
                await closeAnim.RunAsync(OverlayDrawerCard, cts.Token);
                if (!cts.IsCancellationRequested)
                {
                    OverlayDrawerHost.IsVisible = false;
                }
            }
            catch (OperationCanceledException)
            {
                // Re-opened while closing
            }
        }
    }

    private void CancelDrawerAnimation()
    {
        if (_drawerAnimCts is not null)
        {
            _drawerAnimCts.Cancel();
            _drawerAnimCts.Dispose();
            _drawerAnimCts = null;
        }
    }

    private void PlayPageEntrance(NavPage page)
    {
        Control? target = page switch
        {
            NavPage.Processes => ProcessesPageView,
            NavPage.Performance => PerformancePageView,
            NavPage.AppHistory => AppHistoryPageView,
            NavPage.StartupApps => StartupAppsPageView,
            NavPage.Users => UsersPageView,
            NavPage.Details => DetailsPageView,
            NavPage.Services => ServicesPageView,
            NavPage.Settings => SettingsPageView,
            _ => null,
        };

        if (target is null)
        {
            return;
        }

        _ = RunPageEntranceAsync(target);
    }

    private async Task RunPageEntranceAsync(Control target)
    {
        CancelPageAnimation();
        var cts = new CancellationTokenSource();
        _pageAnimCts = cts;
        _animatingPageControl = target;

        var translate = target.RenderTransform as TranslateTransform;
        if (translate is null)
        {
            translate = new TranslateTransform(0.0, 0.0);
            target.RenderTransform = translate;
        }

        translate.Y = 0.0;
        target.Opacity = 1.0;

        var anim = new Animation
        {
            Duration = MotionPolicy.PageEntranceDuration,
            Easing = MotionPolicy.DecelerateEasing,
            FillMode = FillMode.None,
            Children =
            {
                new KeyFrame
                {
                    Cue = new Cue(0.0),
                    Setters =
                    {
                        new Setter(TranslateTransform.YProperty, 14.0),
                        new Setter(OpacityProperty, 0.0),
                    },
                },
                new KeyFrame
                {
                    Cue = new Cue(1.0),
                    Setters =
                    {
                        new Setter(TranslateTransform.YProperty, 0.0),
                        new Setter(OpacityProperty, 1.0),
                    },
                },
            },
        };

        try
        {
            await anim.RunAsync(target, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Superseded by rapid page switch
        }
        finally
        {
            translate.Y = 0.0;
            target.Opacity = 1.0;
        }
    }

    private void CancelPageAnimation()
    {
        if (_pageAnimCts is not null)
        {
            _pageAnimCts.Cancel();
            _pageAnimCts.Dispose();
            _pageAnimCts = null;
        }

        if (_animatingPageControl is { } ctrl)
        {
            if (ctrl.RenderTransform is TranslateTransform t)
            {
                t.Y = 0.0;
            }

            ctrl.Opacity = 1.0;
            _animatingPageControl = null;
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

        _lastNormalSize = new Size(Width, Height);

        // Restore position only if it lands inside an available display working area.
        if (Screens?.All is { Count: > 0 } allScreens)
        {
            var pt = new PixelPoint(bounds.X, bounds.Y);
            bool onScreen = allScreens.Any(s =>
                pt.X >= s.WorkingArea.X - 64 &&
                pt.X <= s.WorkingArea.Right - 120 &&
                pt.Y >= s.WorkingArea.Y &&
                pt.Y <= s.WorkingArea.Bottom - 80);
            if (onScreen)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = pt;
                _lastNormalPosition = pt;
                _hasNormalBounds = true;
            }
        }

        _pendingMaximizedRestore = bounds.Maximized;
    }

    private void ApplyPendingMaximizedState()
    {
        if (_pendingMaximizedRestore && (Application.Current is not App app || !app.IsAutomationRun))
        {
            _pendingMaximizedRestore = false;
            WindowState = WindowState.Maximized;
        }
    }

    private void OnResetWindowBoundsRequested()
    {
        WindowState = WindowState.Normal;
        Width = 1180;
        Height = 740;
        _lastNormalSize = new Size(1180, 740);
        _hasNormalBounds = false;
    }

    private void OnMinimizeOnUseRequested()
    {
        if (_vm is not null && _vm.Settings.Current.MinimizeOnUse &&
            (Application.Current is not App app || !app.IsAutomationRun))
        {
            WindowState = WindowState.Minimized;
        }
    }

    private void OnWindowPositionChanged(object? sender, PixelPointEventArgs e)
    {
        if (WindowState == WindowState.Normal)
        {
            _lastNormalPosition = e.Point;
            _hasNormalBounds = true;
        }
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_vm is not null && (Application.Current is not App app || !app.IsAutomationRun))
        {
            WindowBoundsSettings b = _vm.Settings.Current.WindowBounds;
            if (WindowState == WindowState.Normal)
            {
                b.Width = Width;
                b.Height = Height;
                b.X = Position.X;
                b.Y = Position.Y;
                b.HasCustomBounds = true;
            }
            else if (_hasNormalBounds)
            {
                b.Width = _lastNormalSize.Width;
                b.Height = _lastNormalSize.Height;
                b.X = _lastNormalPosition.X;
                b.Y = _lastNormalPosition.Y;
                b.HasCustomBounds = true;
            }

            b.Maximized = WindowState == WindowState.Maximized;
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
        if (WindowState == WindowState.Normal && e.NewSize.Width >= MinWidth && e.NewSize.Height >= MinHeight)
        {
            _lastNormalSize = e.NewSize;
        }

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

        // Only drag when clicking non-interactive chrome regions, not buttons or search shell.
        if (e.Source is Visual sourceVisual)
        {
            if (sourceVisual.FindAncestorOfType<Button>(includeSelf: true) is not null ||
                sourceVisual.FindAncestorOfType<TextBox>(includeSelf: true) is not null)
            {
                return;
            }

            if (SearchShellBorder is not null &&
                (ReferenceEquals(sourceVisual, SearchShellBorder) || SearchShellBorder.IsVisualAncestorOf(sourceVisual)))
            {
                if (_vm?.IsSearchEnabled == true)
                {
                    GlobalSearchBox.Focus();
                }

                return;
            }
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

    private void OnClearSearchClick(object? sender, RoutedEventArgs e)
    {
        _vm?.ClearSearchCommand.Execute(null);
        GlobalSearchBox.Focus();
    }

    private void OnOverlayBackdropPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is not null)
        {
            _vm.IsOverlayDrawerOpen = false;
            e.Handled = true;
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
        bool pureAlt = mods.HasFlag(KeyModifiers.Alt) && !mods.HasFlag(KeyModifiers.Control);

        // Pure Ctrl-hold momentary freeze (Avalonia may report None or Control on the initial LeftCtrl KeyDown).
        if ((e.Key == Key.LeftCtrl || e.Key == Key.RightCtrl) &&
            (mods == KeyModifiers.None || mods == KeyModifiers.Control))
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
        if (e.Key == Key.F && (primaryMod || pureAlt))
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
        if (e.Key == Key.N && (pureAlt || (isMac && primaryMod)))
        {
            _vm.OpenRunNewTaskDialog();
            e.Handled = true;
            return;
        }

        // Open Settings: Ctrl+, / Cmd+, / Alt+,
        if (e.Key == Key.OemComma && (primaryMod || pureAlt))
        {
            _vm.NavigateToPage(NavPage.Settings);
            e.Handled = true;
            return;
        }

        // Switch Pages 1..7: Alt+1..7 or Cmd+1..7
        if (pureAlt || (isMac && primaryMod))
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
            ((e.Key == Key.E && pureAlt) ||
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
        if (ok)
        {
            OnMinimizeOnUseRequested();
        }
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
