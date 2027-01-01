using System.IO.Pipes;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace CtrlShiftEsc.UI.Services;

/// <summary>
/// Cross-platform single-instance guard for desktop launches.
/// On Windows uses a per-user named <see cref="Mutex"/> + <see cref="NamedPipeServerStream"/>;
/// on Linux uses a Unix domain socket in <c>XDG_RUNTIME_DIR</c> (fallback <c>/tmp</c>);
/// on macOS LaunchServices enforces single-instance natively and delivers <c>Reopen</c> via
/// <c>IActivatableLifetime</c>. When an explicit <c>instanceScopeId</c> is supplied (e.g., via
/// <c>--profile-dir</c> in isolated E2E runs), uses a scoped IPC endpoint on all OSes so tests
/// never collide with a user's live desktop instance.
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    private const string MutexName = @"Local\CtrlShiftEsc.SingleInstance";
    private const string PipeName = "CtrlShiftEsc.SingleInstance.Activate";
    private static readonly byte[] WakeBytes = Encoding.UTF8.GetBytes("ACTIVATE");

    private readonly Mutex? _winMutex;
    private readonly string _winPipeName;
    private readonly Socket? _unixListener;
    private readonly string? _unixSocketPath;
    private readonly CancellationTokenSource _cts = new();
    private Action? _onActivate;
    private bool _disposed;

    private SingleInstanceGuard(Mutex? winMutex, string winPipeName, Socket? unixListener, string? unixSocketPath)
    {
        _winMutex = winMutex;
        _winPipeName = winPipeName;
        _unixListener = unixListener;
        _unixSocketPath = unixSocketPath;
    }

    public bool IsPrimaryInstance => true;

    /// <summary>
    /// Derives a short, deterministic, filesystem-safe scope token for an isolated profile directory.
    /// </summary>
    public static string DeriveScopeId(string profileDir)
    {
        string canonical = Path.GetFullPath(profileDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexStringLower(hash.AsSpan(0, 6));
    }

    /// <summary>
    /// Attempts to acquire primary-instance ownership. Returns <see langword="null"/> if another
    /// instance is already running (after signaling it to restore/focus its window).
    /// </summary>
    public static SingleInstanceGuard? TryAcquireOrSignalExisting(string? instanceScopeId = null)
    {
        string? scope = string.IsNullOrWhiteSpace(instanceScopeId) ? null : instanceScopeId.Trim();

        if (OperatingSystem.IsWindows())
        {
            string mutexName = scope is null ? MutexName : $"{MutexName}.{scope}";
            string pipeName = scope is null ? PipeName : $"{PipeName}.{scope}";
            return TryAcquireWindows(mutexName, pipeName);
        }

        if (scope is not null)
        {
            // Keep scoped Unix socket short (<40 bytes) so macOS 104-byte sun_path limit is never exceeded.
            return TryAcquireUnixSocket(Path.Combine("/tmp", $"cse-si-{scope}.sock"));
        }

        if (OperatingSystem.IsMacOS())
        {
            // macOS LaunchServices enforces single-instance for .app bundles and routes relaunches
            // through NSApplicationDelegate applicationShouldHandleReopen -> IActivatableLifetime.
            return new SingleInstanceGuard(null, PipeName, null, null);
        }

        if (OperatingSystem.IsLinux())
        {
            return TryAcquireLinux();
        }

        return new SingleInstanceGuard(null, PipeName, null, null);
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

    private static SingleInstanceGuard? TryAcquireWindows(string mutexName, string pipeName)
    {
        try
        {
            var mutex = new Mutex(initiallyOwned: true, name: mutexName, out bool createdNew);
            if (createdNew)
            {
                return new SingleInstanceGuard(mutex, pipeName, null, null);
            }

            mutex.Dispose();
            try
            {
                using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
                client.Connect(timeout: 1500);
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
            return new SingleInstanceGuard(null, pipeName, null, null);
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
            return new SingleInstanceGuard(null, PipeName, listener, sockPath);
        }
        catch
        {
            return new SingleInstanceGuard(null, PipeName, null, null);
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
                    _winPipeName,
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
