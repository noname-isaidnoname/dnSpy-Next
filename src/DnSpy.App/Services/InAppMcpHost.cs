using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using DnSpy.App.ViewModels;
using DnSpy.Extension.Mcp;
using DnSpy.Extensions;

namespace DnSpy.App.Services;

/// <summary>
/// In-app loopback-only MCP HTTP host (HttpListener). Serves:
///   GET /health, GET / (status or Streamable HTTP SSE stream with Accept: text/event-stream),
///   POST / (Streamable HTTP JSON-RPC), GET /sse + POST /message?sessionId= (legacy SSE transport),
///   POST /mcp / GET /mcp aliases.
/// </summary>
public sealed class InAppMcpHost : IAsyncDisposable, IDisposable
{
    private readonly MainWindowViewModel _main;
    private readonly Action<string>? _logSink;
    private readonly ConcurrentDictionary<string, McpHttpSession> _sessions = new(StringComparer.Ordinal);
    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private McpToolService? _tools;
    private McpDispatcher? _dispatcher;
    private BepInExResources? _resources;
    private string _bindHost = "127.0.0.1";
    private string _requestedHost = "127.0.0.1";

    public InAppMcpHost(MainWindowViewModel main, Action<string>? logSink = null)
    {
        _main = main ?? throw new ArgumentNullException(nameof(main));
        _logSink = logSink;
    }

    public bool IsRunning => _listener is { IsListening: true };
    public string? Endpoint { get; private set; }
    public int Port { get; private set; }
    public string Host => _bindHost;
    public IReadOnlyCollection<string> SessionIds => _sessions.Keys.ToArray();
    public event EventHandler<string>? LogReceived;

