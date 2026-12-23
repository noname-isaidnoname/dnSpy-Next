/*
	Portions derived from dnSpy.BamlDecompiler (Copyright (c) 2015 Ki, MIT License).
	Adapted for DnSpy.Extension.BamlDecompiler without WPF/System.Xaml dependencies.
*/

using System;
using System.Collections.Generic;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using dnlib.DotNet;
using DnSpy.Extension.BamlDecompiler.Baml;
using DnSpy.Extension.BamlDecompiler.Xaml;

namespace DnSpy.Extension.BamlDecompiler.Baml;

sealed class XamlTypeInfo
{
	public string AssemblyFullName { get; set; } = "";
	public string AssemblyShortName { get; set; } = "";
	public string ClrNamespace { get; set; } = "";
	public string[] DeclaringTypeNames { get; set; } = Array.Empty<string>();
	public string Name { get; set; } = "";
	public string FullReflectionName { get; set; } = "";
	public string? XmlNamespace { get; set; }
	public bool IsKnown { get; set; }

	public string MarkupEncodedName
	{
		get
		{
			var sb = new StringBuilder();
			for (int i = 0; i < DeclaringTypeNames.Length; i++) {
				sb.Append(XmlConvert.EncodeLocalName(DeclaringTypeNames[i]));
				sb.Append('+');
			}
			sb.Append(XmlConvert.EncodeLocalName(Name));
			return sb.ToString();
		}
	}

	public string ElementLocalName
	{
		get
		{
			var sb = new StringBuilder();
			for (int i = 0; i < DeclaringTypeNames.Length; i++) {
				sb.Append(DeclaringTypeNames[i]);
				sb.Append('+');
			}
			sb.Append(Name);
			return XmlConvert.EncodeLocalName(sb.ToString());
		}
	}

	public string LeafEncodedName => XmlConvert.EncodeLocalName(Name);
}

sealed class XamlPropertyInfo
{
	public XamlTypeInfo? Owner { get; set; }
	public string Name { get; set; } = "";
	public BamlAttributeUsage Usage { get; set; }
	public bool IsKnown { get; set; }
}

sealed class BamlTypeSystem
{
	public const string KnownNamespace_Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
	public const string KnownNamespace_Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
	public const string KnownNamespace_PresentationOptions = "http://schemas.microsoft.com/winfx/2006/xaml/presentation/options";
	public const string PseudoNamespace = "https://github.com/dnSpyEx/dnSpy";

	static readonly Dictionary<string, string> WpfXmlnsMap = new(StringComparer.Ordinal)
	{
		{ "PresentationCore|System.Windows", KnownNamespace_Presentation },
		{ "PresentationCore|System.Windows.Automation", KnownNamespace_Presentation },
		{ "PresentationCore|System.Windows.Ink", KnownNamespace_Presentation },
		{ "PresentationCore|System.Windows.Input", KnownNamespace_Presentation },
		{ "PresentationCore|System.Windows.Markup", KnownNamespace_Xaml },
		{ "PresentationCore|System.Windows.Media", KnownNamespace_Presentation },
		{ "PresentationCore|System.Windows.Media.Animation", KnownNamespace_Presentation },
		{ "PresentationCore|System.Windows.Media.Effects", KnownNamespace_Presentation },
		{ "PresentationCore|System.Windows.Media.Imaging", KnownNamespace_Presentation },
		{ "PresentationCore|System.Windows.Media.Media3D", KnownNamespace_Presentation },
		{ "PresentationCore|System.Windows.Media.TextFormatting", KnownNamespace_Presentation },
		{ "PresentationFramework|System.Windows", KnownNamespace_Presentation },
		{ "PresentationFramework|System.Windows.Controls", KnownNamespace_Presentation },
		{ "PresentationFramework|System.Windows.Controls.Primitives", KnownNamespace_Presentation },
		{ "PresentationFramework|System.Windows.Data", KnownNamespace_Presentation },
		{ "PresentationFramework|System.Windows.Documents", KnownNamespace_Presentation },
		{ "PresentationFramework|System.Windows.Input", KnownNamespace_Presentation },
		{ "PresentationFramework|System.Windows.Markup", KnownNamespace_Xaml },
		{ "PresentationFramework|System.Windows.Media", KnownNamespace_Presentation },
		{ "PresentationFramework|System.Windows.Media.Animation", KnownNamespace_Presentation },
		{ "PresentationFramework|System.Windows.Navigation", KnownNamespace_Presentation },
		{ "PresentationFramework|System.Windows.Shapes", KnownNamespace_Presentation },
		{ "PresentationFramework|System.Windows.Shell", KnownNamespace_Presentation },
		{ "WindowsBase|System.Diagnostics", KnownNamespace_Presentation },
		{ "WindowsBase|System.Windows", KnownNamespace_Presentation },
		{ "WindowsBase|System.Windows.Input", KnownNamespace_Presentation },
		{ "WindowsBase|System.Windows.Markup", KnownNamespace_Xaml },
		{ "WindowsBase|System.Windows.Media", KnownNamespace_Presentation },
		{ "System.Xaml|System.Windows.Markup", KnownNamespace_Xaml },
		{ "System.Windows.Controls.Ribbon|System.Windows.Controls", KnownNamespace_Presentation },
		{ "System.Windows.Controls.Ribbon|System.Windows.Controls.Ribbon", KnownNamespace_Presentation },
		{ "WindowsFormsIntegration|System.Windows.Forms.Integration", KnownNamespace_Presentation },
	};

