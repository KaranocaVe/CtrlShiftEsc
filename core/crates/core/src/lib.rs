pub mod actions;
pub mod engine;
pub mod history;
pub mod model;

pub use actions::{
    CoreError, PriorityLevel, ProcessAction, ProcessIdentity, ServiceAction, StartupAction,
};
pub use engine::{
    CoreEngine, DEFAULT_SLEEP_JUMP_THRESHOLD_NS, DeltaGuard, DeltaStep, PlatformProvider,
    ProcessGroup, ProcessTreeNode, SampleContext, build_process_tree, group_processes_by_tier,
    safe_counter_delta, safe_counter_rate,
};
pub use history::{DEFAULT_HISTORY_CAPACITY, HistoryRing};
pub use model::{
    ArchId, CoreTier, CpuCoreSnapshot, CpuSnapshot, DiskSnapshot, DiskType, GpuEngineSnapshot,
    GpuSnapshot, HostInfo, MemoryPressureLevel, MemorySnapshot, MetricAvailability, MetricValue,
    NetworkInterfaceType, NetworkOperState, NetworkSnapshot, PlatformCapabilities, PlatformId,
    PrivilegeLevel, ProcessSnapshot, ProcessStatus, ProcessTier, SNAPSHOT_SCHEMA_VERSION,
    SamplingMask, ServiceInfo, ServicesBackendKind, StartupAppInfo, SystemSnapshot,
    UserSessionInfo, normalize_cpu_pct,
};
