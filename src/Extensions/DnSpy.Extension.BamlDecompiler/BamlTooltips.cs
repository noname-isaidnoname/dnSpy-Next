using System.Text.RegularExpressions;
using dnlib.DotNet;
using DnSpy.Core;
using DnSpy.Extension.BamlDecompiler.Baml;

namespace DnSpy.Extension.BamlDecompiler;

/// <summary>Reference span used for hover tooltips in BAML documents.</summary>
public sealed record BamlTooltipReference(int Line, int Column, int Length, string Kind, string Text);

public sealed partial class BamlDecompilerExtension
{
	/// <summary>
	/// Builds reference spans (string/assembly/record/resource/type/attribute) for rendered BAML
	/// XAML or disassembly text, using the existing document viewer tooltip infrastructure.
	/// </summary>
	public IReadOnlyList<BamlTooltipReference> GetTooltipReferences(LoadedAssembly? assembly, byte[] bamlBytes, string? renderedText, bool disassemble, CancellationToken cancellationToken = default) =>
		GetTooltipReferencesForModule(assembly, assembly?.Module, bamlBytes, renderedText, disassemble, cancellationToken);

	public IReadOnlyList<BamlTooltipReference> GetTooltipReferencesForModule(LoadedAssembly? assembly, ModuleDef? module, byte[] bamlBytes, string? renderedText, bool disassemble, CancellationToken cancellationToken = default)
	{
		if (bamlBytes is null || bamlBytes.Length == 0 || string.IsNullOrEmpty(renderedText))
			return Array.Empty<BamlTooltipReference>();
		BamlDocument document;
		try {
			using var stream = new MemoryStream(bamlBytes, writable: false);
			if (!BamlReader.IsBamlHeader(stream))
				return Array.Empty<BamlTooltipReference>();
			stream.Position = 0;
			document = BamlReader.ReadDocument(stream, cancellationToken);
		}
		catch {
			return Array.Empty<BamlTooltipReference>();
		}

		if (disassemble)
		{
			// The disassembler records exact reference spans (record names, resolved type /
			// attribute / assembly / string / resource IDs and string values) while emitting text.
			var built = BamlDisassembler.Build(document, module ?? assembly?.Module);
			if (string.Equals(built.Text, renderedText, StringComparison.Ordinal) && built.References.Count > 0)
				return built.References;
		}

		var tokens = new List<(string Token, string Kind, string Text)>();
		var typeNames = new Dictionary<ushort, string>();
		foreach (var rec in document) {
			if (rec is TypeInfoRecord ti && !string.IsNullOrEmpty(ti.TypeFullName))
				typeNames[ti.TypeId] = ti.TypeFullName;
		}
		foreach (var rec in document) {
			cancellationToken.ThrowIfCancellationRequested();
			switch (rec) {
				case StringInfoRecord s when !string.IsNullOrEmpty(s.Value):
					tokens.Add((s.Value, "String", s.Value));
					break;
				case AssemblyInfoRecord a when !string.IsNullOrEmpty(a.AssemblyFullName):
					tokens.Add((a.AssemblyFullName, "Assembly", a.AssemblyFullName));
					var comma = a.AssemblyFullName.IndexOf(',');
					var shortName = (comma >= 0 ? a.AssemblyFullName[..comma] : a.AssemblyFullName).Trim();
					if (shortName.Length > 0 && !string.Equals(shortName, a.AssemblyFullName, StringComparison.Ordinal))
						tokens.Add((shortName, "Assembly", a.AssemblyFullName));
					break;
				case TypeInfoRecord t when !string.IsNullOrEmpty(t.TypeFullName):
					tokens.Add((t.TypeFullName.Replace('/', '+'), "Type", t.TypeFullName));
					var leaf = t.TypeFullName.Replace('/', '+');
					var dot = leaf.LastIndexOf('.');
					if (dot >= 0 && dot + 1 < leaf.Length)
						tokens.Add((leaf[(dot + 1)..], "Type", t.TypeFullName));
					break;
				case AttributeInfoRecord attr when !string.IsNullOrEmpty(attr.Name):
					var owner = typeNames.TryGetValue(attr.OwnerTypeId, out var ownerName) ? ownerName : "";
					tokens.Add((attr.Name, "Attribute", string.IsNullOrEmpty(owner) ? attr.Name : owner + "." + attr.Name));
					break;
				case PIMappingRecord pi when !string.IsNullOrEmpty(pi.ClrNamespace):
					tokens.Add((pi.ClrNamespace, "Namespace", pi.ClrNamespace));
					break;
				case PIMappingRecord pi2 when !string.IsNullOrEmpty(pi2.XmlNamespace):
					tokens.Add((pi2.XmlNamespace, "Namespace", pi2.XmlNamespace));
					break;
			}
		}

		var distinctTokens = tokens
			.Where(t => !string.IsNullOrWhiteSpace(t.Token))
			.GroupBy(t => (t.Token, t.Kind))
			.Select(g => (g.Key.Token, g.Key.Kind, g.First().Text))
			.OrderByDescending(t => t.Token.Length)
			.ToList();
		var templateTokens = new List<(string Token, string Kind, string Text)>();
		if (disassemble)
			templateTokens.AddRange(distinctTokens.Take(400));

		var result = new List<BamlTooltipReference>();
		var lines = renderedText!.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
		var recordRegex = new Regex(@"^\s*0x([0-9A-Fa-f]+):\s+([A-Za-z0-9_]+)", RegexOptions.Compiled);
		var resourceRegex = new Regex(@"\{(?:StaticResource|DynamicResource)\s+([A-Za-z_][A-Za-z0-9_.]*)", RegexOptions.Compiled);
		var xClassRegex = new Regex(@"x:Class\s*=\s*""([^""]+)""", RegexOptions.Compiled);
		var markupTypeRegex = new Regex(@"\{x:Type\s+(?:[A-Za-z_][A-Za-z0-9_]*:)?([A-Za-z_][A-Za-z0-9_.+]*)", RegexOptions.Compiled);
		var staticRegex = new Regex(@"\{x:Static\s+(?:([A-Za-z_][A-Za-z0-9_]*):)?([A-Za-z_][A-Za-z0-9_.+]*)\s*\.\s*([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.Compiled);
		var xmlnsRegex = new Regex(@"xmlns:[A-Za-z_][A-Za-z0-9_]*\s*=\s*""clr-namespace:([^;""]+)", RegexOptions.Compiled);

		for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++) {
			cancellationToken.ThrowIfCancellationRequested();
			var line = lines[lineIndex];
			if (line.Length == 0)
				continue;
			var added = new List<BamlTooltipReference>();
			void Add(int column, int length, string kind, string text)
			{
				if (column < 0 || length <= 0 || column + length > line.Length)
					return;
				if (added.Any(a => column < a.Column + a.Length && a.Column < column + length))
					return;
				added.Add(new BamlTooltipReference(lineIndex, column, length, kind, text));
			}

			if (disassemble) {
				var rm = recordRegex.Match(line);
				if (rm.Success)
					Add(rm.Groups[2].Index, rm.Groups[2].Length, "BAML record", $"{rm.Groups[2].Value} at position 0x{rm.Groups[1].Value}");
			}
			foreach (var (token, kind, text) in templateTokens) {
				int searchFrom = 0;
				while (searchFrom < line.Length) {
					int index = line.IndexOf(token, searchFrom, StringComparison.Ordinal);
					if (index < 0)
						break;
					Add(index, token.Length, kind, text);
					searchFrom = index + Math.Max(1, token.Length);
					if (kind is "String" or "Attribute")
						break; // avoid filling the line with duplicate short-token spans
				}
			}
			foreach (Match m in resourceRegex.Matches(line))
				Add(m.Groups[1].Index, m.Groups[1].Length, "Resource", m.Groups[1].Value);
			foreach (Match m in xClassRegex.Matches(line))
				Add(m.Groups[1].Index, m.Groups[1].Length, "Type", m.Groups[1].Value);
			foreach (Match m in markupTypeRegex.Matches(line))
				Add(m.Groups[1].Index, m.Groups[1].Length, "Type", m.Groups[1].Value);
			foreach (Match m in staticRegex.Matches(line)) {
				var member = m.Groups[2].Value + "." + m.Groups[3].Value;
				Add(m.Groups[2].Index, (m.Groups[3].Index + m.Groups[3].Length) - m.Groups[2].Index, "Attribute", member);
			}
			foreach (Match m in xmlnsRegex.Matches(line))
				Add(m.Groups[1].Index, m.Groups[1].Length, "Namespace", m.Groups[1].Value);

			result.AddRange(added.OrderBy(a => a.Column));
		}
		return result;
	}
}
