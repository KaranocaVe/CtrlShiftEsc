using CtrlShiftEsc.Managed.Interop;
using Microsoft.Win32.SafeHandles;

namespace CtrlShiftEsc.Managed.SafeHandles;

/// <summary>
/// Deterministic <see cref="SafeHandle"/> owning a native Rust <c>CseCollector*</c> instance.
/// Guarantees <c>cse_collector_destroy</c> runs on disposal and as a finalizer safety net.
/// </summary>
internal sealed class CollectorSafeHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public CollectorSafeHandle()
        : base(ownsHandle: true)
    {
    }

    internal unsafe CollectorSafeHandle(CseCollector* pointer)
        : base(ownsHandle: true)
    {
        SetHandle((nint)pointer);
    }

    internal unsafe CseCollector* DangerousGetPointer() => (CseCollector*)handle;

    protected override unsafe bool ReleaseHandle()
    {
        if (handle != IntPtr.Zero)
        {
            NativeMethods.cse_collector_destroy((CseCollector*)handle);
            handle = IntPtr.Zero;
        }

        return true;
    }
}
