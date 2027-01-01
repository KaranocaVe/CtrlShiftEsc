using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using CtrlShiftEsc.UI.Services;
using SkiaSharp;
using Xunit;

namespace CtrlShiftEsc.E2E.Tests;

[Trait("Category", "E2E")]
public sealed class DesktopAppBlackBoxE2ETests
{
    [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    private static extern int CGGetActiveDisplayList(uint maxDisplays, IntPtr activeDisplays, out uint displayCount);

    private static bool TryGetDesktopGuiSkipReason(out string reason)
    {
        if (OperatingSystem.IsWindows())
        {
            reason = string.Empty;
            return false;
        }

        if (OperatingSystem.IsMacOS())
        {
            try
            {
                if (CGGetActiveDisplayList(0, IntPtr.Zero, out uint activeCount) == 0 && activeCount == 0)
                {
                    reason = "macOS currently has 0 active displays (display asleep or headless session); native Cocoa window E2E requires an active display.";
                    return true;
                }
            }
            catch
            {
                // Fall through and let the desktop launch proceed.
            }

            reason = string.Empty;
            return false;
        }

        // On Linux, either an active DISPLAY/WAYLAND_DISPLAY or xvfb-run is required.
        bool hasLinuxDisplay = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")) ||
                               !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) ||
                               E2EPathLocator.TryFindOnPath("xvfb-run");
        reason = hasLinuxDisplay
            ? string.Empty
            : "Linux headless environment has neither DISPLAY/WAYLAND_DISPLAY nor xvfb-run installed.";
        return !hasLinuxDisplay;
    }

    private static ProcessStartInfo CreateDesktopStartInfo(params string[] appArgs)
    {
        (string appFile, string[] prefixArgs) = E2EPathLocator.ResolveDesktopAppCommand();
        var psi = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        if (Environment.GetEnvironmentVariable("DOTNET_ROLL_FORWARD") is { Length: > 0 } rf)
        {
            psi.Environment["DOTNET_ROLL_FORWARD"] = rf;
        }

        bool needsXvfb = OperatingSystem.IsLinux() &&
                         string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")) &&
                         string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) &&
                         !appArgs.Contains("--version", StringComparer.Ordinal) &&
                         !appArgs.Contains("-v", StringComparer.Ordinal);

        if (needsXvfb)
        {
            psi.FileName = "xvfb-run";
            psi.ArgumentList.Add("-a");
            psi.ArgumentList.Add("-s");
            psi.ArgumentList.Add("-screen 0 1280x800x24");
            psi.ArgumentList.Add(appFile);
        }
        else
        {
            psi.FileName = appFile;
        }

        foreach (string p in prefixArgs)
        {
            psi.ArgumentList.Add(p);
        }

        foreach (string a in appArgs)
        {
            psi.ArgumentList.Add(a);
        }

        return psi;
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunDesktopToExitAsync(
        TimeSpan timeout,
        CancellationToken ct,
        params string[] appArgs)
    {
        ProcessStartInfo psi = CreateDesktopStartInfo(appArgs);
        using Process proc = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start '{psi.FileName}'.");

        Task<string> outTask = proc.StandardOutput.ReadToEndAsync(ct);
        Task<string> errTask = proc.StandardError.ReadToEndAsync(ct);

        try
        {
            await proc.WaitForExitAsync(ct).WaitAsync(timeout, ct);
        }
        catch (TimeoutException)
        {
            try
            {
                proc.Kill(entireProcessTree: true);
            }
            catch
            {
                // Best effort
            }

            throw new TimeoutException(
                $"Desktop app did not exit within {timeout.TotalSeconds:F1}s for args: {string.Join(' ', appArgs)}");
        }

        return (proc.ExitCode, await outTask, await errTask);
    }

    [Fact]
    public async Task DesktopApp_VersionFlag_ExitsZeroAndPrintsSemanticVersion()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (int exit, string stdout, string stderr) = await RunDesktopToExitAsync(
            TimeSpan.FromSeconds(15),
            ct,
            "--version");

