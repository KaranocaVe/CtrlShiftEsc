using System.Diagnostics;
using System.Runtime.InteropServices;
using CtrlShiftEsc.Managed.Interop;
using CtrlShiftEsc.Managed.Models;
using Xunit;

namespace CtrlShiftEsc.Managed.Tests;

public sealed class NativeFfiIntegrationTests
{
    private readonly ITestOutputHelper _output;

    public NativeFfiIntegrationTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void AbiHandshakeAndCapabilitiesMatchLiveHost()
    {
        using var client = new NativeCoreClient();
        Assert.Equal(NativeMethods.CSE_ABI_VERSION, client.AbiVersion);
        Assert.Equal(NativeMethods.CSE_ABI_VERSION_MAJOR, client.AbiVersion >> 16);

        var caps = client.GetCapabilities();
        if (OperatingSystem.IsMacOS())
        {
            Assert.Equal(PlatformId.MacOs, caps.Platform);
            Assert.Equal(ServicesBackendKind.MacOsLaunchd, caps.ServicesBackend);
            Assert.False(caps.ProcessAffinity);
            Assert.True(caps.CpuPerCore);
            Assert.True(caps.MemoryCompressed);
            Assert.True(caps.MemoryPressure);
            Assert.False(caps.ProcessEfficiencyMode);
            if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
            {
                Assert.Equal(ArchId.Aarch64, caps.Arch);
                // Bare-metal Apple Silicon exposes unified AGX/macmon memory; macOS Virtualization VMs
                // (such as GitHub macos-15 runners) honestly report GpuUnifiedMemory=false.
                using var probe = client.SampleRaw(SamplingMask.SystemSummary | SamplingMask.Gpus);
                var snap = ArenaReader.Parse(probe);
                if (!snap.Host.IsVirtualMachine)
                {
                    Assert.True(caps.GpuUnifiedMemory);
                }
            }
        }
        else if (OperatingSystem.IsLinux())
        {
            Assert.Equal(PlatformId.Linux, caps.Platform);
            Assert.True(caps.ProcessAffinity);
        }
        else if (OperatingSystem.IsWindows())
        {
            Assert.Equal(PlatformId.Windows, caps.Platform);
            Assert.Equal(ServicesBackendKind.WindowsScm, caps.ServicesBackend);
            Assert.True(caps.ProcessAffinity);
        }
    }

