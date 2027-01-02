using System.Reflection;
using System.Text.Json;
using DnSpy.Core;

namespace DnSpy.Extensions;

public enum ExtensionLogLevel
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>A user-visible capability advertised by an extension.</summary>
public sealed record ExtensionFeature(string Id, string Title, string Description, string Category);

/// <summary>Summary of a loaded extension, shown in Settings / About / Output.</summary>
public sealed record ExtensionInfo(
    string Id,
    string Name,
    string Version,
    string Description,
    string Category,
    string AssemblyName,
    IReadOnlyList<ExtensionFeature> Features,
    string? AssemblyPath = null,
    string? Error = null,
    bool Enabled = true);

/// <summary>A failed extension load/initialization with the complete exception text.</summary>
public sealed record ExtensionLoadFailure(
    string ExtensionId,
    string TypeName,
    string AssemblyName,
    string? AssemblyPath,
    string Message,
    string ExceptionText)
{
    public string DisplayText => string.IsNullOrWhiteSpace(ExtensionId)
        ? $"{AssemblyName}: {Message}"
        : $"{ExtensionId}: {Message}";
}

/// <summary>Per-extension persistent settings section backed by a JSON file in the profile.</summary>
public interface IExtensionSettings
{
    string? Get(string key);
    void Set(string key, string? value);
    void Remove(string key);
    void Save();
    IReadOnlyDictionary<string, string> GetAll();
}

/// <summary>Thread-safe JSON-file backed settings section (one file per extension in the profile).</summary>
public sealed class JsonExtensionSettings : IExtensionSettings
{
    private readonly object _lock = new();
    private readonly string _path;
    private Dictionary<string, string> _values = new(StringComparer.Ordinal);

    public JsonExtensionSettings(string path, string? extensionId = null)
    {
        _path = path ?? throw new ArgumentNullException(nameof(path));
        Load(extensionId);
    }

    public string FilePath => _path;

    private void Load(string? extensionId)
    {
        try
        {
            if (!File.Exists(_path))
                return;
            using var doc = JsonDocument.Parse(File.ReadAllText(_path));
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                var dict = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var property in doc.RootElement.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.String)
                        dict[property.Name] = property.Value.GetString() ?? "";
                    else if (property.Value.ValueKind != JsonValueKind.Null)
                        dict[property.Name] = property.Value.ToString();
                }
                _values = dict;
                return;
            }
        }
        catch
        {
            // Corrupt settings files are ignored and replaced on the next save.
        }
        _values = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    public string? Get(string key)
    {
        lock (_lock)
            return _values.TryGetValue(key, out var value) ? value : null;
    }

    public void Set(string key, string? value)
    {
        if (string.IsNullOrEmpty(key))
            return;
        lock (_lock)
        {
            if (value is null)
                _values.Remove(key);
            else
                _values[key] = value;
        }
    }

    public void Remove(string key)
    {
        lock (_lock)
            _values.Remove(key);
    }

    public IReadOnlyDictionary<string, string> GetAll()
    {
        lock (_lock)
            return new Dictionary<string, string>(_values, StringComparer.Ordinal);
    }

    public void Save()
    {
        lock (_lock)
        {
            try
            {
                var directory = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);
                var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(_values, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(temp, _path, overwrite: true);
            }
            catch
            {
                // Settings persistence is best effort.
            }
        }
    }
}

/// <summary>In-memory settings section used when a host has no persistent storage.</summary>
public sealed class MemoryExtensionSettings : IExtensionSettings
{
    public static readonly MemoryExtensionSettings Instance = new();
    private readonly object _lock = new();
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    public string? Get(string key) { lock (_lock) return _values.TryGetValue(key, out var value) ? value : null; }
    public void Set(string key, string? value) { lock (_lock) { if (value is null) _values.Remove(key); else _values[key] = value; } }
    public void Remove(string key) { lock (_lock) _values.Remove(key); }
    public void Save() { }
    public IReadOnlyDictionary<string, string> GetAll() { lock (_lock) return new Dictionary<string, string>(_values, StringComparer.Ordinal); }
}

/// <summary>Read-only workspace view exposed to extensions.</summary>
public interface IExtensionWorkspace
{
    IReadOnlyList<LoadedAssembly> Assemblies { get; }
    LoadedAssembly? ActiveAssembly { get; }
    AssemblyTreeNode? SelectedNode { get; }
}

/// <summary>Declarative command contributed by an extension.</summary>
public sealed record ExtensionCommand(
    string Id,
    string Title,
    Action Execute,
    Func<bool>? CanExecute = null,
    string? KeyGesture = null,
    string ExtensionId = "",
    Func<ExtensionContextMenuContext, bool>? CanExecuteWithContext = null,
    Action<ExtensionContextMenuContext>? ExecuteWithContext = null);

/// <summary>Menu contribution. <see cref="Path"/> is a slash-separated menu path such as "View/Example 1".</summary>
public sealed record ExtensionMenuItem(
    string ExtensionId,
    string Path,
    string CommandId,
    string? KeyGesture = null,
    string? IconHint = null,
    double Order = 0);

/// <summary>Dock/tool panel contribution. <see cref="Location"/> is "Bottom" or "Right".</summary>
public sealed record ExtensionPanelContribution(
    string ExtensionId,
    string Id,
    string Title,
    string Location,
    Func<object?> CreateView,
    string? IconHint = null);

/// <summary>Context menu surfaces that extensions can contribute to.</summary>
public enum ExtensionContextMenuTarget
{
    ExplorerTree,
    CodeDocument,
}

/// <summary>Context passed to extension context-menu predicates.</summary>
public sealed record ExtensionContextMenuContext(
    ExtensionContextMenuTarget Target,
    LoadedAssembly? Assembly = null,
    AssemblyTreeNode? Node = null,
    int Token = 0,
    string? DocumentKind = null,
    bool IsDocumentModified = false,
    bool IsEditable = false);

/// <summary>Contributed context-menu item bound to a registered command id.</summary>
public sealed record ExtensionContextMenuEntry(
    string ExtensionId,
    ExtensionContextMenuTarget Target,
    string Path,
    string CommandId,
    Func<ExtensionContextMenuContext, bool>? Predicate = null,
    string? KeyGesture = null,
    double Order = 0);

