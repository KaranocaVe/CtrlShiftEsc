namespace CtrlShiftEsc.Managed.Models;

/// <summary>
/// Runtime capability matrix exposed by the native OS telemetry backend so UI surfaces adapt
/// honestly without fabricating unsupported OS concepts.
/// </summary>
public sealed record PlatformCapabilities(
    PlatformId Platform,
    ArchId Arch,
    PrivilegeLevel PrivilegeLevel,
    ServicesBackendKind ServicesBackend,
    bool CpuPerCore,
    bool CpuLiveFrequency,
    bool CpuCacheInfo,
    bool CpuTemperature,
    bool CpuPower,
    bool MemoryCompressed,
    bool MemoryPressure,
    bool MemoryHardwareInfo,
    bool DiskIopsLatency,
    bool GpuUtilization,
    bool GpuEngines,
    bool GpuUnifiedMemory,
    bool GpuTemperature,
    bool GpuPower,
    bool ProcessGpu,
    bool ProcessNetwork,
    bool ProcessThreads,
    bool ProcessHandles,
    bool ProcessPriority,
    bool ProcessAffinity,
    bool ProcessSuspendResume,
    bool ProcessEfficiencyMode,
    bool StartupApps,
    bool UserSessions);