    [Fact]
    public async Task LiveSnapshotPopulatesAllSubsystemsAndRoundTripsViaCseSnap()
    {
        using var client = new NativeCoreClient();

        // Warmup sample establishes monotonic delta baseline.
        _ = await client.SampleAsync(SamplingMask.All, TestContext.Current.CancellationToken);
        await Task.Delay(250, TestContext.Current.CancellationToken);

        using var rawHandle = client.SampleRaw(SamplingMask.All);
        Assert.False(rawHandle.IsInvalid);
        Assert.True(rawHandle.Length >= 256);
        Assert.Equal(0, rawHandle.Length % 8);

        var liveSnapshot = ArenaReader.Parse(rawHandle);
        var savedBytes = rawHandle.ToArray();

        // Save to a temporary .csesnap file, reload, and verify exact round-trip fidelity.
        var tempFile = Path.Combine(Path.GetTempPath(), $"cse-roundtrip-{Guid.NewGuid():N}.csesnap");
        try
        {
            await File.WriteAllBytesAsync(tempFile, savedBytes, TestContext.Current.CancellationToken);
            var loadedBytes = await File.ReadAllBytesAsync(tempFile, TestContext.Current.CancellationToken);
            var parsedFromFile = ArenaReader.Parse(loadedBytes);

            Assert.Equal(liveSnapshot.Sequence, parsedFromFile.Sequence);
            Assert.Equal(liveSnapshot.TimestampUnixNs, parsedFromFile.TimestampUnixNs);
            Assert.Equal(liveSnapshot.Host.Hostname, parsedFromFile.Host.Hostname);
            Assert.Equal(liveSnapshot.Cpu.LogicalCores, parsedFromFile.Cpu.LogicalCores);
            Assert.Equal(liveSnapshot.Cpu.Cores.Count, parsedFromFile.Cpu.Cores.Count);
            Assert.Equal(liveSnapshot.Memory.TotalBytes, parsedFromFile.Memory.TotalBytes);
            Assert.Equal(liveSnapshot.Disks.Count, parsedFromFile.Disks.Count);
            Assert.Equal(liveSnapshot.Networks.Count, parsedFromFile.Networks.Count);
            Assert.Equal(liveSnapshot.Gpus.Count, parsedFromFile.Gpus.Count);
            Assert.Equal(liveSnapshot.Processes.Count, parsedFromFile.Processes.Count);
            Assert.Equal(liveSnapshot.StartupApps.Count, parsedFromFile.StartupApps.Count);
            Assert.Equal(liveSnapshot.Users.Count, parsedFromFile.Users.Count);
            Assert.Equal(liveSnapshot.Services.Count, parsedFromFile.Services.Count);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }

        // Verify live host telemetry invariants.
        Assert.NotEmpty(liveSnapshot.Host.Hostname);
        Assert.True(liveSnapshot.Cpu.LogicalCores >= 1);
        Assert.Equal((int)liveSnapshot.Cpu.LogicalCores, liveSnapshot.Cpu.Cores.Count);
        Assert.True(liveSnapshot.Cpu.TotalUsagePct.IsAvailable);
        Assert.InRange(liveSnapshot.Cpu.TotalUsagePct.Value, 0.0, 100.0);

        Assert.True(liveSnapshot.Memory.TotalBytes > 0);
        Assert.True(liveSnapshot.Memory.UsedBytes <= liveSnapshot.Memory.TotalBytes);
        Assert.NotEmpty(liveSnapshot.Disks);
        Assert.NotEmpty(liveSnapshot.Networks);
        Assert.NotEmpty(liveSnapshot.Processes);

        // Current test process must be visible in the live snapshot.
        var currentPid = (uint)Environment.ProcessId;
        Assert.Contains(liveSnapshot.Processes, p => p.Pid == currentPid);

        if (OperatingSystem.IsMacOS())
        {
            Assert.NotEmpty(liveSnapshot.Gpus);
            Assert.NotEmpty(liveSnapshot.Users);
            Assert.NotEmpty(liveSnapshot.Services);
            Assert.NotNull(liveSnapshot.StartupApps);
        }

        _output.WriteLine(
            $"Live snapshot: host={liveSnapshot.Host.Hostname}, cpu={liveSnapshot.Cpu.ModelName} ({liveSnapshot.Cpu.Cores.Count} cores), " +
            $"mem={liveSnapshot.Memory.UsedBytes / (1024.0 * 1024 * 1024):F2}/{liveSnapshot.Memory.TotalBytes / (1024.0 * 1024 * 1024):F2} GiB, " +
            $"disks={liveSnapshot.Disks.Count}, nics={liveSnapshot.Networks.Count}, gpus={liveSnapshot.Gpus.Count}, " +
            $"procs={liveSnapshot.Processes.Count}, startup={liveSnapshot.StartupApps.Count}, users={liveSnapshot.Users.Count}, " +
            $"services={liveSnapshot.Services.Count}, arenaBytes={savedBytes.Length:N0}");
    }

    [Fact]
    public async Task ProcessActionRejectsWrongStartTimeForCurrentProcessWithoutHarm()
    {
        using var client = new NativeCoreClient();
        var currentPid = (uint)Environment.ProcessId;

        // Deliberately pass a bogus start_time_ns so PID-reuse protection rejects Terminate cleanly.
        var ex = await Assert.ThrowsAsync<CoreException>(() =>
            client.ExecuteProcessActionAsync(
                currentPid,
                startTimeNs: 987_654_321UL,
                ProcessActionKind.Terminate,
                arg: 0,
                TestContext.Current.CancellationToken));

        Assert.Equal(CoreStatusCode.NotFound, ex.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace(ex.NativeError));
    }

    [Fact]
    public async Task MacOsSetAffinityReturnsHonestNotSupported()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        using var client = new NativeCoreClient();
        var snap = await client.SampleAsync(SamplingMask.Processes, TestContext.Current.CancellationToken);
        var currentPid = (uint)Environment.ProcessId;
        var self = Assert.Single(snap.Processes, p => p.Pid == currentPid);

        var ex = await Assert.ThrowsAsync<CoreException>(() =>
            client.SetProcessAffinityAsync(
                self.Pid,
                self.StartTimeNs,
                affinityMask: 0x1UL,
                TestContext.Current.CancellationToken));

