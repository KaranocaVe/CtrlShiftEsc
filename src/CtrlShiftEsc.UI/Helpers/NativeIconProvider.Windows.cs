using System.Buffers;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace CtrlShiftEsc.UI.Helpers;

public static partial class NativeIconProvider
{
    private const uint ShgfiIcon = 0x000000100;
    private const uint ShgfiLargeIcon = 0x000000000;
    private const uint ShgfiSmallIcon = 0x000000001;
    private const uint ShgsiIcon = 0x000000100;
    private const uint ShgsiLargeIcon = 0x000000000;
    private const uint SiidApplication = 2;
    private const uint DibRgbColors = 0;

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct ShFileInfoW
    {
        public nint hIcon;
        public int iIcon;
        public uint dwAttributes;
        public fixed char szDisplayName[260];
        public fixed char szTypeName[80];
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct ShStockIconInfo
    {
        public uint cbSize;
        public nint hIcon;
        public int iSysImageIndex;
        public int iIcon;
        public fixed char szPath[260];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public int fIcon;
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

    [LibraryImport("ole32.dll")]
    private static partial int OleInitialize(nint pvReserved);

    [LibraryImport("ole32.dll")]
    private static partial void OleUninitialize();

    [LibraryImport("shell32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial nint SHGetFileInfoW(
        string pszPath,
        uint dwFileAttributes,
        ref ShFileInfoW psfi,
        uint cbFileInfo,
        uint uFlags);

    [LibraryImport("shell32.dll")]
    private static unsafe partial int SHGetStockIconInfo(
        uint siid,
        uint uFlags,
        ref ShStockIconInfo psii);

    [LibraryImport("shell32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint ExtractIconExW(
        string lpszFile,
        int nIconIndex,
        out nint phiconLarge,
        out nint phiconSmall,
        uint nIcons);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint hIcon);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetIconInfo(nint hIcon, out IconInfo piconinfo);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint GetDC(nint hWnd);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial int ReleaseDC(nint hWnd, nint hDc);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial int GetObjectW(nint h, int c, out WinBitmap pv);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static unsafe partial int GetDIBits(
        nint hdc,
        nint hbm,
        uint start,
        uint cLines,
        byte* lpvBits,
        ref BitmapInfoHeader lpbmi,
        uint usage);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint ho);

    [SupportedOSPlatform("windows")]
    private static void EnsureWindowsStaWorker()
    {
        if (Interlocked.CompareExchange(ref _windowsWorkerStarted, 1, 0) != 0)
        {
            return;
        }

        var thread = new Thread(() =>
        {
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

    [SupportedOSPlatform("windows")]
    private static unsafe Bitmap? TryExtractWindowsStockApplicationIcon()
    {
        try
        {
            var info = new ShStockIconInfo
            {
                cbSize = (uint)sizeof(ShStockIconInfo),
            };
            if (SHGetStockIconInfo(SiidApplication, ShgsiIcon | ShgsiLargeIcon, ref info) == 0 && info.hIcon != 0)
            {
                return ConvertHIconToBitmapAndDestroy(info.hIcon);
            }
        }
        catch (Exception)
        {
            // Fall back to MIT vector DrawingImage
        }

        return null;
    }

    [SupportedOSPlatform("windows")]
    private static Bitmap? TryExtractWindowsTaskmgrResourceIcon(int iconIndex, bool preferSmall = false)
    {
        try
        {
            string sysDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
            string taskmgr = Path.Combine(sysDir, "Taskmgr.exe");
            if (!File.Exists(taskmgr))
            {
                return null;
            }

            uint extracted = ExtractIconExW(taskmgr, iconIndex, out nint hLarge, out nint hSmall, 1);
            if (extracted == 0)
            {
                return null;
            }

            if (preferSmall && hSmall != 0)
            {
                if (hLarge != 0)
                {
                    DestroyIcon(hLarge);
                }

                return ConvertHIconToBitmapAndDestroy(hSmall);
            }

            if (hLarge != 0)
            {
                if (hSmall != 0)
                {
                    DestroyIcon(hSmall);
                }

                return ConvertHIconToBitmapAndDestroy(hLarge);
            }

            if (hSmall != 0)
            {
                return ConvertHIconToBitmapAndDestroy(hSmall);
            }
        }
        catch (Exception)
        {
            // Fall back to MIT vector DrawingImage
        }

        return null;
    }

    [SupportedOSPlatform("windows")]
    private static Bitmap? ExtractWindowsIcon(string path, bool preferSmall = false)
    {
        // 1. Direct PE embedded icon first (crisp 16x16 small or 32x32 large Win32 icons).
        nint hIcon = 0;
        uint extracted = ExtractIconExW(path, 0, out nint hLarge, out nint hSmallTmp, 1);
        if (extracted > 0)
        {
            if (preferSmall && hSmallTmp != 0)
            {
                hIcon = hSmallTmp;
                if (hLarge != 0)
                {
                    DestroyIcon(hLarge);
                }
            }
            else if (hLarge != 0)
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

        // 2. Packaged UWP / SystemApps / WindowsApps with no embedded PE icon: match exact <Application Executable="...">.
        //    Skip on Details LVSIL_SMALL (preferSmall) because native Win11 Details renders stock .exe icons for Appx hosts.
        if (hIcon == 0 && !preferSmall &&
            (path.Contains(@"\SystemApps\", StringComparison.OrdinalIgnoreCase) ||
             path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)))
        {
            Bitmap? appxIcon = TryExtractAppxManifestIcon(path, preferSmall);
            if (appxIcon is not null)
            {
                return appxIcon;
            }
        }

        // 3. Fallback to STA SHGetFileInfoW (handles shell associations, .lnk shortcuts & restricted paths).
        if (hIcon == 0)
        {
            unsafe
            {
                var shfi = new ShFileInfoW();
                uint cb = (uint)sizeof(ShFileInfoW);
                uint primaryFlag = preferSmall ? ShgfiSmallIcon : ShgfiLargeIcon;
                uint fallbackFlag = preferSmall ? ShgfiLargeIcon : ShgfiSmallIcon;
                nint res = SHGetFileInfoW(path, 0, ref shfi, cb, ShgfiIcon | primaryFlag);
                if (res == 0 || shfi.hIcon == 0)
                {
                    res = SHGetFileInfoW(path, 0, ref shfi, cb, ShgfiIcon | fallbackFlag);
                }

                if (res != 0 && shfi.hIcon != 0)
                {
                    hIcon = shfi.hIcon;
                }
            }
        }

        return hIcon != 0 ? ConvertHIconToBitmapAndDestroy(hIcon) : null;
    }

    [SupportedOSPlatform("windows")]
    private static unsafe Bitmap? ConvertHIconToBitmapAndDestroy(nint hIcon)
    {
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

            if (GetObjectW(sourceBm, sizeof(WinBitmap), out WinBitmap bmp) == 0 ||
                bmp.bmWidth <= 0 || bmp.bmHeight <= 0 || bmp.bmWidth > 256 || bmp.bmHeight > 256)
            {
                return null;
            }

            int width = bmp.bmWidth;
            int height = hbmColor == 0 && bmp.bmHeight == bmp.bmWidth * 2 ? bmp.bmHeight / 2 : bmp.bmHeight;
            var pixels = new byte[width * height * 4];

            var bmi = new BitmapInfoHeader
            {
                biSize = (uint)sizeof(BitmapInfoHeader),
                biWidth = width,
                biHeight = -height,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0,
            };

            hdc = GetDC(0);
            if (hdc == 0)
            {
                return null;
            }

            if (hbmColor == 0)
            {
                var maskPixels = new byte[width * height * 2 * 4];
                var maskBmi = bmi with { biHeight = -(height * 2) };
                int maskLines;
                fixed (byte* pMask = maskPixels)
                {
                    maskLines = GetDIBits(hdc, hbmMask, 0, (uint)(height * 2), pMask, ref maskBmi, DibRgbColors);
                }

                if (maskLines == 0)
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

            int colorLines;
            fixed (byte* pPixels = pixels)
            {
                colorLines = GetDIBits(hdc, hbmColor, 0, (uint)height, pPixels, ref bmi, DibRgbColors);
            }

            if (colorLines == 0)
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
                int alphaMaskLines;
                fixed (byte* pMask = maskPixels)
                {
                    alphaMaskLines = GetDIBits(hdc, hbmMask, 0, (uint)height, pMask, ref maskBmi, DibRgbColors);
                }

                if (alphaMaskLines != 0)
                {
                    for (int i = 0; i < pixels.Length; i += 4)
                    {
                        bool transparent = maskPixels[i] > 127;
                        pixels[i + 3] = transparent ? (byte)0 : (byte)255;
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

            DestroyIcon(hIcon);
        }
    }

    [SupportedOSPlatform("windows")]
    private static Bitmap? TryExtractAppxManifestIcon(string exePath, bool preferSmall = false)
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
            // Headless SystemApps hosts like AppActions.exe ship only a blank VS "X" placeholder
            // Square44x44Logo in their manifest; native Win11 Task Manager shows the stock .exe icon.
            if (string.Equals(exeName, "AppActions.exe", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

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
                string[] preferredSuffixes = (_preferDarkTheme, preferSmall) switch
                {
                    (true, true) => [
                        ".targetsize-16_altform-unplated",
                        ".targetsize-24_altform-unplated",
                        ".targetsize-32_altform-unplated",
                        ".targetsize-16_altform-lightunplated",
                        ".targetsize-24_altform-lightunplated",
                        ".targetsize-32_altform-lightunplated",
                        ".targetsize-16",
                        ".targetsize-24",
                        ".targetsize-32",
                    ],
                    (false, true) => [
                        ".targetsize-16_altform-lightunplated",
                        ".targetsize-16_altform-unplated",
                        ".targetsize-24_altform-lightunplated",
                        ".targetsize-24_altform-unplated",
                        ".targetsize-32_altform-lightunplated",
                        ".targetsize-32_altform-unplated",
                        ".targetsize-16",
                        ".targetsize-24",
                        ".targetsize-32",
                    ],
                    (true, false) => [
                        ".targetsize-32_altform-unplated",
                        ".targetsize-24_altform-unplated",
                        ".targetsize-48_altform-unplated",
                        ".targetsize-32_altform-lightunplated",
                        ".targetsize-24_altform-lightunplated",
                        ".targetsize-48_altform-lightunplated",
                        ".targetsize-32",
                        ".targetsize-48",
                    ],
                    (false, false) => [
                        ".targetsize-32_altform-lightunplated",
                        ".targetsize-32_altform-unplated",
                        ".targetsize-24_altform-lightunplated",
                        ".targetsize-24_altform-unplated",
                        ".targetsize-48_altform-lightunplated",
                        ".targetsize-48_altform-unplated",
                        ".targetsize-32",
                        ".targetsize-48",
                    ],
                };

                foreach (string suffix in preferredSuffixes)
                {
                    string candidate = Path.Combine(assetDir, $"{stem}{suffix}{ext}");
                    if (File.Exists(candidate) && TryDecodeThemeVisibleBitmap(candidate) is { } bmp)
                    {
                        return bmp;
                    }
                }

                foreach (string f in Directory.EnumerateFiles(assetDir, $"{stem}*{ext}"))
                {
                    string fileName = Path.GetFileName(f);
                    if (fileName.Contains("contrast-", StringComparison.OrdinalIgnoreCase) ||
                        !fileName.Contains("unplated", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (TryDecodeThemeVisibleBitmap(f) is { } bmp)
                    {
                        return bmp;
                    }
                }
            }
        }
        catch (Exception)
        {
            // Manifest unreadable or malformed; fall through to standard Win32 icon extraction.
        }

        return null;
    }

    /// <summary>
    /// Decodes a packaged UWP PNG icon in a single pass and rejects pure-white unplated monochrome
    /// assets (e.g. Windows Suggestions / Toast hosts) in Light theme without double-decoding.
    /// </summary>
    private static Bitmap? TryDecodeThemeVisibleBitmap(string imagePath)
    {
        if (_preferDarkTheme)
        {
            using FileStream fs = File.OpenRead(imagePath);
            return new Bitmap(fs);
        }

        try
        {
            using SKBitmap? raw = SKBitmap.Decode(imagePath);
            if (raw is null || raw.Width <= 0 || raw.Height <= 0)
            {
                return null;
            }

            // Ensure BGRA8888 layout so we can inspect pixels directly with zero per-pixel P/Invoke
            // AND copy directly into a WriteableBitmap without decoding the PNG a second time.
            SKBitmap? converted = null;
            SKBitmap bgra = raw;
            if (raw.ColorType != SKColorType.Bgra8888)
            {
                converted = new SKBitmap(raw.Width, raw.Height, SKColorType.Bgra8888, raw.AlphaType);
                if (!raw.CopyTo(converted, SKColorType.Bgra8888))
                {
                    converted.Dispose();
                    using FileStream fs = File.OpenRead(imagePath);
                    return new Bitmap(fs);
                }

                bgra = converted;
            }

            try
            {
                ReadOnlySpan<byte> bytes = bgra.GetPixelSpan();
                bool visible = false;
                for (int i = 0; i + 3 < bytes.Length; i += 4)
                {
                    byte a = bytes[i + 3];
                    if (a >= 32)
                    {
                        int b = bytes[i];
                        int g = bytes[i + 1];
                        int r = bytes[i + 2];
                        // For premultiplied pixels, scale RGB back up to straight luma before thresholding
                        if (bgra.AlphaType == SKAlphaType.Premul && a < 255)
                        {
                            r = Math.Min(255, (r * 255) / a);
                            g = Math.Min(255, (g * 255) / a);
                            b = Math.Min(255, (b * 255) / a);
                        }

                        int luma = ((r * 299) + (g * 587) + (b * 114)) / 1000;
                        if (luma <= 228)
                        {
                            visible = true;
                            break;
                        }
                    }
                }

                if (!visible)
                {
                    return null;
                }

                AlphaFormat alphaFmt = bgra.AlphaType == SKAlphaType.Premul
                    ? AlphaFormat.Premul
                    : AlphaFormat.Unpremul;
                var wb = new WriteableBitmap(
                    new PixelSize(bgra.Width, bgra.Height),
                    new Vector(96, 96),
                    PixelFormat.Bgra8888,
                    alphaFmt);
                using (ILockedFramebuffer fb = wb.Lock())
                {
                    int srcStride = bgra.RowBytes;
                    int copyRowBytes = Math.Min(srcStride, fb.RowBytes);
                    nint srcPtr = bgra.GetPixels();
                    nint dstPtr = fb.Address;
                    byte[] rowBuf = ArrayPool<byte>.Shared.Rent(copyRowBytes);
                    try
                    {
                        for (int y = 0; y < bgra.Height; y++)
                        {
                            Marshal.Copy(srcPtr + (y * srcStride), rowBuf, 0, copyRowBytes);
                            Marshal.Copy(rowBuf, 0, dstPtr + (y * fb.RowBytes), copyRowBytes);
                        }
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(rowBuf);
                    }
                }

                return wb;
            }
            finally
            {
                converted?.Dispose();
            }
        }
        catch
        {
            using FileStream fs = File.OpenRead(imagePath);
            return new Bitmap(fs);
        }
    }
}
