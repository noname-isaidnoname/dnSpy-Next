using System.Text.RegularExpressions;
using dnlib.DotNet;
using DnSpy.Core;
using DnSpy.Extensions;
using DnSpy.Extension.BamlDecompiler.Baml;

namespace DnSpy.Extension.BamlDecompiler;

/// <summary>
/// Native BAML decompiler extension. Parses WPF BAML streams embedded in .baml resources
/// or .g.resources / .resources bundles and emits readable XAML, without depending on
/// System.Xaml or WPF.
/// </summary>
public sealed partial class BamlDecompilerExtension : IBamlDecompilerExtension
{
	public string Id => "DnSpy.BamlDecompiler";
	public string Name => "BAML Decompiler";
	public string Version => ProductInfo.Version;
	public string Description => "Decompiles WPF BAML streams embedded in .baml resources and .resources/.g.resources bundles into XAML.";
	public string Category => "Decompilation";

	/// <summary>Current decompilation options (mirrors baseline BamlSettings).</summary>
	public BamlDecompilationOptions Options { get; set; } = new();

	public void Initialize(IExtensionHost host)
	{
		host.RegisterFeature(new ExtensionFeature(
			"baml-parsing",
			"BAML parsing",
			"Parses WPF BAML binary streams (records, type/property/string tables, deferred content and resource keys).",
			"Decompilation"));
		host.RegisterFeature(new ExtensionFeature(
			"baml-xaml-output",
			"XAML output",
			"Converts BAML elements, properties, markup extensions, styles, templates and resources into readable XAML.",
			"Decompilation"));
		host.RegisterFeature(new ExtensionFeature(
			"baml-resource-bundles",
			"Resource bundles",
			"Discovers and extracts .baml entries from .g.resources and .resources resource bundles.",
			"Decompilation"));
		host.Log("BAML decompiler extension initialized: BAML parsing, XAML output and resource bundles registered.", ExtensionLogLevel.Info);
	}

	public bool IsBamlResource(LoadedAssembly assembly, string resourceName, out string? entryName) =>
		IsBamlResourceInModule(assembly, null, resourceName, out entryName);

	public bool IsBamlResourceInModule(LoadedAssembly assembly, ModuleDef? module, string resourceName, out string? entryName)
	{
		entryName = null;
		if (assembly is null || string.IsNullOrEmpty(resourceName))
			return false;

		var resource = FindResource(assembly, resourceName, module);
		if (resource is not EmbeddedResource embedded)
			return false;

		var name = resource.Name?.String ?? resourceName;
		if (name.EndsWith(".baml", StringComparison.OrdinalIgnoreCase)) {
			entryName = name;
			return true;
		}

		if (!name.EndsWith(".resources", StringComparison.OrdinalIgnoreCase))
			return false;

		byte[] data;
		try {
			data = embedded.CreateReader().ToArray();
		}
		catch {
			return false;
		}

		var entries = BamlResourceBundle.ListBamlEntries(data);
		if (entries.Count == 0)
			return false;
		entryName = entries[0];
		return true;
	}

	public IReadOnlyList<string> ListBamlEntries(LoadedAssembly assembly, string resourceName) =>
		ListBamlEntriesInModule(assembly, null, resourceName);

	public IReadOnlyList<string> ListBamlEntriesInModule(LoadedAssembly assembly, ModuleDef? module, string resourceName)
	{
		if (assembly is null || string.IsNullOrEmpty(resourceName))
			return Array.Empty<string>();

		var resource = FindResource(assembly, resourceName, module);
		if (resource is not EmbeddedResource embedded)
			return Array.Empty<string>();

		var name = resource.Name?.String ?? resourceName;
		if (name.EndsWith(".baml", StringComparison.OrdinalIgnoreCase))
			return new[] { name };

		if (!name.EndsWith(".resources", StringComparison.OrdinalIgnoreCase))
			return Array.Empty<string>();

		try {
			var data = embedded.CreateReader().ToArray();
			return BamlResourceBundle.ListBamlEntries(data);
		}
		catch {
			return Array.Empty<string>();
		}
	}

	public BamlDecompileResult Decompile(LoadedAssembly assembly, string resourceName, string? entryName = null, CancellationToken cancellationToken = default) =>
		DecompileInModule(assembly, null, resourceName, entryName, Options, cancellationToken);

	public BamlDecompileResult Decompile(LoadedAssembly assembly, string resourceName, string? entryName, BamlDecompilationOptions options, CancellationToken cancellationToken = default) =>
		DecompileInModule(assembly, null, resourceName, entryName, options, cancellationToken);

