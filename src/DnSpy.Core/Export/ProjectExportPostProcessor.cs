using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using dnlib.DotNet;
using dnlib.IO;
using dnlib.W32Resources;

namespace DnSpy.Core;

internal sealed class ProjectResourceMetadata
{
	public List<BamlExportMapping> BamlMappings { get; } = new();
	public List<ResxExportMapping> ResxMappings { get; } = new();
	public HashSet<string> BamlReferencedAssemblies { get; } = new(StringComparer.OrdinalIgnoreCase);
	public HashSet<string> XamlFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
	public HashSet<string> SplashFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
}

internal sealed record BamlExportMapping(string TypeFullName, string XamlRelativePath, bool IsApplication);
internal sealed record ResxExportMapping(string ResxRelativePath, string TypeFullName, string ResourceName, bool IsSatellite);

/// <summary>
/// Post-processes a decompiled project like dnSpy's MSBuild exporter: splits resource project
/// files, adds designer/settings/satellite metadata, extracts Win32 resources and app.config,
/// converts C# sources to Visual Basic and applies DontReferenceStdLib.
/// </summary>
internal static class ProjectExportPostProcessor
{
	public const string CSharpProjectTypeGuid = "FAE04EC0-301F-11D3-BF4B-00C04F79EFBC";
	public const string VisualBasicProjectTypeGuid = "F184B08F-C81C-45F6-A57F-5ABD9991F28F";

	public static void Apply(
		LoadedAssembly assembly,
		ModuleDef? exportModule,
		ProjectExportOptions options,
		string projectDirectory,
		string projectFile,
		string rootNamespace,
		ProjectResourceMetadata metadata,
		List<string> warnings,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var module = exportModule ?? assembly.Module;
		if (options.Language == ProjectExportLanguage.CSharp && (options.Preferences?.ShowTokenAndRvaComments ?? true))
			InjectCSharpTokenComments(module, projectDirectory);
		var xml = LoadProject(projectFile);
		if (xml?.Root is { } root)
		{
			var ns = root.Name.Namespace;
			var language = options.Language;
			// Designer splitting and resource metadata are computed on C# sources first; the VB
			// pass below decompiles native VB sources (splitting designer sources in VB syntax) and
			// rewrites project includes/metadata extensions accordingly.
			var fileExt = ".cs";

			AddCoreProperties(root, ns, options, assembly, projectDirectory);
			EnsureExplicitCompileItems(root, ns, projectDirectory, options, ProjectExportLanguage.CSharp);
			if (options.DontReferenceStdLib)
				AddNoStdLib(root, ns);

			ExtractWin32Resources(assembly, module, projectDirectory, root, ns, options, xml, warnings);
			CopyAppConfig(assembly, module, projectDirectory, root, ns, xml);

			if (metadata.BamlMappings.Count > 0)
			{
				foreach (var name in metadata.BamlReferencedAssemblies)
				{
					if (!string.IsNullOrWhiteSpace(name) && !HasReference(root, ns, name))
						AddReference(root, ns, name);
				}
				if (!root.Elements(ns + "PropertyGroup").SelectMany(g => g.Elements(ns + "UseWPF")).Any())
				{
					var pg = root.Elements(ns + "PropertyGroup").FirstOrDefault();
					if (pg is not null && root.Attribute("Sdk") is not null)
						pg.Add(new XElement(ns + "UseWPF", "true"));
				}
			}

			foreach (var splash in metadata.SplashFiles)
				FindOrAddItem(root, ns, "SplashScreen", splash);

			foreach (var baml in metadata.BamlMappings)
			{
				cancellationToken.ThrowIfCancellationRequested();
				var xamlItem = FindOrAddItem(root, ns, baml.IsApplication ? "ApplicationDefinition" : "Page", baml.XamlRelativePath);
				SetMeta(xamlItem, ns, "SubType", "Designer");
				SetMeta(xamlItem, ns, "Generator", "MSBuild:Compile");
				var sourceItem = FindTypeSourceItem(root, ns, module, projectDirectory, baml.TypeFullName, fileExt);
				if (sourceItem is not null)
				{
					var type = FindType(module, baml.TypeFullName);
					if (type is not null)
					{
						var include = sourceItem.Attribute("Include")?.Value.Replace('\\', '/') ?? string.Empty;
						var oldPath = Path.Combine(projectDirectory, include.Replace('/', Path.DirectorySeparatorChar));
						var dir = Path.GetDirectoryName(include)?.Replace('\\', '/') ?? string.Empty;
						var baseName = Path.GetFileName(include);
						if (baseName.EndsWith(".xaml" + fileExt, StringComparison.OrdinalIgnoreCase))
							baseName = baseName[..^fileExt.Length];
						else if (baseName.EndsWith(fileExt, StringComparison.OrdinalIgnoreCase))
							baseName = baseName[..^fileExt.Length] + ".xaml" + fileExt;
						else
							baseName += ".xaml" + fileExt;
						var xamlSourceRelative = string.IsNullOrEmpty(dir) ? baseName : dir + "/" + baseName;
						var newPath = Path.Combine(projectDirectory, xamlSourceRelative.Replace('/', Path.DirectorySeparatorChar));
						string? mainText = null;
						if (File.Exists(oldPath))
						{
							var text = File.ReadAllText(oldPath);
							if (DesignerFileSplitter.TrySplitXaml(text, type, out var splitMain, out var splitError))
								mainText = splitMain;
							else if (splitError is not null)
								warnings.Add($"Could not split XAML designer source '{Path.GetFileName(oldPath)}': {splitError}");
							else
								mainText = text;
						}
						if (mainText is not null)
						{
							if (!string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase))
							{
								Directory.CreateDirectory(Path.GetDirectoryName(newPath)!);
								if (File.Exists(newPath))
									File.Delete(newPath);
								File.WriteAllText(newPath, mainText, new UTF8Encoding(false));
								File.Delete(oldPath);
							}
							else
							{
								File.WriteAllText(newPath, mainText, new UTF8Encoding(false));
							}
							sourceItem.SetAttributeValue("Include", xamlSourceRelative.Replace('/', '\\'));
						}
					}
					SetMeta(sourceItem, ns, "DependentUpon", Path.GetFileName(baml.XamlRelativePath));
					SetMeta(sourceItem, ns, "SubType", "Code");
				}
			}

			foreach (var resx in metadata.ResxMappings)
			{
				cancellationToken.ThrowIfCancellationRequested();
				var resxItem = FindOrAddItem(root, ns, "EmbeddedResource", resx.ResxRelativePath);
				SetMeta(resxItem, ns, "LogicalName", resx.ResourceName);
				if (resx.IsSatellite)
					continue;
				TypeDef? type = null;
				if (!string.IsNullOrEmpty(resx.TypeFullName))
					type = FindType(module, resx.TypeFullName);
				if (type is null)
					continue;

				var resxFileName = Path.GetFileName(resx.ResxRelativePath);
				var sourceItem = FindTypeSourceItem(root, ns, module, projectDirectory, GetReflectionFullName(type), fileExt);
				if (ProjectResourceNameCreator.IsWinForm(type))
				{
					if (sourceItem is not null)
					{
						SetMeta(sourceItem, ns, "SubType", "Form");
						SetMeta(sourceItem, ns, "DependentUpon", resxFileName);
					}
					if (sourceItem is not null)
						SetMeta(resxItem, ns, "DependentUpon", Path.GetFileName(sourceItem.Attribute("Include")?.Value ?? string.Empty));
					continue;
				}

				if (sourceItem is not null)
				{
					// Rename the generated type file to <Name>.Designer.<ext> so the resx code
					// generator can own it (baseline ResXProjectFile + TypeProjectFile layout).
					var include = sourceItem.Attribute("Include")?.Value.Replace('\\', '/') ?? string.Empty;
					var dir = Path.GetDirectoryName(include)?.Replace('\\', '/') ?? string.Empty;
					var baseName = Path.GetFileNameWithoutExtension(include);
					var designerRelative = string.IsNullOrEmpty(dir)
						? baseName + ".Designer" + fileExt
						: dir + "/" + baseName + ".Designer" + fileExt;
					var oldPath = Path.Combine(projectDirectory, include.Replace('/', Path.DirectorySeparatorChar));
					var newPath = Path.Combine(projectDirectory, designerRelative.Replace('/', Path.DirectorySeparatorChar));
					if (!string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase) && File.Exists(oldPath))
					{
						Directory.CreateDirectory(Path.GetDirectoryName(newPath)!);
						if (File.Exists(newPath))
							File.Delete(newPath);
						File.Move(oldPath, newPath);
					}
					sourceItem.SetAttributeValue("Include", designerRelative.Replace('/', '\\'));
					SetMeta(sourceItem, ns, "DependentUpon", resxFileName);
					SetMeta(sourceItem, ns, "AutoGen", "True");
					SetMeta(sourceItem, ns, "DesignTime", "True");
					SetMeta(resxItem, ns, "Generator", type.IsPublic ? "PublicResXFileCodeGenerator" : "ResXFileCodeGenerator");
					SetMeta(resxItem, ns, "LastGenOutput", Path.GetFileName(designerRelative));
				}
			}

