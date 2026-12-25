using CtrlShiftEsc.Managed.Interop;
using CtrlShiftEsc.Managed.Models;

namespace CtrlShiftEsc.Managed;

/// <summary>
/// Deterministic offline <see cref="ICoreClient"/> that replays one or more <c>.csesnap</c> flat
/// binary arena fixtures without invoking native OS telemetry — ideal for Avalonia Headless UI
/// tests and cross-platform visual regression suites.
/// </summary>
public sealed class FixtureCoreClient : ICoreClient
{
    private readonly ReadOnlyMemory<byte>[] _frames;
    private readonly PlatformCapabilities _capabilities;
    private int _frameCursor;
    private int _disposed;

    public FixtureCoreClient(ReadOnlyMemory<byte> fixtureBytes)
        : this([fixtureBytes])
    {
    }

    public FixtureCoreClient(IReadOnlyList<ReadOnlyMemory<byte>> frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        if (frames.Count == 0)
        {
            throw new ArgumentException("At least one .csesnap fixture frame is required.", nameof(frames));
        }

        _frames = new ReadOnlyMemory<byte>[frames.Count];
        for (var i = 0; i < frames.Count; i++)
        {
            // Validate every fixture eagerly so corrupt test inputs fail immediately at construction.
            var caps = ArenaReader.ParseCapabilities(frames[i].Span);
            if (i == 0)
            {
                _capabilities = caps;
            }

            _frames[i] = frames[i];
        }

        _capabilities ??= ArenaReader.ParseCapabilities(_frames[0].Span);
    }

    public static FixtureCoreClient FromFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new FixtureCoreClient(File.ReadAllBytes(path));
    }

    public static FixtureCoreClient FromFiles(params string[] paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var frames = new ReadOnlyMemory<byte>[paths.Length];
        for (var i = 0; i < paths.Length; i++)
        {
            frames[i] = File.ReadAllBytes(paths[i]);
        }

        return new FixtureCoreClient(frames);
    }

    public uint AbiVersion => NativeMethods.CSE_ABI_VERSION;

    public PlatformCapabilities GetCapabilities()
    {
        ThrowIfDisposed();
        return _capabilities;
    }

    public Task<SystemSnapshot> SampleAsync(
        SamplingMask mask = SamplingMask.All,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();

        var index = (int)((uint)(Interlocked.Increment(ref _frameCursor) - 1) % (uint)_frames.Length);
        var snapshot = ArenaReader.Parse(_frames[index].Span);
        return Task.FromResult(snapshot);
    }

    public Task ExecuteProcessActionAsync(
        uint pid,
        ulong startTimeNs,
        ProcessActionKind action,
        long arg = 0,
        CancellationToken cancellationToken = default) =>
        Task.FromException(new CoreException(
            CoreStatusCode.NotSupported,
            "ExecuteProcessActionAsync",
            "Process control actions are not supported in offline .csesnap fixture replay mode."));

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
        CancellationToken cancellationToken = default) =>
        Task.FromException(new CoreException(
            CoreStatusCode.NotSupported,
            "ExecuteServiceActionAsync",
            "Service control actions are not supported in offline .csesnap fixture replay mode."));

    public Task ExecuteStartupActionAsync(
        string id,
        StartupActionKind action,
        CancellationToken cancellationToken = default) =>
        Task.FromException(new CoreException(
            CoreStatusCode.NotSupported,
            "ExecuteStartupActionAsync",
            "Startup app control actions are not supported in offline .csesnap fixture replay mode."));

    public void Dispose()
    {
        Interlocked.Exchange(ref _disposed, 1);
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    }
}
