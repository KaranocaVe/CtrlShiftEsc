using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CtrlShiftEsc.Managed;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Services;
using Microsoft.Data.Sqlite;

namespace CtrlShiftEsc.UI.Tests;

internal sealed class TempTestDirectory : IDisposable
{
    public TempTestDirectory(string prefix)
    {
        DirectoryPath = Path.Combine(
            Path.GetTempPath(),
            $"cse-ui-tests-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(DirectoryPath);
    }

    public string DirectoryPath { get; }

    public string SettingsDirectory => Path.Combine(DirectoryPath, "config");

    public string HistoryDbPath => Path.Combine(DirectoryPath, "data", "app_history.db");

    public SettingsService CreateSettingsService() => new(SettingsDirectory);

    public AppHistoryStore CreateAppHistoryStore() => new(HistoryDbPath);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(DirectoryPath))
            {
                Directory.Delete(DirectoryPath, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup if OS holds a transient handle.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }
}

internal static class FixtureLocator
{
    public static string ResolveSyntheticDesktopPath()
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

        throw new FileNotFoundException(
            "Could not locate tests/fixtures/synthetic-desktop.csesnap from test base directory.");
    }

    public static FixtureCoreClient CreateSyntheticFixtureClient() =>
        FixtureCoreClient.FromFile(ResolveSyntheticDesktopPath());
}

/// <summary>
/// Wraps any <see cref="ICoreClient"/> and records every <see cref="SamplingMask"/> requested.
/// </summary>
internal sealed class RecordingCoreClient(ICoreClient inner) : ICoreClient
{
    private readonly ConcurrentQueue<SamplingMask> _masks = new();
    private int _sampleCount;

    public IReadOnlyList<SamplingMask> RecordedMasks => _masks.ToArray();

    public int SampleCount => Volatile.Read(ref _sampleCount);

    public uint AbiVersion => inner.AbiVersion;

    public PlatformCapabilities GetCapabilities() => inner.GetCapabilities();

    public Task<SystemSnapshot> SampleAsync(
        SamplingMask mask = SamplingMask.All,
        CancellationToken cancellationToken = default)
    {
        _masks.Enqueue(mask);
        Interlocked.Increment(ref _sampleCount);
        return inner.SampleAsync(mask, cancellationToken);
    }

    public Task ExecuteProcessActionAsync(
        uint pid,
        ulong startTimeNs,
        ProcessActionKind action,
        long arg = 0,
        CancellationToken cancellationToken = default) =>
        inner.ExecuteProcessActionAsync(pid, startTimeNs, action, arg, cancellationToken);

    public Task SetProcessPriorityAsync(
        uint pid,
        ulong startTimeNs,
        PriorityLevel level,
        CancellationToken cancellationToken = default) =>
        inner.SetProcessPriorityAsync(pid, startTimeNs, level, cancellationToken);

    public Task SetProcessEfficiencyModeAsync(
        uint pid,
        ulong startTimeNs,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        inner.SetProcessEfficiencyModeAsync(pid, startTimeNs, enabled, cancellationToken);

    public Task SetProcessAffinityAsync(
        uint pid,
        ulong startTimeNs,
        ulong affinityMask,
        CancellationToken cancellationToken = default) =>
        inner.SetProcessAffinityAsync(pid, startTimeNs, affinityMask, cancellationToken);

    public Task ExecuteServiceActionAsync(
        string name,
        ServiceActionKind action,
        string? scope = null,
        CancellationToken cancellationToken = default) =>
        inner.ExecuteServiceActionAsync(name, action, scope, cancellationToken);

    public Task ExecuteStartupActionAsync(
        string id,
        StartupActionKind action,
        CancellationToken cancellationToken = default) =>
        inner.ExecuteStartupActionAsync(id, action, cancellationToken);

    public void Dispose() => inner.Dispose();
}

/// <summary>
/// Deterministic wrapper over <see cref="FixtureCoreClient"/> that replays
/// <c>synthetic-desktop.csesnap</c> with gentle, deterministic sinusoidal telemetry waves
/// across ticks so 60-second charts visibly populate with smooth non-flat curves.
/// </summary>
internal sealed class AnimatedFixtureCoreClient : ICoreClient
{
    private readonly FixtureCoreClient _fixture;
    private int _tick;

