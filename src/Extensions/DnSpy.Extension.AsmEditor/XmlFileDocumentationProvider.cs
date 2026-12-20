using System.Collections.Concurrent;
using System.Globalization;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;

namespace DnSpy.Extension.AsmEditor;

/// <summary>
/// Loads XML documentation comments from an assembly's adjacent .xml file so Roslyn IntelliSense
/// (completion descriptions and quick info) can show documentation for metadata symbols.
/// </summary>
internal sealed class XmlFileDocumentationProvider : DocumentationProvider
{
	private static readonly ConcurrentDictionary<string, XmlFileDocumentationProvider> Cache = new(StringComparer.OrdinalIgnoreCase);

	private readonly string _filePath;
	private readonly Lazy<Dictionary<string, string>> _members;

	private XmlFileDocumentationProvider(string filePath)
	{
		_filePath = filePath;
		_members = new Lazy<Dictionary<string, string>>(() => Load(filePath), LazyThreadSafetyMode.ExecutionAndPublication);
	}

	public static DocumentationProvider? TryCreate(string? assemblyPath)
	{
		if (string.IsNullOrWhiteSpace(assemblyPath))
			return null;
		try
		{
			var xmlPath = Path.ChangeExtension(assemblyPath, ".xml");
			if (!File.Exists(xmlPath))
				return null;
			var full = Path.GetFullPath(xmlPath);
			return Cache.GetOrAdd(full, static path => new XmlFileDocumentationProvider(path));
		}
		catch
		{
			return null;
		}
	}

	protected override string GetDocumentationForSymbol(
		string documentationMemberID,
		CultureInfo preferredCulture,
		CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		return _members.Value.TryGetValue(documentationMemberID, out var xml) ? xml : "";
	}

	private static Dictionary<string, string> Load(string path)
	{
		var result = new Dictionary<string, string>(StringComparer.Ordinal);
		try
		{
			var document = XDocument.Load(path, LoadOptions.PreserveWhitespace);
			foreach (var member in document.Descendants("member"))
			{
				var name = member.Attribute("name")?.Value;
				if (string.IsNullOrEmpty(name))
					continue;
				result[name!] = member.ToString(SaveOptions.DisableFormatting);
			}
		}
		catch
		{
			// A malformed documentation file should never break compilation or IntelliSense.
		}
		return result;
	}

	public override bool Equals(object? obj) =>
		obj is XmlFileDocumentationProvider other &&
		string.Equals(_filePath, other._filePath, StringComparison.OrdinalIgnoreCase);

	public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(_filePath);
}
