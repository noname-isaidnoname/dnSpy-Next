using dnlib.DotNet;
using IAssemblyResolver = ICSharpCode.Decompiler.Metadata.IAssemblyResolver;
using System.Diagnostics;
using System.Text;
using System.Xml.Linq;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.ProjectDecompiler;
using ICSharpCode.Decompiler.DebugInfo;
using ICSharpCode.Decompiler.Metadata;

namespace DnSpy.Core;

/// <summary>Exports a loaded assembly as a decompiled C# project on disk.</summary>
public sealed class ProjectExporter
{
    // ---------------------------------------------------------------------
    // Legacy single-module flat export (CLI / MCP / existing tests)
    // ---------------------------------------------------------------------

    public ExportResult Export(LoadedAssembly assembly, ExportOptions options, CancellationToken cancellationToken = default) =>
        Export(assembly, null, options, cancellationToken);

    /// <summary>Exports one module (manifest or additional netmodule) using the legacy flat layout.</summary>
    public ExportResult Export(LoadedAssembly assembly, ModuleDef? module, ExportOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentNullException.ThrowIfNull(options);
        var exportModule = module is not null && assembly.GetModuleIndex(module) >= 0 ? module : assembly.Module;
        if (string.IsNullOrWhiteSpace(options.TargetDirectory))
            throw new ArgumentException("Target directory is required.", nameof(options));

        cancellationToken.ThrowIfCancellationRequested();
        var stopwatch = Stopwatch.StartNew();
        var targetDirectory = Path.GetFullPath(options.TargetDirectory);

        if (File.Exists(targetDirectory))
            throw new InvalidOperationException($"Target path is a file, not a directory: {targetDirectory}");
        if (Directory.Exists(targetDirectory))
        {
            if (Directory.EnumerateFileSystemEntries(targetDirectory).Any())
                throw new InvalidOperationException($"Target directory is not empty: {targetDirectory}");
        }
        else
        {
            Directory.CreateDirectory(targetDirectory);
        }

        var resolver = CreateResolver(assembly, exportModule);
        var settings = CreateLegacySettings(options);
        var classifier = new SharedFrameworkClassifier(resolver);
        WholeProjectDecompiler decompiler = options.IncludeResources
            ? new WholeProjectDecompiler(settings, resolver, projectWriter: null, assemblyReferenceClassifier: classifier, debugInfoProvider: null)
            : new ResourceSkippingProjectDecompiler(settings, resolver, projectWriter: null, assemblyReferenceClassifier: classifier, debugInfoProvider: null);

        try
        {
            var modulePath = assembly.GetModulePath(exportModule);
            var inMemoryImage = assembly.GetInMemoryModuleBytes(exportModule);
            using var peFile = inMemoryImage is null
                ? new PEFile(modulePath)
                : new PEFile(modulePath, new MemoryStream(inMemoryImage), System.Reflection.PortableExecutable.PEStreamOptions.PrefetchEntireImage);
            decompiler.DecompileProject(peFile, targetDirectory, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }

        var files = Directory.EnumerateFiles(targetDirectory, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(targetDirectory, path).Replace('\\', '/'))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();

        var projectFile = Directory.EnumerateFiles(targetDirectory, "*.csproj", SearchOption.TopDirectoryOnly)
            .OrderBy(path => path, StringComparer.Ordinal)
            .FirstOrDefault() ?? string.Empty;
        if (projectFile.Length > 0)
            EnableNullableInProject(projectFile);

        var errors = decompiler.Errors.Select(error => error.ToString()).ToList();
        stopwatch.Stop();
        return new ExportResult(targetDirectory, projectFile, files, errors, stopwatch.Elapsed);
    }

    // ---------------------------------------------------------------------
    // Options-driven export (baseline dialog / multi-module / solution)
    // ---------------------------------------------------------------------

    /// <summary>Exports a single assembly using baseline-style dialog options.</summary>
    public ProjectExportResult Export(
        LoadedAssembly assembly,
        ProjectExportOptions options,
        IProgress<ProjectExportProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        Export(assembly, null, options, progress, cancellationToken);

    /// <summary>Exports one specific module of an assembly using baseline-style dialog options.</summary>
    public ProjectExportResult Export(
        LoadedAssembly assembly,
        ModuleDef? module,
        ProjectExportOptions options,
        IProgress<ProjectExportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return ExportModules([(assembly, module)], options, progress, cancellationToken);
    }

    /// <summary>Exports one or more assemblies using baseline-style dialog options.</summary>
    public ProjectExportResult Export(
        IReadOnlyList<LoadedAssembly> assemblies,
        ProjectExportOptions options,
        IProgress<ProjectExportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        return ExportModules(assemblies.Select(a => (a, (ModuleDef?)null)).ToList(), options, progress, cancellationToken);
    }

    private ProjectExportResult ExportModules(
        IReadOnlyList<(LoadedAssembly Assembly, ModuleDef? Module)> modulesToExport,
        ProjectExportOptions options,
        IProgress<ProjectExportProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (modulesToExport.Count == 0)
            throw new ArgumentException("At least one assembly is required.", nameof(modulesToExport));
        if (options.TargetDirectory is null || string.IsNullOrWhiteSpace(options.TargetDirectory))
            throw new ArgumentException("Target directory is required.", nameof(options));
        if (options.CreateSolution && string.IsNullOrWhiteSpace(options.SolutionFilename))
            throw new InvalidOperationException("Solution filename is required when Create solution is selected.");

        cancellationToken.ThrowIfCancellationRequested();
        var stopwatch = Stopwatch.StartNew();
        var rootDirectory = Path.GetFullPath(options.TargetDirectory.Trim());
        if (File.Exists(rootDirectory))
            throw new InvalidOperationException($"Target path is a file, not a directory: {rootDirectory}");
        Directory.CreateDirectory(rootDirectory);

        var errors = new List<string>();
        var warnings = new List<string>();
        var errorLock = new object();
        var warningLock = new object();

        // Deduplicate by module path and order like baseline (exe modules first, by location).
        var modules = modulesToExport
            .Where(m => m.Assembly is not null)
            .Select(m => (Assembly: m.Assembly, Module: m.Module is not null && m.Assembly.GetModuleIndex(m.Module) >= 0 ? m.Module : m.Assembly.Module))
            .GroupBy(m => Path.GetFullPath(m.Assembly.GetModulePath(m.Module)), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(m => m.Assembly.GetModulePath(m.Module), StringComparer.InvariantCultureIgnoreCase)
            .ToList();

        var exported = new List<ExportedModuleProject>();
        var usedDirectoryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var baseGuid = options.ProjectGuid ?? Guid.NewGuid();
        var guidUnchanged = options.ProjectGuid.HasValue;

        var totalEstimate = Math.Max(1, modules.Sum(m => Math.Max(1, m.Module.Types.Count)));
        var progressLock = new object();
        int completedUnits = 0;
        int reportedTotal = totalEstimate;
        void ReportProgress(int completed, int total, string? item)
        {
            lock (progressLock)
            {
                if (total > 0)
                    reportedTotal = total;
                progress?.Report(new ProjectExportProgress(Math.Max(0, completed), Math.Max(1, reportedTotal), item));
            }
        }
        ReportProgress(0, totalEstimate, modules[0].Assembly.FileName);

        for (var moduleIndex = 0; moduleIndex < modules.Count; moduleIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var assembly = modules[moduleIndex].Assembly;
            var exportModule = modules[moduleIndex].Module;
            var modulePath = assembly.GetModulePath(exportModule);
            var moduleDisplayName = Path.GetFileName(modulePath);
            var assemblyName = ReferenceEquals(exportModule, assembly.Module)
                ? assembly.Assembly?.Name?.String
                : (exportModule.Assembly?.Name?.String ?? Path.GetFileNameWithoutExtension(exportModule.Name?.String ?? moduleDisplayName));
            if (string.IsNullOrWhiteSpace(assemblyName))
                assemblyName = Path.GetFileNameWithoutExtension(moduleDisplayName);
            if (string.IsNullOrWhiteSpace(assemblyName))
                assemblyName = "project";
            var directoryName = MakeUniqueName(SanitizeFileName(assemblyName), usedDirectoryNames);
            var projectDirectory = Path.Combine(rootDirectory, directoryName);
            Directory.CreateDirectory(projectDirectory);
            var projectFileName = SanitizeFileName(assemblyName);
            if (string.IsNullOrWhiteSpace(projectFileName))
                projectFileName = "project";
            var projectFilePath = Path.Combine(projectDirectory, projectFileName + ".csproj");

            var projectGuid = guidUnchanged
                ? IncrementGuid(baseGuid, moduleIndex)
                : Guid.NewGuid();
            var rootNamespace = ComputeRootNamespace(assembly, exportModule);
            var platform = ComputePlatform(assembly, exportModule);

            ReportProgress(completedUnits, Math.Max(reportedTotal, completedUnits + Math.Max(1, exportModule.Types.Count)), moduleDisplayName);

            try
            {
                var resolver = CreateResolver(assembly, exportModule);
                var settings = CreateSettings(options);
                var classifier = new SharedFrameworkClassifier(resolver);
                IProjectFileWriter writer = options.UseSdkStyleProjectFormat
                    ? ProjectFileWriterSdkStyle.Default
                    : new LegacyProjectFileWriter(options.ProjectVersion, rootNamespace);
                var moduleWarnings = new List<string>();
                var extraReferences = new List<string>();
                var moduleProgressOffset = completedUnits;
                var progressIndicator = new InlineProgress<DecompilationProgress>(p =>
                {
                    lock (progressLock)
                    {
                        var item = p.Status;
                        ReportProgress(moduleProgressOffset + p.UnitsCompleted, Math.Max(p.TotalUnits, 1) + moduleProgressOffset, item);
                    }
                });

                var decompiler = new OptionsProjectDecompiler(
                    assembly,
                    options,
                    settings,
                    resolver,
                    writer,
                    classifier,
                    projectGuid,
                    moduleWarnings,
                    extraReferences,
                    progressIndicator,
                    cancellationToken);

                var inMemoryImage = assembly.GetInMemoryModuleBytes(exportModule);
                using var peFile = inMemoryImage is null
                    ? new PEFile(modulePath)
                    : new PEFile(modulePath, new MemoryStream(inMemoryImage), System.Reflection.PortableExecutable.PEStreamOptions.PrefetchEntireImage);

                decompiler.DecompileProject(peFile, projectDirectory, cancellationToken);

                var module = new ExportedModuleProject(
                    assembly,
                    assemblyName,
                    projectDirectory,
                    projectFilePath,
                    projectGuid,
                    rootNamespace,
                    platform);
                exported.Add(module);

                lock (warningLock)
                    warnings.AddRange(moduleWarnings);
                foreach (var error in decompiler.Errors.Select(e => e.ToString()))
                {
                    lock (errorLock)
                        errors.Add(error);
                }

                ProjectFilePostProcessor.PostProcess(
                    projectFilePath,
                    module,
                    exported, // references to modules exported so far; fixed up below for forward refs
                    extraReferences,
                    addNullable: true);

                // Advance progress by the number of top-level type files actually produced.
                completedUnits = Math.Max(completedUnits + 1, completedUnits + CountSourceFiles(projectDirectory));
                ReportProgress(completedUnits, Math.Max(reportedTotal, completedUnits), moduleDisplayName);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
            {
                lock (errorLock)
                    errors.Add($"Failed to export '{moduleDisplayName}': {ex.Message}");
            }
        }

        // Second pass: ensure project references exist between all exported modules.
        if (exported.Count > 1)
        {
            foreach (var module in exported)
                ProjectFilePostProcessor.PostProcess(module.ProjectFile, module, exported, extraReferences: null, addNullable: false);
        }

        string? solutionPath = null;
        if (options.CreateSolution)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var solutionFilename = options.SolutionFilename!.Trim();
                solutionPath = Path.IsPathRooted(solutionFilename)
                    ? Path.GetFullPath(solutionFilename)
                    : Path.Combine(rootDirectory, solutionFilename);
                SolutionFileWriter.Write(solutionPath, options.ProjectVersion, exported);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
            {
                lock (errorLock)
                    errors.Add($"Failed to create solution file: {ex.Message}");
            }
        }

        var files = Directory.EnumerateFiles(rootDirectory, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(rootDirectory, path).Replace('\\', '/'))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();

        ReportProgress(Math.Max(completedUnits, files.Count), Math.Max(reportedTotal, Math.Max(completedUnits, files.Count)), null);
        stopwatch.Stop();
        List<string> errorSnapshot;
        List<string> warningSnapshot;
        lock (errorLock)
            errorSnapshot = [.. errors];
        lock (warningLock)
            warningSnapshot = [.. warnings];
        return new ProjectExportResult(
            rootDirectory,
            exported.Select(e => e.ProjectFile).ToList(),
            solutionPath,
            files,
            errorSnapshot,
            warningSnapshot,
            stopwatch.Elapsed);
    }

    /// <summary>Asynchronous wrapper around the options-driven exporter.</summary>
    public Task<ProjectExportResult> ExportAsync(
        IReadOnlyList<LoadedAssembly> assemblies,
        ProjectExportOptions options,
        IProgress<ProjectExportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => Export(assemblies, options, progress, cancellationToken), cancellationToken);
    }

    /// <summary>Asynchronous single-assembly wrapper around the options-driven exporter.</summary>
    public Task<ProjectExportResult> ExportAsync(
        LoadedAssembly assembly,
        ProjectExportOptions options,
        IProgress<ProjectExportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return ExportAsync([assembly], options, progress, cancellationToken);
    }

    private static UniversalAssemblyResolver CreateResolver(LoadedAssembly assembly) => CreateResolver(assembly, null);

    private static UniversalAssemblyResolver CreateResolver(LoadedAssembly assembly, ModuleDef? module)
    {
        var modulePath = module is not null && assembly.GetModuleIndex(module) >= 0 ? assembly.GetModulePath(module) : assembly.Path;
        var resolver = new UniversalAssemblyResolver(modulePath, false, targetFramework: null, runtimePack: null);
        foreach (var dir in assembly.SearchDirectories)
        {
            if (Directory.Exists(dir))
                resolver.AddSearchDirectory(dir);
        }
        var assemblyDirectory = Path.GetDirectoryName(modulePath);
        if (!string.IsNullOrEmpty(assemblyDirectory))
            resolver.AddSearchDirectory(assemblyDirectory);
        return resolver;
    }

    private static int CountSourceFiles(string directory)
    {
        try
        {
            return Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories).Count();
        }
        catch
        {
            return 0;
        }
    }

    private static string ComputeRootNamespace(LoadedAssembly assembly) => ComputeRootNamespace(assembly, null);

    private static string ComputeRootNamespace(LoadedAssembly assembly, ModuleDef? module)
    {
        var target = module ?? assembly.Module;
        var fallback = target.Assembly?.Name?.String ?? target.Name?.String ?? assembly.ModuleName;
        if (string.IsNullOrWhiteSpace(fallback))
            fallback = "Project";
        try
        {
            var namespaces = target.Types
                .Where(t => t.DeclaringType is null && !string.IsNullOrEmpty(t.Namespace))
                .Select(t => t.Namespace.String)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (namespaces.Count == 0)
                return fallback;
            var first = namespaces[0];
            var common = first.Split('.');
            foreach (var ns in namespaces.Skip(1))
            {
                var parts = ns.Split('.');
                var count = 0;
                while (count < common.Length && count < parts.Length &&
                       string.Equals(common[count], parts[count], StringComparison.Ordinal))
                    count++;
                common = common.Take(count).ToArray();
                if (common.Length == 0)
                    return fallback;
            }
            return common.Length == 0 ? fallback : string.Join('.', common);
        }
        catch
        {
            return fallback;
        }
    }

    private static string ComputePlatform(LoadedAssembly assembly) => ComputePlatform(assembly, null);

    private static string ComputePlatform(LoadedAssembly assembly, ModuleDef? module)
    {
        try
        {
            var target = module ?? assembly.Module;
            var machine = target.Machine;
            if (machine == dnlib.PE.Machine.AMD64)
                return "x64";
            if (machine == dnlib.PE.Machine.ARM64)
                return "ARM64";
            if (machine == dnlib.PE.Machine.ARMNT)
                return "ARM";
            if (target.Is32BitRequired)
                return "x86";
            return "AnyCPU";
        }
        catch
        {
            return "AnyCPU";
        }
    }

    private static string SanitizeFileName(string name)
    {
        var builder = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            if (Array.IndexOf(Path.GetInvalidFileNameChars(), ch) >= 0 || ch is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|')
                builder.Append('_');
            else
                builder.Append(ch);
        }
        var result = builder.ToString().Trim().TrimEnd('.');
        if (result.Length == 0 || result is "." or "..")
            return "project";
        return result;
    }

    private static string MakeUniqueName(string name, HashSet<string> used)
    {
        if (used.Add(name))
            return name;
        for (var i = 2; ; i++)
        {
            var candidate = $"{name}.{i}";
            if (used.Add(candidate))
                return candidate;
        }
    }

    private static Guid IncrementGuid(Guid baseGuid, int offset)
    {
        if (offset == 0)
            return baseGuid;
        var text = baseGuid.ToString("D");
        var suffix = text[^8..];
        if (!uint.TryParse(suffix, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var value))
            return baseGuid;
        value = unchecked(value + (uint)offset);
        var incremented = text[..^8] + value.ToString("X8", System.Globalization.CultureInfo.InvariantCulture);
        return Guid.TryParse(incremented, out var result) ? result : baseGuid;
    }

    private static DecompilerSettings CreateLegacySettings(ExportOptions options) => new(LanguageVersion.Latest)
    {
        ThrowOnAssemblyResolveErrors = false,
        ShowXmlDocumentation = true,
        UseDebugSymbols = options.IncludeDebugInfo,
        UseSdkStyleProjectFormat = true,
        FileScopedNamespaces = true,
        NullableReferenceTypes = true,
        DecompileMemberBodies = true,
        NativeIntegers = true,
        NumericIntPtr = true,
        AsyncAwait = true,
        AsyncEnumerator = true,
        YieldReturn = true,
        StringInterpolation = true,
        SwitchExpressions = true,
        RecursivePatternMatching = true,
        Ranges = true,
        FunctionPointers = true,
        RequiredMembers = true,
        InitAccessors = true,
        RecordClasses = true,
        RecordStructs = true,
        ParamsCollections = true,
        RefReadOnlyParameters = true,
        ScopedRef = true,
        Utf8StringLiterals = true,
        FirstClassSpanTypes = true,
        UsePrimaryConstructorSyntaxForNonRecordTypes = true,
    };

    private static DecompilerSettings CreateSettings(ProjectExportOptions options) => new(LanguageVersion.Latest)
    {
        ThrowOnAssemblyResolveErrors = false,
        ShowXmlDocumentation = true,
        UseDebugSymbols = options.IncludeDebugInfo,
        UseSdkStyleProjectFormat = options.UseSdkStyleProjectFormat,
        FileScopedNamespaces = true,
        NullableReferenceTypes = true,
        DecompileMemberBodies = true,
        NativeIntegers = true,
        NumericIntPtr = true,
        AsyncAwait = true,
        AsyncEnumerator = true,
        YieldReturn = true,
        StringInterpolation = true,
        SwitchExpressions = true,
        RecursivePatternMatching = true,
        Ranges = true,
        FunctionPointers = true,
        RequiredMembers = true,
        InitAccessors = true,
        RecordClasses = true,
        RecordStructs = true,
        ParamsCollections = true,
        RefReadOnlyParameters = true,
        ScopedRef = true,
        Utf8StringLiterals = true,
        FirstClassSpanTypes = true,
        UsePrimaryConstructorSyntaxForNonRecordTypes = true,
    };

    private static void EnableNullableInProject(string projectFile)
    {
        try
        {
            var document = XDocument.Load(projectFile);
            var root = document.Root;
            if (root is null)
                return;
            var ns = root.Name.Namespace;
            if (root.Elements(ns + "PropertyGroup").SelectMany(g => g.Elements(ns + "Nullable")).Any())
                return;
            var propertyGroup = root.Elements(ns + "PropertyGroup").FirstOrDefault();
            if (propertyGroup is null)
            {
                propertyGroup = new XElement(ns + "PropertyGroup");
                root.AddFirst(propertyGroup);
            }
            propertyGroup.Add(new XElement(ns + "Nullable", "enable"));
            document.Save(projectFile);
        }
        catch
        {
            // The project is still usable without the nullable annotation context.
        }
    }

    private sealed class SharedFrameworkClassifier : AssemblyReferenceClassifier
    {
        private readonly UniversalAssemblyResolver _resolver;

        public SharedFrameworkClassifier(UniversalAssemblyResolver resolver) => _resolver = resolver;

        public override bool IsSharedAssembly(IAssemblyReference reference, out string runtimePack)
        {
            var result = _resolver.IsSharedAssembly(reference, out var pack);
            runtimePack = pack ?? string.Empty;
            return result;
        }
    }

    private sealed class ResourceSkippingProjectDecompiler : WholeProjectDecompiler
    {
        public ResourceSkippingProjectDecompiler(
            DecompilerSettings settings,
            IAssemblyResolver assemblyResolver,
            IProjectFileWriter? projectWriter,
            IAssemblyReferenceClassifier? assemblyReferenceClassifier,
            IDebugInfoProvider? debugInfoProvider)
            : base(settings, assemblyResolver, projectWriter, assemblyReferenceClassifier, debugInfoProvider)
        {
        }

        protected override IEnumerable<ProjectItemInfo> WriteResourceFilesInProject(MetadataFile module) => [];
    }

    private sealed class InlineProgress<T> : IProgress<T>
    {
        private readonly Action<T> _handler;
        public InlineProgress(Action<T> handler) => _handler = handler;
        public void Report(T value) => _handler(value);
    }

    /// <summary>
    /// WholeProjectDecompiler subclass exposing project GUID control, optional resource/BAML
    /// handling and warning collection.
    /// </summary>
    private sealed class OptionsProjectDecompiler : WholeProjectDecompiler
    {
        private readonly LoadedAssembly _assembly;
        private readonly ProjectExportOptions _options;
        private readonly List<string> _warnings;
        private readonly List<string> _extraReferences;
        private readonly CancellationToken _cancellationToken;

        public OptionsProjectDecompiler(
            LoadedAssembly assembly,
            ProjectExportOptions options,
            DecompilerSettings settings,
            IAssemblyResolver assemblyResolver,
            IProjectFileWriter projectWriter,
            IAssemblyReferenceClassifier assemblyReferenceClassifier,
            Guid projectGuid,
            List<string> warnings,
            List<string> extraReferences,
            IProgress<DecompilationProgress>? progressIndicator,
            CancellationToken cancellationToken)
            : base(settings, projectGuid, assemblyResolver, projectWriter, assemblyReferenceClassifier, debugInfoProvider: null)
        {
            _assembly = assembly;
            _options = options;
            _warnings = warnings;
            _extraReferences = extraReferences;
            _cancellationToken = cancellationToken;
            ProgressIndicator = progressIndicator;
        }

        protected override IEnumerable<ProjectItemInfo> WriteResourceFilesInProject(MetadataFile module)
        {
            if (!_options.UnpackResources)
                yield break;
            foreach (var item in base.WriteResourceFilesInProject(module))
            {
                // Base writes standalone embedded .baml resources verbatim without calling the
                // virtual WriteResourceToFile helper. Intercept that item and replace it with XAML.
                if (_options.DecompileXaml &&
                    item.FileName.EndsWith(".baml", StringComparison.OrdinalIgnoreCase) &&
                    !item.FileName.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
                {
                    var rawPath = Path.Combine(TargetDirectory, item.FileName);
                    if (File.Exists(rawPath))
                    {
                        byte[] bytes;
                        try
                        {
                            bytes = File.ReadAllBytes(rawPath);
                        }
                        catch
                        {
                            bytes = [];
                        }
                        if (bytes.Length > 0)
                        {
                            if (_options.BamlDecompiler is null)
                            {
                                _warnings.Add($"BAML decompiler is not available; resource '{GetOriginalResourceName(item)}' was written as raw BAML.");
                            }
                            else if (TryWriteXaml(item.FileName, GetOriginalResourceName(item), bytes, out var xamlItem))
                            {
                                TryDeleteFile(rawPath);
                                yield return xamlItem;
                                continue;
                            }
                        }
                    }
                }
                yield return item;
            }
        }

        private static string GetOriginalResourceName(ProjectItemInfo item)
        {
            if (item.AdditionalProperties is not null &&
                item.AdditionalProperties.TryGetValue("LogicalName", out var logicalName) &&
                !string.IsNullOrEmpty(logicalName))
                return logicalName;
            return item.FileName;
        }

        protected override IEnumerable<ProjectItemInfo> WriteResourceToFile(string fileName, string resourceName, Stream entryStream)
        {
            _cancellationToken.ThrowIfCancellationRequested();

            if (_options.DecompileXaml && fileName.EndsWith(".baml", StringComparison.OrdinalIgnoreCase))
            {
                byte[]? data = null;
                try
                {
                    if (entryStream.CanSeek)
                        entryStream.Position = 0;
                    using (var ms = new MemoryStream())
                    {
                        entryStream.CopyTo(ms);
                        data = ms.ToArray();
                    }
                }
                catch
                {
                    data = null;
                }
                if (entryStream.CanSeek)
                    entryStream.Position = 0;

                if (data is { Length: > 0 })
                {
                    if (_options.BamlDecompiler is null)
                    {
                        _warnings.Add($"BAML decompiler is not available; resource '{resourceName}' was written as raw BAML.");
                    }
                    else if (TryWriteXaml(fileName, resourceName, data, out var xamlItem))
                    {
                        yield return xamlItem;
                        yield break;
                    }
                }
            }

            if (!_options.CreateResX && fileName.EndsWith(".resources", StringComparison.OrdinalIgnoreCase))
            {
                var destination = Path.Combine(TargetDirectory, fileName);
                var directory = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);
                if (entryStream.CanSeek)
                    entryStream.Position = 0;
                using (var file = File.Create(destination))
                    entryStream.CopyTo(file);
                yield return new ProjectItemInfo("EmbeddedResource", fileName).With("LogicalName", resourceName);
                yield break;
            }

            foreach (var item in base.WriteResourceToFile(fileName, resourceName, entryStream))
                yield return item;
        }

        private bool TryWriteXaml(string fileName, string resourceName, byte[] data, out ProjectItemInfo item)
        {
            item = default;
            if (_options.BamlDecompiler is null)
                return false;
            ProjectExportBamlResult? result;
            try
            {
                result = _options.BamlDecompiler(_assembly, resourceName, Path.GetFileName(fileName), data, _cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _warnings.Add($"Could not decompile BAML '{resourceName}': {ex.Message}. The raw resource was kept.");
                return false;
            }
            if (result is null || result.Error is not null || string.IsNullOrEmpty(result.Xaml))
            {
                var reason = result?.Error ?? "no XAML was produced";
                _warnings.Add($"Could not decompile BAML '{resourceName}': {reason}. The raw resource was kept.");
                return false;
            }

            var xamlFileName = Path.ChangeExtension(fileName, ".xaml");
            var destination = Path.Combine(TargetDirectory, xamlFileName);
            var directory = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            File.WriteAllText(destination, result.Xaml);

            if (result.ReferencedAssemblies is not null)
            {
                foreach (var reference in result.ReferencedAssemblies)
                {
                    if (!string.IsNullOrWhiteSpace(reference))
                        _extraReferences.Add(reference);
                }
            }

            var isApplication = LooksLikeApplicationXaml(result.Xaml);
            var itemType = isApplication ? "ApplicationDefinition" : "Page";
            item = new ProjectItemInfo(itemType, xamlFileName)
                .With("SubType", "Designer")
                .With("Generator", "MSBuild:Compile");
            return true;
        }

        private static bool LooksLikeApplicationXaml(string xaml)
        {
            var trimmed = xaml.TrimStart();
            return trimmed.StartsWith("<Application", StringComparison.Ordinal) ||
                   trimmed.Contains("<Application ", StringComparison.Ordinal) ||
                   trimmed.Contains("<Application>", StringComparison.Ordinal);
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // best effort
            }
        }
    }
}
