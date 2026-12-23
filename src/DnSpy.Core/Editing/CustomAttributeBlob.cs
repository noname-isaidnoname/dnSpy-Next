using System.Globalization;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Emit;

namespace DnSpy.Core;

public sealed partial class MetadataEditor
{
	private sealed class CaNode
	{
		public TypeSig Type = null!;
		public object? Value; // null, primitive, string, TypeSig, List<CaNode>, CaStructNode
	}

	private sealed class CaStructNode
	{
		public TypeDef Type = null!;
		public List<(FieldDef Field, CaNode Value)> Fields = new();
	}

	private static bool IsStructSig(ModuleDef module, TypeSig? sig, out TypeDef? typeDef)
	{
		typeDef = null;
		if (sig is null)
			return false;
		sig = sig.RemovePinnedAndModifiers();
		if (sig is CorLibTypeSig)
			return false;
		if (sig is not TypeDefOrRefSig tdr)
			return false;
		var name = tdr.FullName;
		if (name is "System.Type" or "System.String" or "System.Object")
			return false;
		typeDef = tdr.TypeDefOrRef?.ResolveTypeDef();
		return typeDef is { IsValueType: true, IsEnum: false };
	}

	private static bool OptionMentionsStruct(ModuleDef module, TypeNameParserContext ctx, TypeSig declared, CustomAttributeArgumentOptions? arg)
	{
		if (arg is null)
			return false;
		if (IsStructSig(module, declared, out _))
			return true;
		if (arg.Fields is not null || arg.Elements is not null)
			return true;
		var sig = declared.RemovePinnedAndModifiers();
		if (sig is CorLibTypeSig { ElementType: ElementType.Object })
		{
			if (!string.IsNullOrWhiteSpace(arg.Type) &&
				!string.Equals(arg.Type.Trim(), "System.Object", StringComparison.OrdinalIgnoreCase) &&
				!string.Equals(arg.Type.Trim(), "object", StringComparison.OrdinalIgnoreCase))
			{
				try
				{
					var concrete = ctx.ParseTypeSig(arg.Type, allowVoid: false);
					if (IsStructSig(module, concrete, out _) || OptionMentionsStruct(module, ctx, concrete, new CustomAttributeArgumentOptions { Type = arg.Type, Value = arg.Value }))
						return true;
				}
				catch (TypeNameParseException)
				{
				}
			}
		}
		if (sig is SZArraySig arr && arg.Elements is not null)
			return arg.Elements.Any(e => OptionMentionsStruct(module, ctx, arr.Next, e) ||
				!string.IsNullOrWhiteSpace(e.Type) && TrySig(ctx, e.Type!) is { } es && IsStructSig(module, es, out _));
		return false;
	}

	private static TypeSig? TrySig(TypeNameParserContext ctx, string text)
	{
		try { return ctx.ParseTypeSig(text, allowVoid: false); }
		catch { return null; }
	}

	private static bool NamedMentionsStruct(ModuleDef module, TypeNameParserContext ctx, CustomAttributeNamedArgumentOptions na)
	{
		var sig = TrySig(ctx, na.Type);
		if (sig is null)
			return false;
		if (IsStructSig(module, sig, out _))
			return true;
		if (na.Argument is not null && OptionMentionsStruct(module, ctx, sig, na.Argument))
			return true;
		var s = sig.RemovePinnedAndModifiers();
		if (s is CorLibTypeSig { ElementType: ElementType.Object } && !string.IsNullOrWhiteSpace(na.Argument?.Type))
		{
			var concrete = TrySig(ctx, na.Argument!.Type!);
			if (concrete is not null && IsStructSig(module, concrete, out _))
				return true;
		}
		return false;
	}

	private static TypeDef ResolveStructType(TypeSig sig, string what)
	{
		var s = sig.RemovePinnedAndModifiers();
		if (s is TypeDefOrRefSig tdr && tdr.TypeDefOrRef?.ResolveTypeDef() is { } td && td.IsValueType && !td.IsEnum)
			return td;
		throw new MetadataEditException($"{what}: type '{sig.FullName}' is not a struct value type.");
	}