	static readonly HashSet<string> WpfAssemblies = new(StringComparer.OrdinalIgnoreCase)
	{
		"PresentationCore",
		"PresentationFramework",
		"WindowsBase",
		"System.Xaml",
		"System.Windows.Controls.Ribbon",
		"WindowsFormsIntegration",
	};

	static readonly HashSet<string> CommonWpfBaseTypes = new(StringComparer.Ordinal)
	{
		"System.Windows.Window",
		"System.Windows.Controls.UserControl",
		"System.Windows.FrameworkElement",
		"System.Windows.UIElement",
		"System.Windows.FrameworkContentElement",
		"System.Windows.ContentElement",
		"System.Windows.DependencyObject",
		"System.Windows.Controls.Control",
		"System.Windows.Controls.ContentControl",
		"System.Windows.Controls.ItemsControl",
		"System.Windows.Controls.Primitives.ButtonBase",
		"System.Windows.Controls.Panel",
		"System.Windows.Documents.TextElement",
		"System.Windows.Documents.FlowDocument",
	};

	readonly KnownThings known = new();
	readonly ModuleDef? module;

	readonly Dictionary<ushort, AssemblyInfoRecord> assemblyInfos = new();
	readonly Dictionary<ushort, TypeInfoRecord> typeInfos = new();
	readonly Dictionary<ushort, AttributeInfoRecord> attributeInfos = new();
	readonly Dictionary<ushort, StringInfoRecord> stringInfos = new();
	readonly List<PIMappingRecord> piMappings = new();
	readonly List<XmlnsPropertyRecord> xmlnsRecords = new();

	readonly Dictionary<ushort, XamlTypeInfo> typeCache = new();
	readonly Dictionary<ushort, XamlPropertyInfo> propCache = new();

	readonly Dictionary<string, string> prefixByXmlns = new(StringComparer.Ordinal);
	readonly Dictionary<string, string> xmlnsByPrefix = new(StringComparer.Ordinal);
	readonly Dictionary<string, string> autoPrefixes = new(StringComparer.Ordinal);
	public string? DefaultXmlNamespace { get; private set; }
	public List<string> Warnings { get; } = new();

	public ModuleDef? Module => module;

