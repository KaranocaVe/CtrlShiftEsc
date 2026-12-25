using System.Reflection;
using System.Runtime.InteropServices;

namespace CtrlShiftEsc.Managed.Interop;

/// <summary>
/// Cross-platform native library resolver for <c>ctrlshiftesc_core</c>, searching the application
/// base directory and <c>runtimes/{win|osx|linux}-{x64|arm64}/native/</c> before falling back to
/// OS default loader paths.
/// </summary>
internal static class NativeLibraryResolver
{
    private const string LibraryName = "ctrlshiftesc_core";
    private static int _registered;

    internal static void EnsureRegistered()
    {
        if (Interlocked.Exchange(ref _registered, 1) != 0)
        {
            return;
        }

        NativeLibrary.SetDllImportResolver(typeof(NativeMethods).Assembly, Resolve);
    }

    private static nint Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, LibraryName, StringComparison.Ordinal))
        {
            return 0;
        }

        var fileName = GetPlatformLibraryFileName();
        var rid = GetRuntimeIdentifier();

        foreach (var root in EnumerateSearchRoots(assembly))
        {
            var directPath = Path.Combine(root, fileName);
            if (File.Exists(directPath) && NativeLibrary.TryLoad(directPath, out var directHandle))
            {
                return directHandle;
            }

            if (rid is not null)
            {
                var ridPath = Path.Combine(root, "runtimes", rid, "native", fileName);
                if (File.Exists(ridPath) && NativeLibrary.TryLoad(ridPath, out var ridHandle))
                {
                    return ridHandle;
                }
            }
        }

        if (NativeLibrary.TryLoad(libraryName, assembly, searchPath, out var defaultHandle))
        {
            return defaultHandle;
        }

        return 0;
    }

    private static IEnumerable<string> EnumerateSearchRoots(Assembly assembly)
    {
        var baseDir = AppContext.BaseDirectory;
        if (!string.IsNullOrEmpty(baseDir))
        {
            yield return baseDir;
        }

        var assemblyLocation = assembly.Location;
        if (!string.IsNullOrEmpty(assemblyLocation))
        {
            var asmDir = Path.GetDirectoryName(assemblyLocation);
            if (!string.IsNullOrEmpty(asmDir) &&
                !string.Equals(asmDir, baseDir?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.Ordinal))
            {
                yield return asmDir;
            }
        }
    }

    private static string GetPlatformLibraryFileName()
    {
        if (OperatingSystem.IsWindows())
        {
            return $"{LibraryName}.dll";
        }

        if (OperatingSystem.IsMacOS())
        {
            return $"lib{LibraryName}.dylib";
        }

        return $"lib{LibraryName}.so";
    }

    private static string? GetRuntimeIdentifier()
    {
        var os = OperatingSystem.IsWindows()
            ? "win"
            : OperatingSystem.IsMacOS()
                ? "osx"
                : OperatingSystem.IsLinux()
                    ? "linux"
                    : null;

        if (os is null)
        {
            return null;
        }

        var arch = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            _ => null,
        };

        return arch is null ? null : $"{os}-{arch}";
    }
}

internal static unsafe partial class NativeMethods
{
    static NativeMethods()
    {
        NativeLibraryResolver.EnsureRegistered();
    }
}
