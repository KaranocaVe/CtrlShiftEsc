using System.Buffers.Binary;
using System.Text;
using System.Xml.Linq;
using Avalonia.Media.Imaging;

namespace CtrlShiftEsc.UI.Helpers;

public static partial class NativeIconProvider
{
    private static Bitmap? ExtractMacOsAppIcon(string exePath)
    {
        string appRoot;
        if (exePath.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
        {
            appRoot = exePath;
        }
        else
        {
            int appIdx = exePath.IndexOf(".app/", StringComparison.OrdinalIgnoreCase);
            if (appIdx <= 0)
            {
                return null;
            }

            appRoot = exePath[..(appIdx + 4)];
        }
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

        return DecodeBestIcnsPngStreamed(icnsPath);
    }

    /// <summary>
    /// Streams only the 8-byte chunk headers of a macOS <c>.icns</c> container and reads only the
    /// winning 32–128px PNG payload (avoiding multi-megabyte full-file reads for Retina icon sets).
    /// </summary>
    internal static Bitmap? DecodeBestIcnsPngStreamed(string icnsPath)
    {
        using FileStream fs = File.OpenRead(icnsPath);
        long fileLen = fs.Length;
        if (fileLen < 16)
        {
            return null;
        }

        Span<byte> hdr = stackalloc byte[8];
        if (fs.Read(hdr) != 8 ||
            hdr[0] != (byte)'i' || hdr[1] != (byte)'c' || hdr[2] != (byte)'n' || hdr[3] != (byte)'s')
        {
            return null;
        }

        long bestOffset = -1;
        int bestLen = 0;
        int bestPriority = int.MaxValue;
        Span<byte> sig = stackalloc byte[4];

        long pos = 8;
        while (pos + 8 <= fileLen)
        {
            fs.Position = pos;
            if (fs.Read(hdr) != 8)
            {
                break;
            }

            int chunkLen = BinaryPrimitives.ReadInt32BigEndian(hdr[4..8]);
            if (chunkLen < 8 || pos + chunkLen > fileLen)
            {
                break;
            }

            int payloadLen = chunkLen - 8;
            if (payloadLen > 8 && fs.Read(sig) == 4 &&
                sig[0] == 0x89 && sig[1] == 0x50 && sig[2] == 0x4E && sig[3] == 0x47)
            {
                int prio = GetIcnsChunkPriority(hdr[0..4]);
                if (prio < bestPriority)
                {
                    bestPriority = prio;
                    bestOffset = pos + 8;
                    bestLen = payloadLen;
                    if (prio == 0)
                    {
                        break;
                    }
                }
            }

            pos += chunkLen;
        }

        if (bestOffset < 0 || bestLen <= 0 || bestLen > 8 * 1024 * 1024)
        {
            return null;
        }

        byte[] pngBytes = new byte[bestLen];
        fs.Position = bestOffset;
        int readTotal = 0;
        while (readTotal < bestLen)
        {
            int n = fs.Read(pngBytes, readTotal, bestLen - readTotal);
            if (n <= 0)
            {
                return null;
            }

            readTotal += n;
        }

        using var ms = new MemoryStream(pngBytes, writable: false);
        return Bitmap.DecodeToWidth(ms, 32, BitmapInterpolationMode.MediumQuality);
    }

    internal static int GetIcnsChunkPriority(ReadOnlySpan<byte> tag)
    {
        if (tag[0] == (byte)'i' && tag[1] == (byte)'c')
        {
            if ((tag[2] == (byte)'1' && tag[3] == (byte)'1') || (tag[2] == (byte)'p' && tag[3] == (byte)'5'))
            {
                return 0; // 32px / 32@2x
            }

            if ((tag[2] == (byte)'1' && tag[3] == (byte)'2') || (tag[2] == (byte)'p' && tag[3] == (byte)'6'))
            {
                return 1; // 64px / 64@2x
            }

            if ((tag[2] == (byte)'0' && tag[3] == (byte)'7') || (tag[2] == (byte)'1' && tag[3] == (byte)'3'))
            {
                return 2; // 128px
            }

            if (tag[2] == (byte)'0' && tag[3] == (byte)'8')
            {
                return 3; // 256px
            }

            if ((tag[2] == (byte)'0' && tag[3] == (byte)'9') || (tag[2] == (byte)'1' && tag[3] == (byte)'4'))
            {
                return 4; // 512px
            }
        }

        return 5;
    }

    private static string? FindBundleIconPath(string plistPath, string resourcesDir)
    {
        if (!File.Exists(plistPath))
        {
            return null;
        }

        try
        {
            byte[] data = File.ReadAllBytes(plistPath);
            string? iconName = data.Length >= 40 &&
                               data[0] == (byte)'b' && data[1] == (byte)'p' && data[2] == (byte)'l' &&
                               data[3] == (byte)'i' && data[4] == (byte)'s' && data[5] == (byte)'t'
                ? TryReadBinaryPlistTopLevelString(data, "CFBundleIconFile")
                  ?? TryReadBinaryPlistTopLevelString(data, "CFBundleIconName")
                : TryReadXmlPlistIconName(data);

            if (string.IsNullOrWhiteSpace(iconName))
            {
                return null;
            }

            iconName = iconName.Trim();
            if (!iconName.EndsWith(".icns", StringComparison.OrdinalIgnoreCase))
            {
                iconName += ".icns";
            }

            return Path.Combine(resourcesDir, iconName);
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static string? TryReadXmlPlistIconName(byte[] xmlBytes)
    {
        using var ms = new MemoryStream(xmlBytes, writable: false);
        XDocument doc = XDocument.Load(ms);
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
                nextIsIcon = string.Equals(child.Value, "CFBundleIconFile", StringComparison.Ordinal) ||
                             string.Equals(child.Value, "CFBundleIconName", StringComparison.Ordinal);
            }
            else if (nextIsIcon && child.Name == "string")
            {
                return child.Value;
            }
            else
            {
                nextIsIcon = false;
            }
        }

        return null;
    }

    /// <summary>
    /// Minimal pure-managed Apple <c>bplist00</c> top-level dictionary string reader (eliminates
    /// spawning <c>/usr/bin/plutil</c> subprocesses on every app icon probe).
    /// </summary>
    internal static string? TryReadBinaryPlistTopLevelString(byte[] data, string targetKey)
    {
        if (data.Length < 40)
        {
            return null;
        }

        int trailer = data.Length - 32;
        int offsetIntSize = data[trailer + 6];
        int objectRefSize = data[trailer + 7];
        long numObjects = BinaryPrimitives.ReadInt64BigEndian(data.AsSpan(trailer + 8, 8));
        long topObject = BinaryPrimitives.ReadInt64BigEndian(data.AsSpan(trailer + 16, 8));
        long offsetTableOffset = BinaryPrimitives.ReadInt64BigEndian(data.AsSpan(trailer + 24, 8));

        if (offsetIntSize is < 1 or > 8 || objectRefSize is < 1 or > 8 ||
            numObjects <= 0 || numObjects > 100_000 ||
            topObject < 0 || topObject >= numObjects ||
            offsetTableOffset < 8 || offsetTableOffset + (numObjects * offsetIntSize) > trailer)
        {
            return null;
        }

        long GetObjOffset(long idx)
        {
            long pos = offsetTableOffset + (idx * offsetIntSize);
            return (long)ReadBigEndianUInt(data, (int)pos, offsetIntSize);
        }

        long rootOff = GetObjOffset(topObject);
        if (rootOff < 8 || rootOff >= offsetTableOffset)
        {
            return null;
        }

        byte rootMarker = data[rootOff];
        if ((rootMarker & 0xF0) != 0xD0)
        {
            return null; // top object is not a dict
        }

        int posAfterHeader = (int)rootOff + 1;
        int entryCount = ReadCount(data, rootMarker & 0x0F, ref posAfterHeader);
        if (entryCount <= 0 || entryCount > 4096)
        {
            return null;
        }

        long keysStart = posAfterHeader;
        long valsStart = keysStart + ((long)entryCount * objectRefSize);
        if (valsStart + ((long)entryCount * objectRefSize) > offsetTableOffset)
        {
            return null;
        }

        for (int i = 0; i < entryCount; i++)
        {
            long keyRef = (long)ReadBigEndianUInt(data, (int)(keysStart + ((long)i * objectRefSize)), objectRefSize);
            if (keyRef < 0 || keyRef >= numObjects)
            {
                continue;
            }

            string? keyStr = ReadPlistString(data, GetObjOffset(keyRef), offsetTableOffset);
            if (!string.Equals(keyStr, targetKey, StringComparison.Ordinal))
            {
                continue;
            }

            long valRef = (long)ReadBigEndianUInt(data, (int)(valsStart + ((long)i * objectRefSize)), objectRefSize);
            if (valRef >= 0 && valRef < numObjects)
            {
                return ReadPlistString(data, GetObjOffset(valRef), offsetTableOffset);
            }
        }

        return null;
    }

    private static string? ReadPlistString(byte[] data, long objOff, long limit)
    {
        if (objOff < 8 || objOff >= limit)
        {
            return null;
        }

        byte marker = data[objOff];
        int type = marker & 0xF0;
        int pos = (int)objOff + 1;
        int len = ReadCount(data, marker & 0x0F, ref pos);
        if (len < 0)
        {
            return null;
        }

        if (type == 0x50) // ASCII string
        {
            if (pos + len > limit)
            {
                return null;
            }

            return Encoding.ASCII.GetString(data, pos, len);
        }

        if (type == 0x60) // UTF-16BE string
        {
            int byteLen = len * 2;
            if (pos + byteLen > limit)
            {
                return null;
            }

            return Encoding.BigEndianUnicode.GetString(data, pos, byteLen);
        }

        return null;
    }

    private static int ReadCount(byte[] data, int nibble, ref int pos)
    {
        if (nibble != 0x0F)
        {
            return nibble;
        }

        if (pos >= data.Length)
        {
            return -1;
        }

        byte intMarker = data[pos++];
        if ((intMarker & 0xF0) != 0x10)
        {
            return -1;
        }

        int byteCount = 1 << (intMarker & 0x0F);
        if (byteCount is < 1 or > 8 || pos + byteCount > data.Length)
        {
            return -1;
        }

        ulong val = ReadBigEndianUInt(data, pos, byteCount);
        pos += byteCount;
        return val <= int.MaxValue ? (int)val : -1;
    }

    private static ulong ReadBigEndianUInt(byte[] data, int offset, int size)
    {
        ulong result = 0;
        for (int i = 0; i < size; i++)
        {
            result = (result << 8) | data[offset + i];
        }

        return result;
    }
}
