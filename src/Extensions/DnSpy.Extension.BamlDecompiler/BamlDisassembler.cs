using System.Globalization;
using System.Text;
using DnSpy.Extension.BamlDecompiler.Baml;

namespace DnSpy.Extension.BamlDecompiler;

/// <summary>Plain-text BAML record disassembler used by the DisassembleBaml option.</summary>
static class BamlDisassembler
{
	public static string Disassemble(BamlDocument document)
	{
		var sb = new StringBuilder();
		sb.AppendLine($"Signature:      {document.Signature}");
		sb.AppendLine($"ReaderVersion:  0x{document.ReaderVersion.Major:x2}, 0x{document.ReaderVersion.Minor:x2}");
		sb.AppendLine($"UpdaterVersion: 0x{document.UpdaterVersion.Major:x2}, 0x{document.UpdaterVersion.Minor:x2}");
		sb.AppendLine($"WriterVersion:  0x{document.WriterVersion.Major:x2}, 0x{document.WriterVersion.Minor:x2}");
		sb.AppendLine();
		foreach (var record in document) {
			sb.Append("0x");
			sb.Append(record.Position.ToString("X4", CultureInfo.InvariantCulture));
			sb.Append(": ");
			sb.Append(record.Type);
			var details = Describe(record);
			if (details.Length > 0) {
				sb.Append(' ');
				sb.Append(details);
			}
			sb.AppendLine();
		}
		return sb.ToString();
	}

	static string Describe(BamlRecord record) => record switch
	{
		XmlnsPropertyRecord r => $"Prefix={Quote(r.Prefix)} XmlNamespace={Quote(r.XmlNamespace)} AssemblyIds=[{string.Join(", ", r.AssemblyIds ?? Array.Empty<ushort>())}]",
		PresentationOptionsAttributeRecord r => $"Value={Quote(r.Value)} NameId=0x{r.NameId:X4}",
		PIMappingRecord r => $"XmlNamespace={Quote(r.XmlNamespace)} ClrNamespace={Quote(r.ClrNamespace)} AssemblyId=0x{r.AssemblyId:X4}",
		AssemblyInfoRecord r => $"AssemblyId=0x{r.AssemblyId:X4} AssemblyFullName={Quote(r.AssemblyFullName)}",
		PropertyWithConverterRecord r => $"AttributeId=0x{r.AttributeId:X4} Value={Quote(r.Value)} ConverterTypeId=0x{r.ConverterTypeId:X4}",
		PropertyRecord r => $"AttributeId=0x{r.AttributeId:X4} Value={Quote(r.Value)}",
		PropertyCustomRecord r => $"AttributeId=0x{r.AttributeId:X4} SerializerTypeId={r.SerializerTypeId} Data={r.Data?.Length ?? 0} bytes",
		DefAttributeRecord r => $"Value={Quote(r.Value)} NameId=0x{r.NameId:X4}",
		DefAttributeKeyStringRecord r => $"ValueId=0x{r.ValueId:X4} Shared={r.Shared} SharedSet={r.SharedSet}",
		TypeSerializerInfoRecord r => $"TypeId=0x{r.TypeId:X4} AssemblyId=0x{r.AssemblyId:X4} TypeFullName={Quote(r.TypeFullName)} SerializerTypeId=0x{r.SerializerTypeId:X4}",
		TypeInfoRecord r => $"TypeId=0x{r.TypeId:X4} AssemblyId=0x{r.AssemblyId:X4} TypeFullName={Quote(r.TypeFullName)}",
		AttributeInfoRecord r => $"AttributeId=0x{r.AttributeId:X4} OwnerTypeId=0x{r.OwnerTypeId:X4} Usage={r.AttributeUsage} Name={Quote(r.Name)}",
		StringInfoRecord r => $"StringId=0x{r.StringId:X4} Value={Quote(r.Value)}",
		TextWithConverterRecord r => $"Value={Quote(r.Value)} ConverterTypeId=0x{r.ConverterTypeId:X4}",
		TextRecord r => $"Value={Quote(r.Value)}",
		TextWithIdRecord r => $"ValueId=0x{r.ValueId:X4}",
		LiteralContentRecord r => $"Value={Quote(r.Value)}",
		RoutedEventRecord r => $"AttributeId=0x{r.AttributeId:X4} Value={Quote(r.Value)}",
		ClrEventRecord r => $"AttributeId=0x{r.AttributeId:X4} Value={Quote(r.Value)}",
		XmlAttributeRecord r => $"AttributeId=0x{r.AttributeId:X4} Name={Quote(r.Name)} Value={Quote(r.Value)} ConverterTypeId=0x{r.ConverterTypeId:X4}",
		ProcessingInstructionRecord r => $"Name={Quote(r.Name)} NameId=0x{r.NameId:X4} Value={Quote(r.Value)}",
		CommentRecord r => $"Value={Quote(r.Value)}",
		DefTagRecord r => $"Name={Quote(r.Name)} NameId=0x{r.NameId:X4} Value={Quote(r.Value)}",
		DocumentStartRecord r => $"LoadAsync={r.LoadAsync} MaxAsyncRecords={r.MaxAsyncRecords} DebugBaml={r.DebugBaml}",
		NamedElementStartRecord r => $"TypeId=0x{r.TypeId:X4} RuntimeName={Quote(r.RuntimeName)} Flags={r.Flags}",
		DefAttributeKeyTypeRecord r => $"TypeId=0x{r.TypeId:X4} Flags={r.Flags} Shared={r.Shared} SharedSet={r.SharedSet}",
		ElementStartRecord r => $"TypeId=0x{r.TypeId:X4} Flags={r.Flags}",
		ConnectionIdRecord r => $"ConnectionId={r.ConnectionId}",
		PropertyWithExtensionRecord r => $"AttributeId=0x{r.AttributeId:X4} Flags=0x{r.Flags:X4} ValueId=0x{r.ValueId:X4}",
		PropertyTypeReferenceRecord r => $"AttributeId=0x{r.AttributeId:X4} TypeId=0x{r.TypeId:X4}",
		PropertyStringReferenceRecord r => $"AttributeId=0x{r.AttributeId:X4} StringId=0x{r.StringId:X4}",
		PropertyWithStaticResourceIdRecord r => $"AttributeId=0x{r.AttributeId:X4} StaticResourceId={r.StaticResourceId}",
		ContentPropertyRecord r => $"AttributeId=0x{r.AttributeId:X4}",
		PropertyComplexStartRecord r => $"AttributeId=0x{r.AttributeId:X4}",
		ConstructorParameterTypeRecord r => $"TypeId=0x{r.TypeId:X4}",
		StaticResourceIdRecord r => $"StaticResourceId={r.StaticResourceId}",
		OptimizedStaticResourceRecord r => $"Flags=0x{r.Flags:X2} ValueId=0x{r.ValueId:X4}",
		LineNumberAndPositionRecord r => $"LineNumber={r.LineNumber} LinePosition={r.LinePosition}",
		LinePositionRecord r => $"LinePosition={r.LinePosition}",
		_ => "",
	};

	static string Quote(string? value) => value is null ? "null" : "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n") + "\"";
}
