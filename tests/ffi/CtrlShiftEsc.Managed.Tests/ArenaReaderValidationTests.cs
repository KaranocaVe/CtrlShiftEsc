using System.Buffers.Binary;
using System.Runtime.InteropServices;
using CtrlShiftEsc.Managed.Interop;
using CtrlShiftEsc.Managed.Models;
using Xunit;

namespace CtrlShiftEsc.Managed.Tests;

public sealed class ArenaReaderValidationTests
{
    private static string ResolveSyntheticFixturePath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "tests", "fixtures", "synthetic-desktop.csesnap");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException("Could not locate tests/fixtures/synthetic-desktop.csesnap from test base directory.");
    }

    [Fact]
    public async Task SyntheticDesktopFixtureParsesDeterministicallyWithAllSubsystems()
    {
        var path = ResolveSyntheticFixturePath();
        var bytes = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);

        Assert.True(bytes.Length >= Marshal.SizeOf<CseSnapshotHeader>());
        Assert.Equal(0, bytes.Length % 8);

        using var client = new FixtureCoreClient(bytes);
        Assert.Equal(NativeMethods.CSE_ABI_VERSION, client.AbiVersion);

        var caps = client.GetCapabilities();
        Assert.Equal(PlatformId.MacOs, caps.Platform);
        Assert.Equal(ArchId.Aarch64, caps.Arch);
        Assert.Equal(ServicesBackendKind.MacOsLaunchd, caps.ServicesBackend);
        Assert.True(caps.GpuUnifiedMemory);
        Assert.False(caps.ProcessAffinity);

        var snap = await client.SampleAsync(SamplingMask.All, TestContext.Current.CancellationToken);
        Assert.Equal(42UL, snap.Sequence);
        Assert.Equal("workstation-demo.local", snap.Host.Hostname);
        Assert.Equal(10, snap.Cpu.Cores.Count);
        Assert.Equal(CoreTier.Performance, snap.Cpu.Cores[0].Tier);
        Assert.Equal(CoreTier.Efficiency, snap.Cpu.Cores[4].Tier);
        Assert.Equal(MetricAvailability.NotApplicable, snap.Cpu.L3CacheBytes.Availability);

        Assert.Equal(32UL * 1024 * 1024 * 1024, snap.Memory.TotalBytes);
        Assert.True(snap.Memory.CompressedBytes.IsAvailable);
        Assert.Equal(MetricAvailability.Unsupported, snap.Memory.SpeedMts.Availability);
        Assert.Equal("Unified LPDDR5X", snap.Memory.FormFactor.Value);
        Assert.True(snap.Memory.MemoryType.IsAvailable);
        Assert.Equal("LPDDR5X", snap.Memory.MemoryType.Value);

        Assert.Equal(2, snap.Disks.Count);
        Assert.Equal(2, snap.Disks[0].MountPoints.Count);
        Assert.Contains("/", snap.Disks[0].MountPoints);
        Assert.Contains("/System/Volumes/Data", snap.Disks[0].MountPoints);
        Assert.True(snap.Disks[0].IsSystemDisk);
        Assert.True(snap.Disks[1].IsRemovable);

        Assert.Equal(3, snap.Networks.Count);
        Assert.Equal(NetworkInterfaceType.Wifi, snap.Networks[0].InterfaceType);
        Assert.Contains("192.0.2.42", snap.Networks[0].Ipv4Addresses);
        Assert.Contains("2001:db8::42", snap.Networks[0].Ipv6Addresses);

        Assert.Single(snap.Gpus);
        Assert.True(snap.Gpus[0].IsUnifiedMemory);
        Assert.True(snap.Gpus[0].Engine3dPct.IsAvailable);
        Assert.True(snap.Gpus[0].EngineComputePct.IsAvailable);
        Assert.True(snap.Gpus[0].GraphicsApi.IsAvailable);
        Assert.Equal("Metal", snap.Gpus[0].GraphicsApi.Value);
        Assert.NotNull(snap.Gpus[0].Engines);
        Assert.True(snap.Gpus[0].Engines!.Count >= 5);
        Assert.Equal(MetricAvailability.NotApplicable, snap.Gpus[0].DedicatedMemoryTotalBytes.Availability);

        Assert.Equal(120, snap.Processes.Count);
        Assert.Equal(30, snap.Processes.Count(p => p.Tier == ProcessTier.App));
        Assert.Equal(54, snap.Processes.Count(p => p.Tier == ProcessTier.Background));
        Assert.Equal(36, snap.Processes.Count(p => p.Tier == ProcessTier.System));
        Assert.All(snap.Processes, p =>
        {
            Assert.NotEqual(0u, p.Pid);
            Assert.NotEmpty(p.Name);
            Assert.Equal(MetricAvailability.Unsupported, p.GpuPct.Availability);
        });

        Assert.Equal(8, snap.StartupApps.Count);
        Assert.Equal(2, snap.Users.Count);
        Assert.Equal(16, snap.Services.Count);

        var ex = await Assert.ThrowsAsync<CoreException>(() =>
            client.ExecuteProcessActionAsync(1000, 1, ProcessActionKind.Terminate, 0, TestContext.Current.CancellationToken));
        Assert.Equal(CoreStatusCode.NotSupported, ex.StatusCode);
    }

    [Fact]
    public void RejectsTruncatedBadMagicBadAbiStrideMismatchAndBadStringRef()
    {
        var valid = File.ReadAllBytes(ResolveSyntheticFixturePath());

        // 1. Truncated header
        Assert.Throws<InvalidDataException>(() => ArenaReader.Parse(valid.AsSpan(0, 64)));

        // 2. Bad magic
        var badMagic = (byte[])valid.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(badMagic.AsSpan(0, 4), 0xDEADBEEF);
        Assert.Throws<InvalidDataException>(() => ArenaReader.Parse(badMagic));

        // 3. Incompatible ABI major
        var badAbi = (byte[])valid.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(badAbi.AsSpan(4, 4), (99u << 16) | 0u);
        Assert.Throws<InvalidDataException>(() => ArenaReader.Parse(badAbi));

        // 4. Truncated payload (total_bytes > buffer.Length)
        Assert.Throws<InvalidDataException>(() => ArenaReader.Parse(valid.AsSpan(0, valid.Length - 16)));

        // 5. Stride mismatch on processes section
        var badStride = (byte[])valid.Clone();
        var procDescOffset = (int)Marshal.OffsetOf<CseSnapshotHeader>(nameof(CseSnapshotHeader.processes));
        BinaryPrimitives.WriteUInt32LittleEndian(badStride.AsSpan(procDescOffset + 8, 4), 999u);
        Assert.Throws<InvalidDataException>(() => ArenaReader.Parse(badStride));

        // 6. Out-of-bounds CseStrRef inside system_summary.host_hostname
        var badStrRef = (byte[])valid.Clone();
        var summaryOffset = BinaryPrimitives.ReadInt32LittleEndian(
            badStrRef.AsSpan((int)Marshal.OffsetOf<CseSnapshotHeader>(nameof(CseSnapshotHeader.system_summary)), 4));
        var hostnameOffset = summaryOffset + (int)Marshal.OffsetOf<CseSystemSummary>(nameof(CseSystemSummary.host_hostname));
        BinaryPrimitives.WriteUInt32LittleEndian(badStrRef.AsSpan(hostnameOffset, 4), 0x7FFF_0000u);
        BinaryPrimitives.WriteUInt32LittleEndian(badStrRef.AsSpan(hostnameOffset + 4, 4), 128u);
        Assert.Throws<InvalidDataException>(() => ArenaReader.Parse(badStrRef));
    }
}
