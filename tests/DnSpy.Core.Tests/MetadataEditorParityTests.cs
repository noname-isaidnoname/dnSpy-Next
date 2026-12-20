using System.Runtime.Loader;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;
using Xunit;
using dnSpySample = DnSpy.SampleLibrary;

namespace DnSpy.Core.Tests;

public sealed class MetadataEditorParityTests
{
	private static string CreateTempDir() =>
		Path.Combine(Path.GetTempPath(), "dnspy-metadata-parity", Guid.NewGuid().ToString("N"));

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
			try { if (Directory.Exists(Dir)) Directory.Delete(Dir, recursive: true); } catch { }
		}
	}

	private static TypeDef? FindType(ModuleDef module, string ns, string name) =>
		module.Types.FirstOrDefault(t => t.Namespace == ns && t.Name == name);

	private static void AssertValidSavedModule(ModuleDef module)
	{
		Assert.DoesNotContain(module.GetTypes(), t =>
			(t.Name?.String ?? "").StartsWith("dummy_ptr", StringComparison.OrdinalIgnoreCase) ||
			(t.Name?.String ?? "").StartsWith("dummy.", StringComparison.OrdinalIgnoreCase));
	}

	private static CustomAttributeOptions ObsoleteAttribute(string message) => new()
	{
		ConstructorType = "System.ObsoleteAttribute",
		ConstructorArguments = { new CustomAttributeArgumentOptions { Type = "System.String", Value = message } },
	};

	private static DeclSecurityOptions DemandSecurity() => new()
	{
		Action = SecurityAction.Demand,
		SecurityAttributes =
		{
			new SecurityAttributeOptions
			{
				Type = "System.Security.Permissions.SecurityPermissionAttribute",
				NamedArguments =
				{
					new CustomAttributeNamedArgumentOptions { IsField = false, Name = "Unrestricted", Type = "System.Boolean", Value = "true" },
				},
			},
		},
	};

	[Fact]
	public void Type_CustomAttributes_SecurityDeclarations_Interfaces_RoundTrip()
	{
		using var s = new Session();
		var token = s.Assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem")!.Token;
		var edit = s.Editor.EditType(s.Assembly, token, new TypeDefOptions
		{
			Namespace = "DnSpy.SampleLibrary",
			Name = "WorkItem",
			Attributes = TypeAttributes.Public | TypeAttributes.AutoLayout | TypeAttributes.Class | TypeAttributes.AnsiClass,
			BaseType = "System.Object",
			InterfaceImpls =
			new() {
				new InterfaceImplOptions
				{
					TypeName = "System.IDisposable",
					CustomAttributes = new() { ObsoleteAttribute("iface") },
				},
			},
			CustomAttributes = new() { ObsoleteAttribute("type") },
			DeclSecurities = new() { DemandSecurity() },
		});
		Assert.True(edit.Success, edit.Error);
		var workItem = Assert.IsAssignableFrom<TypeDef>(s.Assembly.FindNodeByToken(token)!.MetadataObject);
		Assert.Single(workItem.CustomAttributes);
		Assert.Equal("System.ObsoleteAttribute", workItem.CustomAttributes[0].TypeFullName);
		Assert.Equal("type", workItem.CustomAttributes[0].ConstructorArguments[0].Value?.ToString());
		Assert.True(workItem.HasSecurity);
		Assert.Single(workItem.DeclSecurities);
		Assert.Equal(SecurityAction.Demand, workItem.DeclSecurities[0].Action);
		Assert.Single(workItem.DeclSecurities[0].SecurityAttributes);
		Assert.Single(workItem.Interfaces);
		Assert.Equal("System.IDisposable", workItem.Interfaces[0].Interface.FullName);
		Assert.Single(workItem.Interfaces[0].CustomAttributes);
		Assert.Equal("iface", workItem.Interfaces[0].CustomAttributes[0].ConstructorArguments[0].Value?.ToString());

		using (var saved = s.LoadSavedModule())
		{
			AssertValidSavedModule(saved);
			var savedType = FindType(saved, "DnSpy.SampleLibrary", "WorkItem")!;
			Assert.Single(savedType.CustomAttributes);
			Assert.Equal("type", savedType.CustomAttributes[0].ConstructorArguments[0].Value?.ToString());
			Assert.Single(savedType.DeclSecurities);
			Assert.True(savedType.HasSecurity);
			Assert.Single(savedType.Interfaces);
			Assert.Single(savedType.Interfaces[0].CustomAttributes);
		}

		// Editing with null attribute/interface lists preserves existing metadata.
		var preserve = s.Editor.EditType(s.Assembly, token, new TypeDefOptions
		{
			Namespace = "DnSpy.SampleLibrary",
			Name = "WorkItem",
			Attributes = TypeAttributes.Public | TypeAttributes.AutoLayout | TypeAttributes.Class | TypeAttributes.AnsiClass,
			BaseType = "System.Object",
		});
		Assert.True(preserve.Success, preserve.Error);
		var preserved = Assert.IsAssignableFrom<TypeDef>(s.Assembly.FindNodeByToken(token)!.MetadataObject);
		Assert.Single(preserved.CustomAttributes);
		Assert.Single(preserved.DeclSecurities);
		Assert.Single(preserved.Interfaces);
	}

	[Fact]
	public void Method_Signature_ImplMap_Overrides_Attrs_Security_RoundTrip()
	{
		using var s = new Session();
		var boardNode = s.Assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var methods = boardNode.GetChildren().Where(n => n.Kind == AssemblyNodeKind.Method).ToList();
		var declToken = methods.First().Token;
		var bodyToken = methods.Skip(1).First().Token;

		var create = s.Editor.CreateMethod(s.Assembly, boardNode.Token, new MethodDefOptions
		{
			Name = "NativeHelper",
			Attributes = MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig |
				MethodAttributes.PinvokeImpl,
			ImplAttributes = MethodImplAttributes.IL | MethodImplAttributes.Managed | MethodImplAttributes.PreserveSig |
				MethodImplAttributes.NoInlining,
			CallingConvention = CallingConvention.StdCall,
			HasThis = false,
			ReturnType = "int",
			Parameters = { new ParameterOptions { Name = "value", Type = "int" } },
			ImplMap = new ImplMapOptions
			{
				ModuleName = "kernel32.dll",
				Name = "GetValue",
				Attributes = PInvokeAttributes.CallConvWinapi | PInvokeAttributes.CharSetAnsi |
					PInvokeAttributes.NoMangle | PInvokeAttributes.SupportsLastError,
			},
			ImplMapSpecified = true,
			Overrides =
			new() {
				new MethodOverrideOptions { MethodDeclarationToken = declToken },
			},
			CustomAttributes = new() { ObsoleteAttribute("method") },
			DeclSecurities = new() { DemandSecurity() },
		});
		Assert.True(create.Success, create.Error);
		var method = Assert.IsAssignableFrom<MethodDef>(s.Assembly.FindNodeByToken(create.Token!.Value)!.MetadataObject);
		Assert.True(method.IsStatic);
		Assert.False(method.HasThis);
		Assert.Equal(CallingConvention.StdCall, method.CallingConvention & CallingConvention.Mask);
		Assert.NotNull(method.ImplMap);
		Assert.Equal("GetValue", method.ImplMap.Name?.String);
		Assert.Equal("kernel32.dll", method.ImplMap.Module?.Name?.String);
		Assert.True(method.ImplMap.Attributes.HasFlag(PInvokeAttributes.NoMangle));
		Assert.True(method.ImplMap.Attributes.HasFlag(PInvokeAttributes.SupportsLastError));
		Assert.True(method.IsNoInlining);
		Assert.Single(method.Overrides);
		Assert.Equal(declToken, (int)method.Overrides[0].MethodDeclaration.MDToken.Raw);
		Assert.Equal(create.Token!.Value, (int)method.Overrides[0].MethodBody.MDToken.Raw);
		Assert.Single(method.CustomAttributes);
		Assert.Single(method.DeclSecurities);
		Assert.True(method.HasSecurity);
		Assert.Null(method.Body);

		// Edit: explicit this + vararg sentinel and no implmap (clears pinvoke flag).
		var edit = s.Editor.EditMethod(s.Assembly, create.Token!.Value, new MethodDefOptions
		{
			Name = "NativeHelper",
			Attributes = MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.Virtual | MethodAttributes.NewSlot,
			ImplAttributes = MethodImplAttributes.IL | MethodImplAttributes.Managed,
			CallingConvention = CallingConvention.VarArg,
			HasThis = true,
			ExplicitThis = true,
			SentinelParameterIndex = 1,
			ReturnType = "void",
			Parameters =
			{
				new ParameterOptions { Name = "a", Type = "int" },
				new ParameterOptions { Name = "b", Type = "string" },
			},
			ImplMapSpecified = true,
			ImplMap = null,
			Overrides = new List<MethodOverrideOptions>(),
			CustomAttributes = new List<CustomAttributeOptions>(),
			DeclSecurities = new List<DeclSecurityOptions>(),
		});
		Assert.True(edit.Success, edit.Error);
		var edited = Assert.IsAssignableFrom<MethodDef>(s.Assembly.FindNodeByToken(create.Token.Value)!.MetadataObject);
		Assert.True(edited.HasThis);
		Assert.True(edited.ExplicitThis);
		Assert.Equal(CallingConvention.VarArg, edited.CallingConvention & CallingConvention.Mask);
		Assert.Single(edited.MethodSig.Params);
		Assert.Single(edited.MethodSig.ParamsAfterSentinel);
		Assert.Null(edited.ImplMap);
		Assert.False(edited.IsPinvokeImpl);
		Assert.Empty(edited.Overrides);
		Assert.Empty(edited.CustomAttributes);
		Assert.Empty(edited.DeclSecurities);
		Assert.False(edited.HasSecurity);

		// Add back attrs/overrides and verify save/reload.
		var edit2 = s.Editor.EditMethod(s.Assembly, create.Token.Value, new MethodDefOptions
		{
			Name = "NativeHelper",
			Attributes = MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig | MethodAttributes.PinvokeImpl,
			ImplAttributes = MethodImplAttributes.IL | MethodImplAttributes.Managed,
			HasThis = false,
			ReturnType = "int",
			Parameters = { new ParameterOptions { Name = "value", Type = "int" } },
			ImplMap = new ImplMapOptions { ModuleName = "user32.dll", Name = "GetValue2", Attributes = PInvokeAttributes.CallConvStdcall },
			ImplMapSpecified = true,
			Overrides = new() { new MethodOverrideOptions { MethodDeclarationToken = declToken } },
			CustomAttributes = new() { ObsoleteAttribute("method") },
			DeclSecurities = new() { DemandSecurity() },
		});
		Assert.True(edit2.Success, edit2.Error);
		using var saved = s.LoadSavedModule();
		AssertValidSavedModule(saved);
		var savedType = FindType(saved, "DnSpy.SampleLibrary", "TaskBoard")!;
		var savedMethod = savedType.Methods.First(m => m.Name == "NativeHelper");
		Assert.True(savedMethod.IsStatic);
		Assert.NotNull(savedMethod.ImplMap);
		Assert.Equal("GetValue2", savedMethod.ImplMap.Name);
		Assert.Equal("user32.dll", savedMethod.ImplMap.Module?.Name);
		Assert.Single(savedMethod.Overrides);
		Assert.Single(savedMethod.CustomAttributes);
		Assert.Single(savedMethod.DeclSecurities);
		Assert.True(savedMethod.HasSecurity);
	}

	[Fact]
	public void Field_Marshal_ImplMap_InitialValue_CustomAttributes_RoundTrip()
	{
		using var s = new Session();
		var boardNode = s.Assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var create = s.Editor.CreateField(s.Assembly, boardNode.Token, new FieldDefOptions
		{
			Name = "Marshaled",
			Attributes = FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.HasFieldMarshal |
				FieldAttributes.PinvokeImpl | FieldAttributes.HasFieldRVA,
			FieldType = "int",
			MarshalTypeSpecified = true,
			MarshalType = new MarshalTypeOptions { NativeType = "I4" },
			ImplMapSpecified = true,
			ImplMap = new ImplMapOptions { ModuleName = "native.dll", Name = "field_name", Attributes = PInvokeAttributes.CharSetAnsi },
			FieldRvaSpecified = true,
			InitialValue = new byte[] { 1, 2, 3, 4 },
			RVA = 0,
			CustomAttributes = new() { ObsoleteAttribute("field") },
		});
		Assert.True(create.Success, create.Error);
		var field = Assert.IsAssignableFrom<FieldDef>(s.Assembly.FindNodeByToken(create.Token!.Value)!.MetadataObject);
		Assert.NotNull(field.MarshalType);
		Assert.Equal(NativeType.I4, field.MarshalType.NativeType);
		Assert.True(field.IsPinvokeImpl);
		Assert.NotNull(field.ImplMap);
		Assert.Equal("field_name", field.ImplMap.Name?.String);
		Assert.Equal(new byte[] { 1, 2, 3, 4 }, field.InitialValue);
		Assert.Single(field.CustomAttributes);

		using (var saved = s.LoadSavedModule())
		{
			AssertValidSavedModule(saved);
			var savedBoard = FindType(saved, "DnSpy.SampleLibrary", "TaskBoard")!;
			var savedField = savedBoard.Fields.First(f => f.Name == "Marshaled");
			Assert.NotNull(savedField.MarshalType);
			Assert.Equal(NativeType.I4, savedField.MarshalType.NativeType);
			Assert.NotNull(savedField.ImplMap);
			Assert.Equal("field_name", savedField.ImplMap.Name);
			Assert.Equal(new byte[] { 1, 2, 3, 4 }, savedField.InitialValue);
			Assert.Single(savedField.CustomAttributes);
		}

		// RawBlob marshal + clear constant on another field.
		var edit = s.Editor.EditField(s.Assembly, create.Token.Value, new FieldDefOptions
		{
			Name = "Marshaled",
			Attributes = FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.HasFieldMarshal,
			FieldType = "int",
			MarshalTypeSpecified = true,
			MarshalType = new MarshalTypeOptions { NativeType = "RawBlob", RawData = new byte[] { 0xFF, 0x0B } },
			ImplMapSpecified = true,
			ImplMap = null,
			FieldRvaSpecified = true,
			InitialValue = null,
		});
		Assert.True(edit.Success, edit.Error);
		var edited = Assert.IsAssignableFrom<FieldDef>(s.Assembly.FindNodeByToken(create.Token.Value)!.MetadataObject);
		Assert.NotNull(edited.MarshalType);
		Assert.Null(edited.InitialValue);
		Assert.False(edited.IsPinvokeImpl);
		Assert.Single(edited.CustomAttributes); // null list preserves existing
	}

	[Fact]
	public void Property_And_Event_ExtraAccessors_And_CustomAttributes_RoundTrip()
	{
		using var s = new Session();
		var boardToken = s.Assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!.Token;
		int CreateMethod(string name, string ret)
		{
			var r = s.Editor.CreateMethod(s.Assembly, boardToken, new MethodDefOptions
			{
				Name = name,
				Attributes = MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName,
				ReturnType = ret,
			});
			Assert.True(r.Success, r.Error);
			return r.Token!.Value;
		}
		var get1 = CreateMethod("get_Alpha", "int");
		var get2 = CreateMethod("get_Alpha2", "int");
		var set1 = CreateMethod("set_Alpha", "void");
		var set2 = CreateMethod("set_Alpha2", "void");
		var other = CreateMethod("AlphaOther", "void");
		var prop = s.Editor.CreateProperty(s.Assembly, boardToken, new PropertyDefOptions
		{
			Name = "Alpha",
			ReturnType = "int",
			GetterMethodTokens = { get1, get2 },
			SetterMethodTokens = { set1, set2 },
			OtherMethodTokens = { other },
			CustomAttributes = new() { ObsoleteAttribute("prop") },
		});
		Assert.True(prop.Success, prop.Error);
		var p = Assert.IsAssignableFrom<PropertyDef>(s.Assembly.FindNodeByToken(prop.Token!.Value)!.MetadataObject);
		Assert.Equal(2, p.GetMethods.Count);
		Assert.Equal(2, p.SetMethods.Count);
		Assert.Single(p.OtherMethods);
		Assert.Single(p.CustomAttributes);
		Assert.True(Assert.IsAssignableFrom<MethodDef>(s.Assembly.FindNodeByToken(get2)!.MetadataObject).IsGetter);

		var add = CreateMethod("add_Beta", "void");
		var rem = CreateMethod("remove_Beta", "void");
		var raise = CreateMethod("raise_Beta", "void");
		var evOther = CreateMethod("BetaOther", "void");
		var evt = s.Editor.CreateEvent(s.Assembly, boardToken, new EventDefOptions
		{
			Name = "Beta",
			EventType = "System.EventHandler",
			AddMethodToken = add,
			RemoveMethodToken = rem,
			InvokeMethodToken = raise,
			OtherMethodTokens = { evOther },
			CustomAttributes = new() { ObsoleteAttribute("event") },
		});
		Assert.True(evt.Success, evt.Error);
		var e = Assert.IsAssignableFrom<EventDef>(s.Assembly.FindNodeByToken(evt.Token!.Value)!.MetadataObject);
		Assert.Equal(add, (int)e.AddMethod!.MDToken.Raw);
		Assert.Equal(raise, (int)e.InvokeMethod!.MDToken.Raw);
		Assert.Single(e.OtherMethods);
		Assert.Single(e.CustomAttributes);

		using var saved = s.LoadSavedModule();
		AssertValidSavedModule(saved);
		var savedBoard = FindType(saved, "DnSpy.SampleLibrary", "TaskBoard")!;
		var savedProp = savedBoard.Properties.First(x => x.Name == "Alpha");
		Assert.Equal(2, savedProp.GetMethods.Count);
		Assert.Equal(2, savedProp.SetMethods.Count);
		Assert.Single(savedProp.OtherMethods);
		Assert.Single(savedProp.CustomAttributes);
		var savedEvt = savedBoard.Events.First(x => x.Name == "Beta");
		Assert.Single(savedEvt.OtherMethods);
		Assert.Single(savedEvt.CustomAttributes);
	}

	[Fact]
	public void Assembly_CustomAttributes_And_Security_RoundTrip()
	{
		using var s = new Session();
		var edit = s.Editor.EditAssembly(s.Assembly, new AssemblyMetadataOptions
		{
			Name = "DnSpy.SampleLibrary",
			Version = new Version(1, 0, 0, 0),
			Culture = "",
			HashAlgorithm = AssemblyHashAlgorithm.SHA1,
			Attributes = AssemblyAttributes.None,
			PublicKey = Array.Empty<byte>(),
			CustomAttributes = new() { ObsoleteAttribute("assembly") },
			DeclSecurities = new() { DemandSecurity() },
		});
		Assert.True(edit.Success, edit.Error);
		using var saved = s.LoadSavedModule();
		AssertValidSavedModule(saved);
		var asm = saved.Assembly!;
		Assert.Contains(asm.CustomAttributes, a => a.TypeFullName == "System.ObsoleteAttribute");
		Assert.Single(asm.DeclSecurities);
	}

	[Fact]
	public void EditModule_UpdatesNameVersionsGuidsFlagsAndRoundTrips()
	{
		using var s = new Session();
		var module = s.Assembly.Module;
		var newMvid = Guid.NewGuid();
		var opts = new ModuleMetadataOptions
		{
			Name = "RenamedModule.dll",
			Kind = module.Kind,
			Mvid = newMvid,
			EncId = null,
			EncBaseId = null,
			RuntimeVersion = module.RuntimeVersion,
			Cor20HeaderRuntimeVersion = module.Cor20HeaderRuntimeVersion,
			TablesHeaderVersion = module.TablesHeaderVersion,
			Cor20HeaderFlags = module.Cor20HeaderFlags,
			Machine = module.Machine,
			Characteristics = module.Characteristics,
			DllCharacteristics = module.DllCharacteristics,
			EntryPointKind = MetadataEntryPointKind.None,
			CustomAttributes = new() { ObsoleteAttribute("module") },
		};
		var edit = s.Editor.EditModule(s.Assembly, opts);
		Assert.True(edit.Success, edit.Error);
		Assert.Equal("RenamedModule.dll", s.Assembly.ModuleName);
		Assert.Equal(newMvid, s.Assembly.Mvid);
		using var saved = s.LoadSavedModule();
		AssertValidSavedModule(saved);
		Assert.Equal("RenamedModule.dll", saved.Name?.String);
		Assert.Equal(newMvid, saved.Mvid);
		Assert.Contains(saved.CustomAttributes, a => a.TypeFullName == "System.ObsoleteAttribute");

		// Entry point: managed token and native RVA round-trip.
		var epMethod = s.Assembly.Module.GetTypes().SelectMany(t => t.Methods)
			.First(m => m.IsStatic && m.ReturnType.FullName == "System.Void" && m.Parameters.Count == 0);
		var epToken = (int)epMethod.MDToken.Raw;
		var opts2 = new ModuleMetadataOptions
		{
			Name = "RenamedModule.dll",
			Kind = s.Assembly.Module.Kind,
			Mvid = newMvid,
			RuntimeVersion = s.Assembly.Module.RuntimeVersion,
			Cor20HeaderRuntimeVersion = s.Assembly.Module.Cor20HeaderRuntimeVersion,
			TablesHeaderVersion = s.Assembly.Module.TablesHeaderVersion,
			Cor20HeaderFlags = s.Assembly.Module.Cor20HeaderFlags,
			Machine = s.Assembly.Module.Machine,
			Characteristics = s.Assembly.Module.Characteristics,
			DllCharacteristics = s.Assembly.Module.DllCharacteristics,
			EntryPointKind = MetadataEntryPointKind.Managed,
			ManagedEntryPointToken = epToken,
		};
		var editEp = s.Editor.EditModule(s.Assembly, opts2);
		Assert.True(editEp.Success, editEp.Error);
		using (var epSaved = s.LoadSavedModule())
		{
			var savedEp = epSaved.ManagedEntryPoint as MethodDef;
			Assert.NotNull(savedEp);
			Assert.Equal(epToken, (int)savedEp!.MDToken.Raw);
		}
		opts2.EntryPointKind = MetadataEntryPointKind.Native;
		opts2.ManagedEntryPointToken = null;
		opts2.NativeEntryPointRva = 0x1000;
		var editNative = s.Editor.EditModule(s.Assembly, opts2);
		Assert.True(editNative.Success, editNative.Error);
		using (var nativeSaved = s.LoadSavedModule())
		{
			Assert.Equal(0x1000u, (uint)nativeSaved.NativeEntryPoint);
			Assert.True(nativeSaved.Cor20HeaderFlags.HasFlag(ComImageFlags.NativeEntryPoint));
		}
		opts2.EntryPointKind = MetadataEntryPointKind.None;
		opts2.NativeEntryPointRva = null;
		Assert.True(s.Editor.EditModule(s.Assembly, opts2).Success);
		using (var noneSaved = s.LoadSavedModule())
		{
			Assert.Null(noneSaved.ManagedEntryPoint);
			Assert.Equal(0u, (uint)noneSaved.NativeEntryPoint);
		}
	}

	[Fact]
	public void Resources_CreateEditDelete_Embedded_AssemblyLinked_FileLinked_RoundTrip()
	{
		using var s = new Session();
		var embedded = s.Editor.CreateResource(s.Assembly, new ResourceOptions
		{
			Kind = MetadataResourceKind.Embedded,
			Name = "embedded.bin",
			Attributes = ManifestResourceAttributes.Public,
			Data = new byte[] { 1, 2, 3, 4, 5 },
			CustomAttributes = new() { ObsoleteAttribute("resource") },
		});
		Assert.True(embedded.Success, embedded.Error);
		var assemblyLinked = s.Editor.CreateResource(s.Assembly, new ResourceOptions
		{
			Kind = MetadataResourceKind.AssemblyLinked,
			Name = "linked.asm",
			Attributes = ManifestResourceAttributes.Private,
			AssemblyName = "DnSpy.SampleLibrary",
			AssemblyVersion = new Version(1, 0, 0, 0),
		});
		Assert.True(assemblyLinked.Success, assemblyLinked.Error);
		var fileLinked = s.Editor.CreateResource(s.Assembly, new ResourceOptions
		{
			Kind = MetadataResourceKind.Linked,
			Name = "linked.file",
			Attributes = ManifestResourceAttributes.Public,
			FileName = "somefile.dat",
			FileHash = new byte[] { 9, 8, 7 },
			FileContainsNoMetadata = true,
		});
		Assert.True(fileLinked.Success, fileLinked.Error);

		var edit = s.Editor.EditResource(s.Assembly, "embedded.bin", new ResourceOptions
		{
			Kind = MetadataResourceKind.Embedded,
			Name = "embedded2.bin",
			Attributes = ManifestResourceAttributes.Private,
			Data = new byte[] { 9, 9 },
		});
		Assert.True(edit.Success, edit.Error);

		using (var saved = s.LoadSavedModule())
		{
			AssertValidSavedModule(saved);
			Assert.Equal(3, saved.Resources.Count);
			var er = Assert.IsAssignableFrom<EmbeddedResource>(saved.Resources.First(r => r.Name == "embedded2.bin"));
			Assert.Equal(new byte[] { 9, 9 }, er.CreateReader().ToArray());
			Assert.True(er.IsPrivate);
			Assert.Single(er.CustomAttributes);
			var al = Assert.IsAssignableFrom<AssemblyLinkedResource>(saved.Resources.First(r => r.Name == "linked.asm"));
			Assert.Equal("DnSpy.SampleLibrary", al.Assembly.Name?.String);
			var lr = Assert.IsAssignableFrom<LinkedResource>(saved.Resources.First(r => r.Name == "linked.file"));
			Assert.Equal("somefile.dat", lr.File.Name?.String);
			Assert.Equal(new byte[] { 9, 8, 7 }, lr.File.HashValue);
		}

		var del = s.Editor.DeleteResource(s.Assembly, "embedded2.bin");
		Assert.True(del.Success, del.Error);
		using var saved2 = s.LoadSavedModule();
		Assert.Equal(2, saved2.Resources.Count);
		Assert.DoesNotContain(saved2.Resources, r => r.Name == "embedded2.bin");
		var delLinked = s.Editor.DeleteResource(s.Assembly, "linked.file");
		Assert.True(delLinked.Success, delLinked.Error);
		using var saved3 = s.LoadSavedModule();
		AssertValidSavedModule(saved3);
		Assert.Single(saved3.Resources);
		Assert.DoesNotContain(saved3.Resources, r => r.Name == "linked.file");
	}

	[Fact]
	public void Namespace_Rename_MoveToEmpty_And_Delete_UpdateTypesAndRefs()
	{
		using var s = new Session();
		// Create a type reference to DnSpy.SampleLibrary.WorkItem inside the module.
		var create = s.Editor.CreateType(s.Assembly, new TypeDefOptions
		{
			Namespace = "Other",
			Name = "Holder",
			Attributes = TypeAttributes.Public | TypeAttributes.AutoLayout | TypeAttributes.Class | TypeAttributes.AnsiClass,
			BaseType = "System.Object",
		});
		Assert.True(create.Success, create.Error);
		var rename = s.Editor.RenameNamespace(s.Assembly, "DnSpy.SampleLibrary", "Renamed.Ns");
		Assert.True(rename.Success, rename.Error);
		Assert.Null(FindType(s.Assembly.Module, "DnSpy.SampleLibrary", "WorkItem"));
		Assert.NotNull(FindType(s.Assembly.Module, "Renamed.Ns", "WorkItem"));

		var move = s.Editor.MoveTypesToEmptyNamespace(s.Assembly, "Renamed.Ns");
		Assert.True(move.Success, move.Error);
		Assert.NotNull(FindType(s.Assembly.Module, "", "WorkItem"));

		// Delete namespace removes its top-level types.
		var del = s.Editor.DeleteNamespace(s.Assembly, "Other");
		Assert.True(del.Success, del.Error);
		Assert.Null(FindType(s.Assembly.Module, "Other", "Holder"));
		using var saved = s.LoadSavedModule();
		AssertValidSavedModule(saved);
		Assert.NotNull(FindType(saved, "", "WorkItem"));
		Assert.DoesNotContain(saved.Types, t => t.Namespace == "Other");
	}

	[Fact]
	public void DuplicateType_PreservesAttributes_Security_Interfaces_Marshal_ImplMap_Rva_Overrides()
	{
		using var s = new Session();
		var boardNode = s.Assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var methods = boardNode.GetChildren().Where(n => n.Kind == AssemblyNodeKind.Method).ToList();
		var m1 = methods[0].Token;
		var m2 = methods[1].Token;

		var editType = s.Editor.EditType(s.Assembly, boardNode.Token, new TypeDefOptions
		{
			Namespace = "DnSpy.SampleLibrary",
			Name = "TaskBoard",
			Attributes = TypeAttributes.Public | TypeAttributes.AutoLayout | TypeAttributes.Class | TypeAttributes.AnsiClass,
			BaseType = "System.Object",
			InterfaceImpls = new() { new InterfaceImplOptions { TypeName = "System.IDisposable", CustomAttributes = new() { ObsoleteAttribute("i") } } },
			CustomAttributes = new() { ObsoleteAttribute("t") },
			DeclSecurities = new() { DemandSecurity() },
		});
		Assert.True(editType.Success, editType.Error);
		var createdMethod = s.Editor.CreateMethod(s.Assembly, boardNode.Token, new MethodDefOptions
		{
			Name = "DupNative",
			Attributes = MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig | MethodAttributes.PinvokeImpl,
			ImplAttributes = MethodImplAttributes.IL | MethodImplAttributes.Managed,
			ReturnType = "void",
			ImplMapSpecified = true,
			ImplMap = new ImplMapOptions { ModuleName = "mod.dll", Name = "fn", Attributes = PInvokeAttributes.CharSetAnsi },
			Overrides = new List<MethodOverrideOptions> { new() { MethodDeclarationToken = m2 } },
			CustomAttributes = new List<CustomAttributeOptions> { ObsoleteAttribute("m") },
			DeclSecurities = new List<DeclSecurityOptions> { DemandSecurity() },
		});
		Assert.True(createdMethod.Success, createdMethod.Error);

		var editField = s.Editor.EditField(s.Assembly,
			boardNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Field).Token,
			new FieldDefOptions
			{
				Name = boardNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Field).Name,
				Attributes = FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.HasFieldMarshal | FieldAttributes.HasFieldRVA,
				FieldType = "int",
				MarshalTypeSpecified = true,
				MarshalType = new MarshalTypeOptions { NativeType = "I4" },
				FieldRvaSpecified = true,
				InitialValue = new byte[] { 5, 6, 7, 8 },
				CustomAttributes = new() { ObsoleteAttribute("f") },
			});
		Assert.True(editField.Success, editField.Error);

		var dup = s.Editor.DuplicateType(s.Assembly, boardNode.Token, new DuplicateOptions { Name = "TaskBoardDup" });
		Assert.True(dup.Success, dup.Error);
		var copy = Assert.IsAssignableFrom<TypeDef>(s.Assembly.FindNodeByToken(dup.Token!.Value)!.MetadataObject);
		Assert.Single(copy.Interfaces);
		Assert.Single(copy.Interfaces[0].CustomAttributes);
		Assert.Single(copy.CustomAttributes);
		Assert.Single(copy.DeclSecurities);
		var copyField = copy.Fields.First(f => f.Name == boardNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Field).Name);
		Assert.NotNull(copyField.MarshalType);
		Assert.Equal(new byte[] { 5, 6, 7, 8 }, copyField.InitialValue);
		Assert.Single(copyField.CustomAttributes);
		var copyMethod = copy.Methods.First(m => m.Name == "DupNative");
		Assert.NotNull(copyMethod.ImplMap);
		Assert.Single(copyMethod.Overrides);
		Assert.Single(copyMethod.CustomAttributes);
		Assert.Single(copyMethod.DeclSecurities);

		using var saved = s.LoadSavedModule();
		AssertValidSavedModule(saved);
		var savedCopy = FindType(saved, "DnSpy.SampleLibrary", "TaskBoardDup");
		Assert.NotNull(savedCopy);
		Assert.Single(savedCopy!.Interfaces);
		Assert.Single(savedCopy.Interfaces[0].CustomAttributes);
		Assert.Single(savedCopy.CustomAttributes);
		Assert.Single(savedCopy.DeclSecurities);
	}
}
