using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using CtrlShiftEsc.Managed;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;
using CtrlShiftEsc.UI.Services;
using CtrlShiftEsc.UI.ViewModels;
using CtrlShiftEsc.UI.Views;
using CtrlShiftEsc.UI.Views.Dialogs;
using SkiaSharp;

namespace CtrlShiftEsc.UI;

public sealed record AppLaunchOptions(
    string? FixturePath = null,
    string? InitialPage = null,
    string? InitialPerfTile = null,
    string? ThemeOverride = null,
    string? LanguageOverride = null,
    string? ScreenshotPath = null,
    int? SmokeExitMs = null,
    double? WindowWidth = null,
    double? WindowHeight = null,
    string? SelfTestDir = null,
    string? TempProfileDir = null,
    string? ProfileDir = null,
    bool EnforceSingleInstance = false,
    string? SingleInstanceMarkerPath = null);

public partial class App : Application
{
    private ICoreClient? _coreClient;
    private SettingsService? _settings;
    private AppHistoryStore? _appHistory;
    private AppLaunchOptions _launchOptions = new();
    private TrayIcon? _trayIcon;
    private NativeMenuItem? _trayRestoreItem;
    private NativeMenuItem? _trayAlwaysOnTopItem;
    private NativeMenuItem? _trayExitItem;
    private NativeMenuItem? _appAboutItem;
    private NativeMenuItem? _appSettingsItem;
    private NativeMenuItem? _dockShowItem;
    private NativeMenuItem? _dockRunTaskItem;
    private NativeMenuItem? _dockAlwaysOnTopItem;
    private NativeMenuItem? _fileMenuRoot;
    private NativeMenuItem? _fileRunTaskItem;
    private NativeMenuItem? _fileCloseWindowItem;
    private NativeMenuItem? _viewMenuRoot;
    private NativeMenuItem? _viewRefreshItem;
    private NativeMenuItem? _viewUpdateSpeedRoot;
    private NativeMenuItem? _viewSpeedHighItem;
    private NativeMenuItem? _viewSpeedNormalItem;
    private NativeMenuItem? _viewSpeedLowItem;
    private NativeMenuItem? _viewSpeedPausedItem;
    private NativeMenuItem[]? _viewPageItems;
    private NativeMenuItem? _viewAlwaysOnTopItem;
    private NativeMenuItem? _windowMenuRoot;
    private NativeMenuItem? _windowMinimizeItem;
    private NativeMenuItem? _windowZoomItem;
    private NativeMenuItem? _helpMenuRoot;
    private NativeMenuItem? _helpGitHubItem;
    private NativeMenuItem? _helpAboutItem;
    private WindowIcon? _cachedAppWindowIcon;
    private WindowIcon? _cachedMacTemplateTrayIcon;
    private List<RenderTargetBitmap>? _rasterizedStockIcons;
    private AboutDialog? _openAboutDialog;
    private IActivatableLifetime? _activatableLifetime;
    private bool _ownsClient;
    private bool _disposedServices;

    public static SingleInstanceGuard? SingleInstanceGuardInstance { get; set; }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TopLevel, object> ScalingHookedTopLevels = new();

    private static void UpdateTopLevelHairlineThickness(TopLevel topLevel)
    {
        double scale = Math.Max(1.0, topLevel.RenderScaling);
        double px = 1.0 / scale;
        topLevel.Resources["CseHairlineThickness"] = new Thickness(px);
        topLevel.Resources["CseHairlineRightThickness"] = new Thickness(0, 0, px, 0);
        topLevel.Resources["CseHairlineBottomThickness"] = new Thickness(0, 0, 0, px);
        topLevel.Resources["CseHairlineHeight"] = px;
        // Native Win32 Details/Services small icon is 16 physical px (16 DIP @ 100%, 8 DIP @ 200%);
        // macOS/Linux use crisp 12 DIP small icons.
        topLevel.Resources["CseSmallIconSize"] = OperatingSystem.IsWindows() ? (16.0 / scale) : 12.0;
    }

    static App()
    {
        // Match WinUI 3 / Windows 11 25H2 tooltip hover cadence (~1s instead of Avalonia's 400ms)
        // only on controls that actually receive a ToolTip.Tip (zero :is(Control) style overhead).
        ToolTip.TipProperty.Changed.AddClassHandler<Control>(
            static (control, e) =>
            {
                if (e.NewValue is not null && !control.IsSet(ToolTip.ShowDelayProperty))
                {
                    ToolTip.SetShowDelay(control, 1000);
                }
            });

        // Prevent empty/whitespace string bindings (e.g. blank Group/Description/Subtitle) from
        // opening an empty bordered tooltip pill anywhere in the app.
        ToolTip.ToolTipOpeningEvent.AddClassHandler<Control>(
            static (control, e) =>
            {
                object? tip = ToolTip.GetTip(control);
                if (tip is null ||
                    (tip is string s && string.IsNullOrWhiteSpace(s)) ||
                    (tip is TextBlock tb && string.IsNullOrWhiteSpace(tb.Text)))
                {
                    e.Cancel = true;
                }
            });

        // Enforce grayscale antialiasing and exact 1-physical-pixel hairlines on EVERY TopLevel
        // (Windows, Dialogs, and PopupRoot windows hosting ToolTips, ContextMenus, MenuFlyouts, and ComboBox popups).
        Control.LoadedEvent.AddClassHandler<TopLevel>(
            static (topLevel, _) =>
            {
                topLevel.UseLayoutRounding = true;
                TextOptions.SetTextRenderingMode(topLevel, TextRenderingMode.Antialias);
                UpdateTopLevelHairlineThickness(topLevel);
                if (!ScalingHookedTopLevels.TryGetValue(topLevel, out object? _))
                {
                    ScalingHookedTopLevels.Add(topLevel, new object());
                    topLevel.ScalingChanged += (_, _) => UpdateTopLevelHairlineThickness(topLevel);
                    if (!topLevel.IsSet(TemplatedControl.FontFamilyProperty))
                    {
                        topLevel.Bind(
                            TemplatedControl.FontFamilyProperty,
                            topLevel.GetResourceObservable("CseUiFontFamily"));
                    }
                }

                WindowPlatformHelper.ApplyWindowsPopupRoundedCorners(topLevel);
            },
            Avalonia.Interactivity.RoutingStrategies.Direct,
            handledEventsToo: true);

        // Route MenuFlyout popups through Avalonia's window OverlayLayer so they render
        // crisp WinUI 3 downward-biased ThemeShadow without heavy DWM top-level window shadows.
        // Disable SlideX so right-aligned shadow bleed padding does not shove the flyout card left.
        Popup.ChildProperty.Changed.AddClassHandler<Popup>(
            static (popup, e) =>
            {
                if (e.NewValue is MenuFlyoutPresenter)
                {
                    popup.ShouldUseOverlayLayer = true;
                    popup.PlacementConstraintAdjustment =
                        Avalonia.Controls.Primitives.PopupPositioning.PopupPositionerConstraintAdjustment.FlipY |
                        Avalonia.Controls.Primitives.PopupPositioning.PopupPositionerConstraintAdjustment.SlideY;
                }
            });

        // Prevent closed focused ComboBoxes from hijacking mouse-wheel / trackpad page scrolling
        // and silently cycling settings (e.g. scrolling down SettingsView flipping UpdateSpeed to Paused).
        // Matches native WinUI 3 behavior where scrolling over a closed ComboBox scrolls its parent ScrollViewer.
        InputElement.PointerWheelChangedEvent.AddClassHandler<ComboBox>(
            static (comboBox, _) =>
            {
                if (!comboBox.IsDropDownOpen && comboBox.IsFocused)
                {
                    TopLevel.GetTopLevel(comboBox)?.FocusManager?.Focus(null);
                }
            },
            Avalonia.Interactivity.RoutingStrategies.Tunnel);

        // Toggle .flyout-open on CommandBar overflow "..." buttons while their MenuFlyout is open,
        // matching Windows 11's #F6F6F6 active highlight pill behind "...".
        Button.FlyoutProperty.Changed.AddClassHandler<Button>(
            static (btn, e) =>
            {
                if (e.OldValue is FlyoutBase oldFlyout)
                {
                    oldFlyout.Opened -= OnButtonFlyoutOpened;
                    oldFlyout.Closed -= OnButtonFlyoutClosed;
                }

                if (e.NewValue is FlyoutBase newFlyout && btn.Classes.Contains("command-more-btn"))
                {
                    newFlyout.Opened += OnButtonFlyoutOpened;
                    newFlyout.Closed += OnButtonFlyoutClosed;
                }
            });
    }

