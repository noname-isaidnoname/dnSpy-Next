using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using DnSpy.Extensions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.CSharp.Scripting.Hosting;
using Microsoft.CodeAnalysis.Scripting;
using Microsoft.CodeAnalysis.Scripting.Hosting;
using Microsoft.CodeAnalysis.VisualBasic;

namespace DnSpy.Extension.Scripting;

/// <summary>
/// Stateful C#/VB Interactive session powered by Roslyn scripting. Supports globals/Print/streaming,
/// per-execution cancellation, .rsp config loading, #r/#load search paths and complete-submission checks.
/// </summary>
public sealed class ScriptingSession : IScriptingSession
{
    public const string CSharpLanguage = "C#";
    public const string VisualBasicLanguage = "VB";

    internal static readonly IReadOnlyList<string> DefaultCSharpImports =
    [
        "System",
        "System.Linq",
        "System.Collections.Generic",
        "System.Threading",
        "System.Threading.Tasks",
        "System.IO",
        "System.Text",
        "System.Text.RegularExpressions",
        "System.Reflection",
    ];

    internal static readonly IReadOnlyList<string> DefaultVisualBasicImports =
    [
        "System",
        "System.Collections",
        "System.Collections.Generic",
        "System.Linq",
        "System.Threading",
        "System.Threading.Tasks",
        "System.IO",
        "System.Text",
        "System.Text.RegularExpressions",
    ];

    private readonly string _language;
    private readonly IExtensionHost? _host;
    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _execGate = new(1, 1);
    private readonly HashSet<string> _stateReferencePaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _stateImports = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _stateSearchPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CachedReference> _referenceCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly AsyncLocal<OutputCollector?> _asyncCollector = new();

    private ScriptState<object>? _state;
    private ScriptGlobals? _globals;
    private VisualBasicCompilation? _vbCompilation;
    private object?[] _vbSubmissions = Array.Empty<object?>();
    private int _vbSubmissionIndex;
    private List<MetadataReference> _vbBaseReferences = new();
    private List<string> _vbBaseImports = new();
    private List<string> _vbSearchPaths = new();
    private static readonly MethodInfo s_createVbScriptCompilation =
        typeof(VisualBasicCompilation).GetMethod("CreateScriptCompilation", BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly Lazy<byte[]?> s_vbBridgeImage = new(BuildVbGlobalsBridge, isThreadSafe: true);
    private const string VbGlobalsNamespace = "DnSpyVbGlobals";
    private CancellationTokenSource? _currentCts;
    private bool _initialized;
    private int _generation;
    private bool _pendingLoadConfig = true;
    private ScriptExecutionResult? _lastResult;
    private readonly List<ScriptTextRun> _historyOutput = new();

    public ScriptingSession(string language = CSharpLanguage, IExtensionHost? host = null)
    {
        _language = NormalizeLanguage(language);
        _host = host;
    }

    public string Language => _language;
    public string Logo
    {
        get
        {
            try
            {
                var assembly = IsVisualBasic
                    ? typeof(Microsoft.CodeAnalysis.VisualBasic.VisualBasicCompilation).Assembly
                    : typeof(Microsoft.CodeAnalysis.CSharp.CSharpCompilation).Assembly;
                var version = System.Diagnostics.FileVersionInfo.GetVersionInfo(assembly.Location).FileVersion;
                if (string.IsNullOrWhiteSpace(version))
                    version = assembly.GetName().Version?.ToString() ?? "";
                return IsVisualBasic
                    ? $"Microsoft (R) Roslyn Visual Basic Compiler version {version}"
                    : $"Microsoft (R) Roslyn C# Compiler version {version}";
            }
            catch
            {
                return IsVisualBasic ? "Microsoft (R) Roslyn Visual Basic Compiler" : "Microsoft (R) Roslyn C# Compiler";
            }
        }
    }
    public bool HasState { get { lock (_stateLock) return _state is not null || _vbCompilation is not null; } }
    public IReadOnlyList<ScriptTextRun> HistoryOutput { get { lock (_historyOutput) return _historyOutput.ToArray(); } }
    public event EventHandler<ScriptOutputChunk>? OutputReceived;
    public ScriptGlobals? Globals => _globals;

    public static string NormalizeLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
            return CSharpLanguage;
        return language.Trim().ToLowerInvariant() switch
        {
            "vb" or "visualbasic" or "visual basic" or "visual basic .net" or "vb.net" => VisualBasicLanguage,
            _ => CSharpLanguage,
        };
    }

    private bool IsVisualBasic => _language == VisualBasicLanguage;
    private string ResponseFileName => IsVisualBasic ? "VisualBasicInteractive.rsp" : "CSharpInteractive.rsp";
    private string CodeFileName => IsVisualBasic ? "Submission.vbx" : "Submission.csx";

    public async Task<ScriptExecutionResult> ExecuteAsync(string code, ScriptExecutionOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(code);
        options ??= new ScriptExecutionOptions();

        await _execGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ExecuteCoreAsync(code, options, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _execGate.Release();
        }
    }

    private async Task<ScriptExecutionResult> ExecuteCoreAsync(string code, ScriptExecutionOptions options, CancellationToken cancellationToken)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var collector = new OutputCollector(this, options.OnOutput);
        _asyncCollector.Value = collector;

        var generation = Volatile.Read(ref _generation);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var previousCts = Interlocked.Exchange(ref _currentCts, linked);
        try { previousCts?.Cancel(); } catch { }

