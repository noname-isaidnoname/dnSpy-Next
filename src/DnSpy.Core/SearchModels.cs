namespace DnSpy.Core;

public enum SearchKind
{
    All,
    Types,
    Members,
    Strings,
}

public enum SearchResultKind
{
    Type,
    Method,
    Property,
    Event,
    Field,
    String,
}

public sealed record SearchOptions(
    string Query,
    SearchKind Kind = SearchKind.All,
    bool MatchCase = false,
    bool UseRegex = false,
    bool WholeWord = false,
    int MaxResults = 2000)
{
    /// <summary>When set, only this assembly is searched; otherwise every assembly in the workspace is searched.</summary>
    public LoadedAssembly? Assembly { get; init; }
}

/// <summary>One search hit. <see cref="Token"/> is the entity to open in the document area.</summary>
public sealed record SearchResult(
    LoadedAssembly Assembly,
    SearchResultKind Kind,
    int Token,
    string Title,
    string Subtitle,
    string? Detail = null,
    int? StringToken = null)
{
    public string KindLabel => Kind switch
    {
        SearchResultKind.Type => "type",
        SearchResultKind.Method => "method",
        SearchResultKind.Property => "property",
        SearchResultKind.Event => "event",
        SearchResultKind.Field => "field",
        SearchResultKind.String => "string",
        _ => "item",
    };
}

public sealed record SearchResponse(
    IReadOnlyList<SearchResult> Results,
    int TotalCount,
    TimeSpan Elapsed,
    string? Error = null,
    bool Truncated = false);