    private void Log(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss.fff}] {message}";
        LogReceived?.Invoke(this, line);
        _logSink?.Invoke(line);
    }

    public async Task StartAsync(string host, int port, CancellationToken cancellationToken = default)
    {
        if (IsRunning)
            await StopAsync().ConfigureAwait(false);
        _requestedHost = (host ?? "127.0.0.1").Trim();
        var candidates = BuildBindCandidates(_requestedHost, port);
        Exception? lastError = null;
        foreach (var (bindHost, bindPort) in candidates)
        {
            var prefixHost = bindHost.Contains(':') ? $"[{bindHost}]" : bindHost;
            var prefix = $"http://{prefixHost}:{bindPort}/";
            var listener = new HttpListener();
            listener.Prefixes.Add(prefix);
            try
            {
                listener.Start();
                _listener = listener;
                _bindHost = bindHost;
                Port = BindActualPort(bindHost, bindPort);
                Endpoint = prefix.TrimEnd('/');
                break;
            }
            catch (Exception ex)
            {
                lastError = ex;
                try { listener.Close(); } catch { }
            }
        }
        if (_listener is null)
            throw new InvalidOperationException(string.Format(Localization.T("Could not bind MCP HTTP listener on {0}:{1}: {2}"), _requestedHost, port, lastError?.Message), lastError);

        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _resources = new BepInExResources(msg => Log(msg));
        var adapterHost = new DnSpyMcpHost(_main, Log);
        _tools = new McpToolService(adapterHost);
        _dispatcher = new McpDispatcher(_tools, Log, _resources);
        Log($"MCP HTTP server listening on {Endpoint}");
        _acceptTask = Task.Run(() => AcceptLoopAsync(_listener, _cts.Token));
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private static int BindActualPort(string host, int requestedPort)
    {
        if (requestedPort > 0)
            return requestedPort;
        return 0;
    }

    private static List<(string Host, int Port)> BuildBindCandidates(string host, int port)
    {
        var normalized = host.Trim().Trim('[', ']');
        var hosts = new List<string>();
        if (normalized is "localhost" or "127.0.0.1" or "" or "0.0.0.0" or "*")
        {
            hosts.Add("127.0.0.1");
        }
        else if (normalized is "::1" or "loopback")
        {
            hosts.Add("::1");
            hosts.Add("127.0.0.1");
        }
        else
        {
            // Security: always loopback-only; unknown host names map to 127.0.0.1.
            hosts.Add("127.0.0.1");
        }
        if (!hosts.Contains("127.0.0.1"))
            hosts.Add("127.0.0.1");

        var startPort = port <= 0 ? FindFreePort() : port;
        var candidates = new List<(string, int)>();
        foreach (var h in hosts)
        {
            for (int p = startPort; p < startPort + 20; p++)
            {
                if (p is > 0 and <= 65535)
                    candidates.Add((h, p));
            }
        }
        return candidates;
    }

    private static int FindFreePort()
    {
        try
        {
            var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            l.Start();
            var port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }
        catch
        {
            return 3200;
        }
    }

    public async Task StopAsync()
    {
        var cts = _cts;
        _cts = null;
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
        }
        try { _listener?.Stop(); } catch { }
        try { _listener?.Close(); } catch { }
        _listener = null;
        foreach (var session in _sessions.Values)
        {
            session.Complete();
            try { session.StreamResponse?.Close(); } catch { }
            try { session.StreamResponse?.OutputStream.Close(); } catch { }
        }
        _sessions.Clear();
        if (_acceptTask is not null)
        {
            try { await _acceptTask.ConfigureAwait(false); } catch { }
            _acceptTask = null;
        }
        try { _tools?.Dispose(); } catch { }
        _tools = null;
        _dispatcher = null;
        _resources = null;
        cts?.Dispose();
        Log("MCP HTTP server stopped");
        Endpoint = null;
        Port = 0;
    }

    private async Task AcceptLoopAsync(HttpListener listener, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (HttpListenerException)
            {
                if (cancellationToken.IsCancellationRequested)
                    break;
                continue;
            }
            catch (Exception ex)
            {
                Log($"accept error: {ex.Message}");
                continue;
            }
            _ = Task.Run(() => HandleContextAsync(context, cancellationToken), cancellationToken);
        }
    }

    private async Task HandleContextAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        var request = context.Request;
        var response = context.Response;
        try
        {
            var path = (request.Url?.AbsolutePath ?? "/").TrimEnd('/');
            if (path.Length == 0)
                path = "/";
            var method = request.HttpMethod?.ToUpperInvariant() ?? "GET";
            if (path == "/health" && method == "GET")
            {
                await WriteJsonAsync(response, 200, HealthJson(), cancellationToken).ConfigureAwait(false);
                return;
            }
            if (path == "/status" && method == "GET")
            {
                await WriteJsonAsync(response, 200, StatusJson(), cancellationToken).ConfigureAwait(false);
                return;
            }
            if (method == "OPTIONS")
            {
                response.StatusCode = 204;
                response.Headers["Access-Control-Allow-Origin"] = "*";
                response.Headers["Access-Control-Allow-Headers"] = "Content-Type, Accept, Mcp-Session-Id, Authorization";
                response.Headers["Access-Control-Allow-Methods"] = "GET, POST, DELETE, OPTIONS";
                response.ContentLength64 = 0;
                response.Close();
                return;
            }
            if (path == "/message" && method == "POST")
            {
                await HandleLegacyMessageAsync(context, cancellationToken).ConfigureAwait(false);
                return;
            }
            if (path == "/sse" && method == "GET")
            {
                await HandleLegacySseAsync(context, cancellationToken).ConfigureAwait(false);
                return;
            }
            if ((path == "/" || path == "/mcp") && method == "POST")
            {
                await HandleStreamablePostAsync(context, cancellationToken).ConfigureAwait(false);
                return;
            }
            if ((path == "/" || path == "/mcp") && method == "GET")
            {
                var accept = request.Headers["Accept"] ?? "";
                if (accept.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase))
                {
                    await HandleStreamableGetAsync(context, cancellationToken).ConfigureAwait(false);
                    return;
                }
                await WriteJsonAsync(response, 200, StatusJson(), cancellationToken).ConfigureAwait(false);
                return;
            }
            if (method == "DELETE" && (path == "/" || path == "/mcp"))
            {
                var sid = GetSessionId(request);
                if (sid is not null && _sessions.TryRemove(sid, out var session))
                {
                    session.Complete();
                    await WriteJsonAsync(response, 200, new JsonObject { ["closed"] = true, ["sessionId"] = sid }, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    response.StatusCode = 404;
                    response.ContentLength64 = 0;
                    response.Close();
                }
                return;
            }
            response.StatusCode = 404;
            await WriteTextAsync(response, 404, "text/plain; charset=utf-8", "Not found", cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { response.Abort(); } catch { }
        }
        catch (Exception ex)
        {
            Log($"HTTP handler error: {ex.Message}");
            try
            {
                if (!response.OutputStream.CanWrite)
                    return;
                await WriteJsonAsync(response, 500, new JsonObject { ["error"] = ex.Message }, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                try { response.Abort(); } catch { }
            }
        }
    }

    private string? GetSessionId(HttpListenerRequest request)
    {
        var sid = request.Headers["Mcp-Session-Id"];
        if (string.IsNullOrWhiteSpace(sid))
            sid = request.QueryString["sessionId"];
        return string.IsNullOrWhiteSpace(sid) ? null : sid.Trim();
    }

    private McpHttpSession GetOrCreateSession(HttpListenerRequest request, out bool created)
    {
        var sid = GetSessionId(request);
        if (!string.IsNullOrWhiteSpace(sid) && _sessions.TryGetValue(sid, out var existing))
        {
            created = false;
            existing.LastTouched = DateTimeOffset.UtcNow;
            return existing;
        }
        var newId = Guid.NewGuid().ToString("N");
        var session = new McpHttpSession(newId);
        _sessions[newId] = session;
        created = true;
        return session;
    }

    private async Task HandleStreamablePostAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        var request = context.Request;
        var response = context.Response;
        string body;
        using (var reader = new StreamReader(request.InputStream, Encoding.UTF8))
            body = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(body))
        {
            await WriteTextAsync(response, 400, "application/json", "{\"error\":\"empty request body\"}", cancellationToken).ConfigureAwait(false);
            return;
        }
        var session = GetOrCreateSession(request, out var created);
        response.Headers["Mcp-Session-Id"] = session.Id;
        response.Headers["Cache-Control"] = "no-cache";
        JsonObject? result;
        try
        {
            result = await _dispatcher!.ProcessLineAsync(body, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            result = McpDispatcher.ErrorResponse(null, -32603, ex.Message);
        }
        if (result is null)
        {
            // Notification: Streamable HTTP replies 202 Accepted with no body.
            response.StatusCode = 202;
            response.ContentLength64 = 0;
            response.Headers["Mcp-Session-Id"] = session.Id;
            response.Close();
            return;
        }
        // If client explicitly asks for SSE response, write event-stream
        var accept = request.Headers["Accept"] ?? "";
        if (accept.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase) &&
            !accept.Contains("application/json", StringComparison.OrdinalIgnoreCase))
        {
            var json = JsonSerializer.Serialize(result, McpDispatcher.JsonOptions);
            response.StatusCode = 200;
            response.ContentType = "text/event-stream";
            response.Headers["Mcp-Session-Id"] = session.Id;
            response.SendChunked = true;
            response.KeepAlive = false;
            using var writer = new StreamWriter(response.OutputStream, new UTF8Encoding(false)) { AutoFlush = true };
            await writer.WriteAsync($"event: message\ndata: {json}\n\n").ConfigureAwait(false);
            await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
            response.Close();
            return;
        }
        var payload = JsonSerializer.Serialize(result, McpDispatcher.JsonOptions);
        response.Headers["Mcp-Session-Id"] = session.Id;
        await WriteTextAsync(response, 200, "application/json", payload, cancellationToken).ConfigureAwait(false);
    }

    private async Task HandleLegacySseAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        var response = context.Response;
        var session = new McpHttpSession(Guid.NewGuid().ToString("N"));
        _sessions[session.Id] = session;
        response.StatusCode = 200;
        response.ContentType = "text/event-stream";
        response.Headers["Cache-Control"] = "no-cache";
        response.Headers["Connection"] = "keep-alive";
        response.SendChunked = true;
        response.KeepAlive = true;
        session.StreamResponse = response;
        try
        {
            var writer = new StreamWriter(response.OutputStream, new UTF8Encoding(false)) { AutoFlush = true };
            await writer.WriteAsync($"event: endpoint\ndata: /message?sessionId={session.Id}\n\n").ConfigureAwait(false);
            await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
            Log($"SSE session opened: {session.Id}");
            await foreach (var message in session.Channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                await writer.WriteAsync($"event: message\ndata: {message}\n\n").ConfigureAwait(false);
                await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log($"SSE session {session.Id} closed: {ex.Message}");
        }
        finally
        {
            _sessions.TryRemove(session.Id, out _);
            try { response.Close(); } catch { }
        }
    }

    private async Task HandleLegacyMessageAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        var request = context.Request;
        var response = context.Response;
        var sid = GetSessionId(request);
        if (string.IsNullOrWhiteSpace(sid) || !_sessions.TryGetValue(sid, out var session))
        {
            await WriteJsonAsync(response, 404, new JsonObject { ["error"] = "Session not found" }, cancellationToken).ConfigureAwait(false);
            return;
        }
        string body;
        using (var reader = new StreamReader(request.InputStream, Encoding.UTF8))
            body = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        JsonObject? result;
        try
        {
            result = await _dispatcher!.ProcessLineAsync(body, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            result = McpDispatcher.ErrorResponse(null, -32603, ex.Message);
        }
        if (result is not null)
        {
            var json = JsonSerializer.Serialize(result, McpDispatcher.JsonOptions);
            await session.Channel.Writer.WriteAsync(json, cancellationToken).ConfigureAwait(false);
        }
        response.StatusCode = 202;
        response.ContentLength64 = 0;
        response.Close();
    }

    private async Task HandleStreamableGetAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        var response = context.Response;
        var session = GetOrCreateSession(context.Request, out _);
        response.StatusCode = 200;
        response.ContentType = "text/event-stream";
        response.Headers["Cache-Control"] = "no-cache";
        response.Headers["Mcp-Session-Id"] = session.Id;
        response.SendChunked = true;
        response.KeepAlive = false;
        try
        {
            using var writer = new StreamWriter(response.OutputStream, new UTF8Encoding(false)) { AutoFlush = true };
            await writer.WriteAsync(": connected\n\n").ConfigureAwait(false);
            await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
            // Keep the stream open like Streamable HTTP GET; deliver queued notifications when pushed.
            try
            {
                await foreach (var message in session.Channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                {
                    await writer.WriteAsync($"event: message\ndata: {message}\n\n").ConfigureAwait(false);
                    await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
        }
        catch (Exception ex)
        {
            Log($"Streamable GET closed: {ex.Message}");
        }
        finally
        {
            try { response.Close(); } catch { }
        }
    }

    private JsonObject HealthJson() => new()
    {
        ["status"] = "ok",
        ["name"] = "dnSpy Next MCP",
        ["version"] = McpDispatcher.ServerVersion,
        ["endpoint"] = Endpoint,
        ["port"] = Port,
        ["sessions"] = _sessions.Count,
        ["tools"] = _tools?.ToolDefinitions.Count ?? 0,
    };

    private JsonObject StatusJson() => new()
    {
        ["name"] = "dnSpy Next MCP",
        ["version"] = McpDispatcher.ServerVersion,
        ["running"] = IsRunning,
        ["endpoint"] = Endpoint,
        ["port"] = Port,
        ["protocolVersions"] = new JsonArray(McpDispatcher.SupportedProtocolVersions.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray()),
        ["transports"] = new JsonArray(JsonValue.Create("streamable-http"), JsonValue.Create("sse")),
        ["endpoints"] = new JsonObject
        {
            ["health"] = "/health",
            ["streamableHttpPost"] = "/",
            ["streamableHttpGet"] = "/",
            ["sse"] = "/sse",
            ["sseMessage"] = "/message?sessionId={id}",
        },
        ["sessions"] = _sessions.Count,
        ["tools"] = _tools?.ToolDefinitions.Count ?? 0,
        ["resources"] = _resources?.All.Count ?? 0,
    };

    private static async Task WriteJsonAsync(HttpListenerResponse response, int status, JsonObject payload, CancellationToken cancellationToken)
    {
        var text = JsonSerializer.Serialize(payload, McpDispatcher.JsonOptions);
        await WriteTextAsync(response, status, "application/json", text, cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteTextAsync(HttpListenerResponse response, int status, string contentType, string text, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        response.StatusCode = status;
        response.ContentType = contentType;
        response.ContentEncoding = Encoding.UTF8;
        response.ContentLength64 = bytes.Length;
        response.Headers["Cache-Control"] = "no-cache";
        await response.OutputStream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await response.OutputStream.FlushAsync(cancellationToken).ConfigureAwait(false);
        response.Close();
    }

    public void Dispose()
    {
        try { StopAsync().GetAwaiter().GetResult(); } catch { }
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    private sealed class McpHttpSession
    {
        public McpHttpSession(string id) => Id = id;
        public string Id { get; }
        public Channel<string> Channel { get; } = System.Threading.Channels.Channel.CreateUnbounded<string>();
        public HttpListenerResponse? StreamResponse { get; set; }
        public DateTimeOffset LastTouched { get; set; } = DateTimeOffset.UtcNow;
        public void Complete() => Channel.Writer.TryComplete();
    }
}