	public BamlDecompileResult DecompileInModule(LoadedAssembly assembly, ModuleDef? module, string resourceName, string? entryName, BamlDecompilationOptions options, CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		options ??= Options;
		if (assembly is null)
			return new BamlDecompileResult(false, null, "No assembly was provided.", entryName, Array.Empty<string>());
		if (string.IsNullOrEmpty(resourceName))
			return new BamlDecompileResult(false, null, "No resource name was provided.", entryName, Array.Empty<string>());

		var resource = FindResource(assembly, resourceName, module);
		if (resource is null)
			return new BamlDecompileResult(false, null, $"Resource '{resourceName}' was not found in assembly '{assembly.Name}'.", entryName, Array.Empty<string>());
		if (resource is not EmbeddedResource embedded)
			return new BamlDecompileResult(false, null, $"Resource '{resourceName}' is not an embedded resource.", entryName, Array.Empty<string>());

		byte[] resourceBytes;
		try {
			resourceBytes = embedded.CreateReader().ToArray();
		}
		catch (Exception ex) {
			return new BamlDecompileResult(false, null, $"Could not read resource '{resourceName}': {ex.Message}", entryName, Array.Empty<string>());
		}

		var name = resource.Name?.String ?? resourceName;
		if (name.EndsWith(".baml", StringComparison.OrdinalIgnoreCase)) {
			if (entryName is not null &&
				!string.Equals(entryName, name, StringComparison.OrdinalIgnoreCase) &&
				!name.EndsWith("/" + entryName, StringComparison.OrdinalIgnoreCase) &&
				!string.Equals(Path.GetFileName(name), entryName, StringComparison.OrdinalIgnoreCase)) {
				return new BamlDecompileResult(false, null, $"BAML entry '{entryName}' was not found; the resource itself is '{name}'.", name, Array.Empty<string>());
			}
			return DecompileBytesCore(resourceBytes, assembly, module, name, options, cancellationToken);
		}

		if (!name.EndsWith(".resources", StringComparison.OrdinalIgnoreCase)) {
			return new BamlDecompileResult(false, null, $"Resource '{name}' is neither a .baml resource nor a .resources bundle.", entryName, Array.Empty<string>());
		}

		var entries = BamlResourceBundle.ListBamlEntries(resourceBytes);
		if (entries.Count == 0)
			return new BamlDecompileResult(false, null, $"Resource bundle '{name}' contains no .baml entries.", entryName, Array.Empty<string>());

		string actualEntry;
		if (entryName is null) {
			actualEntry = entries[0];
		}
		else {
			actualEntry = entries.FirstOrDefault(e => string.Equals(e, entryName, StringComparison.Ordinal))
				?? entries.FirstOrDefault(e => string.Equals(e, entryName, StringComparison.OrdinalIgnoreCase))
				?? "";
			if (actualEntry.Length == 0)
				return new BamlDecompileResult(false, null, $"BAML entry '{entryName}' was not found in resource bundle '{name}'.", entryName, Array.Empty<string>());
		}

		if (!BamlResourceBundle.TryGetEntry(resourceBytes, actualEntry, out var bamlBytes, out var error))
			return new BamlDecompileResult(false, null, error ?? $"Could not extract BAML entry '{actualEntry}'.", actualEntry, Array.Empty<string>());

		return DecompileBytesCore(bamlBytes, assembly, module, actualEntry, options, cancellationToken);
	}

	public BamlDecompileResult DecompileBytes(byte[] bamlBytes, LoadedAssembly? assembly, CancellationToken cancellationToken = default) =>
		DecompileBytesCore(bamlBytes, assembly, null, null, Options, cancellationToken);

	public BamlDecompileResult DecompileBytes(byte[] bamlBytes, LoadedAssembly? assembly, BamlDecompilationOptions options, CancellationToken cancellationToken = default) =>
		DecompileBytesCore(bamlBytes, assembly, null, null, options ?? Options, cancellationToken);

	public BamlDecompileResult DecompileBytesForModule(byte[] bamlBytes, LoadedAssembly? assembly, ModuleDef? module, CancellationToken cancellationToken = default) =>
		DecompileBytesCore(bamlBytes, assembly, module, null, Options, cancellationToken);

	public BamlDecompileResult DecompileBytesForModule(byte[] bamlBytes, LoadedAssembly? assembly, ModuleDef? module, BamlDecompilationOptions options, CancellationToken cancellationToken = default) =>
		DecompileBytesCore(bamlBytes, assembly, module, null, options ?? Options, cancellationToken);

