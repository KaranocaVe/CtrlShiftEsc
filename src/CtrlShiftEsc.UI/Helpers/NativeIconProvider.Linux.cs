using Avalonia.Media.Imaging;

namespace CtrlShiftEsc.UI.Helpers;

public static partial class NativeIconProvider
{
    private static readonly Lazy<Dictionary<string, string>> LinuxIconIndex = new(BuildLinuxIconIndex);

    private static Dictionary<string, string> BuildLinuxIconIndex()
    {
        var index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var roots = new List<string>();

        string? home = Environment.GetEnvironmentVariable("HOME");
        if (!string.IsNullOrWhiteSpace(home))
        {
            roots.Add(Path.Combine(home, ".local", "share", "icons"));
        }

        string xdgDirs = Environment.GetEnvironmentVariable("XDG_DATA_DIRS") ?? "/usr/local/share:/usr/share";
        foreach (string dir in xdgDirs.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            roots.Add(Path.Combine(dir, "icons"));
            roots.Add(Path.Combine(dir, "pixmaps"));
        }

        string[] subdirs =
        [
            "hicolor/32x32/apps",
            "hicolor/48x48/apps",
            "hicolor/24x24/apps",
            "hicolor/64x64/apps",
            "Adwaita/32x32/apps",
            "breeze/apps/32",
            string.Empty,
        ];

        foreach (string root in roots)
        {
            foreach (string sub in subdirs)
            {
                string scanDir = string.IsNullOrEmpty(sub) ? root : Path.Combine(root, sub);
                if (!Directory.Exists(scanDir))
                {
                    continue;
                }

                try
                {
                    foreach (string file in Directory.EnumerateFiles(scanDir, "*.png"))
                    {
                        string key = Path.GetFileNameWithoutExtension(file);
                        index.TryAdd(key, file);
                    }
                }
                catch (Exception)
                {
                    // Skip unreadable icon directories.
                }
            }
        }

        return index;
    }

    private static Bitmap? ExtractLinuxIcon(string exePath)
    {
        string baseName = Path.GetFileName(exePath);
        if (string.IsNullOrEmpty(baseName))
        {
            return null;
        }

        if (LinuxIconIndex.Value.TryGetValue(baseName, out string? pngPath) && File.Exists(pngPath))
        {
            using FileStream fs = File.OpenRead(pngPath);
            return Bitmap.DecodeToWidth(fs, 32, BitmapInterpolationMode.MediumQuality);
        }

        return null;
    }
}
