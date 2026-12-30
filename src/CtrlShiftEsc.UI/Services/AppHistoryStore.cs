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
    private sealed class MutableAppHistoryEntry
    {
        public MutableAppHistoryEntry(
            string appKey,
            string displayName,
            string publisher,
            bool isGuiApp,
            double cpuTimeSeconds,
            long networkBytes,
            long diskBytes,
            DateTimeOffset lastSeenUtc,
            string exePath)
        {
            AppKey = appKey;
            DisplayName = displayName;
            Publisher = publisher;
            IsGuiApp = isGuiApp;
            CpuTimeSeconds = cpuTimeSeconds;
            NetworkBytes = networkBytes;
            DiskBytes = diskBytes;
            LastSeenUtc = lastSeenUtc;
            ExePath = exePath;
        }

        public string AppKey { get; }
        public string DisplayName;
        public string Publisher;
        public bool IsGuiApp;
        public double CpuTimeSeconds;
        public long NetworkBytes;
        public long DiskBytes;
        public DateTimeOffset LastSeenUtc;
        public string ExePath;
        public bool IsDirty;

        public AppHistoryRecord ToRecord() => new(
            AppKey,
            DisplayName,
            Publisher,
            IsGuiApp,
            CpuTimeSeconds,
            NetworkBytes,
            DiskBytes,
            LastSeenUtc,
            ExePath);
    }

    private readonly string _connectionString;
    private readonly Lock _gate = new();
    private readonly Lock _dbLock = new();
    private readonly Dictionary<string, MutableAppHistoryEntry> _cache = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _trackingSinceUtc;
    private long _mutationVersion;
    private bool _loaded;
    private bool _dirty;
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
    }

    public long MutationVersion
    {
        get
        {
            EnsureLoaded();
            lock (_gate)
            {
                return _mutationVersion;
            }
        }
    }

    public DateTimeOffset TrackingSinceUtc
    {
        get
        {
            EnsureLoaded();
            lock (_gate)
            {
                return _trackingSinceUtc;
            }
        }
    }

    private void EnsureLoaded()
    {
        if (Volatile.Read(ref _loaded))
        {
            return;
        }

        lock (_dbLock)
        {
            if (_loaded || _disposed)
            {
                return;
            }

            InitializeAndLoadSingleConnection();
            Volatile.Write(ref _loaded, true);
        }
    }

    public IReadOnlyList<AppHistoryRecord> GetSnapshot(bool includeAllProcesses)
    {
        List<AppHistoryRecord> result = GetSnapshotUnsorted(includeAllProcesses);
        result.Sort(static (a, b) =>
        {
            int cmp = b.CpuTimeSeconds.CompareTo(a.CpuTimeSeconds);
            return cmp != 0 ? cmp : (b.DiskBytes + b.NetworkBytes).CompareTo(a.DiskBytes + a.NetworkBytes);
        });
        return result;
    }

    internal List<AppHistoryRecord> GetSnapshotUnsorted(bool includeAllProcesses)
    {
        EnsureLoaded();
        lock (_gate)
        {
            var result = new List<AppHistoryRecord>(_cache.Count);
            foreach (MutableAppHistoryEntry entry in _cache.Values)
            {
                if (includeAllProcesses || entry.IsGuiApp)
                {
                    result.Add(entry.ToRecord());
                }
            }

            return result;
        }
    }

    /// <summary>
    /// Accumulates a batch of process deltas under a single lock acquisition with zero
    /// per-sample record allocations (runs safely on the background polling thread).
    /// </summary>
    public void AccumulateBatch(
        IReadOnlyList<(string AppKey, string DisplayName, string Publisher, bool IsGuiApp, double DeltaCpuSeconds, long DeltaNetworkBytes, long DeltaDiskBytes, string? ExePath)> samples)
    {
        if (samples.Count == 0)
        {
            return;
        }

        EnsureLoaded();
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            for (int i = 0; i < samples.Count; i++)
            {
                var s = samples[i];
                AccumulateUnlocked(
                    s.AppKey,
                    s.DisplayName,
                    s.Publisher,
                    s.IsGuiApp,
                    s.DeltaCpuSeconds,
                    s.DeltaNetworkBytes,
                    s.DeltaDiskBytes,
                    s.ExePath,
                    now);
            }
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

        EnsureLoaded();
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            AccumulateUnlocked(
                appKey,
                displayName,
                publisher,
                isGuiApp,
                deltaCpuSeconds,
                deltaNetworkBytes,
                deltaDiskBytes,
                exePath,
                DateTimeOffset.UtcNow);
        }
    }

    private void AccumulateUnlocked(
        string appKey,
        string displayName,
        string publisher,
        bool isGuiApp,
        double deltaCpuSeconds,
        long deltaNetworkBytes,
        long deltaDiskBytes,
        string? exePath,
        DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(appKey))
        {
            return;
        }

        double safeCpu = double.IsFinite(deltaCpuSeconds) && deltaCpuSeconds > 0 ? deltaCpuSeconds : 0;
        long safeNet = Math.Max(0, deltaNetworkBytes);
        long safeDisk = Math.Max(0, deltaDiskBytes);
        string trimmedExe = exePath?.Trim() ?? string.Empty;

        if (_cache.TryGetValue(appKey, out MutableAppHistoryEntry? existing))
        {
            if (!string.IsNullOrWhiteSpace(displayName)) existing.DisplayName = displayName;
            if (!string.IsNullOrWhiteSpace(publisher)) existing.Publisher = publisher;
            existing.IsGuiApp |= isGuiApp;
            existing.CpuTimeSeconds += safeCpu;
            existing.NetworkBytes += safeNet;
            existing.DiskBytes += safeDisk;
            existing.LastSeenUtc = now;
            if (!string.IsNullOrWhiteSpace(trimmedExe)) existing.ExePath = trimmedExe;
            existing.IsDirty = true;
        }
        else
        {
            _cache[appKey] = new MutableAppHistoryEntry(
                appKey,
                string.IsNullOrWhiteSpace(displayName) ? appKey : displayName,
                publisher,
                isGuiApp,
                safeCpu,
                safeNet,
                safeDisk,
                now,
                trimmedExe)
            {
                IsDirty = true,
            };
        }

        _dirty = true;
        _mutationVersion++;
    }

    public void Flush()
    {
        if (!Volatile.Read(ref _loaded))
        {
            return;
        }

        lock (_dbLock)
        {
            List<AppHistoryRecord> items;
            lock (_gate)
            {
                if (_disposed || _cache.Count == 0 || !_dirty)
                {
                    return;
                }

                items = new List<AppHistoryRecord>(Math.Min(_cache.Count, 64));
                foreach (MutableAppHistoryEntry entry in _cache.Values)
                {
                    if (entry.IsDirty)
                    {
                        items.Add(entry.ToRecord());
                        entry.IsDirty = false;
                    }
                }

                _dirty = false;
            }

            if (items.Count == 0)
            {
                return;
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

    /// <summary>
    /// Warms up the SQLite database asynchronously off the UI thread so clicking the App History
    /// tab never blocks on initial file open or WAL journal recovery.
    /// </summary>
    public void PreloadAsync()
    {
        if (Volatile.Read(ref _loaded) || _disposed)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                EnsureLoaded();
            }
            catch (Exception)
            {
                // Best-effort preload; synchronous callers still invoke EnsureLoaded().
            }
        });
    }

    public Task ClearHistoryAsync()
    {
        DateTimeOffset since;
        lock (_gate)
        {
            _cache.Clear();
            _dirty = false;
            _trackingSinceUtc = DateTimeOffset.UtcNow;
            _mutationVersion++;
            since = _trackingSinceUtc;
        }

        return Task.Run(() =>
        {
            EnsureLoaded();
            lock (_dbLock)
            {
                if (_disposed)
                {
                    return;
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
        });
    }

    public void ClearHistory()
    {
        EnsureLoaded();
        lock (_dbLock)
        {
            DateTimeOffset since;
            lock (_gate)
            {
                _cache.Clear();
                _dirty = false;
                _trackingSinceUtc = DateTimeOffset.UtcNow;
                _mutationVersion++;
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

    private void InitializeAndLoadSingleConnection()
    {
        using var conn = OpenConnection();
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

        // Inspect PRAGMA table_info instead of throwing/catching SqliteException on every launch.
        bool hasExePath = false;
        using (var pragmaCmd = conn.CreateCommand())
        {
            pragmaCmd.CommandText = "PRAGMA table_info(app_history);";
            using SqliteDataReader colReader = pragmaCmd.ExecuteReader();
            while (colReader.Read())
            {
                if (string.Equals(colReader.GetString(1), "exe_path", StringComparison.OrdinalIgnoreCase))
                {
                    hasExePath = true;
                    break;
                }
            }
        }

        if (!hasExePath)
        {
            using var alter = conn.CreateCommand();
            alter.CommandText = "ALTER TABLE app_history ADD COLUMN exe_path TEXT NOT NULL DEFAULT '';";
            alter.ExecuteNonQuery();
        }

        DateTimeOffset since;
        using (var readSince = conn.CreateCommand())
        {
            readSince.CommandText = "SELECT value FROM metadata WHERE key = 'tracking_since_utc';";
            object? val = readSince.ExecuteScalar();
            if (val is string s && DateTimeOffset.TryParse(s, out DateTimeOffset parsed))
            {
                since = parsed;
            }
            else
            {
                since = DateTimeOffset.UtcNow;
                using var writeSince = conn.CreateCommand();
                writeSince.CommandText = "INSERT OR REPLACE INTO metadata (key, value) VALUES ('tracking_since_utc', $since);";
                writeSince.Parameters.AddWithValue("$since", since.ToString("O"));
                writeSince.ExecuteNonQuery();
            }
        }

        using var loadCmd = conn.CreateCommand();
        loadCmd.CommandText = "SELECT app_key, display_name, publisher, is_gui_app, cpu_time_sec, network_bytes, disk_bytes, last_seen_utc, exe_path FROM app_history;";
        using SqliteDataReader reader = loadCmd.ExecuteReader();
        lock (_gate)
        {
            _trackingSinceUtc = since;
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
                _cache[key] = new MutableAppHistoryEntry(key, name, pub, isGui, cpu, net, disk, seen, exePath);
            }

            _mutationVersion++;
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
