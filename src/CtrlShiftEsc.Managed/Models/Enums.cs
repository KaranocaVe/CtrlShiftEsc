namespace CtrlShiftEsc.Managed.Models;

/// <summary>
/// Explicit 6-state metric availability matching the Rust core ABI contract.
/// Missing, unsupported, or permission-restricted metrics must never be disguised as zero.
/// </summary>
public enum MetricAvailability : byte
{
    Available = 0,
    Unsupported = 1,
    PermissionDenied = 2,
    TemporarilyUnavailable = 3,
    NotApplicable = 4,
    CollectionFailed = 5,
}

public enum PlatformId : byte
{
    Unknown = 0,
    Windows = 1,
    MacOs = 2,
    Linux = 3,
}

public enum ArchId : byte
{
    Unknown = 0,
    X86_64 = 1,
    Aarch64 = 2,
    X86 = 3,
}

public enum PrivilegeLevel : byte
{
    Standard = 0,
    Elevated = 1,
}

public enum ServicesBackendKind : byte
{
    None = 0,
    WindowsScm = 1,
    MacOsLaunchd = 2,
    LinuxSystemd = 3,
}

[Flags]
public enum SamplingMask : uint
{
    None = 0,
    SystemSummary = 1u << 0,
    CpuCores = 1u << 1,
    Memory = 1u << 2,
    Disks = 1u << 3,
    Networks = 1u << 4,
    Gpus = 1u << 5,
    Processes = 1u << 6,
    ProcessDetails = 1u << 7,
    StartupApps = 1u << 8,
    Users = 1u << 9,
    Services = 1u << 10,
    All = SystemSummary
        | CpuCores
        | Memory
        | Disks
        | Networks
        | Gpus
        | Processes
        | ProcessDetails
        | StartupApps
        | Users
        | Services,
}

public enum CoreTier : byte
{
    Standard = 0,
    Efficiency = 1,
    Performance = 2,
    Super = 3,
}

public enum MemoryPressureLevel : byte
{
    Unknown = 0,
    Normal = 1,
    Warn = 2,
    Critical = 3,
}

public enum DiskType : byte
{
    Unknown = 0,
    NvmeSsd = 1,
    Ssd = 2,
    Hdd = 3,
    Removable = 4,
    Network = 5,
    Virtual = 6,
    SataSsd = 7,
    SataHdd = 8,
    UsbRemovable = 9,
    UsbSsd = 10,
    UsbHdd = 11,
    SdCard = 12,
}

public enum NetworkInterfaceType : byte
{
    Unknown = 0,
    Ethernet = 1,
    Wifi = 2,
    Loopback = 3,
    Virtual = 4,
    Cellular = 5,
    Bluetooth = 6,
}

public enum NetworkOperState : byte
{
    Unknown = 0,
    Up = 1,
    Down = 2,
    Dormant = 3,
    LowerLayerDown = 4,
}

public enum ProcessTier : byte
{
    App = 0,
    Background = 1,
    System = 2,
}

public enum ProcessStatus : byte
{
    Unknown = 0,
    Running = 1,
    Sleeping = 2,
    Idle = 3,
    Stopped = 4,
    Zombie = 5,
    Dead = 6,
    Suspended = 7,
}

public enum ProcessActionKind : uint
{
    Terminate = 0,
    Kill = 1,
    TerminateTree = 2,
    Suspend = 3,
    Resume = 4,
    SetPriority = 5,
    SetEfficiencyMode = 6,
    SetAffinity = 7,
}

public enum PriorityLevel : byte
{
    Idle = 0,
    BelowNormal = 1,
    Normal = 2,
    AboveNormal = 3,
    High = 4,
    Realtime = 5,
}

public enum ServiceActionKind : uint
{
    Start = 0,
    Stop = 1,
    Restart = 2,
}

public enum StartupActionKind : uint
{
    Enable = 0,
    Disable = 1,
}

public enum CoreStatusCode : uint
{
    Ok = 0,
    InvalidArg = 1,
    AbiMismatch = 2,
    PermissionDenied = 3,
    NotSupported = 4,
    NotFound = 5,
    OsError = 6,
    InternalPanic = 255,
}
