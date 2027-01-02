using System.Globalization;

namespace DnSpy.Core;

/// <summary>Visual Studio project/solution format versions supported by Export to Project.</summary>
public enum ProjectVersion
{
    VS2005,
    VS2008,
    VS2010,
    VS2012,
    VS2013,
    VS2015,
    VS2017,
    VS2019,
    VS2022,
}

public enum ProjectExportLanguage
{
    CSharp,
    VisualBasic,
}

/// <summary>Result of decompiling one BAML stream during project export.</summary>
public sealed record ProjectExportBamlResult(
    string? Xaml,
    IReadOnlyList<string>? ReferencedAssemblies = null,
    string? Error = null,
    string? TypeName = null)
{
    public static ProjectExportBamlResult Ok(string xaml, IReadOnlyList<string>? referencedAssemblies = null, string? typeName = null) =>
        new(xaml, referencedAssemblies, null, typeName);

    public static ProjectExportBamlResult Fail(string error) => new(null, null, error);
}

/// <summary>
/// Decompiles a BAML byte stream to XAML. The callback is supplied by the application layer
/// because the BAML decompiler is an extension and Core is UI/extension-free.
/// <paramref name="resourceName"/> is the container resource (or entry) name and
/// <paramref name="entryName"/> is the individual BAML entry name when known.
/// </summary>
public delegate ProjectExportBamlResult? ProjectExportBamlDecompiler(
    LoadedAssembly assembly,
    string resourceName,
    string? entryName,
    byte[] bamlData,
    CancellationToken cancellationToken);

/// <summary>Progress snapshot reported by <see cref="ProjectExporter"/>.</summary>
public sealed record ProjectExportProgress(
    int Completed,
    int Total,
    string? CurrentItem = null);

/// <summary>
/// Result of an options-driven Export to Project operation. Unlike legacy
/// <see cref="ExportResult"/>, this covers multi-module exports, solution creation and warnings.
/// </summary>
public sealed record ProjectExportResult(
    string ProjectDirectory,
    IReadOnlyList<string> ProjectFiles,
    string? SolutionFile,
    IReadOnlyList<string> Files,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings,
    TimeSpan Elapsed)
{
    public bool Success => Errors.Count == 0;

    /// <summary>First generated project file (kept for parity with <see cref="ExportResult"/>).</summary>
    public string ProjectFile => ProjectFiles.Count > 0 ? ProjectFiles[0] : string.Empty;

    /// <summary>File to open/reveal after export (solution when created, otherwise first project).</summary>
    public string? OpenFile => SolutionFile ?? (ProjectFile.Length > 0 ? ProjectFile : null);

    public int FileCount => Files.Count;
}

/// <summary>Options for the baseline-style Export to Project dialog and multi-module exporter.</summary>
public sealed class ProjectExportOptions
{
    /// <summary>Destination root directory. Projects are created in per-module subdirectories.</summary>
    public string TargetDirectory { get; set; } = string.Empty;

    /// <summary>Solution file name (relative to <see cref="TargetDirectory"/>) or full path.</summary>
    public string? SolutionFilename { get; set; }

    /// <summary>Create a Visual Studio solution file at the destination root.</summary>
    public bool CreateSolution { get; set; } = true;

    /// <summary>Visual Studio version written into the solution / classic project format.</summary>
    public ProjectVersion ProjectVersion { get; set; } = ProjectVersion.VS2010;

    /// <summary>Generate SDK-style projects when true; classic/legacy csproj format when false.</summary>
    public bool UseSdkStyleProjectFormat { get; set; }

    /// <summary>
    /// Extract and unpack embedded resources (containers to .resx/BAML to .xaml). When false,
    /// embedded resources are still written as raw files and included as EmbeddedResource items.
    /// </summary>
    public bool UnpackResources { get; set; } = true;

    /// <summary>Convert .resources containers into .resx files (requires <see cref="UnpackResources"/>).</summary>
    public bool CreateResX { get; set; } = true;

    /// <summary>Decompile .baml resources to .xaml using <see cref="BamlDecompiler"/>.</summary>
    public bool DecompileXaml { get; set; }

    /// <summary>Optional BAML decompiler callback supplied by the application layer.</summary>
    public ProjectExportBamlDecompiler? BamlDecompiler { get; set; }

