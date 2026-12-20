using System.Runtime.Loader;
using BindingFlags = System.Reflection.BindingFlags;
using Assembly = System.Reflection.Assembly;
using AssemblyName = System.Reflection.AssemblyName;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using Xunit;
using dnSpySample = DnSpy.SampleLibrary;

namespace DnSpy.Core.Tests;

public sealed class MetadataEditorTests
{
	private static string CreateTempDir() =>
		Path.Combine(Path.GetTempPath(), "dnspy-metadata-tests", Guid.NewGuid().ToString("N"));

	private static void TryDeleteDirectory(string path)
	{
		try
		{
			if (Directory.Exists(path))
				Directory.Delete(path, recursive: true);
		}
		catch
		{
			// best effort
		}
	}

	private sealed class Session : IDisposable
	{
		public string Dir { get; }
		public string AssemblyPath { get; }
		public AssemblyWorkspace Workspace { get; }
		public LoadedAssembly Assembly { get; }
		public MetadataEditor Editor { get; } = new();

		public Session()
		{
			Dir = CreateTempDir();
			Directory.CreateDirectory(Dir);
			AssemblyPath = Path.Combine(Dir, "DnSpy.SampleLibrary.dll");
			File.Copy(typeof(dnSpySample.TaskBoard).Assembly.Location, AssemblyPath, overwrite: true);
			Workspace = new AssemblyWorkspace();
			Assembly = Workspace.LoadAssembly(AssemblyPath);
		}

		public LoadedAssembly ReloadFresh()
		{
			var bytes = Assembly.GetInMemoryModuleBytes();
			Assert.NotNull(bytes);
			Assert.NotEmpty(bytes!);
			var copy = Path.Combine(Dir, "reload-" + Guid.NewGuid().ToString("N") + ".dll");
			File.WriteAllBytes(copy, bytes);
			return Workspace.LoadAssembly(copy, new AssemblyLoadOptions { LoadSymbols = false });
		}

		public ModuleDefMD LoadSavedModule()
		{
			var bytes = Assembly.GetInMemoryModuleBytes();
			Assert.NotNull(bytes);
			return ModuleDefMD.Load(bytes!, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
		}

		public string WriteSavedAssembly()
		{
			var bytes = Assembly.GetInMemoryModuleBytes();
			Assert.NotNull(bytes);
			var path = Path.Combine(Dir, "saved-" + Guid.NewGuid().ToString("N") + ".dll");
			File.WriteAllBytes(path, bytes!);
			return path;
		}

		public void Dispose()
		{
			Workspace.Dispose();
			TryDeleteDirectory(Dir);
		}
	}

	private sealed class CollectibleContext : AssemblyLoadContext
	{
		public CollectibleContext() : base("MetadataEditorTests_" + Guid.NewGuid().ToString("N"), isCollectible: true) { }
		protected override Assembly? Load(AssemblyName assemblyName) => null;
	}

	private static Assembly LoadIntoAlc(string path, out CollectibleContext alc)
	{
		alc = new CollectibleContext();
		return alc.LoadFromAssemblyPath(path);
	}

	private static TypeDef? FindType(ModuleDef module, string ns, string name) =>
		module.Types.FirstOrDefault(t => t.Namespace == ns && t.Name == name);

	private static TypeDef? FindType(ModuleDef module, string name) =>
		module.GetTypes().FirstOrDefault(t => t.Name == name);

	private static void AssertValidSavedModule(ModuleDef module)
	{
		Assert.DoesNotContain(module.GetTypes(), t =>
			(t.Name?.String ?? "").StartsWith("dummy_ptr", StringComparison.OrdinalIgnoreCase) ||
			(t.Name?.String ?? "").StartsWith("dummy.", StringComparison.OrdinalIgnoreCase) ||
			((t.Name?.String ?? "").StartsWith("{", StringComparison.Ordinal) && t.Name?.String.EndsWith("}", StringComparison.Ordinal) == true));
	}

	// ---------------------------------------------------------------------
	// Type name parser
	// ---------------------------------------------------------------------

	[Fact]
	public void TypeNameParser_HandlesPrimitivesArraysGenericsNullableByRefPointerAndNoise()
	{
		using var s = new Session();
		var m = s.Assembly.Module;
		Assert.Equal(ElementType.I4, TypeNameParser.ParseTypeSig("int", m).ElementType);
		Assert.Equal(ElementType.I4, TypeNameParser.ParseTypeSig("System.Int32", m).ElementType);
		Assert.Equal(ElementType.String, TypeNameParser.ParseTypeSig("string", m).ElementType);
		Assert.IsAssignableFrom<SZArraySig>(TypeNameParser.ParseTypeSig("int[]", m));
		var arr2 = Assert.IsAssignableFrom<ArraySig>(TypeNameParser.ParseTypeSig("string[,]", m));
		Assert.Equal(2u, arr2.Rank);
		Assert.IsAssignableFrom<PtrSig>(TypeNameParser.ParseTypeSig("byte*", m));
		Assert.IsAssignableFrom<ByRefSig>(TypeNameParser.ParseTypeSig("ref int", m));
		Assert.IsAssignableFrom<ByRefSig>(TypeNameParser.ParseTypeSig("out string", m));
		var list = Assert.IsAssignableFrom<GenericInstSig>(TypeNameParser.ParseTypeSig("List<string>", m));
		Assert.Single(list.GenericArguments);
		Assert.Equal("System.Collections.Generic.List`1", list.GenericType?.TypeDefOrRef?.FullName);
		var dict = Assert.IsAssignableFrom<GenericInstSig>(TypeNameParser.ParseTypeSig("Dictionary<string, int>", m));
		Assert.Equal(2, dict.GenericArguments.Count);
		var nullable = Assert.IsAssignableFrom<GenericInstSig>(TypeNameParser.ParseTypeSig("int?", m));
		Assert.Equal("System.Nullable`1", nullable.GenericType?.TypeDefOrRef?.FullName);
		var workItem = Assert.IsAssignableFrom<ClassSig>(TypeNameParser.ParseTypeSig("DnSpy.SampleLibrary.WorkItem", m));
		Assert.Equal("WorkItem", workItem.TypeDefOrRef?.Name);
		var priority = Assert.IsAssignableFrom<ValueTypeSig>(TypeNameParser.ParseTypeSig("DnSpy.SampleLibrary.Priority", m));
		Assert.Equal("Priority", priority.TypeDefOrRef?.Name);
		Assert.Throws<TypeNameParseException>(() => TypeNameParser.ParseTypeSig("", m));
		Assert.Throws<TypeNameParseException>(() => TypeNameParser.ParseTypeSig("int[]]", m));
		Assert.Throws<TypeNameParseException>(() => TypeNameParser.ParseTypeSig("List<>", m));
		Assert.False(TypeNameParser.TryParseTypeSig("void", m, null, null, allowVoid: false, out _, out var error));
		Assert.NotNull(error);
		var qualified = Assert.IsAssignableFrom<TypeDefOrRefSig>(TypeNameParser.ParseTypeSig("My.External.Type, System.Runtime", m));
		Assert.Equal("Type", qualified.TypeDefOrRef?.Name);
		Assert.Equal("My.External", qualified.TypeDefOrRef?.Namespace);
	}

