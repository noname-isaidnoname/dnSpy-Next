// GPLv3-compatible classic dnSpy logic decompiler contracts (subset adapted from dnSpy,
// Copyright (C) 2014-2019 de4dot@gmail.com). Classic .x.dll extensions bind to these types.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Globalization;
using System.Linq;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.PE;
using dnSpy.Contracts.Text;

namespace dnSpy.Contracts.Decompiler
{
    public readonly struct TextSpan : IEquatable<TextSpan>
    {
        readonly int start, end;
        public int Start => start;
        public int End => end;
        public int Length => end - start;
        public bool IsEmpty => end == start;

        public TextSpan(int start, int length)
        {
            if (start < 0)
                throw new ArgumentOutOfRangeException(nameof(start));
            this.start = start;
            end = start + length;
            if (end < start)
                throw new ArgumentOutOfRangeException(nameof(length));
        }

        public static TextSpan FromBounds(int start, int end) => new TextSpan(start, end - start);
        public static bool operator ==(TextSpan left, TextSpan right) => left.Equals(right);
        public static bool operator !=(TextSpan left, TextSpan right) => !left.Equals(right);
        public bool Contains(int position) => start <= position && position < end;
        public bool Intersects(int position) => start <= position && position <= end;
        public bool Equals(TextSpan other) => start == other.start && end == other.end;
        public override bool Equals(object? obj) => obj is TextSpan other && Equals(other);
        public override int GetHashCode() => start ^ ((end << 16) | (end >> 16));
        public override string ToString() => "[" + start.ToString() + "," + end.ToString() + ")";
    }

    public readonly struct ILSpan : IEquatable<ILSpan>
    {
        readonly uint start, end;
        public uint Start => start;
        public uint End => end;
        public uint Length => end - start;
        public bool IsEmpty => end == start;

        public ILSpan(uint start, uint length)
        {
            this.start = start;
            end = start + length;
        }

        public static ILSpan FromBounds(uint start, uint end)
        {
            if (end < start)
                throw new ArgumentOutOfRangeException(nameof(end));
            return new ILSpan(start, end - start);
        }

        public static List<ILSpan> OrderAndCompact(IEnumerable<ILSpan> input) => OrderAndCompactList(input.ToList());

        public static List<ILSpan> OrderAndCompactList(List<ILSpan> input)
        {
            if (input.Count <= 1)
                return input;
            input.Sort(ILSpanComparer.Instance);
            var res = new List<ILSpan>();
            var curr = input[0];
            res.Add(curr);
            for (int i = 1; i < input.Count; i++)
            {
                var next = input[i];
                if (curr.End == next.Start)
                    res[res.Count - 1] = curr = new ILSpan(curr.Start, next.End - curr.Start);
                else if (next.Start > curr.End)
                {
                    res.Add(next);
                    curr = next;
                }
                else if (next.End > curr.End)
                    res[res.Count - 1] = curr = new ILSpan(curr.Start, next.End - curr.Start);
            }
            return res;
        }

        sealed class ILSpanComparer : IComparer<ILSpan>
        {
            public static readonly ILSpanComparer Instance = new ILSpanComparer();
            public int Compare(ILSpan x, ILSpan y)
            {
                int c = unchecked((int)x.Start - (int)y.Start);
                if (c != 0)
                    return c;
                return unchecked((int)y.End - (int)x.End);
            }
        }

        public static bool operator ==(ILSpan left, ILSpan right) => left.Equals(right);
        public static bool operator !=(ILSpan left, ILSpan right) => !left.Equals(right);
        public bool Equals(ILSpan other) => start == other.start && end == other.end;
        public override bool Equals(object? obj) => obj is ILSpan other && Equals(other);
        public override int GetHashCode() => (int)(start ^ ((end << 16) | (end >> 16)));
        public override string ToString() => "[" + start.ToString("X4") + "," + end.ToString("X4") + ")";
    }

    public readonly struct TextSpanData<T>
    {
        public TextSpan Span { get; }
        public T Data { get; }
        public TextSpanData(TextSpan span, T data)
        {
            Span = span;
            Data = data;
        }
    }

    public sealed class AddressReference : IEquatable<AddressReference?>
    {
        public string Filename { get; }
        public bool IsRVA { get; }
        public ulong Address { get; }
        public ulong Length { get; }
        public AddressReference(string? filename, bool isRva, ulong address, ulong length)
        {
            Filename = filename ?? string.Empty;
            IsRVA = isRva;
            Address = address;
            Length = length;
        }
        public bool Equals(AddressReference? other) =>
            other is not null && IsRVA == other.IsRVA && Address == other.Address && Length == other.Length &&
            StringComparer.OrdinalIgnoreCase.Equals(Filename, other.Filename);
        public override bool Equals(object? obj) => Equals(obj as AddressReference);
        public override int GetHashCode() =>
            StringComparer.OrdinalIgnoreCase.GetHashCode(Filename) ^ (IsRVA ? 0 : int.MinValue) ^
            (int)Address ^ (int)(Address >> 32) ^ (int)Length ^ (int)(Length >> 64);
        public override string ToString() => "[" + Filename + ":" + (IsRVA ? "RVA " : "") + Address.ToString("X") + ":" + Length.ToString("X") + "]";
    }

    public class TokenReference : IEquatable<TokenReference?>
    {
        public ModuleDef ModuleDef { get; }
        public uint Token { get; }
        public TokenReference(IMemberRef reference) : this(reference.Module, reference.MDToken.Raw) { }
        public TokenReference(ModuleDef module, uint token)
        {
            ModuleDef = module ?? throw new ArgumentNullException(nameof(module));
            Token = token;
        }
        public bool Equals(TokenReference? other) => other is not null && Token == other.Token && ModuleDef == other.ModuleDef;
        public override bool Equals(object? obj) => Equals(obj as TokenReference);
        public override int GetHashCode() => (ModuleDef is null ? 0 : ModuleDef.GetHashCode()) ^ (int)Token;
        public override string ToString() => new MDToken(Token).ToString() + " " + ModuleDef.ToString();
    }

    public sealed class InstructionReference : IEquatable<InstructionReference?>
    {
        public MethodDef Method { get; }
        public Instruction Instruction { get; }
        public InstructionReference(MethodDef method, Instruction instruction)
        {
            Method = method ?? throw new ArgumentNullException(nameof(method));
            Instruction = instruction ?? throw new ArgumentNullException(nameof(instruction));
        }
        public bool Equals(InstructionReference? other) => other is not null && Method == other.Method && Instruction == other.Instruction;
        public override bool Equals(object? obj) => Equals(obj as InstructionReference);
        public override int GetHashCode() => Method.GetHashCode() ^ Instruction.GetHashCode();
    }

    public readonly struct InstructionBytesReference
    {
        public MethodDef Method { get; }
        public Instruction Instruction { get; }
        public InstructionBytesReference(MethodDef method, Instruction instruction)
        {
            Method = method ?? throw new ArgumentNullException(nameof(method));
            Instruction = instruction ?? throw new ArgumentNullException(nameof(instruction));
        }
    }

    public sealed class NamespaceReference : IEquatable<NamespaceReference?>
    {
        public AssemblyRef? Assembly { get; }
        public string? Namespace { get; }
        public NamespaceReference(IAssembly? assembly, string? @namespace)
        {
            Assembly = assembly as AssemblyRef;
            Namespace = @namespace;
        }
        public bool Equals(NamespaceReference? other) =>
            other is not null && ReferenceEquals(Assembly, other.Assembly) && string.Equals(Namespace, other.Namespace, StringComparison.Ordinal);
        public override bool Equals(object? obj) => Equals(obj as NamespaceReference);
        public override int GetHashCode() =>
            (Assembly is null ? 0 : Assembly.GetHashCode()) ^ (Namespace is null ? 0 : StringComparer.Ordinal.GetHashCode(Namespace));
        public override string ToString() => Namespace ?? string.Empty;
    }

    public readonly struct LineSeparator
    {
        public int Position { get; }
        public LineSeparator(int position) => Position = position;
    }

    public readonly struct SpanReference
    {
        public object Reference { get; }
        public TextSpan Span { get; }
        public string? Id { get; }
        public SpanReference(object reference, TextSpan span, string? id)
        {
            Reference = reference;
            Span = span;
            Id = id;
        }
    }

    public readonly struct SourceStatement : IEquatable<SourceStatement>
    {
        internal static readonly SpanStartComparerImpl SpanStartComparer = new SpanStartComparerImpl();
        readonly ILSpan ilSpan;
        readonly TextSpan textSpan;
        public ILSpan ILSpan => ilSpan;
        public TextSpan TextSpan => textSpan;

        internal sealed class SpanStartComparerImpl : IComparer<SourceStatement>
        {
            public int Compare(SourceStatement x, SourceStatement y) => (int)(x.ilSpan.Start - y.ilSpan.Start);
        }

        public SourceStatement(ILSpan ilSpan, TextSpan textSpan)
        {
            this.ilSpan = ilSpan;
            this.textSpan = textSpan;
        }

        public static bool operator ==(SourceStatement left, SourceStatement right) => left.Equals(right);
        public static bool operator !=(SourceStatement left, SourceStatement right) => !left.Equals(right);
        public bool Equals(SourceStatement other) => ilSpan.Equals(other.ilSpan) && textSpan.Equals(other.textSpan);
        public override bool Equals(object? obj) => obj is SourceStatement other && Equals(other);
        public override int GetHashCode() => ilSpan.GetHashCode() ^ textSpan.GetHashCode();
        public override string ToString() => "{" + ilSpan.ToString() + "," + textSpan.ToString() + "}";
    }

    public readonly struct MethodSourceStatement : IEquatable<MethodSourceStatement>
    {
        public MethodDef Method { get; }
        public SourceStatement Statement { get; }
        public MethodSourceStatement(MethodDef method, SourceStatement statement)
        {
            Method = method ?? throw new ArgumentNullException(nameof(method));
            Statement = statement;
        }
        public static bool operator ==(MethodSourceStatement left, MethodSourceStatement right) => left.Equals(right);
        public static bool operator !=(MethodSourceStatement left, MethodSourceStatement right) => !left.Equals(right);
        public bool Equals(MethodSourceStatement other) => Method == other.Method && Statement.Equals(other.Statement);
        public override bool Equals(object? obj) => obj is MethodSourceStatement other && Equals(other);
        public override int GetHashCode() => Method.GetHashCode() ^ Statement.GetHashCode();
        public override string ToString() => "{" + Statement.ToString() + "," + Method.ToString() + "}";
    }

    public sealed class MethodStatementReference : IEquatable<MethodStatementReference?>
    {
        public MethodDef Method { get; }
        public uint? Offset { get; }
        public MethodStatementReference(MethodDef method, uint? offset = null)
        {
            Method = method ?? throw new ArgumentNullException(nameof(method));
            Offset = offset;
        }
        public bool Equals(MethodStatementReference? other) => other is not null && Method == other.Method && Offset == other.Offset;
        public override bool Equals(object? obj) => Equals(obj as MethodStatementReference);
        public override int GetHashCode() => Method.GetHashCode() ^ Offset.GetHashCode();
    }

    [Flags]
    public enum CodeBracesRangeFlags
    {
        BraceKind_None = 0,
        BraceKind_Parentheses = 0x00000001,
        BraceKind_CurlyBraces = 0x00000002,
        BraceKind_SquareBrackets = 0x00000003,
        BraceKind_AngleBrackets = 0x00000004,
        BraceKind_DoubleQuotes = 0x00000005,
        BraceKind_SingleQuotes = 0x00000006,
        BraceKind_OtherBraces = 0x00000007,
        BlockKind_None = 0,
        BlockKind_Namespace = 0x00000100,
        BlockKind_Type = 0x00000200,
        BlockKind_Module = 0x00000300,
        BlockKind_ValueType = 0x00000400,
        BlockKind_Interface = 0x00000500,
        BlockKind_Method = 0x00000600,
        BlockKind_Accessor = 0x00000700,
        BlockKind_AnonymousMethod = 0x00000800,
        BlockKind_Constructor = 0x00000900,
        BlockKind_Destructor = 0x00000A00,
        BlockKind_Operator = 0x00000B00,
        BlockKind_Conditional = 0x00000C00,
        BlockKind_Loop = 0x00000D00,
        BlockKind_Property = 0x00000E00,
        BlockKind_Event = 0x00000F00,
        BlockKind_Try = 0x00001000,
        BlockKind_Catch = 0x00001100,
        BlockKind_Filter = 0x00001200,
        BlockKind_Finally = 0x00001300,
        BlockKind_Fault = 0x00001400,
        BlockKind_Lock = 0x00001500,
        BlockKind_Using = 0x00001600,
        BlockKind_Fixed = 0x00001700,
        BlockKind_Switch = 0x00001800,
        BlockKind_Case = 0x00001900,
        BlockKind_LocalFunction = 0x00001A00,
        BlockKind_Other = 0x00001B00,
        BlockKind_Xml = 0x00001C00,
        BlockKind_Xaml = 0x00001D00,
        NamespaceBraces = BraceKind_CurlyBraces | BlockKind_Namespace,
        TypeBraces = BraceKind_CurlyBraces | BlockKind_Type,
        ModuleBraces = BraceKind_CurlyBraces | BlockKind_Module,
        ValueTypeBraces = BraceKind_CurlyBraces | BlockKind_ValueType,
        InterfaceBraces = BraceKind_CurlyBraces | BlockKind_Interface,
        MethodBraces = BraceKind_CurlyBraces | BlockKind_Method,
        AccessorBraces = BraceKind_CurlyBraces | BlockKind_Accessor,
        AnonymousMethodBraces = BraceKind_CurlyBraces | BlockKind_AnonymousMethod,
        ConstructorBraces = BraceKind_CurlyBraces | BlockKind_Constructor,
        DestructorBraces = BraceKind_CurlyBraces | BlockKind_Destructor,
        OperatorBraces = BraceKind_CurlyBraces | BlockKind_Operator,
        ConditionalBraces = BraceKind_CurlyBraces | BlockKind_Conditional,
        LoopBraces = BraceKind_CurlyBraces | BlockKind_Loop,
        PropertyBraces = BraceKind_CurlyBraces | BlockKind_Property,
        EventBraces = BraceKind_CurlyBraces | BlockKind_Event,
        TryBraces = BraceKind_CurlyBraces | BlockKind_Try,
        CatchBraces = BraceKind_CurlyBraces | BlockKind_Catch,
        FilterBraces = BraceKind_CurlyBraces | BlockKind_Filter,
        FinallyBraces = BraceKind_CurlyBraces | BlockKind_Finally,
        FaultBraces = BraceKind_CurlyBraces | BlockKind_Fault,
        LockBraces = BraceKind_CurlyBraces | BlockKind_Lock,
        UsingBraces = BraceKind_CurlyBraces | BlockKind_Using,
        FixedBraces = BraceKind_CurlyBraces | BlockKind_Fixed,
        SwitchBraces = BraceKind_CurlyBraces | BlockKind_Switch,
        CaseBraces = BraceKind_CurlyBraces | BlockKind_Case,
        LocalFunctionBraces = BraceKind_CurlyBraces | BlockKind_LocalFunction,
        OtherBlockBraces = BraceKind_CurlyBraces | BlockKind_Other,
        XmlBlockBraces = BraceKind_OtherBraces | BlockKind_Xml,
        XamlBlockBraces = BraceKind_OtherBraces | BlockKind_Xaml,
        SingleQuotes = BraceKind_SingleQuotes | BlockKind_None,
        DoubleQuotes = BraceKind_DoubleQuotes | BlockKind_None,
        Parentheses = BraceKind_Parentheses | BlockKind_None,
        AngleBrackets = BraceKind_AngleBrackets | BlockKind_None,
        SquareBrackets = BraceKind_SquareBrackets | BlockKind_None,
        CurlyBraces = BraceKind_CurlyBraces | BlockKind_None,
        OtherBraces = BraceKind_OtherBraces | BlockKind_None,
    }

    public static class CodeBracesRangeFlagsHelper
    {
        const CodeBracesRangeFlags BraceKindMask = (CodeBracesRangeFlags)0x00000007;
        const CodeBracesRangeFlags BlockKindMask = (CodeBracesRangeFlags)0x00001F00;
        public static CodeBracesRangeFlags ToBraceKind(this CodeBracesRangeFlags flags) => flags & BraceKindMask;
        public static CodeBracesRangeFlags ToBlockKind(this CodeBracesRangeFlags flags) => flags & BlockKindMask;
        public static bool IsBraces(this CodeBracesRangeFlags flags) => (flags & BraceKindMask) != CodeBracesRangeFlags.BraceKind_None;
        public static bool IsBlock(this CodeBracesRangeFlags flags) => (flags & BlockKindMask) != CodeBracesRangeFlags.BlockKind_None;
    }

    public sealed class CodeBracesRange
    {
        public TextSpan Left { get; }
        public TextSpan Right { get; }
        public CodeBracesRangeFlags Flags { get; }
        public CodeBracesRange(TextSpan left, TextSpan right, CodeBracesRangeFlags flags)
        {
            Left = left;
            Right = right;
            Flags = flags;
        }
    }

    public enum StateMachineKind
    {
        None,
        IteratorMethod,
        AsyncMethod,
    }

    public readonly struct AsyncStepInfo
    {
        public uint YieldOffset { get; }
        public MethodDef ResumeMethod { get; }
        public uint ResumeOffset { get; }
        public AsyncStepInfo(uint yieldOffset, MethodDef resumeMethod, uint resumeOffset)
        {
            YieldOffset = yieldOffset;
            ResumeMethod = resumeMethod ?? throw new ArgumentNullException(nameof(resumeMethod));
            ResumeOffset = resumeOffset;
        }
    }

    public sealed class AsyncMethodDebugInfo
    {
        public AsyncStepInfo[] StepInfos { get; }
        public FieldDef? BuilderField { get; }
        public uint CatchHandlerOffset { get; }
        public uint SetResultOffset { get; }
        public AsyncMethodDebugInfo(AsyncStepInfo[] stepInfos, FieldDef? builderField, uint catchHandlerOffset, uint setResultOffset)
        {
            StepInfos = stepInfos ?? throw new ArgumentNullException(nameof(stepInfos));
            BuilderField = builderField;
            CatchHandlerOffset = catchHandlerOffset;
            SetResultOffset = setResultOffset;
        }
    }

    [Flags]
    public enum SourceVariableFlags
    {
        None = 0,
        DecompilerGenerated = 0x00000001,
        ReadOnlyReference = 0x00000002,
    }

    public interface ISourceVariable
    {
        IVariable? Variable { get; }
        bool IsLocal { get; }
        bool IsParameter { get; }
        string Name { get; }
        TypeSig Type { get; }
        FieldDef? HoistedField { get; }
        SourceVariableFlags Flags { get; }
        bool IsDecompilerGenerated { get; }
    }

    public sealed class SourceLocal : ISourceVariable
    {
        public Local? Local { get; }
        IVariable? ISourceVariable.Variable => Local;
        bool ISourceVariable.IsLocal => true;
        bool ISourceVariable.IsParameter => false;
        public string Name { get; }
        public TypeSig Type { get; }
        public FieldDef? HoistedField { get; }
        public SourceVariableFlags Flags { get; }
        public bool IsDecompilerGenerated => (Flags & SourceVariableFlags.DecompilerGenerated) != 0;

        public SourceLocal(Local? local, string name, TypeSig type, SourceVariableFlags flags)
        {
            Local = local;
            Name = name ?? throw new ArgumentNullException(nameof(name));
            Type = type ?? throw new ArgumentNullException(nameof(type));
            if (local is null)
                flags |= SourceVariableFlags.DecompilerGenerated;
            else
                flags &= ~SourceVariableFlags.DecompilerGenerated;
            Flags = flags;
        }

        public SourceLocal(Local? local, string name, FieldDef hoistedField, SourceVariableFlags flags)
        {
            Local = local;
            Name = name ?? throw new ArgumentNullException(nameof(name));
            HoistedField = hoistedField ?? throw new ArgumentNullException(nameof(hoistedField));
            Type = hoistedField.FieldType;
            Flags = flags & ~SourceVariableFlags.DecompilerGenerated;
        }
    }

    public sealed class SourceParameter : ISourceVariable
    {
        public Parameter Parameter { get; }
        IVariable? ISourceVariable.Variable => Parameter;
        bool ISourceVariable.IsLocal => false;
        bool ISourceVariable.IsParameter => true;
        bool ISourceVariable.IsDecompilerGenerated => (Flags & SourceVariableFlags.DecompilerGenerated) != 0;
        public string Name { get; }
        public TypeSig Type { get; }
        public FieldDef? HoistedField { get; }
        public SourceVariableFlags Flags { get; }

        public SourceParameter(Parameter parameter, string name, TypeSig type, SourceVariableFlags flags)
        {
            Parameter = parameter ?? throw new ArgumentNullException(nameof(parameter));
            Name = name ?? throw new ArgumentNullException(nameof(name));
            Type = type ?? throw new ArgumentNullException(nameof(type));
            Flags = flags;
        }

        public SourceParameter(Parameter parameter, string name, FieldDef hoistedField, SourceVariableFlags flags)
        {
            Parameter = parameter ?? throw new ArgumentNullException(nameof(parameter));
            Name = name ?? throw new ArgumentNullException(nameof(name));
            HoistedField = hoistedField ?? throw new ArgumentNullException(nameof(hoistedField));
            Type = hoistedField.FieldType;
            Flags = flags;
        }
    }

