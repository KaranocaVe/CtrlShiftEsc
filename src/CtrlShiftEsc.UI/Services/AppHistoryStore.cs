using Microsoft.Data.Sqlite;

namespace CtrlShiftEsc.UI.Services;

public sealed record AppHistoryRecord(
    string AppKey,
    string DisplayName,
    string Publisher,
    bool IsGuiApp,
    double CpuTimeSeconds,
    long NetworkBytes,
    long DiskBytes,
    DateTimeOffset LastSeenUtc,
    string ExePath = "");

/// <summary>
/// Persists cumulative application resource usage tracked locally by CtrlShiftEsc into SQLite.
/// Provenance is strictly transparent: the tracking start timestamp is stored alongside entries
/// so the UI always states that metrics reflect local CtrlShiftEsc history rather than fabricated OS history.
/// </summary>
public sealed class AppHistoryStore : IDisposable
{
    private readonly string _connectionString;
    private readonly Lock _gate = new();
    private readonly Lock _dbLock = new();
    private readonly Dictionary<string, AppHistoryRecord> _cache = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _trackingSinceUtc;
    private bool _disposed;

    public AppHistoryStore(string? customDbPath = null)
    {
        string dbPath = customDbPath ?? Path.Combine(SettingsService.GetDefaultDataDirectory(), "app_history.db");
        string? dir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
        }.ToString();

