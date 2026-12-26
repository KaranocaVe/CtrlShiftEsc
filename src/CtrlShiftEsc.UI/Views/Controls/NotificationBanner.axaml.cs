using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using CtrlShiftEsc.UI.Helpers;

namespace CtrlShiftEsc.UI.Views.Controls;

/// <summary>
/// Shared dismissible Fluent InfoBar banner used by both the standard data pages and Settings.
/// Animates softly into view when <see cref="MotionPolicy.IsEnabled"/> is true.
/// </summary>
public partial class NotificationBanner : UserControl
{
    public static readonly StyledProperty<Thickness> BannerMarginProperty =
        AvaloniaProperty.Register<NotificationBanner, Thickness>(nameof(BannerMargin), new Thickness(12, 10, 12, 0));

    private readonly TranslateTransform _bannerTranslate = new(0.0, 0.0);
    private CancellationTokenSource? _animCts;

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
                _ = PlayEntranceAsync();
            }
            else
            {
                CancelAnimation();
                _bannerTranslate.Y = 0.0;
                BannerCard.Opacity = 1.0;
            }
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CancelAnimation();
        base.OnDetachedFromVisualTree(e);
    }

    private async Task PlayEntranceAsync()
    {
        CancelAnimation();
        var cts = new CancellationTokenSource();
        _animCts = cts;

        _bannerTranslate.Y = 0.0;
        BannerCard.Opacity = 1.0;

        var anim = new Animation
        {
            Duration = MotionPolicy.BannerEntranceDuration,
            Easing = MotionPolicy.DecelerateEasing,
            FillMode = FillMode.None,
            Children =
            {
                new KeyFrame
                {
                    Cue = new Cue(0.0),
                    Setters =
                    {
                        new Setter(TranslateTransform.YProperty, -8.0),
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
            await anim.RunAsync(BannerCard, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Superseded
        }
    }

    private void CancelAnimation()
    {
        if (_animCts is not null)
        {
            _animCts.Cancel();
            _animCts.Dispose();
            _animCts = null;
        }
    }
}