    /// <summary>Base MSBuild project GUID. Multiple modules derive consecutive GUIDs from it.</summary>
    public Guid? ProjectGuid { get; set; }

    /// <summary>
    /// User GAC directories. References resolving inside these directories are treated as GAC
    /// references and do not get a HintPath, matching the baseline exporter.
    /// </summary>
    public IReadOnlyList<string> UserGacPaths { get; set; } = Array.Empty<string>();

    /// <summary>Do not add references to the standard library (core library).</summary>
    public bool DontReferenceStdLib { get; set; }

    /// <summary>Target language of the generated project (C# or Visual Basic).</summary>
    public ProjectExportLanguage Language { get; set; } = ProjectExportLanguage.CSharp;

    /// <summary>Use debug symbol information while decompiling (best effort).</summary>
    public bool IncludeDebugInfo { get; set; } = true;

    /// <summary>
    /// Optional decompiler preferences applied to generated sources (for example from CLI
    /// --option/--spaces or the desktop decompiler settings). Null uses the exporter defaults.
    /// </summary>
    public DecompilerPreferences? Preferences { get; set; }

    /// <summary>
    /// Number of worker threads for project decompilation; zero or negative uses the processor count.
    /// </summary>
    public int NumberOfThreads { get; set; }

    /// <summary>Open the generated solution/project after a clean export.</summary>
    public bool OpenProject { get; set; }
}

/// <summary>Validation rules shared by the Core exporter and the Export to Project view model.</summary>
public static class ProjectExportValidator
{
    public const string MissingDestinationFolder = "Missing destination folder.";
    public const string DestinationFolderIsFile = "A file with the same name as the destination folder already exists.";
    public const string MissingFilename = "Missing filename";
    public const string InvalidGuid = "Invalid GUID";

    public static string? ValidateDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            return MissingDestinationFolder;
        try
        {
            var full = Path.GetFullPath(directory.Trim());
            if (File.Exists(full))
                return DestinationFolderIsFile;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return DestinationFolderIsFile;
        }
        return null;
    }

    public static string? ValidateSolutionFilename(bool createSolution, string? solutionFilename)
    {
        if (!createSolution)
            return null;
        if (string.IsNullOrWhiteSpace(solutionFilename))
            return MissingFilename;
        try
        {
            var trimmed = solutionFilename.Trim();
            var full = Path.GetFullPath(trimmed);
            if (Directory.Exists(full))
                return "Solution filename points to a directory.";
            if (Path.GetFileName(trimmed).Length == 0 ||
                Path.GetFileName(trimmed).IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return "Invalid solution filename.";
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "Invalid solution filename.";
        }
        return null;
    }

    public static string? ValidateProjectGuidText(string? text, out Guid? guid)
    {
        guid = null;
        if (string.IsNullOrWhiteSpace(text))
            return null;
        if (!Guid.TryParse(text.Trim(), out var parsed))
            return InvalidGuid;
        guid = parsed;
        return null;
    }

    public static string FormatGuid(Guid guid) => guid.ToString("D");

    public static string DefaultSolutionFilename(IReadOnlyList<LoadedAssembly>? assemblies)
    {
        if (assemblies is null || assemblies.Count == 0)
            return "solution.sln";
        var ordered = assemblies
            .OrderBy(a => a.IsExe ? 0 : 1)
            .ThenBy(a => a.Path, StringComparer.OrdinalIgnoreCase);
        foreach (var assembly in ordered)
        {
            var name = assembly.Assembly?.Name?.String ?? assembly.Name;
            if (string.IsNullOrWhiteSpace(name))
                name = Path.GetFileNameWithoutExtension(assembly.FileName);
            var solutionName = GetSolutionName(name);
            if (!string.IsNullOrWhiteSpace(solutionName))
                return solutionName!;
        }
        return "solution.sln";
    }

    public static string CreateFilesToExportMessage(int moduleCount)
    {
        if (moduleCount == 1)
            return "One file will be decompiled. Select more than one assembly to decompile more than one file.";
        return string.Format(CultureInfo.CurrentCulture, "{0:n0} files will be decompiled.", moduleCount);
    }

    private static string? GetSolutionName(string name)
    {
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];
        else if (name.EndsWith(".netmodule", StringComparison.OrdinalIgnoreCase))
            name = name[..^10];
        if (string.IsNullOrWhiteSpace(name))
            return null;
        return name + ".sln";
    }
}
