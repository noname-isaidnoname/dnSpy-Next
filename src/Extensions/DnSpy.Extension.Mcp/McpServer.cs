using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DnSpy.Extension.Mcp;

/// <summary>
/// Newline-delimited JSON-RPC 2.0 MCP server. Reads one JSON object per line from a TextReader and
/// writes single-line JSON responses to a TextWriter. Nothing is written to stdout except protocol
/// responses; diagnostics go through the optional logger callback.
/// </summary>
public sealed class McpServer
{
    public const string ServerName = "dnSpy Next MCP";
    public const string ServerVersion = "1.0.0";
    public const string DefaultProtocolVersion = "2024-11-05";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly McpToolService _tools;
    private readonly Action<string>? _log;

    public McpServer(McpToolService tools, Action<string>? log = null)
    {
        _tools = tools ?? throw new ArgumentNullException(nameof(tools));
        _log = log;
    }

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
                response = await ProcessLineAsync(line, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return 0;
            }
            catch (OperationCanceledException)
            {
                response = ErrorResponse(null, -32603, "Request cancelled.");
            }
            catch (Exception ex)
            {
                _log?.Invoke($"unhandled request error: {ex.Message}");
                response = ErrorResponse(null, -32603, $"Internal error: {ex.Message}");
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
            // Observe a late read failure so cancellation never produces an unobserved exception.
            _ = readTask.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
            throw new OperationCanceledException(cancellationToken);
        }
        return await readTask.ConfigureAwait(false);
    }

    private async Task<JsonObject?> ProcessLineAsync(string line, CancellationToken cancellationToken)
    {
        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(line);
        }
        catch (JsonException ex)
        {
            return ErrorResponse(null, -32700, $"Parse error: {ex.Message}");
        }

        if (parsed is not JsonObject request)
            return ErrorResponse(null, -32600, "Invalid Request: expected a JSON object.");

        var hasId = request.TryGetPropertyValue("id", out var idNode);
        if (hasId && idNode is JsonObject or JsonArray)
            return ErrorResponse(null, -32600, "Invalid Request: 'id' must be a string, number or null.");
        var responseId = hasId ? idNode?.DeepClone() : null;

        if (request.TryGetPropertyValue("jsonrpc", out var versionNode))
        {
            if (versionNode is not JsonValue versionValue ||
                !versionValue.TryGetValue<string>(out var version) ||
                !string.Equals(version, "2.0", StringComparison.Ordinal))
            {
                return ErrorResponse(hasId ? responseId : null, -32600, "Invalid Request: 'jsonrpc' must be \"2.0\".");
            }
        }

        if (!request.TryGetPropertyValue("method", out var methodNode) ||
            methodNode is not JsonValue methodValue ||
            !methodValue.TryGetValue<string>(out var method) ||
            string.IsNullOrWhiteSpace(method))
        {
            return ErrorResponse(hasId ? responseId : null, -32600, "Invalid Request: missing or invalid 'method'.");
        }

        // notifications/initialized is always a notification; ignore it without a response.
        if (string.Equals(method, "notifications/initialized", StringComparison.Ordinal))
            return null;

        // Any notification without an id gets no response.
        if (!hasId)
            return null;

        JsonObject parameters = new();
        if (request.TryGetPropertyValue("params", out var paramsNode) && paramsNode is not null)
        {
            if (paramsNode is JsonObject paramsObject)
            {
                parameters = paramsObject;
            }
            else if (method is "initialize" or "ping" or "tools/list" or "tools/call")
            {
                return ErrorResponse(responseId, -32602, "Invalid params: expected an object.");
            }
        }

        switch (method)
        {
            case "initialize":
                return SuccessResponse(responseId, BuildInitializeResult(parameters));
            case "ping":
                return SuccessResponse(responseId, new JsonObject());
            case "tools/list":
                return SuccessResponse(responseId, BuildToolsListResult());
            case "tools/call":
                return await HandleToolsCallAsync(responseId, parameters, cancellationToken).ConfigureAwait(false);
            default:
                return ErrorResponse(responseId, -32601, $"Method not found: {method}");
        }
    }

    private async Task<JsonObject> HandleToolsCallAsync(JsonNode? id, JsonObject parameters, CancellationToken cancellationToken)
    {
        if (!parameters.TryGetPropertyValue("name", out var nameNode) ||
            nameNode is not JsonValue nameValue ||
            !nameValue.TryGetValue<string>(out var toolName) ||
            string.IsNullOrWhiteSpace(toolName))
        {
            return ErrorResponse(id, -32602, "Invalid params: missing tool 'name'.");
        }

        JsonObject arguments;
        if (!parameters.TryGetPropertyValue("arguments", out var argumentsNode) || argumentsNode is null)
        {
            arguments = new JsonObject();
        }
        else if (argumentsNode is JsonObject argumentsObject)
        {
            arguments = argumentsObject;
        }
        else
        {
            return ToolResult(id, "error: Invalid 'arguments': expected a JSON object or null.", isError: true);
        }

        try
        {
            var text = await _tools.InvokeAsync(toolName, arguments, cancellationToken).ConfigureAwait(false);
            return ToolResult(id, text, isError: false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log?.Invoke($"tool '{toolName}' failed: {ex.Message}");
            return ToolResult(id, $"error: {ex.Message}", isError: true);
        }
    }

    private static JsonObject BuildInitializeResult(JsonObject parameters)
    {
        var protocolVersion = DefaultProtocolVersion;
        if (parameters.TryGetPropertyValue("protocolVersion", out var versionNode) &&
            versionNode is JsonValue versionValue &&
            versionValue.TryGetValue<string>(out var requested) &&
            !string.IsNullOrWhiteSpace(requested))
        {
            protocolVersion = requested;
        }

        return new JsonObject
        {
            ["protocolVersion"] = protocolVersion,
            ["capabilities"] = new JsonObject
            {
                ["tools"] = new JsonObject
                {
                    ["listChanged"] = false,
                },
            },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = ServerName,
                ["version"] = ServerVersion,
            },
        };
    }

    private JsonObject BuildToolsListResult()
    {
        var tools = new JsonArray();
        foreach (var definition in _tools.ToolDefinitions)
        {
            tools.Add(new JsonObject
            {
                ["name"] = definition.Name,
                ["description"] = definition.Description,
                ["inputSchema"] = definition.InputSchema.DeepClone(),
            });
        }
        return new JsonObject { ["tools"] = tools };
    }

    private static JsonObject SuccessResponse(JsonNode? id, JsonObject result) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["result"] = result,
    };

    private static JsonObject ErrorResponse(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["error"] = new JsonObject
        {
            ["code"] = code,
            ["message"] = message,
        },
    };

    private static JsonObject ToolResult(JsonNode? id, string text, bool isError)
    {
        var content = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "text",
                ["text"] = text,
            },
        };
        return new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id?.DeepClone(),
            ["result"] = new JsonObject
            {
                ["content"] = content,
                ["isError"] = isError,
            },
        };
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
