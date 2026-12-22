using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;
using DnSpy.Core;
using DnSpy.Extension.BamlDecompiler;
using DnSpy.Extension.BamlDecompiler.Baml;
using Xunit;

namespace DnSpy.Extensions.Tests;

public sealed class BamlContractConnectTests
{
	private static byte[] BuildHeader()
	{
		using var ms = new MemoryStream();
		using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
		bw.Write((uint)12);
		bw.Write(Encoding.Unicode.GetBytes("MSBAML"));
		for (int i = 0; i < 3; i++) { bw.Write((ushort)0); bw.Write((ushort)0x60); }
		bw.Flush();
		return ms.ToArray();
	}

	private static void SizedRecord(MemoryStream ms, byte type, Action<BinaryWriter> payload)
	{
		byte[] data;
		using (var pms = new MemoryStream())
		{
			using (var bw = new BinaryWriter(pms, Encoding.UTF8, leaveOpen: true)) payload(bw);
			data = pms.ToArray();
		}
		static int Enc(int v) { int s = 1; while ((v & ~0x7F) != 0) { v >>= 7; s++; } return s; }
		static void W7(BinaryWriter bw, int v) { uint u = unchecked((uint)v); while (u >= 0x80) { bw.Write((byte)(u | 0x80)); u >>= 7; } bw.Write((byte)u); }
		int size = data.Length + Enc(Enc(data.Length) + data.Length);
		ms.WriteByte(type);
		using var wms = new MemoryStream();
		using (var bw = new BinaryWriter(wms, Encoding.UTF8, leaveOpen: true)) W7(bw, size);
		ms.Write(wms.ToArray());
		ms.Write(data);
	}

	private static void FixedRecord(MemoryStream ms, byte type, Action<BinaryWriter>? payload = null)
	{
		ms.WriteByte(type);
		using var pms = new MemoryStream();
		using (var bw = new BinaryWriter(pms, Encoding.UTF8, leaveOpen: true)) payload?.Invoke(bw);
		ms.Write(pms.ToArray());
	}

	private static byte[] BuildBaml(string ownAssembly, string rootType, string? extraAssembly = null)
	{
		using var ms = new MemoryStream();
		ms.Write(BuildHeader());
		FixedRecord(ms, 0x01, bw => { bw.Write(false); bw.Write((uint)0); bw.Write(false); });
		SizedRecord(ms, 0x1c, bw => { bw.Write((ushort)0); bw.Write(ownAssembly); });
		if (extraAssembly is not null)
			SizedRecord(ms, 0x1c, bw => { bw.Write((ushort)1); bw.Write(extraAssembly); });
		SizedRecord(ms, 0x1b, bw => { bw.Write("http://schemas.microsoft.com/winfx/2006/xaml/presentation"); bw.Write("DnSpy.SampleLibrary"); bw.Write((ushort)0); });
		SizedRecord(ms, 0x1d, bw => { bw.Write((ushort)0); bw.Write((ushort)0); bw.Write(rootType); });
		SizedRecord(ms, 0x1f, bw => { bw.Write((ushort)0); bw.Write((ushort)0); bw.Write((byte)0); bw.Write("Text"); });
		SizedRecord(ms, 0x20, bw => { bw.Write((ushort)0); bw.Write("Hello tooltip"); });
		SizedRecord(ms, 0x14, bw => { bw.Write(""); bw.Write("http://schemas.microsoft.com/winfx/2006/xaml/presentation"); bw.Write((ushort)0); });
		FixedRecord(ms, 0x03, bw => { bw.Write((ushort)0); bw.Write((byte)0); });
		SizedRecord(ms, 0x05, bw => { bw.Write((ushort)0); bw.Write("World"); });
		FixedRecord(ms, 0x04);
		FixedRecord(ms, 0x02);
		return ms.ToArray();
	}

