using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace CtrlShiftEsc.UI.Helpers;

/// <summary>
/// Cross-platform, bounded-memory, off-thread native application icon extractor.
/// - Windows: dedicated STA worker thread invoking Win32 <c>ExtractIconExW</c> + <c>SHGetFileInfoW</c>
///   + <c>SHGetStockIconInfo</c> + <c>GetDIBits</c> (32x32 BGRA, razor-sharp at 200% DPI), plus
///   runtime Windows 11 stock icon helpers (<c>SIID_APPLICATION</c> / <c>Taskmgr.exe</c>).
/// - macOS: pure-managed in-process <c>bplist00</c>/XML <c>Info.plist</c> + streamed <c>.icns</c> PNG decoder.
/// - Linux: cached XDG icon theme (<c>hicolor</c> / <c>pixmaps</c>) O(1) index lookup.
/// Never blocks the UI thread; missing or restricted executables return <c>null</c> so the UI falls
/// back to crisp Light/Dark theme icons.
/// </summary>
public static partial class NativeIconProvider
{
    private sealed class CacheEntry(Bitmap bitmap, long tickMs)
    {
        public Bitmap Bitmap { get; } = bitmap;
        public long LastAccessMs = tickMs;
    }

    private const int MaxCacheEntries = 1024;
    private const int MaxNegativeCacheEntries = 2048;
    private const long NegativeCacheTtlMs = 15L * 60L * 1000L; // 15 minutes
    private const string SmallIconKeyPrefix = "small|";

    private static readonly ConcurrentDictionary<string, CacheEntry> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, long> NegativeCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, byte> InFlight = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentQueue<string> PendingNotifications = new();
    private static readonly BlockingCollection<string> WindowsWorkQueue = new(boundedCapacity: 512);
    private static int _windowsWorkerStarted;
    private static int _flushScheduled;
    private static volatile bool _preferDarkTheme;

    /// <summary>
    /// Updates the preferred icon contrast variant for theme-aware packaged Windows app assets
    /// (e.g. <c>_altform-unplated</c> white glyphs in Dark mode vs <c>_altform-lightunplated</c>
    /// dark glyphs in Light mode) and invalidates cached Appx icon entries when the theme flips.
    /// </summary>
    public static void SetThemeVariant(bool isDark)
    {
        if (_preferDarkTheme == isDark)
        {
            return;
        }

        _preferDarkTheme = isDark;
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        foreach (string key in Cache.Keys.ToList())
        {
            if (key.Contains(@"\SystemApps\", StringComparison.OrdinalIgnoreCase) ||
                key.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase))
            {
                Cache.TryRemove(key, out _);
            }
        }

        foreach (string key in NegativeCache.Keys.ToList())
        {
            if (key.Contains(@"\SystemApps\", StringComparison.OrdinalIgnoreCase) ||
                key.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase))
            {
                NegativeCache.TryRemove(key, out _);
            }
        }
    }

    /// <summary>
    /// Raised on the UI thread in coalesced batches whenever newly extracted icons enter the cache.
    /// </summary>
    public static event Action? IconsUpdated;

    /// <summary>
    /// Raised on the UI thread with the exact set of newly extracted icon path keys so views only
    /// refresh rows whose icon actually arrived.
    /// </summary>
    public static event Action<IReadOnlySet<string>>? IconsBatchUpdated;

    /// <summary>
    /// On Windows, dynamically extracts the OS's native <c>SIID_APPLICATION</c> stock executable icon
    /// at runtime (zero copyrighted binaries bundled in the repository). Returns <c>null</c> on other OSes.
    /// </summary>
    public static Bitmap? TryGetSystemDefaultExeIcon() =>
        OperatingSystem.IsWindows() ? TryExtractWindowsStockApplicationIcon() : null;

    /// <summary>
    /// On Windows, dynamically extracts the OS's native Task Manager double-gear service icon from the
    /// user's own <c>System32\Taskmgr.exe</c> at runtime. Returns <c>null</c> on other OSes.
    /// </summary>
    public static Bitmap? TryGetSystemServiceGearIcon() =>
        OperatingSystem.IsWindows() ? TryExtractWindowsTaskmgrResourceIcon(2, preferSmall: true) : null;