/// <summary>Toolbar button contribution bound to a registered command id.</summary>
public sealed record ExtensionToolBarItem(
    string ExtensionId,
    string Id,
    string Title,
    string CommandId,
    string? IconHint = null,
    string? ToolTip = null,
    double Order = 0,
    Func<object?>? CreateView = null);

/// <summary>Explorer tree colorizer contribution. Returns a #RRGGBB foreground color or null.</summary>
public sealed record ExtensionTreeColorizer(
    string ExtensionId,
    Func<AssemblyTreeNode, string?> ColorForNode,
    Func<AssemblyTreeNode, bool>? Underline = null,
    Func<AssemblyTreeNode, string?>? BackgroundColor = null);

/// <summary>Tool window contribution (hosts that support docking render these).</summary>
public sealed record ExtensionToolWindow(
    string ExtensionId,
    string Id,
    string Title,
    Func<object?> CreateContent);

/// <summary>Settings page contract shared with the shell's Settings dialog.</summary>
/// <remarks>
/// Extensions return either an Avalonia <c>Control</c> or any object exposing public read/write
/// properties; the host reflects over the latter and generates bound editors (bool/string/numeric/enum).
/// </remarks>
public interface IAppSettingsPageProvider
{
    string Id { get; }
    string Title { get; }
    string Category { get; }
    string Description => "";
    string SearchKeywords => "";
    /// <summary>Optional page GUID used by classic settings hierarchy/placement; <see cref="Guid.Empty"/> means none.</summary>
    Guid PageGuid => Guid.Empty;
    /// <summary>Optional parent page GUID (classic settings hierarchy); <see cref="Guid.Empty"/> means top level.</summary>
    Guid ParentGuid => Guid.Empty;
    /// <summary>Order among siblings (classic settings pages use ascending numeric order).</summary>
    double Order => double.MaxValue;
    object? CreateView();
    void Load();
    void Save();
    /// <summary>Called when the settings dialog closes, whether changes were applied or cancelled.</summary>
    void OnClosed() { }
    /// <summary>Called after all pages were saved and the settings were applied.</summary>
    void OnAfterApply() { }
}

/// <summary>Alias of <see cref="IAppSettingsPageProvider"/> for extension authors using the long name.</summary>
public interface IExtensionSettingsPageProvider : IAppSettingsPageProvider
{
}

/// <summary>Services offered by the application host to extensions during initialization.</summary>
public interface IExtensionHost
{
    string AppVersion { get; }
    void RegisterFeature(ExtensionFeature feature);
    void Log(string message, ExtensionLogLevel level = ExtensionLogLevel.Info);

    // ---- extension management / settings ----
    bool IsExtensionEnabled(string extensionId) => true;
    IExtensionSettings GetSettings(string extensionId) => MemoryExtensionSettings.Instance;
    IExtensionWorkspace? Workspace => null;
    string? ProfileDirectory => null;

    // ---- contribution registries ----
    void RegisterCommand(ExtensionCommand command) { }
    void RegisterMenuItem(ExtensionMenuItem item) { }
    void RegisterPanel(ExtensionPanelContribution panel) { }
    void RegisterSettingsPage(IAppSettingsPageProvider page) { }
    void RegisterSettingsPage(IExtensionSettingsPageProvider page) => RegisterSettingsPage((IAppSettingsPageProvider)page);
    void RegisterToolWindow(ExtensionToolWindow window) { }
    void RegisterTreeColorizer(ExtensionTreeColorizer colorizer) { }
    void RegisterToolBarItem(ExtensionToolBarItem item) { }
    void RegisterContextMenuItem(ExtensionContextMenuEntry item) { }
    /// <summary>Opens the extension tool window with the given id in the host's dock.</summary>
    void OpenToolWindow(string id) { }

    // ---- output / UI / service locator ----
    void WriteOutput(string message, ExtensionLogLevel level = ExtensionLogLevel.Info, string source = "Extensions") => Log(message, level);
    void RunOnUIThread(Action action) => action();
    T RunOnUIThread<T>(Func<T> func) => func();
    object? GetService(Type serviceType) => null;
    T? GetService<T>() where T : class => GetService(typeof(T)) as T;

    // ---- dialogs / clipboard (async defaults keep test hosts simple) ----
    Task ShowMessageAsync(string message, string title = "dnSpy Next", bool isError = false) => Task.CompletedTask;
    Task<bool> ShowConfirmAsync(string message, string title = "dnSpy Next") => Task.FromResult(false);
    Task<string?> ShowInputAsync(string title, string prompt, string? defaultValue = null) => Task.FromResult<string?>(null);
    Task<string?> PickOpenFileAsync(string title, string? filter = null) => Task.FromResult<string?>(null);
    Task<string?> PickSaveFileAsync(string title, string defaultFileName, string extension) => Task.FromResult<string?>(null);
    Task SetClipboardTextAsync(string text) => Task.CompletedTask;
    Task<string?> GetClipboardTextAsync() => Task.FromResult<string?>(null);
}

/// <summary>Base contract implemented by every dnSpy Next extension assembly.</summary>
public interface IDnSpyExtension
{
    string Id { get; }
    string Name { get; }
    string Version { get; }
    string Description { get; }
    string Category { get; }
    void Initialize(IExtensionHost host);
    void OnLoaded() { }
    void OnAppLoaded() { }
    void OnShutdown() { }
}

/// <summary>Phases in which auto-loaded extension components are activated.</summary>
public enum AutoLoadedLoadType
{
    BeforeExtensions,
    AfterExtensions,
    AfterExtensionsLoaded,
    AppLoaded,
}

/// <summary>Marker/activation contract for extension components loaded at startup.</summary>
public interface IAutoLoaded
{
    AutoLoadedLoadType LoadType => AutoLoadedLoadType.AppLoaded;
    double Order => 0;
    void OnLoad() { }
}

/// <summary>Optional ordering metadata for extension classes / auto-loaded components.</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class ExtensionOrderAttribute : Attribute
{
    public ExtensionOrderAttribute(double order = 0) => Order = order;
    public double Order { get; }
    public double Priority { get; set; }
}

