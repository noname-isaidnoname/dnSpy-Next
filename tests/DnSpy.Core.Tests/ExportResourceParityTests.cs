using System.Text;
using System.Xml.Linq;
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

	private static string WriteModifiedSample(string dir, Action<ModuleDefMD> modify, string fileName = null)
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
			var compile = XDocument.Load(result.ProjectFile).Descendants().First(e => e.Name.LocalName == "Compile" && ((string?)e.Attribute("Include") ?? "").EndsWith("TestControl.cs", StringComparison.OrdinalIgnoreCase));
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
}
