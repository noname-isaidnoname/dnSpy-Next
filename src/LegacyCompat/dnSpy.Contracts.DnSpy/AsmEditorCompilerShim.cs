// GPLv3-compatible classic dnSpy AsmEditor.Compiler contracts (subset adapted from dnSpy,
// Copyright (C) 2014-2019 de4dot@gmail.com). Classic .x.dll extensions bind to these types.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using dnlib.DotNet;
using dnSpy.Contracts.Images;
using dnSpy.Contracts.Text.Editor;

namespace dnSpy.Contracts.AsmEditor.Compiler
{
    public enum CompilationKind
    {
        EditAssembly,
        EditMethod,
        AddClass,
        EditClass,
        AddMembers,
    }

    public enum CompilerDiagnosticSeverity
    {
        Hidden,
        Info,
        Warning,
        Error,
    }

    public enum DebugFileFormat
    {
        None,
        Pdb,
        PortablePdb,
        Embedded,
    }

    public enum NewTypeAccessibility
    {
        Public,
        Internal,
        Protected,
        ProtectedInternal,
        Private,
    }

    public enum NewTypeKind
    {
        Class,
        Struct,
        Interface,
        Enum,
        Delegate,
    }

    public enum TargetPlatform
    {
        AnyCpu,
        X86,
        X64,
        Itanium,
        AnyCpu32BitPreferred,
        Arm,
        Arm64,
    }

    public readonly struct CompilationResult
    {
        public bool Success => RawFile is not null;
        public byte[]? RawFile { get; }
        public DebugFileResult DebugFile { get; }
        public CompilerDiagnostic[] Diagnostics { get; }

        public CompilationResult(byte[] rawFile, DebugFileResult? debugFile = null, CompilerDiagnostic[]? diagnostics = null)
        {
            RawFile = rawFile ?? throw new ArgumentNullException(nameof(rawFile));
            DebugFile = debugFile ?? new DebugFileResult();
            Diagnostics = diagnostics ?? Array.Empty<CompilerDiagnostic>();
        }

        public CompilationResult(CompilerDiagnostic[] diagnostics)
        {
            if (diagnostics is null)
                throw new ArgumentNullException(nameof(diagnostics));
            RawFile = null;
            DebugFile = new DebugFileResult();
            Diagnostics = diagnostics;
        }
    }

    public sealed class CompilerDiagnostic
    {
        public CompilerDiagnosticSeverity Severity { get; }
        public string Description { get; }
        public string Id { get; }
        public string? HelpUri { get; }
        public string? Filename { get; }
        public LineLocationSpan? LineLocationSpan { get; }

        public CompilerDiagnostic(CompilerDiagnosticSeverity severity, string description, string id, string? helpUri, string? filename, LineLocationSpan? lineLocationSpan)
        {
            Severity = severity;
            Description = description ?? string.Empty;
            Id = id ?? string.Empty;
            HelpUri = helpUri;
            Filename = filename;
            LineLocationSpan = lineLocationSpan;
        }

        public override string ToString()
        {
            var sb = new StringBuilder();
            sb.Append(Filename ?? "???");
            if (LineLocationSpan is not null)
                sb.Append(LineLocationSpan.Value.StartLinePosition.ToString());
            sb.Append(": ");
            switch (Severity)
            {
                case CompilerDiagnosticSeverity.Hidden: sb.Append("hidden"); break;
                case CompilerDiagnosticSeverity.Info: sb.Append("info"); break;
                case CompilerDiagnosticSeverity.Warning: sb.Append("warning"); break;
                case CompilerDiagnosticSeverity.Error: sb.Append("error"); break;
                default: sb.Append("???"); break;
            }
            sb.Append(' ');
            sb.Append(Id);
            sb.Append(": ");
            sb.Append(Description);
            return sb.ToString();
        }
    }

    public readonly struct CompilerDocumentInfo
    {
        public string Code { get; }
        public string Name { get; }
        public CompilerDocumentInfo(string code, string name)
        {
            Code = code ?? throw new ArgumentNullException(nameof(code));
            Name = name ?? throw new ArgumentNullException(nameof(name));
        }
    }