/// <summary>Contract ABI version stamped on extension assemblies.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false, Inherited = false)]
public sealed class ExtensionAbiVersionAttribute : Attribute
{
    public const int CurrentMajor = 1;
    public const int CurrentMinor = 0;

    public ExtensionAbiVersionAttribute(int major, int minor)
    {
        Major = major;
        Minor = minor;
    }

    public int Major { get; }
    public int Minor { get; }
    public bool IsCompatible => Major == CurrentMajor && Minor <= CurrentMinor;
}

// -------------------------------------------------------------------------
// Analyzer extension
// -------------------------------------------------------------------------

/// <summary>Call-graph and reference analyzer (fmr. dnSpy.Analyzer).</summary>
public interface IAnalyzerExtension : IDnSpyExtension
{
    AnalysisResult Analyze(AssemblyWorkspace workspace, AssemblyTreeNode node, CancellationToken cancellationToken = default);

    /// <summary>Extended analysis including event accessor/raised-by/override sections.</summary>
    AnalysisResult AnalyzeDetailed(AssemblyWorkspace workspace, AssemblyTreeNode node, CancellationToken cancellationToken = default) =>
        Analyze(workspace, node, cancellationToken);

    /// <summary>Full section/category report used by the expandable analyzer tree.</summary>
    AnalysisReport AnalyzeReport(AssemblyWorkspace workspace, AssemblyTreeNode node, CancellationToken cancellationToken = default)
    {
        var result = AnalyzeDetailed(workspace, node, cancellationToken);
        var sections = new List<AnalysisSection>(result.Groups.Count);
        foreach (var group in result.Groups)
            sections.Add(new AnalysisSection(
                AnalysisCategory.Other,
                group.Title,
                AnalysisPresentation.GetKindLabel(AnalysisCategory.Other),
                AnalysisPresentation.GetIconHint(AnalysisCategory.Other),
                group.Items.Any(AnalysisPresentation.CanAnalyzeFurther),
                group.Items));
        return new AnalysisReport(result.TargetTitle, result.Summary, sections, result.Elapsed);
    }
}

// -------------------------------------------------------------------------
// String searcher extension
// -------------------------------------------------------------------------

public sealed record StringSearchHit(
    LoadedAssembly Assembly,
    int MethodToken,
    string Value,
    int? UserStringToken,
    int ILOffset,
    string ContainingType,
    string ContainingMethod);

/// <summary>Finds string literals in IL and custom attributes (fmr. dnSpy.StringSearcher).</summary>
public interface IStringSearcherExtension : IDnSpyExtension
{
    IReadOnlyList<StringSearchHit> SearchStrings(
        AssemblyWorkspace workspace,
        string query,
        bool matchCase = false,
        bool useRegex = false,
        bool wholeWord = false,
        LoadedAssembly? assembly = null,
        int maxResults = 2000,
        CancellationToken cancellationToken = default);

    /// <summary>Rich string-reference search (IL ldstr, constants, custom attribute arguments).</summary>
    StringReferenceSearchResponse SearchReferences(
        AssemblyWorkspace workspace,
        StringReferenceSearchOptions options,
        CancellationToken cancellationToken = default)
    {
        var hits = SearchStrings(
            workspace,
            options.Query,
            options.MatchCase,
            options.UseRegex,
            options.WholeWord,
            options.Assembly,
            Math.Max(1, options.MaxResults),
            cancellationToken);
        var references = new List<StringReferenceInfo>(hits.Count);
        foreach (var hit in hits)
        {
            references.Add(new StringReferenceInfo(
                hit.Assembly,
                StringReferenceKind.IL,
                hit.Value,
                hit.Value,
                false,
                hit.Assembly.ModuleName,
                hit.ContainingType,
                hit.ContainingMethod,
                hit.MethodToken,
                hit.MethodToken,
                0,
                hit.UserStringToken,
                hit.ILOffset,
                "Method")
            {
                DisplayText = string.IsNullOrEmpty(hit.ContainingType) ? hit.ContainingMethod : $"{hit.ContainingType}.{hit.ContainingMethod}",
                MatchText = hit.Value,
            });
        }
        return new StringReferenceSearchResponse(references, references.Count, TimeSpan.Zero);
    }
}

// -------------------------------------------------------------------------
// AsmEditor extension (IL assembler part; renames live in DnSpy.Core.AssemblyEditor)
// -------------------------------------------------------------------------

public sealed record ILAssembleResult(
    bool Success,
    string Output,
    string? Error,
    string? OutputPath,
    TimeSpan Elapsed);

/// <summary>Assembles textual IL into a PE assembly using the Microsoft ILAsm 11 tool.</summary>
public interface IILAssemblyService
{
    /// <summary>Absolute path to the bundled ilasm native executable, or null if unavailable.</summary>
    string? FindILAsmPath();

    Task<ILAssembleResult> AssembleAsync(string ilSource, string outputPath, bool dll = true, CancellationToken cancellationToken = default);

    Task<ILAssembleResult> AssembleFileAsync(string ilFilePath, string outputPath, bool dll = true, CancellationToken cancellationToken = default);
}

/// <summary>
/// A C# source document shown in the Edit Code window. ContextText, when present, is an
/// auxiliary document (e.g. main.g.cs) compiled together with the visible text but not shown.
/// </summary>
public sealed record CSharpSourceDocument(
    string FileName,
    string Text,
    int TargetLine = 1,
    int TargetColumn = 1,
    string? ContextText = null,
    string? ContextFileName = null);

public sealed record CSharpDiagnosticInfo(string Severity, string Id, string Message, string File, int Line, int Column, string? HelpUri = null);

public sealed record CSharpCompileResult(
    bool Success,
    IReadOnlyList<CSharpDiagnosticInfo> Diagnostics,
    byte[]? AssemblyBytes = null,
    string? OutputPath = null,
    TimeSpan Elapsed = default);

/// <summary>Nullable context mode used when compiling C# with Roslyn (fmr. dnSpy.Roslyn compiler settings extended).</summary>
public enum CSharpNullableContext
{
    Disable,
    Warnings,
    Annotations,
    Enable,
}

