using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using Avalonia.Media;
using Avalonia.Media.Fonts;
using SkiaSharp;

namespace CtrlShiftEsc.UI.Helpers;

/// <summary>
/// Lazy, zero-dependency Brotli-compressed embedded font collection registered under
/// <c>fonts:CtrlShiftEsc</c>. Stores all 5 Microsoft Selawik (OFL-1.1) Latin faces in
/// <c>cse-fonts-latin.pack.br</c> (~75 KB) and each regional Noto Sans CJK v2.004 derivative
/// (<c>CseUiSC</c>, <c>CseUiTC</c>, <c>CseUiJP</c>, <c>CseUiKR</c> Regular + Bold, OFL-1.1)
/// in its own per-language Brotli-11 pack (<c>cse-fonts-cjk-{sc,tc,jp,kr}.pack.br</c>).
/// Each pack is streamed directly into Skia's native memory on demand without retaining
/// managed <c>byte[]</c> copies or touching the Large Object Heap.
/// </summary>
public sealed class BundledFontCollection : FontCollectionBase
{
    public const string SchemePrefix = "fonts:CtrlShiftEsc#";
    public static readonly Uri CollectionKey = new("fonts:CtrlShiftEsc");

    private const string ResourcePrefix = "CtrlShiftEsc.UI.Assets.Fonts.";
    internal const string LatinPackFileName = "cse-fonts-latin.pack.br";
    internal const string CjkScPackFileName = "cse-fonts-cjk-sc.pack.br";
    internal const string CjkTcPackFileName = "cse-fonts-cjk-tc.pack.br";
    internal const string CjkJpPackFileName = "cse-fonts-cjk-jp.pack.br";
    internal const string CjkKrPackFileName = "cse-fonts-cjk-kr.pack.br";

    private static readonly ReadOnlyMemory<byte> PackMagic = "CSEF"u8.ToArray();

    // Diagnostics set tracking which embedded packs have been decompressed in this process (for tests).
    private static readonly ConcurrentDictionary<string, byte> DecompressedPacks = new(StringComparer.OrdinalIgnoreCase);

    // Track one BundledFontCollection per FontManager so FontManager.Dispose() never leaves a stale singleton.
    private static readonly Lock RegistrationLock = new();
    private static readonly ConditionalWeakTable<FontManager, BundledFontCollection> RegisteredManagers = new();

    private readonly Lock _instanceLock = new();
    private bool _latinFacesRegistered;
    private readonly HashSet<string> _registeredCjkFamilies = new(StringComparer.OrdinalIgnoreCase);

    private BundledFontCollection()
    {
    }

    /// <summary>
    /// Returns the <see cref="BundledFontCollection"/> registered on <see cref="FontManager.Current"/>,
    /// registering a fresh instance if needed.
    /// </summary>
    public static BundledFontCollection Instance => EnsureRegisteredAndGet();

    public override Uri Key => CollectionKey;

    internal static IReadOnlyCollection<string> GetDecompressedPacksSnapshot() =>
        DecompressedPacks.Keys.ToArray();

    internal static void ResetDecompressedPacksTrackingForTest() =>
        DecompressedPacks.Clear();

    /// <summary>
    /// Idempotently registers a <see cref="BundledFontCollection"/> on <see cref="FontManager.Current"/>.
    /// </summary>
    public static void EnsureRegistered()
    {
        try
        {
            _ = EnsureRegisteredAndGet();
        }
        catch (InvalidOperationException)
        {
            // FontManager not yet initialized; will register via AppBuilder.ConfigureFonts or retry.
        }
    }

    /// <summary>
    /// Registers a <see cref="BundledFontCollection"/> on <paramref name="fontManager"/> (called from
    /// <c>AppBuilder.ConfigureFonts</c>).
    /// </summary>
    public static void RegisterWith(FontManager fontManager)
    {
        lock (RegistrationLock)
        {
            if (RegisteredManagers.TryGetValue(fontManager, out _))
            {
                return;
            }

            var collection = new BundledFontCollection();
            fontManager.AddFontCollection(collection);
            RegisteredManagers.Add(fontManager, collection);
        }
    }

