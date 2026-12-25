using System.Runtime.InteropServices;
using CtrlShiftEsc.Managed.Interop;

namespace CtrlShiftEsc.Managed.SafeHandles;

/// <summary>
/// Deterministic <see cref="SafeHandle"/> owning a Rust-allocated <c>CseSnapshotBuffer</c>.
/// Guarantees allocator-matched release via <c>cse_snapshot_free</c> on disposal and finalization.
/// </summary>
public sealed class SnapshotSafeHandle : SafeHandle
{
    private readonly uint _len;
    private readonly uint _cap;
    private readonly uint _reserved;
    private readonly uint _pad;

    internal unsafe SnapshotSafeHandle(CseSnapshotBuffer buffer)
        : base(IntPtr.Zero, ownsHandle: true)
    {
        SetHandle((nint)buffer.ptr);
        _len = buffer.len;
        _cap = buffer.cap;
        _reserved = buffer.reserved;
        _pad = buffer._pad;
    }

    public override bool IsInvalid => handle == IntPtr.Zero;

    /// <summary>
    /// Byte length of the encoded flat binary arena.
    /// </summary>
    public int Length => checked((int)_len);

    /// <summary>
    /// Returns a read-only span over the underlying native arena bytes.
    /// The caller must keep this handle alive for the lifetime of the returned span.
    /// </summary>
    public unsafe ReadOnlySpan<byte> AsReadOnlySpan()
    {
        ObjectDisposedException.ThrowIf(IsClosed, this);
        if (IsInvalid || _len == 0)
        {
            return ReadOnlySpan<byte>.Empty;
        }

        return new ReadOnlySpan<byte>((void*)handle, checked((int)_len));
    }

    /// <summary>
    /// Copies the raw self-contained <c>.csesnap</c> arena bytes into a managed array.
    /// </summary>
    public byte[] ToArray()
    {
        var addedRef = false;
        try
        {
            DangerousAddRef(ref addedRef);
            return AsReadOnlySpan().ToArray();
        }
        finally
        {
            if (addedRef)
            {
                DangerousRelease();
            }
        }
    }

    protected override unsafe bool ReleaseHandle()
    {
        if (handle != IntPtr.Zero)
        {
            var buf = new CseSnapshotBuffer
            {
                ptr = (byte*)handle,
                len = _len,
                cap = _cap,
                reserved = _reserved,
                _pad = _pad,
            };
            NativeMethods.cse_snapshot_free(buf);
            handle = IntPtr.Zero;
        }

        return true;
    }
}
