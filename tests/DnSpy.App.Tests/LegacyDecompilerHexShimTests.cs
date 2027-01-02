using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using Xunit;
using dnSpy.Contracts.Decompiler;

namespace DnSpy.App.Tests;

public sealed class LegacyDecompilerHexShimTests
{
    private static readonly string[] OwnedNamespaces =
    {
        "dnSpy.Contracts.Decompiler",
        "dnSpy.Contracts.Hex",
        "dnSpy.Contracts.Disassembly",
        "dnSpy.Contracts.AsmEditor.Compiler",
        "dnSpy.Contracts.Utilities",
        "dnSpy.Contracts.ETW",
        "dnSpy.Contracts.BackgroundImage",
    };

    private static string? FindBaselineDir()
    {
        var value = Environment.GetEnvironmentVariable("DNSPY_BASELINE_DIR");
        if (string.IsNullOrWhiteSpace(value))
        {
            foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            {
                var dir = new DirectoryInfo(start);
                while (dir is not null)
                {
                    var slnx = Path.Combine(dir.FullName, "dnSpy.slnx");
                    if (File.Exists(slnx))
                    {
                        var envPath = Path.Combine(dir.FullName, ".env");
                        if (File.Exists(envPath))
                        {
                            foreach (var rawLine in File.ReadLines(envPath))
                            {
                                var line = rawLine.Trim();
                                if (line.StartsWith("DNSPY_BASELINE_DIR=", StringComparison.Ordinal))
                                {
                                    value = line.Substring("DNSPY_BASELINE_DIR=".Length).Trim().Trim('"', '\'');
                                    break;
                                }
                            }
                        }
                        break;
                    }
                    dir = dir.Parent;
                }
                if (!string.IsNullOrWhiteSpace(value))
                    break;
            }
        }
        return !string.IsNullOrWhiteSpace(value) && Directory.Exists(value) ? value : null;
    }

