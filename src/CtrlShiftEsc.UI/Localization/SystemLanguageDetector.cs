using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace CtrlShiftEsc.UI.Localization;

/// <summary>
/// Reads the active user's preferred OS UI display languages directly from native platform APIs
/// (macOS CoreFoundation <c>AppleLanguages</c>, Windows <c>GetUserPreferredUILanguages</c>,
/// Linux <c>LC_ALL</c>/<c>LANGUAGE</c>/<c>LC_MESSAGES</c>/<c>LANG</c>) instead of relying on
/// <see cref="CultureInfo.InstalledUICulture"/>, which returns the base OS install language on
/// Windows, reads Region/env vars instead of Display Language on macOS, ignores <c>LANGUAGE</c>
/// on Linux, and caches startup values permanently.
/// </summary>
internal static class SystemLanguageDetector
{
    // Captured once at type initialization before LocalizationService mutates CultureInfo.CurrentUICulture.
    private static readonly string InitialProcessUiCultureName = CultureInfo.CurrentUICulture.Name;

    /// <summary>
    /// Optional test hook overriding native OS preferred-language queries.
    /// </summary>
    internal static Func<IReadOnlyList<string>>? ProviderOverride { get; set; }

    public static IReadOnlyList<string> GetPreferredSystemLanguages()
    {
        if (ProviderOverride is { } overrideProvider)
        {
            return overrideProvider() ?? [];
        }

        var results = new List<string>(8);

        if (OperatingSystem.IsMacOS())
        {
            TryCollectMacOsLanguages(results);
        }
        else if (OperatingSystem.IsWindows())
        {
            TryCollectWindowsLanguages(results);
        }
        else
        {
            CollectPosixEnvLanguages(
                results,
                Environment.GetEnvironmentVariable("LC_ALL"),
                Environment.GetEnvironmentVariable("LANGUAGE"),
                Environment.GetEnvironmentVariable("LC_MESSAGES"),
                Environment.GetEnvironmentVariable("LANG"));
        }

        AppendIfUseful(results, InitialProcessUiCultureName);
        AppendIfUseful(results, CultureInfo.InstalledUICulture.Name);
        if (results.Count == 0)
        {
            // Minimal POSIX C / C.UTF-8 environments (e.g. headless Linux containers/CI) expose
            // InvariantCulture ("") and C.UTF-8; the POSIX default display language is English.
            results.Add("en");
        }

        return results;
    }

    internal static IReadOnlyList<string> ParsePosixLocaleEnv(
        string? lcAll,
        string? language,
        string? lcMessages,
        string? lang)
    {
        var results = new List<string>(8);
        CollectPosixEnvLanguages(results, lcAll, language, lcMessages, lang);
        return results;
    }

    private static void CollectPosixEnvLanguages(
        List<string> results,
        string? lcAll,
        string? language,
        string? lcMessages,
        string? lang)
    {
        bool lcAllIsPosixC = IsPosixCLocale(lcAll);
        if (lcAllIsPosixC)
        {
            // Per IEEE Std 1003.1 & GNU gettext, LC_ALL=C/POSIX overrides LANGUAGE, LC_MESSAGES, and LANG.
            return;
        }

        if (!string.IsNullOrWhiteSpace(lcAll))
        {
            AppendIfUseful(results, lcAll);
        }

        // Per GNU gettext / GNOME / KDE conventions, LANGUAGE is a colon-separated priority list
        // (e.g. "zh_CN:zh:en_US") unless LC_ALL explicitly forces C/POSIX.
        if (!string.IsNullOrWhiteSpace(language))
        {
            foreach (string part in language.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                AppendIfUseful(results, part);
            }
        }

        AppendIfUseful(results, lcMessages);
        AppendIfUseful(results, lang);
    }

    private static bool IsPosixCLocale(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string trimmed = raw.Trim();
        int sep = trimmed.IndexOfAny(['.', '@']);
        string baseTag = sep >= 0 ? trimmed[..sep] : trimmed;
        return baseTag.Equals("C", StringComparison.OrdinalIgnoreCase) ||
               baseTag.Equals("POSIX", StringComparison.OrdinalIgnoreCase);
    }

    private static void AppendIfUseful(List<string> results, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || IsPosixCLocale(raw))
        {
            return;
        }

