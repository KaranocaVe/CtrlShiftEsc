using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Controls;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;
using CtrlShiftEsc.UI.Services;
using CtrlShiftEsc.UI.ViewModels;
using CtrlShiftEsc.UI.Views.Dialogs;

namespace CtrlShiftEsc.UI.Views;

public partial class MainWindow : Window
{
    private readonly TranslateTransform _drawerTranslate = new(-MainWindowViewModel.OpenPaneLength, 0.0);
    private readonly FrameAnimator _drawerAnimator = new();
    private readonly BackgroundMemoryTrimmer _memoryTrimmer = new();
    private readonly MacAppNapGuard _appNapGuard = new();
    private readonly Dictionary<NavPage, Control> _mountedPages = new();
    private MainWindowViewModel? _vm;
    private Action? _refreshResizeHandles;
    private PixelPoint _lastNormalPosition;
    private Size _lastNormalSize = new(1180, 740);
    private Size? _preGraphSummarySize;
    private bool _hasNormalBounds;
    private TextPresenter? _searchTextPresenter;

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
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        Opened += (_, _) =>
        {
            ApplyBackdropTransparency();
            ApplyPendingMaximizedState();
            UpdateWindowSuspensionState();
        };
        Closing += OnWindowClosing;

        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnPreviewKeyUp, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, OnWindowPreviewPointerPressed, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnWindowPreviewPointerActivity, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerWheelChangedEvent, OnWindowPreviewPointerActivity, RoutingStrategies.Tunnel, handledEventsToo: true);
        GlobalSearchBox.TemplateApplied += OnSearchBoxTemplateApplied;
    }

    private void OnSearchBoxTemplateApplied(object? sender, TemplateAppliedEventArgs e)
    {
        if (_searchTextPresenter is not null)
        {
            _searchTextPresenter.PropertyChanged -= OnSearchPresenterPropertyChanged;
        }

        _searchTextPresenter = e.NameScope.Find<TextPresenter>("PART_TextPresenter");
        if (_searchTextPresenter is not null)
        {
            _searchTextPresenter.PropertyChanged += OnSearchPresenterPropertyChanged;
        }
    }

    private void OnSearchPresenterPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TextPresenter.PreeditTextProperty)
        {
            _vm?.SetLivePreeditFilter(_searchTextPresenter?.PreeditText, GlobalSearchBox.CaretIndex);
        }
    }

    private void OnWindowPreviewPointerActivity(object? sender, PointerEventArgs e)
    {
        // Self-heal momentary Ctrl-freeze if the OS (e.g. macOS Ctrl+Space IME switch, Ctrl+Arrow
        // Spaces, or Ctrl+Click context menu) swallowed KeyUp(LeftCtrl/RightCtrl).
        if (_vm is { IsCtrlFreezeActive: true } && !e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            _vm.SetCtrlFreeze(false);
        }
    }

    private void OnWindowPreviewPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is { IsCtrlFreezeActive: true } && !e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            _vm.SetCtrlFreeze(false);
        }

        if (GlobalSearchBox is null || !GlobalSearchBox.IsFocused)
        {
            return;
        }

        if (e.Source is Visual v &&
            (ReferenceEquals(v, SearchShellBorder) || SearchShellBorder.IsVisualAncestorOf(v)))
        {
            return;
        }

        // Clear search focus when clicking non-input areas (page command bar, empty space, headers),
        // while preserving focus when interacting with TextBox context menu Cut/Copy/Paste items.
        if (e.Source is Visual target &&
            target.FindAncestorOfType<TextBox>(includeSelf: true) is null &&
            target.FindAncestorOfType<ComboBox>(includeSelf: true) is null &&
            target.FindAncestorOfType<MenuFlyoutPresenter>(includeSelf: true) is null &&
            target.FindAncestorOfType<ContextMenu>(includeSelf: true) is null &&
            target.FindAncestorOfType<MenuItem>(includeSelf: true) is null)
        {
            FocusManager?.Focus(null);
        }
    }

    private bool _pendingMaximizedRestore;
    private WindowState _preMinimizeWindowState = WindowState.Normal;

    public void RestoreFromTray()
    {
        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = _preMinimizeWindowState switch
            {
                WindowState.Maximized => WindowState.Maximized,
                WindowState.FullScreen => WindowState.FullScreen,
                _ => WindowState.Normal,
            };
        }

        Activate();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty && _vm is not null)
        {
            if (WindowState is WindowState.Normal or WindowState.Maximized or WindowState.FullScreen)
            {
                _preMinimizeWindowState = WindowState;
            }

            _vm.IsMaximized = WindowState == WindowState.Maximized;
            _refreshResizeHandles?.Invoke();
            if (WindowState == WindowState.Minimized)
            {
                GpuReclaimer?.RequestImmediatePurge(GpuPurgeMode.FullUnlocked);
                if (_vm.Settings.Current.HideWhenMinimized &&
                    Application.Current is App { HasTrayIcon: true, IsAutomationRun: false })
                {
                    Hide();
                }
            }

            UpdateWindowSuspensionState();
        }
        else if (change.Property == IsVisibleProperty && _vm is not null)
        {
            UpdateWindowSuspensionState();
        }
        else if (change.Property == ActualTransparencyLevelProperty)
        {
            ApplyBackdropTransparency();
        }
    }

    private void UpdateWindowSuspensionState()
    {
        if (_vm is null)
        {
            return;
        }

        bool suspended = !IsVisible || WindowState == WindowState.Minimized;
        _vm.SetWindowSuspended(suspended);
        UpdateAppNapAssertion();
        if (Application.Current is not App { IsAutomationRun: true })
        {
            _memoryTrimmer.NotifySuspended(suspended);
        }
    }

    private void UpdateAppNapAssertion()
    {
        bool shouldPreventAppNap = _vm is not null &&
                                   _vm.IsActivelyMonitoring &&
                                   (Application.Current is not App { IsAutomationRun: true });
        _appNapGuard.SetActive(shouldPreventAppNap);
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
        bool winMicaActive = OperatingSystem.IsWindows() &&
                             (ActualTransparencyLevel == WindowTransparencyLevel.Mica ||
                              ActualTransparencyLevel == WindowTransparencyLevel.AcrylicBlur);
        if (winMicaActive)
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
                 ((_vm?.UseCustomWin11Chrome ?? true) && ActualTransparencyLevel == WindowTransparencyLevel.Transparent ||
                  !(_vm?.UseCustomWin11Chrome ?? true) && ActualTransparencyLevel == WindowTransparencyLevel.AcrylicBlur))
        {
            Background = Brushes.Transparent;
        }
        else
        {
            ClearValue(BackgroundProperty);
        }

        // Prevent opaque corner artifacts outside CornerRadius="8" on Linux X11 compositors without RGBA alpha,
        // and apply subtle neutral chroma scrim over Windows DWM Mica to match WinUI 3 MicaController saturation.
        // Guard against null because Win32 fires ActualTransparencyLevelChanged mid-InitializeComponent().
        if (WindowFrameBorder is not null)
        {
            WindowFrameBorder.Classes.Set("win-mica-scrim", winMicaActive);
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
            vm.SelectColumnsDialogHandler += OnSelectColumnsDialogAsync;
            vm.ClipboardCopyHandler += OnClipboardCopyAsync;
            vm.ThemeChangeRequested += OnThemeChangeRequested;
            vm.WindowChromeChanged += ApplyWindowChrome;
            vm.MinimizeOnUseRequested += OnMinimizeOnUseRequested;
            vm.ResetWindowBoundsRequested += OnResetWindowBoundsRequested;

            vm.IsMaximized = WindowState == WindowState.Maximized;
            ApplyWindowChrome();
            SyncOverlayDrawer(vm.IsOverlayDrawerOpen, animate: false);

            RestoreWindowBounds(vm.Settings.Current.WindowBounds);
            double initWidth = Bounds.Width > 0 ? Bounds.Width : Width;
            vm.UpdateResponsiveLayout(initWidth);
            SyncActivePageView(vm.SelectedPage);
            UpdateAppNapAssertion();
            vm.StartPolling();
        }
    }

    private void SyncActivePageView(NavPage page)
    {
        if (_vm is null)
        {
            return;
        }

        if (!_mountedPages.TryGetValue(page, out Control? view))
        {
            (Control created, string name, Panel host) = page switch
            {
                NavPage.Processes => ((Control)new ProcessesView { DataContext = _vm.ProcessesVm }, "ProcessesPageView", (Panel)DataPagesHost),
                NavPage.Performance => (new PerformanceView { DataContext = _vm.PerformanceVm }, "PerformancePageView", DataPagesHost),
                NavPage.AppHistory => (new AppHistoryView { DataContext = _vm.AppHistoryVm }, "AppHistoryPageView", DataPagesHost),
                NavPage.StartupApps => (new StartupAppsView { DataContext = _vm.StartupAppsVm }, "StartupAppsPageView", DataPagesHost),
                NavPage.Users => (new UsersView { DataContext = _vm.UsersVm }, "UsersPageView", DataPagesHost),
                NavPage.Details => (new DetailsView { DataContext = _vm.DetailsVm }, "DetailsPageView", DataPagesHost),
                NavPage.Services => (new ServicesView { DataContext = _vm.ServicesVm }, "ServicesPageView", DataPagesHost),
                NavPage.Settings => (new SettingsView { DataContext = _vm.SettingsVm }, "SettingsPageView", SettingsPageHost),
                _ => (new ProcessesView { DataContext = _vm.ProcessesVm }, "ProcessesPageView", DataPagesHost),
            };
            created.Name = name;
            host.Children.Add(created);
            _mountedPages[page] = created;
            view = created;
        }
        else
        {
            // Keep DataContext updated in case MainWindow is re-bound in tests
            view.DataContext = page switch
            {
                NavPage.Processes => _vm.ProcessesVm,
                NavPage.Performance => _vm.PerformanceVm,
                NavPage.AppHistory => _vm.AppHistoryVm,
                NavPage.StartupApps => _vm.StartupAppsVm,
                NavPage.Users => _vm.UsersVm,
                NavPage.Details => _vm.DetailsVm,
                NavPage.Services => _vm.ServicesVm,
                NavPage.Settings => _vm.SettingsVm,
                _ => _vm.ProcessesVm,
            };
        }

        foreach (KeyValuePair<NavPage, Control> kvp in _mountedPages)
        {
            if (kvp.Key != NavPage.Settings)
            {
                kvp.Value.IsVisible = kvp.Key == page;
            }
        }

        if (_mountedPages.Count > 1)
        {
            GpuReclaimer?.ScheduleIdleScratch();
        }
    }

    internal void RequestGpuPurge(GpuPurgeMode mode) =>
        GpuReclaimer?.RequestImmediatePurge(mode);

    private void DetachVm()
    {
        if (_vm is null)
        {
            return;
        }

        CancelDrawerAnimation();
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm.RequestOpenRunNewTaskDialog -= OnRequestOpenRunNewTaskDialog;
        _vm.RequestOpenProcessPropertiesDialog -= OnRequestOpenProcessPropertiesDialog;
        _vm.ConfirmDialogHandler -= OnConfirmDialogAsync;
        _vm.AffinityDialogHandler -= OnAffinityDialogAsync;
        _vm.SelectColumnsDialogHandler -= OnSelectColumnsDialogAsync;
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

        if (e.PropertyName == nameof(MainWindowViewModel.SelectedPage))
        {
            SyncActivePageView(_vm.SelectedPage);
        }
        else if (e.PropertyName == nameof(MainWindowViewModel.IsNavMinimalMode))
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
        else if (e.PropertyName == nameof(MainWindowViewModel.IsGraphSummaryView))
        {
            ApplyGraphSummaryWindowBounds(_vm.IsGraphSummaryView);
        }
        else if (e.PropertyName == nameof(MainWindowViewModel.CurrentUpdateSpeed))
        {
            UpdateAppNapAssertion();
        }
    }

    private void ApplyGraphSummaryWindowBounds(bool entering)
    {
        if (WindowState != WindowState.Normal)
        {
            return;
        }

        if (entering)
        {
            _preGraphSummarySize ??= new Size(Width, Height);
            Width = Math.Min(Width, 870);
            Height = Math.Min(Height, 530);
        }
        else if (_preGraphSummarySize is { } saved)
        {
            _preGraphSummarySize = null;
            Width = saved.Width;
            Height = saved.Height;
        }
    }

    private void SyncOverlayDrawer(bool isOpen, bool animate)
    {
        if (!animate)
        {
            CancelDrawerAnimation();
            OverlayDrawerHost.IsVisible = isOpen;
            _drawerTranslate.X = isOpen ? 0.0 : -MainWindowViewModel.OpenPaneLength;
            OverlayDrawerCard.Opacity = 1.0;
            if (isOpen)
            {
                OverlayNavRail.SyncSelectionIndicatorImmediate();
            }

            return;
        }

        AnimateOverlayDrawer(isOpen);
    }

    private void AnimateOverlayDrawer(bool isOpen)
    {
        if (isOpen)
        {
            bool wasVisible = OverlayDrawerHost.IsVisible;
            double fromX = wasVisible ? _drawerTranslate.X : -MainWindowViewModel.OpenPaneLength;

            // Keep OverlayDrawerCard opaque (1.0) during slide-open to avoid full-height Skia
            // offscreen SaveLayer + 24px BoxShadow re-blur every compositor frame.
            _drawerTranslate.X = fromX;
            OverlayDrawerCard.Opacity = 1.0;
            OverlayDrawerHost.IsVisible = true;
            Dispatcher.UIThread.Post(() => OverlayNavRail.SyncSelectionIndicatorImmediate(), DispatcherPriority.Loaded);

            _drawerAnimator.Run(
                OverlayDrawerCard,
                MotionPolicy.DrawerOpenDuration,
                MotionPolicy.DecelerateEasing,
                eased =>
                {
                    _drawerTranslate.X = fromX + ((0.0 - fromX) * eased);
                },
                onCompleted: () =>
                {
                    _drawerTranslate.X = 0.0;
                });
        }
        else
        {
            if (!OverlayDrawerHost.IsVisible)
            {
                return;
            }

            double fromX = _drawerTranslate.X;
            double toX = -MainWindowViewModel.OpenPaneLength;

            _drawerAnimator.Run(
                OverlayDrawerCard,
                MotionPolicy.DrawerCloseDuration,
                MotionPolicy.AccelerateEasing,
                eased =>
                {
                    _drawerTranslate.X = fromX + ((toX - fromX) * eased);
                },
                onCompleted: () =>
                {
                    _drawerTranslate.X = toX;
                    OverlayDrawerHost.IsVisible = false;
                });
        }
    }

    private void CancelDrawerAnimation()
    {
        _drawerAnimator.Cancel();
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
        _preGraphSummarySize = null;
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
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        _appNapGuard.Dispose();
        GpuReclaimer?.Dispose();
        _memoryTrimmer.Dispose();
        _drawerAnimator.Dispose();
        PersistentNavRail?.DisposeAnimator();
        OverlayNavRail?.DisposeAnimator();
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
                _vm.Settings.Flush();
                _vm.AppHistory.Flush();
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

        if (_vm is null)
        {
            return;
        }

        bool prevExpanded = _vm.IsNavPaneExpanded;
        _vm.UpdateResponsiveLayout(e.NewSize.Width);
        if (_vm.IsNavPaneExpanded != prevExpanded && !_vm.IsNavMinimalMode)
        {
            // Snap persistent nav rail width cleanly when crossing the 641 DIP resize breakpoint
            // instead of launching a 120ms full-window layout transition mid-drag.
            PersistentNavRailBorder.Classes.Add("nav-rail-snap");
            Dispatcher.UIThread.Post(
                () => PersistentNavRailBorder.Classes.Remove("nav-rail-snap"),
                DispatcherPriority.Render);
        }

        GpuReclaimer?.ScheduleIdleScratch();
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs e)
    {
        _vm?.NotifyThemeVariantChanged();
        GpuReclaimer?.ScheduleIdleScratch();
    }

    private void OnLanguageChanged(object? sender, System.Globalization.CultureInfo e)
    {
        GpuReclaimer?.ScheduleIdleScratch();
    }

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        _memoryTrimmer.NotifySuspended(false);
        GpuReclaimer?.CancelPending();
        Classes.Remove("inactive");
        if (_vm is not null)
        {
            _vm.IsWindowActive = true;
            _vm.SetCtrlFreeze(false);
            UpdateWindowSuspensionState();
            if (string.IsNullOrWhiteSpace(_vm.ActiveLanguageOverride) &&
                string.Equals(_vm.Settings.Current.Language, LocalizationService.SystemLanguageCode, StringComparison.OrdinalIgnoreCase))
            {
                LocalizationService.Instance.RefreshSystemLanguageIfNeeded();
            }
        }
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (_vm is not null)
        {
            _vm.SetCtrlFreeze(false);
            if (Application.Current is not App app || !app.IsAutomationRun)
            {
                Classes.Add("inactive");
                _vm.IsWindowActive = false;
                // Keep live-visible unfocused monitoring free of FullUnlocked GPU/CPU cache purges
                // (which would run mid-frame while Metal renders live charts); trim only idle scratch.
                GpuReclaimer?.ScheduleIdleScratch();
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
        bool primaryOnly = isMac ? mods == KeyModifiers.Meta : mods == KeyModifiers.Control;
        bool primaryShift = isMac
            ? mods == (KeyModifiers.Meta | KeyModifiers.Shift)
            : mods == (KeyModifiers.Control | KeyModifiers.Shift);
        bool pureAlt = mods == KeyModifiers.Alt;

        // Pure Ctrl-hold momentary freeze (Avalonia may report None or Control on the initial LeftCtrl KeyDown).
        // Skip while typing in a TextBox (e.g. GlobalSearchBox) so macOS Ctrl+Space IME switching never freezes tables.
        if ((e.Key == Key.LeftCtrl || e.Key == Key.RightCtrl) &&
            (mods == KeyModifiers.None || mods == KeyModifiers.Control))
        {
            bool editingText = GlobalSearchBox.IsFocused ||
                               (e.Source is Visual src && src.FindAncestorOfType<TextBox>(includeSelf: true) is not null);
            if (!editingText)
            {
                _vm.SetCtrlFreeze(true);
            }

            return;
        }

        // Any non-modifier key pressed while Ctrl held dispatches shortcut and releases momentary freeze
        if (_vm.IsCtrlFreezeActive && e.Key is not (Key.LeftCtrl or Key.RightCtrl))
        {
            _vm.SetCtrlFreeze(false);
        }

        // macOS standard Close Window (Cmd+W) and Minimize (Cmd+M)
        if (isMac && primaryOnly && e.Key == Key.W)
        {
            Close();
            e.Handled = true;
            return;
        }

        if (isMac && primaryOnly && e.Key == Key.M)
        {
            WindowState = WindowState.Minimized;
            e.Handled = true;
            return;
        }

        // Focus Search: Alt+F / Cmd+F / Ctrl+F
        if (e.Key == Key.F && (primaryOnly || pureAlt))
        {
            if (_vm.IsSearchEnabled)
            {
                GlobalSearchBox.Focus();
                GlobalSearchBox.SelectAll();
            }

            e.Handled = true;
            return;
        }

        // Escape: clear search / exit summary view / exit graph summary view / close overlay drawer
        // Let open MenuFlyouts, ContextMenus, and ComboBox dropdowns consume Escape first!
        if (e.Key == Key.Escape)
        {
            if (HasOpenPopupOrDropdown(e.Source as Visual))
            {
                return;
            }

            if (_vm.IsSearchEnabled && !string.IsNullOrEmpty(_vm.SearchQuery))
            {
                _vm.SearchQuery = string.Empty;
                if (GlobalSearchBox.IsFocused)
                {
                    FocusManager?.Focus(null);
                }

                e.Handled = true;
                return;
            }

            if (_vm.IsSearchEnabled && GlobalSearchBox.IsFocused)
            {
                FocusManager?.Focus(null);
                e.Handled = true;
                return;
            }

            if (_vm.IsOverlayDrawerOpen)
            {
                _vm.IsOverlayDrawerOpen = false;
                e.Handled = true;
                return;
            }

            if (_vm.IsPerformanceSelected && _vm.PerformanceVm.IsGraphSummaryView)
            {
                _vm.PerformanceVm.IsGraphSummaryView = false;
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
        if (e.Key == Key.F5 || (isMac && primaryOnly && e.Key == Key.R))
        {
            _ = _vm.RequestImmediateRefreshAsync();
            e.Handled = true;
            return;
        }

        // Run New Task: Alt+N / Cmd+N
        if (e.Key == Key.N && (pureAlt || (isMac && primaryOnly)))
        {
            _vm.OpenRunNewTaskDialog();
            e.Handled = true;
            return;
        }

        // Open Settings: Ctrl+, / Cmd+, / Alt+,
        if (e.Key == Key.OemComma && (primaryOnly || pureAlt))
        {
            _vm.NavigateToPage(NavPage.Settings);
            e.Handled = true;
            return;
        }

        // Switch Pages 1..7: Alt+1..7 or Cmd+1..7
        if (pureAlt || (isMac && primaryOnly))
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
        if (e.Key == Key.P && ((!isMac && primaryOnly) || (isMac && primaryShift)))
        {
            _vm.TogglePauseCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // Toggle Always on Top: Ctrl+Shift+T / Cmd+Shift+T
        if (e.Key == Key.T && primaryShift)
        {
            _vm.ToggleAlwaysOnTopCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // Copy Performance Summary / Selected Row: Ctrl+C / Cmd+C (when not editing search box)
        if (!GlobalSearchBox.IsFocused && primaryOnly && e.Key == Key.C)
        {
            if (_vm.IsPerformanceSelected)
            {
                _ = _vm.PerformanceVm.CopySummaryCommand.ExecuteAsync(null);
                e.Handled = true;
                return;
            }

            if (_vm.IsProcessesSelected && _vm.ProcessesVm.HasSelectedProcess)
            {
                _ = _vm.ProcessesVm.CopySelectedRowCommand.ExecuteAsync(null);
                e.Handled = true;
                return;
            }

            if (_vm.IsAppHistorySelected && _vm.AppHistoryVm.HasSelection)
            {
                _ = _vm.AppHistoryVm.CopySelectedNameCommand.ExecuteAsync(null);
                e.Handled = true;
                return;
            }
        }

        // Toggle Efficiency Mode: Alt+V (when not typing in search box)
        if (!GlobalSearchBox.IsFocused && pureAlt && e.Key == Key.V)
        {
            if (_vm.IsProcessesSelected && _vm.ProcessesVm.CanToggleEfficiencyMode)
            {
                _ = _vm.ProcessesVm.ToggleEfficiencyModeCommand.ExecuteAsync(null);
                e.Handled = true;
                return;
            }

            if (_vm.IsDetailsSelected && _vm.DetailsVm.CanToggleEfficiencyMode)
            {
                _ = _vm.DetailsVm.ToggleEfficiencyModeCommand.ExecuteAsync(null);
                e.Handled = true;
                return;
            }
        }

        // End Process Tree: Shift+Delete (when not typing in search box)
        if (!GlobalSearchBox.IsFocused && e.Key == Key.Delete && mods == KeyModifiers.Shift)
        {
            if (_vm.IsProcessesSelected && _vm.ProcessesVm.CanEndSelectedTask)
            {
                _ = _vm.ProcessesVm.EndProcessTreeCommand.ExecuteAsync(null);
                e.Handled = true;
                return;
            }

            if (_vm.IsDetailsSelected && _vm.DetailsVm.HasSelection)
            {
                _ = _vm.DetailsVm.EndProcessTreeCommand.ExecuteAsync(null);
                e.Handled = true;
                return;
            }
        }

        // End Task: Alt+E or Delete (when not typing in search box)
        if (!GlobalSearchBox.IsFocused &&
            ((e.Key == Key.E && pureAlt) ||
             (e.Key == Key.Delete && mods == KeyModifiers.None) ||
             (isMac && e.Key == Key.Back && primaryOnly)))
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

        string? initialText = null;
        bool initialElevated = false;

        while (true)
        {
            var dlg = new RunNewTaskDialog(_vm.Settings.Current.RunMruHistory, initialText, initialElevated);
            WindowPlatformHelper.ApplyDialogChrome(dlg, _vm.UseCustomWin11Chrome, showTitleIcon: true, customTitleIcon: RunNewTaskDialog.TitleBarIconBitmap);
            RunNewTaskResult? result = await dlg.ShowDialog<RunNewTaskResult?>(this);
            if (result is null || string.IsNullOrWhiteSpace(result.Command))
            {
                return;
            }

            (bool ok, string msg) = ShellLauncher.RunNewTask(result.Command, result.RunElevated);
            if (ok)
            {
                List<string> mru = _vm.Settings.Current.RunMruHistory;
                mru.RemoveAll(s => string.Equals(s, result.Command, StringComparison.OrdinalIgnoreCase));
                mru.Insert(0, result.Command);
                if (mru.Count > 20)
                {
                    mru.RemoveRange(20, mru.Count - 20);
                }

                _vm.Settings.Save();
                OnMinimizeOnUseRequested();
                return;
            }

            var errDlg = new ConfirmActionDialog(new ConfirmDialogRequest(
                Title: result.Command,
                Body: msg,
                ConfirmButtonText: LocalizationService.Instance.GetString("Str.Dialog.Ok", "OK"),
                IsDestructive: true,
                ShowCancelButton: false));
            if (Application.Current is App appForErr && appForErr.GetAppWindowIcon() is { } errIcon)
            {
                errDlg.Icon = errIcon;
            }

            WindowPlatformHelper.ApplyDialogChrome(errDlg, _vm.UseCustomWin11Chrome);
            await errDlg.ShowDialog<ConfirmDialogResult?>(this);

            initialText = result.Command;
            initialElevated = result.RunElevated;
        }
    }

    private async void OnRequestOpenProcessPropertiesDialog(ProcessInfo process)
    {
        if (_vm is null)
        {
            return;
        }

        var dlg = new ProcessPropertiesDialog(process, _vm.Capabilities.Platform);
        if (Application.Current is App app && app.GetAppWindowIcon() is { } icon)
        {
            dlg.Icon = icon;
        }

        WindowPlatformHelper.ApplyDialogChrome(dlg, _vm.UseCustomWin11Chrome);
        await dlg.ShowDialog(this);
    }

    private async Task<ConfirmDialogResult> OnConfirmDialogAsync(ConfirmDialogRequest request)
    {
        var dlg = new ConfirmActionDialog(request);
        if (Application.Current is App app && app.GetAppWindowIcon() is { } icon)
        {
            dlg.Icon = icon;
        }

        WindowPlatformHelper.ApplyDialogChrome(dlg, _vm?.UseCustomWin11Chrome ?? false);
        ConfirmDialogResult? result = await dlg.ShowDialog<ConfirmDialogResult?>(this);
        return result ?? new ConfirmDialogResult(false, false);
    }

    private async Task<ulong?> OnAffinityDialogAsync(ProcessInfo process, uint logicalCores)
    {
        var dlg = new AffinityDialog(process, logicalCores);
        WindowPlatformHelper.ApplyDialogChrome(dlg, _vm?.UseCustomWin11Chrome ?? false, showTitleIcon: false);
        return await dlg.ShowDialog<ulong?>(this);
    }

    private async Task<Dictionary<string, bool>?> OnSelectColumnsDialogAsync(IReadOnlyList<SelectColumnEntry> columns)
    {
        var dlg = new SelectColumnsDialog(columns);
        WindowPlatformHelper.ApplyDialogChrome(dlg, _vm?.UseCustomWin11Chrome ?? false, showTitleIcon: false);
        return await dlg.ShowDialog<Dictionary<string, bool>?>(this);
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

    private bool HasOpenPopupOrDropdown(Visual? eventSource)
    {
        static bool IsPopupOrOpenCombo(Visual? visual)
        {
            if (visual is null)
            {
                return false;
            }

            if (visual.FindAncestorOfType<MenuFlyoutPresenter>(includeSelf: true) is not null ||
                visual.FindAncestorOfType<ContextMenu>(includeSelf: true) is not null ||
                visual.FindAncestorOfType<OverlayPopupHost>(includeSelf: true) is not null ||
                visual.FindAncestorOfType<PopupRoot>(includeSelf: true) is not null ||
                visual.FindAncestorOfType<ComboBoxItem>(includeSelf: true) is not null)
            {
                return true;
            }

            return visual.FindAncestorOfType<ComboBox>(includeSelf: true) is { IsDropDownOpen: true };
        }

        if (IsPopupOrOpenCombo(eventSource) || IsPopupOrOpenCombo(FocusManager?.GetFocusedElement() as Visual))
        {
            return true;
        }

        // MenuFlyout and Settings ComboBox popups host inside this window's OverlayLayer
        // (ShouldUseOverlayLayer = true), even when keyboard focus remains on the trigger button.
        if (OverlayLayer.GetOverlayLayer(this) is { } overlayLayer)
        {
            foreach (Control child in overlayLayer.Children)
            {
                if (child.IsVisible && child is OverlayPopupHost)
                {
                    return true;
                }
            }
        }

        return false;
    }
}