	// ---------------------------------------------------------------------
	// Types
	// ---------------------------------------------------------------------

	[Fact]
	public void CreateType_WithGenericParamsAndMethod_RoundTripsAndRunsInCollectibleAlc()
	{
		using var s = new Session();
		var result = s.Editor.CreateType(s.Assembly, new TypeDefOptions
		{
			Namespace = "Generated",
			Name = "Box",
			Attributes = TypeAttributes.Public | TypeAttributes.AutoLayout | TypeAttributes.Class | TypeAttributes.AnsiClass | TypeAttributes.BeforeFieldInit,
			BaseType = "System.Object",
			GenericParameters = { new GenericParamOptions { Name = "T", ReferenceTypeConstraint = true } },
		});
		Assert.True(result.Success, result.Error);
		Assert.NotNull(result.Token);
		Assert.Equal("Generated.Box`1", result.FullName);
		var typeNode = s.Assembly.FindTypeNode("Generated.Box`1");
		Assert.NotNull(typeNode);

		var methodResult = s.Editor.CreateMethod(s.Assembly, result.Token!.Value, new MethodDefOptions
		{
			Name = "Ping",
			Attributes = MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
			ReturnType = "void",
			Parameters =
			{
				new ParameterOptions { Name = "value", Type = "T" },
				new ParameterOptions { Name = "count", Type = "int", Attributes = ParamAttributes.Optional, HasDefault = true, DefaultValue = 7 },
			},
		});
		Assert.True(methodResult.Success, methodResult.Error);
		Assert.NotNull(methodResult.Token);

		var fieldResult = s.Editor.CreateField(s.Assembly, result.Token!.Value, new FieldDefOptions
		{
			Name = "DefaultValue",
			Attributes = FieldAttributes.Public | FieldAttributes.Static,
			FieldType = "System.String",
			HasConstant = true,
			ConstantValue = "hello",
		});
		Assert.True(fieldResult.Success, fieldResult.Error);

		Assert.True(s.Assembly.IsDirty);
		Assert.True(s.Assembly.HasInMemoryEdits);
		using var saved = s.LoadSavedModule();
		AssertValidSavedModule(saved);
		var savedType = FindType(saved, "Generated", "Box`1");
		Assert.NotNull(savedType);
		Assert.True(savedType!.GenericParameters.Count == 1);
		Assert.Equal("T", savedType.GenericParameters[0].Name);
		Assert.True(savedType.GenericParameters[0].HasReferenceTypeConstraint);
		var savedMethod = savedType.Methods.First(m => m.Name == "Ping");
		Assert.Equal("System.Void", savedMethod.ReturnType.FullName);
		Assert.Equal(2, savedMethod.MethodSig?.Params.Count);
		Assert.Equal("T", savedMethod.MethodSig!.Params[0].TypeName);
		Assert.Equal("count", savedMethod.ParamDefs[1].Name);
		Assert.True(savedMethod.ParamDefs[1].HasDefault);
		Assert.Equal(7, savedMethod.ParamDefs[1].Constant.Value);
		var savedField = savedType.Fields.First(f => f.Name == "DefaultValue");
		Assert.Equal("hello", savedField.Constant.Value);
		Assert.True(savedField.IsLiteral || savedField.HasDefault);

		// Load into a collectible ALC to prove the metadata/IL is runnable.
		var path = s.WriteSavedAssembly();
		var asm = LoadIntoAlc(path, out var alc);
		try
		{
			var openType = asm.GetType("Generated.Box`1");
			Assert.NotNull(openType);
			var runtimeType = openType!.MakeGenericType(typeof(string));
			var ping = runtimeType.GetMethod("Ping", BindingFlags.Public | BindingFlags.Static);
			Assert.NotNull(ping);
			var args = new object?[] { "x", 7 };
			var invoke = ping!.Invoke(null, args);
			Assert.Null(invoke);
		}
		finally
		{
			alc.Unload();
		}
	}

