using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views.Controls;

/// <summary>
/// Reusable Windows 11 25H2 NavigationView rail used by both the persistent side rail and
/// the responsive overlay drawer. Hosts a single connected 3x16 accent selection pill that
/// glides and vertically stretches across all 7 primary items and the footer Settings item.
/// </summary>
public partial class NavRailView : UserControl
{
    public static readonly StyledProperty<bool> ShowLabelsProperty =
        AvaloniaProperty.Register<NavRailView, bool>(nameof(ShowLabels), true);

    public static readonly StyledProperty<bool> ShowHamburgerProperty =
        AvaloniaProperty.Register<NavRailView, bool>(nameof(ShowHamburger), true);

    public static readonly StyledProperty<bool> IsOverlayRailProperty =
        AvaloniaProperty.Register<NavRailView, bool>(nameof(IsOverlayRail), false);

    private readonly ScaleTransform _pillScale = new(1.0, 1.0);
    private readonly TranslateTransform _pillTranslate = new(0.0, 0.0);
    private readonly RectangleGeometry _pillClipGeometry = new();
    private readonly FrameAnimator _pillAnimator = new();
    private readonly Button?[] _navButtonCache = new Button?[8];

    private MainWindowViewModel? _vm;
    private double? _lastPillY;
    private double _lastRailHeight;
    private bool _hasInitialPlacement;
    private bool _isSubscribedLayoutUpdated;

    public NavRailView()
    {
        InitializeComponent();
        ActiveIndicatorPill.RenderTransform = new TransformGroup
        {
            Children = { _pillScale, _pillTranslate },
        };

        DataContextChanged += OnDataContextChanged;
        SizeChanged += OnRailSizeChanged;
        NavScrollViewer.ScrollChanged += (_, _) => SnapPillToSelected(animate: false);
        EnsureLayoutUpdatedSubscription();
    }

    public bool ShowLabels
    {
        get => GetValue(ShowLabelsProperty);
        set => SetValue(ShowLabelsProperty, value);
    }

    public bool ShowHamburger
    {
        get => GetValue(ShowHamburgerProperty);
        set => SetValue(ShowHamburgerProperty, value);
    }

    public bool IsOverlayRail
    {
        get => GetValue(IsOverlayRailProperty);
        set => SetValue(IsOverlayRailProperty, value);
    }

    public void DisposeAnimator()
    {
        _pillAnimator.Dispose();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _hasInitialPlacement = false;
        EnsureLayoutUpdatedSubscription();
        _lastRailHeight = Bounds.Height;
        Dispatcher.UIThread.Post(() => SnapPillToSelected(animate: false), DispatcherPriority.Loaded);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        StopLayoutUpdatedSubscription();
        _pillAnimator.Cancel();
        Array.Clear(_navButtonCache);
        base.OnDetachedFromVisualTree(e);
    }

    private void EnsureLayoutUpdatedSubscription()
    {
        if (!_isSubscribedLayoutUpdated)
        {
            NavItemsControl.LayoutUpdated += OnNavLayoutUpdated;
            _isSubscribedLayoutUpdated = true;
        }
    }

    private void StopLayoutUpdatedSubscription()
    {
        if (_isSubscribedLayoutUpdated)
        {
            NavItemsControl.LayoutUpdated -= OnNavLayoutUpdated;
            _isSubscribedLayoutUpdated = false;
        }
    }