    /// <summary>
    /// On Windows, dynamically extracts the OS's native Task Manager application icon from the
    /// user's own <c>System32\Taskmgr.exe</c> at runtime. Returns <c>null</c> on other OSes.
    /// </summary>
    public static Bitmap? TryGetSystemTaskManagerIcon() =>
        OperatingSystem.IsWindows() ? TryExtractWindowsTaskmgrResourceIcon(0) : null;

    /// <summary>
    /// Returns a cached native icon for <paramref name="exePath"/> immediately if present,
    /// or schedules asynchronous extraction off the UI thread and returns <c>null</c>.
    /// </summary>
    public static Bitmap? TryGetIcon(string? exePath) => TryGetIconCore(exePath, preferSmall: false);

    /// <summary>
    /// Returns a cached native 16x16 small icon on Windows (matching classic Details ListView
    /// <c>LVSIL_SMALL</c> glyphs such as <c>conhost.exe</c> and <c>ChsIME.exe</c>), falling back
    /// to <see cref="TryGetIcon"/> on non-Windows platforms.
    /// </summary>
    public static Bitmap? TryGetSmallIcon(string? exePath) =>
        OperatingSystem.IsWindows() ? TryGetIconCore(exePath, preferSmall: true) : TryGetIconCore(exePath, preferSmall: false);

    private static Bitmap? TryGetIconCore(string? exePath, bool preferSmall)
    {
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return null;
        }

        long nowMs = Environment.TickCount64;

        // Fast-path: exact raw path cache hit avoids Trim/IndexOf normalization on hot 1Hz ticks.
        string rawKey = preferSmall ? SmallIconKeyPrefix + exePath : exePath;
        if (Cache.TryGetValue(rawKey, out CacheEntry? directHit))
        {
            Volatile.Write(ref directHit.LastAccessMs, nowMs);
            return directHit.Bitmap;
        }

        string normalized = NormalizePathKey(exePath);
        if (string.IsNullOrEmpty(normalized))
        {
            return null;
        }

        string cacheKey = preferSmall ? SmallIconKeyPrefix + normalized : normalized;
        if (!ReferenceEquals(cacheKey, rawKey) && Cache.TryGetValue(cacheKey, out CacheEntry? normHit))
        {
            Volatile.Write(ref normHit.LastAccessMs, nowMs);
            return normHit.Bitmap;
        }

        if (NegativeCache.TryGetValue(cacheKey, out long negMs))
        {
            if (nowMs - negMs < NegativeCacheTtlMs)
            {
                return null;
            }

            NegativeCache.TryRemove(cacheKey, out _);
        }

        if (Cache.Count >= MaxCacheEntries)
        {
            EvictLeastRecentlyUsed(128);
        }

        if (InFlight.TryAdd(cacheKey, 0))
        {
            if (OperatingSystem.IsWindows())
            {
                EnsureWindowsStaWorker();
                if (!WindowsWorkQueue.TryAdd(cacheKey))
                {
                    InFlight.TryRemove(cacheKey, out _);
                }
            }
            else
            {
                _ = Task.Run(() => ExtractAndCache(cacheKey));
            }
        }

