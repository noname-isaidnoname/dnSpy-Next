using System.Globalization;
using System.Text;
using dnlib.DotNet;

namespace DnSpy.Core;

/// <summary>Port of dnSpy's FilenameCreator for generated project files.</summary>
internal sealed class ProjectFilenameCreator
{
	private const int MaxNameLength = 60;
	private const int MaxDirNameLength = 40;

	private readonly string _baseDir;
	private readonly HashSet<string> _usedNames = new(StringComparer.OrdinalIgnoreCase);

	public string DefaultNamespace { get; }

	public ProjectFilenameCreator(string baseDir, string defaultNamespace = "")
	{
		_baseDir = Path.GetFullPath(baseDir);
		DefaultNamespace = defaultNamespace ?? string.Empty;
	}

	public string Create(string fileExt, string fullName)
	{
		var name = StripDefaultNamespace(fullName);
		if (string.IsNullOrEmpty(name))
			name = fullName;
		return Create(name.Split('.'), fileExt);
	}

	public string CreateFromNamespaceName(string fileExt, string ns, string name)
	{
		var parts = GetNamespaceParts(ns);
		parts.Add(name);
		return Create(parts.ToArray(), fileExt);
	}

	public string CreateFromRelativePath(string relPath, string fileExt)
	{
		relPath = relPath.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
		return Create(relPath.Split(Path.DirectorySeparatorChar), fileExt);
	}

	public string CreateFromNamespaceFilename(string @namespace, string filename)
	{
		var ext = Path.GetExtension(filename);
		var relPath = string.IsNullOrEmpty(ext) ? filename : filename[..^ext.Length];
		var i = relPath.LastIndexOf('.');
		string ns;
		string name;
		if (i < 0)
		{
			ns = string.Empty;
			name = relPath;
		}
		else
		{
			ns = relPath[..i];
			name = relPath[(i + 1)..];
		}
		if (!string.IsNullOrEmpty(ns))
			@namespace = string.IsNullOrEmpty(@namespace) ? ns : @namespace + "." + ns;
		var parts = GetNamespaceParts(@namespace);
		parts.Add(name);
		return Create(parts.ToArray(), string.IsNullOrEmpty(ext) ? ".dat" : ext);
	}

	public string CreateName(string nameOnly)
	{
		var ext = Path.GetExtension(nameOnly);
		var name = Path.GetFileNameWithoutExtension(nameOnly);
		return Create(new[] { name }, ext);
	}

	private List<string> GetNamespaceParts(string ns)
	{
		ns = StripDefaultNamespace(ns ?? string.Empty);
		var list = new List<string>();
		if (!string.IsNullOrEmpty(ns))
			list.AddRange(ns.Split('.'));
		return list;
	}

	private string StripDefaultNamespace(string name)
	{
		if (string.IsNullOrEmpty(DefaultNamespace))
			return name;
		if (DefaultNamespace.Equals(name, StringComparison.Ordinal))
			return string.Empty;
		if (name.StartsWith(DefaultNamespace + ".", StringComparison.Ordinal))
			return name[(DefaultNamespace.Length + 1)..];
		return name;
	}

	private string Create(string[] parts, string fileExt)
	{
		fileExt = CleanFileName(fileExt);
		var tempName = string.Empty;
		for (var i = 0; i < parts.Length; i++)
		{
			var part = parts[i] ?? string.Empty;
			var maxLen = i == parts.Length - 1 ? MaxNameLength : MaxDirNameLength;
			var fixedName = FixLongName(CleanFileName(part), maxLen);
			if (string.IsNullOrEmpty(fixedName))
				fixedName = "file";
			tempName = Path.Combine(tempName, fixedName);
		}
		tempName = Path.Combine(_baseDir, tempName);
		var newName = tempName + fileExt;
		if (!_usedNames.Add(newName))
		{
			for (var i = 2; ; i++)
			{
				newName = tempName + "." + i.ToString(CultureInfo.InvariantCulture) + fileExt;
				if (_usedNames.Add(newName))
					break;
			}
		}
		return newName;
	}

	private static string FixLongName(string name, int maxLen) => name.Length <= maxLen ? name : name[..maxLen];

