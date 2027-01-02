// GPLv3-compatible classic dnSpy extra contract shims (subset adapted from dnSpy,
// Copyright (C) 2014-2019 de4dot@gmail.com).
using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Resources;
using System.Text;
using System.Windows;
using System.Windows.Input;
using dnlib.DotNet;
using dnSpy.Contracts.Command;
using dnSpy.Contracts.Decompiler;
using dnSpy.Contracts.Documents;
using dnSpy.Contracts.Documents.Tabs.DocViewer;
using dnSpy.Contracts.Documents.TreeView;
using dnSpy.Contracts.Images;
using dnSpy.Contracts.Menus;
using dnSpy.Contracts.Text;
using dnSpy.Contracts.ToolBars;
using dnSpy.Contracts.TreeView;
using Microsoft.VisualStudio.Text;



using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using dnlib.DotNet;
using dnlib.PE;
using dnSpy.Contracts.Decompiler;
using dnSpy.Contracts.Text;

namespace dnSpy.Contracts.Documents.TreeView {
	public readonly struct NodeFormatter {
		static bool IsExe(ModuleDef? mod) => mod is not null && (mod.Characteristics & Characteristics.Dll) == 0;
		static bool IsExe(IPEImage? peImage) => peImage is not null && (peImage.ImageNTHeaders.FileHeader.Characteristics & Characteristics.Dll) == 0;

		static string GetFilename(IDsDocument document) {
			string? filename = null;
			try {
				filename = Path.GetFileName(document.Filename);
			}
			catch (ArgumentException) {
			}
			if (System.string2.IsNullOrEmpty(filename))
				filename = document.GetShortName();
			return filename;
		}

		public void WriteNamespace(ITextColorWriter output, IDecompiler decompiler, string @namespace) => output.WriteNamespace(@namespace);

		public void Write(ITextColorWriter output, IDecompiler decompiler, IDsDocument document) {
			var filename = GetFilename(document);
			var peImage = document.PEImage;
			if (peImage is not null)
				output.Write(IsExe(peImage) ? BoxedTextColor.AssemblyExe : BoxedTextColor.Assembly, NameUtilities.CleanName(filename));
			else
				output.Write(BoxedTextColor.Text, NameUtilities.CleanName(filename));
		}

		public void Write(ITextColorWriter output, IDecompiler decompiler, AssemblyDef asm, bool showToken, bool showAssemblyVersion, bool showAssemblyPublicKeyToken) {
			output.Write(IsExe(asm.ManifestModule) ? BoxedTextColor.AssemblyExe : BoxedTextColor.Assembly, asm.Name);

			bool showAsmVer = showAssemblyVersion;
			bool showPublicKeyToken = showAssemblyPublicKeyToken && !PublicKeyBase.IsNullOrEmpty2(asm.PublicKeyToken);

			if (showAsmVer || showPublicKeyToken) {
				output.WriteSpace();
				output.Write(BoxedTextColor.Punctuation, "(");

				bool needComma = false;
				if (showAsmVer) {
					if (needComma)
						output.WriteCommaSpace();
					needComma = true;

					output.Write(asm.Version);
				}

				if (showPublicKeyToken) {
					if (needComma)
						output.WriteCommaSpace();
					needComma = true;

					var pkt = asm.PublicKeyToken;
					if (PublicKeyBase.IsNullOrEmpty2(pkt))
						output.Write(BoxedTextColor.Keyword, "null");
					else
						output.Write(BoxedTextColor.Number, pkt.ToString());
				}

				output.Write(BoxedTextColor.Punctuation, ")");
			}

			WriteToken(output, asm, showToken);
		}

		public void Write(ITextColorWriter output, IDecompiler decompiler, ModuleDef module, bool showToken) {
			output.WriteModule(module.Name);
			WriteToken(output, module, showToken);
		}

		void WriteToken(ITextColorWriter output, IMDTokenProvider tok, bool showToken) {
			if (!showToken)
				return;
			output.WriteSpace();
			output.Write(BoxedTextColor.Operator, "@");
			output.Write(BoxedTextColor.Number, tok.MDToken.Raw.ToString("X8"));
		}

		public void Write(ITextColorWriter output, IDecompiler decompiler, AssemblyRef asmRef, bool showToken) {
			output.Write(BoxedTextColor.Text, NameUtilities.CleanIdentifier(asmRef.Name));
			WriteToken(output, asmRef, showToken);
		}

		public void Write(ITextColorWriter output, IDecompiler decompiler, ModuleRef modRef, bool showToken) {
			output.Write(BoxedTextColor.Text, NameUtilities.CleanIdentifier(modRef.Name));
			WriteToken(output, modRef, showToken);
		}

		public void Write(ITextColorWriter output, IDecompiler decompiler, TypeDef type, bool showToken) {
			decompiler.WriteName(output, type);
			WriteToken(output, type, showToken);
		}

		public void Write(ITextColorWriter output, IDecompiler decompiler, ITypeDefOrRef type, bool showToken) {
			decompiler.WriteType(output, type, false);
			WriteToken(output, type, showToken);
		}

		public void Write(ITextColorWriter output, IDecompiler decompiler, EventDef @event, bool showToken) {
			output.Write(decompiler.MetadataTextColorProvider.GetColor(@event), NameUtilities.CleanIdentifier(@event.Name));
			output.WriteSpace();
			output.Write(BoxedTextColor.Punctuation, ":");
			output.WriteSpace();
			decompiler.WriteType(output, @event.EventType, false, @event);
			WriteToken(output, @event, showToken);
		}

		public void Write(ITextColorWriter output, IDecompiler decompiler, PropertyDef property, bool showToken, bool? isIndexer) {
			decompiler.WriteName(output, property, isIndexer);
			output.WriteSpace();
			output.Write(BoxedTextColor.Punctuation, ":");
			output.WriteSpace();
			decompiler.WriteType(output, property.PropertySig.GetRetType().ToTypeDefOrRef(), false, property);
			WriteToken(output, property, showToken);
		}

		public void Write(ITextColorWriter output, IDecompiler decompiler, FieldDef field, bool showToken) => WriteField(output, decompiler, field, showToken);

		public void WriteField(ITextColorWriter output, IDecompiler decompiler, IField field, bool showToken) {
			output.Write(decompiler.MetadataTextColorProvider.GetColor(field), NameUtilities.CleanIdentifier(field.Name));
			output.WriteSpace();
			output.Write(BoxedTextColor.Punctuation, ":");
			output.WriteSpace();
			if (field.FieldSig?.Type.ToTypeDefOrRef() is ITypeDefOrRef fieldType)
				decompiler.WriteType(output, fieldType, false, field as IHasCustomAttribute);
			else
				output.Write(BoxedTextColor.Error, "???");
			WriteToken(output, field, showToken);
		}

		public void Write(ITextColorWriter output, IDecompiler decompiler, MethodDef method, bool showToken) =>
			Write(output, decompiler, method, method, method.MethodSig, showToken, false);

		void Write(ITextColorWriter output, IDecompiler decompiler, MethodDef? md, IMethod? m, MethodSig? msig, bool showToken, bool showGenericParams) {
			if (md is null)
				md = m?.ResolveMethodDef();
			var method = (md ?? m)!;
			Debug2.Assert(method is not null);

			var name = method.Name;
			if (name == ".ctor")
				output.Write(decompiler.MetadataTextColorProvider.GetColor(method.DeclaringType), NameUtilities.CleanIdentifier(method.DeclaringType.Name));
			else
				output.Write(decompiler.MetadataTextColorProvider.GetColor(method), NameUtilities.CleanIdentifier(name));

			if (showGenericParams) {
				if (m is MethodSpec ms && ms.GenericInstMethodSig is GenericInstMethodSig gis) {
					output.Write(BoxedTextColor.Punctuation, "<");
					var genericArgs = gis.GenericArguments;
					for (int i = 0; i < genericArgs.Count; i++) {
						if (i > 0)
							output.WriteCommaSpace();
						decompiler.WriteType(output, genericArgs[i].ToTypeDefOrRef(), false, null);
					}
					output.Write(BoxedTextColor.Punctuation, ">");
				}
				else if (md is not null && md.GenericParameters.Count > 0) {
					output.Write(BoxedTextColor.Punctuation, "<");
					var genericArgs = md.GenericParameters;
					for (int i = 0; i < genericArgs.Count; i++) {
						if (i > 0)
							output.WriteCommaSpace();
						output.Write(BoxedTextColor.MethodGenericParameter, GetName(md.GenericParameters, i) ?? "???");
					}
					output.Write(BoxedTextColor.Punctuation, ">");
				}
			}

			output.Write(BoxedTextColor.Punctuation, "(");
			if (msig is not null) {
				var ps = msig.Params;
				var parameters = md?.Parameters;
				int paramBaseIndex = md is null || md.IsStatic ? 0 : 1;
				for (int i = 0; i < ps.Count; i++) {
					var type = ps[i];
					if (i > 0)
						output.WriteCommaSpace();
					var paramDef = parameters is null || paramBaseIndex + i >= parameters.Count ? null : parameters[paramBaseIndex + i].ParamDef;
					decompiler.WriteType(output, type.ToTypeDefOrRef(), false, paramDef);
				}
			}
			var callConv = msig is null ? 0 : msig.CallingConvention & CallingConvention.Mask;
			if (callConv == CallingConvention.VarArg || callConv == CallingConvention.NativeVarArg) {
				if (method.MethodSig.GetParamCount() > 0)
					output.WriteCommaSpace();
				output.Write(BoxedTextColor.Operator, "...");
			}
			output.Write(BoxedTextColor.Punctuation, ")");
			output.WriteSpace();
			output.Write(BoxedTextColor.Punctuation, ":");
			output.WriteSpace();
			decompiler.WriteType(output, (md?.MethodSig ?? msig)?.RetType.ToTypeDefOrRef(), false, md?.Parameters.ReturnParameter.ParamDef);
			// m is the original ref, so use its token instead of the method def's token
			WriteToken(output, (m ?? md)!, showToken);
		}

		static string? GetName(IList<GenericParam> genericParameters, int number) {
			if ((uint)number < (uint)genericParameters.Count && genericParameters[number].Number == number)
				return genericParameters[number].Name;
			foreach (var gp in genericParameters) {
				if (gp.Number == number)
					return gp.Name;
			}
			return null;
		}

		public void WriteMethod(ITextColorWriter output, IDecompiler decompiler, IMethod method, bool showToken) =>
			Write(output, decompiler, method.ResolveMethodDef(), method, method.MethodSig, showToken, true);
	}
}
namespace dnSpy.Contracts.Documents.Tabs.DocViewer
{
    public interface IDocumentViewerService
    {
        event EventHandler<DocumentViewerAddedEventArgs>? Added;
        event EventHandler<DocumentViewerRemovedEventArgs>? Removed;
        event EventHandler<DocumentViewerGotNewContentEventArgs>? GotNewContent;
    }
    public interface IDocumentViewerListener { void OnEvent(DocumentViewerEventArgs e); }
    public interface IDocumentViewerListenerMetadata { double Order { get; } }
    [MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportDocumentViewerListenerAttribute : ExportAttribute, IDocumentViewerListenerMetadata
    {
        public ExportDocumentViewerListenerAttribute() : this(0) { }
        public ExportDocumentViewerListenerAttribute(double order) : base(typeof(IDocumentViewerListener)) => Order = order;
        public double Order { get; set; }
    }
    public enum DocumentViewerEvent { Added, Removed, GotNewContent }
    public abstract class DocumentViewerEventArgs : EventArgs
    {
        public abstract DocumentViewerEvent EventType { get; }
        public IDocumentViewer DocumentViewer { get; }
        protected DocumentViewerEventArgs(IDocumentViewer documentViewer) => DocumentViewer = documentViewer ?? throw new ArgumentNullException(nameof(documentViewer));
    }
    public sealed class DocumentViewerAddedEventArgs : DocumentViewerEventArgs
    {
        public override DocumentViewerEvent EventType => DocumentViewerEvent.Added;
        public DocumentViewerAddedEventArgs(IDocumentViewer documentViewer) : base(documentViewer) { }
    }
    public sealed class DocumentViewerRemovedEventArgs : DocumentViewerEventArgs
    {
        public override DocumentViewerEvent EventType => DocumentViewerEvent.Removed;
        public DocumentViewerRemovedEventArgs(IDocumentViewer documentViewer) : base(documentViewer) { }
    }
    public sealed class DocumentViewerGotNewContentEventArgs : DocumentViewerEventArgs
    {
        public override DocumentViewerEvent EventType => DocumentViewerEvent.GotNewContent;
        public DocumentViewerGotNewContentEventArgs(IDocumentViewer documentViewer) : base(documentViewer) { }
    }
    public static class DocumentViewerExtensions
    {
        internal static readonly object DocumentViewerTextBufferKey = new();
        public static IDocumentViewer? TryGetDocumentViewer(this ITextBuffer textBuffer)
        {
            if (textBuffer is null) throw new ArgumentNullException(nameof(textBuffer));
            textBuffer.Properties.TryGetProperty(DocumentViewerTextBufferKey, out IDocumentViewer? documentViewer);
            return documentViewer;
        }
    }
}
namespace dnSpy.Contracts.ToolBars
{
    public abstract class ToolBarButtonCommand : ToolBarButtonBase, ICommandHolder
    {
        public ICommand Command { get; }
        protected ToolBarButtonCommand(ICommand realCommand) => Command = realCommand ?? throw new ArgumentNullException(nameof(realCommand));
        public override void Execute(IToolBarItemContext context) => Command.Execute(context);
        public override bool IsEnabled(IToolBarItemContext context) => Command.CanExecute(context);
    }
}
namespace dnSpy.Contracts.Resources
{
    public static class ResourceHelper
    {
        private const string PREFIX = "res:";
        public static string? GetStringOrNull(object obj, string? value)
        {
            if (obj is null) throw new ArgumentNullException(nameof(obj));
            return value is null ? value : GetString(obj, value);
        }
        public static string GetString(object obj, string value)
        {
            if (obj is null) throw new ArgumentNullException(nameof(obj));
            if (value is null) throw new ArgumentNullException(nameof(value));
            if (!value.StartsWith(PREFIX, StringComparison.Ordinal)) return value;
            var key = value.Substring(PREFIX.Length);
            var asm = obj as Assembly ?? obj.GetType().Assembly;
            return ResolveByKey(asm, key) ?? "???";
        }
        private static string? ResolveByKey(Assembly asm, string key)
        {
            try
            {
                foreach (var t in asm.GetTypes())
                {
                    if (t.Name.EndsWith("Resources", StringComparison.Ordinal))
                    {
                        var prop = t.GetProperty("ResourceManager", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                        if (prop?.GetValue(null) is ResourceManager mgr)
                            return mgr.GetString(key);
                    }
                }
            }
            catch { }
            return null;
        }
    }
}
namespace dnSpy.Contracts.Documents.TreeView.Resources
{
    public sealed class ImageListOptions
    {
        public string Name { get; set; }
        public System.Windows.Forms.ColorDepth ColorDepth { get; set; }
        public System.Drawing.Size ImageSize { get; set; }
        public System.Drawing.Color TransparentColor { get; set; }
        public List<System.Windows.Media.ImageSource> ImageSources => imageSources;
        readonly List<System.Windows.Media.ImageSource> imageSources = new List<System.Windows.Media.ImageSource>();
        public ImageListOptions()
        {
            Name = string.Empty;
            ColorDepth = System.Windows.Forms.ColorDepth.Depth32Bit;
            ImageSize = new System.Drawing.Size(16, 16);
            TransparentColor = System.Drawing.Color.Transparent;
        }
        public ImageListOptions(ImageListOptions other)
        {
            Name = other.Name ?? string.Empty;
            ColorDepth = other.ColorDepth;
            ImageSize = other.ImageSize;
            TransparentColor = other.TransparentColor;
            ImageSources.AddRange(other.ImageSources);
        }
    }
    public static class ResourceUtilities
    {
        public static ImageReference? TryGetImageReference(Assembly dnSpyAsm, string name)
        {
            int index = name.LastIndexOf('.');
            if (index >= 0)
            {
                switch (name.Substring(index + 1).ToUpperInvariant())
                {
                    case "CS": case "CSX": return DsImages.CSFileNode;
                    case "VB": case "VBX": return DsImages.VBFileNode;
                    case "TXT": return DsImages.TextFile;
                    case "XAML": case "BAML": return DsImages.WPFFile;
                    case "XML": return DsImages.XMLFile;
                    case "XSD": return DsImages.XMLSchema;
                    case "XSLT": return DsImages.XSLTransform;
                }
            }
            return null;
        }
        public static MemoryStream StringToStream(string? s)
        {
            var outStream = new MemoryStream();
            using (var writer = new StreamWriter(outStream, new UTF8Encoding(false), 1024, true))
                writer.Write(s);
            return new MemoryStream(outStream.ToArray());
        }
    }
}
