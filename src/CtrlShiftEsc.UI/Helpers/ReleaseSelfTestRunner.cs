using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CtrlShiftEsc.Managed;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Localization;
using CtrlShiftEsc.UI.Services;
using CtrlShiftEsc.UI.ViewModels;
using CtrlShiftEsc.UI.Views;
using CtrlShiftEsc.UI.Views.Controls;
using CtrlShiftEsc.UI.Views.Dialogs;
using SkiaSharp;

namespace CtrlShiftEsc.UI.Helpers;

public sealed record SelfTestScreenshotMetric(
    string Page,
    string FileName,
    int Width,
    int Height,
    double MeanLuminance,
    double LuminanceStdDev,
    int DistinctColors,
    bool Valid);

public sealed record SelfTestReport(
    bool Passed,
    string Version,
    string AbiVersion,
    string Platform,
    string Arch,
    string OsDescription,
    string DotnetRuntime,
    double ColdStartToFirstSnapshotMs,
    double ColdStartToFirstFrameMs,
    double SampleP50Ms,
    double SampleMaxMs,
    double WorkingSetMb,
    double PrivateMemoryMb,
    double GcHeapMb,
    int ProcessCount,
    uint LogicalCores,
    double TotalMemoryGb,
    int DiskCount,
    int NetworkCount,
    int GpuCount,
    int ServiceCount,
    int ProcessesTableRows,
    int DetailsTableRows,
    int PerformanceTiles,
    List<SelfTestScreenshotMetric> Screenshots,
    List<string> Errors,
    DateTimeOffset CompletedAtUtc);

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SelfTestReport))]
[JsonSerializable(typeof(SelfTestScreenshotMetric))]
internal sealed partial class SelfTestJsonContext : JsonSerializerContext;

/// <summary>
/// Built-in end-to-end release artifact verifier invoked via <c>--self-test &lt;dir&gt;</c>.
/// Runs inside the actual shipped binary on native OS runners to validate cold start, FFI telemetry,
/// all 8 pages + Light/CJK theme switching, SQLite App History, memory/latency budgets, and pixel integrity.
/// </summary>
public static class ReleaseSelfTestRunner
{
    private const int ThumbW = 64;
    private const int ThumbH = 40;

