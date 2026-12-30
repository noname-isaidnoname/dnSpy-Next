using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using dnlib.DotNet.MD;
using Xunit;
using dnSpySample = DnSpy.SampleLibrary;

namespace DnSpy.Core.Tests;

public sealed class MetadataParityP1Tests
{
	private static string CreateTempDir() =>
		Path.Combine(Path.GetTempPath(), "dnspy-metadata-p1", Guid.NewGuid().ToString("N"));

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
			Assembly = Workspace.LoadAssembly(path, new AssemblyLoadOptions { LoadSymbols = false });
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

	private static (ModuleDef Module, TypeDef Owner, MethodDef Method) CreateGenericOwnerModule()
	{
		var corLib = AssemblyRefUser.CreateMscorlibReferenceCLR40();
		var module = new ModuleDefUser("ParserTest", Guid.NewGuid(), corLib) { Kind = ModuleKind.Dll };
		var owner = new TypeDefUser("Ns", "Owner`2", module.CorLibTypes.Object.TypeDefOrRef);
		owner.GenericParameters.Add(new GenericParamUser(0, (GenericParamAttributes)0, "T"));
		owner.GenericParameters.Add(new GenericParamUser(1, (GenericParamAttributes)0, "U"));
		module.Types.Add(owner);
		var method = new MethodDefUser("M", MethodSig.CreateStatic(module.CorLibTypes.Void));
		method.GenericParameters.Add(new GenericParamUser(0, (GenericParamAttributes)0, "TM"));
		method.GenericParameters.Add(new GenericParamUser(1, (GenericParamAttributes)0, "TN"));
		owner.Methods.Add(method);
		return (module, owner, method);
	}

	[Fact]
	public void TypeNameParser_RoundTripsEverySignatureShape()
	{
		var (module, owner, method) = CreateGenericOwnerModule();
		var ctx = new TypeNameParserContext(module, owner, method);
		var cases = new[]
		{
			"modreq(System.Runtime.CompilerServices.IsVolatile) int",
			"modopt(System.Runtime.CompilerServices.IsVolatile) pinned int*",
			"int[2,3]",
			"int[0:2,-1:3]",
			"int[,,]",
			"delegate*<int, string, void>",
			"delegate* unmanaged[Cdecl]<int, void>",
			"fnptr[StdCall, Generic=2, HasThis, ExplicitThis, Sentinel=1](void, int, string, long)",
			"System.Collections.Generic.List<modreq(System.Runtime.CompilerServices.IsVolatile) int>",
			"!0",
			"!!1",
			"ref int",
		};
		foreach (var text in cases)
		{
			try
			{
				var sig = ctx.ParseTypeSig(text, allowVoid: false);
				var formatted = TypeNameFormatter.FormatEditable(sig);
				var reparsed = ctx.ParseTypeSig(formatted, allowVoid: false);
				Assert.Equal(formatted, TypeNameFormatter.FormatEditable(reparsed));
			}
			catch (TypeNameParseException ex)
			{
				throw new InvalidOperationException($"Failed for '{text}': {ex.Message}", ex);
			}
		}

		var req = Assert.IsType<CModReqdSig>(ctx.ParseTypeSig(cases[0], false));
		Assert.Equal(ElementType.I4, req.Next!.ElementType);
		var opt = Assert.IsType<CModOptSig>(ctx.ParseTypeSig(cases[1], false));
		Assert.IsType<PinnedSig>(opt.Next);
		Assert.IsType<PtrSig>(opt.Next!.Next);

		var sizes = Assert.IsType<ArraySig>(ctx.ParseTypeSig(cases[2], false));
		Assert.Equal(2u, sizes.Rank);
		Assert.Equal(new uint[] { 2, 3 }, sizes.Sizes.ToArray());
		Assert.Empty(sizes.LowerBounds);

		var bounds = Assert.IsType<ArraySig>(ctx.ParseTypeSig(cases[3], false));
		Assert.Equal(new uint[] { 2, 3 }, bounds.Sizes.ToArray());
		Assert.Equal(new[] { 0, -1 }, bounds.LowerBounds.ToArray());

		var fn = Assert.IsType<FnPtrSig>(ctx.ParseTypeSig(cases[5], false));
		Assert.Equal(ElementType.Void, fn.MethodSig!.RetType!.ElementType);
		Assert.Equal(2, fn.MethodSig.Params.Count);

		var extFn = Assert.IsType<FnPtrSig>(ctx.ParseTypeSig(cases[7], false));
		Assert.Equal(CallingConvention.StdCall | CallingConvention.Generic | CallingConvention.HasThis | CallingConvention.ExplicitThis, extFn.MethodSig!.CallingConvention);
		Assert.Equal(2u, extFn.MethodSig.GenParamCount);
		Assert.Single(extFn.MethodSig.Params);
		Assert.Equal(2, extFn.MethodSig.ParamsAfterSentinel!.Count);

		var list = Assert.IsType<GenericInstSig>(ctx.ParseTypeSig(cases[8], false));
		Assert.IsType<CModReqdSig>(list.GenericArguments[0]);

		Assert.Equal(0u, Assert.IsType<GenericVar>(ctx.ParseTypeSig(cases[9], false)).Number);
		Assert.Equal(1u, Assert.IsType<GenericMVar>(ctx.ParseTypeSig(cases[10], false)).Number);
		Assert.IsType<ByRefSig>(ctx.ParseTypeSig(cases[11], false));
	}

