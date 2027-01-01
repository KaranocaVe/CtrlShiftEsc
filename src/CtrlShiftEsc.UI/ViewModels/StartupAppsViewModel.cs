using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;
using CtrlShiftEsc.UI.Services;

namespace CtrlShiftEsc.UI.ViewModels;

public sealed partial class StartupAppRowViewModel : ObservableObject
{
    public StartupAppRowViewModel(string id)
    {
        Id = id;
    }

    public string Id { get; }

    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _publisher = string.Empty;
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private string _impactText = string.Empty;
    [ObservableProperty] private string _sourceText = string.Empty;
    [ObservableProperty] private string _commandText = string.Empty;
    [ObservableProperty] private string? _tooltipText;
    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private bool _canToggle;
    [ObservableProperty] private string? _toggleDisabledTooltip;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAppIcon))]
    private Bitmap? _appIcon;

    public bool HasAppIcon => AppIcon is not null;

    public string IconExePath { get; set; } = string.Empty;
    public StartupAppInfo? Raw { get; set; }
}

public sealed partial class StartupAppsViewModel : ObservableObject, ITreeScrollAnchorSource
{
    private static readonly Lazy<double?> CachedWindowsBiosTimeSeconds = new(ReadWindowsBiosTimeSecondsOnce);

    private readonly IUiInteractionHost _host;
    private readonly Dictionary<string, StartupAppRowViewModel> _cache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _resolvedCommandPathCache = new(StringComparer.Ordinal);
    private SystemSnapshot? _lastSnapshot;
    private string _searchQuery = string.Empty;
    private bool _suppressScrollAnchor;

    public event Action<object?>? BeforeRowsReconciled;
    public event Action<object?>? AfterRowsReconciled;

    public bool ShouldAnchorBackgroundTick => !_suppressScrollAnchor;

    public double GetRowHeight(object row) =>
        _host.Settings.Current.Density == RowDensityOption.Compact ? 22.0 : 28.0;

    public StartupAppsViewModel(IUiInteractionHost host)
    {
        _host = host;
    }