	public IEnumerable<string> GetReferencedAssemblyNames()
	{
		var own = module?.Assembly?.Name?.String;
		var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var info in assemblyInfos.Values) {
			var full = info.AssemblyFullName ?? "";
			var comma = full.IndexOf(',');
			var name = (comma >= 0 ? full[..comma] : full).Trim();
			if (name.Length == 0)
				continue;
			if (!string.IsNullOrEmpty(own) && string.Equals(name, own, StringComparison.OrdinalIgnoreCase))
				continue;
			if (seen.Add(name))
				yield return name;
		}
	}

	public string? GetRootTypeName(BamlDocument document)
	{
		foreach (var rec in document) {
			if (rec is not ElementStartRecord elem)
				continue;
			var info = ResolveType(elem.TypeId);
			if (IsLocalType(info))
				return info.FullReflectionName.Replace('/', '+');
			if (FindLocalTypeDef(info.FullReflectionName) is { } local)
				return local.ReflectionFullName.Replace('/', '+');
			// The first element is the document root; if it is not a local type, this BAML
			// has no x:Class.
			return null;
		}
		return null;
	}

	public BamlTypeSystem(BamlDocument document, ModuleDef? module)
	{
		this.module = module;

		foreach (var record in document) {
			switch (record) {
				case AssemblyInfoRecord asm:
					assemblyInfos.TryAdd(asm.AssemblyId, asm);
					break;
				case TypeInfoRecord type:
					typeInfos.TryAdd(type.TypeId, type);
					break;
				case AttributeInfoRecord attr:
					attributeInfos.TryAdd(attr.AttributeId, attr);
					break;
				case StringInfoRecord str:
					stringInfos.TryAdd(str.StringId, str);
					break;
				case PIMappingRecord pi:
					piMappings.Add(pi);
					break;
				case XmlnsPropertyRecord xmlns:
					xmlnsRecords.Add(xmlns);
					break;
			}
		}

		foreach (var xmlns in xmlnsRecords) {
			string prefix = xmlns.Prefix ?? "";
			if (!prefixByXmlns.TryGetValue(xmlns.XmlNamespace, out var existing) ||
				(existing.Length != 0 && prefix.Length == 0)) {
				prefixByXmlns[xmlns.XmlNamespace] = prefix;
			}
			if (!string.IsNullOrEmpty(prefix) && !xmlnsByPrefix.ContainsKey(prefix))
				xmlnsByPrefix[prefix] = xmlns.XmlNamespace;
		}
		foreach (var kv in prefixByXmlns) {
			if (kv.Value.Length == 0) {
				DefaultXmlNamespace = kv.Key;
				break;
			}
		}
		foreach (var kv in prefixByXmlns) {
			if (kv.Value.Length != 0)
				xmlnsByPrefix.TryAdd(kv.Value, kv.Key);
		}
	}

	public (string FullName, string ShortName) ResolveAssembly(ushort id)
	{
		if (id == 0xffff) {
			var kt = known.PresentationFrameworkAssembly;
			return (kt.FullName, kt.Name);
		}
		ushort aid = (ushort)(id & 0xfff);
		if (assemblyInfos.TryGetValue(aid, out var rec)) {
			var full = rec.AssemblyFullName ?? "";
			var comma = full.IndexOf(',');
			return (full, (comma >= 0 ? full[..comma] : full).Trim());
		}
		return ("", "");
	}

	public string GetAssemblyShortName(ushort id) => ResolveAssembly(id).ShortName;

	public XamlTypeInfo ResolveType(ushort id)
	{
		if (typeCache.TryGetValue(id, out var cached))
			return cached;

		XamlTypeInfo info;
		if (id > 0x7fff) {
			int idx = -(short)id;
			var kt = known.GetType((KnownTypes)idx);
			if (kt is not null) {
				info = new XamlTypeInfo {
					AssemblyFullName = kt.Assembly.FullName,
					AssemblyShortName = kt.Assembly.Name,
					ClrNamespace = kt.Namespace,
					Name = kt.Name,
					FullReflectionName = kt.FullName,
					IsKnown = true,
				};
			}
			else {
				Warnings.Add($"Unknown known type id 0x{id:X4}.");
				info = new XamlTypeInfo {
					Name = $"UnknownType_{id:X4}",
					FullReflectionName = $"UnknownType_{id:X4}",
				};
			}
		}
		else if (typeInfos.TryGetValue(id, out var rec)) {
			var (full, shortName) = ResolveAssembly(rec.AssemblyId);
			info = CreateTypeInfo(rec.TypeFullName, shortName, full);
		}
		else {
			Warnings.Add($"Unknown type id {id}.");
			info = new XamlTypeInfo {
				Name = $"UnknownType_{id}",
				FullReflectionName = $"UnknownType_{id}",
			};
		}

		typeCache[id] = info;
		return info;
	}

	public XamlTypeInfo CreateTypeInfo(string fullReflectionName, string assemblyShortName, string assemblyFullName)
	{
		var raw = (fullReflectionName ?? "").Replace('/', '+');
		var parts = raw.Split('+');
		var first = parts[0];
		int dot = first.LastIndexOf('.');
		string ns = dot >= 0 ? first[..dot] : "";
		var declaring = new List<string>();
		if (parts.Length == 1) {
			// top-level: first is full name already split into ns + name
		}
		else {
			declaring.Add(dot >= 0 ? first[(dot + 1)..] : first);
			for (int i = 1; i < parts.Length - 1; i++)
				declaring.Add(parts[i]);
		}
		string leaf = parts.Length == 1 ? (dot >= 0 ? first[(dot + 1)..] : first) : parts[^1];
		return new XamlTypeInfo {
			AssemblyFullName = assemblyFullName ?? "",
			AssemblyShortName = assemblyShortName ?? "",
			ClrNamespace = ns,
			DeclaringTypeNames = declaring.ToArray(),
			Name = leaf,
			FullReflectionName = raw,
		};
	}

	public XamlTypeInfo CreateTypeInfoFromTypeDef(ITypeDefOrRef type)
	{
		var asm = type.DefinitionAssembly;
		return CreateTypeInfo(type.ReflectionFullName, asm?.Name?.String ?? "", asm?.FullName ?? "");
	}

	public XamlTypeInfo ResolveKnownType(KnownTypes id)
	{
		ushort raw = unchecked((ushort)(-(short)id));
		return ResolveType(raw);
	}

	public XamlPropertyInfo ResolveProperty(ushort id)
	{
		if (propCache.TryGetValue(id, out var cached))
			return cached;

		XamlPropertyInfo prop;
		if (id > 0x7fff) {
			int idx = -(short)id;
			var knownMember = known.GetMember((KnownMembers)idx);
			if (knownMember is not null) {
				prop = new XamlPropertyInfo {
					Owner = ResolveKnownType(knownMember.Parent),
					Name = knownMember.Name,
					Usage = BamlAttributeUsage.Default,
					IsKnown = true,
				};
			}
			else {
				Warnings.Add($"Unknown known property id 0x{id:X4}.");
				prop = new XamlPropertyInfo {
					Name = $"UnknownProperty_{id:X4}",
				};
			}
		}
		else if (attributeInfos.TryGetValue(id, out var rec)) {
			prop = new XamlPropertyInfo {
				Owner = ResolveType(rec.OwnerTypeId),
				Name = rec.Name ?? "",
				Usage = (BamlAttributeUsage)rec.AttributeUsage,
			};
		}
		else {
			Warnings.Add($"Unknown attribute id {id}.");
			prop = new XamlPropertyInfo {
				Name = $"Attribute_{id}",
			};
		}

		propCache[id] = prop;
		return prop;
	}

	public string ResolveString(ushort id)
	{
		if (id > 0x7fff) {
			int idx = -(short)id;
			return known.GetString((short)idx) ?? $"String_{id:X4}";
		}
		if (stringInfos.TryGetValue(id, out var rec))
			return rec.Value ?? "";
		Warnings.Add($"Unknown string id {id}.");
		return $"String_{id}";
	}

	public bool HasAttributeInfo(ushort id) => attributeInfos.ContainsKey(id);
	public bool HasStringInfo(ushort id) => stringInfos.ContainsKey(id);

	public (string TypeName, string KeyName, string PropertyName) GetKnownResource(int resId) => known.GetResource(resId);

	public string ResolveXmlNamespace(XamlTypeInfo type)
	{
		if (type.XmlNamespace is not null)
			return type.XmlNamespace;

		string? ns = null;

		foreach (var pm in piMappings) {
			if (!string.Equals(pm.ClrNamespace, type.ClrNamespace, StringComparison.Ordinal))
				continue;
			var asmShort = GetAssemblyShortName(pm.AssemblyId);
			if (asmShort.Length == 0 || string.Equals(asmShort, type.AssemblyShortName, StringComparison.OrdinalIgnoreCase)) {
				ns = pm.XmlNamespace;
				break;
			}
		}

		if (ns is null && WpfXmlnsMap.TryGetValue(type.AssemblyShortName + "|" + type.ClrNamespace, out var candidate) &&
			HasXmlnsForAssembly(candidate, type.AssemblyShortName)) {
			ns = candidate;
		}

		if (ns is null && WpfAssemblies.Contains(type.AssemblyShortName) &&
			(type.ClrNamespace == "System.Windows" || type.ClrNamespace.StartsWith("System.Windows.", StringComparison.Ordinal))) {
			var wpfCandidate = type.ClrNamespace == "System.Windows.Markup" ? KnownNamespace_Xaml : KnownNamespace_Presentation;
			if (HasXmlnsForAssembly(wpfCandidate, type.AssemblyShortName))
				ns = wpfCandidate;
		}

		if (ns is null) {
			if (IsLocalType(type))
				ns = $"clr-namespace:{type.ClrNamespace}";
			else if (type.AssemblyShortName.Length != 0)
				ns = $"clr-namespace:{type.ClrNamespace};assembly={type.AssemblyShortName}";
			else
				ns = $"clr-namespace:{type.ClrNamespace}";
		}

		type.XmlNamespace = ns;
		return ns;
	}

	bool HasXmlnsForAssembly(string xmlNs, string assemblyShortName)
	{
		foreach (var rec in xmlnsRecords) {
			if (!string.Equals(rec.XmlNamespace, xmlNs, StringComparison.Ordinal))
				continue;
			foreach (var id in rec.AssemblyIds) {
				var shortName = GetAssemblyShortName(id);
				if (shortName.Length != 0 && string.Equals(shortName, assemblyShortName, StringComparison.OrdinalIgnoreCase))
					return true;
			}
		}
		return false;
	}

	public string GetPrefixForXmlns(string xmlNs)
	{
		if (string.Equals(xmlNs, DefaultXmlNamespace, StringComparison.Ordinal))
			return "";
		if (prefixByXmlns.TryGetValue(xmlNs, out var existing) && existing.Length != 0)
			return existing;
		if (autoPrefixes.TryGetValue(xmlNs, out var auto))
			return auto;

		string basePrefix = DerivePrefix(xmlNs);
		string prefix = basePrefix;
		int n = 1;
		while (xmlnsByPrefix.TryGetValue(prefix, out var bound) && !string.Equals(bound, xmlNs, StringComparison.Ordinal))
			prefix = basePrefix + n++;
		autoPrefixes[xmlNs] = prefix;
		xmlnsByPrefix[prefix] = xmlNs;
		return prefix;
	}

	static string DerivePrefix(string xmlNs)
	{
		if (xmlNs == KnownNamespace_Xaml)
			return "x";
		if (xmlNs.StartsWith("clr-namespace:", StringComparison.Ordinal)) {
			var value = xmlNs["clr-namespace:".Length..];
			int semicolon = value.IndexOf(';');
			if (semicolon >= 0)
				value = value[..semicolon];
			var seg = value.Split('.');
			var prefix = seg[^1].ToLowerInvariant();
			return string.IsNullOrEmpty(prefix) || !IsValidPrefix(prefix) ? "clrns" : prefix;
		}
		if (xmlNs.StartsWith("http://", StringComparison.Ordinal) || xmlNs.StartsWith("https://", StringComparison.Ordinal))
			return "ns";
		var cleaned = new string(Array.FindAll(xmlNs.ToCharArray(), c => char.IsLetterOrDigit(c)));
		return cleaned.Length == 0 ? "ns" : "ns" + cleaned.ToLowerInvariant();
	}

	static bool IsValidPrefix(string prefix)
	{
		if (prefix.Length == 0 || !char.IsLetter(prefix[0]))
			return false;
		foreach (var c in prefix)
			if (!char.IsLetterOrDigit(c) && c != '_')
				return false;
		return true;
	}

	public IEnumerable<KeyValuePair<string, string>> AutoNamespaces => autoPrefixes;

	public XName GetElementXName(XamlTypeInfo type)
	{
		var ns = ResolveXmlNamespace(type);
		if (!string.Equals(ns, DefaultXmlNamespace, StringComparison.Ordinal))
			GetPrefixForXmlns(ns);
		return XNamespace.Get(ns) + type.ElementLocalName;
	}

	public string GetMarkupTypeName(XamlTypeInfo type)
	{
		var ns = ResolveXmlNamespace(type);
		var local = type.MarkupEncodedName;
		if (string.Equals(ns, DefaultXmlNamespace, StringComparison.Ordinal))
			return local;
		var prefix = GetPrefixForXmlns(ns);
		return prefix.Length != 0 ? prefix + ":" + local : local;
	}

	public string GetTypeQName(XamlTypeInfo type, XElement context) => GetMarkupTypeName(type);

	public XName GetPropertyElementXName(XamlPropertyInfo prop)
	{
		if (prop.Owner is null)
			return XName.Get(XmlConvert.EncodeLocalName(prop.Name));
		var ns = ResolveXmlNamespace(prop.Owner);
		if (!string.Equals(ns, DefaultXmlNamespace, StringComparison.Ordinal))
			GetPrefixForXmlns(ns);
		var local = prop.Owner.LeafEncodedName + "." + XmlConvert.EncodeLocalName(prop.Name);
		return XNamespace.Get(ns) + local;
	}

	public XName GetPropertyAttributeXName(XamlPropertyInfo prop, XamlTypeInfo? elementType, XElement context)
	{
		switch (prop.Usage) {
			case BamlAttributeUsage.XmlLang:
				return XNamespace.Xml + "lang";
			case BamlAttributeUsage.XmlSpace:
				return XNamespace.Xml + "space";
			case BamlAttributeUsage.RuntimeName:
				return XNamespace.Get(KnownNamespace_Xaml) + "Name";
		}

		var owner = prop.Owner;
		if (owner is null)
			return XName.Get(XmlConvert.EncodeLocalName(prop.Name));

		bool attached = IsAttachedTo(prop, elementType);
		if (!attached) {
			if (prop.Name == "Name" && elementType is not null && IsLocalType(elementType))
				return XNamespace.Get(KnownNamespace_Xaml) + "Name";
			return XName.Get(XmlConvert.EncodeLocalName(prop.Name));
		}

		var ns = ResolveXmlNamespace(owner);
		var local = owner.LeafEncodedName + "." + XmlConvert.EncodeLocalName(prop.Name);
		if (context is null || context.GetDefaultNamespace() != XNamespace.Get(ns)) {
			if (!string.Equals(ns, DefaultXmlNamespace, StringComparison.Ordinal))
				GetPrefixForXmlns(ns);
			return XNamespace.Get(ns) + local;
		}
		return XName.Get(local);
	}

	public bool IsAttachedTo(XamlPropertyInfo prop, XamlTypeInfo? elementType)
	{
		if (elementType is null || prop.Owner is null)
			return true;
		if (prop.Owner.IsKnown && IsAlwaysAttachedProperty(prop.Owner.FullReflectionName, prop.Name))
			return true;
		if (string.Equals(prop.Owner.FullReflectionName, elementType.FullReflectionName, StringComparison.Ordinal))
			return false;
		if (IsDerivedFrom(elementType, prop.Owner))
			return false;
		if (IsLocalType(elementType) && prop.Owner.IsKnown && CommonWpfBaseTypes.Contains(prop.Owner.FullReflectionName))
			return false;
		return true;
	}

	static bool IsAlwaysAttachedProperty(string ownerFullName, string name) => ownerFullName switch
	{
		"System.Windows.Controls.Grid" => name is "Row" or "Column" or "RowSpan" or "ColumnSpan",
		"System.Windows.Controls.DockPanel" => name is "Dock",
		"System.Windows.Controls.Canvas" => name is "Left" or "Top" or "Right" or "Bottom",
		"System.Windows.Controls.Panel" => name is "ZIndex",
		_ => false,
	};

	public bool IsMarkupExtension(XamlTypeInfo type)
	{
		if (IsDerivedFrom(type, "System.Windows.Markup.MarkupExtension"))
			return true;
		if (type.Name.EndsWith("Extension", StringComparison.Ordinal))
			return true;
		return type.FullReflectionName is "System.Windows.Data.Binding" or "System.Windows.Data.MultiBinding" or
			"System.Windows.Data.PriorityBinding" or "System.Windows.Data.RelativeSource" or
			"System.Windows.DataTemplateKey" or "System.Windows.TemplateKey" or "System.Windows.ResourceKey";
	}

	public bool IsDerivedFrom(XamlTypeInfo type, XamlTypeInfo baseType) =>
		IsDerivedFrom(type, baseType.FullReflectionName);

	readonly Dictionary<(string Type, string Base), bool> derivedCache = new();
	readonly Dictionary<ModuleDef, Dictionary<string, TypeDef>> moduleTypeMaps = new();
	Dictionary<string, TypeDef>? localTypeMap;

	public bool IsDerivedFrom(XamlTypeInfo type, string baseFullName)
	{
		var cacheKey = (type.FullReflectionName, baseFullName);
		if (derivedCache.TryGetValue(cacheKey, out var cachedResult))
			return cachedResult;

		bool result = false;
		string? current = type.FullReflectionName;
		string? asmFull = type.AssemblyFullName;
		string? asmShort = type.AssemblyShortName;
		for (int i = 0; i < 64 && current is not null; i++) {
			if (string.Equals(current, baseFullName, StringComparison.Ordinal)) {
				result = true;
				break;
			}
			var local = module is not null ? FindInModule(module, current) : null;
			if (local?.BaseType is not null) {
				current = local.BaseType.ReflectionFullName.Replace('/', '+');
				var asm = local.BaseType.DefinitionAssembly;
				asmFull = asm?.FullName;
				asmShort = asm?.Name;
				continue;
			}
			var knownBase = KnownBaseTypes.Lookup(current);
			if (knownBase is not null) {
				current = knownBase;
				asmFull = null;
				asmShort = null;
				continue;
			}
			var td = ResolveTypeDef(current, asmFull, asmShort);
			if (td?.BaseType is not null) {
				current = td.BaseType.ReflectionFullName.Replace('/', '+');
				var asm = td.BaseType.DefinitionAssembly;
				asmFull = asm?.FullName;
				asmShort = asm?.Name;
				continue;
			}
			break;
		}
		derivedCache[cacheKey] = result;
		return result;
	}

	Dictionary<string, TypeDef> GetTypeMap(ModuleDef mod)
	{
		if (ReferenceEquals(mod, module))
			return localTypeMap ??= BuildTypeMap(mod);
		if (!moduleTypeMaps.TryGetValue(mod, out var map)) {
			map = BuildTypeMap(mod);
			moduleTypeMaps[mod] = map;
		}
		return map;
	}

	static Dictionary<string, TypeDef> BuildTypeMap(ModuleDef mod)
	{
		var map = new Dictionary<string, TypeDef>(StringComparer.OrdinalIgnoreCase);
		foreach (var type in mod.GetTypes()) {
			var name = type.ReflectionFullName.Replace('/', '+');
			map.TryAdd(name, type);
		}
		return map;
	}

	TypeDef? FindInModule(ModuleDef mod, string fullReflectionName)
	{
		var name = (fullReflectionName ?? "").Replace('/', '+');
		var map = GetTypeMap(mod);
		if (map.TryGetValue(name, out var td))
			return td;
		// Nested types can be addressed by CLR dot separated name.
		var lastDot = name.LastIndexOf('.');
		if (lastDot > 0) {
			var outerName = name[..lastDot];
			var nestedName = name[(lastDot + 1)..];
			if (map.TryGetValue(outerName, out var outer)) {
				foreach (var nested in outer.NestedTypes) {
					if (string.Equals(nested.Name?.String, nestedName, StringComparison.OrdinalIgnoreCase))
						return nested;
				}
			}
		}
		return null;
	}

	public bool IsDerivedFrom(string typeFullName, string baseFullName) =>
		IsDerivedFrom(new XamlTypeInfo { FullReflectionName = typeFullName }, baseFullName);

	readonly Dictionary<string, TypeDef?> resolvedTypeDefs = new(StringComparer.Ordinal);
	readonly Dictionary<string, ModuleDef?> resolvedModules = new(StringComparer.OrdinalIgnoreCase);

	TypeDef? ResolveTypeDef(string fullReflectionName, string? assemblyFullName, string? assemblyShortName)
	{
		var fullName = (fullReflectionName ?? "").Replace('/', '+');
		if (fullName.Length == 0)
			return null;

		// Local module lookup first.
		if (module is null)
			return null;
		var local = FindInModule(module, fullName);
		if (local is not null)
			return local;

		var parsed = SplitTypeName(fullName);
		var key = (assemblyFullName ?? assemblyShortName ?? "") + "|" + parsed;
		if (resolvedTypeDefs.TryGetValue(key, out var cached))
			return cached;

		TypeDef? result = null;
		try {
			var resolver = module.Context?.AssemblyResolver;
			if (resolver is not null) {
				var targetModule = ResolveModule(assemblyFullName, assemblyShortName);
				if (targetModule is not null)
					result = FindInModule(targetModule, parsed);
			}
		}
		catch {
			result = null;
		}
		resolvedTypeDefs[key] = result;
		return result;
	}

	static string SplitTypeName(string fullName)
	{
		// Strip generic instantiation suffix to resolve the open generic type definition.
		int bracket = fullName.IndexOf('[');
		if (bracket >= 0)
			fullName = fullName[..bracket];
		return fullName;
	}

	ModuleDef? ResolveModule(string? assemblyFullName, string? assemblyShortName)
	{
		if (module is null)
			return null;
		var currentAsm = module.Assembly;
		if (currentAsm is not null) {
			if (!string.IsNullOrEmpty(assemblyFullName) &&
				string.Equals(assemblyFullName, currentAsm.FullName, StringComparison.OrdinalIgnoreCase))
				return module;
			if (!string.IsNullOrEmpty(assemblyShortName) &&
				string.Equals(assemblyShortName, currentAsm.Name?.String, StringComparison.OrdinalIgnoreCase))
				return module;
		}
		var cacheKey = assemblyFullName ?? assemblyShortName ?? "";
		if (cacheKey.Length == 0)
			return null;
		if (resolvedModules.TryGetValue(cacheKey, out var cached))
			return cached;

		ModuleDef? result = null;
		try {
			var resolver = module.Context?.AssemblyResolver;
			if (resolver is not null) {
				IAssembly? asmRef = null;
				foreach (var asm in module.GetAssemblyRefs()) {
					if ((!string.IsNullOrEmpty(assemblyFullName) &&
						 string.Equals(asm.FullName, assemblyFullName, StringComparison.OrdinalIgnoreCase)) ||
						(!string.IsNullOrEmpty(assemblyShortName) &&
						 string.Equals(asm.Name?.String, assemblyShortName, StringComparison.OrdinalIgnoreCase))) {
						asmRef = asm;
						break;
					}
				}
				if (asmRef is not null) {
					var resolved = resolver.Resolve(asmRef, module);
					result = resolved?.ManifestModule;
				}
				else if (!string.IsNullOrEmpty(assemblyFullName)) {
					// Try constructing an AssemblyNameInfo for known/framework assemblies.
					var info = new AssemblyNameInfo(assemblyFullName!);
					var resolved = resolver.Resolve(info, module);
					result = resolved?.ManifestModule;
				}
			}
		}
		catch {
			result = null;
		}
		resolvedModules[cacheKey] = result;
		return result;
	}

	public bool IsLocalType(XamlTypeInfo type)
	{
		if (module is null)
			return false;
		var asmName = module.Assembly?.Name?.String ?? module.Name?.String;
		if (string.IsNullOrEmpty(asmName))
			return false;
		if (string.Equals(type.AssemblyShortName, asmName, StringComparison.OrdinalIgnoreCase))
			return true;
		if (string.Equals(type.AssemblyFullName, module.Assembly?.FullName, StringComparison.Ordinal))
			return true;
		return false;
	}

	public TypeDef? FindLocalTypeDef(string fullReflectionName) => FindLocalTypeDef(fullReflectionName, false);

	public TypeDef? FindLocalTypeDef(XamlTypeInfo type) => FindLocalTypeDef(type.FullReflectionName, false);

	public TypeDef? FindLocalTypeDef(string fullReflectionName, bool ignoreCase) =>
		module is null ? null : FindInModule(module, fullReflectionName);
}