	private static CaNode ParseCaNode(ModuleDef module, TypeNameParserContext ctx, TypeSig declaredType, string? explicitTypeText, string valueText,
		CustomAttributeArgumentOptions? option, string what, int depth = 0)
	{
		if (depth > 24)
			throw new MetadataEditException($"{what}: custom attribute value nesting is too deep.");
		valueText ??= "";
		var sig = declaredType.RemovePinnedAndModifiers();
		if (sig is SZArraySig arraySig)
		{
			var elemType = arraySig.Next.RemovePinnedAndModifiers();
			var items = new List<CaNode>();
			if (option?.Elements is not null)
			{
				foreach (var e in option.Elements)
				{
					var esig = elemType;
					if (elemType is CorLibTypeSig { ElementType: ElementType.Object } && !string.IsNullOrWhiteSpace(e.Type) &&
						!string.Equals(e.Type.Trim(), "System.Object", StringComparison.OrdinalIgnoreCase) &&
						!string.Equals(e.Type.Trim(), "object", StringComparison.OrdinalIgnoreCase))
						esig = ParseTypeSig(ctx, e.Type, $"{what} element type", allowVoid: false);
					items.Add(ParseCaNode(module, ctx, esig, elemType.ElementType == ElementType.Object ? e.Type : explicitTypeText, e.Value, e, what, depth + 1));
				}
				return new CaNode { Type = arraySig, Value = items };
			}
			var text = valueText.Trim();
			if (text.Length == 0 || string.Equals(text, "null", StringComparison.OrdinalIgnoreCase))
				return new CaNode { Type = arraySig, Value = null };
			if (!(text.StartsWith('[') && text.EndsWith(']')))
				throw new MetadataEditException($"{what}: array values must be written as [a, b, ...] or populated via Elements.");
			var inner = text[1..^1].Trim();
			foreach (var itemText in SplitCustomAttributeList(inner))
			{
				var itemSig = elemType;
				var itemExplicit = elemType.ElementType == ElementType.Object ? explicitTypeText : null;
				items.Add(ParseCaNode(module, ctx, itemSig, itemExplicit, itemText, null, what, depth + 1));
			}
			return new CaNode { Type = arraySig, Value = items };
		}

		if (IsStructSig(module, sig, out var structDef))
		{
			var td = structDef ?? ResolveStructType(sig, what);
			var structNode = new CaStructNode { Type = td };
			var suppliedFields = option?.Fields;
			Dictionary<string, string>? textFields = null;
			var structText = (option?.Value ?? valueText ?? "").Trim();
			if (suppliedFields is null && structText.Length > 0)
			{
				if (!(structText.StartsWith('{') && structText.EndsWith('}')))
					throw new MetadataEditException($"{what}: struct values must be written as {{ F1=v1, F2=v2 }}.");
				textFields = new Dictionary<string, string>(StringComparer.Ordinal);
				var inner = structText[1..^1].Trim();
				if (inner.Length > 0)
				{
					foreach (var part in SplitCustomAttributeList(inner))
					{
						var eq = FindTopLevelEquals(part);
						if (eq <= 0)
							throw new MetadataEditException($"{what}: invalid struct field assignment '{part}'. Expected 'Name = value'.");
						var fieldName = part[..eq].Trim();
						var fieldValue = part[(eq + 1)..].Trim();
						if (fieldName.Length == 0)
							throw new MetadataEditException($"{what}: empty struct field name.");
						if (!textFields.TryAdd(fieldName, fieldValue))
							throw new MetadataEditException($"{what}: duplicate struct field '{fieldName}'.");
					}
				}
			}
			var fields = td.Fields.Where(f => !f.IsStatic).ToList();
			foreach (var field in fields)
			{
				var fieldName = field.Name?.String ?? "";
				CustomAttributeNamedArgumentOptions? fieldOpt = null;
				if (suppliedFields is not null)
				{
					var index = fields.IndexOf(field);
					fieldOpt = suppliedFields.FirstOrDefault(f => string.Equals((f.Name ?? "").Trim(), fieldName, StringComparison.Ordinal));
					if (fieldOpt is null && index < suppliedFields.Count && string.IsNullOrWhiteSpace(suppliedFields[index].Name))
						fieldOpt = suppliedFields[index];
				}
				string? fieldValueText;
				if (fieldOpt is not null)
					fieldValueText = fieldOpt.Argument?.Value ?? fieldOpt.Value;
				else if (textFields is not null && textFields.TryGetValue(fieldName, out var tf))
					fieldValueText = tf;
				else
					fieldValueText = null; // default value
				var fieldSig = field.FieldSig?.Type ?? module.CorLibTypes.Object;
				CaNode fieldNode;
				if (fieldValueText is null && fieldOpt?.Argument is null)
					fieldNode = CreateDefaultCaNode(module, fieldSig, depth + 1);
				else
					fieldNode = ParseStructFieldNode(module, ctx, fieldSig, fieldOpt, fieldValueText, $"{what} field '{fieldName}'", depth + 1);
				structNode.Fields.Add((field, fieldNode));
			}
			if (textFields is not null)
			{
				foreach (var key in textFields.Keys)
				{
					if (!fields.Any(f => string.Equals(f.Name?.String, key, StringComparison.Ordinal)))
						throw new MetadataEditException($"{what}: struct '{td.FullName}' has no field named '{key}'.");
				}
			}
			return new CaNode { Type = sig, Value = structNode };
		}

		if (sig is CorLibTypeSig corLib)
		{
			switch (corLib.ElementType)
			{
			case ElementType.String:
				return new CaNode { Type = sig, Value = UnquoteAttributeString(valueText) };
			case ElementType.Boolean:
			{
				var t = valueText.Trim();
				if (bool.TryParse(t, out var b)) return new CaNode { Type = sig, Value = b };
				if (t == "1") return new CaNode { Type = sig, Value = true };
				if (t == "0") return new CaNode { Type = sig, Value = false };
				throw new MetadataEditException($"{what}: '{valueText}' is not a valid Boolean value.");
			}
			case ElementType.Char:
			case ElementType.I1:
			case ElementType.U1:
			case ElementType.I2:
			case ElementType.U2:
			case ElementType.I4:
			case ElementType.U4:
			case ElementType.I8:
			case ElementType.U8:
			case ElementType.R4:
			case ElementType.R8:
				return new CaNode { Type = sig, Value = ParsePrimitiveElement(corLib.ElementType, valueText, what) };
			case ElementType.Object:
			{
				if (!string.IsNullOrWhiteSpace(explicitTypeText) &&
					!string.Equals(explicitTypeText.Trim(), "System.Object", StringComparison.OrdinalIgnoreCase) &&
					!string.Equals(explicitTypeText.Trim(), "object", StringComparison.OrdinalIgnoreCase))
				{
					var concrete = ParseTypeSig(ctx, explicitTypeText, $"{what} type", allowVoid: false);
					var inner = ParseCaNode(module, ctx, concrete, null, option?.Value ?? valueText, option, what, depth + 1);
					return inner;
				}
				throw new MetadataEditException($"{what}: object-typed custom attribute arguments require an explicit concrete type.");
			}
			default:
				throw new MetadataEditException($"{what}: unsupported custom attribute argument type '{corLib.TypeName}'.");
			}
		}
		if (sig is TypeDefOrRefSig tdrSig)
		{
			var fullName = tdrSig.FullName;
			if (string.Equals(fullName, "System.Type", StringComparison.Ordinal))
			{
				var text = valueText.Trim();
				if (string.Equals(text, "null", StringComparison.OrdinalIgnoreCase))
					return new CaNode { Type = sig, Value = null };
				try
				{
					return new CaNode { Type = sig, Value = ctx.ParseTypeSig(text, allowVoid: false) };
				}
				catch (TypeNameParseException ex)
				{
					throw new MetadataEditException($"{what}: invalid System.Type value '{valueText}': {ex.Message}");
				}
			}
			var td = tdrSig.TypeDefOrRef?.ResolveTypeDef();
			if (td is { IsEnum: true })
			{
				var underlying = td.GetEnumUnderlyingType().RemovePinnedAndModifiers().GetElementType();
				var obj = ParseEnumValue(td, underlying, valueText, what);
				return new CaNode { Type = sig, Value = obj };
			}
			throw new MetadataEditException($"{what}: unsupported custom attribute argument type '{fullName}'.");
		}
		throw new MetadataEditException($"{what}: unsupported custom attribute argument type.");
	}