    public sealed class MethodDebugScope
    {
        public ILSpan Span { get; }
        public MethodDebugScope[] Scopes { get; }
        public SourceLocal[] Locals { get; }
        public ImportInfo[] Imports { get; }
        public MethodDebugConstant[] Constants { get; }
        public MethodDebugScope(ILSpan span, MethodDebugScope[] scopes, SourceLocal[] locals, ImportInfo[] imports, MethodDebugConstant[] constants)
        {
            Span = span;
            Scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
            Locals = locals ?? throw new ArgumentNullException(nameof(locals));
            Imports = imports ?? throw new ArgumentNullException(nameof(imports));
            Constants = constants ?? throw new ArgumentNullException(nameof(constants));
        }
    }

    public enum ImportInfoKind
    {
        Namespace,
        Type,
        NamespaceOrType,
        Assembly,
        XmlNamespace,
        MethodToken,
        CurrentNamespace,
        DefaultNamespace,
    }

    public enum VBImportScopeKind
    {
        None,
        File,
        Project,
    }

    public readonly struct ImportInfo
    {
        public ImportInfoKind TargetKind { get; }
        public VBImportScopeKind VBImportScopeKind { get; }
        public string? Target { get; }
        public string? Alias { get; }
        public string? ExternAlias { get; }
        public ImportInfo(ImportInfoKind targetKind, string? target = null, string? alias = null, string? externAlias = null, VBImportScopeKind importScopeKind = VBImportScopeKind.None)
        {
            TargetKind = targetKind;
            Target = target;
            Alias = alias;
            ExternAlias = externAlias;
            VBImportScopeKind = importScopeKind;
        }
        public static ImportInfo CreateNamespace(string @namespace) => new ImportInfo(ImportInfoKind.Namespace, target: @namespace);
        public static ImportInfo CreateNamespace(string @namespace, string externAlias) => new ImportInfo(ImportInfoKind.Namespace, target: @namespace, externAlias: externAlias);
        public static ImportInfo CreateType(string type) => new ImportInfo(ImportInfoKind.Type, target: type);
        public static ImportInfo CreateNamespaceAlias(string @namespace, string alias) => new ImportInfo(ImportInfoKind.Namespace, target: @namespace, alias: alias);
        public static ImportInfo CreateTypeAlias(string type, string alias) => new ImportInfo(ImportInfoKind.Type, target: type, alias: alias);
        public static ImportInfo CreateNamespaceAlias(string @namespace, string alias, string externAlias) => new ImportInfo(ImportInfoKind.Namespace, target: @namespace, alias: alias, externAlias: externAlias);
        public static ImportInfo CreateAssembly(string externAlias) => new ImportInfo(ImportInfoKind.Assembly, externAlias: externAlias);
        public static ImportInfo CreateAssembly(string externAlias, string assembly) => new ImportInfo(ImportInfoKind.Assembly, externAlias: externAlias, target: assembly);
        public static ImportInfo CreateCurrentNamespace() => new ImportInfo(ImportInfoKind.CurrentNamespace, target: string.Empty);
        public static ImportInfo CreateNamespaceOrType(string namespaceOrType, string alias, VBImportScopeKind importScopeKind) => new ImportInfo(ImportInfoKind.NamespaceOrType, target: namespaceOrType, alias: alias, importScopeKind: importScopeKind);
        public static ImportInfo CreateXmlNamespace(string xmlNamespace, string alias, VBImportScopeKind importScopeKind) => new ImportInfo(ImportInfoKind.XmlNamespace, target: xmlNamespace, alias: alias, importScopeKind: importScopeKind);
        public static ImportInfo CreateType(string type, VBImportScopeKind importScopeKind) => new ImportInfo(ImportInfoKind.Type, target: type, importScopeKind: importScopeKind);
        public static ImportInfo CreateNamespace(string @namespace, VBImportScopeKind importScopeKind) => new ImportInfo(ImportInfoKind.Namespace, target: @namespace, importScopeKind: importScopeKind);
        public static ImportInfo CreateMethodToken(string token, VBImportScopeKind importScopeKind) => new ImportInfo(ImportInfoKind.MethodToken, target: token, importScopeKind: importScopeKind);
        public static ImportInfo CreateDefaultNamespace(string @namespace) => new ImportInfo(ImportInfoKind.DefaultNamespace, target: @namespace);
    }

    public readonly struct MethodDebugConstant
    {
        public string Name { get; }
        public TypeSig Type { get; }
        public object Value { get; }
        public MethodDebugConstant(string name, TypeSig type, object value)
        {
            Name = name ?? throw new ArgumentNullException(nameof(name));
            Type = type ?? throw new ArgumentNullException(nameof(type));
            Value = value;
        }
    }
}

namespace dnSpy.Contracts.Decompiler
{
    public sealed class MethodDebugInfoBuilder
    {
        readonly MethodDef method;
        readonly MethodDef? kickoffMethod;
        readonly StateMachineKind stateMachineKind;
        readonly List<SourceStatement> statements;
        public string? CompilerName { get; set; }
        public MethodDebugScopeBuilder Scope { get; }
        public SourceParameter[]? Parameters { get; set; }
        public AsyncMethodDebugInfo? AsyncInfo { get; set; }
        public int? StartPosition { get; set; }
        public int? EndPosition { get; set; }
        readonly int decompilerSettingsVersion;

        public MethodDebugInfoBuilder(int decompilerSettingsVersion, StateMachineKind stateMachineKind, MethodDef method, MethodDef? kickoffMethod)
        {
            this.decompilerSettingsVersion = decompilerSettingsVersion;
            this.stateMachineKind = stateMachineKind;
            this.method = method ?? throw new ArgumentNullException(nameof(method));
            this.kickoffMethod = kickoffMethod;
            statements = new List<SourceStatement>();
            Scope = new MethodDebugScopeBuilder();
            Scope.Span = ILSpan.FromBounds(0, (uint)(method.Body?.GetCodeSize() ?? 0));
            if (method == kickoffMethod)
                throw new ArgumentException("Method and kickoffMethod must be different");
        }

        public MethodDebugInfoBuilder(int decompilerSettingsVersion, StateMachineKind stateMachineKind, MethodDef method, MethodDef? kickoffMethod, SourceLocal[] locals, SourceParameter[]? parameters, AsyncMethodDebugInfo? asyncInfo)
            : this(decompilerSettingsVersion, stateMachineKind, method, kickoffMethod)
        {
            Scope.Locals.AddRange(locals);
            Parameters = parameters;
            AsyncInfo = asyncInfo;
        }

        public void Add(SourceStatement statement) => statements.Add(statement);

        public MethodDebugInfo Create()
        {
            TextSpan? methodSpan;
            if (StartPosition is not null && EndPosition is not null && StartPosition.Value <= EndPosition.Value)
                methodSpan = TextSpan.FromBounds(StartPosition.Value, EndPosition.Value);
            else
                methodSpan = null;
            return new MethodDebugInfo(CompilerName, decompilerSettingsVersion, stateMachineKind, method, kickoffMethod, Parameters, statements.ToArray(), Scope.ToScope(), methodSpan, AsyncInfo);
        }
    }

    public sealed class MethodDebugInfo
    {
        public string? CompilerName { get; }
        public int DecompilerSettingsVersion { get; }
        public StateMachineKind StateMachineKind { get; }
        public MethodDef Method { get; }
        public MethodDef? KickoffMethod { get; }
        public SourceParameter[] Parameters { get; }
        public SourceStatement[] Statements { get; }
        public AsyncMethodDebugInfo? AsyncInfo { get; }
        public MethodDebugScope Scope { get; }
        public TextSpan Span { get; }
        public bool HasSpan => Span.Start != 0 && Span.End != 0;

        public MethodDebugInfo(string? compilerName, int decompilerSettingsVersion, StateMachineKind stateMachineKind, MethodDef method, MethodDef? kickoffMethod, SourceParameter[]? parameters, SourceStatement[] statements, MethodDebugScope scope, TextSpan? methodSpan, AsyncMethodDebugInfo? asyncMethodDebugInfo)
        {
            if (statements is null)
                throw new ArgumentNullException(nameof(statements));
            CompilerName = compilerName;
            Method = method ?? throw new ArgumentNullException(nameof(method));
            KickoffMethod = kickoffMethod;
            Parameters = parameters ?? Array.Empty<SourceParameter>();
            if (statements.Length > 1)
                Array.Sort(statements, SourceStatement.SpanStartComparer);
            DecompilerSettingsVersion = decompilerSettingsVersion;
            StateMachineKind = stateMachineKind;
            Statements = statements;
            Scope = scope ?? throw new ArgumentNullException(nameof(scope));
            Span = methodSpan ?? CalculateMethodSpan(statements) ?? new TextSpan(0, 0);
            AsyncInfo = asyncMethodDebugInfo;
        }

        static TextSpan? CalculateMethodSpan(SourceStatement[] statements)
        {
            int min = int.MaxValue;
            int max = int.MinValue;
            foreach (var statement in statements)
            {
                if (min > statement.TextSpan.Start)
                    min = statement.TextSpan.Start;
                if (max < statement.TextSpan.End)
                    max = statement.TextSpan.End;
            }
            return min <= max ? TextSpan.FromBounds(min, max) : (TextSpan?)null;
        }

        public SourceStatement? GetSourceStatementByTextOffset(int lineStart, int lineEnd, int textPosition)
        {
            if (lineStart >= Span.End || lineEnd < Span.Start)
                return null;
            SourceStatement? intersection = null;
            foreach (var statement in Statements)
            {
                if (statement.TextSpan.Start <= textPosition)
                {
                    if (textPosition < statement.TextSpan.End)
                        return statement;
                    if (textPosition == statement.TextSpan.End)
                    {
                        if (intersection is null || statement.TextSpan.Start > intersection.Value.TextSpan.Start)
                            intersection = statement;
                    }
                }
            }
            if (intersection is not null)
                return intersection;
            var list = new List<SourceStatement>();
            foreach (var statement in Statements)
            {
                if (lineStart < statement.TextSpan.End && lineEnd > statement.TextSpan.Start)
                    list.Add(statement);
            }
            list.Sort((a, b) =>
            {
                var d = Math.Abs(a.TextSpan.Start - textPosition) - Math.Abs(b.TextSpan.Start - textPosition);
                if (d != 0)
                    return d;
                return (int)(a.ILSpan.Start - b.ILSpan.Start);
            });
            if (list.Count > 0)
                return list[0];
            return null;
        }

        public SourceStatement? GetSourceStatementByCodeOffset(uint ilOffset)
        {
            foreach (var statement in Statements)
            {
                if (statement.ILSpan.Start <= ilOffset && ilOffset < statement.ILSpan.End)
                    return statement;
            }
            return null;
        }
    }

    public sealed class MethodDebugScopeBuilder
    {
        public ILSpan Span { get; set; }
        public List<MethodDebugScopeBuilder> Scopes => scopes ??= new List<MethodDebugScopeBuilder>();
        List<MethodDebugScopeBuilder>? scopes;
        public List<SourceLocal> Locals => locals ??= new List<SourceLocal>();
        List<SourceLocal>? locals;
        public List<ImportInfo> Imports => imports ??= new List<ImportInfo>();
        List<ImportInfo>? imports;
        public List<MethodDebugConstant> Constants => constants ??= new List<MethodDebugConstant>();
        List<MethodDebugConstant>? constants;

        public MethodDebugScope ToScope() =>
            new MethodDebugScope(
                Span,
                scopes is null ? Array.Empty<MethodDebugScope>() : ToScopes(scopes),
                locals is null || locals.Count == 0 ? Array.Empty<SourceLocal>() : locals.ToArray(),
                imports is null || imports.Count == 0 ? Array.Empty<ImportInfo>() : imports.ToArray(),
                constants is null || constants.Count == 0 ? Array.Empty<MethodDebugConstant>() : constants.ToArray());

        static MethodDebugScope[] ToScopes(List<MethodDebugScopeBuilder> scopes)
        {
            var res = new MethodDebugScope[scopes.Count];
            for (int i = 0; i < res.Length; i++)
                res[i] = scopes[i].ToScope();
            return res;
        }
    }

    public sealed class BamlDecompilerOptions
    {
        public string? InternalClassModifier { get; set; }
        public string? PublicFieldModifier { get; set; }
        public static BamlDecompilerOptions Create(IDecompiler decompiler)
        {
            if (decompiler is null)
                throw new ArgumentNullException(nameof(decompiler));
            if (decompiler.GenericGuid == DecompilerConstants.LANGUAGE_VISUALBASIC)
                return CreateVisualBasic();
            return CreateCSharp();
        }
        public static BamlDecompilerOptions CreateCSharp() => new BamlDecompilerOptions
        {
            InternalClassModifier = "internal",
            PublicFieldModifier = "public",
        };
        public static BamlDecompilerOptions CreateVisualBasic() => new BamlDecompilerOptions
        {
            InternalClassModifier = "Friend",
            PublicFieldModifier = "Public",
        };
        public BamlDecompilerOptions() { }
    }

    public sealed class XamlOutputOptions
    {
        public string IndentChars { get; set; } = "  ";
        public string NewLineChars { get; set; } = Environment.NewLine;
        public bool NewLineOnAttributes { get; set; } = true;
        public XamlOutputOptions() { }
    }

    public interface IBamlDecompiler
    {
        IList<string> Decompile(ModuleDef module, byte[] bamlData, System.Threading.CancellationToken cancellationToken, BamlDecompilerOptions options, Stream output, XamlOutputOptions outputOptions);
        string? DecompileTypeName(ModuleDef module, byte[] bamlData, System.Threading.CancellationToken cancellationToken, BamlDecompilerOptions options);
    }

    public interface IXamlOutputOptionsProvider
    {
        XamlOutputOptions Default { get; }
    }

    public interface IDecompilerCreator
    {
        IEnumerable<IDecompiler> Create();
    }

    public interface IInstructionBytesReader
    {
        bool IsOriginalBytes { get; }
        int ReadByte();
        void SetInstruction(int index, uint offset);
    }

    public interface ISimpleILPrinter
    {
        double Order { get; }
        bool Write(IDecompilerOutput output, IMemberRef member);
        void Write(IDecompilerOutput output, TypeSig type);
        void Write(IDecompilerOutput output, MethodSig method);
    }

    public abstract class DecompileTypeBase
    {
        public IDecompilerOutput Output { get; }
        public DecompilationContext Context { get; }
        protected DecompileTypeBase(IDecompilerOutput output, DecompilationContext ctx)
        {
            Output = output ?? throw new ArgumentNullException(nameof(output));
            Context = ctx ?? throw new ArgumentNullException(nameof(ctx));
        }
    }

    public sealed class DecompileAssemblyInfo : DecompileTypeBase
    {
        public ModuleDef Module { get; }
        public bool KeepAllAttributes { get; set; }
        public DecompileAssemblyInfo(IDecompilerOutput output, DecompilationContext ctx, ModuleDef module)
            : base(output, ctx)
        {
            Module = module ?? throw new ArgumentNullException(nameof(module));
            KeepAllAttributes = false;
        }
    }

    public sealed class DecompilePartialType : DecompileTypeBase
    {
        public TypeDef Type { get; }
        public bool AddPartialKeyword { get; set; }
        public HashSet<IMemberDef> Definitions { get; }
        public bool ShowDefinitions { get; set; }
        public bool UseUsingDeclarations { get; set; }
        public List<ITypeDefOrRef> InterfacesToRemove { get; }
        public DecompilePartialType(IDecompilerOutput output, DecompilationContext ctx, TypeDef type)
            : base(output, ctx)
        {
            Type = type ?? throw new ArgumentNullException(nameof(type));
            AddPartialKeyword = true;
            UseUsingDeclarations = true;
            Definitions = new HashSet<IMemberDef>();
            InterfacesToRemove = new List<ITypeDefOrRef>();
        }
    }

    public sealed class DecompileTypeMethods : DecompileTypeBase
    {
        public TypeDef Type { get; }
        public HashSet<MethodDef> Methods { get; }
        public HashSet<TypeDef> Types { get; }
        public bool ShowAll { get; set; }
        public bool DecompileHidden { get; set; }
        public DecompileTypeMethods(IDecompilerOutput output, DecompilationContext ctx, TypeDef type)
            : base(output, ctx)
        {
            Type = type ?? throw new ArgumentNullException(nameof(type));
            Methods = new HashSet<MethodDef>();
            Types = new HashSet<TypeDef>();
            DecompileHidden = false;
        }
    }

    public static class PredefinedCompilerNames
    {
        public const string MicrosoftCSharp = "MicrosoftCSharp";
        public const string MicrosoftVisualBasic = "MicrosoftVisualBasic";
        public const string MonoCSharp = "MonoCSharp";
    }

    public static class PredefinedCustomDataIds
    {
        public const string DebugInfo = "DebugInfo";
        public const string SpanReference = "SpanReference";
        public const string CodeBracesRange = "CodeBracesRange";
        public const string LineSeparator = "LineSeparator";
    }

    public static class PredefinedSpanReferenceIds
    {
        public const string HighlightRelatedKeywords = "HighlightRelatedKeywords";
    }

    internal static class SimpleXmlParser
    {
        static readonly char[] specialChars = new char[] { '<' };
        static readonly char[] specialCharsTag = new char[] { '<', '>', '"' };

        public static IEnumerable<(string text, object color)> Parse(string text)
        {
            bool inTag = true;
            int index = 0;
            while (index < text.Length)
            {
                int specialIndex = text.IndexOfAny(inTag ? specialCharsTag : specialChars, index);
                if (specialIndex < 0)
                {
                    yield return (text.Substring(index), BoxedTextColor.XmlDocCommentText);
                    break;
                }
                var c = text[specialIndex];
                if (c == '>')
                {
                    yield return (text.Substring(index, specialIndex - index + 1), BoxedTextColor.XmlDocCommentText);
                    index = specialIndex + 1;
                }
                else
                {
                    if (specialIndex - index > 0)
                    {
                        if (c == '<')
                            yield return (text.Substring(index, specialIndex - index), BoxedTextColor.XmlDocCommentText);
                        else
                            yield return (text.Substring(index, specialIndex - index), (inTag ? BoxedTextColor.XmlDocCommentName : BoxedTextColor.XmlDocCommentText));
                    }
                    index = specialIndex;
                    int endIndex = text.IndexOf('>', index);
                    endIndex = endIndex < 0 ? text.Length : endIndex + 1;
                    while (index < endIndex)
                    {
                        int attrIndex = text.IndexOf('"', index, endIndex - index);
                        if (attrIndex < 0)
                        {
                            yield return (text.Substring(index, endIndex - index), BoxedTextColor.XmlDocCommentName);
                            break;
                        }
                        if (attrIndex - index > 0)
                            yield return (text.Substring(index, attrIndex - index), BoxedTextColor.XmlDocCommentName);
                        int endAttrIndex = text.IndexOf('"', attrIndex + 1, endIndex - attrIndex - 1);
                        if (endAttrIndex < 0)
                        {
                            yield return (text.Substring(attrIndex, endIndex - attrIndex), BoxedTextColor.XmlDocCommentAttributeValue);
                            break;
                        }
                        yield return (text.Substring(attrIndex, endAttrIndex - attrIndex + 1), BoxedTextColor.XmlDocCommentAttributeValue);
                        index = endAttrIndex + 1;
                    }
                    index = endIndex;
                }
                inTag = false;
            }
        }
    }

    public static class DecompilerOutputExtensions
    {
        public static void AddDebugInfo(this IDecompilerOutput output, MethodDebugInfo methodDebugInfo)
        {
            if (methodDebugInfo is null)
                throw new ArgumentNullException(nameof(methodDebugInfo));
            output.AddCustomData(PredefinedCustomDataIds.DebugInfo, methodDebugInfo);
        }
        public static void AddSpanReference(this IDecompilerOutput output, SpanReference spanReference) =>
            output.AddCustomData(PredefinedCustomDataIds.SpanReference, spanReference);
        public static void AddSpanReference(this IDecompilerOutput output, object reference, int start, int end, string? id) =>
            output.AddCustomData(PredefinedCustomDataIds.SpanReference, new SpanReference(reference, TextSpan.FromBounds(start, end), id));
        public static void AddCodeBracesRange(this IDecompilerOutput output, CodeBracesRange range) =>
            output.AddCustomData(PredefinedCustomDataIds.CodeBracesRange, range);
        public static void AddBracePair(this IDecompilerOutput output, TextSpan start, TextSpan end, CodeBracesRangeFlags flags) =>
            output.AddCustomData(PredefinedCustomDataIds.CodeBracesRange, new CodeBracesRange(start, end, flags));
        public static void AddLineSeparator(this IDecompilerOutput output, int position) =>
            output.AddCustomData(PredefinedCustomDataIds.LineSeparator, new LineSeparator(position));
        public static void WriteLine(this IDecompilerOutput output, string text, object color)
        {
            output.Write(text, color);
            output.WriteLine();
        }
        public static void WriteXmlDoc(this IDecompilerOutput output, string xmlDocText)
        {
            foreach (var info in SimpleXmlParser.Parse(xmlDocText))
                output.Write(info.text, info.color);
        }
    }
}


namespace dnSpy.Contracts.Decompiler
{
    public class StringBuilderDecompilerOutput : IDecompilerOutput
    {
        readonly StringBuilder sb;
        readonly Indenter indenter;
        bool addIndent = true;
        public virtual int Length => sb.Length;
        public virtual int NextPosition => sb.Length + (addIndent ? indenter.String.Length : 0);
        bool IDecompilerOutput.UsesCustomData => false;