/// <summary>
/// Roslyn compiler options applied to C# compile and completion requests. The defaults preserve
/// the historical AsmEditor behavior (Debug optimization, unsafe allowed, overflow unchecked,
/// latest language, nullable enabled, no extra preprocessor symbols).
/// </summary>
public sealed record CSharpCompileOptions
{
    /// <summary>Roslyn language version name, e.g. Latest, Preview, CSharp12, CSharp8.</summary>
    public string LanguageVersion { get; init; } = "Latest";

    /// <summary>Conditional compilation symbols separated by ';' or ','.</summary>
    public string PreprocessorSymbols { get; init; } = "";

    public bool AllowUnsafe { get; init; } = true;
    public bool CheckOverflow { get; init; }
    public bool Optimize { get; init; }
    public CSharpNullableContext NullableContext { get; init; } = CSharpNullableContext.Enable;

    /// <summary>Optional extra metadata reference file paths (added assembly references).</summary>
    public IReadOnlyList<string>? AdditionalReferencePaths { get; init; }

    public static CSharpCompileOptions Default { get; } = new();
}

/// <summary>Cursor kinds / compilation modes used by the Edit Code window (fmr. dnSpy.AsmEditor CompilationKind).</summary>
public enum CompilationKind
{
    EditType,
    EditMethod,
    AddMembers,
    AddType,
    EditAssembly,
}

/// <summary>Kinds of new types that can be generated by the Add Type dialog (fmr. dnSpy.AsmEditor).</summary>
public enum NewTypeKind
{
    Class,
    Struct,
    Interface,
    Enum,
    Delegate,
}

/// <summary>Accessibility modifiers offered by the Add Type dialog.</summary>
public enum NewTypeAccessibility
{
    Public,
    Internal,
    Protected,
    ProtectedInternal,
    Private,
}

/// <summary>Options used to generate the starter C# source of a newly added type.</summary>
public sealed record NewTypeOptions
{
    public string Name { get; init; } = "";
    public string Namespace { get; init; } = "";
    public NewTypeKind Kind { get; init; } = NewTypeKind.Class;
    public NewTypeAccessibility Accessibility { get; init; } = NewTypeAccessibility.Public;
    public string BaseType { get; init; } = "";
    public bool IsSealed { get; init; }
    public bool IsStatic { get; init; }
    public bool IsAbstract { get; init; }
    public bool IsPartial { get; init; }
}

/// <summary>
/// C# source editing for loaded assemblies (fmr. dnSpy.AsmEditor Compiler): decompile a type to
/// editable C#, compile it with Roslyn and merge the resulting metadata/IL back into the loaded module.
/// </summary>
public interface ICSharpEditorService
{
    /// <summary>Options used when a compile/completion call passes no explicit options.</summary>
    CSharpCompileOptions DefaultCompileOptions { get; set; }

    /// <summary>Decompiler preferences used when creating editable C# source (tokens, language constructs, etc.).</summary>
    DecompilerPreferences DecompilerPreferences { get; set; }

    /// <summary>Returns an editable C# source document for the type with the given metadata token.</summary>
    /// <param name="memberLineOffset">Optional 1-based line offset from the focused member's declaration line to place the caret on (for example the clicked line inside a method body).</param>
    CSharpSourceDocument CreateTypeSource(LoadedAssembly assembly, int typeToken, int? focusMemberToken = null, int memberLineOffset = 0);

    /// <summary>Returns a starter C# source document for adding a new type.</summary>
    CSharpSourceDocument CreateNewTypeSource(string @namespace, string? suggestedName = null);

    /// <summary>Returns a starter C# source document for adding a new type with the given kind, modifiers and base type.</summary>
    CSharpSourceDocument CreateNewTypeSource(NewTypeOptions options);

    /// <summary>
    /// Returns a partial-class skeleton document for adding new members to an existing type. The
    /// returned document carries the existing type as hidden ContextText so new members can use
    /// existing private fields, methods and nested types while compiling.
    /// </summary>
    CSharpSourceDocument CreateAddMembersSource(LoadedAssembly assembly, int typeToken);

    /// <summary>Compiles the documents against the assembly's references without modifying the assembly.</summary>
    Task<CSharpCompileResult> CompileAsync(LoadedAssembly assembly, int typeToken, IReadOnlyList<CSharpSourceDocument> documents, CancellationToken cancellationToken = default, CSharpCompileOptions? options = null);

    /// <summary>
    /// Compiles the documents and, on success, merges the compiled type back into
    /// <paramref name="assembly"/> in place (preserving tokens where possible), marks it edited and refreshes its tree.
    /// </summary>
    Task<CSharpCompileResult> CompileAndApplyAsync(LoadedAssembly assembly, int typeToken, IReadOnlyList<CSharpSourceDocument> documents, CancellationToken cancellationToken = default, CSharpCompileOptions? options = null);

    /// <summary>Compiles the documents and adds all new top-level types they declare to the assembly.</summary>
    Task<CSharpCompileResult> CompileAndAddTypesAsync(LoadedAssembly assembly, IReadOnlyList<CSharpSourceDocument> documents, CancellationToken cancellationToken = default, CSharpCompileOptions? options = null);

    /// <summary>
    /// Returns the editable assembly-info C# source: assembly/module custom attributes,
    /// declarative security declarations and exported/forwarded types (KeepAllAttributes semantics).
    /// </summary>
    CSharpSourceDocument CreateAssemblySource(LoadedAssembly assembly);

    /// <summary>
    /// Compiles the assembly-info source and replaces the loaded assembly's/module's custom
    /// attributes, declarative security declarations and exported types. The edit is applied to
    /// a validated clone and swapped atomically; failures leave the live assembly unchanged.
    /// </summary>
    Task<CSharpCompileResult> CompileAndApplyAssemblyAsync(LoadedAssembly assembly, IReadOnlyList<CSharpSourceDocument> documents, CancellationToken cancellationToken = default, CSharpCompileOptions? options = null);

    /// <summary>
    /// Returns Roslyn-based IntelliSense completion items at the 1-based caret line/column of
    /// documents[0].Text (member access after '.', locals/parameters, members, types, namespaces,
    /// keywords). ReplaceStart/ReplaceLength are offsets in documents[0].Text to replace on accept.
    /// </summary>
    Task<IReadOnlyList<CSharpCompletionItem>> GetCompletionsAsync(
        LoadedAssembly assembly,
        int typeToken,
        IReadOnlyList<CSharpSourceDocument> documents,
        int line,
        int column,
        CancellationToken cancellationToken = default,
        CSharpCompileOptions? options = null);