        _trackingSinceUtc = DateTimeOffset.UtcNow;
        InitializeSchema();
        LoadAllIntoCache();
    }

    public DateTimeOffset TrackingSinceUtc
    {
        get
        {
            lock (_gate)
            {
                return _trackingSinceUtc;
            }
        }
    }

    public IReadOnlyList<AppHistoryRecord> GetSnapshot(bool includeAllProcesses)
    {
        lock (_gate)
        {
            return _cache.Values
                .Where(r => includeAllProcesses || r.IsGuiApp)
                .OrderByDescending(r => r.CpuTimeSeconds)
                .ThenByDescending(r => r.DiskBytes + r.NetworkBytes)
                .ToList();
        }
    }

    public void AccumulateSample(
        string appKey,
        string displayName,
        string publisher,
        bool isGuiApp,
        double deltaCpuSeconds,
        long deltaNetworkBytes,
        long deltaDiskBytes,
        string? exePath = null)
    {
        if (string.IsNullOrWhiteSpace(appKey))
        {
            return;
        }

        double safeCpu = double.IsFinite(deltaCpuSeconds) && deltaCpuSeconds > 0 ? deltaCpuSeconds : 0;
        long safeNet = Math.Max(0, deltaNetworkBytes);
        long safeDisk = Math.Max(0, deltaDiskBytes);
        string trimmedExe = exePath?.Trim() ?? string.Empty;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (_cache.TryGetValue(appKey, out AppHistoryRecord? existing))
            {
                _cache[appKey] = existing with
                {
                    DisplayName = string.IsNullOrWhiteSpace(displayName) ? existing.DisplayName : displayName,
                    Publisher = string.IsNullOrWhiteSpace(publisher) ? existing.Publisher : publisher,
                    IsGuiApp = existing.IsGuiApp || isGuiApp,
                    CpuTimeSeconds = existing.CpuTimeSeconds + safeCpu,
                    NetworkBytes = existing.NetworkBytes + safeNet,
                    DiskBytes = existing.DiskBytes + safeDisk,
                    LastSeenUtc = now,
                    ExePath = string.IsNullOrWhiteSpace(trimmedExe) ? existing.ExePath : trimmedExe,
                };
            }
            else
            {
                _cache[appKey] = new AppHistoryRecord(
                    appKey,
                    string.IsNullOrWhiteSpace(displayName) ? appKey : displayName,
                    publisher,
                    isGuiApp,
                    safeCpu,
                    safeNet,
                    safeDisk,
                    now,
                    trimmedExe);
            }
        }
    }

    public void Flush()
    {
        lock (_dbLock)
        {
            List<AppHistoryRecord> items;
            lock (_gate)
            {
                if (_disposed || _cache.Count == 0)
                {
                    return;
                }

                items = [.. _cache.Values];
            }

            using var conn = OpenConnection();
            using SqliteTransaction tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO app_history (app_key, display_name, publisher, is_gui_app, cpu_time_sec, network_bytes, disk_bytes, last_seen_utc, exe_path)
                VALUES ($key, $name, $pub, $gui, $cpu, $net, $disk, $seen, $exe)
                ON CONFLICT(app_key) DO UPDATE SET
                    display_name = excluded.display_name,
                    publisher = excluded.publisher,
                    is_gui_app = excluded.is_gui_app,
                    cpu_time_sec = excluded.cpu_time_sec,
                    network_bytes = excluded.network_bytes,
                    disk_bytes = excluded.disk_bytes,
                    last_seen_utc = excluded.last_seen_utc,
                    exe_path = CASE WHEN excluded.exe_path <> '' THEN excluded.exe_path ELSE app_history.exe_path END;
                """;

            SqliteParameter pKey = cmd.Parameters.Add("$key", SqliteType.Text);
            SqliteParameter pName = cmd.Parameters.Add("$name", SqliteType.Text);
            SqliteParameter pPub = cmd.Parameters.Add("$pub", SqliteType.Text);
            SqliteParameter pGui = cmd.Parameters.Add("$gui", SqliteType.Integer);
            SqliteParameter pCpu = cmd.Parameters.Add("$cpu", SqliteType.Real);
            SqliteParameter pNet = cmd.Parameters.Add("$net", SqliteType.Integer);
            SqliteParameter pDisk = cmd.Parameters.Add("$disk", SqliteType.Integer);
            SqliteParameter pSeen = cmd.Parameters.Add("$seen", SqliteType.Text);
            SqliteParameter pExe = cmd.Parameters.Add("$exe", SqliteType.Text);

            foreach (AppHistoryRecord item in items)
            {
                pKey.Value = item.AppKey;
                pName.Value = item.DisplayName;
                pPub.Value = item.Publisher;
                pGui.Value = item.IsGuiApp ? 1 : 0;
                pCpu.Value = item.CpuTimeSeconds;
                pNet.Value = item.NetworkBytes;
                pDisk.Value = item.DiskBytes;
                pSeen.Value = item.LastSeenUtc.ToString("O");
                pExe.Value = item.ExePath ?? string.Empty;
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    public void ClearHistory()
    {
        lock (_dbLock)
        {
            DateTimeOffset since;
            lock (_gate)
            {
                _cache.Clear();
                _trackingSinceUtc = DateTimeOffset.UtcNow;
                since = _trackingSinceUtc;
            }

            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                DELETE FROM app_history;
                INSERT INTO metadata (key, value) VALUES ('tracking_since_utc', $since)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value;
                """;
            cmd.Parameters.AddWithValue("$since", since.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 5000;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    private void InitializeSchema()
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS metadata (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS app_history (
                app_key TEXT PRIMARY KEY,
                display_name TEXT NOT NULL,
                publisher TEXT NOT NULL,
                is_gui_app INTEGER NOT NULL,
                cpu_time_sec REAL NOT NULL,
                network_bytes INTEGER NOT NULL,
                disk_bytes INTEGER NOT NULL,
                last_seen_utc TEXT NOT NULL,
                exe_path TEXT NOT NULL DEFAULT ''
            );
            """;
        cmd.ExecuteNonQuery();

        try
        {
            using var alter = conn.CreateCommand();
            alter.CommandText = "ALTER TABLE app_history ADD COLUMN exe_path TEXT NOT NULL DEFAULT '';";
            alter.ExecuteNonQuery();
        }
        catch (SqliteException)
        {
            // Column already exists on fresh or previously migrated databases.
        }

        using var readSince = conn.CreateCommand();
        readSince.CommandText = "SELECT value FROM metadata WHERE key = 'tracking_since_utc';";
        object? val = readSince.ExecuteScalar();
        if (val is string s && DateTimeOffset.TryParse(s, out DateTimeOffset parsed))
        {
            _trackingSinceUtc = parsed;
        }
        else
        {
            _trackingSinceUtc = DateTimeOffset.UtcNow;
            using var writeSince = conn.CreateCommand();
            writeSince.CommandText = "INSERT OR REPLACE INTO metadata (key, value) VALUES ('tracking_since_utc', $since);";
            writeSince.Parameters.AddWithValue("$since", _trackingSinceUtc.ToString("O"));
            writeSince.ExecuteNonQuery();
        }
    }

    private void LoadAllIntoCache()
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT app_key, display_name, publisher, is_gui_app, cpu_time_sec, network_bytes, disk_bytes, last_seen_utc, exe_path FROM app_history;";
        using SqliteDataReader reader = cmd.ExecuteReader();
        lock (_gate)
        {
            while (reader.Read())
            {
                string key = reader.GetString(0);
                string name = reader.GetString(1);
                string pub = reader.GetString(2);
                bool isGui = reader.GetInt64(3) != 0;
                double cpu = reader.GetDouble(4);
                long net = reader.GetInt64(5);
                long disk = reader.GetInt64(6);
                DateTimeOffset seen = DateTimeOffset.TryParse(reader.GetString(7), out DateTimeOffset parsed)
                    ? parsed
                    : DateTimeOffset.UtcNow;
                string exePath = reader.IsDBNull(8) ? string.Empty : reader.GetString(8);
                _cache[key] = new AppHistoryRecord(key, name, pub, isGui, cpu, net, disk, seen, exePath);
            }
        }
    }

    public void Dispose()
    {
        lock (_dbLock)
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }
            }

            try
            {
                Flush();
            }
            catch (Exception)
            {
                // Best-effort flush on process teardown.
            }

            lock (_gate)
            {
                _disposed = true;
            }
        }
    }
}