	private static CaNode ParseStructFieldNode(ModuleDef module, TypeNameParserContext ctx, TypeSig fieldSig,
		CustomAttributeNamedArgumentOptions? fieldOpt, string? fieldValueText, string what, int depth)
	{
		var argOpt = fieldOpt?.Argument;
		if (argOpt is not null)
			return ParseCaNode(module, ctx, fieldSig, argOpt.Type, argOpt.Value, argOpt, what, depth);
		if (fieldOpt is not null && !string.IsNullOrWhiteSpace(fieldOpt.Type) && !string.Equals(fieldOpt.Type.Trim(), fieldSig.FullName, StringComparison.Ordinal) &&
			fieldSig.RemovePinnedAndModifiers() is CorLibTypeSig { ElementType: ElementType.Object })
		{
			var concrete = ParseTypeSig(ctx, fieldOpt.Type, $"{what} type", allowVoid: false);
			return ParseCaNode(module, ctx, concrete, null, fieldValueText ?? "", null, what, depth);
		}
		return ParseCaNode(module, ctx, fieldSig, null, fieldValueText ?? "", null, what, depth);
	}

	private static object ParseEnumValue(TypeDef td, ElementType underlying, string text, string what)
	{
		var t = text.Trim();
		try
		{
			if (!long.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) &&
				!t.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
				!t.StartsWith("-0x", StringComparison.OrdinalIgnoreCase))
			{
				var field = td.Fields.FirstOrDefault(f => f.IsLiteral && string.Equals(f.Name?.String, t, StringComparison.Ordinal));
				if (field?.Constant?.Value is { } c)
					return c;
			}
		}
		catch
		{
		}
		return ParsePrimitiveElement(underlying, text, what);
	}

	private static CaNode CreateDefaultCaNode(ModuleDef module, TypeSig sig, int depth)
	{
		sig = sig.RemovePinnedAndModifiers();
		if (depth > 24)
			return new CaNode { Type = sig, Value = null };
		if (sig is SZArraySig)
			return new CaNode { Type = sig, Value = null };
		if (IsStructSig(module, sig, out var td) && td is not null)
		{
			var structNode = new CaStructNode { Type = td };
			foreach (var field in td.Fields.Where(f => !f.IsStatic))
				structNode.Fields.Add((field, CreateDefaultCaNode(module, field.FieldSig?.Type ?? module.CorLibTypes.Object, depth + 1)));
			return new CaNode { Type = sig, Value = structNode };
		}
		if (sig is CorLibTypeSig cor)
		{
			object? value = cor.ElementType switch
			{
				ElementType.Boolean => false,
				ElementType.Char => '\0',
				ElementType.I1 => (sbyte)0,
				ElementType.U1 => (byte)0,
				ElementType.I2 => (short)0,
				ElementType.U2 => (ushort)0,
				ElementType.I4 => 0,
				ElementType.U4 => 0u,
				ElementType.I8 => 0L,
				ElementType.U8 => 0UL,
				ElementType.R4 => 0f,
				ElementType.R8 => 0d,
				ElementType.String => "",
				_ => null,
			};
			return new CaNode { Type = sig, Value = value };
		}
		if (sig is TypeDefOrRefSig tdr && tdr.TypeDefOrRef?.ResolveTypeDef() is { IsEnum: true } etd)
		{
			var underlying = etd.GetEnumUnderlyingType().RemovePinnedAndModifiers().GetElementType();
			return new CaNode { Type = sig, Value = ParsePrimitiveElement(underlying, "0", "enum default") };
		}
		if (string.Equals(sig.FullName, "System.Type", StringComparison.Ordinal))
			return new CaNode { Type = sig, Value = null };
		return new CaNode { Type = sig, Value = null };
	}

	private static int FindTopLevelEquals(string text)
	{
		var depth = 0;
		var inString = false;
		for (var i = 0; i < text.Length; i++)
		{
			var ch = text[i];
			if (inString)
			{
				if (ch == '\\' && i + 1 < text.Length)
					i++;
				else if (ch == '"')
					inString = false;
				continue;
			}
			if (ch == '"') { inString = true; continue; }
			if (ch is '[' or '(' or '<' or '{') depth++;
			else if (ch is ']' or ')' or '>' or '}') depth = Math.Max(0, depth - 1);
			else if (ch == '=' && depth == 0)
				return i;
		}
		return -1;
	}

	private static string UnquoteAttributeString(string text)
	{
		var t = (text ?? "").Trim();
		if (t.Length >= 2 && t[0] == '"' && t[^1] == '"')
		{
			var sb = new StringBuilder();
			for (var i = 1; i < t.Length - 1; i++)
			{
				if (t[i] == '\\' && i + 1 < t.Length - 1)
				{
					i++;
					sb.Append(t[i] switch
					{
						'n' => '\n',
						'r' => '\r',
						't' => '\t',
						'0' => '\0',
						'\\' => '\\',
						'"' => '"',
						'\'' => '\'',
						_ => t[i],
					});
				}
				else
					sb.Append(t[i]);
			}
			return sb.ToString();
		}
		return text ?? "";
	}

	private static List<string> SplitCustomAttributeList(string text)
	{
		var result = new List<string>();
		if (text.Length == 0)
			return result;
		var sb = new StringBuilder();
		var depth = 0;
		var inString = false;
		for (var i = 0; i < text.Length; i++)
		{
			var ch = text[i];
			if (inString)
			{
				sb.Append(ch);
				if (ch == '\\' && i + 1 < text.Length)
					sb.Append(text[++i]);
				else if (ch == '"')
					inString = false;
				continue;
			}
			if (ch == '"')
			{
				inString = true;
				sb.Append(ch);
			}
			else if (ch is '[' or '(' or '<' or '{')
			{
				depth++;
				sb.Append(ch);
			}
			else if (ch is ']' or ')' or '>' or '}')
			{
				depth = Math.Max(0, depth - 1);
				sb.Append(ch);
			}
			else if (ch == ',' && depth == 0)
			{
				result.Add(sb.ToString().Trim());
				sb.Clear();
			}
			else
				sb.Append(ch);
		}
		if (sb.Length > 0 || result.Count > 0)
			result.Add(sb.ToString().Trim());
		return result;
	}

	// ---------------------------------------------------------------------
	// Raw CA blob encoder (supports struct-valued arguments recursively)
	// ---------------------------------------------------------------------

	private sealed class CaBlobWriter
	{
		private readonly MemoryStream _stream = new();
		public MemoryStream Stream => _stream;

		public void WriteByte(byte b) => _stream.WriteByte(b);
		public void WriteUInt16(ushort v) { _stream.WriteByte((byte)v); _stream.WriteByte((byte)(v >> 8)); }
		public void WriteInt16(short v) => WriteUInt16(unchecked((ushort)v));
		public void WriteUInt32(uint v) { WriteUInt16((ushort)v); WriteUInt16((ushort)(v >> 16)); }
		public void WriteInt32(int v) => WriteUInt32(unchecked((uint)v));
		public void WriteInt64(long v) { WriteUInt32((uint)v); WriteUInt32((uint)(v >> 32)); }
		public void WriteUInt64(ulong v) { WriteUInt32((uint)v); WriteUInt32((uint)(v >> 32)); }
		public void WriteSingle(float v) => WriteUInt32(BitConverter.SingleToUInt32Bits(v));
		public void WriteDouble(double v) => WriteInt64(BitConverter.DoubleToInt64Bits(v));
		public void WriteBytes(byte[] bytes) => _stream.Write(bytes, 0, bytes.Length);
		public void WriteCompressedUInt(uint value)
		{
			if (value <= 0x7F)
				WriteByte((byte)value);
			else if (value <= 0x3FFF)
			{
				WriteByte((byte)((value >> 8) | 0x80));
				WriteByte((byte)value);
			}
			else
			{
				WriteByte((byte)((value >> 24) | 0xC0));
				WriteByte((byte)(value >> 16));
				WriteByte((byte)(value >> 8));
				WriteByte((byte)value);
			}
		}
		public void WriteSerString(string? value)
		{
			if (value is null)
			{
				WriteByte(0xFF);
				return;
			}
			var bytes = Encoding.UTF8.GetBytes(value);
			WriteCompressedUInt((uint)bytes.Length);
			WriteBytes(bytes);
		}
	}

	private static string GetSerializationTypeName(TypeSig sig, ModuleDef module)
	{
		sig = sig.RemovePinnedAndModifiers();
		if (sig is TypeDefOrRefSig tdr)
		{
			var full = tdr.TypeDefOrRef?.FullName?.Replace('/', '+') ?? tdr.FullName?.Replace('/', '+') ?? "";
			return full;
		}
		if (sig is GenericInstSig gis)
			return GetSerializationTypeName(gis.GenericType, module);
		return sig.FullName?.Replace('/', '+') ?? "";
	}

	private static string GetReflectionTypeName(TypeSig sig, ModuleDef module)
	{
		sig = sig.RemovePinnedAndModifiers();
		if (sig is CorLibTypeSig cor)
		{
			var name = cor.ElementType switch
			{
				ElementType.Void => "System.Void",
				ElementType.Boolean => "System.Boolean",
				ElementType.Char => "System.Char",
				ElementType.I1 => "System.SByte",
				ElementType.U1 => "System.Byte",
				ElementType.I2 => "System.Int16",
				ElementType.U2 => "System.UInt16",
				ElementType.I4 => "System.Int32",
				ElementType.U4 => "System.UInt32",
				ElementType.I8 => "System.Int64",
				ElementType.U8 => "System.UInt64",
				ElementType.R4 => "System.Single",
				ElementType.R8 => "System.Double",
				ElementType.String => "System.String",
				ElementType.Object => "System.Object",
				ElementType.I => "System.IntPtr",
				ElementType.U => "System.UIntPtr",
				_ => cor.TypeName ?? "System.Object",
			};
			// csc qualifies framework type names with the corlib assembly reference.
			var corlib = module.CorLibTypes.AssemblyRef?.FullName;
			return string.IsNullOrWhiteSpace(corlib) ? name : name + ", " + corlib;
		}
		if (sig is GenericInstSig gis)
		{
			var baseName = GetReflectionTypeName(gis.GenericType, module);
			var args = string.Join(",", gis.GenericArguments.Select(a => "[" + GetReflectionTypeName(a, module) + "]"));
			return baseName + "[" + args + "]";
		}
		if (sig is SZArraySig sz)
			return GetReflectionTypeName(sz.Next, module) + "[]";
		if (sig is ArraySig arr)
			return GetReflectionTypeName(arr.Next, module) + "[" + new string(',', Math.Max(0, (int)arr.Rank - 1)) + "]";
		if (sig is TypeDefOrRefSig tdr)
		{
			var full = tdr.TypeDefOrRef?.FullName?.Replace('/', '+') ?? tdr.FullName?.Replace('/', '+') ?? "";
			IAssembly? asm = null;
			try { asm = tdr.DefinitionAssembly; } catch { }
			if (asm is null)
				return full;
			var currentAssembly = module.Assembly;
			if (currentAssembly is not null && string.Equals(asm.FullName, currentAssembly.FullName, StringComparison.Ordinal))
				return full;
			return full + ", " + asm.FullName;
		}
		return sig.FullName;
	}

	private static byte SerializationTypeByte(ElementType et) => et switch
	{
		ElementType.Boolean => 0x02,
		ElementType.Char => 0x03,
		ElementType.I1 => 0x04,
		ElementType.U1 => 0x05,
		ElementType.I2 => 0x06,
		ElementType.U2 => 0x07,
		ElementType.I4 => 0x08,
		ElementType.U4 => 0x09,
		ElementType.I8 => 0x0A,
		ElementType.U8 => 0x0B,
		ElementType.R4 => 0x0C,
		ElementType.R8 => 0x0D,
		ElementType.String => 0x0E,
		ElementType.Object => 0x1C,
		ElementType.SZArray => 0x1D,
		ElementType.ValueType => 0x11,
		ElementType.Class => 0x12,
		_ => 0x0E,
	};

	private static void WriteFieldOrPropType(CaBlobWriter w, TypeSig sig, ModuleDef module)
	{
		sig = sig.RemovePinnedAndModifiers();
		if (sig is SZArraySig arr)
		{
			w.WriteByte(0x1D);
			WriteFieldOrPropType(w, arr.Next, module);
			return;
		}
		if (sig is CorLibTypeSig cor)
		{
			switch (cor.ElementType)
			{
			case ElementType.Boolean: w.WriteByte(0x02); return;
			case ElementType.Char: w.WriteByte(0x03); return;
			case ElementType.I1: w.WriteByte(0x04); return;
			case ElementType.U1: w.WriteByte(0x05); return;
			case ElementType.I2: w.WriteByte(0x06); return;
			case ElementType.U2: w.WriteByte(0x07); return;
			case ElementType.I4: w.WriteByte(0x08); return;
			case ElementType.U4: w.WriteByte(0x09); return;
			case ElementType.I8: w.WriteByte(0x0A); return;
			case ElementType.U8: w.WriteByte(0x0B); return;
			case ElementType.R4: w.WriteByte(0x0C); return;
			case ElementType.R8: w.WriteByte(0x0D); return;
			case ElementType.String: w.WriteByte(0x0E); return;
			case ElementType.Object: w.WriteByte(0x51); return;
			}
		}
		if (sig is TypeDefOrRefSig tdr)
		{
			var full = tdr.FullName;
			if (string.Equals(full, "System.Type", StringComparison.Ordinal))
			{
				w.WriteByte(0x50);
				return;
			}
			var td = tdr.TypeDefOrRef?.ResolveTypeDef();
			if (td is { IsEnum: true })
			{
				w.WriteByte(0x55);
				w.WriteSerString(GetSerializationTypeName(sig, module));
				return;
			}
			if (td is { IsValueType: true } || IsStructSig(module, sig, out _))
			{
				w.WriteByte(0x11);
				w.WriteSerString(GetSerializationTypeName(sig, module));
				return;
			}
			w.WriteByte(0x12);
			w.WriteSerString(GetSerializationTypeName(sig, module));
			return;
		}
		w.WriteByte(0x0E);
	}

	private static object? ConvertEnumValue(object? value, ElementType underlying)
	{
		if (value is null)
			return null;
		try
		{
			var raw = value switch
			{
				bool b => b ? 1L : 0L,
				char c => (long)c,
				sbyte s => s,
				byte b => b,
				short s => s,
				ushort u => u,
				int i => i,
				uint u => u,
				long l => l,
				ulong ul => unchecked((long)ul),
				float f => (long)f,
				double d => (long)d,
				_ => Convert.ToInt64(value, CultureInfo.InvariantCulture),
			};
			return underlying switch
			{
				ElementType.Boolean => raw != 0,
				ElementType.Char => (char)raw,
				ElementType.I1 => unchecked((sbyte)raw),
				ElementType.U1 => unchecked((byte)raw),
				ElementType.I2 => unchecked((short)raw),
				ElementType.U2 => unchecked((ushort)raw),
				ElementType.I4 => unchecked((int)raw),
				ElementType.U4 => unchecked((uint)raw),
				ElementType.I8 => raw,
				ElementType.U8 => unchecked((ulong)raw),
				ElementType.R4 => (float)raw,
				ElementType.R8 => (double)raw,
				_ => unchecked((int)raw),
			};
		}
		catch
		{
			return value;
		}
	}

	private static void WriteCaFixedArg(CaBlobWriter w, ModuleDef module, TypeSig declaredType, CaNode node)
	{
		declaredType = declaredType.RemovePinnedAndModifiers();
		if (declaredType is SZArraySig arr)
		{
			if (node.Value is not List<CaNode> items)
			{
				w.WriteInt32(-1);
				return;
			}
			w.WriteInt32(items.Count);
			foreach (var item in items)
			{
				var elemType = arr.Next.RemovePinnedAndModifiers();
				if (elemType is CorLibTypeSig { ElementType: ElementType.Object } && item.Type is not null)
				{
					WriteFieldOrPropType(w, item.Type, module);
					WriteCaElem(w, module, item.Type, item);
				}
				else
				{
					WriteCaElem(w, module, elemType, item);
				}
			}
			return;
		}
		WriteCaElem(w, module, declaredType, node);
	}

	private static void WriteCaElem(CaBlobWriter w, ModuleDef module, TypeSig type, CaNode node)
	{
		type = type.RemovePinnedAndModifiers();
		if (type is CorLibTypeSig cor)
		{
			switch (cor.ElementType)
			{
			case ElementType.Boolean: w.WriteByte(node.Value is true ? (byte)1 : (byte)0); return;
			case ElementType.Char: w.WriteUInt16(node.Value is char c ? c : (ushort)0); return;
			case ElementType.I1: w.WriteByte(unchecked((byte)(sbyte)(node.Value ?? (sbyte)0))); return;
			case ElementType.U1: w.WriteByte(node.Value is byte b ? b : (byte)0); return;
			case ElementType.I2: w.WriteInt16(node.Value is short s ? s : (short)0); return;
			case ElementType.U2: w.WriteUInt16(node.Value is ushort us ? us : (ushort)0); return;
			case ElementType.I4: w.WriteInt32(node.Value is int i ? i : 0); return;
			case ElementType.U4: w.WriteUInt32(node.Value is uint ui ? ui : 0u); return;
			case ElementType.I8: w.WriteInt64(node.Value is long l ? l : (node.Value is int i64 ? i64 : 0L)); return;
			case ElementType.U8: w.WriteUInt64(node.Value is ulong ul ? ul : (node.Value is int iu ? unchecked((uint)iu) : 0UL)); return;
			case ElementType.R4: w.WriteSingle(node.Value is float f ? f : 0f); return;
			case ElementType.R8: w.WriteDouble(node.Value is double d ? d : 0d); return;
			case ElementType.String: w.WriteSerString(node.Value as string); return;
			case ElementType.Object:
				WriteFieldOrPropType(w, node.Type, module);
				WriteCaElem(w, module, node.Type, node);
				return;
			}
		}
		if (type is TypeDefOrRefSig tdr)
		{
			if (string.Equals(tdr.FullName, "System.Type", StringComparison.Ordinal))
			{
				if (node.Value is TypeSig ts)
					w.WriteSerString(GetReflectionTypeName(ts, module));
				else
					w.WriteSerString(null);
				return;
			}
			var td = tdr.TypeDefOrRef?.ResolveTypeDef();
			if (td is { IsEnum: true })
			{
				var underlying = td.GetEnumUnderlyingType().RemovePinnedAndModifiers().GetElementType();
				var primitive = ConvertEnumValue(node.Value, underlying);
				var primSig = underlying switch
				{
					ElementType.Boolean => module.CorLibTypes.Boolean,
					ElementType.Char => module.CorLibTypes.Char,
					ElementType.I1 => module.CorLibTypes.SByte,
					ElementType.U1 => module.CorLibTypes.Byte,
					ElementType.I2 => module.CorLibTypes.Int16,
					ElementType.U2 => module.CorLibTypes.UInt16,
					ElementType.I4 => module.CorLibTypes.Int32,
					ElementType.U4 => module.CorLibTypes.UInt32,
					ElementType.I8 => module.CorLibTypes.Int64,
					ElementType.U8 => module.CorLibTypes.UInt64,
					ElementType.R4 => module.CorLibTypes.Single,
					ElementType.R8 => module.CorLibTypes.Double,
					_ => module.CorLibTypes.Int32,
				};
				WriteCaElem(w, module, primSig, new CaNode { Type = primSig, Value = primitive });
				return;
			}
			if (IsStructSig(module, type, out var structDef) && node.Value is CaStructNode sn)
			{
				foreach (var (field, fieldNode) in sn.Fields)
				{
					var fieldSig = field.FieldSig?.Type ?? module.CorLibTypes.Object;
					if (fieldSig.RemovePinnedAndModifiers() is CorLibTypeSig { ElementType: ElementType.Object } && fieldNode.Type is not null)
					{
						WriteFieldOrPropType(w, fieldNode.Type, module);
						WriteCaElem(w, module, fieldNode.Type, fieldNode);
					}
					else
						WriteCaElem(w, module, fieldSig, fieldNode);
				}
				return;
			}
		}
		// Fallback: encode as string if unexpected.
		w.WriteSerString(node.Value?.ToString());
	}

	private static CustomAttribute CreateCustomAttributeWithStructs(ModuleDef module, TypeNameParserContext ctx, CustomAttributeOptions opt,
		ICustomAttributeType ctorMethod, List<TypeSig> parameterSigs)
	{
		var argNodes = new List<(TypeSig Type, CaNode Node)>();
		var argOptions = opt.ConstructorArguments ?? new List<CustomAttributeArgumentOptions>();
		if (argOptions.Count != parameterSigs.Count)
			throw new MetadataEditException($"Custom attribute constructor expects {parameterSigs.Count} argument(s), but {argOptions.Count} were provided.");
		for (var i = 0; i < argOptions.Count; i++)
		{
			var arg = argOptions[i];
			var declared = parameterSigs[i];
			var node = ParseCaNode(module, ctx, declared, arg.Type, arg.Value, arg, $"Custom attribute argument #{i + 1}");
			argNodes.Add((declared, node));
		}
		var namedNodes = new List<(bool IsField, TypeSig Type, string Name, CaNode Node)>();
		foreach (var na in opt.NamedArguments ?? new List<CustomAttributeNamedArgumentOptions>())
		{
			var name = (na.Name ?? "").Trim();
			if (name.Length == 0)
				throw new MetadataEditException("Custom attribute named argument name cannot be empty.");
			TypeSig sig;
			try
			{
				sig = ctx.ParseTypeSig(na.Type, allowVoid: false);
			}
			catch (TypeNameParseException ex)
			{
				throw new MetadataEditException($"Custom attribute named argument '{name}' type '{na.Type}': {ex.Message}");
			}
			var node = na.Argument is not null
				? ParseCaNode(module, ctx, sig, na.Argument.Type, na.Argument.Value, na.Argument, $"Named argument '{name}'")
				: ParseCaNode(module, ctx, sig, na.Type, na.Value ?? "", new CustomAttributeArgumentOptions { Type = na.Type, Value = na.Value ?? "" }, $"Named argument '{name}'");
			namedNodes.Add((na.IsField, sig, name, node));
		}

		var w = new CaBlobWriter();
		w.WriteUInt16(1);
		foreach (var (type, node) in argNodes)
			WriteCaFixedArg(w, module, type, node);
		if (namedNodes.Count > 65535)
			throw new MetadataEditException("Custom attribute has too many named arguments.");
		w.WriteUInt16((ushort)namedNodes.Count);
		foreach (var (isField, type, name, node) in namedNodes)
		{
			w.WriteByte(isField ? (byte)0x53 : (byte)0x54);
			WriteFieldOrPropType(w, type, module);
			w.WriteSerString(name);
			WriteCaFixedArg(w, module, type, node);
		}
		return new CustomAttribute(ctorMethod, w.Stream.ToArray());
	}
}