	[Fact]
	public void CreateNestedType_AndEditType_RoundTrip()
	{
		using var s = new Session();
		var board = s.Assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard");
		Assert.NotNull(board);
		var created = s.Editor.CreateType(s.Assembly, new TypeDefOptions
		{
			Namespace = "",
			Name = "NestedHelper",
			Attributes = TypeAttributes.NestedPublic | TypeAttributes.AutoLayout | TypeAttributes.Class | TypeAttributes.AnsiClass,
			BaseType = "System.Object",
		}, board!.Token);
		Assert.True(created.Success, created.Error);
		var boardType = Assert.IsAssignableFrom<TypeDef>(s.Assembly.FindNodeByToken(board.Token)!.MetadataObject);
		Assert.Contains(boardType.NestedTypes, t => t.Name == "NestedHelper");
		Assert.NotNull(s.Assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard/NestedHelper"));

		var nestedNode = s.Assembly.FindNodeByToken(created.Token!.Value);
		Assert.NotNull(nestedNode);
		var edited = s.Editor.EditType(s.Assembly, created.Token!.Value, new TypeDefOptions
		{
			Namespace = "",
			Name = "NestedHelperRenamed",
			Attributes = TypeAttributes.NestedPrivate | TypeAttributes.AutoLayout | TypeAttributes.Class | TypeAttributes.AnsiClass,
			BaseType = "System.Object",
			GenericParameters = { new GenericParamOptions { Name = "T" } },
			Interfaces = { "System.IDisposable" },
		});
		Assert.True(edited.Success, edited.Error);
		Assert.Equal(created.Token, edited.Token);
		var savedType = FindType(s.Assembly.Module, "NestedHelperRenamed`1");
		Assert.NotNull(savedType);
		Assert.True(savedType!.IsNestedPrivate);
		Assert.Single(savedType.GenericParameters);

		// Delete the nested type (it has no references) and check for dummy rows.
		var deleted = s.Editor.DeleteType(s.Assembly, created.Token!.Value);
		Assert.True(deleted.Success, deleted.Error);
		Assert.Null(FindType(s.Assembly.Module, "NestedHelperRenamed`1"));
		using var saved = s.LoadSavedModule();
		AssertValidSavedModule(saved);
		Assert.Null(FindType(saved, "NestedHelperRenamed`1"));
	}

	[Fact]
	public void EditType_RenameWorkItem_PreservesTokenAndRoundTrips()
	{
		using var s = new Session();
		var node = s.Assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem");
		Assert.NotNull(node);
		var token = node!.Token;
		var result = s.Editor.EditType(s.Assembly, token, new TypeDefOptions
		{
			Namespace = "DnSpy.SampleLibrary",
			Name = "WorkItemRenamed",
			Attributes = TypeAttributes.Public | TypeAttributes.SequentialLayout | TypeAttributes.Class | TypeAttributes.AnsiClass | TypeAttributes.BeforeFieldInit,
			BaseType = "System.Object",
		});
		Assert.True(result.Success, result.Error);
		Assert.Equal(token, result.Token);
		Assert.Null(s.Assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem"));
		Assert.NotNull(s.Assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItemRenamed"));
		using var saved = s.LoadSavedModule();
		AssertValidSavedModule(saved);
		var savedType = FindType(saved, "DnSpy.SampleLibrary", "WorkItemRenamed");
		Assert.NotNull(savedType);
		Assert.Equal(token, (int)savedType!.MDToken.Raw);
		Assert.True(savedType.IsSequentialLayout);
		// Existing members and IL bodies survive.
		Assert.Contains(savedType.Methods, m => m.Name == "IsOverdue" && m.Body?.Instructions.Count > 0);
	}

	[Fact]
	public void DeleteType_RemovesUnreferencedTypeCleanly_AndRejectsReferencedTypeWithoutMutation()
	{
		using var s = new Session();
		var created = s.Editor.CreateType(s.Assembly, new TypeDefOptions
		{
			Namespace = "Generated",
			Name = "Temporary",
			Attributes = TypeAttributes.Public | TypeAttributes.AutoLayout | TypeAttributes.Class | TypeAttributes.AnsiClass,
			BaseType = "System.Object",
		});
		Assert.True(created.Success, created.Error);
		var beforeDeleteBytes = s.Assembly.GetInMemoryModuleBytes()!.ToArray();
		var deleted = s.Editor.DeleteType(s.Assembly, created.Token!.Value);
		Assert.True(deleted.Success, deleted.Error);
		Assert.Null(FindType(s.Assembly.Module, "Generated.Temporary"));
		using (var saved = s.LoadSavedModule())
			AssertValidSavedModule(saved);

		// Deleting a referenced type must fail and leave the live model untouched.
		var workItem = s.Assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem");
		Assert.NotNull(workItem);
		var beforeBytes = s.Assembly.GetInMemoryModuleBytes()!.ToArray();
		var beforeModule = s.Assembly.Module;
		var fail = s.Editor.DeleteType(s.Assembly, workItem!.Token);
		Assert.False(fail.Success);
		Assert.Contains("referenced", fail.Error, StringComparison.OrdinalIgnoreCase);
		Assert.Same(beforeModule, s.Assembly.Module);
		Assert.Equal(beforeBytes, s.Assembly.GetInMemoryModuleBytes());
		_ = beforeDeleteBytes;
	}

	[Fact]
	public void DuplicateType_DeepClonesMembersBodiesAndNestedTypes()
	{
		using var s = new Session();
		var source = s.Assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem");
		Assert.NotNull(source);
		var sourceToken = source!.Token;
		var result = s.Editor.DuplicateType(s.Assembly, sourceToken, new DuplicateOptions { Name = "WorkItemCopy", Namespace = "DnSpy.SampleLibrary" });
		Assert.True(result.Success, result.Error);
		Assert.NotNull(result.Token);
		Assert.NotEqual(sourceToken, result.Token);
		var sourceType = FindType(s.Assembly.Module, "DnSpy.SampleLibrary", "WorkItem")!;
		var copy = Assert.IsAssignableFrom<TypeDef>(s.Assembly.FindNodeByToken(result.Token!.Value)!.MetadataObject);
		Assert.Equal("WorkItemCopy", copy.Name.String);
		Assert.Equal(sourceType.Fields.Count, copy.Fields.Count);
		Assert.Equal(sourceType.Methods.Count, copy.Methods.Count);
		Assert.NotSame(sourceType.Methods[0], copy.Methods[0]);
		var copiedTitle = copy.Properties.First(p => p.Name == "Title");
		var originalTitle = sourceType.Properties.First(p => p.Name == "Title");
		Assert.NotSame(originalTitle.GetMethod, copiedTitle.GetMethod);
		Assert.Equal(copiedTitle.GetMethod, copy.Methods.First(m => m.Name == "get_Title"));
		Assert.True(copiedTitle.GetMethod!.IsGetter);
		Assert.True(originalTitle.GetMethod!.IsGetter);
		var savedMethod = copy.Methods.First(m => m.Name == "IsOverdue");
		Assert.NotNull(savedMethod.Body);
		Assert.NotEmpty(savedMethod.Body!.Instructions);
		Assert.NotSame(sourceType.Methods.First(m => m.Name == "IsOverdue").Body, savedMethod.Body);

		// Duplicate a type with nested async state-machine types too.
		var boardNode = s.Assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard");
		var boardDup = s.Editor.DuplicateType(s.Assembly, boardNode!.Token, new DuplicateOptions { Name = "TaskBoardCopy" });
		Assert.True(boardDup.Success, boardDup.Error);
		var boardCopy = Assert.IsAssignableFrom<TypeDef>(s.Assembly.FindNodeByToken(boardDup.Token!.Value)!.MetadataObject);
		Assert.NotEmpty(boardCopy.NestedTypes);

		// Duplicate name conflict is rejected without mutation.
		var conflict = s.Editor.DuplicateType(s.Assembly, sourceToken, new DuplicateOptions { Name = "WorkItemCopy", Namespace = "DnSpy.SampleLibrary" });
		Assert.False(conflict.Success);
		Assert.Contains("already exists", conflict.Error, StringComparison.OrdinalIgnoreCase);

		using var saved = s.LoadSavedModule();
		AssertValidSavedModule(saved);
		var savedCopy = FindType(saved, "DnSpy.SampleLibrary", "WorkItemCopy");
		Assert.NotNull(savedCopy);
		Assert.NotNull(FindType(saved, "DnSpy.SampleLibrary", "TaskBoardCopy"));

		var path = s.WriteSavedAssembly();
		var asm = LoadIntoAlc(path, out var alc);
		try
		{
			var rt = asm.GetType("DnSpy.SampleLibrary.WorkItemCopy");
			Assert.NotNull(rt);
			var prop = rt!.GetProperty("Title");
			Assert.NotNull(prop);
			var instance = Activator.CreateInstance(rt, 1, "hello", Enum.ToObject(asm.GetType("DnSpy.SampleLibrary.Priority")!, 1));
			Assert.NotNull(instance);
			Assert.Equal("hello", prop!.GetValue(instance));
			prop.SetValue(instance, "world");
			Assert.Equal("world", prop.GetValue(instance));
			var isOverdue = rt.GetMethod("IsOverdue");
			Assert.NotNull(isOverdue);
			Assert.Equal(false, isOverdue!.Invoke(instance, new object[] { DateTime.UtcNow }));
			Assert.NotNull(asm.GetType("DnSpy.SampleLibrary.TaskBoardCopy"));
		}
		finally
		{
			alc.Unload();
		}
	}

	// ---------------------------------------------------------------------
	// Methods
	// ---------------------------------------------------------------------

	[Fact]
	public void Method_CreateEditDeleteDuplicate_RoundTrips()
	{
		using var s = new Session();
		var boardToken = s.Assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!.Token;
		var create = s.Editor.CreateMethod(s.Assembly, boardToken, new MethodDefOptions
		{
			Name = "Compute",
			Attributes = MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
			ReturnType = "int",
			Parameters =
			{
				new ParameterOptions { Name = "a", Type = "int" },
				new ParameterOptions { Name = "b", Type = "string" },
			},
			GenericParameters = { new GenericParamOptions { Name = "T", DefaultConstructorConstraint = true } },
		});
		Assert.True(create.Success, create.Error);
		var methodToken = create.Token!.Value;
		var method = Assert.IsAssignableFrom<MethodDef>(s.Assembly.FindNodeByToken(methodToken)!.MetadataObject);
		Assert.NotNull(method.Body);
		Assert.Contains(method.Body!.Instructions, i => i.OpCode == OpCodes.Throw);
		Assert.Single(method.GenericParameters);
		Assert.Equal("T", method.GenericParameters[0].Name);
		Assert.True(method.GenericParameters[0].HasDefaultConstructorConstraint);

		// Edit: rename, add a param, change return type and impl flags; body IL must stay and token preserved.
		var bodyBefore = method.Body.Instructions.Select(i => i.OpCode.Code).ToArray();
		var edit = s.Editor.EditMethod(s.Assembly, methodToken, new MethodDefOptions
		{
			Name = "ComputeEdited",
			Attributes = MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig,
			ImplAttributes = MethodImplAttributes.IL | MethodImplAttributes.Managed | MethodImplAttributes.NoInlining,
			ReturnType = "string",
			Parameters =
			{
				new ParameterOptions { Name = "a", Type = "int" },
				new ParameterOptions { Name = "c", Type = "bool", Attributes = ParamAttributes.In },
			},
			GenericParameters = { new GenericParamOptions { Name = "T", DefaultConstructorConstraint = true }, new GenericParamOptions { Name = "U" } },
		});
		Assert.True(edit.Success, edit.Error);
		Assert.Equal(methodToken, edit.Token);
		var edited = Assert.IsAssignableFrom<MethodDef>(s.Assembly.FindNodeByToken(methodToken)!.MetadataObject);
		Assert.Equal("ComputeEdited", edited.Name.String);
		Assert.Equal(MethodAttributes.Assembly, edited.Access);
		Assert.True(edited.IsNoInlining);
		Assert.Equal("System.String", edited.ReturnType.FullName);
		Assert.Equal(new[] { "a", "c" }, edited.ParamDefs.Where(p => p.Sequence > 0).Select(p => p.Name.String));
		Assert.True(edited.ParamDefs.First(p => p.Name == "c").IsIn);
		Assert.Equal(2, edited.GenericParameters.Count);
		Assert.Equal(bodyBefore, edited.Body!.Instructions.Select(i => i.OpCode.Code).ToArray());

		// Duplicate: new name, new body instruction instances, same signature.
		var dup = s.Editor.DuplicateMethod(s.Assembly, methodToken, new DuplicateOptions { Name = "ComputeCopy" });
		Assert.True(dup.Success, dup.Error);
		var copy = Assert.IsAssignableFrom<MethodDef>(s.Assembly.FindNodeByToken(dup.Token!.Value)!.MetadataObject);
		Assert.Equal("ComputeCopy", copy.Name.String);
		Assert.NotNull(copy.Body);
		Assert.NotSame(edited.Body, copy.Body);
		Assert.NotSame(edited.Body!.Instructions[0], copy.Body!.Instructions[0]);
		Assert.Equal(edited.Body.Instructions.Count, copy.Body.Instructions.Count);
		Assert.Equal(2, copy.GenericParameters.Count);

		using (var saved = s.LoadSavedModule())
		{
			AssertValidSavedModule(saved);
			var savedType = FindType(saved, "DnSpy.SampleLibrary", "TaskBoard")!;
			Assert.Contains(savedType.Methods, m => m.Name == "ComputeEdited" && m.GenericParameters.Count == 2);
			Assert.Contains(savedType.Methods, m => m.Name == "ComputeCopy");
		}

		// Delete the duplicate; then deleting a referenced method must fail without mutation.
		var del = s.Editor.DeleteMethod(s.Assembly, dup.Token!.Value);
		Assert.True(del.Success, del.Error);
		Assert.Null(s.Assembly.FindNodeByToken(dup.Token!.Value));
		using (var saved = s.LoadSavedModule())
		{
			AssertValidSavedModule(saved);
			Assert.DoesNotContain(FindType(saved, "DnSpy.SampleLibrary", "TaskBoard")!.Methods, m => m.Name == "ComputeCopy");
		}
		var notify = Assert.IsAssignableFrom<MethodDef>(s.Assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "Notify").MetadataObject);
		var beforeBytes = s.Assembly.GetInMemoryModuleBytes()!.ToArray();
		var beforeModule = s.Assembly.Module;
		var fail = s.Editor.DeleteMethod(s.Assembly, (int)notify.MDToken.Raw);
		Assert.False(fail.Success);
		Assert.Contains("referenced", fail.Error, StringComparison.OrdinalIgnoreCase);
		Assert.Same(beforeModule, s.Assembly.Module);
		Assert.Equal(beforeBytes, s.Assembly.GetInMemoryModuleBytes());
	}

	[Fact]
	public void CreateVoidMethod_ExecutesInCollectibleAlc()
	{
		using var s = new Session();
		var boardType = Assert.IsAssignableFrom<TypeDef>(s.Assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!.MetadataObject);
		var create = s.Editor.CreateMethod(s.Assembly, (int)boardType.MDToken.Raw, new MethodDefOptions
		{
			Name = "MetadataNoOp",
			Attributes = MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
			ReturnType = "void",
		});
		Assert.True(create.Success, create.Error);
		var path = s.WriteSavedAssembly();
		var fileCopy = Path.Combine(s.Dir, "run-" + Guid.NewGuid().ToString("N") + ".dll");
		File.Copy(path, fileCopy);
		// Ensure assembly identity/name does not clash with the loaded sample by using a fresh ALC.
		var asm = LoadIntoAlc(fileCopy, out var alc);
		try
		{
			var rt = asm.GetType("DnSpy.SampleLibrary.TaskBoard");
			var method = rt!.GetMethod("MetadataNoOp", BindingFlags.Public | BindingFlags.Static);
			Assert.NotNull(method);
			Assert.Null(method!.Invoke(null, null));
		}
		finally
		{
			alc.Unload();
		}
	}

	// ---------------------------------------------------------------------
	// Fields
	// ---------------------------------------------------------------------

	[Fact]
	public void Field_CreateEditDeleteDuplicate_IncludesConstants()
	{
		using var s = new Session();
		var token = s.Assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!.Token;

		var createInt = s.Editor.CreateField(s.Assembly, token, new FieldDefOptions
		{
			Name = "Answer",
			Attributes = FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal,
			FieldType = "int",
			HasConstant = true,
			ConstantValue = 42,
		});
		Assert.True(createInt.Success, createInt.Error);
		var createStr = s.Editor.CreateField(s.Assembly, token, new FieldDefOptions
		{
			Name = "Banner",
			Attributes = FieldAttributes.Public | FieldAttributes.Static,
			FieldType = "string",
			HasConstant = true,
			ConstantValue = "hello",
			ConstantType = ElementType.String,
		});
		Assert.True(createStr.Success, createStr.Error);
		var fieldToken = createInt.Token!.Value;
		var field = Assert.IsAssignableFrom<FieldDef>(s.Assembly.FindNodeByToken(fieldToken)!.MetadataObject);
		Assert.Equal("Answer", field.Name.String);
		Assert.Equal(ElementType.I4, field.Constant.Type);
		Assert.Equal(42, field.Constant.Value);
		Assert.True(field.IsLiteral);

		var edit = s.Editor.EditField(s.Assembly, fieldToken, new FieldDefOptions
		{
			Name = "AnswerEdited",
			Attributes = FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal,
			FieldType = "long",
			HasConstant = true,
			ConstantValue = 100L,
		});
		Assert.True(edit.Success, edit.Error);
		Assert.Equal(fieldToken, edit.Token);
		var edited = Assert.IsAssignableFrom<FieldDef>(s.Assembly.FindNodeByToken(fieldToken)!.MetadataObject);
		Assert.Equal("AnswerEdited", edited.Name.String);
		Assert.Equal("System.Int64", edited.FieldType.FullName);
		Assert.Equal(100L, edited.Constant.Value);

		var dup = s.Editor.DuplicateField(s.Assembly, fieldToken, new DuplicateOptions { Name = "AnswerCopy" });
		Assert.True(dup.Success, dup.Error);
		var copy = Assert.IsAssignableFrom<FieldDef>(s.Assembly.FindNodeByToken(dup.Token!.Value)!.MetadataObject);
		Assert.Equal("AnswerCopy", copy.Name.String);
		Assert.Equal(100L, copy.Constant.Value);

		using (var saved = s.LoadSavedModule())
		{
			AssertValidSavedModule(saved);
			var savedType = FindType(saved, "DnSpy.SampleLibrary", "TaskBoard")!;
			var savedInt = savedType.Fields.First(f => f.Name == "AnswerEdited");
			Assert.Equal(100L, savedInt.Constant.Value);
			Assert.Equal(ElementType.I8, savedInt.Constant.Type);
			var savedStr = savedType.Fields.First(f => f.Name == "Banner");
			Assert.Equal("hello", savedStr.Constant.Value);
			Assert.True(savedStr.HasDefault);
			Assert.Contains(savedType.Fields, f => f.Name == "AnswerCopy" && f.Constant.Value is 100L);
		}

		var del = s.Editor.DeleteField(s.Assembly, dup.Token!.Value);
		Assert.True(del.Success, del.Error);
		Assert.Null(s.Assembly.FindNodeByToken(dup.Token!.Value));
		using (var saved = s.LoadSavedModule())
			Assert.DoesNotContain(FindType(saved, "DnSpy.SampleLibrary", "TaskBoard")!.Fields, f => f.Name == "AnswerCopy");

		// Referenced field deletion fails cleanly.
		var listeners = Assert.IsAssignableFrom<FieldDef>(s.Assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!.GetChildren().First(n => n.Kind == AssemblyNodeKind.Field && n.Name == "_listeners").MetadataObject);
		var beforeBytes = s.Assembly.GetInMemoryModuleBytes()!.ToArray();
		var beforeModule = s.Assembly.Module;
		var fail = s.Editor.DeleteField(s.Assembly, (int)listeners.MDToken.Raw);
		Assert.False(fail.Success);
		Assert.Contains("referenced", fail.Error, StringComparison.OrdinalIgnoreCase);
		Assert.Same(beforeModule, s.Assembly.Module);
		Assert.Equal(beforeBytes, s.Assembly.GetInMemoryModuleBytes());
	}

	// ---------------------------------------------------------------------
	// Properties
	// ---------------------------------------------------------------------

	[Fact]
	public void Property_CreateEditDeleteAndDuplicate_UpdatesMethodSemantics()
	{
		using var s = new Session();
		var boardType = Assert.IsAssignableFrom<TypeDef>(s.Assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!.MetadataObject);
		var typeToken = (int)boardType.MDToken.Raw;
		var getterCreate = s.Editor.CreateMethod(s.Assembly, typeToken, new MethodDefOptions
		{
			Name = "get_Label",
			Attributes = MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName,
			ReturnType = "string",
		});
		Assert.True(getterCreate.Success, getterCreate.Error);
		var setterCreate = s.Editor.CreateMethod(s.Assembly, typeToken, new MethodDefOptions
		{
			Name = "set_Label",
			Attributes = MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName,
			ReturnType = "void",
			Parameters = { new ParameterOptions { Name = "value", Type = "string" } },
		});
		Assert.True(setterCreate.Success, setterCreate.Error);
		var getterToken = getterCreate.Token!.Value;
		var setterToken = setterCreate.Token!.Value;

		var create = s.Editor.CreateProperty(s.Assembly, typeToken, new PropertyDefOptions
		{
			Name = "Label",
			Attributes = (PropertyAttributes)0,
			ReturnType = "string",
			HasThis = true,
			GetterMethodToken = getterToken,
			SetterMethodToken = setterToken,
		});
		Assert.True(create.Success, create.Error);
		var propToken = create.Token!.Value;
		var prop = Assert.IsAssignableFrom<PropertyDef>(s.Assembly.FindNodeByToken(propToken)!.MetadataObject);
		Assert.Equal("Label", prop.Name.String);
		Assert.Equal(getterToken, (int)prop.GetMethod!.MDToken.Raw);
		Assert.Equal(setterToken, (int)prop.SetMethod!.MDToken.Raw);
		Assert.True(prop.GetMethod.IsGetter);
		Assert.True(prop.SetMethod.IsSetter);
		Assert.Equal(getterToken, (int)Assert.IsAssignableFrom<MethodDef>(s.Assembly.FindNodeByToken(getterToken)!.MetadataObject).DeclaringType.Methods.First(m => m.Name == "get_Label").MDToken.Raw);

		// Edit: rename property and drop setter.
		var edit = s.Editor.EditProperty(s.Assembly, propToken, new PropertyDefOptions
		{
			Name = "Label2",
			Attributes = (PropertyAttributes)0,
			ReturnType = "string",
			HasThis = true,
			GetterMethodToken = getterToken,
		});
		Assert.True(edit.Success, edit.Error);
		Assert.Equal(propToken, edit.Token);
		var edited = Assert.IsAssignableFrom<PropertyDef>(s.Assembly.FindNodeByToken(propToken)!.MetadataObject);
		Assert.Equal("Label2", edited.Name.String);
		Assert.Null(edited.SetMethod);
		Assert.False(Assert.IsAssignableFrom<MethodDef>(s.Assembly.FindNodeByToken(setterToken)!.MetadataObject).IsSetter);

		using (var saved = s.LoadSavedModule())
		{
			AssertValidSavedModule(saved);
			var savedType = FindType(saved, "DnSpy.SampleLibrary", "TaskBoard")!;
			var savedProp = savedType.Properties.First(p => p.Name == "Label2");
			Assert.Equal("get_Label", savedProp.GetMethod?.Name);
			Assert.Null(savedProp.SetMethod);
		}

		// Delete keeps accessor methods but clears MethodSemantics flags.
		var del = s.Editor.DeleteProperty(s.Assembly, propToken);
		Assert.True(del.Success, del.Error);
		Assert.DoesNotContain(s.Assembly.Module.GetTypes().SelectMany(t => t.Properties), p => p.Name == "Label2");
		var getterNode = s.Assembly.EnumerateAllNodes().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "get_Label");
		var getter = Assert.IsAssignableFrom<MethodDef>(getterNode.MetadataObject);
		Assert.False(getter.IsGetter);
		using (var saved = s.LoadSavedModule())
		{
			AssertValidSavedModule(saved);
			var savedType = FindType(saved, "DnSpy.SampleLibrary", "TaskBoard")!;
			Assert.DoesNotContain(savedType.Properties, p => p.Name == "Label2");
			Assert.Contains(savedType.Methods, m => m.Name == "get_Label" && !m.IsGetter);
		}

		// Duplicate an existing property: clones accessors with get_/set_ + new name and keeps original intact.
		var workItemNode = s.Assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem")!;
		var titleNode = workItemNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Property && n.Name == "Title");
		var dup = s.Editor.DuplicateProperty(s.Assembly, titleNode.Token, new DuplicateOptions { Name = "TitleCopy" });
		Assert.True(dup.Success, dup.Error);
		var workItem = Assert.IsAssignableFrom<TypeDef>(s.Assembly.FindNodeByToken(workItemNode.Token)!.MetadataObject);
		var copy = workItem.Properties.First(p => p.Name == "TitleCopy");
		var original = workItem.Properties.First(p => p.Name == "Title");
		Assert.Equal("get_TitleCopy", copy.GetMethod?.Name?.String);
		Assert.Equal("set_TitleCopy", copy.SetMethod?.Name?.String);
		Assert.NotSame(original.GetMethod, copy.GetMethod);
		Assert.True(original.GetMethod!.IsGetter);
		Assert.True(original.SetMethod!.IsSetter);
		Assert.True(copy.GetMethod!.IsGetter);
		Assert.True(copy.SetMethod!.IsSetter);
		Assert.Contains(workItem.Methods, m => m.Name == "get_TitleCopy");
		Assert.Contains(workItem.Methods, m => m.Name == "set_TitleCopy");

		using (var saved = s.LoadSavedModule())
		{
			AssertValidSavedModule(saved);
			var savedType = FindType(saved, "DnSpy.SampleLibrary", "WorkItem")!;
			Assert.Contains(savedType.Properties, p => p.Name == "Title" && p.GetMethod?.Name == "get_Title");
			Assert.Contains(savedType.Properties, p => p.Name == "TitleCopy" && p.GetMethod?.Name == "get_TitleCopy" && p.SetMethod?.Name == "set_TitleCopy");
		}
		var path = s.WriteSavedAssembly();
		var asm = LoadIntoAlc(path, out var alc);
		try
		{
			var rt = asm.GetType("DnSpy.SampleLibrary.WorkItem")!;
			var inst = Activator.CreateInstance(rt, 3, "title", Enum.ToObject(asm.GetType("DnSpy.SampleLibrary.Priority")!, 0));
			rt.GetProperty("TitleCopy")!.SetValue(inst, "copy");
			Assert.Equal("copy", rt.GetProperty("Title")!.GetValue(inst));
			Assert.Equal("copy", rt.GetProperty("TitleCopy")!.GetValue(inst));
		}
		finally
		{
			alc.Unload();
		}
	}

