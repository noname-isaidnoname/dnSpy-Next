using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using dnlib.DotNet;

namespace DnSpy.App.Services;

/// <summary>
/// Reads XML documentation comments from the .xml file next to an assembly and formats them for
/// hover quick info. Member IDs are generated from dnlib definitions using the standard compiler
/// documentation ID format.
/// </summary>
public static class XmlDocCommentReader
{
	private sealed record CacheEntry(DateTime WriteTimeUtc, long Length, Dictionary<string, string> Members);

	private static readonly ConcurrentDictionary<string, CacheEntry> Cache = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>Returns formatted documentation for an assembly metadata definition, or null.</summary>
	public static string? TryGetDocumentation(string? assemblyPath, object? metadata)
	{
		try
		{
			if (string.IsNullOrWhiteSpace(assemblyPath) || metadata is null)
				return null;
			string xmlPath = Path.ChangeExtension(assemblyPath, ".xml");
			if (!File.Exists(xmlPath))
				return null;
			string? memberId = GetMemberId(metadata);
			if (string.IsNullOrEmpty(memberId))
				return null;
			var members = LoadMembers(xmlPath);
			return members.TryGetValue(memberId!, out var text) ? text : null;
		}
		catch
		{
			return null;
		}
	}

	/// <summary>Computes the standard XML documentation member ID for a dnlib definition.</summary>
	public static string? GetMemberId(object? metadata)
	{
		try
		{
			switch (metadata)
			{
				case TypeDef type:
					return "T:" + GetTypeDocName(type);
				case MethodDef method:
					return GetMethodId(method);
				case FieldDef field:
					if (field.DeclaringType is null) return null;
					return "F:" + GetTypeDocName(field.DeclaringType) + "." + (field.Name?.String ?? "");
				case PropertyDef property:
					if (property.DeclaringType is null) return null;
					return GetPropertyId(property);
				case EventDef evt:
					if (evt.DeclaringType is null) return null;
					return "E:" + GetTypeDocName(evt.DeclaringType) + "." + (evt.Name?.String ?? "");
				default:
					return null;
			}
		}
		catch
		{
			return null;
		}
	}

	private static Dictionary<string, string> LoadMembers(string xmlPath)
	{
		var info = new FileInfo(xmlPath);
		if (Cache.TryGetValue(xmlPath, out var cached) &&
			cached.WriteTimeUtc == info.LastWriteTimeUtc &&
			cached.Length == info.Length)
			return cached.Members;

		var members = new Dictionary<string, string>(StringComparer.Ordinal);
		try
		{
			var document = XDocument.Load(xmlPath, LoadOptions.PreserveWhitespace);
			foreach (var member in document.Descendants("member"))
			{
				string? name = member.Attribute("name")?.Value;
				if (string.IsNullOrEmpty(name))
					continue;
				string? text = FormatMember(member);
				if (!string.IsNullOrWhiteSpace(text))
					members[name!] = text!;
			}
		}
		catch
		{
			// A malformed or concurrently changing documentation file must never break the UI.
		}
		Cache[xmlPath] = new CacheEntry(info.LastWriteTimeUtc, info.Length, members);
		return members;
	}

	private static string? FormatMember(XElement member)
	{
		var parts = new List<string>();
		foreach (var child in member.Elements())
		{
			string local = child.Name.LocalName;
			string value = NormalizeWhitespace(child.Value);
			if (string.IsNullOrWhiteSpace(value))
				continue;
			switch (local)
			{
				case "summary":
				case "remarks":
				case "returns":
				case "value":
				case "example":
					parts.Add(value);
					break;
				case "param":
				case "typeparam":
					string? name = child.Attribute("name")?.Value;
					parts.Add(string.IsNullOrWhiteSpace(name) ? value : $"{name}: {value}");
					break;
				case "exception":
					string? cref = child.Attribute("cref")?.Value;
					parts.Add(string.IsNullOrWhiteSpace(cref) ? value : $"{cref}: {value}");
					break;
			}
		}
		return parts.Count == 0 ? null : string.Join("\n", parts);
	}