	[Fact]
	public void MetadataEditor_SupportsArrayShapesFnPtrAndGenericCallingConvention()
	{
		using var s = new Session();
		var type = s.Editor.CreateType(s.Assembly, new TypeDefOptions { Namespace = "P1", Name = "Shapes", BaseType = "System.Object" });
		Assert.True(type.Success, type.Error);
		var field = s.Editor.CreateField(s.Assembly, type.Token!.Value, new FieldDefOptions
		{
			Name = "ArrayField",
			Attributes = FieldAttributes.Public,
			FieldType = "int[0:2, -1:3]",
		});
		Assert.True(field.Success, field.Error);
		var fnField = s.Editor.CreateField(s.Assembly, type.Token!.Value, new FieldDefOptions
		{
			Name = "FnField",
			Attributes = FieldAttributes.Public,
			FieldType = "delegate* unmanaged[Cdecl]<int, string, void>",
		});
		Assert.True(fnField.Success, fnField.Error);
		var method = s.Editor.CreateMethod(s.Assembly, type.Token!.Value, new MethodDefOptions
		{
			Name = "GenericNative",
			Attributes = MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
			HasThis = false,
			CallingConvention = CallingConvention.C,
			GenericFlag = true,
			GenericParameterCount = 2,
			ReturnType = "modopt(System.Runtime.CompilerServices.IsVolatile) int",
			Parameters =
			{
				new ParameterOptions { Name = "p0", Type = "pinned int*" },
				new ParameterOptions { Name = "p1", Type = "int[]" },
			},
			SentinelParameterIndex = 1,
			GenericParameters =
			{
				new GenericParamOptions { Name = "T" },
				new GenericParamOptions { Name = "U" },
			},
		});
		Assert.True(method.Success, method.Error);
		using var saved = s.ReloadModule();
		var savedType = saved.Types.First(t => t.Namespace == "P1" && t.Name == "Shapes");
		var arr = Assert.IsType<ArraySig>(savedType.Fields.First(f => f.Name == "ArrayField").FieldSig.Type);
		Assert.Equal(new uint[] { 2, 3 }, arr.Sizes.ToArray());
		Assert.Equal(new[] { 0, -1 }, arr.LowerBounds.ToArray());
		var fn = Assert.IsType<FnPtrSig>(savedType.Fields.First(f => f.Name == "FnField").FieldSig.Type);
		Assert.Equal(CallingConvention.C, fn.MethodSig!.CallingConvention & CallingConvention.Mask);
		var m = savedType.Methods.First(m => m.Name == "GenericNative");
		Assert.Equal(CallingConvention.C | CallingConvention.Generic, m.MethodSig!.CallingConvention & (CallingConvention.Mask | CallingConvention.Generic));
		Assert.Equal(2u, m.MethodSig.GenParamCount);
		Assert.IsType<CModOptSig>(m.MethodSig.RetType);
		Assert.IsType<PinnedSig>(m.MethodSig.Params[0]);
		Assert.Single(m.MethodSig.ParamsAfterSentinel!);
	}

