using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;

namespace CtrlShiftEsc.UI.Services;

/// <summary>
/// Cross-platform single-instance guard for desktop launches.
/// On Windows uses a per-user named <see cref="Mutex"/> + <see cref="NamedPipeServerStream"/>;
/// on Linux uses a Unix domain socket in <c>XDG_RUNTIME_DIR</c> (fallback <c>/tmp</c>);
/// on macOS LaunchServices enforces single-instance natively and delivers <c>Reopen</c> via
/// <c>IActivatableLifetime</c>.
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    private const string MutexName = @"Local\CtrlShiftEsc.SingleInstance";
    private const string PipeName = "CtrlShiftEsc.SingleInstance.Activate";
    private static readonly byte[] WakeBytes = Encoding.UTF8.GetBytes("ACTIVATE");

    private readonly Mutex? _winMutex;
    private readonly Socket? _unixListener;
    private readonly string? _unixSocketPath;
    private readonly CancellationTokenSource _cts = new();
    private Action? _onActivate;
    private bool _disposed;

    private SingleInstanceGuard(Mutex? winMutex, Socket? unixListener, string? unixSocketPath)
    {
        _winMutex = winMutex;
        _unixListener = unixListener;
        _unixSocketPath = unixSocketPath;
    }

    public bool IsPrimaryInstance => true;

    /// <summary>
    /// Attempts to acquire primary-instance ownership. Returns <see langword="null"/> if another
    /// instance is already running (after signaling it to restore/focus its window).
    /// </summary>
    public static SingleInstanceGuard? TryAcquireOrSignalExisting()
    {
        if (OperatingSystem.IsMacOS())
        {
            // macOS LaunchServices enforces single-instance for .app bundles and routes relaunches
            // through NSApplicationDelegate applicationShouldHandleReopen -> IActivatableLifetime.
            return new SingleInstanceGuard(null, null, null);
        }

        if (OperatingSystem.IsWindows())
        {
            return TryAcquireWindows();
        }

        if (OperatingSystem.IsLinux())
        {
            return TryAcquireLinux();
        }

        return new SingleInstanceGuard(null, null, null);
    }

    public void StartListening(Action onActivate)
    {
        _onActivate = onActivate;
        if (OperatingSystem.IsWindows() && _winMutex is not null)
        {
            _ = Task.Run(() => ListenWindowsPipeAsync(_cts.Token));
        }
        else if (_unixListener is not null)
        {
            _ = Task.Run(() => ListenUnixSocketAsync(_cts.Token));
        }
    }

    private static SingleInstanceGuard? TryAcquireWindows()
    {
        try
        {
            var mutex = new Mutex(initiallyOwned: true, name: MutexName, out bool createdNew);
            if (createdNew)
            {
                return new SingleInstanceGuard(mutex, null, null);
            }

            mutex.Dispose();
            try
            {
                using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
                client.Connect(timeout: 600);
                client.Write(WakeBytes, 0, WakeBytes.Length);
                client.Flush();
            }
            catch
            {
                // Primary instance may be starting or shutting down; exit cleanly either way.
            }

            return null;
        }
        catch
        {
            return new SingleInstanceGuard(null, null, null);
        }
    }

    private static SingleInstanceGuard? TryAcquireLinux() =>
        TryAcquireUnixSocket(GetLinuxSocketPath());

    internal static SingleInstanceGuard? TryAcquireUnixSocket(string sockPath)
    {
        // First try connecting to an existing live listener.
        if (File.Exists(sockPath))
        {
            try
            {
                using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                client.Connect(new UnixDomainSocketEndPoint(sockPath));
                client.Send(WakeBytes);
                return null;
            }
            catch
            {
                // Stale socket file from a crashed process — remove and bind below.
                try
                {
                    File.Delete(sockPath);
                }
                catch
                {
                    // Best-effort cleanup.
                }
            }
        }

        try
        {
            string? dir = Path.GetDirectoryName(sockPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listener.Bind(new UnixDomainSocketEndPoint(sockPath));
            listener.Listen(8);
            return new SingleInstanceGuard(null, listener, sockPath);
        }
        catch
        {
            return new SingleInstanceGuard(null, null, null);
        }
    }

    private static string GetLinuxSocketPath()
    {
        string? runtimeDir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (!string.IsNullOrWhiteSpace(runtimeDir) && Directory.Exists(runtimeDir))
        {
            return Path.Combine(runtimeDir, "ctrlshiftesc.sock");
        }

        string user = Environment.UserName;
        return Path.Combine(Path.GetTempPath(), $"ctrlshiftesc-{user}.sock");
    }

    private async Task ListenWindowsPipeAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.In,
                    maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                byte[] buf = new byte[16];
                _ = await server.ReadAsync(buf, ct).ConfigureAwait(false);
                _onActivate?.Invoke();
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(250, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task ListenUnixSocketAsync(CancellationToken ct)
    {
        if (_unixListener is null)
        {
            return;
        }

        while (!ct.IsCancellationRequested)
        {
            try
            {
                using Socket client = await _unixListener.AcceptAsync(ct).ConfigureAwait(false);
                byte[] buf = new byte[16];
                _ = await client.ReceiveAsync(buf, SocketFlags.None, ct).ConfigureAwait(false);
                _onActivate?.Invoke();
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                await Task.Delay(250, ct).ConfigureAwait(false);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _cts.Cancel();
        }
        catch
        {
            // Ignore cancellation errors.
        }

        _cts.Dispose();

        if (_unixListener is not null)
        {
            try
            {
                _unixListener.Dispose();
            }
            catch
            {
                // Ignore socket close errors.
            }
        }

        if (!string.IsNullOrEmpty(_unixSocketPath))
        {
            try
            {
                File.Delete(_unixSocketPath);
            }
            catch
            {
                // Ignore socket file deletion errors.
            }
        }

        if (_winMutex is not null)
        {
            try
            {
                _winMutex.ReleaseMutex();
            }
            catch
            {
                // Mutex may not be owned on teardown thread.
            }

            _winMutex.Dispose();
        }
    }
}