        public StringBuilderDecompilerOutput()
        {
            sb = new StringBuilder();
            indenter = new Indenter(4, 4, true);
        }
        public StringBuilderDecompilerOutput(Indenter indenter)
        {
            sb = new StringBuilder();
            this.indenter = indenter ?? throw new ArgumentNullException(nameof(indenter));
        }
        public StringBuilderDecompilerOutput(StringBuilder stringBuilder, Indenter? indenter = null)
        {
            if (stringBuilder is null)
                throw new ArgumentNullException(nameof(stringBuilder));
            stringBuilder.Clear();
            sb = stringBuilder;
            this.indenter = indenter ?? new Indenter(4, 4, true);
        }

        void IDecompilerOutput.AddCustomData<TData>(string id, TData data) { }
        public virtual void IncreaseIndent() => indenter.IncreaseIndent();
        public virtual void DecreaseIndent() => indenter.DecreaseIndent();
        public virtual void WriteLine()
        {
            sb.AppendLine();
            addIndent = true;
        }
        void AddIndent()
        {
            if (!addIndent)
                return;
            addIndent = false;
            sb.Append(indenter.String);
        }
        void AddText(string text, object color)
        {
            if (addIndent)
                AddIndent();
            sb.Append(text);
        }
        void AddText(string text, int index, int length, object color)
        {
            if (addIndent)
                AddIndent();
            sb.Append(text, index, length);
        }
        public virtual void Write(string text) => AddText(text, BoxedTextColor.Text);
        public virtual void Write(string text, object color) => AddText(text, color);
        public virtual void Write(string text, int index, int length, object color) => AddText(text, index, length, color);
        public virtual void Write(string text, object? reference, DecompilerReferenceFlags flags, object color)
        {
            if (addIndent)
                AddIndent();
            AddText(text, color);
        }
        public virtual void Write(string text, int index, int length, object? reference, DecompilerReferenceFlags flags, object color)
        {
            if (addIndent)
                AddIndent();
            AddText(text, index, length, color);
        }
        public string GetText() => sb.ToString();
        public override string ToString() => sb.ToString();
    }

    public class TextWriterDecompilerOutput : IDecompilerOutput, IDisposable
    {
        readonly TextWriter writer;
        readonly Indenter indenter;
        bool addIndent = true;
        int position;
        public virtual int Length => position;
        public virtual int NextPosition => position + (addIndent ? indenter.String.Length : 0);
        bool IDecompilerOutput.UsesCustomData => false;

        public TextWriterDecompilerOutput(TextWriter writer, Indenter? indenter = null)
        {
            this.writer = writer ?? throw new ArgumentNullException(nameof(writer));
            this.indenter = indenter ?? new Indenter(4, 4, true);
        }

        void IDecompilerOutput.AddCustomData<TData>(string id, TData data) { }
        public virtual void IncreaseIndent() => indenter.IncreaseIndent();
        public virtual void DecreaseIndent() => indenter.DecreaseIndent();
        public virtual void WriteLine()
        {
            var nlArray = newLineArray;
            writer.Write(nlArray);
            position += nlArray.Length;
            addIndent = true;
        }
        static readonly char[] newLineArray = Environment.NewLine.ToCharArray();
        void AddIndent()
        {
            if (!addIndent)
                return;
            addIndent = false;
            var s = indenter.String;
            writer.Write(s);
            position += s.Length;
        }
        void AddText(string text, object color)
        {
            if (addIndent)
                AddIndent();
            writer.Write(text);
            position += text.Length;
        }
        void AddText(string text, int index, int length, object color)
        {
            if (addIndent)
                AddIndent();
            if (index == 0 && length == text.Length)
                writer.Write(text);
            else
                writer.Write(text.Substring(index, length));
            position += length;
        }
        public virtual void Write(string text) => AddText(text, BoxedTextColor.Text);
        public virtual void Write(string text, object color) => AddText(text, color);
        public virtual void Write(string text, int index, int length, object color) => AddText(text, index, length, color);
        public virtual void Write(string text, object? reference, DecompilerReferenceFlags flags, object color) => AddText(text, color);
        public virtual void Write(string text, int index, int length, object? reference, DecompilerReferenceFlags flags, object color) => AddText(text, index, length, color);
        public override string ToString() => writer.ToString()!;
        public void Dispose() => writer.Dispose();
    }

    public sealed class TextColorWriterToDecompilerOutput : IDecompilerOutput
    {
        readonly ITextColorWriter output;
        readonly Indenter indenter;
        int offset;
        bool addIndent = true;

        public static IDecompilerOutput Create(ITextColorWriter output)
        {
            if (output is null)
                throw new ArgumentNullException(nameof(output));
            return new TextColorWriterToDecompilerOutput(output);
        }

        TextColorWriterToDecompilerOutput(ITextColorWriter output)
        {
            this.output = output;
            indenter = new Indenter(4, 4, true);
            offset = 0;
        }

        int IDecompilerOutput.Length => offset;
        int IDecompilerOutput.NextPosition => offset + (addIndent ? indenter.String.Length : 0);
        bool IDecompilerOutput.UsesCustomData => false;
        void IDecompilerOutput.AddCustomData<TData>(string id, TData data) { }
        void IDecompilerOutput.IncreaseIndent() => indenter.IncreaseIndent();
        void IDecompilerOutput.DecreaseIndent() => indenter.DecreaseIndent();
        void IDecompilerOutput.Write(string text, int index, int length, object color)
        {
            if (index == 0 && text.Length == length)
                ((IDecompilerOutput)this).Write(text, color);
            else
                ((IDecompilerOutput)this).Write(text.Substring(index, length), color);
        }
        void IDecompilerOutput.Write(string text, object color)
        {
            if (addIndent)
            {
                var s = indenter.String;
                if (s.Length != 0)
                    output.Write(BoxedTextColor.Text, s);
                offset += s.Length;
            }
            output.Write(color, text);
            offset += text.Length;
            addIndent = text.LastIndexOfAny(newLineChars) == text.Length - 1;
        }
        static readonly char[] newLineChars = new char[] { '\r', '\n', '\u0085', '\u2028', '\u2029' };
        void IDecompilerOutput.Write(string text, object? reference, DecompilerReferenceFlags flags, object color) =>
            ((IDecompilerOutput)this).Write(text, color);
        void IDecompilerOutput.Write(string text, int index, int length, object? reference, DecompilerReferenceFlags flags, object color) =>
            ((IDecompilerOutput)this).Write(text, index, length, color);
        void IDecompilerOutput.WriteLine() =>
            ((IDecompilerOutput)this).Write(Environment.NewLine, BoxedTextColor.Text);
    }

    internal static class StringBuilderExtensions
    {
        public static bool CheckEquals(this StringBuilder sb, string? s)
        {
            if (s is null || sb.Length != s.Length)
                return false;
            for (int i = 0; i < s.Length; i++)
            {
                if (sb[i] != s[i])
                    return false;
            }
            return true;
        }
    }
}


namespace dnSpy.Contracts.Decompiler
{
    public static class DecompilerOptionConstants
    {
        public static readonly Guid ShowILComments_GUID = new Guid("241A61B8-0F12-438C-A431-029B9FAEB124");
        public static readonly string ShowILComments_NAME = "comments";
        public static readonly Guid ShowXmlDocumentation_GUID = new Guid("6D50BA49-D76C-4EDD-BF5A-F81B894CCD2C");
        public static readonly string ShowXmlDocumentation_NAME = "xml-doc";
        public static readonly Guid ShowTokenAndRvaComments_GUID = new Guid("99475485-C462-4D60-AF90-C14008577A9D");
        public static readonly string ShowTokenAndRvaComments_NAME = "tokens";
        public static readonly Guid ShowILBytes_GUID = new Guid("E03DA52E-927C-4AA0-8FDE-9607125B606C");
        public static readonly string ShowILBytes_NAME = "bytes";
        public static readonly Guid SortMembers_GUID = new Guid("51FEEFED-5353-4637-A75E-7CA87EFA3998");
        public static readonly string SortMembers_NAME = "sort-members";
        public static readonly Guid ShowPdbInfo_GUID = new Guid("2E19D17C-1994-4CA3-914B-1D690E3EA29E");
        public static readonly string ShowPdbInfo_NAME = "pdb-info";
        public static readonly Guid MaxStringLength_GUID = new Guid("405901FA-47E5-497F-A4DF-0FE5C3677287");
        public static readonly string MaxStringLength_NAME = "max-string-length";
        public static readonly Guid MemberOrder_GUID = new Guid("8E6FE77A-2BCB-4F34-A41B-7F097560A211");
        public static readonly string MemberOrder_NAME = "member-order";
        public static readonly Guid AnonymousMethods_GUID = new Guid("74BBA9E7-CD43-4C81-9A7C-9F49D4BDA3D9");
        public static readonly string AnonymousMethods_NAME = "anon-methods";
        public static readonly Guid ExpressionTrees_GUID = new Guid("DDF1B2BA-AD71-4A7A-ADCB-690D5F54FAF8");
        public static readonly string ExpressionTrees_NAME = "expr-trees";
        public static readonly Guid YieldReturn_GUID = new Guid("07FD6290-2B5B-424E-B7E5-B64B32881F81");
        public static readonly string YieldReturn_NAME = "yield";
        public static readonly Guid AsyncAwait_GUID = new Guid("A85EDBC5-88C4-417F-9BE0-3AC3CB8107B7");
        public static readonly string AsyncAwait_NAME = "async";
        public static readonly Guid AutomaticProperties_GUID = new Guid("F6B11911-94BF-486B-AB8E-100B6A1B71FC");
        public static readonly string AutomaticProperties_NAME = "auto-props";
        public static readonly Guid AutomaticEvents_GUID = new Guid("36D8D33E-4E5B-44E4-B638-6A4791F16024");
        public static readonly string AutomaticEvents_NAME = "auto-events";
        public static readonly Guid UsingStatement_GUID = new Guid("24511B87-F19D-4AAC-80FC-A7E67D92A40E");
        public static readonly string UsingStatement_NAME = "using-stmt";
        public static readonly Guid ForEachStatement_GUID = new Guid("60ADA4EC-B7D1-407A-AE07-35D651956014");
        public static readonly string ForEachStatement_NAME = "foreach-stmt";
        public static readonly Guid LockStatement_GUID = new Guid("E1BD857F-B895-43C7-8844-5CF9F874E8C0");
        public static readonly string LockStatement_NAME = "lock-stmt";
        public static readonly Guid SwitchStatementOnString_GUID = new Guid("E0FC32C0-74DA-4D8C-886C-3182D7A77C16");
        public static readonly string SwitchStatementOnString_NAME = "switch-string";
        public static readonly Guid UsingDeclarations_GUID = new Guid("DAC40A5C-C867-4EF2-8DA3-9AFA285A47CE");
        public static readonly string UsingDeclarations_NAME = "using-decl";
        public static readonly Guid QueryExpressions_GUID = new Guid("CFB4D69F-0A98-4763-A863-6227159A0BD6");
        public static readonly string QueryExpressions_NAME = "query-expr";
        public static readonly Guid FullyQualifyAmbiguousTypeNames_GUID = new Guid("C60EA9B7-D469-4FA4-BF85-4DF755B521A3");
        public static readonly string FullyQualifyAmbiguousTypeNames_NAME = "ambig-full-names";
        public static readonly Guid FullyQualifyAllTypes_GUID = new Guid("916F3D3C-00E1-4D1D-ABFD-EA7092DF5028");
        public static readonly string FullyQualifyAllTypes_NAME = "full-names";
        public static readonly Guid UseDebugSymbols_GUID = new Guid("D8E085BF-9A1B-463C-96C6-894979DD131D");
        public static readonly string UseDebugSymbols_NAME = "use-debug-syms";
        public static readonly Guid ObjectOrCollectionInitializers_GUID = new Guid("1CD4E962-2DF0-4681-A631-E0A2F6DD641E");
        public static readonly string ObjectOrCollectionInitializers_NAME = "obj-inits";
        public static readonly Guid RemoveEmptyDefaultConstructors_GUID = new Guid("79DEF757-13D3-413A-9524-4104F2F179BE");
        public static readonly string RemoveEmptyDefaultConstructors_NAME = "remove-emtpy-ctors";
        public static readonly Guid IntroduceIncrementAndDecrement_GUID = new Guid("A7A2255B-3089-448E-BF3E-CB2AB2050D8F");
        public static readonly string IntroduceIncrementAndDecrement_NAME = "inc-dec";
        public static readonly Guid MakeAssignmentExpressions_GUID = new Guid("6FFF99B5-D59A-4EB0-87A9-D297176D51B9");
        public static readonly string MakeAssignmentExpressions_NAME = "make-assign-expr";
        public static readonly Guid AlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject_GUID = new Guid("5303AAB5-CAFF-469A-B19C-CE4FBAC88CC3");
        public static readonly string AlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject_NAME = "always-create-ex-var";
        public static readonly Guid ForceShowAllMembers_GUID = new Guid("237BFCDA-07A5-493C-9ACF-8698EBF395FA");
        public static readonly string ForceShowAllMembers_NAME = "show-all";
        public static readonly Guid SortSystemUsingStatementsFirst_GUID = new Guid("48BF91F6-A186-45B9-8A79-EEFEA5E5BAB1");
        public static readonly string SortSystemUsingStatementsFirst_NAME = "system-first";
        public static readonly Guid MaxArrayElements_GUID = new Guid("E0DEC360-EE40-4F61-9106-D9F142F4CC9A");
        public static readonly string MaxArrayElements_NAME = "max-array-elems";
        public static readonly Guid SortCustomAttributes_GUID = new Guid("8E3E8009-AC00-436E-B476-08B2E697AD32");
        public static readonly string SortCustomAttributes_NAME = "sort-custom-attrs";
        public static readonly Guid UseSourceCodeOrder_GUID = new Guid("11B1D294-1D85-4A5B-B9E9-B2A8AB889F51");
        public static readonly string UseSourceCodeOrder_NAME = "src-order";
        public static readonly Guid AllowFieldInitializers_GUID = new Guid("148CE5B9-95EC-441A-BDC8-1EAFFC02B097");
        public static readonly string AllowFieldInitializers_NAME = "field-initializers";
        public static readonly Guid OneCustomAttributePerLine_GUID = new Guid("DFFAF5AE-2A25-4A3A-A82E-779B58DA734A");
        public static readonly string OneCustomAttributePerLine_NAME = "one-ca-per-line";
        public static readonly Guid TypeAddInternalModifier_GUID = new Guid("354FAA68-7CDC-478E-9414-5C066C45C3F3");
        public static readonly string TypeAddInternalModifier_NAME = "internal-modifier-type";
        public static readonly Guid MemberAddPrivateModifier_GUID = new Guid("2E764781-2075-47DC-BEE5-7F5F560BA726");
        public static readonly string MemberAddPrivateModifier_NAME = "private-modifier-member";
        public static readonly Guid RemoveNewDelegateClass_GUID = new Guid("BEC534D0-A231-4F65-BE2E-5CCC4A7CE1B2");
        public static readonly string RemoveNewDelegateClass_NAME = "remove-new-delegate-class";
        public static readonly Guid HexadecimalNumbers_GUID = new Guid("CFBE77DA-3139-4E8C-91DF-3D546480F535");
        public static readonly string HexadecimalNumbers_NAME = "hex";
        public static readonly Guid EmitCalliAsInvocationExpression_GUID = new Guid("BB0F4E9E-51F5-4C0B-B769-FB3B01EE4D20");
        public static readonly string EmitCalliAsInvocationExpression_NAME = "emit-calli-as-invoke";
        public static readonly Guid InsertParenthesesForReadability_GUID = new Guid("F3F0DC5E-CC1E-4515-80D1-165383B33300");
        public static readonly string InsertParenthesesForReadability_NAME = "insert-parentheses-for-readability";
    }

    public abstract class MemberRefComparer<T> : IComparer<T> where T : class, IMemberRef
    {
        public int Compare(T? x, T? y)
        {
            if ((object?)x == y)
                return 0;
            if (x is null)
                return -1;
            if (y is null)
                return 1;
            int c = StringComparer.OrdinalIgnoreCase.Compare(x.Name, y.Name);
            if (c != 0) return c;
            c = x.MDToken.Raw.CompareTo(y.MDToken.Raw);
            if (c != 0) return c;
            return x.GetHashCode().CompareTo(y.GetHashCode());
        }
    }

    public sealed class TypeDefComparer : MemberRefComparer<TypeDef>
    {
        public static readonly TypeDefComparer Instance = new TypeDefComparer();
    }
    public sealed class MemberRefComparer : MemberRefComparer<MemberRef>
    {
        public static readonly MemberRefComparer Instance = new MemberRefComparer();
    }
    public sealed class FieldDefComparer : MemberRefComparer<FieldDef>
    {
        public static readonly FieldDefComparer Instance = new FieldDefComparer();
    }
    public sealed class EventDefComparer : MemberRefComparer<EventDef>
    {
        public static readonly EventDefComparer Instance = new EventDefComparer();
    }
    public sealed class PropertyDefComparer : MemberRefComparer<PropertyDef>
    {
        public static readonly PropertyDefComparer Instance = new PropertyDefComparer();
    }

    public sealed class MethodDefComparer : IComparer<MethodDef>
    {
        public static readonly MethodDefComparer Instance = new MethodDefComparer();
        public int Compare(MethodDef? x, MethodDef? y) => MethodRefComparer.Instance.Compare(x, y);
    }

    public sealed class MethodRefComparer : IComparer<IMethod>
    {
        public static readonly MethodRefComparer Instance = new MethodRefComparer();
        public int Compare(IMethod? x, IMethod? y)
        {
            if ((object?)x == y)
                return 0;
            if (x is null)
                return -1;
            if (y is null)
                return 1;
            int c = StringComparer.OrdinalIgnoreCase.Compare(x.Name, y.Name);
            if (c != 0)
                return c;
            return CompareNoName(x, y);
        }
        internal static int CompareNoName(IMethod x, IMethod y)
        {
            int c = (x.MethodSig?.GetParamCount() ?? 0).CompareTo(y.MethodSig?.GetParamCount() ?? 0);
            if (c != 0) return c;
            c = (x.MethodSig?.GetGenParamCount() ?? 0).CompareTo(y.MethodSig?.GetGenParamCount() ?? 0);
            if (c != 0) return c;
            c = x.MDToken.Raw.CompareTo(y.MDToken.Raw);
            if (c != 0) return c;
            return x.GetHashCode().CompareTo(y.GetHashCode());
        }
    }

    public sealed class PropertyRefComparer : IComparer<IMethod>
    {
        public static readonly PropertyRefComparer Instance = new PropertyRefComparer();
        static int GetAccessor(string name, out string propName)
        {
            if (name.StartsWith("get_", StringComparison.Ordinal))
            {
                propName = name.Substring(4);
                return 0;
            }
            if (name.StartsWith("set_", StringComparison.Ordinal))
            {
                propName = name.Substring(4);
                return 1;
            }
            propName = name;
            return int.MaxValue;
        }
        public int Compare(IMethod? x, IMethod? y)
        {
            if ((object?)x == y)
                return 0;
            if (x is null)
                return -1;
            if (y is null)
                return 1;
            string xn = x.Name;
            string yn = y.Name;
            int xacc = GetAccessor(xn, out var xPropName);
            int yacc = GetAccessor(yn, out var yPropName);
            int c = StringComparer.OrdinalIgnoreCase.Compare(xPropName, yPropName);
            if (c != 0) return c;
            c = xacc - yacc;
            if (c != 0) return c;
            return MethodRefComparer.CompareNoName(x, y);
        }
    }

    public sealed class EventRefComparer : IComparer<IMethod>
    {
        public static readonly EventRefComparer Instance = new EventRefComparer();
        static int GetAccessor(string name, out string propName)
        {
            if (name.StartsWith("add_", StringComparison.Ordinal))
            {
                propName = name.Substring(4);
                return 0;
            }
            if (name.StartsWith("remove_", StringComparison.Ordinal))
            {
                propName = name.Substring(7);
                return 1;
            }
            if (name.StartsWith("raise_", StringComparison.Ordinal))
            {
                propName = name.Substring(6);
                return 2;
            }
            propName = name;
            return int.MaxValue;
        }
        public int Compare(IMethod? x, IMethod? y)
        {
            if ((object?)x == y)
                return 0;
            if (x is null)
                return -1;
            if (y is null)
                return 1;
            string xn = x.Name;
            string yn = y.Name;
            int xacc = GetAccessor(xn, out var xPropName);
            int yacc = GetAccessor(yn, out var yPropName);
            int c = StringComparer.OrdinalIgnoreCase.Compare(xPropName, yPropName);
            if (c != 0) return c;
            c = xacc - yacc;
            if (c != 0) return c;
            return MethodRefComparer.CompareNoName(x, y);
        }
    }

    struct RecursionCounter
    {
        const int MAX_RECURSION_COUNT = 100;
        int counter;
        public bool Increment()
        {
            if (counter >= MAX_RECURSION_COUNT)
                return false;
            counter++;
            return true;
        }
        public void Decrement()
        {
            Debug.Assert(counter > 0);
            counter--;
        }
    }

    public static class GenericArgumentResolver
    {
        public static TypeSig? Resolve(TypeSig? typeSig, IList<TypeSig>? typeGenArgs, IList<TypeSig>? methodGenArgs)
        {
            if (typeSig is null)
                return typeSig;
            if ((typeGenArgs is null || typeGenArgs.Count == 0) && (methodGenArgs is null || methodGenArgs.Count == 0))
                return typeSig;
            var resolver = new GenericArgumentResolverImpl(typeGenArgs, methodGenArgs);
            return resolver.ResolveGenericArgs(typeSig);
        }

