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
    static AppHistoryStore()
    {
        // Statically root SQLitePCLRaw's native provider under .NET NativeAOT (PublishAot=true),
        // where Microsoft.Data.Sqlite's reflection-based Type.GetType("SQLitePCL.Batteries_V2")
        // would otherwise be trimmed away at publish time.
        SQLitePCL.Batteries_V2.Init();
    }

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
        public long EntryVersion;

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

    private readonly string _dbPath;
    private readonly string _connectionString;
    private readonly Lock _gate = new();
    private readonly Lock _dbLock = new();
    private readonly Dictionary<string, MutableAppHistoryEntry> _cache = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _trackingSinceUtc;
    private long _mutationVersion;
    private bool _loaded;
    private bool _dirty;
    private bool _disposed;
    private bool _persistenceDisabled;

    public AppHistoryStore(string? customDbPath = null)
    {
        string dbPath = customDbPath ?? Path.Combine(SettingsService.GetDefaultDataDirectory(), "app_history.db");
        _dbPath = dbPath;
        string? dir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(dir))
        {
            try
            {
                Directory.CreateDirectory(dir);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                _persistenceDisabled = true;
            }
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Default,
        }.ToString();

        _trackingSinceUtc = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// True when the SQLite backend could not be opened or written (e.g. read-only profile dir)
    /// and the store has fallen back cleanly to in-memory session tracking.
    /// </summary>
    public bool IsPersistenceDegraded => Volatile.Read(ref _persistenceDisabled);

    internal bool HasPendingDirtyEntries
    {
        get
        {
            lock (_gate)
            {
                return _dirty;
            }
        }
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

            if (Volatile.Read(ref _persistenceDisabled))
            {
                Volatile.Write(ref _loaded, true);
                return;
            }

            try
            {
                InitializeAndLoadSingleConnection();
            }
            catch (SqliteException ex) when (IsCorruptionOrSchemaError(ex))
            {
                // Automatically quarantine a corrupt/truncated SQLite DB and reinitialize cleanly
                // so a broken file on disk never crashes the application.
                if (TryQuarantineCorruptDatabase(_dbPath))
                {
                    try
                    {
                        InitializeAndLoadSingleConnection();
                    }
                    catch (Exception)
                    {
                        Volatile.Write(ref _persistenceDisabled, true);
                    }
                }
                else
                {
                    Volatile.Write(ref _persistenceDisabled, true);
                }
            }
            catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
            {
                // Read-only directory/file or inaccessible storage: degrade gracefully to in-memory tracking.
                Volatile.Write(ref _persistenceDisabled, true);
            }

            Volatile.Write(ref _loaded, true);
        }
    }

    private static bool IsCorruptionOrSchemaError(SqliteException ex)
    {
        // SQLITE_CORRUPT (11), SQLITE_NOTADB (26), SQLITE_ERROR (1, e.g. missing column/table corruption)
        return ex.SqliteErrorCode is 11 or 26 ||
               ex.Message.Contains("not a database", StringComparison.OrdinalIgnoreCase) ||
               ex.Message.Contains("malformed", StringComparison.OrdinalIgnoreCase) ||
               ex.Message.Contains("corrupt", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryQuarantineCorruptDatabase(string dbPath)
    {
        try
        {
            SqliteConnection.ClearAllPools();
            if (!File.Exists(dbPath))
            {
                return false;
            }

            string stamp = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss");
            string backupPath = $"{dbPath}.corrupt.{stamp}";
            File.Move(dbPath, backupPath, overwrite: true);

            foreach (string suffix in new[] { "-wal", "-shm", "-journal" })
            {
                string sidecar = dbPath + suffix;
                if (File.Exists(sidecar))
                {
                    try
                    {
                        File.Delete(sidecar);
                    }
                    catch
                    {
                        // Best-effort sidecar cleanup
                    }
                }
            }

            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public IReadOnlyList<AppHistoryRecord> GetSnapshot(bool includeAllProcesses)
    {
        List<AppHistoryRecord> result = GetSnapshotUnsorted(includeAllProcesses);
        result.Sort(static (a, b) =>
        {
            int cmp = b.CpuTimeSeconds.CompareTo(a.CpuTimeSeconds);
            if (cmp != 0)
            {
                return cmp;
            }

            // Use UInt128-safe unsigned addition so large byte totals near long.MaxValue never overflow.
            ulong aBytes = (ulong)Math.Max(0L, a.DiskBytes) + (ulong)Math.Max(0L, a.NetworkBytes);
            ulong bBytes = (ulong)Math.Max(0L, b.DiskBytes) + (ulong)Math.Max(0L, b.NetworkBytes);
            return bBytes.CompareTo(aBytes);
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
        (string normName, string normExe, bool isHelperMeta) = NormalizeMetadata(appKey, displayName, exePath);
        bool hasUsageDelta = safeCpu > 0 || safeNet > 0 || safeDisk > 0;

        if (_cache.TryGetValue(appKey, out MutableAppHistoryEntry? existing))
        {
            bool changed = hasUsageDelta;
            if (!string.IsNullOrWhiteSpace(normName) &&
                !string.Equals(existing.DisplayName, normName, StringComparison.Ordinal) &&
                (!isHelperMeta || IsHelperLikeName(existing.DisplayName)))
            {
                existing.DisplayName = normName;
                changed = true;
            }

            if (!string.IsNullOrWhiteSpace(publisher) &&
                !string.Equals(existing.Publisher, publisher, StringComparison.Ordinal))
            {
                existing.Publisher = publisher;
                changed = true;
            }

            if (isGuiApp && !existing.IsGuiApp)
            {
                existing.IsGuiApp = true;
                changed = true;
            }

            if (!string.IsNullOrWhiteSpace(normExe) &&
                !string.Equals(existing.ExePath, normExe, StringComparison.Ordinal) &&
                (string.IsNullOrWhiteSpace(existing.ExePath) || !isHelperMeta || IsSubprocessHelperPath(appKey, existing.ExePath)))
            {
                existing.ExePath = normExe;
                changed = true;
            }

            if (hasUsageDelta)
            {
                existing.CpuTimeSeconds += safeCpu;
                existing.NetworkBytes += safeNet;
                existing.DiskBytes += safeDisk;
                existing.LastSeenUtc = now;
            }

            if (changed)
            {
                existing.IsDirty = true;
                existing.EntryVersion++;
                _dirty = true;
                _mutationVersion++;
            }
        }
        else
        {
            _cache[appKey] = new MutableAppHistoryEntry(
                appKey,
                string.IsNullOrWhiteSpace(normName) ? appKey : normName,
                publisher,
                isGuiApp,
                safeCpu,
                safeNet,
                safeDisk,
                now,
                normExe)
            {
                IsDirty = true,
                EntryVersion = 1,
            };

            _dirty = true;
            _mutationVersion++;
        }
    }

    internal static (string DisplayName, string ExePath, bool IsHelperMetadata) NormalizeMetadata(
        string appKey,
        string? displayName,
        string? exePath)
    {
        string trimmedName = displayName?.Trim() ?? string.Empty;
        string trimmedExe = exePath?.Trim() ?? string.Empty;
        bool helperPath = IsSubprocessHelperPath(appKey, trimmedExe);
        bool helperName = IsHelperLikeName(trimmedName);
        bool isHelperMetadata = helperPath || helperName;

        if (appKey.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
        {
            string bundleTitle = appKey[..^4].Trim();
            int outerIdx = trimmedExe.IndexOf(".app/", StringComparison.OrdinalIgnoreCase);
            if (outerIdx > 0)
            {
                trimmedExe = trimmedExe[..(outerIdx + 4)];
            }

            if (string.IsNullOrWhiteSpace(trimmedName) || isHelperMetadata)
            {
                trimmedName = bundleTitle;
            }
        }

        return (trimmedName, trimmedExe, isHelperMetadata);
    }

    internal static bool IsSubprocessHelperPath(string appKey, string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return false;
        }

        string p = exePath.Trim();
        if (appKey.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
        {
            int outerIdx = p.IndexOf(".app/", StringComparison.OrdinalIgnoreCase);
            if (outerIdx > 0)
            {
                string inside = p[(outerIdx + 5)..];
                if (inside.Contains(".app/", StringComparison.OrdinalIgnoreCase) ||
                    inside.StartsWith("Contents/Frameworks/", StringComparison.OrdinalIgnoreCase) ||
                    inside.StartsWith("Contents/Helpers/", StringComparison.OrdinalIgnoreCase) ||
                    inside.StartsWith("Contents/Resources/", StringComparison.OrdinalIgnoreCase) ||
                    inside.StartsWith("Contents/PlugIns/", StringComparison.OrdinalIgnoreCase) ||
                    inside.StartsWith("Contents/XPCServices/", StringComparison.OrdinalIgnoreCase) ||
                    inside.StartsWith("Contents/Library/", StringComparison.OrdinalIgnoreCase) ||
                    inside.Contains("Crashpad", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return p.Contains("crashpad", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsHelperLikeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        return name.Contains("Helper", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Crashpad", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Renderer", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("AppLauncher", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("-host", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Updater", StringComparison.OrdinalIgnoreCase);
    }

    public void Flush()
    {
        FlushCore(markDisposedAfterExtract: false);
    }

    private void FlushCore(bool markDisposedAfterExtract)
    {
        if (!markDisposedAfterExtract && !Volatile.Read(ref _loaded))
        {
            return;
        }

        lock (_dbLock)
        {
            List<(string Key, AppHistoryRecord Record, long SeenVersion)> items;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                if (markDisposedAfterExtract)
                {
                    _disposed = true;
                }

                if (Volatile.Read(ref _persistenceDisabled) || _cache.Count == 0 || !_dirty)
                {
                    return;
                }

                // Snapshot dirty entries WITHOUT clearing IsDirty until SQLite commits successfully,
                // so transient SQLITE_BUSY / I/O errors never silently drop accumulated deltas.
                items = new List<(string, AppHistoryRecord, long)>(Math.Min(_cache.Count, 64));
                foreach (MutableAppHistoryEntry entry in _cache.Values)
                {
                    if (entry.IsDirty)
                    {
                        items.Add((entry.AppKey, entry.ToRecord(), entry.EntryVersion));
                    }
                }
            }

            if (items.Count == 0)
            {
                return;
            }

            try
            {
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

                foreach ((_, AppHistoryRecord item, _) in items)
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

                // Commit succeeded: clear IsDirty ONLY for entries whose version did not advance mid-flush.
                lock (_gate)
                {
                    foreach ((string key, _, long seenVersion) in items)
                    {
                        if (_cache.TryGetValue(key, out MutableAppHistoryEntry? entry) &&
                            entry.EntryVersion == seenVersion)
                        {
                            entry.IsDirty = false;
                        }
                    }

                    bool anyStillDirty = false;
                    foreach (MutableAppHistoryEntry entry in _cache.Values)
                    {
                        if (entry.IsDirty)
                        {
                            anyStillDirty = true;
                            break;
                        }
                    }

                    _dirty = anyStillDirty;
                }
            }
            catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
            {
                // Keep IsDirty/_dirty intact so a subsequent Flush retries once the lock or fault clears.
                if (ex is UnauthorizedAccessException ||
                    (ex is SqliteException se && se.SqliteErrorCode is 8 or 14)) // SQLITE_READONLY / SQLITE_CANTOPEN
                {
                    Volatile.Write(ref _persistenceDisabled, true);
                }
            }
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
        return Task.Run(ClearHistory);
    }

    public void ClearHistory()
    {
        lock (_dbLock)
        {
            if (_disposed)
            {
                return;
            }

            DateTimeOffset since;
            lock (_gate)
            {
                _cache.Clear();
                _dirty = false;
                _trackingSinceUtc = DateTimeOffset.UtcNow;
                _mutationVersion++;
                Volatile.Write(ref _loaded, true);
                since = _trackingSinceUtc;
            }

            if (Volatile.Read(ref _persistenceDisabled))
            {
                return;
            }

            try
            {
                using var conn = OpenConnection();
                EnsureSchemaUnlocked(conn);
                using SqliteTransaction tx = conn.BeginTransaction();
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    DELETE FROM app_history;
                    INSERT INTO metadata (key, value) VALUES ('tracking_since_utc', $since)
                    ON CONFLICT(key) DO UPDATE SET value = excluded.value;
                    """;
                cmd.Parameters.AddWithValue("$since", since.ToString("O"));
                cmd.ExecuteNonQuery();
                tx.Commit();
            }
            catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
            {
                if (ex is UnauthorizedAccessException ||
                    (ex is SqliteException se && se.SqliteErrorCode is 8 or 14))
                {
                    Volatile.Write(ref _persistenceDisabled, true);
                }
            }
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

    private static void EnsureSchemaUnlocked(SqliteConnection conn)
    {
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
    }

    private void InitializeAndLoadSingleConnection()
    {
        using var conn = OpenConnection();
        EnsureSchemaUnlocked(conn);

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

        var zeroKeysToPrune = new List<string>();
        using var loadCmd = conn.CreateCommand();
        loadCmd.CommandText = "SELECT app_key, display_name, publisher, is_gui_app, cpu_time_sec, network_bytes, disk_bytes, last_seen_utc, exe_path FROM app_history;";
        using SqliteDataReader reader = loadCmd.ExecuteReader();
        lock (_gate)
        {
            _trackingSinceUtc = since;
            while (reader.Read())
            {
                string key = reader.GetString(0);
                string rawName = reader.GetString(1);
                string pub = reader.GetString(2);
                bool isGui = reader.GetInt64(3) != 0;
                double rawCpu = reader.IsDBNull(4) ? 0.0 : reader.GetDouble(4);
                double cpu = double.IsFinite(rawCpu) && rawCpu > 0.0 ? rawCpu : 0.0;
                long net = Math.Max(0L, reader.IsDBNull(5) ? 0L : reader.GetInt64(5));
                long disk = Math.Max(0L, reader.IsDBNull(6) ? 0L : reader.GetInt64(6));
                DateTimeOffset seen = DateTimeOffset.TryParse(reader.GetString(7), out DateTimeOffset parsed)
                    ? parsed
                    : DateTimeOffset.UtcNow;
                string rawExe = reader.IsDBNull(8) ? string.Empty : reader.GetString(8);

                // Drop zombie or corrupted non-finite rows recorded with zero usable resource metrics.
                if (cpu <= 0 && net <= 0 && disk <= 0)
                {
                    zeroKeysToPrune.Add(key);
                    continue;
                }

                // Auto-repair legacy corrupted helper display names / nested helper exe paths / non-finite values.
                (string normName, string normExe, _) = NormalizeMetadata(key, rawName, rawExe);
                string finalName = string.IsNullOrWhiteSpace(normName) ? rawName : normName;
                bool repaired = !string.Equals(finalName, rawName, StringComparison.Ordinal) ||
                                !string.Equals(normExe, rawExe, StringComparison.Ordinal) ||
                                !double.IsFinite(rawCpu) || rawCpu < 0.0;

                var entry = new MutableAppHistoryEntry(key, finalName, pub, isGui, cpu, net, disk, seen, normExe)
                {
                    IsDirty = repaired,
                    EntryVersion = repaired ? 1 : 0,
                };
                if (repaired)
                {
                    _dirty = true;
                }

                _cache[key] = entry;
            }

            _mutationVersion++;
        }

        if (zeroKeysToPrune.Count > 0)
        {
            using SqliteTransaction tx = conn.BeginTransaction();
            using var delCmd = conn.CreateCommand();
            delCmd.Transaction = tx;
            delCmd.CommandText = "DELETE FROM app_history WHERE app_key = $key;";
            SqliteParameter pKey = delCmd.Parameters.Add("$key", SqliteType.Text);
            for (int i = 0; i < zeroKeysToPrune.Count; i++)
            {
                pKey.Value = zeroKeysToPrune[i];
                delCmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    public void Dispose()
    {
        try
        {
            // Atomically mark _disposed = true when snapshotting the final dirty entries so no
            // concurrent AccumulateBatch can sneak in unflushed deltas during teardown.
            FlushCore(markDisposedAfterExtract: true);
        }
        catch (Exception)
        {
            lock (_gate)
            {
                _disposed = true;
            }
        }
    }
}
