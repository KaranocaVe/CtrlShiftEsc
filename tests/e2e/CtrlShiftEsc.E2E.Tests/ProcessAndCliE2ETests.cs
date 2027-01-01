using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using CtrlShiftEsc.Managed;
using CtrlShiftEsc.Managed.Models;
using Xunit;

namespace CtrlShiftEsc.E2E.Tests;

internal static class E2EPathLocator
{
    public static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CtrlShiftEsc.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate CtrlShiftEsc repository root.");
    }

    public static string ResolveConfiguration()
    {
        string path = AppContext.BaseDirectory;
        return path.Contains($"{Path.DirectorySeparatorChar}Debug{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
            ? "Debug"
            : "Release";
    }

    public static string? FindCseCliBinary()
    {
        string root = FindRepoRoot();
        string exe = OperatingSystem.IsWindows() ? "cse-cli.exe" : "cse-cli";
        string targetTriple = GetRustTargetTriple();

        string[] candidates =
        [
            Path.Combine(root, "core", "target", targetTriple, "release", exe),
            Path.Combine(root, "core", "target", "release", exe),
            Path.Combine(root, "core", "target", targetTriple, "debug", exe),
            Path.Combine(root, "core", "target", "debug", exe),
        ];

        return candidates.FirstOrDefault(File.Exists);
    }

    public static (string FileName, string[] PrefixArgs) ResolveDesktopAppCommand()
    {
        if (Environment.GetEnvironmentVariable("CSE_DESKTOP_APP_PATH") is { Length: > 0 } overridePath &&
            File.Exists(overridePath))
        {
            return (overridePath, []);
        }

        string root = FindRepoRoot();
        string config = ResolveConfiguration();
        string appDir = Path.Combine(root, "src", "CtrlShiftEsc.App", "bin", config, "net10.0");
        string exe = Path.Combine(appDir, OperatingSystem.IsWindows() ? "CtrlShiftEsc.exe" : "CtrlShiftEsc");
        string dll = Path.Combine(appDir, "CtrlShiftEsc.dll");

        if (File.Exists(exe))
        {
            return (exe, []);
        }

        if (File.Exists(dll))
        {
            return ("dotnet", [dll]);
        }

        throw new FileNotFoundException($"Compiled CtrlShiftEsc.App binary not found under '{appDir}'.");
    }

    public static bool TryFindOnPath(string executable)
    {
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return false;
        }

        foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string full = Path.Combine(dir, executable);
            if (File.Exists(full))
            {
                return true;
            }
        }

        return false;
    }

    private static string GetRustTargetTriple()
    {
        if (OperatingSystem.IsMacOS())
        {
            return RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                ? "aarch64-apple-darwin"
                : "x86_64-apple-darwin";
        }

        if (OperatingSystem.IsWindows())
        {
            return RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                ? "aarch64-pc-windows-msvc"
                : "x86_64-pc-windows-msvc";
        }

        return RuntimeInformation.ProcessArchitecture == Architecture.Arm64
            ? "aarch64-unknown-linux-gnu"
            : "x86_64-unknown-linux-gnu";
    }
}

internal sealed class TempE2EDirectory : IDisposable
{
    public TempE2EDirectory(string prefix)
    {
        DirectoryPath = Path.Combine(
            Path.GetTempPath(),
            $"cse-e2e-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(DirectoryPath);
    }

    public string DirectoryPath { get; }

    public void Dispose()
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(DirectoryPath))
            {
                Directory.Delete(DirectoryPath, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup of temp E2E profile.
        }
    }
}

