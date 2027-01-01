using System.Buffers.Binary;
using System.Runtime.InteropServices;
using CtrlShiftEsc.Managed.Interop;
using CtrlShiftEsc.Managed.Models;
using Xunit;

namespace CtrlShiftEsc.Managed.Tests;

public sealed class ArenaReaderFuzzAndStressTests
{
    private static string ResolveSyntheticFixturePath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "tests", "fixtures", "synthetic-desktop.csesnap");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException("Could not locate tests/fixtures/synthetic-desktop.csesnap.");
    }

    [Fact]
    public void ArenaReader_RejectsOverlappingSections_HeaderOverlap_AndNonZeroOffsetZeroLenStrRef()
    {
        byte[] valid = File.ReadAllBytes(ResolveSyntheticFixturePath());

        // 1. Section overlapping CseSnapshotHeader [0..headerSize) -> rejected.
        var headerOverlap = (byte[])valid.Clone();
        int procDescOff = (int)Marshal.OffsetOf<CseSnapshotHeader>(nameof(CseSnapshotHeader.processes));
        BinaryPrimitives.WriteUInt32LittleEndian(headerOverlap.AsSpan(procDescOff, 4), 64u); // 8-byte aligned, inside header
        Assert.Throws<InvalidDataException>(() => ArenaReader.Parse(headerOverlap));

        // 2. Two data sections overlapping (disks offset pointed onto system_summary offset) -> rejected.
        var sectionOverlap = (byte[])valid.Clone();
        int sumDescOff = (int)Marshal.OffsetOf<CseSnapshotHeader>(nameof(CseSnapshotHeader.system_summary));
        int diskDescOff = (int)Marshal.OffsetOf<CseSnapshotHeader>(nameof(CseSnapshotHeader.disks));
        uint sumOffset = BinaryPrimitives.ReadUInt32LittleEndian(sectionOverlap.AsSpan(sumDescOff, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(sectionOverlap.AsSpan(diskDescOff, 4), sumOffset);
        Assert.Throws<InvalidDataException>(() => ArenaReader.Parse(sectionOverlap));

        // 3. string_pool overlapping processes -> rejected.
        var poolOverlap = (byte[])valid.Clone();
        int poolDescOff = (int)Marshal.OffsetOf<CseSnapshotHeader>(nameof(CseSnapshotHeader.string_pool));
        uint procOffset = BinaryPrimitives.ReadUInt32LittleEndian(poolOverlap.AsSpan(procDescOff, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(poolOverlap.AsSpan(poolDescOff, 4), procOffset);
        Assert.Throws<InvalidDataException>(() => ArenaReader.Parse(poolOverlap));

        // 4. Zero-length CseStrRef with bogus out-of-bounds offset (not CSE_STR_NONE_OFFSET) -> rejected.
        var badZeroLenStr = (byte[])valid.Clone();
        int hostOff = (int)sumOffset + (int)Marshal.OffsetOf<CseSystemSummary>(nameof(CseSystemSummary.host_hostname));
        BinaryPrimitives.WriteUInt32LittleEndian(badZeroLenStr.AsSpan(hostOff, 4), 0xDEAD_0000u);
        BinaryPrimitives.WriteUInt32LittleEndian(badZeroLenStr.AsSpan(hostOff + 4, 4), 0u);
        Assert.Throws<InvalidDataException>(() => ArenaReader.Parse(badZeroLenStr));
    }

    [Fact]
    public void ArenaReader_DeterministicBinaryFuzzer_5000Mutations_NeverCrashesOrThrowsUnexpectedly()
    {
        byte[] valid = File.ReadAllBytes(ResolveSyntheticFixturePath());
        var rng = new Random(20270101);
        byte[] scratch = new byte[valid.Length + 16];
        int validParses = 0;
        int cleanRejections = 0;

        for (int iter = 0; iter < 5000; iter++)
        {
            ReadOnlySpan<byte> candidate;
            int mode = iter % 6;

            if (mode == 0)
            {
                // Random bit/byte flips inside the header & slice descriptors.
                valid.CopyTo(scratch, 0);
                int flips = 1 + (iter % 4);
                for (int f = 0; f < flips; f++)
                {
                    int pos = rng.Next(0, Math.Min(320, valid.Length));
                    scratch[pos] ^= (byte)(1 << rng.Next(0, 8));
                }

                candidate = scratch.AsSpan(0, valid.Length);
            }
            else if (mode == 1)
            {
                // Random corruptions inside payloads / string pool (including invalid UTF-8 bytes 0xFF/0xFE).
                valid.CopyTo(scratch, 0);
                int flips = 1 + (iter % 8);
                for (int f = 0; f < flips; f++)
                {
                    int pos = rng.Next(0, valid.Length);
                    scratch[pos] = (byte)(rng.Next(0, 3) == 0 ? 0xFF : rng.Next(0, 256));
                }

                candidate = scratch.AsSpan(0, valid.Length);
            }
            else if (mode == 2)
            {
                // Random truncations from 0 up to valid.Length - 1.
                int truncLen = rng.Next(0, valid.Length);
                valid.AsSpan(0, truncLen).CopyTo(scratch);
                candidate = scratch.AsSpan(0, truncLen);
            }
            else if (mode == 3)
            {
                // Unaligned base span (+1, +2, +3, +5 bytes offset) with optional mutations.
                int shift = 1 + (iter % 7);
                valid.CopyTo(scratch, shift);
                if (iter % 2 == 0)
                {
                    int pos = shift + rng.Next(0, valid.Length);
                    scratch[pos] ^= 0xAA;
                }

                candidate = scratch.AsSpan(shift, valid.Length);
            }
            else if (mode == 4)
            {
                // Valid header magic & ABI with completely random trailing descriptors/bytes.
                int len = rng.Next(0, 2048);
                Span<byte> randomBuf = scratch.AsSpan(0, len);
                rng.NextBytes(randomBuf);
                if (len >= 8)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(randomBuf[..4], NativeMethods.CSE_SNAPSHOT_MAGIC);
                    BinaryPrimitives.WriteUInt32LittleEndian(randomBuf[4..8], NativeMethods.CSE_ABI_VERSION);
                }

                candidate = randomBuf;
            }
            else
            {
                // Pure random bytes.
                int len = rng.Next(0, 1024);
                Span<byte> randomBuf = scratch.AsSpan(0, len);
                rng.NextBytes(randomBuf);
                candidate = randomBuf;
            }

            try
            {
                SystemSnapshot snap = ArenaReader.Parse(candidate);
                Assert.NotNull(snap.Host);
                Assert.NotNull(snap.Processes);
                Assert.NotNull(snap.Gpus);
                validParses++;
            }
            catch (InvalidDataException)
            {
                cleanRejections++;
            }
            catch (Exception ex)
            {
                Assert.Fail($"Fuzz iteration {iter} (mode={mode}) threw unexpected {ex.GetType().Name}: {ex.Message}");
            }
        }

        Assert.True(cleanRejections > 2000, $"Expected >2000 clean InvalidDataException rejections, got {cleanRejections}.");
        Assert.True(validParses > 100, $"Expected >100 valid parses across unaligned/benign payload flips, got {validParses}.");
    }

    [Fact]
    public void ArenaReader_TwoWayInternTable_RotatesSlotsUnderHeavyChurnAndReturnsExactStrings()
    {
        byte[] valid = File.ReadAllBytes(ResolveSyntheticFixturePath());
        int sumOff = BinaryPrimitives.ReadInt32LittleEndian(
            valid.AsSpan((int)Marshal.OffsetOf<CseSnapshotHeader>(nameof(CseSnapshotHeader.system_summary)), 4));
        int poolOff = BinaryPrimitives.ReadInt32LittleEndian(
            valid.AsSpan((int)Marshal.OffsetOf<CseSnapshotHeader>(nameof(CseSnapshotHeader.string_pool)), 4));
        int hostStrOff = BinaryPrimitives.ReadInt32LittleEndian(
            valid.AsSpan(sumOff + (int)Marshal.OffsetOf<CseSystemSummary>(nameof(CseSystemSummary.host_hostname)), 4));
        int hostStrLen = BinaryPrimitives.ReadInt32LittleEndian(
            valid.AsSpan(sumOff + (int)Marshal.OffsetOf<CseSystemSummary>(nameof(CseSystemSummary.host_hostname)) + 4, 4));
        Assert.True(hostStrLen >= 10);

        byte[] scratch = (byte[])valid.Clone();
        Span<byte> hostSlice = scratch.AsSpan(poolOff + hostStrOff, hostStrLen);

        // Pass through 16,500 distinct strings (> 2 * 8192 slots) twice to force eviction on both slots
        // and verify exact string decoding with zero hash-collision misreads.
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < 16_500; i++)
            {
                string expected = $"u{i:D8}";
                for (int c = 0; c < expected.Length; c++)
                {
                    hostSlice[c] = (byte)expected[c];
                }

                // Sample frequently across the entire sweep.
                if (i % 250 == 0 || i == 16_499)
                {
                    SystemSnapshot parsed = ArenaReader.Parse(scratch);
                    Assert.StartsWith(expected, parsed.Host.Hostname, StringComparison.Ordinal);
                }
                else
                {
                    _ = ArenaReader.Parse(scratch);
                }
            }
        }
    }

    [Fact]
    public async Task NativeCoreClient_MultipleConcurrentCollectors_StressAcrossAllMasksAndDispose()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        NativeCoreClient[] clients =
        [
            new NativeCoreClient(),
            new NativeCoreClient(),
            new NativeCoreClient(),
        ];

        SamplingMask[] masks =
        [
            SamplingMask.SystemSummary,
            SamplingMask.SystemSummary | SamplingMask.CpuCores | SamplingMask.Memory,
            SamplingMask.SystemSummary | SamplingMask.Disks | SamplingMask.Networks | SamplingMask.Gpus,
            SamplingMask.SystemSummary | SamplingMask.Processes,
            SamplingMask.All,
        ];

        try
        {
            Task[] workers = new Task[6];
            for (int w = 0; w < workers.Length; w++)
            {
                int workerId = w;
                NativeCoreClient client = clients[workerId % clients.Length];
                workers[w] = Task.Run(async () =>
                {
                    for (int iter = 0; iter < 12; iter++)
                    {
                        SamplingMask mask = masks[(workerId + iter) % masks.Length];
                        SystemSnapshot snap = await client.SampleAsync(mask, ct);
                        Assert.True(snap.Sequence > 0);
                        Assert.True(snap.Host.LogicalCoreCount >= 1);
                        if (mask.HasFlag(SamplingMask.Processes))
                        {
                            Assert.NotEmpty(snap.Processes);
                        }
                    }
                }, ct);
            }

            await Task.WhenAll(workers);
        }
        finally
        {
            foreach (NativeCoreClient client in clients)
            {
                client.Dispose();
            }
        }

        // After disposal, every collector must deterministically reject calls with ObjectDisposedException.
        foreach (NativeCoreClient client in clients)
        {
            Assert.Throws<ObjectDisposedException>(() => client.GetCapabilities());
            await Assert.ThrowsAsync<ObjectDisposedException>(() => client.SampleAsync(SamplingMask.SystemSummary, ct));
        }
    }
}