    private static BundledFontCollection EnsureRegisteredAndGet()
    {
        FontManager fm = FontManager.Current;
        lock (RegistrationLock)
        {
            if (RegisteredManagers.TryGetValue(fm, out BundledFontCollection? existing))
            {
                return existing;
            }

            var collection = new BundledFontCollection();
            fm.AddFontCollection(collection);
            RegisteredManagers.Add(fm, collection);
            return collection;
        }
    }

    public static string FamilyUri(string familyName) => SchemePrefix + familyName;

    public static string? GetBundledCjkFamilyForLanguage(string? langCode) => langCode switch
    {
        "zh-CN" => "CseUiSC",
        "zh-TW" => "CseUiTC",
        "ja-JP" => "CseUiJP",
        "ko-KR" => "CseUiKR",
        _ => null,
    };

    public static string? GetBundledCjkRegularEntryForLanguage(string? langCode) => langCode switch
    {
        "zh-CN" => "CseUiSC-Regular.otf",
        "zh-TW" => "CseUiTC-Regular.otf",
        "ja-JP" => "CseUiJP-Regular.otf",
        "ko-KR" => "CseUiKR-Regular.otf",
        _ => null,
    };

    internal static string? ResolvePackFileNameForFamily(string? familyName)
    {
        if (string.IsNullOrWhiteSpace(familyName))
        {
            return null;
        }

        if (string.Equals(familyName, "Selawik", StringComparison.OrdinalIgnoreCase))
        {
            return LatinPackFileName;
        }

        if (string.Equals(familyName, "CseUiSC", StringComparison.OrdinalIgnoreCase))
        {
            return CjkScPackFileName;
        }

        if (string.Equals(familyName, "CseUiTC", StringComparison.OrdinalIgnoreCase))
        {
            return CjkTcPackFileName;
        }

        if (string.Equals(familyName, "CseUiJP", StringComparison.OrdinalIgnoreCase))
        {
            return CjkJpPackFileName;
        }

        if (string.Equals(familyName, "CseUiKR", StringComparison.OrdinalIgnoreCase))
        {
            return CjkKrPackFileName;
        }

        return null;
    }

    internal static string? ResolvePackFileNameForEntry(string? entryName)
    {
        if (string.IsNullOrWhiteSpace(entryName))
        {
            return null;
        }

        if (entryName.StartsWith("selawk", StringComparison.OrdinalIgnoreCase))
        {
            return LatinPackFileName;
        }

        if (entryName.StartsWith("CseUiSC-", StringComparison.OrdinalIgnoreCase))
        {
            return CjkScPackFileName;
        }

        if (entryName.StartsWith("CseUiTC-", StringComparison.OrdinalIgnoreCase))
        {
            return CjkTcPackFileName;
        }

        if (entryName.StartsWith("CseUiJP-", StringComparison.OrdinalIgnoreCase))
        {
            return CjkJpPackFileName;
        }

        if (entryName.StartsWith("CseUiKR-", StringComparison.OrdinalIgnoreCase))
        {
            return CjkKrPackFileName;
        }

        return null;
    }

    public override bool TryGetGlyphTypeface(
        string familyName,
        FontStyle style,
        FontWeight weight,
        FontStretch stretch,
        [NotNullWhen(true)] out GlyphTypeface? glyphTypeface)
    {
        EnsureFamilyLoaded(familyName);
        return base.TryGetGlyphTypeface(familyName, style, weight, stretch, out glyphTypeface);
    }

    public override bool TryMatchCharacter(
        int codepoint,
        FontStyle style,
        FontWeight weight,
        FontStretch stretch,
        string? familyName,
        CultureInfo? culture,
        out Typeface match)
    {
        EnsureFamilyLoaded(familyName);
        return base.TryMatchCharacter(codepoint, style, weight, stretch, familyName, culture, out match);
    }

