using System.Text.Json.Serialization;

namespace DnSpy.Extension.Mcp;

/// <summary>One MCP resource descriptor (resources/list).</summary>
public sealed class ResourceInfo
{
    [JsonPropertyName("uri")]
    public string Uri { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("mimeType")]
    public string? MimeType { get; set; }
}
