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
    IReadOnlyList<ExtensionFeature> Features);

/// <summary>Services offered by the application host to extensions during initialization.</summary>
public interface IExtensionHost
{
    string AppVersion { get; }
    void RegisterFeature(ExtensionFeature feature);
    void Log(string message, ExtensionLogLevel level = ExtensionLogLevel.Info);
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
}

// -------------------------------------------------------------------------
// Analyzer extension
// -------------------------------------------------------------------------

/// <summary>Call-graph and reference analyzer (fmr. dnSpy.Analyzer).</summary>
public interface IAnalyzerExtension : IDnSpyExtension
{
    AnalysisResult Analyze(AssemblyWorkspace workspace, AssemblyTreeNode node, CancellationToken cancellationToken = default);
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
    IReadOnlyList<string>? Tags = null);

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

/// <summary>Quick-info (hover / Ctrl+K, Ctrl+I) content.</summary>
public sealed record CSharpQuickInfo(
    string Text,
    string? Documentation = null,
    string? Kind = null,
    string? Signature = null);

/// <summary>Assembly editor tooling (fmr. dnSpy.AsmEditor).</summary>
public interface IAsmEditorExtension : IDnSpyExtension
{
    IILAssemblyService ILAssembly { get; }
    ICSharpEditorService CSharpEditor { get; }
}

// -------------------------------------------------------------------------
// C# scripting extension
// -------------------------------------------------------------------------

public sealed record ScriptExecutionResult(
    bool Success,
    string Output,
    string? Error,
    TimeSpan Elapsed,
    IReadOnlyList<string> ReturnValues);

/// <summary>C# interactive scripting powered by Roslyn (fmr. dnSpy.Scripting.Roslyn).</summary>
public interface IScriptingExtension : IDnSpyExtension
{
    Task<ScriptExecutionResult> ExecuteAsync(string code, IReadOnlyList<string> referencePaths, CancellationToken cancellationToken = default);
    void Reset();
}

// -------------------------------------------------------------------------
// BAML decompiler extension
// -------------------------------------------------------------------------

public sealed record BamlDecompileResult(
    bool Success,
    string? Xaml,
    string? Error,
    string? EntryName = null,
    IReadOnlyList<string>? Warnings = null);

/// <summary>Decompiles WPF BAML streams embedded in .g.resources / .baml resources (fmr. dnSpy.BamlDecompiler).</summary>
public interface IBamlDecompilerExtension : IDnSpyExtension
{
    bool IsBamlResource(LoadedAssembly assembly, string resourceName, out string? entryName);
    IReadOnlyList<string> ListBamlEntries(LoadedAssembly assembly, string resourceName);
    BamlDecompileResult Decompile(LoadedAssembly assembly, string resourceName, string? entryName = null, CancellationToken cancellationToken = default);
    BamlDecompileResult DecompileBytes(byte[] bamlBytes, LoadedAssembly? assembly, CancellationToken cancellationToken = default);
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
// MCP extension marker
// -------------------------------------------------------------------------

/// <summary>Model Context Protocol server extension (fmr. dnSpy.Extension.MCP). The stdio server runs via dnspy-cli mcp.</summary>
public interface IMcpExtension : IDnSpyExtension
{
}

// -------------------------------------------------------------------------
// Full DAP debugger (netcoredbg-backed) capability
// -------------------------------------------------------------------------

public sealed record DebugBreakpointInfo(int Id, string FilePath, int Line, bool Verified, string? Message = null);

public sealed record DebugThreadInfo(int Id, string Name);

public sealed record DebugStackFrameInfo(int Id, string FunctionName, string? SourcePath, int Line, int Column, string ModuleName, bool IsOptimized = false);

public sealed record DebugScopeInfo(string Name, int VariablesReference, bool Expensive);

public sealed record DebugVariableInfo(string Name, string Value, string Type, int VariablesReference, bool HasChildren);

public sealed record DebugEvaluateResult(bool Success, string? Result, string? Type, int VariablesReference, string? Error);

public sealed record DebugStopEvent(string Reason, int ThreadId, string? Text, IReadOnlyList<DebugBreakpointInfo>? HitBreakpoints = null);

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
