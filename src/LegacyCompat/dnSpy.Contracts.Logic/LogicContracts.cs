// GPLv3-compatible classic dnSpy contracts (subset adapted from dnSpy, Copyright (C) 2014-2019 de4dot@gmail.com).
// Only the members needed by classic extensions and the reflection-based compatibility host are kept;
// old binaries implementing these interfaces still satisfy this subset.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using dnlib.DotNet;

namespace dnSpy.Contracts.Text
{
    public enum TextColor
    {
        Text, Operator, Punctuation, Number, Comment, Keyword, String, VerbatimString, Char,
        Namespace, Type, SealedType, StaticType, Delegate, Enum, Interface, ValueType, Module,
        TypeGenericParameter, MethodGenericParameter, InstanceMethod, StaticMethod, ExtensionMethod,
        InstanceField, EnumField, LiteralField, StaticField, InstanceEvent, StaticEvent,
        InstanceProperty, StaticProperty, Local, Parameter, PreprocessorKeyword, PreprocessorText,
        Label, OpCode, ILDirective, ILModule, ExcludedCode,
        XmlDocCommentAttributeName, XmlDocCommentAttributeQuotes, XmlDocCommentAttributeValue,
        XmlDocCommentCDataSection, XmlDocCommentComment, XmlDocCommentDelimiter,
        XmlDocCommentEntityReference, XmlDocCommentName, XmlDocCommentProcessingInstruction,
        XmlDocCommentText, XmlLiteralAttributeName, XmlLiteralAttributeQuotes,
        XmlLiteralAttributeValue, XmlLiteralCDataSection, XmlLiteralComment, XmlLiteralDelimiter,
        XmlLiteralEmbeddedExpression, XmlLiteralEntityReference, XmlLiteralName,
        XmlLiteralProcessingInstruction, XmlLiteralText, XmlAttribute, XmlAttributeQuotes,
        XmlAttributeValue, XmlCDataSection, XmlComment, XmlDelimiter, XmlKeyword, XmlName,
        XmlProcessingInstruction, XmlText, XamlAttribute, XamlAttributeQuotes,
        XamlAttributeValue, XamlCDataSection, XamlComment, XamlDelimiter, XamlKeyword,
        XamlMarkupExtensionClass, XamlMarkupExtensionParameterName,
        XamlMarkupExtensionParameterValue, XamlName, XamlProcessingInstruction, XamlText,
        XmlDocToolTipHeader, Assembly, AssemblyExe, AssemblyModule, DirectoryPart,
        FileNameNoExtension, FileExtension, Error, ToStringEval, ReplPrompt1, ReplPrompt2,
        ReplOutputText, ReplScriptOutputText, Black, Blue, Cyan, DarkBlue, Gray, Green,
        Magenta, Red, White, Yellow, Last,
    }

    public static class BoxedTextColor
    {
        public static readonly object Text = TextColor.Text;
        public static readonly object Operator = TextColor.Operator;
        public static readonly object Punctuation = TextColor.Punctuation;
        public static readonly object Number = TextColor.Number;
        public static readonly object Comment = TextColor.Comment;
        public static readonly object Keyword = TextColor.Keyword;
        public static readonly object String = TextColor.String;
        public static readonly object VerbatimString = TextColor.VerbatimString;
        public static readonly object Char = TextColor.Char;
        public static readonly object Namespace = TextColor.Namespace;
        public static readonly object Type = TextColor.Type;
        public static readonly object SealedType = TextColor.SealedType;
        public static readonly object StaticType = TextColor.StaticType;
        public static readonly object Delegate = TextColor.Delegate;
        public static readonly object Enum = TextColor.Enum;
        public static readonly object Interface = TextColor.Interface;
        public static readonly object ValueType = TextColor.ValueType;
        public static readonly object Module = TextColor.Module;
        public static readonly object InstanceMethod = TextColor.InstanceMethod;
        public static readonly object StaticMethod = TextColor.StaticMethod;
        public static readonly object ExtensionMethod = TextColor.ExtensionMethod;
        public static readonly object InstanceField = TextColor.InstanceField;
        public static readonly object EnumField = TextColor.EnumField;
        public static readonly object LiteralField = TextColor.LiteralField;
        public static readonly object StaticField = TextColor.StaticField;
        public static readonly object InstanceEvent = TextColor.InstanceEvent;
        public static readonly object StaticEvent = TextColor.StaticEvent;
        public static readonly object InstanceProperty = TextColor.InstanceProperty;
        public static readonly object StaticProperty = TextColor.StaticProperty;
        public static readonly object Local = TextColor.Local;
        public static readonly object Parameter = TextColor.Parameter;
        public static readonly object PreprocessorKeyword = TextColor.PreprocessorKeyword;
        public static readonly object PreprocessorText = TextColor.PreprocessorText;
        public static readonly object Label = TextColor.Label;
        public static readonly object Assembly = TextColor.Assembly;
        public static readonly object AssemblyExe = TextColor.AssemblyExe;
        public static readonly object AssemblyModule = TextColor.AssemblyModule;
        public static readonly object Error = TextColor.Error;
        public static readonly object Black = TextColor.Black;
        public static readonly object Blue = TextColor.Blue;
        public static readonly object Cyan = TextColor.Cyan;
        public static readonly object DarkBlue = TextColor.DarkBlue;
        public static readonly object Gray = TextColor.Gray;
        public static readonly object Green = TextColor.Green;
        public static readonly object Magenta = TextColor.Magenta;
        public static readonly object Red = TextColor.Red;
        public static readonly object White = TextColor.White;
        public static readonly object Yellow = TextColor.Yellow;
    }