	internal static string CleanFileName(string name)
	{
		if (string.IsNullOrEmpty(name))
			return string.Empty;
		var sb = new StringBuilder(name.Length);
		foreach (var ch in name)
		{
			if (ch < 32 || Array.IndexOf(Path.GetInvalidFileNameChars(), ch) >= 0 || ch is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' or '\0')
				continue;
			sb.Append(ch);
		}
		var result = sb.ToString().Trim().TrimEnd('.');
		if (result is "." or "..")
			return "_";
		return result;
	}
}

/// <summary>Port of dnSpy's ResourceNameCreator mapping resources to project filenames.</summary>
internal sealed class ProjectResourceNameCreator
{
	private readonly ModuleDef _module;
	private readonly ProjectFilenameCreator _filenameCreator;
	private HashSet<string>? _namespaces;
	private Dictionary<string, string>? _lowerCaseNsToReal;
	private Dictionary<string, string>? _partialNamespaceMap;
	private Dictionary<string, string>? _partialTypeToFullNameMap;
	private Dictionary<string, string>? _typeToFullNameMap;
	private Dictionary<string, TypeDef>? _resXNameToType;

	public ProjectResourceNameCreator(ModuleDef module, ProjectFilenameCreator filenameCreator)
	{
		_module = module;
		_filenameCreator = filenameCreator;
	}

	public string GetResxFilename(string resourceName, out string typeFullName)
	{
		const string resourcesExt = ".resources";
		const string resxExt = ".resx";
		var n = resourceName;
		if (n.EndsWith(resourcesExt, StringComparison.OrdinalIgnoreCase))
			n = n[..^resourcesExt.Length];

		var type = FindType(n);
		if (type is not null && IsWinForm(type))
		{
			typeFullName = GetReflectionFullName(type);
			return _filenameCreator.CreateFromNamespaceName(resxExt, type.Namespace?.String ?? "", type.Name?.String ?? "Resources");
		}

		var resXType = GetResXType(type, n);
		if (resXType is not null)
		{
			typeFullName = GetReflectionFullName(resXType);
			var ns = resXType.Namespace?.String ?? "";
			var name = n.StartsWith(ns + ".", StringComparison.Ordinal) ? n[(ns.Length + 1)..] : (resXType.Name?.String ?? n);
			return _filenameCreator.CreateFromNamespaceName(resxExt, ns, name);
		}

		typeFullName = n;
		return _filenameCreator.Create(resxExt, n);
	}

	public string GetResourceFilename(string resourceName)
	{
		Initialize();
		var parts = resourceName.Split('.');
		var possibleNamespaces = new List<string>(parts.Length);
		var sb = new StringBuilder(resourceName.Length);
		for (var i = 0; i < parts.Length - 1; i++)
		{
			if (sb.Length > 0)
				sb.Append('.');
			sb.Append(parts[i]);
			var ns = sb.ToString();
			_lowerCaseNsToReal!.TryGetValue(ns, out var realNs);
			possibleNamespaces.Add(realNs ?? ns);
		}
		for (var i = possibleNamespaces.Count - 1; i >= 0; i--)
		{
			var ns = possibleNamespaces[i];
			if (_namespaces!.Contains(ns))
			{
				var filename = resourceName[(ns.Length + 1)..];
				return _filenameCreator.CreateFromNamespaceFilename(ns, filename);
			}
		}
		return _filenameCreator.CreateName(resourceName);
	}

	public string GetXamlResourceFilename(string resourceName) => GetBamlResourceName(resourceName);

	private string GetBamlResourceName(string resourceName)
	{
		Initialize();
		var ext = Path.GetExtension(resourceName);
		if (string.IsNullOrEmpty(ext))
			ext = resourceName.Contains(".baml", StringComparison.OrdinalIgnoreCase) ? ".baml" : ".bin";
		var nameNoExt = resourceName[..^ext.Length];
		var ns = GetNamespace(resourceName);
		if (_partialNamespaceMap!.TryGetValue(ns, out var fixedNs))
			nameNoExt = fixedNs.Replace('.', '/') + "/" + nameNoExt[(ns.Length + 1)..];
		return _filenameCreator.CreateFromRelativePath(nameNoExt, ext);
	}

	private static string GetNamespace(string name)
	{
		var i = name.LastIndexOf('/');
		return i < 0 ? string.Empty : name[..i].Replace('/', '.');
	}