        return null;
    }

    internal static string NormalizePathKey(string rawPath)
    {
        string trimmed = rawPath.Trim().Trim('"');
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        if (OperatingSystem.IsWindows())
        {
            if (trimmed.Contains('%'))
            {
                trimmed = Environment.ExpandEnvironmentVariables(trimmed);
            }

            int search = 0;
            while (search < trimmed.Length)
            {
                int exeIdx = trimmed.IndexOf(".exe", search, StringComparison.OrdinalIgnoreCase);
                if (exeIdx <= 0)
                {
                    break;
                }

                int after = exeIdx + 4;
                if (after == trimmed.Length || char.IsWhiteSpace(trimmed[after]) || trimmed[after] == '"')
                {
                    trimmed = trimmed[..after];
                    break;
                }

                search = after;
            }
        }

        return trimmed;
    }

    private static void EvictLeastRecentlyUsed(int count)
    {
        var candidates = new List<(string Key, long LastMs)>(Cache.Count);
        foreach (KeyValuePair<string, CacheEntry> kv in Cache)
        {
            candidates.Add((kv.Key, Volatile.Read(ref kv.Value.LastAccessMs)));
        }

        candidates.Sort((a, b) => a.LastMs.CompareTo(b.LastMs));
        int limit = Math.Min(count, candidates.Count);
        for (int i = 0; i < limit; i++)
        {
            Cache.TryRemove(candidates[i].Key, out _);
        }
    }

    private static void ExtractAndCache(string cacheKey)
    {
        bool preferSmall = cacheKey.StartsWith(SmallIconKeyPrefix, StringComparison.Ordinal);
        string path = preferSmall ? cacheKey[SmallIconKeyPrefix.Length..] : cacheKey;
        Bitmap? bitmap = null;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                bitmap = ExtractWindowsIcon(path, preferSmall);
            }
            else if (OperatingSystem.IsMacOS())
            {
                bitmap = ExtractMacOsAppIcon(path);
            }
            else if (OperatingSystem.IsLinux())
            {
                bitmap = ExtractLinuxIcon(path);
            }
        }
        catch (Exception)
        {
            bitmap = null;
        }
        finally
        {
            long nowMs = Environment.TickCount64;
            if (bitmap is not null)
            {
                Cache.TryAdd(cacheKey, new CacheEntry(bitmap, nowMs));
                NegativeCache.TryRemove(cacheKey, out _);
                PendingNotifications.Enqueue(path);
                ScheduleBatchNotification();
            }
            else if (NegativeCache.Count < MaxNegativeCacheEntries)
            {
                NegativeCache[cacheKey] = nowMs;
            }

            InFlight.TryRemove(cacheKey, out _);
        }
    }

    private static void ScheduleBatchNotification()
    {
        if (Interlocked.CompareExchange(ref _flushScheduled, 1, 0) != 0)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            await Task.Delay(120).ConfigureAwait(false);
            var batch = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (PendingNotifications.TryDequeue(out string? key))
            {
                batch.Add(key);
            }

            Interlocked.Exchange(ref _flushScheduled, 0);
            if (batch.Count == 0)
            {
                return;
            }

            Dispatcher.UIThread.Post(
                () =>
                {
                    IconsBatchUpdated?.Invoke(batch);
                    IconsUpdated?.Invoke();
                },
                DispatcherPriority.Background);
        });
    }

    private static Bitmap CreateAvaloniaBitmapFromBgra(byte[] pixels, int width, int height)
    {
        // Detect whether Win32 DIB pixels are already premultiplied (all channels <= alpha when semi-transparent).
        bool hasPartialAlpha = false;
        bool exceedsAlpha = false;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            byte a = pixels[i + 3];
            if (a is > 0 and < 255)
            {
                hasPartialAlpha = true;
                if (pixels[i] > a || pixels[i + 1] > a || pixels[i + 2] > a)
                {
                    exceedsAlpha = true;
                    break;
                }
            }
        }

        AlphaFormat alphaFormat = hasPartialAlpha && !exceedsAlpha
            ? AlphaFormat.Premul
            : AlphaFormat.Unpremul;

        var wb = new WriteableBitmap(
            new PixelSize(width, height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            alphaFormat);
        using (ILockedFramebuffer fb = wb.Lock())
        {
            int rowBytes = width * 4;
            if (fb.RowBytes == rowBytes)
            {
                Marshal.Copy(pixels, 0, fb.Address, pixels.Length);
            }
            else
            {
                for (int y = 0; y < height; y++)
                {
                    Marshal.Copy(pixels, y * rowBytes, fb.Address + (y * fb.RowBytes), rowBytes);
                }
            }
        }

        return wb;
    }
}