        public static MethodBaseSig? Resolve(MethodBaseSig? methodSig, IList<TypeSig>? typeGenArgs, IList<TypeSig>? methodGenArgs)
        {
            if (methodSig is null)
                return null;
            if ((typeGenArgs is null || typeGenArgs.Count == 0) && (methodGenArgs is null || methodGenArgs.Count == 0))
                return methodSig;
            var resolver = new GenericArgumentResolverImpl(typeGenArgs, methodGenArgs);
            return resolver.ResolveGenericArgs(methodSig);
        }

        sealed class GenericArgumentResolverImpl
        {
            readonly IList<TypeSig>? typeGenArgs;
            readonly IList<TypeSig>? methodGenArgs;
            RecursionCounter recursionCounter;

            public GenericArgumentResolverImpl(IList<TypeSig>? typeGenArgs, IList<TypeSig>? methodGenArgs)
            {
                this.typeGenArgs = typeGenArgs;
                this.methodGenArgs = methodGenArgs;
            }

            bool ReplaceGenericArg(ref TypeSig? typeSig)
            {
                if (typeSig is GenericMVar genericMVar)
                {
                    var newSig = Read(methodGenArgs, genericMVar.Number);
                    if (newSig is not null)
                    {
                        typeSig = newSig;
                        return true;
                    }
                    return false;
                }
                if (typeSig is GenericVar genericVar)
                {
                    var newSig = Read(typeGenArgs, genericVar.Number);
                    if (newSig is not null)
                    {
                        typeSig = newSig;
                        return true;
                    }
                    return false;
                }
                return false;
            }

            static TypeSig? Read(IList<TypeSig>? sigs, uint index)
            {
                if (sigs is not null && index < (uint)sigs.Count)
                    return sigs[(int)index];
                return null;
            }

            public MethodBaseSig? ResolveGenericArgs(MethodBaseSig? sig)
            {
                if (sig is null)
                    return null;
                if (!recursionCounter.Increment())
                    return null;
                MethodBaseSig? result;
                if (sig is MethodSig msig)
                    result = ResolveGenericArgs(msig);
                else if (sig is PropertySig psig)
                    result = ResolveGenericArgs(psig);
                else
                    result = null;
                recursionCounter.Decrement();
                return result;
            }

            MethodBaseSig? ResolveGenericArgsFromSig(CallingConventionSig? sig) => sig switch
            {
                MethodSig msig => ResolveGenericArgs(msig),
                PropertySig psig => ResolveGenericArgs(psig),
                _ => null,
            };

            public TypeSig? ResolveGenericArgs(TypeSig? typeSig)
            {
                if (typeSig is null)
                    return null;
                if (!recursionCounter.Increment())
                    return null;
                if (ReplaceGenericArg(ref typeSig))
                {
                    recursionCounter.Decrement();
                    return typeSig;
                }
                if (typeSig is null)
                {
                    recursionCounter.Decrement();
                    return null;
                }
                TypeSig result;
                switch (typeSig.ElementType)
                {
                    case ElementType.Ptr:
                        result = new PtrSig(ResolveGenericArgs(typeSig.Next));
                        break;
                    case ElementType.ByRef:
                        result = new ByRefSig(ResolveGenericArgs(typeSig.Next));
                        break;
                    case ElementType.Var:
                        result = new GenericVar(((GenericVar)typeSig).Number, ((GenericVar)typeSig).OwnerType);
                        break;
                    case ElementType.ValueArray:
                        result = new ValueArraySig(ResolveGenericArgs(typeSig.Next), ((ValueArraySig)typeSig).Size);
                        break;
                    case ElementType.SZArray:
                        result = new SZArraySig(ResolveGenericArgs(typeSig.Next));
                        break;
                    case ElementType.MVar:
                        result = new GenericMVar(((GenericMVar)typeSig).Number, ((GenericMVar)typeSig).OwnerMethod);
                        break;
                    case ElementType.CModReqd:
                        result = new CModReqdSig(((ModifierSig)typeSig).Modifier, ResolveGenericArgs(typeSig.Next));
                        break;
                    case ElementType.CModOpt:
                        result = new CModOptSig(((ModifierSig)typeSig).Modifier, ResolveGenericArgs(typeSig.Next));
                        break;
                    case ElementType.Module:
                        result = new ModuleSig(((ModuleSig)typeSig).Index, ResolveGenericArgs(typeSig.Next));
                        break;
                    case ElementType.Pinned:
                        result = new PinnedSig(ResolveGenericArgs(typeSig.Next));
                        break;
                    case ElementType.FnPtr:
                        result = new FnPtrSig(ResolveGenericArgsFromSig(((FnPtrSig)typeSig).Signature));
                        break;
                    case ElementType.Array:
                        var arraySig = (ArraySig)typeSig;
                        result = new ArraySig(ResolveGenericArgs(typeSig.Next), arraySig.Rank, arraySig.Sizes, arraySig.LowerBounds);
                        break;
                    case ElementType.GenericInst:
                        var gis = (GenericInstSig)typeSig;
                        var genArgs = new List<TypeSig>();
                        for (int i = 0; i < gis.GenericArguments.Count; i++)
                            genArgs.Add(ResolveGenericArgs(gis.GenericArguments[i])!);
                        result = new GenericInstSig(ResolveGenericArgs(gis.GenericType) as ClassOrValueTypeSig, genArgs);
                        break;
                    default:
                        result = typeSig;
                        break;
                }
                recursionCounter.Decrement();
                return result;
            }

            MethodSig ResolveGenericArgs(MethodSig sig)
            {
                var msig = ResolveGenericArgs2(new MethodSig(sig.CallingConvention), sig);
                msig.OriginalToken = sig.OriginalToken;
                return msig;
            }
            PropertySig ResolveGenericArgs(PropertySig sig) => ResolveGenericArgs2(new PropertySig(), sig);
            T ResolveGenericArgs2<T>(T outSig, T inSig) where T : MethodBaseSig
            {
                outSig.RetType = ResolveGenericArgs(inSig.RetType);
                outSig.GenParamCount = inSig.GenParamCount;
                UpdateSigList(outSig.Params, inSig.Params);
                if (inSig.ParamsAfterSentinel is not null)
                {
                    outSig.ParamsAfterSentinel = new List<TypeSig>();
                    UpdateSigList(outSig.ParamsAfterSentinel, inSig.ParamsAfterSentinel);
                }
                return outSig;
            }
            void UpdateSigList(IList<TypeSig> inList, IList<TypeSig> outList)
            {
                for (int i = 0; i < outList.Count; i++)
                    inList.Add(ResolveGenericArgs(outList[i])!);
            }
        }
    }
}


namespace dnSpy.Contracts.Decompiler
{
    public static class Extensions
    {
        public static ITypeDefOrRef? GetScopeType(this ITypeDefOrRef? type)
        {
            if (type is TypeSpec ts)
            {
                var sig = ts.TypeSig.RemovePinnedAndModifiers();
                if (sig is GenericInstSig gis)
                    return gis.GenericType?.TypeDefOrRef;
                if (sig is TypeDefOrRefSig tdrs)
                    return tdrs.TypeDefOrRef;
            }
            return type;
        }

        public static ITypeDefOrRef? GetScopeTypeDefOrRef(this IType? type)
        {
            var t = type.GetScopeType();
            if (t is ITypeDefOrRef tdr)
                return tdr;
            if (t is TypeSig sig)
                return sig.ToTypeDefOrRef();
            return null;
        }

        public static IType? GetScopeType(this IType? type)
        {
            if (type is TypeDef td)
                return td;
            if (type is TypeRef tr)
                return tr;
            if (!(type is TypeSig sig))
            {
                if (!(type is TypeSpec ts))
                    return type;
                sig = ts.TypeSig;
            }
            sig = sig.RemovePinnedAndModifiers();
            if (sig is GenericInstSig gis)
                return gis.GenericType?.TypeDefOrRef;
            if (sig is TypeDefOrRefSig tdrs)
                return tdrs.TypeDefOrRef;
            return type;
        }

        public static bool IsDefined(this IHasCustomAttribute? provider, UTF8String? @namespace, UTF8String? name)
        {
            if (provider is null || provider.CustomAttributes.Count == 0)
                return false;
            foreach (var ca in provider.CustomAttributes)
            {
                if (ca.AttributeType is TypeRef tr)
                {
                    if (tr.Namespace == @namespace && tr.Name == name)
                        return true;
                    continue;
                }
                if (ca.AttributeType is TypeDef td)
                {
                    if (td.Namespace == @namespace && td.Name == name)
                        return true;
                    continue;
                }
                if (ca.AttributeType is TypeSpec ts && ts.ScopeType is { } scopeType)
                {
                    if (scopeType.Namespace == @namespace && scopeType.Name == name)
                        return true;
                    continue;
                }
            }
            return false;
        }

        public static bool GetRVA(this IMemberDef? member, out uint rva, out long fileOffset)
        {
            rva = 0;
            fileOffset = 0;
            if (member is MethodDef method)
                rva = (uint)method.RVA;
            else if (member is FieldDef field)
                rva = (uint)field.RVA;
            if (rva == 0)
                return false;
            var fo = member!.Module.ToFileOffset(rva);
            if (fo is null)
                return false;
            fileOffset = fo.Value;
            return true;
        }

        public static uint? ToFileOffset(this ModuleDef? module, uint rva)
        {
            if (module is ModuleDefMD m)
            {
                try
                {
                    return (uint)m.Metadata.PEImage.ToFileOffset((RVA)rva);
                }
                catch (Exception)
                {
                }
            }
            return null;
        }

        public static int GetCodeSize(this CilBody? body)
        {
            if (body is null || body.Instructions.Count == 0)
                return 0;
            var instr = body.Instructions[body.Instructions.Count - 1];
            return (int)instr.Offset + instr.GetSize();
        }

        public static IList<Parameter> GetParameters(this IMethod? method)
        {
            if (method is null || method.MethodSig is null)
                return new List<Parameter>();
            if (method is MethodDef md)
                return md.Parameters;
            var list = new List<Parameter>();
            int paramIndex = 0, methodSigIndex = 0;
            if (method.MethodSig.HasThis)
                list.Add(new Parameter(paramIndex++, Parameter.HIDDEN_THIS_METHOD_SIG_INDEX, method.DeclaringType.ToTypeSig()));
            foreach (var type in method.MethodSig.GetParams())
                list.Add(new Parameter(paramIndex++, methodSigIndex++, type));
            return list;
        }

        static IEnumerable<MethodDef> GetAllMethods(this PropertyDef p)
        {
            foreach (var m in p.GetMethods) yield return m;
            foreach (var m in p.SetMethods) yield return m;
            foreach (var m in p.OtherMethods) yield return m;
        }

        static IEnumerable<MethodDef> GetAllMethods(this EventDef e)
        {
            if (e.AddMethod is not null)
                yield return e.AddMethod;
            if (e.InvokeMethod is not null)
                yield return e.InvokeMethod;
            if (e.RemoveMethod is not null)
                yield return e.RemoveMethod;
            foreach (var m in e.OtherMethods)
                yield return m;
        }

        public static HashSet<MethodDef> GetPropertyAndEventMethods(this TypeDef type)
        {
            var hash = new HashSet<MethodDef>();
            foreach (var p in type.Properties)
            {
                foreach (var m in p.GetAllMethods())
                    hash.Add(m);
            }
            foreach (var e in type.Events)
            {
                foreach (var m in e.GetAllMethods())
                    hash.Add(m);
            }
            return hash;
        }

        public static bool IsIndexer(this PropertyDef? property)
        {
            if (property is null || property.PropertySig.GetParamCount() == 0)
                return false;
            var accessor = property.GetMethod ?? property.SetMethod;
            var basePropDef = property;
            if (accessor is not null && accessor.HasOverrides)
            {
                var baseAccessor = accessor.Overrides.First().MethodDeclaration.ResolveMethodDef();
                if (baseAccessor is not null)
                {
                    foreach (var baseProp in baseAccessor.DeclaringType.Properties)
                    {
                        if (baseProp.GetMethod == baseAccessor || baseProp.SetMethod == baseAccessor)
                        {
                            basePropDef = baseProp;
                            break;
                        }
                    }
                }
                else
                    return false;
            }
            var defaultMemberName = GetDefaultMemberName(basePropDef.DeclaringType);
            if (defaultMemberName == basePropDef.Name)
                return true;
            return false;
        }

        static string? GetDefaultMemberName(TypeDef? type)
        {
            if (type is null)
                return null;
            foreach (var ca in type.CustomAttributes.FindAll("System.Reflection.DefaultMemberAttribute"))
            {
                if (ca.Constructor is not null && ca.Constructor.FullName == @"System.Void System.Reflection.DefaultMemberAttribute::.ctor(System.String)" &&
                    ca.ConstructorArguments.Count == 1)
                {
                    var value = ca.ConstructorArguments[0].Value;
                    var memberName = (value as UTF8String)?.String ?? value as string;
                    if (memberName is not null)
                        return memberName;
                }
            }
            return null;
        }

        public static TypeDef? Resolve(this IType? type) => type?.GetScopeTypeDefOrRef()?.ResolveTypeDef();
        public static bool CanSortFields(this TypeDef type) => type.IsAutoLayout;
        public static bool CanSortMethods(this TypeDef type) => !(type.IsInterface && type.IsImport);
    }

    public static class TypesHierarchyHelpers
    {
        static readonly UTF8String systemRuntimeCompilerServicesString = new UTF8String("System.Runtime.CompilerServices");
        static readonly UTF8String internalsVisibleToAttributeString = new UTF8String("InternalsVisibleToAttribute");
        static readonly UTF8String ignoresAccessChecksToAttributeString = new UTF8String("IgnoresAccessChecksToAttribute");

        public static bool IsBaseType(TypeDef? baseType, TypeDef? derivedType, bool resolveTypeArguments)
        {
            if (baseType is null || derivedType is null)
                return false;
            if (resolveTypeArguments)
                return BaseTypes(derivedType).Any(t => new SigComparer().Equals(t.Resolve(), baseType));
            else
            {
                var comparableBaseType = baseType.ResolveTypeDef();
                if (comparableBaseType is null)
                    return false;
                while (derivedType.BaseType is not null)
                {
                    var resolvedBaseType = derivedType.BaseType.Resolve();
                    if (resolvedBaseType is null)
                        return false;
                    if (new SigComparer().Equals(comparableBaseType, resolvedBaseType))
                        return true;
                    derivedType = resolvedBaseType;
                }
                return false;
            }
        }

        public static bool IsBaseMethod(MethodDef? parentMethod, MethodDef? childMethod)
        {
            if (parentMethod is null || childMethod is null)
                return false;
            if (parentMethod.Name != childMethod.Name)
                return false;
            var parentParams = parentMethod.MethodSig?.GetParamCount() ?? 0;
            var childParams = childMethod.MethodSig?.GetParamCount() ?? 0;
            if (parentParams > 0 || childParams > 0)
                if (parentParams == 0 || childParams == 0 || parentParams != childParams)
                    return false;
            return FindBaseMethods(childMethod).Any(m => CheckEquals(m, parentMethod));
        }

        static bool CheckEquals(IMemberRef? mr1, IMemberRef? mr2) =>
            new SigComparer(SigComparerOptions.CompareDeclaringTypes | SigComparerOptions.PrivateScopeIsComparable).Equals(mr1, mr2);

        public static bool IsBaseProperty(PropertyDef? parentProperty, PropertyDef? childProperty)
        {
            if (parentProperty is null || childProperty is null)
                return false;
            if (parentProperty.Name != childProperty.Name)
                return false;
            var parentParams = parentProperty.PropertySig?.GetParamCount() ?? 0;
            var childParams = childProperty.PropertySig?.GetParamCount() ?? 0;
            if (parentParams > 0 || childParams > 0)
                if (parentParams == 0 || childParams == 0 || parentParams != childParams)
                    return false;
            return FindBaseProperties(childProperty).Any(m => CheckEquals(m, parentProperty));
        }

        public static bool IsBaseEvent(EventDef? parentEvent, EventDef childEvent)
        {
            if (parentEvent is null || childEvent is null || parentEvent.Name != childEvent.Name)
                return false;
            return FindBaseEvents(childEvent).Any(m => CheckEquals(m, parentEvent));
        }

        public static IEnumerable<MethodDef> FindBaseMethods(MethodDef? method, bool compareReturnType = true) =>
            FindBaseMethods(method, method?.DeclaringType, compareReturnType);

        public static IEnumerable<MethodDef> FindBaseMethods(MethodDef? method, TypeDef? declType, bool compareReturnType = true)
        {
            if (method is null || declType is null)
                yield break;
            foreach (var baseType in BaseTypes(declType))
            {
                var baseTypeDef = baseType.Resolve();
                if (baseTypeDef is null)
                    continue;
                foreach (var baseMethod in baseTypeDef.Methods)
                {
                    if (MatchMethod(baseMethod, Resolve(baseMethod.MethodSig, baseType), method, compareReturnType) && IsVisibleFromDerived(baseMethod, declType))
                    {
                        yield return baseMethod;
                        if (baseMethod.IsNewSlot == baseMethod.IsVirtual)
                            yield break;
                    }
                }
            }
        }

        static bool MatchMethod(MethodDef? mCandidate, MethodBaseSig? mCandidateSig, MethodDef? mMethod, bool compareReturnType = true) =>
            MatchMethod(mCandidate, mCandidateSig, mMethod, mMethod?.MethodSig, compareReturnType);

        static bool MatchMethod(MethodDef? mCandidate, MethodBaseSig? mCandidateSig, MethodDef? mMethod, MethodBaseSig? mMethodSig, bool compareReturnType = true)
        {
            if (mCandidate is null || mCandidateSig is null || mMethod is null)
                return false;
            if (mCandidate.Name != mMethod.Name)
                return false;
            var options = compareReturnType ? 0 : SigComparerOptions.DontCompareReturnType;
            return new SigComparer(options).Equals(mCandidateSig, mMethodSig);
        }

        public static bool MatchInterfaceMethod(MethodDef? candidate, MethodDef? method, ITypeDefOrRef interfaceContextType)
        {
            var genericInstSig = interfaceContextType.TryGetGenericInstSig();
            if (genericInstSig is not null)
                return MatchMethod(candidate, candidate?.MethodSig, method, GenericArgumentResolver.Resolve(method?.MethodSig, genericInstSig.GenericArguments, null));
            return MatchMethod(candidate, candidate?.MethodSig, method);
        }

        public static IEnumerable<PropertyDef> FindBaseProperties(PropertyDef? property) =>
            FindBaseProperties(property, property?.DeclaringType);

        public static IEnumerable<PropertyDef> FindBaseProperties(PropertyDef? property, TypeDef? declType)
        {
            if (property is null || declType is null)
                yield break;
            bool isIndexer = property.IsIndexer();
            foreach (var baseType in BaseTypes(declType))
            {
                var baseTypeDef = baseType.Resolve();
                if (baseTypeDef is null)
                    continue;
                foreach (var baseProperty in baseTypeDef.Properties)
                {
                    if (MatchProperty(baseProperty, Resolve(baseProperty.PropertySig, baseType), property)
                        && IsVisibleFromDerived(baseProperty, declType))
                    {
                        if (isIndexer != baseProperty.IsIndexer())
                            continue;
                        yield return baseProperty;
                        var anyPropertyAccessor = baseProperty.GetMethod ?? baseProperty.SetMethod;
                        if (anyPropertyAccessor is not null && anyPropertyAccessor.IsNewSlot == anyPropertyAccessor.IsVirtual)
                            yield break;
                    }
                }
            }
        }

        static bool MatchProperty(PropertyDef? mCandidate, MethodBaseSig? mCandidateSig, PropertyDef? mProperty)
        {
            if (mCandidate is null || mCandidateSig is null || mProperty is null)
                return false;
            if (mCandidate.Name != mProperty.Name)
                return false;
            return new SigComparer().Equals(mCandidateSig, mProperty.PropertySig);
        }

        public static IEnumerable<EventDef> FindBaseEvents(EventDef? eventDef) =>
            FindBaseEvents(eventDef, eventDef?.DeclaringType);

        public static IEnumerable<EventDef> FindBaseEvents(EventDef? eventDef, TypeDef? declType)
        {
            if (eventDef is null || declType is null)
                yield break;
            var eventType = eventDef.EventType.ToTypeSig();
            foreach (var baseType in BaseTypes(declType))
            {
                var baseTypeDef = baseType.Resolve();
                if (baseTypeDef is null)
                    continue;
                foreach (var baseEvent in baseTypeDef.Events)
                {
                    if (MatchEvent(baseEvent, Resolve(baseEvent.EventType.ToTypeSig(), baseType), eventDef, eventType) &&
                        IsVisibleFromDerived(baseEvent, declType))
                    {
                        yield return baseEvent;
                        var anyEventAccessor = baseEvent.AddMethod ?? baseEvent.RemoveMethod ?? baseEvent.InvokeMethod;
                        if (anyEventAccessor is not null && anyEventAccessor.IsNewSlot == anyEventAccessor.IsVirtual)
                            yield break;
                    }
                }
            }
        }

        static bool MatchEvent(EventDef? mCandidate, TypeSig? mCandidateType, EventDef? mEvent, TypeSig? mEventType)
        {
            if (mCandidate is null || mCandidateType is null || mEvent is null || mEventType is null)
                return false;
            if (mCandidate.Name != mEvent.Name)
                return false;
            return new SigComparer().Equals(mCandidateType, mEventType);
        }

