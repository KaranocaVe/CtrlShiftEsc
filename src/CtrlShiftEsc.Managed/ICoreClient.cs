using CtrlShiftEsc.Managed.Models;

namespace CtrlShiftEsc.Managed;

/// <summary>
/// Abstraction over the CtrlShiftEsc telemetry &amp; control backend, implemented by
/// <see cref="NativeCoreClient"/> (live Rust FFI) and <see cref="FixtureCoreClient"/> (deterministic
/// <c>.csesnap</c> replay for headless UI tests).
/// </summary>
public interface ICoreClient : IDisposable
{
    /// <summary>
    /// Packed C ABI version (<c>(MAJOR &lt;&lt; 16) | MINOR</c>).
    /// </summary>
    uint AbiVersion { get; }

    /// <summary>
    /// Queries the host OS telemetry and control capability matrix.
    /// </summary>
    PlatformCapabilities GetCapabilities();

    /// <summary>
    /// Captures a telemetry snapshot off the calling/UI thread for the requested subsystems.
    /// </summary>
    Task<SystemSnapshot> SampleAsync(
        SamplingMask mask = SamplingMask.All,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Dispatches a PID-reuse-safe process control action verified by <c>(pid, startTimeNs)</c>.
    /// </summary>
    Task ExecuteProcessActionAsync(
        uint pid,
        ulong startTimeNs,
        ProcessActionKind action,
        long arg = 0,
        CancellationToken cancellationToken = default);

    Task SetProcessPriorityAsync(
        uint pid,
        ulong startTimeNs,
        PriorityLevel level,
        CancellationToken cancellationToken = default);

    Task SetProcessEfficiencyModeAsync(
        uint pid,
        ulong startTimeNs,
        bool enabled,
        CancellationToken cancellationToken = default);

    Task SetProcessAffinityAsync(
        uint pid,
        ulong startTimeNs,
        ulong affinityMask,
        CancellationToken cancellationToken = default);

    Task ExecuteServiceActionAsync(
        string name,
        ServiceActionKind action,
        string? scope = null,
        CancellationToken cancellationToken = default);

    Task ExecuteStartupActionAsync(
        string id,
        StartupActionKind action,
        CancellationToken cancellationToken = default);
}