    public AnimatedFixtureCoreClient(string fixturePath)
    {
        _fixture = FixtureCoreClient.FromFile(fixturePath);
    }

    public uint AbiVersion => _fixture.AbiVersion;

    public PlatformCapabilities GetCapabilities() => _fixture.GetCapabilities();

    public async Task<SystemSnapshot> SampleAsync(
        SamplingMask mask = SamplingMask.All,
        CancellationToken cancellationToken = default)
    {
        int t = Interlocked.Increment(ref _tick) - 1;
        SystemSnapshot baseSnap = await _fixture.SampleAsync(mask, cancellationToken).ConfigureAwait(false);

        double phase = t * 0.28;
        double waveA = Math.Sin(phase);
        double waveB = Math.Cos(phase * 0.55);
        double spike = (t % 17 == 11) ? 14.0 : (t % 17 == 12 ? 9.0 : 0.0);

        double cpuPct = Math.Clamp(26.0 + (11.5 * waveA) + (5.0 * waveB) + spike, 4.0, 88.0);
        double kernelPct = Math.Clamp((cpuPct * 0.28) + (1.8 * Math.Sin(phase * 1.4)), 1.5, cpuPct * 0.7);
        double userPct = Math.Max(0.0, cpuPct - kernelPct);

        var variedCores = new CpuCoreInfo[baseSnap.Cpu.Cores.Count];
        for (int i = 0; i < baseSnap.Cpu.Cores.Count; i++)
        {
            CpuCoreInfo c = baseSnap.Cpu.Cores[i];
            double baseUsage = c.UsagePct.IsAvailable ? c.UsagePct.Value : 15.0;
            double coreWave = Math.Sin((phase * 1.15) + (i * 0.65)) * 14.0
                + Math.Cos((phase * 0.45) + (i * 1.1)) * 6.0;
            double varied = Math.Clamp(baseUsage + coreWave + (i < 4 ? spike * 0.7 : spike * 0.25), 2.0, 96.0);
            variedCores[i] = c with
            {
                UsagePct = MetricValue<double>.Available(varied),
            };
        }

        double cpuFreqMhz = baseSnap.Cpu.CurrentFrequencyMhz.IsAvailable
            ? Math.Clamp(baseSnap.Cpu.CurrentFrequencyMhz.Value + (320.0 * waveA), 1800.0, 4420.0)
            : 3120.0;

        CpuInfo variedCpu = baseSnap.Cpu with
        {
            TotalUsagePct = MetricValue<double>.Available(cpuPct),
            UserUsagePct = MetricValue<double>.Available(userPct),
            KernelUsagePct = MetricValue<double>.Available(kernelPct),
            CurrentFrequencyMhz = MetricValue<double>.Available(cpuFreqMhz),
            UptimeSecs = baseSnap.Cpu.UptimeSecs + (ulong)t,
            Cores = variedCores,
        };

        // Gentle realistic memory fluctuation around ~57-61% of 32 GiB
        long memDeltaBytes = (long)Math.Round(((waveB * 0.85) + (Math.Sin(phase * 0.2) * 0.45)) * 1024.0 * 1024.0 * 1024.0);
        ulong usedMem = (ulong)Math.Clamp(
            (long)baseSnap.Memory.UsedBytes + memDeltaBytes,
            (long)(baseSnap.Memory.TotalBytes / 4),
            (long)(baseSnap.Memory.TotalBytes * 85 / 100));
        ulong availMem = baseSnap.Memory.TotalBytes > usedMem ? baseSnap.Memory.TotalBytes - usedMem : 0UL;
        MemoryInfo variedMem = baseSnap.Memory with
        {
            UsedBytes = usedMem,
            AvailableBytes = availMem,
        };

        var variedDisks = new DiskInfo[baseSnap.Disks.Count];
        for (int i = 0; i < baseSnap.Disks.Count; i++)
        {
            DiskInfo d = baseSnap.Disks[i];
            double activeBase = d.ActiveTimePct.IsAvailable ? d.ActiveTimePct.Value : 4.0;
            double active = Math.Clamp(activeBase + Math.Abs(Math.Sin(phase + i)) * 22.0 + (t % 9 == 4 ? 18.0 : 0.0), 0.5, 92.0);
            double readBps = (d.ReadBytesPerSec.IsAvailable ? d.ReadBytesPerSec.Value : 0.0) * (0.65 + (0.75 * Math.Abs(waveA)));
            double writeBps = (d.WriteBytesPerSec.IsAvailable ? d.WriteBytesPerSec.Value : 0.0) * (0.55 + (0.85 * Math.Abs(waveB)));
            variedDisks[i] = d with
            {
                ActiveTimePct = MetricValue<double>.Available(active),
                ReadBytesPerSec = MetricValue<double>.Available(readBps),
                WriteBytesPerSec = MetricValue<double>.Available(writeBps),
            };
        }

        var variedNics = new NetworkInfo[baseSnap.Networks.Count];
        for (int i = 0; i < baseSnap.Networks.Count; i++)
        {
            NetworkInfo n = baseSnap.Networks[i];
            if (n.OperState != NetworkOperState.Up || n.InterfaceType == NetworkInterfaceType.Loopback)
            {
                variedNics[i] = n;
                continue;
            }

            double rx = (n.RxBytesPerSec.IsAvailable ? n.RxBytesPerSec.Value : 0.0) * (0.5 + (0.9 * Math.Abs(Math.Sin(phase * 0.9))));
            double tx = (n.TxBytesPerSec.IsAvailable ? n.TxBytesPerSec.Value : 0.0) * (0.45 + (0.85 * Math.Abs(Math.Cos(phase * 1.1))));
            variedNics[i] = n with
            {
                RxBytesPerSec = MetricValue<double>.Available(rx),
                TxBytesPerSec = MetricValue<double>.Available(tx),
            };
        }

        var variedGpus = new GpuInfo[baseSnap.Gpus.Count];
        for (int i = 0; i < baseSnap.Gpus.Count; i++)
        {
            GpuInfo g = baseSnap.Gpus[i];
            double util = Math.Clamp(22.0 + (12.0 * Math.Sin(phase * 0.85 + 0.7)) + (spike * 0.6), 4.0, 82.0);
            double e3d = Math.Clamp(util * 0.78, 1.0, 78.0);
            double eCopy = Math.Clamp(4.0 + (3.5 * Math.Abs(waveB)), 0.5, 25.0);
            double eDecode = Math.Clamp(8.0 + (6.0 * Math.Abs(waveA)), 0.0, 45.0);
            double eEncode = Math.Clamp(2.0 + (4.0 * Math.Max(0.0, waveA)), 0.0, 35.0);
            double eProc = Math.Clamp(1.5 + (3.0 * Math.Abs(waveB)), 0.0, 20.0);
            double eCompute = Math.Clamp(5.0 + (8.0 * Math.Abs(Math.Sin(phase * 0.5))), 0.0, 50.0);
            variedGpus[i] = g with
            {
                UtilizationPct = MetricValue<double>.Available(util),
                Engine3dPct = MetricValue<double>.Available(e3d),
                EngineCopyPct = MetricValue<double>.Available(eCopy),
                EngineVideoDecodePct = MetricValue<double>.Available(eDecode),
                EngineVideoEncodePct = MetricValue<double>.Available(eEncode),
                EngineComputePct = MetricValue<double>.Available(eCompute),
                Engines =
                [
                    new GpuEngineInfo("3D", e3d),
                    new GpuEngineInfo("Copy", eCopy),
                    new GpuEngineInfo("Video Encode", eEncode),
                    new GpuEngineInfo("Video Decode", eDecode),
                    new GpuEngineInfo("Video Processing", eProc),
                    new GpuEngineInfo("Compute", eCompute),
                ],
            };
        }

        return baseSnap with
        {
            Sequence = baseSnap.Sequence + (ulong)t,
            MonotonicNs = baseSnap.MonotonicNs + ((ulong)t * 1_000_000_000UL),
            TimestampUnixNs = baseSnap.TimestampUnixNs + ((ulong)t * 1_000_000_000UL),
            ElapsedMs = 1000,
            IncludeMask = mask,
            Cpu = variedCpu,
            Memory = variedMem,
            Disks = variedDisks,
            Networks = variedNics,
            Gpus = variedGpus,
        };
    }