	/// <summary>Disassembles BAML bytes to a readable record listing.</summary>
	public BamlDecompileResult DisassembleBytes(byte[] bamlBytes, CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (bamlBytes is null || bamlBytes.Length == 0)
			return new BamlDecompileResult(false, null, "BAML data is empty.", null, Array.Empty<string>());
		try {
			using var stream = new MemoryStream(bamlBytes, writable: false);
			if (stream.Length < 28)
				return new BamlDecompileResult(false, null, "BAML data is truncated: header is incomplete.", null, Array.Empty<string>());
			if (!BamlReader.IsBamlHeader(stream))
				return new BamlDecompileResult(false, null, "Invalid BAML header: missing MSBAML signature.", null, Array.Empty<string>());
			var document = BamlReader.ReadDocument(stream, cancellationToken);
			return new BamlDecompileResult(true, BamlDisassembler.Disassemble(document), null, null, Array.Empty<string>());
		}
		catch (OperationCanceledException) {
			throw;
		}
		catch (Exception ex) {
			return new BamlDecompileResult(false, null, $"Malformed or unsupported BAML: {ex.Message}", null, Array.Empty<string>());
		}
	}

	/// <summary>Decompiles the root x:Class type name from BAML bytes, or null when unknown.</summary>
	public string? DecompileTypeName(byte[] bamlBytes, LoadedAssembly? assembly = null, CancellationToken cancellationToken = default)
	{
		if (bamlBytes is null || bamlBytes.Length == 0)
			return null;
		try {
			using var stream = new MemoryStream(bamlBytes, writable: false);
			if (stream.Length < 28 || !BamlReader.IsBamlHeader(stream))
				return null;
			stream.Position = 0;
			var document = BamlReader.ReadDocument(stream, cancellationToken);
			var types = new BamlTypeSystem(document, assembly?.Module);
			var root = types.GetRootTypeName(document);
			if (!string.IsNullOrWhiteSpace(root))
				return root;
			var converter = new BamlToXaml(document, assembly?.Module, cancellationToken) { EmitErrorComments = false };
			var xaml = XamlOutputFormatter.Serialize(converter.Convert(), new BamlDecompilationOptions());
			return ExtractXClass(xaml);
		}
		catch {
			return null;
		}
	}

	/// <summary>Extracts an individual BAML entry from a .baml resource or .resources bundle.</summary>
	public bool TryGetBamlEntryBytes(LoadedAssembly assembly, string resourceName, string? entryName, out byte[] bytes, out string? error) =>
		TryGetBamlEntryBytesInModule(assembly, null, resourceName, entryName, out bytes, out error);

	public bool TryGetBamlEntryBytesInModule(LoadedAssembly assembly, ModuleDef? module, string resourceName, string? entryName, out byte[] bytes, out string? error)
	{
		bytes = Array.Empty<byte>();
		error = null;
		if (assembly is null || string.IsNullOrEmpty(resourceName)) {
			error = "No assembly or resource name was provided.";
			return false;
		}
		var resource = FindResource(assembly, resourceName, module);
		if (resource is not EmbeddedResource embedded) {
			error = $"Resource '{resourceName}' was not found or is not embedded.";
			return false;
		}
		var data = embedded.CreateReader().ToArray();
		var name = resource.Name?.String ?? resourceName;
		if (name.EndsWith(".baml", StringComparison.OrdinalIgnoreCase)) {
			bytes = data;
			return true;
		}
		if (!name.EndsWith(".resources", StringComparison.OrdinalIgnoreCase)) {
			error = $"Resource '{name}' is not a BAML resource or .resources bundle.";
			return false;
		}
		var entries = BamlResourceBundle.ListBamlEntries(data);
		var actual = entryName is null ? entries.FirstOrDefault() :
			entries.FirstOrDefault(e => string.Equals(e, entryName, StringComparison.Ordinal)) ??
			entries.FirstOrDefault(e => string.Equals(e, entryName, StringComparison.OrdinalIgnoreCase));
		if (string.IsNullOrEmpty(actual)) {
			error = entryName is null ? $"Resource bundle '{name}' contains no .baml entries." : $"BAML entry '{entryName}' was not found in '{name}'.";
			return false;
		}
		if (!BamlResourceBundle.TryGetEntry(data, actual, out bytes, out var extractError)) {
			error = extractError ?? $"Could not extract BAML entry '{actual}'.";
			return false;
		}
		return true;
	}