    public interface ITextColorWriter
    {
        void Write(object color, string? text);
        void Write(TextColor color, string? text);
    }

    public static class TextColorWriterExtensions
    {
        public static void Write(this ITextColorWriter writer, string? text) => writer.Write(BoxedTextColor.Text, text);
        public static void WriteLine(this ITextColorWriter writer, string? text) { writer.Write(BoxedTextColor.Text, text); writer.Write(BoxedTextColor.Text, Environment.NewLine); }
        public static void WriteLine(this ITextColorWriter writer) => writer.Write(BoxedTextColor.Text, Environment.NewLine);
    }

    public sealed class StringBuilderTextColorOutput : ITextColorWriter, System.Text.ITextWriter
    {
        private readonly System.Text.StringBuilder _sb = new();
        public void Write(object color, string? text) => _sb.Append(text);
        public void Write(TextColor color, string? text) => _sb.Append(text);
        public override string ToString() => _sb.ToString();
    }
}

namespace System.Text
{
    // marker interface used only by some classic helpers; intentionally minimal
    public interface ITextWriter { }
}

namespace dnSpy.Contracts.MVVM
{
    public abstract class ViewModelBase : INotifyPropertyChanged, IDataErrorInfo
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string propName = "") => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
        protected void OnPropertyChanged(PropertyChangedEventArgs e) => PropertyChanged?.Invoke(this, e);
        string IDataErrorInfo.Error => throw new NotImplementedException();
        string IDataErrorInfo.this[string columnName] => Verify(columnName) ?? string.Empty;
        public virtual bool HasError => false;
        protected virtual string? Verify(string columnName) => string.Empty;
        protected void HasErrorUpdated() => OnPropertyChanged(nameof(HasError));
    }
}

namespace dnSpy.Contracts.Decompiler
{
    public interface IDecompilerProvider
    {
        IEnumerable<IDecompiler> Create();
    }

    public interface IDecompilerOption
    {
        Guid Guid { get; }
        string? Name { get; }
        string? Description { get; }
        Type Type { get; }
        object Value { get; set; }
    }

    public abstract class DecompilerSettingsBase
    {
        public abstract DecompilerSettingsBase Clone();
        public abstract int Version { get; }
        public abstract event EventHandler? VersionChanged;
        public abstract IEnumerable<IDecompilerOption> Options { get; }
        public IDecompilerOption? TryGetOption(Guid guid)
        {
            foreach (var option in Options)
                if (option.Guid == guid)
                    return option;
            return null;
        }
        public IDecompilerOption? TryGetOption(string name)
        {
            foreach (var option in Options)
                if (string.Equals(option.Name, name, StringComparison.Ordinal))
                    return option;
            return null;
        }
        public bool GetBoolean(Guid guid) => TryGetOption(guid)?.Value as bool? ?? false;
        public bool GetBoolean(string name) => TryGetOption(name)?.Value as bool? ?? false;
    }

    public abstract class MetadataTextColorProvider
    {
        public virtual object GetColor(TypeDef? type) => type is null ? dnSpy.Contracts.Text.BoxedTextColor.Text : dnSpy.Contracts.Text.BoxedTextColor.Type;
        public virtual object GetColor(TypeRef? type) => type is null ? dnSpy.Contracts.Text.BoxedTextColor.Text : dnSpy.Contracts.Text.BoxedTextColor.Type;
    }

    [Flags]
    public enum DecompilerReferenceFlags
    {
        None = 0,
        IsLocal = 1,
        IsDefinition = 2,
        Hidden = 4,
        NoFollow = 8,
    }

    public interface IDecompilerOutput
    {
        int Length { get; }
        int NextPosition { get; }
        void IncreaseIndent();
        void DecreaseIndent();
        void WriteLine();
        void Write(string text, object color);
        void Write(string text, int index, int length, object color);
        void Write(string text, object? reference, DecompilerReferenceFlags flags, object color);
        void Write(string text, int index, int length, object? reference, DecompilerReferenceFlags flags, object color);
        void AddCustomData<TData>(string id, TData data);
        bool UsesCustomData { get; }
    }

    public class DecompilationContext
    {
        public System.Threading.CancellationToken CancellationToken { get; set; } = System.Threading.CancellationToken.None;
        public Func<MethodDef, bool> IsBodyModified { get; set; } = _ => false;
        public Func<IDisposable>? GetDisableAssemblyLoad { get; set; }
        public bool CalculateILSpans { get; set; }
        public bool AsyncMethodBodyDecompilation { get; set; }
        private readonly Dictionary<Type, object> _cache = new();
        public T GetOrCreate<T>() where T : class, new()
        {
            lock (_cache)
            {
                if (_cache.TryGetValue(typeof(T), out var obj))
                    return (T)obj;
                var res = new T();
                _cache[typeof(T)] = res;
                return res;
            }
        }
        public T GetOrCreate<T>(Func<T> creator) where T : class
        {
            lock (_cache)
            {
                if (_cache.TryGetValue(typeof(T), out var obj))
                    return (T)obj;
                var res = creator();
                _cache[typeof(T)] = res;
                return res;
            }
        }
    }