	// ---------------------------------------------------------------------
	// Events
	// ---------------------------------------------------------------------

	[Fact]
	public void Event_CreateEditDeleteAndDuplicate_UpdatesMethodSemantics()
	{
		using var s = new Session();
		var targetType = Assert.IsAssignableFrom<TypeDef>(s.Assembly.FindTypeNode("DnSpy.SampleLibrary.InMemoryTaskRepository")!.MetadataObject);
		var typeToken = (int)targetType.MDToken.Raw;
		var addCreate = s.Editor.CreateMethod(s.Assembly, typeToken, new MethodDefOptions
		{
			Name = "add_Pinged",
			Attributes = MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName,
			ReturnType = "void",
			Parameters = { new ParameterOptions { Name = "value", Type = "System.EventHandler" } },
		});
		var removeCreate = s.Editor.CreateMethod(s.Assembly, typeToken, new MethodDefOptions
		{
			Name = "remove_Pinged",
			Attributes = MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName,
			ReturnType = "void",
			Parameters = { new ParameterOptions { Name = "value", Type = "System.EventHandler" } },
		});
		Assert.True(addCreate.Success, addCreate.Error);
		Assert.True(removeCreate.Success, removeCreate.Error);
		var addToken = addCreate.Token!.Value;
		var removeToken = removeCreate.Token!.Value;

		var create = s.Editor.CreateEvent(s.Assembly, typeToken, new EventDefOptions
		{
			Name = "Pinged",
			EventType = "System.EventHandler",
			AddMethodToken = addToken,
			RemoveMethodToken = removeToken,
		});
		Assert.True(create.Success, create.Error);
		var eventToken = create.Token!.Value;
		var evt = Assert.IsAssignableFrom<EventDef>(s.Assembly.FindNodeByToken(eventToken)!.MetadataObject);
		Assert.Equal("Pinged", evt.Name.String);
		Assert.Equal("System.EventHandler", evt.EventType?.FullName);
		Assert.Equal(addToken, (int)evt.AddMethod!.MDToken.Raw);
		Assert.Equal(removeToken, (int)evt.RemoveMethod!.MDToken.Raw);
		Assert.True(evt.AddMethod.IsAddOn);
		Assert.True(evt.RemoveMethod.IsRemoveOn);

		var edit = s.Editor.EditEvent(s.Assembly, eventToken, new EventDefOptions
		{
			Name = "Pinged2",
			EventType = "System.EventHandler",
			AddMethodToken = addToken,
		});
		Assert.True(edit.Success, edit.Error);
		Assert.Equal(eventToken, edit.Token);
		var edited = Assert.IsAssignableFrom<EventDef>(s.Assembly.FindNodeByToken(eventToken)!.MetadataObject);
		Assert.Equal("Pinged2", edited.Name.String);
		Assert.Null(edited.RemoveMethod);
		Assert.False(Assert.IsAssignableFrom<MethodDef>(s.Assembly.FindNodeByToken(removeToken)!.MetadataObject).IsRemoveOn);

		using (var saved = s.LoadSavedModule())
		{
			AssertValidSavedModule(saved);
			var savedType = FindType(saved, "DnSpy.SampleLibrary", "InMemoryTaskRepository")!;
			var savedEvt = savedType.Events.First(e => e.Name == "Pinged2");
			Assert.Equal("add_Pinged", savedEvt.AddMethod?.Name);
			Assert.Null(savedEvt.RemoveMethod);
		}

		var del = s.Editor.DeleteEvent(s.Assembly, eventToken);
		Assert.True(del.Success, del.Error);
		Assert.DoesNotContain(s.Assembly.Module.GetTypes().SelectMany(t => t.Events), e => e.Name == "Pinged2");
		var adderNode = s.Assembly.EnumerateAllNodes().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "add_Pinged");
		var adder = Assert.IsAssignableFrom<MethodDef>(adderNode.MetadataObject);
		Assert.False(adder.IsAddOn);
		using (var saved = s.LoadSavedModule())
		{
			AssertValidSavedModule(saved);
			var savedType = FindType(saved, "DnSpy.SampleLibrary", "InMemoryTaskRepository")!;
			Assert.DoesNotContain(savedType.Events, e => e.Name == "Pinged2");
			Assert.Contains(savedType.Methods, m => m.Name == "add_Pinged" && !m.IsAddOn);
		}

