using System.Globalization;
using System.Resources;
using System.Text;
using System.Xml;

namespace DnSpy.Core;

/// <summary>Result of converting a .resources container into .resx XML.</summary>
public sealed record ResXWriteResult(bool Success, string? Error = null, int ElementCount = 0);

/// <summary>
/// Cross-platform .resx writer adapted from dnSpy's ResXResourceFileWriter (GPLv3).
/// It does not use System.Windows.Forms or System.Drawing; type names are taken from the
/// dnlib module and the resource data supplied by dnlib's ResourceReader.
/// </summary>
public static class ResXResourceFileWriter
{
    private const int LengthPropertyOffset = 196;
    private const int CapacityPropertyOffset = 200;
    private const int BufferLengthOffset = 214;
    private const int BufferOffset = 219;

    // BinaryFormatter template for a System.IO.MemoryStream payload (same layout as baseline).
    private static readonly byte[] MemoryStreamTemplate =
    {
        0x00, 0x01, 0x00, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0x01, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x04, 0x01, 0x00, 0x00, 0x00, 0x16, 0x53,
        0x79, 0x73, 0x74, 0x65, 0x6D, 0x2E, 0x49, 0x4F, 0x2E, 0x4D, 0x65, 0x6D,
        0x6F, 0x72, 0x79, 0x53, 0x74, 0x72, 0x65, 0x61, 0x6D, 0x0A, 0x00, 0x00,
        0x00, 0x07, 0x5F, 0x62, 0x75, 0x66, 0x66, 0x65, 0x72, 0x07, 0x5F, 0x6F,
        0x72, 0x69, 0x67, 0x69, 0x6E, 0x09, 0x5F, 0x70, 0x6F, 0x73, 0x69, 0x74,
        0x69, 0x6F, 0x6E, 0x07, 0x5F, 0x6C, 0x65, 0x6E, 0x67, 0x74, 0x68, 0x09,
        0x5F, 0x63, 0x61, 0x70, 0x61, 0x63, 0x69, 0x74, 0x79, 0x0B, 0x5F, 0x65,
        0x78, 0x70, 0x61, 0x6E, 0x64, 0x61, 0x62, 0x6C, 0x65, 0x09, 0x5F, 0x77,
        0x72, 0x69, 0x74, 0x61, 0x62, 0x6C, 0x65, 0x0A, 0x5F, 0x65, 0x78, 0x70,
        0x6F, 0x73, 0x61, 0x62, 0x6C, 0x65, 0x07, 0x5F, 0x69, 0x73, 0x4F, 0x70,
        0x65, 0x6E, 0x1D, 0x4D, 0x61, 0x72, 0x73, 0x68, 0x61, 0x6C, 0x42, 0x79,
        0x52, 0x65, 0x66, 0x4F, 0x62, 0x6A, 0x65, 0x63, 0x74, 0x2B, 0x5F, 0x5F,
        0x69, 0x64, 0x65, 0x6E, 0x74, 0x69, 0x74, 0x79, 0x07, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x02, 0x02, 0x08, 0x08, 0x08, 0x08, 0x01,
        0x01, 0x01, 0x01, 0x09, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x05, 0x00, 0x00, 0x00, 0x05, 0x00, 0x00, 0x00,
        0x00, 0x01, 0x00, 0x01, 0x0A, 0x0F, 0x02, 0x00, 0x00, 0x00, 0x05, 0x00,
        0x00, 0x00, 0x02,
    };

    private sealed record NodeInfo(string Value, string? TypeName, string? MimeType);

