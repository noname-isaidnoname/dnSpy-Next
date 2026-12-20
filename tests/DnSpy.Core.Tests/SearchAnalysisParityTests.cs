using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;
using DnSpy.Core;
using Xunit;
using SampleTaskBoard = DnSpy.SampleLibrary.TaskBoard;

namespace DnSpy.Core.Tests;

public sealed class SearchAnalysisParityTests
{
	private static string SampleAssemblyPath => typeof(SampleTaskBoard).Assembly.Location;

	private sealed class SyntheticWorkspace : IDisposable
	{
		public AssemblyWorkspace Workspace { get; }
		public LoadedAssembly Assembly { get; }
		public string Path { get; }
		public TypeDef Constants { get; }
		public TypeDef MyAttr { get; }
		public TypeDef BaseShape { get; }
		public TypeDef DerivedShape { get; }
		public TypeDef Consumer { get; }
		public MethodDef Hello { get; }
		public MethodDef Big { get; }
		public MethodDef DrawBase { get; }
		public MethodDef DrawDerived { get; }

		public SyntheticWorkspace()
		{
			var tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dnspy-core-parity-tests", Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(tempDir);
			Path = System.IO.Path.Combine(tempDir, "SyntheticParity.dll");

			var module = new ModuleDefUser("SyntheticParity") { Mvid = Guid.NewGuid(), Kind = ModuleKind.Dll };
			var corlibAsm = module.CorLibTypes.AssemblyRef;
			var stringSig = module.CorLibTypes.String;
			var voidSig = module.CorLibTypes.Void;
			var objectSig = module.CorLibTypes.Object;
			var objectBase = new TypeRefUser(module, "System", "Object", corlibAsm);

			// Attribute type: public class MyAttr : System.Attribute
			var attributeBase = new TypeRefUser(module, "System", "Attribute", corlibAsm);
			MyAttr = new TypeDefUser("SyntheticParity", "MyAttr", attributeBase) {
				Attributes = TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit,
			};
			module.Types.Add(MyAttr);
			var attrCtor = new MethodDefUser(".ctor",
				MethodSig.CreateInstance(voidSig, stringSig),
				MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName) {
				Body = new CilBody(),
			};
			attrCtor.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
			attrCtor.ParamDefs.Add(new ParamDefUser("text", 1));
			MyAttr.Methods.Add(attrCtor);

			// Constants + custom attribute + IL literals
			Constants = new TypeDefUser("SyntheticParity", "Constants", objectBase) {
				Attributes = TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit,
			};
			module.Types.Add(Constants);

			var greeting = new FieldDefUser("Greeting",
				new FieldSig(stringSig),
				FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal) {
				Constant = new ConstantUser("Hello \"world\""),
			};
			Constants.Fields.Add(greeting);
			var pathField = new FieldDefUser("Path",
				new FieldSig(stringSig),
				FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal) {
				Constant = new ConstantUser("C:\\Temp\\File"),
			};
			Constants.Fields.Add(pathField);

			Hello = new MethodDefUser("Hello",
				MethodSig.CreateStatic(voidSig),
				MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig) {
				Body = new CilBody(),
			};
			Hello.Body.Instructions.Add(Instruction.Create(OpCodes.Nop));
			Hello.Body.Instructions.Add(Instruction.Create(OpCodes.Ldstr, "needle value"));
			Hello.Body.Instructions.Add(Instruction.Create(OpCodes.Pop));
			Hello.Body.Instructions.Add(Instruction.Create(OpCodes.Ldstr, "quote \"inside\""));
			Hello.Body.Instructions.Add(Instruction.Create(OpCodes.Pop));
			Hello.Body.Instructions.Add(Instruction.Create(OpCodes.Ldstr, "back\\slash"));
			Hello.Body.Instructions.Add(Instruction.Create(OpCodes.Pop));
			Hello.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
			Constants.Methods.Add(Hello);

			var defaults = new MethodDefUser("Defaults",
				MethodSig.CreateStatic(voidSig, stringSig),
				MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig) {
				Body = new CilBody(),
			};
			defaults.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
			var defaultParam = new ParamDefUser("text", 1) {
				Constant = new ConstantUser("default text"),
			};
			defaults.ParamDefs.Add(defaultParam);
			Constants.Methods.Add(defaults);

			var attrOnType = new CustomAttribute(attrCtor);
			attrOnType.ConstructorArguments.Add(new CAArgument(stringSig, new UTF8String("ctor arg")));
			attrOnType.NamedArguments.Add(new CANamedArgument(false, stringSig, "Note",
				new CAArgument(stringSig, new UTF8String("named arg"))));
			Constants.CustomAttributes.Add(attrOnType);
			Hello.CustomAttributes.Add(new CustomAttribute(attrCtor) {
				ConstructorArguments = { new CAArgument(stringSig, new UTF8String("method arg")) },
			});
			greeting.CustomAttributes.Add(new CustomAttribute(attrCtor) {
				ConstructorArguments = { new CAArgument(stringSig, new UTF8String("field arg")) },
			});

			// Large method with many ldstr instructions
			Big = new MethodDefUser("Big",
				MethodSig.CreateStatic(voidSig),
				MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig) {
				Body = new CilBody(),
			};
			for (int i = 0; i < 600; i++) {
				Big.Body.Instructions.Add(Instruction.Create(OpCodes.Ldstr, $"bulk-{i:D4}"));
				Big.Body.Instructions.Add(Instruction.Create(OpCodes.Pop));
			}
			Big.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
			Constants.Methods.Add(Big);

			// Hierarchy: IShape, BaseShape : IShape, DerivedShape : BaseShape
			var shape = new TypeDefUser("SyntheticParity", "IShape") {
				Attributes = TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract,
			};
			module.Types.Add(shape);
			var drawIface = new MethodDefUser("Draw",
				MethodSig.CreateInstance(voidSig),
				MethodAttributes.Public | MethodAttributes.Abstract | MethodAttributes.Virtual |
				MethodAttributes.NewSlot | MethodAttributes.HideBySig);
			shape.Methods.Add(drawIface);

			BaseShape = new TypeDefUser("SyntheticParity", "BaseShape", objectBase) {
				Attributes = TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit,
			};
			module.Types.Add(BaseShape);
			BaseShape.Interfaces.Add(new InterfaceImplUser(shape));
			var baseCtor = new MethodDefUser(".ctor",
				MethodSig.CreateInstance(voidSig),
				MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName) {
				Body = new CilBody(),
			};
			baseCtor.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
			BaseShape.Methods.Add(baseCtor);
			DrawBase = new MethodDefUser("Draw",
				MethodSig.CreateInstance(voidSig),
				MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot | MethodAttributes.HideBySig) {
				Body = new CilBody(),
			};
			DrawBase.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
			BaseShape.Methods.Add(DrawBase);
			var actionType = new TypeRefUser(module, "System", "Action", corlibAsm);
			AddVirtualProperty(BaseShape, "Number", module, true);
			AddVirtualEvent(BaseShape, "Changed", module, actionType, true);

			DerivedShape = new TypeDefUser("SyntheticParity", "DerivedShape", BaseShape) {
				Attributes = TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit,
			};
			module.Types.Add(DerivedShape);
			DrawDerived = new MethodDefUser("Draw",
				MethodSig.CreateInstance(voidSig),
				MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig) {
				Body = new CilBody(),
			};
			DrawDerived.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
			DerivedShape.Methods.Add(DrawDerived);
			AddVirtualProperty(DerivedShape, "Number", module, false);
			AddVirtualEvent(DerivedShape, "Changed", module, actionType, false);

			Consumer = new TypeDefUser("SyntheticParity", "Consumer", objectBase) {
				Attributes = TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit,
			};
			module.Types.Add(Consumer);
			var make = new MethodDefUser("Make",
				MethodSig.CreateStatic(voidSig),
				MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig) {
				Body = new CilBody(),
			};
			make.Body.Instructions.Add(Instruction.Create(OpCodes.Newobj, baseCtor));
			make.Body.Instructions.Add(Instruction.Create(OpCodes.Pop));
			make.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
			Consumer.Methods.Add(make);

			try {
				module.Write(Path);
			}
			catch {
				// Ensure corrupt temp file is not kept if writer rejects anything.
				try { if (File.Exists(Path)) File.Delete(Path); } catch { }
				throw;
			}

			Workspace = new AssemblyWorkspace();
			Assembly = Workspace.LoadAssembly(Path);
			Constants = Assembly.Module.Find("SyntheticParity.Constants", false)!;
			MyAttr = Assembly.Module.Find("SyntheticParity.MyAttr", false)!;
			BaseShape = Assembly.Module.Find("SyntheticParity.BaseShape", false)!;
			DerivedShape = Assembly.Module.Find("SyntheticParity.DerivedShape", false)!;
			Consumer = Assembly.Module.Find("SyntheticParity.Consumer", false)!;
			Hello = Constants.FindMethod("Hello")!;
			Big = Constants.FindMethod("Big")!;
			DrawBase = BaseShape.FindMethod("Draw")!;
			DrawDerived = DerivedShape.FindMethod("Draw")!;
		}

