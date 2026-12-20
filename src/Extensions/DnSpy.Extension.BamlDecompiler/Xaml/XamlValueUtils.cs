/*
	Portions derived from dnSpy.BamlDecompiler (Copyright (c) 2015 Ki, MIT License).
*/

using System.Collections.Generic;
using System.IO;
using System.Text;

namespace DnSpy.Extension.BamlDecompiler.Xaml;

static class XamlValueUtils
{
	public static string Escape(string value)
	{
		if (string.IsNullOrEmpty(value))
			return value ?? "";
		if (value[0] == '{')
			return "{}" + value;
		return value;
	}

	public static double ReadXamlDouble(this BinaryReader reader, bool scaledInt = false)
	{
		if (!scaledInt) {
			switch (reader.ReadByte()) {
				case 1:
					return 0;
				case 2:
					return 1;
				case 3:
					return -1;
				case 4:
					break;
				case 5:
					return reader.ReadDouble();
				default:
					throw new InvalidDataException("Unknown double type.");
			}
		}
		return reader.ReadInt32() / 1000000.0;
	}
}

sealed class MarkupExtensionValue
{
	public string TypeName { get; set; } = "";
	public List<object> Initializer { get; } = new();
	public List<KeyValuePair<string, object>> NamedArguments { get; } = new();
}
