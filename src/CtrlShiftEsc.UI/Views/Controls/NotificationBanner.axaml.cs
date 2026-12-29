using Avalonia;
using Avalonia.Controls;

namespace CtrlShiftEsc.UI.Views.Controls;

/// <summary>
/// Shared dismissible Fluent InfoBar banner used by both the standard data pages and Settings.
/// </summary>
public partial class NotificationBanner : UserControl
{
    public static readonly StyledProperty<Thickness> BannerMarginProperty =
        AvaloniaProperty.Register<NotificationBanner, Thickness>(nameof(BannerMargin), new Thickness(12, 10, 12, 0));

    public static readonly StyledProperty<string?> BannerSeverityProperty =
        AvaloniaProperty.Register<NotificationBanner, string?>(nameof(BannerSeverity), "info");

    public NotificationBanner()
    {
        InitializeComponent();
        ApplySeverityClasses(BannerSeverity);
    }

    public Thickness BannerMargin
    {
        get => GetValue(BannerMarginProperty);
        set => SetValue(BannerMarginProperty, value);
    }

    public string? BannerSeverity
    {
        get => GetValue(BannerSeverityProperty);
        set => SetValue(BannerSeverityProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BannerSeverityProperty && BannerCard is not null)
        {
            ApplySeverityClasses(change.GetNewValue<string?>());
        }
    }

    private void ApplySeverityClasses(string? severity)
    {
        string normalized = severity?.ToLowerInvariant() ?? "info";
        BannerCard.Classes.Set("severity-success", normalized == "success");
        BannerCard.Classes.Set("severity-warning", normalized == "warning");
        BannerCard.Classes.Set("severity-error", normalized == "error");
    }
}
