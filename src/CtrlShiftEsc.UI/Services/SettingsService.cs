using System.Text.Json;
using System.Text.Json.Serialization;

namespace CtrlShiftEsc.UI.Services;

public enum UpdateSpeedOption
{
    High,
    Normal,
    Low,
    Paused,
}

public enum AppThemeOption
{
    System,
    Light,
    Dark,
}

public enum RowDensityOption
{
    Default,
    Compact,
}

public enum HeatmapPaletteOption
{
    ClassicAmber,
    SystemAccent,
}

public enum WindowChromeStyleOption
{
    Windows11,
    Native,
}

public sealed class WindowBoundsSettings
{
    public int X { get; set; } = 120;
    public int Y { get; set; } = 80;
    public double Width { get; set; } = 1180;
    public double Height { get; set; } = 740;
    public bool Maximized { get; set; }
    public bool HasCustomBounds { get; set; }
}

public sealed class AppSettings
{
    public const int CurrentSchemaVersion = 2;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string DefaultStartPage { get; set; } = "processes";
    public UpdateSpeedOption UpdateSpeed { get; set; } = UpdateSpeedOption.Normal;
    public bool AlwaysOnTop { get; set; }
    public bool MinimizeOnUse { get; set; }
    public bool HideWhenMinimized { get; set; }
    public AppThemeOption Theme { get; set; } = AppThemeOption.System;
    public string Language { get; set; } = "system";
    public RowDensityOption Density { get; set; } = RowDensityOption.Default;
    public HeatmapPaletteOption HeatmapPalette { get; set; } = HeatmapPaletteOption.SystemAccent;
    public WindowChromeStyleOption WindowChromeStyle { get; set; } = WindowChromeStyleOption.Windows11;
    public bool ShowFullAccountName { get; set; }
    public bool ShowHistoryForAllProcesses { get; set; }
    public bool ConfirmEndCriticalProcess { get; set; } = true;
    public bool ConfirmEfficiencyMode { get; set; } = true;
    public bool GroupProcessesByType { get; set; } = true;
    public bool ShowMemoryAsPercent { get; set; }
    public bool ShowDiskAsPercent { get; set; }
    public bool ShowNetworkAsPercent { get; set; }
    public bool CpuShowLogicalProcessors { get; set; }
    public bool CpuShowKernelTimes { get; set; }
    public bool HidePerformanceSidebarGraphs { get; set; }
    public bool NavPaneExpanded { get; set; } = true;
    public string LogLevel { get; set; } = "Warn";
    public WindowBoundsSettings WindowBounds { get; set; } = new();
    public List<string> RunMruHistory { get; set; } = [];

    public TimeSpan GetRefreshInterval() => UpdateSpeed switch
    {
        UpdateSpeedOption.High => TimeSpan.FromMilliseconds(500),
        UpdateSpeedOption.Normal => TimeSpan.FromMilliseconds(1000),
        UpdateSpeedOption.Low => TimeSpan.FromMilliseconds(4000),
        UpdateSpeedOption.Paused => Timeout.InfiniteTimeSpan,
        _ => TimeSpan.FromMilliseconds(1000),
    };
}

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly string _settingsPath;

    public SettingsService(string? customDirectory = null)
    {
        string dir = customDirectory ?? GetDefaultConfigDirectory();
        Directory.CreateDirectory(dir);
        _settingsPath = Path.Combine(dir, "settings.json");
        Current = LoadOrDefault();
    }

    public AppSettings Current { get; private set; }

    public string SettingsPath => _settingsPath;

    public event EventHandler<AppSettings>? SettingsChanged;

    public static string GetDefaultConfigDirectory()
    {
        if (OperatingSystem.IsMacOS())
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Library",
                "Application Support",
                "CtrlShiftEsc");
        }

        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "CtrlShiftEsc");
        }

        string? xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        string baseDir = !string.IsNullOrWhiteSpace(xdg)
            ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return Path.Combine(baseDir, "ctrlshiftesc");
    }

    public static string GetDefaultDataDirectory()
    {
        if (OperatingSystem.IsMacOS())
        {
            return GetDefaultConfigDirectory();
        }

        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CtrlShiftEsc");
        }

        string? xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        string baseDir = !string.IsNullOrWhiteSpace(xdg)
            ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        return Path.Combine(baseDir, "ctrlshiftesc");
    }

    public AppSettings LoadOrDefault()
    {
        if (!File.Exists(_settingsPath))
        {
            return new AppSettings();
        }

        try
        {
            string raw = File.ReadAllText(_settingsPath);
            AppSettings? parsed = JsonSerializer.Deserialize<AppSettings>(raw, JsonOptions);
            if (parsed is null)
            {
                return new AppSettings();
            }

            bool migrated = false;
            if (parsed.SchemaVersion < AppSettings.CurrentSchemaVersion)
            {
                string backup = Path.Combine(
                    Path.GetDirectoryName(_settingsPath) ?? ".",
                    $"settings.v{parsed.SchemaVersion}.bak.json");
                File.Copy(_settingsPath, backup, overwrite: true);

                if (parsed.SchemaVersion < 2)
                {
                    if (parsed.HeatmapPalette == HeatmapPaletteOption.ClassicAmber)
                    {
                        parsed.HeatmapPalette = HeatmapPaletteOption.SystemAccent;
                    }

                    parsed.NavPaneExpanded = true;
                }

                parsed.SchemaVersion = AppSettings.CurrentSchemaVersion;
                migrated = true;
            }

            parsed.WindowBounds ??= new WindowBoundsSettings();
            parsed.RunMruHistory ??= [];

            if (migrated)
            {
                try
                {
                    PersistSettings(parsed);
                }
                catch (Exception)
                {
                    // Best-effort persistence of migrated settings; in-memory values remain valid.
                }
            }

            return parsed;
        }
        catch (Exception)
        {
            return new AppSettings();
        }
    }

    public void Save()
    {
        PersistSettings(Current);
        SettingsChanged?.Invoke(this, Current);
    }

    private void PersistSettings(AppSettings settings)
    {
        string? dir = Path.GetDirectoryName(_settingsPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = _settingsPath + ".tmp";
        string json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _settingsPath, overwrite: true);
    }

    public void RestoreDefaults()
    {
        Current = new AppSettings();
        Save();
    }
}
