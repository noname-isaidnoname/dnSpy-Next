using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;
using DnSpy.Core;
using Xunit;
using SampleTaskBoard = DnSpy.SampleLibrary.TaskBoard;

namespace DnSpy.Core.Tests;

public sealed class SearchParityTests
{
	private static string SampleAssemblyPath => typeof(SampleTaskBoard).Assembly.Location;
	private static string CoreAssemblyPath => typeof(AssemblySearchService).Assembly.Location;

	private sealed class SyntheticSearchWorkspace : IDisposable
	{
		public AssemblyWorkspace Workspace { get; }
		public LoadedAssembly Assembly { get; }
		public string Path { get; }
		public TypeDef Sample { get; }
		public TypeDef CompilerGenerated { get; }
		public MethodDef Run { get; }
		public FieldDef Greeting { get; }
		public FieldDef Magic { get; }

		public SyntheticSearchWorkspace()
		{
			var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dnspy-search-parity", Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(dir);
			Path = System.IO.Path.Combine(dir, "ParitySearch.dll");

			var module = new ModuleDefUser("ParitySearch") { Mvid = Guid.NewGuid(), Kind = ModuleKind.Dll };
			var corlib = module.CorLibTypes.AssemblyRef;
			var objectBase = new TypeRefUser(module, "System", "Object", corlib);
			var voidSig = module.CorLibTypes.Void;
			var stringSig = module.CorLibTypes.String;
			var intSig = module.CorLibTypes.Int32;

			Sample = new TypeDefUser("Parity", "SearchSample", objectBase)
			{
				Attributes = TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit,
			};
			module.Types.Add(Sample);

			Greeting = new FieldDefUser("Greeting", new FieldSig(stringSig), FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal)
			{
				Constant = new ConstantUser("const-needle"),
			};
			Sample.Fields.Add(Greeting);
			Magic = new FieldDefUser("Magic", new FieldSig(intSig), FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal)
			{
				Constant = new ConstantUser(42),
			};
			Sample.Fields.Add(Magic);
			var escaped = new FieldDefUser("Escaped", new FieldSig(stringSig), FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal)
			{
				Constant = new ConstantUser("C:\\Temp\\Needle"),
			};
			Sample.Fields.Add(escaped);

			Run = new MethodDefUser("Run",
				MethodSig.CreateStatic(voidSig, stringSig),
				MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig)
			{
				Body = new CilBody(),
			};
			Run.Body.Variables.Add(new Local(module.CorLibTypes.String) { Name = "localNeedle" });
			Run.Body.Instructions.Add(Instruction.Create(OpCodes.Nop));
			Run.Body.Instructions.Add(Instruction.Create(OpCodes.Ldstr, "alpha-needle-beta"));
			Run.Body.Instructions.Add(Instruction.Create(OpCodes.Pop));
			Run.Body.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4, 42));
			Run.Body.Instructions.Add(Instruction.Create(OpCodes.Pop));
			Run.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_1));
			Run.Body.Instructions.Add(Instruction.Create(OpCodes.Pop));
			Run.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
			var param = new ParamDefUser("parameterName", 1);
			Run.ParamDefs.Add(param);
			Sample.Methods.Add(Run);

			var attributeCtor = new MemberRefUser(module, ".ctor",
				MethodSig.CreateInstance(module.CorLibTypes.Void, stringSig),
				new TypeRefUser(module, "System", "ObsoleteAttribute", corlib));
			var attribute = new CustomAttribute(attributeCtor);
			attribute.ConstructorArguments.Add(new CAArgument(stringSig, new UTF8String("attribute-needle")));
			Sample.CustomAttributes.Add(attribute);

			CompilerGenerated = new TypeDefUser("Parity", "<Run>d__1", objectBase)
			{
				Attributes = TypeAttributes.NestedPublic | TypeAttributes.Class | TypeAttributes.BeforeFieldInit,
			};
			Sample.NestedTypes.Add(CompilerGenerated);

			module.Resources.Add(new EmbeddedResource("resname-needle.txt", Encoding.UTF8.GetBytes("resource-content-needle")));
			module.Resources.Add(new EmbeddedResource("binary.bin", new byte[] { 0, 1, 2, 3 }));

			module.Write(Path, new ModuleWriterOptions(module));
			Workspace = new AssemblyWorkspace();
			Assembly = Workspace.LoadAssembly(Path);
			Sample = Assembly.Module.Find("Parity.SearchSample", false)!;
			CompilerGenerated = Sample.NestedTypes.First(t => t.Name == "<Run>d__1");
			Run = Sample.FindMethod("Run")!;
			Greeting = Sample.FindField("Greeting")!;
			Magic = Sample.FindField("Magic")!;
		}

		public void Dispose()
		{
			try
			{
				Workspace.Dispose();
				var dir = System.IO.Path.GetDirectoryName(Path);
				if (dir is not null && Directory.Exists(dir))
					Directory.Delete(dir, true);
			}
			catch
			{
				// best effort
			}
		}
	}

	private static AssemblyWorkspace LoadSample(out LoadedAssembly assembly)
	{
		var workspace = new AssemblyWorkspace();
		assembly = workspace.LoadAssembly(SampleAssemblyPath);
		return workspace;
	}

	[Fact]
	public void AdvancedSearch_AllTermsVsAnyTerm()
	{
		using var workspace = LoadSample(out _);
		var service = new AssemblySearchService();

		var all = service.SearchAdvanced(workspace, new AdvancedSearchOptions
		{
			Query = "TaskBoard StreamAsync",
			Target = SearchTargetKind.Members,
		});
		Assert.Null(all.Error);
		Assert.Contains(all.Results, r => r.Title.Contains("StreamAsync", StringComparison.Ordinal));

		var none = service.SearchAdvanced(workspace, new AdvancedSearchOptions
		{
			Query = "TaskBoard NoSuchMemberName",
			Target = SearchTargetKind.Members,
		});
		Assert.Empty(none.Results);

		var any = service.SearchAdvanced(workspace, new AdvancedSearchOptions
		{
			Query = "TaskBoard NoSuchMemberName",
			Target = SearchTargetKind.Types,
			MatchAnyTerm = true,
		});
		Assert.Contains(any.Results, r => r.Title == "DnSpy.SampleLibrary.TaskBoard");
	}

	[Fact]
	public void AdvancedSearch_ImplicitSlashRegex_AndExplicitRegexError()
	{
		using var workspace = LoadSample(out _);
		var service = new AssemblySearchService();

		var implicitRegex = service.SearchAdvanced(workspace, new AdvancedSearchOptions
		{
			Query = @"/^DnSpy\.SampleLibrary\.TaskBoard$/",
			Target = SearchTargetKind.Types,
		});
		Assert.Null(implicitRegex.Error);
		Assert.Single(implicitRegex.Results);
		Assert.Equal("DnSpy.SampleLibrary.TaskBoard", implicitRegex.Results[0].Title);

		var invalidImplicit = service.SearchAdvanced(workspace, new AdvancedSearchOptions
		{
			Query = "/[/",
			Target = SearchTargetKind.Types,
		});
		Assert.Null(invalidImplicit.Error);
		Assert.Empty(invalidImplicit.Results);

		var invalidExplicit = service.SearchAdvanced(workspace, new AdvancedSearchOptions
		{
			Query = "(unclosed",
			Target = SearchTargetKind.Types,
			UseRegex = true,
		});
		Assert.NotNull(invalidExplicit.Error);
		Assert.Empty(invalidExplicit.Results);
	}

	[Fact]
	public void AdvancedSearch_CaseAndWholeWord()
	{
		using var workspace = LoadSample(out _);
		var service = new AssemblySearchService();

		Assert.Empty(service.SearchAdvanced(workspace, new AdvancedSearchOptions
		{
			Query = "streamasync",
			Target = SearchTargetKind.Members,
			MatchCase = true,
		}).Results);
		Assert.NotEmpty(service.SearchAdvanced(workspace, new AdvancedSearchOptions
		{
			Query = "streamasync",
			Target = SearchTargetKind.Members,
		}).Results);

		Assert.Empty(service.SearchAdvanced(workspace, new AdvancedSearchOptions
		{
			Query = "Board",
			Target = SearchTargetKind.Types,
			WholeWord = true,
		}).Results);
		Assert.NotEmpty(service.SearchAdvanced(workspace, new AdvancedSearchOptions
		{
			Query = "TaskBoard",
			Target = SearchTargetKind.Types,
			WholeWord = true,
		}).Results);
	}

	[Fact]
	public void AdvancedSearch_TargetKinds_AreIsolated()
	{
		using var workspace = LoadSample(out _);
		var service = new AssemblySearchService();

		var classes = service.SearchAdvanced(workspace, new AdvancedSearchOptions { Query = "TaskBoard", Target = SearchTargetKind.Class });
		Assert.Contains(classes.Results, r => r.Title == "DnSpy.SampleLibrary.TaskBoard");
		Assert.All(classes.Results, r => Assert.Equal(AdvancedSearchResultKind.Type, r.Kind));

		var interfaces = service.SearchAdvanced(workspace, new AdvancedSearchOptions { Query = "Repository", Target = SearchTargetKind.Interface });
		Assert.Contains(interfaces.Results, r => r.Title == "DnSpy.SampleLibrary.ITaskRepository");

		var enums = service.SearchAdvanced(workspace, new AdvancedSearchOptions { Query = "Priority", Target = SearchTargetKind.Enum });
		Assert.Contains(enums.Results, r => r.Title == "DnSpy.SampleLibrary.Priority");

		var methods = service.SearchAdvanced(workspace, new AdvancedSearchOptions { Query = "StreamAsync", Target = SearchTargetKind.Method });
		Assert.NotEmpty(methods.Results);
		Assert.All(methods.Results, r =>
		{
			Assert.Equal(AdvancedSearchResultKind.Method, r.Kind);
			Assert.Contains("StreamAsync", r.Title);
		});

		var fields = service.SearchAdvanced(workspace, new AdvancedSearchOptions { Query = "Priority", Target = SearchTargetKind.Field });
		Assert.All(fields.Results, r => Assert.Equal(AdvancedSearchResultKind.Field, r.Kind));

		var ns = service.SearchAdvanced(workspace, new AdvancedSearchOptions { Query = "DnSpy.SampleLibrary", Target = SearchTargetKind.Namespace });
		Assert.Contains(ns.Results, r => r.Kind == AdvancedSearchResultKind.Namespace && r.Title == "DnSpy.SampleLibrary");

		var modules = service.SearchAdvanced(workspace, new AdvancedSearchOptions { Query = "DnSpy.SampleLibrary", Target = SearchTargetKind.Module });
		Assert.Contains(modules.Results, r => r.Kind == AdvancedSearchResultKind.Module);

		var refs = service.SearchAdvanced(workspace, new AdvancedSearchOptions { Query = "System.Runtime", Target = SearchTargetKind.AssemblyRef });
		Assert.NotEmpty(refs.Results);
		Assert.All(refs.Results, r => Assert.Equal(AdvancedSearchResultKind.AssemblyReference, r.Kind));
	}

	[Fact]
	public void AdvancedSearch_ScopesToAssemblyListAndType()
	{
		using var workspace = LoadSample(out var sample);
		workspace.LoadAssembly(CoreAssemblyPath);
		var service = new AssemblySearchService();

		var all = service.SearchAdvanced(workspace, new AdvancedSearchOptions { Query = "AssemblySearchService", Target = SearchTargetKind.Types });
		Assert.Contains(all.Results, r => r.Title == "DnSpy.Core.AssemblySearchService");

		var scoped = service.SearchAdvanced(workspace, new AdvancedSearchOptions
		{
			Query = "AssemblySearchService",
			Target = SearchTargetKind.Types,
			Assemblies = new[] { sample },
		});
		Assert.DoesNotContain(scoped.Results, r => r.Title == "DnSpy.Core.AssemblySearchService");

		var taskBoard = sample.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var typeScoped = service.SearchAdvanced(workspace, new AdvancedSearchOptions
		{
			Query = "StreamAsync",
			Target = SearchTargetKind.Members,
			TypeScopeToken = taskBoard.Token,
			TypeScopeAssembly = sample,
		});
		Assert.Contains(typeScoped.Results, r => r.Title.Contains("StreamAsync", StringComparison.Ordinal));

		var outsideScope = service.SearchAdvanced(workspace, new AdvancedSearchOptions
		{
			Query = "WorkItem",
			Target = SearchTargetKind.Types,
			TypeScopeToken = taskBoard.Token,
			TypeScopeAssembly = sample,
		});
		Assert.DoesNotContain(outsideScope.Results, r => r.Title == "DnSpy.SampleLibrary.WorkItem");
	}

	[Fact]
	public void AdvancedSearch_CompilerGeneratedFilter()
	{
		using var scope = new SyntheticSearchWorkspace();
		var service = new AssemblySearchService();

		var withGenerated = service.SearchAdvanced(scope.Workspace, new AdvancedSearchOptions
		{
			Query = "<Run>",
			Target = SearchTargetKind.Types,
			SearchCompilerGeneratedMembers = true,
		});
		Assert.Contains(withGenerated.Results, r => r.Title.Contains("<Run>d__1", StringComparison.Ordinal));

		var withoutGenerated = service.SearchAdvanced(scope.Workspace, new AdvancedSearchOptions
		{
			Query = "<Run>",
			Target = SearchTargetKind.Types,
			SearchCompilerGeneratedMembers = false,
		});
		Assert.DoesNotContain(withoutGenerated.Results, r => r.Title.Contains("<Run>d__1", StringComparison.Ordinal));
	}

	[Fact]
	public void AdvancedSearch_Resources_NameAndDecompiledResourceText()
	{
		using var scope = new SyntheticSearchWorkspace();
		var service = new AssemblySearchService();

		var byName = service.SearchAdvanced(scope.Workspace, new AdvancedSearchOptions
		{
			Query = "resname-needle",
			Target = SearchTargetKind.Resource,
			DecompileResources = false,
		});
		var nameHit = Assert.Single(byName.Results);
		Assert.Equal(AdvancedSearchResultKind.Resource, nameHit.Kind);
		Assert.Equal("resname-needle.txt", nameHit.ResourceName);

		var contentNoDecompile = service.SearchAdvanced(scope.Workspace, new AdvancedSearchOptions
		{
			Query = "resource-content-needle",
			Target = SearchTargetKind.Resource,
			DecompileResources = false,
		});
		Assert.Empty(contentNoDecompile.Results);

		var content = service.SearchAdvanced(scope.Workspace, new AdvancedSearchOptions
		{
			Query = "resource-content-needle",
			Target = SearchTargetKind.Resource,
			DecompileResources = true,
		});
		var contentHit = Assert.Single(content.Results);
		Assert.Equal("resname-needle.txt", contentHit.ResourceName);
		Assert.Contains("resource text", contentHit.Subtitle);
		Assert.Contains("resource-content-needle", contentHit.Subtitle);
	}

	[Fact]
	public void AdvancedSearch_LiteralsParametersLocalsAndStrings()
	{
		using var scope = new SyntheticSearchWorkspace();
		var service = new AssemblySearchService();

		var numeric = service.SearchAdvanced(scope.Workspace, new AdvancedSearchOptions
		{
			Query = "42",
			Target = SearchTargetKind.Literal,
		});
		Assert.Contains(numeric.Results, r => r.Kind == AdvancedSearchResultKind.Literal && r.Token == unchecked((int)scope.Run.MDToken.Raw));
		Assert.Contains(numeric.Results, r => r.Kind == AdvancedSearchResultKind.Literal && r.Token == unchecked((int)scope.Magic.MDToken.Raw));

		var hex = service.SearchAdvanced(scope.Workspace, new AdvancedSearchOptions
		{
			Query = "0x2A",
			Target = SearchTargetKind.Literal,
		});
		Assert.NotEmpty(hex.Results);

		var constant = service.SearchAdvanced(scope.Workspace, new AdvancedSearchOptions
		{
			Query = "const-needle",
			Target = SearchTargetKind.Literal,
		});
		Assert.Contains(constant.Results, r => r.Title.Contains("Greeting", StringComparison.Ordinal));

		var strings = service.SearchAdvanced(scope.Workspace, new AdvancedSearchOptions
		{
			Query = "alpha-needle",
			Target = SearchTargetKind.Strings,
		});
		var stringHit = Assert.Single(strings.Results);
		Assert.Equal(AdvancedSearchResultKind.String, stringHit.Kind);
		Assert.Equal("alpha-needle-beta", stringHit.FindText);
		Assert.Equal(unchecked((int)scope.Run.MDToken.Raw), stringHit.Token);

		var parameters = service.SearchAdvanced(scope.Workspace, new AdvancedSearchOptions
		{
			Query = "parameterName",
			Target = SearchTargetKind.Parameter,
		});
		Assert.Contains(parameters.Results, r => r.Kind == AdvancedSearchResultKind.Parameter);

		using var sampleWorkspace = LoadSample(out _);
		var locals = service.SearchAdvanced(sampleWorkspace, new AdvancedSearchOptions
		{
			Query = "current",
			Target = SearchTargetKind.Local,
		});
		Assert.Contains(locals.Results, r => r.Kind == AdvancedSearchResultKind.Local);
	}

	[Fact]
	public void AdvancedSearch_MaxResultsAndLimit()
	{
		using var workspace = LoadSample(out _);
		var service = new AssemblySearchService();

		var limited = service.SearchAdvanced(workspace, new AdvancedSearchOptions
		{
			Query = "a",
			Target = SearchTargetKind.Any,
			MaxResults = 5,
		});
		Assert.True(limited.Truncated);
		Assert.Equal(5, limited.Results.Count);
		Assert.Equal(6, limited.TotalCount);
		Assert.Equal(5, limited.Limit);

		var defaultLimit = service.SearchAdvanced(workspace, new AdvancedSearchOptions
		{
			Query = "TaskBoard",
			Target = SearchTargetKind.Types,
		});
		Assert.Equal(10000, defaultLimit.Limit);
		Assert.False(defaultLimit.Truncated);
	}

	[Fact]
	public void FrameworkAssemblyDetector_ClassifiesRuntimeAndUserAssemblies()
	{
		var runtimePath = typeof(Enumerable).Assembly.Location;
		Assert.True(FrameworkAssemblyDetector.IsFrameworkAssembly(runtimePath, null));
		Assert.False(FrameworkAssemblyDetector.IsFrameworkAssembly(SampleAssemblyPath, null));

		using var workspace = new AssemblyWorkspace();
		var sample = workspace.LoadAssembly(SampleAssemblyPath);
		Assert.False(FrameworkAssemblyDetector.IsFrameworkAssembly(sample));
	}

	[Fact]
	public void AdvancedSearch_SearchFrameworkAssembliesFilter()
	{
		using var workspace = LoadSample(out _);
		var frameworkPath = typeof(Enumerable).Assembly.Location;
		var framework = workspace.LoadAssembly(frameworkPath);
		Assert.True(FrameworkAssemblyDetector.IsFrameworkAssembly(framework));
		var service = new AssemblySearchService();

		var included = service.SearchAdvanced(workspace, new AdvancedSearchOptions
		{
			Query = "Enumerable",
			Target = SearchTargetKind.Types,
			SearchFrameworkAssemblies = true,
		});
		Assert.Contains(included.Results, r => ReferenceEquals(r.Assembly, framework));

		var excluded = service.SearchAdvanced(workspace, new AdvancedSearchOptions
		{
			Query = "Enumerable",
			Target = SearchTargetKind.Types,
			SearchFrameworkAssemblies = false,
		});
		Assert.DoesNotContain(excluded.Results, r => ReferenceEquals(r.Assembly, framework));
	}
	[Fact]
	public void AdvancedSearch_ResourceContainer_DecompilesBamlAndSearchesResourceElements()
	{
		var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dnspy-search-resources", Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		var path = System.IO.Path.Combine(dir, "ResourceParity.dll");
		try
		{
			var module = new ModuleDefUser("ResourceParity") { Mvid = Guid.NewGuid(), Kind = ModuleKind.Dll };
			var elements = new List<ResourceElementOptions>
			{
				new() { Name = "Greeting", Type = ResourceElementType.String, StringValue = "hello-string-needle" },
				new() { Name = "form.baml", Type = ResourceElementType.ByteArray, Data = CreateBamlHeader() },
				new() { Name = "Serialized.txt", Type = ResourceElementType.SerializedType, TypeName = "System.String", Data = Encoding.UTF8.GetBytes("serialized-needle") },
			};
			var resourcesBytes = ResourceElementCodec.Write(module, elements);
			module.Resources.Add(new EmbeddedResource("ResourceParity.resources", resourcesBytes));
			module.Write(path, new ModuleWriterOptions(module));

			using var workspace = new AssemblyWorkspace();
			var assembly = workspace.LoadAssembly(path);
			var service = new AssemblySearchService();
			string? seenElement = null;
			string? seenContainer = null;
			var decompiler = new Func<LoadedAssembly, string, string?, byte[], CancellationToken, string?>(
				(asm, container, element, data, ct) =>
				{
					seenContainer = container;
					seenElement = element;
					return "<Button Content=\"baml-needle\" />";
				});

			var stringHit = service.SearchAdvanced(workspace, new AdvancedSearchOptions
			{
				Query = "hello-string-needle",
				Target = SearchTargetKind.Resource,
				DecompileResources = true,
			});
			var stringResult = Assert.Single(stringHit.Results);
			Assert.Equal("ResourceParity.resources", stringResult.ResourceName);
			Assert.Equal("Greeting", stringResult.Title);
			Assert.Contains("resource text", stringResult.Subtitle);

			var bamlHit = service.SearchAdvanced(workspace, new AdvancedSearchOptions
			{
				Query = "baml-needle",
				Target = SearchTargetKind.Resource,
				DecompileResources = true,
				ResourceDecompiler = decompiler,
			});
			var bamlResult = Assert.Single(bamlHit.Results);
			Assert.Equal("ResourceParity.resources", bamlResult.ResourceName);
			Assert.Equal("form.baml", bamlResult.Title);
			Assert.Equal("ResourceParity.resources", seenContainer);
			Assert.Equal("form.baml", seenElement);

			var serializedHit = service.SearchAdvanced(workspace, new AdvancedSearchOptions
			{
				Query = "serialized-needle",
				Target = SearchTargetKind.Resource,
				DecompileResources = true,
			});
			Assert.Contains(serializedHit.Results, r => r.Title == "Serialized.txt" && r.ResourceName == "ResourceParity.resources");

			var noDecompile = service.SearchAdvanced(workspace, new AdvancedSearchOptions
			{
				Query = "hello-string-needle",
				Target = SearchTargetKind.Resource,
				DecompileResources = false,
				ResourceDecompiler = decompiler,
			});
			Assert.Empty(noDecompile.Results);

			var byContainer = service.SearchAdvanced(workspace, new AdvancedSearchOptions
			{
				Query = "ResourceParity.resources",
				Target = SearchTargetKind.Resource,
				DecompileResources = false,
			});
			Assert.Contains(byContainer.Results, r => r.Title == "ResourceParity.resources" && r.ResourceName == "ResourceParity.resources");
		}
		finally
		{
			try { Directory.Delete(dir, true); } catch { }
		}
	}

	private static byte[] CreateBamlHeader()
	{
		var bytes = new byte[32];
		bytes[0] = 0x0C;
		var sig = Encoding.Unicode.GetBytes("MSBAML");
		Array.Copy(sig, 0, bytes, 4, sig.Length);
		return bytes;
	}

	[Fact]
	public void ResourceAccessorResolver_ResolvesGeneratedResourcesAccessor()
	{
		var module = new ModuleDefUser("ResourceAccessor") { Kind = ModuleKind.Dll };
		var corlib = module.CorLibTypes.AssemblyRef;
		var objectRef = new TypeRefUser(module, "System", "Object", corlib);
		var resourcesClass = new TypeDefUser("NS.Properties", "Resources", objectRef)
		{
			Attributes = TypeAttributes.NotPublic | TypeAttributes.Class,
		};
		module.Types.Add(resourcesClass);
		var rmType = new TypeRefUser(module, "System.Resources", "ResourceManager", corlib);
		var cultureType = new TypeRefUser(module, "System.Globalization", "CultureInfo", corlib);
		resourcesClass.Fields.Add(new FieldDefUser("resourceCulture", new FieldSig(cultureType.ToTypeSig()), FieldAttributes.Assembly | FieldAttributes.Static));
		resourcesClass.Fields.Add(new FieldDefUser("resourceMan", new FieldSig(rmType.ToTypeSig()), FieldAttributes.Assembly | FieldAttributes.Static));

		var ctor = new MemberRefUser(module, ".ctor",
			MethodSig.CreateInstance(module.CorLibTypes.Void, module.CorLibTypes.String, new TypeRefUser(module, "System.Reflection", "Assembly", corlib).ToTypeSig()),
			rmType);
		var getter = new MethodDefUser("get_ResourceManager",
			MethodSig.CreateStatic(rmType.ToTypeSig()),
			MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig)
		{
			Body = new CilBody(),
		};
		getter.Body.Instructions.Add(Instruction.Create(OpCodes.Ldstr, "NS.Properties.Resources"));
		getter.Body.Instructions.Add(Instruction.Create(OpCodes.Newobj, ctor));
		getter.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
		resourcesClass.Methods.Add(getter);

		var getString = new MemberRefUser(module, "GetString", MethodSig.CreateInstance(module.CorLibTypes.String, module.CorLibTypes.String), rmType);
		var prop = new PropertyDefUser("HelloResource", new PropertySig(true, module.CorLibTypes.String));
		var accessor = new MethodDefUser("get_HelloResource",
			MethodSig.CreateStatic(module.CorLibTypes.String),
			MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig)
		{
			Body = new CilBody(),
		};
		accessor.Body.Instructions.Add(Instruction.Create(OpCodes.Call, getter));
		accessor.Body.Instructions.Add(Instruction.Create(OpCodes.Ldstr, "HelloResource"));
		accessor.Body.Instructions.Add(Instruction.Create(OpCodes.Callvirt, getString));
		accessor.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
		resourcesClass.Methods.Add(accessor);
		prop.GetMethod = accessor;

		var target = ResourceAccessorResolver.TryResolve(prop);
		Assert.NotNull(target);
		Assert.Equal("NS.Properties.Resources.resources", target!.ResourcesFilename);
		Assert.Equal("HelloResource", target.ResourceName);
		Assert.NotNull(ResourceAccessorResolver.TryResolve(accessor));
		Assert.Null(ResourceAccessorResolver.TryResolve(resourcesClass));
	}

}