        public static bool IsVisibleFromDerived(IMemberDef? baseMember, TypeDef? derivedType)
        {
            if (baseMember is null || derivedType is null)
                return false;
            MethodAttributes attrs = GetAccessAttributes(baseMember) & MethodAttributes.MemberAccessMask;
            if (attrs == MethodAttributes.Private)
                return false;
            if (baseMember.DeclaringType.Module == derivedType.Module)
                return true;
            if (attrs == MethodAttributes.Assembly || attrs == MethodAttributes.FamANDAssem)
            {
                var derivedTypeAsm = derivedType.Module.Assembly;
                var asm = baseMember.DeclaringType.Module.Assembly;
                if (derivedTypeAsm is not null && asm is not null)
                {
                    foreach (var attribute in asm.CustomAttributes)
                    {
                        if (!Compare(attribute.AttributeType, systemRuntimeCompilerServicesString, internalsVisibleToAttributeString))
                            continue;
                        if (attribute.ConstructorArguments.Count == 0)
                            continue;
                        var assemblyNameValue = attribute.ConstructorArguments[0];
                        string? assemblyName = assemblyNameValue.Value as UTF8String;
                        if (assemblyName is null)
                            continue;
                        try
                        {
                            assemblyName = new AssemblyNameInfo(assemblyName).Name;
                            if (StringComparer.OrdinalIgnoreCase.Equals(assemblyName, derivedTypeAsm.Name))
                                return true;
                        }
                        catch (Exception) { }
                    }
                    foreach (var attribute in derivedTypeAsm.CustomAttributes)
                    {
                        if (!Compare(attribute.AttributeType, systemRuntimeCompilerServicesString, ignoresAccessChecksToAttributeString))
                            continue;
                        if (attribute.ConstructorArguments.Count == 0)
                            continue;
                        var assemblyNameValue = attribute.ConstructorArguments[0];
                        string? assemblyName = assemblyNameValue.Value as UTF8String;
                        if (assemblyName is null)
                            continue;
                        try
                        {
                            assemblyName = new AssemblyNameInfo(assemblyName).Name;
                            if (StringComparer.OrdinalIgnoreCase.Equals(assemblyName, asm.Name))
                                return true;
                        }
                        catch (Exception) { }
                    }
                }
                return false;
            }
            return true;
        }

        static bool Compare(ITypeDefOrRef? type, UTF8String expNs, UTF8String expName)
        {
            if (type is null)
                return false;
            if (type is TypeRef tr)
                return tr.Namespace == expNs && tr.Name == expName;
            if (type is TypeDef td)
                return td.Namespace == expNs && td.Name == expName;
            return false;
        }

        static MethodAttributes GetAccessAttributes(IMemberDef member)
        {
            if (member is FieldDef fld)
                return (MethodAttributes)fld.Attributes;
            if (member is MethodDef method)
                return method.Attributes;
            if (member is PropertyDef prop)
            {
                var accMeth = prop.GetMethod ?? prop.SetMethod;
                return accMeth is null ? 0 : accMeth.Attributes;
            }
            if (member is EventDef evnt)
            {
                var m = evnt.AddMethod ?? evnt.RemoveMethod ?? evnt.InvokeMethod;
                return m is null ? 0 : m.Attributes;
            }
            if (member is TypeDef nestedType)
            {
                if (nestedType.IsNestedPrivate)
                    return MethodAttributes.Private;
                if (nestedType.IsNestedAssembly || nestedType.IsNestedFamilyAndAssembly)
                    return MethodAttributes.Assembly;
                return MethodAttributes.Public;
            }
            return 0;
        }

        static IEnumerable<TypeSig> BaseTypes(TypeDef? typeDef)
        {
            if (typeDef is null)
                yield break;
            if (typeDef.BaseType is null)
                yield break;
            TypeSig? baseType = typeDef.ToTypeSig();
            do
            {
                var genericArgs = baseType is GenericInstSig gis0 ? gis0.GenericArguments : null;
                baseType = GenericArgumentResolver.Resolve(typeDef.BaseType.ToTypeSig(), genericArgs, null);
                if (baseType is null)
                    yield break;
                yield return baseType;
                typeDef = typeDef.BaseType.ResolveTypeDef();
                if (typeDef is null)
                    break;
            } while (typeDef.BaseType is not null);
        }

        public static IEnumerable<TypeSig> GetTypeAndBaseTypes(TypeDef? type)
        {
            if (type is null)
                yield break;
            yield return type.ToTypeSig();
            foreach (var baseType in BaseTypes(type))
                yield return baseType;
        }

        static TypeSig? Resolve(TypeSig? type, TypeSig? typeContext)
        {
            var genericArgs = typeContext is GenericInstSig gis ? gis.GenericArguments : null;
            return GenericArgumentResolver.Resolve(type, genericArgs, null);
        }

        static MethodBaseSig? Resolve(MethodBaseSig? method, TypeSig? typeContext)
        {
            var genericArgs = typeContext is GenericInstSig gis ? gis.GenericArguments : null;
            return GenericArgumentResolver.Resolve(method, genericArgs, null);
        }
    }

    public static class CustomAttributesUtils {
        static bool IsType(TypeDef type, (UTF8String @namespace, UTF8String name)[] typeNames) {
            if (type.DeclaringType is not null)
                return false;
            var name = type.Name;
            var @namespace = type.Namespace;
            foreach (var info in typeNames) {
                if (name == info.name && @namespace == info.@namespace)
                    return true;
            }
            return false;
        }

        public static bool IsPseudoCustomAttributeType(TypeDef type) {
            if (!(type.BaseType is ITypeDefOrRef baseType))
                return false;
            bool canCheck = false;
            if (baseType.Name == attributeName && baseType.Namespace == systemName)
                canCheck = true;
            else if (IsSecurityAttribute(type))
                return true;

            return canCheck && IsType(type, pseudoCANames);
        }

        static bool IsSecurityAttribute(TypeDef type) {
            for (int i = 0; i < 1000; i++) {
                if (type.Name == securityAttributeName && type.Namespace == systemSecurityPermissionsName)
                    return true;
                if (!(type.BaseType is ITypeDefOrRef baseType))
                    break;
                if (!(baseType.ResolveTypeDef() is TypeDef bt))
                    break;
                type = bt;
            }
            return false;
        }

        public static bool IsPseudoCustomAttributeOtherType(TypeDef type) {
            var nonNestedType = type;
            while (nonNestedType.DeclaringType is TypeDef declType)
                nonNestedType = declType;
            if (nonNestedType.Namespace == systemSecurityPermissionsName && IsPublic(type))
                return true;

            return IsType(type, pseudoCAOtherTypeNames);
        }

        static bool IsPublic(TypeDef type) {
            for (;;) {
                if (type.DeclaringType is TypeDef declType) {
                    if (!(type.IsNestedFamily || type.IsNestedFamilyOrAssembly || type.IsNestedPublic))
                        return false;
                    type = declType;
                }
                else
                    return type.IsPublic;
            }
        }

        public static IEnumerable<CustomAttribute> GetCustomAttributes(this IHasCustomAttribute hca) {
            switch (hca) {
            case AssemblyDef asm:		return asm.GetCustomAttributes();
            case ModuleDef mod:			return mod.GetCustomAttributes();
            case TypeDef type:			return type.GetCustomAttributes();
            case GenericParam gp:		return gp.GetCustomAttributes();
            case FieldDef field:		return field.GetCustomAttributes();
            case PropertyDef property:	return property.GetCustomAttributes();
            case EventDef @event:		return @event.GetCustomAttributes();
            case MethodDef method:		return method.GetCustomAttributes();
            case ParamDef parameter:	return parameter.GetCustomAttributes();
            default:					return hca.CustomAttributes;
            }
        }

        public static IEnumerable<CustomAttribute> GetCustomAttributes(this GenericParam gp) => gp.CustomAttributes;

        public static IEnumerable<CustomAttribute> GetCustomAttributes(this EventDef @event) => @event.CustomAttributes;

        static IEnumerable<CustomAttribute> GetSecurityDeclarations(ModuleDef module, IHasDeclSecurity hds) {
            TypeSig? securityActionType = null;
            foreach (var ds in hds.DeclSecurities) {
                if (securityActionType is null)
                    securityActionType = new ValueTypeSig(new TypeRefUser(module, systemSecurityPermissionsName, securityActionName, module.CorLibTypes.AssemblyRef));
                foreach (var secAttr in ds.SecurityAttributes) {
                    var ca = new CustomAttribute(new MemberRefUser(module, ctorName, MethodSig.CreateInstance(module.CorLibTypes.Void, securityActionType), secAttr.AttributeType));
                    ca.ConstructorArguments.Add(new CAArgument(securityActionType, (int)ds.Action));
                    foreach (var namedArg in secAttr.NamedArguments)
                        ca.NamedArguments.Add(namedArg);
                    yield return ca;
                }
            }
        }

        public static IEnumerable<CustomAttribute> GetCustomAttributes(this AssemblyDef assembly) {
            var module = (ModuleDef?)assembly.ManifestModule;
            if (module is not null) {
                if (assembly.HashAlgorithm != AssemblyHashAlgorithm.SHA1) {
                    var declType = new TypeRefUser(module, systemReflectionName, assemblyAlgorithmIdAttributeName, module.CorLibTypes.AssemblyRef);
                    var enumDeclType = new ValueTypeSig(new TypeRefUser(module, systemConfigurationAssembliesName, assemblyHashAlgorithmName, module.CorLibTypes.AssemblyRef));
                    var ca = new CustomAttribute(new MemberRefUser(module, ctorName, MethodSig.CreateInstance(module.CorLibTypes.Void, enumDeclType), declType));
                    ca.ConstructorArguments.Add(new CAArgument(enumDeclType, (int)assembly.HashAlgorithm));
                    yield return ca;
                }
                if (!UTF8String.IsNullOrEmpty(assembly.Culture)) {
                    var declType = new TypeRefUser(module, systemReflectionName, assemblyCultureAttributeName, module.CorLibTypes.AssemblyRef);
                    var ca = new CustomAttribute(new MemberRefUser(module, ctorName, MethodSig.CreateInstance(module.CorLibTypes.Void, module.CorLibTypes.String), declType));
                    ca.ConstructorArguments.Add(new CAArgument(module.CorLibTypes.String, assembly.Culture));
                    yield return ca;
                }
                var asmAttrs = assembly.Attributes & ~AssemblyAttributes.PublicKey;
                if (asmAttrs != AssemblyAttributes.None) {
                    var declType = new TypeRefUser(module, systemReflectionName, assemblyFlagsAttributeName, module.CorLibTypes.AssemblyRef);
                    var enumDeclType = new ValueTypeSig(new TypeRefUser(module, systemReflectionName, assemblyNameFlagsName, module.CorLibTypes.AssemblyRef));
                    var ca = new CustomAttribute(new MemberRefUser(module, ctorName, MethodSig.CreateInstance(module.CorLibTypes.Void, enumDeclType), declType));
                    ca.ConstructorArguments.Add(new CAArgument(enumDeclType, (int)asmAttrs));
                    yield return ca;
                }
                {
                    var declType = new TypeRefUser(module, systemReflectionName, assemblyVersionAttributeName, module.CorLibTypes.AssemblyRef);
                    var ca = new CustomAttribute(new MemberRefUser(module, ctorName, MethodSig.CreateInstance(module.CorLibTypes.Void, module.CorLibTypes.String), declType));
                    ca.ConstructorArguments.Add(new CAArgument(module.CorLibTypes.String, new UTF8String(assembly.Version.ToString())));
                    yield return ca;
                }
            }
            foreach (var ca in assembly.CustomAttributes)
                yield return ca;
            if (module is not null) {
                foreach (var ca in GetSecurityDeclarations(module, assembly))
                    yield return ca;
            }

            foreach (var asmModule in assembly.Modules) {
                TypeSig? typeType = null;
                TypeRefUser? typeForwardedToAttributeType = null;
                MemberRefUser? ctor = null;
                foreach (var exportedType in asmModule.ExportedTypes) {
                    if (!exportedType.MovedToAnotherAssembly)
                        continue;
                    if (typeForwardedToAttributeType is null)
                        typeForwardedToAttributeType = new TypeRefUser(asmModule, systemRuntimeCompilerServicesName, typeForwardedToAttributeName, asmModule.CorLibTypes.AssemblyRef);
                    if (typeType is null)
                        typeType = new ClassSig(new TypeRefUser(asmModule, systemName, typeName, asmModule.CorLibTypes.AssemblyRef));
                    if (ctor is null)
                        ctor = new MemberRefUser(asmModule, ctorName, MethodSig.CreateInstance(asmModule.CorLibTypes.Void, typeType), typeForwardedToAttributeType);
                    var ca = new CustomAttribute(ctor);
                    ca.ConstructorArguments.Add(new CAArgument(typeType, exportedType.ToTypeRef().ToTypeSig()));
                    yield return ca;
                }
            }
        }

        public static IEnumerable<CustomAttribute> GetCustomAttributes(this ModuleDef module) => module.CustomAttributes;

        public static IEnumerable<CustomAttribute> GetCustomAttributes(this TypeDef type) {
            foreach (var ca in type.CustomAttributes)
                yield return ca;
            var module = type.Module;
            foreach (var ca in GetSecurityDeclarations(module, type))
                yield return ca;
            if (type.IsSerializable) {
                var declType = new TypeRefUser(module, systemName, serializableAttributeName, GetSystemRuntimeSerializationFormattersAssemblyRef(module));
                yield return new CustomAttribute(new MemberRefUser(module, ctorName, MethodSig.CreateInstance(module.CorLibTypes.Void), declType));
            }
            if (type.IsImport) {
                var declType = new TypeRefUser(module, systemRuntimeInteropServicesName, comImportAttributeName, GetSystemRuntimeInteropServicesAssemblyRef(module));
                yield return new CustomAttribute(new MemberRefUser(module, ctorName, MethodSig.CreateInstance(module.CorLibTypes.Void), declType));
            }
            {
                var layoutKind = LayoutKind.Auto;
                switch (type.Layout) {
                case TypeAttributes.SequentialLayout:
                    layoutKind = LayoutKind.Sequential;
                    break;
                case TypeAttributes.ExplicitLayout:
                    layoutKind = LayoutKind.Explicit;
                    break;
                }
                var charSet = CharSet.None;
                switch (type.StringFormat) {
                case TypeAttributes.AnsiClass:
                    charSet = CharSet.Ansi;
                    break;
                case TypeAttributes.AutoClass:
                    charSet = CharSet.Auto;
                    break;
                case TypeAttributes.UnicodeClass:
                    charSet = CharSet.Unicode;
                    break;
                }
                bool isValueType = type.IsValueType;
                var defaultLayoutKind = isValueType && !type.IsEnum ? LayoutKind.Sequential : LayoutKind.Auto;
                if (layoutKind != defaultLayoutKind || charSet != CharSet.Ansi || ShowClassLayout(type, isValueType)) {
                    var declType = new TypeRefUser(module, systemRuntimeInteropServicesName, structLayoutAttributeName, module.CorLibTypes.AssemblyRef);
                    var layoutKindType = new ValueTypeSig(new TypeRefUser(module, systemRuntimeInteropServicesName, layoutKindName, module.CorLibTypes.AssemblyRef));
                    var ca = new CustomAttribute(new MemberRefUser(module, ctorName, MethodSig.CreateInstance(module.CorLibTypes.Void, layoutKindType), declType));
                    ca.ConstructorArguments.Add(new CAArgument(layoutKindType, (int)layoutKind));
                    if (charSet != CharSet.Ansi) {
                        var charSetType = new ValueTypeSig(new TypeRefUser(module, systemRuntimeInteropServicesName, charSetName, module.CorLibTypes.AssemblyRef));
                        ca.NamedArguments.Add(new CANamedArgument(isField: true, charSetType, charSetName, new CAArgument(charSetType, (int)charSet)));
                    }
                    if (type.PackingSize != ushort.MaxValue && type.PackingSize > 0)
                        ca.NamedArguments.Add(new CANamedArgument(isField: true, module.CorLibTypes.Int32, packName, new CAArgument(module.CorLibTypes.Int32, (int)type.PackingSize)));
                    if (type.ClassSize != uint.MaxValue && type.ClassSize > 0)
                        ca.NamedArguments.Add(new CANamedArgument(isField: true, module.CorLibTypes.Int32, sizeName, new CAArgument(module.CorLibTypes.Int32, (int)type.ClassSize)));
                    yield return ca;
                }
            }
        }

        static bool ShowClassLayout(TypeDef type, bool isValueType) {
            if (!isValueType)
                return type.HasClassLayout;
            if (type.HasClassLayout) {
                foreach (var field in type.Fields) {
                    if (!field.IsStatic)
                        return true;
                }
            }
            return false;
        }

        public static IEnumerable<CustomAttribute> GetCustomAttributes(this FieldDef field) {
            foreach (var ca in field.CustomAttributes)
                yield return ca;
            var module = field.Module;
            if (field.IsNotSerialized) {
                var declType = new TypeRefUser(module, systemName, nonSerializedAttributeName, GetSystemRuntimeSerializationFormattersAssemblyRef(module));
                yield return new CustomAttribute(new MemberRefUser(module, ctorName, MethodSig.CreateInstance(module.CorLibTypes.Void), declType));
            }
            if (field.FieldOffset != null) {
                var declType = new TypeRefUser(module, systemRuntimeInteropServicesName, fieldOffsetAttributeName, module.CorLibTypes.AssemblyRef);
                var ca = new CustomAttribute(new MemberRefUser(module, ctorName, MethodSig.CreateInstance(module.CorLibTypes.Void, module.CorLibTypes.Int32), declType));
                ca.ConstructorArguments.Add(new CAArgument(module.CorLibTypes.Int32, (int)field.FieldOffset.Value));
                yield return ca;
            }
            if (field.MarshalType is MarshalType mt)
                yield return CreateMarshalTypeCustomAttribute(module, mt);
        }

        public static IEnumerable<CustomAttribute> GetCustomAttributes(this MethodDef method) {
            foreach (var ca in method.CustomAttributes)
                yield return ca;
            var module = method.Module;
            foreach (var ca in GetSecurityDeclarations(module, method))
                yield return ca;
            var implAttr = method.ImplAttributes & ~MethodImplAttributes.CodeTypeMask;
            var methodCodeType = method.ImplAttributes & MethodImplAttributes.CodeTypeMask;
            if (method.ImplMap is ImplMap implMap) {
                var interopAsmRef = GetSystemRuntimeInteropServicesAssemblyRef(module);
                var declType = new TypeRefUser(module, systemRuntimeInteropServicesName, dllImportAttributeName, interopAsmRef);
                var ca = new CustomAttribute(new MemberRefUser(module, ctorName, MethodSig.CreateInstance(module.CorLibTypes.Void, module.CorLibTypes.String), declType));
                ca.ConstructorArguments.Add(new CAArgument(module.CorLibTypes.String, implMap.Module?.Name ?? UTF8String.Empty));

                if (implMap.IsBestFitDisabled)
                    ca.NamedArguments.Add(new CANamedArgument(isField: true, module.CorLibTypes.Boolean, bestFitMappingName, new CAArgument(module.CorLibTypes.Boolean, false)));
                else if (implMap.IsBestFitEnabled)
                    ca.NamedArguments.Add(new CANamedArgument(isField: true, module.CorLibTypes.Boolean, bestFitMappingName, new CAArgument(module.CorLibTypes.Boolean, true)));

                System.Runtime.InteropServices.CallingConvention callingConvention;
                switch (implMap.CallConv) {
                case PInvokeAttributes.CallConvCdecl:
                    callingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl;
                    break;
                case PInvokeAttributes.CallConvFastcall:
                    callingConvention = System.Runtime.InteropServices.CallingConvention.FastCall;
                    break;
                case PInvokeAttributes.CallConvStdCall:
                    callingConvention = System.Runtime.InteropServices.CallingConvention.StdCall;
                    break;
                case PInvokeAttributes.CallConvThiscall:
                    callingConvention = System.Runtime.InteropServices.CallingConvention.ThisCall;
                    break;
                case PInvokeAttributes.CallConvWinapi:
                    callingConvention = System.Runtime.InteropServices.CallingConvention.Winapi;
                    break;
                default:
                    callingConvention = 0;
                    break;
                }
                if (callingConvention != System.Runtime.InteropServices.CallingConvention.Winapi) {
                    var callingConventionType = new ValueTypeSig(new TypeRefUser(module, systemRuntimeInteropServicesName, callingConventionName, interopAsmRef));
                    ca.NamedArguments.Add(new CANamedArgument(isField: true, callingConventionType, callingConventionName, new CAArgument(callingConventionType, (int)callingConvention)));
                }

                var charSet = CharSet.None;
                switch (implMap.Attributes & PInvokeAttributes.CharSetMask) {
                case PInvokeAttributes.CharSetAnsi:
                    charSet = CharSet.Ansi;
                    break;
                case PInvokeAttributes.CharSetAuto:
                    charSet = CharSet.Auto;
                    break;
                case PInvokeAttributes.CharSetUnicode:
                    charSet = CharSet.Unicode;
                    break;
                }
                if (charSet != CharSet.None) {
                    var charSetType = new ValueTypeSig(new TypeRefUser(module, systemRuntimeInteropServicesName, charSetName, module.CorLibTypes.AssemblyRef));
                    ca.NamedArguments.Add(new CANamedArgument(isField: true, charSetType, charSetName, new CAArgument(charSetType, (int)charSet)));
                }

                if (!UTF8String.IsNullOrEmpty(implMap.Name) && implMap.Name != method.Name)
                    ca.NamedArguments.Add(new CANamedArgument(isField: true, module.CorLibTypes.String, entryPointName, new CAArgument(module.CorLibTypes.String, implMap.Name)));

                if (implMap.IsNoMangle)
                    ca.NamedArguments.Add(new CANamedArgument(isField: true, module.CorLibTypes.Boolean, exactSpellingName, new CAArgument(module.CorLibTypes.Boolean, true)));

                if ((implAttr & MethodImplAttributes.PreserveSig) == 0)
                    ca.NamedArguments.Add(new CANamedArgument(isField: true, module.CorLibTypes.Boolean, preserveSigName, new CAArgument(module.CorLibTypes.Boolean, false)));
                implAttr &= ~MethodImplAttributes.PreserveSig;

                if (implMap.SupportsLastError)
                    ca.NamedArguments.Add(new CANamedArgument(isField: true, module.CorLibTypes.Boolean, setLastErrorName, new CAArgument(module.CorLibTypes.Boolean, true)));

                if (implMap.IsThrowOnUnmappableCharDisabled)
                    ca.NamedArguments.Add(new CANamedArgument(isField: true, module.CorLibTypes.Boolean, throwOnUnmappableCharName, new CAArgument(module.CorLibTypes.Boolean, false)));
                else if (implMap.IsThrowOnUnmappableCharEnabled)
                    ca.NamedArguments.Add(new CANamedArgument(isField: true, module.CorLibTypes.Boolean, throwOnUnmappableCharName, new CAArgument(module.CorLibTypes.Boolean, true)));
                yield return ca;
            }
            if (implAttr == MethodImplAttributes.PreserveSig && methodCodeType == MethodImplAttributes.IL) {
                implAttr = 0;
                var declType = new TypeRefUser(module, systemRuntimeInteropServicesName, preserveSigAttributeName, GetSystemRuntimeInteropServicesAssemblyRef(module));
                yield return new CustomAttribute(new MemberRefUser(module, ctorName, MethodSig.CreateInstance(module.CorLibTypes.Void), declType));
            }
            if (implAttr != 0) {
                var declType = new TypeRefUser(module, systemRuntimeCompilerServicesName, methodImplAttributeName, module.CorLibTypes.AssemblyRef);
                var enumDeclType = new ValueTypeSig(new TypeRefUser(module, systemRuntimeCompilerServicesName, methodImplOptionsName, module.CorLibTypes.AssemblyRef));
                var ca = new CustomAttribute(new MemberRefUser(module, ctorName, MethodSig.CreateInstance(module.CorLibTypes.Void, enumDeclType), declType));
                ca.ConstructorArguments.Add(new CAArgument(enumDeclType, (int)implAttr));

                if (methodCodeType != MethodImplAttributes.IL) {
                    var enumDeclType2 = new ValueTypeSig(new TypeRefUser(module, systemRuntimeCompilerServicesName, methodCodeTypeName, module.CorLibTypes.AssemblyRef));
                    ca.NamedArguments.Add(new CANamedArgument(isField: true, enumDeclType2, methodCodeTypeName, new CAArgument(enumDeclType2, (int)methodCodeType)));
                }
                yield return ca;
            }
        }