    public Task ExecuteProcessActionAsync(uint pid, ulong startTimeNs, ProcessActionKind action, long arg = 0, CancellationToken cancellationToken = default) =>
        _fixture.ExecuteProcessActionAsync(pid, startTimeNs, action, arg, cancellationToken);

    public Task SetProcessPriorityAsync(uint pid, ulong startTimeNs, PriorityLevel level, CancellationToken cancellationToken = default) =>
        _fixture.SetProcessPriorityAsync(pid, startTimeNs, level, cancellationToken);

    public Task SetProcessEfficiencyModeAsync(uint pid, ulong startTimeNs, bool enabled, CancellationToken cancellationToken = default) =>
        _fixture.SetProcessEfficiencyModeAsync(pid, startTimeNs, enabled, cancellationToken);

    public Task SetProcessAffinityAsync(uint pid, ulong startTimeNs, ulong affinityMask, CancellationToken cancellationToken = default) =>
        _fixture.SetProcessAffinityAsync(pid, startTimeNs, affinityMask, cancellationToken);

    public Task ExecuteServiceActionAsync(string name, ServiceActionKind action, string? scope = null, CancellationToken cancellationToken = default) =>
        _fixture.ExecuteServiceActionAsync(name, action, scope, cancellationToken);

    public Task ExecuteStartupActionAsync(string id, StartupActionKind action, CancellationToken cancellationToken = default) =>
        _fixture.ExecuteStartupActionAsync(id, action, cancellationToken);

