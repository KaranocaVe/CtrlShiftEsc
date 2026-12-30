using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CtrlShiftEsc.Managed;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.ViewModels;
using CtrlShiftEsc.UI.Views;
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
/// multi-page rendering, SQLite App History, memory/sample latency, and pixel integrity.
/// </summary>
public static class ReleaseSelfTestRunner
{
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

                // Wait briefly for initial 200ms delta baseline + UI settle, then capture first frame
                await Task.Delay(450).ConfigureAwait(false);

                // 1. Processes page + first-frame screenshot (measures true cold start before benchmark loop)
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    vm.NavigateToPage(NavPage.Processes);
                    processesRows = vm.ProcessesVm.Rows.Count;
                });
                await Task.Delay(250).ConfigureAwait(false);

                SelfTestScreenshotMetric procShot = await CaptureAndValidatePageAsync(
                    window,
                    "Processes",
                    Path.Combine(outputDir, "01-processes.png"),
                    RecordError).ConfigureAwait(false);
                coldStartFrameMs = startupStopwatch.Elapsed.TotalMilliseconds;
                screenshots.Add(procShot);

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

                // Exercise live search filter round-trip
                await Dispatcher.UIThread.InvokeAsync(() => vm.SearchQuery = "ctrl");
                await Task.Delay(180).ConfigureAwait(false);
                await Dispatcher.UIThread.InvokeAsync(() => vm.SearchQuery = string.Empty);
                await Task.Delay(180).ConfigureAwait(false);

                // 2. Performance page (let live chart ticks populate curves)
                await Dispatcher.UIThread.InvokeAsync(() => vm.NavigateToPage(NavPage.Performance));
                await Task.Delay(2200).ConfigureAwait(false);
                await Dispatcher.UIThread.InvokeAsync(() => perfTiles = vm.PerformanceVm.Tiles.Count);
                if (perfTiles < 2)
                {
                    RecordError($"Performance sidebar rendered only {perfTiles} tiles (expected >= 2).");
                }

                screenshots.Add(await CaptureAndValidatePageAsync(
                    window,
                    "Performance",
                    Path.Combine(outputDir, "02-performance.png"),
                    RecordError).ConfigureAwait(false));

                // 3. App History page + SQLite clear verification (isolated temp DB)
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    vm.NavigateToPage(NavPage.AppHistory);
                    vm.AppHistoryVm.Refresh();
                });
                await Task.Delay(350).ConfigureAwait(false);
                screenshots.Add(await CaptureAndValidatePageAsync(
                    window,
                    "AppHistory",
                    Path.Combine(outputDir, "03-apphistory.png"),
                    RecordError).ConfigureAwait(false));

                await Dispatcher.UIThread.InvokeAsync(() => vm.ClearAppHistoryAsync());

                // 4. Details page
                await Dispatcher.UIThread.InvokeAsync(() => vm.NavigateToPage(NavPage.Details));
                await vm.RequestImmediateRefreshAsync().ConfigureAwait(false);
                await Task.Delay(350).ConfigureAwait(false);
                await Dispatcher.UIThread.InvokeAsync(() => detailsRows = vm.DetailsVm.Rows.Count);
                if (detailsRows == 0)
                {
                    RecordError("Details table rendered 0 rows.");
                }

                screenshots.Add(await CaptureAndValidatePageAsync(
                    window,
                    "Details",
                    Path.Combine(outputDir, "04-details.png"),
                    RecordError).ConfigureAwait(false));

                // 5. Settings page
                await Dispatcher.UIThread.InvokeAsync(() => vm.NavigateToPage(NavPage.Settings));
                await Task.Delay(300).ConfigureAwait(false);
                screenshots.Add(await CaptureAndValidatePageAsync(
                    window,
                    "Settings",
                    Path.Combine(outputDir, "05-settings.png"),
                    RecordError).ConfigureAwait(false));
            }
            catch (Exception ex)
            {
                RecordError($"Self-test runner threw exception: {ex}");
            }
            finally
            {
                AppDomain.CurrentDomain.UnhandledException -= onUnhandled;
                TaskScheduler.UnobservedTaskException -= onUnobserved;

                List<string> finalErrors;
                lock (errGate)
                {
                    finalErrors = [.. errors];
                }

                bool passed = finalErrors.Count == 0 &&
                              screenshots.Count >= 5 &&
                              screenshots.TrueForAll(static s => s.Valid);

                // Collect steady-state memory after releasing temporary screenshot buffers
                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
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
                    $"sampleP50={report.SampleP50Ms:F1}ms, procs={report.ProcessCount}, errors={finalErrors.Count}");

                foreach (string err in finalErrors)
                {
                    Console.Error.WriteLine($"[CtrlShiftEsc] SELF-TEST ERROR: {err}");
                }

                await Dispatcher.UIThread.InvokeAsync(() => desktop.Shutdown(passed ? 0 : 1));
            }
        });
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

    private static async Task<SelfTestScreenshotMetric> CaptureAndValidatePageAsync(
        MainWindow window,
        string pageName,
        string outputPath,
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
                return new SelfTestScreenshotMetric(pageName, fileName, bmp?.Width ?? 0, bmp?.Height ?? 0, 0, 0, 0, false);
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

            double mean = count > 0 ? sum / count : 0;
            double variance = count > 0 ? Math.Max(0, (sumSq / count) - (mean * mean)) : 0;
            double stdDev = Math.Sqrt(variance);
            bool valid = stdDev >= 4.0 && quantized.Count >= 10;

            if (!valid)
            {
                recordError($"Screenshot '{fileName}' appears blank or visually corrupt (stdDev={stdDev:F2}, colors={quantized.Count}).");
            }

            return new SelfTestScreenshotMetric(
                pageName,
                fileName,
                bmp.Width,
                bmp.Height,
                Math.Round(mean, 2),
                Math.Round(stdDev, 2),
                quantized.Count,
                valid);
        }
        catch (Exception ex)
        {
            recordError($"Failed capturing screenshot '{fileName}': {ex.Message}");
            return new SelfTestScreenshotMetric(pageName, fileName, 0, 0, 0, 0, 0, false);
        }
    }
}
