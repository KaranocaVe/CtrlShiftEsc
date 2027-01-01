using System.Text.Json;
using Avalonia.Headless.XUnit;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Services;
using CtrlShiftEsc.UI.ViewModels;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CtrlShiftEsc.UI.Tests;

[Trait("Category", "Integration")]
public sealed class PersistenceAndConcurrencyTests
{
    [Fact]
    public void AppHistoryStore_CorruptZeroByteTruncatedAndGarbageDbs_QuarantineAndRecoverCleanly()
    {
        using var tmp = new TempTestDirectory("corrupt-sqlite");

        // 1. Zero-byte empty file -> opens cleanly as empty SQLite DB.
        string zeroDb = Path.Combine(tmp.DirectoryPath, "zero", "app_history.db");
        Directory.CreateDirectory(Path.GetDirectoryName(zeroDb)!);
        File.WriteAllBytes(zeroDb, []);
        using (var store = new AppHistoryStore(zeroDb))
        {
            Assert.Empty(store.GetSnapshot(includeAllProcesses: true));
            store.AccumulateSample("ok.app", "OK App", "Pub", true, 1.5, 100, 200);
            store.Flush();
            Assert.False(store.IsPersistenceDegraded);
        }

        // 2. Random non-SQLite garbage bytes (SQLITE_NOTADB) -> quarantined and cleanly reinitialized.
        string garbageDb = Path.Combine(tmp.DirectoryPath, "garbage", "app_history.db");
        Directory.CreateDirectory(Path.GetDirectoryName(garbageDb)!);
        File.WriteAllBytes(garbageDb, "NOT_A_SQLITE_DATABASE_CORRUPTED_BYTES_0123456789"u8.ToArray());
        using (var store = new AppHistoryStore(garbageDb))
        {
            Assert.Empty(store.GetSnapshot(includeAllProcesses: true));
            Assert.False(store.IsPersistenceDegraded);
            store.AccumulateSample("recovered.app", "Recovered App", "Pub", true, 2.0, 512, 1024);
            store.Flush();
        }

        Assert.NotEmpty(Directory.GetFiles(Path.GetDirectoryName(garbageDb)!, "app_history.db.corrupt.*"));
        using (var reopened = new AppHistoryStore(garbageDb))
        {
            AppHistoryRecord rec = Assert.Single(reopened.GetSnapshot(includeAllProcesses: true));
            Assert.Equal("recovered.app", rec.AppKey);
            Assert.Equal(2.0, rec.CpuTimeSeconds, precision: 2);
        }

        // 3. Truncated SQLite header (valid magic, broken page layout) -> quarantined and reinitialized.
        string truncDb = Path.Combine(tmp.DirectoryPath, "trunc", "app_history.db");
        Directory.CreateDirectory(Path.GetDirectoryName(truncDb)!);
        byte[] badHeader = new byte[48];
        "SQLite format 3\0"u8.CopyTo(badHeader);
        badHeader[16] = 0xFF;
        badHeader[17] = 0xFF;
        File.WriteAllBytes(truncDb, badHeader);
        using (var store = new AppHistoryStore(truncDb))
        {
            Assert.Empty(store.GetSnapshot(includeAllProcesses: true));
            store.AccumulateSample("trunc.ok", "Trunc OK", "Pub", true, 1.0, 0, 100);
            store.Flush();
        }

        // 4. Corrupt interior B-tree page in an existing valid DB (SQLITE_CORRUPT) -> quarantined cleanly.
        string btreeDb = Path.Combine(tmp.DirectoryPath, "btree", "app_history.db");
        using (var seed = new AppHistoryStore(btreeDb))
        {
            for (int i = 0; i < 60; i++)
            {
                seed.AccumulateSample($"app{i}", $"App {i}", "Pub", true, i + 1, 4096, 8192);
            }

            seed.Flush();
        }

        SqliteConnection.ClearAllPools();
        byte[] raw = File.ReadAllBytes(btreeDb);
        // Scramble B-tree interior bytes while keeping SQLite header magic intact.
        for (int i = 100; i < raw.Length; i++)
        {
            raw[i] = (byte)(raw[i] ^ 0xA5);
        }

        File.WriteAllBytes(btreeDb, raw);
        using (var store = new AppHistoryStore(btreeDb))
        {
            Assert.Empty(store.GetSnapshot(includeAllProcesses: true));
            store.AccumulateSample("post.corrupt", "Post Corrupt", "Pub", true, 3.0, 10, 20);
            store.Flush();
        }

        Assert.NotEmpty(Directory.GetFiles(Path.GetDirectoryName(btreeDb)!, "app_history.db.corrupt.*"));
    }

