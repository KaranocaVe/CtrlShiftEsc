using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CtrlShiftEsc.UI.Helpers;

namespace CtrlShiftEsc.UI.Views.Controls;

/// <summary>
/// Shared dismissible Fluent InfoBar banner used by both the standard data pages and Settings.
/// Animates softly into view via VSync <see cref="FrameAnimator"/> with zero Frame-0 flash.
/// </summary>
public partial class NotificationBanner : UserControl
{
    public static readonly StyledProperty<Thickness> BannerMarginProperty =
        AvaloniaProperty.Register<NotificationBanner, Thickness>(nameof(BannerMargin), new Thickness(12, 10, 12, 0));

    private readonly TranslateTransform _bannerTranslate = new(0.0, 0.0);
    private readonly FrameAnimator _bannerAnimator = new();

    public NotificationBanner()
    {
        InitializeComponent();
        BannerCard.RenderTransform = _bannerTranslate;
    }

    public Thickness BannerMargin
    {
        get => GetValue(BannerMarginProperty);
        set => SetValue(BannerMarginProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty && BannerCard is not null)
        {
            if (change.GetNewValue<bool>() && MotionPolicy.IsEnabled)
            {
                PlayEntrance();
            }
            else
            {
                _bannerAnimator.Cancel();
                _bannerTranslate.Y = 0.0;
                BannerCard.Opacity = 1.0;
            }
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _bannerAnimator.Cancel();
        base.OnDetachedFromVisualTree(e);
    }

    private void PlayEntrance()
    {
        const double startOffsetY = -8.0;

        _bannerAnimator.Run(
            BannerCard,
            MotionPolicy.BannerEntranceDuration,
            MotionPolicy.DecelerateEasing,
            eased =>
            {
                _bannerTranslate.Y = startOffsetY * (1.0 - eased);
                BannerCard.Opacity = eased;
            },
            onCompleted: () =>
            {
                _bannerTranslate.Y = 0.0;
                BannerCard.Opacity = 1.0;
            });
    }
}
