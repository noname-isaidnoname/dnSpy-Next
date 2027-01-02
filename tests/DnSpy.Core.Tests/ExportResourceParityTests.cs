using System.Diagnostics;
using System.Text;
using System.Xml.Linq;
using dnlib.IO;
using dnlib.W32Resources;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;
using DnSpy.Core;
using Xunit;

namespace DnSpy.Core.Tests;

public sealed class ExportResourceParityTests
{
	private static string SamplePath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;

	private static string CreateTempDir(string prefix)
	{
		var dir = Path.Combine(Path.GetTempPath(), prefix, Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		return dir;
	}

	private static void TryDelete(string path)
	{
		try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
	}

	private static void AddDesignerType(ModuleDefMD module, string ns, string name, string resourceName)
	{
		var type = new TypeDefUser(ns, name, module.CorLibTypes.Object.TypeDefOrRef)
		{
			Attributes = TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit,
		};
		var cultureType = module.CorLibTypes.GetTypeRef("System.Globalization", "CultureInfo");
		var managerType = module.CorLibTypes.GetTypeRef("System.Resources", "ResourceManager");
		var cultureField = new FieldDefUser("culture", new FieldSig(cultureType.ToTypeSig()), FieldAttributes.Private | FieldAttributes.Static);
		var managerField = new FieldDefUser("resourceMan", new FieldSig(managerType.ToTypeSig()), FieldAttributes.Private | FieldAttributes.Static);
		type.Fields.Add(cultureField);
		type.Fields.Add(managerField);

		var systemType = module.CorLibTypes.GetTypeRef("System", "Type");
		var runtimeTypeHandle = module.CorLibTypes.GetTypeRef("System", "RuntimeTypeHandle");
		var getTypeFromHandle = new MemberRefUser(module, "GetTypeFromHandle",
			MethodSig.CreateStatic(systemType.ToTypeSig(), runtimeTypeHandle.ToTypeSig()), systemType);
		var method = new MethodDefUser("GetManifestResourceName",
			MethodSig.CreateStatic(module.CorLibTypes.String, module.CorLibTypes.String),
			MethodImplAttributes.IL | MethodImplAttributes.Managed,
			MethodAttributes.Private | MethodAttributes.Static);
		var body = new CilBody();
		body.Instructions.Add(OpCodes.Ldstr.ToInstruction(resourceName));
		body.Instructions.Add(OpCodes.Ldtoken.ToInstruction(module.CorLibTypes.String.ToTypeDefOrRef()));
		body.Instructions.Add(OpCodes.Call.ToInstruction(getTypeFromHandle));
		body.Instructions.Add(OpCodes.Pop.ToInstruction());
		body.Instructions.Add(OpCodes.Ldstr.ToInstruction(resourceName));
		body.Instructions.Add(OpCodes.Ret.ToInstruction());
		body.UpdateInstructionOffsets();
		method.Body = body;
		type.Methods.Add(method);
		module.Types.Add(type);
		module.UpdateRowId(type);
	}

	private static string WriteModifiedSample(string dir, Action<ModuleDefMD> modify, string? fileName = null)
	{
		var path = Path.Combine(dir, fileName ?? "DnSpy.SampleLibrary.dll");
		using var module = ModuleDefMD.Load(SamplePath, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
		modify(module);
		using var stream = File.Create(path);
		var options = new ModuleWriterOptions(module) { Logger = DummyLogger.ThrowModuleWriterExceptionOnErrorInstance };
		options.MetadataOptions.Flags |= MetadataFlags.PreserveAll;
		module.Write(stream, options);
		return path;
	}

	[Fact]
	public void Export_Resources_CreatesResX_Designer_AndRawFallbackWarnings()
	{
		var root = CreateTempDir("dnspy-export-resx");
		var srcDir = CreateTempDir("dnspy-export-resx-src");
		try
		{
			var assemblyPath = WriteModifiedSample(srcDir, module =>
			{
				AddDesignerType(module, "SampleNs", "Resources", "SampleNs.Resources.resources");
				var elements = new List<ResourceElementOptions>
				{
					new() { Name = "Greeting", Type = ResourceElementType.String, StringValue = "Hello" },
					new() { Name = "Number", Type = ResourceElementType.Int32, Value = 42 },
					new() { Name = "Data", Type = ResourceElementType.ByteArray, Data = new byte[] { 1, 2, 3, 4 } },
					new() { Name = "Payload", Type = ResourceElementType.Stream, Data = new byte[] { 5, 6, 7 } },
				};
				var bytes = ResourceElementCodec.Write(module, elements);
				module.Resources.Add(new EmbeddedResource("SampleNs.Resources.resources", bytes, ManifestResourceAttributes.Public));
				module.Resources.Add(new EmbeddedResource("bad.resources", new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, ManifestResourceAttributes.Public));
			});
			using var workspace = new AssemblyWorkspace();
			var assembly = workspace.LoadAssembly(assemblyPath);
			var result = new ProjectExporter().Export(assembly, new ProjectExportOptions
			{
				TargetDirectory = root,
				CreateSolution = true,
				SolutionFilename = "Resources.sln",
				UseSdkStyleProjectFormat = true,
				UnpackResources = true,
				CreateResX = true,
				DecompileXaml = false,
			});
			Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
			var resxFile = result.Files.FirstOrDefault(f => f.EndsWith("Resources.resx", StringComparison.OrdinalIgnoreCase));
			Assert.NotNull(resxFile);
			var resxPath = Path.Combine(root, resxFile!);
			var text = File.ReadAllText(resxPath);
			Assert.Contains("resmimetype", text);
			Assert.Contains("text/microsoft-resx", text);
			Assert.Contains("ResXResourceReader", text);
			Assert.Contains("ResXResourceWriter", text);
			Assert.Contains("name=\"Greeting\"", text);
			Assert.Contains("Hello", text);
			Assert.Contains("System.Int32", text);
			Assert.Contains("AQIDBA==", text.Replace(" ", "").Replace("\n", "").Replace("\r", ""));
			var doc = XDocument.Parse(text);
			Assert.Equal("root", doc.Root!.Name.LocalName);
			Assert.Contains(doc.Root.Elements("data"), e => (string?)e.Attribute("name") == "Data" && (string?)e.Attribute("type") is { } t && t.Contains("Byte[]", StringComparison.Ordinal));

			Assert.Contains(result.Files, f => f.EndsWith("Resources.Designer.cs", StringComparison.OrdinalIgnoreCase));
			Assert.Contains(result.Files, f => f.EndsWith("bad.resources", StringComparison.OrdinalIgnoreCase));
			Assert.Contains(result.Warnings, w => w.Contains("bad.resources", StringComparison.Ordinal) && w.Contains("raw bytes", StringComparison.OrdinalIgnoreCase));

			var csproj = XDocument.Load(result.ProjectFile);
			var ns = csproj.Root!.Name.Namespace;
			var resxItem = csproj.Descendants(ns + "EmbeddedResource").First(e => ((string?)e.Attribute("Include") ?? "").EndsWith("Resources.resx", StringComparison.OrdinalIgnoreCase));
			Assert.Equal("PublicResXFileCodeGenerator", (string?)resxItem.Element(ns + "Generator"));
			Assert.Equal("Resources.Designer.cs", (string?)resxItem.Element(ns + "LastGenOutput"));
			var designerItem = csproj.Descendants(ns + "Compile").First(e => ((string?)e.Attribute("Include") ?? "").EndsWith("Resources.Designer.cs", StringComparison.OrdinalIgnoreCase));
			Assert.Equal("Resources.resx", (string?)designerItem.Element(ns + "DependentUpon"));
			Assert.Equal("True", (string?)designerItem.Element(ns + "AutoGen"));
			Assert.Equal("True", (string?)designerItem.Element(ns + "DesignTime"));
		}
		finally
		{
			TryDelete(root);
			TryDelete(srcDir);
		}
	}

	private static async Task<(int ExitCode, string Output)> RunProcessAsync(string fileName, params string[] args)
	{
		var psi = new ProcessStartInfo(fileName)
		{
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
		};
		foreach (var arg in args)
			psi.ArgumentList.Add(arg);
		psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
		psi.Environment["DOTNET_NOLOGO"] = "1";
		using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start " + fileName);
		var stdout = process.StandardOutput.ReadToEndAsync();
		var stderr = process.StandardError.ReadToEndAsync();
		using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
		await process.WaitForExitAsync(cts.Token);
		var output = await stdout + Environment.NewLine + await stderr;
		return (process.ExitCode, output);
	}

	private static MethodDefUser AddMethod(ModuleDefMD module, TypeDefUser type, string name, MethodAttributes access, TypeSig returnType, params TypeSig[] parameters)
	{
		var method = new MethodDefUser(name, MethodSig.CreateInstance(returnType, parameters),
			MethodImplAttributes.IL | MethodImplAttributes.Managed, access | MethodAttributes.HideBySig)
		{
			Body = new CilBody(),
		};
		type.Methods.Add(method);
		module.UpdateRowId(method);
		return method;
	}

	private static void AddFakeWinFormsTypes(ModuleDefMD module)
	{
		var control = new TypeDefUser("System.Windows.Forms", "Control", module.CorLibTypes.Object.TypeDefOrRef)
		{
			Attributes = TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit,
		};
		var controlCtor = new MethodDefUser(".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void),
			MethodImplAttributes.IL | MethodImplAttributes.Managed,
			MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName)
		{
			Body = new CilBody(),
		};
		controlCtor.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
		control.Methods.Add(controlCtor);
		module.Types.Add(control);
		module.UpdateRowId(control);
		module.UpdateRowId(controlCtor);

		var form = new TypeDefUser("SampleNs", "Form1", control)
		{
			Attributes = TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit,
		};
		var label1 = new FieldDefUser("label1", new FieldSig(new ClassSig(control)), FieldAttributes.Private);
		var label2 = new FieldDefUser("label2", new FieldSig(new ClassSig(control)), FieldAttributes.Private);
		var components = new FieldDefUser("components", new FieldSig(module.CorLibTypes.Object), FieldAttributes.Private);
		var count = new FieldDefUser("count", new FieldSig(module.CorLibTypes.Int32), FieldAttributes.Private);
		form.Fields.Add(label1);
		form.Fields.Add(label2);
		form.Fields.Add(components);
		form.Fields.Add(count);
		module.UpdateRowId(label1);
		module.UpdateRowId(label2);
		module.UpdateRowId(components);
		module.UpdateRowId(count);

		var initialize = AddMethod(module, form, "InitializeComponent",
			MethodAttributes.Private, module.CorLibTypes.Void);
		initialize.Body.Instructions.Add(OpCodes.Ldarg_0.ToInstruction());
		initialize.Body.Instructions.Add(OpCodes.Newobj.ToInstruction(controlCtor));
		initialize.Body.Instructions.Add(OpCodes.Stfld.ToInstruction(label1));
		initialize.Body.Instructions.Add(OpCodes.Ldarg_0.ToInstruction());
		initialize.Body.Instructions.Add(OpCodes.Newobj.ToInstruction(controlCtor));
		initialize.Body.Instructions.Add(OpCodes.Stfld.ToInstruction(label2));
		initialize.Body.Instructions.Add(OpCodes.Ret.ToInstruction());

		var dispose = AddMethod(module, form, "Dispose",
			MethodAttributes.Family, module.CorLibTypes.Void, module.CorLibTypes.Boolean);
		dispose.Body.Instructions.Add(OpCodes.Ldarg_0.ToInstruction());
		dispose.Body.Instructions.Add(OpCodes.Ldnull.ToInstruction());
		dispose.Body.Instructions.Add(OpCodes.Stfld.ToInstruction(components));
		dispose.Body.Instructions.Add(OpCodes.Ret.ToInstruction());

		var business = AddMethod(module, form, "Business",
			MethodAttributes.Public, module.CorLibTypes.Int32);
		business.Body.Instructions.Add(OpCodes.Ldarg_0.ToInstruction());
		business.Body.Instructions.Add(OpCodes.Ldarg_0.ToInstruction());
		business.Body.Instructions.Add(OpCodes.Ldfld.ToInstruction(count));
		business.Body.Instructions.Add(OpCodes.Ldc_I4_1.ToInstruction());
		business.Body.Instructions.Add(OpCodes.Add.ToInstruction());
		business.Body.Instructions.Add(OpCodes.Stfld.ToInstruction(count));
		business.Body.Instructions.Add(OpCodes.Ldarg_0.ToInstruction());
		business.Body.Instructions.Add(OpCodes.Ldfld.ToInstruction(count));
		business.Body.Instructions.Add(OpCodes.Ret.ToInstruction());

		module.Types.Add(form);
		module.UpdateRowId(form);
	}

	[Fact]
	public async Task Export_WinForms_SplitsMainAndDesigner_AndBuilds()
	{
		var root = CreateTempDir("dnspy-export-winforms");
		var srcDir = CreateTempDir("dnspy-export-winforms-src");
		try
		{
			var path = WriteModifiedSample(srcDir, AddFakeWinFormsTypes);
			using var workspace = new AssemblyWorkspace();
			var assembly = workspace.LoadAssembly(path);
			var result = new ProjectExporter().Export(assembly, new ProjectExportOptions
			{
				TargetDirectory = root,
				CreateSolution = true,
				SolutionFilename = "WinForms.sln",
				UseSdkStyleProjectFormat = true,
				UnpackResources = false,
				CreateResX = false,
				DecompileXaml = false,
			});
			Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
			var mainRel = result.Files.FirstOrDefault(f => f.EndsWith("Form1.cs", StringComparison.OrdinalIgnoreCase) && !f.EndsWith("Designer.cs", StringComparison.OrdinalIgnoreCase));
			var designerRel = result.Files.FirstOrDefault(f => f.EndsWith("Form1.Designer.cs", StringComparison.OrdinalIgnoreCase));
			Assert.NotNull(mainRel);
			Assert.NotNull(designerRel);
			var mainText = File.ReadAllText(Path.Combine(root, mainRel!));
			var designerText = File.ReadAllText(Path.Combine(root, designerRel!));
			Assert.Contains("partial class Form1", mainText);
			Assert.Contains("Business", mainText);
			Assert.DoesNotContain("InitializeComponent", mainText);
			Assert.DoesNotContain("Dispose", mainText);
			Assert.DoesNotContain("label1", mainText);
			Assert.DoesNotContain("components", mainText);
			Assert.Contains("partial class Form1", designerText);
			Assert.Contains("InitializeComponent", designerText);
			Assert.Contains("Dispose", designerText);
			Assert.Contains("label1", designerText);
			Assert.Contains("components", designerText);

			var csproj = XDocument.Load(result.ProjectFile);
			var designerItem = csproj.Descendants().First(e => e.Name.LocalName == "Compile" && ((string?)e.Attribute("Include") ?? "").EndsWith("Form1.Designer.cs", StringComparison.OrdinalIgnoreCase));
			Assert.Equal("Form1.cs", designerItem.Elements().First(e => e.Name.LocalName == "DependentUpon").Value);
			var mainItem = csproj.Descendants().First(e => e.Name.LocalName == "Compile" && ((string?)e.Attribute("Include") ?? "").EndsWith("Form1.cs", StringComparison.OrdinalIgnoreCase) && !((string?)e.Attribute("Include") ?? "").EndsWith("Designer.cs", StringComparison.OrdinalIgnoreCase));
			Assert.Equal("Form", mainItem.Elements().First(e => e.Name.LocalName == "SubType").Value);

			var build = await RunProcessAsync("dotnet", "build", result.SolutionFile!, "--nologo", "-v:q");
			Assert.True(build.ExitCode == 0, build.Output);
		}
		finally
		{
			TryDelete(root);
			TryDelete(srcDir);
		}
	}

	[Fact]
	public async Task Export_WinForms_VisualBasic_SplitsMainAndDesigner_AndBuilds()
	{
		var root = CreateTempDir("dnspy-export-winforms-vb");
		var srcDir = CreateTempDir("dnspy-export-winforms-vb-src");
		try
		{
			var path = WriteModifiedSample(srcDir, AddFakeWinFormsTypes);
			using var workspace = new AssemblyWorkspace();
			var assembly = workspace.LoadAssembly(path);
			var result = new ProjectExporter().Export(assembly, new ProjectExportOptions
			{
				TargetDirectory = root,
				CreateSolution = true,
				SolutionFilename = "WinFormsVb.sln",
				UseSdkStyleProjectFormat = true,
				Language = ProjectExportLanguage.VisualBasic,
				UnpackResources = false,
				CreateResX = false,
				DecompileXaml = false,
			});
			Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
			var mainRel = result.Files.FirstOrDefault(f => f.EndsWith("Form1.vb", StringComparison.OrdinalIgnoreCase) && !f.EndsWith("Designer.vb", StringComparison.OrdinalIgnoreCase));
			var designerRel = result.Files.FirstOrDefault(f => f.EndsWith("Form1.Designer.vb", StringComparison.OrdinalIgnoreCase));
			Assert.NotNull(mainRel);
			Assert.NotNull(designerRel);
			var mainText = File.ReadAllText(Path.Combine(root, mainRel!));
			var designerText = File.ReadAllText(Path.Combine(root, designerRel!));
			Assert.Contains("Partial Class Form1", mainText);
			Assert.Contains("Business", mainText);
			Assert.DoesNotContain("InitializeComponent", mainText);
			Assert.DoesNotContain("Dispose", mainText);
			Assert.DoesNotContain("label1", mainText);
			Assert.DoesNotContain("components", mainText);
			Assert.Contains("Partial Class Form1", designerText);
			Assert.Contains("InitializeComponent", designerText);
			Assert.Contains("Dispose", designerText);
			Assert.Contains("label1", designerText);
			Assert.Contains("components", designerText);

			var build = await RunProcessAsync("dotnet", "build", result.SolutionFile!, "--nologo", "-v:q");
			Assert.True(build.ExitCode == 0, build.Output);
		}
		finally
		{
			TryDelete(root);
			TryDelete(srcDir);
		}
	}

	[Fact]
	public void Export_Settings_SplitsMainAndDesigner_AndWritesSettingsMetadata()
	{
		var root = CreateTempDir("dnspy-export-settings");
		var srcDir = CreateTempDir("dnspy-export-settings-src");
		try
		{
			var path = WriteModifiedSample(srcDir, module =>
			{
				var baseType = new TypeDefUser("System.Configuration", "ApplicationSettingsBase", module.CorLibTypes.Object.TypeDefOrRef)
				{
					Attributes = TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit,
				};
				module.Types.Add(baseType);
				module.UpdateRowId(baseType);
				var attrType = new TypeDefUser("System.Configuration", "DefaultSettingValueAttribute", module.CorLibTypes.Object.TypeDefOrRef)
				{
					Attributes = TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit,
				};
				var attrCtor = new MethodDefUser(".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void, module.CorLibTypes.String),
					MethodImplAttributes.IL | MethodImplAttributes.Managed,
					MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName)
				{
					Body = new CilBody(),
				};
				attrCtor.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
				attrType.Methods.Add(attrCtor);
				module.Types.Add(attrType);
				module.UpdateRowId(attrType);
				module.UpdateRowId(attrCtor);

				var settings = new TypeDefUser("SampleNs", "Settings", baseType)
				{
					Attributes = TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit,
				};
				var defaultInstance = new FieldDefUser("defaultInstance", new FieldSig(new ClassSig(settings)), FieldAttributes.Private | FieldAttributes.Static);
				settings.Fields.Add(defaultInstance);
				module.UpdateRowId(defaultInstance);
				module.UpdateRowId(settings);
				var defaultGetter = AddMethod(module, settings, "get_Default", MethodAttributes.Public | MethodAttributes.Static, new ClassSig(settings));
				defaultGetter.Body.Instructions.Add(OpCodes.Ldsfld.ToInstruction(defaultInstance));
				defaultGetter.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
				var defaultProp = new PropertyDefUser("Default", new PropertySig(true, new ClassSig(settings)), (PropertyAttributes)0);
				defaultProp.GetMethods.Add(defaultGetter);
				defaultGetter.IsGetter = true;
				settings.Properties.Add(defaultProp);
				module.UpdateRowId(defaultProp);

				var greetingGetter = AddMethod(module, settings, "get_Greeting", MethodAttributes.Public, module.CorLibTypes.String);
				greetingGetter.Body.Instructions.Add(OpCodes.Ldstr.ToInstruction("Hello"));
				greetingGetter.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
				var greetingSetter = AddMethod(module, settings, "set_Greeting", MethodAttributes.Public, module.CorLibTypes.Void, module.CorLibTypes.String);
				greetingSetter.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
				var greetingProp = new PropertyDefUser("Greeting", new PropertySig(false, module.CorLibTypes.String), (PropertyAttributes)0);
				greetingProp.GetMethods.Add(greetingGetter);
				greetingGetter.IsGetter = true;
				greetingProp.SetMethods.Add(greetingSetter);
				greetingSetter.IsSetter = true;
				greetingProp.CustomAttributes.Add(new CustomAttribute(attrCtor)
				{
					ConstructorArguments = { new CAArgument(module.CorLibTypes.String, new UTF8String("Hello")) },
				});
				settings.Properties.Add(greetingProp);
				module.UpdateRowId(greetingProp);

				var extra = AddMethod(module, settings, "Extra", MethodAttributes.Public, module.CorLibTypes.Void);
				extra.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
				module.Types.Add(settings);
				module.UpdateRowId(settings);
			});
			using var workspace = new AssemblyWorkspace();
			var assembly = workspace.LoadAssembly(path);
			var result = new ProjectExporter().Export(assembly, new ProjectExportOptions
			{
				TargetDirectory = root,
				CreateSolution = false,
				SolutionFilename = null,
				UseSdkStyleProjectFormat = true,
				UnpackResources = false,
				CreateResX = false,
				DecompileXaml = false,
			});
			Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
			var mainRel = result.Files.FirstOrDefault(f => f.EndsWith("Settings.cs", StringComparison.OrdinalIgnoreCase) && !f.EndsWith("Designer.cs", StringComparison.OrdinalIgnoreCase));
			var designerRel = result.Files.FirstOrDefault(f => f.EndsWith("Settings.Designer.cs", StringComparison.OrdinalIgnoreCase));
			Assert.NotNull(mainRel);
			Assert.NotNull(designerRel);
			Assert.Contains(result.Files, f => f.EndsWith("Settings.settings", StringComparison.OrdinalIgnoreCase));
			var mainText = File.ReadAllText(Path.Combine(root, mainRel!));
			var designerText = File.ReadAllText(Path.Combine(root, designerRel!));
			Assert.Contains("partial class Settings", mainText);
			Assert.Contains("Extra", mainText);
			Assert.DoesNotContain("Greeting", mainText);
			Assert.DoesNotContain("defaultInstance", mainText);
			Assert.Contains("partial class Settings", designerText);
			Assert.Contains("Greeting", designerText);
			Assert.Contains("Default", designerText);
			Assert.Contains("defaultInstance", designerText);
			Assert.Contains("DefaultSettingValue", designerText);

			var csproj = XDocument.Load(result.ProjectFile);
			var designerItem = csproj.Descendants().First(e => e.Name.LocalName == "Compile" && ((string?)e.Attribute("Include") ?? "").EndsWith("Settings.Designer.cs", StringComparison.OrdinalIgnoreCase));
			Assert.Equal("Settings.settings", designerItem.Elements().First(e => e.Name.LocalName == "DependentUpon").Value);
			Assert.Equal("True", designerItem.Elements().First(e => e.Name.LocalName == "AutoGen").Value);
			Assert.Equal("True", designerItem.Elements().First(e => e.Name.LocalName == "DesignTimeSharedInput").Value);
			var settingsItem = csproj.Descendants().First(e => e.Name.LocalName == "None" && ((string?)e.Attribute("Include") ?? "").EndsWith("Settings.settings", StringComparison.OrdinalIgnoreCase));
			Assert.Equal("PublicSettingsSingleFileGenerator", settingsItem.Elements().First(e => e.Name.LocalName == "Generator").Value);
			Assert.Equal("Settings.Designer.cs", settingsItem.Elements().First(e => e.Name.LocalName == "LastGenOutput").Value);
		}
		finally
		{
			TryDelete(root);
			TryDelete(srcDir);
		}
	}

	[Fact]
	public void Export_RawVersionResource_WritesWin32ResHeaderAndBytes()
	{
		var root = CreateTempDir("dnspy-export-version-res");
		var srcDir = CreateTempDir("dnspy-export-version-res-src");
		try
		{
			var versionData = new byte[] { 0x34, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x56, 0x00, 0x53, 0x00, 0x12, 0x34 };
			var path = WriteModifiedSample(srcDir, module =>
			{
				var resources = new Win32ResourcesUser();
				var typeDir = new ResourceDirectoryUser(new ResourceName(16));
				var nameDir = new ResourceDirectoryUser(new ResourceName(1));
				var data = new ResourceData(new ResourceName(0), ByteArrayDataReaderFactory.Create(versionData, "version"), 0, (uint)versionData.Length);
				nameDir.Data.Add(data);
				typeDir.Directories.Add(nameDir);
				resources.Root.Directories.Add(typeDir);
				module.Win32Resources = resources;
			});
			using var workspace = new AssemblyWorkspace();
			var assembly = workspace.LoadAssembly(path);
			var result = new ProjectExporter().Export(assembly, new ProjectExportOptions
			{
				TargetDirectory = root,
				CreateSolution = false,
				SolutionFilename = null,
				UseSdkStyleProjectFormat = true,
				UnpackResources = false,
				CreateResX = false,
				DecompileXaml = false,
			});
			Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
			var resRel = result.Files.FirstOrDefault(f => f.EndsWith("version.res", StringComparison.OrdinalIgnoreCase));
			Assert.NotNull(resRel);
			var bytes = File.ReadAllBytes(Path.Combine(root, resRel!));
			Assert.Equal(32 + ((versionData.Length + 3) & ~3), bytes.Length);
			Assert.Equal((uint)versionData.Length, BitConverter.ToUInt32(bytes, 0));
			Assert.Equal(32u, BitConverter.ToUInt32(bytes, 4));
			Assert.Equal((ushort)0xFFFF, BitConverter.ToUInt16(bytes, 8));
			Assert.Equal((ushort)16, BitConverter.ToUInt16(bytes, 10));
			Assert.Equal((ushort)0xFFFF, BitConverter.ToUInt16(bytes, 12));
			Assert.Equal((ushort)1, BitConverter.ToUInt16(bytes, 14));
			Assert.Equal((ushort)0, BitConverter.ToUInt16(bytes, 22)); // language 0
			Assert.Equal(versionData, bytes.AsSpan(32, versionData.Length).ToArray());
			var csproj = XDocument.Load(result.ProjectFile);
			Assert.Contains(csproj.Descendants(), e => e.Name.LocalName == "None" && ((string?)e.Attribute("Include") ?? "").EndsWith("version.res", StringComparison.OrdinalIgnoreCase));
			Assert.DoesNotContain(result.Files, f => f.EndsWith("version.txt", StringComparison.OrdinalIgnoreCase));
		}
		finally
		{
			TryDelete(root);
			TryDelete(srcDir);
		}
	}

	[Fact]
	public void Export_VB_DontReferenceStdLib_And_AppConfig()
	{
		var root = CreateTempDir("dnspy-export-vb");
		var srcDir = CreateTempDir("dnspy-export-vb-src");
		try
		{
			var path = WriteModifiedSample(srcDir, module =>
			{
				var p = Path.Combine(srcDir, "DnSpy.SampleLibrary.dll.config");
				File.WriteAllText(p, "<configuration><appSettings><add key=\"x\" value=\"y\"/></appSettings></configuration>");
			});
			File.WriteAllText(path + ".config", "<configuration><appSettings><add key=\"x\" value=\"y\"/></appSettings></configuration>");
			using var workspace = new AssemblyWorkspace();
			var assembly = workspace.LoadAssembly(path);
			var result = new ProjectExporter().Export(assembly, new ProjectExportOptions
			{
				TargetDirectory = root,
				CreateSolution = true,
				SolutionFilename = "Vb.sln",
				UseSdkStyleProjectFormat = false,
				ProjectVersion = ProjectVersion.VS2010,
				Language = ProjectExportLanguage.VisualBasic,
				DontReferenceStdLib = true,
				UnpackResources = false,
				CreateResX = false,
				DecompileXaml = false,
			});
			Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
			Assert.EndsWith(".vbproj", result.ProjectFile, StringComparison.OrdinalIgnoreCase);
			Assert.True(File.Exists(result.ProjectFile));
			Assert.Contains(result.Files, f => f.EndsWith(".vb", StringComparison.OrdinalIgnoreCase));
			Assert.DoesNotContain(result.Files, f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase));
			var proj = File.ReadAllText(result.ProjectFile);
			Assert.Contains("<OptionStrict>On</OptionStrict>", proj);
			Assert.Contains("<NoStdLib>true</NoStdLib>", proj, StringComparison.OrdinalIgnoreCase);
			Assert.Contains(result.Files, f => f.EndsWith("app.config", StringComparison.OrdinalIgnoreCase));
			var solution = File.ReadAllText(result.SolutionFile!);
			Assert.Contains("F184B08F-C81C-45F6-A57F-5ABD9991F28F", solution.ToUpperInvariant());
			var vb = File.ReadAllText(Path.Combine(root, result.Files.First(f => f.EndsWith("TaskBoard.vb", StringComparison.OrdinalIgnoreCase))));
			Assert.Contains("Class TaskBoard", vb);
		}
		finally
		{
			TryDelete(root);
			TryDelete(srcDir);
		}
	}

	[Fact]
	public void Export_BamlTypeMapping_DependentUpon_And_ExtraReferences_NotWarnings()
	{
		var root = CreateTempDir("dnspy-export-baml");
		var srcDir = CreateTempDir("dnspy-export-baml-src");
		try
		{
			var path = WriteModifiedSample(srcDir, module =>
			{
				AddDesignerType(module, "TestNs", "TestControl", "TestNs.TestControl.baml");
				var control = module.Types.First(t => t.FullName == "TestNs.TestControl");
				var boolField = new FieldDefUser("_contentLoaded", new FieldSig(module.CorLibTypes.Boolean), FieldAttributes.Private);
				control.Fields.Add(boolField);
				module.UpdateRowId(boolField);
				var titleField = new FieldDefUser("Title", new FieldSig(module.CorLibTypes.String), FieldAttributes.Public);
				control.Fields.Add(titleField);
				module.UpdateRowId(titleField);
				var init = new MethodDefUser("InitializeComponent",
					MethodSig.CreateInstance(module.CorLibTypes.Void),
					MethodImplAttributes.IL | MethodImplAttributes.Managed,
					MethodAttributes.Private | MethodAttributes.HideBySig)
				{
					Body = new CilBody(),
				};
				init.Body.Instructions.Add(OpCodes.Ldarg_0.ToInstruction());
				init.Body.Instructions.Add(OpCodes.Ldc_I4_0.ToInstruction());
				init.Body.Instructions.Add(OpCodes.Stfld.ToInstruction(boolField));
				init.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
				control.Methods.Add(init);
				module.UpdateRowId(init);
				var connect = new MethodDefUser("Connect",
					MethodSig.CreateInstance(module.CorLibTypes.Void, module.CorLibTypes.Int32, module.CorLibTypes.Object),
					MethodImplAttributes.IL | MethodImplAttributes.Managed,
					MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.NewSlot)
				{
					Body = new CilBody(),
				};
				connect.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
				control.Methods.Add(connect);
				module.UpdateRowId(connect);
				var connectorRef = new TypeRefUser(module, "System.Windows.Markup", "IComponentConnector", module.CorLibTypes.AssemblyRef);
				control.Interfaces.Add(module.UpdateRowId(new InterfaceImplUser(connectorRef)));
				// Custom attributes on the interface impl still need a valid C# partial declaration.
				var ctor = new MethodDefUser(".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void),
					MethodImplAttributes.IL | MethodImplAttributes.Managed,
					MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName)
				{
					Body = new CilBody(),
				};
				ctor.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
				control.Methods.Add(ctor);
				module.UpdateRowId(ctor);
				var bamlBytes = Encoding.UTF8.GetBytes("fake-baml");
				using var ms = new MemoryStream();
				using (var writer = new System.Resources.ResourceWriter(ms))
				{
					writer.AddResource("views/testcontrol.baml", new MemoryStream(bamlBytes));
					writer.Generate();
				}
				var bundleName = module.Assembly!.Name + ".g.resources";
				module.Resources.Add(new EmbeddedResource(bundleName, ms.ToArray(), ManifestResourceAttributes.Public));
			});
			using var workspace = new AssemblyWorkspace();
			var assembly = workspace.LoadAssembly(path);
			var warningsSeen = new List<string>();
			var result = new ProjectExporter().Export(assembly, new ProjectExportOptions
			{
				TargetDirectory = root,
				CreateSolution = true,
				SolutionFilename = "Baml.sln",
				UseSdkStyleProjectFormat = true,
				UnpackResources = true,
				CreateResX = true,
				DecompileXaml = true,
				BamlDecompiler = (asm, resourceName, entryName, data, ct) =>
				{
					warningsSeen.Add("warning-that-must-not-become-reference");
					return ProjectExportBamlResult.Ok("<UserControl xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" />", new[] { "PresentationCore" }, "TestNs.TestControl");
				},
			});
			Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
			var xamlRel = result.Files.FirstOrDefault(f => f.EndsWith("TestControl.xaml", StringComparison.OrdinalIgnoreCase));
			Assert.NotNull(xamlRel);
			var xamlItem = XDocument.Load(result.ProjectFile).Descendants().First(e => e.Name.LocalName is "Page" or "ApplicationDefinition" && ((string?)e.Attribute("Include") ?? "").EndsWith("TestControl.xaml", StringComparison.OrdinalIgnoreCase));
			Assert.Equal("Designer", xamlItem.Elements().First(e => e.Name.LocalName == "SubType").Value);
			Assert.Equal("MSBuild:Compile", xamlItem.Elements().First(e => e.Name.LocalName == "Generator").Value);
			var projText = File.ReadAllText(result.ProjectFile);
			Assert.DoesNotContain("warning-that-must-not-become-reference", projText);
			Assert.Contains("PresentationCore", projText);
			var xamlSource = result.Files.FirstOrDefault(f => f.EndsWith("TestControl.xaml.cs", StringComparison.OrdinalIgnoreCase));
			Assert.NotNull(xamlSource);
			var xamlSourceText = File.ReadAllText(Path.Combine(root, xamlSource!));
			Assert.Contains("partial class TestControl", xamlSourceText);
			Assert.Contains("Title", xamlSourceText);
			Assert.DoesNotContain("InitializeComponent", xamlSourceText);
			Assert.DoesNotContain("_contentLoaded", xamlSourceText);
			Assert.DoesNotContain("Connect(", xamlSourceText);
			Assert.DoesNotContain("IComponentConnector", xamlSourceText);
			Assert.DoesNotContain(result.Files, f => f.EndsWith("TestControl.cs", StringComparison.OrdinalIgnoreCase) &&
				!f.EndsWith("TestControl.xaml.cs", StringComparison.OrdinalIgnoreCase) &&
				!f.EndsWith("Designer.cs", StringComparison.OrdinalIgnoreCase));
			var compile = XDocument.Load(result.ProjectFile).Descendants().First(e => e.Name.LocalName == "Compile" && ((string?)e.Attribute("Include") ?? "").EndsWith("TestControl.xaml.cs", StringComparison.OrdinalIgnoreCase));
			Assert.Equal("TestControl.xaml", compile.Elements().First(e => e.Name.LocalName == "DependentUpon").Value);
			Assert.Contains(warningsSeen, w => w.Length > 0); // callback invoked
		}
		finally
		{
			TryDelete(root);
			TryDelete(srcDir);
		}
	}

	[Fact]
	public void Export_SatelliteAssembly_CreatesCultureResX()
	{
		var root = CreateTempDir("dnspy-export-sat");
		var srcDir = CreateTempDir("dnspy-export-sat-src");
		try
		{
			var path = WriteModifiedSample(srcDir, module =>
			{
				var elements = new List<ResourceElementOptions>
				{
					new() { Name = "Greeting", Type = ResourceElementType.String, StringValue = "Hello" },
				};
				var bytes = ResourceElementCodec.Write(module, elements);
				module.Resources.Add(new EmbeddedResource("Strings.resources", bytes, ManifestResourceAttributes.Public));
			});
			var satDir = Path.Combine(srcDir, "fr");
			Directory.CreateDirectory(satDir);
			using (var sat = ModuleDefMD.Load(SamplePath, new ModuleCreationOptions { TryToLoadPdbFromDisk = false }))
			{
				sat.Assembly!.Name = "DnSpy.SampleLibrary.resources";
				sat.Assembly.Culture = "fr";
				sat.Name = "DnSpy.SampleLibrary.resources.dll";
				var elements = new List<ResourceElementOptions>
				{
					new() { Name = "Greeting", Type = ResourceElementType.String, StringValue = "Bonjour" },
				};
				var bytes = ResourceElementCodec.Write(sat, elements);
				sat.Resources.Add(new EmbeddedResource("Strings.fr.resources", bytes, ManifestResourceAttributes.Public));
				using var stream = File.Create(Path.Combine(satDir, "DnSpy.SampleLibrary.resources.dll"));
				sat.Write(stream, new ModuleWriterOptions(sat) { Logger = DummyLogger.NoThrowInstance });
			}
			using var workspace = new AssemblyWorkspace();
			var assembly = workspace.LoadAssembly(path);
			var result = new ProjectExporter().Export(assembly, new ProjectExportOptions
			{
				TargetDirectory = root,
				CreateSolution = false,
				UseSdkStyleProjectFormat = true,
				UnpackResources = true,
				CreateResX = true,
				DecompileXaml = false,
			});
			Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
			var frResx = result.Files.FirstOrDefault(f => f.EndsWith("Strings.fr.resx", StringComparison.OrdinalIgnoreCase));
			Assert.NotNull(frResx);
			Assert.Contains("Bonjour", File.ReadAllText(Path.Combine(root, frResx!)));
			Assert.Contains(result.Files, f => f.EndsWith("Strings.resx", StringComparison.OrdinalIgnoreCase) && !f.Contains(".fr.", StringComparison.OrdinalIgnoreCase));
		}
		finally
		{
			TryDelete(root);
			TryDelete(srcDir);
		}
	}

	[Fact]
	public void Export_UnpackResourcesFalse_WritesRawEmbeddedResource()
	{
		var root = CreateTempDir("dnspy-export-raw-resource");
		var srcDir = CreateTempDir("dnspy-export-raw-resource-src");
		try
		{
			byte[]? original = null;
			var path = WriteModifiedSample(srcDir, module =>
			{
				var bytes = ResourceElementCodec.Write(module, new[]
				{
					new ResourceElementOptions { Name = "Greeting", Type = ResourceElementType.String, StringValue = "Hello" },
				});
				original = bytes;
				module.Resources.Add(new EmbeddedResource("Strings.resources", bytes, ManifestResourceAttributes.Public));
			});
			using var workspace = new AssemblyWorkspace();
			var assembly = workspace.LoadAssembly(path);
			var result = new ProjectExporter().Export(assembly, new ProjectExportOptions
			{
				TargetDirectory = root,
				CreateSolution = false,
				UseSdkStyleProjectFormat = true,
				UnpackResources = false,
				CreateResX = true,
				DecompileXaml = true,
			});
			Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
			Assert.NotNull(original);
			Assert.DoesNotContain(result.Files, f => f.EndsWith(".resx", StringComparison.OrdinalIgnoreCase));
			var rawRel = result.Files.FirstOrDefault(f => f.EndsWith("Strings.resources", StringComparison.OrdinalIgnoreCase));
			Assert.NotNull(rawRel);
			Assert.Equal(original, File.ReadAllBytes(Path.Combine(root, rawRel!)));
			var csproj = XDocument.Load(result.ProjectFile);
			var embedded = csproj.Descendants().First(e => e.Name.LocalName == "EmbeddedResource" &&
				((string?)e.Attribute("Include") ?? "").EndsWith("Strings.resources", StringComparison.OrdinalIgnoreCase));
			var logicalName = embedded.Elements().FirstOrDefault(e => e.Name.LocalName == "LogicalName")?.Value ??
				(string?)embedded.Attribute("LogicalName");
			Assert.True(logicalName == "Strings.resources", csproj.ToString());
		}
		finally
		{
			TryDelete(root);
			TryDelete(srcDir);
		}
	}

	[Fact]
	public void Export_VisualBasic_ConversionFailure_FailsExportWithoutPlaceholder()
	{
		var root = CreateTempDir("dnspy-export-vb-fail");
		var srcDir = CreateTempDir("dnspy-export-vb-fail-src");
		try
		{
			var path = WriteModifiedSample(srcDir, module =>
			{
				module.Resources.Add(new EmbeddedResource("Broken.baml", new byte[] { 1, 2, 3, 4 }, ManifestResourceAttributes.Public));
			});
			using var workspace = new AssemblyWorkspace();
			var assembly = workspace.LoadAssembly(path);
			var projectDirectory = Path.Combine(root, "DnSpy.SampleLibrary");
			var result = new ProjectExporter().Export(assembly, new ProjectExportOptions
			{
				TargetDirectory = root,
				CreateSolution = false,
				UseSdkStyleProjectFormat = true,
				Language = ProjectExportLanguage.VisualBasic,
				UnpackResources = true,
				CreateResX = true,
				DecompileXaml = true,
				BamlDecompiler = (_, _, _, _, _) =>
				{
					Directory.CreateDirectory(projectDirectory);
					File.WriteAllText(Path.Combine(projectDirectory, "Stray.cs"), "namespace Broken { }");
					return ProjectExportBamlResult.Fail("not a baml stream");
				},
			});

			Assert.False(result.Success);
			Assert.Contains(result.Errors, e => e.Contains("Visual Basic", StringComparison.OrdinalIgnoreCase) &&
				e.Contains("Stray.cs", StringComparison.OrdinalIgnoreCase));
			var vbFiles = Directory.Exists(root)
				? Directory.EnumerateFiles(root, "*.vb", SearchOption.AllDirectories).ToList()
				: new List<string>();
			Assert.DoesNotContain(vbFiles, f =>
			{
				try { return File.ReadAllText(f).Contains("decompilation failed", StringComparison.OrdinalIgnoreCase); }
				catch { return false; }
			});
			Assert.DoesNotContain(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories),
				f => f.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase));
			Assert.True(File.Exists(Path.Combine(projectDirectory, "Stray.cs")));
		}
		finally
		{
			TryDelete(root);
			TryDelete(srcDir);
		}
	}
}
