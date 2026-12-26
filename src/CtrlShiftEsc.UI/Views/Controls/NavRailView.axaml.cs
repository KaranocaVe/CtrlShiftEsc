using System.ComponentModel;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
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

    private readonly ScaleTransform _pillScale = new(1.0, 1.0);
    private readonly TranslateTransform _pillTranslate = new(0.0, 0.0);

    private MainWindowViewModel? _vm;
    private CancellationTokenSource? _pillAnimCts;
    private double? _lastPillY;
    private bool _hasInitialPlacement;

    public NavRailView()
    {
        InitializeComponent();
        ActiveIndicatorPill.RenderTransform = new TransformGroup
        {
            Children = { _pillScale, _pillTranslate },
        };

        DataContextChanged += OnDataContextChanged;
        SizeChanged += (_, _) => SnapPillToSelected(animate: false);
        NavScrollViewer.ScrollChanged += (_, _) => SnapPillToSelected(animate: false);
        NavItemsControl.LayoutUpdated += OnNavLayoutUpdated;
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

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _hasInitialPlacement = false;
        Dispatcher.UIThread.Post(() => SnapPillToSelected(animate: false), DispatcherPriority.Loaded);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CancelPillAnimation();
        base.OnDetachedFromVisualTree(e);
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
            SnapPillToSelected(animate: false);
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.SelectedPage))
        {
            bool shouldAnimate = _hasInitialPlacement && MotionPolicy.IsEnabled && IsEffectivelyVisible;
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
        ActiveIndicatorPill.IsVisible = true;

        if (animate && _lastPillY is double fromY && Math.Abs(targetY - fromY) >= 1.0)
        {
            _lastPillY = targetY;
            _hasInitialPlacement = true;
            _ = RunConnectedPillAnimationAsync(fromY, targetY);
            return;
        }

        CancelPillAnimation();
        _pillTranslate.Y = targetY;
        _pillScale.ScaleY = 1.0;
        _lastPillY = targetY;
        _hasInitialPlacement = true;
    }

    private async Task RunConnectedPillAnimationAsync(double fromY, double toY)
    {
        CancelPillAnimation();
        var cts = new CancellationTokenSource();
        _pillAnimCts = cts;

        // Pre-commit local end values so FillMode.None leaves the pill exactly at (toY, 1.0)
        // without retaining an Animation-priority lock that could block later resizes or scrolls.
        _pillTranslate.Y = toY;
        _pillScale.ScaleY = 1.0;

        double distance = Math.Abs(toY - fromY);
        double stretchY = Math.Clamp(1.0 + (distance / 80.0), 1.35, 2.4);
        double midY = fromY + ((toY - fromY) * 0.45);

        var animation = new Animation
        {
            Duration = MotionPolicy.NavPillDuration,
            Easing = MotionPolicy.DecelerateEasing,
            FillMode = FillMode.None,
            Children =
            {
                new KeyFrame
                {
                    Cue = new Cue(0.0),
                    Setters =
                    {
                        new Setter(TranslateTransform.YProperty, fromY),
                        new Setter(ScaleTransform.ScaleYProperty, 1.0),
                    },
                },
                new KeyFrame
                {
                    Cue = new Cue(0.35),
                    Setters =
                    {
                        new Setter(TranslateTransform.YProperty, midY),
                        new Setter(ScaleTransform.ScaleYProperty, stretchY),
                    },
                },
                new KeyFrame
                {
                    Cue = new Cue(1.0),
                    Setters =
                    {
                        new Setter(TranslateTransform.YProperty, toY),
                        new Setter(ScaleTransform.ScaleYProperty, 1.0),
                    },
                },
            },
        };

        try
        {
            await animation.RunAsync(ActiveIndicatorPill, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer navigation
        }
    }

    private void CancelPillAnimation()
    {
        if (_pillAnimCts is not null)
        {
            _pillAnimCts.Cancel();
            _pillAnimCts.Dispose();
            _pillAnimCts = null;
        }
    }

    private Button? FindSelectedNavButton(NavPage page)
    {
        if (page == NavPage.Settings)
        {
            return SettingsNavButton;
        }

        foreach (Button btn in NavItemsControl.GetVisualDescendants().OfType<Button>())
        {
            if (btn.CommandParameter is NavPage p && p == page)
            {
                return btn;
            }
        }

        return null;
    }
}