	public string GetBamlResourceName(string resourceName, string? bamlTypeName, out string typeFullName)
	{
		Initialize();
		var name = CultureInfo.CurrentCulture.TextInfo.ToTitleCase(resourceName.EndsWith(".baml", StringComparison.OrdinalIgnoreCase)
			? resourceName[..^".baml".Length]
			: resourceName);
		var nameNoExt = name;
		name = name.Replace('/', '.');
		typeFullName = !string.IsNullOrWhiteSpace(bamlTypeName) ? bamlTypeName! : GetFullName(name) ?? string.Empty;
		if (!string.IsNullOrEmpty(typeFullName))
			return _filenameCreator.Create(".xaml", typeFullName);
		return GetBamlResourceName(nameNoExt + ".xaml");
	}

	private string GetFullName(string partialName)
	{
		var name = partialName;
		if (!string.IsNullOrEmpty(_filenameCreator.DefaultNamespace))
			name = _filenameCreator.DefaultNamespace + "." + name;
		if (_typeToFullNameMap!.TryGetValue(name, out var fullName))
			return fullName;
		_partialTypeToFullNameMap!.TryGetValue(partialName, out fullName);
		return fullName ?? string.Empty;
	}

	private TypeDef? FindType(string fullName)
	{
		foreach (var t in _module.Types)
		{
			if (string.Equals(GetReflectionFullName(t), fullName, StringComparison.Ordinal) ||
				string.Equals(t.FullName.Replace('/', '+'), fullName, StringComparison.Ordinal))
				return t;
		}
		return null;
	}

	private static string GetReflectionFullName(TypeDef type)
	{
		var ns = type.Namespace?.String ?? "";
		return string.IsNullOrEmpty(ns) ? type.Name?.String ?? "" : ns + "." + (type.Name?.String ?? "");
	}

	internal static bool IsWinForm(TypeDef type)
	{
		return IsType(type, "System.Windows.Forms.Control") &&
			type.Methods.Any(m => string.Equals(m.Name?.String, "InitializeComponent", StringComparison.Ordinal));
	}

	internal static bool IsType(TypeDef type, string typeFullName)
	{
		while (type is not null)
		{
			var bt = type.BaseType;
			if (bt is null)
				break;
			if (bt.FullName == typeFullName)
				return true;
			type = bt.ResolveTypeDef()!;
		}
		return false;
	}

	private TypeDef? GetResXType(TypeDef? type, string name)
	{
		if (type is not null && IsResXType(type, name))
			return type;
		return FindResXType(name);
	}

	private TypeDef? FindResXType(string name)
	{
		if (_resXNameToType is null)
		{
			var dict = new Dictionary<string, TypeDef>(StringComparer.Ordinal);
			foreach (var t in _module.Types)
			{
				var s = GetResXString(t);
				if (s is not null)
					dict[s] = t;
			}
			_resXNameToType = dict;
		}
		_resXNameToType.TryGetValue(name, out var type);
		return type;
	}

	private static string? GetResXString(TypeDef type)
	{
		if (!type.Fields.Any(f => f.IsStatic && f.FieldType?.ToString() == "System.Globalization.CultureInfo"))
			return null;
		if (!type.Fields.Any(f => f.IsStatic && f.FieldType?.ToString() == "System.Resources.ResourceManager"))
			return null;
		foreach (var m in type.Methods)
		{
			var body = m.Body;
			if (body is null)
				continue;
			var instrs = body.Instructions;
			for (var i = 0; i + 2 < instrs.Count; i++)
			{
				if (instrs[i].OpCode.Code != dnlib.DotNet.Emit.Code.Ldstr)
					continue;
				if (instrs[i + 1].OpCode.Code != dnlib.DotNet.Emit.Code.Ldtoken)
					continue;
				if (instrs[i + 2].OpCode.Code != dnlib.DotNet.Emit.Code.Call)
					continue;
				if (instrs[i].Operand is not string s)
					continue;
				if (instrs[i + 2].Operand is not IMethod cm || cm.FullName != "System.Type System.Type::GetTypeFromHandle(System.RuntimeTypeHandle)")
					continue;
				return s;
			}
		}
		return null;
	}

	private static bool IsResXType(TypeDef type, string name)
	{
		foreach (var m in type.Methods)
		{
			var body = m.Body;
			if (body is null)
				continue;
			if (body.Instructions.Any(a => a.Operand is string s && name.Equals(s, StringComparison.Ordinal)))
				return true;
		}
		return false;
	}