    /// <summary>Returns active-parameter signature help for a call argument list at the 1-based caret line/column.</summary>
    Task<CSharpSignatureHelp?> GetSignatureHelpAsync(
        LoadedAssembly assembly,
        int typeToken,
        IReadOnlyList<CSharpSourceDocument> documents,
        int line,
        int column,
        CancellationToken cancellationToken = default,
        CSharpCompileOptions? options = null);

    /// <summary>Returns quick-info text/documentation for the symbol or literal at the 1-based caret line/column.</summary>
    Task<CSharpQuickInfo?> GetQuickInfoAsync(
        LoadedAssembly assembly,
        int typeToken,
        IReadOnlyList<CSharpSourceDocument> documents,
        int line,
        int column,
        CancellationToken cancellationToken = default,
        CSharpCompileOptions? options = null);
}

/// <summary>
/// Visual Basic compiler options for Edit Code (fmr. VisualBasicCompilerSettings).
/// </summary>
public sealed record VisualBasicCompileOptions
{
    /// <summary>Roslyn Visual Basic language version name (Latest, VisualBasic16, ...).</summary>
    public string LanguageVersion { get; init; } = "Latest";
    /// <summary>Conditional compilation symbols separated by ';' or ',' (name or name=value).</summary>
    public string PreprocessorSymbols { get; init; } = "TRACE";
    public bool Optimize { get; init; } = true;
    public bool OptionExplicit { get; init; } = true;
    public bool OptionInfer { get; init; } = true;
    public bool OptionStrict { get; init; }
    public bool OptionCompareBinary { get; init; } = true;
    public bool CheckOverflow { get; init; }
    /// <summary>Embed the Visual Basic core runtime into the temporary compilation (required on .NET Core/modern targets).</summary>
    public bool EmbedVbCoreRuntime { get; init; } = true;
    /// <summary>Alias used by the baseline Visual Basic compiler settings page.</summary>
    public bool EmbedVBRuntime { get => EmbedVbCoreRuntime; init => EmbedVbCoreRuntime = value; }
    public IReadOnlyList<string>? AdditionalReferencePaths { get; init; }
    public static VisualBasicCompileOptions Default { get; } = new();
}

/// <summary>
/// Visual Basic source editing for loaded assemblies (fmr. dnSpy.Roslyn VisualBasic compiler
/// provider + dnSpy.AsmEditor Edit Code): decompile a type/member/assembly to editable VB,
/// compile with Roslyn Visual Basic and merge the result back into the loaded module.
/// </summary>
public interface IVisualBasicEditorService
{
    VisualBasicCompileOptions DefaultCompileOptions { get; set; }
    DecompilerPreferences DecompilerPreferences { get; set; }

    CSharpSourceDocument CreateTypeSource(LoadedAssembly assembly, int typeToken, int? focusMemberToken = null, int memberLineOffset = 0);
    CSharpSourceDocument CreateNewTypeSource(string @namespace, string? suggestedName = null);
    CSharpSourceDocument CreateNewTypeSource(NewTypeOptions options);
    CSharpSourceDocument CreateAddMembersSource(LoadedAssembly assembly, int typeToken);
    CSharpSourceDocument CreateAssemblySource(LoadedAssembly assembly);

    Task<CSharpCompileResult> CompileAsync(LoadedAssembly assembly, int typeToken, IReadOnlyList<CSharpSourceDocument> documents, CancellationToken cancellationToken = default, VisualBasicCompileOptions? options = null);
    Task<CSharpCompileResult> CompileAndApplyAsync(LoadedAssembly assembly, int typeToken, IReadOnlyList<CSharpSourceDocument> documents, CancellationToken cancellationToken = default, VisualBasicCompileOptions? options = null);
    Task<CSharpCompileResult> CompileAndAddTypesAsync(LoadedAssembly assembly, IReadOnlyList<CSharpSourceDocument> documents, CancellationToken cancellationToken = default, VisualBasicCompileOptions? options = null);
    Task<CSharpCompileResult> CompileAndApplyAssemblyAsync(LoadedAssembly assembly, IReadOnlyList<CSharpSourceDocument> documents, CancellationToken cancellationToken = default, VisualBasicCompileOptions? options = null);

    Task<IReadOnlyList<CSharpCompletionItem>> GetCompletionsAsync(
        LoadedAssembly assembly, int typeToken, IReadOnlyList<CSharpSourceDocument> documents, int line, int column,
        CancellationToken cancellationToken = default, VisualBasicCompileOptions? options = null);
    Task<CSharpSignatureHelp?> GetSignatureHelpAsync(
        LoadedAssembly assembly, int typeToken, IReadOnlyList<CSharpSourceDocument> documents, int line, int column,
        CancellationToken cancellationToken = default, VisualBasicCompileOptions? options = null);
    Task<CSharpQuickInfo?> GetQuickInfoAsync(
        LoadedAssembly assembly, int typeToken, IReadOnlyList<CSharpSourceDocument> documents, int line, int column,
        CancellationToken cancellationToken = default, VisualBasicCompileOptions? options = null);
}

public enum CSharpEnterKeyRule
{
    Default,
    Always,
    Never,
    AfterFullyTypedWord,
}

public enum CSharpCommitCharacterModificationKind
{
    Add,
    Remove,
    Replace,
}

public sealed record CSharpCommitCharacterRule(
    CSharpCommitCharacterModificationKind Kind,
    IReadOnlyList<char> Characters);

/// <summary>One tagged-text fragment (for Roslyn-style classified descriptions/quick info).</summary>
public sealed record CSharpTaggedText(string Text, string? Tag = null);

public sealed record CSharpCompletionItem(
    string DisplayText,
    string InsertionText,
    string Kind,
    string? Description = null,
    int ReplaceStart = 0,
    int ReplaceLength = 0,
    int CaretOffset = 0,
    string? FilterText = null,
    string? Signature = null,
    string? ReturnType = null,
    string? XmlDocumentation = null,
    bool IsSuggestionMode = false,
    CSharpEnterKeyRule EnterKeyRule = CSharpEnterKeyRule.Default,
    IReadOnlyList<CSharpCommitCharacterRule>? CommitCharacterRules = null,
    IReadOnlyList<string>? Tags = null,
    IReadOnlyList<CSharpTaggedText>? DescriptionParts = null);