        Assert.Equal(0, exit);
        Assert.StartsWith("CtrlShiftEsc ", stdout.Trim(), StringComparison.Ordinal);
        Assert.DoesNotContain("+", stdout);
        Assert.DoesNotContain("Unhandled", stderr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DesktopApp_BlackBox_CorruptSettingsRecovery_CrossRestartPersistence_AndScreenshotCapture()
    {
        if (TryGetDesktopGuiSkipReason(out string skipReason))
        {
            Assert.Skip(skipReason);
        }

        CancellationToken ct = TestContext.Current.CancellationToken;
        using var profile = new TempE2EDirectory("persist");
        string configDir = Path.Combine(profile.DirectoryPath, "config");
        string dataDir = Path.Combine(profile.DirectoryPath, "data");
        string settingsPath = Path.Combine(configDir, "settings.json");
        string dbPath = Path.Combine(dataDir, "app_history.db");
        string shotPath = Path.Combine(profile.DirectoryPath, "e2e-processes.png");

        Directory.CreateDirectory(configDir);

        // 1. Corrupt settings.json -> real binary boots cleanly without crashing, falls back to defaults,
        //    captures a real rendered frame, and initializes SQLite app_history.db.
        await File.WriteAllTextAsync(settingsPath, "{ invalid json !!!", ct);

        (int exit1, _, string err1) = await RunDesktopToExitAsync(
            TimeSpan.FromSeconds(30),
            ct,
            "--profile-dir", profile.DirectoryPath,
            "--page", "processes",
            "--theme", "dark",
            "--lang", "en",
            "--screenshot", shotPath,
            "--smoke-exit-ms", "600");

        Assert.Equal(0, exit1);
        Assert.DoesNotContain("Unhandled", err1, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(shotPath), "Real desktop process must export screenshot PNG.");
        using (SKBitmap? bmp = SKBitmap.Decode(shotPath))
        {
            Assert.NotNull(bmp);
            Assert.True(bmp!.Width >= 640 && bmp.Height >= 480, $"Unexpected rendered dimensions {bmp.Width}x{bmp.Height}.");
        }

        Assert.True(File.Exists(dbPath), "Real desktop process must initialize SQLite app_history.db inside isolated profile.");

        // 2. Seed valid custom settings + App History record -> run real binary twice across restarts ->
        //    verify both custom settings and SQLite ledger survive intact across process boundaries.
        var seededSettings = new SettingsService(configDir);
        seededSettings.Current.UpdateSpeed = UpdateSpeedOption.Low;
        seededSettings.Current.Theme = AppThemeOption.Light;
        seededSettings.Current.DefaultStartPage = "Details";
        seededSettings.Save();
        seededSettings.Flush();

        using (var seededHistory = new AppHistoryStore(dbPath))
        {
            seededHistory.AccumulateSample(
                "e2e.persisted.app",
                "E2E Persisted App",
                "CtrlShiftEsc E2E",
                isGuiApp: true,
                deltaCpuSeconds: 4.5,
                deltaNetworkBytes: 2048,
                deltaDiskBytes: 8192);
            seededHistory.Flush();
        }

        (int exit2, _, string err2) = await RunDesktopToExitAsync(
            TimeSpan.FromSeconds(30),
            ct,
            "--profile-dir", profile.DirectoryPath,
            "--smoke-exit-ms", "1200");

        Assert.Equal(0, exit2);
        Assert.DoesNotContain("Unhandled", err2, StringComparison.OrdinalIgnoreCase);

        // Verify persisted JSON & SQLite data after real process shutdown.
        string persistedJson = await File.ReadAllTextAsync(settingsPath, ct);
        using (JsonDocument doc = JsonDocument.Parse(persistedJson))
        {
            Assert.Equal("Low", doc.RootElement.GetProperty("updateSpeed").GetString());
            Assert.Equal("Light", doc.RootElement.GetProperty("theme").GetString());
            Assert.Equal("Details", doc.RootElement.GetProperty("defaultStartPage").GetString());
        }

        using (var reopenedHistory = new AppHistoryStore(dbPath))
        {
            AppHistoryRecord? rec = reopenedHistory
                .GetSnapshot(includeAllProcesses: true)
                .FirstOrDefault(static r => string.Equals(r.AppKey, "e2e.persisted.app", StringComparison.OrdinalIgnoreCase));
            Assert.NotNull(rec);
            Assert.Equal("E2E Persisted App", rec!.DisplayName);
            Assert.True(rec.CpuTimeSeconds >= 4.5);
            Assert.Equal(8192, rec.DiskBytes);
        }
    }

    [Fact]
    public async Task DesktopApp_BlackBox_SingleInstanceHandoff_SecondProcessSignalsFirstAndExitsCleanly()
    {
        if (TryGetDesktopGuiSkipReason(out string skipReason))
        {
            Assert.Skip(skipReason);
        }

        CancellationToken ct = TestContext.Current.CancellationToken;
        using var profile = new TempE2EDirectory("single-instance");
        string readyPath = Path.Combine(profile.DirectoryPath, "single-instance-ready.txt");
        string activatedPath = Path.Combine(profile.DirectoryPath, "single-instance-activated.txt");

        // Launch primary desktop process with isolated single-instance scope + generous smoke-exit safety cap.
        ProcessStartInfo psi1 = CreateDesktopStartInfo(
            "--profile-dir", profile.DirectoryPath,
            "--enforce-single-instance",
            "--smoke-exit-ms", "8000");

        using Process primary = Process.Start(psi1)
            ?? throw new InvalidOperationException("Failed to launch primary desktop process.");
        Task<string> primaryOut = primary.StandardOutput.ReadToEndAsync(ct);
        Task<string> primaryErr = primary.StandardError.ReadToEndAsync(ct);

        try
        {
            // Wait deterministically for primary instance to bind and start listening on its scoped IPC endpoint.
            var readySw = Stopwatch.StartNew();
            while (!File.Exists(readyPath) && readySw.ElapsedMilliseconds < 15_000)
            {
                if (primary.HasExited)
                {
                    Assert.Fail($"Primary process exited early (code={primary.ExitCode}): {await primaryErr}");
                }

                await Task.Delay(50, ct);
            }

            Assert.True(File.Exists(readyPath), "Primary desktop process did not publish single-instance readiness marker within 15s.");

            // Launch secondary desktop process against the exact same isolated profile scope.
            // It must detect the primary instance, send the wake IPC signal, and exit 0 promptly without opening a second window.
            var secondSw = Stopwatch.StartNew();
            (int secExit, _, string secErr) = await RunDesktopToExitAsync(
                TimeSpan.FromSeconds(10),
                ct,
                "--profile-dir", profile.DirectoryPath,
                "--enforce-single-instance",
                "--smoke-exit-ms", "8000");
            secondSw.Stop();

            Assert.Equal(0, secExit);
            Assert.DoesNotContain("Unhandled", secErr, StringComparison.OrdinalIgnoreCase);
            Assert.False(primary.HasExited, "Primary instance must still be running after secondary exits.");
            Assert.True(secondSw.ElapsedMilliseconds < 6_000, $"Secondary handoff took too long ({secondSw.ElapsedMilliseconds} ms).");

            // Verify primary actually received the cross-process ACTIVATE IPC wake signal.
            var actSw = Stopwatch.StartNew();
            while (!File.Exists(activatedPath) && actSw.ElapsedMilliseconds < 3_000)
            {
                await Task.Delay(50, ct);
            }

            Assert.True(File.Exists(activatedPath), "Primary process did not receive ACTIVATE wake signal over scoped IPC.");

            // Let primary finish its clean scheduled shutdown and assert exit code 0.
            await primary.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(15), ct);
            Assert.Equal(0, primary.ExitCode);
            string errText = await primaryErr;
            _ = await primaryOut;
            Assert.DoesNotContain("Unhandled", errText, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try
            {
                if (!primary.HasExited)
                {
                    primary.Kill(entireProcessTree: true);
                    primary.WaitForExit(2000);
                }
            }
            catch
            {
                // Best-effort cleanup.
            }
        }
    }

    [Fact]
    public async Task DesktopApp_BlackBox_CorruptSqliteDb_AndReadOnlyProfile_RecoverWithoutCrashing()
    {
        if (TryGetDesktopGuiSkipReason(out string skipReason))
        {
            Assert.Skip(skipReason);
        }

        CancellationToken ct = TestContext.Current.CancellationToken;

        // 1. Corrupt app_history.db -> real desktop binary boots on App History page without crashing,
        //    quarantines corrupt file as app_history.db.corrupt.*, and exports a valid screenshot PNG.
        using (var corruptProfile = new TempE2EDirectory("corrupt-db"))
        {
            string dataDir = Path.Combine(corruptProfile.DirectoryPath, "data");
            string dbPath = Path.Combine(dataDir, "app_history.db");
            string shotPath = Path.Combine(corruptProfile.DirectoryPath, "apphistory-recovered.png");
            Directory.CreateDirectory(dataDir);
            await File.WriteAllBytesAsync(dbPath, "CORRUPT_SQLITE_GARBAGE_PAYLOAD_99999"u8.ToArray(), ct);

            (int exit, _, string stderr) = await RunDesktopToExitAsync(
                TimeSpan.FromSeconds(30),
                ct,
                "--profile-dir", corruptProfile.DirectoryPath,
                "--page", "app-history",
                "--theme", "dark",
                "--lang", "en",
                "--screenshot", shotPath,
                "--smoke-exit-ms", "800");

            Assert.Equal(0, exit);
            Assert.DoesNotContain("Unhandled", stderr, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(shotPath), "Recovered desktop app must export screenshot PNG.");
            Assert.NotEmpty(Directory.GetFiles(dataDir, "app_history.db.corrupt.*"));

            using SKBitmap? bmp = SKBitmap.Decode(shotPath);
            Assert.NotNull(bmp);
            Assert.True(bmp!.Width >= 640 && bmp.Height >= 480);
        }

        // 2. Read-only profile directory -> real desktop binary launches, renders, and shuts down cleanly (exit 0).
        if (!OperatingSystem.IsWindows() && Environment.UserName == "root")
        {
            return;
        }

        using var roProfile = new TempE2EDirectory("ro-profile");
        string roConfig = Path.Combine(roProfile.DirectoryPath, "config");
        string roData = Path.Combine(roProfile.DirectoryPath, "data");
        Directory.CreateDirectory(roConfig);
        Directory.CreateDirectory(roData);
        string roSettings = Path.Combine(roConfig, "settings.json");
        string roDb = Path.Combine(roData, "app_history.db");

        if (OperatingSystem.IsWindows())
        {
            await File.WriteAllTextAsync(roSettings, "{}", ct);
            await File.WriteAllBytesAsync(roDb, [], ct);
            File.SetAttributes(roSettings, FileAttributes.ReadOnly);
            File.SetAttributes(roDb, FileAttributes.ReadOnly);
        }
        else
        {
            File.SetUnixFileMode(roConfig, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            File.SetUnixFileMode(roData, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        try
        {
            (int exit, _, string stderr) = await RunDesktopToExitAsync(
                TimeSpan.FromSeconds(30),
                ct,
                "--profile-dir", roProfile.DirectoryPath,
                "--page", "processes",
                "--smoke-exit-ms", "700");

            Assert.Equal(0, exit);
            Assert.DoesNotContain("Unhandled", stderr, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (OperatingSystem.IsWindows())
            {
                if (File.Exists(roSettings)) File.SetAttributes(roSettings, FileAttributes.Normal);
                if (File.Exists(roDb)) File.SetAttributes(roDb, FileAttributes.Normal);
            }
            else
            {
                File.SetUnixFileMode(roConfig, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.SetUnixFileMode(roData, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
    }

    [Fact]
    public async Task DesktopApp_BlackBox_MultiLocaleColdBoot_CommaDecimalAndCjk_RenderCrispFrames()
    {
        if (TryGetDesktopGuiSkipReason(out string skipReason))
        {
            Assert.Skip(skipReason);
        }

        CancellationToken ct = TestContext.Current.CancellationToken;
        (string Lang, string Page, string Theme)[] matrix =
        [
            ("de-DE", "performance", "light"),
            ("ko-KR", "settings", "dark"),
        ];

        foreach ((string lang, string page, string theme) in matrix)
        {
            using var profile = new TempE2EDirectory($"locale-{lang}");
            string shotPath = Path.Combine(profile.DirectoryPath, $"{lang}-{page}.png");

            (int exit, _, string stderr) = await RunDesktopToExitAsync(
                TimeSpan.FromSeconds(30),
                ct,
                "--profile-dir", profile.DirectoryPath,
                "--page", page,
                "--theme", theme,
                "--lang", lang,
                "--screenshot", shotPath,
                "--smoke-exit-ms", "700");

            Assert.Equal(0, exit);
            Assert.DoesNotContain("Unhandled", stderr, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(shotPath), $"Cold boot for '{lang}' must export PNG screenshot.");

            using SKBitmap? bmp = SKBitmap.Decode(shotPath);
            Assert.NotNull(bmp);
            Assert.True(bmp!.Width >= 640 && bmp.Height >= 480);
        }
    }
}
