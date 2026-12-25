using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CtrlShiftEsc.Managed.Interop;
using CtrlShiftEsc.Managed.Models;
using Xunit;

namespace CtrlShiftEsc.Managed.Tests;

public sealed unsafe class AbiParityTests
{
    [Fact]
    public void WireStructSizesMatchRustCompileTimeAssertions()
    {
        Assert.Equal(0x3145_5343u, NativeMethods.CSE_SNAPSHOT_MAGIC);
        Assert.Equal((1u << 16) | 0u, NativeMethods.CSE_ABI_VERSION);
        Assert.Equal(uint.MaxValue, NativeMethods.CSE_STR_NONE_OFFSET);

        if (IntPtr.Size == 8)
        {
            Assert.Equal(24, sizeof(CseSnapshotBuffer));
        }

        Assert.Equal(32, sizeof(CsePlatformCapabilities));
        Assert.Equal(16, sizeof(CseSliceDesc));
        Assert.Equal(8, sizeof(CseStrRef));
        Assert.Equal(256, sizeof(CseSnapshotHeader));
        Assert.Equal(504, sizeof(CseSystemSummary));
        Assert.Equal(56, sizeof(CseCpuCoreRow));
        Assert.Equal(128, sizeof(CseDiskRow));
        Assert.Equal(136, sizeof(CseNetworkRow));
        Assert.Equal(192, sizeof(CseGpuRow));
        Assert.Equal(240, sizeof(CseProcessRow));
        Assert.Equal(56, sizeof(CseStartupAppRow));
        Assert.Equal(88, sizeof(CseUserSessionRow));
        Assert.Equal(64, sizeof(CseServiceRow));

        // Every arena row stride must be an exact multiple of 8 bytes.
        Assert.Equal(0, sizeof(CseSnapshotHeader) % 8);
        Assert.Equal(0, sizeof(CseSystemSummary) % 8);
        Assert.Equal(0, sizeof(CseCpuCoreRow) % 8);
        Assert.Equal(0, sizeof(CseDiskRow) % 8);
        Assert.Equal(0, sizeof(CseNetworkRow) % 8);
        Assert.Equal(0, sizeof(CseGpuRow) % 8);
        Assert.Equal(0, sizeof(CseProcessRow) % 8);
        Assert.Equal(0, sizeof(CseStartupAppRow) % 8);
        Assert.Equal(0, sizeof(CseUserSessionRow) % 8);
        Assert.Equal(0, sizeof(CseServiceRow) % 8);
    }

    [Fact]
    public void WireStructAlignmentsMatchRustCompileTimeAssertions()
    {
        if (IntPtr.Size == 8)
        {
            Assert.Equal(8, AlignOf<CseSnapshotBuffer>());
        }

        Assert.Equal(4, AlignOf<CsePlatformCapabilities>());
        Assert.Equal(4, AlignOf<CseSliceDesc>());
        Assert.Equal(4, AlignOf<CseStrRef>());
        Assert.Equal(8, AlignOf<CseSnapshotHeader>());
        Assert.Equal(8, AlignOf<CseSystemSummary>());
        Assert.Equal(8, AlignOf<CseCpuCoreRow>());
        Assert.Equal(8, AlignOf<CseDiskRow>());
        Assert.Equal(8, AlignOf<CseNetworkRow>());
        Assert.Equal(8, AlignOf<CseGpuRow>());
        Assert.Equal(8, AlignOf<CseProcessRow>());
        Assert.Equal(4, AlignOf<CseStartupAppRow>());
        Assert.Equal(8, AlignOf<CseUserSessionRow>());
        Assert.Equal(4, AlignOf<CseServiceRow>());
    }

    [Fact]
    public void HeaderKeyFieldOffsetsMatchWireContract()
    {
        Assert.Equal(0, (int)Marshal.OffsetOf<CseSnapshotHeader>(nameof(CseSnapshotHeader.magic)));
        Assert.Equal(4, (int)Marshal.OffsetOf<CseSnapshotHeader>(nameof(CseSnapshotHeader.abi_version)));
        Assert.Equal(8, (int)Marshal.OffsetOf<CseSnapshotHeader>(nameof(CseSnapshotHeader.total_bytes)));
        Assert.Equal(64, (int)Marshal.OffsetOf<CseSnapshotHeader>(nameof(CseSnapshotHeader.capabilities)));
        Assert.Equal(96, (int)Marshal.OffsetOf<CseSnapshotHeader>(nameof(CseSnapshotHeader.system_summary)));
        Assert.Equal(240, (int)Marshal.OffsetOf<CseSnapshotHeader>(nameof(CseSnapshotHeader.string_pool)));
    }

    [Fact]
    public void MetricAvailabilityEnumIsUnifiedAcrossManagedAndUi()
    {
        // Verify LocalizationService / MetricFormatter consume CtrlShiftEsc.Managed.Models.MetricAvailability directly.
        Assert.Equal("—", CtrlShiftEsc.UI.Localization.MetricFormatter.FormatPercent(50.0, MetricAvailability.Unsupported));
        Assert.Equal("—", CtrlShiftEsc.UI.Localization.MetricFormatter.FormatBytes(1024UL, MetricAvailability.PermissionDenied));
        Assert.Equal(0, (byte)MetricAvailability.Available);
        Assert.Equal(5, (byte)MetricAvailability.CollectionFailed);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AlignProbe<T> where T : unmanaged
    {
        public byte Pad;
        public T Value;
    }

    private static int AlignOf<T>() where T : unmanaged
    {
        AlignProbe<T> probe = default;
        return (int)((byte*)Unsafe.AsPointer(ref probe.Value) - (byte*)Unsafe.AsPointer(ref probe.Pad));
    }
}
