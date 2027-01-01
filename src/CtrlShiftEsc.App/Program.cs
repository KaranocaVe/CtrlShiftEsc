using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Media;
using CtrlShiftEsc.Managed;
using CtrlShiftEsc.UI;
using CtrlShiftEsc.UI.Services;

namespace CtrlShiftEsc.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var startupSw = Stopwatch.StartNew();
        CtrlShiftEsc.UI.App.StartupStopwatch = startupSw;

        if (args.Any(static a => string.Equals(a, "--version", StringComparison.Ordinal) ||
                                 string.Equals(a, "-v", StringComparison.Ordinal)))
        {
            Console.WriteLine($"CtrlShiftEsc {CtrlShiftEsc.UI.Views.Dialogs.AboutDialog.ResolveDisplayVersion()}");
            return 0;
        }

        AppLaunchOptions options = ParseArgs(args);
        bool isSelfTest = !string.IsNullOrWhiteSpace(options.SelfTestDir);
        bool isAutomation = isSelfTest ||
                            !string.IsNullOrWhiteSpace(options.ScreenshotPath) ||
                            (options.SmokeExitMs is int ms && ms > 0) ||
                            !string.IsNullOrWhiteSpace(options.FixturePath);

        string? tempProfileDir = null;
        string? effectiveProfileDir = !string.IsNullOrWhiteSpace(options.ProfileDir)
            ? options.ProfileDir
            : Environment.GetEnvironmentVariable("CSE_PROFILE_DIR");
        if (string.IsNullOrWhiteSpace(effectiveProfileDir))
        {
            effectiveProfileDir = null;
        }

        if (isSelfTest)
        {
            tempProfileDir = Path.Combine(
                Path.GetTempPath(),
                $"ctrlshiftesc-selftest-{Guid.NewGuid():N}");
            effectiveProfileDir = tempProfileDir;
            options = options with
            {
                InitialPage = options.InitialPage ?? "processes",
                ThemeOverride = options.ThemeOverride ?? "dark",
                LanguageOverride = options.LanguageOverride ?? "en",
                WindowWidth = options.WindowWidth ?? 1180,
                WindowHeight = options.WindowHeight ?? 740,
                TempProfileDir = tempProfileDir,
                ProfileDir = tempProfileDir,
            };
        }
        else if (effectiveProfileDir is not null)
        {
            options = options with
            {
                ProfileDir = effectiveProfileDir,
                SingleInstanceMarkerPath = options.EnforceSingleInstance
                    ? Path.Combine(effectiveProfileDir, "single-instance-activated.txt")
                    : options.SingleInstanceMarkerPath,
            };
        }

        SingleInstanceGuard? singleInstance = null;
        if (!isAutomation || options.EnforceSingleInstance)
        {
            string? scopeId = effectiveProfileDir is not null
                ? SingleInstanceGuard.DeriveScopeId(effectiveProfileDir)
                : null;
            singleInstance = SingleInstanceGuard.TryAcquireOrSignalExisting(scopeId);
            if (singleInstance is null)
            {
                return 0;
            }
        }

        // Pre-warm native Rust collector in parallel with Avalonia/Skia/XAML startup
        // so OS telemetry initialization (~100-300 ms) overlaps completely with UI boot.
        Task<ICoreClient> clientTask = Task.Run<ICoreClient>(() =>
            !string.IsNullOrWhiteSpace(options.FixturePath)
                ? FixtureCoreClient.FromFile(options.FixturePath)
                : new NativeCoreClient());

        CtrlShiftEsc.UI.App.SingleInstanceGuardInstance = singleInstance;
        CtrlShiftEsc.UI.App.BootstrapFactory = _ =>
        {
            var settings = effectiveProfileDir is not null
                ? new SettingsService(Path.Combine(effectiveProfileDir, "config"))
                : new SettingsService();
            if (isSelfTest)
            {
                settings.Current.UpdateSpeed = UpdateSpeedOption.Normal;
                settings.Current.Theme = AppThemeOption.Dark;
                settings.Current.Language = "en";
            }

            var history = effectiveProfileDir is not null
                ? new AppHistoryStore(Path.Combine(effectiveProfileDir, "data", "app_history.db"))
                : new AppHistoryStore();
            ICoreClient client = clientTask.GetAwaiter().GetResult();
            return (client, settings, history, options);
        };

        try
        {
            return BuildAvaloniaApp()
                .StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            singleInstance?.Dispose();
            CtrlShiftEsc.UI.Helpers.ReleaseSelfTestRunner.CleanupTempProfile(tempProfileDir);
        }
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        string defaultFontFamily = OperatingSystem.IsWindows()
            ? "Segoe UI"
            : CtrlShiftEsc.UI.Helpers.BundledFontCollection.FamilyUri("Selawik");

        AppBuilder builder = AppBuilder.Configure<CtrlShiftEsc.UI.App>()
            .UsePlatformDetect()
            .ConfigureFonts(fm => CtrlShiftEsc.UI.Helpers.BundledFontCollection.RegisterWith(fm))
            .With(new FontManagerOptions
            {
                DefaultFamilyName = defaultFontFamily,
            })
            .With(new SkiaOptions
            {
                // 8 MiB GPU resource cache keeps active glyph atlases, visible process icons, and
                // current-page textures resident at 4K/5K HiDPI while pairing with idle GRContext
                // reclamation (GpuResourceReclaimer) to cap unified/VRAM overhead.
                MaxGpuResourceSizeBytes = 8L * 1024L * 1024L,
            });

#if DEBUG
        builder = builder.LogToTrace();
#endif

        if (OperatingSystem.IsMacOS())
        {
            builder = builder
                .With(new MacOSPlatformOptions
                {
                    ShowInDock = true,
                })
                .With(new AvaloniaNativePlatformOptions
                {
                    AppSandboxEnabled = false,
                    RenderingMode =
                    [
                        AvaloniaNativeRenderingMode.Metal,
                        AvaloniaNativeRenderingMode.OpenGl,
                        AvaloniaNativeRenderingMode.Software,
                    ],
                });
        }
        else if (OperatingSystem.IsLinux())
        {
            builder = builder.With(new X11PlatformOptions
            {
                WmClass = "CtrlShiftEsc",
                UseXShmFramebuffer = true,
                RenderingMode =
                [
                    X11RenderingMode.Glx,
                    X11RenderingMode.Egl,
                    X11RenderingMode.Software,
                ],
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
        string? selfTestDir = null;
        string? profileDir = null;
        bool enforceSingleInstance = false;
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
                case "--self-test" when next is not null:
                    selfTestDir = next;
                    i++;
                    break;
                case "--profile-dir" when next is not null:
                    profileDir = next;
                    i++;
                    break;
                case "--enforce-single-instance":
                    enforceSingleInstance = true;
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
            WindowHeight: height,
            SelfTestDir: selfTestDir,
            ProfileDir: profileDir,
            EnforceSingleInstance: enforceSingleInstance);
    }
}
