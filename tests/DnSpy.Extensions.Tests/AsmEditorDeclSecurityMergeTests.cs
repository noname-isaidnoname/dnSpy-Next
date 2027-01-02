using DnSpy.Core;
using DnSpy.Extension.AsmEditor;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;
using Xunit;

namespace DnSpy.Tests;

public sealed class AsmEditorDeclSecurityMergeTests
{
	private static ModuleDefUser CreateModule()
	{
		var module = new ModuleDefUser("Test") { Mvid = Guid.NewGuid(), Kind = ModuleKind.Dll };
		var assembly = new AssemblyDefUser("TestAssembly");
		assembly.Modules.Add(module);
		module.Types.Add(new TypeDefUser("<Module>"));
		var cor = module.CorLibTypes;
		var type = new TypeDefUser("TestNs", "Target", new TypeRefUser(module, "System", "Object", cor.AssemblyRef))
		{
			Attributes = TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit,
		};
		module.Types.Add(type);
		var method = new MethodDefUser("M", MethodSig.CreateStatic(cor.Int32), MethodImplAttributes.IL,
			MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig);
		type.Methods.Add(method);
		var body = new CilBody();
		body.Instructions.Add(OpCodes.Ldc_I4.ToInstruction(1));
		body.Instructions.Add(OpCodes.Ret.ToInstruction());
		method.Body = body;
		module.UpdateRowId(type);
		module.UpdateRowId(method);
		return module;
	}

	private static DeclSecurity CreateDeclSecurity(ModuleDef module, SecurityAction action, bool skipVerification)
	{
		var attrType = new TypeRefUser(module, "System.Security.Permissions", "SecurityPermissionAttribute", module.CorLibTypes.AssemblyRef);
		var attr = new SecurityAttribute(attrType);
		attr.NamedArguments.Add(new CANamedArgument(
			false,
			module.CorLibTypes.Boolean,
			"SkipVerification",
			new CAArgument(module.CorLibTypes.Boolean, skipVerification)));
		return module.UpdateRowId(new DeclSecurityUser(action, new List<SecurityAttribute> { attr }));
	}

	private static byte[] WriteModule(ModuleDef module)
	{
		using var stream = new MemoryStream();
		var options = new ModuleWriterOptions(module)
		{
			Logger = DummyLogger.ThrowModuleWriterExceptionOnErrorInstance,
		};
		module.Write(stream, options);
		return stream.ToArray();
	}

	private static byte[] CreateTargetBytes()
	{
		using var target = CreateModule();
		var type = target.GetTypes().First(t => t.Namespace == "TestNs" && t.Name == "Target");
		var method = type.Methods.First(m => m.Name == "M");
		type.DeclSecurities.Add(CreateDeclSecurity(target, SecurityAction.RequestMinimum, skipVerification: true));
		type.Attributes |= TypeAttributes.HasSecurity;
		method.DeclSecurities.Add(CreateDeclSecurity(target, SecurityAction.RequestMinimum, skipVerification: true));
		method.Attributes |= MethodAttributes.HasSecurity;
		return WriteModule(target);
	}

	private static byte[] CreateSourceBytes(SecurityAction? typeAction, SecurityAction? methodAction, bool flag)
	{
		using var source = CreateModule();
		var type = source.GetTypes().First(t => t.Namespace == "TestNs" && t.Name == "Target");
		var method = type.Methods.First(m => m.Name == "M");
		if (typeAction is { } ta)
			type.DeclSecurities.Add(CreateDeclSecurity(source, ta, flag));
		if (methodAction is { } ma)
			method.DeclSecurities.Add(CreateDeclSecurity(source, ma, flag));
		return WriteModule(source);
	}

	private static void AssertDeclSecurity(DeclSecurity declSecurity, SecurityAction action, bool skipVerification)
	{
		Assert.Equal(action, declSecurity.Action);
		var attr = Assert.Single(declSecurity.SecurityAttributes);
		Assert.Equal("System.Security.Permissions.SecurityPermissionAttribute", attr.TypeFullName);
		var named = Assert.Single(attr.NamedArguments);
		Assert.Equal("SkipVerification", named.Name);
		Assert.Equal(skipVerification, named.Value);
	}

	private static void RunMerge(string dir, byte[] targetBytes, byte[] sourceBytes, Action<ModuleDefMD> assert)
	{
		var path = Path.Combine(dir, "target.dll");
		File.WriteAllBytes(path, targetBytes);
		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(path, new AssemblyLoadOptions { LoadSymbols = false });
		using var sourceModule = ModuleDefMD.Load(sourceBytes, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
		var engine = new CSharpEditorMergeEngine(assembly.Module, sourceModule);
		engine.MergeTypeEdit("TestNs.Target");
		var savedBytes = CSharpEditorService.SerializeModule(assembly.Module);
		using var saved = ModuleDefMD.Load(savedBytes, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
		assert(saved);
	}

	[Fact]
	public void MergeTypeEdit_ImportsAndReplacesDeclarativeSecurity()
	{
		var dir = Path.Combine(Path.GetTempPath(), "dnspy-declsec-merge", Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		try
		{
			var targetBytes = CreateTargetBytes();
			var sourceBytes = CreateSourceBytes(SecurityAction.Demand, SecurityAction.Assert, flag: false);
			RunMerge(dir, targetBytes, sourceBytes, saved =>
			{
				var type = saved.GetTypes().First(t => t.Namespace == "TestNs" && t.Name == "Target");
				var method = type.Methods.First(m => m.Name == "M");
				AssertDeclSecurity(Assert.Single(type.DeclSecurities), SecurityAction.Demand, skipVerification: false);
				Assert.True(type.HasSecurity);
				AssertDeclSecurity(Assert.Single(method.DeclSecurities), SecurityAction.Assert, skipVerification: false);
				Assert.True(method.HasSecurity);
			});
		}
		finally
		{
			try { Directory.Delete(dir, recursive: true); } catch { }
		}
	}

	[Fact]
	public void MergeTypeEdit_ClearsRemovedDeclarativeSecurity()
	{
		var dir = Path.Combine(Path.GetTempPath(), "dnspy-declsec-merge", Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		try
		{
			var targetBytes = CreateTargetBytes();
			var sourceBytes = CreateSourceBytes(null, null, flag: false);
			RunMerge(dir, targetBytes, sourceBytes, saved =>
			{
				var type = saved.GetTypes().First(t => t.Namespace == "TestNs" && t.Name == "Target");
				var method = type.Methods.First(m => m.Name == "M");
				Assert.Empty(type.DeclSecurities);
				Assert.False(type.HasSecurity);
				Assert.Empty(method.DeclSecurities);
				Assert.False(method.HasSecurity);
			});
		}
		finally
		{
			try { Directory.Delete(dir, recursive: true); } catch { }
		}
	}
}