        static Parameter? GetParameter(MethodDef method, int sequence) {
            if (sequence == 0)
                return method.Parameters.ReturnParameter;
            int index = method.IsStatic ? -1 : 0;
            index += sequence;
            if ((uint)index < (uint)method.Parameters.Count)
                return method.Parameters[index];
            return null;
        }

        static bool HasIsReadOnlyAttribute(IHasCustomAttribute hca) =>
            Find(hca, systemRuntimeCompilerServicesName, isReadOnlyAttributeName) is not null;

        public static IEnumerable<CustomAttribute> GetCustomAttributes(this ParamDef parameter) {
            foreach (var ca in parameter.CustomAttributes)
                yield return ca;
            var method = parameter.DeclaringMethod;
            var module = method.Module;
            if (parameter.MarshalType is MarshalType mt)
                yield return CreateMarshalTypeCustomAttribute(module, mt);
            var p = GetParameter(method, parameter.Sequence);
            bool isByRefParam = p?.Type.RemovePinnedAndModifiers().GetElementType() == ElementType.ByRef;
            bool ignoreAttr = isByRefParam && ((!parameter.IsIn && parameter.IsOut)/*out*/ || HasIsReadOnlyAttribute(parameter)/*in*/);
            if (!ignoreAttr) {
                if (parameter.IsIn) {
                    var declType = new TypeRefUser(module, systemRuntimeInteropServicesName, inAttributeName, GetSystemRuntimeInteropServicesAssemblyRef(module));
                    yield return new CustomAttribute(new MemberRefUser(module, ctorName, MethodSig.CreateInstance(module.CorLibTypes.Void), declType));
                }
                if (parameter.IsOut) {
                    var declType = new TypeRefUser(module, systemRuntimeInteropServicesName, outAttributeName, module.CorLibTypes.AssemblyRef);
                    yield return new CustomAttribute(new MemberRefUser(module, ctorName, MethodSig.CreateInstance(module.CorLibTypes.Void), declType));
                }
            }
            if (parameter.IsOptional && parameter.Constant is null && !parameter.CustomAttributes.IsDefined("System.Runtime.CompilerServices.DecimalConstantAttribute")) {
                var declType = new TypeRefUser(module, systemRuntimeInteropServicesName, optionalAttributeName, GetSystemRuntimeInteropServicesAssemblyRef(module));
                yield return new CustomAttribute(new MemberRefUser(module, ctorName, MethodSig.CreateInstance(module.CorLibTypes.Void), declType));
            }
        }

        static CustomAttribute CreateMarshalTypeCustomAttribute(ModuleDef module, MarshalType mt) {
            var interopAsmRef = GetSystemRuntimeInteropServicesAssemblyRef(module);
            var declType = new TypeRefUser(module, systemRuntimeInteropServicesName, marshalAsAttributeName, interopAsmRef);
            var unmanagedTypeType = new ValueTypeSig(new TypeRefUser(module, systemRuntimeInteropServicesName, unmanagedTypeName, interopAsmRef));
            var ca = new CustomAttribute(new MemberRefUser(module, ctorName, MethodSig.CreateInstance(module.CorLibTypes.Void, unmanagedTypeType), declType));
            ca.ConstructorArguments.Add(new CAArgument(unmanagedTypeType, (int)mt.NativeType));

            if (mt is FixedArrayMarshalType fami) {
                if (fami.IsSizeValid)
                    ca.NamedArguments.Add(new CANamedArgument(isField: true, module.CorLibTypes.Int32, sizeConstName, new CAArgument(module.CorLibTypes.Int32, fami.Size)));
                if (fami.IsElementTypeValid)
                    ca.NamedArguments.Add(new CANamedArgument(isField: true, unmanagedTypeType, arraySubTypeName, new CAArgument(unmanagedTypeType, (int)fami.ElementType)));
            }
            else if (mt is SafeArrayMarshalType sami) {
                if (sami.IsVariantTypeValid) {
                    var varEnumType = new ValueTypeSig(new TypeRefUser(module, systemRuntimeInteropServicesName, varEnumName, interopAsmRef));
                    ca.NamedArguments.Add(new CANamedArgument(isField: true, varEnumType, safeArraySubTypeName, new CAArgument(varEnumType, (int)sami.VariantType)));
                }
                if (sami.IsUserDefinedSubTypeValid) {
                    var typeType = new ClassSig(new TypeRefUser(module, systemName, typeName, module.CorLibTypes.AssemblyRef));
                    ca.NamedArguments.Add(new CANamedArgument(isField: true, typeType, safeArrayUserDefinedSubTypeName, new CAArgument(typeType, sami.UserDefinedSubType)));
                }
            }
            else if (mt is ArrayMarshalType ami) {
                if (ami.IsElementTypeValid && ami.ElementType != NativeType.Max)
                    ca.NamedArguments.Add(new CANamedArgument(isField: true, unmanagedTypeType, arraySubTypeName, new CAArgument(unmanagedTypeType, (int)ami.ElementType)));
                if (ami.IsSizeValid)
                    ca.NamedArguments.Add(new CANamedArgument(isField: true, module.CorLibTypes.Int32, sizeConstName, new CAArgument(module.CorLibTypes.Int32, ami.Size)));
                if (ami.Flags != 0 && ami.ParamNumber >= 0)
                    ca.NamedArguments.Add(new CANamedArgument(isField: true, module.CorLibTypes.Int16, sizeParamIndexName, new CAArgument(module.CorLibTypes.Int16, (short)ami.ParamNumber)));
            }
            else if (mt is CustomMarshalType cmi) {
                if (cmi.CustomMarshaler != null) {
                    var typeType = new ClassSig(new TypeRefUser(module, systemName, typeName, module.CorLibTypes.AssemblyRef));
                    ca.NamedArguments.Add(new CANamedArgument(isField: true, typeType, marshalTypeRefName, new CAArgument(typeType, cmi.CustomMarshaler)));
                }
                if (!UTF8String.IsNullOrEmpty(cmi.Cookie))
                    ca.NamedArguments.Add(new CANamedArgument(isField: true, module.CorLibTypes.String, marshalCookieName, new CAArgument(module.CorLibTypes.String, cmi.Cookie)));
            }
            else if (mt is FixedSysStringMarshalType fssmi) {
                if (fssmi.IsSizeValid)
                    ca.NamedArguments.Add(new CANamedArgument(isField: true, module.CorLibTypes.Int32, sizeConstName, new CAArgument(module.CorLibTypes.Int32, fssmi.Size)));
            }
            else if (mt is InterfaceMarshalType imti) {
                if (imti.IsIidParamIndexValid)
                    ca.NamedArguments.Add(new CANamedArgument(isField: true, module.CorLibTypes.Int32, iidParameterIndexName, new CAArgument(module.CorLibTypes.Int32, imti.IidParamIndex)));
            }
            return ca;
        }

        static CustomAttribute? Find(IHasCustomAttribute hca, UTF8String @namespace, UTF8String name) {
            var cas = hca.CustomAttributes;
            for (int i = 0; i < cas.Count; i++) {
                var ca = cas[i];
                var type = ca.AttributeType;
                if (type.Name != name || type.Namespace != @namespace)
                    continue;
                if (type.DeclaringType is not null)
                    continue;
                return ca;
            }
            return null;
        }

        public static IEnumerable<CustomAttribute> GetCustomAttributes(this PropertyDef property) {
            foreach (var ca in property.CustomAttributes)
                yield return ca;
            var defMemCa = Find(property.DeclaringType, systemReflectionName, defaultMemberAttributeName);
            if (defMemCa is not null && defMemCa.ConstructorArguments.Count > 0) {
                var arg = defMemCa.ConstructorArguments[0];
                if (arg.Value is UTF8String defMember && defMember != itemName && defMember == property.Name) {
                    yield return CreateIndexerNameAttribute(property, defMember);
                }
                else if (arg.Value is string defMember2 && defMember2 != itemName && defMember2 == property.Name) {
                    yield return CreateIndexerNameAttribute(property, defMember2);
                }
            }
        }

        static CustomAttribute CreateIndexerNameAttribute(PropertyDef property, UTF8String defMember) {
            var module = property.Module;
            var declType = new TypeRefUser(module, systemRuntimeCompilerServicesName, indexerNameAttributeName, module.CorLibTypes.AssemblyRef);
            var newCa = new CustomAttribute(new MemberRefUser(module, ctorName, MethodSig.CreateInstance(module.CorLibTypes.Void, module.CorLibTypes.String), declType));
            newCa.ConstructorArguments.Add(new CAArgument(module.CorLibTypes.String, defMember));
            return newCa;
        }

        static IResolutionScope GetSystemRuntimeInteropServicesAssemblyRef(ModuleDef module) {
            foreach (var asmRef in module.GetAssemblyRefs()) {
                if (asmRef.Name == systemRuntimeInteropServicesName && contractsPublicKeyToken.Equals(asmRef.PublicKeyOrToken.Token))
                    return asmRef;
            }
            return module.CorLibTypes.AssemblyRef;
        }

        static AssemblyRef GetSystemRuntimeSerializationFormattersAssemblyRef(ModuleDef module) {
            foreach (var asmRef in module.GetAssemblyRefs()) {
                if (asmRef.Name == systemRuntimeSerializationFormattersName && contractsPublicKeyToken.Equals(asmRef.PublicKeyOrToken.Token))
                    return asmRef;
            }
            return module.CorLibTypes.AssemblyRef;
        }

        static readonly UTF8String ctorName = new UTF8String(".ctor");
        static readonly UTF8String systemRuntimeInteropServicesName = new UTF8String("System.Runtime.InteropServices");
        static readonly UTF8String systemRuntimeSerializationFormattersName = new UTF8String("System.Runtime.Serialization.Formatters");
        static readonly UTF8String systemRuntimeCompilerServicesName = new UTF8String("System.Runtime.CompilerServices");
        static readonly UTF8String systemName = new UTF8String("System");
        static readonly UTF8String systemReflectionName = new UTF8String("System.Reflection");
        static readonly UTF8String systemConfigurationAssembliesName = new UTF8String("System.Configuration.Assemblies");
        static readonly UTF8String systemSecurityPermissionsName = new UTF8String("System.Security.Permissions");
        static readonly UTF8String inAttributeName = new UTF8String("InAttribute");
        static readonly UTF8String outAttributeName = new UTF8String("OutAttribute");
        static readonly UTF8String optionalAttributeName = new UTF8String("OptionalAttribute");
        static readonly UTF8String methodImplAttributeName = new UTF8String("MethodImplAttribute");
        static readonly UTF8String methodImplOptionsName = new UTF8String("MethodImplOptions");
        static readonly UTF8String methodCodeTypeName = new UTF8String("MethodCodeType");
        static readonly UTF8String preserveSigAttributeName = new UTF8String("PreserveSigAttribute");
        static readonly UTF8String nonSerializedAttributeName = new UTF8String("NonSerializedAttribute");
        static readonly UTF8String serializableAttributeName = new UTF8String("SerializableAttribute");
        static readonly UTF8String comImportAttributeName = new UTF8String("ComImportAttribute");
        static readonly UTF8String assemblyAlgorithmIdAttributeName = new UTF8String("AssemblyAlgorithmIdAttribute");
        static readonly UTF8String assemblyHashAlgorithmName = new UTF8String("AssemblyHashAlgorithm");
        static readonly UTF8String assemblyCultureAttributeName = new UTF8String("AssemblyCultureAttribute");
        static readonly UTF8String assemblyFlagsAttributeName = new UTF8String("AssemblyFlagsAttribute");
        static readonly UTF8String assemblyNameFlagsName = new UTF8String("AssemblyNameFlags");
        static readonly UTF8String assemblyVersionAttributeName = new UTF8String("AssemblyVersionAttribute");
        static readonly UTF8String fieldOffsetAttributeName = new UTF8String("FieldOffsetAttribute");
        static readonly UTF8String structLayoutAttributeName = new UTF8String("StructLayoutAttribute");
        static readonly UTF8String layoutKindName = new UTF8String("LayoutKind");
        static readonly UTF8String charSetName = new UTF8String("CharSet");
        static readonly UTF8String packName = new UTF8String("Pack");
        static readonly UTF8String sizeName = new UTF8String("Size");
        static readonly UTF8String dllImportAttributeName = new UTF8String("DllImportAttribute");
        static readonly UTF8String bestFitMappingName = new UTF8String("BestFitMapping");
        static readonly UTF8String callingConventionName = new UTF8String("CallingConvention");
        static readonly UTF8String entryPointName = new UTF8String("EntryPoint");
        static readonly UTF8String exactSpellingName = new UTF8String("ExactSpelling");
        static readonly UTF8String preserveSigName = new UTF8String("PreserveSig");
        static readonly UTF8String setLastErrorName = new UTF8String("SetLastError");
        static readonly UTF8String throwOnUnmappableCharName = new UTF8String("ThrowOnUnmappableChar");
        static readonly UTF8String attributeName = new UTF8String("Attribute");
        static readonly UTF8String marshalAsAttributeName = new UTF8String("MarshalAsAttribute");
        static readonly UTF8String unmanagedTypeName = new UTF8String("UnmanagedType");
        static readonly UTF8String sizeConstName = new UTF8String("SizeConst");
        static readonly UTF8String arraySubTypeName = new UTF8String("ArraySubType");
        static readonly UTF8String varEnumName = new UTF8String("VarEnum");
        static readonly UTF8String safeArraySubTypeName = new UTF8String("SafeArraySubType");
        static readonly UTF8String typeName = new UTF8String("Type");
        static readonly UTF8String safeArrayUserDefinedSubTypeName = new UTF8String("SafeArrayUserDefinedSubType");
        static readonly UTF8String sizeParamIndexName = new UTF8String("SizeParamIndex");
        static readonly UTF8String marshalTypeRefName = new UTF8String("MarshalTypeRef");
        static readonly UTF8String marshalCookieName = new UTF8String("MarshalCookie");
        static readonly UTF8String iidParameterIndexName = new UTF8String("IidParameterIndex");
        static readonly UTF8String typeForwardedToAttributeName = new UTF8String("TypeForwardedToAttribute");
        static readonly UTF8String securityActionName = new UTF8String("SecurityAction");
        static readonly UTF8String securityAttributeName = new UTF8String("SecurityAttribute");
        static readonly UTF8String indexerNameAttributeName = new UTF8String("IndexerNameAttribute");
        static readonly UTF8String itemName = new UTF8String("Item");
        static readonly UTF8String defaultMemberAttributeName = new UTF8String("DefaultMemberAttribute");
        static readonly UTF8String isReadOnlyAttributeName = new UTF8String("IsReadOnlyAttribute");
        static readonly PublicKeyToken contractsPublicKeyToken = new PublicKeyToken("b03f5f7f11d50a3a");

        static readonly (UTF8String @namespace, UTF8String name)[] pseudoCANames = new (UTF8String, UTF8String)[] {
            (systemName, nonSerializedAttributeName),
            (systemName, serializableAttributeName),
            (systemReflectionName, assemblyAlgorithmIdAttributeName),
            (systemReflectionName, assemblyCultureAttributeName),
            (systemReflectionName, assemblyFlagsAttributeName),
            (systemReflectionName, assemblyVersionAttributeName),
            (systemRuntimeCompilerServicesName, methodImplAttributeName),
            (systemRuntimeCompilerServicesName, typeForwardedToAttributeName),
            (systemRuntimeInteropServicesName, comImportAttributeName),
            (systemRuntimeInteropServicesName, dllImportAttributeName),
            (systemRuntimeInteropServicesName, fieldOffsetAttributeName),
            (systemRuntimeInteropServicesName, inAttributeName),
            (systemRuntimeInteropServicesName, marshalAsAttributeName),
            (systemRuntimeInteropServicesName, optionalAttributeName),
            (systemRuntimeInteropServicesName, outAttributeName),
            (systemRuntimeInteropServicesName, preserveSigAttributeName),
            (systemRuntimeInteropServicesName, structLayoutAttributeName),
            (systemRuntimeCompilerServicesName, indexerNameAttributeName),
        };
        static readonly (UTF8String @namespace, UTF8String name)[] pseudoCAOtherTypeNames = new (UTF8String, UTF8String)[] {
            (systemConfigurationAssembliesName, assemblyHashAlgorithmName),
            (systemReflectionName, assemblyNameFlagsName),
            (systemRuntimeCompilerServicesName, methodImplOptionsName),
            (systemRuntimeCompilerServicesName, methodCodeTypeName),
            (systemRuntimeInteropServicesName, callingConventionName),
            (systemRuntimeInteropServicesName, charSetName),
            (systemRuntimeInteropServicesName, layoutKindName),
            (systemRuntimeInteropServicesName, unmanagedTypeName),
            (systemRuntimeInteropServicesName, varEnumName),
            (systemName, typeName),
        };
    }
}

// Classic dnSpy logic utility contracts (in the Logic assembly).
namespace dnSpy.Contracts.Utilities
{
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Runtime.InteropServices;
    using System.Text;
    using System.Text.RegularExpressions;
    using dnlib.DotNet;

    public readonly struct FrameworkVersion : IComparable<FrameworkVersion>
    {
        public int Major { get; }
        public int Minor { get; }
        public int Patch { get; }
        public string Extra { get; }
        public FrameworkVersion(int major, int minor, int patch, string? extra)
        {
            Major = major;
            Minor = minor;
            Patch = patch;
            Extra = extra ?? string.Empty;
        }
        public int CompareTo(FrameworkVersion other)
        {
            int c = Major.CompareTo(other.Major);
            if (c != 0) return c;
            c = Minor.CompareTo(other.Minor);
            if (c != 0) return c;
            c = Patch.CompareTo(other.Patch);
            if (c != 0) return c;
            return StringComparer.OrdinalIgnoreCase.Compare(Extra, other.Extra);
        }
        public override string ToString() => Extra.Length == 0 ? $"{Major}.{Minor}.{Patch}" : $"{Major}.{Minor}.{Patch}-{Extra}";
    }

    public readonly struct FrameworkPath
    {
        public string Path { get; }
        public int Bitness { get; }
        public FrameworkVersion Version { get; }
        public FrameworkPath(string path, int bitness, FrameworkVersion version)
        {
            Path = path ?? throw new ArgumentNullException(nameof(path));
            Bitness = bitness;
            Version = version;
        }
    }

    public sealed class FrameworkPaths : IComparable<FrameworkPaths>
    {
        public readonly string[] Paths;
        public readonly int Bitness;
        public readonly FrameworkVersion Version;
        public readonly Version SystemVersion;
        public readonly bool IsReferencePath;
        internal readonly FrameworkPath[] frameworkPaths;
        public bool HasDotNetAppPath { get; }