    [Flags]
    public enum FormatterOptions
    {
        ShowModuleNames = 0x1,
        ShowParameterTypes = 0x2,
        ShowParameterNames = 0x4,
        ShowDeclaringTypes = 0x8,
        ShowReturnTypes = 0x10,
        ShowFieldTypes = 0x20,
        ShowNamespaces = 0x40,
        ShowIntrinsicTypeKeywords = 0x80,
        UseDecimal = 0x100,
        ShowTokens = 0x200,
        ShowArrayValueSizes = 0x400,
        ShowFieldLiteralValues = 0x800,
        ShowParameterLiteralValues = 0x1000,
        DigitSeparators = 0x2000,
        Default = ShowParameterTypes | ShowParameterNames | ShowDeclaringTypes | ShowReturnTypes |
                  ShowFieldTypes | ShowIntrinsicTypeKeywords | ShowFieldLiteralValues,
    }

    public interface IDecompiler
    {
        DecompilerSettingsBase Settings { get; }
        MetadataTextColorProvider MetadataTextColorProvider { get; }
        string ContentTypeString { get; }
        string GenericNameUI { get; }
        string UniqueNameUI { get; }
        double OrderUI { get; }
        Guid GenericGuid { get; }
        Guid UniqueGuid { get; }
        string FileExtension { get; }
        string? ProjectFileExtension { get; }
        void WriteName(dnSpy.Contracts.Text.ITextColorWriter output, TypeDef type);
        void WriteName(dnSpy.Contracts.Text.ITextColorWriter output, PropertyDef property, bool? isIndexer);
        void WriteType(dnSpy.Contracts.Text.ITextColorWriter output, ITypeDefOrRef? type, bool includeNamespace, IHasCustomAttribute? customAttributeProvider = null);
        void Decompile(MethodDef method, IDecompilerOutput output, DecompilationContext ctx);
        void Decompile(PropertyDef property, IDecompilerOutput output, DecompilationContext ctx);
        void Decompile(FieldDef field, IDecompilerOutput output, DecompilationContext ctx);
        void Decompile(EventDef ev, IDecompilerOutput output, DecompilationContext ctx);
        void Decompile(TypeDef type, IDecompilerOutput output, DecompilationContext ctx);
        void DecompileNamespace(string @namespace, IEnumerable<TypeDef> types, IDecompilerOutput output, DecompilationContext ctx);
        void Decompile(AssemblyDef asm, IDecompilerOutput output, DecompilationContext ctx);
        void Decompile(ModuleDef mod, IDecompilerOutput output, DecompilationContext ctx);
        void WriteToolTip(dnSpy.Contracts.Text.ITextColorWriter output, IMemberRef member, IHasCustomAttribute? typeAttributes);
        void WriteNamespaceToolTip(dnSpy.Contracts.Text.ITextColorWriter output, string? @namespace);
        void Write(dnSpy.Contracts.Text.ITextColorWriter output, IMemberRef member, FormatterOptions flags);
        bool ShowMember(IMemberRef member);
    }

    public static class DecompilerConstants
    {
        public static readonly Guid LANGUAGE_IL = new("9EF276FD-3293-42A4-B48A-1D6A69086B3D");
        public static readonly Guid LANGUAGE_IL_ILSPY = new("A4F35508-691F-4BD0-B74D-D5D5D1D0E8E6");
        public static readonly Guid LANGUAGE_CSHARP = new("F5A318D4-4B2A-48D2-AE33-F4D2B1EFF4B0");
        public static readonly Guid LANGUAGE_CSHARP_ILSPY = new("4162DADA-67C3-4DE4-A5F3-6552C8353ECE");
        public static readonly Guid LANGUAGE_VISUALBASIC = new("B6849618-8239-4FBB-8DFF-D45EB023C193");
        public static readonly Guid LANGUAGE_VISUALBASIC_ILSPY = new("BBA40092-76B2-4184-8E81-0F1E3ED14E72");
    }

    public static class DecompilerExtensionMethods
    {
        public static void WriteCommentBegin(this IDecompiler self, IDecompilerOutput output, bool addSpace) => output.Write(addSpace ? "// " : "//", dnSpy.Contracts.Text.BoxedTextColor.Comment);
        public static void WriteCommentEnd(this IDecompiler self, IDecompilerOutput output, bool addSpace) { }
        public static void WriteCommentLine(this IDecompiler self, IDecompilerOutput output, string comment)
        {
            self.WriteCommentBegin(output, true);
            output.Write(comment, dnSpy.Contracts.Text.BoxedTextColor.Comment);
            self.WriteCommentEnd(output, true);
            output.WriteLine();
        }
    }
}