	private static string CreateSyntheticConnectAssembly(string path)
	{
		var samplePath = typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;
		using var module = ModuleDefMD.Load(samplePath, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
		// FakeButton type with Click event and AddHandler method.
		var buttonType = new TypeDefUser("BamlTest", "FakeButton", module.CorLibTypes.Object.TypeDefOrRef)
		{
			Attributes = TypeAttributes.Public | TypeAttributes.Class,
		};
		module.Types.Add(buttonType);
		var eventHandlerType = module.CorLibTypes.GetTypeRef("System", "EventHandler");
		var intPtrType = module.CorLibTypes.GetTypeRef("System", "IntPtr");
		var voidType = module.CorLibTypes.Void;
		var addMethod = new MethodDefUser("add_Click",
			MethodSig.CreateInstance(voidType, eventHandlerType.ToTypeSig()),
			MethodImplAttributes.IL | MethodImplAttributes.Managed,
			MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName);
		addMethod.Body = new CilBody();
		addMethod.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
		buttonType.Methods.Add(addMethod);
		var eventDef = new EventDefUser("Click", eventHandlerType, 0)
		{
			AddMethod = addMethod,
		};
		buttonType.Events.Add(eventDef);
		var clickEventField = new FieldDefUser("ClickEvent", new FieldSig(module.CorLibTypes.Object),
			FieldAttributes.Public | FieldAttributes.Static);
		buttonType.Fields.Add(clickEventField);
		var addHandler = new MethodDefUser("AddHandler",
			MethodSig.CreateInstance(voidType, module.CorLibTypes.Object, eventHandlerType.ToTypeSig()),
			MethodImplAttributes.IL | MethodImplAttributes.Managed,
			MethodAttributes.Public | MethodAttributes.HideBySig);
		addHandler.Body = new CilBody();
		addHandler.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
		buttonType.Methods.Add(addHandler);

		var control = new TypeDefUser("BamlTest", "TestControl", module.CorLibTypes.Object.TypeDefOrRef)
		{
			Attributes = TypeAttributes.Public | TypeAttributes.Class,
		};
		module.Types.Add(control);
		var buttonField = new FieldDefUser("button", new FieldSig(buttonType.ToTypeSig()), FieldAttributes.Private);
		control.Fields.Add(buttonField);
		var handler = new MethodDefUser("OnClick", MethodSig.CreateInstance(voidType),
			MethodImplAttributes.IL | MethodImplAttributes.Managed,
			MethodAttributes.Private);
		handler.Body = new CilBody();
		handler.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
		control.Methods.Add(handler);
		var eventHandlerCtor = new MemberRefUser(module, ".ctor",
			MethodSig.CreateInstance(module.CorLibTypes.Void, module.CorLibTypes.Object, intPtrType.ToTypeSig()),
			eventHandlerType);
		var addClickRef = new MemberRefUser(module, "add_Click",
			MethodSig.CreateInstance(voidType, eventHandlerType.ToTypeSig()), buttonType);
		var addHandlerRef = new MemberRefUser(module, "AddHandler",
			MethodSig.CreateInstance(voidType, module.CorLibTypes.Object, eventHandlerType.ToTypeSig()), buttonType);
		var connect = new MethodDefUser("Connect",
			MethodSig.CreateInstance(voidType, module.CorLibTypes.Int32, module.CorLibTypes.Object),
			MethodImplAttributes.IL | MethodImplAttributes.Managed,
			MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.NewSlot | MethodAttributes.Virtual | MethodAttributes.Final);
		var body = new CilBody { MaxStack = 5 };
		var case1 = OpCodes.Nop.ToInstruction();
		var case2 = OpCodes.Nop.ToInstruction();
		var case3 = OpCodes.Nop.ToInstruction();
		var end = OpCodes.Ret.ToInstruction();
		body.Instructions.Add(OpCodes.Ldarg_1.ToInstruction());
		body.Instructions.Add(OpCodes.Ldc_I4_1.ToInstruction());
		body.Instructions.Add(OpCodes.Sub.ToInstruction());
		body.Instructions.Add(OpCodes.Switch.ToInstruction(new[] { case1, case2, case3 }));
		body.Instructions.Add(OpCodes.Br.ToInstruction(end));
		body.Instructions.Add(case1);
		body.Instructions.Add(OpCodes.Ldarg_0.ToInstruction());
		body.Instructions.Add(OpCodes.Ldarg_2.ToInstruction());
		body.Instructions.Add(OpCodes.Stfld.ToInstruction(buttonField));
		body.Instructions.Add(OpCodes.Br.ToInstruction(end));
		body.Instructions.Add(case2);
		body.Instructions.Add(OpCodes.Ldarg_0.ToInstruction());
		body.Instructions.Add(OpCodes.Ldfld.ToInstruction(buttonField));
		body.Instructions.Add(OpCodes.Ldarg_0.ToInstruction());
		body.Instructions.Add(OpCodes.Ldftn.ToInstruction(handler));
		body.Instructions.Add(OpCodes.Newobj.ToInstruction(eventHandlerCtor));
		body.Instructions.Add(OpCodes.Callvirt.ToInstruction(addClickRef));
		body.Instructions.Add(OpCodes.Br.ToInstruction(end));
		body.Instructions.Add(case3);
		body.Instructions.Add(OpCodes.Ldarg_0.ToInstruction());
		body.Instructions.Add(OpCodes.Ldfld.ToInstruction(buttonField));
		body.Instructions.Add(OpCodes.Ldsfld.ToInstruction(clickEventField));
		body.Instructions.Add(OpCodes.Ldarg_0.ToInstruction());
		body.Instructions.Add(OpCodes.Ldftn.ToInstruction(handler));
		body.Instructions.Add(OpCodes.Newobj.ToInstruction(eventHandlerCtor));
		body.Instructions.Add(OpCodes.Callvirt.ToInstruction(addHandlerRef));
		body.Instructions.Add(end);
		body.UpdateInstructionOffsets();
		connect.Body = body;
		control.Methods.Add(connect);
		module.UpdateRowId(buttonType);
		module.UpdateRowId(control);

		using var stream = File.Create(path);
		var options = new ModuleWriterOptions(module) { Logger = DummyLogger.ThrowModuleWriterExceptionOnErrorInstance };
		options.MetadataOptions.Flags |= MetadataFlags.PreserveAll;
		module.Write(stream, options);
		return path;
	}

	[Fact]
	public void ConnectMethodDecompiler_ResolvesSyntheticIl_NamesEventsAndAttachedSetters()
	{
		var dir = Path.Combine(Path.GetTempPath(), "dnspy-baml-connect-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		try
		{
			var path = CreateSyntheticConnectAssembly(Path.Combine(dir, "ConnectTest.dll"));
			using var module = ModuleDefMD.Load(path, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
			var control = module.Types.First(t => t.FullName == "BamlTest.TestControl");
			var decompiler = new ConnectMethodDecompiler(control);
			var map = decompiler.Resolve();
			var connectMethod = control.Methods.First(m => m.Name == "Connect");
			var codeText = decompiler.DecompileMethodText(connectMethod) ?? "<null>";
			Assert.True(map.ContainsKey(1), "case 1 should resolve the named element. Code:\n" + codeText + "\nmap keys: " + string.Join(",", map.Keys));
			Assert.Equal("button", map[1].Name);
			Assert.True(map.ContainsKey(2), "case 2 should resolve the Click event handler");
			Assert.Equal("Click", map[2].EventName);
			Assert.Equal("OnClick", map[2].HandlerName);
			Assert.True(map.ContainsKey(3), "case 3 should resolve the attached event setter");
			Assert.Equal("Click", map[3].EventName);
			Assert.Equal("OnClick", map[3].HandlerName);
			Assert.True(map[3].IsAttached);
		}
		finally
		{
			try { Directory.Delete(dir, true); } catch { }
		}
	}

	[Fact]
	public void BamlResult_CarriesTypeName_ReferencedAssemblies_AndTooltipReferences()
	{
		var samplePath = typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;
		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(samplePath);
		var baml = BuildBaml("DnSpy.SampleLibrary, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null",
			"DnSpy.SampleLibrary.TaskBoard", "PresentationFramework, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35");
		var extension = new BamlDecompilerExtension();
		var result = extension.DecompileBytes(baml, assembly);
		Assert.True(result.Success, result.Error);
		Assert.Equal("DnSpy.SampleLibrary.TaskBoard", result.TypeName);
		Assert.Equal(result.TypeName, result.DecompileTypeName);
		Assert.NotNull(result.ReferencedAssemblies);
		Assert.Contains("PresentationFramework", result.ReferencedAssemblies!);
		Assert.DoesNotContain("DnSpy.SampleLibrary", result.ReferencedAssemblies!);
		Assert.NotNull(result.Xaml);
		Assert.Contains("World", result.Xaml);

		var disasm = extension.DecompileBytes(baml, assembly, new BamlDecompilationOptions { DisassembleBaml = true });
		Assert.True(disasm.Success, disasm.Error);
		var refs = extension.GetTooltipReferences(assembly, baml, disasm.Xaml, disassemble: true);
		Assert.NotEmpty(refs);
		Assert.Contains(refs, r => r.Kind == "String" && r.Text == "Hello tooltip");
		Assert.Contains(refs, r => r.Kind == "Assembly" && r.Text.Contains("PresentationFramework"));
		Assert.Contains(refs, r => r.Kind == "Type" && r.Text.Contains("TaskBoard"));
		Assert.Contains(refs, r => r.Kind == "Attribute");
		Assert.Contains(refs, r => r.Kind == "BAML record");

		var xamlRefs = extension.GetTooltipReferences(assembly, baml, result.Xaml, disassemble: false);
		Assert.Contains(xamlRefs, r => r.Kind == "Type" || r.Kind == "Namespace" || r.Kind == "String");
	}
}
