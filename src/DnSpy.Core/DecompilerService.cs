using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.Transforms;
using ICSharpCode.Decompiler.Documentation;
using ICSharpCode.Decompiler.Disassembler;
using ICSharpCode.Decompiler.Metadata;
using dnlib.DotNet;
using dnlib.DotNet.MD;

namespace DnSpy.Core;

public enum DecompilerLanguage
{
    CSharp,
    IL,
    VisualBasic,
    /// <summary>IL disassembly with decompiled C# method bodies interleaved as comments (fmr. IL with C#).</summary>
    Mixed,
}

public sealed record DecompileResult(
    string Text,
    string? Error,
    DecompilerLanguage Language,
    TimeSpan Elapsed,
    IReadOnlyDictionary<int, int>? TokenLines = null)
{
    public bool Success => Error is null;
    public string LanguageDisplayName => Language switch
    {
        DecompilerLanguage.CSharp => "C#",
        DecompilerLanguage.VisualBasic => "VB",
        DecompilerLanguage.Mixed => "IL with C#",
        _ => "IL",
    };

    /// <summary>1-based declaration line for a metadata token, when token comments were injected.</summary>
    public int? GetTokenLine(int token) =>
        TokenLines is not null && TokenLines.TryGetValue(token, out var line) ? line : null;
}

/// <summary>
/// User-adjustable decompiler options applied to every new decompilation. C# options map to
/// ICSharpCode.Decompiler <see cref="DecompilerSettings"/> properties; IL options map to
/// <see cref="ReflectionDisassembler"/> properties.
/// </summary>
public sealed class DecompilerPreferences
{
    // ---- C# decompiler (DecompilerSettings) ----
    public bool ShowXmlDocumentation { get; set; } = true;
    public bool UseDebugSymbols { get; set; } = true;
    public bool DecompileMemberBodies { get; set; } = true;
    public bool UsingDeclarations { get; set; } = true;
    public bool UsingStatement { get; set; } = true;
    public bool ForEachStatement { get; set; } = true;
    public bool LockStatement { get; set; } = true;
    public bool SwitchStatementOnString { get; set; } = true;
    public bool QueryExpressions { get; set; } = true;
    public bool AutomaticProperties { get; set; } = true;
    public bool AutomaticEvents { get; set; } = true;
    public bool AnonymousMethods { get; set; } = true;
    public bool ExpressionTrees { get; set; } = true;
    public bool YieldReturn { get; set; } = true;
    public bool AsyncAwait { get; set; } = true;
    public bool AsyncEnumerator { get; set; } = true;
    public bool StringInterpolation { get; set; } = true;
    public bool SwitchExpressions { get; set; } = true;
    public bool RecursivePatternMatching { get; set; } = true;
    public bool Ranges { get; set; } = true;
    public bool FunctionPointers { get; set; } = true;
    /// <summary>Emit calli as a function-pointer invocation expression instead of pseudo `calli(...)` syntax (baseline default false).</summary>
    public bool EmitCalliAsInvocationExpression { get; set; }
    public bool RequiredMembers { get; set; } = true;
    public bool InitAccessors { get; set; } = true;
    public bool RecordClasses { get; set; } = true;
    public bool RecordStructs { get; set; } = true;
    public bool ParamsCollections { get; set; } = true;
    public bool RefReadOnlyParameters { get; set; } = true;
    public bool ScopedRef { get; set; } = true;
    public bool Utf8StringLiterals { get; set; } = true;
    public bool FirstClassSpanTypes { get; set; } = true;
    public bool PrimaryConstructorSyntax { get; set; } = true;
    public bool NullableReferenceTypes { get; set; } = true;
    public bool FileScopedNamespaces { get; set; } = true;
    public bool Deconstruction { get; set; } = true;
    public bool FoldBraces { get; set; }
    public bool ExpandMemberDefinitions { get; set; }
    public bool ExpandUsingDeclarations { get; set; }
    public bool AlwaysUseBraces { get; set; } = true;
    public bool SortCustomAttributes { get; set; }
    /// <summary>Sort members within each type (methods/constructors, properties/indexers, events, fields, nested types) by name.</summary>
    public bool SortMembers { get; set; }
    /// <summary>Place <c>System</c> using directives before other namespaces when sorting usings (default true).</summary>
    public bool SortSystemUsingStatementsFirst { get; set; } = true;
    /// <summary>Keep field/property initializers on declarations instead of moving assignments into constructors (default true).</summary>
    public bool AllowFieldInitializers { get; set; } = true;
    /// <summary>Remove a single empty default constructor declaration (default true, matching dnSpy baseline).</summary>
    public bool RemoveEmptyDefaultConstructors { get; set; } = true;
    /// <summary>Add the <c>internal</c> modifier to non-public top-level types (default true).</summary>
    public bool TypeAddInternalModifier { get; set; } = true;
    /// <summary>Add the <c>private</c> modifier to private type members (default true).</summary>
    public bool MemberAddPrivateModifier { get; set; } = true;
    /// <summary>Emit dnSpy-style token/RID/RVA/file-offset comments before C# types and members (default true).</summary>
    public bool ShowTokenAndRvaComments { get; set; } = true;
    /// <summary>Add a namespace to types whose short name is ambiguous or conflicts with a member/type parameter (default true).</summary>
    public bool FullyQualifyAmbiguousTypeNames { get; set; } = true;
    /// <summary>Add namespaces to all non-builtin type references (default false).</summary>
    public bool FullyQualifyAllTypes { get; set; }
    /// <summary>Show hidden compiler-generated types/members by disabling the decompiler hiding/pattern transforms (default false).</summary>
    public bool ForceShowAllMembers { get; set; }
    /// <summary>Order methods, properties and events in source metadata order (default true).</summary>
    public bool UseSourceCodeOrder { get; set; } = true;
    /// <summary>Emit one custom attribute per line instead of combining attributes into one section (default true).</summary>
    public bool OneCustomAttributePerLine { get; set; } = true;
    /// <summary>Format integral C# literals in hexadecimal (values above 9, default false).</summary>
    public bool HexadecimalNumbers { get; set; }
    /// <summary>Insert optional parentheses for readability in decompiled C# expressions (default true).</summary>
    public bool InsertParenthesesForReadability { get; set; } = true;
    /// <summary>String used for one indentation level in decompiled C# and Visual Basic output (default tab).</summary>
    public string IndentationString { get; set; } = "\t";
    /// <summary>Emit object/collection initializers (default true).</summary>
    public bool ObjectOrCollectionInitializers { get; set; } = true;
    /// <summary>Introduce increment/decrement operators where possible (default true).</summary>
    public bool IntroduceIncrementAndDecrement { get; set; } = true;
    /// <summary>Use assignment expressions in the decompiled C# output where possible (default true).</summary>
    public bool MakeAssignmentExpressions { get; set; } = true;
    /// <summary>Always create an exception variable for typed catch clauses other than object (default false).</summary>
    public bool AlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject { get; set; }
    /// <summary>Remove generated delegate constructor classes where possible (default true).</summary>
    public bool RemoveNewDelegateClass { get; set; } = true;
    /// <summary>Maximum number of array elements printed inline (default 10000).</summary>
    public int MaxArrayElements { get; set; } = 10000;
    /// <summary>Maximum string literal length before truncation (default 10000).</summary>
    public int MaxStringLength { get; set; } = 10000;