    [Fact]
    public void AppHistoryStore_CorruptNaNAndHugeBytesRows_NeverPoisonTotalsOrOverflowSort()
    {
        using var tmp = new TempTestDirectory("nan-huge-sqlite");
        string dbPath = Path.Combine(tmp.DirectoryPath, "app_history.db");

        // Initialize schema first.
        using (var init = new AppHistoryStore(dbPath))
        {
            _ = init.GetSnapshot(includeAllProcesses: true);
        }

        // Directly inject malformed rows: +Inf/-Inf IEEE floats (SQLite converts NaN to NULL,
        // while +/-9e999 store actual non-finite +/-Infinity in REAL NOT NULL columns) and huge long.MaxValue bytes.
        using (var conn = new SqliteConnection($"Data Source={dbPath}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO app_history (app_key, display_name, publisher, is_gui_app, cpu_time_sec, network_bytes, disk_bytes, last_seen_utc, exe_path)
                VALUES
                  ('inf.app', 'Inf App', 'Pub', 1, 9e999, 1024, 2048, '2026-01-01T00:00:00Z', ''),
                  ('neg.zero', 'Neg Zero', 'Pub', 1, -9e999, -100, -200, '2026-01-01T00:00:00Z', ''),
                  ('huge.a', 'Huge A', 'Pub', 1, 1.0, 9223372036854775800, 9223372036854775800, '2026-01-01T00:00:00Z', ''),
                  ('huge.b', 'Huge B', 'Pub', 1, 1.0, 100, 100, '2026-01-01T00:00:00Z', '');
                """;
            cmd.ExecuteNonQuery();
        }

        using var store = new AppHistoryStore(dbPath);
        IReadOnlyList<AppHistoryRecord> rows = store.GetSnapshot(includeAllProcesses: true);

        // neg.zero has 0 usable metrics -> pruned cleanly.
        Assert.DoesNotContain(rows, static r => r.AppKey == "neg.zero");

        // inf.app had +Infinity CPU repaired to 0.0 (never Infinity) while preserving valid net/disk bytes.
        AppHistoryRecord infRow = Assert.Single(rows, static r => r.AppKey == "inf.app");
        Assert.True(double.IsFinite(infRow.CpuTimeSeconds));
        Assert.Equal(0.0, infRow.CpuTimeSeconds);

        // Accumulating onto repaired inf.app must produce a finite sum, never Infinity!
        store.AccumulateSample("inf.app", "Inf App", "Pub", true, 2.5, 0, 0);
        AppHistoryRecord infAfter = Assert.Single(store.GetSnapshot(includeAllProcesses: true), static r => r.AppKey == "inf.app");
        Assert.Equal(2.5, infAfter.CpuTimeSeconds, precision: 2);

        // huge.a (2 * ~long.MaxValue) must sort BEFORE huge.b (200) without signed Int64 overflow!
        int idxA = rows.ToList().FindIndex(static r => r.AppKey == "huge.a");
        int idxB = rows.ToList().FindIndex(static r => r.AppKey == "huge.b");
        Assert.True(idxA >= 0 && idxB >= 0 && idxA < idxB, $"Expected huge.a ({idxA}) before huge.b ({idxB}).");
    }

    [Fact]
    public void AppHistoryStore_TransientExclusiveLock_PreservesDirtyFlagsUntilCommitSucceeds()
    {
        using var tmp = new TempTestDirectory("busy-durability");
        string dbPath = Path.Combine(tmp.DirectoryPath, "app_history.db");

        using var store = new AppHistoryStore(dbPath);
        store.AccumulateSample("seed.app", "Seed", "Pub", true, 1.0, 0, 0);
        store.Flush();
        Assert.False(store.HasPendingDirtyEntries);

        // Hold an EXCLUSIVE lock on a separate connection so Flush() cannot commit immediately.
        // Use a short lock by overriding file read-only on the DB file to test deterministic commit failure
        // without waiting 5s on busy_timeout.
        SqliteConnection.ClearAllPools();
        File.SetAttributes(dbPath, File.GetAttributes(dbPath) | FileAttributes.ReadOnly);
        try
        {
            store.AccumulateSample("durable.app", "Durable App", "Pub", true, 3.25, 4096, 8192);
            Assert.True(store.HasPendingDirtyEntries);

            // This Flush encounters read-only/write error -> MUST NOT throw AND MUST NOT lose IsDirty!
            store.Flush();
            Assert.True(store.HasPendingDirtyEntries, "Dirty flag must be preserved when SQLite commit fails.");
        }
        finally
        {
            File.SetAttributes(dbPath, File.GetAttributes(dbPath) & ~FileAttributes.ReadOnly);
        }

        // Verify in-memory data is still completely intact.
        AppHistoryRecord memRec = Assert.Single(
            store.GetSnapshot(includeAllProcesses: true),
            static r => r.AppKey == "durable.app");
        Assert.Equal(3.25, memRec.CpuTimeSeconds, precision: 2);
    }

    [Fact]
    public void ReadOnlyProfileDirectory_SettingsServiceAndAppHistoryStore_DegradeGracefullyWithoutCrashing()
    {
        // Root on Linux containers ignores chmod 0555; skip permission test only when running as uid 0.
        if (!OperatingSystem.IsWindows() && Environment.UserName == "root")
        {
            Assert.Skip("Root user bypasses POSIX read-only directory permissions.");
        }

        using var tmp = new TempTestDirectory("readonly-profile");
        string roDir = Path.Combine(tmp.DirectoryPath, "ro");
        Directory.CreateDirectory(roDir);

        string settingsFile = Path.Combine(roDir, "settings.json");
        string dbFile = Path.Combine(roDir, "app_history.db");

        if (OperatingSystem.IsWindows())
        {
            // On Windows, pre-create read-only target files to verify non-crashing degradation.
            File.WriteAllText(settingsFile, "{}");
            File.WriteAllBytes(dbFile, []);
            File.SetAttributes(settingsFile, FileAttributes.ReadOnly);
            File.SetAttributes(dbFile, FileAttributes.ReadOnly);
        }
        else
        {
            File.SetUnixFileMode(roDir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        try
        {
            var settings = new SettingsService(roDir);
            settings.Current.UpdateSpeed = UpdateSpeedOption.Low;
            settings.Save();
            settings.Flush();
            settings.RestoreDefaults();
            if (!OperatingSystem.IsWindows())
            {
                Assert.True(settings.IsPersistenceDegraded);
            }

            using var history = new AppHistoryStore(dbFile);
            Assert.Empty(history.GetSnapshot(includeAllProcesses: true));
            history.AccumulateSample("mem.only", "Mem Only", "Pub", true, 1.5, 128, 256);
            history.Flush();
            AppHistoryRecord inMem = Assert.Single(history.GetSnapshot(includeAllProcesses: true));
            Assert.Equal("mem.only", inMem.AppKey);
            history.ClearHistory();
            Assert.Empty(history.GetSnapshot(includeAllProcesses: true));
        }
        finally
        {
            if (OperatingSystem.IsWindows())
            {
                if (File.Exists(settingsFile)) File.SetAttributes(settingsFile, FileAttributes.Normal);
                if (File.Exists(dbFile)) File.SetAttributes(dbFile, FileAttributes.Normal);
            }
            else
            {
                File.SetUnixFileMode(roDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
    }

    [Fact]
    public async Task SettingsService_DeferredSaveRacingRestoreDefaults_NeverOverwritesNewerDefaults()
    {
        using var tmp = new TempTestDirectory("settings-race");
        var service = new SettingsService(tmp.DirectoryPath) { DeferDiskWrites = true };
        CancellationToken ct = TestContext.Current.CancellationToken;

        for (int round = 0; round < 20; round++)
        {
            // Schedule deferred write with non-default settings.
            service.Current.UpdateSpeed = UpdateSpeedOption.Low;
            service.Current.Theme = AppThemeOption.Light;
            service.Current.NavPaneExpanded = false;
            service.Save();

            // Immediately race background Flush() against RestoreDefaults().
            Task flushTask = Task.Run(() => service.Flush(), ct);
            service.RestoreDefaults();
            await flushTask;
        }

        // Wait past the 200ms background debounce window to ensure no stale deferred write overwrites defaults.
        await Task.Delay(320, ct);
        service.Flush();

        string raw = await File.ReadAllTextAsync(service.SettingsPath, ct);
        using JsonDocument doc = JsonDocument.Parse(raw);
        Assert.Equal("Normal", doc.RootElement.GetProperty("updateSpeed").GetString());
        Assert.Equal("System", doc.RootElement.GetProperty("theme").GetString());
        Assert.True(doc.RootElement.GetProperty("navPaneExpanded").GetBoolean());
    }

    [Fact]
    public async Task AppHistoryStore_8ThreadHighContentionStress_AndAtomicDispose_NeverThrows()
    {
        using var tmp = new TempTestDirectory("history-8thread");
        string dbPath = Path.Combine(tmp.DirectoryPath, "app_history.db");
        CancellationToken ct = TestContext.Current.CancellationToken;

        using var store = new AppHistoryStore(dbPath);
        store.PreloadAsync();

        var tasks = new List<Task>();
        for (int t = 0; t < 4; t++)
        {
            int tid = t;
            tasks.Add(Task.Run(() =>
            {
                var batch = new List<(string, string, string, bool, double, long, long, string?)>(8);
                for (int i = 0; i < 150; i++)
                {
                    batch.Clear();
                    for (int k = 0; k < 4; k++)
                    {
                        string key = $"stress-{tid}-{k}.app";
                        batch.Add((key, $"Stress {tid}-{k}", "Pub", true, 0.1, 256, 512, $"/Apps/{key}"));
                    }

                    store.AccumulateBatch(batch);
                }
            }, ct));
        }

        for (int f = 0; f < 2; f++)
        {
            tasks.Add(Task.Run(() =>
            {
                for (int i = 0; i < 30; i++)
                {
                    store.Flush();
                    _ = store.GetSnapshot(includeAllProcesses: true);
                    Thread.Sleep(2);
                }
            }, ct));
        }

        tasks.Add(Task.Run(() =>
        {
            for (int i = 0; i < 6; i++)
            {
                store.ClearHistory();
                Thread.Sleep(10);
            }
        }, ct));

        tasks.Add(Task.Run(() =>
        {
            long prev = -1;
            for (int i = 0; i < 100; i++)
            {
                long cur = store.MutationVersion;
                Assert.True(cur >= prev, $"MutationVersion regressed from {prev} to {cur}.");
                prev = cur;
            }
        }, ct));

        await Task.WhenAll(tasks);

        // Final deterministic write + atomic Dispose must persist cleanly to SQLite.
        store.AccumulateSample("final.marker", "Final Marker", "Pub", true, 5.0, 1024, 2048);
        store.Dispose();

        using var verify = new AppHistoryStore(dbPath);
        AppHistoryRecord? marker = verify
            .GetSnapshot(includeAllProcesses: true)
            .FirstOrDefault(static r => r.AppKey == "final.marker");
        Assert.NotNull(marker);
        Assert.Equal(5.0, marker!.CpuTimeSeconds, precision: 2);
    }

    [AvaloniaFact]
    public async Task MainWindowViewModel_GapDetectedOnNonProcessesTick_ReseedsWithoutChargingSleepSpike()
    {
        using var tmp = new TempTestDirectory("gap-reseed");
        using var fixture = FixtureLocator.CreateSyntheticFixtureClient();
        SystemSnapshot baseSnap = await fixture.SampleAsync(SamplingMask.All, TestContext.Current.CancellationToken);

        ProcessInfo worker = baseSnap.Processes[0] with
        {
            Pid = 7777,
            StartTimeNs = 777_000,
            Name = "SleepWorker",
            DisplayName = "SleepWorker",
            GroupKey = "SleepWorker.app",
            Tier = ProcessTier.App,
            CpuTimeMs = MetricValue<ulong>.Available(1000),
            DiskReadBytesPerSec = MetricValue<double>.Available(0),
            DiskWriteBytesPerSec = MetricValue<double>.Available(0),
            NetRxBytesPerSec = MetricValue<double>.Available(0),
            NetTxBytesPerSec = MetricValue<double>.Available(0),
        };

        using var client = new SteppingSnapshotClient(baseSnap.Capabilities, (tick, mask) => tick switch
        {
            // Tick 0: initial seed (ElapsedMs == 0)
            0 => baseSnap with { Sequence = 1, IncludeMask = mask, ElapsedMs = 0, GapDetected = false, Processes = [worker with { CpuTimeMs = MetricValue<ulong>.Available(1000) }] },
            // Tick 1: normal 1s tick -> +200ms CPU (0.2s accumulated)
            1 => baseSnap with { Sequence = 2, IncludeMask = mask, ElapsedMs = 1000, GapDetected = false, Processes = [worker with { CpuTimeMs = MetricValue<ulong>.Available(1200) }] },
            // Tick 2: machine woke from sleep while on Performance/Settings tab (GapDetected = true, Processes = [])
            2 => baseSnap with { Sequence = 3, IncludeMask = SamplingMask.SystemSummary, ElapsedMs = 60_000, GapDetected = true, Processes = [] },
            // Tick 3: first Processes tick after sleep wake -> CpuTimeMs jumped by +5000ms during sleep; MUST re-seed, NOT charge!
            3 => baseSnap with { Sequence = 4, IncludeMask = mask, ElapsedMs = 1000, GapDetected = false, Processes = [worker with { CpuTimeMs = MetricValue<ulong>.Available(6200) }] },
            // Tick 4: next normal 1s tick -> +300ms CPU (total should be 0.2 + 0.3 = 0.5s, NOT 5.5s!)
            _ => baseSnap with { Sequence = (ulong)(tick + 1), IncludeMask = mask, ElapsedMs = 1000, GapDetected = false, Processes = [worker with { CpuTimeMs = MetricValue<ulong>.Available(6500) }] },
        });

        SettingsService settings = tmp.CreateSettingsService();
        using AppHistoryStore history = tmp.CreateAppHistoryStore();
        using var vm = new MainWindowViewModel(client, settings, history, NavPage.Processes);

        for (int i = 0; i < 5; i++)
        {
            await vm.RequestImmediateRefreshAsync();
            DispatcherPump.Flush();
        }

        AppHistoryRecord rec = Assert.Single(
            history.GetSnapshot(includeAllProcesses: true),
            static r => r.AppKey == "SleepWorker.app");
        Assert.InRange(rec.CpuTimeSeconds, 0.45, 0.55);
    }
}