    private static void OnButtonFlyoutOpened(object? sender, EventArgs e)
    {
        if (sender is FlyoutBase { Target: Control target })
        {
            target.Classes.Add("flyout-open");
        }
    }

    private static void OnButtonFlyoutClosed(object? sender, EventArgs e)
    {
        if (sender is FlyoutBase { Target: Control target })
        {
            target.Classes.Remove("flyout-open");
        }
    }

    public static Func<App, (ICoreClient Client, SettingsService Settings, AppHistoryStore History, AppLaunchOptions Options)>? BootstrapFactory { get; set; }

    public MainWindow? MainWindowInstance { get; private set; }
    public MainWindowViewModel? MainViewModel { get; private set; }
    public bool HasTrayIcon => _trayIcon is not null;
    public static System.Diagnostics.Stopwatch StartupStopwatch { get; set; } = System.Diagnostics.Stopwatch.StartNew();

    public bool IsAutomationRun =>
        !string.IsNullOrWhiteSpace(_launchOptions.ScreenshotPath) ||
        !string.IsNullOrWhiteSpace(_launchOptions.SelfTestDir) ||
        (_launchOptions.SmokeExitMs is int ms && ms > 0);

    public override void Initialize()
    {
        BundledFontCollection.EnsureRegistered();
        try
        {
            // Cap Skia's CPU-side decoded image/resource cache at 8 MiB (default 32 MiB) so
            // multi-page browsing does not accumulate unbounded native malloc allocations.
            _ = SKGraphics.SetResourceCacheTotalByteLimit(8L * 1024L * 1024L);
        }
        catch (Exception)
        {
            // Ignore in headless/test environments without native Skia libraries.
        }

        AvaloniaXamlLoader.Load(this);

        // Promote locale-matched unified UI font stacks across Windows, macOS, and Linux so CJK
        // locales (zh-CN/zh-TW/ja-JP/ko-KR) render mixed CJK + Latin + digits from one optically
        // harmonized typeface (matching native Win11 Taskmgr.exe's Microsoft YaHei UI / JhengHei /
        // Yu Gothic / Malgun Gothic), while Western locales use Segoe UI (Windows) or bundled
        // Selawik with native Latin/Cyrillic fallback (macOS/Linux).
        if (OperatingSystem.IsWindows())
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            {
                // Disable Win32 CS_DROPSHADOW so Avalonia never spawns square SysShadow HWNDs
                // before DWM rounded corners & shadows take effect on PopupRoot windows.
                Resources["CsePopupShadowHint"] = false;
            }

            Resources["CseSmallIconSize"] = 8.0;
        }

        // Selawik bundles 300/400/600/700 (no 500 master), so SemiBold (600) keeps weights consistent across OSes.
        Resources["CseSectionFontWeight"] = FontWeight.SemiBold;
        ApplyCultureFonts(LocalizationService.Instance.ResolvedLanguageCode);
        LocalizationService.Instance.LanguageChanged += (_, _) =>
            ApplyCultureFonts(LocalizationService.Instance.ResolvedLanguageCode);

