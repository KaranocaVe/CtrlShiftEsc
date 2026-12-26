using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace CtrlShiftEsc.UI.Helpers;

/// <summary>
/// Cross-platform, bounded-memory, off-thread native application icon extractor.
/// - Windows: dedicated STA worker thread invoking Win32 <c>SHGetFileInfoW</c> + <c>ExtractIconExW</c>
///   + <c>GetDIBits</c> (32x32 BGRA, razor-sharp at 200% DPI and compatible with COM/MSIX shell handlers).
/// - macOS: pure-managed <c>.app</c> bundle <c>Info.plist</c> + <c>.icns</c> PNG chunk decoder.
/// - Linux: XDG icon theme (<c>hicolor</c> / <c>pixmaps</c>) PNG lookup by executable basename.
/// Never blocks the UI thread; missing or restricted executables return <c>null</c> so the UI falls
/// back to a crisp Fluent default executable glyph.
/// </summary>
public static class NativeIconProvider
{
    private const int MaxCacheEntries = 1024;
    private const int MaxNegativeCacheEntries = 2048;
    private static readonly long NegativeCacheTtlTicks = TimeSpan.FromSeconds(60).Ticks;
    private static readonly ConcurrentDictionary<string, Bitmap> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, long> NegativeCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, byte> InFlight = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentQueue<string> PendingNotifications = new();
    private static readonly BlockingCollection<string> WindowsWorkQueue = new(boundedCapacity: 512);
    private static int _windowsWorkerStarted;
    private static int _flushScheduled;

    /// <summary>
    /// Raised on the UI thread in coalesced batches whenever newly extracted icons enter the cache.
    /// </summary>
    public static event Action? IconsUpdated;

    /// <summary>
    /// Returns a cached native icon for <paramref name="exePath"/> immediately if present,
    /// or schedules asynchronous extraction off the UI thread and returns <c>null</c>.
    /// </summary>
    public static Bitmap? TryGetIcon(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return null;
        }

        string normalized = NormalizePathKey(exePath);
        if (string.IsNullOrEmpty(normalized))
        {
            return null;
        }

        if (Cache.TryGetValue(normalized, out Bitmap? cached))
        {
            return cached;
        }

        if (NegativeCache.TryGetValue(normalized, out long negTicks))
        {
            if (DateTime.UtcNow.Ticks - negTicks < NegativeCacheTtlTicks)
            {
                return null;
            }

            NegativeCache.TryRemove(normalized, out _);
        }

        if (Cache.Count >= MaxCacheEntries)
        {
            // Evict a batch of older entries rather than permanently freezing icon lookup.
            int evicted = 0;
            foreach (string key in Cache.Keys)
            {
                if (Cache.TryRemove(key, out _))
                {
                    evicted++;
                    if (evicted >= 128)
                    {
                        break;
                    }
                }
            }
        }

        if (InFlight.TryAdd(normalized, 0))
        {
            if (OperatingSystem.IsWindows())
            {
                EnsureWindowsStaWorker();
                if (!WindowsWorkQueue.TryAdd(normalized))
                {
                    InFlight.TryRemove(normalized, out _);
                }
            }
            else
            {
                _ = Task.Run(() => ExtractAndCache(normalized));
            }
        }