	private static string NormalizeWhitespace(string text)
	{
		if (string.IsNullOrWhiteSpace(text))
			return string.Empty;
		return Regex.Replace(text, @"\s+", " ").Trim();
	}

	private static string GetTypeDocName(TypeDef type)
	{
		TypeDef outermost = type;
		while (outermost.DeclaringType is not null)
			outermost = outermost.DeclaringType;
		var names = new Stack<string>();
		for (var current = type; current is not null; current = current.DeclaringType)
			names.Push(current.Name?.String ?? string.Empty);
		var sb = new StringBuilder();
		string ns = outermost.Namespace?.String ?? string.Empty;
		if (ns.Length > 0)
			sb.Append(ns).Append('.');
		bool first = true;
		while (names.Count > 0)
		{
			if (!first)
				sb.Append('.');
			sb.Append(names.Pop());
			first = false;
		}
		return sb.ToString();
	}

	private static string? GetMethodId(MethodDef method)
	{
		if (method.DeclaringType is null)
			return null;
		var sb = new StringBuilder("M:");
		sb.Append(GetTypeDocName(method.DeclaringType));
		sb.Append('.');
		sb.Append(method.Name?.String ?? string.Empty);
		if (method.GenericParameters.Count > 0)
			sb.Append("``").Append(method.GenericParameters.Count);
		AppendParameters(sb, method.MethodSig?.Params);
		return sb.ToString();
	}

	private static string GetPropertyId(PropertyDef property)
	{
		var sb = new StringBuilder("P:");
		sb.Append(GetTypeDocName(property.DeclaringType));
		sb.Append('.');
		sb.Append(property.Name?.String ?? string.Empty);
		AppendParameters(sb, property.PropertySig?.Params);
		return sb.ToString();
	}

	private static void AppendParameters(StringBuilder sb, IList<TypeSig>? parameters)
	{
		if (parameters is null || parameters.Count == 0)
			return;
		sb.Append('(');
		for (int i = 0; i < parameters.Count; i++)
		{
			if (i > 0)
				sb.Append(',');
			sb.Append(GetTypeSigDocName(parameters[i]));
		}
		sb.Append(')');
	}

	private static string GetTypeSigDocName(TypeSig? sig)
	{
		switch (sig)
		{
			case null:
				return string.Empty;
			case ByRefSig byRef:
				return GetTypeSigDocName(byRef.Next) + "@";
			case PinnedSig pinned:
				return GetTypeSigDocName(pinned.Next);
			case SZArraySig szArray:
				return GetTypeSigDocName(szArray.Next) + "[]";
			case ArraySig array:
				return GetTypeSigDocName(array.Next) + "[" + new string(',', Math.Max(0, (int)array.Rank - 1)) + "]";
			case PtrSig pointer:
				return GetTypeSigDocName(pointer.Next) + "*";
			case GenericInstSig genericInst:
			{
				string baseName = NormalizeDocTypeName(genericInst.GenericType?.FullName);
				var args = genericInst.GenericArguments;
				if (args is null || args.Count == 0)
					return baseName;
				var sb = new StringBuilder(baseName);
				sb.Append('{');
				for (int i = 0; i < args.Count; i++)
				{
					if (i > 0)
						sb.Append(',');
					sb.Append(GetTypeSigDocName(args[i]));
				}
				sb.Append('}');
				return sb.ToString();
			}
			case GenericVar genericVar:
				return "`" + genericVar.Number.ToString(System.Globalization.CultureInfo.InvariantCulture);
			case GenericMVar genericMVar:
				return "``" + genericMVar.Number.ToString(System.Globalization.CultureInfo.InvariantCulture);
			default:
				return NormalizeDocTypeName(sig.FullName ?? sig.TypeName);
		}
	}

	private static string NormalizeDocTypeName(string? name)
	{
		if (string.IsNullOrEmpty(name))
			return string.Empty;
		return name!.Replace('/', '.').Replace('+', '.').Replace('<', '{').Replace('>', '}');
	}
}
