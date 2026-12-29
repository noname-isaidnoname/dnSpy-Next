using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.Core;
using dnlib.DotNet;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class SymbolNavigationSemanticTests
{
	private static readonly Lazy<string> ProbeAssemblyPath = new(CompileProbeAssembly, LazyThreadSafetyMode.ExecutionAndPublication);

	private const string ProbeSource = """
		using System;
		using System.Collections.Generic;

		namespace NavProbe;

		public class Widget
		{
			public Widget() { }
			public Widget(int id) { Id = id; }
			public Widget(string name) { Name = name; }
			public int Id { get; }
			public string Name { get; }
		}

		public static class WidgetExtensions
		{
			public static string Describe(this Widget widget, int width) => widget.Name + width;
			public static string Describe(this Widget widget, string label) => widget.Name + label;
		}

		public class Derived : Widget
		{
			public Derived(int value) : base(value) { }
			public Derived(string name) : base(name) { }
		}

		public class Probe
		{
			public event EventHandler Changed;
			public Widget Field = new Widget();
			public Widget Property { get; } = new Widget(1);

			public void Overload(int value) { }
			public void Overload(string value) { }
			public void Overload(int value, string label) { }
			public void Generic<T>(T value) { }
			public void Generic<T>(T value, int count) { }

			public void Run(int parameter)
			{
				Overload(1);
				Overload("text");
				Overload(1, "x");
				Generic(42);
				Generic("s", 2);
				var widget = new Widget(7);
				var label = widget.Name;
				var described = widget.Describe(5);
				var prop = Property;
				Widget explicitWidget = new Widget(3);
				explicitWidget.Describe(5);
				Field.Describe("label");
				Changed?.Invoke(this, EventArgs.Empty);
				Console.WriteLine(widget.Name);
				Console.WriteLine(widget.Id);
				var substring = "abc".Substring(1, 1);
				List<Widget> list = new List<Widget>();
				var count = list.Count;
				Use(parameter);
			}

			public void Use(object value) { }
		}
		""";

	private static string CompileProbeAssembly()
	{
		string directory = Path.Combine(Path.GetTempPath(), "dnspy-navprobe-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(directory);
		string path = Path.Combine(directory, "NavProbe.dll");
		var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
		var tree = CSharpSyntaxTree.ParseText(ProbeSource, parseOptions);
		var references = new List<MetadataReference>();
		var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa) {
			foreach (var raw in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)) {
				string refPath = raw.Trim();
				if (refPath.Length == 0 || !File.Exists(refPath))
					continue;
				if (!seen.Add(Path.GetFileNameWithoutExtension(refPath)))
					continue;
				references.Add(MetadataReference.CreateFromFile(refPath));
			}
		}
		var compilation = CSharpCompilation.Create(
			"NavProbe",
			[tree],
			references,
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Debug));
		var result = compilation.Emit(path);
		if (!result.Success)
			throw new InvalidOperationException("Probe compilation failed: " + string.Join("; ", result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
		return path;
	}

	private sealed class ProbeDocument : IDisposable
	{
		public required AssemblyWorkspace Workspace { get; init; }
		public required LoadedAssembly Assembly { get; init; }
		public required AssemblyTreeNode TypeNode { get; init; }
		public required string Text { get; init; }

		public void Dispose() => Workspace.Dispose();
	}

	private static ProbeDocument LoadProbeDocument()
	{
		var workspace = new AssemblyWorkspace();
		try {
			var assembly = workspace.LoadAssembly(ProbeAssemblyPath.Value);
			var typeNode = assembly.FindTypeNode("NavProbe.Probe");
			Assert.NotNull(typeNode);
			var result = workspace.Decompiler.Decompile(assembly, typeNode!.Token, DecompilerLanguage.CSharp);
			Assert.True(result.Success, result.Error);
			return new ProbeDocument
			{
				Workspace = workspace,
				Assembly = assembly,
				TypeNode = typeNode,
				Text = result.Text,
			};
		}
		catch {
			workspace.Dispose();
			throw;
		}
	}

	private static (int Line, int Column) FindPosition(string text, string needle, int occurrence = 0, int offsetInNeedle = 0)
	{
		var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
		int seen = 0;
		for (int line = 0; line < lines.Length; line++) {
			int searchFrom = 0;
			while (true) {
				int index = lines[line].IndexOf(needle, searchFrom, StringComparison.Ordinal);
				if (index < 0)
					break;
				if (seen == occurrence)
					return (line, index + offsetInNeedle);
				seen++;
				searchFrom = index + Math.Max(1, needle.Length);
			}
		}
		throw new InvalidOperationException($"Needle '{needle}' (occurrence {occurrence}) not found in decompiled text.");
	}

	private static MethodDef AssertMethodTarget(SymbolNavigationTarget? target, string name, int parameterCount)
	{
		Assert.NotNull(target);
		Assert.NotNull(target!.Node);
		Assert.Equal(AssemblyNodeKind.Method, target.Node!.Kind);
		Assert.Equal(name, target.Node.Name);
		var method = Assert.IsAssignableFrom<MethodDef>(target.Node.MetadataObject);
		Assert.Equal(parameterCount, Parameters(method).Count);
		return method;
	}

	private static List<Parameter> Parameters(MethodDef method) =>
		method.Parameters.Where(p => !p.IsHiddenThisParameter).ToList();


	[Fact]
	public void Resolve_ConstructorInitializers_SelectBaseConstructorOverload()
	{
		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(ProbeAssemblyPath.Value);
		var typeNode = assembly.FindTypeNode("NavProbe.Derived");
		Assert.NotNull(typeNode);
		var result = workspace.Decompiler.Decompile(assembly, typeNode!.Token, DecompilerLanguage.CSharp, TestContext.Current.CancellationToken);
		Assert.True(result.Success, result.Error);
		var navigator = new CodeSymbolNavigator();

		var intBase = FindPosition(result.Text, "base(value)", 0, 0);
		var intTarget = navigator.Resolve(assembly, typeNode, result.Text, intBase.Line, intBase.Column);
		Assert.NotNull(intTarget);
		Assert.NotNull(intTarget!.Node);
		Assert.Equal("Widget", intTarget.Node!.Parent?.Name);
		var intCtor = Assert.IsAssignableFrom<MethodDef>(intTarget.Node.MetadataObject);
		Assert.Equal(".ctor", intCtor.Name);
		Assert.Single(Parameters(intCtor));
		Assert.Equal("System.Int32", Parameters(intCtor)[0].Type.FullName);

		var stringBase = FindPosition(result.Text, "base(name)", 0, 0);
		var stringTarget = navigator.Resolve(assembly, typeNode, result.Text, stringBase.Line, stringBase.Column);
		Assert.NotNull(stringTarget);
		Assert.NotNull(stringTarget!.Node);
		Assert.Equal("Widget", stringTarget.Node!.Parent?.Name);
		var stringCtor = Assert.IsAssignableFrom<MethodDef>(stringTarget.Node.MetadataObject);
		Assert.Equal(".ctor", stringCtor.Name);
		Assert.Equal("System.String", Parameters(stringCtor)[0].Type.FullName);
		Assert.NotEqual(intTarget.TargetToken, stringTarget.TargetToken);
	}

	[Fact]
	public void Resolve_Overloads_SelectByArgumentCountAndTypes()
	{
		using var doc = LoadProbeDocument();
		var navigator = new CodeSymbolNavigator();

		var intCall = FindPosition(doc.Text, "Overload(1);");
		var intTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, intCall.Line, intCall.Column);
		var intMethod = AssertMethodTarget(intTarget, "Overload", 1);
		Assert.Equal("System.Int32", Parameters(intMethod)[0].Type.FullName);

		var stringCall = FindPosition(doc.Text, "Overload(\"text\");");
		var stringTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, stringCall.Line, stringCall.Column);
		var stringMethod = AssertMethodTarget(stringTarget, "Overload", 1);
		Assert.Equal("System.String", Parameters(stringMethod)[0].Type.FullName);
		Assert.NotEqual(intTarget!.TargetToken, stringTarget!.TargetToken);

		var twoArgCall = FindPosition(doc.Text, "Overload(1, \"x\");");
		var twoArgTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, twoArgCall.Line, twoArgCall.Column);
		var twoArgMethod = AssertMethodTarget(twoArgTarget, "Overload", 2);
		Assert.Equal("System.Int32", Parameters(twoArgMethod)[0].Type.FullName);
		Assert.Equal("System.String", Parameters(twoArgMethod)[1].Type.FullName);
	}

	[Fact]
	public void Resolve_GenericAndExtensionOverloads_SelectByArguments()
	{
		using var doc = LoadProbeDocument();
		var navigator = new CodeSymbolNavigator();

		var genericOne = FindPosition(doc.Text, "Generic(42);");
		var genericOneTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, genericOne.Line, genericOne.Column);
		var genericOneMethod = AssertMethodTarget(genericOneTarget, "Generic", 1);
		Assert.Single(genericOneMethod.GenericParameters);

		var genericTwo = FindPosition(doc.Text, "Generic(\"s\", 2);");
		var genericTwoTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, genericTwo.Line, genericTwo.Column);
		var genericTwoMethod = AssertMethodTarget(genericTwoTarget, "Generic", 2);
		Assert.Single(genericTwoMethod.GenericParameters);

		string varText = doc.Text
			.Replace("Widget widget = new Widget(7);", "var widget = new Widget(7);")
			.Replace("string text = widget.Describe(5);", "var text = widget.Describe(5);");
		var explicitExtension = FindPosition(varText, "widget2.Describe(5);", 0, "widget2.".Length);
		var explicitExtensionTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, varText, explicitExtension.Line, explicitExtension.Column);
		Assert.NotNull(explicitExtensionTarget);
		Assert.NotNull(explicitExtensionTarget!.Node);
		Assert.Equal("Describe", explicitExtensionTarget.Node!.Name);
		var explicitMethod = Assert.IsAssignableFrom<MethodDef>(explicitExtensionTarget.Node.MetadataObject);
		Assert.Equal("WidgetExtensions", explicitMethod.DeclaringType.Name);
		Assert.Equal("System.Int32", Parameters(explicitMethod)[1].Type.FullName);

		var stringExtension = FindPosition(varText, "Field.Describe(\"label\");", 0, "Field.".Length);
		var stringExtensionTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, varText, stringExtension.Line, stringExtension.Column);
		Assert.NotNull(stringExtensionTarget);
		var stringMethod = Assert.IsAssignableFrom<MethodDef>(stringExtensionTarget!.Node!.MetadataObject);
		Assert.Equal("System.String", Parameters(stringMethod)[1].Type.FullName);

		// `widget` is a var local inferred from `new Widget(7)`, so the extension receiver
		// type and int-overload selection both depend on var inference.
		var varExtension = FindPosition(varText, "widget.Describe(5);", 0, "widget.".Length);
		var varExtensionTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, varText, varExtension.Line, varExtension.Column);
		Assert.NotNull(varExtensionTarget);
		var varMethod = Assert.IsAssignableFrom<MethodDef>(varExtensionTarget!.Node!.MetadataObject);
		Assert.Equal("System.Int32", Parameters(varMethod)[1].Type.FullName);
	}

	[Fact]
	public void Resolve_VarInferredMemberAndConstructorOverloads_ReturnExactTargets()
	{
		using var doc = LoadProbeDocument();
		var navigator = new CodeSymbolNavigator();

		string varText = doc.Text
			.Replace("Widget widget = new Widget(7);", "var widget = new Widget(7);")
			.Replace("string name = widget.Name;", "var name = widget.Name;");
		var namePos = FindPosition(varText, "widget.Name;", 0, "widget.".Length);
		var nameTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, varText, namePos.Line, namePos.Column);
		Assert.NotNull(nameTarget);
		Assert.NotNull(nameTarget!.Node);
		Assert.Equal("Name", nameTarget.Node!.Name);
		Assert.Equal(AssemblyNodeKind.Property, nameTarget.Node.Kind);
		Assert.Equal("Widget", nameTarget.Node.Parent?.Name);

		var ctorPos = FindPosition(doc.Text, "new Widget(7)", 0, "new ".Length);
		var ctorTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, ctorPos.Line, ctorPos.Column);
		Assert.NotNull(ctorTarget);
		Assert.NotNull(ctorTarget!.Node);
		Assert.Equal(AssemblyNodeKind.Method, ctorTarget.Node!.Kind);
		var ctor = Assert.IsAssignableFrom<MethodDef>(ctorTarget.Node.MetadataObject);
		Assert.Equal(".ctor", ctor.Name);
		Assert.Single(Parameters(ctor));
		Assert.Equal("System.Int32", Parameters(ctor)[0].Type.FullName);
	}

	[Fact]
	public void Resolve_FieldsEventsPropertiesAndParameters_ReturnExactTargets()
	{
		using var doc = LoadProbeDocument();
		var navigator = new CodeSymbolNavigator();

		var fieldPos = FindPosition(doc.Text, "Field.Describe", 0, 0);
		var fieldTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, fieldPos.Line, fieldPos.Column);
		Assert.NotNull(fieldTarget);
		Assert.NotNull(fieldTarget!.Node);
		Assert.Equal("Field", fieldTarget.Node!.Name);
		Assert.Equal(AssemblyNodeKind.Field, fieldTarget.Node.Kind);

		var propertyPos = FindPosition(doc.Text, "= Property;", 0, "= ".Length);
		var propertyTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, propertyPos.Line, propertyPos.Column);
		Assert.NotNull(propertyTarget);
		Assert.NotNull(propertyTarget!.Node);
		Assert.Equal("Property", propertyTarget.Node!.Name);
		Assert.Equal(AssemblyNodeKind.Property, propertyTarget.Node.Kind);

		var eventPos = FindPosition(doc.Text, "Changed?.Invoke", 0, 0);
		var eventTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, eventPos.Line, eventPos.Column);
		Assert.NotNull(eventTarget);
		Assert.NotNull(eventTarget!.Node);
		Assert.Equal("Changed", eventTarget.Node!.Name);
		Assert.Equal(AssemblyNodeKind.Event, eventTarget.Node.Kind);

		var runLine = FindPosition(doc.Text, "public void Run(int parameter)").Line;
		var paramPos = FindPosition(doc.Text, "Use(parameter);", 0, "Use(".Length);
		var paramTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, paramPos.Line, paramPos.Column);
		Assert.NotNull(paramTarget);
		Assert.True(paramTarget!.SameDocument);
		Assert.Null(paramTarget.Node);
		Assert.Equal(runLine + 1, paramTarget.CaretLine);
	}

	[Fact]
	public void Resolve_BclRuntimeOverloads_ReturnTokensAndTpaPaths()
	{
		using var doc = LoadProbeDocument();
		var navigator = new CodeSymbolNavigator();

		var stringWriteLine = FindPosition(doc.Text, "Console.WriteLine(widget.Name)", 0, "Console.".Length);
		var stringTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, stringWriteLine.Line, stringWriteLine.Column);
		Assert.NotNull(stringTarget);
		Assert.Null(stringTarget!.Assembly);
		Assert.Null(stringTarget.Node);
		Assert.True(stringTarget.TargetToken != 0);
		Assert.Equal("WriteLine", stringTarget.DisplayName);
		Assert.EndsWith("System.Console.dll", stringTarget.RuntimeAssemblyPath, StringComparison.OrdinalIgnoreCase);
		Assert.Equal("System.Console", stringTarget.RuntimeAssemblyName);

		var intWriteLine = FindPosition(doc.Text, "Console.WriteLine(widget.Id)", 0, "Console.".Length);
		var intTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, intWriteLine.Line, intWriteLine.Column);
		Assert.NotNull(intTarget);
		Assert.True(intTarget!.TargetToken != 0);
		Assert.NotEqual(stringTarget.TargetToken, intTarget.TargetToken);

		var substringPos = FindPosition(doc.Text, "Substring(1, 1)", 0, 0);
		var substringTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, substringPos.Line, substringPos.Column);
		Assert.NotNull(substringTarget);
		Assert.Equal("Substring", substringTarget!.DisplayName);
		Assert.True(substringTarget.TargetToken != 0);
		Assert.EndsWith("System.Private.CoreLib.dll", substringTarget.RuntimeAssemblyPath, StringComparison.OrdinalIgnoreCase);

		var consoleTypePos = FindPosition(doc.Text, "Console.WriteLine(widget.Name)", 0, 0);
		var consoleTypeTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, consoleTypePos.Line, consoleTypePos.Column);
		Assert.NotNull(consoleTypeTarget);
		Assert.Equal("Console", consoleTypeTarget!.DisplayName);
		Assert.True(consoleTypeTarget.TargetToken != 0);
		Assert.Equal("System.Console", consoleTypeTarget.RuntimeAssemblyName);

		var countPos = FindPosition(doc.Text, "list.Count", 0, "list.".Length);
		var countTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, countPos.Line, countPos.Column);
		Assert.NotNull(countTarget);
		Assert.Equal("Count", countTarget!.DisplayName);
		Assert.True(countTarget.TargetToken != 0);
		Assert.EndsWith("System.Private.CoreLib.dll", countTarget.RuntimeAssemblyPath, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public void Resolve_ParallelCallsOnSameDocument_AreThreadSafe()
	{
		using var doc = LoadProbeDocument();
		var navigator = new CodeSymbolNavigator();
		var positions = new[]
		{
			FindPosition(doc.Text, "Overload(1);"),
			FindPosition(doc.Text, "Overload(\"text\");"),
			FindPosition(doc.Text, "widget.Name;", 0, "widget.".Length),
			FindPosition(doc.Text, "Console.WriteLine(widget.Name)", 0, "Console.".Length),
		};
		var results = new SymbolNavigationTarget?[positions.Length * 4];
		Parallel.For(0, results.Length, i =>
		{
			var pos = positions[i % positions.Length];
			results[i] = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, pos.Line, pos.Column);
		});
		foreach (var result in results)
			Assert.NotNull(result);
		for (int i = 0; i < positions.Length; i++) {
			for (int j = i + positions.Length; j < results.Length; j += positions.Length)
				Assert.Equal(results[i]!.TargetToken, results[j]!.TargetToken);
		}
	}

	[AvaloniaFact]
	public async Task NavigateToSymbolAsync_BclRuntimeMember_LoadsOnDemandOpensNewTabAndRevealsExactToken()
	{
		var profile = Path.Combine(Path.GetTempPath(), "dnspy-nav-vm-" + Guid.NewGuid().ToString("N"));
		var vm = new MainWindowViewModel(new SettingsService(profile), new HeadlessDialogService());
		vm.ApplyTheme(ThemeKind.Dark);
		try {
			Assert.True(await vm.OpenAssemblyAsync(ProbeAssemblyPath.Value, showErrors: false));
			var assembly = vm.Workspace.Assemblies.Single();
			var typeNode = assembly.FindTypeNode("NavProbe.Probe");
			Assert.NotNull(typeNode);
			var doc = await vm.OpenEntityAsync(assembly, typeNode!, DecompilerLanguage.CSharp);
			Assert.NotNull(doc);
			int initialDocuments = vm.Documents.Count;

			var pos = FindPosition(doc!.Text, "Console.WriteLine(widget.Name)", 0, "Console.".Length);
			var navigator = new CodeSymbolNavigator();
			var target = navigator.Resolve(assembly, typeNode, doc.Text, pos.Line, pos.Column,
				vm.Workspace.Assemblies.Where(a => !ReferenceEquals(a, assembly)));
			Assert.NotNull(target);
			Assert.True(target!.TargetToken != 0);
			Assert.Equal("System.Console", target.RuntimeAssemblyName);

			var ok = await vm.NavigateToSymbolAsync(doc, pos.Line, pos.Column);
			Assert.True(ok);
			Assert.Equal(initialDocuments + 1, vm.Documents.Count);
			var active = vm.ActiveDocument;
			Assert.NotNull(active);
			Assert.NotSame(doc, active);
			Assert.Contains("Console", active!.Title, StringComparison.Ordinal);
			Assert.Contains(vm.Workspace.Assemblies, a => a.Name == "System.Console");
			Assert.DoesNotContain(vm.Workspace.Assemblies, a => a.Name == "System.Private.CoreLib");
			Assert.Equal(target.TargetToken, active.RevealToken);
			Assert.NotNull(active.TokenLines);
			Assert.Contains(target.TargetToken, active.TokenLines!.Keys);
			Assert.Equal(active.TokenLines[target.TargetToken], active.CaretLine);

			// The runtime assembly was fully loaded from its TPA path, and the selected overload
			// is the string overload (not the first Console.WriteLine overload).
			var console = vm.Workspace.FindByName("System.Console");
			Assert.NotNull(console);
			var method = Assert.IsAssignableFrom<MethodDef>(console!.ResolveToken(target.TargetToken));
			Assert.Equal("WriteLine", method.Name);
			Assert.Contains(method.Parameters, p => p.Type.FullName == "System.String");
			Dispatcher.UIThread.RunJobs();
		}
		finally {
			try { Directory.Delete(profile, recursive: true); } catch { }
		}
	}

	[AvaloniaFact]
	public async Task NavigateToSymbolAsync_MemberTarget_OpensWholeDeclaringTypeInNewTabAndRevealsTokenLine()
	{
		var profile = Path.Combine(Path.GetTempPath(), "dnspy-nav-vm-" + Guid.NewGuid().ToString("N"));
		var vm = new MainWindowViewModel(new SettingsService(profile), new HeadlessDialogService());
		vm.ApplyTheme(ThemeKind.Dark);
		try {
			Assert.True(await vm.OpenAssemblyAsync(ProbeAssemblyPath.Value, showErrors: false));
			var assembly = vm.Workspace.Assemblies.Single();
			var typeNode = assembly.FindTypeNode("NavProbe.Probe");
			Assert.NotNull(typeNode);
			var doc = await vm.OpenEntityAsync(assembly, typeNode!, DecompilerLanguage.CSharp);
			Assert.NotNull(doc);
			int initialDocuments = vm.Documents.Count;

			var pos = FindPosition(doc!.Text, "widget.Name;", 0, "widget.".Length);
			var navigator = new CodeSymbolNavigator();
			var target = navigator.Resolve(assembly, typeNode, doc.Text, pos.Line, pos.Column);
			Assert.NotNull(target);
			Assert.NotNull(target!.Node);
			Assert.Equal("Name", target.Node!.Name);
			Assert.Equal("Widget", target.Node.Parent?.Name);
			Assert.True(target.TargetToken != 0);

			var ok = await vm.NavigateToSymbolAsync(doc, pos.Line, pos.Column);
			Assert.True(ok);
			Assert.Equal(initialDocuments + 1, vm.Documents.Count);
			var active = vm.ActiveDocument;
			Assert.NotNull(active);
			Assert.NotSame(doc, active);
			Assert.Equal("Widget", active!.Node?.Name);
			Assert.Equal(target.TargetToken, active.RevealToken);
			Assert.NotNull(active.TokenLines);
			Assert.Contains(target.TargetToken, active.TokenLines!.Keys);
			Assert.Equal(active.TokenLines[target.TargetToken], active.CaretLine);
			Dispatcher.UIThread.RunJobs();
		}
		finally {
			try { Directory.Delete(profile, recursive: true); } catch { }
		}
	}
}
