using System.Buffers.Binary;
using System.Text;
using Avalonia.Headless.XUnit;
using CtrlShiftEsc.UI.Controls;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Services;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CtrlShiftEsc.UI.Tests;

[Trait("Category", "Unit")]
public sealed class ServicesAndHelpersContractTests
{
    [Fact]
    public async Task SettingsService_HandlesCorruptJsonTrailingCommasNullFieldsAndDeferredCoalescing()
    {
        using var tmp = new TempTestDirectory("settings-contracts");

        // 1. Corrupt JSON, literal "null", and truncated files recover cleanly to defaults.
        foreach (string badPayload in new[] { "{not valid json", "null", "{\"updateSpeed\":" })
        {
            Directory.CreateDirectory(tmp.SettingsDirectory);
            await File.WriteAllTextAsync(Path.Combine(tmp.SettingsDirectory, "settings.json"), badPayload, TestContext.Current.CancellationToken);
            var svc = tmp.CreateSettingsService();
            Assert.Equal(UpdateSpeedOption.Normal, svc.Current.UpdateSpeed);
            Assert.NotNull(svc.Current.WindowBounds);
            Assert.NotNull(svc.Current.RunMruHistory);
        }

        // 2. Trailing commas, comments, null WindowBounds/RunMruHistory, and future schemaVersion (>2) without .bak.
        string tolerantJson = """
            {
              // user comment
              "schemaVersion": 99,
              "updateSpeed": "Low",
              "windowBounds": null,
              "runMruHistory": null,
            }
            """;
        await File.WriteAllTextAsync(Path.Combine(tmp.SettingsDirectory, "settings.json"), tolerantJson, TestContext.Current.CancellationToken);
        var loaded = tmp.CreateSettingsService();
        Assert.Equal(99, loaded.Current.SchemaVersion);
        Assert.Equal(UpdateSpeedOption.Low, loaded.Current.UpdateSpeed);
        Assert.NotNull(loaded.Current.WindowBounds);
        Assert.NotNull(loaded.Current.RunMruHistory);
        Assert.False(File.Exists(Path.Combine(tmp.SettingsDirectory, "settings.v99.bak.json")));

        // 3. Deferred write coalescing + RestoreDefaults cancels pending stale deferred write.
        loaded.DeferDiskWrites = true;
        loaded.Current.UpdateSpeed = UpdateSpeedOption.Paused;
        loaded.Save();
        loaded.RestoreDefaults();
        await Task.Delay(320, TestContext.Current.CancellationToken);

        var afterDelay = tmp.CreateSettingsService();
        Assert.Equal(UpdateSpeedOption.Normal, afterDelay.Current.UpdateSpeed);

        // 4. All refresh intervals including invalid enum fallback.
        var s = new AppSettings();
        s.UpdateSpeed = UpdateSpeedOption.High;
        Assert.Equal(TimeSpan.FromMilliseconds(500), s.GetRefreshInterval());
        s.UpdateSpeed = UpdateSpeedOption.Normal;
        Assert.Equal(TimeSpan.FromMilliseconds(1000), s.GetRefreshInterval());
        s.UpdateSpeed = UpdateSpeedOption.Low;
        Assert.Equal(TimeSpan.FromMilliseconds(4000), s.GetRefreshInterval());
        s.UpdateSpeed = UpdateSpeedOption.Paused;
        Assert.Equal(Timeout.InfiniteTimeSpan, s.GetRefreshInterval());
        s.UpdateSpeed = (UpdateSpeedOption)999;
        Assert.Equal(TimeSpan.FromMilliseconds(1000), s.GetRefreshInterval());
    }