    public override bool TryGetFamilyTypefaces(
        string familyName,
        [NotNullWhen(true)] out IReadOnlyList<Typeface>? familyTypefaces)
    {
        EnsureFamilyLoaded(familyName);
        return base.TryGetFamilyTypefaces(familyName, out familyTypefaces);
    }

    /// <summary>
    /// Decompresses and returns raw font bytes for <paramref name="entryName"/> (e.g. <c>selawk.ttf</c>
    /// or <c>CseUiSC-Regular.otf</c>) from its per-region Brotli pack without retaining a global copy.
    /// </summary>
    public byte[]? TryGetRawFontBytes(string entryName) => TryGetRawFontBytesStatic(entryName);

    /// <summary>
    /// Static helper decompressing raw font bytes for <paramref name="entryName"/> on demand
    /// without retaining any process-wide managed <c>byte[]</c> cache.
    /// </summary>
    public static byte[]? TryGetRawFontBytesStatic(string entryName)
    {
        string? packFile = ResolvePackFileNameForEntry(entryName);
        if (packFile is null)
        {
            return null;
        }

        byte[]? found = null;
        StreamPackEntries(packFile, (name, entryStream, dataLen) =>
        {
            if (!string.Equals(name, entryName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            byte[] buffer = new byte[dataLen];
            entryStream.ReadExactly(buffer);
            found = buffer;
            return false; // Stop immediately once the target face is extracted.
        });

        return found;
    }

    /// <summary>
    /// Creates an <see cref="SKTypeface"/> by streaming directly from the per-region Brotli pack
    /// into Skia's native memory with zero managed LOH allocation and zero retained managed copies.
    /// </summary>
    public SKTypeface? TryCreateSkTypeface(string entryName) => TryCreateSkTypefaceStatic(entryName);

    public static SKTypeface? TryCreateSkTypefaceStatic(string entryName)
    {
        string? packFile = ResolvePackFileNameForEntry(entryName);
        if (packFile is null)
        {
            return null;
        }

        SKTypeface? typeface = null;
        StreamPackEntries(packFile, (name, entryStream, _) =>
        {
            if (!string.Equals(name, entryName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // SKTypeface.FromStream copies from the non-seekable BoundedReadStream into native
            // SkMemoryStream in 80 KB SOH chunks and immediately releases the managed wrapper.
            typeface = SKTypeface.FromStream(entryStream);
            return false;
        });

        return typeface;
    }

    /// <summary>
    /// Pre-loads the bundled family for <paramref name="familyName"/> into this collection if needed.
    /// </summary>
    public void EnsureFamilyLoaded(string? familyName)
    {
        if (string.IsNullOrWhiteSpace(familyName))
        {
            return;
        }

        if (string.Equals(familyName, "Selawik", StringComparison.OrdinalIgnoreCase))
        {
            EnsureLatinFacesRegistered();
            return;
        }

        if (familyName.StartsWith("CseUi", StringComparison.OrdinalIgnoreCase))
        {
            EnsureCjkFamilyRegistered(familyName);
        }
    }

    private void EnsureLatinFacesRegistered()
    {
        if (_latinFacesRegistered)
        {
            return;
        }

        lock (_instanceLock)
        {
            if (_latinFacesRegistered)
            {
                return;
            }

            bool loadedAny = false;
            StreamPackEntries(LatinPackFileName, (_, entryStream, _) =>
            {
                if (TryAddGlyphTypeface(entryStream, out _))
                {
                    loadedAny = true;
                }

                return true;
            });

            if (loadedAny)
            {
                _latinFacesRegistered = true;
            }
        }
    }

    private void EnsureCjkFamilyRegistered(string familyName)
    {
        string? packFile = ResolvePackFileNameForFamily(familyName);
        if (packFile is null)
        {
            return;
        }

        lock (_instanceLock)
        {
            if (_registeredCjkFamilies.Contains(familyName))
            {
                return;
            }

            string prefix = familyName + "-";
            bool loadedAny = false;
            StreamPackEntries(packFile, (entryName, entryStream, _) =>
            {
                if (entryName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                    TryAddGlyphTypeface(entryStream, out GlyphTypeface? _))
                {
                    loadedAny = true;
                }

                return true;
            });

            if (loadedAny)
            {
                _registeredCjkFamilies.Add(familyName);
            }
        }
    }

    /// <summary>
    /// Streams entries sequentially from a CSEF v1 Brotli-compressed embedded resource without
    /// buffering the entire decompressed pack in memory. Returning <see langword="false"/> from
    /// <paramref name="onEntry"/> stops decompression immediately.
    /// </summary>
    private static void StreamPackEntries(string packFileName, Func<string, Stream, int, bool> onEntry)
    {
        string resourceName = ResourcePrefix + packFileName;
        try
        {
            using Stream? compressed = typeof(BundledFontCollection).Assembly.GetManifestResourceStream(resourceName);
            if (compressed is null)
            {
                return;
            }

            DecompressedPacks.TryAdd(packFileName, 0);

            using var brotli = new BrotliStream(compressed, CompressionMode.Decompress);

            Span<byte> header = stackalloc byte[12];
            if (!TryReadExact(brotli, header) || !header[..4].SequenceEqual(PackMagic.Span))
            {
                return;
            }

            uint version = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(4, 4));
            if (version != 1)
            {
                return;
            }

            uint count = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(8, 4));
            Span<byte> entryHeader = stackalloc byte[6];

            for (uint i = 0; i < count; i++)
            {
                if (!TryReadExact(brotli, entryHeader))
                {
                    break;
                }

                ushort nameLen = BinaryPrimitives.ReadUInt16LittleEndian(entryHeader[..2]);
                uint dataLenU32 = BinaryPrimitives.ReadUInt32LittleEndian(entryHeader.Slice(2, 4));
                if (dataLenU32 > int.MaxValue)
                {
                    break;
                }

                int dataLen = (int)dataLenU32;
                byte[] rentedName = ArrayPool<byte>.Shared.Rent(nameLen);
                string entryName;
                try
                {
                    Span<byte> nameSpan = rentedName.AsSpan(0, nameLen);
                    if (!TryReadExact(brotli, nameSpan))
                    {
                        break;
                    }

                    entryName = Encoding.UTF8.GetString(nameSpan);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(rentedName);
                }

                using var bounded = new BoundedReadStream(brotli, dataLen);
                bool shouldContinue = onEntry(entryName, bounded, dataLen);
                if (!shouldContinue)
                {
                    break;
                }

                // If the consumer skipped or only partially read this entry, advance to the next header.
                if (!bounded.DrainRemaining())
                {
                    break;
                }
            }
        }
        catch (Exception)
        {
            // Fall back gracefully if embedded resources or Skia native libraries are unavailable.
        }
    }

    private static bool TryReadExact(Stream stream, Span<byte> destination)
    {
        int totalRead = 0;
        while (totalRead < destination.Length)
        {
            int n = stream.Read(destination[totalRead..]);
            if (n <= 0)
            {
                return false;
            }

            totalRead += n;
        }

        return true;
    }

    /// <summary>
    /// Non-seekable read-only window over an underlying sequential <see cref="Stream"/> that exposes
    /// exactly <c>length</c> bytes without buffering or closing the inner stream.
    /// </summary>
    private sealed class BoundedReadStream(Stream inner, int length) : Stream
    {
        private readonly Stream _inner = inner;
        private int _remaining = length;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_remaining <= 0 || buffer.IsEmpty)
            {
                return 0;
            }

            int toRead = Math.Min(buffer.Length, _remaining);
            int read = _inner.Read(buffer[..toRead]);
            _remaining -= read;
            return read;
        }

        public bool DrainRemaining()
        {
            if (_remaining <= 0)
            {
                return true;
            }

            byte[] scratch = ArrayPool<byte>.Shared.Rent(Math.Min(_remaining, 16 * 1024));
            try
            {
                while (_remaining > 0)
                {
                    int toRead = Math.Min(scratch.Length, _remaining);
                    int read = _inner.Read(scratch, 0, toRead);
                    if (read <= 0)
                    {
                        return false;
                    }

                    _remaining -= read;
                }

                return true;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(scratch);
            }
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
