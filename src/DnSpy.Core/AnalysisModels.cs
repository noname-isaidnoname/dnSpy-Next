namespace DnSpy.Core;

public enum AnalysisItemKind
{
    Caller,
    Callee,
    FieldAccess,
    TypeReference,
    BaseType,
    Interface,
    DerivedType,
    Member,
    InstantiatedType,
    Instantiation,
    Accessor,
    Other,
}

/// <summary>One clickable analysis hit. <see cref="Token"/> is the entity to navigate to (0 when external).</summary>
public sealed record AnalysisItem(
    AnalysisItemKind Kind,
    LoadedAssembly Assembly,
    int Token,
    string Title,
    string Subtitle,
    bool IsLocal = true,
    int ILOffset = 0,
    int ReferenceToken = 0,
    int? SourceLine = null,
    string? SourcePath = null);

public sealed record AnalysisGroup(string Title, IReadOnlyList<AnalysisItem> Items);

public sealed record AnalysisResult(
    string TargetTitle,
    string Summary,
    IReadOnlyList<AnalysisGroup> Groups,
    TimeSpan Elapsed);