    private int[] _decompilationOrder = [4, 3, 2, 1, 0];

    /// <summary>Category order (Methods=4, Properties=3, Events=2, Fields=1, NestedTypes=0) for non-source ordering.</summary>
    public IReadOnlyList<int> DecompilationOrder => _decompilationOrder;

    public void SetDecompilationOrder(IReadOnlyList<int>? order)
    {
        if (order is null || order.Count != 5)
            return;
        var seen = new bool[5];
        var copy = new int[5];
        for (var i = 0; i < 5; i++)
        {
            var value = order[i];
            if (value < 0 || value > 4 || seen[value])
                return;
            seen[value] = true;
            copy[i] = value;
        }
        _decompilationOrder = copy;
    }

    // ---- IL disassembler (ReflectionDisassembler) ----
    public bool ILShowMetadataTokens { get; set; } = true;
    /// <summary>Emit dnSpy-style token/RID/RVA/file-offset comments before IL definitions (default true).</summary>
    public bool ILShowTokenAndRvaComments { get; set; } = true;
    public bool ILShowMetadataTokensInBase10 { get; set; }
    public bool ILShowRawRVAOffsetAndBytes { get; set; }
    public bool ILExpandMemberDefinitions { get; set; }
    public bool ILDecodeCustomAttributeBlobs { get; set; } = true;
    public bool ILDetectControlStructure { get; set; } = true;
    public bool ILShowSequencePoints { get; set; }
    // Baseline IL (ILSpy) options.
    public bool ILShowXmlDocumentation { get; set; } = true;
    public bool ILShowInstructionBytes { get; set; } = true;
    public bool ILShowOpCodeComments { get; set; }
    public bool ILSortMembers { get; set; }
    public bool ILShowLineNumbersAndFilenames { get; set; } = true;
    public bool ILHexadecimalNumbers { get; set; }
    /// <summary>Show decompiler-generated IL comments (token/RVA/XML docs/opcode comments).</summary>
    public bool ILShowILComments { get; set; } = true;
    /// <summary>Maximum IL string literal length (baseline ILSettings.MaxStringLength, default 10000).</summary>
    public int ILMaxStringLength { get; set; } = 10000;
}

/// <summary>Produces C# or IL for any entity in a <see cref="LoadedAssembly"/>.</summary>
public sealed class DecompilerService
{
    public const string Version = "ICSharpCode.Decompiler 11.3.0";
    public DecompilerPreferences Preferences { get; } = new();

    /// <summary>
    /// Optional provider of additional assembly paths (usually the workspace's loaded assemblies).
    /// Kept for host compatibility; native Visual Basic output no longer uses Roslyn references.
    /// </summary>
    public Func<IEnumerable<string>>? ReferenceAssemblyProvider { get; set; }

    private const int DecompileCacheLimit = 128;
    private static readonly ConcurrentDictionary<string, DecompileResult> DecompileCache = new(StringComparer.Ordinal);
    // Serializes concurrent decompilations of the same entity so rapid explorer clicks
    // share one computation instead of launching duplicate CPU-heavy decompiles.
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> DecompileLocks = new(StringComparer.Ordinal);
    private static PropertyInfo[]? _preferenceProperties;

    public DecompileResult Decompile(LoadedAssembly assembly, int token, DecompilerLanguage language, CancellationToken cancellationToken = default) =>
        Decompile(assembly, token, language, null, cancellationToken);