	private void Initialize()
	{
		if (_namespaces is not null)
			return;
		var hash = new HashSet<string>(_module.Types.Select(t => t.Namespace?.String ?? string.Empty));
		hash.Remove(string.Empty);
		var dict = new Dictionary<string, string>(StringComparer.InvariantCultureIgnoreCase);
		foreach (var ns in hash)
		{
			var sb = new StringBuilder();
			foreach (var n in ns.Split('.'))
			{
				if (sb.Length > 0)
					sb.Append('.');
				sb.Append(n);
				var ns2 = sb.ToString();
				dict[ns2] = ns2;
			}
		}

		var pmap2 = new Dictionary<string, string>(StringComparer.InvariantCultureIgnoreCase);
		var pmap3 = new Dictionary<string, string>(StringComparer.InvariantCultureIgnoreCase);
		var pnsmap = new Dictionary<string, string>(StringComparer.InvariantCultureIgnoreCase);
		foreach (var t in _module.Types)
		{
			var ns = t.Namespace?.String ?? "";
			var fullName = string.IsNullOrEmpty(ns) ? t.Name?.String ?? "" : ns + "." + (t.Name?.String ?? "");
			pmap3[fullName] = fullName;
			var name = fullName;
			while (name.Length > 0)
			{
				pmap2[name] = fullName;
				var index = name.IndexOf('.');
				if (index < 0)
					break;
				name = name[(index + 1)..];
			}
			var nsPart = ns;
			while (nsPart.Length > 0)
			{
				pnsmap[nsPart] = nsPart;
				var index = nsPart.IndexOf('.');
				if (index < 0)
					break;
				nsPart = nsPart[(index + 1)..];
			}
		}
		_partialNamespaceMap = pnsmap;
		_partialTypeToFullNameMap = pmap2;
		_typeToFullNameMap = pmap3;
		_lowerCaseNsToReal = dict;
		_namespaces = hash;
	}
}

internal static class ProjectNetUtils
{
	public static bool IsUnsafe(ModuleDef module)
	{
		if (module.CustomAttributes.IsDefined("System.Security.UnverifiableCodeAttribute"))
			return true;
		foreach (var type in module.GetTypes())
		{
			foreach (var field in type.Fields)
				if (field.FieldSig?.Type is PtrSig)
					return true;
			foreach (var method in type.Methods)
			{
				if (method.MethodSig?.RetType is PtrSig)
					return true;
				foreach (var p in method.Parameters)
					if (p.Type is PtrSig)
						return true;
				if (method.Body is not { } body)
					continue;
				foreach (var instr in body.Instructions)
				{
					switch (instr.OpCode.Code)
					{
						case dnlib.DotNet.Emit.Code.Ldflda:
						case dnlib.DotNet.Emit.Code.Ldsflda:
						case dnlib.DotNet.Emit.Code.Ldelema:
						case dnlib.DotNet.Emit.Code.Localloc:
						case dnlib.DotNet.Emit.Code.Initblk:
						case dnlib.DotNet.Emit.Code.Cpblk:
						case dnlib.DotNet.Emit.Code.Calli:
						case dnlib.DotNet.Emit.Code.Constrained:
							return true;
					}
				}
			}
		}
		return false;
	}

	public static bool IsSystemWindowsApplication(TypeDef type) => ProjectResourceNameCreator.IsType(type, "System.Windows.Application");

	public static bool IsStartUpClass(TypeDef type) => type.Module.EntryPoint is not null && type.Module.EntryPoint.DeclaringType == type;

	public static string? GetSplashScreenImageName(ModuleDef module)
	{
		var ep = module.EntryPoint;
		if (ep?.Body is null)
			return null;
		var instrs = ep.Body.Instructions;
		for (var i = 0; i + 1 < instrs.Count; i++)
		{
			if (instrs[i].OpCode.Code != dnlib.DotNet.Emit.Code.Ldstr || instrs[i].Operand is not string s)
				continue;
			if (instrs[i + 1].OpCode.Code != dnlib.DotNet.Emit.Code.Newobj || instrs[i + 1].Operand is not IMethod ctor)
				continue;
			if (ctor.FullName == "System.Void System.Windows.SplashScreen::.ctor(System.String)" ||
				ctor.FullName == "System.Void System.Windows.SplashScreen::.ctor(System.Reflection.Assembly,System.String)")
				return s;
		}
		return null;
	}
}
