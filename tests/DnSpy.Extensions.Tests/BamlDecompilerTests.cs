using System.Resources;
using System.Text;
using dnlib.DotNet;
using DnSpy.Core;
using DnSpy.Extensions;
using DnSpy.Extension.BamlDecompiler;
using Xunit;

namespace DnSpy.Extensions.Tests;

public sealed class BamlDecompilerTests
{
	private sealed class FakeExtensionHost : IExtensionHost
	{
		public string AppVersion => "test";

		public List<ExtensionFeature> Features { get; } = new();
		public List<(string Message, ExtensionLogLevel Level)> Logs { get; } = new();

		public void RegisterFeature(ExtensionFeature feature) => Features.Add(feature);

		public void Log(string message, ExtensionLogLevel level = ExtensionLogLevel.Info) =>
			Logs.Add((message, level));
	}

	private static string? FindBaselineDir()
	{
		var candidates = new List<string>();
		var env = Environment.GetEnvironmentVariable("DNSPY_BASELINE_DIR");
		if (!string.IsNullOrWhiteSpace(env))
			candidates.Add(env);

		foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory }) {
			var dir = new DirectoryInfo(start);
			while (dir is not null) {
				if (File.Exists(Path.Combine(dir.FullName, "dnSpy.slnx"))) {
					var parent = dir.Parent?.FullName;
					if (parent is not null) {
						candidates.Add(Path.Combine(parent, "dnSpyEx-reference", "dnSpy", "dnSpy", "dnSpy", "bin", "Release", "net11.0-windows", "win-x64"));
					}
					break;
				}
				dir = dir.Parent;
			}
		}
		candidates.Add("/path/to/dnSpyEx/publish");

		foreach (var candidate in candidates) {
			if (Directory.Exists(candidate) &&
				File.Exists(Path.Combine(candidate, "dnSpy.dll")) &&
				File.Exists(Path.Combine(candidate, "dnSpy.AsmEditor.x.dll")) &&
				File.Exists(Path.Combine(candidate, "dnSpy.BamlDecompiler.x.dll")))
				return Path.GetFullPath(candidate);
		}
		return null;
	}

	private static AssemblyWorkspace LoadBaselineAssembly(string fileName, out LoadedAssembly assembly)
	{
		var dir = FindBaselineDir();
		Assert.NotNull(dir);
		var path = Path.Combine(dir!, fileName);
		Assert.True(File.Exists(path), $"Baseline assembly not found: {path}");
		var workspace = new AssemblyWorkspace();
		assembly = workspace.LoadAssembly(path);
		return workspace;
	}

	private static byte[] ExtractBamlBytes(LoadedAssembly assembly, string resourceName, string entryName)
	{
		var resource = assembly.Module.Resources.OfType<EmbeddedResource>()
			.FirstOrDefault(r => string.Equals(r.Name?.String, resourceName, StringComparison.OrdinalIgnoreCase));
		Assert.NotNull(resource);
		using var ms = new MemoryStream(resource!.CreateReader().ToArray(), writable: false);
		using var reader = new ResourceReader(ms);
		reader.GetResourceData(entryName, out var resourceType, out var raw);
		if (resourceType is "ResourceTypeCode.Stream" or "ResourceTypeCode.ByteArray" && raw.Length >= 4) {
			int length = BitConverter.ToInt32(raw, 0);
			if (length >= 0 && length == raw.Length - 4) {
				var bytes = new byte[length];
				Buffer.BlockCopy(raw, 4, bytes, 0, length);
				return bytes;
			}
		}
		return raw;
	}

	private static byte[] BuildBamlHeader()
	{
		using var ms = new MemoryStream();
		using var bw = new BinaryWriter(ms, Encoding.Unicode, leaveOpen: true);
		bw.Write((uint)12);
		bw.Write(Encoding.Unicode.GetBytes("MSBAML"));
		// Reader, updater and writer versions (0.0x60).
		for (int i = 0; i < 3; i++) {
			bw.Write((ushort)0);
			bw.Write((ushort)0x60);
		}
		bw.Flush();
		return ms.ToArray();
	}

	[Fact]
	public void Extension_MetadataAndFeatures_AreExposed()
	{
		var extension = new BamlDecompilerExtension();
		Assert.IsAssignableFrom<IBamlDecompilerExtension>(extension);
		Assert.Equal("DnSpy.BamlDecompiler", extension.Id);
		Assert.Equal("BAML Decompiler", extension.Name);
		Assert.Equal("1.0.0", extension.Version);
		Assert.Equal("Decompilation", extension.Category);
		Assert.False(string.IsNullOrWhiteSpace(extension.Description));

		var host = new FakeExtensionHost();
		extension.Initialize(host);
		Assert.NotEmpty(host.Features);
		Assert.All(host.Features, f => {
			Assert.Equal("Decompilation", f.Category);
			Assert.False(string.IsNullOrWhiteSpace(f.Id));
			Assert.False(string.IsNullOrWhiteSpace(f.Title));
			Assert.False(string.IsNullOrWhiteSpace(f.Description));
		});
		Assert.Contains(host.Features, f => f.Id == "baml-parsing");
		Assert.Contains(host.Features, f => f.Id == "baml-xaml-output");
		Assert.Contains(host.Features, f => f.Id == "baml-resource-bundles");
		Assert.NotEmpty(host.Logs);
	}

	[Fact]
	public void DecompileBytes_InvalidAndTruncated_ReturnsFailureWithError()
	{
		var extension = new BamlDecompilerExtension();

		var empty = extension.DecompileBytes(Array.Empty<byte>(), null);
		Assert.False(empty.Success);
		Assert.Null(empty.Xaml);
		Assert.False(string.IsNullOrWhiteSpace(empty.Error));

		var garbage = extension.DecompileBytes(Encoding.ASCII.GetBytes("this is not a baml stream at all"), null);
		Assert.False(garbage.Success);
		Assert.False(string.IsNullOrWhiteSpace(garbage.Error));

		var truncatedHeader = extension.DecompileBytes(new byte[] { 1, 2, 3, 4, 5, 6 }, null);
		Assert.False(truncatedHeader.Success);
		Assert.False(string.IsNullOrWhiteSpace(truncatedHeader.Error));

		var headerOnly = extension.DecompileBytes(BuildBamlHeader(), null);
		Assert.False(headerOnly.Success);
		Assert.False(string.IsNullOrWhiteSpace(headerOnly.Error));

		var headerAndCutRecord = BuildBamlHeader().Concat(new byte[] { 0x01, 0x00 }).ToArray();
		var truncated = extension.DecompileBytes(headerAndCutRecord, null);
		Assert.False(truncated.Success);
		Assert.False(string.IsNullOrWhiteSpace(truncated.Error));
	}

	[Fact]
	public void Baseline_ResourceBundle_IsBamlResourceAndListsEntries()
	{
		using var workspace = LoadBaselineAssembly("dnSpy.dll", out var assembly);
		var extension = new BamlDecompilerExtension();

		const string bundle = "dnSpy.g.resources";
		Assert.True(extension.IsBamlResource(assembly, bundle, out var entryName));
		Assert.NotNull(entryName);
		Assert.EndsWith(".baml", entryName, StringComparison.OrdinalIgnoreCase);

		var entries = extension.ListBamlEntries(assembly, bundle);
		Assert.NotEmpty(entries);
		Assert.All(entries, e => Assert.EndsWith(".baml", e, StringComparison.OrdinalIgnoreCase));
		Assert.Contains(entries, e => e.Contains('/'));
		Assert.Contains("mainapp/mainwindow.baml", entries);
		Assert.Contains("mainapp/dsloadercontrol.baml", entries);

		// A .resources bundle without any BAML entries is not a BAML resource.
		const string plainResources = "dnSpy.Properties.dnSpy.Resources.resources";
		Assert.False(extension.IsBamlResource(assembly, plainResources, out var nonBamlEntry));
		Assert.Null(nonBamlEntry);
		Assert.Empty(extension.ListBamlEntries(assembly, plainResources));

		// Non-resource / missing names are not reported as BAML.
		Assert.False(extension.IsBamlResource(assembly, "dnSpy.LicenseInfo.CREDITS.txt", out _));
		Assert.False(extension.IsBamlResource(assembly, "does/not/exist.baml", out _));
		Assert.Empty(extension.ListBamlEntries(assembly, "does/not/exist.baml"));

		var missing = extension.Decompile(assembly, bundle, "does/not/exist.baml");
		Assert.False(missing.Success);
		Assert.False(string.IsNullOrWhiteSpace(missing.Error));
	}

	[Fact]
	public void Decompile_RealBaselineEntries_ProduceStructuredXaml()
	{
		using var workspace = LoadBaselineAssembly("dnSpy.dll", out var dnspy);
		var extension = new BamlDecompilerExtension();

		var dsLoader = extension.Decompile(dnspy, "dnSpy.g.resources", "mainapp/dsloadercontrol.baml");
		Assert.True(dsLoader.Success, dsLoader.Error);
		Assert.Equal("mainapp/dsloadercontrol.baml", dsLoader.EntryName);
		Assert.NotNull(dsLoader.Xaml);
		Assert.Contains("<UserControl", dsLoader.Xaml);
		Assert.Contains("x:Class=\"dnSpy.MainApp.DsLoaderControl\"", dsLoader.Xaml);
		Assert.Contains("<TextBlock", dsLoader.Xaml);
		Assert.Contains("Text=\"{x:Static p:dnSpy_Resources.LoadingDnSpyPleaseWait}\"", dsLoader.Xaml);
		Assert.Contains("<ProgressBar", dsLoader.Xaml);

		var mainWindow = extension.Decompile(dnspy, "dnSpy.g.resources", "mainapp/mainwindow.baml");
		Assert.True(mainWindow.Success, mainWindow.Error);
		Assert.Contains("<ctrls:MetroWindow", mainWindow.Xaml);
		Assert.Contains("x:Class=\"dnSpy.MainApp.MainWindow\"", mainWindow.Xaml);

		var styles = extension.Decompile(dnspy, "dnSpy.g.resources", "themes/wpf.styles.templates.baml");
		Assert.True(styles.Success, styles.Error);
		Assert.Contains("<ResourceDictionary", styles.Xaml);
		Assert.Contains("<Style", styles.Xaml);
		Assert.Contains("<Setter", styles.Xaml);
		Assert.Contains("<ControlTemplate", styles.Xaml);
		Assert.Contains("{DynamicResource", styles.Xaml);
		Assert.Contains("<DataTemplate", styles.Xaml);

		var asmEditor = workspace.LoadAssembly(Path.Combine(FindBaselineDir()!, "dnSpy.AsmEditor.x.dll"));
		var declSecurity = extension.Decompile(asmEditor, "dnSpy.AsmEditor.x.g.resources", "dnlibdialogs/declsecuritycontrol.baml");
		Assert.True(declSecurity.Success, declSecurity.Error);
		Assert.Contains("<UserControl", declSecurity.Xaml);
		Assert.Contains("x:Class=\"dnSpy.AsmEditor.DnlibDialogs.DeclSecurityControl\"", declSecurity.Xaml);
		Assert.Contains("<TabControl", declSecurity.Xaml);
		Assert.Contains("<TabItem", declSecurity.Xaml);
		Assert.Contains("<Grid", declSecurity.Xaml);

		var bamlExt = workspace.LoadAssembly(Path.Combine(FindBaselineDir()!, "dnSpy.BamlDecompiler.x.dll"));
		var bamlSettings = extension.Decompile(bamlExt, "dnSpy.BamlDecompiler.x.g.resources", "bamlsettings.baml");
		Assert.True(bamlSettings.Success, bamlSettings.Error);
		Assert.Contains("<ResourceDictionary", bamlSettings.Xaml);
		Assert.Contains("<DataTemplate", bamlSettings.Xaml);
		Assert.Contains("<CheckBox", bamlSettings.Xaml);
		Assert.Contains("x:Key=", bamlSettings.Xaml);

		// Decompile with entryName == null picks the first BAML entry of the bundle.
		var defaultsToFirst = extension.Decompile(bamlExt, "dnSpy.BamlDecompiler.x.g.resources");
		Assert.True(defaultsToFirst.Success, defaultsToFirst.Error);
		Assert.Equal("bamlsettings.baml", defaultsToFirst.EntryName);
		Assert.NotNull(defaultsToFirst.Xaml);
		Assert.Contains("<ResourceDictionary", defaultsToFirst.Xaml);
	}

	[Fact]
	public void DecompileBytes_RealBaml_WithAndWithoutAssemblyContext()
	{
		using var workspace = LoadBaselineAssembly("dnSpy.AsmEditor.x.dll", out var assembly);
		var extension = new BamlDecompilerExtension();

		const string bundle = "dnSpy.AsmEditor.x.g.resources";
		const string entry = "dnlibdialogs/declsecuritycontrol.baml";
		var bytes = ExtractBamlBytes(assembly, bundle, entry);
		Assert.True(bytes.Length > 100);

		var withContext = extension.DecompileBytes(bytes, assembly);
		Assert.True(withContext.Success, withContext.Error);
		Assert.NotNull(withContext.Xaml);
		Assert.Contains("<UserControl", withContext.Xaml);
		Assert.Contains("x:Class=\"dnSpy.AsmEditor.DnlibDialogs.DeclSecurityControl\"", withContext.Xaml);
		Assert.Contains("<TabControl", withContext.Xaml);
		Assert.NotNull(withContext.Warnings);

		var withoutContext = extension.DecompileBytes(bytes, null);
		Assert.True(withoutContext.Success, withoutContext.Error);
		Assert.NotNull(withoutContext.Xaml);
		Assert.Contains("<", withoutContext.Xaml);

		var truncated = extension.DecompileBytes(bytes.Take(bytes.Length / 3).ToArray(), assembly);
		Assert.False(truncated.Success);
		Assert.False(string.IsNullOrWhiteSpace(truncated.Error));
	}

	[Fact]
	public void StandaloneBamlResource_IsDetectedAndDecompiled()
	{
		using var workspace = LoadBaselineAssembly("dnSpy.AsmEditor.x.dll", out var sourceAssembly);
		var bamlBytes = ExtractBamlBytes(sourceAssembly, "dnSpy.AsmEditor.x.g.resources", "dnlibdialogs/declsecuritycontrol.baml");
		var tempDir = Path.Combine(Path.GetTempPath(), "dnspy-baml-tests", Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(tempDir);
		var assemblyPath = Path.Combine(tempDir, "StandaloneBamlTest.dll");
		try {
			var module = new ModuleDefUser("StandaloneBamlTest") { Mvid = Guid.NewGuid(), Kind = ModuleKind.Dll };
			module.Resources.Add(new EmbeddedResource("views/test.baml", bamlBytes));
			module.Write(assemblyPath);

			var assembly = workspace.LoadAssembly(assemblyPath);
			var extension = new BamlDecompilerExtension();

			Assert.True(extension.IsBamlResource(assembly, "views/test.baml", out var entryName));
			Assert.Equal("views/test.baml", entryName);
			Assert.Equal(new[] { "views/test.baml" }, extension.ListBamlEntries(assembly, "views/test.baml"));

			var result = extension.Decompile(assembly, "views/test.baml");
			Assert.True(result.Success, result.Error);
			Assert.Equal("views/test.baml", result.EntryName);
			Assert.NotNull(result.Xaml);
			Assert.Contains("<dnlibdlgs:DeclSecurityControl", result.Xaml);
			Assert.Contains("<TabControl", result.Xaml);
		}
		finally {
			try {
				if (Directory.Exists(tempDir))
					Directory.Delete(tempDir, recursive: true);
			}
			catch {
				// best-effort temp cleanup
			}
		}
	}
}
