using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.Disassembler;
using ICSharpCode.Decompiler.Metadata;
using dnlib.DotNet;
using dnlib.DotNet.MD;

namespace DnSpy.Core;

public enum DecompilerLanguage
{
    CSharp,
    IL,
}

public sealed record DecompileResult(string Text, string? Error, DecompilerLanguage Language, TimeSpan Elapsed)
{
    public bool Success => Error is null;
    public string LanguageDisplayName => Language == DecompilerLanguage.CSharp ? "C#" : "IL";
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
    /// <summary>Emit dnSpy-style token/RID/RVA/file-offset comments before C# types and members (default true).</summary>
    public bool ShowTokenAndRvaComments { get; set; } = true;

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
    public bool ILShowInstructionBytes { get; set; }
    public bool ILShowOpCodeComments { get; set; }
    public bool ILSortMembers { get; set; }
    public bool ILShowLineNumbersAndFilenames { get; set; } = true;
    public bool ILHexadecimalNumbers { get; set; }
}

/// <summary>Produces C# or IL for any entity in a <see cref="LoadedAssembly"/>.</summary>
public sealed class DecompilerService
{
    public const string Version = "ICSharpCode.Decompiler 11.3.0";
    public DecompilerPreferences Preferences { get; } = new();

    public DecompileResult Decompile(LoadedAssembly assembly, int token, DecompilerLanguage language, CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var text = language == DecompilerLanguage.CSharp
                ? DecompileCSharpToken(assembly, token, cancellationToken)
                : DecompileILToken(assembly, token, cancellationToken);
            return new DecompileResult(text, null, language, sw.Elapsed);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var error = $"// Failed to decompile 0x{token:X8} ({language}): {ex.Message}";
            return new DecompileResult(error, ex.Message, language, sw.Elapsed);
        }
    }

    public DecompileResult DecompileAssembly(LoadedAssembly assembly, DecompilerLanguage language, CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            string text;
            if (language == DecompilerLanguage.CSharp)
            {
                text = NormalizeLineEndings(RunCSharpDecompile(assembly, decompiler => decompiler.DecompileWholeModuleAsString()));
                if (Preferences.ShowTokenAndRvaComments)
                    text = DecompilerTokenComments.InjectCSharp(text, assembly.Module).Text;
            }
            else
            {
                text = DecompileILAssembly(assembly, cancellationToken);
                if (Preferences.ILShowTokenAndRvaComments)
                    text = DecompilerTokenComments.InjectIL(text, assembly.Module).Text;
                text = ApplyILPostProcessing(text, Preferences);
            }
            return new DecompileResult(text, null, language, sw.Elapsed);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var message = $"// Failed to decompile module ({language}): {ex.Message}";
            return new DecompileResult(message, ex.Message, language, sw.Elapsed);
        }
    }

    /// <summary>Creates the ICSharpCode.Decompiler settings from the current preferences.</summary>
    public DecompilerSettings CreateSettings() => CreateSettings(Preferences);

    /// <summary>Creates ICSharpCode.Decompiler settings for the given preference snapshot.</summary>
    public static DecompilerSettings CreateSettings(DecompilerPreferences p)
    {
        ArgumentNullException.ThrowIfNull(p);
        return new(LanguageVersion.Latest)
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
        };
    }

    public static string DescribeSettings() => $"{Version} · C# {LanguageVersion.Latest}";

    private CSharpDecompiler CreateCSharpDecompiler(LoadedAssembly assembly) =>
        new(assembly.Path, CreateAssemblyResolver(assembly), CreateSettings());

    private string RunCSharpDecompile(LoadedAssembly assembly, Func<CSharpDecompiler, string> decompile)
    {
        // When the in-memory dnlib module has edits, decompile a serialized snapshot of it so
        // renames are reflected immediately, without forcing the user to save first.
        var bytes = assembly.GetInMemoryModuleBytes();
        if (bytes is null)
            return decompile(CreateCSharpDecompiler(assembly));
        using var peFile = new PEFile(assembly.Path, new MemoryStream(bytes), PEStreamOptions.PrefetchEntireImage);
        var editedDecompiler = new CSharpDecompiler(peFile, CreateAssemblyResolver(assembly), CreateSettings());
        return decompile(editedDecompiler);
    }

    private static PEFile CreatePEImage(LoadedAssembly assembly)
    {
        var bytes = assembly.GetInMemoryModuleBytes();
        return bytes is null
            ? new PEFile(assembly.Path)
            : new PEFile(assembly.Path, new MemoryStream(bytes), PEStreamOptions.PrefetchEntireImage);
    }

    private string DecompileCSharpToken(LoadedAssembly assembly, int token, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var handle = MetadataTokens.EntityHandle(token);
        var text = NormalizeLineEndings(RunCSharpDecompile(assembly, decompiler => decompiler.DecompileAsString(handle)));
        cancellationToken.ThrowIfCancellationRequested();
        if (Preferences.ShowTokenAndRvaComments)
        {
            IMDTokenProvider? fallback = null;
            try { fallback = assembly.Module.ResolveToken(token); } catch { }
            text = DecompilerTokenComments.InjectCSharp(text, assembly.Module, fallback).Text;
        }
        return text;
    }

    private ReflectionDisassembler CreateDisassembler(LoadedAssembly assembly, PlainTextOutput output, CancellationToken cancellationToken, ICSharpCode.Decompiler.DebugInfo.IDebugInfoProvider? debugInfo = null)
    {
        var p = Preferences;
        return new ReflectionDisassembler(output, cancellationToken)
        {
            DecodeCustomAttributeBlobs = p.ILDecodeCustomAttributeBlobs,
            AssemblyResolver = CreateAssemblyResolver(assembly),
            DetectControlStructure = p.ILDetectControlStructure,
            ShowMetadataTokens = p.ILShowMetadataTokens,
            ShowMetadataTokensInBase10 = p.ILShowMetadataTokensInBase10,
            // ICSharpCode.Decompiler 11.3 combines raw RVA offsets and instruction bytes in one
            // option; either baseline/modern preference enables it.
            ShowRawRVAOffsetAndBytes = p.ILShowRawRVAOffsetAndBytes || p.ILShowInstructionBytes,
            ExpandMemberDefinitions = p.ILExpandMemberDefinitions,
            ShowSequencePoints = p.ILShowLineNumbersAndFilenames || p.ILShowSequencePoints,
            DebugInfo = debugInfo,
        };
    }

    private static PortablePdbDebugInfoProvider? TryCreateDebugInfoProvider(LoadedAssembly assembly, bool enabled)
    {
        if (!enabled || string.IsNullOrWhiteSpace(assembly.Path))
            return null;
        try
        {
            var pdbPath = Path.ChangeExtension(assembly.Path, ".pdb");
            if (!File.Exists(pdbPath))
                return null;
            return PortablePdbDebugInfoProvider.TryCreate(pdbPath);
        }
        catch
        {
            return null;
        }
    }

    private static string ApplyILPostProcessing(string text, DecompilerPreferences preferences)
    {
        if (preferences.ILShowOpCodeComments)
            text = AppendILOpCodeComments(text);
        return text;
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

    private string DecompileILToken(LoadedAssembly assembly, int token, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var peFile = CreatePEImage(assembly);
        var output = new PlainTextOutput();
        using var debugInfo = TryCreateDebugInfoProvider(assembly, Preferences.ILShowLineNumbersAndFilenames || Preferences.ILShowSequencePoints);
        var disassembler = CreateDisassembler(assembly, output, cancellationToken, debugInfo);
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
        if (Preferences.ILShowTokenAndRvaComments)
        {
            IMDTokenProvider? fallback = null;
            try { fallback = assembly.Module.ResolveToken(token); } catch { }
            text = DecompilerTokenComments.InjectIL(text, assembly.Module, fallback).Text;
        }
        return ApplyILPostProcessing(text, Preferences);
    }

    private string DecompileILAssembly(LoadedAssembly assembly, CancellationToken cancellationToken)
    {
        using var peFile = CreatePEImage(assembly);
        var sb = new StringBuilder();
        var output = new PlainTextOutput();
        using var debugInfo = TryCreateDebugInfoProvider(assembly, Preferences.ILShowLineNumbersAndFilenames || Preferences.ILShowSequencePoints);
        var disassembler = CreateDisassembler(assembly, output, cancellationToken, debugInfo);
        disassembler.WriteAssemblyHeader(peFile);
        disassembler.WriteAssemblyReferences(peFile.Metadata);
        disassembler.WriteModuleHeader(peFile, false);
        disassembler.WriteModuleContents(peFile);
        sb.Append(output);
        return NormalizeLineEndings(sb.ToString());
    }

    private static UniversalAssemblyResolver CreateAssemblyResolver(LoadedAssembly assembly)
    {
        var resolver = new UniversalAssemblyResolver(assembly.Path, false, targetFramework: null, runtimePack: null);
        foreach (var dir in assembly.SearchDirectories)
        {
            if (Directory.Exists(dir))
                resolver.AddSearchDirectory(dir);
        }
        var assemblyDirectory = Path.GetDirectoryName(assembly.Path);
        if (!string.IsNullOrEmpty(assemblyDirectory))
            resolver.AddSearchDirectory(assemblyDirectory);
        return resolver;
    }

    private static string NormalizeLineEndings(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');
}

/// <summary>
/// Minimal portable-PDB <see cref="ICSharpCode.Decompiler.DebugInfo.IDebugInfoProvider"/> used by
/// the IL disassembler for baseline "show line numbers and filenames" output.
/// </summary>
internal sealed class PortablePdbDebugInfoProvider : ICSharpCode.Decompiler.DebugInfo.IDebugInfoProvider, IDisposable
{
    private readonly MetadataReaderProvider _provider;
    private readonly MetadataReader _reader;
    private readonly MemoryStream _stream;

    private PortablePdbDebugInfoProvider(MemoryStream stream, MetadataReaderProvider provider)
    {
        _stream = stream;
        _provider = provider;
        _reader = provider.GetMetadataReader();
    }

    public static PortablePdbDebugInfoProvider? TryCreate(string pdbPath)
    {
        var bytes = File.ReadAllBytes(pdbPath);
        if (bytes.Length < 4)
            return null;
        var stream = new MemoryStream(bytes, writable: false);
        try
        {
            var provider = MetadataReaderProvider.FromPortablePdbStream(stream, MetadataStreamOptions.LeaveOpen);
            var providerInstance = new PortablePdbDebugInfoProvider(stream, provider);
            // Force metadata parsing now so malformed/Windows PDBs fail gracefully.
            _ = providerInstance._reader.DebugMetadataHeader;
            return providerInstance;
        }
        catch
        {
            stream.Dispose();
            return null;
        }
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
                        document = _reader.GetString(doc.Name);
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
        return false;
    }

    public bool TryGetExtraTypeInfo(MethodDefinitionHandle method, int index, out ICSharpCode.Decompiler.DebugInfo.PdbExtraTypeInfo extraTypeInfo)
    {
        extraTypeInfo = default;
        return false;
    }

    public void Dispose()
    {
        _provider.Dispose();
        _stream.Dispose();
    }
}
