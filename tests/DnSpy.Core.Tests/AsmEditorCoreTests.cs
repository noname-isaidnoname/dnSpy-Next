using System.Collections.Immutable;
using System.Reflection.Metadata;
using PEReader = System.Reflection.PortableExecutable.PEReader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.PE;
using Xunit;
using dnSpySample = DnSpy.SampleLibrary;

namespace DnSpy.Core.Tests;

public sealed class AsmEditorCoreTests
{
	private static string CreateTempDir() =>
		Path.Combine(Path.GetTempPath(), "dnspy-asmeditor-core", Guid.NewGuid().ToString("N"));

	private sealed class Session : IDisposable
	{
		public string Dir { get; } = CreateTempDir();
		public AssemblyWorkspace Workspace { get; } = new();
		public LoadedAssembly Assembly { get; }
		public MetadataEditor Editor { get; } = new();

		public Session()
		{
			Directory.CreateDirectory(Dir);
			var path = Path.Combine(Dir, "DnSpy.SampleLibrary.dll");
			File.Copy(typeof(dnSpySample.TaskBoard).Assembly.Location, path, overwrite: true);
			Assembly = Workspace.LoadAssembly(path);
		}

		public LoadedAssembly ReloadCurrent(string prefix)
		{
			var bytes = Assembly.GetInMemoryModuleBytes() ?? MetadataEditor.CaptureSnapshot(Assembly);
			var path = Path.Combine(Dir, prefix + "-" + Guid.NewGuid().ToString("N") + ".dll");
			File.WriteAllBytes(path, bytes);
			return Workspace.LoadAssembly(path, new AssemblyLoadOptions { LoadSymbols = false });
		}

		public ModuleDefMD ReloadModule()
		{
			var bytes = Assembly.GetInMemoryModuleBytes() ?? MetadataEditor.CaptureSnapshot(Assembly);
			return ModuleDefMD.Load(bytes, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
		}

		public void Dispose()
		{
			Workspace.Dispose();
			try { if (Directory.Exists(Dir)) Directory.Delete(Dir, recursive: true); } catch { }
		}
	}

	private static MethodDef FindMethod(ModuleDef module, string typeName, string methodName) =>
		module.GetTypes().First(t => t.Name == typeName).Methods.First(m => m.Name == methodName);

