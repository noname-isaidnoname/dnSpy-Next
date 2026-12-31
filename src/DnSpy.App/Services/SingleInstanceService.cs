using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DnSpy.App.Services;

/// <summary>
/// Single-instance IPC used to forward command line arguments to an already running dnSpy
/// window. On Unix the endpoint is a Unix-domain socket at ~/.config/dnSpyNext/single-instance.sock
/// (override with DNSPY_SINGLE_INSTANCE_SOCKET); on Windows it is a per-endpoint named pipe.
/// Stale Unix sockets are removed when a new server starts.
/// </summary>
public sealed class SingleInstanceService : IDisposable
{
    public const string DefaultSocketRelativePath = "dnSpyNext/single-instance.sock";
    private Socket? _listener;
    private NamedPipeServerStream? _pipeServer;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private string? _pipeName;

    public string SocketPath { get; }

    public SingleInstanceService(string? socketPath = null)
    {
        var env = Environment.GetEnvironmentVariable("DNSPY_SINGLE_INSTANCE_SOCKET");
        if (!string.IsNullOrWhiteSpace(socketPath))
            SocketPath = socketPath;
        else if (!string.IsNullOrWhiteSpace(env))
            SocketPath = env;
        else
            SocketPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                DefaultSocketRelativePath);
        // SpecialFolder.ApplicationData maps to ~/.config on Linux when XDG_CONFIG_HOME is set.
        if (string.IsNullOrEmpty(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)))
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            SocketPath = Path.Combine(!string.IsNullOrWhiteSpace(xdg) ? xdg : Path.Combine(home, ".config"), DefaultSocketRelativePath);
        }
    }

    public bool IsRunning => _listener is not null || _pipeServer is not null;

    private string PipeName
    {
        get
        {
            if (_pipeName is not null)
                return _pipeName;
            string key;
            try
            {
                key = Path.GetFullPath(SocketPath);
            }
            catch
            {
                key = SocketPath;
            }
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
            _pipeName = "dnSpyNext-single-instance-" + Convert.ToHexString(hash).ToLowerInvariant();
            return _pipeName;
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "WaitNamedPipeW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WaitNamedPipe(string lpNamedPipeName, uint nTimeOut);

    /// <summary>Sends raw args to the running instance and waits for acknowledgement.</summary>
    public bool TryForward(string[] args, TimeSpan? timeout = null)
    {
        if (OperatingSystem.IsWindows())
            return TryForwardNamedPipe(args, timeout);
        if (!File.Exists(SocketPath))
            return false;
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            socket.ReceiveTimeout = (int)(timeout ?? TimeSpan.FromSeconds(3)).TotalMilliseconds;
            socket.SendTimeout = socket.ReceiveTimeout;
            socket.Connect(new UnixDomainSocketEndPoint(SocketPath));
            var payload = JsonSerializer.Serialize(args ?? Array.Empty<string>()) + "\n";
            socket.Send(Encoding.UTF8.GetBytes(payload));
            var buffer = new byte[64];
            var read = socket.Receive(buffer);
            return read > 0 && Encoding.UTF8.GetString(buffer, 0, read).Trim().StartsWith("OK", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private bool TryForwardNamedPipe(string[] args, TimeSpan? timeout)
    {
        try
        {
            if (!WaitNamedPipe(@"\\.\pipe\" + PipeName, 0))
                return false;
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            var effectiveTimeout = timeout ?? TimeSpan.FromSeconds(3);
            int connectTimeout = (int)Math.Clamp(effectiveTimeout.TotalMilliseconds, 1, int.MaxValue);
            client.Connect(connectTimeout);
            var payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(args ?? Array.Empty<string>()) + "\n");
            client.Write(payload, 0, payload.Length);
            client.Flush();
            var buffer = new byte[64];
            using var cts = new CancellationTokenSource(effectiveTimeout);
            int read = client.ReadAsync(buffer.AsMemory(0, buffer.Length), cts.Token).AsTask().GetAwaiter().GetResult();
            return read > 0 && Encoding.UTF8.GetString(buffer, 0, read).Trim().StartsWith("OK", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Starts listening for forwarded argument lists. Removes a stale Unix socket file when no
    /// listener responds on it.
    /// </summary>
    public void Start(Func<string[], Task> onArgs)
    {
        if (_listener is not null || _pipeServer is not null)
            return;

        if (OperatingSystem.IsWindows())
        {
            _pipeServer = new NamedPipeServerStream(
                PipeName,
                PipeDirection.InOut,
                maxNumberOfServerInstances: 1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            _cts = new CancellationTokenSource();
            _acceptTask = Task.Run(() => AcceptLoopWindowsAsync(onArgs, _cts.Token));
            return;
        }

        var dir = Path.GetDirectoryName(SocketPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        if (File.Exists(SocketPath))
        {
            // Probe: if another instance answers, don't steal the socket.
            using (var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
            {
                bool alive = false;
                try
                {
                    probe.ReceiveTimeout = 400;
                    probe.Connect(new UnixDomainSocketEndPoint(SocketPath));
                    alive = true;
                }
                catch
                {
                    alive = false;
                }
                if (alive)
                    throw new InvalidOperationException(Localization.T("Another dnSpy instance is already listening on the single-instance socket."));
            }
            try { File.Delete(SocketPath); } catch { }
        }

        _listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        _listener.Bind(new UnixDomainSocketEndPoint(SocketPath));
        _listener.Listen(8);
        _cts = new CancellationTokenSource();
        _acceptTask = Task.Run(() => AcceptLoopAsync(onArgs, _cts.Token));
    }

    private async Task AcceptLoopWindowsAsync(Func<string[], Task> onArgs, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _pipeServer is not null)
        {
            try
            {
                await _pipeServer.WaitForConnectionAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
                if (_pipeServer is null)
                    break;
                continue;
            }
            try
            {
                var buffer = new byte[64 * 1024];
                var sb = new StringBuilder();
                int newline = -1;
                while (true)
                {
                    int read = await _pipeServer.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                    if (read <= 0)
                        break;
                    sb.Append(Encoding.UTF8.GetString(buffer, 0, read));
                    newline = sb.ToString().IndexOf('\n');
                    if (newline >= 0)
                        break;
                }
                var text = sb.ToString();
                if (newline >= 0)
                    text = text[..newline];
                string[]? args = null;
                try { args = JsonSerializer.Deserialize<string[]>(text); } catch { }
                string reply;
                if (args is not null)
                {
                    await onArgs(args).ConfigureAwait(false);
                    reply = "OK\n";
                }
                else
                {
                    reply = "ERR\n";
                }
                var response = Encoding.UTF8.GetBytes(reply);
                await _pipeServer.WriteAsync(response.AsMemory(0, response.Length), ct).ConfigureAwait(false);
                await _pipeServer.FlushAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                // Keep the server alive; a malformed client must not kill the listener.
            }
            finally
            {
                try
                {
                    if (_pipeServer is not null && _pipeServer.IsConnected)
                        _pipeServer.Disconnect();
                }
                catch
                {
                    // best effort disconnect
                }
            }
        }
    }

    private async Task AcceptLoopAsync(Func<string[], Task> onArgs, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null)
        {
            Socket? client = null;
            try
            {
                client = await _listener.AcceptAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
                continue;
            }
            try
            {
                using (client)
                {
                    var buffer = new byte[64 * 1024];
                    var sb = new StringBuilder();
                    int newline = -1;
                    var deadline = DateTime.UtcNow.AddSeconds(2);
                    while (DateTime.UtcNow < deadline)
                    {
                        var read = await client.ReceiveAsync(buffer, SocketFlags.None, ct).ConfigureAwait(false);
                        if (read <= 0)
                            break;
                        sb.Append(Encoding.UTF8.GetString(buffer, 0, read));
                        newline = sb.ToString().IndexOf('\n');
                        if (newline >= 0)
                            break;
                    }
                    var text = sb.ToString();
                    if (newline >= 0)
                        text = text[..newline];
                    string[]? args = null;
                    try { args = JsonSerializer.Deserialize<string[]>(text); } catch { }
                    if (args is not null)
                    {
                        await onArgs(args).ConfigureAwait(false);
                        await client.SendAsync(Encoding.UTF8.GetBytes("OK\n"), SocketFlags.None, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        await client.SendAsync(Encoding.UTF8.GetBytes("ERR\n"), SocketFlags.None, ct).ConfigureAwait(false);
                    }
                }
            }
            catch
            {
                // Keep the server alive; a malformed client must not kill the listener.
            }
        }
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Close(); } catch { }
        try { _listener?.Dispose(); } catch { }
        _listener = null;
        try { _pipeServer?.Dispose(); } catch { }
        _pipeServer = null;
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                if (File.Exists(SocketPath))
                    File.Delete(SocketPath);
            }
            catch
            {
                // best effort cleanup
            }
        }
        _cts?.Dispose();
        _cts = null;
    }
}