		// Duplicate existing event ItemAdded (EventHandler<WorkItem>) -> clones accessors.
		var repoNode = s.Assembly.FindTypeNode("DnSpy.SampleLibrary.InMemoryTaskRepository")!;
		var itemAddedNode = repoNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Event && n.Name == "ItemAdded");
		var dup = s.Editor.DuplicateEvent(s.Assembly, itemAddedNode.Token, new DuplicateOptions { Name = "ItemAddedCopy" });
		Assert.True(dup.Success, dup.Error);
		var repo = Assert.IsAssignableFrom<TypeDef>(s.Assembly.FindNodeByToken(repoNode.Token)!.MetadataObject);
		var copy = repo.Events.First(e => e.Name == "ItemAddedCopy");
		var original = repo.Events.First(e => e.Name == "ItemAdded");
		Assert.Equal("add_ItemAddedCopy", copy.AddMethod?.Name?.String);
		Assert.Equal("remove_ItemAddedCopy", copy.RemoveMethod?.Name?.String);
		Assert.NotSame(original.AddMethod, copy.AddMethod);
		Assert.True(original.AddMethod!.IsAddOn);
		Assert.True(copy.AddMethod!.IsAddOn);
		Assert.True(copy.RemoveMethod!.IsRemoveOn);

		using (var saved = s.LoadSavedModule())
		{
			AssertValidSavedModule(saved);
			var savedType = FindType(saved, "DnSpy.SampleLibrary", "InMemoryTaskRepository")!;
			Assert.Contains(savedType.Events, e => e.Name == "ItemAdded" && e.AddMethod?.Name == "add_ItemAdded");
			Assert.Contains(savedType.Events, e => e.Name == "ItemAddedCopy" && e.AddMethod?.Name == "add_ItemAddedCopy" && e.RemoveMethod?.Name == "remove_ItemAddedCopy");
		}
	}

	// ---------------------------------------------------------------------
	// Assembly
	// ---------------------------------------------------------------------

	[Fact]
	public void EditAssembly_UpdatesManifestAndSelfReferences()
	{
		using var s = new Session();
		var oldName = s.Assembly.Name;
		var edit = s.Editor.EditAssembly(s.Assembly, new AssemblyMetadataOptions
		{
			Name = "Renamed.Sample",
			Version = new Version(2, 3, 4, 5),
			Culture = "en-US",
			HashAlgorithm = AssemblyHashAlgorithm.SHA1,
			Attributes = AssemblyAttributes.Retargetable,
			PublicKey = Array.Empty<byte>(),
		});
		Assert.True(edit.Success, edit.Error);
		Assert.Equal("Renamed.Sample", s.Assembly.Name);
		Assert.Equal("2.3.4.5", s.Assembly.Version);
		using (var saved = s.LoadSavedModule())
		{
			var savedAsm = saved.Assembly!;
			Assert.Equal("Renamed.Sample", savedAsm.Name.String);
			Assert.Equal(new Version(2, 3, 4, 5), savedAsm.Version);
			Assert.Equal("en-US", savedAsm.Culture?.String);
			Assert.Equal(AssemblyHashAlgorithm.SHA1, savedAsm.HashAlgorithm);
			Assert.True(savedAsm.Attributes.HasFlag(AssemblyAttributes.Retargetable));
			Assert.DoesNotContain(saved.GetAssemblyRefs(), r => r.Name == oldName);
		}
		Assert.NotNull(s.Assembly.Tree);
		Assert.Contains("Renamed.Sample", s.Assembly.Tree.DisplayName);
	}

	// ---------------------------------------------------------------------
	// Snapshot / restore
	// ---------------------------------------------------------------------

	[Fact]
	public void SnapshotRestore_RestoresCleanStateAndBytes()
	{
		using var s = new Session();
		var before = MetadataEditor.CaptureSnapshot(s.Assembly);
		Assert.False(s.Assembly.HasInMemoryEdits);
		var create = s.Editor.CreateType(s.Assembly, new TypeDefOptions { Namespace = "T", Name = "TempType" });
		Assert.True(create.Success, create.Error);
		Assert.True(s.Assembly.IsDirty);
		var edited = s.Assembly.GetInMemoryModuleBytes()!;
		MetadataEditor.RestoreSnapshot(s.Assembly, before, hadInMemoryEdits: false, wasDirty: false);
		Assert.False(s.Assembly.IsDirty);
		Assert.False(s.Assembly.HasInMemoryEdits);
		Assert.Null(s.Assembly.GetInMemoryModuleBytes());
		Assert.Null(FindType(s.Assembly.Module, "T", "TempType"));
		MetadataEditor.RestoreSnapshot(s.Assembly, edited, hadInMemoryEdits: true, wasDirty: true);
		Assert.True(s.Assembly.IsDirty);
		Assert.True(s.Assembly.HasInMemoryEdits);
		Assert.NotNull(FindType(s.Assembly.Module, "T", "TempType"));
	}
}
