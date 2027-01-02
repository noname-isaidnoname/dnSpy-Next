using dnlib.DotNet;
using IAssemblyResolver = ICSharpCode.Decompiler.Metadata.IAssemblyResolver;
using System.Diagnostics;
using System.Text;
using System.Xml.Linq;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.ProjectDecompiler;
using ICSharpCode.Decompiler.CSharp.Syntax;
using ICSharpCode.Decompiler.CSharp.Transforms;
using ICSharpCode.Decompiler.DebugInfo;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;
using DnResource = dnlib.DotNet.Resource;
using System.Globalization;

namespace DnSpy.Core;

/// <summary>Exports a loaded assembly as a decompiled C# or Visual Basic project on disk.</summary>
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
                var classifier = new SharedFrameworkClassifier(resolver, options.UserGacPaths);
                IProjectFileWriter writer = options.UseSdkStyleProjectFormat
                    ? ProjectFileWriterSdkStyle.Default
                    : new LegacyProjectFileWriter(options.ProjectVersion, rootNamespace, dontReferenceStdLib: options.DontReferenceStdLib);
                var moduleWarnings = new List<string>();
                var extraReferences = new List<string>();
                var resourceMetadata = new ProjectResourceMetadata();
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
                    exportModule,
                    options,
                    settings,
                    resolver,
                    writer,
                    classifier,
                    projectGuid,
                    rootNamespace,
                    moduleWarnings,
                    extraReferences,
                    resourceMetadata,
                    progressIndicator,
                    cancellationToken)
                {
                    MaxDegreeOfParallelism = options.NumberOfThreads <= 0 ? Environment.ProcessorCount : options.NumberOfThreads,
                };

                var inMemoryImage = assembly.GetInMemoryModuleBytes(exportModule);
                using var peFile = inMemoryImage is null
                    ? new PEFile(modulePath)
                    : new PEFile(modulePath, new MemoryStream(inMemoryImage), System.Reflection.PortableExecutable.PEStreamOptions.PrefetchEntireImage);

                decompiler.DecompileProject(peFile, projectDirectory, cancellationToken);

                ProjectExportPostProcessor.Apply(
                    assembly,
                    exportModule,
                    options,
                    projectDirectory,
                    projectFilePath,
                    rootNamespace,
                    resourceMetadata,
                    moduleWarnings,
                    cancellationToken);

                if (options.Language == ProjectExportLanguage.VisualBasic)
                    projectFilePath = Path.ChangeExtension(projectFilePath, ".vbproj");

                foreach (var reference in resourceMetadata.BamlReferencedAssemblies)
                {
                    if (!string.IsNullOrWhiteSpace(reference))
                        extraReferences.Add(reference);
                }

                var module = new ExportedModuleProject(
                    assembly,
                    assemblyName,
                    projectDirectory,
                    projectFilePath,
                    projectGuid,
                    rootNamespace,
                    platform,
                    options.Language);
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
                    addNullable: options.Language == ProjectExportLanguage.CSharp);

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
                if (options.Language == ProjectExportLanguage.VisualBasic)
                    ProjectExportPostProcessor.UpdateSolutionForLanguage(solutionPath, exported);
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
            return Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
                .Concat(Directory.EnumerateFiles(directory, "*.vb", SearchOption.AllDirectories))
                .Count();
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

    private static DecompilerSettings CreateSettings(ProjectExportOptions options)
    {
        var preferences = options.Preferences ?? new DecompilerPreferences();
        var settings = DecompilerService.CreateSettings(preferences);
        settings.ThrowOnAssemblyResolveErrors = false;
        settings.UseDebugSymbols = options.IncludeDebugInfo && preferences.UseDebugSymbols;
        settings.UseSdkStyleProjectFormat = options.UseSdkStyleProjectFormat;
        settings.CSharpFormattingOptions.IndentationString = string.IsNullOrEmpty(preferences.IndentationString) ? "\t" : preferences.IndentationString;
        return settings;
    }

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
        private readonly string[] _userGacPaths;

        public SharedFrameworkClassifier(UniversalAssemblyResolver resolver, IReadOnlyList<string>? userGacPaths = null)
        {
            _resolver = resolver;
            _userGacPaths = (userGacPaths ?? Array.Empty<string>())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p =>
                {
                    try { return Path.GetFullPath(p); }
                    catch { return p; }
                })
                .ToArray();
        }

        public override bool IsSharedAssembly(IAssemblyReference reference, out string runtimePack)
        {
            var result = _resolver.IsSharedAssembly(reference, out var pack);
            runtimePack = pack ?? string.Empty;
            return result;
        }

        public override bool IsGacAssembly(IAssemblyReference reference)
        {
            if (base.IsGacAssembly(reference))
                return true;
            if (_userGacPaths.Length == 0)
                return false;
            try
            {
                var resolved = _resolver.Resolve(reference);
                var fileName = resolved?.FileName;
                if (string.IsNullOrEmpty(fileName))
                    return false;
                var fullPath = Path.GetFullPath(fileName);
                foreach (var dir in _userGacPaths)
                {
                    var prefix = dir.EndsWith(Path.DirectorySeparatorChar) ? dir : dir + Path.DirectorySeparatorChar;
                    if (fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
            {
                // Unresolved references are not user GAC references; the writer emits them without a HintPath.
                return false;
            }
            return false;
        }
    }

    private sealed class ResourceSkippingProjectDecompiler : WholeProjectDecompiler
    {
        public ResourceSkippingProjectDecompiler(
            DecompilerSettings settings,
            ICSharpCode.Decompiler.Metadata.IAssemblyResolver assemblyResolver,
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

    /// <summary>Runs the shared dnSpy AST post-processing (hex literals, qualification, etc.) on project sources.</summary>
    private sealed class DecompilerPreferencesAstTransform : IAstTransform
    {
        private readonly DecompilerPreferences _preferences;
        private readonly DecompilerSettings _settings;

        public DecompilerPreferencesAstTransform(DecompilerPreferences preferences, DecompilerSettings settings)
        {
            _preferences = preferences;
            _settings = settings;
        }

        public void Run(AstNode rootNode, TransformContext context)
        {
            for (var node = rootNode; node is not null; node = node.Parent)
            {
                if (node is SyntaxTree tree)
                {
                    DecompilerAstPostProcessor.Apply(tree, _preferences, _settings);
                    return;
                }
            }
        }
    }

    /// <summary>
    /// WholeProjectDecompiler subclass exposing project GUID control, optional resource/BAML
    /// handling and warning collection.
    /// </summary>

    /// <summary>
    /// WholeProjectDecompiler subclass exposing project GUID control, optional resource/BAML
    /// handling and warning collection.
    /// </summary>
    private sealed class OptionsProjectDecompiler : WholeProjectDecompiler
    {
        private readonly LoadedAssembly _assembly;
        private readonly ModuleDef _exportModule;
        private readonly ProjectExportOptions _options;
        private readonly DecompilerSettings _settings;
        private readonly string _rootNamespace;
        private readonly List<string> _warnings;
        private readonly List<string> _extraReferences;
        private readonly ProjectResourceMetadata _resourceMetadata;
        private readonly CancellationToken _cancellationToken;

        public OptionsProjectDecompiler(
            LoadedAssembly assembly,
            ModuleDef exportModule,
            ProjectExportOptions options,
            DecompilerSettings settings,
            ICSharpCode.Decompiler.Metadata.IAssemblyResolver assemblyResolver,
            IProjectFileWriter projectWriter,
            IAssemblyReferenceClassifier assemblyReferenceClassifier,
            Guid projectGuid,
            string rootNamespace,
            List<string> warnings,
            List<string> extraReferences,
            ProjectResourceMetadata resourceMetadata,
            IProgress<DecompilationProgress>? progressIndicator,
            CancellationToken cancellationToken)
            : base(settings, projectGuid, assemblyResolver, projectWriter, assemblyReferenceClassifier, debugInfoProvider: null)
        {
            _assembly = assembly;
            _exportModule = exportModule;
            _options = options;
            _settings = settings;
            _rootNamespace = rootNamespace;
            _warnings = warnings;
            _extraReferences = extraReferences;
            _resourceMetadata = resourceMetadata;
            _cancellationToken = cancellationToken;
            ProgressIndicator = progressIndicator;
        }

        protected override CSharpDecompiler CreateDecompiler(DecompilerTypeSystem ts)
        {
            var decompiler = base.CreateDecompiler(ts);
            var preferences = _options.Preferences ?? new DecompilerPreferences();
            DecompilerService.ConfigureDecompiler(decompiler, preferences);
            if (_options.Language == ProjectExportLanguage.CSharp)
                decompiler.AstTransforms.Add(new DecompilerPreferencesAstTransform(preferences, _settings));
            return decompiler;
        }

        protected override IEnumerable<ProjectItemInfo> WriteResourceFilesInProject(MetadataFile module)
        {
            var srcModule = _exportModule;
            var projectDir = Path.GetFullPath(TargetDirectory);
            var filenameCreator = new ProjectFilenameCreator(projectDir, _rootNamespace);
            var nameCreator = new ProjectResourceNameCreator(srcModule, filenameCreator);
            if (!_options.UnpackResources)
            {
                // Baseline keeps embedded resources even when unpacking is disabled: they are
                // written as raw files and included as EmbeddedResource items.
                foreach (var resource in srcModule.Resources.OrderBy(r => r.Name?.String, StringComparer.OrdinalIgnoreCase).ToList())
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                    if (resource is not EmbeddedResource embedded)
                        continue;
                    byte[] bytes;
                    try
                    {
                        bytes = embedded.CreateReader().ToArray();
                    }
                    catch (Exception ex)
                    {
                        _warnings.Add($"Could not read resource '{resource.Name}': {ex.Message}");
                        continue;
                    }
                    var name = resource.Name?.String ?? "resource";
                    foreach (var item in WriteRawEmbedded(nameCreator, name, bytes, resource))
                        yield return item;
                }
                yield break;
            }
            var splashName = ProjectNetUtils.GetSplashScreenImageName(srcModule);
            var satellites = FindSatelliteModules(_assembly, _exportModule);

            try
            {
                foreach (var resource in srcModule.Resources.OrderBy(r => r.Name?.String, StringComparer.OrdinalIgnoreCase).ToList())
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                    if (resource is not EmbeddedResource embedded)
                        continue;
                    byte[] bytes;
                    try
                    {
                        bytes = embedded.CreateReader().ToArray();
                    }
                    catch (Exception ex)
                    {
                        _warnings.Add($"Could not read resource '{resource.Name}': {ex.Message}");
                        continue;
                    }
                    var name = resource.Name?.String ?? "resource";

                    var isContainerName = name.EndsWith(".resources", StringComparison.OrdinalIgnoreCase);
                    var isContainer = ResourceElementCodec.IsResourcesContainer(bytes);
                    if (isContainerName && !isContainer)
                    {
                        _warnings.Add($"Resource '{name}' is not a valid .resources container; raw bytes were exported.");
                        foreach (var item in WriteRawEmbedded(nameCreator, name, bytes, resource))
                            yield return item;
                        continue;
                    }
                    if (isContainer)
                    {
                        var read = ResourceElementCodec.Read(srcModule, bytes, name);
                        if (!read.Success || read.Set is null)
                        {
                            _warnings.Add($"Resource '{name}' could not be parsed as .resources ({read.Error}); raw bytes were exported.");
                            foreach (var item in WriteRawEmbedded(nameCreator, name, bytes, resource))
                                yield return item;
                            continue;
                        }

                        if (IsXamlResource(srcModule, name))
                        {
                            foreach (var item in WriteXamlResources(nameCreator, name, read, splashName, projectDir))
                                yield return item;
                            continue;
                        }

                        if (_options.CreateResX)
                        {
                            var resxPath = nameCreator.GetResxFilename(name, out var typeFullName);
                            var writeResult = ResXResourceFileWriter.Write(resxPath, srcModule, read.Set);
                            if (!writeResult.Success)
                            {
                                _warnings.Add($"Could not create .resx for '{name}': {writeResult.Error}; raw bytes were exported.");
                                foreach (var item in WriteRawEmbedded(nameCreator, name, bytes, resource))
                                    yield return item;
                                continue;
                            }
                            var rel = ToRelative(projectDir, resxPath);
                            _resourceMetadata.ResxMappings.Add(new ResxExportMapping(rel, typeFullName, name, false));
                            yield return new ProjectItemInfo("EmbeddedResource", rel)
                                .With("LogicalName", name);

                            foreach (var satItem in WriteSatelliteResources(satellites, srcModule, name, resxPath, resxPath, projectDir))
                                yield return satItem;
                            continue;
                        }
                    }

                    if (_options.DecompileXaml && name.EndsWith(".baml", StringComparison.OrdinalIgnoreCase))
                    {
                        if (TryWriteStandaloneBaml(nameCreator, name, bytes, projectDir, out var bamlItems))
                        {
                            foreach (var item in bamlItems)
                                yield return item;
                            continue;
                        }
                    }

                    foreach (var item in WriteRawEmbedded(nameCreator, name, bytes, resource))
                        yield return item;
                }
            }
            finally
            {
                foreach (var (_, satModule) in satellites)
                    satModule.Dispose();
            }
        }

        private IEnumerable<ProjectItemInfo> WriteRawEmbedded(ProjectResourceNameCreator nameCreator, string resourceName, byte[] bytes, DnResource resource)
        {
            var path = nameCreator.GetResourceFilename(resourceName);
            WriteFile(path, bytes);
            var rel = ToRelative(Path.GetFullPath(TargetDirectory), path);
            yield return new ProjectItemInfo("EmbeddedResource", rel).With("LogicalName", resourceName);
        }

        private bool IsXamlResource(ModuleDef module, string name)
        {
            var asm = module.Assembly;
            if (asm is null || !module.IsManifestModule)
                return false;
            var culture = UTF8String.IsNullOrEmpty(asm.Culture) ? string.Empty : "." + asm.Culture;
            if (!StringComparer.OrdinalIgnoreCase.Equals(asm.Name + ".g" + culture + ".resources", name))
                return false;
            return true;
        }

        private IEnumerable<ProjectItemInfo> WriteXamlResources(ProjectResourceNameCreator nameCreator, string containerName,
            ResourceElementReadResult read, string? splashName, string projectDir)
        {
            foreach (var element in read.Elements)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                if (element.Type is not (ResourceElementType.ByteArray or ResourceElementType.Stream))
                    continue;
                var data = element.Data ?? Array.Empty<byte>();
                var rsrcName = Uri.UnescapeDataString(element.Name ?? string.Empty);

                if (_options.DecompileXaml && rsrcName.EndsWith(".baml", StringComparison.OrdinalIgnoreCase))
                {
                    if (_options.BamlDecompiler is null)
                    {
                        _warnings.Add($"BAML decompiler is not available; resource '{rsrcName}' was exported as raw BAML.");
                    }
                    else
                    {
                        ProjectExportBamlResult? result = null;
                        try
                        {
                            result = _options.BamlDecompiler(_assembly, containerName, element.Name, data, _cancellationToken);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            _warnings.Add($"Could not decompile BAML '{rsrcName}': {ex.Message}. The raw resource was kept.");
                        }
                        if (result is { Error: null, Xaml: { Length: > 0 } })
                        {
                            var xamlPath = nameCreator.GetBamlResourceName(rsrcName, result.TypeName, out var typeFullName);
                            WriteFile(xamlPath, System.Text.Encoding.UTF8.GetBytes(result.Xaml!));
                            var rel = ToRelative(projectDir, xamlPath);
                            _resourceMetadata.XamlFiles.Add(rel);
                            var isApp = LooksLikeApplicationXaml(result.Xaml!);
                            if (!string.IsNullOrEmpty(typeFullName))
                                _resourceMetadata.BamlMappings.Add(new BamlExportMapping(typeFullName, rel, isApp));
                            if (result.ReferencedAssemblies is not null)
                            {
                                foreach (var reference in result.ReferencedAssemblies)
                                {
                                    if (!string.IsNullOrWhiteSpace(reference))
                                        _resourceMetadata.BamlReferencedAssemblies.Add(reference);
                                }
                            }
                            yield return new ProjectItemInfo(isApp ? "ApplicationDefinition" : "Page", rel)
                                .With("SubType", "Designer")
                                .With("Generator", "MSBuild:Compile");
                            continue;
                        }
                        if (result?.Error is not null)
                            _warnings.Add($"Could not decompile BAML '{rsrcName}': {result.Error}. The raw resource was kept.");
                    }
                }

                if (splashName is not null && StringComparer.InvariantCultureIgnoreCase.Equals(splashName, element.Name))
                {
                    var splashPath = nameCreator.GetXamlResourceFilename(rsrcName);
                    WriteFile(splashPath, data);
                    var splashRel = ToRelative(projectDir, splashPath);
                    _resourceMetadata.SplashFiles.Add(splashRel);
                    yield return new ProjectItemInfo("SplashScreen", splashRel);
                }
                else
                {
                    var path = nameCreator.GetXamlResourceFilename(rsrcName);
                    WriteFile(path, data);
                    yield return new ProjectItemInfo("Resource", ToRelative(projectDir, path));
                }
            }
        }

        private bool TryWriteStandaloneBaml(ProjectResourceNameCreator nameCreator, string resourceName, byte[] bytes, string projectDir,
            out List<ProjectItemInfo> items)
        {
            items = new List<ProjectItemInfo>();
            if (_options.BamlDecompiler is null)
            {
                _warnings.Add($"BAML decompiler is not available; resource '{resourceName}' was exported as raw BAML.");
                return false;
            }
            ProjectExportBamlResult? result;
            try
            {
                result = _options.BamlDecompiler(_assembly, resourceName, Path.GetFileName(resourceName), bytes, _cancellationToken);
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
            var xamlPath = nameCreator.GetBamlResourceName(Path.GetFileName(resourceName), result.TypeName, out var typeFullName);
            WriteFile(xamlPath, System.Text.Encoding.UTF8.GetBytes(result.Xaml!));
            var rel = ToRelative(projectDir, xamlPath);
            _resourceMetadata.XamlFiles.Add(rel);
            var isApp = LooksLikeApplicationXaml(result.Xaml!);
            if (!string.IsNullOrEmpty(typeFullName))
                _resourceMetadata.BamlMappings.Add(new BamlExportMapping(typeFullName, rel, isApp));
            if (result.ReferencedAssemblies is not null)
            {
                foreach (var reference in result.ReferencedAssemblies)
                {
                    if (!string.IsNullOrWhiteSpace(reference))
                        _resourceMetadata.BamlReferencedAssemblies.Add(reference);
                }
            }
            items.Add(new ProjectItemInfo(isApp ? "ApplicationDefinition" : "Page", rel)
                .With("SubType", "Designer")
                .With("Generator", "MSBuild:Compile"));
            return true;
        }

        private IEnumerable<ProjectItemInfo> WriteSatelliteResources(
            List<(string Culture, ModuleDefMD Module)> satellites,
            ModuleDef mainModule,
            string resourceName,
            string mainResxPath,
            string unused,
            string projectDir)
        {
            if (satellites.Count == 0)
                yield break;
            var ext = Path.GetExtension(resourceName);
            var baseName = string.IsNullOrEmpty(ext) ? resourceName : resourceName[..^ext.Length];
            foreach (var (culture, satModule) in satellites)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                var satResourceName = baseName + "." + culture + ext;
                var satResource = satModule.Resources.OfType<EmbeddedResource>()
                    .FirstOrDefault(r => StringComparer.Ordinal.Equals(r.Name?.String, satResourceName)) ??
                    satModule.Resources.OfType<EmbeddedResource>()
                        .FirstOrDefault(r => StringComparer.OrdinalIgnoreCase.Equals(r.Name?.String, satResourceName));
                if (satResource is null)
                    continue;
                byte[] satBytes;
                try { satBytes = satResource.CreateReader().ToArray(); }
                catch { continue; }
                var read = ResourceElementCodec.Read(satModule, satBytes, satResourceName);
                if (!read.Success || read.Set is null)
                {
                    _warnings.Add($"Satellite resource '{satResourceName}' is not a valid .resources container; skipped.");
                    continue;
                }
                var dir = Path.GetDirectoryName(mainResxPath) ?? projectDir;
                var resxBase = Path.GetFileNameWithoutExtension(mainResxPath);
                var satPath = Path.Combine(dir, resxBase + "." + culture + ".resx");
                var writeResult = ResXResourceFileWriter.Write(satPath, satModule, read.Set);
                if (!writeResult.Success)
                {
                    _warnings.Add($"Could not write satellite .resx for '{satResourceName}': {writeResult.Error}");
                    continue;
                }
                var rel = ToRelative(projectDir, satPath);
                _resourceMetadata.ResxMappings.Add(new ResxExportMapping(rel, string.Empty, satResourceName, true));
                yield return new ProjectItemInfo("EmbeddedResource", rel).With("LogicalName", satResourceName);
            }
        }

        private static List<(string Culture, ModuleDefMD Module)> FindSatelliteModules(LoadedAssembly assembly, ModuleDef module)
        {
            var result = new List<(string Culture, ModuleDefMD Module)>();
            var asm = module.Assembly;
            if (asm?.Name is null)
                return result;
            var modulePath = module == assembly.Module ? assembly.Path : assembly.GetModulePath(module);
            var baseDir = Path.GetDirectoryName(modulePath);
            if (string.IsNullOrEmpty(baseDir) || !Directory.Exists(baseDir))
                return result;
            var assemblyName = asm.Name.String;
            var expectedName = assemblyName + ".resources";
            HashSet<string>? cultures = null;
            try
            {
                cultures = new HashSet<string>(CultureInfo.GetCultures(CultureTypes.AllCultures)
                    .Where(c => !string.IsNullOrEmpty(c.Name)).Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
            }
            catch
            {
                // Fall back to per-directory CultureInfo parsing.
            }
            IEnumerable<string> dirs;
            try { dirs = Directory.EnumerateDirectories(baseDir); }
            catch { return result; }
            foreach (var dir in dirs)
            {
                var culture = Path.GetFileName(dir);
                if (string.IsNullOrEmpty(culture))
                    continue;
                if (cultures is not null && !cultures.Contains(culture))
                    continue;
                var candidates = new[]
                {
                    Path.Combine(dir, expectedName + ".dll"),
                    Path.Combine(dir, assemblyName, expectedName + ".dll"),
                };
                foreach (var candidate in candidates)
                {
                    if (!File.Exists(candidate))
                        continue;
                    try
                    {
                        var mod = ModuleDefMD.Load(candidate, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
                        if (mod.Assembly is not null &&
                            string.Equals(mod.Assembly.Name?.String, expectedName, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(mod.Assembly.Culture?.String, culture, StringComparison.OrdinalIgnoreCase))
                        {
                            result.Add((culture, mod));
                        }
                        else
                        {
                            mod.Dispose();
                        }
                    }
                    catch
                    {
                        // Ignore unreadable satellite assemblies.
                    }
                    break;
                }
            }
            return result;
        }

        private static void WriteFile(string path, byte[] bytes)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllBytes(path, bytes);
        }

        private static string ToRelative(string baseDir, string path)
        {
            return Path.GetRelativePath(baseDir, path).Replace('\\', '/');
        }

        private static bool LooksLikeApplicationXaml(string xaml)
        {
            var trimmed = xaml.TrimStart();
            return trimmed.StartsWith("<Application", StringComparison.Ordinal) ||
                   trimmed.Contains("<Application ", StringComparison.Ordinal) ||
                   trimmed.Contains("<Application>", StringComparison.Ordinal);
        }

        protected override IEnumerable<ProjectItemInfo> WriteResourceToFile(string fileName, string resourceName, Stream entryStream)
        {
            // Unused: WriteResourceFilesInProject handles every resource itself.
            yield break;
        }
    }
}