        var warnings = new List<string>();
        var returnValues = new List<string>();
        string? error = null;
        var cancelled = false;
        try
        {
            collector.Reset();
            if (!EnsureGlobals(collector))
                throw new InvalidOperationException("Scripting session is not initialized.");

            if (!await EnsureInitializedAsync(options, collector, warnings, linked.Token, generation).ConfigureAwait(false))
                throw new OperationCanceledException(linked.Token);

            var normalized = NormalizeDirectives(code, options);
            using var consoleCapture = EnterConsoleCapture(collector);
            {
                if (IsVisualBasic)
                {
                    var vbCode = ExtractVbReferences(normalized, options, out var vbExtraRefs);
                    var vbOptions = options;
                    if (vbExtraRefs.Count > 0)
                    {
                        vbOptions = new ScriptExecutionOptions
                        {
                            ReferencePaths = options.ReferencePaths.Concat(vbExtraRefs).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                            Imports = options.Imports,
                            SearchDirectories = options.SearchDirectories,
                            LoadConfig = options.LoadConfig,
                            IncludeStateMachine = options.IncludeStateMachine,
                            OnOutput = options.OnOutput,
                            WorkingDirectory = options.WorkingDirectory,
                        };
                    }
                    var vbResult = await ExecuteVisualBasicCoreAsync(vbCode, vbOptions, collector, linked.Token, generation).ConfigureAwait(false);
                    if (vbResult.Cancelled)
                        cancelled = true;
                    else if (vbResult.Error is not null)
                        error = vbResult.Error.Message;
                    if (vbResult.ReturnValue is not null)
                    {
                        var formatted = _globals!.FormatValue(vbResult.ReturnValue, _globals.PrintOptions);
                        returnValues.Add(formatted);
                        collector.Append("return: " + formatted, ScriptColorKind.Accent, isError: false);
                        collector.Append("\n", ScriptColorKind.Text, isError: false);
                    }
                }
                else
                {
                    var scriptOptions = BuildOptions(options, warnings, forContinuation: _state is not null);
                    ScriptState<object> nextState;
                    if (_state is null)
                    {
                        var empty = await CreateAndRunAsync(string.Empty, scriptOptions, _globals!, linked.Token).ConfigureAwait(false);
                        nextState = await empty.ContinueWithAsync<object>(normalized, scriptOptions, linked.Token).ConfigureAwait(false);
                    }
                    else
                    {
                        nextState = await _state.ContinueWithAsync<object>(normalized, scriptOptions, linked.Token).ConfigureAwait(false);
                    }

                    if (generation == Volatile.Read(ref _generation) && !linked.IsCancellationRequested)
                    {
                        lock (_stateLock)
                            _state = nextState;
                        RememberStateOptions(options, scriptOptions);
                        var returnValue = nextState.ReturnValue;
                        if (returnValue is not null)
                        {
                            var formatted = _globals!.FormatValue(returnValue, _globals.PrintOptions);
                            returnValues.Add(formatted);
                            collector.Append("return: " + formatted, ScriptColorKind.Accent, isError: false);
                            collector.Append("\n", ScriptColorKind.Text, isError: false);
                        }
                    }
                    else if (linked.IsCancellationRequested)
                    {
                        cancelled = true;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            cancelled = true;
        }
        catch (CompilationErrorException ex)
        {
            error = FormatDiagnostics(ex.Diagnostics);
            collector.Append(error, ScriptColorKind.Error, isError: true);
            collector.Append("\n", ScriptColorKind.Error, isError: true);
        }
        catch (Exception ex)
        {
            error = FormatException(ex);
            collector.Append(error, ScriptColorKind.Error, isError: true);
            collector.Append("\n", ScriptColorKind.Error, isError: true);
        }
        finally
        {
            if (ReferenceEquals(Interlocked.CompareExchange(ref _currentCts, null, linked), linked))
            {
                // we cleared our own CTS
            }
            stopwatch.Stop();
            _asyncCollector.Value = null;
        }
        var finalResult = new ScriptExecutionResult(
            Success: error is null && !cancelled,
            Output: collector.BuildOutputString(includeErrors: false),
            Error: cancelled && error is null ? "Cancelled." : error,
            Elapsed: stopwatch.Elapsed,
            ReturnValues: returnValues,
            OutputRuns: collector.OutputRuns,
            ErrorRuns: collector.ErrorRuns,
            Cancelled: cancelled);
        lock (_historyOutput)
        {
            _historyOutput.AddRange(collector.OutputRuns);
            _historyOutput.AddRange(collector.ErrorRuns);
        }
        _lastResult = finalResult;
        return finalResult;
    }

    private bool EnsureGlobals(OutputCollector collector)
    {
        _globals ??= new ScriptGlobals(
            _host,
            (text, color, isError) =>
            {
                var target = _asyncCollector.Value;
                if (target is not null)
                    target.Append(text, color, isError);
                else
                    collector.Append(text, color, isError);
            },
            () => _currentCts?.Token ?? CancellationToken.None);
        _globals.ValueFormatter = (value, options) => FormatWithCSharp(value, options);
        _globals.ExceptionFormatter = ex => FormatExceptionWithCSharp(ex);
        return true;
    }

    private async Task<bool> EnsureInitializedAsync(ScriptExecutionOptions options, OutputCollector collector, List<string> warnings, CancellationToken cancellationToken, int generation)
    {
        if (_initialized && (IsVisualBasic ? _vbCompilation is not null : _state is not null))
            return true;
        if (!_pendingLoadConfig && _state is null)
        {
            // reset(noconfig) still needs a fresh state with caller references
        }

        var loadConfig = _pendingLoadConfig && options.LoadConfig;
        var searchPaths = BuildSearchDirectories(options);
        var references = new List<string>();
        var imports = new List<string>(IsVisualBasic ? DefaultVisualBasicImports : DefaultCSharpImports);
        var libPaths = new List<string>();
        var loadPaths = new List<string>();

        AddDefaultRuntimeReferences(references);
        foreach (var path in options.ReferencePaths)
            if (!string.IsNullOrWhiteSpace(path))
                references.Add(path);
        foreach (var import in options.Imports)
            if (!string.IsNullOrWhiteSpace(import))
                imports.Add(import);

        if (loadConfig)
        {
            var rspFile = FindResponseFile(options);
            if (rspFile is not null)
            {
                collector.Append($"Loading context from {Path.GetFileName(rspFile)}", ScriptColorKind.Muted, isError: false);
                collector.Append("\n", ScriptColorKind.Text, isError: false);
                var rspDir = Path.GetDirectoryName(rspFile) ?? Environment.CurrentDirectory;
                var allSearch = new List<string> { rspDir };
                allSearch.AddRange(searchPaths);
                foreach (var (command, arguments) in ResponseFileReader.Read(rspFile))
                {
                    switch (command.ToLowerInvariant())
                    {
                        case "r":
                        case "reference":
                            foreach (var raw in RespFileUtils.GetReferences(arguments))
                            {
                                var resolved = ResolveConfigPath(raw, allSearch, rspDir);
                                if (resolved is not null)
                                    references.Add(resolved);
                                else if (!string.IsNullOrWhiteSpace(raw))
                                    references.Add(raw);
                            }
                            break;
                        case "u":
                        case "using":
                        case "usings":
                        case "import":
                        case "imports":
                            foreach (var import in arguments.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                                if (!string.IsNullOrWhiteSpace(import))
                                    imports.Add(import.Trim());
                            break;
                        case "lib":
                        case "libpath":
                        case "libpaths":
                            libPaths.AddRange(RespFileUtils.GetReferencePaths(arguments));
                            break;
                        case "loadpath":
                        case "loadpaths":
                            loadPaths.AddRange(RespFileUtils.GetReferencePaths(arguments));
                            break;
                    }
                }
            }
        }

        var metadataSearchPaths = libPaths.Concat(searchPaths).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var sourceSearchPaths = loadPaths.Concat(searchPaths).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (IsVisualBasic)
        {
            var uniqueImports = imports.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (!uniqueImports.Contains(VbGlobalsNamespace, StringComparer.OrdinalIgnoreCase))
                uniqueImports.Add(VbGlobalsNamespace);
            _vbBaseImports = uniqueImports;
            _vbSearchPaths = metadataSearchPaths.Concat(sourceSearchPaths).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            _vbBaseReferences = BuildVisualBasicReferences(references, uniqueImports, _vbSearchPaths, warnings);
            lock (_stateLock)
            {
                _initialized = true;
                _vbCompilation = null;
                _vbSubmissionIndex = 0;
                _vbSubmissions = Array.Empty<object?>();
            }
            return true;
        }
        var scriptOptions = BuildOptionsFromLists(references.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), imports.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), metadataSearchPaths, sourceSearchPaths, warnings);

        var state = await CreateAndRunAsync(string.Empty, scriptOptions, _globals!, cancellationToken).ConfigureAwait(false);
        if (generation != Volatile.Read(ref _generation) || cancellationToken.IsCancellationRequested)
            return false;
        lock (_stateLock)
        {
            _state = state;
            _initialized = true;
            foreach (var r in references)
                _stateReferencePaths.Add(r);
            foreach (var i in imports)
                _stateImports.Add(i);
            foreach (var p in metadataSearchPaths.Concat(sourceSearchPaths))
                _stateSearchPaths.Add(p);
        }
        return true;
    }

    private ScriptOptions BuildOptions(ScriptExecutionOptions options, List<string> warnings, bool forContinuation)
    {
        var references = new List<string>();
        if (forContinuation)
        {
            foreach (var path in options.ReferencePaths)
                if (!string.IsNullOrWhiteSpace(path) && !_stateReferencePaths.Contains(path))
                    references.Add(path);
        }
        else
        {
            AddDefaultRuntimeReferences(references);
            references.AddRange(options.ReferencePaths);
        }

        var imports = new List<string>();
        if (!forContinuation && options.Imports.Count > 0)
            imports.AddRange(options.Imports);

        var searchPaths = _stateSearchPaths.Concat(BuildSearchDirectories(options)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return BuildOptionsFromLists(references.Where(p => string.IsNullOrWhiteSpace(p) || !Path.IsPathRooted(p) || File.Exists(p) || _stateReferencePaths.Contains(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), imports, searchPaths, searchPaths, warnings);
    }

    private ScriptOptions BuildOptionsFromLists(List<string> referenceStrings, List<string> imports, List<string> metadataSearchPaths, List<string> sourceSearchPaths, List<string> warnings)
    {
        var metadataReferences = new List<MetadataReference>();
        var nameReferences = new List<string>();
        foreach (var raw in referenceStrings)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            if (Path.IsPathRooted(raw) || raw.Contains(Path.DirectorySeparatorChar) || raw.Contains(Path.AltDirectorySeparatorChar))
            {
                string fullPath;
                try { fullPath = Path.GetFullPath(raw); }
                catch { warnings.Add($"warning: invalid reference path: {raw}"); continue; }
                if (!File.Exists(fullPath))
                {
                    warnings.Add($"warning: reference not found: {raw}");
                    continue;
                }
                if (TryGetReference(fullPath, warnings, out var reference))
                    metadataReferences.Add(reference);
            }
            else
            {
                // Resolve assembly names against explicit search paths first; fall back to resolver by name.
                var resolved = ResolveConfigPath(raw, metadataSearchPaths, null);
                if (resolved is not null && TryGetReference(resolved, warnings, out var reference))
                    metadataReferences.Add(reference);
                else
                    nameReferences.Add(raw);
            }
        }

        var baseDir = AppContext.BaseDirectory;
        var metadataResolver = ScriptMetadataResolver.Default
            .WithBaseDirectory(baseDir)
            .WithSearchPaths(metadataSearchPaths.Concat(new[] { baseDir }).Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase));
        var sourceResolver = ScriptSourceResolver.Default
            .WithBaseDirectory(baseDir)
            .WithSearchPaths(sourceSearchPaths.Concat(new[] { baseDir }).Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase));

        var o = ScriptOptions.Default
            .WithMetadataResolver(metadataResolver)
            .WithSourceResolver(sourceResolver)
            .WithFilePath(CodeFileName);
        if (metadataReferences.Count > 0)
            o = o.AddReferences(metadataReferences);
        if (nameReferences.Count > 0)
            o = o.AddReferences(nameReferences.ToArray());
        var importList = imports.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (importList.Count > 0)
            o = o.AddImports(importList.ToArray());
        return o;
    }