    public void Dispose() => _fixture.Dispose();
}

/// <summary>
/// Deterministic scriptable client returning custom snapshot frames per tick (ideal for Ctrl-freeze tests).
/// </summary>
internal sealed class SteppingSnapshotClient : ICoreClient
{
    private readonly PlatformCapabilities _capabilities;
    private readonly Func<int, SamplingMask, SystemSnapshot> _factory;
    private int _callIndex;

    public SteppingSnapshotClient(
        PlatformCapabilities capabilities,
        Func<int, SamplingMask, SystemSnapshot> factory)
    {
        _capabilities = capabilities;
        _factory = factory;
    }

    public int CallCount => Volatile.Read(ref _callIndex);

    public uint AbiVersion => ArenaReader.CurrentAbiVersion;

    public PlatformCapabilities GetCapabilities() => _capabilities;

    public Task<SystemSnapshot> SampleAsync(
        SamplingMask mask = SamplingMask.All,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int idx = Interlocked.Increment(ref _callIndex) - 1;
        return Task.FromResult(_factory(idx, mask));
    }

    public Task ExecuteProcessActionAsync(uint pid, ulong startTimeNs, ProcessActionKind action, long arg = 0, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task SetProcessPriorityAsync(uint pid, ulong startTimeNs, PriorityLevel level, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task SetProcessEfficiencyModeAsync(uint pid, ulong startTimeNs, bool enabled, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task SetProcessAffinityAsync(uint pid, ulong startTimeNs, ulong affinityMask, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task ExecuteServiceActionAsync(string name, ServiceActionKind action, string? scope = null, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task ExecuteStartupActionAsync(string id, StartupActionKind action, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public void Dispose()
    {
    }
}

internal sealed record FrameSnapshot(
    int Width,
    int Height,
    double MeanLuminance,
    double LuminanceStdDev,
    int DistinctQuantizedColors,
    byte[] RgbaPixels)
{
    public static FrameSnapshot Analyze(WriteableBitmap bitmap)
    {
        using ILockedFramebuffer fb = bitmap.Lock();
        int width = fb.Size.Width;
        int height = fb.Size.Height;
        int stride = fb.RowBytes;
        int totalBytes = stride * height;
        var raw = new byte[totalBytes];
        Marshal.Copy(fb.Address, raw, 0, totalBytes);

        bool isBgra = fb.Format == PixelFormat.Bgra8888;
        var rgba = new byte[width * height * 4];
        var quantizedColors = new HashSet<int>();

        double sumLum = 0.0;
        double sumLumSq = 0.0;
        long pixelCount = (long)width * height;

        for (int y = 0; y < height; y++)
        {
            int srcRow = y * stride;
            int dstRow = y * width * 4;
            for (int x = 0; x < width; x++)
            {
                int s = srcRow + (x * 4);
                int d = dstRow + (x * 4);

                byte r = isBgra ? raw[s + 2] : raw[s];
                byte g = raw[s + 1];
                byte b = isBgra ? raw[s] : raw[s + 2];
                byte a = raw[s + 3];

                rgba[d] = r;
                rgba[d + 1] = g;
                rgba[d + 2] = b;
                rgba[d + 3] = a;

                double lum = (0.2126 * r) + (0.7152 * g) + (0.0722 * b);
                sumLum += lum;
                sumLumSq += lum * lum;

                // Quantize RGB to 4 bits/channel to measure visual richness quickly
                int q = ((r >> 4) << 8) | ((g >> 4) << 4) | (b >> 4);
                quantizedColors.Add(q);
            }
        }

        double mean = pixelCount > 0 ? sumLum / pixelCount : 0.0;
        double variance = pixelCount > 0 ? Math.Max(0.0, (sumLumSq / pixelCount) - (mean * mean)) : 0.0;
        return new FrameSnapshot(width, height, mean, Math.Sqrt(variance), quantizedColors.Count, rgba);
    }

    /// <summary>
    /// Computes the fraction (0.0 .. 1.0) of pixels differing significantly between two same-sized frames.
    /// </summary>
    public double DiffFraction(FrameSnapshot other)
    {
        if (Width != other.Width || Height != other.Height)
        {
            return 1.0;
        }

        int total = Width * Height;
        if (total == 0)
        {
            return 0.0;
        }

        int changed = 0;
        byte[] a = RgbaPixels;
        byte[] b = other.RgbaPixels;
        for (int i = 0; i < a.Length; i += 4)
        {
            int delta = Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]);
            if (delta > 12)
            {
                changed++;
            }
        }

        return (double)changed / total;
    }
}

internal static class DispatcherPump
{
    public static void Flush()
    {
        Dispatcher.UIThread.RunJobs();
        Dispatcher.UIThread.RunJobs();
    }

    public static async Task WaitUntilAsync(Func<bool> predicate, TimeSpan timeout)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!predicate())
        {
            Dispatcher.UIThread.RunJobs();
            if (sw.Elapsed >= timeout)
            {
                break;
            }

            await Task.Delay(15);
            Dispatcher.UIThread.RunJobs();
        }
    }
}

/// <summary>
/// Full action-recording <see cref="ICoreClient"/> test double allowing unit tests to inspect
/// every process, service, and startup control call and inject exact <see cref="CoreException"/>
/// fault scenarios (e.g. partial-group NotFound, PermissionDenied, NotSupported).
/// </summary>
internal sealed class RecordingActionCoreClient : ICoreClient
{
    public sealed record ProcessCall(uint Pid, ulong StartTimeNs, ProcessActionKind Action, long Arg);
    public sealed record ServiceCall(string Name, ServiceActionKind Action, string? Scope);
    public sealed record StartupCall(string Id, StartupActionKind Action);

    private readonly PlatformCapabilities _capabilities;
    private readonly Func<SamplingMask, SystemSnapshot> _snapshotFactory;

    public RecordingActionCoreClient(PlatformCapabilities capabilities, SystemSnapshot staticSnapshot)
        : this(capabilities, _ => staticSnapshot)
    {
    }

    public RecordingActionCoreClient(PlatformCapabilities capabilities, Func<SamplingMask, SystemSnapshot> snapshotFactory)
    {
        _capabilities = capabilities;
        _snapshotFactory = snapshotFactory;
    }

    public List<ProcessCall> ProcessCalls { get; } = [];
    public List<ServiceCall> ServiceCalls { get; } = [];
    public List<StartupCall> StartupCalls { get; } = [];

    public Func<ProcessCall, Exception?>? ProcessFault { get; set; }
    public Func<ServiceCall, Exception?>? ServiceFault { get; set; }
    public Func<StartupCall, Exception?>? StartupFault { get; set; }

    public uint AbiVersion => ArenaReader.CurrentAbiVersion;

    public PlatformCapabilities GetCapabilities() => _capabilities;

    public Task<SystemSnapshot> SampleAsync(SamplingMask mask = SamplingMask.All, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_snapshotFactory(mask));
    }

    public Task ExecuteProcessActionAsync(uint pid, ulong startTimeNs, ProcessActionKind action, long arg = 0, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var call = new ProcessCall(pid, startTimeNs, action, arg);
        ProcessCalls.Add(call);
        if (ProcessFault?.Invoke(call) is { } ex)
        {
            return Task.FromException(ex);
        }

        return Task.CompletedTask;
    }

    public Task SetProcessPriorityAsync(uint pid, ulong startTimeNs, PriorityLevel level, CancellationToken cancellationToken = default) =>
        ExecuteProcessActionAsync(pid, startTimeNs, ProcessActionKind.SetPriority, (long)level, cancellationToken);

    public Task SetProcessEfficiencyModeAsync(uint pid, ulong startTimeNs, bool enabled, CancellationToken cancellationToken = default) =>
        ExecuteProcessActionAsync(pid, startTimeNs, ProcessActionKind.SetEfficiencyMode, enabled ? 1L : 0L, cancellationToken);

    public Task SetProcessAffinityAsync(uint pid, ulong startTimeNs, ulong affinityMask, CancellationToken cancellationToken = default) =>
        ExecuteProcessActionAsync(pid, startTimeNs, ProcessActionKind.SetAffinity, unchecked((long)affinityMask), cancellationToken);

    public Task ExecuteServiceActionAsync(string name, ServiceActionKind action, string? scope = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var call = new ServiceCall(name, action, scope);
        ServiceCalls.Add(call);
        if (ServiceFault?.Invoke(call) is { } ex)
        {
            return Task.FromException(ex);
        }

        return Task.CompletedTask;
    }

    public Task ExecuteStartupActionAsync(string id, StartupActionKind action, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var call = new StartupCall(id, action);
        StartupCalls.Add(call);
        if (StartupFault?.Invoke(call) is { } ex)
        {
            return Task.FromException(ex);
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
    }
}

/// <summary>
/// Configurable <see cref="UI.ViewModels.IUiInteractionHost"/> test double recording dialogs,
/// clipboard writes, navigation, and settings notifications cleanly without launching a window.
/// </summary>
internal sealed class MockUiInteractionHost(
    ICoreClient coreClient,
    SettingsService settings,
    AppHistoryStore appHistory,
    PlatformCapabilities capabilities) : UI.ViewModels.IUiInteractionHost
{
    public ICoreClient CoreClient { get; } = coreClient;
    public SettingsService Settings { get; } = settings;
    public AppHistoryStore AppHistory { get; } = appHistory;
    public PlatformCapabilities Capabilities { get; } = capabilities;
    public bool IsDarkTheme { get; set; } = true;
    public bool IsProcessNetworkTelemetryAvailable { get; set; } = capabilities.ProcessNetwork;
    public AppThemeOption? ActiveThemeOverride { get; set; }
    public string? ActiveLanguageOverride { get; set; }

    public List<(string Title, string Message, bool IsError)> Messages { get; } = [];
    public List<UI.ViewModels.ConfirmDialogRequest> ConfirmRequests { get; } = [];
    public List<string> ClipboardWrites { get; } = [];
    public List<UI.ViewModels.NavPage> NavigatedPages { get; } = [];
    public List<uint> NavigatedDetailPids { get; } = [];
    public List<uint> NavigatedServicePids { get; } = [];
    public List<ProcessInfo> OpenedPropertiesProcesses { get; } = [];
    public int ImmediateRefreshCount { get; private set; }
    public int SettingsAppliedCount { get; private set; }
    public int RestoreDefaultsCount { get; private set; }
    public int AppHistoryClearedCount { get; private set; }
    public int MinimizeOnUseCount { get; private set; }
    public int ExportDiagnosticsCount { get; private set; }
    public int RunNewTaskDialogCount { get; private set; }

    public Func<UI.ViewModels.ConfirmDialogRequest, UI.ViewModels.ConfirmDialogResult> ConfirmResponder { get; set; } =
        static _ => new UI.ViewModels.ConfirmDialogResult(true, false);
    public Func<ProcessInfo, uint, ulong?> AffinityResponder { get; set; } = static (_, _) => 0x3UL;
    public Func<IReadOnlyList<UI.ViewModels.SelectColumnEntry>, Dictionary<string, bool>?> SelectColumnsResponder { get; set; } =
        static _ => null;

    public Task ShowMessageDialogAsync(string title, string message, bool isError = true)
    {
        Messages.Add((title, message, isError));
        return Task.CompletedTask;
    }

    public Task RequestImmediateRefreshAsync()
    {
        ImmediateRefreshCount++;
        return Task.CompletedTask;
    }

    public void NavigateToPage(UI.ViewModels.NavPage page) => NavigatedPages.Add(page);
    public void NavigateToDetails(uint pid) => NavigatedDetailPids.Add(pid);
    public void NavigateToServicesForPid(uint pid) => NavigatedServicePids.Add(pid);
    public void OpenRunNewTaskDialog() => RunNewTaskDialogCount++;
    public void OpenProcessPropertiesDialog(ProcessInfo process) => OpenedPropertiesProcesses.Add(process);

    public Task<UI.ViewModels.ConfirmDialogResult> ShowConfirmDialogAsync(UI.ViewModels.ConfirmDialogRequest request)
    {
        ConfirmRequests.Add(request);
        return Task.FromResult(ConfirmResponder(request));
    }

    public Task<ulong?> ShowAffinityDialogAsync(ProcessInfo process, uint logicalCores) =>
        Task.FromResult(AffinityResponder(process, logicalCores));

    public Task<Dictionary<string, bool>?> ShowSelectColumnsDialogAsync(IReadOnlyList<UI.ViewModels.SelectColumnEntry> columns) =>
        Task.FromResult(SelectColumnsResponder(columns));

    public Task CopyToClipboardAsync(string text)
    {
        ClipboardWrites.Add(text);
        return Task.CompletedTask;
    }

    public void NotifySettingsApplied() => SettingsAppliedCount++;
    public void ClearThemeOverride() => ActiveThemeOverride = null;
    public void ClearLanguageOverride() => ActiveLanguageOverride = null;
    public void NotifyRestoreDefaults() => RestoreDefaultsCount++;
    public void NotifyAppHistoryCleared() => AppHistoryClearedCount++;
    public void NotifyMinimizeOnUse() => MinimizeOnUseCount++;
    public Task ExportDiagnosticsAsync()
    {
        ExportDiagnosticsCount++;
        return Task.CompletedTask;
    }
}