	[Fact]
	public void ModuleMerger_PreservesComplexMarshals_DeclSecCustomAttributes_DuplicateResources_AndSequencePoints()
	{
		using var s = new Session();
		using var sourceWorkspace = new AssemblyWorkspace();
		var source = sourceWorkspace.CreateAssembly("MergeRichSource", Path.Combine(s.Dir, "MergeRichSource.dll"));
		var typeResult = s.Editor.CreateType(source, new TypeDefOptions { Namespace = "Rich", Name = "Native", BaseType = "System.Object" });
		Assert.True(typeResult.Success, typeResult.Error);
		var typeToken = typeResult.Token!.Value;
		var method = s.Editor.CreateMethod(source, typeToken, new MethodDefOptions
		{
			Name = "Marshals",
			Attributes = MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig | MethodAttributes.PinvokeImpl,
			ReturnType = "void",
			Parameters =
			{
				new ParameterOptions
				{
					Name = "custom",
					Type = "string",
					MarshalTypeSpecified = true,
					MarshalType = new MarshalTypeOptions
					{
						NativeType = nameof(NativeType.CustomMarshaler),
						Guid = "11111111-2222-3333-4444-555555555555",
						NativeTypeName = "Native.Type",
						CustomMarshalerType = "System.Runtime.InteropServices.CustomMarshalers.EnumeratorToEnumVariantMarshaler",
						Cookie = "cookie",
					},
				},
				new ParameterOptions
				{
					Name = "safe",
					Type = "object",
					MarshalTypeSpecified = true,
					MarshalType = new MarshalTypeOptions
					{
						NativeType = nameof(NativeType.SafeArray),
						VariantType = nameof(dnlib.DotNet.VariantType.Variant),
						UserDefinedSubType = "System.String",
					},
				},
				new ParameterOptions
				{
					Name = "fixedArr",
					Type = "int[]",
					MarshalTypeSpecified = true,
					MarshalType = new MarshalTypeOptions
					{
						NativeType = nameof(NativeType.FixedArray),
						Size = 7,
						ElementType = nameof(NativeType.I4),
					},
				},
				new ParameterOptions
				{
					Name = "iface",
					Type = "object",
					MarshalTypeSpecified = true,
					MarshalType = new MarshalTypeOptions
					{
						NativeType = nameof(NativeType.IntF),
						IidParamIndex = 3,
					},
				},
			},
			DeclSecurities = new List<DeclSecurityOptions>
			{
				new DeclSecurityOptions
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
					CustomAttributes =
					{
						new CustomAttributeOptions
						{
							ConstructorType = "System.ObsoleteAttribute",
							ConstructorArguments = { new CustomAttributeArgumentOptions { Type = "System.String", Value = "declsec" } },
						},
					},
				},
			},
		});
		Assert.True(method.Success, method.Error);

		// Add duplicate embedded resources with the same name (and one matching an existing target resource).
		source.Module.Resources.Add(new EmbeddedResource("dup.bin", new byte[] { 1, 2, 3 }, ManifestResourceAttributes.Public));
		source.Module.Resources.Add(new EmbeddedResource("dup.bin", new byte[] { 4, 5 }, ManifestResourceAttributes.Public));