    private static double ReadBudget(string envName, double defaultValue)
    {
        string? raw = Environment.GetEnvironmentVariable(envName);
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) && parsed > 0
            ? parsed
            : defaultValue;
    }

    public static void Start(
        IClassicDesktopStyleApplicationLifetime desktop,
        MainWindow window,
        MainWindowViewModel vm,
        ICoreClient client,
        string outputDir,
        Stopwatch startupStopwatch)
    {
        var errors = new List<string>();
        var errGate = new Lock();

        void RecordError(string message)
        {
            lock (errGate)
            {
                errors.Add(message);
            }
        }

        UnhandledExceptionEventHandler onUnhandled = (_, args) =>
        {
            RecordError($"Unhandled exception: {args.ExceptionObject}");
        };
        EventHandler<UnobservedTaskExceptionEventArgs> onUnobserved = (_, args) =>
        {
            RecordError($"Unobserved task exception: {args.Exception}");
            args.SetObserved();
        };

        AppDomain.CurrentDomain.UnhandledException += onUnhandled;
        TaskScheduler.UnobservedTaskException += onUnobserved;

        var firstSnapTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (vm.HasAppliedFirstSnapshot)
        {
            firstSnapTcs.TrySetResult(true);
        }
        else
        {
            vm.FirstSnapshotApplied += (_, _) => firstSnapTcs.TrySetResult(true);
        }

        _ = Task.Run(async () =>
        {
            var screenshots = new List<SelfTestScreenshotMetric>();
            var thumbs = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            double coldStartSnapMs = 0;
            double coldStartFrameMs = 0;
            double sampleP50Ms = 0;
            double sampleMaxMs = 0;
            SystemSnapshot? latestSnap = null;
            int processesRows = 0;
            int detailsRows = 0;
            int perfTiles = 0;

            try
            {
                Directory.CreateDirectory(outputDir);

                Task firstCompleted = await Task.WhenAny(firstSnapTcs.Task, Task.Delay(15_000)).ConfigureAwait(false);
                coldStartSnapMs = startupStopwatch.Elapsed.TotalMilliseconds;
                if (firstCompleted != firstSnapTcs.Task)
                {
                    RecordError("Timed out after 15s waiting for first live telemetry snapshot.");
                }

                // Measure true cold-start-to-first-frame immediately after first snapshot layout/render,
                // BEFORE synthetic settle delays or PNG encoding.
                await Dispatcher.UIThread.InvokeAsync(
                    () => window.UpdateLayout(),
                    DispatcherPriority.Render);
                coldStartFrameMs = startupStopwatch.Elapsed.TotalMilliseconds;

                // Let initial 200ms delta baseline settle before capturing screenshots
                await Task.Delay(350).ConfigureAwait(false);

                // 1. Processes page (invoked through real NavRailView AutomationPeer)
                long ticksBeforeLiveRun = vm.CompletedPollingTicks;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    InvokeNavRailPage(window, vm, NavPage.Processes, RecordError);
                    processesRows = vm.ProcessesVm.Rows.Count;
                });
                await Task.Delay(200).ConfigureAwait(false);
                await CapturePageAsync("Processes", "01-processes.png", isDark: true).ConfigureAwait(false);

                if (processesRows == 0)
                {
                    RecordError("Processes table rendered 0 rows.");
                }

                // Benchmark 5 full FFI samples directly against the shipped native core library
                var sampleLatencies = new List<double>(5);
                for (int i = 0; i < 5; i++)
                {
                    var sw = Stopwatch.StartNew();
                    latestSnap = await client.SampleAsync(SamplingMask.All).ConfigureAwait(false);
                    sw.Stop();
                    sampleLatencies.Add(sw.Elapsed.TotalMilliseconds);
                }

                sampleLatencies.Sort();
                sampleP50Ms = sampleLatencies[sampleLatencies.Count / 2];
                sampleMaxMs = sampleLatencies[^1];

                if (latestSnap is null)
                {
                    RecordError("Native core returned null snapshot.");
                }
                else
                {
                    if (latestSnap.Processes.Count == 0)
                    {
                        RecordError("Live snapshot reported 0 processes.");
                    }

                    if (latestSnap.Cpu.LogicalCores == 0)
                    {
                        RecordError("Live snapshot reported 0 logical CPU cores.");
                    }

                    if (latestSnap.Memory.TotalBytes == 0)
                    {
                        RecordError("Live snapshot reported 0 total memory bytes.");
                    }
                }

                // Exercise live Processes real column-header button clicks, expand/collapse, GlobalSearchBox two-way binding, and freeze/suspend guards
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    InvokeColumnHeaderSort(window, vm, "Memory", RecordError);
                    InvokeColumnHeaderSort(window, vm, "Name", RecordError);
                    vm.ProcessesVm.ExpandAllCommand.Execute(null);
                    vm.ProcessesVm.CollapseAllCommand.Execute(null);
                    vm.ProcessesVm.GroupByType = false;
                    vm.ProcessesVm.GroupByType = true;
                    if (vm.ProcessesVm.Rows.Count == 0)
                    {
                        RecordError("Processes table became empty after sort/expand/collapse/group cycle.");
                    }

                    vm.SetCtrlFreeze(true);
                    if (!vm.IsCtrlFreezeActive)
                    {
                        RecordError("SetCtrlFreeze(true) on Processes page did not activate Ctrl freeze.");
                    }

                    vm.SetCtrlFreeze(false);
                    if (vm.IsCtrlFreezeActive)
                    {
                        RecordError("SetCtrlFreeze(false) did not release Ctrl freeze.");
                    }

                    vm.SetWindowSuspended(true);
                    if (!vm.IsWindowSuspended)
                    {
                        RecordError("SetWindowSuspended(true) did not enter suspended state.");
                    }

                    vm.SetWindowSuspended(false);
                    if (vm.IsWindowSuspended)
                    {
                        RecordError("SetWindowSuspended(false) did not exit suspended state.");
                    }

                    TextBox? searchBox = window.FindControl<TextBox>("GlobalSearchBox");
                    if (searchBox is null)
                    {
                        RecordError("GlobalSearchBox control was not found in MainWindow visual tree.");
                        vm.SearchQuery = "__ctrlshiftesc_selftest_no_match__";
                    }
                    else
                    {
                        searchBox.Text = "__ctrlshiftesc_selftest_no_match__";
                    }
                });
                var searchFilterWait = Stopwatch.StartNew();
                int filteredRows = -1;
                while (searchFilterWait.ElapsedMilliseconds < 2_500)
                {
                    filteredRows = await Dispatcher.UIThread.InvokeAsync(() => vm.ProcessesVm.Rows.Count);
                    if (filteredRows == 0)
                    {
                        break;
                    }

                    await Task.Delay(50).ConfigureAwait(false);
                }

                if (filteredRows != 0)
                {
                    RecordError($"Search filter for impossible query left {filteredRows} rows (expected 0).");
                }

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    TextBox? searchBox = window.FindControl<TextBox>("GlobalSearchBox");
                    if (searchBox is not null)
                    {
                        searchBox.Text = string.Empty;
                    }
                    else
                    {
                        vm.SearchQuery = string.Empty;
                    }
                });
                var searchRestoreWait = Stopwatch.StartNew();
                int restoredRows = 0;
                while (searchRestoreWait.ElapsedMilliseconds < 2_500)
                {
                    restoredRows = await Dispatcher.UIThread.InvokeAsync(() => vm.ProcessesVm.Rows.Count);
                    if (restoredRows > 0)
                    {
                        break;
                    }

                    await Task.Delay(50).ConfigureAwait(false);
                }

                if (restoredRows == 0)
                {
                    RecordError("Clearing search query failed to restore Processes table rows.");
                }

                // 2. Performance page (via real NavRailView button invoke; let live chart ticks populate curves & verify all detail sub-views)
                await Dispatcher.UIThread.InvokeAsync(() => InvokeNavRailPage(window, vm, NavPage.Performance, RecordError));
                await Task.Delay(2000).ConfigureAwait(false);

                // Verify live background polling actually progressed (guards against silent loop stall/freeze)
                var liveTickWait = Stopwatch.StartNew();
                while (vm.CompletedPollingTicks <= ticksBeforeLiveRun && liveTickWait.ElapsedMilliseconds < 3_000)
                {
                    await Task.Delay(100).ConfigureAwait(false);
                }

                if (vm.CompletedPollingTicks <= ticksBeforeLiveRun)
                {
                    RecordError($"Live polling loop stalled (CompletedPollingTicks stayed at {vm.CompletedPollingTicks}).");
                }

                // Verify Paused -> High resume wakes the live polling loop immediately
                long ticksAtPause = 0;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    vm.Settings.Current.UpdateSpeed = UpdateSpeedOption.Paused;
                    vm.NotifySettingsApplied();
                    if (!vm.IsExplicitlyPaused)
                    {
                        RecordError("Switching UpdateSpeed to Paused did not set IsExplicitlyPaused.");
                    }

                    ticksAtPause = vm.CompletedPollingTicks;
                    vm.Settings.Current.UpdateSpeed = UpdateSpeedOption.High;
                    vm.NotifySettingsApplied();
                });

                var resumeWait = Stopwatch.StartNew();
                while (vm.CompletedPollingTicks <= ticksAtPause && resumeWait.ElapsedMilliseconds < 3_500)
                {
                    await Task.Delay(100).ConfigureAwait(false);
                }

                if (vm.CompletedPollingTicks <= ticksAtPause)
                {
                    RecordError($"Polling loop failed to resume after Paused -> High transition (ticks={vm.CompletedPollingTicks}).");
                }

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    vm.Settings.Current.UpdateSpeed = UpdateSpeedOption.Normal;
                    vm.NotifySettingsApplied();
                });
                await Dispatcher.UIThread.InvokeAsync(() => perfTiles = vm.PerformanceVm.Tiles.Count);
                if (perfTiles < 2)
                {
                    RecordError($"Performance sidebar rendered only {perfTiles} tiles (expected >= 2).");
                }

                // Cycle through CPU Logical Processors + each available Performance subsystem view
                // (Memory, Disk, Network, GPU) to verify every compiled DetailView XAML & Skia chart
                // renders cleanly under NativeAOT, then return to CPU for the canonical screenshot.
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    vm.PerformanceVm.ShowLogicalProcessors = true;
                    window.UpdateLayout();
                    vm.PerformanceVm.ShowLogicalProcessors = false;
                    window.UpdateLayout();

                    var tiles = vm.PerformanceVm.Tiles;
                    for (int i = 1; i < tiles.Count; i++)
                    {
                        vm.PerformanceVm.SelectedTile = tiles[i];
                        window.UpdateLayout();
                    }

                    if (tiles.Count > 0)
                    {
                        vm.PerformanceVm.SelectedTile = tiles[0];
                        window.UpdateLayout();
                    }
                });
                await Task.Delay(150).ConfigureAwait(false);

                await CapturePageAsync("Performance", "02-performance.png", isDark: true).ConfigureAwait(false);

                // 3. App History page + SQLite native write/flush/reload/clear verification (isolated temp DB)
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    vm.AppHistory.AccumulateSample(
                        "ctrlshiftesc.selftest",
                        "CtrlShiftEsc SelfTest",
                        "CtrlShiftEsc Contributors",
                        isGuiApp: true,
                        deltaCpuSeconds: 1.25,
                        deltaNetworkBytes: 4096,
                        deltaDiskBytes: 8192);
                    vm.AppHistory.Flush();
                    InvokeNavRailPage(window, vm, NavPage.AppHistory, RecordError);
                    vm.AppHistoryVm.Refresh();
                });
                await Task.Delay(250).ConfigureAwait(false);
                bool hasSyntheticBeforeClear = await Dispatcher.UIThread.InvokeAsync(
                    () => vm.AppHistoryVm.Rows.Any(static r => string.Equals(r.Name, "CtrlShiftEsc SelfTest", StringComparison.Ordinal)));
                if (!hasSyntheticBeforeClear)
                {
                    RecordError("AppHistory SQLite write/read verification did not display synthetic row 'CtrlShiftEsc SelfTest'.");
                }

                await CapturePageAsync("AppHistory", "03-apphistory.png", isDark: true).ConfigureAwait(false);

                await Dispatcher.UIThread.InvokeAsync(() => vm.ClearAppHistoryAsync());
                bool syntheticRemainsInUi = await Dispatcher.UIThread.InvokeAsync(
                    () => vm.AppHistoryVm.Rows.Any(static r => string.Equals(r.Name, "CtrlShiftEsc SelfTest", StringComparison.Ordinal)));
                bool syntheticRemainsInDb = vm.AppHistory.GetSnapshot(includeAllProcesses: true)
                    .Any(static r => string.Equals(r.AppKey, "ctrlshiftesc.selftest", StringComparison.OrdinalIgnoreCase));
                if (syntheticRemainsInUi || syntheticRemainsInDb)
                {
                    RecordError($"AppHistory ClearAppHistoryAsync failed to delete synthetic record (inUi={syntheticRemainsInUi}, inDb={syntheticRemainsInDb}).");
                }

                // 4. Startup apps page
                await Dispatcher.UIThread.InvokeAsync(() => InvokeNavRailPage(window, vm, NavPage.StartupApps, RecordError));
                await Task.Delay(220).ConfigureAwait(false);
                await CapturePageAsync("StartupApps", "04-startup.png", isDark: true).ConfigureAwait(false);

                // 5. Users page
                await Dispatcher.UIThread.InvokeAsync(() => InvokeNavRailPage(window, vm, NavPage.Users, RecordError));
                await Task.Delay(220).ConfigureAwait(false);
                await CapturePageAsync("Users", "05-users.png", isDark: true).ConfigureAwait(false);

                // 6. Details page
                await Dispatcher.UIThread.InvokeAsync(() => InvokeNavRailPage(window, vm, NavPage.Details, RecordError));
                await vm.RequestImmediateRefreshAsync().ConfigureAwait(false);
                await Task.Delay(280).ConfigureAwait(false);
                await Dispatcher.UIThread.InvokeAsync(() => detailsRows = vm.DetailsVm.Rows.Count);
                if (detailsRows == 0)
                {
                    RecordError("Details table rendered 0 rows.");
                }

                await CapturePageAsync("Details", "06-details.png", isDark: true).ConfigureAwait(false);

                // 7. Services page
                await Dispatcher.UIThread.InvokeAsync(() => InvokeNavRailPage(window, vm, NavPage.Services, RecordError));
                await Task.Delay(220).ConfigureAwait(false);
                await CapturePageAsync("Services", "07-services.png", isDark: true).ConfigureAwait(false);

                // 8. Settings page (Dark / en)
                await Dispatcher.UIThread.InvokeAsync(() => InvokeNavRailPage(window, vm, NavPage.Settings, RecordError));
                await Task.Delay(250).ConfigureAwait(false);
                await CapturePageAsync("Settings", "08-settings.png", isDark: true).ConfigureAwait(false);

                // 9. NativeAOT JSON source-gen (SettingsService + DiagnosticsJsonContext) & live Show/Close of all 6 XAML dialogs
                try
                {
                    UpdateSpeedOption prevSpeed = vm.Settings.Current.UpdateSpeed;
                    vm.Settings.Current.UpdateSpeed = UpdateSpeedOption.Low;
                    vm.Settings.Save();
                    vm.Settings.Flush();
                    var reloaded = new SettingsService(Path.GetDirectoryName(vm.Settings.SettingsPath));
                    if (reloaded.Current.UpdateSpeed != UpdateSpeedOption.Low)
                    {
                        RecordError($"SettingsService source-gen JSON mutation round-trip mismatch (got {reloaded.Current.UpdateSpeed}, expected Low).");
                    }

                    vm.Settings.Current.UpdateSpeed = prevSpeed;
                    vm.Settings.Save();
                    vm.Settings.Flush();

                    string diagJson = await Dispatcher.UIThread.InvokeAsync(() => vm.BuildDiagnosticsJson());
                    using JsonDocument diagDoc = JsonDocument.Parse(diagJson);
                    if (!diagDoc.RootElement.TryGetProperty("version", out _))
                    {
                        RecordError("DiagnosticsJsonContext serialized JSON missing 'version' property.");
                    }
                }
                catch (Exception ex)
                {
                    RecordError($"SettingsService/Diagnostics JSON round-trip failed under NativeAOT: {ex.Message}");
                }

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    static void SmokeShowClose(Window dlg, Window owner)
                    {
                        try
                        {
                            dlg.Show(owner);
                            dlg.UpdateLayout();
                        }
                        finally
                        {
                            dlg.Close();
                        }
                    }

                    try
                    {
                        SmokeShowClose(new AboutDialog(), window);
                        SmokeShowClose(new RunNewTaskDialog(), window);
                        SmokeShowClose(new ConfirmActionDialog(new ConfirmDialogRequest(
                            "Self-test",
                            "Verify NativeAOT dialog template compilation.",
                            "OK")), window);
                        SmokeShowClose(new SelectColumnsDialog(
                        [
                            new SelectColumnEntry("Name", "Name", IsChecked: true, IsMandatory: true),
                            new SelectColumnEntry("Threads", "Threads", IsChecked: false, IsMandatory: false),
                        ]), window);

                        if (latestSnap is { Processes.Count: > 0 } snapForDlg)
                        {
                            ProcessInfo sampleProc = snapForDlg.Processes[0];
                            SmokeShowClose(new AffinityDialog(sampleProc, snapForDlg.Cpu.LogicalCores), window);
                            SmokeShowClose(new ProcessPropertiesDialog(sampleProc, snapForDlg.Host.Platform), window);
                        }
                    }
                    catch (Exception ex)
                    {
                        RecordError($"XAML dialog Show/Close failed under NativeAOT: {ex.Message}");
                    }
                });

                // 10. Multi-region font pack & comma-decimal locale verification (de-DE, ko-KR, zh-TW, ja-JP + Light zh-CN)
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    foreach (string locCode in new[]
                    {
                        LocalizationService.GermanLanguageCode,
                        LocalizationService.KoreanLanguageCode,
                        LocalizationService.TraditionalChineseLanguageCode,
                        LocalizationService.JapaneseLanguageCode,
                    })
                    {
                        LocalizationService.Instance.SetLanguage(locCode);
                        _ = MetricFormatter.FormatPercent(42.5, decimals: 1);
                        window.UpdateLayout();
                    }
                });
                await Task.Delay(150).ConfigureAwait(false);

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (Application.Current is App app)
                    {
                        app.ApplyTheme(AppThemeOption.Light);
                    }

                    LocalizationService.Instance.SetLanguage(LocalizationService.SimplifiedChineseLanguageCode);
                });
                await Task.Delay(350).ConfigureAwait(false);
                await CapturePageAsync("SettingsLightZh", "09-settings-light-zh.png", isDark: false).ConfigureAwait(false);

                await Dispatcher.UIThread.InvokeAsync(() => vm.NavigateToPage(NavPage.Performance));
                await Task.Delay(300).ConfigureAwait(false);
                await CapturePageAsync("PerformanceLightZh", "10-performance-light-zh.png", isDark: false).ConfigureAwait(false);

                // Cross-page visual distinctness check across all 8 pages + theme/locale switches (guards against stuck routing)
                VerifyPairwiseDiff(thumbs, "Processes", "Performance", RecordError);
                VerifyPairwiseDiff(thumbs, "Processes", "AppHistory", RecordError);
                VerifyPairwiseDiff(thumbs, "Processes", "StartupApps", RecordError);
                VerifyPairwiseDiff(thumbs, "Processes", "Users", RecordError);
                VerifyPairwiseDiff(thumbs, "Processes", "Services", RecordError);
                VerifyPairwiseDiff(thumbs, "Processes", "Settings", RecordError);
                VerifyPairwiseDiff(thumbs, "Performance", "Details", RecordError);
                VerifyPairwiseDiff(thumbs, "Details", "Services", RecordError);
                VerifyPairwiseDiff(thumbs, "Settings", "SettingsLightZh", RecordError);
                VerifyPairwiseDiff(thumbs, "Performance", "PerformanceLightZh", RecordError);
            }
            catch (Exception ex)
            {
                RecordError($"Self-test runner threw exception: {ex}");
            }
            finally
            {
                AppDomain.CurrentDomain.UnhandledException -= onUnhandled;
                TaskScheduler.UnobservedTaskException -= onUnobserved;

                // Exercise the real render-thread GPU resource reclaimer across all 6 platforms
                // before sampling steady-state memory.
                try
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        window.RequestGpuPurge(Controls.GpuPurgeMode.FullUnlocked);
                    });
                    await Task.Delay(150).ConfigureAwait(false);
                }
                catch
                {
                    // Best-effort GPU purge during teardown
                }

                // Collect steady-state memory after releasing temporary screenshot buffers
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                double workingSetMb = 0;
                double privateMemMb = 0;
                try
                {
                    using Process proc = Process.GetCurrentProcess();
                    proc.Refresh();
                    workingSetMb = Math.Round(proc.WorkingSet64 / (1024.0 * 1024.0), 1);
                    long priv = proc.PrivateMemorySize64 > 0 ? proc.PrivateMemorySize64 : proc.PagedMemorySize64;
                    privateMemMb = Math.Round(priv / (1024.0 * 1024.0), 1);
                }
                catch
                {
                    // Best-effort memory snapshot
                }

                double gcHeapMb = Math.Round(GC.GetTotalMemory(forceFullCollection: false) / (1024.0 * 1024.0), 1);

                // Enforce generous CI-VM-safe regression budgets to block catastrophic leaks or stalls
                double maxStartMs = ReadBudget("CSE_SELFTEST_MAX_START_MS", 12_000);
                double maxP50Ms = ReadBudget("CSE_SELFTEST_MAX_P50_MS", 350);
                double maxWsMb = ReadBudget("CSE_SELFTEST_MAX_WS_MB", 600);
                double maxGcMb = ReadBudget("CSE_SELFTEST_MAX_GC_MB", 300);

                if (coldStartFrameMs > maxStartMs)
                {
                    RecordError($"Cold start to first frame regressed: {coldStartFrameMs:F0} ms > budget {maxStartMs:F0} ms.");
                }

                if (sampleP50Ms > maxP50Ms)
                {
                    RecordError($"FFI Sample p50 latency regressed: {sampleP50Ms:F1} ms > budget {maxP50Ms:F1} ms.");
                }

                if (workingSetMb > maxWsMb)
                {
                    RecordError($"Working Set memory regressed: {workingSetMb:F1} MB > budget {maxWsMb:F1} MB.");
                }

                if (gcHeapMb > maxGcMb)
                {
                    RecordError($"Managed GC Heap regressed: {gcHeapMb:F1} MB > budget {maxGcMb:F1} MB.");
                }

                List<string> finalErrors;
                lock (errGate)
                {
                    finalErrors = [.. errors];
                }

                bool passed = finalErrors.Count == 0 &&
                              screenshots.Count >= 10 &&
                              screenshots.TrueForAll(static s => s.Valid);

                uint abi = client.AbiVersion;

                var report = new SelfTestReport(
                    Passed: passed,
                    Version: AboutDialog.ResolveDisplayVersion(),
                    AbiVersion: $"{abi >> 16}.{abi & 0xFFFF}",
                    Platform: latestSnap?.Host.Platform.ToString() ?? RuntimeInformation.OSDescription,
                    Arch: RuntimeInformation.ProcessArchitecture.ToString(),
                    OsDescription: RuntimeInformation.OSDescription,
                    DotnetRuntime: Environment.Version.ToString(),
                    ColdStartToFirstSnapshotMs: Math.Round(coldStartSnapMs, 1),
                    ColdStartToFirstFrameMs: Math.Round(coldStartFrameMs, 1),
                    SampleP50Ms: Math.Round(sampleP50Ms, 2),
                    SampleMaxMs: Math.Round(sampleMaxMs, 2),
                    WorkingSetMb: workingSetMb,
                    PrivateMemoryMb: privateMemMb,
                    GcHeapMb: gcHeapMb,
                    ProcessCount: latestSnap?.Processes.Count ?? 0,
                    LogicalCores: latestSnap?.Cpu.LogicalCores ?? 0,
                    TotalMemoryGb: latestSnap is not null
                        ? Math.Round(latestSnap.Memory.TotalBytes / (1024.0 * 1024.0 * 1024.0), 1)
                        : 0,
                    DiskCount: latestSnap?.Disks.Count ?? 0,
                    NetworkCount: latestSnap?.Networks.Count ?? 0,
                    GpuCount: latestSnap?.Gpus.Count ?? 0,
                    ServiceCount: latestSnap?.Services.Count ?? 0,
                    ProcessesTableRows: processesRows,
                    DetailsTableRows: detailsRows,
                    PerformanceTiles: perfTiles,
                    Screenshots: screenshots,
                    Errors: finalErrors,
                    CompletedAtUtc: DateTimeOffset.UtcNow);

                try
                {
                    Directory.CreateDirectory(outputDir);
                    string json = JsonSerializer.Serialize(report, SelfTestJsonContext.Default.SelfTestReport);
                    await File.WriteAllTextAsync(Path.Combine(outputDir, "report.json"), json).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[CtrlShiftEsc] Failed to write report.json: {ex}");
                    passed = false;
                }

                Console.WriteLine(
                    $"[CtrlShiftEsc] Self-test {(passed ? "PASSED" : "FAILED")}: " +
                    $"start={report.ColdStartToFirstFrameMs:F0}ms, ws={report.WorkingSetMb:F1}MB, " +
                    $"gc={report.GcHeapMb:F1}MB, sampleP50={report.SampleP50Ms:F1}ms, " +
                    $"procs={report.ProcessCount}, shots={screenshots.Count}, errors={finalErrors.Count}");

                foreach (string err in finalErrors)
                {
                    Console.Error.WriteLine($"[CtrlShiftEsc] SELF-TEST ERROR: {err}");
                }

                await Dispatcher.UIThread.InvokeAsync(() => desktop.Shutdown(passed ? 0 : 1));
            }

            async Task CapturePageAsync(string pageName, string fileName, bool isDark)
            {
                (SelfTestScreenshotMetric metric, byte[]? thumb) = await CaptureAndValidatePageAsync(
                    window,
                    pageName,
                    Path.Combine(outputDir, fileName),
                    isDark,
                    RecordError).ConfigureAwait(false);
                screenshots.Add(metric);
                if (thumb is not null)
                {
                    thumbs[pageName] = thumb;
                }
            }
        });
    }

    private static void InvokeNavRailPage(
        MainWindow window,
        MainWindowViewModel vm,
        NavPage page,
        Action<string> recordError)
    {
        window.UpdateLayout();
        NavRailView? navRail = window.FindControl<NavRailView>("PersistentNavRail");
        Button? navBtn = navRail?
            .GetVisualDescendants()
            .OfType<Button>()
            .FirstOrDefault(b => b.Classes.Contains("nav-item") &&
                                 b.CommandParameter is NavPage p &&
                                 p == page);
        if (navBtn is null)
        {
            recordError($"NavRailView button for page '{page}' was not found in MainWindow visual tree.");
            vm.NavigateToPage(page);
            return;
        }

        AutomationPeer peer = ControlAutomationPeer.CreatePeerForElement(navBtn);
        if (peer.GetProvider<IInvokeProvider>() is { } invoke)
        {
            invoke.Invoke();
        }
        else
        {
            recordError($"NavRailView button for page '{page}' did not expose IInvokeProvider.");
            vm.NavigateToPage(page);
            return;
        }

        if (vm.SelectedPage != page)
        {
            recordError($"Invoking NavRailView button for '{page}' left SelectedPage at '{vm.SelectedPage}'.");
        }
    }

    private static void InvokeColumnHeaderSort(
        MainWindow window,
        MainWindowViewModel vm,
        string columnName,
        Action<string> recordError)
    {
        window.UpdateLayout();
        Button? headerBtn = window
            .GetVisualDescendants()
            .OfType<Button>()
            .FirstOrDefault(b => b.Classes.Contains("col-header") &&
                                 string.Equals(b.CommandParameter as string, columnName, StringComparison.Ordinal));
        if (headerBtn is null)
        {
            recordError($"ProcessesView column header button '{columnName}' was not found.");
            return;
        }

        if (ControlAutomationPeer.CreatePeerForElement(headerBtn).GetProvider<IInvokeProvider>() is { } invoke)
        {
            invoke.Invoke();
        }
        else
        {
            recordError($"ProcessesView column header button '{columnName}' did not expose IInvokeProvider.");
            return;
        }

        if (!string.Equals(vm.ProcessesVm.SortColumn, columnName, StringComparison.Ordinal))
        {
            recordError($"Invoking column header '{columnName}' left SortColumn at '{vm.ProcessesVm.SortColumn}'.");
        }
    }

    public static void CleanupTempProfile(string? tempProfileDir)
    {
        if (string.IsNullOrWhiteSpace(tempProfileDir))
        {
            return;
        }

        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempProfileDir))
            {
                Directory.Delete(tempProfileDir, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp profile cleanup
        }
    }

    private static void VerifyPairwiseDiff(
        Dictionary<string, byte[]> thumbs,
        string pageA,
        string pageB,
        Action<string> recordError)
    {
        if (!thumbs.TryGetValue(pageA, out byte[]? a) ||
            !thumbs.TryGetValue(pageB, out byte[]? b) ||
            a.Length != b.Length ||
            a.Length == 0)
        {
            return;
        }

        int changed = 0;
        for (int i = 0; i < a.Length; i++)
        {
            if (Math.Abs(a[i] - b[i]) >= 10)
            {
                changed++;
            }
        }

        double diffFraction = (double)changed / a.Length;
        if (diffFraction < 0.02)
        {
            recordError($"Pages '{pageA}' and '{pageB}' rendered nearly identical frames (diff={diffFraction:P1} < 2%).");
        }
    }

    private static async Task<(SelfTestScreenshotMetric Metric, byte[]? Thumb)> CaptureAndValidatePageAsync(
        MainWindow window,
        string pageName,
        string outputPath,
        bool isDark,
        Action<string> recordError)
    {
        string fileName = Path.GetFileName(outputPath);
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                window.UpdateLayout();
                double scale = window.RenderScaling > 0 ? window.RenderScaling : 1.0;
                double logicalW = window.Bounds.Width > 0 ? window.Bounds.Width : window.Width;
                double logicalH = window.Bounds.Height > 0 ? window.Bounds.Height : window.Height;
                int pxW = Math.Max(1, (int)Math.Round(logicalW * scale));
                int pxH = Math.Max(1, (int)Math.Round(logicalH * scale));
                double dpi = 96.0 * scale;

                using var rtb = new RenderTargetBitmap(new PixelSize(pxW, pxH), new Vector(dpi, dpi));
                rtb.Render(window);
                rtb.Save(outputPath, new PngBitmapEncoderOptions());
            });

            using SKBitmap? bmp = SKBitmap.Decode(outputPath);
            if (bmp is null || bmp.Width < 640 || bmp.Height < 480)
            {
                recordError($"Screenshot '{fileName}' failed to decode or has invalid dimensions ({bmp?.Width ?? 0}x{bmp?.Height ?? 0}).");
                return (new SelfTestScreenshotMetric(pageName, fileName, bmp?.Width ?? 0, bmp?.Height ?? 0, 0, 0, 0, false), null);
            }

            // Sample pixels across a dense grid to verify rendered UI richness and catch blank/solid screens.
            int stepX = Math.Max(1, bmp.Width / 240);
            int stepY = Math.Max(1, bmp.Height / 160);
            double sum = 0;
            double sumSq = 0;
            int count = 0;
            var quantized = new HashSet<int>();

            for (int y = 0; y < bmp.Height; y += stepY)
            {
                for (int x = 0; x < bmp.Width; x += stepX)
                {
                    SKColor c = bmp.GetPixel(x, y);
                    double lum = (0.2126 * c.Red) + (0.7152 * c.Green) + (0.0722 * c.Blue);
                    sum += lum;
                    sumSq += lum * lum;
                    count++;
                    quantized.Add(((c.Red >> 4) << 8) | ((c.Green >> 4) << 4) | (c.Blue >> 4));
                }
            }

            // Build compact luminance thumbnail for cross-page distinctness assertions
            var thumb = new byte[ThumbW * ThumbH];
            for (int ty = 0; ty < ThumbH; ty++)
            {
                int py = Math.Min(bmp.Height - 1, (int)((ty + 0.5) * bmp.Height / ThumbH));
                for (int tx = 0; tx < ThumbW; tx++)
                {
                    int px = Math.Min(bmp.Width - 1, (int)((tx + 0.5) * bmp.Width / ThumbW));
                    SKColor c = bmp.GetPixel(px, py);
                    thumb[(ty * ThumbW) + tx] = (byte)Math.Clamp(
                        Math.Round((0.2126 * c.Red) + (0.7152 * c.Green) + (0.0722 * c.Blue)),
                        0,
                        255);
                }
            }

            double mean = count > 0 ? sum / count : 0;
            double variance = count > 0 ? Math.Max(0, (sumSq / count) - (mean * mean)) : 0;
            double stdDev = Math.Sqrt(variance);
            bool themeOk = isDark ? mean <= 95.0 : mean >= 165.0;
            bool valid = stdDev >= 4.0 && quantized.Count >= 10 && themeOk;

            if (!valid)
            {
                recordError(
                    $"Screenshot '{fileName}' failed visual validation " +
                    $"(mean={mean:F1}, stdDev={stdDev:F2}, colors={quantized.Count}, isDark={isDark}).");
            }

            return (
                new SelfTestScreenshotMetric(
                    pageName,
                    fileName,
                    bmp.Width,
                    bmp.Height,
                    Math.Round(mean, 2),
                    Math.Round(stdDev, 2),
                    quantized.Count,
                    valid),
                thumb);
        }
        catch (Exception ex)
        {
            recordError($"Failed capturing screenshot '{fileName}': {ex.Message}");
            return (new SelfTestScreenshotMetric(pageName, fileName, 0, 0, 0, 0, 0, false), null);
        }
    }
}