    /// <summary>Writes <paramref name="elements"/> as a .resx file at <paramref name="path"/>.</summary>
    public static ResXWriteResult Write(string path, dnlib.DotNet.ModuleDef module, dnlib.DotNet.Resources.ResourceElementSet set)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(set);
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            using var stream = File.Create(path);
            return Write(stream, module, set);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            return new ResXWriteResult(false, ex.Message);
        }
    }

    /// <summary>Writes <paramref name="elements"/> as .resx XML into <paramref name="stream"/>.</summary>
    public static ResXWriteResult Write(Stream stream, dnlib.DotNet.ModuleDef module, dnlib.DotNet.Resources.ResourceElementSet set)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(set);
        try
        {
            var settings = new XmlWriterSettings
            {
                Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
                Indent = true,
                IndentChars = "  ",
                NewLineChars = "\r\n",
                CloseOutput = false,
            };
            using var writer = XmlWriter.Create(stream, settings);
            writer.WriteStartDocument();
            writer.WriteStartElement("root");

            WriteHeader(writer, "resmimetype", "text/microsoft-resx");
            WriteHeader(writer, "version", "2.0");
            WriteHeader(writer, "reader", "System.Resources.ResXResourceReader, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089");
            WriteHeader(writer, "writer", "System.Resources.ResXResourceWriter, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089");

            var count = 0;
            foreach (var element in set.ResourceElements)
            {
                var info = GetNodeInfo(element.ResourceData, module);
                writer.WriteStartElement("data");
                writer.WriteAttributeString("name", element.Name ?? string.Empty);
                if (info.TypeName is not null)
                    writer.WriteAttributeString("type", info.TypeName);
                if (info.MimeType is not null)
                    writer.WriteAttributeString("mimetype", info.MimeType);
                if ((info.TypeName is null && info.MimeType is null) ||
                    (info.TypeName is not null && info.TypeName.StartsWith("System.Char", StringComparison.Ordinal)))
                {
                    writer.WriteAttributeString("xml", "space", null, "preserve");
                }
                writer.WriteStartElement("value");
                if (!string.IsNullOrEmpty(info.Value))
                    writer.WriteString(info.Value);
                writer.WriteEndElement();
                writer.WriteEndElement();
                count++;
            }

            writer.WriteEndElement();
            writer.WriteEndDocument();
            writer.Flush();
            return new ResXWriteResult(true, null, count);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            return new ResXWriteResult(false, ex.Message);
        }
    }

    private static void WriteHeader(XmlWriter writer, string name, string value)
    {
        writer.WriteStartElement("resheader");
        writer.WriteAttributeString("name", name);
        writer.WriteStartElement("value");
        writer.WriteString(value);
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    private static NodeInfo GetNodeInfo(dnlib.DotNet.Resources.IResourceData resourceData, dnlib.DotNet.ModuleDef module)
    {
        if (resourceData is dnlib.DotNet.Resources.BuiltInResourceData builtIn)
        {
            switch (builtIn.Code)
            {
                case dnlib.DotNet.Resources.ResourceTypeCode.Null:
                    return new NodeInfo("", GetTypeName(module, dnlib.DotNet.Resources.ResourceTypeCode.Null), null);
                case dnlib.DotNet.Resources.ResourceTypeCode.String:
                    return new NodeInfo((string)(builtIn.Data ?? string.Empty), null, null);
                case dnlib.DotNet.Resources.ResourceTypeCode.Boolean:
                    return new NodeInfo(((bool)builtIn.Data!).ToString(), GetTypeName(module, builtIn.Code), null);
                case dnlib.DotNet.Resources.ResourceTypeCode.Char:
                {
                    var c = (char)builtIn.Data!;
                    return new NodeInfo(c == '\0' ? "" : c.ToString(), GetTypeName(module, builtIn.Code), null);
                }
                case dnlib.DotNet.Resources.ResourceTypeCode.Byte:
                case dnlib.DotNet.Resources.ResourceTypeCode.SByte:
                case dnlib.DotNet.Resources.ResourceTypeCode.Int16:
                case dnlib.DotNet.Resources.ResourceTypeCode.UInt16:
                case dnlib.DotNet.Resources.ResourceTypeCode.Int32:
                case dnlib.DotNet.Resources.ResourceTypeCode.UInt32:
                case dnlib.DotNet.Resources.ResourceTypeCode.Int64:
                case dnlib.DotNet.Resources.ResourceTypeCode.UInt64:
                case dnlib.DotNet.Resources.ResourceTypeCode.Decimal:
                {
                    var data = (IFormattable)builtIn.Data!;
                    return new NodeInfo(data.ToString("G", CultureInfo.InvariantCulture.NumberFormat), GetTypeName(module, builtIn.Code), null);
                }
                case dnlib.DotNet.Resources.ResourceTypeCode.Single:
                case dnlib.DotNet.Resources.ResourceTypeCode.Double:
                {
                    var data = (IFormattable)builtIn.Data!;
                    return new NodeInfo(data.ToString("R", CultureInfo.InvariantCulture.NumberFormat), GetTypeName(module, builtIn.Code), null);
                }
                case dnlib.DotNet.Resources.ResourceTypeCode.TimeSpan:
                    return new NodeInfo(((IFormattable)builtIn.Data!).ToString()!, GetTypeName(module, builtIn.Code), null);
                case dnlib.DotNet.Resources.ResourceTypeCode.DateTime:
                {
                    var dateTime = (DateTime)builtIn.Data!;
                    string text;
                    if (dateTime == DateTime.MinValue)
                        text = string.Empty;
                    else if (dateTime.TimeOfDay.TotalSeconds == 0.0)
                        text = dateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    else
                        text = dateTime.ToString(CultureInfo.InvariantCulture);
                    return new NodeInfo(text, GetTypeName(module, builtIn.Code), null);
                }
                case dnlib.DotNet.Resources.ResourceTypeCode.ByteArray:
                    return new NodeInfo(ToBase64WrappedString((byte[])builtIn.Data!), GetTypeName(module, builtIn.Code), null);
                case dnlib.DotNet.Resources.ResourceTypeCode.Stream:
                {
                    var data = (byte[])builtIn.Data!;
                    var finalBuffer = new byte[MemoryStreamTemplate.Length + data.Length + 1];
                    Buffer.BlockCopy(MemoryStreamTemplate, 0, finalBuffer, 0, MemoryStreamTemplate.Length);
                    var len = BitConverter.GetBytes(data.Length);
                    Buffer.BlockCopy(len, 0, finalBuffer, LengthPropertyOffset, 4);
                    Buffer.BlockCopy(len, 0, finalBuffer, CapacityPropertyOffset, 4);
                    Buffer.BlockCopy(len, 0, finalBuffer, BufferLengthOffset, 4);
                    Buffer.BlockCopy(data, 0, finalBuffer, BufferOffset, data.Length);
                    finalBuffer[^1] = 0x0B;
                    return new NodeInfo(ToBase64WrappedString(finalBuffer), null, "application/x-microsoft.net.object.binary.base64");
                }
                default:
                    return new NodeInfo(Convert.ToString(builtIn.Data, CultureInfo.InvariantCulture) ?? string.Empty, GetTypeName(module, builtIn.Code), null);
            }
        }
        if (resourceData is dnlib.DotNet.Resources.BinaryResourceData binary)
        {
            var typeName = binary.TypeName;
            switch (binary.Format)
            {
                case dnlib.DotNet.Resources.SerializationFormat.BinaryFormatter:
                    return new NodeInfo(ToBase64WrappedString(binary.Data), typeName, "application/x-microsoft.net.object.binary.base64");
                case dnlib.DotNet.Resources.SerializationFormat.TypeConverterByteArray:
                case dnlib.DotNet.Resources.SerializationFormat.ActivatorStream:
                    return new NodeInfo(ToBase64WrappedString(binary.Data), typeName, "application/x-microsoft.net.object.bytearray.base64");
                case dnlib.DotNet.Resources.SerializationFormat.TypeConverterString:
                    return new NodeInfo(Encoding.UTF8.GetString(binary.Data), typeName, null);
            }
        }
        throw new InvalidOperationException("Unsupported resource data kind '" + resourceData?.GetType().Name + "'.");
    }

    private static string ToBase64WrappedString(byte[] data)
    {
        const int lineWrap = 80;
        const string crlf = "\r\n";
        const string prefix = "        ";
        string raw = Convert.ToBase64String(data);
        if (raw.Length <= lineWrap)
            return raw;
        var sb = new StringBuilder(raw.Length + (raw.Length / lineWrap + 1) * (crlf.Length + prefix.Length));
        var current = 0;
        for (; current < raw.Length - lineWrap; current += lineWrap)
        {
            sb.Append(crlf).Append(prefix).Append(raw, current, lineWrap);
        }
        sb.Append(crlf).Append(prefix).Append(raw, current, raw.Length - current).Append(crlf);
        return sb.ToString();
    }

    private static string GetTypeName(dnlib.DotNet.ModuleDef module, dnlib.DotNet.Resources.ResourceTypeCode code)
    {
        try
        {
            if (code == dnlib.DotNet.Resources.ResourceTypeCode.Null)
            {
                var asmRef = module.GetAssemblyRefs().FirstOrDefault(r => r.Name == "System.Windows.Forms");
                if (asmRef is not null)
                    return new dnlib.DotNet.TypeRefUser(module, "System.Resources", "ResXNullRef", asmRef).AssemblyQualifiedName;
                return "System.Resources.ResXNullRef, System.Resources.Extensions";
            }
            return code switch
            {
                dnlib.DotNet.Resources.ResourceTypeCode.String => module.CorLibTypes.String.AssemblyQualifiedName,
                dnlib.DotNet.Resources.ResourceTypeCode.Boolean => module.CorLibTypes.Boolean.AssemblyQualifiedName,
                dnlib.DotNet.Resources.ResourceTypeCode.Char => module.CorLibTypes.Char.AssemblyQualifiedName,
                dnlib.DotNet.Resources.ResourceTypeCode.Byte => module.CorLibTypes.Byte.AssemblyQualifiedName,
                dnlib.DotNet.Resources.ResourceTypeCode.SByte => module.CorLibTypes.SByte.AssemblyQualifiedName,
                dnlib.DotNet.Resources.ResourceTypeCode.Int16 => module.CorLibTypes.Int16.AssemblyQualifiedName,
                dnlib.DotNet.Resources.ResourceTypeCode.UInt16 => module.CorLibTypes.UInt16.AssemblyQualifiedName,
                dnlib.DotNet.Resources.ResourceTypeCode.Int32 => module.CorLibTypes.Int32.AssemblyQualifiedName,
                dnlib.DotNet.Resources.ResourceTypeCode.UInt32 => module.CorLibTypes.UInt32.AssemblyQualifiedName,
                dnlib.DotNet.Resources.ResourceTypeCode.Int64 => module.CorLibTypes.Int64.AssemblyQualifiedName,
                dnlib.DotNet.Resources.ResourceTypeCode.UInt64 => module.CorLibTypes.UInt64.AssemblyQualifiedName,
                dnlib.DotNet.Resources.ResourceTypeCode.Single => module.CorLibTypes.Single.AssemblyQualifiedName,
                dnlib.DotNet.Resources.ResourceTypeCode.Double => module.CorLibTypes.Double.AssemblyQualifiedName,
                dnlib.DotNet.Resources.ResourceTypeCode.Decimal => module.CorLibTypes.GetTypeRef("System", "Decimal").AssemblyQualifiedName,
                dnlib.DotNet.Resources.ResourceTypeCode.DateTime => module.CorLibTypes.GetTypeRef("System", "DateTime").AssemblyQualifiedName,
                dnlib.DotNet.Resources.ResourceTypeCode.TimeSpan => module.CorLibTypes.GetTypeRef("System", "TimeSpan").AssemblyQualifiedName,
                dnlib.DotNet.Resources.ResourceTypeCode.ByteArray => new dnlib.DotNet.SZArraySig(module.CorLibTypes.Byte).AssemblyQualifiedName,
                dnlib.DotNet.Resources.ResourceTypeCode.Stream => module.CorLibTypes.GetTypeRef("System.IO", "MemoryStream").AssemblyQualifiedName,
                _ => code.ToString(),
            };
        }
        catch
        {
            return "System." + code;
        }
    }
}