/// <summary>One parameter of a signature-help item.</summary>
public sealed record CSharpSignatureParameter(
    string Name,
    string Type,
    bool IsOptional = false,
    string? DefaultValue = null,
    string? Documentation = null);

/// <summary>One overload shown by signature help (parameter info).</summary>
public sealed record CSharpSignatureItem(
    string Signature,
    string? Documentation = null,
    IReadOnlyList<CSharpSignatureParameter>? Parameters = null,
    string? ReturnType = null,
    string? ContainingType = null,
    string? Name = null);

/// <summary>Signature-help state at the caret.</summary>
public sealed record CSharpSignatureHelp(
    IReadOnlyList<CSharpSignatureItem> Signatures,
    int ActiveSignature = 0,
    int ActiveParameter = 0);

/// <summary>One classified part of a quick-info popup (signature, usage, documentation, exception, ...).</summary>
public sealed record CSharpQuickInfoPart(string Text, string? Kind = null, IReadOnlyList<CSharpTaggedText>? Parts = null);

/// <summary>Quick-info (hover / Ctrl+K, Ctrl+I) content.</summary>
public sealed record CSharpQuickInfo(
    string Text,
    string? Documentation = null,
    string? Kind = null,
    string? Signature = null,
    IReadOnlyList<CSharpQuickInfoPart>? Parts = null);

/// <summary>Assembly editor tooling (fmr. dnSpy.AsmEditor).</summary>
public interface IAsmEditorExtension : IDnSpyExtension
{
    IILAssemblyService ILAssembly { get; }
    ICSharpEditorService CSharpEditor { get; }
    IVisualBasicEditorService VisualBasicEditor { get; }
}

// -------------------------------------------------------------------------
// Scripting extension (C# / VB Interactive)
// -------------------------------------------------------------------------

/// <summary>Color categories carried by REPL output chunks/runs.</summary>
public enum ScriptColorKind
{
    Text,
    Error,
    Warning,
    Success,
    Console,
    Keyword,
    String,
    Number,
    Comment,
    TypeName,
    MethodName,
    Local,
    Preprocessor,
    Accent,
    Muted,
}

/// <summary>A contiguous run of styled text in REPL output.</summary>
public sealed record ScriptTextRun(string Text, ScriptColorKind Color = ScriptColorKind.Text);

/// <summary>A streaming output chunk emitted while a script executes.</summary>
public sealed record ScriptOutputChunk(string Text, ScriptColorKind Color = ScriptColorKind.Text, bool IsError = false, bool IsInput = false);

public sealed record ScriptExecutionResult(
    bool Success,
    string Output,
    string? Error,
    TimeSpan Elapsed,
    IReadOnlyList<string> ReturnValues,
    IReadOnlyList<ScriptTextRun>? OutputRuns = null,
    IReadOnlyList<ScriptTextRun>? ErrorRuns = null,
    bool Cancelled = false);

