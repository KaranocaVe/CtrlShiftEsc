using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace CtrlShiftEsc.UI.Helpers;

public static class UiConverters
{
    public static readonly IValueConverter IndentToMargin = new FuncValueConverter<int, Thickness>(
        depth => new Thickness(Math.Max(0, depth) * 18.0, 0, 0, 0));

    public static readonly IValueConverter StringNotEmpty = new FuncValueConverter<string?, bool>(
        s => !string.IsNullOrWhiteSpace(s));

    public static readonly IValueConverter BoolToFontWeight = new FuncValueConverter<bool, FontWeight>(
        bold => bold ? FontWeight.SemiBold : FontWeight.Normal);

    public static readonly IValueConverter BoolToOpacity = new FuncValueConverter<bool, double>(
        visible => visible ? 1.0 : 0.0);

    public static readonly IValueConverter ServiceStatusBrush = new FuncValueConverter<string?, IBrush>(status =>
    {
        if (string.IsNullOrWhiteSpace(status))
        {
            return new ImmutableSolidColorBrush(Color.Parse("#FF888888"));
        }

        string lower = status.Trim().ToLowerInvariant();
        if (lower.Contains("running") || lower.Contains("active") || lower.Contains("enabled") || lower.Contains("connected"))
        {
            return new ImmutableSolidColorBrush(Color.Parse("#FF36B34A"));
        }

        if (lower.Contains("failed") || lower.Contains("error") || lower.Contains("critical") || lower.Contains("high"))
        {
            return new ImmutableSolidColorBrush(Color.Parse("#FFE04F44"));
        }

        if (lower.Contains("pending") || lower.Contains("paused") || lower.Contains("suspended") || lower.Contains("medium") || lower.Contains("warn"))
        {
            return new ImmutableSolidColorBrush(Color.Parse("#FFD9961A"));
        }

        return new ImmutableSolidColorBrush(Color.Parse("#FF8A8A8A"));
    });

    public static readonly IValueConverter SeverityAccentBrush = new FuncValueConverter<string?, IBrush>(severity =>
        (severity ?? "info").ToLowerInvariant() switch
        {
            "success" => new ImmutableSolidColorBrush(Color.Parse("#FF107C10")),
            "warning" => new ImmutableSolidColorBrush(Color.Parse("#FF9D5D00")),
            "error" => new ImmutableSolidColorBrush(Color.Parse("#FFC42B1C")),
            _ => new ImmutableSolidColorBrush(Color.Parse("#FF005FB8")),
        });

    public static readonly IValueConverter SeverityBackgroundBrush = new FuncValueConverter<string?, IBrush>(severity =>
        (severity ?? "info").ToLowerInvariant() switch
        {
            "success" => new ImmutableSolidColorBrush(Color.Parse("#22107C10")),
            "warning" => new ImmutableSolidColorBrush(Color.Parse("#22D9961A")),
            "error" => new ImmutableSolidColorBrush(Color.Parse("#26C42B1C")),
            _ => new ImmutableSolidColorBrush(Color.Parse("#1F0078D4")),
        });

    public static StreamGeometry? LookupIcon(string key)
    {
        if (Application.Current is { } app &&
            app.TryFindResource(key, out object? val) &&
            val is StreamGeometry geom)
        {
            return geom;
        }

        return null;
    }
}