        public FrameworkPaths(FrameworkPath[] paths, bool isRef)
        {
            frameworkPaths = paths;
            var first = paths[0];
            IsReferencePath = isRef;
            var allPaths = paths.Select(a => a.Path).ToArray();
            Array.Sort(allPaths, SortPaths);
            Paths = allPaths;
            Bitness = first.Bitness;
            Version = first.Version;
            SystemVersion = new Version(first.Version.Major, first.Version.Minor, first.Version.Patch, 0);
            foreach (var p in Paths)
            {
                var dirName = Path.GetFileName(Path.GetDirectoryName(p));
                if (StringComparer.OrdinalIgnoreCase.Equals(dirName, IsReferencePath ? "Microsoft.NETCore.App.Ref" : "Microsoft.NETCore.App"))
                {
                    HasDotNetAppPath = true;
                    break;
                }
            }
        }

        int SortPaths(string x, string y)
        {
            int c = GetPathGroupOrder(x) - GetPathGroupOrder(y);
            return c != 0 ? c : StringComparer.OrdinalIgnoreCase.Compare(x, y);
        }
        int GetPathGroupOrder(string path) =>
            StringComparer.OrdinalIgnoreCase.Equals(Path.GetFileName(Path.GetDirectoryName(path)), IsReferencePath ? "Microsoft.NETCore.App.Ref" : "Microsoft.NETCore.App") ? int.MaxValue : 0;

        public int CompareTo(FrameworkPaths? other)
        {
            if (other is null) return 1;
            int c = Version.CompareTo(other.Version);
            if (c != 0) return c;
            c = Bitness - other.Bitness;
            if (c != 0) return c;
            return CompareTo(Paths, other.Paths);
        }
        static int CompareTo(string[] a, string[] b)
        {
            if (a.Length != b.Length) return a.Length - b.Length;
            for (int i = 0; i < a.Length; i++)
            {
                int c = StringComparer.OrdinalIgnoreCase.Compare(Path.GetDirectoryName(a[i]), Path.GetDirectoryName(b[i]));
                if (c != 0) return c;
            }
            return 0;
        }
        public bool IsCompatibleWithNetStandard(Version version) => SystemVersion <= version;
    }

    public sealed class DotNetPathProvider
    {
        readonly FrameworkPaths[] netPathsShared;
        readonly FrameworkPaths[] netPathsRef;
        readonly FrameworkPaths[] netStandardPaths;
        public bool HasDotNet => netPathsShared.Length != 0;

        readonly struct DotNetPathInfo
        {
            public readonly string Directory;
            public readonly int Bitness;
            public DotNetPathInfo(string directory, int bitness)
            {
                Directory = directory ?? throw new ArgumentNullException(nameof(directory));
                Bitness = bitness;
            }
        }

        public DotNetPathProvider()
        {
            var sharedPaths = new List<FrameworkPath>();
            var refPaths = new List<FrameworkPath>();
            var standardPaths = new List<FrameworkPath>();
            foreach (var info in GetDotNetBaseDirs())
            {
                sharedPaths.AddRange(GetDotNetPathsShared(info.Directory, info.Bitness));
                refPaths.AddRange(GetDotNetPathsRef(info.Directory, info.Bitness));
                standardPaths.AddRange(GetNetStandardRefPaths(info.Directory, info.Bitness));
            }
            netPathsShared = CreateAndSortFrameworkPaths(sharedPaths, false);
            netPathsRef = CreateAndSortFrameworkPaths(refPaths, true);
            netStandardPaths = CreateAndSortFrameworkPaths(standardPaths, true);
        }

        static FrameworkPaths[] CreateAndSortFrameworkPaths(IEnumerable<FrameworkPath> list, bool isRef)
        {
            var groups = list.GroupBy(p => new
            {
                Path = (Path.GetDirectoryName(Path.GetDirectoryName(p.Path)) ?? string.Empty).ToUpperInvariant(),
                p.Bitness,
                p.Version,
            });
            var array = groups.Where(g => !string.IsNullOrEmpty(g.Key.Path)).Select(g => new FrameworkPaths(g.ToArray(), isRef)).ToArray();
            Array.Sort(array);
            return array;
        }

        public FrameworkPath[] GetSharedDotNetPaths() => netPathsShared.SelectMany(x => x.frameworkPaths).ToArray();
        public string[]? TryFindExactRuntimePaths(Version version, int bitness) => TryGetBestMatchingPaths(version, bitness, netPathsShared);
        public string[]? TryGetSharedDotNetPaths(Version version, int bitness) => TryGetBestMatchingPaths(version, bitness, netPathsShared);
        public string[]? TryGetReferenceDotNetPaths(Version version, int bitness) => TryGetBestMatchingPaths(version, bitness, netPathsRef);
        public string[]? TryGetNetStandardReferencePaths(Version version, int bitness) => TryGetBestMatchingPaths(version, bitness, netStandardPaths);

        static string[]? TryGetBestMatchingPaths(Version version, int bitness, FrameworkPaths[] paths)
        {
            int bitness2 = bitness == 32 ? 64 : 32;
            var info = TryGetDotNetPathsCore(version.Major, version.Minor, bitness, paths) ??
                       TryGetDotNetPathsCore(version.Major, version.Minor, bitness2, paths);
            if (info is not null) return info.Paths;
            info = TryGetDotNetPathsCore(version.Major, bitness, paths) ??
                   TryGetDotNetPathsCore(version.Major, bitness2, paths);
            if (info is not null) return info.Paths;
            info = TryGetDotNetPathsCore(bitness, paths) ??
                   TryGetDotNetPathsCore(bitness2, paths);
            return info?.Paths;
        }

        static FrameworkPaths? TryGetDotNetPathsCore(int major, int minor, int bitness, FrameworkPaths[] paths)
        {
            FrameworkPaths? best = null;
            foreach (var p in paths)
            {
                if (p.Bitness != bitness)
                    continue;
                if (p.Version.Major != major || p.Version.Minor != minor)
                    continue;
                if (best is null || p.CompareTo(best) > 0)
                    best = p;
            }
            return best;
        }

        static FrameworkPaths? TryGetDotNetPathsCore(int major, int bitness, FrameworkPaths[] paths)
        {
            FrameworkPaths? best = null;
            foreach (var p in paths)
            {
                if (p.Bitness != bitness)
                    continue;
                if (p.Version.Major != major)
                    continue;
                if (best is null || p.CompareTo(best) > 0)
                    best = p;
            }
            return best;
        }

        static FrameworkPaths? TryGetDotNetPathsCore(int bitness, FrameworkPaths[] paths)
        {
            FrameworkPaths? best = null;
            foreach (var p in paths)
            {
                if (p.Bitness != bitness)
                    continue;
                if (best is null || p.CompareTo(best) > 0)
                    best = p;
            }
            return best;
        }

        static bool IsFileInDir(string file, string dir)
        {
            try
            {
                var fullFile = Path.GetFullPath(file);
                var fullDir = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                return fullFile.StartsWith(fullDir, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        static string[] GetDirectories(string dir)
        {
            try
            {
                if (Directory.Exists(dir))
                    return Directory.GetDirectories(dir);
            }
            catch (Exception) { }
            return Array.Empty<string>();
        }

        static int GetBinaryBitness(string filename)
        {
            try
            {
                if (!IsFileInDir(filename, RuntimeEnvironment.GetRuntimeDirectory()))
                {
                    if (filename.IndexOf("Framework64", StringComparison.OrdinalIgnoreCase) >= 0)
                        return 64;
                    if (filename.IndexOf("Framework", StringComparison.OrdinalIgnoreCase) >= 0)
                        return 32;
                }
                using var reader = new BinaryReader(File.OpenRead(filename));
                if (reader.ReadUInt16() != 0x5A4D)
                    return 0;
                reader.BaseStream.Position = 0x3C;
                reader.BaseStream.Position = reader.ReadInt32() + 4;
                ushort machine = reader.ReadUInt16();
                return machine switch { 0x8664 => 64, 0x14c => 32, 0xAA64 => 64, _ => 0 };
            }
            catch (Exception)
            {
                return 0;
            }
        }

        static int ParseInt32(string s) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;

        static FrameworkVersion ToFrameworkVersion(string s, string? extra = null)
        {
            var parts = s.Split('.');
            int major = parts.Length > 0 ? ParseInt32(parts[0]) : 0;
            int minor = parts.Length > 1 ? ParseInt32(parts[1]) : 0;
            int patch = parts.Length > 2 ? ParseInt32(parts[2]) : 0;
            string rest = parts.Length > 3 ? parts[3] : (extra ?? string.Empty);
            if (patch < 0 || minor < 0 || major < 0)
                return new FrameworkVersion(0, 0, 0, null);
            return new FrameworkVersion(major, minor, patch, rest);
        }

        static FrameworkPath? CreateFrameworkPath(string path, int bitness)
        {
            try
            {
                var versionDir = Path.GetDirectoryName(path) ?? string.Empty;
                var dirName = Path.GetFileName(versionDir);
                var fv = ToFrameworkVersion(dirName);
                if (fv.Major == 0)
                    return null;
                return new FrameworkPath(path, bitness, fv);
            }
            catch (Exception)
            {
                return null;
            }
        }

        static IEnumerable<FrameworkPath> GetDotNetPathsShared(string dir, int bitness)
        {
            foreach (var runtimeDir in GetDirectories(Path.Combine(dir, "shared")))
            {
                foreach (var versionDir in GetDirectories(runtimeDir))
                {
                    var fp = CreateFrameworkPath(versionDir, bitness);
                    if (fp is not null)
                        yield return fp.Value;
                }
            }
        }

        static IEnumerable<FrameworkPath> GetDotNetPathsRef(string dir, int bitness)
        {
            foreach (var refDir in GetDirectories(Path.Combine(dir, "packs")))
            {
                foreach (var versionDir in GetDirectories(refDir))
                {
                    foreach (var subDir in GetDirectories(versionDir))
                    {
                        if (Path.GetFileName(subDir) != "ref")
                            continue;
                        foreach (var tfmDir in GetDirectories(subDir))
                        {
                            var fp = CreateFrameworkPath(tfmDir, bitness);
                            if (fp is not null)
                                yield return fp.Value;
                        }
                    }
                }
            }
        }

        static IEnumerable<FrameworkPath> GetNetStandardRefPaths(string dir, int bitness)
        {
            const string NetStandardRefPackName = "NETStandard.Library.Ref";
            foreach (var versionDir in GetDirectories(Path.Combine(Path.Combine(Path.Combine(dir, "packs"), NetStandardRefPackName), "")))
            {
                foreach (var subDir in GetDirectories(versionDir))
                {
                    if (Path.GetFileName(subDir) != "ref")
                        continue;
                    foreach (var tfmDir in GetDirectories(subDir))
                    {
                        var fp = CreateFrameworkPath(tfmDir, bitness);
                        if (fp is not null)
                            yield return fp.Value;
                    }
                }
            }
        }

        static IEnumerable<string> GetDotNetBaseDirCandidates()
        {
            var list = new List<string>();
            void Add(string? s)
            {
                if (!string.IsNullOrEmpty(s) && !list.Contains(s!, StringComparer.OrdinalIgnoreCase))
                    list.Add(s!);
            }
            Add(Environment.GetEnvironmentVariable("DOTNET_ROOT"));
            Add(Environment.GetEnvironmentVariable("DOTNET_ROOT(x86)"));
            Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet"));
            Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "dotnet"));
            Add("/usr/share/dotnet");
            Add("/usr/lib/dotnet");
            Add("/usr/local/share/dotnet");
            try
            {
                var current = new DirectoryInfo(AppContext.BaseDirectory);
                for (int i = 0; i < 8 && current is not null; i++, current = current.Parent)
                    Add(Path.Combine(current.FullName, "dotnet"));
            }
            catch (Exception) { }
            var pathVar = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrEmpty(pathVar))
            {
                foreach (var dir in pathVar!.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                {
                    try
                    {
                        var exe = Path.Combine(dir, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
                        if (File.Exists(exe))
                            Add(Path.GetDirectoryName(Path.GetFullPath(exe)));
                    }
                    catch (Exception) { }
                }
            }
            return list;
        }

        static IEnumerable<DotNetPathInfo> GetDotNetBaseDirs()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in GetDotNetBaseDirCandidates())
            {
                if (!seen.Add(dir) || !Directory.Exists(dir))
                    continue;
                int bitness = 64;
                try
                {
                    var rid = RuntimeInformation.RuntimeIdentifier;
                    if (rid.StartsWith("win-x86", StringComparison.OrdinalIgnoreCase))
                        bitness = 32;
                }
                catch (Exception) { }
                yield return new DotNetPathInfo(dir, bitness);
            }
        }
    }

    public static class FrameworkFileUtils
    {
        static readonly string[] frameworkAssemblyNamePrefixes = new string[]
        {
            "Unity.",
            "UnityEngine.",
            "UnityEditor.",
        };
        static readonly HashSet<string> frameworkAssemblyNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "mscorlib", "netstandard", "System", "System.Core", "System.Data", "System.Drawing",
            "System.Runtime", "System.Xml", "System.Xml.Linq", "WindowsBase",
            "Microsoft.CSharp", "Microsoft.VisualBasic", "Microsoft.VisualBasic.Core",
            "PresentationCore", "PresentationFramework", "System.Xaml", "System.Configuration",
            "System.Net.Http", "System.Numerics", "System.Linq", "System.Linq.Expressions",
            "System.Reflection", "System.Threading", "System.Threading.Tasks", "System.Runtime.Extensions",
        };

        public static bool IsFrameworkAssembly(string filename, string? assemblySimpleName)
        {
            if (!string.IsNullOrWhiteSpace(filename))
            {
                try
                {
                    var dir = Path.GetDirectoryName(Path.GetFullPath(filename));
                    if (dir is not null)
                    {
                        var parent1 = Path.GetDirectoryName(dir);
                        var parent2 = parent1 is not null ? Path.GetDirectoryName(parent1) : null;
                        if (parent2 is not null && Directory.Exists(Path.Combine(parent2, "Microsoft.NETCore.App")))
                            return true;
                        if (dir.Contains("Microsoft.NETCore.App", StringComparison.OrdinalIgnoreCase) ||
                            dir.Contains("Microsoft.WindowsDesktop.App", StringComparison.OrdinalIgnoreCase) ||
                            dir.Contains("Microsoft.AspNetCore.App", StringComparison.OrdinalIgnoreCase) ||
                            dir.Contains("NETStandard.Library.Ref", StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                }
                catch (Exception) { }
            }
            if (assemblySimpleName is not null)
            {
                if (frameworkAssemblyNames.Contains(assemblySimpleName))
                    return true;
                foreach (var prefix in frameworkAssemblyNamePrefixes)
                {
                    if (assemblySimpleName.StartsWith(prefix, StringComparison.Ordinal))
                        return true;
                }
            }
            if (!string.IsNullOrWhiteSpace(filename) && GacInfo.IsGacPath(filename))
                return true;
            return false;
        }
    }

    public static class NuGetPackageLocator
    {
        public static IReadOnlyList<IReadOnlyList<string>> GetPossibleNuGetPackageLocations(string packageName, string? packageVersion)
        {
            if (packageName is null)
                throw new ArgumentNullException(nameof(packageName));
            var result = new List<IReadOnlyList<string>>();
            var roots = new List<string>();
            var env = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
            if (!string.IsNullOrEmpty(env))
                roots.Add(env!);
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home))
                roots.Add(Path.Combine(Path.Combine(home, ".nuget"), "packages"));
            roots.Add("/usr/share/dotnet/library-packs");
            foreach (var root in roots)
            {
                if (!Directory.Exists(root))
                    continue;
                var pkgDir = Path.Combine(root, packageName);
                if (!Directory.Exists(pkgDir))
                    continue;
                if (packageVersion is null)
                {
                    var versions = Directory.GetDirectories(pkgDir);
                    if (versions.Length > 0)
                        result.Add(versions);
                }
                else
                {
                    var versionDir = Path.Combine(pkgDir, packageVersion);
                    if (Directory.Exists(versionDir))
                        result.Add(new[] { versionDir });
                }
            }
            return result;
        }
    }

    internal static class SimpleTypeConverterResources
    {
        public const string InvalidBoolean = "Value must be a boolean value (True or False)";
        public const string InvalidChar = "A character must be enclosed in single quotes (')";
        public const string InvalidDateTime = "Value must be a DateTime";
        public const string InvalidDecimal = "Value must be a Decimal";
        public const string InvalidDouble = "Value must be a 64-bit floating point number";
        public const string InvalidEscapeSequence = "Unknown character escape sequence: \\{0}";
        public const string InvalidEscapeSequence2 = "Unknown string escape sequence: \\{0}";
        public const string InvalidHexCharacter = "A hex string must contain only hex digits: 0-9 and A-F";
        public const string InvalidHexStringSize = "A hex string must contain an even number of hex digits";
        public const string InvalidInteger1 = "The value is not a hexadecimal or decimal integer";
        public const string InvalidInteger2 = "The value is too small";
        public const string InvalidInteger3 = "The value is too big";
        public const string InvalidInteger4 = "Value must be between {0} and {1} (0x{1:X}) inclusive";
        public const string InvalidInteger5 = "Value must be between {0} ({2}0x{0:X}) and {1} (0x{1:X}) inclusive";
        public const string InvalidListValue = "Value in list can't be empty";
        public const string InvalidListValue2 = "List elements must be separated with commas";
        public const string InvalidSingle = "Value must be a 32-bit floating point number";
        public const string InvalidString1 = "A string must contain the value 'null' or must be enclosed in double quotes (\")";
        public const string InvalidString2 = "A string must be enclosed in double quotes (\")";
        public const string InvalidTimeSpan = "Value must be a TimeSpan";
        public const string InvalidUnsignedInteger1 = "Only non-negative integers are allowed";
        public const string InvalidUnsignedInteger2 = "The value is not an unsigned hexadecimal or decimal integer";
        public const string InvalidUnsignedInteger3 = "Value must be between {0} and {1} (0x{1:X}) inclusive";
        public const string InvalidUnsignedInteger4 = "Value must be between {0} (0x{0:X}) and {1} (0x{1:X}) inclusive";
    }

public static class SimpleTypeConverter {
		const string digitSeparator = "_";

		public static byte[]? ParseByteArray(string s, out string? error) {
			s = s.Replace(" ", string.Empty);
			s = s.Replace("\t", string.Empty);
			s = s.Replace("\r", string.Empty);
			s = s.Replace("\n", string.Empty);
			s = s.Replace("\u0085", string.Empty);
			s = s.Replace("\u2028", string.Empty);
			s = s.Replace("\u2029", string.Empty);
			if (s.Length % 2 != 0) {
				error = SimpleTypeConverterResources.InvalidHexStringSize;
				return null;
			}
			var bytes = new byte[s.Length / 2];
			for (int i = 0; i < s.Length; i += 2) {
				int upper = TryParseHexChar(s[i]);
				int lower = TryParseHexChar(s[i + 1]);
				if (upper < 0 || lower < 0) {
					error = SimpleTypeConverterResources.InvalidHexCharacter;
					return null;
				}
				bytes[i / 2] = (byte)((upper << 4) | lower);
			}
			error = null;
			return bytes;
		}

		static int TryParseHexChar(char c) {
			if ('0' <= c && c <= '9')
				return c - '0';
			if ('a' <= c && c <= 'f')
				return c - 'a' + 10;
			if ('A' <= c && c <= 'F')
				return c - 'A' + 10;
			return -1;
		}

		public static string ByteArrayToString(IList<byte>? value, bool upper = true) {
			if (value is null)
				return string.Empty;
			var chars = new char[value.Count * 2];
			for (int i = 0, j = 0; i < value.Count; i++) {
				byte b = value[i];
				chars[j++] = ToHexChar(b >> 4, upper);
				chars[j++] = ToHexChar(b & 0x0F, upper);
			}
			return new string(chars);
		}

		static SimpleTypeConverter() {
			for (ulong i = 0; i <= 20; i++)
				AddNumber(i);
			ulong n = 10;
			while (true) {
				AddNumber(n - 1);
				AddNumber(n);
				AddNumber(n + 1);

				ulong a = unchecked(n * 10);
				if (a < n)
					break;
				n = a;
			}
		}

		static void AddNumber(ulong n) {
			decimalUInt64.Add(n);
			if (n <= long.MaxValue)
				decimalInt64.Add((long)n);
			if (n <= (ulong)long.MaxValue + 1)
				decimalInt64.Add(unchecked(-(long)n));
		}

		static readonly HashSet<long> decimalInt64 = new HashSet<long>();
		static readonly HashSet<ulong> decimalUInt64 = new HashSet<ulong>();

		static char ToHexChar(int val, bool upper) {
			if (0 <= val && val <= 9)
				return (char)(val + (int)'0');
			return (char)(val - 10 + (upper ? (int)'A' : (int)'a'));
		}

		public static string ToString(ulong value, ulong min, ulong max, bool? useDecimal) {
			if (useDecimal is null) {
				if (decimalUInt64.Contains(value))
					return value.ToString();
			}
			else if (useDecimal.Value)
				return value.ToString();
			else if (value <= 9)
				return value.ToString();
			return $"0x{value:X}";
		}

		public static string ToString(long value, long min, long max, bool? useDecimal) {
			if (useDecimal is null) {
				if (decimalInt64.Contains(value))
					return value.ToString();
			}
			else if (useDecimal.Value)
				return value.ToString();
			else if (-9 <= value && value <= 9)
				return value.ToString();
			if (value < 0)
				return $"-0x{-value:X}";
			return $"0x{value:X}";
		}

		public static string ToString(long value) => ToString(value, long.MinValue, long.MaxValue, false);