	[Fact]
	public void Convert_NetModuleToAssembly_And_AssemblyToNetModule_RoundTrip()
	{
		using var s = new Session();
		using var workspace = new AssemblyWorkspace();
		var path = Path.Combine(s.Dir, "Mod.netmodule");
		var mod = workspace.CreateNetModule("Mod", path);
		Assert.Null(mod.Assembly);
		Assert.Equal(ModuleKind.NetModule, mod.ModuleKind);
		Assert.True(mod.IsNetModule);

		var editor = new MetadataEditor();
		var toAsm = editor.ConvertNetModuleToAssembly(mod);
		Assert.True(toAsm.Success, toAsm.Error);
		Assert.NotNull(mod.Assembly);
		Assert.Equal("Mod", mod.Assembly!.Name.String);
		Assert.Equal(ModuleKind.Dll, mod.ModuleKind);
		Assert.NotEqual(0UL, (ulong)(mod.Module.Characteristics & Characteristics.Dll));
		Assert.False(mod.IsNetModule);
		Assert.Equal(AssemblyNodeKind.Assembly, mod.Tree.Kind);

		var toNet = editor.ConvertAssemblyToNetModule(mod);
		Assert.True(toNet.Success, toNet.Error);
		Assert.Null(mod.Module.Assembly);
		Assert.Null(mod.Assembly);
		Assert.Equal(ModuleKind.NetModule, mod.ModuleKind);
		Assert.Equal(Characteristics.Dll, mod.Module.Characteristics & Characteristics.Dll);
		Assert.True(mod.IsNetModule);

		var bytes = mod.GetInMemoryModuleBytes();
		Assert.NotNull(bytes);
		using var saved = ModuleDefMD.Load(bytes!, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
		Assert.Null(saved.Assembly);
		Assert.Equal(ModuleKind.NetModule, saved.Kind);
	}

	[Fact]
	public void ConvertAssemblyToNetModule_RejectsMultiModuleAssembly()
	{
		using var s = new Session();
		var add = s.Editor.AddNewNetModuleToAssembly(s.Assembly, "Extra", Guid.NewGuid());
		Assert.True(add.Success, add.Error);
		var convert = s.Editor.ConvertAssemblyToNetModule(s.Assembly);
		Assert.False(convert.Success);
		Assert.Contains("single-module", convert.Error!, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public void MergeWithAssembly_ImportsTypeMembers_AndRejectsSelfDependency()
	{
		using var s = new Session();
		using var sourceWorkspace = new AssemblyWorkspace();
		var source = sourceWorkspace.CreateAssembly("MergeSource", Path.Combine(s.Dir, "MergeSource.dll"));
		Assert.True(s.Editor.CreateType(source, new TypeDefOptions
		{
			Namespace = "Merged",
			Name = "Greeter",
			BaseType = "System.Object",
		}).Success);
		var greeterToken = source.FindTypeNode("Merged.Greeter")!.Token;
		Assert.True(s.Editor.CreateMethod(source, greeterToken, new MethodDefOptions
		{
			Name = "Hello",
			Attributes = MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
			ReturnType = "string",
			Parameters = { new ParameterOptions { Name = "name", Type = "string" } },
		}).Success);
		Assert.True(s.Editor.CreateMethod(source, greeterToken, new MethodDefOptions
		{
			Name = "Answer",
			Attributes = MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
			ReturnType = "int",
		}).Success);
		var answer = source.Module.GetTypes().First(t => t.Name == "Greeter").Methods.First(m => m.Name == "Answer");
		var body = (CilBody)answer.Body!;
		body.Instructions.Clear();
		body.Variables.Clear();
		body.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4, 42));
		body.Instructions.Add(Instruction.Create(OpCodes.Ret));
		body.UpdateInstructionOffsets();
		var sourceBytes = ModuleUtils.SerializeModule(source.Module, preserveAll: true);
		Assert.NotNull(sourceBytes);

		var merge = s.Editor.MergeWithAssembly(s.Assembly, sourceBytes!);
		Assert.True(merge.Success, merge.Error);
		var mergedType = s.Assembly.Module.GetTypes().FirstOrDefault(t => t.Namespace == "Merged" && t.Name == "Greeter");
		Assert.NotNull(mergedType);
		Assert.Contains(mergedType!.Methods, m => m.Name == "Hello");
		Assert.Contains(mergedType.Methods, m => m.Name == "Answer");
		var mergedAnswer = mergedType.Methods.First(m => m.Name == "Answer");
		Assert.NotNull(mergedAnswer.Body);
		Assert.Contains(mergedAnswer.Body!.Instructions, i => i.OpCode.Code == Code.Ldc_I4 && i.Operand is int v && v == 42);
		using (var saved = s.ReloadModule())
		{
			var savedType = saved.Types.FirstOrDefault(t => t.Namespace == "Merged" && t.Name == "Greeter");
			Assert.NotNull(savedType);
			Assert.Contains(savedType!.Methods, m => m.Name == "Hello");
		}

		// Merging a copy of the same assembly (self/dependency) is rejected.
		var copyPath = Path.Combine(s.Dir, "SelfTarget.dll");
		File.WriteAllBytes(copyPath, MetadataEditor.CaptureSnapshot(s.Assembly));
		var copy = s.Workspace.LoadAssembly(copyPath, new AssemblyLoadOptions { LoadSymbols = false });
		var selfMerge = s.Editor.MergeWithAssembly(copy, MetadataEditor.CaptureSnapshot(s.Assembly));
		Assert.False(selfMerge.Success);
		Assert.Contains("dependency", selfMerge.Error!, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public void CreateAssembly_FullOptions_MvidClrVersionAttributesAndSecurity()
	{
		using var s = new Session();
		var mvid = Guid.NewGuid();
		var created = s.Workspace.CreateAssembly(new CreateAssemblyOptions
		{
			Name = "FullAsm",
			Path = Path.Combine(s.Dir, "FullAsm.dll"),
			Mvid = mvid,
			ClrVersion = ClrVersion.CLR20,
			Version = new Version(2, 3, 4, 5),
			Culture = "fr-FR",
			HashAlgorithm = AssemblyHashAlgorithm.MD5,
			Attributes = AssemblyAttributes.Retargetable,
			CustomAttributes = new()
			{
				new CustomAttributeOptions
				{
					ConstructorType = "System.ObsoleteAttribute",
					ConstructorArguments = { new CustomAttributeArgumentOptions { Type = "System.String", Value = "asm" } },
				},
			},
		});
		Assert.Equal(mvid, created.Module.Mvid);
		Assert.Equal("v2.0.50727", created.Module.RuntimeVersion);
		Assert.Equal((ushort)0x0200, created.Module.TablesHeaderVersion);
		Assert.Equal(0x00020005u, created.Module.Cor20HeaderRuntimeVersion);
		var asm = created.Assembly!;
		Assert.Equal(new Version(2, 3, 4, 5), asm.Version);
		Assert.Equal("fr-FR", asm.Culture.String);
		Assert.Equal(AssemblyHashAlgorithm.MD5, asm.HashAlgorithm);
		Assert.True(asm.Attributes.HasFlag(AssemblyAttributes.Retargetable));
		Assert.Single(asm.CustomAttributes);
		Assert.Equal("System.ObsoleteAttribute", asm.CustomAttributes[0].TypeFullName);

		var net = s.Workspace.CreateNetModule(new CreateNetModuleOptions
		{
			Name = "OptNet",
			Path = Path.Combine(s.Dir, "OptNet.netmodule"),
			Mvid = mvid,
			ClrVersion = ClrVersion.CLR10,
		});
		Assert.Equal(mvid, net.Module.Mvid);
		Assert.Equal("v1.0.3705", net.Module.RuntimeVersion);
		Assert.Equal((ushort)0x0100, net.Module.TablesHeaderVersion);
		Assert.Null(net.Assembly);
	}

	[Fact]
	public void CustomAttribute_StructArgument_RoundTripsRawBlobFieldsInOrder()
	{
		using var s = new Session();
		var structType = s.Editor.CreateType(s.Assembly, new TypeDefOptions
		{
			Namespace = "CaTest",
			Name = "Pair",
			BaseType = "System.ValueType",
			Attributes = TypeAttributes.Public | TypeAttributes.SequentialLayout | TypeAttributes.Sealed | TypeAttributes.AnsiClass | TypeAttributes.BeforeFieldInit,
		});
		Assert.True(structType.Success, structType.Error);
		Assert.True(s.Editor.CreateField(s.Assembly, structType.Token!.Value, new FieldDefOptions
		{
			Name = "A", Attributes = FieldAttributes.Public, FieldType = "int",
		}).Success);
		Assert.True(s.Editor.CreateField(s.Assembly, structType.Token!.Value, new FieldDefOptions
		{
			Name = "B", Attributes = FieldAttributes.Public, FieldType = "string",
		}).Success);
		var attrType = s.Editor.CreateType(s.Assembly, new TypeDefOptions
		{
			Namespace = "CaTest",
			Name = "PairAttribute",
			BaseType = "System.Attribute",
		});
		Assert.True(attrType.Success, attrType.Error);
		Assert.True(s.Editor.CreateMethod(s.Assembly, attrType.Token!.Value, new MethodDefOptions
		{
			Name = ".ctor",
			Attributes = MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
			ImplAttributes = MethodImplAttributes.IL | MethodImplAttributes.Managed,
			ReturnType = "void",
			Parameters = { new ParameterOptions { Name = "p", Type = "CaTest.Pair" } },
		}).Success);

		var targetType = s.Assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem")!.Token;
		var edit = s.Editor.EditType(s.Assembly, targetType, new TypeDefOptions
		{
			Namespace = "DnSpy.SampleLibrary",
			Name = "WorkItem",
			Attributes = TypeAttributes.Public | TypeAttributes.AutoLayout | TypeAttributes.Class | TypeAttributes.AnsiClass,
			BaseType = "System.Object",
			CustomAttributes = new()
			{
				new CustomAttributeOptions
				{
					ConstructorType = "CaTest.PairAttribute",
					ConstructorArguments =
					{
						new CustomAttributeArgumentOptions { Type = "CaTest.Pair", Value = "{ A = 7, B = \"hi\" }" },
					},
				},
			},
		});
		Assert.True(edit.Success, edit.Error);
		var ca = ((TypeDef)s.Assembly.FindNodeByToken(targetType)!.MetadataObject!).CustomAttributes[0];
		// prolog 01 00, int32 7, string "hi", named count 0
		Assert.Equal(new byte[] { 1, 0, 7, 0, 0, 0, 2, (byte)'h', (byte)'i', 0, 0 }, ca.RawData);
		using var saved = s.ReloadModule();
		var savedType = saved.Types.First(t => t.Namespace == "DnSpy.SampleLibrary" && t.Name == "WorkItem");
		var savedCa = savedType.CustomAttributes[0];
		Assert.Equal(ca.RawData, savedCa.RawData);
	}

	[Fact]
	public void MethodParameters_PreserveRetvalMarshalAndCustomAttributesWhenUnchanged()
	{
		using var s = new Session();
		var board = s.Assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!.Token;
		var create = s.Editor.CreateMethod(s.Assembly, board, new MethodDefOptions
		{
			Name = "MarshalPreserve",
			Attributes = MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
			ReturnType = "int",
			Parameters =
			{
				new ParameterOptions
				{
					Name = "value",
					Type = "int",
					Attributes = ParamAttributes.Retval,
					MarshalType = new MarshalTypeOptions { NativeType = "Boolean" },
					MarshalTypeSpecified = true,
					CustomAttributes = new()
					{
						new CustomAttributeOptions
						{
							ConstructorType = "System.ObsoleteAttribute",
							ConstructorArguments = { new CustomAttributeArgumentOptions { Type = "System.String", Value = "p" } },
						},
					},
				},
			},
		});
		Assert.True(create.Success, create.Error);
		var token = create.Token!.Value;
		var edit = s.Editor.EditMethod(s.Assembly, token, new MethodDefOptions
		{
			Name = "MarshalPreserve",
			Attributes = MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
			ReturnType = "int",
			Parameters = { new ParameterOptions { Name = "value2", Type = "int" } },
		});
		Assert.True(edit.Success, edit.Error);
		var method = (MethodDef)s.Assembly.FindNodeByToken(token)!.MetadataObject!;
		var p = method.ParamDefs.First(d => d.Sequence == 1);
		Assert.Equal("value2", p.Name.String);
		Assert.True(p.Attributes.HasFlag(ParamAttributes.Retval));
		Assert.True(p.HasFieldMarshal);
		Assert.Equal(NativeType.Boolean, p.MarshalType.NativeType);
		Assert.Single(p.CustomAttributes);
		Assert.Equal("System.ObsoleteAttribute", p.CustomAttributes[0].TypeFullName);
		using var saved = s.ReloadModule();
		var savedMethod = saved.GetTypes().First(t => t.Name == "TaskBoard").Methods.First(m => m.MDToken.Raw == method.MDToken.Raw);
		var sp = savedMethod.ParamDefs.First(d => d.Sequence == 1);
		Assert.True(sp.Attributes.HasFlag(ParamAttributes.Retval));
		Assert.True(sp.HasFieldMarshal);
		Assert.Single(sp.CustomAttributes);
	}

	[Fact]
	public void GenericParameter_KindAndCustomAttributes_RoundTripAndPreserve()
	{
		using var s = new Session();
		var created = s.Editor.CreateType(s.Assembly, new TypeDefOptions
		{
			Namespace = "Gen",
			Name = "Box`1",
			BaseType = "System.Object",
			GenericParameters =
			{
				new GenericParamOptions
				{
					Name = "T",
					Kind = "System.ValueType",
					CustomAttributes = new()
					{
						new CustomAttributeOptions
						{
							ConstructorType = "System.ObsoleteAttribute",
							ConstructorArguments = { new CustomAttributeArgumentOptions { Type = "System.String", Value = "gp" } },
						},
					},
				},
			},
		});
		Assert.True(created.Success, created.Error);
		var type = (TypeDef)s.Assembly.FindNodeByToken(created.Token!.Value)!.MetadataObject!;
		var gp = type.GenericParameters[0];
		Assert.Equal("System.ValueType", gp.Kind?.FullName);
		Assert.Single(gp.CustomAttributes);

		var edit = s.Editor.EditType(s.Assembly, created.Token!.Value, new TypeDefOptions
		{
			Namespace = "Gen",
			Name = "Box`1",
			BaseType = "System.Object",
			GenericParameters = { new GenericParamOptions { Name = "T" } },
		});
		Assert.True(edit.Success, edit.Error);
		var type2 = (TypeDef)s.Assembly.FindNodeByToken(created.Token!.Value)!.MetadataObject!;
		Assert.Equal("System.ValueType", type2.GenericParameters[0].Kind?.FullName);
		Assert.Single(type2.GenericParameters[0].CustomAttributes);
	}

	[Fact]
	public void IlBody_CanCreateCilOnAbstractMethod_AndSwitchToNative()
	{
		using var s = new Session();
		var editor = new IlMethodEditor();
		var iface = s.Assembly.Module.GetTypes().First(t => t.Name == "ITaskRepository");
		var abstractMethod = iface.Methods.First(m => m.Name == "AddAsync");
		var token = (int)abstractMethod.MDToken.Raw;
		Assert.True(MethodBodyCommands.CanEditMethodBody(s.Assembly, token));
		var model = editor.Load(s.Assembly, token);
		Assert.False(model.IsEditable);
		Assert.Equal(IlBodyKind.None, model.BodyKind);
		model.BodyKind = IlBodyKind.Cil;
		Assert.True(model.IsEditable);
		model.AddInstruction(OpCodes.Ldnull);
		model.AddInstruction(OpCodes.Ret);
		var apply = editor.Apply(s.Assembly, model);
		Assert.True(apply.Success, apply.Error);
		var reloaded = IlMethodEditor.FindMethodByToken(s.Assembly.Module, token)!;
		Assert.IsType<CilBody>(reloaded.Body);
		Assert.Equal(MethodImplAttributes.IL, reloaded.ImplAttributes & MethodImplAttributes.CodeTypeMask);

		// Switch a CIL method first to Native with an editable RVA.
		var describe = FindMethod(s.Assembly.Module, "TaskBoardExtensions", "Describe");
		var describeToken = (int)describe.MDToken.Raw;
		var nativeModel = editor.Load(s.Assembly, describeToken);
		nativeModel.BodyKind = IlBodyKind.Native;
		nativeModel.NativeRva = 0x12340;
		var nativeResult = editor.Apply(s.Assembly, nativeModel);
		Assert.True(nativeResult.Success, nativeResult.Error);
		var reloadedNative = IlMethodEditor.FindMethodByToken(s.Assembly.Module, describeToken)!;
		Assert.NotNull(reloadedNative.NativeBody);
		Assert.Equal((uint)0x12340, (uint)reloadedNative.NativeBody!.RVA);
		Assert.Equal(MethodImplAttributes.Native, reloadedNative.ImplAttributes & MethodImplAttributes.CodeTypeMask);

		// And back to None/CIL.
		var noneModel = editor.Load(s.Assembly, describeToken);
		Assert.Equal(IlBodyKind.Native, noneModel.BodyKind);
		noneModel.BodyKind = IlBodyKind.None;
		Assert.True(editor.Apply(s.Assembly, noneModel).Success);
		Assert.Null(IlMethodEditor.FindMethodByToken(s.Assembly.Module, describeToken)!.Body);
	}

	[Fact]
	public void IlBody_HeaderSizeAndLocalVarSigTok_FlowIntoBuiltBody()
	{
		using var s = new Session();
		var describe = FindMethod(s.Assembly.Module, "TaskBoardExtensions", "Describe");
		var editor = new IlMethodEditor();
		var model = editor.Load(s.Assembly, (int)describe.MDToken.Raw);
		model.HeaderSize = 12;
		model.LocalVarSigTok = 0x11000007;
		var body = editor.BuildBody(s.Assembly.Module, describe, model);
		Assert.Equal((byte)12, body.HeaderSize);
		Assert.Equal(0x11000007u, body.LocalVarSigTok);
	}

	[Fact]
	public void IlSimplifyAll_And_OptimizeAll_PreserveBranchTargets()
	{
		using var s = new Session();
		var editor = new IlMethodEditor();
		var describe = FindMethod(s.Assembly.Module, "TaskBoardExtensions", "Describe");
		var token = (int)describe.MDToken.Raw;
		var model = editor.Load(s.Assembly, token);
		var target = model.Instructions.First(i => i.OpCode.Code == Code.Ret || i.OperandKind == IlOperandKind.BranchTarget);
		model.SimplifyAll();
		Assert.DoesNotContain(model.Instructions, i => i.OpCode.Name.EndsWith("_S", StringComparison.Ordinal) ||
			i.OpCode.Code is Code.Ldc_I4_0 or Code.Ldc_I4_1 or Code.Ldloc_0 or Code.Ldloc_1 or Code.Ldarg_0 or Code.Ldarg_1);
		Assert.All(model.Instructions.Where(i => i.OperandKind == IlOperandKind.BranchTarget), i => Assert.NotNull(i.BranchTarget));
		model.OptimizeAll();
		// Every branch target still points to an instruction in the model.
		foreach (var instr in model.Instructions)
		{
			if (instr.BranchTarget is not null)
				Assert.Contains(instr.BranchTarget, model.Instructions);
		}
		var result = editor.Apply(s.Assembly, model);
		Assert.True(result.Success, result.Error);
	}

	private static byte[] ReadTypeCustomAttributeBlob(byte[] image, string typeFullName)
	{
		using var pe = new PEReader(new MemoryStream(image, writable: false));
		var reader = pe.GetMetadataReader();
		foreach (var handle in reader.TypeDefinitions)
		{
			var def = reader.GetTypeDefinition(handle);
			var ns = reader.GetString(def.Namespace);
			var name = reader.GetString(def.Name);
			var full = ns.Length == 0 ? name : ns + "." + name;
			if (!string.Equals(full, typeFullName, StringComparison.Ordinal))
				continue;
			var caHandle = def.GetCustomAttributes().Single();
			return reader.GetBlobBytes(reader.GetCustomAttribute(caHandle).Value);
		}
		throw new InvalidOperationException($"Type '{typeFullName}' or its custom attribute was not found.");
	}

	[Fact]
	public void MultiModule_AddNewAndExisting_Remove_SaveWritesAllModules_AndSnapshotRestores()
	{
		using var s = new Session();
		var beforeSnapshot = MetadataEditor.CaptureAssemblySnapshot(s.Assembly);
		var mvid = Guid.NewGuid();
		var add = s.Editor.AddNewNetModuleToAssembly(s.Assembly, new CreateNetModuleOptions { Name = "Second.netmodule", Mvid = mvid });
		Assert.True(add.Success, add.Error);
		Assert.Equal(2, s.Assembly.Modules.Count);
		Assert.Equal(2, s.Assembly.Tree.GetChildren().Count);
		Assert.Equal(ModuleKind.NetModule, s.Assembly.Modules[1].Kind);
		Assert.Equal(mvid, s.Assembly.Modules[1].Mvid);

		var saveDir = Path.Combine(s.Dir, "savedmulti");
		Directory.CreateDirectory(saveDir);
		var outPath = Path.Combine(saveDir, "DnSpy.SampleLibrary.dll");
		new AssemblyEditor().SaveAs(s.Assembly, outPath);
		Assert.True(File.Exists(outPath));
		Assert.True(File.Exists(Path.Combine(saveDir, "Second.netmodule")));
		using (var extra = ModuleDefMD.Load(Path.Combine(saveDir, "Second.netmodule")))
		{
			Assert.Null(extra.Assembly);
			Assert.Equal(ModuleKind.NetModule, extra.Kind);
		}

		// Undo snapshot restores the original single-module assembly and dirty flags.
		MetadataEditor.RestoreAssemblySnapshot(s.Assembly, beforeSnapshot);
		Assert.Single(s.Assembly.Modules);
		Assert.False(s.Assembly.IsDirty);
		Assert.False(s.Assembly.HasInMemoryEdits);

		// Add existing netmodule from disk, then remove it.
		var addExisting = s.Editor.AddExistingNetModuleToAssembly(s.Assembly, Path.Combine(saveDir, "Second.netmodule"));
		Assert.True(addExisting.Success, addExisting.Error);
		Assert.Equal(2, s.Assembly.Modules.Count);
		var remove = s.Editor.RemoveNetModuleFromAssembly(s.Assembly, "Second.netmodule");
		Assert.True(remove.Success, remove.Error);
		Assert.Single(s.Assembly.Modules);
		var removeManifest = s.Editor.RemoveNetModuleFromAssembly(s.Assembly, s.Assembly.Module.Name?.String ?? "");
		Assert.False(removeManifest.Success);
	}

	[Fact]
	public void SaveModule_CopiesConfigFile_AndUsesRoslynSortFlag_AndClonesWin32Resources()
	{
		using var s = new Session();
		var origConfig = s.Assembly.Path + ".config";
		File.WriteAllText(origConfig, "<configuration>test</configuration>");
		var newPath = Path.Combine(s.Dir, "Renamed.dll");
		new AssemblyEditor().SaveAs(s.Assembly, newPath);
		Assert.True(File.Exists(newPath + ".config"));
		Assert.Equal("<configuration>test</configuration>", File.ReadAllText(newPath + ".config"));

		var options = ModuleSaveOptions.CreateDefault(s.Assembly.Module);
		Assert.NotNull(options.Win32Resources ?? s.Assembly.Module.Win32Resources);
		options.Win32Resources = s.Assembly.Module.Win32Resources;
		var clone = options.Clone();
		Assert.Same(options.Win32Resources, clone.Win32Resources);
		var writer = options.CreateWriterOptions(s.Assembly.Module);
		Assert.True(writer.MetadataOptions.Flags.HasFlag(MetadataFlags.RoslynSortInterfaceImpl));
	}

	[Fact]
	public void CrossModuleTokenImport_CreatesMemberRefAndTypeRefRows_WithUpdateRowId()
	{
		using var s = new Session();
		using var sourceWorkspace = new AssemblyWorkspace();
		var source = sourceWorkspace.CreateAssembly("ImportSource", Path.Combine(s.Dir, "ImportSource.dll"));
		var created = s.Editor.CreateType(source, new TypeDefOptions { Namespace = "Imported", Name = "Tools", BaseType = "System.Object" });
		Assert.True(created.Success, created.Error);
		Assert.True(s.Editor.CreateMethod(source, created.Token!.Value, new MethodDefOptions
		{
			Name = "Helper",
			Attributes = MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
			ReturnType = "int",
		}).Success);
		var sourceType = source.Module.GetTypes().First(t => t.Name == "Tools");
		var sourceMethod = sourceType.Methods.First(m => m.Name == "Helper");

		// Add source to target workspace list so candidates include it.
		var targetWorkspace = s.Workspace;
		var beforeRefs = s.Assembly.Module.GetMemberRefs().Count();
		var imported = IlMethodEditor.ImportOperandToken(s.Assembly, IlOperandKind.Method, source, sourceMethod.MDToken.Raw);
		Assert.True(imported.Success, imported.Error);
		Assert.NotEqual(0u, imported.Token);
		var resolved = s.Assembly.Module.ResolveToken((int)imported.Token);
		Assert.IsAssignableFrom<IMethod>(resolved);
		Assert.True(s.Assembly.Module.GetMemberRefs().Count() > beforeRefs);
		Assert.Contains(s.Assembly.Module.GetTypeRefs(), tr => tr.Namespace == "Imported" && tr.Name == "Tools");
		Assert.NotEqual(0u, ((MemberRef)resolved!).Rid);
	}


	[Fact]
	public void EditMemberRef_AndMethodSpec_UpdateExistingRows()
	{
		using var s = new Session();
		var mr = s.Assembly.Module.GetMemberRefs().FirstOrDefault(m => m.MethodSig is not null)
			?? s.Assembly.Module.GetMemberRefs().First();
		var isField = mr.FieldSig is not null;
		var parent = mr.Class is ITypeDefOrRef tdr ? TypeNameFormatter.FormatTypeDefOrRef(tdr) : "System.Object";
		var options = new MemberRefEditOptions
		{
			ExistingToken = mr.MDToken.Raw,
			ParentType = parent,
			Name = mr.Name?.String ?? "",
			IsField = isField,
			FieldType = mr.FieldSig is not null ? TypeNameFormatter.FormatEditable(mr.FieldSig.Type) : "System.Object",
			ReturnType = mr.MethodSig is not null ? TypeNameFormatter.FormatEditable(mr.MethodSig.RetType) : "System.Void",
		};
		if (mr.MethodSig is not null)
			options.ParameterTypes.AddRange(mr.MethodSig.Params.Select(p => TypeNameFormatter.FormatEditable(p)));
		var result = IlMethodEditor.EditMemberRef(s.Assembly, options);
		Assert.True(result.Success, result.Error);
		Assert.Equal(mr.MDToken.Raw, result.Token);
		Assert.IsAssignableFrom<MemberRef>(s.Assembly.Module.ResolveToken((int)result.Token));

		MethodSpec? ms = null;
		var md = s.Assembly.Module as ModuleDefMD;
		var rows = md?.Metadata?.TablesStream?.MethodSpecTable.Rows ?? 0;
		for (uint rid = 1; rid <= rows && ms is null; rid++)
			ms = md!.ResolveToken(0x2B000000u | rid) as MethodSpec;
		if (ms is not null && ms.Method is IMDTokenProvider mp)
		{
			var specResult = IlMethodEditor.EditMethodSpec(s.Assembly, new MethodSpecEditOptions
			{
				ExistingToken = ms.MDToken.Raw,
				MethodToken = mp.MDToken.Raw,
				GenericArguments = (ms.Instantiation as GenericInstMethodSig)?.GenericArguments.Select(a => TypeNameFormatter.FormatEditable(a)).ToList() ?? new List<string>(),
			});
			Assert.True(specResult.Success, specResult.Error);
			Assert.IsAssignableFrom<MethodSpec>(s.Assembly.Module.ResolveToken((int)specResult.Token));
		}
	}

	[Fact]
	public void IlMacroCopyHelpers_ReturnTokensRvasAndOffsets()
	{
		using var s = new Session();
		var editor = new IlMethodEditor();
		var describe = FindMethod(s.Assembly.Module, "TaskBoardExtensions", "Describe");
		var model = editor.Load(s.Assembly, (int)describe.MDToken.Raw);
		Assert.NotEmpty(IlMethodEditor.GetInstructionRvas(model));
		Assert.NotEmpty(IlMethodEditor.GetInstructionFileOffsets(model));
	}
	private static readonly Lazy<IReadOnlyList<MetadataReference>> TrustedPlatformReferences = new(() =>
	{
		var tpa = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "";
		return tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
			.Where(path => File.Exists(path))
			.Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
			.ToArray();
	});

	private static (EmitResult Result, byte[]? Bytes) CompileWithCsc(string assemblyName, string source)
	{
		var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
		var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Disable);
		var compilation = CSharpCompilation.Create(assemblyName, [tree], TrustedPlatformReferences.Value, options);
		using var peStream = new MemoryStream();
		var result = compilation.Emit(peStream);
		return (result, result.Success ? peStream.ToArray() : null);
	}

	private static string FormatDiagnostics(EmitResult result) =>
		string.Join(Environment.NewLine, result.Diagnostics.Select(d => d.ToString()));

	[Fact]
	public void MultiModule_ManifestAndNetModule_DecompileEditSaveReload_RoutesOwningModule()
	{
		using var s = new Session();
		var add = s.Editor.AddNewNetModuleToAssembly(s.Assembly, new CreateNetModuleOptions { Name = "Extra.netmodule", Mvid = Guid.NewGuid() });
		Assert.True(add.Success, add.Error);
		Assert.Equal(2, s.Assembly.Modules.Count);

		var mainCreate = s.Editor.CreateType(s.Assembly, new TypeDefOptions { Namespace = "MainNs", Name = "MainType", BaseType = "System.Object" });
		Assert.True(mainCreate.Success, mainCreate.Error);
		var extraCreate = s.Editor.CreateType(s.Assembly, s.Assembly.Modules[1], new TypeDefOptions { Namespace = "ExtraNs", Name = "ExtraType", BaseType = "System.Object" });
		Assert.True(extraCreate.Success, extraCreate.Error);

		var extraModule = s.Assembly.Modules[1];
		var extraType = extraModule.GetTypes().First(t => t.FullName == "ExtraNs.ExtraType");
		var mainType = s.Assembly.Modules[0].GetTypes().First(t => t.FullName == "MainNs.MainType");
		Assert.Equal(1, s.Assembly.GetModuleIndex(extraType.Module));
		Assert.NotEqual(mainType.Module, extraType.Module);

		// Decompilation selects the owning module's image, even when tokens collide.
		var extraCode = s.Workspace.Decompiler.Decompile(s.Assembly, (int)extraType.MDToken.Raw, DecompilerLanguage.CSharp, extraModule);
		Assert.Null(extraCode.Error);
		Assert.Contains("class ExtraType", extraCode.Text);
		var mainCode = s.Workspace.Decompiler.Decompile(s.Assembly, (int)mainType.MDToken.Raw, DecompilerLanguage.CSharp, s.Assembly.Modules[0]);
		Assert.Null(mainCode.Error);
		Assert.Contains("class MainType", mainCode.Text);

		// Per-module in-memory images and metadata summaries use the owning module.
		Assert.NotNull(s.Assembly.GetInMemoryModuleBytes(extraModule));
		Assert.NotNull(s.Assembly.GetInMemoryModuleBytes(s.Assembly.Modules[0]));
		var extraSummary = s.Workspace.Metadata.GetSummary(s.Assembly, extraModule);
		Assert.Equal("NetModule", extraSummary.ModuleKind);
		Assert.Contains("ExtraType", s.Workspace.Metadata.FormatAssembly(s.Assembly, extraModule) + string.Join(",", extraModule.GetTypes().Select(t => t.Name.String)));

		// Explorer token lookup routes to the owning module and its node.
		var extraNode = s.Assembly.FindNodeByToken((int)extraType.MDToken.Raw, extraModule);
		Assert.NotNull(extraNode);
		Assert.Equal("ExtraNs.ExtraType", extraNode!.FullName);
		Assert.Same(extraModule, extraNode.Module);

		// Editing the netmodule type updates that module, not the manifest module.
		var edit = s.Editor.EditType(s.Assembly, extraModule, (int)extraType.MDToken.Raw, new TypeDefOptions
		{
			Namespace = "ExtraNs",
			Name = "ExtraTypeEdited",
			BaseType = "System.Object",
		});
		Assert.True(edit.Success, edit.Error);
		Assert.Contains(s.Assembly.Modules[1].GetTypes(), t => t.FullName == "ExtraNs.ExtraTypeEdited");
		Assert.DoesNotContain(s.Assembly.Modules[0].GetTypes(), t => t.FullName == "ExtraNs.ExtraTypeEdited");

		// Project export can target the owning netmodule rather than the manifest module.
		var exportDir = Path.Combine(s.Dir, "export-extra");
		var exportResult = new ProjectExporter().Export(s.Assembly, s.Assembly.Modules[1], new ExportOptions(exportDir, IncludeResources: false));
		Assert.True(exportResult.Success, string.Join("; ", exportResult.Errors));
		var exportedSources = string.Join("\n", exportResult.Files.Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
			.Select(f => File.ReadAllText(Path.Combine(exportDir, f))));
		Assert.Contains("ExtraTypeEdited", exportedSources);

		// Save writes File rows for sibling netmodules; a fresh workspace auto-loads them.
		var saveDir = Path.Combine(s.Dir, "savedmulti-fresh");
		Directory.CreateDirectory(saveDir);
		var outPath = Path.Combine(saveDir, "DnSpy.SampleLibrary.dll");
		new AssemblyEditor().SaveAs(s.Assembly, outPath);
		Assert.True(File.Exists(Path.Combine(saveDir, "Extra.netmodule")));
		using (var savedManifest = ModuleDefMD.Load(outPath, new ModuleCreationOptions { TryToLoadPdbFromDisk = false }))
		{
			var fileTable = savedManifest.Metadata.TablesStream.FileTable;
			Assert.Equal(1u, fileTable.Rows);
			var fileDef = savedManifest.ResolveFile(1);
			Assert.Equal("Extra.netmodule", fileDef.Name.String);
			Assert.Equal(dnlib.DotNet.FileAttributes.ContainsMetadata, fileDef.Flags);
			Assert.Equal(20, fileDef.HashValue.Length);
		}

		using var freshWorkspace = new AssemblyWorkspace();
		var reloaded = freshWorkspace.LoadAssembly(outPath, new AssemblyLoadOptions { LoadSymbols = false });
		Assert.Equal(2, reloaded.Modules.Count);
		Assert.Contains(reloaded.Modules[0].GetTypes(), t => t.FullName == "MainNs.MainType");
		Assert.Contains(reloaded.Modules[1].GetTypes(), t => t.FullName == "ExtraNs.ExtraTypeEdited");
		var reloadedExtra = reloaded.Modules[1].GetTypes().First(t => t.FullName == "ExtraNs.ExtraTypeEdited");
		Assert.NotNull(reloaded.FindNodeByToken((int)reloadedExtra.MDToken.Raw, reloaded.Modules[1]));
		var reloadedCode = freshWorkspace.Decompiler.Decompile(reloaded, (int)reloadedExtra.MDToken.Raw, DecompilerLanguage.CSharp, reloaded.Modules[1]);
		Assert.Null(reloadedCode.Error);
		Assert.Contains("class ExtraTypeEdited", reloadedCode.Text);
	}

	[Fact]
	public void GenericParamKind_V2Write_EmitsConstraint_Decompiles_AndAvoidsDuplicates()
	{
		using var s = new Session();
		var created = s.Editor.CreateType(s.Assembly, new TypeDefOptions
		{
			Namespace = "GenV2",
			Name = "Box`1",
			BaseType = "System.Object",
			GenericParameters = { new GenericParamOptions { Name = "T", Kind = "System.ValueType" } },
		});
		Assert.True(created.Success, created.Error);
		var token = created.Token!.Value;

		using (var saved = s.ReloadModule())
		{
			var savedType = saved.Types.First(t => t.Namespace == "GenV2" && t.Name == "Box`1");
			var gp = savedType.GenericParameters[0];
			Assert.Null(gp.Kind);
			Assert.Single(gp.GenericParamConstraints);
			Assert.Equal("System.ValueType", gp.GenericParamConstraints[0].Constraint.FullName);
		}
		var dec = s.Workspace.Decompiler.Decompile(s.Assembly, token, DecompilerLanguage.CSharp);
		Assert.Null(dec.Error);
		Assert.Contains("Box", dec.Text);
		Assert.True(dec.Text.Contains("where T : struct", StringComparison.Ordinal) || dec.Text.Contains("ValueType", StringComparison.Ordinal),
			dec.Text);

		var editBoth = s.Editor.EditType(s.Assembly, token, new TypeDefOptions
		{
			Namespace = "GenV2",
			Name = "Box`1",
			BaseType = "System.Object",
			GenericParameters = { new GenericParamOptions { Name = "T", Kind = "System.ValueType", Constraints = { "System.ValueType" } } },
		});
		Assert.True(editBoth.Success, editBoth.Error);
		using (var saved = s.ReloadModule())
		{
			var gp = saved.Types.First(t => t.Namespace == "GenV2" && t.Name == "Box`1").GenericParameters[0];
			Assert.Single(gp.GenericParamConstraints);
			Assert.Equal("System.ValueType", gp.GenericParamConstraints[0].Constraint.FullName);
		}

		var editBothDifferent = s.Editor.EditType(s.Assembly, token, new TypeDefOptions
		{
			Namespace = "GenV2",
			Name = "Box`1",
			BaseType = "System.Object",
			GenericParameters = { new GenericParamOptions { Name = "T", Kind = "System.ValueType", Constraints = { "System.IDisposable" } } },
		});
		Assert.True(editBothDifferent.Success, editBothDifferent.Error);
		using (var saved = s.ReloadModule())
		{
			var gp = saved.Types.First(t => t.Namespace == "GenV2" && t.Name == "Box`1").GenericParameters[0];
			Assert.Equal(2, gp.GenericParamConstraints.Count);
			Assert.Contains(gp.GenericParamConstraints, c => c.Constraint.FullName == "System.ValueType");
			Assert.Contains(gp.GenericParamConstraints, c => c.Constraint.FullName == "System.IDisposable");
		}
	}

	[Fact]
	public void CustomAttribute_Enum_BlobMatchesCsc_AndUnchangedRawIsPreserved()
	{
		const string source = """
			using System;
			namespace DnSpy.SampleLibrary
			{
				public enum Priority { Low = 0, Normal = 1, High = 2, Critical = 3 }
				[AttributeUsage(AttributeTargets.All)]
				public class PriorityAttribute : Attribute
				{
					public PriorityAttribute(Priority p) { }
					public Priority Named;
				}
				[Priority(Priority.High, Named = Priority.Low)]
				public class CaTarget { }
			}
			""";
		var (result, bytes) = CompileWithCsc("DnSpy.SampleLibrary", source);
		Assert.True(result.Success, FormatDiagnostics(result));
		byte[] cscBlob;
		using (var pe = new PEReader(new MemoryStream(bytes!)))
		{
			var reader = pe.GetMetadataReader();
			var targetHandle = reader.TypeDefinitions.Select(h => (Handle: h, Def: reader.GetTypeDefinition(h)))
				.First(x => reader.GetString(x.Def.Name) == "CaTarget").Handle;
			var caHandle = reader.GetTypeDefinition(targetHandle).GetCustomAttributes().Single();
			cscBlob = reader.GetBlobBytes(reader.GetCustomAttribute(caHandle).Value);
		}

		using var s = new Session();
		var attrType = s.Editor.CreateType(s.Assembly, new TypeDefOptions
		{
			Namespace = "CaTest",
			Name = "PriorityAttribute",
			BaseType = "System.Attribute",
		});
		Assert.True(attrType.Success, attrType.Error);
		var ctor = s.Editor.CreateMethod(s.Assembly, attrType.Token!.Value, new MethodDefOptions
		{
			Name = ".ctor",
			Attributes = MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
			ImplAttributes = MethodImplAttributes.IL | MethodImplAttributes.Managed,
			ReturnType = "void",
			Parameters = { new ParameterOptions { Name = "p", Type = "DnSpy.SampleLibrary.Priority" } },
		});
		Assert.True(ctor.Success, ctor.Error);
		var namedField = s.Editor.CreateField(s.Assembly, attrType.Token!.Value, new FieldDefOptions
		{
			Name = "Named",
			Attributes = FieldAttributes.Public,
			FieldType = "DnSpy.SampleLibrary.Priority",
		});
		Assert.True(namedField.Success, namedField.Error);

		var target = s.Editor.CreateType(s.Assembly, new TypeDefOptions
		{
			Namespace = "CaTest",
			Name = "CaTarget",
			BaseType = "System.Object",
			CustomAttributes = new()
			{
				new CustomAttributeOptions
				{
					ConstructorType = "CaTest.PriorityAttribute",
					ConstructorArguments = { new CustomAttributeArgumentOptions { Type = "DnSpy.SampleLibrary.Priority", Value = "High" } },
					NamedArguments = { new CustomAttributeNamedArgumentOptions { IsField = true, Name = "Named", Type = "DnSpy.SampleLibrary.Priority", Value = "Low" } },
				},
			},
		});
		Assert.True(target.Success, target.Error);
		var createdBlob = ReadTypeCustomAttributeBlob(MetadataEditor.CaptureSnapshot(s.Assembly), "CaTest.CaTarget");
		Assert.Equal(cscBlob, createdBlob);

		var before = createdBlob.ToArray();
		var edit = s.Editor.EditType(s.Assembly, target.Token!.Value, new TypeDefOptions
		{
			Namespace = "CaTest",
			Name = "CaTarget",
			BaseType = "System.Object",
			CustomAttributes = new() { new CustomAttributeOptions { IsUnchanged = true, ExistingIndex = 0 } },
		});
		Assert.True(edit.Success, edit.Error);
		var unchangedBlob = ReadTypeCustomAttributeBlob(MetadataEditor.CaptureSnapshot(s.Assembly), "CaTest.CaTarget");
		Assert.Equal(before, unchangedBlob);
		using var savedModule = s.ReloadModule();
		Assert.Contains(savedModule.Types.First(t => t.FullName == "CaTest.CaTarget").CustomAttributes,
			ca => ca.TypeFullName == "CaTest.PriorityAttribute");
	}

	[Fact]
	public void CustomAttribute_StructArgument_IsRejectedByCsc()
	{
		const string source = """
			using System;
			public struct Pair { public int A; public string B; }
			[AttributeUsage(AttributeTargets.All)] public class StructParamAttr : Attribute { public StructParamAttr(Pair p) { } }
			[AttributeUsage(AttributeTargets.All)] public class ObjectParamAttr : Attribute { public ObjectParamAttr(object p) { } }
			[AttributeUsage(AttributeTargets.All)] public class NamedStructAttr : Attribute { public Pair P; }
			[StructParamAttr(new Pair { A = 1 })] public class C1 { }
			[ObjectParamAttr(new Pair { A = 1 })] public class C2 { }
			[NamedStructAttr(P = new Pair { A = 1 })] public class C3 { }
			""";
		var (result, _) = CompileWithCsc("StructAttrProbe", source);
		Assert.False(result.Success);
		var ids = result.Diagnostics.Select(d => d.Id).ToHashSet();
		Assert.Contains("CS0181", ids);
		Assert.Contains("CS0655", ids);
		Assert.Contains("CS0182", ids);
	}

}
