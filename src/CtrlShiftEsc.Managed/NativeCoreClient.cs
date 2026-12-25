using System.Text;
using CtrlShiftEsc.Managed.Interop;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.Managed.SafeHandles;

namespace CtrlShiftEsc.Managed;

/// <summary>
/// Live native FFI client backed by <c>ctrlshiftesc_core</c>.
/// Performs an ABI version handshake on construction, owns the native collector via
/// <see cref="CollectorSafeHandle"/>, and runs all blocking OS telemetry calls off the UI thread.
/// </summary>
public sealed unsafe class NativeCoreClient : ICoreClient
{
    private readonly CollectorSafeHandle _collector;
    private int _disposed;

    public NativeCoreClient()
    {
        NativeLibraryResolver.EnsureRegistered();

        var nativeVersion = NativeMethods.cse_abi_version();
        var nativeMajor = nativeVersion >> 16;
        if (nativeMajor != NativeMethods.CSE_ABI_VERSION_MAJOR)
        {
            throw new CoreException(
                CoreStatusCode.AbiMismatch,
                "cse_abi_version",
                $"Expected ABI major {NativeMethods.CSE_ABI_VERSION_MAJOR}, but native library reported {nativeMajor} (0x{nativeVersion:X8}).");
        }

        AbiVersion = nativeVersion;

        CseCollector* rawHandle = null;
        var status = NativeMethods.cse_collector_create(&rawHandle);
        ThrowIfFailed(status, "cse_collector_create");

        if (rawHandle is null)
        {
            throw new CoreException(
                CoreStatusCode.OsError,
                "cse_collector_create",
                "Native collector creation returned a null handle.");
        }

        _collector = new CollectorSafeHandle(rawHandle);
    }

    public uint AbiVersion { get; }

    public PlatformCapabilities GetCapabilities()
    {
        ThrowIfDisposed();

        var addedRef = false;
        try
        {
            _collector.DangerousAddRef(ref addedRef);
            CsePlatformCapabilities rawCaps = default;
            var status = NativeMethods.cse_collector_capabilities(_collector.DangerousGetPointer(), &rawCaps);
            ThrowIfFailed(status, "cse_collector_capabilities");
            return ArenaReader.DecodeCapabilities(in rawCaps);
        }
        finally
        {
            if (addedRef)
            {
                _collector.DangerousRelease();
            }
        }
    }

    /// <summary>
    /// Synchronously captures a raw native <see cref="SnapshotSafeHandle"/> for zero-copy decoding,
    /// benchmarking, or exporting to <c>.csesnap</c> files.
    /// </summary>
    public SnapshotSafeHandle SampleRaw(SamplingMask mask = SamplingMask.All)
    {
        ThrowIfDisposed();

        var addedRef = false;
        try
        {
            _collector.DangerousAddRef(ref addedRef);
            CseSnapshotBuffer rawBuf = default;
            var status = NativeMethods.cse_collector_sample(
                _collector.DangerousGetPointer(),
                (uint)mask,
                &rawBuf);
            ThrowIfFailed(status, "cse_collector_sample");
            return new SnapshotSafeHandle(rawBuf);
        }
        finally
        {
            if (addedRef)
            {
                _collector.DangerousRelease();
            }
        }
    }

    public Task<SystemSnapshot> SampleAsync(
        SamplingMask mask = SamplingMask.All,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var handle = SampleRaw(mask);
            return ArenaReader.Parse(handle);
        }, cancellationToken);
    }

    public Task ExecuteProcessActionAsync(
        uint pid,
        ulong startTimeNs,
        ProcessActionKind action,
        long arg = 0,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var addedRef = false;
            try
            {
                _collector.DangerousAddRef(ref addedRef);
                var status = NativeMethods.cse_process_action(
                    _collector.DangerousGetPointer(),
                    pid,
                    startTimeNs,
                    (CseProcessAction)action,
                    arg);
                ThrowIfFailed(status, "cse_process_action");
            }
            finally
            {
                if (addedRef)
                {
                    _collector.DangerousRelease();
                }
            }
        }, cancellationToken);
    }

    public Task SetProcessPriorityAsync(
        uint pid,
        ulong startTimeNs,
        PriorityLevel level,
        CancellationToken cancellationToken = default) =>
        ExecuteProcessActionAsync(pid, startTimeNs, ProcessActionKind.SetPriority, (long)level, cancellationToken);

    public Task SetProcessEfficiencyModeAsync(
        uint pid,
        ulong startTimeNs,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        ExecuteProcessActionAsync(pid, startTimeNs, ProcessActionKind.SetEfficiencyMode, enabled ? 1L : 0L, cancellationToken);

    public Task SetProcessAffinityAsync(
        uint pid,
        ulong startTimeNs,
        ulong affinityMask,
        CancellationToken cancellationToken = default) =>
        ExecuteProcessActionAsync(pid, startTimeNs, ProcessActionKind.SetAffinity, unchecked((long)affinityMask), cancellationToken);

    public Task ExecuteServiceActionAsync(
        string name,
        ServiceActionKind action,
        string? scope = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var nameBytes = Encoding.UTF8.GetBytes(name);
            var scopeBytes = string.IsNullOrEmpty(scope) ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(scope);

            var addedRef = false;
            try
            {
                _collector.DangerousAddRef(ref addedRef);
                fixed (byte* namePtr = nameBytes)
                fixed (byte* scopePtr = scopeBytes)
                {
                    var status = NativeMethods.cse_service_action(
                        _collector.DangerousGetPointer(),
                        namePtr,
                        checked((uint)nameBytes.Length),
                        scopeBytes.Length > 0 ? scopePtr : null,
                        checked((uint)scopeBytes.Length),
                        (CseServiceAction)action);
                    ThrowIfFailed(status, "cse_service_action");
                }
            }
            finally
            {
                if (addedRef)
                {
                    _collector.DangerousRelease();
                }
            }
        }, cancellationToken);
    }

    public Task ExecuteStartupActionAsync(
        string id,
        StartupActionKind action,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var idBytes = Encoding.UTF8.GetBytes(id);

            var addedRef = false;
            try
            {
                _collector.DangerousAddRef(ref addedRef);
                fixed (byte* idPtr = idBytes)
                {
                    var status = NativeMethods.cse_startup_action(
                        _collector.DangerousGetPointer(),
                        idPtr,
                        checked((uint)idBytes.Length),
                        (CseStartupAction)action);
                    ThrowIfFailed(status, "cse_startup_action");
                }
            }
            finally
            {
                if (addedRef)
                {
                    _collector.DangerousRelease();
                }
            }
        }, cancellationToken);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _collector.Dispose();
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    }

    private static void ThrowIfFailed(CseStatus status, string operation)
    {
        if (status == CseStatus.Ok)
        {
            return;
        }

        string? nativeError = null;
        byte* errPtr = null;
        uint errLen = 0;
        if (NativeMethods.cse_last_error(&errPtr, &errLen) && errPtr is not null && errLen > 0)
        {
            nativeError = Encoding.UTF8.GetString(errPtr, checked((int)errLen));
        }

        throw new CoreException((CoreStatusCode)status, operation, nativeError);
    }
}