    public unsafe readonly struct CompilerMetadataReference
    {
        public void* Data { get; }
        public int Size { get; }
        public IAssembly? Assembly { get; }
        public string? Filename { get; }
        public bool IsAssemblyReference { get; }

        CompilerMetadataReference(void* data, int size, IAssembly? assembly, string? filename, bool isAssemblyReference)
        {
            if (data is null)
                throw new ArgumentNullException(nameof(data));
            if (size <= 0)
                throw new ArgumentOutOfRangeException(nameof(size));
            Data = data;
            Size = size;
            Assembly = assembly;
            Filename = filename;
            IsAssemblyReference = isAssemblyReference;
        }

        public static CompilerMetadataReference CreateAssemblyReference(void* data, int size, IAssembly? assembly, string? filename = null) =>
            new CompilerMetadataReference(data, size, assembly, filename, true);

        public static CompilerMetadataReference CreateModuleReference(void* data, int size, IAssembly? assembly, string? filename = null) =>
            new CompilerMetadataReference(data, size, assembly, filename, false);
    }

    public readonly struct CompilerProjectInfo
    {
        public string AssemblyName { get; }
        public byte[]? PublicKey { get; }
        public CompilerMetadataReference[] AssemblyReferences { get; }
        public IAssemblyReferenceResolver AssemblyReferenceResolver { get; }
        public TargetPlatform Platform { get; }

        public CompilerProjectInfo(string assemblyName, byte[]? publicKey, CompilerMetadataReference[] assemblyReferences, IAssemblyReferenceResolver assemblyReferenceResolver, TargetPlatform platform)
        {
            AssemblyName = assemblyName ?? throw new ArgumentNullException(nameof(assemblyName));
            PublicKey = publicKey;
            AssemblyReferences = assemblyReferences ?? throw new ArgumentNullException(nameof(assemblyReferences));
            AssemblyReferenceResolver = assemblyReferenceResolver ?? throw new ArgumentNullException(nameof(assemblyReferenceResolver));
            Platform = platform;
        }
    }

    public readonly struct DebugFileResult
    {
        public byte[]? RawFile { get; }
        public DebugFileFormat Format { get; }
        public DebugFileResult(DebugFileFormat format, byte[]? rawFile)
        {
            Format = format;
            RawFile = rawFile;
        }
    }

    public interface IAssemblyReferenceResolver
    {
        CompilerMetadataReference? Resolve(IAssembly asmRef);
    }

    public interface ICodeDocument : IDisposable
    {
        string Name { get; }
        IDsWpfTextView TextView { get; }
        IDsWpfTextViewHost TextViewHost { get; }
    }

    public interface ILanguageCompiler : IDisposable
    {
        string FileExtension { get; }
        IEnumerable<string> GetRequiredAssemblyReferences(ModuleDef editedModule);
        void InitializeProject(CompilerProjectInfo projectInfo);
        Task<CompilationResult> CompileAsync(CancellationToken cancellationToken);
        ICodeDocument[] AddDocuments(CompilerDocumentInfo[] documents);
        bool AddMetadataReferences(CompilerMetadataReference[] metadataReferences);
        string CreateNewTypeCode(NewTypeOptions options);
    }

    public interface ILanguageCompilerProvider
    {
        double Order { get; }
        ImageReference? Icon { get; }
        Guid Language { get; }
        bool CanCompile(CompilationKind kind);
        ILanguageCompiler Create(CompilationKind kind);
    }

    public readonly struct LineLocation
    {
        public int Line { get; }
        public int Character { get; }
        public LineLocation(int line, int character)
        {
            if (line < 0)
                throw new ArgumentOutOfRangeException(nameof(line));
            if (character < 0)
                throw new ArgumentOutOfRangeException(nameof(character));
            Line = line;
            Character = character;
        }
        public override string ToString() => "(" + (Line + 1).ToString() + "," + (Character + 1).ToString() + ")";
    }

    public readonly struct LineLocationSpan
    {
        public LineLocation StartLinePosition { get; }
        public LineLocation EndLinePosition { get; }
        public LineLocationSpan(LineLocation startLinePosition, LineLocation endLinePosition)
        {
            StartLinePosition = startLinePosition;
            EndLinePosition = endLinePosition;
        }
        public override string ToString() => StartLinePosition.ToString() + "-" + EndLinePosition.ToString();
    }

    public sealed class NewTypeOptions
    {
        public string Name { get; set; } = string.Empty;
        public string Namespace { get; set; } = string.Empty;
        public NewTypeKind Kind { get; set; }
        public NewTypeAccessibility Accessibility { get; set; }
        public string BaseType { get; set; } = string.Empty;
        public bool IsSealed { get; set; }
        public bool IsStatic { get; set; }
        public bool IsAbstract { get; set; }
        public bool IsPartial { get; set; }
    }
}