    private void OnRailSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        // Only vertical height changes affect the pill's Y position; width transitions (48 <-> 240)
        // must NOT cancel or jitter an in-flight vertical selection glide.
        if (Math.Abs(e.NewSize.Height - _lastRailHeight) >= 0.5)
        {
            _lastRailHeight = e.NewSize.Height;
            SnapPillToSelected(animate: false);
        }
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm = null;
        }

        if (DataContext is MainWindowViewModel vm)
        {
            _vm = vm;
            vm.PropertyChanged += OnVmPropertyChanged;
            _hasInitialPlacement = false;
            EnsureLayoutUpdatedSubscription();
            SnapPillToSelected(animate: false);
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.SelectedPage))
        {
            bool shouldAnimate = !IsOverlayRail && _hasInitialPlacement && MotionPolicy.IsEnabled && IsEffectivelyVisible;
            SnapPillToSelected(animate: shouldAnimate);
        }
    }

    private void OnNavLayoutUpdated(object? sender, EventArgs e)
    {
        if (!_hasInitialPlacement && IsEffectivelyVisible)
        {
            SnapPillToSelected(animate: false);
        }
    }

    /// <summary>
    /// Forces the connected selection pill to align immediately with the currently selected
    /// nav button (used after overlay drawer open or responsive layout changes).
    /// </summary>
    public void SyncSelectionIndicatorImmediate()
    {
        SnapPillToSelected(animate: false);
    }

    private void SnapPillToSelected(bool animate)
    {
        if (_vm is null)
        {
            ActiveIndicatorPill.IsVisible = false;
            return;
        }

        Button? targetButton = FindSelectedNavButton(_vm.SelectedPage);
        if (targetButton is null || targetButton.Bounds.Height <= 0.0)
        {
            return;
        }

        Point? topLeft = targetButton.TranslatePoint(
            new Point(0.0, (targetButton.Bounds.Height - ActiveIndicatorPill.Height) * 0.5),
            PillHostCanvas);
        if (topLeft is not Point pt || !double.IsFinite(pt.Y))
        {
            return;
        }

        double targetY = Math.Round(pt.Y);
        bool isSettings = _vm.SelectedPage == NavPage.Settings;

        // If a primary nav item is scrolled outside NavScrollViewer's viewport, clip or hide
        // the pill so it never paints over the Settings footer row.
        if (!isSettings && NavScrollViewer.Bounds.Height > 0.0)
        {
            double scrollBottom = NavScrollViewer.Bounds.Height;
            bool outsideViewport = targetY + ActiveIndicatorPill.Height <= 0.0 || targetY >= scrollBottom;
            if (outsideViewport)
            {
                _pillAnimator.Cancel();
                ActiveIndicatorPill.IsVisible = false;
                _lastPillY = targetY;
                _hasInitialPlacement = true;
                StopLayoutUpdatedSubscription();
                return;
            }
        }

        ActiveIndicatorPill.IsVisible = true;

        if (animate && _lastPillY.HasValue)
        {
            // Start seamlessly from the live visual Y so rapid clicks never teleport back to stale targets.
            double fromY = _pillAnimator.IsRunning ? _pillTranslate.Y : _lastPillY.Value;
            if (Math.Abs(targetY - fromY) >= 1.0)
            {
                // Release region clip during cross-boundary glide, then restore scroll-viewport clip on settle.
                PillHostCanvas.Clip = null;
                _lastPillY = targetY;
                _hasInitialPlacement = true;
                StopLayoutUpdatedSubscription();
                RunConnectedPillAnimation(fromY, targetY, isSettings);
                return;
            }
        }

        _pillAnimator.Cancel();
        _pillTranslate.Y = targetY;
        _pillScale.ScaleY = 1.0;
        _lastPillY = targetY;
        _hasInitialPlacement = true;
        StopLayoutUpdatedSubscription();
        UpdatePillRegionClip(isSettings);
    }

    private void UpdatePillRegionClip(bool isSettings)
    {
        if (isSettings || NavScrollViewer.Bounds.Height <= 0.0)
        {
            PillHostCanvas.Clip = null;
        }
        else
        {
            double width = Math.Max(16.0, PillHostCanvas.Bounds.Width);
            _pillClipGeometry.Rect = new Rect(0, 0, width, NavScrollViewer.Bounds.Height);
            if (!ReferenceEquals(PillHostCanvas.Clip, _pillClipGeometry))
            {
                PillHostCanvas.Clip = _pillClipGeometry;
            }
        }
    }

    private void RunConnectedPillAnimation(double fromY, double toY, bool isSettingsTarget)
    {
        double distance = Math.Abs(toY - fromY);
        double peakStretch = Math.Clamp(1.0 + (distance / 80.0), 1.35, 2.3);

        _pillAnimator.Run(
            ActiveIndicatorPill,
            MotionPolicy.NavPillDuration,
            MotionPolicy.DecelerateEasing,
            eased =>
            {
                _pillTranslate.Y = fromY + ((toY - fromY) * eased);
                // Smooth C1-continuous WinUI 3 stretch-and-settle bell curve peaking mid-flight.
                _pillScale.ScaleY = 1.0 + ((peakStretch - 1.0) * Math.Sin(eased * Math.PI));
            },
            onCompleted: () =>
            {
                _pillTranslate.Y = toY;
                _pillScale.ScaleY = 1.0;
                UpdatePillRegionClip(isSettingsTarget);
            });
    }

    private Button? FindSelectedNavButton(NavPage page)
    {
        if (page == NavPage.Settings)
        {
            return SettingsNavButton;
        }

        int slot = (int)page;
        if ((uint)slot < (uint)_navButtonCache.Length &&
            _navButtonCache[slot] is { } cached &&
            cached.IsAttachedToVisualTree())
        {
            return cached;
        }

        foreach (Button btn in NavItemsControl.GetVisualDescendants().OfType<Button>())
        {
            if (btn.CommandParameter is NavPage p)
            {
                int idx = (int)p;
                if ((uint)idx < (uint)_navButtonCache.Length)
                {
                    _navButtonCache[idx] = btn;
                }

                if (p == page)
                {
                    return btn;
                }
            }
        }

        return null;
    }
}