/// <summary>Options controlling one script session/execution.</summary>
public sealed class ScriptExecutionOptions
{
    public IReadOnlyList<string> ReferencePaths { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Imports { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> SearchDirectories { get; init; } = Array.Empty<string>();
    public bool LoadConfig { get; init; } = true;
    public bool IncludeStateMachine { get; init; } = true;
    public Action<ScriptOutputChunk>? OnOutput { get; init; }
    public string? WorkingDirectory { get; init; }
}

/// <summary>Stateful interactive scripting session (one per language/REPL panel).</summary>
public interface IScriptingSession : IDisposable
{
    string Language { get; }
    /// <summary>First-run banner/logo text (Roslyn compiler version).</summary>
    string Logo => "";
    bool HasState { get; }
    IReadOnlyList<ScriptTextRun> HistoryOutput { get; }
    event EventHandler<ScriptOutputChunk>? OutputReceived;
    Task<ScriptExecutionResult> ExecuteAsync(string code, ScriptExecutionOptions? options = null, CancellationToken cancellationToken = default);
    Task<ScriptExecutionResult> ExecuteFileAsync(string path, ScriptExecutionOptions? options = null, CancellationToken cancellationToken = default);
    Task CancelAsync();
    Task ResetAsync(bool loadConfig = true);
    bool IsCompleteSubmission(string code);
}

/// <summary>Interactive scripting powered by Roslyn (fmr. dnSpy.Scripting.Roslyn).</summary>
public interface IScriptingExtension : IDnSpyExtension
{
    string Language => "C#";
    Task<ScriptExecutionResult> ExecuteAsync(string code, IReadOnlyList<string> referencePaths, CancellationToken cancellationToken = default);
    void Reset();

    /// <summary>Creates a fresh stateful session with globals/streaming/cancel support.</summary>
    IScriptingSession CreateSession() => new LegacyScriptingSession(this);

    Task CancelAsync() => Task.CompletedTask;
    Task ResetAsync(bool loadConfig = true) { Reset(); return Task.CompletedTask; }
    bool IsCompleteSubmission(string code) => true;

    /// <summary>Loads/parses the response file (<c>CSharpInteractive.rsp</c> / <c>VisualBasicInteractive.rsp</c>).</summary>
    Task<ScriptExecutionResult> LoadConfigAsync(string? configPath = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(new ScriptExecutionResult(true, "", null, TimeSpan.Zero, Array.Empty<string>()));
}

/// <summary>Adapter preserving the original stateless ExecuteAsync/Reset contract as a session.</summary>
public sealed class LegacyScriptingSession : IScriptingSession
{
    private readonly IScriptingExtension _extension;
    private readonly object _lock = new();
    private bool _hasState;

    public LegacyScriptingSession(IScriptingExtension extension)
    {
        _extension = extension;
    }

    public string Language => _extension.Language;
    public bool HasState { get { lock (_lock) return _hasState; } }
    public IReadOnlyList<ScriptTextRun> HistoryOutput => Array.Empty<ScriptTextRun>();
    public event EventHandler<ScriptOutputChunk>? OutputReceived;

    public async Task<ScriptExecutionResult> ExecuteAsync(string code, ScriptExecutionOptions? options = null, CancellationToken cancellationToken = default)
    {
        var result = await _extension.ExecuteAsync(code, options?.ReferencePaths ?? Array.Empty<string>(), cancellationToken).ConfigureAwait(false);
        lock (_lock)
        {
            if (result.Success)
                _hasState = true;
        }
        if (!string.IsNullOrEmpty(result.Output))
            OutputReceived?.Invoke(this, new ScriptOutputChunk(result.Output, ScriptColorKind.Text));
        if (!string.IsNullOrEmpty(result.Error))
            OutputReceived?.Invoke(this, new ScriptOutputChunk(result.Error, ScriptColorKind.Error, IsError: true));
        return result;
    }

    public async Task<ScriptExecutionResult> ExecuteFileAsync(string path, ScriptExecutionOptions? options = null, CancellationToken cancellationToken = default)
    {
        var code = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        return await ExecuteAsync(code, options, cancellationToken).ConfigureAwait(false);
    }

    public Task CancelAsync() => _extension.CancelAsync();

    public async Task ResetAsync(bool loadConfig = true)
    {
        await _extension.ResetAsync(loadConfig).ConfigureAwait(false);
        lock (_lock)
            _hasState = false;
    }

    public bool IsCompleteSubmission(string code) => _extension.IsCompleteSubmission(code);
    public void Dispose() { }
}

// -------------------------------------------------------------------------
// BAML decompiler extension
// -------------------------------------------------------------------------

public sealed record BamlDecompileResult(
    bool Success,
    string? Xaml,
    string? Error,
    string? EntryName = null,
    IReadOnlyList<string>? Warnings = null)
{
    private string? _typeName;
    /// <summary>Full type name of the root class declared by the BAML (x:Class), when known.</summary>
    public string? TypeName { get => _typeName; init => _typeName = value; }
    /// <summary>Alias for <see cref="TypeName"/> (baseline IBamlDecompiler.DecompileTypeName).</summary>
    public string? DecompileTypeName { get => _typeName; init => _typeName = value; }
    /// <summary>Assembly names referenced by the BAML stream that must be referenced by the project.</summary>
    public IReadOnlyList<string>? ReferencedAssemblies { get; init; }
}

/// <summary>Decompiles WPF BAML streams embedded in .g.resources / .baml resources (fmr. dnSpy.BamlDecompiler).</summary>
public interface IBamlDecompilerExtension : IDnSpyExtension
{
    bool IsBamlResource(LoadedAssembly assembly, string resourceName, out string? entryName);
    IReadOnlyList<string> ListBamlEntries(LoadedAssembly assembly, string resourceName);
    BamlDecompileResult Decompile(LoadedAssembly assembly, string resourceName, string? entryName = null, CancellationToken cancellationToken = default);
    BamlDecompileResult DecompileBytes(byte[] bamlBytes, LoadedAssembly? assembly, CancellationToken cancellationToken = default);

    /// <summary>Decompilation options (BAML agent implements the concrete options property).</summary>
    object? Options
    {
        get
        {
            try { return GetType().GetProperty("Options", BindingFlags.Public | BindingFlags.Instance)?.GetValue(this); }
            catch { return null; }
        }
        set
        {
            if (value is null)
                return;
            try
            {
                var property = GetType().GetProperty("Options", BindingFlags.Public | BindingFlags.Instance);
                if (property is null)
                    return;
                if (property.PropertyType.IsInstanceOfType(value))
                {
                    property.SetValue(this, value);
                    return;
                }
                var existing = property.GetValue(this);
                if (existing is null)
                {
                    existing = Activator.CreateInstance(property.PropertyType);
                    property.SetValue(this, existing);
                }
                if (existing is null)
                    return;
                foreach (var source in value.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (!source.CanRead || source.GetIndexParameters().Length > 0)
                        continue;
                    var target = existing.GetType().GetProperty(source.Name, BindingFlags.Public | BindingFlags.Instance);
                    if (target is null || !target.CanWrite)
                        continue;
                    var sourceValue = source.GetValue(value);
                    if (sourceValue is null)
                        continue;
                    try
                    {
                        if (target.PropertyType.IsInstanceOfType(sourceValue))
                            target.SetValue(existing, sourceValue);
                        else if (target.PropertyType.IsEnum && sourceValue is string enumText)
                            target.SetValue(existing, Enum.Parse(target.PropertyType, enumText, ignoreCase: true));
                    }
                    catch { }
                }
            }
            catch { }
        }
    }

    /// <summary>Disassembles a BAML stream to a readable record listing.</summary>
    BamlDecompileResult DisassembleBytes(byte[] bamlBytes, CancellationToken cancellationToken = default) =>
        DecompileBytes(bamlBytes, null, cancellationToken);

    /// <summary>Decompiles the BAML for a type name when resolvable from the assembly.</summary>
    BamlDecompileResult DecompileTypeName(byte[] bamlBytes, LoadedAssembly? assembly = null, CancellationToken cancellationToken = default) =>
        DecompileBytes(bamlBytes, assembly, cancellationToken);

    /// <summary>Assemblies referenced by the most recent BAML decompilation.</summary>
    IReadOnlyList<string> ReferencedAssemblies
    {
        get
        {
            try
            {
                var value = GetType().GetProperty("ReferencedAssemblies", BindingFlags.Public | BindingFlags.Instance)?.GetValue(this);
                if (value is IReadOnlyList<string> list)
                    return list;
                if (value is IEnumerable<string> seq)
                    return seq.ToArray();
            }
            catch { }
            return Array.Empty<string>();
        }
    }
}

// -------------------------------------------------------------------------
// Debugger / diagnostics extension
// -------------------------------------------------------------------------

public sealed record ProcessSummary(
    int Id,
    string Name,
    string? CommandLine,
    bool IsDotNet,
    string? RuntimeVersion = null);

public sealed record DebugLaunchOptions(
    string FilePath,
    string? Arguments = null,
    string? WorkingDirectory = null);

public sealed record DebugSessionInfo(
    string Id,
    int ProcessId,
    string FilePath,
    string State,
    DateTimeOffset StartedAt,
    int? ExitCode = null);

public sealed record DiagnosticsSnapshot(
    int ProcessId,
    bool Success,
    string? RuntimeVersion,
    string? ProcessArchitecture,
    string? OsDescription,
    IReadOnlyList<string> LoadedAssemblies,
    string? Error = null);

/// <summary>Process launcher, output capture and runtime diagnostics (foundation of fmr. dnSpy.Debugger).</summary>
public interface IDebuggerExtension : IDnSpyExtension
{
    IReadOnlyList<ProcessSummary> GetProcesses();
    IReadOnlyList<DebugSessionInfo> Sessions { get; }
    Task<DebugSessionInfo> LaunchAsync(DebugLaunchOptions options, CancellationToken cancellationToken = default);
    Task StopAsync(string sessionId, CancellationToken cancellationToken = default);
    Task<string?> GetOutputAsync(string sessionId, bool clear = false);
    string? GetLastError(string sessionId);
    Task<DiagnosticsSnapshot> CaptureSnapshotAsync(int processId, CancellationToken cancellationToken = default);
    event EventHandler<string>? SessionOutputReceived;
    event EventHandler<DebugSessionInfo>? SessionChanged;
}

// -------------------------------------------------------------------------
// MCP extension + in-app host contracts
// -------------------------------------------------------------------------

/// <summary>Application-side adapter used by the MCP tool service when hosted in the desktop app.</summary>
public interface IMcpApplicationHost
{
    AssemblyWorkspace Workspace { get; }
    IReadOnlyList<LoadedAssembly> GetDocuments();
    LoadedAssembly? OpenDocument(string path);
    void ConfigureDecompiler(DecompilerService decompiler);
    T InvokeOnUiThread<T>(Func<T> action);
    void ApplyRename(LoadedAssembly assembly, int token, Action rename, Action rollback, string operation);
    void RefreshTreeNode(LoadedAssembly assembly, int token, string operation);
    void RefreshDecompiledViews(LoadedAssembly assembly, string operation);
    void Log(string message);
}

/// <summary>Model Context Protocol server extension (fmr. dnSpy.Extension.MCP). Also hosts the in-app HTTP server.</summary>
public interface IMcpExtension : IDnSpyExtension
{
    bool IsRunning => false;
    string? Endpoint { get; }
    Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    Task StopAsync() => Task.CompletedTask;
    event EventHandler<string>? LogReceived { add { } remove { } }
}

// -------------------------------------------------------------------------
// Full DAP debugger (netcoredbg-backed) capability
// -------------------------------------------------------------------------

public sealed record DebugBreakpointInfo(int Id, string FilePath, int Line, bool Verified, string? Message = null);

public sealed record DebugThreadInfo(
	int Id,
	string Name,
	int? ManagedThreadId = null,
	string? Category = null,
	string? State = null,
	string? Location = null,
	string? ProcessName = null,
	int? ProcessId = null,
	string? AppDomain = null,
	int? Priority = null,
	ulong? AffinityMask = null,
	int? SuspendedCount = null,
	string? ThreadKind = null);

public sealed record DebugStackFrameInfo(int Id, string FunctionName, string? SourcePath, int Line, int Column, string ModuleName, bool IsOptimized = false, string? InstructionPointerReference = null, string? ModuleId = null, int? FunctionOffset = null, ulong? InstructionPointer = null);

public sealed record DebugScopeInfo(string Name, int VariablesReference, bool Expensive);

public sealed record DebugVariableInfo(string Name, string Value, string Type, int VariablesReference, bool HasChildren, string? MemoryReference = null);

public sealed record DebugEvaluateResult(bool Success, string? Result, string? Type, int VariablesReference, string? Error, string? MemoryReference = null);

public sealed record DebugStopEvent(
    string Reason,
    int ThreadId,
    string? Text,
    IReadOnlyList<DebugBreakpointInfo>? HitBreakpoints = null,
    string? ExceptionType = null,
    string? ExceptionModule = null,
    string? ExceptionMessage = null,
    string? ReturnValue = null);

/// <summary>
/// Full interactive debugger using the Debug Adapter Protocol with Samsung netcoredbg (MIT).
/// Supports launch/attach, breakpoints, stepping, threads, stack frames, scopes, variables and evaluation.
/// </summary>
public interface IDapDebuggerService : IDisposable
{
    /// <summary>Fired when execution stops (breakpoint, step, pause, entry, exception).</summary>
    event EventHandler<DebugStopEvent>? Stopped;
    event EventHandler? Continued;
    event EventHandler<string>? OutputReceived;
    event EventHandler<DebugSessionInfo>? SessionChanged;
    event EventHandler? Terminated;

    DebugSessionInfo? CurrentSession { get; }
    bool IsStopped { get; }
    string? FindNetCoreDbgPath();

    Task<DebugSessionInfo> LaunchAsync(string programPath, string? arguments = null, string? workingDirectory = null, bool stopAtEntry = false, CancellationToken cancellationToken = default);
    Task<DebugSessionInfo> AttachAsync(int processId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DebugBreakpointInfo>> SetBreakpointsAsync(string filePath, IReadOnlyList<int> lines, CancellationToken cancellationToken = default);
    Task ContinueAsync(CancellationToken cancellationToken = default);
    Task PauseAsync(CancellationToken cancellationToken = default);
    Task StepOverAsync(CancellationToken cancellationToken = default);
    Task StepIntoAsync(CancellationToken cancellationToken = default);
    Task StepOutAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DebugThreadInfo>> GetThreadsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DebugStackFrameInfo>> GetStackTraceAsync(int threadId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DebugScopeInfo>> GetScopesAsync(int frameId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DebugVariableInfo>> GetVariablesAsync(int variablesReference, CancellationToken cancellationToken = default);
    Task<DebugEvaluateResult> EvaluateAsync(int frameId, string expression, CancellationToken cancellationToken = default);
    Task<bool> SetVariableAsync(int variablesReference, string name, string value, CancellationToken cancellationToken = default);
    Task TerminateAsync(CancellationToken cancellationToken = default);
}

/// <summary>Debugger extension that also exposes the full DAP debugger service.</summary>
public interface IFullDebuggerExtension : IDebuggerExtension
{
    IDapDebuggerService Debugging { get; }
}
