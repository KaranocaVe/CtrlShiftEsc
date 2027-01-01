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

        // 7. CseStrRef uint32 wraparound (offset + len overflows u32)
        var wrapStrRef = (byte[])valid.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(wrapStrRef.AsSpan(hostnameOffset, 4), 0xFFFF_FFF0u);
        BinaryPrimitives.WriteUInt32LittleEndian(wrapStrRef.AsSpan(hostnameOffset + 4, 4), 0x20u);
        Assert.Throws<InvalidDataException>(() => ArenaReader.Parse(wrapStrRef));
    }

    [Fact]
    public void ValidatesOpenViewHeaderSectionAlignmentOverflowAndCapabilities()
    {
        var valid = File.ReadAllBytes(ResolveSyntheticFixturePath());

        // ABI minor forward-compatibility: major == 2, minor == 1 MUST succeed; major 0/1 MUST fail.
        var minorBump = (byte[])valid.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(minorBump.AsSpan(4, 4), (NativeMethods.CSE_ABI_VERSION_MAJOR << 16) | 1u);
        SystemSnapshot minorSnap = ArenaReader.Parse(minorBump);
        Assert.Equal(42UL, minorSnap.Sequence);

        foreach (uint badMajor in new[] { 0u, 1u, 3u })
        {
            var bad = (byte[])valid.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(bad.AsSpan(4, 4), badMajor << 16);
            Assert.Throws<InvalidDataException>(() => ArenaReader.Parse(bad));
        }

        // Trailing slack bytes after header.total_bytes MUST be accepted cleanly.
        var withSlack = new byte[valid.Length + 64];
        valid.CopyTo(withSlack, 0);
        Assert.Equal(42UL, ArenaReader.Parse(withSlack).Sequence);

        // header.total_bytes smaller than CseSnapshotHeader -> rejected.
        var tinyTotal = (byte[])valid.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(tinyTotal.AsSpan(8, 4), 16u);
        Assert.Throws<InvalidDataException>(() => ArenaReader.Parse(tinyTotal));

        // header.total_bytes larger than buffer -> rejected.
        var hugeTotal = (byte[])valid.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(hugeTotal.AsSpan(8, 4), (uint)(valid.Length + 64));
        Assert.Throws<InvalidDataException>(() => ArenaReader.Parse(hugeTotal));

        // system_summary.count == 0 and == 2 -> rejected.
        int sumDescOff = (int)Marshal.OffsetOf<CseSnapshotHeader>(nameof(CseSnapshotHeader.system_summary));
        foreach (uint badCount in new[] { 0u, 2u })
        {
            var badSum = (byte[])valid.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(badSum.AsSpan(sumDescOff + 4, 4), badCount);
            Assert.Throws<InvalidDataException>(() => ArenaReader.Parse(badSum));
        }

        // Non-8-byte-aligned section offset on processes -> rejected.
        int procDescOff = (int)Marshal.OffsetOf<CseSnapshotHeader>(nameof(CseSnapshotHeader.processes));
        var unaligned = (byte[])valid.Clone();
        uint origProcOff = BinaryPrimitives.ReadUInt32LittleEndian(unaligned.AsSpan(procDescOff, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(unaligned.AsSpan(procDescOff, 4), origProcOff + 1u);
        Assert.Throws<InvalidDataException>(() => ArenaReader.Parse(unaligned));

        // Section count * stride overflow -> rejected.
        var overflow = (byte[])valid.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(overflow.AsSpan(procDescOff + 4, 4), 0x4000_0000u);
        Assert.Throws<InvalidDataException>(() => ArenaReader.Parse(overflow));

        // string_pool.stride != 1 -> rejected.
        int poolDescOff = (int)Marshal.OffsetOf<CseSnapshotHeader>(nameof(CseSnapshotHeader.string_pool));
        var badPoolStride = (byte[])valid.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(badPoolStride.AsSpan(poolDescOff + 8, 4), 2u);
        Assert.Throws<InvalidDataException>(() => ArenaReader.Parse(badPoolStride));

        // string_pool out-of-bounds -> rejected.
        var badPoolLen = (byte[])valid.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(badPoolLen.AsSpan(poolDescOff + 4, 4), 0x7FFF_0000u);
        Assert.Throws<InvalidDataException>(() => ArenaReader.Parse(badPoolLen));

        // Null SnapshotSafeHandle -> ArgumentNullException.
        Assert.Throws<ArgumentNullException>(() => ArenaReader.Parse((SafeHandles.SnapshotSafeHandle)null!));

        // ParseCapabilities direct checks.
        Assert.Throws<InvalidDataException>(() => ArenaReader.ParseCapabilities(valid.AsSpan(0, 32)));
        PlatformCapabilities caps = ArenaReader.ParseCapabilities(valid);
        Assert.Equal(PlatformId.MacOs, caps.Platform);
    }

    [Fact]
    public void MetricValueAvailabilityAndRawByteClampingAreHonest()
    {
        var valid = File.ReadAllBytes(ResolveSyntheticFixturePath());
        int sumOff = BinaryPrimitives.ReadInt32LittleEndian(
            valid.AsSpan((int)Marshal.OffsetOf<CseSnapshotHeader>(nameof(CseSnapshotHeader.system_summary)), 4));
        int availOff = sumOff + (int)Marshal.OffsetOf<CseSystemSummary>(nameof(CseSystemSummary.cpu_temperature_celsius_avail));

        foreach (MetricAvailability expected in Enum.GetValues<MetricAvailability>())
        {
            var mutated = (byte[])valid.Clone();
            mutated[availOff] = (byte)expected;
            SystemSnapshot snap = ArenaReader.Parse(mutated);
            Assert.Equal(expected, snap.Cpu.TemperatureCelsius.Availability);
            Assert.Equal(expected == MetricAvailability.Available, snap.Cpu.TemperatureCelsius.IsAvailable);
        }

        // Out-of-range raw availability bytes (6, 255) clamp defensively to CollectionFailed.
        foreach (byte rawBad in new byte[] { 6, 255 })
        {
            var mutated = (byte[])valid.Clone();
            mutated[availOff] = rawBad;
            SystemSnapshot snap = ArenaReader.Parse(mutated);
            Assert.Equal(MetricAvailability.CollectionFailed, snap.Cpu.TemperatureCelsius.Availability);
            Assert.False(snap.Cpu.TemperatureCelsius.IsAvailable);
        }

        Assert.Throws<ArgumentException>(() => MetricValue<int>.Unavailable(MetricAvailability.Available));
        Assert.Equal(0, MetricValue<int>.Unavailable(MetricAvailability.Unsupported).GetValueOrDefault());
        Assert.Equal(77, MetricValue<int>.Available(77).GetValueOrDefault());
    }

    [Fact]
    public void DecodeOptionalFieldsGpuEnginesAndInternTableSaturation()
    {
        var valid = File.ReadAllBytes(ResolveSyntheticFixturePath());
        int sumOff = BinaryPrimitives.ReadInt32LittleEndian(
            valid.AsSpan((int)Marshal.OffsetOf<CseSnapshotHeader>(nameof(CseSnapshotHeader.system_summary)), 4));
        int containerOff = sumOff + (int)Marshal.OffsetOf<CseSystemSummary>(nameof(CseSystemSummary.host_container_runtime));

        // Optional string: (CSE_STR_NONE_OFFSET, 0) -> null; (0, 0) -> ""
        var optNull = (byte[])valid.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(optNull.AsSpan(containerOff, 4), NativeMethods.CSE_STR_NONE_OFFSET);
        BinaryPrimitives.WriteUInt32LittleEndian(optNull.AsSpan(containerOff + 4, 4), 0u);
        Assert.Null(ArenaReader.Parse(optNull).Host.ContainerRuntime);

        var optEmpty = (byte[])valid.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(optEmpty.AsSpan(containerOff, 4), 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(optEmpty.AsSpan(containerOff + 4, 4), 0u);
        Assert.Equal(string.Empty, ArenaReader.Parse(optEmpty).Host.ContainerRuntime);

        // Disk FormattedBytes & HasPageFile 3-state bitfield decoding
        int disksDescOff = (int)Marshal.OffsetOf<CseSnapshotHeader>(nameof(CseSnapshotHeader.disks));
        int disk0Off = BinaryPrimitives.ReadInt32LittleEndian(valid.AsSpan(disksDescOff, 4));
        int fmtMibOff = disk0Off + (int)Marshal.OffsetOf<CseDiskRow>(nameof(CseDiskRow.formatted_mib));
        int diskFlagsOff = disk0Off + (int)Marshal.OffsetOf<CseDiskRow>(nameof(CseDiskRow.flags));

        var diskMut = (byte[])valid.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(diskMut.AsSpan(fmtMibOff, 4), 512u);
        BinaryPrimitives.WriteUInt32LittleEndian(
            diskMut.AsSpan(diskFlagsOff, 4),
            NativeMethods.CSE_DISK_FLAG_IS_SYSTEM | NativeMethods.CSE_DISK_FLAG_HAS_PAGE_FILE_AVAIL | NativeMethods.CSE_DISK_FLAG_HAS_PAGE_FILE);
        SystemSnapshot diskSnap = ArenaReader.Parse(diskMut);
        Assert.True(diskSnap.Disks[0].FormattedBytes.IsAvailable);
        Assert.Equal(512UL * 1024 * 1024, diskSnap.Disks[0].FormattedBytes.Value);
        Assert.True(diskSnap.Disks[0].HasPageFile.IsAvailable);
        Assert.True(diskSnap.Disks[0].HasPageFile.Value);

        // Intern table stress: parse > 9000 distinct strings by varying hostname bytes across
        // repeated parses to exceed the 8192-slot 2-way associative intern cache cleanly.
        int poolDescOff = (int)Marshal.OffsetOf<CseSnapshotHeader>(nameof(CseSnapshotHeader.string_pool));
        int poolOff = BinaryPrimitives.ReadInt32LittleEndian(valid.AsSpan(poolDescOff, 4));
        int hostStrOff = BinaryPrimitives.ReadInt32LittleEndian(valid.AsSpan(sumOff + (int)Marshal.OffsetOf<CseSystemSummary>(nameof(CseSystemSummary.host_hostname)), 4));
        int hostStrLen = BinaryPrimitives.ReadInt32LittleEndian(valid.AsSpan(sumOff + (int)Marshal.OffsetOf<CseSystemSummary>(nameof(CseSystemSummary.host_hostname)) + 4, 4));
        Assert.True(hostStrLen >= 8);

        var scratch = (byte[])valid.Clone();
        Span<byte> hostSlice = scratch.AsSpan(poolOff + hostStrOff, hostStrLen);
        for (int i = 0; i < 9000; i++)
        {
            string tag = $"h{i:D7}";
            for (int c = 0; c < tag.Length; c++)
            {
                hostSlice[c] = (byte)tag[c];
            }

            if (i % 1000 == 0 || i == 8999)
            {
                SystemSnapshot parsed = ArenaReader.Parse(scratch);
                Assert.StartsWith(tag, parsed.Host.Hostname, StringComparison.Ordinal);
            }
            else
            {
                _ = ArenaReader.Parse(scratch);
            }
        }
    }
}