[Trait("Category", "E2E")]
public sealed class ProcessAndCliE2ETests
{
    [Fact]
    public async Task CseCliBinary_EndToEnd_EmitsValidJsonAndRejectsInvalidSubcommand()
    {
        string cli = E2EPathLocator.FindCseCliBinary()
            ?? throw new FileNotFoundException("Compiled cse-cli binary not found; run 'just build-rust' first.");

        CancellationToken ct = TestContext.Current.CancellationToken;

        // 1. capabilities --json
        (int capExit, string capOut, string capErr) = await RunProcessAsync(cli, ["capabilities", "--json"], ct);
        Assert.Equal(0, capExit);
        Assert.Equal(string.Empty, capErr.Trim());
        using (JsonDocument doc = JsonDocument.Parse(capOut))
        {
            Assert.True(doc.RootElement.TryGetProperty("platform", out _));
        }

        // 2. info --json
        (int infoExit, string infoOut, _) = await RunProcessAsync(cli, ["info", "--json"], ct);
        Assert.Equal(0, infoExit);
        using (JsonDocument doc = JsonDocument.Parse(infoOut))
        {
            Assert.True(doc.RootElement.GetProperty("logical_core_count").GetUInt32() >= 1);
            Assert.True(doc.RootElement.GetProperty("total_memory_bytes").GetUInt64() > 0);
        }

        // 3. snapshot --top 10 --json
        (int snapExit, string snapOut, _) = await RunProcessAsync(cli, ["snapshot", "--top", "10", "--json"], ct);
        Assert.Equal(0, snapExit);
        using (JsonDocument doc = JsonDocument.Parse(snapOut))
        {
            Assert.True(doc.RootElement.GetProperty("cpu").GetProperty("logical_cores").GetUInt32() >= 1);
            Assert.True(doc.RootElement.GetProperty("processes").GetArrayLength() > 0);
        }

        // 4. bench --iterations 2 --interval-ms 25 --json
        (int benchExit, string benchOut, _) = await RunProcessAsync(cli, ["bench", "--iterations", "2", "--interval-ms", "25", "--json"], ct);
        Assert.Equal(0, benchExit);
        using (JsonDocument doc = JsonDocument.Parse(benchOut))
        {
            Assert.Equal(2, doc.RootElement.GetProperty("iterations").GetInt32());
        }

        // 5. Invalid subcommand fails cleanly with non-zero exit and diagnostic stderr (no panic).
        (int badExit, _, string badErr) = await RunProcessAsync(cli, ["--unknown-e2e-flag"], ct);
        Assert.NotEqual(0, badExit);
        Assert.False(string.IsNullOrWhiteSpace(badErr));
        Assert.DoesNotContain("panicked", badErr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RealOsProcessControl_EndToEnd_PrioritySuspendResumeTerminateAndTerminateTree()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using var client = new NativeCoreClient();
        PlatformCapabilities caps = client.GetCapabilities();

        // --- Part A: Disposable single child process -> Observe, PID-reuse reject, Priority, Suspend, Resume, Terminate ---
        Process singleChild = SpawnLongRunningLeafProcess();
        try
        {
            uint childPid = checked((uint)singleChild.Id);
            ProcessInfo observed = await WaitForProcessInSnapshotAsync(client, childPid, ct);
            Assert.True(observed.StartTimeNs > 0, "Live OS snapshot must report non-zero StartTimeNs for spawned child.");

            // 1. Stale StartTimeNs must fail safely without killing the live child.
            ulong wrongStart = observed.StartTimeNs ^ 0x1234_5678UL;
            if (wrongStart == observed.StartTimeNs)
            {
                wrongStart = observed.StartTimeNs + 1;
            }

            CoreException mismatchEx = await Assert.ThrowsAsync<CoreException>(() =>
                client.ExecuteProcessActionAsync(childPid, wrongStart, ProcessActionKind.Terminate, cancellationToken: ct));
            Assert.Equal(CoreStatusCode.NotFound, mismatchEx.StatusCode);
            Assert.False(singleChild.HasExited, "PID-reuse guard must never terminate a mismatched process.");

            // 2. Lowering priority on own child process must succeed without elevation.
            if (caps.ProcessPriority)
            {
                await client.SetProcessPriorityAsync(childPid, observed.StartTimeNs, PriorityLevel.BelowNormal, ct);
                Assert.False(singleChild.HasExited);
            }

            // 3. Suspend -> verify OS status -> Resume -> verify running again.
            if (caps.ProcessSuspendResume)
            {
                await client.ExecuteProcessActionAsync(childPid, observed.StartTimeNs, ProcessActionKind.Suspend, cancellationToken: ct);
                bool becameStopped = await PollUntilAsync(
                    async () =>
                    {
                        SystemSnapshot snap = await client.SampleAsync(SamplingMask.Processes, ct);
                        ProcessInfo? p = snap.Processes.FirstOrDefault(x => x.Pid == childPid);
                        return p is not null && p.Status is ProcessStatus.Suspended or ProcessStatus.Stopped;
                    },
                    timeoutMs: 4_000,
                    ct);
                Assert.True(becameStopped, $"Expected PID {childPid} to report Suspended/Stopped after Suspend action.");

                await client.ExecuteProcessActionAsync(childPid, observed.StartTimeNs, ProcessActionKind.Resume, cancellationToken: ct);
                bool resumed = await PollUntilAsync(
                    async () =>
                    {
                        SystemSnapshot snap = await client.SampleAsync(SamplingMask.Processes, ct);
                        ProcessInfo? p = snap.Processes.FirstOrDefault(x => x.Pid == childPid);
                        return p is not null && p.Status is ProcessStatus.Running or ProcessStatus.Sleeping or ProcessStatus.Idle;
                    },
                    timeoutMs: 4_000,
                    ct);
                Assert.True(resumed, $"Expected PID {childPid} to leave Suspended/Stopped state after Resume action.");
            }

            // 4. Real Terminate must actually exit the OS process.
            await client.ExecuteProcessActionAsync(childPid, observed.StartTimeNs, ProcessActionKind.Terminate, cancellationToken: ct);
            bool exited = await WaitForExitAsync(singleChild, TimeSpan.FromSeconds(5), ct);
            Assert.True(exited, $"Expected OS child PID {childPid} to exit after Terminate action.");
        }
        finally
        {
            TryKillTree(singleChild);
            singleChild.Dispose();
        }

        // --- Part B: Disposable parent + grandchild tree -> TerminateTree kills BOTH parent and grandchild ---
        (Process treeParent, List<int> childPids) = await SpawnProcessTreeAsync(ct);
        try
        {
            uint parentPid = checked((uint)treeParent.Id);
            Assert.NotEmpty(childPids);
            ProcessInfo observedParent = await WaitForProcessInSnapshotAsync(client, parentPid, ct);

            // Confirm at least one grandchild is alive before TerminateTree.
            Assert.True(IsProcessAlive(childPids[0]), $"Expected grandchild PID {childPids[0]} to be alive prior to TerminateTree.");

            await client.ExecuteProcessActionAsync(
                parentPid,
                observedParent.StartTimeNs,
                ProcessActionKind.TerminateTree,
                cancellationToken: ct);

            bool parentExited = await WaitForExitAsync(treeParent, TimeSpan.FromSeconds(5), ct);
            Assert.True(parentExited, $"Expected tree parent PID {parentPid} to exit after TerminateTree.");

            foreach (int gcPid in childPids)
            {
                bool gcExited = await PollUntilAsync(() => Task.FromResult(!IsProcessAlive(gcPid)), timeoutMs: 5_000, ct);
                Assert.True(gcExited, $"Expected grandchild PID {gcPid} to exit after TerminateTree.");
            }
        }
        finally
        {
            foreach (int gcPid in childPids)
            {
                TryKillPid(gcPid);
            }

            TryKillTree(treeParent);
            treeParent.Dispose();
        }
    }

    private static Process SpawnLongRunningLeafProcess()
    {
        var psi = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        if (OperatingSystem.IsWindows())
        {
            psi.FileName = "ping.exe";
            psi.ArgumentList.Add("-n");
            psi.ArgumentList.Add("60");
            psi.ArgumentList.Add("127.0.0.1");
        }
        else
        {
            psi.FileName = "/bin/sh";
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("exec sleep 60");
        }

        return Process.Start(psi) ?? throw new InvalidOperationException("Failed to spawn disposable leaf test process.");
    }

    private static async Task<(Process Parent, List<int> GrandchildPids)> SpawnProcessTreeAsync(CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        if (OperatingSystem.IsWindows())
        {
            psi.FileName = E2EPathLocator.TryFindOnPath("pwsh.exe") ? "pwsh.exe" : "powershell.exe";
            psi.ArgumentList.Add("-NoLogo");
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add(
                "$c1 = Start-Process -FilePath ping.exe -ArgumentList '-n','60','127.0.0.1' -PassThru -WindowStyle Hidden; " +
                "Write-Output $c1.Id; [Console]::Out.Flush(); Start-Sleep -Seconds 60");
        }
        else
        {
            psi.FileName = "/bin/sh";
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("sleep 60 & echo $!; wait");
        }

        Process proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to spawn disposable process tree.");
        string? line = await proc.StandardOutput.ReadLineAsync(ct).AsTask().WaitAsync(TimeSpan.FromSeconds(10), ct);
        Assert.False(string.IsNullOrWhiteSpace(line), "Tree helper did not emit grandchild PID.");
        int gcPid = int.Parse(line!.Trim(), System.Globalization.CultureInfo.InvariantCulture);
        return (proc, [gcPid]);
    }

    private static async Task<ProcessInfo> WaitForProcessInSnapshotAsync(
        NativeCoreClient client,
        uint pid,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 5_000)
        {
            SystemSnapshot snap = await client.SampleAsync(SamplingMask.Processes, ct);
            ProcessInfo? found = snap.Processes.FirstOrDefault(p => p.Pid == pid);
            if (found is not null)
            {
                return found;
            }

            await Task.Delay(50, ct);
        }

        throw new TimeoutException($"Spawned OS PID {pid} did not appear in live NativeCoreClient snapshot within 5s.");
    }

    private static async Task<bool> PollUntilAsync(Func<Task<bool>> predicate, int timeoutMs, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (await predicate())
            {
                return true;
            }

            await Task.Delay(80, ct);
        }

        return false;
    }

    private static async Task<bool> WaitForExitAsync(Process proc, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            await proc.WaitForExitAsync(ct).WaitAsync(timeout, ct);
            return true;
        }
        catch (TimeoutException)
        {
            return proc.HasExited;
        }
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using Process p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static void TryKillTree(Process proc)
    {
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(2000);
            }
        }
        catch
        {
            // Best-effort process cleanup.
        }
    }

    private static void TryKillPid(int pid)
    {
        try
        {
            using Process p = Process.GetProcessById(pid);
            if (!p.HasExited)
            {
                p.Kill(entireProcessTree: true);
                p.WaitForExit(2000);
            }
        }
        catch
        {
            // Already exited.
        }
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunProcessAsync(
        string fileName,
        IReadOnlyList<string> args,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using Process proc = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to launch '{fileName}'.");
        Task<string> outTask = proc.StandardOutput.ReadToEndAsync(ct);
        Task<string> errTask = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(15), ct);
        return (proc.ExitCode, await outTask, await errTask);
    }
}
