using CtrlShiftEsc.Managed.Models;
using Xunit;

namespace CtrlShiftEsc.Managed.Tests;

public sealed class CoreClientLifecycleTests
{
    private static string ResolveSyntheticFixturePath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "tests", "fixtures", "synthetic-desktop.csesnap");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException("Could not locate tests/fixtures/synthetic-desktop.csesnap.");
    }

    [Fact]
    public async Task NativeCoreClient_PostDisposeAndCancellationAndArgValidationContracts()
    {
        var client = new NativeCoreClient();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        // Pre-canceled tokens reject immediately before invoking native code.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.SampleAsync(SamplingMask.SystemSummary, cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.ExecuteProcessActionAsync(1, 1, ProcessActionKind.Terminate, 0, cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.ExecuteServiceActionAsync("svc", ServiceActionKind.Start, null, cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.ExecuteStartupActionAsync("id", StartupActionKind.Enable, cts.Token));

        // Blank service / startup identifiers fail eagerly with ArgumentException.
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.ExecuteServiceActionAsync("   ", ServiceActionKind.Start, null, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.ExecuteStartupActionAsync("", StartupActionKind.Disable, TestContext.Current.CancellationToken));

        // SnapshotSafeHandle throws ObjectDisposedException once disposed.
        var handle = client.SampleRaw(SamplingMask.SystemSummary);
        Assert.False(handle.AsReadOnlySpan().IsEmpty);
        handle.Dispose();
        handle.Dispose();
        Assert.Throws<ObjectDisposedException>(() => _ = handle.AsReadOnlySpan().Length);
        Assert.Throws<ObjectDisposedException>(() => _ = handle.ToArray());

        // Dispose is idempotent and subsequent operations throw ObjectDisposedException.
        client.Dispose();
        client.Dispose();

        Assert.Throws<ObjectDisposedException>(() => client.GetCapabilities());
        Assert.Throws<ObjectDisposedException>(() => client.SampleRaw(SamplingMask.SystemSummary));
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            client.SampleAsync(SamplingMask.SystemSummary, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            client.ExecuteProcessActionAsync(1, 1, ProcessActionKind.Terminate, 0, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            client.ExecuteServiceActionAsync("svc", ServiceActionKind.Start, null, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            client.ExecuteStartupActionAsync("id", StartupActionKind.Enable, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task NativeCoreClient_ConcurrentSamplingRacingDispose_NeverCrashesOrHangs()
    {
        var client = new NativeCoreClient();
        using var startGate = new ManualResetEventSlim(false);
        var tasks = new Task[4];
        for (int i = 0; i < tasks.Length; i++)
        {
            tasks[i] = Task.Run(async () =>
            {
                startGate.Wait(TestContext.Current.CancellationToken);
                for (int iter = 0; iter < 12; iter++)
                {
                    try
                    {
                        SystemSnapshot snap = await client.SampleAsync(
                            SamplingMask.SystemSummary | SamplingMask.Memory,
                            TestContext.Current.CancellationToken);
                        Assert.True(snap.Memory.TotalBytes > 0);
                    }
                    catch (ObjectDisposedException)
                    {
                        return;
                    }
                }
            }, TestContext.Current.CancellationToken);
        }

        startGate.Set();
        await Task.Delay(30, TestContext.Current.CancellationToken);
        client.Dispose();

        await Task.WhenAll(tasks);
    }

    [Fact]
    public async Task FixtureCoreClient_MultiFrameWraparoundGuardsAndNotSupportedActions()
    {
        byte[] frameA = await File.ReadAllBytesAsync(ResolveSyntheticFixturePath(), TestContext.Current.CancellationToken);
        byte[] frameB = (byte[])frameA.Clone();
        // Bump sequence number (offset 16, u64) on frame B to verify exact wraparound alternation.
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(frameB.AsSpan(16, 8), 99UL);

        Assert.Throws<ArgumentNullException>(() => new FixtureCoreClient((IReadOnlyList<ReadOnlyMemory<byte>>)null!));
        Assert.Throws<ArgumentException>(() => new FixtureCoreClient(Array.Empty<ReadOnlyMemory<byte>>()));
        Assert.Throws<InvalidDataException>(() => new FixtureCoreClient([new ReadOnlyMemory<byte>(frameA), new ReadOnlyMemory<byte>(new byte[16])]));
        Assert.ThrowsAny<IOException>(() => FixtureCoreClient.FromFile("/nonexistent/missing.csesnap"));

        using var client = new FixtureCoreClient([new ReadOnlyMemory<byte>(frameA), new ReadOnlyMemory<byte>(frameB)]);
        Assert.Equal(42UL, (await client.SampleAsync(SamplingMask.All, TestContext.Current.CancellationToken)).Sequence);
        Assert.Equal(99UL, (await client.SampleAsync(SamplingMask.All, TestContext.Current.CancellationToken)).Sequence);
        Assert.Equal(42UL, (await client.SampleAsync(SamplingMask.All, TestContext.Current.CancellationToken)).Sequence);

        // Concurrent sampling never corrupts cursor or throws.
        SystemSnapshot[] batch = await Task.WhenAll(
            Enumerable.Range(0, 16).Select(_ => client.SampleAsync(SamplingMask.All, TestContext.Current.CancellationToken)));
        Assert.All(batch, s => Assert.True(s.Sequence is 42UL or 99UL));

        // All mutating control operations fail honestly with NotSupported.
        async Task AssertNotSupported(Func<Task> call)
        {
            CoreException ex = await Assert.ThrowsAsync<CoreException>(call);
            Assert.Equal(CoreStatusCode.NotSupported, ex.StatusCode);
        }

        await AssertNotSupported(() => client.SetProcessPriorityAsync(1, 1, PriorityLevel.Normal, TestContext.Current.CancellationToken));
        await AssertNotSupported(() => client.SetProcessEfficiencyModeAsync(1, 1, true, TestContext.Current.CancellationToken));
        await AssertNotSupported(() => client.SetProcessAffinityAsync(1, 1, 1, TestContext.Current.CancellationToken));
        await AssertNotSupported(() => client.ExecuteServiceActionAsync("svc", ServiceActionKind.Restart, null, TestContext.Current.CancellationToken));
        await AssertNotSupported(() => client.ExecuteStartupActionAsync("id", StartupActionKind.Disable, TestContext.Current.CancellationToken));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SampleAsync(SamplingMask.All, cts.Token));

        client.Dispose();
        Assert.Throws<ObjectDisposedException>(() => client.GetCapabilities());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => client.SampleAsync(SamplingMask.All, TestContext.Current.CancellationToken));
    }
}
