using DnSpy.Core;
using DnSpy.Extensions;

namespace DnSpy.Extension.AsmEditor;

/// <summary>
/// Assembly editor extension (fmr. dnSpy.AsmEditor). It exposes the Microsoft ILAsm-backed IL
/// assembler so the shell can round-trip whole-module IL, alongside the metadata rename and
/// Save As capabilities provided by DnSpy.Core.AssemblyEditor.
/// </summary>
public sealed class AsmEditorExtension : IAsmEditorExtension
{
	private readonly ILAssemblyService _ilAssembly = new();
	private readonly CSharpEditorService _csharpEditor = new();
	private readonly VisualBasicEditorService _visualBasicEditor = new();

	public string Id => "DnSpy.AsmEditor";
	public string Name => "Assembly Editor";
	public string Version => ProductInfo.Version;
	public string Category => "Editing";
	public string Description => "Assembly editor tooling with metadata rename, Save As, editable whole-module IL round-tripping using Microsoft ILAsm, and C# source editing compiled with Roslyn and merged in place.";

	public IILAssemblyService ILAssembly => _ilAssembly;
	public ICSharpEditorService CSharpEditor => _csharpEditor;
	public IVisualBasicEditorService VisualBasicEditor => _visualBasicEditor;

	public void Initialize(IExtensionHost host)
	{
		host.RegisterFeature(new ExtensionFeature(
			"asm-rename",
			"Rename metadata",
			"Rename types, members and namespaces in loaded assemblies.",
			"Editing"));
		host.RegisterFeature(new ExtensionFeature(
			"asm-save",
			"Save As",
			"Save edited assemblies to a new file.",
			"Editing"));
		host.RegisterFeature(new ExtensionFeature(
			"asm-il-roundtrip",
			"Edit and re-assemble IL",
			"Decompile a whole module to editable IL and re-assemble it with Microsoft ILAsm.",
			"Editing"));
		host.RegisterFeature(new ExtensionFeature(
			"asm-csharp-edit",
			"Edit C# and apply",
			"Edit classes and methods in C#, compile with Roslyn and merge the result into the loaded assembly (including adding new classes).",
			"Editing"));
		host.RegisterFeature(new ExtensionFeature(
			"asm-vb-edit",
			"Edit Visual Basic and apply",
			"Edit classes, methods and assembly attributes in Visual Basic, compile with Roslyn and merge the result into the loaded assembly (including adding new classes).",
			"Editing"));
		host.Log("Assembly Editor extension ready: rename, Save As, IL round-tripping and C#/Visual Basic editing.", ExtensionLogLevel.Info);
	}
}
