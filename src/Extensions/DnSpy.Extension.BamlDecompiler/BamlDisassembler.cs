using System.Globalization;
using System.Text;
using dnlib.DotNet;
using DnSpy.Extension.BamlDecompiler.Baml;

namespace DnSpy.Extension.BamlDecompiler;

/// <summary>Text BAML record disassembler with resolved reference metadata for tooltips.</summary>
static class BamlDisassembler
{
	internal sealed record Result(string Text, IReadOnlyList<BamlTooltipReference> References);

	public static string Disassemble(BamlDocument document) => Build(document, null).Text;

	internal static Result Build(BamlDocument document, ModuleDef? module)
	{
		var types = new BamlTypeSystem(document, module);
		var assemblyNames = new Dictionary<ushort, string>();
		foreach (var rec in document)
			if (rec is AssemblyInfoRecord ai && ai.AssemblyFullName is not null)
				assemblyNames[ai.AssemblyId] = ai.AssemblyFullName;
		foreach (var rec in document)
			if (rec is PIMappingRecord pi)
				assemblyNames.TryAdd(pi.AssemblyId, types.ResolveAssembly(pi.AssemblyId).FullName);

		var builder = new Builder();
		builder.Line("Signature:      " + QuoteToken(document.Signature ?? "", "String", document.Signature ?? ""));
		builder.Line($"ReaderVersion:  0x{document.ReaderVersion.Major:x2}, 0x{document.ReaderVersion.Minor:x2}");
		builder.Line($"UpdaterVersion: 0x{document.UpdaterVersion.Major:x2}, 0x{document.UpdaterVersion.Minor:x2}");
		builder.Line($"WriterVersion:  0x{document.WriterVersion.Major:x2}, 0x{document.WriterVersion.Minor:x2}");
		builder.Line($"RecordCount:    {document.Count.ToString(CultureInfo.InvariantCulture)}");
		builder.Line();

		string AssemblyText(ushort id)
		{
			if (id == 0xffff)
				return "PresentationFramework, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";
			if (assemblyNames.TryGetValue(id, out var full))
				return full;
			return types.ResolveAssembly(id).FullName;
		}
		string TypeText(ushort id)
		{
			try
			{
				var info = types.ResolveType(id);
				var full = info.FullReflectionName;
				if (string.IsNullOrEmpty(full))
					full = string.IsNullOrEmpty(info.ClrNamespace) ? info.Name : info.ClrNamespace + "." + info.Name;
				return string.IsNullOrEmpty(full) ? $"type 0x{id:X4}" : full;
			}
			catch
			{
				return $"type 0x{id:X4}";
			}
		}
		string AttributeText(ushort id)
		{
			try
			{
				var prop = types.ResolveProperty(id);
				var owner = prop.Owner is null ? "" : (string.IsNullOrEmpty(prop.Owner.FullReflectionName) ? prop.Owner.Name : prop.Owner.FullReflectionName);
				var name = prop.Name ?? "";
				return owner.Length > 0 ? owner + "." + name : name;
			}
			catch
			{
				return $"attribute 0x{id:X4}";
			}
		}
		string StringText(ushort id)
		{
			try { return types.ResolveString(id); }
			catch { return ""; }
		}
		string ResourceText(ushort id)
		{
			try
			{
				var resId = BamlUtils.GetKnownResourceIdFromBamlId(id, out bool isKey);
				var res = types.GetKnownResource(resId);
				if (string.IsNullOrEmpty(res.TypeName))
					return $"Resource_{resId}";
				return isKey ? res.TypeName + "." + res.KeyName : res.TypeName + "." + res.PropertyName;
			}
			catch
			{
				return $"resource 0x{id:X4}";
			}
		}

		void AssemblyId(ushort id)
		{
			builder.Token($"0x{id:x4}", "Assembly", AssemblyText(id));
		}
		void TypeId(ushort id)
		{
			builder.Token($"0x{id:x4}", "Type", TypeText(id));
		}
		void AttributeId(ushort id)
		{
			builder.Token($"0x{id:x4}", "Attribute", AttributeText(id));
		}
		void StringId(ushort id, string? definitionText = null)
		{
			var text = definitionText ?? StringText(id);
			builder.Token($"0x{id:x4}", "String", text);
		}
		void ResourceId(ushort id)
		{
			builder.Token($"0x{id:x4}", "Resource", ResourceText(id));
		}
		void WriterInline(string label, ushort id, Action<ushort> write, bool comma = true)
		{
			builder.Text(label + "=");
			write(id);
			if (comma)
				builder.Text(", ");
		}
		void WriteStringField(string label, string? value, string? tooltipKind = "String", string? tooltipText = null, bool comma = true)
		{
			builder.Text(label + "=");
			builder.Token(Quote(value), tooltipKind ?? "String", tooltipText ?? value ?? "null");
			if (comma)
				builder.Text(", ");
		}

		foreach (var record in document)
		{
			builder.StartRecord(record.Position, record.Type.ToString(), record);
			switch (record)
			{
			case XmlnsPropertyRecord r:
				WriteStringField("Prefix", r.Prefix);
				WriteStringField("XmlNamespace", r.XmlNamespace);
				builder.Text("AssemblyIds=[");
				if (r.AssemblyIds is not null)
				{
					for (int i = 0; i < r.AssemblyIds.Length; i++)
					{
						if (i > 0) builder.Text(", ");
						AssemblyId(r.AssemblyIds[i]);
					}
				}
				builder.Text("]");
				break;
			case PresentationOptionsAttributeRecord r:
				WriteStringField("Value", r.Value);
				builder.Text("NameId=");
				StringId(r.NameId);
				break;
			case PIMappingRecord r:
				WriteStringField("XmlNamespace", r.XmlNamespace);
				WriteStringField("ClrNamespace", r.ClrNamespace);
				WriterInline("AssemblyId", r.AssemblyId, AssemblyId, comma: false);
				break;
			case AssemblyInfoRecord r:
				WriterInline("AssemblyId", r.AssemblyId, AssemblyId);
				WriteStringField("AssemblyFullName", r.AssemblyFullName, "Assembly", r.AssemblyFullName, comma: false);
				break;
			case PropertyWithConverterRecord r:
				builder.Text("AttributeId=");
				AttributeId(r.AttributeId);
				builder.Text(", ");
				WriteStringField("Value", r.Value);
				builder.Text("ConverterTypeId=");
				TypeId(r.ConverterTypeId);
				break;
			case PropertyRecord r:
				builder.Text("AttributeId=");
				AttributeId(r.AttributeId);
				builder.Text(", ");
				WriteStringField("Value", r.Value, comma: false);
				break;
			case PropertyCustomRecord r:
				builder.Text("AttributeId=");
				AttributeId(r.AttributeId);
				builder.Text($", IsValueTypeId={(r.IsValueTypeId ? "true" : "false")}, SerializerType={((KnownTypes)r.SerializerTypeId)}, Data=");
				if (r.Data is not null)
					foreach (var b in r.Data)
						builder.Text(b.ToString("x2", CultureInfo.InvariantCulture));
				break;
			case DefAttributeRecord r:
				WriteStringField("Value", r.Value);
				builder.Text("NameId=");
				StringId(r.NameId);
				break;
			case DefAttributeKeyStringRecord r:
				builder.Text("ValueId=");
				StringId(r.ValueId);
				builder.Text($", Shared={r.Shared}, SharedSet={r.SharedSet}");
				break;
			case TypeSerializerInfoRecord r:
				builder.Text("TypeId=");
				TypeId(r.TypeId);
				builder.Text(", AssemblyId=");
				AssemblyId(r.AssemblyId);
				builder.Text(", TypeFullName=");
				builder.Token(Quote(r.TypeFullName), "Type", r.TypeFullName ?? "null");
				builder.Text(", SerializerTypeId=");
				TypeId(r.SerializerTypeId);
				break;
			case TypeInfoRecord r:
				builder.Text("TypeId=");
				TypeId(r.TypeId);
				builder.Text(", AssemblyId=");
				AssemblyId(r.AssemblyId);
				builder.Text(", TypeFullName=");
				builder.Token(Quote(r.TypeFullName), "Type", r.TypeFullName ?? "null");
				break;
			case AttributeInfoRecord r:
				builder.Text("AttributeId=");
				AttributeId(r.AttributeId);
				builder.Text(", OwnerTypeId=");
				TypeId(r.OwnerTypeId);
				var usage = r.AttributeUsage switch
				{
					BamlAttributeUsage.Default => "Default",
					BamlAttributeUsage.XmlLang => "XmlLang",
					BamlAttributeUsage.XmlSpace => "XmlSpace",
					BamlAttributeUsage.RuntimeName => "RuntimeName",
					_ => "0x" + ((byte)r.AttributeUsage).ToString("x2", CultureInfo.InvariantCulture),
				};
				builder.Text($", AttributeUsage={usage}, Name=");
				builder.Token(Quote(r.Name), "Attribute", (TypeText(r.OwnerTypeId) + "." + (r.Name ?? "")).TrimStart('.'));
				break;
			case StringInfoRecord r:
				builder.Text("StringId=");
				StringId(r.StringId, r.Value);
				builder.Text(", Value=");
				builder.Token(Quote(r.Value), "String", r.Value ?? "null");
				break;
			case TextWithConverterRecord r:
				WriteStringField("Value", r.Value);
				builder.Text("ConverterTypeId=");
				TypeId(r.ConverterTypeId);
				break;
			case TextRecord r:
				WriteStringField("Value", r.Value, comma: false);
				break;
			case TextWithIdRecord r:
				builder.Text("ValueId=");
				StringId(r.ValueId);
				break;
			case LiteralContentRecord r:
				WriteStringField("Value", r.Value);
				builder.Text($"Reserved0=0x{r.Reserved0:x8}, Reserved1=0x{r.Reserved1:x8}");
				break;
			case RoutedEventRecord r:
				builder.Text("AttributeId=");
				AttributeId(r.AttributeId);
				builder.Text(", ");
				WriteStringField("Value", r.Value, comma: false);
				break;
			case ClrEventRecord r:
				builder.Text("AttributeId=");
				AttributeId(r.AttributeId);
				builder.Text(", ");
				WriteStringField("Value", r.Value, comma: false);
				break;
			case XmlAttributeRecord r:
				builder.Text("AttributeId=");
				if (r.AttributeId != 0) AttributeId(r.AttributeId); else builder.Text("0x0000");
				builder.Text(", Name=");
				builder.Token(Quote(r.Name), "String", r.Name ?? "null");
				builder.Text(", ");
				WriteStringField("Value", r.Value);
				builder.Text("ConverterTypeId=");
				TypeId(r.ConverterTypeId);
				break;
			case ProcessingInstructionRecord r:
				WriteStringField("Name", r.Name);
				builder.Text("NameId=");
				StringId(r.NameId);
				builder.Text(", ");
				WriteStringField("Value", r.Value, comma: false);
				break;
			case CommentRecord r:
				WriteStringField("Value", r.Value, comma: false);
				break;
			case DefTagRecord r:
				WriteStringField("Name", r.Name);
				builder.Text("NameId=");
				StringId(r.NameId);
				builder.Text(", ");
				WriteStringField("Value", r.Value, comma: false);
				break;
			case DocumentStartRecord r:
				builder.Text($"LoadAsync={r.LoadAsync}, MaxAsyncRecords={r.MaxAsyncRecords}, DebugBaml={r.DebugBaml}");
				break;
			case NamedElementStartRecord r:
				builder.Text("TypeId=");
				TypeId(r.TypeId);
				builder.Text($", Flags={FormatElementFlags(r.Flags)}, RuntimeName={Quote(r.RuntimeName)}");
				break;
			case DefAttributeKeyTypeRecord r:
				builder.Text("TypeId=");
				TypeId(r.TypeId);
				builder.Text($", Flags={FormatElementFlags(r.Flags)}, Shared={r.Shared}, SharedSet={r.SharedSet}");
				break;
			case ElementStartRecord r:
				builder.Text("TypeId=");
				TypeId(r.TypeId);
				builder.Text($", Flags={FormatElementFlags(r.Flags)}");
				break;
			case ConnectionIdRecord r:
				builder.Text($"ConnectionId={r.ConnectionId}");
				break;
			case PropertyWithExtensionRecord r:
				builder.Text("AttributeId=");
				AttributeId(r.AttributeId);
				builder.Text($", Flags=0x{r.Flags:X4}, ValueId=");
				if (r.IsValueTypeExtension)
					TypeId(r.ValueId);
				else if (r.IsValueStaticExtension)
				{
					if (r.ValueId > 0x7fff)
						ResourceId(r.ValueId);
					else
						AttributeId(r.ValueId);
				}
				else
					builder.Text($"0x{r.ValueId:x4}");
				break;
			case PropertyTypeReferenceRecord r:
				builder.Text("AttributeId=");
				AttributeId(r.AttributeId);
				builder.Text(", TypeId=");
				TypeId(r.TypeId);
				break;
			case PropertyStringReferenceRecord r:
				builder.Text("AttributeId=");
				AttributeId(r.AttributeId);
				builder.Text(", StringId=");
				StringId(r.StringId);
				break;
			case PropertyWithStaticResourceIdRecord r:
				builder.Text("AttributeId=");
				AttributeId(r.AttributeId);
				builder.Text($", StaticResourceId={r.StaticResourceId}");
				break;
			case ContentPropertyRecord r:
				builder.Text("AttributeId=");
				AttributeId(r.AttributeId);
				break;
			case PropertyComplexStartRecord r:
				builder.Text("AttributeId=");
				AttributeId(r.AttributeId);
				break;
			case ConstructorParameterTypeRecord r:
				builder.Text("TypeId=");
				TypeId(r.TypeId);
				break;
			case StaticResourceIdRecord r:
				builder.Text($"StaticResourceId={r.StaticResourceId}");
				break;
			case OptimizedStaticResourceRecord r:
				builder.Text($"Flags=0x{r.Flags:X2}, ValueId=");
				if (r.IsValueTypeExtension)
					TypeId(r.ValueId);
				else if (r.IsValueStaticExtension)
				{
					if (r.ValueId > 0x7fff)
						ResourceId(r.ValueId);
					else
						AttributeId(r.ValueId);
				}
				else
					StringId(r.ValueId);
				break;
			case LineNumberAndPositionRecord r:
				builder.Text($"LineNumber=0x{r.LineNumber:x4}, LinePosition=0x{r.LinePosition:x4}");
				break;
			case LinePositionRecord r:
				builder.Text($"LinePosition=0x{r.LinePosition:x4}");
				break;
			default:
				break;
			}
			builder.EndRecord();
		}
		return new Result(builder.ToString(), builder.References);
	}

