using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DnSpy.Extension.Mcp;

/// <summary>
/// Transport-independent MCP JSON-RPC 2.0 dispatcher shared by the stdio server and the in-app HTTP host.
/// Handles initialize negotiation, tools, resources and notifications.
/// </summary>
public sealed class McpDispatcher
{
    /// <summary>Protocol versions supported by this server, newest first.</summary>
    public static readonly IReadOnlyList<string> SupportedProtocolVersions =
    [
        "2025-06-18",
        "2025-03-26",
        "2024-11-05",
    ];

    public static readonly string ServerVersion = NormalizeVersion(
        typeof(McpDispatcher).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    private static string NormalizeVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return DnSpy.Core.ProductInfo.Version;
        var value = version.Trim();
        if (value[0] is 'v' or 'V')
            value = value[1..];
        var plus = value.IndexOf('+');
        if (plus > 0)
            value = value[..plus];
        return string.IsNullOrWhiteSpace(value) ? DnSpy.Core.ProductInfo.Version : value;
    }

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly McpToolService _tools;
    private readonly BepInExResources _resources;
    private readonly Action<string>? _log;

    public McpDispatcher(McpToolService tools, Action<string>? log = null, BepInExResources? resources = null)
    {
        _tools = tools ?? throw new ArgumentNullException(nameof(tools));
        _resources = resources ?? new BepInExResources(log);
        _log = log;
    }

    public BepInExResources Resources => _resources;

    /// <summary>Processes a single JSON-RPC line; returns null for notifications/parse-free empty lines.</summary>
    public async Task<JsonObject?> ProcessLineAsync(string line, CancellationToken cancellationToken = default)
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

        return await HandleRequestAsync(request, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Handles a parsed JSON-RPC request object.</summary>
    public async Task<JsonObject?> HandleRequestAsync(JsonObject request, CancellationToken cancellationToken = default)
    {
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

        // notifications/* (including notifications/initialized) never get a response.
        if (method.StartsWith("notifications/", StringComparison.Ordinal))
        {
            _log?.Invoke($"MCP notification: {method}");
            return null;
        }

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
            else if (method is "initialize" or "ping" or "tools/list" or "tools/call" or "resources/list" or "resources/read" or "resources/templates/list")
            {
                return ErrorResponse(responseId, -32602, "Invalid params: expected an object.");
            }
        }

        try
        {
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
                case "resources/list":
                    return SuccessResponse(responseId, BuildResourcesListResult());
                case "resources/templates/list":
                    return SuccessResponse(responseId, new JsonObject { ["resourceTemplates"] = new JsonArray() });
                case "resources/read":
                    return BuildReadResourceResult(responseId, parameters);
                default:
                    return ErrorResponse(responseId, -32601, $"Method not found: {method}");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (ArgumentException ex)
        {
            return ErrorResponse(responseId, -32602, ex.Message);
        }
        catch (Exception ex)
        {
            _log?.Invoke($"ERROR in {method}: {ex.Message}");
            return ErrorResponse(responseId, -32603, ex.Message);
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
        string? requested = null;
        if (parameters.TryGetPropertyValue("protocolVersion", out var versionNode) &&
            versionNode is JsonValue versionValue &&
            versionValue.TryGetValue<string>(out var value) &&
            !string.IsNullOrWhiteSpace(value))
        {
            requested = value;
        }

        var protocolVersion = requested is not null && SupportedProtocolVersions.Contains(requested, StringComparer.Ordinal)
            ? requested
            : SupportedProtocolVersions[0];

        return new JsonObject
        {
            ["protocolVersion"] = protocolVersion,
            ["capabilities"] = new JsonObject
            {
                ["tools"] = new JsonObject
                {
                    ["listChanged"] = false,
                },
                ["resources"] = new JsonObject(),
            },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = "dnSpy Next MCP",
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

    private JsonObject BuildResourcesListResult()
    {
        var array = new JsonArray();
        foreach (var resource in _resources.GetResources())
        {
            var obj = new JsonObject
            {
                ["uri"] = resource.Uri,
                ["name"] = resource.Name,
                ["description"] = resource.Description,
                ["mimeType"] = resource.MimeType,
            };
            array.Add(obj);
        }
        return new JsonObject { ["resources"] = array };
    }

    private JsonObject BuildReadResourceResult(JsonNode? id, JsonObject parameters)
    {
        if (!parameters.TryGetPropertyValue("uri", out var uriNode) ||
            uriNode is not JsonValue uriValue ||
            !uriValue.TryGetValue<string>(out var uri) ||
            string.IsNullOrWhiteSpace(uri))
        {
            return ErrorResponse(id, -32602, "Invalid params: missing 'uri'.");
        }
        var content = _resources.ReadResource(uri);
        if (content is null)
            return ErrorResponse(id, -32602, $"Resource not found: {uri}");
        var contents = new JsonArray
        {
            new JsonObject
            {
                ["uri"] = uri,
                ["mimeType"] = "text/markdown",
                ["text"] = content,
            },
        };
        return SuccessResponse(id, new JsonObject { ["contents"] = contents });
    }

    public static JsonObject SuccessResponse(JsonNode? id, JsonObject result) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["result"] = result,
    };

    public static JsonObject ErrorResponse(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["error"] = new JsonObject
        {
            ["code"] = code,
            ["message"] = message,
        },
    };

    public static JsonObject ToolResult(JsonNode? id, string text, bool isError)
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