    private static bool InOwnedNamespace(string ns)
    {
        if (string.IsNullOrEmpty(ns))
            return false;
        foreach (var owned in OwnedNamespaces)
        {
            if (string.Equals(ns, owned, StringComparison.Ordinal) || ns.StartsWith(owned + ".", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static Assembly ResolveContractAssembly(string scope)
    {
        if (string.Equals(scope, "dnSpy.Contracts.DnSpy", StringComparison.Ordinal))
            return typeof(dnSpy.Contracts.Hex.HexPosition).Assembly;
        if (string.Equals(scope, "dnSpy.Contracts.Logic", StringComparison.Ordinal))
            return typeof(dnSpy.Contracts.Decompiler.TextSpan).Assembly;
        throw new InvalidOperationException("Unexpected scope: " + scope);
    }

    private static string TypeRefFullName(MetadataReader md, TypeReferenceHandle handle)
    {
        var tr = md.GetTypeReference(handle);
        var ns = md.GetString(tr.Namespace);
        var name = md.GetString(tr.Name);
        var own = string.IsNullOrEmpty(ns) ? name : ns + "." + name;
        if (tr.ResolutionScope.Kind == HandleKind.TypeReference)
            return TypeRefFullName(md, (TypeReferenceHandle)tr.ResolutionScope) + "+" + name;
        return own;
    }

    private static string? TypeRefScopeAssembly(MetadataReader md, TypeReferenceHandle handle)
    {
        var tr = md.GetTypeReference(handle);
        while (tr.ResolutionScope.Kind == HandleKind.TypeReference)
            tr = md.GetTypeReference((TypeReferenceHandle)tr.ResolutionScope);
        if (tr.ResolutionScope.Kind == HandleKind.AssemblyReference)
            return md.GetString(md.GetAssemblyReference((AssemblyReferenceHandle)tr.ResolutionScope).Name);
        return null;
    }

    private static string? TypeRefNamespace(MetadataReader md, TypeReferenceHandle handle)
    {
        var tr = md.GetTypeReference(handle);
        while (tr.ResolutionScope.Kind == HandleKind.TypeReference)
            tr = md.GetTypeReference((TypeReferenceHandle)tr.ResolutionScope);
        return md.GetString(tr.Namespace);
    }

    [Fact]
    public void OldExtensions_BindEveryOwnedContractTypeAndMember()
    {
        var baseline = FindBaselineDir();
        if (baseline is null)
            return;
        var failures = new List<string>();
        var checkedTypes = 0;
        var checkedMembers = 0;
        var dlls = new List<string>(Directory.GetFiles(baseline, "*.x.dll"));
        // Also scan the bundled Example1/Example2 extensions when present in the baseline tree.
        var dir = new DirectoryInfo(baseline);
        for (int up = 0; up < 10 && dir is not null; up++, dir = dir.Parent)
        {
            var raw = Path.Combine(dir.FullName, ".build", "raw");
            if (Directory.Exists(raw))
            {
                foreach (var publish in Directory.GetDirectories(raw, "publish", SearchOption.AllDirectories))
                    dlls.AddRange(Directory.GetFiles(publish, "Example*.x.dll"));
            }
        }
        foreach (var path in dlls.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal))
        {
            using var fs = File.OpenRead(path);
            using var pe = new PEReader(fs);
            var md = pe.GetMetadataReader();
            var provider = new NullProvider();
            // Type refs
            foreach (var h in md.TypeReferences)
            {
                var scope = TypeRefScopeAssembly(md, h);
                if (scope is null)
                    continue;
                if (scope != "dnSpy.Contracts.DnSpy" && scope != "dnSpy.Contracts.Logic")
                    continue;
                var ns = TypeRefNamespace(md, h);
                if (!InOwnedNamespace(ns ?? string.Empty))
                    continue;
                var full = TypeRefFullName(md, h);
                var asm = ResolveContractAssembly(scope);
                var type = asm.GetType(full);
                if (type is null)
                {
                    failures.Add($"missing type {full} ({scope}) referenced by {Path.GetFileName(path)}");
                    continue;
                }
                checkedTypes++;
            }
            // Member refs
            foreach (var h in md.MemberReferences)
            {
                var mr = md.GetMemberReference(h);
                if (mr.Parent.Kind != HandleKind.TypeReference)
                    continue;
                var trh = (TypeReferenceHandle)mr.Parent;
                var scope = TypeRefScopeAssembly(md, trh);
                if (scope is null || (scope != "dnSpy.Contracts.DnSpy" && scope != "dnSpy.Contracts.Logic"))
                    continue;
                var ns = TypeRefNamespace(md, trh) ?? string.Empty;
                if (!InOwnedNamespace(ns))
                    continue;
                var full = TypeRefFullName(md, trh);
                var asm = ResolveContractAssembly(scope);
                var type = asm.GetType(full, throwOnError: false);
                if (type is null)
                {
                    // already reported for type refs; still record if it only appears via member ref
                    failures.Add($"missing type {full} for member {md.GetString(mr.Name)} referenced by {Path.GetFileName(path)}");
                    continue;
                }
                var name = md.GetString(mr.Name);
                const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
                if (mr.GetKind() == MemberReferenceKind.Method)
                {
                    var sig = mr.DecodeMethodSignature(provider, null);
                    int paramCount = sig.ParameterTypes.Length;
                    int genArity = sig.GenericParameterCount;
                    bool found = false;
                    bool isCtor = name == ".ctor" || name == ".cctor";
                    foreach (var t in EnumerateTypes(type))
                    {
                        IEnumerable<MethodBase> candidates = isCtor
                            ? t.GetConstructors(flags).Cast<MethodBase>()
                            : t.GetMethods(flags).Cast<MethodBase>();
                        foreach (var m in candidates)
                        {
                            if (m.Name != name || m.GetParameters().Length != paramCount)
                                continue;
                            if (genArity > 0 && (m is not MethodInfo mi || !mi.IsGenericMethodDefinition || mi.GetGenericArguments().Length != genArity))
                                continue;
                            found = true;
                            break;
                        }
                        if (found)
                            break;
                    }
                    if (!found)
                        failures.Add($"missing method {full}.{name}/{paramCount} referenced by {Path.GetFileName(path)}");
                    else
                        checkedMembers++;
                }
                else
                {
                    bool fieldFound = false;
                    foreach (var t in EnumerateTypes(type))
                    {
                        if (t.GetField(name, flags) is not null)
                        {
                            fieldFound = true;
                            break;
                        }
                    }
                    if (!fieldFound)
                        failures.Add($"missing field {full}.{name} referenced by {Path.GetFileName(path)}");
                    else
                        checkedMembers++;
                }
            }
        }
        Assert.True(checkedTypes > 50, $"Expected many contract type refs, got {checkedTypes}");
        Assert.True(checkedMembers > 200, $"Expected many contract member refs, got {checkedMembers}");
        Assert.True(failures.Count == 0, "Unbound legacy contract references:\n" + string.Join("\n", failures.Distinct().Take(100)));
    }

    private static IEnumerable<Type> EnumerateTypes(Type t)
    {
        yield return t;
        for (var b = t.BaseType; b is not null; b = b.BaseType)
            yield return b;
        foreach (var i in t.GetInterfaces())
            yield return i;
    }

    private sealed class NullProvider : ISignatureTypeProvider<string, object?>
    {
        public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[]";
        public string GetByReferenceType(string elementType) => elementType;
        public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr";
        public string GetGenericInstantiation(string genericType, System.Collections.Immutable.ImmutableArray<string> typeArguments) => genericType;
        public string GetGenericMethodParameter(object? genericContext, int index) => "!!" + index;
        public string GetGenericTypeParameter(object? genericContext, int index) => "!" + index;
        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;
        public string GetPinnedType(string elementType) => elementType;
        public string GetPointerType(string elementType) => elementType + "*";
        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();
        public string GetSZArrayType(string elementType) => elementType + "[]";
        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => "def";
        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => TypeRefFullName(reader, handle);
        public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) => "spec";
    }

    private sealed class CapturingOutput : dnSpy.Contracts.Decompiler.IDecompilerOutput
    {
        private readonly StringBuilder _text = new();
        public readonly List<(string Id, object? Data)> CustomData = new();
        public int Length => _text.Length;
        public int NextPosition => _text.Length;
        public void IncreaseIndent() { }
        public void DecreaseIndent() { }
        public void WriteLine() => _text.AppendLine();
        public void Write(string text, object color) => _text.Append(text);
        public void Write(string text, int index, int length, object color) => _text.Append(text, index, length);
        public void Write(string text, object? reference, dnSpy.Contracts.Decompiler.DecompilerReferenceFlags flags, object color) => _text.Append(text);
        public void Write(string text, int index, int length, object? reference, dnSpy.Contracts.Decompiler.DecompilerReferenceFlags flags, object color) => _text.Append(text, index, length);
        public void AddCustomData<TData>(string id, TData data) => CustomData.Add((id, data));
        public bool UsesCustomData => true;
        public override string ToString() => _text.ToString();
    }

    [Fact]
    public void DecompilerOutputExtensions_AndDebugInfo_Work()
    {
        var output = new CapturingOutput();
        var ilSpan = dnSpy.Contracts.Decompiler.ILSpan.FromBounds(0, 10);
        var textSpan = dnSpy.Contracts.Decompiler.TextSpan.FromBounds(2, 8);
        var statement = new dnSpy.Contracts.Decompiler.SourceStatement(ilSpan, textSpan);
        var method = new dnlib.DotNet.MethodDefUser("M");
        var scope = new dnSpy.Contracts.Decompiler.MethodDebugScope(ilSpan, Array.Empty<dnSpy.Contracts.Decompiler.MethodDebugScope>(), Array.Empty<dnSpy.Contracts.Decompiler.SourceLocal>(), Array.Empty<dnSpy.Contracts.Decompiler.ImportInfo>(), Array.Empty<dnSpy.Contracts.Decompiler.MethodDebugConstant>());
        var info = new dnSpy.Contracts.Decompiler.MethodDebugInfo("MicrosoftCSharp", 1, dnSpy.Contracts.Decompiler.StateMachineKind.None, method, null, null, new[] { statement }, scope, null, null);
        Assert.True(info.HasSpan);
        Assert.Equal("MicrosoftCSharp", info.CompilerName);
        Assert.Equal(statement, info.GetSourceStatementByCodeOffset(5));
        Assert.Null(info.GetSourceStatementByCodeOffset(50));

        output.AddDebugInfo(info);
        output.AddBracePair(new dnSpy.Contracts.Decompiler.TextSpan(0, 1), new dnSpy.Contracts.Decompiler.TextSpan(2, 1), dnSpy.Contracts.Decompiler.CodeBracesRangeFlags.TypeBraces);
        output.AddSpanReference("ref", 1, 4, "id");
        output.AddLineSeparator(7);
        output.WriteLine("hello", dnSpy.Contracts.Text.BoxedTextColor.Text);
        output.WriteXmlDoc("<summary>ok</summary>");
        Assert.Contains(output.CustomData, c => c.Id == dnSpy.Contracts.Decompiler.PredefinedCustomDataIds.DebugInfo);
        Assert.Contains(output.CustomData, c => c.Id == dnSpy.Contracts.Decompiler.PredefinedCustomDataIds.CodeBracesRange);
        Assert.Contains(output.CustomData, c => c.Id == dnSpy.Contracts.Decompiler.PredefinedCustomDataIds.SpanReference);
        Assert.Contains(output.CustomData, c => c.Id == dnSpy.Contracts.Decompiler.PredefinedCustomDataIds.LineSeparator);
        Assert.Contains("hello", output.ToString());
        Assert.Contains("<summary>ok</summary>", output.ToString());

        // StringBuilderDecompilerOutput indentation and text
        var sbOut = new dnSpy.Contracts.Decompiler.StringBuilderDecompilerOutput();
        sbOut.IncreaseIndent();
        sbOut.Write("x", dnSpy.Contracts.Text.BoxedTextColor.Text);
        sbOut.WriteLine();
        Assert.Contains("\tx", sbOut.GetText());
        Assert.True(sbOut.Length > 0);

        // TextSpan/ILSpan arithmetic
        Assert.True(textSpan.Contains(2));
        Assert.False(textSpan.Contains(8));
        Assert.True(textSpan.Intersects(8));
        Assert.Equal(6, textSpan.Length);
        Assert.Equal(10u, statement.ILSpan.Length);
    }

    [Fact]
    public void HexPrimitives_AndData_Work()
    {
        var a = (dnSpy.Contracts.Hex.HexPosition)0x10UL;
        var b = (dnSpy.Contracts.Hex.HexPosition)0x20UL;
        Assert.True(a < b);
        Assert.Equal(0x30UL, (a + b).ToUInt64());
        Assert.Equal(0x10UL, (b - a).ToUInt64());
        Assert.Equal(a, dnSpy.Contracts.Hex.HexPosition.Min(a, b));
        Assert.Equal(b, dnSpy.Contracts.Hex.HexPosition.Max(a, b));
        Assert.Equal(0x10UL, dnSpy.Contracts.Hex.HexPosition.Parse("0x10").ToUInt64());

        var span = new dnSpy.Contracts.Hex.HexSpan(a, 0x10);
        Assert.True(span.Contains(0x10UL));
        Assert.True(span.Contains(0x1FUL));
        Assert.False(span.Contains(0x20UL));
        Assert.True(span.OverlapsWith(new dnSpy.Contracts.Hex.HexSpan(0x1FUL, 4)));
        Assert.False(span.OverlapsWith(new dnSpy.Contracts.Hex.HexSpan(0x20UL, 4)));
        Assert.True(span.Contains(new dnSpy.Contracts.Hex.HexSpan(0x12UL, 2)));

        var bytes = new dnSpy.Contracts.Hex.HexBytes(new byte[] { 0x78, 0x56, 0x34, 0x12, 0xEF, 0xBE, 0xAD, 0xDE }, true);
        Assert.Equal(8, bytes.Length);
        Assert.Equal(0x12345678u, bytes.TryReadUInt32(0));
        Assert.Equal(0xEFBEADDEu, bytes.TryReadUInt32BigEndian(4));
        Assert.Equal(0x78, bytes.TryReadByte(0));
        Assert.True(bytes.IsValid(0));
        Assert.Equal(0x12, bytes.TryReadByte(3));

        var bad = new System.Collections.BitArray(new[] { true, false, true, true });
        var partial = new dnSpy.Contracts.Hex.HexBytes(new byte[] { 1, 2, 3, 4 }, bad);
        Assert.Equal(1, partial.TryReadByte(0));
        Assert.Equal(-1, partial.TryReadByte(1));

        // Cell / column positions
        var point = default(dnSpy.Contracts.Hex.HexBufferPoint);
        Assert.True(point.IsDefault);
        var cell = default(dnSpy.Contracts.Hex.HexCellPosition);
        Assert.True(cell.IsDefault);
        var col = default(dnSpy.Contracts.Hex.HexColumnPosition);
        Assert.True(col.IsDefault);
        var caret = new dnSpy.Contracts.Hex.Editor.HexCaretPosition(col);
        Assert.Equal(col, caret.Position);

        // Tags constants
        Assert.Equal("Memory", dnSpy.Contracts.Hex.PredefinedHexBufferTags.Memory);
        Assert.Equal("File", dnSpy.Contracts.Hex.PredefinedHexBufferTags.File);
        Assert.Equal("FileLayout", dnSpy.Contracts.Hex.Files.PredefinedBufferFileTags.FileLayout);
    }

    [Fact]
    public void SimpleTypeConverter_RoundTrips()
    {
        Assert.Equal("True", dnSpy.Contracts.Utilities.SimpleTypeConverter.ToString(true));
        Assert.Equal("'a'", dnSpy.Contracts.Utilities.SimpleTypeConverter.ToString('a'));
        Assert.Equal("\"hi\\n\"", dnSpy.Contracts.Utilities.SimpleTypeConverter.ToString("hi\n", false));
        Assert.Equal("null", dnSpy.Contracts.Utilities.SimpleTypeConverter.ToString((string?)null, true));
        Assert.Equal(15, dnSpy.Contracts.Utilities.SimpleTypeConverter.ParseInt32("0x0F", int.MinValue, int.MaxValue, out var err));
        Assert.Null(err);
        Assert.Equal(42u, dnSpy.Contracts.Utilities.SimpleTypeConverter.ParseUInt32("42", 0, 100, out err));
        Assert.Null(err);
        Assert.Equal(0u, dnSpy.Contracts.Utilities.SimpleTypeConverter.ParseUInt32("-1", 0, 100, out err));
        Assert.NotNull(err);
        Assert.Equal("AABB", dnSpy.Contracts.Utilities.SimpleTypeConverter.ByteArrayToString(new byte[] { 0xAA, 0xBB }));
        var arr = dnSpy.Contracts.Utilities.SimpleTypeConverter.ParseByteArray("AA BB", out err);
        Assert.NotNull(arr);
        Assert.Equal(new byte[] { 0xAA, 0xBB }, arr);
        Assert.Equal("0", dnSpy.Contracts.Utilities.SimpleTypeConverter.ToString(0u));
        Assert.Equal("0x3E8", dnSpy.Contracts.Utilities.SimpleTypeConverter.ToString(1000L, 0, 2000, false));
    }

    [Fact]
    public void Disassembly_AndAsmEditor_TypesWork()
    {
        var block = new dnSpy.Contracts.Disassembly.NativeCodeBlock(
            dnSpy.Contracts.Disassembly.NativeCodeBlockKind.Code, 0x401000,
            new ArraySegment<byte>(new byte[] { 0x90, 0xC3 }), "comment");
        Assert.Equal(0x401000UL, block.Address);
        Assert.Equal(2, block.Code.Count);
        var code = new dnSpy.Contracts.Disassembly.NativeCode(
            dnSpy.Contracts.Disassembly.NativeCodeKind.X86_64,
            dnSpy.Contracts.Disassembly.NativeCodeOptimization.Optimized,
            new[] { block },
            new dnSpy.Contracts.Disassembly.X86NativeCodeInfo(new[]
            {
                new dnSpy.Contracts.Disassembly.X86Variable("v", 0, false, 0x10, 8,
                    dnSpy.Contracts.Disassembly.X86VariableLocationKind.Register,
                    dnSpy.Contracts.Disassembly.X86Register.RAX, 0)
            }),
            new[] { new dnSpy.Contracts.Disassembly.NativeVariableInfo(true, 0, "v") },
            "M", "M", "mod");
        Assert.Equal(1, code.Blocks.Length);
        var sym = new dnSpy.Contracts.Disassembly.SymbolResolverResult(dnSpy.Contracts.Disassembly.SymbolKind.Function, "f", 0x401000);
        Assert.Equal("f", sym.Symbol);
        var x86Info = (dnSpy.Contracts.Disassembly.X86NativeCodeInfo)code.CodeInfo!;
        Assert.Equal(dnSpy.Contracts.Disassembly.X86Register.RAX, x86Info.Variables[0].Register);
        Assert.True(x86Info.Variables[0].IsArgument);

        var opts = new dnSpy.Contracts.AsmEditor.Compiler.NewTypeOptions
        {
            Name = "C",
            Namespace = "N",
            Kind = dnSpy.Contracts.AsmEditor.Compiler.NewTypeKind.Class,
            Accessibility = dnSpy.Contracts.AsmEditor.Compiler.NewTypeAccessibility.Public,
            IsSealed = true,
        };
        Assert.Equal("C", opts.Name);
        var diag = new dnSpy.Contracts.AsmEditor.Compiler.CompilerDiagnostic(
            dnSpy.Contracts.AsmEditor.Compiler.CompilerDiagnosticSeverity.Error,
            "bad", "CS0001", null, "a.cs",
            new dnSpy.Contracts.AsmEditor.Compiler.LineLocationSpan(
                new dnSpy.Contracts.AsmEditor.Compiler.LineLocation(0, 1),
                new dnSpy.Contracts.AsmEditor.Compiler.LineLocation(0, 2)));
        Assert.Contains("CS0001", diag.ToString());
        var failed = new dnSpy.Contracts.AsmEditor.Compiler.CompilationResult(new[] { diag });
        Assert.False(failed.Success);
        Assert.Single(failed.Diagnostics);
        var ok = new dnSpy.Contracts.AsmEditor.Compiler.CompilationResult(new byte[] { 1, 2 });
        Assert.True(ok.Success);
        Assert.Equal(new byte[] { 1, 2 }, ok.RawFile);
        var debug = new dnSpy.Contracts.AsmEditor.Compiler.DebugFileResult(dnSpy.Contracts.AsmEditor.Compiler.DebugFileFormat.PortablePdb, new byte[] { 9 });
        Assert.Equal(dnSpy.Contracts.AsmEditor.Compiler.DebugFileFormat.PortablePdb, debug.Format);
    }

    [Fact]
    public void Utilities_Etw_BackgroundImage_Work()
    {
        var settings = new dnSpy.Contracts.BackgroundImage.DefaultImageSettings
        {
            Images = new[] { "a.png" },
            Opacity = 0.5,
            ImagePlacement = dnSpy.Contracts.BackgroundImage.ImagePlacement.BottomRight,
            IsEnabled = true,
        };
        Assert.Equal(0.5, settings.Opacity);
        Assert.Equal(dnSpy.Contracts.BackgroundImage.ImagePlacement.BottomRight, settings.ImagePlacement);
        var attr = new dnSpy.Contracts.BackgroundImage.ExportBackgroundImageOptionDefinitionAttribute(42);
        Assert.Equal(42, attr.Order);
        Assert.NotNull(dnSpy.Contracts.ETW.DnSpyEventSource.Log);
        dnSpy.Contracts.ETW.DnSpyEventSource.Log.CompileStart();
        dnSpy.Contracts.ETW.DnSpyEventSource.Log.CompileStop();
        Assert.Equal("Hello\nWorld", dnSpy.Contracts.Utilities.UIUtilities.TruncateWithElipsis("Hello\nWorld", 50));
        Assert.Equal("abc...", dnSpy.Contracts.Utilities.UIUtilities.TruncateWithElipsis("abcdef", 3));
        Assert.Equal("__File", dnSpy.Contracts.Utilities.UIUtilities.EscapeMenuItemHeader("_File"));
    }

    [Fact]
    public void DecompilerTypes_ReflectOverloads_ArePresent()
    {
        var logic = typeof(dnSpy.Contracts.Decompiler.TextSpan).Assembly;
        Assert.NotNull(logic.GetType("dnSpy.Contracts.Decompiler.DecompilerOutputExtensions"));
        Assert.NotNull(logic.GetType("dnSpy.Contracts.Decompiler.MethodDebugInfo"));
        Assert.NotNull(logic.GetType("dnSpy.Contracts.Decompiler.MethodDebugScope"));
        Assert.NotNull(logic.GetType("dnSpy.Contracts.Decompiler.TextSpan"));
        Assert.NotNull(logic.GetType("dnSpy.Contracts.Decompiler.ILSpan"));
        Assert.NotNull(logic.GetType("dnSpy.Contracts.Decompiler.StringBuilderDecompilerOutput"));
        Assert.NotNull(logic.GetType("dnSpy.Contracts.Decompiler.TextWriterDecompilerOutput"));
        Assert.NotNull(logic.GetType("dnSpy.Contracts.Decompiler.GenericArgumentResolver"));
        Assert.NotNull(logic.GetType("dnSpy.Contracts.Decompiler.TypesHierarchyHelpers"));
        Assert.NotNull(logic.GetType("dnSpy.Contracts.Decompiler.CustomAttributesUtils"));
        Assert.NotNull(logic.GetType("dnSpy.Contracts.Utilities.SimpleTypeConverter"));
        Assert.NotNull(logic.GetType("dnSpy.Contracts.Utilities.DotNetPathProvider"));
        var dnspy = typeof(dnSpy.Contracts.Hex.HexPosition).Assembly;
        Assert.NotNull(dnspy.GetType("dnSpy.Contracts.Hex.HexBuffer"));
        Assert.NotNull(dnspy.GetType("dnSpy.Contracts.Hex.HexBufferFile") ?? dnspy.GetType("dnSpy.Contracts.Hex.Files.HexBufferFile"));
        Assert.NotNull(dnspy.GetType("dnSpy.Contracts.Hex.Files.PE.PeHeaders"));
        Assert.NotNull(dnspy.GetType("dnSpy.Contracts.Hex.Files.DotNet.DotNetHeaders"));
        Assert.NotNull(dnspy.GetType("dnSpy.Contracts.Hex.Files.DotNet.MDToken"));
        Assert.NotNull(dnspy.GetType("dnSpy.Contracts.Hex.Editor.HexView"));
        Assert.NotNull(dnspy.GetType("dnSpy.Contracts.Hex.Tagging.HexTag"));
        Assert.NotNull(dnspy.GetType("dnSpy.Contracts.Disassembly.NativeCode"));
        Assert.NotNull(dnspy.GetType("dnSpy.Contracts.AsmEditor.Compiler.ILanguageCompiler"));
    }
}