    [Fact]
    public void AppHistoryStore_MigratesLegacySchemaWithoutExePath_AndSanitizesMetadataAndNaN()
    {
        using var tmp = new TempTestDirectory("history-legacy-mig");
        string? dir = Path.GetDirectoryName(tmp.HistoryDbPath);
        Directory.CreateDirectory(dir!);

        // Create legacy DB WITHOUT the exe_path column and with corrupt timestamps.
        string connStr = new SqliteConnectionStringBuilder { DataSource = tmp.HistoryDbPath }.ToString();
        using (var conn = new SqliteConnection(connStr))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE metadata (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                INSERT INTO metadata VALUES ('tracking_since_utc', 'not-a-timestamp');
                CREATE TABLE app_history (
                    app_key TEXT PRIMARY KEY,
                    display_name TEXT NOT NULL,
                    publisher TEXT NOT NULL,
                    is_gui_app INTEGER NOT NULL,
                    cpu_time_sec REAL NOT NULL,
                    network_bytes INTEGER NOT NULL,
                    disk_bytes INTEGER NOT NULL,
                    last_seen_utc TEXT NOT NULL
                );
                INSERT INTO app_history VALUES ('Demo.app', 'Demo Helper', 'Demo', 1, 12.5, 100, 200, 'bad-date');
                """;
            cmd.ExecuteNonQuery();
        }

        using (var store = tmp.CreateAppHistoryStore())
        {
            IReadOnlyList<AppHistoryRecord> rows = store.GetSnapshot(includeAllProcesses: false);
            AppHistoryRecord demo = Assert.Single(rows);
            // Helper display name auto-repaired to bundle title "Demo"
            Assert.Equal("Demo", demo.DisplayName);

            // Real app metadata followed by helper sample must NOT regress to helper metadata,
            // and case-insensitive AppKey coalesces into the same row; NaN/Inf/negative deltas are clamped.
            store.AccumulateBatch(
            [
                ("demo.app", "Demo", "Demo Corp", true, double.NaN, -500, -100, "/Applications/Demo.app"),
                ("DEMO.APP", "Demo Helper (Renderer)", "", false, 2.5, 50, 100, "/Applications/Demo.app/Contents/Frameworks/Helper.app/Contents/MacOS/Helper"),
            ]);

            AppHistoryRecord updated = Assert.Single(store.GetSnapshot(includeAllProcesses: false));
            Assert.Equal("Demo", updated.DisplayName);
            Assert.Equal("/Applications/Demo.app", updated.ExePath);
            Assert.Equal(15.0, updated.CpuTimeSeconds, precision: 2);
            Assert.Equal(150, updated.NetworkBytes);
            Assert.Equal(300, updated.DiskBytes);
            Assert.True(updated.IsGuiApp);
            store.Flush();

            // Dispose flushes cleanly; post-dispose calls are safe no-ops.
            store.Dispose();
            store.AccumulateSample("x", "x", "", true, 1.0, 1, 1);
            store.ClearHistory();
            store.Flush();
        }
    }

    [Fact]
    public async Task SingleInstanceGuard_UnixSocketHandshakeStaleCleanupAndIdempotentDispose()
    {
        if (OperatingSystem.IsWindows())
        {
            using SingleInstanceGuard? guard = SingleInstanceGuard.TryAcquireOrSignalExisting();
            guard?.Dispose();
            guard?.Dispose();
            return;
        }

        // Keep Unix domain socket path well under macOS 104-byte sun_path limit.
        string sockPath = Path.Combine("/tmp", $"cse-t-{Guid.NewGuid():N}"[..18] + ".sock");
        try
        {
            // 1. Stale leftover socket file from a crashed process is deleted and rebound cleanly.
            await File.WriteAllTextAsync(sockPath, "stale", TestContext.Current.CancellationToken);
            using SingleInstanceGuard? primary = SingleInstanceGuard.TryAcquireUnixSocket(sockPath);
            Assert.NotNull(primary);
            Assert.True(File.Exists(sockPath));

            var activated = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            primary!.StartListening(() => activated.TrySetResult(true));

            // 2. Second instance connects, signals primary, and receives null.
            SingleInstanceGuard? secondary = SingleInstanceGuard.TryAcquireUnixSocket(sockPath);
            Assert.Null(secondary);

            bool woke = await activated.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
            Assert.True(woke);

            // 3. Dispose unlinks socket cleanly and is idempotent.
            primary.Dispose();
            primary.Dispose();
            Assert.False(File.Exists(sockPath));
        }
        finally
        {
            try
            {
                if (File.Exists(sockPath))
                {
                    File.Delete(sockPath);
                }
            }
            catch
            {
                // Best-effort temp socket cleanup.
            }
        }
    }

    [Fact]
    public void ShellLauncher_RejectsUnsafeUriSchemesAndMissingPaths_AndParsesCommands()
    {
        foreach (string badUrl in new[] { "", "   ", "file:///etc/passwd", "javascript:alert(1)", "ftp://example.com", "mailto:a@b.c", "not a url" })
        {
            (bool ok, _) = ShellLauncher.OpenUrl(badUrl);
            Assert.False(ok, $"Expected OpenUrl to reject '{badUrl}'.");
        }

        Assert.False(ShellLauncher.SearchOnline("   ").Ok);
        Assert.False(ShellLauncher.OpenFileLocation(null).Ok);
        Assert.False(ShellLauncher.OpenFileLocation("/nonexistent/path/to/file.bin").Ok);
        Assert.False(ShellLauncher.OpenFileProperties("   ").Ok);
        Assert.False(ShellLauncher.OpenFileProperties("/nonexistent/path/to/file.bin").Ok);
        Assert.False(ShellLauncher.OpenApplication("   ").Ok);
        Assert.False(ShellLauncher.OpenApplication("\"/nonexistent/Demo.app/Contents/MacOS/Demo\"").Ok);
        Assert.False(ShellLauncher.RunNewTask("   ", runElevated: false).Ok);

        Assert.Equal("foo bar", ShellLauncher.StripOuterQuotes("\"foo bar\""));
        Assert.Equal("plain", ShellLauncher.StripOuterQuotes("plain"));

        (string f1, string a1) = ShellLauncher.SplitCommand("\"/usr/bin/my tool\" --flag 1");
        Assert.Equal("/usr/bin/my tool", f1);
        Assert.Equal("--flag 1", a1);

        (string f2, string a2) = ShellLauncher.SplitWindowsCommand("\"C:\\Program Files\\App\\app.exe\" /arg");
        Assert.Equal(@"C:\Program Files\App\app.exe", f2);
        Assert.Equal("/arg", a2);
    }

    [AvaloniaFact]
    public void NativeIconProvider_ParsesXmlAndBinaryPlistsIcnsPrioritiesPathsAndBgraAlpha()
    {
        // XML plist parser
        byte[] xml = Encoding.UTF8.GetBytes("""
            <?xml version="1.0" encoding="UTF-8"?>
            <plist version="1.0"><dict>
              <key>CFBundleIconFile</key><string>AppIcon</string>
            </dict></plist>
            """);
        Assert.Equal("AppIcon", NativeIconProvider.TryReadXmlPlistIconName(xml));
        Assert.Null(NativeIconProvider.TryReadXmlPlistIconName(Encoding.UTF8.GetBytes("<plist><dict><key>Other</key><integer>1</integer></dict></plist>")));

        // Minimal synthetic valid bplist00: root dict { "CFBundleIconFile" => "MyIcon" }
        byte[] bplist = BuildMinimalBinaryPlist("CFBundleIconFile", "MyIcon");
        Assert.Equal("MyIcon", NativeIconProvider.TryReadBinaryPlistTopLevelString(bplist, "CFBundleIconFile"));
        Assert.Null(NativeIconProvider.TryReadBinaryPlistTopLevelString(bplist, "MissingKey"));
        Assert.Null(NativeIconProvider.TryReadBinaryPlistTopLevelString(new byte[16], "CFBundleIconFile"));

        // .icns chunk priority ordering: ic11/icp5 (0) preferred over ic09/ic14 (4)
        Assert.True(NativeIconProvider.GetIcnsChunkPriority("ic11"u8) < NativeIconProvider.GetIcnsChunkPriority("ic09"u8));
        Assert.True(NativeIconProvider.GetIcnsChunkPriority("icp5"u8) < NativeIconProvider.GetIcnsChunkPriority("ic14"u8));

        // Corrupt/truncated .icns returns null cleanly
        using var tmp = new TempTestDirectory("icns-bad");
        string badIcns = Path.Combine(tmp.DirectoryPath, "bad.icns");
        File.WriteAllBytes(badIcns, "NOTICNS!"u8.ToArray());
        Assert.Null(NativeIconProvider.DecodeBestIcnsPngStreamed(badIcns));

        // NormalizePathKey strips quotes on all OSes and collapses nested .app bundles on macOS
        string expectedKey = OperatingSystem.IsMacOS()
            ? "/Applications/Demo.app"
            : "/Applications/Demo.app/Contents/MacOS/Demo";
        Assert.Equal(
            expectedKey,
            NativeIconProvider.NormalizePathKey("\"/Applications/Demo.app/Contents/MacOS/Demo\""));

        // BGRA bitmap creation detects both premultiplied (RGB <= A) and straight alpha (RGB > A)
        byte[] premul = [50, 50, 50, 100, 0, 0, 0, 0, 255, 255, 255, 255, 10, 20, 30, 200];
        using var bmp1 = NativeIconProvider.CreateAvaloniaBitmapFromBgra(premul, 2, 2);
        Assert.Equal(2, bmp1.PixelSize.Width);

        byte[] unpremul = [255, 200, 150, 80, 0, 0, 0, 0, 255, 255, 255, 255, 200, 200, 200, 100];
        using var bmp2 = NativeIconProvider.CreateAvaloniaBitmapFromBgra(unpremul, 2, 2);
        Assert.Equal(2, bmp2.PixelSize.Height);
    }

    [Fact]
    public void CollectionReconciler_RingSeries_TableColumnLayout_AndMotionPolicyEdgeCases()
    {
        // CollectionReconciler: empty desired clears target; identical sequence emits 0 events; non-bulk reversal works.
        var obs = new System.Collections.ObjectModel.ObservableCollection<string>(["a", "b", "c", "d"]);
        int events = 0;
        obs.CollectionChanged += (_, _) => events++;
        CollectionReconciler.Reconcile(obs, ["a", "b", "c", "d"]);
        Assert.Equal(0, events);

        CollectionReconciler.Reconcile(obs, ["d", "c", "b", "a"], preserveItem: "missing");
        Assert.Equal(["d", "c", "b", "a"], obs);

        CollectionReconciler.Reconcile(obs, Array.Empty<string>());
        Assert.Empty(obs);

        // RingSeries: +/-Infinity filtering, all-negative MinValue, peak eviction back to 0.
        var ring = new RingSeries(3, "test");
        ring.Push(float.PositiveInfinity);
        ring.Push(float.NegativeInfinity);
        Assert.True(float.IsNaN(ring.LatestFinite));
        Assert.Equal(0f, ring.MaxValue());
        Assert.Equal(0, ring.CopyTo(Span<float>.Empty, out _));

        ring.Push(-10f);
        ring.Push(-5f);
        ring.Push(-2f);
        Assert.Equal(-10f, ring.MinValue());
        ring.PushGap();
        ring.PushGap();
        ring.PushGap();
        Assert.Equal(0f, ring.MaxValue());

        // TableColumnLayout edge cases
        Assert.Throws<ArgumentOutOfRangeException>(() => new TableColumnLayout(0));
        var layout = new TableColumnLayout(3);
        layout.ConfigureFlexColumn(0, 120);
        layout.SetColumn(0, 150, visible: true);
        layout.SetColumn(1, 80, visible: true);
        layout.SetColumn(2, 60, visible: false);
        layout.NotifyChanged();
        Assert.Equal(1, layout.LastVisibleColumnIndex);
        layout.SetViewportWidth(150);
        Assert.Equal(120, layout.GetColumnWidth(0));
        layout.SetViewportWidth(double.NaN);
        Assert.Equal(150, layout.GetColumnWidth(0));
        layout.SetColumn(0, 150, visible: false);
        layout.SetColumn(1, 80, visible: false);
        layout.NotifyChanged();
        Assert.Equal(-1, layout.LastVisibleColumnIndex);
        Assert.Equal(0, layout.GetTotalWidth());
        Assert.Equal(0, layout.GetColumnWidth(99));

        // MotionPolicy precedence: ForceDisabled overrides OverrideEnabled.
        bool? origOverride = MotionPolicy.OverrideEnabled;
        bool origForce = MotionPolicy.ForceDisabled;
        try
        {
            MotionPolicy.ForceDisabled = false;
            MotionPolicy.OverrideEnabled = true;
            Assert.True(MotionPolicy.IsEnabled);
            MotionPolicy.ForceDisabled = true;
            Assert.False(MotionPolicy.IsEnabled);
            MotionPolicy.ForceDisabled = false;
            MotionPolicy.OverrideEnabled = false;
            Assert.False(MotionPolicy.IsEnabled);
        }
        finally
        {
            MotionPolicy.OverrideEnabled = origOverride;
            MotionPolicy.ForceDisabled = origForce;
        }
    }

    [Fact]
    public async Task BackgroundMemoryTrimmerAndGpuPurgeScheduler_ResilientToExceptionsAndZeroDebounce()
    {
        long now = 10_000;
        int trimCalls = 0;
        var trimDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var trimmer = new BackgroundMemoryTrimmer(
            debounceDelay: TimeSpan.Zero,
            cooldown: TimeSpan.FromMilliseconds(50),
            customTrimAction: _ =>
            {
                int n = Interlocked.Increment(ref trimCalls);
                if (n == 1)
                {
                    throw new InvalidOperationException("Simulated trim fault");
                }

                trimDone.TrySetResult(true);
            },
            clockMsProvider: () => Volatile.Read(ref now));

        trimmer.NotifySuspended(true);
        // Wait for first failing trim to run, then advance synthetic clock past cooldown and ensure second trim runs.
        await Task.Delay(40, TestContext.Current.CancellationToken);
        trimmer.NotifySuspended(false);
        Volatile.Write(ref now, 11_000);
        trimmer.NotifySuspended(true);
        Assert.True(await trimDone.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
        Assert.Equal(2, Volatile.Read(ref trimCalls));

        // GpuPurgeScheduler: FullUnlocked sets idle cooldown and survives callback exception.
        long gpuNow = 50_000;
        var dispatched = new List<GpuPurgeMode>();
        using var sched = new GpuPurgeScheduler(
            mode =>
            {
                dispatched.Add(mode);
                if (dispatched.Count == 1)
                {
                    throw new InvalidOperationException("Simulated render purge fault");
                }
            },
            idleDebounce: TimeSpan.Zero,
            fullDebounce: TimeSpan.Zero,
            idleCooldown: TimeSpan.FromSeconds(5),
            fullCooldown: TimeSpan.FromSeconds(10),
            clockMsProvider: () => Volatile.Read(ref gpuNow));

        Assert.Throws<InvalidOperationException>(() => sched.RequestImmediate(GpuPurgeMode.FullUnlocked));
        // Still within idleCooldown (5s) after FullUnlocked -> ScheduleIdleScratch must be suppressed.
        Volatile.Write(ref gpuNow, 52_000);
        sched.ScheduleIdleScratch();
        await Task.Delay(40, TestContext.Current.CancellationToken);
        Assert.Single(dispatched);

        // Advance past idleCooldown -> IdleScratch dispatches cleanly.
        Volatile.Write(ref gpuNow, 56_000);
        sched.RequestImmediate(GpuPurgeMode.IdleScratch);
        Assert.Equal(2, dispatched.Count);
        Assert.Equal(GpuPurgeMode.IdleScratch, dispatched[1]);
    }

    private static byte[] BuildMinimalBinaryPlist(string key, string value)
    {
        // Objects: [0] dict(1 entry: key=1 -> val=2), [1] ASCII key, [2] ASCII value
        byte[] keyBytes = Encoding.ASCII.GetBytes(key);
        byte[] valBytes = Encoding.ASCII.GetBytes(value);

        using var ms = new MemoryStream();
        ms.Write("bplist00"u8);

        int off0 = (int)ms.Position;
        ms.WriteByte(0xD1); // dict with 1 entry
        ms.WriteByte(1);    // key obj ref
        ms.WriteByte(2);    // val obj ref

        int off1 = (int)ms.Position;
        WriteAsciiObj(ms, keyBytes);

        int off2 = (int)ms.Position;
        WriteAsciiObj(ms, valBytes);

        long offsetTableOffset = ms.Position;
        ms.WriteByte((byte)off0);
        ms.WriteByte((byte)off1);
        ms.WriteByte((byte)off2);

        // 32-byte trailer: 6 unused + offsetIntSize(1) + objectRefSize(1) + numObjects(8) + topObject(8) + offsetTableOffset(8)
        byte[] trailer = new byte[32];
        trailer[6] = 1; // offsetIntSize = 1 byte
        trailer[7] = 1; // objectRefSize = 1 byte
        BinaryPrimitives.WriteInt64BigEndian(trailer.AsSpan(8, 8), 3);
        BinaryPrimitives.WriteInt64BigEndian(trailer.AsSpan(16, 8), 0);
        BinaryPrimitives.WriteInt64BigEndian(trailer.AsSpan(24, 8), offsetTableOffset);
        ms.Write(trailer);

        return ms.ToArray();
    }

    private static void WriteAsciiObj(MemoryStream ms, byte[] ascii)
    {
        if (ascii.Length < 15)
        {
            ms.WriteByte((byte)(0x50 | ascii.Length));
        }
        else
        {
            ms.WriteByte(0x5F);
            ms.WriteByte(0x10); // 1-byte length follows
            ms.WriteByte((byte)ascii.Length);
        }

        ms.Write(ascii);
    }
}