			// WinForms types: main file keeps non-generated members; InitializeComponent/Dispose and
			// fields they reference move to <Name>.Designer.cs (baseline WinFormsProjectFile split).
			var bamlTypes = new HashSet<string>(StringComparer.Ordinal);
			foreach (var baml in metadata.BamlMappings)
			{
				var bt = FindType(module, baml.TypeFullName);
				if (bt is not null)
					bamlTypes.Add(GetReflectionFullName(bt));
			}
			var resxTypes = new HashSet<string>(StringComparer.Ordinal);
			foreach (var resx in metadata.ResxMappings)
			{
				if (resx.IsSatellite || string.IsNullOrEmpty(resx.TypeFullName))
					continue;
				var rt = FindType(module, resx.TypeFullName);
				if (rt is not null)
					resxTypes.Add(GetReflectionFullName(rt));
			}

			foreach (var type in module.Types.ToList())
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (!ProjectResourceNameCreator.IsWinForm(type))
					continue;
				var fullName = GetReflectionFullName(type);
				if (bamlTypes.Contains(fullName))
					continue;
				var sourceItem = FindTypeSourceItem(root, ns, module, projectDirectory, fullName, fileExt);
				if (sourceItem is null)
					continue;
				SetMeta(sourceItem, ns, "SubType", "Form");
				var include = sourceItem.Attribute("Include")?.Value.Replace('\\', '/') ?? string.Empty;
				var oldPath = Path.Combine(projectDirectory, include.Replace('/', Path.DirectorySeparatorChar));
				if (!File.Exists(oldPath))
					continue;
				string text;
				try { text = File.ReadAllText(oldPath); }
				catch (Exception ex) { warnings.Add($"Could not read WinForms source '{Path.GetFileName(oldPath)}': {ex.Message}"); continue; }
				if (!DesignerFileSplitter.TrySplitWinForms(text, type, out var mainText, out var designerText, out var splitError))
				{
					if (splitError is not null)
						warnings.Add($"Could not split WinForms designer source '{Path.GetFileName(oldPath)}': {splitError}");
					continue;
				}
				File.WriteAllText(oldPath, mainText, new UTF8Encoding(false));
				var dir = Path.GetDirectoryName(include)?.Replace('\\', '/') ?? string.Empty;
				var baseName = Path.GetFileNameWithoutExtension(include);
				var designerRelative = (string.IsNullOrEmpty(dir) ? baseName : dir + "/" + baseName) + ".Designer" + fileExt;
				var designerPath = Path.Combine(projectDirectory, designerRelative.Replace('/', Path.DirectorySeparatorChar));
				Directory.CreateDirectory(Path.GetDirectoryName(designerPath)!);
				File.WriteAllText(designerPath, designerText, new UTF8Encoding(false));
				var designerItem = FindOrAddItem(root, ns, "Compile", designerRelative);
				SetMeta(designerItem, ns, "DependentUpon", Path.GetFileName(include));
			}

			// Settings.settings + main/designer split for ApplicationSettingsBase types.
			foreach (var type in module.Types.ToList())
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (type.BaseType?.FullName != "System.Configuration.ApplicationSettingsBase")
					continue;
				var fullName = GetReflectionFullName(type);
				if (bamlTypes.Contains(fullName) || resxTypes.Contains(fullName) || ProjectResourceNameCreator.IsWinForm(type))
					continue;
				var sourceItem = FindTypeSourceItem(root, ns, module, projectDirectory, fullName, fileExt);
				if (sourceItem is null)
					continue;
				var include = sourceItem.Attribute("Include")?.Value.Replace('\\', '/') ?? string.Empty;
				var dir = Path.GetDirectoryName(include)?.Replace('\\', '/') ?? string.Empty;
				var baseName = Path.GetFileNameWithoutExtension(include);
				var settingsRelative = (string.IsNullOrEmpty(dir) ? baseName : dir + "/" + baseName) + ".settings";
				var designerRelative = (string.IsNullOrEmpty(dir) ? baseName : dir + "/" + baseName) + ".Designer" + fileExt;
				var oldPath = Path.Combine(projectDirectory, include.Replace('/', Path.DirectorySeparatorChar));
				string? splitError = null;
				if (File.Exists(oldPath))
				{
					string text;
					try { text = File.ReadAllText(oldPath); }
					catch (Exception ex) { warnings.Add($"Could not read settings source '{Path.GetFileName(oldPath)}': {ex.Message}"); text = string.Empty; }
					if (text.Length > 0 && DesignerFileSplitter.TrySplitSettings(text, type, out var mainText, out var designerText, out splitError))
					{
						File.WriteAllText(oldPath, mainText, new UTF8Encoding(false));
						var designerPath = Path.Combine(projectDirectory, designerRelative.Replace('/', Path.DirectorySeparatorChar));
						Directory.CreateDirectory(Path.GetDirectoryName(designerPath)!);
						File.WriteAllText(designerPath, designerText, new UTF8Encoding(false));
						var designerItem = FindOrAddItem(root, ns, "Compile", designerRelative);
						SetMeta(designerItem, ns, "DependentUpon", Path.GetFileName(settingsRelative));
						SetMeta(designerItem, ns, "AutoGen", "True");
						SetMeta(designerItem, ns, "DesignTimeSharedInput", "True");
					}
					else if (!string.IsNullOrEmpty(splitError))
					{
						warnings.Add($"Could not split settings designer source '{Path.GetFileName(oldPath)}': {splitError}");
					}
				}
				var settingsPath = Path.Combine(projectDirectory, settingsRelative.Replace('/', Path.DirectorySeparatorChar));
				WriteSettingsFile(settingsPath, type, warnings);
				var settingsItem = FindOrAddItem(root, ns, "None", settingsRelative);
				SetMeta(settingsItem, ns, "Generator", type.IsPublic ? "PublicSettingsSingleFileGenerator" : "SettingsSingleFileGenerator");
				SetMeta(settingsItem, ns, "LastGenOutput", Path.GetFileName(designerRelative));
			}

			SaveProject(xml, projectFile);
		}
		if (options.Language == ProjectExportLanguage.VisualBasic)
		{
			ConvertProjectToVisualBasic(assembly, module, projectDirectory, projectFile, options, warnings, cancellationToken);
		}
	}

	private static void InjectCSharpTokenComments(ModuleDef module, string projectDirectory)
	{
		try
		{
			foreach (var file in Directory.EnumerateFiles(projectDirectory, "*.cs", SearchOption.AllDirectories))
			{
				var text = File.ReadAllText(file);
				var injected = DecompilerTokenComments.InjectCSharp(text, module);
				if (!string.Equals(injected.Text, text, StringComparison.Ordinal))
					File.WriteAllText(file, injected.Text, new UTF8Encoding(false));
			}
		}
		catch
		{
			// Token comments are best effort and must never fail export.
		}
	}

	private static XDocument? LoadProject(string projectFile)
	{
		try
		{
			return XDocument.Load(projectFile, LoadOptions.None);
		}
		catch
		{
			return null;
		}
	}

	private static void SaveProject(XDocument document, string projectFile)
	{
		try
		{
			document.Save(projectFile);
		}
		catch
		{
			// Keep the original file if saving fails.
		}
	}

	private static void EnsureExplicitCompileItems(XElement root, XNamespace ns, string projectDirectory, ProjectExportOptions options, ProjectExportLanguage language)
	{
		bool sdkStyle = root.Attribute("Sdk") is not null;
		if (!sdkStyle)
			return;
		var pg = root.Elements(ns + "PropertyGroup").FirstOrDefault();
		if (pg is null)
		{
			pg = new XElement(ns + "PropertyGroup");
			root.AddFirst(pg);
		}
		if (!root.Elements(ns + "PropertyGroup").SelectMany(g => g.Elements(ns + "EnableDefaultItems")).Any())
			pg.Add(new XElement(ns + "EnableDefaultItems", "false"));
		var existing = new HashSet<string>(
			root.Elements(ns + "ItemGroup").SelectMany(g => g.Elements(ns + "Compile"))
				.Select(e => (e.Attribute("Include")?.Value ?? string.Empty).Replace('\\', '/'))
				.Where(v => v.Length > 0),
			StringComparer.OrdinalIgnoreCase);
		var ext = language == ProjectExportLanguage.VisualBasic ? ".vb" : ".cs";
		var itemGroup = root.Elements(ns + "ItemGroup").FirstOrDefault(g => g.Elements(ns + "Compile").Any()) ??
			new XElement(ns + "ItemGroup");
		if (itemGroup.Parent is null)
			root.Add(itemGroup);
		try
		{
			foreach (var file in Directory.EnumerateFiles(projectDirectory, "*" + ext, SearchOption.AllDirectories)
				.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
			{
				var rel = Path.GetRelativePath(projectDirectory, file).Replace('\\', '/');
				if (rel.StartsWith("obj/", StringComparison.OrdinalIgnoreCase) || rel.StartsWith("bin/", StringComparison.OrdinalIgnoreCase))
					continue;
				if (existing.Add(rel))
					itemGroup.Add(new XElement(ns + "Compile", new XAttribute("Include", rel.Replace('/', '\\'))));
			}
		}
		catch
		{
			// best effort
		}
	}

	private static void AddCoreProperties(XElement root, XNamespace ns, ProjectExportOptions options, LoadedAssembly assembly, string projectDirectory)
	{
		var pg = root.Elements(ns + "PropertyGroup").FirstOrDefault();
		if (pg is null)
		{
			pg = new XElement(ns + "PropertyGroup");
			root.AddFirst(pg);
		}
		if (options.Language == ProjectExportLanguage.VisualBasic)
		{
			if (!root.Elements(ns + "PropertyGroup").SelectMany(g => g.Elements(ns + "OptionStrict")).Any())
				pg.Add(new XElement(ns + "OptionStrict", "On"));
			if (!root.Elements(ns + "PropertyGroup").SelectMany(g => g.Elements(ns + "OptionExplicit")).Any())
				pg.Add(new XElement(ns + "OptionExplicit", "On"));
			if (!root.Elements(ns + "PropertyGroup").SelectMany(g => g.Elements(ns + "OptionCompare")).Any())
				pg.Add(new XElement(ns + "OptionCompare", "Binary"));
			if (!root.Elements(ns + "PropertyGroup").SelectMany(g => g.Elements(ns + "OptionInfer")).Any())
				pg.Add(new XElement(ns + "OptionInfer", "On"));
			foreach (var child in pg.Elements().Where(e => e.Name.LocalName is "LangVersion" or "Nullable" or "AllowUnsafeBlocks" or "CheckForOverflowUnderflow").ToList())
				child.Remove();
			foreach (var import in root.Elements(ns + "Import"))
			{
				if (import.Attribute("Project")?.Value?.Contains("Microsoft.CSharp.targets", StringComparison.OrdinalIgnoreCase) == true)
					import.SetAttributeValue("Project", "$(MSBuildToolsPath)\\Microsoft.VisualBasic.targets");
			}
			if (!root.Elements(ns + "PropertyGroup").SelectMany(g => g.Elements(ns + "GenerateTargetFrameworkAttribute")).Any())
				pg.Add(new XElement(ns + "GenerateTargetFrameworkAttribute", "false"));
			// VB prepends RootNamespace to namespaces that don't already start with it; keep it
			// empty so decompiled metadata namespaces (including System.* or Global types) match
			// the original assembly exactly.
			foreach (var rootNamespaceElement in root.Elements(ns + "PropertyGroup").SelectMany(g => g.Elements(ns + "RootNamespace")))
				rootNamespaceElement.Value = string.Empty;
			if (!root.Elements(ns + "PropertyGroup").SelectMany(g => g.Elements(ns + "RootNamespace")).Any())
				pg.Add(new XElement(ns + "RootNamespace", string.Empty));
			var existingLang = root.Elements(ns + "PropertyGroup").SelectMany(g => g.Elements(ns + "Language")).FirstOrDefault();
			if (existingLang is null)
				pg.Add(new XElement(ns + "Language", "VB"));
		}
		else
		{
			var existingLang = root.Elements(ns + "PropertyGroup").SelectMany(g => g.Elements(ns + "Language")).FirstOrDefault();
			if (existingLang is null)
				pg.Add(new XElement(ns + "Language", "C#"));
		}
	}

	private static void AddNoStdLib(XElement root, XNamespace ns)
	{
		var pg = root.Elements(ns + "PropertyGroup").FirstOrDefault();
		if (pg is null)
		{
			pg = new XElement(ns + "PropertyGroup");
			root.AddFirst(pg);
		}
		if (!root.Elements(ns + "PropertyGroup").SelectMany(g => g.Elements(ns + "NoStdLib")).Any())
			pg.Add(new XElement(ns + "NoStdLib", root.Attribute("Sdk") is not null ? "True" : "true"));
		var stdLibNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
		{
			"mscorlib", "System", "System.Runtime", "netstandard", "System.Private.CoreLib",
		};
		foreach (var group in root.Elements(ns + "ItemGroup").ToList())
		{
			foreach (var reference in group.Elements(ns + "Reference").ToList())
			{
				var include = reference.Attribute("Include")?.Value ?? string.Empty;
				var name = include.Split(',')[0].Trim();
				if (stdLibNames.Contains(name))
					reference.Remove();
			}
			if (!group.HasElements)
				group.Remove();
		}
	}

	private static bool HasReference(XElement root, XNamespace ns, string name) =>
		root.Elements(ns + "ItemGroup").SelectMany(g => g.Elements(ns + "Reference"))
			.Any(r => string.Equals((r.Attribute("Include")?.Value ?? string.Empty).Split(',')[0].Trim(), name, StringComparison.OrdinalIgnoreCase));

	private static void AddReference(XElement root, XNamespace ns, string name)
	{
		var group = root.Elements(ns + "ItemGroup").FirstOrDefault(g => g.Elements(ns + "Reference").Any()) ??
			new XElement(ns + "ItemGroup");
		if (group.Parent is null)
			root.Add(group);
		group.Add(new XElement(ns + "Reference", new XAttribute("Include", name)));
	}

	private static XElement FindOrAddItem(XElement root, XNamespace ns, string itemType, string relativePath)
	{
		var normalized = relativePath.Replace('\\', '/');
		foreach (var group in root.Elements(ns + "ItemGroup"))
		{
			foreach (var item in group.Elements())
			{
				if (!string.Equals(item.Name.LocalName, itemType, StringComparison.OrdinalIgnoreCase))
					continue;
				var include = (item.Attribute("Include")?.Value ?? string.Empty).Replace('\\', '/');
				if (string.Equals(include, normalized, StringComparison.OrdinalIgnoreCase))
					return item;
			}
		}
		var g = root.Elements(ns + "ItemGroup").LastOrDefault() ?? new XElement(ns + "ItemGroup");
		if (g.Parent is null)
			root.Add(g);
		var element = new XElement(ns + itemType, new XAttribute("Include", normalized.Replace('/', '\\')));
		g.Add(element);
		return element;
	}

	private static void SetMeta(XElement item, XNamespace ns, string name, string value)
	{
		var existing = item.Element(ns + name);
		if (existing is not null)
			existing.Value = value;
		else
			item.Add(new XElement(ns + name, value));
	}

	private static XElement? FindTypeSourceItem(XElement root, XNamespace ns, ModuleDef module, string projectDirectory, string typeFullName, string fileExt)
	{
		var simple = typeFullName;
		var plus = simple.LastIndexOf('+');
		if (plus >= 0)
			simple = simple[(plus + 1)..];
		var dot = simple.LastIndexOf('.');
		if (dot >= 0)
			simple = simple[(dot + 1)..];

		var candidates = new List<(XElement Item, string Include)>();
		foreach (var item in root.Elements(ns + "ItemGroup").SelectMany(g => g.Elements(ns + "Compile")))
		{
			var include = item.Attribute("Include")?.Value.Replace('\\', '/') ?? string.Empty;
			var fileName = Path.GetFileNameWithoutExtension(include);
			if (string.Equals(fileName, simple, StringComparison.OrdinalIgnoreCase) ||
				string.Equals(fileName, simple + ".Designer", StringComparison.OrdinalIgnoreCase) ||
				string.Equals(fileName, simple + ".xaml", StringComparison.OrdinalIgnoreCase) ||
				string.Equals(fileName, simple + ".g", StringComparison.OrdinalIgnoreCase))
				candidates.Add((item, include));
		}
		if (candidates.Count == 1)
			return candidates[0].Item;
		if (candidates.Count == 0)
			return null;
		var nsPart = typeFullName.Contains('.') ? typeFullName[..typeFullName.LastIndexOf('.')] : string.Empty;
		foreach (var candidate in candidates)
		{
			var path = Path.Combine(projectDirectory, candidate.Include.Replace('/', Path.DirectorySeparatorChar));
			try
			{
				if (!File.Exists(path))
					continue;
				var text = File.ReadAllText(path);
				if ((!string.IsNullOrEmpty(nsPart) && text.Contains("namespace " + nsPart, StringComparison.Ordinal)) ||
					text.Contains("class " + simple, StringComparison.Ordinal) ||
					text.Contains("Class " + simple, StringComparison.Ordinal))
					return candidate.Item;
			}
			catch
			{
				// best effort
			}
		}
		return candidates[0].Item;
	}

	private static TypeDef? FindType(ModuleDef module, string typeFullName)
	{
		foreach (var type in module.GetTypes())
		{
			var full = GetReflectionFullName(type);
			if (string.Equals(full, typeFullName, StringComparison.Ordinal) ||
				string.Equals(type.FullName.Replace('/', '+'), typeFullName, StringComparison.Ordinal))
				return type;
		}
		return null;
	}

	private static string GetReflectionFullName(TypeDef type)
	{
		var ns = type.Namespace?.String ?? "";
		return string.IsNullOrEmpty(ns) ? type.Name?.String ?? "" : ns + "." + (type.Name?.String ?? "");
	}

	// ---------------------------------------------------------------------
	// Win32 resources / app.config
	// ---------------------------------------------------------------------

	private static void ExtractWin32Resources(LoadedAssembly assembly, ModuleDef module, string projectDirectory, XElement root, XNamespace ns,
		ProjectExportOptions options, XDocument xml, List<string> warnings)
	{
		var resources = module.Win32Resources;
		if (resources is not null)
		{
			var manifest = TryExtractWin32(resources, 24, 1);
			if (manifest is { Length: > 0 })
			{
				var path = Path.Combine(projectDirectory, "app.manifest");
				File.WriteAllBytes(path, manifest);
				SetProjectProperty(root, ns, "ApplicationManifest", "app.manifest");
				FindOrAddItem(root, ns, "None", "app.manifest");
			}
			var icon = TryCreateIcon(resources);
			if (icon is { Length: > 0 })
			{
				var iconName = ProjectFilenameCreator.CleanFileName(
					assembly.Assembly?.Name?.String ?? Path.GetFileNameWithoutExtension(assembly.FileName)) + ".ico";
				var path = Path.Combine(projectDirectory, iconName);
				File.WriteAllBytes(path, icon);
				SetProjectProperty(root, ns, "ApplicationIcon", iconName);
			}
			var version = TryExtractWin32(resources, 16, 1);
			if (version is { Length: > 0 })
			{
				var path = Path.Combine(projectDirectory, "version.res");
				File.WriteAllBytes(path, BuildVersionRes(version));
				FindOrAddItem(root, ns, "None", "version.res");
			}
		}
		if (options.DontReferenceStdLib)
			AddNoStdLib(root, ns);
	}

	private static byte[]? TryExtractWin32(Win32Resources resources, int type, int id)
	{
		try
		{
			var dir = resources.Find(new ResourceName(type));
			if (dir is null)
				return null;
			foreach (var nameDir in dir.Directories)
			{
				if (nameDir.Name.Id != id && id != 0)
					continue;
				if (nameDir.Data.Count == 0)
					continue;
				var reader = nameDir.Data[0].CreateReader();
				reader.Position = 0;
				return reader.ReadBytes((int)reader.Length);
			}
			// Manifest may be under any id; accept the first entry.
			foreach (var nameDir in dir.Directories)
			{
				if (nameDir.Data.Count == 0)
					continue;
				var reader = nameDir.Data[0].CreateReader();
				reader.Position = 0;
				return reader.ReadBytes((int)reader.Length);
			}
		}
		catch
		{
			// Ignore malformed Win32 resources.
		}
		return null;
	}

	private static byte[]? TryCreateIcon(Win32Resources resources)
	{
		try
		{
			var groupDirRoot = resources.Find(new ResourceName(14));
			if (groupDirRoot is null || groupDirRoot.Directories.Count == 0)
				return null;
			var groupDir = groupDirRoot.Directories[0];
			if (groupDir.Data.Count == 0)
				return null;
			var iconDirRoot = resources.Find(new ResourceName(3));
			if (iconDirRoot is null)
				return null;
			var reader = groupDir.Data[0].CreateReader();
			reader.Position = 0;
			using var output = new MemoryStream();
			using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
			var reserved = reader.ReadUInt16();
			var type = reader.ReadUInt16();
			var count = reader.ReadUInt16();
			writer.Write(reserved);
			writer.Write(type);
			writer.Write(count);
			var entries = new List<(byte W, byte H, byte Colors, byte Res, ushort Planes, ushort Bits, uint Bytes, ushort Id)>();
			for (var i = 0; i < count; i++)
			{
				entries.Add((reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), reader.ReadByte(),
					reader.ReadUInt16(), reader.ReadUInt16(), reader.ReadUInt32(), reader.ReadUInt16()));
			}
			var offset = 6u + count * 16u;
			foreach (var e in entries)
			{
				writer.Write(e.W);
				writer.Write(e.H);
				writer.Write(e.Colors);
				writer.Write(e.Res);
				writer.Write(e.Planes);
				writer.Write(e.Bits);
				writer.Write(e.Bytes);
				writer.Write(offset);
				offset += e.Bytes;
			}
			foreach (var e in entries)
			{
				var dataDir = iconDirRoot.Directories.FirstOrDefault(d => d.Name.Id == e.Id);
				if (dataDir is null || dataDir.Data.Count == 0)
					return null;
				var r = dataDir.Data[0].CreateReader();
				r.Position = 0;
				var bytes = r.ReadBytes((int)Math.Min(r.Length, e.Bytes));
				if (bytes.Length < e.Bytes)
					return null;
				writer.Write(bytes, 0, (int)e.Bytes);
			}
			writer.Flush();
			return output.ToArray();
		}
		catch
		{
			return null;
		}
	}

	private static byte[] BuildVersionRes(byte[] versionData)
	{
		// Win32 .res RESOURCEHEADER for ordinal type RT_VERSION (16), ordinal name 1, language 0,
		// followed by the raw VS_VERSIONINFO bytes and DWORD padding.
		const uint HeaderSize = 32;
		const ushort MoveablePreload = 0x0030;
		using var output = new MemoryStream();
		using (var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true))
		{
			writer.Write((uint)versionData.Length);
			writer.Write(HeaderSize);
			writer.Write((ushort)0xFFFF);
			writer.Write((ushort)16);
			writer.Write((ushort)0xFFFF);
			writer.Write((ushort)1);
			writer.Write((uint)0);
			writer.Write(MoveablePreload);
			writer.Write((ushort)0);
			writer.Write((uint)0);
			writer.Write((uint)0);
			writer.Write(versionData);
			while (output.Position % 4 != 0)
				writer.Write((byte)0);
		}
		return output.ToArray();
	}

	private static void SetProjectProperty(XElement root, XNamespace ns, string name, string value)
	{
		var pg = root.Elements(ns + "PropertyGroup").FirstOrDefault();
		if (pg is null)
		{
			pg = new XElement(ns + "PropertyGroup");
			root.AddFirst(pg);
		}
		var el = root.Elements(ns + "PropertyGroup").SelectMany(g => g.Elements(ns + name)).FirstOrDefault();
		if (el is null)
			pg.Add(new XElement(ns + name, value));
		else
			el.Value = value;
	}

	private static void CopyAppConfig(LoadedAssembly assembly, ModuleDef module, string projectDirectory, XElement root, XNamespace ns, XDocument xml)
	{
		var modulePath = module == assembly.Module ? assembly.Path : assembly.GetModulePath(module);
		var configPath = modulePath + ".config";
		if (!File.Exists(configPath))
			return;
		try
		{
			File.Copy(configPath, Path.Combine(projectDirectory, "app.config"), overwrite: true);
			FindOrAddItem(root, ns, "None", "app.config");
		}
		catch
		{
			// best effort
		}
	}

	// ---------------------------------------------------------------------
	// Settings.settings
	// ---------------------------------------------------------------------

	private static void WriteSettingsFile(string path, TypeDef type, List<string> warnings)
	{
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			var settings = new XmlWriterSettings
			{
				Encoding = new UTF8Encoding(false),
				Indent = true,
			};
			using var writer = XmlWriter.Create(path, settings);
			writer.WriteStartDocument();
			writer.WriteStartElement("SettingsFile", "http://schemas.microsoft.com/VisualStudio/2004/01/settings");
			writer.WriteAttributeString("CurrentProfile", "(Default)");
			writer.WriteAttributeString("GeneratedClassNamespace", type.Namespace?.String ?? "");
			writer.WriteAttributeString("GeneratedClassName", type.Name?.String ?? "");
			writer.WriteStartElement("Profiles");
			writer.WriteEndElement();
			writer.WriteStartElement("Settings");
			foreach (var prop in type.Properties)
			{
				var defaultValue = GetDefaultSettingValue(prop, out var hasUser, out var hasApp, out var roaming, out var description, out var provider);
				if (defaultValue is null || (!hasUser && !hasApp))
					continue;
				writer.WriteStartElement("Setting");
				writer.WriteAttributeString("Name", prop.Name?.String ?? "");
				if (!string.IsNullOrEmpty(description))
					writer.WriteAttributeString("Description", description);
				if (!string.IsNullOrEmpty(provider))
					writer.WriteAttributeString("Provider", provider);
				if (roaming)
					writer.WriteAttributeString("Roaming", "true");
				writer.WriteAttributeString("Type", prop.PropertySig?.GetRetType().RemovePinnedAndModifiers().FullName ?? "System.String");
				writer.WriteAttributeString("Scope", hasUser ? "User" : "Application");
				writer.WriteStartElement("Value");
				writer.WriteAttributeString("Profile", "(Default)");
				writer.WriteString(defaultValue);
				writer.WriteEndElement();
				writer.WriteEndElement();
			}
			writer.WriteEndElement();
			writer.WriteEndElement();
			writer.WriteEndDocument();
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			warnings.Add($"Could not write settings file '{Path.GetFileName(path)}': {ex.Message}");
		}
	}

	private static string? GetDefaultSettingValue(PropertyDef prop, out bool hasUser, out bool hasApp, out bool roaming, out string? description, out string? provider)
	{
		hasUser = prop.CustomAttributes.IsDefined("System.Configuration.UserScopedSettingAttribute");
		hasApp = prop.CustomAttributes.IsDefined("System.Configuration.ApplicationScopedSettingAttribute");
		roaming = false;
		description = null;
		provider = null;
		var ca = prop.CustomAttributes.Find("System.Configuration.DefaultSettingValueAttribute");
		if (ca is null || ca.ConstructorArguments.Count != 1)
			return null;
		var arg = ca.ConstructorArguments[0];
		var value = arg.Value as UTF8String ?? arg.Value as string;
		if (value is null)
			return null;
		ca = prop.CustomAttributes.Find("System.Configuration.SettingsDescriptionAttribute");
		if (ca?.ConstructorArguments.Count == 1)
			description = ca.ConstructorArguments[0].Value as UTF8String ?? ca.ConstructorArguments[0].Value as string;
		ca = prop.CustomAttributes.Find("System.Configuration.SettingsProviderAttribute");
		if (ca?.ConstructorArguments.Count == 1)
		{
			var pv = ca.ConstructorArguments[0].Value;
			if (pv is UTF8String us) provider = us.String;
			else if (pv is string s) provider = s;
			else if (pv is TypeDefOrRefSig sig) provider = sig.TypeDefOrRef?.FullName;
		}
		ca = prop.CustomAttributes.Find("System.Configuration.SettingsManageabilityAttribute");
		if (ca?.ConstructorArguments.Count == 1 && ca.ConstructorArguments[0].Value is int m && (m & 1) != 0)
			roaming = true;
		return value;
	}

	// ---------------------------------------------------------------------
	// Visual Basic conversion
	// ---------------------------------------------------------------------

	private static void ConvertProjectToVisualBasic(LoadedAssembly assembly, ModuleDef module, string projectDirectory, string projectFile, ProjectExportOptions options, List<string> warnings, CancellationToken cancellationToken)
	{
		var sourceFiles = Directory.EnumerateFiles(projectDirectory, "*.cs", SearchOption.AllDirectories)
			.OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
			.ToList();
		var sourceSet = new HashSet<string>(sourceFiles, StringComparer.OrdinalIgnoreCase);
		var decompiler = new DecompilerService();
		DecompilerService.CopyPreferences(options.Preferences ?? new DecompilerPreferences(), decompiler.Preferences);
		// Visual Basic has no async-iterator language syntax; match dnSpy's baseline behavior by
		// emitting the actual state machine so the generated project compiles.
		decompiler.Preferences.AsyncEnumerator = false;

		// Convert every source in memory first. A failed conversion must not delete the C# source
		// or leave a placeholder .vb file behind; only commit once all files succeeded.
		var pendingWrites = new List<(string Path, string Text)>();
		var pendingDeletes = new List<string>();
		var failures = new List<string>();
		foreach (var source in sourceFiles)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var fileName = Path.GetFileName(source);
			if (fileName.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase))
			{
				var mainCandidate = source[..^".Designer.cs".Length] + ".cs";
				if (sourceSet.Contains(mainCandidate))
					continue; // converted together with its main source below
			}
			try
			{
				var text = File.ReadAllText(source);
				string? vbText;
				if (fileName.Equals("AssemblyInfo.cs", StringComparison.OrdinalIgnoreCase))
				{
					vbText = decompiler.DecompileAssemblyAttributesVisualBasic(assembly, module, cancellationToken);
					if (string.IsNullOrWhiteSpace(vbText))
						vbText = "' Assembly attributes" + Environment.NewLine;
				}
				else
				{
					var type = FindTopLevelTypeInCSharpSource(module, text);
					if (type is null)
						throw new InvalidOperationException("type declaration was not found");
					var result = decompiler.Decompile(assembly, unchecked((int)type.MDToken.Raw), DecompilerLanguage.VisualBasic, type.Module, cancellationToken);
					if (!result.Success)
						throw new InvalidOperationException(result.Error ?? "Visual Basic decompilation failed.");
					vbText = result.Text;
					if (fileName.EndsWith(".xaml.cs", StringComparison.OrdinalIgnoreCase))
					{
						if (DesignerFileSplitter.TrySplitXamlVb(vbText, type, out var mainText, out var xamlError))
							vbText = mainText;
						else if (!string.IsNullOrEmpty(xamlError))
							throw new InvalidOperationException($"Could not split XAML designer source '{fileName}': {xamlError}");
					}
					else if (!fileName.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase))
					{
						var designerCs = Path.Combine(Path.GetDirectoryName(source) ?? projectDirectory, Path.GetFileNameWithoutExtension(source) + ".Designer.cs");
						if (sourceSet.Contains(designerCs))
						{
							if (!TrySplitDesignerVb(vbText, type, out var mainVb, out var designerVb, out var splitError))
								throw new InvalidOperationException(string.IsNullOrEmpty(splitError)
									? $"Could not split designer source '{fileName}'."
									: $"Could not split designer source '{fileName}': {splitError}");
							if (string.IsNullOrEmpty(designerVb))
								throw new InvalidOperationException($"Could not split designer source '{fileName}': the designer source was empty.");
							vbText = mainVb;
							pendingWrites.Add((Path.ChangeExtension(designerCs, ".vb"), designerVb));
							pendingDeletes.Add(designerCs);
						}
					}
				}
				if (string.IsNullOrEmpty(vbText))
					throw new InvalidOperationException("Visual Basic decompilation produced no source.");
				pendingWrites.Add((Path.ChangeExtension(source, ".vb"), vbText));
				pendingDeletes.Add(source);
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
			{
				failures.Add($"Could not decompile '{fileName}' to Visual Basic: {ex.Message}");
			}
		}
		if (failures.Count > 0)
			throw new InvalidOperationException("Visual Basic export failed: " + string.Join("; ", failures));

		var newProjectFile = Path.ChangeExtension(projectFile, ".vbproj");
		var xml = XDocument.Load(projectFile, LoadOptions.None);
		var root = xml.Root ?? throw new InvalidOperationException($"Project file '{projectFile}' has no root element.");
		{
			var ns = root.Name.Namespace;
			foreach (var item in root.Elements(ns + "ItemGroup").SelectMany(g => g.Elements()).ToList())
			{
				var include = item.Attribute("Include")?.Value;
				if (string.IsNullOrEmpty(include))
					continue;
				if (include.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
					item.SetAttributeValue("Include", Path.ChangeExtension(include, ".vb"));
				foreach (var meta in item.Elements())
				{
					var value = meta.Value;
					if (!string.IsNullOrEmpty(value) && value.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
						meta.Value = Path.ChangeExtension(value, ".vb");
				}
			}
			foreach (var import in root.Elements(ns + "Import"))
			{
				if (import.Attribute("Project")?.Value?.Contains("Microsoft.CSharp.targets", StringComparison.OrdinalIgnoreCase) == true)
					import.SetAttributeValue("Project", "$(MSBuildToolsPath)\\Microsoft.VisualBasic.targets");
			}
			foreach (var prop in root.Elements(ns + "PropertyGroup").SelectMany(g => g.Elements()).ToList())
			{
				if (prop.Name.LocalName is "LangVersion" or "Nullable" or "AllowUnsafeBlocks" or "CheckForOverflowUnderflow")
					prop.Remove();
			}
			var pg = root.Elements(ns + "PropertyGroup").FirstOrDefault();
			if (pg is not null)
			{
				if (!root.Elements(ns + "PropertyGroup").SelectMany(g => g.Elements(ns + "OptionStrict")).Any())
					pg.Add(new XElement(ns + "OptionStrict", "On"));
				if (!root.Elements(ns + "PropertyGroup").SelectMany(g => g.Elements(ns + "OptionExplicit")).Any())
					pg.Add(new XElement(ns + "OptionExplicit", "On"));
				if (!root.Elements(ns + "PropertyGroup").SelectMany(g => g.Elements(ns + "OptionCompare")).Any())
					pg.Add(new XElement(ns + "OptionCompare", "Binary"));
				if (!root.Elements(ns + "PropertyGroup").SelectMany(g => g.Elements(ns + "OptionInfer")).Any())
					pg.Add(new XElement(ns + "OptionInfer", "On"));
			}
		}

		byte[] projectBytes;
		using (var projectStream = new MemoryStream())
		{
			xml.Save(projectStream);
			projectBytes = projectStream.ToArray();
		}

		// Commit the converted files and project only after every file converted cleanly.
		foreach (var (path, text) in pendingWrites)
		{
			var dir = Path.GetDirectoryName(path);
			if (!string.IsNullOrEmpty(dir))
				Directory.CreateDirectory(dir);
			File.WriteAllText(path, text, new UTF8Encoding(false));
		}
		foreach (var source in pendingDeletes)
		{
			if (File.Exists(source))
				File.Delete(source);
		}
		File.WriteAllBytes(newProjectFile, projectBytes);
		if (File.Exists(projectFile) && !string.Equals(projectFile, newProjectFile, StringComparison.OrdinalIgnoreCase))
			File.Delete(projectFile);
	}

	private static TypeDef? FindTopLevelTypeInCSharpSource(ModuleDef module, string csharpSource)
	{
		try
		{
			var root = (Microsoft.CodeAnalysis.CSharp.Syntax.CompilationUnitSyntax)Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree
				.ParseText(csharpSource, new Microsoft.CodeAnalysis.CSharp.CSharpParseOptions(Microsoft.CodeAnalysis.CSharp.LanguageVersion.Latest))
				.GetRoot();
			foreach (var decl in root.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.BaseTypeDeclarationSyntax>())
			{
				if (decl.Parent is Microsoft.CodeAnalysis.CSharp.Syntax.TypeDeclarationSyntax)
					continue;
				var nsParts = new List<string>();
				for (var node = decl.Parent; node is not null; node = node.Parent)
				{
					if (node is Microsoft.CodeAnalysis.CSharp.Syntax.BaseNamespaceDeclarationSyntax nsDecl)
						nsParts.Add(nsDecl.Name.ToString().Replace("@", string.Empty));
				}
				nsParts.Reverse();
				var ns = string.Join(".", nsParts);
				var name = decl.Identifier.ValueText;
				var arity = (decl as Microsoft.CodeAnalysis.CSharp.Syntax.TypeDeclarationSyntax)?.TypeParameterList?.Parameters.Count ?? 0;
				var metadataName = arity > 0 ? name + "`" + arity : name;
				var type = module.GetTypes().FirstOrDefault(t =>
					t.DeclaringType is null &&
					string.Equals(t.Namespace?.String ?? string.Empty, ns, StringComparison.Ordinal) &&
					string.Equals(t.Name?.String, metadataName, StringComparison.Ordinal));
				if (type is not null)
					return type;
			}
			foreach (var decl in root.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.DelegateDeclarationSyntax>())
			{
				if (decl.Parent is Microsoft.CodeAnalysis.CSharp.Syntax.TypeDeclarationSyntax)
					continue;
				var nsParts = new List<string>();
				for (var node = decl.Parent; node is not null; node = node.Parent)
				{
					if (node is Microsoft.CodeAnalysis.CSharp.Syntax.BaseNamespaceDeclarationSyntax nsDecl)
						nsParts.Add(nsDecl.Name.ToString().Replace("@", string.Empty));
				}
				nsParts.Reverse();
				var ns = string.Join(".", nsParts);
				var name = decl.Identifier.ValueText;
				var arity = decl.TypeParameterList?.Parameters.Count ?? 0;
				var metadataName = arity > 0 ? name + "`" + arity : name;
				var type = module.GetTypes().FirstOrDefault(t =>
					t.DeclaringType is null &&
					string.Equals(t.Namespace?.String ?? string.Empty, ns, StringComparison.Ordinal) &&
					string.Equals(t.Name?.String, metadataName, StringComparison.Ordinal));
				if (type is not null)
					return type;
			}
		}
		catch
		{
			// Fall through to null; caller reports a warning.
		}
		return null;
	}

	private static bool TrySplitDesignerVb(string vbText, TypeDef type, out string mainVb, out string designerVb, out string? error)
	{
		mainVb = vbText;
		designerVb = string.Empty;
		error = null;
		if (ProjectResourceNameCreator.IsWinForm(type))
			return DesignerFileSplitter.TrySplitWinFormsVb(vbText, type, out mainVb, out designerVb, out error);
		if (type.BaseType?.FullName == "System.Configuration.ApplicationSettingsBase")
			return DesignerFileSplitter.TrySplitSettingsVb(vbText, type, out mainVb, out designerVb, out error);
		if (DesignerFileSplitter.TrySplitWinFormsVb(vbText, type, out mainVb, out designerVb, out error))
			return true;
		if (DesignerFileSplitter.TrySplitSettingsVb(vbText, type, out mainVb, out designerVb, out error))
			return true;
		return false;
	}

	/// <summary>Rewrites a Visual Studio solution's project type GUIDs for VB projects.</summary>
	public static void UpdateSolutionForLanguage(string solutionPath, IReadOnlyList<ExportedModuleProject> modules)
	{
		if (!File.Exists(solutionPath) || Path.GetExtension(solutionPath).Equals(".slnx", StringComparison.OrdinalIgnoreCase))
			return;
		var text = File.ReadAllText(solutionPath);
		foreach (var module in modules.Where(m => m.Language == ProjectExportLanguage.VisualBasic))
		{
			var projectFileName = Path.GetFileName(module.ProjectFile);
			var lines = text.Split('\n');
			for (var i = 0; i < lines.Length; i++)
			{
				if (lines[i].Contains(projectFileName, StringComparison.OrdinalIgnoreCase) && lines[i].Contains(CSharpProjectTypeGuid, StringComparison.OrdinalIgnoreCase))
					lines[i] = lines[i].Replace(CSharpProjectTypeGuid, VisualBasicProjectTypeGuid, StringComparison.OrdinalIgnoreCase);
			}
			text = string.Join('\n', lines);
		}
		File.WriteAllText(solutionPath, text, new UTF8Encoding(false));
	}
}
