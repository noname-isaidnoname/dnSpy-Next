using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DnSpy.Extension.Mcp;

/// <summary>
/// Newline-delimited JSON-RPC 2.0 MCP server. Reads one JSON object per line from a TextReader and
/// writes single-line JSON responses to a TextWriter through the shared <see cref="McpDispatcher"/>.
/// Nothing is written to stdout except protocol responses; diagnostics go through the logger callback.
/// </summary>
public sealed class McpServer
{
    public const string ServerName = "dnSpy Next MCP";
    public static string ServerVersion => McpDispatcher.ServerVersion;
    public const string DefaultProtocolVersion = "2024-11-05";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly McpDispatcher _dispatcher;
    private readonly Action<string>? _log;

    public McpServer(McpToolService tools, Action<string>? log = null)
    {
        _log = log;
        _dispatcher = new McpDispatcher(tools, log);
    }

    public McpDispatcher Dispatcher => _dispatcher;

    public async Task<int> RunAsync(TextReader input, TextWriter output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);

        while (!cancellationToken.IsCancellationRequested)
        {
            string? line;
            try
            {
                line = await ReadLineAsync(input, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return 0;
            }
            catch (IOException ex)
            {
                _log?.Invoke($"input read error: {ex.Message}");
                return 0;
            }

            if (line is null)
                break;
            if (string.IsNullOrWhiteSpace(line))
                continue;

            JsonObject? response;
            try
            {
                response = await _dispatcher.ProcessLineAsync(line, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return 0;
            }
            catch (OperationCanceledException)
            {
                response = McpDispatcher.ErrorResponse(null, -32603, "Request cancelled.");
            }
            catch (Exception ex)
            {
                _log?.Invoke($"unhandled request error: {ex.Message}");
                response = McpDispatcher.ErrorResponse(null, -32603, $"Internal error: {ex.Message}");
            }

            if (response is null)
                continue;

            var json = JsonSerializer.Serialize(response, JsonOptions);
            await output.WriteLineAsync(json).ConfigureAwait(false);
            await output.FlushAsync().ConfigureAwait(false);
        }
        return 0;
    }

    private static async Task<string?> ReadLineAsync(TextReader input, CancellationToken cancellationToken)
    {
        var readTask = input.ReadLineAsync(cancellationToken).AsTask();
        if (!cancellationToken.CanBeCanceled)
            return await readTask.ConfigureAwait(false);

        var cancelTask = Task.Delay(Timeout.Infinite, cancellationToken);
        var completed = await Task.WhenAny(readTask, cancelTask).ConfigureAwait(false);
        if (completed != readTask)
        {
            _ = readTask.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
            throw new OperationCanceledException(cancellationToken);
        }
        return await readTask.ConfigureAwait(false);
    }
}

/// <summary>Convenience host wiring an <see cref="McpServer"/> to stdio streams.</summary>
public sealed class McpStdioHost
{
    private readonly McpServer _server;

    public McpStdioHost(McpServer server)
    {
        _server = server ?? throw new ArgumentNullException(nameof(server));
    }

    public McpStdioHost(McpToolService tools, Action<string>? log = null)
        : this(new McpServer(tools, log))
    {
    }

    public McpServer Server => _server;

    public Task<int> RunAsync(TextReader input, TextWriter output, CancellationToken cancellationToken = default) =>
        _server.RunAsync(input, output, cancellationToken);

    public Task<int> RunConsoleAsync(CancellationToken cancellationToken = default) =>
        _server.RunAsync(Console.In, Console.Out, cancellationToken);
}