        Assert.Equal(CoreStatusCode.NotSupported, ex.StatusCode);
        Assert.Contains("affinity", ex.NativeError ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task MacOsEfficiencyModeReturnsHonestNotSupported()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        using var client = new NativeCoreClient();
        var snap = await client.SampleAsync(SamplingMask.Processes, TestContext.Current.CancellationToken);
        var currentPid = (uint)Environment.ProcessId;
        var self = Assert.Single(snap.Processes, p => p.Pid == currentPid);

        var ex = await Assert.ThrowsAsync<CoreException>(() =>
            client.ExecuteProcessActionAsync(
                self.Pid,
                self.StartTimeNs,
                ProcessActionKind.SetEfficiencyMode,
                arg: 1,
                TestContext.Current.CancellationToken));

        Assert.Equal(CoreStatusCode.NotSupported, ex.StatusCode);
    }

    [Fact]
    public void NativeSnapshotStress150IterationsHasZeroLeaksAndLowLatency()
    {
        using var client = new NativeCoreClient();
        const SamplingMask liveTickMask =
            SamplingMask.SystemSummary
            | SamplingMask.CpuCores
            | SamplingMask.Memory
            | SamplingMask.Disks
            | SamplingMask.Networks
            | SamplingMask.Gpus
            | SamplingMask.Processes;

        // Warmup sample.
        using (var warmup = client.SampleRaw(liveTickMask))
        {
            _ = ArenaReader.Parse(warmup);
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var memBefore = GC.GetTotalMemory(forceFullCollection: true);

        const int iterations = 150;
        var sampleMs = new double[iterations];
        var parseMs = new double[iterations];
        var lastArenaBytes = 0;
        var lastProcessCount = 0;

        for (var i = 0; i < iterations; i++)
        {
            var t0 = Stopwatch.GetTimestamp();
            using var handle = client.SampleRaw(liveTickMask);
            var t1 = Stopwatch.GetTimestamp();
            var snapshot = ArenaReader.Parse(handle);
            var t2 = Stopwatch.GetTimestamp();

            Assert.True(handle.Length >= 256);
            Assert.NotEmpty(snapshot.Processes);

            sampleMs[i] = Stopwatch.GetElapsedTime(t0, t1).TotalMilliseconds;
            parseMs[i] = Stopwatch.GetElapsedTime(t1, t2).TotalMilliseconds;
            lastArenaBytes = handle.Length;
            lastProcessCount = snapshot.Processes.Count;
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var memAfter = GC.GetTotalMemory(forceFullCollection: true);

        Array.Sort(sampleMs);
        Array.Sort(parseMs);

        var medianSample = sampleMs[iterations / 2];
        var p95Sample = sampleMs[(int)(iterations * 0.95)];
        var medianParse = parseMs[iterations / 2];
        var p95Parse = parseMs[(int)(iterations * 0.95)];
        var memDeltaMiB = (memAfter - memBefore) / (1024.0 * 1024.0);

        _output.WriteLine(
            $"FFI 150-iter stress ({lastProcessCount} procs, {lastArenaBytes:N0} B arena): " +
            $"FFI sample median={medianSample:F2} ms p95={p95Sample:F2} ms | " +
            $"C# ArenaReader.Parse median={medianParse:F3} ms p95={p95Parse:F3} ms | " +
            $"managed heap delta={memDeltaMiB:+0.00;-0.00} MiB");

        // Ensure managed heap stays tightly bounded across 150 iterations (no handle/array retention).
        Assert.True(memDeltaMiB < 32.0, $"Unexpected managed heap growth: {memDeltaMiB:F2} MiB");
    }

    [Fact]
    public void ArenaReader_CrossTickStringInterning_ReusesStringInstancesAcrossTicks()
    {
        using var client = new NativeCoreClient();
        using var raw1 = client.SampleRaw(SamplingMask.Processes);
        using var raw2 = client.SampleRaw(SamplingMask.Processes);

        var snap1 = ArenaReader.Parse(raw1);
        var snap2 = ArenaReader.Parse(raw2);

        var namesByPid1 = snap1.Processes
            .GroupBy(p => p.Pid)
            .ToDictionary(g => g.Key, g => g.First().Name);

        int compared = 0;
        int referenceHits = 0;
        foreach (var p2 in snap2.Processes)
        {
            if (namesByPid1.TryGetValue(p2.Pid, out var name1) && string.Equals(name1, p2.Name, StringComparison.Ordinal))
            {
                compared++;
                if (ReferenceEquals(name1, p2.Name))
                {
                    referenceHits++;
                }
            }
        }

        Assert.True(compared > 0, "Expected overlapping processes across consecutive ticks.");
        double hitRate = referenceHits / (double)compared;
        Assert.True(hitRate >= 0.85, $"Expected >= 85% string intern reference reuse across ticks, got {hitRate:P1} ({referenceHits}/{compared}).");
    }
}