    private async Task<ScriptState<object>> CreateAndRunAsync(string code, ScriptOptions options, ScriptGlobals globals, CancellationToken cancellationToken)
    {
        var script = CSharpScript.Create<object>(code, options, typeof(ScriptGlobals));
        return await script.RunAsync(globals, cancellationToken).ConfigureAwait(false);
    }

    private List<MetadataReference> BuildVisualBasicReferences(List<string> references, List<string> imports, List<string> searchPaths, List<string> warnings)
    {
        var result = new List<MetadataReference>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddPath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;
            try
            {
                var full = Path.GetFullPath(path);
                if (!File.Exists(full) || !seen.Add(full))
                    return;
                if (TryGetReference(full, warnings, out var reference))
                    result.Add(reference);
            }
            catch { }
        }
        foreach (var path in references)
        {
            if (string.IsNullOrWhiteSpace(path))
                continue;
            if (Path.IsPathRooted(path) || path.Contains(Path.DirectorySeparatorChar) || path.Contains(Path.AltDirectorySeparatorChar))
            {
                AddPath(path);
            }
            else
            {
                var resolved = ResolveConfigPath(path, searchPaths, null);
                if (resolved is not null)
                    AddPath(resolved);
            }
        }
        AddPath(typeof(ScriptGlobals).Assembly.Location);
        try
        {
            var bridgeImage = s_vbBridgeImage.Value;
            if (bridgeImage is { Length: > 0 })
                result.Add(MetadataReference.CreateFromImage(bridgeImage));
        }
        catch { }
        return result;
    }

    private sealed record VbExecOutcome(Exception? Error, object? ReturnValue, bool Cancelled);

    private async Task<VbExecOutcome> ExecuteVisualBasicCoreAsync(string code, ScriptExecutionOptions options, OutputCollector collector, CancellationToken cancellationToken, int generation)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var imports = _vbBaseImports.Concat(options.Imports).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (!imports.Contains(VbGlobalsNamespace, StringComparer.OrdinalIgnoreCase))
                imports.Add(VbGlobalsNamespace);
            var extraRefs = new List<string>();
            var warnings = new List<string>();
            foreach (var path in options.ReferencePaths)
                if (!string.IsNullOrWhiteSpace(path))
                    extraRefs.Add(path);
            var refs = _vbBaseReferences.Count > 0
                ? _vbBaseReferences.ToList()
                : BuildVisualBasicReferences(extraRefs, imports, _vbSearchPaths, warnings);
            // include any new references lazily
            foreach (var path in extraRefs)
            {
                try
                {
                    var full = Path.GetFullPath(path);
                    if (File.Exists(full) && refs.All(r => r.Display is null || !string.Equals(r.Display, full, StringComparison.OrdinalIgnoreCase)))
                    {
                        if (TryGetReference(full, warnings, out var r))
                            refs.Add(r);
                    }
                }
                catch { }
            }

            var visualBasicImports = new List<GlobalImport>();
            foreach (var import in imports)
            {
                try { visualBasicImports.Add(GlobalImport.Parse(import)); } catch { }
            }
            var vbOptions = new VisualBasicCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                optimizationLevel: OptimizationLevel.Debug,
                globalImports: visualBasicImports);
            var preprocessed = PreprocessVisualBasic(code);
            var tree = VisualBasicSyntaxTree.ParseText(
                preprocessed,
                new VisualBasicParseOptions(LanguageVersion.Latest, kind: SourceCodeKind.Script));

            VisualBasicCompilation? previous;
            int index;
            lock (_stateLock)
            {
                previous = _vbCompilation;
                index = _vbSubmissionIndex;
            }
            var invokeArgs = new object?[]
            {
                "VbSubmission" + index + "_" + Guid.NewGuid().ToString("N"),
                tree,
                refs,
                vbOptions,
                previous,
                null,
                null,
            };
            var compilation = (VisualBasicCompilation)s_createVbScriptCompilation.Invoke(null, invokeArgs)!;
            var diagnostics = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            if (diagnostics.Count > 0)
            {
                var message = FormatDiagnostics(diagnostics);
                return new VbExecOutcome(new InvalidOperationException(message), null, false);
            }

            using var stream = new MemoryStream();
            var emit = compilation.Emit(stream, cancellationToken: cancellationToken);
            var emitErrors = emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            if (!emit.Success || emitErrors.Count > 0)
            {
                var message = FormatDiagnostics(emitErrors);
                return new VbExecOutcome(new InvalidOperationException(message), null, false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            stream.Position = 0;
            var assembly = System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromStream(stream);
            var scriptType = assembly.GetTypes().FirstOrDefault(t => string.Equals(t.Name, "Script", StringComparison.Ordinal) ||
                string.Equals(t.Name, "VbSubmission" + index + "_" + assembly.GetName().Name, StringComparison.Ordinal))
                ?? assembly.GetTypes().FirstOrDefault(t => t.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(object[]) }, null) is not null);
            if (scriptType is null)
                return new VbExecOutcome(new InvalidOperationException("Visual Basic submission produced no script type."), null, false);

            lock (_stateLock)
            {
                if (_vbSubmissions.Length < index + 1)
                    Array.Resize(ref _vbSubmissions, Math.Max(index + 1, _vbSubmissions.Length * 2 + 4));
            }
            var ctor = scriptType.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(object[]) }, null)!;
            VbScriptGlobals.Current = _globals!;
            var instance = ctor.Invoke(new object?[] { _vbSubmissions });
            var initMethod = scriptType.GetMethod("<Initialize>", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                ?? scriptType.GetMethod("<Factory>", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (initMethod is null)
                return new VbExecOutcome(new InvalidOperationException("Visual Basic submission has no entry method."), null, false);
            object? returnValue = null;
            if (initMethod.IsStatic)
            {
                var submissionArg = new object?[] { _vbSubmissions };
                var resultObj = initMethod.Invoke(null, new object?[] { submissionArg });
                if (resultObj is Task<object> taskObj)
                    returnValue = await taskObj.WaitAsync(cancellationToken).ConfigureAwait(false);
                else if (resultObj is Task task)
                    await task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                var resultObj = initMethod.Invoke(instance, null);
                if (resultObj is Task<object> taskObj)
                    returnValue = await taskObj.WaitAsync(cancellationToken).ConfigureAwait(false);
                else if (resultObj is Task task)
                {
                    await task.WaitAsync(cancellationToken).ConfigureAwait(false);
                    var resultProp = task.GetType().GetProperty("Result");
                    returnValue = resultProp?.GetValue(task);
                }
            }
            if (generation != Volatile.Read(ref _generation) || cancellationToken.IsCancellationRequested)
                return new VbExecOutcome(null, null, true);
            lock (_stateLock)
            {
                _vbSubmissions[index] = instance;
                _vbSubmissionIndex = index + 1;
                _vbCompilation = compilation;
            }
            return new VbExecOutcome(null, returnValue, false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new VbExecOutcome(null, null, true);
        }
        catch (Exception ex)
        {
            if (ex is TargetInvocationException { InnerException: not null } tie)
                ex = tie.InnerException!;
            var message = ex.Message;
            // Compilation errors from script globals/diagnostics come as InvalidOperationException from
            // our own validation above; runtime exceptions are formatted with the stack trace.
            if (ex is InvalidOperationException && message.StartsWith("error", StringComparison.OrdinalIgnoreCase))
                return new VbExecOutcome(ex, null, false);
            return new VbExecOutcome(new Exception(FormatException(ex)), null, false);
        }
    }

    private static byte[]? BuildVbGlobalsBridge()
    {
        try
        {
            const string source = """
Namespace DnSpyVbGlobals
Public Module ScriptGlobalsBridge
    Public ReadOnly Property PrintOptions As DnSpy.Extension.Scripting.ScriptPrintOptions
        Get
            Return DnSpy.Extension.Scripting.VbScriptGlobals.PrintOptions
        End Get
    End Property
    Public ReadOnly Property Token As System.Threading.CancellationToken
        Get
            Return DnSpy.Extension.Scripting.VbScriptGlobals.Token
        End Get
    End Property
    Public ReadOnly Property UIDispatcher As System.Action(Of System.Action)
        Get
            Return DnSpy.Extension.Scripting.VbScriptGlobals.UIDispatcher
        End Get
    End Property
    Public Sub Print(text As String)
        DnSpy.Extension.Scripting.VbScriptGlobals.Print(text)
    End Sub
    Public Sub Print(value As Object)
        DnSpy.Extension.Scripting.VbScriptGlobals.Print(value)
    End Sub
    Public Sub Print(fmt As String, ParamArray args As Object())
        DnSpy.Extension.Scripting.VbScriptGlobals.Print(fmt, args)
    End Sub
    Public Sub PrintLine()
        DnSpy.Extension.Scripting.VbScriptGlobals.PrintLine()
    End Sub
    Public Sub PrintLine(text As String)
        DnSpy.Extension.Scripting.VbScriptGlobals.PrintLine(text)
    End Sub
    Public Sub PrintLine(value As Object)
        DnSpy.Extension.Scripting.VbScriptGlobals.PrintLine(value)
    End Sub
    Public Sub PrintLine(fmt As String, ParamArray args As Object())
        DnSpy.Extension.Scripting.VbScriptGlobals.PrintLine(fmt, args)
    End Sub
    Public Sub PrintError(text As String)
        DnSpy.Extension.Scripting.VbScriptGlobals.PrintError(text)
    End Sub
    Public Sub PrintError(fmt As String, ParamArray args As Object())
        DnSpy.Extension.Scripting.VbScriptGlobals.PrintError(fmt, args)
    End Sub
    Public Sub PrintLineError(text As String)
        DnSpy.Extension.Scripting.VbScriptGlobals.PrintLineError(text)
    End Sub
    Public Sub PrintLineError(fmt As String, ParamArray args As Object())
        DnSpy.Extension.Scripting.VbScriptGlobals.PrintLineError(fmt, args)
    End Sub
    Public Function Show(message As String, Optional title As String = "dnSpy Next") As String
        Return DnSpy.Extension.Scripting.VbScriptGlobals.Show(message, title)
    End Function
    Public Function ShowOKCancel(message As String, Optional title As String = "dnSpy Next") As Boolean
        Return DnSpy.Extension.Scripting.VbScriptGlobals.ShowOKCancel(message, title)
    End Function
    Public Function ShowYesNo(message As String, Optional title As String = "dnSpy Next") As Boolean
        Return DnSpy.Extension.Scripting.VbScriptGlobals.ShowYesNo(message, title)
    End Function
    Public Function ShowYesNoCancel(message As String, Optional title As String = "dnSpy Next") As Boolean
        Return DnSpy.Extension.Scripting.VbScriptGlobals.ShowYesNoCancel(message, title)
    End Function
    Public Function ShowInput(title As String, prompt As String, Optional defaultValue As String = Nothing) As String
        Return DnSpy.Extension.Scripting.VbScriptGlobals.ShowInput(title, prompt, defaultValue)
    End Function
    Public Function Ask(Of T)(labelMessage As String, Optional defaultText As String = Nothing, Optional title As String = Nothing) As T
        Return DnSpy.Extension.Scripting.VbScriptGlobals.Ask(Of T)(labelMessage, defaultText, title)
    End Function
    Public Function Resolve(Of T As Class)() As T
        Return DnSpy.Extension.Scripting.VbScriptGlobals.Resolve(Of T)()
    End Function
    Public Function TryResolve(Of T As Class)() As T
        Return DnSpy.Extension.Scripting.VbScriptGlobals.TryResolve(Of T)()
    End Function
    Public Sub UI(action As System.Action)
        DnSpy.Extension.Scripting.VbScriptGlobals.UI(action)
    End Sub
    Public Function UI(Of T)(func As System.Func(Of T)) As T
        Return DnSpy.Extension.Scripting.VbScriptGlobals.UI(Of T)(func)
    End Function
    Public Sub Break()
        DnSpy.Extension.Scripting.VbScriptGlobals.Break()
    End Sub
    Public Function CreateWriter() As DnSpy.Extension.Scripting.CachedScriptWriter
        Return DnSpy.Extension.Scripting.VbScriptGlobals.CreateWriter()
    End Function
End Module
End Namespace
""";
            var refs = new List<MetadataReference>();
            var tpa = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
            foreach (var path in (tpa ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    if (File.Exists(path))
                        refs.Add(MetadataReference.CreateFromFile(path));
                }
                catch { }
            }
            try
            {
                var own = typeof(VbScriptGlobals).Assembly.Location;
                if (!string.IsNullOrEmpty(own) && File.Exists(own))
                    refs.Add(MetadataReference.CreateFromFile(own));
            }
            catch { }
            var tree = VisualBasicSyntaxTree.ParseText(source);
            var compilation = VisualBasicCompilation.Create(
                "DnSpy.Scripting.VbGlobalsBridge",
                new[] { tree },
                refs,
                new VisualBasicCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));
            using var stream = new MemoryStream();
            var result = compilation.Emit(stream);
            if (!result.Success)
                return null;
            var bytes = stream.ToArray();
            try
            {
                System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromStream(new MemoryStream(bytes));
            }
            catch { }
            return bytes;
        }
        catch
        {
            return null;
        }
    }

    private static string PreprocessVisualBasic(string code)
    {
        if (string.IsNullOrEmpty(code))
            return code;
        // Support VB Immediate-window '? expression' lines by converting to Console.WriteLine.
        var lines = code.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("?", StringComparison.Ordinal))
            {
                var indent = line[..(line.Length - trimmed.Length)];
                lines[i] = indent + "System.Console.WriteLine(" + trimmed[1..].Trim() + ")";
            }
        }
        return string.Join("\n", lines);
    }

    private void RememberStateOptions(ScriptExecutionOptions options, ScriptOptions scriptOptions)
    {
        foreach (var path in options.ReferencePaths)
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                _stateReferencePaths.Add(path);
        foreach (var import in options.Imports)
            if (!string.IsNullOrWhiteSpace(import))
                _stateImports.Add(import);
    }

    private static void AddDefaultRuntimeReferences(List<string> references)
    {
        void TryAdd(Assembly? assembly)
        {
            try
            {
                var location = assembly?.Location;
                if (!string.IsNullOrEmpty(location) && File.Exists(location))
                    references.Add(location);
            }
            catch { }
        }
        TryAdd(typeof(object).Assembly);
        TryAdd(typeof(Enumerable).Assembly);
        TryAdd(typeof(Task).Assembly);
        TryAdd(typeof(Regex).Assembly);
        TryAdd(typeof(File).Assembly);
        TryAdd(typeof(StringBuilder).Assembly);
        TryAdd(typeof(Microsoft.VisualBasic.Constants).Assembly);
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            try
            {
                if (!assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location) && File.Exists(assembly.Location))
                    references.Add(assembly.Location);
            }
            catch { }
        }
    }

    private List<string> BuildSearchDirectories(ScriptExecutionOptions? options)
    {
        var dirs = new List<string>();
        void Add(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir))
                return;
            try
            {
                var full = Path.GetFullPath(dir);
                if (Directory.Exists(full) && !dirs.Contains(full, StringComparer.OrdinalIgnoreCase))
                    dirs.Add(full);
            }
            catch { }
        }

        var profile = _host?.ProfileDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var bin = AppContext.BaseDirectory;
        var envProfile = Environment.GetEnvironmentVariable("DNSPY_PROFILE_DIR");
        if (!string.IsNullOrWhiteSpace(envProfile))
            Add(envProfile);
        Add(Path.Combine(profile, "scripts"));
        Add(profile);
        Add(Path.Combine(appData, "scripts"));
        Add(appData);
        Add(Path.Combine(bin, "scripts"));
        Add(bin);
        if (options is not null)
        {
            foreach (var dir in options.SearchDirectories)
                Add(dir);
            if (!string.IsNullOrWhiteSpace(options.WorkingDirectory))
                Add(options.WorkingDirectory);
        }
        return dirs;
    }

    private string? FindResponseFile(ScriptExecutionOptions options)
    {
        foreach (var dir in BuildSearchDirectories(options))
        {
            try
            {
                var candidate = Path.Combine(dir, ResponseFileName);
                if (File.Exists(candidate))
                    return candidate;
            }
            catch { }
        }
        return null;
    }

    private static string? ResolveConfigPath(string raw, IEnumerable<string> searchDirs, string? baseDir)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var path = RespFileUtils.RemoveQuotes(raw);
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try
        {
            path = Environment.ExpandEnvironmentVariables(path);
            if (Path.IsPathRooted(path))
                return File.Exists(path) ? Path.GetFullPath(path) : null;
            if (!string.IsNullOrWhiteSpace(baseDir))
            {
                var candidate = Path.GetFullPath(Path.Combine(baseDir, path));
                if (File.Exists(candidate))
                    return candidate;
            }
            foreach (var dir in searchDirs)
            {
                if (string.IsNullOrWhiteSpace(dir))
                    continue;
                try
                {
                    var candidate = Path.GetFullPath(Path.Combine(dir, path));
                    if (File.Exists(candidate))
                        return candidate;
                }
                catch { }
            }
        }
        catch { }
        return null;
    }

    private string ExtractVbReferences(string code, ScriptExecutionOptions options, out List<string> references)
    {
        references = new List<string>();
        if (string.IsNullOrEmpty(code) || !code.Contains("#r", StringComparison.Ordinal))
            return code;
        var searchDirs = BuildSearchDirectories(options);
        var lines = code.Replace("\r\n", "\n").Split('\n');
        var kept = new List<string>(lines.Length);
        foreach (var line in lines)
        {
            var match = Regex.Match(line, @"^\s*#r\s+(.*)$");
            if (!match.Success)
            {
                kept.Add(line);
                continue;
            }
            var argument = match.Groups[1].Value.Trim();
            var pieces = SplitDirectivePaths(argument);
            if (pieces.Count == 0)
                pieces.Add(RespFileUtils.RemoveQuotes(argument));
            foreach (var raw in pieces)
            {
                var resolved = ResolveConfigPath(raw, searchDirs, Environment.CurrentDirectory);
                if (resolved is not null)
                    references.Add(resolved);
                else if (!string.IsNullOrWhiteSpace(raw))
                    references.Add(raw);
            }
        }
        return string.Join("\n", kept);
    }

    private string NormalizeDirectives(string code, ScriptExecutionOptions options)
    {
        if (string.IsNullOrEmpty(code) || !code.Contains('#'))
            return code;
        var searchDirs = BuildSearchDirectories(options);
        var lines = code.Replace("\r\n", "\n").Split('\n');
        var changed = false;
        var output = new List<string>(lines.Length);
        foreach (var line in lines)
        {
            var match = Regex.Match(line, @"^(\s*)#(r|load)\s+(.*)$");
            if (!match.Success)
            {
                output.Add(line);
                continue;
            }
            var directive = match.Groups[2].Value;
            var argument = match.Groups[3].Value.Trim();
            var paths = SplitDirectivePaths(argument);
            if (paths.Count == 0)
            {
                output.Add(line);
                continue;
            }
            var expanded = new List<string>();
            var baseDir = Environment.CurrentDirectory;
            foreach (var raw in paths)
            {
                var resolved = ResolveConfigPath(raw, searchDirs, baseDir) ?? raw;
                expanded.Add($"  #{directive} \"{resolved.Replace("\\", "\\\\")}\"");
            }
            if (expanded.Count == 1 && expanded[0].Trim() == $"#{directive} \"{argument.Trim('"')}\"")
            {
                output.Add(line);
                continue;
            }
            changed = true;
            output.AddRange(expanded);
        }
        return changed ? string.Join("\n", output) : code;
    }

    private static List<string> SplitDirectivePaths(string argument)
    {
        var result = new List<string>();
        var text = (argument ?? "").Trim();
        if (text.Length == 0)
            return result;
        if (text[0] == '"')
        {
            // Whole argument may be a quoted list ("a.dll;b.dll") or one quoted path.
            var inner = text.Trim('"');
            foreach (var piece in inner.Split(';', StringSplitOptions.RemoveEmptyEntries))
                result.Add(piece.Trim());
            return result;
        }
        foreach (var piece in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var item = piece.Trim();
            if (item.Length == 0) continue;
            if (item[0] == '"')
                item = item.Trim('"');
            result.Add(item);
        }
        return result;
    }

    public async Task<ScriptExecutionResult> ExecuteFileAsync(string path, ScriptExecutionOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            var message = $"error: script file not found: {path}";
            return new ScriptExecutionResult(false, "", message, TimeSpan.Zero, Array.Empty<string>());
        }
        string code;
        try
        {
            code = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var message = $"error: could not read script '{path}': {ex.Message}";
            return new ScriptExecutionResult(false, "", message, TimeSpan.Zero, Array.Empty<string>());
        }
        options ??= new ScriptExecutionOptions();
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
            options = new ScriptExecutionOptions
            {
                ReferencePaths = options.ReferencePaths,
                Imports = options.Imports,
                SearchDirectories = options.SearchDirectories.Concat(new[] { dir! }).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                LoadConfig = options.LoadConfig,
                IncludeStateMachine = options.IncludeStateMachine,
                OnOutput = options.OnOutput,
                WorkingDirectory = options.WorkingDirectory ?? dir,
            };
        return await ExecuteAsync(code, options, cancellationToken).ConfigureAwait(false);
    }

    public Task CancelAsync()
    {
        try { _currentCts?.Cancel(); } catch { }
        return Task.CompletedTask;
    }

    public Task ResetAsync(bool loadConfig = true)
    {
        Interlocked.Increment(ref _generation);
        try { _currentCts?.Cancel(); } catch { }
        try { _globals?.RaiseScriptResetting(); } catch { }
        lock (_stateLock)
        {
            _state = null;
            _vbCompilation = null;
            _vbSubmissionIndex = 0;
            _vbSubmissions = Array.Empty<object?>();
            _initialized = false;
            _stateReferencePaths.Clear();
            _stateImports.Clear();
            _stateSearchPaths.Clear();
            _pendingLoadConfig = loadConfig;
        }
        lock (_historyOutput)
            _historyOutput.Clear();
        return Task.CompletedTask;
    }

    public bool IsCompleteSubmission(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return true;
        if (code.TrimStart().StartsWith("#", StringComparison.Ordinal))
            return true;
        try
        {
            if (IsVisualBasic)
            {
                var tree = Microsoft.CodeAnalysis.VisualBasic.SyntaxFactory.ParseSyntaxTree(
                    code,
                    new Microsoft.CodeAnalysis.VisualBasic.VisualBasicParseOptions(Microsoft.CodeAnalysis.VisualBasic.LanguageVersion.Latest),
                    cancellationToken: default);
                return !tree.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error);
            }
            var csTree = Microsoft.CodeAnalysis.CSharp.SyntaxFactory.ParseSyntaxTree(
                code,
                new Microsoft.CodeAnalysis.CSharp.CSharpParseOptions(Microsoft.CodeAnalysis.CSharp.LanguageVersion.Latest, kind: SourceCodeKind.Script));
            return Microsoft.CodeAnalysis.CSharp.SyntaxFactory.IsCompleteSubmission(csTree);
        }
        catch
        {
            return true;
        }
    }

    public async Task<ScriptExecutionResult> LoadConfigAsync(string? configPath = null, CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(configPath))
        {
            // Execute an empty submission with this rsp file's directory injected; explicit config
            // loading is primarily performed during session initialization.
            var dir = Path.GetDirectoryName(Path.GetFullPath(configPath));
            return await ExecuteAsync("", new ScriptExecutionOptions
            {
                LoadConfig = true,
                SearchDirectories = string.IsNullOrEmpty(dir) ? Array.Empty<string>() : new[] { dir },
            }, cancellationToken).ConfigureAwait(false);
        }
        return await ExecuteAsync("", new ScriptExecutionOptions { LoadConfig = true }, cancellationToken).ConfigureAwait(false);
    }

    private bool TryGetReference(string fullPath, List<string> warnings, out MetadataReference reference)
    {
        try
        {
            var info = new FileInfo(fullPath);
            if (!info.Exists)
            {
                warnings.Add($"warning: reference not found: {fullPath}");
                reference = null!;
                return false;
            }
            if (_referenceCache.TryGetValue(fullPath, out var cached) &&
                cached.LastWriteTimeUtc == info.LastWriteTimeUtc &&
                cached.Length == info.Length)
            {
                reference = cached.Reference;
                return true;
            }
            var created = MetadataReference.CreateFromFile(fullPath);
            _referenceCache[fullPath] = new CachedReference(info.LastWriteTimeUtc, info.Length, created);
            reference = created;
            return true;
        }
        catch (Exception ex)
        {
            warnings.Add($"warning: could not load reference '{fullPath}': {ex.Message}");
            reference = null!;
            return false;
        }
    }

    private static string FormatWithCSharp(object? value, ScriptPrintOptions? options = null)
    {
        try
        {
            var roslOptions = options?.ToRoslynOptions() ?? new Microsoft.CodeAnalysis.Scripting.Hosting.PrintOptions();
            return CSharpObjectFormatter.Instance.FormatObject(value, roslOptions);
        }
        catch
        {
            return value?.ToString() ?? "null";
        }
    }

    private static string FormatExceptionWithCSharp(Exception ex)
    {
        try { return CSharpObjectFormatter.Instance.FormatException(ex); }
        catch { return ex.ToString(); }
    }

    private string FormatDiagnostics(IEnumerable<Diagnostic> diagnostics)
    {
        const int maxDiagnostics = 5;
        var list = diagnostics.ToList();
        var lines = new List<string>();
        foreach (var diagnostic in list.Take(maxDiagnostics))
        {
            var severity = diagnostic.Severity.ToString().ToLowerInvariant();
            var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
            var lineSpan = diagnostic.Location.GetMappedLineSpan();
            if (lineSpan.IsValid)
            {
                var line = lineSpan.StartLinePosition.Line + 1;
                var column = lineSpan.StartLinePosition.Character + 1;
                lines.Add($"{severity} {diagnostic.Id}: {message} (line {line}, col {column})");
            }
            else
            {
                lines.Add($"{severity} {diagnostic.Id}: {message}");
            }
        }
        var extra = list.Count - maxDiagnostics;
        if (extra > 0)
            lines.Add($"{extra} more error{(extra == 1 ? "" : "s")}");
        return lines.Count == 0 ? "error: compilation failed." : string.Join("\n", lines);
    }

    private string FormatException(Exception ex)
    {
        Exception actual = ex;
        while (actual is TargetInvocationException { InnerException: not null } tie)
            actual = tie.InnerException!;
        if (actual is AggregateException { InnerExceptions.Count: 1 } aggregate)
            actual = aggregate.InnerExceptions[0]!;
        var formatted = FormatExceptionWithCSharp(actual);
        if (string.IsNullOrWhiteSpace(formatted))
            formatted = actual.ToString();
        return "error: " + formatted;
    }

    private ScriptExecutionResult CancelledResult(TimeSpan elapsed) =>
        new(false, "", "Cancelled.", elapsed, Array.Empty<string>(), Array.Empty<ScriptTextRun>(), Array.Empty<ScriptTextRun>(), Cancelled: true);

    public void Dispose()
    {
        try { _currentCts?.Cancel(); } catch { }
        _currentCts?.Dispose();
    }

    private sealed record CachedReference(DateTime LastWriteTimeUtc, long Length, MetadataReference Reference);

    private sealed class OutputCollector
    {
        private readonly ScriptingSession _session;
        private readonly Action<ScriptOutputChunk>? _onOutput;
        private readonly object _lock = new();
        private readonly List<ScriptTextRun> _output = new();
        private readonly List<ScriptTextRun> _errors = new();
        private readonly List<ScriptTextRun> _pending = new();

        public OutputCollector(ScriptingSession session, Action<ScriptOutputChunk>? onOutput)
        {
            _session = session;
            _onOutput = onOutput;
        }

        public List<ScriptTextRun> OutputRuns { get { lock (_lock) return _output.ToList(); } }
        public List<ScriptTextRun> ErrorRuns { get { lock (_lock) return _errors.ToList(); } }

        public void Reset()
        {
            lock (_lock)
            {
                _output.Clear();
                _errors.Clear();
                _pending.Clear();
            }
        }

        public void Append(string text, ScriptColorKind color, bool isError)
        {
            if (string.IsNullOrEmpty(text))
                return;
            lock (_lock)
            {
                var runs = isError ? _errors : _output;
                if (runs.Count > 0 && runs[^1].Color == color)
                    runs[^1] = new ScriptTextRun(runs[^1].Text + text, color);
                else
                    runs.Add(new ScriptTextRun(text, color));
            }
            var chunk = new ScriptOutputChunk(text, color, isError, IsInput: false);
            try { _session.OutputReceived?.Invoke(_session, chunk); } catch { }
            try { _onOutput?.Invoke(chunk); } catch { }
        }

        public string BuildOutputString(bool includeErrors)
        {
            lock (_lock)
            {
                var sb = new StringBuilder();
                foreach (var run in _output)
                    sb.Append(run.Text);
                if (includeErrors)
                    foreach (var run in _errors)
                        sb.Append(run.Text);
                return sb.ToString();
            }
        }
    }

    // Console.Out/Console.Error are process-global, so concurrent scripting sessions must not call
    // Console.SetOut per run (the last setter would steal the other sessions' output). Install one
    // shared dispatcher while any session is executing and route each write through an AsyncLocal
    // capture; writes outside a script execution fall back to the original console writers.
    private static readonly AsyncLocal<ConsoleCapture?> s_consoleCapture = new();
    private static readonly object s_consoleLock = new();
    private static int s_consoleCaptureCount;
    private static TextWriter? s_originalConsoleOut;
    private static TextWriter? s_originalConsoleError;

    private static ConsoleCaptureLease EnterConsoleCapture(OutputCollector collector)
    {
        var capture = new ConsoleCapture(collector);
        var previous = s_consoleCapture.Value;
        lock (s_consoleLock)
        {
            if (s_consoleCaptureCount++ == 0)
            {
                s_originalConsoleOut = Console.Out;
                s_originalConsoleError = Console.Error;
                Console.SetOut(new ConsoleCaptureWriter(s_originalConsoleOut, isError: false));
                Console.SetError(new ConsoleCaptureWriter(s_originalConsoleError, isError: true));
            }
        }
        s_consoleCapture.Value = capture;
        return new ConsoleCaptureLease(capture, previous);
    }

    private static void ReleaseConsoleCapture()
    {
        lock (s_consoleLock)
        {
            if (s_consoleCaptureCount > 0 && --s_consoleCaptureCount == 0)
            {
                if (s_originalConsoleOut is not null)
                    Console.SetOut(s_originalConsoleOut);
                if (s_originalConsoleError is not null)
                    Console.SetError(s_originalConsoleError);
                s_originalConsoleOut = null;
                s_originalConsoleError = null;
            }
        }
    }

    private sealed class ConsoleCapture
    {
        private int _active = 1;
        public ConsoleCapture(OutputCollector collector) => Collector = collector;
        public OutputCollector Collector { get; }
        public bool IsActive => Volatile.Read(ref _active) != 0;
        public void Deactivate() => Interlocked.Exchange(ref _active, 0);
    }

    private sealed class ConsoleCaptureLease : IDisposable
    {
        private readonly ConsoleCapture _capture;
        private readonly ConsoleCapture? _previous;
        private int _disposed;

        public ConsoleCaptureLease(ConsoleCapture capture, ConsoleCapture? previous)
        {
            _capture = capture;
            _previous = previous;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            s_consoleCapture.Value = _previous;
            _capture.Deactivate();
            ReleaseConsoleCapture();
        }
    }

    private sealed class ConsoleCaptureWriter : TextWriter
    {
        private readonly TextWriter _fallback;
        private readonly bool _isError;

        public ConsoleCaptureWriter(TextWriter fallback, bool isError)
        {
            _fallback = fallback;
            _isError = isError;
        }

        public override Encoding Encoding => _fallback.Encoding;

        private void Append(string? text)
        {
            if (string.IsNullOrEmpty(text))
                return;
            var capture = s_consoleCapture.Value;
            if (capture is { IsActive: true })
                capture.Collector.Append(text, _isError ? ScriptColorKind.Error : ScriptColorKind.Text, _isError);
            else
                _fallback.Write(text);
        }

        public override void Write(char value)
        {
            var capture = s_consoleCapture.Value;
            if (capture is { IsActive: true })
                capture.Collector.Append(value.ToString(), _isError ? ScriptColorKind.Error : ScriptColorKind.Text, _isError);
            else
                _fallback.Write(value);
        }

        public override void Write(string? value) => Append(value);

        public override void Write(char[] buffer, int index, int count)
        {
            var capture = s_consoleCapture.Value;
            if (capture is { IsActive: true })
                capture.Collector.Append(new string(buffer, index, count), _isError ? ScriptColorKind.Error : ScriptColorKind.Text, _isError);
            else
                _fallback.Write(buffer, index, count);
        }

        public override void WriteLine()
        {
            var capture = s_consoleCapture.Value;
            if (capture is { IsActive: true })
                capture.Collector.Append("\n", _isError ? ScriptColorKind.Error : ScriptColorKind.Text, _isError);
            else
                _fallback.WriteLine();
        }

        public override void WriteLine(string? value)
        {
            var capture = s_consoleCapture.Value;
            if (capture is { IsActive: true })
            {
                if (value is not null)
                    capture.Collector.Append(value, _isError ? ScriptColorKind.Error : ScriptColorKind.Text, _isError);
                capture.Collector.Append("\n", _isError ? ScriptColorKind.Error : ScriptColorKind.Text, _isError);
            }
            else
            {
                _fallback.WriteLine(value);
            }
        }

        public override void Flush() { }
    }
}
