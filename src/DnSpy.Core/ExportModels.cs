namespace DnSpy.Core;

public sealed record ExportOptions(
    string TargetDirectory,
    bool IncludeResources = true,
    bool IncludeDebugInfo = true);

public sealed record ExportResult(
    string ProjectDirectory,
    string ProjectFile,
    IReadOnlyList<string> Files,
    IReadOnlyList<string> Errors,
    TimeSpan Elapsed)
{
    public bool Success => Errors.Count == 0;
}