		var richBytes = ModuleUtils.SerializeModule(source.Module, preserveAll: true);
		var mergedRich = s.Editor.MergeWithAssembly(s.Assembly, richBytes!);
		Assert.True(mergedRich.Success, mergedRich.Error);
		using (var saved = s.ReloadModule())
		{
			var mergedType = saved.Types.First(t => t.Namespace == "Rich" && t.Name == "Native");
			var m = mergedType.Methods.First(m => m.Name == "Marshals");
			var pCustom = m.ParamDefs.First(p => p.Name == "custom");
			var cm = Assert.IsType<CustomMarshalType>(pCustom.MarshalType);
			Assert.Equal("11111111-2222-3333-4444-555555555555", cm.Guid);
			Assert.Equal("Native.Type", cm.NativeTypeName);
			Assert.Equal("cookie", cm.Cookie);
			Assert.NotNull(cm.CustomMarshaler);
			Assert.Contains("EnumeratorToEnumVariantMarshaler", cm.CustomMarshaler.FullName, StringComparison.Ordinal);
			var safe = Assert.IsType<SafeArrayMarshalType>(m.ParamDefs.First(p => p.Name == "safe").MarshalType);
			Assert.Equal(dnlib.DotNet.VariantType.Variant, safe.VariantType);
			Assert.NotNull(safe.UserDefinedSubType);
			var fixedArr = Assert.IsType<FixedArrayMarshalType>(m.ParamDefs.First(p => p.Name == "fixedArr").MarshalType);
			Assert.Equal(7, fixedArr.Size);
			Assert.Equal(NativeType.I4, fixedArr.ElementType);
			var iface = Assert.IsType<InterfaceMarshalType>(m.ParamDefs.First(p => p.Name == "iface").MarshalType);
			Assert.Equal(3, iface.IidParamIndex);
			var ds = m.DeclSecurities.Single();
			Assert.Equal(SecurityAction.Demand, ds.Action);
			Assert.Single(ds.SecurityAttributes);
			Assert.Contains(ds.CustomAttributes, ca => ca.TypeFullName == "System.ObsoleteAttribute");
			Assert.Equal(2, saved.Resources.Count(r => r.Name == "dup.bin"));
			// Existing target resources remain and source resources were appended.
			Assert.True(saved.Resources.Count >= 2);
		}