    public ObservableCollection<StartupAppRowViewModel> Rows { get; } = new BulkObservableCollection<StartupAppRowViewModel>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyPropertyChangedFor(nameof(CanEnableSelected))]
    [NotifyPropertyChangedFor(nameof(CanDisableSelected))]
    [NotifyPropertyChangedFor(nameof(SelectedToggleTooltip))]
    private StartupAppRowViewModel? _selectedRow;

    [ObservableProperty]
    private double _rowHeight = 28.0;

    [ObservableProperty]
    private string _sortColumn = "Name";

    [ObservableProperty]
    private bool _sortDescending;

    [ObservableProperty]
    private string _summaryCountText = string.Empty;

    [ObservableProperty]
    private string _lastBiosTimeText = string.Empty;

    [ObservableProperty]
    private string _lastBiosLabelText = string.Empty;

    [ObservableProperty]
    private string _lastBiosDurationText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmptySearchResult))]
    [NotifyPropertyChangedFor(nameof(IsEmptyNoData))]
    private bool _isEmptyState;

    public bool IsEmptySearchResult => IsEmptyState && !string.IsNullOrWhiteSpace(_searchQuery);
    public bool IsEmptyNoData => IsEmptyState && string.IsNullOrWhiteSpace(_searchQuery);

    public bool IsSortedByName => SortColumn == "Name";
    public bool IsSortedByPublisher => SortColumn == "Publisher";
    public bool IsSortedByStatus => SortColumn == "Status";
    public bool IsSortedByImpact => SortColumn == "Impact";
    public bool IsSortedBySource => SortColumn == "Source";

    public bool HasSelection => SelectedRow?.Raw is not null;
    public bool CanEnableSelected => SelectedRow is { CanToggle: true, Enabled: false };
    public bool CanDisableSelected => SelectedRow is { CanToggle: true, Enabled: true };
    public string? SelectedToggleTooltip => SelectedRow?.ToggleDisabledTooltip;

    public void SetSearchQuery(string query)
    {
        string normalized = query.Trim();
        if (string.Equals(_searchQuery, normalized, StringComparison.Ordinal))
        {
            return;
        }

        _searchQuery = normalized;
        RebuildRowsWithoutScrollAnchor();
        OnPropertyChanged(nameof(IsEmptySearchResult));
        OnPropertyChanged(nameof(IsEmptyNoData));
    }

    public void UpdateSnapshot(SystemSnapshot snapshot)
    {
        _lastSnapshot = snapshot;
        RebuildRows();
    }

    public void RefreshLocalization() => RebuildRows();

    public void RefreshIcons(IReadOnlySet<string>? updatedPaths = null)
    {
        foreach (StartupAppRowViewModel row in _cache.Values)
        {
            string path = row.IconExePath;
            if (string.IsNullOrEmpty(path))
            {
                continue;
            }

            if (updatedPaths is not null && !NativeIconProvider.MatchesUpdatedBatch(path, updatedPaths))
            {
                continue;
            }

            Bitmap? icon = NativeIconProvider.TryGetIcon(path);
            if (!ReferenceEquals(row.AppIcon, icon))
            {
                row.AppIcon = icon;
            }
        }
    }

    [RelayCommand]
    private void RunNewTask() => _host.OpenRunNewTaskDialog();

    [RelayCommand]
    private void SortBy(string column)
    {
        if (string.Equals(SortColumn, column, StringComparison.Ordinal))
        {
            SortDescending = !SortDescending;
        }
        else
        {
            SortColumn = column;
            SortDescending = false;
        }

        NotifySortProperties();
        RebuildRowsWithoutScrollAnchor();
    }

    private void RebuildRowsWithoutScrollAnchor()
    {
        _suppressScrollAnchor = true;
        try
        {
            RebuildRows();
        }
        finally
        {
            _suppressScrollAnchor = false;
        }
    }

    [RelayCommand]
    private Task EnableSelectedAsync() => ExecuteToggleAsync(SelectedRow, StartupActionKind.Enable);

    [RelayCommand]
    private Task DisableSelectedAsync() => ExecuteToggleAsync(SelectedRow, StartupActionKind.Disable);

    [RelayCommand]
    private Task ToggleItemAsync(StartupAppRowViewModel? row)
    {
        if (row is null || !row.CanToggle)
        {
            return Task.CompletedTask;
        }

        return ExecuteToggleAsync(row, row.Enabled ? StartupActionKind.Disable : StartupActionKind.Enable);
    }

    [RelayCommand]
    private void ShowProperties(StartupAppRowViewModel? target = null)
    {
        StartupAppRowViewModel? row = target ?? SelectedRow;
        if (row?.Raw is not { } item)
        {
            return;
        }

        string candidatePath = ExtractPathFromCommand(item.Command);
        // On Windows (and macOS when file exists), match native Task Manager by opening OS File Properties directly.
        if ((OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) &&
            !string.IsNullOrWhiteSpace(candidatePath) &&
            (File.Exists(candidatePath) || Directory.Exists(candidatePath)))
        {
            (bool ok, string _) = ShellLauncher.OpenFileProperties(candidatePath);
            if (ok)
            {
                _host.NotifyMinimizeOnUse();
                return;
            }
        }

        ProcessInfo? matchingProcess = _lastSnapshot?.Processes.FirstOrDefault(p =>
            (!string.IsNullOrWhiteSpace(candidatePath) &&
             !string.IsNullOrWhiteSpace(p.ExePath) &&
             string.Equals(p.ExePath, candidatePath, StringComparison.OrdinalIgnoreCase)) ||
            string.Equals(p.Name, item.Name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(p.DisplayName, item.Name, StringComparison.OrdinalIgnoreCase));

        if (matchingProcess is not null)
        {
            _host.OpenProcessPropertiesDialog(matchingProcess);
            return;
        }

        var loc = LocalizationService.Instance;
        string title = $"{row.Name} — {loc.GetString("Str.Cmd.Properties", "Properties")}";
        string detail = string.IsNullOrWhiteSpace(row.CommandText)
            ? $"{row.SourceText} · {row.StatusText}"
            : $"{row.SourceText} · {row.StatusText} · {row.CommandText}";
        _ = _host.ShowMessageDialogAsync(title, detail, isError: false);
    }

    [RelayCommand]
    private void OpenFileLocation(StartupAppRowViewModel? target = null)
    {
        StartupAppRowViewModel? row = target ?? SelectedRow;
        if (row?.Raw is null)
        {
            return;
        }

        string candidate = ExtractPathFromCommand(row.Raw.Command);
        (bool ok, string msg) = ShellLauncher.OpenFileLocation(candidate);
        if (!ok)
        {
            _ = _host.ShowMessageDialogAsync(LocalizationService.Instance.GetString("Str.Cmd.OpenFileLocation", "Open file location"), msg);
        }
        else
        {
            _host.NotifyMinimizeOnUse();
        }
    }

    [RelayCommand]
    private void SearchOnline(StartupAppRowViewModel? target = null)
    {
        StartupAppRowViewModel? row = target ?? SelectedRow;
        if (row is not null && !string.IsNullOrWhiteSpace(row.Name))
        {
            ShellLauncher.SearchOnline(row.Name);
        }
    }

    private async Task ExecuteToggleAsync(StartupAppRowViewModel? row, StartupActionKind action)
    {
        if (row is null || !row.CanToggle)
        {
            return;
        }

        var loc = LocalizationService.Instance;
        try
        {
            await _host.CoreClient.ExecuteStartupActionAsync(row.Id, action);
            await _host.RequestImmediateRefreshAsync();
        }
        catch (Exception ex)
        {
            await _host.ShowMessageDialogAsync(loc.GetString("Str.Nav.StartupApps", "Startup apps"), ex.Message);
        }
    }

    private void RebuildRows()
    {
        if (_lastSnapshot is null)
        {
            return;
        }

        var loc = LocalizationService.Instance;
        IReadOnlyList<StartupAppInfo> items = _lastSnapshot.StartupApps;
        bool hasSearch = !string.IsNullOrWhiteSpace(_searchQuery);

        var desired = new List<StartupAppRowViewModel>(items.Count);
        var activeIds = new HashSet<string>(items.Count, StringComparer.Ordinal);
        foreach (StartupAppInfo item in items)
        {
            activeIds.Add(item.Id);
            if (hasSearch &&
                !item.Name.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) &&
                !(item.Publisher?.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ?? false) &&
                !item.Command.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) &&
                !item.Source.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!_cache.TryGetValue(item.Id, out StartupAppRowViewModel? row))
            {
                row = new StartupAppRowViewModel(item.Id);
                _cache[item.Id] = row;
            }

            string exePath = ResolveCommandPathCached(item.Command);
            row.Raw = item;
            row.IconExePath = exePath;
            row.Name = item.Name;
            row.Publisher = string.IsNullOrWhiteSpace(item.Publisher) ? MetricFormatter.UnavailableDash : item.Publisher;
            row.Enabled = item.Enabled;
            row.CanToggle = item.CanToggle;
            row.StatusText = item.Enabled
                ? loc.GetString("Str.Status.Enabled", "Enabled")
                : loc.GetString("Str.Status.Disabled", "Disabled");
            row.ImpactText = PlatformFormatter.FormatStartupImpact(item.Impact);
            row.SourceText = item.Source;
            row.CommandText = item.Command;
            row.TooltipText = BuildRowTooltip(loc, item.Source, item.Command);
            row.AppIcon = NativeIconProvider.TryGetIcon(exePath);
            row.ToggleDisabledTooltip = item.CanToggle
                ? null
                : (OperatingSystem.IsMacOS()
                    ? loc.GetString("Str.Services.SipProtectedTooltip", "This startup item is system-protected and read-only.")
                    : loc.GetString("Str.Startup.ReadOnlyTooltip", "Administrator privileges are required to change this startup item."));
            desired.Add(row);
        }

        if (_cache.Count > activeIds.Count)
        {
            foreach (string key in _cache.Keys.ToList())
            {
                if (!activeIds.Contains(key))
                {
                    _cache.Remove(key);
                }
            }
        }

        desired.Sort((a, b) =>
        {
            int cmp = SortColumn switch
            {
                "Publisher" => StringComparer.CurrentCultureIgnoreCase.Compare(a.Publisher, b.Publisher),
                "Status" => a.Enabled.CompareTo(b.Enabled),
                "Impact" => RankImpact(a.Raw?.Impact).CompareTo(RankImpact(b.Raw?.Impact)),
                "Source" => StringComparer.CurrentCultureIgnoreCase.Compare(a.SourceText, b.SourceText),
                _ => StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name),
            };
            return SortDescending ? -cmp : cmp;
        });

        string? selectedId = SelectedRow?.Id;
        ReconcileCollection(desired);

        if (selectedId is not null)
        {
            SelectedRow = Rows.FirstOrDefault(r => string.Equals(r.Id, selectedId, StringComparison.Ordinal));
        }

        SummaryCountText = hasSearch
            ? loc.FormatString("Str.App.ShowingCount", desired.Count, items.Count)
            : string.Empty;
        LastBiosTimeText = FormatBootMetadata(_lastSnapshot, loc);
        SplitBootMetadata(LastBiosTimeText, out string biosLabel, out string biosDuration);
        LastBiosLabelText = biosLabel;
        LastBiosDurationText = biosDuration;
        IsEmptyState = Rows.Count == 0;
        OnPropertyChanged(nameof(IsEmptySearchResult));
        OnPropertyChanged(nameof(IsEmptyNoData));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(CanEnableSelected));
        OnPropertyChanged(nameof(CanDisableSelected));
    }

    private static readonly nint HkeyLocalMachine = unchecked((nint)0x80000002);
    private const uint RrfRtRegDword = 0x00000010;

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegGetValueW(
        nint hkey,
        string? lpSubKey,
        string? lpValue,
        uint dwFlags,
        out uint pdwType,
        out uint pvData,
        ref uint pcbData);

    private static double? TryReadWindowsBiosTimeSeconds() => CachedWindowsBiosTimeSeconds.Value;

    private static double? ReadWindowsBiosTimeSecondsOnce()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            const string powerKey = @"SYSTEM\CurrentControlSet\Control\Session Manager\Power";
            foreach (string valueName in new[] { "FwPOSTTime", "POSTTime" })
            {
                uint size = sizeof(uint);
                int rc = RegGetValueW(
                    HkeyLocalMachine,
                    powerKey,
                    valueName,
                    RrfRtRegDword,
                    out _,
                    out uint postMs,
                    ref size);
                if (rc == 0 && postMs > 0)
                {
                    return postMs / 1000.0;
                }
            }
        }
        catch
        {
            // Registry access unavailable on this host.
        }

        return null;
    }

    private string ResolveCommandPathCached(string command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return string.Empty;
        }

        if (_resolvedCommandPathCache.TryGetValue(command, out string? cached))
        {
            return cached;
        }

        string resolved = ExtractPathFromCommand(command);
        if (_resolvedCommandPathCache.Count >= 512)
        {
            _resolvedCommandPathCache.Clear();
        }

        _resolvedCommandPathCache[command] = resolved;
        return resolved;
    }

    private static string FormatSecondsUnit(string resolvedLang) => resolvedLang switch
    {
        LocalizationService.SimplifiedChineseLanguageCode or LocalizationService.TraditionalChineseLanguageCode or LocalizationService.JapaneseLanguageCode => "秒",
        LocalizationService.KoreanLanguageCode => "초",
        LocalizationService.GermanLanguageCode => "Sekunden",
        LocalizationService.FrenchLanguageCode => "secondes",
        LocalizationService.SpanishLanguageCode => "segundos",
        _ => "seconds",
    };

    private static void SplitBootMetadata(string fullText, out string label, out string duration)
    {
        if (string.IsNullOrWhiteSpace(fullText))
        {
            label = string.Empty;
            duration = string.Empty;
            return;
        }

        int colonIdx = fullText.IndexOfAny([':', '：']);
        if (colonIdx > 0 && colonIdx + 1 < fullText.Length)
        {
            label = fullText[..(colonIdx + 1)].TrimEnd();
            duration = fullText[(colonIdx + 1)..].TrimStart();
            return;
        }

        label = fullText;
        duration = string.Empty;
    }

    private static string FormatBootMetadata(SystemSnapshot snapshot, LocalizationService loc)
    {
        if (snapshot.Host.Platform == PlatformId.Windows)
        {
            double? biosSeconds = TryReadWindowsBiosTimeSeconds();
            if (biosSeconds is double secs && secs > 0)
            {
                string unit = FormatSecondsUnit(loc.ResolvedLanguageCode);
                string duration = string.Format(loc.CurrentCulture, "{0:F1} {1}", secs, unit);
                return loc.FormatString("Str.Startup.LastBiosTime", duration);
            }

            return string.Empty;
        }

        if (snapshot.Host.BootTimeUnixSecs is > 0 and <= 253_402_300_799UL)
        {
            DateTimeOffset bootLocal = DateTimeOffset.FromUnixTimeSeconds((long)snapshot.Host.BootTimeUnixSecs).ToLocalTime();
            // Normalize ICU narrow/non-breaking spaces (e.g. U+202F before AM/PM in en-US) to ASCII
            // spaces so bundled Selawik/CseUi fonts render the full timestamp without font fallback.
            string formattedBoot = bootLocal.ToString("g", loc.CurrentCulture)
                .Replace('\u202F', ' ')
                .Replace('\u00A0', ' ');
            return loc.FormatString("Str.Startup.LastBootTime", formattedBoot);
        }

        ulong uptimeSecs = snapshot.Host.UptimeSecs > 0 ? snapshot.Host.UptimeSecs : snapshot.Cpu.UptimeSecs;
        if (uptimeSecs > 0)
        {
            return loc.FormatString("Str.Startup.LastBootTime", MetricFormatter.FormatUptime(uptimeSecs));
        }

        string fallbackDuration = string.Format(loc.CurrentCulture, "{0:F1} {1}", 0.0, FormatSecondsUnit(loc.ResolvedLanguageCode));
        return loc.FormatString("Str.Startup.LastBiosTime", fallbackDuration);
    }

    internal static int RankImpact(MetricValue<string>? impact)
    {
        if (impact is not { IsAvailable: true } || string.IsNullOrWhiteSpace(impact.Value.Value))
        {
            return 0;
        }

        return impact.Value.Value.Trim().ToLowerInvariant() switch
        {
            "high" => 4,
            "medium" => 3,
            "low" => 2,
            "none" => 1,
            _ => 0,
        };
    }

    private void ReconcileCollection(List<StartupAppRowViewModel> desired)
    {
        bool alreadyIdentical = Rows.Count == desired.Count;
        if (alreadyIdentical)
        {
            for (int i = 0; i < desired.Count; i++)
            {
                if (!ReferenceEquals(Rows[i], desired[i]))
                {
                    alreadyIdentical = false;
                    break;
                }
            }
        }

        if (alreadyIdentical)
        {
            return;
        }

        BeforeRowsReconciled?.Invoke(null);
        try
        {
            CollectionReconciler.Reconcile(Rows, desired, _suppressScrollAnchor ? null : SelectedRow);
        }
        finally
        {
            AfterRowsReconciled?.Invoke(null);
        }
    }

    internal static string ExtractPathFromCommand(string cmd)
    {
        if (string.IsNullOrWhiteSpace(cmd))
        {
            return string.Empty;
        }

        string trimmed = cmd.Trim();
        if (trimmed.StartsWith('"'))
        {
            int end = trimmed.IndexOf('"', 1);
            if (end > 1)
            {
                string quoted = trimmed[1..end];
                return OperatingSystem.IsWindows() && quoted.Contains('%')
                    ? Environment.ExpandEnvironmentVariables(quoted)
                    : quoted;
            }
        }

        string expanded = OperatingSystem.IsWindows() && trimmed.Contains('%')
            ? Environment.ExpandEnvironmentVariables(trimmed)
            : trimmed;

        // Match .exe boundary (handles unquoted Windows paths with spaces while ignoring ".exe.dir").
        int search = 0;
        while (search < expanded.Length)
        {
            int exeIdx = expanded.IndexOf(".exe", search, StringComparison.OrdinalIgnoreCase);
            if (exeIdx <= 0)
            {
                break;
            }

            int after = exeIdx + 4;
            if (after == expanded.Length || char.IsWhiteSpace(expanded[after]) || expanded[after] == '"')
            {
                return expanded[..after];
            }

            search = after;
        }

        if (File.Exists(trimmed) || Directory.Exists(trimmed))
        {
            return trimmed;
        }

        // Progressively match longest existing path prefix on macOS/Linux (handles spaces like "/Applications/Google Chrome.app/...").
        int idx = trimmed.Length;
        while ((idx = trimmed.LastIndexOf(' ', idx - 1)) > 0)
        {
            string candidate = trimmed[..idx];
            if (File.Exists(candidate) || Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        // Fallback for macOS .app bundle paths with spaces even when not present on the local disk.
        int appBundleIdx = trimmed.IndexOf(".app/", StringComparison.OrdinalIgnoreCase);
        if (appBundleIdx > 0)
        {
            int afterBundle = appBundleIdx + 5;
            int spaceAfterBundle = trimmed.IndexOf(' ', afterBundle);
            return spaceAfterBundle > 0 ? trimmed[..spaceAfterBundle] : trimmed;
        }

        int appSuffixIdx = trimmed.IndexOf(".app", StringComparison.OrdinalIgnoreCase);
        if (appSuffixIdx > 0)
        {
            int afterApp = appSuffixIdx + 4;
            if (afterApp == trimmed.Length || char.IsWhiteSpace(trimmed[afterApp]))
            {
                return trimmed[..afterApp];
            }
        }

        int space = trimmed.IndexOf(' ');
        return space > 0 ? trimmed[..space] : trimmed;
    }

    private static string? BuildRowTooltip(LocalizationService loc, string source, string command)
    {
        bool hasSource = !string.IsNullOrWhiteSpace(source);
        bool hasCommand = !string.IsNullOrWhiteSpace(command);
        if (!hasSource && !hasCommand)
        {
            return null;
        }

        string sourceLine = hasSource
            ? $"{loc.GetString("Str.Col.StartupType", "Startup type")}: {source}"
            : string.Empty;
        if (hasSource && hasCommand)
        {
            return $"{sourceLine}\n{command}";
        }

        return hasSource ? sourceLine : command;
    }

    private void NotifySortProperties()
    {
        OnPropertyChanged(nameof(IsSortedByName));
        OnPropertyChanged(nameof(IsSortedByPublisher));
        OnPropertyChanged(nameof(IsSortedByStatus));
        OnPropertyChanged(nameof(IsSortedByImpact));
        OnPropertyChanged(nameof(IsSortedBySource));
    }
}
