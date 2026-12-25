using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;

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
    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private bool _canToggle;
    [ObservableProperty] private string? _toggleDisabledTooltip;

    public StartupAppInfo? Raw { get; set; }
}

public sealed partial class StartupAppsViewModel : ObservableObject
{
    private readonly IUiInteractionHost _host;
    private readonly Dictionary<string, StartupAppRowViewModel> _cache = new(StringComparer.Ordinal);
    private SystemSnapshot? _lastSnapshot;
    private string _searchQuery = string.Empty;

    public StartupAppsViewModel(IUiInteractionHost host)
    {
        _host = host;
    }

    public ObservableCollection<StartupAppRowViewModel> Rows { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEnableSelected))]
    [NotifyPropertyChangedFor(nameof(CanDisableSelected))]
    [NotifyPropertyChangedFor(nameof(SelectedToggleTooltip))]
    private StartupAppRowViewModel? _selectedRow;

    [ObservableProperty]
    private string _sortColumn = "Name";

    [ObservableProperty]
    private bool _sortDescending;

    [ObservableProperty]
    private string _summaryCountText = string.Empty;

    [ObservableProperty]
    private bool _isEmptyState;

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
        RebuildRows();
    }

    public void UpdateSnapshot(SystemSnapshot snapshot)
    {
        _lastSnapshot = snapshot;
        RebuildRows();
    }

    public void RefreshLocalization() => RebuildRows();

    [RelayCommand]
    private void SortBy(string column)
    {
        if (SortColumn == column)
        {
            SortDescending = !SortDescending;
        }
        else
        {
            SortColumn = column;
            SortDescending = false;
        }

        RebuildRows();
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
            _host.ShowNotification("warning", LocalizationService.Instance.GetString("Str.Cmd.OpenFileLocation", "Open file location"), msg);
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
            _host.ShowNotification(
                "success",
                loc.GetString("Str.Nav.StartupApps", "Startup apps"),
                $"{(action == StartupActionKind.Enable ? "Enabled" : "Disabled")} startup item '{row.Name}'.");
            await _host.RequestImmediateRefreshAsync();
        }
        catch (Exception ex)
        {
            _host.ShowNotification("error", loc.GetString("Str.Nav.StartupApps", "Startup apps"), ex.Message);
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
        foreach (StartupAppInfo item in items)
        {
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

            row.Raw = item;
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
            row.ToggleDisabledTooltip = item.CanToggle
                ? null
                : loc.GetString("Str.Services.SipProtectedTooltip", "This startup item is system-protected and read-only.");
            desired.Add(row);
        }

        desired.Sort((a, b) =>
        {
            int cmp = SortColumn switch
            {
                "Publisher" => StringComparer.CurrentCultureIgnoreCase.Compare(a.Publisher, b.Publisher),
                "Status" => a.Enabled.CompareTo(b.Enabled),
                "Impact" => StringComparer.CurrentCultureIgnoreCase.Compare(a.ImpactText, b.ImpactText),
                "Source" => StringComparer.CurrentCultureIgnoreCase.Compare(a.SourceText, b.SourceText),
                _ => StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name),
            };
            return SortDescending ? -cmp : cmp;
        });

        string? selectedId = SelectedRow?.Id;
        Rows.Clear();
        foreach (StartupAppRowViewModel r in desired)
        {
            Rows.Add(r);
        }

        if (selectedId is not null)
        {
            SelectedRow = Rows.FirstOrDefault(r => string.Equals(r.Id, selectedId, StringComparison.Ordinal));
        }

        SummaryCountText = hasSearch
            ? loc.FormatString("Str.App.ShowingCount", desired.Count, items.Count)
            : $"{items.Count}";
        IsEmptyState = Rows.Count == 0;
        OnPropertyChanged(nameof(CanEnableSelected));
        OnPropertyChanged(nameof(CanDisableSelected));
    }

    private static string ExtractPathFromCommand(string cmd)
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
                return trimmed[1..end];
            }
        }

        int space = trimmed.IndexOf(' ');
        return space > 0 ? trimmed[..space] : trimmed;
    }
}
