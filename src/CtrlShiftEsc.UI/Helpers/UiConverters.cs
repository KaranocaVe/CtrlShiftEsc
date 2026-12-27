using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace CtrlShiftEsc.UI.Helpers;

public static class UiConverters
{
    private static readonly IBrush SuccessAccentBrush = new ImmutableSolidColorBrush(Color.Parse("#FF107C10"));
    private static readonly IBrush WarningAccentBrush = new ImmutableSolidColorBrush(Color.Parse("#FF9D5D00"));
    private static readonly IBrush ErrorAccentBrush = new ImmutableSolidColorBrush(Color.Parse("#FFC42B1C"));
    private static readonly IBrush InfoAccentBrush = new ImmutableSolidColorBrush(Color.Parse("#FF005FB8"));

    private static readonly IBrush SuccessBackgroundBrush = new ImmutableSolidColorBrush(Color.Parse("#22107C10"));
    private static readonly IBrush WarningBackgroundBrush = new ImmutableSolidColorBrush(Color.Parse("#22D9961A"));
    private static readonly IBrush ErrorBackgroundBrush = new ImmutableSolidColorBrush(Color.Parse("#26C42B1C"));
    private static readonly IBrush InfoBackgroundBrush = new ImmutableSolidColorBrush(Color.Parse("#1F0078D4"));

    public static readonly IValueConverter IndentToMargin = new FuncValueConverter<int, Thickness>(
        depth => new Thickness(Math.Max(0, depth) * 24.0, 0, 0, 0));

    public static readonly IValueConverter StringNotEmpty = new FuncValueConverter<string?, bool>(
        s => !string.IsNullOrWhiteSpace(s));

    public static readonly IValueConverter SeverityAccentBrush = new FuncValueConverter<string?, IBrush>(severity =>
    {
        string key = severity?.ToLowerInvariant() switch
        {
            "success" => "CseSuccessBrush",
            "warning" => "CseCautionBrush",
            "error" => "CseCriticalBrush",
            _ => "CseAccentBrush",
        };
        if (Application.Current is { } app &&
            app.TryGetResource(key, app.ActualThemeVariant, out object? val) &&
            val is IBrush brush)
        {
            return brush;
        }

        return severity?.ToLowerInvariant() switch
        {
            "success" => SuccessAccentBrush,
            "warning" => WarningAccentBrush,
            "error" => ErrorAccentBrush,
            _ => InfoAccentBrush,
        };
    });

    public static readonly IValueConverter SeverityBackgroundBrush = new FuncValueConverter<string?, IBrush>(severity =>
    {
        string key = severity?.ToLowerInvariant() switch
        {
            "success" => "CseBannerSuccessBgBrush",
            "warning" => "CseBannerWarningBgBrush",
            "error" => "CseBannerErrorBgBrush",
            _ => "CseBannerInfoBgBrush",
        };
        if (Application.Current is { } app &&
            app.TryGetResource(key, app.ActualThemeVariant, out object? val) &&
            val is IBrush brush)
        {
            return brush;
        }

        return severity?.ToLowerInvariant() switch
        {
            "success" => SuccessBackgroundBrush,
            "warning" => WarningBackgroundBrush,
            "error" => ErrorBackgroundBrush,
            _ => InfoBackgroundBrush,
        };
    });

    public static readonly IValueConverter SeverityIconGeometry = new FuncValueConverter<string?, StreamGeometry?>(severity =>
        LookupIcon(severity?.ToLowerInvariant() switch
        {
            "success" => "Icon.Checkmark.Filled",
            "warning" => "Icon.Warning.Filled",
            "error" => "Icon.Dismiss.Filled",
            _ => "Icon.Info.Filled",
        }));

    public static StreamGeometry? LookupIcon(string key)
    {
        if (Application.Current is { } app &&
            app.TryGetResource(key, app.ActualThemeVariant, out object? val) &&
            val is StreamGeometry geom)
        {
            return geom;
        }

        return null;
    }
}