		public static string ToString(ulong value) => ToString(value, ulong.MinValue, ulong.MaxValue, false);

		public static string ToString(float value) => value.ToString("R");

		public static string ToString(double value) => value.ToString("R");

		public static string ToString(decimal value) => value.ToString();

		public static string ToString(DateTime value) => value.ToString();

		public static string ToString(TimeSpan value) => value.ToString();

		public static string ToString(bool value) => value.ToString();

		public static string ToString(char value) {
			var sb = new StringBuilder(8);
			sb.Append('\'');
			switch (value) {
			case '\a': sb.Append(@"\a"); break;
			case '\b': sb.Append(@"\b"); break;
			case '\f': sb.Append(@"\f"); break;
			case '\n': sb.Append(@"\n"); break;
			case '\r': sb.Append(@"\r"); break;
			case '\t': sb.Append(@"\t"); break;
			case '\v': sb.Append(@"\v"); break;
			case '\\': sb.Append(@"\\"); break;
			case '\0': sb.Append(@"\0"); break;
			case '\'': sb.Append(@"\'"); break;
			case ' ':
			case '_':
			case '`':
			case '^':
				// ASCII characters we allow directly in the output even though we don't use
				// other Unicode characters of the same category.
				sb.Append(value);
				break;
			case '\ufffd':
				sb.Append($@"\u{(ushort)value:X4}");
				break;
			default:
				switch (char.GetUnicodeCategory(value)) {
				case UnicodeCategory.NonSpacingMark:
				case UnicodeCategory.SpacingCombiningMark:
				case UnicodeCategory.EnclosingMark:
				case UnicodeCategory.LineSeparator:
				case UnicodeCategory.ParagraphSeparator:
				case UnicodeCategory.Control:
				case UnicodeCategory.Format:
				case UnicodeCategory.Surrogate:
				case UnicodeCategory.PrivateUse:
				case UnicodeCategory.ConnectorPunctuation:
				case UnicodeCategory.ModifierSymbol:
				case UnicodeCategory.OtherNotAssigned:
				case UnicodeCategory.SpaceSeparator:
					sb.Append($@"\u{(ushort)value:X4}");
					break;
				default:
					sb.Append(value);
					break;
				}
				break;
			}
			sb.Append('\'');
			return sb.ToString();
		}

		public static string ToString(string? s, bool canHaveNull) {
			if (s is null)
				return canHaveNull ? "null" : string.Empty;
			var sb = new StringBuilder(s.Length + 10);
			sb.Append('"');
			foreach (var c in s) {
				switch (c) {
				case '\a': sb.Append(@"\a"); break;
				case '\b': sb.Append(@"\b"); break;
				case '\f': sb.Append(@"\f"); break;
				case '\n': sb.Append(@"\n"); break;
				case '\r': sb.Append(@"\r"); break;
				case '\t': sb.Append(@"\t"); break;
				case '\v': sb.Append(@"\v"); break;
				case '\\': sb.Append(@"\\"); break;
				case '\0': sb.Append(@"\0"); break;
				case '"':  sb.Append("\\\""); break;
				case ' ':
				case '_':
				case '`':
				case '^':
					// ASCII characters we allow directly in the output even though we don't use
					// other Unicode characters of the same category.
					sb.Append(c);
					break;
				case '\ufffd':
					sb.Append($@"\u{(ushort)c:X4}");
					break;
				default:
					switch (char.GetUnicodeCategory(c)) {
					case UnicodeCategory.NonSpacingMark:
					case UnicodeCategory.SpacingCombiningMark:
					case UnicodeCategory.EnclosingMark:
					case UnicodeCategory.LineSeparator:
					case UnicodeCategory.ParagraphSeparator:
					case UnicodeCategory.Control:
					case UnicodeCategory.Format:
					case UnicodeCategory.Surrogate:
					case UnicodeCategory.PrivateUse:
					case UnicodeCategory.ConnectorPunctuation:
					case UnicodeCategory.ModifierSymbol:
					case UnicodeCategory.OtherNotAssigned:
					case UnicodeCategory.SpaceSeparator:
						sb.Append($@"\u{(ushort)c:X4}");
						break;
					default:
						sb.Append(c);
						break;
					}
					break;
				}
			}
			sb.Append('"');
			return sb.ToString();
		}

		static string? TryParseUnsigned(string s, ulong min, ulong max, out ulong value) {
			value = 0;
			bool isValid;
			s = s.Trim();
			s = s.Replace(digitSeparator, string.Empty);
			if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ||
				s.StartsWith("&H", StringComparison.OrdinalIgnoreCase)) {
				var s2 = s.Substring(2);
				isValid = s2.Trim() == s2 && ulong.TryParse(s2, NumberStyles.HexNumber, null, out value);
			}
			else
				isValid = ulong.TryParse(s, NumberStyles.Integer, null, out value);
			if (!isValid) {
				if (s.StartsWith("-", StringComparison.OrdinalIgnoreCase))
					return SimpleTypeConverterResources.InvalidUnsignedInteger1;
				return SimpleTypeConverterResources.InvalidUnsignedInteger2;
			}
			if (value < min || value > max) {
				if (min == 0)
					return string.Format(SimpleTypeConverterResources.InvalidUnsignedInteger3, min, max);
				return string.Format(SimpleTypeConverterResources.InvalidUnsignedInteger4, min, max);
			}

			return null;
		}

		static ulong ParseUnsigned(string s, ulong min, ulong max, out string? error) {
			error = TryParseUnsigned(s, min, max, out ulong value);
			if (error is not null)
				return 0;
			return value;
		}

		public static float ParseSingle(string s, out string? error) {
			if (float.TryParse(s, out float value)) {
				error = null;
				return value;
			}
			error = SimpleTypeConverterResources.InvalidSingle;
			return 0;
		}

		public static double ParseDouble(string s, out string? error) {
			if (double.TryParse(s, out double value)) {
				error = null;
				return value;
			}
			error = SimpleTypeConverterResources.InvalidDouble;
			return 0;
		}

		public static decimal ParseDecimal(string s, out string? error) {
			if (decimal.TryParse(s, out decimal value)) {
				error = null;
				return value;
			}
			error = SimpleTypeConverterResources.InvalidDecimal;
			return 0;
		}

		public static DateTime ParseDateTime(string s, out string? error) {
			if (DateTime.TryParse(s, out var value)) {
				error = null;
				return value;
			}
			error = SimpleTypeConverterResources.InvalidDateTime;
			return DateTime.MinValue;
		}

		public static TimeSpan ParseTimeSpan(string s, out string? error) {
			if (TimeSpan.TryParse(s, out var value)) {
				error = null;
				return value;
			}
			error = SimpleTypeConverterResources.InvalidTimeSpan;
			return TimeSpan.Zero;
		}

		public static bool ParseBoolean(string s, out string? error) {
			if (bool.TryParse(s, out bool value)) {
				error = null;
				return value;
			}
			error = SimpleTypeConverterResources.InvalidBoolean;
			return false;
		}

		public static char ParseChar(string s, out string? error) {
			int index = 0;
			char c = ParseChar(s, ref index, out error);
			if (error is not null)
				return (char)0;
			SkipSpaces(s, ref index);
			if (index != s.Length)
				return SetParseCharError(out error);
			return c;
		}

		static char SetParseCharError(out string? error) {
			error = SimpleTypeConverterResources.InvalidChar;
			return (char)0;
		}

		static char ParseChar(string s, ref int index, out string? error) {
			SkipSpaces(s, ref index);
			if (index >= s.Length || s[index] != '\'')
				return SetParseCharError(out error);

			index++;
			if (index >= s.Length)
				return SetParseCharError(out error);
			char c = s[index++];
			if (c == '\\') {
				if (index >= s.Length)
					return SetParseCharError(out error);
				c = s[index++];
				switch (c) {
				case 'a': c = '\a'; break;
				case 'b': c = '\b'; break;
				case 'f': c = '\f'; break;
				case 'n': c = '\n'; break;
				case 'r': c = '\r'; break;
				case 't': c = '\t'; break;
				case 'v': c = '\v'; break;
				case '\\':c = '\\'; break;
				case '0': c = '\0'; break;
				case '"': c = '"'; break;
				case '\'':c = '\''; break;
				case 'x':
				case 'u':
					if (index >= s.Length)
						return SetParseCharError(out error);
					int ch = ParseHex(s, ref index, c == 'x' ? -1 : 4, out char _);
					if (ch < 0)
						return SetParseCharError(out error);
					c = (char)ch;
					break;

				default:
					error = string.Format(SimpleTypeConverterResources.InvalidEscapeSequence, c);
					return (char)0;
				}
			}
			if (index >= s.Length)
				return SetParseCharError(out error);
			if (s[index] != '\'')
				return SetParseCharError(out error);
			index++;

			error = null;
			return c;
		}

		public static string? ParseString(string s, bool canHaveNull, out string? error) {
			int index = 0;
			var res = ParseString(s, canHaveNull, ref index, out error);
			if (error is not null)
				return null;
			SkipSpaces(s, ref index);
			if (index != s.Length)
				return SetParseStringError(canHaveNull, out error);
			return res;
		}

		static string? SetParseStringError(bool canHaveNull, out string? error) {
			error = canHaveNull ?
				SimpleTypeConverterResources.InvalidString1 :
				SimpleTypeConverterResources.InvalidString2;
			return null;
		}

		static string? ParseString(string s, bool canHaveNull, ref int index, out string? error) {
			SkipSpaces(s, ref index);
			if (canHaveNull && s.Substring(index).StartsWith("null", StringComparison.Ordinal)) {
				index += 4;
				error = null;
				return null;
			}
			if (index + 2 > s.Length || s[index] != '"')
				return SetParseStringError(canHaveNull, out error);
			var sb = new StringBuilder(s.Length - index - 2);
			while (true) {
				index++;
				if (index >= s.Length)
					return SetParseStringError(canHaveNull, out error);
				char c = s[index];
				if (c == '"') {
					index++;
					break;
				}
				if (c == '\\') {
					index++;
					if (index >= s.Length)
						return SetParseStringError(canHaveNull, out error);
					c = s[index];
					switch (c) {
					case 'a': sb.Append('\a'); break;
					case 'b': sb.Append('\b'); break;
					case 'f': sb.Append('\f'); break;
					case 'n': sb.Append('\n'); break;
					case 'r': sb.Append('\r'); break;
					case 't': sb.Append('\t'); break;
					case 'v': sb.Append('\v'); break;
					case '\\':sb.Append('\\'); break;
					case '0': sb.Append('\0'); break;
					case '"': sb.Append('"'); break;
					case '\'':sb.Append('\''); break;
					case 'x':
					case 'u':
					case 'U':
						index++;
						if (index >= s.Length)
							return SetParseStringError(canHaveNull, out error);
						int ch = ParseHex(s, ref index, c == 'x' ? -1 : c == 'u' ? 4 : 8, out char surrogate);
						if (ch < 0)
							return SetParseStringError(canHaveNull, out error);
						if (c == 'U' && surrogate != 0)
							sb.Append(surrogate);
						sb.Append((char)ch);
						index--;
						break;

					default:
						error = string.Format(SimpleTypeConverterResources.InvalidEscapeSequence2, c);
						return null;
					}
				}
				else
					sb.Append(c);
			}

			error = null;
			return sb.ToString();
		}

		static void SkipSpaces(string s, ref int index) {
			while (index < s.Length && char.IsWhiteSpace(s[index]))
				index++;
		}

		static int ParseHex(string s, ref int index, int hexChars, out char surrogate) {
			surrogate = (char)0;
			if (index >= s.Length)
				return -1;
			int val = 0;
			int i;
			int max = hexChars < 0 ? 4 : hexChars;
			for (i = 0; i < max; i++, index++) {
				if (index >= s.Length)
					break;
				int v = TryParseHexChar(s[index]);
				if (v < 0)
					break;
				val = (val << 4) | v;
			}
			if (hexChars >= 0 && hexChars != i)
				return -1;
			else if (hexChars < 0 && i == 0)
				return -1;
			if (hexChars == 8) {
				if (val >= 0x00110000)
					return -1;
				if (val >= 0x00010000) {
					val -= 0x00010000;
					surrogate = (char)(0xD800 + (val >> 10));
					val = 0xDC00 + (val & 0x3FF);
				}
			}
			return val;
		}

		public static byte ParseByte(string s, byte min, byte max, out string? error) => (byte)ParseUnsigned(s, min, max, out error);

		public static ushort ParseUInt16(string s, ushort min, ushort max, out string? error) => (ushort)ParseUnsigned(s, min, max, out error);

		public static uint ParseUInt32(string s, uint min, uint max, out string? error) => (uint)ParseUnsigned(s, min, max, out error);

		public static ulong ParseUInt64(string s, ulong min, ulong max, out string? error) => ParseUnsigned(s, min, max, out error);

		static string? TryParseSigned(string s, long min, long max, object minObject, out long value) {
			value = 0;
			bool isValid;
			s = s.Trim();
			s = s.Replace(digitSeparator, string.Empty);
			bool isSigned = s.StartsWith("-", StringComparison.OrdinalIgnoreCase);
			if (isSigned)
				s = s.Substring(1);
			ulong value2 = 0;
			if (s.Trim() != s)
				isValid = false;
			else if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ||
					 s.StartsWith("&H", StringComparison.OrdinalIgnoreCase)) {
				var s2 = s.Substring(2);
				isValid = s2.Trim() == s2 && ulong.TryParse(s2, NumberStyles.HexNumber, null, out value2);
			}
			else
				isValid = ulong.TryParse(s, NumberStyles.Integer, null, out value2);
			if (!isValid)
				return SimpleTypeConverterResources.InvalidInteger1;
			if (isSigned) {
				if (value2 > (ulong)long.MaxValue + 1)
					return SimpleTypeConverterResources.InvalidInteger2;
				value = unchecked(-(long)value2);
			}
			else {
				if (value2 > (ulong)long.MaxValue)
					return SimpleTypeConverterResources.InvalidInteger3;
				value = (long)value2;
			}
			if (value < min || value > max) {
				if (min == 0)
					return string.Format(SimpleTypeConverterResources.InvalidInteger4, min, max);
				return string.Format(SimpleTypeConverterResources.InvalidInteger5, minObject, max, min < 0 ? "-" : string.Empty);
			}

			return null;
		}

		static long ParseSigned(string s, long min, long max, object minObject, out string? error) {
			error = TryParseSigned(s, min, max, minObject, out long value);
			if (error is not null)
				return 0;
			return value;
		}

		public static sbyte ParseSByte(string s, sbyte min, sbyte max, out string? error) => (sbyte)ParseSigned(s, min, max, min, out error);

		public static short ParseInt16(string s, short min, short max, out string? error) => (short)ParseSigned(s, min, max, min, out error);

		public static int ParseInt32(string s, int min, int max, out string? error) => (int)ParseSigned(s, min, max, min, out error);

		public static long ParseInt64(string s, long min, long max, out string? error) => (long)ParseSigned(s, min, max, min, out error);

		static string ToString<T>(IList<T>? list, Func<T, string> toString) {
			if (list is null)
				return string.Empty;
			var sb = new StringBuilder();
			for (int i = 0; i < list.Count; i++) {
				if (i != 0)
					sb.Append(", ");
				sb.Append(toString(list[i]));
			}
			return sb.ToString();
		}

		public static string ToString(IList<bool> values) => ToString(values, ToString);

		public static string ToString(IList<char> values) => ToString(values, ToString);

		public static string ToString(IList<byte> values, byte min, byte max, bool? useDecimal) => ToString(values, v => ToString(v, min, max, useDecimal));

		public static string ToString(IList<ushort> values, ushort min, ushort max, bool? useDecimal) => ToString(values, v => ToString(v, min, max, useDecimal));

		public static string ToString(IList<uint> values, uint min, uint max, bool? useDecimal) => ToString(values, v => ToString(v, min, max, useDecimal));

		public static string ToString(IList<ulong> values, ulong min, ulong max, bool? useDecimal) => ToString(values, v => ToString(v, min, max, useDecimal));

		public static string ToString(IList<sbyte> values, sbyte min, sbyte max, bool? useDecimal) => ToString(values, v => ToString(v, min, max, useDecimal));

		public static string ToString(IList<short> values, short min, short max, bool? useDecimal) => ToString(values, v => ToString(v, min, max, useDecimal));

		public static string ToString(IList<int> values, int min, int max, bool? useDecimal) => ToString(values, v => ToString(v, min, max, useDecimal));

		public static string ToString(IList<long> values, long min, long max, bool? useDecimal) => ToString(values, v => ToString(v, min, max, useDecimal));

		public static string ToString(IList<float> values) => ToString(values, ToString);

		public static string ToString(IList<double> values) => ToString(values, ToString);

		public static string ToString(IList<string> values, bool canHaveNull) => ToString(values, v => ToString(v, canHaveNull));

		static T[]? ParseList<T>(string s, out string? error, Func<string, (T value, string? error)> parseValue) {
			var list = new List<T>();

			s = s.Trim();
			if (s == string.Empty) {
				error = null;
				return list.ToArray();
			}

			foreach (var elem in s.Split(',')) {
				var value = elem.Trim();
				if (value == string.Empty) {
					error = SimpleTypeConverterResources.InvalidListValue;
					return null;
				}
				var res = parseValue(value);
				if (res.error is not null) {
					error = res.error;
					return null;
				}
				list.Add(res.value);
			}

			error = null;
			return list.ToArray();
		}

		delegate T ParseListCallBack<out T, in U>(U data, string s, ref int index, out string? error);

		static T[]? ParseList<T, U>(string s, out string? error, ParseListCallBack<T, U> parseValue, U data) {
			var list = new List<T>();

			if (s.Trim() == string.Empty) {
				error = null;
				return list.ToArray();
			}

			int index = 0;
			while (true) {
				int oldIndex = index;
				list.Add(parseValue(data, s, ref index, out error));
				if (error is not null)
					return null;
				Debug.Assert(oldIndex < index);
				if (oldIndex >= index)
					throw new InvalidOperationException();
				SkipSpaces(s, ref index);
				if (index >= s.Length)
					break;
				if (s[index] != ',') {
					error = SimpleTypeConverterResources.InvalidListValue2;
					return null;
				}
				index++;
			}

			return list.ToArray();
		}

		public static bool[]? ParseBooleanList(string s, out string? error) => ParseList(s, out error, v => { var res = ParseBoolean(v, out var err); return (res, err); });

		public static char[]? ParseCharList(string s, out string? error) => ParseList(s, out error, ParseCharPart, 0);
		static char ParseCharPart(int data, string s, ref int index, out string? error) => ParseChar(s, ref index, out error);

		public static byte[]? ParseByteList(string s, byte min, byte max, out string? error) => ParseList(s, out error, v => { var res = ParseByte(v, min, max, out var err); return (res, err); });

		public static ushort[]? ParseUInt16List(string s, ushort min, ushort max, out string? error) => ParseList(s, out error, v => { var res = ParseUInt16(v, min, max, out var err); return (res, err); });

		public static uint[]? ParseUInt32List(string s, uint min, uint max, out string? error) => ParseList(s, out error, v => { var res = ParseUInt32(v, min, max, out var err); return (res, err); });

		public static ulong[]? ParseUInt64List(string s, ulong min, ulong max, out string? error) => ParseList(s, out error, v => { var res = ParseUInt64(v, min, max, out var err); return (res, err); });

		public static sbyte[]? ParseSByteList(string s, sbyte min, sbyte max, out string? error) => ParseList(s, out error, v => { var res = ParseSByte(v, min, max, out var err); return (res, err); });

		public static short[]? ParseInt16List(string s, short min, short max, out string? error) => ParseList(s, out error, v => { var res = ParseInt16(v, min, max, out var err); return (res, err); });

		public static int[]? ParseInt32List(string s, int min, int max, out string? error) => ParseList(s, out error, v => { var res = ParseInt32(v, min, max, out var err); return (res, err); });

		public static long[]? ParseInt64List(string s, long min, long max, out string? error) => ParseList(s, out error, v => { var res = ParseInt64(v, min, max, out var err); return (res, err); });

		public static float[]? ParseSingleList(string s, out string? error) => ParseList(s, out error, v => { var res = ParseSingle(v, out var err); return (res, err); });

		public static double[]? ParseDoubleList(string s, out string? error) => ParseList(s, out error, v => { var res = ParseDouble(v, out var err); return (res, err); });

		public static string?[]? ParseStringList(string s, bool canHaveNull, out string? error) => ParseList(s, out error, ParseStringPart, canHaveNull);
		static string? ParseStringPart(bool canHaveNull, string s, ref int index, out string? error) => ParseString(s, canHaveNull, ref index, out error);
	}

    public static class GacInfo
    {
        public static bool IsGacPath(string filename)
        {
            if (string.IsNullOrEmpty(filename))
                return false;
            try
            {
                var full = Path.GetFullPath(filename);
                if (!File.Exists(full))
                    return false;
                var dir = Path.GetDirectoryName(full);
                while (!string.IsNullOrEmpty(dir))
                {
                    var name = Path.GetFileName(dir);
                    if (string.Equals(name, "gac", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(name, "gac_msil", StringComparison.OrdinalIgnoreCase))
                        return true;
                    if (full.Contains("/mono/gac/", StringComparison.OrdinalIgnoreCase) ||
                        full.Contains("\\assembly\\gac_", StringComparison.OrdinalIgnoreCase) ||
                        full.Contains("/windows/assembly/gac", StringComparison.OrdinalIgnoreCase))
                        return true;
                    dir = Path.GetDirectoryName(dir);
                }
            }
            catch (Exception) { }
            return false;
        }
    }
}