    /// <summary>Decompiles a token from a specific module of a (possibly multi-module) assembly.</summary>
    public DecompileResult Decompile(LoadedAssembly assembly, int token, DecompilerLanguage language, ModuleDef? module, CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var owningModule = module is not null && assembly.GetModuleIndex(module) >= 0
            ? module
            : assembly.FindModuleForToken(token, preferredModule: module) ?? assembly.Module;
        try
        {
            string? cacheKey = null;
            if (!string.IsNullOrWhiteSpace(assembly.Path))
            {
                cacheKey = TryBuildCacheKey(assembly, owningModule, token, language);
                if (cacheKey is not null && DecompileCache.TryGetValue(cacheKey, out var cached))
                    return cached with { Elapsed = sw.Elapsed };
            }
            SemaphoreSlim? gate = cacheKey is null ? null : DecompileLocks.GetOrAdd(cacheKey, static _ => new SemaphoreSlim(1, 1));
            bool gateEntered = false;
            try
            {
                if (gate is not null)
                {
                    gate.Wait(cancellationToken);
                    gateEntered = true;
                    if (DecompileCache.TryGetValue(cacheKey!, out var raced))
                        return raced with { Elapsed = sw.Elapsed };
                }
                var decompiled = language switch
                {
                    DecompilerLanguage.CSharp => DecompileCSharpToken(assembly, owningModule, token, cancellationToken),
                    DecompilerLanguage.VisualBasic => DecompileVisualBasicToken(assembly, owningModule, token, cancellationToken),
                    DecompilerLanguage.Mixed => DecompileMixedToken(assembly, owningModule, token, cancellationToken),
                    _ => DecompileILToken(assembly, owningModule, token, cancellationToken),
                };
                var result = new DecompileResult(decompiled.Text, decompiled.Error, language, sw.Elapsed, decompiled.TokenLines);
                if (cacheKey is not null)
                {
                    if (DecompileCache.Count >= DecompileCacheLimit)
                        DecompileCache.Clear();
                    DecompileCache[cacheKey] = result;
                }
                return result;
            }
            finally
            {
                if (gateEntered)
                    gate!.Release();
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var comment = language == DecompilerLanguage.VisualBasic ? "'" : "//";
            var error = $"{comment} Failed to decompile 0x{token:X8} ({language}) in {owningModule.Name}: {ex.Message}";
            return new DecompileResult(error, ex.Message, language, sw.Elapsed);
        }
    }

    private string? TryBuildCacheKey(LoadedAssembly assembly, ModuleDef module, int token, DecompilerLanguage language) =>
        TryBuildCacheKey(assembly, module, language, token.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private string? TryBuildCacheKey(LoadedAssembly assembly, DecompilerLanguage language, string targetKey) =>
        TryBuildCacheKey(assembly, assembly.Module, language, targetKey);

    private string? TryBuildCacheKey(LoadedAssembly assembly, ModuleDef module, DecompilerLanguage language, string targetKey)
    {
        try
        {
            var modulePath = assembly.GetModulePath(module);
            var bytes = assembly.GetInMemoryModuleBytes(module);
            string prefix;
            if (bytes is not null)
            {
                prefix = $"{assembly.Id}|{module.Name}|edited:{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(bytes)}:{bytes.Length}";
            }
            else
            {
                var info = new FileInfo(modulePath);
                if (!info.Exists)
                    return null;
                prefix = $"{modulePath}|{info.LastWriteTimeUtc.Ticks}|{info.Length}";
            }
            var props = _preferenceProperties ??= typeof(DecompilerPreferences)
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .OrderBy(p => p.Name, StringComparer.Ordinal)
                .ToArray();
            var sb = new StringBuilder(256);
            sb.Append(prefix).Append('|')
                .Append((int)language).Append('|').Append(targetKey);
            foreach (var prop in props)
            {
                sb.Append('|').Append(prop.Name).Append('=');
                var value = prop.GetValue(Preferences);
                if (value is System.Collections.IEnumerable enumerable and not string)
                {
                    sb.Append('[');
                    foreach (var item in enumerable)
                        sb.Append(item).Append(',');
                    sb.Append(']');
                }
                else
                {
                    sb.Append(value);
                }
            }
            return sb.ToString();
        }
        catch
        {
            return null;
        }
    }

    public DecompileResult DecompileAssembly(LoadedAssembly assembly, DecompilerLanguage language, CancellationToken cancellationToken = default) =>
        DecompileAssembly(assembly, null, language, cancellationToken);

    /// <summary>Decompiles one module of a (possibly multi-module) assembly as a single file.</summary>
    public DecompileResult DecompileAssembly(LoadedAssembly assembly, ModuleDef? module, DecompilerLanguage language, CancellationToken cancellationToken = default)
    {
        var owningModule = module is not null && assembly.GetModuleIndex(module) >= 0 ? module : assembly.Module;
        var sw = Stopwatch.StartNew();
        string? cacheKey = null;
        if (!assembly.HasInMemoryEdits && !string.IsNullOrWhiteSpace(assembly.Path))
        {
            cacheKey = TryBuildCacheKey(assembly, owningModule, language, "assembly");
            if (cacheKey is not null && DecompileCache.TryGetValue(cacheKey, out var cached))
                return cached with { Elapsed = sw.Elapsed };
        }
        try
        {
            string text;
            string? error = null;
            if (language == DecompilerLanguage.CSharp)
            {
                text = NormalizeLineEndings(RunCSharpDecompile(assembly, owningModule, decompiler => decompiler.DecompileWholeModuleAsSingleFile()));
                if (Preferences.ShowTokenAndRvaComments)
                    text = DecompilerTokenComments.InjectCSharp(text, owningModule).Text;
                text = NormalizeOutputText(text);
            }
            else if (language == DecompilerLanguage.VisualBasic)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var tree = RunCSharpDecompileTree(assembly, owningModule, decompiler => decompiler.DecompileWholeModuleAsSingleFile(), visualBasic: true);
                cancellationToken.ThrowIfCancellationRequested();
                var native = PrintVisualBasicTree(owningModule, tree, includeTokenComments: Preferences.ShowTokenAndRvaComments, cancellationToken);
                text = NormalizeOutputText(native);
            }
            else
            {
                text = DecompileILAssembly(assembly, owningModule, cancellationToken);
                using var peFile = CreatePEImage(assembly, owningModule);
                var xmlDocs = Preferences.ILShowILComments && Preferences.ILShowXmlDocumentation ? CreateILXmlDocLookup(peFile) : null;
                if (Preferences.ILShowILComments && (Preferences.ILShowTokenAndRvaComments || xmlDocs is not null))
                {
                    text = DecompilerTokenComments.InjectIL(
                        text,
                        owningModule,
                        fallbackToken: null,
                        includeTokenComments: Preferences.ILShowTokenAndRvaComments,
                        extraComments: xmlDocs).Text;
                }
                text = ApplyILPostProcessing(text, Preferences);
                if (language == DecompilerLanguage.Mixed)
                    text = InjectMixedMethodBodies(assembly, owningModule, text, null, cancellationToken);
                text = NormalizeOutputText(text);
            }
            IReadOnlyDictionary<int, int>? assemblyTokenLines = null;
            if (language == DecompilerLanguage.VisualBasic && error is null && Preferences.ShowTokenAndRvaComments)
            {
                var parsed = VisualBasicDecompiler.ParseTokenLines(text);
                if (parsed.Count > 0)
                    assemblyTokenLines = AddAccessorTokenLines(owningModule, parsed);
            }
            var result = new DecompileResult(text, error, language, sw.Elapsed, assemblyTokenLines);
            if (cacheKey is not null && error is null)
            {
                if (DecompileCache.Count >= DecompileCacheLimit)
                    DecompileCache.Clear();
                DecompileCache[cacheKey] = result;
            }
            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var comment = language == DecompilerLanguage.VisualBasic ? "'" : "//";
            var message = $"{comment} Failed to decompile module ({language}): {ex.Message}";
            return new DecompileResult(message, ex.Message, language, sw.Elapsed);
        }
    }

    /// <summary>Creates the ICSharpCode.Decompiler settings from the current preferences.</summary>
    public DecompilerSettings CreateSettings() => CreateSettings(Preferences);

    /// <summary>Creates ICSharpCode.Decompiler settings for the given preference snapshot.</summary>
    public static DecompilerSettings CreateSettings(DecompilerPreferences p)
    {
        ArgumentNullException.ThrowIfNull(p);
        var settings = new DecompilerSettings(LanguageVersion.Latest)
        {
            ThrowOnAssemblyResolveErrors = false,
            UseSdkStyleProjectFormat = true,
            NativeIntegers = true,
            NumericIntPtr = true,
            ShowXmlDocumentation = p.ShowXmlDocumentation,
            UseDebugSymbols = p.UseDebugSymbols,
            DecompileMemberBodies = p.DecompileMemberBodies,
            UsingDeclarations = p.UsingDeclarations,
            UsingStatement = p.UsingStatement,
            ForEachStatement = p.ForEachStatement,
            LockStatement = p.LockStatement,
            SwitchStatementOnString = p.SwitchStatementOnString,
            QueryExpressions = p.QueryExpressions,
            AutomaticProperties = p.AutomaticProperties,
            AutomaticEvents = p.AutomaticEvents,
            AnonymousMethods = p.AnonymousMethods,
            ExpressionTrees = p.ExpressionTrees,
            YieldReturn = p.YieldReturn,
            AsyncAwait = p.AsyncAwait,
            AsyncEnumerator = p.AsyncEnumerator,
            StringInterpolation = p.StringInterpolation,
            SwitchExpressions = p.SwitchExpressions,
            RecursivePatternMatching = p.RecursivePatternMatching,
            Ranges = p.Ranges,
            FunctionPointers = p.FunctionPointers,
            RequiredMembers = p.RequiredMembers,
            InitAccessors = p.InitAccessors,
            RecordClasses = p.RecordClasses,
            RecordStructs = p.RecordStructs,
            ParamsCollections = p.ParamsCollections,
            RefReadOnlyParameters = p.RefReadOnlyParameters,
            ScopedRef = p.ScopedRef,
            Utf8StringLiterals = p.Utf8StringLiterals,
            FirstClassSpanTypes = p.FirstClassSpanTypes,
            UsePrimaryConstructorSyntaxForNonRecordTypes = p.PrimaryConstructorSyntax,
            NullableReferenceTypes = p.NullableReferenceTypes,
            FileScopedNamespaces = p.FileScopedNamespaces,
            Deconstruction = p.Deconstruction,
            FoldBraces = p.FoldBraces,
            ExpandMemberDefinitions = p.ExpandMemberDefinitions,
            ExpandUsingDeclarations = p.ExpandUsingDeclarations,
            AlwaysUseBraces = p.AlwaysUseBraces,
            SortCustomAttributes = p.SortCustomAttributes,
            ObjectOrCollectionInitializers = p.ObjectOrCollectionInitializers,
            IntroduceIncrementAndDecrement = p.IntroduceIncrementAndDecrement,
            MakeAssignmentExpressions = p.MakeAssignmentExpressions,
        };
        // Baseline layout defaults: tab indentation rendered at width 4, one blank line
        // between members/types and after usings, and no trailing whitespace on lines.
        var formatting = settings.CSharpFormattingOptions;
        formatting.IndentationString = string.IsNullOrEmpty(p.IndentationString) ? "\t" : p.IndentationString;
        formatting.RemoveEndOfLineWhiteSpace = true;
        formatting.MinimumBlankLinesAfterUsings = 1;
        formatting.MinimumBlankLinesBetweenMembers = 1;
        formatting.MinimumBlankLinesBetweenTypes = 1;
        if (p.ForceShowAllMembers)
            ApplyForceShowAllMembers(settings);
        return settings;
    }

    private static void ApplyForceShowAllMembers(DecompilerSettings settings)
    {
        // ICSharpCode.Decompiler 11.3 couples hiding compiler-generated members/types to the
        // language-feature flags used to transform them. Disabling those flags makes the hidden
        // state machines, display classes, backing fields and helper methods visible again.
        settings.AsyncAwait = false;
        settings.AsyncEnumerator = false;
        settings.AnonymousMethods = false;
        settings.LocalFunctions = false;
        settings.YieldReturn = false;
        settings.AutomaticProperties = false;
        settings.AutomaticEvents = false;
        settings.GetterOnlyAutomaticProperties = false;
        settings.SwitchStatementOnString = false;
        settings.ArrayInitializers = false;
        settings.AnonymousTypes = false;
        settings.Dynamic = false;
        settings.FixedBuffers = false;
        settings.InlineArrays = false;
        settings.ExtensionMembers = false;
        settings.FieldKeyword = false;
        settings.UsePrimaryConstructorSyntaxForNonRecordTypes = false;
    }

    /// <summary>Applies dnSpy layout post-transforms to a C# decompiler instance.</summary>
    public static void ConfigureDecompiler(CSharpDecompiler decompiler, DecompilerPreferences p) =>
        ConfigureDecompiler(decompiler, p, visualBasic: false);

    /// <summary>Applies dnSpy layout post-transforms to a C# decompiler instance.</summary>
    public static void ConfigureDecompiler(CSharpDecompiler decompiler, DecompilerPreferences p, bool visualBasic)
    {
        ArgumentNullException.ThrowIfNull(decompiler);
        ArgumentNullException.ThrowIfNull(p);
        decompiler.AstTransforms.Add(new DecompilerLayoutTransform(p, visualBasic));
    }

    public static string DescribeSettings() => $"{Version} · C# {LanguageVersion.Latest}";

    /// <summary>Copies every public writable preference property from <paramref name="source"/> to <paramref name="destination"/>.</summary>
    public static void CopyPreferences(DecompilerPreferences source, DecompilerPreferences destination)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        foreach (var property in typeof(DecompilerPreferences).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanRead || !property.CanWrite)
                continue;
            if (property.PropertyType == typeof(IReadOnlyList<int>))
            {
                destination.SetDecompilationOrder(source.DecompilationOrder);
                continue;
            }
            property.SetValue(destination, property.GetValue(source));
        }
    }

    /// <summary>Decompiles only the assembly/module attributes of a module in Visual Basic.</summary>
    public string DecompileAssemblyAttributesVisualBasic(LoadedAssembly assembly, ModuleDef module, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var tree = RunCSharpDecompileTree(assembly, module, decompiler => decompiler.DecompileModuleAndAssemblyAttributes(), visualBasic: true);
        cancellationToken.ThrowIfCancellationRequested();
        return NormalizeOutputText(PrintVisualBasicTree(module, tree, Preferences.ShowTokenAndRvaComments, cancellationToken));
    }

    private CSharpDecompiler CreateCSharpDecompiler(LoadedAssembly assembly, ModuleDef module, DecompilerSettings settings, bool visualBasic = false)
    {
        var decompiler = new CSharpDecompiler(assembly.GetModulePath(module), CreateAssemblyResolver(assembly, module), settings);
        ConfigureDecompiler(decompiler, Preferences, visualBasic);
        return decompiler;
    }

    private string RunCSharpDecompile(LoadedAssembly assembly, Func<CSharpDecompiler, ICSharpCode.Decompiler.CSharp.Syntax.SyntaxTree> decompile) =>
        RunCSharpDecompile(assembly, assembly.Module, decompile);

    private string RunCSharpDecompile(LoadedAssembly assembly, ModuleDef module, Func<CSharpDecompiler, ICSharpCode.Decompiler.CSharp.Syntax.SyntaxTree> decompile)
    {
        var settings = CreateSettings();
        var tree = RunCSharpDecompileTree(assembly, module, decompile, settings);
        return DecompilerAstPostProcessor.Render(tree, Preferences, settings);
    }

    private ICSharpCode.Decompiler.CSharp.Syntax.SyntaxTree RunCSharpDecompileTree(
        LoadedAssembly assembly,
        ModuleDef module,
        Func<CSharpDecompiler, ICSharpCode.Decompiler.CSharp.Syntax.SyntaxTree> decompile,
        DecompilerSettings? settingsOverride = null,
        bool visualBasic = false)
    {
        // When the in-memory dnlib module has edits, decompile a serialized snapshot of it so
        // renames are reflected immediately, without forcing the user to save first.
        var bytes = assembly.GetInMemoryModuleBytes(module);
        var modulePath = assembly.GetModulePath(module);
        var settings = settingsOverride ?? CreateSettings();
        ICSharpCode.Decompiler.CSharp.Syntax.SyntaxTree tree;
        if (bytes is null)
        {
            tree = decompile(CreateCSharpDecompiler(assembly, module, settings, visualBasic));
        }
        else
        {
            using var peFile = new PEFile(modulePath, new MemoryStream(bytes), PEStreamOptions.PrefetchEntireImage);
            var editedDecompiler = new CSharpDecompiler(peFile, CreateAssemblyResolver(assembly, module), settings);
            ConfigureDecompiler(editedDecompiler, Preferences, visualBasic);
            tree = decompile(editedDecompiler);
        }
        DecompilerAstPostProcessor.Apply(tree, Preferences, settings);
        return tree;
    }

    private static PEFile CreatePEImage(LoadedAssembly assembly) => CreatePEImage(assembly, assembly.Module);

    private static PEFile CreatePEImage(LoadedAssembly assembly, ModuleDef module)
    {
        var modulePath = assembly.GetModulePath(module);
        var bytes = assembly.GetInMemoryModuleBytes(module);
        return bytes is null
            ? new PEFile(modulePath)
            : new PEFile(modulePath, new MemoryStream(bytes), PEStreamOptions.PrefetchEntireImage);
    }

    private sealed record DecompiledTokenText(string Text, IReadOnlyDictionary<int, int>? TokenLines = null, string? Error = null);

    private DecompiledTokenText DecompileCSharpToken(LoadedAssembly assembly, ModuleDef module, int token, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var handle = MetadataTokens.EntityHandle(token);
        var text = NormalizeLineEndings(RunCSharpDecompile(assembly, module, decompiler => decompiler.Decompile(handle)));
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyDictionary<int, int>? tokenLines = null;
        if (Preferences.ShowTokenAndRvaComments)
        {
            IMDTokenProvider? fallback = LoadedAssembly.ResolveToken(module, token);
            var application = DecompilerTokenComments.InjectCSharp(text, module, fallback);
            text = application.Text;
            tokenLines = AddAccessorTokenLines(module, application.TokenLines);
        }
        return new DecompiledTokenText(NormalizeOutputText(text), tokenLines);
    }

    private DecompiledTokenText DecompileMixedToken(LoadedAssembly assembly, ModuleDef module, int token, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var il = DecompileILToken(assembly, module, token, cancellationToken);
        var table = MDToken.ToTable(token);
        IEnumerable<MethodDef>? methods = null;
        try
        {
            var rid = token & 0x00FFFFFF;
            switch (table)
            {
                case Table.Method:
                    var resolvedMethod = module.ResolveToken(token) as MethodDef;
                    methods = resolvedMethod is not null ? new[] { resolvedMethod } : null;
                    break;
                case Table.TypeDef:
                    var type = module.ResolveToken(token) as TypeDef;
                    methods = type?.Methods.ToList();
                    break;
                case Table.Assembly:
                case Table.Module:
                    methods = module.GetTypes().SelectMany(t => t.Methods).ToList();
                    break;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            methods = null;
        }
        var text = methods is null
            ? il.Text
            : InjectMixedMethodBodies(assembly, module, il.Text, methods.ToList(), cancellationToken);
        return new DecompiledTokenText(NormalizeOutputText(text), il.TokenLines, il.Error);
    }

    /// <summary>
    /// Inserts decompiled C# method bodies as comment blocks before each IL <c>.method</c>
    /// declaration (the practical equivalent of dnSpy's IL-with-C# method body disassembler).
    /// </summary>
    private string InjectMixedMethodBodies(
        LoadedAssembly assembly,
        ModuleDef module,
        string ilText,
        IReadOnlyList<MethodDef>? methods,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(ilText) || !ilText.Contains(".method", StringComparison.Ordinal))
            return ilText;
        var candidates = methods ?? module.GetTypes().SelectMany(t => t.Methods).ToList();
        var byName = new Dictionary<string, Queue<MethodDef>>(StringComparer.Ordinal);
        foreach (var method in candidates)
        {
            var name = method.Name?.String ?? "";
            if (!byName.TryGetValue(name, out var queue))
                byName[name] = queue = new Queue<MethodDef>();
            queue.Enqueue(method);
        }
        var lines = ilText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var output = new List<string>(lines.Length + 64);
        var used = new HashSet<MethodDef>();
        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith(".method", StringComparison.Ordinal))
            {
                var method = PickMixedMethod(line, candidates, byName, used);
                if (method is not null)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var csharp = TryDecompileMethodBodyForMixed(assembly, module, method, cancellationToken);
                    if (!string.IsNullOrWhiteSpace(csharp))
                    {
                        output.Add("// C#:");
                        foreach (var csharpLine in csharp.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
                        {
                            var trimmedCs = csharpLine.TrimEnd();
                            if (trimmedCs.Length == 0)
                                output.Add("//");
                            else
                                output.Add("// " + trimmedCs);
                        }
                        output.Add("//");
                    }
                }
            }
            output.Add(line);
        }
        return string.Join('\n', output);
    }

    private static MethodDef? PickMixedMethod(
        string ilMethodLine,
        IReadOnlyList<MethodDef> candidates,
        Dictionary<string, Queue<MethodDef>> byName,
        HashSet<MethodDef> used)
    {
        // Try to derive the method name from ".method ... Name(" (also handles constructors).
        var openParen = ilMethodLine.IndexOf('(');
        var head = openParen > 0 ? ilMethodLine[..openParen] : ilMethodLine;
        var tokens = head.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = tokens.Length - 1; i >= 0; i--)
        {
            var token = tokens[i].Trim();
            if (token.Length == 0 || token.StartsWith(".", StringComparison.Ordinal))
                continue;
            if (token is "instance" or "static" or "public" or "private" or "protected" or "internal" or "virtual" or "abstract" or "final" or "hidebysig" or "specialname" or "rtspecialname" or "cil" or "managed" or "newsact" or "strict" or "noinline" or "aggressiveinlining" or "dllimport" or "runtime")
                continue;
            // Method name may be quoted or include generic arity.
            var name = token.Trim('\'');
            if (byName.TryGetValue(name, out var queue))
            {
                while (queue.Count > 0)
                {
                    var method = queue.Dequeue();
                    if (used.Add(method))
                        return method;
                }
            }
            if (name.EndsWith("::.ctor", StringComparison.Ordinal) || name == ".ctor")
            {
                var ctor = candidates.FirstOrDefault(m => m.Name?.String == ".ctor" && used.Add(m));
                if (ctor is not null)
                    return ctor;
            }
            break;
        }
        // Fallback: next unused method in metadata order.
        foreach (var candidate in candidates)
        {
            if (used.Add(candidate))
                return candidate;
        }
        return null;
    }

    private string? TryDecompileMethodBodyForMixed(LoadedAssembly assembly, ModuleDef module, MethodDef method, CancellationToken cancellationToken)
    {
        try
        {
            if (method is null || !method.HasBody || method.MDToken.Raw == 0)
                return null;
            cancellationToken.ThrowIfCancellationRequested();
            var handle = MetadataTokens.EntityHandle(unchecked((int)method.MDToken.Raw));
            var text = RunCSharpDecompile(assembly, module, decompiler => decompiler.Decompile(handle));
            cancellationToken.ThrowIfCancellationRequested();
            return text;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private DecompiledTokenText DecompileVisualBasicToken(LoadedAssembly assembly, ModuleDef module, int token, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var handle = MetadataTokens.EntityHandle(token);
        var tree = RunCSharpDecompileTree(assembly, module, decompiler => decompiler.Decompile(handle), visualBasic: true);
        cancellationToken.ThrowIfCancellationRequested();
        var text = NormalizeOutputText(PrintVisualBasicTree(module, tree, Preferences.ShowTokenAndRvaComments, cancellationToken));
        IReadOnlyDictionary<int, int>? tokenLines = null;
        if (Preferences.ShowTokenAndRvaComments)
        {
            var parsed = VisualBasicDecompiler.ParseTokenLines(text);
            if (parsed.Count > 0)
                tokenLines = AddAccessorTokenLines(module, parsed);
        }
        return new DecompiledTokenText(text, tokenLines);
    }

    private string PrintVisualBasicTree(
        ModuleDef module,
        ICSharpCode.Decompiler.CSharp.Syntax.SyntaxTree tree,
        bool includeTokenComments,
        CancellationToken cancellationToken)
    {
        var result = VisualBasicAstPrinter.Print(
            tree,
            module,
            includeTokenComments,
            fallbackMember: null,
            cancellationToken,
            indentString: string.IsNullOrEmpty(Preferences.IndentationString) ? "\t" : Preferences.IndentationString,
            hexadecimalNumbers: Preferences.HexadecimalNumbers);
        return result.Text;
    }

    /// <summary>
    /// Adds getter/setter/add/remove accessor method tokens as aliases of their containing
    /// property/event declaration line, so clicking an accessor child jumps to the visible member.
    /// </summary>
    private static IReadOnlyDictionary<int, int>? AddAccessorTokenLines(ModuleDef? module, IReadOnlyDictionary<int, int>? tokenLines)
    {
        if (module is null || tokenLines is null || tokenLines.Count == 0)
            return tokenLines;
        var result = new Dictionary<int, int>(tokenLines);
        try
        {
            foreach (var type in module.GetTypes())
            {
                foreach (var property in type.Properties)
                {
                    if (!result.TryGetValue(unchecked((int)property.MDToken.Raw), out var line))
                        continue;
                    foreach (var method in property.GetMethods)
                        result.TryAdd(unchecked((int)method.MDToken.Raw), line);
                    foreach (var method in property.SetMethods)
                        result.TryAdd(unchecked((int)method.MDToken.Raw), line);
                    foreach (var method in property.OtherMethods)
                        result.TryAdd(unchecked((int)method.MDToken.Raw), line);
                }
                foreach (var evt in type.Events)
                {
                    if (!result.TryGetValue(unchecked((int)evt.MDToken.Raw), out var line))
                        continue;
                    if (evt.AddMethod is { } add)
                        result.TryAdd(unchecked((int)add.MDToken.Raw), line);
                    if (evt.RemoveMethod is { } remove)
                        result.TryAdd(unchecked((int)remove.MDToken.Raw), line);
                    if (evt.InvokeMethod is { } invoke)
                        result.TryAdd(unchecked((int)invoke.MDToken.Raw), line);
                    foreach (var method in evt.OtherMethods)
                        result.TryAdd(unchecked((int)method.MDToken.Raw), line);
                }
            }
        }
        catch
        {
            // Best effort; direct member tokens are still mapped.
        }
        return result;
    }

    private PlainTextOutput CreatePlainTextOutput() => new()
    {
        IndentationString = string.IsNullOrEmpty(Preferences.IndentationString) ? "\t" : Preferences.IndentationString,
    };

    private ReflectionDisassembler CreateDisassembler(LoadedAssembly assembly, ModuleDef module, PlainTextOutput output, CancellationToken cancellationToken, ICSharpCode.Decompiler.DebugInfo.IDebugInfoProvider? debugInfo = null)
    {
        var p = Preferences;
        return new ReflectionDisassembler(output, cancellationToken)
        {
            DecodeCustomAttributeBlobs = p.ILDecodeCustomAttributeBlobs,
            AssemblyResolver = CreateAssemblyResolver(assembly, module),
            DetectControlStructure = p.ILDetectControlStructure,
            ShowMetadataTokens = p.ILShowMetadataTokens,
            ShowMetadataTokensInBase10 = p.ILShowMetadataTokensInBase10,
            // ICSharpCode.Decompiler 11.3 combines raw RVA offsets and instruction bytes in one
            // option; either baseline/modern preference enables it.
            ShowRawRVAOffsetAndBytes = p.ILShowRawRVAOffsetAndBytes || p.ILShowInstructionBytes,
            ExpandMemberDefinitions = p.ILExpandMemberDefinitions,
            ShowSequencePoints = p.ILShowLineNumbersAndFilenames || p.ILShowSequencePoints,
            EntityProcessor = p.ILSortMembers ? new SortingEntityProcessor() : null,
            DebugInfo = debugInfo,
        };
    }

    private static PortablePdbDebugInfoProvider? TryCreateDebugInfoProvider(LoadedAssembly assembly, ModuleDef module, bool enabled)
    {
        var modulePath = assembly.GetModulePath(module);
        if (!enabled || string.IsNullOrWhiteSpace(modulePath))
            return null;
        try
        {
            return PortablePdbDebugInfoProvider.TryCreate(modulePath);
        }
        catch
        {
            return null;
        }
    }

    private static string ApplyILPostProcessing(string text, DecompilerPreferences preferences)
    {
        if (preferences.ILHexadecimalNumbers)
            text = ApplyILHexNumbers(text);
        if (preferences.ILShowILComments && preferences.ILShowOpCodeComments)
            text = AppendILOpCodeComments(text);
        if (preferences.ILMaxStringLength > 0)
            text = LimitILStringLiterals(text, preferences.ILMaxStringLength);
        return text;
    }

    private static string LimitILStringLiterals(string text, int maxLength)
    {
        const string marker = "[...string is too long...]";
        var sb = new System.Text.StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            // Only ldstr operands are limited; comments and identifiers stay untouched.
            var ldstr = text.IndexOf("ldstr \"", i, StringComparison.Ordinal);
            if (ldstr < 0)
            {
                sb.Append(text, i, text.Length - i);
                break;
            }
            sb.Append(text, i, ldstr - i);
            sb.Append("ldstr \"");
            var start = ldstr + "ldstr \"".Length;
            var j = start;
            var escaped = false;
            while (j < text.Length)
            {
                var c = text[j];
                if (escaped)
                {
                    escaped = false;
                    j++;
                    continue;
                }
                if (c == '\\')
                {
                    escaped = true;
                    j++;
                    continue;
                }
                if (c == '"' || c == '\n' || c == '\r')
                    break;
                j++;
            }
            var content = text[start..j];
            if (content.Length > maxLength)
                content = content[..maxLength] + marker;
            sb.Append(content);
            if (j < text.Length && text[j] == '"')
            {
                sb.Append('"');
                j++;
            }
            i = j;
        }
        return sb.ToString();
    }

    private static Func<IMemberDef, IEnumerable<string>>? CreateILXmlDocLookup(PEFile peFile)
    {
        try
        {
            var provider = XmlDocLoader.LoadDocumentation(peFile);
            if (provider is null)
                return null;
            return member =>
            {
                try
                {
                    var raw = member.MDToken.Raw;
                    if (raw == 0)
                        return Array.Empty<string>();
                    var handle = MetadataTokens.EntityHandle(unchecked((int)raw));
                    if (handle.IsNil)
                        return Array.Empty<string>();
                    foreach (var id in peFile.GetIdStringCandidates(handle))
                    {
                        var documentation = provider.GetDocumentation(id);
                        if (!string.IsNullOrWhiteSpace(documentation))
                            return FormatXmlDocLines(documentation);
                    }
                }
                catch
                {
                    // Missing/invalid documentation must never fail disassembly.
                }
                return Array.Empty<string>();
            };
        }
        catch
        {
            return null;
        }
    }

    private static IReadOnlyList<string> FormatXmlDocLines(string documentation)
    {
        var result = new List<string>();
        foreach (var rawLine in documentation.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
                continue;
            result.Add("/// " + line);
        }
        return result;
    }

    private static string ApplyILHexNumbers(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains("IL_", StringComparison.Ordinal) && !text.Contains("(", StringComparison.Ordinal))
            return text;
        var lines = text.Split('\n');
        var changed = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var updated = ConvertILHexNumbersOnLine(line);
            if (!string.Equals(updated, line, StringComparison.Ordinal))
            {
                lines[i] = updated;
                changed = true;
            }
        }
        return changed ? string.Join('\n', lines) : text;
    }

    private static string ConvertILHexNumbersOnLine(string line)
    {
        var colon = FindILInstructionColon(line);
        if (colon < 0)
            return ConvertPrimitiveConstants(line);

        var commentStart = FindILCommentStart(line, colon + 1);
        var end = commentStart < 0 ? line.Length : commentStart;
        var code = line[(colon + 1)..end];
        var changed = false;
        var builder = new StringBuilder(code.Length + 8);
        var index = 0;
        while (index < code.Length)
        {
            if (char.IsLetter(code[index]) || code[index] == '_')
            {
                var opcodeStart = index;
                while (index < code.Length && (char.IsLetterOrDigit(code[index]) || code[index] is '.' or '_'))
                    index++;
                var token = code[opcodeStart..index];
                var isIntegerLoad = token is "ldc.i4" or "ldc.i4.s" or "ldc.i8";
                if (!isIntegerLoad)
                {
                    builder.Append(token);
                    continue;
                }
                builder.Append(token);
                // Preserve whitespace then convert a single decimal integer operand.
                while (index < code.Length && char.IsWhiteSpace(code[index]))
                {
                    builder.Append(code[index]);
                    index++;
                }
                var operandStart = index;
                if (index < code.Length && code[index] == '-')
                    index++;
                while (index < code.Length && char.IsDigit(code[index]))
                    index++;
                if (index > operandStart)
                {
                    var operand = code[operandStart..index];
                    var converted = ConvertIntegerLiteral(operand);
                    if (!string.Equals(converted, operand, StringComparison.Ordinal))
                        changed = true;
                    builder.Append(converted);
                }
                continue;
            }
            builder.Append(code[index]);
            index++;
        }
        var newCode = builder.ToString();
        if (changed)
            line = line[..(colon + 1)] + newCode + line[end..];
        return ConvertPrimitiveConstants(line);
    }

    private static int FindILInstructionColon(string line)
    {
        var search = 0;
        while (search < line.Length)
        {
            var index = line.IndexOf("IL_", search, StringComparison.Ordinal);
            if (index < 0)
                return -1;
            var pos = index + 3;
            var digits = 0;
            while (pos < line.Length && Uri.IsHexDigit(line[pos]))
            {
                pos++;
                digits++;
            }
            if (digits >= 4 && pos < line.Length && line[pos] == ':')
                return pos;
            search = index + 3;
        }
        return -1;
    }

    private static int FindILCommentStart(string line, int start)
    {
        var inString = false;
        for (var i = start; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"')
            {
                inString = !inString;
                continue;
            }
            if (inString)
                continue;
            if (c == '/' && i + 1 < line.Length && (line[i + 1] == '/' || line[i + 1] == '*'))
                return i;
        }
        return -1;
    }

    private static string ConvertPrimitiveConstants(string line)
    {
        if (line.IndexOf("int", StringComparison.Ordinal) < 0 && line.IndexOf("char", StringComparison.Ordinal) < 0)
            return line;
        // Convert integer constant operands such as int32(100) or uint8(10) in field/attribute lines.
        // Operate on a masked copy so string literals and comments are never rewritten.
        var masked = MaskILStringsAndComments(line);
        var matches = Regex.Matches(masked, @"\b(u?int(?:8|16|32|64)|char)\((-?\d+)\)");
        if (matches.Count == 0)
            return line;
        var builder = new StringBuilder(line);
        for (var i = matches.Count - 1; i >= 0; i--)
        {
            var match = matches[i];
            var original = line.Substring(match.Index, match.Length);
            var converted = ConvertIntegerLiteral(match.Groups[2].Value);
            var replacement = match.Groups[1].Value + "(" + converted + ")";
            if (!string.Equals(original, replacement, StringComparison.Ordinal))
                builder.Remove(match.Index, match.Length).Insert(match.Index, replacement);
        }
        return builder.ToString();
    }

    private static string MaskILStringsAndComments(string line)
    {
        var chars = line.ToCharArray();
        var inString = false;
        var inBlockComment = false;
        for (var i = 0; i < chars.Length; i++)
        {
            var c = chars[i];
            if (inBlockComment)
            {
                if (c == '*' && i + 1 < chars.Length && chars[i + 1] == '/')
                {
                    chars[i] = chars[i + 1] = ' ';
                    inBlockComment = false;
                    i++;
                }
                else if (c != ' ')
                    chars[i] = ' ';
                continue;
            }
            if (inString)
            {
                if (c == '\\' && i + 1 < chars.Length)
                {
                    chars[i] = chars[i + 1] = ' ';
                    i++;
                }
                else if (c == '"')
                {
                    chars[i] = ' ';
                    inString = false;
                }
                else if (c != ' ')
                    chars[i] = ' ';
                continue;
            }
            if (c == '"')
            {
                chars[i] = ' ';
                inString = true;
                continue;
            }
            if (c == '/' && i + 1 < chars.Length && chars[i + 1] == '/')
            {
                for (var j = i; j < chars.Length; j++)
                    chars[j] = ' ';
                break;
            }
            if (c == '/' && i + 1 < chars.Length && chars[i + 1] == '*')
            {
                chars[i] = chars[i + 1] = ' ';
                inBlockComment = true;
                i++;
            }
        }
        return new string(chars);
    }

    private static string ConvertIntegerLiteral(string operand)
    {
        if (operand.Length == 0 || operand.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return operand;
        var negative = operand.StartsWith('-');
        var digits = negative ? operand[1..] : operand;
        if (digits.Length == 0 || !ulong.TryParse(digits, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var magnitude))
            return operand;
        if (magnitude <= 9)
            return operand;
        var hex = "0x" + magnitude.ToString("X", System.Globalization.CultureInfo.InvariantCulture);
        return negative ? "-" + hex : hex;
    }

    private static string AppendILOpCodeComments(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains("IL_", StringComparison.Ordinal))
            return text;
        var lines = text.Split('\n');
        var changed = false;
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();
            if (!trimmed.StartsWith("IL_", StringComparison.Ordinal))
                continue;
            var colon = line.IndexOf(':');
            if (colon < 0)
                continue;
            var afterColon = line[(colon + 1)..];
            var opcodeStart = afterColon.Length - afterColon.TrimStart().Length;
            if (opcodeStart >= afterColon.Length)
                continue;
            var rest = afterColon[opcodeStart..];
            var opcodeEnd = 0;
            while (opcodeEnd < rest.Length && !char.IsWhiteSpace(rest[opcodeEnd]))
                opcodeEnd++;
            if (opcodeEnd == 0)
                continue;
            var opcode = rest[..opcodeEnd];
            lines[i] = line + " // " + opcode;
            changed = true;
        }
        return changed ? string.Join('\n', lines) : text;
    }

    private DecompiledTokenText DecompileILToken(LoadedAssembly assembly, ModuleDef module, int token, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var peFile = CreatePEImage(assembly, module);
        var output = CreatePlainTextOutput();
        using var debugInfo = TryCreateDebugInfoProvider(assembly, module, Preferences.ILShowLineNumbersAndFilenames || Preferences.ILShowSequencePoints);
        var disassembler = CreateDisassembler(assembly, module, output, cancellationToken, debugInfo);
        var table = MDToken.ToTable(token);
        var rid = token & 0x00FFFFFF;
        switch (table)
        {
            case Table.TypeDef:
                disassembler.DisassembleType(peFile, MetadataTokens.TypeDefinitionHandle(rid));
                break;
            case Table.Method:
                disassembler.DisassembleMethod(peFile, MetadataTokens.MethodDefinitionHandle(rid));
                break;
            case Table.Field:
                disassembler.DisassembleField(peFile, MetadataTokens.FieldDefinitionHandle(rid));
                break;
            case Table.Property:
                disassembler.DisassembleProperty(peFile, MetadataTokens.PropertyDefinitionHandle(rid));
                break;
            case Table.Event:
                disassembler.DisassembleEvent(peFile, MetadataTokens.EventDefinitionHandle(rid));
                break;
            default:
                throw new NotSupportedException($"Metadata table {table} can't be disassembled directly.");
        }
        var text = NormalizeLineEndings(output.ToString());
        IReadOnlyDictionary<int, int>? tokenLines = null;
        var xmlDocs = Preferences.ILShowILComments && Preferences.ILShowXmlDocumentation ? CreateILXmlDocLookup(peFile) : null;
        if (Preferences.ILShowILComments && (Preferences.ILShowTokenAndRvaComments || xmlDocs is not null))
        {
            IMDTokenProvider? fallback = LoadedAssembly.ResolveToken(module, token);
            var application = DecompilerTokenComments.InjectIL(
                text,
                module,
                fallback,
                includeTokenComments: Preferences.ILShowTokenAndRvaComments,
                extraComments: xmlDocs);
            text = application.Text;
            tokenLines = AddAccessorTokenLines(module, application.TokenLines);
        }
        return new DecompiledTokenText(NormalizeOutputText(ApplyILPostProcessing(text, Preferences)), tokenLines);
    }

    private string DecompileILAssembly(LoadedAssembly assembly, ModuleDef module, CancellationToken cancellationToken)
    {
        using var peFile = CreatePEImage(assembly, module);
        var sb = new StringBuilder();
        var output = CreatePlainTextOutput();
        using var debugInfo = TryCreateDebugInfoProvider(assembly, module, Preferences.ILShowLineNumbersAndFilenames || Preferences.ILShowSequencePoints);
        var disassembler = CreateDisassembler(assembly, module, output, cancellationToken, debugInfo);
        disassembler.WriteAssemblyHeader(peFile);
        disassembler.WriteAssemblyReferences(peFile.Metadata);
        disassembler.WriteModuleHeader(peFile, false);
        disassembler.WriteModuleContents(peFile);
        sb.Append(output);
        return NormalizeLineEndings(sb.ToString());
    }

    private static UniversalAssemblyResolver CreateAssemblyResolver(LoadedAssembly assembly) =>
        CreateAssemblyResolver(assembly, assembly.Module);

    private static UniversalAssemblyResolver CreateAssemblyResolver(LoadedAssembly assembly, ModuleDef module)
    {
        var modulePath = assembly.GetModulePath(module);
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

    private static string NormalizeLineEndings(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    private static string NormalizeOutputText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return text ?? "";
        var lines = NormalizeLineEndings(text).Split('\n');
        for (var i = 0; i < lines.Length; i++)
            lines[i] = lines[i].TrimEnd(' ', '\t');
        return string.Join('\n', lines);
    }
}