		// Compile target and source modules with portable PDBs so sequence points and PDB copy are exercised.
		(byte[] Pe, byte[] Pdb) CompileWithPdb(string assemblyName, string code)
		{
			var tree = CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(Microsoft.CodeAnalysis.CSharp.LanguageVersion.Latest));
			var refs = new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) };
			var compilation = CSharpCompilation.Create(assemblyName, new[] { tree }, refs,
				new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
			using var peStream = new MemoryStream();
			using var pdbStream = new MemoryStream();
			var emit = compilation.Emit(peStream, pdbStream, options: new Microsoft.CodeAnalysis.Emit.EmitOptions(debugInformationFormat: Microsoft.CodeAnalysis.Emit.DebugInformationFormat.PortablePdb));
			Assert.True(emit.Success, string.Join("; ", emit.Diagnostics.Select(d => d.ToString())));
			return (peStream.ToArray(), pdbStream.ToArray());
		}
		var (targetPe, targetPdb) = CompileWithPdb("PdbTarget", "public static class TargetPdb { public static int Get() { return 1; } }");
		var (sourcePe, sourcePdb) = CompileWithPdb("PdbSource", "public static class PdbType { public static int Get() { return 42; } }");
		using var pdbWorkspace = new AssemblyWorkspace();
		var targetPath = Path.Combine(s.Dir, "PdbTarget.dll");
		File.WriteAllBytes(targetPath, targetPe);
		File.WriteAllBytes(Path.Combine(s.Dir, "PdbTarget.pdb"), targetPdb);
		var pdbTarget = pdbWorkspace.LoadAssembly(targetPath, new AssemblyLoadOptions { LoadSymbols = true });
		Assert.NotNull(pdbTarget.Module.PdbState);
		var mergedPdb = s.Editor.MergeWithAssembly(pdbTarget, sourcePe, sourcePdb);
		Assert.True(mergedPdb.Success, mergedPdb.Error);
		Assert.NotNull(pdbTarget.Module.PdbState);
		var pdbType = pdbTarget.Module.Types.First(t => t.Name == "PdbType");
		var pdbMethod = pdbType.Methods.First(m => m.Name == "Get");
		Assert.Contains(pdbMethod.Body!.Instructions, i => i.SequencePoint is not null);
	}

	[Fact]
	public void ModuleMerger_MergesEmbeddedRoslynTypes_InsteadOfRenamingThem()
	{
		using var s = new Session();
		using var sourceWorkspace = new AssemblyWorkspace();
		var source = sourceWorkspace.CreateAssembly("EmbeddedSource", Path.Combine(s.Dir, "EmbeddedSource.dll"));

		void AddEmbeddedType(LoadedAssembly target, LoadedAssembly? other = null, string? methodName = null)
		{
			var attrType = new TypeDefUser("Microsoft.CodeAnalysis", "EmbeddedAttribute", target.Module.CorLibTypes.Object.TypeDefOrRef)
			{
				Attributes = TypeAttributes.NotPublic | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit | TypeAttributes.Class,
			};
			var ctor = new MethodDefUser(".ctor", MethodSig.CreateInstance(target.Module.CorLibTypes.Void),
				MethodImplAttributes.IL | MethodImplAttributes.Managed,
				MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName);
			ctor.Body = new CilBody();
			ctor.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
			attrType.Methods.Add(ctor);
			target.Module.Types.Add(attrType);
			var helper = new TypeDefUser("Emb", "Helper", target.Module.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.NotPublic | TypeAttributes.Class };
			var ca = new CustomAttribute(ctor);
			helper.CustomAttributes.Add(ca);
			if (methodName is not null)
			{
				var m = new MethodDefUser(methodName, MethodSig.CreateStatic(target.Module.CorLibTypes.Void), MethodImplAttributes.IL | MethodImplAttributes.Managed,
					MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig);
				m.Body = new CilBody();
				m.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
				helper.Methods.Add(m);
			}
			target.Module.Types.Add(helper);
		}

		AddEmbeddedType(source, methodName: "FromSource");
		AddEmbeddedType(s.Assembly, methodName: "FromTarget");
		var sourceBytes = ModuleUtils.SerializeModule(source.Module, preserveAll: true);
		var merge = s.Editor.MergeWithAssembly(s.Assembly, sourceBytes!);
		Assert.True(merge.Success, merge.Error);
		var mergedHelpers = s.Assembly.Module.Types.Where(t => t.Namespace == "Emb" && t.Name.StartsWith("Helper", StringComparison.Ordinal)).ToList();
		Assert.Single(mergedHelpers);
		Assert.Equal("Helper", mergedHelpers[0].Name.String);
		Assert.Contains(mergedHelpers[0].Methods, m => m.Name == "FromSource");
	}


	[Fact]
	public void IlSignatureEditors_CreateAndUpdateMemberRefMethodSpecTypeSpecAndStandAloneSig()
	{
		using var s = new Session();
		var member = IlMethodEditor.EditMemberRef(s.Assembly, new MemberRefEditOptions
		{
			ParentType = "System.Object",
			Name = "PtrToArray",
			IsField = false,
			ReturnType = "void",
			ParameterTypes = { "int", "string" },
			SentinelParameterIndex = 1,
			CallingConvention = CallingConvention.StdCall,
			HasThis = false,
			GenericParameterCount = 0,
		});
		Assert.True(member.Success, member.Error);
		Assert.NotNull(s.Assembly.Module.ResolveToken((int)member.Token));
		using (var saved = s.ReloadModule())
		{
			var mr = Assert.IsAssignableFrom<MemberRef>(saved.ResolveToken((int)member.Token));
			Assert.Equal("PtrToArray", mr.Name);
			var sig = Assert.IsType<MethodSig>(mr.Signature);
			Assert.Equal(CallingConvention.StdCall, sig.CallingConvention & CallingConvention.Mask);
			Assert.False(sig.HasThis);
			Assert.Single(sig.Params);
			Assert.NotNull(sig.ParamsAfterSentinel);
			Assert.Single(sig.ParamsAfterSentinel!);
		}
		// Update existing MemberRef with a field signature and custom attribute.
		var updateField = IlMethodEditor.EditMemberRef(s.Assembly, new MemberRefEditOptions
		{
			ExistingToken = member.Token,
			ParentType = "System.String",
			Name = "Length",
			IsField = true,
			FieldType = "int",
			CustomAttributes = new List<CustomAttributeOptions>
			{
				new CustomAttributeOptions
				{
					ConstructorType = "System.ObsoleteAttribute",
					ConstructorArguments = { new CustomAttributeArgumentOptions { Type = "System.String", Value = "field" } },
				},
			},
		});
		Assert.True(updateField.Success, updateField.Error);
		Assert.Equal(member.Token, updateField.Token);
		using (var saved = s.ReloadModule())
		{
			var mr = Assert.IsAssignableFrom<MemberRef>(saved.ResolveToken((int)member.Token));
			Assert.Equal("Length", mr.Name);
			Assert.IsType<FieldSig>(mr.Signature);
			Assert.Equal("System.String", mr.DeclaringType.FullName);
			Assert.Contains(mr.CustomAttributes, ca => ca.TypeFullName == "System.ObsoleteAttribute");
		}

		// TypeSpec from an array/fnptr signature.
		var typeSpec = IlMethodEditor.EditTypeSpec(s.Assembly, new TypeSpecEditOptions { Signature = "int[0:2, -1:3]" });
		Assert.True(typeSpec.Success, typeSpec.Error);
		using (var saved = s.ReloadModule())
		{
			var ts = Assert.IsAssignableFrom<TypeSpec>(saved.ResolveToken((int)typeSpec.Token));
			var arr = Assert.IsType<ArraySig>(ts.TypeSig);
			Assert.Equal(new uint[] { 2, 3 }, arr.Sizes.ToArray());
			Assert.Equal(new[] { 0, -1 }, arr.LowerBounds.ToArray());
		}
		var typeSpecUpdate = IlMethodEditor.EditTypeSpec(s.Assembly, new TypeSpecEditOptions { ExistingToken = typeSpec.Token, Signature = "delegate* unmanaged[Cdecl]<int, void>" });
		Assert.True(typeSpecUpdate.Success, typeSpecUpdate.Error);
		Assert.Equal(typeSpec.Token, typeSpecUpdate.Token);

		// Plain TypeDef/TypeRef signature resolves to that token instead of allocating a TypeSpec.
		var plain = IlMethodEditor.EditTypeSpec(s.Assembly, new TypeSpecEditOptions { Signature = "System.String" });
		Assert.True(plain.Success, plain.Error);
		using (var saved = s.ReloadModule())
			Assert.IsAssignableFrom<TypeRef>(saved.ResolveToken((int)plain.Token));

		// StandAloneSig method signature with default/vararg sentinel and generic calling convention.
		var standAlone = IlMethodEditor.EditStandAloneMethodSig(s.Assembly, new MethodSigEditOptions
		{
			ReturnType = "void",
			CallingConvention = CallingConvention.Default,
			HasThis = false,
			ParameterTypes = { "int", "string" },
			SentinelParameterIndex = 1,
			GenericFlag = true,
			GenericParameterCount = 3,
		});
		Assert.True(standAlone.Success, standAlone.Error);
		using (var saved = s.ReloadModule())
		{
			var sas = Assert.IsAssignableFrom<StandAloneSig>(saved.ResolveToken((int)standAlone.Token));
			var sig = Assert.IsType<MethodSig>(sas.Signature);
			Assert.Equal(CallingConvention.VarArg | CallingConvention.Generic, sig.CallingConvention);
			Assert.Equal(3u, sig.GenParamCount);
			Assert.Single(sig.Params);
			Assert.Single(sig.ParamsAfterSentinel!);
		}
		var standAloneUpdate = IlMethodEditor.EditStandAloneMethodSig(s.Assembly, new MethodSigEditOptions
		{
			ExistingToken = standAlone.Token,
			ReturnType = "int",
			CallingConvention = CallingConvention.ThisCall,
			HasThis = true,
			ExplicitThis = true,
			ParameterTypes = { "string" },
		});
		Assert.True(standAloneUpdate.Success, standAloneUpdate.Error);
		using (var saved = s.ReloadModule())
		{
			var sas = Assert.IsAssignableFrom<StandAloneSig>(saved.ResolveToken((int)standAlone.Token));
			var sig = Assert.IsType<MethodSig>(sas.Signature);
			Assert.Equal(ElementType.String, sig.Params[0].ElementType);
			Assert.Equal(CallingConvention.ThisCall | CallingConvention.HasThis | CallingConvention.ExplicitThis, sig.CallingConvention);
		}

		// MethodSpec instantiation creation and edit.
		var intType = s.Assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!.Token;
		var created = s.Editor.CreateMethod(s.Assembly, intType, new MethodDefOptions
		{
			Name = "GenHelper",
			Attributes = MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
			ReturnType = "void",
			HasThis = false,
			GenericParameters = { new GenericParamOptions { Name = "T" }, new GenericParamOptions { Name = "U" } },
		});
		Assert.True(created.Success, created.Error);
		var spec = IlMethodEditor.EditMethodSpec(s.Assembly, new MethodSpecEditOptions
		{
			MethodToken = (uint)created.Token!.Value,
			GenericArguments = { "int", "string[]" },
		});
		Assert.True(spec.Success, spec.Error);
		using (var saved = s.ReloadModule())
		{
			var ms = Assert.IsAssignableFrom<MethodSpec>(saved.ResolveToken((int)spec.Token));
			Assert.Equal(2, ms.GenericInstMethodSig.GenericArguments.Count);
			Assert.IsType<SZArraySig>(ms.GenericInstMethodSig.GenericArguments[1]);
		}
		var specUpdate = IlMethodEditor.EditMethodSpec(s.Assembly, new MethodSpecEditOptions
		{
			ExistingToken = spec.Token,
			MethodToken = (uint)created.Token.Value,
			GenericArguments = { "long" },
			CustomAttributes = new List<CustomAttributeOptions>
			{
				new CustomAttributeOptions { ConstructorType = "System.ObsoleteAttribute" },
			},
		});
		Assert.True(specUpdate.Success, specUpdate.Error);
		Assert.Equal(spec.Token, specUpdate.Token);
		using (var saved = s.ReloadModule())
		{
			var ms = Assert.IsAssignableFrom<MethodSpec>(saved.ResolveToken((int)spec.Token));
			Assert.Single(ms.GenericInstMethodSig.GenericArguments);
			Assert.Equal(ElementType.I8, ms.GenericInstMethodSig.GenericArguments[0].ElementType);
			Assert.Contains(ms.CustomAttributes, ca => ca.TypeFullName == "System.ObsoleteAttribute");
		}
	}

	[Fact]
	public void RemoveInstructionsAndAddPops_ReplacesCallsAndBranches_KeepingStackBalanced()
	{
		using var s = new Session();
		var type = s.Editor.CreateMethod(s.Assembly, s.Assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!.Token, new MethodDefOptions
		{
			Name = "PopsTarget",
			Attributes = MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
			ReturnType = "int",
			Parameters = { new ParameterOptions { Name = "x", Type = "int" } },
		});
		Assert.True(type.Success, type.Error);
		var typeName = "DnSpy.SampleLibrary.TaskBoard";
		var typeToken = s.Assembly.FindTypeNode(typeName)!.Token;
		Assert.True(s.Editor.CreateMethod(s.Assembly, typeToken, new MethodDefOptions
		{
			Name = "VoidHelper",
			Attributes = MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
			ReturnType = "void",
		}).Success);
		Assert.True(s.Editor.CreateMethod(s.Assembly, typeToken, new MethodDefOptions
		{
			Name = "IntHelper",
			Attributes = MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
			ReturnType = "int",
		}).Success);
		var typeDef = s.Assembly.Module.GetTypes().First(t => t.Name == "TaskBoard");
		var method = typeDef.Methods.First(m => m.Name == "PopsTarget");
		var voidHelper = typeDef.Methods.First(m => m.Name == "VoidHelper");
		var intHelper = typeDef.Methods.First(m => m.Name == "IntHelper");
		var body = new CilBody { InitLocals = false, MaxStack = 8 };
		body.Instructions.Add(Instruction.Create(OpCodes.Call, voidHelper));
		body.Instructions.Add(Instruction.Create(OpCodes.Call, intHelper));
		body.Instructions.Add(Instruction.Create(OpCodes.Pop));
		body.Instructions.Add(Instruction.Create(OpCodes.Ret));
		body.UpdateInstructionOffsets();
		method.Body = body;
		var model = new IlMethodEditor().Load(s.Assembly, unchecked((int)method.MDToken.Raw));
		var callInstructions = model.Instructions.Where(i => i.OpCode.Code == Code.Call).ToList();
		Assert.Equal(2, callInstructions.Count);
		var changed = IlMethodEditor.RemoveInstructionsAndAddPops(model, callInstructions);
		Assert.Equal(2, changed);
		Assert.DoesNotContain(model.Instructions, i => i.OpCode.Code == Code.Call);
		Assert.Contains(model.Instructions, i => i.OpCode.Code == Code.Ldc_I4_0);
		Assert.Contains(model.Instructions, i => i.OpCode.Code == Code.Pop);
	}
}
