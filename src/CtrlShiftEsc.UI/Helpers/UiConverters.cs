using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace CtrlShiftEsc.UI.Helpers;

public static class UiConverters
{
    public static readonly IValueConverter IndentToMargin = new FuncValueConverter<int, Thickness>(
        depth => new Thickness(Math.Max(0, depth) * 24.0, 0, 0, 0));

    public static readonly IValueConverter StringNotEmpty = new FuncValueConverter<string?, bool>(
        s => !string.IsNullOrWhiteSpace(s));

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