        string trimmed = raw.Trim();
        for (int i = 0; i < results.Count; i++)
        {
            if (string.Equals(results[i], trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        results.Add(trimmed);
    }

    // =========================================================================
    // Windows: GetUserPreferredUILanguages (MUI_LANGUAGE_NAME)
    // =========================================================================

    private const uint MuiLanguageName = 0x00000008;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserPreferredUILanguages(
        uint dwFlags,
        out uint pulNumLanguages,
        char[]? pwszLanguagesBuffer,
        ref uint pcchLanguagesBuffer);

    private static void TryCollectWindowsLanguages(List<string> results)
    {
        try
        {
            uint bufferChars = 0;
            if (!GetUserPreferredUILanguages(MuiLanguageName, out _, null, ref bufferChars) || bufferChars == 0)
            {
                return;
            }

            char[] buffer = new char[bufferChars];
            if (!GetUserPreferredUILanguages(MuiLanguageName, out _, buffer, ref bufferChars))
            {
                return;
            }

            int start = 0;
            int limit = Math.Min((int)bufferChars, buffer.Length);
            for (int i = 0; i < limit; i++)
            {
                if (buffer[i] == '\0')
                {
                    if (i > start)
                    {
                        AppendIfUseful(results, new string(buffer, start, i - start));
                    }

                    start = i + 1;
                }
            }
        }
        catch (Exception)
        {
            // Fall back to InitialProcessUiCultureName / InstalledUICulture.
        }
    }

    // =========================================================================
    // macOS: CoreFoundation CFPreferences("AppleLanguages") + CFLocaleCopyPreferredLanguages
    // =========================================================================

    private const string CoreFoundationLib = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const uint CfStringEncodingUtf8 = 0x08000100;

    private static readonly Lazy<(nint CurrentApp, nint AnyApp)> MacPreferenceDomains = new(LoadMacPreferenceDomains);

    [DllImport(CoreFoundationLib)]
    private static extern nint CFStringCreateWithCString(nint alloc, byte[] cStr, uint encoding);

    [DllImport(CoreFoundationLib)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool CFPreferencesAppSynchronize(nint applicationID);

    [DllImport(CoreFoundationLib)]
    private static extern nint CFPreferencesCopyAppValue(nint key, nint applicationID);

    [DllImport(CoreFoundationLib)]
    private static extern nint CFLocaleCopyPreferredLanguages();

    [DllImport(CoreFoundationLib)]
    private static extern nuint CFGetTypeID(nint cf);

    [DllImport(CoreFoundationLib)]
    private static extern nuint CFArrayGetTypeID();

    [DllImport(CoreFoundationLib)]
    private static extern nuint CFStringGetTypeID();

    [DllImport(CoreFoundationLib)]
    private static extern nint CFArrayGetCount(nint theArray);

    [DllImport(CoreFoundationLib)]
    private static extern nint CFArrayGetValueAtIndex(nint theArray, nint idx);

    [DllImport(CoreFoundationLib)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool CFStringGetCString(nint theString, byte[] buffer, nint bufferSize, uint encoding);

    [DllImport(CoreFoundationLib)]
    private static extern void CFRelease(nint cf);

    private static (nint CurrentApp, nint AnyApp) LoadMacPreferenceDomains()
    {
        try
        {
            if (NativeLibrary.TryLoad(CoreFoundationLib, out nint handle))
            {
                nint currentApp = NativeLibrary.TryGetExport(handle, "kCFPreferencesCurrentApplication", out nint curSym)
                    ? Marshal.ReadIntPtr(curSym)
                    : 0;
                nint anyApp = NativeLibrary.TryGetExport(handle, "kCFPreferencesAnyApplication", out nint anySym)
                    ? Marshal.ReadIntPtr(anySym)
                    : 0;
                return (currentApp, anyApp);
            }
        }
        catch (Exception)
        {
            // Ignore and fall back to CFLocaleCopyPreferredLanguages.
        }

        return (0, 0);
    }

    private static void TryCollectMacOsLanguages(List<string> results)
    {
        try
        {
            (nint currentApp, nint anyApp) = MacPreferenceDomains.Value;
            if (currentApp != 0)
            {
                _ = CFPreferencesAppSynchronize(currentApp);
                if (anyApp != 0)
                {
                    _ = CFPreferencesAppSynchronize(anyApp);
                }

                byte[] keyBytes = Encoding.UTF8.GetBytes("AppleLanguages\0");
                nint keyRef = CFStringCreateWithCString(0, keyBytes, CfStringEncodingUtf8);
                if (keyRef != 0)
                {
                    try
                    {
                        // Checks per-app AppleLanguages override first, then global System Settings Preferred Languages.
                        nint appLanguages = CFPreferencesCopyAppValue(keyRef, currentApp);
                        if (appLanguages != 0)
                        {
                            try
                            {
                                ExtractCfStringArray(appLanguages, results);
                            }
                            finally
                            {
                                CFRelease(appLanguages);
                            }
                        }
                    }
                    finally
                    {
                        CFRelease(keyRef);
                    }
                }
            }

            nint preferred = CFLocaleCopyPreferredLanguages();
            if (preferred != 0)
            {
                try
                {
                    ExtractCfStringArray(preferred, results);
                }
                finally
                {
                    CFRelease(preferred);
                }
            }
        }
        catch (Exception)
        {
            // Fall back to InitialProcessUiCultureName / InstalledUICulture.
        }
    }

    private static void ExtractCfStringArray(nint arrayRef, List<string> results)
    {
        if (arrayRef == 0 || CFGetTypeID(arrayRef) != CFArrayGetTypeID())
        {
            return;
        }

        nuint stringTypeId = CFStringGetTypeID();
        nint count = CFArrayGetCount(arrayRef);
        byte[] utf8Buf = new byte[256];

        for (nint i = 0; i < count; i++)
        {
            nint item = CFArrayGetValueAtIndex(arrayRef, i);
            if (item == 0 || CFGetTypeID(item) != stringTypeId)
            {
                continue;
            }

            if (CFStringGetCString(item, utf8Buf, utf8Buf.Length, CfStringEncodingUtf8))
            {
                int nul = Array.IndexOf(utf8Buf, (byte)0);
                int len = nul >= 0 ? nul : utf8Buf.Length;
                if (len > 0)
                {
                    AppendIfUseful(results, Encoding.UTF8.GetString(utf8Buf, 0, len));
                }
            }
        }
    }
}