	static string? ExtractXClass(string? xaml)
	{
		if (string.IsNullOrEmpty(xaml))
			return null;
		var match = Regex.Match(xaml, @"x:Class\s*=\s*""([^""]+)""", RegexOptions.CultureInvariant);
		return match.Success ? match.Groups[1].Value : null;
	}

	BamlDecompileResult DecompileBytesCore(byte[] bamlBytes, LoadedAssembly? assembly, ModuleDef? targetModule, string? entryName, BamlDecompilationOptions options, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		options ??= Options;
		if (bamlBytes is null || bamlBytes.Length == 0)
			return new BamlDecompileResult(false, null, "BAML data is empty.", entryName, Array.Empty<string>());

		try {
			using var stream = new MemoryStream(bamlBytes, writable: false);
			if (stream.Length < 28)
				return new BamlDecompileResult(false, null, "BAML data is truncated: header is incomplete.", entryName, Array.Empty<string>());
			if (!BamlReader.IsBamlHeader(stream))
				return new BamlDecompileResult(false, null, "Invalid BAML header: missing MSBAML signature.", entryName, Array.Empty<string>());

			ModuleDef? module = targetModule ?? assembly?.Module;
			var document = BamlReader.ReadDocument(stream, cancellationToken);
			if (options.DisassembleBaml) {
				var listing = BamlDisassembler.Disassemble(document);
				var disasmTypeName = new BamlTypeSystem(document, module).GetRootTypeName(document);
				return new BamlDecompileResult(true, listing, null, entryName, Array.Empty<string>()) {
					TypeName = disasmTypeName,
					ReferencedAssemblies = new BamlTypeSystem(document, module).GetReferencedAssemblyNames().ToArray(),
				};
			}
			var converter = new BamlToXaml(document, module, cancellationToken) { EmitErrorComments = options.EmitErrorComments };
			var root = converter.Convert();
			var xaml = XamlOutputFormatter.Serialize(root, options);
			var typeName = converter.RootTypeName ?? ExtractXClass(xaml);
			if (string.IsNullOrEmpty(typeName))
				typeName = new BamlTypeSystem(document, module).GetRootTypeName(document);
			var refs = converter.ReferencedAssemblies.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
			return new BamlDecompileResult(true, xaml, null, entryName, converter.Warnings.ToArray()) {
				TypeName = string.IsNullOrEmpty(typeName) ? null : typeName,
				ReferencedAssemblies = refs,
			};
		}
		catch (OperationCanceledException) {
			throw;
		}
		catch (EndOfStreamException) {
			return new BamlDecompileResult(false, null, "Truncated or malformed BAML: unexpected end of data.", entryName, Array.Empty<string>());
		}
		catch (NotSupportedException ex) {
			return new BamlDecompileResult(false, null, $"Unsupported BAML: {ex.Message}", entryName, Array.Empty<string>());
		}
		catch (InvalidDataException ex) {
			return new BamlDecompileResult(false, null, $"Malformed BAML: {ex.Message}", entryName, Array.Empty<string>());
		}
		catch (Exception ex) {
			return new BamlDecompileResult(false, null, $"Malformed or unsupported BAML: {ex.Message}", entryName, Array.Empty<string>());
		}
	}

	static Resource? FindResource(LoadedAssembly assembly, string resourceName, ModuleDef? preferredModule = null)
	{
		var modules = new List<ModuleDef>();
		if (preferredModule is not null)
			modules.Add(preferredModule);
		foreach (var m in assembly.Modules) {
			if (!ReferenceEquals(m, preferredModule))
				modules.Add(m);
		}
		foreach (var module in modules) {
			foreach (var resource in module.Resources) {
				if (string.Equals(resource.Name?.String, resourceName, StringComparison.Ordinal))
					return resource;
			}
		}
		foreach (var module in modules) {
			foreach (var resource in module.Resources) {
				if (string.Equals(resource.Name?.String, resourceName, StringComparison.OrdinalIgnoreCase))
					return resource;
			}
		}
		// Allow callers to pass the resource leaf name if it uniquely identifies one resource.
		Resource? match = null;
		foreach (var module in modules) {
			foreach (var resource in module.Resources) {
				var fullName = resource.Name?.String;
				if (string.IsNullOrEmpty(fullName))
					continue;
				if (fullName.EndsWith("/" + resourceName, StringComparison.OrdinalIgnoreCase) ||
					string.Equals(Path.GetFileName(fullName), resourceName, StringComparison.OrdinalIgnoreCase)) {
					if (match is not null)
						return null;
					match = resource;
				}
			}
		}
		return match;
	}
}