        return null;
    }

    [SupportedOSPlatform("windows")]
    private static void EnsureWindowsStaWorker()
    {
        if (Interlocked.CompareExchange(ref _windowsWorkerStarted, 1, 0) != 0)
        {
            return;
        }

        var thread = new Thread(() =>
        {
            // Shell icon handlers (SHGetFileInfoW) require STA COM initialization for shell/MSIX executables.
            _ = OleInitialize(0);
            try
            {
                foreach (string path in WindowsWorkQueue.GetConsumingEnumerable())
                {
                    ExtractAndCache(path);
                }
            }
            finally
            {
                OleUninitialize();
            }
        })
        {
            Name = "CtrlShiftEsc-WinIconSTA",
            IsBackground = true,
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private static string NormalizePathKey(string rawPath)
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

    private static void ExtractAndCache(string path)
    {
        Bitmap? bitmap = null;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                bitmap = ExtractWindowsIcon(path);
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
            if (bitmap is not null)
            {
                Cache.TryAdd(path, bitmap);
                NegativeCache.TryRemove(path, out _);
                PendingNotifications.Enqueue(path);
                ScheduleBatchNotification();
            }
            else if (NegativeCache.Count < MaxNegativeCacheEntries)
            {
                NegativeCache[path] = DateTime.UtcNow.Ticks;
            }

            InFlight.TryRemove(path, out _);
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
            while (PendingNotifications.TryDequeue(out _))
            {
            }

            Interlocked.Exchange(ref _flushScheduled, 0);
            Dispatcher.UIThread.Post(() => IconsUpdated?.Invoke(), DispatcherPriority.Background);
        });
    }

    // ==================== WINDOWS WIN32 ICON EXTRACTION ====================

    private const uint ShgfiIcon = 0x000000100;
    private const uint ShgfiLargeIcon = 0x000000000;
    private const uint ShgfiSmallIcon = 0x000000001;
    private const uint DibRgbColors = 0;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfoW
    {
        public nint hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public nint hbmMask;
        public nint hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinBitmap
    {
        public int bmType;
        public int bmWidth;
        public int bmHeight;
        public int bmWidthBytes;
        public ushort bmPlanes;
        public ushort bmBitsPixel;
        public nint bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [DllImport("ole32.dll")]
    private static extern int OleInitialize(nint pvReserved);

    [DllImport("ole32.dll")]
    private static extern void OleUninitialize();

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint SHGetFileInfoW(
        string pszPath,
        uint dwFileAttributes,
        ref ShFileInfoW psfi,
        uint cbFileInfo,
        uint uFlags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint ExtractIconExW(
        string lpszFile,
        int nIconIndex,
        out nint phiconLarge,
        out nint phiconSmall,
        uint nIcons);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint hIcon);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetIconInfo(nint hIcon, out IconInfo piconinfo);

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint hWnd, nint hDC);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int GetObjectW(nint hgdiobj, int cbBuffer, out WinBitmap lpvObject);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int GetDIBits(
        nint hdc,
        nint hbm,
        uint start,
        uint cLines,
        byte[] lpvBits,
        ref BitmapInfoHeader lpbmi,
        uint usage);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint ho);

    [SupportedOSPlatform("windows")]
    private static Bitmap? ExtractWindowsIcon(string path)
    {
        // 1. Try direct PE embedded icon FIRST (ExtractIconExW works reliably on explorer.exe, Taskmgr.exe,
        //    msedgewebview2.exe, Defender, Terminal, and Win32 binaries, returning crisp 32x32 icons).
        nint hIcon = 0;
        nint hSmallTmp = 0;
        uint extracted = ExtractIconExW(path, 0, out nint hLarge, out hSmallTmp, 1);
        if (extracted > 0)
        {
            if (hLarge != 0)
            {
                hIcon = hLarge;
                if (hSmallTmp != 0)
                {
                    DestroyIcon(hSmallTmp);
                }
            }
            else if (hSmallTmp != 0)
            {
                hIcon = hSmallTmp;
            }
        }

        // 2. For packaged UWP / SystemApps / WindowsApps executables with no embedded Win32 PE icon,
        //    resolve ONLY the matching <Application Executable="..."> VisualElements unplated PNG logo.
        if (hIcon == 0 &&
            (path.Contains(@"\SystemApps\", StringComparison.OrdinalIgnoreCase) ||
             path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)))
        {
            Bitmap? appxIcon = TryExtractAppxManifestIcon(path);
            if (appxIcon is not null)
            {
                return appxIcon;
            }
        }

        // 2. Fallback to STA SHGetFileInfoW (handles shell associations, .lnk shortcuts & restricted paths).
        if (hIcon == 0)
        {
            var shfi = new ShFileInfoW();
            uint cb = (uint)Marshal.SizeOf<ShFileInfoW>();
            nint res = SHGetFileInfoW(path, 0, ref shfi, cb, ShgfiIcon | ShgfiLargeIcon);
            if (res == 0 || shfi.hIcon == 0)
            {
                res = SHGetFileInfoW(path, 0, ref shfi, cb, ShgfiIcon | ShgfiSmallIcon);
            }

            if (res != 0 && shfi.hIcon != 0)
            {
                hIcon = shfi.hIcon;
            }
        }

        if (hIcon == 0)
        {
            return null;
        }

        nint hbmColor = 0;
        nint hbmMask = 0;
        nint hdc = 0;
        try
        {
            if (!GetIconInfo(hIcon, out IconInfo info))
            {
                return null;
            }

            hbmColor = info.hbmColor;
            hbmMask = info.hbmMask;

            nint sourceBm = hbmColor != 0 ? hbmColor : hbmMask;
            if (sourceBm == 0)
            {
                return null;
            }

            if (GetObjectW(sourceBm, Marshal.SizeOf<WinBitmap>(), out WinBitmap bmp) == 0 ||
                bmp.bmWidth <= 0 || bmp.bmHeight <= 0 || bmp.bmWidth > 256 || bmp.bmHeight > 256)
            {
                return null;
            }

            int width = bmp.bmWidth;
            int height = hbmColor == 0 && bmp.bmHeight == bmp.bmWidth * 2 ? bmp.bmHeight / 2 : bmp.bmHeight;
            var pixels = new byte[width * height * 4];

            var bmi = new BitmapInfoHeader
            {
                biSize = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                biWidth = width,
                biHeight = -height, // top-down DIB
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0, // BI_RGB
            };

            hdc = GetDC(0);
            if (hdc == 0)
            {
                return null;
            }

            if (hbmColor == 0)
            {
                // Monochrome icon: bottom half of hbmMask is XOR color, top half is AND transparency mask.
                var maskPixels = new byte[width * height * 2 * 4];
                var maskBmi = bmi with { biHeight = -(height * 2) };
                if (GetDIBits(hdc, hbmMask, 0, (uint)(height * 2), maskPixels, ref maskBmi, DibRgbColors) == 0)
                {
                    return null;
                }

                int halfBytes = width * height * 4;
                for (int i = 0; i < halfBytes; i += 4)
                {
                    bool transparent = maskPixels[i] > 127;
                    byte xorVal = maskPixels[halfBytes + i];
                    byte alpha = transparent ? (byte)0 : (byte)255;
                    pixels[i] = xorVal;
                    pixels[i + 1] = xorVal;
                    pixels[i + 2] = xorVal;
                    pixels[i + 3] = alpha;
                }

                return CreateAvaloniaBitmapFromBgra(pixels, width, height);
            }

            if (GetDIBits(hdc, hbmColor, 0, (uint)height, pixels, ref bmi, DibRgbColors) == 0)
            {
                return null;
            }

            bool hasAlpha = false;
            for (int i = 3; i < pixels.Length; i += 4)
            {
                if (pixels[i] != 0)
                {
                    hasAlpha = true;
                    break;
                }
            }

            if (!hasAlpha && hbmMask != 0)
            {
                var maskPixels = new byte[width * height * 4];
                var maskBmi = bmi;
                if (GetDIBits(hdc, hbmMask, 0, (uint)height, maskPixels, ref maskBmi, DibRgbColors) != 0)
                {
                    for (int i = 0; i < pixels.Length; i += 4)
                    {
                        pixels[i + 3] = maskPixels[i] == 0 ? (byte)0xFF : (byte)0x00;
                    }
                }
                else
                {
                    for (int i = 3; i < pixels.Length; i += 4)
                    {
                        pixels[i] = 0xFF;
                    }
                }
            }

            return CreateAvaloniaBitmapFromBgra(pixels, width, height);
        }
        finally
        {
            if (hdc != 0)
            {
                ReleaseDC(0, hdc);
            }

            if (hbmColor != 0)
            {
                DeleteObject(hbmColor);
            }

            if (hbmMask != 0)
            {
                DeleteObject(hbmMask);
            }

            if (hIcon != 0)
            {
                DestroyIcon(hIcon);
            }
        }
    }

    private static Bitmap CreateAvaloniaBitmapFromBgra(byte[] pixels, int width, int height)
    {
        var wb = new WriteableBitmap(
            new PixelSize(width, height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Unpremul);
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

    [SupportedOSPlatform("windows")]
    private static Bitmap? TryExtractAppxManifestIcon(string exePath)
    {
        try
        {
            string? dir = Path.GetDirectoryName(exePath);
            string? pkgRoot = null;
            for (int depth = 0; depth < 5 && !string.IsNullOrEmpty(dir); depth++)
            {
                string manifest = Path.Combine(dir, "AppxManifest.xml");
                if (File.Exists(manifest))
                {
                    pkgRoot = dir;
                    break;
                }

                dir = Path.GetDirectoryName(dir);
            }

            if (pkgRoot is null)
            {
                return null;
            }

            string exeName = Path.GetFileName(exePath);
            XDocument doc = XDocument.Load(Path.Combine(pkgRoot, "AppxManifest.xml"));
            string? relLogo = doc.Descendants()
                .Where(e => e.Name.LocalName == "Application")
                .Where(e =>
                {
                    string? execAttr = e.Attribute("Executable")?.Value;
                    return !string.IsNullOrWhiteSpace(execAttr) &&
                           string.Equals(Path.GetFileName(execAttr), exeName, StringComparison.OrdinalIgnoreCase);
                })
                .SelectMany(e => e.Descendants().Where(d => d.Name.LocalName == "VisualElements"))
                .Select(e => e.Attribute("Square44x44Logo")?.Value)
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

            if (string.IsNullOrWhiteSpace(relLogo))
            {
                return null;
            }

            string normalizedRel = relLogo.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
            string baseAsset = Path.Combine(pkgRoot, normalizedRel);
            string? assetDir = Path.GetDirectoryName(baseAsset);
            string stem = Path.GetFileNameWithoutExtension(baseAsset);
            string ext = Path.GetExtension(baseAsset);
            if (string.IsNullOrEmpty(ext))
            {
                ext = ".png";
            }

            if (!string.IsNullOrEmpty(assetDir) && Directory.Exists(assetDir))
            {
                string[] preferredSuffixes =
                [
                    ".targetsize-32_altform-lightunplated",
                    ".targetsize-32_altform-unplated",
                    ".targetsize-24_altform-lightunplated",
                    ".targetsize-24_altform-unplated",
                    ".targetsize-48_altform-lightunplated",
                    ".targetsize-48_altform-unplated",
                    ".targetsize-32",
                    ".targetsize-48",
                ];

                foreach (string suffix in preferredSuffixes)
                {
                    string candidate = Path.Combine(assetDir, $"{stem}{suffix}{ext}");
                    if (File.Exists(candidate))
                    {
                        using FileStream fs = File.OpenRead(candidate);
                        return new Bitmap(fs);
                    }
                }

                string? anyMatch = Directory.EnumerateFiles(assetDir, $"{stem}*{ext}")
                    .Where(f => !Path.GetFileName(f).Contains("contrast-", StringComparison.OrdinalIgnoreCase))
                    .FirstOrDefault(f => Path.GetFileName(f).Contains("unplated", StringComparison.OrdinalIgnoreCase));
                if (anyMatch is not null)
                {
                    using FileStream fs = File.OpenRead(anyMatch);
                    return new Bitmap(fs);
                }
            }
        }
        catch (Exception)
        {
            // Manifest unreadable or malformed; fall through to standard Win32 icon extraction.
        }

        return null;
    }

    // ==================== MACOS .APP .ICNS PNG CHUNK DECODER ====================

    private static Bitmap? ExtractMacOsAppIcon(string exePath)
    {
        int appIdx = exePath.IndexOf(".app/", StringComparison.OrdinalIgnoreCase);
        if (appIdx <= 0)
        {
            return null;
        }

        string appRoot = exePath[..(appIdx + 4)];
        string resourcesDir = Path.Combine(appRoot, "Contents", "Resources");
        if (!Directory.Exists(resourcesDir))
        {
            return null;
        }

        string? icnsPath = FindBundleIconPath(Path.Combine(appRoot, "Contents", "Info.plist"), resourcesDir);
        if (icnsPath is null || !File.Exists(icnsPath))
        {
            icnsPath = Directory.EnumerateFiles(resourcesDir, "*.icns").FirstOrDefault();
        }

        if (icnsPath is null || !File.Exists(icnsPath))
        {
            return null;
        }

        byte[] data = File.ReadAllBytes(icnsPath);
        if (data.Length < 16 ||
            data[0] != (byte)'i' || data[1] != (byte)'c' || data[2] != (byte)'n' || data[3] != (byte)'s')
        {
            return null;
        }

        byte[]? bestPng = null;
        int bestPriority = int.MaxValue;
        int offset = 8;
        while (offset + 8 <= data.Length)
        {
            string tag = System.Text.Encoding.ASCII.GetString(data, offset, 4);
            int chunkLen = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(offset + 4, 4));
            if (chunkLen < 8 || offset + chunkLen > data.Length)
            {
                break;
            }

            int payloadOff = offset + 8;
            int payloadLen = chunkLen - 8;
            if (payloadLen > 8 &&
                data[payloadOff] == 0x89 && data[payloadOff + 1] == 0x50 &&
                data[payloadOff + 2] == 0x4E && data[payloadOff + 3] == 0x47)
            {
                int prio = tag switch
                {
                    "ic11" or "icp5" => 0,
                    "ic12" or "icp6" => 1,
                    "ic07" or "ic13" => 2,
                    "ic08" => 3,
                    "ic09" or "ic14" => 4,
                    _ => 5,
                };
                if (prio < bestPriority)
                {
                    bestPriority = prio;
                    bestPng = data.AsSpan(payloadOff, payloadLen).ToArray();
                    if (prio == 0)
                    {
                        break;
                    }
                }
            }

            offset += chunkLen;
        }

        if (bestPng is null)
        {
            return null;
        }

        using var ms = new MemoryStream(bestPng, writable: false);
        return Bitmap.DecodeToWidth(ms, 32, BitmapInterpolationMode.MediumQuality);
    }

    private static string? FindBundleIconPath(string plistPath, string resourcesDir)
    {
        if (!File.Exists(plistPath))
        {
            return null;
        }

        try
        {
            XDocument doc;
            byte[] header = new byte[6];
            bool isBinaryPlist = false;
            using (FileStream fs = File.OpenRead(plistPath))
            {
                isBinaryPlist = fs.Read(header, 0, header.Length) == 6 &&
                                header[0] == (byte)'b' && header[1] == (byte)'p' && header[2] == (byte)'l';
            }

            if (isBinaryPlist)
            {
                using var proc = new System.Diagnostics.Process
                {
                    StartInfo = new System.Diagnostics.ProcessStartInfo("/usr/bin/plutil")
                    {
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                    },
                };
                proc.StartInfo.ArgumentList.Add("-convert");
                proc.StartInfo.ArgumentList.Add("xml1");
                proc.StartInfo.ArgumentList.Add("-o");
                proc.StartInfo.ArgumentList.Add("-");
                proc.StartInfo.ArgumentList.Add(plistPath);
                if (!proc.Start())
                {
                    return null;
                }

                string xml = proc.StandardOutput.ReadToEnd();
                if (!proc.WaitForExit(1500) || proc.ExitCode != 0 || string.IsNullOrWhiteSpace(xml))
                {
                    return null;
                }

                doc = XDocument.Parse(xml);
            }
            else
            {
                doc = XDocument.Load(plistPath);
            }
            XElement? dict = doc.Root?.Element("dict");
            if (dict is null)
            {
                return null;
            }

            bool nextIsIcon = false;
            foreach (XElement child in dict.Elements())
            {
                if (child.Name == "key")
                {
                    nextIsIcon = string.Equals(child.Value, "CFBundleIconFile", StringComparison.Ordinal);
                }
                else if (nextIsIcon && child.Name == "string")
                {
                    string name = child.Value.Trim();
                    if (!name.EndsWith(".icns", StringComparison.OrdinalIgnoreCase))
                    {
                        name += ".icns";
                    }

                    return Path.Combine(resourcesDir, name);
                }
                else
                {
                    nextIsIcon = false;
                }
            }
        }
        catch (Exception)
        {
            return null;
        }

        return null;
    }

    // ==================== LINUX XDG ICON LOOKUP ====================

    private static readonly string[] LinuxIconDirs =
    [
        "/usr/share/icons/hicolor/32x32/apps",
        "/usr/share/icons/hicolor/48x48/apps",
        "/usr/share/icons/hicolor/64x64/apps",
        "/usr/share/pixmaps",
    ];

    private static Bitmap? ExtractLinuxIcon(string exePath)
    {
        string baseName = Path.GetFileName(exePath).ToLowerInvariant();
        if (string.IsNullOrEmpty(baseName))
        {
            return null;
        }

        foreach (string dir in LinuxIconDirs)
        {
            string png = Path.Combine(dir, $"{baseName}.png");
            if (File.Exists(png))
            {
                using FileStream fs = File.OpenRead(png);
                return Bitmap.DecodeToWidth(fs, 32, BitmapInterpolationMode.MediumQuality);
            }
        }

        return null;
    }
}