        // Attach the Application NativeMenu inside Initialize() BEFORE Avalonia.Native invokes
        // SetupApplicationMenuExporter(), ensuring our localized About & Settings items cleanly
        // replace Avalonia's built-in "About Avalonia" macOS application menu.
        InitializeApplicationMenu();
    }

    private void InitializeApplicationMenu()
    {
        if (NativeMenu.GetMenu(this) is not null)
        {
            return;
        }

        var loc = LocalizationService.Instance;
        var appAboutItem = new NativeMenuItem(loc.GetString("Str.Menu.About", "About Task Manager"));
        appAboutItem.Click += (_, _) => ShowAboutDialog();

        var appSettingsItem = new NativeMenuItem(loc.GetString("Str.Nav.Settings", "Settings"))
        {
            Gesture = OperatingSystem.IsMacOS()
                ? new KeyGesture(Key.OemComma, KeyModifiers.Meta)
                : new KeyGesture(Key.OemComma, KeyModifiers.Control),
        };
        appSettingsItem.Click += (_, _) =>
        {
            if (MainWindowInstance is { } win)
            {
                RestoreFromTray(win);
            }

            MainViewModel?.NavigateToPage(NavPage.Settings);
        };

        var appMenu = new NativeMenu();
        appMenu.Items.Add(appAboutItem);
        appMenu.Items.Add(new NativeMenuItemSeparator());
        appMenu.Items.Add(appSettingsItem);
        NativeMenu.SetMenu(this, appMenu);
        _appAboutItem = appAboutItem;
        _appSettingsItem = appSettingsItem;
    }

    private static readonly string BundledSelawikUri = BundledFontCollection.FamilyUri("Selawik");
    private static readonly string BundledCjkScUri = BundledFontCollection.FamilyUri("CseUiSC");
    private static readonly string BundledCjkTcUri = BundledFontCollection.FamilyUri("CseUiTC");
    private static readonly string BundledCjkJpUri = BundledFontCollection.FamilyUri("CseUiJP");
    private static readonly string BundledCjkKrUri = BundledFontCollection.FamilyUri("CseUiKR");

    private static readonly Lazy<HashSet<string>> InstalledFontFamilies = new(LoadInstalledFontFamilies);

    private string? _appliedFontKey;

    private static HashSet<string> LoadInstalledFontFamilies()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (string family in SKFontManager.Default.FontFamilies)
            {
                if (!string.IsNullOrWhiteSpace(family))
                {
                    set.Add(family);
                }
            }
        }
        catch (Exception)
        {
            // Ignore in restricted environments without native font enumeration.
        }

        return set;
    }

    internal static string ResolvePlatformFontFamily(string? langCode) =>
        ResolvePlatformFontStacks(langCode).Ui;

    internal static (string Ui, string Display, string Small, string Mono) ResolvePlatformFontStacks(
        string? langCode,
        IReadOnlySet<string>? installedFamilies = null,
        bool? isWindowsOverride = null)
    {
        bool isWindows = isWindowsOverride ?? OperatingSystem.IsWindows();
        bool forceBundled = installedFamilies is null &&
            string.Equals(Environment.GetEnvironmentVariable("CSE_FORCE_BUNDLED_FONTS"), "1", StringComparison.Ordinal);
        IReadOnlySet<string> installed = installedFamilies ?? InstalledFontFamilies.Value;
        bool hasCatalog = installed.Count > 0;

        static void AppendPresent(List<string> target, IReadOnlySet<string> catalog, bool useCatalog, params string[] candidates)
        {
            for (int i = 0; i < candidates.Length; i++)
            {
                string candidate = candidates[i];
                if (!useCatalog || catalog.Contains(candidate))
                {
                    if (!target.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                    {
                        target.Add(candidate);
                    }
                }
            }
        }

        static void AppendUnique(List<string> target, string entry)
        {
            if (!target.Contains(entry, StringComparer.OrdinalIgnoreCase))
            {
                target.Add(entry);
            }
        }

        string BuildWesternStack(string variableOpticalName)
        {
            var chain = new List<string>(16);

            if (isWindows && !forceBundled)
            {
                // On standard Windows, use native Explorer / WinUI 3 system fonts exclusively so
                // bundled Brotli packs are never decompressed even on unmapped-glyph fallback scans;
                // only append bundled Selawik / CseUiSC on stripped Windows installs lacking OS fonts.
                AppendPresent(chain, installed, hasCatalog, variableOpticalName, "Segoe UI Variable", "Segoe UI");
                bool hasWinLatin = chain.Count > 0;
                int beforeCjk = chain.Count;
                AppendPresent(
                    chain,
                    installed,
                    hasCatalog,
                    "Microsoft YaHei UI",
                    "Microsoft YaHei",
                    "Microsoft JhengHei UI",
                    "Microsoft JhengHei",
                    "Yu Gothic UI",
                    "Yu Gothic",
                    "Malgun Gothic");
                bool hasWinCjk = chain.Count > beforeCjk;
                if (!hasWinLatin)
                {
                    AppendUnique(chain, BundledSelawikUri);
                }

                if (!hasWinCjk)
                {
                    AppendUnique(chain, BundledCjkScUri);
                }

                return string.Join(", ", chain);
            }

            // 1. Authentic Windows 11 Segoe UI Variable (exact optical size) / Segoe UI when installed
            //    (compact ~1 MB Latin TTFs; no multi-ten-MB CJK TTC LOH pinning).
            if (!forceBundled)
            {
                AppendPresent(chain, installed, hasCatalog, variableOpticalName, "Segoe UI Variable", "Segoe UI");
            }

            // 2. Built-in Brotli-compressed Microsoft Selawik (OFL-1.1 Segoe UI metric twin).
            AppendUnique(chain, BundledSelawikUri);

            // 3. Built-in CseUiSC (OpenType CFF .otf — zero `glyf` table, so Avalonia 12's GlyfTable
            //    and HarfBuzz never pin 20-60 MB of system TrueType .ttc glyf bytes on the LOH!) BEFORE
            //    any systemfont: entry (Avalonia's SystemFontCollection runs platform fallback on the
            //    first systemfont: entry, which would otherwise shadow later fonts:CtrlShiftEsc entries).
            //    CseUiSC only loads lazily if a character is absent from Selawik (e.g. language dropdown
            //    or CJK process names) and omits Cyrillic/Greek so those still reach SF Pro / Noto Sans.
            AppendUnique(chain, BundledCjkScUri);

            // 4. Native Latin-Extended/Cyrillic/Greek/Vietnamese/symbol fallback, then OS CJK rare-glyph
            //    safety net. Intentionally omit Windows TrueType CJK .ttc families (Microsoft YaHei /
            //    Yu Gothic / Malgun Gothic) on macOS/Linux so Avalonia 12's fallback probe loop never
            //    loads and permanently LOH-pins 15-20 MB TrueType `glyf` tables.
            if (OperatingSystem.IsMacOS())
            {
                AppendPresent(chain, installed, hasCatalog, "SF Pro Text", "Helvetica Neue");
                AppendPresent(chain, installed, hasCatalog, "Noto Sans CJK SC", "PingFang SC", "PingFang TC", "Hiragino Sans", "Apple SD Gothic Neo");
            }
            else if (!isWindows)
            {
                AppendPresent(chain, installed, hasCatalog, "Noto Sans", "DejaVu Sans");
                AppendPresent(chain, installed, hasCatalog, "Noto Sans CJK SC", "Noto Sans CJK TC", "Noto Sans CJK JP", "Noto Sans CJK KR");
            }

            return string.Join(", ", chain);
        }

        string BuildCjkStack(
            string[] winAuthentic,
            string bundledRegionUri,
            string[] rareGlyphPlatformFallbacks,
            string[] otherWinCjk,
            string[] otherPlatformCjk)
        {
            var chain = new List<string>(16);

            if (isWindows && !forceBundled)
            {
                // On Windows, prefer native Explorer / WinUI 3 system fonts across the full chain
                // (locale CJK -> Segoe UI Variable / Segoe UI -> other installed Windows CJK) and
                // omit bundled entries whenever authentic Windows fonts are installed so zero
                // bundled packs ever decompress on standard Windows. If this Windows install lacks
                // the active locale's optional language font pack (e.g. English Windows switched to
                // ja-JP/ko-KR), promote ONLY the matching embedded regional pack before other-region
                // CJK fonts so glyphs render in the right regional forms instead of tofu.
                AppendPresent(chain, installed, hasCatalog, winAuthentic);
                bool hasAuthenticWinCjk = chain.Count > 0;
                if (!hasAuthenticWinCjk)
                {
                    AppendUnique(chain, bundledRegionUri);
                }

                int beforeLatin = chain.Count;
                AppendPresent(chain, installed, hasCatalog, "Segoe UI Variable Text", "Segoe UI Variable", "Segoe UI");
                bool hasWinLatin = chain.Count > beforeLatin;
                AppendPresent(chain, installed, hasCatalog, otherWinCjk);
                if (!hasWinLatin)
                {
                    AppendUnique(chain, BundledSelawikUri);
                }

                return string.Join(", ", chain);
            }

            // 1. On macOS/Linux, always prioritize our compact Brotli-compressed OpenType CFF (.otf)
            //    regional CJK font (YaHei-harmonized metrics, 100% UI glyph coverage, NO `glyf` table)
            //    AHEAD of system fonts. Avalonia 12's GlyfTable + HarfBuzzTypeface permanently pin raw
            //    TrueType `glyf` tables on the LOH (15-60 MB per font weight) even when merely probing
            //    a fallback entry, whereas CFF .otf faces have zero `glyf` LOH footprint.
            AppendUnique(chain, bundledRegionUri);
            // 2. Compact bundled Selawik (55 KiB) catches Latin-Extended symbols (e.g. ™ in vendor
            //    names), followed by compact OS Latin/symbol fonts (SF Pro Text / Noto Sans) to catch
            //    rare Unicode punctuation/spaces/Cyrillic/Greek BEFORE any CJK .ttc is ever probed.
            AppendUnique(chain, BundledSelawikUri);
            if (OperatingSystem.IsMacOS())
            {
                AppendPresent(chain, installed, hasCatalog, "SF Pro Text", "Helvetica Neue");
            }
            else if (!isWindows)
            {
                AppendPresent(chain, installed, hasCatalog, "Noto Sans", "DejaVu Sans");
            }

            // 3. Rare-glyph CJK safety net (CFF Noto Sans CJK / Source Han Sans first, then OS CJK).
            //    Intentionally omit Windows TrueType CJK .ttc families (msyh.ttc / YuGoth*.ttc /
            //    malgun.ttf) on macOS/Linux so fallback probes never LOH-pin them.
            AppendPresent(chain, installed, hasCatalog, rareGlyphPlatformFallbacks);
            AppendPresent(chain, installed, hasCatalog, otherPlatformCjk);

            return string.Join(", ", chain);
        }

        string ui;
        string display;
        string small;

        switch (langCode)
        {
            case "zh-CN":
                ui = BuildCjkStack(
                    ["Microsoft YaHei UI", "Microsoft YaHei"],
                    BundledCjkScUri,
                    ["Noto Sans CJK SC", "Source Han Sans CN", "PingFang SC", "WenQuanYi Micro Hei"],
                    ["Microsoft JhengHei UI", "Microsoft JhengHei", "Yu Gothic UI", "Malgun Gothic"],
                    ["PingFang TC", "Hiragino Sans", "Apple SD Gothic Neo", "Noto Sans CJK TC", "Noto Sans CJK JP", "Noto Sans CJK KR"]);
                display = ui;
                small = ui;
                break;

            case "zh-TW":
                ui = BuildCjkStack(
                    ["Microsoft JhengHei UI", "Microsoft JhengHei"],
                    BundledCjkTcUri,
                    ["Noto Sans CJK TC", "Source Han Sans TC", "PingFang TC"],
                    ["Microsoft YaHei UI", "Microsoft YaHei", "Yu Gothic UI", "Malgun Gothic"],
                    ["PingFang SC", "Hiragino Sans", "Apple SD Gothic Neo", "Noto Sans CJK SC", "Noto Sans CJK JP", "Noto Sans CJK KR"]);
                display = ui;
                small = ui;
                break;

            case "ja-JP":
                // Intentionally skip macOS built-in "YuGothic" (ships Medium 500 minimum, no Regular 400);
                // prefer authentic Windows "Yu Gothic UI"/"Yu Gothic"/"Meiryo", then built-in CseUiJP, then system fallback.
                ui = BuildCjkStack(
                    ["Yu Gothic UI", "Yu Gothic", "Meiryo UI", "Meiryo"],
                    BundledCjkJpUri,
                    ["Noto Sans CJK JP", "Source Han Sans JP", "Hiragino Sans"],
                    ["Microsoft YaHei UI", "Microsoft JhengHei UI", "Malgun Gothic"],
                    ["PingFang SC", "PingFang TC", "Apple SD Gothic Neo", "Noto Sans CJK SC", "Noto Sans CJK TC", "Noto Sans CJK KR"]);
                display = ui;
                small = ui;
                break;

            case "ko-KR":
                ui = BuildCjkStack(
                    ["Malgun Gothic"],
                    BundledCjkKrUri,
                    ["Noto Sans CJK KR", "Source Han Sans KR", "Apple SD Gothic Neo"],
                    ["Microsoft YaHei UI", "Microsoft JhengHei UI", "Yu Gothic UI"],
                    ["PingFang SC", "PingFang TC", "Hiragino Sans", "Noto Sans CJK SC", "Noto Sans CJK TC", "Noto Sans CJK JP"]);
                display = ui;
                small = ui;
                break;

            default:
                ui = BuildWesternStack("Segoe UI Variable Text");
                display = BuildWesternStack("Segoe UI Variable Display");
                small = BuildWesternStack("Segoe UI Variable Small");
                break;
        }

        var monoChain = new List<string>(8);
        AppendPresent(monoChain, installed, hasCatalog, "Cascadia Mono", "Consolas", "SF Mono", "JetBrains Mono", "Menlo", "DejaVu Sans Mono");
        AppendUnique(monoChain, "monospace");
        string mono = string.Join(", ", monoChain);

        return (ui, display, small, mono);
    }

    private void ApplyCultureFonts(string? langCode)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ApplyCultureFonts(langCode));
            return;
        }

        (string ui, string display, string small, string mono) = ResolvePlatformFontStacks(langCode);
        string compositeKey = $"{ui}|{display}|{small}|{mono}";
        if (string.Equals(_appliedFontKey, compositeKey, StringComparison.Ordinal))
        {
            return;
        }

        // Pre-warm only the active bundled family if it is the primary choice (zero startup cost
        // on Windows where native Win11 fonts sit at index 0).
        if (ui.StartsWith(BundledFontCollection.SchemePrefix, StringComparison.OrdinalIgnoreCase))
        {
            int endIdx = ui.IndexOf(',');
            string primaryUri = endIdx > 0 ? ui[..endIdx] : ui;
            BundledFontCollection.Instance.EnsureFamilyLoaded(primaryUri[BundledFontCollection.SchemePrefix.Length..]);
        }

        _appliedFontKey = compositeKey;
        var uiFont = new FontFamily(ui);
        var displayFont = string.Equals(display, ui, StringComparison.Ordinal) ? uiFont : new FontFamily(display);
        var smallFont = string.Equals(small, ui, StringComparison.Ordinal) ? uiFont : new FontFamily(small);
        var monoFont = new FontFamily(mono);

        Resources["CseUiFontFamily"] = uiFont;
        Resources["CseWinUiFontFamily"] = uiFont;
        Resources["CseDisplayFontFamily"] = displayFont;
        Resources["CseSmallFontFamily"] = smallFont;
        Resources["CseMonoFontFamily"] = monoFont;
        Resources["ContentControlThemeFontFamily"] = uiFont;
    }

    private void ApplyRuntimeWindowsNativeIcons()
    {
        if (!OperatingSystem.IsWindows())
        {
            PreRasterizeNonWindowsStockIcons();
            return;
        }

        // Dynamically load native Windows 11 stock shell & Taskmgr icons directly from the user's OS
        // at runtime — zero Microsoft proprietary binaries are bundled in the repository.
        if (NativeIconProvider.TryGetSystemDefaultExeIcon() is { } stockExe)
        {
            Resources["CseDefaultExeIcon"] = stockExe;
        }

        if (NativeIconProvider.TryGetSystemServiceGearIcon() is { } stockGear)
        {
            Resources["CseServiceGearIcon"] = stockGear;
        }

        if (NativeIconProvider.TryGetSystemTaskManagerIcon() is { } stockTm)
        {
            Resources["CseAppIconImage"] = stockTm;
        }
    }

    private void PreRasterizeNonWindowsStockIcons()
    {
        if (_rasterizedStockIcons is not null)
        {
            return;
        }

        var rasterized = new List<RenderTargetBitmap>(4);
        try
        {
            RasterizeStockIconsInDictionary(Resources, rasterized);
        }
        catch (Exception)
        {
            // Keep vector DrawingImage fallback if offscreen render targets are unavailable.
        }

        _rasterizedStockIcons = rasterized;
    }

    private static void RasterizeStockIconsInDictionary(IResourceDictionary dict, List<RenderTargetBitmap> owned)
    {
        foreach (IThemeVariantProvider provider in dict.ThemeDictionaries.Values)
        {
            if (provider is ResourceDictionary themeDict)
            {
                RasterizeStockIconKey(themeDict, "CseDefaultExeIcon", owned);
                RasterizeStockIconKey(themeDict, "CseServiceGearIcon", owned);
            }
        }

        foreach (IResourceProvider merged in dict.MergedDictionaries)
        {
            if (merged is IResourceDictionary childDict)
            {
                RasterizeStockIconsInDictionary(childDict, owned);
            }
        }
    }

    private static void RasterizeStockIconKey(ResourceDictionary themeDict, string key, List<RenderTargetBitmap> owned)
    {
        if (!themeDict.TryGetValue(key, out object? raw) || raw is not DrawingImage drawingImage)
        {
            return;
        }

        Size dipSize = drawingImage.Size;
        if (dipSize.Width <= 0.0 || dipSize.Height <= 0.0)
        {
            return;
        }

        // Render at 3x resolution with 96 DPI so PixelSize == Size (matching NativeIconProvider
        // bitmaps). Non-96 DPI RenderTargetBitmaps cause Avalonia's Image.Render to pass DIP
        // sourceRects into pixel-space DrawBitmap, cropping the icon to its top-left quadrant.
        const double rasterScale = 3.0;
        int pxW = Math.Max(1, (int)Math.Ceiling(dipSize.Width * rasterScale));
        int pxH = Math.Max(1, (int)Math.Ceiling(dipSize.Height * rasterScale));
        var pixelSize = new Size(pxW, pxH);
        var img = new Image
        {
            Source = drawingImage,
            Width = pxW,
            Height = pxH,
            Stretch = Stretch.Uniform,
        };
        img.Measure(pixelSize);
        img.Arrange(new Rect(pixelSize));

        var rtb = new RenderTargetBitmap(new PixelSize(pxW, pxH), new Vector(96, 96));
        rtb.Render(img);
        themeDict[key] = rtb;
        owned.Add(rtb);
    }

    public void InitializeForDesktop(
        ICoreClient client,
        SettingsService settings,
        AppHistoryStore history,
        AppLaunchOptions? options = null,
        bool ownsClient = true)
    {
        _coreClient = client;
        _settings = settings;
        _appHistory = history;
        _launchOptions = options ?? new AppLaunchOptions();
        _ownsClient = ownsClient;
    }

    public MainWindow InitializeForHeadless(
        ICoreClient client,
        SettingsService settings,
        AppHistoryStore history,
        AppLaunchOptions? options = null)
    {
        MotionPolicy.ForceDisabled = true;
        InitializeForDesktop(client, settings, history, options, ownsClient: false);
        if (!OperatingSystem.IsWindows())
        {
            PreRasterizeNonWindowsStockIcons();
        }

        ApplyInitialPreferences();

        NavPage? pageOverride = !string.IsNullOrWhiteSpace(_launchOptions.InitialPage)
            ? MainWindowViewModel.ParsePageName(_launchOptions.InitialPage)
            : null;
        (AppThemeOption? themeOverride, string? langOverride) = ParseLaunchOverrides();

        var vm = new MainWindowViewModel(client, settings, history, pageOverride, themeOverride, langOverride);
        var window = CreateMainWindow(vm);
        MainViewModel = vm;
        MainWindowInstance = window;
        return window;
    }

    public void ApplyTheme(AppThemeOption theme)
    {
        RequestedThemeVariant = theme switch
        {
            AppThemeOption.Light => ThemeVariant.Light,
            AppThemeOption.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (_coreClient is null && BootstrapFactory is not null)
            {
                (ICoreClient c, SettingsService s, AppHistoryStore h, AppLaunchOptions o) = BootstrapFactory(this);
                InitializeForDesktop(c, s, h, o, ownsClient: true);
            }

            _settings ??= new SettingsService();
            _settings.DeferDiskWrites = true;
            _appHistory ??= new AppHistoryStore();
            _appHistory.PreloadAsync();
            if (_coreClient is null)
            {
                _coreClient = !string.IsNullOrWhiteSpace(_launchOptions.FixturePath)
                    ? FixtureCoreClient.FromFile(_launchOptions.FixturePath)
                    : new NativeCoreClient();
                _ownsClient = true;
            }

            ApplyRuntimeWindowsNativeIcons();
            ApplyInitialPreferences();

            NavPage? pageOverride = !string.IsNullOrWhiteSpace(_launchOptions.InitialPage)
                ? MainWindowViewModel.ParsePageName(_launchOptions.InitialPage)
                : null;
            (AppThemeOption? themeOverride, string? langOverride) = ParseLaunchOverrides();

            var vm = new MainWindowViewModel(_coreClient, _settings, _appHistory, pageOverride, themeOverride, langOverride);
            MainWindow window = CreateMainWindow(vm);
            MainViewModel = vm;
            MainWindowInstance = window;
            desktop.MainWindow = window;
            if (!IsAutomationRun)
            {
                InitializeTrayIcon(desktop, window, vm);
                InitializeNativeMenus(desktop, window, vm);
                HookLifecycleActivation(window);
            }

            if (SingleInstanceGuardInstance is not null)
            {
                string? markerPath = _launchOptions.SingleInstanceMarkerPath;
                SingleInstanceGuardInstance.StartListening(() =>
                {
                    if (!string.IsNullOrWhiteSpace(markerPath))
                    {
                        try
                        {
                            string? markerDir = Path.GetDirectoryName(markerPath);
                            if (!string.IsNullOrEmpty(markerDir))
                            {
                                Directory.CreateDirectory(markerDir);
                            }

                            File.WriteAllText(markerPath, "ACTIVATED\n");
                        }
                        catch
                        {
                            // Best-effort diagnostic marker write.
                        }
                    }

                    Dispatcher.UIThread.Post(() => RestoreFromTray(window));
                });

                if (_launchOptions.EnforceSingleInstance && !string.IsNullOrWhiteSpace(_launchOptions.ProfileDir))
                {
                    try
                    {
                        Directory.CreateDirectory(_launchOptions.ProfileDir);
                        File.WriteAllText(
                            Path.Combine(_launchOptions.ProfileDir, "single-instance-ready.txt"),
                            Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    }
                    catch
                    {
                        // Best-effort readiness signal for isolated E2E runs.
                    }
                }
            }

            // Use Exit (not ShutdownRequested) so DisposeServices always runs AFTER MainWindow.Closing
            // saves settings and even when desktop.Shutdown() forces exit.
            desktop.Exit += (_, _) => DisposeServices();

            if (!string.IsNullOrWhiteSpace(_launchOptions.SelfTestDir))
            {
                ReleaseSelfTestRunner.Start(
                    desktop,
                    window,
                    vm,
                    _coreClient,
                    _launchOptions.SelfTestDir,
                    StartupStopwatch);
            }
            else if (!string.IsNullOrWhiteSpace(_launchOptions.ScreenshotPath))
            {
                ScheduleScreenshotCapture(desktop, window, vm, _launchOptions.ScreenshotPath);
            }
            else if (_launchOptions.SmokeExitMs is int smokeMs && smokeMs > 0)
            {
                ScheduleSmokeExit(desktop, smokeMs);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    private MainWindow CreateMainWindow(MainWindowViewModel vm)
    {
        var window = new MainWindow
        {
            DataContext = vm,
        };

        // On Windows, keep the multi-resolution PE ApplicationIcon (16..256px) on MainWindow so
        // Alt-Tab and HiDPI taskbars never upscale a single 32px bitmap. On macOS/Linux, set HiDPI icon.
        if (!OperatingSystem.IsWindows() &&
            ApplicationLifetime is IClassicDesktopStyleApplicationLifetime &&
            GetAppWindowIcon() is { } appIcon)
        {
            window.Icon = appIcon;
        }

        if (_launchOptions.WindowWidth is double w && w >= window.MinWidth)
        {
            window.Width = w;
        }

        if (_launchOptions.WindowHeight is double h && h >= window.MinHeight)
        {
            window.Height = h;
        }

        if (!string.IsNullOrWhiteSpace(_launchOptions.InitialPerfTile))
        {
            vm.FirstSnapshotApplied += (_, _) =>
            {
                PerformanceSubsystemKind? kind = _launchOptions.InitialPerfTile.Trim().ToLowerInvariant() switch
                {
                    "cpu" => PerformanceSubsystemKind.Cpu,
                    "memory" or "mem" => PerformanceSubsystemKind.Memory,
                    "disk" => PerformanceSubsystemKind.Disk,
                    "network" or "net" => PerformanceSubsystemKind.Network,
                    "gpu" => PerformanceSubsystemKind.Gpu,
                    _ => null,
                };
                if (kind.HasValue)
                {
                    vm.PerformanceVm.SelectTileByKind(kind.Value);
                }
            };
        }

        return window;
    }

    private (AppThemeOption? ThemeOverride, string? LanguageOverride) ParseLaunchOverrides()
    {
        AppThemeOption? themeOverride = null;
        if (!string.IsNullOrWhiteSpace(_launchOptions.ThemeOverride))
        {
            themeOverride = _launchOptions.ThemeOverride.Trim().ToLowerInvariant() switch
            {
                "light" => AppThemeOption.Light,
                "dark" => AppThemeOption.Dark,
                _ => AppThemeOption.System,
            };
        }

        string? langOverride = !string.IsNullOrWhiteSpace(_launchOptions.LanguageOverride)
            ? _launchOptions.LanguageOverride.Trim()
            : null;

        return (themeOverride, langOverride);
    }

    private void ApplyInitialPreferences()
    {
        if (_settings is null)
        {
            return;
        }

        (AppThemeOption? themeOverride, string? langOverride) = ParseLaunchOverrides();
        ApplyTheme(themeOverride ?? _settings.Current.Theme);
        LocalizationService.Instance.SetLanguage(langOverride ?? _settings.Current.Language);
    }

    private void ScheduleScreenshotCapture(
        IClassicDesktopStyleApplicationLifetime desktop,
        MainWindow window,
        MainWindowViewModel vm,
        string outputPath)
    {
        var firstSnapTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.FirstSnapshotApplied += (_, _) => firstSnapTcs.TrySetResult(true);

        _ = Task.Run(async () =>
        {
            // Wait for initial live snapshot (up to 6s) plus live ticks so charts render real curves
            await Task.WhenAny(firstSnapTcs.Task, Task.Delay(6000)).ConfigureAwait(false);
            int settleMs = _launchOptions.SmokeExitMs is int customMs && customMs > 0
                ? customMs
                : (_coreClient is NativeCoreClient ? 3500 : 400);
            await Task.Delay(settleMs).ConfigureAwait(false);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                try
                {
                    window.UpdateLayout();
                    double scale = window.RenderScaling > 0 ? window.RenderScaling : 1.0;
                    double logicalW = window.Bounds.Width > 0 ? window.Bounds.Width : window.Width;
                    double logicalH = window.Bounds.Height > 0 ? window.Bounds.Height : window.Height;
                    int pxW = Math.Max(1, (int)Math.Round(logicalW * scale));
                    int pxH = Math.Max(1, (int)Math.Round(logicalH * scale));
                    double dpi = 96.0 * scale;
                    string? dir = Path.GetDirectoryName(outputPath);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    using var rtb = new RenderTargetBitmap(new PixelSize(pxW, pxH), new Vector(dpi, dpi));
                    rtb.Render(window);
                    rtb.Save(outputPath, new PngBitmapEncoderOptions());
                    Console.WriteLine($"[CtrlShiftEsc] Saved screenshot: {outputPath} ({pxW}x{pxH} @ {dpi:0} DPI)");
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[CtrlShiftEsc] Screenshot capture failed: {ex}");
                    desktop.Shutdown(1);
                    return;
                }

                desktop.Shutdown(0);
            });
        });
    }

    private static void ScheduleSmokeExit(IClassicDesktopStyleApplicationLifetime desktop, int ms)
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(ms).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() => desktop.Shutdown(0));
        });
    }

    private void InitializeTrayIcon(
        IClassicDesktopStyleApplicationLifetime desktop,
        MainWindow window,
        MainWindowViewModel vm)
    {
        try
        {
            var loc = LocalizationService.Instance;
            var restoreItem = new NativeMenuItem(loc.GetString("Str.Menu.ShowWindow", "Show Task Manager"));
            restoreItem.Click += (_, _) => RestoreFromTray(window);

            var alwaysOnTopItem = new NativeMenuItem(loc.GetString("Str.Settings.AlwaysOnTop", "Always on top"))
            {
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = vm.AlwaysOnTop,
            };
            alwaysOnTopItem.Click += (_, _) => vm.ToggleAlwaysOnTopCommand.Execute(null);

            var exitItem = new NativeMenuItem(loc.GetString("Str.Menu.Quit", "Quit Task Manager"));
            exitItem.Click += (_, _) => desktop.TryShutdown();

            var menu = new NativeMenu();
            menu.Items.Add(restoreItem);
            menu.Items.Add(alwaysOnTopItem);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(exitItem);

            var trayIcon = new TrayIcon
            {
                ToolTipText = loc.GetString("Str.App.Title", "Task Manager"),
                Icon = OperatingSystem.IsMacOS() ? GetMacTemplateTrayIcon() ?? GetAppWindowIcon() : GetAppWindowIcon(),
                Menu = menu,
                IsVisible = true,
            };
            if (OperatingSystem.IsMacOS())
            {
                MacOSProperties.SetIsTemplateIcon(trayIcon, true);
            }

            trayIcon.Clicked += (_, _) => RestoreFromTray(window);

            TrayIcons icons = TrayIcon.GetIcons(this) ?? [];
            icons.Add(trayIcon);
            TrayIcon.SetIcons(this, icons);
            _trayIcon = trayIcon;
            _trayRestoreItem = restoreItem;
            _trayAlwaysOnTopItem = alwaysOnTopItem;
            _trayExitItem = exitItem;
            vm.PropertyChanged += OnMainViewModelPropertyChangedForMenus;
            LocalizationService.Instance.LanguageChanged += OnNativeMenuLanguageChanged;
        }
        catch (Exception)
        {
            // Headless or restricted desktop environments without system tray support.
            _trayIcon = null;
        }
    }

    private void InitializeNativeMenus(
        IClassicDesktopStyleApplicationLifetime desktop,
        MainWindow window,
        MainWindowViewModel vm)
    {
        try
        {
            var loc = LocalizationService.Instance;

            // Ensure Application menu exists (already installed during Initialize() before macOS
            // exports the app menu) and sync its headers to the active runtime locale.
            InitializeApplicationMenu();
            if (_appAboutItem is not null)
            {
                _appAboutItem.Header = loc.GetString("Str.Menu.About", "About Task Manager");
            }

            if (_appSettingsItem is not null)
            {
                _appSettingsItem.Header = loc.GetString("Str.Nav.Settings", "Settings");
            }

            if (!OperatingSystem.IsMacOS())
            {
                return;
            }

            // macOS top menu bar on MainWindow (File / View / Window / Help)
            var fileRunTask = new NativeMenuItem(loc.GetString("Str.Cmd.RunNewTask", "Run new task"))
            {
                Gesture = new KeyGesture(Key.N, KeyModifiers.Meta),
            };
            fileRunTask.Click += (_, _) =>
            {
                RestoreFromTray(window);
                vm.OpenRunNewTaskDialog();
            };

            var fileClose = new NativeMenuItem(loc.GetString("Str.Menu.CloseWindow", "Close Window"))
            {
                Gesture = new KeyGesture(Key.W, KeyModifiers.Meta),
            };
            fileClose.Click += (_, _) => window.Close();

            var fileSub = new NativeMenu();
            fileSub.Items.Add(fileRunTask);
            fileSub.Items.Add(new NativeMenuItemSeparator());
            fileSub.Items.Add(fileClose);
            var fileMenu = new NativeMenuItem(loc.GetString("Str.Menu.File", "File")) { Menu = fileSub };

            var viewRefresh = new NativeMenuItem(loc.GetString("Str.Cmd.RefreshNow", "Refresh now"))
            {
                Gesture = new KeyGesture(Key.R, KeyModifiers.Meta),
            };
            viewRefresh.Click += (_, _) => _ = vm.RequestImmediateRefreshAsync();

            var speedHigh = CreateSpeedMenuItem(loc.GetString("Str.Cmd.SpeedHigh", "High"), UpdateSpeedOption.High, vm);
            var speedNormal = CreateSpeedMenuItem(loc.GetString("Str.Cmd.SpeedNormal", "Normal"), UpdateSpeedOption.Normal, vm);
            var speedLow = CreateSpeedMenuItem(loc.GetString("Str.Cmd.SpeedLow", "Low"), UpdateSpeedOption.Low, vm);
            var speedPaused = CreateSpeedMenuItem(loc.GetString("Str.Cmd.SpeedPaused", "Paused"), UpdateSpeedOption.Paused, vm);

            var speedSub = new NativeMenu();
            speedSub.Items.Add(speedHigh);
            speedSub.Items.Add(speedNormal);
            speedSub.Items.Add(speedLow);
            speedSub.Items.Add(speedPaused);
            var speedRoot = new NativeMenuItem(loc.GetString("Str.Cmd.UpdateSpeed", "Update speed")) { Menu = speedSub };

            NavPage[] pages =
            [
                NavPage.Processes,
                NavPage.Performance,
                NavPage.AppHistory,
                NavPage.StartupApps,
                NavPage.Users,
                NavPage.Details,
                NavPage.Services,
            ];
            string[] pageKeys =
            [
                "Str.Nav.Processes",
                "Str.Nav.Performance",
                "Str.Nav.AppHistory",
                "Str.Nav.StartupApps",
                "Str.Nav.Users",
                "Str.Nav.Details",
                "Str.Nav.Services",
            ];
            var pageItems = new NativeMenuItem[pages.Length];
            var viewSub = new NativeMenu();
            viewSub.Items.Add(viewRefresh);
            viewSub.Items.Add(speedRoot);
            viewSub.Items.Add(new NativeMenuItemSeparator());
            for (int i = 0; i < pages.Length; i++)
            {
                NavPage p = pages[i];
                var item = new NativeMenuItem(loc.GetString(pageKeys[i], p.ToString()))
                {
                    Gesture = new KeyGesture((Key)((int)Key.D1 + i), KeyModifiers.Meta),
                };
                item.Click += (_, _) =>
                {
                    RestoreFromTray(window);
                    vm.NavigateToPage(p);
                };
                pageItems[i] = item;
                viewSub.Items.Add(item);
            }

            var viewAlwaysOnTop = new NativeMenuItem(loc.GetString("Str.Settings.AlwaysOnTop", "Always on top"))
            {
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = vm.AlwaysOnTop,
                Gesture = new KeyGesture(Key.T, KeyModifiers.Meta | KeyModifiers.Shift),
            };
            viewAlwaysOnTop.Click += (_, _) => vm.ToggleAlwaysOnTopCommand.Execute(null);
            viewSub.Items.Add(new NativeMenuItemSeparator());
            viewSub.Items.Add(viewAlwaysOnTop);
            var viewMenu = new NativeMenuItem(loc.GetString("Str.Menu.View", "View")) { Menu = viewSub };

            var winMinimize = new NativeMenuItem(loc.GetString("Str.Window.Minimize", "Minimize"))
            {
                Gesture = new KeyGesture(Key.M, KeyModifiers.Meta),
            };
            winMinimize.Click += (_, _) => window.WindowState = WindowState.Minimized;

            var winZoom = new NativeMenuItem(loc.GetString("Str.Menu.Zoom", "Zoom"));
            winZoom.Click += (_, _) =>
            {
                RestoreFromTray(window);
                window.WindowState = window.WindowState == WindowState.Maximized
                    ? WindowState.Normal
                    : WindowState.Maximized;
            };

            var winSub = new NativeMenu();
            winSub.Items.Add(winMinimize);
            winSub.Items.Add(winZoom);
            var winMenu = new NativeMenuItem(loc.GetString("Str.Menu.Window", "Window")) { Menu = winSub };

            var helpRepo = new NativeMenuItem(loc.GetString("Str.Menu.GitHubRepo", "GitHub Repository"));
            helpRepo.Click += (_, _) => _ = ShellLauncher.OpenUrl(AboutDialog.RepositoryUrl);

            var helpAbout = new NativeMenuItem(loc.GetString("Str.Menu.About", "About Task Manager"));
            helpAbout.Click += (_, _) => ShowAboutDialog(window, vm);

            var helpSub = new NativeMenu();
            helpSub.Items.Add(helpRepo);
            helpSub.Items.Add(new NativeMenuItemSeparator());
            helpSub.Items.Add(helpAbout);
            var helpMenu = new NativeMenuItem(loc.GetString("Str.Menu.Help", "Help")) { Menu = helpSub };

            var windowMenuBar = new NativeMenu();
            windowMenuBar.Items.Add(fileMenu);
            windowMenuBar.Items.Add(viewMenu);
            windowMenuBar.Items.Add(winMenu);
            windowMenuBar.Items.Add(helpMenu);
            NativeMenu.SetMenu(window, windowMenuBar);

            // macOS Dock right-click menu (Avalonia 12 NativeDock)
            var dockShow = new NativeMenuItem(loc.GetString("Str.Menu.ShowWindow", "Show Task Manager"));
            dockShow.Click += (_, _) => RestoreFromTray(window);

            var dockRunTask = new NativeMenuItem(loc.GetString("Str.Cmd.RunNewTask", "Run new task"));
            dockRunTask.Click += (_, _) =>
            {
                RestoreFromTray(window);
                vm.OpenRunNewTaskDialog();
            };

            var dockAlwaysOnTop = new NativeMenuItem(loc.GetString("Str.Settings.AlwaysOnTop", "Always on top"))
            {
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = vm.AlwaysOnTop,
            };
            dockAlwaysOnTop.Click += (_, _) => vm.ToggleAlwaysOnTopCommand.Execute(null);

            var dockMenu = new NativeMenu();
            dockMenu.Items.Add(dockShow);
            dockMenu.Items.Add(dockRunTask);
            dockMenu.Items.Add(new NativeMenuItemSeparator());
            dockMenu.Items.Add(dockAlwaysOnTop);
            NativeDock.SetMenu(this, dockMenu);

            _fileMenuRoot = fileMenu;
            _fileRunTaskItem = fileRunTask;
            _fileCloseWindowItem = fileClose;
            _viewMenuRoot = viewMenu;
            _viewRefreshItem = viewRefresh;
            _viewUpdateSpeedRoot = speedRoot;
            _viewSpeedHighItem = speedHigh;
            _viewSpeedNormalItem = speedNormal;
            _viewSpeedLowItem = speedLow;
            _viewSpeedPausedItem = speedPaused;
            _viewPageItems = pageItems;
            _viewAlwaysOnTopItem = viewAlwaysOnTop;
            _windowMenuRoot = winMenu;
            _windowMinimizeItem = winMinimize;
            _windowZoomItem = winZoom;
            _helpMenuRoot = helpMenu;
            _helpGitHubItem = helpRepo;
            _helpAboutItem = helpAbout;
            _dockShowItem = dockShow;
            _dockRunTaskItem = dockRunTask;
            _dockAlwaysOnTopItem = dockAlwaysOnTop;

            // Ensure language/VM sync is subscribed even if TrayIcon failed to initialize
            vm.PropertyChanged -= OnMainViewModelPropertyChangedForMenus;
            vm.PropertyChanged += OnMainViewModelPropertyChangedForMenus;
            LocalizationService.Instance.LanguageChanged -= OnNativeMenuLanguageChanged;
            LocalizationService.Instance.LanguageChanged += OnNativeMenuLanguageChanged;
        }
        catch (Exception)
        {
            // Headless or restricted platforms where native menus are unavailable.
        }
    }

    private static NativeMenuItem CreateSpeedMenuItem(string label, UpdateSpeedOption option, MainWindowViewModel vm)
    {
        var item = new NativeMenuItem(label)
        {
            ToggleType = MenuItemToggleType.Radio,
            IsChecked = vm.CurrentUpdateSpeed == option,
        };
        item.Click += (_, _) => vm.SetUpdateSpeedCommand.Execute(option);
        return item;
    }

    private void HookLifecycleActivation(MainWindow window)
    {
        if (this.TryGetFeature<IActivatableLifetime>() is { } activatable)
        {
            _activatableLifetime = activatable;
            activatable.Activated += OnAppActivated;
        }
    }

    private void OnAppActivated(object? sender, ActivatedEventArgs e)
    {
        if (e.Kind == ActivationKind.Reopen && MainWindowInstance is { } win)
        {
            Dispatcher.UIThread.Post(() => RestoreFromTray(win));
        }
    }

    private void OnMainViewModelPropertyChangedForMenus(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is not MainWindowViewModel vm)
        {
            return;
        }

        if (e.PropertyName == nameof(MainWindowViewModel.AlwaysOnTop))
        {
            bool top = vm.AlwaysOnTop;
            if (_trayAlwaysOnTopItem is not null) _trayAlwaysOnTopItem.IsChecked = top;
            if (_viewAlwaysOnTopItem is not null) _viewAlwaysOnTopItem.IsChecked = top;
            if (_dockAlwaysOnTopItem is not null) _dockAlwaysOnTopItem.IsChecked = top;
        }
        else if (e.PropertyName == nameof(MainWindowViewModel.CurrentUpdateSpeed))
        {
            UpdateSpeedOption s = vm.CurrentUpdateSpeed;
            if (_viewSpeedHighItem is not null) _viewSpeedHighItem.IsChecked = s == UpdateSpeedOption.High;
            if (_viewSpeedNormalItem is not null) _viewSpeedNormalItem.IsChecked = s == UpdateSpeedOption.Normal;
            if (_viewSpeedLowItem is not null) _viewSpeedLowItem.IsChecked = s == UpdateSpeedOption.Low;
            if (_viewSpeedPausedItem is not null) _viewSpeedPausedItem.IsChecked = s == UpdateSpeedOption.Paused;
        }
    }

    private void OnNativeMenuLanguageChanged(object? sender, System.Globalization.CultureInfo culture)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var loc = LocalizationService.Instance;
            string title = loc.GetString("Str.App.Title", "Task Manager");
            string showWindow = loc.GetString("Str.Menu.ShowWindow", "Show Task Manager");
            string alwaysOnTop = loc.GetString("Str.Settings.AlwaysOnTop", "Always on top");
            string about = loc.GetString("Str.Menu.About", "About Task Manager");
            string runTask = loc.GetString("Str.Cmd.RunNewTask", "Run new task");

            if (_trayIcon is not null) _trayIcon.ToolTipText = title;
            if (_trayRestoreItem is not null) _trayRestoreItem.Header = showWindow;
            if (_trayAlwaysOnTopItem is not null) _trayAlwaysOnTopItem.Header = alwaysOnTop;
            if (_trayExitItem is not null) _trayExitItem.Header = loc.GetString("Str.Menu.Quit", "Quit Task Manager");

            if (_appAboutItem is not null) _appAboutItem.Header = about;
            if (_appSettingsItem is not null) _appSettingsItem.Header = loc.GetString("Str.Nav.Settings", "Settings");

            if (_dockShowItem is not null) _dockShowItem.Header = showWindow;
            if (_dockRunTaskItem is not null) _dockRunTaskItem.Header = runTask;
            if (_dockAlwaysOnTopItem is not null) _dockAlwaysOnTopItem.Header = alwaysOnTop;

            if (_fileMenuRoot is not null) _fileMenuRoot.Header = loc.GetString("Str.Menu.File", "File");
            if (_fileRunTaskItem is not null) _fileRunTaskItem.Header = runTask;
            if (_fileCloseWindowItem is not null) _fileCloseWindowItem.Header = loc.GetString("Str.Menu.CloseWindow", "Close Window");

            if (_viewMenuRoot is not null) _viewMenuRoot.Header = loc.GetString("Str.Menu.View", "View");
            if (_viewRefreshItem is not null) _viewRefreshItem.Header = loc.GetString("Str.Cmd.RefreshNow", "Refresh now");
            if (_viewUpdateSpeedRoot is not null) _viewUpdateSpeedRoot.Header = loc.GetString("Str.Cmd.UpdateSpeed", "Update speed");
            if (_viewSpeedHighItem is not null) _viewSpeedHighItem.Header = loc.GetString("Str.Cmd.SpeedHigh", "High");
            if (_viewSpeedNormalItem is not null) _viewSpeedNormalItem.Header = loc.GetString("Str.Cmd.SpeedNormal", "Normal");
            if (_viewSpeedLowItem is not null) _viewSpeedLowItem.Header = loc.GetString("Str.Cmd.SpeedLow", "Low");
            if (_viewSpeedPausedItem is not null) _viewSpeedPausedItem.Header = loc.GetString("Str.Cmd.SpeedPaused", "Paused");
            if (_viewAlwaysOnTopItem is not null) _viewAlwaysOnTopItem.Header = alwaysOnTop;

            if (_viewPageItems is { Length: 7 })
            {
                _viewPageItems[0].Header = loc.GetString("Str.Nav.Processes", "Processes");
                _viewPageItems[1].Header = loc.GetString("Str.Nav.Performance", "Performance");
                _viewPageItems[2].Header = loc.GetString("Str.Nav.AppHistory", "App history");
                _viewPageItems[3].Header = loc.GetString("Str.Nav.StartupApps", "Startup apps");
                _viewPageItems[4].Header = loc.GetString("Str.Nav.Users", "Users");
                _viewPageItems[5].Header = loc.GetString("Str.Nav.Details", "Details");
                _viewPageItems[6].Header = loc.GetString("Str.Nav.Services", "Services");
            }

            if (_windowMenuRoot is not null) _windowMenuRoot.Header = loc.GetString("Str.Menu.Window", "Window");
            if (_windowMinimizeItem is not null) _windowMinimizeItem.Header = loc.GetString("Str.Window.Minimize", "Minimize");
            if (_windowZoomItem is not null) _windowZoomItem.Header = loc.GetString("Str.Menu.Zoom", "Zoom");

            if (_helpMenuRoot is not null) _helpMenuRoot.Header = loc.GetString("Str.Menu.Help", "Help");
            if (_helpGitHubItem is not null) _helpGitHubItem.Header = loc.GetString("Str.Menu.GitHubRepo", "GitHub Repository");
            if (_helpAboutItem is not null) _helpAboutItem.Header = about;
        });
    }

    public void ShowAboutDialog(MainWindow? owner = null, MainWindowViewModel? vm = null)
    {
        MainWindow? host = owner ?? MainWindowInstance;
        MainWindowViewModel? viewModel = vm ?? MainViewModel;

        if (_openAboutDialog is { IsVisible: true } existing)
        {
            existing.Activate();
            return;
        }

        if (host is not null)
        {
            RestoreFromTray(host);
        }

        var dlg = new AboutDialog(
            viewModel?.SettingsVm.PlatformSummaryText,
            viewModel?.SettingsVm.AbiVersionText);
        if (GetAppWindowIcon() is { } icon)
        {
            dlg.Icon = icon;
        }

        WindowPlatformHelper.ApplyDialogChrome(dlg, viewModel?.UseCustomWin11Chrome ?? false);
        _openAboutDialog = dlg;
        dlg.Closed += (_, _) =>
        {
            if (ReferenceEquals(_openAboutDialog, dlg))
            {
                _openAboutDialog = null;
            }
        };

        if (host is not null && host.IsVisible)
        {
            _ = dlg.ShowDialog(host);
        }
        else
        {
            dlg.Show();
        }
    }

    private static void RestoreFromTray(MainWindow window)
    {
        window.RestoreFromTray();
    }

    public WindowIcon? GetAppWindowIcon()
    {
        if (_cachedAppWindowIcon is not null)
        {
            return _cachedAppWindowIcon;
        }

        try
        {
            if (TryGetResource("CseAppIconImage", ActualThemeVariant, out object? res))
            {
                if (res is Bitmap bmp)
                {
                    _cachedAppWindowIcon = new WindowIcon(bmp);
                    return _cachedAppWindowIcon;
                }

                if (res is IImage img)
                {
                    // Render at 64x64 (HiDPI) once and cache across MainWindow, dialogs, and TrayIcon
                    var imgControl = new Image
                    {
                        Source = img,
                        Width = 64,
                        Height = 48,
                        Stretch = Stretch.Uniform,
                    };
                    var host = new Border
                    {
                        Width = 64,
                        Height = 64,
                        Background = Brushes.Transparent,
                        Child = imgControl,
                    };
                    host.Measure(new Size(64, 64));
                    host.Arrange(new Rect(0, 0, 64, 64));
                    using var rtb = new RenderTargetBitmap(new PixelSize(64, 64), new Vector(96, 96));
                    rtb.Render(host);
                    using var ms = new MemoryStream();
                    rtb.Save(ms, new PngBitmapEncoderOptions());
                    ms.Position = 0;
                    _cachedAppWindowIcon = new WindowIcon(ms);
                    return _cachedAppWindowIcon;
                }
            }
        }
        catch (Exception)
        {
            // Headless or restricted platform where icon rendering is unavailable.
        }

        return null;
    }

    private WindowIcon? GetMacTemplateTrayIcon()
    {
        if (_cachedMacTemplateTrayIcon is not null)
        {
            return _cachedMacTemplateTrayIcon;
        }

        try
        {
            // Crisp monochrome 36x36 (@2x 18pt) macOS menu bar template icon (rounded monitor frame + ECG pulse)
            using var bmp = new SKBitmap(36, 36, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(bmp);
            canvas.Clear(SKColors.Transparent);

            using var framePaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 2.6f,
                Color = SKColors.Black,
            };
            canvas.DrawRoundRect(new SKRoundRect(new SKRect(4f, 6f, 32f, 30f), 5f, 5f), framePaint);

            using var pulsePaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 2.5f,
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round,
                Color = SKColors.Black,
            };
            using var pulse = new SKPath();
            pulse.MoveTo(7.5f, 19.5f);
            pulse.LineTo(12.2f, 19.5f);
            pulse.LineTo(15.2f, 11.5f);
            pulse.LineTo(19.6f, 25.0f);
            pulse.LineTo(22.8f, 17.5f);
            pulse.LineTo(28.5f, 17.5f);
            canvas.DrawPath(pulse, pulsePaint);

            using var image = SKImage.FromBitmap(bmp);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            using var ms = new MemoryStream(data.ToArray(), writable: false);
            _cachedMacTemplateTrayIcon = new WindowIcon(ms);
            return _cachedMacTemplateTrayIcon;
        }
        catch
        {
            return null;
        }
    }

    private void DisposeServices()
    {
        if (_disposedServices)
        {
            return;
        }

        _disposedServices = true;

        if (_activatableLifetime is not null)
        {
            _activatableLifetime.Activated -= OnAppActivated;
            _activatableLifetime = null;
        }

        if (MainViewModel is not null)
        {
            MainViewModel.PropertyChanged -= OnMainViewModelPropertyChangedForMenus;
        }

        LocalizationService.Instance.LanguageChanged -= OnNativeMenuLanguageChanged;
        _trayRestoreItem = null;
        _trayAlwaysOnTopItem = null;
        _trayExitItem = null;
        _appAboutItem = null;
        _appSettingsItem = null;
        _dockShowItem = null;
        _dockRunTaskItem = null;
        _dockAlwaysOnTopItem = null;

        if (_trayIcon is not null)
        {
            try
            {
                _trayIcon.IsVisible = false;
                _trayIcon.Dispose();
            }
            catch (Exception)
            {
                // Ignore tray teardown errors
            }

            _trayIcon = null;
        }

        MainViewModel?.Dispose();
        MainViewModel = null;
        _settings?.Flush();
        _appHistory?.Dispose();
        if (_rasterizedStockIcons is not null)
        {
            foreach (RenderTargetBitmap bmp in _rasterizedStockIcons)
            {
                bmp.Dispose();
            }

            _rasterizedStockIcons = null;
        }

        if (_ownsClient)
        {
            _coreClient?.Dispose();
        }
    }
}
