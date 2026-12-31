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

    private int _updateSpeed = (int)UpdateSpeedOption.Normal;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string DefaultStartPage { get; set; } = "processes";

    public UpdateSpeedOption UpdateSpeed
    {
        get => (UpdateSpeedOption)Volatile.Read(ref _updateSpeed);
        set => Volatile.Write(ref _updateSpeed, (int)value);
    }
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

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    AllowTrailingCommas = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class AppSettingsJsonContext : JsonSerializerContext;

public sealed class SettingsService
{
    private readonly string _settingsPath;
    private readonly Lock _persistGate = new();
    private string? _pendingJson;
    private int _flushScheduled;

    public SettingsService(string? customDirectory = null)
    {
        string dir = customDirectory ?? GetDefaultConfigDirectory();
        Directory.CreateDirectory(dir);
        _settingsPath = Path.Combine(dir, "settings.json");
        Current = LoadOrDefault();
    }

    public AppSettings Current { get; private set; }

    public string SettingsPath => _settingsPath;

    /// <summary>
    /// When <see langword="true"/>, <see cref="Save"/> coalesces disk writes asynchronously off
    /// the UI thread (~200ms debounce) so interactive toggles and window drags never stall on
    /// filesystem metadata or AV hooks. Call <see cref="Flush"/> during clean app shutdown.
    /// </summary>
    public bool DeferDiskWrites { get; set; }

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
            AppSettings? parsed = JsonSerializer.Deserialize(raw, AppSettingsJsonContext.Default.AppSettings);
            if (parsed is null)
            {
                return new AppSettings();
            }

            bool migrated = false;
            if (parsed.SchemaVersion < AppSettings.CurrentSchemaVersion)
            {
                try
                {
                    string backup = Path.Combine(
                        Path.GetDirectoryName(_settingsPath) ?? ".",
                        $"settings.v{parsed.SchemaVersion}.bak.json");
                    File.Copy(_settingsPath, backup, overwrite: true);
                }
                catch (Exception)
                {
                    // Backup is best-effort; never discard loaded user settings if backup copy fails.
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
        if (DeferDiskWrites)
        {
            string json = JsonSerializer.Serialize(Current, AppSettingsJsonContext.Default.AppSettings);
            lock (_persistGate)
            {
                _pendingJson = json;
            }

            if (Interlocked.CompareExchange(ref _flushScheduled, 1, 0) == 0)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(200).ConfigureAwait(false);
                        Flush();
                    }
                    catch (Exception)
                    {
                        // Best-effort background persistence
                    }
                });
            }
        }
        else
        {
            PersistSettings(Current);
        }

        SettingsChanged?.Invoke(this, Current);
    }

    /// <summary>
    /// Synchronously drains any pending deferred settings write to disk (called on shutdown).
    /// </summary>
    public void Flush()
    {
        Interlocked.Exchange(ref _flushScheduled, 0);
        string? json;
        lock (_persistGate)
        {
            json = _pendingJson;
            _pendingJson = null;
        }

        if (json is not null)
        {
            WriteJsonAtomic(json);
        }
    }

    private void PersistSettings(AppSettings settings)
    {
        string json = JsonSerializer.Serialize(settings, AppSettingsJsonContext.Default.AppSettings);
        lock (_persistGate)
        {
            _pendingJson = null;
        }

        WriteJsonAtomic(json);
    }

    private void WriteJsonAtomic(string json)
    {
        string? dir = Path.GetDirectoryName(_settingsPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = $"{_settingsPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _settingsPath, overwrite: true);
    }

    public void RestoreDefaults()
    {
        Current = new AppSettings();
        PersistSettings(Current);
        SettingsChanged?.Invoke(this, Current);
    }
}