	static string FormatElementFlags(ElementStartRecordFlags flags)
	{
		if (flags == 0)
			return "0";
		var parts = new List<string>();
		if ((flags & ElementStartRecordFlags.CreateUsingTypeConverter) != 0)
			parts.Add("CreateUsingTypeConverter");
		if ((flags & ElementStartRecordFlags.IsInjected) != 0)
			parts.Add("IsInjected");
		var rest = flags & ~(ElementStartRecordFlags.CreateUsingTypeConverter | ElementStartRecordFlags.IsInjected);
		if (rest != 0)
			parts.Add("0x" + ((byte)rest).ToString("x2", CultureInfo.InvariantCulture));
		return string.Join(" | ", parts);
	}

	static string Quote(string? value) => value is null ? "null" : "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n") + "\"";

	const string QuoteTokenPrefix = "\"";

	static string QuoteToken(string value, string kind, string tooltip) => "\"" + value + "\"";

	private sealed class Builder
	{
		private readonly StringBuilder _sb = new();
		private readonly List<BamlTooltipReference> _refs = new();
		private int _line;
		private int _col;
		private int _lastTokenStart = -1;
		private int _lastTokenLength;

		public IReadOnlyList<BamlTooltipReference> References => _refs;

		public void Line(string text = "")
		{
			Append(text);
			Append("\n");
		}

		public void Text(string text) => Append(text);

		public void Token(string text, string kind, string tooltip)
		{
			var col = _col;
			_lastTokenStart = col;
			_lastTokenLength = text.Length;
			Append(text);
			if (text.Length > 0)
				_refs.Add(new BamlTooltipReference(_line, col, text.Length, kind, tooltip));
		}

		public void ReplaceLastWithToken(string text, string kind, string tooltip)
		{
			// The previous Text() write is the raw token; add a tooltip; used by fields whose
			// label formatting already emitted text.
			Append("");
			var col = Math.Max(0, _col - text.Length);
			_refs.Add(new BamlTooltipReference(_line, col, text.Length, kind, tooltip));
		}

		public void StartRecord(long position, string recordType, BamlRecord record)
		{
			Append("0x" + position.ToString("X4", CultureInfo.InvariantCulture) + ": ");
			Token(recordType, "BAML record", $"{recordType} at position 0x{position:x}");
			Append(" ");
		}

		public void EndRecord()
		{
			// Trim trailing ", " separator on this line and append newline.
			if (_sb.Length >= 2 && _sb[^2] == ',' && _sb[^1] == ' ')
			{
				_sb.Length -= 2;
				_col -= 2;
				RemoveRefsAfterColumn(_line, _col);
			}
			else if (_sb.Length >= 1 && _sb[^1] == ' ')
			{
				_sb.Length -= 1;
				_col -= 1;
			}
			Append("\n");
		}

		private void RemoveRefsAfterColumn(int line, int col)
		{
			for (int i = _refs.Count - 1; i >= 0; i--)
			{
				var r = _refs[i];
				if (r.Line > line || (r.Line == line && r.Column >= col))
					_refs.RemoveAt(i);
				else
					break;
			}
		}

		private void Append(string text)
		{
			_sb.Append(text);
			foreach (var ch in text)
			{
				if (ch == '\n')
				{
					_line++;
					_col = 0;
				}
				else
				{
					_col++;
				}
			}
		}

		public override string ToString() => _sb.ToString();
	}
}