		private static void AddVirtualProperty(TypeDef type, string name, ModuleDef module, bool newSlot) {
			var intSig = module.CorLibTypes.Int32;
			var voidSig = module.CorLibTypes.Void;
			var attrs = MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig |
				MethodAttributes.SpecialName | (newSlot ? MethodAttributes.NewSlot : 0);
			var getter = new MethodDefUser("get_" + name, MethodSig.CreateInstance(intSig), attrs) { Body = new CilBody() };
			getter.Body.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4_0));
			getter.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
			var setter = new MethodDefUser("set_" + name, MethodSig.CreateInstance(voidSig, intSig), attrs) { Body = new CilBody() };
			setter.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
			type.Methods.Add(getter);
			type.Methods.Add(setter);
			var property = new PropertyDefUser(name, PropertySig.CreateInstance(intSig)) {
				GetMethod = getter,
				SetMethod = setter,
			};
			type.Properties.Add(property);
		}

		private static void AddVirtualEvent(TypeDef type, string name, ModuleDef module, ITypeDefOrRef handlerType, bool newSlot) {
			var voidSig = module.CorLibTypes.Void;
			var attrs = MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig |
				MethodAttributes.SpecialName | (newSlot ? MethodAttributes.NewSlot : 0);
			var handlerSig = handlerType.ToTypeSig();
			var add = new MethodDefUser("add_" + name, MethodSig.CreateInstance(voidSig, handlerSig), attrs) { Body = new CilBody() };
			add.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
			var remove = new MethodDefUser("remove_" + name, MethodSig.CreateInstance(voidSig, handlerSig), attrs) { Body = new CilBody() };
			remove.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
			type.Methods.Add(add);
			type.Methods.Add(remove);
			var evt = new EventDefUser(name, handlerType) {
				AddMethod = add,
				RemoveMethod = remove,
			};
			type.Events.Add(evt);
		}

		public void Dispose()
		{
			try {
				Workspace.Dispose();
				var dir = System.IO.Path.GetDirectoryName(Path);
				if (dir is not null && Directory.Exists(dir))
					Directory.Delete(dir, recursive: true);
			}
			catch {
				// Best-effort temp cleanup.
			}
		}
	}

	[Fact]
	public void RichStringSearch_FindsIlConstantsAndAttributes()
	{
		using var synthetic = new SyntheticWorkspace();
		var service = new AssemblySearchService();

		var response = service.SearchStringReferences(synthetic.Workspace, new StringReferenceSearchOptions {
			Query = "needle",
			Assembly = synthetic.Assembly,
		});
		Assert.Null(response.Error);
		var il = Assert.Single(response.References, r => r.Kind == StringReferenceKind.IL && r.Literal == "needle value");
		Assert.Equal("SyntheticParity.Constants", il.TypeFullName);
		Assert.StartsWith("Hello(", il.MemberName);
		Assert.True(il.ILOffset > 0);
		Assert.NotNull(il.UserStringToken);
		Assert.Equal(0x70000000u, unchecked((uint)il.UserStringToken!.Value) & 0xFF000000u);
		Assert.Equal(HelloToken(synthetic), il.ContainerToken);
		Assert.Equal("SyntheticParity", il.ModuleName);
		Assert.False(il.MatchSpans.Count == 0);
		Assert.Equal("needle", il.MatchText.Substring(il.MatchSpans[0].Start, il.MatchSpans[0].Length));

		var constants = service.CollectStringReferences(synthetic.Workspace, "Hello", kinds: StringReferenceKinds.Constant, assembly: synthetic.Assembly);
		var greeting = Assert.Single(constants, r => r.Kind == StringReferenceKind.Constant && r.Literal == "Hello \"world\"");
		Assert.Equal("\"Hello \\\"world\\\"\"", greeting.FormattedLiteral);
		Assert.False(greeting.IsVerbatim);
		Assert.Equal("Greeting", greeting.MemberName.Split(':')[0].Trim());
		Assert.Equal("SyntheticParity.Constants", greeting.TypeFullName);

		var pathConst = Assert.Single(service.CollectStringReferences(synthetic.Workspace, "C:", kinds: StringReferenceKinds.Constant, assembly: synthetic.Assembly));
		Assert.True(pathConst.IsVerbatim);
		Assert.Equal("@\"C:\\Temp\\File\"", pathConst.FormattedLiteral);

		var defaults = Assert.Single(service.CollectStringReferences(synthetic.Workspace, "default text", kinds: StringReferenceKinds.Constant, assembly: synthetic.Assembly));
		Assert.Equal("default text", defaults.Literal);
		Assert.Equal("text", defaults.ArgumentName);
		Assert.Equal("parameter", defaults.ContainerKind);
		Assert.Equal("Defaults", defaults.MemberName.Split('(')[0]);

		var attrs = service.CollectStringReferences(synthetic.Workspace, "arg", kinds: StringReferenceKinds.Attribute, assembly: synthetic.Assembly);
		Assert.Contains(attrs, r => r.Literal == "ctor arg" && r.ArgumentName == "Argument #0" && r.AttributeTypeName == "SyntheticParity.MyAttr");
		Assert.Contains(attrs, r => r.Literal == "named arg" && r.ArgumentName == "Note");
		Assert.Contains(attrs, r => r.Literal == "method arg" && r.ContainerKind == "method");
		Assert.Contains(attrs, r => r.Literal == "field arg" && r.TypeFullName == "SyntheticParity.Constants");
	}

	[Fact]
	public void RichStringSearch_OptionsRegexCaseWholeWordFormattedAndFilters()
	{
		using var synthetic = new SyntheticWorkspace();
		var service = new AssemblySearchService();

		Assert.Single(service.CollectStringReferences(synthetic.Workspace, "hello", matchCase: false, kinds: StringReferenceKinds.Constant, assembly: synthetic.Assembly));
		Assert.Empty(service.CollectStringReferences(synthetic.Workspace, "hello", matchCase: true, kinds: StringReferenceKinds.Constant, assembly: synthetic.Assembly));
		// Raw "Hello \"world\"" matches case-sensitively on its own casing.
		Assert.Single(service.CollectStringReferences(synthetic.Workspace, "Hello", matchCase: true, kinds: StringReferenceKinds.Constant, assembly: synthetic.Assembly));

		var regex = service.SearchStringReferences(synthetic.Workspace, new StringReferenceSearchOptions {
			Query = @"bulk-059\d",
			UseRegex = true,
			Assembly = synthetic.Assembly,
		});
		Assert.Null(regex.Error);
		Assert.Single(regex.References, r => r.Literal == "bulk-0599");

		var invalid = service.SearchStringReferences(synthetic.Workspace, new StringReferenceSearchOptions {
			Query = "[",
			UseRegex = true,
			Assembly = synthetic.Assembly,
		});
		Assert.NotNull(invalid.Error);
		Assert.Empty(invalid.References);

		Assert.Empty(service.CollectStringReferences(synthetic.Workspace, "crit", wholeWord: true, assembly: synthetic.Assembly));
		Assert.Single(service.CollectStringReferences(synthetic.Workspace, "needle", wholeWord: true, assembly: synthetic.Assembly));

		var formatted = service.CollectStringReferences(synthetic.Workspace, "C:\\Temp", matchFormattedString: true, kinds: StringReferenceKinds.Constant, assembly: synthetic.Assembly);
		Assert.Single(formatted, r => r.Literal == "C:\\Temp\\File");
		Assert.Equal("@\"C:\\Temp\\File\"", formatted[0].MatchText);

		var kindsFiltered = service.CollectStringReferences(synthetic.Workspace, "needle", kinds: StringReferenceKinds.Constant, assembly: synthetic.Assembly);
		Assert.Empty(kindsFiltered);
		Assert.Empty(service.CollectStringReferences(synthetic.Workspace, "needle", kinds: StringReferenceKinds.None, assembly: synthetic.Assembly));
		Assert.NotEmpty(service.CollectStringReferences(synthetic.Workspace, "needle", kinds: StringReferenceKinds.IL, assembly: synthetic.Assembly));

		var moduleFiltered = service.SearchStringReferences(synthetic.Workspace, new StringReferenceSearchOptions {
			Query = "needle",
			Module = synthetic.Assembly.Module,
			Assembly = synthetic.Assembly,
		});
		Assert.Single(moduleFiltered.References);
		var wrongModule = service.SearchStringReferences(synthetic.Workspace, new StringReferenceSearchOptions {
			Query = "needle",
			ModuleName = "DoesNotExist",
		});
		Assert.Empty(wrongModule.References);
	}

	[Fact]
	public void RichStringSearch_MultipleAssembliesScopingCancellationAndLargeMethods()
	{
		using var synthetic = new SyntheticWorkspace();
		using var workspace = new AssemblyWorkspace();
		var sample = workspace.LoadAssembly(SampleAssemblyPath);
		var other = workspace.LoadAssembly(synthetic.Path);
		var service = new AssemblySearchService();

		var all = service.SearchStringReferences(workspace, new StringReferenceSearchOptions { Query = "critical:" });
		Assert.Contains(all.References, r => r.Assembly == sample && r.Literal == "critical: ");
		var scoped = service.SearchStringReferences(workspace, new StringReferenceSearchOptions {
			Query = "critical:",
			Assembly = other,
		});
		Assert.Empty(scoped.References);

		var large = service.SearchStringReferences(workspace, new StringReferenceSearchOptions {
			Query = "bulk-0599",
			Assembly = other,
			MaxResults = 1,
		});
		Assert.Single(large.References);
		Assert.True(large.References[0].ILOffset > 0);
		Assert.False(large.Truncated);

		var limited = service.SearchStringReferences(workspace, new StringReferenceSearchOptions {
			Query = "bulk-",
			Assembly = other,
			MaxResults = 2,
		});
		Assert.Equal(2, limited.References.Count);
		Assert.True(limited.Truncated);
		Assert.True(limited.TotalCount > 2);

		using var cts = new CancellationTokenSource();
		cts.Cancel();
		Assert.Throws<OperationCanceledException>(() =>
			service.SearchStringReferences(workspace, new StringReferenceSearchOptions { Query = "bulk-" }, cts.Token));
	}

	private static int HelloToken(SyntheticWorkspace synthetic) => unchecked((int)synthetic.Hello.MDToken.Raw);

	[Fact]
	public void Analyzer_Sample_NewMethodFieldPropertyAndEventCategories()
	{
		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(SampleAssemblyPath);
		var analyzer = new AssemblyAnalyzer();

		var repoImpl = assembly.FindTypeNode("DnSpy.SampleLibrary.InMemoryTaskRepository")!;
		var addAsyncNode = repoImpl.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "AddAsync");
		var addResult = analyzer.Analyze(workspace, addAsyncNode);
		Assert.Contains(addResult.Groups, g => g.Title.StartsWith("Callees", StringComparison.Ordinal));
		Assert.Contains(addResult.Groups, g => g.Title.StartsWith("Callers", StringComparison.Ordinal));

		var iface = assembly.FindTypeNode("DnSpy.SampleLibrary.ITaskRepository")!;
		var getAllIface = iface.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "GetAllAsync");
		var getAllResult = analyzer.Analyze(workspace, getAllIface);
		var implementedBy = Group(getAllResult, "Implemented By");
		Assert.Contains(implementedBy.Items, i => i.Title.Contains("GetAllAsync", StringComparison.Ordinal) && i.Token != 0);
		Assert.Contains(implementedBy.Items, i => i.Title.Contains("InMemoryTaskRepository", StringComparison.Ordinal));
		var virtualUsedBy = Group(getAllResult, "Virtual Used By");
		Assert.Contains(virtualUsedBy.Items, i => i.Title.Contains("BuildReportAsync", StringComparison.Ordinal));
		Assert.Contains(virtualUsedBy.Items, i => i.Title.Contains("StreamAsync", StringComparison.Ordinal));

		var workItemNode = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem")!;
		var workItemResult = analyzer.Analyze(workspace, workItemNode);
		Assert.Contains(Group(workItemResult, "Instantiated By").Items, i => i.Title.Contains("ImportAsync", StringComparison.Ordinal));
		Assert.Contains(Group(workItemResult, "Exposed By").Items, i => i.Title.Contains("GetAllAsync", StringComparison.Ordinal));
		Assert.Contains(Group(workItemResult, "Extension Methods").Items, i => i.Title.Contains("Describe", StringComparison.Ordinal));
		var usedBy = Group(workItemResult, "Used By").Items;
		Assert.Contains(usedBy, i => i.Title.Contains("ITaskRepository", StringComparison.Ordinal) || i.Title.Contains("TaskBoard", StringComparison.Ordinal) || i.Title.Contains("InMemoryTaskRepository", StringComparison.Ordinal));
		Assert.Contains(usedBy, i => i.Title.Contains("_items", StringComparison.Ordinal));

		var repoIfaceResult = analyzer.Analyze(workspace, iface);
		Assert.Contains(Group(repoIfaceResult, "Subtypes").Items, i => i.Title.Contains("InMemoryTaskRepository", StringComparison.Ordinal));

		var nextIdField = repoImpl.GetChildren().First(n => n.Kind == AssemblyNodeKind.Field && n.Name == "_nextId");
		var fieldResult = analyzer.Analyze(workspace, nextIdField);
		Assert.Contains(Group(fieldResult, "Read By").Items, i => i.Title.Contains("AddAsync", StringComparison.Ordinal));
		Assert.Contains(Group(fieldResult, "Assigned By").Items, i => i.Title.Contains("AddAsync", StringComparison.Ordinal));

		var priorityProp = workItemNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Property && n.Name == "Priority");
		var propResult = analyzer.Analyze(workspace, priorityProp);
		var accessors = Group(propResult, "Accessors").Items;
		Assert.Contains(accessors, i => i.Kind == AnalysisItemKind.Accessor && i.Subtitle == "getter");
		Assert.Contains(accessors, i => i.Kind == AnalysisItemKind.Accessor && i.Subtitle == "setter");

		var itemAddedEvent = repoImpl.GetChildren().First(n => n.Kind == AssemblyNodeKind.Event && n.Name == "ItemAdded");
		var eventDefault = analyzer.Analyze(workspace, itemAddedEvent);
		Assert.Single(eventDefault.Groups); // legacy compatibility
		Assert.StartsWith("Callers", eventDefault.Groups[0].Title);
		var eventDetailed = analyzer.AnalyzeDetailed(workspace, itemAddedEvent);
		Assert.Contains(Group(eventDetailed, "Accessors").Items, i => i.Subtitle == "add");
		Assert.Contains(Group(eventDetailed, "Raised By").Items, i => i.Title.Contains("AddAsync", StringComparison.Ordinal));

		var itemRemovedEvent = repoImpl.GetChildren().First(n => n.Kind == AssemblyNodeKind.Event && n.Name == "ItemRemoved");
		var removedDetailed = analyzer.AnalyzeDetailed(workspace, itemRemovedEvent);
		Assert.Contains(Group(removedDetailed, "Raised By").Items, i => i.Title.Contains("RemoveAsync", StringComparison.Ordinal));

		var report = analyzer.AnalyzeReport(workspace, getAllIface);
		Assert.Contains(report.Sections, s => s.Category == AnalysisCategory.InterfaceMethodImplementedBy && s.CanAnalyzeFurther);
		Assert.All(report.Sections, s => Assert.False(string.IsNullOrEmpty(s.KindLabel)));
		var section = report.Sections.First(s => s.Category == AnalysisCategory.InterfaceMethodImplementedBy);
		Assert.True(AnalysisPresentation.CanAnalyzeFurther(section.Items[0]));
		Assert.False(string.IsNullOrEmpty(AnalysisPresentation.GetItemIconHint(section.Items[0])));
	}

	[Fact]
	public void Analyzer_Synthetic_OverridesAttributesSubtypesAndInstantiations()
	{
		using var synthetic = new SyntheticWorkspace();
		var analyzer = new AssemblyAnalyzer();
		var workspace = synthetic.Workspace;

		var baseNode = synthetic.Assembly.FindTypeNode("SyntheticParity.BaseShape")!;
		var baseDraw = baseNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "Draw");
		var baseResult = analyzer.Analyze(workspace, baseDraw);
		var overriddenBy = Group(baseResult, "Overridden By").Items;
		Assert.Contains(overriddenBy, i => i.Title.Contains("DerivedShape", StringComparison.Ordinal) && i.Title.Contains("Draw", StringComparison.Ordinal));

		var derivedNode = synthetic.Assembly.FindTypeNode("SyntheticParity.DerivedShape")!;
		var derivedDraw = derivedNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "Draw");
		var derivedResult = analyzer.Analyze(workspace, derivedDraw);
		var overrides = Group(derivedResult, "Overrides").Items;
		Assert.Contains(overrides, i => i.Title.Contains("BaseShape", StringComparison.Ordinal) && i.Title.Contains("Draw", StringComparison.Ordinal));

		var baseNumber = baseNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Property && n.Name == "Number");
		var basePropResult = analyzer.Analyze(workspace, baseNumber);
		Assert.Contains(Group(basePropResult, "Overridden By").Items, i => i.Title.Contains("DerivedShape", StringComparison.Ordinal) && i.Title.Contains("Number", StringComparison.Ordinal));
		Assert.Contains(Group(basePropResult, "Accessors").Items, i => i.Kind == AnalysisItemKind.Accessor && i.Subtitle == "getter");
		var derivedNumber = derivedNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Property && n.Name == "Number");
		var derivedPropResult = analyzer.Analyze(workspace, derivedNumber);
		Assert.Contains(Group(derivedPropResult, "Overrides").Items, i => i.Title.Contains("BaseShape", StringComparison.Ordinal) && i.Title.Contains("Number", StringComparison.Ordinal));

		var baseChanged = baseNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Event && n.Name == "Changed");
		var baseEventResult = analyzer.AnalyzeDetailed(workspace, baseChanged);
		Assert.Contains(Group(baseEventResult, "Overridden By").Items, i => i.Title.Contains("DerivedShape", StringComparison.Ordinal) && i.Title.Contains("Changed", StringComparison.Ordinal));
		var derivedChanged = derivedNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Event && n.Name == "Changed");
		var derivedEventResult = analyzer.AnalyzeDetailed(workspace, derivedChanged);
		Assert.Contains(Group(derivedEventResult, "Overrides").Items, i => i.Title.Contains("BaseShape", StringComparison.Ordinal) && i.Title.Contains("Changed", StringComparison.Ordinal));

		var shapeNode = synthetic.Assembly.FindTypeNode("SyntheticParity.IShape")!;
		var shapeDraw = shapeNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "Draw");
		var shapeResult = analyzer.Analyze(workspace, shapeDraw);
		Assert.Contains(Group(shapeResult, "Implemented By").Items, i => i.Title.Contains("BaseShape", StringComparison.Ordinal) && i.Title.Contains("Draw", StringComparison.Ordinal));

		var shapeTypeResult = analyzer.Analyze(workspace, shapeNode);
		var subtypes = Group(shapeTypeResult, "Subtypes").Items;
		Assert.Contains(subtypes, i => i.Title == "SyntheticParity.BaseShape");
		Assert.Contains(subtypes, i => i.Title == "SyntheticParity.DerivedShape");

		var baseTypeResult = analyzer.Analyze(workspace, baseNode);
		Assert.Contains(Group(baseTypeResult, "Instantiated By").Items, i => i.Title.Contains("Consumer", StringComparison.Ordinal) && i.Title.Contains("Make", StringComparison.Ordinal));

		var attrNode = synthetic.Assembly.FindTypeNode("SyntheticParity.MyAttr")!;
		var appliedTo = Group(analyzer.Analyze(workspace, attrNode), "Applied To").Items;
		Assert.Contains(appliedTo, i => i.Title == "SyntheticParity.Constants");
		Assert.Contains(appliedTo, i => i.Title.Contains("Hello", StringComparison.Ordinal));
		Assert.Contains(appliedTo, i => i.Title.Contains("Greeting", StringComparison.Ordinal));
		Assert.True(appliedTo.Count >= 3);
	}

	private static AnalysisGroup Group(AnalysisResult result, string titlePrefix)
	{
		var group = result.Groups.FirstOrDefault(g => g.Title.StartsWith(titlePrefix, StringComparison.Ordinal));
		Assert.NotNull(group);
		return group!;
	}
}
