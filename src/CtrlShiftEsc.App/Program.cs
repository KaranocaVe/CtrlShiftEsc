using System.Globalization;
using Avalonia;
using CtrlShiftEsc.Managed;
using CtrlShiftEsc.UI;
using CtrlShiftEsc.UI.Services;

namespace CtrlShiftEsc.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        AppLaunchOptions options = ParseArgs(args);

        CtrlShiftEsc.UI.App.BootstrapFactory = _ =>
        {
            var settings = new SettingsService();
            var history = new AppHistoryStore();
            ICoreClient client = !string.IsNullOrWhiteSpace(options.FixturePath)
                ? FixtureCoreClient.FromFile(options.FixturePath)
                : new NativeCoreClient();
            return (client, settings, history, options);
        };

        return BuildAvaloniaApp()
            .StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        AppBuilder builder = AppBuilder.Configure<CtrlShiftEsc.UI.App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

        if (OperatingSystem.IsMacOS())
        {
            builder = builder.With(new MacOSPlatformOptions
            {
                ShowInDock = true,
            });
        }

        return builder;
    }

    private static AppLaunchOptions ParseArgs(string[] args)
    {
        string? fixture = null;
        string? page = null;
        string? perfTile = null;
        string? theme = null;
        string? lang = null;
        string? screenshot = null;
        int? smokeExitMs = null;
        double? width = null;
        double? height = null;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            string? next = i + 1 < args.Length ? args[i + 1] : null;

            switch (arg)
            {
                case "--fixture" when next is not null:
                    fixture = next;
                    i++;
                    break;
                case "--page" when next is not null:
                    page = next;
                    i++;
                    break;
                case "--perf-tile" when next is not null:
                    perfTile = next;
                    i++;
                    break;
                case "--theme" when next is not null:
                    theme = next;
                    i++;
                    break;
                case "--lang" when next is not null:
                    lang = next;
                    i++;
                    break;
                case "--screenshot" when next is not null:
                    screenshot = next;
                    i++;
                    break;
                case "--smoke-exit-ms" when next is not null && int.TryParse(next, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ms):
                    smokeExitMs = ms;
                    i++;
                    break;
                case "--width" when next is not null && double.TryParse(next, NumberStyles.Float, CultureInfo.InvariantCulture, out double w):
                    width = w;
                    i++;
                    break;
                case "--height" when next is not null && double.TryParse(next, NumberStyles.Float, CultureInfo.InvariantCulture, out double h):
                    height = h;
                    i++;
                    break;
            }
        }

        return new AppLaunchOptions(
            FixturePath: fixture,
            InitialPage: page,
            InitialPerfTile: perfTile,
            ThemeOverride: theme,
            LanguageOverride: lang,
            ScreenshotPath: screenshot,
            SmokeExitMs: smokeExitMs,
            WindowWidth: width,
            WindowHeight: height);
    }
}