/// <summary>
/// Minimal portable-PDB <see cref="ICSharpCode.Decompiler.DebugInfo.IDebugInfoProvider"/> used by
/// the IL disassembler for baseline "show line numbers and filenames" output.
/// </summary>
internal sealed class PortablePdbDebugInfoProvider : ICSharpCode.Decompiler.DebugInfo.IDebugInfoProvider, IDisposable
{
    private readonly PortablePdbFile _pdb;
    private readonly MetadataReader _reader;
    private readonly string _assemblyPath;

    private PortablePdbDebugInfoProvider(PortablePdbFile pdb, string assemblyPath)
    {
        _pdb = pdb;
        _reader = pdb.Reader;
        _assemblyPath = assemblyPath;
    }

    public static PortablePdbDebugInfoProvider? TryCreate(string assemblyPath)
    {
        if (string.IsNullOrWhiteSpace(assemblyPath))
            return null;
        var pdb = PortablePdbFile.TryOpen(assemblyPath);
        return pdb is null ? null : new PortablePdbDebugInfoProvider(pdb, assemblyPath);
    }

    public string Description => "Portable PDB";
    public string SourceFileName => "";

    public IList<ICSharpCode.Decompiler.DebugInfo.SequencePoint> GetSequencePoints(MethodDefinitionHandle method)
    {
        var result = new List<ICSharpCode.Decompiler.DebugInfo.SequencePoint>();
        try
        {
            var info = _reader.GetMethodDebugInformation(method);
            var points = info.GetSequencePoints().ToArray();
            for (int i = 0; i < points.Length; i++)
            {
                var sp = points[i];
                string document = "";
                try
                {
                    if (!sp.Document.IsNil)
                    {
                        var doc = _reader.GetDocument(sp.Document);
                        document = _pdb.ResolveDocument(_reader.GetString(doc.Name), _assemblyPath);
                    }
                }
                catch
                {
                    document = "";
                }
                int endOffset = i + 1 < points.Length ? points[i + 1].Offset - 1 : sp.Offset;
                result.Add(new ICSharpCode.Decompiler.DebugInfo.SequencePoint
                {
                    Offset = sp.Offset,
                    EndOffset = Math.Max(sp.Offset, endOffset),
                    StartLine = sp.StartLine,
                    StartColumn = sp.StartColumn,
                    EndLine = sp.EndLine,
                    EndColumn = sp.EndColumn,
                    DocumentUrl = document,
                });
            }
        }
        catch
        {
            // No sequence points available.
        }
        return result;
    }

    public IList<ICSharpCode.Decompiler.DebugInfo.Variable> GetVariables(MethodDefinitionHandle method) =>
        Array.Empty<ICSharpCode.Decompiler.DebugInfo.Variable>();

    public bool TryGetName(MethodDefinitionHandle method, int index, out string name)
    {
        name = "";
        try
        {
            foreach (var scopeHandle in _reader.GetLocalScopes(method))
            {
                var scope = _reader.GetLocalScope(scopeHandle);
                foreach (var variableHandle in scope.GetLocalVariables())
                {
                    var variable = _reader.GetLocalVariable(variableHandle);
                    if (variable.Index != index || variable.Name.IsNil)
                        continue;
                    name = _reader.GetString(variable.Name);
                    if (!string.IsNullOrEmpty(name))
                        return true;
                }
            }
        }
        catch
        {
        }
        name = "";
        return false;
    }

    public bool TryGetExtraTypeInfo(MethodDefinitionHandle method, int index, out ICSharpCode.Decompiler.DebugInfo.PdbExtraTypeInfo extraTypeInfo)
    {
        extraTypeInfo = default;
        return false;
    }

    public void Dispose()
    {
        _pdb.Dispose();
    }
}
