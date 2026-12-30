using System.Buffers.Binary;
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
/// <c>cse-fonts-latin.pack.br</c> (~75 KB) and all 8 Noto Sans CJK v2.004 derivative
/// (<c>CseUiSC</c>, <c>CseUiTC</c>, <c>CseUiJP</c>, <c>CseUiKR</c> full Regular + Bold, OFL-1.1)
/// faces in a solid Brotli-11 pack <c>cse-fonts-cjk.pack.br</c> (~3.33 MB), decompressing each
/// pack once per process on demand only when a bundled family is actually requested.
/// </summary>
public sealed class BundledFontCollection : FontCollectionBase
{
    public const string SchemePrefix = "fonts:CtrlShiftEsc#";
    public static readonly Uri CollectionKey = new("fonts:CtrlShiftEsc");

    private const string LatinPackResourceName = "CtrlShiftEsc.UI.Assets.Fonts.cse-fonts-latin.pack.br";
    private const string CjkPackResourceName = "CtrlShiftEsc.UI.Assets.Fonts.cse-fonts-cjk.pack.br";
    private static readonly ReadOnlyMemory<byte> PackMagic = "CSEF"u8.ToArray();

    // Process-wide decompressed byte cache (shared across FontManager lifetimes / headless tests).
    private static readonly Lock PackLock = new();
    private static Dictionary<string, byte[]>? _latinEntries;
    private static Dictionary<string, byte[]>? _cjkEntries;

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
    /// Returns raw decompressed font bytes for <paramref name="entryName"/> (e.g. <c>selawk.ttf</c>
    /// or <c>CseUiSC-Regular.otf</c>) from the appropriate lazy Brotli pack.
    /// </summary>
    public byte[]? TryGetRawFontBytes(string entryName) => TryGetRawFontBytesStatic(entryName);

    /// <summary>
    /// Static helper returning raw decompressed font bytes without requiring an active <see cref="FontManager"/>.
    /// </summary>
    public static byte[]? TryGetRawFontBytesStatic(string entryName)
    {
        if (string.IsNullOrWhiteSpace(entryName))
        {
            return null;
        }

        if (entryName.StartsWith("selawk", StringComparison.OrdinalIgnoreCase))
        {
            Dictionary<string, byte[]> latin = EnsureLatinEntries();
            return latin.TryGetValue(entryName, out byte[]? bytes) ? bytes : null;
        }

        Dictionary<string, byte[]> cjk = EnsureCjkEntries();
        return cjk.TryGetValue(entryName, out byte[]? cjkBytes) ? cjkBytes : null;
    }

    /// <summary>
    /// Creates an <see cref="SKTypeface"/> directly from the cached decompressed bytes of
    /// <paramref name="entryName"/> for Skia chart rendering with zero duplicate disk assets.
    /// </summary>
    public SKTypeface? TryCreateSkTypeface(string entryName) => TryCreateSkTypefaceStatic(entryName);

    public static SKTypeface? TryCreateSkTypefaceStatic(string entryName)
    {
        byte[]? bytes = TryGetRawFontBytesStatic(entryName);
        if (bytes is null || bytes.Length == 0)
        {
            return null;
        }

        using var data = SKData.CreateCopy(bytes);
        return SKTypeface.FromData(data);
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

            Dictionary<string, byte[]> entries = EnsureLatinEntries();
            foreach (byte[] bytes in entries.Values)
            {
                using var ms = new MemoryStream(bytes, writable: false);
                TryAddGlyphTypeface(ms, out _);
            }

            _latinFacesRegistered = true;
        }
    }

    private void EnsureCjkFamilyRegistered(string familyName)
    {
        lock (_instanceLock)
        {
            if (_registeredCjkFamilies.Contains(familyName))
            {
                return;
            }

            Dictionary<string, byte[]> entries = EnsureCjkEntries();
            string prefix = familyName + "-";
            bool loadedAny = false;
            foreach (KeyValuePair<string, byte[]> kv in entries)
            {
                if (kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    using var ms = new MemoryStream(kv.Value, writable: false);
                    if (TryAddGlyphTypeface(ms, out _))
                    {
                        loadedAny = true;
                    }
                }
            }

            if (loadedAny)
            {
                _registeredCjkFamilies.Add(familyName);
            }
        }
    }

    private static Dictionary<string, byte[]> EnsureLatinEntries()
    {
        if (_latinEntries is { Count: > 0 } cached)
        {
            return cached;
        }

        lock (PackLock)
        {
            if (_latinEntries is { Count: > 0 } existing)
            {
                return existing;
            }

            Dictionary<string, byte[]> loaded = LoadPack(LatinPackResourceName);
            if (loaded.Count > 0)
            {
                _latinEntries = loaded;
            }

            return loaded;
        }
    }

    private static Dictionary<string, byte[]> EnsureCjkEntries()
    {
        if (_cjkEntries is { Count: > 0 } cached)
        {
            return cached;
        }

        lock (PackLock)
        {
            if (_cjkEntries is { Count: > 0 } existing)
            {
                return existing;
            }

            Dictionary<string, byte[]> loaded = LoadPack(CjkPackResourceName);
            if (loaded.Count > 0)
            {
                _cjkEntries = loaded;
            }

            return loaded;
        }
    }

    private static Dictionary<string, byte[]> LoadPack(string resourceName)
    {
        var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using Stream? compressed = typeof(BundledFontCollection).Assembly.GetManifestResourceStream(resourceName);
            if (compressed is null)
            {
                return result;
            }

            using var brotli = new BrotliStream(compressed, CompressionMode.Decompress);
            using var decompressed = new MemoryStream();
            brotli.CopyTo(decompressed);

            ReadOnlySpan<byte> buf = decompressed.GetBuffer().AsSpan(0, (int)decompressed.Length);
            if (buf.Length < 12 || !buf[..4].SequenceEqual(PackMagic.Span))
            {
                return result;
            }

            uint version = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(4, 4));
            if (version != 1)
            {
                return result;
            }

            uint count = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(8, 4));
            int offset = 12;
            for (uint i = 0; i < count; i++)
            {
                if (offset + 6 > buf.Length)
                {
                    break;
                }

                ushort nameLen = BinaryPrimitives.ReadUInt16LittleEndian(buf.Slice(offset, 2));
                uint dataLen = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(offset + 2, 4));
                offset += 6;

                if (offset + nameLen + dataLen > buf.Length)
                {
                    break;
                }

                string name = Encoding.UTF8.GetString(buf.Slice(offset, nameLen));
                offset += nameLen;

                byte[] payload = buf.Slice(offset, (int)dataLen).ToArray();
                offset += (int)dataLen;
                result[name] = payload;
            }
        }
        catch (Exception)
        {
            // Fall back gracefully if AssetLoader is unavailable in isolated unit tests.
        }

        return result;
    }
}
