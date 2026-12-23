using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace DnSpy.App.Services;

/// <summary>
/// Unix-domain-socket IPC used to forward command line arguments to an already running
/// dnSpy window. The socket lives at ~/.config/dnSpyNext/single-instance.sock (override with
/// DNSPY_SINGLE_INSTANCE_SOCKET). Stale sockets are removed when a new server starts.
/// </summary>
public sealed class SingleInstanceService : IDisposable
{
    public const string DefaultSocketRelativePath = "dnSpyNext/single-instance.sock";
    private Socket? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;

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

    public bool IsRunning => _listener is not null;

    /// <summary>Sends raw args to the running instance and waits for acknowledgement.</summary>
    public bool TryForward(string[] args, TimeSpan? timeout = null)
    {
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

    /// <summary>
    /// Starts listening for forwarded argument lists. Removes a stale socket file when no
    /// listener responds on it.
    /// </summary>
    public void Start(Func<string[], Task> onArgs)
    {
        if (_listener is not null)
            return;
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
                    throw new InvalidOperationException("Another dnSpy instance is already listening on the single-instance socket.");
            }
            try { File.Delete(SocketPath); } catch { }
        }

        _listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        _listener.Bind(new UnixDomainSocketEndPoint(SocketPath));
        _listener.Listen(8);
        _cts = new CancellationTokenSource();
        _acceptTask = Task.Run(() => AcceptLoopAsync(onArgs, _cts.Token));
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
        try
        {
            if (File.Exists(SocketPath))
                File.Delete(SocketPath);
        }
        catch
        {
            // best effort cleanup
        }
        _cts?.Dispose();
        _cts = null;
    }
}
